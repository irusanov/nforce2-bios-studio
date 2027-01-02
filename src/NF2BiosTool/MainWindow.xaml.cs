using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    public partial class MainWindow : Window
    {
        private const string BiosFilter = "BIOS images (*.bin;*.rom;*.awd;*.*)|*.bin;*.rom;*.awd;*.*|All files (*.*)|*.*";
        private const string RomFilter = "Option ROMs (*.bin;*.rom)|*.bin;*.rom|All files (*.*)|*.*";
        private const string AnyFilter = "All files (*.*)|*.*";

        private BiosImage bios;
        private string biosPath;

        private PendingRom pendingIsa;
        private PendingRom pendingPci;

        /// <summary>The setup of the loaded Award image; null for AMI. cmosMap is the same object, or the AMI setup.</summary>
        private AwardSetup setup;
        private CmosMap cmosMap;

        private NftRom tableRom;
        private int tweaksOffset = -1;   // record being edited, -1 = new setting
        private List<CmosRow> cmosRows = new List<CmosRow>();

        private readonly string libraryDir;
        private readonly string romsipDir;
        private readonly string bplDir;
        private readonly string romDir;
        private readonly string tweaksDir;

        private readonly StudioSettings settings = new StudioSettings();

        public MainWindow()
        {
            InitializeComponent();
            AwardBios.AskRepack = AskRepack;
            TweaksWriteGrid.Columns.Insert(0, SettingDialog.TargetColumn());
            TweaksWriteHint.Text += SettingDialog.RomsipHint;
            UpdateWorkspace();
            ThemedWindow.Prepare(this);
            try { settings.Load(); }
            catch (Exception ex) { Log("Could not read settings.xml. Using defaults. " + ex.Message); }
            TweaksMenu.PageModuleSource = () => SafeData((bios as AwardBios)?.Modules.FirstOrDefault(m => m.TypeId == TweaksMenu.PageModuleId));

            libraryDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Library");
            romsipDir = Path.Combine(libraryDir, "ROMSIP");
            bplDir = Path.Combine(libraryDir, "BPL");
            romDir = Path.Combine(libraryDir, "ROM");
            tweaksDir = Path.Combine(libraryDir, "Tweaks");
            // Late register writes reopen as table ROMs with the template's code (see AwardBios.TableRomTemplate)
            try
            {
                var template = Path.Combine(romDir, NftRom.TemplateName);
                if (File.Exists(template)) AwardBios.TableRomTemplate = File.ReadAllBytes(template);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            Title = "nForce2 BIOS Studio " + AboutWindow.AppVersion;
            VersionText.Text = "v" + AboutWindow.AppVersion;

            ScanBplLibrary();
            CreateRomsipEditor();
            AddCmosBitColumns();
            UpdateThemeToggle();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            string[] args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1])) OpenImage(args[1]);
        }

        #region Helpers

        private void Log(string message)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(() => Log(message)); return; }   // from work in a BusyWindow
            LogBox.AppendText(string.Format("[{0:HH:mm:ss}] {1}{2}", DateTime.Now, message, Environment.NewLine));
            LogBox.ScrollToEnd();
        }

        private void LogLines(IEnumerable<string> lines, string indent = "    ")
        {
            foreach (var l in lines) Log(indent + l);
        }

        /// <summary>After an edit that failed: puts the image back as it was before (AwardBios.SaveEditState). undo is null once the edit is complete.</summary>
        private void UndoEdit(Action undo)
        {
            if (undo == null) return;
            undo();
            Log("The image is as it was before the edit.");
        }

        private void ShowError(string action, Exception ex)
        {
            Log(action + " failed: " + ex.Message);
            Dialogs.Error(this, action + " failed", ex.Message, ex is InvalidOperationException || ex is ArgumentException ? null : ex.ToString());
        }

        /// <summary>Does the work of a patch in the background, with the progress window if it takes longer. See BusyWindow for what the work may do.</summary>
        private static T Patch<T>(string title, Func<T> work) { return BusyWindow.Run(title, "Changing the image and checking the result...", work); }

        private static void Patch(string title, Action work) { Patch(title, () => { work(); return true; }); }

        private bool Confirm(string message, string title)
        {
            // destructive actions get a red button named after the action
            string t = title ?? "";
            string verb = t.StartsWith("Remove") ? "Remove" : t.StartsWith("Delete") ? "Delete" : t.StartsWith("Discard") || t.StartsWith("Unsaved") ? "Discard"
                : t.StartsWith("Replace core") ? "Replace" : null;
            return Dialogs.Confirm(this, title, message, verb ?? "Yes", verb != null ? "Cancel" : "No", verb != null);
        }

        private static string Hex(int value)
        {
            return value < 0 ? "-" : value.ToString("X") + "h";
        }

        private static string Kb(int bytes)
        {
            return string.Format("{0:0.#} KB", bytes / 1024.0);
        }

        private string InitialDir(string dir)
        {
            if (Directory.Exists(dir)) return dir;
            return biosPath != null ? Path.GetDirectoryName(biosPath) : null;
        }

        private string ChooseFile(string title, string filter, string initialDir, Window owner = null)
        {
            var dlg = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
            if (initialDir != null) dlg.InitialDirectory = initialDir;
            return dlg.ShowDialog(owner ?? this) == true ? dlg.FileName : null;
        }

        private string ChooseSaveFile(string title, string filter, string fileName)
        {
            var dlg = new SaveFileDialog { Title = title, Filter = filter, FileName = fileName, OverwritePrompt = true };
            if (biosPath != null) dlg.InitialDirectory = Path.GetDirectoryName(biosPath);
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }

        private static string SafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        #endregion

        #region Open / save

        private void OpenButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfirmDiscard()) return;
            string path = ChooseFile("Open BIOS image", BiosFilter, biosPath != null ? Path.GetDirectoryName(biosPath) : null);
            if (path != null) OpenImage(path);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files == null || files.Length == 0) return;
            if (!ConfirmDiscard()) return;
            OpenImage(files[0]);
        }

        private bool savedFallback;
        private bool HasUnsavedChanges => bios != null && (extensionOriginal != null || bios.IsModified ||
            romsipEditor?.HasPendingEdits == true || pendingExtension != null ||
            (bios is AwardBios && (LateIsaFallback.IsChecked == true) != savedFallback));

        private void Fallback_Click(object sender, RoutedEventArgs e) => RefreshSaveState();

        private bool ConfirmDiscard()
        {
            if (!HasUnsavedChanges) return true;
            return Confirm("The current image has unsaved changes. Discard them?", "Unsaved changes");
        }

        private void OpenImage(string path)
        {
            try
            {
                byte[] data = null;
                var problems = new List<string>();
                var loaded = BusyWindow.Run("Opening " + Path.GetFileName(path), "Reading the image and checking its modules...", () =>
                {
                    data = File.ReadAllBytes(path);
                    var image = BiosImage.Load(data);
                    foreach (var m in image.AllModules)
                    {
                        string error;
                        if (!m.TryVerify(out error)) problems.Add("  Warning: " + m.Name + ": " + error);
                    }
                    return image;
                });

                LateIsaFallback.IsChecked = savedFallback = false;
                extensionOriginal = null; bios = loaded; pendingExtension = null;
                romsipDocument = new object();
                biosPath = path;
                pendingIsa = null;
                pendingPci = null;

                Log(string.Format("Opened {0} ({1}, {2})", path, Kb(data.Length), bios.Vendor == BiosVendor.Ami ? "AMIBIOS 8" : "Award 6.00PG"));
                foreach (var w in bios.Warnings) Log("  Warning: " + w);
                foreach (var n in bios.Notes) Log("  Note: " + n);
                if (bios.LayoutError != null) Log("  " + bios.LayoutError);

                LogLines(problems, "");

                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Open BIOS", ex);
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (HasUnsavedChanges || bios?.NeedsRepair == true) SaveDocument(false);
        }

        private void SaveAsButton_Click(object sender, RoutedEventArgs e) => SaveDocument(true);

        private bool SaveDocument(bool saveAs, bool closing = false)
        {
            if (bios == null || !bios.CanSave) return false;

            if (romsipEditor?.HasPendingEdits == true)
            {
                var choice = Dialogs.Ask(this, DialogKind.Question, "Unapplied ROMSIP edits",
                    "The ROMSIP tab has edits that are not in the image yet. Apply them before saving?", null,
                    DialogChoice.Cancel(),
                    new DialogChoice("Save without them", MessageBoxResult.No),
                    new DialogChoice("Apply and save", MessageBoxResult.Yes, ChoiceStyle.Primary) { IsDefault = true });
                if (choice == MessageBoxResult.Cancel || choice == MessageBoxResult.None) return false;
                if (choice == MessageBoxResult.Yes && !romsipEditor.ApplyPending()) return false;
            }
            if (pendingExtension != null)
            {
                var choice = Dialogs.Ask(this, DialogKind.Question, "Unapplied extension changes",
                    "The Setup extension has changes that are not built into the image yet. Validate and apply them before saving?\n\n" +
                    (closing ? "Closing without applying them loses them." : "Saving without them keeps them in the editor, still not applied."), null,
                    DialogChoice.Cancel(),
                    new DialogChoice("Save without them", MessageBoxResult.No),
                    new DialogChoice("Apply and save", MessageBoxResult.Yes, ChoiceStyle.Primary) { IsDefault = true });
                if (choice == MessageBoxResult.Cancel || choice == MessageBoxResult.None) return false;
                if (choice == MessageBoxResult.Yes && !ApplyPendingExtension(this)) return false;
            }

            string ext = Path.GetExtension(biosPath);
            string name = Path.GetFileNameWithoutExtension(biosPath) + "_mod" + (string.IsNullOrEmpty(ext) || ext.Length > 4 ? ".bin" : ext);
            string path = saveAs ? ChooseSaveFile("Save modified BIOS", BiosFilter, name) : biosPath;
            if (path == null) return false;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var log = new List<string>();
                // sub-items keep their CMOS values, but their registers are not written while the parent disables them
                byte[] output;
                const string Saving = "Packing the modules and checking the new image...";
                string title = "Saving " + Path.GetFileName(path);
                if (bios is AwardBios gated)
                {
                    CheckSavedProfileOptions(gated);
                    bool previous = gated.LateWritesAsOptionRom;
                    try
                    {
                        gated.LateWritesAsOptionRom = LateIsaFallback.IsChecked == true;
                        var date = settings.AutoUpdateDates ? DateTime.Today : (DateTime?)null;
                        output = BusyWindow.Run(title, Saving, () => gated.BuildForSave(log, date));
                    }
                    finally { gated.LateWritesAsOptionRom = previous; }
                    if (!ReviewIsa(BusyWindow.Run(title, Saving, () => AwardBios.Load(output)), true)) return false;
                }
                else output = BusyWindow.Run(title, Saving, () => bios.Build(log));
                var saved = BusyWindow.Run(title, "Writing the file...", () => SaveImage(path, output));

                Log("Saved " + path);
                LogLines(log);

                // Continue working on the saved image
                // extension changes the user chose to save without stay staged
                if (saved is AwardBios next && bios is AwardBios before) next.Repacking = before.Repacking;
                bios = saved; extensionOriginal = null;
                savedFallback = LateIsaFallback.IsChecked == true;
                biosPath = path;
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Save", ex);
                return false;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        // Validate the new baseline before touching the destination. SaveFileDialog
        // confirms overwrites. Replace from the same directory so a short write
        // cannot truncate the user's only copy.
        private static BiosImage SaveImage(string path, byte[] output)
        {
            var saved = BiosImage.Load(output);
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetRandomFileName());
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                {
                    stream.Write(output, 0, output.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return saved;
        }

        private void ReloadButton_Click(object sender, RoutedEventArgs e)
        {
            if (bios == null) return;
            if (HasUnsavedChanges && !Confirm("Discard all changes and reload the image?", "Discard changes")) return;
            LateIsaFallback.IsChecked = savedFallback;

            var opened = extensionOriginal ?? bios.OriginalImage;
            bios = BusyWindow.Run("Discarding changes", "Reading the image again...", () => BiosImage.Load(opened)); extensionOriginal = null; pendingExtension = null;
            romsipDocument = new object();
            pendingIsa = null;
            pendingPci = null;
            Log("Changes discarded");
            RefreshAll();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (e.Cancel || !HasUnsavedChanges) return;
            e.Cancel = true;
            if (!bios.CanSave)
            {
                e.Cancel = !ConfirmDiscard();
                return;
            }
            var choice = Dialogs.Ask(this, DialogKind.Question, "Unsaved changes",
                "Save changes to " + Path.GetFileName(biosPath) + " before closing?", biosPath,
                DialogChoice.Cancel(),
                new DialogChoice("Discard", MessageBoxResult.No, ChoiceStyle.Danger),
                new DialogChoice("Save", MessageBoxResult.Yes, ChoiceStyle.Primary) { IsDefault = true });
            if (choice == MessageBoxResult.No || (choice == MessageBoxResult.Yes && SaveDocument(false, true)))
                e.Cancel = false;
        }

        #endregion

        #region Refresh

        private GridLength logHeight = new GridLength(140);
        private bool logPreferenceSet;

        private void PanelToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender == LogToggle || sender == WelcomeLogToggle) logPreferenceSet = true;
            UpdateWorkspace();
        }

        private bool workspaceShown;

        private void UpdateWorkspace()
        {
            bool loaded = bios != null;
            var shown = loaded ? Visibility.Visible : Visibility.Collapsed;
            var welcome = loaded ? Visibility.Collapsed : Visibility.Visible;
            Landing.Visibility = welcome;
            Sidebar.Visibility = SidebarToggle.Visibility = HeaderSlash.Visibility = FileChip.Visibility = SetupPreviewButton.Visibility = SaveAsButton.Visibility = SaveButton.Visibility = shown;
            WelcomeGuideButton.Visibility = WelcomeLogToggle.Visibility = welcome;
            // the preview of an AMI image already runs its own setup program, so the second button is for Award only
            RunSetupButton.Visibility = bios is AwardBios ? Visibility.Visible : Visibility.Collapsed;
            RunSetupButton.IsEnabled = (bios as AwardBios)?.SystemModule != null;
            SetupPreviewButton.ToolTip = bios is AmiBios ? "Setup preview: run the BIOS's own setup program on this computer, with your changes"
                : "Setup preview: show the setup screens of the open BIOS, with your changes";
            SidebarColumn.Width = loaded ? new GridLength(NavRail.GetIsCompact(Sidebar) ? 57 : 228) : new GridLength(0);
            if (!loaded)
            {
                OverviewPanel.Visibility = Tabs.Visibility = Visibility.Collapsed;
                workspaceShown = false;
            }
            else if (!workspaceShown)
            {
                // a newly opened image starts on its overview
                workspaceShown = true;
                if (NavOverview.IsChecked == true) ShowPage(null);
                else NavOverview.IsChecked = true;
            }
            if (!logPreferenceSet) LogToggle.IsChecked = loaded;
            bool show = LogToggle.IsChecked == true;
            if (show == (LogBox.Visibility == Visibility.Visible)) return;
            if (!show && LogRow.Height.Value > 0) logHeight = LogRow.Height;
            LogBox.Visibility = LogSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            SplitterRow.Height = new GridLength(show ? 5 : 0);
            LogRow.MinHeight = show ? 60 : 0;
            LogRow.Height = show ? logHeight : new GridLength(0);
            if (show) LogBox.ScrollToEnd();
        }

        #region Shell: left rail, overview tiles, theme

        /// <summary>Rail destinations in the order of the workspace tabs (ROMSIP is tab 0); Overview is not a tab.</summary>
        private RadioButton[] NavPages
        {
            get { return new[] { NavRomsip, NavBpl, NavOptionRoms, NavModules, NavCmos, NavSetup, NavPatches }; }
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            int index = Array.IndexOf(NavPages, sender as RadioButton);
            ShowPage(index >= 0 ? (int?)index : null);
        }

        /// <summary>Shows a workspace tab, or the overview for null.</summary>
        private void ShowPage(int? tab)
        {
            if (bios == null) return;
            OverviewPanel.Visibility = tab == null ? Visibility.Visible : Visibility.Collapsed;
            Tabs.Visibility = tab == null ? Visibility.Collapsed : Visibility.Visible;
            if (tab != null) Tabs.SelectedIndex = tab.Value;
        }

        private void ToolTile_Click(object sender, RoutedEventArgs e)
        {
            int index;
            var b = sender as FrameworkElement;
            if (b == null || !int.TryParse(b.Tag as string, out index) || index < 0 || index >= NavPages.Length) return;
            NavPages[index].IsChecked = true;
        }

        private void SidebarToggle_Click(object sender, RoutedEventArgs e)
        {
            bool compact = !NavRail.GetIsCompact(Sidebar);
            NavRail.SetIsCompact(Sidebar, compact);
            SidebarColumn.Width = new GridLength(compact ? 57 : 228);
            foreach (var item in NavPages.Concat(new[] { NavOverview }))
                ToolTipService.SetToolTip(item, compact ? item.Content : null);
        }

        private void ThemeToggle_Click(object sender, RoutedEventArgs e)
        {
            Theme.Toggle();
            UpdateThemeToggle();
            try { settings.SetTheme(Theme.Mode.ToString()); }
            catch (Exception ex) { Log("Could not save the theme to settings.xml: " + ex.Message); }
        }

        private void UpdateThemeToggle()
        {
            bool dark = Theme.Mode == ThemeMode.Dark;
            ThemeToggle.IsChecked = false;   // a plain action, not a pressed state
            ThemeToggle.Content = dark ? "\uE706" : "\uE708";   // sun / moon
            ThemeToggle.ToolTip = dark ? "Switch to the light theme" : "Switch to the dark theme";
        }

        #endregion

        private void Guide_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserGuide.html");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { ShowError("Open user guide", ex); }
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            new AboutWindow { Owner = this }.ShowDialog();
        }

        private void Link_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            e.Handled = true;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex) { ShowError("Open link", ex); }
        }

        private void RefreshAll()
        {
            bool loaded = bios != null;
            UpdateWorkspace();
            Tabs.IsEnabled = loaded;
            SaveAsButton.IsEnabled = loaded && bios.CanSave;
            ReloadButton.IsEnabled = loaded;

            if (!loaded) return;

            FilePathText.Text = biosPath;
            FileChipName.Text = OverviewTitle.Text = Path.GetFileName(biosPath);
            string arch = bios.Vendor == BiosVendor.Ami ? "AMIBIOS 8" : "Award 6.00PG";
            int sizeKb = bios.OriginalImage != null ? bios.OriginalImage.Length / 1024 : 0;
            FileChipMeta.Text = string.Format("· {0} · {1} KB", arch, sizeKb);
            OverviewArchText.Text = arch;
            OverviewSizeText.Text = string.Format("{0} KB flash image", sizeKb);

            // Setup layout word format (Abit uGuru boards differ), from the setup engine in awardext.rom
            var awardImage = bios as AwardBios;
            LayoutFormat.Current = LayoutOf(awardImage?.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
            RefreshUpperCmos();
            SyncMultiplierItem();
            SyncSplashItem();

            // Each step is timed; a slow one is named in the log so a slow load can be traced.
            Timed("Summary", RefreshSummary);
            Timed("Modules", RefreshModules);
            Timed("ROMSIP", RefreshRomsip);
            Timed("BPL", RefreshBpl);
            Timed("Option ROMs", RefreshOptionRoms);
            Timed("CMOS map", RefreshCmosMap);
            Timed("BIOS patches", RefreshTweaks);
            if (liftedExtension) RefreshSetupEditorLater();   // the edit refreshes everything again when the extension is back
            else Timed("Setup editor", RefreshSetupEditor);
            RefreshStatus();
        }

        private void Timed(string what, Action step)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            step();
            if (sw.ElapsedMilliseconds >= 300) Log(string.Format("  (refresh {0} took {1:N0} ms)", what, sw.ElapsedMilliseconds));
        }

        private void RefreshSaveState()
        {
            if (bios == null) return;

            bool modified = HasUnsavedChanges;
            bool repair = !modified && bios.CanSave && bios.NeedsRepair;    // no unsaved work, so nothing asks about it on closing
            SaveButton.IsEnabled = bios.CanSave && (modified || repair);
            StatusText.Text = modified ? "Modified, not saved" : repair ? "Needs repair, save to fix" : "No changes";
            StatusText.Foreground = (Brush)FindResource(modified || repair ? "WarningTextBrush" : "TextMutedBrush");
            OverviewChangesText.Text = modified ? "Modified" : repair ? "Repair" : "Clean";
            OverviewChangesHint.Text = modified ? "Use Save or Save As" : repair ? "Save repairs the image" : "Nothing to save";
            OverviewChangesGlyph.Text = modified || repair ? "\uE7BA" : "\uE73E";   // warning / check mark, so the state is not colour alone
            OverviewChangesGlyph.Foreground = (Brush)FindResource(modified || repair ? "WarnTextBrush" : "SuccessTextBrush");
        }

        private void RefreshStatus()
        {
            RefreshSaveState();
            if (bios == null) return;

            if (bios.CanSave)
            {
                int free = bios.FreeSpace;
                FreeSpaceText.Text = string.Format("Module space free: about {0:N0} bytes", free);
                bool repack = free < 0 && (bios as AwardBios)?.Repacking.Allowed == true;
                if (repack) FreeSpaceText.Text = "Module space full: modules are packed tighter when saving";
                FreeSpaceText.Foreground = (Brush)FindResource(free < 0 && !repack ? "DangerBrush" : "TextMutedBrush");
                OverviewFreeText.Text = repack ? "0 KB" : Kb(free);
                OverviewFreeHint.Text = repack ? "Packed tighter when saving" : free < 0 ? "Over by " + (-free).ToString("N0") + " bytes" : string.Format("about {0:N0} bytes", free);
            }
            else
            {
                FreeSpaceText.Text = "Saving disabled: " + (bios.LayoutError ?? "unsupported layout");
                FreeSpaceText.Foreground = (Brush)FindResource("DangerBrush");
                OverviewFreeText.Text = "-";
                OverviewFreeHint.Text = "Saving disabled";
            }
        }

        private void RefreshSummary()
        {
            LayoutText.Text = bios.LayoutSummary;
            ModulesText.Text = string.Format("{0} {1}", bios.AllModules.Count, bios.Vendor == BiosVendor.Ami ? "parts" : "modules");
            ChecksumText.Text = bios.ChecksumSummary;

            BplText.Text = bios.BplVersion != null ? string.Format("{0}, {1}", bios.BplVersion, bios.BplLocation) : "not found";
            RomsipText.Text = bios.RomsipLocation;

            int pci = bios.AllModules.Count(IsPciRomModule);
            OptionRomText.Text = bios.Vendor == BiosVendor.Ami
                ? string.Format("{0} PCI option ROM parts", pci)
                : string.Format("ISA: {0}; PCI: {1}", ((AwardBios)bios).IsaModules.Count > 0 ? string.Join(", ",((AwardBios)bios).IsaModules.Select(m=>m.Name)) : "none", pci);

            var info = BiosInfoFields();
            Func<string, string> val = k => info.Where(f => f.Key == k).Select(f => f.Value).FirstOrDefault();
            BiosInfoText.Text = info.Count == 0 ? (bios is AwardBios ? "no known fields found" : "-")
                : string.Join("   ", new[] { val("message"), val("id"), val("date") != null ? "date " + val("date") : null }.Where(x => !string.IsNullOrEmpty(x)));
            BiosInfoButton.IsEnabled = info.Count > 0;
            ChangelogButton.IsEnabled = !(bios is AwardBios) || ((AwardBios)bios).SystemModule != null;

            var warnings = new List<string>(bios.Warnings);
            if (bios.LayoutError != null) warnings.Insert(0, bios.LayoutError);
            WarningsText.Text = string.Join(Environment.NewLine, warnings);
            WarningsText.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NotesText.Text = string.Join(Environment.NewLine, bios.Notes);
            NotesText.Visibility = bios.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private List<BiosInfoField> BiosInfoFields()
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return new List<BiosInfoField>();
            try { return BiosInfo.Read(award.SystemModule.GetData(), SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F))).Where(f => f.Key != "cpuname").ToList(); }
            catch (Exception) { return new List<BiosInfoField>(); }
        }

        private void BiosInfoButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null) return;
            var dlg = new BiosInfoDialog(BiosInfoFields(), settings.AutoUpdateDates, (edited, automatic) =>
            {
                var undo = award.SaveEditState();
                try
                {
                    var extModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                    byte[] sys = award.SystemModule.GetData(), ext = SafeData(extModule);
                    sys = (byte[])sys.Clone();
                    ext = ext != null ? (byte[])ext.Clone() : null;
                    int oldLength = ext?.Length ?? 0;
                    var log = BiosInfo.Write(sys, ref ext, edited);
                    settings.SetAutoUpdateDates(automatic);
                    if (log.Count == 0) return true;
                    if (!sys.SequenceEqual(award.SystemModule.GetData())) bios.ReplaceModule(award.SystemModule, sys, null);
                    if (extModule != null && ext != null && !ext.SequenceEqual(extModule.GetData())) bios.ReplaceModule(extModule, ext, null);
                    if (ext != null && ext.Length > oldLength && !FitMultiplier(award, extModule, ref undo, "Setup color code")) { RefreshAll(); return false; }
                    foreach (var l in log) Log("BIOS info: " + l);
                    RefreshAll();
                    return true;
                }
                catch (Exception ex)
                {
                    undo();
                    RefreshAll();
                    ShowError("BIOS info", ex);
                    return false;
                }
            }) { Owner = this };
            dlg.ShowDialog();
        }

        private string ModuleInfo(BiosModule m)
        {
            if (m is AwardModule logo && AwardBitmap.IsLogo(logo.TypeId))
            {
                var bytes = SafeData(m);
                if (AwardBitmap.HasMagic(bytes)) return AwardBitmap.Describe(bytes) ?? "AWBM (raw only)";
            }
            var award = bios as AwardBios;
            if (award != null && ReferenceEquals(m, award.SystemModule) && award.RomsipOffset >= 0)
                return string.Format("ROMSIP x{0} at {1}", award.RomsipCount, Hex(award.RomsipOffset));

            if (m.Kind == ModuleKind.SystemBios && bios is AwardBios) return "";

            var rom = bios.GetOptionRomInfo(m);
            if (rom == null) return "";

            string s = rom.Describe();
            if (rom.Title != null) s += " - " + rom.Title;
            return s;
        }

        private static string ModuleState(BiosModule m)
        {
            if (m.IsNew) return "New";
            return m.IsModified ? "Modified" : "";
        }

        private bool IsPciRomModule(BiosModule m)
        {
            if (m.Kind == ModuleKind.PciRom) return true;
            if (m.Kind == ModuleKind.SystemBios || m.Kind == ModuleKind.IsaRom) return false;
            var info = bios.GetOptionRomInfo(m);
            return info != null && info.IsPci;
        }

        private List<ModuleRow> BuildModuleRows(Func<BiosModule, bool> filter)
        {
            var rows = new List<ModuleRow>();
            for (int i = 0; i < bios.AllModules.Count; i++)
            {
                var m = bios.AllModules[i];
                if (filter != null && !filter(m)) continue;
                rows.Add(new ModuleRow
                {
                    Index = i,
                    Name = m.Name.Split('\0')[0],
                    TypeName = m.TypeName,
                    TypeIdText = m.TypeIdText,
                    Packed = m.PackedLength,
                    Size = m.OriginalSize,
                    Info = ModuleInfo(m),
                    State = ModuleState(m),
                    Module = m,
                });
            }
            return rows;
        }

        private void RefreshModules()
        {
            ModuleGrid.ItemsSource = BuildModuleRows(null);
            UpdateModuleButtons();
        }

        private void UpdateModuleButtons()
        {
            var row = ModuleGrid.SelectedItem as ModuleRow;
            ModuleAddButton.Visibility = bios is AwardBios ? Visibility.Visible : Visibility.Collapsed;
            ModuleAddButton.IsEnabled = bios is AwardBios award && award.CanSave;
            ModuleRawButton.Visibility = row?.Module is AwardModule logo && AwardBitmap.IsLogo(logo.TypeId)
                ? Visibility.Visible : Visibility.Collapsed;
            ModuleExtractButton.IsEnabled = row != null;
            ModuleReplaceButton.IsEnabled = row != null;
            ModuleRemoveButton.IsEnabled = row != null && !row.Module.IsEssential;
        }

        #endregion

        #region Modules tab

        private void ModuleGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateModuleButtons();
        }

        private void ModuleGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ModuleGrid.SelectedItem is ModuleRow) ModuleExtractButton_Click(sender, e);
        }

        private void ModuleExtractButton_Click(object sender, RoutedEventArgs e)
        {
            ExtractSelectedModule(false);
        }

        private void ModuleRawButton_Click(object sender, RoutedEventArgs e)
        {
            ExtractSelectedModule(true);
        }

        private static byte[] ModuleFile(BiosModule module, bool raw, out string name)
        {
            name = module.ExtractionName();
            byte[] data = module.GetData();
            if (module is AwardModule m && AwardBitmap.IsLogo(m.TypeId) && AwardBitmap.HasMagic(data))
            {
                if (!raw && AwardBitmap.Describe(data) != null)
                {
                    if (!string.Equals(Path.GetExtension(name), ".bmp", StringComparison.OrdinalIgnoreCase))
                        name = Path.ChangeExtension(name, ".bmp");
                    return AwardBitmap.ToBmp(data);
                }
                name = Path.ChangeExtension(name, ".awbm");
            }
            return data;
        }

        private void ExtractSelectedModule(bool raw)
        {
            var row = ModuleGrid.SelectedItem as ModuleRow;
            if (row == null) return;
            try
            {
                byte[] data = ModuleFile(row.Module, raw, out string name);
                string path = ChooseSaveFile("Extract module (decompressed)", AnyFilter, name);
                if (path == null) return;
                File.WriteAllBytes(path, data);
                Log(string.Format("Extracted {0} to {1}", row.Module.Name, path));
            }
            catch (Exception ex)
            {
                ShowError("Extract module", ex);
            }
        }

        private void ModuleExtractAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (bios == null) return;

            string folder = Path.Combine(Path.GetDirectoryName(biosPath), Path.GetFileNameWithoutExtension(biosPath) + "_modules");
            if (!Confirm("Extract all modules, the BPL and the ROMSIP tables to" + Environment.NewLine + folder + " ?", "Extract all"))
                return;

            try
            {
                Directory.CreateDirectory(folder);
                var modules = bios.AllModules;
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (bios.BplVersion != null) used.Add("BPL-" + Bpl.ShortVersion(bios.BplVersion) + ".bpl");
                if (bios.RomsipCount > 0) used.Add("ROMSIP.bin");
                if (bios.ExtraRomsipCount > 0) used.Add("ROMSIP-MCP-straps.bin");
                for (int i = 0; i < modules.Count; i++)
                {
                    byte[] data = ModuleFile(modules[i], false, out string name);
                    string path = Path.Combine(folder, BiosModule.BatchExportPath(name, i, used));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, data);
                }

                if (bios.BplVersion != null)
                {
                    try
                    {
                        File.WriteAllBytes(Path.Combine(folder, "BPL-" + Bpl.ShortVersion(bios.BplVersion) + ".bpl"), bios.ExportBpl());
                    }
                    catch (Exception ex)
                    {
                        Log("BPL not exported: " + ex.Message);
                    }
                }
                if (bios.RomsipCount > 0)
                    File.WriteAllBytes(Path.Combine(folder, "ROMSIP.bin"), Romsip.Join(bios.GetRomsipTables()));
                if (bios.ExtraRomsipCount > 0)
                    File.WriteAllBytes(Path.Combine(folder, "ROMSIP-MCP-straps.bin"), Romsip.Join(bios.GetExtraRomsipTables()));

                Log(string.Format("Extracted {0} modules, BPL and ROMSIP tables to {1}", bios.AllModules.Count, folder));
            }
            catch (Exception ex)
            {
                ShowError("Extract modules", ex);
            }
        }

        private void ModuleAddButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(bios is AwardBios award)) return;
            try
            {
                var slots = new PickDialog.Choice { Label = "Free module slot", Selected = -1 };
                foreach (ushort id in award.AvailableModuleTypes())
                    slots.Items.Add(new KeyValuePair<int, string>(id, $"{id:X4}h   {ModuleTypes.Describe(id)}"));
                if (slots.Items.Count == 0) throw new InvalidOperationException("No available module slots.");
                var dlg = new PickDialog("Add Award module",
                    "Choose the firmware slot before selecting a file. Use an uncompressed module or a 4-bit or 8-bit indexed BMP for a logo. Adding a slot does not guarantee that this BIOS uses it.",
                    new[] { slots }, "Choose file...") { Owner = this };
                if (dlg.ShowDialog() != true) return;
                ushort type = (ushort)dlg.Result[0];
                string path = ChooseFile("Add " + ModuleTypes.Describe(type), AnyFilter, Path.GetDirectoryName(biosPath));
                if (path == null) return;
                byte[] file = File.ReadAllBytes(path);
                string name = Path.GetFileName(path);
                if (AwardBitmap.IsLogo(type) && !AwardBitmap.HasMagic(file) &&
                    !(file.Length >= 2 && file[0] == 'B' && file[1] == 'M') &&
                    !Confirm("This is not an indexed BMP or AWBM. Add the file unchanged as a raw logo?", "Raw logo")) return;
                var kind = ModuleTypes.KindOf(type);
                if (kind == ModuleKind.PciRom || kind == ModuleKind.IsaRom || type == 0x4080)
                {
                    var info = OptionRom.Parse(file);
                    if (kind == ModuleKind.PciRom || kind == ModuleKind.IsaRom || info.HasSignature)
                    {
                        info.RequireComplete(requirePci: kind == ModuleKind.PciRom);
                        if (PrepareRom(new PendingRom { Name = name, Data = file, Info = info }, false) == null) return;
                    }
                    if (kind == ModuleKind.PciRom && award.FindMatchingPciModule(info) != null &&
                        !Confirm("A PCI ROM for this device already exists. Add a second copy?", "Duplicate PCI device")) return;
                }
                name = ChooseModuleName(name, "Add");
                if (name == null) return;
                var added = award.AddModuleFile(name, type, file);
                Log($"Added {added.Name} as {added.TypeIdText} ({added.PackedLength} bytes packed)");
                RefreshAll();
                ModuleGrid.SelectedItem = ModuleGrid.Items.OfType<ModuleRow>().FirstOrDefault(r => r.Module == added);
                if (kind == ModuleKind.IsaRom) ReviewIsa(award, false);
            }
            catch (Exception ex) { ShowError("Add module", ex); }
        }

        private string ChooseModuleName(string name, string action)
        {
            // Legacy exports used an index. A genuine numeric prefix must remain an option.
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9]{3}_.+")) return name;
            var naming = new PickDialog("Module filename",
                $"The file {name} may be from an older indexed export. Confirm the name to store in the BIOS.",
                new PickDialog.Choice[0], action, "Module name", name.Substring(4), 64) { Owner = this };
            if (naming.ShowDialog() != true) return null;
            name = naming.TextResult.Trim();
            if (name.Length == 0) throw new InvalidDataException("Enter a module filename.");
            return name;
        }

        private void ModuleReplaceButton_Click(object sender, RoutedEventArgs e)
        {
            var row = ModuleGrid.SelectedItem as ModuleRow;
            if (row == null) return;

            var module = row.Module;
            if (module.IsEssential &&
                !Confirm(string.Format("{0} ({1}) is core BIOS code. Replacing it with the wrong file will make the board unbootable. Continue?", module.Name, module.TypeName), "Replace core module"))
                return;

            string path = ChooseFile("Replace " + module.Name, AnyFilter, InitialDir(romDir));
            if (path == null) return;

            try
            {
                byte[] data = File.ReadAllBytes(path);

                if (module is AwardModule target)
                {
                    data = AwardBios.ImportPayload(target.TypeId, data);
                    if (AwardBitmap.IsLogo(target.TypeId))
                    {
                        string before = AwardBitmap.Describe(SafeData(module));
                        string after = AwardBitmap.Describe(data);
                        if (before != null && before != after &&
                            !Confirm($"Current logo: {before}\nReplacement: {after ?? "unrecognized raw format"}\nThe BIOS may not display it. Continue?", "Change logo format")) return;
                    }
                }
                var oldRom = bios.GetOptionRomInfo(module);
                var newRom = OptionRom.Parse(data);
                if (module.NeedsRomChecksumWarning(newRom))
                {
                    newRom.RequireComplete();
                    if (PrepareRom(new PendingRom { Name = Path.GetFileName(path), Data = data, Info = newRom }, false) == null)
                        return;
                }
                if (oldRom != null && oldRom.IsPci && newRom.IsPci &&
                    (oldRom.VendorId != newRom.VendorId || oldRom.DeviceId != newRom.DeviceId) &&
                    !Confirm(string.Format("The new ROM is for {0:X4}:{1:X4}, the current one for {2:X4}:{3:X4}. Replace anyway?",
                        newRom.VendorId, newRom.DeviceId, oldRom.VendorId, oldRom.DeviceId), "Different device"))
                    return;

                var award = bios as AwardBios;
                bool discard = award != null && module == award.SystemModule && romsipEditor.WouldDiscardEdits(data);
                if (discard && !Confirm("The replacement changes or removes the ROMSIP tables. Discard unapplied ROMSIP edits and replace the system BIOS?", "Unapplied ROMSIP edits"))
                    return;

                string oldName = module.Name;
                if (module is AwardModule existing)
                {
                    string name = ChooseModuleName(Path.GetFileName(path), "Replace");
                    if (name == null) return;
                    award.ReplaceModuleFile(existing, data, name);
                }
                else bios.ReplaceModule(module, data, null);
                if (discard) romsipDocument = new object();
                Log(string.Format("Replaced {0} with {1} ({2} bytes, {3} packed)", oldName, path, data.Length, module.PackedLength));
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Replace module", ex);
            }
        }

        private void ModuleRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            var row = ModuleGrid.SelectedItem as ModuleRow;
            if (row == null) return;
            RemoveModule(row.Module);
        }

        /// <summary>The names of the Setup settings whose register writes are in this table ROM (late ones).</summary>
        private List<string> SettingsWrittenBy(BiosModule module)
        {
            byte[] data = SafeData(module);
            if (!(bios is AwardBios) || setup == null || !NftRom.IsTableRom(data)) return new List<string>();
            var fields = NftRom.Parse(data).RomFields.Where(f => f.Actions.Count > 0).ToList();
            return setup.Items.Where(i => fields.Any(f => f.CmosIndex == i.CmosIndex && f.CmosMask == i.CmosMask))
                .Select(i => PlainName(i.Name)).Distinct().ToList();
        }

        private void RemoveModule(BiosModule module)
        {
            try
            {
                bool early = (bios as AwardBios)?.HasAttachedEarlyWrites(module) == true;
                string message = string.Format("Remove {0} ({1})?", module.Name, module.TypeName);
                if (early) message += "\n\nThis also removes its early register writes. Setup entries will remain.";
                else if (bios is AwardBios award && module.Kind == ModuleKind.IsaRom &&
                    NftRom.IsTableRom(module.GetData()) && award.EarlyHookInfo.State == EarlyHook.HookState.Applied)
                    message += "\n\nEarly register writes will remain installed. Review them separately after removing this ROM.";
                var orphans = SettingsWrittenBy(module);
                if (orphans.Count > 0)
                    message += "\n\nThis ROM writes the registers of these Setup settings. They stay in Setup but will do nothing at boot:\n\n" + string.Join(", ", orphans);
                if (!Confirm(message, "Remove module")) return;
                bios.RemoveModule(module);
                Log("Removed " + module.Name);
                if (orphans.Count > 0) Log("No register writes any more: " + string.Join(", ", orphans));
                if (early) Log("Removed the attached early register writes.");
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Remove module", ex);
            }
        }

        #endregion

        #region ROMSIP tab

        private RomsipEditorView romsipEditor;
        // Save As reloads the same working document. Open and Discard start a new one.
        private object romsipDocument = new object();
        private byte[] romsipLoadedFrom;
        private byte[][] romsipLoaded;

        private void CreateRomsipEditor()
        {
            romsipEditor = new RomsipEditorView(new RomsipEditorActions
            {
                ImageIdentity = () => romsipDocument,
                FirstByte = () => bios != null ? bios.RomsipFirstByte : 0,
                Current = () => bios != null && bios.RomsipCount > 0 ? bios.GetRomsipTables() : null,
                Loaded = LoadedRomsip,
                Roles = RomsipRoles,
                ProfilesInfo = () => bios is AmiBios ? AmiProfilesInfo() : (bios as AwardBios)?.RomsipProfilesInfo,
                ProfileFields = () => bios is AmiBios ? AmiProfileFields() : RomsipProfileFields(),
                ApplyProfiles = (profiles, index, mask) => bios is AmiBios ? ApplyAmiProfiles(profiles, index) : ApplyRomsipProfiles(profiles, index, mask),
                Where = k => bios != null ? Hex(bios.RomsipTablesOffset + k * bios.RomsipStride) : "",
                Apply = ApplyRomsip,
                ExportCurrent = ExportRomsip,
                ExportMcp = ExportMcpTables,
                HasMcp = () => bios != null && bios.ExtraRomsipCount > 0,
                LibraryDir = () => romsipDir,
                Prompt = (title, message, text) => PromptText(title, message, text),
                ChooseFile = () => ChooseFile("Choose a ROMSIP set (256 bytes per table)", AnyFilter, InitialDir(romsipDir)),
                Log = Log,
            });
            RomsipHost.Content = romsipEditor;
            romsipEditor.PendingChanged += RefreshSaveState;
        }

        /// <summary>The ROMSIP tables of the file as opened (or last saved), for the "vs file" column.</summary>
        /// <summary>When this BIOS uses each ROMSIP table, read by running its selection code in the emulator.</summary>
        private RomsipSelection.Result RomsipRoles()
        {
            var award = bios as AwardBios;
            if (award == null || award.RomsipCount <= 0 || award.SystemModule == null) return null;
            var lang = award.Modules.FirstOrDefault(m => m.Name.ToUpperInvariant().Contains("_EN_CODE"));
            var ext = award.Modules.FirstOrDefault(m => m.Name.ToLowerInvariant().Contains("awardext"));
            return RomsipSelection.Detect(award.SystemModule.GetData(), ext?.GetData(), lang?.GetData(), award.RomsipTablesOffset, award.RomsipCount, award.RomsipStride);
        }

        /// <summary>Setup items (native pages and the Setup extension) whose CMOS field can pick a ROMSIP profile.</summary>
        private List<RomsipProfileField> RomsipProfileFields()
        {
            var list = new List<RomsipProfileField>();
            try
            {
                var screen = LoadSetupScreen(false);
                var eligible = new HashSet<ScreenItem>(RomsipSelector.Candidates((AwardBios)bios, screen));
                Action<IEnumerable<ScreenItem>, string> walk = null;
                walk = (items, path) =>
                {
                    foreach (var it in items)
                    {
                        if (it.Extension != null) { walk(it.Extension, SetupText.FromBios(it.Name).Trim()); continue; }
                        if (!eligible.Contains(it)) continue;
                        string where = path ?? (it.Page > 0 ? SetupText.FromBios(screen.Title(it.Page)).Trim() : "hidden");
                        list.Add(new RomsipProfileField
                        {
                            Text = string.Format("{0} › {1}   (CMOS {2:X2}h mask {3:X2}h, {4} options)", where, SetupText.FromBios(it.Name).Trim(), it.CmosIndex, it.Mask, it.Options.Count),
                            Min = it.Min, Max = it.Max, Hidden = it.Hidden.ToList(),
                            CmosIndex = it.CmosIndex, Mask = it.Mask, Options = it.Options.Select(o => SetupText.FromBios(o).Trim()).ToList(),
                        });
                    }
                };
                walk(screen.Items, null);
            }
            catch (Exception ex)
            {
                Log("ROMSIP profiles: setup items could not be read (" + ex.Message + "); type the CMOS index and mask instead");
            }
            // items whose name mentions ROMSIP/profile first
            return list.OrderByDescending(f => f.Text.IndexOf("ROMSIP", StringComparison.OrdinalIgnoreCase) >= 0 || f.Text.IndexOf("profile", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        private void CheckSavedProfileOptions(AwardBios award)
        {
            var info = award.RomsipProfilesInfo;
            if (info.State != RomsipProfiles.HookState.Applied) return;
            var field = BusyWindow.Run("ROMSIP profiles", RomsipEditorView.ReadingProfiles, RomsipProfileFields).FirstOrDefault(f => f.CmosIndex == info.CmosIndex && f.Mask == info.CmosMask);
            if (field == null)
            {
                if (info.RequiresSelector)
                    throw new InvalidOperationException("The ROMSIP selector is missing. Restore the setting or remove the profiles.");
                return;
            }
            var error = field.CheckOptions(info.Profiles.Select(p => p.Label).ToList());
            if (error != null) throw new InvalidOperationException("ROMSIP profiles. " + error);
        }

        private bool ApplyRomsipProfiles(IList<RomsipProfiles.Profile> profiles, int cmosIndex, int cmosMask)
        {
            var award = bios as AwardBios;
            if (award == null) return false;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var old = award.RomsipProfilesInfo;
                bool bound = profiles == null ? old.RequiresSelector :
                    BusyWindow.Run("ROMSIP profiles", RomsipEditorView.ReadingProfiles, RomsipProfileFields).Any(f => f.CmosIndex == cmosIndex && f.Mask == cmosMask);
                List<string> log;
                if (bound || (old.RequiresSelector && profiles != null))
                {
                    if (profiles == null) { cmosIndex = old.CmosIndex; cmosMask = old.CmosMask; }
                    var staged = pendingExtension;
                    if (old.RequiresSelector && (cmosIndex != old.CmosIndex || cmosMask != old.CmosMask) &&
                        staged != null && staged.Settings.Any(s => s.Item.CmosIndex == old.CmosIndex && s.Item.CmosMask == old.CmosMask))
                    {
                        staged = TweakSet.FromXml(staged.ToXml());
                        RomsipSelector.SyncExtension(staged, old, null, old.CmosIndex, old.CmosMask);
                    }
                    if (staged != null && staged.Settings.Any(s => s.Item.CmosIndex == cmosIndex && s.Item.CmosMask == cmosMask))
                    {
                        staged = TweakSet.FromXml(staged.ToXml());
                        RomsipSelector.SyncExtension(staged, old, profiles, cmosIndex, cmosMask);
                    }
                    log = new List<string>();
                    var path = Path.Combine(romDir, NftRom.TemplateName);
                    var template = File.Exists(path) ? File.ReadAllBytes(path) : null;
                    var updated = BusyWindow.Run("ROMSIP profiles", "Building the profiles and testing them...", () =>
                    {
                        var result = RomsipSelector.Apply(award, bound ? profiles : null, cmosIndex, cmosMask, template, log);
                        if (!bound) log.AddRange(result.SetRomsipProfiles(profiles, cmosIndex, cmosMask));
                        return result;
                    });
                    updated.Repacking = award.Repacking;
                    if (extensionOriginal == null) extensionOriginal = award.OriginalImage;
                    bios = updated;
                    pendingExtension = staged;
                }
                else log = BusyWindow.Run("ROMSIP profiles", "Building the profiles and testing them...", () =>
                    profiles == null ? award.RemoveRomsipProfiles() : award.SetRomsipProfiles(profiles, cmosIndex, cmosMask));
                foreach (var line in log) Log(line);
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("ROMSIP profiles", ex);
                return false;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private byte[][] LoadedRomsip()
        {
            if (bios == null) return null;
            var opened = extensionOriginal ?? bios.OriginalImage;
            if (!ReferenceEquals(romsipLoadedFrom, opened))
            {
                romsipLoadedFrom = opened;
                if (extensionOriginal == null && !bios.IsModified)   // just opened or saved: the image's tables are the file's (no second parse)
                {
                    romsipLoaded = bios.RomsipCount > 0 ? bios.GetRomsipTables() : null;
                    return romsipLoaded;
                }
                try
                {
                    var original = BiosImage.Load(opened);
                    romsipLoaded = original.RomsipCount > 0 ? original.GetRomsipTables() : null;
                }
                catch
                {
                    romsipLoaded = null;
                }
            }
            return romsipLoaded;
        }

        private void RefreshRomsip()
        {
            if (romsipEditor == null) CreateRomsipEditor();
            romsipEditor.Reload();
        }

        private bool ApplyRomsip(byte[][] tables, string what)
        {
            if (bios == null) return false;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                int first = bios.RomsipFirstByte;
                if (first > 0)
                {
                    // Only the FID entries are stored: a set from another board gives those, not its shared bytes
                    var stored = bios.GetRomsipTables();
                    if (tables.Length == stored.Length && tables.All(t => t != null && t.Length == Romsip.TableSize))
                    {
                        var kept = stored.Select((t, i) => t.Take(first).Concat(tables[i].Skip(first)).ToArray()).ToArray();
                        if (Romsip.CountDifferences(kept, tables) > 0)
                            Log("ROMSIP: this BIOS stores only bytes 80h-FFh of its tables. The set's other bytes (00h-7Fh) are not used.");
                        tables = kept;
                    }
                }
                int changed = Romsip.CountDifferences(bios.GetRomsipTables(), tables);
                Patch("ROMSIP tables", () => bios.ReplaceRomsip(tables));

                var award = bios as AwardBios;
                Log(string.Format("ROMSIP: {0} ({1} bytes changed){2}", what, changed,
                    award != null
                        ? string.Format(", system BIOS recompressed to {0} bytes", award.SystemModule.CompressedData.Length)
                        : ", boot block checksum updated"));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Apply ROMSIP", ex);
                return false;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void ExportRomsip()
        {
            if (bios == null || bios.RomsipCount <= 0) return;

            string path = ChooseSaveFile("Export ROMSIP set", AnyFilter,
                "ROMSIP-" + SafeFileName(Path.GetFileNameWithoutExtension(biosPath)) + ".bin");
            if (path == null) return;

            try
            {
                File.WriteAllBytes(path, Romsip.Join(bios.GetRomsipTables()));
                Log(string.Format("Exported {0} ROMSIP tables to {1}", bios.RomsipCount, path));
            }
            catch (Exception ex)
            {
                ShowError("Export ROMSIP", ex);
            }
        }

        private void ExportMcpTables()
        {
            if (bios == null || bios.ExtraRomsipCount <= 0) return;

            string path = ChooseSaveFile("Export MCP strap tables", AnyFilter,
                "ROMSIP-MCP-" + SafeFileName(Path.GetFileNameWithoutExtension(biosPath)) + ".bin");
            if (path == null) return;

            try
            {
                File.WriteAllBytes(path, Romsip.Join(bios.GetExtraRomsipTables()));
                Log(string.Format("Exported {0} MCP strap tables to {1}", bios.ExtraRomsipCount, path));
            }
            catch (Exception ex)
            {
                ShowError("Export MCP tables", ex);
            }
        }

        #endregion

        #region BPL tab

        private void ScanBplLibrary()
        {
            var items = new List<BplItem>();
            if (Directory.Exists(bplDir))
            {
                foreach (string f in Directory.GetFiles(bplDir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var item = BplItem.TryLoad(f);
                        if (item != null) items.Add(item);
                    }
                    catch (Exception ex)
                    {
                        Log("Skipped " + f + ": " + ex.Message);
                    }
                }
            }
            BplGrid.ItemsSource = items;
            Log(string.Format("BPL library: {0} files in {1}", items.Count, bplDir));
        }

        private void BplRescanButton_Click(object sender, RoutedEventArgs e)
        {
            ScanBplLibrary();
            RefreshBpl();
        }

        private void BplBrowseButton_Click(object sender, RoutedEventArgs e)
        {
            string path = ChooseFile("Choose a BPL file", "BPL files (*.bpl;*.bin)|*.bpl;*.bin|All files (*.*)|*.*", InitialDir(bplDir));
            if (path == null) return;

            try
            {
                var item = BplItem.TryLoad(path);
                if (item == null) throw new InvalidDataException("The file has no NVDAMC/NVMM version string, it does not look like a BPL.");

                var items = new List<BplItem>((BplGrid.ItemsSource as List<BplItem>) ?? new List<BplItem>()) { item };
                BplGrid.ItemsSource = items;
                BplGrid.SelectedItem = item;
            }
            catch (Exception ex)
            {
                ShowError("Load BPL", ex);
            }
        }

        private void BplGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshBpl();
        }

        private void RefreshBpl()
        {
            if (bios == null) return;

            BplCurrentText.Text = bios.BplVersion != null
                ? string.Format("{0}{1}{2}", bios.BplVersion, Environment.NewLine, bios.BplLocation)
                : "No BPL found in this image.";
            var awardBpl = bios as AwardBios;
            BplConvertButton.IsEnabled = false;
            BplConvertButton.ToolTip = "Conversion requires a recognized CPC-on Award BPL timing block.";
            if (awardBpl != null && awardBpl.BplStart >= 0)
            {
                var current = awardBpl.GetBpl();
                bool off = CommandRateHook.SetsTwoT(current, 0, current.Length);
                var converted = BplCpc.ConvertToOff(current);
                bool convertible = converted != null;
                if (off || convertible) BplCurrentText.Text += off ? "  •  CPC off (2T)" : "  •  CPC on (1T)";
                if (convertible)
                {
                    BplConvertButton.IsEnabled = awardBpl.CanSave && awardBpl.CanSelectBpl(converted, out _);
                    BplConvertButton.ToolTip = BplConvertButton.IsEnabled
                        ? "Change the current image only. Use Export current BPL to save a separate file."
                        : "The current BPL area must support replacement.";
                }
                else if (off) BplConvertButton.ToolTip = "The current BPL already initializes at 2T.";
            }
            BplExportButton.IsEnabled = bios.BplVersion != null && bios.BplLocation != null;

            var item = BplGrid.SelectedItem as BplItem;
            if (item == null)
            {
                BplSelectedText.Text = "-";
                BplApplyButton.IsEnabled = false;
                return;
            }

            string message;
            var award = bios as AwardBios;
            bool ok = award != null ? award.CanSelectBpl(item.Data, out message) : bios.CheckBpl(item.Data, out message);
            if (ok && award != null)
                message += " Board compatibility is unverified. A different BPL may prevent POST or change memory behavior.";

            BplSelectedText.Text = string.Format("{0}{1}{2}{1}{3:N0} bytes. {4}", item.Name, Environment.NewLine, item.Version, item.Data.Length, message);
            BplApplyButton.IsEnabled = ok;
        }

        private bool ApplyAwardBpl(AwardBios award, byte[] data, bool convert)
        {
            string warning = award.BplConfirmation(data);
            if (warning != null && !Confirm(warning, "Check BPL completeness")) return false;
            string action = convert ? "Convert the current BPL to CPC off (2T)" : "Apply the selected BPL";
            if (award.NeedsBplConversion(data) &&
                !Confirm(string.Format("This BPL is built for F000:{0:X4}. It will be converted to F000:{1:X4}, the address this image runs its BPL at. " +
                    "This is experimental: no converted BPL has been started on a board yet. Have a way to recover the flash chip before you use the image. Continue?",
                    Bpl.LinkBase(data, 0, data.Length), award.BplAddress), "Convert BPL address")) return false;
            if (award.NeedsHookChange(data))
            {
                bool upgrade = CommandRateHook.SetsTwoT(data, 0, Math.Min(data.Length, award.BplLength));
                if (upgrade)
                {
                    var choice = Dialogs.Ask(this, DialogKind.Question, "Command Rate",
                        action + "? The installed hook expects 1T initialization.", null,
                        new DialogChoice("Upgrade hook", MessageBoxResult.Yes)
                        { Description = "Keep the CMOS binding. Auto switches to 1T after initialization and 2T stays at 2T." },
                        new DialogChoice("Disconnect hook", MessageBoxResult.No)
                        { Description = "Use fixed 2T. The Setup item remains disconnected." },
                        new DialogChoice("Cancel", MessageBoxResult.Cancel));
                    if (choice != MessageBoxResult.Yes && choice != MessageBoxResult.No) return false;
                    upgrade = choice == MessageBoxResult.Yes;
                }
                else if (!Confirm(action + " and disconnect the Command Rate hook? The BPL will determine the command rate.", "Command Rate")) return false;
                LogLines(BusyWindow.Run("Replacing the BPL", "Changing the BPL and the Command Rate hook and testing them...", () => award.ChangeBplAndHook(data, warning != null, upgrade)));
            }
            else
            {
                if (convert && !Confirm(action + "? Only the loaded image changes. Use Export current BPL to save a separate copy.", "Convert BPL")) return false;
                LogLines(Patch("Replacing the BPL", () => award.ReplaceBpl(data, warning != null)));
            }
            return true;
        }

        private void BplConvertButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(bios is AwardBios award) || award.BplStart < 0) return;
            try
            {
                var off = BplCpc.ConvertToOff(award.GetBpl());
                if (off == null || !ApplyAwardBpl(award, off, true)) return;
                Log("Converted the current BPL to CPC off (2T).");
                RefreshAll();
            }
            catch (Exception ex) { ShowError("Convert BPL", ex); }
        }

        private void BplApplyButton_Click(object sender, RoutedEventArgs e)
        {
            var item = BplGrid.SelectedItem as BplItem;
            if (item == null || bios == null) return;

            try
            {
                string old = bios.BplVersion;
                var award = bios as AwardBios;
                if (award == null) LogLines(Patch("Replacing the BPL", () => bios.ReplaceBpl(item.Data)));
                else if (!ApplyAwardBpl(award, item.Data, false)) return;
                Log(string.Format("BPL replaced: {0} -> {1} ({2})", old, bios.BplVersion, item.Name));
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Apply BPL", ex);
            }
        }

        private void BplExportButton_Click(object sender, RoutedEventArgs e)
        {
            if (bios == null || bios.BplVersion == null) return;

            string name = string.Format("BPL-{0}-{1}.bpl", Bpl.ShortVersion(bios.BplVersion),
                SafeFileName(Path.GetFileNameWithoutExtension(biosPath)));
            string path = ChooseSaveFile("Export BPL", "BPL files (*.bpl)|*.bpl|All files (*.*)|*.*", name);
            if (path == null) return;

            try
            {
                File.WriteAllBytes(path, bios.ExportBpl());
                Log(string.Format("Exported {0} to {1}", bios.BplVersion, path));
            }
            catch (Exception ex)
            {
                ShowError("Export BPL", ex);
            }
        }

        #endregion

        #region Option ROMs tab

        private void RefreshOptionRoms()
        {
            bool ami = bios.Vendor == BiosVendor.Ami;
            LateIsaFallback.Visibility = ami ? Visibility.Collapsed : Visibility.Visible;
            IsaGroup.Header = ami ? "Legacy option ROM (as a PCI ROM part)" : "Legacy (ISA) option ROM";
            IsaSlotText.Text = bios.LegacyRomSlotDescription;
            IsaOrderPanel.Visibility=ami ? Visibility.Collapsed : Visibility.Visible;
            if (!ami)
            {
                var list=((AwardBios)bios).IsaModules;
                var keep=IsaOrder.SelectedItem as AwardModule;
                IsaOrder.ItemsSource=list;
                IsaOrder.SelectedItem=list.Contains(keep) ? keep : list.FirstOrDefault();
            }
            RefreshIsaSelection();
            PciGrid.ItemsSource = BuildModuleRows(IsPciRomModule);
            PciRemoveButton.IsEnabled = PciGrid.SelectedItem != null;

            RefreshPendingPci();
        }

        private BiosModule SelectedIsa => bios is AwardBios ? IsaOrder.SelectedItem as AwardModule : bios?.FindLegacyRomModule();

        private void IsaOrderChanged(object sender, SelectionChangedEventArgs e)
        {
            if (bios!=null && IsaEarlier!=null) RefreshIsaSelection();
        }

        private void RefreshIsaSelection()
        {
            var legacy=SelectedIsa;
            bool multi=bios is AwardBios ab && ab.IsaSlotCount>1;
            IsaEarlier.IsEnabled=multi && IsaOrder.SelectedIndex>0;
            IsaLater.IsEnabled=multi && IsaOrder.SelectedIndex>=0 && IsaOrder.SelectedIndex+1<IsaOrder.Items.Count;
            if (legacy != null)
            {
                var info = bios.GetOptionRomInfo(legacy);
                string state = ModuleState(legacy);
                IsaCurrentText.Text = string.Format("{0} ({1}){2}", legacy.Name, info != null ? info.Describe() : "not an option ROM",
                    state.Length > 0 ? " - " + state : "");
            }
            else
            {
                IsaCurrentText.Text = bios.CanAddLegacyRom ? "None" : "None - no part to put a legacy ROM in";
            }
            IsaRemoveButton.IsEnabled = legacy != null && !legacy.IsEssential && bios.CanAddLegacyRom;

            bool canInsert = legacy != null || bios.CanAddLegacyRom;
            IsaNewText.Text = pendingIsa != null
                ? string.Format("{0} ({1}) - {2}", pendingIsa.Name, pendingIsa.Info.Describe(),
                    !canInsert ? "cannot be inserted" : multi ? "choose slot on insert" : legacy != null ? "will replace " + legacy.Name : "will be added")
                : "-";
            IsaApplyButton.IsEnabled = pendingIsa != null && canInsert;
            IsaEmulateButton.IsEnabled = pendingIsa != null || legacy != null;

        }

        private void RefreshPendingPci()
        {
            if (pendingPci != null)
            {
                var match = bios.FindMatchingPciModule(pendingPci.Info);
                string action;
                if (match != null)
                {
                    var old = bios.GetOptionRomInfo(match);
                    action = string.Format("will replace {0}{1}", match.Name,
                        old != null && old.Version != null ? " (v" + old.Version + ")" : "");
                }
                else
                {
                    action = bios.Vendor==BiosVendor.Ami ? "will be added as a new PCI ROM part" : "will be added as a new PCI module";
                }
                PciNewText.Text = string.Format("{0} ({1}) - {2}", pendingPci.Name, pendingPci.Info.Describe(), action);
            }
            else
            {
                PciNewText.Text = "-";
            }
            PciApplyButton.IsEnabled = pendingPci != null;
            PciBindButton.IsEnabled = pendingPci != null && pendingPci.Info.IsPci;
        }

        private PendingRom LoadRom(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            var info = OptionRom.Parse(data);
            info.RequireComplete();
            return new PendingRom { Name = Path.GetFileName(path), Data = data, Info = info };
        }

        private byte[] PrepareRom(PendingRom rom, bool fix)
        {
            if (rom.Info.ChecksumOk) return rom.Data;

            if (fix)
            {
                Log(string.Format("Fixed the checksum of {0}", rom.Name));
                return OptionRom.FixChecksum(rom.Data);
            }

            if (!Confirm(rom.Name + " has a wrong checksum. The BIOS may skip or reject it. Insert it anyway?", "Option ROM checksum"))
                return null;

            return rom.Data;
        }

        private void IsaChooseButton_Click(object sender, RoutedEventArgs e)
        {
            string path = ChooseFile("Choose a legacy option ROM", RomFilter, InitialDir(romDir));
            if (path == null) return;

            try
            {
                pendingIsa = LoadRom(path);
                if (pendingIsa.Info.IsPci && bios.Vendor == BiosVendor.Award)
                    Log(pendingIsa.Name + " has a PCI data structure; PCI ROMs usually go in the PCI section");
                RefreshOptionRoms();
            }
            catch (Exception ex)
            {
                ShowError("Load option ROM", ex);
            }
        }

        private ushort PickIsaTarget(AwardBios award,Window owner)
        {
            var list=award.IsaModules;
            if (list.Count==0) return award.FreeIsaSlot;
            var pick=new PickDialog.Choice { Label="ISA slot", Selected=award.FreeIsaSlot };
            foreach (ushort id in award.IsaSlots)
            {
                if (award.SkipExtensionRom && list.Any(m=>m.TypeId==id && TweakSet.IsExtensionRom(m))) continue;
                var existing=list.FirstOrDefault(m=>m.TypeId==id);
                pick.Items.Add(new KeyValuePair<int,string>(id,$"{id:X4}h   "+
                    (existing==null ? "Add alongside existing ROMs" : "Replace "+existing.Name)));
            }
            var dlg=new PickDialog("ISA execution order","Award runs lower slots first. A later write can override an earlier ROM or boot hook. Replacing a ROM removes its functions.",
                new[]{pick},"Select slot") { Owner=owner };
            if (dlg.ShowDialog()!=true) return 0;
            ushort slot=(ushort)dlg.Result[0];
            var old=list.FirstOrDefault(x=>x.TypeId==slot);
            if (old!=null && !Dialogs.Confirm(owner,"Replace ISA ROM?",$"Replace {old.Name} in slot {slot:X4}h? Its existing functions will be lost.","Replace","Cancel",true)) return 0;
            return slot;
        }

        private bool ReviewIsa(AwardBios award,bool saving,bool manual=false)
        {
            var warnings=BusyWindow.Run("ISA ROM checks","Running the option ROMs in the emulator...",() => award.IsaWarnings());
            if (warnings.Count==0 && !manual) return true;
            string text="Execution order\n"+string.Join("\n",award.IsaModules.Select(m=>$"{m.TypeId:X4}h   {m.Name}"))+
                "\n\n"+(warnings.Count==0 ? "No overlapping PCI writes detected." : string.Join("\n",warnings));
            if (saving) return Dialogs.Confirm(this,"ISA ROM checks",text+"\n\nSave this image?","Save","Cancel");
            Dialogs.Show(this,text,"ISA ROM checks",MessageBoxButton.OK,warnings.Count==0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            return true;
        }

        private void IsaConflictsClick(object sender,RoutedEventArgs e)
        {
            if (bios is AwardBios award) ReviewIsa(award,false,true);
        }

        private void MoveIsaClick(object sender,RoutedEventArgs e)
        {
            try
            {
                if (!(bios is AwardBios award) || !(SelectedIsa is AwardModule m)) return;
                award.MoveIsa(m,sender==IsaEarlier ? -1 : 1);
                RefreshAll();
                IsaOrder.SelectedItem=m;
                ReviewIsa(award,false);
            }
            catch (Exception ex) { ShowError("ISA execution order",ex); }
        }

        private void IsaApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (pendingIsa == null || bios == null) return;

            try
            {
                byte[] data = PrepareRom(pendingIsa, IsaFixChecksum.IsChecked == true);
                if (data == null) return;

                var award=bios as AwardBios;
                ushort slot=award==null ? (ushort)0 : PickIsaTarget(award,this);
                if (award!=null && slot==0) return;
                var before = award==null ? bios.FindLegacyRomModule() : award.IsaModules.SingleOrDefault(x=>x.TypeId==slot);
                string oldName = before != null ? before.Name : null;
                var m = award==null ? bios.InsertLegacyRom(data, pendingIsa.Name) : award.InstallIsa(slot,data,pendingIsa.Name,true);
                Log(oldName != null
                    ? string.Format("Legacy ROM {0} replaced with {1}", oldName, pendingIsa.Name)
                    : string.Format("Legacy ROM {0} added as {1}", pendingIsa.Name, m.TypeName));

                pendingIsa = null;
                RefreshAll();
                if (award!=null) { IsaOrder.SelectedItem=m; ReviewIsa(award,false); }
            }
            catch (Exception ex)
            {
                ShowError("Insert option ROM", ex);
            }
        }

        private void IsaEmulateButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var win = new EmulatorWindow { Owner = this };
                if (pendingIsa != null)
                {
                    win.SetRom(pendingIsa.Name, pendingIsa.Data);
                }
                else if (bios != null)
                {
                    var legacy = SelectedIsa;
                    if (legacy != null) win.SetRom(legacy.Name + " (from the BIOS image)", legacy.GetData());
                }
                win.Show();
            }
            catch (Exception ex)
            {
                ShowError("Open emulator", ex);
            }
        }

        private void EmulatorButton_Click(object sender, RoutedEventArgs e)
        {
            var win = new EmulatorWindow { Owner = this };
            win.Show();
        }

        private void IsaRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            var legacy = SelectedIsa;
            if (legacy != null) RemoveModule(legacy);
        }

        private void PciChooseButton_Click(object sender, RoutedEventArgs e)
        {
            string path = ChooseFile("Choose a PCI option ROM", RomFilter, InitialDir(romDir));
            if (path == null) return;

            try
            {
                var rom = LoadRom(path);
                if (!rom.Info.IsPci)
                    throw new InvalidDataException("The ROM has no PCI data structure (PCIR). Use the legacy option ROM section instead.");
                pendingPci = rom;
                RefreshOptionRoms();
            }
            catch (Exception ex)
            {
                ShowError("Load PCI ROM", ex);
            }
        }

        private void PciGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            PciRemoveButton.IsEnabled = PciGrid.SelectedItem != null;
        }

        private void PciApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (pendingPci == null || bios == null) return;

            try
            {
                byte[] data = PrepareRom(pendingPci, PciFixChecksum.IsChecked == true);
                if (data == null) return;

                var match = bios.FindMatchingPciModule(pendingPci.Info);
                if (match != null)
                {
                    string oldName = match.Name;
                    bios.ReplaceModule(match, data, pendingPci.Name);
                    Log(string.Format("PCI ROM {0} replaced with {1} ({2})", oldName, pendingPci.Name, pendingPci.Info.Describe()));
                }
                else
                {
                    var m = bios.AddPciRom(data, pendingPci.Name, pendingPci.Info);
                    Log(string.Format("PCI ROM {0} added as {1} ({2})", pendingPci.Name, m.TypeName, pendingPci.Info.Describe()));
                }

                pendingPci = null;
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Insert PCI ROM", ex);
            }
        }

        /// <summary>nForce2 MCP/MCP-T/MCP2 devices that are on every board and have no option ROM of their own.</summary>
        private static readonly KeyValuePair<ushort, string>[] Nforce2Devices =
        {
            new KeyValuePair<ushort, string>(0x0064, "nForce2 SMBus controller"),
            new KeyValuePair<ushort, string>(0x0065, "nForce2 IDE controller"),
            new KeyValuePair<ushort, string>(0x0067, "nForce2 USB 1.1 (OHCI) controller"),
            new KeyValuePair<ushort, string>(0x0068, "nForce2 USB 2.0 (EHCI) controller"),
        };

        /// <summary>
        /// Binds the chosen PCI ROM to a device: in place of a ROM module the image has (the ROM takes that module's ids;
        /// its setup switch, e.g. Onboard LAN Boot ROM, then switches the new ROM), or as a new module for an nForce2
        /// device that has no ROM (experimental: whether the BIOS runs a module for that device is up to its POST code).
        /// </summary>
        private void PciBindButton_Click(object sender, RoutedEventArgs e)
        {
            if (pendingPci == null || bios == null || !pendingPci.Info.IsPci) return;
            try
            {
                var targets = new List<Tuple<string, ushort, ushort, BiosModule>>();
                foreach (var m in bios.AllModules.Where(IsPciRomModule))
                {
                    var info = bios.GetOptionRomInfo(m);
                    var binding = m.PciBinding(info);
                    if (!binding.HasValue) continue;
                    ushort vendor = (ushort)binding.Value;
                    ushort device = (ushort)(binding.Value >> 16);
                    targets.Add(Tuple.Create(string.Format("Replace {0}: {1:X4}:{2:X4} {3}", m.Name, vendor, device, info?.Title ?? ""), vendor, device, m));
                }
                foreach (var d in Nforce2Devices)
                {
                    if (targets.Any(t => t.Item2 == 0x10DE && t.Item3 == d.Key)) continue;
                    targets.Add(Tuple.Create(string.Format("Add for the {0} (10DE:{1:X4}), experimental", d.Value, d.Key), (ushort)0x10DE, d.Key, (BiosModule)null));
                }
                var choice = new PickDialog.Choice { Label = "Device", Selected = 0 };
                for (int k = 0; k < targets.Count; k++) choice.Items.Add(new KeyValuePair<int, string>(k, targets[k].Item1));
                var dlg = new PickDialog("Put " + pendingPci.Name + " on a device",
                    "The ROM gets the device's vendor/device id (PCIR) and a fixed checksum. Replacing the LAN boot ROM keeps its setup switch (Onboard LAN Boot ROM, with LAN enabled) for the new ROM; " +
                    "you can rename that item in the Setup editor (F2). Adding a ROM for a device without one keeps the LAN boot ROM, but whether the BIOS runs it depends on its POST code: test it before relying on it.",
                    new[] { choice }, "Put on device") { Owner = this };
                if (dlg.ShowDialog() != true || dlg.Result == null) return;
                var target = targets[dlg.Result[0]];
                byte[] data = OptionRom.WithIds(pendingPci.Data, target.Item2, target.Item3);
                var newInfo = OptionRom.Parse(data);
                if (target.Item4 != null)
                {
                    string oldName = target.Item4.Name;
                    bios.ReplaceModule(target.Item4, data, pendingPci.Name);
                    Log(string.Format("PCI ROM {0} replaced with {1}, ids set to {2:X4}:{3:X4}", oldName, pendingPci.Name, target.Item2, target.Item3));
                }
                else
                {
                    var m = bios.AddPciRom(data, pendingPci.Name, newInfo);
                    Log(string.Format("PCI ROM {0} added as {1} for {2:X4}:{3:X4} (experimental)", pendingPci.Name, m.TypeName, target.Item2, target.Item3));
                }
                pendingPci = null;
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Put ROM on device", ex);
            }
        }

        private void PciRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            var row = PciGrid.SelectedItem as ModuleRow;
            if (row != null) RemoveModule(row.Module);
        }

        #endregion

        #region CMOS map tab

        /// <summary>Adds the bit 7..0 columns after the CMOS index column.</summary>
        private void AddCmosBitColumns()
        {
            for (int k = 0; k < 8; k++)
            {
                string path = "Bits[" + k + "]";
                var border = new FrameworkElementFactory(typeof(Border), "Chip");
                // one chip per bit: token fill + outline + letter (S/E/M/R), so the state is never colour alone
                border.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(path + ".Tip"));
                border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
                border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
                border.SetValue(Border.MarginProperty, new Thickness(2, 3, 2, 3));
                border.SetValue(Border.MinHeightProperty, 18.0);

                var text = new FrameworkElementFactory(typeof(TextBlock), "Letter");
                text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(path + ".Text"));
                text.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                text.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
                text.SetValue(TextBlock.FontSizeProperty, 10.0);
                text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
                text.SetValue(TextBlock.FontFamilyProperty, FindResource("MonoFont"));
                border.AppendChild(text);

                // the chip's colours are theme resources, so a theme switch recolours the map that is already filled
                var chip = new DataTemplate { VisualTree = border };
                foreach (string token in new[] { "BitFree", "BitNative", "BitExt", "BitShared", "BitReserved" })
                {
                    var paint = new DataTrigger { Binding = new System.Windows.Data.Binding(path + ".Token"), Value = token };
                    paint.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(token + "BgBrush"), "Chip"));
                    paint.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(token + "BorderBrush"), "Chip"));
                    paint.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                        new DynamicResourceExtension(token + (token == "BitFree" ? "BorderBrush" : "TextBrush")), "Letter"));
                    chip.Triggers.Add(paint);
                }

                var cellStyle = new Style(typeof(DataGridCell), (Style)FindResource(typeof(DataGridCell)));
                cellStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
                var headStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), (Style)FindResource(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader)));
                headStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0, 7, 0, 7)));
                headStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
                CmosGrid.Columns.Insert(1 + k, new DataGridTemplateColumn
                {
                    Header = (7 - k).ToString(),
                    Width = 26,
                    CanUserResize = false,
                    CellStyle = cellStyle,
                    HeaderStyle = headStyle,
                    CellTemplate = chip,
                });
            }
        }

        private void RefreshCmosMap()
        {
            setup = null;
            cmosRows = new List<CmosRow>();
            CmosExportButton.IsEnabled = false;
            SetupEditButton.IsEnabled = false;
            SetupMoveButton.IsEnabled = false;
            SetupRemoveButton.IsEnabled = false;
            SetupOptionsButton.IsEnabled = false;
            SetupDefaultsButton.IsEnabled = false;
            SetupScreenButton.IsEnabled = false;
            TweaksScreenButton.IsEnabled = false;
            SetupPreviewButton.IsEnabled = false;

            cmosMap = null;
            var ami = bios as AmiBios;
            bool known = ami != null || bios is AwardBios;
            // the button bar and the legend entries that only Award images can use
            SetupItemBar.Visibility = CmosExtensionKey.Visibility = ami == null ? Visibility.Visible : Visibility.Collapsed;
            SetupOffsetColumn.Header = ami == null ? "F000" : "Offset";
            SetupPageColumn.Width = ami == null ? 82 : 170; // page numbers, or page titles
            if (!known)
            {
                CmosSummaryText.Text = "Load a BIOS to see its CMOS map.";
                CmosGrid.ItemsSource = null;
                SetupItemGrid.ItemsSource = null;
                return;
            }

            try
            {
                if (ami != null)
                {
                    cmosMap = AmiSetup.Load(ami);
                    ShowCmosMap();
                    SetupPreviewButton.IsEnabled = ((AmiSetup)cmosMap).Tabs.Count > 0;
                    return;
                }

                var award = (AwardBios)bios;
                var system = award.SystemModule;
                if (system == null) throw new InvalidOperationException("No system BIOS module (5000h).");

                var langModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x4029)
                                 ?? award.Modules.FirstOrDefault(m => m.Name.EndsWith("_CODE.BIN", StringComparison.OrdinalIgnoreCase));
                byte[] lang = null;
                if (langModule != null)
                {
                    try { lang = langModule.GetData(); }
                    catch { lang = null; }
                }

                setup = AwardSetup.ParseCmos(system.GetData(), lang, TweaksMenu.PageModuleOf(award));
            }
            catch (Exception ex)
            {
                cmosMap = null;
                CmosSummaryText.Text = "Setup items not found: " + ex.Message;
                CmosGrid.ItemsSource = null;
                SetupItemGrid.ItemsSource = null;
                return;
            }

            cmosMap = setup;
            ShowCmosMap();
            SetupScreenButton.IsEnabled = setup.HasStrings;
            TweaksScreenButton.IsEnabled = setup.HasStrings;
            SetupPreviewButton.IsEnabled = setup.HasStrings;
        }

        /// <summary>Fills the map rows, summary and item list from cmosMap.</summary>
        private void ShowCmosMap()
        {
            for (int i = 0; i < cmosMap.MapSize; i++)
            {
                var bits = new CmosBitCell[8];
                for (int k = 0; k < 8; k++) bits[k] = CmosBitCell.From(i, 7 - k, cmosMap.Bits[i, 7 - k]);
                byte free = cmosMap.MaskOf(i, CmosBitState.Free);
                cmosRows.Add(new CmosRow
                {
                    Index = i,
                    Bits = bits,
                    UsedText = cmosMap.UsedMask(i).ToString("X2"),
                    FreeText = free.ToString("X2"),
                    HasFree = free != 0,
                    Description = cmosMap.Describe(i),
                });
            }

            int freeBits = cmosMap.CountBits(CmosBitState.Free);
            int freeBytes = cmosRows.Count(r => cmosMap.MaskOf(r.Index, CmosBitState.Free) == 0xFF);
            int cmosItems = cmosMap.MapItems.Count(it => it.UsesCmos);
            int shared = cmosMap.CountBits(CmosBitState.Shared);
            var ami = cmosMap as AmiSetup;
            string source = ami != null ? string.Format("{0} pages", ami.Pages.Count)
                : string.Format("range table at F000:{0:X4}{1}", setup.RangeTableOffset, setup.HasStrings ? "" : ", no language module (names are string ids)");
            CmosSummaryText.Text = string.Format(
                "{0} setup items ({1} stored in CMOS), {2}. Free: {3} bits, {4} whole bytes. Setup items use {5} bits{6}.",
                cmosMap.MapItems.Count(), cmosItems, source, freeBits, freeBytes, cmosMap.CountBits(CmosBitState.Setup) + shared,
                shared > 0 ? string.Format(", {0} of them shared by more than one item", shared) : "");

            if (ami == null && setup.ExtensionItems.Count > 0)
                CmosSummaryText.Text += " Includes " + setup.ExtensionItems.Count + " extension settings.";
            if (cmosMap.MapSize > AwardSetup.CmosSize)
                CmosSummaryText.Text += " Upper-bank free bits are candidates. Firmware may use them outside Setup.";
            CmosExportButton.IsEnabled = true;
            ApplyCmosFilter();
        }

        private void ApplyCmosFilter()
        {
            if (cmosMap == null) return;
            bool freeOnly = CmosFreeOnly.IsChecked == true;
            CmosGrid.ItemsSource = freeOnly ? cmosRows.Where(r => r.HasFree).ToList() : cmosRows;
            RefreshSetupItems();
        }

        private void RefreshSetupItems()
        {
            if (cmosMap == null)
            {
                SetupItemGrid.ItemsSource = null;
                return;
            }

            var row = CmosGrid.SelectedItem as CmosRow;
            IEnumerable<SetupItem> items;
            if (CmosAllItems.IsChecked == true || row == null)
                items = CmosAllItems.IsChecked == true ? cmosMap.MapItems : cmosMap.MapItems.Where(it => it.UsesCmos);
            else
                items = cmosMap.ItemsAt(row.Index);

            SetupItemGrid.ItemsSource = items.Select(it => new SetupItemRow { Item = it }).ToList();
        }

        private void CmosFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyCmosFilter();
        }

        private void CmosGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshSetupItems();
        }

        private void CmosExportButton_Click(object sender, RoutedEventArgs e)
        {
            if (cmosMap == null) return;
            string path = ChooseSaveFile("Export CMOS map", "Text files (*.txt)|*.txt|All files (*.*)|*.*",
                Path.GetFileNameWithoutExtension(biosPath) + "_cmos_map.txt");
            if (path == null) return;

            try
            {
                File.WriteAllText(path, cmosMap.ExportText());
                Log("CMOS map exported to " + path);
            }
            catch (Exception ex)
            {
                ShowError("Export CMOS map", ex);
            }
        }

        #endregion

        #region Setup texts and setup screen

        private void SetupItemGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SetupEditButton.IsEnabled = setup != null && setup.HasStrings && SetupItemGrid.SelectedItem is SetupItemRow row && !row.Item.IsExtension;
            SetupMoveButton.IsEnabled = SetupEditButton.IsEnabled;
            SetupRemoveButton.IsEnabled = SetupEditButton.IsEnabled;
            SetupOptionsButton.IsEnabled = SetupEditButton.IsEnabled && ((SetupItemRow)SetupItemGrid.SelectedItem).Item.OptionWord != 0;
            SetupDefaultsButton.IsEnabled = SetupEditButton.IsEnabled && ((SetupItemRow)SetupItemGrid.SelectedItem).Item.UsesCmos;
        }

        private void SetupItemGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var row = SetupItemGrid.SelectedItem as SetupItemRow;
            if (row != null && !row.Item.IsExtension && setup != null && setup.HasStrings) EditSetupText(row.Item.Offset, this);
        }

        private void SetupEditButton_Click(object sender, RoutedEventArgs e)
        {
            var row = SetupItemGrid.SelectedItem as SetupItemRow;
            if (row != null) EditSetupText(row.Item.Offset, this);
        }

        /// <summary>Edits the label, help and option texts of any setup item. True when the image changed.</summary>
        private bool EditSetupText(int offset, Window owner)
        {
            var award = bios as AwardBios;
            if (award == null) return false;
            try
            {
                var sysModule = award.SystemModule;
                var langModule = LanguageModule(award);
                if (sysModule == null || langModule == null) throw new InvalidOperationException("No system BIOS or _EN_CODE.BIN module.");
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var text = TweaksMenu.ReadItemText(sys, lang, offset);

                string where = "";
                var st = TweaksMenu.Detect(sys, lang);
                var item = AwardSetup.Parse(sys, lang).Items.FirstOrDefault(i => i.Offset == offset);
                if (item != null)
                {
                    var page = st.Pages.FirstOrDefault(p => p.Id == item.Page);
                    where = page != null ? ", on " + page.Title : item.Page == 0 ? ", not shown on a page" : ", page " + item.Page;
                }
                if (item != null && st.IsSetting(item, true))
                    where += " (Setup Tweaks setting: that tab edits these too)";

                var dlg = new ItemTextDialog(text, where) { Owner = owner };
                if (dlg.ShowDialog() != true) return false;

                var log = TweaksMenu.SetItemText(sys, ref lang, offset, dlg.NameText, dlg.HelpText, dlg.OptionTexts);
                if (log.Count == 0) return false;
                bios.ReplaceModule(sysModule, sys, null);
                bios.ReplaceModule(langModule, lang, null);
                Log(string.Format("Setup item F000:{0:X4}: {1}", offset, string.Join("; ", log)));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Edit setup item", ex);
                return false;
            }
        }

        /// <summary>Modules of the loaded Award image for setup edits: system BIOS, language, awardext (may be null).</summary>
        private bool SetupModules(out AwardModule sysModule, out AwardModule langModule, out byte[] ext)
        {
            sysModule = null;
            langModule = null;
            ext = null;
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return false;
            sysModule = award.SystemModule;
            langModule = LanguageModule(award);
            ext = SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
            return langModule != null;
        }

        private static string LinksText(List<string> links)
        {
            return links.Count == 0
                ? "No code link found (no record reference, list entry or shared CMOS bits)."
                : "Links found:" + Environment.NewLine + string.Join(Environment.NewLine, links.Select(l => "- " + l));
        }

        /// <summary>Moves any setup item to another page or hides it (page 0). True when the image changed.</summary>
        private bool MoveSetupItem(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var screen = SetupScreen.Load(sys, lang, ext);
                var item = screen.Items.First(i => i.Offset == offset);
                var st = TweaksMenu.Detect(sys, lang);
                var choice = new PickDialog.Choice { Label = "Move to", Selected = -1 };
                var linked = screen.Links.Where(k => k.Parent == offset || k.Children.Contains(offset)).ToList();
                string linkNote = linked.Count == 0 ? "" : Environment.NewLine + Environment.NewLine +
                    "Parent/child link: " + string.Join("; ", linked.Select(k => k.Parent == offset ? "parent of " + k.Children.Count + " item(s)" : screen.LinkText(k))) +
                    ". Links go by record, so they move with it, but the BIOS greys a child where it is drawn: keep parent and children on one page (move the others too, or drop the link with Depends on... first).";
                var setupItem = AwardSetup.Parse(sys, lang).Items.First(i => i.Offset == offset);
                bool requiresCustom = st.RequiresCustomPage(setupItem);
                var pages = screen.Pages().ToList();
                foreach (var c in st.CustomPages)
                    if (!pages.Any(p => p.Key == c.Page)) pages.Add(new KeyValuePair<int, string>(c.Page, c.Label));
                foreach (var p in pages)
                {
                    if (p.Key == item.Page || p.Key == 0) continue;
                    if (screen.IsMenu(p.Key) && !item.IsEntry) continue;
                    bool custom = st.CustomPages.Any(c => c.Page == p.Key);
                    if (requiresCustom && !custom) continue;
                    choice.Items.Add(new KeyValuePair<int, string>(p.Key, string.Format("{0} (page {1}{2})", SetupText.FromBios(p.Value), p.Key, custom ? ", custom" : "")));
                }
                if (item.Page != 0 && !requiresCustom) choice.Items.Add(new KeyValuePair<int, string>(0, "Hidden (on no page)"));
                if (choice.Items.Count == 0) throw new InvalidOperationException("There is no other page this item can go to.");
                string msg = string.Format("'{0}' (F000:{1:X4}) on {2}. The record stays where it is; only its page and row bits change, so code that " +
                    "points to it keeps working. It goes to the end of the page (Move up/down in the setup screen to place it). Hidden keeps the " +
                    "record, its CMOS value and defaults; the page list shows hidden items, and they can be moved back.{3}{3}{4}",
                    SetupText.FromBios(item.Name), offset, SetupText.FromBios(screen.Title(item.Page)), Environment.NewLine, LinksText(TweaksMenu.ItemLinks(sys, ext, offset))) + linkNote;
                var dlg = new PickDialog("Move setup item", msg, new[] { choice }, "Move") { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) return false;
                TweaksMenu.MoveToPage(sys, lang, offset, dlg.Result[0]);
                LogLines(TweaksMenu.EnsureNotEmpty(sys, ref lang, item.Page));
                bios.ReplaceModule(sysModule, sys, null);
                if (!lang.SequenceEqual(langModule.GetData())) bios.ReplaceModule(langModule, lang, null);
                Log(string.Format("Setup item F000:{0:X4} '{1}' moved to {2}", offset, item.Name, dlg.Result[0] == 0 ? "hidden" : "page " + dlg.Result[0]));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Move setup item", ex);
                return false;
            }
        }

        /// <summary>
        /// Moves several setup items (marked in the setup screen) to one page, or hides them, in their screen order. All
        /// or nothing: when one of them can't go there, nothing changes.
        /// </summary>
        private bool MoveSetupItems(IList<int> offsets, Window owner)
        {
            if (offsets == null || offsets.Count == 0) return false;
            if (offsets.Count == 1) return MoveSetupItem(offsets[0], owner);
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var screen = SetupScreen.Load(sys, lang, ext);
                var st = TweaksMenu.Detect(sys, lang);
                var parsed = AwardSetup.Parse(sys, lang).Items;
                var items = offsets.Distinct().Select(o => screen.Items.First(i => i.Offset == o))
                                   .OrderBy(i => i.Page == 0 ? int.MaxValue : i.Page).ThenBy(i => i.Row).ToList();
                bool requiresCustom = items.Any(i => st.RequiresCustomPage(parsed.First(x => x.Offset == i.Offset)));
                bool allEntries = items.All(i => i.IsEntry);
                var pages = screen.Pages().ToList();
                foreach (var c in st.CustomPages)
                    if (!pages.Any(p => p.Key == c.Page)) pages.Add(new KeyValuePair<int, string>(c.Page, c.Label));
                var choice = new PickDialog.Choice { Label = "Move to", Selected = -1 };
                foreach (var p in pages)
                {
                    if (p.Key == 0) continue;
                    if (screen.IsMenu(p.Key) && !allEntries) continue;
                    bool custom = st.CustomPages.Any(c => c.Page == p.Key);
                    if (requiresCustom && !custom) continue;
                    if (items.All(i => i.Page == p.Key)) continue;
                    choice.Items.Add(new KeyValuePair<int, string>(p.Key, string.Format("{0} (page {1}{2})", SetupText.FromBios(p.Value), p.Key, custom ? ", custom" : "")));
                }
                if (!requiresCustom) choice.Items.Add(new KeyValuePair<int, string>(0, "Hidden (on no page)"));
                if (choice.Items.Count == 0) throw new InvalidOperationException("There is no page all of these items can go to.");

                var moving = new HashSet<int>(items.Select(i => i.Offset));
                var split = screen.Links.Where(k => moving.Contains(k.Parent) != k.Children.Any(moving.Contains) ||
                                                    (moving.Contains(k.Parent) && k.Children.Any(c => !moving.Contains(c) && screen.Items.Any(i => i.Offset == c && i.Page != 0)))).ToList();
                string linkNote = split.Count == 0 ? "" : Environment.NewLine + Environment.NewLine + "Parent/child links that this would split: " +
                    string.Join("; ", split.Select(k => screen.LinkText(k))) + ". The BIOS greys a child where it is drawn: mark the parent and all its children together.";
                string list = string.Join(Environment.NewLine, items.Take(12).Select(i => string.Format("  {0} (F000:{1:X4}, {2})",
                    SetupText.FromBios(i.Name ?? "").Trim(), i.Offset, i.Page == 0 ? "hidden" : "page " + i.Page)));
                if (items.Count > 12) list += Environment.NewLine + "  ... and " + (items.Count - 12) + " more";
                string msg = string.Format("Move {0} marked items to one page, in their screen order, after its last line. The records stay where they are; " +
                    "only their page and row bits change, so code that points to them keeps working. If one of them can't go there, none is moved." +
                    "{1}{1}{2}{3}{1}{1}To put them on a new page, add it first (right-click a page in the Setup editor > Add page here).",
                    items.Count, Environment.NewLine, list, linkNote);
                var dlg = new PickDialog("Move setup items", msg, new[] { choice }, "Move") { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) return false;
                int target = dlg.Result[0];
                var work = (byte[])sys.Clone();
                foreach (var it in items)
                {
                    try { TweaksMenu.MoveToPage(work, lang, it.Offset, target); }
                    catch (Exception ex) { throw new InvalidOperationException(string.Format("'{0}' (F000:{1:X4}): {2} Nothing was moved.", SetupText.FromBios(it.Name ?? "").Trim(), it.Offset, ex.Message), ex); }
                }
                LogLines(TweaksMenu.EnsureEditedPages(work, ref lang, items.Select(i => i.Page)));
                bios.ReplaceModule(sysModule, work, null);
                if (!lang.SequenceEqual(langModule.GetData())) bios.ReplaceModule(langModule, lang, null);
                Log(string.Format("{0} setup items moved to {1}: {2}", items.Count, target == 0 ? "hidden" : "page " + target,
                    string.Join(", ", items.Select(i => string.Format("F000:{0:X4}", i.Offset)))));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Move setup items", ex);
                return false;
            }
        }

        /// <summary>Hides a setup item (page 0) after showing its code links.</summary>
        private bool HideSetupItem(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var item = AwardSetup.Parse(sys, lang).Items.First(i => i.Offset == offset);
                if (item.Page == 0) return false;
                string msg = string.Format("Hide '{0}' (F000:{1:X4})? Its record stays: the BIOS keeps using its CMOS value and loads its defaults, and code " +
                    "linked to it keeps working; it is only not shown. Hidden items are listed in the setup screen's page list and can be moved back.{2}{2}{3}",
                    item.Name, offset, Environment.NewLine, LinksText(TweaksMenu.ItemLinks(sys, ext, offset)));
                if (!Dialogs.Confirm(owner ?? this, "Hide setup item", msg, "Hide", "Cancel")) return false;
                TweaksMenu.MoveToPage(sys, lang, offset, 0);
                LogLines(TweaksMenu.EnsureNotEmpty(sys, ref lang, item.Page));
                bios.ReplaceModule(sysModule, sys, null);
                if (!lang.SequenceEqual(langModule.GetData())) bios.ReplaceModule(langModule, lang, null);
                Log(string.Format("Setup item F000:{0:X4} '{1}' hidden", offset, item.Name));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Hide setup item", ex);
                return false;
            }
        }

        /// <summary>Edits the fail-safe and optimized defaults of a setup item.</summary>
        private bool EditSetupDefaults(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var screen = SetupScreen.Load(sys, lang);
                var item = screen.Items.First(i => i.Offset == offset);
                var defs = TweaksMenu.ReadDefaults(sys, offset);
                if (defs[1] == null || item.NameIsCode) throw new InvalidOperationException("'" + item.Name + "' has no CMOS value with defaults (menu entry, information line, date or time).");
                var values = screen.Choices(item);
                if (values.Count == 0 || values.Count > 4096) throw new InvalidOperationException("The item's range is too large to list.");
                Func<int, PickDialog.Choice> make = sel =>
                {
                    var c = new PickDialog.Choice { Selected = sel };
                    foreach (var v in values)
                        c.Items.Add(new KeyValuePair<int, string>(v, item.Options.Count > 0 ? SetupText.FromBios(item.Options[v - item.Min]).TrimEnd() : v.ToString()));
                    return c;
                };
                var fs = make(defs[0] ?? defs[1].Value);
                fs.Label = "Fail-safe";
                var opt = make(defs[1].Value);
                opt.Label = "Optimized";
                string msg = string.Format("Defaults of '{0}' (F000:{1:X4}). The BIOS writes them to CMOS on Load Fail-Safe / Load Optimized Defaults and " +
                    "when CMOS is cleared or its checksum is bad; the value saved in CMOS now does not change. Fail-safe is record word +13h, " +
                    "optimized +15h.", SetupText.FromBios(item.Name), offset);
                var dlg = new PickDialog("Item defaults", msg, new[] { fs, opt }, "Set") { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) return false;
                var log = TweaksMenu.SetDefaults(sys, lang, offset, dlg.Result[0], dlg.Result[1]);
                if (log.Count == 0) return false;
                bios.ReplaceModule(sysModule, sys, null);
                Log(string.Join("; ", log));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Item defaults", ex);
                return false;
            }
        }

        /// <summary>
        /// Clears an eligible fixed slot or compacts an editable range. Protected items stay unchanged.
        /// </summary>
        private bool RemoveSetupItem(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            var award = (AwardBios)bios;
            var undo = award.SaveEditState();
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var item = AwardSetup.Parse(sys, lang).Items.First(i => i.Offset == offset);
                string why = TweaksMenu.CanRemove(sys, lang, ext, offset);
                if (why != null)
                {
                    if (TweaksMenu.Detect(sys,lang).ExtensionOffset==offset)
                        return ExtensionAction(owner ?? this,LoadSetupScreen().Items.Single(x=>x.Offset==offset),null,"RemovePage");
                    Dialogs.Show(owner ?? this, TweaksMenu.IsEmptySlot(TweaksMenu.Detect(sys, lang), offset) ? why :
                        string.Format("Cannot remove {0} (F000:{1:X4}). {2}\n\nUse Hide to keep the record and its firmware links intact.",item.Name,offset,why),
                        "Remove setup item",MessageBoxButton.OK,MessageBoxImage.Information);
                    return false;
                }

                var hook = award.CommandRateHookInfo;
                if (hook.State == CommandRateHook.HookState.Applied && hook.CmosIndex == item.CmosIndex && (hook.CmosBit & item.CmosMask) != 0)
                    throw new InvalidOperationException("The Command Rate boot hook reads this item's CMOS bit. Remove the hook first (BIOS patches tab).");

                // option ROM entries on its bits that no other item will use
                var rom = ReadTableRom();
                var others = AwardSetup.Parse(sys, lang).Items.Where(i => i.Offset != offset && i.UsesCmos).ToList();
                var drop = rom == null || !item.UsesCmos ? new List<NftField>() : rom.Fields.Where(f =>
                    item.CmosBytes().Any(c => c.Key == f.CmosIndex && (c.Value & f.CmosMask) != 0) &&
                    !others.Any(o => o.CmosBytes().Any(c => c.Key == f.CmosIndex && (c.Value & f.CmosMask) != 0))).ToList();

                var state = TweaksMenu.Detect(sys,lang);
                var lines = new List<string>
                {
                    string.Format("Remove '{0}' (F000:{1:X4})?", item.Name, offset),
                    state.Reused.ContainsKey(offset) ? "Restore the original blank slot." :
                        !state.Relocated || offset < state.RangeStart || offset >= state.RangeEnd ?
                        "Clear this record in place for reuse through Make Room. Neighboring records keep their addresses." :
                        "Shrink the relocated range by one record.",
                    "Existing label text stays in the image.",
                    "Other firmware or option ROMs may still use the CMOS bits. Keep a backup before testing."
                };
                if (drop.Count>0) lines.Add("Remove matching register writes from the recognized option ROM.");
                if (!Confirm(string.Join(Environment.NewLine, lines), "Remove setup item")) return false;

                TweaksMenu.RemoveItem(sys, lang, ext, offset);
                byte[] dropRom = null;
                if (drop.Count > 0)
                {
                    foreach (var f in drop) rom.RemoveField(f.CmosIndex, f.CmosMask);
                    dropRom = BuildRom(rom);
                }
                LogLines(TweaksMenu.EnsureNotEmpty(sys, ref lang, item.Page));
                SyncSetup(rom, sys, ref lang);
                bios.ReplaceModule(sysModule, sys, null);
                if (!lang.SequenceEqual(langModule.GetData())) bios.ReplaceModule(langModule, lang, null);
                if (dropRom != null) bios.InsertLegacyRom(dropRom, bios.FindLegacyRomModule().Name);
                Log(string.Format("Setup item F000:{0:X4} '{1}' removed{2}", offset, item.Name, drop.Count > 0 ? string.Format(", {0} option ROM entr{1} dropped", drop.Count, drop.Count == 1 ? "y" : "ies") : ""));
                undo = null;
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                UndoEdit(undo);
                ShowError("Remove setup item", ex);
                return false;
            }
        }

        /// <summary>An item's label for a list in a message; an empty one is named by its address.</summary>
        private static string ItemTitle(SetupItem item)
        {
            string name = SetupText.FromBios(item.Name ?? "").Trim();
            return name.Length > 0 ? name : string.Format("(empty line F000:{0:X4})", item.Offset);
        }

        /// <summary>
        /// Remove eligible items after one confirmation and report any protected records.
        /// </summary>
        private bool RemoveSetupItems(IList<int> offsets)
        {
            if (offsets.Count == 1) return RemoveSetupItem(offsets[0], this);
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            var award = (AwardBios)bios;
            var undo = award.SaveEditState();
            try
            {
                byte[] sys = (byte[])sysModule.GetData().Clone(), lang = langModule.GetData();
                var before = AwardSetup.Parse(sys, lang).Items;
                var items = before.Where(i => offsets.Contains(i.Offset)).OrderByDescending(i => i.Offset).ToList();
                if (items.Count == 0) return false;

                var hook = award.CommandRateHookInfo;
                if (hook.State == CommandRateHook.HookState.Applied)
                {
                    var cr = items.FirstOrDefault(i => i.CmosIndex == hook.CmosIndex && (hook.CmosBit & i.CmosMask) != 0);
                    if (cr != null) throw new InvalidOperationException("The Command Rate boot hook reads the CMOS bit of '" + SetupText.FromBios(cr.Name ?? "").Trim() + "'. Remove the hook first (BIOS patches tab), or leave that item out.");
                }

                // highest offset first: a removal moves only the records after it
                var removed = new List<SetupItem>();
                var kept = new List<string>();
                var menu = TweaksMenu.Detect(sys, lang);
                foreach (var it in items)
                {
                    string why = TweaksMenu.CanRemove(sys, lang, ext, it.Offset);
                    if (why == null) { TweaksMenu.RemoveItem(sys, lang, ext, it.Offset); removed.Add(it); }
                    else kept.Add(ItemTitle(it) + ": " + why);
                }
                if (removed.Count == 0 && items.All(i => TweaksMenu.IsEmptySlot(menu, i.Offset)))
                {
                    Dialogs.Show(this, (menu.Available.Count > 0
                        ? "These " + items.Count + " lines are free slots of the BIOS. They are already empty, so there is nothing to remove. New settings on any page use them first."
                        : "These " + items.Count + " lines are hidden empty lines of the BIOS, not settings. There is nothing to remove. Make room (BIOS patches page) can use them as slots for new settings."),
                        "Remove setup items", MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
                }
                var rom = ReadTableRom();
                var others = AwardSetup.Parse(sys, lang).Items.Where(i => i.UsesCmos).ToList();
                var drop = rom == null ? new List<NftField>() : rom.Fields.Where(f =>
                    removed.Any(r => r.UsesCmos && r.CmosBytes().Any(c => c.Key == f.CmosIndex && (c.Value & f.CmosMask) != 0)) &&
                    !others.Any(o => o.CmosBytes().Any(c => c.Key == f.CmosIndex && (c.Value & f.CmosMask) != 0))).ToList();

                Func<SetupItem, string> nm = i => "  " + ItemTitle(i);
                var lines = new List<string>();
                if (removed.Count > 0)
                {
                    lines.Add(string.Format("Remove {0} item{1} and reclaim their slots? Other firmware or option ROMs may still use the CMOS bits. Keep a backup.", removed.Count, removed.Count == 1 ? "" : "s"));
                    lines.AddRange(removed.OrderBy(i => i.Offset).Take(12).Select(nm));
                    if (removed.Count > 12) lines.Add("  ...");
                }
                if (kept.Count > 0)
                {
                    if (lines.Count > 0) lines.Add("");
                    lines.Add("Left unchanged:");
                    lines.AddRange(kept.Take(6).Select(k => "  " + k));
                }
                if (drop.Count > 0)
                {
                    lines.Add("");
                    lines.Add("The option ROM stops programming: " + string.Join(", ", drop.Select(f => string.Format("{0:X2}h/{1:X2}h", f.CmosIndex, f.CmosMask))) + ".");
                }
                if (removed.Count > 0)
                {
                    lines.Add("");
                    lines.Add("Not tested on a board.");
                }
                else
                {
                    Dialogs.Show(this, string.Join(Environment.NewLine, lines), "Remove setup items", MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
                }
                if (!Confirm(string.Join(Environment.NewLine, lines), "Remove setup items")) return false;

                byte[] dropRom = null;
                if (drop.Count > 0)
                {
                    foreach (var f in drop) rom.RemoveField(f.CmosIndex, f.CmosMask);
                    dropRom = BuildRom(rom);
                }
                LogLines(TweaksMenu.EnsureEditedPages(sys, ref lang, removed.Select(i => i.Page)));
                SyncSetup(rom, sys, ref lang);
                int freedText = TweaksMenu.CompactStrings(sys, ref lang, ext);
                if (freedText > 0) Log(string.Format("Freed {0} bytes of unused texts in _EN_CODE.BIN", freedText));
                bios.ReplaceModule(sysModule, sys, null);
                if (!lang.SequenceEqual(langModule.GetData())) bios.ReplaceModule(langModule, lang, null);
                if (dropRom != null) bios.InsertLegacyRom(dropRom, bios.FindLegacyRomModule().Name);
                foreach (var it in removed) Log(string.Format("Setup item F000:{0:X4} '{1}' removed", it.Offset, it.Name));
                if (drop.Count > 0) Log(string.Format("{0} option ROM entr{1} dropped", drop.Count, drop.Count == 1 ? "y" : "ies"));
                undo = null;
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                UndoEdit(undo);
                ShowError("Remove setup items", ex);
                return false;
            }
        }

        /// <summary>Shows or hides option values of a setup item.</summary>
        private bool EditOptionsShown(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var text = TweaksMenu.ReadItemText(sys, lang, offset);
                if (!text.HasOptions) throw new InvalidOperationException("'" + text.Name + "' has no option list (it shows a number, a field drawn by code or a menu entry).");
                var defs = TweaksMenu.ReadDefaults(sys, offset);
                int min = AwardSetup.Parse(sys, lang).Items.First(i => i.Offset == offset).Min;
                Func<int?, string> name = v => v.HasValue && v.Value - min >= 0 && v.Value - min < text.Options.Count ? text.Options[v.Value - min] : "-";
                string note = defs[1].HasValue ? string.Format("Defaults (cannot be hidden): fail-safe {0}, optimized {1}. Some lists (CPU speeds) are also shown or hidden by BIOS code at run time.", name(defs[0]), name(defs[1])) : "";
                var dlg = new OptionsShownDialog(text, note) { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) return false;
                var log = TweaksMenu.SetOptionsHidden(sys, ref lang, offset, dlg.Hidden);
                if (log.Count == 0) return false;
                bios.ReplaceModule(sysModule, sys, null);
                bios.ReplaceModule(langModule, lang, null);
                Log(string.Format("Setup item F000:{0:X4} '{1}': {2}", offset, text.Name, string.Join(", ", log)));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Options shown", ex);
                return false;
            }
        }

        /// <summary>Toggles the blank line above a setup item.</summary>
        private bool ToggleBlankLine(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData();
                bool on = !TweaksMenu.GetBlankLineAbove(sys, offset);
                TweaksMenu.SetBlankLineAbove(sys, SafeData(langModule), offset, on);
                bios.ReplaceModule(sysModule, sys, null);
                Log(string.Format("Setup item F000:{0:X4}: blank line above {1}", offset, on ? "added" : "removed"));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Blank line", ex);
                return false;
            }
        }

        /// <summary>Adds a heading/label line (or an empty line) below the given line of a page.</summary>
        private bool AddSetupLabel(int page, int afterOffset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var st = TweaksMenu.Detect(sys, lang);
                if (!st.Relocated) throw new InvalidOperationException("Label lines go into the relocated item range: use Make room on the BIOS patches tab first (or add a page in the Setup editor).");
                var gap = new PickDialog.Choice { Label = "Blank line above", Selected = 0 };
                gap.Items.Add(new KeyValuePair<int, string>(0, "No"));
                gap.Items.Add(new KeyValuePair<int, string>(1, "Yes"));
                var dlg = new PickDialog("Add label line",
                    "A text line with no value, for headings such as '--- DRAM timings ---' (as stock lines like 'CPU Name Is' or AN7's 'Press F8 to OC on the Fly'). " +
                    "Leave the text empty for an empty line. It goes below the selected line; move it with Ctrl+Up/Down, edit it with F2, remove it with Shift+Del. " +
                    "Room for " + st.FreeRecords + " more records.",
                    new[] { gap }, "Add", "Text", "", 50) { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) return false;
                var order = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
                int index = afterOffset >= 0 && order.Contains(afterOffset) ? order.IndexOf(afterOffset) + 1 : -1;
                int at = TweaksMenu.AddLabelLine(sys, ref lang, page, dlg.TextResult, index, dlg.Result[0] == 1);
                bios.ReplaceModule(sysModule, sys, null);
                bios.ReplaceModule(langModule, lang, null);
                Log(string.Format("Setup: label line '{0}' added on page {1} (F000:{2:X4})", (dlg.TextResult ?? "").Trim(), page, at));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Add label line", ex);
                return false;
            }
        }

        /// <summary>Status (normal / show-only / hidden) and kind (option list / typed number) of an item.</summary>
        /// <summary>Adds or removes the sub-item mark in front of an item's label.</summary>
        private bool ToggleSubItem(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                bool on = !TweaksMenu.IsSubItem(sys, lang, offset);
                var log = TweaksMenu.SetSubItem(sys, ref lang, offset, on);
                if (log.Count == 0) return false;
                bios.ReplaceModule(sysModule, sys, null);
                bios.ReplaceModule(langModule, lang, null);
                foreach (var l in log) Log(string.Format("Setup item F000:{0:X4}: {1}", offset, l));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Sub-item mark", ex);
                return false;
            }
        }

        /// <summary>
        /// Makes an item depend on another item of its page (greyed unless / when the parent has a value), or independent
        /// again, through the setup engine's own grey-out routine (LiveValues links).
        /// </summary>
        private bool EditDependsOn(int offset, Window owner)
        {
            return EditDependsOnMany(new[] { offset }, owner);
        }

        /// <summary>
        /// Makes one or more items of a page depend on (be greyed by) the same parent, value and rule, or independent.
        /// </summary>
        private bool EditDependsOnMany(IList<int> offsets, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                if (ext == null) throw new InvalidOperationException("No AWARDEXT.ROM module: the grey-out routine lives there.");
                var screen = SetupScreen.Load(sys, lang, ext);
                var items = offsets.Distinct().Select(o => screen.Items.First(i => i.Offset == o)).OrderBy(i => i.Row).ToList();
                if (items.Count == 0) return false;
                Func<ScreenItem, string> nm = i => SetupText.FromBios(i.Name ?? "").Trim();
                var item = items[0];
                int offset = item.Offset;
                string name = items.Count == 1 ? nm(item) : string.Format("{0} items", items.Count);
                foreach (var it in items)
                {
                    if (it.Page == 0) throw new InvalidOperationException("'" + nm(it) + "' is hidden; move it to a page first.");
                }
                if (items.Any(i => i.Page != item.Page))
                    throw new InvalidOperationException("The items must be on one page: a dependent item has to stay on its parent's page.");
                var st = TweaksMenu.Detect(sys, lang);
                var mine = new HashSet<int>(items.Select(i => i.Offset));
                var stock = screen.Links.Where(k => k.Stock && k.Children.Any(mine.Contains)).ToList();
                var detach = stock.SelectMany(k => k.Children).Where(mine.Contains).Distinct().ToList();
                if (!st.Relocated && detach.Count == 0) throw new InvalidOperationException("Links go next to the relocated item range: use Make room on the BIOS patches tab first (or add a page in the Setup editor).");
                var info = LiveValues.Detect(sys, lang, ext);
                if (info.Unsupported != null && detach.Count == 0) throw new InvalidOperationException(info.Unsupported);
                var current = info.Links.FirstOrDefault(k => k.Children.Contains(offset));

                // step 1: the parent (an item of the same page with a value, not one of the selection) and the rule
                var parents = screen.Items.Where(i => i.Page == item.Page && !mine.Contains(i.Offset) && !i.IsEntry && !i.NameIsCode && i.Mask != 0 &&
                                                      (i.Flags & 4) == 0 && screen.Choices(i).Count > 0 && screen.Choices(i).Count <= 256)
                                          .OrderBy(i => i.Row).ToList();
                var parentChoice = new PickDialog.Choice { Label = "Depends on", Selected = current != null && !mine.Contains(current.Parent) ? current.Parent : -1 };
                parentChoice.Items.Add(new KeyValuePair<int, string>(-1, "Nothing (always editable)"));
                foreach (var p in parents)
                    parentChoice.Items.Add(new KeyValuePair<int, string>(p.Offset, string.Format("{0} (F000:{1:X4})", nm(p), p.Offset)));
                if (parents.Count == 0 && detach.Count == 0) throw new InvalidOperationException("There is no other setting on this page to depend on.");
                var rule = new PickDialog.Choice { Label = "Rule", Selected = current != null && current.Kind == LinkKind.DisableWhenEqual ? 1 : 0 };
                rule.Items.Add(new KeyValuePair<int, string>(0, "Editable only when the parent is ..."));
                rule.Items.Add(new KeyValuePair<int, string>(1, "Greyed when the parent is ..."));
                string who = items.Count == 1 ? string.Format("'{0}' (F000:{1:X4})", name, offset)
                    : string.Format("{0} items: {1}{2}", items.Count, string.Join(", ", items.Take(8).Select(nm)), items.Count > 8 ? ", ..." : "");
                string msg = who + "\nChoose a parent on the same native page. Greyed items keep their saved choice. Studio skips their linked writes, but stock firmware can still read or overwrite their values.\n\n" +
                    string.Join("\n", items.Take(8).Select(i => {
                        var c = screen.Links.FirstOrDefault(k => k.Children.Contains(i.Offset));
                        return nm(i) + ": " + (c != null ? screen.LinkText(c) : "independent");
                    }));
                if (!st.Relocated) msg += "\n\nChoose Nothing to disconnect only. A new parent requires Make room first.";
                var dlg = new PickDialog("Depends on", msg, new[] { parentChoice, rule }, "Next") { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) return false;
                int parent = dlg.Result[0];
                if (parent >= 0 && !st.Relocated) throw new InvalidOperationException("Use Make room before adding a new dependency. No stock links have changed.");
                var kind = dlg.Result[1] == 1 ? LinkKind.DisableWhenEqual : LinkKind.EnableWhenEqual;

                // step 2: the parent's value
                int value = 0;
                if (parent >= 0)
                {
                    var pi = screen.Items.First(i => i.Offset == parent);
                    var valueChoice = new PickDialog.Choice { Label = "Value", Selected = current != null && current.Parent == parent ? current.Value : screen.Choices(pi).First() };
                    foreach (int v in screen.Choices(pi))
                        valueChoice.Items.Add(new KeyValuePair<int, string>(v, pi.Options.Count > 0 ? SetupText.FromBios(pi.Options[v - pi.Min]).Trim() : v.ToString()));
                    var dlg2 = new PickDialog("Depends on", string.Format("{0} {1} {2} when '{3}' is:", items.Count == 1 ? "'" + name + "'" : name,
                        items.Count == 1 ? "is" : "are", kind == LinkKind.EnableWhenEqual ? "editable only" : "greyed", nm(pi)), new[] { valueChoice }, "Save") { Owner = owner ?? this };
                    if (dlg2.ShowDialog() != true) return false;
                    value = dlg2.Result[0];
                }

                var links = info.Links.Select(k => k.Copy()).ToList();
                foreach (var k in links) k.Children.RemoveAll(c => mine.Contains(c));
                if (parent >= 0)
                {
                    var ancestors = new HashSet<int> { parent };
                    int previousCount;
                    do
                    {
                        previousCount = ancestors.Count;
                        foreach (var k in screen.Links)
                            if (k.Children.Any(ancestors.Contains)) ancestors.Add(k.Parent);
                    } while (ancestors.Count != previousCount);
                    if (ancestors.Overlaps(mine))
                        throw new InvalidOperationException("The chosen parent itself depends on one of the selected items.");
                    var same = links.FirstOrDefault(k => k.Parent == parent && k.Value == value && k.Kind == kind);
                    if (same == null) { same = new ItemLink { Parent = parent, Value = value, Kind = kind }; links.Add(same); }
                    foreach (var it in items) same.Children.Add(it.Offset);
                }
                links = links.Where(k => k.Children.Count > 0).ToList();
                var log = new List<string>();
                if (detach.Count > 0)
                {
                    // Work on GetData's private copy until both operations have succeeded.
                    log.AddRange(LiveValues.DisconnectStock(sys, lang, ext, detach));
                    if (!Dialogs.Confirm(owner ?? this, "Disconnect stock grey-out",
                        "Remove the stock grey-out rule for " + string.Join(", ", items.Where(i => detach.Contains(i.Offset)).Select(nm)) +
                        "?\n\nThis only changes Setup editability. Original presets and initialization still run and can override your choice. For manual memory timings, keep the stock timing mode on Expert or Manual.\n\nRemoving a new dependency later will not restore the stock rule. Keep an original BIOS copy.",
                        "Disconnect", "Cancel")) return false;
                }
                bool changeCustom = parent >= 0 || info.Links.Any(k => k.Children.Any(mine.Contains));
                if (changeCustom) log.AddRange(LiveValues.SetLinks(sys, ref lang, ext, links));
                if (detach.Count > 0)
                {
                    var result = LiveValues.AllLinks(sys, ext);
                    foreach (int child in detach)
                    {
                        var rules = result.Where(k => k.Children.Contains(child)).ToList();
                        if (parent < 0 ? rules.Count != 0 : rules.Count != 1 || rules[0].Stock ||
                            rules[0].Parent != parent || rules[0].Value != value || rules[0].Kind != kind)
                            throw new InvalidOperationException("The new dependency could not be verified. No changes were applied.");
                    }
                }
                bios.ReplaceModule(sysModule, sys, null);
                if (changeCustom) bios.ReplaceModule(langModule, lang, null);
                foreach (var it in items)
                    Log(string.Format("Setup item F000:{0:X4} '{1}': {2}", it.Offset, nm(it), parent < 0 ? "independent" :
                        string.Format("{0} when F000:{1:X4} = {2}", kind == LinkKind.EnableWhenEqual ? "editable only" : "greyed", parent, value)));
                LogLines(log);
                // the sub-items' register writes follow the new links (CMOS values stay as they are)
                var gated = bios as AwardBios;
                if (gated != null) LogLines(gated.SyncSubItemGates());
                var now = LiveValues.Detect(sys, lang, ext);
                if (now.Block >= 0)
                    Log("Setup Tweaks: before flashing, check in DOS that 'debug' > '" + now.DebugCommands.Replace(" and ", "' and '") + "' show zeros on the current BIOS (the area must be unused at run time).");
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Depends on", ex);
                return false;
            }
        }

        private bool EditStatusType(int offset, Window owner)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var text = TweaksMenu.ReadItemText(sys, lang, offset);
                var item = AwardSetup.Parse(sys, lang).Items.First(i => i.Offset == offset);
                var st = TweaksMenu.Detect(sys, lang);
                var status = new PickDialog.Choice { Label = "Status", Selected = (int)TweaksMenu.GetStatus(sys, offset) };
                bool needsKey = status.Selected == 0 && TweaksMenu.NeedsCtrlF1(sys, offset);
                if (needsKey) status.Selected = 3;
                status.Items.Add(new KeyValuePair<int, string>(0, "Normal (shown, can be changed)"));
                status.Items.Add(new KeyValuePair<int, string>(1, "Show-only (shown, greyed)"));
                status.Items.Add(new KeyValuePair<int, string>(2, LayoutFormat.Current.KeyToggles.Contains(offset) && item.Page != 0 ? "Hidden until " + SetupItemTable.NeedsKeys + " (flag 0008h)" : "Hidden (flag 0008h)"));
                if (LayoutFormat.Current.CtrlF1) status.Items.Add(new KeyValuePair<int, string>(3, "Shown only after Ctrl+F1 on the main menu (flag 0001h)"));
                var choices = new List<PickDialog.Choice> { status };
                bool keyIn = TweaksMenu.IsKeyIn(sys, offset);
                bool canType = item.UsesCmos && !text.NameIsCode && !st.IsSetting(item, true) && (keyIn || (TweaksMenu.ItemKind(sys, offset) == 0 && text.HasOptions));
                PickDialog.Choice kind = null;
                canType &= item.Max <= (TweaksMenu.ItemKind(sys, offset) == 3 ? 99 : 999);
                bool hiddenOptions = canType && !keyIn && text.Hidden.Any(h => h);
                if (canType && !hiddenOptions)
                {
                    kind = new PickDialog.Choice { Label = "Type", Selected = keyIn ? (TweaksMenu.ItemKind(sys, offset) == 7 ? 16 : TweaksMenu.ItemKind(sys, offset) == 3 ? 2 : 3) : 0 };
                    kind.Items.Add(new KeyValuePair<int, string>(0, "Option list"));
                    if (item.Max <= 99) kind.Items.Add(new KeyValuePair<int, string>(2, "Two-digit decimal input (03h)"));
                    if (item.Max <= 999) kind.Items.Add(new KeyValuePair<int, string>(3, "Three-digit decimal input (0Bh)"));
                    if (item.Max <= 255) kind.Items.Add(new KeyValuePair<int, string>(16, "Two-digit hexadecimal input (07h)"));
                    choices.Add(kind);
                }
                string msg = string.Format("'{0}' (F000:{1:X4}). modbin's Enable / Show-Only / Disable: Normal forces a stock show-only or hidden item to show and " +
                    "be changeable. Firmware dependencies can still override visibility.{2}", text.Name, offset,
                    hiddenOptions ? " Show all hidden options before converting this list to a typed number." :
                    canType ? " A typed number shows the stored value itself. Converting back creates numeric labels " + item.Min + "-" + item.Max +
                              " and does not restore original labels such as Auto or clock frequencies. This feature is experimental."
                            : item.UsesCmos && st.IsSetting(item, true) ? " Change the input type in the custom setting editor." : "");
                msg += Environment.NewLine + string.Format("Entry type {0:X2}h   Status byte {1:X2}h   Register field {2:X4}h   Mask {3:X4}h",
                    TweaksMenu.ItemKind(sys, offset), item.Flags & 255,
                    BitConverter.ToUInt16(sys, 0x10000 + offset + 4), BitConverter.ToUInt16(sys, 0x10000 + offset + 6));
                if (item.UsesCmos)
                {
                    msg += Environment.NewLine + (item.FlagPointer == 0xFFFF
                        ? "FFFFh skips the standard chipset write. Other firmware may still read this CMOS field."
                        : "Changing visibility or input type leaves firmware programming intact.");
                    var links = TweaksMenu.ItemLinks(sys, ext, offset);
                    if (links.Count > 0) msg += Environment.NewLine + LinksText(links);
                }
                var dlg = new PickDialog("Item status / type", msg, choices, "Apply") { Owner = owner ?? this };
                if (dlg.ShowDialog() != true) return false;
                var log = new List<string>();
                bool key = dlg.Result[0] == 3;
                var newStatus = key ? TweaksMenu.ItemStatus.Normal : (TweaksMenu.ItemStatus)dlg.Result[0];
                if (dlg.Result[0] != status.Selected)
                {
                    string note = TweaksMenu.SetStatus(sys, lang, offset, newStatus);
                    if (newStatus == TweaksMenu.ItemStatus.Hidden)
                        log.AddRange(TweaksMenu.EnsureNotEmpty(sys, ref lang, item.Page));
                    if (key) TweaksMenu.SetCtrlF1(sys, lang, offset, true);
                    log.Add(key ? "shown only after Ctrl+F1" : "status " + newStatus);
                    if (note != null) Dialogs.Show(owner ?? this, note, "Item status", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                if (kind != null && dlg.Result[1] != kind.Selected)
                    log.AddRange(TweaksMenu.SetKeyIn(sys, ref lang, offset, dlg.Result[1] != 0, dlg.Result[1]));
                if (log.Count == 0) return false;
                bios.ReplaceModule(sysModule, sys, null);
                bios.ReplaceModule(langModule, lang, null);
                Log(string.Format("Setup item F000:{0:X4} '{1}': {2}", offset, text.Name, string.Join("; ", log)));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Item status / type", ex);
                return false;
            }
        }

        private void SetupOptionsButton_Click(object sender, RoutedEventArgs e)
        {
            var row = SetupItemGrid.SelectedItem as SetupItemRow;
            if (row != null) EditOptionsShown(row.Item.Offset, this);
        }

        private void SetupRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            var row = SetupItemGrid.SelectedItem as SetupItemRow;
            if (row != null) RemoveSetupItem(row.Item.Offset, this);
        }

        private void SetupMoveButton_Click(object sender, RoutedEventArgs e)
        {
            var row = SetupItemGrid.SelectedItem as SetupItemRow;
            if (row != null) MoveSetupItem(row.Item.Offset, this);
        }

        private void SetupDefaultsButton_Click(object sender, RoutedEventArgs e)
        {
            var row = SetupItemGrid.SelectedItem as SetupItemRow;
            if (row != null) EditSetupDefaults(row.Item.Offset, this);
        }

        /// <summary>Saves a new item order of a setup page (row keys only). True when the image changed.</summary>
        private bool ReorderSetupPage(int page, IList<int> order)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return false;
            try
            {
                var sysModule = award.SystemModule;
                byte[] sys = sysModule.GetData();
                var before = (byte[])sys.Clone();
                TweaksMenu.SetPageOrder(sys, SafeData(LanguageModule(award)), page, order);
                if (sys.SequenceEqual(before)) return false;
                bios.ReplaceModule(sysModule, sys, null);
                Log(string.Format("Setup page {0}: item order changed", page));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Reorder setup page", ex);
                return false;
            }
        }

        private void SetupScreenButton_Click(object sender, RoutedEventArgs e)
        {
            OpenSetupScreen(-1, -1);
        }

        /// <summary>The header button: the setup screens of the open image from the first page, Award or AMI.</summary>
        private void SetupPreviewButton_Click(object sender, RoutedEventArgs e)
        {
            var ami = cmosMap as AmiSetup;
            if (ami != null) OpenAmiScreen(ami.Tabs[0], null);
            else OpenSetupScreen(-1, -1);
        }

        /// <summary>The setup items of the loaded Award image, with links (setup screen window and Setup editor).</summary>
        private SetupScreen LoadSetupScreen() => LoadSetupScreen(true);

        private SetupScreen LoadSetupScreen(bool staged)
        {
            var a = bios as AwardBios;
            if (a == null || a.SystemModule == null) throw new InvalidOperationException("No Award BIOS loaded.");
            var ext = a.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
            if (ext != null) LayoutFormat.Current = LayoutOf(ext);
            var screen = SetupScreen.Load(a.SystemModule.GetData(), SafeData(LanguageModule(a)), ext != null ? SafeData(ext) : null, TweaksMenu.PageModuleOf(a));
            return staged ? WithPendingExtension(screen) : screen;
        }

        private SetupActions SetupItemActions()
        {
            return AroundExtension(new SetupActions
            {
                EditText = EditSetupText,
                ExtensionAction = ExtensionAction,
                Reorder = (page, order, owner) => ReorderSetupPage(page, order),
                Move = MoveSetupItem,
                Hide = HideSetupItem,
                Remove = RemoveSetupItem,
                Options = EditOptionsShown,
                BlankLine = ToggleBlankLine,
                Defaults = EditSetupDefaults,
                AddLabel = AddSetupLabel,
                StatusType = EditStatusType,
                SubItem = ToggleSubItem,
                MoveMany = MoveSetupItems,
                DependsOn = EditDependsOn,
                DependsOnMany = EditDependsOnMany,
                RunSetup = RunRealSetup,
            });
        }

        private void RunSetupButton_Click(object sender, RoutedEventArgs e) => RunRealSetup();

        /// <summary>Runs the setup program of the open Award image, as the image is now, in a window of its own.</summary>
        private void RunRealSetup()
        {
            var a = bios as AwardBios;
            if (a == null) return;
            try
            {
                var screen = AwardSetupScreen.Open(a);         // quick; the window runs it
                new AwardSetupScreenWindow(screen, Path.GetFileName(biosPath ?? "BIOS"), pendingExtension != null) { Owner = this }.Show();
            }
            catch (Exception ex)
            {
                ShowError("Run real setup", ex);
            }
        }

        /// <summary>Opens the setup screen window, on a page with a record selected when given.</summary>
        private void OpenSetupScreen(int page, int offset) => OpenSetupScreen(page,offset,"",0);
        private void OpenSetupScreen(int page, int offset,string path,int row)
        {
            if (!(bios is AwardBios)) return;
            try
            {
                var win = new SetupScreenWindow(LoadSetupScreen, SetupItemActions(), Path.GetFileName(biosPath ?? "BIOS")) { Owner = this };
                win.Show();
                if (page >= 0) win.ShowItem(page, offset,path,row);
            }
            catch (Exception ex)
            {
                ShowError("Setup screen", ex);
            }
        }

        #region Setup editor tab

        private SetupEditorView setupEditor;

        private void CreateSetupEditor()
        {
            setupEditor = new SetupEditorView(AroundExtension(new SetupEditorActions
            {
                Load = LoadSetupScreen,
                Item = SetupItemActions(),
                SaveText = SaveSetupText,
                SaveDefaults = SaveSetupDefaults,
                HideMany = HideSetupItems,
                RemoveMany = RemoveSetupItems,
                MoveToExtension = MoveSelectedToExtension,
                SubItemMany = (offs, on) => EditSetupItems("Sub-item mark", offs, (sys, langRef, o) => { var l = langRef[0]; var r = TweaksMenu.SetSubItem(sys, ref l, o, on); langRef[0] = l; return r; }),
                BlankLineMany = (offs, on) => EditSetupItems("Blank line above", offs, (sys, langRef, o) =>
                {
                    if (TweaksMenu.GetBlankLineAbove(sys, o) == on) return new List<string>();
                    TweaksMenu.SetBlankLineAbove(sys, langRef[0], o, on);
                    return new List<string> { "blank line above " + (on ? "added" : "removed") };
                }),
                StatusMany = (offs, status) => EditSetupItems("Status", offs, (sys, langRef, o) =>
                {
                    if (TweaksMenu.GetStatus(sys, o) == status && (status != TweaksMenu.ItemStatus.Normal || !TweaksMenu.NeedsCtrlF1(sys, o))) return new List<string>();
                    return new List<string> { TweaksMenu.SetStatus(sys, langRef[0], o, status) };
                }),
                KeepVisible = KeepItemsVisible,
                OpenScreen = OpenSetupScreen,
                Settings = SettingOffsets,
                Writes = ItemWrites,
                BootSteps = () => BootSteps((AwardBios)bios),
                ShownExtension = ShownExtension,
                CustomPages = () =>
                {
                    var st = CurrentTweaksState();
                    return st != null ? new HashSet<int>(st.CustomPages.Select(c => c.Page).Concat(st.AddedTabs.Select(t => t.Page))) : new HashSet<int>();
                },
                HasRoom = () => { var st = CurrentTweaksState(); return st != null && st.Unsupported == null && st.Relocated; },
                SlotsOnly = () => CurrentTweaksState()?.BlanksOnly == true,
                CanAddRange = () => CurrentTweaksState()?.CanAddRange == true,
                FreeSlots = () => CurrentTweaksState()?.Available,
                CanHoldSettings = page => CanHoldSettings(CurrentTweaksState(), page),
                AddSetting = page => EditTweakSetting(page, -1),
                EditSetting = offset =>
                {
                    var it = setup != null ? setup.Items.FirstOrDefault(i => i.Offset == offset) : null;
                    return it != null && EditTweakSetting(it.Page, offset);
                },
                AddSetToPage = page => OnCustomPage(page, () => TweaksImportButton_Click(null, null)),
                ExportPage = ExportPage,
                SaveSet = SaveSelectedItems,
                ExtensionLab = OpenExtensionLab,
                InsertExtension = p => { try { return InsertExtension(p); } catch (Exception ex) { Dialogs.Error(this, "Insert extension", ex.Message); return false; } },
                ExtensionAction = ExtensionAction,
                ExtensionMany = (owner,folder,items,command)=>ExtensionAction(owner,folder,items[0],command,items),
                ExtensionText = ExtensionText,
                ExtensionPending = ExtensionPending,
                ApplyExtension = owner => ApplyPendingExtension(owner),
                DiscardExtension = DiscardPendingExtension,
                CurrentValues = page => OnCustomPage(page, () => TweaksLiveButton_Click(null, null), false),
                RemovePage = page => OnCustomPage(page, () => TweaksRemovePageButton_Click(null, null), false),
                AddPageUnder = host => AddPageUnder(host),
                AddTab = AddSetupTab,
                RenameTab = RenameSetupTab,
                MoveTab = MoveSetupTab,
                MakeRoom = () => { RefreshTweaks(); TweaksRoomButton_Click(null, null); return true; },
            }));
        }

        /// <summary>
        /// Runs one change on several setup items, all or nothing (on copies of the modules): edit gets the system BIOS,
        /// the language module in a 1-element array (it may grow) and the record.
        /// </summary>
        private bool EditSetupItems(string what, IList<int> offsets, Func<byte[], byte[][], int, List<string>> edit)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            try
            {
                byte[] sys = sysModule.GetData();
                var langRef = new[] { langModule.GetData() };
                byte[] lang0 = langRef[0];
                var log = new List<string>();
                foreach (int o in offsets)
                {
                    try { foreach (var l in edit(sys, langRef, o)) log.Add(string.Format("F000:{0:X4}: {1}", o, l)); }
                    catch (Exception ex) { throw new InvalidOperationException(string.Format("F000:{0:X4}: {1} Nothing was changed.", o, ex.Message), ex); }
                }
                if (log.Count == 0) return false;
                var pages = AwardSetup.Parse(sysModule.GetData(), lang0).Items.Where(i => offsets.Contains(i.Offset)).Select(i => i.Page);
                log.AddRange(TweaksMenu.EnsureEditedPages(sys, ref langRef[0], pages));
                bios.ReplaceModule(sysModule, sys, null);
                if (!ReferenceEquals(langRef[0], lang0) || !langRef[0].SequenceEqual(langModule.GetData())) bios.ReplaceModule(langModule, langRef[0], null);
                foreach (var l in log) Log(what + ": " + l);
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError(what, ex);
                return false;
            }
        }

        /// <summary>
        /// Keeps items visible that POST hides at every start, or lets it hide them again. Only POST's list of them changes, which the
        /// Setup extension doesn't touch, so that stays in the image.
        /// </summary>
        private bool KeepItemsVisible(IList<int> offsets, bool visible)
        {
            const string Title = "Items hidden at boot";
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return false;
            var undo = award.SaveEditState();
            try
            {
                var extModule = ExtModule(award);
                byte[] sys = award.SystemModule.GetData(), ext = SafeData(extModule);
                BootHiddenItems.Set(sys, ext, offsets, visible);
                award.ReplaceModule(extModule, ext, null);
                if (!FitMultiplier(award, extModule, ref undo, "changed list")) { RefreshAll(); return false; }
                foreach (var i in LoadSetupScreen(false).Items.Where(i => offsets.Contains(i.Offset)))
                    Log(string.Format("Setup: '{0}' (F000:{1:X4}) {2}", SetupText.FromBios(i.Name ?? "").Trim(), i.Offset, visible ? "stays visible, the BIOS no longer hides it at boot" : "is hidden by the BIOS at boot again"));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                undo();
                RefreshAll();
                ShowError(Title, ex);
                return false;
            }
        }

        private bool SaveSetupText(int offset, string name, string help)
        {
            return EditSetupItems("Edit setup item", new[] { offset }, (sys, langRef, o) =>
            {
                var l = langRef[0];
                var r = TweaksMenu.SetItemText(sys, ref l, o, name, help, null);
                langRef[0] = l;
                return r;
            });
        }

        private bool SaveSetupDefaults(int offset, int optimized, int failSafe)
        {
            return EditSetupItems("Item defaults", new[] { offset }, (sys, langRef, o) => TweaksMenu.SetDefaults(sys, langRef[0], o, failSafe, optimized));
        }

        /// <summary>Hides several items (page 0) after one confirmation.</summary>
        private bool HideSetupItems(IList<int> offsets)
        {
            if (offsets.Count == 1) return HideSetupItem(offsets[0], this);
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) return false;
            var items = AwardSetup.Parse(sysModule.GetData(), langModule.GetData()).Items.Where(i => offsets.Contains(i.Offset) && i.Page != 0).ToList();
            if (items.Count == 0) return false;
            string msg = string.Format("Hide {0} items? Their records stay: the BIOS keeps using their CMOS values and loads their defaults; they are only not shown. " +
                "The Setup editor lists them under Hidden items, and they can be moved back.{1}{1}{2}", items.Count, Environment.NewLine,
                string.Join(Environment.NewLine, items.Take(12).Select(i => "  " + SetupText.FromBios(i.Name ?? "").Trim())) + (items.Count > 12 ? Environment.NewLine + "  ..." : ""));
            if (!Dialogs.Confirm(this, "Hide setup items", msg, "Hide", "Cancel")) return false;
            return EditSetupItems("Hide", items.Select(i => i.Offset).ToList(), (sys, langRef, o) =>
            {
                TweaksMenu.MoveToPage(sys, langRef[0], o, 0);
                return new List<string> { "hidden" };
            });
        }

        private int addPageHost = -1;

        /// <summary>
        /// Adds a custom page opened by a [Press Enter] entry on the host page: the first one through Prepare (room, page,
        /// option ROM), later ones through Add page.
        /// </summary>
        private bool AddSetupTab()
        {
            var award = bios as AwardBios;
            if (award == null) return false;
            string label = PromptText("Add setup tab", "Experimental. Enter a short tab label (up to 10 characters).", "Tweaks");
            if (label == null) return false;
            try
            {
                var lm = LanguageModule(award);
                if (lm == null) throw new InvalidOperationException("No setup language module.");
                var sys = award.SystemModule.GetData();
                var lang = lm.GetData();
                int page = SetupTabs.Add(sys, ref lang, label);
                bios.ReplaceModule(award.SystemModule, sys, null);
                bios.ReplaceModule(lm, lang, null);
                TweaksMenu.SelectedPage = page;
                Log("Added setup tab " + label.Trim() + " on page " + page);
                RefreshAll();
                return true;
            }
            catch (Exception ex) { ShowError("Add setup tab", ex); return false; }
        }

        /// <summary>Gives a tab of the setup another name, on boards that came with tabs and on converted ones.</summary>
        private bool RenameSetupTab(int page)
        {
            const string Title = "Rename tab";
            AwardModule sm, lm;
            byte[] ext;
            if (!SetupModules(out sm, out lm, out ext)) return false;
            string label, old;
            try
            {
                byte[] sys = sm.GetData(), lang = lm.GetData();
                old = SetupTabs.Detect(sys, lang, ext).First(t => t.Page == page).Label;
                int max = Math.Max(old.Length, SetupTabs.MaxLabel(sys, lang, ext, page));
                var dialog = new PickDialog(Title, string.Format("New name for the tab {0}. All tabs share one row of the screen, which leaves {1} characters for this one.", old, max),
                    new PickDialog.Choice[0], "Rename", "Name", old, max) { Owner = this };
                if (dialog.ShowDialog() != true) return false;
                label = SetupTabs.CheckLabel(dialog.TextResult);
                if (label == old) return false;
            }
            catch (Exception ex) { ShowError(Title, ex); return false; }

            Func<bool> rename = () =>
            {
                var award = (AwardBios)bios;
                var undo = award.SaveEditState();
                try
                {
                    var extModule = ExtModule(award);
                    var langModule = LanguageModule(award);
                    byte[] sys = award.SystemModule.GetData(), lang = langModule.GetData(), code = extModule.GetData();
                    byte[] langBefore = lang, codeBefore = code;
                    if (!SetupTabs.Rename(sys, ref lang, ref code, page, label)) return false;
                    bool converted = !ReferenceEquals(code, codeBefore);
                    if (converted) award.ReplaceModule(extModule, code, null);
                    else
                    {
                        award.ReplaceModule(award.SystemModule, sys, null);
                        if (!lang.SequenceEqual(langBefore)) award.ReplaceModule(langModule, lang, null);
                    }
                    // with the Setup extension taken off, the free space says nothing yet
                    if (!liftedExtension && !FitMultiplier(award, converted ? extModule : langModule, ref undo, "new tab name")) { RefreshAll(); return false; }
                    Log(string.Format("Setup tab on page {0}: '{1}' -> '{2}'", page, old, label));
                    RefreshAll();
                    return true;
                }
                catch (Exception ex)
                {
                    undo();
                    RefreshAll();
                    ShowError(Title, ex);
                    return false;
                }
            };
            // only the names of the BIOS's own tabs are in _EN_CODE.BIN, where the extension's texts are last
            return ClassicTabs.Read(ext) != null ? rename() : AroundExtension(rename);
        }

        /// <summary>
        /// Moves a tab one place left or right. Only the tab table changes, which the Setup extension doesn't touch, so that stays in the image.
        /// </summary>
        private bool MoveSetupTab(int page, int direction)
        {
            const string Title = "Move tab";
            AwardModule sm, lm;
            byte[] ext;
            if (!SetupModules(out sm, out lm, out ext)) return false;
            var award = (AwardBios)bios;
            var undo = award.SaveEditState();
            try
            {
                byte[] sys = sm.GetData(), lang = lm.GetData();
                var module = ClassicTabs.Read(ext) != null ? ExtModule(award) : sm;
                if (!SetupTabs.Move(sys, lang, ext, page, direction)) return false;
                award.ReplaceModule(module, module == sm ? sys : ext, null);
                if (!FitMultiplier(award, module, ref undo, "new tab order")) { RefreshAll(); return false; }
                Log("Setup tabs: " + string.Join(", ", SetupScreen.Load(sys, lang, ext).Tabs.Select(t => t.Label)));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                undo();
                RefreshAll();
                ShowError(Title, ex);
                return false;
            }
        }

        private bool AddPageUnder(int host)
        {
            var st = CurrentTweaksState();
            if (st == null || st.Unsupported != null || st.BlanksOnly) return false;
            RefreshTweaks();
            if (st.CustomPages.Count == 0)
            {
                // the first custom page: Prepare with the host picked here
                var hosts = TweaksHostBox.ItemsSource as IEnumerable<TweaksMenu.PageInfo>;
                var h = hosts != null ? hosts.FirstOrDefault(p => p.Id == host) : null;
                if (h == null) { Dialogs.Show(this, "That page can't hold a [Press Enter] entry.", "Add page"); return false; }
                TweaksHostBox.SelectedItem = h;
                TweaksSetBox.SelectedIndex = 0;
                var label = PromptText("Add page", "Label of the [Press Enter] entry (also the page title):", TweaksMenu.DefaultLabel);
                if (label == null) return false;
                TweaksLabelBox.Text = label;
                TweaksPrepareButton_Click(null, null);
                return true;
            }
            TweaksMenu.SelectedPage = st.Page;
            RefreshTweaks();
            addPageHost = host;
            try { TweaksAddPageButton_Click(null, null); }
            finally { addPageHost = -1; }
            return true;
        }

        private string PromptText(string title, string message, string text)
        {
            var dlg = new PickDialog(title, message, new PickDialog.Choice[0], "OK", "Label", text, 30) { Owner = this };
            return dlg.ShowDialog() == true ? (dlg.TextResult ?? "").Trim() : null;
        }

        /// <summary>Records of the image that are Setup Tweaks settings (on any custom page).</summary>
        private HashSet<int> SettingOffsets()
        {
            var award = bios as AwardBios;
            var st = CurrentTweaksState();
            if (st == null || st.Unsupported != null || !(st.Relocated || st.BlanksOnly)) return new HashSet<int>();
            var items = AwardSetup.Parse(award.SystemModule.GetData(), SafeData(LanguageModule(award))).Items;
            return new HashSet<int>(items.Where(i => st.IsSetting(i, true)).Select(i => i.Offset));
        }

        /// <summary>A page that can take settings: a custom page, or any stock page but the main menu once room is made.</summary>
        private bool CanHoldSettings(TweaksMenu.State st, int page)
        {
            return st != null && st.Unsupported == null && (st.Relocated || st.BlanksOnly) && page != 0 && !st.IsMenu(page) &&
                   (st.CustomPages.Any(c => c.Page == page) || st.Pages.Any(p => p.Id == page));
        }

        /// <summary>
        /// Makes a page the one the settings code works on (custom or stock), with the table-driven option ROM in the
        /// image, then runs a page action.
        /// </summary>
        private bool OnCustomPage(int page, Action act, bool requireRom = true)
        {
            var st = CurrentTweaksState();
            if (!CanHoldSettings(st, page)) return false;
            Func<bool> run = () =>
            {
                TweaksMenu.SelectedPage = page;
                RefreshTweaks();
                act();
                return true;
            };
            return requireRom ? WithTableRom(run) : run();
        }

        /// <summary>
        /// Puts the table-driven option ROM (Library template, without the template's own settings) into the image when it
        /// has none; asks before replacing another legacy option ROM. False when there is none afterwards.
        /// </summary>
        private bool EnsureTableRom(out AwardModule added)
        {
            added = null;
            if (ReadTableRom() != null) return true;
            var award = bios as AwardBios;
            if (award == null) return false;
            string templatePath = Path.Combine(romDir, NftRom.TemplateName);
            if (!File.Exists(templatePath)) { Dialogs.Show(this, "The option ROM template " + templatePath + " is missing.", "Option ROM", MessageBoxButton.OK, MessageBoxImage.Error); return false; }
            try
            {
                var sysModule = award.SystemModule;
                byte[] sys = sysModule.GetData(), lang = SafeData(LanguageModule(award));
                var rom = NftRom.Parse(File.ReadAllBytes(templatePath));
                var done = TweakSet.PruneRom(sys, lang, rom);
                added = award.AddWriteTable(BuildRom(rom),NftRomName);
                Log("Setup Tweaks: prepared register writes without reserving an ISA slot.");
                tableRom = ReadTableRom();
                return tableRom != null;
            }
            catch (Exception ex)
            {
                ShowError("Option ROM", ex);
                return false;
            }
        }

        /// <summary>
        /// Runs an edit that needs the table-driven option ROM. One that was added for it goes again when the edit was
        /// cancelled, so the image stays as it was.
        /// </summary>
        private bool WithTableRom(Func<bool> edit)
        {
            AwardModule added;
            if (!EnsureTableRom(out added)) return false;
            if (added == null) return edit();
            var award = (AwardBios)bios;
            byte[] table = added.GetData(), sys = SafeData(award.SystemModule), lang = SafeData(LanguageModule(award));
            try { return edit(); }
            finally
            {
                if (bios == award && award.IsLateCarrier(added) && added.GetData().SequenceEqual(table) &&
                    SameData(sys, award.SystemModule) && SameData(lang, LanguageModule(award)))
                {
                    award.RemoveWriteTable(added);
                    Log("Setup Tweaks: nothing was added, the prepared register writes were taken out again.");
                    RefreshTweaks();
                    RefreshSaveState();
                }
            }
        }

        private static bool SameData(byte[] before, AwardModule module)
        {
            var now = SafeData(module);
            return before == null || now == null ? before == now : before.SequenceEqual(now);
        }

        /// <summary>Adds (offset -1) or edits a setting of a custom page in the setting dialog.</summary>
        private bool EditTweakSetting(int page, int offset)
        {
            var st = CurrentTweaksState();
            if (!CanHoldSettings(st, page)) return false;
            return WithTableRom(() =>
            {
                TweaksMenu.SelectedPage = page;
                RefreshTweaks();
                if (tweaksState == null || !tweaksState.HasWorkPage) return false;
                SettingDialog dlg = null;
                var source = new TweakSettingSource(this, page, offset, () => dlg);
                dlg = new SettingDialog(source, setup?.Upper?.Applied == true) { Owner = this };
                return dlg.ShowDialog() == true || dlg.SavedAny;
            });
        }

        /// <summary>
        /// The settings of one Setup Tweaks page for the setting dialog: the edited one, Save (stays on it, a new one
        /// becomes a normal setting after its first save), and Prev/Next in the page's row order.
        /// </summary>
        private sealed class TweakSettingSource : ISettingSource
        {
            private readonly MainWindow main;
            private readonly int page;
            private readonly Func<Window> owner;
            private int offset;

            public TweakSettingSource(MainWindow main, int page, int offset, Func<Window> owner)
            {
                this.main = main;
                this.page = page;
                this.offset = offset;
                this.owner = owner;
            }

            /// <summary>The page's settings in the order the Setup editor and the BIOS show them.</summary>
            private List<int> Order()
            {
                var settings = main.SettingOffsets();
                return main.setup == null ? new List<int>() :
                    main.setup.Items.Where(i => i.Page == page && settings.Contains(i.Offset)).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
            }

            public string Title
            {
                get
                {
                    if (offset < 0) return "New setting on " + SetupText.FromBios(main.tweaksState != null ? main.tweaksState.Label : "page " + page);
                    var it = main.setup != null ? main.setup.Items.FirstOrDefault(i => i.Offset == offset) : null;
                    string label = it != null ? SetupText.FromBios(it.Name ?? "").TrimStart('\u2500', '-', ' ').Trim() : "";
                    return (label.Length > 0 ? label + " \u00B7 " : "") + "Setting at F000:" + offset.ToString("X4");
                }
            }

            public MainWindow.TweakSettingData Load() { return main.ReadTweakSetting(offset); }

            public bool Save(MainWindow.TweakSettingData d)
            {
                TweaksMenu.SelectedPage = page;
                int saved = main.ApplyTweakSetting(offset, d, owner());
                if (saved < 0) return false;
                offset = saved;
                return true;
            }

            public string Target { get { return "the image"; } }

            public bool CanMove(int direction)
            {
                if (offset < 0) return false;
                var order = Order();
                int k = order.IndexOf(offset);
                return k >= 0 && k + direction >= 0 && k + direction < order.Count;
            }

            public void Move(int direction)
            {
                var order = Order();
                int k = order.IndexOf(offset);
                if (k >= 0 && k + direction >= 0 && k + direction < order.Count) offset = order[k + direction];
            }

            public string Position
            {
                get
                {
                    if (offset < 0) return "new";
                    var order = Order();
                    int k = order.IndexOf(offset);
                    return k >= 0 ? (k + 1) + " of " + order.Count : null;
                }
            }

            public IEnumerable<Tuple<int, int>> FreeRuns(int count, bool upper)
            {
                return main.setup?.FreeRuns(count, upper, offset) ?? Enumerable.Empty<Tuple<int, int>>();
            }
        }

        private AmiSetupView amiSetupView;

        /// <summary>Runs the setup program of the AMI image on a page, then selects the line it was left on in the editor when asked.</summary>
        private void OpenAmiScreen(AmiSetupPage page, AmiSetupLine line)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                AmiSetupScreen screen;
                // the window has its own copy of the setup data, so pages and lines go by their number
                int pageIndex = amiSetup.Pages.IndexOf(page), lineIndex = line == null ? -1 : page.Lines.IndexOf(line);
                try
                {
                    screen = AmiSetupScreen.Load((AmiBios)bios);
                    var start = screen.Setup.Pages[pageIndex];
                    screen.Open(start, lineIndex < 0 ? null : start.Lines[lineIndex]);
                }
                finally { Mouse.OverrideCursor = null; }
                var window = new AmiSetupScreenWindow(screen, Path.GetFileName(biosPath ?? "BIOS")) { Owner = this };
                window.ShowDialog();
                if (window.EditPage < 0) return;
                var edit = amiSetup.Pages[window.EditPage];
                NavSetup.IsChecked = true; // the preview also opens from the header, on any page
                amiSetupView.Reveal(edit, window.EditLine < 0 ? null : edit.Lines[window.EditLine]);
            }
            catch (Exception ex) { ShowError("Show AMI setup screen", ex); }
        }

        /// <summary>Makes a change in the AMI setup and puts the changed parts into the image.</summary>
        private bool ApplyAmiEdit(string what, Func<AmiSetup, AmiSetupEdit> change)
        {
            var ami = bios as AmiBios;
            var amiSetup = cmosMap as AmiSetup;
            if (ami == null || amiSetup == null) return false;
            bool romsip = false;
            try
            {
                var edit = BusyWindow.Run("Changing the setup pages", "Building the pages and testing their code...", () =>
                {
                    var result = change(amiSetup);
                    romsip = result.Changes.Count > 0 && !ami.HasRomsipCopies && result.ChangesRomsip;
                    if (result.Changes.Count > 0 && !romsip) AmiSetup.Replace(ami, result);
                    return result;
                });
                if (edit.Changes.Count == 0) return false;
                if (romsip)
                {
                    if (!ConfirmAmiRomsip(OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this)) return false;
                    BusyWindow.Run("Changing the setup pages", "Putting the changed parts into the image...", () => { AmiSetup.Replace(ami, edit); return true; });
                }
                foreach (var line in edit.Changes) Log("Setup, " + what + ": " + line);
                RefreshAll();
                return true;
            }
            catch (InvalidOperationException ex)
            {
                Dialogs.Show(OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this, ex.Message, "Setup editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            catch (Exception ex)
            {
                ShowError("Edit AMI setup", ex);
                return false;
            }
        }

        private bool editorRefreshWaits;

        /// <summary>For an edit that keeps a dialog open: the editor behind it follows as soon as there is nothing else to do.</summary>
        private void RefreshSetupEditorLater()
        {
            if (editorRefreshWaits) return;
            editorRefreshWaits = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                editorRefreshWaits = false;
                // the image must not be read while a background step is changing it; the end of the edit refreshes anyway
                if (liftedExtension && bios != null && !BusyWindow.Working) RefreshSetupEditor();
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void RefreshSetupEditor()
        {
            if (bios is AmiBios)
            {
                if (amiSetupView == null) amiSetupView = CreateAmiSetupView();
                amiSetupView.Show(cmosMap as AmiSetup, CmosSummaryText.Text); // the summary says why it could not be read
                SetupEditorHost.Content = amiSetupView;
                return;
            }
            if (setupEditor == null) CreateSetupEditor();
            setupEditor.Reload();
            SetupEditorHost.Content = setupEditor;
        }

        #endregion

        #endregion

        #region Setup Tweaks tab

        private const string NftRomName = "NF2_OROM_TABLE.BIN";

        private AwardModule LanguageModule(AwardBios award)
        {
            return award.Modules.FirstOrDefault(m => m.TypeId == 0x4029)
                   ?? award.Modules.FirstOrDefault(m => m.Name.EndsWith("_CODE.BIN", StringComparison.OrdinalIgnoreCase));
        }

        private static byte[] SafeData(BiosModule m)
        {
            try { return m != null ? m.GetData() : null; }
            catch { return null; }
        }

        /// <summary>The table ROM in the BIOS, or null.</summary>
        private NftRom ReadTableRom()
        {
            var legacy = bios != null ? bios.FindLegacyRomModule() : null;
            byte[] data = SafeData(legacy);
            if (!NftRom.IsTableRom(data)) return null;
            try { return WithEarly(NftRom.Parse(data)); }
            catch { return null; }
        }

        private TweaksMenu.State tweaksState;

        private sealed class SetChoice
        {
            public string Path { get; set; }
            public string Title { get; set; }
            public override string ToString() { return Title; }
        }

        private void FillTweaksPrepare(TweaksMenu.State st)
        {
            List<TweaksMenu.PageInfo> hosts = null;
            if (st != null)
            {
                hosts = st.Pages.Where(p => !st.InvalidHosts.Contains(p.Id)).ToList();
                // other custom pages can hold the entry too (a submenu inside a submenu)
                foreach (var c in st.CustomPages)
                    if (c.Page != st.Page && !st.InvalidHosts.Contains(c.Page) && !hosts.Any(h => h.Id == c.Page))
                        hosts.Add(new TweaksMenu.PageInfo { Id = c.Page, Title = c.Label + ", custom" });
            }
            TweaksHostBox.ItemsSource = hosts;
            if (hosts != null) TweaksHostBox.SelectedItem = hosts.FirstOrDefault(p => p.Id == st.HostPage);
            TweaksLabelBox.Text = st != null && st.SubmenuPresent ? st.Label : TweaksMenu.DefaultLabel;

            var sets = new List<SetChoice> { new SetChoice { Title = "(none)" } };
            foreach (var f in TweakSet.FilesIn(tweaksDir))
                sets.Add(new SetChoice { Path = f, Title = Path.GetFileNameWithoutExtension(f) });
            TweaksSetBox.ItemsSource = sets;
            // default: the first set that isn't marked experimental
            int pick = sets.FindIndex(x => x.Path != null && x.Title.IndexOf("experimental", StringComparison.OrdinalIgnoreCase) < 0);
            TweaksSetBox.SelectedIndex = st != null && !st.ExtraRange && !st.SubmenuPresent && pick > 0 ? pick : 0;

            fillingTweaksPages = true;
            TweaksPageBox.ItemsSource = st != null ? st.CustomPages.ToList() : null;
            TweaksPageBox.SelectedItem = st != null ? st.CustomPages.FirstOrDefault(c => c.Page == st.Page) : null;
            fillingTweaksPages = false;
            bool ready = st != null && st.Unsupported == null && st.Relocated && st.SubmenuPresent && ReadTableRom() != null;
            TweaksPageBox.IsEnabled = ready && st.CustomPages.Count > 1;
            TweaksAddPageButton.IsEnabled = ready && st.NextFreePage > 0 && st.FreeRecords > 0;
            TweaksRemovePageButton.IsEnabled = ready;
            TweaksLiveButton.IsEnabled = st != null && st.Unsupported == null && st.Relocated && st.HasWorkPage;

            bool on = st != null && st.Unsupported == null;
            TweaksHostBox.IsEnabled = on;
            TweaksLabelBox.IsEnabled = on;
            TweaksSetBox.IsEnabled = on && !(st.Relocated && st.SubmenuPresent);
            TweaksPrepareButton.IsEnabled = on && !st.BlanksOnly;
            TweaksRoomButton.IsEnabled = st != null && !st.Relocated && (st.BlanksOnly ? st.CanAddRange
                : on || (st.NoRoom && st.Candidates.Count > 0));
            ShowRoomStatus(st);
        }

        private void ShowRoomStatus(TweaksMenu.State st)
        {
            // with a Setup extension its pages own the item area: there is nothing to apply here
            RoomCard.Status = st != null && st.ExtensionOffset >= 0 ? PatchStatus.None
                : TweaksRoomButton.IsEnabled ? PatchStatus.Available
                : st != null && st.Unsupported == null && (st.Relocated || st.BlanksOnly) ? PatchStatus.Applied : PatchStatus.Unavailable;
        }

        /// <summary>Badge of a patch that is either in the image, possible, or not for this image.</summary>
        private static PatchStatus StatusOf(bool supported, bool applied)
        {
            return applied ? PatchStatus.Applied : supported ? PatchStatus.Available : PatchStatus.Unavailable;
        }

        private static PatchStatus StatusOf(VoltageExtensions.State state)
        {
            return StatusOf(state != VoltageExtensions.State.Unsupported, state == VoltageExtensions.State.Extended);
        }

        private void PostFrequency_Click(object sender, RoutedEventArgs e)
        {
            if (!(bios is AwardBios award)) return;
            try
            {
                byte[] sys = award.SystemModule.GetData();
                bool apply = PostFrequency.Detect(sys) == PostFrequency.State.Ready;
                if (!Confirm(apply ? "Fix the POST memory frequency display? FSB values below 64 MHz will be interpreted as 256–319 MHz."
                                   : "Restore the original POST memory frequency display?", "POST frequency")) return;
                Patch("POST frequency", () => bios.ReplaceModule(award.SystemModule, PostFrequency.Change(sys, apply), null));
                Log(apply ? "Applied POST frequency display fix." : "Restored original POST frequency display.");
                RefreshAll();
            }
            catch (Exception ex) { ShowError("POST frequency", ex); }
        }

        /// <summary>The two "Start here" cards for an AMI image: setup reads both CMOS banks itself, and its pages can get more room.</summary>
        private void RefreshAmiRoom()
        {
            var ami = cmosMap as AmiSetup;
            if (!(bios is AmiBios) || ami == null)
            {
                RoomCard.State = bios is AmiBios ? "The setup of this AMI image could not be read." : "Award 6.00PG (nForce2) and AMI images only.";
                RoomCard.Status = PatchStatus.Unavailable;
                return;
            }
            int add = ami.RoomToAdd;
            RoomCard.State = ami.RoomAdded ? string.Format("Added. {0:N0} bytes are free for setup pages.", ami.FreeBytes)
                : add > 0 ? string.Format("{0:N0} bytes are free for setup pages. Make room adds {1:N0} (experimental).", ami.FreeBytes, add)
                : string.Format("{0:N0} bytes are free for setup pages. This BIOS has no free memory in their reach.", ami.FreeBytes);
            RoomCard.Status = StatusOf(add > 0 || ami.RoomAdded, ami.RoomAdded);
            TweaksRoomButton.IsEnabled = add > 0;
            if (ami.LastDefault >= 0x80)
            {
                UpperCmosCard.State = string.Format("Not needed. This BIOS already saves the upper CMOS, with checksum and defaults up to {0:X2}h. Setup leaves {1} bits of 80h-{0:X2}h unused.",
                    ami.LastDefault, Enumerable.Range(0x80, ami.LastDefault - 0x7F).Sum(i => Enumerable.Range(0, 8).Count(b => ami.Bits[i, b].State == CmosBitState.Free)));
                UpperCmosCard.Status = PatchStatus.None;
            }
        }

        private void RefreshTweaks()
        {
            TweaksPrepareButton.IsEnabled = false;
            TweaksRoomButton.IsEnabled = false;
            var upper = UpperCmos.Current;
            TweaksUpperButton.IsEnabled = upper != null && upper.Supported;
            TweaksUpperButton.Content = upper != null && upper.Applied ? "Disable upper CMOS..." : "Enable upper CMOS...";
            TweaksUpperButton.Style = (Style)(upper != null && upper.Applied ? FindResource(typeof(Button)) : FindResource("PrimaryButton"));
            UpperCmosCard.State = upper == null ? "Award 6.00PG (nForce2) images only." : upper.Describe();
            UpperCmosCard.Status = StatusOf(upper != null && upper.Supported, upper != null && upper.Applied);
            TweaksEditor.IsEnabled = false;
            TweaksItemGrid.ItemsSource = null;
            TweaksMessagesText.Visibility = Visibility.Collapsed;
            // the ROM found on AMI images is the one for booting from the LAN
            var settingsRom = bios is AwardBios ? bios.FindLegacyRomModule() : null;
            // late settings are kept in a table ROM in memory only; without any there is nothing to save or test
            byte[] settingsData = SafeData(settingsRom);
            bool emptyTable = settingsRom is AwardModule table && ((AwardBios)bios).IsLateCarrier(table) &&
                NftRom.IsTableRom(settingsData) && NftRom.Parse(settingsData).Fields.All(f => f.Actions.Count == 0);
            TweaksSaveRomButton.IsEnabled = TweaksEmulateButton.IsEnabled = settingsData != null && !emptyTable;
            SettingsRomCard.State = bios is AmiBios ? AmiWritesState() : bios is AwardBios writes ? writes.DescribeSettingWrites() : "";
            tableRom = null;
            tweaksState = null;

            var award = bios as AwardBios;
            var frequency = PostFrequency.Detect(award?.SystemModule?.GetData());
            PostFrequencyCard.State = bios == null ? "Open a BIOS to check compatibility."
                : award == null ? "Unavailable. This patch requires an Award BIOS."
                : frequency == PostFrequency.State.Unsupported ? "Unavailable. No compatible POST frequency routine was found."
                : !award.CanSave ? "Unavailable. Studio cannot save this image."
                : frequency == PostFrequency.State.Applied ? "Applied." : "Available.";
            PostFrequencyButton.Content = frequency == PostFrequency.State.Applied ? "Remove fix..." : "Apply fix...";
            PostFrequencyCard.Status = StatusOf(frequency != PostFrequency.State.Unsupported && award?.CanSave == true, frequency == PostFrequency.State.Applied);
            PostFrequencyButton.IsEnabled = frequency != PostFrequency.State.Unsupported && award?.CanSave == true;
            RefreshCrHook(award, null, null);
            RefreshVoltages(award);
            if (award == null || award.SystemModule == null)
            {
                FillTweaksPrepare(null);
                RefreshAmiRoom();
                return;
            }

            TweaksMenu.State st;
            try { st = TweaksMenu.Detect(award.SystemModule.GetData(), SafeData(LanguageModule(award))); }
            catch (Exception ex) { FillTweaksPrepare(null); RoomCard.State = ex.Message; return; }
            tweaksState = st;
            FillTweaksPrepare(st);
            // The hook belongs to the image, independent of the submenu editor.
            if (st.ExtensionOffset >= 0)
            {
                try
                {
                    var choice = award.ExtensionCommandRateChoice();
                    var choices = setup == null ? new List<SetupItem>() : st.CommandRateChoices(setup);
                    if (choice != null) choices.Insert(0, choice);
                    RefreshCrHook(award, st, choices);
                }
                catch (Exception ex) { CrCard.State = "Cannot read the extension setting. " + ex.Message; }
            }
            if (st.NoRoom && !st.BlanksOnly && st.Candidates.Count > 0)
            {
                int count = TweaksMenu.ReusableSlots(award.SystemModule.GetData(), SafeData(LanguageModule(award)),
                    SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F))).Count;
                TweaksRoomButton.IsEnabled = count > 0;
                ShowRoomStatus(st);
                RoomCard.State = st.Unsupported + (count > 0 ? " Make room can reuse " + count +
                    " hidden blank records for settings on existing pages (experimental). A Setup extension can use them too and holds many more settings." : "");
                return;
            }
            if (st.Unsupported != null)
            {
                RoomCard.State = st.Unsupported;
                return;
            }

            tableRom = ReadTableRom();
            var legacy = bios.FindLegacyRomModule();
            if (tableRom != null)
            {
                var conflict = tableRom.FindStageConflict(tableRom.EarlyFields);
                if (conflict != null)
                {
                    RoomCard.State = string.Format("CMOS {0:X2}h/{1:X2}h is used by both the NFT ROM and early writes. Replace the NFT ROM with a non-overlapping table before editing.", conflict.CmosIndex, conflict.CmosMask);
                    return;
                }
            }
            if (st.ExtensionOffset < 0 && setup != null && (st.Relocated || st.BlanksOnly)) RefreshCrHook(award, st, st.CommandRateChoices(setup));
            if (st.BlanksOnly)
            {
                RoomCard.State = "Hidden slot reuse enabled. Room for " + st.FreeSettings + " more settings on existing pages" + (st.NoRoom && st.Available.Count > 0 ? ", or for a Setup extension with many more." : ".") +
                    (st.CanAddRange ? " Make room can add " + st.ExtraRecords + " more records, also for a page or an extension (experimental)." : "");
                return;
            }
            var missing = new List<string>();
            if (!st.Relocated) missing.Add("room for new settings");
            if (!st.SubmenuPresent) missing.Add("the submenu entry");
            if (tableRom == null) missing.Add(legacy == null ? "the option ROM" : "the table-driven option ROM (" + legacy.Name + " is not one)");
            if (missing.Count > 0)
            {
                TweaksPrepareButton.Content = "Prepare BIOS...";
                RoomCard.State = st.Relocated
                    ? string.Format("Room for {0} more settings, including {1} general records. For a custom page, use Add page in the Setup editor (page menu or right-click).", st.FreeSettings, st.FreeRecords)
                    : st.ExtraRange && st.Candidates.Count > 0 ? "Make room can add " + st.ExtraRecords + " records and reuse hidden blank lines as slots for settings (experimental)."
                    : st.CanPackExtra ? "Make room offers four records or an experimental compact layout with five. A new submenu uses one record. Adding the first page alone uses four."
                    : st.ExtraRange ? string.Format("Experimental Make room can add {0} records on existing pages, or one new submenu and up to {1} settings. Choose no set to start with an empty page.", st.ExtraRecords, st.ExtraRecords - 1)
                    : "This BIOS needs " + string.Join(", ", missing) + ". Make room only frees records (for label lines, moves, current values, pages later); " +
                      "adding a page in the Setup editor also does that and inserts the option ROM. The current settings are kept.";
                return;
            }

            TweaksPrepareButton.Content = "Apply menu changes";
            RoomCard.State = string.Format("Ready: '{0}' on {1} opens page {2}. Room for {3} more settings. Save updates the current file. Save As writes a copy.",
                st.Label, st.Pages.Where(p => p.Id == st.HostPage).Select(p => p.Title).FirstOrDefault() ?? "page " + st.HostPage, st.Page, st.FreeSettings);
            TweaksEditor.IsEnabled = true;

            var items = setup != null
                ? setup.Items.Where(it => st.IsSetting(it)).OrderBy(it => it.Row).ToList()
                : new List<SetupItem>();
            var rows = items.Select(it =>
            {
                var f = tableRom.FindField(it.CmosIndex, it.CmosMask);
                return new SetupItemRow { Item = it, RomText = f != null ? f.Actions.Count + (f.Actions.Count == 0 ? "" : f.Early ? " early" : " late") : "none" };
            }).ToList();
            TweaksItemGrid.ItemsSource = rows;

            var notes = new List<string>();
            var allSettings = setup != null ? setup.Items.Where(it => st.IsSetting(it, true)).ToList() : items;
            foreach (var f in tableRom.Fields)
                if (!allSettings.Any(it => it.CmosIndex == f.CmosIndex && it.CmosMask == f.CmosMask))
                    notes.Add(string.Format("The option ROM also programs CMOS {0:X2}h/{1:X2}h, which no setting on a custom page sets.", f.CmosIndex, f.CmosMask));
            foreach (var it in items.Where(i => tableRom.FindField(i.CmosIndex, i.CmosMask) == null && !IsMultiplierItem(i) && !IsSplashItem(i)))
                notes.Add(string.Format("'{0}' has no register writes: it is saved in CMOS but does nothing at boot.", it.Name));
            TweaksMessagesText.Text = string.Join(Environment.NewLine, notes);
            TweaksMessagesText.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var keep = rows.FirstOrDefault(r => r.Item.Offset == tweaksOffset);
            if (keep != null) TweaksItemGrid.SelectedItem = keep;
            else LoadTweakForm(null);
        }

        private sealed class CrChoice
        {
            public SetupItem Item;
            public int Bit;
            public override string ToString() { return string.Format("{0} (CMOS {1:X2}h/{2:X2}h)", Item.Name, Item.CmosIndex, Bit); }
        }

        /// <summary>Shows the Command Rate hook state; items = settings on the custom page (null when it is not ready).</summary>
        private void RefreshVoltages(AwardBios award)
        {
            VoltChipsetButton.IsEnabled = false;
            VoltChipsetRestoreButton.IsEnabled = false;
            VoltDdrButton.IsEnabled = false;
            VoltDdrRestoreButton.IsEnabled = false;
            VoltChipsetCard.State = VoltDdrCard.State = VoltAsusVcoreCard.State = CpuNameCard.State = "Award BIOS images only.";
            VoltChipsetCard.Status = VoltDdrCard.Status = VoltAsusVcoreCard.Status = CpuNameCard.Status = PatchStatus.Unavailable;
            VoltAsusVcoreButton.IsEnabled = false;
            VoltAsusVcoreRestoreButton.IsEnabled = false;
            CpuNameBox.IsEnabled = CpuNameButton.IsEnabled = CpuNameXpmButton.IsEnabled = false;
            RefreshClkCtl();
            RefreshMultiplier(award);
            RefreshPlop(award);
            RefreshSplash(award);
            RefreshClassicTabs(award);
            RefreshSelectionBar(award);
            if (award == null || award.SystemModule == null) return;
            var info = VoltageExtensions.DetectChipset(award.SystemModule.GetData(), SafeData(LanguageModule(award)),
                                                       SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F)));
            VoltChipsetCard.State = info.ToString();
            VoltChipsetCard.Status = StatusOf(info.State);
            VoltChipsetButton.IsEnabled = info.State != VoltageExtensions.State.Unsupported;
            VoltChipsetButton.Content = info.State == VoltageExtensions.State.Extended ? "Edit labels..." : "Extend chipset voltage...";
            VoltChipsetRestoreButton.IsEnabled = info.State == VoltageExtensions.State.Extended;

            var ddr = VoltageExtensions.DetectDdr(award.SystemModule.GetData(), SafeData(LanguageModule(award)),
                                                  SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F)));
            VoltDdrCard.State = ddr.ToString();
            VoltDdrCard.Status = StatusOf(ddr.State);
            VoltDdrButton.IsEnabled = ddr.State != VoltageExtensions.State.Unsupported;
            VoltDdrButton.Content = ddr.State == VoltageExtensions.State.Extended ? "Edit labels..." : "Extend DDR voltage...";
            VoltDdrRestoreButton.IsEnabled = ddr.State == VoltageExtensions.State.Extended;

            var vcore = VoltageExtensions.DetectAsusVcore(SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F)));
            VoltAsusVcoreCard.State = vcore.ToString();
            VoltAsusVcoreCard.Status = StatusOf(vcore.State);
            VoltAsusVcoreButton.IsEnabled = vcore.State == VoltageExtensions.State.Stock;
            VoltAsusVcoreRestoreButton.IsEnabled = vcore.State == VoltageExtensions.State.Extended;
            RefreshCpuName();
        }

        private static AwardModule SmmModule(AwardBios award)
        {
            return award == null ? null : award.Modules.FirstOrDefault(m => m.TypeId == MultiplierSmi.SmmModuleId);
        }

        private MultiplierSmi.Info MultiplierInfo(AwardBios award)
        {
            return MultiplierSmi.Detect(SafeData(SmmModule(award)), SafeData(award.Modules.FirstOrDefault(m => m.TypeId == MultiplierSmi.AcpiModuleId)), IsNForce2(award));
        }

        /// <summary>Only nForce2 BIOSes have ROMSIP tables; other Award BIOSes of the time can have the same SMM code.</summary>
        private static bool IsNForce2(AwardBios award) { return award.RomsipOffset >= 0 || award.McpRomsipOffset >= 0; }

        private void RefreshMultiplier(AwardBios award)
        {
            MultiplierButton.IsEnabled = MultiplierSetupButton.IsEnabled = MultiplierRemoveButton.IsEnabled = false;
            MultiplierSetupButton.Content = "Add and set from Setup";
            MultiplierItemButton.IsEnabled = false;
            MultiplierItemButton.Visibility = bios is AmiBios ? Visibility.Collapsed : Visibility.Visible;     // AMI only has the new item
            MultiplierButton.Content = "Add multiplier patch";
            MultiplierCard.State = "Award and AMI BIOS images only.";
            MultiplierCard.Status = PatchStatus.Unavailable;
            if (bios is AmiBios) { RefreshAmiMultiplier(); return; }
            if (award == null) return;
            var info = MultiplierInfo(award);
            MultiplierCard.State = info.ToString();
            MultiplierCard.Status = info.State == MultiplierSmi.State.OtherVersion ? PatchStatus.Update
                : StatusOf(info.State != MultiplierSmi.State.Unsupported, info.State == MultiplierSmi.State.Applied);
            MultiplierButton.IsEnabled = info.CanApply;
            if (info.State == MultiplierSmi.State.OtherVersion) MultiplierButton.Content = "Update multiplier patch";
            MultiplierRemoveButton.IsEnabled = info.CanRemove;
            if (info.State == MultiplierSmi.State.Applied) MultiplierSetupButton.Content = info.Setup != null ? "Don't set from Setup" : "Set from Setup";
            string why = info.Setup != null || award.SystemModule == null ? null : MultiplierPost.Check(award.SystemModule.GetData());
            MultiplierSetupButton.IsEnabled = info.State != MultiplierSmi.State.Unsupported && !info.AcpiUsesIt && award.SystemModule != null && why == null;
            MultiplierItemButton.IsEnabled = MultiplierSetupButton.IsEnabled && (info.Setup == null || !info.Setup.OwnItem);
            if (MultiplierPinsMissing(award, info))
            {
                MultiplierCard.State = "Update needed: with this version the BIOS itself still acts on its multiplier item. On an AN7 a locked CPU could then stop at POST code F1. " + MultiplierCard.State;
                MultiplierCard.Status = PatchStatus.Update;
                MultiplierButton.Content = "Update multiplier patch";
                MultiplierButton.IsEnabled = true;
            }
            else if (info.State == MultiplierSmi.State.Applied && info.Setup != null && MultiplierPost.LineShowsStartup(SafeData(award.SystemModule)))
            {
                MultiplierCard.State = "Update available: the BIOS shows the new MHz, but still the startup multiplier next to it. Only the text changes. " + MultiplierCard.State;
                MultiplierCard.Status = PatchStatus.Update;
                MultiplierButton.Content = "Update multiplier patch";
                MultiplierButton.IsEnabled = true;
            }
            else if (info.State == MultiplierSmi.State.Applied && MultiplierList.HasWrongTexts(SafeData(award.SystemModule), SafeData(ExtModule(award))))
            {
                MultiplierCard.State = "Update needed: with an Athlon XP or Barton the multiplier list in Setup repeats 12.5x and then shows other texts. The choices themselves work. " + MultiplierCard.State;
                MultiplierCard.Status = PatchStatus.Update;
                MultiplierButton.Content = "Update multiplier patch";
                MultiplierButton.IsEnabled = true;
            }
            else if (info.State == MultiplierSmi.State.Applied && info.Setup != null && MultiplierPost.EndsEarly(SafeData(award.SystemModule)))
            {
                MultiplierCard.State = "Update available: if a start hangs with the chosen multiplier after the memory test, a reset doesn't help yet, only a CMOS clear. The update covers the whole startup screen. " + MultiplierCard.State;
                MultiplierCard.Status = PatchStatus.Update;
                MultiplierButton.Content = "Update multiplier patch";
                MultiplierButton.IsEnabled = true;
            }
            else if (info.State == MultiplierSmi.State.Applied && info.Setup != null && !info.Setup.OwnItem && MultiplierListProblem(award) == null)
            {
                MultiplierCard.State = "Update available: the multiplier list in Setup can go up to 24x. After flashing, choose the multiplier again. " + MultiplierCard.State;
                MultiplierCard.Status = PatchStatus.Update;
                MultiplierButton.Content = "Update multiplier patch";
                MultiplierButton.IsEnabled = true;
            }
            if (why != null) MultiplierCard.State += " Setting the multiplier from Setup is not available: " + why;
        }

        /// <summary>Null if the BIOS's own multiplier list can be made longer (ASUS, MSI), otherwise the reason why not.</summary>
        private string MultiplierListProblem(AwardBios award)
        {
            return MultiplierList.Check(SafeData(award.SystemModule), SafeData(LanguageModule(award)), SafeData(ExtModule(award)), award.BootImage(), setup,
                pendingExtension == null ? null : pendingExtension.Settings);
        }

        /// <summary>
        /// Makes the BIOS's own multiplier list longer. Replaces the text module and awardext.rom; the system BIOS stays a copy, sys, for ReplaceMultiplier.
        /// Returns the choice for the longer list. previous = the installed one.
        /// </summary>
        private MultiplierSmi.SetupChoice ExtendMultiplierList(AwardBios award, byte[] sys, MultiplierSmi.SetupChoice previous)
        {
            AwardModule langModule = LanguageModule(award), extModule = ExtModule(award);
            byte[] lang = langModule.GetData(), ext = extModule.GetData();
            var staged = pendingExtension == null ? null : pendingExtension.Settings;
            MultiplierList.Extend(sys, ref lang, ext, award.BootImage(), setup, staged);
            var choice = MultiplierItem.Native(sys, lang, ext, award.BootImage(), AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(award)), staged, previous);
            if (choice == null) throw new InvalidOperationException("The longer multiplier list could not be read back.");
            bios.ReplaceModule(langModule, lang, null);
            bios.ReplaceModule(extModule, ext, null);
            return choice;
        }

        private static AwardModule ExtModule(AwardBios award) { return award.Modules.FirstOrDefault(m => m.TypeId == 0x407F); }

        private bool IsAmiNForce2 { get { return bios is AmiBios && bios.RomsipTablesOffset >= 0; } }

        private void RefreshAmiMultiplier()
        {
            var info = MultiplierSmi.DetectAmi(SafeData(SlabModule()), IsAmiNForce2);
            bool fits = info.State != MultiplierSmi.State.Unsupported;
            string why = fits && info.Setup == null ? cmosMap is AmiSetup ? MultiplierSmi.AmiSetupProblem(SafeData(SlabModule())) ?? (cmosMap as AmiSetup).DefaultsProblem : "the setup of this image could not be read." : null;
            MultiplierCard.State = info + (why == null ? "" : " Setting the multiplier from Setup is not available: " + why);
            if (info.State == MultiplierSmi.State.Applied) MultiplierSetupButton.Content = info.Setup != null ? "Don't set from Setup" : "Set from Setup";
            MultiplierSetupButton.IsEnabled = fits && why == null;
            MultiplierCard.Status = info.State == MultiplierSmi.State.OtherVersion ? PatchStatus.Update : StatusOf(fits, info.State == MultiplierSmi.State.Applied);
            MultiplierButton.IsEnabled = info.CanApply;
            if (info.State == MultiplierSmi.State.OtherVersion) MultiplierButton.Content = "Update multiplier patch";
            MultiplierRemoveButton.IsEnabled = info.CanRemove;
        }

        /// <summary>The patch takes the multiplier from Setup, but the BIOS still sets the CPU's pins from its own multiplier item.</summary>
        private bool MultiplierPinsMissing(AwardBios award, MultiplierSmi.Info info)
        {
            if (info.Setup == null) return false;
            byte[] sys = SafeData(award.SystemModule), ext = SafeData(ExtModule(award)), image = award.BootImage();
            return !MultiplierPins.Kept(sys, ext, image) && (!info.Setup.OwnItem || MultiplierPins.Supported(sys, ext, image));
        }

        /// <summary>The multiplier patch reads this item itself, so it needs no register writes.</summary>
        private bool IsMultiplierItem(SetupItem item)
        {
            var award = bios as AwardBios;
            if (item == null || SmmModule(award) == null) return false;
            var choice = MultiplierInfo(award).Setup;
            return choice != null && item.CmosIndex == choice.Index && (choice.OwnItem ? item.CmosMask == (choice.Mask | choice.Mark) : (item.CmosMask & ~choice.Mask) == 0);
        }

        /// <summary>
        /// After an edit of the Setup items: the multiplier patch follows its item, and moves its mark off a bit that a setting took.
        /// When the item is gone, the startup part goes too and the plain patch stays. Only touches an image whose patch has an item.
        /// </summary>
        private void SyncMultiplierItem()
        {
            var award = bios as AwardBios;
            var module = SmmModule(award);
            if (module == null || award.SystemModule == null || !award.IsModified) return;
            var info = MultiplierInfo(award);
            if (info.State != MultiplierSmi.State.Applied || info.Setup == null) return;
            var undo = MultiplierUndo(award);
            try
            {
                byte[] sys = award.SystemModule.GetData();
                var cmos = AwardSetup.ParseCmos(sys, SafeData(LanguageModule(award)), TweaksMenu.PageModuleOf(award));
                bool own = info.Setup.OwnItem;
                var item = own ? MultiplierItem.Follow(cmos, info.Setup.Index, info.Setup.Mask | info.Setup.Mark) : null;
                if (own && item == null && (liftedExtension ||     // it may be on the extension, which comes back after the edit
                    (pendingExtension != null &&     // staged extension edits come into the image later
                    pendingExtension.Settings.Any(x => !x.IsLabelLine && x.Item.Name.Trim() == MultiplierItem.Label)))) return;
                var choice = !own ? MultiplierItem.Native(sys, SafeData(LanguageModule(award)), SafeData(ExtModule(award)), award.BootImage(), cmos, pendingExtension == null ? null : pendingExtension.Settings, info.Setup)
                    : item == null ? null : MultiplierItem.Choice(item.CmosIndex, item.CmosMask, cmos.Upper);
                if (choice != null && choice.SameAs(info.Setup) && !MultiplierPinsMissing(award, info) && MultiplierPost.IsInstalled(sys, info.Port, choice.MarkIndex, choice.Mark)) return;
                ReplaceMultiplier(award, module, sys, info, choice);
                Log(choice == null ? "Multiplier patch: no Setup item it can use, so nothing is set at startup any more"
                    : string.Format("Multiplier patch: now reads its Setup item at CMOS {0:X2}h/{1:X2}h", choice.Index, choice.Mask));
            }
            catch (Exception ex)
            {
                undo();
                ShowError("Multiplier patch", ex);
            }
        }

        /// <summary>
        /// Puts the current multiplier patch into its modules: with the Setup choice, or without one. sys = the system BIOS to write,
        /// info = the patch as it is now.
        /// </summary>
        private void ReplaceMultiplier(AwardBios award, AwardModule smm, byte[] sys, MultiplierSmi.Info info, MultiplierSmi.SetupChoice choice)
        {
            Patch("Multiplier patch", () => WriteMultiplier(award, smm, sys, info, choice));
        }

        private void WriteMultiplier(AwardBios award, AwardModule smm, byte[] sys, MultiplierSmi.Info info, MultiplierSmi.SetupChoice choice)
        {
            if (info.Setup != null) MultiplierPost.Remove(sys, info.Setup.Tasks);
            if (choice != null)
            {
                choice.Tasks = MultiplierPost.Install(sys, info.Port, choice.MarkIndex, choice.Mark);
                choice.Mhz = MultiplierPost.ClockAt(sys);
            }
            var extModule = ExtModule(award);
            byte[] ext = SafeData(extModule), oldExt = ext == null ? null : (byte[])ext.Clone();
            award.SetMultiplierPins(sys, ext, choice != null && (!choice.OwnItem || MultiplierPins.Supported(sys, ext, award.BootImage())));
            // With the tool's own item the BIOS's has no effect: it is only there without it
            var own = choice != null && choice.OwnItem ? choice : info.Setup != null && info.Setup.OwnItem ? info.Setup : null;
            if (own != null)
            {
                byte[] lang = SafeData(LanguageModule(award));
                MultiplierItem.ShowNative(sys, lang, ext, award.BootImage(), AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(award)), own, own != choice);
            }
            if (oldExt != null && !ext.SequenceEqual(oldExt)) bios.ReplaceModule(extModule, ext, null);
            byte[] old = smm.GetData();
            byte[] data = choice != null ? MultiplierSmi.ApplySetup(old, IsNForce2(award), choice) : MultiplierSmi.Apply(old, IsNForce2(award));
            if (!sys.SequenceEqual(award.SystemModule.GetData())) bios.ReplaceModule(award.SystemModule, sys, null);
            bios.ReplaceModule(smm, data, null);
        }

        /// <summary>Restores what ReplaceMultiplier can change.</summary>
        private Action MultiplierUndo(AwardBios award)
        {
            var undo = SmmModule(award).SaveState() + award.SystemModule.SaveState() + award.SaveBootState();
            foreach (var module in new[] { ExtModule(award), LanguageModule(award) })
                if (module != null) undo += module.SaveState();
            return undo;
        }

        private void MultiplierSetupButton_Click(object sender, RoutedEventArgs e)
        {
            if (bios is AmiBios) { AmiMultiplierSetup(); return; }
            var award = bios as AwardBios;
            if (SmmModule(award) == null) return;
            var info = MultiplierInfo(award);
            if (info.Setup != null) RemoveMultiplierItem(info);
            else AddMultiplierSetup(false);
        }

        private void MultiplierItemButton_Click(object sender, RoutedEventArgs e) { AddMultiplierSetup(true); }

        /// <summary>
        /// The patch that also takes the multiplier from Setup: from the BIOS's own item if it has one, otherwise from a new one. newItem = a new one in any case,
        /// also in place of the BIOS's own item that the patch reads now.
        /// </summary>
        private void AddMultiplierSetup(bool newItem)
        {
            string done = null;
            if (AddMultiplierSetup(newItem, false, ref done) && done != null) Dialogs.Show(this, done, "Multiplier patch");
        }

        /// <summary>around = the Setup extension is off already, a new item needs its place. done = what to tell afterwards. Returns true if the patch was added.</summary>
        private bool AddMultiplierSetup(bool newItem, bool around, ref string done)
        {
            var award = bios as AwardBios;
            var smm = SmmModule(award);
            AwardModule sysModule, langModule;
            byte[] ext;
            if (smm == null || !SetupModules(out sysModule, out langModule, out ext)) return false;
            var info = MultiplierInfo(award);
            if (info.Setup != null && info.Setup.OwnItem) return false;

            // Everything is prepared on copies; the modules are replaced together or not at all
            Action undo = award.SaveBootState();
            try
            {
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                var native = BusyWindow.Run("Multiplier patch", "Looking for the BIOS's own multiplier setting...",
                    () => MultiplierItem.Native(sys, lang, ext, award.BootImage(), setup, pendingExtension == null ? null : pendingExtension.Settings));
                if (native != null && !newItem) { AddNativeMultiplier(award, smm, sys, info, native); return true; }
                if (!around)
                {
                    string text = null;
                    bool added = AroundExtension(() => AddMultiplierSetup(newItem, true, ref text));
                    done = text;
                    return added;
                }
                byte[] oldExt = ext == null ? null : (byte[])ext.Clone();
                var nativeItem = native == null ? null : MultiplierItem.NativeItem(setup, native);
                string nativeName = nativeItem == null ? null : nativeItem.Name.Trim().TrimStart('-', ' ');
                if (info.Setup != null) MultiplierList.Restore(sys, ref lang, ext);     // the BIOS's own list goes back to what it was
                var st = TweaksMenu.Detect(sys, lang);
                bool relocate = st.Unsupported == null && !st.Relocated && !st.BlanksOnly;
                string nl = Environment.NewLine;
                if (!Dialogs.Confirm(this, "Set the multiplier from Setup",
                        "Adds '" + MultiplierItem.Label + "' (Auto, 5x to 24x) to Setup. The BIOS switches to the chosen multiplier during startup, before Setup opens and before Windows. Auto leaves the CPU as it is." + nl + nl +
                        (nativeName != null
                            ? "It takes the place of the BIOS's own '" + nativeName + "', which is hidden and no longer has any effect. 'Don't set from Setup' takes the new setting out and brings the BIOS's own one back."
                            : "If this BIOS also has a multiplier setting of its own, leave that one at the CPU's stock multiplier or 'Default'. A locked CPU may not start with another one there.") + nl + nl +
                        "If a start hangs right after the switch, the next one skips it, so you can pick another value in Setup. A multiplier that only fails later, in Windows, has to be changed in Setup." + nl + nl +
                        MultiplierTested +
                        (!relocate ? "" : nl + nl + "This BIOS has no room for new Setup items yet. " + (st.ExtraRange ? ExtraRangeNotice(st) :
                            string.Format("Make room copies the main menu item range (F000:{0:X4}-{1:X4}) to the free area at F000:{2:X4} and moves the references to it. " +
                                          "Before flashing, boot the current BIOS to DOS and check that 'debug' > '{3}' shows only zeros: that area must be unused at run time.",
                                          st.RangeStart, st.RangeEnd, st.FreeStart, st.DebugCommand))),
                        relocate ? "Make room and add" : "Add", "Cancel")) return false;
                int index = 0, mask = 0;
                string page = null;
                Patch("Multiplier patch", () =>
                {
                    page = MultiplierItem.Add(sys, ref lang, ext, setup, pendingExtension == null ? null : pendingExtension.Settings, relocate, out index, out mask, nativeItem);
                    var choice = MultiplierItem.Choice(index, mask, setup.Upper);
                    var rom = ReadTableRom();
                    foreach (var m in new[] { sysModule, langModule, smm }.Concat(award.Modules.Where(m => m.TypeId == 0x407F))) undo += m.SaveState();
                    if (rom != null) SyncSetup(rom, sys, ref lang);
                    bios.ReplaceModule(langModule, lang, null);
                    if (ext != null && !ext.SequenceEqual(oldExt)) bios.ReplaceModule(award.Modules.First(m => m.TypeId == 0x407F), ext, null);
                    WriteMultiplier(award, smm, sys, info, choice);
                });
                if (!FitMultiplier(award, smm, ref undo)) return false;
                Log(string.Format("Multiplier patch with Setup item '{0}' (CMOS {1:X2}h/{2:X2}h) added, item on {3}{4}", MultiplierItem.Label, index, mask, page,
                    relocate ? ", after making room for Setup items" : "") + (nativeName != null ? ", '" + nativeName + "' hidden" : ""));
                done = "Added '" + MultiplierItem.Label + "' to " + page + ", set to Auto. You can move it to another page in the Setup editor.";
            }
            catch (Exception ex)
            {
                undo();
                ShowError("Multiplier patch", ex);
                return false;
            }
            finally { RefreshAll(); }
            return true;
        }

        private const string MultiplierTested = "Tested on an Abit AN7 with a locked Barton. On other boards it was only simulated so far. Keep a way to reflash the chip at hand.";

        /// <summary>The BIOS's own multiplier item also sets a locked CPU: no Setup record changes, only the SMM module and the POST hook.</summary>
        private void AddNativeMultiplier(AwardBios award, AwardModule smm, byte[] sys, MultiplierSmi.Info info, MultiplierSmi.SetupChoice choice)
        {
            string nl = Environment.NewLine;
            var item = MultiplierItem.NativeItem(setup, choice);
            string name = item.Name.Trim().TrimStart('-', ' ');
            var defaults = TweaksMenu.ReadDefaults(sys, item.Offset);
            var options = TweaksMenu.ReadItem(sys, SafeData(LanguageModule(award)), item.Offset).Options;
            int at = (defaults[1] ?? 0) - item.Min;
            string standard = at >= 0 && at < options.Count ? options[at].Trim() : "";
            // Where the BIOS's own item can be off, the CPU then keeps its multiplier. ASUS has a separate item for that
            string off = options.FirstOrDefault(o => MultiplierItem.Fid(o) == MultiplierSmi.NoFid);
            bool menu = (choice.Mask & ~item.CmosMask) != 0;
            bool longer = MultiplierListProblem(award) == null;
            string counts = menu ? "It only counts while the item before it, 'CPU Frequency Multiple Setting' on a stock BIOS, is on Menu. On Auto the CPU keeps its own multiplier."
                : off != null ? "On '" + off.Trim() + "' the CPU keeps its own multiplier."
                : "It counts from the first start on: the CPU then runs at whatever '" + name + "' is set to, also after loading the defaults ('" + standard + "').";
            if (!Dialogs.Confirm(this, "Set the multiplier from Setup",
                    "'" + name + "' in Setup will also work on a multiplier-locked CPU. The BIOS switches to it during startup, before Setup opens and before Windows. " +
                    "The board no longer sets the CPU's multiplier pins from it. An unlocked CPU also starts with its stock multiplier and is then switched." + nl + nl +
                    counts + nl + nl +
                    (longer ? "The BIOS's own list ends at " + options.Last().Trim().TrimStart('x', ' ').Split('/')[0].Trim('x', ' ').Replace(".0", "") + "x. It gets all multipliers from 5x to 24x. After flashing, set the multiplier again: the old setting is not carried over." + nl + nl : "") +
                    "If a start hangs right after the switch, the next one keeps the CPU's own multiplier, so you can pick another value in Setup. A multiplier that only fails later has to be changed in Setup." + nl + nl +
                    MultiplierTested, "Add", "Cancel")) return;
            Action undo = MultiplierUndo(award);
            try
            {
                if (longer) choice = ExtendMultiplierList(award, sys, null);
                ReplaceMultiplier(award, smm, sys, info, choice);
                if (!FitMultiplier(award, smm, ref undo)) return;
                Log(string.Format("Multiplier patch now takes the multiplier from '{0}' (CMOS {1:X2}h/{2:X2}h, mark {3:X2}h/{4:X2}h)", name, choice.Index, choice.Mask, choice.MarkIndex, choice.Mark) + (longer ? ", list extended to 24x" : ""));
            }
            catch (Exception ex)
            {
                undo();
                ShowError("Multiplier patch", ex);
            }
            RefreshAll();
        }

        /// <summary>
        /// Drops the startup part. The BIOS's own item stays; the tool's item is taken out with the Setup editor's own checks, and SyncMultiplierItem does the rest. Returns true if it is still there.
        /// </summary>
        private bool RemoveMultiplierItem(MultiplierSmi.Info info)
        {
            var award = (AwardBios)bios;
            if (!info.Setup.OwnItem)
            {
                var smm = SmmModule(award);
                Action undo = MultiplierUndo(award);
                try
                {
                    byte[] sys = award.SystemModule.GetData();
                    bool shorter = MultiplierList.IsLong(sys, SafeData(LanguageModule(award)), SafeData(ExtModule(award)));
                    if (shorter)
                    {
                        // Without the patch the BIOS's own code reads the item again, which only knows its own list
                        AwardModule langModule = LanguageModule(award), extModule = ExtModule(award);
                        byte[] lang = langModule.GetData(), ext = extModule.GetData();
                        MultiplierList.Restore(sys, ref lang, ext);
                        bios.ReplaceModule(langModule, lang, null);
                        bios.ReplaceModule(extModule, ext, null);
                    }
                    ReplaceMultiplier(award, smm, sys, info, null);
                    if (!FitMultiplier(award, smm, ref undo, "multiplier list")) return true;
                    Log("Multiplier patch: no longer takes the multiplier from Setup at startup" + (shorter ? ", the list is the BIOS's own one again" : ""));
                    if (shorter)
                        Dialogs.Show(this, "The multiplier list in Setup is back to the BIOS's own one. It doesn't know the saved setting, so load the Setup defaults after flashing.", "Multiplier patch");
                }
                catch (Exception ex)
                {
                    undo();
                    ShowError("Multiplier patch", ex);
                }
                RefreshAll();
                return MultiplierInfo(award).Setup != null;
            }
            var item = MultiplierItem.Find(setup, info.Setup.Index, info.Setup.Mask | info.Setup.Mark);
            if (item != null && item.IsExtension)
                Dialogs.Show(this, "The item is on the Setup extension page (" + item.ExtensionPath + "). Remove it there first.", "Multiplier patch");
            else if (item != null) AroundExtension(() => RemoveSetupItem(item.Offset, this));
            else RefreshAll();
            return MultiplierInfo((AwardBios)bios).Setup != null;
        }

        private void MultiplierButton_Click(object sender, RoutedEventArgs e) { MultiplierPatch(true); }

        private void MultiplierRemoveButton_Click(object sender, RoutedEventArgs e) { MultiplierPatch(false); }

        /// <summary>Adds "CPU Multiplier" to the setup pages of an AMI BIOS, with the patch that reads it, or takes the item out again.</summary>
        private void AmiMultiplierSetup()
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return;
            var info = MultiplierSmi.DetectAmi(SafeData(SlabModule()), IsAmiNForce2);
            if (info.Setup != null)
            {
                RemoveAmiMultiplierItem(info);
                return;
            }
            string nl = Environment.NewLine;
            if (!Dialogs.Confirm(this, "Set the multiplier from Setup",
                    "Adds '" + MultiplierItem.Label + "' (Auto, 5x to 24x) to Setup. The BIOS switches to the chosen multiplier during startup, before Setup opens and before Windows. Auto leaves the CPU as it is." + nl + nl +
                    "If a start hangs right after the switch, the next one skips it, so you can pick another value in Setup. A multiplier that only fails later, in Setup or in Windows, has to be changed in Setup or by clearing CMOS. Set a Vcore that suits the multiplier first." + nl + nl +
                    "The switch itself works on an Abit AN7. On AMI BIOSes it only ran in an emulator so far, with the BIOS's own startup code. Keep a way to reflash the chip at hand.", "Add", "Cancel")) return;
            amiSetup = AmiSetupWithRoom(100);       // a list with 31 options takes 75 bytes
            if (amiSetup == null) return;
            AmiSetupPage page = null;
            if (ApplyAmiEdit("multiplier patch", s => MultiplierItem.AddAmi(s, out page)))
                Dialogs.Show(this, "Added '" + MultiplierItem.Label + "' to " + page.Title + ", set to Auto. You can move it to another page in the Setup editor.", "Multiplier patch");
        }

        /// <summary>Takes the item out of setup. The plain patch stays. Returns true if that worked.</summary>
        private bool RemoveAmiMultiplierItem(MultiplierSmi.Info info)
        {
            return ApplyAmiEdit("multiplier patch", s =>
            {
                var item = MultiplierItem.FindAmi(s, info.Setup);
                if (item == null) throw new InvalidOperationException("The item '" + MultiplierItem.Label + "' is not in Setup.");
                var page = s.Pages.FirstOrDefault(p => p.Lines.Any(l => l.Item == item));
                if (page == null) throw new InvalidOperationException("'" + MultiplierItem.Label + "' is not on a setup page. Show it on one in the Setup editor first.");
                return s.DeleteSettings(page, page.Lines.Where(l => l.Item == item).ToList());
            });
        }

        private void AmiMultiplierPatch(bool add)
        {
            var slab = SlabModule();
            if (slab == null) return;
            var info = MultiplierSmi.DetectAmi(slab.GetData(), IsAmiNForce2);
            if (!add && info.Setup != null && !RemoveAmiMultiplierItem(info)) return;
            slab = SlabModule();
            try
            {
                byte[] old = slab.GetData();
                byte[] data = Patch("Multiplier patch", () =>
                {
                    var changed = add ? MultiplierSmi.ApplyAmi(old, IsAmiNForce2, info.Setup) : MultiplierSmi.RemoveAmi(old, IsAmiNForce2);
                    bios.ReplaceModule(slab, changed, null);
                    return changed;
                });
                Log(string.Format(add ? "Multiplier patch added to {0} ({1:N0} -> {2:N0} bytes)" : "Multiplier patch removed from {0} ({1:N0} -> {2:N0} bytes)",
                    slab.Name, old.Length, data.Length));
            }
            catch (Exception ex)
            {
                ShowError("Multiplier patch", ex);
                return;
            }
            RefreshAll();
        }

        private void MultiplierPatch(bool add)
        {
            if (bios is AmiBios) { AmiMultiplierPatch(add); return; }
            var award = bios as AwardBios;
            var module = SmmModule(award);
            if (module == null) return;
            var info = MultiplierInfo(award);
            if (add && info.Setup != null)      // an update keeps the Setup item
            {
                Action back = MultiplierUndo(award);
                try
                {
                    byte[] sys = award.SystemModule.GetData();
                    var extModule = ExtModule(award);
                    byte[] ext = SafeData(extModule);
                    bool texts = MultiplierList.HasWrongTexts(sys, ext);
                    if (texts)
                    {
                        MultiplierList.FixTexts(sys, ext);
                        bios.ReplaceModule(extModule, ext, null);
                    }
                    bool longer = !info.Setup.OwnItem && MultiplierListProblem(award) == null;
                    ReplaceMultiplier(award, module, sys, info, longer ? ExtendMultiplierList(award, sys, info.Setup) : info.Setup);
                    if (!FitMultiplier(award, module, ref back)) return;
                    Log("Multiplier patch updated, it still takes the multiplier from Setup" + (longer ? ". The list now goes up to 24x" : "") + (texts ? ". The list shows its own texts on every CPU" : ""));
                }
                catch (Exception ex)
                {
                    back();
                    ShowError("Multiplier patch", ex);
                }
                RefreshAll();
                return;
            }
            if (info.Setup != null && RemoveMultiplierItem(info)) return;
            Action undo = module.SaveState();
            try
            {
                byte[] old = module.GetData();
                byte[] data = Patch("Multiplier patch", () =>
                {
                    var changed = add ? MultiplierSmi.Apply(old, IsNForce2(award))
                                      : MultiplierSmi.Remove(old, SafeData(award.Modules.FirstOrDefault(m => m.TypeId == MultiplierSmi.AcpiModuleId)), IsNForce2(award));
                    bios.ReplaceModule(module, changed, null);
                    return changed;
                });
                if (add && !FitMultiplier(award, module, ref undo)) return;
                Log(string.Format(add ? "Multiplier patch added to {0} ({1:N0} -> {2:N0} bytes)" : "Multiplier patch removed from {0} ({1:N0} -> {2:N0} bytes)",
                    module.Name, old.Length, data.Length));
            }
            catch (Exception ex)
            {
                undo();
                ShowError("Multiplier patch", ex);
                return;
            }
            RefreshAll();
        }

        /// <summary>The change or the save doesn't fit into the image: asks before modules are packed tighter.</summary>
        private bool AskRepack(int needed, IList<string> packed)
        {
            if (!Dispatcher.CheckAccess()) return Dispatcher.Invoke(() => AskRepack(needed, packed));
            // working copies of the open image don't ask again
            var choice = (bios as AwardBios)?.Repacking;
            if (choice?.Allowed == true) return true;
            var cursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = null;
            try
            {
                bool yes = Dialogs.Confirm(BusyWindow.Front() ?? this, "Not enough free space",
                    string.Format("This needs {0:N0} more bytes than the image has free. It fits if modules are packed tighter:\n\n{1}\n\n", needed, string.Join("\n", packed)) +
                    "Their contents stay the same, only the compression changes. The answer holds for this image until it is closed.", "Pack tighter", "Cancel");
                if (yes && choice != null) choice.Allowed = true;
                return yes;
            }
            finally { Mouse.OverrideCursor = cursor; }
        }

        /// <summary>
        /// After the patch went in: if the image is too full now, asks before modules are packed tighter. undo grows with what is
        /// changed; false = cancelled, everything is undone. Throws if it can't fit.
        /// </summary>
        private bool FitMultiplier(AwardBios award, AwardModule module, ref Action undo, string what = "multiplier patch")
        {
            var packed = new List<string>();
            if (award.FreeSpace < 0)
            {
                // Try both ways first, so the question can say what each of them gives
                int needed = -award.FreeSpace, missing = 0, freeAfter = 0, freeAll = 0;
                var rest = new List<string>();
                Action unpack, unpackRest = null;
                Mouse.OverrideCursor = Cursors.Wait;
                try
                {
                    const string Packing = "Making room", Trying = "Trying how much smaller the modules can be packed...";
                    unpack = BusyWindow.Run(Packing, Trying, () => award.MakeRoom(module, packed, out missing));
                    if (unpack != null)
                    {
                        undo = unpack + undo;
                        freeAfter = award.FreeSpace;
                        unpackRest = BusyWindow.Run(Packing, Trying, () => award.PackAll(rest));
                        undo = unpackRest + undo;
                        freeAll = award.FreeSpace;
                    }
                }
                finally { Mouse.OverrideCursor = null; }
                if (unpack == null)
                    throw new InvalidOperationException(string.Format("Not enough free space in the image: {0:N0} more bytes are needed, even with all modules packed tighter.", missing));

                var choices = new List<DialogChoice>
                {
                    new DialogChoice("Repack only what's needed", MessageBoxResult.Yes, ChoiceStyle.Primary)
                    {
                        IsDefault = true,
                        Description = string.Format("{0}. Leaves {1:N0} bytes free.", string.Join("; ", packed), freeAfter)
                    }
                };
                if (freeAll > freeAfter)
                    choices.Add(new DialogChoice("Pack all modules tighter", MessageBoxResult.No)
                    {
                        Description = string.Format("Also repacks {0}. Leaves {1:N0} bytes free.",
                            string.Join(", ", rest.Select(x => x.Substring(0, x.IndexOf(", ")))), freeAll)
                    });
                choices.Add(DialogChoice.Cancel());
                var choice = Dialogs.Ask(this, DialogKind.Question, "Not enough free space",
                    string.Format("The {1} needs {0:N0} more bytes than this image has free. It fits if modules are packed tighter. ", needed, what) +
                    "Their contents stay the same, only the compression changes. Cancel leaves the image as it is.", null, choices.ToArray());
                if (choice == MessageBoxResult.Yes) unpackRest();
                else if (choice == MessageBoxResult.No) packed.AddRange(rest);
                else
                {
                    undo();
                    Log(char.ToUpper(what[0]) + what.Substring(1) + " cancelled, nothing was changed");
                    return false;
                }
            }
            foreach (string line in packed) Log("Packed tighter: " + line + ", contents unchanged");
            return true;
        }

        /// <summary>The part that holds the CLK_CTL table: the system BIOS (Award) or SLAB (AMI).</summary>
        private BiosModule ClkCtlModule()
        {
            var award = bios as AwardBios;
            if (award != null) return award.SystemModule;
            return SlabModule();
        }

        /// <summary>The part with the BIOS code of an AMI image, otherwise null.</summary>
        private AmiModule SlabModule()
        {
            var ami = bios as AmiBios;
            return ami == null ? null : ami.Modules.FirstOrDefault(m => m.PartId == 0x1B);
        }

        private void RefreshClkCtl()
        {
            ClkCtl.Info info;
            try { info = ClkCtl.Detect(SafeData(ClkCtlModule())); }
            catch (Exception) { info = new ClkCtl.Info(); }
            ClkCtlCard.State = info.ToString();
            ClkCtlCard.Status = StatusOf(info.Found, info.Found && info.CanRestore && !info.IsStock);
            ClkCtlButton.IsEnabled = info.Found;
            ClkCtlRestoreButton.IsEnabled = info.CanRestore && !info.IsStock;
        }

        private void ClkCtlButton_Click(object sender, RoutedEventArgs e)
        {
            var module = ClkCtlModule();
            if (module == null) return;
            var info = ClkCtl.Detect(module.GetData());
            if (!info.Found) return;
            var dlg = new ClkCtlDialog(info, values =>
            {
                try
                {
                    byte[] sys = (byte[])module.GetData().Clone();
                    var log = ClkCtl.Write(sys, values);
                    if (log.Count == 0) return true;
                    Patch("CPU clock control", () => bios.ReplaceModule(module, sys, null));
                    foreach (var l in log) Log("CLK_CTL: " + l);
                    return true;
                }
                catch (Exception ex)
                {
                    ShowError("CLK_CTL", ex);
                    return false;
                }
            }) { Owner = this };
            if (dlg.ShowDialog() == true) RefreshAll();
        }

        private void ClkCtlRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            var module = ClkCtlModule();
            if (module == null) return;
            try
            {
                byte[] sys = (byte[])module.GetData().Clone();
                var log = ClkCtl.Restore(sys);
                if (log.Count == 0) return;
                Patch("CPU clock control", () => bios.ReplaceModule(module, sys, null));
                foreach (var l in log) Log("CLK_CTL restore: " + l);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("CLK_CTL", ex);
            }
        }

        private BiosInfoField CpuNameField()
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return null;
            try { return BiosInfo.Read(award.SystemModule.GetData(), null).FirstOrDefault(f => f.Key == "cpuname"); }
            catch (Exception) { return null; }
        }

        private void RefreshCpuName()
        {
            var f = CpuNameField();
            CpuNameBox.IsEnabled = CpuNameButton.IsEnabled = f != null;
            CpuNameXpmButton.IsEnabled = f != null && f.MaxLength >= BiosInfo.AthlonXpMName.Length && f.Value != BiosInfo.AthlonXpMName;
            CpuNameBox.Text = f != null ? f.Value : "";
            CpuNameCard.Status = StatusOf(f != null, false);
            CpuNameCard.State = f == null ? "No CPU name table found (Award nForce2 BIOSes have it in E000)." : string.Format("At {0}, {1} characters: '{2}'", f.Where, f.MaxLength, f.Value);
        }

        private void CpuNameButton_Click(object sender, RoutedEventArgs e)
        {
            ApplyCpuName(CpuNameBox.Text ?? "");
        }

        private void CpuNameXpmButton_Click(object sender, RoutedEventArgs e)
        {
            ApplyCpuName(BiosInfo.AthlonXpMName);
        }

        private void ApplyCpuName(string name)
        {
            var award = bios as AwardBios;
            var f = CpuNameField();
            if (award == null || f == null) return;
            try
            {
                f.Value = name;
                byte[] sys = (byte[])award.SystemModule.GetData().Clone();
                var log = BiosInfo.Write(sys, null, new List<BiosInfoField> { f });
                if (log.Count == 0) return;
                Patch("CPU name", () => bios.ReplaceModule(award.SystemModule, sys, null));
                foreach (var l in log) Log("CPU name: " + l);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("CPU name", ex);
            }
        }

        #region Plop Boot Manager

        private string PlopDir { get { return Path.Combine(libraryDir, "Plop"); } }

        private PlopRom.Template plopTemplate;
        private string plopTemplatePath;

        /// <summary>The ROM header and decoder from plpbtrom.c in Library\Plop, or null.</summary>
        private PlopRom.Template PlopTemplate()
        {
            string src = PlopRom.FindSource(PlopDir);
            if (src == null) return null;
            if (plopTemplate == null || plopTemplatePath != src)
            {
                plopTemplate = PlopRom.ReadTemplate(src);
                plopTemplatePath = src;
            }
            return plopTemplate;
        }

        private BiosModule FindPlopModule()
        {
            if (bios == null) return null;
            var matches = bios.AllModules.Where(IsPciRomModule).Where(m => PlopRom.IsPlop(SafeData(m))).Take(2).ToList();
            if (matches.Count > 1) throw new InvalidOperationException("Multiple Plop ROMs found. Remove the unwanted copy on the PCI ROMs tab before editing.");
            return matches.FirstOrDefault();
        }

        private bool PlopOnLan(BiosModule module)
        {
            var pci = module == null ? null : bios.GetOptionRomInfo(module);
            return pci != null && PlopRom.IsLanTarget(pci.VendorId, pci.DeviceId, SafeData(module));
        }

        private void RefreshPlop(AwardBios award)
        {
            PlopButton.IsEnabled = PlopLabelButton.IsEnabled = false;
            PlopButton.Content = "Add Plop...";
            PlopCard.State = "Award BIOS images only.";
            PlopCard.Status = PatchStatus.Unavailable;
            if (award == null) return;
            try
            {
                PlopButton.IsEnabled = true;
                var lines = new List<string>();
                PlopRom.Template t = null;
                try { t = PlopTemplate(); } catch (Exception ex) { lines.Add("plpbtrom.c: " + ex.Message); }
                var m = FindPlopModule();
                if (m != null)
                {
                    var info = PlopRom.Inspect(m.GetData(), t);
                    PlopButton.Content = "Edit Plop...";
                    lines.Add(string.Format("In this BIOS: {0}, PCI {1:X4}:{2:X4}, {3}{4}", m.Name, info.VendorId, info.DeviceId,
                        info.Compressed ? "compressed" : (info.Payload != null ? "uncompressed" : "not readable without plpbtrom.c"),
                        info.Config != null ? ". " + info.Config.Describe() : ""));
                }
                else lines.Add("No Plop ROM in this BIOS.");
                int n = PlopRom.FindPayloads(PlopDir).Count;
                PlopCard.Status = m != null ? PatchStatus.Applied : t == null || n == 0 ? PatchStatus.NotReady : PatchStatus.Available;
                if (t == null || n == 0) lines.Add("Library\\Plop needs the plpbtrom-0.6 download (plpbtrom.c and plpbtrom.bin) to build a ROM.");

                byte[] lang = SafeData(LanguageModule(award));
                int w;
                bool lanItem = PlopRom.FindLanRomItem(lang, false).Count > 0, plopItem = PlopRom.FindLanRomItem(lang, true).Count > 0;
                if (lanItem && PlopOnLan(m)) lines.Add("Setup item 'LAN Boot ROM' switches the ROM.");
                if (plopItem) lines.Add("Setup item 'PlopBoot ROM' switches the ROM.");
                if (PlopRom.FindBootLabel(lang, PlopRom.LanLabel, out w) >= 0)
                {
                    PlopLabelButton.Content = "Labels: LAN -> Plop";
                    PlopLabelButton.IsEnabled = w >= PlopRom.PlopLabel.Length;
                    lines.Add("Boot device list: 'LAN'" + (HasNativeUsbBoot(lang) ? "; this BIOS also boots USB itself (USB-HDD)." : "."));
                }
                else if (PlopRom.FindBootLabel(lang, PlopRom.PlopLabel, out w) >= 0)
                {
                    PlopLabelButton.Content = "Labels: Plop -> LAN";
                    PlopLabelButton.IsEnabled = true;
                    lines.Add("Boot device list: the LAN entry is named 'USB (Plop)'.");
                }
                else
                {
                    lines.Add("No LAN entry found in the boot device list.");
                    if (lanItem || plopItem) { PlopLabelButton.Content = lanItem ? "Labels: LAN -> Plop" : "Labels: Plop -> LAN"; PlopLabelButton.IsEnabled = true; }
                }
                if (!PlopOnLan(m) && !plopItem && PlopRom.FindBootLabel(lang, PlopRom.PlopLabel, out w) < 0)
                    PlopLabelButton.IsEnabled = false;
                PlopCard.State = string.Join(" ", lines);
            }
            catch (Exception ex)
            {
                PlopCard.State = "Plop: " + ex.Message;
            }
        }

        private static bool HasNativeUsbBoot(byte[] lang)
        {
            return lang != null && System.Text.Encoding.ASCII.GetString(lang).IndexOf("USB-HDD", StringComparison.Ordinal) >= 0;
        }

        private void PlopButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null) return;
            try
            {
                var t = PlopTemplate();
                var existing = FindPlopModule();
                var info = existing != null ? PlopRom.Inspect(existing.GetData(), t) : null;

                var sources = new List<PlopDialog.Source>();
                if (info != null && info.Payload != null)
                    sources.Add(new PlopDialog.Source { Label = "The boot manager in this BIOS (" + existing.Name + ")", Data = info.Payload });
                foreach (var p in PlopRom.FindPayloads(PlopDir))
                {
                    string rel = p.StartsWith(PlopDir, StringComparison.OrdinalIgnoreCase) ? p.Substring(PlopDir.Length).TrimStart('\\', '/') : p;
                    byte[] data = File.ReadAllBytes(p);
                    if (sources.Any(x => x.Path != null && x.Data.SequenceEqual(data))) continue;   // the same file in the Linux/Windows folders
                    sources.Add(new PlopDialog.Source { Label = "Library\\Plop\\" + rel, Path = p, Data = data });
                }
                if (t == null || sources.Count == 0)
                {
                    Dialogs.Show(this, "The tool builds the Plop ROM from Plop's own downloads. Put plpbtrom-0.6.zip (and optionally plpbt-5.0.15.zip and plpcfgbt-0.11.zip) from www.plop.at, unzipped, in:\n\n" +
                        PlopDir + "\n\nIt needs plpbtrom.c (the ROM header, in plpbtrom-0.6\\src) and a plpbtrom.bin.", "Plop Boot Manager");
                    return;
                }

                var targets = new List<PlopDialog.Target>();
                int pick = -1;
                if (existing != null)
                {
                    targets.Add(new PlopDialog.Target { Label = string.Format("Keep on {0:X4}:{1:X4} ({2})", info.VendorId, info.DeviceId, existing.Name), VendorId = info.VendorId, DeviceId = info.DeviceId, Module = existing });
                    pick = 0;
                }
                foreach (var m in bios.AllModules.Where(IsPciRomModule))
                {
                    if (m == existing) continue;
                    var ri = bios.GetOptionRomInfo(m);
                    if (ri == null || !ri.IsPci) continue;
                    bool nic = PlopRom.IsLanTarget(ri.VendorId, ri.DeviceId, SafeData(m));
                    if (pick < 0 && nic) pick = targets.Count;
                    targets.Add(new PlopDialog.Target { Label = string.Format("Replace {0}: {1:X4}:{2:X4} {3}{4}", m.Name, ri.VendorId, ri.DeviceId, ri.Title ?? "", nic ? " (LAN, recommended)" : ""), VendorId = ri.VendorId, DeviceId = ri.DeviceId, Module = m });
                }
                foreach (var d in Nforce2Devices)
                {
                    if (targets.Any(x => x.VendorId == 0x10DE && x.DeviceId == d.Key)) continue;
                    targets.Add(new PlopDialog.Target { Label = string.Format("Add for the {0} (10DE:{1:X4}), experimental", d.Value, d.Key), VendorId = 0x10DE, DeviceId = d.Key });
                }

                if (existing != null && !targets.Any(x => x.VendorId == 0x10DE && x.DeviceId == 0x0066))
                    targets.Add(new PlopDialog.Target { Label = "Move to nForce2 LAN (10DE:0066, if present)", VendorId = 0x10DE, DeviceId = 0x0066 });
                foreach (var target in targets)
                    target.IsLan = PlopRom.IsLanTarget(target.VendorId, target.DeviceId, SafeData(target.Module as BiosModule));
                byte[] lang = SafeData(LanguageModule(award));
                int w;
                bool hasLan = PlopRom.FindBootLabel(lang, PlopRom.LanLabel, out w) >= 0 && w >= PlopRom.PlopLabel.Length;
                bool named = !hasLan && PlopRom.FindBootLabel(lang, PlopRom.PlopLabel, out w) >= 0;
                string renameText = hasLan ? "Name the 'LAN' boot device 'USB (Plop)' (First/Second/Third Boot Device)"
                    : named ? "The LAN boot device is already named 'USB (Plop)'" : "No 'LAN' entry in the boot device list to rename";

                bool hasItem = PlopRom.FindLanRomItem(lang, false).Count > 0;
                string itemText = hasItem ? "Rename 'LAN Boot ROM' to 'PlopBoot ROM' (the setup switch that loads Plop; as in X1)"
                    : PlopRom.FindLanRomItem(lang, true).Count > 0 ? "The setup item is already named 'PlopBoot ROM'" : "No 'LAN Boot ROM' setup item in this BIOS (rename it in the Setup editor if you like)";
                var dlg = new PlopDialog(t, sources, info, targets, Math.Max(0, pick), renameText, hasLan, hasLan && !HasNativeUsbBoot(lang), itemText, hasItem, r => ApplyPlop(award, r)) { Owner = this };
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                ShowError("Plop Boot Manager", ex);
            }
        }

        private bool ApplyPlop(AwardBios award, PlopDialog.Result r)
        {
            try
            {
                var existing = FindPlopModule();
                var module = r.Target.Module as BiosModule;
                if (existing != null && module != existing &&
                    !Confirm("Move Plop to the selected device? This removes the previous Plop installation. Any ROM previously replaced by Plop cannot be restored automatically.", "Move Plop"))
                    return false;
                Patch("Plop Boot Manager", () => PlopRom.Install(award, existing, module, r.Rom, LanguageModule(award), r.RenameBootLabel, r.RenameLanRomItem));
                Log(string.Format("Plop Boot Manager installed for {0:X4}:{1:X4}, {2} bytes ({3}). {4}",
                    r.Target.VendorId, r.Target.DeviceId, r.Rom.Length, r.SourceLabel, r.Config.Describe()));
                RefreshAll();
                return true;
            }
            catch (Exception ex)
            {
                ShowError("Put Plop in BIOS", ex);
                return false;
            }
        }

        private void PlopLabelButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            var langModule = award != null ? LanguageModule(award) : null;
            if (langModule == null) return;
            try
            {
                byte[] lang = langModule.GetData();
                int w;
                bool toPlop = PlopRom.FindBootLabel(lang, PlopRom.LanLabel, out w) >= 0 || (PlopRom.FindBootLabel(lang, PlopRom.PlopLabel, out w) < 0 && PlopRom.FindLanRomItem(lang, false).Count > 0);
                if (!PlopOnLan(FindPlopModule())) toPlop = false;
                byte[] r = toPlop ? PlopRom.RenameBootLabel(lang, PlopRom.LanLabel, PlopRom.PlopLabel) : PlopRom.RenameBootLabel(lang, PlopRom.PlopLabel, PlopRom.LanLabel);
                if (r != null) { lang = r; Log(toPlop ? "Boot device list: 'LAN' renamed 'USB (Plop)'." : "Boot device list: 'USB (Plop)' renamed back to 'LAN'."); }
                byte[] r2 = PlopRom.RenameLanRomItem(lang, toPlop);
                if (r2 != null) { lang = r2; Log(toPlop ? "Setup item 'LAN Boot ROM' renamed 'PlopBoot ROM'." : "Setup item 'PlopBoot ROM' renamed back to 'LAN Boot ROM'."); }
                if (r == null && r2 == null) return;
                Patch("Boot device label", () => bios.ReplaceModule(langModule, lang, null));
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Boot device label", ex);
            }
        }

        #endregion

        private void VoltAsusVcoreButton_Click(object sender, RoutedEventArgs e) { AsusVcorePatch(true); }

        private void VoltAsusVcoreRestoreButton_Click(object sender, RoutedEventArgs e) { AsusVcorePatch(false); }

        private void AsusVcorePatch(bool unlock)
        {
            var award = bios as AwardBios;
            var extModule = award != null ? award.Modules.FirstOrDefault(m => m.TypeId == 0x407F) : null;
            if (extModule == null) return;
            try
            {
                byte[] ext = (byte[])extModule.GetData().Clone();
                var log = Patch("CPU Vcore", () =>
                {
                    var lines = unlock ? VoltageExtensions.PatchAsusVcore(ext) : VoltageExtensions.RestoreAsusVcore(ext);
                    bios.ReplaceModule(extModule, ext, null);
                    return lines;
                });
                LogLines(log);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("CPU Vcore", ex);
            }
        }

        private void VoltDdrButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null) return;
            try
            {
                var sysModule = award.SystemModule;
                var langModule = LanguageModule(award);
                var extModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                byte[] sys = sysModule.GetData(), lang = langModule.GetData(), ext = extModule.GetData();
                var info = VoltageExtensions.DetectDdr(sys, lang, ext);
                bool extended = info.State == VoltageExtensions.State.Extended;
                var current = extended ? info.Labels : (IList<string>)VoltageExtensions.DefaultDdrLabels;
                var dlg = new PickDialog(extended ? info.ItemName + " labels" : "Extend " + info.ItemName,
                    "The 7 labels shown in setup, separated by commas. Steps 5-7 are new register codes; check the voltage with a meter before you run memory on them." +
                    (extended ? "" : " The defaults stay as they are."),
                    new PickDialog.Choice[0], extended ? "Apply" : "Extend", "Labels", string.Join(", ", current), 120) { Owner = this };
                if (dlg.ShowDialog() != true) return;
                var labels = (dlg.TextResult ?? "").Split(',').Select(x => x.Trim()).ToList();
                var log = Patch("DDR voltage", () =>
                {
                    var lines = VoltageExtensions.ExtendDdr(sys, ref lang, ext, labels);
                    if (lines.Count == 0) return lines;
                    bios.ReplaceModule(sysModule, sys, null);
                    bios.ReplaceModule(langModule, lang, null);
                    bios.ReplaceModule(extModule, ext, null);
                    return lines;
                });
                if (log.Count == 0) return;
                LogLines(log);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("DDR voltage", ex);
            }
        }

        private void VoltDdrRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null) return;
            if (!Confirm("Put the DDR voltage item back to the stock 4 steps and routine? A saved setting above step 4 reads as an invalid value until defaults are loaded.", "DDR voltage")) return;
            try
            {
                var sysModule = award.SystemModule;
                var langModule = LanguageModule(award);
                var extModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                byte[] sys = sysModule.GetData(), lang = langModule.GetData(), ext = extModule.GetData();
                var log = Patch("DDR voltage", () =>
                {
                    var lines = VoltageExtensions.RestoreDdr(sys, ref lang, ext);
                    bios.ReplaceModule(sysModule, sys, null);
                    bios.ReplaceModule(langModule, lang, null);
                    bios.ReplaceModule(extModule, ext, null);
                    return lines;
                });
                LogLines(log);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("DDR voltage", ex);
            }
        }

        private void VoltChipsetButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null) return;
            try
            {
                var sysModule = award.SystemModule;
                var langModule = LanguageModule(award);
                var extModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                byte[] sys = sysModule.GetData(), lang = langModule.GetData(), ext = extModule.GetData();
                var info = VoltageExtensions.DetectChipset(sys, lang, ext);
                var current = info.State == VoltageExtensions.State.Extended ? info.Labels : (IList<string>)info.Defaults;
                var dlg = new PickDialog(info.State == VoltageExtensions.State.Extended ? info.ItemName + " labels" : "Extend " + info.ItemName,
                    "The 8 labels shown in setup, separated by commas." + (info.State == VoltageExtensions.State.Stock ? " The defaults stay as they are." : ""),
                    new PickDialog.Choice[0], info.State == VoltageExtensions.State.Extended ? "Apply" : "Extend", "Labels", string.Join(", ", current), 120) { Owner = this };
                if (dlg.ShowDialog() != true) return;
                var labels = (dlg.TextResult ?? "").Split(',').Select(x => x.Trim()).ToList();
                var log = Patch("Chipset voltage", () =>
                {
                    var lines = VoltageExtensions.ExtendChipset(sys, ref lang, ext, labels);
                    if (lines.Count == 0) return lines;
                    bios.ReplaceModule(sysModule, sys, null);
                    bios.ReplaceModule(langModule, lang, null);
                    bios.ReplaceModule(extModule, ext, null);
                    return lines;
                });
                if (log.Count == 0) return;
                LogLines(log);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Chipset voltage", ex);
            }
        }

        private void VoltChipsetRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null) return;
            if (!Confirm("Put the chipset voltage item back to the stock 4 steps and routine? A saved setting above step 4 reads as an invalid value until defaults are loaded.", "Chipset voltage")) return;
            try
            {
                var sysModule = award.SystemModule;
                var langModule = LanguageModule(award);
                var extModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                byte[] sys = sysModule.GetData(), lang = langModule.GetData(), ext = extModule.GetData();
                var log = Patch("Chipset voltage", () =>
                {
                    var lines = VoltageExtensions.RestoreChipset(sys, ref lang, ext);
                    bios.ReplaceModule(sysModule, sys, null);
                    bios.ReplaceModule(langModule, lang, null);
                    bios.ReplaceModule(extModule, ext, null);
                    return lines;
                });
                LogLines(log);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Chipset voltage", ex);
            }
        }

        private void RefreshCrHook(AwardBios award, TweaksMenu.State st, List<SetupItem> items)
        {
            TweaksCrItemBox.ItemsSource = null;
            TweaksCrItemBox.IsEnabled = false;
            TweaksCrApplyButton.IsEnabled = false;
            TweaksCrRemoveButton.IsEnabled = false;
            CrCard.Status = PatchStatus.Unavailable;
            if (award == null)
            {
                CrCard.State = "Award 6.00PG (nForce2) images only.";
                return;
            }

            var info = award.CommandRateHookInfo;
            bool applied = info.State == CommandRateHook.HookState.Applied;
            TweaksCrRemoveButton.IsEnabled = applied;

            var choices = (items ?? new List<SetupItem>())
                .Select(it => new CrChoice { Item = it, Bit = it.CmosMask }).ToList();
            TweaksCrItemBox.ItemsSource = choices;
            var pick = applied ? choices.FirstOrDefault(c => c.Item.CmosIndex == info.CmosIndex && c.Bit == info.CmosBit) : null;
            if (pick == null) pick = choices.FirstOrDefault(c => c.Item.Name.IndexOf("Command Rate", StringComparison.OrdinalIgnoreCase) >= 0);
            TweaksCrItemBox.SelectedItem = pick;
            TweaksCrItemBox.IsEnabled = info.State != CommandRateHook.HookState.Unsupported && choices.Count > 0;
            TweaksCrApplyButton.IsEnabled = TweaksCrItemBox.IsEnabled && info.TwoTFirst;
            CrCard.Status = applied ? PatchStatus.Applied : info.State == CommandRateHook.HookState.Unsupported ? PatchStatus.Unavailable
                : TweaksCrApplyButton.IsEnabled ? PatchStatus.Available : PatchStatus.NotReady;
            TweaksCrApplyButton.Content = applied ? "Re-apply hook..." : "Apply hook...";

            string text = info.Describe().TrimEnd('.');
            if (applied && st != null && !choices.Any(c => c.Item.CmosIndex == info.CmosIndex && c.Bit == info.CmosBit))
                text += ". No added setting uses that CMOS bit. Re-apply the hook for the right setting or remove it.";
            else if (!applied && info.State == CommandRateHook.HookState.Ready && items == null)
                text += ". Add a page in the Setup editor with a one-bit setting (e.g. Command Rate: Auto, 2T) to pick it here.";
            else if (!applied && info.State == CommandRateHook.HookState.Ready && choices.Count == 0)
                text += st != null && st.ExtensionOffset >= 0
                    ? ". Apply the extension with one Command Rate setting using a single CMOS bit, Auto/2T or 1T/2T options, and no register writes."
                    : ". Add a setting with a one-bit CMOS slot (e.g. Command Rate: Auto, 2T) to the page first.";
            CrCard.State = text + (text.EndsWith(".") ? "" : ".");
        }

        private void TweaksCrApplyButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            var choice = TweaksCrItemBox.SelectedItem as CrChoice;
            if (award == null) return;
            if (choice == null)
            {
                Dialogs.Show(this, "Pick the setting whose CMOS bit selects 2T.", "Command Rate hook", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (tableRom != null && tableRom.Fields.Any(f => f.CmosIndex == choice.Item.CmosIndex &&
                (f.CmosMask & choice.Bit) != 0 && f.Actions.Count != 0))
            {
                Dialogs.Warning(this, "Command Rate hook", "Remove the selected setting's register writes before applying the Command Rate hook.");
                return;
            }
            string msg = string.Format(
                "Connect '{0}' (CMOS {1:X2}h mask {2:X2}h) on both boot paths? Memory initializes at 2T. " +
                "When the bit is clear, the hook switches to 1T. When set, it keeps 2T. " +
                "This experimental change can prevent POST. Keep a recovery copy.",
                choice.Item.Name, choice.Item.CmosIndex, choice.Bit);
            if (!Confirm(msg + Environment.NewLine + Environment.NewLine + "Apply?", "Command Rate hook")) return;

            try
            {
                var log = BusyWindow.Run("Command Rate hook", "Adding the hook and testing every case in the emulator...",
                    () => award.SetCommandRateHook(true, choice.Item.CmosIndex, choice.Bit));
                Log("Command Rate hook applied:");
                LogLines(log);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Command Rate hook", ex);
            }
        }

        private void TweaksCrRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || !Confirm("Put the original boot code back and clear the hook's stubs?", "Command Rate hook")) return;
            try
            {
                var log = Patch("Command Rate hook", () => award.SetCommandRateHook(false));
                Log("Command Rate hook removed:");
                LogLines(log);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Command Rate hook", ex);
            }
        }

        private void TweaksItemGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var row = TweaksItemGrid.SelectedItem as SetupItemRow;
            if (row != null) LoadTweakForm(row.Item);
        }

        /// <summary>Fills the form from a setting, or empties it for a new one (item null).</summary>
        private void LoadTweakForm(SetupItem item)
        {
            var award = bios as AwardBios;
            var options = new System.Collections.ObjectModel.ObservableCollection<TweakOptionRow>();
            var writes = new System.Collections.ObjectModel.ObservableCollection<TweakWriteRow>();

            if (item == null || award == null)
            {
                tweaksOffset = -1;
                TweaksForm.Header = "New setting";
                TweaksNameBox.Text = "";
                TweaksHelpBox.Text = "";
                TweaksCmosBox.Text = "";
                TweaksMaskBox.Text = "";
                options.Add(new TweakOptionRow { Label = "Auto" });
                TweaksPreviewText.Text = "";
                TweaksRelativeCheck.IsChecked = false;
                TweaksEarlyCheck.IsChecked = false;
                TweaksKeyInCheck.IsChecked = false;
                TweaksKeyInBox.Text = "";
            }
            else
            {
                tweaksOffset = item.Offset;
                TweaksForm.Header = "Setting at F000:" + item.Offset.ToString("X4");
                var def = TweaksMenu.ReadItem(award.SystemModule.GetData(), SafeData(LanguageModule(award)), item.Offset);
                TweaksNameBox.Text = def.Name;
                TweaksHelpBox.Text = def.Help.Replace("\n", Environment.NewLine);
                TweaksCmosBox.Text = def.CmosIndex.ToString("X2");
                TweaksMaskBox.Text = def.CmosMask.ToString("X2");

                var field = tableRom != null ? tableRom.FindField(def.CmosIndex, def.CmosMask) : null;
                foreach (var row in LookupRows(def, field)) options.Add(row);
                if (field != null) foreach (var a in field.Actions) writes.Add(TweakWriteRow.From(a));
                TweaksRelativeCheck.IsChecked = field != null && field.Relative;
                TweaksEarlyCheck.IsChecked = field != null && field.Actions.Count > 0 ? field.Early : EarlyByDefault;
                TweaksKeyInCheck.IsChecked = def.KeyInMax > 0;
                TweaksKeyInBox.Text = def.KeyInMax > 0 ? def.KeyInMax.ToString() : "";
                var labels = def.KeyInMax > 0 ? Enumerable.Range(0, def.KeyInMax + 1).Select(v => v.ToString()).ToList() : def.Options;
                TweaksPreviewText.Text = field != null ? Preview(field, labels) + (field.Early ? "  (early: after memory init)" : "  (late: end of POST)") : "No register writes.";
            }

            TweaksOptionGrid.ItemsSource = options;
            TweaksWriteGrid.ItemsSource = writes;
        }

        /// <summary>What option 1 and the last option write with the first register write.</summary>
        private static string Preview(NftField f, IList<string> labels)
        {
            if (f.Actions.Count == 0 || labels.Count < 2) return "";
            var parts = new List<string>();
            foreach (int v in new[] { 1, labels.Count - 1 }.Distinct())
            {
                if (f.Lut.Count > 0 && v > f.Lut.Count) continue;
                uint value = f.Lut.Count > 0 ? f.Lut[v - 1] : (uint)v;
                var a = f.Actions[0];
                parts.Add(f.Relative
                    ? string.Format("{0} -> {1} += {2:X8}", labels[v], NftRom.Describe(a), unchecked(value * a.Multiplier))
                    : string.Format("{0} -> {1} bits {2:X8}", labels[v], NftRom.Describe(a), NftRom.WrittenBits(a, value)));
            }
            return string.Join("   ", parts) + (f.Actions.Count > 1 ? string.Format("  (+{0} more writes)", f.Actions.Count - 1) : "");
        }

        private void TweaksNewButton_Click(object sender, RoutedEventArgs e)
        {
            TweaksItemGrid.SelectedItem = null;
            LoadTweakForm(null);
            TweaksNameBox.Focus();
        }

        private void TweaksRevertButton_Click(object sender, RoutedEventArgs e)
        {
            var row = TweaksItemGrid.SelectedItem as SetupItemRow;
            LoadTweakForm(row != null ? row.Item : null);
        }

        /// <summary>Only the relocation: room for new records, no page, no set, no option ROM.</summary>
        private void TweaksRoomButton_Click(object sender, RoutedEventArgs e)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (bios is AmiBios && amiSetup != null)
            {
                MakeAmiRoom(amiSetup);
                return;
            }
            var award = bios as AwardBios;
            var st = tweaksState;
            if (award == null || st == null || (st.Unsupported != null && !st.NoRoom) || st.Relocated || (st.BlanksOnly && !st.CanAddRange)) return;
            int room = (st.FreeEnd - st.FreeStart - (st.RangeEnd - st.RangeStart)) / TweaksMenu.RecordSize - 1;
            bool packExtra = false;
            bool reuseBlanks = false;
            int slots = !st.BlanksOnly && (st.NoRoom || st.ExtraRange) ? TweaksMenu.ReusableSlots(award.SystemModule.GetData(),
                SafeData(LanguageModule(award)), SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F))).Count : 0;
            if (st.NoRoom)
            {
                if (slots == 0 || !Dialogs.Confirm(this, "Reuse blank records",
                    "Reuse " + slots + " hidden blank records for settings on existing pages? Their runtime purpose is unverified. " +
                    "Original records are backed up in the language module. New pages cannot be added, but a Setup extension with pages of its own can: it needs one free slot.", "Enable reuse", "Cancel")) return;
                reuseBlanks = true;
            }
            else if (st.CanPackExtra || slots > 0)
            {
                var size = new PickDialog.Choice { Label = "Setup capacity", Selected = 4 };
                size.Items.Add(new KeyValuePair<int, string>(4, st.CanPackExtra ? "Four records (16 bytes spare)" : st.ExtraRecords + " records"));
                if (st.CanPackExtra) size.Items.Add(new KeyValuePair<int, string>(5, "Five records (one byte spare, experimental)"));
                if (slots > 0)
                    size.Items.Add(new KeyValuePair<int, string>(9, st.ExtraRecords + " records + " + slots + " hidden slots for settings (experimental)"));
                var dlg = new PickDialog("Make room",
                    "The records go into an empty area of the system BIOS and can hold settings, label lines, a submenu or the entry of a Setup extension. A submenu uses one record. " +
                    (st.CanPackExtra ? "The compact layout uses the gap immediately after the PCI routing table length. " : "") +
                    (slots > 0 ? "Hidden slot reuse overwrites blank lines as needed. Their runtime purpose is unverified. " : "") +
                    "Check that DOS DEBUG shows only zeros on the original BIOS " +
                    "with '" + (st.CanPackExtra ? "d f000:df82 l 7e" : st.DebugCommand) + "'. Runtime use of this area could prevent setup or POST.",
                    new[] { size }, "Make room") { Owner = this };
                if (dlg.ShowDialog() != true) return;
                packExtra = dlg.Result[0] == 5;
                reuseBlanks = dlg.Result[0] == 9;
            }
            else if (!Dialogs.Confirm(this, "Make room",
                    st.ExtraRange ? ExtraRangeNotice(st) :
                    string.Format("Copies the main menu item range (F000:{0:X4}-{1:X4}) to the free area at F000:{2:X4} and moves the references to it, " +
                                  "leaving room for about {3} new records. No page or setting is added; the setup screens look the same.{4}{4}" +
                                  "Checked by simulation, not on a board. Before flashing, boot the current BIOS to DOS and check that 'debug' > '{5}' shows only zeros: " +
                                  "that area must be unused at run time.",
                                  st.RangeStart, st.RangeEnd, st.FreeStart, room, Environment.NewLine, st.DebugCommand),
                    "Make room", "Cancel")) return;
            try
            {
                var sysModule = award.SystemModule;
                var extModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                if (extModule == null) throw new InvalidOperationException("No awardext.rom (XGROUP) module.");
                byte[] sys = sysModule.GetData(), ext = extModule.GetData();
                var labels = reuseBlanks ? LanguageModule(award)?.GetData() ??
                    throw new InvalidOperationException("The setup language module is missing.") : null;
                if (reuseBlanks)
                {
                    Patch("Make room", () =>
                    {
                        TweaksMenu.EnableBlankSlots(sys, ref labels, ext);
                        if (st.ExtraRange) bios.ReplaceModule(sysModule, sys, null);
                        bios.ReplaceModule(LanguageModule(award), labels, null);
                    });
                    Log("Enabled experimental reuse of " + slots + " hidden setup records.");
                    RefreshAll();
                    return;
                }
                var done = BusyWindow.Run("Make room", "Moving the menu items and checking the image...", () =>
                {
                    var lines = TweaksMenu.Relocate(sys, ext, packExtra);
                    bios.ReplaceModule(sysModule, sys, null);
                    bios.ReplaceModule(extModule, ext, null);
                    return lines;
                });
                Log("Setup Tweaks: " + (done.Count > 0 ? string.Join("; ", done) : "no change"));
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Make room", ex);
            }
        }

        private static string ExtraRangeNotice(TweaksMenu.State st)
        {
            return "Experimental setup expansion uses an empty range for " + st.ExtraRecords + " records and leaves the main menu in place. " +
                "A submenu and its placeholder take two records. Runtime use of this area is unverified. " +
                "Before flashing, check the original BIOS in DOS DEBUG with '" + st.DebugCommand + "' for all zeros. " +
                "If the firmware uses this area, setup or POST may fail.";
        }

        private void TweaksPrepareButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            var st = tweaksState;
            if (award == null || st == null || st.Unsupported != null) return;
            var host = TweaksHostBox.SelectedItem as TweaksMenu.PageInfo;
            if (host == null)
            {
                Dialogs.Show(this, "Pick the menu that gets the submenu entry.", "Prepare BIOS", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string label = (TweaksLabelBox.Text ?? "").Trim();
            var setChoice = TweaksSetBox.SelectedItem as SetChoice;
            string setPath = setChoice != null ? setChoice.Path : null;

            var legacy = bios.FindLegacyRomModule();
            bool needRom = ReadTableRom() == null;
            string templatePath = Path.Combine(romDir, NftRom.TemplateName);
            if (needRom && !File.Exists(templatePath))
            {
                Dialogs.Show(this, "The option ROM template " + templatePath + " is missing.", "Prepare BIOS", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            bool prepared = st.Relocated && st.SubmenuPresent && !needRom;
            TweakSet set = null;
            int setSize = 0;
            if (setPath != null && !prepared)
            {
                try
                {
                    set = TweakSet.FromXml(File.ReadAllText(setPath));
                    setSize = set.Settings.Count;
                    if (!PreviewFirstPage(award, set, setPath, host.Id, label)) return;
                }
                catch (Exception ex)
                {
                    ShowError("Prepare BIOS", ex);
                    return;
                }
            }
            if (!prepared)
            {
                var lines = new List<string> { "Prepare BIOS changes the open image:" };
                if (!st.Relocated && st.ExtraRange) lines.Add(ExtraRangeNotice(st));
                else if (!st.Relocated)
                    lines.Add(string.Format("- copies the main menu item range (F000:{0:X4}-{1:X4}) to the free area at F000:{2:X4} and moves the references to it, leaving room for about {3} settings,",
                        st.RangeStart, st.RangeEnd, st.FreeStart, (st.FreeEnd - st.FreeStart - (st.RangeEnd - st.RangeStart)) / TweaksMenu.RecordSize - 1));
                if (!st.SubmenuPresent)
                    lines.Add(string.Format("- adds '{0} [Press Enter]' to {1}, opening a new page (ID {2}),", label, host.Title, st.NextFreePage));
                else if (host.Id != st.HostPage || label != st.Label)
                    lines.Add(string.Format("- changes the submenu entry to '{0}' on {1},", label, host.Title));
                if (needRom) lines.Add("- prepares register writes without reserving an ISA slot.");
                if (set != null)
                    lines.Add("- puts " + (set.Settings.Count == setSize ? "the" : set.Settings.Count + " of the " + setSize) + " settings of '" + setChoice.Title + "' on the page; items of the BIOS already bound to the same CMOS bits in the main range move onto it.");
                lines.Add("");
                if (st.IsMenu(host.Id))
                    lines.Add("The main menu has two columns with a fixed number of slots; an entry past the last slot may not show. A submenu (like the overclocking page) is the safer host.");
                lines.Add("Checked by simulation, not on a board. Before flashing, boot the current BIOS to DOS and check that 'debug' > '" + st.DebugCommand +
                          "' shows only zeros: that area must be unused at run time. Continue?");
                if (!Confirm(string.Join(Environment.NewLine, lines), "Prepare BIOS")) return;
            }

            try
            {
                using (var selection = new TweaksMenu.PageSelectionEdit())
                {
                    var sysModule = award.SystemModule;
                    var langModule = LanguageModule(award);
                    var extModule = award.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                    if (langModule == null) throw new InvalidOperationException("No _EN_CODE.BIN (GROUP0) module.");
                    if (extModule == null && !st.Relocated) throw new InvalidOperationException("No awardext.rom (XGROUP) module.");

                    byte[] sys = sysModule.GetData(), lang = langModule.GetData(), ext = extModule != null ? extModule.GetData() : null;
                    var done = new List<string>();
                    bool relocate = !st.Relocated;
                    if (relocate) done.AddRange(TweaksMenu.Relocate(sys, ext));
                    var adopt = set != null ? set.Settings.Where(x => !x.IsLabelLine).Select(x => new KeyValuePair<int, int>(x.Item.CmosIndex, x.Item.CmosMask)).ToList() : null;
                    var now = TweaksMenu.Detect(sys, lang);
                    if (!now.SubmenuPresent) done.AddRange(TweaksMenu.AddSubmenu(sys, ref lang, host.Id, label, adopt));
                    else done.AddRange(TweaksMenu.UpdateSubmenu(sys, ref lang, host.Id, label));

                    NftRom rom = needRom ? NftRom.Parse(File.ReadAllBytes(templatePath)) : EditableRom(legacy);
                    bool upgraded = !needRom && rom.Version != NftRom.Parse(SafeData(legacy)).Version;
                    if (upgraded) done.Add("updated the option ROM code to $NFT v" + rom.Version);
                    if (needRom) done.Add("prepared register writes");
                    if (set != null)
                    {
                        if (!ResolveClashes(set, sys, lang, "Prepare BIOS", "Cancel: prepare without the set.", done))
                            setPath = null;
                        else
                            done.AddRange(BusyWindow.Run("Prepare BIOS", "Adding the settings...", () => set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge, ext)));
                    }

                    // a fresh ROM keeps only the entries of settings that are on the page
                    if (needRom) done.AddRange(TweakSet.PruneRom(sys, lang, rom));
                    if (TweaksMenu.Detect(sys, lang).SubmenuPresent) done.AddRange(TweaksMenu.EnsureNotEmpty(sys, ref lang, TweaksMenu.Detect(sys, lang).Page));

                    done.AddRange(BusyWindow.Run("Prepare BIOS", "Adding the page and checking the image...", () =>
                        award.CommitTweaks(setPath != null && set != null ? set : new TweakSet(), sys, lang, ext, rom, relocate)));
                    Log("Setup Tweaks: " + (done.Count > 0 ? string.Join("; ", done) : "no change"));
                    selection.Commit();
                    RefreshAll();
                }
            }
            catch (Exception ex)
            {
                ShowError("Prepare BIOS", ex);
            }
        }

        /// <summary>
        /// Prepare BIOS: makes the page on copies of the modules to show what each setting of the set would do there, and cuts
        /// the set down to the ticked ones. False = cancelled.
        /// </summary>
        private bool PreviewFirstPage(AwardBios award, TweakSet set, string setPath, int host, string label)
        {
            using (new TweaksMenu.PageSelectionEdit())   // never committed: the selected page stays as it was
            {
                byte[] sys = award.SystemModule.GetData(), lang = SafeData(LanguageModule(award));
                byte[] ext = SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
                if (lang == null) throw new InvalidOperationException("No _EN_CODE.BIN (GROUP0) module.");
                var st = TweaksMenu.Detect(sys, lang);
                if (ext == null && !st.Relocated) throw new InvalidOperationException("No awardext.rom (XGROUP) module.");
                if (!st.Relocated) TweaksMenu.Relocate(sys, ext);
                bool first = !TweaksMenu.Detect(sys, lang).SubmenuPresent;
                if (first)
                    TweaksMenu.AddSubmenu(sys, ref lang, host, label, set.Settings.Where(x => !x.IsLabelLine).Select(x => new KeyValuePair<int, int>(x.Item.CmosIndex, x.Item.CmosMask)).ToList());
                var preview = BusyWindow.Run("Prepare BIOS", "Checking which settings fit this BIOS...", () => first ? SetPreview.ForFirstPage(set, sys, lang) : SetPreview.ForPage(set, sys, lang));
                return PreviewSet(this, label, setPath, preview, out _, "Prepare BIOS");
            }
        }

        /// <summary>
        /// Asks what to do when the set's CMOS bits clash with the BIOS: move the clashing settings to free bits (their
        /// register writes go with them), keep the slots, or cancel. False = cancel. Settings on an upper CMOS byte this BIOS
        /// can't give them move without asking, as they can't stay there.
        /// </summary>
        private bool ResolveClashes(TweakSet set, byte[] sys, byte[] lang, string title, string cancelText, List<string> log, ApplyMode mode = ApplyMode.Merge, bool allowSharing = true)
        {
            var setup2 = AwardSetup.ParseCmos(sys, lang, TweaksMenu.PageModuleOf(bios as AwardBios));
            var targets = set.TargetOffsets(sys, lang, mode);
            Func<SetupItem, bool> own = i => targets.Contains(i.Offset);
            var moved = set.MoveUnavailable(setup2, own);
            var conflicts = set.Conflicts(setup2, own);
            if (conflicts.Count == 0) { log.AddRange(moved); return true; }
            var choices = new List<DialogChoice>
            {
                new DialogChoice("Move them to free bits", MessageBoxResult.Yes) { Description = "The clashing settings move to free CMOS bits. Their register writes follow them.", IsDefault = true }
            };
            var page = TweaksMenu.Detect(sys, lang);
            if (allowSharing && (mode != ApplyMode.Merge || set.RetainedConflict(setup2.Items.Where(i => page.IsSetting(i) && !own(i))) == null))
                choices.Add(new DialogChoice("Keep the set's slots", MessageBoxResult.No) { Description = "The settings share bits with the items above." });
            choices.Add(DialogChoice.Cancel());
            var answer = Dialogs.Ask(this, DialogKind.Warning, title,
                "The set's CMOS bits clash with this BIOS." + Environment.NewLine + string.Join(Environment.NewLine, conflicts.Take(12)), cancelText, choices.ToArray());
            if (answer != MessageBoxResult.Yes && answer != MessageBoxResult.No) return false;
            log.AddRange(moved);
            if (answer == MessageBoxResult.Yes) log.AddRange(set.MoveClashing(setup2, own));
            return true;
        }

        /// <summary>
        /// The BIOS's table ROM, with its code replaced by the Library template's when the template has a newer
        /// $NFT version (v2 adds relative fields) or the ROM still shows the old NF7 text; the settings are kept.
        /// </summary>
        private NftRom EditableRom(BiosModule legacy)
        {
            var rom = WithEarly(NftRom.Parse(SafeData(legacy)));
            string templatePath = Path.Combine(romDir, NftRom.TemplateName);
            if (!File.Exists(templatePath)) return rom;
            try
            {
                var template = NftRom.Parse(File.ReadAllBytes(templatePath));
                if (template.Version > rom.Version)
                {
                    Log(string.Format("Setup Tweaks: option ROM code updated from $NFT v{0} to v{1} (Library template); settings kept", rom.Version, template.Version));
                    return rom.WithCodeOf(template);
                }
                if (rom.HasOldBanner)
                {
                    Log("Setup Tweaks: option ROM text changed from NF7 to nForce2 (Library template); settings kept");
                    return rom.WithCodeOf(template);
                }
            }
            catch (FormatException) { }
            return rom;
        }

        /// <summary>Drops the selected page's DUMMY label line once the page has other lines.</summary>
        private List<string> RemovePlaceholder(AwardBios award, byte[] sys, byte[] lang)
        {
            var ext = SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
            var st = TweaksMenu.Detect(sys, lang);
            return ext != null && st.SubmenuPresent ? TweaksMenu.RemovePlaceholder(sys, lang, ext, st.Page) : new List<string>();
        }

        /// <summary>The ROM's fields plus the settings the early boot hook writes (marked Early), for editing as one list.</summary>
        private NftRom WithEarly(NftRom rom)
        {
            var award = bios as AwardBios;
            if (rom == null || award == null) return rom;
            var early = award.EarlyHookInfo;
            if (early.State != EarlyHook.HookState.Applied) return rom;
            foreach (var f in early.Fields)
            {
                if (award.LiftedEarly?.Any(x => x.CmosIndex == f.CmosIndex && x.CmosMask == f.CmosMask) == true) continue;
                var c = f.Clone();
                c.Early = true;
                rom.Fields.Add(c);
            }
            return rom;
        }

        /// <summary>Update live displays on the proposed copy before changing the early boot hook.</summary>
        private void SyncSetup(NftRom rom, byte[] sys, ref byte[] lang, int ensurePage = -1)
        {
            var award = bios as AwardBios;
            if (award == null || rom == null) return;
            // Validate before changing either boot hook in the working image.
            award.CheckCommandRateOwner(sys);
            var cr = award.CommandRateHookInfo;
            bool applied = cr.State == CommandRateHook.HookState.Applied;
            var ext = SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
            LiveValues.Synchronize(award.SystemModule.GetData(), sys, ref lang, ext, rom,
                applied ? cr.CmosIndex : -1, applied ? cr.CmosBit : 0);
            if (ensurePage >= 0)
                LogLines(TweaksMenu.EnsureNotEmpty(sys, ref lang, ensurePage));
            var early = rom.EarlyFields;
            if (!applied && early.Count == 0 && award.EarlyHookInfo.State != EarlyHook.HookState.Applied) return;
            foreach (var line in award.SyncEarlyWrites(rom, sys)) Log(line);
        }

        /// <summary>Builds the option ROM; fields in the upper CMOS bank read it through the bank's checksum check.</summary>
        private static byte[] BuildRom(NftRom rom)
        {
            var up = UpperCmos.Current;
            if (up != null && up.Applied) { rom.UpperFirst = up.First; rom.UpperCheck = up.Check; }
            else { rom.UpperFirst = rom.UpperCheck = -1; }
            return rom.Build();
        }

        /// <summary>UpperCmos.Current from the open image (the system BIOS and its setup items).</summary>
        private void RefreshUpperCmos()
        {
            UpperCmos.Current = null;
            UpperCmos.BootUse = new int[0];
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return;
            UpperCmos.BootUse = UpperCmos.FindUse(award);
            try { UpperCmos.Current = AwardSetup.Parse(award.SystemModule.GetData(), null).Upper; }
            catch (Exception) { }
        }

        private void TweaksUpperButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return;
            try
            {
                byte[] sys = award.SystemModule.GetData();
                var setupNow = AwardSetup.ParseCmos(sys, SafeData(LanguageModule(award)), TweaksMenu.PageModuleOf(award));
                var up = setupNow.Upper;
                if (!up.Supported) return;
                List<string> log;
                if (!up.Applied)
                {
                    var used = setupNow.UpperItemBytes();
                    string nl = Environment.NewLine;
                    if (!Dialogs.Confirm(this, "Enable upper CMOS",
                            string.Format("Opens CMOS {0:X2}h-{1:X2}h ({2} bytes, ports 72h/73h) for settings, with a checksum in {3:X2}h/{4:X2}h.{5}{5}", up.First, up.Last, up.Check - up.First, up.Check, up.Check + 1, nl) +
                            (up.Native
                                ? "This BIOS already loads and saves the upper bank; setup gets the checksum check for the range (bad sum = 'CMOS checksum error', defaults loaded)."
                                : "Setup's CMOS load and save get the range too, its checksum routine checks it (bad sum = 'CMOS checksum error', defaults loaded), and F5 (previous values) keeps upper settings as they are.") + nl + nl +
                            "The option ROM and the early boot hook use an upper setting only while that checksum is right, otherwise it counts as Auto: after flashing, enter setup once and save (F10). " +
                            "Code goes into the E000 padding of the system BIOS. Checked by emulation, not on a board.",
                            "Enable", "Cancel")) return;
                    log = BusyWindow.Run("Enable upper CMOS", "Adding the code and testing it in the emulator...", () =>
                    {
                        var lines = UpperCmos.Apply(sys, used);
                        bios.ReplaceModule(award.SystemModule, sys, null);
                        return lines;
                    });
                }
                else
                {
                    var profiles = award.RomsipProfilesInfo;
                if (profiles.State == RomsipProfiles.HookState.Applied && profiles.CmosIndex >= 0x80)
                    throw new InvalidOperationException("Remove or rebind the ROMSIP profiles before disabling upper CMOS.");
                var items = setupNow.MapItems.Where(i => up.Contains(i.CmosIndex) && i.CmosMask != 0).Select(i => i.Name).ToList();
                    var rom = ReadTableRom();
                    if (rom != null) items.AddRange(rom.Fields.Where(f => f.CmosIndex >= 0x80).Select(f => string.Format("register writes for CMOS {0:X2}h/{1:X2}h", f.CmosIndex, f.CmosMask)));
                    if (items.Count > 0)
                    {
                        Dialogs.Warning(this, "Disable upper CMOS", "These still use the upper bank; delete them or move them to lower CMOS first:" + Environment.NewLine + string.Join(Environment.NewLine, items.Distinct().Select(x => "- " + x)));
                        return;
                    }
                    if (!Dialogs.Confirm(this, "Disable upper CMOS", "Puts setup's CMOS load, save and checksum code back as it was and clears the added code.", "Disable", "Cancel", true)) return;
                    log = Patch("Disable upper CMOS", () =>
                    {
                        var lines = UpperCmos.Remove(sys);
                        bios.ReplaceModule(award.SystemModule, sys, null);
                        return lines;
                    });
                }
                foreach (var l in log) Log("Setup Tweaks: " + l);
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Upper CMOS", ex);
            }
        }

        private void TweaksPickBitsButton_Click(object sender, RoutedEventArgs e)
        {
            if (setup == null) return;
            TweaksOptionGrid.CommitEdit(DataGridEditingUnit.Row, true);
            int options = Math.Max(2, CurrentOptionRows().Count);
            int bits = 1;
            while ((1 << bits) < options) bits++;

            var found = setup.FreeRuns(options, false, tweaksOffset).FirstOrDefault();
            if (found == null) { Dialogs.Show(this, "No free run of " + bits + " bits in CMOS 40h-79h.", "Pick free bits"); return; }
            TweaksCmosBox.Text = found.Item1.ToString("X2");
            TweaksMaskBox.Text = found.Item2.ToString("X2");
        }

        private List<TweakOptionRow> CurrentOptionRows()
        {
            return TweaksOptionGrid.Items.OfType<TweakOptionRow>()
                   .Where(r => !string.IsNullOrWhiteSpace(r.Label) || !string.IsNullOrWhiteSpace(r.Value)).ToList();
        }

        private void TweaksApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(bios is AwardBios) || tableRom == null) return;
            TweaksOptionGrid.CommitEdit(DataGridEditingUnit.Row, true);
            TweaksWriteGrid.CommitEdit(DataGridEditingUnit.Row, true);
            ApplyTweakSetting(tweaksOffset, new TweakSettingData
            {
                Name = TweaksNameBox.Text, Help = TweaksHelpBox.Text, Cmos = TweaksCmosBox.Text, Mask = TweaksMaskBox.Text,
                KeyIn = TweaksKeyInCheck.IsChecked == true, KeyInMax = TweaksKeyInBox.Text,
                Options = CurrentOptionRows(), Writes = TweaksWriteGrid.Items.OfType<TweakWriteRow>().ToList(),
                Relative = TweaksRelativeCheck.IsChecked == true, Early = TweaksEarlyCheck.IsChecked == true,
            }, this);
        }

        /// <summary>A Setup Tweaks setting as the form and the setting dialog edit it (texts as typed).</summary>
        public sealed class TweakSettingData
        {
            public string Name, Help, Cmos, Mask, KeyInMax;
            public bool KeyIn, KeyInHex, Relative, Early, HasHiddenOptions;
            /// <summary>The running value beside the setting (Setup extension); null = the setting's kind of page has it elsewhere.</summary>
            public bool? ShowCurrent;
            public List<TweakOptionRow> Options = new List<TweakOptionRow>();
            public List<TweakWriteRow> Writes = new List<TweakWriteRow>();
        }

        /// <summary>Parse the common native and extension setting editor fields.</summary>
        private static TweakSetting ParseSetting(TweakSettingData d)
        {
            var optionRows = d.Options.Where(r => !string.IsNullOrWhiteSpace(r.Label) || !string.IsNullOrWhiteSpace(r.Value)).ToList();
            var def = new TweaksMenu.ItemDef
            {
                Name = d.Name,
                Help = d.Help,
                CmosIndex = (int)HexText.Parse(d.Cmos, 0xEF, "CMOS index"),
                CmosMask = (int)HexText.Parse(d.Mask, 0xFF, "Mask"),
            };
            if (d.KeyIn)
            {
                int max;
                if (!int.TryParse((d.KeyInMax ?? "").Trim(), out max) || max < 1)
                    throw new ArgumentException("Give the typed number's highest value (decimal, 1 or more).");
                def.KeyInMax = max;
                def.KeyInHex = d.KeyInHex;
            }
            else def.Options.AddRange(optionRows.Select(r => (r.Label ?? "").Trim()));

            // Per-option register values become the lookup table; empty ones write the option number
            var lut = new List<ushort>();
            if (optionRows.Skip(1).Any(r => !string.IsNullOrWhiteSpace(r.Value)))
                for (int i = 1; i < optionRows.Count; i++)
                {
                    string v = optionRows[i].Value;
                    if (string.Equals(v?.Trim(), "skip", StringComparison.OrdinalIgnoreCase))
                    {
                        if (lut.Count == 0 || optionRows.Skip(i).Any(r => !string.Equals(r.Value?.Trim(), "skip", StringComparison.OrdinalIgnoreCase)))
                            throw new ArgumentException("Only trailing inputs after a register value can use skip.");
                        break;
                    }
                    lut.Add(string.IsNullOrWhiteSpace(v) ? (ushort)i : (ushort)HexText.Parse(v, 0xFFFF, "Register value of '" + optionRows[i].Label + "'"));
                }

            var actions = d.Writes.Select((w, i) => w.ToAction(i + 1)).ToList();

            if (d.Relative && actions.Any(a => a.IsRomsip)) throw new ArgumentException("A write to the ROMSIP table cannot be relative.");
            var parsed = new TweakSetting { Item = def, Relative = d.Relative, Early = d.Early };
            parsed.Lut.AddRange(lut);
            parsed.Writes.AddRange(actions);
            return parsed;
        }
        private static IEnumerable<TweakOptionRow> LookupRows(TweaksMenu.ItemDef def, NftField field) { return LookupRows(def, field?.Lut ?? new List<ushort>()); }
        private static IEnumerable<TweakOptionRow> LookupRows(TweaksMenu.ItemDef def, IList<ushort> lut)
        {
            int count = lut.Count;
            int rows = def.KeyInMax > 0 ? count + 1 : def.Options.Count;
            for (int i = 0; i < rows; i++)
                yield return new TweakOptionRow
                {
                    Label = def.KeyInMax == 0 ? def.Options[i] : i == 0 ? "Auto" : i.ToString(),
                    Value = i == 0 || count == 0 ? "" : i <= count ? lut[i - 1].ToString("X") : "skip"
                };
        }

        /// <summary>New settings write early (right after memory init) when this BIOS has the early hook spots, else late.</summary>
        private bool EarlyByDefault => bios is AwardBios award && award.EarlyHookInfo.State != EarlyHook.HookState.Unsupported;

        private TweakSettingData ReadTweakSetting(int offset)
        {
            var award = (AwardBios)bios;
            var d = new TweakSettingData();
            if (offset < 0) { d.Options.Add(new TweakOptionRow { Label = "Auto" }); d.Early = EarlyByDefault; return d; }
            var sys = award.SystemModule.GetData();
            var lang = SafeData(LanguageModule(award));
            var def = TweaksMenu.ReadItem(sys, lang, offset);
            d.HasHiddenOptions = TweaksMenu.ReadItemTextAt(sys, lang, offset).Hidden.Any(h => h);
            d.Name = def.Name;
            d.Help = def.Help.Replace("\n", Environment.NewLine);
            d.Cmos = def.CmosIndex.ToString("X2");
            d.Mask = def.CmosMask.ToString("X2");
            var rom = ReadTableRom();
            var field = rom?.FindField(def.CmosIndex, def.CmosMask);
            d.Options.AddRange(LookupRows(def, field));
            if (field != null) foreach (var a in field.Actions) d.Writes.Add(TweakWriteRow.From(a));
            d.Relative = field != null && field.Relative;
            d.Early = field != null && field.Actions.Count > 0 ? field.Early : EarlyByDefault;
            d.KeyIn = def.KeyInMax > 0;
            d.KeyInHex = def.KeyInHex;
            d.KeyInMax = def.KeyInMax > 0 ? def.KeyInMax.ToString() : "";
            return d;
        }

        /// <summary>
        /// Adds (offset -1, on the selected custom page) or updates a setting: record, texts, and its option ROM / early
        /// hook entry. Returns the record's offset, or -1 when nothing changed.
        /// </summary>
        private int ApplyTweakSetting(int offset, TweakSettingData d, Window owner)
        {
            var award = bios as AwardBios;
            if (award == null) return -1;
            var undo = award.SaveEditState();
            try
            {
                var parsed = ParseSetting(d);
                var def = parsed.Item;
                var lut = parsed.Lut;
                var actions = parsed.Writes;
                SetupItem editing = offset >= 0 && setup != null ? setup.Items.FirstOrDefault(it => it.Offset == offset) : null;
                def.Row = editing != null ? editing.Row : TweaksMenu.NextRow(setup, tweaksState.Page);

                // The CMOS bits must not belong to another setting or a reserved location
                var clash = new List<string>();
                for (int b = 0; b < 8 && setup != null; b++)
                {
                    if ((def.CmosMask & (1 << b)) == 0) continue;
                    var bit = setup.Bits[def.CmosIndex, b];
                    if (bit.BoardReserved || bit.State == CmosBitState.Reserved) clash.Add(string.Format("bit {0} is reserved ({1})", b, bit.ReservedReason));
                    foreach (var it in bit.Items.Where(it => it.IsExtension || it.Offset != offset)) clash.Add(string.Format("bit {0} is used by {1}", b, it.Name));
                }
                if (clash.Count > 0 && !Confirm("CMOS " + def.CmosIndex.ToString("X2") + "h: " + string.Join("; ", clash.Distinct()) + "." +
                                                Environment.NewLine + "Use these bits anyway?", "Apply"))
                    return -1;
                if (actions.Count == 0 && !IsMultiplierItem(editing) && !IsSplashItem(editing) && !Confirm("This setting has no register writes: the choice is saved in CMOS but does nothing at boot. Apply anyway?", "Apply"))
                    return -1;

                // Setup side: record, label, options, help
                var sysModule = award.SystemModule;
                var langModule = LanguageModule(award);
                if (langModule == null) throw new InvalidOperationException("No _EN_CODE.BIN (GROUP0) module.");
                byte[] sys = sysModule.GetData();
                byte[] lang = langModule.GetData();
                int oldIndex = editing != null ? editing.CmosIndex : -1, oldMask = editing != null ? editing.CmosMask : -1;
                const string Applying = "Apply setting", Writing = "Writing the setting and checking the image...";
                offset = BusyWindow.Run(Applying, Writing, () => TweaksMenu.WriteItem(sys, ref lang, offset, def,
                    ext: SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F))));
                var placeholder = editing == null ? RemovePlaceholder(award, sys, lang) : new List<string>();
                if (placeholder.Count > 0) offset = AwardSetup.Parse(sys, lang).Items.Where(i => tweaksState.IsSetting(i) && i.CmosIndex == def.CmosIndex && i.CmosMask == def.CmosMask).Select(i => i.Offset).DefaultIfEmpty(offset).First();

                // Boot side: the option ROM's table entry for these CMOS bits
                var legacy = bios.FindLegacyRomModule();
                var rom = EditableRom(legacy);
                var otherOwners = AwardSetup.Parse(sys, lang).Items.Where(i => i.Offset != offset);
                rom.SetField(oldIndex, oldMask, def.CmosIndex, def.CmosMask, actions, lut, d.Relative, d.Early, otherOwners);
                byte[] romData = BuildRom(rom);
                BusyWindow.Run(Applying, Writing, () =>
                {
                    SyncSetup(rom, sys, ref lang);

                    bios.ReplaceModule(sysModule, sys, null);
                    bios.ReplaceModule(langModule, lang, null);
                    bios.InsertLegacyRom(romData, legacy.Name);
                });
                Log(string.Format("Setup Tweaks: {0} '{1}' (CMOS {2:X2}h/{3:X2}h, {4}, {5} register writes{6})",
                    editing != null ? "updated" : "added", def.Name.Trim(), def.CmosIndex, def.CmosMask,
                    def.KeyInMax > 0 ? "typed number 0-" + def.KeyInMax : def.Options.Count + " options", actions.Count,
                    actions.Count == 0 ? "" : d.Early ? ", early: after memory init" : ", late: end of POST"));
                foreach (var l in placeholder) Log("Setup Tweaks: " + l);

                tweaksOffset = offset;
                undo = null;
                RefreshAll();
                return offset;
            }
            catch (Exception ex)
            {
                UndoEdit(undo);
                ShowError("Apply setting", ex);
                return -1;
            }
        }

        private void TweaksDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            var row = TweaksItemGrid.SelectedItem as SetupItemRow;
            if (award == null || row == null) return;
            if (!Confirm(string.Format("Delete '{0}' from the page? Register writes used by other settings will be kept.", row.Item.Name), "Delete setting"))
                return;

            var undo = award.SaveEditState();
            try
            {
                byte[] sys = award.SystemModule.GetData();
                var deleteLang = LanguageModule(award);
                byte[] dlang = SafeData(deleteLang);
                TweaksMenu.DeleteItem(sys, row.Item.Offset, dlang);
                if (dlang == null) throw new InvalidOperationException("No _EN_CODE.BIN module.");
                var legacy = bios.FindLegacyRomModule();
                var rom = EditableRom(legacy);
                rom.RemoveUnusedField(AwardSetup.Parse(sys, dlang).Items, row.Item.CmosIndex, row.Item.CmosMask);
                byte[] romData = BuildRom(rom);
                SyncSetup(rom, sys, ref dlang, row.Item.Page);

                bios.ReplaceModule(award.SystemModule, sys, null);
                if (!dlang.SequenceEqual(deleteLang.GetData())) bios.ReplaceModule(deleteLang, dlang, null);
                bios.InsertLegacyRom(romData, legacy.Name);
                Log("Setup Tweaks: deleted '" + row.Item.Name + "'");
                tweaksOffset = -1;
                undo = null;
                RefreshAll();
            }
            catch (Exception ex)
            {
                UndoEdit(undo);
                ShowError("Delete setting", ex);
            }
        }

        private void TweaksUpButton_Click(object sender, RoutedEventArgs e) { MoveTweak(-1); }

        private void TweaksDownButton_Click(object sender, RoutedEventArgs e) { MoveTweak(1); }

        /// <summary>Moves the setting up or down; all rows are renumbered 0..n-1 in the new order.</summary>
        private void MoveTweak(int delta)
        {
            var award = bios as AwardBios;
            var rows = TweaksItemGrid.ItemsSource as List<SetupItemRow>;
            var row = TweaksItemGrid.SelectedItem as SetupItemRow;
            if (award == null || rows == null || row == null) return;
            int i = rows.IndexOf(row), j = i + delta;
            if (j < 0 || j >= rows.Count) return;

            try
            {
                byte[] sys = award.SystemModule.GetData();
                var order = rows.Select(r => r.Item).ToList();
                var tmp = order[i];
                order[i] = order[j];
                order[j] = tmp;
                var moved = TweaksMenu.Reorder(sys, order.Select(it => it.Offset).ToList(), SafeData(LanguageModule(award)));
                bios.ReplaceModule(award.SystemModule, sys, null);
                tweaksOffset = moved[j];
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Move setting", ex);
            }
        }

        private void TweaksExportButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || tableRom == null) return;
            var dlg = new SaveFileDialog { Title = "Export Setup Tweaks set", Filter = TweakSet.SaveFilter, OverwritePrompt = true,
                                           FileName = Path.GetFileNameWithoutExtension(biosPath) + " memory tweaks" + TweakSet.Extension };
            if (Directory.Exists(tweaksDir)) dlg.InitialDirectory = tweaksDir;
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var set = award.ExportTweaks(Path.GetFileNameWithoutExtension(dlg.FileName), tableRom);
                File.WriteAllText(dlg.FileName, set.ToXml());
                Log(string.Format("Setup Tweaks: exported {0} settings to {1}", set.Settings.Count, dlg.FileName));
            }
            catch (Exception ex)
            {
                ShowError("Export set", ex);
            }
        }

        /// <summary>Setup editor, Save as set on a BIOS page: writes the settings and added label lines among these records to a set file. The image does not change.</summary>
        private bool SaveSelectedItems(IList<int> offsets)
        {
            var award = bios as AwardBios;
            if (award == null || setup == null) return false;
            var st = CurrentTweaksState();
            var items = setup.Items.Where(i => offsets.Contains(i.Offset)).OrderBy(i => i.Row).ToList();
            var settings = items.Where(i => st.IsSetting(i, true)).ToList();
            if (settings.Count == 0 || items.Any(i => i.Page != settings[0].Page)) return false;
            int number = settings[0].Page;
            List<int> lines;
            var page = ReadPageSet(award, number, out lines);
            var left = items.Where(i => !lines.Contains(i.Offset)).Select(i => SetupText.FromBios(i.Name ?? "").Trim()).ToList();
            if (left.Count > 0 && !Dialogs.Confirm(this, "Save as set", "A set holds the settings and label lines you add in the Studio, not the BIOS's own items. These stay out:\n\n" +
                    string.Join(", ", left) + "\n\nSave the other " + (items.Count - left.Count) + "?", "Save", "Cancel"))
                return false;
            return SaveSelectedSet(this, page.Part(LoadSetupScreen().Title(number), page.Settings.Where((s, k) => offsets.Contains(lines[k]))));
        }

        /// <summary>The settings and added label lines of a BIOS page; lines = the record of each. The image does not change.</summary>
        private TweakSet ReadPageSet(AwardBios award, int number, out List<int> lines)
        {
            var rom = award.PageWrites(File.ReadAllBytes(Path.Combine(romDir, NftRom.TemplateName)));
            using (new TweaksMenu.PageSelectionEdit())
            {
                TweaksMenu.SelectedPage = number;
                var page = award.ExportTweaks("", rom);
                lines = TweakSet.PageLines(award.SystemModule.GetData(), SafeData(LanguageModule(award)),
                    SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F))).Select(i => i.Offset).ToList();
                if (page.Settings.Count != lines.Count) throw new InvalidOperationException("The settings of this page could not be read.");
                return page;
            }
        }

        /// <summary>Setup editor, Export page's settings as set on a BIOS page: names the BIOS's own items that stay out, then writes the rest.</summary>
        private bool ExportPage(int number)
        {
            var award = bios as AwardBios;
            if (award == null || setup == null) return false;
            List<int> lines;
            var page = ReadPageSet(award, number, out lines);
            byte[] sys = award.SystemModule.GetData();
            var left = setup.Items.Where(i => i.Page == number && !lines.Contains(i.Offset) && !TweaksMenu.IsLabelLine(sys, i.Offset) &&
                    TweaksMenu.GetStatus(sys, i.Offset) != TweaksMenu.ItemStatus.Hidden)
                .OrderBy(i => i.Row).Select(i => PlainName(i.Name)).Where(n => n.Length > 0 && !n.StartsWith("(string ", StringComparison.Ordinal)).Distinct().ToList();
            if (!ConfirmPageExport(left, page.Settings)) return false;
            page.Name = LoadSetupScreen().Title(number);
            return SaveSelectedSet(this, page);
        }

        /// <summary>A BIOS label up to the first position code: labels with several columns hold the next ones behind it.</summary>
        private static string PlainName(string name)
        {
            return SetupText.FromBios(new string((name ?? "").SkipWhile(c => c <= ' ').TakeWhile(c => c >= ' ').ToArray())).Trim();
        }

        /// <summary>Says which items of a page a set can't hold. False = nothing to save, or cancelled.</summary>
        private bool ConfirmPageExport(IList<string> left, IList<TweakSetting> saved)
        {
            const string Title = "Export page's settings as set";
            if (saved.All(s => s.IsLabelLine))
            {
                Dialogs.Info(this, Title, "There is nothing to export on this page. A set holds the settings you add in the Studio, and this page has " +
                    (left.Count > 0 ? "only the BIOS's own items." : "none."));
                return false;
            }
            return left.Count == 0 || Dialogs.Confirm(this, Title, "A set holds the settings and label lines you add in the Studio, not the BIOS's own items. These stay out:\n\n" +
                string.Join(", ", left) + "\n\nSave the other " + saved.Count + "?", "Save", "Cancel");
        }

        /// <summary>Settings of a set that nothing carries out: no writes, no ROMSIP profiles, not a parent in the set, not read by one of the tool's hooks.</summary>
        private List<string> WithoutWrites(TweakSet part)
        {
            var cr = (bios as AwardBios)?.CommandRateHookInfo;
            bool crOn = cr != null && cr.State == CommandRateHook.HookState.Applied;
            return part.Settings.Where(s => !s.IsLabelLine && s.Writes.Count == 0 && s.Profiles.Count == 0 &&
                    !part.Settings.Any(c => c.DependsOn == s.Item.Name) &&
                    !(crOn && s.Item.CmosIndex == cr.CmosIndex && s.Item.CmosMask == cr.CmosBit) &&
                    !(setup != null && setup.Items.Any(i => i.CmosIndex == s.Item.CmosIndex && i.CmosMask == s.Item.CmosMask && (IsMultiplierItem(i) || IsSplashItem(i)))))
                .Select(s => s.Item.Name).ToList();
        }

        /// <summary>Asks for the file and writes the set; the file's name becomes the set's name.</summary>
        private bool SaveSelectedSet(Window owner, TweakSet part)
        {
            var idle = WithoutWrites(part);
            if (idle.Count > 0 && !Dialogs.Confirm(owner, "Save as set", "These settings have no register writes in this BIOS, so the set will only hold their Setup entries:\n\n" +
                    string.Join(", ", idle) + "\n\nThat is right for a setting that only enables others. Otherwise the writes were lost earlier, for example with a removed option ROM.", "Save", "Cancel"))
                return false;
            string title = part.Settings.Count == 1 ? part.Settings[0].Item.Name : SetupText.FromBios(part.Name ?? "");
            string name = string.Concat((title ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim(' ', '.', '-');
            var dlg = new SaveFileDialog { Title = "Save " + (part.Settings.Count == 1 ? "1 item" : part.Settings.Count + " items") + " as set", Filter = TweakSet.SaveFilter,
                DefaultExt = TweakSet.Extension, OverwritePrompt = true, FileName = name };
            if (Directory.Exists(tweaksDir)) dlg.InitialDirectory = tweaksDir;
            if (dlg.ShowDialog(owner) != true) return false;
            part.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
            try { File.WriteAllText(dlg.FileName, part.ToXml()); }
            catch (Exception ex)
            {
                Log("Save as set failed: " + ex.Message);
                Dialogs.Error(owner, "Save as set failed", ex.Message);
                return false;
            }
            Log(string.Format("Setup Tweaks: saved {0} selected {1} to {2}", part.Settings.Count, part.Settings.Count == 1 ? "item" : "items", dlg.FileName));
            foreach (var s in part.WithoutParent())
                Log("Setup Tweaks: '" + s.Item.Name + "' depends on '" + s.DependsOn + "', which is not in the set. It links to a setting of that label on the page the set is added to, if there is one.");
            return true;
        }

        private bool fillingTweaksPages;

        private void TweaksPageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (fillingTweaksPages) return;
            var c = TweaksPageBox.SelectedItem as TweaksMenu.CustomPage;
            if (c == null || c.Page == TweaksMenu.SelectedPage) return;
            TweaksMenu.SelectedPage = c.Page;
            tweaksOffset = -1;
            RefreshAll();
        }

        private void TweaksAddPageButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            var st = tweaksState;
            if (award == null || st == null || st.Unsupported != null || st.CustomPages.Count == 0) return;
            try
            {
                using (var selection = new TweaksMenu.PageSelectionEdit())
                {
                    var host = new PickDialog.Choice { Label = "Entry on", Selected = addPageHost >= 0 ? addPageHost : st.HostPage };
                    foreach (var p in st.Pages) host.Items.Add(new KeyValuePair<int, string>(p.Id, p.ToString()));
                    foreach (var c in st.CustomPages)
                        if (!host.Items.Any(x => x.Key == c.Page)) host.Items.Add(new KeyValuePair<int, string>(c.Page, c + ", custom"));
                    var setPick = new PickDialog.Choice { Label = "Settings", Selected = -1 };
                    setPick.Items.Add(new KeyValuePair<int, string>(-1, "(none: the page starts with a DUMMY label line)"));
                    var sets = TweakSet.FilesIn(tweaksDir);
                    for (int k = 0; k < sets.Count; k++) setPick.Items.Add(new KeyValuePair<int, string>(k, Path.GetFileNameWithoutExtension(sets[k])));
                    int mainCount = setup != null ? setup.Items.Count(i => i.Page == st.MainPage && (i.Flags & 0x0008) == 0) : 0;
                    var dlg = new PickDialog("Add custom page",
                        string.Format("Adds another custom page (ID {0}) opened by a '[Press Enter]' entry on the menu you pick. Each custom page has its own settings; " +
                        "one option ROM programs the settings of all pages. Pages scroll in setup when they have more lines than fit. Room for {1} more records.{2}",
                        st.NextFreePage, st.FreeRecords,
                        st.Tabbed ? "" : " The main menu has two columns with a fixed number of slots (" + mainCount + " entries now); an entry past the last slot may not show, so try it in the Setup screen and on the board."),
                        new[] { host, setPick }, "Add page", "Label", "Extra Tweaks", 30) { Owner = this };
                    if (dlg.ShowDialog() != true) return;

                    var sysModule = award.SystemModule;
                    var langModule = LanguageModule(award);
                    if (langModule == null) throw new InvalidOperationException("No _EN_CODE.BIN (GROUP0) module.");
                    byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                    var done = TweaksMenu.AddSubmenu(sys, ref lang, dlg.Result[0], dlg.TextResult);
                    int newPage = TweaksMenu.SelectedPage;
                    var legacy = bios.FindLegacyRomModule();
                    NftRom rom = null;
                    TweakSet set = null;
                    if (dlg.Result[1] >= 0)
                    {
                        set = TweakSet.FromXml(File.ReadAllText(sets[dlg.Result[1]]));
                        if (!PreviewSet(this, dlg.TextResult, sets[dlg.Result[1]], SetPreview.ForPage(set, sys, lang), out _, "Add page")) return;
                        if (ResolveClashes(set, sys, lang, "Add custom page", "Cancel: add the page without the set.", done))
                        {
                            rom = EditableRom(legacy);
                            done.AddRange(set.ApplyTo(sys, ref lang, rom, ApplyMode.Merge, SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F))));
                        }
                    }
                    done.AddRange(TweaksMenu.EnsureNotEmpty(sys, ref lang, newPage));
                    if (rom != null)
                        done.AddRange(award.CommitTweaks(set, sys, lang, SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F)), rom));
                    else
                    {
                        bios.ReplaceModule(sysModule, sys, null);
                        bios.ReplaceModule(langModule, lang, null);
                    }
                    Log("Setup Tweaks: " + string.Join("; ", done));
                    tweaksOffset = -1;
                    selection.Commit();
                    RefreshAll();
                }
            }
            catch (Exception ex)
            {
                ShowError("Add custom page", ex);
            }
        }

        private void TweaksRemovePageButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            var st = tweaksState;
            if (award == null || st == null) return;
            bool tab = st.StockPageSelected && st.AddedTabs.Any(t => t.Page == st.Page);
            if (!st.SubmenuPresent && !tab) return;
            string title = tab ? "Remove setup tab" : "Remove custom page";
            var undo = award.SaveEditState();
            try
            {
                using (var selection = new TweaksMenu.PageSelectionEdit())
                {
                    var sysModule = award.SystemModule;
                    var langModule = LanguageModule(award);
                    byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                    byte[] ext = SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
                    var settings = AwardSetup.Parse(sys, lang).Items.Where(i => st.IsSetting(i)).ToList();
                    if (!Confirm(string.Format("Remove the {3} '{0}' (page {1})? {4} its label lines and its {2} settings go, with the option ROM entries no other page uses. " +
                        "Their CMOS bits become free. Stock items and pages moved onto it must be moved off first.", st.Label, st.Page, settings.Count,
                        tab ? "setup tab" : "custom page", tab ? "The tab," : "Its entry,"), title)) return;
                    var legacy = bios.FindLegacyRomModule();
                    var rom = settings.Count == 0 ? null : EditableRom(legacy);
                    foreach (var it in settings.OrderByDescending(i => i.Offset)) TweaksMenu.DeleteItem(sys, it.Offset, lang);
                    var done = TweaksMenu.RemovePage(sys, ref lang, ext, st.Page);
                    if (rom != null) done.AddRange(TweakSet.PruneRom(sys, lang, rom));
                    if (rom != null && !tab && st.CustomPages.Count == 1)
                        done.Add("no custom page is left; the option ROM stays (adding a page in the Setup editor uses it again)");
                    byte[] pageRom = rom == null ? null : BuildRom(rom);
                    SyncSetup(rom, sys, ref lang);
                    bios.ReplaceModule(sysModule, sys, null);
                    if (!lang.SequenceEqual(langModule.GetData())) bios.ReplaceModule(langModule, lang, null);
                    if (pageRom != null) bios.InsertLegacyRom(pageRom, legacy.Name);
                    Log("Setup Tweaks: " + string.Join("; ", done));
                    tweaksOffset = -1;
                    selection.Commit();
                    undo = null;
                    RefreshAll();
                }
            }
            catch (Exception ex)
            {
                UndoEdit(undo);
                ShowError(title, ex);
            }
        }

        private void TweaksLiveButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            var st = tweaksState;
            if (award == null || st == null || !st.HasWorkPage) return;
            try
            {
                var sysModule = award.SystemModule;
                var langModule = LanguageModule(award);
                byte[] sys = sysModule.GetData(), lang = langModule.GetData();
                byte[] ext = SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
                var info = LiveValues.Detect(sys, lang, ext);
                if (info.Unsupported != null) throw new InvalidOperationException(info.Unsupported);
                var rom = ReadTableRom();
                var cr = award.CommandRateHookInfo;
                bool crOn = cr != null && cr.State == CommandRateHook.HookState.Applied;
                var suggested = LiveValues.Suggest(sys, lang, rom, crOn ? cr.CmosIndex : -1, crOn ? cr.CmosBit : 0);
                // lines on other custom pages are kept as they are
                var records = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == st.Page).ToList();
                var page = records.Select(i => i.Offset).ToList();
                var stock = records.Where(i => LiveValues.CanMapStock(st, i)).OrderBy(i => i.Row).ToList();
                var mine = info.Lines.Where((l, k) => page.Contains(info.Records[k])).ToList();
                foreach (var existing in mine.Where(l => stock.Any(i => i.Offset == l.After)))
                {
                    int index = suggested.FindIndex(l => l.After == existing.After);
                    if (index < 0) suggested.Add(existing);
                    else if (existing.Format == 0) suggested[index] = existing;
                }
                var others = info.Lines.Where((l, k) => !page.Contains(info.Records[k])).ToList();
                // lines on other pages stay as they are (they are rebuilt with this page's lines in the shared block)
                var items = suggested.Select(l => l.Description).ToList();
                var ticked = suggested.Select(l => mine.Any(m => m.After == l.After || m.After < 0 && m.Label == l.Label)).ToList();
                if (items.Count == 0 && stock.Count == 0) throw new InvalidOperationException("No supported settings on this page.");
                int MapStock(Window owner)
                {
                    var editor = new RegisterReadingDialog(stock, suggested) { Owner = owner };
                    if (editor.ShowDialog() != true) return -1;
                    var line = editor.Reading;
                    int index = suggested.FindIndex(l => l.After == line.After);
                    if (index < 0)
                    {
                        index = suggested.Count;
                        suggested.Add(line);
                        items.Add(line.Description);
                    }
                    else
                    {
                        suggested[index] = line;
                        items[index] = line.Description;
                    }
                    return index;
                }
                var dlg = new CheckListDialog("Current values",
                    "Tick the settings that show the value the chipset register holds when setup is open, inline next to the option or as a read-only 'Current ...' line below them " +
                    "using the first register field. Use Map stock item to add or edit a read-only PCI field by record. The preview uses question marks. " +
                    (st.ExtraRange ? "Inline readings share space with settings. Allow 50 bytes for the first reading and 8 per additional reading, plus any links. " : "") +
                    "Each separate line takes one record. Experimental.",
                    items, ticked, "Apply", stock.Count == 0 ? null : new Func<Window, int>(MapStock)) { Owner = this };
                if (dlg.ShowDialog() != true) return;
                var chosen = suggested.Where((l, k) => dlg.Checked[k]).ToList();
                if (chosen.Count > 0)
                {
                    bool separateBefore = mine.Count > 0 && mine.All(m => !m.Inline);
                    var mode = Dialogs.Ask(this, DialogKind.Question, "Current values", "Where should the values go?", null,
                        new DialogChoice("Inline, next to the option", MessageBoxResult.Yes)
                        {
                            Description = "\"(12)\" in the setting's own line, just left of its [option]. Saves space; labels must leave room " +
                                          "(about 22 characters for a 2-digit value), longer ones get a separate line.",
                            IsDefault = !separateBefore,
                        },
                        new DialogChoice("Separate lines", MessageBoxResult.No) { Description = "A read-only 'Current ...' line below each setting.", IsDefault = separateBefore },
                        DialogChoice.Cancel());
                    if (mode == MessageBoxResult.Cancel) return;
                    foreach (var l in chosen) l.Inline = false;
                    if (mode == MessageBoxResult.Yes)
                        foreach (var l in chosen)
                        {
                            string name = (TweaksMenu.ReadItemText(sys, lang, l.After).Name ?? "").TrimEnd();
                            l.Inline = true;
                            if (name.Length > LiveValues.InlineRoom(l))
                            {
                                l.Inline = false;
                                Log(string.Format("Setup Tweaks: '{0}' is too long for an inline value ({1} > {2} characters), it gets a separate line.", name, name.Length, LiveValues.InlineRoom(l)));
                            }
                        }
                }
                if (others.Count > 0) Log(string.Format("Setup Tweaks: {0} current value line{1} on other pages kept.", others.Count, others.Count == 1 ? "" : "s"));
                var log = LiveValues.Apply(sys, ref lang, ext, st.Page, chosen.Concat(others).ToList());
                if (log.Count == 0) return;
                bios.ReplaceModule(sysModule, sys, null);
                bios.ReplaceModule(langModule, lang, null);
                LogLines(log);
                var now = LiveValues.Detect(sys, lang, ext);
                if (now.Block >= 0)
                    Log("Setup Tweaks: before flashing, check in DOS that 'debug' > '" + now.DebugCommands.Replace(" and ", "' and '") + "' show zeros on the current BIOS (both areas must be unused at run time).");
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Current values", ex);
            }
        }

        private string PickTweakSet(Window owner, string label)
        {
            // the Library's sets in a list, a file elsewhere through Browse
            var sets = TweakSet.FilesIn(tweaksDir);
            string path = null;
            if (sets.Count > 0)
            {
                var pick = new PickDialog.Choice { Label = "Set", Selected = 0 };
                for (int k = 0; k < sets.Count; k++) pick.Items.Add(new KeyValuePair<int, string>(k, Path.GetFileNameWithoutExtension(sets[k])));
                pick.Items.Add(new KeyValuePair<int, string>(-1, "Browse for another file..."));
                var dlg = new PickDialog("Add set to page", string.Format("Which set goes onto page '{0}'? The list shows the sets in Library\\Tweaks.",
                    label), new[] { pick }, "Next") { Owner = owner };
                if (dlg.ShowDialog() != true) return null;
                if (dlg.Result[0] >= 0) path = sets[dlg.Result[0]];
            }
            if (path == null) path = ChooseFile("Import Setup Tweaks set", TweakSet.FileFilter, InitialDir(tweaksDir),owner);
            return path;
        }

        /// <summary>Shows the set's settings to tick and cuts the set down to them. False = cancelled.</summary>
        private bool PreviewSet(Window owner, string label, string path, SetPreview preview, out AddSetMode mode, string newPage = null)
        {
            var dlg = new AddSetDialog(label, preview.Set.Name ?? Path.GetFileNameWithoutExtension(path), preview, BootSteps((AwardBios)bios), newPage) { Owner = owner };
            bool ok = dlg.ShowDialog() == true;
            mode = dlg.Mode;
            if (ok) preview.Apply(dlg.Ticked, mode);
            return ok;
        }

        private void TweaksImportButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || tableRom == null) return;
            string label = tweaksState?.Label ?? "?";
            string path = PickTweakSet(this,label);
            if (path == null) return;

            try
            {
                var set = TweakSet.FromXml(File.ReadAllText(path));
                bool pageEmpty = setup == null || !setup.Items.Any(i => tweaksState != null && tweaksState.IsSetting(i));
                var langModule = LanguageModule(award);
                if (langModule == null) throw new InvalidOperationException("No _EN_CODE.BIN (GROUP0) module.");
                byte[] sys = award.SystemModule.GetData();
                byte[] lang = langModule.GetData();

                const string Adding = "Add set to page";
                var preview = BusyWindow.Run(Adding, "Checking which settings fit this BIOS...", () => SetPreview.ForPage(set, sys, lang));
                if (!PreviewSet(this, label, path, preview, out var choice)) return;
                bool newOnly = choice == AddSetMode.NewOnly;
                var mode = choice == AddSetMode.Replace ? ApplyMode.Replace
                         : choice == AddSetMode.Merge || (pageEmpty && !newOnly) ? ApplyMode.Merge : ApplyMode.Add;
                var moves = new List<string>();
                if (!ResolveClashes(set, sys, lang, "Add set to page", "Cancel: don't add it.", moves, mode, allowSharing: !newOnly)) return;
                foreach (var m in moves) Log("Setup Tweaks: " + m);

                var legacy = bios.FindLegacyRomModule();
                var rom = EditableRom(legacy);
                var log = BusyWindow.Run(Adding, "Adding the settings and checking the image...", () =>
                {
                    byte[] ext = SafeData(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F));
                    var lines = set.ApplyTo(sys, ref lang, rom, mode, ext);
                    lines.AddRange(RemovePlaceholder(award, sys, lang));
                    lines.AddRange(award.CommitTweaks(set, sys, lang, ext, rom));
                    return lines;
                });
                Log("Setup Tweaks: imported " + path);
                LogLines(log);
                foreach (var warning in log.Where(x=>x.StartsWith("Current Values limit reached.",StringComparison.Ordinal) || x.StartsWith(TweakSet.NoReadout,StringComparison.Ordinal)))
                    Dialogs.Show(this,warning,"Import set",MessageBoxButton.OK,MessageBoxImage.Warning);
                tweaksOffset = -1;
                RefreshAll();
            }
            catch (Exception ex)
            {
                ShowError("Import set", ex);
            }
        }

        private void TweaksSaveRomButton_Click(object sender, RoutedEventArgs e)
        {
            byte[] data = SafeData(bios != null ? bios.FindLegacyRomModule() : null);
            if (data == null) return;
            string path = ChooseSaveFile("Save option ROM", RomFilter, NftRomName);
            if (path == null) return;
            try
            {
                File.WriteAllBytes(path, data);
                Log("Setup Tweaks: option ROM saved to " + path);
            }
            catch (Exception ex)
            {
                ShowError("Save ROM", ex);
            }
        }

        private void TweaksEmulateButton_Click(object sender, RoutedEventArgs e)
        {
            var legacy = bios != null ? bios.FindLegacyRomModule() : null;
            byte[] data = SafeData(legacy);
            if (data == null) return;
            try
            {
                var win = new EmulatorWindow { Owner = this };
                win.SetRom(legacy.Name + " (from the BIOS image)", data);
                win.Show();
            }
            catch (Exception ex)
            {
                ShowError("Open emulator", ex);
            }
        }

        #endregion
    }
}
