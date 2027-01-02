using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// One BIOS setup item, read from the 25-byte item records in the F000 segment of an Award 6.00PG
    /// system BIOS (offset 10000h-1FFFFh of the decompressed 128 KB module).
    ///
    /// Record layout (little-endian words), worked out on the Abit NF7 v27 BIOS:
    ///   +00h  word  flags
    ///   +02h  word  name: low byte string index, high byte string group in the language module (_EN_CODE.BIN);
    ///               a high byte above the last group makes it a near pointer to an ASCIIZ string in F000
    ///   +04h  word  pointer to a flag byte (F8xxh-FAxxh), FFFFh = none
    ///   +06h  word  bit in that flag byte (copy of the CMOS mask on items without a flag byte)
    ///   +08h  byte  CMOS index; 80h and up are virtual (no CMOS storage), FDh = submenu / info line
    ///   +09h  word  CMOS mask; 16-bit, the high byte covers index + 1
    ///   +0Bh  word  first option string (same encoding as the name)
    ///   +0Dh  word  min value
    ///   +0Fh  word  max value
    ///   +11h  word  layout: bits 0-4 page the item is shown on, bits 5-10 row, bits 11-15 page opened on Enter
    ///   +13h  6     defaults / help
    /// </summary>
    /// <summary>
    /// The layout word (+11h) of a setup record: page the item is shown on, row, page opened on Enter.
    /// Standard (NF7, DFI, ASUS): 5 page bits, 6 row bits, 5 target bits. Abit uGuru boards (AN7): 6, 4, 6
    /// (awardext tests [+11h] &amp; 3Fh and takes [+12h] &gt;&gt; 2).
    /// </summary>
    public sealed class LayoutFormat
    {
        public static readonly LayoutFormat Standard = new LayoutFormat(5, 6);
        public static readonly LayoutFormat Wide = new LayoutFormat(6, 4);

        public int PageBits { get; }
        public int RowBits { get; }
        public int TargetShift { get { return PageBits + RowBits; } }
        public int MaxPage { get { return (1 << PageBits) - 1; } }
        public int MaxRow { get { return (1 << RowBits) - 1; } }
        public int MaxTarget { get { return (1 << (16 - TargetShift)) - 1; } }

        private LayoutFormat(int pageBits, int rowBits)
        {
            PageBits = pageBits;
            RowBits = rowBits;
        }

        public int Page(int layout) { return layout & MaxPage; }
        public int Row(int layout) { return (layout >> PageBits) & MaxRow; }
        public int Target(int layout) { return (layout & 0xFFFF) >> TargetShift; }

        public int Make(int page, int row, int target)
        {
            if (page < 0 || page > MaxPage || row < 0 || row > MaxRow || target < 0 || target > MaxTarget)
                throw new ArgumentOutOfRangeException(string.Format("Page {0}, row {1}, target {2} don't fit the layout word ({3} page bits, {4} row bits).", page, row, target, PageBits, RowBits));
            return page | (row << PageBits) | (target << TargetShift);
        }

        public override string ToString() { return string.Format("{0} page / {1} row bits", PageBits, RowBits); }

        /// <summary>
        /// The format of the image being worked on. Set it from awardext.rom (FromAwardext) when an image is loaded;
        /// AwardSetup.Parse uses it.
        /// </summary>
        public static LayoutFormat Current { get; set; } = Standard;
        internal KeyValuePair<int, int>[] TabTables { get; private set; } = new KeyValuePair<int, int>[0];
        /// <summary>The tabs this tool added to a setup with the classic main menu, or null.</summary>
        internal ClassicTabs ClassicTabs { get; private set; }
        /// <summary>The selected line of a page has a bar across it (SelectionBar).</summary>
        internal bool SelectionBar { get; private set; }

        /// <summary>
        /// Reads the format from the setup engine in awardext.rom: the page build loop does
        /// 'mov ax,[bx+11h]; and al,pageMask' and 'mov ax,[bx+11h]; shr ax,rowShift; and al,rowMask'.
        /// Standard when not found.
        /// </summary>
        public static LayoutFormat FromAwardext(byte[] ext)
        {
            var format = ReadLayout(ext);
            var tables = SetupTabs.Tables(ext).ToArray();
            var classic = ClassicTabs.Read(ext);
            var texts = ReadTextRanges(ext);
            bool bar = Core.SelectionBar.IsOn(ext);
            bool key = HidesUntilKey(ext);
            var toggles = ReadKeyToggles(ext);
            return tables.Length == 0 && classic == null && texts.Count == 0 && !bar && !key && toggles.Count == 0 ? format :
                new LayoutFormat(format.PageBits, format.RowBits) { TabTables = tables, ClassicTabs = classic, SelectionBar = bar, CtrlF1 = key, KeyToggles = toggles, textRanges = texts };
        }

        /// <summary>Gigabyte: items with record flag 0001h show only after Ctrl+F1 on the main menu. A setup with tabs has no main menu, so never there.</summary>
        internal bool CtrlF1 { get; private set; }

        // "test byte [bp+x],80h / jnz / or cx,1" in front of every test of the hidden flag: the Ctrl+F1 key sets bit 7
        private static bool HidesUntilKey(byte[] ext)
        {
            for (int i = 0; ext != null && i + 10 <= ext.Length; i++)
                if (ext[i] == 0xF6 && ext[i + 1] == 0x86 && ext[i + 4] == 0x80 && ext[i + 5] == 0x75 && ext[i + 6] == 0x03 &&
                    ext[i + 7] == 0x83 && ext[i + 8] == 0xC9 && ext[i + 9] == 0x01) return true;
            return false;
        }

        /// <summary>
        /// MSI K7N2 Delta2: the records whose hidden flag (0008h) Shift+F2 and then Alt+F3 turn around, on any page. Hidden ones
        /// show until the next start, visible ones go. A second time puts all of them back.
        /// </summary>
        internal HashSet<int> KeyToggles { get; private set; } = new HashSet<int>();

        // The two keys (scan codes 55h and 6Ah) and the loop behind them:
        // "mov si,list / mov bx,cs:[si] / cmp bx,-1 / jz / xor word [bx],8"
        private static HashSet<int> ReadKeyToggles(byte[] ext)
        {
            var list = new HashSet<int>();
            if (ext == null) return list;
            bool first = false, second = false;
            int start = -1;
            for (int i = 0; i + 13 <= ext.Length; i++)
            {
                if (ext[i] == 0xC7 && ext[i + 1] == 0x86 && ext[i + 4] == 0x00 && ext[i + 5] == 0x55) first = true;
                else if (ext[i] == 0x81 && ext[i + 1] == 0xBE && ext[i + 4] == 0x00 && ext[i + 5] == 0x6A) second = true;
                else if (ext[i] == 0xBE && ext[i + 3] == 0x2E && ext[i + 4] == 0x8B && ext[i + 5] == 0x1C && ext[i + 6] == 0x83 && ext[i + 7] == 0xFB &&
                    ext[i + 8] == 0xFF && ext[i + 9] == 0x74 && ext[i + 11] == 0x83 && ext[i + 12] == 0x37 && i + 13 < ext.Length && ext[i + 13] == 0x08)
                    start = ext[i + 1] | ext[i + 2] << 8;
            }
            if (!first || !second || start < 0) return list;
            for (int p = start; p + 2 <= ext.Length && list.Count < 64; p += 2)
            {
                int offset = ext[p] | ext[p + 1] << 8;
                if (offset == 0xFFFF) return list;
                list.Add(offset);
            }
            return new HashSet<int>();                       // no end: not such a list
        }

        // Record ranges with a handler of their own: start, end, segment and offset of the handler, and for a handler in
        // awardext.rom whether "$ml$" stands before it.
        private List<int[]> textRanges = new List<int[]>();

        /// <summary>
        /// Before awardext.rom looks a record's label or options up in _EN_CODE.BIN, it searches this table for the record
        /// ('mov si,table-8; mov cx,8; add si,cx; cmp word cs:[si],-1'). See TextsInSystemBios.
        /// </summary>
        private static List<int[]> ReadTextRanges(byte[] ext)
        {
            var list = new List<int[]>();
            if (ext == null) return list;
            byte[] code = { 0xB9, 0x08, 0x00, 0x03, 0xF1, 0x2E, 0x83, 0x3C, 0xFF };
            for (int i = 0; i + 12 <= ext.Length; i++)
            {
                if (ext[i] != 0xBE) continue;
                int k = 0;
                while (k < code.Length && ext[i + 3 + k] == code[k]) k++;
                if (k < code.Length) continue;
                System.Func<int, int> w = o => ext[o] | ext[o + 1] << 8;
                for (int t = w(i + 1) + 8; t + 8 <= ext.Length && w(t) != 0xFFFF && list.Count < 32; t += 8)
                    list.Add(new[] { w(t), w(t + 2), w(t + 4), w(t + 6), IsGroupMark(ext, w(t + 6) - 4) ? 1 : 0 });
                break;
            }
            return list;
        }

        private static bool IsGroupMark(byte[] d, int p) { return p >= 0 && p + 4 <= d.Length && d[p] == '$' && d[p + 1] == 'm' && d[p + 2] == 'l' && d[p + 3] == '$'; }

        /// <summary>
        /// The label and option words of the record at (or around) this F000 offset are plain pointers into the system BIOS, also
        /// when they look like a string number: the BIOS doesn't look them up in _EN_CODE.BIN unless the handler has "$ml$" before
        /// it (NF7: Power On Function, options 0B05h).
        /// </summary>
        public bool TextsInSystemBios(byte[] systemBios, int offset)
        {
            foreach (var r in textRanges)
                if (offset >= r[0] && offset < r[1])
                    return !(r[2] == 0xF000 ? IsGroupMark(systemBios, 0x10000 + r[3] - 4) : r[2] == 0xE000 ? IsGroupMark(systemBios, r[3] - 4) : r[4] != 0);
            return false;
        }

        private static LayoutFormat ReadLayout(byte[] ext)
        {
            if (ext == null) return Standard;
            for (int i = 0; i + 5 <= ext.Length; i++)
            {
                if (ext[i] != 0x8B || ext[i + 1] != 0x47 || ext[i + 2] != 0x11 || ext[i + 3] != 0x24) continue;
                int pageMask = ext[i + 4];
                for (int j = i + 5; j + 8 <= ext.Length && j < i + 80; j++)
                    if (ext[j] == 0x8B && ext[j + 1] == 0x47 && ext[j + 2] == 0x11 && ext[j + 3] == 0xC1 && ext[j + 4] == 0xE8 && ext[j + 6] == 0x24)
                    {
                        int shift = ext[j + 5], rowMask = ext[j + 7];
                        int pageBits = Bits(pageMask), rowBits = Bits(rowMask);
                        if (pageBits < 1 || rowBits < 1 || shift != pageBits || pageBits + rowBits > 15) break;
                        if (pageBits == 5 && rowBits == 6) return Standard;
                        if (pageBits == 6 && rowBits == 4) return Wide;
                        return new LayoutFormat(pageBits, rowBits);
                    }
            }
            return Standard;
        }

        private static int Bits(int mask)
        {
            int n = 0;
            while ((mask & 1) != 0) { n++; mask >>= 1; }
            return mask == 0 ? n : -1;
        }
    }

    public sealed class SetupItem
    {
        public const int RecordSize = 25;

        /// <summary>
        /// A hidden defaults record (page 0 on older images) the tool puts just before the Setup extension's launcher, so that Award's Load
        /// Optimized / Fail-Safe Defaults (which walks every record of the range) also sets the extension's fields:
        /// flags 0008h, no texts, +06h = +09h = the fields' bits of one CMOS byte, or of two neighbouring ones (the second in the
        /// high byte, like the BIOS's own 16-bit items), min 0, max FFFFh, layout 0.
        /// p is the record's offset in the system module.
        /// </summary>
        public static bool IsExtensionDefaults(byte[] sys, int p)
        {
            if (sys == null || p < 0 || p + RecordSize > sys.Length) return false;
            System.Func<int, int> w = k => sys[p + k] | sys[p + k + 1] << 8;
            int mask = w(0x09);
            return w(0x00) == 0x0008 && w(0x02) == 0 && w(0x04) == 0xFFFF && (mask & 0xFF) != 0 && w(0x06) == mask &&
                sys[p + 0x08] + (mask > 0xFF ? 1 : 0) < 0xF0 && w(0x0B) == 0 && w(0x0D) == 0 && w(0x0F) == 0xFFFF && w(0x11) <= 0x3F && w(0x17) == 0;
        }

        /// <summary>Offset of the record in the F000 segment.</summary>
        public int Offset { get; set; }
        public ushort Flags { get; set; }
        public ushort NameWord { get; set; }
        public string Name { get; set; }
        public ushort FlagPointer { get; set; }
        public ushort FlagBit { get; set; }
        public byte CmosIndex { get; set; }
        public ushort CmosMask { get; set; }
        public ushort OptionWord { get; set; }
        public ushort HelpWord { get; set; }
        public string FirstOption { get; set; }

        /// <summary>NameWord and OptionWord point into the system BIOS (LayoutFormat.TextsInSystemBios).</summary>
        public bool TextsInSystemBios { get; set; }
        public ushort Min { get; set; }
        public ushort Max { get; set; }
        public ushort Layout { get; set; }

        /// <summary>How the layout word splits into page, row and target page.</summary>
        public LayoutFormat Format { get; set; } = LayoutFormat.Standard;

        public int Page { get { return Format.Page(Layout); } }
        public int Row { get { return Format.Row(Layout); } }
        public int SubPage { get { return Format.Target(Layout); } }

        /// <summary>The index is in the upper CMOS bank and this BIOS loads and saves it (see UpperCmos).</summary>
        public bool UpperBank { get; set; }
        // Map-only owner. Never pass its descriptor index to the F000 editor.
        public string ExtensionPath { get; internal set; }
        public bool IsExtension => ExtensionPath != null;
        /// <summary>The AMIBIOS 8 item this map entry stands for; null on Award images. The record words above are empty then.</summary>
        public AmiSetupItem Ami { get; internal set; }

        /// <summary>Stored in real CMOS (index below 80h, or in a loaded upper bank; non-zero mask).</summary>
        public bool UsesCmos { get { return Ami != null ? Ami.Fields.Count > 0 : (CmosIndex < 0x80 || UpperBank) && CmosMask != 0; } }

        /// <summary>(CMOS index, bit mask) pairs this item stores its value in.</summary>
        public IEnumerable<KeyValuePair<int, byte>> CmosBytes()
        {
            if (!UsesCmos) yield break;
            if (Ami != null)
            {
                foreach (var used in Ami.CmosBytes()) yield return used;
                yield break;
            }
            byte lo = (byte)(CmosMask & 0xFF);
            byte hi = (byte)(CmosMask >> 8);
            if (lo != 0) yield return new KeyValuePair<int, byte>(CmosIndex, lo);
            if (hi != 0 && (CmosIndex + 1 < 0x80 || (UpperBank && CmosIndex + 1 < 0xF0))) yield return new KeyValuePair<int, byte>(CmosIndex + 1, hi);
        }

        public string CmosText
        {
            get
            {
                if (Ami != null) return Ami.CmosText;
                if (CmosIndex >= 0x80 && !UpperBank) return CmosIndex == 0xFD ? "submenu/info" : string.Format("virtual {0:X2}h", CmosIndex);
                if (CmosMask == 0) return string.Format("{0:X2}h (no mask)", CmosIndex);
                return string.Format("{0:X2}h / {1}", CmosIndex, CmosMask > 0xFF ? CmosMask.ToString("X4") + "h" : CmosMask.ToString("X2") + "h");
            }
        }
    }

    /// <summary>What a CMOS bit is used for.</summary>
    public enum CmosBitState
    {
        Free,
        Setup,
        Shared,
        Reserved,
    }

    public sealed class CmosBitInfo
    {
        public CmosBitState State { get; set; }
        public List<SetupItem> Items { get; } = new List<SetupItem>();
        public string ReservedReason { get; set; }
        public bool BoardReserved { get; internal set; }
        /// <summary>Reserved only as the mark of the multiplier patch: the tool's own "CPU Multiplier" item may keep it as its top bit.</summary>
        public bool MultiplierMark { get; internal set; }
    }

    /// <summary>Which setup item uses which CMOS bit; filled by the setup parser of each BIOS family.</summary>
    public abstract class CmosMap
    {
        /// <summary>Indexes the map covers: 80h with only the lower bank, more when the BIOS uses the upper bank too.</summary>
        public int MapSize { get; protected set; } = 0x80;

        /// <summary>[index, bit] -> usage.</summary>
        public CmosBitInfo[,] Bits { get; } = new CmosBitInfo[0x100, 8];

        public abstract IEnumerable<SetupItem> MapItems { get; }

        /// <summary>Setup items and reserved notes for one CMOS byte.</summary>
        public abstract string Describe(int index);

        /// <summary>The map as text, one line per CMOS byte.</summary>
        public abstract string ExportText();

        protected CmosMap()
        {
            for (int i = 0; i < 0x100; i++)
                for (int b = 0; b < 8; b++)
                    Bits[i, b] = new CmosBitInfo();
        }

        /// <summary>Bits of a CMOS byte that are in the given state.</summary>
        public byte MaskOf(int index, CmosBitState state)
        {
            int m = 0;
            for (int b = 0; b < 8; b++)
                if (Bits[index, b].State == state) m |= 1 << b;
            return (byte)m;
        }

        /// <summary>Bits used by setup items (single or shared).</summary>
        public byte UsedMask(int index)
        {
            return (byte)(MaskOf(index, CmosBitState.Setup) | MaskOf(index, CmosBitState.Shared));
        }

        public int CountBits(CmosBitState state)
        {
            int n = 0;
            for (int i = 0; i < MapSize; i++)
                for (int b = 0; b < 8; b++)
                    if (Bits[i, b].State == state) n++;
            return n;
        }

        public List<SetupItem> ItemsAt(int index)
        {
            var list = new List<SetupItem>();
            for (int b = 7; b >= 0; b--)
                foreach (var it in Bits[index, b].Items)
                    if (!list.Contains(it)) list.Add(it);
            return list;
        }
    }

    /// <summary>The setup items of an Award 6.00PG BIOS and the CMOS bits they use.</summary>
    public sealed class AwardSetup : CmosMap
    {
        /// <summary>The lower bank (ports 70h/71h).</summary>
        public const int CmosSize = 0x80;
        /// <summary>The upper CMOS bank of this BIOS (UpperCmos.Detect).</summary>
        public UpperCmos.Info Upper { get; private set; }
        private const int F000 = 0x10000;

        public List<SetupItem> Items { get; } = new List<SetupItem>();
        public List<SetupItem> ExtensionItems { get; } = new List<SetupItem>();
        public override IEnumerable<SetupItem> MapItems => Items.Concat(ExtensionItems);

        /// <summary>(start, end) ranges of item records in the F000 segment, from the range table.</summary>
        public List<KeyValuePair<int, int>> Ranges { get; } = new List<KeyValuePair<int, int>>();

        /// <summary>Offset of the range table in the F000 segment.</summary>
        public int RangeTableOffset { get; private set; } = -1;

        /// <summary>Layout word format (LayoutFormat.Current when parsed).</summary>
        public LayoutFormat Format { get; private set; } = LayoutFormat.Standard;

        public bool HasStrings { get; private set; }

        /// <summary>
        /// CMOS locations the BIOS uses outside setup items. The RTC, status, checksum and standard AT
        /// locations hold for every AT BIOS; 3Ah and 7Ah-7Fh were found in the NF7 v27 code.
        /// Code-only users are not detected, so free bits are "not used by any setup item".
        /// </summary>
        private static readonly Tuple<int, int, string>[] ReservedRanges =
        {
            Tuple.Create(0x00, 0x09, "RTC time and date"),
            Tuple.Create(0x0A, 0x0D, "RTC status registers A-D"),
            Tuple.Create(0x0E, 0x0E, "POST diagnostic status"),
            Tuple.Create(0x0F, 0x0F, "Shutdown status"),
            Tuple.Create(0x10, 0x2D, "Standard AT area (drive types, equipment, memory size, HDD parameters); covered by the 2Eh-2Fh checksum"),
            Tuple.Create(0x2E, 0x2F, "Standard CMOS checksum (10h-2Dh)"),
            Tuple.Create(0x30, 0x31, "Extended memory size"),
            Tuple.Create(0x32, 0x32, "Century"),
            Tuple.Create(0x3A, 0x3A, "Reserved for possible BIOS use"),
            Tuple.Create(0x7A, 0x7F, "Reserved for possible POST and awardext use"),
        };

        internal static bool ReservedIndex(int index) =>
            ReservedRanges.Any(r => index >= r.Item1 && index <= r.Item2) || (index >= 0x68 && index <= 0x78 && index != 0x70);

        /// <summary>
        /// Award keeps the user-type (and auto-detected) geometry of each IDE drive in an 8-byte CMOS block: primary
        /// master 26h, primary slave 1Eh, secondary master 68h, secondary slave 71h (cylinders, heads, precomp, landing
        /// zone, sectors). Setup copies them in and out of its RAM fields (AN7 F000:3E2F, item-to-block table) and
        /// "load defaults" clears all four blocks (NF7 v27 E000:A77C, AN7 E000:A864: mov di,1Eh/26h/71h/68h; call clear8).
        /// No setup record names these bytes, so they looked free. Returns the block starts found in the system BIOS.
        /// </summary>
        public static List<int> IdeGeometryBlocks(byte[] system)
        {
            var blocks = new List<int>();
            if (system == null) return blocks;
            int end = Math.Min(system.Length, 0x20000) - 24;
            for (int p = 0; p < end; p++)
            {
                if (system[p] != 0xBF) continue;
                // mov di,imm8 00 / call rel16, four times in a row
                bool hit = true;
                for (int k = 0; k < 4 && hit; k++)
                    hit = system[p + k * 6] == 0xBF && system[p + k * 6 + 2] == 0 && system[p + k * 6 + 3] == 0xE8;
                if (!hit) continue;
                var found = Enumerable.Range(0, 4).Select(k => (int)system[p + k * 6 + 1]).ToList();
                int target = p + 6 + BitConverter.ToInt16(system, p + 4);
                if (target < 0 || target + 6 > system.Length) continue;
                // clear8: mov cx,8 / mov byte [bp+di],0
                if (system[target] != 0xB9 || system[target + 1] != 8 || system[target + 3] != 0xC6 || system[target + 4] != 0x03)
                    continue;
                if (found.Distinct().Count() != 4 || found.Any(i => i < 0x10 || i > 0x78)) continue;
                blocks.AddRange(found);
                break;
            }
            if (blocks.Count == 0) blocks.AddRange(new[] { 0x1E, 0x26, 0x68, 0x71 }); // standard Award places
            blocks.Sort();
            return blocks;
        }

        /// <summary>
        /// Reads the setup items from a decompressed Award system BIOS. The language module
        /// (_EN_CODE.BIN, GROUP0) gives the item names; without it names show as string ids.
        /// </summary>
        public static AwardSetup Parse(byte[] systemBios, byte[] language)
            => ParseRecords(systemBios,language,false,null);

        // A map belongs to a specific image. The record parser also serves
        // extension rebuilds, where the old descriptors must not reserve bits.
        public static AwardSetup ParseCmos(byte[] systemBios, byte[] language, byte[] page)
            => ParseRecords(systemBios,language,true,page);

        private static AwardSetup ParseRecords(byte[] systemBios, byte[] language, bool includeExtension, byte[] page)
        {
            if (systemBios == null || systemBios.Length < 0x20000)
                throw new FormatException("The system BIOS module is not 128 KB; the setup item table was not looked for.");

            var setup = new AwardSetup { HasStrings = language != null };
            setup.FindRanges(systemBios);
            if (setup.RangeTableOffset < 0)
                throw new FormatException("No setup item range table found in the F000 segment of the system BIOS.");

            var strings = new StringTable(systemBios, language);
            foreach (var r in setup.Ranges)
            {
                for (int o = r.Key; o + SetupItem.RecordSize <= r.Value; o += SetupItem.RecordSize)
                {
                    int p = F000 + o;
                    if (SetupItem.IsExtensionDefaults(systemBios, p)) continue;
                    var item = new SetupItem
                    {
                        Offset = o,
                        Flags = Word(systemBios, p),
                        NameWord = Word(systemBios, p + 0x02),
                        FlagPointer = Word(systemBios, p + 0x04),
                        FlagBit = Word(systemBios, p + 0x06),
                        CmosIndex = systemBios[p + 0x08],
                        CmosMask = Word(systemBios, p + 0x09),
                        OptionWord = Word(systemBios, p + 0x0B),
                        HelpWord = Word(systemBios, p + 0x17),
                        Min = Word(systemBios, p + 0x0D),
                        Max = Word(systemBios, p + 0x0F),
                        Layout = Word(systemBios, p + 0x11),
                    };
                    item.TextsInSystemBios = LayoutFormat.Current.TextsInSystemBios(systemBios, o);
                    item.Name = strings.Get(item.NameWord, item.TextsInSystemBios);
                    // the parts of the date and time have only codes for a label
                    if (item.Name.Length < 3 || item.Name.StartsWith("(string ", StringComparison.Ordinal))
                    {
                        string part = TweaksMenu.CodeLabel("", item.CmosIndex, item.CmosMask);
                        if (part.Contains(": ")) item.Name = part;
                    }
                    item.FirstOption = item.OptionWord != 0 ? strings.Get(item.OptionWord, item.TextsInSystemBios) : "";
                    setup.Items.Add(item);
                }
            }

            setup.Upper = UpperCmos.Detect(systemBios, setup.UpperItemBytes());
            if (setup.Upper.Loaded)
            {
                setup.MapSize = 0xF0;
                foreach (var i in setup.Items) i.UpperBank = i.CmosIndex >= 0x80 && i.CmosIndex < 0xF0;
            }
            setup.ChooseFormat();
            if (includeExtension)
            {
                var state = TweaksMenu.Detect(systemBios, language);
                if (state.ExtensionOffset >= 0)
                {
                    var launch = new ScreenItem();
                    launch.Extension = SetupScreen.ReadExtension(systemBios, language,
                        F000 + state.ExtensionStub, launch, page ?? Array.Empty<byte>());
                    if (launch.Extension == null)
                        throw new FormatException("Cannot verify Setup extension CMOS assignments.");
                    string title = setup.Items.Single(x => x.Offset == state.ExtensionOffset).Name.Trim();
                    foreach (var row in launch.Controls().Where(x => x.Mask != 0))
                    {
                        if (row.CmosIndex >= setup.MapSize)
                            throw new FormatException("Extension setting outside the active CMOS bank. " + row.Name);
                        setup.ExtensionItems.Add(new SetupItem {
                            Offset = row.Offset, Name = row.Name, UpperBank = row.CmosIndex >= CmosSize,
                            CmosIndex = (byte)row.CmosIndex, CmosMask = (ushort)row.Mask,
                            Min = (ushort)row.Min, Max = (ushort)row.Max, FirstOption = row.Options.FirstOrDefault(),
                            ExtensionPath = title + (row.ExtensionPath.Length == 0 ? "" : "/" + row.ExtensionPath)
                        });
                    }
                }
            }
            setup.BuildMap(systemBios, language);
            return setup;
        }

        /// <summary>
        /// The range table is a list of (start, end) word pairs, each followed by a 0000h word,
        /// ending with FFFFh (NF7 v27: F000:2203). Every range must hold whole 25-byte records.
        /// Its own offset is the second word behind it. The candidate with that word wins (8RDA2C10 has bytes that look like a longer
        /// table), then the one with the most records (the tail of the real table also matches).
        /// </summary>
        private void FindRanges(byte[] sb)
        {
            int best = -1, bestCount = 0;
            bool bestNamed = false;
            List<KeyValuePair<int, int>> bestRanges = null;

            for (int o = 0; o + 8 <= 0x10000; o++)
            {
                var ranges = TryRangeTable(sb, o);
                if (ranges == null || ranges.Count < 2) continue;
                int count = ranges.Sum(r => (r.Value - r.Key) / SetupItem.RecordSize);
                int end = o;
                while (Word(sb, F000 + end) != 0xFFFF) end += Word(sb, F000 + end) == 0 ? 2 : 4;
                bool named = end + 6 <= 0x10000 && Word(sb, F000 + end + 4) == o;
                if (named != bestNamed ? named : count > bestCount)
                {
                    best = o;
                    bestNamed = named;
                    bestCount = count;
                    bestRanges = ranges;
                }
            }

            if (best < 0) return;
            RangeTableOffset = best;
            Ranges.AddRange(bestRanges);
        }

        private static List<KeyValuePair<int, int>> TryRangeTable(byte[] sb, int o)
        {
            // tried at every offset of the segment, so nothing is allocated until a range is found
            List<KeyValuePair<int, int>> ranges = null;
            int p = o;
            while (p + 2 <= 0x10000)
            {
                int a = Word(sb, F000 + p);
                if (a == 0xFFFF) return ranges ?? new List<KeyValuePair<int, int>>();
                if (a == 0)
                {
                    // separators only between ranges
                    if (ranges == null) return null;
                    p += 2;
                    continue;
                }
                if (p + 4 > 0x10000) return null;
                int b = Word(sb, F000 + p + 2);
                if (b < a || (b - a) % SetupItem.RecordSize != 0 || b - a > 0x2000) return null;
                if (b > a && !LooksLikeRecord(sb, F000 + a)) return null;
                if (ranges == null) ranges = new List<KeyValuePair<int, int>>();
                ranges.Add(new KeyValuePair<int, int>(a, b));
                if (ranges.Count > 64) return null;
                p += 4;
            }
            return null;
        }

        private static bool LooksLikeRecord(byte[] sb, int p)
        {
            // Layout word: shown on a page 1..31 or hidden (0); max >= min.
            if (p + SetupItem.RecordSize > sb.Length) return false;
            int min = Word(sb, p + 0x0D), max = Word(sb, p + 0x0F);
            return max >= min;
        }

        private void ChooseFormat()
        {
            Format = LayoutFormat.Current ?? LayoutFormat.Standard;
            foreach (var i in Items) i.Format = Format;
        }

        /// <summary>CMOS bits held by something that is not a record of the image (the lifted Setup extension's fields
        /// while a regular page is edited): index, mask, reason. They count as reserved.</summary>
        public static List<Tuple<int, int, string>> HeldBits;

        // The AN7 has no native owner for 47h bit 7, but hardware testing
        // showed unreliable ROMSIP selection there. Match the Award part
        // number independently of the BIOS revision, date and POST title.
        internal static bool An7SelectorConflict(byte[] system, int index, int mask) =>
            index == 0x47 && (mask & 0x80) != 0 &&
            BiosInfo.ReadId(system)?.Value.Split('-').Contains("6A61BA1DC", StringComparer.OrdinalIgnoreCase) == true;

        /// <summary>The upper-bank bytes the setup items use, both bytes of the wide ones.</summary>
        internal List<int> UpperItemBytes() => Items.Where(i => i.CmosIndex >= 0x80 && i.CmosIndex < 0xF0 && i.CmosMask != 0)
            .SelectMany(i => (i.CmosMask & 0xFF) == 0 ? new[] { i.CmosIndex + 1 } : i.CmosMask > 0xFF ? new[] { (int)i.CmosIndex, i.CmosIndex + 1 } : new[] { (int)i.CmosIndex })
            .Distinct().ToList();

        private void BuildMap(byte[] system, byte[] language)
        {
            // Standalone profile fields have no Setup record for the allocator to discover.
            if (RomsipProfiles.ManualField(system, out int profileIndex, out int profileMask) && profileIndex < MapSize)
                for (int bit = 0; bit < 8; bit++)
                    if ((profileMask & (1 << bit)) != 0)
                    {
                        var field = Bits[profileIndex, bit];
                        field.State = CmosBitState.Reserved;
                        field.ReservedReason = "ROMSIP profile selector";
                    }
            if (MultiplierPost.Mark(system, out int markIndex, out int markBit) && markIndex < MapSize)
                for (int b = 0; b < 8; b++)
                    if ((markBit & (1 << b)) != 0)
                    {
                        Bits[markIndex, b].State = CmosBitState.Reserved;
                        Bits[markIndex, b].ReservedReason = "Multiplier patch: marks a running attempt at startup";
                        Bits[markIndex, b].MultiplierMark = true;
                    }
            int held = MultiplierListMsi.HeldMask(system, language, Items);
            for (int b = 0; b < 8; b++)
                if ((held & (1 << b)) != 0)
                {
                    Bits[MultiplierListMsi.HeldIndex, b].State = CmosBitState.Reserved;
                    Bits[MultiplierListMsi.HeldIndex, b].ReservedReason = "The BIOS's own place of the multiplier setting, needed again when the longer list is taken out";
                }
            foreach (var h in HeldBits ?? new List<Tuple<int, int, string>>())
                if (h.Item1 >= 0 && h.Item1 < MapSize)
                    for (int b = 0; b < 8; b++)
                        if ((h.Item2 & (1 << b)) != 0)
                        {
                            Bits[h.Item1, b].State = CmosBitState.Reserved;
                            Bits[h.Item1, b].ReservedReason = h.Item3;
                            Bits[h.Item1, b].MultiplierMark = false;
                        }

            foreach (int block in IdeGeometryBlocks(system))
                for (int i = block; i < block + 8 && i < MapSize; i++)
                    for (int b = 0; b < 8; b++)
                    {
                        Bits[i, b].State = CmosBitState.Reserved;
                        Bits[i, b].ReservedReason = string.Format("IDE drive geometry block {0:X2}h-{1:X2}h (Setup writes the drive's cylinders/heads/sectors here and Load Defaults clears it)", block, block + 7);
                    }

            foreach (var r in ReservedRanges)
                for (int i = r.Item1; i <= r.Item2; i++)
                    for (int b = 0; b < 8; b++)
                    {
                        Bits[i, b].State = CmosBitState.Reserved;
                        Bits[i, b].ReservedReason = r.Item3;
                    }

            // Upper bank: only the tool's range is open to new settings; the rest is the BIOS's or unchecked
            for (int i = CmosSize; i < MapSize; i++)
            {
                if (Upper.CanAllocate(i)) continue;
                string why = i < 0x90 ? "Upper bank 80h-8Fh is reserved for BIOS data"
                    : Upper.Native && i < Upper.NativeFloor ? "Reserved for native upper CMOS firmware data"
                    : Upper.Applied && (i == Upper.Check || i == Upper.Check + 1) ? "Checksum of the upper range"
                    : Upper.Applied && Upper.Taken.Contains(i) ? "Used by the BIOS itself, for example for the network (MAC) address"
                    : Upper.Applied ? "Upper bank outside the checked range (the BIOS's own, or not covered by the checksum)"
                    : !Upper.Supported ? "Upper bank not open to new settings: " + Upper.Reason
                    : i < Upper.First || i > Upper.Check + 1 ? "Upper bank outside the range for new settings (the BIOS's own, or not covered by the checksum)"
                    : "Upper bank not enabled (BIOS patches: Enable upper CMOS)";
                for (int b = 0; b < 8; b++)
                {
                    Bits[i, b].State = CmosBitState.Reserved;
                    Bits[i, b].ReservedReason = why;
                }
            }

            if (An7SelectorConflict(system, 0x47, 0x80))
            {
                var bit = Bits[0x47, 7];
                bit.BoardReserved = true;
                bit.State = CmosBitState.Reserved;
                bit.ReservedReason = "AN7 CMOS 47h/80h is unreliable in hardware tests";
            }

            foreach (var item in MapItems)
                foreach (var cb in item.CmosBytes())
                    for (int b = 0; b < 8; b++)
                        if ((cb.Value & (1 << b)) != 0) Bits[cb.Key, b].Items.Add(item);

            for (int i = 0; i < MapSize; i++)
                for (int b = 0; b < 8; b++)
                {
                    var bit = Bits[i, b];
                    if (i <= 0x0D) continue; // RTC registers: hardware, whatever setup shows there
                    if (bit.Items.Count > 1 || (bit.BoardReserved && bit.Items.Count != 0)) bit.State = CmosBitState.Shared;
                    // A setting on an IDE geometry block clashes with the BIOS, which overwrites it
                    else if (bit.Items.Count == 1 && bit.State == CmosBitState.Reserved &&
                             bit.ReservedReason != null && bit.ReservedReason.StartsWith("IDE drive geometry")) bit.State = CmosBitState.Shared;
                    else if (bit.Items.Count == 1) bit.State = CmosBitState.Setup;
                }
        }

        /// <summary>Candidate runs in one bank only. Keep whole bytes available for larger settings.</summary>
        public IEnumerable<Tuple<int, int>> FreeRuns(int values, bool upper, int ownOffset = -1,
            IEnumerable<TweakSetting> pending = null)
        {
            if (values < 1 || values > 256 || (upper && Upper?.Applied != true)) yield break;
            int mask = 1;
            while (mask < values - 1) mask = mask * 2 + 1;
            int first = upper ? Upper.AllocationFirst : 0x40;
            int end = upper ? Math.Min(MapSize, Upper.Check) : 0x7A;
            var bytes = new List<Tuple<int, int, int>>();
            for (int index = first; index < end; index++)
            {
                if (upper && !Upper.CanAllocate(index)) continue;
                int free = MaskOf(index, CmosBitState.Free);
                if (ownOffset >= 0)
                    for (int b = 0; b < 8; b++)
                    {
                        var bit = Bits[index, b];
                        if (bit.State == CmosBitState.Setup && bit.Items.Count == 1 && bit.Items[0].Offset == ownOffset)
                            free |= 1 << b;
                    }
                if (pending != null)
                    foreach (var setting in pending)
                        if (!setting.IsLabelLine && setting.Item.CmosIndex == index)
                            free &= ~setting.Item.CmosMask;
                if (free != 0) bytes.Add(Tuple.Create(index, free, Enumerable.Range(0, 8).Count(b => (free & (1 << b)) != 0)));
            }
            // Prefer high addresses in the upper bank. A free map entry cannot rule out firmware-only users.
            var runs = new List<Tuple<int, int, int>>();
            foreach (var candidate in bytes.OrderBy(x => x.Item3).ThenBy(x => upper ? -x.Item1 : x.Item1))
            {
                int rank = 0;
                for (int run = mask; run <= 255; run <<= 1)
                    if ((candidate.Item2 & run) == run) runs.Add(Tuple.Create(candidate.Item1, run, rank++));
            }
            // Offer each usable byte once before cycling through alternative masks.
            foreach (var run in runs.OrderBy(r => r.Item3)) yield return Tuple.Create(run.Item1, run.Item2);
        }

        /// <summary>The map as text, one line per CMOS byte.</summary>
        public override string ExportText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("CMOS map from the BIOS setup items");
            sb.AppendLine(string.Format("Range table at F000:{0:X4}, {1} items. Bits 7..0: S = native, E = extension, X = shared by several items, R = reserved, . = free", RangeTableOffset, Items.Count));
            sb.AppendLine("Free = not used by any setup item or known BIOS location; indirect firmware uses may be missed.");
            sb.AppendLine();
            sb.AppendLine("CMOS  bits      used  free  items / notes");
            for (int i = 0; i < MapSize; i++)
            {
                var chars = new char[8];
                for (int b = 7; b >= 0; b--)
                {
                    var s = Bits[i, b].State;
                    chars[7 - b] = s == CmosBitState.Setup ? (Bits[i,b].Items[0].IsExtension ? 'E' : 'S') : s == CmosBitState.Shared ? 'X' : s == CmosBitState.Reserved ? 'R' : '.';
                }
                sb.AppendLine(string.Format("{0:X2}h   {1}  {2:X2}h   {3:X2}h   {4}",
                    i, new string(chars), UsedMask(i), MaskOf(i, CmosBitState.Free), Describe(i)));
            }

            sb.AppendLine();
            sb.AppendLine("Setup items");
            sb.AppendLine("F000  page  sub  CMOS          min-max      name");
            foreach (var it in Items)
                sb.AppendLine(string.Format("{0:X4}  {1,4}  {2,3}  {3,-12}  {4,5}-{5,-5}  {6}",
                    it.Offset, it.Page, it.SubPage == 0 ? "" : it.SubPage.ToString(), it.CmosText, it.Min, it.Max, it.Name));
            if (ExtensionItems.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Setup extension settings");
                sb.AppendLine("CMOS / mask   min-max      page / name");
                foreach (var it in ExtensionItems)
                    sb.AppendLine(string.Format("{0,-12}  {1,5}-{2,-5}  {3} / {4}", it.CmosText, it.Min, it.Max, it.ExtensionPath, it.Name));
            }
            return sb.ToString();
        }

        /// <summary>Setup items and reserved notes for one CMOS byte.</summary>
        public override string Describe(int index)
        {
            var parts = new List<string>();
            foreach (var item in ItemsAt(index))
            {
                byte mask = item.CmosBytes().Where(c => c.Key == index).Select(c => c.Value).FirstOrDefault();
                parts.Add(item.IsExtension ? string.Format("{0} [{1:X2}h, extension {2}]", item.Name, mask, item.ExtensionPath)
                    : string.Format("{0} [{1:X2}h, p{2}]", item.Name, mask, item.Page));
            }
            string reserved = Bits[index, 0].ReservedReason;
            for (int b = 1; reserved == null && b < 8; b++) reserved = Bits[index, b].ReservedReason;
            if (reserved != null) parts.Add("(" + reserved + ")");
            return string.Join("; ", parts);
        }

        private static ushort Word(byte[] d, int o)
        {
            return (ushort)(d[o] | (d[o + 1] << 8));
        }

        /// <summary>Resolves name/option words: (index, group) into the language module, or a near pointer into F000.</summary>
        private sealed class StringTable
        {
            private readonly byte[] sb;
            private readonly byte[] lang;
            private readonly List<int> groups = new List<int>();

            public StringTable(byte[] systemBios, byte[] language)
            {
                sb = systemBios;
                lang = language;
                if (lang == null || lang.Length < 0x14) return;

                // 10h: last group number, then one word per group: offset of [count, offsets...]
                int last = Word(lang, 0x10);
                if (last > 0x40) return;
                for (int g = 0; g <= last && 0x12 + 2 * g + 1 < lang.Length; g++)
                {
                    int p = Word(lang, 0x12 + 2 * g);
                    if (p + 2 > lang.Length) break;
                    groups.Add(p);
                }
            }

            public string Get(ushort word, bool system)
            {
                int idx = word & 0xFF, grp = word >> 8;
                int lastGroup = groups.Count > 0 ? groups.Count - 1 : 0x0B;

                if (grp > lastGroup || system)
                {
                    string s = ReadString(sb, F000 + word);
                    return string.IsNullOrEmpty(s) ? string.Format("(F000:{0:X4})", word) : s;
                }

                if (grp < groups.Count)
                {
                    int p = groups[grp];
                    int count = p == 0 ? 0 : Word(lang, p);
                    if (idx < count && p + 2 + 2 * idx + 1 < lang.Length)
                    {
                        string s = ReadString(lang, Word(lang, p + 2 + 2 * idx));
                        return string.IsNullOrEmpty(s) ? string.Format("(string {0:X2}:{1:X2})", grp, idx) : s;
                    }

                    // Not in the group: the word is a near pointer into F000 (NF7: 0AE7h, 0B59h)
                    string f = ReadString(sb, F000 + word);
                    if (!string.IsNullOrEmpty(f)) return f;
                }
                return string.Format("(string {0:X2}:{1:X2})", grp, idx);
            }

            private static string ReadString(byte[] d, int o)
            {
                if (o < 0 || o >= d.Length) return null;
                o += TweaksMenu.EntryMarkLength(d, o);
                var s = new StringBuilder();
                bool space = false;
                for (int i = o; i < d.Length && d[i] != 0 && s.Length < 60; i++)
                {
                    char c = (char)d[i];
                    if (c >= 0x20 && c < 0x7F && c != ' ')
                    {
                        if (space && s.Length > 0) s.Append(' ');
                        s.Append(c);
                        space = false;
                    }
                    else
                    {
                        // spaces, box-drawing bullets (C4h) and Award control codes
                        space = true;
                    }
                }
                string text = s.ToString().TrimEnd(':', ' ').Trim();
                // Strings made of Award control codes (date/time fields) carry no readable name
                return text.Count(char.IsLetter) >= 2 ? text : null;
            }
        }
    }
}
