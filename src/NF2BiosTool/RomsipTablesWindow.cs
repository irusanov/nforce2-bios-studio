using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// All tables of one source at once (the image's working copy, the image before edits, the file as opened or any
    /// library set), as hex grids side by side; A- / A+ or Ctrl+wheel sets their size. Drag or Shift+click to select bytes inside a table; take a whole
    /// table or the selection into the editor's working copy, or copy it as hex (Ctrl+C, pastes into the editor with Ctrl+V).
    /// Bytes that differ from the working copy's table with the same number are shown red.
    /// </summary>
    public sealed class RomsipTablesWindow : ThemedWindow
    {
        /// <summary>A source: display name and its tables (read when picked, so it follows the editor).</summary>
        public sealed class Source
        {
            public string Name;
            public Func<byte[][]> Tables;
            public bool IsWorking;
            public bool IsImage;
        }

        private static readonly FontFamily Mono = Theme.MonoFont;
        // design-system tokens (live: they follow the light/dark theme)
        private static Brush DiffText { get { return Theme.Brush("DiffSetText"); } }
        private static Brush SelBack { get { return Theme.Brush("SelectedStrong"); } }
        private static Brush LockedText { get { return Theme.Brush("TextDisabled"); } }
        private static Brush CardBorder { get { return Theme.Brush("BorderDefault"); } }
        private static Brush ActiveBorder { get { return Theme.Brush("Accent"); } }

        private readonly IList<Source> sources;
        private readonly Func<byte[][]> working;
        private readonly Func<int> currentTable;
        private readonly Func<int, string> roleOf;
        private readonly Action<int, int, byte[]> take;   // target table, start offset, bytes
        private readonly ComboBox sourceBox = new ComboBox { MinWidth = 260, Margin = new Thickness(0, 0, 10, 0) };
        private readonly CheckBox showDiff = new CheckBox { Content = "Red = differs from the working copy", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        private readonly WrapPanel cardsPanel = new WrapPanel();
        private readonly TextBlock selInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        private readonly Button takeSel, copySel;
        private byte[][] shown;
        private readonly List<TextBlock[]> cellText = new List<TextBlock[]>();
        private readonly List<Border[]> cellBack = new List<Border[]>();
        private readonly List<Border> cards = new List<Border>();
        private int selTable = -1, anchor = -1, focus = -1;
        private readonly List<Grid> grids = new List<Grid>();
        private bool dragging;

        private const double DefaultByteSize = 14, MinByteSize = 11, MaxByteSize = 22;
        private static double byteSize = DefaultByteSize;   // font size of the bytes, kept while the app runs

        private int SelStart { get { return Math.Min(anchor, focus); } }
        private int SelEnd { get { return Math.Max(anchor, focus); } }

        public RomsipTablesWindow(IList<Source> sources, int initial, Func<byte[][]> working, Func<int> currentTable, Func<int, string> roleOf, Action<int, int, byte[]> take)
        {
            this.sources = sources;
            this.working = working;
            this.currentTable = currentTable;
            this.roleOf = roleOf;
            this.take = take;
            Title = "All ROMSIP tables";
            // three tables of the default size side by side, where the screen has room for them
            Width = Math.Min(1500, SystemParameters.WorkArea.Width * 0.96);
            Height = Math.Min(960, SystemParameters.WorkArea.Height * 0.94);
            MinWidth = 640;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var root = new DockPanel { Margin = new Thickness(14) };
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var srcLabel = new TextBlock { Text = "Show", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(srcLabel, Dock.Left);
            DockPanel.SetDock(sourceBox, Dock.Left);
            top.Children.Add(srcLabel);
            top.Children.Add(sourceBox);
            var zoom = new StackPanel { Orientation = Orientation.Horizontal };
            var smaller = CommandUi.Button("A-", () => SetByteSize(byteSize - 1), null, false, "Smaller tables (Ctrl+-, Ctrl+wheel). Ctrl+0 resets the size");
            var larger = CommandUi.Button("A+", () => SetByteSize(byteSize + 1), null, false, "Larger tables (Ctrl++, Ctrl+wheel). Ctrl+0 resets the size");
            smaller.MinWidth = larger.MinWidth = 40;
            smaller.Margin = new Thickness(0, 0, 6, 0);
            larger.Margin = new Thickness(0);
            zoom.Children.Add(smaller);
            zoom.Children.Add(larger);
            DockPanel.SetDock(zoom, Dock.Right);
            top.Children.Add(zoom);
            top.Children.Add(showDiff);
            foreach (var s in sources) sourceBox.Items.Add(s.Name);
            sourceBox.SelectionChanged += (s, e) => Rebuild();
            showDiff.Checked += (s, e) => Paint();
            showDiff.Unchecked += (s, e) => Paint();
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            copySel = CommandUi.Button("Copy hex", CopySelection, null, false, "Ctrl+C. Paste into the editor grid with Ctrl+V");
            copySel.Margin = new Thickness(0, 0, 6, 0);
            var takeMenu = new ContextMenu();
            takeMenu.Opened += (s, e) => FillTakeMenu(takeMenu, selTable, true);
            takeSel = CommandUi.DropDown("Take selection", takeMenu);
            takeSel.Margin = new Thickness(0);
            takeSel.ToolTip = "Write the selected bytes into the editor's working copy at the same offsets";
            var primary = Application.Current?.TryFindResource("PrimaryButton") as Style;
            if (primary != null) takeSel.Style = primary;
            var close = new Button { Content = "Close", IsCancel = true, MinWidth = 90, Margin = new Thickness(6, 0, 0, 0) };
            close.Click += (s, e) => Close();
            buttons.Children.Add(copySel);
            buttons.Children.Add(takeSel);
            buttons.Children.Add(close);
            DockPanel.SetDock(buttons, Dock.Right);
            bottom.Children.Add(buttons);
            bottom.Children.Add(selInfo);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            root.Children.Add(new ScrollViewer { Content = cardsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            Content = root;

            PreviewKeyDown += OnKey;
            PreviewMouseWheel += (s, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                SetByteSize(byteSize + Math.Sign(e.Delta));
                e.Handled = true;
            };
            PreviewMouseLeftButtonUp += (s, e) => dragging = false;
            sourceBox.SelectedIndex = Math.Max(0, Math.Min(initial, sources.Count - 1));
        }

        /// <summary>Repaints after the editor changed (keeps the source and selection).</summary>
        public void Refresh()
        {
            if (!IsLoaded) return;
            var s = sourceBox.SelectedIndex >= 0 ? sources[sourceBox.SelectedIndex] : null;
            var now = s?.Tables();
            if (now == null || shown == null || now.Length != shown.Length) { Rebuild(); return; }
            shown = now;
            Paint();
        }

        private void Rebuild()
        {
            var s = sourceBox.SelectedIndex >= 0 ? sources[sourceBox.SelectedIndex] : null;
            shown = s?.Tables();
            cardsPanel.Children.Clear();
            cellText.Clear();
            cellBack.Clear();
            cards.Clear();
            grids.Clear();
            selTable = anchor = focus = -1;
            showDiff.IsEnabled = s != null && !s.IsWorking;
            if (shown == null) { selInfo.Text = "This source has no tables."; UpdateSelection(); return; }
            for (int t = 0; t < shown.Length; t++) cardsPanel.Children.Add(BuildCard(t));
            Paint();
            UpdateSelection();
        }

        private UIElement BuildCard(int t)
        {
            var muted = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.SlateGray;
            var card = new Border { BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Background = Theme.Brush("Surface"),
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 10, 10) };
            var panel = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var takeTable = CommandUi.DropDown("Take table", new ContextMenu(), null, true);
            takeTable.Padding = new Thickness(6, 2, 6, 2);
            var menu = takeTable.ContextMenu;
            int tt = t;
            if (menu != null) menu.Opened += (s, e) => FillTakeMenu(menu, tt, false);
            DockPanel.SetDock(takeTable, Dock.Right);
            head.Children.Add(takeTable);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = string.Format("Table {0}  ·  {1}", t + 1, Romsip.DescribeFsbCodes(shown[t])), FontWeight = FontWeights.SemiBold });
            var src = sourceBox.SelectedIndex >= 0 ? sources[sourceBox.SelectedIndex] : null;
            string role = src != null && src.IsImage ? roleOf?.Invoke(t) : null;
            if (!string.IsNullOrEmpty(role))
                titles.Children.Add(new TextBlock { Text = role, Foreground = muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = role });
            head.Children.Add(titles);
            panel.Children.Add(head);

            var grid = new Grid();
            for (int c = 0; c < 17; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 16; r++) grid.RowDefinitions.Add(new RowDefinition());
            var texts = new TextBlock[256];
            var backs = new Border[256];
            for (int r = 0; r < 16; r++)
            {
                var label = new TextBlock { Text = (r * 16).ToString("X2"), FontFamily = Mono, Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(label, r);
                grid.Children.Add(label);
                for (int c = 0; c < 16; c++)
                {
                    int i = r * 16 + c;
                    var tb = new TextBlock { FontFamily = Mono, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    var b = new Border { Child = tb, Background = Brushes.Transparent, CornerRadius = new CornerRadius(2), Margin = new Thickness(c == 8 ? 6 : 0, 0, 0, 0) };
                    b.MouseLeftButtonDown += (s, e) => { CellDown(tt, i, Keyboard.Modifiers == ModifierKeys.Shift); e.Handled = true; };
                    b.MouseEnter += (s, e) => { if (dragging && Mouse.LeftButton == MouseButtonState.Pressed && selTable == tt) { focus = i; UpdateSelection(); } };
                    b.MouseLeftButtonUp += (s, e) => dragging = false;
                    Grid.SetRow(b, r);
                    Grid.SetColumn(b, c + 1);
                    grid.Children.Add(b);
                    texts[i] = tb;
                    backs[i] = b;
                }
            }
            SizeGrid(grid);
            grids.Add(grid);
            panel.Children.Add(grid);
            card.Child = panel;
            cellText.Add(texts);
            cellBack.Add(backs);
            cards.Add(card);
            return card;
        }

        /// <summary>Font size of the bytes; columns and rows follow it. Keeps the selection.</summary>
        private void SetByteSize(double size)
        {
            size = Math.Max(MinByteSize, Math.Min(MaxByteSize, size));
            if (size == byteSize) return;
            byteSize = size;
            foreach (var g in grids) SizeGrid(g);
        }

        private static void SizeGrid(Grid grid)
        {
            double cell = Math.Round(byteSize * 1.8), gap = 6;   // gap between bytes 7 and 8
            for (int c = 0; c < 17; c++) grid.ColumnDefinitions[c].Width = new GridLength(c == 0 ? cell + 4 : c == 9 ? cell + gap : cell);
            for (int r = 0; r < 16; r++) grid.RowDefinitions[r].Height = new GridLength(Math.Round(byteSize * 1.55));
            TextElement.SetFontSize(grid, byteSize);
        }

        private void Paint()
        {
            if (shown == null) return;
            var work = showDiff.IsChecked == true && showDiff.IsEnabled ? working?.Invoke() : null;
            for (int t = 0; t < shown.Length && t < cellText.Count; t++)
            {
                var other = work != null && t < work.Length ? work[t] : null;
                for (int i = 0; i < 256; i++)
                {
                    var tb = cellText[t][i];
                    tb.Text = shown[t][i].ToString("X2");
                    bool diff = other != null && other[i] != shown[t][i];
                    tb.Foreground = i < 4 ? LockedText : diff ? DiffText : Theme.Brush("TextPrimary");
                    tb.FontWeight = diff ? FontWeights.Bold : FontWeights.Normal;
                }
            }
            UpdateSelection();
        }

        private void CellDown(int t, int i, bool shift)
        {
            if (shift && selTable == t && anchor >= 0) focus = i;
            else { selTable = t; anchor = focus = i; }
            dragging = true;
            UpdateSelection();
            Keyboard.Focus(this);
        }

        private void UpdateSelection()
        {
            for (int t = 0; t < cellBack.Count; t++)
            {
                cards[t].BorderBrush = t == selTable ? ActiveBorder : CardBorder;
                for (int i = 0; i < 256; i++)
                    cellBack[t][i].Background = t == selTable && anchor >= 0 && i >= SelStart && i <= SelEnd ? SelBack : Brushes.Transparent;
            }
            bool has = shown != null && selTable >= 0 && selTable < shown.Length && anchor >= 0;
            takeSel.IsEnabled = has;
            copySel.IsEnabled = has;
            if (shown == null) return;
            selInfo.Text = has
                ? string.Format("Selected: table {0}, {1:X2}h–{2:X2}h ({3} byte{4}). Shift+click or drag to extend, Ctrl+A for the whole table.", selTable + 1, SelStart, SelEnd, SelEnd - SelStart + 1, SelEnd == SelStart ? "" : "s")
                : "Click a byte and drag (or Shift+click) to select. Take table copies a whole table into the editor.";
        }

        private byte[] Selected()
        {
            if (shown == null || selTable < 0 || anchor < 0) return null;
            return shown[selTable].Skip(SelStart).Take(SelEnd - SelStart + 1).ToArray();
        }

        private void CopySelection()
        {
            var b = Selected();
            if (b == null) return;
            try { Clipboard.SetText(string.Join(" ", b.Select(x => x.ToString("X2")))); selInfo.Text = string.Format("Copied {0} bytes as hex.", b.Length); }
            catch (Exception e) { selInfo.Text = "Clipboard busy: " + e.Message; }
        }

        /// <summary>Targets: the table with the same number, the editor's current table, or any table.</summary>
        private void FillTakeMenu(ContextMenu menu, int from, bool selection)
        {
            menu.Items.Clear();
            var work = working?.Invoke();
            if (work == null || shown == null || from < 0 || from >= shown.Length) { menu.Items.Add(new MenuItem { Header = "No tables in the image", IsEnabled = false }); return; }
            int cur = currentTable != null ? currentTable() : 0;
            int start = selection ? SelStart : 0;
            byte[] bytes = selection ? Selected() : (byte[])shown[from].Clone();
            if (bytes == null) return;
            menu.Items.Add(CommandUi.Section(selection ? string.Format("Bytes {0:X2}h–{1:X2}h of table {2} into", start, start + bytes.Length - 1, from + 1) : string.Format("Table {0} into", from + 1)));
            if (from < work.Length) menu.Items.Add(CommandUi.Item(string.Format("Image table {0} (same number)", from + 1), () => Take(from, start, bytes)));
            if (cur >= 0 && cur < work.Length && cur != from) menu.Items.Add(CommandUi.Item(string.Format("Image table {0} (open in the editor)", cur + 1), () => Take(cur, start, bytes)));
            menu.Items.Add(CommandUi.Sep());
            for (int k = 0; k < work.Length; k++)
            {
                int kk = k;
                string role = roleOf?.Invoke(k);
                menu.Items.Add(CommandUi.Item(string.Format("Table {0}{1}", k + 1, string.IsNullOrEmpty(role) ? "" : "   " + role), () => Take(kk, start, bytes)));
            }
            if (!selection && work.Length > 1)
            {
                menu.Items.Add(CommandUi.Sep());
                menu.Items.Add(CommandUi.Item("Every image table", () => { for (int k = 0; k < work.Length; k++) Take(k, 0, bytes); }));
            }
        }

        private void Take(int target, int start, byte[] bytes)
        {
            take?.Invoke(target, start, bytes);
            Refresh();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || shown == null) return;
            if (e.Key == Key.C) { CopySelection(); e.Handled = true; }
            else if (e.Key == Key.A && selTable >= 0) { anchor = 0; focus = 255; UpdateSelection(); e.Handled = true; }
            else if (e.Key == Key.OemPlus || e.Key == Key.Add) { SetByteSize(byteSize + 1); e.Handled = true; }
            else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) { SetByteSize(byteSize - 1); e.Handled = true; }
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) { SetByteSize(DefaultByteSize); e.Handled = true; }
        }
    }
}
