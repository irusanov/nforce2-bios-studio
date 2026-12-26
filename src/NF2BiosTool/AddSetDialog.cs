using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// Add set to page: the settings of a set with a tick box each, what every one of them will do on the page, and how to
    /// add them (built in code, no XAML).
    /// </summary>
    public sealed class AddSetDialog : ThemedWindow
    {
        private sealed class Row : SetupItemCells, INotifyPropertyChanged
        {
            private bool ticked = true, active = true;
            private string result;

            public event PropertyChangedEventHandler PropertyChanged;
            /// <summary>The user changed the tick box.</summary>
            public Action<Row> Changed;

            public bool Ticked
            {
                get { return ticked; }
                set { if (ticked == value) return; Set(value); Changed?.Invoke(this); }
            }
            public string Result
            {
                get { return result; }
                set { if (result == value) return; result = value; Raise(nameof(Result)); }
            }
            /// <summary>Goes onto the page; the other rows are drawn muted.</summary>
            public bool Active
            {
                get { return active; }
                set { if (active == value) return; active = value; Raise(nameof(Active)); }
            }

            /// <summary>Changes the tick without reporting it.</summary>
            public void Set(bool value) { ticked = value; Raise(nameof(Ticked)); }
            private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private readonly SetPreview preview;
        private readonly List<Row> rows;
        private readonly DataGrid grid;
        private readonly ComboBox modes;
        private readonly TextBlock modeHint = Text("Hint"), summary = Text("Value"), detail = Text("Value");
        private readonly Button ok;
        private readonly string okText, tableNote;

        /// <summary>One entry per setting of the set.</summary>
        public bool[] Ticked => rows.Select(r => r.Ticked).ToArray();
        public AddSetMode Mode => (AddSetMode)Math.Max(0, modes.SelectedIndex);

        /// <summary>newPage: the page is made together with the settings; names the command (window title, button), and only Update matching applies. note: a line below the first one.</summary>
        public AddSetDialog(string page, string setName, SetPreview preview, Func<int, int, int, bool, string> appliedBy, string newPage = null, string note = null, string tableNote = "Needs the Setup profiles of the ROMSIP tab.")
        {
            this.tableNote = tableNote;
            this.preview = preview;
            okText = newPage;
            Title = newPage ?? "Add set to page";
            Width = Math.Min(1180, SystemParameters.WorkArea.Width);
            Height = Math.Min(720, SystemParameters.WorkArea.Height);
            MinWidth = 640;
            MinHeight = 420;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var root = new DockPanel { Margin = new Thickness(16) };
            void Dock(UIElement e, Dock side) { DockPanel.SetDock(e, side); root.Children.Add(e); }

            var intro = Text("Value");
            intro.Text = string.Format("Tick the settings of '{0}' to put on " + (newPage == null ? "page '{1}'." : "the new page '{1}'."), setName, page) +
                (note == null ? "" : Environment.NewLine + note);
            intro.Margin = new Thickness(0, 0, 0, 10);
            Dock(intro, System.Windows.Controls.Dock.Top);

            modes = new ComboBox { Width = 200, ItemsSource = new[] { "Add to the page", "Add new only", "Update matching", "Replace the page" },
                SelectedIndex = (int)(newPage == null ? AddSetMode.Add : AddSetMode.Merge) };
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var ticks = new StackPanel { Orientation = Orientation.Horizontal };
            ticks.Children.Add(TickButton("Select all", true));
            ticks.Children.Add(TickButton("Select none", false));
            DockPanel.SetDock(ticks, System.Windows.Controls.Dock.Right);
            bar.Children.Add(ticks);
            bar.Children.Add(modes);
            modeHint.Margin = new Thickness(12, 0, 12, 0);
            modeHint.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(modeHint);
            if (preview.PageEmpty || newPage != null)   // nothing to choose
            {
                modes.Visibility = Visibility.Collapsed;
                modeHint.Margin = new Thickness(0, 0, 12, 0);
            }
            Dock(bar, System.Windows.Controls.Dock.Top);

            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            ok = new Button { MinWidth = 110, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            ok.Click += (s, e) => DialogResult = true;
            buttons.Children.Add(ok);
            buttons.Children.Add(new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0) });
            DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
            footer.Children.Add(buttons);
            summary.VerticalAlignment = VerticalAlignment.Center;
            summary.Margin = new Thickness(0, 0, 12, 0);
            footer.Children.Add(summary);
            Dock(footer, System.Windows.Controls.Dock.Bottom);

            detail.Margin = new Thickness(0);
            var card = new Border
            {
                Height = 104, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(12, 8, 12, 8), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Child = new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            Dock(card, System.Windows.Controls.Dock.Bottom);

            var set = preview.Set;
            rows = set.Settings.Select((x, i) => SetupItemTable.Fill(new Row { First = i + 1, Changed = RowChanged }, set, x, appliedBy)).ToList();
            // the file's order is the page's order
            grid = new DataGrid
            {
                AutoGenerateColumns = false, IsReadOnly = true, CanUserSortColumns = false, CanUserReorderColumns = false, CanUserAddRows = false,
                CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow,
                HeadersVisibility = DataGridHeadersVisibility.Column,
            };
            var columns = SetupItemTable.AddColumns(grid);
            columns.Page.Visibility = set.Settings.Select(x => x.ExtensionPage).Distinct().Count() > 1 ? Visibility.Visible : Visibility.Collapsed;
            AddOwnColumns();
            grid.ItemsSource = rows;
            grid.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Space || grid.SelectedItems.Count == 0) return;
                e.Handled = true;
                var picked = grid.SelectedItems.Cast<Row>().ToList();
                Tick(picked, !picked.All(r => r.Ticked));
            };
            grid.SelectionChanged += (s, e) => ShowDetail();
            root.Children.Add(grid);
            Content = root;

            modes.SelectionChanged += (s, e) => Update();
            // an extension page takes each label once: start with what can be added
            if (newPage == null && preview.Plan(Ticked, Mode).Any(r => r.Action == SetPreview.Action.Clash)) modes.SelectedIndex = (int)AddSetMode.NewOnly;
            ShowDetail();
            Update();
        }

        private static TextBlock Text(string style)
        {
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(StyleProperty, style);
            return t;
        }

        private Button TickButton(string label, bool value)
        {
            var b = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0) };
            b.Click += (s, e) => { foreach (var r in rows) r.Set(value); Update(); };
            return b;
        }

        /// <summary>The tick box in front of the shared columns, the result behind the label.</summary>
        private void AddOwnColumns()
        {
            var box = new FrameworkElementFactory(typeof(CheckBox));
            box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                new Binding(nameof(Row.Ticked)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            box.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(Row.Label)));
            box.SetValue(FocusableProperty, false);   // Space ticks the selected rows
            box.SetValue(MarginProperty, new Thickness(0));
            box.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            box.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            grid.Columns.Insert(0, new DataGridTemplateColumn { Header = "Add", MinWidth = 56, Width = 56, CanUserResize = false, CellTemplate = new DataTemplate { VisualTree = box } });

            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(Row.Result))));
            grid.Columns.Insert(3, new DataGridTextColumn { Header = "On the page", Binding = new Binding(nameof(Row.Result)), ElementStyle = style, MinWidth = 210, Width = 210 });
            grid.FrozenColumnCount = 3;

            var rowStyle = new Style(typeof(DataGridRow), grid.RowStyle);
            var muted = new DataTrigger { Binding = new Binding(nameof(Row.Active)), Value = false };
            muted.Setters.Add(new Setter(OpacityProperty, 0.7));
            rowStyle.Triggers.Add(muted);
            grid.RowStyle = rowStyle;
        }

        private void RowChanged(Row row) => Tick(new[] { row }, row.Ticked);

        private void Tick(IList<Row> changed, bool value)
        {
            foreach (var r in changed) r.Set(value);
            if (value) foreach (var r in changed) TickParents(rows.IndexOf(r));
            Update();
        }

        /// <summary>A ticked sub-item brings its parent along, unless the page already has that parent.</summary>
        private void TickParents(int index)
        {
            var seen = new HashSet<int>();
            while (seen.Add(index))
            {
                if (preview.Plan(Ticked, Mode)[index].Parent != SetPreview.ParentLink.Dropped) return;
                int parent = preview.ParentOf(index);
                if (parent < 0) return;
                rows[parent].Set(true);
                index = parent;
            }
        }

        private void Update()
        {
            var plan = preview.Plan(Ticked, Mode);
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].Active = plan[i].Added || plan[i].Action == SetPreview.Action.Clash;
                rows[i].Result = Describe(plan[i], Mode);
            }
            int added = plan.Count(r => r.Added), clashes = plan.Count(r => r.Action == SetPreview.Action.Clash),
                skipped = plan.Count(r => r.Action == SetPreview.Action.Skip), dropped = plan.Count(r => r.Parent == SetPreview.ParentLink.Dropped);
            var notes = new List<string> { added + " of " + rows.Count + " selected" };
            if (skipped > 0) notes.Add(skipped + " skipped, already on the page");
            if (dropped > 0) notes.Add(dropped + " without the parent, no longer greyed by it");
            if (clashes > 0) notes.Add(clashes + (Mode == AddSetMode.Merge ? " without a single matching line: untick " : " already on the page: untick ") +
                (clashes == 1 ? "it" : "them") + (okText == null ? " or choose Add new only" : ""));
            summary.Text = string.Join("   •   ", notes);
            bool replace = Mode == AddSetMode.Replace;
            ok.IsEnabled = added > 0 && clashes == 0;
            ok.Content = okText != null ? okText : replace ? "Replace page" : Mode == AddSetMode.Merge ? "Update page" : "Add " + added + (added == 1 ? " setting" : " settings");
            ok.SetResourceReference(StyleProperty, replace ? "DangerButton" : "PrimaryButton");
            modeHint.Text = preview.PageEmpty ? "" :
                okText != null ? "BIOS items that use the same CMOS bits as a ticked setting move onto the page and are updated." :
                Mode == AddSetMode.Add ? "Added below the page's settings. CMOS bits that clash with the page or the BIOS move to free bits." :
                Mode == AddSetMode.NewOnly ? "Skips labels already on this page and repeated labels in the set. Existing settings stay unchanged." :
                Mode == AddSetMode.Merge ? "A page setting with the same label or CMOS bits is updated from the set; the others are added." :
                "Settings directly on this page are deleted first. Subpages are kept.";
        }

        private static string Describe(SetPreview.Row r, AddSetMode mode)
        {
            string text;
            switch (r.Action)
            {
                case SetPreview.Action.None: return "Not added";
                case SetPreview.Action.Skip: return "Skipped, already there";
                case SetPreview.Action.Clash: return mode == AddSetMode.Merge ? "No single matching line" : "Already on the page";
                case SetPreview.Action.Update: text = "Updates '" + r.Line.Trim() + "'"; break;
                case SetPreview.Action.AddSecond: text = "Added, label already there"; break;
                default: text = "Added"; break;
            }
            return r.Parent == SetPreview.ParentLink.OnPage ? text + ", uses the page's '" + r.PageParent.Trim() + "'" :
                r.Parent == SetPreview.ParentLink.Dropped ? text + " without its parent" : text;
        }

        private void ShowDetail()
        {
            var row = grid.SelectedItem as Row;
            if (row == null) { detail.Text = "Select a row to read its options and help. Space ticks or unticks the selected rows."; return; }
            var x = preview.Set.Settings[rows.IndexOf(row)];
            var parts = new List<string> { x.Item.Name.Trim() + "   " + row.Type };
            if (x.Item.KeyInMax == 0 && x.Item.Options.Count > 0) parts.Add("Options: " + string.Join(", ", x.Item.Options.Select(o => o.Trim())));
            var table = x.Writes.Where(w => w.IsRomsip).Select(w => w.Register.ToString("X2") + "h" + (w.EveryRow ? " in every multiplier row" : "")).ToList();
            if (table.Count > 0) parts.Add("Changes the ROMSIP table at " + string.Join(", ", table) + ". " + tableNote);
            if (!string.IsNullOrWhiteSpace(x.Item.Help)) parts.Add("Help: " + x.Item.Help.Trim());
            detail.Text = string.Join(Environment.NewLine, parts);
        }
    }
}
