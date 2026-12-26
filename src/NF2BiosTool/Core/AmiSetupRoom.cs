using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// More room for the AMI setup pages. SETSVR_CSEG itself can't grow, because the next section follows it directly in memory
    /// (SMBIOS_CSEG on the K7NF2-RAID). Behind that one there is a gap up to the next 64 KB (2FB43h to 30000h), still within
    /// 64 KB of the setup segment, so the words that point at pages reach it. AddRoom makes the next section longer by the gap:
    /// POST copies every stored section of the SLAB part to its address, so it brings the added bytes along.
    ///
    /// The added bytes start with "$NFS" and a word with their length. The menu bar stays in its block; pages that don't fit
    /// there any more go into the added part, and items when that is not enough.
    /// </summary>
    public sealed partial class AmiSetup
    {
        private static readonly byte[] ExtensionMark = Encoding.ASCII.GetBytes("$NFS");
        private const int ExtensionHeader = 6, SmallestExtension = 64;

        /// <summary>The added part, as offsets in the setup segment.</summary>
        private sealed class Extension
        {
            public int Start, End, PagesEnd;  // Start is behind the mark
            public int SectionOffset, SectionStart;  // of the section that holds it: in the segment and in the SLAB part
            public int Length { get { return End - Start; } }
        }

        private sealed class SlabSection
        {
            public int Entry;      // in the section table
            public long Address, Size;
            public bool Stored;
            public int Start;      // of the data in the SLAB part
            public long End { get { return Address + Size; } }
        }

        private static List<SlabSection> Sections(byte[] slab)
        {
            var list = new List<SlabSection>();
            int at = Word(slab, 2);
            for (int i = 0; i < Word(slab, 0); i++)
            {
                uint size = BitConverter.ToUInt32(slab, 8 + 8 * i);
                var section = new SlabSection { Entry = 4 + 8 * i, Address = BitConverter.ToUInt32(slab, 4 + 8 * i), Size = size & 0x7FFFFFFF, Stored = (size & 0x80000000) != 0, Start = at };
                if (section.Stored) at += (int)section.Size;
                list.Add(section);
            }
            return list;
        }

        private static SlabSection Section(byte[] slab, string name)
        {
            int start;
            if (Section(slab, name, out start) == null) throw new FormatException("No " + name + " in the SLAB part.");
            return Sections(slab).First(s => s.Stored && s.Size > 0 && s.Start == start);
        }

        /// <summary>The data of the stored section at a memory address, null when there is none.</summary>
        internal static byte[] SectionAt(byte[] slab, long address)
        {
            var section = Sections(slab).FirstOrDefault(s => s.Stored && s.Address == address);
            return section == null ? null : slab.Skip(section.Start).Take((int)section.Size).ToArray();
        }

        /// <summary>The memory address POST copies a section to.</summary>
        internal static long SectionAddress(byte[] slab, string name) { return Section(slab, name).Address; }

        /// <summary>The first address behind a section that another one uses, also one that only names a piece of memory.</summary>
        internal static long SectionLimit(byte[] slab, string name)
        {
            var own = Section(slab, name);
            return Sections(slab).Where(s => s.Size > 0 && s.Entry != own.Entry && s.End > own.Address).Select(s => s.Address).DefaultIfEmpty(long.MaxValue).Min();
        }

        /// <summary>The SLAB part with other data in a section, which may get longer or shorter. The caller checks the room in memory.</summary>
        internal static byte[] ReplaceSection(byte[] slab, string name, byte[] data)
        {
            var own = Section(slab, name);
            var result = slab.Take(own.Start).Concat(data).Concat(slab.Skip(own.Start + (int)own.Size)).ToArray();
            BitConverter.GetBytes(0x80000000u | (uint)data.Length).CopyTo(result, own.Entry + 4);
            return result;
        }

        /// <summary>The setup section and the stored one that follows it in memory; false when there is none in reach.</summary>
        private bool FindNeighbor(byte[] slab, out SlabSection own, out SlabSection next)
        {
            var sections = Sections(slab);
            var mine = own = sections.First(s => s.Stored && s.Start == codeStart);
            next = sections.Where(s => s.Address >= mine.End && s.Size > 0).OrderBy(s => s.Address).FirstOrDefault();
            return next != null && next.Stored && next.End - own.Address < 0x10000;
        }

        /// <summary>Finds the added part and appends the memory up to its end to code, so that offsets in it work like all others.</summary>
        private void ReadExtension(byte[] slab)
        {
            SlabSection own, next;
            if (!FindNeighbor(slab, out own, out next)) return;
            int size = (int)next.Size;
            var data = slab.Skip(next.Start).Take(size).ToArray();
            int mark = -1;
            for (int p = IndexOf(data, ExtensionMark, 0, size); p >= 0 && mark < 0; p = IndexOf(data, ExtensionMark, p + 1, size))
                if (p + ExtensionHeader <= size && Word(data, p + 4) == size - p) mark = p;
            if (mark < 0) return;

            int offset = (int)(next.Address - own.Address);
            var all = new byte[offset + size];
            code.CopyTo(all, 0);
            data.CopyTo(all, offset);
            code = all;
            extension = new Extension { SectionOffset = offset, SectionStart = next.Start, Start = offset + mark + ExtensionHeader, End = offset + size };
        }

        /// <summary>Where a byte of code is in the SLAB part.</summary>
        private int SlabAt(int offset)
        {
            return extension != null && offset >= extension.SectionOffset ? extension.SectionStart + offset - extension.SectionOffset : codeStart + offset;
        }

        /// <summary>
        /// How many of the layout's pages, the menu bar included, stay in the block behind the items; the others go into the added
        /// part, and as many items as needed. -1 when they don't fit.
        /// </summary>
        private int PagesInBlock(Layout layout)
        {
            // an item in the added part is found through the line that shows it or the item that depends on it, so one on no page stays
            var known = new HashSet<int>(layout.Pages.SelectMany(p => p.Value).Where(r => r.ItemAt >= 0).Select(r => Word(r.Data, r.ItemAt)));
            for (int before = 0; before != known.Count; )
            {
                before = known.Count;
                foreach (var item in layout.Items.Where(i => i.ItemAt >= 0 && known.Contains(i.Old))) known.Add(Word(item.Data, item.ItemAt));
            }
            var movable = extension == null ? new List<Record>() : layout.Items.Where(i => known.Contains(i.Old)).ToList();
            int added = 0, block = RoomEnd - itemsStart - layout.Items.Sum(i => i.Data.Length) - 1;
            for (int n = 0; n <= movable.Count; n++)
            {
                if (n > 0)
                {
                    added += movable[movable.Count - n].Data.Length;
                    block += movable[movable.Count - n].Data.Length;
                }
                int free = block, count = 0;
                while (count < layout.Pages.Count && Layout.PageLength(layout.Pages[count]) <= free) free -= Layout.PageLength(layout.Pages[count++]);
                if (free < 0 || count == 0) continue;
                if (added + layout.Pages.Skip(count).Sum(Layout.PageLength) > (extension == null ? 0 : extension.Length)) continue;
                var moved = movable.Skip(movable.Count - n).ToList();
                layout.Items = layout.Items.Except(moved).Concat(moved).ToList();
                layout.ItemsAdded = n;
                return count;
            }
            return -1;
        }

        /// <summary>The setup pages have the added part.</summary>
        public bool RoomAdded { get { return extension != null; } }

        /// <summary>Bytes AddRoom would add, 0 when it can't.</summary>
        public int RoomToAdd
        {
            get
            {
                SlabSection own, next;
                if (extension != null || !FindNeighbor(slabData, out own, out next)) return 0;
                // the gap must be free of every section, also of those that only name a piece of memory
                var gap = Sections(slabData).Where(s => s.Size > 0 && s.End > next.End).Select(s => s.Address).DefaultIfEmpty(0).Min() - next.End;
                gap = Math.Min(gap, own.Address + 0xFFF0 - next.End);
                return gap < SmallestExtension ? 0 : (int)gap - ExtensionHeader;
            }
        }

        /// <summary>Makes room for more lines and pages behind the section that follows setup.</summary>
        public AmiSetupEdit AddRoom()
        {
            int room = RoomToAdd;
            if (room == 0) throw new InvalidOperationException(extension != null ? "The setup pages already have the added room." : "There is no free memory in reach of the setup pages.");
            SlabSection own, next;
            FindNeighbor(slabData, out own, out next);
            var added = Enumerable.Repeat(Filler, room + ExtensionHeader).ToArray();
            ExtensionMark.CopyTo(added, 0);
            Put(added, 4, added.Length);
            int end = next.Start + (int)next.Size;
            var edit = new AmiSetupEdit { Slab = slabData.Take(end).Concat(added).Concat(slabData.Skip(end)).ToArray(), Language = languageData };
            BitConverter.GetBytes(0x80000000u | (uint)(next.Size + added.Length)).CopyTo(edit.Slab, next.Entry + 4);

            AmiSetup after;
            try { after = Parse(edit.Slab, edit.Language); }
            catch (FormatException ex) { throw new InvalidOperationException("The changed setup could not be read back. Nothing was changed. " + ex.Message, ex); }
            if (!after.RoomAdded || after.FreeBytes != FreeBytes + room || !after.Items.Select(i => i.Offset).SequenceEqual(Items.Select(i => i.Offset)) ||
                !after.Pages.Select(p => p.Offset).SequenceEqual(Pages.Select(p => p.Offset)) || !after.code.Take(code.Length).SequenceEqual(code))
                throw new InvalidOperationException("The changed setup did not read back correctly. Nothing was changed.");
            edit.Changes.Add(string.Format("added {0} bytes of room for setup pages at {1:X5}h ({2} bytes free now)", room, next.End, after.FreeBytes));
            return edit;
        }
    }
}
