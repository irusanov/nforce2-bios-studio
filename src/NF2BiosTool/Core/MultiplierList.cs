using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The longer multiplier list for ASUS A7N8X boards. Their own list ends at 12.5x: "CPU Frequency Multiple" has four CMOS bits
    /// (55h, 0Fh), because the board only drives four of the CPU's five multiplier pins. The bit above them (10h) is "CPU Frequency Multiple
    /// Setting", Auto or Menu. The FID codes themselves are the usual ones. The multiplier patch switches the CPU from the SMM and doesn't need the
    /// pins, so with it the list can go up to 24x: the item gets five bits, the Auto/Menu item the bit above them. The first 16 options keep their values.
    /// Three places in awardext.rom belong to it:
    ///   On Auto, a callback of the page writes the startup FID (CMOS 8Eh) into the item, with four bits. It now takes five.
    ///   A POST step hides both items if input 44ECh bit 6 is 0. It no longer does: the patch works without the board's own way to set the pins.
    ///   Another POST step gives the item other texts on every Athlon XP (CPUID 660h and up) and on one older CPU (644h): there the stock list starts
    ///   with 13.0x, because the fifth pin of those CPUs is fixed. That list has 16 options as well, so the longer one showed unrelated texts from
    ///   12.5x on. The step is skipped now. Images from before that are recognized (HasWrongTexts) and repaired by FixTexts.
    /// Restore puts all of it back.
    /// MSI K7N2 boards have a short list too, stored in another way: MultiplierListMsi.
    /// </summary>
    public static class MultiplierList
    {
        private const int F = 0x10000;
        private const int StockIndex = 0x55, StockMask = 0x0F, StockGate = 0x10, StockOptions = 16;
        private const int MaskAt = 0x06, IndexAt = 0x08, Mask2At = 0x09, OptionsAt = 0x0B, MaxAt = 0x0F, DefaultsAt = 0x13;

        // pusha / push [bp+101h] / mov bx,gate / call read item / test dl,dl / jne done / then ShowLength bytes / done: mov cx,0 / mov bx,gate
        private static readonly int[] Callback = Parse("60 FF B6 01 01 BB ?? ?? E8 ?? ?? 84 D2 75 2C"), After = Parse("B9 00 00 BB ?? ??");
        private const int ShowAt = 15, ShowLength = 44;
        // CMOS 8Eh / or al,10h / sub al,4 / and al,0Fh / mov bx,item / mov dx,ax / call E000 write item / mov bx,item / call E000 show item
        private static readonly int[] ShowStock = Parse("B0 8E E6 72 E4 73 0C 10 2C 04 24 0F BB ?? ?? 8B D0 0E 68 ?? ?? 68 ?? ?? EA 00 80 00 E0 BB ?? ?? 0E 68 ?? ?? 68 ?? ?? EA 00 80 00 E0");
        // CMOS 8Eh / and al,1Fh / sub al,4 / jnc +2 / add al,10h / 14h and up: - 1 / 15h and up: - 1 / mov bx,item / mov dx,ax / push write / call E000 call /
        // mov bx,item / push show / call E000 call. FIDs 14h-16h, 18h and 1Ah-1Dh (13x to 18x) become options 16 to 23. No CPU starts with one above that
        private static readonly int[] ShowLong = Parse("B0 8E E6 72 E4 73 24 1F 2C 04 73 02 04 10 3C 14 F5 1C 00 3C 15 F5 1C 00 BB ?? ?? 8B D0 68 ?? ?? E8 ?? ?? BB ?? ?? 68 ?? ?? E8 ?? ??");
        // mov dx,44ECh / in al,dx / out EBh,al / test al,40h / jne visible / push ds / push F000h / pop ds / push cs / push / push / jmp far / mov word [gate],8 / mov word [item],8
        private static readonly int[] Hide = Parse("BA EC 44 EC E6 EB A8 40 ?? ?? 1E 68 00 F0 1F 0E 68 ?? ?? 68 ?? ?? EA 00 80 00 E0 C7 06 ?? ?? 08 00 C7 06 ?? ?? 08 00");
        private const int HideJump = 8, HideGate = 29, HideItem = 35;
        // in al,dx (44ECh) / out EBh,al / test al,40h / je end / push cs / push / push / jmp far: CPUID / and ax,FFFh / mov bx,texts / cmp ax,644h / jne / mov bx,texts / jmp /
        // cmp ax,660h / jb / mov bx,texts / push ds / push F000h / pop ds / push cs / push / push / jmp far / mov [item+0Bh],bx
        private static readonly int[] Swap = Parse("A8 40 ?? 46 0E 68 ?? ?? 68 ?? ?? EA ?? ?? 00 F0 25 FF 0F BB ?? ?? 3D 44 06 75 05 BB ?? ?? EB 08 3D 60 06 72 03 BB ?? ?? 1E 68 00 F0 1F 0E 68 ?? ?? 68 ?? ?? EA 00 80 00 E0 89 1E ?? ??");
        private const int SwapJump = 2, SwapItem = 59;
        private const byte Jnz = 0x75, Jmp = 0xEB, Jz = 0x74;

        private sealed class Place
        {
            /// <summary>Records in the F000 half.</summary>
            public int Gate, Item;
            /// <summary>In awardext.rom.</summary>
            public int Show, Jump;
            /// <summary>The jump in front of the step that changes the texts, -1 if the BIOS has none.</summary>
            public int Texts;
            public bool Long;
        }

        /// <summary>The list of this BIOS is the longer one.</summary>
        public static bool IsLong(byte[] sys, byte[] lang, byte[] ext) { return IsLongAsus(sys, ext) || MultiplierListMsi.IsLong(sys, lang); }

        /// <summary>The list is the longer one, but on an Athlon XP the BIOS still puts its own 16 texts on it at every start (made by version 1.0.5 or older).</summary>
        public static bool HasWrongTexts(byte[] sys, byte[] ext)
        {
            var at = Find(sys, ext);
            return at != null && at.Long && at.Texts >= 0 && ext[at.Texts] == Jz;
        }

        /// <summary>Makes the BIOS leave the texts of the longer list alone, in place. The choices keep their values.</summary>
        public static void FixTexts(byte[] sys, byte[] ext)
        {
            if (HasWrongTexts(sys, ext)) ext[Find(sys, ext).Texts] = Jmp;
        }

        private static bool IsLongAsus(byte[] sys, byte[] ext)
        {
            var at = Find(sys, ext);
            return at != null && at.Long;
        }

        /// <summary>Null if the list can be made longer, otherwise the reason why not. image = the whole image, for the boot block. pending = settings of a staged extension.</summary>
        public static string Check(byte[] sys, byte[] lang, byte[] ext, byte[] image, AwardSetup cmos, IEnumerable<TweakSetting> pending = null)
        {
            if (MultiplierPins.IsMsi(sys, ext, image)) return MultiplierListMsi.Check(sys, lang, cmos, pending);
            var at = Find(sys, ext);
            if (at == null) return "this BIOS doesn't have a multiplier list the tool can make longer.";
            if (at.Long) return "the list is already the longer one.";
            if (at.Texts < 0 && ChangesTexts(ext, at.Item)) return "the BIOS changes the texts of its multiplier item at startup in a way the tool doesn't know.";
            if (lang == null || cmos == null) return "the Setup items of this BIOS could not be read.";
            if (!Has(sys, at.Item, StockMask, StockOptions - 1) || !Has(sys, at.Gate, StockGate, 1)) return "its multiplier items were changed.";
            if (LayoutFormat.Current.TextsInSystemBios(sys, at.Item)) return "the texts of the multiplier item are in the system BIOS.";
            var options = TweaksMenu.ReadItem(sys, lang, at.Item).Options;
            if (!options.Select(MultiplierItem.Fid).SequenceEqual(MultiplierItem.Fids.Take(StockOptions))) return "the options of its multiplier item were changed.";
            return FindBits(cmos, pending) == null ? "there are no six free CMOS bits in one byte." : null;
        }

        /// <summary>Makes the list longer, on the copies given. The multiplier patch has to read the item (MultiplierItem.Native): the BIOS itself doesn't know the new bits.</summary>
        public static void Extend(byte[] sys, ref byte[] lang, byte[] ext, byte[] image, AwardSetup cmos, IEnumerable<TweakSetting> pending = null)
        {
            string reason = Check(sys, lang, ext, image, cmos, pending);
            if (reason != null) throw new InvalidOperationException("The multiplier list can't be made longer: " + reason);
            if (MultiplierPins.IsMsi(sys, ext, image))
            {
                MultiplierListMsi.Extend(sys, ref lang, cmos, pending);
                return;
            }
            var at = Find(sys, ext);
            var bits = FindBits(cmos, pending);
            int gate = bits.Item2 & ~(bits.Item2 >> 1);

            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            SetWord(sys, F + at.Item + OptionsAt, Texts(sys, ref lang, MultiplierItem.Multipliers.Select(m => m.TrimStart('x') + "x")));
            Move(sys, at.Item, bits.Item1, bits.Item2 ^ gate, MultiplierItem.Multipliers.Length - 1);
            Move(sys, at.Gate, bits.Item1, gate, 1);
            TweaksMenu.RestoreExtension(sys, ref lang, tail);

            int show = at.Show, write = Word(ext, show + 22), draw = Word(ext, show + 37), call = Call(ext, show - ShowAt);
            for (int i = 0; i < ShowLength; i++) ext[show + i] = (byte)Math.Max(0, ShowLong[i]);
            SetWord(ext, show + 25, at.Item);
            SetWord(ext, show + 30, write);
            SetWord(ext, show + 33, call - (show + 35));
            SetWord(ext, show + 36, at.Item);
            SetWord(ext, show + 39, draw);
            SetWord(ext, show + 42, call - (show + 44));
            ext[at.Jump] = Jmp;
            FixTexts(sys, ext);
            if (!IsLongAsus(sys, ext)) throw new InvalidOperationException("The longer multiplier list could not be read back.");
        }

        /// <summary>Puts the BIOS's own list back, on the copies given. Does nothing without a longer one.</summary>
        public static void Restore(byte[] sys, ref byte[] lang, byte[] ext)
        {
            MultiplierListMsi.Restore(sys, ref lang);
            var at = Find(sys, ext);
            if (at == null || !at.Long) return;
            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            // The BIOS's own texts are still there. The longer list's stay as an unused entry for the next time
            SetWord(sys, F + at.Item + OptionsAt, Texts(sys, ref lang, MultiplierItem.Multipliers.Take(StockOptions).Select((m, i) => m.TrimStart('x') + (i == StockOptions - 1 ? "x/13.0x" : "x"))));
            Move(sys, at.Item, StockIndex, StockMask, StockOptions - 1);
            Move(sys, at.Gate, StockIndex, StockGate, 1);

            int show = at.Show, write = Word(ext, show + 30), draw = Word(ext, show + 39);
            for (int i = 0; i < ShowLength; i++) ext[show + i] = (byte)Math.Max(0, ShowStock[i]);
            foreach (int k in new[] { 13, 30 }) SetWord(ext, show + k, at.Item);
            SetWord(ext, show + 19, show + 29);
            SetWord(ext, show + 22, write);
            SetWord(ext, show + 34, show + 44);
            SetWord(ext, show + 37, draw);
            ext[at.Jump] = Jnz;
            if (at.Texts >= 0) ext[at.Texts] = Jz;
            TweaksMenu.RestoreExtension(sys, ref lang, tail);
        }

        private static Place Find(byte[] sys, byte[] ext)
        {
            if (sys == null || sys.Length < 2 * F || ext == null) return null;
            Place found = null;
            for (int p = 0; p + ShowAt + ShowLength + After.Length <= ext.Length; p++)
            {
                if (!Matches(ext, p, Callback) || !Matches(ext, p + ShowAt + ShowLength, After)) continue;
                int show = p + ShowAt;
                bool isLong = Matches(ext, show, ShowLong);
                if (!isLong && !Matches(ext, show, ShowStock)) continue;
                var at = new Place { Show = show, Long = isLong, Gate = Word(ext, p + 6), Item = Word(ext, show + (isLong ? 25 : 13)) };
                if (Call(ext, p) < 0 || Word(ext, show + ShowLength + 4) != at.Gate) continue;
                int jump = -1;
                for (int h = 0; h + Hide.Length <= ext.Length; h++)
                    if (Matches(ext, h, Hide) && Word(ext, h + HideGate) == at.Gate && Word(ext, h + HideItem) == at.Item && ext[h + HideJump] == (isLong ? Jmp : Jnz)) jump = h + HideJump;
                if (jump < 0 || found != null) return null;
                at.Jump = jump;
                at.Texts = -1;
                for (int s = 0; s + Swap.Length <= ext.Length && at.Texts < 0; s++)
                    if (Matches(ext, s, Swap) && Word(ext, s + SwapItem) == at.Item + OptionsAt && (ext[s + SwapJump] == Jz || ext[s + SwapJump] == Jmp)) at.Texts = s + SwapJump;
                found = at;
            }
            return found;
        }

        /// <summary>mov [item+0Bh],register or value.</summary>
        private static bool ChangesTexts(byte[] ext, int item)
        {
            for (int p = 0; p + 4 <= ext.Length; p++)
                if (Word(ext, p + 2) == item + OptionsAt && (ext[p] == 0xC7 && ext[p + 1] == 0x06 || ext[p] == 0x89 && (ext[p + 1] & 0xC7) == 0x06) || ext[p] == 0xA3 && Word(ext, p + 1) == item + OptionsAt) return true;
            return false;
        }

        /// <summary>The routine for calls into E000 behind "read item" in the callback at p: push function / call routine / ret. -1 if it looks different.</summary>
        private static int Call(byte[] ext, int p)
        {
            int read = (p + 11 + Word(ext, p + 9)) & 0xFFFF;
            return read + 7 <= ext.Length && ext[read] == 0x68 && ext[read + 3] == 0xE8 && ext[read + 6] == 0xC3 ? (read + 6 + Word(ext, read + 4)) & 0xFFFF : -1;
        }

        /// <summary>CMOS byte and six bits in a row: with the ones the items have now if possible.</summary>
        private static Tuple<int, int> FindBits(AwardSetup cmos, IEnumerable<TweakSetting> pending)
        {
            var staged = pending == null ? null : pending.ToList();
            if (cmos.Bits[StockIndex, 5].State == CmosBitState.Free && (staged == null || !staged.Any(s => !s.IsLabelLine && s.Item.CmosIndex == StockIndex && (s.Item.CmosMask & 0x20) != 0)))
                return Tuple.Create(StockIndex, 0x3F);
            return cmos.FreeRuns(64, false, -1, staged).Concat(cmos.FreeRuns(64, true, -1, staged)).FirstOrDefault();
        }

        private static bool Has(byte[] sys, int item, int mask, int max)
        {
            int p = F + item;
            return sys[p + IndexAt] == StockIndex && Word(sys, p + MaskAt) == mask && Word(sys, p + Mask2At) == mask && Word(sys, p + MaxAt - 2) == 0 && Word(sys, p + MaxAt) == max;
        }

        /// <summary>Other CMOS bits for a record. Its defaults go with them; one that the new list doesn't have becomes the first option.</summary>
        private static void Move(byte[] sys, int item, int index, int mask, int max)
        {
            int p = F + item, from = Word(sys, p + Mask2At);
            foreach (int k in new[] { DefaultsAt, DefaultsAt + 2 })
            {
                int value = (Word(sys, p + k) & from) / (from & -from);
                SetWord(sys, p + k, value > max ? 0 : value * (mask & -mask));
            }
            SetWord(sys, p + MaskAt, mask);
            sys[p + IndexAt] = (byte)index;
            SetWord(sys, p + Mask2At, mask);
            SetWord(sys, p + MaxAt, max);
        }

        /// <summary>String number of an entry with these options, whatever blanks are around them. It is added if there is none.</summary>
        internal static int Texts(byte[] sys, ref byte[] lang, IEnumerable<string> options)
        {
            var all = options.ToList();
            for (int g = 0; g <= Word(lang, 0x10); g++)
            {
                int table = Word(lang, 0x12 + 2 * g);
                if (table == 0 || table + 2 > lang.Length) continue;
                for (int i = 0; i < Math.Min(256, Word(lang, table)) && table + 4 + 2 * i <= lang.Length; i++)
                {
                    int p = Word(lang, table + 2 + 2 * i), n = 0;
                    while (n < all.Count && p < lang.Length)
                    {
                        int end = p;
                        while (end < lang.Length && lang[end] != 0) end++;
                        if (Encoding.ASCII.GetString(lang, p, end - p).Trim() != all[n].Trim()) break;
                        n++;
                        p = end + 1;
                    }
                    if (n == all.Count) return g << 8 | i;
                }
            }
            int width = all.Max(o => o.Length), entry, group = TweaksMenu.Detect(sys, lang).StringGroup;
            lang = TweaksMenu.AddEntries(lang, new[] { Encoding.ASCII.GetBytes(string.Concat(all.Select(o => o.PadRight(width) + "\0"))) }, out entry, group);
            return group << 8 | entry;
        }

        private static int[] Parse(string pattern) { return pattern.Split(' ').Select(x => x == "??" ? -1 : Convert.ToInt32(x, 16)).ToArray(); }

        private static bool Matches(byte[] d, int at, int[] pattern)
        {
            for (int i = 0; i < pattern.Length; i++)
                if (pattern[i] >= 0 && d[at + i] != pattern[i]) return false;
            return true;
        }

        private static int Word(byte[] d, int at) { return d[at] | d[at + 1] << 8; }

        private static void SetWord(byte[] d, int at, int value)
        {
            d[at] = (byte)value;
            d[at + 1] = (byte)(value >> 8);
        }
    }
}
