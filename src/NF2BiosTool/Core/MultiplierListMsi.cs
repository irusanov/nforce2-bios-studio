using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The longer multiplier list for MSI K7N2 boards (Delta-L, Delta-ILSR, Delta2). Their "CPU Ratio" has four CMOS bits (55h, 0Fh): "CPU Default"
    /// or "By H/W", and 7x to 13x. Only the boot block reads them, to set the CPU's multiplier pins, and the multiplier patch turns that off
    /// (MultiplierPins). So the item can move: it gets five free bits in one byte and, after its first option, all 30 multipliers from 5x to 24x.
    /// The bits above it in 55h are no choice, the Delta2 has "Shutdown Temperature" there. The old four bits stay reserved (HeldMask),
    /// because the boot block reads them again once Restore has put the BIOS's own list back.
    /// </summary>
    internal static class MultiplierListMsi
    {
        private const int F = 0x10000;
        private const int StockIndex = 0x55, StockMask = 0x0F, First = 4;     // 7x is the fifth multiplier
        private const int MaskAt = 0x06, IndexAt = 0x08, Mask2At = 0x09, OptionsAt = 0x0B, MinAt = 0x0D, MaxAt = 0x0F, DefaultsAt = 0x13;

        private static readonly byte[] StockFids = new[] { MultiplierSmi.NoFid }.Concat(MultiplierItem.Fids.Skip(First).Take(13)).ToArray();
        private static readonly byte[] LongFids = new[] { MultiplierSmi.NoFid }.Concat(MultiplierItem.Fids).ToArray();

        public static bool IsLong(byte[] sys, byte[] lang) { return FindLong(sys, lang) >= 0; }

        /// <summary>The BIOS's own bits of the item in CMOS 55h while the longer list uses others, otherwise 0. No other setting may take them.</summary>
        public static int HeldMask(byte[] sys, byte[] lang, IEnumerable<SetupItem> items) { return FindLong(sys, lang, items) >= 0 ? StockMask : 0; }
        public const int HeldIndex = StockIndex;

        /// <summary>Null if the list can be made longer, otherwise the reason why not. Only for a BIOS with MSI's code in the boot block.</summary>
        public static string Check(byte[] sys, byte[] lang, AwardSetup cmos, IEnumerable<TweakSetting> pending)
        {
            if (lang == null || cmos == null) return "the Setup items of this BIOS could not be read.";
            if (IsLong(sys, lang)) return "the list is already the longer one.";
            int item = Find(sys, lang, StockFids, i => i.CmosIndex == StockIndex && i.CmosMask == StockMask);
            if (item < 0) return "its multiplier item was changed.";
            if (LayoutFormat.Current.TextsInSystemBios(sys, item)) return "the texts of the multiplier item are in the system BIOS.";
            return FindBits(cmos, pending) == null ? "there are no five free CMOS bits in one byte." : null;
        }

        /// <summary>Makes the list longer, on the copies given. Check has to be null.</summary>
        public static void Extend(byte[] sys, ref byte[] lang, AwardSetup cmos, IEnumerable<TweakSetting> pending)
        {
            int item = Find(sys, lang, StockFids, i => i.CmosIndex == StockIndex && i.CmosMask == StockMask);
            var bits = FindBits(cmos, pending);
            // Same wording as the board's own options: " x 10.0"
            var own = Raw(sys, lang, item, StockFids.Length);
            string like = own[Array.IndexOf(StockFids, MultiplierItem.Fid("x10.0"))];

            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            SetWord(sys, F + item + OptionsAt, MultiplierList.Texts(sys, ref lang, new[] { own[0] }.Concat(MultiplierItem.Multipliers.Select(m => like.Replace("10.0", m.TrimStart('x'))))));
            Move(sys, item, bits.Item1, bits.Item2, LongFids.Length - 1, First);
            TweaksMenu.RestoreExtension(sys, ref lang, tail);
            if (!IsLong(sys, lang)) throw new InvalidOperationException("The longer multiplier list could not be read back.");
        }

        /// <summary>Puts the BIOS's own list back, on the copies given. Does nothing without a longer one.</summary>
        public static void Restore(byte[] sys, ref byte[] lang)
        {
            int item = FindLong(sys, lang);
            if (item < 0) return;
            var other = AwardSetup.Parse(sys, lang).Items.FirstOrDefault(i => i.Offset != item && i.UsesCmos && i.CmosBytes().Any(b => b.Key == StockIndex && (b.Value & StockMask) != 0));
            string name = other != null ? other.Name.Trim() : TweaksMenu.ExtensionCmosBits(sys, lang).Where(b => b.Item1 == StockIndex && (b.Item2 & StockMask) != 0).Select(b => b.Item3).FirstOrDefault();
            if (name != null)
                throw new InvalidOperationException(string.Format("The BIOS's own multiplier list needs CMOS {0:X2}h/{1:X2}h, but '{2}' uses it now. Move that setting to other bits first.", StockIndex, StockMask, name));

            var own = Raw(sys, lang, item, LongFids.Length);
            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            SetWord(sys, F + item + OptionsAt, MultiplierList.Texts(sys, ref lang, own.Take(1).Concat(own.Skip(1 + First).Take(StockFids.Length - 1))));
            Move(sys, item, StockIndex, StockMask, StockFids.Length - 1, -First);
            TweaksMenu.RestoreExtension(sys, ref lang, tail);
        }

        private static int FindLong(byte[] sys, byte[] lang, IEnumerable<SetupItem> items = null)
        {
            return Find(sys, lang, LongFids, i => i.CmosMask > 0 && i.CmosMask <= 0xFF && i.CmosMask / (i.CmosMask & -i.CmosMask) == 0x1F && i.CmosIndex != StockIndex, items);
        }

        /// <summary>The record of the only item with these multipliers, or -1.</summary>
        private static int Find(byte[] sys, byte[] lang, byte[] fids, Func<SetupItem, bool> bits, IEnumerable<SetupItem> items = null)
        {
            if (sys == null || lang == null || sys.Length < 2 * F) return -1;
            int found = -1;
            foreach (var item in (items ?? AwardSetup.Parse(sys, lang).Items).Where(i => i.UsesCmos && !i.IsExtension && bits(i) && Word(sys, F + i.Offset + MinAt) == 0 && Word(sys, F + i.Offset + MaxAt) == fids.Length - 1))
            {
                if (TweaksMenu.IsKeyIn(sys, item.Offset) || !TweaksMenu.ReadItem(sys, lang, item.Offset).Options.Select(MultiplierItem.Fid).SequenceEqual(fids)) continue;
                if (found >= 0) return -1;
                found = item.Offset;
            }
            return found;
        }

        private static Tuple<int, int> FindBits(AwardSetup cmos, IEnumerable<TweakSetting> pending)
        {
            var staged = pending == null ? null : pending.ToList();
            return cmos.FreeRuns(32, false, -1, staged).Concat(cmos.FreeRuns(32, true, -1, staged)).FirstOrDefault(b => b.Item1 != StockIndex);
        }

        /// <summary>The option texts with their blanks.</summary>
        private static List<string> Raw(byte[] sys, byte[] lang, int item, int count)
        {
            int word = Word(sys, F + item + OptionsAt), p = Word(lang, Word(lang, 0x12 + 2 * (word >> 8)) + 2 + 2 * (word & 0xFF));
            var list = new List<string>();
            for (; list.Count < count; p++)
            {
                int start = p;
                while (lang[p] > 1) p++;        // 01h ends a hidden option
                list.Add(System.Text.Encoding.ASCII.GetString(lang, start, p - start).TrimEnd());
            }
            return list;
        }

        /// <summary>Other CMOS bits for the record. Its defaults keep their multiplier: by = places it moves down in the list. One that the new list doesn't have becomes the first option.</summary>
        private static void Move(byte[] sys, int item, int index, int mask, int max, int by)
        {
            int p = F + item, from = Word(sys, p + Mask2At);
            foreach (int k in new[] { DefaultsAt, DefaultsAt + 2 })
            {
                int value = (Word(sys, p + k) & from) / (from & -from);
                if (value != 0) value += by;
                SetWord(sys, p + k, value < 1 || value > max ? 0 : value * (mask & -mask));
            }
            SetWord(sys, p + MaskAt, mask);
            sys[p + IndexAt] = (byte)index;
            SetWord(sys, p + Mask2At, mask);
            SetWord(sys, p + MaxAt, max);
        }

        private static int Word(byte[] d, int at) { return d[at] | d[at + 1] << 8; }

        private static void SetWord(byte[] d, int at, int value)
        {
            d[at] = (byte)value;
            d[at + 1] = (byte)(value >> 8);
        }
    }
}
