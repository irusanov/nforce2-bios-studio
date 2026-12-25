using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The Setup item the multiplier patch reads during startup (MultiplierSmi.SetupChoice). If the BIOS has one of its own, it is that one:
    /// the BIOS sets the CPU's multiplier pins from it, which a locked CPU ignores, so the patch switches to the choice instead and the pins
    /// stay at the CPU's own multiplier (MultiplierPins). It needs one free CMOS bit as its mark for a running attempt. Otherwise the tool adds
    /// "CPU Multiplier" (Auto, 5x to 24x): an ordinary setting without register writes and with six bits in a row, of which the top one is the mark and always 0 for Setup.
    /// </summary>
    public static class MultiplierItem
    {
        public const string Label = "CPU Multiplier";
        private const string Help = "Sets the multiplier while the PC starts, also on locked CPUs. Auto keeps the CPU's own. Set a Vcore that suits it first.";
        private const int VisibleRows = 18;     // lines of a page before it scrolls

        private static readonly string[] Multipliers =
        {
            "x5.0", "x5.5", "x6.0", "x6.5", "x7.0", "x7.5", "x8.0", "x8.5", "x9.0", "x9.5", "x10.0", "x10.5", "x11.0", "x11.5", "x12.0", "x12.5",
            "x13.0", "x13.5", "x14.0", "x15.0", "x16.0", "x16.5", "x17.0", "x18.0", "x19.0", "x20.0", "x21.0", "x22.0", "x23.0", "x24.0"
        };
        private static readonly byte[] Fids =
        {
            0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F, 0x00, 0x01, 0x02, 0x03,
            0x14, 0x15, 0x16, 0x18, 0x1A, 0x1B, 0x1C, 0x1D, 0x11, 0x13, 0x17, 0x19, 0x1E, 0x1F
        };

        /// <summary>The item that owns exactly these CMOS bits, or null. cmos = AwardSetup.ParseCmos (extension items included).</summary>
        public static SetupItem Find(AwardSetup cmos, int index, int mask)
        {
            return cmos == null || mask == 0 ? null
                : cmos.MapItems.FirstOrDefault(i => i.UsesCmos && i.CmosIndex == index && i.CmosMask == mask);
        }

        /// <summary>
        /// The choice for the BIOS's own multiplier item, or null if it has none or MultiplierPins doesn't know its code. previous = the installed one, whose mark is kept
        /// while no setting uses that bit. image = the whole image, for the boot block. Throws if there is no free CMOS bit for the mark.
        /// </summary>
        public static MultiplierSmi.SetupChoice Native(byte[] sys, byte[] lang, byte[] ext, byte[] image, AwardSetup cmos, IEnumerable<TweakSetting> pending = null,
            MultiplierSmi.SetupChoice previous = null)
        {
            if (!MultiplierPins.Supported(sys, ext, image)) return null;
            foreach (var item in cmos.Items.Where(i => i.UsesCmos && !i.IsExtension && i.CmosMask > 0 && i.CmosMask <= 0xFF && i.CmosIndex > 0x0D &&
                !(ValidMask(i.CmosMask) && Clean(i.Name) == Label)).OrderBy(i => i.Page == 0 || (i.Flags & 8) != 0 ? 1 : 0))
            {
                List<string> options;
                try { options = TweaksMenu.ReadItem(sys, lang, item.Offset).Options; }
                catch (Exception) { continue; }      // a record that is not an ordinary list
                if (options.Count < 8 || item.Min + options.Count > MultiplierSmi.MaxOptions) continue;
                var fids = options.Select(Fid).ToList();
                // The half steps tell it from memory timings, which are plain numbers
                if (options.Where((o, i) => fids[i] != MultiplierSmi.NoFid && o.Contains(".5")).Count() < 5) continue;

                int first = item.Min, mask = item.CmosMask;
                if (!fids.Contains(MultiplierSmi.NoFid) && !MultiplierPins.NoDefault(sys, ext, image))
                {
                    // Every option is a multiplier: it only counts while the item before it is not on Auto (ASUS)
                    var gate = Gate(sys, lang, cmos, item);
                    if (gate == null) continue;
                    first += gate.CmosMask / (item.CmosMask & -item.CmosMask);
                    mask |= gate.CmosMask;
                    if (first + options.Count > MultiplierSmi.MaxOptions) continue;
                }
                var choice = new MultiplierSmi.SetupChoice { Index = item.CmosIndex, Mask = mask };
                fids.CopyTo(choice.Fids, first);
                // Without a multiplier above 12.5x the board only sets the lower four pins: on some CPUs "5.0x" then means 13x
                if (fids.All(f => f == MultiplierSmi.NoFid || f < 0x10)) choice.Same = 0x0F;
                Mark(choice, sys, cmos, pending, previous);
                return choice;
            }
            return null;
        }

        /// <summary>The "... Setting" item (Auto, Menu) in the CMOS bit above the multiplier item, or null.</summary>
        private static SetupItem Gate(byte[] sys, byte[] lang, AwardSetup cmos, SetupItem item)
        {
            foreach (var gate in cmos.Items.Where(i => i.UsesCmos && !i.IsExtension && i.CmosIndex == item.CmosIndex &&
                i.CmosMask == (item.CmosMask << 1 & ~item.CmosMask) && i.CmosMask <= 0x80 && i.Min == 0))
            {
                var options = TweaksMenu.ReadItem(sys, lang, gate.Offset).Options;
                if (options.Count == 2 && Clean(options[0]) == "Auto") return gate;
            }
            return null;
        }

        /// <summary>The BIOS's own item that a choice from Native belongs to.</summary>
        public static SetupItem NativeItem(AwardSetup cmos, MultiplierSmi.SetupChoice choice)
        {
            return cmos.Items.Where(i => i.UsesCmos && !i.IsExtension && i.CmosIndex == choice.Index && (i.CmosMask & ~choice.Mask) == 0)
                .OrderByDescending(i => Enumerable.Range(0, 8).Count(b => (i.CmosMask >> b & 1) != 0)).ThenBy(i => i.Page == 0 ? 1 : 0).FirstOrDefault();
        }

        private static void Mark(MultiplierSmi.SetupChoice choice, byte[] sys, AwardSetup cmos, IEnumerable<TweakSetting> pending, MultiplierSmi.SetupChoice previous)
        {
            if (previous != null && !previous.OwnItem && Enumerable.Range(0, 8).All(b => (previous.Mark >> b & 1) == 0 || cmos.Bits[previous.MarkIndex, b].Items.Count == 0))
            {
                choice.MarkIndex = previous.MarkIndex;
                choice.Mark = previous.Mark;
            }
            else
            {
                var staged = pending == null ? null : pending.ToList();
                var bit = cmos.FreeRuns(2, false, -1, staged).Concat(cmos.FreeRuns(2, true, -1, staged))
                    .FirstOrDefault(r => r.Item1 != choice.Index && !(r.Item1 == 0x47 && AwardSetup.An7SelectorConflict(sys, 0x47, 0x80)));
                if (bit == null) throw new InvalidOperationException("The patch needs one free CMOS bit and there is none left. Remove another setting first.");
                choice.MarkIndex = bit.Item1;
                choice.Mark = bit.Item2;
            }
            SetChecksum(choice, cmos.Upper);
        }

        /// <summary>"x11.5", "X 11", "11.5x", "11.5" or "12.5x/13.0x" (the first one) -> FID. Other texts and multipliers below 5x: NoFid.</summary>
        private static byte Fid(string option)
        {
            string text = option.Split('/')[0].Trim().ToLowerInvariant().Trim('x', ' ');
            if (text.EndsWith(".5") || text.EndsWith(".0")) text = "x" + text;
            else text = "x" + text + ".0";
            int at = Array.IndexOf(Multipliers, text);
            return at < 0 ? MultiplierSmi.NoFid : Fids[at];
        }

        /// <summary>The tool's own item after an edit: on the bits the patch reads, or the only one with its label. Null when it is gone.</summary>
        public static SetupItem Follow(AwardSetup cmos, int index, int mask)
        {
            var there = Find(cmos, index, mask);
            if (there != null) return there;
            var named = cmos.MapItems.Where(i => i.UsesCmos && ValidMask(i.CmosMask) && Clean(i.Name) == Label).ToList();
            return named.Count == 1 ? named[0] : null;
        }

        /// <summary>The choice for the tool's own item at these six CMOS bits; throws if no checksum covers them.</summary>
        public static MultiplierSmi.SetupChoice Choice(int index, int mask, UpperCmos.Info upper)
        {
            if (!ValidMask(mask)) throw new InvalidOperationException("The multiplier item needs six CMOS bits in a row in one byte.");
            int top = mask & ~(mask >> 1);
            var choice = new MultiplierSmi.SetupChoice { Index = index, Mask = mask ^ top, MarkIndex = index, Mark = top };
            Fids.CopyTo(choice.Fids, 1);        // option 0 = Auto
            SetChecksum(choice, upper);
            return choice;
        }

        private static bool ValidMask(int mask) { return mask == 0x3F || mask == 0x7E || mask == 0xFC; }

        private static void SetChecksum(MultiplierSmi.SetupChoice choice, UpperCmos.Info upper)
        {
            if (EarlyHook.InLowerGuard(choice.MarkIndex))
            {
                choice.First = EarlyHook.LowerFirst;
                choice.Check = EarlyHook.LowerCheck;
            }
            else if (upper != null && upper.Contains(choice.MarkIndex))
            {
                choice.First = upper.First;
                choice.Check = upper.Check;
            }
            else throw new InvalidOperationException(string.Format("CMOS {0:X2}h is not covered by a checksum, so the patch can't use it safely.", choice.MarkIndex));
        }

        /// <summary>
        /// Adds the item, set to Auto, at the end of the first page with room, on free CMOS bits. Works on the module copies given;
        /// throws an InvalidOperationException that says what is missing. relocate = make room for Setup items first when needed.
        /// Returns the page's title.
        /// </summary>
        public static string Add(byte[] sys, ref byte[] lang, byte[] ext, AwardSetup cmos, IEnumerable<TweakSetting> pending,
            bool relocate, out int index, out int mask)
        {
            if (cmos == null || lang == null || ext == null) throw new InvalidOperationException("The Setup items of this BIOS could not be read.");
            var staged = pending == null ? null : pending.ToList();
            var bits = cmos.FreeRuns(64, false, -1, staged).Concat(cmos.FreeRuns(64, true, -1, staged)).FirstOrDefault();
            if (bits == null)
                throw new InvalidOperationException("The item needs six free CMOS bits in one byte and there are none left. Enable the upper CMOS bank or remove another setting first.");
            index = bits.Item1;
            mask = bits.Item2;

            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            var st = TweaksMenu.Detect(sys, lang);
            if (relocate && st.Unsupported == null && !st.Relocated && !st.BlanksOnly)
            {
                TweaksMenu.Relocate(sys, ext);
                st = TweaksMenu.Detect(sys, lang);
            }
            if (st.Unsupported != null) throw new InvalidOperationException(st.Unsupported);
            if (!st.Relocated && !st.BlanksOnly) throw new InvalidOperationException("There is no room for more Setup items yet. Use Make room first.");

            var setup = AwardSetup.Parse(sys, lang);
            int page = Pages(st, setup).FirstOrDefault();
            if (page == 0) throw new InvalidOperationException("No Setup page can take the item.");
            using (new TweaksMenu.PageSelectionEdit())
            {
                TweaksMenu.SelectedPage = page;
                var def = new TweaksMenu.ItemDef
                {
                    Name = Label, Help = Help, CmosIndex = index, CmosMask = mask, Row = TweaksMenu.NextRow(setup, page),
                };
                def.Options.Add("Auto");
                def.Options.AddRange(Multipliers);
                TweaksMenu.WriteItem(sys, ref lang, -1, def, ext: ext);
                TweaksMenu.RestoreExtension(sys, ref lang, tail);
            }
            var info = st.Pages.FirstOrDefault(p => p.Id == page);
            return info == null ? "page " + page : info.Title;
        }

        /// <summary>
        /// Pages for the item, best first: as the menus open them, pages of the main menu before their submenus. Pages where the
        /// item would only show after scrolling come last. The page with the clock and the drives has a layout of its own and is left out.
        /// </summary>
        public static List<int> Pages(TweaksMenu.State st, AwardSetup setup)
        {
            var order = new List<int>();
            if (st.Tabbed) order.AddRange(st.Pages.Select(p => p.Id));
            else order.Add(st.MainPage);
            for (int k = 0; k < order.Count; k++)
                foreach (var entry in setup.Items.Where(i => i.Page == order[k] && i.SubPage != 0 && i.CmosIndex == 0xFD && (i.Flags & 8) == 0).OrderBy(i => i.Row))
                    if (!order.Contains(entry.SubPage)) order.Add(entry.SubPage);

            Func<int, List<SetupItem>> shown = page => setup.Items.Where(i => i.Page == page && (i.Flags & 8) == 0).ToList();
            return order.Where(p => p != 0 && !st.IsMenu(p) && st.Pages.Any(x => x.Id == p) &&
                    shown(p).Any(i => i.UsesCmos) && !shown(p).Any(i => i.CmosIndex <= 0x0D && i.CmosMask != 0))
                .OrderBy(p => shown(p).Count < VisibleRows ? 0 : 1).ToList();
        }

        private static string Clean(string name) { return (name ?? "").Trim().TrimStart('\u2500', '-', '\u00C4', ' '); }
    }
}
