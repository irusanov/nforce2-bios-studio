using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    public sealed partial class AwardBios
    {
        // Work only on a fresh parse. A failed removal, allocation or emulator
        // check must leave both the live image and the editor selection intact.
        public static ExtensionLab.Result MoveToExtension(byte[] image, int[] offsets, int host,
            string title, ExtensionLayout layout, string destination, byte[] template)
        {
            var page = TweaksMenu.SelectedPage;
            var source = TweaksMenu.PageModuleSource;
            var format = LayoutFormat.Current;
            var upper = UpperCmos.Current;
            try
            {
                var work = Load(image);
                TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(work);
                return work.MoveNative(offsets, host, title, layout, destination, template);
            }
            finally
            {
                TweaksMenu.PageModuleSource = source;
                TweaksMenu.SelectedPage = page;
                LayoutFormat.Current = format;
                UpperCmos.Current = upper;
            }
        }

        private ExtensionLab.Result MoveNative(int[] offsets, int host, string title,
            ExtensionLayout layout, string destination, byte[] template)
        {
            var lm = Modules.Single(m => m.TypeId == 0x4029);
            var ext = Modules.Single(m => m.TypeId == 0x407F).GetData();
            var sys = SystemModule.GetData().ToArray();
            var lang = lm.GetData().ToArray();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            UpperCmos.Current = AwardSetup.Parse(sys, lang).Upper;
            var screen = SetupScreen.Load(sys, lang, ext, TweaksMenu.PageModuleOf(this));
            var launch = screen.Items.SingleOrDefault(i => i.Extension != null);
            var set = launch == null ? new TweakSet { Name = title, Layout = layout } : TweakSet.ReadExtension(this, launch);
            if (launch != null) host = launch.Page;
            if (string.IsNullOrWhiteSpace(set.Name) || set.Name.Length > 30 || set.Name.Any(c => c < 32 || c > 126))
                throw new InvalidOperationException("Enter a menu label of 1–30 printable ASCII characters.");
            if (destination != "" && !set.ExtensionPages.Contains(destination))
                throw new InvalidOperationException("Select an existing extension page.");
            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            var setup = AwardSetup.Parse(sys, lang);
            var ids = new HashSet<int>(offsets);
            var selected = setup.Items.Where(i => ids.Contains(i.Offset)).OrderBy(i => i.Row).ToList();
            if (selected.Count == 0 || selected.Count != ids.Count || selected.Any(i => i.Page != selected[0].Page))
                throw new InvalidOperationException("Select custom settings from one native page.");
            int page = TweaksMenu.SelectedPage = selected[0].Page;
            var state = TweaksMenu.Detect(sys, lang);
            var live = LiveValues.Detect(sys, lang, ext);
            if (live.Unsupported != null) throw new InvalidOperationException(live.Unsupported);
            foreach (var item in selected)
            {
                bool label = TweaksMenu.IsLabelLine(sys, item.Offset) && item.SubPage == 0 &&
                    item.Offset >= state.RangeStart && item.Offset < state.RangeEnd && !live.Records.Contains(item.Offset);
                if (state.StockRecords.Contains(item.Offset) || (!state.IsSetting(item) && !label))
                    throw new InvalidOperationException(item.Name + " is not a movable custom setting or heading.");
                if (!label && setup.Items.Any(other => other != item && other.UsesCmos &&
                    other.CmosBytes().Any(c => c.Key == item.CmosIndex && (c.Value & item.CmosMask) != 0)))
                    throw new InvalidOperationException(item.Name + " shares CMOS bits with another setting.");
            }
            foreach (var link in LiveValues.AllLinks(sys, ext))
                foreach (int child in link.Children)
                    if (ids.Contains(child) != ids.Contains(link.Parent) || (link.Stock && ids.Contains(child)))
                    {
                        string Name(int id) => setup.Items.FirstOrDefault(i => i.Offset == id)?.Name ?? id.ToString("X4");
                        throw new InvalidOperationException(Name(child) + " depends on " + Name(link.Parent) +
                            ". Move the entire custom group together. Stock dependencies must stay native.");
                    }

            var table = NftRom.Parse(template);
            table.Fields.Clear();
            var early = EarlyHookInfo;
            if (early.State == EarlyHook.HookState.Applied)
                table.Fields.AddRange(early.Fields.Select(f => { var c = f.Clone(); c.Early = true; return c; }));
            var late = WriteSources.Where(m => !TweakSet.IsExtensionRom(m) && NftRom.IsTableRom(m.GetData()))
                .ToDictionary(m => m, m => NftRom.Parse(m.GetData()));
            foreach (var rom in late.Values) table.Fields.AddRange(rom.RomFields);
            var exported = TweakSet.FromImage(sys, lang, table, title, ext);
            var moved = new TweakSet();
            foreach (var item in selected)
            {
                if (!state.IsSetting(item))
                {
                    moved.Settings.Add(new TweakSetting { Item = new TweaksMenu.ItemDef { Name = item.Name },
                        BlankLineAbove = TweaksMenu.GetBlankLineAbove(sys, item.Offset) });
                    continue;
                }
                var row = exported.Settings.Single(x => x.Item.CmosIndex == item.CmosIndex && x.Item.CmosMask == item.CmosMask);
                row.ExtensionCurrent = row.CurrentInline.HasValue;
                if (row.Writes.Count != 0)
                    row.ExtensionWriteOrder = set.Settings.Count + table.Fields.FindIndex(f =>
                        f.CmosIndex == item.CmosIndex && f.CmosMask == item.CmosMask);
                row.DependsOnIndex = null;
                if (row.DependsOn != null) row.DependsOnPage = destination;
                moved.Settings.Add(row);
            }
            if (moved.Settings.All(x => x.IsLabelLine)) throw new InvalidOperationException("Include at least one setting.");
            moved.CaptureBindings(this);
            foreach (var row in moved.Settings)
            {
                row.ExtensionPage = destination;
                if (!row.IsLabelLine && set.Settings.Any(x => x.ExtensionPage == destination && x.Item.Name == row.Item.Name))
                    throw new InvalidOperationException("Duplicate extension setting " + row.Item.Name);
                set.Settings.Add(row);
            }
            bool Moving(NftField f) => moved.OwnsField(f.CmosIndex, f.CmosMask);
            foreach (var field in table.Fields.Where(Moving))
                if (moved.Settings.Count(x => x.Item.CmosIndex == field.CmosIndex && x.Item.CmosMask == field.CmosMask) != 1 ||
                    table.Fields.Count(other => other.CmosIndex == field.CmosIndex && (other.CmosMask & field.CmosMask) != 0) != 1)
                    throw new InvalidOperationException("Ambiguous register field ownership.");
            var cr = CommandRateHookInfo;
            bool moveCr = cr.State == CommandRateHook.HookState.Applied && moved.OwnsField(cr.CmosIndex, cr.CmosBit);
            if (moveCr)
            {
                if (!moved.Settings.Any(x => x.IsCommandRate && x.Item.CmosIndex == cr.CmosIndex && x.Item.CmosMask == cr.CmosBit))
                    throw new InvalidOperationException("Only a Command Rate setting with Auto/2T or 1T/2T can carry the hook.");
                SetCommandRateHook(false);
            }
            if (early.Fields.Any(Moving)) SetEarlyWrites(early.Fields.Where(f => !Moving(f)).ToList());
            foreach (var pair in late)
                if (pair.Value.Fields.RemoveAll(f => Moving(f)) > 0) pair.Key.SetData(pair.Value.Build());
            if (moved.Settings.Any(x => x.Profiles.Count > 0))
            {
                RomsipProfiles.Remove(sys, image.ToArray());
                RemoveRomsipProfiles();
            }
            var keep = live.Lines.Where(l => !ids.Contains(l.After)).ToList();
            var links = live.Links.Where(k => !ids.Contains(k.Parent)).ToList();
            if (keep.Count != live.Lines.Count || links.Count != live.Links.Count)
                LiveValues.Apply(sys, ref lang, ext, page, keep, links);
            var remaining = AwardSetup.Parse(sys, lang).Items;
            var records = selected.Select(i => remaining.Single(r => r.Page == page && r.NameWord == i.NameWord &&
                r.CmosIndex == i.CmosIndex && r.CmosMask == i.CmosMask)).OrderByDescending(i => i.Offset);
            foreach (var record in records) TweaksMenu.RemoveItem(sys, lang, ext, record.Offset);
            // the extension's entry may be on this page; it goes back below
            TweaksMenu.HeldPage = tail?.HostPage ?? 0;
            try { TweaksMenu.EnsureNotEmpty(sys, ref lang, page); }
            finally { TweaksMenu.HeldPage = 0; }
            TweaksMenu.RestoreExtension(sys, ref lang, tail);
            SystemModule.SetData(sys);
            lm.SetData(lang);
            var result = ExtensionLab.Validate(Build(null), set, host, template, 0);
            var candidate = Load(result.Image);
            if (moveCr)
            {
                candidate.SetCommandRateHook(true, cr.CmosIndex, cr.CmosBit);
                result.Image = candidate.Build(null);
                candidate = Load(result.Image);
            }
            var installed = SetupScreen.Load(candidate.SystemModule.GetData(), candidate.Modules.Single(m => m.TypeId == 0x4029).GetData(),
                ext, TweaksMenu.PageModuleOf(candidate)).Items.Single(i => i.Extension != null);
            var actual = TweakSet.ReadExtension(candidate, installed);
            foreach (var row in set.Settings.Where(x => !x.IsLabelLine))
            {
                var found = actual.Settings.SingleOrDefault(x => x.Item.CmosIndex == row.Item.CmosIndex && x.Item.CmosMask == row.Item.CmosMask);
                if (found == null || found.Item.Name != row.Item.Name || found.DependsOn != row.DependsOn ||
                    (row.DependsOn != null && (found.DependsKind != row.DependsKind || found.DependsValue != row.DependsValue)) ||
                    found.ExtensionCurrent != row.ExtensionCurrent || found.Writes.Count != row.Writes.Count ||
                    (row.Writes.Count != 0 && (found.Early != row.Early || found.Relative != row.Relative ||
                        !found.Lut.SequenceEqual(row.Lut) || !found.Writes.Zip(row.Writes, (a, b) =>
                            a.PciAddress == b.PciAddress && a.WriteMask == b.WriteMask && a.Multiplier == b.Multiplier).All(equal => equal))))
                    throw new InvalidOperationException("Could not preserve the mapping for " + row.Item.Name + ".");
            }
            return result;
        }
    }
}
