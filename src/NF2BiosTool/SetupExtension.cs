using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    public partial class MainWindow
    {
        private byte[] extensionOriginal;

        private bool MoveSelectedToExtension(IList<int> offsets)
        {
            if (!(bios is AwardBios award)) return false;
            if (pendingExtension != null || romsipEditor?.HasPendingEdits == true)
                throw new InvalidOperationException("Apply or discard pending extension and ROMSIP edits before moving settings.");
            var screen = LoadSetupScreen();
            var launcher = screen.Items.SingleOrDefault(i => i.Extension != null);
            var target = new PickDialog.Choice { Label = launcher == null ? "Parent page" : "Extension page", Selected = -1 };
            var choices = new List<PickDialog.Choice> { target };
            var paths = new List<string>();
            if (launcher == null)
            {
                target.Items.Add(new KeyValuePair<int,string>(-1, "Automatic (page with space)"));
                target.Items.AddRange(screen.Pages().Where(p => p.Key > 0));
                var mode = new PickDialog.Choice { Label = "Layout", Selected = (int)ExtensionLayout.Classic };
                foreach (ExtensionLayout layout in Enum.GetValues(typeof(ExtensionLayout)))
                    mode.Items.Add(new KeyValuePair<int,string>((int)layout, layout.ToString()));
                choices.Add(mode);
            }
            else
            {
                var existing = TweakSet.ReadExtension(award, launcher);
                if (!existing.UsesTabs(screen.StockTabs)) paths.Add("");
                paths.AddRange(existing.ExtensionPages);
                for (int i = 0; i < paths.Count; i++)
                    target.Items.Add(new KeyValuePair<int,string>(i, paths[i] == "" ? existing.Name : paths[i]));
            }
            var pick = new PickDialog("Move to extension", "Move " + offsets.Count +
                " selected records. Include dependent settings and their parents. Studio will free the native records on a copy before validating the extension.",
                choices, "Validate", launcher == null ? "Menu label" : null, "Advanced Tweaks") { Owner = this };
            if (pick.ShowDialog() != true) return false;
            var snapshot = BusyWindow.Run("Move to extension", "Reading the image...", () => award.Build(null));
            var template = File.ReadAllBytes(Path.Combine(romDir, NftRom.TemplateName));
            int host = launcher?.Page ?? pick.Result[0];
            var selected = offsets.ToArray();
            var layoutChoice = launcher == null ? (ExtensionLayout)pick.Result[1] : launcher.Layout;
            string path = launcher == null ? "" : paths[pick.Result[0]];
            string title = pick.TextResult?.Trim();
            var progress = new ThemedWindow { Owner = this, Title = "Move to extension", Width = 430,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
                Content = new TextBlock { Text = "Validating Setup, CMOS and boot hooks…", Margin = new Thickness(22) } };
            ExtensionLab.Result result = null;
            Exception failure = null;
            progress.Closing += (s,e) => e.Cancel = result == null && failure == null;
            progress.Loaded += async (s,e) =>
            {
                try { result = await System.Threading.Tasks.Task.Run(() =>
                    AwardBios.MoveToExtension(snapshot, selected, host, title, layoutChoice, path, template)); }
                catch (Exception ex) { failure = ex; }
                progress.Close();
            };
            progress.ShowDialog();
            if (failure != null) throw new InvalidOperationException(failure.Message, failure);
            if (!Dialogs.Confirm(this, "Move to extension", "Validation passed. Move the selected records to the extension on page " +
                result.Host + "? The change stays in memory until you save.", "Move")) return false;
            if (bios != award || !BusyWindow.Run("Move to extension", "Checking the image...", () => award.Build(null)).SequenceEqual(snapshot))
                throw new InvalidOperationException("The image changed during validation. Select the records again.");
            var candidate = AwardBios.Load(result.Image);
            candidate.Repacking = award.Repacking;
            if (extensionOriginal == null) extensionOriginal = award.OriginalImage;
            bios = candidate;
            romsipDocument = new object();
            Log(result.Report);
            RefreshAll();
            return true;
        }
        private sealed class ExtensionRow : SetupItemCells
        {
            public int Number { get; set; }
        }

        /// <summary>The settings of one extension page for the setting dialog; Save goes to the extension draft.</summary>
        private sealed class ExtensionSettingSource : ISettingSource
        {
            /// <summary>Positions in the set of the settings on the edited one's page.</summary>
            public Func<System.Collections.Generic.List<int>> Order;
            /// <summary>Position in the set, -1 for a new setting until its first save.</summary>
            public Func<int> Current;
            public Action<int> Select;
            public Func<string> Name, Page;
            public Func<TweakSettingData> Read;
            public Func<TweakSettingData, bool> Store;
            public Func<int, bool, System.Collections.Generic.IEnumerable<Tuple<int, int>>> Free;

            public string Title => Current() < 0 ? "New setting on " + Page() : Name() + " \u00B7 Extension setting on " + Page();
            public string Target => "the extension";
            public TweakSettingData Load() => Read();
            public bool Save(TweakSettingData d) => Store(d);
            public bool CanMove(int direction) => Neighbor(direction) >= 0;
            public void Move(int direction)
            {
                int k = Neighbor(direction);
                if (k >= 0) Select(k);
            }
            public string Position
            {
                get
                {
                    if (Current() < 0) return "new";
                    var order = Order();
                    return (order.IndexOf(Current()) + 1) + " of " + order.Count;
                }
            }
            public System.Collections.Generic.IEnumerable<Tuple<int, int>> FreeRuns(int count, bool upper) => Free(count, upper);

            private int Neighbor(int direction)
            {
                if (Current() < 0) return -1;
                var order = Order();
                int k = order.IndexOf(Current()) + direction;
                return k >= 0 && k < order.Count ? order[k] : -1;
            }
        }

        /// <summary>Names what applies a setting (CMOS index, mask, writes, early) at boot; null when nothing does.</summary>
        private static Func<int, int, int, bool, string> BootSteps(AwardBios award)
        {
            var commandRate = award.CommandRateHookInfo;
            var romsip = award.RomsipProfilesInfo;
            string late = award.UsesLateHook ? "Late hook" : "ISA ROM";
            return (index, mask, writes, early) =>
                writes > 0 ? (early ? "Early hook" : late) :
                commandRate.State == CommandRateHook.HookState.Applied && commandRate.CmosIndex == index && commandRate.CmosBit == mask ? "Command Rate hook" :
                romsip.State == RomsipProfiles.HookState.Applied && romsip.CmosIndex == index && romsip.CmosMask == mask ? "ROMSIP profile" : null;
        }

        /// <summary>For the Setup editor's BIOS pages: the register writes and boot step of the item stored in (CMOS index, mask).</summary>
        private Func<int, int, Tuple<int, string>> ItemWrites()
        {
            var award = (AwardBios)bios;
            var fields = award.SettingWrites();
            var steps = BootSteps(award);
            return (index, mask) =>
            {
                var f = fields.FirstOrDefault(x => x.CmosIndex == index && x.CmosMask == mask && x.Actions.Count > 0);
                int writes = f == null ? 0 : f.Actions.Count;
                return Tuple.Create(writes, writes > 0 && SetupItemTable.AllRomsip(f.Actions) ? SetupItemTable.RomsipTable : steps(index, mask, writes, f != null && f.Early));
            };
        }

        /// <summary>For the Setup editor's extension pages: the shown extension (staged edits included), as Manage set opens it.</summary>
        private TweakSet ShownExtension(ScreenItem launcher)
        {
            if (pendingExtension == null) return TweakSet.ReadExtension((AwardBios)bios, launcher);
            var set = TweakSet.FromXml(pendingExtension.ToXml());
            if (launcher.ExtensionTabbed) set.PrepareTabs();
            return set;
        }

        private static string RuleText(LinkKind kind)
        {
            switch (kind)
            {
                case LinkKind.EnableWhenEqual: return "editable only when";
                case LinkKind.DisableWhenEqual: return "greyed when";
                case LinkKind.DisableWhenBelow: return "greyed below";
                default: return "greyed above";
            }
        }

        private bool ExtensionAction(Window owner, ScreenItem folder, ScreenItem item, string command)
            => ExtensionAction(owner,folder,item,command,null);

        // Edits made with single commands (Setup editor, setup screen) wait here until "Validate and apply" builds them once.
        private TweakSet pendingExtension;

        // The extension's settings live outside the native Award item array.
        private void CheckExtensionSelector(AwardBios award, SetupScreen proposed, AwardBios candidate = null)
        {
            var info = award.RomsipProfilesInfo;
            if (info.State != RomsipProfiles.HookState.Applied) return;
            ScreenItem Selector(SetupScreen screen) => screen?.Items
                .Where(x => x.Extension != null).SelectMany(x => x.Controls())
                .FirstOrDefault(x => x.CmosIndex == info.CmosIndex && x.Mask == info.CmosMask);
            var old = Selector(LoadSetupScreen(false));
            if (old == null) return;
            var next = Selector(proposed);
            if (next == null && candidate != null && proposed != null)
            {
                var launcher = proposed.Items.SingleOrDefault(x => x.Extension != null);
                if (launcher != null && TweakSet.ReadExtension(candidate, launcher).MigratesAn7Selector(award))
                    next = launcher.Controls().SingleOrDefault(x => x.CmosIndex == 0xB4 && x.Mask == 1);
            }
            if (next == null || next.Name != old.Name || next.Options.Count < 2)
                throw new InvalidOperationException("Remove or rebind the ROMSIP profiles before removing or replacing their extension selector.");
        }

        /// <summary>Shows the staged extension edits in place of the built page.</summary>
        private SetupScreen WithPendingExtension(SetupScreen screen)
        {
            if (pendingExtension == null) return screen;
            var launch = screen.Items.FirstOrDefault(i => i.Extension != null);
            if (launch == null) { if (!liftedExtension) pendingExtension = null; }
            else SetupScreen.ShowExtensionSet(launch, pendingExtension, screen.StockTabs);
            return screen;
        }

        private bool ExtensionPending() => pendingExtension != null;

        // True while a setup edit runs on the image with the extension taken off (AroundExtension).
        private bool liftedExtension;

        private Func<T1, bool> Around<T1>(Func<T1, bool> f) => f == null ? null : (Func<T1, bool>)(x => AroundExtension(() => f(x)));
        private Func<T1, T2, bool> Around<T1, T2>(Func<T1, T2, bool> f) => f == null ? null : (Func<T1, T2, bool>)((x, y) => AroundExtension(() => f(x, y)));
        private Func<T1, T2, T3, bool> Around<T1, T2, T3>(Func<T1, T2, T3, bool> f) => f == null ? null : (Func<T1, T2, T3, bool>)((x, y, z) => AroundExtension(() => f(x, y, z)));

        /// <summary>Setup screen edits on the BIOS's own pages run with the extension taken off (AroundExtension).</summary>
        private SetupActions AroundExtension(SetupActions a)
        {
            // Reorder and Move only change layout words (page and row): they need no room, so the extension's own
            // [Press Enter] entry can be placed like any other. Moves that involve it run on the image as it is.
            var move = a.Move; var moveMany = a.MoveMany;
            if (move != null) a.Move = (o, w) => IsExtensionLauncher(o) ? move(o, w) : AroundExtension(() => move(o, w));
            if (moveMany != null) a.MoveMany = (list, w) => list.Any(IsExtensionLauncher) ? moveMany(list, w) : AroundExtension(() => moveMany(list, w));
            a.EditText = Around(a.EditText); a.Hide = Around(a.Hide);
            a.Remove = Around(a.Remove); a.Options = Around(a.Options); a.BlankLine = Around(a.BlankLine); a.Defaults = Around(a.Defaults);
            a.AddLabel = Around(a.AddLabel); a.StatusType = Around(a.StatusType); a.SubItem = Around(a.SubItem);
            a.DependsOn = Around(a.DependsOn); a.DependsOnMany = Around(a.DependsOnMany);
            return a;
        }

        /// <summary>True for the installed Setup extension's [Press Enter] entry.</summary>
        private bool IsExtensionLauncher(int offset)
        {
            AwardModule sm, lm; byte[] ext;
            if (liftedExtension || !SetupModules(out sm, out lm, out ext)) return false;
            try { return TweaksMenu.Detect(sm.GetData(), lm.GetData()).ExtensionOffset == offset; }
            catch (Exception) { return false; }
        }

        /// <summary>Setup editor edits on the BIOS's own pages run with the extension taken off (AroundExtension).</summary>
        private SetupEditorActions AroundExtension(SetupEditorActions a)
        {
            a.SaveText = Around(a.SaveText); a.SaveDefaults = Around(a.SaveDefaults); a.HideMany = Around(a.HideMany);
            a.RemoveMany = Around(a.RemoveMany); a.SubItemMany = Around(a.SubItemMany); a.BlankLineMany = Around(a.BlankLineMany);
            a.StatusMany = Around(a.StatusMany); a.AddSetting = Around(a.AddSetting); a.EditSetting = Around(a.EditSetting);
            a.AddSetToPage = Around(a.AddSetToPage); a.CurrentValues = Around(a.CurrentValues); a.RemovePage = Around(a.RemovePage);
            a.AddPageUnder = Around(a.AddPageUnder);
            if (a.AddTab != null) { var t = a.AddTab; a.AddTab = () => AroundExtension(t); }
            return a;
        }

        /// <summary>
        /// Runs a setup edit (pages, settings, label lines, texts, removals) with the installed Setup extension taken off the
        /// end of the item range and of _EN_CODE.BIN, then puts the extension back after the new ends. Without this the
        /// extension's entry and hook block every record added after them and every record removed before them, and
        /// texts added after its page data would be cut off when it is rebuilt. If it no longer fits, the edit is undone.
        /// </summary>
        private bool AroundExtension(Func<bool> op)
        {
            var award = bios as AwardBios;
            AwardModule sm, lm;
            byte[] ext;
            if (liftedExtension || award == null || !SetupModules(out sm, out lm, out ext)) return op();
            byte[] sys = (byte[])sm.GetData().Clone(), lang = (byte[])lm.GetData().Clone();
            TweaksMenu.ExtensionTail tail;
            var held = setup?.ExtensionItems.Select(item =>
                Tuple.Create((int)item.CmosIndex, (int)item.CmosMask, "Setup extension: " + item.Name)).ToList();
            if (held == null || held.Count == 0) held = TweaksMenu.ExtensionCmosBits(sys, lang);
            var installedBits = held.ToList();
            if (pendingExtension != null)
                held.AddRange(pendingExtension.Settings.Where(x => !x.IsLabelLine).Select(x =>
                    Tuple.Create(x.Item.CmosIndex, x.Item.CmosMask, "Pending extension: " + x.Item.Name)));
            try { tail = TweaksMenu.LiftExtension(sys, ref lang); }
            catch (Exception) { return op(); }
            if (tail == null) return op();
            const string Changing = "Changing the setup pages";
            var snapshot = BusyWindow.Run(Changing, "Taking the Setup extension off for the change...", () => award.Build(null));
            award.LiftedEarly = award.EarlyHookInfo.Fields.Where(f => installedBits.Any(bit =>
                bit.Item1 == f.CmosIndex && bit.Item2 == f.CmosMask)).ToList();
            var original = award.OriginalImage;
            var putBack = award.SaveSetupState(sm, lm);
            bios.ReplaceModule(sm, sys, null);
            bios.ReplaceModule(lm, lang, null);
            byte[] liftedSys = sm.GetData(), liftedLang = lm.GetData();
            liftedExtension = true;
            award.SkipExtensionRom = true;
            AwardSetup.HeldBits = held;
            TweaksMenu.HeldPage = tail.HostPage;
            bool result = false;
            try
            {
                setup = AwardSetup.Parse(sys, lang);
                RefreshTweaks();
                result = op();
            }
            finally
            {
                liftedExtension = false;
                award.SkipExtensionRom = false;
                award.LiftedEarly = null;
                AwardSetup.HeldBits = null;
                TweaksMenu.HeldPage = 0;
                try
                {
                    AwardModule sm2, lm2;
                    byte[] ext2;
                    if (!SetupModules(out sm2, out lm2, out ext2)) throw new InvalidOperationException("The image changed during the edit.");
                    byte[] s2 = (byte[])sm2.GetData().Clone(), l2 = (byte[])lm2.GetData().Clone();
                    // cancelled or nothing changed: the modules as they were, so the image doesn't count as modified
                    if (sm2 == sm && lm2 == lm && s2.SequenceEqual(liftedSys) && l2.SequenceEqual(liftedLang)) putBack();
                    else BusyWindow.Run(Changing, "Putting the Setup extension back...", () =>
                    {
                        TweaksMenu.RestoreExtension(s2, ref l2, tail);
                        bios.ReplaceModule(sm2, s2, null);
                        bios.ReplaceModule(lm2, l2, null);
                    });
                }
                catch (Exception ex)
                {
                    if (extensionOriginal == null) extensionOriginal = original;
                    bios = AwardBios.Load(snapshot);
                    ((AwardBios)bios).Repacking = award.Repacking;
                    romsipDocument = new object();
                    result = false;
                    Dialogs.Error(this, "Setup extension", ex.Message + "\n\nThe edit was undone.");
                }
                RefreshAll();
            }
            return result;
        }

        private bool ApplyPendingExtension(Window owner)
        {
            if (pendingExtension == null) return false;
            return ExtensionAction(owner, null, null, "ApplyPending", null);
        }

        private void DiscardPendingExtension()
        {
            if (pendingExtension == null) return;
            pendingExtension = null;
            Log("Discarded the extension changes that were not applied");
            RefreshSetupEditor();
            RefreshSaveState();
        }

        // Label and help typed in the Setup editor's panel, for the "Text" command.
        private string extensionTextName, extensionTextHelp;
        private bool ExtensionText(Window owner, ScreenItem folder, ScreenItem item, string label, string help)
        {
            extensionTextName=label;
            extensionTextHelp=help;
            try { return ExtensionAction(owner,folder,item,"Text",null); }
            finally { extensionTextName=extensionTextHelp=null; }
        }

        private bool ExtensionAction(Window owner, ScreenItem folder, ScreenItem item, string command, ScreenItem[] selection)
        {
            try
            {
                var launch=LoadSetupScreen().Items.FirstOrDefault(x=>x.Extension!=null);
                if (launch==null) throw new InvalidOperationException("Reopen the preview for the current BIOS.");
                if (command=="RemovePage")
                {
                    if (!string.IsNullOrEmpty(folder.ExtensionPath))
                    {
                        var parent=launch;
                        while (true)
                        {
                            var child=parent.Extension.Single(x=>x.Extension!=null &&
                                (x.ExtensionPath==folder.ExtensionPath || folder.ExtensionPath.StartsWith(x.ExtensionPath+"/",StringComparison.Ordinal)));
                            if (child.ExtensionPath==folder.ExtensionPath)
                                return OpenExtensionEditor(launch.Page,owner,parent,child,"Remove");
                            parent=child;
                        }
                    }
                    if (romsipEditor?.HasPendingEdits==true)
                        throw new InvalidOperationException("Apply or discard pending ROMSIP edits first.");
                    var award=(AwardBios)bios;
                    if (!Dialogs.Confirm(owner,"Remove extension page","Remove "+launch.Name+
                        ", all its settings and subpages, and its register writes and boot hooks? A previously replaced ISA ROM cannot be restored by this operation.","Remove","Cancel",true)) return false;
                    CheckExtensionSelector(award, null);
                    var candidate=BusyWindow.Run("Remove extension page","Taking the extension out and checking the image...",
                        () => AwardBios.Load(TweaksMenu.RemoveExtension(award.Build(null))));
                    candidate.Repacking=award.Repacking;
                    if (extensionOriginal==null) extensionOriginal=award.OriginalImage;
                    bios=candidate;
                    pendingExtension=null;
                    romsipDocument=new object();
                    RefreshAll();
                    Log("Removed Setup extension "+launch.Name);
                    return true;
                }
                if (command=="Export") return ExportExtension(owner);
                if (command=="Preview")
                {
                    OpenSetupScreen(launch.Page,launch.Offset,item?.IsExtensionTab==true ? item.ExtensionPath : folder.ExtensionPath,
                        item?.IsExtensionTab==true ? 0 : folder.Extension.IndexOf(item));
                    return false;
                }
                return OpenExtensionEditor(launch.Page,owner,folder,item,command,selection);
            }
            catch (Exception ex) { Dialogs.Error(owner,"Setup extension",ex.Message); return false; }
        }

        private bool OpenExtensionLab(int page) => OpenExtensionEditor(page,this,null,null,null);

        // A whole extension read from a file, opened in the extension editor for another BIOS (InsertExtension).
        private TweakSet importedExtension;

        /// <summary>
        /// Saves the installed extension (staged edits included) as one portable set: menu label, layout, pages and tabs,
        /// settings with options, help, defaults, links, current values, register writes, early writes and Command Rate.
        /// Nothing BIOS-specific is stored: another BIOS rebuilds the launcher, defaults records, page module and ROM.
        /// </summary>
        private bool ExportExtension(Window owner)
        {
            var award = bios as AwardBios;
            var installed = award == null ? null : LoadSetupScreen().Items.FirstOrDefault(i => i.Extension != null);
            if (installed == null) throw new InvalidOperationException("This BIOS has no Setup extension.");
            var set = pendingExtension != null ? TweakSet.FromXml(pendingExtension.ToXml()) : TweakSet.ReadExtension(award, installed);
            if (string.IsNullOrWhiteSpace(set.Name)) set.Name = SetupText.FromBios(installed.Name).Trim();
            var dlg = new SaveFileDialog { Filter = TweakSet.SaveFilter, InitialDirectory = tweaksDir, DefaultExt = TweakSet.Extension,
                FileName = string.Concat(set.Name.Split(Path.GetInvalidFileNameChars())).Trim() };
            if (dlg.ShowDialog(owner) != true) return false;
            File.WriteAllText(dlg.FileName, set.ToXml());
            Log("Exported the Setup extension " + set.Name + " (" + set.Settings.Count + " lines" +
                (pendingExtension != null ? ", staged edits included" : "") + ") to " + dlg.FileName);
            return false;
        }

        /// <summary>
        /// Inserts an exported extension into this BIOS under the given host page: checks what this BIOS can take,
        /// then opens the extension editor with the set loaded. Validate and apply builds and connects it.
        /// </summary>
        private bool InsertExtension(int page)
        {
            var award = bios as AwardBios;
            if (award == null) return false;
            if (LoadSetupScreen().Items.Any(i => i.Extension != null))
                throw new InvalidOperationException("This BIOS already has a Setup extension. Remove it first, or add the file's settings with Add set to page.");
            var dlg = new OpenFileDialog { Filter = TweakSet.FileFilter, InitialDirectory = tweaksDir };
            if (dlg.ShowDialog(this) != true) return false;
            var set = TweakSet.FromXml(File.ReadAllText(dlg.FileName));
            if (set.Settings.Count == 0) throw new InvalidOperationException("The file has no settings.");
            var orphans = set.WithoutParent();
            var notes = ExtensionPortability(award, set);
            if (orphans.Count > 0)
                notes.Add("The file does not have the setting these depend on, so they lose that rule: " + string.Join(", ", orphans.Select(x => x.Item.Name)) + ".");
            if (notes.Count > 0 && !Dialogs.Confirm(this, "Insert extension", "Before inserting " + (set.Name ?? "the extension") + " under page " + page + ":\n\n" +
                    string.Join("\n", notes.Select(n => "• " + n)) + "\n\nOpen it in the extension editor?", "Open", "Cancel"))
                return false;
            orphans.ForEach(TweakSet.DropParent);
            importedExtension = set;
            return OpenExtensionEditor(page, this, null, null, null);
        }

        /// <summary>What another BIOS has to do differently for this set (lines for the user; empty when nothing).</summary>
        private System.Collections.Generic.List<string> ExtensionPortability(AwardBios award, TweakSet set)
        {
            var notes = new System.Collections.Generic.List<string>();
            int langDi, loader, thunkOff, thunkSeg;
            if (!TweaksMenu.FindModuleLoader(SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F)), out langDi, out loader, out thunkOff, out thunkSeg))
                notes.Add("Award's module loader was not found in this BIOS: the page module cannot be loaded, so the build will refuse.");
            AwardModule sm, lm; byte[] ext;
            if (SetupModules(out sm, out lm, out ext))
            {
                var map = AwardSetup.Parse(sm.GetData(), lm.GetData());
                var clash = set.Settings.Where(x => !x.IsLabelLine && set.Conflicts(map, i => false).Any(c => c.StartsWith(x.Item.Name + ":"))).ToList();
                if (clash.Count > 0)
                    notes.Add(clash.Count + " setting(s) use CMOS bits this BIOS already uses (" + string.Join(", ", clash.Take(4).Select(x => x.Item.Name)) +
                        (clash.Count > 4 ? ", ..." : "") + "). They move to free bits when built.");
            }
            int early = set.Settings.Count(x => x.Early);
            if (early > 0)
            {
                var hook = award.EarlyHookInfo;
                notes.Add(early + " setting(s) write registers early (after memory init). " + (hook.State == EarlyHook.HookState.Unsupported
                    ? "This BIOS has no recognised early hook site: clear Early on them, or the build fails."
                    : hook.State == EarlyHook.HookState.Applied ? "The shared early hook runs native writes first, then extension writes."
                    : "The early hook is added to this BIOS."));
            }
            int table = set.Settings.Count(x => x.Writes.Any(w => w.IsRomsip));
            if (table > 0)
            {
                var romsip = award.RomsipProfilesInfo;
                bool profiles = romsip.State == RomsipProfiles.HookState.Applied || set.Settings.Any(x => x.Profiles.Count > 0);
                notes.Add(table + (!romsip.Supported ? " setting(s) are applied by the ROMSIP table and will do nothing on this board: " + romsip.Reason + ". You can leave them out when applying the page."
                    : profiles ? " setting(s) are patched into the selected ROMSIP table: Save and Exit programs the flash slot again and resets. If a value stops the board, clear CMOS to start on the fail-safe table, then change it and save. Keep a way to reflash for extreme values."
                    : " setting(s) change the ROMSIP table and do nothing until the ROMSIP profile selector is installed (ROMSIP tab, Profiles, Setup profiles)."));
            }
            bool cr = set.Settings.Any(x => x.IsCommandRate);
            if (cr)
            {
                notes.Add(award.CommandRateHookInfo.State == CommandRateHook.HookState.Applied
                    ? "The existing Command Rate binding is retained while its setting remains. Only one setting can control the hook."
                    : "After applying the extension, select a CPC off (2T) BPL and connect Command Rate on the BIOS patches tab.");
            }
            var upper = UpperCmos.Detect(award.SystemModule.GetData());
            if (set.Settings.Any(x => !x.IsLabelLine && x.Item.CmosIndex >= 0x80 && !upper.CanAllocate(x.Item.CmosIndex)))
                notes.Add(upper.Applied
                    ? string.Format("Settings above 7Fh must sit in the upper CMOS bank ({0:X2}h-{1:X2}h): the others are moved.", upper.AllocationFirst, upper.Last)
                    : "Settings in the upper CMOS bank need it enabled (CMOS map: Enable upper CMOS...): until then they are moved to 40h-79h.");
            else if (set.Settings.Any(x => !x.IsLabelLine && upper.CanAllocate(x.Item.CmosIndex)))
                notes.Add("Settings in the upper CMOS bank keep their values only while the bank stays enabled; after flashing, enter Setup and save once (upper checksum).");
            return notes;
        }

        private bool OpenExtensionEditor(int page, Window owner, ScreenItem folder, ScreenItem item, string command, ScreenItem[] selection=null)
        {
            var award = bios as AwardBios;
            if (award == null) return false;
            var hostScreen=LoadSetupScreen();
            var installed = hostScreen.Items.FirstOrDefault(i => i.Extension != null);
            bool editing = installed != null;
            if (romsipEditor?.HasPendingEdits == true)
                throw new InvalidOperationException("Apply or discard pending ROMSIP edits before building an extension.");

            var win = new ThemedWindow { Owner = owner, Title = "Setup extension  •  Page " + page,
                Width = Math.Min(1240,SystemParameters.WorkArea.Width), Height = Math.Min(650,SystemParameters.WorkArea.Height),
                MinWidth = 640, MinHeight = 420, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var root = new DockPanel { Margin = new Thickness(16) };
            win.Content = root;
            var name = new TextBox { Text = "Advanced Tweaks", MaxLength = 30 };
            // Commands use the set's order. Keep links after the settings and prevent view-only sorting.
            var list = new DataGrid {
                Margin=new Thickness(0,10,0,4),AutoGenerateColumns=false,IsReadOnly=true,
                CanUserSortColumns=false,CanUserReorderColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
                SelectionMode=DataGridSelectionMode.Extended,SelectionUnit=DataGridSelectionUnit.FullRow,
                HeadersVisibility=DataGridHeadersVisibility.Column
            };
            var pageColumn=SetupItemTable.AddColumns(list).Page;
            var heading=new DockPanel();
            var exports=new StackPanel { Orientation=Orientation.Horizontal,Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center };
            DockPanel.SetDock(exports,Dock.Right);
            heading.Children.Add(exports);
            heading.Children.Add(name);
            var tools = new WrapPanel();
            var rowTools=new WrapPanel();
            var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,6) };
            void AddDocked(UIElement control, Dock side)
            {
                DockPanel.SetDock(control,side);
                root.Children.Add(control);
            }
            AddDocked(new TextBlock { Text = "Menu label", Margin = new Thickness(0,0,0,6) }, Dock.Top);
            AddDocked(heading,Dock.Top);
            var layoutBar=new WrapPanel { Margin=new Thickness(0,8,0,0) };
            AddDocked(layoutBar,Dock.Top);
            AddDocked(tools,Dock.Top);
            AddDocked(footer,Dock.Bottom);
            var working = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0,4,0,2), Visibility = Visibility.Collapsed };
            AddDocked(working,Dock.Bottom);
            AddDocked(status,Dock.Bottom);
            root.Children.Add(list);
            // The draft replaces the installed extension. Reserve its siblings
            // from the working set, including edits that are still pending.
            var nativeMap = AwardSetup.Parse(award.SystemModule.GetData(), SafeData(LanguageModule(award)));
            var snapshot=BusyWindow.Run("Setup extension","Reading the extension...",() => award.Build(null));
            bool quick = command!=null && command!="Manage";
            var set = editing ? (pendingExtension!=null ? TweakSet.FromXml(pendingExtension.ToXml()) : TweakSet.ReadExtension(award,installed)) :
                importedExtension!=null ? TweakSet.FromXml(importedExtension.ToXml()) : new TweakSet();
            bool imported = !editing && importedExtension!=null;
            // Automatic would put a set without pages on a tab of its own, one level more than the set has.
            if (imported && set.Layout==ExtensionLayout.Automatic && !HasPages(set)) set.Layout=ExtensionLayout.Classic;
            importedExtension = null;
            string current = folder?.ExtensionPath ?? "";
            bool Tabbed() => set.UsesTabs(hostScreen.StockTabs);
            var layout=new ComboBox { Width=184, ItemsSource=new[]{"Classic Award",
                hostScreen.StockTabs ? "Automatic (tabbed)" : "Automatic (classic)","Tabbed Award"}, SelectedIndex=(int)set.Layout };
            layoutBar.Children.Add(new TextBlock { Text="Layout",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0) });
            layoutBar.Children.Add(layout);
            var tabTools=new WrapPanel { Margin=new Thickness(8,0,0,0) };
            layoutBar.Children.Add(tabTools);
            var tabList=new ComboBox { Width=140,ToolTip="Active extension tab" };
            tabTools.Children.Add(tabList);
            bool updatingTabs=false;
            bool HasPages(TweakSet s) => s.ExtensionPages.Count>0 || s.Settings.Any(x=>x.ExtensionPage.Length>0);
            string[] Tabs() => Paths().Where(p=>p.Length>0 && !p.Contains("/")).ToArray();
            string Destination(string path) => Tabbed() && path=="" ? (string)tabList.SelectedItem : path;
            int selectedIndex=-1;
            int[] indices=Array.Empty<int>();
            if (imported && !string.IsNullOrWhiteSpace(set.Name)) name.Text=set.Name.Trim();
            if (editing)
            {
                name.Text=set.Name;
                if (item!=null && (!item.Placeholder || item.ExtensionLabelLine) && item.Extension==null)
                {
                    indices=(selection ?? new[]{item}).Select(row=>{
                        int ordinal=folder.Extension.IndexOf(row);
                        int index=set.Settings.FindIndex(x=>x.ExtensionPage==current && ordinal--==0);
                        if (index<0 || (row.Placeholder && !row.ExtensionLabelLine) || row.Extension!=null ||
                            set.Settings[index].Item.Name.TrimEnd()!=row.Name ||
                            set.Settings[index].Item.CmosIndex!=row.CmosIndex || set.Settings[index].Item.CmosMask!=row.Mask)
                            throw new InvalidOperationException("The selected setting changed. Reopen the preview.");
                        return index;
                    }).OrderBy(x=>x).ToArray();
                    selectedIndex=indices.First();
                }
            }
            Func<int,int,int,bool,string> bootSteps=null;
            void Refresh(int selected)
            {
                tabTools.Visibility=Tabbed() ? Visibility.Visible : Visibility.Collapsed;
                if (Tabbed())
                {
                    set.PrepareTabs();
                    var tabs=Tabs();
                    updatingTabs=true;
                    tabList.ItemsSource=tabs;
                    if (!Paths().Contains(current) || current=="") current=tabs[0];
                    tabList.SelectedItem=current.Split('/')[0];
                    updatingTabs=false;
                }
                else if (!Paths().Contains(current)) current="";
                var links=Paths().Skip(1).ToList();
                pageColumn.Visibility=links.Count==0 ? Visibility.Collapsed : Visibility.Visible;
                bootSteps=bootSteps ?? BootSteps(award);
                var rows=set.Settings.Select((x,i)=>SetupItemTable.Fill(new ExtensionRow { Number=i+1,First=i+1 },set,x,bootSteps)).ToList();
                foreach (var path in links)
                {
                    int slash=path.LastIndexOf('/');
                    int lines=set.Settings.Count(x=>x.ExtensionPage==path) +
                        links.Count(p=>p.StartsWith(path+"/",StringComparison.Ordinal) && p.IndexOf('/',path.Length+1)<0);
                    rows.Add(SetupItemTable.FillLink(new ExtensionRow { Number=rows.Count+1,First=rows.Count+1 },path.Substring(slash+1),
                        slash<0 ? "" : path.Substring(0,slash),Tabbed() && slash<0,lines));
                }
                list.ItemsSource=rows;
                list.SelectedIndex = Math.Min(selected,list.Items.Count-1);
                if (list.SelectedItem!=null) list.ScrollIntoView(list.SelectedItem);
                status.Text = $"{set.Settings.Count} settings   •   {links.Count} page links   •   {rows.Count} / 255 rows, subject to available BIOS space";
            }
            Button Button(Panel bar,string label,Action action)
            {
                var b = new Button { Content = label, Margin = bar==exports ? new Thickness(0) : bar==tabTools ? new Thickness(4,0,0,0) : new Thickness(0,8,6,0) };
                b.Click += (sender,args) => {
                    try { action(); }
                    catch (Exception ex) { Dialogs.Error(win,"Setup extension",ex.Message); }
                };
                bar.Children.Add(b);
                return b;
            }
            bool Edit(int index)
            {
                if (index < 0 && set.Settings.Count >= 255) throw new InvalidOperationException("The extension is full.");
                MainWindow.TweakSettingData Read()
                {
                    var data = ReadTweakSetting(-1);
                    data.ShowCurrent = index >= 0 && set.Settings[index].ShowsCurrent;
                    if (index < 0) return data;
                    var x = set.Settings[index];
                    var def = x.Item;
                    var field = new NftField();
                    field.Lut.AddRange(x.Lut);
                    data.Name = def.Name;
                    data.Help = def.Help;
                    data.Cmos = def.CmosIndex.ToString("X2");
                    data.Mask = def.CmosMask.ToString("X2");
                    data.Early = x.Early;
                    data.Relative = x.Relative;
                    data.KeyIn = def.KeyInMax > 0;
                    data.KeyInHex = def.KeyInHex;
                    data.KeyInMax = def.KeyInMax.ToString();
                    data.HasHiddenOptions = def.KeyInMax == 0 && x.HiddenOptions?.Any(h => h) == true;
                    data.Options = LookupRows(def,field).ToList();
                    data.Writes = x.Writes.Select(w => TweakWriteRow.From(w)).ToList();
                    return data;
                }
                SettingDialog editor = null;
                bool Store(MainWindow.TweakSettingData d)
                {
                    try
                    {
                        var parsed = ParseSetting(d);
                        parsed.ExtensionPage=index<0 ? current : set.Settings[index].ExtensionPage;
                        // a copy: a setting the set refuses leaves the draft as it was, renamed parents included
                        var copy = TweakSet.FromXml(set.ToXml());
                        copy.Name=name.Text;
                        // the dialog does not show these: status, defaults, hidden options, ROMSIP profiles, parent...
                        if (index >= 0) parsed.KeepDetails(set.Settings[index]);
                        parsed.ShowsCurrent=d.ShowCurrent == true && LiveValues.ExtensionField(parsed)!=null;
                        if (index < 0) copy.Settings.Add(parsed);
                        else
                        {
                            var old=set.Settings[index];
                            copy.Settings[index] = parsed;
                            // sub-items follow a renamed parent
                            foreach (var child in copy.Settings.Where(c=>c.DependsOn==old.Item.Name && (c.DependsOnPage ?? "")==old.ExtensionPage))
                                child.DependsOn=parsed.Item.Name;
                        }
                        set = TweakSet.FromXml(copy.ToXml());
                        if (index < 0) index=set.Settings.Count-1;
                        Refresh(index);
                        return true;
                    }
                    catch (Exception ex) { Dialogs.Error(editor,"Setting",ex.Message); return false; }
                }
                var source=new ExtensionSettingSource {
                    // label lines have their own dialog
                    Order=() => Enumerable.Range(0,set.Settings.Count).Where(k => !set.Settings[k].IsLabelLine &&
                        set.Settings[k].ExtensionPage==set.Settings[index].ExtensionPage).ToList(),
                    Name=() => set.Settings[index].Item.Name.Trim(),
                    Page=() => { string path=index<0 ? current : set.Settings[index].ExtensionPage; return path=="" ? name.Text.Trim() : path; },
                    Current=() => index,
                    Select=k => { index=k; list.SelectedIndex=k; list.ScrollIntoView(list.SelectedItem); },
                    Read=Read, Store=Store,
                    Free=(count,upper) => nativeMap.FreeRuns(count, upper, -1, set.Settings.Where((setting, j) => j != index)),
                };
                editor = new SettingDialog(source,setup?.Upper?.Applied == true) { Owner = win };
                return editor.ShowDialog()==true || editor.SavedAny;
            }
            bool EditLabelLine(int index)
            {
                var x=set.Settings[index];
                var text=LabelLineText(win,x.Item.Name,x.Item.Help);
                if (text==null || (text.Item1==x.Item.Name && text.Item2==(x.Item.Help ?? ""))) return false;
                x.Item.Name=text.Item1;
                x.Item.Help=text.Item2;
                return true;
            }
            System.Collections.Generic.List<string> Paths()
            {
                var paths=new System.Collections.Generic.List<string>{""};
                foreach (string declared in set.ExtensionPages.Concat(set.Settings.Select(x=>x.ExtensionPage)))
                {
                    string path=declared;
                    while (path.Length>0)
                    {
                        if (!paths.Contains(path)) paths.Add(path);
                        int slash=path.LastIndexOf('/');
                        path=slash<0 ? "" : path.Substring(0,slash);
                    }
                }
                return paths;
            }

            bool AddPage(bool tab=false)
            {
                var paths=Paths();
                if (tab) paths=new System.Collections.Generic.List<string>{""};
                else if (Tabbed()) paths.Remove("");
                var host=new PickDialog.Choice { Label="Entry on", Selected=Math.Max(0,paths.IndexOf(current)) };
                for (int i=0;i<paths.Count;i++) host.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(i,paths[i]=="" ? name.Text : paths[i]));
                var settings=new PickDialog.Choice { Label="Settings", Selected=-1 };
                settings.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(-1,"(none: start with a DUMMY label line)"));
                var files=TweakSet.FilesIn(tweaksDir);
                for (int i=0;i<files.Count;i++) settings.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(i,Path.GetFileNameWithoutExtension(files[i])));
                var prompt=tab ? new PickDialog("Add extension tab","Add a tab inside this extension. All tab labels must fit on one line.",
                    new[]{settings},"Add tab","Label","Tweaks",41) { Owner=win } :
                    new PickDialog("Add extension page","Add a [Press Enter] item to the selected parent. The placeholder disappears when the first setting or subpage is added.",
                    new[]{host,settings},"Add page","Label","Extra Tweaks",41) { Owner=win };
                if (prompt.ShowDialog()!=true) return false;
                string label=prompt.TextResult.Trim();
                if (label.Length==0 || label.Contains("/") || label.Any(c=>c<32 || c>126))
                    throw new ArgumentException("Enter a printable page name without slashes.");
                string parent=tab ? "" : paths[prompt.Result[0]];
                string path=(parent.Length==0 ? "" : parent+"/")+label;
                if (Paths().Contains(path)) throw new ArgumentException("This page already exists.");
                int file=prompt.Result[tab ? 0 : 1];
                var added=file<0 ? new TweakSet() : TweakSet.FromXml(File.ReadAllText(files[file]));
                if (file>=0 && !PreviewSet(win,label,files[file],SetPreview.ForExtension(added,set,path),out _,tab ? "Add tab" : "Add page")) return false;
                if (tab) current=path;
                set.ExtensionPages.Add(path);
                // same as Add set to page: pages and parent links move under the new page together
                set=set.WithExtensionSet(added,path,ApplyMode.Add);
                Refresh(set.Settings.Count+Paths().IndexOf(path)-1);
                return true;
            }

            bool EditLink(string old)
            {
                int oldSlash=old.LastIndexOf('/');
                string oldParent=oldSlash<0 ? "" : old.Substring(0,oldSlash);
                bool isTab=Tabbed() && !old.Contains("/");
                var parents=Paths().Where(p=>p!=old && !p.StartsWith(old+"/",StringComparison.Ordinal)).ToList();
                if (Tabbed() && !isTab) parents.Remove("");
                var host=new PickDialog.Choice { Label="Entry on",Selected=parents.IndexOf(oldParent) };
                for (int i=0;i<parents.Count;i++) host.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(i,parents[i]=="" ? name.Text : parents[i]));
                var prompt=isTab ? new PickDialog("Rename extension tab","Choose a label for this tab.",new PickDialog.Choice[0],"Rename","Label",old,41) { Owner=win } :
                    new PickDialog("Edit [Press Enter]","Move the entry or rename its page. All nested settings follow it.",
                    new[]{host},"Apply","Label",old.Substring(oldSlash+1),41) { Owner=win };
                if (prompt.ShowDialog()!=true) return false;
                string label=prompt.TextResult.Trim();
                string parent=isTab ? "" : parents[prompt.Result[0]];
                if (label.Length==0 || label.Contains("/") || label.Any(c=>c<32 || c>126))
                    throw new ArgumentException("Enter a printable page name without slashes.");
                string path=(parent.Length==0 ? "" : parent+"/")+label;
                if (path==old) return false;
                if (Paths().Contains(path))
                    throw new ArgumentException("This page already exists.");
                for (int i=0;i<set.ExtensionPages.Count;i++)
                {
                    string p=set.ExtensionPages[i];
                    if (p==old || p.StartsWith(old+"/",StringComparison.Ordinal)) set.ExtensionPages[i]=path+p.Substring(old.Length);
                }
                foreach (var x in set.Settings.Where(x=>x.ExtensionPage==old || x.ExtensionPage.StartsWith(old+"/",StringComparison.Ordinal)))
                    x.ExtensionPage=path+x.ExtensionPage.Substring(old.Length);
                foreach (var x in set.Settings.Where(x=>x.DependsOn!=null && (x.DependsOnPage==old || (x.DependsOnPage ?? "").StartsWith(old+"/",StringComparison.Ordinal))))
                    x.DependsOnPage=path+x.DependsOnPage.Substring(old.Length);
                if (current==old || current.StartsWith(old+"/",StringComparison.Ordinal)) current=path+current.Substring(old.Length);
                return true;
            }
            // Takes a [Press Enter] page or a tab away, with its lines or without them.
            bool RemoveLink(string path)
            {
                int slash=path.LastIndexOf('/');
                string label=path.Substring(slash+1);
                bool isTab=Tabbed() && slash<0;
                if (isTab && Tabs().Length==1)
                    throw new InvalidOperationException("The tabbed layout needs at least one tab. To put the settings straight on the extension's page, set Layout to Classic Award (Manage set...).");
                bool empty=!Paths().Any(p=>p.StartsWith(path+"/",StringComparison.Ordinal)) && set.Settings.All(x=>x.ExtensionPage!=path);
                if (isTab || empty)
                {
                    if (!Dialogs.Confirm(win,isTab ? "Remove tab" : "Remove page","Remove "+label+(empty ? "?" : " and all its settings and subpages?"),"Remove","Cancel",true)) return false;
                    set.RemoveExtensionPage(path);
                    return true;
                }
                string above=slash<0 ? name.Text.Trim() : path.Substring(0,slash);
                var answer=Dialogs.Ask(win,DialogKind.Question,"Remove page","What should happen to the settings and subpages of "+label+"?",null,
                    new DialogChoice("Keep them",MessageBoxResult.Yes,ChoiceStyle.Primary) { Description="Remove only the [Press Enter] entry. Its settings and subpages move to "+above+"." },
                    new DialogChoice("Remove them too",MessageBoxResult.No,ChoiceStyle.Danger) { Description="Remove the entry with all its settings, register writes and subpages." },
                    DialogChoice.Cancel());
                if (answer==MessageBoxResult.Yes) set.DissolvePage(path);
                else if (answer==MessageBoxResult.No) set.RemoveExtensionPage(path);
                else return false;
                return true;
            }
            bool MoveTo(int index, int[] group=null)
            {
                var paths=Paths();
                if (Tabbed()) paths.Remove("");
                var pick=new PickDialog.Choice { Label="Page", Selected=paths.IndexOf(set.Settings[index].ExtensionPage) };
                for (int i=0;i<paths.Count;i++) pick.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(i,paths[i]=="" ? name.Text : paths[i]));
                var dlg=new PickDialog(group?.Length>1 ? "Move settings" : "Move setting","Select the destination page.",new[]{pick}) { Owner=win };
                if (dlg.ShowDialog()!=true) return false;
                set.MoveSettings((group ?? new[]{index}).Select(k => set.Settings[k]), paths[dlg.Result[0]]);
                Refresh(index);
                return true;
            }
            bool AddSet(string target)
            {
                target=Destination(target);
                string label=target=="" ? name.Text : target;
                string file=PickTweakSet(win,label);
                if (file==null) return false;
                var added=TweakSet.FromXml(File.ReadAllText(file));
                if (!PreviewSet(win,label,file,SetPreview.ForExtension(added,set,target),out var choice)) return false;
                var mode=choice==AddSetMode.Merge ? ApplyMode.Merge : choice==AddSetMode.Replace ? ApplyMode.Replace : ApplyMode.Add;
                // Importing an exported extension into a fresh editor should
                // restore its tab structure instead of nesting it under Main.
                if (set.Settings.Count==0 && (set.ExtensionPages.Count==0 ||
                    (set.ExtensionPages.Count==1 && set.ExtensionPages[0]=="Main")) &&
                    added.Layout!=ExtensionLayout.Classic && HasPages(added))
                {
                    set=added;
                    layout.SelectedIndex=(int)set.Layout;
                    current="";
                }
                else set=set.WithExtensionSet(added,target,mode);
                Refresh(set.Settings.FindLastIndex(x=>x.ExtensionPage==target));
                return true;
            }
            layout.SelectionChanged+=(sender,args)=>{
                if (layout.SelectedIndex<0) return;
                try { set.ChangeLayout((ExtensionLayout)layout.SelectedIndex,hostScreen.StockTabs); }
                catch (Exception ex) { Dialogs.Error(win,"Setup extension",ex.Message); }
                if (!Tabbed()) current="";
                Refresh(-1);
            };
            tabList.SelectionChanged+=(sender,args)=>{
                if (!updatingTabs && tabList.SelectedItem is string path)
                {
                    current=path;
                    list.SelectedIndex=-1;
                }
            };
            void ShiftTab(int delta)
            {
                var tabs=Tabs().ToList();
                int i=tabList.SelectedIndex;
                if (i<0 || i+delta<0 || i+delta>=tabs.Count) return;
                string moved=tabs[i];
                tabs.RemoveAt(i);
                tabs.Insert(i+delta,moved);
                set.ExtensionPages.RemoveAll(p=>tabs.Contains(p));
                set.ExtensionPages.InsertRange(0,tabs);
                Refresh(-1);
            }
            Button(tabTools,"Add tab...",()=>AddPage(true));
            Button(tabTools,"Rename...",()=>{ if (EditLink((string)tabList.SelectedItem)) Refresh(-1); });
            Button(tabTools,"←",()=>ShiftTab(-1));
            Button(tabTools,"→",()=>ShiftTab(1));
            Button(tabTools,"Remove tab",()=>{
                if (!RemoveLink((string)tabList.SelectedItem)) return;
                current="";
                Refresh(-1);
            });
            Button(tools,"Add set to page...",() => {
                int i=list.SelectedIndex;
                AddSet(i<0 ? current : i<set.Settings.Count ? set.Settings[i].ExtensionPage : Paths()[1+i-set.Settings.Count]);
            });
            // the page of the selected [Press Enter] row, null for anything else
            string SelectedLink() => list.SelectedItems.Count==1 && list.SelectedIndex>=set.Settings.Count ?
                Paths()[1+list.SelectedIndex-set.Settings.Count] : null;
            int SelectedSetting()
            {
                if (list.SelectedIndex>=set.Settings.Count)
                    throw new ArgumentException("Select a setting.");
                return list.SelectedIndex;
            }
            Button(tools,"Add setting...",() => {
                string previous=current;
                if (list.SelectedIndex>=set.Settings.Count) current=Paths()[1+list.SelectedIndex-set.Settings.Count];
                try { Edit(-1); }
                finally { current=previous; }
            });
            Button(tools,"Add [Press Enter]...",() => AddPage());
            tools.Children.Add(rowTools);
            rowTools.Margin=new Thickness(12,0,0,0);
            rowTools.IsEnabled=false;
            // Ctrl/Shift+click selects several settings; the row commands (but Edit) act on all of them
            int[] SelectedSettings()
            {
                var picked=list.SelectedItems.OfType<ExtensionRow>().Select(r=>r.Number-1).Where(i=>i>=0 && i<set.Settings.Count).OrderBy(i=>i).ToArray();
                if (picked.Length==0) throw new ArgumentException("Select a setting. A [Press Enter] page has only Edit and Remove here.");
                return picked;
            }
            void Reselect(System.Collections.Generic.IEnumerable<TweakSetting> keep)
            {
                var wanted=new System.Collections.Generic.HashSet<TweakSetting>(keep);
                var rows=list.Items.OfType<ExtensionRow>().Where(r=>r.Number-1<set.Settings.Count && wanted.Contains(set.Settings[r.Number-1])).ToList();
                if (rows.Count==0) return;
                list.SelectedItems.Clear();
                foreach (var r in rows) list.SelectedItems.Add(r);
                list.ScrollIntoView(rows[0]);
            }
            Button editRow=null, removeRow=null;
            list.SelectionChanged+=(s,e)=>{
                bool settings=list.SelectedItems.OfType<ExtensionRow>().Any(r=>r.Number-1<set.Settings.Count);
                rowTools.IsEnabled=settings || SelectedLink()!=null;
                foreach (UIElement b in rowTools.Children) b.IsEnabled=settings || b==editRow || b==removeRow;
            };
            void Shift(int step)
            {
                var group=SelectedSettings();
                var moving=group.Select(k=>set.Settings[k]).ToList();
                // the leading edge first; a group blocked at the page boundary keeps its order
                int blocked=-1;
                var relink=set.KeepParents();
                foreach (int k in step<0 ? group.AsEnumerable() : group.Reverse())
                {
                    int j=k+step;
                    while (j>=0 && j<set.Settings.Count && set.Settings[j].ExtensionPage!=set.Settings[k].ExtensionPage) j+=step;
                    if (j<0 || j>=set.Settings.Count || j==blocked) { blocked=k; continue; }
                    var temp=set.Settings[k]; set.Settings[k]=set.Settings[j]; set.Settings[j]=temp;
                }
                relink();
                Refresh(set.Settings.IndexOf(moving[0]));
                Reselect(moving);
                list.Focus();
            }
            Button(rowTools,"Move up",() => Shift(-1));
            Button(rowTools,"Move down",() => Shift(1));
            list.PreviewKeyDown+=(s,e)=>{
                if ((Keyboard.Modifiers&ModifierKeys.Control)==0 || (e.Key!=Key.Up && e.Key!=Key.Down)) return;
                e.Handled=true;
                try { Shift(e.Key==Key.Up ? -1 : 1); }
                catch (Exception ex) { Dialogs.Error(win,"Setup extension",ex.Message); }
            };
            Button(rowTools,"Move to...",() => {
                var group=SelectedSettings();
                var moving=group.Select(k=>set.Settings[k]).ToList();
                if (MoveTo(group[0],group)) Reselect(moving);
            });
            editRow=Button(rowTools,"Edit...",() => {
                string link=SelectedLink();
                if (link!=null) { if (EditLink(link)) Refresh(list.SelectedIndex); return; }
                int i=SelectedSetting();
                if (i<0) return;
                if (!set.Settings[i].IsLabelLine) Edit(i);
                else if (EditLabelLine(i)) Refresh(i);
            });
            Button(rowTools,"Depends on...",() => {
                var group=SelectedSettings();
                var picked=group.Select(k=>set.Settings[k]).ToList();
                if (DependsOn(win,set,group)) { Refresh(group[0]); Reselect(picked); }
            });
            removeRow=Button(rowTools,"Remove",() => {
                string link=SelectedLink();
                if (link!=null) { if (RemoveLink(link)) Refresh(list.SelectedIndex); return; }
                var group=SelectedSettings();
                if (group.Length>1 && !Dialogs.Confirm(win,"Remove settings","Remove all "+group.Length+" selected settings and their register writes?","Remove","Cancel",true)) return;
                set.RemoveSettings(group.Select(i => set.Settings[i]));
                Refresh(group[0]);
            });
            Button(exports,"Export set...",() => {
                var dlg = new SaveFileDialog { Filter = TweakSet.SaveFilter, InitialDirectory = tweaksDir, DefaultExt = TweakSet.Extension };
                set.Name = name.Text.Trim();
                if (dlg.ShowDialog(win)==true) File.WriteAllText(dlg.FileName,set.ToXml());
            });
            Button(footer,"Cancel",() => win.Close());
            var apply = new Button { Content = "Validate and apply", Margin = new Thickness(0,8,0,0) };
            footer.Children.Add(apply);
            bool busy = false;
            win.Closing += (s,e) => e.Cancel = busy;
            // Boards without the ROMSIP profile hook: asked once for the whole set, and again only when more such settings were added.
            int keptIdle = editing ? set.NeedRomsipHook().Count(x => x.Profiles.Count == 0) : 0;
            bool LeaveOutRomsip()
            {
                var romsip = award.RomsipProfilesInfo;
                if (romsip.State != RomsipProfiles.HookState.Unsupported || romsip.InvalidHook) return true;
                var idle = set.NeedRomsipHook();
                var selectors = idle.Where(x => x.Profiles.Count > 0).ToList();
                if (selectors.Count == 0 && idle.Count <= keptIdle) return true;
                var choices = new System.Collections.Generic.List<DialogChoice> {
                    new DialogChoice("Leave them out",MessageBoxResult.Yes,ChoiceStyle.Primary) { IsDefault=true, Description="Remove them from the page and keep the other settings." }
                };
                if (idle.Count > selectors.Count)
                    choices.Add(new DialogChoice("Keep them to show values",MessageBoxResult.No) { Description="They show the current value, but changing them does nothing. They take room in the BIOS." +
                        (selectors.Count > 0 ? " The profile selector is left out." : "") });
                choices.Add(DialogChoice.Cancel());
                var answer = Dialogs.Ask(win,DialogKind.Question,"ROMSIP table settings",idle.Count + (idle.Count == 1 ? " setting of this page is" : " settings of this page are") +
                    " applied by the ROMSIP table, which is not possible on this board: " + romsip.Reason + ".",string.Join("\n",idle.Select(x => x.Item.Name.Trim())),choices.ToArray());
                if (answer != MessageBoxResult.Yes && answer != MessageBoxResult.No) return false;
                set.RemoveWithLabels(answer == MessageBoxResult.Yes ? idle : selectors);
                keptIdle = set.NeedRomsipHook().Count;
                if (set.Settings.Any(x => !x.IsLabelLine)) { Refresh(0); return true; }
                Refresh(-1);
                throw new InvalidOperationException("No settings are left on the page.");
            }
            apply.Click += async (sender,args) => {
                try
                {
                    set.Name = name.Text.Trim();
                    if (set.Name.Length == 0 || set.Name.Any(c => c<32 || c>126))
                        throw new ArgumentException("Enter a printable ASCII menu label.");
                    if (!LeaveOutRomsip()) return;
                    ushort target=0;
                    if (!award.UsesLateHook && set.Settings.Any(x=>!x.Early && x.Writes.Count>0) && (!editing || award.ExtensionRom==null))
                    {
                        target=PickIsaTarget(award,win);
                        if (target==0) return;
                    }
                    busy = true;
                    root.IsEnabled = false;
                    working.Visibility = Visibility.Visible;
                    status.Text = quick ? "Applying to the loaded image: testing Setup, CMOS save, register writes and boot hooks..." :
                        "Testing Setup, CMOS save, register writes and boot hooks...";

                    var xml = set.ToXml();
                    var result = await System.Threading.Tasks.Task.Run(() => BuildExtensionAt(snapshot,xml,page,target,
                        text => win.Dispatcher.BeginInvoke(new Action(() => { if (busy) status.Text = text; }))));
                    var image = result.Item1;
                    status.Text = "Reading the new image...";
                    AwardBios candidate = null;
                    var screen = await System.Threading.Tasks.Task.Run(() => {
                        candidate = AwardBios.Load(image);
                        candidate.Repacking = award.Repacking;
                        return SetupScreen.Load(candidate.SystemModule.GetData(),SafeData(LanguageModule(candidate)),
                            candidate.Modules.Single(m => m.TypeId == 0x407F).GetData(),TweaksMenu.PageModuleOf(candidate));
                    });
                    CheckExtensionSelector(award, screen, candidate);
                    var entry = screen.Items.SingleOrDefault(i => i.Page == page && i.Extension != null);
                    if (entry == null || entry.Invisible || entry.ReadOnly || entry.Controls().Count() != set.Settings.Count(x=>!x.IsLabelLine))
                        throw new InvalidOperationException("The extension launcher was not found or selectable on the requested page.");
                    if (result.Item2 && !Dialogs.Confirm(win,"Replace existing ISA ROM?",result.Item3,"Replace ROM","Cancel",true)) return;
                    // a single command from the Setup editor or the setup screen is saved at once, like stock item edits
                    if (!quick && !Dialogs.Confirm(win,"Apply Setup extension?",result.Item3 +
                        "\n\nHardware boot is unverified. Existing CMOS bits may activate settings on first boot. Keep a recovery image ready.","Apply")) return;
                    if (!ReferenceEquals(bios,award) || !(await System.Threading.Tasks.Task.Run(() => award.Build(null))).SequenceEqual(snapshot))
                        throw new InvalidOperationException("The open BIOS changed during validation. Reopen the editor.");
                    if (extensionOriginal==null) extensionOriginal = award.OriginalImage;
                    bios = candidate;
                    pendingExtension = null;
                    romsipDocument = new object();
                    busy = false;
                    win.DialogResult = true;
                    RefreshAll();
                    Log("Connected " + entry.Name + " to page " + page + ". " + result.Item3);
                }
                catch (Exception ex) { Dialogs.Error(win.IsVisible ? win : (Window)this,"Setup extension",ex.Message); }
                finally
                {
                    busy = false; root.IsEnabled = true; working.Visibility = Visibility.Collapsed; Refresh(list.SelectedIndex);
                    if (quick && win.IsVisible && win.DialogResult != true) win.Close();
                }
            };
            Refresh(selectedIndex);
            if (quick)
            {
                // No editor window for one command (Ctrl+Up/Down, Ins, Ctrl+-, F2, F3, Ctrl+D, Del...): a small status window,
                // the command's own dialog if it has one, then the page is validated and written into the image at once.
                root.Children.Remove(status);
                root.Children.Remove(working);
                status.Margin = new Thickness(0);
                status.MaxWidth = 420;
                win.Content = new Border { Padding = new Thickness(20), Child = new StackPanel { Children = { status, working } } };
                win.SizeToContent = SizeToContent.WidthAndHeight;
                win.MinWidth = 0; win.MinHeight = 0;
                win.ClearValue(FrameworkElement.WidthProperty); win.ClearValue(FrameworkElement.HeightProperty);
                win.ResizeMode = ResizeMode.NoResize;
                win.Title = "Setup extension";
                status.Text = "Updating the extension page...";
            }
            if (quick)
                win.ContentRendered += (s,e) => {
                    try
                    {
                        bool changed=false;
                        int i=selectedIndex;
                        if (command=="Current")
                        {
                            var choices=set.Settings.Where(x=>x.ExtensionPage==current && LiveValues.ExtensionField(x)!=null).ToList();
                            if (choices.Count==0)
                            {
                                Dialogs.Error(win,"Current values","No settings on this page have a supported register field.");
                                win.Close();
                                return;
                            }
                            var picker=new CheckListDialog("Current values",
                                "Show the running value beside each option, even on Auto. The BIOS decodes the first register field and shows a number when no unique label fits. For ROMSIP bits that no register reports, it shows the byte from the table the chipset loaded. The preview uses question marks. Experimental.",
                                choices.Select(x=>LiveValues.ExtensionField(x).Description).ToList(),
                                choices.Select(x=>x.ShowsCurrent).ToList(),"Apply") { Owner=win };
                            if (picker.ShowDialog()==true)
                                for (int k=0;k<choices.Count;k++)
                                {
                                    changed|=choices[k].ShowsCurrent!=picker.Checked[k];
                                    choices[k].ShowsCurrent=picker.Checked[k];
                                }
                        }
                        if (i>=0 && (command.StartsWith("Gap") || command.StartsWith("Indent")))
                        {
                            bool enable=command.EndsWith("On") || (!command.EndsWith("Off") &&
                                (command=="Gap" ? set.Settings[i].BlankLineAbove : set.Settings[i].SubItem)!=true);
                            if (command.StartsWith("Gap")) command="Gap";
                            foreach (int k in indices)
                                if (command=="Gap") set.Settings[k].BlankLineAbove=enable;
                                else set.Settings[k].SubItem=enable;
                            changed=true;
                        }
                        if (i>=0 && command.StartsWith("Status") && command!="Status")
                        {
                            var newStatus=(TweaksMenu.ItemStatus)Enum.Parse(typeof(TweaksMenu.ItemStatus),command.Substring(6));
                            foreach (int k in indices)
                            {
                                var x=set.Settings[k];
                                var want=newStatus==TweaksMenu.ItemStatus.Normal || (x.IsLabelLine && newStatus==TweaksMenu.ItemStatus.ShowOnly) ? (TweaksMenu.ItemStatus?)null : newStatus;
                                changed|=x.Status!=want;
                                x.Status=want;
                            }
                        }
                        if (command=="Status" && i>=0) changed=StatusType(win,set.Settings[i]);
                        if (command=="Options" && i>=0) changed=OptionsShown(win,set.Settings[i]);
                        if (command=="Defaults" && i>=0) changed=SettingDefaults(win,set.Settings[i]);
                        if (command=="Text" && i>=0)
                        {
                            var x=set.Settings[i];
                            string label=(extensionTextName ?? "").Trim();
                            if (label.Length==0 || label.Length>41 || label.Any(c=>c<32 || c>126))
                                throw new ArgumentException("Enter a printable ASCII label of up to 41 characters.");
                            string help=(extensionTextHelp ?? "").Replace("\r","").Trim();
                            if (label!=x.Item.Name)
                                foreach (var child in set.Settings.Where(c=>c.DependsOn==x.Item.Name && (c.DependsOnPage ?? "")==x.ExtensionPage))
                                    child.DependsOn=label;
                            changed=label!=x.Item.Name || help!=(x.Item.Help ?? "");
                            x.Item.Name=label;
                            x.Item.Help=help;
                        }
                        if (command=="Label")
                        {
                            var text=LabelLineText(win,null,null);
                            if (text!=null)
                            {
                                if (set.Settings.Count>=255) throw new InvalidOperationException("The extension is full.");
                                string onPage=i>=0 ? set.Settings[i].ExtensionPage : Destination(current);
                                var line=new TweakSetting { ExtensionPage=onPage };
                                line.Item.Name=text.Item1;
                                line.Item.Help=text.Item2;
                                int at=i>=0 ? indices.Max()+1 : set.Settings.FindLastIndex(x=>x.ExtensionPage==onPage)+1;
                                if (at<=0) at=set.Settings.Count;
                                var relink=set.KeepParents();
                                set.Settings.Insert(at,line);
                                relink();
                                changed=true;
                            }
                        }
                        if (command=="ExportPage")
                        {
                            string thisPage=Destination(current);
                            var part=new TweakSet { Name=thisPage=="" ? name.Text : thisPage.Substring(thisPage.LastIndexOf('/')+1) };
                            var pageSettings = set.Settings.Where(x => x.ExtensionPage == thisPage).ToList();
                            if (pageSettings.Any(x => x.DependsOn != null && (x.DependsOnPage ?? "") != thisPage))
                            {
                                if (!Dialogs.Confirm(win, "Export dependencies",
                                    "This page depends on settings on another page. Export the entire extension to keep those rules?",
                                    "Export extension", "Cancel", false)) { win.Close(); return; }
                                part = TweakSet.FromXml(set.ToXml());
                                part.Name = name.Text.Trim();
                            }
                            else foreach (var x in pageSettings)
                            {
                                var copy=TweakSet.FromXml(new TweakSet { Settings={ x } }.ToXml()).Settings[0];
                                copy.ExtensionPage="";
                                copy.DependsOnPage="";
                                part.Settings.Add(copy);
                            }
                            if (part.Settings.Count==0) throw new InvalidOperationException("This page has no settings or label lines.");
                            var dlg=new SaveFileDialog { Filter=TweakSet.SaveFilter, InitialDirectory=tweaksDir, DefaultExt=TweakSet.Extension, FileName=part.Name };
                            if (dlg.ShowDialog(win)==true) { File.WriteAllText(dlg.FileName,part.ToXml()); Log("Exported "+part.Settings.Count+" lines of "+part.Name+" to "+dlg.FileName); }
                            win.Close();
                            return;
                        }
                        if (command=="SaveSet" && i>=0)
                        {
                            string title=current=="" ? name.Text : current.Substring(current.LastIndexOf('/')+1);
                            SaveSelectedSet(win,set.Part(title,indices.Select(k => set.Settings[k])));
                            win.Close();
                            return;
                        }
                        if (command=="Add") changed=Edit(-1);
                        if (command=="AddSet") changed=AddSet(current);
                        if (command=="Subpage") changed=AddPage();
                        if (command=="AddTab") changed=AddPage(true);
                        if (command=="Edit" && i>=0 && set.Settings[i].IsLabelLine) changed=EditLabelLine(i);
                        else if (command=="Edit" && i>=0) changed=Edit(i);
                        if (command=="DependsOn" && i>=0) changed=DependsOn(win,set,indices);
                        if (command=="Move" && i>=0) changed=MoveTo(i,indices);
                        if ((command=="Rename" || command=="Move") && item?.Extension!=null) changed=EditLink(item.ExtensionPath);
                        if (command=="Remove" && i>=0 &&
                            Dialogs.Confirm(win,"Remove setting",indices.Length==1 ? "Remove "+item.Name+"?" :
                                "Remove all "+indices.Length+" selected settings and their associated writes?"))
                        { set.RemoveSettings(indices.Select(k => set.Settings[k])); changed=true; }
                        if (command=="Remove" && item?.Extension!=null) changed=RemoveLink(item.ExtensionPath);
                        if ((command=="Up" || command=="Down") && i>=0)
                        {
                            int step=command=="Up" ? -1 : 1;
                            // Visit the leading edge first. A blocked group at a boundary stays in order.
                            int blocked=-1;
                            var relink=set.KeepParents();
                            foreach (int k in step<0 ? indices.AsEnumerable() : indices.Reverse())
                            {
                                int j=k+step;
                                while (j>=0 && j<set.Settings.Count && set.Settings[j].ExtensionPage!=current) j+=step;
                                if (j<0 || j>=set.Settings.Count || j==blocked) { blocked=k; continue; }
                                var temp=set.Settings[k]; set.Settings[k]=set.Settings[j]; set.Settings[j]=temp;
                                changed=true;
                            }
                            relink();
                        }
                        if (command=="ApplyPending") changed=pendingExtension!=null;
                        if (!changed) { win.Close(); return; }
                        Refresh(list.SelectedIndex);
                        if (command=="ApplyPending")
                        {
                            apply.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                            return;
                        }
                        // stage it: "Validate and apply" builds all staged edits at once
                        set.Name=name.Text.Trim();
                        pendingExtension=TweakSet.FromXml(set.ToXml());
                        win.DialogResult=true;
                        RefreshSetupEditor();
                        RefreshSaveState();
                    }
                    catch (Exception ex) { Dialogs.Error(win,"Setup extension",ex.Message); if (quick) win.Close(); }
                };
            return win.ShowDialog()==true;
        }

        /// <summary>Label and help of an extension label line; null when cancelled.</summary>
        private static Tuple<string,string> LabelLineText(Window owner, string label, string help)
        {
            var win=new ThemedWindow { Owner=owner, Title=label==null ? "Add label line" : "Edit label line", Width=520,
                SizeToContent=SizeToContent.Height, ResizeMode=ResizeMode.NoResize, ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.CenterOwner };
            var panel=new StackPanel { Margin=new Thickness(12) };
            panel.Children.Add(new TextBlock { Text="A text line on the extension page, drawn like a show-only line. The cursor skips it; it has no CMOS value and no register writes.",
                TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,8) });
            panel.Children.Add(new TextBlock { Text="Label" });
            var name=new TextBox { Text=label ?? "", MaxLength=41, FontFamily=Theme.MonoFont };
            panel.Children.Add(name);
            panel.Children.Add(new TextBlock { Text="Help (Item Help panel)", Margin=new Thickness(0,8,0,0) });
            var helpBox=new TextBox { Text=(help ?? "").Replace("\n",Environment.NewLine), AcceptsReturn=true, TextWrapping=TextWrapping.Wrap, Height=70,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto, FontFamily=Theme.MonoFont };
            panel.Children.Add(helpBox);
            var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,10,0,0) };
            var ok=new Button { Content=label==null ? "Add" : "OK", Width=80, IsDefault=true, Margin=new Thickness(0,0,6,0) };
            var cancel=new Button { Content="Cancel", Width=80, IsCancel=true };
            Tuple<string,string> result=null;
            ok.Click+=(s,e)=>{
                string text=name.Text.Trim();
                if (text.Length==0 || text.Any(c=>c<32 || c>126)) { Dialogs.Error(win,"Label line","Enter a printable ASCII label of up to 41 characters."); return; }
                result=Tuple.Create(text,helpBox.Text.Replace("\r","").Trim());
                win.DialogResult=true;
            };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            win.Content=panel;
            win.Loaded+=(s,e)=>name.Focus();
            return win.ShowDialog()==true ? result : null;
        }

        /// <summary>F9: show-only / hidden, and list / typed number, of an extension setting.</summary>
        private static bool StatusType(Window owner, TweakSetting x)
        {
            var status=new PickDialog.Choice { Label="Status", Selected=(int)x.Status.GetValueOrDefault() };
            status.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(0,"Normal (shown, can be changed)"));
            if (!x.IsLabelLine) status.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(1,"Show-only (shown greyed, cursor skips it)"));
            status.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(2,"Hidden (not shown, value and writes kept)"));
            var choices=new System.Collections.Generic.List<PickDialog.Choice>{ status };
            PickDialog.Choice type=null;
            int top=x.Item.CmosMask>>Enumerable.Range(0,8).First(b=>x.IsLabelLine || (x.Item.CmosMask>>b&1)!=0);
            if (!x.IsLabelLine)
            {
                type=new PickDialog.Choice { Label="Type", Selected=x.Item.KeyInMax>0 ? 1 : 0 };
                type.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(0,"List of options"));
                type.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(1,"Typed number (0 = Auto)"));
                choices.Add(type);
            }
            var dlg=new PickDialog("Status / type","'"+x.Item.Name+"' on the extension page. A hidden or show-only setting keeps its CMOS value; its register writes still follow that value.",
                choices,"Save") { Owner=owner };
            if (dlg.ShowDialog()!=true) return false;
            bool changed=false;
            var want=dlg.Result[0]==0 ? (TweaksMenu.ItemStatus?)null : (TweaksMenu.ItemStatus)dlg.Result[0];
            if (want!=x.Status) { x.Status=want; changed=true; }
            if (type!=null)
            {
                bool typed=dlg.Result[1]==1;
                if (typed && x.Item.KeyInMax==0)
                {
                    x.Item.KeyInMax=Math.Max(1,Math.Min(top,x.Item.Options.Count-1));
                    x.Item.Options.Clear();
                    x.HiddenOptions=null;
                    changed=true;
                }
                else if (!typed && x.Item.KeyInMax>0)
                {
                    if (x.Item.KeyInMax>63) throw new InvalidOperationException("A list holds up to 64 options. Lower the typed maximum first (Edit setting).");
                    x.Item.Options.Add("Auto");
                    for (int v=1;v<=x.Item.KeyInMax;v++) x.Item.Options.Add(v.ToString());
                    x.Item.KeyInMax=0;
                    changed=true;
                }
            }
            return changed;
        }

        /// <summary>F8: which options the option box and +/- offer. A hidden option keeps its value and text.</summary>
        private static bool OptionsShown(Window owner, TweakSetting x)
        {
            if (x.IsLabelLine || x.Item.KeyInMax>0 || x.Item.Options.Count==0)
                throw new InvalidOperationException("Only a list setting has options to show or hide.");
            var shown=x.Item.Options.Select((o,k)=>x.HiddenOptions==null || k>=x.HiddenOptions.Count || !x.HiddenOptions[k]).ToList();
            var dlg=new CheckListDialog("Options shown","Tick the options '"+x.Item.Name+"' offers on the extension page. A hidden option is skipped by +/- and the option box; " +
                "when CMOS already holds it, the page still shows its text.",x.Item.Options.Select((o,k)=>k+": "+o).ToList(),shown,"Save") { Owner=owner };
            if (dlg.ShowDialog()!=true) return false;
            if (!dlg.Checked.Any(c=>c)) throw new InvalidOperationException("Leave at least one option shown.");
            var hidden=dlg.Checked.Select(c=>!c).ToList();
            var want=hidden.Any(h=>h) ? hidden : null;
            bool changed=want==null ? x.HiddenOptions!=null && x.HiddenOptions.Any(h=>h) : x.HiddenOptions==null || !x.HiddenOptions.SequenceEqual(want);
            x.HiddenOptions=want;
            return changed;
        }

        /// <summary>F4: the values Award's Load Optimized / Fail-Safe Defaults give this setting.</summary>
        private static bool SettingDefaults(Window owner, TweakSetting x)
        {
            if (x.IsLabelLine) throw new InvalidOperationException("A label line has no value.");
            int max=x.Item.KeyInMax>0 ? x.Item.KeyInMax : x.Item.Options.Count-1;
            PickDialog.Choice Choice(string label,int? value)
            {
                var c=new PickDialog.Choice { Label=label, Selected=value ?? -1 };
                c.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(-1,x.Item.KeyInMax>0 ? "(none: leave it, or 0 when the other default is set)" : "(none: leave it, or "+x.Item.Options[0]+" when the other default is set)"));
                for (int v=0;v<=Math.Min(max,255);v++)
                    c.Items.Add(new System.Collections.Generic.KeyValuePair<int,string>(v,x.Item.KeyInMax>0 ? v.ToString() : x.Item.Options[v]));
                return c;
            }
            var dlg=new PickDialog("Defaults","Values Award's Load Optimized Defaults (F7) and Load Fail-Safe Defaults (F6) give '"+x.Item.Name+"'.",
                new[]{ Choice("Optimized",x.Optimized), Choice("Fail-safe",x.FailSafe) },"Save") { Owner=owner };
            if (dlg.ShowDialog()!=true) return false;
            int? opt=dlg.Result[0]<0 ? (int?)null : dlg.Result[0], safe=dlg.Result[1]<0 ? (int?)null : dlg.Result[1];
            bool changed=opt!=x.Optimized || safe!=x.FailSafe;
            x.Optimized=opt;
            x.FailSafe=safe;
            return changed;
        }

        /// <summary>
        /// Makes an extension setting depend on another one: the page greys it while the parent disables it, its value
        /// stays in CMOS and the option ROM / early hook skip its register writes.
        /// </summary>
        private static bool DependsOn(Window owner, TweakSet set, int[] indices)
        {
            var group = indices.Select(k => set.Settings[k]).ToList();
            var x = group[0];
            // a parent may not (indirectly) depend on this setting
            Func<TweakSetting, TweakSetting> parentOf = s => s.DependsOn == null ? null :
                set.Settings.FirstOrDefault(p => p != s && p.Item.Name == s.DependsOn && p.ExtensionPage == (s.DependsOnPage ?? ""));
            Func<TweakSetting, bool> under = s => { for (int k = 0; k < 16 && s != null; k++) { if (group.Contains(s)) return true; s = parentOf(s); } return false; };
            var candidates = set.Settings.Where(p => !group.Contains(p) && p.Item.CmosMask != 0 && !under(p) &&
                set.Settings.Count(q => q.Item.Name == p.Item.Name && q.ExtensionPage == p.ExtensionPage) == 1).ToList();
            var current = parentOf(x);
            var parentChoice = new PickDialog.Choice { Label = "Depends on", Selected = current != null ? candidates.IndexOf(current) : -1 };
            parentChoice.Items.Add(new System.Collections.Generic.KeyValuePair<int, string>(-1, "Nothing (always editable)"));
            for (int i = 0; i < candidates.Count; i++)
                parentChoice.Items.Add(new System.Collections.Generic.KeyValuePair<int, string>(i, candidates[i].Item.Name +
                    (candidates[i].ExtensionPage.Length > 0 ? "   (" + candidates[i].ExtensionPage + ")" : "")));
            var rule = new PickDialog.Choice { Label = "Rule", Selected = (int)x.DependsKind };
            foreach (LinkKind k in Enum.GetValues(typeof(LinkKind)))
                rule.Items.Add(new System.Collections.Generic.KeyValuePair<int, string>((int)k, char.ToUpper(RuleText(k)[0]) + RuleText(k).Substring(1) + " the parent is ..."));
            string who = group.Count == 1 ? "'" + x.Item.Name + "' is" : "The " + group.Count + " selected settings are";
            var dlg = new PickDialog("Depends on", who + " greyed on the extension page (shown, not editable) while the parent's value " +
                "disables it, also when the parent is itself greyed. Its value stays in CMOS; the option ROM and the early boot hook skip its register " +
                "writes until the parent enables it. Use 'Sub-item' for the dash in front of the label.", new[] { parentChoice, rule }, "Next") { Owner = owner };
            if (dlg.ShowDialog() != true) return false;
            if (dlg.Result[0] < 0)
            {
                bool had = group.Any(s => s.DependsOn != null);
                foreach (var s in group) s.DependsOn = null;
                return had;
            }
            var parent = candidates[dlg.Result[0]];
            var kind = (LinkKind)dlg.Result[1];
            var value = new PickDialog.Choice { Label = "Value", Selected = current == parent ? x.DependsValue : (kind == LinkKind.EnableWhenEqual ? 1 : 0) };
            int max = parent.Item.KeyInMax > 0 ? Math.Min(255, parent.Item.KeyInMax) : parent.Item.Options.Count - 1;
            for (int v = 0; v <= max; v++)
                value.Items.Add(new System.Collections.Generic.KeyValuePair<int, string>(v, parent.Item.KeyInMax > 0 ? v.ToString() : parent.Item.Options[v]));
            if (value.Selected > max) value.Selected = 0;
            var dlg2 = new PickDialog("Depends on", string.Format("{0} {1} '{2}' is:", who, RuleText(kind), parent.Item.Name),
                new[] { value }, "Save") { Owner = owner };
            if (dlg2.ShowDialog() != true) return false;
            foreach (var s in group)
            {
                s.DependsOn = parent.Item.Name;
                s.DependsOnPage = parent.ExtensionPage;
                s.DependsKind = kind;
                s.DependsValue = dlg2.Result[0];
            }
            return true;
        }

        private static Tuple<byte[],bool,string> BuildExtension(byte[] snapshot,string xml,int page)
            => BuildExtensionAt(snapshot,xml,page,0,null);

        /// <summary>Builds the extension into a copy of snapshot and runs the Extension Lab on it in-process (Core/ExtensionLab:
        /// Award's own scanner, Enter handler and Save &amp; Exit code in the x86 emulator, every page screen checked, then the
        /// register writes booted against the saved CMOS). Returns the image, whether an ISA ROM was replaced, and the report.</summary>
        private static Tuple<byte[],bool,string> BuildExtensionAt(byte[] snapshot,string xml,int page,ushort target,Action<string> progress)
        {
            string template = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Library","ROM",NftRom.TemplateName);
            if (!File.Exists(template))
                throw new InvalidOperationException("The table option ROM template is missing: " + template);
            var result = ExtensionLab.Validate(snapshot,TweakSet.FromXml(xml),page,File.ReadAllBytes(template),target,progress);
            return Tuple.Create(result.Image,result.Replaced,result.Report);
        }
    }
}
