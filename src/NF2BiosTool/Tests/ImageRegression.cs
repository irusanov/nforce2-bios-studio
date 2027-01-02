#if IMAGE_REGRESSION
// Compile Core/*.cs and this file as a console application with IMAGE_REGRESSION.
// Arguments in order: NF7D_27.BIN, Library/BPL, B72c, ASUS, B72, populated Delta2 B72,
// then optional Award images without relocation space. All mutations stay in memory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NF2BiosTool.Core;

static class ImageRegression
{
    const int Global = 0x6FFFE;
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
        Console.WriteLine("Passed - " + description);
    }

    /// <summary>Same bytes, or the same modules (names, types, contents) and the same bytes outside the module area.</summary>
    static bool SameContent(byte[] a, byte[] b)
    {
        if (a.SequenceEqual(b)) return true;
        var x = AwardBios.Load(a);
        var y = AwardBios.Load(b);
        if (x.Modules.Count != y.Modules.Count || x.ModuleAreaStart != y.ModuleAreaStart || x.ChecksumOffset != y.ChecksumOffset) return false;
        for (int i = 0; i < x.Modules.Count; i++)
            if (x.Modules[i].Name != y.Modules[i].Name || x.Modules[i].TypeId != y.Modules[i].TypeId ||
                !x.Modules[i].GetData().SequenceEqual(y.Modules[i].GetData())) return false;
        for (int i = 0; i < a.Length; i++)
            if ((i < x.ModuleAreaStart || i >= x.ChecksumOffset + 2) && a[i] != b[i]) return false;
        return true;
    }

    static void SetPair(byte[] b, int at)
    {
        b[at] = b[at + 1] = (byte)(b.Skip(0x20000).Take(at - 0x20000).Sum(x => (int)x) & 255);
    }

    static void TestExtensionSetActions()
    {
        var source=new TweakSet();
        var field=new TweakSetting();
        field.Item.Name="Timing";
        field.Item.CmosIndex=0x40;
        field.Item.CmosMask=3;
        field.Item.KeyInMax=3;
        source.Settings.Add(field);
        var root=new TweakSet();
        root.ExtensionPages.Add("Child");
        root.ExtensionPages.Add("Child/More");
        var populated=root.WithExtensionSet(source,"",ApplyMode.Add)
            .WithExtensionSet(source,"Child",ApplyMode.Add)
            .WithExtensionSet(source,"Child/More",ApplyMode.Add);
        field.Item.KeyInMax=2;
        var updated=populated.WithExtensionSet(source,"Child",ApplyMode.Merge);
        Check(updated.Settings.Select(x=>x.Item.KeyInMax).SequenceEqual(new[]{3,2,3}),"Update matching stays on the extension page");
        field.Item.Name="Other";
        var replaced=updated.WithExtensionSet(source,"Child",ApplyMode.Replace);
        Check(replaced.ExtensionPages.SequenceEqual(root.ExtensionPages) && replaced.Settings.Count==3 &&
            replaced.Settings.Single(x=>x.ExtensionPage=="Child").Item.Name=="Other" &&
            replaced.Settings.Single(x=>x.ExtensionPage=="Child/More").Item.Name=="Timing","Replace preserves extension descendants");
        Check(root.Settings.Count==0 && field.ExtensionPage=="","Set imports preserve source and previous state");
        TestNumberedParents();
        TestExtensionLayouts();
    }

    /// <summary>A parent that shares its label with another setting goes by its number; that number follows the setting.</summary>
    static void TestNumberedParents()
    {
        TweakSetting Row(string name, int mask, int? parent=null)
        {
            var x=new TweakSetting { DependsOn=parent==null ? null : "Mode", DependsOnIndex=parent, DependsValue=1 };
            x.Item.Name=name;
            x.Item.CmosIndex=0x40;
            x.Item.CmosMask=mask;
            x.Item.Options.AddRange(new[] { "Auto", "Manual" });
            return x;
        }
        Func<TweakSet, int> parentMask=set=>set.Settings[set.Settings.Single(x=>x.Item.Name=="Child").DependsOnIndex.Value].Item.CmosMask;
        var source=new TweakSet { Settings={ Row("Mode",1),Row("Mode",2),Row("Child",4,1) } };
        var there=new TweakSet { Settings={ Row("A",8),Row("B",16),Row("C",32) } };
        var both=there.WithExtensionSet(source,"",ApplyMode.Add);
        Check(both.Settings.Count==6 && parentMask(both)==2 && source.Settings[2].DependsOnIndex==1,"Numbered parent of an added set");
        var part=both.Part("Part",both.Settings.Skip(3));
        Check(part.Settings.Last().DependsOn=="Mode" && parentMask(part)==2,"Numbered parent saved with the selected settings");
        there.Settings[0].ExtensionPage=there.Settings[1].ExtensionPage="Other";
        both=there.WithExtensionSet(source,"",ApplyMode.Add);
        var fewer=both.WithExtensionSet(new TweakSet { Settings={ Row("New",64) } },"Other",ApplyMode.Replace);
        Check(fewer.Settings.Count==5 && parentMask(fewer)==2 && parentMask(both)==2 && both.Settings.Count==6,"Numbered parent after a page before it was replaced");
        both.RemoveSettings(new[] { both.Settings[0],both.Settings[3] });
        Check(parentMask(both)==2 && both.Settings.Single(x=>x.Item.Name=="Child").DependsOn=="Mode","Numbered parent after other settings are removed");
        var relink=both.KeepParents();
        both.Settings.Reverse();
        relink();
        Check(parentMask(both)==2,"Numbered parent after settings are reordered");
        both.RemoveSettings(new[] { both.Settings.Single(x=>x.Item.Name=="Mode") });
        Check(both.Settings.Single(x=>x.Item.Name=="Child").DependsOn==null,"Dependency goes with its numbered parent");
    }

    /// <summary>An edit that fails half way leaves the image as it was; date and time parts have a readable name.</summary>
    static void TestUndoneEdit(byte[] image)
    {
        var bios=AwardBios.Load(image);
        byte[] sys=bios.SystemModule.GetData(), lang=bios.Modules.Single(m=>m.TypeId==0x4029).GetData();
        var names=AwardSetup.Parse(sys,lang).Items.Where(i=>i.CmosMask==0xFF && i.CmosIndex<=8 && i.Page==2).ToDictionary(i=>(int)i.CmosIndex,i=>TweaksMenu.ReadItemText(sys,lang,i.Offset).Name+"|"+i.Name);
        Check(names[8]=="Date: month|Date: month" && names[2]=="Time: minutes|Time: minutes" && names[4].StartsWith("Time (hh:mm:ss)|"),"Names of date and time fields: "+string.Join(", ",names.Values));

        var undo=bios.SaveEditState();
        var early=new NftField { CmosIndex=0x40, CmosMask=1, Early=true };
        early.Actions.Add(new NftAction { PciAddress=0x8000019C, WriteMask=1, Multiplier=1 });
        bios.SetEarlyWrites(new[] { early });
        sys[0]^=1;
        bios.ReplaceModule(bios.SystemModule,sys,null);
        int modules=bios.Modules.Count;
        bios.AddWriteTable(AwardBios.CarrierRom(new NftField[0],-1,-1),"TEST.BIN");
        bios.Modules.Remove(bios.Modules.Last());
        Check(bios.IsModified && bios.EarlyHookInfo.State==EarlyHook.HookState.Applied,"Edit changes the boot hook and the modules");
        undo();
        Check(!bios.IsModified && bios.Modules.Count==modules && bios.EarlyHookInfo.State!=EarlyHook.HookState.Applied && bios.Build(null).SequenceEqual(image),"Undone edit leaves the image as it was");
    }

    /// <summary>Tabs need a page to put the lines on; leaving the tabbed layout takes a lone tab away again.</summary>
    static void TestExtensionLayouts()
    {
        TweakSetting Row(string name, string page, string parent=null)
        {
            var x=new TweakSetting { ExtensionPage=page, DependsOn=parent, DependsOnPage=parent==null ? "" : page };
            x.Item.Name=name;
            x.Item.CmosIndex=0x40;
            x.Item.CmosMask=1;
            x.Item.KeyInMax=1;
            return x;
        }
        var set=new TweakSet { Layout=ExtensionLayout.Automatic, Settings={ Row("Parent",""), Row("Child","","Parent") } };
        set.PrepareTabs();
        Check(set.ExtensionPages.SequenceEqual(new[]{"Main"}) && set.Settings.All(x=>x.ExtensionPage=="Main"),"Tabs put flat settings on a tab");
        set.ChangeLayout(ExtensionLayout.Tabbed,true);
        Check(set.ExtensionPages.Count==1,"Another tabbed layout keeps the tab");
        set.ExtensionPages.Add("Main/More");
        set.Settings.Add(Row("Deep","Main/More","Parent"));
        set.Settings[2].DependsOnPage="Main";
        set.ChangeLayout(ExtensionLayout.Classic,true);
        Check(set.ExtensionPages.SequenceEqual(new[]{"More"}) && set.Settings.Select(x=>x.ExtensionPage).SequenceEqual(new[]{"","","More"}) &&
            set.Settings.Skip(1).All(x=>x.DependsOn=="Parent" && x.DependsOnPage==""),"Classic takes the only tab away and keeps its lines and links");
        set.ChangeLayout(ExtensionLayout.Classic,true);
        Check(set.ExtensionPages.SequenceEqual(new[]{"More"}),"Classic pages stay when the layout does not change");

        var two=new TweakSet { Layout=ExtensionLayout.Tabbed, ExtensionPages={ "A","B" }, Settings={ Row("One","A"), Row("Two","B") } };
        two.ChangeLayout(ExtensionLayout.Classic,false);
        Check(two.ExtensionPages.SequenceEqual(new[]{"A","B"}) && two.Settings[1].ExtensionPage=="B","Several tabs become pages");
        two.Settings.Add(Row("two",""));
        bool refused=false;
        try { two.DissolvePage("B"); } catch (InvalidOperationException) { refused=true; }
        Check(refused && two.ExtensionPages.Count==2 && two.Settings[1].ExtensionPage=="B","Equal labels keep the page");
    }

    /// <summary>
    /// What differs between boards, for any Award image: a wrong copy of the modules checksum, half ROMSIP tables, the bytes the BIOS keeps
    /// in the upper CMOS bank, the two memory init hooks on 256 KB images, and one setting in a Setup extension. Parts an image doesn't have are skipped.
    /// </summary>
    static void TestUnavailableSlots(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        byte[] sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
        byte[] lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        UpperCmos.BootUse = UpperCmos.FindUse(AwardBios.Load(stock));
        UpperCmos.Current = AwardSetup.Parse(sys, null).Upper;
        TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
        using (new TweaksMenu.PageSelectionEdit())
        {
            bool relocate = !TweaksMenu.Detect(sys, lang).Relocated;
            if (relocate) TweaksMenu.Relocate(sys, ext);
            var state = TweaksMenu.Detect(sys, lang);
            if (!state.SubmenuPresent)
                TweaksMenu.AddSubmenu(sys, ref lang, state.Pages.Where(p => (p.Title ?? "").Contains("Chipset")).Select(p => p.Id).DefaultIfEmpty(4).First(), "Tweaks");
            var setup = AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios));
            Console.WriteLine(setup.Upper.Describe());

            TweakSetting Make(string name, int index, int mask)
            {
                var s = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = name, Help = "", CmosIndex = index, CmosMask = mask } };
                s.Item.Options.AddRange(Enumerable.Range(0, 4).Select(i => "Option " + i));
                s.Writes.Add(new NftAction { PciAddress = 0x80000190, WriteMask = 3, Multiplier = 1 });
                return s;
            }
            // EFh is never open to settings; the first setting holds free bits, the last one sits on a BIOS item's bits
            var free = (from i in Enumerable.Range(0x40, 0x3A) from shift in Enumerable.Range(0, 7)
                        where (setup.MaskOf(i, CmosBitState.Free) >> shift & 3) == 3 select new { Index = i, Mask = 3 << shift }).ToList();
            if (free.Count == 0) throw new InvalidOperationException("No free run of 2 bits in 40h-79h.");
            int taken = free[0].Index, takenMask = free[0].Mask;
            var busy = Enumerable.Range(0x40, 0x3A).First(i => setup.Bits[i, 0].Items.Count > 0 && setup.Bits[i, 1].Items.Count > 0);
            var set = new TweakSet { Name = "Upper", Settings = { Make("Lower one", taken, takenMask), Make("Upper one", 0xEF, 3), Make("Busy one", busy, 3) } };
            var moves = set.MoveUnavailable(setup, i => false);
            var upperOne = set.Settings[1].Item;
            Check(moves.Count == 1 && UpperCmos.IsUsable(upperOne.CmosIndex) && !(upperOne.CmosIndex == taken && (upperOne.CmosMask & takenMask) != 0) &&
                  (setup.MaskOf(upperOne.CmosIndex, CmosBitState.Free) & upperOne.CmosMask) == upperOne.CmosMask, "Setting without an upper CMOS byte moves to free bits");
            Check(set.Settings[0].Item.CmosIndex == taken && set.Settings[2].Item.CmosIndex == busy, "The other settings keep their bits");
            Check(set.MoveUnavailable(setup, i => false).Count == 0, "Nothing left to move");

            set.Settings.RemoveAt(2);
            set.Settings.RemoveAt(0);
            Check(set.Conflicts(setup, i => false).Count == 0, "Moved setting has no clash");
            var rom = NftRom.Parse(AwardBios.TableRomTemplate);
            set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge, ext);
            TweakSet.PruneRom(sys, lang, rom);
            bios.CommitTweaks(set, sys, lang, ext, rom, relocate);
            var again = AwardBios.Load(bios.Build(null));
            var item = AwardSetup.Parse(again.SystemModule.GetData(), again.Modules.Single(m => m.TypeId == 0x4029).GetData()).Items.Single(i => i.Name == "Upper one");
            Check(item.CmosIndex == upperOne.CmosIndex && item.CmosMask == upperOne.CmosMask, "Moved setting is in the saved image");
        }
    }

    /// <summary>A set the tests were written for. They are in the Tests folder: the Library's sets change and get other names.</summary>
    static string TestSet(string sets, string name) => Path.Combine(sets, "..", "..", "src", "NF2BiosTool", "Tests", "Sets", name + ".nf2tweaks");

    static void TestBoard(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        if (bios.IsaModules.Count != 0 && bios.IsaLoaderInfo.CanEnable)
        {
            stock = bios.Build(null);
            bios = AwardBios.Load(stock);
            Check(bios.IsaLoaderInfo.Applied, "Saving turns the ISA ROM loader on for the ROM in the image");
        }
        byte[] saved = bios.Build(null);
        var changed = Enumerable.Range(0, stock.Length).Where(i => stock[i] != saved[i]).ToList();
        bool copy = bios.Warnings.Any(x => x.StartsWith("The copy of the modules checksum"));
        if (bios.Warnings.Any(x => x.Contains("Save will repair it") && !x.StartsWith("The copy"))) Console.WriteLine("Skipped unchanged image: another checksum is wrong");
        else if (bios.IsModified) Console.WriteLine("Skipped unchanged image: made by an older version, repaired on opening");
        else Check(changed.SequenceEqual(copy ? new[] { bios.ChecksumOffset + 1 } : new int[0]) && !AwardBios.Load(saved).Warnings.Any(x => x.StartsWith("The copy of the modules checksum")),
            copy ? "Save repairs only the checksum copy" : "Unchanged image");

        byte[] sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
        byte[] lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);

        if (bios.RomsipFirstByte > 0)
        {
            byte[][] stockTables = bios.GetRomsipTables(), tables = bios.GetRomsipTables();
            Check(RomsipSelection.Detect(sys, ext, lang, bios.RomsipTablesOffset, bios.RomsipCount, bios.RomsipStride).Identified, tables.Length + " half ROMSIP tables and their use");
            tables[1][0x90] ^= 8;
            tables[3][0xFF] ^= 1;
            tables[0][0x10] ^= 1;       // not stored per table
            bios.ReplaceRomsip(tables);
            byte[] edited = bios.SystemModule.GetData();
            Check(Enumerable.Range(0, sys.Length).Where(i => sys[i] != edited[i])
                .SequenceEqual(new[] { bios.RomsipTablesOffset + 0x90, bios.RomsipTablesOffset + 0x1FF }), "Two edited ROMSIP bytes land in their own half table");
            bios.ReplaceRomsip(stockTables);
            Check(bios.SystemModule.GetData().SequenceEqual(sys), "Half ROMSIP tables restored");
        }

        if (bios.RomsipProfilesInfo.State == RomsipProfiles.HookState.Ready && bios.RomsipProfilesInfo.Copies.Count > 0) TestRomsipLowerRoom(stock);

        TestIsaLoader(stock);

        UpperCmos.BootUse = UpperCmos.FindUse(AwardBios.Load(stock));
        var stockSetup = AwardSetup.Parse(sys, lang);
        var used = stockSetup.UpperItemBytes();
        var upper = UpperCmos.Detect(sys, used);
        if (upper.Native)
            Check(stockSetup.MapSize == 0xF0 && used.All(i => stockSetup.UsedMask(i) != 0), "CMOS map shows the upper bank");
        if (upper.Supported)
            Check(!used.Concat(UpperCmos.BootUse).Any(i => i >= upper.First && i <= upper.Check + 1), "Upper CMOS range is clear of the BIOS's settings and startup code");
        if (upper.Supported && !upper.Applied)
        {
            byte[] bank = (byte[])sys.Clone();
            UpperCmos.Apply(bank, used);
            var info = UpperCmos.Detect(bank, used);
            Check(info.Applied && info.CodeUse < 0, string.Format("Upper CMOS {0:X2}h-{1:X2}h leaves the BIOS's own bytes alone", info.AllocationFirst, info.Check - 1));
            var banked = AwardBios.Load(stock);
            banked.ReplaceModule(banked.SystemModule, bank, null);
            var spots = EarlyHook.Detect(stock);
            if (spots.State == EarlyHook.HookState.Ready)
            {
                // the early hook's own reads of a setting's byte are no use by the BIOS
                var write = new NftField { CmosIndex = (byte)info.AllocationFirst, CmosMask = 3 };
                write.Actions.Add(new NftAction { PciAddress = NftAction.MakeAddress(0, 0, 1, 0x90), WriteMask = 3, Multiplier = 1 });
                banked.SetEarlyWrites(new[] { write }, info);
                var hooked = AwardBios.Load(banked.Build(null));
                Check(hooked.EarlyHookInfo.Fields.Count == 1 && UpperCmos.FindUse(hooked).SequenceEqual(UpperCmos.BootUse), "An early setting in the upper bank is not taken for use by the BIOS");
            }
            if (info.FarAt >= 0) Check(info.FarAt > 0x17000 && info.FarAt < 0x18000, "Upper CMOS loops below F000:8000");
            UpperCmos.Remove(bank);
            Check(bank.SequenceEqual(sys), "Upper CMOS removed");
        }

        if (stock.Length == 0x40000) TestSmallHooks(stock);
        else TestEarlyAfterNative(stock);
        if (bios.CommandRateHookInfo.Shared && bios.CommandRateHookInfo.State == CommandRateHook.HookState.Ready) TestSharedCommandRate(stock);
        if (bios.RomsipProfilesInfo.Small && bios.RomsipProfilesInfo.State == RomsipProfiles.HookState.Ready) TestSmallRomsipProfiles(stock);

        UpperCmos.Current = AwardSetup.Parse(sys, null).Upper;
        TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
        var state = TweaksMenu.Detect(sys, lang);
        if (state.Unsupported != null && TweaksMenu.ReusableSlots(sys, lang, ext).Count == 0) { Console.WriteLine("Skipped Setup extension: " + state.Unsupported); return; }
        int host = state.Pages.Where(p => (p.Title ?? "").Contains("Chipset")).Select(p => p.Id).DefaultIfEmpty(4).First();
        var field = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Setting", Help = "", CmosIndex = 0x4F, CmosMask = 1 } };
        field.Item.Options.AddRange(new[] { "First", "Second" });
        try
        {
            using (new TweaksMenu.PageSelectionEdit())
            {
                var set = new TweakSet { Name = "Extension", Settings = { field } };
                byte[] built = ExtensionLab.Validate(stock, set, host, AwardBios.TableRomTemplate, 0).Image;
                TestExtensionEdits(stock, built, set, host);
            }
        }
        catch (InvalidOperationException e) when (e.Message.StartsWith("Not enough space for the modules") || e.Message.StartsWith("The extension needs")) { Console.WriteLine("Skipped Setup extension: " + e.Message); return; }
        Check(true, "Setup extension with one setting");
    }

    /// <summary>An installed extension: taken off and put back, rebuilt with more settings than there are places for defaults, and removed.</summary>
    static void TestExtensionEdits(byte[] stock, byte[] built, TweakSet set, int host)
    {
        var source = TweaksMenu.PageModuleSource;
        try
        {
            var bios = AwardBios.Load(built);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            byte[] sys = bios.SystemModule.GetData(), lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData(), before = (byte[])sys.Clone();
            var st = TweaksMenu.Detect(sys, lang);
            int entry = st.ExtensionOffset;
            Check(entry >= 0 && AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios)).ExtensionItems.Count == 1, "Installed extension found" + (st.BlanksOnly ? " in a hidden slot" : ""));
            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            Check(TweaksMenu.Detect(sys, lang).ExtensionOffset < 0, "Extension taken off");
            TweaksMenu.RestoreExtension(sys, ref lang, tail);
            Check(sys.SequenceEqual(before), "Extension put back");

            var more = TweakSet.FromXml(set.ToXml());
            more.Settings[0].Optimized = 1;
            more.Settings[0].FailSafe = 0;
            for (int i = 0; i < 9; i++)
            {
                var x = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Line " + (char)('A' + i), Help = "", CmosIndex = 0x4F + i, CmosMask = i == 0 ? 2 : 1 }, Optimized = 1, FailSafe = 0 };
                x.Item.Options.AddRange(new[] { "First", "Second" });
                more.Settings.Add(x);
            }
            byte[] updated;
            try { updated = ExtensionLab.Validate(built, more, host, AwardBios.TableRomTemplate, 0).Image; }
            catch (InvalidOperationException e) when (e.Message.StartsWith("The settings need") || e.Message.StartsWith("The extension needs") || e.Message.StartsWith("Cannot fit") || e.Message.StartsWith("Not enough space"))
            {
                Console.WriteLine("Skipped larger extension: " + e.Message);
                updated = built;
            }
            bios = AwardBios.Load(updated);
            sys = bios.SystemModule.GetData();
            lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var launch = SetupScreen.Load(sys, lang, bios.Modules.Single(m => m.TypeId == 0x407F).GetData()).Items.Single(i => i.Extension != null);
            int defaults = TweaksMenu.ReadExtensionDefaults(sys, launch.Offset).Count;
            if (updated != built) Check(launch.Extension.Count == 10 && defaults > 0, "Extension with 10 settings, " + defaults + " CMOS bytes with defaults");

            var removed = AwardBios.Load(TweaksMenu.RemoveExtension(updated));
            sys = removed.SystemModule.GetData();
            st = TweaksMenu.Detect(sys, removed.Modules.Single(m => m.TypeId == 0x4029).GetData());
            Check(st.ExtensionOffset < 0 && !removed.Modules.Any(m => m.TypeId == TweaksMenu.PageModuleId), "Extension removed");
            if (st.BlanksOnly) Check(sys.SequenceEqual(AwardBios.Load(stock).SystemModule.GetData()), "System BIOS as before the extension");
        }
        finally { TweaksMenu.PageModuleSource = source; }
    }

    /// <summary>
    /// The BIOSes with their own timing code after memory init (DFI): that code runs to the end of memory init with and without early writes.
    /// They must come once, last, and change nothing else.
    /// </summary>
    static void TestEarlyAfterNative(byte[] stock)
    {
        var starts = CommandRateHook.FindSpots(stock);
        var spots = EarlyHook.HookSpots(stock);
        if (starts.Count != 2 || starts.SequenceEqual(spots)) return;
        var bios = AwardBios.Load(stock);
        Check(bios.EarlyHookInfo.State == EarlyHook.HookState.Ready && bios.EarlyHookInfo.Ends.Count == 2, "Early writes are possible after the BIOS's own timing code");
        const uint Timing = 0x80000194u, Other = 0x80000460u;
        var fields = new List<NftField>();
        var rom = bios.FindLegacyRomModule() is AwardModule table ? NftRom.Parse(table.GetData()) : null;
        var bytes = Enumerable.Range(0x43, 0x37).Where(i => rom == null || !rom.Fields.Any(f => f.CmosIndex == i || f.CmosIndex + 1 == i)).ToList();
        int first = bytes[0], second = bytes[1];
        foreach (var x in new[] { new { Index = first, Address = Timing, Mask = 0x70000000u, Factor = 0x10000000u }, new { Index = second, Address = Other, Mask = 0xFFu, Factor = 0x11u } })
        {
            var f = new NftField { CmosIndex = (byte)x.Index, CmosMask = 0x07, Early = true };
            f.Actions.Add(new NftAction { PciAddress = x.Address, WriteMask = x.Mask, Multiplier = x.Factor });
            fields.Add(f);
        }
        bios.SetEarlyWrites(fields);
        byte[] built = bios.Build(null);
        bios = AwardBios.Load(built);
        Check(bios.EarlyHookInfo.State == EarlyHook.HookState.Applied && bios.EarlyHookInfo.Sites.All(x => x.AtEnd), "Early writes sit at the end of memory init");
        foreach (var end in bios.EarlyHookInfo.Sites)
        {
            int start = starts.Single(x => (x & ~0xFFFF) == (end.Offset & ~0xFFFF)), exit = end.Offset + 7 + BitConverter.ToInt16(end.Original, 5);
            for (int variant = 0; variant < 24; variant++)
            {
                Func<byte[], KeyValuePair<OrderBus, X86Cpu>> run = image =>
                {
                    var rnd = new Random(variant);
                    var bus = new OrderBus();
                    for (int i = 0x10; i < 0x100; i++) bus.Cmos[i] = (byte)(variant < 2 ? 0 : rnd.Next(256));
                    foreach (uint a in new[] { 0x80000184u, Timing, 0x80000198u, 0x800001F8u, Other, 0x800001A0u }) bus.Pci[a] = (uint)rnd.Next();
                    bus.Cmos[first] = 5;
                    bus.Cmos[second] = 3;
                    if (variant % 4 != 3) UpperCmos.SetChecksum(bus.Cmos, EarlyHook.LowerFirst, EarlyHook.LowerCheck);
                    if (variant % 2 == 0) UpperCmos.SetChecksum(bus.Cmos, 0x10, 0x2E);
                    var cpu = new X86Cpu { Bus = bus, ExitSegment = end.Cs, ExitOffset = exit + 0x80000 - (end.Cs << 4), SegmentLimitSwitch = true, Coprocessor = true };
                    cpu.Load(0xE000, 0, image.Skip(0x60000).Take(0x10000).ToArray());
                    cpu.Load(0xF000, 0, image.Skip(0x70000).Take(0x10000).ToArray());
                    cpu.S[X86Cpu.CS] = cpu.S[X86Cpu.SS] = end.Cs;
                    cpu.Ip = (uint)(start + 0x80000 - (end.Cs << 4));
                    for (int n = 0; n < 5000000 && !cpu.Exited; n++) cpu.Step();
                    if (!cpu.Exited) throw new Exception("Boot code did not reach the end of memory init: " + cpu.S[X86Cpu.CS].ToString("X4") + ":" + cpu.Ip.ToString("X4"));
                    return new KeyValuePair<OrderBus, X86Cpu>(bus, cpu);
                };
                var plain = run(stock);
                var hooked = run(built);
                var expected = plain.Key.Pci.ToDictionary(x => x.Key, x => x.Value);
                if (variant % 4 != 3)
                {
                    expected[Timing] = expected[Timing] & ~0x70000000u | 0x50000000u;
                    expected[Other] = expected[Other] & ~0xFFu | 0x33u;
                }
                if (!expected.OrderBy(x => x.Key).SequenceEqual(hooked.Key.Pci.OrderBy(x => x.Key)) || !plain.Key.Cmos.SequenceEqual(hooked.Key.Cmos) ||
                    !new[] { 1, 3, 4, 5, 7 }.All(i => plain.Value.R[i] == hooked.Value.R[i]))
                    throw new Exception("Early writes after the native timing code: case " + variant + " at " + start.ToString("X") + "h differs: " + string.Join(" ", expected.Where(x => hooked.Key.Pci[x.Key] != x.Value).Select(x => x.Key.ToString("X8") + " " + x.Value.ToString("X8") + "/" + hooked.Key.Pci[x.Key].ToString("X8")).Concat(Enumerable.Range(0, 8).Where(i => plain.Value.R[i] != hooked.Value.R[i]).Select(i => "register " + i))));
            }
        }
        Check(true, "The BIOS's timing code runs as before, the early writes come last");
        bios.SetEarlyWrites(new NftField[0]);
        Check(bios.Build(null).SequenceEqual(AwardBios.Load(stock).Build(null)), "Early writes removed");
    }

    /// <summary>Early register writes and the Command Rate hook together on a 256 KB image, and both taken out again.</summary>
    /// <summary>ROMSIP profiles on a 256 KB image other than EPoX: the tables lie behind the BPL, and the checksums and the BPL stay right.</summary>
    static void TestSmallRomsipProfiles(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        byte[] before = bios.Build(null), bpl = bios.GetBpl();
        var profiles = new List<RomsipProfiles.Profile>();
        var tables = bios.GetRomsipTables();
        while (profiles.Count < Math.Min(3, bios.RomsipProfilesInfo.Capacity))
        {
            byte[] table = (byte[])tables[0].Clone();
            table[0x90] ^= (byte)(8 + profiles.Count);
            profiles.Add(new RomsipProfiles.Profile { Label = "Test " + profiles.Count, Table = table });
        }
        var setup = AwardSetup.Parse(bios.SystemModule.GetData(), null);
        bios.SetRomsipProfiles(profiles, Enumerable.Range(0x45, 0x33).First(i => (setup.UsedMask(i) & 0x30) == 0), 0x30);
        byte[] saved;
        try { saved = bios.Build(null); }
        catch (InvalidOperationException e) when (e.Message.Contains("more bytes are needed")) { Console.WriteLine("  no module space for ROMSIP profiles"); return; }
        bios = AwardBios.Load(saved);
        var info = bios.RomsipProfilesInfo;
        Check(info.State == RomsipProfiles.HookState.Applied && info.Small && info.Profiles.Count == profiles.Count && bios.Warnings.Count == 0 &&
            bios.Build(null).SequenceEqual(saved), "ROMSIP profiles saved and read back");
        Check((byte)saved.Take(0x39FFE).Sum(b => b) == saved[0x39FFE] && (byte)saved.Skip(0x39400).Take(0xBFF).Sum(b => b) == saved[0x39FFF], "both checksums of the 256 KB image");
        Check(bios.GetBpl().SequenceEqual(bpl) && bios.GetRomsipTables().Length == tables.Length, "the BPL and the BIOS's own tables are read as before");
        bios.ReplaceBpl(bpl);
        Check(bios.Build(null).SequenceEqual(saved), "a new BPL keeps the ROMSIP profiles");
        // the hook without its tables, and a damaged table, are not accepted
        byte[] broken = (byte[])saved.Clone();
        broken[info.RawBase + 0x20 + 0x90] ^= 1;
        Check(RomsipProfiles.Detect(bios.SystemModule.GetData(), broken).InvalidHook, "a changed profile table is noticed");
        bios.RemoveRomsipProfiles();
        bios = AwardBios.Load(bios.Build(null));
        var clean = AwardBios.Load(before);
        Check(bios.Modules.Count == clean.Modules.Count && bios.Modules.Zip(clean.Modules, (a, b) => a.GetData().SequenceEqual(b.GetData())).All(x => x) &&
            bios.GetBpl().SequenceEqual(bpl) && bios.Build(null).Skip(info.RawBase).Take(0x39FFE - info.RawBase).SequenceEqual(before.Skip(info.RawBase).Take(0x39FFE - info.RawBase)), "ROMSIP profiles removed");
    }

    /// <summary>Boards with code of their own at 6FE00h (MSI Delta-L, Chaintech 7NJS, some Gigabyte): one Command Rate stub in F000 for both spots.</summary>
    static void TestSharedCommandRate(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        if (!bios.CommandRateHookInfo.TwoTFirst)
        {
            byte[] bpl = bios.GetBpl();
            for (int i = 0; i + 4 < bpl.Length; i++)
                if (bpl[i] == 0xF2 && bpl[i + 1] == 0x13 && bpl[i + 2] == 0x0F && bpl[i + 3] == 3) bpl[i + 3] = 0x23;
            bios.ReplaceBpl(bpl, true);
        }
        byte[] before = bios.Build(null);
        bios = AwardBios.Load(before);
        bool early = bios.EarlyHookInfo.State == EarlyHook.HookState.Applied;
        bios.SetCommandRateHook(true);
        byte[] hooked = bios.Build(null);
        bios = AwardBios.Load(hooked);
        var info = bios.CommandRateHookInfo;
        var changed = Enumerable.Range(0x60000, 0x10000).Where(i => before[i] != hooked[i]).ToList();
        Check(info.State == CommandRateHook.HookState.Applied && info.Shared && info.Sites.All(s => s.Stub == 0x7DE00) &&
            changed.All(i => early || i >= info.Sites[0].Offset && i < info.Sites[0].Offset + 6 || i >= bios.ChecksumOffset), "one Command Rate stub for both spots, the BIOS's code at 6FE00h is untouched");
        foreach (int at in new[] { info.Sites[0].Offset + 1, 0x7DE00 + 9, 0x7DE00 + 60 })
        {
            var broken = EarlyHook.Strip(hooked);
            broken[at] ^= 1;
            Check(CommandRateHook.Detect(broken).State == CommandRateHook.HookState.Unsupported, "a changed stub is not accepted");
        }
        if (!early && bios.EarlyHookInfo.State == EarlyHook.HookState.Ready)
        {
            var f = new NftField { CmosIndex = 0x50, CmosMask = 0x0F, Early = true };
            f.Actions.Add(new NftAction { PciAddress = 0x80000390, WriteMask = 0xF, Multiplier = 1 });
            bios.SetEarlyWrites(new[] { f });
            bios = AwardBios.Load(bios.Build(null));
            Check(bios.EarlyHookInfo.State == EarlyHook.HookState.Applied && bios.CommandRateHookInfo.Shared, "early writes with the shared stub");
            bios.SetEarlyWrites(new NftField[0]);
            Check(bios.Build(null).SequenceEqual(hooked), "early writes removed");
        }
        // parents, one of them in upper CMOS
        var plain = (byte[])before.Clone();
        if (early) EarlyHook.Remove(plain);
        var work = (byte[])plain.Clone();
        var parents = new NftField { CmosIndex = 0x75 };
        parents.Gates.Add(new NftGate { ParentIndex = 0xB0, Kind = LinkKind.EnableWhenEqual, ParentMask = 1, Value = 1 });
        parents.Gates.Add(new NftGate { ParentIndex = 0x50, Kind = LinkKind.DisableWhenBelow, ParentMask = 0x30, Value = 2 });
        CommandRateHook.Apply(work, 0x75, 0x20, parents, 0xA6, 0xCD, 0x6FFFE);
        info = CommandRateHook.Detect(work);
        Check(info.Shared && info.Sites.All(s => NftGate.SameList(s.Conditions.Gates, parents.Gates) && s.UpperFirst == 0xA6), "shared stub with parents");
        CommandRateHook.Remove(work);
        Check(work.SequenceEqual(plain), "shared stub with parents removed");
        bios = AwardBios.Load(hooked);
        bios.SetCommandRateHook(false);
        Check(bios.Build(null).SequenceEqual(before), "shared Command Rate stub removed");
    }

    static void TestSmallHooks(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        if (bios.EarlyHookInfo.State != EarlyHook.HookState.Ready) { Console.WriteLine("Skipped early writes: " + bios.EarlyHookInfo.Reason); return; }
        var fields = new List<NftField>();
        for (int i = 0; i < 4; i++)
        {
            var f = new NftField { CmosIndex = (byte)(0x50 + i), CmosMask = 0x0F, Early = true };
            f.Lut.AddRange(new ushort[] { 0, 1, 2, 3, 4, 5 });
            f.Actions.Add(new NftAction { PciAddress = 0x80000390u + (uint)(i * 4), WriteMask = 0xF, Multiplier = 1 });
            fields.Add(f);
        }

        // The Command Rate hook needs memory to start at 2T. Not every BPL has a known CPC-off form, so set the constant itself here.
        bool rate = bios.CommandRateHookInfo.State == CommandRateHook.HookState.Ready;
        if (rate && !bios.CommandRateHookInfo.TwoTFirst)
        {
            byte[] bpl = bios.GetBpl();
            for (int i = 0; i + 4 < bpl.Length; i++)
                if (bpl[i] == 0xF2 && bpl[i + 1] == 0x13 && bpl[i + 2] == 0x0F && bpl[i + 3] == 3) bpl[i + 3] = 0x23;
            bios.ReplaceBpl(bpl, true);
        }
        byte[] before = bios.Build(null);
        bios = AwardBios.Load(before);
        if (rate) bios.SetCommandRateHook(true);
        else Console.WriteLine("Skipped Command Rate: " + bios.CommandRateHookInfo.Reason);
        try { bios.SetEarlyWrites(fields); }
        catch (InvalidOperationException e) when (!rate) { Console.WriteLine("Skipped early writes: " + e.Message); return; }
        byte[] both = bios.Build(null);
        bios = AwardBios.Load(both);
        Check(bios.EarlyHookInfo.State == EarlyHook.HookState.Applied && bios.EarlyHookInfo.Fields.Count == 4 && bios.EarlyHookInfo.Sites.Count == 2 &&
            (!rate || bios.CommandRateHookInfo.State == CommandRateHook.HookState.Applied) && bios.Build(null).SequenceEqual(both), rate ? "Early writes and Command Rate on 256 KB" : "Early writes on 256 KB");
        if (rate) bios.SetCommandRateHook(false);
        bios = AwardBios.Load(bios.Build(null));
        Check(bios.EarlyHookInfo.State == EarlyHook.HookState.Applied && bios.CommandRateHookInfo.State != CommandRateHook.HookState.Applied, "Early writes stay without the Command Rate hook");
        bios.SetEarlyWrites(new List<NftField>());
        Check(bios.Build(null).SequenceEqual(before), "256 KB hooks removed");
    }

    static void TestChangelog(byte[] original, byte[] edited)
    {
        BiosImage a = BiosImage.Load(original), b = BiosImage.Load(edited);
        object format = LayoutFormat.Current, upper = UpperCmos.Current, use = UpperCmos.BootUse, page = TweaksMenu.PageModuleSource, held = AwardSetup.HeldBits;
        int selected = TweaksMenu.SelectedPage;
        var log = Changelog.Compare(a, b, "a.bin", "b.bin");
        Check(!log.Empty && log.PlainText().Contains("Changes from a.bin"), "changelog lists the differences");
        Check(!log.PlainText().Any(c => c < ' ' && c != '\r' && c != '\n') && !log.Markdown().Any(c => c < ' ' && c != '\r' && c != '\n'), "changelog has no control characters");
        Check(Changelog.Compare(b, BiosImage.Load(edited), "b.bin", "b.bin").Empty, "changelog of an image against itself is empty");
        Check(Changelog.Compare(b, a, "b.bin", "a.bin").Empty == false, "changelog works in the other direction");
        Check(ReferenceEquals(LayoutFormat.Current, format) && ReferenceEquals(UpperCmos.Current, upper) && ReferenceEquals(UpperCmos.BootUse, use) &&
            ReferenceEquals(TweaksMenu.PageModuleSource, page) && ReferenceEquals(AwardSetup.HeldBits, held) && TweaksMenu.SelectedPage == selected && !a.IsModified && !b.IsModified, "changelog leaves the images and the setup state alone");
        var award = a as AwardBios;
        if (award == null) return;
        // an edit that is not saved yet
        var sys = award.SystemModule.GetData();
        var ext = award.Modules.First(m => m.TypeId == 0x407F).GetData();
        var fields = BiosInfo.Read(sys, ext);
        var message = fields.FirstOrDefault(f => f.Key == "message");
        if (message == null) { Console.WriteLine("  no BIOS message, unsaved edit skipped"); return; }
        message.Value = "CHANGELOG *TEST*";
        BiosInfo.Write(sys, ext, fields);
        a.ReplaceModule(award.SystemModule, sys, null);
        log = Changelog.Compare(BiosImage.Load(original), a, "a.bin", "b.bin");
        Check(log.PlainText().Contains("CHANGELOG *TEST*") && log.Markdown().Contains("**CHANGELOG \\*TEST\\***"), "changelog reads the edited image, not the file");
    }

    static void Main(string[] args)
    {
        if (args[0] == "splash")     // splash, Assets/splash-generic.bmp, then any Award images: only the splash screen, also on boards the other tests don't fit
        {
            foreach (string file in args.Skip(2)) { Console.WriteLine(file); TestSplash(File.ReadAllBytes(file), args[1], false); }
            return;
        }
        if (args[0] == "epox")       // epox, Library/BPL, then EPoX 8RDA+/8RDA3+ images: the extra setup range in an empty F000 area
        {
            AwardBios.TableRomTemplate = File.ReadAllBytes(Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            foreach (string file in args.Skip(2)) { Console.WriteLine(file); TestExtraArea(File.ReadAllBytes(file), Path.Combine(args[1], "..", "Tweaks")); }
            return;
        }
        if (args[0] == "defaults")   // defaults, Library/BPL, then EPoX images: only the routine for an extension's defaults, on the image as it is and with upper CMOS
        {
            AwardBios.TableRomTemplate = File.ReadAllBytes(Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            foreach (string file in args.Skip(2))
            {
                Console.WriteLine(file);
                var bios = AwardBios.Load(File.ReadAllBytes(file));
                byte[] defaultsSys = bios.SystemModule.GetData();
                UpperCmos.BootUse = UpperCmos.FindUse(bios);
                var used = AwardSetup.Parse(defaultsSys, bios.Modules.Single(m => m.TypeId == 0x4029).GetData()).UpperItemBytes();
                var upper = UpperCmos.Detect(defaultsSys, used);
                if (upper.Supported && !upper.Applied) { UpperCmos.Apply(defaultsSys, used); bios.ReplaceModule(bios.SystemModule, defaultsSys, null); }
                using (new TweaksMenu.PageSelectionEdit()) TestDefaultsRoutine(bios.Build(null));
            }
            return;
        }
        if (args[0] == "setup")      // setup, then any Award images: only the real setup, every page of the main menu or every tab, detecting drives, saving
        {
            foreach (string file in args.Skip(1)) TestSetupPages(File.ReadAllBytes(file), Path.GetFileName(file));
            return;
        }
        if (args[0] == "epoxromsip") // epoxromsip, Library/BPL, then EPoX images: only their ROMSIP profile hook
        {
            AwardBios.TableRomTemplate = File.ReadAllBytes(Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            foreach (string file in args.Skip(2)) { Console.WriteLine(file); TestRomsipEpox(File.ReadAllBytes(file), Path.Combine(args[1], "..", "Tweaks")); }
            return;
        }
        if (args[0] == "boards")     // boards, Library/BPL, then any Award images: what differs between boards
        {
            AwardBios.TableRomTemplate = File.ReadAllBytes(Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            foreach (string file in args.Skip(2)) { Console.WriteLine(file); TestBoard(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "setslots")   // setslots, Library/BPL, then Award images: a set saved with an upper CMOS byte the board can't give it
        {
            AwardBios.TableRomTemplate = File.ReadAllBytes(Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            foreach (string file in args.Skip(2))
            {
                Console.WriteLine(file);
                try { TestUnavailableSlots(File.ReadAllBytes(file)); }
                catch (InvalidOperationException e) when (e.Message.Contains("room") || e.Message.Contains("space") || e.Message.Contains("remaining item area") || e.Message.StartsWith("No free"))
                { Console.WriteLine("Skipped, no room for another page or setting: " + e.Message); }
            }
            return;
        }
        if (args[0] == "tabs")       // tabs, then any Award images: other names for the setup tabs, stock ones and converted menus
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(file); TestTabNames(File.ReadAllBytes(file), Path.GetFileName(file)); TestTabOrder(File.ReadAllBytes(file), Path.GetFileName(file)); TestSelectionBar(File.ReadAllBytes(file), Path.GetFileName(file)); TestTabsLook(File.ReadAllBytes(file), Path.GetFileName(file)); }
            return;
        }
        if (args[0] == "bar")        // bar, then any Award images: only the highlight bar; on an image with the bar of an earlier version its replacement
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(Path.GetFileName(file)); TestSelectionBar(File.ReadAllBytes(file), Path.GetFileName(file)); }
            return;
        }
        if (args[0] == "palette")    // palette, then any Award images: own shades and bright backgrounds of the setup
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(file); TestSetupPalette(File.ReadAllBytes(file), Path.GetFileName(file)); }
            return;
        }
        if (args[0] == "hidden")     // hidden, then any Award images: the items the BIOS hides at boot
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(file); TestBootHidden(File.ReadAllBytes(file), Path.GetFileName(file)); }
            return;
        }
        if (args[0] == "changelog")  // changelog, an original image, then edited ones of the same board: the list of differences
        {
            foreach (string file in args.Skip(2)) { Console.WriteLine(file); TestChangelog(File.ReadAllBytes(args[1]), File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "asusmultiplier") // asusmultiplier, then ASUS A7N8X images: the longer multiplier list
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(file); TestMultiplierList(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "gigabyte")   // gigabyte, then Gigabyte 7N400 and 7NNXP images: new texts next to the BIOS's own empty one, the colors of words, and "CPU Multiplier"
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(Path.GetFileName(file)); TestEmptyText(File.ReadAllBytes(file)); TestWordColors(File.ReadAllBytes(file)); TestAddedMultiplierItem(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "gigabytesetup") // gigabytesetup, Library/BPL, then the same images: how much the flash reads take, items for Ctrl+F1, links and current values
        {
            AwardBios.TableRomTemplate = File.ReadAllBytes(Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            foreach (string file in args.Skip(2)) { Console.WriteLine(Path.GetFileName(file)); TestDwordReads(File.ReadAllBytes(file)); TestKeyItems(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "setupkeys") // setupkeys, then Award images: items MSI's Delta2 setup shows after Shift+F2, Alt+F3
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(Path.GetFileName(file)); TestSetupKeys(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "msimultiplier") // msimultiplier, then MSI K7N2 images: the longer multiplier list, picked in the BIOS's own setup
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(Path.GetFileName(file)); TestMultiplierListMsi(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "newmultiplier") // newmultiplier, then Award images: "CPU Multiplier" next to the board's own multiplier item, which is hidden
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(Path.GetFileName(file)); TestNewMultiplierItem(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "live")       // live, then any Award images: the real setup without keys for a minute on each page: the clock, its setting, no error
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(Path.GetFileName(file)); TestLiveSetup(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "recovery")   // recovery, then Award images: from which startup step on a start with the chosen multiplier counts as good
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(Path.GetFileName(file)); TestHangRecovery(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "multiplier") // multiplier, then Award images: the CPU multiplier patch with and without the board's own Setup item, saved, read again and removed
        {
            foreach (string file in args.Skip(1)) { Console.WriteLine(file); TestMultiplierPatch(File.ReadAllBytes(file)); }
            return;
        }
        if (args[0] == "bpl")        // bpl, Library/BPL, then Award images: BPLs converted to another F000 address
        {
            TestBplAddresses(args[1], args.Skip(2).ToArray());
            return;
        }
        TestExtensionSetActions();
        TestCodec();
        byte[] compact = { 0x8C, 0xC8, 0x8E, 0xD0, 0x73, 0x0F, 0xB3, 1, 0xBC, 0x9A, 5,
            0xEB, 0x4A, 0x9C, 5, 0x33, 0xC9, 0xE2, 0xFE, 0xEB, 0xF1, 0xBE, 0xA8, 5, 0xE9, 0xF9, 3 };
        Check(CommandRateHook.FindSpots(compact).SequenceEqual(new[] { 21 }), "compact retry loop locates hook");
        compact[22]++;
        Check(CommandRateHook.FindSpots(compact).Count == 0, "compact retry loop rejects mismatched return");
        foreach (byte op in new byte[] { 0xAC, 0x6E }) // REP LODSB and REP OUTSB
        {
            var emulator = new OptionRomEmulator(new EmuOptions { MaxInstructions = 10 });
            var sample = new byte[512];
            new byte[] { 0x55, 0xAA, 1, 0xB9, 100, 0, 0xF3, op, 0xCB }.CopyTo(sample, 0);
            emulator.Run(sample);
            Check(emulator.Status == EmuStatus.LimitReached && emulator.Cpu.Count == 10 &&
                (emulator.Cpu.R[1] & 65535) == 92, "REP budget " + op.ToString("X2"));
        }
        TestAmi();
        TestAmiCompressed();
        TestAmiSetup();
        if (args.Length == 0)
        {
            Console.WriteLine("Skipped NF7 tests (pass NF7D_27.BIN to run them)");
            return;
        }
        byte[] b = File.ReadAllBytes(args[0]);
        if (AmiBios.IsAmiImage(b)) { TestAmiScreen(b); TestAmiClkCtl(b); TestAmiMultiplier(b); TestAmiRoom(b); TestAmiSettings(b); return; }
        TestReadoutsOfExtensionSet(b);
        var a = AwardBios.Load(b);
        Check(a.ChecksumOffset == Global && a.Modules.Count == 10 && a.RomsipOffset == 0xAD25 &&
            b[0x33A94] == 0x90 && a.Build(null).SequenceEqual(b), "NF7D_27 baseline");
        TestUndoneEdit(b);
        TestLeftoverTail(b);
        a.SystemModule.MarkModified();
        Check(a.Build(null).SequenceEqual(b), "forced rewrite");

        var c = (byte[])b.Clone();
        // Change the first character and header sum of spectrum.exe to make a
        // decompressor byte match the running sum without matching its neighbour.
        c[0x52BB5 + 22] -= 26;
        c[0x52BB5 + 1] -= 26;
        SetPair(c, Global);
        var collision = AwardBios.Load(c);
        Check(collision.ChecksumOffset == Global && collision.BplStart == 0x70000 &&
            collision.Build(null).SequenceEqual(c), "single-byte collision at 6EFFEh");
        SetPair(c, 0x6EFFE);
        SetPair(c, Global);
        collision = AwardBios.Load(c);
        Check(collision.CanSave && collision.ChecksumOffset == Global && collision.Build(null).SequenceEqual(c), "pair collision at 6EFFEh");
        collision.SystemModule.MarkModified();
        Check(AwardBios.Load(collision.Build(null)).ChecksumOffset == Global, "pair collision at 6EFFEh after a rewrite");
        c = (byte[])b.Clone();
        c[Global + 1]++;
        Check(AwardBios.Load(c).CanSave && AwardBios.Load(c).Build(null).SequenceEqual(b), "damaged copy of the global checksum is repaired");
        c[Global]++;
        Check(!AwardBios.Load(c).CanSave, "damaged global checksum blocks saving");

        c = (byte[])b.Clone();
        c[0x33A94]++;
        SetPair(c, Global);
        var damaged = AwardBios.Load(c);
        Check(damaged.Warnings.Any(x => x.Contains("33A94")) && damaged.Build(null).SequenceEqual(b),
            "repair damaged checksum without rebuilding");
        damaged.SystemModule.MarkModified();
        Check(damaged.Build(null).SequenceEqual(b), "repair damaged checksum on rewrite");

        var tiny = a.GetBpl().Take(0x1600).ToArray();
        string message;
        Check(!a.CheckBpl(tiny, out message), "truncated BPL flagged");
        bool blocked = false;
        try { a.ReplaceBpl(tiny); } catch (InvalidOperationException) { blocked = true; }
        Check(blocked && a.Build(null).SequenceEqual(b), "truncated BPL does not mutate image");
        a.ReplaceBpl(a.GetBpl());
        Check(a.Build(null).SequenceEqual(b), "BPL round trip");

        var tables = a.GetRomsipTables();
        byte[] sys = a.SystemModule.GetData();
        int old = a.RomsipOffset, len = tables.Length * Romsip.TableSize;
        Buffer.BlockCopy(sys, old, sys, 0x12000, len);
        Array.Clear(sys, old, len);
        a.ReplaceModule(a.SystemModule, sys, null);
        Check(a.RomsipOffset == 0x12000 && a.RomsipCount == 6, "rescan replacement module");
        tables[0][0x42] ^= 1;
        a.ReplaceRomsip(tables);
        var rebuilt = AwardBios.Load(a.Build(null));
        Check(rebuilt.SystemModule.GetData().Skip(old).Take(len).All(x => x == 0) &&
            rebuilt.GetRomsipTables()[0].SequenceEqual(tables[0]), "only relocated tables edited");
        Array.Clear(sys, 0x12000, len);
        a.ReplaceModule(a.SystemModule, sys, null);
        Check(a.RomsipCount == 0 && a.RomsipOffset == -1, "clear stale location if tables disappear");

        var twoT = WithCpcOff(b);
        a = AwardBios.Load(twoT);
        a.SetCommandRateHook(true);
        var hooked = a.Build(null);
        TestHookCompatibility(b, hooked);
        TestBiosInfo(b);
        TestSetupColorPreset(b);
        TestSetupPalette(b, "NF7");
        TestOptionRoms(b);
        TestSharedOptions(b);
        TestNumberConversion(b);
        TestLongOptionList(b);
        TestStockText(b, "NF7");
        TestRefresh(b, "NF7", 4809, 4, 4834, false);
        TestPageAllocation(b, "NF7", 1);
        TestClassicTabs(b, "NF7");
        TestTabNames(b, "NF7");
        TestTabOrder(b, "NF7");
        if (args.Length > 1)
        {
            // As the app does: late hook settings reopen as table ROMs with the Library template's code
            AwardBios.TableRomTemplate = File.ReadAllBytes(Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            TestLibrary(b, hooked, args[1]);
            TestBplOverNvmm(b, args[1]);
            TestMoveMultiplier(b);
            TestPlop(b, Path.Combine(args[1], "..", "Plop"));
            TestEarlyWrites(b, Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            TestEarlyOrder(b);
            TestExtensionLabel(b);
            TestCompactedOptions(b);
            TestRomsipHookRoom(b);
            TestRomsipLowerRoom(b);
            TestRomsipBesideSplash(b);
            TestAwardScreen(b);
            TestClassicTabsExtension(b, "NF7");
            TestSelectionBar(b, "NF7");
            TestTabsLook(b, "NF7");
            TestBootHidden(b, "NF7", 14);
            TestSplash(b, Path.Combine(args[1], "..", "..", "src", "NF2BiosTool", "Assets", "splash-generic.bmp"), true);
            TestNftWrites(b, Path.Combine(args[1], "..", "ROM", "NF2_OROM_v2.0_table.bin"));
            TestSetupChanges(b, Path.Combine(args[1], ".."));
        }
        a = AwardBios.Load(hooked);
        a.SetCommandRateHook(false);
        Check(a.Build(null).SequenceEqual(twoT), "Command Rate hook round trip");
        if (args.Length > 2)
        {
            var msi = File.ReadAllBytes(args[2]);
            TestCompactAward(msi, args[1]);
            TestBplOverNvmm(msi, args[1]);
            TestPackedSetup(msi, "B72c", args[1]);
            TestStockText(msi, "MSI B72");
            TestRefresh(msi, "MSI B72", 5116, 0, 5141, true);
            TestPageAllocation(msi, "MSI B72", 1);
        }
        if (args.Length > 4)
        {
            TestPackedSetup(File.ReadAllBytes(args[4]), "B72", args[1]);
            TestBlankSlots(File.ReadAllBytes(args[4]), 9);
            TestBlankSlots(File.ReadAllBytes(args[2]), 9);
        }
        if (args.Length > 5)
        {
            TestBlankSlots(File.ReadAllBytes(args[5]), 0);
            foreach (int i in new[]{0,2,3,4,5}) TestIsaSlots(File.ReadAllBytes(args[i]));
            TestFidTimings(args);
        }
        foreach (var extra in args.Skip(6)) TestBlankSlots(File.ReadAllBytes(extra), -1);
        if (args.Length > 3)
        {
            var asus = File.ReadAllBytes(args[3]);
            TestTabbedAward(asus);
            TestMultiplierList(asus);
            TestTabChanges(asus, Path.Combine(args[1], ".."));
            TestTabRemoval(asus);
            TestTabNames(asus, "ASUS");
            TestTabOrder(asus, "ASUS");
            TestSelectionBar(asus, "ASUS");
        }
    }

    static void TestVoltage(byte[] original, bool ddr)
    {
        var image = AwardBios.Load(original);
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var em = image.Modules.Single(m => m.TypeId == 0x407F);
        var sys = image.SystemModule.GetData();
        var lang = lm.GetData();
        var ext = em.GetData();
        string title = ddr ? "DDR voltage" : "chipset voltage";
        int offset = ddr ? VoltageExtensions.DetectDdr(sys, lang, ext).Record
                         : VoltageExtensions.DetectChipset(sys, lang, ext).Record;
        if (ddr) VoltageExtensions.ExtendDdr(sys, ref lang, ext);
        else VoltageExtensions.ExtendChipset(sys, ref lang, ext);
        TweaksMenu.SetDefaults(sys, lang, offset, 5, 6);
        var labels = TweaksMenu.ReadItemText(sys, lang, offset).Options.ToList();
        var hidden = new bool[labels.Count];
        hidden[0] = hidden[4] = true;
        TweaksMenu.SetOptionsHidden(sys, ref lang, offset, hidden);
        int size = 0;
        for (int i = 0; i < 220; i++)
        {
            labels[1] = "Step" + i.ToString("D3");
            if (ddr) VoltageExtensions.SetDdrLabels(sys, ref lang, ext, labels);
            else VoltageExtensions.SetChipsetLabels(sys, ref lang, ext, labels);
            if (i == 0) size = lang.Length;
        }
        var edited = TweaksMenu.ReadItemText(sys, lang, offset);
        Check(lang.Length == size && edited.Hidden.SequenceEqual(hidden) && edited.Options[1] == labels[1],
            title + " keeps hidden steps and reuses label storage");
        var records = sys.ToArray();
        var strings = lang.ToArray();
        var routine = ext.ToArray();
        bool refused = false;
        try
        {
            if (ddr) VoltageExtensions.RestoreDdr(sys, ref lang, ext);
            else VoltageExtensions.RestoreChipset(sys, ref lang, ext);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("defaults")) { refused = true; }
        Check(refused && records.SequenceEqual(sys) && strings.SequenceEqual(lang) && routine.SequenceEqual(ext),
            title + " refuses incompatible defaults without mutation");
        TweaksMenu.SetDefaults(sys, lang, offset, 1, 2);
        if (ddr) VoltageExtensions.RestoreDdr(sys, ref lang, ext);
        else VoltageExtensions.RestoreChipset(sys, ref lang, ext);
        Check(ext.SequenceEqual(em.GetData()), title + " original routine restored");
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image.ReplaceModule(em, ext, null);
        image = AwardBios.Load(image.Build(null));
        sys = image.SystemModule.GetData();
        lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        Check(TweaksMenu.ReadDefaults(sys, offset).SequenceEqual(new int?[] { 1, 2 }) &&
            TweaksMenu.ReadItemText(sys, lang, offset).Hidden.SequenceEqual(hidden.Take(4)),
            title + " stock steps, visibility and defaults survive reopening");
    }

    static void TestRomsipEditing(byte[] original, string board)
    {
        var image = AwardBios.Load(original);
        var work = image.GetRomsipTables();
        work[0][0xD0] = (byte)(work[1][0xD0] ^ 1);
        var before = (byte[])work[1].Clone();
        bool rejected = false;
        try { Romsip.CopyTo(work, 0, "2,999"); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected && before.SequenceEqual(work[1]), board + " ROMSIP invalid destination is atomic");
        Romsip.CopyTo(work, 0, "2,2", 0xD7);
        Array.Copy(work[0], 0xD0, before, 0xD0, 8);
        Check(before.SequenceEqual(work[1]) && Romsip.Multiplier(0xD0) == "8x" &&
            Romsip.Multiplier(128) == "11x" && Romsip.Multiplier(255) == "10.5x", board + " ROMSIP single FID copy");
        work[0][4] ^= 1;
        var fsb = work.Select(t => t.Skip(12).Take(4).ToArray()).ToArray();
        Romsip.CopyTo(work, 0, "all");
        Check(work.Select((t,i) => t.Skip(12).Take(4).SequenceEqual(fsb[i]) && t[4] == work[0][4]).All(x => x),
            board + " ROMSIP preserves FSB codes");
        image.ReplaceRomsip(work);
        var saved = AwardBios.Load(image.Build(null));
        Check(Romsip.Join(saved.GetRomsipTables()).SequenceEqual(Romsip.Join(work)), board + " ROMSIP copy survives rebuild");
    }

    /// <summary>The ROMSIP profile hook gets smaller and larger again (an extension taken out, put back) with other code right after it.</summary>
    static void TestRomsipHookRoom(byte[] original)
    {
        var bios = AwardBios.Load(original);
        byte[] sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData(), image = (byte[])original.Clone();
        var list = new byte[] { 16, 0x4F, 1, 0, 0, 0x14, 0, 0, 0xFF, 0, 0, 0, 1, 0, 0, 0, 0 };
        var profile = new RomsipProfiles.Profile { Label = "One", Table = bios.GetRomsipTables()[0] };
        RomsipProfiles.Apply(sys, ext, image, new[] { profile }, 0x4E, 1, false, list);
        var info = RomsipProfiles.Detect(sys, image);
        int after = (info.Block + info.BlockLength + 0x1F) & ~15;
        for (int i = after; i < 0xFFE0; i++) sys[i] = 0xCC;
        byte[] sys0 = (byte[])sys.Clone(), image0 = (byte[])image.Clone();
        RomsipProfiles.SetOverrides(sys, ext, image, null);
        var plain = RomsipProfiles.Detect(sys, image);
        Check(plain.State == RomsipProfiles.HookState.Applied && plain.Overrides == null && plain.Block == info.Block && plain.BlockLength < info.BlockLength &&
            sys.Skip(after).SequenceEqual(sys0.Skip(after)), "The ROMSIP hook shrinks in place when other code follows it");
        RomsipProfiles.SetOverrides(sys, ext, image, list);
        Check(sys.SequenceEqual(sys0) && image.SequenceEqual(image0), "The ROMSIP hook grows back into the same room");
    }

    /// <summary>
    /// Without room at the end of the E000 half the ROMSIP profile hook goes into the zeros below E000:8000h: with table settings, next to the
    /// late writes, taken out again, and through a saved image.
    /// </summary>
    static void TestRomsipLowerRoom(byte[] original)
    {
        var bios = AwardBios.Load(original);
        byte[] sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData(), image = (byte[])original.Clone();
        var list = new byte[] { 16, 0x4F, 1, 0, 0, 0x14, 0, 0, 0xFF, 0, 0, 0, 1, 0, 0, 0, 0 };
        var profile = new[] { new RomsipProfiles.Profile { Label = "One", Table = bios.GetRomsipTables()[0] } };
        var free = RomsipProfiles.Detect(sys, image);
        if (free.PadStart >= 0x8000) for (int i = free.PadStart; i < free.PadEnd - 0x100; i++) sys[i] = 0xCC;    // 256 bytes are left for the late write
        byte[] sys0 = (byte[])sys.Clone(), image0 = (byte[])image.Clone();
        Check(RomsipProfiles.Detect(sys, image).State == RomsipProfiles.HookState.Ready, "ROMSIP profiles have room below E000:8000");
        RomsipProfiles.Apply(sys, ext, image, profile, 0x4E, 1, false, null);
        var plain = RomsipProfiles.Detect(sys, image);
        RomsipProfiles.SetOverrides(sys, ext, image, list);
        var info = RomsipProfiles.Detect(sys, image);
        int index, mask;
        Check(plain.Block < 0x8000 && info.Block == plain.Block && info.State == RomsipProfiles.HookState.Applied && info.Overrides != null &&
            RomsipProfiles.ManualField(sys, out index, out mask) && index == 0x4E && mask == 1, string.Format("ROMSIP hook with a table setting at E000:{0:X4}", info.Block));
        if (LateHook.Detect(sys).State == LateHook.HookState.Ready)
        {
            byte[] before = (byte[])sys.Clone();
            var late = new NftField { CmosIndex = 0x4F, CmosMask = 2 };
            late.Actions.Add(new NftAction { PciAddress = 0x80000190, WriteMask = 1, Multiplier = 1 });
            bool room = true;
            try { LateHook.Apply(sys, new[] { late }); } catch (LateHook.CapacityException) { room = false; }
            if (room)
            {
                Check(RomsipProfiles.Verify(sys, ext, image, null) == null && LateHook.Detect(sys).Fields.Count == 1, "Late write beside it");
                LateHook.Remove(sys);
            }
            Check(sys.SequenceEqual(before), "Late write removed");
        }
        RomsipProfiles.Remove(sys, image);
        Check(sys.SequenceEqual(sys0) && image.SequenceEqual(image0), "ROMSIP hook below E000:8000 removed");
    }

    /// <summary>ROMSIP profiles taken out and put back with the splash screen switch behind them, as every edit of the profiles does.</summary>
    static void TestRomsipBesideSplash(byte[] original)
    {
        var bios = AwardBios.Load(original);
        byte[] sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData(), image = (byte[])original.Clone();
        var list = new byte[] { 16, 0x4F, 1, 0, 0, 0x14, 0, 0, 0xFF, 0, 0, 0, 1, 0, 0, 0, 0 };
        Func<int, List<RomsipProfiles.Profile>> make = n => Enumerable.Range(0, n).Select(k =>
        {
            var table = (byte[])bios.GetRomsipTables()[0].Clone();
            table[0x20] = (byte)(k + 1);
            return new RomsipProfiles.Profile { Label = "Table " + k, Table = table };
        }).ToList();
        // Leave only the room for the two profiles, the switch and a little more
        byte[] trial = (byte[])sys.Clone(), trialImage = (byte[])image.Clone();
        var free = RomsipProfiles.Detect(sys, image);
        RomsipProfiles.Apply(trial, ext, trialImage, make(2), 0x4E, 15, false, list);
        int used = free.PadEnd - RomsipProfiles.Detect(trial, trialImage).BlockLength - 0x90;
        for (int i = free.PadStart; i < used; i++) sys[i] = 0xCC;
        RomsipProfiles.Apply(sys, ext, image, make(2), 0x4E, 15, false, list);
        var first = RomsipProfiles.Detect(sys, image);
        SplashLogo.SetGate(sys, 0x5A, 4);
        int stub = SplashLogo.Detect(sys).Stub;
        byte[] sys0 = (byte[])sys.Clone(), image0 = (byte[])image.Clone();
        RomsipProfiles.Remove(sys, image);
        var empty = RomsipProfiles.Detect(sys, image);
        Check(stub > first.Block && empty.State == RomsipProfiles.HookState.Ready, "ROMSIP profiles can be added again with the splash screen switch behind their room");
        RomsipProfiles.Apply(sys, ext, image, make(2), 0x4E, 15, false, list);
        Check(sys.SequenceEqual(sys0) && image.SequenceEqual(image0), "ROMSIP profiles go back into the same room");

        // Too many for the room in front of the switch
        RomsipProfiles.Apply(sys, ext, image, make(8), 0x4E, 15, false, list);
        var more = RomsipProfiles.Detect(sys, image);
        var splash = SplashLogo.Detect(sys);
        Check(more.State == RomsipProfiles.HookState.Applied && more.Profiles.Count == 8 && more.Overrides != null && splash.HasGate && splash.Index == 0x5A && splash.Mask == 4 &&
            splash.StubEnd <= more.Block, "More ROMSIP profiles beside the splash screen switch");
    }

    static void TestPageAllocation(byte[] original, string board, int host)
    {
        TestRomsipEditing(original, board);
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(original);
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var em = image.Modules.Single(m => m.TypeId == 0x407F);
            var sys = image.SystemModule.GetData();
            var lang = lm.GetData();
            var ext = em.GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            var reserved = SetupTabs.Detect(sys, lang, ext).Select(t => t.Page).ToList();
            if (board == "NF7")
            {
                TestVoltage(original, true);
                TestVoltage(original, false);
            }
            if (reserved.Count == 0)
            {
                var copy = sys.ToArray();
                var ui = new SetupScreenUi();
                ui.SetModel(SetupScreen.Load(copy, lang, ext), false);
                int page = ui.Page;
                int off = ui.SelectedLine().Item.Offset;
                ui.Key(UiKey.Enter);
                Check(ui.Page != page, board + " normal submenu opens");
                TweaksMenu.SetStatus(copy, lang, off, TweaksMenu.ItemStatus.ShowOnly);
                ui.SetModel(SetupScreen.Load(copy, lang, ext), false);
                ui.Key(UiKey.Enter);
                Check(ui.Page == page, board + " show-only submenu stays closed");
            }
            var visible = SetupScreen.Load(sys, lang, ext).Tabs.Select(t => t.Page).ToList();
            if (visible.Count > 0)
                Check(reserved.Contains(13) && !visible.Contains(13), board + " inactive tab in source");
            TweaksMenu.Relocate(sys, ext);
            var before = TweaksMenu.Detect(sys, lang);
            TestMarkCompaction(board, (byte[])sys.Clone(), (byte[])lang.Clone(), ext);
            TestSettingRestore(board, (byte[])sys.Clone(), (byte[])lang.Clone(), ext);
            TestSettingEdits(board, image, (byte[])sys.Clone(), (byte[])lang.Clone(), ext);
            int[] ids = new int[2];
            for (int k = 0; k < ids.Length; k++)
            {
                TweaksMenu.AddSubmenu(sys, ref lang, host, "Extra " + k);
                ids[k] = TweaksMenu.SelectedPage;
                TweaksMenu.EnsureNotEmpty(sys, ref lang, ids[k]);
            }
            Check(ids.Distinct().Count() == 2 && !ids.Intersect(reserved).Any(), board + " page allocation excludes tab IDs");
            TestFullPlaceholders(board, image, (byte[])sys.Clone(), (byte[])lang.Clone(), ext, ids);
            int entry = before.RangeStart;
            bool gap = !TweaksMenu.GetBlankLineAbove(sys, entry);
            TweaksMenu.SetBlankLineAbove(sys, lang, entry, gap);
            TweaksMenu.SetStatus(sys, lang, entry + TweaksMenu.RecordSize, TweaksMenu.ItemStatus.ShowOnly);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.ReplaceModule(em, ext, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            var after = TweaksMenu.Detect(sys, lang);
            Check(after.Relocated && after.OldStart == before.OldStart &&
                TweaksMenu.GetBlankLineAbove(sys, entry) == gap &&
                TweaksMenu.GetStatus(sys, entry + TweaksMenu.RecordSize) == TweaksMenu.ItemStatus.ShowOnly &&
                (after.ExtraRange || (after.StockRecords.Contains(entry) &&
                    after.StockRecords.Contains(entry + TweaksMenu.RecordSize))),
                board + " editable flags preserve relocation and record ownership");
            Check(after.Unsupported == null && after.Relocated && after.MainPage == before.MainPage &&
                after.RangeStart == before.RangeStart && after.RangeEntry == before.RangeEntry &&
                after.FreeRecords == before.FreeRecords - 4 &&
                ids.All(id => after.CustomPages.Any(c => c.Page == id && c.HostPage == host)) &&
                SetupScreen.Load(sys, lang, ext).Tabs.Select(t => t.Page).SequenceEqual(visible),
                board + " page allocation preserves range, custom pages and visible tabs after reopening");
        }
    }

    static TweaksMenu.ItemDef ExampleSetting(int mask)
    {
        var def = new TweaksMenu.ItemDef { Name = "Example " + mask, CmosIndex = 0x70, CmosMask = mask, Row = 1 };
        def.Options.AddRange(new[] { "Auto", "On" });
        return def;
    }

    static void TestSettingEdits(string board, AwardBios original, byte[] sys, byte[] lang, byte[] ext)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            TweaksMenu.SelectedPage = 1;
            var def = ExampleSetting(3);
            def.Options.Add("Off");
            int offset = TweaksMenu.WriteItem(sys, ref lang, -1, def);
            var hidden = new[] { false, true, false };
            TweaksMenu.SetOptionsHidden(sys, ref lang, offset, hidden);
            TweaksMenu.SetSubItem(sys, ref lang, offset, true);
            var records = (byte[])sys.Clone();
            var labels = (byte[])lang.Clone();
            def.KeyInMax = 2;
            def.Name = "Must not change";
            bool refused = false;
            try { TweaksMenu.WriteItem(sys, ref lang, offset, def); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("hidden options")) { refused = true; }
            Check(refused && records.SequenceEqual(sys) && labels.SequenceEqual(lang),
                board + " custom setting rejects hidden numeric conversion without mutation");
            def.KeyInMax = 0;
            int size = 0;
            for (int i = 0; i < 220; i++)
            {
                def.Name = "Renamed " + i.ToString("D3");
                TweaksMenu.WriteItem(sys, ref lang, offset, def);
                if (i == 0) size = lang.Length;
            }
            Check(lang.Length == size, board + " custom setting reuses storage across 220 renames");
            foreach (bool help in new[] { false, true })
            {
                for (int i = 0; i < 220; i++)
                {
                    if (help) def.Help = "Help " + i.ToString("D3");
                    else def.Options[1] = "On" + i.ToString("D3");
                    TweaksMenu.WriteItem(sys, ref lang, offset, def);
                    if (i == 1) size = lang.Length;
                }
                Check(lang.Length == size, board + " custom setting reuses " + (help ? "help" : "option") + " storage");
            }
            var image = AwardBios.Load(original.Build(null));
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x4029), lang, null);
            image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x407F), ext, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var text = TweaksMenu.ReadItemText(sys, lang, offset);
            Check(text.Name == def.Name && text.Help == def.Help && text.Options[1] == def.Options[1] &&
                text.Hidden.SequenceEqual(hidden) && TweaksMenu.IsSubItem(sys, lang, offset),
                board + " custom setting label, indentation and visibility survive reopening");
            TweaksMenu.SetOptionsHidden(sys, ref lang, offset, new bool[3]);
            def.KeyInMax = 2;
            TweaksMenu.WriteItem(sys, ref lang, offset, def);
            Check(TweaksMenu.IsKeyIn(sys, offset), board + " custom setting allows conversion after revealing options");
            var oldSys = (byte[])sys.Clone();
            TweaksMenu.SetKeyIn(sys, ref lang, offset, true, 2);
            Check(TweaksMenu.ItemKind(sys, offset) == 3, board + " two-digit entry");
            TweaksMenu.SetKeyIn(sys, ref lang, offset, true, 3);
            Check(sys.SequenceEqual(oldSys), board + " three-digit entry restores original bytes");
        }
    }

    static void TestSettingRestore(string board, byte[] sys, byte[] lang, byte[] ext)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            TweaksMenu.SelectedPage = 1;
            int offset = TweaksMenu.WriteItem(sys, ref lang, -1, ExampleSetting(1), ext: ext);
            TweaksMenu.MoveToPage(sys, lang, offset, 0);
            var hidden = AwardSetup.Parse(sys, lang).Items.Single(i => i.Offset == offset);
            var state = TweaksMenu.Detect(sys, lang);
            Check(hidden.Page == 0 && state.IsSetting(hidden, true) && !state.RequiresCustomPage(hidden) &&
                state.CustomPages.Count == 0, board + " hidden setting can choose a stock destination");
            TweaksMenu.MoveToPage(sys, lang, offset, 1);
            Check(AwardSetup.Parse(sys, lang).Items.Single(i => i.Offset == offset).Page == 1,
                board + " hidden setting returns to its stock page");
        }
    }

    static void TestFullPlaceholders(string board, AwardBios original, byte[] sys, byte[] lang, byte[] ext, int[] pages)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            var state = TweaksMenu.Detect(sys, lang);
            // MSI is full already. Bound the other two scratch ranges after the safety margin.
            if (state.FreeRecords > 0) sys[0x10000 + state.RangeEnd + TweaksMenu.Margin] = 1;
            Check(TweaksMenu.Detect(sys, lang).FreeRecords == 0, board + " full placeholder fixture");
            var slots = pages.Select(page => AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == page).Offset).ToArray();
            TweaksMenu.SelectedPage = pages[0];
            int first = TweaksMenu.WriteItem(sys, ref lang, -1, ExampleSetting(1), ext: ext);
            Check(first == slots[0] && TweaksMenu.IsLabelLine(sys, slots[1]) &&
                TweaksMenu.Detect(sys, lang).RangeEnd == state.RangeEnd, board + " full placeholder reused without shifting neighbors");
            TweaksMenu.SelectedPage = pages[1];
            var set = new TweakSet();
            set.Settings.Add(new TweakSetting { Item = ExampleSetting(2) });
            set.ApplyTo(sys, ref lang, new NftRom(), ApplyMode.Replace, ext);
            var image = AwardBios.Load(original.Build(null));
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x4029), lang, null);
            image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x407F), ext, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var items = AwardSetup.Parse(sys, lang).Items;
            var after = TweaksMenu.Detect(sys, lang);
            Check(after.RangeEnd == state.RangeEnd && after.CustomPages.Count == 2 &&
                Enumerable.Range(0, 2).All(k => items.Any(i => i.Offset == slots[k] && i.Page == pages[k] &&
                    i.Name.Trim() == "Example " + (k + 1) && after.IsSetting(i, true))),
                board + " full placeholder edits and set import survive reopening");
        }
    }

    static void TestMarkCompaction(string board, byte[] sys, byte[] lang, byte[] ext)
    {
        int kept = TweaksMenu.AddLabelLine(sys, ref lang, 1, "Keep");
        int removed = TweaksMenu.AddLabelLine(sys, ref lang, 1, "Duplicate");
        int last = TweaksMenu.AddLabelLine(sys, ref lang, 1, "Duplicate");
        var ui = new SetupScreenUi();
        ui.SetModel(SetupScreen.Load(sys, lang, ext), false);
        ui.GoTo(1);
        foreach (int offset in new[] { kept, removed, last })
        {
            ui.SelectOffset(offset);
            ui.ToggleMark();
        }
        ui.SetModel(SetupScreen.Load(sys, lang, ext), true);
        Check(ui.Marked.SetEquals(new[] { kept, removed, last }), board + " marks survive unchanged refresh");
        TweaksMenu.RemoveItem(sys, lang, ext, removed);
        ui.SetModel(SetupScreen.Load(sys, lang, ext), true);
        Check(ui.Model.Items.Any(i => i.Offset == removed && i.Name.Trim() == "Duplicate") &&
            ui.Marked.SetEquals(new[] { kept }), board + " marks never transfer after compaction");
    }

    static void TestRefresh(byte[] original, string board, int parent, int value, int child, bool disabled)
    {
        var image = AwardBios.Load(original);
        var sys = image.SystemModule.GetData();
        var lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        var model = SetupScreen.Load(sys, lang, ext);
        var ui = new SetupScreenUi();
        ui.SetModel(model, false);
        var target = model.Items.Single(i => i.Offset == child);
        Check(target.Disabled != disabled, board + " dependency differs from test value at startup");
        model.SetValue(model.Items.Single(i => i.Offset == parent), value);
        Check(target.Disabled == disabled, board + " dependency follows parent");
        var next = SetupScreen.Load(sys, lang, ext);
        ui.SetModel(next, true);
        Check(next.Value(next.Items.Single(i => i.Offset == parent)) == value &&
            next.Items.Single(i => i.Offset == child).Disabled == disabled,
            board + " dependency survives emulator refresh");
        var st = TweaksMenu.Detect(sys, lang);
        Check(st.Tabbed == model.Tabbed && st.IsMenu(st.MainPage) == !model.Tabbed,
            board + " editor and preview agree on menu type");
        TestNavigationRefresh(board, sys, lang, ext);
    }

    static void TestNavigationRefresh(string board, byte[] sys, byte[] lang, byte[] ext)
    {
        var screen = SetupScreen.Load(sys, lang, ext);
        var ui = new SetupScreenUi();
        ui.SetModel(screen, false);
        ui.Draw();
        var first = ui.SelectedLine().Item;
        ui.Click(23, 2, true);
        if (ui.OnMain) ui.Click(3, 40, true);
        Check(ui.Page == screen.MainPage && !ui.PopupOpen && ui.SelectedLine().Item == first,
            board + " navigation ignores double-clicks outside menu entries");
        if (!screen.Tabbed)
        {
            ui.Click(3, 2, true);
            Check(first.OpensPage && ui.Page == first.Target, board + " navigation opens a clicked entry");
        }

        var entry = screen.Items.Single(i => i.OpensPage && i.Target == 4);
        ui.GoTo(4);
        int selected = ui.SelectedLine().Item.Offset;
        TweaksMenu.MoveToPage(sys, lang, entry.Offset, 2);
        ui.SetModel(SetupScreen.Load(sys, lang, ext), true);
        Check(ui.Page == 4 && ui.SelectedLine().Item.Offset == selected, board + " navigation retains child selection");
        ui.Key(UiKey.Escape);
        Check(entry.Page != 2 && ui.Page == 2, board + " navigation follows moved submenu after refresh");
        if (!screen.Tabbed)
        {
            ui.Key(UiKey.Escape);
            Check(ui.OnMain, board + " navigation returns through the classic menu");
        }
    }

    static byte[][] SetupModules(AwardBios image)
    {
        return new[] { image.SystemModule.GetData(), image.Modules.Single(m => m.TypeId == 0x4029).GetData(), image.Modules.Single(m => m.TypeId == 0x407F).GetData() };
    }

    static byte[] WithSetupModules(byte[] original, byte[][] data)
    {
        var image = AwardBios.Load(original);
        image.ReplaceModule(image.SystemModule, data[0], null);
        image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x4029), data[1], null);
        image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x407F), data[2], null);
        return image.Build(null);
    }

    static void ToTabs(byte[][] d)
    {
        ClassicTabs.Apply(d[0], d[1], ref d[2]);
        LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
    }

    static List<string> ToMenu(byte[][] d)
    {
        var log = ClassicTabs.Remove(d[0], d[1], ref d[2]);
        LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
        return log;
    }

    static bool SameModules(byte[][] a, byte[][] b) { return a.Zip(b, (x, y) => x.SequenceEqual(y)).All(x => x); }

    static bool Refused(Action work)
    {
        try { work(); return false; }
        catch (InvalidOperationException) { return true; }
    }

    /// <summary>The classic main menu made into tabs and back, without and with edits in between.</summary>
    static void TestClassicTabs(byte[] original, string board)
    {
        var before = LayoutFormat.Current;
        try
        {
            using (new TweaksMenu.PageSelectionEdit())
            {
                byte[][] stock = SetupModules(AwardBios.Load(original)), d = SetupModules(AwardBios.Load(original));
                LayoutFormat.Current = LayoutFormat.FromAwardext(stock[2]);
                var classic = SetupScreen.Load(stock[0], stock[1], stock[2]);
                int menu = classic.MainPage;
                var opened = classic.Lines(menu).Where(l => l.Item.Target != 0).Select(l => l.Item.Target).ToList();
                var actions = classic.Lines(menu).Where(l => l.Item.Target == 0).Select(l => l.Item.Name).ToList();

                ToTabs(d);
                var image = AwardBios.Load(WithSetupModules(original, d));
                Check(SameModules(SetupModules(image), d) && ClassicTabs.Read(d[2]) != null, board + " tabs survive a rebuild");
                var screen = SetupScreen.Load(d[0], d[1], d[2]);
                int exit = screen.Tabs.Last().Page;
                Check(screen.ClassicTabs && !screen.StockTabs && screen.Tabs.Select(t => t.Page).Take(opened.Count).SequenceEqual(opened) &&
                    screen.Tabs.Last().Label == "Exit" && screen.Tabs.Sum(t => t.Label.Length + 2) <= 78 &&
                    screen.Lines(exit).Select(l => l.Item.Name).SequenceEqual(actions) &&
                    screen.Palette.SequenceEqual(classic.Palette) && !screen.Pages().Any(p => p.Key == menu),
                    board + " tabs: every page of the main menu and Exit");
                var ui = new SetupScreenUi();
                ui.SetModel(screen, false);
                var seen = new List<int>();
                for (int i = 0; i < screen.Tabs.Count; i++) { ui.Draw(); seen.Add(ui.Page); ui.Key(UiKey.Right); }
                Check(seen.SequenceEqual(screen.Tabs.Select(t => t.Page)) && ui.Page == opened[0], board + " tabs in the Setup screen");
                var state = TweaksMenu.Detect(d[0], d[1]);
                Check(state.Tabbed && state.MainPage == menu && state.IsMenu(menu) && !state.IsMenu(exit) && state.Pages.All(p => p.Id != menu) &&
                    state.Pages.Any(p => p.Id == exit), board + " tabs hide the main menu from the editor");
                Check(Refused(() => ClassicTabs.Apply(d[0], d[1], ref d[2])) && Refused(() => SetupTabs.Add(d[0], ref d[1], "More")),
                    board + " tabs can't be added twice");
                Check(ToMenu(d).Count == 0 && SameModules(d, stock), board + " classic menu restored byte for byte");

                // the same edits with and without tabs end in the same image
                byte[][] plain = SetupModules(AwardBios.Load(original));
                int host = opened[0];
                Action<byte[][]> edit = x =>
                {
                    TweaksMenu.SelectedPage = 0;
                    if (!TweaksMenu.Detect(x[0], x[1]).Relocated) TweaksMenu.Relocate(x[0], x[2]);
                    TweaksMenu.AddSubmenu(x[0], ref x[1], host, "More settings");
                    int page = TweaksMenu.SelectedPage;
                    TweaksMenu.EnsureNotEmpty(x[0], ref x[1], page);
                    TweaksMenu.AddLabelLine(x[0], ref x[1], page, "Heading");
                    var moved = AwardSetup.Parse(x[0], x[1]).Items.First(i => i.Page > 0 && i.Page != menu && i.Page != host && i.SubPage != 0);
                    TweaksMenu.MoveToPage(x[0], x[1], moved.Offset, host);
                };
                edit(plain);
                ToTabs(d);
                edit(d);
                Check(SetupScreen.Load(d[0], d[1], d[2]).Tabs.Count == opened.Count + 1 && !SameModules(d, plain), board + " pages edited with tabs");
                ToMenu(d);
                Check(SameModules(d, plain), board + " edits on the tabs stay when the menu comes back");

                // the main menu can't hold settings; entries put on the Exit tab go to the menu
                ToTabs(d);
                exit = ClassicTabs.Read(d[2]).ExitPage;
                TweaksMenu.SelectedPage = 0;
                TweaksMenu.AddSubmenu(d[0], ref d[1], exit, "Late page");
                TweaksMenu.EnsureNotEmpty(d[0], ref d[1], TweaksMenu.SelectedPage);
                int setting = AwardSetup.Parse(d[0], d[1]).Items.First(i => i.Page == opened[2] && i.UsesCmos && i.SubPage == 0).Offset;
                TweaksMenu.MoveToPage(d[0], d[1], setting, exit);
                var kept = d.Select(x => x.ToArray()).ToArray();
                Check(Refused(() => ToMenu(d)) && SameModules(d, kept), board + " a setting on the Exit tab stops the way back");
                TweaksMenu.MoveToPage(d[0], d[1], setting, opened[2]);
                Check(ToMenu(d).Count == 1 && SetupScreen.Load(d[0], d[1], d[2]).Lines(menu).Last().Item.Name.Trim() == "Late page" &&
                    ClassicTabs.Read(d[2]) == null && d[2].SequenceEqual(plain[2]), board + " an entry on the Exit tab moves to the menu");

                // a rearranged menu: its action lines are on a page of their own, which is the Exit tab then
                TweaksMenu.SelectedPage = 0;
                var own = plain.Select(x => x.ToArray()).ToArray();
                TweaksMenu.AddSubmenu(own[0], ref own[1], menu, "Exit");
                int ownExit = TweaksMenu.SelectedPage;
                TweaksMenu.EnsureNotEmpty(own[0], ref own[1], ownExit);
                foreach (var line in SetupScreen.Load(own[0], own[1], own[2]).Lines(menu).Where(l => l.Item.Target == 0).ToList())
                    TweaksMenu.MoveToPage(own[0], own[1], line.Item.Offset, ownExit);
                var arranged = own.Select(x => x.ToArray()).ToArray();
                ToTabs(own);
                Check(ClassicTabs.Read(own[2]).ExitPage == 0 &&
                    SetupScreen.Load(own[0], own[1], own[2]).Tabs.Select(t => t.Page).SequenceEqual(opened.Concat(new[] { ownExit })),
                    board + " a menu with its own Exit page becomes tabs without another one");
                int hidden = AwardSetup.Parse(own[0], own[1]).Items.First(i => i.Page == opened[2] && i.UsesCmos && i.SubPage == 0).Offset;
                TweaksMenu.MoveToPage(own[0], own[1], hidden, 0);
                TweaksMenu.MoveToPage(arranged[0], arranged[1], hidden, 0);
                Check(ToMenu(own).Count == 0 && SameModules(own, arranged), board + " a menu with its own Exit page comes back, hidden items too");
            }
        }
        finally { LayoutFormat.Current = before; }
    }

    /// <summary>A Setup extension built while the tabs are on is the same as one built on the classic menu.</summary>
    static byte[] TestClassicTabsExtension(byte[] original, string board)
    {
        var source = TweaksMenu.PageModuleSource;
        var before = LayoutFormat.Current;
        try
        {
            var field = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Setting", Help = "", CmosIndex = 0x4F, CmosMask = 1 } };
            field.Item.Options.AddRange(new[] { "Off", "On" });
            Func<byte[], byte[]> build = image => ExtensionLab.Validate(image, new TweakSet { Name = "Extension page", Settings = { field } }, 1, AwardBios.TableRomTemplate, 0).Image;
            var plain = AwardBios.Load(build(original));
            var d = SetupModules(AwardBios.Load(original));
            LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
            ToTabs(d);
            byte[] built = build(WithSetupModules(original, d));
            var tabbed = AwardBios.Load(built);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(tabbed);
            d = SetupModules(tabbed);
            LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
            var launcher = SetupScreen.Load(d[0], d[1], d[2]).Items.Single(i => i.Extension != null);
            Check(launcher.Page == 1 && !launcher.ExtensionTabbed, board + " Setup extension on a tab");
            // the page draws the bar when the page that opened it has one
            Check(launcher.ExtensionBar, board + " Setup extension can draw the selection bar");
            var live = AwardSetupScreen.Load(tabbed);
            Func<int, bool> bar = r => { var s = live.Draw(); return Enumerable.Range(1, 51).All(c => s.Bg[r, c].Equals(s.Bg[r, 1])) &&
                !s.Bg[r, 1].Equals(s.Bg[2, 1]) && !s.Bg[r, 54].Equals(s.Bg[r, 1]); };
            Func<int, string> row = r => { var s = live.Draw(); return new string(Enumerable.Range(0, 80).Select(c => s.Ch[r, c]).ToArray()); };
            Func<bool> found = () => Enumerable.Range(3, 19).Any(r => row(r).Contains("Extension page") && bar(r));
            for (int tab = 0; tab < 12 && !found(); tab++)
            {
                if (tab > 0) live.Press(0x4D00);
                for (int i = 0; i < 40 && !found(); i++) live.Press(0x5000);
            }
            live.Press(0x1C0D);
            Check(row(3).Contains("[Off]") && bar(3), board + " Setup extension has the bar on converted tabs");
            ToMenu(d);
            Check(SameModules(d, SetupModules(plain)) &&
                TweaksMenu.PageModuleOf(tabbed).SequenceEqual(TweaksMenu.PageModuleOf(plain)), board + " Setup extension stays when the menu comes back");
            return built;
        }
        finally { TweaksMenu.PageModuleSource = source; LayoutFormat.Current = before; }
    }

    static void TestTabChanges(byte[] original, string library)
    {
        var cpcOff = WithCpcOff(original);
        var hook = AwardBios.Load(cpcOff);
        Check(hook.CommandRateHookInfo.State == CommandRateHook.HookState.Ready &&
            hook.CommandRateHookInfo.Sites.Select(s => s.Offset).SequenceEqual(new[] { 0x6D270, 0x755DE }),
            "ASUS both Command Rate sites");
        hook.SetCommandRateHook(true, 0x40, 1);
        hook = AwardBios.Load(hook.Build(null));
        Check(hook.CommandRateHookInfo.State == CommandRateHook.HookState.Applied, "ASUS Command Rate survives reopening");
        hook.SetCommandRateHook(false);
        Check(hook.Build(null).SequenceEqual(cpcOff), "ASUS Command Rate removal restores original image");
        foreach (bool tab in new[] { false, true })
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(original);
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var em = image.Modules.Single(m => m.TypeId == 0x407F);
            var ext = em.GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            TweaksMenu.Relocate(sys, ext);
            if (tab) TweaksMenu.SelectedPage = SetupTabs.Add(sys, ref lang, "Tweaks");
            else TweaksMenu.AddSubmenu(sys, ref lang, 2, "Tweaks");
            int page = TweaksMenu.SelectedPage;
            TweaksMenu.EnsureNotEmpty(sys, ref lang, page);
            int line = AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == page).Offset;
            var set = TweakSet.FromXml(File.ReadAllText(Path.Combine(library, "..", "src", "NF2BiosTool", "Tests", "MemoryCommandRate.nf2tweaks")));
            var rom = NftRom.Parse(File.ReadAllBytes(Path.Combine(library, "ROM", "NF2_OROM_v2.0_table.bin")));
            TweakSet.PruneRom(sys, lang, rom);
            if (!tab)
            {
                var previous = sys.ToArray();
                var strings = lang.ToArray();
                var legacy = NftRom.Parse(rom.Build());
                set.ApplyTo(previous, ref strings, legacy, ApplyMode.Merge);
                TweaksMenu.SetStatus(previous, strings, line, TweaksMenu.ItemStatus.Hidden);
                var pinned = previous.Skip(0x13770).Take(25).ToArray();
                TweaksMenu.RemoveItem(previous, strings, ext, line);
                Check(pinned.SequenceEqual(previous.Skip(0x13770).Take(25)) &&
                    AwardSetup.Parse(previous, strings).Items.Count(i => i.Page == page) == set.Settings.Count,
                    "ASUS existing hidden placeholder removed without shifting pinned record");
            }
            set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge, ext);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.ReplaceModule(em, ext, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var screen = SetupScreen.Load(sys, lang, image.Modules.Single(m => m.TypeId == 0x407F).GetData());
            var items = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page).ToList();
            TweaksMenu.SelectedPage = 2;
            var choices = TweaksMenu.Detect(sys, lang).CommandRateChoices(AwardSetup.Parse(sys, lang));
            Check(choices.Any(i => i.Page == page && i.Name.Contains("Command Rate")),
                "ASUS Command Rate choice from another " + (tab ? "tab" : "submenu"));
            Check(items.Count == set.Settings.Count && items.Any(i => i.Offset == line) &&
                items.All(i => i.Name.Trim() != TweaksMenu.PlaceholderLabel), "ASUS placeholder reused on " + (tab ? "tab" : "submenu"));
            if (tab) Check(screen.Tabs.Select(t => t.Page).SequenceEqual(new[] { 2, 8, 11, 12, 1, page, 10 }) &&
                screen.Tabs[5].Label == "Tweaks", "ASUS custom tab survives reopening before Exit");
            else Check(screen.Items.Any(i => i.Page == 2 && i.OpensPage && i.Target == page), "ASUS Main submenu survives reopening");
        }
    }

    static void TestTabRemoval(byte[] original)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(original);
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var em = image.Modules.Single(m => m.TypeId == 0x407F);
            var ext = em.GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            TweaksMenu.Relocate(sys, ext);
            var before = (byte[])sys.Clone();
            var stock = SetupTabs.Detect(sys, lang, ext);
            Check(stock.All(t => !t.Added), "ASUS stock tabs are not removable");
            Func<int[]> added = () => SetupTabs.Detect(sys, lang, ext).Where(t => t.Added).Select(t => t.Page).ToArray();
            Action<int, string> refuse = (p, what) =>
            {
                var copy = (byte[])sys.Clone();
                var strings = lang;
                bool refused = false;
                try { TweaksMenu.RemovePage(copy, ref strings, ext, p); }
                catch (ArgumentException) { refused = true; }
                catch (InvalidOperationException) { refused = true; }
                Check(refused && copy.SequenceEqual(sys) && strings.SequenceEqual(lang), what);
            };
            refuse(stock[1].Page, "ASUS stock tab removal refused");

            // two tabs, each with a setting; removing the first keeps the second one's label
            int one = SetupTabs.Add(sys, ref lang, "A1");
            int two = SetupTabs.Add(sys, ref lang, "B2");
            Check(added().OrderBy(p => p).SequenceEqual(new[] { one, two }.OrderBy(p => p)), "ASUS added tabs are recognized");
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.ReplaceModule(em, ext, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            Check(added().Length == 2, "ASUS added tabs are recognized after reopening");

            TweaksMenu.HeldPage = one;
            try { refuse(one, "ASUS tab that holds the extension entry stays"); }
            finally { TweaksMenu.HeldPage = 0; }
            int entry = AwardSetup.Parse(sys, lang).Items.First(i => i.SubPage == 4).Offset;
            int home = AwardSetup.Parse(sys, lang).Items.Single(i => i.Offset == entry).Page;
            var saved = (byte[])sys.Clone();
            TweaksMenu.MoveToPage(sys, lang, entry, one);
            refuse(one, "ASUS tab with a stock entry on it stays (page " + home + ")");
            sys = saved;

            TweaksMenu.RemovePage(sys, ref lang, ext, one);
            var tabs = SetupTabs.Detect(sys, lang, ext);
            Check(tabs.Count == stock.Count + 1 && tabs.Single(t => t.Added).Page == two && tabs.Single(t => t.Added).Label == "B2",
                "ASUS removing one tab keeps the other and its label");
            Check(!AwardSetup.Parse(sys, lang).Items.Any(i => i.Page == one), "ASUS removed tab leaves no lines");

            // taking the last line off (as in the setup screen) frees the slot too
            int line = AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == two).Offset;
            TweaksMenu.RemoveItem(sys, lang, ext, line);
            TweaksMenu.EnsureNotEmpty(sys, ref lang, two);
            Check(sys.SequenceEqual(before), "ASUS removing all added tabs restores the system BIOS");

            // a slot left behind by an earlier version is used again
            int slots = 0;
            for (; slots < 6; slots++)
            {
                int p;
                try { p = SetupTabs.Add(sys, ref lang, "T"); }
                catch (InvalidOperationException) { break; }
                TweaksMenu.RemoveItem(sys, lang, ext, AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == p).Offset);
            }
            Check(slots == 6 && added().Length == 1, "ASUS abandoned tab slots are reused");
        }
    }

    /// <summary>
    /// The highlight bar on a stock setup: only the colours of the selected row change in the board's own Setup, the preview shows
    /// the same row, and switching it off, also around a conversion to tabs, gives back the bytes from before.
    /// </summary>
    /// <summary>
    /// Items the BIOS hides at boot: keeps one visible, then all, then none, and runs the POST of each rebuilt image to see which
    /// ones it hides. count = how many the image must have, -1 = any, and it may have no list.
    /// </summary>
    static void TestBootHidden(byte[] original, string board, int count = -1)
    {
        var format = LayoutFormat.Current;
        try
        {
            var stock = SetupModules(AwardBios.Load(original));
            var list = BootHiddenItems.Find(stock[0], stock[2]);
            if (list == null && count < 0) { Console.WriteLine("  no list of items hidden at boot"); return; }
            Check(list != null && list.Hidden.Count > 0 && (count < 0 || list.Hidden.Count == count && list.Visible.Count == 0), board + " list of items hidden at boot");
            var all = list.Hidden.Concat(list.Visible).ToList();
            var names = SetupScreen.Load(stock[0], stock[1], stock[2]).Items.Where(i => i.HiddenAtBoot || i.KeptVisible).ToList();
            Check(names.Count == all.Count, board + " shows which items are hidden at boot: " + string.Join(", ", names.Select(i => i.Name.Trim())));

            var d = stock.Select(x => x.ToArray()).ToArray();
            Action<string> post = what =>
            {
                var now = BootHiddenItems.Find(d[0], d[2]);
                var model = SetupScreen.Load(d[0], d[1], d[2]);
                Check(all.All(o => now.Hidden.Contains(o) != now.Visible.Contains(o)) && now.Hidden.Count + now.Visible.Count == all.Count &&
                    model.Items.All(i => i.HiddenAtBoot == now.Hidden.Contains(i.Offset) && i.KeptVisible == now.Visible.Contains(i.Offset)), board + " list with " + what);
                Check(d[0].SequenceEqual(stock[0]) && d[1].SequenceEqual(stock[1]) && d[2].Length == stock[2].Length &&
                    d[2].Where((x, i) => x != stock[2][i]).Count() <= 2 * (all.Count + 1), board + " changes the list only");
                var bios = AwardBios.Load(WithSetupModules(original, d));
                var before = TweaksMenu.PageModuleSource;
                try
                {
                    TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
                    var startup = AwardSetupScreen.Load(bios).Startup();
                    startup.EnterSetup();
                    startup.Run(false);
                    var wrong = all.Where(o => ((startup.Memory(0xF0000 + o) & 8) != 0) != (now.Hidden.Contains(o) || (d[0][0x10000 + o] & 8) != 0)).ToList();
                    Check(startup.Variables != null && wrong.Count == 0, board + " POST hides what the list says with " + what + string.Concat(wrong.Select(o => " " + o.ToString("X4"))));
                }
                finally { TweaksMenu.PageModuleSource = before; }
            };
            BootHiddenItems.Set(d[0], d[2], list.Visible, false);
            post("all hidden");
            BootHiddenItems.Set(d[0], d[2], new[] { all[0] }, true);
            post("one kept visible");
            BootHiddenItems.Set(d[0], d[2], all, true);
            post("all kept visible");
            BootHiddenItems.Set(d[0], d[2], new[] { all[all.Count / 2], all[1] }, false);
            post("two hidden again");
            BootHiddenItems.Set(d[0], d[2], all, false);
            post("all hidden again");
            var same = d.Select(x => x.ToArray()).ToArray();
            bool refused = false;
            try { BootHiddenItems.Set(d[0], d[2], new[] { all[0] + 1 }, true); } catch (InvalidOperationException) { refused = true; }
            Check(refused && Enumerable.Range(0, 3).All(m => d[m].SequenceEqual(same[m])), board + " leaves other items alone");
        }
        finally { LayoutFormat.Current = format; }
    }

    /// <summary>Converted setups have the frame, title, tab bar and key lines of the ASUS ones: palette role and line character of each cell.</summary>
    static void TestTabsLook(byte[] original, string board)
    {
        var before = LayoutFormat.Current;
        try
        {
            byte[][] d = SetupModules(AwardBios.Load(original));
            LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
            var stock = d.Select(x => x.ToArray()).ToArray();
            string reason;
            if (ClassicTabs.Plan(d[0], d[1], d[2], out reason) == null) return;
            ToTabs(d);
            // a palette that tells the roles apart
            int colors = BiosInfo.SetupColorsAt(d[0], d[2]);
            for (int i = 0; i < 8; i++) d[0][colors + i] = (byte)(i << 4 | 8 + i);
            var model = SetupScreen.Load(d[0], d[1], d[2]);
            var live = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
            var preview = new SetupScreenUi();
            preview.SetModel(model, false);
            Func<SetupText, bool, string> wrong = (s, tab) =>
            {
                for (int r = 0; r < 25; r++)
                    for (int c = 0; c < 80; c++)
                    {
                        bool line = r == 2 || r == 22 || r > 2 && r < 22 && (c == 0 || c == 54 || c == 79) || r == 4 && c > 54;
                        int role = r == 0 || r > 22 ? 3 : r == 1 ? 4 : 0;
                        if (r != 1 && !line && role == 0) continue;
                        int is_ = (int)s.Bg[r, c];
                        string at = r + "," + c + " " + is_ + " " + s.Ch[r, c];
                        if (is_ != role && !(r == 1 && tab && is_ == 7)) return at;
                        char ch = !line ? '\0' : r == 2 ? c == 0 ? '┌' : c == 54 ? '┬' : c == 79 ? '┐' : '─' : r == 22 ? c == 0 ? '└' : c == 54 ? '┴' : c == 79 ? '┘' : '─' :
                            r == 4 && c == 54 ? '├' : r == 4 && c == 79 ? '┤' : r == 4 && c > 54 ? '─' : '│';
                        if (line && s.Ch[r, c] != ch) return at;
                    }
                return Enumerable.Range(0, 80).Any(c => (int)s.Bg[1, c] == 7) == tab ? null : "active tab";
            };
            string bad = null;
            for (int i = 0; i <= model.Tabs.Count && bad == null; i++)
            {
                bad = wrong(live.Draw(), true) ?? wrong(preview.Draw(), true);
                // the lines of Help and of a question come and go
                live.Press(0x3B00);
                live.Press(0x011B);
                bad = bad ?? wrong(live.Draw(), true);
                live.Press(AwardSetupScreen.KeyRight);
                preview.Key(UiKey.Right);
            }
            Check(bad == null, board + " tabs with the frame, title and tab bar of the ASUS setups " + bad);
            // tabs of this version stay what they are
            byte[] again = d[2].ToArray();
            ClassicTabs.Update(d[0], ref again);
            Check(again.SequenceEqual(d[2]), board + " tabs of this version need no update");
            ToMenu(d);
            Check(d[2].SequenceEqual(stock[2]), board + " classic frame comes back");
        }
        finally { LayoutFormat.Current = before; }
    }

    static void TestSelectionBar(byte[] original, string board)
    {
        if (SelectionBar.IsOn(SetupModules(AwardBios.Load(original))[2])) { TestOldBar(original, board); return; }
        var before = LayoutFormat.Current;
        try
        {
            var stock = SetupModules(AwardBios.Load(original));
            var d = stock.Select(x => x.ToArray()).ToArray();
            Action<bool> set = on => { SelectionBar.Set(ref d[2], on); LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]); };
            Check(SelectionBar.Check(d[2]) == null && !SelectionBar.IsOn(d[2]), board + " can have the highlight bar");
            string noTabs;
            bool tabsFit = ClassicTabs.Plan(d[0], d[1], d[2], out noTabs) != null;
            set(true);
            Check(ClassicTabs.Plan(d[0], d[1], d[2], out noTabs) != null == tabsFit, board + " tabs are offered with the bar as without it (" + tabsFit + ")");
            var with = d.Select(x => x.ToArray()).ToArray();
            var model = SetupScreen.Load(d[0], d[1], d[2]);
            Check(model.SelectionBar && d[0].SequenceEqual(stock[0]) && d[1].SequenceEqual(stock[1]), board + " highlight bar changes awardext.rom only");
            AwardSetupScreen plain = AwardSetupScreen.Load(AwardBios.Load(original)), live = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
            int bars = 0;
            bool same = true;
            var preview = new SetupScreenUi();
            preview.SetModel(model, false);
            if (!model.Tabbed)
            {
                // the classic main menu: the half of the selected line, all lines on both sides and back
                Func<SetupText, List<int>> marked = s => Enumerable.Range(0, 15 * 80).Where(i => s.Bg[2 + i / 80, i % 80].Equals((UiColor)(model.Palette[2] >> 4 & 7))).ToList();
                int lines = model.Lines(model.MainPage).Count, left = 0, right = 0;
                bool menu = true;
                for (int k = 0; k < 2 * lines + 2; k++)
                {
                    SetupText a = live.Draw(), b = preview.Draw();
                    var cells = marked(a);
                    int first = cells.Count == 0 ? 0 : cells[0] % 80;
                    if (first == 1) left++; else right++;
                    if (!(first == 1 && cells.Count == 39 || first == 41 && cells.Count == 38) || cells.Last() - cells[0] != cells.Count - 1 || !marked(b).SequenceEqual(cells)) menu = false;
                    for (int r = 0; r < 25; r++)
                        for (int c = 0; c < 80; c++) if (!cells.Contains((r - 2) * 80 + c) && !a.Bg[r, c].Equals(a.Bg[0, 0])) menu = false;
                    bool side = k == lines / 2;
                    live.Press(side ? AwardSetupScreen.KeyRight : AwardSetupScreen.KeyDown);
                    preview.Key(side ? UiKey.Right : UiKey.Down);
                }
                Check(menu && left > 1 && right > 1, board + " highlight bar on both halves of the main menu (" + left + " + " + right + ")");
                live = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
            }
            // through the pages, a value change and an option list
            foreach (char key in "DEDDD+DEXDDUXDEDDDDXD>DDDEDDDXDD")
            {
                ushort code = (ushort)(key == 'D' ? 0x5000 : key == 'U' ? 0x4800 : key == 'E' ? 0x1C0D : key == 'X' ? 0x011B : key == '>' ? 0x4D00 : 0x4E2B);
                plain.Press(code);
                live.Press(code);
                SetupText a = plain.Draw(), b = live.Draw();
                var rows = new HashSet<int>();
                for (int r = 0; r < 25; r++)
                    for (int c = 0; c < 80; c++)
                    {
                        // the clock runs on
                        if (a.Ch[r, c] != b.Ch[r, c] && !char.IsDigit(a.Ch[r, c]) && !char.IsDigit(b.Ch[r, c])) same = false;
                        if (a.Bg[r, c].Equals(b.Bg[r, c]) && a.Fg[r, c].Equals(b.Fg[r, c])) continue;
                        // the main menu has a line down the middle
                        bool half = a.Ch[2, 40] == '\u2502';
                        if (c < 1 || c > (half ? 78 : 51) || half && c == 40 || r < 3 || r > 21) same = false;
                        rows.Add(r);
                    }
                if (rows.Count > 1) same = false;
                bars += rows.Count;
            }
            int lost = LostBars(WithSetupModules(original, d));
            Check(lost == 0, board + " highlight bar stays while the BIOS reads its sensors (" + lost + " lost)");
            Check(same && bars > 10 && live.Error == null, board + " highlight bar in the board's own Setup (" + bars + " screens), nothing else changes");
            string reason;
            if (ClassicTabs.Plan(d[0], d[1], d[2], out reason) != null)
            {
                ToTabs(d);
                Check(SelectionBar.IsOn(d[2]) && !ClassicTabs.Read(d[2]).HasBar, board + " tabs keep the bar that was there");
                ToMenu(d);
                Check(SameModules(d, with), board + " the bar stays when the menu comes back");
                set(false);
                ToTabs(d);
                var tabs = d[2].ToArray();
                Check(SelectionBar.IsOn(d[2]), board + " tabs bring the bar along");
                lost = LostBars(WithSetupModules(original, d));
                Check(lost == 0, board + " highlight bar of the tabs stays while the BIOS reads its sensors (" + lost + " lost)");
                set(false);
                Check(!SelectionBar.IsOn(d[2]) && !SetupScreen.Load(d[0], d[1], d[2]).SelectionBar, board + " tabs without the bar");
                set(true);
                Check(d[2].SequenceEqual(tabs), board + " the bar of the tabs is back");
                set(false);
                ToMenu(d);
            }
            else set(false);
            Check(SameModules(d, stock), board + " without the bar everything is as before");
        }
        finally { LayoutFormat.Current = before; }
    }

    /// <summary>The real setup left alone: a minute on every tab or menu page, the same lines after it, and the clock runs on from a time set in setup.</summary>
    static void TestLiveSetup(byte[] image)
    {
        var bios = AwardBios.Load(image);
        var d = SetupModules(bios);
        LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
        var model = SetupScreen.Load(d[0], d[1], d[2]);
        var live = AwardSetupScreen.Load(bios);
        Func<string> text = () => { var s = live.Draw(); return string.Join("\n", Enumerable.Range(0, 25).Select(r => new string(Enumerable.Range(0, 80).Select(c => s.Ch[r, c]).ToArray()))); };
        Func<string, string> noDigits = s => new string(s.Select(c => char.IsDigit(c) ? '0' : c).ToArray());
        int pages = model.Tabbed ? model.Tabs.Count : model.Lines(model.MainPage).Count;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string bad = "";
        for (int p = 0; p < pages; p++)
        {
            if (!model.Tabbed) live.Press(0x1C0D);
            string shown = text();
            for (int t = 1; t <= 1092; t++) live.Tick(t);
            string after = text();
            if (live.Error != null || live.Ended || shown.Split('\n')[0] != after.Split('\n')[0]) { bad += " page " + p + " " + live.Error; break; }
            if (noDigits(shown) != noDigits(after)) Console.WriteLine("  page {0}: {1}", p, string.Join(" | ", shown.Split('\n').Zip(after.Split('\n'), (a, b) => noDigits(a) == noDigits(b) ? null : a.Trim() + " > " + b.Trim()).Where(x => x != null).Take(3)));
            if (model.Tabbed) live.Press(0x4D00); else { live.Press(0x011B); live.Press(0x5000); }
        }
        Check(bad == "", "a minute on each of " + pages + " pages" + bad + " (" + watch.ElapsedMilliseconds / pages + " ms of work each)");

        live = AwardSetupScreen.Load(bios);
        if (!model.Tabbed) live.Press(0x1C0D);
        Func<TimeSpan?> time = () =>
        {
            var m = System.Text.RegularExpressions.Regex.Match(text(), @"(\d+) ?: *(\d+) ?: *(\d+)");
            return m.Success ? new TimeSpan(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : (TimeSpan?)null;
        };
        if (time() == null) { Console.WriteLine("  no time on the first page"); return; }
        live.Idle();
        var first = time().Value;
        System.Threading.Thread.Sleep(1100);
        bool changed = live.Idle();
        double ran = (time().Value - first).TotalSeconds;
        // the line with the time, and one more hour
        var row = Enumerable.Range(0, 25).First(r => System.Text.RegularExpressions.Regex.IsMatch(text().Split('\n')[r], @"\d+ ?: *\d+ ?: *\d+"));
        live.Select(row, 30);
        var before = time().Value;
        live.Press(0x4E2B);
        for (int i = 0; i < 3; i++) { System.Threading.Thread.Sleep(60); live.Idle(); }
        double set = (time().Value - before).TotalHours;
        var kept = time().Value;
        live.Start();
        if (!model.Tabbed) live.Press(0x1C0D);
        live.Idle();
        double restarted = (time().Value - kept).TotalSeconds;
        Check(changed && ran >= 1 && ran <= 3 && Math.Abs(Math.Abs(set) - 1) < 0.01 || Math.Abs(set) > 22, "the clock runs (" + ran + " s), a changed time stays (" + set.ToString("0.000") + " h)");
        Check(Math.Abs(restarted) < 30, "and is still there after a restart (" + restarted + " s)");
    }

    /// <summary>The lines of the first page whose bar is gone after the setup waited for a key for some seconds.</summary>
    static int LostBars(byte[] image)
    {
        var bios = AwardBios.Load(image);
        var d = SetupModules(bios);
        LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
        var model = SetupScreen.Load(d[0], d[1], d[2]);
        var live = AwardSetupScreen.Load(bios);
        if (!model.Tabbed) live.Press(0x1C0D);
        var color = (UiColor)(model.Palette[2] >> 4 & 7);
        Func<int> wide = () => { var s = live.Draw(); return Enumerable.Range(3, 19).Count(r => Enumerable.Range(1, 51).Count(c => s.Bg[r, c].Equals(color)) > 45); };
        int lost = 0;
        for (int k = 0; k < 8; k++)
        {
            live.Press(0x5000);
            int shown = wide();
            for (int t = 1; t <= 32; t++) live.Tick(t);    // the 32nd is the one with the sensors
            if (wide() < shown) lost++;
        }
        return lost;
    }

    /// <summary>An image with the bar of an earlier version: it disappears while the BIOS reads its sensors, and Set or the update of the tabs replaces it.</summary>
    static void TestOldBar(byte[] original, string board)
    {
        var before = LayoutFormat.Current;
        try
        {
            var d = SetupModules(AwardBios.Load(original));
            bool old = SelectionBar.IsOld(d[2]);
            int was = LostBars(original);
            var tabs = ClassicTabs.Read(d[2]);
            if (tabs != null && tabs.HasBar) ClassicTabs.Update(d[0], ref d[2]);
            else SelectionBar.Set(ref d[2], true);
            int now = LostBars(WithSetupModules(original, d));
            Check(old && SelectionBar.IsOn(d[2]) && !SelectionBar.IsOld(d[2]) && now == 0, board + " bar of an earlier version replaced (" + was + " lost before, " + now + " now)");
            var with = d[2].ToArray();
            SelectionBar.Set(ref d[2], false);
            Check(!SelectionBar.IsOn(d[2]), board + " bar off again");
            SelectionBar.Set(ref d[2], true);
            Check(d[2].SequenceEqual(with), board + " bar back on");
        }
        finally { LayoutFormat.Current = before; }
    }

    /// <summary>
    /// Another name for every tab, one after the other: the longest that fits, then a short one. The board's own Setup must draw
    /// them, the other tabs and all records stay the same, and a converted menu still goes back byte for byte.
    /// </summary>
    static void TestTabNames(byte[] original, string board)
    {
        var before = LayoutFormat.Current;
        try
        {
            using (new TweaksMenu.PageSelectionEdit())
            {
                var stock = SetupModules(AwardBios.Load(original));
                var d = SetupModules(AwardBios.Load(original));
                LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
                bool classic = SetupTabs.Detect(d[0], d[1], d[2]).Count == 0;
                if (classic) ToTabs(d);
                var start = d.Select(x => x.ToArray()).ToArray();
                Action<int, string> rename = (page, name) =>
                {
                    Check(SetupTabs.Rename(d[0], ref d[1], ref d[2], page, name), board + " tab " + page + " named " + name);
                    LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
                };
                Func<List<SetupTab>> tabs = () => SetupScreen.Load(d[0], d[1], d[2]).Tabs;
                var pages = tabs().Select(t => t.Page).ToList();
                var names = tabs().Select(t => t.Label).ToList();
                Func<string, bool> refused = name =>
                {
                    var copy = d.Select(x => x.ToArray()).ToArray();
                    try { SetupTabs.Rename(copy[0], ref copy[1], ref copy[2], pages[0], name); return false; }
                    catch (ArgumentException) { return SameModules(copy, d); }
                };
                Action<string> drawn = what =>
                {
                    var screen = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
                    string row = ScreenText(screen).Split('\n')[1];
                    int at = 0;
                    foreach (string name in names)
                    {
                        at = at < 0 ? -1 : row.IndexOf(" " + name, at);
                        if (at >= 0) at += name.Length;
                    }
                    Check(at > 0 && screen.Error == null && ScreenText(screen).Split('\n')[2].Trim().Length > 0, board + " " + what + " in the board's own Setup: " + row.Trim());
                };
                drawn("tabs");
                int first = pages[0], max = SetupTabs.MaxLabel(d[0], d[1], d[2], first);
                Check(max >= names[0].Length && refused(new string('M', max + 1)) && refused(" ") && refused("Caf\u00e9") &&
                    !SetupTabs.Rename(d[0], ref d[1], ref d[2], first, names[0]) && SameModules(d, start), board + " tab names that can't be used");
                rename(first, new string('M', max));
                names[0] = new string('M', max);
                Check(tabs().Select(t => t.Label).SequenceEqual(names), board + " longest tab name");
                drawn("longest tab name");
                for (int i = 0; i < pages.Count; i++) { names[i] = "Tab" + (char)('A' + i); rename(pages[i], names[i]); }
                for (int i = 0; i < pages.Count; i++) { names[i] = "New " + (char)('A' + i); rename(pages[i], names[i]); }
                Check(tabs().Select(t => t.Label).SequenceEqual(names) && tabs().Select(t => t.Page).SequenceEqual(pages), board + " every tab renamed");
                drawn("new tab names");

                Func<byte[], byte[], List<string>> texts = (sys, lang) => AwardSetup.Parse(sys, lang).Items.Select(i =>
                {
                    var t = TweaksMenu.ReadItemTextAt(sys, lang, i.Offset);
                    return i.Offset + "|" + i.Layout + "|" + t.Name + "|" + t.Help + "|" + string.Join(",", t.Options);
                }).ToList();
                Check(texts(d[0], d[1]).SequenceEqual(texts(start[0], start[1])), board + " records and texts as before");
                if (classic)
                {
                    Check(d[0].SequenceEqual(start[0]) && d[1].SequenceEqual(start[1]), board + " new names change awardext.rom only");
                    // a bar across the selected line, on lines without a value too: the board's own Setup and the preview
                    var model = SetupScreen.Load(d[0], d[1], d[2]);
                    var live = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
                    Func<SetupText, string> bar = shown =>
                    {
                        var marked = Enumerable.Range(3, 19).Where(r => Enumerable.Range(1, 51).All(c => shown.Bg[r, c].Equals(shown.Bg[r, 1])) &&
                            !shown.Bg[r, 1].Equals(shown.Bg[r, 53]) && shown.Bg[r, 53].Equals(shown.Bg[r, 56])).ToList();
                        return marked.Count == 1 ? new string(Enumerable.Range(3, 27).Select(c => shown.Ch[marked[0], c]).ToArray()).Trim() : null;
                    };
                    bool everywhere = ClassicTabs.Read(d[2]).HasBar && model.SelectionBar;
                    foreach (int page in pages)
                    {
                        var lines = model.Lines(page).Where(l => l.Selectable).ToList();
                        var found = new HashSet<string>();
                        for (int k = 0; k < 45; k++, live.Press(AwardSetupScreen.KeyDown)) found.Add(bar(live.Draw()));
                        // only date and time rows have none
                        everywhere &= found.Any(l => l != null) && (!found.Contains(null) || lines.Any(l => (l.Item.Flags & 0x40) != 0));
                        if (page == pages.Last()) everywhere &= lines.All(l => found.Contains(l.Label.Trim()));
                        live.Press(AwardSetupScreen.KeyRight);
                    }
                    Check(everywhere && live.Error == null, board + " bar across the selected line in the board's own Setup");
                    var ui = new SetupScreenUi();
                    ui.SetModel(model, false);
                    ui.Key(UiKey.Left);
                    Check(bar(ui.Draw()) == model.Lines(pages.Last()).First(l => l.Selectable).Label.Trim(), board + " bar across the selected line in the Setup preview");
                    // with something behind the block its end stays where it is
                    var tail = d[2].Concat(new byte[] { 1, 2, 3 }).ToArray();
                    byte[] longer = tail, shorter = tail;
                    Check(Refused(() => SetupTabs.Rename(d[0], ref d[1], ref longer, pages[1], "A longer name")) && longer.SequenceEqual(tail),
                        board + " longer name refused when something is behind the tabs");
                    SetupTabs.Rename(d[0], ref d[1], ref shorter, pages[1], "Few");
                    SetupTabs.Rename(d[0], ref d[1], ref shorter, pages[1], "Five5");
                    Check(shorter.Length == tail.Length && shorter.Skip(d[2].Length).SequenceEqual(new byte[] { 1, 2, 3 }) &&
                        ClassicTabs.Read(shorter).Tabs[1].Label == "Five5", board + " shorter name keeps what is behind the tabs");
                    d[2] = shorter.Take(d[2].Length).ToArray();
                    ToMenu(d);
                    Check(SameModules(d, stock), board + " classic menu back after new names, byte for byte");
                    return;
                }

                // added tabs: found and removable whatever the others are called, and their own name can change too
                TweaksMenu.Relocate(d[0], d[2]);
                int added = 0;
                try
                {
                    for (; added < 4; added++)
                    {
                        int page = SetupTabs.Add(d[0], ref d[1], "T" + added);
                        rename(page, "Own" + added);
                    }
                }
                catch (InvalidOperationException) { }
                var own = SetupTabs.Detect(d[0], d[1], d[2]).Where(t => t.Added).ToList();
                Check(added > 0 && own.Count == added && own.All(t => t.Label.StartsWith("Own")), board + " " + added + " added tabs renamed");
                int item = TweaksMenu.AddLabelLine(d[0], ref d[1], pages[0], "Goes again");
                foreach (var tab in own) TweaksMenu.RemovePage(d[0], ref d[1], d[2], tab.Page);
                TweaksMenu.CompactStrings(d[0], ref d[1], d[2]);
                Check(tabs().Select(t => t.Label).SequenceEqual(names) && SetupTabs.Detect(d[0], d[1], d[2]).All(t => !t.Added) &&
                    AwardSetup.Parse(d[0], d[1]).Items.Any(i => (i.Name ?? "").Trim() == "Goes again"), board + " new names stay when added tabs go");
                if (AwardBios.Load(original).FreeSpace > 1024) drawn("tab names after a cleanup");   // room for the moved records
            }
        }
        finally { LayoutFormat.Current = before; }
    }

    /// <summary>
    /// The tabs in reverse order: the board's own Setup must start on the new first tab, go through them in that order and show the
    /// same lines on each. Back in the old order the modules are as before, and a converted menu goes back from any order.
    /// </summary>
    static void TestTabOrder(byte[] original, string board)
    {
        var before = LayoutFormat.Current;
        try
        {
            using (new TweaksMenu.PageSelectionEdit())
            {
                var stock = SetupModules(AwardBios.Load(original));
                var d = SetupModules(AwardBios.Load(original));
                LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
                bool classic = SetupTabs.Detect(d[0], d[1], d[2]).Count == 0;
                if (classic) ToTabs(d);
                var start = d.Select(x => x.ToArray()).ToArray();
                Func<List<SetupTab>> tabs = () => SetupScreen.Load(d[0], d[1], d[2]).Tabs;
                Func<int, int, bool> move = (page, direction) =>
                {
                    bool done = SetupTabs.Move(d[0], d[1], d[2], page, direction);
                    LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
                    return done;
                };
                // the active tab and the labels of its page, tab by tab with Right
                Func<List<KeyValuePair<string, string>>> walk = () =>
                {
                    var screen = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
                    var list = new List<KeyValuePair<string, string>>();
                    for (int k = 0; k <= tabs().Count; k++, screen.Press(AwardSetupScreen.KeyRight))
                    {
                        var shown = screen.Draw();
                        var bar = Enumerable.Range(0, 80).GroupBy(c => shown.Bg[1, c]).OrderByDescending(g => g.Count()).First().Key;
                        string name = new string(Enumerable.Range(0, 80).Where(c => !shown.Bg[1, c].Equals(bar)).Select(c => shown.Ch[1, c]).ToArray()).Trim();
                        list.Add(new KeyValuePair<string, string>(name, string.Join("|", Enumerable.Range(3, 17).Select(r =>
                            new string(Enumerable.Range(3, 26).Select(c => shown.Ch[r, c]).ToArray()).Trim()))));
                    }
                    Check(screen.Error == null, board + " board's own Setup: " + string.Join(", ", list.Select(p => p.Key)));
                    return list;
                };
                var labels = tabs().Select(t => t.Label).ToList();
                var pages = tabs().Select(t => t.Page).ToList();
                int count = pages.Count;
                var old = walk();
                Check(old.Select(p => p.Key).SequenceEqual(labels.Concat(labels.Take(1))), board + " tabs in their first order");
                Check(!move(pages[0], -1) && !move(pages[count - 1], 1) && SameModules(d, start), board + " tabs at the ends stay");
                for (int k = 0; k < count; k++)
                    for (int n = 0; n < count - 1 - k; n++) Check(move(pages[k], 1), board + " " + labels[k] + " moved right");
                var turned = Enumerable.Reverse(labels).ToList();
                Check(tabs().Select(t => t.Label).SequenceEqual(turned) && tabs().Select(t => t.Page).SequenceEqual(Enumerable.Reverse(pages)),
                    board + " tabs in reverse order");
                Check(d.Zip(start, (x, y) => x.Length == y.Length).All(x => x) && d[1].SequenceEqual(start[1]) &&
                    (classic ? d[0].SequenceEqual(start[0]) : d[2].SequenceEqual(start[2])), board + " only the tab table changes");
                var now = walk();
                Check(now.Select(p => p.Key).SequenceEqual(turned.Concat(turned.Take(1))) &&
                    now.All(p => old.First(o => o.Key == p.Key).Value == p.Value), board + " same pages behind the moved tabs");
                var state = TweaksMenu.Detect(d[0], d[1]);
                Check(state.MainPage == TweaksMenu.Detect(start[0], start[1]).MainPage && state.AddedTabs.Count == 0, board + " tab order doesn't matter to the editor");

                if (classic)
                {
                    var menu = d.Select(x => x.ToArray()).ToArray();
                    ToMenu(menu);
                    Check(SameModules(menu, stock), board + " classic menu back after moving tabs, byte for byte");
                    LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
                    var renamed = d.Select(x => x.ToArray()).ToArray();
                    SetupTabs.Rename(renamed[0], ref renamed[1], ref renamed[2], pages[0], "Moved");
                    Check(ClassicTabs.Read(renamed[2]).Tabs.Last().Label == "Moved", board + " moved tab renamed");
                }
                for (int k = 0; k < count; k++)
                    for (int n = 0; n < count - 1 - k; n++) move(pages[count - 1 - k], 1);
                Check(SameModules(d, start), board + " first order back, byte for byte");
                if (classic) return;

                // an added tab goes to the front, is still known as added, and leaves the others in their order
                TweaksMenu.Relocate(d[0], d[2]);
                int own = SetupTabs.Add(d[0], ref d[1], "Own");
                while (move(own, -1)) { }
                Check(tabs()[0].Page == own && SetupTabs.Detect(d[0], d[1], d[2]).Single(t => t.Added).Page == own, board + " added tab moved to the front");
                TweaksMenu.RemovePage(d[0], ref d[1], d[2], own);
                Check(tabs().Select(t => t.Label).SequenceEqual(labels), board + " added tab removed from the front");
                own = SetupTabs.Add(d[0], ref d[1], "Again");
                Check(tabs().Count == count + 1 && tabs()[0].Page == own, board + " its place is used again");
            }
        }
        finally { LayoutFormat.Current = before; }
    }

    static void TestTabbedAward(byte[] original)
    {
        TestRefresh(original, "ASUS", 3064, 3, 3114, false);
        TestPageAllocation(original, "ASUS", 2);
        var image = AwardBios.Load(original);
        Check(image.Build(null).SequenceEqual(original), "ASUS pre-modded image unchanged on rebuild");
        var sys = image.SystemModule.GetData();
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var lang = lm.GetData();
        var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        var screen = SetupScreen.Load(sys, lang, ext);
        int[] pages = { 2, 8, 11, 12, 1, 10 };
        Check(screen.Tabs.Select(t => t.Page).SequenceEqual(pages) &&
            screen.Tabs.Select(t => t.Label).SequenceEqual(new[] { "Main", "Advanced", "Security", "HW Monitor", "Clk/Voltage", "Exit" }),
            "ASUS tab order and labels");
        var ui = new SetupScreenUi();
        ui.SetModel(screen, false);
        foreach (int page in pages)
        {
            Check(ui.Page == page && !ui.OnMain, "ASUS tab navigation to page " + page);
            ui.Draw();
            ui.Key(UiKey.Right);
        }
        Check(ui.Page == 2, "ASUS right wraps from Exit to Main");
        ui.Key(UiKey.Left);
        Check(ui.Page == 10, "ASUS left wraps from Main to Exit");
        ui.GoTo(4);
        ui.Key(UiKey.Escape);
        Check(ui.Page == 8, "ASUS Escape returns to Advanced");
        int offset = AwardSetup.Parse(sys, lang).Items.Single(i => i.Name == "HDD Power Down").Offset;
        var text = TweaksMenu.ReadItemText(sys, lang, offset);
        var lines = text.OptionLines(string.Join("\r\n", text.Options));
        Check(lines.Any(l => l.StartsWith(" ")) && lines.SequenceEqual(text.Options) &&
            TweaksMenu.SetItemText(sys, ref lang, offset, null, null, lines).Count == 0 &&
            sys.SequenceEqual(image.SystemModule.GetData()) && lang.SequenceEqual(lm.GetData()),
            "ASUS unchanged option padding");
        lines[0] = "Off";
        TweaksMenu.SetItemText(sys, ref lang, offset, null, null, lines);
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image = AwardBios.Load(image.Build(null));
        var reopened = SetupScreen.Load(image.SystemModule.GetData(), image.Modules.Single(m => m.TypeId == 0x4029).GetData(),
            image.Modules.Single(m => m.TypeId == 0x407F).GetData());
        Check(reopened.Tabs.Select(t => t.ToString()).SequenceEqual(screen.Tabs.Select(t => t.ToString())) &&
            reopened.Items.Single(i => i.Offset == offset).Options.SequenceEqual(lines),
            "ASUS edited options and original tabs survive reopening");
        using (new TweaksMenu.PageSelectionEdit())
        {
            TweaksMenu.Relocate(sys, ext);
            TweaksMenu.SelectedPage = 8;
            var st = TweaksMenu.Detect(sys, lang);
            Check(st.StockPageSelected && st.Pages.Single(p => p.Id == 8).Title == "Advanced",
                "ASUS Advanced accepts settings");
            TweaksMenu.AddLabelLine(sys, ref lang, 8, "Additional settings");
            var def = new TweaksMenu.ItemDef { Name = "Example option", CmosIndex = 0x70, CmosMask = 1,
                Row = TweaksMenu.NextRow(AwardSetup.Parse(sys, lang), 8) };
            def.Options.AddRange(new[] { "Auto", "On" });
            TweaksMenu.WriteItem(sys, ref lang, -1, def);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x4029), lang, null);
            image.ReplaceModule(image.Modules.Single(m => m.TypeId == 0x407F), ext, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var edited = SetupScreen.Load(sys, lang, image.Modules.Single(m => m.TypeId == 0x407F).GetData());
            Check(edited.Tabs.Select(t => t.Page).SequenceEqual(pages) &&
                edited.Items.Any(i => i.Page == 8 && i.Name.Trim() == "Additional settings") &&
                edited.Items.Any(i => i.Page == 8 && i.Name.Trim() == "Example option"),
                "ASUS Advanced label and setting survive reopening");
        }
    }

    static void TestStockText(byte[] stock, string board)
    {
        var image = AwardBios.Load(stock);
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var lang = lm.GetData();
        // MSI reads the texts of this item straight from the system BIOS, so they can't be changed
        bool locked = board.StartsWith("MSI");
        if (locked) LayoutFormat.Current = LayoutFormat.FromAwardext(image.Modules.Single(m => m.TypeId == 0x407F).GetData());
        var sys = image.SystemModule.GetData();
        var items = AwardSetup.Parse(sys, lang).Items;
        var power = items.Single(i => string.Equals(i.Name, "Power On Function", StringComparison.OrdinalIgnoreCase));
        var disk = items.Single(i => i.Name == "HDD Power Down");
        var text = TweaksMenu.ReadItemText(sys, lang, power.Offset);
        var list = TweaksMenu.ReadItemText(sys, lang, disk.Offset);
        var lines = list.OptionLines(string.Join("\r\n", list.Options));
        Check(lines.Any(s => s.StartsWith(" ")) && lines.SequenceEqual(list.Options) &&
            TweaksMenu.SetItemText(sys, ref lang, disk.Offset, list.Name, list.Help, lines).Count == 0 &&
            sys.SequenceEqual(image.SystemModule.GetData()) && lang.SequenceEqual(lm.GetData()),
            board + " stock text unchanged including option indentation");
        Check(text.UnreadableHelp && text.Help == "" && power.HelpWord != 0,
            board + " stock text hides binary help");
        if (locked)
        {
            string refusal = null;
            try { TweaksMenu.SetItemText(sys, ref lang, power.Offset, "Power control", text.Help, null); }
            catch (InvalidOperationException e) { refusal = e.Message; }
            Check(refusal != null && refusal.Contains("straight from the system BIOS") &&
                sys.SequenceEqual(image.SystemModule.GetData()) && lang.SequenceEqual(lm.GetData()),
                board + " stock text in the system BIOS can't be changed, modules left alone");
        }
        else TweaksMenu.SetItemText(sys, ref lang, power.Offset, "Power control", text.Help, null);
        lines[0] = "Off";
        TweaksMenu.SetItemText(sys, ref lang, disk.Offset, null, null, lines);
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image = AwardBios.Load(image.Build(null));
        sys = image.SystemModule.GetData();
        lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var renamed = AwardSetup.Parse(sys, lang).Items.Single(i => i.Offset == power.Offset);
        Check(renamed.Name == (locked ? power.Name : "Power control") && renamed.HelpWord == power.HelpWord &&
            TweaksMenu.ReadItemText(sys, lang, disk.Offset).Options.SequenceEqual(lines),
            board + " stock text edits preserve original help word and padded options after reopening");
        if (locked) return;
        TweaksMenu.SetItemText(sys, ref lang, power.Offset, null, "First\nSecond", null);
        Check(TweaksMenu.ReadItemText(sys, lang, power.Offset).Help == "First\nSecond",
            board + " stock text allows explicit help replacement");
    }

    // Arguments 3 and 5 are respectively the B72c and original B72 images.
    static void TestFidTimings(string[] args)
    {
        int[] images={0,2,3,4,5}, groups={6,2,2,6,2}, ca={21,0,0,32,0}, threeA={3,0,0,6,0};
        for (int i=0;i<images.Length;i++)
        {
            var input=File.ReadAllBytes(args[images[i]]);
            var bios=AwardBios.Load(input);
            // Some images already require checksum repair on a no-edit rebuild.
            var baseline=bios.Build(null);
            var tables=bios.GetRomsipTables();
            var copy=Romsip.Split(Romsip.Join(tables));
            var rows=RomsipAnalysis.Analyze(tables,"Working",copy);
            Check(rows.Count==96 && rows.Select(r=>r.Group).Distinct().Count()==groups[i],"FID rows and CPU groups "+i);
            Check(rows.Count(r=>r.Format=="CA 02")==ca[i] && rows.Count(r=>r.Format=="3A 02")==threeA[i] &&
                rows.All(r=>!r.Note.Contains("flags") && r.Difference==""),"FID format and flag pairs "+i);
            Check(rows.All(r=>r.Occurrences==rows.Count(x=>x.Timing==r.Timing)) &&
                rows.All(r=>r.Offset==128+8*r.Fid),"Timing counts and offsets "+i);
            Check(Romsip.Join(tables).SequenceEqual(Romsip.Join(copy)) && bios.Build(null).SequenceEqual(baseline),"FID analysis leaves image unchanged "+i);
            if (images[i]==4)
            {
                var rare=rows.Single(r=>r.Table==3 && r.Fid==12);
                Check(rare.Timing=="EB 16 19" && rare.Highlight && rare.Occurrences==1 && rare.Input==6 &&
                    rare.Output==1 && rare.WriteData==3 && rare.ReadToWrite==2 && rare.WriteToRead==1,"B72 rare timing and estimated S2K fields");
            }
            copy[0][0x86]^=1;
            var diff=RomsipAnalysis.Analyze(copy,"Library",tables);
            Check(diff.Single(r=>r.Difference!="").Difference=="6","Single changed FID byte "+i);
            var edited=Romsip.Split(Romsip.Join(tables));
            foreach (var original in rows)
                RomsipAnalysis.SetDelays(edited[original.Table-1],original.Fid,original.Input,original.Output,
                    original.WriteData,original.ReadToWrite,original.WriteToRead);
            Check(Romsip.Join(edited).SequenceEqual(Romsip.Join(tables)),"All FIDs round-trip without changes "+i);
            int target=edited.Length-1;
            RomsipAnalysis.SetDelays(edited[target],15,8,2,4,4,2);
            var expected=Romsip.Join(tables);
            expected[expected.Length-2]=(byte)((expected[expected.Length-2]&0xc0)|0x28);
            expected[expected.Length-1]=(byte)((expected[expected.Length-1]&0xc0)|0x27);
            Check(Romsip.Join(edited).SequenceEqual(expected),"S2K edit isolates final FID and table "+i);
            bios.ReplaceRomsip(edited);
            var reopened=AwardBios.Load(bios.Build(null));
            Check(Romsip.Join(reopened.GetRomsipTables()).SequenceEqual(expected),"S2K edit survives BIOS rebuild "+i);
            var testTable=edited[0];
            testTable[134]=0x80;
            testTable[135]=0xc0;
            RomsipAnalysis.SetDelays(testTable,0,15,3,7,4,2);
            Check(testTable[134]==0xbf && testTable[135]==0xff,"Preserve undocumented high bits "+i);
            bool rejected=false;
            try { RomsipAnalysis.SetDelays(testTable,0,0,0,0,1,3); }
            catch (ArgumentOutOfRangeException) { rejected=true; }
            Check(rejected && testTable[134]==0xbf && testTable[135]==0xff,"Reject invalid clocks before writing "+i);
        }
        var many=Enumerable.Range(0,16).Select(i=>new byte[256]).ToArray();
        many[0][12]=0x18;
        many[1][0x83]=0x3a; many[1][0x84]=2;
        many[2][0x83]=0x42;
        many[3][0x86]=0x28; many[3][0x87]=0x20;
        var test=RomsipAnalysis.Analyze(many);
        Check(test.Count==256 && test[0].Group==test[64].Group && test[16].Note.Contains("flags") &&
            test[32].Note.Contains("Other format"),"Variable table counts, shared CPU halves and unfamiliar formats");
        Check(test[48].Input==8 && test[48].Output==2 && test[48].WriteData==4 && test[48].ReadToWrite==1,
            "Experimental four-bit SYSDCIN and WRDATA decoding");
        foreach (var pair in new[]{(0x1518,0x3015),(0x1719,0x3097),(0x151d,0x3495),(0x1517,0x2595),(0x170e,0x1517),(0x1824,0x4418)})
        {
            many[0][134]=(byte)(pair.Item1>>8);
            many[0][135]=(byte)pair.Item1;
            var row=RomsipAnalysis.Analyze(new[]{many[0]})[0];
            Check(row.ExpectedBits==pair.Item2 && row.CompareRegister(row.ExpectedBits|~FidTiming.DelayMask).Contains("match") &&
                row.CompareRegister(row.ExpectedBits^0x100).Contains("RD→WR"),"S2K timing pair "+pair.Item1.ToString("X4"));
        }
    }

    /// <summary>A BIOS that holds an ISA ROM loader nothing calls (MSI Delta-L and Delta-ILSR, DFI): saving with a ROM turns it on, without one off.</summary>
    static void TestIsaLoader(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        if (bios.IsaLoaderInfo.Called && !bios.IsaLoaderInfo.Applied) { TestIsaLoop(stock); return; }
        if (!bios.IsaLoaderInfo.CanEnable || bios.IsaModules.Count != 0) return;
        byte[] sys = bios.SystemModule.GetData(), rom = new byte[512];
        new byte[] { 0x55, 0xAA, 1, 0xCB }.CopyTo(rom, 0);
        rom[511] = unchecked((byte)-rom.Sum(v => (int)v));
        Check(bios.IsaSlotCount == 3 && AwardBios.Load(bios.Build(null)).IsaLoaderInfo.CanEnable, "The unused ISA ROM loader stays off without a ROM");
        try { foreach (ushort slot in bios.IsaSlots.ToList()) bios.InstallIsa(slot, rom, "ROM" + slot.ToString("X4") + ".BIN"); bios = AwardBios.Load(bios.Build(null)); }
        catch (InvalidOperationException e) when (e.Message.Contains("space")) { Console.WriteLine("Skipped ISA ROM loader: " + e.Message); return; }
        byte[] on = bios.SystemModule.GetData();
        Check(bios.IsaLoaderInfo.Applied && Enumerable.Range(0, sys.Length).Count(i => on[i] != sys[i]) <= 14 && bios.Build(null).SequenceEqual(bios.Build(new List<string>())), "An ISA ROM turns the BIOS's own loader on");
        foreach (var m in bios.IsaModules) bios.RemoveModule(m);
        Check(AwardBios.Load(bios.Build(null)).SystemModule.GetData().SequenceEqual(sys), "Without an ISA ROM the loader is off again");
    }

    /// <summary>A BIOS that calls its ISA ROM loader: the loader stops after the first ROM, saving with more makes it run them all.</summary>
    static void TestIsaLoop(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        if (bios.IsaSlotCount != 3) { Console.WriteLine("Skipped ISA ROM loop: " + bios.IsaSlotCount + " slots"); return; }
        if (bios.IsaModules.Count != 0)
        {
            foreach (var m in bios.IsaModules) bios.RemoveModule(m);
            bios = AwardBios.Load(bios.Build(null));
        }
        byte[] sys = bios.SystemModule.GetData(), rom = new byte[512];
        int loader = bios.IsaLoaderInfo.Loader;
        // The loader with three ROMs. Unpacking succeeds and running one leaves another ES, as a real one does; counts the ROMs
        int Run(byte[] code)
        {
            var cpu = new X86Cpu { InstructionLimit = 1000 };
            cpu.Load(0xE000, 0, code.Take(0x10000).ToArray());
            for (uint i = 0; i < 12; i++) cpu.Wr8(0x6294 + i, (byte)(i % 4 == 0 ? 0x10 : 0));
            void Stub(int call, params byte[] body)
            {
                int to = loader + call + 3 + BitConverter.ToInt16(code, loader + call + 1) & 0xFFFF;
                for (int i = 0; i < body.Length; i++) cpu.Wr8(0xE0000 + (uint)(to + i), body[i]);
            }
            Stub(32, 0xF8, 0xC3);                                       // clc / ret
            Stub(40, 0x8E, 0xC0, 0x26, 0xFE, 6, 0, 0, 0xC3);            // mov es,ax / inc byte es:[0] / ret
            cpu.S[X86Cpu.CS] = 0xE000; cpu.S[X86Cpu.SS] = 0x5000; cpu.S[X86Cpu.ES] = 0x1234; cpu.R[4] = 0xF000; cpu.R[5] = 0x77;
            cpu.Push(0xFFF0, 16);
            cpu.ExitSegment = 0xE000; cpu.ExitOffset = 0xFFF0;
            cpu.Ip = (uint)loader;
            while (!cpu.Exited && cpu.Count < cpu.InstructionLimit) cpu.Step();
            Check(cpu.Exited && cpu.S[X86Cpu.ES] == 0x1234 && (cpu.R[5] & 0xFFFF) == 0x77, "The ISA ROM loader returns with its registers");
            return cpu.Rd8(0x40000);
        }
        new byte[] { 0x55, 0xAA, 1, 0xCB }.CopyTo(rom, 0);
        rom[511] = unchecked((byte)-rom.Sum(v => (int)v));
        Check(!bios.IsaLoaderInfo.RunsAll && Run(sys) == 1, "The BIOS's own loader stops after the first ISA ROM");
        try
        {
            bios.InstallIsa(0x40A4, rom, "ONE.BIN");
            bios = AwardBios.Load(bios.Build(null));
            Check(bios.SystemModule.GetData().SequenceEqual(sys) && !bios.NeedsRepair, "One ISA ROM leaves the loader alone");
            bios.InstallIsa(0x40A6, rom, "THREE.BIN");
            bios = AwardBios.Load(bios.Build(null));
        }
        catch (InvalidOperationException e) when (e.Message.Contains("space")) { Console.WriteLine("Skipped ISA ROM loop: " + e.Message); return; }
        byte[] all = bios.SystemModule.GetData();
        Check(bios.IsaLoaderInfo.RunsAll && !bios.IsaLoaderInfo.Applied && bios.IsaSlotCount == 3 && Enumerable.Range(0, sys.Length).All(i => all[i] == sys[i] || i >= loader && i < loader + 53) &&
            Run(all) == 3, "With more than one the loader runs them all");
        Check(!bios.IsModified && !bios.NeedsRepair && bios.Build(null).SequenceEqual(bios.Build(new List<string>())) && AwardBios.Load(bios.Build(null)).SystemModule.GetData().SequenceEqual(all), "and the image stays as it is");
        bios.RemoveModule(bios.IsaModules[1]);
        Check(AwardBios.Load(bios.Build(null)).SystemModule.GetData().SequenceEqual(sys), "Back to one ISA ROM the loader is the BIOS's own again");
    }

    static void TestIsaSlots(byte[] stock)
    {
        var image=AwardBios.Load(stock);
        Check(image.IsaSlotCount==3,"POST loader detects three ISA slots");
        Check(AwardBios.DetectIsaSlots(new byte[131072])==1,"Unknown loader defaults to one slot");
        var original=image.IsaModules.SingleOrDefault();
        byte[] Sample(byte id)
        {
            var sample=new byte[512];
            // Offline emulator fixture writes a single PCI configuration dword then returns.
            new byte[]{0x55,0xaa,1,0xba,0xf8,0x0c,0x66,0xb8,0x90,1,0,0x80,0x66,0xef,0xba,0xfc,0x0c,
                0x66,0xb8,id,0,0,0,0x66,0xef,0xcb}.CopyTo(sample,0);
            sample[511]=unchecked((byte)-sample.Sum(v=>(int)v));
            return sample;
        }
        if (original==null) image.InstallIsa(0x40a4,Sample(1),"ONE.BIN");
        var second=image.InstallIsa(0x40a5,Sample(2),"TWO.BIN");
        var third=image.InstallIsa(0x40a6,Sample(3),"THREE.BIN");
        Check(image.FreeIsaSlot==0 && image.IsaWarnings().Any(s=>s.Contains("may override") && s.Contains("90h")),"ISA conflicts detected");
        bool blocked=false;
        try { image.InstallIsa(0x40a5,Sample(4),"DUP.BIN"); }
        catch (InvalidOperationException) { blocked=true; }
        Check(blocked && second.Name=="TWO.BIN","Occupied slot needs explicit replacement");
        image.MoveIsa(third,-1);
        var data=image.Build(null);
        image=AwardBios.Load(data);
        Check(image.IsaModules[1].Name=="THREE.BIN" && image.IsaModules[2].Name=="TWO.BIN" &&
            image.IsaModules[1].GetData().SequenceEqual(Sample(3)) && image.Build(null).SequenceEqual(data),"ISA order survives reload");
        image.RemoveModule(image.IsaModules[1]);
        image=AwardBios.Load(image.Build(null));
        Check(image.FreeIsaSlot==0x40a5 && image.IsaModules[1].TypeId==0x40a6,"ISA slot gap survives reload");
        image.InstallIsa(0x40a6,Sample(4),"FOUR.BIN",true);
        image=AwardBios.Load(image.Build(null));
        Check(image.IsaModules[1].GetData().SequenceEqual(Sample(4)) &&
            (original==null || original.GetData().SequenceEqual(image.IsaModules[0].GetData())),"Targeted ISA replacement preserves first ROM");
    }

    /// <summary>The end of an earlier, longer last module behind the chain doesn't limit module space; other data does.</summary>
    static void TestLeftoverTail(byte[] stock)
    {
        var clean = AwardBios.Load(stock);
        int end = clean.ModuleAreaEnd;
        var image = (byte[])stock.Clone();
        Buffer.BlockCopy(image, end - 3, image, end + 8, 3);
        SetPair(image, Global);
        var left = AwardBios.Load(image);
        Check(left.FreeSpace == clean.FreeSpace && left.Notes.Any(w => w.StartsWith("3 leftover bytes")) &&
            left.Build(null).SequenceEqual(image), "Leftover module bytes keep the module space and an unchanged image");
        left.SystemModule.MarkModified();
        Check(AwardBios.Load(left.Build(null)).FreeSpace == clean.FreeSpace, "Leftover module bytes after a rewrite");
        image[end + 9] ^= 0x55;
        SetPair(image, Global);
        Check(AwardBios.Load(image).FreeSpace < clean.FreeSpace, "Other data behind the modules still limits the space");
    }

    static string ScreenText(AwardSetupScreen screen)
    {
        var d = screen.Draw();
        return string.Join("\n", Enumerable.Range(0, 25).Select(r => string.Concat(Enumerable.Range(0, 80).Select(c => d.Ch[r, c]))));
    }

    /// <summary>
    /// EPoX 8RDA+/8RDA3+: the main menu range fits nowhere, an unused range descriptor points to records in an empty F000 area.
    /// Every record and slot gets a setting; the image is rebuilt and the board's own Setup must show the labels.
    /// </summary>
    static void TestExtraArea(byte[] stock, string sets)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(stock);
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var em = image.Modules.Single(m => m.TypeId == 0x407F);
            byte[] sys = image.SystemModule.GetData(), lang = lm.GetData(), ext = em.GetData(), old = image.SystemModule.GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            var st = TweaksMenu.Detect(sys, lang);
            var main = st;
            Check(st.Unsupported == null && st.CanAddRange && st.ExtraRecords >= 3, "Extra range offered for " + st.ExtraRecords + " records");
            var slots = TweaksMenu.ReusableSlots(sys, lang, ext);
            Check(slots.Count == 5 && slots.All(s => TweaksMenu.CanRemove(sys, lang, ext, s) != null), "Hidden blank lines are not removable settings");

            // images saved by versions that only enabled the slots get the range later
            byte[] only = (byte[])old.Clone(), onlyLang = (byte[])lang.Clone();
            TweaksMenu.EnableBlankSlots(sys, ref lang, ext);
            onlyLang = (byte[])lang.Clone();
            var late = TweaksMenu.Detect(only, onlyLang);
            Check(late.BlanksOnly && late.CanAddRange && late.FreeSettings == 5, "Slots without the range");
            TweaksMenu.Relocate(only, em.GetData());
            Check(only.SequenceEqual(sys), "Range added after the slots");

            st = TweaksMenu.Detect(sys, lang);
            int count = st.FreeSettings;
            Check(st.Relocated && !st.BlanksOnly && count == st.FreeRecords + 5, "Room for " + count + " settings");
            Check(old.Skip(0x10000 + main.RangeStart).Take(main.RangeEnd - main.RangeStart).Where((x, i) => slots.All(s => main.RangeStart + i < s || main.RangeStart + i >= s + 25))
                .SequenceEqual(sys.Skip(0x10000 + main.RangeStart).Take(main.RangeEnd - main.RangeStart).Where((x, i) => slots.All(s => main.RangeStart + i < s || main.RangeStart + i >= s + 25))), "Main menu stays in place");
            int page = AwardSetup.Parse(sys, lang).Items.First(i => (i.Name ?? "").Contains("CPU Interface") || (i.Name ?? "").Contains("System BIOS Cacheable")).Page;
            TweaksMenu.SelectedPage = page;
            for (int k = 0; k < count; k++)
            {
                var def = ExampleSetting(1 << (k % 8));
                def.Name = "Area test " + (char)('A' + k);
                def.CmosIndex = 0x68 + k / 8;
                def.Row = 40 + k;
                TweaksMenu.WriteItem(sys, ref lang, -1, def, ext: ext);
            }
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.ReplaceModule(em, ext, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            st = TweaksMenu.Detect(sys, lang);
            Check(st.FreeSettings == 0 && AwardSetup.Parse(sys, lang).Items.Count(i => (i.Name ?? "").StartsWith("Area test")) == count, "Settings after a rebuild");
            var screen = AwardSetupScreen.Load(image);
            var seen = new HashSet<char>();
            string title = (AwardSetup.Parse(sys, lang).Items.First(i => i.SubPage == page && i.Page != page && !string.IsNullOrWhiteSpace(i.Name)).Name ?? "").Trim();
            var lines = ScreenText(screen).Split('\n').ToList();
            int row = lines.FindIndex(x => x.Contains(title));
            Check(row >= 0, "Main menu entry " + title);
            screen.Select(row, lines[row].IndexOf(title));
            screen.Press(AwardSetupScreen.KeyEnter);
            for (int k = 0; k < 60; k++)
            {
                string text = ScreenText(screen);
                for (int at = text.IndexOf("Area test "); at >= 0; at = text.IndexOf("Area test ", at + 1)) seen.Add(text[at + 10]);
                screen.Press(0x5000);
            }
            Check(seen.Count == count && screen.Error == null, "The board's own Setup shows all " + count + " labels: " + string.Concat(seen.OrderBy(x => x)));
        }

        var set = TweakSet.FromXml(File.ReadAllText(TestSet(sets, "nForce2 memory tweaks")));
        var built = AwardBios.Load(ExtensionLab.Validate(stock, set, 4, AwardBios.TableRomTemplate, 0).Image);
        var now = TweaksMenu.Detect(built.SystemModule.GetData(), built.Modules.Single(m => m.TypeId == 0x4029).GetData());
        Check(now.ExtensionOffset >= 0, "Setup extension with " + set.Settings.Count + " settings");

        TestFlashReader(stock, sets);
        TestRomsipEpox(stock, sets);

        var bank = AwardBios.Load(stock);
        var bankSys = bank.SystemModule.GetData();
        var used = AwardSetup.Parse(bankSys, bank.Modules.Single(m => m.TypeId == 0x4029).GetData()).Items.Where(i => i.CmosIndex >= 0x80).Select(i => (int)i.CmosIndex).ToList();
        if (!UpperCmos.Detect(bankSys, used).Supported) { Console.WriteLine("Skipped upper CMOS: " + UpperCmos.Detect(bankSys, used).Reason); return; }
        UpperCmos.Apply(bankSys, used);
        var info = UpperCmos.Detect(bankSys, used);
        var boot = UpperCmos.FindUse(AwardBios.Load(stock));      // the MAC address, the FireWire number and flags
        Check(info.AllocationFirst >= 0x96 && !boot.Concat(used).Any(i => i >= info.AllocationFirst && i <= info.Check + 1) && info.CodeUse < 0,
            string.Format("Upper CMOS {0:X2}h-{1:X2}h leaves the MAC address and the BIOS's own bytes alone", info.AllocationFirst, info.Check + 1));
        var removed = (byte[])bankSys.Clone();
        UpperCmos.Remove(removed);
        Check(removed.SequenceEqual(bank.SystemModule.GetData()), "Upper CMOS can be taken out again");
        bank.ReplaceModule(bank.SystemModule, bankSys, null);
        TestUpperSave(AwardBios.Load(bank.Build(null)), info);
        Check(ExtensionLab.Validate(bank.Build(null), set, 4, AwardBios.TableRomTemplate, 0).Image != null, "Setup extension with upper CMOS");
        TestDefaultsRoutine(bank.Build(null));
    }

    /// <summary>
    /// More settings with defaults of 0 than the item area has room for: the routine that Load Defaults calls stands for their records.
    /// Values after a wrong CMOS checksum in the board's own POST, regular edits next to it, a smaller set and removal.
    /// </summary>
    static void TestDefaultsRoutine(byte[] image)
    {
        var bios = AwardBios.Load(image);
        byte[] stockSys = bios.SystemModule.GetData();
        Func<AwardBios, byte[]> lang = b => b.Modules.Single(m => m.TypeId == 0x4029).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(bios.Modules.Single(m => m.TypeId == 0x407F).GetData());
        var setup = AwardSetup.Parse(stockSys, lang(bios));
        // one bit in every other byte, so that no two share a record
        var set = new TweakSet { Name = "Defaults" };
        for (int i = 0x40, last = -2; i < setup.MapSize && set.Settings.Count < 20; i++)
        {
            int free = 0xFF & ~setup.UsedMask(i);
            if (free == 0 || i - last < 2 || AwardSetup.ReservedIndex(i)) continue;
            last = i;
            var x = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Line " + i.ToString("X2"), Help = "", CmosIndex = i, CmosMask = free & -free }, Optimized = 0, FailSafe = 0 };
            x.Item.Options.AddRange(new[] { "Auto", "Manual" });
            set.Settings.Add(x);
        }
        set.Settings[1].Optimized = 1;                                    // a record: its two defaults differ
        set.Settings[3].Optimized = set.Settings[3].FailSafe = 1;         // the routine sets this one
        foreach (string line in set.MoveClashing(setup, i => false, extension: true)) Console.WriteLine(line);   // the build does the same
        byte[] built;
        try { built = ExtensionLab.Validate(image, set, 4, AwardBios.TableRomTemplate, 0).Image; }
        catch (InvalidOperationException e) when (e.Message.Contains(" bytes in F000. Only "))
        {
            Console.WriteLine("No room for a single record next to the extension, the same defaults for all: " + e.Message);
            set.Settings[1].Optimized = 0;
            built = ExtensionLab.Validate(image, set, 4, AwardBios.TableRomTemplate, 0).Image;
        }
        catch (InvalidOperationException e) when (e.Message.StartsWith("The settings need")) { Console.WriteLine("Skipped defaults routine: " + e.Message); return; }
        Func<byte[], int[]> stored = b =>
        {
            byte[] s = AwardBios.Load(b).SystemModule.GetData();
            var list = TweaksMenu.ReadExtensionDefaults(s, TweaksMenu.Detect(s, lang(AwardBios.Load(b))).ExtensionOffset);
            return set.Settings.Select(x => list.Where(d => d.Cmos == x.Item.CmosIndex && (d.Mask & x.Item.CmosMask) != 0).Select(d => (d.FailSafe & x.Item.CmosMask) != 0 ? 2 : (d.Optimized & x.Item.CmosMask) != 0 ? 1 : 0).DefaultIfEmpty(-1).Single()).ToArray();
        };
        bios = AwardBios.Load(built);
        byte[] sys = bios.SystemModule.GetData();
        Check(DefaultsRoutine.Installed(sys) && stored(built).Select((v, i) => v == (i == 3 ? 2 : set.Settings[i].Optimized)).All(x => x) && DefaultsRoutine.Read(sys).Any(f => f.FailSafe != 0), "Defaults of " + set.Settings.Count + " settings, " + DefaultsRoutine.Read(sys).Count + " of them by the routine in " + (DefaultsRoutine.Find(sys)?.Far == true ? "E000" : "F000"));
        Check(bios.Build(null).SequenceEqual(built), "Unchanged after opening it again");

        // POST loads the optimized or the fail-safe defaults, so only the settings where both are the same are compared
        for (int round = 0; round < 2; round++)
        {
            var screen = AwardSetupScreen.Open(AwardBios.Load(built));
            screen.StoreDefaults(true);
            var cmos = (byte[])typeof(AwardSetupScreen).GetField("cmos", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(screen);
            foreach (var x in set.Settings) if (round == 0 || x.Item.CmosIndex % 3 != 0) cmos[x.Item.CmosIndex] |= (byte)x.Item.CmosMask;
            var post = screen.Startup();
            post.EnterSetup();
            post.Run(false);
            var now = post.Variables;
            if (now == null)
            {
                var plain = AwardSetupScreen.Open(AwardBios.Load(image)).Startup();
                plain.EnterSetup();
                plain.Run(false);
                Check(plain.Variables == null, "The start gets as far as without the extension");
                Console.WriteLine("Skipped defaults after a wrong CMOS checksum: " + plain.Status);
                break;
            }
            Check(set.Settings.Where((x, i) => i != 1).All(x => (now[x.Item.CmosIndex] & x.Item.CmosMask) == x.Optimized * x.Item.CmosMask), "Every setting has its default after a start with a wrong CMOS checksum");
        }

        var source = TweaksMenu.PageModuleSource;
        try
        {
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            byte[] text = lang(bios), before = (byte[])sys.Clone();
            var tail = TweaksMenu.LiftExtension(sys, ref text);
            TweaksMenu.RestoreExtension(sys, ref text, tail);
            Check(sys.SequenceEqual(before) && DefaultsRoutine.Installed(sys), "Extension taken off and put back with the routine");
        }
        finally { TweaksMenu.PageModuleSource = source; }

        var few = TweakSet.FromXml(set.ToXml());
        few.Settings.RemoveRange(3, few.Settings.Count - 3);
        byte[] small = ExtensionLab.Validate(built, few, 4, AwardBios.TableRomTemplate, 0).Image, fresh = ExtensionLab.Validate(image, few, 4, AwardBios.TableRomTemplate, 0).Image;
        byte[] smallSys = AwardBios.Load(small).SystemModule.GetData();
        byte[] freshSys = AwardBios.Load(fresh).SystemModule.GetData();
        bool tight = DefaultsRoutine.Installed(freshSys);     // no room for records at all: the smaller set has the routine too
        Check((tight || !DefaultsRoutine.Find(sys).Far) && smallSys.SequenceEqual(freshSys), tight ? "A smaller set leaves no trace of the larger one" : "A smaller set goes back to records, without a trace of the routine");
        Check(stored(ExtensionLab.Validate(small, set, 4, AwardBios.TableRomTemplate, 0).Image).SequenceEqual(stored(built)), "And the larger set again");

        byte[] gone = AwardBios.Load(TweaksMenu.RemoveExtension(built)).SystemModule.GetData(), goneSmall = AwardBios.Load(TweaksMenu.RemoveExtension(fresh)).SystemModule.GetData();
        Check(!DefaultsRoutine.Installed(gone) && gone.SequenceEqual(goneSmall), "Removing the extension removes the routine");
    }

    /// <summary>
    /// The arguments found for the BIOS's flash read routine, checked by running the routine itself, then a page with current
    /// values from the ROMSIP table (the lab compares each with the table the straps select).
    /// </summary>
    static void TestFlashReader(byte[] stock, string sets)
    {
        byte[] sys = AwardBios.Load(stock).SystemModule.GetData();
        var reader = FlashReader.Detect(sys, stock);
        Check(reader != null, "Flash read routine " + (reader == null ? "" : reader.Address.ToString("X4") + (reader.Dwords ? ", dwords" : ", bytes") + (reader.Banked ? ", bank" : ", plain address")));
        foreach (int offset in new[] { 0xFFE0, 0x7E00, 0x0010 })
        {
            var cpu = new X86Cpu { Flash = stock, InstructionLimit = 100000 };
            cpu.Load(0xE000, 0, sys.Take(0x10000).ToArray());
            cpu.Load(0xF000, 0, sys.Skip(0x10000).Take(0x10000).ToArray());
            for (int i = 0; i < 0x400; i++) cpu.Wr8(0x30000 + (uint)i, 0xA5);
            cpu.S[X86Cpu.CS] = 0xF000; cpu.S[X86Cpu.SS] = 0x5000; cpu.S[X86Cpu.ES] = 0x3000;
            cpu.R[4] = 0xF000; cpu.R[7] = 0x100; cpu.R[6] = reader.Source(offset); cpu.R[1] = (uint)reader.Count(16);
            cpu.Push(0xFFF0, 16);
            cpu.ExitSegment = 0xF000; cpu.ExitOffset = 0xFFF0;
            cpu.Ip = (uint)reader.Address;
            // the switch to 4 GB segments: only its return matters here, it takes the target and return offsets off the stack
            int gate = sys[0x10000 + reader.Address + 30] | sys[0x10000 + reader.Address + 31] << 8;
            while (!cpu.Exited && cpu.Count < cpu.InstructionLimit)
            {
                if (cpu.S[X86Cpu.CS] == 0xF000 && cpu.Ip == (uint)gate) { cpu.Pop(16); cpu.Ip = cpu.Pop(16); cpu.S[X86Cpu.CS] = (ushort)cpu.Pop(16); continue; }
                cpu.Step();
            }
            var got = Enumerable.Range(0, 0x400).Select(i => cpu.Rd8(0x30000 + (uint)i)).ToArray();
            Check(cpu.Exited && got.Skip(0x100).Take(16).SequenceEqual(stock.Skip(stock.Length - 0x10000 + offset).Take(16)) &&
                got.Where((x, i) => i < 0x100 || i >= 0x110).All(x => x == 0xA5), "The routine reads 16 bytes at " + offset.ToString("X4") + " and nothing else");
        }

        var set = TweakSet.FromXml(File.ReadAllText(TestSet(sets, "nForce2 ROMSIP rows (experimental)")));
        foreach (var s in set.Settings) s.ShowsCurrent = LiveValues.ExtensionField(s) != null;
        Check(set.Settings.Count(s => s.ShowsCurrent) > 2, "ROMSIP table settings with a current value");
        Check(ExtensionLab.Validate(stock, set, 4, AwardBios.TableRomTemplate, 0).Image != null, "Setup extension shows them from the table");

        // the Library's chipset set without what only the ROMSIP profile hook can apply
        var chipset = TweakSet.FromXml(File.ReadAllText(Path.Combine(sets, "EXT_Chipset_Settings.nf2tweaks")));
        Check(chipset.NeedRomsipHook().Count > 2, "ROMSIP table settings in the chipset set");
        int before = chipset.Settings.Count, idle = chipset.NeedRomsipHook().Count;
        chipset.RemoveWithLabels(chipset.NeedRomsipHook());
        Check(chipset.NeedRomsipHook().Count == 0 && chipset.Settings.Count < before - idle && !chipset.Settings.Last().IsLabelLine, "They and their empty heading are left out: " + chipset.Settings.Count + " of " + before + " rows stay");
        var room = AwardBios.Load(stock);
        byte[] roomSys = room.SystemModule.GetData();
        var taken = AwardSetup.Parse(roomSys, room.Modules.Single(m => m.TypeId == 0x4029).GetData()).Items.Where(i => i.CmosIndex >= 0x80).Select(i => (int)i.CmosIndex).ToList();
        if (UpperCmos.Detect(roomSys, taken).Supported)
        {
            UpperCmos.Apply(roomSys, taken);
            room.ReplaceModule(room.SystemModule, roomSys, null);
            Check(ExtensionLab.Validate(room.Build(null), chipset, 4, AwardBios.TableRomTemplate, 0).Image != null, "The rest builds, with current values");
        }

        // the routine made unknown: one message with every setting, unless the call in the ROMSIP check still tells where it is
        var broken = AwardBios.Load(stock);
        sys[0x10000 + reader.Address] = 0x90;
        broken.ReplaceModule(broken.SystemModule, sys, null);
        string refused = null;
        byte[] brokenImage = broken.Build(null);
        bool called = FlashReader.Detect(AwardBios.Load(brokenImage).SystemModule.GetData(), brokenImage) != null;
        try { ExtensionLab.Validate(brokenImage, set, 4, AwardBios.TableRomTemplate, 0); } catch (Exception ex) { refused = ex.Message; }
        if (called) { Check(refused == null, "Without the routine's own code the call in the ROMSIP check is used"); return; }
        Check(refused != null && set.Settings.Where(s => s.ShowsCurrent).All(s => refused.Contains(s.Item.Name)), "Without the routine one message names them all");
        foreach (var s in set.Settings) s.ShowsCurrent = false;
        Check(ExtensionLab.Validate(broken.Build(null), set, 4, AwardBios.TableRomTemplate, 0).Image != null, "and the page builds with the current values off");
    }

    /// <summary>
    /// The ROMSIP profile selector and table settings on EPoX: a page with both, saving and loading, a change in the board's own
    /// Setup, the BPL next to the records, and everything taken out again.
    /// </summary>
    static void TestRomsipEpox(byte[] stock, string sets)
    {
        var plain = AwardBios.Load(stock);
        var ready = plain.RomsipProfilesInfo;
        string reason;
        if (RomsipProfiles.FindEpox(plain.SystemModule.GetData(), out reason) == null)
        {
            if (ready.Supported) { Console.WriteLine("Skipped EPoX ROMSIP hook: this BIOS takes the usual one"); return; }
            Check(!ready.Supported && ready.Reason.Contains("(EPoX)"), "ROMSIP profiles are refused on this version: " + ready.Reason);
            return;
        }
        Check(ready.State == RomsipProfiles.HookState.Ready && ready.Capacity >= 8, "EPoX ROMSIP hook: " + ready.Describe());

        var set = TweakSet.FromXml(File.ReadAllText(TestSet(sets, "nForce2 ROMSIP rows (experimental)")));
        var tables = plain.GetRomsipTables();
        var selector = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "ROMSIP Table", Help = "", CmosIndex = 0x4F, CmosMask = 3 } };
        selector.Item.Options.AddRange(new[] { "Auto", "One", "Two", "Three" });
        for (int i = 1; i < 4; i++)
        {
            var table = (byte[])tables[i % tables.Length].Clone();
            table[0x24] ^= (byte)i;
            table[0xA6] ^= 1;
            selector.Profiles.Add(new RomsipProfiles.Profile { Label = selector.Item.Options[i], Table = table });
        }
        set.Settings.Insert(0, selector);
        byte[] image = ExtensionLab.Validate(stock, set, 4, AwardBios.TableRomTemplate, 0).Image;

        var bios = AwardBios.Load(image);
        var info = bios.RomsipProfilesInfo;
        Check(info.State == RomsipProfiles.HookState.Applied && info.Profiles.Count == 3 && info.Profiles.Zip(selector.Profiles, (a, b) => a.Label == b.Label && a.Table.SequenceEqual(b.Table)).All(x => x),
            "ROMSIP profiles in the image: " + info.Describe());
        byte[] sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
        var packed = AwardBios.LoadRaw(image);
        byte[] packedExt = packed.Modules.Single(m => m.TypeId == 0x407F).GetData();
        Check(!RomsipProfiles.FindEpox(sys, out reason).Hooked && RomsipProfiles.FindEpox(packed.SystemModule.GetData(), out reason).Hooked && packedExt.Length > ext.Length &&
            packedExt.Take(ext.Length).SequenceEqual(ext), "The hook is in the saved modules only, " + (packedExt.Length - ext.Length) + " bytes");
        Check(!bios.IsModified && bios.Warnings.Count == plain.Warnings.Count && bios.FreeSpace == packed.FreeSpace && bios.Build(null).SequenceEqual(image), "An opened image is unchanged and builds the same bytes, " + bios.FreeSpace + " free");
        var log = new List<string>();
        Check(RomsipProfiles.Verify(sys, ext, image, log) == null, "EPoX check and update against the BIOS without the hook: " + string.Join(", ", log));

        TestRomsipEpoxSetup(bios, set.Settings.First(s => s.Writes.Count > 0).Item.Name.Trim());

        if (image.Length == 0x40000)
        {
            byte[] bpl = plain.GetBpl();
            string message;
            Check(bios.GetBpl().SequenceEqual(bpl) && bios.CheckBpl(bpl, out message), "The BPL is read without the records behind it");
            bios.ReplaceBpl(bpl);
            Check(bios.Build(null).SequenceEqual(image), "Replacing the BPL keeps them");
            for (int i = info.RawBase - bios.BplStart; i < info.RawBase - bios.BplStart + 0x40; i++) bpl[i] = 0x5A;
            Check(!bios.CheckBpl(bpl, out message) && message.Contains("Remove the profiles first"), "A BPL that needs their room is refused");
        }

        // the profiles changed from the ROMSIP page, the page edited, and the profiles removed from there
        var steps = new List<string>();
        var fewer = RomsipSelector.Apply(AwardBios.Load(image), info.Profiles.Take(2).ToList(), 0x4F, 3, AwardBios.TableRomTemplate, steps);
        byte[] two = fewer.Build(null);
        Check(AwardBios.Load(two).RomsipProfilesInfo.Profiles.Count == 2 && RomsipProfiles.Verify(sys, ext, two, null) == null, "Two profiles instead of three");
        var page = AwardBios.Load(two);
        var menu = TweaksMenu.Detect(page.SystemModule.GetData(), page.Modules.Single(m => m.TypeId == 0x4029).GetData());
        var launch = SetupScreen.Load(page.SystemModule.GetData(), page.Modules.Single(m => m.TypeId == 0x4029).GetData(), ext, TweaksMenu.PageModuleOf(page)).Items.Single(i => i.Offset == menu.ExtensionOffset);
        var edit = TweakSet.ReadExtension(page, launch);
        Check(edit.Settings.Count(s => s.Profiles.Count == 2) == 1, "The page is read back with its profiles");
        edit.RemoveSettings(new[] { edit.Settings.Last(s => s.Writes.Count > 0) });
        var edited = AwardBios.Load(ExtensionLab.Validate(two, edit, launch.Page, AwardBios.TableRomTemplate, 0).Image);
        Check(edited.RomsipProfilesInfo.State == RomsipProfiles.HookState.Applied && edited.RomsipProfilesInfo.Profiles.Count == 2, "The page edited, the profiles kept");
        var none = RomsipSelector.Apply(edited, null, -1, 0, AwardBios.TableRomTemplate, steps);
        Check(none.RomsipProfilesInfo.State == RomsipProfiles.HookState.Ready, "The profiles removed, the page stays");

        // damaged: reported, and not saved
        foreach (int at in new[] { info.RawBase + 0x40, info.RawBase - 0x0B })
        {
            var damaged = (byte[])image.Clone();
            damaged[at] ^= 1;
            var broken = AwardBios.Load(damaged);
            bool refused = false;
            try { broken.Build(null); } catch (InvalidOperationException) { refused = true; }
            Check(broken.RomsipProfilesInfo.InvalidHook && refused, "A damaged record at " + at.ToString("X") + " is reported");
        }

        bios = AwardBios.Load(image);
        bios.RemoveRomsipProfiles();
        byte[] without = bios.Build(null);
        var clean = AwardBios.LoadRaw(without);
        Check(clean.SystemModule.GetData().SequenceEqual(sys) && clean.Modules.Single(m => m.TypeId == 0x407F).GetData().SequenceEqual(ext) &&
            Enumerable.Range(0, stock.Length - bios.ModuleAreaLimit).Select(i => i + bios.ModuleAreaLimit).Where(i => i < info.RawBase + 3 * RomsipProfiles.RecordSize && i >= info.RawBase - 16).All(i => without[i] == stock[i]),
            "Removing the profiles takes the hook and the records out");
        Check(AwardBios.Load(without).RomsipProfilesInfo.State == RomsipProfiles.HookState.Ready, "and leaves room for new ones");
    }

    /// <summary>In the board's own Setup: a changed table setting requests the update at Save and Exit, an unchanged save does not.</summary>
    static void TestRomsipEpoxSetup(AwardBios bios, string setting)
    {
        var modules = TweaksMenu.PageModuleSource;
        try
        {
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            string reason;
            byte[] sys = bios.SystemModule.GetData(), lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var site = RomsipProfiles.FindEpox(sys, out reason);
            var fsb = AwardSetup.Parse(sys, lang).Items.First(i => i.Offset == site.Fsb);
            var menu = TweaksMenu.Detect(sys, lang);
            string launcher = TweaksMenu.ReadItemText(sys, lang, menu.ExtensionOffset).Name.Trim();
            foreach (bool change in new[] { false, true })
            {
                // CMOS of a board that has started once: C6h and C7h hold the clocks of the FSB setting
                var screen = AwardSetupScreen.Open(bios);
                screen.StoreDefaults(true);
                var cmos = screen.Cmos;
                int cell = site.RowAt + ((cmos[fsb.CmosIndex] & fsb.CmosMask) << site.RowShift);
                screen.Cmos[0xC6] = sys[cell];
                screen.Cmos[0xC7] = sys[cell + site.RowSecond];
                screen.Start();
                Func<string, bool> find = t =>
                {
                    for (int k = 0; k < 40; k++, screen.Press(AwardSetupScreen.KeyDown))
                    {
                        var lines = ScreenText(screen).Split('\n');
                        int r = Array.FindIndex(lines, x => x.Contains(t));
                        if (r < 0) continue;
                        screen.Select(r, lines[r].IndexOf(t));
                        return true;
                    }
                    return false;
                };
                bool opened = find("Advanced Chipset");
                screen.Press(AwardSetupScreen.KeyEnter);
                opened &= find(launcher);
                screen.Press(AwardSetupScreen.KeyEnter);
                opened &= find(setting);
                Check(opened, "The page opens in the board's own Setup");
                if (change) screen.Press(0x4E2B);
                screen.Press(0x011B);
                screen.Press(0x4400);
                screen.Press(0x1579);
                screen.Press(AwardSetupScreen.KeyEnter);
                Check(screen.Ended && screen.Error == null && ((screen.Cmos[0xC8] & 1) != 0) == change,
                    change ? "A changed table setting asks for the update" : "A save without changes does not ask for the update");
            }
        }
        finally { TweaksMenu.PageModuleSource = modules; }
    }

    /// <summary>A setting in the upper bank, changed and saved in the board's own Setup, is still there at the next start.</summary>
    static void TestUpperSave(AwardBios image, UpperCmos.Info bank)
    {
        var current = UpperCmos.Current;
        UpperCmos.Current = bank;
        try { using (new TweaksMenu.PageSelectionEdit())
        {
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            byte[] sys = image.SystemModule.GetData(), lang = lm.GetData(), ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            TweaksMenu.Relocate(sys, ext);
            var entry = AwardSetup.Parse(sys, lang).Items.First(i => (i.Name ?? "").Contains("Integrated Peripherals"));
            TweaksMenu.SelectedPage = entry.SubPage;
            var def = ExampleSetting(3);
            def.Name = "Upper test";
            def.CmosIndex = bank.AllocationFirst;
            def.Row = 0;
            def.Options.Clear();
            def.Options.AddRange(new[] { "Alpha", "Beta" });
            TweaksMenu.WriteItem(sys, ref lang, -1, def, ext: ext);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image = AwardBios.Load(image.Build(null));

            var screen = AwardSetupScreen.Load(image);
            Func<string, bool> find = t =>
            {
                for (int k = 0; k < 40; k++, screen.Press(AwardSetupScreen.KeyDown))
                {
                    var lines = ScreenText(screen).Split('\n');
                    int r = Array.FindIndex(lines, x => x.Contains(t));
                    if (r < 0) continue;
                    screen.Select(r, lines[r].IndexOf(t));
                    return true;
                }
                return false;
            };
            Func<string> value = () => ScreenText(screen).Split('\n').First(x => x.Contains("Upper test"));
            Check(find("Integrated Peripherals"), "Page for the upper setting");
            screen.Press(AwardSetupScreen.KeyEnter);
            Check(find("Upper test") && value().Contains("Alpha"), "Upper setting in the board's own Setup");
            screen.Press(0x4E2B);
            Check(value().Contains("Beta"), "Upper setting changes");
            screen.Press(0x011B);
            screen.Press(0x4400);
            screen.Press(0x1579);
            screen.Press(AwardSetupScreen.KeyEnter);
            var saved = screen.SavedChanges.ToDictionary(c => c.Item1, c => c.Item3);
            Check(screen.Ended && screen.Error == null && saved.ContainsKey(bank.AllocationFirst) && (saved[bank.AllocationFirst] & 3) == 1 && saved.ContainsKey(bank.Check + 1),
                "Setup saves the upper setting and its checksum");
            screen.Start();
            find("Integrated Peripherals");
            screen.Press(AwardSetupScreen.KeyEnter);
            Check(find("Upper test") && value().Contains("Beta"), "The upper setting is still there at the next start");
        } }
        finally { UpperCmos.Current = current; }
    }

    static void TestBlankSlots(byte[] stock, int expected)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(stock);
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            var sys = image.SystemModule.GetData();
            var slots = TweaksMenu.ReusableSlots(sys, lang, ext);
            if (expected == 0)
            {
                Check(slots.Count == 0 && AwardSetup.Parse(sys, lang).Items.Any(i => i.Offset == 0x5E3 && i.Name.Contains("tRC")),
                    "Digitalbath populated settings excluded from blank reuse");
                Check(TweaksMenu.CanRemove(sys, lang, ext, 0x150F)?.Contains("code refers") == true, "Referenced stock record protected");
                var linked = ext.Concat(new byte[] { 0xBB, 0xE3, 0x05, 0x90 }).ToArray();
                Check(TweaksMenu.CanRemove(sys, lang, linked, 0x5E3)?.Contains("code refers") == true, "New reference prevents blanking");
                var before = sys.ToArray();
                for (int i = 0; i < 5; i++)
                    TweaksMenu.RemoveItem(sys, lang, ext, 0x5E3 + i * 25);
                Check(before.Take(0x105E3).SequenceEqual(sys.Take(0x105E3)) &&
                    before.Skip(0x10660).SequenceEqual(sys.Skip(0x10660)), "Fixed record neighbors unchanged");
                image.SystemModule.SetData(sys);
                sys = AwardBios.Load(image.Build(null)).SystemModule.GetData();
                Check(TweaksMenu.ReusableSlots(sys, lang, ext).Count == 5, "Cleared records survive reopen");
                slots = TweaksMenu.ReusableSlots(sys, lang, ext);
                expected = 9;
            }
            Check(slots.Count > 0, "Blank records detected");
            var referenced = ext.Concat(new byte[] { 0xBB, (byte)slots[0], (byte)(slots[0] >> 8), 0x90 }).ToArray();
            Check(!TweaksMenu.ReusableSlots(sys, lang, referenced).Contains(slots[0]), "Referenced blank excluded");
            TweaksMenu.EnableBlankSlots(sys, ref lang, ext);
            var initial = sys.ToArray();
            var state = TweaksMenu.Detect(sys, lang);
            TweaksMenu.SelectedPage = state.Pages.First(p => !state.IsMenu(p.Id)).Id;
            int count = state.FreeSettings;
            Check(count == slots.Count + state.FreeRecords && (expected < 0 || count == expected), "Blank capacity " + count);
            for (int k = 0; k < count; k++)
            {
                var def = ExampleSetting(1 << (k % 8));
                def.Name = "Test " + k;
                def.CmosIndex = 0x70 + k / 8;
                def.Row = k + 1;
                TweaksMenu.WriteItem(sys, ref lang, -1, def, ext: ext);
            }
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            state = TweaksMenu.Detect(sys, lang);
            Check(state.FreeSettings == 0 && state.Reused.Count == slots.Count &&
                AwardSetup.Parse(sys, lang).Items.Count(i => state.IsSetting(i)) == count, "Blank settings survive reopening");
            foreach (int off in slots)
            {
                var def = TweaksMenu.ReadItem(sys, lang, off);
                def.Name = "Updated";
                TweaksMenu.WriteItem(sys, ref lang, off, def, ext: ext);
                TweaksMenu.RemoveItem(sys, lang, ext, off);
                Check(sys.Skip(65536 + off).Take(25).SequenceEqual(initial.Skip(65536 + off).Take(25)), "Blank restored in place");
            }
            Check(TweaksMenu.Detect(sys, lang).FreeSettings == slots.Count, "Blank capacity recovered");
        }
    }

    static void TestPackedSetup(byte[] stock, string board, string library)
    {
        var fixture = AwardBios.Load(stock);
        fixture.ReplaceBpl(File.ReadAllBytes(Path.Combine(library, "BPL317-cpc-off.bpl")), true);
        TestBarPrefixHooks(fixture.Build(null), board);
        if (board == "B72") TestRomsipEditing(stock, board);
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(stock);
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            var sys = image.SystemModule.GetData();
            var original = sys.ToArray();
            var st = TweaksMenu.Detect(sys, lang);
            Check(st.CanPackExtra, board + " compact area found");
            foreach (int i in new[] { 0xDEB6, 0xDF80, 0xDF82, 0xDFFF, 0xE000 })
            {
                var bad = sys.ToArray();
                bad[0x10000 + i] ^= 1;
                var before = bad.ToArray();
                bool refused = false;
                try { TweaksMenu.Relocate(bad, ext, true); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused && before.SequenceEqual(bad), board + " protects boundary " + i.ToString("X"));
            }
            TweaksMenu.Relocate(sys, ext, true);
            Check(TweaksMenu.Detect(sys, lang).FreeRecords == 5, board + " five setup records");
            TweaksMenu.AddSubmenu(sys, ref lang, 1, "Extra options");
            int page = TweaksMenu.SelectedPage;
            TweaksMenu.EnsureNotEmpty(sys, ref lang, page);
            for (int k = 0; k < 4; k++)
            {
                var def = ExampleSetting(1 << k);
                def.Row = k + 1;
                TweaksMenu.WriteItem(sys, ref lang, -1, def, ext: ext);
            }
            bool full = false;
            try { TweaksMenu.WriteItem(sys, ref lang, -1, ExampleSetting(16), ext: ext); }
            catch (InvalidOperationException) { full = true; }
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var after = TweaksMenu.Detect(sys, lang);
            Check(full && after.Unsupported == null && after.FreeRecords == 0 && after.Page == page &&
                AwardSetup.Parse(sys, lang).Items.Count(i => after.IsSetting(i)) == 4,
                board + " submenu and four settings survive reopening");
            // the extra range's texts are looked up in _EN_CODE.BIN only behind a "$ml$" mark; its two list pointers may move past it
            int list = LiveValues.ListSlot(ext, st.RangeEntry - st.RangeTable, out _, out _) + 0x10000;
            int texts = 0x10000 + BitConverter.ToUInt16(sys, list);
            Check(Encoding.ASCII.GetString(sys, texts - 4, 4) == "$ml$" && BitConverter.ToUInt16(sys, list + 2) == texts - 0x10000 + 2 &&
                original.Skip(texts - 4).Take(8).All(x => x == 0), board + " extra range has its own marked text list");
            Check(Enumerable.Range(0, sys.Length).All(i => sys[i] == original[i] ||
                (i >= list && i < list + 4) || (i >= texts - 4 && i < texts) ||
                (i >= 0x10000 + st.RangeEntry && i < 0x10004 + st.RangeEntry) ||
                (i >= 0x1DF82 && i < 0x1DFFF)), board + " preserves hidden records, routing data and Phoenix header");
        }
    }

    static void TestBarPrefixHooks(byte[] stock, string board)
    {
        var spots = CommandRateHook.FindSpots(stock);
        Check(spots.Count == 2 && spots.All(s => stock[s] == 0xBE && stock[s-75] == 0x66),
            board + " finds the calls after PCI initialization");
        foreach (int spot in spots)
        {
            foreach (int delta in new[]{-75,-50,-25,-1,7})
            {
                var invalid = (byte[])stock.Clone();
                invalid[spot+delta] ^= 1;
                Check(CommandRateHook.Detect(invalid).State == CommandRateHook.HookState.Unsupported &&
                      EarlyHook.Detect(invalid).State == EarlyHook.HookState.Unsupported,
                      board + " rejects an altered initialization sequence");
            }
        }
        stock = WithCpcOff(stock);
        var image = AwardBios.Load(stock);
        image.SetCommandRateHook(true);
        var field = new NftField { CmosIndex=0x75, CmosMask=1, Early=true };
        field.Actions.Add(new NftAction { PciAddress=0x80000040, WriteMask=1, Multiplier=1 });
        image.SetEarlyWrites(new[]{field});
        var saved = image.Build(null);
        image = AwardBios.Load(saved);
        Check(image.EarlyHookInfo.State==EarlyHook.HookState.Applied &&
            image.CommandRateHookInfo.State==CommandRateHook.HookState.Applied &&
            spots.All(s=>saved.Skip(s-75).Take(75).SequenceEqual(stock.Skip(s-75).Take(75))),
            board + " chained hooks preserve PCI initialization");
        image.SetEarlyWrites(new NftField[0]);
        image.SetCommandRateHook(false);
        // A stock rebuild already normalizes module checksum bytes on some images.
        Check(image.Build(null).SequenceEqual(AwardBios.Load(stock).Build(null)),
              board + " removing both hooks restores the baseline rebuild");
    }

    static void TestCompactAward(byte[] stock, string folder)
    {
        var image = AwardBios.Load(stock);
        Check(image.BplVersion.Contains("4.35") && image.ModuleAreaEnd == 0x53C89 &&
            image.ModuleAreaLimit == image.DecompBlockStart && image.Build(null).SequenceEqual(stock),
            "MSI B72 original module suffix and image preserved");
        var changed = (byte[])stock.Clone();
        changed[0x53C99] = 1;
        changed[Global] = changed[Global + 1] = (byte)(changed.Skip(image.ModuleAreaStart)
            .Take(Global - image.ModuleAreaStart).Sum(x => (int)x) & 255);
        Check(AwardBios.Load(changed).ModuleAreaLimit == 0x53C98, "MSI B72 protects additional gap data");
        foreach (var path in Directory.GetFiles(folder, "*.bpl"))
        {
            var data = File.ReadAllBytes(path);
            var a = AwardBios.Load(stock);
            string reason;
            Check(a.CanOfferBpl(data, out reason), "MSI B72 accepts " + Path.GetFileName(path));
            a.ReplaceBpl(data, true);
            var saved = a.Build(null);
            Check(AwardBios.Load(saved).GetBpl().SequenceEqual(data) &&
                saved.Take(a.BplStart).SequenceEqual(stock.Take(a.BplStart)) &&
                saved.Skip(a.BplStart + a.BplLength).SequenceEqual(stock.Skip(a.BplStart + a.BplLength)),
                "MSI B72 exact BPL round trip " + Path.GetFileName(path));
        }

        using (new TweaksMenu.PageSelectionEdit())
        {
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var sys = image.SystemModule.GetData();
            var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
            LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
            var old = (byte[])sys.Clone();
            var st = TweaksMenu.Detect(sys, lang);
            Check(st.ExtraRange && !st.Relocated && st.Unsupported == null, "MSI B72 offers extra range");
            sys[0x10000 + st.FreeStart] = 1;
            var other = TweaksMenu.Detect(sys, lang);
            Check(other.Unsupported != null || other.CheckStart > st.FreeStart || other.CheckEnd <= st.FreeStart, "MSI B72 protects occupied setup space");
            if (other.Unsupported == null) Console.WriteLine("  other empty area: F000:" + other.CheckStart.ToString("X4") + ", " + other.ExtraRecords + " records");
            sys[0x10000 + st.FreeStart] = 0;
            TweaksMenu.Relocate(sys, ext);
            Check(TweaksMenu.Detect(sys, lang).FreeRecords == 4, "MSI B72 four extra records");
            var stockPage = (byte[])sys.Clone();
            var stockLang = (byte[])lang.Clone();
            TweaksMenu.SelectedPage = 1;
            for (int i = 0; i < 4; i++)
            {
                var def = new TweaksMenu.ItemDef { Name = "Existing " + i, CmosIndex = 0x70, CmosMask = 1 << i,
                    Row = TweaksMenu.NextRow(AwardSetup.Parse(stockPage, stockLang), 1) };
                def.Options.AddRange(new[] { "Auto", "On" });
                TweaksMenu.WriteItem(stockPage, ref stockLang, -1, def);
            }
            var full = TweaksMenu.Detect(stockPage, stockLang);
            Check(full.FreeRecords == 0 && full.StockPageSelected &&
                AwardSetup.Parse(stockPage, stockLang).Items.Count(i => full.IsSetting(i)) == 4,
                "MSI B72 existing page holds four settings");
            TweaksMenu.AddSubmenu(sys, ref lang, 1, "Extra options");
            int page = TweaksMenu.SelectedPage;
            TweaksMenu.EnsureNotEmpty(sys, ref lang, page);
            for (int i = 0; i < 3; i++)
            {
                var def = new TweaksMenu.ItemDef { Name = "Option " + i, CmosIndex = 0x70, CmosMask = 1 << i, Row = i + 1 };
                def.Options.AddRange(new[] { "Auto", "On" });
                TweaksMenu.WriteItem(sys, ref lang, -1, def);
                TweaksMenu.RemovePlaceholder(sys, lang, ext, page);
            }
            var rom = NftRom.Parse(File.ReadAllBytes(Path.Combine(folder, "..", "ROM", "NF2_OROM_v2.0_table.bin")));
            TweakSet.PruneRom(sys, lang, rom);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
            var output = image.Build(null);
            image = AwardBios.Load(output);
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var now = TweaksMenu.Detect(sys, lang);
            Check(now.ExtraRange && now.FreeRecords == 0 && now.Label == "Extra options" &&
                AwardSetup.Parse(sys, lang).Items.Count(i => now.IsSetting(i)) == 3 &&
                sys.Skip(0x10000 + st.RangeStart).Take(st.RangeEnd - st.RangeStart)
                    .SequenceEqual(old.Skip(0x10000 + st.RangeStart).Take(st.RangeEnd - st.RangeStart)) &&
                output[image.ModuleAreaEnd + 15] == 0 && image.ModuleAreaLimit == image.DecompBlockStart,
                "MSI B72 submenu and three settings survive repacking with stock menu intact");
        }
    }

    /// <summary>A BPL built for a 256 KB board (F000:3000, with that area's AA 55 marker) on a 512 KB image that holds an NVMM BPL, which doesn't tell its address.</summary>
    static void TestBplOverNvmm(byte[] stock, string folder)
    {
        var a = AwardBios.Load(stock);
        if (a.BplLinkBase >= 0)
        {
            a.ReplaceBpl(File.ReadAllBytes(Path.Combine(folder, "nvmm-431.bpl")), true);
            a = AwardBios.Load(a.Build(null));
        }
        Check(a.BplLinkBase < 0 && a.BplAddress == 0, "address of an NVMM image taken from its BPL area");

        string text;
        byte[] plain = File.ReadAllBytes(Path.Combine(folder, "BPL319-cpc-on.bpl"));
        byte[] small = BplRelocate.Convert(plain, 0x3000, out text);
        int code = Bpl.CodeLength(plain);
        Array.Resize(ref small, 0x4D00);
        for (int i = code; i < small.Length; i++) small[i] = 0;
        small[0x4CFE] = 0xAA;
        small[0x4CFF] = 0x55;
        Check(!a.NeedsBplConversion(plain) && a.NeedsBplConversion(small), "BPL for F000:3000 needs a conversion over NVMM");
        Check(a.CanSelectBpl(small, out text) && text.StartsWith("Built for F000:3000, will be converted to F000:0000") && text.Contains("Longer than"), "19,712-byte BPL accepted: " + text);
        a.ReplaceBpl(small, true);
        a = AwardBios.Load(a.Build(null));
        Check(a.CanSave && a.BplLinkBase == 0 && a.GetBpl().Take(code).SequenceEqual(plain.Take(code)) && Bpl.CodeLength(a.GetBpl()) == code,
            "converted BPL equals the file for F000:0000");

        byte[] longer = (byte[])small.Clone();
        longer[0x4C10] = 1;
        Check(!a.CanSelectBpl(longer, out text) && text.StartsWith("Too large"), "BPL with data past the area refused");
        byte[] unknown = (byte[])small.Clone();
        unknown[9] ^= 1;
        Check(!a.CanSelectBpl(unknown, out text) && text.Contains("can't be converted"), "BPL that can't be converted refused");
    }

    /// <summary>"CPU Multiplier" of the multiplier patch moved to a new Setup extension: it keeps its CMOS bits, mark included, so the patch still reads it.</summary>
    static void TestMoveMultiplier(byte[] stock)
    {
        var source = TweaksMenu.PageModuleSource;
        var upper = UpperCmos.Current;
        try
        {
            var bios = AwardBios.Load(stock);
            UpperCmos.Current = UpperCmos.Detect(bios.SystemModule.GetData());
            Func<ushort, AwardModule> module = id => bios.Modules.Single(m => m.TypeId == id);
            Func<AwardSetup> cmos = () => AwardSetup.ParseCmos(bios.SystemModule.GetData(), module(0x4029).GetData(), TweaksMenu.PageModuleOf(bios));
            Func<MultiplierSmi.Info> patch = () => MultiplierSmi.Detect(module(MultiplierSmi.SmmModuleId).GetData(), null, true);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            LayoutFormat.Current = LayoutFormat.FromAwardext(module(0x407F).GetData());

            bios.ReplaceModule(module(MultiplierSmi.SmmModuleId), MultiplierSmi.Apply(module(MultiplierSmi.SmmModuleId).GetData(), true), null);
            byte[] sys = bios.SystemModule.GetData(), lang = module(0x4029).GetData(), ext = module(0x407F).GetData();
            int index, mask;
            var before = cmos();
            MultiplierItem.Add(sys, ref lang, ext, before, null, true, out index, out mask);
            var choice = MultiplierItem.Choice(index, mask, before.Upper);
            int port = patch().Port;
            choice.Tasks = MultiplierPost.Install(sys, port, choice.MarkIndex, choice.Mark);
            choice.Mhz = MultiplierPost.ClockAt(sys);
            bios.ReplaceModule(module(MultiplierSmi.SmmModuleId), MultiplierSmi.ApplySetup(module(MultiplierSmi.SmmModuleId).GetData(), true, choice), null);
            bios.ReplaceModule(bios.SystemModule, sys, null);
            bios.ReplaceModule(module(0x4029), lang, null);
            bios.ReplaceModule(module(0x407F), ext, null);
            bios = AwardBios.Load(bios.Build(null));

            var item = MultiplierItem.Find(cmos(), index, mask);
            Check(item != null && !item.IsExtension && patch().Setup != null, "CPU Multiplier added to a setup page");
            byte[] moved = AwardBios.MoveToExtension(bios.Build(null), new[] { item.Offset }, -1, "Advanced", ExtensionLayout.Classic, "", AwardBios.TableRomTemplate).Image;
            bios = AwardBios.Load(moved);
            Action<string> check = name =>
            {
                item = MultiplierItem.Find(cmos(), index, mask);
                var setup = patch().Setup;
                Check(item != null && item.IsExtension && setup != null && setup.Index == index && (setup.Mask | setup.Mark) == mask &&
                    MultiplierPost.IsInstalled(bios.SystemModule.GetData(), port, setup.MarkIndex, setup.Mark), name);
            };
            check("CPU Multiplier moved to the extension on the same CMOS bits");

            var launch = SetupScreen.Load(bios.SystemModule.GetData(), module(0x4029).GetData(), module(0x407F).GetData(), TweaksMenu.PageModuleOf(bios)).Items.Single(i => i.Extension != null);
            var set = TweakSet.ReadExtension(bios, launch);
            var bits = cmos().FreeRuns(2, false).First(x => x.Item1 != index);
            var more = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Another", Help = "", CmosIndex = bits.Item1, CmosMask = bits.Item2 }, Optimized = 0, FailSafe = 0 };
            more.Item.Options.AddRange(new[] { "Off", "On" });
            set.Settings.Add(more);
            bios = AwardBios.Load(ExtensionLab.Validate(moved, set, launch.Page, AwardBios.TableRomTemplate, 0).Image);
            check("CPU Multiplier stays on its CMOS bits when the extension is rebuilt");
        }
        finally { TweaksMenu.PageModuleSource = source; UpperCmos.Current = upper; }
    }

    /// <summary>The multiplier list of ASUS boards made longer (12.5x to 24x), read back by the patch, and restored.</summary>
    static void TestMultiplierPatch(byte[] stock)
    {
        var source = TweaksMenu.PageModuleSource;
        var upper = UpperCmos.Current;
        var layout = LayoutFormat.Current;
        try
        {
            AwardBios original = AwardBios.Load(stock), bios = AwardBios.Load(stock);
            Func<int, AwardModule> module = id => bios.Modules.Single(m => m.TypeId == id);
            Action<int, byte[]> replace = (id, data) => bios.ReplaceModule(module(id), data, null);
            Func<MultiplierSmi.Info> patch = () => MultiplierSmi.Detect(module(MultiplierSmi.SmmModuleId).GetData(), null, true);
            Action reload = () => bios = AwardBios.Load(bios.Build(null));
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            UpperCmos.Current = UpperCmos.Detect(bios.SystemModule.GetData());
            LayoutFormat.Current = LayoutFormat.FromAwardext(module(0x407F).GetData());

            var info = patch();
            Check(info.State == MultiplierSmi.State.Stock && info.CanApply, "multiplier patch fits: " + info);
            replace(MultiplierSmi.SmmModuleId, MultiplierSmi.Apply(module(MultiplierSmi.SmmModuleId).GetData(), true));
            reload();
            Check(patch().State == MultiplierSmi.State.Applied && patch().Setup == null, "multiplier patch saved");

            byte[] sys = bios.SystemModule.GetData(), lang = module(0x4029).GetData(), ext = module(0x407F).GetData();
            var choice = MultiplierItem.Native(sys, lang, ext, bios.BootImage(), AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios)));
            if (choice != null)
            {
                choice.Tasks = MultiplierPost.Install(sys, info.Port, choice.MarkIndex, choice.Mark);
                choice.Mhz = MultiplierPost.ClockAt(sys);
                replace(MultiplierSmi.SmmModuleId, MultiplierSmi.ApplySetup(module(MultiplierSmi.SmmModuleId).GetData(), true, choice));
                bios.ReplaceModule(bios.SystemModule, sys, null);
                reload();
                var setup = patch().Setup;
                Check(setup != null && setup.SameAs(choice) && MultiplierPost.IsInstalled(bios.SystemModule.GetData(), info.Port, choice.MarkIndex, choice.Mark), "multiplier patch with the board's own Setup item saved");
                sys = bios.SystemModule.GetData();
                MultiplierPost.Remove(sys, setup.Tasks);
                bios.ReplaceModule(bios.SystemModule, sys, null);
            }
            replace(MultiplierSmi.SmmModuleId, MultiplierSmi.Remove(module(MultiplierSmi.SmmModuleId).GetData(), null, true));
            reload();
            Check(original.Modules.Count == bios.Modules.Count && original.Modules.Zip(bios.Modules, (a, b) => a.TypeId == b.TypeId && a.GetData().SequenceEqual(b.GetData())).All(same => same),
                "multiplier patch removed, all modules as before");
        }
        finally { TweaksMenu.PageModuleSource = source; UpperCmos.Current = upper; LayoutFormat.Current = layout; }
    }

    static void TestMultiplierList(byte[] stock)
    {
        var source = TweaksMenu.PageModuleSource;
        var upper = UpperCmos.Current;
        var layout = LayoutFormat.Current;
        try
        {
            var bios = AwardBios.Load(stock);
            Func<ushort, AwardModule> module = id => bios.Modules.Single(m => m.TypeId == id);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            UpperCmos.Current = UpperCmos.Detect(bios.SystemModule.GetData());
            LayoutFormat.Current = LayoutFormat.FromAwardext(module(0x407F).GetData());
            byte[] sys = bios.SystemModule.GetData(), lang = module(0x4029).GetData(), ext = module(0x407F).GetData(), smm = module(MultiplierSmi.SmmModuleId).GetData();
            byte[] oldSys = (byte[])sys.Clone(), oldLang = (byte[])lang.Clone(), oldExt = (byte[])ext.Clone();
            Func<AwardSetup> cmos = () => AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios));
            Func<MultiplierSmi.SetupChoice> native = () => MultiplierItem.Native(sys, lang, ext, bios.BootImage(), cmos());

            var narrow = native();
            string why = MultiplierList.Check(sys, lang, ext, bios.BootImage(), cmos());
            Check(narrow != null && narrow.From == 0 && why == null, "ASUS multiplier list can be made longer" + (why == null ? "" : ": " + why));
            MultiplierList.Extend(sys, ref lang, ext, bios.BootImage(), cmos());
            int length = lang.Length;
            var choice = native();
            Check(MultiplierList.IsLong(sys, lang, ext) && choice != null && choice.From == MultiplierSmi.LongFrom && choice.Index == narrow.Index && MultiplierList.Check(sys, lang, ext, bios.BootImage(), cmos()) != null &&
                choice.Fids.Take(30).Distinct().Count() == 30 && choice.Fids[0] == 0x04 && choice.Fids[15] == 0x03 && choice.Fids[19] == 0x18, "ASUS multiplier list from 5x to 24x");

            choice.Tasks = MultiplierPost.Install(sys, MultiplierSmi.Detect(smm, null, true).Port, choice.MarkIndex, choice.Mark);
            choice.Mhz = MultiplierPost.ClockAt(sys);
            var read = MultiplierSmi.Detect(MultiplierSmi.ApplySetup(smm, true, choice), null, true);
            Check(read.State == MultiplierSmi.State.Applied && read.Setup != null && read.Setup.SameAs(choice), "ASUS multiplier patch reads the longer list");

            MultiplierPost.Remove(sys, choice.Tasks);
            MultiplierList.Restore(sys, ref lang, ext);
            var back = native();
            Check(sys.SequenceEqual(oldSys) && ext.SequenceEqual(oldExt) && back != null && back.SameAs(narrow), "ASUS multiplier list restored");
            MultiplierList.Extend(sys, ref lang, ext, bios.BootImage(), cmos());
            Check(lang.Length == length, "ASUS multiplier list made longer again without new texts");

            // POST must leave the longer list's texts alone. With the step that version 1.0.5 left in, it replaces them on an Athlon XP
            byte[] before = (byte[])ext.Clone();
            int item = AwardSetup.Parse(sys, lang).Items.Single(i => !i.IsExtension && (sys[0x10000 + i.Offset + 11] != oldSys[0x10000 + i.Offset + 11] || sys[0x10000 + i.Offset + 12] != oldSys[0x10000 + i.Offset + 12])).Offset, texts = sys[0x10000 + item + 11] | sys[0x10000 + item + 12] << 8;
            Func<int> afterPost = () =>
            {
                var screen = AwardSetupScreen.Open(AwardBios.Load(WithSetupModules(stock, new[] { sys, lang, ext })));
                screen.StoreDefaults(true);
                var startup = screen.Startup();
                startup.EnterSetup();
                startup.Run(false);
                return startup.Memory(0xF0000 + item + 11) | startup.Memory(0xF0000 + item + 12) << 8;
            };
            int kept = afterPost();
            int step = Enumerable.Range(0, ext.Length).Single(i => ext[i] != oldExt[i] && oldExt[i] == 0x74 && ext[i] == 0xEB && oldExt[i - 2] == 0xA8 && oldExt[i - 1] == 0x40 && oldExt[i + 2] == 0x0E);
            ext[step] = 0x74;
            bool wrong = MultiplierList.HasWrongTexts(sys, ext);
            int replaced = afterPost();
            MultiplierList.FixTexts(sys, ext);
            Check(!MultiplierList.HasWrongTexts(sys, before) && kept == texts && wrong && replaced != texts && ext.SequenceEqual(before), "ASUS multiplier list keeps its texts on an Athlon XP (" + texts.ToString("X") + ", was " + replaced.ToString("X") + "), an older image is repaired");
        }
        finally { TweaksMenu.PageModuleSource = source; UpperCmos.Current = upper; LayoutFormat.Current = layout; }
    }

    /// <summary>Images from the Library may have the patch already, reading the board's own item.</summary>
    static AwardBios WithoutMultiplierPatch(AwardBios bios)
    {
        var smm = bios.Modules.Single(m => m.TypeId == MultiplierSmi.SmmModuleId);
        var info = MultiplierSmi.Detect(smm.GetData(), null, true);
        if (info.State != MultiplierSmi.State.Applied) return bios;
        var extModule = bios.Modules.Single(m => m.TypeId == 0x407F);
        byte[] sys = bios.SystemModule.GetData(), ext = extModule.GetData();
        if (info.Setup != null) MultiplierPost.Remove(sys, info.Setup.Tasks);
        bios.SetMultiplierPins(sys, ext, false);
        bios.ReplaceModule(smm, MultiplierSmi.Remove(smm.GetData(), null, true), null);
        bios.ReplaceModule(bios.SystemModule, sys, null);
        bios.ReplaceModule(extModule, ext, null);
        return AwardBios.Load(bios.Build(null));
    }

    /// <summary>The multiplier list of MSI boards made longer (7x-13x to 5x-24x) on other CMOS bits, chosen in the BIOS's own setup, read back by the patch, and restored.</summary>
    static void TestMultiplierListMsi(byte[] stock)
    {
        var source = TweaksMenu.PageModuleSource;
        var upper = UpperCmos.Current;
        var layout = LayoutFormat.Current;
        try
        {
            var bios = AwardBios.Load(stock);
            Func<ushort, AwardModule> module = id => bios.Modules.Single(m => m.TypeId == id);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            UpperCmos.Current = UpperCmos.Detect(bios.SystemModule.GetData());
            LayoutFormat.Current = LayoutFormat.FromAwardext(module(0x407F).GetData());
            bios = WithoutMultiplierPatch(bios);
            byte[] sys = bios.SystemModule.GetData(), lang = module(0x4029).GetData(), ext = module(0x407F).GetData(), smm = module(MultiplierSmi.SmmModuleId).GetData();
            byte[] oldSys = (byte[])sys.Clone(), oldExt = (byte[])ext.Clone();
            Func<AwardSetup> cmos = () => AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios));
            Func<MultiplierSmi.SetupChoice> native = () => MultiplierItem.Native(sys, lang, ext, bios.BootImage(), cmos());

            var narrow = native();
            string why = MultiplierList.Check(sys, lang, ext, bios.BootImage(), cmos());
            Check(narrow != null && narrow.Index == 0x55 && narrow.Mask == 0x0F && why == null, "MSI multiplier list can be made longer" + (why == null ? "" : ": " + why));
            int offset = MultiplierItem.NativeItem(cmos(), narrow).Offset, held = cmos().FreeRuns(8, false).Count(b => b.Item1 == 0x55);
            MultiplierList.Extend(sys, ref lang, ext, bios.BootImage(), cmos());
            int length = lang.Length;
            var choice = native();
            var item = TweaksMenu.ReadItem(sys, lang, offset);
            Check(MultiplierList.IsLong(sys, lang, ext) && choice != null && !choice.OwnItem && choice.Index != 0x55 && choice.From == 0 && choice.Mask / (choice.Mask & -choice.Mask) == 0x1F &&
                MultiplierList.Check(sys, lang, ext, bios.BootImage(), cmos()) != null && choice.Fids[0] == MultiplierSmi.NoFid && choice.Fids.Skip(1).Take(30).SequenceEqual(MultiplierItem.Fids) &&
                item.Options.Count == 31 && item.Options[0].Trim() == TweaksMenu.ReadItem(oldSys, lang, offset).Options[0].Trim(),
                "MSI multiplier list from 5x to 24x, CMOS " + choice.Index.ToString("X2") + "/" + choice.Mask.ToString("X2") + ", mark " + choice.MarkIndex.ToString("X2") + "/" + choice.Mark.ToString("X2"));
            Check(cmos().FreeRuns(1, false).All(b => b.Item1 != 0x55 || (b.Item2 & 0x0F) == 0) && cmos().FreeRuns(8, false).Count(b => b.Item1 == 0x55) == held, "MSI's own multiplier bits stay reserved");
            // Only this record changed
            Check(Enumerable.Range(0, sys.Length).Where(i => sys[i] != oldSys[i]).All(i => i >= 0x10000 + offset && i < 0x10000 + offset + 25) && ext.SequenceEqual(oldExt), "MSI multiplier list only changes its record");

            choice.Tasks = MultiplierPost.Install(sys, MultiplierSmi.Detect(smm, null, true).Port, choice.MarkIndex, choice.Mark);
            choice.Mhz = MultiplierPost.ClockAt(sys);
            smm = MultiplierSmi.ApplySetup(smm, true, choice);
            var read = MultiplierSmi.Detect(smm, null, true);
            Check(read.State == MultiplierSmi.State.Applied && read.Setup != null && read.Setup.SameAs(choice), "MSI multiplier patch reads the longer list");
            bios.SetMultiplierPins(sys, ext, true);
            Check(MultiplierPins.Kept(sys, ext, bios.BootImage()), "MSI boot block no longer sets the pins");
            bios.ReplaceModule(bios.SystemModule, sys, null);
            bios.ReplaceModule(module(0x4029), lang, null);
            bios.ReplaceModule(module(0x407F), ext, null);
            bios.ReplaceModule(module(MultiplierSmi.SmmModuleId), smm, null);
            bios = AwardBios.Load(bios.Build(null));
            sys = bios.SystemModule.GetData(); lang = module(0x4029).GetData(); ext = module(0x407F).GetData();
            Check(MultiplierList.IsLong(sys, lang, ext) && MultiplierItem.Native(sys, lang, ext, bios.BootImage(), cmos(), null, choice)?.SameAs(choice) == true && MultiplierPins.Kept(sys, ext, bios.BootImage()), "MSI multiplier list saved and reopened");
            foreach (int option in new[] { 21, 30, 1, 0 }) PickMultiplier(bios, offset, option, choice);

            MultiplierPost.Remove(sys, choice.Tasks);
            bios.SetMultiplierPins(sys, ext, false);
            MultiplierList.Restore(sys, ref lang, ext);
            var back = native();
            Check(sys.SequenceEqual(oldSys) && ext.SequenceEqual(oldExt) && back != null && back.SameAs(narrow), "MSI multiplier list restored");
            MultiplierList.Extend(sys, ref lang, ext, bios.BootImage(), cmos());
            Check(lang.Length == length, "MSI multiplier list made longer again without new texts");
        }
        finally { TweaksMenu.PageModuleSource = source; UpperCmos.Current = upper; LayoutFormat.Current = layout; }
    }

    /// <summary>"CPU Multiplier" added to a board that has a multiplier item of its own: that one is hidden and its pins kept, and both come back when it goes.</summary>
    static void TestNewMultiplierItem(byte[] stock)
    {
        var source = TweaksMenu.PageModuleSource;
        var upper = UpperCmos.Current;
        var layout = LayoutFormat.Current;
        try
        {
            var bios = AwardBios.Load(stock);
            Func<ushort, AwardModule> module = id => bios.Modules.Single(m => m.TypeId == id);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            UpperCmos.Current = UpperCmos.Detect(bios.SystemModule.GetData());
            LayoutFormat.Current = LayoutFormat.FromAwardext(module(0x407F).GetData());
            bios = WithoutMultiplierPatch(bios);
            byte[] sys = bios.SystemModule.GetData(), lang = module(0x4029).GetData(), ext = module(0x407F).GetData(), smm = module(MultiplierSmi.SmmModuleId).GetData();
            byte[] oldSys = (byte[])sys.Clone();
            Func<AwardSetup> cmos = () => AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios));

            var native = MultiplierItem.Native(sys, lang, ext, bios.BootImage(), cmos());
            Check(native != null, "board has a multiplier item of its own");
            var nativeItem = MultiplierItem.NativeItem(cmos(), native);
            string nativeName = nativeItem.Name.Trim();
            int page = nativeItem.Page;
            var st = TweaksMenu.Detect(sys, lang);
            int index, mask;
            string title = MultiplierItem.Add(sys, ref lang, ext, cmos(), null, st.Unsupported == null && !st.Relocated && !st.BlanksOnly, out index, out mask, nativeItem);
            int nativeOffset = cmos().Items.Single(i => i.Page == page && i.CmosIndex == nativeItem.CmosIndex && i.CmosMask == nativeItem.CmosMask).Offset;
            var choice = MultiplierItem.Choice(index, mask, cmos().Upper);
            var added = MultiplierItem.Find(cmos(), index, mask);
            Console.WriteLine("  '{0}' on page {1}, new item on page {2} ({3}), CMOS {4:X2}/{5:X2}", nativeName, page, added.Page, title, index, mask);
            byte[] shown = (byte[])sys.Clone();
            MultiplierItem.ShowNative(sys, lang, ext, bios.BootImage(), cmos(), choice, false);
            Check(TweaksMenu.GetStatus(sys, nativeOffset) == TweaksMenu.ItemStatus.Hidden && TweaksMenu.GetStatus(sys, added.Offset) != TweaksMenu.ItemStatus.Hidden, "the board's own multiplier item is hidden");
            Check(added.Page == page && added.Row >= nativeItem.Row, "the new item takes its place on the page");
            byte[] hidden = (byte[])sys.Clone();
            MultiplierItem.ShowNative(sys, lang, ext, bios.BootImage(), cmos(), choice, false);
            Check(sys.SequenceEqual(hidden), "hiding it twice changes nothing");
            MultiplierItem.ShowNative(sys, lang, ext, bios.BootImage(), cmos(), choice, true);
            Check(sys.SequenceEqual(shown), "the board's own multiplier item comes back as it was");
            MultiplierItem.ShowNative(sys, lang, ext, bios.BootImage(), cmos(), choice, false);

            byte[] stockExt = (byte[])ext.Clone();
            bios.SetMultiplierPins(sys, ext, true);
            choice.Tasks = MultiplierPost.Install(sys, MultiplierSmi.Detect(smm, null, true).Port, choice.MarkIndex, choice.Mark);
            choice.Mhz = MultiplierPost.ClockAt(sys);
            bios.ReplaceModule(bios.SystemModule, sys, null);
            bios.ReplaceModule(module(0x4029), lang, null);
            bios.ReplaceModule(module(0x407F), ext, null);
            bios.ReplaceModule(module(MultiplierSmi.SmmModuleId), MultiplierSmi.ApplySetup(smm, true, choice), null);
            bios = AwardBios.Load(bios.Build(null));
            sys = bios.SystemModule.GetData(); lang = module(0x4029).GetData(); ext = module(0x407F).GetData();
            var read = MultiplierSmi.Detect(module(MultiplierSmi.SmmModuleId).GetData(), null, true);
            Check(read.Setup != null && read.Setup.OwnItem && read.Setup.SameAs(choice) && MultiplierPins.Kept(sys, ext, bios.BootImage()), "saved with the new item, the pins stay at stock");
            foreach (int option in new[] { 21, 30, 0 }) PickMultiplier(bios, added.Offset, option, choice, nativeName);

            bios.SetMultiplierPins(sys, ext, false);
            MultiplierPost.Remove(sys, choice.Tasks);
            var tail = TweaksMenu.LiftExtension(sys, ref lang);
            TweaksMenu.RemoveItem(sys, lang, ext, added.Offset);
            TweaksMenu.RestoreExtension(sys, ref lang, tail);
            MultiplierItem.ShowNative(sys, lang, ext, bios.BootImage(), cmos(), choice, true);
            var back = MultiplierItem.Native(sys, lang, ext, bios.BootImage(), cmos());
            Check(back != null && back.SameAs(native) && !MultiplierPins.Kept(sys, ext, bios.BootImage()) && cmos().Items.Any(i => i.Name.Trim() == nativeName && (i.Flags & 8) == 0), "new item removed, the board's own one is back");
        }
        finally { TweaksMenu.PageModuleSource = source; UpperCmos.Current = upper; LayoutFormat.Current = layout; }
    }

    /// <summary>
    /// The first new text starts the last string group. On Gigabyte the BIOS's own empty text is where the pointer of that group goes. Images
    /// where it was overwritten are repaired when they are opened.
    /// </summary>
    static void TestEmptyText(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        var texts = bios.Modules.Single(m => m.TypeId == 0x4029);
        LayoutFormat.Current = LayoutFormat.FromAwardext(bios.Modules.Single(m => m.TypeId == 0x407F).GetData());
        byte[] old = texts.GetData();
        Func<byte[], int, int> word = (d, at) => d[at] | d[at + 1] << 8;
        int last = word(old, 0x10), slot = 0x12 + 2 * last, at0 = word(old, 0x12) + 2, first;
        Check(bios.Warnings.Any(w => w.Contains("stray characters")) == (word(AwardBios.LoadRaw(stock).Modules.Single(m => m.TypeId == 0x4029).GetData(), at0) == slot && word(old, slot) != 0), "an overwritten empty text is reported");
        byte[] now = TweaksMenu.AddStrings(old, new[] { "New text" }, out first, last);
        Check(now[word(now, at0)] == 0 && word(now, at0) != slot && word(now, slot) != 0, "the BIOS's empty text stays empty next to new texts");

        bios.ReplaceModule(texts, now, null);
        var saved = AwardBios.Load(bios.Build(null));
        Check(!saved.Warnings.Any(w => w.Contains("stray characters")), "nothing to repair with new texts");
        if ((word(old, at0) == slot) || word(old, at0) == slot + 2)    // 7N400-L1, 7N400 Pro and 7NNXP have their empty text elsewhere
        {
            byte[] broken = (byte[])now.Clone();                // as older versions left it
            broken[at0] = (byte)slot; broken[at0 + 1] = (byte)(slot >> 8);
            bios.ReplaceModule(texts, broken, null);
            var opened = AwardBios.Load(bios.Build(null));
            Check(opened.Warnings.Any(w => w.Contains("stray characters")) && opened.IsModified && opened.Modules.Single(m => m.TypeId == 0x4029).GetData().SequenceEqual(now), "an overwritten empty text is repaired");
            saved = AwardBios.Load(opened.Build(null));
            Check(!saved.IsModified && !saved.Warnings.Any(w => w.Contains("stray characters")), "the repair is saved");
        }
        var screen = AwardSetupScreen.Load(saved);
        var drawn = screen.Draw();
        Check(screen.Error == null && Enumerable.Range(0, SetupText.Rows).All(r => string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => drawn.Ch[r, c])).IndexOf('[') < 0), "no stray values in the main menu");
    }

    /// <summary>Gigabyte colors words inside a text on their own, [Disabled] in the help for example. They keep their text color on the background of the help.</summary>
    static void TestWordColors(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        byte[] before = bios.SystemModule.GetData(), sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
        int table = BiosInfo.SetupColorsAt(sys, ext);
        Check(table >= 0 && sys.Skip(table).Take(8).SequenceEqual(BiosInfo.ClassicSetupColors), "the setup colors are found");
        Action<byte[]> write = colors =>
        {
            var fields = BiosInfo.Read(sys, ext);
            fields.Single(f => f.Kind == BiosInfoKind.SetupColors).Value = BitConverter.ToString(colors).Replace("-", "");
            BiosInfo.Write(sys, ext, fields);
        };
        write(new byte[] { 0x0F, 0x0E, 0x4F, 0x0F, 0x07, 0x67, 0x03, 0x71 });
        write(new byte[] { 0x0F, 0x0E, 0x4F, 0x0F, 0x07, 0x07, 0x03, 0x71 });
        Check(sys[table + 8] == 0x07 && Enumerable.Range(1, 15).All(i => sys[table + 8 + i] == i), "the colors of words follow the help");
        bios.ReplaceModule(bios.SystemModule, sys, null);
        var screen = AwardSetupScreen.Load(AwardBios.Load(bios.Build(null)));
        bool blue = false, yellow = false;
        foreach (char key in string.Concat(Enumerable.Repeat("EDDDDDDDDDDDDXD", 4)))       // the main menu and its first four pages
        {
            screen.Press((ushort)(key == 'D' ? 0x5000 : key == 'E' ? 0x1C0D : 0x011B));
            var s = screen.Draw();
            for (int r = 0; r < SetupText.Rows; r++) for (int c = 0; c < SetupText.Cols; c++)
            {
                blue |= (int)s.Bg[r, c] == 1;
                yellow |= c > 50 && s.Ch[r, c] == '[' && (int)s.Fg[r, c] == 14 && s.Bg[r, c] == 0;
            }
        }
        Check(screen.Error == null && !blue && yellow, "the board's own setup uses them " + screen.Error);
        write(BiosInfo.ClassicSetupColors);
        Check(sys.SequenceEqual(before), "the stock colors come back byte for byte");
    }

    /// <summary>
    /// Gigabyte's flash read routine counts dwords. Images from older versions, where the ROMSIP profile hook and the extension page asked for
    /// four times too much, are reported when they are opened and repaired by saving.
    /// </summary>
    static void TestDwordReads(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        byte[] sys = bios.SystemModule.GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData(), image = bios.Build(null);
        var reader = FlashReader.Detect(sys, image);
        if (reader == null || !reader.Dwords) { Console.WriteLine("  the flash read routine counts bytes"); Check(stock.Length == 0x40000, "only the 256 KB images count bytes"); }
        else if (RomsipProfiles.Detect(sys, image).State == RomsipProfiles.HookState.Ready)
        {
            byte[] free = (byte[])sys.Clone();
            var table = (byte[])bios.GetRomsipTables()[0].Clone();
            table[0x20] ^= 1;
            var list = new byte[] { 16, 0x4F, 1, 0, 0, 0x14, 0, 0, 0xFF, 0, 0, 0, 1, 0, 0, 0, 0 };
            RomsipProfiles.Apply(sys, ext, image, new[] { new RomsipProfiles.Profile { Label = "One", Table = table } }, 0x4E, 1, false, list);
            var info = RomsipProfiles.Detect(sys, image);
            Check(info.State == RomsipProfiles.HookState.Applied && !info.Outdated && RomsipProfiles.Verify(sys, ext, image, null) == null, "ROMSIP profile hook reads the right amount");
            byte[] good = (byte[])sys.Clone();
            int swapped = 0;
            for (int i = 0; i + 6 <= sys.Length; i++)       // as older versions left it: mov ecx,100h and 20h
                if (sys[i] != free[i] && sys[i] == 0x66 && sys[i + 1] == 0xB9 && (sys[i + 2] == 0x40 || sys[i + 2] == 8) && sys[i + 3] == 0 && sys[i + 4] == 0 && sys[i + 5] == 0)
                {
                    BitConverter.GetBytes(sys[i + 2] * 4).CopyTo(sys, i + 2);
                    swapped++;
                }
            info = RomsipProfiles.Detect(sys, image);
            Check(swapped == 2 && info.TooLong && info.Outdated, "an older ROMSIP profile hook is recognized");
            RomsipProfiles.SetOverrides(sys, ext, image, info.Overrides);
            info = RomsipProfiles.Detect(sys, image);
            Check(!info.Outdated && sys.SequenceEqual(good), "and replaced");
        }
        else Console.WriteLine("  ROMSIP profile hook: " + (RomsipProfiles.Detect(sys, image).Reason ?? "there is one"));

        var source = TweaksMenu.PageModuleSource;
        var layout = LayoutFormat.Current;
        try
        {
            var field = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Setting", Help = "", CmosIndex = 0x4F, CmosMask = 1 } };
            field.Item.Options.AddRange(new[] { "First", "Second" });
            byte[] built;
            try { built = ExtensionLab.Validate(stock, new TweakSet { Name = "Extension", Settings = { field } }, 1, AwardBios.TableRomTemplate, 0).Image; }
            catch (Exception ex) { Console.WriteLine("  no Setup extension: " + ex.Message); return; }
            var now = AwardBios.Load(built);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(now);
            var parts = SetupModules(now);
            LayoutFormat.Current = LayoutFormat.FromAwardext(parts[2]);
            string host = SetupScreen.Load(parts[0], parts[1], parts[2]).Items.First(i => i.OpensPage && i.Target == 1).Name.Trim(':', ' ');
            var screen = AwardSetupScreen.Open(now);
            screen.StoreDefaults(true);
            screen.Start();
            Func<int, string> row = r => { var s = screen.Draw(); return string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => s.Ch[r, c])); };
            Func<string, int> find = x => Enumerable.Range(2, 20).Where(r => row(r).Contains(x)).DefaultIfEmpty(-1).First();
            screen.Select(find(host), row(find(host)).IndexOf(host));
            screen.Press(AwardSetupScreen.KeyEnter);
            string entry = find("Extension") < 0 ? "" : row(find("Extension")).Trim();
            screen.Select(find("Extension"), 6);
            screen.Press(AwardSetupScreen.KeyEnter);
            Check(screen.Error == null && entry.Contains("► Extension") && find("First") > 0, "the entry of the extension has its triangle and opens: " + entry);
            Check(!now.Warnings.Any(w => w.Contains("older version")), "a new extension needs no repair " + string.Join(" ", now.Warnings));
            reader = FlashReader.Find(now.SystemModule.GetData());
            if (reader != null && reader.Dwords)
            {
                int broken = 0;
                foreach (var m in now.Modules.Where(x => x.TypeId == 0x4029 || x.TypeId == TweaksMenu.PageModuleId).ToList())
                {
                    byte[] d = m.GetData();
                    for (int i = 0; i + 16 <= d.Length; i++)
                        if (BitConverter.ToUInt32(d, i) == reader.Source(0) && d[i + 4] == 0x66 && d[i + 5] == 0x0F && d[i + 8] == 0x66 && d[i + 9] == 0xB9 && d[i + 10] == 4) { d[i + 10] = 16; broken++; }
                    m.SetData(d);
                }
                var opened = AwardBios.Load(now.Build(null));
                Check(broken == 1 && opened.IsModified && opened.Warnings.Any(w => w.Contains("The Setup extension in this image was built by an older version")), "the page of an older extension is repaired");
                Check(opened.Build(null).SequenceEqual(AwardBios.Load(built).Build(null)), "the same as a new one");
            }
        }
        finally { TweaksMenu.PageModuleSource = source; LayoutFormat.Current = layout; }
    }

    /// <summary>
    /// Gigabyte shows some items only after Ctrl+F1. Moved or set to Normal they are always there; "Depends on" and the current values work
    /// in the board's own setup.
    /// </summary>
    static void TestKeyItems(byte[] stock)
    {
        var source = TweaksMenu.PageModuleSource;
        var layout = LayoutFormat.Current;
        try
        {
            var bios = AwardBios.Load(stock);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            var d = SetupModules(bios);
            LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
            Check(LayoutFormat.Current.CtrlF1, "the setup has items for Ctrl+F1");
            if (!TweaksMenu.Detect(d[0], d[1]).Relocated)
                try { TweaksMenu.Relocate(d[0], d[2]); } catch (InvalidOperationException ex) { Console.WriteLine("  no room made: " + ex.Message); return; }
            Func<SetupScreen> model = () => SetupScreen.Load(d[0], d[1], d[2]);
            var at = model();
            int main = at.Items.First(i => i.OpensPage && i.Name.Contains("Advanced BIOS Features")).Page;
            var entry = at.Items.First(e => e.Page == main && e.OpensPage && !e.Invisible && !e.NeedsCtrlF1 && at.Items.Any(i => i.Page == e.Target && i.NeedsCtrlF1 && !i.Invisible && !i.OpensPage && i.Options.Count > 1) &&
                at.Items.Count(i => i.Page == e.Target && !i.Invisible && !i.NeedsCtrlF1 && !i.OpensPage && i.Options.Count > 1) > 1);
            Func<ScreenItem, bool> plain = i => i.Page == entry.Target && !i.Invisible && !i.OpensPage && i.Options.Count > 1;
            var child = at.Items.First(i => plain(i) && i.NeedsCtrlF1);
            var parent = at.Items.First(i => plain(i) && !i.NeedsCtrlF1);
            var other = at.Items.First(i => plain(i) && !i.NeedsCtrlF1 && i != parent);
            string name = child.Name.Split(':')[0].Trim();
            int page = entry.Target;
            Console.WriteLine("  {0}: '{1}' depends on '{2}'", entry.Name.Trim(), name, parent.Name.Trim());

            Func<string> shown = () => string.Join("\n", model().Lines(page).SelectMany(l => l.Items).Select(i => i.Name.Split(':')[0].Trim()));
            Check(!shown().Split('\n').Contains(name), "the preview leaves out an item for Ctrl+F1");
            byte[] hidden = (byte[])d[0].Clone();
            TweaksMenu.MoveToPage(d[0], d[1], child.Offset, 0);
            TweaksMenu.MoveToPage(d[0], d[1], child.Offset, page);
            Check(!TweaksMenu.NeedsCtrlF1(d[0], child.Offset) && shown().Split('\n').Contains(name), "a moved one is always there");
            d[0] = hidden;
            TweaksMenu.SetStatus(d[0], d[1], child.Offset, TweaksMenu.ItemStatus.Normal);
            Check(!TweaksMenu.NeedsCtrlF1(d[0], child.Offset) && shown().Split('\n').Contains(name), "status Normal shows it");

            // the page in the board's own setup: the color of the child's value, and the whole page as text
            Func<int, Tuple<string, string>> run = child0 =>
            {
                var screen = AwardSetupScreen.Open(AwardBios.Load(WithSetupModules(stock, d)));
                screen.StoreDefaults(true);
                screen.Start();
                Func<int, string> row = r => { var s = screen.Draw(); return string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => s.Ch[r, c])); };
                int line = Enumerable.Range(2, 20).First(r => row(r).Contains(entry.Name.Trim()));
                screen.Select(line, row(line).IndexOf(entry.Name.Trim()));
                screen.Press(AwardSetupScreen.KeyEnter);
                string color = "";
                var pages = new List<string>();
                for (int k = 0; k < 30; k++)
                {
                    var s = screen.Draw();
                    pages.Add(string.Join("\n", Enumerable.Range(3, 17).Select(row)));
                    int r = Enumerable.Range(3, 17).Where(x => { int c = row(x).IndexOf(name); return c > 0 && c < 8; }).DefaultIfEmpty(-1).First();
                    int value0 = r < 0 ? -1 : Enumerable.Range(30, 20).First(c => s.Ch[r, c] > ' ' && s.Ch[r, c] != '[');
                    if (r >= 0 && color == "" && s.Bg[r, value0] == s.Bg[r, 3]) color = ((int)s.Fg[r, value0]).ToString();
                    screen.Press(AwardSetupScreen.KeyDown);
                }
                Check(screen.Error == null, "the page opens in the board's own setup " + screen.Error);
                return Tuple.Create(color, string.Join("\n", pages));
            };
            if (at.Items.Any(i => i.Extension != null)) { Console.WriteLine("  the Setup extension takes the room of the links"); return; }
            var info = LiveValues.Detect(d[0], d[1], d[2]);
            Check(info.Unsupported == null, "the setup code takes links and current values " + info.Unsupported);
            string without = run(0).Item1;
            var defaults = TweaksMenu.ReadDefaults(d[0], parent.Offset);
            int value = defaults[1] ?? 0;
            byte[] sys0 = (byte[])d[0].Clone(), lang0 = (byte[])d[1].Clone();
            var colors = new List<string>();
            foreach (var kind in new[] { LinkKind.EnableWhenEqual, LinkKind.DisableWhenEqual })
            {
                d[0] = (byte[])sys0.Clone(); d[1] = (byte[])lang0.Clone();
                var link = new ItemLink { Parent = parent.Offset, Kind = kind, Value = value };
                link.Children.Add(child.Offset);
                var links = LiveValues.Detect(d[0], d[1], d[2]).Links.Select(l => l.Copy()).ToList();
                links.Add(link);
                LiveValues.SetLinks(d[0], ref d[1], d[2], links);
                Check(LiveValues.Detect(d[0], d[1], d[2]).Links.Any(l => l.Parent == parent.Offset && l.Kind == kind && l.Children.Contains(child.Offset)), "a link is stored: " + kind);
                colors.Add(run(0).Item1);
            }
            Check(without != "" && colors[0] == without && colors[1] != "" && colors[1] != without, "the board greys the item by its parent: " + without + " " + string.Join(" ", colors));

            d[0] = (byte[])sys0.Clone(); d[1] = (byte[])lang0.Clone();
            var lines = new[]
            {
                new LiveLine { Label = "Reading", PciAddress = 0x8000019C, Shift = 0, Mask = 0x7F, Digits = 3, After = other.Offset },
                new LiveLine { Label = "Inline", PciAddress = 0x8000019C, Shift = 0, Mask = 0x3F, Digits = 2, After = parent.Offset, Inline = true },
            };
            LiveValues.Apply(d[0], ref d[1], d[2], page, lines);
            Check(LiveValues.Detect(d[0], d[1], d[2]).Lines.Count == 2, "two current values are stored");
            string text = run(0).Item2;
            var read = text.Split('\n').Where(r => r.Contains("Reading")).Distinct().ToList();
            var inline = text.Split('\n').Where(r => r.Contains(parent.Name.Trim())).Distinct().ToList();
            Check(read.Any(r => r.Contains("127")) && inline.Any(r => r.Contains("(63)")), "the board prints them: " + string.Join(" / ", read.Concat(inline).Select(r => r.Trim())));
        }
        finally { TweaksMenu.PageModuleSource = source; LayoutFormat.Current = layout; }
    }

    /// <summary>
    /// MSI K7N2 Delta2: Shift+F2, Alt+F3 turn the hidden flag of a list of items around. The board's own setup shows and hides what the model
    /// says, with its main menu and with converted tabs; other boards have no list.
    /// </summary>
    static void TestSetupKeys(byte[] image)
    {
        var source = TweaksMenu.PageModuleSource;
        var layout = LayoutFormat.Current;
        try
        {
            var bios = AwardBios.Load(image);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            var d = SetupModules(bios);
            LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
            var model = SetupScreen.Load(d[0], d[1], d[2]);
            bool delta2 = Encoding.ASCII.GetString(d[0]).Contains("6A61BM4K");
            var toggled = model.Items.Where(i => i.KeyToggles).ToList();
            Check(toggled.Count == LayoutFormat.Current.KeyToggles.Count && (delta2 ? toggled.Count >= 10 : toggled.Count == 0), "items for Shift+F2, Alt+F3: " + toggled.Count);
            if (toggled.Count == 0) return;
            Console.WriteLine("  hidden: " + string.Join(", ", toggled.Where(i => i.NeedsKeys).Select(i => i.Name.Trim())));
            Console.WriteLine("  visible: " + string.Join(", ", toggled.Where(i => !i.Invisible).Select(i => i.Name.Trim())));
            Check(toggled.Where(i => i.NeedsKeys).All(i => !model.Lines(i.Page).Any(l => l.Items.Contains(i))), "the preview leaves out the hidden ones");
            KeysInSetup(image, d, "main menu");
            // one the other way around, as the status list and the check box do it
            var one = toggled.First(i => i.Options.Count > 1 && i.Page == 1);
            TweaksMenu.SetStatus(d[0], d[1], one.Offset, one.Invisible ? TweaksMenu.ItemStatus.Normal : TweaksMenu.ItemStatus.Hidden);
            var after = SetupScreen.Load(d[0], d[1], d[2]).Items.First(i => i.Offset == one.Offset);
            Check(after.KeyToggles && after.Invisible != one.Invisible && after.NeedsKeys != one.NeedsKeys, "status turns one around");
            KeysInSetup(image, d, "one turned around");
            if (ClassicTabs.Read(d[2]) != null) return;
            using (new TweaksMenu.PageSelectionEdit())
            {
                ToTabs(d);
                LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
                Check(LayoutFormat.Current.KeyToggles.Count == toggled.Count, "converted tabs keep the list");
                KeysInSetup(image, d, "tabs");
            }
        }
        finally { TweaksMenu.PageModuleSource = source; LayoutFormat.Current = layout; }
    }

    // Page 1 (Cell Menu) in the board's own setup before the keys, after them, and after them again
    static void KeysInSetup(byte[] image, byte[][] d, string what)
    {
        var model = SetupScreen.Load(d[0], d[1], d[2]);
        var items = model.Items.Where(i => i.KeyToggles && i.Page == 1).ToList();
        var screen = AwardSetupScreen.Open(AwardBios.Load(WithSetupModules(image, d)));
        screen.StoreDefaults(true);
        screen.Start();
        Func<int, string> row = r => { var s = screen.Draw(); return string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => s.Ch[r, c])); };
        string label = model.Tabs.Count > 0 ? model.Tabs.First(t => t.Page == 1).Label : model.Items.First(i => i.OpensPage && i.Target == 1).Name.Trim();
        if (model.Tabs.Count > 0) for (int k = model.Tabs.Select(t => t.Page).ToList().IndexOf(1); k > 0; k--) screen.Press(AwardSetupScreen.KeyRight);
        else
        {
            int line = Enumerable.Range(2, 20).First(r => row(r).Contains(label));
            screen.Select(line, row(line).IndexOf(label));
            screen.Press(AwardSetupScreen.KeyEnter);
        }
        Func<string> page = () =>
        {
            var text = new List<string>();
            for (int k = 0; k < 24; k++) { text.AddRange(Enumerable.Range(3, 17).Select(row)); screen.Press(AwardSetupScreen.KeyDown); }
            return string.Join("\n", text);
        };
        Action<bool, string> compare = (pressed, when) =>
        {
            string text = page();
            var wrong = items.Where(i => text.Contains(i.Name.Trim()) != (i.Invisible == pressed)).Select(i => i.Name.Trim()).ToList();
            Check(screen.Error == null && text.Trim().Length > 0 && wrong.Count == 0, what + ", " + when + ": " + (wrong.Count == 0 ? "as the model says" : string.Join(", ", wrong)) + " " + screen.Error);
        };
        compare(false, "before the keys");
        screen.Press(0x5500); screen.Press(0x6A00);
        compare(true, "after the keys");
        screen.Press(0x5500); screen.Press(0x6A00);
        compare(false, "after the keys again");
    }

    /// <summary>The startup hook of the multiplier patch: its second call comes in the last empty step before Setup opens, and a hook of version 1.0.5 (right after the memory test) is replaced.</summary>
    static void TestHangRecovery(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        bool before = MultiplierPost.EndsEarly(bios.SystemModule.GetData()), had = MultiplierPost.PaddingEnd(bios.SystemModule.GetData()) < 0x10000;
        bios = WithoutMultiplierPatch(bios);
        byte[] clean = bios.SystemModule.GetData(), sys = (byte[])clean.Clone();
        string why = MultiplierPost.Check(sys);
        if (why != null) { Console.WriteLine("  not available: " + why); return; }
        int port = MultiplierSmi.Detect(bios.Modules.Single(m => m.TypeId == MultiplierSmi.SmmModuleId).GetData(), null, true).Port;
        const int index = 0xD0, bit = 0x80;
        var tasks = MultiplierPost.Install(sys, port, index, bit);
        Check(MultiplierPost.IsInstalled(sys, port, index, bit) && !MultiplierPost.EndsEarly(sys), "startup hook installed" + (had ? ", the image had one that ended " + (before ? "early" : "late") : ""));
        bios.ReplaceModule(bios.SystemModule, sys, null);

        foreach (bool del in new[] { true, false })
        {
            var screen = AwardSetupScreen.Open(bios);
            screen.StoreDefaults(true);
            var startup = screen.Startup();
            if (del) startup.EnterSetup();
            startup.Run(false);
            var steps = startup.SmiCommands.Where(c => c.Item2 == MultiplierSmi.PostCommand).Select(c => c.Item1).ToList();
            // the call in step 74h is only right if setup doesn't open in 6Bh: then there would be one command
            Check(steps.Count == 2 && steps[0] == 0x2E && (steps[1] == 0x6A || steps[1] == 0x74) && (!del || startup.Status == AwardStartup.State.Setup),
                (del ? "with DEL" : "without a key") + " the patch is called in steps " + string.Join(", ", steps.Select(s => s.ToString("X2"))) + ", " + startup.Status);
        }

        var hook = LateHook.Detect(clean);
        if (hook.FirstTask == 1)
        {
            // the same hook as version 1.0.5 made it
            byte[] old = (byte[])sys.Clone();
            int slot = hook.Table + 2 * (0x5E - 1), now = Enumerable.Range(0x5F, 0x20).Select(t => hook.Table + 2 * (t - 1)).Single(s => old[s] == 0xF0 && old[s + 1] == 0xFF);
            var first = new[] { tasks[0], clean[slot] | clean[slot + 1] << 8 };
            old[now] = clean[now]; old[now + 1] = clean[now + 1];
            old[slot] = 0xF0; old[slot + 1] = 0xFF;
            old[0xFFFB] = 0xF8; old[0xFFFC] = 0xC3;
            bool known = MultiplierPost.IsInstalled(old, port, index, bit) && MultiplierPost.EndsEarly(old);
            MultiplierPost.Remove(old, first);
            bool back = old.SequenceEqual(clean);
            MultiplierPost.Install(old, port, index, bit);
            Check(known && back && old.SequenceEqual(sys), "the hook of an earlier version is found and replaced");
        }
        MultiplierPost.Remove(sys, tasks);
        Check(sys.SequenceEqual(clean), "startup as before without the hook");
    }

    /// <summary>"CPU Multiplier" on a board without a multiplier item: added, chosen and saved in the BIOS's own setup, called at startup, taken out again.</summary>
    static void TestAddedMultiplierItem(byte[] stock)
    {
        var source = TweaksMenu.PageModuleSource;
        var upper = UpperCmos.Current;
        var layout = LayoutFormat.Current;
        try
        {
            var bios = AwardBios.Load(stock);
            Func<ushort, AwardModule> module = id => bios.Modules.Single(m => m.TypeId == id);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            UpperCmos.Current = UpperCmos.Detect(bios.SystemModule.GetData());
            LayoutFormat.Current = LayoutFormat.FromAwardext(module(0x407F).GetData());
            bios = WithoutMultiplierPatch(bios);
            byte[] sys = bios.SystemModule.GetData(), lang = module(0x4029).GetData(), ext = module(0x407F).GetData(), smm = module(MultiplierSmi.SmmModuleId).GetData();
            Func<AwardSetup> cmos = () => AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios));
            string why = MultiplierPost.Check(sys);
            Check(why == null && MultiplierItem.Native(sys, lang, ext, bios.BootImage(), cmos()) == null, "the startup can be hooked, no multiplier item of its own " + why);

            var st = TweaksMenu.Detect(sys, lang);
            int index, mask;
            string title = MultiplierItem.Add(sys, ref lang, ext, cmos(), null, st.Unsupported == null && !st.Relocated && !st.BlanksOnly, out index, out mask);
            var added = MultiplierItem.Find(cmos(), index, mask);
            var choice = MultiplierItem.Choice(index, mask, cmos().Upper);
            int port = MultiplierSmi.Detect(smm, null, true).Port;
            byte[] unhooked = (byte[])sys.Clone();
            choice.Tasks = MultiplierPost.Install(sys, port, choice.MarkIndex, choice.Mark);
            choice.Mhz = MultiplierPost.ClockAt(sys);
            Console.WriteLine("  '{0}' on {1}, CMOS {2:X2}/{3:X2}, CPU clock at {4:X}h", added.Name.Trim(), title, index, mask, choice.Mhz);
            Check(choice.Mhz != 0, "where the BIOS keeps the CPU clock");
            bios.ReplaceModule(bios.SystemModule, sys, null);
            bios.ReplaceModule(module(0x4029), lang, null);
            bios.ReplaceModule(module(0x407F), ext, null);
            bios.ReplaceModule(module(MultiplierSmi.SmmModuleId), MultiplierSmi.ApplySetup(smm, true, choice), null);
            bios = AwardBios.Load(bios.Build(null));
            sys = bios.SystemModule.GetData(); lang = module(0x4029).GetData(); ext = module(0x407F).GetData();
            var read = MultiplierSmi.Detect(module(MultiplierSmi.SmmModuleId).GetData(), null, true);
            Check(read.Setup != null && read.Setup.OwnItem && read.Setup.SameAs(choice) && MultiplierPost.IsInstalled(sys, port, choice.MarkIndex, choice.Mark), "saved with the new item");

            var board = AwardSetupScreen.Open(bios);
            board.StoreDefaults(true);
            var startup = board.Startup();
            startup.Run(false);
            var steps = startup.SmiCommands.Where(c => c.Item2 == MultiplierSmi.PostCommand).Select(c => c.Item1).ToList();
            Check(steps.Count == 2 && steps[0] == 0x2E && (steps[1] == 0x6A || steps[1] == 0x74), "the startup calls the patch after measuring the clock and right before Setup can open: " + string.Join(", ", steps.Select(s => s.ToString("X2"))));
            foreach (int option in new[] { 21, 30, 0 }) PickMultiplier(bios, added.Offset, option, choice);

            MultiplierPost.Remove(sys, read.Setup.Tasks);
            Check(sys.SequenceEqual(unhooked), "startup as before without the patch");
        }
        finally { TweaksMenu.PageModuleSource = source; UpperCmos.Current = upper; LayoutFormat.Current = layout; }
    }

    /// <summary>False on the older MSI boards (Delta-L, Delta-ILSR), whose setup keeps copying memory after F10 when emulated.</summary>
    static bool SavesInEmulator(AwardBios bios)
    {
        var screen = AwardSetupScreen.Open(bios);
        screen.StoreDefaults(true);
        screen.Start();
        foreach (ushort key in new ushort[] { 0x4400, 0x1579, AwardSetupScreen.KeyEnter }) screen.Press(key);
        return screen.Error == null;
    }

    /// <summary>Chooses an option of a multiplier item in the board's own setup, saves with F10 and checks the CMOS. gone = the text of an item that must not be on its page.</summary>
    static void PickMultiplier(AwardBios bios, int offset, int option, MultiplierSmi.SetupChoice choice, string gone = null)
    {
        byte[] sys = bios.SystemModule.GetData(), lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var item = AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios)).Items.Single(i => i.Offset == offset);
        string name = item.Name.Trim(), text = TweaksMenu.ReadItem(sys, lang, offset).Options[option].Trim();
        var screen = AwardSetupScreen.Open(bios);
        screen.StoreDefaults(true);
        var startup = screen.Startup();
        startup.EnterSetup();
        startup.Run(false);
        screen.Start(startup);
        Func<int, string> row = r => { var s = screen.Draw(); return string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => s.Ch[r, c])); };
        Func<int> line = () => Enumerable.Range(2, 20).Where(r => row(r).Contains(name)).DefaultIfEmpty(-1).First();
        if (Enumerable.Range(3, 15).Any(r => row(r).Contains("Save & Exit Setup")))
            foreach (var entry in (from c in new[] { 3, 43 } from r in Enumerable.Range(2, 16) where row(r).Substring(c - 1, 3).Contains("►") select new { r, c }).ToList())
            {
                screen.Select(entry.r, entry.c);
                screen.Press(AwardSetupScreen.KeyEnter);
                if (line() >= 0) break;
                screen.Press(0x011B);
            }
        else
            for (int i = 0; i < 9 && line() < 0; i++) screen.Press(AwardSetupScreen.KeyRight);
        Check(line() >= 0 && screen.Error == null, "'" + name + "' is on its page " + screen.Error);
        if (Environment.GetEnvironmentVariable("SHOW") != null) for (int r = 0; r < 25; r++) Console.WriteLine(row(r));
        if (gone != null) Check(!Enumerable.Range(2, 20).Any(r => row(r).Replace(name, "").Contains(gone)), "'" + gone + "' is not on the page");
        // Images with their own colours: the selected line is the one that changes them
        Func<string> look = () => { int r = line(); var s = screen.Draw(); return string.Join(" ", Enumerable.Range(4, 48).Select(c => s.Fg[r, c] + "/" + s.Bg[r, c])); };
        string plain = look();
        for (int i = 0; i < 25 && look() == plain; i++) screen.Press(AwardSetupScreen.KeyDown);
        screen.Press(AwardSetupScreen.KeyEnter);
        for (int i = 0; i < 40; i++) screen.Press(AwardSetupScreen.KeyUp);
        for (int i = 0; i < option; i++) screen.Press(AwardSetupScreen.KeyDown);
        screen.Press(AwardSetupScreen.KeyEnter);
        string now = line() < 0 ? "" : row(line());
        Check(now.Contains("[" + text) || now.Contains(text), "'" + text + "' chosen: " + now.Trim());
        screen.Press(0x4400);
        screen.Press(0x1579);
        screen.Press(AwardSetupScreen.KeyEnter);
        if (screen.Error != null && screen.Error.StartsWith("it does not come back") && !SavesInEmulator(bios))
        {
            Console.WriteLine("Not checked - this BIOS doesn't get through its save in the emulator, with or without the change");
            return;
        }
        var saved = screen.Cmos;
        int bits = (saved[choice.Index] & choice.Mask) / (choice.Mask & -choice.Mask);
        Check(screen.Ended && screen.Error == null && bits == option && (saved[choice.MarkIndex] & choice.Mark) == 0, "'" + text + "' saved as " + bits + ", " + screen.Error);
    }

    // Two official images with the same build at different addresses must turn into each other byte for byte.
    static void TestBplAddresses(string folder, string[] files)
    {
        var images = files.Select(f => AwardBios.Load(File.ReadAllBytes(f))).ToArray();
        var bpls = images.Select(a => a.GetBpl()).ToArray();
        int pairs = 0;
        for (int i = 0; i < images.Length; i++)
        {
            string from = Path.GetFileName(files[i]), reason;
            Console.WriteLine("{0}: {1} at F000:{2:X4}", from, images[i].BplVersion, images[i].BplLinkBase);
            for (int j = 0; j < images.Length; j++)
            {
                if (images[i].BplLinkBase < 0 || images[j].BplLinkBase < 0 || images[i].BplLinkBase == images[j].BplLinkBase) continue;
                var moved = BplRelocate.Convert(bpls[i], images[j].BplLinkBase, out reason);
                Check(moved != null, from + " converts to " + images[j].BplLinkBase.ToString("X4") + " " + reason);
                Check(BplRelocate.Convert(moved, images[i].BplLinkBase, out reason).SequenceEqual(bpls[i]), from + " converts back");
                Check(CommandRateHook.SetsTwoT(moved, 0, moved.Length) == CommandRateHook.SetsTwoT(bpls[i], 0, bpls[i].Length), from + " keeps its command rate");

                // the same build: equal but for the 57-83 address words
                int n = Math.Min(Bpl.CodeLength(bpls[i]), Bpl.CodeLength(bpls[j]));
                int differ = Enumerable.Range(0, n).Count(k => bpls[i][k] != bpls[j][k]);
                if (images[i].BplVersion != images[j].BplVersion || Bpl.CodeLength(bpls[i]) != Bpl.CodeLength(bpls[j]) || differ > 200) continue;
                int wrong = Enumerable.Range(0, n).Count(k => moved[k] != bpls[j][k]);
                Console.WriteLine("  {0} -> {1}: {2} bytes differ before, {3} after", from, Path.GetFileName(files[j]), differ, wrong);
                if (wrong == 0) pairs++;
            }

            if (images[i].BplLinkBase <= 0) continue;
            foreach (var path in Directory.GetFiles(folder, "*.bpl"))
            {
                var data = File.ReadAllBytes(path);
                var a = AwardBios.Load(File.ReadAllBytes(files[i]));
                string name = from + " " + Path.GetFileName(path);
                if (Bpl.LinkBase(data, 0, data.Length) < 0)
                {
                    bool refused = false;
                    Check(!a.CanSelectBpl(data, out reason) && reason.Contains("converted"), name + " refused");
                    try { a.ReplaceBpl(data, true); } catch (InvalidOperationException) { refused = true; }
                    Check(refused && !a.IsModified, name + " refused, image unchanged");
                    continue;
                }
                bool convert = a.NeedsBplConversion(data);
                if (!a.CanSelectBpl(data, out reason)) { Check(reason.StartsWith("Too large"), name + " " + reason); continue; }
                Check(reason.StartsWith("Built for") == convert, name + " message");
                var notes = a.ReplaceBpl(data, true);
                Check(notes.Any(x => x.StartsWith("Converted")) == convert, name + " log");
                var saved = AwardBios.Load(a.Build(null));
                Check(saved.CanSave && saved.BplLinkBase == a.BplLinkBase && !saved.NeedsBplConversion(saved.GetBpl()) &&
                    saved.BplVersion == Bpl.FindVersion(data), name + " saved and reopened");
                Check(!convert || BplRelocate.Convert(saved.GetBpl(), Bpl.LinkBase(data, 0, data.Length), out reason).Take(Bpl.CodeLength(data)).SequenceEqual(data.Take(Bpl.CodeLength(data))),
                    name + " code is the file's");
            }
        }
        Check(pairs > 0, "at least one official pair converts byte for byte");

        string text;
        var unknown = (byte[])bpls[0].Clone();
        unknown[9] ^= 1;
        Check(BplRelocate.Convert(unknown, 0x1000, out text) == null && text != null, "unknown build refused");
        Console.WriteLine("{0} official pairs byte for byte", pairs);
    }

    static byte[] WithCpcOff(byte[] stock)
    {
        var image = AwardBios.Load(stock);
        if (image.CommandRateHookInfo.TwoTFirst) return stock;
        var off = BplCpc.ConvertToOff(image.GetBpl());
        if (off == null) throw new Exception("Test requires a convertible BPL");
        image.ReplaceBpl(off);
        return image.Build(null);
    }

    static void RejectTwoT(Action change)
    {
        try { change(); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("2T")) { return; }
        throw new Exception("Expected a Command Rate conflict");
    }

    static void TestHookCompatibility(byte[] stock, byte[] hooked)
    {
        var bios = AwardBios.Load(hooked);
        int at = AwardBios.Load(stock).CommandRateHookInfo.CrConstant;
        Check(at >= bios.BplStart && at + 4 <= bios.BplStart + bios.BplLength, "stock 1T constant inside BPL");
        var one = AwardBios.Load(stock).GetBpl();
        string reason;
        Check(!bios.CanOfferBpl(one, out reason) && reason.Contains("2T") &&
            !bios.CheckBpl(one, out reason), "1T unavailable with hook installed");
        RejectTwoT(() => bios.ReplaceBpl(one));
        RejectTwoT(() => bios.ReplaceBpl(one, true));
        Check(!bios.IsModified && bios.Build(null).SequenceEqual(hooked), "rejected BPL preserves hooked image");

        var conflict = (byte[])hooked.Clone();
        one.CopyTo(conflict, bios.BplStart);
        var old = AwardBios.Load(conflict);
        RejectTwoT(() => old.Build(null));
        old.SetCommandRateHook(false);
        var repaired = AwardBios.Load(old.Build(null));
        Check(repaired.GetBpl().SequenceEqual(one), "existing conflict repaired by removing hook");
        RejectTwoT(() => repaired.SetCommandRateHook(true));
        var restored = AwardBios.Load(conflict);
        restored.ReplaceBpl(bios.GetBpl());
        Check(restored.Build(null).SequenceEqual(hooked), "existing conflict repaired by restoring 2T BPL");
    }

    static void TestLibrary(byte[] stock, byte[] hooked, string folder)
    {
        foreach (var version in new[] { "302", "304", "317", "319", "320" })
        foreach (var mode in new[] { "on", "off" })
        {
            if (version == "319" && mode == "off") continue;
            string name = "BPL" + version + "-cpc-" + mode + ".bpl";
            var data = File.ReadAllBytes(Path.Combine(folder, name));
            var first = AwardBios.Load(stock);
            first.ReplaceBpl(data, true);
            var second = AwardBios.Load(hooked);
            if (mode == "on")
            {
                RejectTwoT(() => first.SetCommandRateHook(true));
                RejectTwoT(() => second.ReplaceBpl(data, true));
                Check(second.Build(null).SequenceEqual(hooked), name + " rejected in both orders");
            }
            else
            {
                first.SetCommandRateHook(true);
                second.ReplaceBpl(data, true);
                var result = second.Build(null);
                Check(first.Build(null).SequenceEqual(result) &&
                    AwardBios.Load(result).CommandRateHookInfo.State == CommandRateHook.HookState.Applied,
                    name + " compatible in both orders");
            }
        }
    }

    // a dark palette with four bright backgrounds
    static readonly byte[] BrightColors = { 0x17, 0x1E, 0x9F, 0x19, 0x87, 0x8B, 0x13, 0x9F };
    static byte[] OwnShades
    {
        get
        {
            var shades = new byte[SetupPalette.Size];
            int[] rgb = { 0x0D1117, 0x161B2E, 0x3FB950, 0x1F6F8B, 0x8B2635, 0x6E40C9, 0xB08800, 0xC9D1D9, 0x21262D, 0x58A6FF, 0x7EE787, 0x79C0FF, 0xFF7B72, 0xD2A8FF, 0xF2CC60, 0xFFFFFF };
            for (int i = 0; i < 16; i++) SetupPalette.SetRgb(shades, i, rgb[i]);
            return shades;
        }
    }

    /// <summary>Own shades and bright backgrounds of the Setup: in the board's own code, with tabs and the bar in any order, and away again byte for byte.</summary>
    static void TestSetupPalette(byte[] original, string board)
    {
        var before = LayoutFormat.Current;
        try
        {
            var stock = SetupModules(AwardBios.Load(original));
            var d = stock.Select(x => x.ToArray()).ToArray();
            bool hadBar = SelectionBar.IsOn(d[2]);
            byte[] own = OwnShades, other = OwnShades;
            other[5] ^= 1;
            Check(SetupPalette.Read(d[2]) == null && SetupPalette.Check(d[2]) == null, board + " can have its own shades");
            Check(Enumerable.Range(0, 16).All(i => { var s = new byte[SetupPalette.Size]; SetupPalette.SetRgb(s, i, SetupPalette.ToRgb(own, i)); return s.Skip(i * 3).Take(3).SequenceEqual(own.Skip(i * 3).Take(3)); }), "shades survive #RRGGBB");

            // through the fields of the BIOS info window
            Func<byte[], byte[], List<string>> write = (colors, shades) =>
            {
                var fields = BiosInfo.Read(d[0], d[2]);
                fields.Single(f => f.Kind == BiosInfoKind.SetupColors).Value = BitConverter.ToString(colors).Replace("-", "");
                fields.Single(f => f.Kind == BiosInfoKind.SetupShades).Value = shades == null ? "" : BitConverter.ToString(shades).Replace("-", "");
                return BiosInfo.Write(d[0], ref d[2], fields);
            };
            int table = BiosInfo.SetupColorsAt(d[0], d[2]);
            var stockColors = d[0].Skip(table).Take(8).ToArray();
            bool refused = false;
            try { write(BrightColors, null); }
            catch (ArgumentException) { refused = true; }
            Check(refused && SameModules(d, stock), board + " refuses bright backgrounds without the patch");
            write(BrightColors, own);
            Check(d[0].Skip(table).Take(8).SequenceEqual(BrightColors) && SetupPalette.Read(d[2]).SequenceEqual(own), board + " colors and shades are in the image");
            int length = d[2].Length;
            write(BrightColors, other);
            Check(SetupPalette.Read(d[2]).SequenceEqual(other) && d[2].Length == length && write(BrightColors, other).Count == 0, board + " shades change in place");
            write(stockColors, null);
            Check(SameModules(d, stock), board + " without them everything is as before");

            // the board's own Setup with the same color table: the same screens, other shades
            SetupPalette.Set(ref d[2], own);
            AwardSetupScreen plain = AwardSetupScreen.Load(AwardBios.Load(original)), live = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
            bool same = true;
            Func<char, bool> number = c => c == ' ' || char.IsDigit(c);   // the clock runs on
            foreach (char key in "DEDDD+DEXDDUXDEDDDDXD>DDDEDDDXDD")
            {
                ushort code = (ushort)(key == 'D' ? 0x5000 : key == 'U' ? 0x4800 : key == 'E' ? 0x1C0D : key == 'X' ? 0x011B : key == '>' ? 0x4D00 : 0x4E2B);
                plain.Press(code);
                live.Press(code);
                SetupText a = plain.Draw(), b = live.Draw();
                if (a.Shades != null || a.BrightBackgrounds || !b.BrightBackgrounds || !b.Shades.SequenceEqual(SetupPalette.Colors(own))) same = false;
                for (int r = 0; r < 25; r++)
                    for (int c = 0; c < 80; c++)
                        if (a.Ch[r, c] != b.Ch[r, c] && !(number(a.Ch[r, c]) && number(b.Ch[r, c])) || ((int)a.Bg[r, c] & 7) != ((int)b.Bg[r, c] & 7) || a.Fg[r, c] != b.Fg[r, c])
                        {
                            if (same) Console.WriteLine("  key {0}, row {1}, column {2}: '{3}' and '{4}'", key, r, c, a.Ch[r, c], b.Ch[r, c]);
                            same = false;
                        }
            }
            Check(same && live.Error == null && plain.Error == null, board + " own Setup loads the shades and draws the same screens " + live.Error);

            // bright backgrounds, and a click on a line with another Selection color
            write(BrightColors, own);
            live = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
            var model = SetupScreen.Load(d[0], d[1], d[2]);
            var preview = new SetupScreenUi();
            preview.SetModel(model, false);
            SetupText shown = live.Draw(), drawn = preview.Draw();
            Check(drawn.BrightBackgrounds && drawn.Shades.SequenceEqual(shown.Shades), board + " the preview has the shades");
            var used = new HashSet<UiColor>();
            live.Press(0x1C0D);
            foreach (int row in new[] { 8, 5 }) live.Select(row, 5);
            shown = live.Draw();
            foreach (var c in shown.Bg) used.Add(c);
            Check(live.Error == null && used.Contains(UiColor.LightBlue) && used.Contains(UiColor.DarkGray), board + " bright backgrounds in the board's own Setup");
            write(stockColors, null);
            Check(SameModules(d, stock), board + " and back to the stock colors");

            // in front of tabs and the bar, which then go in and out
            string reason;
            LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
            bool tabs = ClassicTabs.Plan(d[0], d[1], d[2], out reason) != null;
            if (SelectionBar.Check(d[2]) == null)
            {
                SetupPalette.Set(ref d[2], own);
                SelectionBar.Set(ref d[2], true);
                Check(SelectionBar.IsOn(d[2]) && SetupPalette.Read(d[2]).SequenceEqual(own), board + " shades, then the bar");
                if (tabs)
                {
                    ToTabs(d);
                    int page = SetupTabs.Detect(d[0], d[1], d[2])[0].Page;
                    string name = SetupTabs.Detect(d[0], d[1], d[2])[0].Label;
                    SetupTabs.Rename(d[0], ref d[1], ref d[2], page, "Tab");
                    SetupTabs.Rename(d[0], ref d[1], ref d[2], page, name);
                    ClassicTabs.Update(d[0], ref d[2]);
                    Check(SetupPalette.Read(d[2]).SequenceEqual(own) && SelectionBar.IsOn(d[2]), board + " tabs leave the shades and the bar");
                    live = AwardSetupScreen.Load(AwardBios.Load(WithSetupModules(original, d)));
                    foreach (ushort key in new ushort[] { 0x4D00, 0x5000, 0x1C0D, 0x011B }) live.Press(key);
                    Check(live.Error == null && live.Draw().Shades != null, board + " tabs, bar and shades run together");
                    // the other order gives the same bytes
                    var e = stock.Select(x => x.ToArray()).ToArray();
                    SelectionBar.Set(ref e[2], true);
                    LayoutFormat.Current = LayoutFormat.FromAwardext(e[2]);
                    ToTabs(e);
                    SetupPalette.Set(ref e[2], own);
                    Check(SameModules(d, e), board + " the order makes no difference");
                    ToMenu(d);
                }
                SelectionBar.Set(ref d[2], hadBar);
                Check(SetupPalette.Read(d[2]).SequenceEqual(own), board + " the shades stay when tabs and bar go");
                // something else behind it: switched off in place, and on again
                var on = d[2].ToArray();
                d[2] = d[2].Concat(new byte[32]).ToArray();
                SetupPalette.Set(ref d[2], null);
                Check(SetupPalette.Read(d[2]) == null && SetupPalette.Check(d[2]) == null && d[2].Length == on.Length + 32, board + " shades off with something behind them");
                SetupPalette.Set(ref d[2], own);
                Check(d[2].Take(on.Length).SequenceEqual(on), board + " and on again");
                d[2] = on;
                SetupPalette.Set(ref d[2], null);
                Check(SameModules(d, stock), board + " shades away byte for byte");
            }
            else Console.WriteLine("  no highlight bar on " + board + ", order not tested");
            write(stockColors, own);
            var log = Changelog.Compare(BiosImage.Load(original), BiosImage.Load(WithSetupModules(original, d)), "a.bin", "b.bin");
            Check(log.PlainText().Contains("own shades of the 16 colors"), board + " changelog names the shades");
        }
        finally { LayoutFormat.Current = before; }
    }

    static void TestSetupColorPreset(byte[] stock)
    {
        var bios = AwardBios.Load(stock);
        var sys = bios.SystemModule.GetData();
        var ext = bios.Modules.First(m => m.TypeId == 0x407F).GetData();
        int at = BiosInfo.SetupColorsAt(sys, ext);
        Check(sys.Skip(at).Take(8).SequenceEqual(BiosInfo.ClassicSetupColors), "Classic colors are the stock NF7 ones");
        string path = Path.GetTempFileName();
        try
        {
            byte[] shades;
            foreach (var own in new[] { OwnShades, SetupPalette.Standard })
            {
                SetupColorPreset.Save(path, BrightColors, own);
                Check(SetupColorPreset.Load(path, out shades).SequenceEqual(BrightColors) && shades.SequenceEqual(own) &&
                    File.ReadAllText(path).Contains("version=\"2\""), "A color preset with shades or bright backgrounds reads back unchanged");
            }
            SetupColorPreset.Save(path, BrightColors, OwnShades);
            string two = File.ReadAllText(path);
            foreach (string bad in new[] { two.Replace("version=\"2\"", "version=\"3\""), two.Replace("rgb=\"#F", "rgb=\"F"), two.Replace("name=\"Blue\"", "name=\"Green\""),
                two.Replace("name=\"Blue\"", "name=\"Pink\"") })
            {
                File.WriteAllText(path, bad);
                bool refused = false;
                try { SetupColorPreset.Load(path, out shades); }
                catch (InvalidDataException) { refused = true; }
                Check(bad != two && refused, "A wrong shade in a color preset is refused");
            }
            foreach (var colors in new[] { BiosInfo.ClassicSetupColors, BiosInfo.TabbedSetupColors })
            {
                SetupColorPreset.Save(path, colors);
                Check(SetupColorPreset.Load(path, out shades).SequenceEqual(colors) && SetupPalette.IsStandard(shades), "A color preset reads back unchanged");
            }
            string good = File.ReadAllText(path);
            foreach (string bad in new[] { "", "not xml", "<TweakSet/>", good.Replace("version=\"1\"", "version=\"x\""),
                good.Replace("\"Help\"", "\"Normal\""), good.Replace("text=\"White\"", "text=\"Pink\""),
                good.Replace("background=\"Cyan\"", "background=\"Yellow\""), good.Replace("text=\"White\"", "") })
            {
                File.WriteAllText(path, bad);
                bool refused = false;
                try { SetupColorPreset.Load(path, out shades); }
                catch (InvalidDataException) { refused = true; }
                Check(bad != good && refused, "A wrong color preset is refused");
            }
        }
        finally { File.Delete(path); }
    }

    static void TestBiosInfo(byte[] stock)
    {
        var image = AwardBios.Load(stock);
        var sys = image.SystemModule.GetData();
        var original = BiosInfo.Read(sys, null);
        var fields = BiosInfo.Read(sys, null);
        fields.Single(f => f.Key == "title").Value = "NF7 Edition";
        fields.Single(f => f.Key == "copyright").Value = "";
        fields.Single(f => f.Key == "id").Value = "11/22/2004-NF7";
        fields.Single(f => f.Key == "cpuname").Value = BiosInfo.AthlonXpMName;
        BiosInfo.Write(sys, null, fields);
        image.ReplaceModule(image.SystemModule, sys, null);
        var saved = AwardBios.Load(image.Build(null)).SystemModule.GetData();
        var read = BiosInfo.Read(saved, null);
        Check(fields.All(f => read.Any(r => r.Key == f.Key && r.Value == f.Value &&
            r.MaxLength == f.MaxLength && r.Offset == f.Offset)), "edited POST fields and ID capacity survive reload");
        var guarded = (byte[])saved.Clone();
        var id = read.Single(f => f.Key == "id");
        guarded[id.Offset + id.Value.Length + 1] = 0x41;
        Check(BiosInfo.Read(guarded, null).Single(f => f.Key == "id").MaxLength == id.Value.Length,
            "ID capacity never expands over nonzero data");
        BiosInfo.Write(saved, null, original);
        Check(saved.SequenceEqual(AwardBios.Load(stock).SystemModule.GetData()),
            "original POST strings restored byte for byte");
    }

    static void TestSetupChanges(byte[] stock, string library)
    {
        stock = WithCpcOff(stock);
        var image = AwardBios.Load(stock);
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var em = image.Modules.Single(m => m.TypeId == 0x407F);
        var sys = image.SystemModule.GetData();
        var lang = lm.GetData();
        var ext = em.GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        string sets = Path.Combine(library, "Tweaks");
        var set = TweakSet.FromXml(File.ReadAllText(Path.Combine(library, "..", "src", "NF2BiosTool", "Tests", "MemoryCommandRate.nf2tweaks")));
        var rom = NftRom.Parse(File.ReadAllBytes(Path.Combine(library, "ROM", "NF2_OROM_v2.0_table.bin")));
        TweaksMenu.Relocate(sys, ext);
        TweaksMenu.AddSubmenu(sys, ref lang, 1, "Memory Tweaks");
        set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge);
        TweakSet.PruneRom(sys, lang, rom);
        var setup = AwardSetup.Parse(sys, lang);
        var cr = setup.Items.Single(i => i.Name.Trim() == "Command Rate");
        var trc = setup.Items.Single(i => i.Name.Trim() == "tRC");
        var trfc = setup.Items.Single(i => i.Name.Trim() == "tRFC");
        TestStandaloneHook(stock, sys, lang, cr);
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image.ReplaceModule(em, ext, null);
        image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
        image.SetCommandRateHook(true, cr.CmosIndex, cr.CmosMask);
        byte[] baseline = image.Build(null);
        TestSharedFields(baseline);
        TestPageRollback(baseline);
        TestNestedPages(baseline);
        TestSubmenuLimits(baseline);
        TestCrossPageImport(baseline);
        TestLookupTables(baseline, sets);
        TestSetMetadata(baseline);
        TestRepeatedReplace(baseline);
        TestCommandRateWrites(baseline);
        TestHiddenPage(baseline);
        TestLiveEdits(baseline);
        image = AwardBios.Load(baseline);

        void RejectOwnerChange(byte[] proposed, string test)
        {
            bool refused = false;
            try { image.ReplaceModule(image.SystemModule, proposed, null); }
            catch (InvalidOperationException e) when (e.Message.Contains("Command Rate")) { refused = true; }
            Check(refused && !image.IsModified && image.Build(null).SequenceEqual(baseline), test);
        }
        byte[] deleted = (byte[])sys.Clone();
        TweaksMenu.DeleteItem(deleted, cr.Offset);
        RejectOwnerChange(deleted, "hook blocks deleting its setting");
        var changed = (byte[])sys.Clone();
        var def = TweaksMenu.ReadItem(sys, lang, cr.Offset);
        def.CmosMask = 0x40;
        TweaksMenu.WriteItem(changed, ref lang, cr.Offset, def);
        RejectOwnerChange(changed, "hook blocks moving its bit");
        var renamed = (byte[])sys.Clone();
        var renamedLang = (byte[])lang.Clone();
        var renamedSet = TweakSet.FromImage(sys, lang, rom, "Different owner");
        renamedSet.Settings.Single(s => s.Item.Name == "Command Rate").Item.Name = "Unrelated";
        renamedSet.ApplyTo(renamed, ref renamedLang, NftRom.Parse(rom.Build()), ApplyMode.Replace);
        RejectOwnerChange(renamed, "hook blocks a different label on the same bit");
        var replaced = (byte[])sys.Clone();
        var otherLang = (byte[])lang.Clone();
        var other = TweakSet.FromXml(File.ReadAllText(TestSet(sets, "nForce2 memory tweaks")));
        other.ApplyTo(replaced, ref otherLang, NftRom.Parse(rom.Build()), ApplyMode.Replace);
        RejectOwnerChange(replaced, "hook blocks replacing its page with a set without Command Rate");
        var removed = (byte[])sys.Clone();
        var state = TweaksMenu.Detect(sys, lang);
        foreach (var item in setup.Items.Where(i => state.IsSetting(i)).OrderByDescending(i => i.Offset))
            TweaksMenu.DeleteItem(removed, item.Offset);
        var removedLang = (byte[])lang.Clone();
        TweaksMenu.RemovePage(removed, ref removedLang, ext, state.Page);
        RejectOwnerChange(removed, "hook blocks page removal");
        var unhooked = AwardBios.Load(baseline);
        unhooked.SetCommandRateHook(false);
        unhooked.ReplaceModule(unhooked.SystemModule, deleted, null);
        Check(AwardBios.Load(unhooked.Build(null)).CommandRateHookInfo.State == CommandRateHook.HookState.Ready,
            "setting can be deleted after removing hook");

        var partial = new TweakSet();
        var incoming = set.Settings.Single(s => s.Item.Name == "tRC");
        incoming.Item.CmosIndex = trfc.CmosIndex;
        partial.Settings.Add(incoming);
        var targets = partial.TargetOffsets(sys, lang, ApplyMode.Merge);
        bool Own(SetupItem item) => targets.Contains(item.Offset);
        Check(partial.Conflicts(setup, Own).Count > 0 && Own(trc) && !Own(trfc), "partial merge reserves tRFC");
        bool blocked = false;
        try { partial.ApplyTo(sys, ref lang, rom, ApplyMode.Merge); }
        catch (InvalidOperationException e) when (e.Message.Contains("tRFC")) { blocked = true; }
        Check(blocked && sys.SequenceEqual(LateHook.Strip(image.SystemModule.GetData())), "conflicting merge rejected before writing");
        partial.MoveClashing(setup, Own);
        partial.ApplyTo(sys, ref lang, rom, ApplyMode.Merge);
        image.ReplaceModule(image.SystemModule, sys, null);
        image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
        var merged = AwardBios.Load(image.Build(null));
        var slots = AwardSetup.Parse(merged.SystemModule.GetData(), lang).Items;
        Check(slots.Count(i => i.CmosIndex == trfc.CmosIndex && i.CmosMask == trfc.CmosMask) == 1 &&
            NftRom.Parse(merged.FindLegacyRomModule().GetData()).Fields.Count(f =>
                f.CmosIndex == trfc.CmosIndex && f.CmosMask == trfc.CmosMask) == 1, "relocated merge preserves one tRFC owner");

        foreach (var status in new[] { TweaksMenu.ItemStatus.Hidden, TweaksMenu.ItemStatus.ShowOnly })
        {
            var edit = AwardBios.Load(baseline);
            var data = edit.SystemModule.GetData();
            var language = edit.Modules.Single(m => m.TypeId == 0x4029);
            var text = language.GetData();
            TweaksMenu.SetStatus(data, text, trc.Offset, status);
            TweaksMenu.SetDefaults(data, text, trc.Offset, 31, 2);
            var hidden = TweaksMenu.ReadItemText(data, text, trc.Offset).Hidden;
            hidden[3] = true;
            TweaksMenu.SetOptionsHidden(data, ref text, trc.Offset, hidden);
            var setting = TweaksMenu.ReadItem(data, text, trc.Offset);
            setting.Help = "New help";
            TweaksMenu.WriteItem(data, ref text, trc.Offset, setting);
            Check(TweaksMenu.GetStatus(data, trc.Offset) == status, "help preserves " + status);
            setting.Options.RemoveAt(31);
            TweaksMenu.WriteItem(data, ref text, trc.Offset, setting);
            edit.ReplaceModule(edit.SystemModule, data, null);
            edit.ReplaceModule(language, text, null);
            var saved = AwardBios.Load(edit.Build(null));
            var result = saved.SystemModule.GetData();
            Check(TweaksMenu.ReadItemText(result, saved.Modules.Single(m => m.TypeId == 0x4029).GetData(), trc.Offset).Hidden[3],
                "hidden option survives list rewrite");
            Check(TweaksMenu.GetStatus(result, trc.Offset) == status &&
                TweaksMenu.ReadDefaults(result, trc.Offset).SequenceEqual(new int?[] { 0, 2 }),
                "invalid default reset, valid default and " + status + " preserved on reload");
        }
    }

    static void TestLongOptionList(byte[] stock)
    {
        var image = AwardBios.Load(stock);
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var sys = image.SystemModule.GetData();
        var lang = lm.GetData();
        int offset = AwardSetup.Parse(sys, lang).Items.Single(i => i.Name == "External Clock").Offset;
        var defaults = TweaksMenu.ReadDefaults(sys, offset);
        TweaksMenu.SetKeyIn(sys, ref lang, offset, true);
        TweaksMenu.SetKeyIn(sys, ref lang, offset, false);
        var labels = Enumerable.Range(0, 188).Select(i => i.ToString()).ToArray();
        Check(TweaksMenu.ReadItemText(sys, lang, offset).Options.SequenceEqual(labels.Select(s => s.PadLeft(3))),
            "NF7 long list converts back to all 188 numeric values");
        var flags = new bool[labels.Length];
        flags[Enumerable.Range(1, 180).First(i => !defaults.Contains(i))] = true;
        TweaksMenu.SetOptionsHidden(sys, ref lang, offset, flags);
        int size = 0;
        for (int i = 0; i < 40; i++)
        {
            labels[0] = "Clock " + i.ToString("D2");
            TweaksMenu.SetItemText(sys, ref lang, offset, null, null, labels);
            if (i == 0) size = lang.Length;
        }
        Check(lang.Length == size, "NF7 long list reuses the full option block");
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image = AwardBios.Load(image.Build(null));
        sys = image.SystemModule.GetData();
        lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var text = TweaksMenu.ReadItemText(sys, lang, offset);
        Check(text.Options.SequenceEqual(labels) && text.Hidden.SequenceEqual(flags) &&
            TweaksMenu.ReadDefaults(sys, offset).SequenceEqual(defaults),
            "NF7 long list labels, visibility and defaults survive reopening");
    }

    static void TestNumberConversion(byte[] stock)
    {
        const int offset = 13787; // first Access Mode
        var image = AwardBios.Load(stock);
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var sys = image.SystemModule.GetData();
        var lang = lm.GetData();
        var flags = TweaksMenu.ReadItemText(sys, lang, offset).Hidden.ToArray();
        var defaults = TweaksMenu.ReadDefaults(sys, offset);
        int hidden = Enumerable.Range(0, flags.Length).First(i => !defaults.Contains(i));
        flags[hidden] = true;
        TweaksMenu.SetOptionsHidden(sys, ref lang, offset, flags);
        var records = (byte[])sys.Clone();
        var strings = (byte[])lang.Clone();
        bool rejected = false;
        try { TweaksMenu.SetKeyIn(sys, ref lang, offset, true); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("hidden options")) { rejected = true; }
        Check(rejected && records.SequenceEqual(sys) && strings.SequenceEqual(lang),
            "NF7 number conversion protects hidden options without mutation");

        const int other = 13987;
        TweaksMenu.SetKeyIn(sys, ref lang, other, true);
        TweaksMenu.SetKeyIn(sys, ref lang, other, false);
        strings = (byte[])lang.Clone();
        TweaksMenu.SetKeyIn(sys, ref lang, other, true);
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image = AwardBios.Load(image.Build(null));
        sys = image.SystemModule.GetData();
        lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        Check(TweaksMenu.IsKeyIn(sys, other) && TweaksMenu.ReadItemText(sys, lang, offset).Hidden.SequenceEqual(flags),
            "NF7 number conversion preserves adjacent visibility after reopening");
        TweaksMenu.SetKeyIn(sys, ref lang, other, false);
        for (int i = 0; i < 220; i++)
        {
            TweaksMenu.SetKeyIn(sys, ref lang, other, true);
            TweaksMenu.SetKeyIn(sys, ref lang, other, false);
        }
        Check(strings.SequenceEqual(lang) &&
            TweaksMenu.ReadItemText(sys, lang, other).Options.SequenceEqual(new[] { "0", "1", "2", "3" }),
            "NF7 number conversion reuses the numeric list across 220 cycles");
    }

    static void TestSharedOptions(byte[] stock)
    {
        var image = AwardBios.Load(stock);
        var sys = image.SystemModule.GetData();
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var lang = lm.GetData();
        // These six lists share a start. The last still overlaps an earlier list.
        int[] offsets = { 5159, 5184, 6006, 8248, 1320, 7664 };
        var before = TweaksMenu.ReadItemText(sys, lang, 4934).Hidden;
        foreach (int offset in offsets)
        {
            var flags = new bool[2];
            flags[1 - TweaksMenu.ReadDefaults(sys, offset)[0].Value] = true;
            TweaksMenu.SetOptionsHidden(sys, ref lang, offset, flags);
        }
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image = AwardBios.Load(image.Build(null));
        sys = image.SystemModule.GetData();
        lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        Check(TweaksMenu.ReadItemText(sys, lang, 7664).Hidden[0] &&
            TweaksMenu.ReadItemText(sys, lang, 4934).Hidden.SequenceEqual(before),
            "NF7 LAN Boot ROM visibility preserves System BIOS Cacheable");
    }

    static void TestSharedFields(byte[] baseline)
    {
        var image = AwardBios.Load(baseline);
        var sys = image.SystemModule.GetData();
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var lang = lm.GetData();
        var rom = NftRom.Parse(image.FindLegacyRomModule().GetData());
        var items = AwardSetup.Parse(sys, lang).Items;
        var src = items.Single(i => i.Name.Trim() == "tRC");
        var dst = items.Single(i => i.Name.Trim() == "tRFC");
        var f = rom.FindField(src.CmosIndex, src.CmosMask);
        var before = rom.Build();
        bool rejected = false;
        try { rom.SetField(src.CmosIndex, src.CmosMask, dst.CmosIndex, dst.CmosMask, f.Actions, f.Lut); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("already has register writes")) { rejected = true; }
        Check(rejected && before.SequenceEqual(rom.Build()), "NF7 occupied field move leaves both register mappings unchanged");

        var shared = TweaksMenu.ReadItem(sys, lang, src.Offset);
        shared.Name = "Shared tRC";
        var add = new TweakSet();
        add.Settings.Add(new TweakSetting { Item = shared });
        TweakSet.FromXml(add.ToXml()).ApplyTo(sys, ref lang, rom, ApplyMode.Add);
        int extra = AwardSetup.Parse(sys, lang).Items.Single(i => i.Name.Trim() == shared.Name).Offset;
        Check(before.SequenceEqual(rom.Build()), "NF7 adding a shared control preserves existing writes");
        var moved = NftRom.Parse(before);
        moved.SetField(src.CmosIndex, src.CmosMask, 0x79, 0x80, f.Actions, f.Lut,
            otherOwners: AwardSetup.Parse(sys, lang).Items.Where(i => i.Offset != extra));
        Check(moved.FindField(src.CmosIndex, src.CmosMask) != null && moved.FindField(0x79, 0x80) != null,
            "NF7 moving a shared field keeps the original owner");
        TweaksMenu.DeleteItem(sys, extra);
        rom.RemoveUnusedField(AwardSetup.Parse(sys, lang).Items, src.CmosIndex, src.CmosMask);
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
        image = AwardBios.Load(image.Build(null));
        Check(before.SequenceEqual(image.FindLegacyRomModule().GetData()), "NF7 shared writes survive deleting one owner and reopening");
        sys = image.SystemModule.GetData();
        TweaksMenu.DeleteItem(sys, src.Offset);
        rom.RemoveUnusedField(AwardSetup.Parse(sys, lang).Items, src.CmosIndex, src.CmosMask);
        Check(rom.FindField(src.CmosIndex, src.CmosMask) == null, "NF7 deleting final owner removes writes");
    }

    static void TestCrossPageImport(byte[] baseline)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(baseline);
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var table = image.FindLegacyRomModule().GetData();
            var rom = NftRom.Parse(table);
            var src = AwardSetup.Parse(sys, lang).Items.Single(i => i.Name.Trim() == "tRC");
            var alias = TweaksMenu.ReadItem(sys, lang, src.Offset);
            alias.Name = "Shared timing";
            var set = new TweakSet();
            set.Settings.Add(new TweakSetting { Item = alias });
            TweaksMenu.SelectedPage = 2;
            var state = TweaksMenu.Detect(sys, lang);
            Check(state.StockPageSelected && rom.FindField(src.CmosIndex, src.CmosMask) != null,
                "NF7 stock page selected with existing timing writes");
            TweaksMenu.AddSubmenu(sys, ref lang, 1, "Extra");
            set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            var items = AwardSetup.Parse(sys, lang).Items;
            Check(items.Count(i => i.SubPage == 2) == 1 &&
                TweaksMenu.Detect(sys, lang).CustomPages.Any(c => c.Label == "Extra" && c.Page == state.NextFreePage) &&
                items.Single(i => i.Name.Trim() == alias.Name).Page == state.NextFreePage,
                "NF7 new submenu leaves stock target intact after reopening");
            Check(items.Single(i => i.Name.Trim() == "tRC").Page == src.Page &&
                table.SequenceEqual(image.FindLegacyRomModule().GetData()),
                "NF7 cross-page merge preserves original register writes after reopening");
        }
    }

    static void TestSubmenuLimits(byte[] baseline)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(baseline);
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            int root = TweaksMenu.Detect(sys, lang).Page;
            TweaksMenu.AddSubmenu(sys, ref lang, 1, "Sibling");
            int sibling = TweaksMenu.SelectedPage;
            TweaksMenu.EnsureNotEmpty(sys, ref lang, sibling);
            var setup = AwardSetup.Parse(sys, lang);
            int last = setup.Items.Where(i => i.Page == root).Max(i => i.Row);
            for (int i = last + 1; i <= setup.Format.MaxRow; i++)
                TweaksMenu.AddLabelLine(sys, ref lang, root, "Line " + i);
            var before = (byte[])sys.Clone();
            var labels = (byte[])lang.Clone();
            foreach (bool move in new[] { false, true })
            {
                bool refused = false;
                try
                {
                    if (move) TweaksMenu.UpdateSubmenu(sys, ref lang, root, "Moved");
                    else TweaksMenu.AddSubmenu(sys, ref lang, root, "Nested");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("No room to append")) { refused = true; }
                Check(refused && sys.SequenceEqual(before) && lang.SequenceEqual(labels) && TweaksMenu.SelectedPage == sibling,
                    "NF7 full host rejects submenu " + (move ? "move" : "addition") + " without mutation");
            }
            TweaksMenu.UpdateSubmenu(sys, ref lang, 1, "Menu 000");
            int length = lang.Length;
            for (int i = 1; i <= 160; i++)
                TweaksMenu.UpdateSubmenu(sys, ref lang, 1, "Menu " + i.ToString("D3"));
            Check(lang.Length == length, "NF7 repeated submenu renames reuse language space");
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            Check(TweaksMenu.Detect(sys, lang).Label == "Menu 160" &&
                AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == root && i.Row == setup.Format.MaxRow).Name.Trim() == "Line " + setup.Format.MaxRow,
                "NF7 submenu rename and final host row survive reopening");
        }
    }

    static void TestNestedPages(byte[] baseline)
    {
        using (new TweaksMenu.PageSelectionEdit())
        {
            var image = AwardBios.Load(baseline);
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
            int root = TweaksMenu.Detect(sys, lang).Page;
            TweaksMenu.AddSubmenu(sys, ref lang, root, "Parent");
            int parent = TweaksMenu.SelectedPage;
            TweaksMenu.EnsureNotEmpty(sys, ref lang, parent);
            TweaksMenu.AddSubmenu(sys, ref lang, parent, "Child");
            int child = TweaksMenu.SelectedPage;
            TweaksMenu.EnsureNotEmpty(sys, ref lang, child);
            TweaksMenu.RemovePlaceholder(sys, lang, ext, parent);
            TweaksMenu.SelectedPage = root;
            var state = TweaksMenu.Detect(sys, lang);
            var before = (byte[])sys.Clone();
            var labels = (byte[])lang.Clone();
            foreach (int host in new[] { root, parent, child })
            {
                bool refused = false;
                try { TweaksMenu.UpdateSubmenu(sys, ref lang, host, "New name"); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("descendants")) { refused = true; }
                Check(refused && state.InvalidHosts.Contains(host) && sys.SequenceEqual(before) && lang.SequenceEqual(labels),
                    "NF7 nested menu blocks cycle without mutation at page " + host);
            }
            Check(!state.InvalidHosts.Contains(state.HostPage), "NF7 nested menu allows original host");
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            var nested = image.Build(null);
            foreach (bool remove in new[] { true, false })
            {
                image = AwardBios.Load(nested);
                sys = image.SystemModule.GetData();
                lm = image.Modules.Single(m => m.TypeId == 0x4029);
                lang = lm.GetData();
                TweaksMenu.SelectedPage = child;
                if (remove) TweaksMenu.RemovePage(sys, ref lang, ext, child);
                else TweaksMenu.UpdateSubmenu(sys, ref lang, root, "Moved child");
                image.ReplaceModule(image.SystemModule, sys, null);
                image.ReplaceModule(lm, lang, null);
                image = AwardBios.Load(image.Build(null));
                sys = image.SystemModule.GetData();
                lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
                var pages = TweaksMenu.Detect(sys, lang).CustomPages;
                var visible = AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == parent && (i.Flags & 8) == 0);
                Check(pages.Single(p => p.Page == parent).HostPage == root &&
                    visible.Name.Trim() == TweaksMenu.PlaceholderLabel && TweaksMenu.IsLabelLine(sys, visible.Offset) &&
                    (remove ? !pages.Any(p => p.Page == child) : pages.Single(p => p.Page == child).HostPage == root),
                    "NF7 nested menu preserves parent after child " + (remove ? "removal" : "move"));
            }
        }
    }

    static void TestPageRollback(byte[] baseline)
    {
        var image = AwardBios.Load(baseline);
        var sys = image.SystemModule.GetData();
        var lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        using (new TweaksMenu.PageSelectionEdit())
        {
            using (var edit = new TweaksMenu.PageSelectionEdit())
            {
                TweaksMenu.AddSubmenu(sys, ref lang, 1, "Second");
                edit.Commit();
            }
            int second = TweaksMenu.SelectedPage;
            Check(TweaksMenu.Detect(sys, lang).Label == "Second", "NF7 successful page creation keeps selection");
            bool failed = false;
            try
            {
                using (new TweaksMenu.PageSelectionEdit())
                {
                    var work = (byte[])sys.Clone();
                    var text = (byte[])lang.Clone();
                    TweaksMenu.AddSubmenu(work, ref text, 1, "Third");
                    TweakSet.FromXml("<invalid/>");
                }
            }
            catch (FormatException) { failed = true; }
            Check(failed && TweaksMenu.SelectedPage == second && TweaksMenu.Detect(sys, lang).Page == second,
                "NF7 failed page creation restores the second page");
        }
    }

    static void TestCommandRateWrites(byte[] baseline)
    {
        var image = AwardBios.Load(baseline);
        var sys = image.SystemModule.GetData();
        var lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var rom = NftRom.Parse(image.FindLegacyRomModule().GetData());
        var set = TweakSet.FromImage(sys, lang, rom, "Conflict");
        var cr = set.Settings.Single(s => s.Item.Name == "Command Rate");
        cr.Early = cr.Relative = true;
        cr.Writes.Add(new NftAction { PciAddress = 0x80000198, WriteMask = uint.MaxValue, Multiplier = 0x01111100 });
        TweakSet.FromXml(set.ToXml()).ApplyTo(sys, ref lang, rom, ApplyMode.Merge);
        void Reject(Action change, byte[] before, string test)
        {
            try { change(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Command Rate hook and register writes"))
            {
                Check(!image.IsModified && image.Build(null).SequenceEqual(before), test);
                return;
            }
            throw new Exception(test);
        }
        Reject(() => image.SyncEarlyWrites(rom, sys), baseline, "Command Rate rejects imported early duplicate");
        Reject(() => image.SetEarlyWrites(rom.EarlyFields), baseline, "Command Rate rejects direct early duplicate");
        var field = rom.EarlyFields.Single();
        field.Early = false;
        Reject(() => image.InsertLegacyRom(rom.Build(), "TABLE.BIN"), baseline, "Command Rate rejects option ROM duplicate");
        field.Early = true;
        image.SetCommandRateHook(false);
        image.SetEarlyWrites(rom.EarlyFields);
        var earlyOnly = image.Build(null);
        image = AwardBios.Load(earlyOnly);
        Reject(() => image.SetCommandRateHook(true, field.CmosIndex, field.CmosMask), earlyOnly,
            "Command Rate cannot be installed over early writes");
        image.SetEarlyWrites(Array.Empty<NftField>());
        image.SetCommandRateHook(true, field.CmosIndex, field.CmosMask);
        Check(image.Build(null).SequenceEqual(baseline), "Command Rate restored after clearing duplicate");
    }

    static void TestHiddenPage(byte[] baseline)
    {
        var image = AwardBios.Load(baseline);
        var sys = image.SystemModule.GetData();
        var lm = image.Modules.Single(m => m.TypeId == 0x4029);
        var lang = lm.GetData();
        var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
        var rom = NftRom.Parse(image.FindLegacyRomModule().GetData());
        var page = TweaksMenu.Detect(sys, lang).Page;
        var set = TweakSet.FromImage(sys, lang, rom, "Hidden");
        foreach (var setting in set.Settings) setting.Status = TweaksMenu.ItemStatus.Hidden;
        foreach (var mode in new[] { ApplyMode.Replace, ApplyMode.Merge })
        {
            TweakSet.FromXml(set.ToXml()).ApplyTo(sys, ref lang, rom, mode);
            TweaksMenu.RemovePlaceholder(sys, lang, ext, page);
        }
        image.ReplaceModule(image.SystemModule, sys, null);
        image.ReplaceModule(lm, lang, null);
        image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
        image = AwardBios.Load(image.Build(null));
        sys = image.SystemModule.GetData();
        lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var items = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page).ToList();
        Check(items.Count == set.Settings.Count + 1 && items.Single(i => (i.Flags & 8) == 0).Name.Trim() == TweaksMenu.PlaceholderLabel,
            "Hidden page retains one visible placeholder after replacement and merge");
        set.Settings[0].Status = TweaksMenu.ItemStatus.Normal;
        set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge);
        TweaksMenu.RemovePlaceholder(sys, lang, ext, page);
        Check(AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == page && (i.Flags & 8) == 0).Name.Trim() == set.Settings[0].Item.Name,
            "Hidden page placeholder retires when a setting becomes visible");
        var last = AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == page && (i.Flags & 8) == 0);
        TweaksMenu.SetStatus(sys, lang, last.Offset, TweaksMenu.ItemStatus.Hidden);
        TweaksMenu.EnsureEditedPages(sys, ref lang, new[] { page, page });
        Check(AwardSetup.Parse(sys, lang).Items.Single(i => i.Page == page && (i.Flags & 8) == 0).Name.Trim() == TweaksMenu.PlaceholderLabel,
            "Hidden page gets one placeholder after manual status edits");
    }

    static void TestStandaloneHook(byte[] stock, byte[] prepared, byte[] language, SetupItem cr)
    {
        stock = WithCpcOff(stock);
        var image = AwardBios.Load(stock);
        image.SetCommandRateHook(true);
        var hooked = image.Build(null);
        image = AwardBios.Load(hooked);
        var sys = (byte[])prepared.Clone();
        var lang = (byte[])language.Clone();
        var def = TweaksMenu.ReadItem(sys, lang, cr.Offset);
        def.Name = "Unrelated toggle";
        def.Options[1] = "Enabled";
        TweaksMenu.WriteItem(sys, ref lang, cr.Offset, def);
        void Reject(Action action)
        {
            try { action(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("standalone Command Rate"))
            {
                Check(!image.IsModified && image.Build(null).SequenceEqual(hooked),
                    "NF7 standalone Command Rate rejects a setup owner without mutation");
                return;
            }
            throw new Exception("Standalone bit reassigned");
        }
        Reject(() => image.CheckCommandRateOwner(sys));
        Reject(() => image.ReplaceModule(image.SystemModule, sys, null));
        Reject(() => image.SystemModule.SetData(sys));
        var other = (byte[])sys.Clone();
        def.CmosMask = 0x40;
        TweaksMenu.WriteItem(other, ref lang, cr.Offset, def);
        image.ReplaceModule(image.SystemModule, other, null);
        Check(AwardBios.Load(image.Build(null)).CommandRateHookInfo.State == CommandRateHook.HookState.Applied,
            "NF7 standalone hook permits unrelated CMOS bits");
        image.SetCommandRateHook(false);
        image.ReplaceModule(image.SystemModule, sys, null);
        Check(AwardBios.Load(image.Build(null)).SystemModule.GetData().SequenceEqual(sys),
            "NF7 standalone hook removal frees its bit");
    }

    static void TestRepeatedReplace(byte[] baseline)
    {
        var image = AwardBios.Load(baseline);
        var source = image.SystemModule.GetData();
        var language = image.Modules.Single(m => m.TypeId == 0x4029);
        var text = language.GetData();
        int page = TweaksMenu.Detect(source, text).Page;
        TweaksMenu.AddLabelLine(source, ref text, page, "Timings", 2);
        TweaksMenu.AddLabelLine(source, ref text, page, "Drive controls", 4, true);
        string[] Order(byte[] data, byte[] labels) => AwardSetup.Parse(data, labels).Items
            .Where(i => i.Page == page).OrderBy(i => i.Row).Select(i => i.Name).ToArray();
        var expected = Order(source, text);
        image.ReplaceModule(image.SystemModule, source, null);
        image.ReplaceModule(language, text, null);
        image = AwardBios.Load(image.Build(null));
        var initial = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
        var xml = TweakSet.FromImage(image.SystemModule.GetData(), initial,
            NftRom.Parse(image.FindLegacyRomModule().GetData()), "Repeat").ToXml();
        for (int pass = 1; pass <= 4; pass++)
        {
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var rom = NftRom.Parse(image.FindLegacyRomModule().GetData());
            TweakSet.FromXml(xml).ApplyTo(sys, ref lang, rom, ApplyMode.Replace);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
            image = AwardBios.Load(image.Build(null));
            Check(image.Modules.Single(m => m.TypeId == 0x4029).GetData().SequenceEqual(initial),
                "NF7 set replacement preserves language bytes " + pass);
            Check(Order(image.SystemModule.GetData(), initial).SequenceEqual(expected),
                "NF7 set replacement preserves heading positions " + pass);
        }
    }

    static void TestSetMetadata(byte[] hooked)
    {
        foreach (var mode in new[] { ApplyMode.Replace, ApplyMode.Merge })
        {
            var image = AwardBios.Load(hooked);
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var rom = NftRom.Parse(image.FindLegacyRomModule().GetData());
            int offset = AwardSetup.Parse(sys, lang).Items.Single(i => i.Name.Trim() == "tRC").Offset;
            var status = mode == ApplyMode.Replace ? TweaksMenu.ItemStatus.ShowOnly : TweaksMenu.ItemStatus.Hidden;
            TweaksMenu.SetStatus(sys, lang, offset, status);
            TweaksMenu.SetBlankLineAbove(sys, lang, offset, true);
            TweaksMenu.SetSubItem(sys, ref lang, offset, true);
            TweaksMenu.SetDefaults(sys, lang, offset, 31, 2);
            var flags = TweaksMenu.ReadItemText(sys, lang, offset).Hidden;
            flags[0] = flags[3] = true;
            TweaksMenu.SetOptionsHidden(sys, ref lang, offset, flags);
            var set = TweakSet.FromXml(TweakSet.FromImage(sys, lang, rom, "Metadata").ToXml());
            image = AwardBios.Load(hooked);
            lm = image.Modules.Single(m => m.TypeId == 0x4029);
            sys = image.SystemModule.GetData();
            lang = lm.GetData();
            Check(!TweaksMenu.IsSubItem(sys, lang, offset), "NF7 set destination starts unmarked");
            if (mode == ApplyMode.Merge)
            {
                var previous = new bool[flags.Count];
                previous[2] = true;
                TweaksMenu.SetOptionsHidden(sys, ref lang, offset, previous);
            }
            set.ApplyTo(sys, ref lang, rom, mode);
            image.CheckCommandRateOwner(sys);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
            image = AwardBios.Load(image.Build(null));
            sys = image.SystemModule.GetData();
            lang = image.Modules.Single(m => m.TypeId == 0x4029).GetData();
            offset = AwardSetup.Parse(sys, lang).Items.Single(i => i.Name.Trim() == "tRC").Offset;
            Check(TweaksMenu.ReadDefaults(sys, offset).SequenceEqual(new int?[] { 31, 2 }), "NF7 set defaults " + mode);
            Check(TweaksMenu.ReadItemText(sys, lang, offset).Hidden.SequenceEqual(flags), "NF7 set hidden options " + mode);
            Check(TweaksMenu.GetStatus(sys, offset) == status, "NF7 set status " + status + " " + mode);
            Check(TweaksMenu.GetBlankLineAbove(sys, offset), "NF7 set blank line " + mode);
            Check(TweaksMenu.IsSubItem(sys, lang, offset), "NF7 set sub-item marker " + mode);
            var repeated = (byte[])lang.Clone();
            set.ApplyTo((byte[])sys.Clone(), ref repeated, rom, mode);
            Check(repeated.SequenceEqual(lang), "NF7 set repeated metadata keeps language bytes " + mode);
            var cr = AwardSetup.Parse(sys, lang).Items.Single(i => i.Name.Trim() == "Command Rate");
            var hook = image.CommandRateHookInfo;
            Check(hook.State == CommandRateHook.HookState.Applied && cr.CmosIndex == hook.CmosIndex &&
                cr.CmosMask == hook.CmosBit, "NF7 set retains Command Rate owner " + mode);
        }
    }

    static void TestLookupTables(byte[] baseline, string sets)
    {
        foreach (var path in Directory.GetFiles(sets, "*.nf2tweaks"))
        {
            var xml = TweakSet.FromXml(File.ReadAllText(path)).ToXml();
            Check(TweakSet.FromXml(xml).ToXml() == xml, "Lookup round trip " + Path.GetFileName(path));
            Check(xml.Contains("<NF2Tweaks ") && TweakSet.FromXml(xml.Replace("NF2Tweaks", "NF7Tweaks")).ToXml() == xml, "Old NF7Tweaks set opens " + Path.GetFileName(path));
        }
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
        foreach (var name in new[] { "a.nf7tweaks", "b.nf7tweaks", "b.nf2tweaks", "c.nf2tweaks", "d.txt" }) File.WriteAllText(Path.Combine(folder, name), "");
        Check(TweakSet.FilesIn(folder).Select(Path.GetFileName).SequenceEqual(new[] { "a.nf7tweaks", "b.nf2tweaks", "c.nf2tweaks" }), "Set list has old files, new name first");
        Directory.Delete(folder, true);
        var image = AwardBios.Load(baseline);
        var expected = new ushort[] { 0x1234, 0, 0xFFFF };
        for (int pass = 0; pass < 2; pass++)
        {
            var sys = image.SystemModule.GetData();
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var lang = lm.GetData();
            var rom = NftRom.Parse(image.FindLegacyRomModule().GetData());
            var page = TweakSet.FromImage(sys, lang, rom, "Lookup test");
            var list = page.Settings.Single(s => s.Item.Name == "tRC");
            var numeric = page.Settings.Single(s => s.Item.Name == "tRFC");
            if (pass == 0)
            {
                list.Lut.AddRange(expected);
                numeric.Item.Options.Clear();
                numeric.Item.KeyInMax = 7;
                numeric.Lut.AddRange(expected);
            }
            var restored = TweakSet.FromXml(page.ToXml());
            restored.ApplyTo(sys, ref lang, rom, ApplyMode.Merge);
            image.ReplaceModule(image.SystemModule, sys, null);
            image.ReplaceModule(lm, lang, null);
            image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
            image = AwardBios.Load(image.Build(null));
            var saved = TweakSet.FromImage(image.SystemModule.GetData(), image.Modules.Single(m => m.TypeId == 0x4029).GetData(),
                NftRom.Parse(image.FindLegacyRomModule().GetData()), "Saved");
            var a = saved.Settings.Single(s => s.Item.Name == "tRC");
            var b = saved.Settings.Single(s => s.Item.Name == "tRFC");
            Check(a.Lut.SequenceEqual(expected) && a.Item.Options.Count == 32 && b.Lut.SequenceEqual(expected) &&
                b.Item.KeyInMax == 7 && b.Item.Options.Count == 0, "NF7 partial and numeric lookup tables after rebuild " + (pass + 1));
        }
    }

    static void TestNftWrites(byte[] stock, string path)
    {
        var image = AwardBios.Load(stock);
        var original = image.SystemModule.GetData();
        var sys = (byte[])original.Clone();
        UpperCmos.Apply(sys);
        var bank = UpperCmos.Detect(sys);
        var table = NftRom.Parse(File.ReadAllBytes(path));
        var field = table.Fields.First();
        field.CmosIndex = (byte)bank.First;
        table.UpperFirst = bank.First;
        table.UpperCheck = bank.Check;
        var late = table.Build();
        void RejectSave(AwardBios modified, string reason)
        {
            try { modified.Build(null); }
            catch (InvalidOperationException ex) when (ex.Message.Contains(reason))
            {
                Check(true, "NF7 NFT build rejects direct edits: " + reason);
                return;
            }
            throw new Exception("Saved invalid NFT change: " + reason);
        }
        void Reject(Action change, string reason)
        {
            var before = image.Build(null);
            try { change(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains(reason))
            {
                Check(!image.IsModified && image.Build(null).SequenceEqual(before), "NF7 NFT rejected without mutation: " + reason);
                return;
            }
            throw new Exception("Allowed invalid NFT change: " + reason);
        }
        Reject(() => image.InsertLegacyRom(late, "NFT.ROM"), "upper CMOS");
        image.ReplaceModule(image.SystemModule, sys, null);
        image.InsertLegacyRom(late, "NFT.ROM");
        image = AwardBios.Load(image.Build(null));
        Reject(() => image.ReplaceModule(image.SystemModule, original, null), "upper CMOS");
        var direct = AwardBios.Load(image.Build(null));
        direct.SystemModule.SetData(original);
        RejectSave(direct, "upper CMOS");
        var shorter = (byte[])original.Clone();
        UpperCmos.Apply(shorter, new[] { 0xD0 });
        Reject(() => image.ReplaceModule(image.SystemModule, shorter, null), "upper CMOS");
        field.Early = true;
        Reject(() => image.SetEarlyWrites(table.EarlyFields), "overlap");
        image.SyncEarlyWrites(table, sys);
        image.InsertLegacyRom(table.Build(), "NFT.ROM");
        image = AwardBios.Load(image.Build(null));
        Reject(() => image.InsertLegacyRom(late, "NFT.ROM"), "overlap");
        direct = AwardBios.Load(image.Build(null));
        ((AwardModule)direct.FindLegacyRomModule()).SetData(late);
        RejectSave(direct, "overlap");
        var partial = NftRom.Parse(late);
        partial.Fields.First().CmosMask = 1;
        Reject(() => image.ReplaceModule(image.FindLegacyRomModule(), partial.Build(), null), "overlap");
        partial.Fields.First().CmosMask = 0x80;
        image.InsertLegacyRom(partial.Build(), "NFT.ROM");
        image = AwardBios.Load(image.Build(null));
        Check(image.EarlyHookInfo.Fields.Single().CmosIndex == field.CmosIndex &&
            NftRom.Parse(image.FindLegacyRomModule().GetData()).Fields.First().CmosMask == 0x80,
            "NF7 NFT disjoint CMOS bits work across stages");
        field.Early = false;
        image.SyncEarlyWrites(table, sys);
        image.InsertLegacyRom(late, "NFT.ROM");
        image = AwardBios.Load(image.Build(null));
        Check(image.EarlyHookInfo.State != EarlyHook.HookState.Applied &&
            image.FindLegacyRomModule().GetData().SequenceEqual(late), "NF7 NFT setting moves back to ROM");
    }

    sealed class OrderBus : IX86Bus
    {
        public readonly byte[] Cmos = new byte[256];
        public readonly System.Collections.Generic.Dictionary<uint, uint> Pci = new System.Collections.Generic.Dictionary<uint, uint>();
        byte index;
        uint address;
        public uint PortIn(ushort port, int size)
        {
            uint v;
            return port == 0x73 ? Cmos[index] : port == 0xCFC && Pci.TryGetValue(address, out v) ? v : 0u;
        }
        public void PortOut(ushort port, int size, uint value)
        {
            if (port == 0x72) index = (byte)value;
            else if (port == 0xCF8) address = value;
            else if (port == 0xCFC) Pci[address] = value;
        }
        public bool HandleInterrupt(X86Cpu cpu, byte vector) { return false; }
    }

    // Early settings run last: after the BIOS's 200 MHz register table and after the Command Rate hook's timing step
    static void TestEarlyOrder(byte[] stock)
    {
        const uint Drive = 0x80000460u, Timing = 0x80000194u;
        var image = AwardBios.Load(WithCpcOff(stock));
        image.SetCommandRateHook(true);
        var drive = new NftField { CmosIndex = 0x5B, CmosMask = 0x0F, Early = true };
        drive.Actions.Add(new NftAction { PciAddress = Drive, WriteMask = 0xFFu, Multiplier = 0x11u });
        var tdoe = new NftField { CmosIndex = 0x5C, CmosMask = 0x0F, Early = true };
        tdoe.Actions.Add(new NftAction { PciAddress = Timing, WriteMask = 0x70000000u, Multiplier = 0x10000000u });
        image.SetEarlyWrites(new[] { drive, tdoe });
        var built = image.Build(null);
        image = AwardBios.Load(built);
        var early = image.EarlyHookInfo;
        var rate = image.CommandRateHookInfo;
        Check(early.State == EarlyHook.HookState.Applied && early.Sites.Count == 2 && early.Sites.All(s => s.AtEnd) && !early.TooEarly &&
            rate.State == CommandRateHook.HookState.Applied, "NF7 early writes sit at the end of memory init");
        foreach (var end in early.Sites)
        {
            var first = rate.Sites.Single(s => (s.Offset & ~0xFFFF) == (end.Offset & ~0xFFFF));
            ushort cs = end.Cs;
            foreach (bool twoT in new[] { false, true })
            {
                var bus = new OrderBus();
                bus.Pci[0x80000184u] = 0x20000000u;
                bus.Pci[0x80000198u] = 0x02222200u;
                bus.Pci[Timing] = 0x20000000u;
                bus.Cmos[0x5B] = 5;
                bus.Cmos[0x5C] = 1;
                if (twoT) bus.Cmos[rate.CmosIndex] |= (byte)rate.CmosBit;
                UpperCmos.SetChecksum(bus.Cmos, EarlyHook.LowerFirst, EarlyHook.LowerCheck);
                Action<int, int> run = (from, to) =>
                {
                    var cpu = new X86Cpu { Bus = bus, ExitSegment = cs, ExitOffset = to + 0x80000 - (cs << 4) };
                    cpu.Load(0xE000, 0, built.Skip(0x60000).Take(0x10000).ToArray());
                    cpu.Load(0xF000, 0, built.Skip(0x70000).Take(0x10000).ToArray());
                    cpu.S[X86Cpu.CS] = cpu.S[X86Cpu.SS] = cs;
                    cpu.Ip = (uint)(from + 0x80000 - (cs << 4));
                    for (int n = 0; n < 200000 && !cpu.Exited; n++) cpu.Step();
                    if (!cpu.Exited) throw new Exception("Boot code did not leave the hook");
                };
                run(first.Offset, first.Next);
                Check(bus.Pci[Timing] >> 28 == (twoT ? 2u : 1u), "Command Rate step runs first");
                bus.Pci[Drive] = 0x44AA11AAu;   // what the 200 MHz table writes in between
                run(end.Offset, end.Offset + 7 + BitConverter.ToInt16(end.Original, 5));
                Check(bus.Pci[Drive] == 0x44AA1155u && bus.Pci[Timing] >> 28 == 1u,
                    (twoT ? "2T" : "1T") + " keeps a drive strength and tDOE set in Setup");
            }
        }
        image.SetEarlyWrites(new NftField[0]);
        image.SetCommandRateHook(false);
        Check(image.Build(null).SequenceEqual(AwardBios.Load(WithCpcOff(stock)).Build(null)), "NF7 end of memory init hook removes cleanly");
    }

    static void TestEarlyWrites(byte[] stock, string path)
    {
        stock = WithCpcOff(stock);
        var image = AwardBios.Load(stock);
        var original = image.SystemModule.GetData();
        var sys = (byte[])original.Clone();
        UpperCmos.Apply(sys);
        image.ReplaceModule(image.SystemModule, sys, null);
        image.SetCommandRateHook(true);
        var baseline = image.Build(null);
        var table = NftRom.Parse(File.ReadAllBytes(path));
        var field = table.Fields.First();
        field.Early = true;
        field.CmosIndex = (byte)UpperCmos.Detect(sys).First;
        var rom = table.Build();
        image.InsertLegacyRom(rom, "NFT.ROM");
        image.SetEarlyWrites(table.EarlyFields);
        var hooked = image.Build(null);
        image = AwardBios.Load(hooked);
        void Reject(Action change, string reason)
        {
            try { change(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains(reason))
            {
                Check(!image.IsModified && image.Build(null).SequenceEqual(hooked), "NF7 early writes reject " + reason + " change atomically");
                return;
            }
            throw new Exception("Allowed incompatible " + reason + " change");
        }
        Reject(() => image.ReplaceModule(image.SystemModule, original, null), "upper CMOS");
        var shorter = (byte[])original.Clone();
        UpperCmos.Apply(shorter, new[] { 0xD0 });
        Reject(() => image.ReplaceModule(image.SystemModule, shorter, null), "upper CMOS");
        var lan = image.Modules.Single(m => m.Name == "NVPXES.NIC").GetData();
        Reject(() => image.InsertLegacyRom(lan, "legacy.rom"), "NFT ROM");
        var bypass = AwardBios.Load(hooked);
        bypass.SystemModule.SetData(original);
        try
        {
            bypass.Build(null);
            throw new Exception("Saved early writes with upper CMOS disabled");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("upper CMOS"))
        {
            Check(true, "NF7 build catches incompatible direct system edits");
        }
        image.ReplaceModule(image.SystemModule, sys, null);
        image.InsertLegacyRom(rom, "NFT.ROM");
        image = AwardBios.Load(image.Build(null));
        Check(image.EarlyHookInfo.State == EarlyHook.HookState.Applied &&
            image.EarlyHookInfo.Fields.Single().CmosIndex == field.CmosIndex, "NF7 compatible edits preserve early writes");
        image.RemoveModule(image.FindLegacyRomModule());
        var cleaned = image.Build(null);
        // Reordering applies only to physical ISA ROMs. Materialize the fallback first.
        var multi = AwardBios.Load(hooked);
        multi.LateWritesAsOptionRom = true;
        var physical = multi.Build(null);
        multi = AwardBios.Load(physical);
        multi.LateWritesAsOptionRom = true;
        var second = multi.InstallIsa(multi.FreeIsaSlot, rom, "SECOND.BIN");
        var proposed = NftRom.Parse(rom);
        proposed.Fields.First().Early = true;
        var before = multi.Build(null);
        try
        {
            multi.SyncEarlyWrites(proposed, sys);
            throw new Exception("Allowed an early conflict with another ISA slot");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("overlap"))
        {
            Check(multi.Build(null).SequenceEqual(before), "early conflict with secondary NFT rejected atomically");
        }
        multi.MoveIsa(second, -1);
        var reordered = AwardBios.Load(multi.Build(null));
        reordered.RemoveModule(reordered.FindLegacyRomModule());
        Check(reordered.EarlyHookInfo.State == EarlyHook.HookState.Applied, "first NFT after reordering does not own early hook");
        multi.MoveIsa(second, 1);
        multi.RemoveModule(second);
        Check(multi.EarlyHookInfo.State == EarlyHook.HookState.Applied && multi.Build(null).SequenceEqual(physical),
            "removing reordered secondary NFT preserves early writes");
        image = AwardBios.Load(cleaned);
        Check(image.FindLegacyRomModule() == null && image.EarlyHookInfo.State != EarlyHook.HookState.Applied &&
            image.CommandRateHookInfo.State == CommandRateHook.HookState.Applied && cleaned.SequenceEqual(baseline),
            "NF7 NFT removal clears early writes and preserves Command Rate byte-for-byte");
        image = AwardBios.Load(stock);
        table = NftRom.Parse(File.ReadAllBytes(path));
        table.Fields.First().Early = true;
        image.InsertLegacyRom(table.Build(), "NFT.ROM");
        image.SetEarlyWrites(table.EarlyFields);
        image = AwardBios.Load(image.Build(null));
        var compatible = AwardBios.Load(image.Build(null));
        compatible.ReplaceModule(compatible.SystemModule, original, null);
        Check(AwardBios.Load(compatible.Build(null)).EarlyHookInfo.State == EarlyHook.HookState.Applied,
            "NF7 lower CMOS early writes allow system replacement without upper bank");
        image.RemoveModule(image.FindLegacyRomModule());
        // The late hook recompressed the system BIOS once; taking it off restores its contents, not Award's packing
        Check(SameContent(image.Build(null), stock), "NF7 lower CMOS early writes round trip to stock contents");
    }

    static void TestOptionRoms(byte[] stock)
    {
        var image = AwardBios.Load(stock);
        var modules = image.Modules.Where(m => m.Kind == ModuleKind.PciRom).ToList();
        Check(modules.Count == 2, "NF7 LAN and SATA option ROMs");
        foreach (var m in modules)
        {
            var data = m.GetData();
            var info = OptionRom.Parse(data);
            Check(info.IsPci && info.DeclaredSize <= data.Length, m.Name + " complete PCI image");
            void Reject(Action action, string reason = "Truncated")
            {
                try { action(); }
                catch (InvalidOperationException e) when (e.Message.Contains(reason)) { return; }
                throw new Exception("Expected " + reason + " rejection for " + m.Name);
            }
            int pcir = BitConverter.ToUInt16(data, 0x18);
            foreach (int field in new[] { 0, 0x0A, 0x10, 0x14 })
            {
                var invalid = (byte[])data.Clone();
                invalid[pcir + field] = (byte)(field == 0x14 ? 3 : 0);
                // Preserve both sums so that the rejection depends on PCI validation.
                invalid[info.DeclaredSize - 1] = unchecked((byte)(invalid[info.DeclaredSize - 1] +
                    data[pcir + field] - invalid[pcir + field]));
                string reason = field == 0x14 ? "code type 03h" : "PCIR";
                Reject(() => image.ReplaceModule(m, invalid, "bad.rom"), reason);
                Reject(() => image.AddPciRom(invalid, "bad.rom", info), reason);
                Reject(() => OptionRom.WithIds(invalid, 1, 2), reason);
                if (field == 0 && m.Name == "NVPXES.NIC")
                {
                    var legacy = AwardBios.Load(stock);
                    legacy.InsertLegacyRom(invalid, "legacy.rom");
                    Check(AwardBios.Load(legacy.Build(null)).FindLegacyRomModule().GetData().SequenceEqual(invalid),
                        "NF7 legacy slot still supports signed ROMs without PCIR");
                }
                if (field == 0x14)
                {
                    Reject(() => image.InsertLegacyRom(invalid, "bad.rom"), reason);
                    Reject(() => OptionRom.FixChecksum(invalid), reason);
                }
                Check(!image.IsModified && m.GetData().SequenceEqual(data),
                    m.Name + " rejects invalid PCIR field +" + field.ToString("X2") + " without mutation");
            }
            foreach (var size in new[] { 512, info.DeclaredSize - 1 })
            {
                var cut = data.Take(size).ToArray();
                Reject(() => OptionRom.FixChecksum(cut));
                Reject(() => OptionRom.WithIds(cut, 1, 2));
                Reject(() => image.ReplaceModule(m, cut, null));
                Reject(() => image.AddPciRom(cut, "bad.rom", OptionRom.Parse(cut)));
                Reject(() => image.InsertLegacyRom(cut, "bad.rom"));
            }
            var shortHeader = data.Take(512).ToArray();
            shortHeader[2] = 1;
            Reject(() => OptionRom.FixChecksum(shortHeader));
            Check(!image.IsModified && image.Build(null).SequenceEqual(stock), m.Name + " rejected without mutation");
            bool sata = m.Name == "4250.bin";
            Check(info.ChecksumOk && info.ChecksumSize == data.Length &&
                info.DeclaredChecksumOk == !sata && OptionRom.FixChecksum(data).SequenceEqual(data),
                m.Name + " original checksum scope and byte-identical repair");
            var damaged = (byte[])data.Clone();
            damaged[info.ChecksumSize - 1] ^= 1;
            var repaired = OptionRom.FixChecksum(damaged);
            Check(!OptionRom.Parse(damaged).ChecksumOk && repaired.SequenceEqual(data),
                m.Name + " repairs only the checksum byte");
            if (!sata) continue;

            Check(info.DeclaredSize == 0xA800 && info.PciImageSize == 0xA800 && data.Length == 0xC000 &&
                (data.Take(info.DeclaredSize).Sum(x => (int)x) & 255) == 0x82 &&
                (data.Sum(x => (int)x) & 255) == 0, "NF7 SATA declared and full sums");
            var bound = OptionRom.WithIds(data, 0x10DE, 0x0066);
            Check(OptionRom.Parse(bound).ChecksumOk && (bound.Sum(x => (int)x) & 255) == 0 &&
                OptionRom.WithIds(bound, info.VendorId, info.DeviceId).SequenceEqual(data),
                "SATA rebinding preserves full checksum and reverses exactly");
            var copy = AwardBios.Load(stock);
            copy.ReplaceModule(copy.Modules.Single(x => x.Name == m.Name), repaired, null);
            Check(AwardBios.Load(copy.Build(null)).Modules.Single(x => x.Name == m.Name).GetData().SequenceEqual(data),
                "NF7 SATA reimport preserves the complete stock module");
            var unrelated = (byte[])data.Clone();
            unrelated[6]++;
            unrelated[unrelated.Length - 1]--;
            Check(!OptionRom.Parse(unrelated).ChecksumOk &&
                OptionRom.FixChecksum(unrelated).Skip(info.DeclaredSize).SequenceEqual(unrelated.Skip(info.DeclaredSize)),
                "a zero full sum alone cannot override declared checksum coverage");
        }
    }

    static void TestPlop(byte[] stock, string folder)
    {
        var template = PlopRom.ReadTemplate(PlopRom.FindSource(folder));
        var payload = File.ReadAllBytes(PlopRom.FindPayloads(folder).First());
        var nf = AwardBios.Load(stock);
        Func<AwardModule> language = () => nf.Modules.Single(m => m.TypeId == 0x4029);
        Func<AwardModule> installed = () => nf.Modules.Single(m => m.Kind == ModuleKind.PciRom && PlopRom.IsPlop(m.GetData()));
        var labels = language().GetData();
        var usb = PlopRom.Build(template, payload, new PlopRom.RomOptions { VendorId = 0x10DE, DeviceId = 0x0068 });
        var lan = PlopRom.Build(template, payload, new PlopRom.RomOptions { VendorId = 0x10DE, DeviceId = 0x0066 });
        var pxe = nf.FindMatchingPciModule(OptionRom.Parse(lan)).GetData();
        PlopRom.Install(nf, null, null, usb, language(), true, true);
        nf = AwardBios.Load(nf.Build(null));
        Check(installed().GetData().SequenceEqual(usb) && language().GetData().SequenceEqual(labels) &&
            nf.FindMatchingPciModule(OptionRom.Parse(lan)).GetData().SequenceEqual(pxe) &&
            !PlopRom.IsLanTarget(0x10DE, 0x0068, installed().GetData()), "NF7 USB Plop keeps PXE and LAN labels");
        PlopRom.Install(nf, installed(), nf.FindMatchingPciModule(OptionRom.Parse(lan)), lan, language(), true, true);
        nf = AwardBios.Load(nf.Build(null));
        int width;
        Check(installed().GetData().SequenceEqual(lan) && PlopRom.FindLanRomItem(language().GetData(), true).Count > 0 &&
            PlopRom.FindBootLabel(language().GetData(), PlopRom.PlopLabel, out width) >= 0, "NF7 Plop moves onto occupied LAN slot once");
        PlopRom.Install(nf, installed(), null, usb, language(), true, true);
        nf = AwardBios.Load(nf.Build(null));
        Check(installed().GetData().SequenceEqual(usb) && language().GetData().SequenceEqual(labels),
            "NF7 Plop moves to free USB slot once and restores LAN labels");
        foreach (bool compressed in new[] { false, true })
        {
            var options = new PlopRom.RomOptions { Compress = compressed, VendorId = 0x10DE, DeviceId = 0x0066 };
            byte[] expected = PlopRom.Build(template, payload, options);
            var image = AwardBios.Load(stock);
            byte[] current = payload;
            for (int k = 0; k < 3; k++)
            {
                var rom = PlopRom.Build(template, current, options);
                var target = image.FindMatchingPciModule(OptionRom.Parse(rom));
                image.ReplaceModule(target, rom, "plpbt.rom");
                image = AwardBios.Load(image.Build(null));
                var saved = image.Modules.Single(m => m.Name == "plpbt.rom").GetData();
                var read = PlopRom.Inspect(saved, template);
                Check(saved.SequenceEqual(expected) && OptionRom.Parse(saved).ChecksumOk &&
                    read.Compressed == compressed && read.Payload.SequenceEqual(payload),
                    "NF7 Plop rebuild " + (k + 1) + " identical (compressed=" + compressed + ")");
                current = read.Payload;
            }
            options.DeviceId = 0x0068;
            var rebound = OptionRom.WithIds(expected, options.VendorId, options.DeviceId);
            Check(rebound.SequenceEqual(PlopRom.Build(template, payload, options)) &&
                PlopRom.Inspect(rebound, template).Payload.SequenceEqual(payload),
                "Plop PCI rebind preserves payload and padding (compressed=" + compressed + ")");
            var damaged = (byte[])expected.Clone();
            damaged[13] ^= 1;
            Check(OptionRom.FixChecksum(damaged).SequenceEqual(expected), "Plop repair uses header checksum");
        }
        var raw = new PlopRom.RomOptions { Compress = false };
        var aligned = new byte[0xC000 - template.Header.Length];
        payload.CopyTo(aligned, 0);
        aligned[payload.Length] = 1;
        var exact = PlopRom.Build(template, aligned, raw);
        Check(exact.Length == 0xC000 && PlopRom.Inspect(exact, template).Payload.SequenceEqual(aligned),
            "aligned Plop payload without a recognised trailer keeps all bytes");
    }

    static void TestLiveEdits(byte[] baseline)
    {
        foreach (bool inline in new[] { false, true })
        {
            var image = AwardBios.Load(baseline);
            var lm = image.Modules.Single(m => m.TypeId == 0x4029);
            var sys = image.SystemModule.GetData();
            var lang = lm.GetData();
            var ext = image.Modules.Single(m => m.TypeId == 0x407F).GetData();
            var rom = NftRom.Parse(image.FindLegacyRomModule().GetData());
            var setup = AwardSetup.Parse(sys, lang);
            var item = setup.Items.Single(i => i.Name.Trim() == "tRFC");
            var neighbour = setup.Items.Single(i => i.Name.Trim() == "tREF");
            var lines = LiveValues.Suggest(sys, lang, rom).Where(l => l.After == item.Offset || l.After == neighbour.Offset).ToList();
            Check(lines.Count == 2, "two NF7 live fields");
            Check(lines.Single(l=>l.After==neighbour.Offset).Placeholder=="????", "four-digit native tREF preview");
            lines[0].Inline = inline;
            lines[1].Inline = !inline;
            var parent = setup.Items.Single(i => i.Name.Trim() == "tRC");
            var link = new ItemLink { Parent = parent.Offset, Kind = LinkKind.DisableWhenEqual, Value = 0 };
            link.Children.Add(neighbour.Offset);
            LiveValues.Apply(sys, ref lang, ext, item.Page, lines, new[] { link });
            var screen=SetupScreen.Load(sys,lang,ext);
            var installed=LiveValues.Detect(sys,lang,ext);
            int index=installed.Lines.FindIndex(l=>l.Label=="Current tREF");
            Check(index>=0 && screen.CurrentReadings[installed.Records[index]]=="????",
                "native tREF survives inline and separate preview");
            var initial = (byte[])sys.Clone();
            var field = rom.FindField(item.CmosIndex, item.CmosMask);
            field.Actions[0].PciAddress += 4;
            field.Actions[0].WriteMask = 0x0000FF00;
            LiveValues.Synchronize(initial, sys, ref lang, ext, rom);
            LiveValues.Info SaveAndRead()
            {
                image.ReplaceModule(image.SystemModule, sys, null);
                image.ReplaceModule(lm, lang, null);
                image.InsertLegacyRom(rom.Build(), "TABLE.BIN");
                var reload = AwardBios.Load(image.Build(null));
                return LiveValues.Detect(reload.SystemModule.GetData(), reload.Modules.Single(m => m.TypeId == 0x4029).GetData(), ext);
            }
            var edited = SaveAndRead();
            var display = edited.Lines.Single(l => l.Label == "Current tRFC");
            Check(display.Inline == inline && display.PciAddress == field.Actions[0].PciAddress &&
                display.Shift == 8 && display.Mask == 255 && display.Hex, "live address, mask and format updated (inline=" + inline + ")");
            var before = (byte[])sys.Clone();
            TweaksMenu.DeleteItem(sys, item.Offset);
            rom.RemoveField(item.CmosIndex, item.CmosMask);
            LiveValues.Synchronize(before, sys, ref lang, ext, rom);
            var left = SaveAndRead();
            Check(left.Lines.Count == 1 && left.Lines[0].Label == "Current tREF" &&
                left.Lines[0].After == neighbour.Offset - SetupItem.RecordSize, "deletion keeps neighbouring display (inline=" + inline + ")");
            Check(left.Links.Single().Parent == parent.Offset &&
                left.Links.Single().Children.Single() == neighbour.Offset - SetupItem.RecordSize, "link follows relocated child");
            before = (byte[])sys.Clone();
            rom.RemoveField(neighbour.CmosIndex, neighbour.CmosMask);
            LiveValues.Synchronize(before, sys, ref lang, ext, rom);
            var last = SaveAndRead();
            Check(last.Lines.Count == 0 && last.Links.Count == 1, "last write removed, unrelated link kept");
            LiveValues.SetLinks(sys, ref lang, ext, new ItemLink[0]);
            Check(SaveAndRead().Block < 0, "last link removed, no stale live block");
        }
    }

    static void TestCodec()
    {
        var random = new Random(17);
        foreach (int size in new[] { 1, 2, 31, 4096, 65537 })
        {
            var data = new byte[size];
            random.NextBytes(data);
            byte[] packed = Lh5.Encode(data);
            Check(Lh5.Decode(packed, size).SequenceEqual(data), "LH5 round trip " + size);
            foreach (int length in new[] { 0, packed.Length - 1 })
            {
                bool rejected = false;
                try { Lh5.Decode(packed, 0, length, size); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "LH5 refuses truncated slice of length " + length);
            }
        }
        var a = AwardModule.Create("ROMSIP.bin", 0x4012, 0, new byte[512]);
        var b = AwardModule.Create("romsip.bin", 0x4013, 0, new byte[512]);
        var exportNames = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ROMSIP.bin" };
        string pathA = BiosModule.BatchExportPath(a.ExtractionName(), 0, exportNames);
        string pathB = BiosModule.BatchExportPath(b.ExtractionName(), 1, exportNames);
        Check(System.IO.Path.GetFileName(pathA) == "ROMSIP.bin" && pathA != "ROMSIP.bin" &&
            System.IO.Path.GetFileName(pathB) == "romsip.bin" && !String.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase),
            "Award bulk exports distinguish case variants and auxiliary files");
    }

    // Parts as AMI's own tools write them: for a compressed one the slot and compressed size
    // include the two size fields, so a full slot ends right where the next record starts.
    static void TestAmiCompressed()
    {
        var b = Enumerable.Repeat((byte)0xFF, 0x20000).ToArray();
        const int abc = 0xFF02;
        var data = new[] { 600, 1000, 1500 }.Select((n, k) => Enumerable.Range(0, n).Select(i => (byte)(i * i / (k + 5))).ToArray()).ToArray();
        var headers = new int[3];
        int end = 0xFF00;
        for (int k = 0; k < 3; k++)
        {
            var packed = Lh5.Encode(data[k]);
            int slot = (packed.Length + 8 + 3) & ~3;
            headers[k] = (end - 12 - slot) & ~7;
            int h = headers[k];
            for (int i = h - 8; i < h + 12 + slot; i++) b[i] = 0;
            AmiModule.WriteUInt32(b, h - 8, (uint)slot);
            AmiModule.WriteUInt16(b, h + 4, slot);
            b[h + 6] = 0x22;
            AmiModule.WriteUInt32(b, h + 12, (uint)packed.Length + 8);
            AmiModule.WriteUInt32(b, h + 16, (uint)data[k].Length);
            packed.CopyTo(b, h + 20);
            end = h - 8;
        }
        for (int k = 0; k < 3; k++)
        {
            int h = headers[k], next = k < 2 ? headers[k + 1] + 0xE0000 : -1;
            AmiModule.WriteUInt16(b, h, next < 0 ? 0xFFFF : next & 15);
            AmiModule.WriteUInt16(b, h + 2, next < 0 ? 0xFFFF : next >> 4);
            int slot = BitConverter.ToInt32(b, h - 8);
            AmiModule.WriteUInt32(b, h - 4, 0u - AmiBios.DwordSum(b, h - 8, 20 + slot));
        }
        Encoding.ASCII.GetBytes("AMIBIOSC").CopyTo(b, abc);
        AmiModule.WriteUInt16(b, abc + 12, (65536 - end) / 8);
        AmiModule.WriteUInt32(b, abc + 14, 0);
        AmiModule.WriteUInt16(b, abc + 18, headers[0] & 15);
        AmiModule.WriteUInt16(b, abc + 20, (headers[0] + 0xE0000) >> 4);
        AmiModule.WriteUInt32(b, abc + 14, 0u - AmiBios.DwordSum(b, end, 65536 - end));

        var ami = AmiBios.Load(b);
        Check(ami.CanSave && ami.Modules.Select((m, k) => m.GetData().SequenceEqual(data[k])).All(x => x), "AMI compressed parts read");
        Check(ami.Build(null).SequenceEqual(b), "AMI unchanged compressed parts");
        for (int k = 0; k < 3; k++)
        {
            ami = AmiBios.Load(b);
            ami.ReplaceModule(ami.Modules[k], data[k], null);
            Check(ami.Build(null).SequenceEqual(b), "AMI compressed part " + k + " rebuilt like the original");

            ami = AmiBios.Load(b);
            var longer = data[k].Concat(data[0]).ToArray();
            ami.ReplaceModule(ami.Modules[k], longer, null);
            var result = ami.Build(null);
            var saved = AmiBios.Load(result);
            Check(saved.AreaChecksumOk && saved.Modules[k].GetData().SequenceEqual(longer) && saved.Modules.All(m =>
                AmiBios.DwordSum(result, m.HeaderOffset - 8, 20 + BitConverter.ToInt32(result, m.HeaderOffset - 8)) == 0),
                "AMI grown compressed part " + k);
        }
        ami = AmiBios.Load(b);
        ami.RemoveModule(ami.Modules[1]);
        Check(AmiBios.Load(ami.Build(null)).Modules.Count == 2, "AMI compressed part removed");
    }

    /// <summary>A small AMI setup: a menu bar with two pages, one item of each kind, a dependency and a command.</summary>
    static void TestAmiSetup()
    {
        var texts = new[] { "BIOS SETUP UTILITY", "Main", "Exit", "Clock", "Clock\rhelp", "Auto", "Manual", "Speed", "Time", "Date", "Password", "Leave", "More", "Sub page" };
        var language = new System.Collections.Generic.List<byte>(Encoding.ASCII.GetBytes("GNALSU").Concat(new byte[18]));
        int at = texts.Length * 2;
        foreach (var t in texts) { language.Add((byte)at); language.Add((byte)(at >> 8)); at += t.Length + 1; }
        foreach (var t in texts) language.AddRange(Encoding.ASCII.GetBytes(t + "\0"));

        const int start = 0x10, items = start + 12;
        var code = new byte[0x200];
        int p = items;
        Action<int[]> bytes = list => { foreach (int v in list) code[p++] = (byte)v; };
        Action<int> word = v => { code[p++] = (byte)v; code[p++] = (byte)(v >> 8); };
        bytes(new[] { 1 }); word(3); word(0x2000 | 0x52 * 8 + 4); bytes(new[] { 0x81, 2 }); word(4); bytes(new[] { 3 }); word(5); word(0xFFFF); word(6);
        int speed = p;
        bytes(new[] { 6 }); word(7); word(0x8000 | 0x80 * 8); bytes(new[] { 0xB0 }); word(100); word(300); bytes(new[] { 3 }); word(4); word(0x1234); word(items); bytes(new[] { 0x80 });
        int time = p;
        bytes(new[] { 3 }); word(8); word(0x8000); word(0x8010); word(0x8020); bytes(new[] { 0 });
        int date = p;
        bytes(new[] { 2 }); word(9); word(0x8038); word(0x8040); word(0x8048); word(0x83F8); bytes(new[] { 0 });
        int password = p;
        bytes(new[] { 4 }); word(10); word(0x1234); bytes(new[] { 0x80 }); word(4);
        int listed = p;
        bytes(new[] { 1 }); word(12); word(0x0000 | 0x60 * 8); bytes(new[] { 0xC0, 0 }); word(4); word(0x1234);
        bytes(new[] { 0 });
        int bar = p, main = bar + 17;
        bytes(new[] { 0x42 }); word(1); bytes(new[] { 1 }); word(main); word(1);
        int exitLink = p + 4;
        bytes(new[] { 0x42 }); word(2); bytes(new[] { 1 }); word(0); word(1);
        bytes(new[] { 0 });
        Action<int> title = t => { bytes(new[] { 0x44, 1 }); word(0); bytes(new[] { 0x44, 0 }); word(t); };
        title(1); bytes(new[] { 0x43, 1 });
        foreach (int i in new[] { items, speed, time, date }) { bytes(new[] { 0x41 }); word(i); }
        bytes(new[] { 0x45, 0 }); word(7); word(0x1234); bytes(new[] { 0x42 }); word(12); bytes(new[] { 1 });
        int subLink = p;
        word(0); word(0xA3); word(4); word(0x1234); bytes(new[] { 0 });
        int exit = p;
        title(2);
        bytes(new[] { 0x42 }); word(11); bytes(new[] { 6 }); word(1); bytes(new[] { 0xA6, 0 }); word(4); word(0x1234); word(0x4400); // F10
        bytes(new[] { 0x41 }); word(password);
        bytes(new[] { 0x42 }); word(11); bytes(new[] { 6 }); word(1); bytes(new[] { 0xA2, 0 }); word(4); word(0x1234); // no key, end of page
        bytes(new[] { 0 });
        int sub = p;
        title(13); bytes(new[] { 0x41 }); word(listed); bytes(new[] { 0 });
        code[exitLink] = (byte)exit; code[exitLink + 1] = (byte)(exit >> 8);
        code[subLink] = (byte)sub; code[subLink + 1] = (byte)(sub >> 8);
        p = start;
        bytes(new[] { '$', 'M', 'P', 'T', ' ', 6 }.Select(c => (int)c).ToArray()); word(items); word(bar);

        // two sections, the first without data
        var names = new[] { "EMPTY", "SETSVR_CSEG" };
        var slab = new System.Collections.Generic.List<byte>();
        slab.AddRange(new byte[] { 2, 0, 0x40, 0 });
        slab.AddRange(BitConverter.GetBytes(0)); slab.AddRange(BitConverter.GetBytes(0x100));
        slab.AddRange(BitConverter.GetBytes(0)); slab.AddRange(BitConverter.GetBytes(0x80000000u | (uint)code.Length));
        for (int i = 0; i < 2; i++) { slab.Add((byte)(4 + 8 * i)); slab.Add(0); slab.AddRange(Encoding.ASCII.GetBytes(names[i] + "\0")); slab.Add(1); }
        slab.AddRange(new byte[0x40 - slab.Count]);
        slab.AddRange(code);

        var setup = AmiSetup.Parse(slab.ToArray(), language.ToArray());
        Check(setup.Items.Count == 6 && setup.Pages.Count == 3 && setup.Tabs.Select(t => t.Title).SequenceEqual(new[] { "Main", "Exit" }), "AMI setup items and pages");
        var clock = setup.Items[0];
        Check(clock.Help == "Clock\nhelp" && clock.Options.SequenceEqual(new[] { "Auto", "(not used)", "Manual" }) && clock.CmosText == "52h / 30h", "AMI setup list item");
        Check(setup.Items[1].DependsOn == clock && setup.Items[1].Min == 100 && setup.Items[1].Max == 300 && setup.Items[1].Fields.Single().Key == 0x400, "AMI setup number item");
        Check(setup.Items[3].CmosBytes().Select(c => c.Key).SequenceEqual(new[] { 7, 8, 9, 0x7F }) && setup.Items[4].Fields.Count == 0, "AMI setup date and password");
        Check(setup.Items[5].OptionsFromCode && setup.Items[5].CmosText == "60h / FFh, 61h / FFh" && setup.Items[5].Pages.Single().Title == "Sub page", "AMI setup item with options from code");
        Check(setup.Pages[1].Lines.Count(l => l.Kind == AmiLineKind.Command) == 2 && setup.Pages[1].Lines.Count == 3, "AMI setup commands with and without a key");
        Check(setup.MapSize == 0x100 && setup.MaskOf(0x52, CmosBitState.Free) == 0xCF && setup.UsedMask(0x80) == 0xFF && setup.UsedMask(0) == 0 && setup.MapItems.All(i => i.Ami != null), "AMI CMOS map");
        Check(setup.ExportText().Contains("Clock [30h, Main]"), "AMI CMOS map text");
        for (int cut = 0; cut < slab.Count; cut += 7)
        {
            bool refused = false;
            try { AmiSetup.Parse(slab.Take(cut).ToArray(), language.ToArray()); }
            catch (FormatException) { refused = true; }
            if (!refused) throw new Exception("AMI setup cut at " + cut + " accepted");
        }
        Check(true, "AMI setup cut short is refused");

        // texts: the boot texts (here the first two) end where the third starts
        language[8] = 0x18;
        language[0x14] = language[0x18 + 4]; language[0x15] = language[0x18 + 5];
        setup = AmiSetup.Parse(slab.ToArray(), language.ToArray());
        clock = setup.Items[0];
        var line = setup.Pages[0].Lines.Single(l => l.Item == clock);
        var edit = setup.EditTexts(line, "Clocks", "Clock\nhelp", new[] { "Auto", "Speed", "" });
        var after = AmiSetup.Parse(edit.Slab, edit.Language);
        Check(edit.Changes.Count == 3 && after.Items[0].Name == "Clocks" && after.Items[0].Help == clock.Help &&
            after.Items[0].Options.SequenceEqual(new[] { "Auto", "Speed", AmiSetup.HiddenOption }), "AMI setup texts changed");
        Func<byte[], int, int> at2 = (d, o) => d[o] | d[o + 1] << 8;
        Check(at2(edit.Language, 0x14) == at2(edit.Language, 0x18 + 4) && edit.Language.Length == language.Count + 2 + 7, "AMI language part extended, boot texts keep their end");
        Check(after.Items.Skip(1).Select(i => i.Name).SequenceEqual(setup.Items.Skip(1).Select(i => i.Name)) &&
            after.Items[1].Help == clock.Help, "AMI setup texts of other items kept");
        edit = after.EditTexts(after.Pages[0].Lines.Single(l => l.Item == after.Items[0]), null, "Help", new[] { "Auto", "", "Manual" });
        after = AmiSetup.Parse(edit.Slab, edit.Language);
        Check(after.Items[0].Help == "Help" && after.Items[1].Help == clock.Help && after.Items[0].Options.SequenceEqual(clock.Options), "AMI setup texts changed again");
        var more = setup.Pages[0].Lines.Single(l => l.Kind == AmiLineKind.Page);
        edit = setup.EditTexts(more, "Less", null, null);
        after = AmiSetup.Parse(edit.Slab, edit.Language);
        Check(after.Pages[0].Lines.Single(l => l.Kind == AmiLineKind.Page).Text == "Less" && after.Items[5].Name == "More", "AMI submenu label changed, the item with the same text kept");
        Check(setup.EditTexts(line, "Clock", clock.Help, clock.Options).Changes.Count == 0, "AMI setup texts unchanged");
        Action<string, Action> refuse = (what, act) =>
        {
            bool refused = false;
            try { act(); } catch (InvalidOperationException) { refused = true; }
            Check(refused, "AMI setup refuses " + what);
        };
        refuse("an empty label", () => setup.EditTexts(line, " ", null, null));
        refuse("a label that is too long", () => setup.EditTexts(line, new string('x', 60), null, null));
        refuse("a character it can't show", () => setup.EditTexts(line, "Cl\u00F6ck", null, null));
        refuse("hiding every option", () => setup.EditTexts(line, null, null, new[] { "", "", "" }));
        refuse("another number of options", () => setup.EditTexts(line, null, null, new[] { "Auto" }));
        refuse("a label drawn by code", () => setup.EditTexts(setup.Pages[0].Lines.Single(l => l.Kind == AmiLineKind.Info), "x", null, null));
        TestAmiLayout(code, language.ToArray(), refuse);
    }

    /// <summary>An AMI SLAB part of named sections, all with data.</summary>
    static byte[] AmiSlab(params System.Collections.Generic.KeyValuePair<string, byte[]>[] sections)
    {
        var slab = new System.Collections.Generic.List<byte> { (byte)sections.Length, 0, 0x80, 0 };
        foreach (var s in sections) { slab.AddRange(new byte[4]); slab.AddRange(BitConverter.GetBytes(0x80000000u | (uint)s.Value.Length)); }
        for (int i = 0; i < sections.Length; i++) { slab.Add((byte)(4 + 8 * i)); slab.Add(0); slab.AddRange(Encoding.ASCII.GetBytes(sections[i].Key + "\0")); slab.Add(1); }
        slab.AddRange(new byte[0x80 - slab.Count]);
        foreach (var s in sections) slab.AddRange(s.Value);
        return slab.ToArray();
    }

    static void TestAmiLayout(byte[] code, byte[] language, Action<string, Action> refuse)
    {
        // defaults: CMOS 10h to 8Fh, counted up to 85h; 53h outside the checksum, a password field of 6 bytes at 37h
        const int last = 0x8F, counted = 0x85;
        var run = new System.Collections.Generic.List<byte>(new byte[5]);
        Action<System.Collections.Generic.List<byte>, int> word = (list, v) => { list.Add((byte)v); list.Add((byte)(v >> 8)); };
        run.AddRange(Encoding.ASCII.GetBytes("$SDS")); run.AddRange(new byte[6]);
        foreach (int v in new[] { last, 0x2E, 0x53, 0, 0x61B8, 0 }) word(run, v);
        var table = new byte[last - 0x10 + 1];
        table[0x52 - 0x10] = 0xEF; // Clock = Manual, all the bits around it set
        table[0x80 - 0x10] = 200;
        run.AddRange(table);
        foreach (int v in new[] { last, counted, last }) word(run, v);
        var post = new System.Collections.Generic.List<byte>(Encoding.ASCII.GetBytes("xx$SDSPOST"));
        word(post, 0x88); post.Add(0xD8);
        table[0x52 - 0x10] = 0; table[0x80 - 0x10] = 150;
        post.AddRange(table); post.AddRange(new byte[8]);
        code = (byte[])code.Clone();
        int password = AmiSetup.Parse(AmiSlab(new System.Collections.Generic.KeyValuePair<string, byte[]>("SETSVR_CSEG", code)), language).Items[4].Offset;
        code[password + 3] = 0xB8; code[password + 4] = 0x61;
        var slab = AmiSlab(new System.Collections.Generic.KeyValuePair<string, byte[]>("RUN_CSEG", run.ToArray()),
            new System.Collections.Generic.KeyValuePair<string, byte[]>("POST_CSEG", post.ToArray()),
            new System.Collections.Generic.KeyValuePair<string, byte[]>("SETSVR_CSEG", code));
        var setup = AmiSetup.Parse(slab, language);
        AmiSetup after = null;
        Func<AmiSetupEdit, AmiSetup> read = e => after = AmiSetup.Parse(e.Slab, e.Language);
        Func<AmiSetup, int, string> show = (s, page) => string.Join(",", s.Pages[page].Lines.Select(AmiSetup.LineName));
        var clock = setup.Items[0];
        var speed = setup.Items[1];
        Check(setup.DefaultsProblem == null && clock.OptimalDefault == 0 && clock.FailSafeDefault == 2 && speed.OptimalDefault == 150 && speed.FailSafeDefault == 200, "AMI defaults read");
        Check(setup.UsedMask(0x37) == 0xFF && setup.UsedMask(0x3C) == 0xFF && setup.MaskOf(0x53, CmosBitState.Reserved) == 0xFF && setup.MaskOf(0x3E, CmosBitState.Reserved) == 0xFF, "AMI password and checksum bytes reserved");
        var edit = setup.SetDefaults(clock, 2, 0);
        Check(read(edit).Items[0].OptimalDefault == 2 && after.Items[0].FailSafeDefault == 0 && edit.Slab.Zip(slab, (x, y) => x == y ? 0 : 1).Sum() == 2, "AMI defaults changed, only two bytes differ");
        refuse("the default of a hidden option", () => setup.SetDefaults(clock, 1, null));
        refuse("a default outside the range", () => setup.SetDefaults(speed, 99, null));
        Check(AmiSetup.Parse(AmiSlab(new System.Collections.Generic.KeyValuePair<string, byte[]>("SETSVR_CSEG", code)), language).DefaultsProblem != null, "AMI setup without the tables of defaults still opens");

        Check(speed.DependsText == "Hidden when Clock is Auto" && setup.MaxHeading > 0, "AMI dependency read");
        string before = show(setup, 0);
        var lines = setup.Pages[0].Lines;
        Check(before == "separator,Clock,Speed,Time,Date,Speed,More", "AMI page lines");
        read(setup.MoveLines(setup.Pages[0], new[] { lines[1], lines[2] }, 1));
        Check(show(after, 0) == "separator,Time,Clock,Speed,Date,Speed,More" && show(after, 1) == show(setup, 1), "AMI lines moved as a block");
        Check(setup.MoveLines(setup.Pages[0], new[] { lines[0], lines[1] }, -1).Changes.Count == 0, "AMI lines stay at the edge");
        read(setup.MoveToPage(setup.Pages[0], new[] { lines[1], lines[6] }, setup.Pages[1]));
        Check(show(after, 0) == "separator,Speed,Time,Date,Speed" && show(after, 1).EndsWith("Clock,More") && after.Pages[1].Lines.Last().Target == after.Pages[2] && show(after, 2) == show(setup, 2), "AMI lines moved to another page, links follow");
        refuse("hiding the way to a page", () => setup.TakeOff(setup.Pages[0], new[] { lines[6] }));
        refuse("cutting a page off", () => setup.MoveToPage(setup.Pages[0], new[] { lines[6] }, setup.Pages[2]));

        read(setup.TakeOff(setup.Pages[0], new[] { lines[0], lines[2], lines[3] }));
        int free = after.FreeBytes;
        var off = AmiSetup.Parse(setup.SetHidden(setup.Pages[0], new[] { lines[0], lines[1], lines[6] }, true).Slab, language);
        Check(off.Pages[0].Lines.Select(l => l.Hidden).SequenceEqual(lines.Select(l => l == lines[0] || l == lines[1] || l == lines[6])) && show(off, 0) == before &&
            off.FreeBytes == setup.FreeBytes && off.Pages[0].Lines[0].GapStyle == lines[0].GapStyle, "AMI lines switched off in their place");
        var on = off.SetHidden(off.Pages[0], off.Pages[0].Lines, false);
        Check(on.Slab.SequenceEqual(slab), "AMI lines switched on again");
        var access = AmiSetup.Parse(setup.SetAccess(setup.Pages[0], new[] { lines[1], lines[6] }, 0).Slab, language);
        Check(access.Items[0].Access == 0 && access.Pages[0].Lines[6].Access == 0 && access.Items[0].Help == clock.Help && lines[1].Access == 1, "AMI access level changed");
        // an image edited by hand: zeros where an item was
        int sectionAt;
        AmiSetup.Section(after.TakeOff(after.Pages[0], new AmiSetupLine[0]).Slab, "SETSVR_CSEG", out sectionAt);
        var wiped = after.TakeOff(after.Pages[0], new AmiSetupLine[0]);
        for (int k = 0; k < after.Items[2].Length; k++) wiped.Slab[sectionAt + after.Items[2].Offset + k] = 0;
        var gapped = AmiSetup.Parse(wiped.Slab, wiped.Language);
        Check(gapped.Items.Count == after.Items.Count - 1 && gapped.FreeBytes == free + after.Items[2].Length && show(gapped, 0) == show(after, 0), "AMI image with zeros between items");
        var tidy = gapped.InsertGap(gapped.Pages[0], null, 0);
        Check(AmiSetup.Parse(tidy.Slab, tidy.Language).FreeBytes == gapped.FreeBytes - 2, "AMI zeros between items become room");
        Check(show(after, 0) == "Clock,Date,Speed,More" && after.Items.Count == 6 && free == setup.FreeBytes + 8 && after.Items[1].Pages.Count == 0 && after.Items[1].DependsOn == after.Items[0], "AMI lines hidden, their bytes are free");
        refuse("removing an item others depend on", () => after.RemoveItems(new[] { after.Items[0] }));
        var shown = AmiSetup.Parse(after.ShowItems(new[] { after.Items[1], after.Items[2] }, after.Pages[2], after.Pages[2].Lines[0]).Slab, language);
        Check(show(shown, 2) == "More,Speed,Time", "AMI hidden items shown on another page");
        read(after.RemoveItems(new[] { after.Items[1], after.Items[2] }));
        Check(after.Items.Select(i => i.Name).SequenceEqual(new[] { "Clock", "Date", "Password", "More" }) && show(after, 0) == "Clock,Date,Speed,More" && after.FreeBytes > free + 20 && after.Pages[1].Lines.Any(l => l.Item != null && l.Item.Kind == AmiItemKind.Password), "AMI items removed");

        read(after.InsertGap(after.Pages[0], after.Pages[0].Lines[0], 0));
        read(after.InsertLabel(after.Pages[0], null, "New text"));
        Check(show(after, 0) == "Clock,blank line,Date,Speed,More,New text", "AMI blank line and label line added");
        int room = after.FreeBytes;
        read(after.SetDepends(after.Items[0], after.Items[3], new[] { 5, 1 }));
        Check(after.Items[0].DependsOn == after.Items[3] && after.Items[0].HiddenBy.SequenceEqual(new[] { 1, 5 }) && after.Items[0].Options.SequenceEqual(clock.Options) && after.FreeBytes == room - 4, "AMI dependency added");
        refuse("an item that depends on itself", () => after.SetDepends(after.Items[0], after.Items[0], new[] { 0 }));
        Check(read(after.SetDepends(after.Items[0], null, null)).Items[0].DependsOn == null && after.FreeBytes == room, "AMI dependency removed");
        refuse("a dependency of an item set up by code", () => after.SetDepends(after.Items[3], after.Items[0], new[] { 0 }));
        refuse("more lines than there is room for", () => { for (int i = 0; i < 100; i++) read(after.InsertGap(after.Pages[0], null, 0)); });
        Check(after.FreeBytes < 2 && after.Items[0].Options.SequenceEqual(clock.Options), "AMI setup room used up");
        TestAmiPages(setup, refuse);

        // the number without BIOS code behind it: its two code bytes go, the dependency moves up
        code[speed.Offset + 5] &= 0xDF;
        int codeAt = speed.Offset + 13;
        Array.Copy(code, codeAt + 2, code, codeAt, 3);
        code[codeAt + 3] = code[codeAt + 4] = 0;
        code[speed.Offset + 8] = 250; code[speed.Offset + 9] = 0;
        TestAmiChanges(AmiSetup.Parse(AmiSlab(new System.Collections.Generic.KeyValuePair<string, byte[]>("RUN_CSEG", run.ToArray()),
            new System.Collections.Generic.KeyValuePair<string, byte[]>("POST_CSEG", post.ToArray()),
            new System.Collections.Generic.KeyValuePair<string, byte[]>("SETSVR_CSEG", code)), language), refuse);
    }

    /// <summary>What an edited setting keeps, and dependencies in sets.</summary>
    static void TestAmiChanges(AmiSetup setup, Action<string, Action> refuse)
    {
        AmiSetup after = null;
        Func<AmiSetupEdit, AmiSetup> read = e => after = AmiSetup.Parse(e.Slab, e.Language);
        var clock = setup.Items[0];
        var speed = setup.Items[1];
        Check(speed.Min == 100 && speed.Max == 250 && speed.DependsOn == clock && AmiSetup.SettingProblem(speed) == null, "AMI number that can be edited");
        var setting = setup.ReadSetting(speed);
        Check(setup.ChangeSetting(speed, setting).Changes.Count == 0, "AMI number saved without a change");
        setting.Item.KeyInMax = 240;
        read(setup.ChangeSetting(speed, setting));
        Check(after.Items[1].Min == 100 && after.Items[1].Max == 240 && after.Items[1].OptimalDefault == 150 && after.Items[1].FailSafeDefault == 200 && after.Items[1].DependsOn == after.Items[0],
            "AMI number keeps its lowest value and its defaults");
        setting.Item.KeyInMax = 90;
        refuse("a highest value below the lowest one", () => setup.ChangeSetting(speed, setting));

        // defaults go with their option
        setting = setup.ReadSetting(clock);
        setting.Item.Options.Reverse();
        read(setup.ChangeSetting(clock, setting));
        Check(clock.OptimalDefault == 0 && clock.FailSafeDefault == 2 && after.Items[0].OptimalDefault == 2 && after.Items[0].FailSafeDefault == 0, "AMI defaults move with their options");
        setting = setup.ReadSetting(clock);
        setting.Item.Options.Clear();
        setting.Item.Options.AddRange(new[] { AmiSetup.HiddenOption, "Manual" });
        read(setup.ChangeSetting(clock, setting));
        Check(after.Items[0].OptimalDefault == 1 && after.Items[0].FailSafeDefault == 1, "AMI default of a removed option is a visible one");

        // every rule of a set survives being added to a page and saved again
        Func<string, string[], TweakSetting> list = (name, options) =>
        {
            var one = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = name, Help = "" } };
            one.Item.Options.AddRange(options);
            one.Item.CmosMask = 3;
            return one;
        };
        setup = read(setup.TakeOff(setup.Pages[0], setup.Pages[0].Lines.Skip(3).Take(2).ToList()));
        setup = read(setup.RemoveItems(new[] { setup.Items[2], setup.Items[3] })); // room for settings
        foreach (LinkKind kind in Enum.GetValues(typeof(LinkKind)))
        {
            var child = list("Kid", new[] { "Auto", "On" });
            child.DependsOn = "Mode";
            child.DependsKind = kind;
            child.DependsValue = kind == LinkKind.DisableWhenBelow ? 2 : 1;
            var set = TweakSet.FromXml(new TweakSet { Name = "Rules", Settings = { list("Mode", new[] { "A", "B", "C", "D" }), child } }.ToXml());
            read(setup.AddSet(setup.Pages[2], set));
            var rule = after.ReadSet("Rules", after.Pages[2].Lines).Settings.Single(s => s.Item.Name == "Kid");
            Check(rule.DependsOn == "Mode" && rule.DependsKind == kind && rule.DependsValue == child.DependsValue, "AMI dependency kept in a set: " + kind);
        }
        Check(after.RulesLeftOut(after.Pages[2].Lines).Count == 0, "AMI dependencies that fit in a set");
        read(after.SetDepends(after.Items.Single(i => i.Name == "Kid"), after.Items.Single(i => i.Name == "Mode"), new[] { 0, 2 }));
        Check(after.RulesLeftOut(after.Pages[2].Lines).Single() == "Kid: Hidden when Mode is A or C" && after.ReadSet("Rules", after.Pages[2].Lines).Settings.All(s => s.DependsOn == null),
            "AMI dependency a set can't hold is named");
        var typed = list("Num", new string[0]);
        typed.Item.KeyInMax = 9;
        typed.Item.CmosMask = 15;
        typed.DependsOn = "Mode";
        var numbers = TweakSet.FromXml(new TweakSet { Name = "Number", Settings = { list("Mode", new[] { "A", "B" }), typed } }.ToXml());
        read(setup.AddSet(setup.Pages[2], numbers));
        var num = after.Items.Single(i => i.Name == "Num");
        Check(num.DependsOn != null && num.DependsOn.Name == "Mode" && num.HiddenBy.SequenceEqual(new[] { 1 }) && num.Max == 9, "AMI number keeps its parent from a set");
        Check(read(after.SetDepends(num, null, null)).Items.Single(i => i.Name == "Num").DependsOn == null, "AMI dependency of a number removed");
        numbers.Settings[1].DependsOn = "Elsewhere";
        Check(setup.AddSet(setup.Pages[2], numbers).Changes.Contains("Num is always shown: there is no Elsewhere here"), "AMI setting that loses its parent is named");
    }

    static void TestAmiPages(AmiSetup setup, Action<string, Action> refuse)
    {
        AmiSetup after = null;
        Func<AmiSetupEdit, AmiSetup> read = e => after = AmiSetup.Parse(e.Slab, e.Language);
        Func<AmiSetup, AmiSetupPage, string> show = (s, page) => string.Join(",", page.Lines.Select(AmiSetup.LineName));
        var lines = setup.Pages[0].Lines;
        setup = read(setup.TakeOff(setup.Pages[0], new[] { lines[3], lines[4] }));
        setup = read(setup.RemoveItems(new[] { setup.Items[2], setup.Items[3] })); // room for a page
        lines = setup.Pages[0].Lines;
        Check(setup.UnusedPages.Count == 0 && setup.Tabs.Count == 2 && setup.Pages.Count == 3, "AMI pages and menu bar");
        read(setup.AddPage(setup.Pages[0], null, new[] { lines[1], lines[2] }, "Tune", "help"));
        var added = after.Pages.Single(p => p.Title == "Tune");
        Check(show(after, after.Pages[0]) == "separator,Tune,Speed,More" && after.Pages[0].Lines[1].Target == added && show(after, added).EndsWith("Clock,Speed") &&
            after.Items.Count == setup.Items.Count && after.UnusedPages.Count == 0, "AMI submenu page added around lines");
        read(after.RenamePage(added, "Fast"));
        Check(after.Pages.Any(p => p.Title == "Fast") && after.Pages[0].Lines[1].Text == "Tune", "AMI page renamed, its submenu line is not");
        read(after.RemovePage(after.Pages.Single(p => p.Title == "Fast")));
        Check(show(after, after.Pages[0]) == "separator,Speed,More" && after.Pages.Count == 3 && after.Items[0].Pages.Count == 0 && after.Items.Count == setup.Items.Count &&
            after.FreeBytes == setup.FreeBytes + 6, "AMI page removed, its items stay");
        read(setup.AddTab("Xtra"));
        Check(string.Join(",", after.Tabs.Select(p => p.Title)) == "Main,Xtra,Exit" && show(after, after.Pages[0]) == show(setup, setup.Pages[0]), "AMI page added to the menu bar");
        read(after.RenamePage(after.Tabs[1], "Else"));
        Check(after.Tabs[1].Title == "Else", "AMI menu bar page renamed");
        read(after.RemovePage(after.Tabs[1]));
        Check(after.Tabs.Count == 2 && after.FreeBytes == setup.FreeBytes, "AMI menu bar page removed");
        refuse("a menu bar name longer than the bar", () => setup.AddTab(new string('x', setup.MaxTab + 1)));
        refuse("a page without a title", () => setup.AddPage(setup.Pages[0], null, new AmiSetupLine[0], " ", ""));
        Check(setup.RemovePageProblem(setup.Tabs.Last()) != null, "AMI exit page can't be removed");
        refuse("removing the exit page", () => setup.RemovePage(setup.Tabs.Last()));
    }

    /// <summary>Runs the setup program of an AMI image: every page the menus open is drawn with its title, and an edit shows up.</summary>
    static void TestAmiScreen(byte[] image)
    {
        var bios = AmiBios.Load(image);
        var screen = AmiSetupScreen.Load(bios);
        AmiSetupLine line;
        Func<string> text = () => { var s = screen.Draw(); var b = new StringBuilder(); for (int y = 0; y < 25; y++) { for (int x = 0; x < 80; x++) b.Append(s.Ch[y, x]); b.Append('\n'); } return b.ToString(); };
        int opened = 0;
        foreach (var page in screen.Setup.Pages)
        {
            if (screen.Setup.UnusedPages.Contains(page) || !screen.Open(page, null)) continue;
            Check(screen.Error == null && screen.CurrentPage(out line) == page && text().Contains(page.Title), "AMI setup screen " + page.Title);
            opened++;
        }
        Check(opened > screen.Setup.Tabs.Count, "AMI setup screens opened");
        for (var setup = AmiSetup.Load(bios); setup.UnusedPages.Count > 0; setup = AmiSetup.Load(bios))
            AmiSetup.Replace(bios, setup.RemovePage(setup.UnusedPages[0])); // room for a page
        string title = "Tuning".Substring(0, Math.Min(6, AmiSetup.Load(bios).MaxTab));
        AmiSetup.Replace(bios, AmiSetup.Load(bios).AddTab(title));
        screen = AmiSetupScreen.Load(bios);
        Check(screen.Open(screen.Setup.Pages.Single(p => p.Title == title), null) && text().Contains(" " + title + " "), "AMI setup screen shows an added page");
    }

    /// <summary>Make room on a real AMI image: pages move into the added memory, survive a save, and the BIOS's setup draws them.</summary>
    static void TestAmiRoom(byte[] image)
    {
        var bios = AmiBios.Load(image);
        var setup = AmiSetup.Load(bios);
        int add = setup.RoomToAdd, free = setup.FreeBytes, pages = setup.Pages.Count;
        Check(!setup.RoomAdded && add > 1000, "AMI room to add: " + add);
        AmiSetup.Replace(bios, setup.AddRoom());
        setup = AmiSetup.Load(bios);
        Check(setup.RoomAdded && setup.RoomToAdd == 0 && setup.FreeBytes == free + add && setup.Pages.Count == pages, "AMI room added");
        bool twice = false;
        try { setup.AddRoom(); } catch (InvalidOperationException) { twice = true; }
        Check(twice, "AMI room is added once");

        var parent = setup.Pages.First(p => p.Title == "ACPI Settings");
        const int made = 8, labels = 12;
        for (int i = 0; i < made; i++)
        {
            AmiSetup.Replace(bios, setup.AddPage(setup.Pages.First(p => p.Title == "ACPI Settings"), null, new AmiSetupLine[0], "Page " + i, "Help " + i));
            setup = AmiSetup.Load(bios);
            for (int k = 0; k < labels; k++)
            {
                AmiSetup.Replace(bios, setup.InsertLabel(setup.Pages.Single(p => p.Title == "Page " + i), null, "Line " + k));
                setup = AmiSetup.Load(bios);
            }
        }
        var saved = AmiBios.Load(bios.Build(null));
        var screen = AmiSetupScreen.Load(saved);
        setup = screen.Setup;
        Check(saved.AreaChecksumOk && setup.Pages.Count == pages + made && setup.UnusedPages.Count == AmiSetup.Load(AmiBios.Load(image)).UnusedPages.Count, "AMI pages in the added room, saved");
        bool drawn = true;
        for (int i = 0; i < made && drawn; i++)
        {
            screen.Start();
            drawn = screen.Open(setup.Pages.Single(p => p.Title == "Page " + i), null) && screen.Error == null;
            var text = screen.Draw();
            string all = string.Concat(Enumerable.Range(0, SetupText.Rows).SelectMany(r => Enumerable.Range(0, SetupText.Cols).Select(c => text.Ch[r, c])));
            drawn &= all.Contains("Page " + i) && all.Contains("Line " + (labels - 1));
        }
        Check(drawn, "AMI pages in the added room drawn by the BIOS");
        for (int i = 0; i < made; i++)
        {
            AmiSetup.Replace(saved, setup.RemovePage(setup.Pages.Single(p => p.Title == "Page " + i)));
            setup = AmiSetup.Load(saved);
        }
        Check(setup.FreeBytes == free + add && setup.Pages.Count == pages, "AMI pages removed, the room is free again");
    }

    /// <summary>New settings on a real AMI image: CMOS bits, defaults, register writes next to the multiplier handler, what setup shows and saves.</summary>
    /// <summary>The BIOS's own setup program leaves out a typed number while its parent hides it.</summary>
    static void TestAmiNumberParent(AmiBios source)
    {
        var bios = AmiBios.Load(source.Build(null));
        var setup = AmiSetup.Load(bios);
        var parent = setup.Items.Single(i => i.Name.Trim() == "Test List");
        AmiSetup.Replace(bios, setup.SetDepends(setup.Items.Single(i => i.Name.Trim() == "Test Number"), parent, new[] { 0, 1 }));
        foreach (int value in new[] { 0, 1, 2 })
        {
            setup = AmiSetup.Load(bios);
            var list = setup.Items.Single(i => i.Name.Trim() == "Test List");
            var edit = setup.SetDefaults(list, value, value);
            if (edit.Changes.Count > 0) AmiSetup.Replace(bios, edit);
            var screen = AmiSetupScreen.Load(bios);
            bool open = screen.Open(screen.Setup.Pages.First(p => p.Title == "New Settings"), null);
            var text = screen.Draw();
            bool seen = Enumerable.Range(0, SetupText.Rows).Any(r => string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => text.Ch[r, c])).Contains("Test Number"));
            Check(open && screen.Error == null && seen == (value == 2), "AMI setup program " + (value == 2 ? "shows" : "hides") + " a number, parent " + value);
        }
    }

    static void TestAmiSettings(byte[] image)
    {
        var bios = AmiBios.Load(image);
        AmiSetup setup = null;
        Action<AmiSetupEdit> put = e => { AmiSetup.Replace(bios, e); setup = AmiSetup.Load(bios); };
        Func<AmiSetupPage> page = () => setup.Pages.First(p => p.Title == "New Settings");
        Func<string, AmiSetupItem> item = name => setup.Items.Single(i => i.Name.Trim() == name);
        Func<BiosModule> slab = () => bios.Modules.Single(m => m.PartId == 0x1B);
        Func<int> writes = () => AmiRegisterWrites.Detect(slab().GetData()).Fields.Count;
        Action<byte[]> replace = data => { bios.ReplaceModule(slab(), data, null); setup = AmiSetup.Load(bios); };
        Func<MultiplierSmi.State> multiplier = () => MultiplierSmi.DetectAmi(slab().GetData(), true).State;
        setup = AmiSetup.Load(bios);
        int items = setup.Items.Count;
        Check(setup.WritesProblem == null && setup.NewSettingBytes.Item1 == 0xA7 && setup.NewSettingBytes.Item2 == 0xC7 && setup.MaskOf(0xB0, CmosBitState.Free) == 0xFF, "AMI bytes for new settings");
        put(setup.AddRoom());
        put(setup.AddPage(setup.Pages.First(p => p.Title == "Chipset Settings"), null, new AmiSetupLine[0], "New Settings", ""));
        int room = setup.FreeBytes;

        var number = new TweakSetting { Optimized = 77, FailSafe = 5 };
        number.Item.Name = "Test Number";
        number.Item.Help = "A help text that is wider than the help box of setup, so it is wrapped.";
        number.Item.KeyInMax = 200;
        var run = setup.FreeRuns(201).First();
        number.Item.CmosIndex = run.Item1;
        number.Item.CmosMask = run.Item2;
        number.Writes.Add(new NftAction { PciAddress = 0x8000019C, WriteMask = 0xFF, Multiplier = 1 });
        put(setup.AddSetting(page(), null, number));
        var list = new TweakSetting { Optimized = 2, FailSafe = 1, Early = true };
        list.Item.Name = "Test List";
        list.Item.Options.AddRange(new[] { "Auto", "One", "Two" });
        run = setup.FreeRuns(3).First();
        list.Item.CmosIndex = run.Item1;
        list.Item.CmosMask = run.Item2;
        list.Writes.Add(new NftAction { PciAddress = 0x800000E4, WriteMask = 0x7000000, Multiplier = 0x1000000 });
        put(setup.AddSetting(page(), null, list));
        Check(item("Test Number").OptimalDefault == 77 && item("Test Number").FailSafeDefault == 5 && item("Test List").OptimalDefault == 2 && writes() == 2 && setup.WritesText(item("Test List")).StartsWith("Early"), "AMI settings added");
        Check(setup.ChangeSetting(item("Test Number"), setup.ReadSetting(item("Test Number"))).Changes.Count == 0, "AMI setting saved without a change");

        replace(MultiplierSmi.ApplyAmi(slab().GetData(), true));
        var child = setup.ReadSetting(item("Test List"));
        child.Item.Name = "Test Sub";
        child.Early = false;
        run = setup.FreeRuns(3).First();
        child.Item.CmosIndex = run.Item1;
        child.Item.CmosMask = run.Item2;
        put(setup.AddSetting(page(), null, child));
        put(setup.SetDepends(item("Test Sub"), item("Test List"), new[] { 0, 1 }));
        var fields = AmiRegisterWrites.Detect(slab().GetData()).Fields;
        Check(fields.Count == 3 && fields.Single(f => f.Gates.Count > 0).Gates.Select(g => (int)g.Value).SequenceEqual(new[] { 0, 1 }) && multiplier() == MultiplierSmi.State.Applied, "AMI sub-item writes and the multiplier handler");

        TestAmiNumberParent(bios);
        bios = AmiBios.Load(bios.Build(null));
        var screen = AmiSetupScreen.Load(bios);
        setup = screen.Setup;
        Func<int, string> row = r => { var text = screen.Draw(); return string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => text.Ch[r, c])); };
        Check(screen.Open(page(), null) && screen.Error == null && Enumerable.Range(0, SetupText.Rows).Any(r => row(r).Contains("Test Number") && row(r).Contains("[ 77]")) &&
            Enumerable.Range(0, SetupText.Rows).Any(r => row(r).Contains("Test Sub")), "AMI settings drawn by the BIOS");
        foreach (char c in "123") screen.Press(c);
        screen.Press(AmiSetupScreen.KeyEnter);
        screen.Press(0x4400);
        screen.Press(AmiSetupScreen.KeyEnter);
        Check(screen.Ended, "AMI setup saved and left");
        screen.Start();
        Check(screen.Open(page(), null) && Enumerable.Range(0, SetupText.Rows).Any(r => row(r).Contains("Test Number") && row(r).Contains("[123]")), "AMI setting kept by Save and Exit");

        var set = setup.ReadSet("Copy", page().Lines);
        Check(set.Settings.Count == 3 && set.Settings.All(s => s.Writes.Count == 1), "AMI settings saved as a set");
        set = TweakSet.FromXml(set.ToXml());
        put(setup.DeleteSettings(page(), page().Lines.Where(l => l.Item != null).ToList()));
        Check(setup.Items.Count == items && writes() == 0 && setup.FreeBytes == room && multiplier() == MultiplierSmi.State.Applied, "AMI settings deleted, the multiplier handler stays");
        put(setup.AddSet(page(), set));
        Check(setup.Items.Count == items + 3 && writes() == 3 && item("Test Sub").DependsOn == item("Test List") && item("Test Sub").HiddenBy.SequenceEqual(new[] { 0, 1 }), "AMI set added again");

        // a section of a set with only settings that can't go on the page goes with its label line
        Func<string, uint, TweakSetting> plain = (name, address) =>
        {
            var one = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = name, Help = "" } };
            if (address == 0) return one;
            one.Item.Options.AddRange(new[] { "Auto", "1" });
            one.Item.CmosMask = 1;
            one.Writes.Add(new NftAction { PciAddress = address, WriteMask = 1, Multiplier = 1 });
            return one;
        };
        uint table = NftAction.MakeRomsipAddress(0x08, false);
        var mixed = new TweakSet { Name = "Mixed", Settings = { plain("First", 0), plain("Reg", 0x8000019C), plain("Tab 1", table), plain("Second", 0), plain("Tab 2", table) } };
        var notHere = new System.Collections.Generic.List<string>();
        var usable = setup.Usable(mixed, notHere);
        Check(string.Join(",", usable.Settings.Select(s => s.Item.Name)) == "First,Reg" && notHere.Count == 2, "AMI set without settings of fixed ROMSIP bytes: " + string.Join(",", usable.Settings.Select(s => s.Item.Name)));

        // label lines go with a set and come back in order, with their blank line
        put(setup.InsertGap(page(), page().Lines.Single(l => l.Item == item("Test Number")), 0));
        put(setup.InsertLabel(page(), page().Lines[page().Lines.FindIndex(l => l.Item == item("Test Number")) + 1], "Drive & Slew"));
        Func<string> settings = () => string.Join(",", page().Lines.Skip(page().Lines.FindIndex(l => l.Item != null)).Select(l => l.Kind == AmiLineKind.Gap ? "" : l.Text.Trim()));
        const string Order = "Test Number,,Drive & Slew,Test List,Test Sub";
        Check(settings() == Order, "AMI label line between the settings: " + settings());
        set = TweakSet.FromXml(setup.ReadSet("Copy", page().Lines.Skip(page().Lines.FindIndex(l => l.Item != null)).ToList()).ToXml());
        Check(set.Settings.Count == 4 && set.Settings[1].IsLabelLine && set.Settings[1].BlankLineAbove == true, "AMI label line saved in the set");
        var whole = setup.ReadSet("Copy", setup.PageSetLines(page()));
        Check(string.Join(",", whole.Settings.Select(s => s.Item.Name)) == string.Join(",", set.Settings.Select(s => s.Item.Name)), "AMI whole page exported as a set: " + string.Join(",", whole.Settings.Select(s => s.Item.Name)));
        Check(setup.Pages.Where(p => p != page()).All(p => setup.PageSetLines(p).Count == 0), "AMI page with BIOS items only has nothing to export");
        foreach (var mode in new[] { AddSetMode.Merge, AddSetMode.Replace })
        {
            var ticked = set.Settings.Select(s => true).ToArray();
            var preview = SetPreview.ForAmi(set, setup, page());
            Check(preview.Plan(ticked, mode)[1].Action == SetPreview.Action.Update, "AMI label line on the page is kept or moved: " + mode);
            var again = setup.AddSet(page(), set, mode);
            if (again.Changes.Count > 0) put(again);
            Check(page().Lines.Count(l => l.Text.Trim() == "Drive & Slew") == 1 && settings().TrimStart(',').EndsWith(Order) && writes() == 3, "AMI set with a label line, " + mode + ": " + settings());
        }
        replace(MultiplierSmi.RemoveAmi(slab().GetData(), true));
        Check(writes() == 3 && multiplier() == MultiplierSmi.State.Stock, "AMI multiplier handler removed, the writes stay");

        // settings that change the ROMSIP tables: Replace runs the code with a model of the flash chip and random CMOS bytes
        const int Sector = 0x7E000, Copies = 0x10, Live = 0xD00, Length = 3 * Romsip.TableSize;
        Func<byte[], byte[]> sector = d => d.Skip(Sector).Take(0x1000).ToArray();
        Func<byte[], uint> sum = d => { uint s = 0; for (int i = 0; i < d.Length; i += 4) s = unchecked(s + BitConverter.ToUInt32(d, i)); return s; };
        var stock = sector(image);
        Check(setup.RomsipProblem == null && !bios.HasRomsipCopies && sector(bios.Build(null)).SequenceEqual(stock), "AMI ROMSIP tables can be changed from setup");
        replace(MultiplierSmi.ApplyAmi(slab().GetData(), true));
        var tables = new TweakSet { Name = "Tables", Settings = { plain("Drive", NftAction.MakeRomsipAddress(0x14, false)), plain("Row", NftAction.MakeRomsipAddress(0x84, true)) } };
        put(setup.AddSet(page(), setup.Usable(tables, notHere)));
        Check(item("Row").OptimalDefault == 0 && setup.WritesText(item("Row")).Contains("ROMSIP 84h") && writes() == 5 && multiplier() == MultiplierSmi.State.Applied, "AMI ROMSIP settings added: " + setup.WritesText(item("Row")));
        bios = AmiBios.Load(bios.Build(null));
        setup = AmiSetup.Load(bios);
        var with = sector(bios.Build(null));
        Check(bios.HasRomsipCopies && bios.BootChecksumOk && with.Skip(0xC00).SequenceEqual(stock.Skip(0xC00)) && sum(with) == sum(stock) &&
            with.Skip(Copies).Take(Length).Select(b => (byte)~b).SequenceEqual(stock.Skip(Live).Take(Length)), "AMI copies of the ROMSIP tables");
        var edited = bios.GetRomsipTables();
        edited[0][0x40] ^= 1;
        edited[3][0x40] ^= 1;
        bios.ReplaceRomsip(edited);
        with = sector(bios.Build(null));
        Check(with.Skip(Copies).Take(Length).Select(b => (byte)~b).SequenceEqual(with.Skip(Live).Take(Length)) && with[0xC40] == (stock[0xC40] ^ 1), "AMI table edit reaches the copy too");
        edited[0][0x40] ^= 1;
        edited[3][0x40] ^= 1;
        bios.ReplaceRomsip(edited);
        setup = AmiSetup.Load(bios);
        put(setup.DeleteSettings(page(), page().Lines.Where(l => l.Item != null && (l.Item.Name.Trim() == "Drive" || l.Item.Name.Trim() == "Row")).ToList()));
        Check(!bios.HasRomsipCopies && writes() == 3 && sector(bios.Build(null)).SequenceEqual(stock), "AMI ROMSIP settings deleted, the tables as before");

        // the setting that chooses a stored table, from a set, with another ROMSIP setting on top
        var random = new Random(3);
        Func<byte[]> any = () => { var t = new byte[Romsip.TableSize]; random.NextBytes(t); Buffer.BlockCopy(stock, 0xF00, t, 0, 0x10); return t; };
        var chooser = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Chooser", Help = "" } };
        chooser.Item.Options.AddRange(new[] { "Auto", "One", "Two" });
        chooser.Item.CmosMask = 3;
        chooser.Profiles.AddRange(new[] { new RomsipProfiles.Profile { Label = "One", Table = any() }, new RomsipProfiles.Profile { Label = "Two", Table = any() } });
        var stored = TweakSet.FromXml(new TweakSet { Name = "Stored", Settings = { chooser, plain("Row", NftAction.MakeRomsipAddress(0x84, true)) } }.ToXml());
        put(setup.AddSet(page(), setup.Usable(stored, notHere)));
        bios = AmiBios.Load(bios.Build(null));
        setup = AmiSetup.Load(bios);
        Func<TweakSetting, bool> kept = s => s.Profiles.Count == 2 && s.Writes.Count == 0 && s.Profiles.Zip(chooser.Profiles, (a, c) => a.Label == c.Label && a.Table.SequenceEqual(c.Table)).All(x => x);
        Check(setup.RomsipChooser == item("Chooser") && kept(setup.ReadSetting(item("Chooser"))) && kept(setup.ReadSet("Copy", page().Lines).Settings.Single(s => s.Item.Name == "Chooser")) &&
            bios.BootChecksumOk && sum(sector(bios.Build(null))) == sum(stock), "AMI chooser of stored ROMSIP tables: " + setup.WritesText(item("Chooser")));
        Check(setup.ChangeSetting(item("Chooser"), setup.ReadSetting(item("Chooser"))).Changes.Count == 0, "AMI chooser saved without a change");
        var full = Enumerable.Range(1, RomsipAmi.MaxProfiles).Select(i => new RomsipProfiles.Profile { Label = "Table " + i, Table = any() }).ToList();
        put(setup.SetProfiles(null, full));
        Check(setup.ReadSetting(item("Chooser")).Profiles.Zip(full, (a, c) => a.Label == c.Label && a.Table.SequenceEqual(c.Table)).Count(x => x) == RomsipAmi.MaxProfiles && item("Chooser").CmosBytes().Single().Value >= 15, "AMI chooser with all stored tables there is room for");
        full[0].Table = any();
        var swap = setup.SetProfiles(null, full);
        Check(swap.Changes.Count > 0, "AMI chooser: another table under the same name is a change");
        put(swap);
        Check(setup.ReadSetting(item("Chooser")).Profiles[0].Table.SequenceEqual(full[0].Table), "AMI chooser: the other table is stored");
        string refused = null;
        try { setup.AddSet(page(), stored); } catch (InvalidOperationException ex) { refused = ex.Message; }
        Check(refused != null && refused.Contains("already"), "AMI second chooser refused");
        put(setup.RemoveProfiles());
        Check(bios.HasRomsipCopies && setup.RomsipChooser == null && bios.RomsipStored.Count == 0, "AMI chooser removed, the other ROMSIP setting stays");
        put(setup.DeleteSettings(page(), page().Lines.Where(l => l.Item != null && l.Item.Name.Trim() == "Row").ToList()));
        put(setup.SetProfiles(page(), full));
        Check(item("ROMSIP Table").Options.Count == full.Count + 1, "AMI chooser made without a set");
        put(setup.RemoveProfiles());
        Check(!bios.HasRomsipCopies && writes() == 3 && sector(bios.Build(null)).SequenceEqual(stock), "AMI chooser gone, the tables as before");

        // current values: made-up registers, the ROMSIP tables of the image, drawn by the BIOS's setup program
        Func<BiosModule> client = () => bios.Modules.Single(m => m.PartId == 0x04);
        var program = client().GetData();
        put(setup.DeleteSettings(page(), page().Lines.Where(l => l.Item != null).ToList()));
        var hex = plain("Hex Number", 0x80000190);
        hex.Item.Options.Clear();
        hex.Item.KeyInMax = 0xFF;
        hex.Item.KeyInHex = true;
        hex.Writes[0].WriteMask = 0xFF00;
        hex.Writes[0].Multiplier = 0x100;
        var named = plain("Named", 0x800000E4);
        named.Item.Options.Clear();
        named.Item.Options.AddRange(new[] { "Auto", "Slow", "Fast" });
        named.Lut.AddRange(new ushort[] { 2, 1 });
        named.Writes[0].WriteMask = 0x30;
        named.Writes[0].Multiplier = 0x10;
        var lower = plain("From The Table", NftAction.MakeRomsipAddress(0x14, false));
        lower.Item.Options.Clear();
        lower.Item.KeyInMax = 0xFF;
        lower.Writes[0].WriteMask = 0xFF0000;
        lower.Writes[0].Multiplier = 0x10000;
        var row5 = plain("From The Row", NftAction.MakeRomsipAddress(0x84, true));
        row5.Writes[0].WriteMask = 0xF00;
        row5.Writes[0].Multiplier = 0x100;
        var values = new TweakSet { Name = "Values", Settings = { hex, named, lower, row5, plain("No Value", 0x80000194) } };
        foreach (var s in values.Settings.Take(4)) s.ExtensionCurrent = true;
        put(setup.AddSet(page(), TweakSet.FromXml(values.ToXml())));
        bios = AmiBios.Load(bios.Build(null));
        setup = AmiSetup.Load(bios);
        Check(setup.CurrentProblem == null && setup.Items.Count(setup.ShowsCurrent) == 4 && !setup.ShowsCurrent(item("No Value")) && item("Hex Number").Hex && setup.ReadSetting(item("Named")).ExtensionCurrent, "AMI current values come with a set");
        var flash = bios.Build(null);
        for (int n = 0; n < 8; n++)
        {
            var registers = new System.Collections.Generic.Dictionary<uint, uint>();
            Func<uint, uint> register = x => { uint v; if (!registers.TryGetValue(x, out v)) registers[x] = v = (uint)random.Next(0x10000) << 16 | (uint)random.Next(0x10000); return v; };
            registers[0x800000F0] = (uint)n * 0x23000000 | (uint)((n & 1) | (n & 2) << 2);
            var live = AmiSetupScreen.Load(bios, register, flash);
            setup = live.Setup;
            Check(live.Open(page(), null) && live.Error == null, "AMI page with current values opens");
            Func<string, string> drawn = name => { var text = live.Draw(); return Enumerable.Range(0, SetupText.Rows).Select(r => string.Concat(Enumerable.Range(1, 52).Select(c => text.Ch[r, c]))).Single(r => r.Contains(name + " ")); };
            int loaded = Sector + 0xC00 + 0x100 * (n & 3), fid = (int)(registers[0x800000F0] >> 28);
            uint speed = register(0x800000E4) >> 4 & 3;
            Action<string, string, string> shows = (name, value, option) => Check(drawn(name).Contains(" (" + value + ") [") == (value.Length > 0) && drawn(name).Contains(option) && drawn(name).IndexOf('[') == 32, "AMI current value " + value + ": " + drawn(name));
            shows("Hex Number", (register(0x80000190) >> 8 & 0xFF).ToString("X"), "0]");
            shows("Named", speed == 2 ? "Slow" : speed == 1 ? "Fast" : speed.ToString(), "[Auto]");
            shows("From The Table", flash[loaded + 0x16].ToString(), "0]");
            shows("From The Row", (flash[loaded + 0x85 + 8 * fid] & 15).ToString(), "[Auto]");
            Check(!drawn("No Value").Contains("("), "AMI setting without a current value");
            if (n > 0) continue;
            // change settings: the current value stays, the new choice is drawn
            foreach (char c in "5a") live.Press(c);
            live.Press(AmiSetupScreen.KeyEnter);
            shows("Hex Number", (register(0x80000190) >> 8 & 0xFF).ToString("X"), "[5A]");
            live.Open(page(), page().Lines.Single(l => l.Item == item("Named")));
            live.Press(0x4E2B);
            shows("Named", speed == 2 ? "Slow" : speed == 1 ? "Fast" : speed.ToString(), "[Slow]");
        }
        var question = AmiSetupScreen.Load(bios);
        setup = question.Setup;
        question.Open(page(), null);
        var shot = question.Draw();
        Check(Enumerable.Range(0, SetupText.Rows).Any(r => string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => shot.Ch[r, c])).Contains("(????) [Auto]")), "AMI preview has question marks for current values");
        setup = AmiSetup.Load(bios);
        var moving2 = setup.ReadSetting(item("Named"));
        run = setup.FreeRuns(3, null).First();
        moving2.Item.CmosIndex = run.Item1;
        moving2.Item.CmosMask = run.Item2;
        put(setup.ChangeSetting(item("Named"), moving2));
        Check(setup.ShowsCurrent(item("Named")) && item("Named").CmosBytes().Single().Key == run.Item1, "AMI current value goes with the CMOS bits");
        put(setup.SetCurrent(new[] { item("No Value") }, new[] { item("Named") }));
        Check(setup.ShowsCurrent(item("No Value")) && !setup.ShowsCurrent(item("Named")), "AMI current values picked");
        put(setup.DeleteSettings(page(), page().Lines.Where(l => l.Item != null).ToList()));
        Check(client().GetData().SequenceEqual(program), "AMI setup program as before without current values");
    }

    /// <summary>A set saved from an extension goes on a BIOS page, without the readouts that only an extension page has.</summary>
    static void TestReadoutsOfExtensionSet(byte[] image)
    {
        var bios = AwardBios.Load(image);
        byte[] sys = bios.SystemModule.GetData(), lang = bios.Modules.First(m => m.TypeId == 0x4029).GetData(), ext = bios.Modules.First(m => m.TypeId == 0x407F).GetData();
        using (new TweaksMenu.PageSelectionEdit())
        {
            TweaksMenu.Relocate(sys, ext);
            TweaksMenu.AddSubmenu(sys, ref lang, 1, "Extra options");
            Func<string, int, uint, TweakSetting> make = (name, bit, address) =>
            {
                var one = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = name, Help = "", CmosIndex = 0x4F, CmosMask = bit }, ExtensionCurrent = true, Early = true };
                one.Item.Options.AddRange(new[] { "Auto", "1" });
                one.Writes.Add(new NftAction { PciAddress = address, WriteMask = 1, Multiplier = 1 });
                return one;
            };
            var set = new TweakSet { Name = "x", Settings = { make("Register", 1, 0x8000019C), make("Table", 2, NftAction.MakeRomsipAddress(0x14, false)) } };
            var rom = new NftRom();
            set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge, ext);
            var log = new System.Collections.Generic.List<string>();
            set.RestoreDisplays(sys, ref lang, ext, rom, -1, 0, log);
            Check(log.Contains(TweakSet.NoReadout + "Table."), "Extension set on a BIOS page: table setting without a readout");
            Check(LiveValues.Detect(sys, lang, ext).Lines.Count == 1, "Extension set on a BIOS page: register readout is there");
        }
    }

    /// <summary>Runs the setup program of the NF7 image: stock pages, the page of a Setup extension, saving and starting again.</summary>
    static void TestAwardScreen(byte[] image)
    {
        var before = TweaksMenu.PageModuleSource;
        try
        {
            var field = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Setting", Help = "", CmosIndex = 0x4F, CmosMask = 1 } };
            field.Item.Options.AddRange(new[] { "First", "Second" });
            var bios = AwardBios.Load(ExtensionLab.Validate(image, new TweakSet { Name = "Extension", Settings = { field } }, 1, AwardBios.TableRomTemplate, 0).Image);
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            var screen = AwardSetupScreen.Load(bios);
            Func<int, string> row = r => { var s = screen.Draw(); return string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => s.Ch[r, c])); };
            Func<string, int> find = t => Enumerable.Range(0, SetupText.Rows).Where(r => row(r).Contains(t)).DefaultIfEmpty(-1).First();
            Action<string> open = t => { int r = find(t); if (r < 0) throw new Exception("not on the screen: " + t); screen.Select(r, row(r).IndexOf(t)); screen.Press(AwardSetupScreen.KeyEnter); };
            Func<int, byte> saved = i => screen.SavedChanges.Where(c => c.Item1 == i).Select(c => c.Item3).DefaultIfEmpty((byte)0xEE).Single();
            const ushort escape = 0x011B, f10 = 0x4400, yes = 0x1579;

            foreach (string page in new[] { "Standard CMOS Features", "Advanced BIOS Features", "Advanced Chipset Features", "Integrated Peripherals", "Power Management Setup", "PC Health Status" })
            {
                open(page);
                Check(screen.Error == null && !screen.Ended && row(1).Trim() == page, "Award setup screen " + page);
                screen.Press(escape);
            }
            open("Advanced BIOS Features");
            open("Boot Up NumLock");
            Check(find("..... [") > 0, "Award setup opens an option list");
            screen.Select(find("Off "), 30);
            screen.Press(AwardSetupScreen.KeyEnter);
            Check(row(find("Boot Up NumLock")).Contains(" Off "), "Award setup changes a value");
            screen.Press(escape);
            open("SoftMenu III Setup");
            Check(row(find("Extension")).Contains("► Extension "), "Award setup draws the triangle of the Setup extension's entry");
            open("Extension");
            Check(find("First") > 0 && find("Second") < 0, "Award setup runs the Setup extension");
            screen.Press(0x4E2B);
            Check(screen.Error == null && find("Second") > 0, "The Setup extension changes a value");
            screen.Press(escape);
            screen.Press(escape);
            screen.Press(f10);
            Check(!screen.Ended && screen.SavedChanges.Count == 0, "Award setup asks before saving");
            screen.Press(yes);
            screen.Press(AwardSetupScreen.KeyEnter);
            Check(screen.Ended && screen.Error == null && (saved(0x4F) & 1) == 1, "Award setup saves to CMOS and restarts");
            screen.Start();
            Check(!screen.Ended && screen.SavedChanges.Count == 0, "Award setup starts again");
            open("Advanced BIOS Features");
            Check(row(find("Boot Up NumLock")).Contains(" Off "), "Award setup reads the saved values");
            screen.Restart(true);
            open("Advanced BIOS Features");
            Check(row(find("Boot Up NumLock")).Contains(" On "), "Award setup starts with the defaults");
            screen.Restart(true);
            open("SoftMenu III Setup");
            Check(find("2200MHz") > 0, "Award setup shows the processor POST measured");

            Func<AwardStartup, string> shown = s => new string(s.Draw().Cells.Select(c => AwardSetupScreen.ToChar((byte)c)).ToArray());
            var startup = screen.Startup();
            startup.Run(false);
            Check(startup.Status == AwardStartup.State.NoSystem && startup.Failures.Count == 0, "The startup runs to its end: " + string.Join(", ", startup.Failures));
            Check(shown(startup).Contains("PCI device listing") && shown(startup).Contains("DISK BOOT FAILURE"), "The startup shows the summary");
            startup = screen.Startup();
            startup.Press(0x53);
            startup.Run(false);
            Check(startup.Status == AwardStartup.State.Setup && startup.Variables != null, "DEL enters setup");

            // a saved speed that is not the processor's: the board restarts itself once, then the BIOS complains and waits
            screen.Restart(true);
            screen.Press(f10);
            screen.Press(yes);
            screen.Press(AwardSetupScreen.KeyEnter);
            startup = screen.Startup();
            startup.Run(false);
            Check(startup.Status == AwardStartup.State.Running && startup.Waiting && startup.Failures.Count == 0 && shown(startup).Contains("Press F1 to continue"), "The startup waits for a key after a wrong setting");
            Check(shown(startup).Contains("BIOS STUDIO 80GB") && shown(startup).Contains("AMD Athlon(tm) XP 3200+"), "The POST screen shows processor and drives");
            startup.Press(0x3B);
            startup.Run(false);
            Check(startup.Status == AwardStartup.State.NoSystem, "F1 goes on with the startup");
        }
        finally { TweaksMenu.PageModuleSource = before; }
    }

    /// <summary>
    /// The real setup of a board: from its startup (DEL) through all pages, saving, and once more. Late EPoX setup needs memory above 2 MB, the memory
    /// map and the data of the drives from POST, and sensors.
    /// </summary>
    static void TestSetupPages(byte[] image, string board)
    {
        var before = TweaksMenu.PageModuleSource;
        try
        {
            var bios = AwardBios.Load(image);
            LayoutFormat.Current = LayoutFormat.FromAwardext(bios.Modules.Single(m => m.TypeId == 0x407F).GetData());
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            var screen = AwardSetupScreen.Open(bios);
            screen.StoreDefaults(true);
            const ushort escape = 0x011B, f10 = 0x4400, yes = 0x1579;
            for (int round = 0; round < 2; round++)
            {
                var startup = screen.Startup();
                startup.EnterSetup();
                startup.Run(false);
                screen.Start(startup);
                Check(startup.Status == AwardStartup.State.Setup && screen.Error == null && !screen.Ended, board + " setup starts " + screen.Error);
                Func<int, string> row = r => { var s = screen.Draw(); return string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => s.Ch[r, c])); };
                var titles = new HashSet<string>();
                Action drives = () =>
                {
                    for (int r = 3; r < 14; r++)
                        if (row(r).Contains(" Master"))
                        {
                            screen.Select(r, 6);
                            screen.Press(AwardSetupScreen.KeyEnter);
                            screen.Press(AwardSetupScreen.KeyEnter);
                            screen.Press(escape);
                            return;
                        }
                };
                if (Enumerable.Range(3, 15).Any(r => row(r).Contains("Save & Exit Setup")))
                    foreach (var line in (from c in new[] { 3, 43 } from r in Enumerable.Range(2, 16) where row(r).Substring(c - 1, 3).Contains("►") select new { r, c }).ToList())
                    {
                        screen.Select(line.r, line.c);
                        screen.Press(AwardSetupScreen.KeyEnter);
                        if (titles.Add(row(1).Trim()) && row(1).Contains("Standard CMOS Features")) drives();
                        screen.Press(escape);
                    }
                else                                       // tabs
                {
                    for (int i = 0; i < 9; i++, screen.Press(AwardSetupScreen.KeyRight)) titles.Add(row(3) + row(4) + row(5));
                    for (int i = 0; i < 9 && !Enumerable.Range(3, 11).Any(r => row(r).Contains(" Master")); i++) screen.Press(AwardSetupScreen.KeyLeft);
                    drives();
                }
                Check(screen.Error == null && !screen.Ended, board + " " + titles.Count + " pages " + screen.Error + string.Join(", ", titles.Where(t => t.Length < 40)));
                screen.Press(f10);
                screen.Press(yes);
                screen.Press(AwardSetupScreen.KeyEnter);
                Check(screen.Ended && screen.Error == null, board + " setup saves " + screen.Error);
            }
        }
        finally { TweaksMenu.PageModuleSource = before; }
    }

    /// <summary>Removing setup items compacts the texts while the extension is off: its menu label has to survive that.</summary>
    static void TestExtensionLabel(byte[] image)
    {
        const string Label = "Extension page";
        var before = TweaksMenu.PageModuleSource;
        try
        {
            using (new TweaksMenu.PageSelectionEdit())
            {
                var bios = AwardBios.Load(image);
                byte[] sys = bios.SystemModule.GetData(), lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData(), ext = bios.Modules.Single(m => m.TypeId == 0x407F).GetData();
                TweaksMenu.Relocate(sys, ext);
                TweaksMenu.AddSubmenu(sys, ref lang, 1, "Custom page");
                bios.ReplaceModule(bios.SystemModule, sys, null);
                bios.ReplaceModule(bios.Modules.Single(m => m.TypeId == 0x4029), lang, null);
                bios.ReplaceModule(bios.Modules.Single(m => m.TypeId == 0x407F), ext, null);
                var field = new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "Setting", Help = "", CmosIndex = 0x4F, CmosMask = 1 } };
                field.Item.Options.AddRange(new[] { "Off", "On" });
                bios = AwardBios.Load(ExtensionLab.Validate(bios.Build(null), new TweakSet { Name = Label, Settings = { field } }, 1, AwardBios.TableRomTemplate, 0).Image);
                TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);

                foreach (bool reuse in new[] { false, true })
                {
                    sys = bios.SystemModule.GetData();
                    lang = bios.Modules.Single(m => m.TypeId == 0x4029).GetData();
                    var tail = TweaksMenu.LiftExtension(sys, ref lang);
                    // the hidden, nameless stock items of PnP/PCI Configurations
                    var gone = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == 6 && i.CmosIndex == 0xFD && (i.Flags & 8) != 0).OrderByDescending(i => i.Offset).ToList();
                    foreach (var item in gone) TweaksMenu.RemoveItem(sys, lang, ext, item.Offset);
                    int freed = TweaksMenu.CompactStrings(sys, ref lang, ext), first;
                    if (reuse) lang = TweaksMenu.AddStrings(lang, new[] { "Another text", "One more" }, out first, lang[0x10]);
                    TweaksMenu.RestoreExtension(sys, ref lang, tail);
                    lang = TweaksMenu.AddStrings(lang, new[] { "Later text" }, out first, lang[0x10]);
                    int launcher = TweaksMenu.Detect(sys, lang).ExtensionOffset;
                    var items = AwardSetup.Parse(sys, lang).Items;
                    Check(gone.Count == 5 && freed > 0 && items.Single(i => i.Offset == launcher).Name == Label && items.Any(i => i.Name == "Custom page"),
                        "Extension label after removing stock items" + (reuse ? ", its text number taken by another text" : ""));

                    // the entry moved up: its label has to call the triangle's routine at the new place
                    var moved = AwardBios.Load(bios.Build(null));
                    moved.ReplaceModule(moved.SystemModule, sys, null);
                    moved.ReplaceModule(moved.Modules.Single(m => m.TypeId == 0x4029), lang, null);
                    moved = AwardBios.Load(moved.Build(null));
                    var screen = AwardSetupScreen.Load(moved);
                    Func<string, Tuple<int, string>> line = t => { var s = screen.Draw(); return Enumerable.Range(0, SetupText.Rows).Select(r => Tuple.Create(r, string.Concat(Enumerable.Range(0, SetupText.Cols).Select(c => s.Ch[r, c])))).First(l => l.Item2.Contains(t)); };
                    screen.Select(line("SoftMenu III Setup").Item1, line("SoftMenu III Setup").Item2.IndexOf("SoftMenu"));
                    screen.Press(AwardSetupScreen.KeyEnter);
                    Check(screen.Error == null && line(Label).Item2.Contains("► " + Label), "Extension triangle after its entry moved" + (reuse ? " again" : ""));

                    TweaksMenu.SetItemText(sys, ref lang, launcher, "Renamed", null, null);
                    TweaksMenu.SetSubItem(sys, ref lang, launcher, true);
                    TweaksMenu.SetSubItem(sys, ref lang, launcher, false);
                    var text = TweaksMenu.RawTextOf(sys, lang, sys[0x10000 + launcher + 2] | sys[0x10000 + launcher + 3] << 8);
                    Check(TweaksMenu.EntryMarkLength(text, 0) == 7 && TweaksMenu.ReadItemText(sys, lang, launcher).Name.Trim() == "Renamed", "A new name keeps the extension's triangle");
                }
            }
        }
        finally { TweaksMenu.PageModuleSource = before; }
    }

    /// <summary>The splash screen: the picture, and the Setup item with the switch that reads its CMOS bit where the BIOS has none. item = the item must fit.</summary>
    static void TestSplash(byte[] image, string generic, bool item)
    {
        var before = LayoutFormat.Current;
        var upper = UpperCmos.Current;
        var pages = TweaksMenu.PageModuleSource;
        try
        {
            var bios = AwardBios.Load(image);
            Func<ushort, AwardModule> part = id => bios.Modules.First(m => m.TypeId == id);
            LayoutFormat.Current = LayoutFormat.FromAwardext(part(0x407F).GetData());
            UpperCmos.Current = UpperCmos.Detect(bios.SystemModule.GetData());
            TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(bios);
            byte[] stock = (byte[])bios.SystemModule.GetData().Clone(), sys = (byte[])stock.Clone(), lang = part(0x4029).GetData(), ext = part(0x407F).GetData();
            var info = SplashLogo.Detect(sys);
            Check(info.Supported && !info.HasGate, "Splash screen supported" + (info.Native ? ", own switch in Setup" : info.Pin ? ", asks a pin" : ""));
            var cmos = AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios));
            if (info.Native) Check(SplashLogo.Item(cmos, info) != null, "Splash screen item of the BIOS: " + SplashLogo.Item(cmos, info)?.Name.Trim());
            else
            {
                byte[] always = (byte[])sys.Clone();
                SplashLogo.SetGate(always, 0x5A, 4);
                SplashLogo.SetGate(always, 0x91, 0x80);
                var set = SplashLogo.Detect(always);
                Check(set.HasGate && set.Index == 0x91 && set.Mask == 0x80 && LateHook.Detect(always).State == LateHook.Detect(sys).State, "Splash screen switch moved to another CMOS bit");
                SplashLogo.RemoveGate(always);
                Check(always.SequenceEqual(sys), "Splash screen switch removed without a trace");

                string page = null;
                try
                {
                    var st = TweaksMenu.Detect(sys, lang);
                    page = SplashLogo.AddItem(sys, ref lang, ext, cmos, null, !st.Relocated && !st.BlanksOnly);
                }
                catch (InvalidOperationException ex)
                {
                    if (item) throw;
                    Console.WriteLine("No Setup item: " + ex.Message);
                }
                if (page != null)
                {
                    bios.ReplaceModule(bios.SystemModule, sys, null);
                    bios.ReplaceModule(part(0x4029), lang, null);
                    bios.ReplaceModule(part(0x407F), ext, null);
                    info = SplashLogo.Detect(sys);
                    cmos = AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios));
                    var added = SplashLogo.Item(cmos, info);
                    Check(added != null && added.CmosIndex == info.Index && added.CmosMask == info.Mask && added.Page != 0 && cmos.Items.Count(i => i.Name.Trim() == SplashLogo.Label) == 1 &&
                        TweaksMenu.ReadItem(sys, lang, added.Offset).Options.SequenceEqual(new[] { "Enabled", "Disabled" }), "Splash screen item on " + page + ", CMOS " + info.Index.ToString("X2") + "/" + info.Mask.ToString("X2"));
                }
            }

            int used;
            byte[] picture = SplashPicture.Generic(File.ReadAllBytes(generic)).Build(256, out used);
            var photo = new int[1000 * 500];
            for (int i = 0; i < photo.Length; i++) photo[i] = (i % 1000 * 255 / 999) << 16 | (i / 1000 * 255 / 499) << 8 | (i * 7 & 0xFF);
            var converted = SplashPicture.FromFile("photo.png", new byte[0], 1000, 500, photo);
            foreach (int colors in SplashPicture.ColorSteps)
            {
                byte[] data = converted.Build(colors, out used);
                Check(used <= colors && used > colors / 2 && AwardBitmap.Describe(data) == "AWBM 640 × 480, 8 bpp" && data[8] == 0 && data[data.Length - 768] + data[data.Length - 767] + data[data.Length - 766] < 30,
                    "Splash screen picture scaled down to " + used + " colors");
            }
            foreach (var old in bios.Modules.Where(m => m.TypeId == SplashLogo.ModuleId).ToList()) bios.RemoveModule(old);
            bios.AddModule(SplashLogo.ModuleName, SplashLogo.ModuleId, picture);
            int missing;
            if (bios.FreeSpace < 0) bios.MakeRoom(null, new System.Collections.Generic.List<string>(), out missing);     // the app asks before it does this
            if (bios.FreeSpace < 0 && !item) { Console.WriteLine("Image too full: " + -bios.FreeSpace + " bytes are missing"); return; }
            var output = bios.Build(null);
            var saved = AwardBios.Load(output);
            var again = SplashLogo.Detect(saved.SystemModule.GetData());
            Check(saved.Modules.Single(m => m.TypeId == SplashLogo.ModuleId).GetData().SequenceEqual(picture) && again.Supported && again.Index == info.Index && again.Mask == info.Mask &&
                used <= 16, "Splash screen saved and read back (" + saved.Modules.Single(m => m.TypeId == SplashLogo.ModuleId).StoredLength + " bytes, " + saved.FreeSpace + " left)");
        }
        finally
        {
            LayoutFormat.Current = before;
            UpperCmos.Current = upper;
            TweaksMenu.PageModuleSource = pages;
        }
    }

    /// <summary>Removing setup items must not cut option lists of the BIOS's own groups or touch texts the BIOS reads from the system BIOS.</summary>
    static void TestCompactedOptions(byte[] image)
    {
        var format = LayoutFormat.Current;
        try
        {
            using (new TweaksMenu.PageSelectionEdit())
            {
                byte[][] d = SetupModules(AwardBios.Load(image));
                LayoutFormat.Current = LayoutFormat.FromAwardext(d[2]);
                var power = AwardSetup.Parse(d[0], d[1]).Items.Single(i => i.OptionWord == 0x0B05 && i.TextsInSystemBios);
                var powerOptions = TweaksMenu.ReadItemText(d[0], d[1], power.Offset).Options;
                VoltageExtensions.ExtendDdr(d[0], ref d[1], d[2]);
                int ddr = VoltageExtensions.DetectDdr(d[0], d[1], d[2]).Record;
                TweaksMenu.Relocate(d[0], d[2]);
                // more texts than 0B05h needs, some of them unused again: the numbers after them move down
                var stock = AwardSetup.Parse(d[0], d[1]).Items.Where(i => i.Page == 3 && i.UsesCmos).Take(8).ToList();
                foreach (var item in stock) TweaksMenu.SetItemText(d[0], ref d[1], item.Offset, "New " + item.Offset.ToString("X4"), null, null);
                for (int i = 0; i < 3; i++) d[0][0x10000 + stock[i].Offset + 2] = 0;
                for (int i = 0; i < 3; i++) d[0][0x10000 + stock[i].Offset + 3] = 1;
                int freed = TweaksMenu.CompactStrings(d[0], ref d[1], d[2]);
                Check(freed > 0 && VoltageExtensions.DetectDdr(d[0], d[1], d[2]).Labels.SequenceEqual(VoltageExtensions.DefaultDdrLabels) &&
                    TweaksMenu.ReadItemText(d[0], d[1], ddr).Options.SequenceEqual(VoltageExtensions.DefaultDdrLabels), "Added DDR voltage steps survive text compaction");
                Check(stock.Skip(3).All(i => TweaksMenu.ReadItemText(d[0], d[1], i.Offset).Name == "New " + i.Offset.ToString("X4")), "Renumbered labels after compaction");
                power = AwardSetup.Parse(d[0], d[1]).Items.Single(i => i.Offset == power.Offset);
                Check(power.OptionWord == 0x0B05 && powerOptions[5] == "BUTTON ONLY" && TweaksMenu.ReadItemText(d[0], d[1], power.Offset).Options.SequenceEqual(powerOptions),
                    "Power On Function keeps its texts in the system BIOS");
                byte[] sys = d[0], lang = d[1];
                Check(Refused(() => TweaksMenu.SetItemText(sys, ref lang, power.Offset, "Other", null, null)), "Texts in the system BIOS can't be edited");
            }
        }
        finally { LayoutFormat.Current = format; }
    }

    /// <summary>The CLK_CTL table of a real AMI image: the presets, a save, and the stock values back.</summary>
    static void TestAmiClkCtl(byte[] image)
    {
        var bios = AmiBios.Load(image);
        var slab = bios.Modules.First(m => m.PartId == 0x1B);
        var info = ClkCtl.Detect(slab.GetData());
        Check(info.Ami && info.Found && info.IsStock && info.Entries.Count == 5, "AMI CLK_CTL table: " + info);
        var stock = info.Entries.Select(e => e.Values).ToList();
        var bit15 = ClkCtl.PresetBit15(info, stock);
        Check(bit15.Select(r => r[0]).SequenceEqual(new uint[] { 0xFFF0D22F, 0x60039223, 0x20039223, 0x6003D22F, 0x2003D22F }), "AMI CLK_CTL bit 15 preset");

        var data = (byte[])slab.GetData().Clone();
        Check(ClkCtl.Write(data, ClkCtl.PresetAmd(info, stock)).Count == 2, "AMI CLK_CTL AMD preset changes two values");
        Check(data.Where((b, i) => b != slab.GetData()[i]).Count() <= 8, "AMI CLK_CTL changes only the values");
        bios.ReplaceModule(slab, data, null);
        var saved = AmiBios.Load(bios.Build(null));
        var part = saved.Modules.First(m => m.PartId == 0x1B);
        info = ClkCtl.Detect(part.GetData());
        Check(saved.AreaChecksumOk && saved.BootChecksumOk && part.GetData().SequenceEqual(data) && info.ChangedValues == 2 && info.CanRestore &&
            info.Entries[2].Values[0] == ClkCtl.AmdValue, "AMI CLK_CTL save and readback");
        data = (byte[])part.GetData().Clone();
        ClkCtl.Restore(data);
        Check(data.SequenceEqual(AmiBios.Load(image).Modules.First(m => m.PartId == 0x1B).GetData()), "AMI CLK_CTL restore");
    }

    /// <summary>The multiplier patch on a real AMI image: together with the CLK_CTL and Setup edits, saved, updated and removed.</summary>
    static void TestAmiMultiplier(byte[] image)
    {
        var bios = AmiBios.Load(image);
        var slab = bios.Modules.First(m => m.PartId == 0x1B);
        byte[] stock = slab.GetData();
        var info = MultiplierSmi.DetectAmi(stock, true);
        Check(info.State == MultiplierSmi.State.Stock && info.Port == 0x412E, "AMI multiplier patch fits: " + info);

        byte[] data = MultiplierSmi.ApplyAmi(stock, true);
        int start, old;
        byte[] before = AmiSetup.Section(stock, "SMI_STRUCSEG", out old), after = AmiSetup.Section(data, "SMI_STRUCSEG", out start);
        int added = after.Length - before.Length;
        Check(start == old && data.Length == stock.Length + added && before.Where((x, i) => x != after[i]).Count() <= 4 &&
            data.Take(start).Where((x, i) => x != stock[i]).Count() <= 4 && data.Skip(start + after.Length).SequenceEqual(stock.Skip(start + before.Length)),
            "AMI multiplier patch changes one handler address and one section length");
        // "push ax; push dx; mov dx,4101h" at the new address of the handler
        int record = Enumerable.Range(0, before.Length).First(i => before[i] != after[i]) / 24 * 24;
        int entry = BitConverter.ToUInt16(after, record + 20) + BitConverter.ToUInt16(after, record + 22) * 16 - (int)AmiSetup.SectionAddress(data, "SMI_STRUCSEG");
        Check(after.Skip(entry).Take(5).SequenceEqual(new byte[] { 0x50, 0x52, 0xBA, 0x01, 0x41 }), "AMI multiplier handler address");

        // another command and port in the BIOS: the handler follows, a taken command is refused
        var moved = (byte[])stock.Clone();
        for (int i = 0; i + 0x35 < moved.Length; i++)
            if (Encoding.ASCII.GetString(moved, i, 4) == "FACP" && BitConverter.ToInt32(moved, i + 0x30) == 0x412E) { moved[i + 0x31] = 0x15; moved[i + 0x34] = 0xA1; }
        int codeAt;
        byte[] smm = AmiSetup.Section(moved, "SMI_BSPCSEG", out codeAt);
        for (int i = codeAt; i < codeAt + smm.Length - 3; i++)
            if (moved[i] == 0xBA && moved[i + 2] == 0x41) moved[i + 2] = 0x15;
        info = MultiplierSmi.DetectAmi(moved, true);
        byte[] movedRecords = info.CanApply ? AmiSetup.Section(MultiplierSmi.ApplyAmi(moved, true), "SMI_STRUCSEG", out start) : new byte[0];
        Check(info.Port == 0x152E && movedRecords.Length == after.Length && movedRecords.Where((x, i) => x != after[i]).Distinct().OrderBy(x => x).SequenceEqual(new byte[] { 0x15, 0xA1 }),
            "AMI multiplier patch takes port and ACPI command from the BIOS");
        moved[codeAt] = 0xB0;
        Check(MultiplierSmi.DetectAmi(moved, true).State == MultiplierSmi.State.Unsupported && MultiplierSmi.DetectAmi(stock, false).State == MultiplierSmi.State.Unsupported,
            "AMI multiplier patch refused: command in use, no nForce2");
        AmiSetup.Section(data, "SMI_STRUCSEG", out start);

        bios.ReplaceModule(slab, data, null);
        var setup = AmiSetup.Load(bios);
        AmiSetup.Replace(bios, setup.AddRoom());
        var saved = AmiBios.Load(bios.Build(null));
        var part = saved.Modules.First(m => m.PartId == 0x1B);
        Check(saved.AreaChecksumOk && saved.BootChecksumOk && MultiplierSmi.DetectAmi(part.GetData(), true).State == MultiplierSmi.State.Applied &&
            AmiSetup.Load(saved).RoomAdded && ClkCtl.Detect(part.GetData()).IsStock, "AMI multiplier patch saved together with more setup room");

        // another version of the handler is updated, and removing either gives the original
        var other = (byte[])data.Clone();
        other[start + after.Length - 1] ^= 0xFF;
        Check(MultiplierSmi.DetectAmi(other, true).State == MultiplierSmi.State.OtherVersion && MultiplierSmi.ApplyAmi(other, true).SequenceEqual(data), "AMI multiplier patch update");
        Check(MultiplierSmi.RemoveAmi(data, true).SequenceEqual(stock) && MultiplierSmi.RemoveAmi(other, true).SequenceEqual(stock), "AMI multiplier patch removed");
        var room = (byte[])part.GetData();
        Check(MultiplierSmi.DetectAmi(MultiplierSmi.RemoveAmi(room, true), true).State == MultiplierSmi.State.Stock, "AMI multiplier patch removed, the setup room stays");
        TestAmiMultiplierItem(image);
    }

    /// <summary>"CPU Multiplier" on an AMI setup page. The startup code itself was run with the BIOS's own code in Unicorn.</summary>
    static void TestAmiMultiplierItem(byte[] image)
    {
        var bios = AmiBios.Load(image);
        Func<byte[]> slab = () => bios.Modules.First(m => m.PartId == 0x1B).GetData();
        AmiSetup setup = AmiSetup.Load(bios);
        Action<Func<AmiSetup, AmiSetupEdit>> edit = change => { AmiSetup.Replace(bios, change(setup)); setup = AmiSetup.Load(bios); };
        Func<MultiplierSmi.Info> info = () => MultiplierSmi.DetectAmi(slab(), true);
        Func<string, byte[]> section = name => { int at; return AmiSetup.Section(slab(), name, out at); };
        Func<AmiSetupItem> item = () => setup.Items.SingleOrDefault(i => i.Name.Trim() == MultiplierItem.Label);
        edit(s => s.AddRoom());
        byte[] roomy = slab(), post = section("POST_CSEG");
        AmiSetupPage page = null;
        edit(s => MultiplierItem.AddAmi(s, out page));
        var choice = info().Setup;
        Check(MultiplierSmi.AmiSetupProblem(slab()) == null && info().State == MultiplierSmi.State.Applied && choice != null && page.Title.Contains("CPU"), "AMI multiplier item added on " + page.Title);
        var bits = item().CmosBytes().Single();
        Check(choice.Index == bits.Key && (choice.Mask | choice.Mark) == bits.Value && (choice.Mask & choice.Mark) == 0 && item().Options.Count == 31 && item().OptimalDefault == 0 && item().FailSafeDefault == 0 &&
            choice.Fids[0] == MultiplierSmi.NoFid && choice.Fids[13] == 0x00 && choice.Fids[30] == 0x1F && choice.Fids.Skip(31).All(f => f == MultiplierSmi.NoFid), "AMI multiplier item: CMOS bits, options and FIDs");
        byte[] now = section("POST_CSEG");
        var changed = Enumerable.Range(0, post.Length).Where(i => post[i] != now[i]).ToList();
        int stub = post.Length;
        Check(now.Length == stub + 11 && now[stub + 2] == 0xB0 && now[stub + 3] == 0xB1 && BitConverter.ToUInt16(now, stub + 5) == 0x412E && now[stub + 10] == 0xCB &&
            Enumerable.Range(0, stub).Count(i => BitConverter.ToUInt16(now, i) == stub && BitConverter.ToUInt16(now, i + 2) == 0x4000) == 2, "AMI multiplier: POST sends the command from two places");
        Check(changed.Count == 4, "AMI multiplier: nothing else in POST_CSEG changes");

        // other changes leave it alone
        var beside = new TweakSetting();
        beside.Item.Name = "Beside";
        beside.Item.Options.AddRange(new[] { "Off", "On" });
        beside.Item.CmosIndex = setup.FreeRuns(2).First().Item1;
        beside.Item.CmosMask = setup.FreeRuns(2).First().Item2;
        beside.Writes.Add(new NftAction { PciAddress = 0x8000019C, WriteMask = 1, Multiplier = 1 });
        edit(s => s.AddSetting(s.Pages.First(p => p.Title.Contains("Chipset")), null, beside));
        Check(info().State == MultiplierSmi.State.Applied && info().Setup.SameAs(choice) && setup.WritesCount == 1, "AMI multiplier item next to a setting with register writes");
        edit(s => s.EditTexts(s.Pages.SelectMany(p => p.Lines).First(l => l.Item != null && l.Item.Name.Trim() == MultiplierItem.Label), "Startup Multiplier", null, null));
        Check(info().Setup != null && MultiplierItem.FindAmi(setup, info().Setup).Name.Trim() == "Startup Multiplier", "AMI multiplier item renamed");

        // the patch follows new CMOS bits and options, and refuses bits it can't use
        Func<AmiSetupItem> mine = () => MultiplierItem.FindAmi(setup, info().Setup);
        var setting = setup.ReadSetting(mine());
        var free = setup.FreeRuns(64).First(r => r.Item1 != bits.Key);
        setting.Item.Name = MultiplierItem.Label;
        edit(s => s.ChangeSetting(s.Items[setup.Items.IndexOf(mine())], setting));
        setting = setup.ReadSetting(mine());
        setting.Item.CmosIndex = free.Item1;
        setting.Item.CmosMask = free.Item2;
        setting.Item.Options.RemoveRange(1, 6);
        edit(s => s.ChangeSetting(s.Items[setup.Items.IndexOf(mine())], setting));
        choice = info().Setup;
        Check(choice != null && info().State == MultiplierSmi.State.Applied && choice.Index == free.Item1 && (choice.Mask | choice.Mark) == free.Item2 && choice.Fids[1] == 0x0A && choice.Fids[24] == 0x1F, "AMI multiplier patch follows its item");
        setting = setup.ReadSetting(mine());
        setting.Item.CmosMask = 0x1F;
        byte[] kept = slab();
        bool refused = false;
        try { AmiSetup.Replace(bios, setup.ChangeSetting(mine(), setting)); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused && slab().SequenceEqual(kept), "AMI multiplier item: five bits are refused");

        var saved = AmiBios.Load(bios.Build(null));
        Check(saved.AreaChecksumOk && saved.BootChecksumOk && saved.Modules.First(m => m.PartId == 0x1B).GetData().SequenceEqual(kept), "AMI multiplier item saved");

        // without the item the plain patch stays, and without that the startup code of the BIOS is the original
        edit(s => { var p = s.Pages.First(x => x.Lines.Any(l => l.Item != null && l.Item.Name.Trim() == MultiplierItem.Label)); return s.DeleteSettings(p, p.Lines.Where(l => l.Item != null && l.Item.Name.Trim() == MultiplierItem.Label).ToList()); });
        Check(item() == null && info().State == MultiplierSmi.State.Applied && info().Setup == null && section("POST_CSEG").Length == post.Length, "AMI multiplier item deleted, the plain patch stays");
        edit(s => { var p = s.Pages.First(x => x.Lines.Any(l => l.Item != null && l.Item.Name.Trim() == "Beside")); return s.DeleteSettings(p, p.Lines.Where(l => l.Item != null && l.Item.Name.Trim() == "Beside").ToList()); });
        byte[] plain = MultiplierSmi.RemoveAmi(slab(), true);
        int start;
        Check(MultiplierSmi.DetectAmi(plain, true).State == MultiplierSmi.State.Stock && AmiSetup.Section(plain, "POST_CSEG", out start).SequenceEqual(post) &&
            AmiSetup.Section(plain, "SMI_STRUCSEG", out start).SequenceEqual(AmiSetup.Section(roomy, "SMI_STRUCSEG", out start)), "AMI multiplier patch and item removed: startup and SMM code as before");
        Check(MultiplierSmi.DetectAmi(MultiplierSmi.ApplyAmi(plain, true), true).Setup == null, "AMI multiplier patch without the item");
    }

    static void TestAmi()
    {
        var b = new byte[0x20000];
        const int abc = 0xFF02, top = 0xF000, bottom = 0xE000;
        Encoding.ASCII.GetBytes("AMIBIOSC").CopyTo(b, abc);
        AmiModule.WriteUInt16(b, abc + 12, (65536 - bottom + 8) / 8);
        AmiModule.WriteUInt16(b, abc + 20, 0xEF00);
        foreach (int h in new[] { top, bottom })
        {
            AmiModule.WriteUInt32(b, h, h == top ? 0xEE000000u : 0xFFFFFFFFu);
            b[h + 4] = 16;
            b[h + 6] = 2;
            b[h + 7] = 0x80;
            AmiModule.WriteUInt32(b, h - 8, 16);
            AmiModule.WriteUInt32(b, h - 4, 0u - AmiBios.DwordSum(b, h - 8, 36));
        }
        AmiModule.WriteUInt32(b, abc + 14, 0u - AmiBios.DwordSum(b, bottom - 8, 65536 - bottom + 8));
        var ami = AmiBios.Load(b);
        var exportNames = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string first = BiosModule.BatchExportPath(ami.Modules[0].ExtractionName(), 0, exportNames);
        string second = BiosModule.BatchExportPath(ami.Modules[1].ExtractionName(), 1, exportNames);
        Check(first == ami.Modules[0].ExtractionName() && first == System.IO.Path.GetFileName(second) &&
            first != second, "duplicate AMI names");
        ami.ReplaceModule(ami.Modules[1], new byte[24], null);
        var result = ami.Build(null);
        Check(AmiBios.DwordSum(result, top - 8, 36) == 0 && AmiBios.Load(result).AreaChecksumOk,
            "AMI relinked record and area sums");

        Encoding.ASCII.GetBytes("AMIBOOT ROM").CopyTo(b, 0x10000);
        const int start = 0x11000;
        new byte[] { 0xEA, 0x40, 0x10, 0, 0xF0 }.CopyTo(b, start);
        Encoding.ASCII.GetBytes("NVDAMC/09/08/2003/v3.19").CopyTo(b, start + 5);
        b[start + 0x40] = 0x90;
        Bpl.EndMarker.CopyTo(b, start + 0x100);
        b[start + 0x200] = 1;
        AmiModule.WriteUInt32(b, 0x1FF50, 0u - AmiBios.DwordSum(b, 65536, 65536));
        ami = AmiBios.Load(b);
        var good = ami.ExportBpl();
        var tiny = good.Take(28).ToArray();
        foreach (var bad in new[] { tiny, tiny.Concat(Bpl.EndMarker).ToArray(), good.Take(128).ToArray() })
        {
            string message;
            var odd = new byte[] { 1, 0xFF, 0xAA, 0xAA, 0xBA, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0 };
        Check(Bpl.FindEndMarker(odd, 0, odd.Length) == 10, "NVMM 4.08 end marker with one zero");
        Check(!ami.CheckBpl(bad, out message), "invalid AMI entry or missing marker");
            bool rejected = false;
            try { ami.ReplaceBpl(bad); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected && !ami.IsModified && ami.Build(null).SequenceEqual(b), "AMI rejection preserves image");
        }
        good[0x41] = 0x90;
        ami.ReplaceBpl(good);
        var saved = AmiBios.Load(ami.Build(null));
        Check(saved.BootChecksumOk && saved.BplStart == start && saved.ExportBpl().SequenceEqual(good),
            "AMI BPL relocation and readback");
    }
}
#endif
