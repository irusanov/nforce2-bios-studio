using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// The real setup of an Award image: a window around AwardSetupScreen, which runs the setup program of the image itself, and AwardStartup,
    /// which runs what comes before it (the logo, the POST screen, the summary). It passes keys and clicks to them and tells what setup saved.
    /// SetupScreenWindow draws and edits the same pages. Built in code (no XAML).
    /// </summary>
    public sealed class AwardSetupScreenWindow : ThemedWindow
    {
        private readonly AwardSetupScreen screen;
        private readonly TextScreenView view = new TextScreenView();
        private readonly StartupView startupView = new StartupView();
        private readonly Viewbox picture;
        private readonly DispatcherTimer frames = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        private readonly DispatcherTimer live = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        private AwardStartup startup;
        private readonly TextBlock info = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly DockPanel header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        private readonly StackPanel bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        private readonly Border border;
        private readonly string idle;
        private readonly Viewbox splash;
        private readonly TextBlock splashText = new TextBlock { FontSize = 14, Foreground = Brushes.Silver, HorizontalAlignment = HorizontalAlignment.Center };
        private string saved = "";
        private bool fullScreen, busy, noSystem, starting, entering;    // entering: DEL was pressed
        private WindowState stateBeforeFull;

        /// <summary>staged: a Setup extension has changes that are not in the image yet, so the program doesn't show them.</summary>
        public AwardSetupScreenWindow(AwardSetupScreen screen, string title, bool staged)
        {
            this.screen = screen;
            idle = staged ? "The changes to the Setup extension that are not applied yet are not in here. Validate and apply them, then run setup again." :
                "Running the setup program of the image.";
            Title = "Real setup - " + title;
            Width = 1000;
            Height = 760;
            MinWidth = 640;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var full = CommandUi.Button("Full screen", ToggleFullScreen, "\uE740", false, "Show only the BIOS screen (F11)");
            full.Margin = new Thickness();
            DockPanel.SetDock(full, Dock.Right);
            header.Children.Add(full);
            var power = CommandUi.Button("Start up", () => StartUp("Starting the board..."), "\uE7E8", false, "Start the board from the beginning: logo, POST screen and summary. DEL enters setup.");
            power.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(power, Dock.Left);
            header.Children.Add(power);
            var restart = CommandUi.DropDown("Restart setup", CommandUi.Menu(
                CommandUi.Item("With the values saved here", () => Restart("Restarting...", () => screen.Start())),
                CommandUi.Item("With the optimized defaults", () => Restart("Restarting with the optimized defaults...", () => screen.Restart(true))),
                CommandUi.Item("With the fail-safe defaults", () => Restart("Restarting with the fail-safe defaults...", () => screen.Restart(false)))));
            restart.HorizontalAlignment = HorizontalAlignment.Left;
            restart.Margin = new Thickness();
            header.Children.Add(restart);

            info.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            bottom.Children.Add(new ScrollViewer { Content = info, Height = 36, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var notes = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                Text = "This is the board's own code, running on this computer with the changes the image had when you opened the window. In setup, use its keys, or click " +
                    "a line; double-click opens it. Start up shows what comes before setup. F11 shows the screen alone. What you save here stays in this window: neither " +
                    "the image nor this computer changes. There is no board behind it: processor, memory, drives, temperatures and voltages are made up, and lines that " +
                    "depend on them can differ.",
            };
            notes.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            bottom.Children.Add(notes);

            splash = Splash();
            picture = new Viewbox { Child = startupView, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
            border = new Border { Background = Brushes.Black, Padding = new Thickness(6), Child = new Grid { Children = { new Viewbox { Child = view, Stretch = Stretch.Uniform }, picture, splash } } };
            var root = new DockPanel { Margin = new Thickness(10) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(border);
            Content = root;

            PreviewKeyDown += WindowKey;
            view.MouseLeftButtonDown += Click;
            Loaded += (s, e) => StartUp("Starting the board...", () => screen.StoreDefaults(true));
            frames.Tick += (s, e) => ShowStartup();
            live.Tick += (s, e) => GoOn();
            live.Start();
            Closed += (s, e) => { live.Stop(); PowerOff(); };
        }

        private void Run(Action action)
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try { action(); }
            finally { Mouse.OverrideCursor = null; }
            ShowScreen();
            view.Focus();
        }

        /// <summary>Between two keys setup runs on as on the board: the clock goes on and the lines of the sensors are drawn again.</summary>
        private void GoOn()
        {
            if (busy || startup != null || WindowState == WindowState.Minimized) return;
            if (screen.Idle()) ShowScreen();
        }

        private void ShowScreen()
        {
            view.Screen = screen.Draw();
            view.InvalidateVisual();
            if (screen.Ended)
            {
                saved = string.Join("  ", screen.SavedChanges.Select(c => string.Format("{0:X2}h {1:X2}>{2:X2}", c.Item1, c.Item2, c.Item3)));
                StartUp(saved == "" ? "Nothing was changed. Restarting..." : "The values are saved. Restarting...");
                return;
            }
            info.Text = screen.Error != null ? "The setup program stopped: " + screen.Error + " Any key starts it again."
                : saved != "" ? "Setup runs with the values you saved before. " + SavedBytes
                : idle;
            info.ToolTip = screen.ErrorDetails;
        }

        private string SavedBytes { get { return saved == "" ? "" : "CMOS bytes that changed, checksums included: " + saved; } }

        /// <summary>
        /// The board restarts: the picture of the app with a moving bar until its own code shows something, because the screen is black for
        /// a while. Then its logo or POST screen, the summary and in the end the search for a system.
        /// </summary>
        /// <param name="before">Runs first, behind the splash.</param>
        private async void StartUp(string text, Action before = null)
        {
            if (busy) return;
            PowerOff();
            ShowSplash(text);
            starting = true;
            AwardStartup next = null;
            string problem = null;
            try { next = await Prepare(() => { before?.Invoke(); return screen.Startup(); }); }
            catch (Exception ex) { problem = ex.Message; }
            busy = starting = false;
            if (!IsLoaded) return;
            header.IsEnabled = true;
            if (next == null)
            {
                Restart(text, () => screen.Start(), problem);
                return;
            }
            startup = next;
            if (entering) next.EnterSetup();               // pressed before the board ran
            if (!entering) info.Text = "The board starts. DEL enters setup, TAB switches from the logo to the POST screen.";
            info.ToolTip = null;
            frames.Start();
            view.Focus();
            try { await Task.Factory.StartNew(() => next.Run(true), TaskCreationOptions.LongRunning); }
            catch (Exception ex) { problem = ex.Message; }
            if (startup != next) return;                   // closed or started again
            ShowStartup();
            if (next.Status == AwardStartup.State.Stopped) problem = problem ?? "The startup code of the image could not go on.";
            await Prepare(() => { screen.Start(next); return next; }, 0);
            if (startup != next) return;
            PowerOff();
            ShowScreen();
            if (problem != null && screen.Error == null) info.Text = problem + " Setup was started without it.";
        }

        /// <summary>Runs work on another thread, at least for a time in ms, so that the picture can be seen.</summary>
        private static async Task<T> Prepare<T>(Func<T> work, int atLeast = 800)
        {
            var delay = Task.Delay(atLeast);
            T result = await Task.Run(work);
            await delay;
            return result;
        }

        private void ShowSplash(string text)
        {
            busy = true;
            splashText.Text = text;
            Cover(splash);
            view.Focus();                                  // a button that gets disabled would drop the focus
            header.IsEnabled = false;
            info.Text = text;
        }

        private void PowerOff()
        {
            frames.Stop();
            startup?.Stop();
            startup = null;
            entering = noSystem = false;
            Cover(null);
        }

        /// <summary>Shows the splash or the picture of the startup in place of the text screen, which keeps the focus. Null = the text screen.</summary>
        private void Cover(UIElement shown)
        {
            splash.Visibility = shown == splash ? Visibility.Visible : Visibility.Collapsed;
            picture.Visibility = shown == picture ? Visibility.Visible : Visibility.Collapsed;
            view.Opacity = shown == null ? 1 : 0;
        }

        private const string Entering = "Entering setup...";

        /// <summary>DEL. The BIOS first finishes the step it is in and setup needs a moment to start, so the splash shows that it was heard.</summary>
        private void EnterSetup()
        {
            if (entering) return;
            entering = true;
            startup?.EnterSetup();
            splashText.Text = info.Text = Entering;
            Cover(splash);
        }

        private void ShowStartup()
        {
            if (startup == null || entering) return;
            if (!startup.Visible)
            {
                if (splash.Visibility == Visibility.Visible) return;
                splashText.Text = "The board restarts itself...";     // to use what setup saved
                Cover(splash);
                return;
            }
            if (startup.Status == AwardStartup.State.NoSystem && !noSystem)
                info.Text = "This is where the board would start Windows, but the drives here are empty. Any key enters setup.";
            else if (startup.Waiting && !noSystem && startup.Status == AwardStartup.State.Running)
                info.Text = "The BIOS waits for a key, see its message. DEL enters setup.";
            noSystem = startup.Status == AwardStartup.State.NoSystem;
            if (startup.Failures.Count > 0) info.ToolTip = "Parts of the startup that could not run here:\n" + string.Join("\n", startup.Failures.Take(12));
            var frame = startup.Draw();
            Cover(frame.Picture != null ? picture : null);
            if (frame.Picture == null)
            {
                view.Screen = AwardSetupScreen.ToText(frame.Cells);
                view.InvalidateVisual();
            }
            else startupView.Show(frame);
        }

        private async void Restart(string text, Action start, string note = null)
        {
            if (busy) return;
            PowerOff();
            ShowSplash(text);
            try { await Prepare(() => { start(); return true; }, 700); }
            finally
            {
                busy = false;
                header.IsEnabled = true;
                Cover(null);
            }
            ShowScreen();
            if (note != null && screen.Error == null) info.Text = note;
            view.Focus();
        }

        private Viewbox Splash()
        {
            var body = new StackPanel { Width = 720, VerticalAlignment = VerticalAlignment.Center };
            var icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            body.Children.Add(new Image { Source = icon.Decoder.Frames.OrderByDescending(f => f.PixelWidth).First(), Width = 96, Height = 96, Margin = new Thickness(0, 0, 0, 16) });
            body.Children.Add(new TextBlock { Text = "nForce 2 BIOS Studio", FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
            body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Width = 300, Margin = new Thickness(0, 22, 0, 14) });
            body.Children.Add(splashText);
            return new Viewbox { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed, Child = new Grid { Width = 720, Height = 475, Background = Brushes.Black, Children = { body } } };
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
            if (busy || startup != null) return;
            if (screen.Error != null) { Restart("Restarting...", () => screen.Start()); return; }
            var cell = view.CellAt(e.GetPosition(view));
            bool open = e.ClickCount == 2;
            Run(() => { if (open) screen.Press(AwardSetupScreen.KeyEnter); else screen.Select((int)cell.Y, (int)cell.X); });
        }

        private void WindowKey(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.F11) { e.Handled = true; ToggleFullScreen(); return; }
            // the buttons keep their keys, while the board starts only those that press them
            bool boot = starting || startup != null;
            if (e.OriginalSource is MenuItem || e.OriginalSource is Button && (!boot || key == Key.Enter || key == Key.Space)) return;
            bool delete = boot && (key == Key.Delete || key == Key.Decimal);
            if (delete && !noSystem)
            {
                e.Handled = true;
                EnterSetup();
                return;
            }
            ushort code = delete ? AmiSetupScreen.KeyEnter : AmiSetupScreenWindow.Map(key);
            if (code == 0 || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0 && key != Key.F10) return;
            e.Handled = true;
            if (busy || entering) return;
            if (startup != null)
            {
                if (noSystem) Restart(Entering, () => screen.Start());
                else startup.Press((byte)(code >> 8));
                return;
            }
            if (screen.Error != null) Restart("Restarting...", () => screen.Start());
            else Run(() => screen.Press(code));
        }
    }

    /// <summary>A picture of the startup, 640x480, with the text the BIOS writes over it.</summary>
    internal sealed class StartupView : FrameworkElement
    {
        private const double CellWidth = 8, CellHeight = 16, Em = 14.5;
        private static readonly Typeface Face = new Typeface(new FontFamily("Consolas, Lucida Console, Courier New"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private AwardStartup.Frame frame;

        public void Show(AwardStartup.Frame next)
        {
            if (frame != null && frame.Cells.SequenceEqual(next.Cells) && frame.Picture.SequenceEqual(next.Picture)) return;
            frame = next;
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) { return new Size(AwardStartup.Width, AwardStartup.Height); }

        protected override void OnRender(DrawingContext dc)
        {
            if (frame == null) return;
            dc.DrawImage(BitmapSource.Create(AwardStartup.Width, AwardStartup.Height, 96, 96, PixelFormats.Rgb24, null, frame.Picture, AwardStartup.Width * 3),
                new Rect(0, 0, AwardStartup.Width, AwardStartup.Height));
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var brushes = Enumerable.Range(0, 16).Select(i => new SolidColorBrush(TextScreenView.ToColor((UiColor)i))).ToArray();
            for (int i = 0; i < frame.Cells.Length; i++)
            {
                byte c = (byte)frame.Cells[i];
                int color = frame.Cells[i] >> 8;
                double x = i % SetupText.Cols * CellWidth, y = i / SetupText.Cols * CellHeight;
                if ((color >> 4 & 7) != 0) dc.DrawRectangle(brushes[color >> 4 & 7], null, new Rect(x, y, CellWidth, CellHeight));
                if (c == 0 || c == 0x20 || c == 0xFF) continue;
                var text = new FormattedText(AwardSetupScreen.ToChar(c).ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, Em, brushes[color & 15], dip);
                dc.DrawText(text, new Point(x + (CellWidth - text.WidthIncludingTrailingWhitespace) / 2, y));
            }
        }
    }
}
