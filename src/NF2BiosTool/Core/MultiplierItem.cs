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
    /// That item can also be added to a BIOS with one of its own. The BIOS's item then has no effect, so it is hidden (ShowNative) and the pins stay at stock too.
    /// </summary>
    public static class MultiplierItem
    {
        public const string Label = "CPU Multiplier";
        private const string Help = "Sets the multiplier while the PC starts, also on locked CPUs. Auto keeps the CPU's own. Set a Vcore that suits it first.";
        private const int VisibleRows = 18;     // lines of a page before it scrolls

        internal static readonly string[] Multipliers =
        {
            "x5.0", "x5.5", "x6.0", "x6.5", "x7.0", "x7.5", "x8.0", "x8.5", "x9.0", "x9.5", "x10.0", "x10.5", "x11.0", "x11.5", "x12.0", "x12.5",
            "x13.0", "x13.5", "x14.0", "x15.0", "x16.0", "x16.5", "x17.0", "x18.0", "x19.0", "x20.0", "x21.0", "x22.0", "x23.0", "x24.0"
        };
        internal static readonly byte[] Fids =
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
            foreach (var found in Natives(sys, lang, ext, image, cmos))
            {
                var choice = found.Choice;
                Mark(choice, sys, cmos, pending, previous);
                return choice;
            }
            return null;
        }

        private sealed class NativeSetting
        {
            public SetupItem Item, Gate;
            public MultiplierSmi.SetupChoice Choice;    // without a mark
        }

        /// <summary>The BIOS's own multiplier items, best first. own = the CMOS byte and bits of the tool's item, which may have another name by now.</summary>
        private static IEnumerable<NativeSetting> Natives(byte[] sys, byte[] lang, byte[] ext, byte[] image, AwardSetup cmos, MultiplierSmi.SetupChoice own = null)
        {
            if (!MultiplierPins.Supported(sys, ext, image)) yield break;
            foreach (var item in cmos.Items.Where(i => i.UsesCmos && !i.IsExtension && i.CmosMask > 0 && i.CmosMask <= 0xFF && i.CmosIndex > 0x0D &&
                !(ValidMask(i.CmosMask) && Clean(i.Name) == Label) && !(own != null && i.CmosIndex == own.Index && i.CmosMask == (own.Mask | own.Mark))).OrderBy(i => i.Page == 0 || (i.Flags & 8) != 0 ? 1 : 0))
            {
                List<string> options;
                try { options = TweaksMenu.ReadItem(sys, lang, item.Offset).Options; }
                catch (Exception) { continue; }      // a record that is not an ordinary list
                if (options.Count < 8 || item.Min + options.Count > MultiplierSmi.MaxOptions) continue;
                var fids = options.Select(Fid).ToList();
                // The half steps tell it from memory timings, which are plain numbers
                if (options.Where((o, i) => fids[i] != MultiplierSmi.NoFid && o.Contains(".5")).Count() < 5) continue;

                int first = item.Min, mask = item.CmosMask, from = 0;
                SetupItem gate = null;
                if (!fids.Contains(MultiplierSmi.NoFid) && !MultiplierPins.NoDefault(sys, ext, image))
                {
                    // Every option is a multiplier: it only counts while the item before it is not on Auto (ASUS)
                    gate = Gate(sys, lang, cmos, item);
                    if (gate == null) continue;
                    first += gate.CmosMask / (item.CmosMask & -item.CmosMask);
                    mask |= gate.CmosMask;
                    if (first == MultiplierSmi.LongFrom)      // the longer list of MultiplierList
                    {
                        from = first;
                        first = 0;
                    }
                    if (first + options.Count > MultiplierSmi.MaxOptions) continue;
                }
                var choice = new MultiplierSmi.SetupChoice { Index = item.CmosIndex, Mask = mask, From = from };
                fids.CopyTo(choice.Fids, first);
                // Without a multiplier above 12.5x the board only sets the lower four pins: on some CPUs "5.0x" then means 13x
                if (fids.All(f => f == MultiplierSmi.NoFid || f < 0x10)) choice.Same = 0x0F;
                yield return new NativeSetting { Item = item, Gate = gate, Choice = choice };
            }
        }

        /// <summary>
        /// Shows or hides the BIOS's own multiplier item, on ASUS boards with the Auto/Menu item it belongs to, in place. It is hidden while the tool's item
        /// (own) sets the multiplier, because it does nothing then.
        /// </summary>
        public static void ShowNative(byte[] sys, byte[] lang, byte[] ext, byte[] image, AwardSetup cmos, MultiplierSmi.SetupChoice own, bool show)
        {
            var found = Natives(sys, lang, ext, image, cmos, own).FirstOrDefault();
            if (found == null) return;
            foreach (var item in new[] { found.Item, found.Gate }.Where(i => i != null))
                if ((TweaksMenu.GetStatus(sys, item.Offset) == TweaksMenu.ItemStatus.Hidden) == show)
                    sys[0x10000 + item.Offset] ^= 0x08;     // only this flag, so showing it again gives the original record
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
        internal static byte Fid(string option)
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

        /// <summary>True if an item with this mask is laid out like the tool's own and has the bit as its mark.</summary>
        internal static bool HasMark(int mask, int bit) { return ValidMask(mask) && (mask & ~(mask >> 1)) == bit; }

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
        /// Returns the page's title. insteadOf = the BIOS's own item, which gets hidden: the new one shows up in its place.
        /// </summary>
        public static string Add(byte[] sys, ref byte[] lang, byte[] ext, AwardSetup cmos, IEnumerable<TweakSetting> pending,
            bool relocate, out int index, out int mask, SetupItem insteadOf = null)
        {
            if (cmos == null || lang == null || ext == null) throw new InvalidOperationException("The Setup items of this BIOS could not be read.");
            var staged = pending == null ? null : pending.ToList();
            var bits = cmos.FreeRuns(64, false, -1, staged).Concat(cmos.FreeRuns(64, true, -1, staged)).FirstOrDefault();
            if (bits == null)
                throw new InvalidOperationException("The item needs six free CMOS bits in one byte and there are none left. Enable the upper CMOS bank or remove another setting first.");
            index = bits.Item1;
            mask = bits.Item2;
            var def = new TweaksMenu.ItemDef { Name = Label, Help = Help, CmosIndex = index, CmosMask = mask };
            def.Options.Add("Auto");
            def.Options.AddRange(Multipliers);
            return AddItem(sys, ref lang, ext, def, relocate, null, insteadOf);
        }

        /// <summary>Adds def at the end of a page: the one that prefer names if it can take the item, otherwise the first of Pages. See Add.</summary>
        internal static string AddItem(byte[] sys, ref byte[] lang, byte[] ext, TweaksMenu.ItemDef def, bool relocate, Func<AwardSetup, int> prefer = null, SetupItem insteadOf = null)
        {
            if (lang == null || ext == null) throw new InvalidOperationException("The Setup items of this BIOS could not be read.");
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
            var pages = Pages(st, setup);
            int page = pages.FirstOrDefault(), preferred = prefer == null ? 0 : prefer(setup);
            if (pages.Contains(preferred)) page = preferred;
            // In place of an item that gets hidden any page will do, also one that Pages leaves out, such as MSI's with the current CPU clock on it, or a long one
            if (insteadOf != null && !st.Pages.Any(p => p.Id == insteadOf.Page && !st.IsMenu(p.Id))) insteadOf = null;
            if (insteadOf != null) page = insteadOf.Page;
            if (page == 0) throw new InvalidOperationException("No Setup page can take the item.");
            using (new TweaksMenu.PageSelectionEdit())
            {
                TweaksMenu.SelectedPage = page;
                int end = TweaksMenu.NextRow(setup, page);
                def.Row = insteadOf != null ? insteadOf.Row : end;
                int added = TweaksMenu.WriteItem(sys, ref lang, -1, def, ext: ext);
                if (insteadOf != null)
                {
                    // Setup sorts by the row, then by the order of the records. With few rows (AN7: 16) other lines can come between the two: then it goes to the end
                    var order = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page).OrderBy(i => i.Row).ToList();
                    int at = order.FindIndex(i => i.Offset == added), old = order.FindIndex(i => i.CmosIndex == insteadOf.CmosIndex && i.CmosMask == insteadOf.CmosMask);
                    if (order.Skip(Math.Min(at, old) + 1).Take(Math.Abs(at - old) - 1).Any(i => (i.Flags & 8) == 0)) TweaksMenu.SetRow(sys, added, end, lang);
                }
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

        /// <summary>The choice for "CPU Multiplier" on an AMI setup page: six CMOS bits, of which the top one is the mark. The FIDs come from the texts of its options.</summary>
        public static MultiplierSmi.SetupChoice ChoiceAmi(AmiSetupItem item)
        {
            var bits = item.CmosBytes().ToList();
            if (bits.Count != 1 || !ValidMask(bits[0].Value) || item.Options.Count < 2 || item.Options.Count > 32)
                throw new InvalidOperationException("'" + Label + "' belongs to the multiplier patch. It needs a list of 2 to 32 options and six CMOS bits in a row in one byte (mask 3F, 7E or FC).");
            int mask = bits[0].Value, top = mask & ~(mask >> 1);
            var choice = new MultiplierSmi.SetupChoice { Index = bits[0].Key, Mask = mask ^ top, MarkIndex = bits[0].Key, Mark = top, First = AmiSumFirst, Check = AmiSumAt };
            item.Options.Select(Fid).ToArray().CopyTo(choice.Fids, 0);
            return choice;
        }

        private const int AmiSumFirst = 0x37, AmiSumAt = 0x3E;      // the bytes from 37h on are summed in 3Eh (high byte) and 3Fh

        /// <summary>The item the installed AMI patch reads: on its bits, or the only one with its label. Null when it is gone.</summary>
        public static AmiSetupItem FindAmi(AmiSetup setup, MultiplierSmi.SetupChoice choice)
        {
            var there = setup.Items.FirstOrDefault(i => { var bits = i.CmosBytes().ToList(); return bits.Count == 1 && bits[0].Key == choice.Index && bits[0].Value == (choice.Mask | choice.Mark); });
            if (there != null) return there;
            var named = setup.Items.Where(i => Clean(i.Name) == Label).ToList();
            return named.Count == 1 ? named[0] : null;
        }

        /// <summary>
        /// Adds "CPU Multiplier" (Auto) and the patch that reads it. It goes on the CPU page, or the one with the BIOS's own CPU settings, behind
        /// the group of lines that has the first of them.
        /// </summary>
        public static AmiSetupEdit AddAmi(AmiSetup setup, out AmiSetupPage page)
        {
            var settings = setup.Pages.Where(p => p.Lines.Any(l => l.Item != null)).ToList();
            Func<AmiSetupLine, bool> cpu = l => l.Item != null && l.Item.Name.TrimStart().StartsWith("CPU ");
            page = settings.FirstOrDefault(p => p.Title.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0) ?? settings.FirstOrDefault(p => p.Lines.Any(cpu)) ??
                settings.FirstOrDefault(p => p.Title.StartsWith("Advanced")) ?? settings.FirstOrDefault();
            if (page == null) throw new InvalidOperationException("No setup page can take the item.");
            AmiSetupLine behind = null;
            foreach (var line in page.Lines.SkipWhile(l => !cpu(l)).TakeWhile(l => l.Item != null)) behind = line;
            var own = setup.Items.FirstOrDefault(i => Clean(i.Name) == Label);
            if (own != null) throw new InvalidOperationException("Setup already has an item called '" + Label + "'. Rename or delete it first.");
            var bits = setup.FreeRuns(64).FirstOrDefault();
            if (bits == null) throw new InvalidOperationException("The item needs six free CMOS bits in one byte and there are none left. Delete another setting first.");
            var setting = new TweakSetting { Optimized = 0, FailSafe = 0 };
            setting.Item.Name = Label;
            setting.Item.Help = Help;
            setting.Item.CmosIndex = bits.Item1;
            setting.Item.CmosMask = bits.Item2;
            setting.Item.Options.Add("Auto");
            setting.Item.Options.AddRange(Multipliers);
            var edit = setup.AddSetting(page, behind, setting);
            var item = AmiSetup.Parse(edit.Slab, edit.Language).Items.Single(i => Clean(i.Name) == Label);
            edit.Slab = MultiplierSmi.ApplyAmi(edit.Slab, true, ChoiceAmi(item));
            edit.Changes.Add("the multiplier patch reads it at checkpoint 2Eh of the startup");
            return edit;
        }

        /// <summary>After an edit of the setup pages: the multiplier patch follows its item. When the item is gone, the plain patch stays.</summary>
        public static byte[] SyncAmi(byte[] slab, byte[] language, List<string> changes)
        {
            var info = MultiplierSmi.DetectAmi(slab, true);
            if (info.Setup == null || info.State != MultiplierSmi.State.Applied) return slab;
            var item = FindAmi(AmiSetup.Parse(slab, language), info.Setup);
            var choice = item == null ? null : ChoiceAmi(item);
            if (choice != null && choice.SameAs(info.Setup)) return slab;
            changes.Add(choice == null ? "the multiplier patch has no item in Setup any more, so nothing is set at startup"
                : string.Format("the multiplier patch now reads '{0}' at CMOS {1:X2}h / {2:X2}h", item.Name.Trim(), choice.Index, choice.Mask));
            return MultiplierSmi.ApplyAmi(slab, true, choice);
        }

        private static string Clean(string name) { return (name ?? "").Trim().TrimStart('\u2500', '-', '\u00C4', ' '); }
    }
}
