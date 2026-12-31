using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    public sealed partial class TweakSet
    {
        internal void CaptureBindings(AwardBios bios)
        {
            var info = bios.RomsipProfilesInfo;
            if (info.State != RomsipProfiles.HookState.Applied) return;
            var selector = Settings.SingleOrDefault(x => x.Item.CmosIndex == info.CmosIndex && x.Item.CmosMask == info.CmosMask);
            if (selector == null) return;
            selector.Profiles.AddRange(info.Profiles.Select(p => p.Clone()));
            CheckBindings();
        }

        internal void CheckBindings()
        {
            var bindings = Settings.Where(x => x.Profiles.Count != 0).ToList();
            if (bindings.Count == 0) return;
            if (bindings.Count != 1) throw new FormatException("Only one ROMSIP selector is allowed.");
            var s = bindings[0];
            var labels = s.Profiles.Select(p => p.Label).ToList();
            string error = RomsipProfiles.LabelError(labels);
            if (error != null) throw new FormatException(error);
            if (s.Writes.Count != 0 || s.IsLabelLine || s.Item.KeyInMax != 0 || s.HiddenOptions?.Any(h => h) == true ||
                !s.Item.Options.SequenceEqual(new[] { "Auto" }.Concat(labels)) ||
                s.Profiles.Count > RomsipProfiles.MaskCapacity(s.Item.CmosMask))
                throw new FormatException("The ROMSIP selector must list Auto followed by the profiles, with enough CMOS bits and no register writes.");
        }

        // An existing AN7 import may own the now-reserved bit. Only migrate
        // that binding when the incoming selector carries the same profiles.
        internal bool MigratesAn7Selector(AwardBios bios)
        {
            var next = Settings.SingleOrDefault(x => x.Profiles.Count != 0);
            if (next == null || next.Item.CmosIndex != 0xB4 || next.Item.CmosMask != 1) return false;
            var old = bios.RomsipProfilesInfo;
            return old.State == RomsipProfiles.HookState.Applied && old.RequiresSelector &&
                AwardSetup.An7SelectorConflict(bios.SystemModule.GetData(), old.CmosIndex, old.CmosMask) &&
                old.CmosMask == 0x80 && old.Profiles.Count == next.Profiles.Count &&
                old.Profiles.Zip(next.Profiles, (a,b) => a.Label == b.Label && a.Table.SequenceEqual(b.Table)).All(x => x);
        }

        internal void RestoreProfiles(AwardBios bios, List<string> log)
        {
            CheckBindings();
            var selector = Settings.SingleOrDefault(x => x.Profiles.Count != 0);
            if (selector == null) return;
            var old = bios.RomsipProfilesInfo;
            var field = selector.Item;
            if (old.State == RomsipProfiles.HookState.Applied)
            {
                if ((old.CmosIndex != field.CmosIndex || old.CmosMask != field.CmosMask) && !MigratesAn7Selector(bios))
                    throw new InvalidOperationException("Another ROMSIP selector is already bound. Remove its profiles before importing this set.");
                if (old.RequiresSelector && old.CmosIndex == field.CmosIndex && old.CmosMask == field.CmosMask && old.Profiles.Count == selector.Profiles.Count &&
                    old.Profiles.Zip(selector.Profiles, (a,b) => a.Label == b.Label && a.Table.SequenceEqual(b.Table)).All(same => same))
                    return;
                log.AddRange(bios.RemoveRomsipProfiles());
            }
            log.AddRange(bios.SetRomsipProfiles(selector.Profiles, field.CmosIndex, field.CmosMask, true));
        }

        internal const string NoReadout = "Settings imported without their current value, which only Setup extension pages can show: ";

        internal void RestoreDisplays(byte[] sys, ref byte[] lang, byte[] ext, NftRom rom, int crIndex, int crBit, List<string> log)
        {
            var requested = Settings.Where(s => s.CurrentInline.HasValue || s.ExtensionCurrent).ToList();
            if (requested.Count == 0) return;
            var info = LiveValues.Detect(sys, lang, ext);
            if (info.Unsupported != null) throw new InvalidOperationException(info.Unsupported);
            var menu = TweaksMenu.Detect(sys, lang);
            var items = AwardSetup.Parse(sys, lang).Items.Where(i => menu.IsSetting(i)).ToList();
            var candidates = LiveValues.Suggest(sys, lang, rom, crIndex, crBit);
            var lines = info.Lines.ToList();
            var omitted=new List<string>();
            var unreadable=new List<string>();   // bits of the loaded ROMSIP table that no register reports: only an extension page reads the table
            int remaining=LiveValues.RemainingHandlers(sys,info,out var local);
            foreach (var s in requested)
            {
                var item = items.Single(i => i.CmosIndex == s.Item.CmosIndex && i.CmosMask == s.Item.CmosMask);
                var line = candidates.SingleOrDefault(l => l.After == item.Offset);
                if (line == null)
                {
                    if (s.Writes.Count != 0) unreadable.Add(s.Item.Name);
                    else log.Add("Skipped current value for " + s.Item.Name + " because its hook is not installed.");
                    continue;
                }
                line.Inline = (s.CurrentInline ?? true) && s.Item.Name.TrimEnd().Length <= LiveValues.InlineRoom(line);
                if (lines.Any(l => l.After == line.After && l.Inline == line.Inline)) continue;
                // Keep installed readouts and dependencies first. A local inline
                // handler chains the previous handler without consuming a pair.
                if (!lines.Any(l=>l.After==line.After) && !(line.Inline && local.Contains(line.After)))
                {
                    if (remaining<=0) { omitted.Add(s.Item.Name); continue; }
                    remaining--;
                }
                lines.RemoveAll(l => l.After == line.After);
                lines.Add(line);
            }
            if (omitted.Count!=0)
                log.Add("Current Values limit reached. Settings imported without readouts for " + string.Join(", ",omitted) + ".");
            if (unreadable.Count!=0)
                log.Add(NoReadout + string.Join(", ",unreadable) + ".");
            if (!lines.SequenceEqual(info.Lines))
                log.AddRange(LiveValues.Apply(sys, ref lang, ext, menu.Page, lines));
        }
    }

    public sealed partial class AwardBios
    {
        public TweakSet ExportTweaks(string name, NftRom rom)
        {
            var set = TweakSet.FromImage(SystemModule.GetData(), Modules.First(m => m.TypeId == 0x4029).GetData(),
                rom, name, Modules.FirstOrDefault(m => m.TypeId == 0x407F)?.GetData(), true);
            set.CaptureBindings(this);
            return set;
        }

        /// <summary>
        /// The writes of the settings on the BIOS's own pages (option ROM tables and early hook) as one table, for reading only.
        /// The Setup extension's ROM is left out: it holds the extension's settings.
        /// </summary>
        public NftRom PageWrites(byte[] template)
        {
            var table = NftRom.Parse(template);
            table.Fields.Clear();
            foreach (var m in WriteSources.Where(m => !TweakSet.IsExtensionRom(m) && NftRom.IsTableRom(m.GetData())))
                table.Fields.AddRange(NftRom.Parse(m.GetData()).RomFields);
            var early = EarlyHookInfo;
            if (early.State == EarlyHook.HookState.Applied)
                table.Fields.AddRange(early.Fields.Select(f => { var c = f.Clone(); c.Early = true; return c; }));
            return table;
        }

        // Stage every affected module and the raw hook bank. Do not expose a half-imported
        // selector or write table when the destination lacks space or a required routine.
        public List<string> CommitTweaks(TweakSet set, byte[] sys, byte[] lang, byte[] ext, NftRom rom, bool relocate = false)
        {
            var log = new List<string>();
            var work = (AwardBios)MemberwiseClone();
            work.image = (byte[])image.Clone();
            work.Modules = Modules.ToList();
            work.lateCarriers = lateCarriers.ToList();
            var cr = CommandRateHookInfo;
            int index = cr.State == CommandRateHook.HookState.Applied ? cr.CmosIndex : -1;
            LiveValues.Synchronize(SystemModule.GetData(), sys, ref lang, ext, rom, index, cr.CmosBit);
            set.RestoreDisplays(sys, ref lang, ext, rom, index, cr.CmosBit, log);
            if (set.MigratesAn7Selector(this))
            {
                var selector = set.Settings.Single(x => x.Profiles.Count != 0);
                var original = SystemModule.GetData();
                var owner = AwardSetup.Parse(original, Modules.First(m => m.TypeId == 0x4029).GetData())
                    .Items.SingleOrDefault(i => i.CmosIndex == 0x47 && i.CmosMask == 0x80);
                if (owner == null || owner.Name.Trim() != selector.Item.Name ||
                    AwardSetup.Parse(sys, lang).Items.Any(i => i.CmosIndex == 0x47 && (i.CmosMask & 0x80) != 0))
                    throw new InvalidOperationException("Remove the old ROMSIP binding before changing its owner.");
                // Detach on private copies. Preserve the normal checks on all other owners.
                work.Modules[Modules.IndexOf(SystemModule)] = SystemModule.WithData(original);
                work.SystemModule.CheckHookOwner = work.CheckCommandRateOwner;
                log.AddRange(work.RemoveRomsipProfiles());
                sys = (byte[])sys.Clone();
                RomsipProfiles.Remove(sys, (byte[])image.Clone());
            }
            work.CheckCommandRateOwner(sys);
            // before the check below: a table without upper settings so far doesn't know the range yet
            var bank = UpperCmos.Detect(sys);
            rom.UpperFirst = bank.Applied ? bank.First : -1;
            rom.UpperCheck = bank.Applied ? bank.Check : -1;
            log.AddRange(work.SyncEarlyWrites(rom, sys));
            void Stage(AwardModule m, byte[] bytes)
            {
                var list = work.lateCarriers.Contains(m) ? work.lateCarriers : work.Modules;
                list[list.IndexOf(m)] = m.WithData(bytes);
            }
            Stage(work.SystemModule, sys);
            work.SystemModule.CheckHookOwner = work.CheckCommandRateOwner;
            Stage(Modules.First(m => m.TypeId == 0x4029), lang);
            if (relocate) Stage(Modules.First(m => m.TypeId == 0x407F), ext);
            var data = rom.Build();
            var existing = (AwardModule)FindLegacyRomModule();
            if (existing != null && NftRom.IsTableRom(existing.GetData())) Stage(existing, data);
            else work.AddWriteTable(data, "NF2_OROM_TABLE.BIN");
            set.RestoreProfiles(work, log);
            if (!SkipExtensionRom) work.BuildForSave(new List<string>());
            image = work.image;
            hookModified = work.hookModified;
            Modules = work.Modules;
            lateCarriers = work.lateCarriers;
            SystemModule.CheckHookOwner = CheckCommandRateOwner;
            ParseRomsip();
            return log;
        }
    }
}
