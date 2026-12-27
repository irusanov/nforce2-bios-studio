using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>Build both sides of a profile binding on a disposable image, then check the saved menu.</summary>
    public static class RomsipSelector
    {
        private static AwardModule Language(AwardBios bios) =>
            bios.Modules.FirstOrDefault(m => m.TypeId == 0x4029) ??
            bios.Modules.First(m => m.Name.EndsWith("_CODE.BIN", StringComparison.OrdinalIgnoreCase));

        private static SetupScreen Screen(AwardBios bios)
        {
            var ext = bios.Modules.FirstOrDefault(m => m.TypeId == 0x407F)?.GetData();
            return SetupScreen.Load(bios.SystemModule.GetData(), Language(bios).GetData(), ext,
                TweaksMenu.PageModuleOf(bios));
        }

        private static bool Overlaps(ScreenItem item, int index, int mask) =>
            !item.IsEntry && ((item.CmosIndex == index && (item.Mask & mask) != 0) ||
            (item.CmosIndex + 1 == index && ((item.Mask >> 8) & mask) != 0));

        // Use the same ownership test for the dropdown and for direct/manual bindings.
        public static List<ScreenItem> Candidates(AwardBios bios, SetupScreen screen)
        {
            var sys = bios.SystemModule.GetData();
            var lang = Language(bios).GetData();
            var state = TweaksMenu.Detect(sys, lang);
            var setup = AwardSetup.Parse(sys, lang);
            var controls = screen.Items.SelectMany(i => i.Controls()).ToList();
            var conflict = bios.ProfileConflicts();
            var result = new List<ScreenItem>();
            foreach (var item in controls)
            {
                if (item.IsEntry || item.NameIsCode || item.Invisible || (item.Flags & 4) != 0 ||
                    item.Options.Count == 0 || item.CmosIndex > 0xEF || AwardSetup.ReservedIndex(item.CmosIndex) ||
                    RomsipProfiles.MaskCapacity(item.Mask) == 0) continue;
                if (item.Offset >= 0)
                {
                    var record = setup.Items.FirstOrDefault(x => x.Offset == item.Offset);
                    if (record == null || state.StockRecords.Contains(item.Offset) ||
                        !state.IsSetting(record, true)) continue;
                }
                if (controls.Any(x => x != item && Overlaps(x, item.CmosIndex, item.Mask)) ||
                    conflict(item.CmosIndex, item.Mask)) continue;
                result.Add(item);
            }
            return result;
        }

        internal static void CheckBinding(AwardBios bios, int index, int mask, bool bound)
        {
            if (AwardSetup.An7SelectorConflict(bios.SystemModule.GetData(), index, mask))
                throw new InvalidOperationException("AN7 CMOS 47h/80h is reserved. Choose another selector bit.");
            var upper = index >= 0x80 ? UpperCmos.Detect(bios.SystemModule.GetData()) : null;
            if (AwardSetup.ReservedIndex(index) || (upper != null && upper.Native && index < upper.NativeFloor))
                throw new InvalidOperationException("This CMOS byte is reserved by the RTC or BIOS.");
            if (RomsipProfiles.MaskCapacity(mask) == 0)
                throw new InvalidOperationException("Pick consecutive bits in one CMOS byte.");
            if (bios.ProfileConflict(index, mask))
                throw new InvalidOperationException("The ROMSIP selector conflicts with Command Rate or register writes.");
            if (bound) Find(bios, index, mask, out _);
            else if (Screen(bios).Items.SelectMany(x => x.Controls()).Any(x => Overlaps(x, index, mask)))
                throw new InvalidOperationException("These CMOS bits already belong to a Setup item. Choose a dedicated selector or free bits.");
        }

        private static ScreenItem Find(AwardBios bios, int index, int mask, out ScreenItem launcher, bool optional = false)
        {
            var screen = Screen(bios);
            var item = Candidates(bios, screen).SingleOrDefault(i => i.CmosIndex == index && i.Mask == mask);
            if (optional && item == null) { launcher = null; return null; }
            if (item == null)
                throw new InvalidOperationException("Choose a dedicated custom selector with unique CMOS bits and no Command Rate hook or register writes.");
            launcher = screen.Items.FirstOrDefault(i => i.Extension != null && i.Controls().Contains(item));
            return item;
        }

        private static int DefaultValue(RomsipProfiles.Info old, IList<RomsipProfiles.Profile> profiles,
            int index, int mask, int value)
        {
            if (value <= 0 || !old.RequiresSelector || old.CmosIndex != index || old.CmosMask != mask ||
                value > old.Profiles.Count || profiles == null) return 0;
            for (int i = 0; i < profiles.Count; i++)
                if (profiles[i].OriginalValue == value) return i + 1;
            return 0;
        }

        private static int MapDependency(RomsipProfiles.Info old, IList<RomsipProfiles.Profile> profiles,
            int index, int mask, int value, LinkKind kind, string name)
        {
            if (value == 0) return 0;
            int mapped = DefaultValue(old, profiles, index, mask, value);
            if (mapped == 0)
                throw new InvalidOperationException($"Change the dependency of '{name}' before removing its profile.");
            if (kind == LinkKind.DisableWhenBelow || kind == LinkKind.DisableWhenAbove)
                foreach (var p in profiles.Where(p => p.OriginalValue > 0))
                {
                    int next = DefaultValue(old, profiles, index, mask, p.OriginalValue);
                    bool Below(int a, int b) => kind == LinkKind.DisableWhenBelow ? a < b : a > b;
                    if (Below(p.OriginalValue, value) != Below(next, mapped))
                        throw new InvalidOperationException($"This order changes the dependency range of '{name}'. Edit its rule first.");
                }
            return mapped;
        }

        internal static void SyncExtension(TweakSet set, RomsipProfiles.Info old,
            IList<RomsipProfiles.Profile> profiles, int index, int mask)
        {
            var row = set.Settings.Single(x => x.Item.CmosIndex == index && x.Item.CmosMask == mask);
            if (row.FailSafe.HasValue) row.FailSafe = DefaultValue(old, profiles, index, mask, row.FailSafe.Value);
            if (row.Optimized.HasValue) row.Optimized = DefaultValue(old, profiles, index, mask, row.Optimized.Value);
            // Dependencies store numeric option values. Keep them attached to the same profile.
            if (old.RequiresSelector && old.CmosIndex == index && old.CmosMask == mask)
            {
                foreach (var child in set.Settings.Where(x => x.DependsOn == row.Item.Name &&
                    (x.DependsOnPage ?? "") == row.ExtensionPage && x.DependsValue != 0))
                {
                    child.DependsValue = MapDependency(old, profiles, index, mask, child.DependsValue, child.DependsKind, child.Item.Name);
                }
            }
            row.Profiles.Clear();
            if (profiles != null) row.Profiles.AddRange(profiles.Select(p => p.Clone()));
            row.Item.Options.Clear();
            row.Item.Options.Add("Auto");
            if (profiles != null)
                row.Item.Options.AddRange(profiles.Select(p => RomsipProfiles.CleanLabel(p.Label)));
            row.HiddenOptions = null;
        }

        public static AwardBios Apply(AwardBios source, IList<RomsipProfiles.Profile> profiles,
            int index, int mask, byte[] template, List<string> log)
        {
            var old = source.RomsipProfilesInfo;
            bool removing = profiles == null;
            if (removing)
            {
                index = old.CmosIndex;
                mask = old.CmosMask;
                profiles = new List<RomsipProfiles.Profile>();
            }
            if (profiles.Count > RomsipProfiles.MaskCapacity(mask) || profiles.Count > RomsipProfiles.MaxProfiles)
                throw new InvalidOperationException("The selected CMOS field cannot hold all profiles.");

            var names = new List<string> { "Auto" };
            names.AddRange(profiles.Select(p => RomsipProfiles.CleanLabel(p.Label)));
            if (names.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("Each profile needs a label.");

            var error = RomsipProfiles.LabelError(names.Skip(1));
            if (error != null) throw new InvalidOperationException(error);

            // Unlink on a copy so a failed second binding never changes the open image.
            if (!removing && old.RequiresSelector && (old.CmosIndex != index || old.CmosMask != mask))
            {
                source = Apply(source, null, old.CmosIndex, old.CmosMask, template, log);
                old = source.RomsipProfilesInfo;
            }
            var previousSource = TweaksMenu.PageModuleSource;
            var previousUpper = UpperCmos.Current;
            var previousLayout = LayoutFormat.Current;
            try
            {
                var bios = AwardBios.Load(source.ProfileSnapshot());
                TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
                if (old.State == RomsipProfiles.HookState.Applied) log.AddRange(bios.RemoveRomsipProfiles());
                var selector = Find(bios, index, mask, out var launcher, removing);
                if (selector == null)
                {
                    log.Add("Removed the hooks and profiles. The previous selector could not be verified and was left unchanged.");
                    return AwardBios.Load(bios.Build(null));
                }
                int Map(int value) => DefaultValue(old, profiles, index, mask, value);

                if (launcher == null)
                {
                    var langModule = Language(bios);
                    var sys = bios.SystemModule.GetData();
                    var lang = langModule.GetData();
                    UpperCmos.Current = AwardSetup.Parse(sys, lang).Upper;
                    var tail = TweaksMenu.LiftExtension(sys, ref lang);
                    TweaksMenu.SetProfileOptions(sys, ref lang, selector.Offset, names, Map);
                    if (old.RequiresSelector && old.CmosIndex == index && old.CmosMask == mask)
                    {
                        var ext = bios.Modules.First(m => m.TypeId == 0x407F).GetData();
                        var links = LiveValues.Detect(sys, lang, ext).Links;
                        bool changed = false;
                        foreach (var link in links.Where(l => !l.Stock && l.Parent == selector.Offset))
                        {
                            int mapped = MapDependency(old, profiles, index, mask, link.Value, link.Kind, selector.Name);
                            changed |= mapped != link.Value;
                            link.Value = mapped;
                        }
                        if (changed) LiveValues.SetLinks(sys, ref lang, ext, links);
                    }
                    TweaksMenu.RestoreExtension(sys, ref lang, tail);
                    bios.ReplaceModule(bios.SystemModule, sys, null);
                    bios.ReplaceModule(langModule, lang, null);
                }
                else
                {
                    var set = TweakSet.ReadExtension(bios, launcher);
                    SyncExtension(set, old, profiles, index, mask);
                    // Apply below owns the profile installation during a selector edit.
                    foreach (var setting in set.Settings) setting.Profiles.Clear();
                    if (template == null) throw new InvalidOperationException("The extension option ROM template is missing from Library.");
                    var result = ExtensionLab.Validate(bios.Build(null), set, launcher.Page, template, 0);
                    if (result.Replaced) throw new InvalidOperationException("Updating the selector would replace another ISA ROM.");
                    bios = AwardBios.Load(result.Image);
                }

                if (!removing) log.AddRange(bios.SetRomsipProfiles(profiles, index, mask, true));
                bios = AwardBios.Load(bios.Build(null));
                var check = Find(bios, index, mask, out var newLauncher);
                if ((launcher == null) != (newLauncher == null) || check.Min != 0 || check.Max != names.Count - 1 ||
                    !check.Options.SequenceEqual(names) || check.Hidden.Any(x => x))
                    throw new InvalidOperationException("The saved ROMSIP selector did not match the profile list.");
                log.Add("Updated " + check.Name + " options: " + string.Join(", ", names));
                return bios;
            }
            finally
            {
                TweaksMenu.PageModuleSource = previousSource;
                UpperCmos.Current = previousUpper;
                LayoutFormat.Current = previousLayout;
            }
        }
    }
}
