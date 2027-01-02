using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NF2BiosTool
{
    /// <summary>
    /// Builds the shared command parts in code: primary/secondary/icon buttons, drop-down menu buttons, menu items,
    /// section headings and bar separators. Styles come from Themes/Light.xaml (IconButton, PrimaryButton,
    /// DangerMenuItem, MenuSection, BarSeparator). Every action runs inside a try/catch that shows an error dialog.
    /// </summary>
    public static class CommandUi
    {
        // Segoe Fluent Icons / MDL2 glyphs
        public const string Undo = "\uE7A7", Redo = "\uE7A6", Folder = "\uE8B7", Refresh = "\uE72C", Save = "\uE74E",
            More = "\uE712", ChevronDown = "\uE70D", Copy = "\uE8C8", Paste = "\uE77F", Export = "\uEDE1", Import = "\uE8B5",
            Delete = "\uE74D", Add = "\uE710", Edit = "\uE70F", Up = "\uE74A", Down = "\uE74B", Play = "\uE768", Search = "\uE721",
            Check = "\uE73E", Back = "\uE7A7";

        private static Style Find(string key)
        {
            return Application.Current?.TryFindResource(key) as Style;
        }

        /// <summary>Runs an action; an exception becomes an error dialog instead of ending the program.</summary>
        public static void Run(Action act, DependencyObject owner = null, string title = "nForce2 BIOS Studio")
        {
            try { act(); }
            catch (Exception ex) { Dialogs.Error(owner != null ? Window.GetWindow(owner) : null, title, ex.Message, ex.ToString()); }
        }

        internal static object Content(string text, string glyph, bool chevron)
        {
            if (glyph == null && !chevron) return text;
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            if (glyph != null)
                p.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current?.TryFindResource("IconFont") ?? new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 13, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
            p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            if (chevron)
                p.Children.Add(new TextBlock { Text = ChevronDown, FontFamily = (FontFamily)Application.Current?.TryFindResource("IconFont") ?? new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 9, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 2, 0, 0), Opacity = 0.7 });
            return p;
        }

        /// <summary>A text button; primary = the tab's commit action (filled blue).</summary>
        public static Button Button(string text, Action act, string glyph = null, bool primary = false, string tip = null)
        {
            var b = new Button { Content = Content(text, glyph, false), ToolTip = tip };
            if (primary) { var st = Find("PrimaryButton"); if (st != null) b.Style = st; }
            b.Click += (s, e) => Run(act, b);
            return b;
        }

        /// <summary>A square ghost button holding one glyph; the tip names it.</summary>
        public static Button Icon(string glyph, string tip, Action act)
        {
            var b = new Button { Content = glyph, ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            var st = Find("IconButton");
            if (st != null) b.Style = st;
            b.Click += (s, e) => Run(act, b);
            return b;
        }

        /// <summary>A button with a chevron that opens a menu below itself.</summary>
        public static Button DropDown(string text, ContextMenu menu, string glyph = null, bool ghost = false)
        {
            var b = new Button { Content = Content(text, glyph, true), ContextMenu = menu };
            if (ghost) { var st = Find("GhostButton"); if (st != null) b.Style = st; }
            Attach(b, menu);
            return b;
        }

        /// <summary>Makes a button open its menu on click (left button) below itself.</summary>
        public static void Attach(Button b, ContextMenu menu)
        {
            b.ContextMenu = menu;
            b.Click += (s, e) =>
            {
                menu.PlacementTarget = b;
                menu.Placement = PlacementMode.Bottom;
                menu.VerticalOffset = 2;
                menu.IsOpen = true;
            };
        }

        public static ContextMenu Menu(params object[] items)
        {
            var m = new ContextMenu();
            foreach (var i in items) if (i != null) m.Items.Add(i);
            return m;
        }

        public static MenuItem Item(string header, Action act, string gesture = null, bool danger = false, string tip = null)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", ToolTip = tip };
            if (danger) { var st = Find("DangerMenuItem"); if (st != null) mi.Style = st; }
            if (act != null) mi.Click += (s, e) => { e.Handled = true; Run(act, mi); };
            return mi;
        }

        /// <summary>A menu heading (upper case, grey, not clickable).</summary>
        public static MenuItem Section(string header)
        {
            var mi = new MenuItem { Header = header.ToUpperInvariant() };
            var st = Find("MenuSection");
            if (st != null) mi.Style = st;
            return mi;
        }

        public static Separator Sep()
        {
            return new Separator();
        }

        /// <summary>A thin vertical rule between groups in a command bar.</summary>
        public static Border BarSeparator()
        {
            var b = new Border();
            var st = Application.Current?.TryFindResource("BarSeparator") as Style;
            if (st != null) b.Style = st;
            else { b.Width = 1; b.Height = 20; b.Margin = new Thickness(4, 0, 10, 6); b.Background = Theme.Brush("BorderDefault"); }
            return b;
        }
    }

    /// <summary>XAML-friendly drop-down button: set Text (and optionally Glyph) and a ContextMenu; a click opens the menu below.</summary>
    public class DropDownButton : Button
    {
        public string Text { get; set; }
        public string Glyph { get; set; }

        public DropDownButton()
        {
            SetResourceReference(StyleProperty, typeof(Button));
        }

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            var icons = (FontFamily)Application.Current?.TryFindResource("IconFont") ?? new FontFamily("Segoe MDL2 Assets");
            if (!string.IsNullOrEmpty(Glyph))
                p.Children.Add(new TextBlock { Text = Glyph, FontFamily = icons, FontSize = 13, FontWeight = FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
            p.Children.Add(new TextBlock { Text = Text ?? "", VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(new TextBlock { Text = CommandUi.ChevronDown, FontFamily = icons, FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 2, 0, 0), Opacity = 0.7 });
            Content = p;
        }

        protected override void OnClick()
        {
            base.OnClick();
            if (ContextMenu == null) return;
            ContextMenu.PlacementTarget = this;
            ContextMenu.Placement = PlacementMode.Bottom;
            ContextMenu.VerticalOffset = 2;
            ContextMenu.IsOpen = true;
        }
    }
}
