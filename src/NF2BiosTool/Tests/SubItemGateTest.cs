#if SUBITEM_GATE_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NF2BiosTool.Core;

// Sub-item gates: a field whose parent disables it keeps its CMOS value, but its registers are not written.
// Usage: SubItemGateTest.exe <NF7 v2.0 $NFT template ROM> <NF7D_27.BIN>
static class SubItemGateTest
{
    static int failures;
    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "Passed - " : "FAILED - ") + what);
        if (!ok) failures++;
    }

    static NftField Field(int idx, int mask, uint addr, uint wmask, uint mult, params NftGate[] gates)
    {
        var f = new NftField { CmosIndex = (byte)idx, CmosMask = (byte)mask };
        f.Actions.Add(new NftAction { PciAddress = addr, WriteMask = wmask, Multiplier = mult });
        f.Gates.AddRange(gates);
        return f;
    }

    static List<NftField> SampleFields(bool upper)
    {
        var list = new List<NftField>
        {
            Field(0x6A, 0x0F, 0x80000190u, 0x0000001F, 1),                                                           // ungated
            Field(0x6A, 0xF0, 0x80000190u, 0x00001F00, 0x100, new NftGate { ParentIndex = 0x6B, ParentMask = 0x03, Kind = LinkKind.EnableWhenEqual, Value = 2 }),
            Field(0x6C, 0x1F, 0x80000160u, 0x0000FFFF, 1, new NftGate { ParentIndex = 0x6B, ParentMask = 0x0C, Kind = LinkKind.DisableWhenEqual, Value = 0 }),
            Field(0x6D, 0x0F, 0x80000464u, 0x00FF00FF, 0x00110011, new NftGate { ParentIndex = 0x6E, ParentMask = 0x01F0, Kind = LinkKind.DisableWhenBelow, Value = 3 },
                                                                      new NftGate { ParentIndex = 0x6B, ParentMask = 0x03, Kind = LinkKind.EnableWhenEqual, Value = 1 }),
            Field(0x6D, 0xF0, 0x80000468u, 0xFF00FF00, 0x11001100, new NftGate { ParentIndex = 0x6F, ParentMask = 0xE0, Kind = LinkKind.DisableWhenAbove, Value = 4 }),
        };
        if (upper)
        {
            list.Add(Field(0x92, 0x0F, 0x8000047Cu, 0x00FF00FF, 0x00110011, new NftGate { ParentIndex = 0x6B, ParentMask = 0x03, Kind = LinkKind.EnableWhenEqual, Value = 3 }));
            list.Add(Field(0x72, 0x0F, 0x80000464u, 0x0000000F, 1, new NftGate { ParentIndex = 0x94, ParentMask = 1, Kind = LinkKind.EnableWhenEqual, Value = 0 }));
            list.Add(Field(0x6F, 0x0F, 0x80000460u, 0x00FF00FF, 0x00110011, new NftGate { ParentIndex = 0x93, ParentMask = 0x07, Kind = LinkKind.EnableWhenEqual, Value = 5 }));
        }
        return list;
    }

    static void RomTests(byte[] template)
    {
        foreach (bool upper in new[] { false, true })
        {
            var rom = NftRom.Parse(template);
            rom.Fields.Clear();
            rom.Fields.AddRange(SampleFields(upper));
            if (upper) { rom.UpperFirst = 0x90; rom.UpperCheck = 0xA0; }
            byte[] built = rom.Build();
            var back = NftRom.Parse(built);
            Check(back.Fields.Count == rom.Fields.Count && back.Fields.Zip(rom.Fields, (a, b) => NftGate.SameList(a.Gates, b.Gates)).All(x => x),
                "ROM gates survive parsing" + (upper ? " (with upper CMOS)" : ""));
            Check(back.Build().SequenceEqual(built), "ROM rebuilds byte for byte" + (upper ? " (with upper CMOS)" : ""));
            Check(back.UpperFirst == (upper ? 0x90 : -1), "upper bank range kept next to the gates");
            var plain = NftRom.Parse(built);
            foreach (var f in plain.Fields) f.Gates.Clear();
            byte[] ungated = plain.Build();
            Check(NftRom.Parse(ungated).Code.Skip(3).SequenceEqual(NftRom.Parse(template).Code.Skip(3)) &&
                  (upper || ungated.Skip(3).Take(plain.Code.Length - 3).SequenceEqual(template.Skip(3).Take(plain.Code.Length - 3))),
                "removing the gates restores the template code" + (upper ? " (with upper CMOS)" : ""));

            var rnd = new Random(5);
            int cases = 0, bad = 0, gatedOff = 0;
            string first = null;
            for (int t = 0; t < 3000; t++)
            {
                var cmos = new byte[256];
                rnd.NextBytes(cmos);
                foreach (var f in rom.Fields) if (rnd.Next(5) == 0) cmos[f.CmosIndex] = 0;
                foreach (var g in rom.Fields.SelectMany(f => f.Gates))
                {
                    if (rnd.Next(2) == 0) continue;
                    int sh = 0; while ((g.ParentMask >> sh & 1) == 0) sh++;
                    int raw = (cmos[g.ParentIndex] | cmos[g.ParentIndex + 1] << 8) & ~g.ParentMask | (Math.Max(0, g.Value + rnd.Next(3) - 1) << sh) & g.ParentMask;
                    cmos[g.ParentIndex] = (byte)raw; cmos[g.ParentIndex + 1] = (byte)(raw >> 8);
                }
                if (upper && rnd.Next(4) != 0) UpperCmos.SetChecksum(cmos, 0x90, 0xA0);
                var emu = new OptionRomEmulator(new EmuOptions { Cmos = cmos, LogPortIo = false, MaxInstructions = 2000000 });
                var expected = new Dictionary<uint, uint>();
                foreach (var d in emu.PciDevices)
                    for (int reg = 0; reg < 256; reg += 4) expected[NftAction.MakeAddress(d.Bus, d.Dev, d.Fn, reg)] = d.ReadDword(reg);
                var addrs = new List<uint>();
                // the ROM works through its table in order (the early stub puts upper fields last)
                foreach (var f in rom.Fields) EarlyHook.Model(new[] { f }, i => cmos[i], expected, addrs, upper ? 0x90 : -1, upper ? 0xA0 : -1);
                gatedOff += rom.Fields.Count(f => (cmos[f.CmosIndex] & f.CmosMask) != 0 && !NftGate.AllAllow(f.Gates, i => cmos[i]));
                emu.Run(built);
                string why = null;
                if (emu.Status != EmuStatus.Returned) why = "status " + emu.Status + " " + emu.Message;
                else if (emu.PciWrites.Count != addrs.Count) why = string.Format("{0} writes, expected {1}", emu.PciWrites.Count, addrs.Count);
                else
                    for (int i = 0; i < addrs.Count && why == null; i++)
                    {
                        var w = emu.PciWrites[i];
                        uint a = NftAction.MakeAddress(w.Device.Bus, w.Device.Dev, w.Device.Fn, w.Reg);
                        if (a != addrs[i]) why = "write " + i + " to the wrong register";
                    }
                if (why == null)
                    foreach (var d in emu.PciDevices)
                        for (int reg = 0; reg < 256 && why == null; reg += 4)
                            if (d.ReadDword(reg) != expected[NftAction.MakeAddress(d.Bus, d.Dev, d.Fn, reg)]) why = "final value differs at " + d.Address + " " + reg.ToString("X2");
                cases++;
                if (why != null) { bad++; first = first ?? why; }
            }
            Check(bad == 0, string.Format("option ROM emulated{0}: {1} cases, {2} gated-off fields, {3} failures{4}", upper ? " with upper CMOS" : "", cases, gatedOff, bad, first == null ? "" : " (" + first + ")"));
        }
    }

    static void EarlyTests(byte[] image)
    {
        var img = (byte[])image.Clone();
        var info = EarlyHook.Detect(img);
        Check(info.State == EarlyHook.HookState.Ready, "early hook spots found (" + info.State + " " + info.Reason + ")");
        if (info.State != EarlyHook.HookState.Ready) return;
        var fields = SampleFields(false);
        var log = new List<string>();
        try
        {
            log.AddRange(EarlyHook.Apply(img, fields));
            Check(true, "early hook with gates applied and emulator-checked: " + string.Join(" | ", log.Where(l => l.Contains("check"))));
        }
        catch (Exception ex) { Check(false, "early hook apply: " + ex.Message); return; }
        var back = EarlyHook.Detect(img);
        Check(back.State == EarlyHook.HookState.Applied && back.Fields.Count == fields.Count &&
              back.Fields.Zip(fields, (a, b) => NftGate.SameList(a.Gates, b.Gates)).All(x => x), "early hook gates read back");
        var removed = (byte[])img.Clone();
        EarlyHook.Remove(removed);
        Check(removed.SequenceEqual(image), "early hook removal restores the image");
        var guarded = (byte[])image.Clone();
        var lower = SampleFields(true).Where(f => f.CmosIndex < 0x80 && f.HasUpperParent).ToList();
        EarlyHook.Apply(guarded, lower, 0, 0x90, 0xA0);
        var withParents = EarlyHook.Detect(guarded);
        Check(withParents.State == EarlyHook.HookState.Applied && withParents.GuardFirst == 0x90 &&
            withParents.GuardCheck == 0xA0 && withParents.Fields.Count == 2 &&
            withParents.Sites.All(s => !s.UnguardedParents), "lower fields with upper parents are checksum guarded on both paths");
        EarlyHook.Remove(guarded);
        Check(guarded.SequenceEqual(image), "removing parent guards restores both boot paths");

        // ungated fields still produce the old stub (no gate flag)
        var plain = (byte[])image.Clone();
        var noGates = fields.Select(f => { var c = f.Clone(); c.Gates.Clear(); return c; }).ToList();
        EarlyHook.Apply(plain, noGates);
        var pi = EarlyHook.Detect(plain);
        int f000 = pi.Sites.First(s => s.Offset >= 0x70000).Stub;
        // shared layout: "$NFF", version, flags (40h = gates)
        int sig = Enumerable.Range(f000, 0x2000).First(i => plain[i] == '$' && plain[i + 1] == 'N' && plain[i + 2] == 'F' && plain[i + 3] == 'F');
        Check(plain[sig + 4] == (pi.Sites.All(s => s.AtEnd) ? 2 : 1) && (plain[sig + 5] & 0x40) == 0, "ungated early hook has no gate flag");
    }

    static void PlanTests(byte[] image)
    {
        var bios = AwardBios.Load(image);
        var sys = bios.SystemModule.GetData();
        var lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        var items = AwardSetup.Parse(sys, lang).Items;
        var links = LiveValues.AllLinks(sys, ext);
        var plan = SubItemGates.Read(sys, lang, ext);
        int tested = 0, ok = 0;
        foreach (var k in links)
        {
            var parent = items.FirstOrDefault(i => i.Offset == k.Parent);
            if (parent == null || !parent.UsesCmos || (parent.Flags & 4) != 0) continue;
            foreach (int c in k.Children)
            {
                var child = items.FirstOrDefault(i => i.Offset == c);
                if (child == null || !child.UsesCmos) continue;
                var shared = items.Where(i => i.UsesCmos && i.CmosBytes().Any(b => child.CmosBytes().Any(x => x.Key == b.Key && (x.Value & b.Value) != 0)));
                if (shared.Any(i => !links.Any(l => l.Children.Contains(i.Offset)))) continue;
                var cb = child.CmosBytes().First();
                var g = plan.For(cb.Key, cb.Value);
                tested++;
                if (g.Any(x => x.ParentIndex == parent.CmosIndex && x.ParentMask == parent.CmosMask && x.Kind == k.Kind && x.Value == k.Value)) ok++;
                else Console.WriteLine("  child {0} '{1}' got {2}", c.ToString("X4"), child.Name, string.Join(", ", g));
            }
        }
        Check(tested > 0 && ok == tested, string.Format("stock parent/child links become gates ({0}/{1} children)", ok, tested));
        // a field nobody links stays ungated
        var free = items.First(i => i.UsesCmos && i.CmosIndex < 0x80 && !links.Any(l => l.Children.Contains(i.Offset)) && !links.Any(l => l.Parent == i.Offset));
        var fb = free.CmosBytes().First();
        Check(plan.For(fb.Key, fb.Value).Count == 0, "an independent item stays ungated (" + free.Name.Trim() + ")");

        // Save path: a table ROM gets gates from the links, nothing changes when it already has them
        var template = NftRom.Parse(File.ReadAllBytes(romPath));
        template.Fields.Clear();
        var child0 = items.First(i => links.Any(l => l.Children.Contains(i.Offset)) && i.UsesCmos && i.CmosIndex < 0x80 && i.CmosMask > 0 && i.CmosMask < 0x100 &&
            NftRom.IsContiguous(i.CmosMask) && plan.For(i.CmosIndex, i.CmosMask).Count > 0);
        template.Fields.Add(Field(child0.CmosIndex, child0.CmosMask, 0x80000190u, 0x1F, 1));
        bios.InsertLegacyRom(template.Build(), "NF2_OROM_TABLE.BIN");
        var unchanged = bios.Build(null);
        var preview = bios.BuildForSave(null);
        Check(bios.Build(null).SequenceEqual(unchanged) && !preview.SequenceEqual(unchanged),
            "cancelling a gated save leaves the open image untouched");
        var l1 = bios.SyncSubItemGates();
        Check(bios.Build(null).SequenceEqual(preview), "save copy contains exactly the synchronized gates");
        var after = NftRom.Parse(bios.FindLegacyRomModule().GetData());
        Check(after.Fields[0].Gates.Count > 0 && l1.Count == 1, "save sync gates the ROM field of '" + child0.Name.Trim() + "': " + string.Join(", ", after.Fields[0].Gates));
        Check(bios.SyncSubItemGates().Count == 0, "second sync changes nothing");
        var saved = AwardBios.Load(bios.Build(null));
        Check(NftRom.Parse(saved.FindLegacyRomModule().GetData()).Fields[0].Gates.Count == after.Fields[0].Gates.Count, "gates survive save and reload");
    }

    static string romPath;

    // An image built by the extension lab from Tests/SubItemGates.nf2tweaks (first byte of the lab's result file dropped).
    static void ExtensionImageTests(byte[] image)
    {
        var bios = AwardBios.Load(image);
        var sys = bios.SystemModule.GetData();
        var lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        var launch = SetupScreen.Load(sys, lang, ext, TweaksMenu.PageModuleOf(bios)).Items.Single(i => i.Extension != null);
        var set = TweakSet.ReadExtension(bios, launch);
        Func<string, TweakSetting> S = n => set.Settings.Single(x => x.Item.Name == n);
        Check(S("tRC").DependsOn == "Memory Tweaks" && S("tRC").DependsKind == LinkKind.EnableWhenEqual && S("tRC").DependsValue == 1 &&
              S("tRFC").DependsOn == "Advanced" && S("Early knob").DependsKind == LinkKind.DisableWhenEqual && S("Independent").DependsOn == null,
              "extension dependencies read back from the descriptors");
        Check(TweakSet.FromXml(set.ToXml()).Settings.Select(x => x.DependsOn + "|" + x.DependsOnPage + "|" + x.DependsKind + "|" + x.DependsValue)
              .SequenceEqual(set.Settings.Select(x => x.DependsOn + "|" + x.DependsOnPage + "|" + x.DependsKind + "|" + x.DependsValue)), "dependencies survive the set's XML");
        var rom = NftRom.Parse(bios.ExtensionRom.GetData());
        Func<string, NftField> FieldOf = n => rom.Fields.Single(f => f.CmosIndex == S(n).Item.CmosIndex && f.CmosMask == S(n).Item.CmosMask);
        var mt = S("Memory Tweaks").Item; var adv = S("Advanced").Item;
        Check(FieldOf("tRC").Gates.Count == 1 && FieldOf("tRC").Gates[0].ParentIndex == mt.CmosIndex && FieldOf("tRC").Gates[0].ParentMask == mt.CmosMask,
              "tRC's ROM writes wait for Memory Tweaks = Manual: " + string.Join(", ", FieldOf("tRC").Gates));
        Check(FieldOf("tRFC").Gates.Count == 2 && FieldOf("tRFC").Gates.Any(g => g.ParentIndex == adv.CmosIndex && g.ParentMask == adv.CmosMask),
              "tRFC needs Advanced and (through it) Memory Tweaks: " + string.Join(", ", FieldOf("tRFC").Gates));
        Check(FieldOf("Independent").Gates.Count == 0, "an independent setting stays ungated");
        var hook = bios.EarlyHookInfo;
        Check(hook.State == EarlyHook.HookState.Applied && hook.Fields.Single().Gates.Count == 1 && hook.Fields.Single().Gates[0].Kind == LinkKind.DisableWhenEqual,
              "the early setting skips its writes while Memory Tweaks = Auto");
        Check(bios.SyncSubItemGates().Count == 0, "save sync leaves a built extension unchanged");
        var log = new List<string>();
        Check(EarlyHook.Check(image, hook.Sites, hook.Fields, log, hook.GuardFirst, hook.GuardCheck) == null, "early stub emulated: " + log.Last());
        var rnd = new Random(9);
        int bad = 0, gated = 0;
        for (int t = 0; t < 2000; t++)
        {
            var cmos = new byte[256];
            rnd.NextBytes(cmos);
            var emu = new OptionRomEmulator(new EmuOptions { Cmos = cmos, LogPortIo = false });
            var expected = new Dictionary<uint, uint>();
            foreach (var d in emu.PciDevices) for (int reg = 0; reg < 256; reg += 4) expected[NftAction.MakeAddress(d.Bus, d.Dev, d.Fn, reg)] = d.ReadDword(reg);
            var addrs = new List<uint>();
            foreach (var f in rom.Fields) EarlyHook.Model(new[] { f }, i => cmos[i], expected, addrs);
            gated += rom.Fields.Count(f => (cmos[f.CmosIndex] & f.CmosMask) != 0 && !NftGate.AllAllow(f.Gates, i => cmos[i]));
            emu.Run(bios.ExtensionRom.GetData());
            if (emu.Status != EmuStatus.Returned || emu.PciWrites.Count != addrs.Count) { bad++; continue; }
            foreach (var d in emu.PciDevices) for (int reg = 0; reg < 256; reg += 4) if (d.ReadDword(reg) != expected[NftAction.MakeAddress(d.Bus, d.Dev, d.Fn, reg)]) { bad++; reg = 256; }
        }
        Check(bad == 0, string.Format("extension option ROM emulated: 2000 cases, {0} gated-off fields, {1} failures", gated, bad));
    }

    static int Main(string[] args)
    {
        romPath = args[0];
        RomTests(File.ReadAllBytes(args[0]));
        var image = File.ReadAllBytes(args[1]);
        EarlyTests(image);
        PlanTests(image);
        if (args.Length > 2) ExtensionImageTests(File.ReadAllBytes(args[2]).Skip(1).ToArray());
        Console.WriteLine(failures == 0 ? "All sub-item gate tests passed" : failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }
}
#endif
