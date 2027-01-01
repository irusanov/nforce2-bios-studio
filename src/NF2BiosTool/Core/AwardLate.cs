using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Late register writes without an ISA option ROM (LateHook). While editing, the late settings still live in table
    /// option ROM modules (NFT), so every editor keeps working unchanged; saving moves them into the system BIOS (the last
    /// POST task runs them) and leaves the ROMs out of the flash. Loading an image with the late hook brings the ROMs back
    /// as in-memory "carriers" with the same ISA slot and file name. Old images with a real table ROM migrate on save.
    /// </summary>
    public sealed partial class AwardBios
    {
        /// <summary>Table option ROM code the carriers are built with (the Library template); null = a minimal stand-in.</summary>
        public static byte[] TableRomTemplate { get; set; }

        /// <summary>Keep late settings in an ISA option ROM (the old way) instead of the late hook.</summary>
        public bool LateWritesAsOptionRom { get; set; }

        private List<AwardModule> lateCarriers = new List<AwardModule>();
        private string lateBaseline;
        private bool lateConverted;

        /// <summary>State of the late hook in the system module as stored (carriers' pending changes not included).</summary>
        public LateHook.Info LateHookInfo
        {
            get
            {
                if (SystemModule == null) return new LateHook.Info { Reason = "no system BIOS module" };
                var info = LateHook.Detect(SystemModule.GetData());
                if (info.State != LateHook.HookState.Unsupported && !CanSave)
                {
                    info.State = LateHook.HookState.Unsupported;
                    info.Reason = "the image cannot be saved (" + (LayoutError ?? "layout not supported") + ")";
                }
                return info;
            }
        }

        /// <summary>Whether this table ROM exists only in memory: saving writes its settings into the late hook.</summary>
        public bool IsLateCarrier(BiosModule module) => module is AwardModule m && lateCarriers.Contains(m);

        /// <summary>Whether saving will put the table ROMs' settings into the late hook (else they stay ISA ROMs).</summary>
        public bool UsesLateHook => !LateWritesAsOptionRom && LateHookInfo.State != LateHook.HookState.Unsupported;

        /// <summary>The register writes of all settings, late (table ROMs) and early (Early set), extension included.</summary>
        internal List<NftField> SettingWrites()
        {
            var fields = WriteSources.Select(m => m.GetData()).Where(NftRom.IsTableRom).SelectMany(d => NftRom.Parse(d).Fields).ToList();
            var early = EarlyHookInfo;
            if (early.State == EarlyHook.HookState.Applied)
                fields.AddRange(early.Fields.Select(f => { var c = f.Clone(); c.Early = true; return c; }));
            return fields;
        }

        /// <summary>
        /// What programs the custom settings at boot, for the BIOS patches page. The table ROMs of late settings are only in
        /// memory (IsLateCarrier), so a ROM is named only when the image really holds one.
        /// </summary>
        internal string DescribeSettingWrites()
        {
            var fields = SettingWrites().Where(f => f.Actions.Count > 0).ToList();
            int early = fields.Count(f => f.Early), late = fields.Count - early;
            string counts = early == 0 ? late + " late" : late == 0 ? early + " early" : early + " early and " + late + " late";
            var rom = IsaModules.FirstOrDefault(m => NftRom.IsTableRom(m.GetData())) ?? IsaModules.FirstOrDefault();
            if (rom == null)
                return "No option ROM in this image. " + (fields.Count == 0 ? "No setting needs code at boot yet."
                    : string.Format("The system BIOS programs {0} setting{1} itself ({2}).", fields.Count, fields.Count == 1 ? "" : "s", counts));
            string name = "In this image: " + rom.Name.TrimEnd('\0') + ".";
            if (!NftRom.IsTableRom(rom.GetData())) return name + " It is not a settings ROM of this tool.";
            return name + (fields.Count == 0 ? " No setting needs code at boot yet." : string.Format(" Settings with register writes: {0}.", counts));
        }

        // An editor table has a preferred fallback ID for round trips, never a reserved POST slot.
        private IEnumerable<AwardModule> PackedModules => Modules;
        private List<AwardModule> WriteSources => IsaModules.Concat(lateCarriers).OrderBy(m => m.TypeId).ToList();

        internal AwardModule AddWriteTable(byte[] data, string name, ushort preferred = 0)
        {
            if (!NftRom.IsTableRom(data)) throw new InvalidOperationException("Expected a register table.");
            CheckTableImport(data);
            CheckExtensionName(name, null);
            if (!IsaSlots.Contains(preferred)) preferred = ModuleTypes.IsaRom;
            var table = AwardModule.Create(name, preferred, 0, data);
            lateCarriers.Add(table);
            return table;
        }

        /// <summary>Takes out a table that AddWriteTable added and nothing uses.</summary>
        internal void RemoveWriteTable(AwardModule table) { lateCarriers.Remove(table); }

        private void LoadLateCarriers()
        {
            if (SystemModule == null) return;
            LateHook.Info info;
            try { info = LateHook.Detect(SystemModule.GetData()); }
            catch (Exception) { return; }
            if (info.State == LateHook.HookState.Applied)
            {
                foreach (var g in info.Groups)
                {
                    ushort slot = IsaSlots.Contains(g.Slot) ? g.Slot : ModuleTypes.IsaRom;
                    var carrier = AwardModule.Create(string.IsNullOrEmpty(g.Name) ? "NF2_OROM_TABLE.BIN" : g.Name, slot, 0,
                        CarrierRom(g.Fields, info.GuardFirst, info.GuardCheck));
                    lateCarriers.Add(carrier);
                }
            }
            lateBaseline = LateSignature();
        }

        /// <summary>A table option ROM holding these settings (code from TableRomTemplate).</summary>
        internal static byte[] CarrierRom(IEnumerable<NftField> fields, int guardFirst, int guardCheck)
        {
            NftRom rom = null;
            if (TableRomTemplate != null && NftRom.IsTableRom(TableRomTemplate))
            {
                try { rom = NftRom.Parse(TableRomTemplate); } catch (FormatException) { rom = null; }
            }
            if (rom == null || rom.Version < 2)
            {
                // 55AAh, 1 block, retf, the plain CMOS read the table code patches, then an empty v2 table
                rom = NftRom.Parse(new byte[] { 0x55, 0xAA, 0x01, 0xCB, 0x88, 0xD8, 0xE6, 0x70, 0xE4, 0x71, 0x20, 0xF8,
                    (byte)'$', (byte)'N', (byte)'F', (byte)'T', 2, 0, 0xFF });
            }
            rom.Fields.Clear();
            rom.Fields.AddRange(fields.Select(f => { var c = f.Clone(); c.Early = false; return c; }));
            rom.UpperFirst = guardFirst;
            rom.UpperCheck = guardCheck;
            return rom.Build();
        }

        private List<LateHook.Group> LateGroups(out List<AwardModule> tables, out int guardFirst, out int guardCheck)
        {
            tables = WriteSources.Where(m => NftRom.IsTableRom(m.GetData())).ToList();
            guardFirst = guardCheck = -1;
            var groups = new List<LateHook.Group>();
            foreach (var m in tables)
            {
                var rom = NftRom.Parse(m.GetData());
                if (guardFirst < 0 && rom.UpperFirst >= 0 && rom.RomFields.Any(f => f.NeedsUpper))
                {
                    guardFirst = rom.UpperFirst;
                    guardCheck = rom.UpperCheck;
                }
                groups.Add(new LateHook.Group { Slot = m.TypeId, Name = m.Name.TrimEnd('\0'), Fields = rom.RomFields.Select(f => f.Clone()).ToList() });
            }
            if (guardFirst < 0 && groups.Any(g => g.Fields.Any(f => f.NeedsUpper)) && SystemModule != null)
            {
                var bank = UpperCmos.Detect(SystemModule.GetData());
                if (bank.Applied) { guardFirst = bank.First; guardCheck = bank.Check; }
            }
            return groups;
        }

        private string LateSignature()
        {
            try
            {
                List<AwardModule> tables;
                int gf, gc;
                var groups = LateGroups(out tables, out gf, out gc);
                return string.Join("|", groups.Select(g => g.Slot.ToString("X4") + ":" + g.Name + ":" +
                    Convert.ToBase64String(EarlyHook.Serialize(g.Fields, true))));
            }
            catch (Exception) { return null; }
        }

        private bool LateChanged => lateBaseline != null && LateSignature() != lateBaseline;

        private static bool SameGroups(IList<LateHook.Group> a, IList<LateHook.Group> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Slot != b[i].Slot || a[i].Name != b[i].Name ||
                    !EarlyHook.Serialize(a[i].Fields, true).SequenceEqual(EarlyHook.Serialize(b[i].Fields, true))) return false;
            return true;
        }

        /// <summary>
        /// Leaves the ROMSIP profile hook's table settings as they are while an extension is taken off to be rebuilt.
        /// Otherwise the hook shrinks for that one step, the late hook moves into its room, and the settings no longer fit back.
        /// </summary>
        internal bool KeepRomsipOverrides { get; set; }

        /// <summary>
        /// The copy that is packed when the settings that change the ROMSIP table (stored with the early settings) differ from
        /// what the ROMSIP profile hook carries. Returns this when they match, or when no profiles are installed.
        /// </summary>
        private AwardBios PrepareRomsipOverrides(List<string> log)
        {
            if (SystemModule == null || KeepRomsipOverrides) return this;
            var early = EarlyHook.Detect(image);
            var list = early.State == EarlyHook.HookState.Applied ? RomsipProfiles.EncodeOverrides(early.Fields) : null;
            byte[] sys = SystemModule.GetData();
            var info = RomsipProfiles.Detect(sys, image);
            if (info.State == RomsipProfiles.HookState.Applied && info.Epox != null) return this;     // see PrepareRomsipEpox
            if (info.State != RomsipProfiles.HookState.Applied || info.Legacy)
            {
                if (list != null) log?.Add(info.State == RomsipProfiles.HookState.Unsupported && !info.InvalidHook ? RomsipOverridesImpossible + info.Reason + "." : RomsipOverridesIdle);
                return this;
            }
            if (!info.Shifted && RomsipProfiles.SameOverrides(info, list)) return this;
            if (info.Shifted) log?.Add("ROMSIP profiles: replaced the older hook code, which read the profile tables 7 bytes off on this board.");
            var ext = Modules.FirstOrDefault(m => m.TypeId == 0x407F);
            byte[] work = (byte[])image.Clone();
            var lines = RomsipProfiles.SetOverrides(sys, ext != null ? ext.GetData() : null, work, list);
            log?.AddRange(lines);
            var system = SystemModule;
            var rebuilt = system.WithData(sys, false);   // the selector stays, only the hook's settings change
            var copy = (AwardBios)MemberwiseClone();
            copy.image = work;
            copy.Modules = Modules.Select(m => m == system ? rebuilt : m).ToList();
            // Later packing steps compare against this copy: its hook is the one just written, not the one in the opened image.
            rebuilt.CheckHookOwner = copy.CheckCommandRateOwner;
            return copy;
        }

        internal const string RomsipOverridesImpossible = "Settings that change the ROMSIP table are in Setup but do nothing on this board: ";
        internal const string RomsipOverridesIdle = "Settings that change the ROMSIP table do nothing yet: they need the ROMSIP profile selector (ROMSIP tab, Profiles, Setup profiles).";

        /// <summary>
        /// The copy of this image that is actually packed: table ROMs left out and their settings in the late hook (or, with
        /// LateWritesAsOptionRom or no room, the ROMs kept and the hook taken off). Returns this when nothing changes.
        /// </summary>
        private AwardBios PrepareLate(List<string> log)
        {
            if (lateConverted || SystemModule == null) return this;
            byte[] sys = SystemModule.GetData();
            var info = LateHook.Detect(sys);
            List<AwardModule> tables;
            int gf, gc;
            var groups = LateGroups(out tables, out gf, out gc);
            // The same checks the ISA ROMs get when packed (upper CMOS bank, overlaps with the early hook and others)
            foreach (var m in tables) CheckTableImport(m.GetData());
            byte[] next = sys;
            var drop = new List<AwardModule>();
            if (!LateWritesAsOptionRom && info.State != LateHook.HookState.Unsupported && tables.Count > 0)
            {
                bool same = info.State == LateHook.HookState.Applied && (info.MetadataOnly || info.Relocated) && SameGroups(info.Groups, groups) &&
                    info.MetadataOnly == !groups.Any(g => g.Fields.Any(f => f.Actions.Count > 0)) &&
                    (!groups.Any(g => g.Fields.Any(f => f.NeedsUpper)) || (info.GuardFirst == gf && info.GuardCheck == gc));
                if (same) drop = tables;
                else
                {
                    var work = (byte[])sys.Clone();
                    try
                    {
                        var lines = LateHook.Apply(work, groups, gf, gc);
                        log?.AddRange(lines);
                        next = work;
                        drop = tables;
                    }
                    catch (LateHook.CapacityException ex)
                    {
                        log?.Add(ex.Message + " The settings stay in the ISA option ROM.");
                        next = (byte[])sys.Clone();
                        if (info.State == LateHook.HookState.Applied) LateHook.Remove(next);
                    }
                }
            }
            else if (info.State == LateHook.HookState.Applied)
            {
                next = (byte[])sys.Clone();
                var removed = LateHook.Remove(next);
                log?.AddRange(removed);
            }
            // A carrier reconstructed without the Library template has only a
            // RETF placeholder. It is editable, but must never become a real ROM.
            if (drop.Count == 0 && tables.Any(m => m.GetData()[3] == 0xCB))
                throw new InvalidOperationException("The ISA fallback requires the v2 table ROM template in Library/ROM. Restore it and reopen the BIOS.");
            bool sysChanged = !ReferenceEquals(next, sys) && !next.SequenceEqual(sys);
            if (drop.Count == 0 && !sysChanged && lateCarriers.Count == 0) return this;

            var copy = (AwardBios)MemberwiseClone();
            copy.lateConverted = true;
            copy.lateCarriers = new List<AwardModule>();
            var system = SystemModule;
            copy.Modules = Modules.Where(m => !drop.Contains(m)).Select(m => m == system && sysChanged ? m.WithData(next) : m).ToList();
            if (drop.Count == 0 && lateCarriers.Count > 0)
            {
                // Materialize only on the packing copy. Never replace an unrelated ROM.
                var free = IsaSlots.Except(IsaModules.Select(m => m.TypeId)).ToList();
                if (free.Count < lateCarriers.Count)
                    throw new InvalidOperationException("Not enough free ISA slots for the register-write fallback. No ROM was replaced.");
                foreach (var m in lateCarriers.OrderBy(m => m.TypeId))
                {
                    ushort id = free.Contains(m.TypeId) ? m.TypeId : free[0];
                    free.Remove(id);
                    copy.Modules.Add(AwardModule.Create(m.Name, id, 0, m.GetData()));
                    log?.Add($"Saved {m.Name} as an ISA option ROM in slot {id:X4}h.");
                }
            }
            if (drop.Count > 0 && log != null)
                log.Add(string.Format("Late register writes: {0} settings from {1} written by the system BIOS, no ISA option ROM",
                    groups.Sum(g => g.Fields.Count(f => f.Actions.Count > 0)), string.Join(", ", drop.Select(m => m.Name.TrimEnd('\0')))));
            return copy;
        }
    }
}
