using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>What the ROMSIP editor needs from the main window.</summary>
    public sealed class RomsipEditorActions
    {
        public Func<object> ImageIdentity { get; set; }
        /// <summary>First byte the image stores per table (80h on the oldest boards, else 0): the ones before it can't be edited.</summary>
        public Func<int> FirstByte { get; set; }
        /// <summary>The image's tables now (null: none).</summary>
        public Func<byte[][]> Current { get; set; }
        /// <summary>The tables as the file was opened.</summary>
        public Func<byte[][]> Loaded { get; set; }
        /// <summary>Location text of the tables, per table index.</summary>
        public Func<int, string> Where { get; set; }
        /// <summary>Writes the tables into the image (what = log text). True when done.</summary>
        public Func<byte[][], string, bool> Apply { get; set; }
        public Action ExportCurrent { get; set; }
        public Action ExportMcp { get; set; }
        public Func<bool> HasMcp { get; set; }
        public Func<string> LibraryDir { get; set; }
        public Func<string, string, string, string> Prompt { get; set; }
        public Func<string> ChooseFile { get; set; }
        public Action<string> Log { get; set; }
        /// <summary>When this BIOS uses each table (emulated selection code); null when unknown.</summary>
        public Func<RomsipSelection.Result> Roles { get; set; }
        /// <summary>Setup-selectable ROMSIP profiles in the image (null: not an Award image).</summary>
        public Func<RomsipProfiles.Info> ProfilesInfo { get; set; }
        /// <summary>Setup items that can pick the profile (native pages and the Setup extension).</summary>
        public Func<List<RomsipProfileField>> ProfileFields { get; set; }
        /// <summary>Installs the profiles on CMOS index/mask; a null list removes them. True when done.</summary>
        public Func<IList<RomsipProfiles.Profile>, int, int, bool> ApplyProfiles { get; set; }
    }

    /// <summary>
    /// ROMSIP tab (built in code): library sets on the left with a filter, the image's tables with FSB codes and change
    /// counts, and an editable 16 x 16 byte grid of the selected table. Edits stay in the editor until "Apply edits"
    /// writes all tables; a library set serves as the comparison (red) and can be taken whole, per table or per byte.
    /// </summary>
    public sealed class RomsipEditorView : UserControl
    {
        private readonly RomsipEditorActions actions;
        private readonly TextBox filter = new TextBox { Margin = new Thickness(0, 4, 0, 4) };
        private readonly ListBox library = new ListBox();
        private readonly DataGrid tables = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserSortColumns = false, Height = 168, Margin = new Thickness(0, 0, 0, 6),
        };
        private readonly Border[] cells = new Border[256];
        private readonly TextBlock[] cellText = new TextBlock[256];
        private readonly Border gridHost = new Border { Focusable = true, FocusVisualStyle = null, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left };
        private string typed = "";
        private readonly List<byte[][]> undo = new List<byte[][]>(), redo = new List<byte[][]>();
        private readonly Button undoButton, redoButton;
        private bool pending;
        private object imageIdentity;
        private readonly TextBlock[] rowLabels = new TextBlock[16];
        // side-by-side pane: the same table from another source, read-only
        private readonly Border[] sideCells = new Border[256];
        private readonly TextBlock[] sideText = new TextBlock[256];
        private readonly TextBlock[] sideLabels = new TextBlock[16];
        private readonly ComboBox sideSource = new ComboBox { MinWidth = 190, Margin = new Thickness(0, 0, 8, 4) };
        private readonly TextBlock sideTitle = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4), TextTrimming = TextTrimming.CharacterEllipsis };
        private UIElement sideGrid;
        private readonly StackPanel sidePane = new StackPanel { Margin = new Thickness(24, 0, 0, 0) };
        private readonly TextBlock byteInfo = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, FontFamily = Theme.MonoFont };
        private readonly TextBlock status = new TextBlock { Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        private readonly Button applyEdits;
        private Button applySet;
        private List<RomsipItem> items = new List<RomsipItem>();
        private byte[][] work, current, loaded;
        private int table, focused = -1, anchor = -1;
        private List<FidTiming> timings=new List<FidTiming>();
        private RomsipSelection.Result roles;
        private RomsipTablesWindow tablesWindow;
        private object rolesFor;
        private bool filling;
        // Design-system tokens (live brushes, they follow the light/dark theme). Diff precedence: edited > set > file.
        private static Brush CellBorder { get { return Theme.Brush("BorderSubtle"); } }
        private static Brush FocusBorder { get { return Theme.Brush("Accent"); } }
        private static Brush CellBack { get { return Theme.Brush("Surface"); } }
        private static Brush Normal { get { return Theme.Brush("TextPrimary"); } }
        private static Brush RangeBack { get { return Theme.Brush("SelectedStrong"); } }
        private static Brush EntryBack { get { return Theme.Brush("Selected"); } }         // the cursor's FID entry
        private static Brush LockedBack { get { return Theme.Brush("Hover"); } }
        private static Brush LockedText { get { return Theme.Brush("TextMuted"); } }
        private static Brush Muted { get { return Theme.Brush("TextMuted"); } }
        private const string Edited = "DiffEdited", SetDiff = "DiffSet", FileDiff = "DiffFile";

        private static Brush Bg(string diff) { return Theme.Brush(diff + "Bg"); }
        private static Brush Edge(string diff) { return Theme.Brush(diff + "Border"); }
        private static Brush Ink(string diff) { return Theme.Brush(diff + "Text"); }

        public RomsipEditorView(RomsipEditorActions actions)
        {
            this.actions = actions;
            // Hex editor layout (Ivan's pick, variant C): a menu strip with undo/redo and Apply on the right, the comparison
            // library on the left, tables and the byte grid in the middle, a status line at the bottom. The grid, the
            // tables list and the library have right-click menus with the same commands.
            var page = new DockPanel { Margin = new Thickness(8) };

            var strip = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(undoButton = CommandUi.Icon(CommandUi.Undo, "Undo (Ctrl+Z)", () => Travel(undo, redo)));
            right.Children.Add(redoButton = CommandUi.Icon(CommandUi.Redo, "Redo (Ctrl+Y)", () => Travel(redo, undo)));
            right.Children.Add(CommandUi.BarSeparator());
            right.Children.Add(applyEdits = CommandUi.Button("Apply to image", () => ApplyEdits(), CommandUi.Check, true, "Write the edited tables into the BIOS image"));
            DockPanel.SetDock(right, Dock.Right);
            strip.Children.Add(right);
            var menu = new Menu { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
            // filled again each time it opens: what is enabled depends on the image and the selection
            var edit = TopMenu("_Edit", EditMenuItems(false));
            edit.SubmenuOpened += (s, e) =>
            {
                if (e.OriginalSource != edit) return;
                edit.Items.Clear();
                foreach (var it in EditMenuItems(false)) edit.Items.Add(it);
            };
            menu.Items.Add(edit);
            menu.Items.Add(TopMenu("_Table", TableMenuItems()));
            menu.Items.Add(TopMenu("_Compare", new object[]
            {
                CommandUi.Item("Take selection from set", () => TakeFromSet(false), "Ctrl+T"),
                CommandUi.Item("Take table from set", () => TakeFromSet(true), "Ctrl+Shift+T"),
                CommandUi.Item("Apply set to image", ApplySelectedSet),
                CommandUi.Item("Map set to tables...", MapSet),
                CommandUi.Item("Take whole set (stage as edits)", TakeWholeSet),
                CommandUi.Sep(),
                CommandUi.Item("Next difference", () => NextDifference(1), "F8"),
                CommandUi.Item("Previous difference", () => NextDifference(-1), "Shift+F8"),
                CommandUi.Sep(),
                CommandUi.Item("No comparison", () => { library.SelectedItem = null; }),
            }));
            menu.Items.Add(TopMenu("_S2K", new object[]
            {
                CommandUi.Item("Edit S2K timings...", EditTimings, "F2"),
                CommandUi.Item("Compare FIDs / S2K...", CompareTimings),
            }));
            menu.Items.Add(TopMenu("_Library", LibraryMenuItems()));
            menu.Items.Add(TopMenu("_Profiles", new object[]
            {
                CommandUi.Item("Setup profiles...", EditProfiles),
            }));
            var mcp = CommandUi.Item("Export MCP strap tables...", () => actions.ExportMcp?.Invoke());
            var export = TopMenu("E_xport", new object[]
            {
                CommandUi.Item("Export the image's set...", () => actions.ExportCurrent?.Invoke()),
                mcp,
                CommandUi.Sep(),
                CommandUi.Item("Copy table as hex", CopyTableHex),
            });
            export.SubmenuOpened += (s, e) => mcp.IsEnabled = actions.HasMcp?.Invoke() == true;
            menu.Items.Add(export);
            strip.Children.Add(menu);
            var bar = new Border { Child = strip };
            var barStyle = Application.Current?.TryFindResource("CommandBar") as Style;
            if (barStyle != null) bar.Style = barStyle;
            DockPanel.SetDock(bar, Dock.Top);
            page.Children.Add(bar);

            // status line
            var statusLine = new DockPanel();
            status.Margin = new Thickness(12, 0, 0, 0);
            status.TextWrapping = TextWrapping.NoWrap;
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            status.Foreground = (Brush)Application.Current?.TryFindResource("WarningTextBrush") ?? Brushes.DarkOrange;
            status.MaxWidth = 520;
            DockPanel.SetDock(status, Dock.Right);
            statusLine.Children.Add(status);
            byteInfo.Margin = new Thickness(0);
            byteInfo.TextWrapping = TextWrapping.NoWrap;
            byteInfo.TextTrimming = TextTrimming.CharacterEllipsis;
            statusLine.Children.Add(byteInfo);
            var statusBar = new Border { Child = statusLine };
            var sbStyle = Application.Current?.TryFindResource("StatusBar") as Style;
            if (sbStyle != null) statusBar.Style = sbStyle;
            DockPanel.SetDock(statusBar, Dock.Bottom);
            page.Children.Add(statusBar);

            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // left: comparison library
            var left = new DockPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            tools.Children.Add(CommandUi.Icon(CommandUi.Folder, "Browse for a set file...", Browse));
            tools.Children.Add(CommandUi.Icon(CommandUi.Refresh, "Rescan Library\\ROMSIP", () => { ScanLibrary(); Show(); }));
            tools.Children.Add(CommandUi.Icon(CommandUi.Save, "Save edits as set...", SaveAsSet));
            DockPanel.SetDock(tools, Dock.Right);
            head.Children.Add(tools);
            var title = Text("COMPARISON SET", "Caption");
            title.FontWeight = FontWeights.SemiBold;
            title.VerticalAlignment = VerticalAlignment.Center;
            title.Margin = new Thickness(0);
            title.ToolTip = "Sets in Library\\ROMSIP. Bytes that differ from the selected set show in red and can be taken per selection, per table or whole.";
            head.Children.Add(title);
            DockPanel.SetDock(head, Dock.Top);
            left.Children.Add(head);
            filter.ToolTip = "Filter by name";
            filter.TextChanged += (s, e) => FillLibrary();
            DockPanel.SetDock(filter, Dock.Top);
            left.Children.Add(filter);
            library.DisplayMemberPath = "Display";
            library.SelectionChanged += (s, e) => { if (!filling) Show(); };
            library.ContextMenu = CommandUi.Menu(LibraryMenuItems());
            library.MouseDoubleClick += (s, e) => { if (library.SelectedItem != null) CommandUi.Run(ApplySelectedSet, this); };
            applySet = CommandUi.Button("Apply set to image", ApplySelectedSet, CommandUi.Check, true,
                "Writes the selected set into the image as it is (same number of tables). Double-click a set does the same.");
            applySet.HorizontalAlignment = HorizontalAlignment.Stretch;
            applySet.Margin = new Thickness(0, 8, 0, 0);
            applySet.IsEnabled = false;
            DockPanel.SetDock(applySet, Dock.Bottom);
            left.Children.Add(applySet);
            left.Children.Add(library);
            Grid.SetColumn(left, 0);
            root.Children.Add(left);

            // middle: tables and the grid
            var middle = new DockPanel();
            tables.Columns.Add(new DataGridTextColumn { Header = "Table", Binding = new System.Windows.Data.Binding("Index"), Width = 56 });
            tables.Columns.Add(new DataGridTextColumn { Header = "Offset", Binding = new System.Windows.Data.Binding("Offset"), Width = 80 });
            tables.Columns.Add(new DataGridTextColumn { Header = "CPU group", Binding = new System.Windows.Data.Binding("CpuGroup"), Width = 90 });
            tables.Columns.Add(new DataGridTextColumn { Header = "FSB codes (0C-0F)", Binding = new System.Windows.Data.Binding("Current"), Width = 140 });
            tables.Columns.Add(new DataGridTextColumn { Header = "Used when", Binding = new System.Windows.Data.Binding("Role"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            tables.Columns.Add(new DataGridTextColumn { Header = "Edited / vs file", Binding = new System.Windows.Data.Binding("Changed"), Width = 120 });
            tables.Columns.Add(new DataGridTextColumn { Header = "vs set", Binding = new System.Windows.Data.Binding("Selected"), Width = 130 });
            // hex offsets, FSB codes and diff counts in the mono font
            var monoCell = Application.Current?.TryFindResource("MonoCell") as Style;
            if (monoCell != null)
                foreach (int c in new[] { 1, 3, 5, 6 }) ((DataGridTextColumn)tables.Columns[c]).ElementStyle = monoCell;
            tables.SelectionChanged += (s, e) => { if (!filling && tables.SelectedIndex >= 0) { table = tables.SelectedIndex; ShowTable(); } };
            tables.ContextMenu = CommandUi.Menu(TableMenuItems());
            DockPanel.SetDock(tables, Dock.Top);
            middle.Children.Add(tables);

            var legend = Legend();
            DockPanel.SetDock(legend, Dock.Top);
            middle.Children.Add(legend);
            var mainGrid = BuildGrid();
            var mainHead = Text("Working copy (editable)", "Caption");
            mainHead.FontWeight = FontWeights.SemiBold;
            mainHead.Margin = new Thickness(0, 6, 0, 8);
            var mainPane = new StackPanel();
            mainPane.Children.Add(mainHead);
            mainPane.Children.Add(mainGrid);
            foreach (var x in new[] { "Comparison set", "File as opened", "Image before edits", "Hidden" }) sideSource.Items.Add(x);
            sideSource.SelectedIndex = 0;
            sideSource.ToolTip = "What the right-hand grid shows next to the working copy. Bytes that differ keep their colour on both sides.";
            sideSource.SelectionChanged += (s, e) => ShowTable();
            var sideHead = new DockPanel();
            sideHead.Children.Add(sideSource);
            sideHead.Children.Add(sideTitle);
            sidePane.Children.Add(sideHead);
            sideGrid = BuildSideGrid();
            sidePane.Children.Add(sideGrid);
            var pair = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            pair.Children.Add(mainPane);
            pair.Children.Add(sidePane);
            // a hidden pane leaves a "show" switch next to the working copy
            var gridView = pair;
            var gridMenu = new ContextMenu();
            gridMenu.Opened += (s, e) => { gridMenu.Items.Clear(); foreach (var it in EditMenuItems(true)) gridMenu.Items.Add(it); };
            gridHost.ContextMenu = gridMenu;
            gridHost.MouseRightButtonDown += (s, e) => gridHost.Focus();
            middle.Children.Add(new ScrollViewer { Content = gridView, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Grid.SetColumn(middle, 2);
            root.Children.Add(middle);
            page.Children.Add(root);
            Content = page;
            IsVisibleChanged += (s, e) => { if (IsVisible && pending) Reload(); };
            ScanLibrary();
        }

        private static MenuItem TopMenu(string header, object[] items)
        {
            var top = new MenuItem { Header = header };
            foreach (var i in items) top.Items.Add(i);
            return top;
        }

        /// <summary>Edit commands: for the Edit menu, and (selection = true) for the grid's right-click menu.</summary>
        private object[] EditMenuItems(bool selection)
        {
            var list = new List<object>();
            if (selection && focused >= 0)
                list.Add(CommandUi.Section(SelStart == SelEnd ? string.Format("Byte {0:X2}h", focused) : string.Format("Selection {0:X2}h-{1:X2}h", SelStart, SelEnd)));
            if (!selection)
            {
                var u = CommandUi.Item("Undo", () => Travel(undo, redo), "Ctrl+Z");
                var r = CommandUi.Item("Redo", () => Travel(redo, undo), "Ctrl+Y");
                u.IsEnabled = undo.Count > 0; r.IsEnabled = redo.Count > 0;
                list.Add(u); list.Add(r); list.Add(CommandUi.Sep());
            }
            list.Add(CommandUi.Item("Copy hex", CopyRange, "Ctrl+C"));
            list.Add(CommandUi.Item("Paste hex", PasteRange, "Ctrl+V"));
            list.Add(CommandUi.Item("Fill selection...", FillRange));
            list.Add(CommandUi.Item("Edit byte bits...", () => EditBits(focused, false), "Ctrl+B"));
            if (!selection || focused >= 128) list.Add(CommandUi.Item("Edit FID entry bits...", () => EditBits(focused, true), "Ctrl+E"));
            list.Add(CommandUi.Item("Restore from image", RestoreRange, "Del"));
            list.Add(CommandUi.Item("Select all", () => { if (focused < 0) focused = 0; anchor = 0; Select(255, true); }, "Ctrl+A"));
            if (!selection) list.Add(CommandUi.Item("Go to offset...", GoTo, "Ctrl+G"));
            list.Add(CommandUi.Sep());
            list.Add(CommandUi.Item("Take selection from set", () => TakeFromSet(false), "Ctrl+T"));
            if (!selection || focused >= 128)
            {
                list.Add(CommandUi.Item("Copy FID entry to tables...", () => CopyTable(true)));
                list.Add(CommandUi.Item("Edit S2K timings...", EditTimings, "F2"));
            }
            if (!selection)
            {
                list.Add(CommandUi.Sep());
                var rv = CommandUi.Item("Revert all edits", () => CommitEdit(Clone(current)), null, true);
                rv.IsEnabled = HasPendingEdits;
                list.Add(rv);
            }
            if (work == null) foreach (var o in list) if (o is MenuItem m) m.IsEnabled = false;
            return list.ToArray();
        }

        private object[] TableMenuItems()
        {
            return new object[]
            {
                CommandUi.Item("Next table", () => MoveTable(1), "Ctrl+PgDn"),
                CommandUi.Item("Previous table", () => MoveTable(-1), "Ctrl+PgUp"),
                CommandUi.Sep(),
                CommandUi.Item("All tables...", ShowAllTables, "Ctrl+Shift+A"),
                CommandUi.Sep(),
                CommandUi.Item("Copy table to...", () => CopyTable(false)),
                CommandUi.Item("Take table from set", () => TakeFromSet(true), "Ctrl+Shift+T"),
                CommandUi.Item("Restore table from file", RestoreTableFromFile),
            };
        }

        private object[] LibraryMenuItems()
        {
            return new object[]
            {
                CommandUi.Item("Apply set to image", ApplySelectedSet),
                CommandUi.Item("Map set to tables...", MapSet),
                CommandUi.Item("Show all tables of the set...", ShowAllTables),
                CommandUi.Sep(),
                CommandUi.Item("Browse for a set...", Browse),
                CommandUi.Item("Rescan library", () => { ScanLibrary(); Show(); }),
                CommandUi.Item("Save edits as set...", SaveAsSet),
                CommandUi.Sep(),
                CommandUi.Item("No comparison", () => { library.SelectedItem = null; }),
            };
        }

        private UIElement Legend()
        {
            var p = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
            void Swatch(Brush back, Brush edge, Brush fore, bool bold, string label)
            {
                p.Children.Add(new Border { Width = 24, Height = 18, CornerRadius = new CornerRadius(3), Background = back, BorderBrush = edge, BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 6, 0), Child = new TextBlock { Text = "3A", FontSize = 10.5, FontFamily = Theme.MonoFont, Foreground = fore,
                    FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
                p.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12,
                    Foreground = (Brush)Application.Current?.TryFindResource("TextSecondaryBrush") ?? Brushes.Gray });
            }
            Swatch(Bg(Edited), Edge(Edited), Ink(Edited), true, "edited, not applied");
            Swatch(Bg(FileDiff), Edge(FileDiff), Ink(FileDiff), true, "differs from the file as opened");
            Swatch(Bg(SetDiff), Edge(SetDiff), Ink(SetDiff), true, "differs from the comparison set");
            Swatch(RangeBack, FocusBorder, Normal, false, "selection");
            p.ToolTip = "Type two hex digits to change a byte. Arrows, Tab, Home/End and Enter move; Shift extends the selection; Esc cancels. " +
                        "00-03 signature (read-only), 0C-0F FSB codes (0Ch 100, 10h 133, 14h 166, 18h 200 MHz), 80-FF sixteen 8-byte FID entries.";
            return p;
        }

        /// <summary>Moves to the next (or previous) byte that differs from the side pane's table, or from the image when the pane is hidden;
        /// wraps around and continues into the next tables.</summary>
        private void NextDifference(int dir)
        {
            if (work == null) return;
            int n = work.Length * 256, start = table * 256 + Math.Max(focused, 0);
            for (int step = 1; step <= n; step++)
            {
                int pos = ((start + dir * step) % n + n) % n, t = pos / 256, i = pos % 256;
                byte[] other = OtherFor(t);
                if (other == null || other[i] == work[t][i]) continue;
                if (t != table) tables.SelectedIndex = t;
                Select(i);
                gridHost.Focus();
                return;
            }
            status.Text = "No differences.";
        }

        private byte[] OtherFor(int t)
        {
            switch (sideSource.SelectedIndex)
            {
                case 0: var sel = library.SelectedItem as RomsipItem; return sel != null && t < sel.Tables.Length ? sel.Tables[t] : null;
                case 1: return loaded != null && t < loaded.Length ? loaded[t] : null;
                default: return current != null && t < current.Length ? current[t] : null;
            }
        }

        /// <summary>The bytes before this one can't be edited: the signature, or 00h-7Fh when the BIOS stores only the FID entries.</summary>
        private int Locked { get { return Math.Max(4, actions.FirstByte?.Invoke() ?? 0); } }

        private string LockedNote
        {
            get
            {
                return Locked > 4 ? "This BIOS stores only bytes 80h-FFh of its tables, 00h-7Fh can't be edited." : "The signature (00h-03h) can't be edited.";
            }
        }

        /// <summary>RWEverything-style bit editor for one byte, or for the 8-byte FID entry (with the S2K fields tinted and decoded).</summary>
        private void EditBits(int at, bool entry)
        {
            if (work == null) return;
            if (at < 0) { status.Text = "Click a byte first."; return; }
            if (entry && at < 128) { status.Text = "FID entries are at 80h-FFh."; return; }
            int start = entry ? at & ~7 : at, count = entry ? 8 : 1;
            var bytes = work[table].Skip(start).Take(count).ToArray();
            var labels = Enumerable.Range(start, count).Select(k => k.ToString("X2") + "h").ToArray();
            var locked = Enumerable.Range(start, count).Select(k => k < Locked).ToArray();
            var fields = new List<BitEditDialog.Field>();
            string title, note = null;
            if (entry)
            {
                int fid = (start - 128) / 8;
                title = string.Format("Table {0}, FID {1:X}h entry ({2} nominal), {3:X2}h-{4:X2}h", table + 1, fid, Romsip.Multiplier(start), start, start + 7);
                note = "Click a bit to flip it or type hex under a byte. SIP names are AMD's, the S2K fields are inferred (experimental): wrong values can prevent POST.";
                // Bytes 0-4 = the CPU's serial init packet (bits 0-33, sent LSB first), field names from AMD's K7 SIP layout
                // (from digitalbath on hardwareluxx; it fits the entries: Start and SysPushPull are always 1).
                fields.Add(new BitEditDialog.Field { Name = "SysAddRecMuxPreload", Byte = 0, Shift = 3, Width = 3, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xFD, 0xE6, 0x8A) });
                fields.Add(new BitEditDialog.Field { Name = "SysDataMuxPreload", Byte = 0, Shift = 6, Width = 3, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xA7, 0xF3, 0xD0) });
                fields.Add(new BitEditDialog.Field { Name = "SysAddClkDly", Byte = 1, Shift = 3, Width = 3, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xC7, 0xD2, 0xFE) });
                fields.Add(new BitEditDialog.Field { Name = "SysDCDelay", Byte = 2, Shift = 0, Width = 4, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xFE, 0xCA, 0xCA) });
                fields.Add(new BitEditDialog.Field { Name = "SysAddDly", Byte = 2, Shift = 6, Width = 2, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xD9, 0xF9, 0x9D) });
                fields.Add(new BitEditDialog.Field { Name = "SysDataOddDly", Byte = 3, Shift = 0, Width = 2, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xA5, 0xF3, 0xFC) });
                fields.Add(new BitEditDialog.Field { Name = "SysDataEvenDly", Byte = 3, Shift = 2, Width = 2, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xF5, 0xD0, 0xFE) });
                fields.Add(new BitEditDialog.Field { Name = "SysDataOddClkDly", Byte = 3, Shift = 4, Width = 3, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xFF, 0xED, 0xD5) });
                fields.Add(new BitEditDialog.Field { Name = "SysDataEvenClkDly", Byte = 3, Shift = 7, Width = 3, Group = "CPU SIP packet (bytes 0-4)", Tint = Color.FromRgb(0xE7, 0xE5, 0xE4) });
                fields.Add(new BitEditDialog.Field { Name = "SYSDCIN", Byte = 6, Shift = 0, Width = 4, Group = "Chipset S2K (inferred)", Tint = Color.FromRgb(0xBF, 0xDB, 0xFE) });
                fields.Add(new BitEditDialog.Field { Name = "SYSDCOUT", Byte = 6, Shift = 4, Width = 2, Group = "Chipset S2K (inferred)", Tint = Color.FromRgb(0xBB, 0xF7, 0xD0) });
                fields.Add(new BitEditDialog.Field { Name = "RD→WR", Byte = 7, Shift = 0, Width = 2, Group = "Chipset S2K (inferred)", Tint = Color.FromRgb(0xFE, 0xD7, 0xAA), Format = v => (v + 1) + (v == 0 ? " clock" : " clocks") });
                fields.Add(new BitEditDialog.Field { Name = "WR→RD", Byte = 7, Shift = 2, Width = 1, Group = "Chipset S2K (inferred)", Tint = Color.FromRgb(0xE9, 0xD5, 0xFF), Format = v => (v + 1) + (v == 0 ? " clock" : " clocks") });
                fields.Add(new BitEditDialog.Field { Name = "WRDATA", Byte = 7, Shift = 3, Width = 3, Group = "Chipset S2K (inferred)", Tint = Color.FromRgb(0xFB, 0xCF, 0xE8) });
            }
            else title = string.Format("Table {0}, byte {1:X2}h", table + 1, start);
            var dlg = new BitEditDialog(title, bytes, labels, locked, fields, note) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true || dlg.Result == null) { gridHost.Focus(); return; }
            var next = Clone(work);
            Array.Copy(dlg.Result, 0, next[table], start, count);
            CommitEdit(next);
            Select(at);
            gridHost.Focus();
        }

        private void MoveTable(int by)
        {
            if (work == null) return;
            int t = table + by;
            if (t >= 0 && t < work.Length) tables.SelectedIndex = t;
        }

        private void RestoreTableFromFile()
        {
            if (work == null || loaded == null || loaded.Length != work.Length) { status.Text = "The file as opened has no matching table."; return; }
            var next = Clone(work);
            next[table] = (byte[])loaded[table].Clone();
            CommitEdit(next);
        }

        private void CopyTableHex()
        {
            if (work == null) return;
            var lines = Enumerable.Range(0, 16).Select(r => (r * 16).ToString("X2") + ": " + string.Join(" ", work[table].Skip(r * 16).Take(16).Select(x => x.ToString("X2"))));
            try { Clipboard.SetText(string.Join(Environment.NewLine, lines)); status.Text = string.Format("Table {0} copied as hex.", table + 1); }
            catch (Exception ex) { status.Text = "Clipboard busy: " + ex.Message; }
        }

        private void GoTo()
        {
            if (work == null) return;
            var s = actions.Prompt?.Invoke("Go to offset", "Offset in the table (hex, 00-FF):", focused >= 0 ? focused.ToString("X2") : "80");
            if (s == null) return;
            s = s.Trim().TrimEnd('h', 'H');
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            int at;
            if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out at) || at < 0 || at > 255) { status.Text = "Enter an offset from 00 to FF."; return; }
            Select(at);
            gridHost.Focus();
        }

        private void FillRange()
        {
            if (work == null || focused < 0) { status.Text = "Click a byte first."; return; }
            if (SelStart < Locked) { status.Text = "The selection includes read-only bytes. " + LockedNote; return; }
            var s = actions.Prompt?.Invoke("Fill selection", string.Format("Hex byte to write into {0:X2}h-{1:X2}h:", SelStart, SelEnd), work[table][focused].ToString("X2"));
            if (s == null) return;
            string error;
            var bytes = ParseHex(s, out error);
            if (bytes == null || bytes.Count != 1) { status.Text = error ?? "Enter one hex byte."; return; }
            int start = SelStart, end = SelEnd;
            var next = Clone(work);
            for (int k = start; k <= end; k++) next[table][k] = bytes[0];
            CommitEdit(next);
            anchor = start;
            Select(end, true);
        }

        #region Grid

        /// <summary>A 16 x 16 grid of light cells (Border + TextBlock) with offset headers and per-row notes.</summary>
        private static Grid BuildCells(Border[] cellsOut, TextBlock[] textOut, TextBlock[] notesOut, Action<int, int> click)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int c = 0; c < 16; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int r = 0; r < 17; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var mono = Theme.MonoFont;
            for (int c = 0; c < 16; c++)
            {
                var h = new TextBlock { Text = c.ToString("X2"), FontFamily = mono, Foreground = Muted, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(c % 8 == 0 && c > 0 ? 7 : 0, 0, 0, 2) };
                Grid.SetColumn(h, c + 1);
                g.Children.Add(h);
            }
            for (int r = 0; r < 16; r++)
            {
                var lbl = new TextBlock { Text = (r * 16).ToString("X2"), FontFamily = mono, Foreground = Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                Grid.SetRow(lbl, r + 1);
                g.Children.Add(lbl);
                notesOut[r] = new TextBlock { FontFamily = mono, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 11 };
                Grid.SetRow(notesOut[r], r + 1);
                Grid.SetColumn(notesOut[r], 17);
                g.Children.Add(notesOut[r]);
                for (int c = 0; c < 16; c++)
                {
                    int i = r * 16 + c;
                    var t = new TextBlock { FontFamily = mono, FontSize = 12, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    var b = new Border
                    {
                        Width = 30, Height = 22, Child = t, BorderBrush = CellBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
                        Margin = new Thickness(c % 8 == 0 && c > 0 ? 8 : 1, 1, 1, 1), Background = CellBack,
                    };
                    b.MouseLeftButtonDown += (s, e) => { click(i, e.ClickCount); e.Handled = true; };
                    cellsOut[i] = b;
                    textOut[i] = t;
                    Grid.SetRow(b, r + 1);
                    Grid.SetColumn(b, c + 1);
                    g.Children.Add(b);
                }
            }
            notesOut[0].Text = "signature, FSB codes";
            for (int r = 8; r < 16; r++)
            {
                notesOut[r].Text = Romsip.Multiplier(r * 16) + " / " + Romsip.Multiplier(r * 16 + 8);
                notesOut[r].ToolTip = "Nominal low FID mapping. Higher multipliers may share these entries.";
            }
            return g;
        }

        private UIElement BuildGrid()
        {
            // Light cells instead of 256 TextBoxes: one focusable host takes the keys.
            var g = BuildCells(cells, cellText, rowLabels, (i, clicks) =>
            {
                if (clicks == 2) { Select(i); gridHost.Focus(); EditBits(i, i >= 128); return; }
                Select(i, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                gridHost.Focus();
            });
            gridHost.Child = g;
            gridHost.PreviewKeyDown += GridKey;
            gridHost.TextInput += (s, e) => { foreach (char ch in e.Text) TypeDigit(ch); e.Handled = true; };
            gridHost.LostKeyboardFocus += (s, e) => { if (typed.Length > 0) { int f = focused; typed = ""; if (f >= 0) Paint(f); } };
            return gridHost;
        }

        /// <summary>The read-only grid on the right; a click selects the same byte in the working copy.</summary>
        private UIElement BuildSideGrid()
        {
            return BuildCells(sideCells, sideText, sideLabels, (i, clicks) => { Select(i, (Keyboard.Modifiers & ModifierKeys.Shift) != 0); gridHost.Focus(); });
        }

        /// <summary>The table shown in the side pane, its colour for differing bytes, and its title (null table: nothing to show).</summary>
        private byte[] SideTable(out string diff, out string title)
        {
            diff = SetDiff;
            title = "";
            if (work == null) return null;
            switch (sideSource.SelectedIndex)
            {
                case 0:
                    var sel = library.SelectedItem as RomsipItem;
                    if (sel == null) { title = "Pick a set on the left to compare."; return null; }
                    if (table >= sel.Tables.Length) { title = string.Format("{0} has only {1} tables.", sel.Name, sel.Tables.Length); return null; }
                    title = string.Format("{0}, table {1}", sel.Name, table + 1);
                    return sel.Tables[table];
                case 1:
                    diff = FileDiff;
                    if (loaded == null || table >= loaded.Length) { title = "The file as opened has no such table."; return null; }
                    title = "File as opened, table " + (table + 1);
                    return loaded[table];
                case 2:
                    diff = Edited;
                    if (current == null) return null;
                    title = "Image before edits, table " + (table + 1);
                    return current[table];
                default:
                    return null;
            }
        }

        private void PaintSide(int i, byte[] side, string diff)
        {
            var t = sideText[i];
            var b = sideCells[i];
            if (side == null || work == null) { t.Text = ""; b.Background = Brushes.Transparent; b.BorderBrush = CellBorder; b.ToolTip = null; return; }
            byte v = side[i], w = work[table][i];
            bool differs = v != w;
            bool sel = i == focused;
            bool inRange = SelStart != SelEnd && i >= SelStart && i <= SelEnd;
            t.Text = v.ToString("X2");
            // "image before edits": the edited bytes keep their amber background here too
            // "image before edits": the edited bytes keep their amber look here too
            b.Background = differs ? Bg(diff) : inRange ? RangeBack : InCursorEntry(i) ? EntryBack : i < Locked ? LockedBack : CellBack;
            b.BorderBrush = sel ? FocusBorder : differs ? Edge(diff) : CellBorder;
            b.BorderThickness = new Thickness(sel ? 2 : 1);
            t.Foreground = differs ? Ink(diff) : i < Locked ? LockedText : Normal;
            t.FontWeight = differs ? FontWeights.Bold : FontWeights.Normal;
            b.ToolTip = differs ? string.Format("{0:X2}h: here {1:X2}h, working copy {2:X2}h", i, v, w) : Romsip.DescribeByte(i, v);
        }

        /// <summary>True for the bytes of the 8-byte FID entry that holds the cursor (single-byte selection only).</summary>
        private bool InCursorEntry(int i)
        {
            return focused >= 128 && i >= 128 && SelStart == SelEnd && (i & ~7) == (focused & ~7);
        }

        private int SelStart { get { return anchor < 0 || focused < 0 ? focused : Math.Min(anchor, focused); } }
        private int SelEnd { get { return anchor < 0 || focused < 0 ? focused : Math.Max(anchor, focused); } }

        private void Select(int i, bool extend = false)
        {
            if (i < 0 || i > 255) return;
            int oldStart = SelStart, oldEnd = SelEnd;
            typed = "";
            if (!extend || focused < 0) anchor = i;
            else if (anchor < 0) anchor = focused;
            focused = i;
            if (oldStart >= 0) for (int k = oldStart; k <= oldEnd; k++) Paint(k);
            if (oldStart >= 128) for (int k = oldStart & ~7; k < (oldStart & ~7) + 8; k++) Paint(k);   // the old FID entry's highlight
            for (int k = SelStart; k <= SelEnd; k++) Paint(k);
            if (focused >= 128) for (int k = focused & ~7; k < (focused & ~7) + 8; k++) Paint(k);
            ShowByte();
            cells[i].BringIntoView();
        }

        private void GridKey(object sender, KeyEventArgs e)
        {
            if (work == null) return;
            int i = focused < 0 ? 0 : focused, to = -1;
            if (Keyboard.Modifiers == ModifierKeys.Control && (e.Key == Key.Z || e.Key == Key.Y))
            {
                if (e.Key == Key.Z) Travel(undo, redo); else Travel(redo, undo);
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.A)
            {
                ShowAllTables();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                switch (e.Key)
                {
                    case Key.C: CopyRange(); break;
                    case Key.V: PasteRange(); break;
                    case Key.A: if (focused < 0) focused = 0; anchor = 0; Select(255, true); break;
                    case Key.G: GoTo(); break;
                    case Key.B: EditBits(focused, false); break;
                    case Key.E: EditBits(focused, true); break;
                    case Key.T: TakeFromSet(false); break;
                    case Key.PageUp: case Key.PageDown:
                        int t = table + (e.Key == Key.PageUp ? -1 : 1);
                        if (t >= 0 && t < work.Length) tables.SelectedIndex = t;
                        break;
                    default: return;
                }
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.T) { TakeFromSet(true); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.F2) { EditTimings(); e.Handled = true; return; }
            if (e.Key == Key.F8 && (Keyboard.Modifiers & ~ModifierKeys.Shift) == 0) { NextDifference(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); e.Handled = true; return; }
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            switch (e.Key)
            {
                case Key.Left: to = i - 1; break;
                case Key.Right: to = i + 1; break;
                case Key.Up: to = i - 16; break;
                case Key.Down: to = i + 16; break;
                case Key.Enter: to = i + 16; shift = false; break;
                case Key.Tab:
                    to = shift ? i - 1 : i + 1;
                    if (to < 0 || to > 255) return;   // let focus leave the grid at its ends
                    shift = false;
                    break;
                case Key.Home: to = i - i % 16; break;
                case Key.End: to = i - i % 16 + 15; break;
                case Key.Escape:
                    if (typed.Length > 0) { typed = ""; Paint(i); e.Handled = true; }
                    else if (SelStart != SelEnd) { Select(i); e.Handled = true; }
                    return;
                case Key.Back:
                    if (typed.Length > 0) { typed = ""; Paint(i); } else RestoreRange();
                    e.Handled = true;
                    return;
                case Key.Delete: RestoreRange(); e.Handled = true; return;
                default: return;
            }
            e.Handled = true;
            if (to >= 0 && to < 256) Select(to, shift);
        }

        /// <summary>Copies the selected bytes as hex text.</summary>
        private void CopyRange()
        {
            if (focused < 0) return;
            var text = string.Join(" ", Enumerable.Range(SelStart, SelEnd - SelStart + 1).Select(k => work[table][k].ToString("X2")));
            try { Clipboard.SetText(text); status.Text = string.Format("Copied {0} bytes ({1:X2}h–{2:X2}h).", SelEnd - SelStart + 1, SelStart, SelEnd); }
            catch (Exception ex) { status.Text = "Clipboard busy: " + ex.Message; }
        }

        /// <summary>Hex bytes from text: "65 D0 16 2B", "65,D0", "0x65 0xD0", "65h" or "65D0162B". A row offset in front
        /// ("80: 65 D0 ...", as Copy table as hex writes it) is not data.</summary>
        internal static List<byte> ParseHex(string text, out string error)
        {
            error = null;
            var result = new List<byte>();
            text = Regex.Replace(text ?? "", @"^[ \t]*(0x)?[0-9A-F]+h?:(?=[ \t]+[^:\r\n]*\r?$)", "", RegexOptions.IgnoreCase | RegexOptions.Multiline);
            foreach (string raw in text.Split(new[] { ' ', '\t', '\r', '\n', ',', ';', '-', ':' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string tok = raw;
                if (tok.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) tok = tok.Substring(2);
                if (tok.EndsWith("h", StringComparison.OrdinalIgnoreCase)) tok = tok.Substring(0, tok.Length - 1);
                if (tok.Length == 1) tok = "0" + tok;
                if (tok.Length == 0 || tok.Length % 2 != 0 || !tok.All(Uri.IsHexDigit)) { error = "'" + raw + "' is not a hex byte."; return null; }
                for (int k = 0; k < tok.Length; k += 2) result.Add(byte.Parse(tok.Substring(k, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            if (result.Count == 0) error = "The clipboard holds no hex bytes.";
            return result;
        }

        /// <summary>Pastes hex bytes at the selection start; one byte fills a selected range. Nothing changes on any error.</summary>
        private void PasteRange()
        {
            if (focused < 0) { status.Text = "Click a byte first."; return; }
            string text;
            try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch (Exception ex) { status.Text = "Clipboard busy: " + ex.Message; return; }
            string error;
            var bytes = ParseHex(text, out error);
            if (bytes == null || bytes.Count == 0) { status.Text = "Nothing pasted. " + error; return; }
            int start = SelStart, len = SelEnd - SelStart + 1;
            if (bytes.Count == 1 && len > 1) bytes = Enumerable.Repeat(bytes[0], len).ToList();
            if (start + bytes.Count > 256) { status.Text = string.Format("Nothing pasted: {0} bytes from {1:X2}h run past the end of the table.", bytes.Count, start); return; }
            var next = Clone(work);
            for (int k = 0; k < bytes.Count; k++)
            {
                int at = start + k;
                if (at < Locked && bytes[k] != work[table][at]) { status.Text = "Nothing pasted: it would change read-only bytes. " + LockedNote; return; }
                next[table][at] = bytes[k];
            }
            int changed = Romsip.CountDifferences(new[] { work[table] }, new[] { next[table] });
            CommitEdit(next);
            anchor = start;
            Select(start + bytes.Count - 1, true);
            status.Text = string.Format("Pasted {0} bytes at {1:X2}h, {2} changed.", bytes.Count, start, changed);
        }

        /// <summary>Puts the image's values back into the selected bytes.</summary>
        private void RestoreRange()
        {
            if (focused < 0 || current == null) return;
            var next = Clone(work);
            for (int k = SelStart; k <= SelEnd; k++) next[table][k] = current[table][k];
            int changed = Romsip.CountDifferences(new[] { work[table] }, new[] { next[table] });
            CommitEdit(next);
            status.Text = changed == 0 ? "The selected bytes are not edited." : string.Format("{0} bytes restored from the image.", changed);
        }

        private void TypeDigit(char ch)
        {
            if (work == null || !Uri.IsHexDigit(ch)) return;
            if (focused < 0) Select(Locked);
            if (focused < Locked) { status.Text = LockedNote; return; }
            if (SelStart != SelEnd) Select(focused);
            typed += char.ToUpperInvariant(ch);
            if (typed.Length < 2) { Paint(focused); return; }
            byte v = byte.Parse(typed, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            typed = "";
            int i = focused;
            if (work[table][i] != v)
            {
                Remember();
                work[table][i] = v;
            }
            UpdateRows();
            Paint(i);
            if (i < 255) Select(i + 1); else ShowByte();
        }

        private void Paint(int i)
        {
            var t = cellText[i];
            var b = cells[i];
            if (work == null) { t.Text = ""; b.Background = CellBack; b.BorderBrush = CellBorder; b.ToolTip = null; PaintSide(i, null, null); return; }
            byte v = work[table][i];
            var set = Compare();
            bool edited = current != null && current[table][i] != v;
            bool fileDiff = loaded != null && loaded.Length == work.Length && loaded[table][i] != v;
            bool setDiff = set != null && set[table][i] != v;
            bool sel = i == focused;
            bool inRange = SelStart != SelEnd && i >= SelStart && i <= SelEnd;
            t.Text = sel && typed.Length > 0 ? typed + "_" : v.ToString("X2");
            string diff = edited ? Edited : setDiff ? SetDiff : fileDiff ? FileDiff : null;   // edited > set > file
            b.Background = diff != null ? Bg(diff) : inRange ? RangeBack : InCursorEntry(i) ? EntryBack : i < Locked ? LockedBack : CellBack;
            b.BorderBrush = sel ? FocusBorder : diff != null ? Edge(diff) : CellBorder;
            b.BorderThickness = new Thickness(sel ? 2 : 1);
            t.Foreground = diff != null ? Ink(diff) : i < Locked ? LockedText : Normal;
            t.FontWeight = diff != null ? FontWeights.Bold : FontWeights.Normal;
            if (edited || fileDiff || setDiff)
            {
                var tip = new List<string> { string.Format("{0:X2}h: {1:X2}h = {1}", i, v) };
                if (edited) tip.Add(string.Format("in the image: {0:X2}h", current[table][i]));
                if (fileDiff) tip.Add(string.Format("in the file as opened: {0:X2}h", loaded[table][i]));
                if (setDiff) tip.Add(string.Format("in {0}: {1:X2}h", ((RomsipItem)library.SelectedItem).Name, set[table][i]));
                b.ToolTip = string.Join(Environment.NewLine, tip);
            }
            else b.ToolTip = Romsip.DescribeByte(i, v);
            string sideDiff;
            string ignored;
            PaintSide(i, SideTable(out sideDiff, out ignored), sideDiff);
        }

        private void ShowByte()
        {
            if (work == null || focused < 0) { byteInfo.Text = ""; return; }
            byte v = work[table][focused];
            var set = Compare();
            string what = Romsip.DescribeByte(focused, v);
            if (focused >= 128)
            {
                var row=timings[table*16+(focused-128)/8];
                what+=$"   {row.Entry}   {row.Group}   format {row.Format}   S2K {row.Estimate}   {row.Note}";
            }
            if (SelStart != SelEnd)
            {
                byteInfo.Text = string.Format("Table {0}, bytes {1:X2}h–{2:X2}h selected ({3} bytes).", table + 1, SelStart, SelEnd, SelEnd - SelStart + 1);
                return;
            }
            byteInfo.Text = string.Format("Table {0}, byte {1:X2}h: {2:X2}h  {2,3}  {3}   file {4}   set {5}   {6}", table + 1, focused, v, Convert.ToString(v, 2).PadLeft(8, '0'),
                loaded != null && loaded.Length == work.Length ? loaded[table][focused].ToString("X2") + "h" : "-", set != null ? set[table][focused].ToString("X2") + "h" : "-", what);
        }

        #endregion

        #region State

        /// <summary>Reloads from the image (after open, apply or any change elsewhere). Unapplied edits are kept if the image tables did not change.</summary>
        public void Reload()
        {
            // A system or awardext replacement can change selection code
            // without changing the open document or its table bytes.
            rolesFor = null;
            object identity = actions.ImageIdentity?.Invoke();
            if (!ReferenceEquals(identity, imageIdentity))
            {
                imageIdentity = identity;
                work = current = loaded = null;
                wasDirty = false;
                typed = "";
                focused = anchor = -1;
                table = 0;
            }
            // Only while the tab shows: opening a BIOS on another tab costs nothing here.
            if (!IsVisible && !HasPendingEdits) { pending = true; return; }
            pending = false;
            var now = actions.Current != null ? actions.Current() : null;
            var file = actions.Loaded != null ? actions.Loaded() : null;
            bool same = current != null && now != null && now.Length == current.Length && Enumerable.Range(0, now.Length).All(k => now[k].SequenceEqual(current[k]));
            current = Clone(now);
            loaded = Clone(file);
            if (!same || work == null || work.Length != (current?.Length ?? 0))
            {
                work = Clone(current);
                undo.Clear();
                redo.Clear();
            }
            if (current == null) table = 0; else table = Math.Min(table, current.Length - 1);
            if (!IsVisible) { pending = true; return; }
            Show();
        }

        private void Show()
        {
            filling = true;
            UpdateRows();
            if (work != null && table >= 0 && table < work.Length) tables.SelectedIndex = table;
            filling = false;
            ShowTable();
            tablesWindow?.Refresh();
        }

        /// <summary>Ivan: every table of a set or the image at once, take a whole table or a selection from there.</summary>
        internal const string ReadingProfiles = "Reading the Setup items that can pick a profile...";

        /// <summary>Whole tables picked in BIOS Setup (Core/RomsipProfiles): from the image, a library set or a file.</summary>
        private void EditProfiles()
        {
            RomsipProfiles.Info info = null;
            List<RomsipProfileField> fields = null;
            BusyWindow.Run("Setup ROMSIP profiles", ReadingProfiles, () =>
            {
                info = actions.ProfilesInfo?.Invoke();
                if (info == null) return;
                fields = actions.ProfileFields?.Invoke();
                Roles();   // the dialog names the tables by when the BIOS uses them
            });
            if (info == null) { Dialogs.Warning(Window.GetWindow(this), "Setup ROMSIP profiles", "Open a BIOS first."); return; }
            var sources = new List<RomsipProfilesDialog.Source>();
            if (current != null) sources.Add(new RomsipProfilesDialog.Source { Name = "Image: this BIOS's tables", Tables = () => Clone(current), Role = RoleText });
            if (work != null && current != null && Romsip.CountDifferences(current, work) > 0)
                sources.Add(new RomsipProfilesDialog.Source { Name = "Image: working copy (with your unapplied edits)", Tables = () => Clone(work), Role = RoleText });
            if (loaded != null) sources.Add(new RomsipProfilesDialog.Source { Name = "File as opened", Tables = () => Clone(loaded) });
            var sel = library.SelectedItem as RomsipItem;
            int first = sources.Count;
            foreach (var it in items)
            {
                var item = it;
                var src = new RomsipProfilesDialog.Source { Name = string.Format("Set: {0} ({1} tables)", item.Name, item.Tables.Length), Tables = () => Clone(item.Tables) };
                if (ReferenceEquals(item, sel)) sources.Insert(first, src); else sources.Add(src);
            }
            var dlg = new RomsipProfilesDialog(info, sources, fields ?? new List<RomsipProfileField>(), actions.ChooseFile)
            {
                Owner = Window.GetWindow(this),
            };
            if (dlg.ShowDialog() != true) return;
            if (dlg.RemoveAll) actions.ApplyProfiles?.Invoke(null, -1, 0);
            else actions.ApplyProfiles?.Invoke(dlg.Profiles, dlg.CmosIndex, dlg.CmosMask);
        }

        private void ShowAllTables()
        {
            if (tablesWindow != null) { tablesWindow.Activate(); return; }
            var sources = new List<RomsipTablesWindow.Source>
            {
                new RomsipTablesWindow.Source { Name = "Image: working copy (with your edits)", Tables = () => Clone(work), IsWorking = true, IsImage = true },
                new RomsipTablesWindow.Source { Name = "Image: before edits", Tables = () => Clone(current), IsImage = true },
                new RomsipTablesWindow.Source { Name = "File as opened", Tables = () => Clone(loaded), IsImage = true },
            };
            int initial = 0;
            var sel = library.SelectedItem as RomsipItem;
            foreach (var it in items)
            {
                var item = it;
                if (ReferenceEquals(item, sel)) initial = sources.Count;
                sources.Add(new RomsipTablesWindow.Source { Name = string.Format("Set: {0} ({1} tables)", item.Name, item.Tables.Length), Tables = () => Clone(item.Tables) });
            }
            tablesWindow = new RomsipTablesWindow(sources, initial, () => work, () => table, RoleText, TakeBytes) { Owner = Window.GetWindow(this) };
            tablesWindow.Closed += (s, e) => tablesWindow = null;
            tablesWindow.Show();
        }

        /// <summary>Bytes from the all-tables window into the working copy (signature bytes 00-03 stay).</summary>
        private void TakeBytes(int target, int start, byte[] bytes)
        {
            if (work == null || bytes == null || target < 0 || target >= work.Length) return;
            var next = Clone(work);
            int n = 0;
            for (int k = 0; k < bytes.Length && start + k < Romsip.TableSize; k++)
            {
                int at = start + k;
                if (at < Locked) continue;
                if (next[target][at] != bytes[k]) n++;
                next[target][at] = bytes[k];
            }
            if (n == 0) { status.Text = string.Format("Table {0} already has those bytes.", target + 1); return; }
            table = target;
            CommitEdit(next);
            status.Text = string.Format("{0} byte{1} changed in table {2} (not in the image yet).", n, n == 1 ? "" : "s", target + 1);
        }

        public bool WouldDiscardEdits(byte[] replacement)
        {
            return HasPendingEdits && !Romsip.MatchesSystemModule(current, replacement);
        }

        internal event Action PendingChanged;
        private bool wasDirty;
        public bool HasPendingEdits
        {
            get { return work != null && current != null && Enumerable.Range(0, work.Length).Any(k => !work[k].SequenceEqual(current[k])); }
        }

        private void UpdateRows()
        {
            bool keep = filling;
            filling = true;
            var rows = new List<RomsipRow>();
            timings=work==null ? new List<FidTiming>() : RomsipAnalysis.Analyze(work,"Working",loaded);
            Roles();
            var set = Compare();
            var sel = library.SelectedItem as RomsipItem;
            if (work != null)
                for (int k = 0; k < work.Length; k++)
                {
                    int edited = current != null ? Romsip.CountDifferences(new[] { work[k] }, new[] { current[k] }) : 0;
                    int vsFile = loaded != null && loaded.Length == work.Length ? Romsip.CountDifferences(new[] { work[k] }, new[] { loaded[k] }) : 0;
                    rows.Add(new RomsipRow
                    {
                        Index = k + 1,
                        CpuGroup = timings[k*16].Group,
                        Role = RoleText(k),
                        Offset = actions.Where != null ? actions.Where(k) : "",
                        Current = Romsip.DescribeFsbCodes(work[k]),
                        Changed = string.Format("{0} / {1}", edited, vsFile),
                        Selected = sel == null ? "" : set == null ? sel.Tables.Length + " tables: no match" : Romsip.CountDifferences(new[] { work[k] }, new[] { set[k] }) + " bytes differ",
                    });
                }
            int idx = table;
            tables.ItemsSource = rows;
            if (idx >= 0 && idx < rows.Count) tables.SelectedIndex = idx;
            filling = keep;
            bool dirty = HasPendingEdits;
            if (dirty != wasDirty)
            {
                wasDirty = dirty;
                PendingChanged?.Invoke();
            }
            undoButton.IsEnabled = undo.Count > 0;
            redoButton.IsEnabled = redo.Count > 0;
            applyEdits.IsEnabled = dirty;
            if (applySet != null) applySet.IsEnabled = CanApplySelectedSet();
            status.Text = work == null ? "No ROMSIP tables in this image."
                : dirty ? string.Format("{0} bytes edited, not in the image yet.", Enumerable.Range(0, work.Length).Sum(k => Romsip.CountDifferences(new[] { work[k] }, new[] { current[k] })))
                : sel != null && set == null ? string.Format("'{0}' has {1} tables, this BIOS {2}: Apply set to image opens the table mapper.", sel.Name, sel.Tables.Length, work.Length)
                : "";
        }

        private void EditTimings()
        {
            if (work==null || work.Length==0) return;
            int fid=focused>=128 ? (focused-128)/8 : -1;
            if (fid<0)
            {
                var choice=new PickDialog.Choice { Label="FID",Selected=0 };
                for (int i=0;i<16;i++)
                {
                    var item=timings[table*16+i];
                    choice.Items.Add(new KeyValuePair<int,string>(i,$"{i:X}h   {item.Multiplier} nominal    {item.Timing}"));
                }
                var select=new PickDialog("Choose FID",$"Choose the multiplier entry to edit in table {table+1}.",
                    new[]{choice},"Next") { Owner=Window.GetWindow(this) };
                if (select.ShowDialog()!=true) return;
                fid=select.Result[0];
            }
            var row=timings[table*16+fid];
            PickDialog.Choice Field(string label,int value,int min,int max)
            {
                var field=new PickDialog.Choice { Label=label,Selected=value };
                for (int i=min;i<=max;i++)
                {
                    string units=min==0 ? (i==0 ? "   (possibly reserved)" : "") : i==1 ? " clock" : " clocks";
                    field.Items.Add(new KeyValuePair<int,string>(i,i+units));
                }
                return field;
            }
            var fields=new[]{
                Field("SYSDCIN code",row.Input,0,15), Field("SYSDCOUT code",row.Output,0,3),
                Field("WRDATA code",row.WriteData,0,7), Field("RD → WR",row.ReadToWrite,1,4),
                Field("WR → RD",row.WriteToRead,1,2)
            };
            var dlg=new PickDialog("Edit S2K timings",
                $"Table {row.Table}   •   FID {fid:X}h   •   {row.Multiplier} nominal   •   {row.Entry}\n\n"+
                "Experimental mapping. Incorrect timings can prevent POST. Keep a recovery image. "+
                "The first three fields are raw decimal codes. Turnaround delays are in clocks. "+
                "Only this entry changes, even when other tables share its CPU group.",
                fields,"Stage edit") { Owner=Window.GetWindow(this) };
            if (dlg.ShowDialog()!=true) return;
            int[] v=dlg.Result;
            var next=Clone(work);
            RomsipAnalysis.SetDelays(next[table],fid,v[0],v[1],v[2],v[3],v[4]);
            CommitEdit(next);
            Select(row.Offset+6);
            gridHost.Focus();
        }

        private void CompareTimings()
        {
            if (work==null || work.Length==0) return;
            var all=new List<FidTiming>(timings);
            if (loaded!=null) all.AddRange(RomsipAnalysis.Analyze(loaded,"File",work));
            var selected=library.SelectedItem as RomsipItem;
            if (selected!=null) all.AddRange(RomsipAnalysis.Analyze(selected.Tables,"Library",work));
            var dialog=new ThemedWindow { Owner=Window.GetWindow(this),Title="ROMSIP timing comparison",
                Width=Math.Min(1250,SystemParameters.WorkArea.Width),Height=Math.Min(680,SystemParameters.WorkArea.Height),
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false };
            var root=new DockPanel { Margin=new Thickness(14) };
            dialog.Content=root;
            var controls=new WrapPanel();
            var pick=new ComboBox { MinWidth=160,Margin=new Thickness(0,0,12,6) };
            pick.Items.Add("All FIDs");
            for (int i=0;i<16;i++) pick.Items.Add($"FID {i:X}h   •   {Romsip.Multiplier(128+8*i)} nominal");
            pick.SelectedIndex=focused>=128 ? (focused-128)/8+1 : 0;
            var group=new CheckBox { Content="Group identical CPU halves",Margin=new Thickness(4) };
            var rare=new CheckBox { Content="Only flagged rows",Margin=new Thickness(4) };
            var file=new CheckBox { Content="Show opened file",Margin=new Thickness(4),IsEnabled=loaded!=null };
            var lib=new CheckBox { Content="Show library set",Margin=new Thickness(4),IsChecked=selected!=null,IsEnabled=selected!=null };
            controls.Children.Add(pick);
            foreach (var box in new[]{group,rare,file,lib}) controls.Children.Add(box);
            DockPanel.SetDock(controls,Dock.Top);
            root.Children.Add(controls);
            var hint=Text("Each CPU group has identical bytes 80h–FFh within one source. Counts cover all FIDs in that source. A rare pattern can be intentional. "+
                "Changed lists byte positions 0–7 against the working copy, or against the opened file for working rows. Tables match by number."+
                (selected==null ? "" : " Library set • "+selected.Name),"Hint");
            DockPanel.SetDock(hint,Dock.Top);
            root.Children.Add(hint);
            var grid=new DataGrid { AutoGenerateColumns=false,IsReadOnly=true,SelectionMode=DataGridSelectionMode.Single,
                HeadersVisibility=DataGridHeadersVisibility.Column,Margin=new Thickness(0,8,0,8),CanUserAddRows=false };
            void Column(string header,string property,int width,string format=null)
            {
                grid.Columns.Add(new DataGridTextColumn { Header=header,Width=width,
                    Binding=new System.Windows.Data.Binding(property=="Tables" || property=="Difference" ? property : "Timing."+property){StringFormat=format} });
            }
            Column("Source","Source",76);
            Column("Tables","Tables",85);
            Column("CPU","Group",50);
            Column("FID","Fid",46,"{0:X}");
            Column("Multi","Multiplier",60);
            Column("Entry 0–7","Entry",190);
            Column("Format","Format",66);
            Column("Timing 5–7","Timing",88);
            Column("Count","Occurrences",62);
            Column("Changed","Difference",84);
            Column("Review","Note",112);
            Column("S2K estimate","Estimate",352);
            grid.LoadingRow+=(s,e)=>e.Row.Foreground=(e.Row.Item as TimingLine)?.Timing.Highlight==true ? Theme.Brush("WarnText") : grid.Foreground;
            var bottom=new StackPanel();
            var detail=Text("","Hint");
            bottom.Children.Add(detail);
            bottom.Children.Add(Text("Experimental S2K • IN, OUT and WRDATA are raw codes. Turnaround delays are in clocks. The mapping is inferred and firmware can override it. No hardware access or automatic corrections.","Hint"));
            var compare=new WrapPanel { Margin=new Thickness(0,6,0,4) };
            compare.Children.Add(Text("D0F0 E4h readback (hex)   ","Hint"));
            var register=new TextBox { Width=116,MaxLength=10,ToolTip="Optional PCI dword, e.g. 01FF3016. Use the same boot FID and FSB." };
            var match=Text("","Hint");
            compare.Children.Add(register);
            compare.Children.Add(match);
            bottom.Children.Add(compare);
            void Readback()
            {
                var row=(grid.SelectedItem as TimingLine)?.Timing;
                string hex=register.Text.Trim();
                if (hex.StartsWith("0x",StringComparison.OrdinalIgnoreCase)) hex=hex.Substring(2);
                match.Text=row==null || register.Text.Trim().Length==0 ? "" :
                    uint.TryParse(hex,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out uint value)
                    ? $"   Observed {value & FidTiming.DelayMask:X4}h   •   "+row.CompareRegister(value)
                    : "   Enter up to eight hexadecimal digits.";
            }
            register.TextChanged+=(s,e)=>Readback();
            void Jump()
            {
                if (!(grid.SelectedItem is TimingLine line) || line.Timing.Table>work.Length) return;
                tables.SelectedIndex=line.Timing.Table-1;
                dialog.Close();
                Select(line.Timing.Offset+5);
                gridHost.Focus();
            }
            var buttons=new WrapPanel();
            var jump=Btn("Go to working row",Jump,true);
            buttons.Children.Add(jump);
            var edit=Btn("Edit S2K timings...",()=>{ Jump(); EditTimings(); });
            buttons.Children.Add(edit);
            buttons.Children.Add(Btn("Close",()=>dialog.Close()));
            bottom.Children.Add(buttons);
            DockPanel.SetDock(bottom,Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(grid);
            grid.SelectionChanged+=(s,e)=>{
                var row=(grid.SelectedItem as TimingLine)?.Timing;
                jump.IsEnabled=row!=null && row.Table<=work.Length;
                edit.IsEnabled=row?.Source=="Working" && group.IsChecked!=true;
                edit.ToolTip="Select an ungrouped working row to edit its timings.";
                detail.Text=row==null ? "No row selected." : $"FID {row.Fid:X}h   •   {row.Entry}   •   {row.Estimate}   •   E4h & {FidTiming.DelayMask:X4}h ≈ {row.ExpectedBits:X4}h";
                Readback();
            };
            void Refresh()
            {
                var rows=all.Where(r=>(pick.SelectedIndex==0 || pick.SelectedIndex==r.Fid+1) &&
                    (r.Source=="Working" || (r.Source=="File" ? file.IsChecked==true : lib.IsChecked==true)) &&
                    (rare.IsChecked!=true || r.Highlight));
                var lines=rows.GroupBy(r=>new {r.Source,r.Fid,r.Group,Index=group.IsChecked==true ? 0 : r.Table})
                    .Select(g=>new TimingLine { Timing=g.First(),Tables=string.Join(", ",g.Select(r=>r.Table)),
                        Difference=g.Select(r=>r.Difference).Distinct().Count()==1 ? g.First().Difference : "Varies" })
                    .OrderBy(x=>x.Timing.Fid).ThenBy(x=>x.Timing.Table).ToList();
                grid.ItemsSource=lines;
                grid.SelectedItem=lines.FirstOrDefault(x=>x.Timing.Source=="Working" && x.Timing.Table==table+1) ?? lines.FirstOrDefault();
                jump.IsEnabled=grid.SelectedItem!=null && ((TimingLine)grid.SelectedItem).Timing.Table<=work.Length;
                if (grid.SelectedItem!=null) grid.ScrollIntoView(grid.SelectedItem);
            }
            pick.SelectionChanged+=(s,e)=>Refresh();
            foreach (var box in new[]{group,rare,file,lib}) box.Click+=(s,e)=>Refresh();
            Refresh();
            dialog.ShowDialog();
        }

        private sealed class TimingLine
        {
            public FidTiming Timing { get; set; }
            public string Tables { get; set; }
            public string Difference { get; set; }
        }

        private void ShowTable()
        {
            string d;
            string title;
            var side = SideTable(out d, out title);
            sideTitle.Text = title;
            bool hidden = sideSource.SelectedIndex == 3;
            if (sideGrid != null) sideGrid.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            // row notes once, on the outer side
            foreach (var l in rowLabels) l.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
            filling = true;
            typed = "";
            for (int i = 0; i < 256; i++) Paint(i);
            filling = false;
            ShowByte();
        }

        /// <summary>The comparison set's tables when it has as many as the image, else null.</summary>
        private byte[][] Compare()
        {
            var sel = library.SelectedItem as RomsipItem;
            return sel != null && work != null && sel.Tables.Length == work.Length ? sel.Tables : null;
        }

        private static byte[][] Clone(byte[][] t)
        {
            return t?.Select(x => (byte[])x.Clone()).ToArray();
        }

        #endregion

        #region Actions

        private void Remember()
        {
            if (undo.Count == 64) undo.RemoveAt(0);
            undo.Add(Clone(work));
            redo.Clear();
        }

        private void Travel(List<byte[][]> from, List<byte[][]> to)
        {
            if (work == null || from.Count == 0) return;
            to.Add(work);
            work = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            Show();
        }

        private void CommitEdit(byte[][] next)
        {
            if (work == null || next == null || Romsip.CountDifferences(work, next) == 0) return;
            Remember();
            work = next;
            Show();
        }

        /// <summary>Writes unapplied edits into the image (asked before saving the BIOS). False when cancelled or refused.</summary>
        public bool ApplyPending()
        {
            return !HasPendingEdits || ApplyEdits();
        }

        private bool ApplyEdits()
        {
            if (work == null) return false;
            int n = Enumerable.Range(0, work.Length).Sum(k => Romsip.CountDifferences(new[] { work[k] }, new[] { current[k] }));
            return ApplyTables(work, string.Format("{0} edited bytes", n));
        }

        /// <summary>The selected library set straight into the image (Ivan: no Take whole set + Apply detour). Only for a set with as many tables.</summary>
        private void ApplySelectedSet()
        {
            var sel = library.SelectedItem as RomsipItem;
            if (sel == null || work == null) { status.Text = "Select a set on the left first."; return; }
            if (sel.Tables.Length != work.Length) { MapSet(); return; }
            if (Romsip.CountDifferences(sel.Tables, current) == 0) { status.Text = "The image already has this set."; return; }
            if (HasPendingEdits && !Dialogs.Confirm(Window.GetWindow(this), "Apply set", "This replaces your unapplied edits with '" + sel.Name + "'. Continue?", "Apply set", "Cancel", true)) return;
            ApplyTables(sel.Tables, "set " + sel.Name);
        }

        private bool CanApplySelectedSet()
        {
            var sel = library.SelectedItem as RomsipItem;
            return sel != null && work != null && current != null && (sel.Tables.Length != work.Length || Romsip.CountDifferences(sel.Tables, current) > 0);
        }

        /// <summary>Table mapper (Ivan picked variant A): which set table goes into which image table, with this BIOS's table roles.</summary>
        private void MapSet()
        {
            var sel = library.SelectedItem as RomsipItem;
            if (sel == null || work == null || current == null) { status.Text = "Select a set on the left first."; return; }
            var dlg = new RomsipMapDialog(Clone(current), sel.Name, sel.Path, sel.Tables, Roles()) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true || dlg.Result == null) return;
            if (dlg.StageOnly) { CommitEdit(dlg.Result); return; }
            if (Romsip.CountDifferences(dlg.Result, current) == 0) { status.Text = "The mapping leaves the image's tables as they are."; return; }
            if (HasPendingEdits && !Dialogs.Confirm(Window.GetWindow(this), "Apply mapped set", "This replaces your unapplied edits with the mapped tables of '" + sel.Name + "'. Continue?", "Apply", "Cancel", true)) return;
            ApplyTables(dlg.Result, "set " + sel.Name + " (mapped)");
        }

        private RomsipSelection.Result Roles()
        {
            if (rolesFor == null || !ReferenceEquals(rolesFor, imageIdentity))
            {
                rolesFor = imageIdentity ?? new object();
                try { roles = actions.Roles?.Invoke(); }
                catch (Exception e) { roles = null; actions.Log?.Invoke("ROMSIP roles: " + e.Message); }
                if (roles != null) actions.Log?.Invoke("ROMSIP: " + roles.Summary);
            }
            return roles != null && work != null && roles.Roles.Count == work.Length ? roles : null;
        }

        private string RoleText(int k)
        {
            var r = Roles();
            if (r == null || k >= r.Roles.Count) return "";
            var role = r.Roles[k];
            if (!role.Used) return "never selected";
            return role.Group + " · " + role.Text;
        }

        private bool ApplyTables(byte[][] tables, string what)
        {
            var bad = Romsip.Validate(tables);
            if (bad.Count > 0) { Dialogs.Show(Window.GetWindow(this), string.Join(Environment.NewLine, bad), "ROMSIP", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            var fsb = Enumerable.Range(0, tables.Length).Where(k => !tables[k].Skip(12).Take(4).SequenceEqual(current[k].Skip(12).Take(4)))
                .Select(k => string.Format("Table {0}   {1} → {2}", k + 1, Romsip.DescribeFsbCodes(current[k]), Romsip.DescribeFsbCodes(tables[k]))).ToList();
            if (fsb.Count > 0 && !Dialogs.Confirm(Window.GetWindow(this), "FSB codes changed",
                "Check the changes at 0Ch–0Fh before applying." + Environment.NewLine + string.Join(Environment.NewLine, fsb), "Apply", "Cancel")) return false;
            if (!actions.Apply(Clone(tables), what)) return false;
            Reload();
            return true;
        }

        private void TakeFromSet(bool wholeTable)
        {
            var sel = library.SelectedItem as RomsipItem;
            if (sel == null || work == null) { status.Text = "Select a set on the left first."; return; }
            int t = Math.Min(table, sel.Tables.Length - 1);
            var next = Clone(work);
            if (sel.Tables.Length != work.Length && !wholeTable) { status.Text = "The set has a different number of tables: take whole tables."; return; }
            if (wholeTable)
            {
                int from = table;
                if (sel.Tables.Length != work.Length)
                {
                    var s = actions.Prompt?.Invoke("Take table from set", string.Format("Which table of '{0}' (1-{1}) goes into table {2}?", sel.Name, sel.Tables.Length, table + 1), (t + 1).ToString());
                    int k;
                    if (s == null || !int.TryParse(s, out k) || k < 1 || k > sel.Tables.Length) return;
                    from = k - 1;
                }
                next[table] = (byte[])sel.Tables[from].Clone();
            }
            else
            {
                if (focused < 0) { status.Text = "Click a byte first."; return; }
                for (int k = SelStart; k <= SelEnd; k++) next[table][k] = sel.Tables[table][k];
            }
            CommitEdit(next);
        }

        private void TakeWholeSet()
        {
            var sel = library.SelectedItem as RomsipItem;
            if (sel == null || work == null) { status.Text = "Select a set on the left first."; return; }
            if (sel.Tables.Length != work.Length) { status.Text = string.Format("'{0}' has {1} tables, this BIOS {2}: take whole tables one by one instead.", sel.Name, sel.Tables.Length, work.Length); return; }
            CommitEdit(Clone(sel.Tables));
        }

        private void CopyTable(bool entry)
        {
            if (work == null) return;
            if (entry && focused < 128) { status.Text = "Select a timing byte from 80h through FFh."; return; }
            string part = entry ? "the eight bytes for " + Romsip.Multiplier(focused) : "all bytes except FSB codes (0Ch–0Fh)";
            string targets = actions.Prompt?.Invoke("Copy ROMSIP data",
                string.Format("Copy {0} from table {1} to which tables? Enter table numbers separated by commas, or 'all'.", part, table + 1), "all");
            if (targets == null) return;
            var next = Clone(work);
            try
            {
                int changed = Romsip.CopyTo(next, table, targets, entry ? (int?)focused : null);
                CommitEdit(next);
                status.Text = changed == 0 ? "Target data already matches." : changed + " bytes copied. Apply edits to update the image.";
            }
            catch (ArgumentException ex) { status.Text = ex.Message; }
        }

        private void SaveAsSet()
        {
            if (work == null || actions.LibraryDir == null) return;
            var problems = Romsip.Validate(work);
            if (problems.Count != 0) { status.Text = problems[0]; return; }
            var name = actions.Prompt?.Invoke("Save as set", "File name in Library\\ROMSIP for the tables as edited:", "my-romsip.bin");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = string.Concat(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            try
            {
                string dir = actions.LibraryDir();
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, name);
                if (File.Exists(path) && !Dialogs.Confirm(Window.GetWindow(this), "Save as set", "'" + name + "' exists. Replace it?", "Replace", "Cancel")) return;
                File.WriteAllBytes(path, Romsip.Join(work));
                actions.Log?.Invoke(string.Format("ROMSIP: {0} tables saved as {1}", work.Length, path));
                ScanLibrary();
                library.SelectedItem = items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) { Dialogs.Show(Window.GetWindow(this), ex.Message, "Save as set", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void Browse()
        {
            string path = actions.ChooseFile?.Invoke();
            if (path == null) return;
            var item = RomsipItem.TryLoad(path);
            if (item == null) { Dialogs.Show(Window.GetWindow(this), "The file is not a ROMSIP set: its size must be a multiple of 256 bytes and every table must start with 65 D0 16 2B.", "ROMSIP"); return; }
            items.Add(item);
            FillLibrary();
            library.SelectedItem = item;
        }

        public void ScanLibrary()
        {
            var sel = (library.SelectedItem as RomsipItem)?.Path;
            items = new List<RomsipItem>();
            string dir = actions.LibraryDir != null ? actions.LibraryDir() : null;
            if (dir != null && Directory.Exists(dir))
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    try { var it = RomsipItem.TryLoad(f); if (it != null) items.Add(it); }
                    catch (Exception) { }
                }
            actions.Log?.Invoke(string.Format("ROMSIP library: {0} sets in {1}", items.Count, dir));
            FillLibrary();
            if (sel != null) library.SelectedItem = items.FirstOrDefault(x => x.Path == sel);
        }

        private void FillLibrary()
        {
            var sel = library.SelectedItem;
            string q = filter.Text.Trim();
            filling = true;
            library.ItemsSource = items.Where(x => q.Length == 0 || x.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (sel != null && ((IEnumerable<RomsipItem>)library.ItemsSource).Contains(sel)) library.SelectedItem = sel;
            filling = false;
            // The filter hid the comparison set: repaint so no red byte refers to a set that is no longer selected.
            if (!ReferenceEquals(sel, library.SelectedItem)) Show();
        }

        #endregion

        private Button Btn(string text, Action act, bool primary = false)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 4, 6, 0) };
            if (primary) { var st = Application.Current?.TryFindResource("PrimaryButton") as Style; if (st != null) b.Style = st; }
            b.Click += (s, e) =>
            {
                try { act(); }
                catch (Exception ex) { Dialogs.Error(Window.GetWindow(this), "ROMSIP", ex.Message, ex.ToString()); }
            };
            return b;
        }

        private static TextBlock Text(string s, string style)
        {
            var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap };
            var st = Application.Current?.TryFindResource(style) as Style;
            if (st != null) t.Style = st;
            return t;
        }
    }
}
