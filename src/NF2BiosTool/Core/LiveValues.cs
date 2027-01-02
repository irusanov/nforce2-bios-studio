using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>One "current value" line: a chipset register field shown read-only in setup.</summary>
    public sealed class LiveLine
    {
        public string Label { get; set; }
        /// <summary>Config address in CF8h form (80000000h | bus/dev/fn | dword offset), or a ROMSIP one (extension pages only).</summary>
        public uint PciAddress { get; set; }
        public int Shift { get; set; }
        /// <summary>Field mask after the shift (at most FFFFh).</summary>
        public int Mask { get; set; }
        /// <summary>Added to the field before printing (e.g. +1 where the register holds value-1).</summary>
        public int Add { get; set; }
        public bool Hex { get; set; }
        /// <summary>Digits: decimal 2-5, hex 1-4.</summary>
        public int Digits { get; set; } = 2;
        /// <summary>The line goes right below this record (or at the end of the page when -1); for an inline value, the setting itself.</summary>
        public int After { get; set; } = -1;
        /// <summary>Page of a separate line when After is unknown (-1: the page given to Apply).</summary>
        public int Page { get; set; } = -1;
        /// <summary>
        /// Inline: no line of its own; the value is printed as "(12)" in the label area of the setting (After), just left
        /// of its "[option]", and redrawn with the setting.
        /// </summary>
        public bool Inline { get; set; }

        /// <summary>Inline only: text after the number, e.g. "T" for "(2T)" (at most 3 characters).</summary>
        public string Suffix { get; set; } = "";

        /// <summary>Characters an inline value takes on screen: "(" digits suffix ")".</summary>
        internal byte Format;
        internal byte[] Labels = Array.Empty<byte>();
        public string Placeholder => Format == 0 ? new string('?', Digits) + Suffix :
            LiveValues.Placeholder(Format, Format & 31);
        public int InlineWidth => Placeholder.Length + 2;
        public string Description => NftAction.IsRomsipAddress(PciAddress)
            ? $"{Label}   loaded ROMSIP table {(PciAddress&255)+(Shift>>3):X2}h >> {Shift&7} & {Mask:X}h"
            : $"{Label}   D{(PciAddress>>11)&31}F{(PciAddress>>8)&7} {PciAddress&252:X2}h >> {Shift} & {Mask:X}h";

        public override string ToString()
        {
            return string.Format("{0}: D0F{1} {2:X2}h >> {3} & {4:X}h{5} ({6} {7})", Label, (PciAddress >> 8) & 7, PciAddress & 0xFC, Shift, Mask,
                Add != 0 ? (Add > 0 ? " + " : " - ") + Math.Abs(Add) : "", Hex ? "hex" : "dec", Digits) + (string.IsNullOrEmpty(Suffix) ? "" : ", \"" + Suffix + "\"") + (Inline ? ", inline" : "");
        }
    }

    /// <summary>When a parent/child link greys the children (the setup engine's routines in awardext).</summary>
    public enum LinkKind
    {
        /// <summary>Children editable only while the parent has the value (greyed otherwise).</summary>
        EnableWhenEqual,
        /// <summary>Children greyed while the parent has the value (e.g. stock Voltage Control = Auto).</summary>
        DisableWhenEqual,
        /// <summary>Stock only: greyed while the parent is below the value (e.g. Memory Timings below Manual).</summary>
        DisableWhenBelow,
        /// <summary>Stock only: greyed while the parent is above the value.</summary>
        DisableWhenAbove,
    }

    /// <summary>
    /// A parent/child link: when the parent's value changes (and when it is drawn) the setup engine makes the children
    /// editable or greyed (read-only), the same way stock Memory Timings and Voltage Control do it.
    /// </summary>
    public sealed class ItemLink
    {
        public int Parent { get; set; }
        public int Value { get; set; }
        public LinkKind Kind { get; set; }
        public List<int> Children { get; } = new List<int>();
        /// <summary>Found in a stock handler. Only its verified child list is editable.</summary>
        public bool Stock { get; set; }
        internal int StockList, StockOperand, StockThunk;

        public bool ChildrenEnabled(int parentValue)
        {
            switch (Kind)
            {
                case LinkKind.EnableWhenEqual: return parentValue == Value;
                case LinkKind.DisableWhenEqual: return parentValue != Value;
                case LinkKind.DisableWhenBelow: return parentValue >= Value;
                default: return parentValue <= Value;
            }
        }

        public ItemLink Copy()
        {
            var l = new ItemLink { Parent = Parent, Value = Value, Kind = Kind, Stock = Stock };
            l.Children.AddRange(Children);
            return l;
        }
    }

    /// <summary>
    /// Read-only setup lines that show the current value of a chipset register (e.g. the tRC the board runs with), built
    /// like the PC Health lines: a display-only record (flags 0004h, CMOS FDh, name = near pointer into F000) whose
    /// handler is found through a "$ml$" list. The setup engine collects the second list of every item range (pointer
    /// table F000:2241, 4 bytes per range on NF7 v27; awardext.rom 587Eh) into one table and calls the handler while
    /// drawing the item, with the cursor after the label. Each generated handler: call the guard (F000:228Fh), skip when
    /// AL = AAh, read the register through CF8h/CFCh, shift, mask, add, print with the BIOS's own number routines
    /// (F000:28B0h... 2 to 5 digits) or as hex digits through the character routine.
    /// The block (handlers, names, the new $ml$ lists) goes at the top of the free F000 area after the relocated range;
    /// the main range's list pointers are repointed to it and restored when the lines are removed.
    /// </summary>
    public static class LiveValues
    {
        private const int F = 0x10000;
        private const int RecordSize = TweaksMenu.RecordSize;
        private static readonly byte[] Signature = Encoding.ASCII.GetBytes("NF2LIVE\0");
        /// <summary>
        /// Handler pairs the setup engine can collect: awardext 587E copies the second $ml$ list of every item range into a
        /// 200h-byte RAM table (8F04h, after the first lists' table at 8D04h) ending with an FFFFh word: 127 pairs in all,
        /// stock ones included. Our lines, inline values and link parents share what the stock items leave.
        /// </summary>
        public const int MaxHandlerPairs = 127;
        private const int HeaderSize = 24;   // signature, orig list1, orig list2, F000 size, slot, E000 block, E000 size; then "$ml$"

        public sealed class Info
        {
            public string Unsupported { get; set; }
            public int Guard { get; set; } = -1;
            public int PrintFar { get; set; } = -1;   // far entries: 2, 3, 4, 5 digits at +0, +0Eh, +18h, +22h
            public int PutsFar { get; set; } = -1;    // far: print ds:si
            /// <summary>The setup's variables: cursor column at [bp+this], row behind it, number buffer 4 further. 101h, on Gigabyte 102h.</summary>
            public int Cursor { get; set; } = 0x101;
            public int Slot { get; set; } = -1;       // F000 offset of the main range's (list1, list2) pointers
            public int ListTable { get; set; } = -1;  // F000: (list1, list2) pointers of every range
            public int ListTableEnd { get; set; } = -1;
            public int Block { get; set; } = -1;      // our F000 block, when present
            public int Dispatch { get; set; } = -1;
            public int BlockSize { get; set; }
            public int BodyBlock { get; set; } = -1;  // our E000 block
            public int BodySize { get; set; }
            public int E000Free { get; set; } = -1;   // start of the free E000 area for the bodies
            public int E000FreeEnd { get; set; } = -1;
            public List<int> Records { get; } = new List<int>();
            public List<LiveLine> Lines { get; } = new List<LiveLine>();
            /// <summary>Parent/child links the tool added (in the same block).</summary>
            public List<ItemLink> Links { get; } = new List<ItemLink>();
            /// <summary>F000 near routines that run the engine's grey-out over a child list (-1 = not found).</summary>
            public int ThunkEnableWhenEqual { get; set; } = -1;
            public int ThunkDisableWhenEqual { get; set; } = -1;

            /// <summary>Areas that must be unused at run time (debug commands), when lines are present.</summary>
            public string DebugCommands
            {
                get
                {
                    if (Block < 0) return "";
                    string f = string.Format("d f000:{0:x4} l {1:x}", Block, BlockSize);
                    if (Dispatch>=0) f+=string.Format(" and d f000:{0:x4} l {1:x}",Dispatch,Footer+8-Dispatch);
                    return BodySize > 0 ? f + string.Format(" and d e000:{0:x4} l {1:x}", BodyBlock, BodySize) : f;
                }
            }
        }

        // A separate dispatcher keeps the engine's near calls in F000. Keep
        // the item lists and dependency chains in the original block.
        private const int Footer=0xE000-TweaksMenu.Margin-8;
        private static readonly byte[] DispatchTag=Encoding.ASCII.GetBytes("NFD1");
        private static int DispatchStart(byte[] sys,int blk)
        {
            if (!Match(sys,F+Footer,DispatchTag) || W(sys,F+Footer+4)!=blk) return -1;
            int p=W(sys,F+Footer+6), tail=TweaksMenu.RoutingTail(sys);
            if (tail<0 || p<tail+TweaksMenu.Margin || p+DispatcherSize+EntrySize>Footer ||
                (Footer-p-DispatcherSize)%EntrySize!=0 || sys[F+p]!=0xE8 ||
                !Match(sys,F+p+3,0x9A,(byte)(W(sys,F+blk+16)+8),(byte)((W(sys,F+blk+16)+8)>>8),0,0xE0,0xC3))
                throw new InvalidOperationException("Invalid Current Values dispatcher.");
            for (int h=p+DispatcherSize;h<Footer;h+=EntrySize)
                if (sys[F+h]!=0xE8 || h+3+(short)W(sys,F+h+1)!=p || sys[F+h+3]!=0xC3)
                    throw new InvalidOperationException("Invalid Current Values entry.");
            return p;
        }

        private static bool InDispatch(int start,int h) => start>=0 && h>=start+DispatcherSize &&
            h<Footer && (h-start-DispatcherSize)%EntrySize==0;

        internal static bool TrySplit(byte[] sys,ref byte[] lang,byte[] ext)
        {
            var info=Detect(sys,lang,ext);
            if (info.Block<0 || info.Dispatch>=0 || info.Lines.Count==0 || info.Unsupported!=null) return false;
            var copy=(byte[])sys.Clone();
            var text=(byte[])lang.Clone();
            Apply(copy,ref text,ext,-1,info.Lines,null,info.Records.ToList(),true);
            var moved=Detect(copy,text,ext);
            if (moved.Dispatch<0 || moved.Lines.Count!=info.Lines.Count || moved.Links.Count!=info.Links.Count) return false;
            Array.Copy(copy,sys,sys.Length);
            lang=text;
            return true;
        }

        /// <summary>
        /// The pair of list pointers that belongs to the item range at a distance from the start of the range table, or -1.
        /// awardext: mov si, table; mov bx, buffer; mov cx, 2; push cx; mov di, es:[si]
        /// </summary>
        internal static int ListSlot(byte[] ext, int d, out int table, out int tableEnd)
        {
            table = tableEnd = -1;
            int at = FindPattern(ext, 0, ext.Length, new int[] { 0xBE, -1, -1, 0xBB, -1, -1, 0xB9, 0x02, 0x00, 0x51, 0x26, 0x8B, 0x3C });
            if (at < 0) return -1;
            table = W(ext, at + 1);
            int endAt = FindPattern(ext, at, Math.Min(ext.Length, at + 48), new int[] { 0x81, 0xFE, -1, -1 });
            tableEnd = endAt >= 0 ? W(ext, endAt + 2) : -1;
            return d >= 0 && d % 6 == 0 && tableEnd > table && table + 4 * (d / 6) + 4 <= tableEnd ? table + 4 * (d / 6) : -1;
        }

        public static Info Detect(byte[] sys, byte[] lang, byte[] ext)
        {
            var info = new Info();
            var st = TweaksMenu.Detect(sys, lang);
            if (st.Unsupported != null) { info.Unsupported = st.Unsupported; return info; }
            if (!st.Relocated) { info.Unsupported = "Prepare the BIOS first (the lines go into the relocated item range)."; return info; }
            if (ext == null) { info.Unsupported = "No awardext.rom."; return info; }

            info.Guard = FindPattern(sys, F, F + 0x10000, new int[] { 0xE8, -1, -1, 0x74, 0x04, 0x83, 0xC4, 0x02, 0xC3, 0xC3 });
            if (info.Guard >= 0)
            {
                int t = info.Guard + 3 + (short)W(sys, info.Guard + 1);
                if (!Match(sys, t, 0x50, 0x8C, 0xC8, 0x3D, 0x00, 0xF0, 0x58, 0xC3)) info.Guard = -1;
            }
            int p2 = FindPattern(sys, F, F + 0x10000, new int[] { 0xE8, 0x01, 0x00, 0xCB, 0x57, 0x32, 0xE4, 0xBF });
            if (p2 >= 0 && Match(sys, p2 + 0x0E, 0xE8, 0x01, 0x00, 0xCB) && Match(sys, p2 + 0x18, 0xE8, 0x01, 0x00, 0xCB) && Match(sys, p2 + 0x22, 0xE8, 0x01, 0x00, 0xCB)) info.PrintFar = p2;
            // number buffer printer: push ds; mov si,bp; add si,105h (Gigabyte 106h); push ss; pop ds; call puts
            int pb = FindPattern(sys, F, F + 0x10000, new int[] { 0x1E, 0x8B, 0xF5, 0x81, 0xC6, -1, 0x01, 0x16, 0x1F, 0xE8 });
            if (pb >= 0 && (sys[pb + 5] == 5 || sys[pb + 5] == 6))
            {
                info.Cursor = W(sys, pb + 5) - 4;
                int puts = pb + 12 + (short)W(sys, pb + 10);
                for (int i = F; i + 4 <= F + 0x10000 && info.PutsFar < 0; i++)
                    if (sys[i] == 0xE8 && sys[i + 3] == 0xCB && i + 3 + (short)W(sys, i + 1) == puts) info.PutsFar = i;
            }

            var thunks = FindLinkThunks(sys, ext);
            info.ThunkDisableWhenEqual = thunks[LinkKind.DisableWhenEqual];
            info.ThunkEnableWhenEqual = thunks[LinkKind.EnableWhenEqual];

            int table, tableEnd;
            info.Slot = ListSlot(ext, st.RangeEntry - st.RangeTable, out table, out tableEnd);
            if (info.Slot >= 0) { info.ListTable = table; info.ListTableEnd = tableEnd; }
            if (info.Guard < 0 || info.PrintFar < 0 || info.PutsFar < 0 || info.Slot < 0)
            {
                info.Unsupported = "This BIOS's setup code is not the known Award 6.00PG layout (guard, number printing or the $ml$ pointer table not found).";
                return info;
            }
            info.Guard -= F; info.PrintFar -= F; info.PutsFar -= F;

            int l1 = W(sys, F + info.Slot), l2 = W(sys, F + info.Slot + 2);
            int blk = l1 - HeaderSize - 4;
            if (blk > 0 && Match(sys, F + blk, Signature) && Match(sys, F + l1 - 4, 0x24, 0x6D, 0x6C, 0x24))
            {
                info.Block = blk;
                info.Dispatch=DispatchStart(sys,blk);
                info.BlockSize = W(sys, F + blk + 12);
                info.BodyBlock = W(sys, F + blk + 16);
                info.BodySize = W(sys, F + blk + 18);
                info.Links.AddRange(ReadLinks(sys, blk, thunks));
                foreach (var pr in Pairs(sys, l2))
                {
                    if (pr.Key == 0xFFFF) continue;                          // its record was removed
                    if ((pr.Value < blk || pr.Value >= blk + info.BlockSize) && !InDispatch(info.Dispatch,pr.Value)) continue; // an original pair
                    if (IsLinkStub(sys, pr.Value)) continue;                 // a link's parent
                    info.Records.Add(pr.Key);
                    var line = Decode(sys, lang, pr.Key, pr.Value);
                    if (line.Inline) line.After = pr.Key;
                    info.Lines.Add(line);
                }
                // separate lines: the item drawn just above each one (its setting), so a rebuild can put it back there
                var setupNow = AwardSetup.Parse(sys, lang);
                for (int k = 0; k < info.Lines.Count; k++)
                {
                    if (info.Lines[k].Inline) continue;
                    var me = setupNow.Items.FirstOrDefault(i => i.Offset == info.Records[k]);
                    if (me == null) continue;
                    // screen order (row key, then record order: AN7 pages share row keys)
                    var order = setupNow.Items.Where(i => i.Page == me.Page).OrderBy(i => i.Row).ToList();
                    var above = order.Take(order.IndexOf(me)).Where(i => !info.Records.Contains(i.Offset)).LastOrDefault();
                    info.Lines[k].After = above != null ? above.Offset : -1;
                    info.Lines[k].Page = me.Page;
                }
            }

            // free E000 area: the largest zero run of the E000 half (bodies go there, far-called like the stock setup handlers)
            int bs = -1, be = -1;
            for (int i = 0; i < 0x10000;)
            {
                if (sys[i] != 0) { i++; continue; }
                int s0 = i;
                while (i < 0x10000 && sys[i] == 0) i++;
                if (i - s0 > be - bs) { bs = s0; be = i; }
            }
            if (info.BodyBlock >= 0) { info.E000Free = info.BodyBlock; info.E000FreeEnd = info.BodyBlock + info.BodySize; }
            else if (be - bs >= 0x200) { info.E000Free = (bs + 0x40 + 15) & ~15; info.E000FreeEnd = be - 0x40; }
            return info;
        }
        /// <summary>Only custom settings have automatic suggestions. Stock readings are explicit.</summary>
        /// <param name="crCmos">CMOS index and bit of the Command Rate item the boot hook reads (-1: no hook); it has no
        /// register writes in the option ROM, its value is D0F1 84h bit 29 (0 = 1T, 1 = 2T).</param>
        public static List<LiveLine> Suggest(byte[] sys, byte[] lang, NftRom rom, int crCmos = -1, int crBit = 0)
        {
            return Suggest(sys, lang, rom, crCmos, crBit, false);
        }

        private static List<LiveLine> Suggest(byte[] sys, byte[] lang, NftRom rom, int crCmos, int crBit, bool allPages)
        {
            var list = new List<LiveLine>();
            var st = TweaksMenu.Detect(sys, lang);
            foreach (var it in AwardSetup.Parse(sys, lang).Items.OrderBy(i => i.Row))
            {
                if (!allPages && (!st.HasWorkPage || it.Page != st.Page)) continue;
                if (!st.IsSetting(it, allPages) || st.StockRecords.Contains(it.Offset)) continue;
                var f = rom?.FindField(it.CmosIndex, it.CmosMask);
                if (crCmos >= 0 && it.CmosIndex == crCmos && (it.CmosMask & crBit) != 0)
                {
                    list.Add(new LiveLine
                    {
                        Label = ShortLabel(TweaksMenu.ReadItemText(sys, lang, it.Offset).Name),
                        PciAddress = 0x80000184, Shift = 29, Mask = 1, Add = 1, Digits = 2, Suffix = "T",
                        After = it.Offset, Format = 1,
                    });
                    continue;
                }
                if (f == null || f.Actions.Count == 0) continue;
                var text=TweaksMenu.ReadItemText(sys,lang,it.Offset);
                var shown=Readable(f.Actions[0]);
                if (shown==null) continue;
                var line=RegisterField(shown,ShortLabel(text.Name));
                if (line==null) continue;
                var setting=new TweakSetting { Relative=f.Relative };
                setting.Writes.Add(f.Actions[0]);
                setting.Lut.AddRange(f.Lut);
                if (W(sys,F+it.Offset+13)==0)
                {
                    if (text.Options.Count==0)
                    {
                        setting.Item.KeyInMax=W(sys,F+it.Offset+15);
                        setting.Item.KeyInHex=sys[F+it.Offset+1]==7;
                    }
                    else setting.Item.Options.AddRange(text.Options);
                }
                line.Format=CurrentFormat(setting,line,out var map);
                if (map!=null)
                {
                    // Native option strings may contain Award tokens. Store only printable labels.
                    line.Labels = NativeLabels(map, text.Options);
                }
                line.After=it.Offset;
                list.Add(line);
            }
            return list;
        }

        internal static byte[] NativeLabels(byte[] map, IList<string> options)
        {
            var labels = new List<byte> { map[0] };
            for (int i = 1; i < map.Length; i += 4)
            {
                labels.Add(map[i]);
                labels.Add(map[i + 1]);
                labels.Add(map[i + 3]);
                labels.AddRange(Encoding.ASCII.GetBytes(options[map[i + 2]].TrimEnd()));
            }
            return labels.ToArray();
        }

        internal static bool CanMapStock(TweaksMenu.State state, SetupItem item)
        {
            return item.Page != 0 && item.UsesCmos && (item.Flags & 4) == 0 &&
                (!state.IsSetting(item, true) || state.StockRecords.Contains(item.Offset));
        }

        // The existing numeric handler (Format 0) embeds the complete read in the BIOS.
        public static LiveLine ManualReading(SetupItem item, int device, int function, int register, uint mask, bool hex, bool cas)
        {
            if (device < 0 || device > 31 || function < 0 || function > 7 || register < 0 || register > 255)
                throw new ArgumentException("Use PCI device 0–31, function 0–7 and register 00–FFh.");
            int shift = 8 * (register & 3);
            if (mask == 0 || mask > (uint.MaxValue >> shift))
                throw new ArgumentException("The mask must select bits within one aligned PCI dword.");
            while ((mask & 1) == 0) { shift++; mask >>= 1; }
            if (mask > 65535 || (mask & (mask + 1)) != 0)
                throw new ArgumentException("Select one contiguous field of 1–16 bits.");
            var line = new LiveLine {
                Label = ShortLabel(item.Name ?? ""), After = item.Offset,
                PciAddress = 0x80000000u | (uint)((device << 11) | (function << 8) | (register & 252)),
                Mask = (int)mask, Shift = shift, Hex = hex,
                Digits = hex ? mask.ToString("X").Length : Math.Max(2, mask.ToString().Length)
            };
            if (cas)
            {
                if (line.PciAddress != 0x800001B0 || shift != 4 || mask != 7 || hex)
                    throw new ArgumentException("CAS decoding requires D0F1 B0h mask 70h and decimal display.");
                line.Format = 0x83;
                line.Labels = NativeLabels(new byte[] { 3, 2,0,0,3, 6,0,1,3, 3,0,2,3 },
                    new[] { "2.0", "2.5", "3.0" });
            }
            return line;
        }

        /// <summary>
        /// The register that shows what a ROMSIP table write put into effect at reset: the chipset reports the S2K delays of
        /// the multiplier row (bytes 6-7) in D0F0 E4h. Null when nothing reports the bits.
        /// </summary>
        internal static NftAction Readable(NftAction a)
        {
            if (!a.IsRomsip) return a;
            if (!a.EveryRow || a.Register != 0x84 || !NftRom.IsContiguous(a.WriteMask)) return null;
            int low = 0;
            while (((a.WriteMask >> low) & 1) == 0) low++;
            if (a.Multiplier != 1u << low) return null;
            // row bits 16-21, 24-25, 26 and 27-29 -> register bits 0-5, 7-8, 10 and 12-14
            foreach (var part in new[] { new[] { 16, 4, 0 }, new[] { 20, 2, 4 }, new[] { 24, 2, 7 }, new[] { 26, 1, 10 }, new[] { 27, 3, 12 } })
                if (low >= part[0] && (a.WriteMask >> part[0]) < 1u << part[1])
                {
                    int at = low - part[0] + part[2];
                    return new NftAction { PciAddress = NftAction.MakeAddress(0, 0, 0, 0xE4), WriteMask = a.WriteMask >> low << at, Multiplier = 1u << at };
                }
            return null;
        }

        /// <summary>
        /// What an extension page reads for a write: the register, or, for ROMSIP bits that no register reports, the table
        /// itself. Then the address stays a ROMSIP one (NftAction.IsRomsip), and the page reads the slot the chipset loaded.
        /// </summary>
        private static NftAction Shown(NftAction a)
        {
            return Readable(a) ?? (!NftRom.IsContiguous(a.WriteMask) ? null
                : new NftAction { PciAddress = a.TargetAddress, WriteMask = a.WriteMask, Multiplier = a.Multiplier });
        }

        /// <summary>
        /// A value whose bits run from the end of one ROMSIP dword into the next one takes two writes. The page can still read
        /// it in one piece, as the dword that starts at the byte with the lowest bit. False when the setting is not like that.
        /// </summary>
        private static bool Straddles(TweakSetting s, out NftAction low, out NftAction high, out int lowBit, out int width)
        {
            low = high = null;
            lowBit = width = 0;
            if (s.Writes.Count != 2 || !s.Writes.All(w => w.IsRomsip && NftRom.IsContiguous(w.WriteMask)) || s.Writes[0].EveryRow != s.Writes[1].EveryRow) return false;
            low = s.Writes[0].Register < s.Writes[1].Register ? s.Writes[0] : s.Writes[1];
            high = low == s.Writes[0] ? s.Writes[1] : s.Writes[0];
            // the page reads 16 bytes of the table at a time
            if (high.Register != low.Register + 4 || (low.Register & 12) == 12 || (low.WriteMask & 0x80000000) == 0 || (high.WriteMask & 1) == 0) return false;
            while (((low.WriteMask >> lowBit) & 1) == 0) lowBit++;
            if (lowBit == 0) return false;
            width = 32 - lowBit;
            for (uint m = high.WriteMask; m != 0; m >>= 1) width++;
            return width <= 16;
        }

        // The lowest contiguous run in the first write, including replicated drive fields.
        private static LiveLine RegisterField(NftAction a,string label)
        {
            uint m=a.WriteMask;
            if (m==0) return null;
            int shift=0,width=0;
            while (((m>>shift)&1)==0) shift++;
            while (width<16 && shift+width<32 && ((m>>(shift+width))&1)!=0) width++;
            int max=(1<<width)-1;
            bool hex=width>=8 && width%4==0;
            return new LiveLine { Label=label,PciAddress=a.PciAddress&0xfffffffc,
                Shift=shift+(int)(a.PciAddress&3)*8,Mask=max,Hex=hex,
                Digits=hex ? width/4 : Math.Max(2,max.ToString().Length) };
        }

        internal static string Placeholder(int format,int width) => format==1 ? "?T" : new string('?',width);

        // Bits 0-4 hold the preview width, 5 selects hexadecimal fallback,
        // 6 denotes numeric display and 7 adds a shared reverse lookup pointer.
        // Command Rate keeps its original 1T/2T encoding.
        internal static byte CurrentFormat(TweakSetting setting,LiveLine field,out byte[] map)
        {
            map=null;
            if (field.Add==1) return 1;
            var item=setting.Item;
            NftAction low, high;
            int lowBit, bits;
            bool two=Straddles(setting,out low,out high,out lowBit,out bits);
            var write=two ? low : Shown(setting.Writes[0]);
            int shift=two ? lowBit : field.Shift-(int)(write.PciAddress&3)*8;
            int Raw(uint v) => (int)(NftRom.WrittenBits(write,v)>>shift |
                (two ? NftRom.WrittenBits(high,v)<<(32-lowBit) : 0))&field.Mask;
            bool hex=field.Hex || (item.KeyInMax>0 && item.KeyInHex);
            int width=field.Mask.ToString(hex ? "X" : "D").Length;
            if (!setting.Relative && item.KeyInMax>0 && setting.Lut.Count==0 &&
                Raw(1)==1 && item.KeyInMax<=field.Mask)
            {
                hex=item.KeyInHex;
                width=field.Mask.ToString(hex ? "X" : "D").Length;
            }
            if (!setting.Relative && item.KeyInMax==0 && item.Options.Count>1 && item.Options.Count<=256)
            {
                // Index zero is skipped by NFT. A zero *register* value can still
                // have an explicit option, e.g. Disabled, through the lookup table.
                int count=item.Options.Count-1;
                if (setting.Lut.Count!=0) count=Math.Min(count,setting.Lut.Count);
                var choices=Enumerable.Range(1,count).Select(i=>new {
                    Index=i, Bits=Raw(setting.Lut.Count==0 ? (uint)i : setting.Lut[i-1]),
                    Text=item.Options[i].TrimEnd()
                }).ToArray();
                bool identity=choices.Length>0;
                int digits=1;
                foreach (var choice in choices)
                {
                    string text=choice.Text;
                    if (text.EndsWith(" Cycles",StringComparison.OrdinalIgnoreCase))
                        text=text.Substring(0,text.Length-7);
                    if (!int.TryParse(text,System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,out int number) || number!=choice.Bits)
                    { identity=false; break; }
                    digits=Math.Max(digits,text.Length);
                }
                if (identity) return (byte)(0x40|Math.Min(5,digits));
                var entries=new List<byte>{0};
                foreach (var group in choices.GroupBy(c=>c.Bits))
                {
                    var choice=group.First();
                    if (group.Any(c=>c.Text!=choice.Text) || choice.Text.Length<1 || choice.Text.Length>18 || choice.Text.Any(c=>c<32 || c>126)) continue;
                    width=Math.Max(width,choice.Text.Length);
                    entries.Add((byte)choice.Bits);
                    entries.Add((byte)(choice.Bits>>8));
                    entries.Add((byte)choice.Index);
                    entries.Add((byte)choice.Text.Length);
                    entries[0]++;
                }
                if (entries[0]!=0) map=entries.ToArray();
            }
            return (byte)((map==null ? 0x40 : 0x80)|(hex ? 32 : 0)|width);
        }

        public static LiveLine ExtensionField(TweakSetting setting)
        {
            string name=setting.Item.Name;
            if (setting.Writes.Count==0)
                return setting.IsCommandRate
                    ? new LiveLine { Label=name,PciAddress=0x80000184,Shift=29,Mask=1,Add=1,Suffix="T" } : null;
            NftAction low, high;
            int lowBit, width;
            if (Straddles(setting,out low,out high,out lowBit,out width))
            {
                int max=(1<<width)-1;
                bool hex=width>=8 && width%4==0;
                return new LiveLine { Label=name,PciAddress=low.TargetAddress|(uint)(lowBit>>3),Shift=lowBit&7,Mask=max,Hex=hex,
                    Digits=hex ? width/4 : Math.Max(2,max.ToString().Length) };
            }
            var action=Shown(setting.Writes[0]);
            if (action==null) return null;
            var line=RegisterField(action,name);
            if (line==null || (!action.IsRomsip && (action.PciAddress&0xffff0000)!=0x80000000) ||
                line.Shift>=32 || ((ulong)line.Mask<<line.Shift)>uint.MaxValue) return null;
            return line;
        }

        /// <summary>Reconcile generated displays on the proposed setup copy before committing an edit.</summary>
        internal static void Synchronize(byte[] before, byte[] sys, ref byte[] lang, byte[] ext, NftRom rom,
            int crCmos = -1, int crBit = 0)
        {
            if (before.Length < 2 * F || FindBlock(before) < 0) return;
            var old = Detect(before, lang, ext);
            if (old.Unsupported != null) throw new InvalidOperationException(old.Unsupported);
            if (old.Lines.Count == 0) return;
            var now = Detect(sys, lang, ext);
            if (now.Unsupported != null) throw new InvalidOperationException(now.Unsupported);
            var originalText = lang;
            var previous = AwardSetup.Parse(before, originalText).Items.ToDictionary(i => i.Offset);
            var current = AwardSetup.Parse(sys, lang).Items.ToDictionary(i => i.Offset);
            var suggestions = Suggest(sys, lang, rom, crCmos, crBit, true).ToDictionary(l => l.After);
            var state = TweaksMenu.Detect(sys, lang);
            var lines = new List<LiveLine>();
            var records = new List<int>();
            var remove = new List<int>();
            bool changed = old.Lines.Count != now.Lines.Count;
            for (int k = 0; k < now.Lines.Count; k++)
            {
                var line = now.Lines[k];
                int record = now.Records[k];
                int owner = record;
                if (!line.Inline)
                {
                    // A separate display survives a deletion and then appears underneath
                    // a different setting. Follow its original owner, never that new neighbour.
                    int slot = current[record].NameWord;
                    int index = old.Records.FindIndex(r => previous[r].NameWord == slot);
                    if (index < 0 || !previous.TryGetValue(old.Lines[index].After, out var item))
                        throw new InvalidOperationException("Cannot identify the setting for " + line.Label + ". Remove its current value first.");
                    // A manual page reorder can separate a line from its original setting.
                    // Prefer a unique matching label over an unrelated preceding row.
                    if (ShortLabel(TweaksMenu.ReadItemTextAt(before, originalText, item.Offset).Name) != line.Label)
                    {
                        var named = previous.Values.Where(i => i.Page == item.Page && i.UsesCmos &&
                            ShortLabel(TweaksMenu.ReadItemTextAt(before, originalText, i.Offset).Name) == line.Label).ToList();
                        if (named.Count == 1) item = named[0];
                    }
                    var candidates = current.Values.Where(i => i.Page == item.Page && i.UsesCmos &&
                        (i.NameWord == item.NameWord || (i.CmosIndex == item.CmosIndex && i.CmosMask == item.CmosMask))).ToList();
                    var match = candidates.FirstOrDefault(i => i.NameWord == item.NameWord);
                    if (match == null && candidates.Count == 1) match = candidates[0];
                    owner = match?.Offset ?? -1;
                }
                suggestions.TryGetValue(owner, out var next);
                if (current.TryGetValue(owner, out var stock) && CanMapStock(state, stock) &&
                    (line.Format == 0 || next == null))
                {
                    line.After = owner;
                    next = line;
                }
                if (next == null)
                {
                    if (!line.Inline) remove.Add(record);
                    changed = true;
                    continue;
                }
                next.Inline = line.Inline;
                if (!line.Inline && line.Label != next.Label)
                {
                    TweaksMenu.SetItemText(sys, ref lang, record, next.Label.PadRight(27) + ":", null, null);
                    changed = true;
                }
                if (line.PciAddress != next.PciAddress || line.Shift != next.Shift || line.Mask != next.Mask ||
                    line.Hex != next.Hex || line.Digits != next.Digits || line.Add != next.Add ||
                    line.Format != next.Format || !line.Labels.SequenceEqual(next.Labels) ||
                    (line.Inline && line.Suffix != next.Suffix)) changed = true;
                lines.Add(next);
                records.Add(record);
            }
            if (!changed) return;

            // Delete only obsolete display records. Reuse surviving labels and links
            // instead of allocating more language entries on every register edit.
            foreach (int offset in remove.OrderByDescending(o => o))
            {
                TweaksMenu.RemoveRecordForLive(sys, lang, offset);
                for (int k = 0; k < records.Count; k++)
                {
                    if (records[k] > offset) records[k] -= RecordSize;
                    if (lines[k].After > offset) lines[k].After -= RecordSize;
                }
            }
            Apply(sys, ref lang, ext, -1, lines, null, records);
        }

        /// <summary>Replaces the live lines with the given ones (none = remove them all).</summary>
        /// <param name="links">Parent/child links to keep in the block; null = keep the ones it has.</param>
        public static List<string> Apply(byte[] sys, ref byte[] lang, byte[] ext, int page, IList<LiveLine> lines, IList<ItemLink> links = null)
        {
            return Apply(sys, ref lang, ext, page, lines, links, null);
        }

        /// <summary>
        /// Replaces the parent/child links (none = remove them) and keeps the current value lines as they are: their
        /// records, labels and places stay, only the handler block is rebuilt.
        /// </summary>
        public static List<string> SetLinks(byte[] sys, ref byte[] lang, byte[] ext, IList<ItemLink> links)
        {
            var info = Detect(sys, lang, ext);
            if (info.Unsupported != null) throw new InvalidOperationException(info.Unsupported);
            return Apply(sys, ref lang, ext, -1, info.Lines, links ?? new List<ItemLink>(), info.Records.ToList());
        }

        // keepRecords: the lines' current records (parallel to lines), kept in place instead of removed and added again
        private static List<string> Apply(byte[] sys, ref byte[] lang, byte[] ext, int page, IList<LiveLine> lines, IList<ItemLink> links, List<int> keepRecords, bool forceSplit=false)
        {
            var log = new List<string>();
            var info = Detect(sys, lang, ext);
            if (info.Unsupported != null) throw new InvalidOperationException(info.Unsupported);
            links = (links ?? info.Links).Where(k => !k.Stock).Select(k => k.Copy()).ToList();
            foreach (var k in links) CheckLink(k, info);
            int rangeEndBefore = TweaksMenu.Detect(sys, lang).RangeEnd;
            foreach (var l in lines) Check(l);

            // 1. remove the old lines and blocks
            if (info.Block >= 0)
            {
                var gone = keepRecords != null ? new List<int>() : info.Records.Where((r, k) => !info.Lines[k].Inline).OrderByDescending(o => o).ToList();
                foreach (int rec in gone)
                {
                    TweaksMenu.RemoveRecordForLive(sys, lang, rec);
                    // records after it moved down: keep the new lines' places right
                    foreach (var l in lines) if (l.After > rec) l.After -= RecordSize;
                    foreach (var k in links)
                    {
                        if (k.Parent == rec) throw new InvalidOperationException("A link's parent is a current value line.");
                        k.Children.Remove(rec);
                        if (k.Parent > rec && k.Parent < rangeEndBefore) k.Parent -= RecordSize;
                        for (int c = 0; c < k.Children.Count; c++) if (k.Children[c] > rec && k.Children[c] < rangeEndBefore) k.Children[c] -= RecordSize;
                    }
                    rangeEndBefore -= RecordSize;
                }
                foreach (var fp in ForeignPatches(sys, info.Block)) PutW(sys, F + fp.Item2, fp.Item3);
                int o1 = W(sys, F + info.Block + 8), o2 = W(sys, F + info.Block + 10);
                PutW(sys, F + info.Slot, o1);
                PutW(sys, F + info.Slot + 2, o2);
                Array.Clear(sys, info.BodyBlock, info.BodySize);
                Array.Clear(sys, F + info.Block, info.BlockSize);
                if (info.Dispatch>=0) Array.Clear(sys,F+info.Dispatch,Footer+8-info.Dispatch);
                if (info.Records.Count > 0 && keepRecords == null) log.Add(string.Format("removed {0} current value lines", info.Records.Count));
                info = Detect(sys, lang, ext);
            }
            links = links.Where(k => k.Children.Count > 0).ToList();
            if (lines.Count == 0 && links.Count == 0) return log;
            if (links.Count > 0)
            {
                // the engine redraws each child where it sits: keep children on the parent's page (as every stock link is)
                var items = AwardSetup.Parse(sys, lang).Items;
                foreach (var k in links)
                {
                    var pi = items.FirstOrDefault(i => i.Offset == k.Parent);
                    if (pi == null || pi.CmosIndex == 0xFD || (pi.Flags & 4) != 0) throw new ArgumentException(string.Format("F000:{0:X4} is not a setting that can be a parent.", k.Parent));
                    foreach (int c in k.Children)
                    {
                        var ci = items.FirstOrDefault(i => i.Offset == c);
                        if (ci == null) throw new ArgumentException(string.Format("F000:{0:X4} is not a setup item.", c));
                        if (ci.Page != pi.Page) throw new ArgumentException(string.Format("F000:{0:X4} is on page {1}, its parent on page {2}: a dependent item must be on its parent's page.", c, ci.Page, pi.Page));
                    }
                }
            }
            if (lines.Count > 0 && info.E000Free < 0) throw new InvalidOperationException("No free area in the E000 half of the system BIOS for the handler bodies.");

            var st = TweaksMenu.Detect(sys, lang);
            var own = lines.Where(l => !l.Inline).ToList();
            if (keepRecords == null && st.FreeRecords < own.Count + (st.ExtraRange ? 0 : 1)) throw new InvalidOperationException("No room for " + own.Count + " more records in the relocated range.");
            int orig1 = W(sys, F + info.Slot), orig2 = W(sys, F + info.Slot + 2);
            var keep1 = Pairs(sys, orig1);
            var keep2 = Pairs(sys, orig2);

            // inline values: on a setting of the page, the label must leave room left of "[option]"
            var setup = AwardSetup.Parse(sys, lang);
            var chain = new Dictionary<int, int>();   // setting -> its own (stock) handler, called after ours
            foreach (var l in lines.Where(x => x.Inline))
            {
                var it = setup.Items.FirstOrDefault(i => i.Offset == l.After);
                if (it == null || it.CmosIndex == 0xFD || (it.Flags & 4) != 0) throw new ArgumentException(l.Label + ": an inline value needs a setting to sit on.");
                if (lines.Count(x => x.Inline && x.After == l.After) > 1) throw new ArgumentException(l.Label + ": one inline value per setting.");
                string name = (TweaksMenu.ReadItemText(sys, lang, l.After).Name ?? "").TrimEnd();
                int room = InlineRoom(l);
                if (name.Length > room)
                    throw new ArgumentException(string.Format("'{0}' is {1} characters long; with an inline value of {2} characters the label may have {3} at most. Shorten it (Edit label / help...) or use a separate line.",
                        name, name.Length, l.InlineWidth, room));
                int k2 = keep2.FindIndex(pr => pr.Key == l.After);
                if (k2 >= 0) { chain[l.After] = keep2[k2].Value; keep2.RemoveAt(k2); }
                else
                {
                    // a handler in another range's list could be found before ours: leave such items alone
                    for (int t = info.ListTable; t + 4 <= info.ListTableEnd; t += 4)
                        if (t != info.Slot && W(sys, F + t + 2) != 0 && W(sys, F + t + 2) != 0xFFFF && Pairs(sys, W(sys, F + t + 2)).Any(pr => pr.Key == l.After))
                            throw new ArgumentException(l.Label + ": this item has its own setup handler; use a separate line for it.");
                }
            }

            // links: the parent's own handler (stock, or its inline value's stub) runs after the link stubs
            var linkChain = new Dictionary<int, int>();   // parent -> stock handler
            var foreign = new Dictionary<int, int>();     // parent -> its handler word in another range's list
            foreach (int parent in links.Select(k => k.Parent).Distinct())
            {
                if (lines.Any(l => l.Inline && l.After == parent)) continue;   // chained through the inline stub below
                int k2 = keep2.FindIndex(pr => pr.Key == parent);
                if (k2 >= 0) { linkChain[parent] = keep2[k2].Value; keep2.RemoveAt(k2); continue; }
                // a handler in another range's list: its handler word there is pointed to our stub (restored on removal)
                for (int t = info.ListTable; t + 4 <= info.ListTableEnd && !foreign.ContainsKey(parent); t += 4)
                {
                    int lst = W(sys, F + t + 2);
                    if (t == info.Slot || lst == 0 || lst == 0xFFFF) continue;
                    var prs = Pairs(sys, lst);
                    int at = prs.FindIndex(pr => pr.Key == parent);
                    if (at < 0) continue;
                    foreign[parent] = lst + 4 + 4 * at;
                    linkChain[parent] = prs[at].Value;
                }
            }
            var linkParents = links.Select(k => k.Parent).Distinct().Where(pp => !lines.Any(l => l.Inline && l.After == pp) && !foreign.ContainsKey(pp)).ToList();
            // the engine's RAM table for second lists: stock pairs of all ranges + ours
            int otherPairs = 0;
            for (int t = info.ListTable; t + 4 <= info.ListTableEnd; t += 4)
            {
                if (t == info.Slot) continue;
                int lst = W(sys, F + t + 2);
                if (lst != 0 && lst != 0xFFFF) otherPairs += W(sys, F + lst);
            }
            int pairs = otherPairs + keep2.Count + lines.Count + linkParents.Count;
            if (pairs > MaxHandlerPairs)
                throw new ArgumentException(string.Format("Too many current values: the BIOS's setup engine holds {0} item handlers in all and its own items use {1}, " +
                    "so {2} are left for current values and links; this needs {3} ({4} values, {5} link parents). Remove some values (on any page) or links.",
                    MaxHandlerPairs, otherPairs + keep2.Count, MaxHandlerPairs - otherPairs - keep2.Count, lines.Count + linkParents.Count, lines.Count, linkParents.Count));

            // 2. records with their labels (in _EN_CODE.BIN, padded like the PC Health lines)
            int first = 0;
            if (own.Count > 0 && keepRecords == null) lang = TweaksMenu.AddStrings(lang, own.Select(l => l.Label.PadRight(27) + ": ").ToList(), out first, st.StringGroup);
            var recs = new List<int>();
            for (int k = 0, n = 0; k < lines.Count; k++)
            {
                if (lines[k].Inline) { recs.Add(lines[k].After); continue; }
                if (keepRecords != null) { recs.Add(keepRecords[k]); continue; }
                // each line on its setting's page: lines of several custom pages share one block
                int linePage = page;
                var afterItem = lines[k].After >= 0 ? AwardSetup.Parse(sys, lang).Items.FirstOrDefault(i => i.Offset == lines[k].After) : null;
                if (afterItem != null && afterItem.Page != 0) linePage = afterItem.Page;
                else if (lines[k].Page > 0) linePage = lines[k].Page;
                int rec = TweaksMenu.AddDisplayLine(sys, lang, linePage, lines[k].After);
                PutW(sys, F + rec + 0x02, (st.StringGroup << 8) | (first + n++));
                recs.Add(rec);
                // a display line added before an inline setting moves nothing (lines are appended), but keep it general
            }

            // 3. E000 bodies (far procs)
            var bodies = new List<byte>();
            var bodyAt = new List<int>();
            int e0 = lines.Count > 0 ? info.E000Free : 0;
            // compact form: each line's F000 handler is a 4-byte "call dispatcher" entry; the shared F000 dispatcher far-calls
            // the E000 dispatcher, which finds the line's 16-byte record from the entry's address (body, next handler, flags)
            int disp2At = -1, tableAt = -1, dPatch = -1;
            if (lines.Count > 0)
            {
                bodies.AddRange(Signature);
                disp2At = e0 + bodies.Count;
                dPatch = bodies.Count + 12;
                bodies.AddRange(Dispatcher2);
                while (bodies.Count % 16 != 0) bodies.Add(0);
                tableAt = e0 + bodies.Count;
                bodies.AddRange(new byte[16 * lines.Count]);   // filled once the F000 addresses are known
            }
            int formatter = e0 + bodies.Count;
            if (lines.Any(l=>l.Format!=0)) bodies.AddRange(Formatter(info.PutsFar, info.Cursor));
            var maps = new Dictionary<string,int>();
            foreach (var l in lines)
            {
                if (l.Format==0)
                {
                    bodyAt.Add(e0 + bodies.Count);
                    bodies.AddRange(Body(l, info));
                    continue;
                }
                int map=0;
                if (l.Labels.Length!=0 && !maps.TryGetValue(Convert.ToBase64String(l.Labels),out map))
                {
                    map=e0+bodies.Count;
                    maps.Add(Convert.ToBase64String(l.Labels),map);
                    bodies.AddRange(l.Labels);
                }
                int at=e0+bodies.Count;
                bodyAt.Add(at);
                bodies.Add(0x56); bodies.Add(0xBE); AddW(bodies,at+7);
                bodies.Add(0xE9); AddW(bodies,(formatter-at-7)&65535);
                AddD(bodies,l.PciAddress);
                AddW(bodies,l.Mask);
                bodies.Add((byte)l.Shift);
                bodies.Add(l.Format);
                bodies.Add((byte)(l.Inline ? 1 : 0));
                AddW(bodies,map);
            }
            while (bodies.Count % 16 != 0) bodies.Add(0);
            if (lines.Count > 0 && e0 + bodies.Count > info.E000FreeEnd) throw new InvalidOperationException("Not enough free E000 space for the handler bodies.");

            // 4. F000 block: header, $ml$ lists, stubs
            st = TweaksMenu.Detect(sys, lang);
            int z = st.RangeEnd;
            while (z < 0x10000 && sys[F + z] == 0) z++;
            int size = HeaderSize + 4 + 2 + 4 * keep1.Count + 2 + 4 * (keep2.Count + lines.Count + linkParents.Count) + (lines.Count > 0 ? DispatcherSize + EntrySize * lines.Count : 0)
                + links.Sum(k => LinkStub + 2 * (k.Children.Count + 2)) + (foreign.Count > 0 ? 6 + 6 * foreign.Count : 0);
            // Extra ranges have explicit bounds and were checked for references
            // through CheckEnd. Keep a zero word before the firmware boundary.
            int alignment = st.ExtraRange ? 2 : 16;
            int rawSize=size;
            size = (size + alignment - 1) & -alignment;
            int end = st.ExtraRange ? Math.Min(z,st.CheckEnd) - 2 : z - 16;
            int blk = (end - size) & -alignment;
            int minimum = st.RangeEnd + TweaksMenu.Margin + (st.ExtraRange ? 0 : RecordSize);
            int dispatchSize=DispatcherSize+EntrySize*lines.Count;
            int separate=-1;
            if ((forceSplit || blk<minimum) && st.Relocated && !st.ExtraRange && lines.Count>0 &&
                st.RangeEnd<0xD000 && z<=0xD000)
                separate=TweaksMenu.FindDispatchStart(sys,ext,Footer-dispatchSize,Footer+8,EntrySize);
            if (separate>=0)
            {
                size=(rawSize-dispatchSize+alignment-1)&-alignment;
                blk=(end-size)&-alignment;
                minimum=st.RangeEnd+TweaksMenu.Margin;
            }
            if (forceSplit && separate<0) return log; // discard the trial copy
            if (blk < minimum)
                throw new InvalidOperationException(string.Format("Not enough free F000 space for {0} current values. The records and handlers share this area ({1} bytes available, {2} needed). Use inline values, fewer settings or a Setup extension.", lines.Count, Math.Max(0, blk + size - minimum), size));

            var b = new List<byte>();
            b.AddRange(Signature);
            AddW(b, orig1); AddW(b, orig2);
            AddW(b, size); AddW(b, info.Slot);
            AddW(b, e0); AddW(b, bodies.Count);
            int linkHeader = b.Count;
            AddW(b, 0); AddW(b, links.Count);   // link stubs start (filled below), link count
            b.AddRange(Encoding.ASCII.GetBytes("$ml$"));
            int list1 = blk + b.Count;
            AddW(b, keep1.Count);
            foreach (var pr in keep1) { AddW(b, pr.Key); AddW(b, pr.Value); }
            int list2 = blk + b.Count;
            AddW(b, keep2.Count + lines.Count + linkParents.Count);
            foreach (var pr in keep2) { AddW(b, pr.Key); AddW(b, pr.Value); }
            var slots = new List<int>();
            for (int k = 0; k < lines.Count; k++) { AddW(b, recs[k]); slots.Add(b.Count); AddW(b, 0); }
            var parentSlots = new Dictionary<int, int>();
            foreach (int pp in linkParents) { AddW(b, pp); parentSlots[pp] = b.Count; AddW(b, 0); }
            // link stubs go first so an inline stub can jump to them; their addresses are known from here
            int linkStart = blk + b.Count;
            var firstLinkStub = new Dictionary<int, int>();
            for (int k = 0; k < links.Count; k++)
                if (!firstLinkStub.ContainsKey(links[k].Parent)) firstLinkStub[links[k].Parent] = linkStart + LinkStub * k;
            int listsAt = linkStart + LinkStub * links.Count;
            int lineStart = listsAt + links.Sum(k => 2 * (k.Children.Count + 2));
            // inline stubs of link parents continue with the links (which then continue with the stock handler)
            foreach (var l in lines.Where(x => x.Inline && firstLinkStub.ContainsKey(x.After)))
            {
                int orig;
                if (chain.TryGetValue(l.After, out orig)) linkChain[l.After] = orig;
                chain[l.After] = firstLinkStub[l.After];
            }
            b[linkHeader] = (byte)linkStart; b[linkHeader + 1] = (byte)(linkStart >> 8);
            int listPos = listsAt;
            for (int k = 0; k < links.Count; k++)
            {
                var lk = links[k];
                int h = blk + b.Count;
                int next = -1;
                for (int j = k + 1; j < links.Count && next < 0; j++) if (links[j].Parent == lk.Parent) next = linkStart + LinkStub * j;
                int last;
                if (next < 0 && linkChain.TryGetValue(lk.Parent, out last)) next = last;
                int thunk = lk.Kind == LinkKind.EnableWhenEqual ? info.ThunkEnableWhenEqual : info.ThunkDisableWhenEqual;
                int rel = info.Guard - (h + 3);
                b.AddRange(new byte[] { 0xE8, (byte)rel, (byte)(rel >> 8) });                // call guard
                b.Add(0x60);                                                                  // pusha
                b.Add(0xB9); AddW(b, lk.Value);                                               // mov cx, value
                b.Add(0xBF); AddW(b, listPos + 2);                                            // mov di, children
                rel = thunk - (h + 13);
                b.AddRange(new byte[] { 0xE8, (byte)rel, (byte)(rel >> 8) });                // call grey-out routine (keeps AL: skips on AAh)
                b.Add(0x61);                                                                  // popa
                if (next >= 0) { rel = next - (h + 17); b.AddRange(new byte[] { 0xE9, (byte)rel, (byte)(rel >> 8) }); }
                else b.AddRange(new byte[] { 0xC3, 0x90, 0x90 });
                listPos += 2 * (lk.Children.Count + 2);
            }
            foreach (var lk in links)
            {
                AddW(b, lk.Parent);
                foreach (int c in lk.Children) AddW(b, c);
                AddW(b, 0xFFFF);
            }
            foreach (var pp in parentSlots) { int h = firstLinkStub[pp.Key]; b[pp.Value] = (byte)h; b[pp.Value + 1] = (byte)(h >> 8); }
            if (foreign.Count > 0)
            {
                // "$NFP", count, (parent, word address, original handler)
                b.AddRange(ForeignSignature); AddW(b, foreign.Count);
                foreach (var fp in foreign) { AddW(b, fp.Key); AddW(b, fp.Value); AddW(b, linkChain[fp.Key]); }
                lineStart += 6 + 6 * foreign.Count;
            }
            if (blk + b.Count != lineStart) throw new InvalidOperationException("Internal: link block layout.");
            if (lines.Count > 0)
            {
                // F000 dispatcher: the guard's CS check (abort = back to the engine, as the guard does), far call E000, then
                // "ret" to the address the E000 part left in the entry's return slot (the next handler, or the ret here)
                int disp = separate>=0 ? separate : blk+b.Count;
                var code = separate>=0 ? new List<byte>() : b;
                // Award's guard skips its caller on failure. In that case the
                // entry's fourth byte must return directly to the setup engine.
                int rel = info.Guard - (disp + 3);
                code.AddRange(new byte[] { 0xE8, (byte)rel, (byte)(rel >> 8) });
                code.AddRange(new byte[] { 0x9A, (byte)disp2At, (byte)(disp2At >> 8), 0x00, 0xE0, 0xC3 });         // ok: call far E000:dispatcher; ret
                int retAt = disp + 8;
                int entries = disp + DispatcherSize;
                for (int k = 0; k < lines.Count; k++)
                {
                    int h = entries + EntrySize * k;
                    b[slots[k]] = (byte)h; b[slots[k] + 1] = (byte)(h >> 8);
                    rel = disp - (h + 3);
                    code.AddRange(new byte[] { 0xE8, (byte)rel, (byte)(rel >> 8), 0xC3 }); // call dispatcher; ret
                    int next = retAt, orig;
                    if (lines[k].Inline && chain.TryGetValue(lines[k].After, out orig)) next = orig;
                    // record: AL = AAh path at +0, other path at +8: body far pointer, next handler, flags (1 call body, 2 clc else cmp al,AAh)
                    int r = tableAt - e0 + 16 * k;
                    for (int path = 0; path < 2; path++)
                    {
                        int q = r + 8 * path;
                        bool call = lines[k].Inline ? path == 0 : path == 1;
                        bool clc = lines[k].Inline && path == 0;
                        bodies[q] = (byte)bodyAt[k]; bodies[q + 1] = (byte)(bodyAt[k] >> 8); bodies[q + 2] = 0x00; bodies[q + 3] = 0xE0;
                        int t = lines[k].Inline ? next : retAt;
                        bodies[q + 4] = (byte)t; bodies[q + 5] = (byte)(t >> 8);
                        bodies[q + 6] = (byte)((call ? 1 : 0) | (clc ? 2 : 0));
                    }
                }
                if (separate>=0)
                {
                    if (code.Count!=dispatchSize) throw new InvalidOperationException("Invalid dispatcher size.");
                    // NFD1 readers validate CALL/RET slots through the fixed footer.
                    // Spare slots have no handler pointers or E000 records.
                    while (separate+code.Count<Footer)
                    {
                        rel=disp-(separate+code.Count+3);
                        code.AddRange(new byte[] { 0xE8, (byte)rel, (byte)(rel>>8), 0xC3 });
                    }
                    code.CopyTo(sys,F+separate);
                    DispatchTag.CopyTo(sys,F+Footer);
                    PutW(sys,F+Footer+4,blk);
                    PutW(sys,F+Footer+6,separate);
                    log.Add(string.Format("Moved Current Values dispatcher to F000:{0:X4}-{1:X4}.",separate,separate+dispatchSize-1));
                }
                int dconst = (tableAt - 4 * entries - 12) & 0xFFFF;
                bodies[dPatch] = (byte)dconst; bodies[dPatch + 1] = (byte)(dconst >> 8);
            }
            while (b.Count < size) b.Add(0);
            if (b.Count != size) throw new InvalidOperationException("Internal: F000 block size.");

            for (int k = 0; k < bodies.Count; k++) sys[e0 + k] = bodies[k];
            for (int k = 0; k < b.Count; k++) sys[F + blk + k] = b[k];
            PutW(sys, F + info.Slot, list1);
            PutW(sys, F + info.Slot + 2, list2);
            foreach (var fp in foreign) PutW(sys, F + fp.Value, firstLinkStub[fp.Key]);
            if (lines.Count > 0 && keepRecords == null)
                log.Add(string.Format("added {0} current values ({6} inline; lists and stubs F000:{1:X4}-{2:X4}, handlers E000:{3:X4}-{4:X4}, $ml$ pointers F000:{5:X4} repointed)",
                    lines.Count, blk, blk + size - 1, e0, e0 + bodies.Count - 1, info.Slot, lines.Count(l => l.Inline)));
            if (links.Count > 0)
                log.Add(string.Format("{0} parent/child links ({1} children) in F000:{2:X4}-{3:X4}", links.Count, links.Sum(k => k.Children.Count), blk, blk + size - 1));
            return log;
        }

        /// <summary>Far handler body in E000: read the register, shift, mask, add, print.</summary>
        private static byte[] Body(LiveLine l, Info info)
        {
            byte column = (byte)info.Cursor, buffer = (byte)(info.Cursor + 4);     // 1xxh
            var c = new List<byte>();
            c.AddRange(new byte[] { 0x66, 0x60, 0x1E });                 // pushad; push ds
            if (l.Inline) c.AddRange(new byte[] { 0xFF, 0xB6, column, 0x01 }); // push word [bp+101h] (cursor column, row)
            c.AddRange(new byte[] { 0x66, 0xB8 }); AddD(c, l.PciAddress); // mov eax, addr
            c.AddRange(new byte[] { 0xBA, 0xF8, 0x0C, 0x66, 0xEF });     // mov dx,0CF8h; out dx,eax
            c.AddRange(new byte[] { 0xB2, 0xFC, 0x66, 0xED });           // mov dl,0FCh; in eax,dx
            if (l.Shift > 0) c.AddRange(new byte[] { 0x66, 0xC1, 0xE8, (byte)l.Shift }); // shr eax, n
            c.Add(0x25); AddW(c, l.Mask);                                // and ax, mask
            if (l.Add != 0) { c.Add(0x05); AddW(c, l.Add & 0xFFFF); }    // add ax, n
            if (l.Inline)
            {
                // "(value)" right-aligned in ss:[bp+105h], W characters, printed so that one blank is left before the option's "["
                int w = l.InlineWidth;
                c.AddRange(new byte[] { 0xBB, (byte)(l.Hex ? 16 : 10), 0x00 });           // mov bx, base
                c.AddRange(new byte[] { 0x8D, 0xB6 }); AddW(c, info.Cursor + 4 + w);              // lea si, [bp+105h+W]
                c.AddRange(new byte[] { 0x36, 0xC6, 0x04, 0x00, 0x4E, 0x36, 0xC6, 0x04, 0x29 }); // mov ss:[si],0; dec si; mov ss:[si],')'
                foreach (char ch in (l.Suffix ?? "").Reverse()) c.AddRange(new byte[] { 0x4E, 0x36, 0xC6, 0x04, (byte)ch }); // dec si; mov ss:[si],ch
                c.AddRange(new byte[] { 0x4E, 0x33, 0xD2, 0xF7, 0xF3, 0x80, 0xC2, 0x30, 0x80, 0xFA, 0x39, 0x76, 0x03, 0x80, 0xC2, 0x07,
                                        0x36, 0x88, 0x14, 0x85, 0xC0, 0x75, 0xE9 });     // L: dec si; xor dx,dx; div bx; digit; mov ss:[si],dl; test ax,ax; jnz L
                c.AddRange(new byte[] { 0x4E, 0x36, 0xC6, 0x04, 0x28 });                // dec si; mov ss:[si],'('
                c.AddRange(new byte[] { 0x8D, 0xBE, buffer, 0x01 });                      // lea di, [bp+105h]
                c.AddRange(new byte[] { 0x3B, 0xF7, 0x76, 0x07, 0x4E, 0x36, 0xC6, 0x04, 0x20, 0xEB, 0xF5 }); // pad left with spaces
                c.AddRange(new byte[] { 0x80, 0xAE, column, 0x01, (byte)(w + 2) });       // sub byte [bp+101h], W+2 (a blank before "[")
                c.AddRange(new byte[] { 0x16, 0x1F });                                  // push ss; pop ds (si = bp+105h)
                int t = info.PutsFar;
                c.AddRange(new byte[] { 0x9A, (byte)t, (byte)(t >> 8), 0x00, 0xF0 }); // call far F000:puts
                c.AddRange(new byte[] { 0x8F, 0x86, column, 0x01 });                      // pop word [bp+101h]
            }
            else if (!l.Hex)
            {
                int[] entry = { 0, 0, 0, 0x0E, 0x18, 0x22 };
                int t = info.PrintFar + entry[l.Digits];
                c.AddRange(new byte[] { 0x9A, (byte)t, (byte)(t >> 8), 0x00, 0xF0 }); // call far F000:print
            }
            else
            {
                // hex digits into the BIOS's number buffer ss:[bp+105h], then print it
                c.AddRange(new byte[] { 0x8B, 0xD8 });                   // mov bx, ax
                int pre = 16 - 4 * l.Digits;
                if (pre > 0) c.AddRange(new byte[] { 0xC1, 0xE3, (byte)pre }); // shl bx, pre
                c.AddRange(new byte[] { 0xB9, (byte)l.Digits, 0x00 });   // mov cx, n
                c.AddRange(new byte[] { 0x8D, 0xB6, buffer, 0x01 });       // lea si, [bp+105h]
                int loop = c.Count;
                c.AddRange(new byte[] { 0xC1, 0xC3, 0x04, 0x8A, 0xC3, 0x24, 0x0F, 0x3C, 0x0A, 0x1C, 0x69, 0x2F }); // rol bx,4; mov al,bl; and al,0Fh; cmp al,0Ah; sbb al,69h; das
                c.AddRange(new byte[] { 0x36, 0x88, 0x04, 0x46 });       // mov ss:[si], al; inc si
                c.Add(0xE2); c.Add((byte)(loop - (c.Count + 1)));        // loop
                c.AddRange(new byte[] { 0x36, 0xC6, 0x04, 0x00 });       // mov byte ss:[si], 0
                c.AddRange(new byte[] { 0x8D, 0xB6, buffer, 0x01, 0x16, 0x1F }); // lea si,[bp+105h]; push ss; pop ds
                int t = info.PutsFar;
                c.AddRange(new byte[] { 0x9A, (byte)t, (byte)(t >> 8), 0x00, 0xF0 }); // call far F000:puts
            }
            c.AddRange(new byte[] { 0x1F, 0x66, 0x61, 0xCB });           // pop ds; popad; retf
            return c.ToArray();
        }

        /// <summary>Reads a line back from its stub and body.</summary>
        // Tests/AwardLive.asm, assembled with Keystone in 16-bit mode.
        internal static byte[] Formatter(int puts, int cursor)
        {
            byte column = (byte)cursor;
            return new byte[] {
                0x9c,0x66,0x60,0x1e,0x06,0x0e,0x1f,0x16,0x07,0xfc,0x9c,0xfa,0xba,0xf8,0x0c,0x66,
                0xed,0x66,0x50,0x66,0x8b,0x04,0x66,0xef,0xb2,0xfc,0x66,0xed,0x66,0x89,0xc1,0x66,
                0x58,0xb2,0xf8,0x66,0xef,0x9d,0x66,0x89,0xc8,0x8a,0x4c,0x06,0x66,0xd3,0xe8,0x23,
                0x44,0x04,0x8b,0x5c,0x07,0x83,0xec,0x18,0x89,0xe7,0x83,0xc7,0x17,0x26,0xc6,0x05,
                0x00,0x84,0xff,0x74,0x05,0x4f,0x26,0xc6,0x05,0x29,0xf6,0xc3,0x80,0x74,0x24,0x8b,
                0x74,0x09,0x31,0xc9,0x8a,0x0c,0x46,0x8a,0x54,0x02,0x3b,0x04,0x8d,0x74,0x03,0x74,
                0x08,0x30,0xf6,0x01,0xd6,0xe2,0xf0,0xeb,0x0a,0x88,0xd1,0x29,0xcf,0x57,0xf3,0xa4,
                0x5f,0xeb,0x2c,0x80,0xfb,0x01,0x75,0x06,0x40,0x4f,0x26,0xc6,0x05,0x54,0xb9,0x0a,
                0x00,0xf6,0xc3,0x20,0x74,0x02,0xb1,0x10,0x31,0xd2,0xf7,0xf1,0x80,0xc2,0x30,0x80,
                0xfa,0x39,0x76,0x03,0x80,0xc2,0x07,0x4f,0x26,0x88,0x15,0x85,0xc0,0x75,0xe9,0x89,
                0xfe,0x16,0x1f,0x84,0xff,0x74,0x13,0x4e,0xc6,0x04,0x28,0x89,0xe0,0x83,0xc0,0x19,
                0x29,0xf0,0xff,0xb6,column,0x01,0x28,0x86,column,0x01,0x53,0x9a,(byte)puts,(byte)(puts>>8),0x00,0xf0,
                0x5b,0x84,0xff,0x74,0x04,0x8f,0x86,column,0x01,0x83,0xc4,0x18,0x07,0x1f,0x66,0x61,
                0x9d,0x5e,0xcb,
            };
        }

        private static bool ReadDescriptor(byte[] sys,int body,LiveLine l)
        {
            if (body<0 || body+18>65536 || !Match(sys,body,0x56,0xBE) ||
                W(sys,body+2)!=body+7 || sys[body+4]!=0xE9) return false;
            int p=body+7;
            l.PciAddress=BitConverter.ToUInt32(sys,p);
            l.Mask=W(sys,p+4);
            l.Shift=sys[p+6];
            l.Format=sys[p+7];
            if (l.Format==1) { l.Add=1; l.Suffix="T"; }
            else
            {
                int bits=Convert.ToString(l.Mask,2).Length;
                l.Hex=bits>=8 && bits%4==0;
                l.Digits=l.Hex ? bits/4 : Math.Max(2,l.Mask.ToString().Length);
            }
            if ((l.Format&128)!=0)
            {
                int start=W(sys,p+9),end=start+1;
                for (int i=0;i<sys[start];i++)
                {
                    if (end+3>body || sys[end+2]>18) throw new InvalidOperationException("Invalid current value table.");
                    end+=3+sys[end+2];
                }
                if (end>body) throw new InvalidOperationException("Truncated current value table.");
                l.Labels=sys.Skip(start).Take(end-start).ToArray();
            }
            return true;
        }

        private static LiveLine Decode(byte[] sys, byte[] lang, int rec, int stub)
        {
            var l = new LiveLine();
            var text = TweaksMenu.ReadItemText(sys, lang, rec);
            bool inl; int body;
            ReadLineStub(sys, stub, out inl, out body);
            l.Inline = inl;
            l.Label = l.Inline ? ShortLabel(text.Name ?? "") : (text.Name ?? "").TrimEnd(' ', ':');
            if (ReadDescriptor(sys,body,l)) return l;
            int p = body + 3 + (l.Inline ? 4 : 0);
            l.PciAddress = (uint)(W(sys, p + 2) | (W(sys, p + 4) << 16));
            p += 6 + 5 + 4;
            if (sys[p] == 0x66 && sys[p + 1] == 0xC1) { l.Shift = sys[p + 3]; p += 4; }
            l.Mask = W(sys, p + 1); p += 3;
            if (sys[p] == 0x05) { l.Add = (short)W(sys, p + 1); p += 3; }
            if (l.Inline)
            {
                l.Hex = sys[p + 1] == 16;
                int q = p + 3 + 4 + 9;
                string suffix = "";
                while (sys[q] == 0x4E && sys[q + 1] == 0x36) { suffix = (char)sys[q + 4] + suffix; q += 5; }
                l.Suffix = suffix;
                int buffer = W(sys, p + 3 + 4 + 9 + 5 * suffix.Length + 23 + 5 + 2);       // lea di,[bp+105h], 106h on Gigabyte
                l.Digits = W(sys, p + 5) - buffer - 2 - suffix.Length;
            }
            else if (sys[p] == 0x9A)
            {
                int target = W(sys, p + 1);
                int p2 = FindPattern(sys, F, F + 0x10000, new int[] { 0xE8, 0x01, 0x00, 0xCB, 0x57, 0x32, 0xE4, 0xBF }) - F;
                int d = target - p2;
                l.Digits = d == 0x0E ? 3 : d == 0x18 ? 4 : d == 0x22 ? 5 : 2;
            }
            else
            {
                l.Hex = true;
                int q = p + 2;
                if (sys[q] == 0xC1) q += 3;
                l.Digits = sys[q + 1];
            }
            return l;
        }

        /// <summary>Keeps the block's item pointers right when a record of the relocated range is taken out (records after it move down).</summary>
        public static void OnRecordRemoved(byte[] sys, int removed, int rangeEnd)
        {
            int blk = FindBlock(sys);
            if (blk < 0) return;
            // link lists: parent word, children, FFFFh (a removed child is dropped, the list closes up)
            int ls = W(sys, F + blk + 20), ln = W(sys, F + blk + 22);
            for (int k = 0; k < ln && ls != 0; k++)
            {
                int stub = ls + LinkStub * k;
                if (!IsLinkStub(sys, stub)) break;
                int list = W(sys, F + stub + 8) - 2;
                var words = new List<int>();
                for (int q = list; W(sys, F + q) != 0xFFFF && words.Count < 200; q += 2) words.Add(W(sys, F + q));
                int n = words.Count;
                for (int q = 0; q < words.Count; q++)
                {
                    if (words[q] == removed) { if (q == 0) words[q] = 0xFFFE; else { words.RemoveAt(q); q--; } continue; }
                    if (words[q] > removed && words[q] < rangeEnd) words[q] -= RecordSize;
                }
                for (int q = 0; q <= n; q++) PutW(sys, F + list + 2 * q, q < words.Count ? words[q] : 0xFFFF);
            }
            int list1 = blk + HeaderSize + 4;
            int list2 = list1 + 2 + 4 * W(sys, F + list1);
            foreach (int lst in new[] { list1, list2 })
            {
                var pairs = Pairs(sys, lst);
                // a pair of a removed record stays (count unchanged, so list2 keeps its place) but points to no record
                for (int k = 0; k < pairs.Count; k++)
                {
                    int item = pairs[k].Key;
                    if (item == removed) item = 0xFFFF;
                    else if (item > removed && item < rangeEnd) item -= RecordSize;
                    PutW(sys, F + lst + 2 + 4 * k, item);
                }
            }
        }

        /// <summary>F000 offsets inside our block (its list entries are not stock references).</summary>
        public static HashSet<int> OwnPointerSlots(byte[] sys)
        {
            var set = new HashSet<int>();
            int blk = FindBlock(sys);
            if (blk < 0) return set;
            int size = W(sys, F + blk + 12);
            for (int o = blk; o < blk + size; o++) set.Add(o);
            return set;
        }

        /// <summary>Settings that show an inline value (record offset -> characters on screen), read from our block.</summary>
        public static Dictionary<int, int> InlineTargets(byte[] sys)
            => InlineTargets(sys,null);

        internal static Dictionary<int,int> InlineTargets(byte[] sys,Dictionary<int,string> readings)
        {
            var d = new Dictionary<int, int>();
            int blk = FindBlock(sys);
            if (blk < 0) return d;
            int size = W(sys, F + blk + 12);
            int split=DispatchStart(sys,blk);
            int list1 = blk + HeaderSize + 4;
            int list2 = list1 + 2 + 4 * W(sys, F + list1);
            foreach (var pr in Pairs(sys, list2))
            {
                bool inl; int body;
                if (pr.Key == 0xFFFF || ((pr.Value < blk || pr.Value >= blk + size) && !InDispatch(split,pr.Value)) || !ReadLineStub(sys, pr.Value, out inl, out body)) continue;
                var line=new LiveLine();
                if (ReadDescriptor(sys,body,line))
                {
                    if (inl) d[pr.Key]=line.InlineWidth;
                    if (readings!=null) readings[pr.Key]=line.Placeholder;
                    continue;
                }
                if (!inl) continue;
                int p = body + 7 + 6 + 5 + 4;
                if (sys[p] == 0x66 && sys[p + 1] == 0xC1) p += 4;
                p += 3;
                if (sys[p] == 0x05) p += 3;
                if (sys[p] != 0xBB) continue;
                d[pr.Key] = W(sys, p + 5) - 0x105;
            }
            return d;
        }

        // Only accept a compact block at the verified tail, with both list
        // pointers still owned by the slot recorded in its header.
        internal static int ExtraBlock(byte[] sys,int first,int end)
        {
            for (int p=(first+1)&~1;p+HeaderSize+8<=end-2;p+=2)
            {
                int h=F+p;
                if (!Match(sys,h,Signature) || W(sys,h+12)!=end-2-p ||
                    !Match(sys,h+HeaderSize,0x24,0x6D,0x6C,0x24)) continue;
                int slot=W(sys,h+14), list=p+HeaderSize+4;
                int second=list+2+4*W(sys,F+list);
                if (slot<=0 || slot>0xFFFC || W(sys,F+slot)!=list || W(sys,F+slot+2)!=second ||
                    second+2>end-2 || second+2+4*W(sys,F+second)>end-2) continue;
                return p;
            }
            return -1;
        }

        private static int FindBlock(byte[] sys)
        {
            int first, end;
            TweaksMenu.ExtraBounds(sys, out first, out end);
            int extra=ExtraBlock(sys, first, end);
            if (extra>=0) return extra;
            for (int i = F; i + HeaderSize + 8 <= F + 0x10000; i += 16)
                if (Match(sys, i, Signature) && Match(sys, i + HeaderSize, 0x24, 0x6D, 0x6C, 0x24)) return i - F;
            return -1;
        }

        private static List<KeyValuePair<int, int>> Pairs(byte[] sys, int list)
        {
            var l = new List<KeyValuePair<int, int>>();
            int n = W(sys, F + list);
            if (n > 128) return l;
            for (int k = 0; k < n; k++) l.Add(new KeyValuePair<int, int>(W(sys, F + list + 2 + 4 * k), W(sys, F + list + 4 + 4 * k)));
            return l;
        }
        private static void Check(LiveLine l)
        {
            if (string.IsNullOrWhiteSpace(l.Label) || l.Label.Length > 27 || l.Label.Any(c => c < 0x20 || c > 0x7E)) throw new ArgumentException("Labels: 1-27 plain ASCII characters.");
            if ((l.PciAddress & 0x80000000) == 0 || (l.PciAddress & 3) != 0) throw new ArgumentException(l.Label + ": the register address must be in CF8h form, dword aligned.");
            if (l.Shift < 0 || l.Shift > 31 || l.Mask <= 0 || l.Mask > 0xFFFF) throw new ArgumentException(l.Label + ": shift 0-31, mask 1-FFFFh.");
            if (l.Hex ? l.Digits < 1 || l.Digits > 4 : l.Digits < 2 || l.Digits > 5) throw new ArgumentException(l.Label + ": decimal 2-5 digits, hex 1-4.");
            if ((l.Suffix ?? "").Length > 3 || (l.Suffix ?? "").Any(c => c <= 0x20 || c > 0x7E)) throw new ArgumentException(l.Label + ": suffix up to 3 plain characters.");
            if (l.Add < -0x8000 || l.Add > 0x7FFF) throw new ArgumentException(l.Label + ": add out of range.");
            long max = l.Mask + Math.Max(0, l.Add);
            if (!l.Hex && max >= (long)Math.Pow(10, l.Digits)) throw new ArgumentException(l.Label + ": values up to " + max + " need more than " + l.Digits + " digits.");
            if (l.Hex && max >= 1L << (4 * l.Digits)) throw new ArgumentException(l.Label + ": values up to " + max.ToString("X") + "h need more than " + l.Digits + " hex digits.");
        }

        private static readonly byte[] ForeignSignature = Encoding.ASCII.GetBytes("$NFP");

        /// <summary>Handler words of other ranges' lists pointed to our link stubs: (parent, word address, original handler).</summary>
        private static List<Tuple<int, int, int>> ForeignPatches(byte[] sys, int blk)
        {
            var r = new List<Tuple<int, int, int>>();
            int size = W(sys, F + blk + 12), ls = W(sys, F + blk + 20), ln = W(sys, F + blk + 22);
            if (ls == 0 || ln == 0) return r;
            for (int i = ls + LinkStub * ln; i + 6 <= blk + size; i++)
                if (Match(sys, F + i, ForeignSignature))
                {
                    int n = W(sys, F + i + 4);
                    for (int k = 0; k < n && n < 64; k++) r.Add(Tuple.Create(W(sys, F + i + 6 + 6 * k), W(sys, F + i + 8 + 6 * k), W(sys, F + i + 10 + 6 * k)));
                    break;
                }
            return r;
        }

        private const int InlineStub = 16;
        private const int DispatcherSize = 9;
        private const int EntrySize = 4;

        /// <summary>
        /// E000 part of the compact form (far, called from the F000 dispatcher with the entry's return address under the far
        /// return): picks the line's record (4 * entry return + D, D patched at +12), puts the next handler into the entry's
        /// return slot, calls the body with the setup's BP, sets the flags as the old stubs did. AL and all registers kept.
        /// </summary>
        private static readonly byte[] Dispatcher2 =
        {
            0x55,                         // push bp
            0x8B, 0xEC,                   // mov bp,sp
            0x53,                         // push bx
            0x8B, 0x5E, 0x06,             // mov bx,[bp+6]      entry + 3
            0xC1, 0xE3, 0x02,             // shl bx,2
            0x81, 0xC3, 0x00, 0x00,       // add bx,D           record
            0x3C, 0xAA,                   // cmp al,0AAh
            0x74, 0x03,                   // je aa
            0x83, 0xC3, 0x08,             // add bx,8           the other path
            0x2E, 0xFF, 0x77, 0x04,       // aa: push word cs:[bx+4]
            0x8F, 0x46, 0x06,             // pop word [bp+6]    next handler
            0x8B, 0x6E, 0x00,             // mov bp,[bp+0]      the setup's bp for the body
            0x2E, 0xF6, 0x47, 0x06, 0x01, // test byte cs:[bx+6],1
            0x74, 0x03,                   // jz nocall
            0x2E, 0xFF, 0x1F,             // call far cs:[bx]   body
            0x2E, 0xF6, 0x47, 0x06, 0x02, // nocall: test byte cs:[bx+6],2
            0x74, 0x03,                   // jz cmp
            0xF8,                         // clc
            0xEB, 0x02,                   // jmp done
            0x3C, 0xAA,                   // cmp: cmp al,0AAh
            0x5B,                         // done: pop bx
            0x5D,                         // pop bp
            0xCB,                         // retf
        };

        /// <summary>
        /// A current value line's handler in either form: the compact 4-byte entry or the older 13/16-byte stub.
        /// </summary>
        private static bool ReadLineStub(byte[] sys, int stub, out bool inline, out int body)
        {
            inline = false; body = -1;
            if (stub <= 0 || stub + 4 > 0x10000 || sys[F + stub] != 0xE8) return false;
            bool legacy = sys[F + stub + 3] == 0x90;
            if (legacy || sys[F + stub + 3] == 0xC3)
            {
                int disp = (stub + 3 + (short)W(sys, F + stub + 1)) & 0xFFFF;
                int call = disp + (legacy ? 9 : 3);
                if (call + 6 > 0x10000 || sys[F + disp] != 0xE8 || sys[F + call] != 0x9A || sys[F + call + 5] != 0xC3) return false;
                int d2 = W(sys, F + call + 1);
                if (!Match(sys, d2, 0x55, 0x8B, 0xEC, 0x53, 0x8B, 0x5E, 0x06, 0xC1, 0xE3, 0x02, 0x81, 0xC3)) return false;
                int rec = (4 * (stub + 3) + W(sys, d2 + 12)) & 0xFFFF;
                inline = (sys[rec + 6] & 1) != 0;
                body = W(sys, rec + (inline ? 0 : 8));
                return true;
            }
            if (stub + InlineStub > 0x10000 || sys[F + stub + 3] != 0x3C || sys[F + stub + 4] != 0xAA) return false;
            inline = sys[F + stub + 5] == 0x75;
            body = W(sys, F + stub + 8);
            return true;
        }
        private const int LinkStub = 17;

        private static bool IsLinkStub(byte[] sys, int stub)
        {
            return stub > 0 && stub + LinkStub <= 0x10000 && sys[F + stub] == 0xE8 && sys[F + stub + 3] == 0x60 && sys[F + stub + 4] == 0xB9 &&
                   sys[F + stub + 7] == 0xBF && sys[F + stub + 10] == 0xE8 && sys[F + stub + 13] == 0x61;
        }

        private static List<ItemLink> ReadLinks(byte[] sys, int blk, Dictionary<LinkKind, int> thunks)
        {
            var list = new List<ItemLink>();
            int ls = W(sys, F + blk + 20), ln = W(sys, F + blk + 22);
            for (int k = 0; k < ln && ls != 0; k++)
            {
                int stub = ls + LinkStub * k;
                if (!IsLinkStub(sys, stub)) break;
                int target = (stub + 13 + (short)W(sys, F + stub + 11)) & 0xFFFF;
                var lk = new ItemLink { Value = W(sys, F + stub + 5), Kind = target == thunks[LinkKind.EnableWhenEqual] ? LinkKind.EnableWhenEqual : LinkKind.DisableWhenEqual };
                int q = W(sys, F + stub + 8) - 2;
                lk.Parent = W(sys, F + q);
                for (q += 2; W(sys, F + q) != 0xFFFF && lk.Children.Count < 200; q += 2) lk.Children.Add(W(sys, F + q));
                if (lk.Parent != 0xFFFE) list.Add(lk);
            }
            return list;
        }

        private static Dictionary<LinkKind, int> thunkCache;
        private static byte[] thunkSys, thunkExt;

        /// <summary>
        /// The F000 thunks of the engine's grey-out routines: awardext "push dx / xor dl,dl / cmp al,AAh / je / pusha /
        /// push dword [bp+100h] / push dx / push cx / call" (equal: the first one greys, the second enables; the
        /// below/above variants sit just before, entered with DL = FFh / FEh). -1 where not found.
        /// </summary>
        public static Dictionary<LinkKind, int> FindLinkThunks(byte[] sys, byte[] ext)
        {
            if (thunkCache != null && ReferenceEquals(sys, thunkSys) && ReferenceEquals(ext, thunkExt)) return thunkCache;
            var d = new Dictionary<LinkKind, int> { { LinkKind.EnableWhenEqual, -1 }, { LinkKind.DisableWhenEqual, -1 }, { LinkKind.DisableWhenBelow, -1 }, { LinkKind.DisableWhenAbove, -1 } };
            if (sys != null && ext != null && sys.Length >= 0x20000)
            {
                var pat = new int[] { 0x52, 0x32, 0xD2, 0x3C, 0xAA, 0x74, -1, 0x60, 0x66, 0xFF, 0xB6, -1, -1, 0x52, 0x51, 0xE8 };     // the displacement is 0101h on Gigabyte
                for (int a = FindPattern(ext, 0, ext.Length, pat); a >= 0; a = FindPattern(ext, a + 1, ext.Length, pat))
                {
                    // which way: the routine loaded into SI first is the grey-out one when it sets flag 8 through a call
                    int si = FindPattern(ext, a + 16, Math.Min(ext.Length, a + 40), new int[] { 0xBE });
                    if (si < 0) continue;
                    int r = W(ext, si + 1);
                    if (r + 16 > ext.Length) continue;
                    bool greysOnEqual = Match(ext, r, 0x56, 0x1E, 0x2E, 0xFF, 0x36);
                    bool enablesOnEqual = Match(ext, r, 0x51, 0xB9, 0x08, 0x00, 0xE8);
                    if (!greysOnEqual && !enablesOnEqual) continue;
                    int t = FindThunk(sys, a);
                    if (t < 0) continue;
                    if (greysOnEqual)
                    {
                        d[LinkKind.DisableWhenEqual] = t;
                        // entries with DL = FFh (below) and FEh (above) just before: push dx / mov dl,FFh / jmp
                        if (a >= 10 && Match(ext, a - 10, 0x52, 0xB2, 0xFF) && Match(ext, a - 5, 0x52, 0xB2, 0xFE))
                        {
                            d[LinkKind.DisableWhenBelow] = FindThunk(sys, a - 10);
                            d[LinkKind.DisableWhenAbove] = FindThunk(sys, a - 5);
                        }
                    }
                    else d[LinkKind.EnableWhenEqual] = t;
                }
            }
            thunkCache = d; thunkSys = sys; thunkExt = ext;
            return d;
        }

        private static int FindThunk(byte[] sys, int extRoutine)
        {
            int t = FindPattern(sys, F, F + 0x10000, new int[] { 0x68, extRoutine & 0xFF, extRoutine >> 8, 0xE8, -1, -1, 0xC3 });
            return t < 0 ? -1 : t - F;
        }

        /// <summary>
        /// Every parent/child link of the BIOS: stock ones (a setup handler that loads CX and DI with a child list and
        /// calls a grey-out thunk) and the tool's own.
        /// </summary>
        public static List<ItemLink> AllLinks(byte[] sys, byte[] ext)
        {
            var list = new List<ItemLink>();
            if (sys == null || ext == null || sys.Length < 0x20000) return list;
            var thunks = FindLinkThunks(sys, ext);
            var kindOf = thunks.Where(kv => kv.Value >= 0).ToDictionary(kv => kv.Value, kv => kv.Key);
            if (kindOf.Count == 0) return list;
            int blk = FindBlock(sys);
            if (blk >= 0) list.AddRange(ReadLinks(sys, blk, thunks));
            var patched = blk >= 0 ? ForeignPatches(sys, blk).ToDictionary(t => t.Item1, t => t.Item3) : new Dictionary<int, int>();
            int split=blk<0 ? -1 : DispatchStart(sys,blk);
            var handlerPairs = AllHandlerPairs(sys, ext);
            var starts = handlerPairs.Select(h => h.Value).Concat(patched.Values).Distinct().OrderBy(v => v).ToList();
            foreach (var pr0 in handlerPairs)
            {
                var pr = pr0;
                if (blk >= 0 && ((pr.Value >= blk && pr.Value < blk + W(sys, F + blk + 12)) || InDispatch(split,pr.Value)))
                {
                    int orig;
                    if (!patched.TryGetValue(pr.Key, out orig)) continue;
                    pr = new KeyValuePair<int, int>(pr.Key, orig);
                }
                // only the handler's own code: up to the next handler (short handlers sit back to back)
                int end = pr.Value + 64;
                foreach (int h in starts) if (h > pr.Value) { end = Math.Min(end, h); break; }
                for (int i = pr.Value; i < end && i + 10 < 0x10000; i++)
                {
                    int cx, di, call;
                    if (sys[F + i] == 0xB9 && sys[F + i + 3] == 0xBF && sys[F + i + 6] == 0xE8) { cx = W(sys, F + i + 1); di = W(sys, F + i + 4); call = i + 6; }
                    else if (sys[F + i] == 0x33 && sys[F + i + 1] == 0xC9 && sys[F + i + 2] == 0xBF && sys[F + i + 5] == 0xE8) { cx = 0; di = W(sys, F + i + 3); call = i + 5; }
                    else continue;
                    int target = (call + 3 + (short)W(sys, F + call + 1)) & 0xFFFF;
                    LinkKind kind;
                    if (!kindOf.TryGetValue(target, out kind)) continue;
                    var lk = new ItemLink { Parent = pr.Key, Value = cx, Kind = kind, Stock = true,
                        StockList = di, StockOperand = call - 2, StockThunk = target };
                    for (int q = di; q + 2 <= 0x10000 && W(sys, F + q) != 0xFFFF && lk.Children.Count < 64; q += 2) lk.Children.Add(W(sys, F + q));
                    if (lk.Children.Count != 0) list.Add(lk);
                    i = call + 2;
                }
            }
            return list;
        }

        // Remove only the selected addresses from private FFFF-terminated data.
        // Never skip the parent handler: it can also compute presets or initialize hardware.
        public static List<string> DisconnectStock(byte[] sys, byte[] lang, byte[] ext, IEnumerable<int> children)
        {
            var selected = new HashSet<int>(children);
            var links = AllLinks(sys, ext);
            var affected = links.Where(k => k.Stock && k.Children.Any(selected.Contains)).ToList();
            if (selected.Count == 0 || selected.Any(c => links.Count(k => k.Children.Contains(c)) != 1 ||
                !affected.Any(k => k.Children.Contains(c))))
                throw new InvalidOperationException("Each selection must have exactly one recognized stock dependency.");

            var setup = AwardSetup.Parse(sys, lang);
            var records = new HashSet<int>(setup.Items.Select(it => it.Offset));
            var log = new List<string>();
            var candidate = (byte[])sys.Clone();
            foreach (var k in affected)
            {
                int start = k.StockList, end = start + 2 * k.Children.Count;
                string problem = $"Cannot isolate the stock grey-out list at F000:{start:X4}. ";
                if (start == 0 || end > 0xFFFE || W(sys, F + end) != 0xFFFF ||
                    !records.Contains(k.Parent) || k.Children.Any(c => !records.Contains(c) || c == k.Parent) ||
                    k.Children.Distinct().Count() != k.Children.Count ||
                    setup.Ranges.Any(r => start < r.Value && end + 2 > r.Key) ||
                    links.Any(other => other != k && other.Stock && other.StockList <= end &&
                        other.StockList + 2 * other.Children.Count >= start))
                    throw new InvalidOperationException(problem + "The list is shared or its layout is ambiguous.");

                // Require the engine to check FFFF before the first child callback,
                // including when disconnecting the last child leaves an empty list.
                int routine = W(sys, F + k.StockThunk + 1);
                int loop = FindPattern(ext, routine, Math.Min(ext.Length, routine + 100),
                    new int[] { 0x8B, 0x1D, 0x1F, 0x83, 0xFB, 0xFF, 0x74, 0x08,
                                0x57, 0xFF, 0xD6, 0x5F, 0x47, 0x47, 0xEB, 0xE9 });
                if (loop < 0) throw new InvalidOperationException(problem + "Unrecognized Setup list reader.");

                // A second pointer into the part being compacted could be another
                // consumer of the same list. Err on the side of keeping it intact.
                int first = start + 2 * k.Children.FindIndex(selected.Contains);
                for (int p = F; p + 1 < F + 0x10000; p++)
                {
                    if (p == F + k.StockOperand) continue;
                    int ptr = W(sys, p);
                    if (ptr == start || (ptr >= first && ptr < end && (ptr - start) % 2 == 0))
                        throw new InvalidOperationException(problem + $"Another possible pointer occurs at F000:{p-F:X4}.");
                }
                int dst = start;
                foreach (int child in k.Children.Where(c => !selected.Contains(c)))
                {
                    PutW(candidate, F + dst, child);
                    dst += 2;
                }
                for (; dst < end; dst += 2) PutW(candidate, F + dst, 0xFFFF);
                log.Add($"Disconnected {k.Children.Count(selected.Contains)} item(s) from stock grey-out at F000:{start:X4}. Parent code unchanged.");
            }
            var after = AllLinks(candidate, ext);
            foreach (var k in links)
            {
                var expected = k.Children.Where(c => !selected.Contains(c)).ToList();
                if (expected.Count != 0 && !after.Any(a => a.Stock == k.Stock && a.Parent == k.Parent &&
                    a.Kind == k.Kind && a.Value == k.Value && a.Children.SequenceEqual(expected)))
                    throw new InvalidOperationException("A remaining dependency changed. Nothing was disconnected.");
            }
            if (after.Any(k => k.Children.Any(selected.Contains)))
                throw new InvalidOperationException("The selected items still have a dependency.");
            Buffer.BlockCopy(candidate, 0, sys, 0, sys.Length);
            return log;
        }

        // (record, handler) pairs of every range's second $ml$ list
        // Count RAM slots, including reserved pairs omitted by AllHandlerPairs.
        internal static int RemainingHandlers(byte[] sys,Info info,out HashSet<int> local)
        {
            local=new HashSet<int>();
            int remaining=MaxHandlerPairs;
            for (int t=info.ListTable;t+4<=info.ListTableEnd;t+=4)
            {
                int list=W(sys,F+t+2);
                if (list==0 || list==0xFFFF) continue;
                remaining-=W(sys,F+list);
                if (t==info.Slot) local.UnionWith(Pairs(sys,list).Select(p=>p.Key));
            }
            return remaining;
        }

        private static List<KeyValuePair<int, int>> AllHandlerPairs(byte[] sys, byte[] ext)
        {
            var r = new List<KeyValuePair<int, int>>();
            int at = FindPattern(ext, 0, ext.Length, new int[] { 0xBE, -1, -1, 0xBB, -1, -1, 0xB9, 0x02, 0x00, 0x51, 0x26, 0x8B, 0x3C });
            if (at < 0) return r;
            int table = W(ext, at + 1);
            int endAt = FindPattern(ext, at, Math.Min(ext.Length, at + 48), new int[] { 0x81, 0xFE, -1, -1 });
            int tableEnd = endAt >= 0 ? W(ext, endAt + 2) : -1;
            for (int t = table; t + 4 <= tableEnd && t + 4 <= 0x10000; t += 4)
            {
                int l2 = W(sys, F + t + 2);
                if (l2 == 0 || l2 == 0xFFFF || l2 + 2 > 0x10000) continue;
                r.AddRange(Pairs(sys, l2).Where(pr => pr.Key != 0xFFFF && pr.Value != 0 && pr.Value < 0xFFF0));
            }
            return r;
        }

        private static void CheckLink(ItemLink k, Info info)
        {
            if (k.Kind != LinkKind.EnableWhenEqual && k.Kind != LinkKind.DisableWhenEqual) throw new ArgumentException("Only 'editable when' and 'greyed when' links can be added.");
            int thunk = k.Kind == LinkKind.EnableWhenEqual ? info.ThunkEnableWhenEqual : info.ThunkDisableWhenEqual;
            if (thunk < 0) throw new InvalidOperationException("This BIOS's setup engine has no known grey-out routine (awardext).");
            if (k.Children.Contains(k.Parent)) throw new ArgumentException("An item can't depend on itself.");
            if (k.Value < 0 || k.Value > 0xFFFF) throw new ArgumentException("Bad parent value.");
        }

        /// <summary>Longest label that leaves room for an inline value (value column = label column + 29, "[" one left of it; a blank on both sides of the value).</summary>
        public static int InlineRoom(LiveLine l)
        {
            // A decimal field may hold a larger value than any listed cycle count.
            int fallback=l.Format>=64 ? l.Mask.ToString((l.Format&32)!=0 ? "X" : "D").Length+2 : 0;
            return 26-Math.Max(l.InlineWidth,fallback);
        }

        internal static string ShortLabel(string name)
        {
            string l = "Current " + name.Trim();
            if (l.Length > 27) l = "Cur. " + name.Trim();
            return l.Length > 27 ? l.Substring(0, 27).TrimEnd() : l;
        }

        private static int Bits(int v) { int n = 0; while (v != 0) { n++; v >>= 1; } return n; }

        private static int FindPattern(byte[] d, int from, int to, int[] pat)
        {
            for (int i = from; i + pat.Length <= to; i++)
            {
                int k = 0;
                while (k < pat.Length && (pat[k] < 0 || d[i + k] == pat[k])) k++;
                if (k == pat.Length) return i;
            }
            return -1;
        }

        private static bool Match(byte[] d, int at, params byte[] pat)
        {
            if (at < 0 || at + pat.Length > d.Length) return false;
            for (int k = 0; k < pat.Length; k++) if (d[at + k] != pat[k]) return false;
            return true;
        }

        private static int W(byte[] d, int o) { return d[o] | (d[o + 1] << 8); }
        private static void PutW(byte[] d, int o, int v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }
        private static void AddW(List<byte> b, int v) { b.Add((byte)v); b.Add((byte)(v >> 8)); }
        private static void AddD(List<byte> b, uint v) { AddW(b, (int)(v & 0xFFFF)); AddW(b, (int)(v >> 16)); }
    }
}
