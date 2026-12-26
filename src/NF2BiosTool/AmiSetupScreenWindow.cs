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
    /// <summary>
    /// The setup screen of an AMI image: a window around AmiSetupScreen, which runs the setup program of the image itself. It passes
    /// keys and clicks to it, jumps to a page, and says which line of which page is selected. Built in code (no XAML).
    /// </summary>
    public sealed class AmiSetupScreenWindow : ThemedWindow
    {
        private readonly AmiSetupScreen screen;
        private readonly TextScreenView view = new TextScreenView();
        private readonly ComboBox pageBox = new ComboBox { Width = 280, Margin = new Thickness(8, 0, 8, 0) };
        private readonly TextBlock info = new TextBlock { FontFamily = Theme.MonoFont, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly DockPanel header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        private readonly StackPanel bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        private readonly Border border;
        private readonly Button edit;
        private bool filling, fullScreen;
        private WindowState stateBeforeFull;

        /// <summary>The page and line to go to in the editor when the window closes, by number; -1 = none.</summary>
        public int EditPage { get; private set; } = -1;
        public int EditLine { get; private set; } = -1;

        public AmiSetupScreenWindow(AmiSetupScreen screen, string title)
        {
            this.screen = screen;
            Title = "BIOS setup screen - " + title;
            Width = 1000;
            Height = 760;
            MinWidth = 640;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var full = CommandUi.Button("Full screen", ToggleFullScreen, "\uE740", false, "Show only the BIOS screen (F11)");
            full.Margin = new Thickness();
            DockPanel.SetDock(full, Dock.Right);
            header.Children.Add(full);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(new TextBlock { Text = "Page", VerticalAlignment = VerticalAlignment.Center });
            left.Children.Add(pageBox);
            edit = CommandUi.Button("Edit this line", EditLineAndClose, null, false, "Close this window and select the line in the Setup editor (F2)");
            edit.Margin = new Thickness(0, 0, 8, 0);
            left.Children.Add(edit);
            var restart = CommandUi.DropDown("Restart", CommandUi.Menu(
                CommandUi.Item("With the optimal defaults", () => Run(() => screen.Restart(true))),
                CommandUi.Item("With the fail-safe defaults", () => Run(() => screen.Restart(false)))));
            restart.Margin = new Thickness();
            left.Children.Add(restart);
            header.Children.Add(left);

            info.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            bottom.Children.Add(info);
            var notes = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                Text = "This is the setup program of the image, running in the tool with your changes in it. Use its keys, or click a line; double-click opens it. " +
                    "F2 goes to the line in the Setup editor, F11 shows the screen alone. What you set here changes nothing in the image. " +
                    "There is no board behind it, so temperatures, voltages, memory, processor and drives are not real, and the pages that list boot drives stay hidden.",
            };
            notes.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            bottom.Children.Add(notes);

            border = new Border { Background = Brushes.Black, Padding = new Thickness(6), Child = new Viewbox { Child = view, Stretch = Stretch.Uniform } };
            var root = new DockPanel { Margin = new Thickness(10) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(border);
            Content = root;

            var unused = screen.Setup.UnusedPages;
            pageBox.DisplayMemberPath = "Value";
            pageBox.SelectedValuePath = "Key";
            pageBox.ItemsSource = screen.Setup.Pages.Where(p => !unused.Contains(p)).Select(p => new KeyValuePair<AmiSetupPage, string>(p, p.Title)).ToList();
            pageBox.SelectionChanged += (s, e) =>
            {
                if (filling || pageBox.SelectedValue == null) return;
                var page = (AmiSetupPage)pageBox.SelectedValue;
                Run(() => screen.Open(page, null));
                AmiSetupLine line;
                if (screen.CurrentPage(out line) != page) info.Text = page.Title + " can't be opened here: its menu entry is hidden, by its own switch or by BIOS code that misses the hardware.";
            };
            PreviewKeyDown += WindowKey;
            view.MouseLeftButtonDown += Click;
            Loaded += (s, e) => view.Focus();
            ShowScreen();
        }

        private void Run(Action action)
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try { action(); }
            finally { Mouse.OverrideCursor = null; }
            ShowScreen();
            view.Focus();
        }

        private void ShowScreen()
        {
            AmiSetupLine line;
            var page = screen.CurrentPage(out line);
            view.Screen = screen.Draw();
            view.InvalidateVisual();
            filling = true;
            pageBox.SelectedValue = page;
            filling = false;
            edit.IsEnabled = page != null;
            info.Text = screen.Error != null ? "The setup program stopped: " + screen.Error + " Any key starts it again."
                : screen.Ended ? "Setup was left. Any key starts it again, with the values you saved."
                : page == null ? "" : page.Title + (line == null ? "" : "  /  " + AmiSetup.LineName(line) + (line.Item != null && line.Item.Fields.Count > 0 ? "    CMOS " + line.Item.CmosText : ""));
        }

        private void EditLineAndClose()
        {
            AmiSetupLine line;
            var page = screen.CurrentPage(out line);
            if (page == null) return;
            EditPage = screen.Setup.Pages.IndexOf(page);
            EditLine = line == null ? -1 : page.Lines.IndexOf(line);
            Close();
        }

        private void ToggleFullScreen()
        {
            fullScreen = !fullScreen;
            header.Visibility = bottom.Visibility = fullScreen ? Visibility.Collapsed : Visibility.Visible;
            ((DockPanel)Content).Margin = new Thickness(fullScreen ? 0 : 10);
            border.Padding = new Thickness(fullScreen ? 0 : 6);
            if (fullScreen) { stateBeforeFull = WindowState; WindowState = WindowState.Maximized; }
            else WindowState = stateBeforeFull;
            view.Focus();
        }

        private void Click(object sender, MouseButtonEventArgs e)
        {
            view.Focus();
            if (screen.Ended || screen.Error != null) { Run(screen.Start); return; }
            int row = (int)view.CellAt(e.GetPosition(view)).Y;
            bool open = e.ClickCount == 2;
            Run(() => { if (open) screen.Press(AmiSetupScreen.KeyEnter); else screen.SelectRow(row); });
        }

        private void WindowKey(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.F11) { e.Handled = true; ToggleFullScreen(); return; }
            if (key == Key.F2) { e.Handled = true; EditLineAndClose(); return; }
            // the page list and the buttons keep their keys
            if (e.OriginalSource is ComboBox || e.OriginalSource is ComboBoxItem || e.OriginalSource is Button || e.OriginalSource is MenuItem) return;
            ushort code = Map(key);
            if (code == 0 || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0 && key != Key.F10) return;
            e.Handled = true;
            Run(() => { if (screen.Ended || screen.Error != null) screen.Start(); else screen.Press(code); });
        }

        /// <summary>The scan code and character INT 16h gives for a key, 0 for a key setup has no use for.</summary>
        private static ushort Map(Key key)
        {
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            switch (key)
            {
                case Key.Up: return AmiSetupScreen.KeyUp;
                case Key.Down: return AmiSetupScreen.KeyDown;
                case Key.Left: return AmiSetupScreen.KeyLeft;
                case Key.Right: return AmiSetupScreen.KeyRight;
                case Key.Enter: return AmiSetupScreen.KeyEnter;
                case Key.Escape: return AmiSetupScreen.KeyEscape;
                case Key.Home: return 0x4700;
                case Key.End: return 0x4F00;
                case Key.PageUp: return 0x4900;
                case Key.PageDown: return 0x5100;
                case Key.Tab: return (ushort)(shift ? 0x0F00 : 0x0F09);
                case Key.Back: return 0x0E08;
                case Key.Space: return 0x3920;
                case Key.Add: case Key.OemPlus: return 0x4E2B;
                case Key.Subtract: case Key.OemMinus: return 0x4A2D;
            }
            if (key == Key.F3) return 0; // changes the colours, which tell where the selected line is
            if (key >= Key.F1 && key <= Key.F10) return (ushort)(0x3B00 + (key - Key.F1 << 8));
            char c = key >= Key.D0 && key <= Key.D9 ? (char)('0' + (key - Key.D0)) : key >= Key.NumPad0 && key <= Key.NumPad9 ? (char)('0' + (key - Key.NumPad0)) :
                key >= Key.A && key <= Key.Z ? (char)('a' + (key - Key.A)) : '\0';
            int scan = c == '\0' ? -1 : KeyRows.IndexOf(c);
            return scan < 0 ? (ushort)0 : (ushort)(scan + 2 << 8 | (shift ? char.ToUpperInvariant(c) : c));
        }

        /// <summary>The characters in scan code order from 02h; blanks are keys without a letter or digit.</summary>
        private const string KeyRows = "1234567890    qwertyuiop    asdfghjkl     zxcvbnm";
    }
}
