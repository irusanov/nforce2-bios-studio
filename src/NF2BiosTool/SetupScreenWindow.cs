using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>Draws a SetupText cell by cell in a monospace font.</summary>
    public sealed class TextScreenView : FrameworkElement
    {
        private readonly Typeface face = new Typeface(new FontFamily("Consolas, Lucida Console, Courier New"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private const double Em = 16;
        private double cw = 9, chh = 19;

        public SetupText Screen { get; set; } = new SetupText();

        /// <summary>CGA palette.</summary>
        public static Color ToColor(UiColor c)
        {
            return ToColor(c,null);
        }

        /// <summary>A color of a setup with its own shades (0xRRGGBB); null = the CGA palette.</summary>
        internal static Color ToColor(UiColor c,int[] shades)
        {
            int rgb=shades!=null ? shades[(int)c] : SetupPalette.ToRgb(SetupPalette.Standard,(int)c);
            return Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
        }

        public TextScreenView()
        {
            Focusable = true;
            var probe = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Em, Brushes.White, 1.0);
            cw = Math.Ceiling(probe.WidthIncludingTrailingWhitespace);
            chh = Math.Ceiling(probe.Height) + 1;
        }

        public Point CellAt(Point p) { return new Point(Math.Floor(p.X / cw), Math.Floor(p.Y / chh)); }

        protected override Size MeasureOverride(Size availableSize)
        {
            return new Size(SetupText.Cols * cw, SetupText.Rows * chh);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var brushes = new Dictionary<UiColor, SolidColorBrush>();
            Func<UiColor, SolidColorBrush> brush = c =>
            {
                SolidColorBrush b;
                if (!brushes.TryGetValue(c, out b)) { b = new SolidColorBrush(ToColor(c, Screen.Shades)); b.Freeze(); brushes[c] = b; }
                return b;
            };
            var s = Screen;
            for (int r = 0; r < SetupText.Rows; r++)
            {
                int c = 0;
                while (c < SetupText.Cols)
                {
                    int e = c;
                    while (e < SetupText.Cols && s.Bg[r, e] == s.Bg[r, c]) e++;
                    dc.DrawRectangle(brush(s.Bg[r, c]), null, new Rect(c * cw, r * chh, (e - c) * cw + 0.5, chh + 0.5));
                    c = e;
                }
                for (c = 0; c < SetupText.Cols; c++)
                {
                    char ch = s.Ch[r, c];
                    if (ch == ' ' || ch == '\0') continue;
                    var ft = new FormattedText(ch.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Em, brush(s.Fg[r, c]), dip);
                    double x = c * cw + (cw - ft.WidthIncludingTrailingWhitespace) / 2;
                    if (ch == '─' || ch == '═' || ch == '┬' || ch == '┴' || ch == '┼' || ch == '╤' || ch == '╧' || ch == '├' || ch == '┤' || ch == '╟' || ch == '╢' ||
                        ch == '┌' || ch == '┐' || ch == '└' || ch == '┘' || ch == '╔' || ch == '╗' || ch == '╚' || ch == '╝' || ch == '│' || ch == '║')
                        DrawLineChar(dc, ch, c * cw, r * chh, brush(s.Fg[r, c]));
                    else
                        dc.DrawText(ft, new Point(x, r * chh + (chh - ft.Height) / 2));
                }
            }
        }

        /// <summary>Box-drawing characters drawn as lines so they join across cells whatever the font.</summary>
        private void DrawLineChar(DrawingContext dc, char ch, double x, double y, Brush b)
        {
            double mx = Math.Floor(x + cw / 2), my = Math.Floor(y + chh / 2), t = 1.2;
            bool left = "─═┬┴┼┐┘╗╝┤╢╤╧".IndexOf(ch) >= 0;
            bool right = "─═┬┴┼┌└╔╚├╟╤╧".IndexOf(ch) >= 0;
            bool up = "│║┴┼└┘╚╝├┤╟╢╧".IndexOf(ch) >= 0;
            bool down = "│║┬┼┌┐╔╗├┤╟╢╤".IndexOf(ch) >= 0;
            bool hDbl = "═╔╗╚╝╤╧".IndexOf(ch) >= 0;
            bool vDbl = "║╔╗╚╝╟╢".IndexOf(ch) >= 0;
            Action<double, double, double, double> rect = (x0, y0, x1, y1) => dc.DrawRectangle(b, null, new Rect(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0) + t, Math.Abs(y1 - y0) + t));
            double g = 2; // gap of a double line
            if (left || right)
            {
                double x0 = left ? x : mx, x1 = right ? x + cw : mx;
                if (hDbl) { rect(x0, my - g, x1, my - g); rect(x0, my + g, x1, my + g); }
                else rect(x0, my, x1, my);
            }
            if (up || down)
            {
                double y0 = up ? y : my, y1 = down ? y + chh : my;
                if (vDbl) { rect(mx - g, y0, mx - g, y1); rect(mx + g, y0, mx + g, y1); }
                else rect(mx, y0, mx, y1);
            }
        }
    }

    /// <summary>What the setup screen window can change in the image (each returns true when it changed).</summary>
    public sealed class SetupActions
    {
        public Func<Window,ScreenItem,ScreenItem,string,bool> ExtensionAction { get; set; }
        public Func<int, Window, bool> EditText { get; set; }
        public Func<int, IList<int>, Window, bool> Reorder { get; set; }
        public Func<int, Window, bool> Move { get; set; }
        public Func<int, Window, bool> Hide { get; set; }
        public Func<int, Window, bool> Remove { get; set; }
        public Func<int, Window, bool> Options { get; set; }
        public Func<int, Window, bool> BlankLine { get; set; }
        public Func<int, Window, bool> Defaults { get; set; }
        /// <summary>Adds a label line to a page (page, offset of the line to put it below or -1).</summary>
        public Func<int, int, Window, bool> AddLabel { get; set; }
        public Func<int, Window, bool> StatusType { get; set; }
        /// <summary>Adds or removes the sub-item mark ("\u2500 ") in front of the label.</summary>
        public Func<int, Window, bool> SubItem { get; set; }
        /// <summary>Makes the item greyed by another item's value (parent/child link), or drops that.</summary>
        public Func<int, Window, bool> DependsOn { get; set; }
        /// <summary>Several items onto one parent and condition.</summary>
        public Func<IList<int>, Window, bool> DependsOnMany { get; set; }
        /// <summary>Moves several items (the marked ones) to one page or hides them.</summary>
        public Func<IList<int>, Window, bool> MoveMany { get; set; }
        /// <summary>Opens the window that runs the image's own setup program.</summary>
        public Action RunSetup { get; set; }
    }

    /// <summary>
    /// Window around SetupScreenUi: shows the 80x25 screen, passes keys and clicks, page jump list, record details,
    /// and the label/help editor (F2). Built in code (no XAML).
    /// </summary>
    public sealed class SetupScreenWindow : ThemedWindow
    {
        private readonly Func<SetupScreen> load;
        private readonly SetupActions actions;
        private readonly SetupScreenUi ui = new SetupScreenUi();
        private readonly TextScreenView view = new TextScreenView();
        private readonly ComboBox pageBox = new ComboBox { Width = 260, Margin = new Thickness(4, 0, 8, 0) };
        private readonly TextBlock info = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, FontFamily = Theme.MonoFont };
        private readonly TextBlock status = new TextBlock { Margin = new Thickness(0, 2, 0, 0), Foreground = Theme.Brush("TextMuted") };
        private bool fillingPages;
        private bool editorView = true;
        // sidebar: grouped actions for stock pages (bar) and for extension pages (extensionBar, buttons only)
        private readonly StackPanel bar=new StackPanel();
        private readonly StackPanel extensionBar=new StackPanel();
        private readonly DockPanel header=new DockPanel { Margin=new Thickness(0,0,0,8) };
        private readonly StackPanel pageRow=new StackPanel { Orientation=Orientation.Horizontal };
        private Border sidebar, bottomPanel, screenBorder;
        private Button exitFull;
        private bool fullScreen;
        private WindowState stateBeforeFull;
        private readonly TextBlock shortcuts=new TextBlock { TextWrapping=TextWrapping.Wrap };
        private readonly string normalKeys;

        public SetupScreenWindow(Func<SetupScreen> load, SetupActions actions, string title)
        {
            this.load = load;
            this.actions = actions ?? new SetupActions();
            Title = "BIOS setup screen - " + title;
            Width = 1000;
            Height = 720;
            MinWidth = 640;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            // Ivan (Dec 19): the many buttons above the screen moved into a sidebar with groups; a full-screen
            // button (F11) shows only the BIOS screen.
            foreach (var cmd in new[]{"Edit","Options","Defaults","Status","Add","AddSet","Label","Subpage","AddTab","Gap","Indent","DependsOn","Up","Down","Move","Hide","Remove","Current","ExportPage","Manage","RemovePage","ApplyPending"})
            {
                string text=cmd=="Edit" ? "Edit setting" : cmd=="Add" ? "Add setting..." : cmd=="Options" ? "Options shown..." : cmd=="Defaults" ? "Defaults..." :
                    cmd=="Status" ? "Status / type..." : cmd=="Label" ? "Add label line..." : cmd=="Hide" ? "Hide / unhide" : cmd=="ExportPage" ? "Export page as set..." :
                    cmd=="AddSet" ? "Add set to page..." : cmd=="Subpage" ? "Add [Press Enter]..." : cmd=="AddTab" ? "Add tab..." : cmd=="Move" ? "Move to page..." :
                    cmd=="Current" ? "Current values..." : cmd=="Gap" ? "Blank line above" : cmd=="Indent" ? "Sub-item mark" : cmd=="DependsOn" ? "Depends on..." :
                    cmd=="Up" ? "Move up" : cmd=="Down" ? "Move down" : cmd=="Manage" ? "Manage set..." : cmd=="RemovePage" ? "Remove page..." : cmd=="ApplyPending" ? "Validate and apply changes" : cmd;
                string keys=cmd=="Edit" ? "F2" : cmd=="Move" ? "F3" : cmd=="Defaults" ? "F4" : cmd=="Options" ? "F8" : cmd=="Status" ? "F9" :
                    cmd=="Gap" ? "Ins" : cmd=="Label" ? "Ctrl+Ins" : cmd=="Indent" ? "Ctrl+-" : cmd=="DependsOn" ? "Ctrl+D" : cmd=="Up" ? "Ctrl+\u2191" :
                    cmd=="Down" ? "Ctrl+\u2193" : cmd=="Hide" ? "Del" : cmd=="Remove" ? "Shift+Del" : null;
                var button=SideButton(text,keys,cmd=="Remove" || cmd=="RemovePage");
                button.Tag=cmd;
                button.Click+=(s,e)=>ExtensionCommand(cmd);
                extensionBar.Children.Add(button);
            }
            pageRow.Children.Add(new TextBlock { Text = "Page", VerticalAlignment = VerticalAlignment.Center });
            pageRow.Children.Add(pageBox);
            pageBox.SelectionChanged += PageBox_SelectionChanged;

            Section(bar, "Selected line");
            var edit = SideButton("Edit label / help...", "F2");
            edit.IsEnabled = this.actions.EditText != null;
            edit.Click += (s, e) => EditSelected();
            bar.Children.Add(edit);
            var up = SideButton("Move up", "Ctrl+\u2191");
            up.IsEnabled = this.actions.Reorder != null;
            up.Click += (s, e) => Move(-1);
            bar.Children.Add(up);
            var down = SideButton("Move down", "Ctrl+\u2193");
            down.IsEnabled = this.actions.Reorder != null;
            down.Click += (s, e) => Move(1);
            bar.Children.Add(down);
            foreach (var a in new[]
            {
                Tuple.Create("Move to page...", "F3", this.actions.Move, (string)null),
                Tuple.Create("Defaults...", "F4", this.actions.Defaults, (string)null),
                Tuple.Create("Options shown...", "F8", this.actions.Options, (string)null),
                Tuple.Create("Status / type...", "F9", this.actions.StatusType, (string)null),
                Tuple.Create("Depends on...", "Ctrl+D", this.actions.DependsOn, (string)null),
                Tuple.Create("Blank line above", "Ins", this.actions.BlankLine, "Layout"),
                Tuple.Create("Sub-item mark", "Ctrl+-", this.actions.SubItem, (string)null),
                Tuple.Create("Hide", "Del", this.actions.Hide, "Hide or remove"),
                Tuple.Create("Remove...", "Shift+Del", this.actions.Remove, (string)null),
            })
            {
                if (a.Item4 != null) Section(bar, a.Item4);
                var act = a.Item3;
                var btn = SideButton(a.Item1, a.Item2, act != null && act == this.actions.Remove);
                btn.IsEnabled = act != null;
                if (act != null && act == this.actions.Move) btn.Click += (s, e) => MoveToPage();
                else if (act != null && act == this.actions.DependsOn) btn.Click += (s, e) => DependsOn();
                else btn.Click += (s, e) => RunOnSelected(act);
                bar.Children.Add(btn);
                if (a.Item1 == "Sub-item mark")
                {
                    var label = SideButton("Add label line...", "Ctrl+Ins");
                    label.IsEnabled = this.actions.AddLabel != null;
                    label.Click += (s, e) => AddLabel();
                    bar.Children.Add(label);
                    Section(bar, "Marks");
                    var mark = SideButton("Mark line", "Space");
                    mark.IsEnabled = this.actions.MoveMany != null;
                    mark.ToolTip = "Mark or unmark the selected line. With marked lines, Move to page (F3) moves them all, in their order, to one page.";
                    mark.Click += (s, e) => ToggleMark();
                    bar.Children.Add(mark);
                    var clear = SideButton("Clear marks", null);
                    clear.IsEnabled = this.actions.MoveMany != null;
                    clear.Click += (s, e) => { ui.Marked.Clear(); status.Text = "Marks cleared."; Show(); view.Focus(); };
                    bar.Children.Add(clear);
                }
            }

            // header: page, editor view, reload ... full screen
            var full = CommandUi.Button("Full screen", ToggleFullScreen, "\uE740", false, "Show only the BIOS screen (F11)");
            full.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(full, Dock.Right);
            header.Children.Add(full);
            var editor = new CheckBox { Content = "Editor view", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0),
                                        ToolTip = "Also show items with the hidden flag (grey) and let the cursor stop on show-only and label lines so they can be edited. Off = as the BIOS shows it." };
            editor.Checked += (s, e) => { editorView = true; Reload(true); };
            editor.Unchecked += (s, e) => { editorView = false; Reload(true); };
            var reload = CommandUi.Icon(CommandUi.Refresh, "Reload from the image", () => Reload(true));
            reload.Margin = new Thickness(0);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(pageRow);
            left.Children.Add(editor);
            left.Children.Add(reload);
            if (this.actions.RunSetup != null)
            {
                var real = CommandUi.Button("Run real setup", this.actions.RunSetup, "\uE768", false,
                    "Run the setup program of the image itself, on this computer. This window draws the pages from the item records; the real program shows them as the board does.");
                real.Margin = new Thickness(8, 0, 0, 0);
                left.Children.Add(real);
            }
            header.Children.Add(left);

            var root = new DockPanel { Margin = new Thickness(10) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var side = new StackPanel();
            side.Children.Add(bar);
            side.Children.Add(extensionBar);
            sidebar = new Border
            {
                Width = 230, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(8, 4, 8, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                Background = (Brush)Application.Current?.TryFindResource("SurfaceBrush") ?? Brushes.White,
                BorderBrush = (Brush)Application.Current?.TryFindResource("BorderBrush") ?? Brushes.LightGray,
                Child = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            };
            DockPanel.SetDock(sidebar, Dock.Right);
            root.Children.Add(sidebar);

            var bottom = new StackPanel();
            // fixed heights, so the screen above keeps its size when the details change
            bottom.Children.Add(new ScrollViewer { Content = info, Height = 64, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            status.Height = 18;
            bottom.Children.Add(status);
            shortcuts.Text = "Keys as in the BIOS: arrows, Enter, Esc, +/- or PgUp/PgDn, F6/F7 defaults; click or double-click a line. F2 edits texts, " +
                       "Ctrl+Up/Down moves the selected line, F3 moves it to another page (Space marks several lines, on any page, and F3 then moves them all), Del hides it, Shift+Del removes it where safe, F4 sets its defaults, F8 picks which options show, Ins toggles a blank line above it, Ctrl+Ins adds a label line below it, F9 sets show-only/hidden and list/typed number, Ctrl+- toggles the sub-item mark, Ctrl+D makes the item depend on (greyed by) another one (all saved into the loaded image at once). F11 toggles full screen. Built from the item records: order, " +
                       "help and options are the BIOS's own; values start at the optimized defaults and live only in this window. Lines the BIOS draws by " +
                       "code (date, time, CPU, hardware monitor) are approximated, and items the BIOS hides at run time are shown. Items greyed by their parent's value (links) show without brackets, as in the BIOS; in the editor view they can still be opened and changed. Links whose parent the BIOS fills in at run time (Current Frequency) are not applied here.";
            shortcuts.Foreground = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.Gray;
            shortcuts.Margin = new Thickness(0, 4, 0, 0);
            normalKeys = shortcuts.Text;
            bottom.Children.Add(new Expander { Header = "Keys and notes", IsExpanded = false, Content = shortcuts, Margin = new Thickness(0, 4, 0, 0) });
            bottomPanel = new Border { Child = bottom, Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(bottomPanel, Dock.Bottom);
            root.Children.Add(bottomPanel);

            exitFull = CommandUi.Button("Exit full screen", ToggleFullScreen, "\uE73F", false, "F11");
            exitFull.HorizontalAlignment = HorizontalAlignment.Right;
            exitFull.VerticalAlignment = VerticalAlignment.Top;
            exitFull.Margin = new Thickness(0, 8, 8, 0);
            exitFull.Opacity = 0.85;
            exitFull.Visibility = Visibility.Collapsed;
            var screenGrid = new Grid();
            screenGrid.Children.Add(new Viewbox { Child = view, Stretch = Stretch.Uniform });
            screenGrid.Children.Add(exitFull);
            screenBorder = new Border { Background = Brushes.Black, Padding = new Thickness(6), Child = screenGrid };
            root.Children.Add(screenBorder);
            Content = root;

            PreviewKeyDown += Window_PreviewKeyDown;
            view.MouseLeftButtonDown += View_MouseLeftButtonDown;
            Loaded += (s, e) => view.Focus();

            Reload(false);
        }

        /// <summary>A full-width sidebar button: label on the left, its key on the right.</summary>
        private static Button SideButton(string text, string keys, bool danger = false)
        {
            var d = new DockPanel();
            if (keys != null)
            {
                var k = new TextBlock { Text = keys, FontWeight = FontWeights.Normal, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                    Foreground = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.Gray };
                DockPanel.SetDock(k, Dock.Right);
                d.Children.Add(k);
            }
            d.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Button { Content = d, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinWidth = 0, Margin = new Thickness(0, 0, 0, 2), Padding = new Thickness(8, 3, 8, 3),
                FontWeight = FontWeights.Normal, ToolTip = keys != null ? text + " (" + keys + ")" : text };
            var st = Application.Current?.TryFindResource("GhostButton") as Style;
            if (st != null) b.Style = st;
            if (danger) b.Foreground = (Brush)Application.Current?.TryFindResource("DangerBrush") ?? Brushes.Red;
            return b;
        }

        private static void Section(Panel p, string title)
        {
            p.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, p.Children.Count == 0 ? 4 : 12, 0, 4),
                Foreground = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.Gray });
        }

        /// <summary>Only the BIOS screen, window maximized; F11 or the corner button brings the controls back.</summary>
        private void ToggleFullScreen()
        {
            fullScreen = !fullScreen;
            var v = fullScreen ? Visibility.Collapsed : Visibility.Visible;
            header.Visibility = v;
            sidebar.Visibility = v;
            bottomPanel.Visibility = v;
            exitFull.Visibility = fullScreen ? Visibility.Visible : Visibility.Collapsed;
            ((DockPanel)Content).Margin = new Thickness(fullScreen ? 0 : 10);
            screenBorder.Padding = new Thickness(fullScreen ? 0 : 6);
            if (fullScreen) { stateBeforeFull = WindowState; WindowState = WindowState.Maximized; }
            else WindowState = stateBeforeFull;
            view.Focus();
        }

        private void Reload(bool keepState)
        {
            SetupScreen m;
            try { m = load(); }
            catch (Exception ex)
            {
                Dialogs.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            m.ShowHidden = editorView;
            ui.EditMode = editorView;
            ui.SetModel(m, keepState);
            fillingPages = true;
            pageBox.ItemsSource = m.Pages().Select(p => new KeyValuePair<int, string>(p.Key, string.Format("{0} (page {1})", SetupText.FromBios(p.Value), p.Key))).ToList();
            pageBox.DisplayMemberPath = "Value";
            pageBox.SelectedValuePath = "Key";
            fillingPages = false;
            Show();
        }

        /// <summary>Redraws the screen and the details below it.</summary>
        private new void Show()
        {
            view.Screen = ui.Draw();
            view.InvalidateVisual();
            var selected=ui.ExtensionSelection;
            bar.Visibility=selected==null ? Visibility.Visible : Visibility.Collapsed;
            pageRow.Visibility=bar.Visibility;
            extensionBar.Visibility=selected!=null ? Visibility.Visible : Visibility.Collapsed;
            foreach (var b in extensionBar.Children.OfType<Button>())
            {
                if ((string)b.Tag=="AddTab") b.Visibility=ui.HasExtensionTabs ? Visibility.Visible : Visibility.Collapsed;
                b.IsEnabled=!ui.Choosing && actions.ExtensionAction!=null &&
                    (selected==null || (!selected.Placeholder && selected.Extension==null) ||
                    (selected.Extension!=null && ((string)b.Tag=="Remove" || (string)b.Tag=="Move")) || new[]{"Current","Manage","Add","AddSet","AddTab","Subpage","RemovePage"}.Contains((string)b.Tag));
            }
            shortcuts.Text=selected==null ? normalKeys : (ui.ExtensionAwardStyle
                ? "Keys as in the BIOS: Up/Down select, +/- or PgUp/PgDn change a value, Enter opens the option list, number box or subpage, " +
                  "Esc goes back and keeps the values, F5 restores the values the page opened with, Left/Right switch tabs. "
                : "Double-click or Enter to open. Escape goes back. ") +
                "F2 edits a setting. F3 moves it to another page. Ctrl+Up/Down reorders it. Changes to the BIOS restart the preview.";
            info.Text = selected==null ? ui.InfoText() : ui.ExtensionPage.Name+"   /   "+selected.Name+
                (selected.Placeholder ? "    Empty page" : selected.Extension==null ? string.Format("    CMOS {0:X2}h / {1:X2}h",selected.CmosIndex,selected.Mask) : "    Press Enter");
            if (selected!=null) status.Text="";
            if (ui.StatusText != null) { status.Text = ui.StatusText; ui.StatusText = null; }
            fillingPages = true;
            pageBox.SelectedValue = ui.Page;
            fillingPages = false;
        }

        private static UiKey? Map(Key key, out char digit)
        {
            digit = '0';
            if (key >= Key.A && key <= Key.F) { digit = (char)('A' + (key - Key.A)); return UiKey.Digit; }
            if (key >= Key.D0 && key <= Key.D9) { digit = (char)('0' + (key - Key.D0)); return UiKey.Digit; }
            if (key >= Key.NumPad0 && key <= Key.NumPad9) { digit = (char)('0' + (key - Key.NumPad0)); return UiKey.Digit; }
            switch (key)
            {
                case Key.Up: return UiKey.Up;
                case Key.Down: return UiKey.Down;
                case Key.Left: return UiKey.Left;
                case Key.Right: return UiKey.Right;
                case Key.Enter: return UiKey.Enter;
                case Key.Escape: return UiKey.Escape;
                case Key.Add: case Key.OemPlus: return UiKey.Plus;
                case Key.Subtract: case Key.OemMinus: return UiKey.Minus;
                case Key.PageUp: return UiKey.PageUp;
                case Key.PageDown: return UiKey.PageDown;
                case Key.Home: return UiKey.Home;
                case Key.End: return UiKey.End;
                case Key.F5: return UiKey.F5;
                case Key.F6: return UiKey.F6;
                case Key.F7: return UiKey.F7;
                case Key.F10: return UiKey.F10;
                case Key.Y: case Key.Z: return UiKey.Yes; // Z: German keyboard layout
                case Key.N: return UiKey.No;
                case Key.Back: return UiKey.Back;
            }
            return null;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11) { e.Handled = true; ToggleFullScreen(); return; }
            if (ui.ExtensionPage==null && (e.OriginalSource is ComboBox || e.OriginalSource is ComboBoxItem || e.OriginalSource is TextBox || e.OriginalSource is Button)) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (ui.ExtensionPage!=null)
            {
                bool ctrl=Keyboard.Modifiers==ModifierKeys.Control;
                bool plain=Keyboard.Modifiers==ModifierKeys.None;
                string cmd=plain && key==Key.F2 ? "Edit" : plain && key==Key.F3 ? "Move" : plain && key==Key.F4 ? "Defaults" : plain && key==Key.F8 ? "Options" : plain && key==Key.F9 ? "Status" :
                    ctrl && key==Key.Up ? "Up" : ctrl && key==Key.Down ? "Down" :
                    key==Key.Insert && plain ? "Gap" : key==Key.Insert && ctrl ? "Label" : ctrl && (key==Key.OemMinus || key==Key.Subtract) ? "Indent" : ctrl && key==Key.D ? "DependsOn" :
                    key==Key.Delete && plain ? "Hide" : key==Key.Delete && Keyboard.Modifiers==ModifierKeys.Shift ? "Remove" : null;
                if (cmd!=null) ExtensionCommand(cmd);
                else
                {
                    char ch;
                    var mapped=Map(key,out ch);
                    if (mapped!=null) ui.Key(mapped.Value,ch);
                    Show();
                }
                e.Handled=true;
                return;
            }
            if (key == Key.Insert && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                AddLabel();
                return;
            }
            if (key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                ToggleMark();
                return;
            }
            if ((key == Key.OemMinus || key == Key.Subtract || key == Key.D) && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                if (key == Key.D) DependsOn(); else RunOnSelected(actions.SubItem);
                return;
            }
            if (key == Key.F9)
            {
                e.Handled = true;
                RunOnSelected(actions.StatusType);
                return;
            }
            if (key == Key.F2 || key == Key.F3 || key == Key.F4 || key == Key.F8 || key == Key.Insert || key == Key.Delete)
            {
                e.Handled = true;
                if (key == Key.F2) EditSelected();
                else if (key == Key.F3) MoveToPage();
                else RunOnSelected(key == Key.F3 ? actions.Move : key == Key.F4 ? actions.Defaults : key == Key.F8 ? actions.Options :
                                   key == Key.Insert ? actions.BlankLine :
                                   (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? actions.Remove : actions.Hide);
                return;
            }
            if ((key == Key.Up || key == Key.Down) && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                Move(key == Key.Up ? -1 : 1);
                return;
            }
            char digit;
            var k = Map(key, out digit);
            if (k == null) return;
            e.Handled = true;
            ui.Key(k.Value, digit);
            Show();
        }

        private void View_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            view.Focus();
            var cell = view.CellAt(e.GetPosition(view));
            ui.Click((int)cell.Y, (int)cell.X, e.ClickCount == 2);
            Show();
        }

        private void PageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (fillingPages || pageBox.SelectedValue == null) return;
            ui.GoTo((int)pageBox.SelectedValue);
            Show();
            view.Focus();
        }

        private void AddLabel()
        {
            if (actions.AddLabel == null || ui.Model == null || ui.OnMain) return;
            var line = ui.SelectedLine();
            int page = ui.Page;
            if (actions.AddLabel(page, line != null ? line.Item.Offset : -1, this))
            {
                Reload(true);
                status.Text = "Label line added to the loaded image; save the BIOS file to keep it.";
            }
        }

        /// <summary>Shows a page with a record selected (from the Setup editor).</summary>
        private void ExtensionCommand(string command)
        {
            var folder=ui.ExtensionPage;
            if (folder==null || ui.Choosing) return;
            var selected=ui.ExtensionSelection;
            bool pageCommand=new[]{"ApplyPending","Current","Manage","Add","AddSet","AddTab","Subpage","RemovePage","Label","ExportPage"}.Contains(command);
            if (((selected.Placeholder && !selected.ExtensionLabelLine) || (selected.Extension!=null && command!="Remove" && command!="Move")) && !pageCommand) return;
            if (command=="Hide") command=selected.Invisible ? "StatusNormal" : "StatusHidden";
            if (selected.Placeholder && !selected.ExtensionLabelLine && command=="Label") selected=null;
            int row=folder.Extension.IndexOf(selected);
            if (actions.ExtensionAction?.Invoke(this,folder,selected,command)==true)
            {
                Reload(false);
                var launch=ui.Model.Items.FirstOrDefault(x=>x.Extension!=null);
                if (launch!=null) ShowItem(launch.Page,launch.Offset,folder.ExtensionPath,row+(command=="Up" ? -1 : command=="Down" ? 1 : 0));
            }
            view.Focus();
        }

        public void ShowItem(int page, int offset,string path="",int row=0)
        {
            if (ui.Model == null) return;
            ui.GoTo(page);
            if (offset >= 0) ui.SelectOffset(offset);
            if (ui.SelectedLine()?.Items.Any(i => i.Offset == offset && i.Extension != null) == true)
            {
                ui.Key(UiKey.Enter);
                ui.SelectExtensionTab(path);
                while (ui.ExtensionPage!=null && ui.ExtensionPage.ExtensionPath!=path)
                {
                    int child=ui.ExtensionPage.Extension.FindIndex(x=>x.Extension!=null &&
                        (path==x.ExtensionPath || path.StartsWith(x.ExtensionPath+"/",StringComparison.Ordinal)));
                    if (child<0) break;
                    ui.SelectExtension(child);
                    ui.Key(UiKey.Enter);
                }
                if (ui.ExtensionPage!=null) ui.SelectExtension(row);
            }
            Show();
        }

        private void ToggleMark()
        {
            if (actions.MoveMany == null || ui.Model == null) return;
            ui.ClosePopup();
            if (!ui.ToggleMark()) { status.Text = "Main menu entries can't be marked; open a page."; Show(); return; }
            status.Text = ui.Marked.Count == 0 ? "No lines marked." : string.Format("{0} line{1} marked (on any page). F3 moves them all to one page, Ctrl+D makes them all depend on one parent; Clear marks drops them.", ui.Marked.Count, ui.Marked.Count == 1 ? "" : "s");
            Show();
            view.Focus();
        }

        /// <summary>Ctrl+D: the marked lines when there are any, else the selected one.</summary>
        private void DependsOn()
        {
            if (ui.Model == null) return;
            if (ui.Marked.Count == 0 || actions.DependsOnMany == null) { RunOnSelected(actions.DependsOn); return; }
            ui.ClosePopup();
            var marked = ui.Marked.ToList();
            var line = ui.SelectedLine();
            if (actions.DependsOnMany(marked, this))
            {
                ui.Marked.Clear();
                Reload(true);
                if (line != null) ui.SelectOffset(line.Item.Offset);
                status.Text = string.Format("{0} items linked in the loaded image; save the BIOS file to keep it.", marked.Count);
                Show();
            }
            view.Focus();
        }

        /// <summary>F3: the marked lines when there are any, else the selected one.</summary>
        private void MoveToPage()
        {
            if (ui.Model == null) return;
            if (ui.Marked.Count == 0 || actions.MoveMany == null) { RunOnSelected(actions.Move); return; }
            ui.ClosePopup();
            var marked = ui.Marked.ToList();
            var line = ui.SelectedLine();
            if (actions.MoveMany(marked, this))
            {
                ui.Marked.Clear();
                Reload(true);
                if (line != null) ui.SelectOffset(line.Item.Offset);
                status.Text = string.Format("{0} items moved in the loaded image; save the BIOS file to keep it.", marked.Count);
                Show();
            }
            view.Focus();
        }

        private void Move(int dir)
        {
            if (actions.Reorder == null || ui.Model == null) return;
            var line = ui.SelectedLine();
            if (line == null) return;
            int offset = line.Item.Offset, page = ui.Page;
            var order = ui.MoveOrder(dir);
            if (order != null && actions.Reorder(page, order, this))
            {
                Reload(true);
                ui.SelectOffset(offset);
                status.Text = "Order saved in the loaded image; save the BIOS file to keep it.";
            }
            Show();
            view.Focus();
        }

        /// <summary>Runs a move/hide/defaults action on the selected line's item, then reloads.</summary>
        private void RunOnSelected(Func<int, Window, bool> act)
        {
            if (act == null || ui.Model == null) return;
            var line = ui.SelectedLine();
            if (line == null) return;
            var it = line.Items.FirstOrDefault(i => !i.NameIsCode) ?? line.Item;
            ui.ClosePopup();
            if (act(it.Offset, this))
            {
                Reload(true);
                ui.SelectOffset(it.Offset);
                status.Text = string.Format("F000:{0:X4} changed in the loaded image; save the BIOS file to keep it.", it.Offset);
                Show();
            }
            view.Focus();
        }

        private void EditSelected()
        {
            if (actions.EditText == null || ui.Model == null) return;
            var line = ui.SelectedLine();
            if (line == null) return;
            var it = line.Items.FirstOrDefault(i => !i.NameIsCode) ?? line.Item;
            ui.ClosePopup();
            if (actions.EditText(it.Offset, this))
            {
                Reload(true);
                status.Text = string.Format("F000:{0:X4} changed in the loaded image; save the BIOS file to keep it.", it.Offset);
            }
            view.Focus();
        }
    }
}
