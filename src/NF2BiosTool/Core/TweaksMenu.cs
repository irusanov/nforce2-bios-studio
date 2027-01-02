using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// A custom setup page ("Advanced Tweaks" by default) in an Award 6.00PG BIOS (nForce2 boards), and the patches
    /// that make room for it. Everything is found by structure, not by fixed addresses:
    ///
    /// - The item range table (F000, pairs of start/end words) and the range holding the main menu entries
    ///   ("main range"; NF7 v27: F000:01EB-03AD).
    /// - Relocation: the main range is copied to the largest free (zero) area of the F000 segment (NF7 v27:
    ///   F000:6D90), where new records can be appended. Moved with it: its range table entry, the copy of its
    ///   sub-range after the table, item pointers in $ml$/$SpeCR/$SpeXY lists, and the awardext.rom
    ///   'mov bx, imm16' references to $SpeCR items (Load Defaults). The old records stay in place unchanged,
    ///   so a reference that was not moved still reads a valid record.
    /// - Submenu: a "[Press Enter]" record on a page the user picks opens a page ID no item uses. Custom items
    ///   already in the main range that the chosen set defines (the X1 mod's tRC..Slew Rate) move onto the new page.
    /// - Texts go into the last string group of _EN_CODE.BIN (a new group is made when that slot is empty).
    ///
    /// Every patch checks what it finds and refuses to run when the structure is not as expected.
    /// </summary>
    public static class TweaksMenu
    {
        internal const int ExtensionRendererLimit = 4096;
        public const string DefaultLabel = "Advanced Tweaks";
        public const int RecordSize = SetupItem.RecordSize;
        private const int F = 0x10000;

        /// <summary>Zero bytes kept free after the last record of the relocated range.</summary>
        internal const int Margin = 16;
        // Experimental fallback for a short blank tail before the Phoenix header.
        // Leave the main records and their code references in place.
        private const int ExtraStart = 0xE000 - Margin - 4 * RecordSize;
        // $PIR at DEB0 ends at DF80. The following word is the routing
        // payload length used by the PCI BIOS. Never consume that word.
        private const int PackedStart = 0xDF82;
        // An extension without a range of its own: the entry and its defaults are in hidden blank lines, and the Enter list
        // and callback here, in the empty space in front of E000h.
        private const int SlotList = 0xDF84;
        internal const int SlotListEnd = 0xDFFE;
        private const int PackedEnd = PackedStart + 5 * RecordSize;
        // Only use the tail following a complete Award $PIR and its length word.
        // Some builds place the same table earlier, leaving a longer tail.
        internal static int RoutingTail(byte[] sys)
        {
            if (Encoding.ASCII.GetString(sys,F+0xE000,6)!="Phoeni") return -1;
            for (int p=0xDFD0;p>=0xD000;p-=16)
            {
                if (W(sys,F+p)!=0x5024 || W(sys,F+p+2)!=0x5249 || W(sys,F+p+4)!=0x100) continue;
                int n=W(sys,F+p+6);
                if (n<48 || n%16!=0 || p+n+2>0xE000 || W(sys,F+p+n)!=n-32) return -1;
                return p+n+2;
            }
            return -1;
        }

        // Scan backwards from the fixed footer. Stop at the first protected
        // byte, retaining the original placement if only that much space fits.
        internal static int FindDispatchStart(byte[] sys, byte[] ext, int latest, int end, int stride)
        {
            int tail=RoutingTail(sys);
            if (ext==null || ext.Length==0 || tail<0 || latest<tail+Margin ||
                !IsZero(sys,F+tail,F+0xE000)) return -1;
            var setup=AwardSetup.Parse(sys,null);
            var pointers=new HashSet<int>(ListItemPointers(sys).Select(p=>(int)W(sys,F+p)));
            int start=-1;
            for (int p=end-1;p>=tail+Margin;p--)
            {
                if (pointers.Contains(p) || setup.Ranges.Any(r=>r.Key<=p && r.Value>=p) ||
                    CodeRefs(sys,ext,p,setup,true).Count!=0) break;
                if (p<=latest && (latest-p)%stride==0) start=p;
            }
            return start;
        }

        private static bool HasRoutingBoundary(byte[] sys)
        {
            return Encoding.ASCII.GetString(sys, F + 0xDEB0, 4) == "$PIR" &&
                W(sys, F + 0xDEB4) == 0x100 && W(sys, F + 0xDEB6) == 0xD0 &&
                W(sys, F + 0xDF80) == 0xB0 && Encoding.ASCII.GetString(sys, F + 0xE000, 6) == "Phoeni";
        }
        private static readonly byte[] ExtraTag = Encoding.ASCII.GetBytes("NFT4");
        // An extra range in any other empty area of F000: this tag and the end of the area sit in front of its first record.
        private static readonly byte[] AreaTag = Encoding.ASCII.GetBytes("NFT5");
        private const int AreaHeader = 6;

        /// <summary>The range table entry of an extra range in an empty F000 area and the bounds of that area, or 0.</summary>
        private static int FindArea(byte[] sys, IEnumerable<int> entries, out int start, out int end)
        {
            foreach (int p in entries)
            {
                start = W(sys, F + p) - AreaHeader;
                if (start < 0 || !sys.Skip(F + start).Take(AreaTag.Length).SequenceEqual(AreaTag)) continue;
                end = W(sys, F + start + AreaTag.Length);
                if ((start & 1) == 0 && (end & 1) == 0 && end >= start + AreaHeader + Margin) return p;
            }
            start = end = 0;
            return 0;
        }

        /// <summary>Where the current values block of an extra range can be.</summary>
        internal static void ExtraBounds(byte[] sys, out int first, out int end)
        {
            first = PackedStart;
            end = 0xE000;
            for (int p = F; (p = Find(sys, p, F + 0x10000, AreaTag, 0, AreaTag.Length)) >= 0; p++)
            {
                int stop = W(sys, p + AreaTag.Length);
                if (((p | stop) & 1) != 0 || stop < p - F + AreaHeader + Margin) continue;
                first = p - F + AreaHeader;
                end = stop;
                return;
            }
        }
        // Keep original bytes in an unreferenced language trailer. No stock
        // range is moved or shortened when a hidden record is repurposed.
        private static readonly byte[] SlotTag = Encoding.ASCII.GetBytes("NFT-SLOTS1");

        private static bool Blank(byte[] record, byte[] sys, byte[] lang)
        {
            if (W(record, 0) != 8 || W(record, 4) != 0xFFFF || W(record, 6) != 0 ||
                record[8] != 0xFD || W(record, 9) == 0 || !IsZero(record, 11, 17) ||
                !IsZero(record, 19, RecordSize)) return false;
            var text = RawTextOf(sys, lang, W(record, 2));
            return text != null && text.Length > 0 && text.All(c => c == 32);
        }

        private static void DetectBlanks(State st, AwardSetup setup, byte[] sys, byte[] lang)
        {
            if (lang == null) return;
            int tag = Find(lang, 0, lang.Length, SlotTag, 0, SlotTag.Length);
            if (tag < 0 && st.Relocated) return;
            var pairs = SubRangePairs(sys, st.RangeTable);
            var slots = setup.Items.Where(i => i.SubPage == 0 && pairs.Any(p =>
                i.Offset >= W(sys, F + p) && i.Offset + RecordSize <= W(sys, F + p + 2))).ToList();
            if (tag < 0)
            {
                foreach (var item in slots)
                    if (Blank(sys.Skip(F + item.Offset).Take(RecordSize).ToArray(), sys, lang))
                        st.Candidates.Add(item.Offset);
                return;
            }
            int pos = tag + SlotTag.Length;
            if (pos + 3 > lang.Length) return;
            int count = lang[pos++], end = pos + count * (RecordSize + 2);
            if (count == 0 || end + 2 > lang.Length || Crc16.Compute(lang, tag, end - tag) != W(lang, end)) return;
            var originals = new Dictionary<int, byte[]>();
            while (pos < end)
            {
                int off = W(lang, pos);
                var record = lang.Skip(pos + 2).Take(RecordSize).ToArray();
                if (originals.ContainsKey(off) || !slots.Any(i => i.Offset == off) && !SetupItem.IsExtensionDefaults(sys, F + off) || !Blank(record, sys, lang)) return;
                originals.Add(off, record);
                pos += RecordSize + 2;
            }
            foreach (var pair in originals)
            {
                int off = pair.Key;
                st.Blanks.Add(off, pair.Value);
                if (sys.Skip(F + off).Take(RecordSize).SequenceEqual(pair.Value)) st.Available.Add(off);
                else if (!SetupItem.IsExtensionDefaults(sys, F + off) && UpperCmos.IsReal(sys[F + off + 8]) && W(sys, F + off + 9) != 0)
                    st.Reused.Add(off, pair.Value);
            }
            if (!st.Relocated && (st.NoRoom || st.AreaStart > 0))
            {
                st.BlanksOnly = true;
                st.Unsupported = null;
            }
        }

        public static List<int> ReusableSlots(byte[] sys, byte[] lang, byte[] ext)
        {
            var st = Detect(sys, lang);
            if (ext == null || ext.Length == 0 || st.Relocated || st.BlanksOnly) return new List<int>();
            var setup = AwardSetup.Parse(sys, lang);
            var pointers = new HashSet<int>(ListItemPointers(sys).Select(p => W(sys, F + p)));
            return st.Candidates.Where(o => !pointers.Contains(o) && CodeRefs(sys, ext, o, setup).Count == 0).ToList();
        }

        /// <summary>A hidden blank line of the BIOS that is, or can become, a slot for a setting. There is nothing to remove from it.</summary>
        public static bool IsEmptySlot(State st, int offset) { return st.Available.Contains(offset) || st.Candidates.Contains(offset); }

        public static void EnableBlankSlots(byte[] sys, ref byte[] lang, byte[] ext)
        {
            var st = Detect(sys, lang);
            var slots = ReusableSlots(sys, lang, ext);
            if ((!st.ExtraRange && !st.NoRoom) || slots.Count == 0 || slots.Count > 255)
                throw new InvalidOperationException("No verified hidden setup slots for this layout.");
            var data = new List<byte>(SlotTag) { (byte)slots.Count };
            foreach (int off in slots)
            {
                data.Add((byte)off);
                data.Add((byte)(off >> 8));
                data.AddRange(sys.Skip(F + off).Take(RecordSize));
            }
            int crc = Crc16.Compute(data.ToArray());
            data.Add((byte)crc);
            data.Add((byte)(crc >> 8));
            if (lang.Length + data.Count > 65535) throw new InvalidOperationException("No space for the original setup records.");
            var updated = lang.Concat(data).ToArray();
            if (st.ExtraRange) Relocate(sys, ext);
            lang = updated;
        }

        public sealed class PageInfo
        {
            public int Id { get; set; }
            public string Title { get; set; }
            public int Items { get; set; }
            public override string ToString() { return string.Format("{0} (page {1})", Title, Id); }
        }

        /// <summary>The custom page Detect reports as State.Page (a page ID; 0 or unknown = the first one).</summary>
        public static int SelectedPage { get; set; }

        // Detect must see the tentative page while edits are made on copies.
        // Publish that selection only after the modules have been accepted.
        internal sealed class PageSelectionEdit : IDisposable
        {
            private readonly int original = SelectedPage;
            private bool committed;
            public void Commit() { committed = true; }
            public void Dispose() { if (!committed) SelectedPage = original; }
        }

        public sealed class CustomPage
        {
            public int Record { get; set; }
            public int Page { get; set; }
            public int HostPage { get; set; }
            public string Label { get; set; }
            public override string ToString() { return Label + " (page " + Page + ")"; }
        }

        public sealed class State
        {
            /// <summary>Why the patches can't be applied to this BIOS, or null.</summary>
            public string Unsupported { get; set; }

            public int RangeTable { get; set; } = -1;
            /// <summary>Offset in F000 of the main range's (start, end) pair in the range table.</summary>
            public int RangeEntry { get; set; } = -1;
            public int RangeStart { get; set; }
            public int RangeEnd { get; set; }
            public int ExtensionOffset { get; internal set; } = -1;
            /// <summary>The installed extension's Enter list ($SpeCR). It follows the entry, or is at SlotList with the entry in a hidden slot.</summary>
            internal int ExtensionList = -1;
            internal int ExtensionStub { get { return ExtensionList + 12; } }
            internal bool ExtensionInSlots { get { return Blanks.ContainsKey(ExtensionOffset); } }
            public int MainPage { get; set; }
            public bool Tabbed { get; set; }
            /// <summary>The main menu, which holds entries only. With tabs made from it (ClassicTabs) it is still there, but not shown.</summary>
            public bool IsMenu(int page) { return Format.ClassicTabs != null ? page == Format.ClassicTabs.MenuPage : !Tabbed && page == MainPage; }

            public bool Relocated { get; set; }
            public bool ExtraRange { get; set; }
            public bool CanPackExtra { get; internal set; }
            internal bool NoRoom, BlanksOnly;
            /// <summary>The empty F000 area of an extra range that is not at the fixed place in front of E000h; 0 = none.</summary>
            internal int AreaStart, AreaEnd;
            /// <summary>An extra range can still be added, also next to hidden slots already in use.</summary>
            public bool CanAddRange { get { return ExtraRange && !Relocated; } }
            /// <summary>Records an extra range holds.</summary>
            public int ExtraRecords { get { return (CheckEnd - Margin - (Relocated ? RangeStart : FreeStart)) / RecordSize; } }
            internal readonly List<int> Candidates = new List<int>();
            internal readonly List<int> Available = new List<int>();
            internal readonly Dictionary<int, byte[]> Reused = new Dictionary<int, byte[]>();
            /// <summary>Every enabled hidden slot with its original blank record.</summary>
            internal readonly SortedDictionary<int, byte[]> Blanks = new SortedDictionary<int, byte[]>();
            public int FreeSettings => FreeRecords + Available.Count;
            /// <summary>Where the main range was before relocation (the old copy), when relocated.</summary>
            public int OldStart { get; set; } = -1;
            /// <summary>Relocated: new records may be appended up to here.</summary>
            public int Limit { get; set; }
            /// <summary>Not relocated: the free area the range will move to.</summary>
            public int FreeStart { get; set; } = -1;
            public int FreeEnd { get; set; } = -1;

            /// <summary>F000 offsets of the words holding the main range's end.</summary>
            public List<int> EndRefs { get; } = new List<int>();

            public int SubmenuRecord { get; set; } = -1;
            public bool SubmenuPresent { get { return SubmenuRecord >= 0; } }
            /// <summary>The custom page: its ID when present, else the ID Prepare will use.</summary>
            public int Page { get; set; }
            public int HostPage { get; set; }
            public string Label { get; set; }

            /// <summary>All custom pages (each a [Press Enter] entry added by the tool); Page/SubmenuRecord/HostPage/Label are the selected one.</summary>
            public List<CustomPage> CustomPages { get; } = new List<CustomPage>();
            /// <summary>Tabs of a tabbed setup that the tool added (SetupTabs.Add).</summary>
            public List<SetupTab> AddedTabs { get; } = new List<SetupTab>();
            internal HashSet<int> InvalidHosts { get; set; } = new HashSet<int>();
            /// <summary>The page ID a new custom page gets, or -1.</summary>
            public int NextFreePage { get; set; } = -1;
            internal List<int> UnusedPages { get; set; }

            /// <summary>
            /// Whether an item is a setting added by the tool: a record of the relocated main range that is not a copy of a
            /// stock record, with a CMOS value. anyPage: on any page (custom or stock); else on the selected page (Page).
            /// </summary>
            public bool IsSetting(SetupItem it, bool anyPage = false)
            {
                // stock records of the range count when they sit on a custom page (adopted by Prepare, as the X1 mod's DIMM items)
                return ((Relocated && it.Offset >= RangeStart && it.Offset < RangeEnd) || Reused.ContainsKey(it.Offset)) &&
                       (!StockRecords.Contains(it.Offset) || CustomPages.Any(c => c.Page == it.Page)) &&
                       UpperCmos.IsReal(it.CmosIndex) && it.CmosMask != 0 && (anyPage || (HasWorkPage && it.Page == Page));
            }

            public List<SetupItem> CommandRateChoices(AwardSetup setup)
            {
                return setup.Items.Where(i => IsSetting(i, true) && i.UsesCmos && i.CmosMask <= 0xFF &&
                    (i.CmosMask & (i.CmosMask - 1)) == 0)
                    .OrderByDescending(i => i.Page == Page).ThenBy(i => i.Page).ThenBy(i => i.Row).ToList();
            }

            /// <summary>Records of the relocated range that are copies of the stock range (they have a twin in the old copy).</summary>
            public HashSet<int> StockRecords { get; } = new HashSet<int>();
            // Only adopted BIOS records lose their setting identity outside a custom page.
            public bool RequiresCustomPage(SetupItem item)
            {
                return StockRecords.Contains(item.Offset) && IsSetting(item, true);
            }
            /// <summary>SelectedPage is a stock page (not a custom one): settings and sets go there.</summary>
            public bool StockPageSelected { get; set; }
            /// <summary>There is a page to put settings on: a custom page, or a selected stock page (after Make room).</summary>
            public bool HasWorkPage { get { return (Relocated || BlanksOnly) && (SubmenuPresent || StockPageSelected); } }

            public int StringGroup { get; set; } = -1;
            public LayoutFormat Format { get; set; } = LayoutFormat.Standard;
            public List<PageInfo> Pages { get; } = new List<PageInfo>();

            public int FreeRecords { get { return Relocated ? Math.Max(0, (Limit - RangeEnd) / RecordSize) : 0; } }

            /// <summary>Area that must stay zero at run time: start, length.</summary>
            public int CheckStart { get { return ExtraRange && AreaStart > 0 ? AreaStart : ExtraRange ? (RangeStart == PackedStart ? PackedStart : ExtraStart - 6) : Relocated ? RangeStart - 2 : FreeStart - 2; } }
            public int CheckEnd { get { return ExtraRange && AreaStart > 0 ? AreaEnd : ExtraRange ? 0xE000 : Relocated ? Limit + Margin : FreeEnd + Margin; } }
            public string DebugCommand { get { return string.Format("d f000:{0:x4} l {1:x}", CheckStart, CheckEnd - CheckStart); } }
        }

        #region Detect

        public static State Detect(byte[] sys, byte[] lang = null)
        {
            var st = new State();
            if (sys == null || sys.Length != 0x20000)
            {
                st.Unsupported = "The system BIOS is not 128 KB (Award 6.00PG).";
                return st;
            }

            AwardSetup setup;
            try { setup = AwardSetup.Parse(sys, lang); }
            catch (FormatException ex) { st.Unsupported = ex.Message; return st; }
            st.RangeTable = setup.RangeTableOffset;
            st.Format = setup.Format;
            if (lang != null && lang.Length >= 0x14) st.StringGroup = W(lang, 0x10);

            // The root with the most entries identifies the range to relocate.
            // On a tabbed layout it remains an ordinary editable page.
            // Empty tabs still own their page IDs, even when the preview hides them.
            var tabs = SetupTabs.ReadTabs(sys, lang, st.Format);
            var classic = st.Format.ClassicTabs;
            st.Tabbed = tabs.Any(t => setup.Items.Any(i => i.Page == t.Page));
            st.AddedTabs.AddRange(tabs.Where(t => t.Added));
            var opened = new HashSet<int>(setup.Items.Where(i => i.SubPage != 0).Select(i => i.SubPage));
            var roots = setup.Items.Where(i => i.Page != 0 && !opened.Contains(i.Page) && i.SubPage != 0 && i.CmosIndex == 0xFD)
                .GroupBy(i => i.Page).OrderByDescending(g => g.Count()).ToList();
            if (roots.Count == 0 || (!st.Tabbed && roots[0].Count() < 5))
            {
                st.Unsupported = "No main menu (a page of [Press Enter] entries) found in the setup items.";
                return st;
            }
            st.MainPage = classic != null ? classic.MenuPage : roots[0].Key;

            var entries = RangeEntries(sys, st.RangeTable);
            int best = -1, bestCount = 0;
            for (int k = 0; k < entries.Count; k++)
            {
                int a = W(sys, F + entries[k]), b = W(sys, F + entries[k] + 2);
                // Adding entries to a different tab can make it the largest
                // root. Prefer the relocated range and its original page.
                if (st.Tabbed && b - a >= 3 * RecordSize && a >= 2 &&
                    IsZero(sys, F + a - 2, F + a) && sys[F + a + 8] == 0xFD)
                {
                    int old = FindTwins(sys, F + a, 3, st.Format);
                    if (old >= F && !setup.Ranges.Any(r => old < F + r.Value && old + 3 * RecordSize > F + r.Key))
                    {
                        int page = st.Format.Page(W(sys, old + 0x11));
                        if (tabs.Any(t => t.Page == page))
                        {
                            st.MainPage = page;
                            best = k;
                            break;
                        }
                    }
                }
                int n = setup.Items.Count(i => i.Offset >= a && i.Offset < b && i.Page == st.MainPage);
                if (n > bestCount) { best = k; bestCount = n; }
            }
            if (best < 0)
            {
                st.Unsupported = "The main menu entries are in no item range.";
                return st;
            }
            st.RangeEntry = entries[best];
            st.RangeStart = W(sys, F + st.RangeEntry);
            st.RangeEnd = W(sys, F + st.RangeEntry + 2);
            st.EndRefs.Add(st.RangeEntry + 2);
            foreach (var p in SubRangePairs(sys, st.RangeTable))
                if (W(sys, F + p + 2) == st.RangeEnd && W(sys, F + p) >= st.RangeStart) st.EndRefs.Add(p + 2);

            // The compact layout has no room for an in-band tag. Recognize
            // only the matching range descriptor and both stock boundaries.
            int extra = entries.FirstOrDefault(p => W(sys, F + p) == PackedStart && HasRoutingBoundary(sys));
            bool packed = extra != 0;
            if (!packed) extra = entries.FirstOrDefault(p => W(sys, F + p) == ExtraStart);
            bool tail = extra != 0 && (packed || sys.Skip(F + ExtraStart - 6).Take(4).SequenceEqual(ExtraTag));
            int areaStart, areaEnd;
            if (!tail) extra = FindArea(sys, entries, out areaStart, out areaEnd);
            else areaStart = areaEnd = 0;
            if (extra != 0)
            {
                st.ExtraRange = st.Relocated = true;
                st.AreaStart = areaStart;
                st.AreaEnd = areaEnd;
                st.RangeEntry = extra;
                st.RangeStart = W(sys, F + extra);
                st.RangeEnd = W(sys, F + extra + 2);
                st.EndRefs.Clear();
                st.EndRefs.Add(extra + 2);
                st.Limit = packed ? PackedEnd : st.CheckEnd - Margin;
                int block=LiveValues.ExtraBlock(sys,st.RangeStart,st.CheckEnd);
                if (block>=0) st.Limit=Math.Min(st.Limit,block-Margin);
                if (st.RangeEnd < st.RangeStart || (st.RangeEnd - st.RangeStart) % RecordSize != 0 ||
                    st.RangeEnd > st.Limit || !IsZero(sys, F + st.RangeEnd, F + (block<0 ? st.CheckEnd : block)) ||
                    (block>=0 && W(sys,F+st.CheckEnd-2)!=0))
                    st.Unsupported = "The extra setup range overlaps other data.";
            }
            // Relocated when the first record also sits somewhere else (the old copy stays in place)
            // (records compared as twins: labels, page and row may have been edited since)
            int found = FindTwins(sys, F + st.RangeStart, Math.Min(3, (st.RangeEnd - st.RangeStart) / RecordSize), st.Format);
            if (!st.ExtraRange && found >= 0 && IsZero(sys, F + st.RangeStart - 2, F + st.RangeStart))
            {
                st.Relocated = true;
                st.OldStart = found - F;
                int z = st.RangeEnd;
                while (z < 0x10000 && sys[F + z] == 0) z++;
                st.Limit = Math.Max(st.RangeEnd, z - Margin);
            }
            else if (!st.ExtraRange)
            {
                // the largest zero run of F000 outside every item range
                int size = st.RangeEnd - st.RangeStart;
                int bs = -1, be = -1;
                for (int i = 0; i < 0x10000;)
                {
                    if (sys[F + i] != 0) { i++; continue; }
                    int s = i;
                    while (i < 0x10000 && sys[F + i] == 0) i++;
                    if (i - s > be - bs && !setup.Ranges.Any(r => r.Key < i && r.Value > s)) { bs = s; be = i; }
                }
                if (bs >= 0)
                {
                    st.FreeStart = (bs + 2 + 1) & ~1;
                    st.FreeEnd = be - Margin;
                }
                if (bs < 0 || st.FreeEnd - st.FreeStart < size + 4 * RecordSize)
                {
                    int unused = entries.FirstOrDefault(p => W(sys, F + p) == W(sys, F + p + 2));
                    // 8RDA3I Pro and 8RDA6+ Pro: the space in front of E000h is twice as long as the fixed range there
                    int gap = 0xE000;
                    while (gap > 0 && sys[F + gap - 1] == 0) gap--;
                    if (0xE000 - gap >= 2 * (0xE000 - ExtraStart) && !setup.Ranges.Any(r => r.Key < 0xE000 && r.Value > gap))
                    {
                        bs = gap;
                        be = 0xE000;
                        st.FreeStart = (bs + 2 + 1) & ~1;
                    }
                    else gap = -1;
                    if (unused != 0 && gap < 0 && Encoding.ASCII.GetString(sys, F + 0xE000, 6) == "Phoeni" &&
                        IsZero(sys, F + ExtraStart - 6, F + 0xE000) &&
                        !setup.Ranges.Any(r => r.Key < 0xE000 && r.Value >= ExtraStart - 6))
                    {
                        st.ExtraRange = true;
                        st.RangeEntry = unused;
                        st.FreeStart = ExtraStart;
                        st.CanPackExtra = HasRoutingBoundary(sys) && IsZero(sys, F + PackedStart, F + 0xE000) &&
                            !setup.Ranges.Any(r => r.Key < 0xE000 && r.Value >= PackedStart);
                        st.FreeEnd = 0xE000 - Margin;
                    }
                    else if (unused != 0 && bs >= 0 && (be & ~1) - st.FreeStart >= AreaHeader + 3 * RecordSize + Margin)
                    {
                        // The main menu does not fit there, but new records do, as a range of their own.
                        st.ExtraRange = true;
                        st.RangeEntry = unused;
                        st.AreaStart = st.FreeStart;
                        st.AreaEnd = be & ~1;
                        st.FreeStart += AreaHeader;
                        st.FreeEnd = st.AreaEnd - Margin;
                    }
                    else { st.NoRoom = true; st.Unsupported = string.Format("No free area in the F000 segment big enough for the main item range ({0} bytes) plus new settings.", size + 4 * RecordSize); }
                }
            }

            DetectBlanks(st, setup, sys, lang);
            // Page list (for the host choice) and the custom page
            var titles = new Dictionary<int, string>();
            foreach (var it in setup.Items.Where(i => i.SubPage != 0 && i.CmosIndex == 0xFD))
                if (!titles.ContainsKey(it.SubPage)) titles[it.SubPage] = Clean(it.Name);
            if (!st.Tabbed) titles[st.MainPage] = "Main menu";
            foreach (var tab in tabs) titles[tab.Page] = tab.Label;
            foreach (var g in setup.Items.Where(i => i.Page != 0 && (classic == null || i.Page != classic.MenuPage)).GroupBy(i => i.Page).OrderBy(g => g.Key))
            {
                string t;
                if (!titles.TryGetValue(g.Key, out t) || string.IsNullOrEmpty(t)) t = "Page " + g.Key;
                st.Pages.Add(new PageInfo { Id = g.Key, Title = t, Items = g.Count() });
            }

            // Custom pages: entries in the relocated range that are not original main range records (those still have a
            // twin in the old copy), opening a page no other entry opens
            int oldCount = st.ExtraRange ? 0 : (st.RangeEnd - st.RangeStart) / RecordSize + 64;
            if (st.Relocated)
                for (int r = st.RangeStart; r + RecordSize <= st.RangeEnd; r += RecordSize)
                    for (int k = 0; k < oldCount; k++)
                    {
                        int twin = F + st.OldStart + k * RecordSize;
                        if (twin + RecordSize > F + 0x10000 || (twin + RecordSize > F + st.RangeStart && twin < F + st.RangeEnd)) break;
                        if (IsTwin(sys, twin, F + r, st.Format)) { st.StockRecords.Add(r); break; }
                    }
            foreach (var it in setup.Items.Where(i => st.Relocated && i.Offset >= st.RangeStart && i.Offset < st.RangeEnd && i.CmosIndex == 0xFD && i.SubPage != 0).OrderBy(i => i.Offset))
            {
                int t = it.SubPage;
                if (t == st.MainPage || it.Page == t) continue;
                bool stock = false;
                for (int k = 0; k < oldCount && !stock; k++)
                {
                    int twin = F + st.OldStart + k * RecordSize;
                    if (twin + RecordSize > F + 0x10000 || (twin + RecordSize > F + st.RangeStart && twin < F + st.RangeEnd)) break;
                    stock = IsTwin(sys, twin, F + it.Offset, st.Format);
                }
                if (stock) continue;
                if (setup.Items.Any(i => i.SubPage == t && i.Offset != it.Offset)) continue;
                if (st.CustomPages.Any(c => c.Page == t)) continue;
                st.CustomPages.Add(new CustomPage { Record = it.Offset, Page = t, HostPage = it.Page, Label = Clean(it.Name) });
            }
            var sel = st.CustomPages.FirstOrDefault(c => c.Page == SelectedPage);
            if (sel == null && (st.Relocated || st.BlanksOnly) && SelectedPage != 0 && !st.IsMenu(SelectedPage) && st.Pages.Any(x => x.Id == SelectedPage))
            {
                // a stock page (Xtreme Tweaker, Advanced Chipset...) takes settings and sets too
                st.StockPageSelected = true;
                st.Page = SelectedPage;
                var host = setup.Items.FirstOrDefault(i => i.CmosIndex == 0xFD && i.SubPage == SelectedPage);
                st.HostPage = host != null && (classic == null || host.Page != classic.MenuPage) ? host.Page : classic != null ? classic.Tabs[0].Page : st.MainPage;
                st.Label = titles.ContainsKey(SelectedPage) ? titles[SelectedPage] : "Page " + SelectedPage;
            }
            if (sel == null && !st.StockPageSelected) sel = st.CustomPages.FirstOrDefault();
            if (sel != null)
            {
                st.SubmenuRecord = sel.Record;
                st.Page = sel.Page;
                st.HostPage = sel.HostPage;
                st.Label = sel.Label;
                st.InvalidHosts = ReachablePages(setup, sel.Page);
            }
            {
                var used = new HashSet<int>(setup.Items.Select(i => i.Page).Concat(opened).Concat(tabs.Select(t => t.Page)));
                // 9-12 may be screens drawn by code; prefer IDs above the highest stock page group
                int maxPage = Math.Min(st.Format.MaxPage, st.Format.MaxTarget);
                var free = Enumerable.Range(13, Math.Max(0, maxPage - 12)).Where(p => !used.Contains(p)).ToList();
                if (free.Count == 0) free = Enumerable.Range(1, maxPage).Where(p => !used.Contains(p)).ToList();
                st.UnusedPages = free;
                var defaultsPages = new HashSet<int>();
                for (int p = st.RangeEnd - 2 * RecordSize; p >= st.RangeStart && SetupItem.IsExtensionDefaults(sys, F + p); p -= RecordSize)
                    defaultsPages.Add(st.Format.Page(W(sys, F + p + 0x11)));
                st.NextFreePage = free.Where(p => !defaultsPages.Contains(p)).DefaultIfEmpty(-1).First();
            }
            if (sel == null && !st.StockPageSelected)
            {
                if (st.NextFreePage < 0) st.Unsupported = st.Unsupported ?? "Every setup page ID is in use.";
                else st.Page = st.NextFreePage;
                st.HostPage = classic != null ? classic.Tabs[0].Page : st.MainPage;
            }
            // The extension's Enter list and callback immediately follow its launcher.
            // Its controls live outside the native ranges and own additional CMOS bits.
            int entry = F + st.RangeEnd;
            if (st.Relocated && st.RangeEnd >= RecordSize && entry + 20 <= sys.Length &&
                Encoding.ASCII.GetString(sys,entry,6) == "$SpeCR" && W(sys,entry+6)==1 &&
                W(sys,entry+8)==st.RangeEnd-RecordSize && W(sys,entry+10)==st.RangeEnd+12 &&
                W(sys,entry+12)==0x1E9C && W(sys,entry+14)==0x6006)
            {
                st.Limit = st.RangeEnd;
                st.ExtensionOffset = st.RangeEnd - RecordSize;
                st.ExtensionList = st.RangeEnd;
                st.Unsupported = "The Setup extension occupies the remaining item area. Select the extension in the Setup editor to edit its pages.";
            }
            entry = F + SlotList;
            if (st.BlanksOnly && Encoding.ASCII.GetString(sys, entry, 6) == "$SpeCR" && W(sys, entry + 6) == 1 &&
                st.Blanks.ContainsKey(W(sys, entry + 8)) && W(sys, entry + 10) == SlotList + 12 && StubUsesModule(sys, entry + 12))
            {
                st.ExtensionOffset = W(sys, entry + 8);
                st.ExtensionList = SlotList;
                st.Unsupported = "The Setup extension uses the hidden slots. Select the extension in the Setup editor to edit its pages.";
            }
            return st;
        }

        /// <summary>F000 offsets of the (start, end) pairs of the range table.</summary>
        private static List<int> RangeEntries(byte[] sys, int table)
        {
            var list = new List<int>();
            int p = table;
            while (p + 4 <= 0x10000)
            {
                int a = W(sys, F + p);
                if (a == 0xFFFF) break;
                if (a == 0) { p += 2; continue; }
                list.Add(p);
                p += 4;
            }
            return list;
        }

        private static int RangeTableEnd(byte[] sys, int table)
        {
            int p = table;
            while (p + 2 <= 0x10000 && W(sys, F + p) != 0xFFFF) p += W(sys, F + p) == 0 ? 2 : 4;
            return p;
        }

        /// <summary>
        /// After the table's FFFFh: word, word = table offset, count, count x (start, end) sub-ranges
        /// (NF7 v27: F000:2235 2200h, 2203h, 1, 0330h-03ADh). Returns the pair offsets, or none.
        /// </summary>
        private static List<int> SubRangePairs(byte[] sys, int table)
        {
            var list = new List<int>();
            int t = RangeTableEnd(sys, table);
            if (t + 8 > 0x10000 || W(sys, F + t + 4) != table) return list;
            int n = W(sys, F + t + 6);
            if (n > 16) return list;
            for (int i = 0; i < n; i++) list.Add(t + 8 + 4 * i);
            return list;
        }

        /// <summary>Offsets in F000 of the item-pointer words of $ml$, $SpeCR and $SpeXY lists.</summary>
        private static List<int> ListItemPointers(byte[] sys)
        {
            var list = new List<int>();
            foreach (var sig in new[] { "$ml$", "$SpeCR", "$SpeXY" })
            {
                byte[] s = Encoding.ASCII.GetBytes(sig);
                for (int i = Find(sys, F, F + 0x10000, s, 0, s.Length); i >= 0; i = Find(sys, i + 1, F + 0x10000, s, 0, s.Length))
                {
                    int p = i + s.Length, count, first;
                    if (sig == "$ml$")
                    {
                        // "$ml$", 0, count, pairs   or   "$ml$", count, pairs
                        if (W(sys, p) == 0) { count = W(sys, p + 2); first = p + 4; }
                        else { count = W(sys, p); first = p + 2; }
                    }
                    else { count = W(sys, p); first = p + 2; }
                    if (count > 64 || first + 4 * count > F + 0x10000) continue;
                    for (int k = 0; k < count; k++) list.Add(first + 4 * k - F);
                }
            }
            return list;
        }

        #endregion

        #region Relocation

        /// <summary>
        /// Gives back an extra range without records, left over from a removed page, when the five-record form fits in its place:
        /// that one has 25 bytes more, which a Setup extension needs on the MSI K7N2 Delta2.
        /// </summary>
        internal static void ReleaseEmptyRange(byte[] sys)
        {
            var st = Detect(sys);
            if (st.Unsupported != null || !st.Relocated || !st.ExtraRange || st.AreaStart > 0 || st.RangeStart != ExtraStart || st.RangeEnd != ExtraStart) return;
            var copy = sys.ToArray();
            Array.Clear(copy, F + ExtraStart - 6, 6);
            int empty = W(sys, F + st.RangeEntry - 4);          // the end of the range before it: still an empty range, outside the area
            PutW(copy, F + st.RangeEntry, empty);
            PutW(copy, F + st.RangeEntry + 2, empty);
            var after = Detect(copy);
            if (after.Unsupported == null && !after.Relocated && after.CanPackExtra && after.RangeEntry == st.RangeEntry) copy.CopyTo(sys, 0);
        }

        /// <summary>
        /// Copies the main item range to the free area and moves every reference to it that is known.
        /// Returns a description of what was moved.
        /// </summary>
        public static List<string> Relocate(byte[] sys, byte[] awardext, bool packExtra = false)
        {
            var st = Detect(sys);
            if (st.Unsupported != null) throw new InvalidOperationException(st.Unsupported);
            if (st.Relocated) throw new InvalidOperationException("The main item range is already relocated.");
            if (packExtra && (!st.CanPackExtra || awardext == null || awardext.Length == 0))
                throw new InvalidOperationException("The five-record setup area could not be verified.");
            if (st.ExtraRange)
            {
                var setup = AwardSetup.Parse(sys, null);
                int start = packExtra ? PackedStart : st.CheckStart;
                if (ListItemPointers(sys).Any(p => W(sys, F + p) >= start && W(sys, F + p) < st.CheckEnd))
                    throw new InvalidOperationException("A setup list references the proposed extra setup area.");
                for (int p = start; p < st.CheckEnd; p++)
                    if (CodeRefs(sys, awardext, p, setup, true).Count != 0 && (st.AreaStart == 0 || AreaRefs(sys, awardext, p, setup)))
                        throw new InvalidOperationException("BIOS code references the proposed extra setup area.");
                NameTexts(sys, awardext, st);
                if (packExtra)
                {
                    PutW(sys, F + st.RangeEntry, PackedStart);
                    PutW(sys, F + st.RangeEntry + 2, PackedStart);
                    return new List<string> { "Enabled a compact setup range for five records. The main menu stays in place." };
                }
                Array.Copy(st.AreaStart > 0 ? AreaTag : ExtraTag, 0, sys, F + st.CheckStart, ExtraTag.Length);
                if (st.AreaStart > 0) PutW(sys, F + st.AreaStart + AreaTag.Length, st.AreaEnd);
                PutW(sys, F + st.RangeEntry, st.FreeStart);
                PutW(sys, F + st.RangeEntry + 2, st.FreeStart);
                return new List<string> { string.Format("Enabled an extra setup range for {0} records at F000:{1:X4}. The main menu stays in place.", st.ExtraRecords, st.FreeStart) };
            }
            int size = st.RangeEnd - st.RangeStart;
            int to = st.FreeStart, delta = to - st.RangeStart;
            if (!IsZero(sys, F + to - 2, F + st.FreeEnd + Margin)) throw new InvalidOperationException("The free area is not empty.");

            var log = new List<string>();
            Func<int, bool> isRecord = v => v >= st.RangeStart && v < st.RangeEnd && (v - st.RangeStart) % RecordSize == 0;

            // pointer lists in F000 (before anything moves)
            var listPtrs = ListItemPointers(sys).Where(p => isRecord(W(sys, F + p))).ToList();
            var specrTargets = new HashSet<int>(listPtrs.Select(p => W(sys, F + p)));

            // awardext: mov bx, imm16 with a pointer to one of those items
            var extHits = new List<int>();
            if (awardext != null)
                for (int i = 1; i + 2 <= awardext.Length; i++)
                    if (awardext[i - 1] == 0xBB && specrTargets.Contains(W(awardext, i))) extHits.Add(i);

            Array.Copy(sys, F + st.RangeStart, sys, F + to, size);
            log.Add(string.Format("moved item range F000:{0:X4}-{1:X4} ({2} records) to F000:{3:X4}; the old records stay as they are",
                st.RangeStart, st.RangeEnd, size / RecordSize, to));

            PutW(sys, F + st.RangeEntry, to);
            PutW(sys, F + st.RangeEntry + 2, st.RangeEnd + delta);
            foreach (var p in SubRangePairs(sys, st.RangeTable))
            {
                int a = W(sys, F + p), b = W(sys, F + p + 2);
                if (a >= st.RangeStart && b <= st.RangeEnd && a < b)
                {
                    PutW(sys, F + p, a + delta);
                    PutW(sys, F + p + 2, b + delta);
                    log.Add(string.Format("sub-range copy at F000:{0:X4}", p));
                }
            }
            foreach (var p in listPtrs) PutW(sys, F + p, W(sys, F + p) + delta);
            if (listPtrs.Count > 0)
                log.Add(string.Format("{0} item pointers in $ml$/$Spe lists ({1})", listPtrs.Count, string.Join(", ", listPtrs.Select(p => "F000:" + p.ToString("X4")))));
            foreach (var i in extHits) PutW(awardext, i, W(awardext, i) + delta);
            if (extHits.Count > 0)
                log.Add(string.Format("{0} 'mov bx' references in awardext.rom ({1})", extHits.Count, string.Join(", ", extHits.Select(i => (i - 1).ToString("X") + "h"))));
            return log;
        }

        #endregion

        #region Submenu

        /// <summary>
        /// Adds the [Press Enter] entry (label, on hostPage) that opens the custom page, and moves custom items already
        /// in the main range whose CMOS bits are in adopt (X1: tRC..Slew Rate, adopted for the X1 set) onto it.
        /// The BIOS must be relocated.
        /// </summary>
        public static List<string> AddSubmenu(byte[] sys, ref byte[] lang, int hostPage, string label, ICollection<KeyValuePair<int, int>> adopt = null)
        {
            var st = Detect(sys, lang);
            if (st.Unsupported != null) throw new InvalidOperationException(st.Unsupported);
            if (!st.Relocated) throw new InvalidOperationException("Relocate the main item range first.");
            if (st.FreeRecords < 1) throw new InvalidOperationException("No room for the submenu entry.");
            if (st.NextFreePage < 0) throw new InvalidOperationException("Every setup page ID is in use.");
            st.Page = st.NextFreePage;
            if (st.CustomPages.Count != 0) adopt = null;
            label = CheckLabel(label);
            // the host is a page with items, or a custom page (which may still be empty)
            if (!st.Pages.Any(p => p.Id == hostPage) && !st.CustomPages.Any(c => c.Page == hostPage))
                throw new ArgumentException("Page " + hostPage + " has no items.");
            if (hostPage == st.Page) throw new ArgumentException("A page can't open itself.");

            var setup = AwardSetup.Parse(sys, lang);
            var log = new List<string>();
            int page = st.Page;

            // custom items already in the main range move onto the new page
            var moved = setup.Items.Where(i => i.Offset >= st.RangeStart && i.Offset < st.RangeEnd && i.UsesCmos && i.Page != 0 && i.SubPage == 0 &&
                                               adopt != null && adopt.Any(a => a.Key == i.CmosIndex && a.Value == i.CmosMask))
                .OrderBy(i => i.Page).ThenBy(i => i.Row).ToList();
            var vacated = moved.GroupBy(i => i.Page).ToDictionary(g => g.Key, g => g.Select(i => i.Row).OrderBy(r => r).ToList());
            if (moved.Count > 0) log.Add("moved " + string.Join(", ", moved.Select(i => Clean(i.Name))) + " onto the new page");

            // the entry takes the first freed row on the host page, else goes below its last row
            int row;
            List<int> freed;
            if (vacated.TryGetValue(hostPage, out freed))
            {
                row = freed[0];
                freed.RemoveAt(0);
            }
            else
            {
                if (CompactRows(sys, lang, hostPage)) setup = AwardSetup.Parse(sys, lang);
                row = SubmenuRow(setup, hostPage);
            }
            for (int k = 0; k < moved.Count; k++) PutW(sys, F + moved[k].Offset + 0x11, st.Format.Make(page, k, 0));
            foreach (var v in vacated) CloseRows(sys, v.Key, v.Value);

            int first;
            lang = AddStrings(lang, new[] { label }, out first, st.StringGroup);
            var rec = SubmenuTemplate(sys, setup, st);
            if (st.IsMenu(hostPage)) Array.Clear(rec, 0x0B, 6);
            PutW(rec, 0x02, (st.StringGroup << 8) | first);
            PutW(rec, 0x11, st.Format.Make(hostPage, row, page));
            int at = st.RangeEnd;
            Array.Copy(rec, 0, sys, F + at, RecordSize);
            SetEnd(sys, st, at + RecordSize);
            log.Add(string.Format("added '{0}' on {1} row {2}, opening page {3}", label, PageTitle(st, hostPage), row, page));
            SelectedPage = page;
            return log;
        }

        // Include the starting page. Walk stock entries too, and terminate even
        // if the input image already contains a loop.
        private static HashSet<int> ReachablePages(AwardSetup setup, int page)
        {
            var seen = new HashSet<int>();
            var todo = new Queue<int>();
            todo.Enqueue(page);
            while (todo.Count > 0)
            {
                int current = todo.Dequeue();
                if (!seen.Add(current)) continue;
                foreach (var item in setup.Items)
                    if (item.Page == current && item.SubPage != 0) todo.Enqueue(item.SubPage);
            }
            return seen;
        }

        /// <summary>Changes the label and/or the host page of the submenu entry.</summary>
        public static List<string> UpdateSubmenu(byte[] sys, ref byte[] lang, int hostPage, string label)
        {
            var st = Detect(sys, lang);
            if (!st.SubmenuPresent) throw new InvalidOperationException("There is no custom page yet.");
            int row = -1;
            if (hostPage != st.HostPage)
            {
                if (st.InvalidHosts.Contains(hostPage))
                    throw new InvalidOperationException("A submenu cannot be placed on itself or one of its descendants.");
                if (!st.Pages.Any(x => x.Id == hostPage) && !st.CustomPages.Any(c => c.Page == hostPage))
                    throw new ArgumentException("Page " + hostPage + " can't hold the entry.");
                CompactRows(sys, lang, hostPage);
                row = SubmenuRow(AwardSetup.Parse(sys, lang), hostPage);
            }
            label = CheckLabel(label);
            var log = new List<string>();
            int p = F + st.SubmenuRecord;
            if (label != st.Label)
            {
                PutText(sys, ref lang, p + 0x02, Encoding.ASCII.GetBytes(label + "\0"), st.StringGroup);
                log.Add("label: " + label);
            }
            if (hostPage != st.HostPage)
            {
                int oldRow = st.Format.Row(W(sys, p + 0x11));
                PutW(sys, p + 0x11, st.Format.Make(hostPage, row, st.Page));
                CloseRows(sys, st.HostPage, new List<int> { oldRow });
                log.AddRange(EnsureNotEmpty(sys, ref lang, st.HostPage));
                log.Add(string.Format("moved to {0} row {1}", PageTitle(st, hostPage), row));
            }
            return log;
        }

        /// <summary>
        /// When the last row key of a page is taken (AN7 page 1: "Press F8 to OC on the Fly" sits on key 15, the top of
        /// the wide layout's 4 row bits), renumbers the page's keys 0..n-1 in their current on-screen order (key, then
        /// range/record order), so an entry can be appended below. The page looks the same. False when nothing changed
        /// or the page has too many items for distinct keys.
        /// </summary>
        public static bool CompactRows(byte[] sys, byte[] lang, int page)
        {
            var setup = AwardSetup.Parse(sys, lang);
            var rank = new Dictionary<int, int>();
            for (int k = 0; k < setup.Items.Count; k++) if (!rank.ContainsKey(setup.Items[k].Offset)) rank[setup.Items[k].Offset] = k;
            var onPage = setup.Items.Where(i => i.Page == page).OrderBy(i => i.Row).ThenBy(i => rank[i.Offset]).ToList();
            if (onPage.Count == 0 || onPage.Max(i => i.Row) < setup.Format.MaxRow || onPage.Count > setup.Format.MaxRow) return false;
            SetPageOrder(sys, lang, page, onPage.Select(i => i.Offset).ToList());
            return true;
        }

        private static int SubmenuRow(AwardSetup setup, int page)
        {
            int row = setup.Items.Where(i => i.Page == page).Select(i => i.Row).DefaultIfEmpty(-1).Max() + 1;
            if (row > setup.Format.MaxRow)
                throw new InvalidOperationException("No room to append a submenu on page " + page + ". Move an item or choose another page.");
            return row;
        }

        private static string CheckLabel(string label)
        {
            label = (label ?? "").Trim();
            if (label.Length == 0) throw new ArgumentException("The submenu needs a label.");
            if (label.Length > 30) throw new ArgumentException("The label is longer than 30 characters.");
            if (label.Any(c => c < 0x20 || c > 0x7E)) throw new ArgumentException("The label must be plain ASCII.");
            return label;
        }

        private static string PageTitle(State st, int page)
        {
            var p = st.Pages.FirstOrDefault(x => x.Id == page);
            return p != null ? p.Title : "page " + page;
        }

        /// <summary>A [Press Enter] record copied from an existing submenu entry below the main menu, or a default.</summary>
        private static byte[] SubmenuTemplate(byte[] sys, AwardSetup setup, State st)
        {
            var src = setup.Items.Where(i => i.CmosIndex == 0xFD && i.SubPage != 0 && i.Page != st.MainPage && i.Page != 0 && i.FlagPointer == 0xFFFF)
                .FirstOrDefault(i => (i.FirstOption ?? "").IndexOf("Enter", StringComparison.OrdinalIgnoreCase) >= 0);
            var r = new byte[RecordSize];
            if (src != null) Array.Copy(sys, F + src.Offset, r, 0, RecordSize);
            else
            {
                PutW(r, 0x04, 0xFFFF);
                r[0x08] = 0xFD;
                PutW(r, 0x09, 0x0001);
            }
            PutW(r, 0x00, 0);
            for (int i = 0x13; i < RecordSize; i++) r[i] = 0;
            return r;
        }

        /// <summary>Moves the rows of a page below each freed row up, closing the gaps.</summary>
        private static void CloseRows(byte[] sys, int page, List<int> freed)
        {
            if (freed.Count == 0) return;
            var setup = AwardSetup.Parse(sys, null);
            foreach (var it in setup.Items.Where(i => i.Page == page))
            {
                int shift = freed.Count(f => f < it.Row);
                if (shift > 0) PutW(sys, F + it.Offset + 0x11, it.Format.Make(it.Page, it.Row - shift, it.SubPage));
            }
        }

        private static void SetEnd(byte[] sys, State st, int end)
        {
            foreach (var p in st.EndRefs) PutW(sys, F + p, end);
        }

        #endregion

        #region Strings

        /// <summary>Next free row on the custom page.</summary>
        public static int NextRow(AwardSetup setup, int page)
        {
            var rows = setup.Items.Where(it => it.Page == page).Select(it => it.Row).ToList();
            return rows.Count == 0 ? 0 : Math.Min(setup.Format.MaxRow, rows.Max() + 1);
        }

        /// <summary>Appends strings to the end of the language module as consecutive entries of a group.</summary>
        public static byte[] AddStrings(byte[] lang, IList<string> strings, out int firstIndex, int group)
        {
            foreach (var s in strings)
                if (s.Any(c => c < 0x20 || c > 0x7E)) throw new ArgumentException("Strings must be plain ASCII: " + s);
            return AddEntries(lang, strings.Select(s => Encoding.ASCII.GetBytes(s + "\0")).ToList(), out firstIndex, group);
        }

        /// <summary>
        /// Appends raw entries (each with its own terminator) as consecutive entries of a group. The group's pointer
        /// table is moved to the end of the file when it has no room; an empty group slot (pointer 0) gets a new table.
        /// </summary>
        public static byte[] AddEntries(byte[] lang, IList<byte[]> entries, out int firstIndex, int group)
        {
            if (lang == null || lang.Length < 0x14) throw new InvalidOperationException("No string module.");
            if (group < 0 || group > W(lang, 0x10)) throw new InvalidOperationException("String group " + group + " is not in _EN_CODE.BIN.");
            int gp = W(lang, 0x12 + 2 * group);
            int count = gp == 0 ? 0 : W(lang, gp);
            firstIndex = count;
            if (count + entries.Count > 0xFF) throw new InvalidOperationException(string.Format("String group {0:X2}h would have more than 255 entries.", group));

            // The group's table is the last thing in the file (as this method leaves it): put the new strings where it
            // is and the grown table after them, instead of leaving an old copy of the table behind on every call.
            bool tableLast = gp != 0 && gp + 2 + 2 * count == lang.Length;
            if (group == LastGroup(lang))
            {
                lang = (byte[])lang.Clone();
                MoveEmptyText(lang);
            }
            var data = new List<byte>(tableLast ? lang.Take(gp) : lang);
            var offsets = new List<int>();
            foreach (var e in entries)
            {
                offsets.Add(data.Count);
                data.AddRange(e);
            }
            if (tableLast)
            {
                if (data.Count % 2 != 0) data.Add(0);
                int moved = data.Count;
                data.AddRange(lang.Skip(gp).Take(2 + 2 * count));
                data.AddRange(new byte[2 * entries.Count]);
                if (data.Count > 0xFFFF) throw new InvalidOperationException("_EN_CODE.BIN would pass 64 KB.");
                var grown = data.ToArray();
                PutW(grown, 0x12 + 2 * group, moved);
                for (int i = 0; i < entries.Count; i++) PutW(grown, moved + 2 + 2 * (count + i), offsets[i]);
                PutW(grown, moved, count + entries.Count);
                return grown;
            }

            // Room in place? The table may grow into zero bytes up to the end of the file.
            int tableEnd = gp + 2 + 2 * (count + entries.Count);
            bool inPlace = gp != 0 && tableEnd <= lang.Length && IsZero(lang, gp + 2 + 2 * count, tableEnd);
            if (!inPlace)
            {
                if (data.Count % 2 != 0) data.Add(0);
                int newGp = data.Count;
                data.Add((byte)count);
                data.Add((byte)(count >> 8));
                for (int i = 0; i < count; i++)
                {
                    int p = W(lang, gp + 2 + 2 * i);
                    data.Add((byte)p);
                    data.Add((byte)(p >> 8));
                }
                data.AddRange(new byte[2 * entries.Count]);
                gp = newGp;
            }

            if (data.Count > 0xFFFF) throw new InvalidOperationException("_EN_CODE.BIN would pass 64 KB.");
            var result = data.ToArray();
            if (!inPlace) PutW(result, 0x12 + 2 * group, gp);
            for (int i = 0; i < entries.Count; i++) PutW(result, gp + 2 + 2 * (count + i), offsets[i]);
            PutW(result, gp, count + entries.Count);
            return result;
        }

        /// <summary>
        /// The pointer of the last group is 0 in a stock module, and so is what follows it. On boards with 15 groups (Gigabyte 7N400 Pro2)
        /// the BIOS's own empty text starts right there: with a table in that group, every menu entry and info line without a value shows the two bytes
        /// of its address as text ("[~`]"). Points such entries to the zeros behind the pointer, in place. False if there was nothing to move.
        /// </summary>
        internal static bool MoveEmptyText(byte[] lang)
        {
            if (lang == null || lang.Length < 0x14) return false;
            int last = W(lang, 0x10), slot = 0x12 + 2 * last, empty = slot + 2;
            if (empty >= lang.Length || lang[empty] != 0) return false;
            bool moved = false;
            for (int g = 0; g < last; g++)
            {
                int table = W(lang, 0x12 + 2 * g);
                if (table <= slot || table + 2 > lang.Length || table + 2 + 2 * W(lang, table) > lang.Length) continue;
                for (int i = 0; i < W(lang, table); i++)
                {
                    int at = table + 2 + 2 * i, text = W(lang, at);
                    if (text != slot && text != slot + 1) continue;
                    PutW(lang, at, empty);
                    moved = true;
                }
            }
            return moved;
        }

        /// <summary>Repairs a module where older versions put the group's table without moving the empty text. Null if it is fine.</summary>
        internal static byte[] RepairEmptyText(byte[] lang)
        {
            if (lang == null || lang.Length < 0x14) return null;
            int slot = 0x12 + 2 * LastGroup(lang);
            if (slot + 2 > lang.Length || W(lang, slot) == 0) return null;
            var copy = (byte[])lang.Clone();
            return MoveEmptyText(copy) ? copy : null;
        }

        #endregion

        #region Editing items

        /// <summary>An item of the custom page as the editor shows it.</summary>
        public sealed class ItemDef
        {
            public string Name { get; set; }
            public string Help { get; set; }
            public int CmosIndex { get; set; }
            public int CmosMask { get; set; }
            public List<string> Options { get; } = new List<string>();
            public int Row { get; set; }

            /// <summary>
            /// Above 0: a typed number 0..KeyInMax (item kind 0Bh, as stock PCI Latency Timer) instead of an option list;
            /// Options is then not used. 0 is still Auto.
            /// </summary>
            public int KeyInMax { get; set; }
            public bool KeyInHex { get; set; }
        }

        /// <summary>Reads an item record (label, help, options) back from the BIOS.</summary>
        public static ItemDef ReadItem(byte[] sys, byte[] lang, int offset)
        {
            int p = F + offset;
            var def = new ItemDef
            {
                Name = Clean(ReadText(sys, lang, W(sys, p + 0x02))),
                CmosIndex = sys[p + 0x08],
                CmosMask = W(sys, p + 0x09),
                Row = LayoutFormat.Current.Row(W(sys, p + 0x11)),
            };
            int help = W(sys, p + 0x17);
            def.Help = ReadHelp(sys, lang, help) ?? "";

            int max = W(sys, p + 0x0F);
            if (IsKeyIn(sys, offset))
            {
                def.KeyInMax = Math.Max(1, max);
                def.KeyInHex = sys[p+1] == 0x07;
                return def;
            }
            int o = TextOffset(lang, W(sys, p + 0x0B));
            byte[] src = o >= 0 ? lang : sys;
            if (o < 0)
            {
                int w = W(sys, p + 0x0B);
                o = w >> 8 > LastGroup(lang) ? F + w : -1;
            }
            for (int i = 0; i <= max && o >= 0 && o < src.Length; i++)
            {
                int e = o;
                while (e < src.Length && src[e] != 0 && src[e] != 1) e++;
                def.Options.Add(Clean(Latin(src, o, e - o)));
                o = e + 1;
            }
            return def;
        }

        /// <summary>
        /// Writes an item: a new record at the end of the main range (offset -1) or the record at offset, in place.
        /// Changed texts are appended to _EN_CODE.BIN; unchanged ones keep their strings. Returns the record offset.
        /// </summary>
        public static int WriteItem(byte[] sys, ref byte[] lang, int offset, ItemDef def, SetupItem previous = null,
            IList<bool> replacementHidden = null, byte[] ext = null)
        {
            var st = Detect(sys, lang);
            if (!st.HasWorkPage) throw new InvalidOperationException("Use Make room first, then pick the page for the setting.");
            string name = (def.Name ?? "").Trim();
            if (name.Length == 0) throw new ArgumentException("The item needs a label.");
            if (def.CmosIndex < 0 || !UpperCmos.IsUsable(def.CmosIndex))
                throw new ArgumentException(UpperCmos.Current != null && UpperCmos.Current.Applied
                    ? string.Format("The CMOS index must be 00h-7Fh or {0:X2}h-{1:X2}h.", UpperCmos.Current.First, UpperCmos.Current.Last)
                    : "The CMOS index must be 00h-7Fh (enable the upper CMOS bank for more).");
            if (def.CmosMask <= 0 || def.CmosMask > 0xFF || !NftRom.IsContiguous((uint)def.CmosMask)) throw new ArgumentException("The CMOS mask must be contiguous bits of one byte.");
            bool keyIn = def.KeyInMax > 0;
            var options = keyIn ? new List<string>() : def.Options.Select(o => (o ?? "").Trim()).ToList();
            int maxValue = def.CmosMask;
            while ((maxValue & 1) == 0) maxValue >>= 1;
            if (keyIn)
            {
                if (def.KeyInMax > maxValue || def.KeyInMax > 999)
                    throw new ArgumentException(string.Format("A typed number up to {0} does not fit: mask {1:X2}h holds at most {2} (and 999 is the limit).", def.KeyInMax, def.CmosMask, maxValue));
            }
            else if (options.Count < 2) throw new ArgumentException("Give at least two options (the first is value 0, Auto).");
            if (options.Any(o => o.Length == 0)) throw new ArgumentException("An option has no text.");
            if (options.Count - 1 > maxValue)
                throw new ArgumentException(string.Format("{0} options need values up to {1}, but mask {2:X2}h holds at most {3}.", options.Count, options.Count - 1, def.CmosMask, maxValue));
            if (def.Row < 0) throw new ArgumentException("Row must not be negative.");
            foreach (var t in new[] { name, def.Help ?? "" }.Concat(options))
                if (t.Any(c => (c < 0x20 || c > 0x7E) && c != '\n' && c != '\r')) throw new ArgumentException("Texts must be plain ASCII: " + t);

            bool isNew = offset < 0;
            bool append = false;
            ItemDef old = null;
            if (isNew)
            {
                // Consume the page's temporary line before appending. Later settings
                // can land at addresses that cannot safely be shifted back down.
                var setup = AwardSetup.Parse(sys, lang);
                var dummy = setup.Items.FirstOrDefault(i => st.HasWorkPage && i.Page == st.Page &&
                    (st.SubmenuPresent || st.Tabbed) &&
                    i.Offset >= st.RangeStart && i.Offset < st.RangeEnd && !st.StockRecords.Contains(i.Offset) &&
                    i.SubPage == 0 && IsLabelLine(sys, i.Offset) && i.Name.Trim() == PlaceholderLabel);
                bool reusable = dummy != null && CodeRefs(sys, ext, dummy.Offset, setup).Count == 0 &&
                    !ListItemPointers(sys).Any(slot => W(sys, F + slot) == dummy.Offset);
                if (!reusable && st.Relocated && st.FreeSettings==0 && ext!=null &&
                    LiveValues.TrySplit(sys,ref lang,ext)) st=Detect(sys,lang);
                append = st.FreeRecords > 0 && (!reusable || ext == null);
                if (append)
                {
                    offset = st.RangeEnd;
                    for (int i = F + offset; i < F + offset + RecordSize; i++)
                        if (sys[i] != 0) throw new InvalidOperationException(string.Format("F000:{0:X4} is not empty.", offset));
                }
                else
                {
                    if (reusable) offset = dummy.Offset;
                    else if (st.Available.Count > 0)
                    {
                        offset = st.Available[0];
                        if (CodeRefs(sys, ext, offset, setup).Count != 0 ||
                            ListItemPointers(sys).Any(slot => W(sys, F + slot) == offset))
                            throw new InvalidOperationException("Firmware references the blank setup record.");
                    }
                    else
                        throw new InvalidOperationException("No room for more items in the relocated range.");
                }
                Array.Copy(MakeRecord(0, 0, 0, 0, 0, 0, 0), 0, sys, F + offset, RecordSize);
            }
            else
            {
                CheckEditable(sys, offset, lang);
                old = ReadItem(sys, lang, offset);
            }

            int p = F + offset;
            var hidden = old != null && old.KeyInMax == 0
                ? ReadItemTextAt(sys, lang, offset).Hidden : new List<bool>();
            if (keyIn && hidden.Any(h => h))
                throw new InvalidOperationException("A typed number allows every value in the range. Show all hidden options before converting this setting.");
            if (options.Count > 0 && hidden.Count >= options.Count && hidden.Take(options.Count).All(h => h))
                throw new InvalidOperationException("Keep at least one visible option.");
            int maximum = keyIn ? def.KeyInMax : options.Count - 1;
            bool moved = old != null && (old.CmosIndex != def.CmosIndex || old.CmosMask != def.CmosMask);
            if (hidden.Count > 0 && hidden[0] && (moved || ReadDefaults(sys, offset).Any(d => d > maximum)))
                throw new InvalidOperationException("Show Auto or select valid defaults before changing this setting.");
            int first;
            // Replace recreates records but leaves the language entries intact.
            // Reuse the owner's label only when the slot and text still match.
            if (isNew && previous != null && previous.CmosIndex == def.CmosIndex &&
                previous.CmosMask == def.CmosMask && Clean(ReadText(sys, lang, previous.NameWord)) == name)
                PutW(sys, p + 0x02, previous.NameWord);
            else if (old == null)
            {
                lang = AddStrings(lang, new[] { name }, out first, st.StringGroup);
                PutW(sys, p + 0x02, (st.StringGroup << 8) | first);
            }
            else if (old.Name != name)
                SetItemText(sys, ref lang, offset, name, null, null);

            if (keyIn)
            {
                PutW(sys, p + 0x0B, 0);
            }
            else if (old == null || old.KeyInMax > 0 || !old.Options.SequenceEqual(options))
            {
                // One entry holding all options back to back, padded to one width so a shorter
                // option overwrites a longer one on screen
                int width = options.Max(o => o.Length);
                var block = new List<byte>();
                IList<bool> flags = previous != null && replacementHidden != null ? replacementHidden : hidden;
                for (int i = 0; i < options.Count; i++)
                {
                    block.AddRange(Encoding.ASCII.GetBytes(options[i].PadRight(width)));
                    block.Add(i < flags.Count && flags[i] ? (byte)1 : (byte)0);
                }
                // Reuse only the previous record's own block. Sharing arbitrary
                // equal strings would couple subsequent visibility edits.
                int at = previous == null || previous.OptionWord == 0 || previous.Min != 0 || previous.Max != maximum
                    ? -1 : TextOffset(lang, previous.OptionWord);
                if (at >= 0 && lang.Skip(at).Take(block.Count).SequenceEqual(block))
                    PutW(sys, p + 0x0B, previous.OptionWord);
                else if (old != null && old.Options.Count > 0 && old.KeyInMax == 0)
                    PutText(sys, ref lang, p + 0x0B, block.ToArray(), st.StringGroup, old.Options.Count);
                else
                {
                    lang = AddEntries(lang, new[] { block.ToArray() }, out first, st.StringGroup);
                    PutW(sys, p + 0x0B, (st.StringGroup << 8) | first);
                }
            }

            string help = (def.Help ?? "").Replace("\r", "").Trim();
            if (old == null || old.Help != help)
            {
                if (help.Length == 0) PutW(sys, p + 0x17, 0);
                else if (previous != null && previous.HelpWord != 0 &&
                    ReadText(sys, lang, previous.HelpWord)?.Replace('\x0B', '\n').Trim() == help)
                    PutW(sys, p + 0x17, previous.HelpWord);
                else
                {
                    var bytes = Encoding.ASCII.GetBytes(help).Select(b => b == (byte)'\n' ? (byte)0x0B : b).ToList();
                    bytes.Add(0);
                    if (old != null && W(sys, p + 0x17) != 0)
                        PutText(sys, ref lang, p + 0x17, bytes.ToArray(), st.StringGroup);
                    else
                    {
                        lang = AddEntries(lang, new[] { bytes.ToArray() }, out first, st.StringGroup);
                        PutW(sys, p + 0x17, (st.StringGroup << 8) | first);
                    }
                }
            }

            int layout = W(sys, p + 0x11);
            // Preserve visibility, read-only status and the blank line. Recompute the item kind below.
            PutW(sys, p + 0x00, isNew ? 0 : W(sys, p + 0x00) & 0x001C);
            PutW(sys, p + 0x04, 0xFFFF);
            PutW(sys, p + 0x06, def.CmosMask);
            sys[p + 0x08] = (byte)def.CmosIndex;
            PutW(sys, p + 0x09, def.CmosMask);
            PutW(sys, p + 0x0D, 0);
            PutW(sys, p + 0x0F, maximum);
            if (keyIn) sys[p + 0x01] = (byte)(def.KeyInHex ? 0x07 : 0x0B); // KEYIN + SHOWNUM + SHOWHEX/DIGIT3
            PutW(sys, p + 0x11, st.Format.Make(st.Page, Math.Min(def.Row, st.Format.MaxRow), 0));
            if (moved)
            {
                // defaults are stored in place (masked); a new slot starts at 0 = Auto
                PutW(sys, p + 0x13, 0);
                PutW(sys, p + 0x15, 0);
            }
            else if (old != null)
            {
                // Reset only defaults that no longer fit the new list or numeric range to Auto.
                foreach (int at in new[] { p + 0x13, p + 0x15 })
                {
                    int word = W(sys, at);
                    if (((word & def.CmosMask) >> Shift(def.CmosMask)) > maximum)
                    {
                        PutW(sys, at, word & ~def.CmosMask);
                    }
                }
            }

            if (append)
            {
                SetEnd(sys, st, offset + RecordSize);
            }
            return offset;
        }

        /// <summary>Deletes an item of the custom page; the records after it in the main range move down one slot.</summary>
        public static void DeleteItem(byte[] sys, int offset, byte[] lang = null)
        {
            CheckEditable(sys, offset, lang);
            ShiftOut(sys, Detect(sys, lang), offset);
            CompactRows(sys);
        }

        /// <summary>Renumbers the rows of the custom page, keeping their order (stock items moved onto it included).</summary>
        public static void CompactRows(byte[] sys)
        {
            var st = Detect(sys);
            var setup = AwardSetup.Parse(sys, null);
            var order = setup.Items.Where(i => i.Page == st.Page).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
            if (order.Count > 0) SetPageOrder(sys, null, st.Page, order);
        }

        /// <summary>
        /// Puts the custom page's items in the given order: the records move so that record order matches (the setup
        /// engine sorts by the row key and keeps record order for equal keys, which matters where the key has few bits),
        /// and the keys are renumbered. Returns the new offset of each item, in the given order.
        /// </summary>
        public static int[] Reorder(byte[] sys, IList<int> offsets, byte[] lang = null)
        {
            foreach (var o in offsets) CheckEditable(sys, o, lang);
            var st = Detect(sys);
            var page = AwardSetup.Parse(sys, null).Items.Where(i => i.Page == st.Page).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
            var slots = offsets.OrderBy(o => o).ToList();
            var records = offsets.Select(o => { var r = new byte[RecordSize]; Array.Copy(sys, F + o, r, 0, RecordSize); return r; }).ToList();
            var result = new int[offsets.Count];
            for (int k = 0; k < offsets.Count; k++)
            {
                Array.Copy(records[k], 0, sys, F + slots[k], RecordSize);
                result[k] = slots[k];
            }
            // the settings take the page positions they had between them; other lines (stock items, labels) stay put
            var mine = new HashSet<int>(offsets);
            int n = 0;
            for (int i = 0; i < page.Count; i++)
                if (mine.Contains(page[i])) page[i] = slots[n++];
            SetPageOrder(sys, null, st.Page, page);
            return result;
        }

        /// <summary>Sets the row of an item (custom page only).</summary>
        public static void SetRow(byte[] sys, int offset, int row, byte[] lang = null)
        {
            CheckEditable(sys, offset, lang);
            var st = Detect(sys);
            PutW(sys, F + offset + 0x11, st.Format.Make(st.Page, Math.Min(row, st.Format.MaxRow), 0));
        }

        /// <summary>
        /// Puts the items of any page (stock too) in the given order by rewriting only their row keys; records do not
        /// move. offsets must list every record shown on the page. The setup engine sorts a page by the key and keeps
        /// range/record order for equal keys, so keys are distinct when the format has room (Standard: 64), otherwise
        /// (AN7: 16 keys) equal keys are used where record order already gives the wanted order. Returns the keys.
        /// </summary>
        public static int[] SetPageOrder(byte[] sys, byte[] lang, int page, IList<int> offsets)
        {
            var setup = AwardSetup.Parse(sys, lang);
            var fmt = setup.Format;
            var onPage = setup.Items.Where(i => i.Page == page).ToList();
            if (onPage.Count == 0 && offsets.Count == 0) return new int[0];
            if (offsets.Count != onPage.Count || offsets.Distinct().Count() != offsets.Count || offsets.Any(o => !onPage.Any(i => i.Offset == o)))
                throw new ArgumentException("The order must list every item of the page once.");

            // rank = position in range/record order (the tie-break)
            var rank = new Dictionary<int, int>();
            for (int k = 0; k < setup.Items.Count; k++) if (!rank.ContainsKey(setup.Items[k].Offset)) rank[setup.Items[k].Offset] = k;

            var keys = new int[offsets.Count];
            if (offsets.Count <= fmt.MaxRow + 1)
            {
                for (int k = 0; k < keys.Length; k++) keys[k] = k;
            }
            else
            {
                int key = 0;
                for (int k = 1; k < keys.Length; k++)
                {
                    if (rank[offsets[k]] < rank[offsets[k - 1]]) key++;
                    keys[k] = key;
                }
                if (key > fmt.MaxRow)
                    throw new InvalidOperationException(string.Format(
                        "This order needs {0} row keys but the layout word has {1} ({2}). Items whose records come earlier in the table can only go before later ones within one key.",
                        key + 1, fmt.MaxRow + 1, fmt));
            }
            for (int k = 0; k < offsets.Count; k++)
            {
                int at = F + offsets[k] + 0x11;
                int layout = W(sys, at);
                PutW(sys, at, fmt.Make(page, keys[k], fmt.Target(layout)));
            }
            return keys;
        }

        /// <summary>
        /// What ties a record to BIOS code: 'mov bx/si/di, imm16', 'cmp bx/si/di, imm16' or 'push imm16' with the
        /// record's offset in the system BIOS or awardext.rom, membership of $ml$/$SpeCR/$SpeXY lists, and
        /// the register field. An empty list means no link was found, not that none exists.
        /// </summary>
        public static List<string> ItemLinks(byte[] sys, byte[] ext, int offset)
        {
            var links = new List<string>();
            var setup = AwardSetup.Parse(sys, null);
            var item = setup.Items.FirstOrDefault(i => i.Offset == offset);
            if (item == null) return links;
            Func<int, bool> inTables = a =>
            {
                int o = a - F;
                return setup.Ranges.Any(r => o >= r.Key - 4 && o < r.Value + 4) || (o >= setup.RangeTableOffset && o < setup.RangeTableOffset + 0x80);
            };
            var refs = CodeRefs(sys, ext, offset, setup);
            if (refs.Count > 0)
                links.Add(string.Format("code refers to the record ({0}: {1}{2})", refs.Count, string.Join(", ", refs.Take(6)), refs.Count > 6 ? ", ..." : ""));
            foreach (int p in ListItemPointers(sys))
                if (W(sys, F + p) == offset) links.Add(string.Format("in a $ml$/$SpeCR/$SpeXY list at F000:{0:X4} (special handling, e.g. presets or menu actions)", p));
            if (item.FlagPointer != 0xFFFF && item.FlagPointer != 0)
                links.Add(string.Format("register field {0:X4}h, mask {1:X4}h", item.FlagPointer, item.FlagBit));
            var shared = item.CmosBytes().SelectMany(c => Enumerable.Range(0, 8).Where(b => (c.Value & (1 << b)) != 0)
                .SelectMany(b => setup.Bits[c.Key, b].Items)).Where(i => i.Offset != offset).Distinct().ToList();
            if (shared.Count > 0) links.Add("shares CMOS bits with " + string.Join(", ", shared.Select(i => i.Name).Distinct()));
            return links;
        }

        /// <summary>
        /// Shows or hides option values of any item: the setup engine skips an option whose string ends with 01h instead
        /// of 00h (stock NF7 v27 hides x23.0/x24.0 of Multiplier Factor that way; the X1 mod shows them). hidden[i] is the
        /// new state of option i. The block is changed in place when no other item uses it, else this item gets a copy.
        /// The current fail-safe and optimized defaults cannot be hidden.
        /// </summary>
        public static List<string> SetOptionsHidden(byte[] sys, ref byte[] lang, int offset, IList<bool> hidden)
        {
            var t = ReadItemText(sys, lang, offset);
            int p = F + offset;
            if (!t.HasOptions) throw new InvalidOperationException("This item has no option list.");
            if (hidden.Count != t.Options.Count) throw new ArgumentException("One flag per option.");
            if (hidden.All(h => h)) throw new ArgumentException("At least one option must stay shown.");
            int min = W(sys, p + 0x0D);
            var defs = ReadDefaults(sys, offset);
            foreach (var d in defs)
                if (d.HasValue && d.Value - min >= 0 && d.Value - min < hidden.Count && hidden[d.Value - min])
                    throw new ArgumentException(string.Format("'{0}' is a default of the item; change the default first.", t.Options[d.Value - min]));
            var log = new List<string>();
            for (int i = 0; i < hidden.Count; i++)
                if (hidden[i] != t.Hidden[i]) log.Add((hidden[i] ? "hid " : "showed ") + t.Options[i]);
            if (log.Count == 0) return log;

            int word = W(sys, p + 0x0B);
            byte[] src;
            int start = TextSource(sys, lang, word, out src, LayoutFormat.Current.TextsInSystemBios(sys, offset));
            // Check both directions: NF7 has option lists starting one string
            // apart, so a preceding list can use our first terminator too.
            var ends = new List<int>();
            int o = start;
            for (int i = 0; i < t.Options.Count; i++)
            {
                while (src[o] != 0 && src[o] != 1) o++;
                ends.Add(o);
                o++;
            }
            bool shared = OtherOptionsOverlap(sys, lang, offset, src, start, o);
            if (!shared)
            {
                for (int i = 0; i < ends.Count; i++) src[ends[i]] = hidden[i] ? (byte)1 : (byte)0;
            }
            else
            {
                var block = new List<byte>();
                o = start;
                for (int i = 0; i < ends.Count; i++)
                {
                    for (int k = o; k < ends[i]; k++) block.Add(src[k]);
                    block.Add(hidden[i] ? (byte)1 : (byte)0);
                    o = ends[i] + 1;
                }
                int first;
                int group = LastGroup(lang);
                lang = AddEntries(lang, new[] { block.ToArray() }, out first, group);
                PutW(sys, p + 0x0B, (group << 8) | first);
                log.Add("(the option strings were shared with other items, so this item got its own copy)");
            }
            return log;
        }

        /// <summary>Flag 0010h of a record: the page shows a blank line above the item.</summary>
        public static bool GetBlankLineAbove(byte[] sys, int offset)
        {
            return (W(sys, F + offset) & 0x0010) != 0;
        }

        /// <summary>
        /// Sets or clears the blank line above an item (record flag 0010h, how stock pages separate their sections, e.g.
        /// "Voltage Control" on X1's Xtreme Tweaker). No record is added.
        /// </summary>
        public static void SetBlankLineAbove(byte[] sys, byte[] lang, int offset, bool on)
        {
            CheckRecord(sys, lang, offset);
            int w = W(sys, F + offset);
            PutW(sys, F + offset, on ? w | 0x0010 : w & ~0x0010);
        }

        /// <summary>
        /// Adds a label line (a heading such as "--- DRAM timings ---", or an empty line when label is empty) to a page, at
        /// position index of the page's order (-1 = at the end). Built like the stock text lines (AN7 "Press F8 to OC on
        /// the Fly", Award "CPU Name Is"): CMOS FDh, flags 0044h, no value, no help. The record goes to the end of the
        /// relocated main range, so it can be removed again like any record there.
        /// </summary>
        public const string PlaceholderLabel = "DUMMY";

        /// <summary>The page of the installed Setup extension's entry while it is taken off for an edit (0 = none): it needs the page.</summary>
        internal static int HeldPage { get; set; }

        /// <summary>
        /// Gives a custom page with no visible line a label line (PlaceholderLabel), so it never opens empty. Stock BIOSes
        /// open pages that only hold show-only lines (AN7 voltages page 36, MSI PC Health), but none opens a page with no
        /// lines at all. An added tab that lost its last line goes instead. Returns what was done.
        /// </summary>
        public static List<string> EnsureNotEmpty(byte[] sys, ref byte[] lang, int page)
        {
            var log = new List<string>();
            var st = Detect(sys, lang);
            var tab = st.AddedTabs.FirstOrDefault(t => t.Page == page);
            if (tab != null && page != HeldPage && !AwardSetup.Parse(sys, lang).Items.Any(i => i.Page == page))
            {
                SetupTabs.Release(sys, tab);
                if (SelectedPage == page) SelectedPage = 0;
                log.Add(string.Format("removed the tab '{0}' (page {1}), it has no lines left", tab.Label, page));
                return log;
            }
            if (!st.CustomPages.Any(c => c.Page == page)) return log;
            if (AwardSetup.Parse(sys, lang).Items.Any(i => i.Page == page && (i.Flags & 0x0008) == 0)) return log;
            AddLabelLine(sys, ref lang, page, PlaceholderLabel);
            log.Add(string.Format("page {0} has no lines yet: added a '{1}' label line (edit or delete it once the page has settings)", page, PlaceholderLabel));
            return log;
        }

        // A batch edit may empty several pages. Wait until all record moves
        // finish before appending anything to the relocated range.
        internal static List<string> EnsureEditedPages(byte[] sys, ref byte[] lang, IEnumerable<int> pages)
        {
            var log = new List<string>();
            var targets = new HashSet<int>(pages);
            var st = Detect(sys, lang);
            foreach (int page in st.CustomPages.Select(c => c.Page).Concat(st.AddedTabs.Select(t => t.Page)).Where(targets.Contains))
                log.AddRange(EnsureNotEmpty(sys, ref lang, page));
            return log;
        }

        /// <summary>Removes the page's PlaceholderLabel line once the page shows something else. Returns what was done.</summary>
        public static List<string> RemovePlaceholder(byte[] sys, byte[] lang, byte[] ext, int page)
        {
            var log = new List<string>();
            var st = Detect(sys, lang);
            if (!st.CustomPages.Any(c => c.Page == page)) return log;
            var onPage = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page && (i.Flags & 0x0008) == 0).ToList();
            var dummies = onPage.Where(i => IsLabelLine(sys, i.Offset) && Clean(i.Name ?? "").Trim('-', ' ') == PlaceholderLabel).ToList();
            if (dummies.Count == 0 || onPage.Count == dummies.Count) return log;
            foreach (var d in dummies.OrderByDescending(i => i.Offset))
            {
                if (CanRemove(sys, lang, ext, d.Offset) != null)
                {
                    // records after it can't move (a code reference matched): hide it instead
                    SetStatus(sys, lang, d.Offset, ItemStatus.Hidden);
                    log.Add(string.Format("hid the '{0}' label line of page {1}", PlaceholderLabel, page));
                    continue;
                }
                RemoveItem(sys, lang, ext, d.Offset);
                log.Add(string.Format("removed the '{0}' label line of page {1}", PlaceholderLabel, page));
            }
            return log;
        }

        public static int AddLabelLine(byte[] sys, ref byte[] lang, int page, string label, int index = -1, bool blankAbove = false)
        {
            var st = Detect(sys, lang);
            if (!st.Relocated) throw new InvalidOperationException("Use Make room (or Prepare BIOS) on the BIOS patches tab first (label lines go into the relocated item range).");
            if (st.FreeRecords < 1) throw new InvalidOperationException("No room for more records in the relocated range.");
            if (st.IsMenu(page)) throw new InvalidOperationException("The main menu holds only menu entries.");
            var setup = AwardSetup.Parse(sys, lang);
            bool custom = st.CustomPages.Any(c => c.Page == page);
            if (page <= 0 || page > st.Format.MaxPage || (!custom && !setup.Items.Any(i => i.Page == page) &&
                !SetupTabs.ReadTabs(sys, lang, st.Format).Any(t => t.Page == page)))
                throw new ArgumentException("Page " + page + " has no items.");
            label = (label ?? "").TrimEnd();
            if (label.Length > 50) throw new ArgumentException("The label is longer than 50 characters.");
            if (label.Any(c => c < 0x20 || c > 0x7E)) throw new ArgumentException("The label must be plain ASCII.");
            if (label.Length == 0) label = " ";

            int at = st.RangeEnd;
            if (!IsZero(sys, F + at, F + at + RecordSize)) throw new InvalidOperationException(string.Format("F000:{0:X4} is not empty.", at));
            int first;
            lang = AddStrings(lang, new[] { label }, out first, st.StringGroup);
            var rec = new byte[RecordSize];
            PutW(rec, 0x00, 0x0044 | (blankAbove ? 0x0010 : 0));
            PutW(rec, 0x02, (st.StringGroup << 8) | first);
            PutW(rec, 0x04, 0xFFFF);
            rec[0x08] = 0xFD;
            PutW(rec, 0x09, 0x0001);
            PutW(rec, 0x11, st.Format.Make(page, 0, 0));
            Array.Copy(rec, 0, sys, F + at, RecordSize);
            SetEnd(sys, st, at + RecordSize);

            var order = setup.Items.Where(i => i.Page == page).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
            order.Insert(index < 0 || index > order.Count ? order.Count : index, at);
            SetPageOrder(sys, lang, page, order);
            return at;
        }

        /// <summary>A label line added by AddLabelLine (or a stock text line of the same shape).</summary>
        public static bool IsLabelLine(byte[] sys, int offset)
        {
            int p = F + offset;
            int kind = W(sys, p) & 0xFFEF;
            return sys[p + 8] == 0xFD && (kind == 0x0044 || kind == 0x0048) &&
                W(sys, p + 0x0B) == 0 && W(sys, p + 0x17) == 0;
        }

        /// <summary>A label line the user added to a page: not a stock text line and not the placeholder of an empty page.</summary>
        public static bool IsOwnLabelLine(State st, byte[] sys, SetupItem item)
        {
            return IsLabelLine(sys, item.Offset) && item.SubPage == 0 && item.Offset >= st.RangeStart && item.Offset < st.RangeEnd &&
                !st.StockRecords.Contains(item.Offset) && (item.Name ?? "").Trim() != PlaceholderLabel;
        }

        public enum ItemStatus { Normal, ShowOnly, Hidden }

        /// <summary>modbin's Enable / Show-Only / Disable: record flags 0004h (shown, can't be changed) and 0008h (not shown).</summary>
        public static ItemStatus GetStatus(byte[] sys, int offset)
        {
            int w = W(sys, F + offset);
            return (w & 0x0008) != 0 ? ItemStatus.Hidden : (w & 0x0004) != 0 ? ItemStatus.ShowOnly : ItemStatus.Normal;
        }

        /// <summary>Gigabyte: the item shows only after Ctrl+F1 on the main menu (flag 0001h, LayoutFormat.CtrlF1).</summary>
        public static bool NeedsCtrlF1(byte[] sys, int offset) { return LayoutFormat.Current.CtrlF1 && (W(sys, F + offset) & 0x0001) != 0; }

        public static void SetCtrlF1(byte[] sys, byte[] lang, int offset, bool on)
        {
            CheckRecord(sys, lang, offset);
            if (LayoutFormat.Current.CtrlF1) PutW(sys, F + offset, W(sys, F + offset) & ~0x0001 | (on ? 1 : 0));
        }

        /// <summary>
        /// Sets an item's status. Normal on a stock show-only or hidden item forces it to show and be changeable (as
        /// modbin did), on Gigabyte also without Ctrl+F1. Runtime dependencies and register programming are left alone.
        /// </summary>
        public static string SetStatus(byte[] sys, byte[] lang, int offset, ItemStatus status)
        {
            CheckRecord(sys, lang, offset);
            int p = F + offset;
            int w = W(sys, p) & ~0x000C;
            if (status == ItemStatus.ShowOnly) w |= 0x0004;
            if (status == ItemStatus.Hidden) w |= 0x0008;
            if (status == ItemStatus.Normal && LayoutFormat.Current.CtrlF1) w &= ~0x0001;
            PutW(sys, p, w);
            return W(sys, p + 0x04) != 0xFFFF && sys[p + 8] != 0xFD
                ? string.Format("The register field remains {0:X4}h. Changing visibility does not disconnect firmware programming.", W(sys, p + 0x04))
                : null;
        }

        /// <summary>
        /// Item kind from the high flag byte: 00h = option list; 03h = number (2 digits; Delay IDE Initial, alarm time);
        /// 0Bh = typed number (3 digits; PCI Latency Timer, AGP Frequency). Other values are special fields (date, memory,
        /// HDD geometry, temperature).
        /// </summary>
        public static int ItemKind(byte[] sys, int offset) { return sys[F + offset + 1]; }

        public static bool IsKeyIn(byte[] sys, int offset)
        {
            int p = F + offset;
            return (sys[p + 1] == 0x0B || sys[p + 1] == 0x03 || sys[p + 1] == 0x07) && W(sys, p + 0x0B) == 0 && UpperCmos.IsReal(sys[p + 8]);
        }

        /// <summary>
        /// Turns an option list into a typed number (kind 0Bh, no option texts, as stock PCI Latency Timer) or back
        /// (option texts "min".."max" are written). The stored CMOS value is the same either way: a typed number shows the
        /// raw value, so 0 = Auto lists read 0. Experimental: modelled on stock items, not tested on a board.
        /// </summary>
        public static List<string> SetKeyIn(byte[] sys, ref byte[] lang, int offset, bool keyIn, int digits = 0)
        {
            var text = ReadItemText(sys, lang, offset);
            int p = F + offset;
            int min = W(sys, p + 0x0D), max = W(sys, p + 0x0F);
            if (!UpperCmos.IsReal(sys[p + 8]) || W(sys, p + 0x09) == 0) throw new InvalidOperationException("Only items with a CMOS value can change type.");
            if (text.NameIsCode) throw new InvalidOperationException("Date and time fields can't change type.");
            var log = new List<string>();
            if (keyIn)
            {
                if (digits != 0 && digits != 2 && digits != 3 && digits != 16) throw new ArgumentException("Choose two or three decimal digits or two hex digits.");
                if (max > (digits == 16 ? 255 : digits == 2 ? 99 : 999)) throw new InvalidOperationException("The selected digit count cannot display the maximum value.");
                byte kind = digits == 16 ? (byte)0x07 : digits == 2 ? (byte)0x03 : (byte)0x0B;
                if (IsKeyIn(sys, offset))
                {
                    if (digits == 0 || sys[p + 1] == kind) return log;
                    sys[p + 1] = kind;
                    log.Add(digits == 16 ? "Changed to hexadecimal input." : "Changed decimal input width to " + digits + " digits.");
                    return log;
                }
                if (sys[p + 1] != 0 || !text.HasOptions) throw new InvalidOperationException("Only plain option lists can become typed numbers.");
                if (text.Hidden.Any(h => h))
                    throw new InvalidOperationException("A typed number allows every value in the range. Show all hidden options before converting this list.");
                sys[p + 1] = kind;
                PutW(sys, p + 0x0B, 0);
                log.Add(string.Format("'{0}' is now a typed number {1}-{2} (was a list: {3})", text.Name, min, max, string.Join(", ", text.Options.Take(8)) + (text.Options.Count > 8 ? ", ..." : "")));
            }
            else
            {
                if (!IsKeyIn(sys, offset)) return log;
                if (max < min || max - min >= 256) throw new InvalidOperationException(string.Format("{0}-{1} is not a valid list range (at most 256 values).", min, max));
                int group = LastGroup(lang);
                int width = max.ToString().Length;
                var block = new List<byte>();
                for (int v = min; v <= max; v++)
                {
                    block.AddRange(Encoding.ASCII.GetBytes(v.ToString().PadLeft(width)));
                    block.Add(0);
                }
                int first = FindUnusedNumberList(sys, lang, group, block);
                if (first < 0) lang = AddEntries(lang, new[] { block.ToArray() }, out first, group);
                sys[p + 1] = 0x00;
                PutW(sys, p + 0x0B, (group << 8) | first);
                log.Add(string.Format("'{0}' is now a list {1}-{2}", text.Name, min, max));
            }
            return log;
        }

        // Switching to a typed number clears the option word. Reuse an abandoned
        // numeric list on conversion back, even after saving and reopening.
        private static int FindUnusedNumberList(byte[] sys, byte[] lang, int group, List<byte> block)
        {
            int gp = W(lang, 0x12 + 2 * group);
            if (gp == 0 || gp + 2 > lang.Length) return -1;
            int count = Math.Min(255, W(lang, gp));
            for (int i = count - 1; i >= 0; i--)
            {
                int word = (group << 8) | i;
                if (word == 0 || gp + 4 + 2 * i > lang.Length) continue;
                int start = TextOffset(lang, word);
                if (start <= 0 || start + block.Count > lang.Length) continue;
                if (lang.Skip(start).Take(block.Count).SequenceEqual(block) && !UsedElsewhere(sys, lang, -1, word))
                    return i;
            }
            return -1;
        }

        /// <summary>
        /// Places in the system BIOS and awardext.rom where code loads, compares or pushes the record's offset
        /// ('mov bx/si/di, imm16', 'cmp bx/si/di, imm16', 'push imm16'), outside the item tables. Also $ml$/$SpeCR/$SpeXY
        /// list entries pointing to it.
        /// </summary>
        public static List<string> CodeRefs(byte[] sys, byte[] ext, int offset, AwardSetup setup = null, bool skipFarReturns = false)
        {
            setup = setup ?? AwardSetup.Parse(sys, null);
            Func<int, bool> inTables = a =>
            {
                int o = a - F;
                return setup.Ranges.Any(r => o >= r.Key - 4 && o < r.Value + 4) || (o >= setup.RangeTableOffset && o < setup.RangeTableOffset + 0x80);
            };
            var refs = new List<string>();
            Action<byte[], string> scan = (d, where) =>
            {
                if (d == null) return;
                byte lo = (byte)offset, hi = (byte)(offset >> 8);
                for (int i = 1; i + 2 < d.Length; i++)
                {
                    if (d[i] != lo || d[i + 1] != hi) continue;
                    byte op = d[i - 1];
                    bool code = op == 0xBB || op == 0xBE || op == 0xBF || op == 0x68 ||
                                (i >= 2 && d[i - 2] == 0x81 && (op == 0xFB || op == 0xFE || op == 0xFF));
                    if (!code || (d == sys && inTables(i))) continue;
                    if (d != sys && op == 0xBE && IsLocalAwardString(d, i, offset)) continue;
                    // push cs / push return IP / push target / jmp far E000:8000
                    // is an E000 return address, not an F000 data reference.
                    if (skipFarReturns && d==sys && i>=2 && i+10<F && op==0x68 &&
                        d[i-2]==0x0E && W(d,i)==i+10 && d[i+2]==0x68 && d[i+5]==0xEA &&
                        W(d,i+6)==0x8000 && W(d,i+8)==0xE000) continue;
                    // The same with push E000h and a register argument: push E000 / push return IP / push / push target / jmp far.
                    if (skipFarReturns && d == sys && i >= 4 && i + 13 < F && op == 0x68 && W(d, i) == i + 13 && d[i - 4] == 0x68 &&
                        W(d, i - 3) == 0xE000 && d[i + 2] == 0x68 && d[i + 5] == 0x68 && d[i + 8] == 0xEA) continue;
                    refs.Add(d == sys ? string.Format("{0}:{1:X4}", i >= F ? "F000" : "E000", (i - 1) & 0xFFFF) : string.Format("{0}+{1:X4}", where, i - 1));
                }
            };
            scan(sys, "system");
            scan(ext, "awardext");
            return refs;
        }

        /// <summary>
        /// Setup looks the texts of a range up in _EN_CODE.BIN only when "$ml$" stands in front of the range's own list. The unused
        /// range has empty lists, on some boards without it: its records would show whatever F000 holds at their string numbers.
        /// </summary>
        private static void NameTexts(byte[] sys, byte[] ext, State st)
        {
            int slot = ext == null ? -1 : LiveValues.ListSlot(ext, st.RangeEntry - st.RangeTable, out _, out _);
            int list = slot < 0 ? 0 : W(sys, F + slot);
            byte[] mark = Encoding.ASCII.GetBytes("$ml$");
            if (list > 4 && sys.Skip(F + list - 4).Take(4).SequenceEqual(mark)) return;
            if (list > 4 && W(sys, F + slot + 2) == list + 2 && !IsZero(sys, F + list - 4, F + list) && IsZero(sys, F + list, F + list + 8))
            {
                // code right in front of the lists: they move up to make room for the mark
                list += 4;
                PutW(sys, F + slot, list);
                PutW(sys, F + slot + 2, list + 2);
            }
            if (list <= 4 || W(sys, F + slot + 2) != list + 2 || !IsZero(sys, F + list - 4, F + list + 4))
                throw new InvalidOperationException("The text list of the unused setup range could not be verified.");
            mark.CopyTo(sys, F + list - 4);
        }

        /// <summary>
        /// Whether code really refers to an address in an empty F000 area. CodeRefs looks at single bytes, and over a few hundred
        /// addresses some match by chance: the end of a near call in front of another instruction, letters of a text, and tables of
        /// awardext itself, which has data at the same offset in its own segment.
        /// </summary>
        internal static bool AreaRefs(byte[] sys, byte[] ext, int offset, AwardSetup setup)
        {
            foreach (var d in new[] { sys, ext })
                for (int i = 4; d != null && i + 2 < d.Length; i++)
                {
                    if (W(d, i) != offset) continue;
                    byte op = d[i - 1];
                    bool compare = d[i - 2] == 0x81 && (op == 0xFB || op == 0xFE || op == 0xFF);
                    if (!compare && op != 0xBB && op != 0xBE && op != 0xBF && op != 0x68) continue;
                    if (d == sys && setup.Ranges.Any(r => i - F >= r.Key - 4 && i - F < r.Value + 4)) continue;
                    // call rel16 / mov si,text: the "opcode" is the high byte of the distance
                    if (!compare && d[i - 3] == 0xE8 && (d[i] == 0xBE || d[i] == 0xBB || d[i] == 0xBF)) continue;
                    if (InText(d, i)) continue;
                    // push cs / push return / push target / jmp far: the return address
                    if (op == 0x68 && d[i - 2] == 0x0E && i + 10 < d.Length && offset == ((i + 10) & 0xFFFF) && d[i + 2] == 0x68 && d[i + 5] == 0xEA) continue;
                    // mov cx,68xxh / call far F000:....
                    if (op == 0x68 && d[i - 3] == 0xB9 && d[i] == 0x9A && i + 5 < d.Length && W(d, i + 3) == 0xF000) continue;
                    if (d == ext && offset + 16 <= d.Length && !IsZero(d, offset, offset + 16)) continue;
                    return true;
                }
            return false;
        }

        private static bool InText(byte[] d, int at)
        {
            int a = at - 1, b = at;
            while (a >= 0 && d[a] >= 0x20 && d[a] < 0x7F) a--;
            while (b < d.Length && d[b] >= 0x20 && d[b] < 0x7F) b++;
            return b - a > 10 && a >= 0 && b < d.Length && d[b] == 0;
        }

        // Awardext display routine: push ds / push cs / pop ds / mov si,local
        // / call near service stub / pop ds. DS alone is insufficient evidence:
        // require the local data following RET and the Award service trampoline.
        private static bool IsLocalAwardString(byte[] ext, int operand, int data)
        {
            if (operand < 4 || operand + 6 > ext.Length ||
                ext[operand - 4] != 0x1E || ext[operand - 3] != 0x0E || ext[operand - 2] != 0x1F ||
                ext[operand + 2] != 0xE8 || ext[operand + 5] != 0x1F) return false;
            int resume = operand + 6;
            if (data <= resume || data - resume > 64 || data >= ext.Length || ext[data - 1] != 0xC3)
                return false;
            int stub = operand + 5 + unchecked((short)W(ext, operand + 3));
            if (stub < 0 || stub + 7 > ext.Length || ext[stub] != 0x68 ||
                ext[stub + 3] != 0xE8 || ext[stub + 6] != 0xC3) return false;
            int dispatch = stub + 6 + unchecked((short)W(ext, stub + 4));
            return dispatch >= 0 && dispatch + 3 <= ext.Length &&
                   ext[dispatch] == 0x6A && ext[dispatch + 1] == 1 && ext[dispatch + 2] == 0x0E;
        }

        /// <summary>
        /// Fixed slots are cleared in place. Compaction checks every record that would move.
        /// </summary>
        public static string CanRemove(byte[] sys, byte[] lang, byte[] ext, int offset)
        {
            var st = Detect(sys, lang);
            if (st.Available.Contains(offset)) return "This is a free slot of the BIOS, already empty. A new setting on any page can use it.";
            if (st.Candidates.Contains(offset)) return "This is a hidden empty line of the BIOS, not a setting. Make room can use it as a slot for a new setting.";
            if (st.Reused.ContainsKey(offset))
                return CodeRefs(sys, ext, offset).Count == 0 && !ListItemPointers(sys).Any(p => W(sys, F + p) == offset)
                    ? null : "Firmware references this setting.";
            if (st.ExtensionOffset >= 0 && offset >= st.RangeStart && offset < st.RangeEnd)
                return "Remove the Setup extension page before changing the length of this range.";
            if (!st.Relocated || offset < st.RangeStart || offset >= st.RangeEnd)
            {
                if (ext == null || ext.Length == 0 || lang == null) return "Firmware references cannot be checked.";
                var links = ItemLinks(sys, ext, offset);
                if (links.Count > 0) return string.Join(". ", links);
                var setup = AwardSetup.Parse(sys, lang);
                var item = setup.Items.FirstOrDefault(i => i.Offset == offset);
                if (item == null || !item.UsesCmos || item.SubPage != 0 || (item.Flags & ~8) != 0 ||
                    item.FlagPointer != 0xFFFF || item.Page == st.MainPage ||
                    !SubRangePairs(sys, st.RangeTable).Any(p => offset >= W(sys,F+p) &&
                        offset + RecordSize <= W(sys,F+p+2) && (offset-W(sys,F+p)) % RecordSize == 0))
                    return "This record is outside the verified reusable setting layout.";
                if (st.Relocated || st.BlanksOnly || (!st.ExtraRange && !st.NoRoom))
                    return "This layout cannot register another fixed slot with Make Room.";
                if (item.Page != 0 && !setup.Items.Any(i => i.Page == item.Page && i.Offset != offset && (i.Flags & 8) == 0))
                    return "This would empty the page.";
                return BlankLabel(lang) < 0 ? "No blank Award label was found." : null;
            }
            if ((offset - st.RangeStart) % RecordSize != 0) return "Invalid record boundary.";
            if (st.CustomPages.Any(c => c.Record == offset))
                return "This is the entry of a custom page; remove the page in the Setup editor (right-click the page).";
            var blocker = RefBlocker(sys, lang, ext, st, offset);
            return blocker != null && CanFillPlaceholder(sys, lang, ext, st, offset) ? null : blocker;
        }

        // Older edits may have left DUMMY before a pinned record. Move only
        // the final setting, provided neither endpoint is referenced.
        private static bool CanFillPlaceholder(byte[] sys, byte[] lang, byte[] ext, State st, int offset)
        {
            int last = st.RangeEnd - RecordSize;
            if (ext == null || offset >= last || st.StockRecords.Contains(offset) ||
                st.StockRecords.Contains(last) || !IsLabelLine(sys, offset)) return false;
            var setup = AwardSetup.Parse(sys, lang);
            var line = setup.Items.FirstOrDefault(i => i.Offset == offset);
            var tail = setup.Items.FirstOrDefault(i => i.Offset == last);
            if (line == null || tail == null || line.Name.Trim() != PlaceholderLabel ||
                !st.CustomPages.Any(c => c.Page == line.Page) || tail.Page != line.Page ||
                !st.IsSetting(tail, true) || setup.Items.Any(i => i.Page == tail.Page &&
                    i.Offset != last && i.Offset != offset && i.Row == tail.Row)) return false;
            return CodeRefs(sys, ext, offset, setup).Count == 0 && CodeRefs(sys, ext, last, setup).Count == 0 &&
                !ListItemPointers(sys).Concat(LiveValues.OwnPointerSlots(sys)).Any(p =>
                    W(sys, F + p) == offset || W(sys, F + p) == last);
        }

        /// <summary>Why the records from offset to the range end can't move down a slot (code or list refs), or null.</summary>
        private static string RefBlocker(byte[] sys, byte[] lang, byte[] ext, State st, int offset)
        {
            var setup = AwardSetup.Parse(sys, lang);
            var own = LiveValues.OwnPointerSlots(sys);
            var pointers = new HashSet<int>(ListItemPointers(sys).Where(p => !own.Contains(p)).Select(p => W(sys, F + p)));
            for (int o = offset; o + RecordSize <= st.RangeEnd; o += RecordSize)
            {
                var refs = CodeRefs(sys, ext, o, setup, true);
                if (refs.Count > 0 || pointers.Contains(o))
                {
                    var it = setup.Items.FirstOrDefault(i => i.Offset == o);
                    string name = it != null ? it.Name : o.ToString("X4");
                    return string.Format(o == offset
                        ? "BIOS code refers to this record ({1}); removing it could break that code. Hide it instead."
                        : "Removing it would move '{0}' (F000:{2:X4}), which BIOS code refers to ({1}). Hide it instead.",
                        name, refs.Count > 0 ? string.Join(", ", refs.Take(4)) : "a $ml$/$SpeCR/$SpeXY list", o);
                }
            }
            return null;
        }

        /// <summary>
        /// Validate and detach the installed extension on a working copy, retaining the launcher for replacement.
        /// </summary>
        internal static bool DetachExtension(AwardBios bios, ScreenItem launch, byte[] sys, ref byte[] lang)
        {
            var initial = Detect(sys, lang);
            if (initial.ExtensionOffset < 0 || initial.ExtensionOffset != launch.Offset || launch.Extension == null)
                throw new InvalidOperationException("The extension launcher cannot be verified.");
            // Validate ownership before taking down the old hooks on the working copy.
            var owned = TweakSet.ReadExtension(bios,launch);
            var cr = bios.CommandRateHookInfo;
            bool detachCr = cr.State == CommandRateHook.HookState.Applied && owned.OwnsField(cr.CmosIndex, cr.CmosBit);
            void DetachWrites()
            {
                var early = bios.EarlyHookInfo;
                if (early.State == EarlyHook.HookState.Applied)
                    bios.SetEarlyWrites(early.Fields.Where(f => !owned.OwnsField(f.CmosIndex, f.CmosMask)).ToList());
                if (detachCr) bios.SetCommandRateHook(false);
            }
            int stub=F+initial.ExtensionStub;
            if (StubUsesModule(sys,stub))
            {
                DetachWrites();
                var rom=bios.ExtensionRom;
                if (TweakSet.IsExtensionRom(rom)) bios.RemoveOwnedModule(rom, earlyHandled: true);
                var page=bios.Modules.FirstOrDefault(m=>m.TypeId==PageModuleId);
                if (page == null || !string.Equals(page.Name.TrimEnd('\0'), PageModuleName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Cannot verify ownership of the extension page module.");
                bios.RemoveOwnedModule(page);
                Array.Clear(sys,stub-12,12+StubLength(sys,stub));
                return detachCr;
            }
            int start=BitConverter.ToUInt16(sys,stub+26)-4000;
            int body=BitConverter.ToUInt16(sys,stub+29);
            byte[] tail={0xad,0x26,0x87,0x05,0x89,0x44,0xfe,0xaf,0xe2,0xf6,0xcb};
            if (start<20 || body<start+4000 || body>=lang.Length || lang.Length-body>ExtensionRendererLimit ||
                !lang.Skip(lang.Length-tail.Length).SequenceEqual(tail) ||
                !StubExit(sys, stub + 33))
                throw new System.IO.InvalidDataException("The extension boundaries cannot be verified. No language data was removed.");
            DetachWrites();
            var previousRom=bios.ExtensionRom;
            if (TweakSet.IsExtensionRom(previousRom)) bios.RemoveOwnedModule(previousRom, earlyHandled: true);
            lang=lang.Take(start).ToArray();
            Array.Clear(sys,stub-12,51);
            return detachCr;
        }

        // Award's sorted Setup cache starts at page 1. Page zero records
        // are invisible even to Load Defaults. Keep one empty terminator in
        // each 240h-byte page of nine-byte entries, away from the list buffers.
        private static int[] DefaultPages(State state, int count, int host)
        {
            var pages = state.UnusedPages.Where(p => p != host && p <= 61).ToList();
            if (count > pages.Count * 63)
                throw new InvalidOperationException("No unused Setup page for the extension defaults.");
            return Enumerable.Range(0, count).Select(i => pages[i / 63]).ToArray();
        }

        /// <summary>One CMOS byte of extension defaults: its bits, and the fail-safe and optimized values in place (under the mask).</summary>
        public struct ExtensionDefault
        {
            public int Cmos, Mask, FailSafe, Optimized;
        }

        /// <summary>
        /// The defaults stored before the extension launcher (see SetupItem.IsExtensionDefaults), one entry per CMOS byte. Up to four
        /// other records can be in between when they are in hidden slots. Also what DefaultsRoutine stands for: defaults of 0.
        /// </summary>
        public static List<ExtensionDefault> ReadExtensionDefaults(byte[] sys, int launcher)
        {
            var list = new List<ExtensionDefault>();
            for (int o = launcher - RecordSize, others = 0; o >= 0; o -= RecordSize)
            {
                if (!SetupItem.IsExtensionDefaults(sys, F + o))
                {
                    if (++others > 4) break;
                    continue;
                }
                int cmos = sys[F + o + 0x08], mask = W(sys, F + o + 0x09), safe = W(sys, F + o + 0x13), optimized = W(sys, F + o + 0x15);
                if (mask > 0xFF) list.Insert(0, new ExtensionDefault { Cmos = cmos + 1, Mask = mask >> 8, FailSafe = safe >> 8, Optimized = optimized >> 8 });
                list.Insert(0, new ExtensionDefault { Cmos = cmos, Mask = mask & 0xFF, FailSafe = safe & 0xFF, Optimized = optimized & 0xFF });
            }
            list.AddRange(DefaultsRoutine.Read(sys));
            return list;
        }

        /// <summary>
        /// Two neighbouring CMOS bytes share one record: the BIOS reads and writes items as 16-bit fields, low byte first.
        /// Never across 7Fh/80h, where the CMOS ports change. Fields are in CMOS order.
        /// </summary>
        private static List<ExtensionDefault> PairDefaults(IList<ExtensionDefault> fields)
        {
            var list = new List<ExtensionDefault>();
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                if (i + 1 < fields.Count && fields[i + 1].Cmos == f.Cmos + 1 && f.Cmos != 0x7F)
                {
                    var next = fields[++i];
                    f.Mask |= next.Mask << 8;
                    f.FailSafe |= next.FailSafe << 8;
                    f.Optimized |= next.Optimized << 8;
                }
                list.Add(f);
            }
            return list;
        }

        /// <summary>
        /// Replaces the defaults records in front of a detached extension's launcher (the last record of the main range)
        /// with one record per CMOS byte or pair of neighbouring bytes. The launcher moves up or down to stay last. Returns its new offset.
        /// Award's default loader walks every record of the range (skipping only flags 8040h): optimized = +15h under
        /// +09h, fail-safe = +13h under +06h (+06h = +09h here), range-checked against +0Dh/+0Fh (0-FFFFh here).
        /// Without room for all records, or with compact, bytes whose fail-safe and optimized defaults are the same go to DefaultsRoutine instead (needs ext).
        /// </summary>
        internal static int SetExtensionDefaults(byte[] sys, byte[] lang, int launcher, IList<ExtensionDefault> fields, List<string> log = null, byte[] ext = null, bool compact = false)
        {
            DefaultsRoutine.Remove(sys);
            var st = Detect(sys, lang);
            if (st.ExtensionOffset >= 0) throw new InvalidOperationException("Detach the extension before changing its defaults.");
            bool slots = st.Blanks.ContainsKey(launcher);
            if (!slots && (!st.Relocated || launcher != st.RangeEnd - RecordSize))
                throw new InvalidOperationException("The extension launcher is not the last record of the item range.");
            fields = fields ?? new ExtensionDefault[0];
            foreach (var f in fields)
                if (f.Mask <= 0 || f.Mask > 0xFF || f.Cmos < 0 || f.Cmos > 0xEF)
                    throw new ArgumentException(string.Format("Invalid defaults field {0:X2}h/{1:X2}h.", f.Cmos, f.Mask));
            var single = fields;
            fields = PairDefaults(fields);
            if (slots) { SetSlotDefaults(sys, st, launcher, fields, log); return launcher; }
            int first = launcher;
            while (first - RecordSize >= st.RangeStart && SetupItem.IsExtensionDefaults(sys, F + first - RecordSize)) first -= RecordSize;
            int end = first + RecordSize * (fields.Count + 1), all = fields.Count;
            if (ext != null && (compact || end > Math.Min(st.Limit, 0xFF00)))
            {
                List<int> leftOut;
                var same = single.Where(f => (f.FailSafe & f.Mask) == (f.Optimized & f.Mask)).ToList();
                int at = DefaultsRoutine.Install(sys, ext, same, out leftOut);
                if (at >= 0)
                {
                    fields = PairDefaults(single.Where(f => !same.Contains(f) || leftOut.Contains(f.Cmos)).ToList());
                    end = first + RecordSize * (fields.Count + 1);
                    if (log != null) log.Add(string.Format("The item area has no room for all defaults. A small routine at {2}:{0:X4} sets the settings in {1} CMOS bytes to their defaults when defaults are loaded.", at & 0xFFFF, same.Count - leftOut.Count, at < F ? "E000" : "F000"));
                }
            }
            if (end != st.RangeEnd)
            {
                if (end > Math.Min(st.Limit, 0xFF00))
                    throw new InvalidOperationException(string.Format("The settings need {0} defaults records in F000 (one per two neighbouring CMOS bytes), but this BIOS has room for {1}. Use fewer settings.",
                        all, Math.Max(0, (Math.Min(st.Limit, 0xFF00) - first) / RecordSize - 1)));
                for (int i = F + st.RangeEnd; i < F + end; i++)
                    if (sys[i] != 0) throw new InvalidOperationException(string.Format("F000:{0:X4} is not empty.", i - F));
                foreach (var slot in ListItemPointers(sys).Concat(LiveValues.OwnPointerSlots(sys)))
                    if (W(sys, F + slot) == launcher)
                        throw new InvalidOperationException("A BIOS list refers to the extension launcher, so it cannot move.");
            }
            var pages = DefaultPages(st, fields.Count, st.Format.Page(W(sys,F+launcher+0x11)));
            var rec = new byte[RecordSize];
            Array.Copy(sys, F + launcher, rec, 0, RecordSize);
            Array.Clear(sys, F + first, Math.Max(end, st.RangeEnd) - first);
            int o = first;
            foreach (var f in fields)
            {
                PutDefaults(sys, o, f, pages[(o-first)/RecordSize]);
                o += RecordSize;
            }
            Array.Copy(rec, 0, sys, F + o, RecordSize);
            if (end != st.RangeEnd) SetEnd(sys, st, end);
            return o;
        }

        private static void PutDefaults(byte[] sys, int offset, ExtensionDefault f, int page)
        {
            var r = MakeRecord(0, (byte)f.Cmos, f.Mask, f.Mask, 0, 0xFFFF, 0);
            PutW(r, 0x00, 0x0008);
            PutW(r, 0x11, page);
            PutW(r, 0x13, f.FailSafe & f.Mask);
            PutW(r, 0x15, f.Optimized & f.Mask);
            Array.Copy(r, 0, sys, F + offset, RecordSize);
            if (!SetupItem.IsExtensionDefaults(sys, F + offset)) throw new InvalidOperationException("Defaults record check failed.");
        }

        /// <summary>
        /// The defaults of an extension in hidden slots: the free slots hold as many records as fit, those with the most CMOS bits
        /// first. Load Defaults leaves the other settings as they are; log says which.
        /// </summary>
        private static void SetSlotDefaults(byte[] sys, State st, int launcher, IList<ExtensionDefault> fields, List<string> log)
        {
            foreach (var slot in st.Blanks.Where(x => x.Key != launcher && SetupItem.IsExtensionDefaults(sys, F + x.Key)))
                Array.Copy(slot.Value, 0, sys, F + slot.Key, RecordSize);
            var free = st.Blanks.Where(x => x.Key < launcher && sys.Skip(F + x.Key).Take(RecordSize).SequenceEqual(x.Value)).Select(x => x.Key).ToList();
            Func<int, int> bits = m => Enumerable.Range(0, 16).Count(k => (m >> k & 1) != 0);
            var kept = fields.OrderByDescending(f => bits(f.Mask)).Take(free.Count).OrderBy(f => f.Cmos).ToList();
            free = free.Skip(free.Count - kept.Count).ToList();
            var pages = DefaultPages(st, kept.Count, st.Format.Page(W(sys, F + launcher + 0x11)));
            for (int i = 0; i < kept.Count; i++) PutDefaults(sys, free[i], kept[i], pages[i]);
            var left = fields.Except(kept).ToList();
            if (left.Count > 0 && log != null)
                log.Add("Load Defaults leaves some settings of the extension as they are, because this BIOS has only " + kept.Count + " free slots for defaults. Their CMOS bytes: " +
                    string.Join(", ", left.Select(f => f.Cmos.ToString("X2") + (f.Mask > 0xFF ? "h-" + (f.Cmos + 1).ToString("X2") : "") + "h")) +
                    ". Check these settings in Setup after flashing and after a CMOS clear.");
        }

        /// <summary>
        /// Whether an extension fits without a range of its own: one free hidden slot for its entry, and unused space in front of
        /// E000h for its Enter list and callback. Returns the reason why not, or null.
        /// </summary>
        internal static string SlotExtensionBlocker(byte[] sys, byte[] lang, byte[] ext)
        {
            var st = Detect(sys, lang);
            if ((st.BlanksOnly ? st.Available.Count : ReusableSlots(sys, lang, ext).Count) == 0) return "no hidden slot is free for its entry";
            string next = Encoding.ASCII.GetString(sys, F + 0xE000, 6);
            if (next != "Phoeni" && next != "Award " || !IsZero(sys, F + SlotList - 2, F + 0xE000) || st.Format.ClassicTabs != null)
                return "the space in front of F000:E000 is in use";
            var setup = AwardSetup.Parse(sys, lang);
            for (int p = SlotList; p < SlotList + 12 + ModuleStubCode.Length + EntryMarkCodeLength; p++)
                if (AreaRefs(sys, ext, p, setup)) return "BIOS code refers to the space in front of F000:E000";
            return null;
        }

        /// <summary>Puts the entry of a new extension on a page, in the last free hidden slot. Returns the slot.</summary>
        internal static int AddSlotEntry(byte[] sys, ref byte[] lang, byte[] ext, int hostPage, string label, out int list)
        {
            var st = Detect(sys, lang);
            if (!st.BlanksOnly || st.ExtensionOffset >= 0 || st.Available.Count == 0) throw new InvalidOperationException("No hidden slot is free for the extension's entry.");
            label = CheckLabel(label);
            if (!st.Pages.Any(p => p.Id == hostPage)) throw new ArgumentException("Page " + hostPage + " has no items.");
            CompactRows(sys, lang, hostPage);
            var setup = AwardSetup.Parse(sys, lang);
            int at = st.Available.Max();
            if (CodeRefs(sys, ext, at, setup).Count != 0 || ListItemPointers(sys).Any(p => W(sys, F + p) == at))
                throw new InvalidOperationException("Firmware references the blank setup record.");
            int row = SubmenuRow(setup, hostPage), text;
            lang = AddStrings(lang, new[] { label }, out text, st.StringGroup);
            var rec = SubmenuTemplate(sys, setup, st);
            if (st.IsMenu(hostPage)) Array.Clear(rec, 0x0B, 6);
            PutW(rec, 0x02, (st.StringGroup << 8) | text);
            PutW(rec, 0x11, st.Format.Make(hostPage, row, 0));
            Array.Copy(rec, 0, sys, F + at, RecordSize);
            list = SlotList;
            return at;
        }

        /// <summary>Gives a slot its original blank record back.</summary>
        private static void ClearSlot(byte[] sys, State st, int offset) { Array.Copy(st.Blanks[offset], 0, sys, F + offset, RecordSize); }

        /// <summary>Module type of the Setup extension's page data when it is kept out of _EN_CODE.BIN.</summary>
        public const ushort PageModuleId = 0x40B6;
        public const string PageModuleName = "NF2PAGE.BIN";

        /// <summary>Build the page data into _EN_CODE.BIN when the BIOS's module loader is missing (old layout; off for now).</summary>
        public static bool LanguagePageFallback = false;

        /// <summary>The open image's page module data (NF2PAGE.BIN), for readers that only get the system BIOS and _EN_CODE.</summary>
        public static Func<byte[]> PageModuleSource;

        // Callback stub with the page data in its own module: Enter loads NF2PAGE.BIN into segment 2000h in place of
        // _EN_CODE.BIN through Award's module loader (E000, via the F000 far-call thunk), runs the renderer there and
        // loads _EN_CODE.BIN back. Offsets 25-32 match the in-language stub: mov si,table / call far 2000:body.
        // Mode check (all stubs, bytes 8-16): shl al,1 / or ah,bh / cmp ax,5006h / jne exit = 80-column mode 3 on page 0,
        // ignoring bit 7 of the mode: Award Setup sets mode 83h (int 10h AX=0083h, no clear), and int 10h AH=0Fh then
        // returns AL=83h. The first stubs compared AX with 5003h and closed at once on hardware (AN7, Dec 20 2026).
        private static readonly byte[] ModuleStubCode = {
            0x9c,0x1e,0x06,0x60,0xb4,0x0f,0xcd,0x10,0xd0,0xe0,0x08,0xfc,0x3d,0x06,0x50,0x75,0x1a,0xe8,0x1d,0x00,0x72,0x15,
            0x90,0x90,0x90,0xbe,0,0,0x9a,0,0,0x00,0x20,0xbf,0,0,0xbe,0x00,0x20,0x0e,0xe8,0x1d,0x00,0x61,0x07,0x1f,0x9d,
            0x90,0xc3,0xbf,0,0,0xbe,0x00,0x20,0x0e,0xe8,0x0d,0x00,0x72,0x0a,0xfb,0x68,0x00,0x20,0x1f,0x68,0x00,0xb8,0x07,
            0xf8,0xc3,0x68,0,0,0xea,0,0,0,0 };
        // Old callbacks forced a full redraw (STC), which flushes queued keys.
        // New callbacks retain the renderer's carry decision across the module reload.
        private static bool StubExit(byte[] sys, int p) =>
            p >= 0 && p + 6 <= sys.Length && sys[p] == 0x61 && sys[p+1] == 7 &&
            sys[p+2] == 0x1f && sys[p+3] == 0x9d && (sys[p+4] == 0xf9 || sys[p+4] == 0x90) && sys[p+5] == 0xc3;

        /// <summary>True when the callback stub at sys[stub] loads the page data from NF2PAGE.BIN.</summary>
        internal static bool StubUsesModule(byte[] sys, int stub) =>
            stub + ModuleStubCode.Length <= sys.Length && sys[stub + 17] == 0xE8 && sys[stub + 25] == 0xBE &&
            StubExit(sys, stub + 43);

        /// <summary>Length of the callback stub at sys[stub] (39 bytes with the data in _EN_CODE.BIN, 80 with a page module, and the entry mark's code if it is there).</summary>
        internal static int StubLength(byte[] sys, int stub) => !StubUsesModule(sys, stub) ? 39 :
            ModuleStubCode.Length + (IsEntryMarkCode(sys, stub + ModuleStubCode.Length) ? EntryMarkCodeLength : 0);

        // The triangle in front of the extension's entry. Award draws it only for an entry that opens a page of its own, and
        // Enter on such an entry opens that page instead of calling the extension. So the entry's label draws it: control
        // codes 13h (columns back), 10h (call a routine in F000) and 0Ch (columns forward). The routine follows the stub:
        // nop / mov al,10h / push print / ret. The label calls it one byte later when its address would hold a zero byte,
        // which would end the text for everything that reads it.
        private const int EntryMarkCodeLength = 7;

        private static bool IsEntryMarkCode(byte[] sys, int p) =>
            p + EntryMarkCodeLength <= sys.Length && sys[p] == 0x90 && sys[p + 1] == 0xB0 && sys[p + 2] == 0x10 && sys[p + 3] == 0x68 && sys[p + 6] == 0xC3;

        /// <summary>The routine that draws the triangle, or null when this BIOS's text routine does not know the control codes.</summary>
        internal static byte[] EntryMarkCode(byte[] sys)
        {
            // cmp al,15h (Gigabyte 17h, two more codes) / jbe +5 / call print / jmp / xor bh,bh / shl al,1 / mov bl,al / call cs:[bx+table]
            for (int p = F; p + 22 <= sys.Length; p++)
            {
                if (sys[p] != 0x3C || sys[p + 1] < 0x15 || sys[p + 1] > 0x1F || sys[p + 2] != 0x76 || sys[p + 3] != 5 || sys[p + 4] != 0xE8 || sys[p + 7] != 0xEB ||
                    sys[p + 9] != 0x32 || sys[p + 10] != 0xFF || sys[p + 11] != 0xD0 || sys[p + 12] != 0xE0 || sys[p + 13] != 0x8A || sys[p + 14] != 0xD8 ||
                    sys[p + 15] != 0x2E || sys[p + 16] != 0xFF || sys[p + 17] != 0x97) continue;
                int print = (p - F + 7 + W(sys, p + 5)) & 0xFFFF, table = F + W(sys, p + 18);
                Func<int, byte[], bool> code = (n, bytes) => table + 2 * n + 2 <= sys.Length &&
                    sys.Skip(F + W(sys, table + 2 * n)).Take(bytes.Length).SequenceEqual(bytes);
                if (code(0x0C, new byte[] { 0xAC, 0x00, 0x86 }) && code(0x13, new byte[] { 0xAC, 0x28, 0x86 }) &&
                    code(0x10, new byte[] { 0xAD, 0x1E, 0x56, 0xFF, 0xD0, 0x5E, 0x1F, 0xC3 }))
                    return new byte[] { 0x90, 0xB0, 0x10, 0x68, (byte)print, (byte)(print >> 8), 0xC3 };
            }
            return null;
        }

        private static byte[] EntryMark(int code)
        {
            if ((code & 0xFF) == 0) code++;
            return new byte[] { 0x13, 2, 0x10, (byte)code, (byte)(code >> 8), 0x0C, 1 };
        }

        /// <summary>Length of the control codes that draw the triangle at the start of the extension entry's label, 0 for other texts.</summary>
        internal static int EntryMarkLength(byte[] d, int o) =>
            o >= 0 && o + 7 <= d.Length && d[o] == 0x13 && d[o + 1] == 2 && d[o + 2] == 0x10 && d[o + 5] == 0x0C && d[o + 6] == 1 ? 7 : 0;

        /// <summary>Puts the triangle into the label of the extension's entry (code = its routine in F000), or takes it out (code 0).</summary>
        internal static void SetEntryMark(byte[] sys, ref byte[] lang, int launcher, int code)
        {
            int word = W(sys, F + launcher + 0x02);
            byte[] text = RawText(sys, lang, word) ?? new byte[0];
            int had = EntryMarkLength(text, 0);
            if (code == 0 && had == 0) return;
            byte[] entry = (code == 0 ? new byte[0] : EntryMark(code)).Concat(text.Skip(had)).ToArray();
            if (entry.SequenceEqual(text)) return;
            int at = TextOffset(lang, word);
            if (entry.Length == text.Length && at >= 0)
            {
                lang = (byte[])lang.Clone();
                entry.CopyTo(lang, at);
            }
            else PutText(sys, ref lang, F + launcher + 0x02, entry.Concat(new byte[] { 0 }).ToArray(), LastGroup(lang));
        }

        /// <summary>The bytes the stub's table and body pointers refer to: _EN_CODE.BIN, or the page module.</summary>
        internal static byte[] ExtensionBytes(byte[] sys, byte[] lang, int stub, byte[] page = null) =>
            StubUsesModule(sys, stub) ? page ?? PageModuleSource?.Invoke() : lang;

        /// <summary>An image's NF2PAGE.BIN data, or null.</summary>
        public static byte[] PageModuleOf(AwardBios bios)
        {
            var m = bios?.Modules.FirstOrDefault(x => x.TypeId == PageModuleId);
            try { return m?.GetData(); } catch (Exception) { return null; }
        }

        /// <summary>
        /// Award's module loader as awardext uses it for _EN_CODE.BIN (mov di,80A8h / mov si,2000h / push cs / push ret /
        /// push loader / jmp far thunk). False when the pattern is missing: then the page data stays in _EN_CODE.BIN.
        /// </summary>
        public static bool FindModuleLoader(byte[] ext, out int langDi, out int loader, out int thunkOff, out int thunkSeg)
        {
            langDi = loader = thunkOff = thunkSeg = 0;
            if (ext == null) return false;
            for (int i = 0; i + 18 <= ext.Length; i++)
                if (ext[i] == 0xBF && ext[i + 2] == 0x80 && ext[i + 3] == 0xBE && ext[i + 4] == 0 && ext[i + 5] == 0x20 &&
                    ext[i + 6] == 0x0E && ext[i + 7] == 0x68 && ext[i + 10] == 0x68 && ext[i + 13] == 0xEA && W(ext, i + 16) == 0xF000)
                {
                    langDi = W(ext, i + 1); loader = W(ext, i + 11); thunkOff = W(ext, i + 14); thunkSeg = W(ext, i + 16);
                    return true;
                }
            return false;
        }

        /// <summary>The callback stub for page data in NF2PAGE.BIN (null when the BIOS's module loader is not found).</summary>
        public static byte[] ModuleStub(byte[] ext, int table, int body)
        {
            int langDi, loader, thunkOff, thunkSeg;
            if (!FindModuleLoader(ext, out langDi, out loader, out thunkOff, out thunkSeg)) return null;
            var b = (byte[])ModuleStubCode.Clone();
            PutW(b, 26, table); PutW(b, 29, body); PutW(b, 34, langDi);
            PutW(b, 50, 0x8000 | (((PageModuleId & 0xFF) + 1) * 4));
            PutW(b, 73, loader); PutW(b, 76, thunkOff); PutW(b, 78, thunkSeg);
            return b;
        }

        /// <summary>An installed extension taken off the end of the item range and the language module (LiftExtension).</summary>
        public sealed class ExtensionTail
        {
            internal byte[] Records;   // defaults records and the launcher
            internal byte[] Hook;      // $SpeCR list (12 bytes) and the callback stub (39 bytes)
            internal byte[] Data;      // the page data at the end of _EN_CODE.BIN (4000-byte buffer, descriptors, texts, renderer); null with NF2PAGE.BIN
            internal int Start;        // where Data started
            public int Size => Records.Length + Hook.Length;
            internal int HostPage;     // the page the launcher is on
            internal bool InSlots;     // Records were in hidden slots, Hook in front of E000h
            internal Dictionary<int, byte[]> Texts;   // label and help of Records: place in Records -> raw text
        }

        /// <summary>CMOS bits of the installed Setup extension's fields (index, mask, label), from its descriptors.</summary>
        public static List<Tuple<int, int, string>> ExtensionCmosBits(byte[] sys, byte[] lang)
        {
            var list = new List<Tuple<int, int, string>>();
            State st;
            try { st = Detect(sys, lang); }
            catch (Exception) { return list; }
            if (st.ExtensionOffset < 0) return list;
            int stub = 0x10000 + st.ExtensionStub;
            if (stub + 39 > sys.Length || sys[stub + 25] != 0xBE) return list;
            lang = ExtensionBytes(sys, lang, stub);
            if (lang == null) return list;
            int table = BitConverter.ToUInt16(sys, stub + 26);
            if (table + 6 > lang.Length || BitConverter.ToUInt16(lang, table + 2) != 0x584E) return list;
            int count = BitConverter.ToUInt16(lang, table);
            for (int i = 0; i < count && table + 6 + 16 * i + 16 <= lang.Length; i++)
            {
                int p = table + 6 + 16 * i;
                if (lang[p + 1] == 0) continue;
                int label = BitConverter.ToUInt16(lang, p + 8);
                string name = label > 0 && label + 41 <= lang.Length ? Encoding.ASCII.GetString(lang, label, 41).Trim(' ', '\0') : "";
                list.Add(Tuple.Create((int)lang[p], (int)lang[p + 1], "Setup extension" + (name.Length > 0 ? ": " + name : "")));
            }
            return list;
        }

        /// <summary>
        /// Takes an installed extension off the end of the main item range and of _EN_CODE.BIN, so that the image can be
        /// edited like one without it (records added or removed, texts added). RestoreExtension puts it back after the
        /// range's new end and the module's new end. Null when no extension is installed.
        /// </summary>
        public static ExtensionTail LiftExtension(byte[] sys, ref byte[] lang)
        {
            var st = Detect(sys, lang);
            if (st.ExtensionOffset < 0) return null;
            if (st.ExtensionInSlots) return LiftSlotExtension(sys, lang, st);
            int launcher = st.ExtensionOffset, first = launcher;
            while (first - RecordSize >= st.RangeStart && SetupItem.IsExtensionDefaults(sys, F + first - RecordSize)) first -= RecordSize;
            int list = st.RangeEnd, stub = list + 12;
            int hook = 12 + StubLength(sys, F + stub), host = st.Format.Page(W(sys, F + launcher + 0x11));
            var texts = new Dictionary<int, byte[]>();
            for (int o = first; o < list; o += RecordSize)
                foreach (int field in new[] { 0x02, 0x17 })
                {
                    int word = W(sys, F + o + field);
                    byte[] text = TextOffset(lang, word) < 0 ? null : RawText(sys, lang, word);
                    if (text != null) texts[o - first + field] = text;
                }
            if (StubUsesModule(sys, F + stub))
            {
                var m = new ExtensionTail
                {
                    Records = sys.Skip(F + first).Take(list - first).ToArray(),
                    Hook = sys.Skip(F + list).Take(hook).ToArray(),
                    HostPage = host,
                    Texts = texts,
                };
                Array.Clear(sys, F + first, list + hook - first);
                SetEnd(sys, st, first);
                return m;
            }
            int table = W(sys, F + stub + 26), body = W(sys, F + stub + 29), start = table - 4000;
            byte[] tail = { 0xad, 0x26, 0x87, 0x05, 0x89, 0x44, 0xfe, 0xaf, 0xe2, 0xf6, 0xcb };
            if (sys[F + stub + 25] != 0xBE || start < 20 || body < table || body >= lang.Length || lang.Length - body > ExtensionRendererLimit ||
                W(lang, table + 2) != 0x584E || !lang.Skip(lang.Length - tail.Length).SequenceEqual(tail) || !IsZero(lang, start, table) ||
                !StubExit(sys, F + stub + 33))
                throw new System.IO.InvalidDataException("The extension boundaries cannot be verified.");
            var t = new ExtensionTail
            {
                Records = sys.Skip(F + first).Take(list - first).ToArray(),
                Hook = sys.Skip(F + list).Take(51).ToArray(),
                Data = lang.Skip(start).ToArray(),
                Start = start,
                HostPage = host,
                Texts = texts,
            };
            Array.Clear(sys, F + first, list + 51 - first);
            SetEnd(sys, st, first);
            lang = lang.Take(start).ToArray();
            return t;
        }

        private static ExtensionTail LiftSlotExtension(byte[] sys, byte[] lang, State st)
        {
            int launcher = st.ExtensionOffset, hook = 12 + StubLength(sys, F + st.ExtensionStub);
            var at = st.Blanks.Keys.Where(o => o < launcher && SetupItem.IsExtensionDefaults(sys, F + o)).Concat(new[] { launcher }).ToList();
            var tail = new ExtensionTail
            {
                Records = at.SelectMany(o => sys.Skip(F + o).Take(RecordSize)).ToArray(),
                Hook = sys.Skip(F + st.ExtensionList).Take(hook).ToArray(),
                HostPage = st.Format.Page(W(sys, F + launcher + 0x11)),
                InSlots = true,
                Texts = new Dictionary<int, byte[]>(),
            };
            foreach (int field in new[] { 0x02, 0x17 })
            {
                int word = W(sys, F + launcher + field);
                byte[] text = TextOffset(lang, word) < 0 ? null : RawText(sys, lang, word);
                if (text != null) tail.Texts[tail.Records.Length - RecordSize + field] = text;
            }
            foreach (int o in at) ClearSlot(sys, st, o);
            Array.Clear(sys, F + st.ExtensionList, hook);
            return tail;
        }

        private static void RestoreSlotExtension(byte[] sys, ref byte[] lang, ExtensionTail t, State st)
        {
            int count = t.Records.Length / RecordSize;
            if (st.Available.Count < count)
                throw new InvalidOperationException(string.Format("The Setup extension needs {0} of the hidden slots for its entry and defaults, but only {1} would stay free.", count, st.Available.Count));
            if (!IsZero(sys, F + SlotList, F + SlotList + t.Hook.Length)) throw new InvalidOperationException("The space of the Setup extension's code is in use.");
            var at = st.Available.OrderBy(o => o).Skip(st.Available.Count - count).ToList();
            for (int i = 0; i < count; i++) Array.Copy(t.Records, i * RecordSize, sys, F + at[i], RecordSize);
            Array.Copy(t.Hook, 0, sys, F + SlotList, t.Hook.Length);
            PutW(sys, F + SlotList + 8, at[count - 1]);
            int mark = SlotList + 12 + ModuleStubCode.Length;
            if (IsEntryMarkCode(sys, F + mark)) SetEntryMark(sys, ref lang, at[count - 1], mark);
            if (Detect(sys, lang).ExtensionOffset != at[count - 1]) throw new InvalidOperationException("The Setup extension could not be put back.");
        }

        /// <summary>
        /// Puts a lifted extension back: its records after the range's current end, its hook after them, its page data at
        /// the end of _EN_CODE.BIN (every pointer in it moved along).
        /// </summary>
        public static void RestoreExtension(byte[] sys, ref byte[] lang, ExtensionTail t)
        {
            if (t == null) return;
            var st = Detect(sys, lang);
            if (st.ExtensionOffset >= 0) throw new InvalidOperationException("An extension is already installed.");
            if (!t.InSlots && !st.Relocated) throw new InvalidOperationException("The item range is no longer relocated.");
            int first = st.RangeEnd, list = first + t.Records.Length, end = list + t.Hook.Length;
            if (!t.InSlots && (end > Math.Min(st.Limit, 0xFF00) || !IsZero(sys, F + first, F + end)))
                throw new InvalidOperationException(string.Format("No room left in F000 for the Setup extension's entry and hook ({0} bytes after F000:{1:X4}).", t.Size, first));
            // The native edit may have consumed our previous unused page.
            int launcher = t.Records.Length - RecordSize;
            var pages = DefaultPages(st, launcher / RecordSize, st.Format.Page(W(t.Records,launcher+0x11)));
            for (int i=0; i<pages.Length; i++) PutW(t.Records,i*RecordSize+0x11,pages[i]);
            // While the extension was off, nothing used its label: CompactStrings may have dropped the text or given
            // its number to another one. Texts that no longer read the same are added again under a new number.
            foreach (var kv in t.Texts)
            {
                int word = W(t.Records, kv.Key);
                if (TextOffset(lang, word) >= 0 && (RawText(sys, lang, word) ?? new byte[0]).SequenceEqual(kv.Value)) continue;
                int index;
                lang = AddEntries(lang, new[] { kv.Value.Concat(new byte[] { 0 }).ToArray() }, out index, st.StringGroup);
                PutW(t.Records, kv.Key, (st.StringGroup << 8) | index);
            }
            if (t.InSlots) { RestoreSlotExtension(sys, ref lang, t, st); return; }
            if (t.Data == null)
            {
                Array.Copy(t.Records, 0, sys, F + first, t.Records.Length);
                Array.Copy(t.Hook, 0, sys, F + list, t.Hook.Length);
                PutW(sys, F + list + 8, list - RecordSize);
                PutW(sys, F + list + 10, list + 12);
                SetEnd(sys, st, list);
                int mark = list + 12 + ModuleStubCode.Length;
                if (IsEntryMarkCode(sys, F + mark)) SetEntryMark(sys, ref lang, list - RecordSize, mark);
                if (Detect(sys, lang).ExtensionOffset != list - RecordSize) throw new InvalidOperationException("The Setup extension could not be put back.");
                return;
            }
            int start = lang.Length + (lang.Length & 1), delta = start - t.Start;
            if (start + t.Data.Length > 0xFFFF)
                throw new InvalidOperationException(string.Format("_EN_CODE.BIN would pass 64 KB with the Setup extension's page data ({0} bytes).", t.Data.Length));
            var data = (byte[])t.Data.Clone();
            int table = 4000, n = W(data, table);
            Action<int> move = at => { int v = W(data, at); if (v != 0) PutW(data, at, v + delta); };
            for (int i = 0; i < n; i++)
            {
                int p = table + 6 + 16 * i;
                bool setting = data[p + 1] != 0;
                foreach (int k in new[] { 4, 8, 10 }) move(p + k);
                // +12: a link's first child row, or a setting's parent setting
                move(p + 12);
                if (setting && (data[p + 7] & 128) != 0)
                {
                    int label = W(data, p + 8) - start;
                    int format = data[label + 48];
                    if ((format & 0x80) != 0 && format != 1) move(label + 49);
                }
            }
            Array.Copy(t.Records, 0, sys, F + first, t.Records.Length);
            Array.Copy(t.Hook, 0, sys, F + list, t.Hook.Length);
            PutW(sys, F + list + 8, list - RecordSize);
            PutW(sys, F + list + 10, list + 12);
            PutW(sys, F + list + 12 + 26, W(sys, F + list + 12 + 26) + delta);
            PutW(sys, F + list + 12 + 29, W(sys, F + list + 12 + 29) + delta);
            SetEnd(sys, st, list);
            var grown = new byte[start + data.Length];
            Array.Copy(lang, grown, lang.Length);
            Array.Copy(data, 0, grown, start, data.Length);
            lang = grown;
            if (Detect(sys, lang).ExtensionOffset != list - RecordSize) throw new InvalidOperationException("The Setup extension could not be put back.");
        }

        /// <summary>The state of the image as it would be with the extension lifted (room reduced by what it needs).</summary>
        public static State DetectAroundExtension(byte[] sys, byte[] lang)
        {
            var st = Detect(sys, lang);
            if (st.ExtensionOffset < 0) return st;
            var s2 = (byte[])sys.Clone();
            var l2 = lang;
            var t = LiftExtension(s2, ref l2);
            var lifted = Detect(s2, l2);
            if (t.InSlots)
            {
                int free = Math.Max(0, lifted.Available.Count - t.Records.Length / RecordSize);
                lifted.Available.Sort();
                lifted.Available.RemoveRange(free, lifted.Available.Count - free);
                return lifted;
            }
            lifted.Limit = Math.Max(lifted.RangeEnd, lifted.Limit - t.Size);
            return lifted;
        }

        public static byte[] RemoveExtension(byte[] image)
        {
            var previous = PageModuleSource;
            try { return RemoveExtensionFrom(AwardBios.Load(image)); }
            finally { PageModuleSource = previous; }
        }

        private static byte[] RemoveExtensionFrom(AwardBios bios)
        {
            PageModuleSource = () => bios.Modules.FirstOrDefault(m => m.TypeId == PageModuleId)?.GetData();
            var sys = bios.SystemModule.GetData().ToArray();
            var lang = bios.Modules.Single(m=>m.TypeId==0x4029).GetData();
            var ext = bios.Modules.Single(m=>m.TypeId==0x407F).GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            var launch = SetupScreen.Load(sys,lang,ext).Items.Single(i=>i.Extension!=null);
            DetachExtension(bios,launch,sys,ref lang);
            int at = SetExtensionDefaults(sys,lang,launch.Offset,null);
            var st = Detect(sys, lang);
            if (st.Blanks.ContainsKey(at)) ClearSlot(sys, st, at);
            else RemoveItem(sys,lang,ext,at);
            EnsureNotEmpty(sys,ref lang,launch.Page);
            bios.SystemModule.SetData(sys);
            bios.Modules.Single(m=>m.TypeId==0x4029).SetData(lang);
            var result = bios.Build(null);
            var check = AwardBios.Load(result);
            if (Detect(check.SystemModule.GetData(),check.Modules.Single(m=>m.TypeId==0x4029).GetData()).ExtensionOffset>=0)
                throw new InvalidOperationException("The extension is still installed.");
            return result;
        }

        private static int BlankLabel(byte[] lang)
        {
            for (int group = 1; group <= Math.Min(255, LastGroup(lang)); group++)
            {
                if (0x14 + 2 * group > lang.Length) break;
                int table = W(lang, 0x12 + 2 * group);
                if (table == 0 || table + 2 > lang.Length) continue;
                int count = Math.Min(256, W(lang, table));
                if (table + 2 + count * 2 > lang.Length) continue;
                for (int j = 0; j < count; j++)
                {
                    int word = group * 256 + j;
                    int pos = TextOffset(lang, word);
                    if (pos < 0 || lang[pos] != 32) continue;
                    while (pos < lang.Length && lang[pos] == 32) pos++;
                    if (pos < lang.Length && lang[pos] == 0) return word;
                }
            }
            return -1;
        }

        public static void RemoveItem(byte[] sys, byte[] lang, byte[] ext, int offset)
        {
            string why = CanRemove(sys, lang, ext, offset);
            if (why != null) throw new InvalidOperationException(why);
            var st = Detect(sys, lang);
            if (!st.Reused.ContainsKey(offset) && (!st.Relocated || offset < st.RangeStart || offset >= st.RangeEnd))
            {
                var blank = MakeRecord(BlankLabel(lang), 0xFD, 0, 0x20, 0, 0, 0);
                PutW(blank, 0, 8);
                Array.Copy(blank, 0, sys, F + offset, RecordSize);
                return;
            }
            if (!st.Reused.ContainsKey(offset) && RefBlocker(sys, lang, ext, st, offset) != null)
            {
                int last = st.RangeEnd - RecordSize;
                Array.Copy(sys, F + last, sys, F + offset, RecordSize);
                offset = last;
            }
            ShiftOut(sys, st, offset);
        }

        private static void ShiftOut(byte[] sys, State st, int offset)
        {
            if (st.Reused.ContainsKey(offset))
            {
                Array.Copy(st.Reused[offset], 0, sys, F + offset, RecordSize);
                return;
            }
            int end = st.RangeEnd;
            Array.Copy(sys, F + offset + RecordSize, sys, F + offset, end - offset - RecordSize);
            Array.Clear(sys, F + end - RecordSize, RecordSize);
            SetEnd(sys, st, end - RecordSize);
            LiveValues.OnRecordRemoved(sys, offset, end);
        }

        /// <summary>Takes out a record the live value lines own (their own list pointers are fixed up).</summary>
        internal static void RemoveRecordForLive(byte[] sys, byte[] lang, int offset)
        {
            var st = Detect(sys, lang);
            if (offset < st.RangeStart || offset >= st.RangeEnd) throw new InvalidOperationException("Not a record of the relocated range.");
            // the tool appended these lines after every stock record, so nothing in the BIOS points to them or to later records
            // (an imm16 scan would report chance matches: the offsets are ordinary numbers in the 7xxxh area)
            ShiftOut(sys, st, offset);
        }

        /// <summary>
        /// Adds a display-only line (flags 0004h, CMOS FDh, no options) below record 'after' on a page (or at its end);
        /// its name word is set by the caller. Returns the record offset.
        /// </summary>
        internal static int AddDisplayLine(byte[] sys, byte[] lang, int page, int after)
        {
            var st = Detect(sys, lang);
            if (!st.Relocated || st.FreeRecords < 1) throw new InvalidOperationException("No room in the relocated range.");
            int at = st.RangeEnd;
            if (!IsZero(sys, F + at, F + at + RecordSize)) throw new InvalidOperationException(string.Format("F000:{0:X4} is not empty.", at));
            var setup = AwardSetup.Parse(sys, lang);
            var rec = new byte[RecordSize];
            PutW(rec, 0x00, 0x0004);
            PutW(rec, 0x02, 0xFFFF);
            PutW(rec, 0x04, 0xFFFF);
            rec[0x08] = 0xFD;
            PutW(rec, 0x09, 0x0001);
            PutW(rec, 0x11, st.Format.Make(page, 0, 0));
            Array.Copy(rec, 0, sys, F + at, RecordSize);
            SetEnd(sys, st, at + RecordSize);
            var order = setup.Items.Where(i => i.Page == page).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
            int idx = order.IndexOf(after);
            order.Insert(idx >= 0 ? idx + 1 : order.Count, at);
            try { SetPageOrder(sys, lang, page, order); }
            catch (InvalidOperationException)
            {
                // too few row keys (AN7: 16) for this place: the line goes to the end of the page
                order.Remove(at);
                order.Add(at);
                SetPageOrder(sys, lang, page, order);
            }
            return at;
        }

        /// <summary>
        /// Removes a custom page or an added tab: its entry and its label lines. Its settings must be deleted first (with their option
        /// ROM entries), and stock items or submenu entries moved onto it must be moved off.
        /// </summary>
        public static List<string> RemovePage(byte[] sys, ref byte[] lang, byte[] ext, int page)
        {
            var st = Detect(sys, lang);
            var cp = st.CustomPages.FirstOrDefault(c => c.Page == page);
            var tab = st.AddedTabs.FirstOrDefault(t => t.Page == page);
            if (cp == null && tab == null) throw new ArgumentException("Page " + page + " is not a custom page.");
            if (st.Format.ClassicTabs != null && st.Format.ClassicTabs.IsTab(page))
                throw new InvalidOperationException("This page is one of the tabs made from the main menu. Change back to the classic menu on the BIOS patches tab, remove the page and convert again.");
            if (page == HeldPage)
                throw new InvalidOperationException("The Setup extension's entry is on this page. Move it to another page or remove the extension first.");
            var setup = AwardSetup.Parse(sys, lang);
            var on = setup.Items.Where(i => i.Page == page).ToList();
            var keep = on.Where(i => i.Offset < st.RangeStart || i.Offset >= st.RangeEnd || i.SubPage != 0 ||
                (tab != null && st.StockRecords.Contains(i.Offset))).ToList();
            if (keep.Count > 0)
                throw new InvalidOperationException("Move these off the page first: " + string.Join(", ", keep.Select(i => Clean(i.Name))));
            if (on.Any(i => UpperCmos.IsReal(i.CmosIndex) && i.CmosMask != 0))
                throw new InvalidOperationException("Delete the page's settings first.");
            var log = new List<string>();
            var gone = on.Select(i => i.Offset).Concat(cp != null ? new[] { cp.Record } : new int[0]).OrderByDescending(o => o).ToList();
            string why = gone.Count > 0 ? RefBlocker(sys, lang, ext, st, gone.Last()) : null;
            if (why != null) throw new InvalidOperationException(why);
            foreach (int o in gone) ShiftOut(sys, Detect(sys, lang), o);
            if (tab != null) SetupTabs.Release(sys, tab);
            if (cp != null) log.AddRange(EnsureNotEmpty(sys, ref lang, cp.HostPage));
            log.Add(string.Format("removed the {0} '{1}' (page {2})", cp != null ? "page" : "tab", cp != null ? cp.Label : tab.Label, page) + (on.Count > 0 ? " and its " + on.Count + " label lines" : ""));
            int freed = CompactStrings(sys, ref lang, ext);
            if (freed > 0) log.Add(string.Format("freed {0} bytes of unused texts in _EN_CODE.BIN", freed));
            if (SelectedPage == page) SelectedPage = 0;
            return log;
        }

        /// <summary>
        /// Moves a record to another page (page 0 = hidden: the record, its CMOS value, defaults and code links stay;
        /// it is just not shown). Only the page and row bits of the layout word change; the item goes to the end of the
        /// new page. Items of the custom Setup Tweaks page are managed on that tab and cannot be moved here.
        /// </summary>
        public static void MoveToPage(byte[] sys, byte[] lang, int offset, int page)
        {
            var setup = AwardSetup.Parse(sys, lang);
            var fmt = setup.Format;
            var item = setup.Items.FirstOrDefault(i => i.Offset == offset);
            if (item == null) throw new InvalidOperationException(string.Format("F000:{0:X4} is not a setup item record.", offset));
            if (page == item.Page) return;
            if (page < 0 || page > fmt.MaxPage) throw new ArgumentException("No such page: " + page);
            var st = Detect(sys, lang);
            if (page != 0 && !setup.Items.Any(i => i.Page == page) && !st.CustomPages.Any(c => c.Page == page)) throw new ArgumentException("Page " + page + " has no items.");
            // a Setup Tweaks setting has an option ROM entry that is kept only while a custom page shows it
            // a BIOS item that Prepare adopted onto a custom page counts as a setting only there (its option ROM entry would go)
            if (st.RequiresCustomPage(item) && !st.CustomPages.Any(c => c.Page == page))
                throw new InvalidOperationException("'" + Clean(item.Name) + "' is one of the BIOS's own items that Prepare put on a custom page with an option ROM entry: it can move between custom pages only.");
            if (page != 0 && st.IsMenu(page) && item.CmosIndex != 0xFD)
                throw new InvalidOperationException("The main menu holds only menu entries.");
            if (item.SubPage != 0 && page != 0 && ReachablePages(setup, item.SubPage).Contains(page))
                throw new InvalidOperationException("That page is opened from this entry (directly or through submenus).");
            int at = F + offset + 0x11;
            int target = fmt.Target(W(sys, at));
            if (target != 0 && item.CmosIndex == 0xFD && st.IsMenu(page))
                Array.Clear(sys, F + offset + 0x0B, 6);
            else if (target != 0 && item.CmosIndex == 0xFD && st.IsMenu(item.Page) && item.OptionWord == 0)
                Array.Copy(SubmenuTemplate(sys, setup, st), 0x0B, sys, F + offset + 0x0B, 6);
            PutW(sys, at, fmt.Make(page, 0, target));
            if (page != 0)
            {
                if (fmt.CtrlF1) PutW(sys, F + offset, W(sys, F + offset) & ~0x0001);     // moved to be seen, see NeedsCtrlF1
                var order = setup.Items.Where(i => i.Page == page).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
                order.Add(offset);
                SetPageOrder(sys, lang, page, order);
            }
        }

        /// <summary>
        /// Default values of an item: fail-safe (+13h, stored under the +06h bit mask) and optimized (+15h, under the CMOS
        /// mask), as option values; null where the record has none that can be read that way.
        /// </summary>
        public static int?[] ReadDefaults(byte[] sys, int offset)
        {
            int p = F + offset;
            int mask = W(sys, p + 0x09), m6 = W(sys, p + 0x06);
            Func<int, int, int?> get = (v, m) => m == 0 ? (int?)null : (v & m) >> Shift(m);
            bool cmos = UpperCmos.IsReal(sys[p + 0x08]) && mask != 0;
            return new[] { cmos ? get(W(sys, p + 0x13), FailSafeMask(sys, offset)) : null, cmos ? get(W(sys, p + 0x15), mask) : null };
        }

        /// <summary>
        /// The mask the fail-safe default (+13h) is stored under: +06h when it can hold the item's range, else the CMOS
        /// mask (+06h is then a single state bit, as on the date and memory fields).
        /// </summary>
        public static int FailSafeMask(byte[] sys, int offset)
        {
            int p = F + offset;
            int mask = W(sys, p + 0x09), m6 = W(sys, p + 0x06), max = W(sys, p + 0x0F);
            if (m6 == 0 || (((long)max << Shift(m6)) & ~(long)m6) != 0) return mask;
            return m6;
        }

        /// <summary>Sets the fail-safe and/or optimized default (option values, null = keep). Takes effect when the BIOS loads defaults.</summary>
        public static List<string> SetDefaults(byte[] sys, byte[] lang, int offset, int? failSafe, int? optimized)
        {
            var text = ReadItemText(sys, lang, offset);
            int p = F + offset;
            int mask = W(sys, p + 0x09), m6 = W(sys, p + 0x06), min = W(sys, p + 0x0D), max = W(sys, p + 0x0F);
            if (!UpperCmos.IsReal(sys[p + 0x08]) || mask == 0) throw new InvalidOperationException("This item has no CMOS value (menu entry, information line or field kept elsewhere).");
            if (text.NameIsCode) throw new InvalidOperationException("Date and time have no defaults.");
            m6 = FailSafeMask(sys, offset);
            var log = new List<string>();
            var old = ReadDefaults(sys, offset);
            foreach (var d in new[] { Tuple.Create(failSafe, 0x13, m6, "fail-safe", old[0]), Tuple.Create(optimized, 0x15, mask, "optimized", old[1]) })
            {
                if (d.Item1 == null || d.Item1 == d.Item5) continue;
                int v = d.Item1.Value;
                if (v < min || v > max) throw new ArgumentException(string.Format("{0} is outside the item's range {1}-{2}.", v, min, max));
                int k = v - min;
                if (text.HasOptions && k < text.Hidden.Count && text.Hidden[k]) throw new ArgumentException("That option is hidden by the BIOS.");
                if (((v << Shift(d.Item3)) & ~d.Item3) != 0) throw new ArgumentException(string.Format("{0} does not fit mask {1:X4}h.", v, d.Item3));
                int w = W(sys, p + d.Item2);
                PutW(sys, p + d.Item2, (w & ~d.Item3) | ((v << Shift(d.Item3)) & d.Item3));
                string Show(int x) { int i = x - min; return text.HasOptions && i >= 0 && i < text.Options.Count ? text.Options[i] : x.ToString(); }
                log.Add(string.Format("{0} default of '{1}': {2} -> {3}", d.Item4, text.Name, d.Item5.HasValue ? Show(d.Item5.Value) : "?", Show(v)));
            }
            return log;
        }

        private static int Shift(int mask)
        {
            int s = 0;
            while (s < 16 && ((mask >> s) & 1) == 0) s++;
            return s;
        }

        /// <summary>Only custom page records inside the relocated main range can be changed.</summary>
        private static void CheckEditable(byte[] sys, int offset, byte[] lang)
        {
            var st = Detect(sys, lang);
            if (st.Reused.ContainsKey(offset)) return;
            if (!st.Relocated) throw new InvalidOperationException("Use Make room first.");
            if (offset < st.RangeStart || offset >= st.RangeEnd || (offset - st.RangeStart) % RecordSize != 0)
                throw new InvalidOperationException(string.Format("F000:{0:X4} is not an item record of the main item range.", offset));
            if ((st.StockRecords.Contains(offset) && !st.CustomPages.Any(c => c.Page == st.Format.Page(W(sys, F + offset + 0x11)))) || !UpperCmos.IsReal(sys[F + offset + 8]))
                throw new InvalidOperationException(string.Format("F000:{0:X4} is not a setting added by the tool.", offset));
        }

        /// <summary>Offset in _EN_CODE.BIN of string word (index, group), or -1.</summary>
        private static int TextOffset(byte[] lang, int word)
        {
            if (lang == null || lang.Length < 0x14) return -1;
            int last = W(lang, 0x10);
            int idx = word & 0xFF, grp = word >> 8;
            if (grp > last) return -1;
            int gp = W(lang, 0x12 + 2 * grp);
            if (gp == 0 || gp + 2 > lang.Length || idx >= W(lang, gp)) return -1;
            int o = W(lang, gp + 2 + 2 * idx);
            return o < lang.Length ? o : -1;
        }

        /// <summary>
        /// Frees the strings the tool added to the last _EN_CODE group that no setup record (and no mov/push imm16 in the
        /// system or awardext code) uses any more, and the old copies of the group's table: removing a page or settings
        /// left them behind before. Entry numbers stay; an unused entry points to an empty string. The BIOS's own
        /// entries and everything before the tool's data are not touched. Not while a Setup extension is installed (its
        /// page data sits at the end of the module). Returns the bytes saved.
        /// </summary>
        public static int CompactStrings(byte[] sys, ref byte[] module, byte[] ext)
        {
            var lang = module;
            if (lang == null || lang.Length < 0x14) return 0;
            var st = Detect(sys, lang);
            if (st.ExtensionOffset >= 0) return 0;
            int g = W(lang, 0x10), last = g;
            int gp = W(lang, 0x12 + 2 * g);
            if (gp == 0) return 0;
            int count = W(lang, gp);
            if (gp + 2 + 2 * count > lang.Length) return 0;
            var offs = Enumerable.Range(0, count).Select(i => W(lang, gp + 2 + 2 * i)).ToArray();
            // the end of everything that belongs to the other groups (tables and NUL-ended strings)
            // An option list is one entry with several strings (voltage steps the tool added can be the last thing before its own texts).
            var lists = new Dictionary<int, int>();
            foreach (var it in AwardSetup.Parse(sys, lang).Items)
                if (it.OptionWord != 0 && !it.TextsInSystemBios && !IsNumberKind((byte)(it.Flags >> 8)))
                {
                    int had;
                    lists.TryGetValue(it.OptionWord, out had);
                    lists[it.OptionWord] = Math.Max(had, it.Max - it.Min + 1);
                }
            Func<int, int, int> entryEnd = (word, o) =>
            {
                int parts;
                if (!lists.TryGetValue(word, out parts)) parts = 0;
                while (o < lang.Length && lang[o] != 0 && (parts == 0 || lang[o] != 1)) o++;
                for (int k = 1; k < parts && o < lang.Length; k++)
                    for (o++; o < lang.Length && lang[o] > 1;) o++;
                return Math.Min(lang.Length, o + 1);
            };
            int otherEnd = 0x12 + 2 * (last + 1);
            for (int h = 0; h < last; h++)
            {
                int hp = W(lang, 0x12 + 2 * h);
                if (hp == 0 || hp + 2 > lang.Length) continue;
                int n = W(lang, hp);
                if (hp + 2 + 2 * n > lang.Length) return 0;
                otherEnd = Math.Max(otherEnd, hp + 2 + 2 * n);
                for (int i = 0; i < n; i++)
                {
                    otherEnd = Math.Max(otherEnd, entryEnd(h << 8 | i, W(lang, hp + 2 + 2 * i)));
                }
            }
            // the BIOS's own entries of this group: those listed by the earliest table copy below the data (the stock table),
            // or, while the table is still the stock one, the entries stored before it
            int stock = 0, stockEnd = otherEnd;
            for (int p = 0x14; p + 4 <= gp; p += 2)
            {
                int c = W(lang, p);
                if (c < 1 || c > count || p + 2 + 2 * c > gp) continue;
                bool same = true;
                for (int i = 0; i < c && same; i++) same = W(lang, p + 2 + 2 * i) == offs[i];
                if (!same || offs.Take(c).Any(o => o >= p)) continue;
                stock = c; stockEnd = p + 2 + 2 * c;
                break;
            }
            if (stock == 0) stock = offs.Count(o => o < gp && o < otherEnd);
            if (stock == 0 && offs.Any(o => o < otherEnd)) return 0;   // unknown layout: leave it alone
            for (int i = 0; i < stock; i++)
            {
                stockEnd = Math.Max(stockEnd, entryEnd(g << 8 | i, offs[i]));
            }
            int start = Math.Max(otherEnd, stockEnd);   // not rounded up: the first tool text can follow an odd-sized one directly
            if (offs.Skip(stock).Any(o => o < start)) return 0;           // a tool entry inside the BIOS's data: leave it alone
            if (start >= lang.Length) return 0;

            // who uses the entries: setup records (name, options, help) and tab labels
            var used = new Dictionary<int, int>();   // index -> option parts (0 = one NUL-ended string)
            Action<int, int> use = (word, parts) =>
            {
                if (word >> 8 != g || (word & 0xFF) >= count) return;
                int k = word & 0xFF, had;
                used[k] = used.TryGetValue(k, out had) ? Math.Max(had, parts) : parts;
            };
            foreach (var it in AwardSetup.Parse(sys, lang).Items)
            {
                use(it.HelpWord, 0);
                if (it.TextsInSystemBios) continue;
                use(it.NameWord, 0);
                if (it.OptionWord != 0) use(it.OptionWord, Math.Max(1, it.Max - it.Min + 1));
            }
            var tabWords = SetupTabs.LabelWords(sys, st.Format.TabTables);
            foreach (int o in tabWords) use(W(sys, F + o), 0);
            // The tool never writes code that loads one of its own entry numbers (a scan for mov/push imm16 finds
            // chance matches and would keep dead entries forever), so only records count for them.
            var pinned = new HashSet<int>();
            int Extent(int o, int parts)
            {
                if (o < 0 || o >= lang.Length) return -1;
                int e = o;
                for (int k = 0; k < Math.Max(1, parts); k++)
                {
                    while (e < lang.Length && lang[e] != 0 && lang[e] != 1) e++;
                    if (e >= lang.Length) return -1;
                    if (parts == 0 && lang[e] == 1) { e++; k--; continue; }   // plain string: 01h is not an end
                    e++;
                }
                return e;
            }

            // New numbers: pinned entries keep theirs; entries only records use are renumbered from the first free
            // number after the BIOS's own entries; unused ones go (trailing numbers are given back to the group).
            var renumber = new Dictionary<int, int>();
            int next = stock;
            foreach (int i in Enumerable.Range(stock, count - stock))
            {
                if (pinned.Contains(i) || !used.ContainsKey(i)) continue;
                while (pinned.Contains(next)) next++;
                renumber[i] = next++;
            }
            int newCount = Math.Max(stock, Math.Max(next, pinned.Count == 0 ? 0 : pinned.Max() + 1));
            var source = new int[newCount];   // new number -> old number, or -1 (an empty string)
            for (int j = 0; j < newCount; j++) source[j] = j < stock ? j : pinned.Contains(j) ? j : -1;
            foreach (var kv in renumber) source[kv.Value] = kv.Key;
            int NextStart(int o)
            {
                int n = lang.Length;
                foreach (int x in offs) if (x > o && x < n) n = x;
                if (gp > o && gp < n) n = gp;
                return n;
            }

            var data = new List<byte>(lang.Take(start));
            int empty = -1;
            var moved = new int[newCount];
            for (int j = 0; j < newCount; j++)
            {
                int i = source[j];
                if (j < stock) { moved[j] = offs[j]; continue; }
                if (i < 0) { if (empty < 0) { empty = data.Count; data.Add(0); } moved[j] = empty; continue; }
                int parts;
                int e = used.TryGetValue(i, out parts) ? Extent(offs[i], parts) : NextStart(offs[i]);
                if (e < 0) return 0;
                moved[j] = data.Count;
                data.AddRange(lang.Skip(offs[i]).Take(e - offs[i]));
            }
            if (data.Count % 2 != 0) data.Add(0);
            int table = data.Count;
            data.Add((byte)newCount); data.Add((byte)(newCount >> 8));
            foreach (int o in moved) { data.Add((byte)o); data.Add((byte)(o >> 8)); }
            if (data.Count >= lang.Length && renumber.All(kv => kv.Key == kv.Value)) return 0;
            if (data.Count > 0xFFFF) return 0;
            var result = data.ToArray();
            PutW(result, 0x12 + 2 * g, table);
            // records follow their entries' new numbers (on a copy: all or nothing)
            var newSys = (byte[])sys.Clone();
            var before = AwardSetup.Parse(sys, lang).Items;
            foreach (var it in before)
                foreach (int field in new[] { 0x02, 0x0B, 0x17 })
                {
                    int w = W(sys, F + it.Offset + field), k;
                    if (it.TextsInSystemBios && field != 0x17) continue;
                    if (w >> 8 == g && renumber.TryGetValue(w & 0xFF, out k)) PutW(newSys, F + it.Offset + field, (g << 8) | k);
                }
            foreach (int o in tabWords)
            {
                int w = W(sys, F + o), k;
                if (w >> 8 == g && renumber.TryGetValue(w & 0xFF, out k)) PutW(newSys, F + o, (g << 8) | k);
            }
            // every record's texts must read the same afterwards
            foreach (var it in before)
                foreach (int field in new[] { 0x02, 0x0B, 0x17 })
                {
                    int w = W(sys, F + it.Offset + field), w2 = W(newSys, F + it.Offset + field);
                    if (w == 0 || w >> 8 != g || (it.TextsInSystemBios && field != 0x17)) continue;
                    int parts = field == 0x0B ? Math.Max(1, it.Max - it.Min + 1) : 0;
                    int a = TextOffset(lang, w), b = TextOffset(result, w2);
                    if (a < 0 && b < 0) continue;
                    int ea = Extent(a, parts);
                    if (a < 0 || b < 0 || ea < 0 || !lang.Skip(a).Take(ea - a).SequenceEqual(result.Skip(b).Take(ea - a)))
                        throw new InvalidOperationException("String compaction check failed; nothing was changed.");
                }
            Array.Copy(newSys, sys, sys.Length);
            int saved = lang.Length - result.Length;
            module = result;
            return saved;
        }

        private static string ReadText(byte[] sys, byte[] lang, int word)
        {
            int o = TextOffset(lang, word);
            byte[] src = lang;
            if (o < 0)
            {
                if (lang != null && word >> 8 <= LastGroup(lang)) return null;
                src = sys;
                o = F + word;
            }
            o += EntryMarkLength(src, o);
            int e = o;
            while (e < src.Length && src[e] != 0) e++;
            return Latin(src, o, e - o);
        }

        private static int LastGroup(byte[] lang)
        {
            return lang != null && lang.Length >= 0x14 ? W(lang, 0x10) : 0x0B;
        }

        private static string Latin(byte[] d, int o, int n)
        {
            var c = new char[n];
            for (int i = 0; i < n; i++) c[i] = (char)d[o + i];
            return new string(c);
        }

        /// <summary>Drops Award's C4h bullet and control codes and trims padding.</summary>
        private static string Clean(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(c >= 0x20 && c < 0x7F ? c : ' ');
            return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), " {2,}", " ").Trim().TrimEnd(':').Trim();
        }

        #endregion

        #region Editing texts of any item

        /// <summary>The texts of any setup record, as the label/help editor shows them.</summary>
        public sealed class ItemText
        {
            public int Offset { get; set; }
            public string Name { get; set; }
            public string Help { get; set; }
            public bool UnreadableHelp { get; set; }
            public List<string> OptionLines(string input)
            {
                var lines = input.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).ToList();
                while (lines.Count > Options.Count && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
                return lines;
            }
            public List<string> Options { get; } = new List<string>();
            /// <summary>Per option: ended by 01h instead of 00h (the setup engine skips it).</summary>
            public List<bool> Hidden { get; } = new List<bool>();
            /// <summary>The name holds control codes: a field drawn by code (date, time), not a plain label.</summary>
            public bool NameIsCode { get; set; }
            public bool HasOptions { get { return Options.Count > 0; } }
            /// <summary>Leading bytes kept on a new name (Award's C4h bullet of a sub-item).</summary>
            internal byte[] Prefix { get; set; } = new byte[0];
            /// <summary>Control codes in front of the name that draw the triangle of the Setup extension's entry.</summary>
            internal byte[] Mark { get; set; } = new byte[0];
            /// <summary>Width the name was padded to with spaces.</summary>
            internal int NameWidth { get; set; }
        }

        /// <summary>
        /// Item kinds (high flag byte) whose value the setup engine draws as a number, so their option word is not a
        /// string list: 02 and 0A temperatures (0A's option word points to F000 code, e.g. NF7 CPU Warning Temperature
        /// 50-120), 03 2-digit numbers (time/day of alarm, Delay IDE), 0B/17 typed numbers, 13 year, 1A/1B memory and HDD
        /// fields. Lists are kind 00 and also 09 (month names), 40 (HDD Power Down) and FF.
        /// </summary>
        public static bool IsNumberKind(byte kind)
        {
            switch (kind)
            {
                case 0x02: case 0x03: case 0x0A: case 0x0B: case 0x13: case 0x17: case 0x1A: case 0x1B: return true;
                default: return false;
            }
        }

        // Unlike a full item edit this keeps flags, code links, help and page layout intact.
        internal static void SetProfileOptions(byte[] sys, ref byte[] lang, int offset,
            IList<string> names, Func<int, int> map)
        {
            var old = ReadItemText(sys, lang, offset);
            if (!old.HasOptions) throw new InvalidOperationException("The selector needs a list of options.");
            int p = F + offset;
            var defaults = ReadDefaults(sys, offset);
            if (!old.Options.SequenceEqual(names) || old.Hidden.Any(x => x))
            {
                int width = names.Max(x => x.Length);
                var data = new List<byte>();
                foreach (string name in names)
                {
                    CheckAscii(name, false);
                    data.AddRange(Encoding.ASCII.GetBytes(name.PadRight(width)));
                    data.Add(0);
                }
                PutText(sys, ref lang, p + 0x0B, data.ToArray(), LastGroup(lang), old.Options.Count);
            }
            PutW(sys, p + 0x0D, 0);
            PutW(sys, p + 0x0F, names.Count - 1);
            SetDefaults(sys, lang, offset, map(defaults[0] ?? 0), map(defaults[1] ?? 0));
        }

        /// <summary>Reads the label, help and option texts of any item record (stock or custom).</summary>
        public static ItemText ReadItemText(byte[] sys, byte[] lang, int offset)
        {
            CheckRecord(sys, lang, offset);
            return ReadItemTextAt(sys, lang, offset);
        }

        /// <summary>
        /// A name for a label with screen positions in it, as BIOS code draws date and time: the text itself when it has a word,
        /// else what the CMOS byte holds.
        /// </summary>
        internal static string CodeLabel(string text, int cmosIndex, int mask)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(text ?? "", "[A-Za-z]{3}")) return text;
            if ((mask & 0xFF) == 0xFF)
                switch (cmosIndex)
                {
                    case 0x00: return "Time: seconds";
                    case 0x02: return "Time: minutes";
                    case 0x04: return "Time: hours";
                    case 0x06: case 0xFA: return "Date: weekday";
                    case 0x07: return "Date: day";
                    case 0x08: return "Date: month";
                    case 0x09: case 0xFB: return "Date: year";
                }
            return "(field drawn by code)";
        }

        /// <summary>ReadItemText for an offset known to be a record (no table scan).</summary>
        internal static ItemText ReadItemTextAt(byte[] sys, byte[] lang, int offset)
        {
            int p = F + offset;
            var t = new ItemText { Offset = offset };

            bool system = LayoutFormat.Current.TextsInSystemBios(sys, offset);
            byte[] raw = RawText(sys, lang, W(sys, p + 0x02), system) ?? new byte[0];
            int mark = EntryMarkLength(raw, 0), k = mark;
            t.NameIsCode = raw.Skip(k).Any(b => b < 0x20);
            while (k < raw.Length && (raw[k] == 0xC4 || raw[k] == (byte)' ' || raw[k] == (byte)'-')) k++;
            if (k == raw.Length) k = mark;
            t.Prefix = raw.Skip(mark).Take(k - mark).ToArray();
            t.Mark = raw.Take(mark).ToArray();
            t.NameWidth = raw.Length - mark;
            t.Name = t.NameIsCode ? CodeLabel(Clean(Latin(raw, 0, raw.Length)), sys[p + 0x08], W(sys, p + 0x09)) : Latin(raw, k, raw.Length - k).TrimEnd();

            int help = W(sys, p + 0x17);
            string helpText = ReadHelp(sys, lang, help);
            t.UnreadableHelp = helpText == null;
            t.Help = helpText ?? "";

            int opt = W(sys, p + 0x0B);
            int max = W(sys, p + 0x0F), min = W(sys, p + 0x0D);
            if (opt != 0 && max >= min && max - min < 256 && !IsNumberKind(sys[p + 0x01]))
            {
                byte[] src;
                int o = TextSource(sys, lang, opt, out src, system);
                for (int i = min; i <= max && o >= 0 && o < src.Length; i++)
                {
                    int e = o;
                    while (e < src.Length && src[e] != 0 && src[e] != 1) e++;
                    if (e >= src.Length) break;
                    t.Options.Add(Latin(src, o, e - o).TrimEnd());
                    t.Hidden.Add(src[e] == 1);
                    o = e + 1;
                }
            }
            return t;
        }

        /// <summary>
        /// Gives any item record a new label, help and/or option texts (null = keep). The new texts go into the last
        /// string group of _EN_CODE.BIN and only this record points to them: other items that shared the old strings
        /// keep them. A string of the last group that no other record uses is replaced in place (same index), so
        /// editing the same item again does not use up the group's 255 entries. CMOS, layout and values do not change.
        /// </summary>
        public static List<string> SetItemText(byte[] sys, ref byte[] lang, int offset, string name, string help, IList<string> options)
        {
            var old = ReadItemText(sys, lang, offset);
            if (lang == null || lang.Length < 0x14) throw new InvalidOperationException("No string module (_EN_CODE.BIN).");
            int group = LastGroup(lang);
            int p = F + offset;
            var log = new List<string>();

            if (name != null)
            {
                name = name.Trim();
                if (name.Length == 0) throw new ArgumentException("The label must not be empty.");
                CheckAscii(name, false);
                if (old.NameIsCode) throw new InvalidOperationException("This item's label is a field drawn by BIOS code (date/time); it cannot be edited here.");
                if (name != old.Name)
                {
                    var bytes = new List<byte>(old.Prefix);
                    bytes.AddRange(Encoding.ASCII.GetBytes(name));
                    while (bytes.Count < old.NameWidth) bytes.Add((byte)' ');
                    bytes.InsertRange(0, old.Mark);
                    bytes.Add(0);
                    PutText(sys, ref lang, p + 0x02, bytes.ToArray(), group);
                    log.Add(string.Format("label '{0}' -> '{1}'", old.Name, name));
                }
            }

            if (help != null)
            {
                help = help.Replace("\r", "").Trim();
                if (help != old.Help)
                {
                    CheckAscii(help, true);
                    if (help.Length == 0) PutW(sys, p + 0x17, 0);
                    else
                    {
                        var bytes = Encoding.ASCII.GetBytes(help).Select(b => b == (byte)'\n' ? (byte)0x0B : b).ToList();
                        bytes.Add(0);
                        PutText(sys, ref lang, p + 0x17, bytes.ToArray(), group);
                    }
                    log.Add(string.Format("help of '{0}'", name ?? old.Name));
                }
            }

            if (options != null)
            {
                var opts = options.Select(o => (o ?? "").TrimEnd()).ToList();
                if (!old.HasOptions) throw new InvalidOperationException("This item has no option list (it shows a number or a field drawn by code).");
                if (opts.Count != old.Options.Count)
                    throw new ArgumentException(string.Format("The item has {0} options (values {1}-{2}); give exactly {0} texts. To change the number of options, use Edit setting in the Setup editor.",
                        old.Options.Count, W(sys, p + 0x0D), W(sys, p + 0x0F)));
                if (!opts.SequenceEqual(old.Options))
                {
                    if (opts.Any(o => o.Length == 0)) throw new ArgumentException("An option has no text.");
                    foreach (var o in opts) CheckAscii(o, false);
                    // keep the stock width when it is wider: the value field is cleared by printing the longest option
                    int width = Math.Max(opts.Max(o => o.Length), old.Options.Max(o => o.Length));
                    var block = new List<byte>();
                    for (int i = 0; i < opts.Count; i++)
                    {
                        block.AddRange(Encoding.ASCII.GetBytes(opts[i].PadRight(width)));
                        block.Add(old.Hidden[i] ? (byte)1 : (byte)0);
                    }
                    PutText(sys, ref lang, p + 0x0B, block.ToArray(), group, opts.Count);
                    log.Add(string.Format("options of '{0}'", name ?? old.Name));
                }
            }
            return log;
        }

        /// <summary>The label starts with Award's sub-item mark ("\u2500 ", bytes C4h 20h).</summary>
        public static bool IsSubItem(byte[] sys, byte[] lang, int offset)
        {
            var t = ReadItemText(sys, lang, offset);
            return !t.NameIsCode && t.Prefix.Contains((byte)0xC4);
        }

        /// <summary>
        /// Adds or removes the sub-item mark (C4h 20h, drawn as a short line) in front of the label, the way Award marks
        /// items that belong to the one above (tRAS under Memory Timings). Only the label text changes; to make the item
        /// greyed by its parent, add a link (LiveValues).
        /// </summary>
        public static List<string> SetSubItem(byte[] sys, ref byte[] lang, int offset, bool on)
        {
            var old = ReadItemText(sys, lang, offset);
            if (lang == null || lang.Length < 0x14) throw new InvalidOperationException("No string module (_EN_CODE.BIN).");
            if (old.NameIsCode) throw new InvalidOperationException("This item's label is a field drawn by BIOS code (date/time); it cannot be marked.");
            var log = new List<string>();
            bool now = old.Prefix.Contains((byte)0xC4);
            if (now == on) return log;
            string name = (old.Name ?? "").Trim();
            if (name.Length == 0) throw new InvalidOperationException("The item has no label to mark.");
            var bytes = new List<byte>();
            if (on) { bytes.Add(0xC4); bytes.Add((byte)' '); }
            bytes.AddRange(Encoding.ASCII.GetBytes(name));
            if (bytes.Count > 28) throw new ArgumentException(string.Format("'{0}' is too long for the mark ({1} characters with it, 28 at most). Shorten the label first.", name, bytes.Count));
            // keep the old padded width (the engine clears the label field with it)
            while (bytes.Count < old.NameWidth) bytes.Add((byte)' ');
            bytes.InsertRange(0, old.Mark);
            bytes.Add(0);
            PutText(sys, ref lang, F + offset + 0x02, bytes.ToArray(), LastGroup(lang));
            log.Add(string.Format("'{0}' {1} a sub-item", name, on ? "marked as" : "no longer"));
            return log;
        }

        /// <summary>Points the string word at sys[wordAt] to new text in the group.</summary>
        internal static void PutText(byte[] sys, ref byte[] lang, int wordAt, byte[] entry, int group, int optionCount = 0, bool updateShared = false)
        {
            if (LayoutFormat.Current.TextsInSystemBios(sys, wordAt - F))
                throw new InvalidOperationException("The BIOS reads the texts of this item straight from the system BIOS, not from _EN_CODE.BIN. They can't be changed here.");
            int word = W(sys, wordAt);
            int gp = W(lang, 0x12 + 2 * group);
            if (word >> 8 == group && gp != 0 && (word & 0xFF) < W(lang, gp) &&
                (updateShared || !UsedElsewhere(sys, lang, wordAt, word)))
            {
                // Append the text and move the entry's pointer to it.
                // when the old text is the last thing in the file (the previous edit), it is overwritten
                int ptrAt = gp + 2 + 2 * (word & 0xFF);
                int oldAt = W(lang, ptrAt), oldEnd = oldAt;
                // Each option ends with 00 (visible) or 01 (hidden).
                int remaining = Math.Max(1, optionCount);
                while (oldEnd < lang.Length && remaining > 0)
                    if (lang[oldEnd++] <= (optionCount == 0 ? 0 : 1)) remaining--;
                bool tail = oldAt > ptrAt && remaining == 0 && oldEnd == lang.Length &&
                    !PointedElsewhere(lang, ptrAt, oldAt) &&
                    !OtherOptionsOverlap(sys, lang, optionCount == 0 ? -1 : wordAt - F - 0x0B, lang, oldAt, oldEnd);
                var data = new List<byte>(tail ? lang.Take(oldAt) : lang);
                int at = data.Count;
                data.AddRange(entry);
                if (data.Count > 0xFFFF) throw new InvalidOperationException("_EN_CODE.BIN would pass 64 KB.");
                lang = data.ToArray();
                PutW(lang, gp + 2 + 2 * (word & 0xFF), at);
                return;
            }
            int first;
            lang = AddEntries(lang, new[] { entry }, out first, group);
            PutW(sys, wordAt, (group << 8) | first);
        }

        private static bool OtherOptionsOverlap(byte[] sys, byte[] lang, int offset, byte[] src, int start, int end)
        {
            foreach (var it in AwardSetup.Parse(sys, lang).Items)
            {
                if (it.Offset == offset || it.OptionWord == 0) continue;
                byte[] other;
                int a = TextSource(sys, lang, it.OptionWord, out other, it.TextsInSystemBios);
                if (other != src || a < 0 || a >= end) continue;
                if (a >= start) return true;
                if (it.Max < it.Min || it.Max - it.Min >= 256 || IsNumberKind(sys[F + it.Offset + 1])) continue;
                int remaining = it.Max - it.Min + 1;
                while (a < start && remaining > 0)
                    if (src[a++] <= 1) remaining--;
                if (remaining > 0) return true;
            }
            return false;
        }

        /// <summary>Another entry of any string group points into the tail.</summary>
        private static bool PointedElsewhere(byte[] lang, int ptrAt, int target)
        {
            int last = W(lang, 0x10);
            for (int g = 0; g <= last; g++)
            {
                int gp = W(lang, 0x12 + 2 * g);
                if (gp == 0 || gp + 2 > lang.Length) continue;
                int n = W(lang, gp);
                for (int i = 0; i < n && gp + 3 + 2 * i < lang.Length; i++)
                    if (gp + 2 + 2 * i != ptrAt && W(lang, gp + 2 + 2 * i) >= target) return true;
            }
            return false;
        }

        /// <summary>Another string word of a setup record (name, options, help) is the same as the one at wordAt.</summary>
        private static bool UsedElsewhere(byte[] sys, byte[] lang, int wordAt, int word)
        {
            var setup = AwardSetup.Parse(sys, lang);
            foreach (var it in setup.Items)
                foreach (int f in new[] { 0x02, 0x0B, 0x17 })
                {
                    if (it.TextsInSystemBios && f != 0x17) continue;
                    int at = F + it.Offset + f;
                    if (at != wordAt && W(sys, at) == word) return true;
                }
            return false;
        }

        private static void CheckRecord(byte[] sys, byte[] lang, int offset)
        {
            if (sys == null || sys.Length != 0x20000) throw new InvalidOperationException("The system BIOS is not 128 KB.");
            var setup = AwardSetup.Parse(sys, lang);
            if (!setup.Items.Any(i => i.Offset == offset))
                throw new InvalidOperationException(string.Format("F000:{0:X4} is not a setup item record.", offset));
        }

        private static void CheckAscii(string s, bool lines)
        {
            if (s.Any(c => (c < 0x20 || c > 0x7E) && !(lines && c == '\n')))
                throw new ArgumentException("Texts must be plain ASCII" + (lines ? "" : " on one line") + ": " + s);
        }

        /// <summary>Raw bytes (without the terminator) of a string word, or null.</summary>
        internal static byte[] RawTextOf(byte[] sys, byte[] lang, int word) { return RawText(sys, lang, word); }

        // Some stock help words resolve into firmware data. An empty editor
        // value keeps the original word unless replacement text is supplied.
        private static string ReadHelp(byte[] sys, byte[] lang, int word)
        {
            if (word == 0) return "";
            byte[] src;
            int start = TextSource(sys, lang, word, out src);
            if (start < 0) return null;
            int end = start;
            while (end < src.Length && src[end] != 0)
            {
                byte b = src[end++];
                if (b != 0x0B && (b < 0x20 || b > 0x7E)) return null;
            }
            return end == src.Length ? null : Latin(src, start, end - start).Replace('\x0B', '\n').Trim();
        }

        private static byte[] RawText(byte[] sys, byte[] lang, int word, bool system = false)
        {
            byte[] src;
            int o = TextSource(sys, lang, word, out src, system);
            if (o < 0) return null;
            int e = o;
            while (e < src.Length && src[e] != 0) e++;
            return src.Skip(o).Take(e - o).ToArray();
        }

        /// <summary>Where a string word points: offset in lang, or in sys for a near pointer into F000; -1 if neither.</summary>
        private static int TextSource(byte[] sys, byte[] lang, int word, out byte[] src, bool system = false)
        {
            int o = system ? -1 : TextOffset(lang, word);
            src = lang;
            if (o >= 0) return o;
            src = sys;
            if (!system && lang != null && word >> 8 <= LastGroup(lang))
            {
                // an index past its group's count: NF7 also uses such words as near pointers (0AE7h, 0B59h)
                int g = W(lang, 0x12 + 2 * (word >> 8));
                if (g != 0 && (word & 0xFF) < W(lang, g)) return -1;
            }
            return F + word < sys.Length ? F + word : -1;
        }

        #endregion

        #region Helpers

        private static byte[] MakeRecord(int name, byte cmos, int flagBit, int mask, int option, int max, int layout)
        {
            var r = new byte[RecordSize];
            PutW(r, 0x00, 0);
            PutW(r, 0x02, name);
            PutW(r, 0x04, 0xFFFF);
            PutW(r, 0x06, flagBit);
            r[0x08] = cmos;
            PutW(r, 0x09, mask);
            PutW(r, 0x0B, option);
            PutW(r, 0x0D, 0);
            PutW(r, 0x0F, max);
            PutW(r, 0x11, layout);
            return r;
        }

        /// <summary>
        /// Ignore editable status and gap flags, texts (+02h, +0Bh, +17h), page and row:
        /// labels can be edited and entries moved or hidden, and the copy in the old range still identifies them.
        /// </summary>
        private static bool IsTwin(byte[] d, int a, int b, LayoutFormat fmt)
        {
            if (((d[a] ^ d[b]) & ~0x1C) != 0) return false;
            for (int k = 1; k < RecordSize; k++)
            {
                if (k == 0x02 || k == 0x03 || k == 0x0B || k == 0x0C || k == 0x17 || k == 0x18 || k == 0x11 || k == 0x12) continue;
                if (d[a + k] != d[b + k]) return false;
            }
            return fmt.Target(W(d, a + 0x11)) == fmt.Target(W(d, b + 0x11));
        }

        /// <summary>Offset (in sys) of another place in F000 holding n records that are twins of those at 'at', or -1.</summary>
        private static int FindTwins(byte[] sys, int at, int n, LayoutFormat fmt)
        {
            if (n <= 0) return -1;
            for (int i = F; i + n * RecordSize <= F + 0x10000; i++)
            {
                if (i == at || sys[i + 8] != sys[at + 8] || sys[i + 9] != sys[at + 9]) continue;
                bool all = true;
                for (int k = 0; k < n && all; k++) all = IsTwin(sys, i + k * RecordSize, at + k * RecordSize, fmt);
                if (all) return i;
            }
            return -1;
        }

        /// <summary>First offset in d[from, to) where pattern[po, po+n) occurs, or -1.</summary>
        private static int Find(byte[] d, int from, int to, byte[] pattern, int po, int n)
        {
            if (n <= 0) return -1;
            for (int i = from; i + n <= to; i++)
            {
                int k = 0;
                while (k < n && d[i + k] == pattern[po + k]) k++;
                if (k == n) return i;
            }
            return -1;
        }

        private static bool IsZero(byte[] d, int from, int to)
        {
            for (int i = from; i < to; i++) if (d[i] != 0) return false;
            return true;
        }

        private static int W(byte[] d, int o) { return d[o] | d[o + 1] << 8; }

        private static void PutW(byte[] d, int o, int v)
        {
            d[o] = (byte)v;
            d[o + 1] = (byte)(v >> 8);
        }

        #endregion
    }
}
