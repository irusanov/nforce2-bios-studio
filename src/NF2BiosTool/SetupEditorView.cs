using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>What the Setup editor asks the main window to do (all change the loaded image and refresh it).</summary>
    public sealed class SetupEditorActions
    {
        /// <summary>The setup items of the loaded image (with links); throws when there is none.</summary>
        public Func<SetupScreen> Load { get; set; }
        /// <summary>Single-item actions shared with the setup screen window.</summary>
        public SetupActions Item { get; set; } = new SetupActions();
        /// <summary>New label and help (null = keep).</summary>
        public Func<int, string, string, bool> SaveText { get; set; }
        /// <summary>New fail-safe and optimized default (option values).</summary>
        public Func<int, int, int, bool> SaveDefaults { get; set; }
        public Func<IList<int>, bool> HideMany { get; set; }
        public Func<IList<int>, bool> RemoveMany { get; set; }
        public Func<IList<int>, bool> MoveToExtension { get; set; }
        public Func<IList<int>, bool, bool> SubItemMany { get; set; }
        public Func<IList<int>, bool, bool> BlankLineMany { get; set; }
        public Func<IList<int>, TweaksMenu.ItemStatus, bool> StatusMany { get; set; }
        /// <summary>Keeps items visible that the BIOS hides at every start (true), or lets it hide them again.</summary>
        public Func<IList<int>, bool, bool> KeepVisible { get; set; }
        /// <summary>Opens the setup screen window on a page with a record selected.</summary>
        public Action<int, int> OpenScreen { get; set; }
        /// <summary>Records that are Setup Tweaks settings (custom pages, with option ROM entries).</summary>
        public Func<HashSet<int>> Settings { get; set; }
        /// <summary>Looks up (CMOS index, mask): the number of register writes and what applies them at boot (null = the BIOS or nothing).</summary>
        public Func<Func<int, int, Tuple<int, string>>> Writes { get; set; }
        /// <summary>Names what applies an extension setting at boot (CMOS index, mask, writes, early).</summary>
        public Func<Func<int, int, int, bool, string>> BootSteps { get; set; }
        /// <summary>The extension as a set, staged edits included; throws when its writes cannot be matched.</summary>
        public Func<ScreenItem, TweakSet> ShownExtension { get; set; }
        /// <summary>Custom pages of the image.</summary>
        public Func<HashSet<int>> CustomPages { get; set; }
        /// <summary>The image has the relocated range (room for new records).</summary>
        public Func<bool> HasRoom { get; set; }
        public Func<bool> SlotsOnly { get; set; }
        /// <summary>Slots only, and Make room can still add a record range.</summary>
        public Func<bool> CanAddRange { get; set; }
        /// <summary>Records of the BIOS's blank lines that new settings can take over (null = none).</summary>
        public Func<ICollection<int>> FreeSlots { get; set; }
        /// <summary>The page can take settings and sets (custom pages, and stock pages but the main menu once room is made).</summary>
        public Func<int, bool> CanHoldSettings { get; set; }
        public Func<int, bool> AddSetting { get; set; }
        public Func<int, bool> EditSetting { get; set; }
        public Func<int, bool> AddSetToPage { get; set; }
        public Func<int, bool> ExportPage { get; set; }
        /// <summary>Saves the settings among these records of one page as a set.</summary>
        public Func<IList<int>, bool> SaveSet { get; set; }
        public Func<int, bool> ExtensionLab { get; set; }
        public Func<int, bool> InsertExtension { get; set; }
        public Func<Window,ScreenItem,ScreenItem,string,bool> ExtensionAction { get; set; }
        public Func<Window,ScreenItem,ScreenItem[],string,bool> ExtensionMany { get; set; }
        /// <summary>Saves the label and help of an extension setting or label line (owner, page, row, label, help).</summary>
        public Func<Window,ScreenItem,ScreenItem,string,string,bool> ExtensionText { get; set; }
        /// <summary>Single commands on extension rows are staged; this says whether staged edits wait to be built.</summary>
        public Func<bool> ExtensionPending { get; set; }
        /// <summary>Validates and builds the staged extension edits once.</summary>
        public Func<Window,bool> ApplyExtension { get; set; }
        public Action DiscardExtension { get; set; }
        public Func<int, bool> CurrentValues { get; set; }
        public Func<int, bool> AddPageUnder { get; set; }
        public Func<bool> AddTab { get; set; }
        /// <summary>Asks for another name for the tab of this page.</summary>
        public Func<int, bool> RenameTab { get; set; }
        /// <summary>Moves the tab of this page one place left (-1) or right (1).</summary>
        public Func<int, int, bool> MoveTab { get; set; }
        public Func<int, bool> RemovePage { get; set; }
        public Func<bool> MakeRoom { get; set; }
    }

    /// <summary>A row of the item grid.</summary>
    public sealed class SetupEditorRow : SetupItemCells
    {
        public ScreenItem Item { get; set; }
        public int Offset { get { return Item.Offset; } }
    }

    /// <summary>
    /// The Setup editor tab, built in code: a page tree (main menu, the submenus it opens, custom pages, hidden items),
    /// the items of the chosen page (or of a search over all pages) with multiple selection, a panel to edit the selected
    /// item, and a right-click menu with the actions that fit the selection.
    /// </summary>
    public sealed class SetupEditorView : Grid
    {
        private readonly SetupEditorActions actions;
        private SetupScreen model;
        private readonly TreeView tree = new TreeView { BorderThickness = new Thickness(1) };
        private readonly DataGrid grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow,
            HeadersVisibility = DataGridHeadersVisibility.Column, CanUserReorderColumns = false, CanUserSortColumns = true,
        };
        private readonly TextBox search = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Search labels on all pages (F000 offsets and CMOS indexes too, as 1EF3 or 52h; 'hidden' also finds the items the BIOS hides at every start, 'visible' the ones kept visible)" };
        private readonly TextBlock pageTitle = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly StackPanel panel = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        private readonly Border pendingBar = new Border { Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(6),
            Background = Theme.Brush("WarnBg"), BorderBrush = Theme.Brush("WarnBorder"),
            BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
        private readonly WrapPanel toolbar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        private HashSet<int> settings = new HashSet<int>(), customPages = new HashSet<int>();
        private int page = -1;
        private ScreenItem folder;
        private readonly SetupItemTable.Columns columns;
        // What the boot code does with the items, read again with the image (Reload) when rows need it.
        private Func<int, int, Tuple<int, string>> writes;
        private Func<int, int, int, bool, string> bootSteps;
        private TweakSet shown;
        private readonly TextBlock helpKeys;
        private readonly string hostKeys;
        private bool InExtension => folder!=null && search.Text.Trim().Length==0;
        private bool filling;
        private Window Owner { get { return Window.GetWindow(this); } }

        public SetupEditorView(SetupEditorActions actions)
        {
            this.actions = actions ?? new SetupEditorActions();
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340), MinWidth = 150 });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330), MinWidth = 220 });

            // Row 0 is one bar across the tab: the search box over the tree lines up with the page actions over the items.
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var searchBox = new Grid { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };
            searchBox.Children.Add(search);
            var placeholder = new TextBlock { Text = "Search all pages", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0),
                Foreground = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.Gray };
            searchBox.Children.Add(placeholder);
            search.TextChanged += (s, e) => placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetColumn(searchBox, 0);
            SetRow(searchBox, 0);
            Children.Add(searchBox);
            var topRight = new Border { MinHeight = 30, Margin = new Thickness(0, 0, 0, 8), Child = toolbar, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(topRight, 2);
            SetRow(topRight, 0);
            Children.Add(topRight);

            // left: page tree
            var left = new DockPanel();
            var pagesLabel = new TextBlock { Text = "Pages", Margin = new Thickness(0, 0, 0, 4) };
            ApplyStyle(pagesLabel, "Caption");
            pagesLabel.Margin = new Thickness(0, 2, 0, 6);
            DockPanel.SetDock(pagesLabel, Dock.Top);
            left.Children.Add(pagesLabel);
            left.Children.Add(tree);
            SetColumn(left, 0);
            SetRow(left, 1);
            Children.Add(left);
            search.TextChanged += (s, e) => { if (!filling) ShowRows(); };
            tree.SelectedItemChanged += (s, e) =>
            {
                if (filling) return;
                var t = tree.SelectedItem as TreeViewItem;
                if (t == null || !(t.Tag is int)) return;
                page = (int)t.Tag;
                folder=null;
                filling = true;
                search.Text = "";
                filling = false;
                ShowRows();
            };

            var treeMenu = new ContextMenu();
            tree.ContextMenu = treeMenu;
            tree.ContextMenuOpening += (s, e) =>
            {
                treeMenu.Items.Clear();
                foreach (var a in PageActions(page))
                {
                    var act = a.Item2;
                    string gesture;
                var mi = new MenuItem { Header = a.Item1 };
                if (Gestures.TryGetValue(a.Item1, out gesture)) mi.InputGestureText = gesture;
                    mi.Click += (s2, e2) => act();
                    treeMenu.Items.Add(mi);
                }
                if (treeMenu.Items.Count == 0) e.Handled = true;
            };
            tree.PreviewMouseRightButtonDown += (s, e) =>
            {
                // right-click selects the page under the mouse first
                var src = e.OriginalSource as DependencyObject;
                while (src != null && !(src is TreeViewItem)) src = VisualTreeHelper.GetParent(src);
                var t = src as TreeViewItem;
                if (t != null) { t.IsSelected = true; t.Focus(); }
            };

            var split1 = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
            SetColumn(split1, 1);
            SetRowSpan(split1, 2);
            Children.Add(split1);

            // middle: items
            var mid = new DockPanel();
            DockPanel.SetDock(pageTitle, Dock.Top);
            mid.Children.Add(pageTitle);
            // staged extension edits: built and validated once, on demand
            var pendingRow = new DockPanel();
            var applyPending = new Button { Content = "Validate and apply", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2),
                ToolTip = "Build the extension page with all changes below and test it in the emulator, once (F10)" };
            var discardPending = new Button { Content = "Discard", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            ApplyStyle(applyPending, "PrimaryButton");
            applyPending.Click += (s, e) => ApplyStaged();
            discardPending.Click += (s, e) =>
            {
                if (Dialogs.Confirm(Owner, "Discard extension changes", "Discard the extension changes that are not applied yet?", "Discard", "Cancel", true))
                    this.actions.DiscardExtension?.Invoke();
            };
            DockPanel.SetDock(discardPending, Dock.Right);
            DockPanel.SetDock(applyPending, Dock.Right);
            pendingRow.Children.Add(discardPending);
            pendingRow.Children.Add(applyPending);
            pendingRow.Children.Add(new TextBlock { Text = "Extension changes are not built into the image yet. Make all your edits, then validate and apply them once (F10).",
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush("WarnText") });
            pendingBar.Child = pendingRow;
            DockPanel.SetDock(pendingBar, Dock.Top);
            mid.Children.Add(pendingBar);
            var hint = new TextBlock { Text = "Ctrl/Shift+click selects several items; right-click for the actions that fit them. Keys as in the setup screen: F2 texts, F3 move to page, F4 defaults, F8 options shown, F9 status/type, Ins blank line, Ctrl+Ins label line, Ctrl+- sub-item, Ctrl+D depends on, Ctrl+Up/Down reorder, Del hide, Shift+Del remove, Enter or double-click opens the setup screen.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            ApplyStyle(hint, "Hint");
            helpKeys=hint;
            hostKeys=hint.Text;
            DockPanel.SetDock(hint, Dock.Bottom);
            mid.Children.Add(hint);
            columns = SetupItemTable.AddColumns(grid);
            mid.Children.Add(grid);
            SetColumn(mid, 2);
            SetRow(mid, 1);
            Children.Add(mid);
            grid.SelectionChanged += (s, e) => { if (!filling) ShowPanel(); };
            grid.MouseDoubleClick += (s, e) =>
            {
                var r = grid.SelectedItem as SetupEditorRow;
                if (InExtension) { ExtensionCommand(r?.Item.Placeholder==true ? "Add" : "Edit"); return; }
                if (r != null && this.actions.OpenScreen != null) this.actions.OpenScreen(r.Item.Page, r.Offset);
            };
            var menu = new ContextMenu();
            grid.ContextMenu = menu;
            grid.ContextMenuOpening += (s, e) => { if (!FillMenu(menu)) e.Handled = true; };
            grid.PreviewKeyDown += Grid_PreviewKeyDown;

            var split2 = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
            SetColumn(split2, 3);
            SetRowSpan(split2, 2);
            Children.Add(split2);

            var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            SetColumn(scroll, 4);
            SetRowSpan(scroll, 2);
            Children.Add(scroll);
            ShowPanel();
        }

        private void ApplyStyle(FrameworkElement e, string key)
        {
            var st = TryFindResource(key) as Style ?? Application.Current?.TryFindResource(key) as Style;
            if (st != null && st.TargetType.IsAssignableFrom(e.GetType())) e.Style = st;
        }

        #region Data

        /// <summary>Reads the items again, keeping the page, search and selection.</summary>
        public void Reload()
        {
            var keep = Selected().Select(r => r.Offset).ToList();
            try { model = actions.Load != null ? actions.Load() : null; }
            catch (Exception) { model = null; }
            freeSlots = actions.FreeSlots?.Invoke();
            model?.UpdateLinks();
            writes = null;
            bootSteps = null;
            shown = null;
            try { settings = actions.Settings != null ? actions.Settings() : new HashSet<int>(); } catch (Exception) { settings = new HashSet<int>(); }
            try { customPages = actions.CustomPages != null ? actions.CustomPages() : new HashSet<int>(); } catch (Exception) { customPages = new HashSet<int>(); }
            filling = true;
            if (model == null) tree.Items.Clear();
            else
            {
                var nodes = new List<TreeViewItem>();
                if (page < 0 || !model.Pages().Any(p => p.Key == page)) page = model.MainPage;
                var seen = new HashSet<int>();
                if (model.Tabbed)
                {
                    // tabbed setup (ASUS): one root per tab, in tab order
                    foreach (var tab in model.Tabs)
                        if (!seen.Contains(tab.Page)) nodes.Add(Node(tab.Page, "Tab: " + tab.Label, seen));
                }
                else nodes.Add(Node(model.MainPage, "Main menu", seen));
                // pages nothing on the tree opens (orphans, custom pages whose entry is hidden)
                foreach (var p in model.Pages().Where(p => p.Key != 0 && !seen.Contains(p.Key)))
                    nodes.Add(Node(p.Key, p.Value, seen));
                if (model.Items.Any(i => i.Page == 0)) nodes.Add(Node(0, "Hidden items", seen));
                ShowNodes(nodes);
                var previous=folder;
                folder=null;
                string path=previous?.ExtensionPath;
                while (path!=null && !SelectFolder(tree.Items,path))
                {
                    int split=path.LastIndexOf('/');
                    path=split>=0 ? path.Substring(0,split) : path.Length>0 ? "" : null;
                }
                if (path==null) Select(tree.Items);
            }
            filling = false;
            ShowRows(keep);
        }

        /// <summary>Most edits leave the pages as they are: then the shown nodes stay and take over what changed, which is much quicker.</summary>
        private void ShowNodes(List<TreeViewItem> nodes)
        {
            if (SameNodes(tree.Items, nodes)) { UpdateNodes(tree.Items, nodes); return; }
            tree.Items.Clear();
            foreach (var n in nodes) tree.Items.Add(n);
        }

        private static bool SameNodes(IList shown, IList nodes)
        {
            if (shown.Count != nodes.Count) return false;
            for (int k = 0; k < nodes.Count; k++)
            {
                TreeViewItem a = (TreeViewItem)shown[k], b = (TreeViewItem)nodes[k];
                var entry = b.Tag as ScreenItem;
                if (entry != null ? (a.Tag as ScreenItem)?.ExtensionPath != entry.ExtensionPath : !Equals(a.Tag, b.Tag)) return false;
                if (!SameNodes(a.Items, b.Items)) return false;
            }
            return true;
        }

        private static void UpdateNodes(IList shown, IList nodes)
        {
            for (int k = 0; k < nodes.Count; k++)
            {
                TreeViewItem a = (TreeViewItem)shown[k], b = (TreeViewItem)nodes[k];
                a.Tag = b.Tag;
                if (!Equals(a.Header, b.Header)) a.Header = b.Header;
                UpdateNodes(a.Items, b.Items);
            }
        }

        private TreeViewItem Node(int p, string title, HashSet<int> seen)
        {
            seen.Add(p);
            int n = model.Items.Count(i => i.Page == p);
            var t = new TreeViewItem { Header = string.Format("{0}  ({1})", SetupText.FromBios(title ?? "").Trim(), p == 0 ? n + " items" : "page " + p + ", " + n), Tag = p, IsExpanded = true };
            if (p == 0) return t;
            foreach (var entry in model.Items.Where(i => i.Page == p && i.Extension != null))
                t.Items.Add(ExtensionNode(entry,p));
            foreach (var e in model.Items.Where(i => i.Page == p && i.OpensPage).OrderBy(i => i.Row))
                if (!seen.Contains(e.Target) && model.Items.Any(i => i.Page == e.Target))
                    t.Items.Add(Node(e.Target, model.Title(e.Target), seen));
            return t;
        }

        private TreeViewItem ExtensionNode(ScreenItem entry,int host)
        {
            string kind=entry.IsExtensionTab ? "tab" : entry.ExtensionTabbed ? "tabs" : "extension";
            var child=new TreeViewItem { Header=entry.Name+"  ("+kind+", "+entry.Extension.Count+")",Tag=entry,IsExpanded=true };
            foreach (var nested in entry.Extension.Where(x=>x.Extension!=null))
                child.Items.Add(ExtensionNode(nested,host));
            child.Selected+=(sender,args)=>{
                if (filling || args.OriginalSource!=child) return;
                page=host;
                folder=(ScreenItem)child.Tag;   // as the last Reload read it
                filling=true;
                search.Text="";
                filling=false;
                ShowRows(new List<int>());
            };
            return child;
        }

        private bool SelectFolder(ItemCollection items,string path)
        {
            foreach (TreeViewItem node in items)
            {
                if (node.Tag is ScreenItem entry && entry.ExtensionPath==path)
                {
                    folder=entry;
                    node.IsSelected=true;
                    node.BringIntoView();
                    return true;
                }
                if (SelectFolder(node.Items,path)) return true;
            }
            return false;
        }

        private bool ExtensionCommand(string command)
        {
            var group=Selected().Select(r=>r.Item).OrderBy(i=>folder.Extension.IndexOf(i)).ToArray();
            if (command=="Hide") command=group.All(i=>i.Invisible) ? "StatusNormal" : "StatusHidden";
            if (group.Length>1 && new[]{"Gap","Indent","GapOn","GapOff","IndentOn","IndentOff","Up","Down","Move","SaveSet","Remove","Edit","DependsOn",
                "StatusNormal","StatusShowOnly","StatusHidden","Defaults","Options","Status","Label"}.Contains(command))
            {
                if (new[]{"Edit","Defaults","Options","Status","Label"}.Contains(command) || group.Any(i=>!IsLine(i))) return false;
                if (command=="DependsOn" && group.Any(i=>i.Placeholder)) return false;
                int first=folder.Extension.IndexOf(group[0]);
                if (actions.ExtensionMany?.Invoke(Owner,folder,group,command)!=true) return false;
                if (InExtension && grid.Items.Count>0)
                {
                    filling=true;
                    grid.SelectedItems.Clear();
                    foreach (var r in grid.Items.OfType<SetupEditorRow>())
                        if (IsLine(r.Item) && group.Any(i=>i.Name==r.Item.Name && i.CmosIndex==r.Item.CmosIndex && i.Mask==r.Item.Mask))
                            grid.SelectedItems.Add(r);
                    if (grid.SelectedItems.Count==0) grid.SelectedIndex=Math.Min(first,grid.Items.Count-1);
                    filling=false;
                    ShowPanel();
                    grid.ScrollIntoView(grid.SelectedItem);
                }
                return true;
            }
            var row=(grid.SelectedItem as SetupEditorRow)?.Item;
            if ((command.StartsWith("Gap") || command.StartsWith("Indent") || command.StartsWith("Status") || command=="Up" || command=="Down" ||
                command=="Move" || command=="DependsOn" || command=="Defaults" || command=="Options") && (row==null || !IsLine(row))) return false;
            if ((command=="DependsOn" || command=="Defaults" || command=="Options") && row.Placeholder) return false;
            if (command=="Edit" && row?.Extension!=null) return SelectFolder(tree.Items,row.ExtensionPath);
            int index=grid.SelectedIndex;
            if (actions.ExtensionAction?.Invoke(Owner,folder,row,command)!=true) return false;
            if (InExtension && grid.Items.Count>0)
            {
                if (command=="Up") index--;
                if (command=="Down") index++;
                if (command=="Add") index=folder.Extension.FindLastIndex(i=>i.Extension==null);
                if (command=="Label") index=row!=null && index>=0 ? index+1 : folder.Extension.FindLastIndex(i=>i.Extension==null);
                grid.SelectedIndex=Math.Max(0,Math.Min(grid.Items.Count-1,index));
                grid.ScrollIntoView(grid.SelectedItem);
            }
            return true;
        }

        private void ApplyStaged()
        {
            if (actions.ExtensionPending?.Invoke() != true) return;
            int index = grid.SelectedIndex;
            actions.ApplyExtension?.Invoke(Owner);
            if (InExtension && grid.Items.Count > 0)
            {
                grid.SelectedIndex = Math.Max(0, Math.Min(grid.Items.Count - 1, index));
                grid.ScrollIntoView(grid.SelectedItem);
            }
        }

        private bool Select(ItemCollection items)
        {
            foreach (TreeViewItem t in items)
            {
                if (t.Tag is int && (int)t.Tag == page) { t.IsSelected = true; return true; }
                if (Select(t.Items)) return true;
            }
            return false;
        }

        private void ShowRows(IList<int> keep = null)
        {
            keep = keep ?? Selected().Select(r => r.Offset).ToList();
            var rows = new List<SetupEditorRow>();
            if (model != null)
            {
                string q = search.Text.Trim();
                IEnumerable<ScreenItem> items;
                if (InExtension)
                {
                    pageTitle.Text=folder.Name+"  (extension, "+folder.Extension.Count+" items)";
                    items=folder.Extension;
                }
                else if (q.Length > 0)
                {
                    pageTitle.Text = "Search: " + q;
                    items = model.Items.Where(i => Matches(i, q)).OrderBy(i => i.Page == 0 ? int.MaxValue : i.Page).ThenBy(i => i.Row);
                }
                else
                {
                    pageTitle.Text = page == 0 ? "Hidden items (on no page)" : SetupText.FromBios(model.Title(page)) + "  (page " + page + (customPages.Contains(page) ? ", custom" : "") + ")";
                    items = model.Items.Where(i => i.Page == page).OrderBy(i => i.Row);
                }
                rows.AddRange(items.Select(Row));
            }
            FillToolbar();
            pendingBar.Visibility = InExtension && actions.ExtensionPending?.Invoke() == true ? Visibility.Visible : Visibility.Collapsed;
            helpKeys.Text=InExtension ? "Ctrl/Shift+click selects several settings. Keys as in the setup screen: F2 edit, F3 move to page, F4 defaults, F8 options shown, F9 status/type, Ins blank line, Ctrl+Ins label line, Ctrl+- sub-item mark, Ctrl+D depends on, Ctrl+Up/Down reorder, Del hide, Shift+Del remove. Enter opens the preview or subpage." : hostKeys;
            filling = true;
            columns.First.Header = InExtension ? "#" : "F000";
            columns.Page.Visibility = rows.Select(r => r.PageText).Distinct().Count() > 1 ? Visibility.Visible : Visibility.Collapsed;
            rows = Show(rows);
            var select = rows.Where(r => keep.Contains(r.Offset)).ToList();
            if (!select.SequenceEqual(grid.SelectedItems.OfType<SetupEditorRow>()))
            {
                grid.SelectedItems.Clear();
                foreach (var r in select) grid.SelectedItems.Add(r);
            }
            if (InExtension && grid.SelectedItems.Count==0 && rows.Count>0) grid.SelectedIndex=0;
            filling = false;
            ShowPanel();
        }

        private string shownRows;   // the page or search the rows of the table belong to

        /// <summary>
        /// Puts the rows in the table and returns the ones it holds. The same number of rows of the same page are written
        /// into those already there: only the cells that differ are drawn again, and the table stays where it is.
        /// </summary>
        private List<SetupEditorRow> Show(List<SetupEditorRow> rows)
        {
            string what = InExtension ? "extension " + folder.ExtensionPath : search.Text.Trim().Length > 0 ? "search " + search.Text.Trim() : "page " + page;
            var there = grid.ItemsSource as List<SetupEditorRow>;
            bool same = there != null && what == shownRows && there.Count == rows.Count && grid.Items.SortDescriptions.Count == 0;
            shownRows = what;
            if (!same) { grid.ItemsSource = rows; return rows; }
            for (int k = 0; k < rows.Count; k++)
            {
                there[k].Item = rows[k].Item;
                there[k].CopyCells(rows[k]);
            }
            return there;
        }

        private bool Matches(ScreenItem i, string q)
        {
            if (SetupText.FromBios(i.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            // from three letters on, while the words are typed; "boot" alone looks for labels only
            Func<string, bool> begins = text => q.Length >= 3 && text.StartsWith(q, StringComparison.OrdinalIgnoreCase);
            if (i.NeedsCtrlF1 && begins(SetupItemTable.NeedsCtrlF1)) return true;
            if (i.KeyToggles && (begins(SetupItemTable.NeedsKeys) || begins("Alt+F3"))) return true;
            if (i.HiddenAtBoot && begins(SetupItemTable.HiddenAtBoot)) return true;
            if (i.KeptVisible && (begins(SetupItemTable.KeptVisible) || begins("visible"))) return true;
            string h = q.TrimEnd('h', 'H');
            int v;
            if (int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out v))
                return q.EndsWith("h", StringComparison.OrdinalIgnoreCase) ? i.CmosIndex == v && !i.IsEntry : i.Offset == v;
            return false;
        }

        private ICollection<int> freeSlots;

        private SetupEditorRow Row(ScreenItem i)
        {
            if (InExtension) return ExtensionRow(i);
            var r = new SetupEditorRow { Item = i, First = i.Offset.ToString("X4"), PageText = i.Page == 0 ? "hidden" : i.Page.ToString() };
            r.Label = SetupText.FromBios(i.Name ?? "").TrimEnd();
            if (i.NameIsCode && r.Label.Trim().Length == 0) r.Label = "(field drawn by code)";
            if (i.Extension != null) r.Type = "Extension, " + Lines(i) + (i.ExtensionTabbed ? " tabs" : " items");
            else if (i.OpensPage) r.Type = "[Press Enter], page " + i.Target;
            else if (i.IsEntry) r.Type = string.IsNullOrWhiteSpace(i.Name) ? (freeSlots != null && freeSlots.Contains(i.Offset) ? "Free slot" : "Empty line") : (i.Flags & 4) != 0 ? SetupItemTable.LabelLine : "Action";
            else if (i.Options.Count > 0) r.Type = SetupItemTable.List(i.Options.Count);
            else r.Type = SetupItemTable.Number(i.Number(i.Min), i.Number(i.Max), i.HexInput);
            bool real = !i.IsEntry && UpperCmos.IsReal(i.CmosIndex), showOnly = !i.IsEntry && (i.Flags & 4) != 0;
            if (real) r.Cmos = SetupItemTable.Cmos(i.CmosIndex, i.Mask);
            else if (!i.IsEntry) r.Cmos = string.Format("{0:X2}h virtual", i.CmosIndex);
            if (real && i.Mask != 0)
            {
                int fm = i.FailSafeMask != 0 ? i.FailSafeMask : i.Mask;
                int fs = (i.FailSafe & fm) >> Shift(fm), op = (i.Optimized & i.Mask) >> i.Shift;
                r.Defaults = SetupItemTable.Defaults(Short(i, op), Short(i, fs));
            }
            r.Status = SetupItemTable.Status((i.Flags & 8) != 0, showOnly, i.HiddenAtBoot, i.NeedsCtrlF1, i.NeedsKeys);
            if (!i.IsEntry)
            {
                if (writes == null)
                {
                    try { writes = actions.Writes?.Invoke(); } catch (Exception) { }
                    if (writes == null) writes = (index, mask) => null;
                }
                var w = real && i.Mask != 0 ? writes(i.CmosIndex, i.Mask) : null;
                bool custom = settings.Contains(i.Offset);
                if (w != null && (custom || w.Item1 > 0)) r.Writes = w.Item1;
                // the BIOS's own code handles stock items; a show-only one just displays something
                r.AppliedBy = w?.Item2 ?? (custom ? w == null ? null : SetupItemTable.CmosOnly : showOnly ? null : "BIOS");
            }
            r.Gap = i.GapBefore;
            var links = model.ParentLinks(i);
            if (links.Count > 0) r.DependsOn = string.Join("; ", links.Select(model.RuleText));
            r.Marks = SetupItemTable.Marks(i.Name != null && i.Name.StartsWith("Ä"), i.GapBefore,
                model.Links.Where(k => k.Parent == i.Offset).Sum(k => k.Children.Count), model.InlineValues.ContainsKey(i.Offset), i.Hidden.Count(h => h), i.KeptVisible, i.KeyToggles && !i.Invisible && i.Page != 0);
            return r;
        }

        /// <summary>A row of an extension page, filled from the same set and by the same code as the Manage set dialog.</summary>
        private SetupEditorRow ExtensionRow(ScreenItem i)
        {
            var r = new SetupEditorRow { Item = i, First = folder.Extension.IndexOf(i) + 1 };
            if (i.Extension != null) return SetupItemTable.FillLink(r, i.Name, folder.ExtensionPath, i.IsExtensionTab, Lines(i));
            if (!IsLine(i))
            {
                r.Label = i.Name;
                r.Type = "Empty page";
                r.PageText = folder.ExtensionPath == "" ? "Root" : folder.ExtensionPath;
                return r;
            }
            var launcher = model.Items.First(e => e.Extension != null);
            if (shown == null)
            {
                try { shown = actions.ShownExtension?.Invoke(launcher); bootSteps = actions.BootSteps?.Invoke(); }
                catch (Exception) { shown = null; }
                // unknown writes: show the rest and leave Applied by empty
                if (shown == null) { bootSteps = null; shown = TweakSet.ReadExtensionRows(launcher); }
            }
            var x = shown.Settings.Where(s => s.ExtensionPage == folder.ExtensionPath).ElementAt(folder.Extension.Where(IsLine).ToList().IndexOf(i));
            return SetupItemTable.Fill(r, shown, x, bootSteps);
        }

        /// <summary>Lines on an extension page, without the placeholder of an empty one.</summary>
        private static int Lines(ScreenItem page) => page.Extension.Count(x => !x.Placeholder || x.ExtensionLabelLine);

        private static bool IsLine(ScreenItem i) => i.Extension==null && (!i.Placeholder || i.ExtensionLabelLine);

        private static string Short(ScreenItem i, int v)
        {
            if (i.Options.Count > 0 && v >= i.Min && v - i.Min < i.Options.Count) return SetupText.FromBios(i.Options[v - i.Min]).Trim();
            return v.ToString();
        }

        private static int Shift(int m) { int s = 0; while (s < 16 && ((m >> s) & 1) == 0) s++; return s; }

        private List<SetupEditorRow> Selected() { return grid.SelectedItems.OfType<SetupEditorRow>().ToList(); }
        private List<int> SelectedOffsets() { return Selected().Select(r => r.Offset).ToList(); }

        #endregion

        #region Panel

        private void ShowPanel()
        {
            panel.Children.Clear();
            var sel = Selected();
            if (model == null) { panel.Children.Add(Text("Load a BIOS to see its setup items.", "Hint")); return; }
            if (sel.Count == 0)
            {
                panel.Children.Add(Text("Select an item to edit it, or several to change them together.", "Hint"));
                return;
            }
            if (InExtension) { ShowExtensionPanel(sel); return; }
            if (sel.Count > 1) { ShowMany(sel); return; }
            var it = sel[0].Item;
            if (it.Extension != null)
            {
                panel.Children.Add(Caption(it.Name + " • Setup extension"));
                if (actions.OpenScreen != null)
                    panel.Children.Add(Btn("Preview extension", () => { actions.OpenScreen(it.Page,it.Offset); return true; }, true));
                panel.Children.Add(Btn("Open extension page",()=>SelectFolder(tree.Items,it.ExtensionPath),false));
                panel.Children.Add(Btn("Remove extension page...",()=>actions.ExtensionAction?.Invoke(Owner,it,null,"RemovePage")==true,false));
                if (actions.Item.Reorder != null && it.Page != 0)
                {
                    // the entry moves like any [Press Enter] line: Ctrl+Up/Down on its page, F3 to another page
                    var moves = new WrapPanel();
                    moves.Children.Add(Btn("Move up", () => MoveRows(-1), false));
                    moves.Children.Add(Btn("Move down", () => MoveRows(1), false));
                    if (actions.Item.Move != null) moves.Children.Add(Btn("Move to page...", () => Run(() => actions.Item.Move(it.Offset, Owner)), false));
                    panel.Children.Add(moves);
                }
                foreach (var row in it.Extension)
                    panel.Children.Add(Text(row.Placeholder ? "Empty page" : row.IsExtensionTab ? row.Name+"    (tab)" : row.Extension!=null ? row.Name+"    [Press Enter]" :
                        string.Format("{0}    {1:X2}h / {2:X2}h", row.Name, row.CmosIndex, row.Mask), "Hint"));
                return;
            }
            panel.Children.Add(new TextBlock { Text = sel[0].Label.Trim().Length > 0 ? SetupText.FromBios(it.Name).Trim() : sel[0].Type, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(Text(string.Format("F000:{0:X4}, {1}, page {2}, row key {3}, flags {4:X4}h", it.Offset, sel[0].Type, it.Page == 0 ? "hidden" : it.Page.ToString(), it.Row, it.Flags), "Hint"));
            foreach (var k in model.ParentLinks(it)) panel.Children.Add(Text("Depends on: " + model.LinkText(k) + (it.Disabled ? " (greyed now)" : ""), "Hint"));

            if (actions.KeepVisible != null && (it.HiddenAtBoot || it.KeptVisible))
            {
                panel.Children.Add(Check("Keep visible on the board", it.KeptVisible, on => actions.KeepVisible(new[] { it.Offset }, on)));
                panel.Children.Add(Text(it.HiddenAtBoot ? "The BIOS hides this item at every start, although it looks normal here. Ticked, it stays visible." +
                    " The BIOS may then use the value saved in CMOS instead of the fail-safe default." :
                    "The BIOS of this board hides this item at every start. It was taken off that list. Clear the box to put it back.", "Hint"));
            }

            if (actions.StatusMany != null && it.NeedsCtrlF1 && !it.Invisible)
            {
                panel.Children.Add(Check("Show only after Ctrl+F1", true, on => actions.StatusMany(new List<int> { it.Offset }, TweaksMenu.ItemStatus.Normal)));
                panel.Children.Add(Text("This BIOS shows the item only after Ctrl+F1 on the main menu" + (model.Tabbed ? ", and a setup with tabs has none, so it never shows" : "") +
                    ". Clear the box to always show it.", "Hint"));
            }

            if (it.KeyToggles && it.Page != 0)
            {
                if (it.NeedsKeys && actions.StatusMany != null)
                    panel.Children.Add(Check("Show only after " + SetupItemTable.NeedsKeys, true, on => actions.StatusMany(new List<int> { it.Offset }, TweaksMenu.ItemStatus.Normal)));
                panel.Children.Add(Text(it.NeedsKeys ? "This BIOS shows the item after Shift+F2 and then Alt+F3, on any setup page, until the next start. Clear the box to always show it." :
                    "Shift+F2 and then Alt+F3 in setup hide this item until the next start, because those keys turn the hidden mark around. Pressing them again shows it.", "Hint"));
            }

            // label and help
            if (!it.NameIsCode && actions.SaveText != null)
            {
                panel.Children.Add(Caption("Label"));
                var name = new TextBox { Text = SetupText.FromBios(it.Name ?? "").TrimStart('─', '-', ' ').TrimEnd(), MaxLength = 50 };
                panel.Children.Add(name);
                panel.Children.Add(Caption("Help"));
                var help = new TextBox { Text = (it.Help ?? "").Replace("\n", Environment.NewLine), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                panel.Children.Add(help);
                if (it.UnreadableHelp) panel.Children.Add(Text("Original help cannot be displayed. Leave blank to preserve it.", "Hint"));
                var save = Btn("Save label and help", () => Run(() => actions.SaveText(it.Offset, name.Text, help.Text.Replace("\r", ""))), true);
                panel.Children.Add(save);
            }

            // defaults
            if (!it.IsEntry && it.Mask != 0 && UpperCmos.IsReal(it.CmosIndex) && actions.SaveDefaults != null)
            {
                var values = model.Choices(it);
                if (values.Count > 0 && values.Count <= 512)
                {
                    int fm = it.FailSafeMask != 0 ? it.FailSafeMask : it.Mask;
                    var opt = Combo(it, values, (it.Optimized & it.Mask) >> it.Shift);
                    var fs = Combo(it, values, (it.FailSafe & fm) >> Shift(fm));
                    panel.Children.Add(Caption("Optimized default"));
                    panel.Children.Add(opt);
                    panel.Children.Add(Caption("Fail-safe default"));
                    panel.Children.Add(fs);
                    panel.Children.Add(Btn("Save defaults", () =>
                    {
                        if (opt.SelectedValue == null || fs.SelectedValue == null) return false;
                        return Run(() => actions.SaveDefaults(it.Offset, (int)opt.SelectedValue, (int)fs.SelectedValue));
                    }, false));
                }
            }

            // marks
            panel.Children.Add(Caption("Look"));
            if (!it.NameIsCode && actions.SubItemMany != null)
                panel.Children.Add(Check("Sub-item mark (─ in front of the label)", it.Name != null && it.Name.StartsWith("Ä"), on => actions.SubItemMany(new[] { it.Offset }, on)));
            if (actions.BlankLineMany != null)
                panel.Children.Add(Check("Blank line above", it.GapBefore, on => actions.BlankLineMany(new[] { it.Offset }, on)));
            if (actions.StatusMany != null)
            {
                var status = new ComboBox { Margin = new Thickness(0, 4, 0, 0) };
                status.Items.Add("Normal (shown, can be changed)");
                status.Items.Add("Show-only (shown, greyed)");
                status.Items.Add("Hidden (flag 0008h)");
                status.SelectedIndex = (it.Flags & 8) != 0 ? 2 : (it.Flags & 4) != 0 ? 1 : 0;
                int was = status.SelectedIndex;
                status.SelectionChanged += (s, e) =>
                {
                    if (status.SelectedIndex == was) return;
                    if (!Run(() => actions.StatusMany(new[] { it.Offset }, (TweaksMenu.ItemStatus)status.SelectedIndex))) status.SelectedIndex = was;
                };
                panel.Children.Add(status);
            }

            // more
            panel.Children.Add(Caption("More"));
            var wrap = new WrapPanel();
            foreach (var a in SingleActions(it)) wrap.Children.Add(Btn(a.Item1, a.Item2, false));
            panel.Children.Add(wrap);
        }

        /// <summary>The panel for extension rows: the same parts as for stock items (texts, look, status, actions).</summary>
        private void ShowExtensionPanel(List<SetupEditorRow> sel)
        {
            if (sel.Count>1)
            {
                if (sel.Any(r=>!IsLine(r.Item)))
                { panel.Children.Add(Text("Select settings and label lines only to change them together. Edit page links individually.","Hint")); return; }
                panel.Children.Add(new TextBlock { Text=sel.Count+" items selected", FontSize=15, FontWeight=FontWeights.SemiBold });
                panel.Children.Add(Text(string.Join(", ",sel.Take(8).Select(r=>r.Item.Name.Trim()))+(sel.Count>8 ? ", ..." : ""),"Hint"));
                panel.Children.Add(Caption("Change them all"));
                var many=new WrapPanel();
                foreach (var a in ExtensionCommands(sel[0].Item)) many.Children.Add(Btn(a.Item1,a.Item3,false));
                panel.Children.Add(many);
                return;
            }
            var it=sel[0].Item;
            bool field=!it.Placeholder && it.Extension==null;
            panel.Children.Add(new TextBlock { Text=it.Name.Trim().Length>0 ? it.Name.Trim() : sel[0].Type, FontSize=15, FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap });
            panel.Children.Add(Text("Extension page '"+folder.Name.Trim()+"', "+sel[0].Type+(field ? string.Format(", CMOS {0:X2}h / {1:X2}h",it.CmosIndex,it.Mask) : ""),"Hint"));
            if (it.ExtensionParent!=null)
                panel.Children.Add(Text("Depends on: "+sel[0].DependsOn,"Hint"));
            if (IsLine(it) && actions.ExtensionText!=null)
            {
                panel.Children.Add(Caption("Label"));
                var name=new TextBox { Text=it.Name.Trim(), MaxLength=41 };
                panel.Children.Add(name);
                panel.Children.Add(Caption("Help"));
                var help=new TextBox { Text=(it.Help ?? "").Replace("\n",Environment.NewLine), AcceptsReturn=true, TextWrapping=TextWrapping.Wrap, MinHeight=70, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
                panel.Children.Add(help);
                panel.Children.Add(Btn("Save label and help",()=>Run(()=>actions.ExtensionText(Owner,folder,it,name.Text,help.Text.Replace("\r",""))),true));
            }
            if (field)
            {
                panel.Children.Add(Caption(it.ExtensionNumber ? "Typed number" : "Options"));
                panel.Children.Add(Text(it.ExtensionNumber ? (it.HexInput ? "Hex input from 00 to " : "Decimal input from 0 to ")+it.Number(it.Max) :
                    string.Join("   /   ",it.Options.Select((o,k)=>k<it.Hidden.Count && it.Hidden[k] ? "("+o+")" : o)),"Hint"));
                if (it.ExtensionOptimized.HasValue || it.ExtensionFailSafe.HasValue)
                    panel.Children.Add(Text("Defaults: optimized "+(it.ExtensionOptimized.HasValue ? Short(it,it.ExtensionOptimized.Value) : "none")+
                        ", fail-safe "+(it.ExtensionFailSafe.HasValue ? Short(it,it.ExtensionFailSafe.Value) : "none"),"Hint"));
            }
            if (IsLine(it))
            {
                panel.Children.Add(Caption("Look"));
                panel.Children.Add(Check("Sub-item mark (─ in front of the label)",it.ExtensionSubItem,on=>ExtensionCommand(on ? "IndentOn" : "IndentOff")));
                panel.Children.Add(Check("Blank line above",it.ExtensionGap,on=>ExtensionCommand(on ? "GapOn" : "GapOff")));
                var status=new ComboBox { Margin=new Thickness(0,4,0,0) };
                status.Items.Add("Normal (shown"+(field ? ", can be changed)" : ")"));
                status.Items.Add(field ? "Show-only (shown, greyed)" : "Show-only (label lines always are)");
                status.Items.Add("Hidden (not shown, value kept)");
                status.SelectedIndex=it.Invisible ? 2 : field && (it.Flags&4)!=0 ? 1 : 0;
                int was=status.SelectedIndex;
                status.SelectionChanged+=(s,e)=>{
                    if (status.SelectedIndex==was) return;
                    if (!ExtensionCommand(new[]{"StatusNormal","StatusShowOnly","StatusHidden"}[status.SelectedIndex])) status.SelectedIndex=was;
                };
                panel.Children.Add(status);
            }
            if (it.Extension!=null)
            {
                panel.Children.Add(Text(it.Extension.Count+" rows on this "+(it.IsExtensionTab ? "tab" : "page"),"Hint"));
            }
            panel.Children.Add(Caption("More"));
            var wrap=new WrapPanel();
            foreach (var a in ExtensionCommands(it)) wrap.Children.Add(Btn(a.Item1,a.Item3,false));
            panel.Children.Add(wrap);
        }

        private void ShowMany(List<SetupEditorRow> sel)
        {
            panel.Children.Add(new TextBlock { Text = sel.Count + " items selected", FontSize = 15, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(Text(string.Join(", ", sel.Take(8).Select(r => r.Label.Trim().Length > 0 ? r.Label.Trim() : "(empty " + r.First + ")")) + (sel.Count > 8 ? ", ..." : ""), "Hint"));
            panel.Children.Add(Caption("Change them all"));
            var wrap = new WrapPanel();
            foreach (var a in ManyActions(sel.Select(r => r.Offset).ToList())) wrap.Children.Add(Btn(a.Item1, a.Item2, false));
            panel.Children.Add(wrap);
        }

        private TextBlock Text(string s, string style)
        {
            var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            ApplyStyle(t, style);
            return t;
        }

        private TextBlock Caption(string s)
        {
            var t = new TextBlock { Text = s, Margin = new Thickness(0, 10, 0, 2) };
            ApplyStyle(t, "Caption");
            return t;
        }

        private TextBlock ToolbarNote(TextBlock t)
        {
            t.Margin = new Thickness(6, 0, 0, 0);
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        private Button Btn(string text, Func<bool> act, bool primary)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 6, 6, 0), HorizontalAlignment = HorizontalAlignment.Left };
            if (primary) ApplyStyle(b, "PrimaryButton");
            b.Click += (s, e) => act();
            return b;
        }

        private CheckBox Check(string text, bool on, Func<bool, bool> set)
        {
            var c = new CheckBox { Content = text, IsChecked = on, Margin = new Thickness(0, 4, 0, 0) };
            c.Click += (s, e) =>
            {
                bool want = c.IsChecked == true;
                if (!Run(() => set(want))) c.IsChecked = !want;
            };
            return c;
        }

        private ComboBox Combo(ScreenItem it, List<int> values, int sel)
        {
            var items = values.Select(v => new KeyValuePair<int, string>(v, Short(it, v))).ToList();
            return new ComboBox { ItemsSource = items, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = sel };
        }

        /// <summary>Runs an action that changes the image; the main window refreshes this view afterwards.</summary>
        private bool Run(Func<bool> act)
        {
            try { return act(); }
            catch (Exception ex) { Dialogs.Show(Owner, ex.Message, "Setup editor", MessageBoxButton.OK, MessageBoxImage.Error); return false; }
        }

        #endregion

        #region Actions

        private List<Tuple<string, Func<bool>>> SingleActions(ScreenItem it)
        {
            var a = actions.Item;
            var w = Owner;
            var list = new List<Tuple<string, Func<bool>>>();
            Action<string, Func<int, Window, bool>> add = (name, f) => { if (f != null) list.Add(Tuple.Create(name, (Func<bool>)(() => Run(() => f(it.Offset, Owner))))); };
            if (settings.Contains(it.Offset) && actions.EditSetting != null)
                list.Add(Tuple.Create("Edit setting (CMOS, options, register writes)...", (Func<bool>)(() => Run(() => actions.EditSetting(it.Offset)))));
            add("Texts and options...", a.EditText);
            if (it.Options.Count > 0) add("Options shown...", a.Options);
            add("Defaults...", a.Defaults);
            add("Status / type...", a.StatusType);
            if (!it.IsEntry) add("Depends on...", a.DependsOn);
            if (a.Reorder != null && it.Page != 0)
            {
                list.Add(Tuple.Create("Move up", (Func<bool>)(() => MoveRows(-1))));
                list.Add(Tuple.Create("Move down", (Func<bool>)(() => MoveRows(1))));
            }
            add("Move to page...", a.Move);
            if (actions.MoveToExtension != null && settings.Contains(it.Offset))
                list.Add(Tuple.Create("Move to extension...", (Func<bool>)(() => Run(() => actions.MoveToExtension(new[] { it.Offset })))));
            AddSaveSet(list, new List<int> { it.Offset });
            if (it.Page != 0) add("Hide", a.Hide);
            AddKeepVisible(list, new[] { it });
            add("Remove...", a.Remove);
            if (a.AddLabel != null && it.Page != 0 && !model.IsMenu(it.Page))
                list.Add(Tuple.Create("Add label line below...", (Func<bool>)(() => Run(() => a.AddLabel(it.Page, it.Offset, Owner)))));
            if (actions.OpenScreen != null && it.Page != 0)
                list.Add(Tuple.Create("Show in setup screen", (Func<bool>)(() => { actions.OpenScreen(it.Page, it.Offset); return true; })));
            return list;
        }

        /// <summary>Save as set, when the records of one page have a setting among them (the user's label lines go with it, stock items cannot).</summary>
        private void AddSaveSet(List<Tuple<string, Func<bool>>> list, List<int> offs)
        {
            if (actions.SaveSet != null && offs.Any(settings.Contains) && SamePage(offs))
                list.Add(Tuple.Create("Save as set...", (Func<bool>)(() => Run(() => actions.SaveSet(offs)))));
        }

        /// <summary>For items the BIOS hides at every start: keep them visible, or put those back that are.</summary>
        private void AddKeepVisible(List<Tuple<string, Func<bool>>> list, IList<ScreenItem> items)
        {
            var key = items.Where(i => i.NeedsCtrlF1 && !i.Invisible).Select(i => i.Offset).ToList();
            if (actions.StatusMany != null && key.Count > 0)
                list.Add(Tuple.Create("Show without Ctrl+F1", (Func<bool>)(() => Run(() => actions.StatusMany(key, TweaksMenu.ItemStatus.Normal)))));
            var keys = items.Where(i => i.NeedsKeys).Select(i => i.Offset).ToList();
            if (actions.StatusMany != null && keys.Count > 0)
                list.Add(Tuple.Create("Show without " + SetupItemTable.NeedsKeys, (Func<bool>)(() => Run(() => actions.StatusMany(keys, TweaksMenu.ItemStatus.Normal)))));
            if (actions.KeepVisible == null) return;
            var hidden = items.Where(i => i.HiddenAtBoot).Select(i => i.Offset).ToList();
            var kept = items.Where(i => i.KeptVisible).Select(i => i.Offset).ToList();
            if (hidden.Count > 0) list.Add(Tuple.Create("Keep visible on the board", (Func<bool>)(() => Run(() => actions.KeepVisible(hidden, true)))));
            if (kept.Count > 0) list.Add(Tuple.Create("Hide at boot again", (Func<bool>)(() => Run(() => actions.KeepVisible(kept, false)))));
        }

        private List<Tuple<string, Func<bool>>> ManyActions(List<int> offs)
        {
            var list = new List<Tuple<string, Func<bool>>>();
            if (actions.Item.Reorder != null && SamePage(offs))
            {
                list.Add(Tuple.Create("Move up", (Func<bool>)(() => MoveRows(-1))));
                list.Add(Tuple.Create("Move down", (Func<bool>)(() => MoveRows(1))));
            }
            if (actions.Item.MoveMany != null) list.Add(Tuple.Create("Move to page...", (Func<bool>)(() => Run(() => actions.Item.MoveMany(offs, Owner)))));
            if (actions.MoveToExtension != null && SamePage(offs))
                list.Add(Tuple.Create("Move to extension...", (Func<bool>)(() => Run(() => actions.MoveToExtension(offs)))));
            AddSaveSet(list, offs);
            if (actions.HideMany != null) list.Add(Tuple.Create("Hide", (Func<bool>)(() => Run(() => actions.HideMany(offs)))));
            AddKeepVisible(list, model.Items.Where(i => offs.Contains(i.Offset)).ToList());
            if (actions.RemoveMany != null) list.Add(Tuple.Create("Remove...", (Func<bool>)(() => Run(() => actions.RemoveMany(offs)))));
            if (actions.Item.DependsOnMany != null && SamePage(offs)) list.Add(Tuple.Create("Depends on...", (Func<bool>)(() => Run(() => actions.Item.DependsOnMany(offs, Owner)))));
            if (actions.SubItemMany != null)
            {
                list.Add(Tuple.Create("Sub-item mark on", (Func<bool>)(() => Run(() => actions.SubItemMany(offs, true)))));
                list.Add(Tuple.Create("Sub-item mark off", (Func<bool>)(() => Run(() => actions.SubItemMany(offs, false)))));
            }
            if (actions.BlankLineMany != null)
            {
                list.Add(Tuple.Create("Blank line above on", (Func<bool>)(() => Run(() => actions.BlankLineMany(offs, true)))));
                list.Add(Tuple.Create("Blank line above off", (Func<bool>)(() => Run(() => actions.BlankLineMany(offs, false)))));
            }
            if (actions.StatusMany != null)
            {
                list.Add(Tuple.Create("Status: normal", (Func<bool>)(() => Run(() => actions.StatusMany(offs, TweaksMenu.ItemStatus.Normal)))));
                list.Add(Tuple.Create("Status: show-only", (Func<bool>)(() => Run(() => actions.StatusMany(offs, TweaksMenu.ItemStatus.ShowOnly)))));
            }
            return list;
        }

        /// <summary>Shortcut shown next to each action (same keys as the setup screen window).</summary>
        private static readonly Dictionary<string, string> Gestures = new Dictionary<string, string>
        {
            { "Texts and options...", "F2" }, { "Defaults...", "F4" }, { "Options shown...", "F8" }, { "Status / type...", "F9" },
            { "Depends on...", "Ctrl+D" }, { "Move up", "Ctrl+Up" }, { "Move down", "Ctrl+Down" }, { "Move to page...", "F3" },
            { "Hide", "Del" }, { "Remove...", "Shift+Del" }, { "Add label line below...", "Ctrl+Ins" },
            { "Sub-item mark", "Ctrl+-" }, { "Remove sub-item mark", "Ctrl+-" }, { "Sub-item mark on", "Ctrl+-" },
            { "Blank line above", "Ins" }, { "Remove blank line above", "Ins" }, { "Blank line above on", "Ins" },
            { "Show in setup screen", "Enter" },
        };

        /// <summary>What can be done with the selected extension rows: label, key, action (the same keys as stock items).</summary>
        private IEnumerable<Tuple<string,string,Func<bool>>> ExtensionCommands(ScreenItem row)
        {
            var sel=Selected().Select(r=>r.Item).ToList();
            bool many=sel.Count>1;
            if (many) row=sel.OrderBy(i=>folder.Extension.IndexOf(i)).First();
            bool field=!row.Placeholder && row.Extension==null;
            bool allHidden=(many ? sel : new List<ScreenItem>{row}).All(i=>i.Invisible);
            string[] cmds;
            if (many) cmds=sel.All(i=>!i.Placeholder) ? new[]{"DependsOn","Up","Down","Move","SaveSet","Hide","StatusShowOnly","Remove","IndentOn","IndentOff","GapOn","GapOff"} :
                new[]{"Up","Down","Move","SaveSet","Hide","Remove","IndentOn","IndentOff","GapOn","GapOff"};
            else if (row.Placeholder && !row.ExtensionLabelLine) cmds=new[]{"Add","AddSet","Label","Subpage","Preview"};
            else if (row.Extension!=null) cmds=new[]{"Edit","Rename","Remove","Preview"};
            else if (row.Placeholder) cmds=new[]{"Edit","Status","Up","Down","Move","Hide","Remove","Label","Preview"};
            else cmds=row.ExtensionNumber ? new[]{"Edit","Defaults","Status","DependsOn","Up","Down","Move","SaveSet","Hide","Remove","Label","Preview"} :
                new[]{"Edit","Options","Defaults","Status","DependsOn","Up","Down","Move","SaveSet","Hide","Remove","Label","Preview"};
            foreach (string cmd in cmds)
            {
                string label, key;
                switch (cmd)
                {
                    case "Rename": label=row.IsExtensionTab ? "Rename tab..." : "Edit [Press Enter]..."; key=""; break;
                    case "Add": label="Add setting..."; key=""; break;
                    case "Subpage": label="Add [Press Enter]..."; key=""; break;
                    case "AddSet": label="Add set to page..."; key=""; break;
                    case "Edit": label=row.Extension!=null ? (row.IsExtensionTab ? "Open tab" : "Open subpage") : row.Placeholder ? "Edit label line..." : "Edit setting (texts, options, CMOS, register writes)...";
                        key=row.Extension!=null ? "Enter" : "F2"; break;
                    case "Options": label="Options shown..."; key="F8"; break;
                    case "Defaults": label="Defaults..."; key="F4"; break;
                    case "Status": label="Status / type..."; key="F9"; break;
                    case "DependsOn": label="Depends on..."; key="Ctrl+D"; break;
                    case "Up": label="Move up"; key="Ctrl+Up"; break;
                    case "Down": label="Move down"; key="Ctrl+Down"; break;
                    case "Move": label="Move to page..."; key="F3"; break;
                    case "SaveSet": label="Save as set..."; key=""; break;
                    case "Hide": label=allHidden ? "Unhide" : "Hide"; key="Del"; break;
                    case "StatusShowOnly": label="Status: show-only"; key=""; break;
                    case "Remove": label="Remove..."; key="Shift+Del"; break;
                    case "Label": label=row.Placeholder && !row.ExtensionLabelLine ? "Add label line..." : "Add label line below..."; key="Ctrl+Ins"; break;
                    case "IndentOn": label="Sub-item mark on"; key="Ctrl+-"; break;
                    case "IndentOff": label="Sub-item mark off"; key=""; break;
                    case "GapOn": label="Blank line above on"; key="Ins"; break;
                    case "GapOff": label="Blank line above off"; key=""; break;
                    case "Preview": label="Show in setup screen"; key="Enter"; break;
                    default: label=cmd; key=""; break;
                }
                string c=cmd;
                yield return Tuple.Create(label,key,(Func<bool>)(()=>ExtensionCommand(c)));
            }
            if (!many && IsLine(row))
            {
                yield return Tuple.Create((row.ExtensionGap ? "Remove" : "Add")+" blank line above","Ins",(Func<bool>)(()=>ExtensionCommand("Gap")));
                yield return Tuple.Create((row.ExtensionSubItem ? "Remove" : "Add")+" sub-item mark","Ctrl+-",(Func<bool>)(()=>ExtensionCommand("Indent")));
            }
        }

        private bool FillMenu(ContextMenu menu)
        {
            menu.Items.Clear();
            var sel = Selected();
            if (sel.Count == 0 || model == null) return false;
            if (InExtension)
            {
                if (sel.Count>1 && sel.Any(r=>!IsLine(r.Item))) return false;
                foreach (var action in ExtensionCommands(sel[0].Item))
                {
                    var mi=new MenuItem{Header=action.Item1, InputGestureText=action.Item2};
                    mi.Click+=(s,e)=>action.Item3();
                    menu.Items.Add(mi);
                }
                return true;
            }
            var acts = sel.Count == 1 ? SingleActions(sel[0].Item) : ManyActions(sel.Select(r => r.Offset).ToList());
            if (sel.Count == 1)
            {
                var it = sel[0].Item;
                // quick toggles first
                if (!it.NameIsCode && actions.SubItemMany != null)
                {
                    bool on = it.Name != null && it.Name.StartsWith("Ä");
                    acts.Insert(0, Tuple.Create(on ? "Remove sub-item mark" : "Sub-item mark", (Func<bool>)(() => Run(() => actions.SubItemMany(new[] { it.Offset }, !on)))));
                }
                if (actions.BlankLineMany != null)
                    acts.Insert(1 <= acts.Count ? 1 : 0, Tuple.Create(it.GapBefore ? "Remove blank line above" : "Blank line above", (Func<bool>)(() => Run(() => actions.BlankLineMany(new[] { it.Offset }, !it.GapBefore)))));
            }
            else menu.Items.Add(new MenuItem { Header = sel.Count + " items", IsEnabled = false });
            foreach (var a in acts)
            {
                var act = a.Item2;
                string gesture;
                var mi = new MenuItem { Header = a.Item1 };
                if (Gestures.TryGetValue(a.Item1, out gesture)) mi.InputGestureText = gesture;
                mi.Click += (s, e) => act();
                menu.Items.Add(mi);
            }
            return menu.Items.Count > 0;
        }

        private bool SamePage(IList<int> offs)
        {
            var pages = offs.Select(o => model.Items.First(i => i.Offset == o).Page).Distinct().ToList();
            return pages.Count == 1 && pages[0] != 0;
        }

        /// <summary>Moves the selected lines of one page up or down by one line, as a block.</summary>
        private bool MoveRows(int dir)
        {
            var offs = SelectedOffsets();
            if (offs.Count == 0 || actions.Item.Reorder == null || !SamePage(offs)) return false;
            int p = model.Items.First(i => i.Offset == offs[0]).Page;
            var order = model.Items.Where(i => i.Page == p).OrderBy(i => i.Row).Select(i => i.Offset).ToList();
            var sel = new HashSet<int>(offs);
            if (dir < 0)
            {
                for (int k = 1; k < order.Count; k++)
                    if (sel.Contains(order[k]) && !sel.Contains(order[k - 1])) { int t = order[k]; order[k] = order[k - 1]; order[k - 1] = t; }
            }
            else
            {
                for (int k = order.Count - 2; k >= 0; k--)
                    if (sel.Contains(order[k]) && !sel.Contains(order[k + 1])) { int t = order[k]; order[k] = order[k + 1]; order[k + 1] = t; }
            }
            return Run(() => actions.Item.Reorder(p, order, Owner));
        }

        /// <summary>What can be done with a page (tree right-click and the toolbar's page menu).</summary>
        private List<Tuple<string, Func<bool>>> PageActions(int p)
        {
            var list = new List<Tuple<string, Func<bool>>>();
            if (model == null || p < 0) return list;
            if (InExtension)
            {
                if (model.Items.Any(i=>i.ExtensionTabbed))
                    list.Add(Tuple.Create("Add extension tab...",(Func<bool>)(()=>ExtensionCommand("AddTab"))));
                // the same page actions as a stock page, in the same order
                bool top = string.IsNullOrEmpty(folder.ExtensionPath);
                foreach (var cmd in (folder.ExtensionTabbed ? new[]{"Manage","Preview","RemovePage"} :
                    new[]{"Add","AddSet","Label","Subpage","Current","ExportPage","Manage","RemovePage","Preview"}).Concat(top ? new[]{"Export"} : new string[0]))
                    list.Add(Tuple.Create(cmd=="Add" ? "Add setting..." : cmd=="Subpage" ? "Add page here ([Press Enter] entry on this page)..." :
                        cmd=="AddSet" ? "Add set to page..." : cmd=="RemovePage" ? "Remove page..." : cmd=="Label" ? "Add label line..." :
                        cmd=="ExportPage" ? "Export page's settings as set..." : cmd=="Export" ? "Export whole extension..." :
                        cmd=="Current" ? "Current values..." : cmd=="Manage" ? "Manage set..." : "Show in setup screen",(Func<bool>)(()=>ExtensionCommand(cmd))));
                return list;
            }
            bool custom = customPages.Contains(p);
            bool room = actions.HasRoom != null && actions.HasRoom();
            bool slotsOnly = actions.SlotsOnly?.Invoke() == true;
            bool canAddRange = actions.CanAddRange?.Invoke() == true;
            bool holds = actions.CanHoldSettings != null && actions.CanHoldSettings(p);
            Action<string, bool, Func<bool>> add = (name, ok, f) => { if (ok) list.Add(Tuple.Create(name, (Func<bool>)(() => Run(f)))); };
            add("Add setting...", holds && actions.AddSetting != null, () => actions.AddSetting(p));
            add("Add set to page...", holds && actions.AddSetToPage != null, () => actions.AddSetToPage(p));
            var installed = model.Items.FirstOrDefault(i => i.Extension != null);
            add("Setup extension...", installed == null && p > 0 && actions.ExtensionLab != null, () => actions.ExtensionLab(p));
            add("Insert extension from file...", installed == null && p > 0 && actions.InsertExtension != null, () => actions.InsertExtension(p));
            add("Preview extension...", installed != null && actions.OpenScreen != null, () => {
                actions.OpenScreen(installed.Page, installed.Offset);
                return true;
            });
            add("Add label line...", room && p != 0 && !model.IsMenu(p) && actions.Item.AddLabel != null, () => actions.Item.AddLabel(p, -1, Owner));
            add("Add page here ([Press Enter] entry on this page)...", !slotsOnly && p != 0 && actions.AddPageUnder != null, () => actions.AddPageUnder(p));
            add("Add setup tab...", model.StockTabs && room && actions.AddTab != null, actions.AddTab);
            add("Rename tab...", model.Tabs.Any(t => t.Page == p) && actions.RenameTab != null, () => actions.RenameTab(p));
            int place = model.Tabs.FindIndex(t => t.Page == p);
            add("Move tab left", place > 0 && actions.MoveTab != null, () => actions.MoveTab(p, -1));
            add("Move tab right", place >= 0 && place < model.Tabs.Count - 1 && actions.MoveTab != null, () => actions.MoveTab(p, 1));
            add("Current values...", !slotsOnly && holds && actions.CurrentValues != null, () => actions.CurrentValues(p));
            add("Export page's settings as set...", holds && actions.ExportPage != null, () => actions.ExportPage(p));
            add(model.Tabs.Any(t => t.Page == p) ? "Remove setup tab..." : "Remove page...", custom && actions.RemovePage != null, () => actions.RemovePage(p));
            add("Make room for new items...", !room && (!slotsOnly || canAddRange) && actions.MakeRoom != null, () => actions.MakeRoom());
            if (actions.OpenScreen != null && p != 0) list.Add(Tuple.Create("Show in setup screen", (Func<bool>)(() => { actions.OpenScreen(p, -1); return true; })));
            return list;
        }

        private void FillToolbar()
        {
            toolbar.Children.Clear();
            if (model == null) return;
            int p = search.Text.Trim().Length > 0 ? -1 : page;
            var acts = PageActions(p);
            foreach (var a in acts.Take(3)) { var b = Btn(a.Item1, a.Item2, false); b.Margin = new Thickness(0, 0, 6, 0); toolbar.Children.Add(b); }
            if (acts.Count > 3)
            {
                var more = new Button { Content = CommandUi.Content("Page", null, true), Margin = new Thickness(0, 0, 6, 0) };
                var menu = new ContextMenu();
                foreach (var a in acts.Skip(3))
                {
                    var act = a.Item2;
                    string gesture;
                var mi = new MenuItem { Header = a.Item1 };
                if (Gestures.TryGetValue(a.Item1, out gesture)) mi.InputGestureText = gesture;
                    mi.Click += (s, e) => act();
                    menu.Items.Add(mi);
                }
                more.ContextMenu = menu;
                more.Click += (s, e) => { menu.PlacementTarget = more; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true; };
                toolbar.Children.Add(more);
            }
            if (model.Items.Any(i => i.Extension != null)) return;
            if (actions.SlotsOnly?.Invoke() == true)
                toolbar.Children.Add(ToolbarNote(Text("Hidden slots can hold settings on existing pages, or a Setup extension (Page menu) with more." +
                    (actions.CanAddRange?.Invoke() == true ? " Make room (Page menu) adds more records." : ""), "Hint")));
            else if (actions.HasRoom != null && !actions.HasRoom())
                toolbar.Children.Add(ToolbarNote(Text("Make room first (Page menu or BIOS patches tab) to add settings, label lines and pages.", "Hint")));
        }

        private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // F10 (Award's Save & Exit): validate and apply the staged extension edits once
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (InExtension && key == Key.F10 && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; ApplyStaged(); return; }
            GridKeys(e);
            // the action reloads the grid (new rows): give the keyboard back to the selection so the next key works too
            if (e.Handled) Dispatcher.BeginInvoke(new Action(FocusSelection), System.Windows.Threading.DispatcherPriority.Input);
        }

        private void FocusSelection()
        {
            var first = grid.SelectedItems.Cast<object>().FirstOrDefault();
            if (first == null) { grid.Focus(); return; }
            grid.ScrollIntoView(first);
            grid.UpdateLayout();
            if (grid.Columns.Count > 0) grid.CurrentCell = new DataGridCellInfo(first, grid.Columns[0]);
            var row = grid.ItemContainerGenerator.ContainerFromItem(first) as DataGridRow;
            if (row == null) { grid.Focus(); return; }
            var cell = grid.Columns.Count > 0 ? grid.Columns[0].GetCellContent(row)?.Parent as DataGridCell : null;
            if (cell != null) cell.Focus(); else row.Focus();
        }

        private void GridKeys(KeyEventArgs e)
        {
            if (InExtension)
            {
                bool ctrl=Keyboard.Modifiers==ModifierKeys.Control;
                bool plain=Keyboard.Modifiers==ModifierKeys.None;
                // the setup screen's keys, as on stock items
                string cmd=plain && e.Key==Key.F2 ? "Edit" : plain && e.Key==Key.F4 ? "Defaults" : plain && e.Key==Key.F8 ? "Options" : plain && e.Key==Key.F9 ? "Status" :
                    plain && e.Key==Key.Enter ? (Selected().FirstOrDefault()?.Item.Extension!=null ? "Edit" : "Preview") : plain && e.Key==Key.F3 ? "Move" :
                    ctrl && e.Key==Key.Up ? "Up" : ctrl && e.Key==Key.Down ? "Down" :
                    plain && e.Key==Key.Insert ? "Gap" : ctrl && e.Key==Key.Insert ? "Label" : ctrl && (e.Key==Key.OemMinus || e.Key==Key.Subtract) ? "Indent" :
                    ctrl && e.Key==Key.D ? "DependsOn" :
                    e.Key==Key.Delete && plain ? "Hide" : e.Key==Key.Delete && Keyboard.Modifiers==ModifierKeys.Shift ? "Remove" : null;
                if (cmd!=null && grid.SelectedItems.Count>0) { e.Handled=true; ExtensionCommand(cmd); }
                return;
            }
            var offs = SelectedOffsets();
            if (offs.Count == 0) return;
            if ((e.Key == Key.Up || e.Key == Key.Down) && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; MoveRows(e.Key == Key.Up ? -1 : 1); return; }
            if (e.Key == Key.F3) { e.Handled = true; Run(() => offs.Count == 1 ? actions.Item.Move?.Invoke(offs[0], Owner) == true : actions.Item.MoveMany?.Invoke(offs, Owner) == true); }
            else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && actions.HideMany != null) { e.Handled = true; Run(() => actions.HideMany(offs)); }
            else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.Shift && actions.RemoveMany != null) { e.Handled = true; Run(() => actions.RemoveMany(offs)); }
            else if (e.Key == Key.F2 && offs.Count == 1 && actions.Item.EditText != null) { e.Handled = true; Run(() => actions.Item.EditText(offs[0], Owner)); }
            else HandleScreenKeys(e, offs);
        }

        /// <summary>The setup screen window's editing keys, on the selection (several items where the action allows it).</summary>
        private void HandleScreenKeys(KeyEventArgs e, List<int> offs)
        {
            var a = actions.Item;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            var first = Selected().Select(r => r.Item).FirstOrDefault();
            if (first == null) return;
            Func<Func<int, Window, bool>, bool> one = f => f != null && offs.Count == 1 && Run(() => f(offs[0], Owner));
            bool ctrl = (mods & ModifierKeys.Control) != 0;
            if (key == Key.Insert && ctrl)
            {
                if (a.AddLabel != null && offs.Count == 1 && first.Page != 0 && !model.IsMenu(first.Page)) Run(() => a.AddLabel(first.Page, first.Offset, Owner));
            }
            else if (key == Key.Insert && mods == ModifierKeys.None)
            {
                if (actions.BlankLineMany != null) Run(() => actions.BlankLineMany(offs, !first.GapBefore));
            }
            else if (ctrl && (key == Key.OemMinus || key == Key.Subtract))
            {
                if (actions.SubItemMany != null) Run(() => actions.SubItemMany(offs, !(first.Name != null && first.Name.StartsWith("\u00C4"))));
            }
            else if (ctrl && key == Key.D) { if (offs.Count == 1) one(a.DependsOn); else if (a.DependsOnMany != null) Run(() => a.DependsOnMany(offs, Owner)); }
            else if (key == Key.F4 && mods == ModifierKeys.None) one(a.Defaults);
            else if (key == Key.F8 && mods == ModifierKeys.None) one(a.Options);
            else if (key == Key.F9 && mods == ModifierKeys.None) one(a.StatusType);
            else if (key == Key.Enter && mods == ModifierKeys.None && actions.OpenScreen != null && offs.Count == 1 && first.Page != 0) actions.OpenScreen(first.Page, first.Offset);
            else return;
            e.Handled = true;
        }

        #endregion
    }
}
