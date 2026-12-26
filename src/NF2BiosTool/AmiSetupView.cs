using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>A line of an AMI setup page, or an item found by the search.</summary>
    public sealed class AmiSetupRow
    {
        public AmiSetupLine Line { get; set; }
        public string Label { get; set; }
        public string Type { get; set; }
        public string Cmos { get; set; }
        public string DependsOn { get; set; }
        public string Default { get; set; }
        public string PageText { get; set; }
        /// <summary>Setup leaves the line out; its row is dimmed.</summary>
        public bool Hidden { get; set; }
    }

    /// <summary>
    /// The Setup editor tab for AMIBIOS 8 images: the page tree, the lines of a page (or the items a search finds) and a panel
    /// for the selected line. Buttons, menu and keys follow the Award editor (SetupEditorView) where AMI has the same thing.
    /// </summary>
    public sealed class AmiSetupView : Grid
    {
        private readonly TreeView tree = new TreeView { BorderThickness = new Thickness(1) };
        private readonly DataGrid grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column, CanUserReorderColumns = false, CanUserSortColumns = false,
        };
        private readonly TextBox search = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Search labels on all pages (CMOS indexes too, as 52h)" };
        private readonly TextBlock pageTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly StackPanel panel = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        private DataGridColumn pageColumn;
        private readonly WrapPanel toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        private AmiSetup model;
        private AmiSetupPage page;       // null = the items on no page
        private string error;
        private bool filling;
        private List<int> nextSelection; // rows to select after a change, null = the same as before
        private TextBox labelBox;
        private Control defaultBox;
        private readonly AmiSetupActions window;

        public AmiSetupView(AmiSetupActions window)
        {
            this.window = window;
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300), MinWidth = 150 });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300), MinWidth = 200 });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var searchBox = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            var placeholder = Text("Search all pages", "Hint");
            placeholder.IsHitTestVisible = false;
            placeholder.VerticalAlignment = VerticalAlignment.Center;
            placeholder.Margin = new Thickness(9, 0, 0, 0);
            searchBox.Children.Add(search);
            searchBox.Children.Add(placeholder);
            Put(searchBox, 0, 0);
            toolbar.VerticalAlignment = VerticalAlignment.Center;
            Put(toolbar, 2, 0);

            var left = new DockPanel();
            var pagesLabel = Text("Pages", "Caption");
            pagesLabel.Margin = new Thickness(0, 2, 0, 6);
            DockPanel.SetDock(pagesLabel, Dock.Top);
            left.Children.Add(pagesLabel);
            left.Children.Add(tree);
            Put(left, 0, 1);

            var middle = new DockPanel();
            DockPanel.SetDock(pageTitle, Dock.Top);
            middle.Children.Add(pageTitle);
            var keys = Text("Ctrl/Shift+click selects several lines; right-click for the actions that fit them. Keys: Enter edit setting, F2 label, F3 move to page, F4 defaults, " +
                "Ins blank line, Ctrl+Ins label line, Ctrl+- sub-item, Ctrl+D depends on, Ctrl+Up/Down reorder, Del hide or show, Ctrl+Del take off the page, Shift+Del remove, Ctrl+Enter setup screen.", "Hint");
            keys.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(keys, Dock.Bottom);
            middle.Children.Add(keys);
            middle.Children.Add(grid);
            Put(middle, 2, 1);
            var rowStyle = new Style(typeof(DataGridRow), (Style)Application.Current?.TryFindResource(typeof(DataGridRow)));
            var dim = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(AmiSetupRow.Hidden)), Value = true };
            dim.Setters.Add(new Setter(OpacityProperty, 0.5));
            rowStyle.Triggers.Add(dim);
            grid.RowStyle = rowStyle;
            Column("Label", nameof(AmiSetupRow.Label), new DataGridLength(1, DataGridLengthUnitType.Star), 150);
            Column("Type", nameof(AmiSetupRow.Type), new DataGridLength(150), 95);
            Column("CMOS / mask", nameof(AmiSetupRow.Cmos), new DataGridLength(120), 105).FontFamily = Theme.MonoFont;
            Column("Depends on", nameof(AmiSetupRow.DependsOn), new DataGridLength(130), 90);
            Column("Default", nameof(AmiSetupRow.Default), new DataGridLength(100), 70);
            pageColumn = Column("Page", nameof(AmiSetupRow.PageText), new DataGridLength(150), 90);

            Put(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 4, 1);
            foreach (int column in new[] { 1, 3 })
            {
                var split = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
                SetRowSpan(split, 2);
                Put(split, column, 0);
            }

            search.TextChanged += (s, e) =>
            {
                placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (!filling) ShowRows();
            };
            tree.SelectedItemChanged += (s, e) =>
            {
                var node = tree.SelectedItem as TreeViewItem;
                if (filling || node == null) return;
                page = node.Tag as AmiSetupPage;
                filling = true;
                search.Text = "";
                filling = false;
                ShowRows();
            };
            grid.SelectionChanged += (s, e) => { if (!filling) ShowPanel(); };
            grid.MouseDoubleClick += (s, e) => Open();
            grid.PreviewKeyDown += GridKey;
            var menu = new ContextMenu();
            grid.ContextMenu = menu;
            grid.ContextMenuOpening += (s, e) =>
            {
                menu.Items.Clear();
                foreach (var action in Actions())
                {
                    var entry = new MenuItem { Header = action.Name, InputGestureText = action.Keys };
                    entry.Click += (x, y) => action.Run();
                    menu.Items.Add(entry);
                }
                e.Handled = menu.Items.Count == 0;
            };
        }

        /// <summary>Shows a setup, keeping the page and lines by their number, as offsets move; a null setup shows why there is none.</summary>
        public void Show(AmiSetup setup, string problem)
        {
            var selected = nextSelection ?? SelectedIndexes();
            nextSelection = null;
            int keep = model != null && page != null ? model.Pages.IndexOf(page) : -1;
            bool orphans = model != null && page == null && setup != null && setup.Items.Any(i => i.Pages.Count == 0);
            model = setup;
            error = problem;
            page = model == null || orphans ? null : keep >= 0 && keep < model.Pages.Count ? model.Pages[keep] : model.Tabs.FirstOrDefault();
            filling = true;
            tree.Items.Clear();
            if (model != null)
            {
                var seen = new HashSet<AmiSetupPage>();
                foreach (var tab in model.Tabs) tree.Items.Add(Node(tab, "", seen));
                foreach (var other in model.Pages)
                    if (!seen.Contains(other)) tree.Items.Add(Node(other, ", no menu entry", seen));
                int hidden = model.Items.Count(i => i.Pages.Count == 0);
                if (hidden > 0) tree.Items.Add(new TreeViewItem { Header = string.Format("Not on a page  ({0} item{1})", hidden, hidden == 1 ? "" : "s"), Tag = "orphans" });
                Select(tree.Items, page);
            }
            filling = false;
            ShowRows();
            filling = true;
            foreach (int i in selected.Where(i => i >= 0 && i < grid.Items.Count)) grid.SelectedItems.Add(grid.Items[i]);
            filling = false;
            if (grid.SelectedItem != null) grid.ScrollIntoView(grid.SelectedItem);
            ShowPanel();
        }

        private List<int> SelectedIndexes() { return grid.SelectedItems.Cast<object>().Select(r => grid.Items.IndexOf(r)).OrderBy(i => i).ToList(); }
        private List<AmiSetupLine> SelectedLines() { return SelectedIndexes().Select(i => ((AmiSetupRow)grid.Items[i]).Line).ToList(); }
        private bool Searching { get { return search.Text.Trim().Length > 0; } }
        /// <summary>The rows are the lines of a page, so they have an order and can be hidden.</summary>
        private bool OnPage { get { return model != null && page != null && !Searching; } }

        private static TreeViewItem Node(AmiSetupPage p, string note, HashSet<AmiSetupPage> seen)
        {
            seen.Add(p);
            int items = p.Lines.Count(l => l.Item != null);
            var node = new TreeViewItem { Header = string.Format("{0}  ({1} item{2}{3})", p.Title, items, items == 1 ? "" : "s", note), Tag = p, IsExpanded = true };
            foreach (var line in p.Lines)
                if (line.Target != null && !seen.Contains(line.Target)) node.Items.Add(Node(line.Target, "", seen));
            return node;
        }

        private static bool Select(ItemCollection nodes, AmiSetupPage target)
        {
            foreach (TreeViewItem node in nodes)
            {
                if (Equals(node.Tag, target ?? (object)"orphans")) return node.IsSelected = true;
                if (Select(node.Items, target)) return true;
            }
            return false;
        }

        private void ShowRows()
        {
            string find = search.Text.Trim();
            var rows = new List<AmiSetupRow>();
            if (model == null) pageTitle.Text = "";
            else if (find.Length > 0)
            {
                foreach (var item in model.Items)
                    if (item.Name.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        item.CmosBytes().Any(c => (c.Key.ToString("X2") + "h").Equals(find, StringComparison.OrdinalIgnoreCase)))
                        rows.Add(Row(AmiSetup.LineOf(item)));
                pageTitle.Text = rows.Count + (rows.Count == 1 ? " item found" : " items found");
            }
            else
            {
                rows.AddRange(page != null ? page.Lines.Select(Row) : model.Items.Where(i => i.Pages.Count == 0).Select(i => Row(AmiSetup.LineOf(i))));
                pageTitle.Text = page != null ? page.Title : "Items on no page";
            }
            pageColumn.Visibility = find.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            grid.ItemsSource = rows;
            FillToolbar();
            ShowPanel();
        }

        private static AmiSetupRow Row(AmiSetupLine line)
        {
            var row = new AmiSetupRow { Line = line, Label = line.Text };
            switch (line.Kind)
            {
                case AmiLineKind.Item:
                    row.Type = line.Item.TypeText;
                    row.Cmos = line.Item.CmosText;
                    row.DependsOn = line.Item.DependsOn?.Name.Trim();
                    row.Default = line.Item.OptimalDefault == null ? "" : line.Item.ValueText(line.Item.OptimalDefault.Value);
                    row.PageText = line.Item.PageText;
                    break;
                case AmiLineKind.Page: row.Type = "Submenu"; break;
                case AmiLineKind.Command: row.Type = "Command"; break;
                case AmiLineKind.Gap: row.Label = line.GapStyle == 0 ? "" : line.GapStyle == 1 ? "\u2500\u2500\u2500\u2500\u2500\u2500" : "\u2550\u2550\u2550\u2550\u2550\u2550"; row.Type = line.GapStyle == 0 ? "Blank line" : "Separator"; break;
                case AmiLineKind.Info: row.Type = "Info, set by BIOS code"; break;
                default: row.Type = "Text line"; break;
            }
            row.Hidden = line.Hidden;
            if (line.Hidden) row.Type = "Hidden, " + char.ToLowerInvariant(row.Type[0]) + row.Type.Substring(1);
            return row;
        }

        private void ShowPanel()
        {
            panel.Children.Clear();
            labelBox = null;
            defaultBox = null;
            if (model == null) { panel.Children.Add(Text(error ?? "", "Hint")); return; }
            var rows = grid.SelectedItems.Cast<AmiSetupRow>().ToList();
            if (rows.Count == 0) { panel.Children.Add(Text("Select a line to change it. Double-click a submenu to open it.", "Hint")); return; }
            if (rows.Count > 1)
            {
                panel.Children.Add(new TextBlock { Text = rows.Count + " lines selected", FontSize = 15, FontWeight = FontWeights.SemiBold });
                ActionButtons();
                return;
            }

            var row = rows[0];
            var line = row.Line;
            var item = line.Item;
            panel.Children.Add(new TextBlock { Text = line.Kind == AmiLineKind.Gap || row.Label.Trim().Length == 0 ? row.Type : row.Label.Trim(), FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(Text(row.Type + (item != null ? string.Format(", setup offset {0:X4}h", item.Offset) : ""), "Hint"));
            if (line.CanEditText) ShowTexts(line);
            else if (line.Kind == AmiLineKind.Info) panel.Children.Add(Text("BIOS code draws this line, so its text can't be changed here.", "Hint"));
            if (item != null)
            {
                ShowDefaults(item);
                ShowLook(item);
            }
            ShowAccess(line);
            ActionButtons();
            if (item == null) return;
            Section("CMOS / mask", item.Fields.Count == 0 ? "Not decoded" : item.CmosText);
            string writes = model.WritesText(item);
            if (writes.Length > 0) Section("Register writes", writes);
            else if (model.IsNewSetting(item)) Section("Register writes", "None: the value is only kept in CMOS.");
            if (model.ShowsCurrent(item)) Section("Current value", "Shown in front of the setting's value.");
            Section("Page", item.PageText);
        }

        private void ShowTexts(AmiSetupLine line)
        {
            var item = line.Item;
            var label = labelBox = Box("Label", model.EditableLabel(line), 1);
            label.MaxLength = model.MaxLabel(line);
            var help = line.CanEditHelp ? Box("Help", line.Help.TrimEnd(), 5) : null;
            if (help != null) panel.Children.Add(Text(string.Format("Setup shows {0} characters a line and {1} lines at most, and does not wrap the text.", AmiSetup.HelpWidth, model.MaxHelpLines), "Hint"));
            TextBox options = null;
            if (item != null && item.Options.Count > 0)
            {
                options = Box("Options, one per line in value order", string.Join("\n", item.Options.Select(o => o == AmiSetup.HiddenOption ? "" : o)), item.Options.Count);
                panel.Children.Add(Text(string.Format("Up to {0} characters. An empty line is a value setup skips. A value that was empty may not work on this board.", model.MaxOption), "Hint"));
            }
            else if (item != null && item.OptionsFromCode) Section("Options", "Chosen by BIOS code while setup runs, so the image has no list of them.");
            else if (item != null && item.Kind == AmiItemKind.Options) Section("Options", "The image gives no options for this item.");
            string name = AmiSetup.LineName(line);
            panel.Children.Add(Btn("Save texts", true, () => Apply(name, m => m.EditTexts(line, label.Text, help?.Text, options?.Text.Replace("\r", "").Split('\n')))));
            if (line.Target != null) panel.Children.Add(Text("The page it opens keeps its own title.", "Hint"));
        }

        private void ShowDefaults(AmiSetupItem item)
        {
            if (item.OptimalDefault == null)
            {
                if (item.Kind == AmiItemKind.Options || item.Kind == AmiItemKind.Number) Section("Defaults", model.DefaultsProblem ?? "The BIOS loads no defaults for these CMOS bits.");
                return;
            }
            Func<int> optimal = ValueBox("Optimal default", item, item.OptimalDefault.Value), failSafe = ValueBox("Fail-safe default", item, item.FailSafeDefault.Value);
            panel.Children.Add(Text("Setup's Load Optimal Defaults uses the first one, POST the second when the CMOS battery or checksum is bad." +
                (item.OptionsFromCode ? " BIOS code gives the meaning of the numbers." : ""), "Hint"));
            panel.Children.Add(Btn("Save defaults", false, () => Apply(item.Name.Trim(), m => m.SetDefaults(item, optimal(), failSafe()))));
        }

        /// <summary>A list of the item's options, or a box for a number.</summary>
        private Func<int> ValueBox(string caption, AmiSetupItem item, int value)
        {
            if (item.Options.Count > 0)
            {
                Caption(caption);
                var values = Enumerable.Range(0, item.Options.Count).Where(v => v == value || item.Options[v] != AmiSetup.HiddenOption)
                    .Select(v => new KeyValuePair<int, string>(v, item.Options[v])).ToList();
                var combo = new ComboBox { ItemsSource = values, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = value };
                panel.Children.Add(combo);
                defaultBox = defaultBox ?? combo;
                return () => (int)combo.SelectedValue;
            }
            bool number = item.Kind == AmiItemKind.Number;
            int max = number ? item.Max : (1 << item.Fields[0].Value) - 1;
            Caption(string.Format("{0} ({1} to {2})", caption, number ? item.Min : 0, max));
            var box = new TextBox { Text = value.ToString(), FontFamily = Theme.MonoFont, MaxLength = 5 };
            panel.Children.Add(box);
            defaultBox = defaultBox ?? box;
            return () =>
            {
                int typed;
                if (!int.TryParse(box.Text.Trim(), out typed)) throw new InvalidOperationException(caption + ": enter a number.");
                return typed;
            };
        }

        private void ShowLook(AmiSetupItem item)
        {
            Caption("Look");
            string label = model.EditableLabel(AmiSetup.LineOf(item));
            panel.Children.Add(Check("Sub-item (label indented)", label.StartsWith("  "), true, on => Indent(AmiSetup.LineOf(item), on)));
            string problem = AmiSetup.DependsProblem(item);
            Section("Depends on", item.DependsOn != null ? item.DependsText + "." : problem ?? "Always shown.");
        }

        private void ShowAccess(AmiSetupLine line)
        {
            if (!line.HasAccess) return;
            Caption("Access level");
            var box = new ComboBox { ItemsSource = AmiSetup.AccessLevels, SelectedIndex = line.Access, HorizontalAlignment = HorizontalAlignment.Left, Width = 160,
                ToolTip = "The level AMIBCP calls Access/Use. It matters when setup is entered with the user password." };
            box.SelectionChanged += (s, e) =>
            {
                if (box.SelectedIndex != line.Access && !Apply(AmiSetup.LineName(line), m => m.SetAccess(page, new[] { line }, box.SelectedIndex))) box.SelectedIndex = line.Access;
            };
            panel.Children.Add(box);
        }

        private CheckBox Check(string text, bool on, bool enabled, Func<bool, bool> set)
        {
            var box = new CheckBox { Content = text, IsChecked = on, IsEnabled = enabled, Margin = new Thickness(0, 4, 0, 0) };
            box.Click += (s, e) => { if (!set(box.IsChecked == true)) box.IsChecked = on; };
            return box;
        }

        #region Actions

        private sealed class Command
        {
            public string Name, Keys = "";
            public Func<bool> Run;
        }

        private bool Apply(string what, Func<AmiSetup, AmiSetupEdit> change)
        {
            bool done = window.Apply(what, change);
            if (!done) nextSelection = null;
            return done;
        }

        private static string Title(IList<AmiSetupLine> lines) { return lines.Count == 1 ? AmiSetup.LineName(lines[0]) : lines.Count + " lines"; }

        /// <summary>What can be done with the selected lines, for the panel, the right-click menu and the keys.</summary>
        private List<Command> Actions()
        {
            var list = new List<Command>();
            if (model == null) return list;
            var lines = SelectedLines();
            if (lines.Count == 0) return list;
            Action<string, string, bool, Func<bool>> add = (name, keys, ok, run) => { if (ok) list.Add(new Command { Name = name, Keys = keys, Run = run }); };
            var items = lines.Where(l => l.Item != null).Select(l => l.Item).ToList();
            bool allItems = items.Count == lines.Count, one = lines.Count == 1;
            add("Open page", "Enter", one && lines[0].Target != null, Open);
            add("Show in setup screen", "Ctrl+Enter", one && OnPage && !model.UnusedPages.Contains(page), () => OpenScreen(lines[0]));
            bool setting = one && allItems && AmiSetup.SettingProblem(items[0]) == null;
            add("Edit setting (CMOS, options, register writes)...", OnPage ? "Enter" : "", setting, () => EditSetting(lines[0]));
            add("Go to its page", "Enter", one && !OnPage && allItems && items[0].Pages.Count > 0, Open);
            add("Depends on...", "Ctrl+D", one && allItems && AmiSetup.DependsProblem(items[0]) == null, () => EditDepends(items[0]));
            add("Move up", "Ctrl+Up", OnPage, () => MoveRows(-1));
            add("Move down", "Ctrl+Down", OnPage, () => MoveRows(1));
            add("Move to page...", "F3", OnPage, () => MoveToPage(lines));
            add("Move to new page...", "", OnPage, () => AddPage(lines));
            add("Hide", "Del", OnPage && lines.Any(l => !l.Hidden), () => SetHidden(lines, true));
            add("Show again", "Del", OnPage && lines.All(l => l.Hidden), () => SetHidden(lines, false));
            add("Take off the page", "Ctrl+Del", OnPage && lines.All(AmiSetup.CanTakeOff), () => TakeOff(lines));
            add("Show on page...", "F3", !OnPage && allItems && items.All(i => i.Pages.Count == 0 && AmiSetup.CanShow(i)), () => ShowOnPage(items));
            add("Remove...", "Shift+Del", allItems && items.All(i => i.Pages.Count == 0), () => Remove(items));
            add("Delete setting" + (one ? "..." : "s..."), "Shift+Del", OnPage && allItems && items.All(i => model.IsNewSetting(i)), () => DeleteSettings(lines));
            add("Save as set...", "", OnPage && items.Any(model.CanSave), () => window.SaveSet(page, lines));
            return list;
        }

        private void ActionButtons()
        {
            var actions = Actions();
            if (actions.Count == 0) return;
            Caption("More");
            var wrap = new WrapPanel();
            foreach (var action in actions) wrap.Children.Add(Btn(action.Name, false, action.Run));
            panel.Children.Add(wrap);
        }

        private void FillToolbar()
        {
            toolbar.Children.Clear();
            if (model == null) return;
            if (OnPage)
            {
                if (!model.UnusedPages.Contains(page)) toolbar.Children.Add(Btn("Show in setup screen", false, () => OpenScreen(null)));
                var pageMenu = CommandUi.DropDown("Page", PageMenu());
                pageMenu.Margin = new Thickness(0, 6, 6, 0);
                toolbar.Children.Add(pageMenu);
                toolbar.Children.Add(Btn("Add setting...", false, AddSetting));
                toolbar.Children.Add(Btn("Add set to page...", false, () => window.AddSet(page)));
                toolbar.Children.Add(Btn("Add label line...", false, AddLabel));
                toolbar.Children.Add(Btn("Add blank line", false, () => AddGap(0)));
                toolbar.Children.Add(Btn("Add separator", false, () => AddGap(1)));
                if (model.Items.Any(i => i.Pages.Count == 0 && AmiSetup.CanShow(i))) toolbar.Children.Add(Btn("Add BIOS item...", false, AddItem));
            }
            var room = Text(string.Format("Room: {0} bytes", model.FreeBytes), "Hint");
            room.Margin = new Thickness(4, OnPage ? 14 : 8, 0, 0); // level with the buttons
            room.ToolTip = "Room left for setup lines and new settings. A new setting takes 14 bytes and 2 more for each option, or 17 with a typed number. An item line takes 3 bytes,\n" +
                "a label line 4, a blank line 2, a dependency 3 or more. Taking a line off the page or removing an item gives its bytes back; hiding doesn't.";
            toolbar.Children.Add(room);
            if (model.RoomToAdd <= 0) return;
            var make = Btn("Make room...", false, window.MakeRoom);
            make.Margin = new Thickness(8, OnPage ? 6 : 0, 0, 0);
            toolbar.Children.Add(make);
        }

        private ContextMenu PageMenu()
        {
            var menu = new ContextMenu();
            Action<string, string, Func<bool>> add = (text, problem, run) =>
            {
                var entry = new MenuItem { Header = text, IsEnabled = problem == null, ToolTip = problem };
                ToolTipService.SetShowOnDisabled(entry, true);
                entry.Click += (s, e) => run();
                menu.Items.Add(entry);
            };
            bool unused = model.UnusedPages.Contains(page);
            add("Add submenu page...", null, () => AddPage(new AmiSetupLine[0]));
            add("Add page to the menu bar...", model.MaxTab < 1 ? "The menu bar is full." : null, AddTab);
            if (unused) add("Add menu entry for this page...", null, LinkPage);
            menu.Items.Add(new Separator());
            add("Rename page...", null, RenamePage);
            add("Current values...", model.CurrentProblem == null ? null : "Not possible on this image: " + model.CurrentProblem, () => window.CurrentValues(page));
            add("Export page's settings as set...", null, () => window.ExportPage(page));
            add("Remove page...", model.RemovePageProblem(page), RemovePage);
            return menu;
        }

        private string AskTitle(string title, string message, string ok, string text, int max)
        {
            var dialog = new PickDialog(title, message, new PickDialog.Choice[0], ok, "Title", text, max) { Owner = Window.GetWindow(this) };
            return dialog.ShowDialog() == true ? dialog.TextResult.Trim() : null;
        }

        /// <summary>A new submenu page. The selected lines go into it, or it starts empty.</summary>
        private bool AddPage(IList<AmiSetupLine> lines)
        {
            string title = AskTitle(lines.Count > 0 ? "Move to new page" : "Add submenu page", lines.Count > 0
                ? string.Format("A submenu line takes the place of {0} and opens a new page that shows {1}.", Title(lines), lines.Count == 1 ? "it" : "them")
                : "The submenu line goes below the selected line, or to the end of the page. Then move lines into the new page.", "Add", "", Math.Min(model.MaxSubmenu, model.MaxHeading));
            if (title == null) return false;
            var selected = SelectedIndexes();
            int at = lines.Count > 0 ? page.Lines.IndexOf(lines[0]) : selected.Count > 0 ? selected.Last() + 1 : page.Lines.Count;
            nextSelection = new List<int> { at };
            return Apply(title, m => m.AddPage(page, lines.Count == 0 && at > 0 ? page.Lines[at - 1] : null, lines, title, "Press Enter to open\nthis page."));
        }

        private bool AddTab()
        {
            string title = AskTitle("Add page to the menu bar", "The new page goes in front of the last one. It starts empty: move lines into it.", "Add", "", Math.Min(model.MaxTab, model.MaxHeading));
            return title != null && Apply(title, m => m.AddTab(title));
        }

        private bool LinkPage()
        {
            var target = page;
            var choice = new PickDialog.Choice { Label = "Page" };
            var unused = model.UnusedPages;
            for (int i = 0; i < model.Pages.Count; i++)
                if (!unused.Contains(model.Pages[i])) choice.Items.Add(new KeyValuePair<int, string>(i, model.Pages[i].Title));
            var dialog = new PickDialog("Add menu entry", string.Format("Nothing in setup opens {0}. Add a submenu line for it at the end of this page:", target.Title), new[] { choice }, "Add", "Submenu text", target.Title,
                Math.Min(model.MaxSubmenu, model.MaxHeading)) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return false;
            return Apply(target.Title, m => m.LinkPage(m.Pages[dialog.Result[0]], null, target, dialog.TextResult.Trim(), ""));
        }

        private bool RenamePage()
        {
            string title = AskTitle("Rename page", model.Tabs.Contains(page) ? "The name of the page in the menu bar. The heading on the page stays as it is." : "The heading of the page. The submenu line that opens it keeps its own text.", "Rename", page.Title, model.MaxPageTitle(page));
            return title != null && Apply(page.Title, m => m.RenamePage(page, title));
        }

        private bool RemovePage()
        {
            int items = page.Lines.Count(l => l.Item != null && l.Item.Pages.Count == 1);
            if (Dialogs.Show(Window.GetWindow(this), string.Format("Remove the page {0} and its menu entry? {1}", page.Title, items == 0 ? "None of its items are lost." :
                items == 1 ? "The item only it shows goes to \"Not on a page\"." : string.Format("The {0} items only it shows go to \"Not on a page\".", items)),
                "Remove page", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
            var going = page;
            nextSelection = new List<int>();
            page = model.Pages.FirstOrDefault(p => p != going && p.Lines.Any(l => l.Target == going)) ?? model.Tabs.First(t => t != going);
            if (Apply(going.Title, m => m.RemovePage(going))) return true;
            page = going;
            return false;
        }

        private bool OpenScreen(AmiSetupLine line)
        {
            window.OpenScreen(page, line);
            return true;
        }

        /// <summary>Selects a line of a page, or only the page.</summary>
        public void Reveal(AmiSetupPage target, AmiSetupLine line)
        {
            if (model == null || !model.Pages.Contains(target)) return;
            page = target;
            filling = true;
            search.Text = "";
            Select(tree.Items, page);
            filling = false;
            ShowRows();
            grid.SelectedItem = grid.Items.OfType<AmiSetupRow>().FirstOrDefault(r => r.Line == line);
            if (grid.SelectedItem != null) grid.ScrollIntoView(grid.SelectedItem);
            grid.Focus();
        }

        private bool Open()
        {
            var lines = SelectedLines();
            if (lines.Count != 1) return false;
            if (lines[0].Target != null) return Select(tree.Items, lines[0].Target);
            var item = lines[0].Item;
            if (OnPage && item != null && AmiSetup.SettingProblem(item) == null) return EditSetting(lines[0]);
            if (OnPage || item == null || item.Pages.Count == 0) return false;
            page = item.Pages[0];
            filling = true;
            search.Text = "";
            Select(tree.Items, page);
            filling = false;
            ShowRows();
            grid.SelectedItem = grid.Items.OfType<AmiSetupRow>().FirstOrDefault(r => r.Line.Item == item);
            return true;
        }

        private bool MoveRows(int step)
        {
            var lines = SelectedLines();
            if (!OnPage || lines.Count == 0) return false;
            // the same block move as in AmiSetup.MoveLines, to select the lines again
            var order = Enumerable.Range(0, page.Lines.Count).ToList();
            var picked = new HashSet<int>(SelectedIndexes());
            for (int k = step < 0 ? 1 : order.Count - 2; k >= 0 && k < order.Count; k -= step)
            {
                int to = k + step;
                if (!picked.Contains(order[k]) || picked.Contains(order[to])) continue;
                int t = order[k]; order[k] = order[to]; order[to] = t;
            }
            nextSelection = Enumerable.Range(0, order.Count).Where(i => picked.Contains(order[i])).ToList();
            return Apply(Title(lines), m => m.MoveLines(page, lines, step));
        }

        private AmiSetupPage PickPage(string title, string message, string ok)
        {
            var choice = new PickDialog.Choice { Label = "Page" };
            for (int i = 0; i < model.Pages.Count; i++)
                if (model.Pages[i] != page) choice.Items.Add(new KeyValuePair<int, string>(i, model.Pages[i].Title));
            var dialog = new PickDialog(title, message, new[] { choice }, ok) { Owner = Window.GetWindow(this) };
            return dialog.ShowDialog() == true ? model.Pages[dialog.Result[0]] : null;
        }

        private bool MoveToPage(IList<AmiSetupLine> lines)
        {
            var target = PickPage("Move to page", string.Format("Move {0} to the end of this page:", Title(lines)), "Move");
            if (target == null) return false;
            nextSelection = new List<int>();
            return Apply(Title(lines), m => m.MoveToPage(page, lines, target));
        }

        /// <summary>Switches lines off or on in their place; an item goes with every page that shows it.</summary>
        private bool SetHidden(IList<AmiSetupLine> lines, bool hidden)
        {
            return Apply(Title(lines), m => m.SetHidden(page, lines, hidden));
        }

        private bool TakeOff(IList<AmiSetupLine> lines)
        {
            nextSelection = new List<int> { Math.Min(SelectedIndexes()[0], page.Lines.Count - lines.Count - 1) };
            return Apply(Title(lines), m => m.TakeOff(page, lines));
        }

        private bool ShowOnPage(IList<AmiSetupItem> items)
        {
            var target = PickPage("Show on page", "Show the item at the end of this page. An item no page of the original BIOS shows may do nothing on this board.", "Show");
            if (target == null) return false;
            nextSelection = new List<int>();
            return Apply(items.Count == 1 ? items[0].Name.Trim() : items.Count + " items", m => m.ShowItems(items, target));
        }

        private bool AddSetting()
        {
            if (!OnPage) return false;
            var selected = SelectedLines();
            return window.EditSetting(page, selected.LastOrDefault(), true);
        }

        private bool EditSetting(AmiSetupLine line) { return window.EditSetting(OnPage ? page : line.Item.Pages.FirstOrDefault(), line, false); }

        private bool DeleteSettings(IList<AmiSetupLine> lines)
        {
            if (Dialogs.Show(Window.GetWindow(this), string.Format("Delete {0} from the BIOS, with the options, defaults and register writes?", string.Join(", ", lines.Select(l => AmiSetup.LineName(l)))),
                "Delete setting", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
            nextSelection = new List<int> { Math.Min(SelectedIndexes()[0], page.Lines.Count - lines.Count - 1) };
            return Apply(Title(lines), m => m.DeleteSettings(page, lines));
        }

        private bool AddItem()
        {
            var choice = new PickDialog.Choice { Label = "Item" };
            for (int i = 0; i < model.Items.Count; i++)
                if (model.Items[i].Pages.Count == 0 && AmiSetup.CanShow(model.Items[i]))
                    choice.Items.Add(new KeyValuePair<int, string>(i, string.Format("{0}  ({1})", model.Items[i].Name.Trim(), model.Items[i].CmosText)));
            var dialog = new PickDialog("Add item", "Items of this BIOS that are on no page. The item goes below the selected line, or to the end of the page.", new[] { choice }, "Add") { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return false;
            var item = model.Items[dialog.Result[0]];
            return Insert(item.Name.Trim(), (m, behind) => m.ShowItems(new[] { item }, page, behind));
        }

        /// <summary>Adds a line below the selected one, or at the end of the page, and selects it.</summary>
        private bool Insert(string what, Func<AmiSetup, AmiSetupLine, AmiSetupEdit> change)
        {
            if (!OnPage) return false;
            var selected = SelectedIndexes();
            int at = selected.Count > 0 ? selected.Last() : page.Lines.Count - 1;
            nextSelection = new List<int> { at + 1 };
            return Apply(what, m => change(m, at >= 0 ? page.Lines[at] : null));
        }

        private bool AddGap(int style) { return Insert(page?.Title, (m, behind) => m.InsertGap(page, behind, style)); }

        private bool AddLabel()
        {
            if (!OnPage) return false;
            var dialog = new PickDialog("Add label line", "The text goes below the selected line. Without a selected line it goes to the end of the page.", new PickDialog.Choice[0], "Add", "Text", "", model.MaxHeading) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return false;
            return Insert(page.Title, (m, behind) => m.InsertLabel(page, behind, dialog.TextResult));
        }

        private bool Remove(IList<AmiSetupItem> items)
        {
            string names = string.Join(", ", items.Select(i => i.Name.Trim()));
            if (Dialogs.Show(Window.GetWindow(this), string.Format("Remove {0} from the BIOS for good? This makes room for other lines. Its CMOS bits keep their defaults, but setup can't show it again.", names),
                "Remove from setup", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
            nextSelection = new List<int>();
            return Apply(names, m => m.RemoveItems(items));
        }

        private bool Indent(AmiSetupLine line, bool on)
        {
            string label = model.EditableLabel(line);
            return Apply(AmiSetup.LineName(line), m => m.EditTexts(line, on ? "  " + label : label.Substring(2), null, null));
        }

        /// <summary>Picks the item it depends on, then the values of that item that hide it.</summary>
        private bool EditDepends(AmiSetupItem item)
        {
            var owner = Window.GetWindow(this);
            var choice = new PickDialog.Choice { Label = "Depends on", Selected = item.DependsOn == null ? -1 : model.Items.IndexOf(item.DependsOn) };
            choice.Items.Add(new KeyValuePair<int, string>(-1, "(nothing: always shown)"));
            foreach (var other in model.Items.Where(i => i != item && i.Kind == AmiItemKind.Options && (i.Options.Count > 0 || i == item.DependsOn))
                .OrderBy(i => i.Pages.Intersect(item.Pages).Any() ? 0 : 1))
                choice.Items.Add(new KeyValuePair<int, string>(model.Items.IndexOf(other), string.Format("{0}  ({1})", other.Name.Trim(), other.PageText)));
            var dialog = new PickDialog("Depends on", string.Format("{0} can be hidden while another item has certain values.", item.Name.Trim()), new[] { choice }, "Next") { Owner = owner };
            if (dialog.ShowDialog() != true) return false;
            if (dialog.Result[0] < 0) return Apply(item.Name.Trim(), m => m.SetDepends(item, null, null));

            var parent = model.Items[dialog.Result[0]];
            var values = Enumerable.Range(0, parent.Options.Count > 0 ? parent.Options.Count : 1 << parent.Fields[0].Value).ToList();
            var ticked = values.Select(v => parent == item.DependsOn ? item.HiddenBy.Contains(v) : parent.Options.Count > 0 && parent.Options[v] == "Disabled").ToList();
            var list = new CheckListDialog("Depends on", string.Format("Hide {0} while {1} is:", item.Name.Trim(), parent.Name.Trim()), values.Select(parent.ValueText).ToList(), ticked) { Owner = owner, Height = 360 };
            if (list.ShowDialog() != true) return false;
            return Apply(item.Name.Trim(), m => m.SetDepends(item, parent, values.Where(v => list.Checked[v]).ToList()));
        }

        private void GridKey(object sender, KeyEventArgs e)
        {
            if (model == null) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            bool plain = mods == ModifierKeys.None, ctrl = mods == ModifierKeys.Control;
            Action<Control> focus = box => { if (box == null) return; e.Handled = true; box.Focus(); (box as TextBox)?.SelectAll(); };
            Func<string, bool> run = keys =>
            {
                var action = Actions().FirstOrDefault(a => a.Keys == keys);
                if (action == null) return false;
                e.Handled = true;
                return action.Run();
            };
            if (plain && key == Key.F2) focus(labelBox);
            else if (plain && key == Key.F4) focus(defaultBox);
            else if (plain && key == Key.Enter) run("Enter");
            else if (plain && key == Key.F3) run("F3");
            else if (plain && key == Key.Delete) run("Del");
            else if (ctrl && key == Key.Delete) run("Ctrl+Del");
            else if (mods == ModifierKeys.Shift && key == Key.Delete) run("Shift+Del");
            else if (ctrl && key == Key.D) run("Ctrl+D");
            else if (ctrl && key == Key.Enter) run("Ctrl+Enter");
            else if (ctrl && (key == Key.Up || key == Key.Down)) { e.Handled = true; run(key == Key.Up ? "Ctrl+Up" : "Ctrl+Down"); }
            else if (plain && key == Key.Insert) { e.Handled = true; AddGap(0); }
            else if (ctrl && key == Key.Insert) { e.Handled = true; AddLabel(); }
            else if (ctrl && (key == Key.OemMinus || key == Key.Subtract))
            {
                var lines = SelectedLines();
                if (lines.Count != 1 || lines[0].Item == null) return;
                e.Handled = true;
                Indent(lines[0], !model.EditableLabel(lines[0]).StartsWith("  "));
            }
        }

        #endregion

        private static Button Btn(string text, bool primary, Func<bool> run)
        {
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 6, 0) };
            if (primary) button.Style = Application.Current?.TryFindResource("PrimaryButton") as Style;
            button.Click += (s, e) => run();
            return button;
        }

        private void Caption(string text)
        {
            var head = Text(text, "Caption");
            head.Margin = new Thickness(0, 10, 0, 3);
            panel.Children.Add(head);
        }

        private TextBox Box(string caption, string text, int lines)
        {
            Caption(caption);
            var box = new TextBox { Text = text.Replace("\n", Environment.NewLine), FontFamily = Theme.MonoFont };
            if (lines > 1 || caption != "Label")
            {
                // lines as setup shows them: never wrapped here either
                box.AcceptsReturn = true;
                box.Height = 14 + 17 * Math.Min(12, Math.Max(2, lines));
                box.VerticalContentAlignment = VerticalAlignment.Top;
                box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                box.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
            panel.Children.Add(box);
            return box;
        }

        private void Section(string caption, string text)
        {
            Caption(caption);
            var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            body.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            panel.Children.Add(body);
        }

        private DataGridTextColumn Column(string header, string property, DataGridLength width, double min)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty, new System.Windows.Data.Binding(property)));
            var column = new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(property), Width = width, MinWidth = min, ElementStyle = style };
            grid.Columns.Add(column);
            return column;
        }

        private void Put(UIElement e, int column, int row)
        {
            SetColumn(e, column);
            SetRow(e, row);
            Children.Add(e);
        }

        private static TextBlock Text(string text, string style)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Style = Application.Current?.TryFindResource(style) as Style };
        }
    }
}
