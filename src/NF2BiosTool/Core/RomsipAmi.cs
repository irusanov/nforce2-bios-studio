using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Setup settings that change the ROMSIP tables of an AMI BIOS (ASRock K7NF2-RAID). The tables lie in the boot block, where the
    /// chipset reads them at reset, one per FSB strap. The BIOS writes its flash chip during POST anyway, when it keeps new DMI or
    /// configuration data, so the code here (Tests/RomsipAmi.asm) uses the same functions. AmiRegisterWrites puts it behind the
    /// late register writes and calls it first at checkpoint 90h.
    ///
    /// The three tables for 133, 166 and 200 MHz are made from copies kept in front of them (AmiBios.SetRomsipCopies) and the
    /// settings in CMOS; when the flash holds something else, the 4 KB with the tables are written and the board restarts. Auto in
    /// all settings, also after CMOS was cleared, brings the BIOS's own tables back. The table for 100 MHz never changes: a board
    /// that doesn't start with a changed table still does with the FSB jumpers at 100 MHz.
    /// </summary>
    public static partial class RomsipAmi
    {
        internal const int SectorSize = 0x1000, TablesAt = 0xC00;   // in the last but one sector of the flash
        private const int CallAt = 0, WriteAt = 4, ChipAt = 8, FoundAt = 10, UnitAt = 12, BufferAt = 14, ListAt = 16;
        private const int FirstByte = 0x10;       // 00-07h signature and fixed bytes, 08-0Fh the FSB codes

        /// <summary>What the code needs from the BIOS, offsets in F000.</summary>
        internal sealed class Places { public int Open, Write, Chip, Found, Unit; }

        /// <summary>Why this BIOS can't write its tables from POST, null when it can.</summary>
        public static string Problem(byte[] slab)
        {
            try { Find(slab); return null; }
            catch (FormatException ex) { return ex.Message; }
            catch (IndexOutOfRangeException) { return Unknown; }
        }

        private const string Unknown = "the flash code of this BIOS is not known.";

        internal static Places Find(byte[] slab)
        {
            int start;
            byte[] post = AmiSetup.Section(slab, "POST_CSEG", out start), bios = AmiSetup.SectionAt(slab, 0xF0000);
            if (post == null || bios == null || bios.Length != 0x10000) throw new FormatException(Unknown);
            // POST: call F000:open / mov di,found / mov di,gs:[di] / mov ax,di / add ax,2 / mov fs:[..],ax / mov ax,di / add ax,4
            int open = Only(post, "9A ? ? 00 F0 BF ? ? 65 8B 3D 8B C7 83 C0 02 64 A3 ? ? 8B C7 83 C0 04 64 A3");
            // mov bp,fs:[..] / push ecx / call F000:write / pop ecx
            int write = Only(post, "64 8B 2E ? ? 66 51 9A ? ? 00 F0 66 59 66 60 9C");
            var p = new Places { Open = Word(post, open + 1), Found = Word(post, open + 6), Write = Word(post, write + 8) };
            // F000:write: call near / retf; the function takes the flash address in ESI, the data in EDI, and calls cs:[bp]
            int near = p.Write + 3 + (short)Word(bios, p.Write + 1);
            if (bios[p.Write] != 0xE8 || bios[p.Write + 3] != 0xCB ||
                Only(bios, "0F A8 06 1E 66 57 66 56 66 87 FE E8 ? ? 6A 00 1F 6A 00 07 0E 0F A9 E8 ? ? 2E FF 56 00 E8 ? ? 66 5E 66 5F 1F 07 0F A9 C3") != near) throw new FormatException(Unknown);
            // the list of chip families, the JEDEC one first; its detection keeps name, command and sector size
            int list = Word(bios, Only(bios, "BB ? ? 66 2E 8B 3F 66 83 FF FF 74") + 1), unit = Only(bios, "2E 89 1E ? ? 2E 88 0E ? ? 2E 89 3E ? ? 61 C3");
            p.Chip = Word(bios, list);
            p.Unit = Word(bios, unit + 13);
            if (Word(bios, unit + 3) != p.Chip + 8 || Word(bios, Only(bios, "BF ? ? 66 2E 8B 07 66 2E 89 05") + 1) != p.Found) throw new FormatException(Unknown);
            return p;
        }

        /// <summary>The place of a pattern that must be there once.</summary>
        private static int Only(byte[] d, string pattern)
        {
            int found = FindOnly(d, pattern);
            if (found < 0) throw new FormatException(Unknown);
            return found;
        }

        /// <summary>The same, -1 when the pattern is not there or more than once.</summary>
        internal static int FindOnly(byte[] d, string pattern)
        {
            var what = pattern.Split(' ').Select(x => x == "?" ? -1 : Convert.ToInt32(x, 16)).ToArray();
            int found = -1;
            for (int i = 0; i + what.Length <= d.Length; i++)
            {
                int k = 0;
                while (k < what.Length && (what[k] < 0 || d[i + k] == what[k])) k++;
                if (k < what.Length) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }

        private static int Word(byte[] d, int o) { return d[o] | d[o + 1] << 8; }

        #region Stored tables

        /// <summary>Tables a setting can choose from: they lie behind the copies in the sector.</summary>
        public const int MaxProfiles = (TablesAt - StoredAt) / StoredSize;
        private const int CountAt = 9, StoredAt = 0x310, StoredFrom = 0x10, StoredSize = Romsip.TableSize - StoredFrom;
        private const int BoardAt = 0x50, BoardSize = 8;    // bytes the board keeps, as Award does

        /// <summary>
        /// The setting that chooses a stored table is kept with the register writes as a write to table offset 0, where no setting may
        /// write. Its value is the number of the table.
        /// </summary>
        internal static NftAction Chooser() { return new NftAction { PciAddress = NftAction.MakeRomsipAddress(0, false), WriteMask = 0xFFFFFFFF, Multiplier = 1 }; }
        internal static bool IsChooser(NftAction a) { return a.IsRomsip && a.Register == 0; }
        internal static bool IsChooser(NftField f) { return f.Actions.Any(IsChooser); }

        /// <summary>The list for the code, the choice of a stored table first, as the other settings change the chosen one.</summary>
        internal static byte[] Encode(IEnumerable<NftField> fields)
        {
            var list = new List<byte>();
            var all = fields.ToList();
            foreach (var chooser in all.Where(IsChooser))
            {
                var c = chooser.Clone();
                if (c.Lut.Count > 0 || c.Actions.Count != 1) throw new InvalidOperationException("The setting that chooses a ROMSIP table can't write anything else.");
                c.Actions[0].PciAddress = NftAction.MakeRomsipAddress(4, false);
                var entry = RomsipProfiles.EncodeOverrides(new[] { c });
                entry[5] = 0;
                list.AddRange(entry.Take(entry.Length - 1));
            }
            var others = RomsipProfiles.EncodeOverrides(all.Where(f => !IsChooser(f)));
            if (others == null) list.Add(0); else list.AddRange(others);
            return list.ToArray();
        }

        /// <summary>The stored tables. Bytes 00-0Fh are those of the 200 MHz table, as only the rest is kept.</summary>
        internal static List<byte[]> ReadProfiles(byte[] sector)
        {
            var result = new List<byte[]>();
            if (!HasCopies(sector)) return result;
            for (int i = 0; i < sector[CountAt] && i < MaxProfiles; i++)
                result.Add(Enumerable.Range(0, Romsip.TableSize).Select(k => (byte)~(k < StoredFrom ? sector[CopiesAt + 2 * Romsip.TableSize + k] : sector[StoredAt + i * StoredSize + k - StoredFrom])).ToArray());
            return result;
        }

        /// <summary>The sector with these stored tables; it has the copies already.</summary>
        internal static byte[] WriteProfiles(byte[] sector, IList<byte[]> tables)
        {
            if (tables.Count > MaxProfiles) throw new InvalidOperationException(string.Format("There is room for {0} stored ROMSIP tables.", MaxProfiles));
            var r = (byte[])sector.Clone();
            Array.Clear(r, StoredAt, TablesAt - StoredAt);
            r[CountAt] = (byte)tables.Count;
            for (int i = 0; i < tables.Count; i++)
                for (int k = StoredFrom; k < Romsip.TableSize; k++) r[StoredAt + i * StoredSize + k - StoredFrom] = (byte)~tables[i][k];
            return Balance(r, sector);
        }

        #endregion

        /// <summary>Why a setting can't change the tables of an AMI image, null when it can.</summary>
        public static string SettingProblem(IEnumerable<NftAction> writes)
        {
            return writes.Any(w => w.IsRomsip && w.Register < FirstByte) ? "They change ROMSIP bytes 00h-0Fh, which hold the signature and the FSB of the table" : null;
        }

        /// <summary>The code with its list and buffer; it runs at offset 0 of its segment.</summary>
        internal static byte[] Build(byte[] slab, IEnumerable<NftField> fields, out int entry)
        {
            var p = Find(slab);
            var list = Encode(fields);
            int buffer = Code.Length + list.Length + 15 & ~15;
            var d = new byte[buffer + SectorSize];
            Code.CopyTo(d, 0);
            list.CopyTo(d, Code.Length);
            foreach (var x in new[] { new[] { CallAt, p.Open }, new[] { WriteAt, p.Write }, new[] { ChipAt, p.Chip }, new[] { FoundAt, p.Found }, new[] { UnitAt, p.Unit },
                new[] { BufferAt, buffer }, new[] { ListAt, Code.Length } })
            {
                d[x[0]] = (byte)x[1];
                d[x[0] + 1] = (byte)(x[1] >> 8);
            }
            entry = Entry;
            return d;
        }

        #region The sector

        private static readonly byte[] Mark = { (byte)'$', (byte)'N', (byte)'F', (byte)'R', 1 };
        private const int MarkAt = 4, CopiesAt = 0x10, Changing = 3 * Romsip.TableSize, LiveAt = TablesAt + Romsip.TableSize;

        internal static bool HasCopies(byte[] sector) { return Mark.SequenceEqual(sector.Skip(MarkAt).Take(Mark.Length)); }

        /// <summary>The sector is free except for the four tables, or has the copies already.</summary>
        internal static bool IsFree(byte[] sector) { return HasCopies(sector) || sector.Take(TablesAt).All(b => b == 0); }

        /// <summary>The sector with copies of its tables; the sum of its dwords stays the same.</summary>
        internal static byte[] AddCopies(byte[] sector)
        {
            var r = (byte[])sector.Clone();
            Mark.CopyTo(r, MarkAt);
            for (int i = 0; i < Changing; i++) r[CopiesAt + i] = (byte)~r[LiveAt + i];
            return Balance(r, sector);
        }

        /// <summary>The sector as the BIOS had it: the tables from the copies, zeros in front.</summary>
        internal static byte[] RemoveCopies(byte[] sector)
        {
            var r = (byte[])sector.Clone();
            for (int i = 0; i < Changing; i++) r[LiveAt + i] = (byte)~sector[CopiesAt + i];
            Array.Clear(r, 0, TablesAt);
            return r;
        }

        /// <summary>The copies follow an edit of the tables, byte by byte: a read back image may hold tables changed from Setup.</summary>
        internal static byte[] FollowEdit(byte[] before, byte[] after)
        {
            var r = (byte[])after.Clone();
            for (int i = 0; i < Changing; i++) if (before[LiveAt + i] != after[LiveAt + i]) r[CopiesAt + i] = (byte)~after[LiveAt + i];
            return r;
        }

        /// <summary>What the code must leave in the flash for these CMOS bytes: the reference for the check.</summary>
        internal static byte[] Expected(byte[] sector, byte[] list, Func<int, byte> cmos)
        {
            if (!HasCopies(sector)) return sector;
            var r = (byte[])sector.Clone();
            var stored = ReadProfiles(sector);
            // on a table of zeros only the choice of a stored table writes to offset 0
            uint choice = BitConverter.ToUInt32(RomsipProfiles.Patch(new byte[Romsip.TableSize], list, cmos), 0);
            for (int t = 0; t < 3; t++)
            {
                var table = sector.Skip(CopiesAt + t * Romsip.TableSize).Take(Romsip.TableSize).Select(b => (byte)~b).ToArray();
                var signature = table.Take(4).ToArray();
                if (choice > 0 && choice <= stored.Count)
                    for (int k = StoredFrom; k < table.Length; k++) if (k < BoardAt || k >= BoardAt + BoardSize) table[k] = stored[(int)choice - 1][k];
                table = RomsipProfiles.Patch(table, list, cmos);
                signature.CopyTo(table, 0);
                table.CopyTo(r, LiveAt + t * Romsip.TableSize);
            }
            return Balance(r, sector);
        }

        private static byte[] Balance(byte[] r, byte[] like)
        {
            uint sum = 0;
            for (int i = 0; i < SectorSize; i += 4) sum = unchecked(sum + BitConverter.ToUInt32(like, i) - BitConverter.ToUInt32(r, i));
            BitConverter.GetBytes(unchecked(BitConverter.ToUInt32(r, 0) + sum)).CopyTo(r, 0);
            return r;
        }

        #endregion
    }
}
