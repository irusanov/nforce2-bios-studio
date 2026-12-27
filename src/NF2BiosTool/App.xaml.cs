using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;

namespace NF2BiosTool
{
    public partial class App : Application
    {
        private void Application_Startup(object sender, StartupEventArgs e)
        {
            // design-system tokens (light or dark, as last chosen) and the embedded fonts, before the first window loads
            var mode = ThemeMode.Light;
            try
            {
                var s = new StudioSettings();
                s.Load();
                if (string.Equals(s.Theme, "Dark", StringComparison.OrdinalIgnoreCase)) mode = ThemeMode.Dark;
            }
            catch (Exception) { }   // unreadable settings: light theme; the main window reports the file
            Theme.Install(this, mode);

            // every window (the XAML ones and the code-built dialogs) gets the theme's background, text colour and font,
            // unless it sets its own
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(ThemeWindow));
            // rounded cards clip their content to the rounded corners (Border does not do that by itself)
            EventManager.RegisterClassHandler(typeof(Border), FrameworkElement.LoadedEvent, new RoutedEventHandler(RoundClip.Attach));
            // dragging a column divider works in every table, also in one that is wider than its place
            EventManager.RegisterClassHandler(typeof(DataGridColumnHeader), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(ColumnResize.Begin));
        }

        private static void ThemeWindow(object sender, RoutedEventArgs e)
        {
            var w = sender as Window;
            if (w == null || !ReferenceEquals(e.OriginalSource, w)) return;
            // resource references (not the brush objects), so a theme switch always reaches the window background
            if (w.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue)
                w.SetResourceReference(Control.BackgroundProperty, "WindowBrush");
            if (w.ReadLocalValue(Control.ForegroundProperty) == DependencyProperty.UnsetValue)
                w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            if (w.ReadLocalValue(Control.FontFamilyProperty) == DependencyProperty.UnsetValue)
                w.FontFamily = (FontFamily)w.TryFindResource("UiFont") ?? w.FontFamily;
            if (w.ReadLocalValue(Control.FontSizeProperty) == DependencyProperty.UnsetValue)
                w.FontSize = (double)(w.TryFindResource("UiFontSize") ?? 13.0);
            if (w.Icon == null && AppIcon != null) w.Icon = AppIcon;
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            w.UseLayoutRounding = true;
            ApplyChrome(w);
        }

        private static ImageSource appIcon;
        private static bool appIconTried;

        /// <summary>The nForce2 BIOS Studio icon (Assets/app.ico, all sizes), or null if it can't be loaded. Every window gets it.</summary>
        public static ImageSource AppIcon
        {
            get
            {
                if (!appIconTried)
                {
                    appIconTried = true;
                    try
                    {
                        var frame = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
                        frame.Freeze();
                        appIcon = frame;
                    }
                    catch (Exception) { appIcon = null; }   // missing resource: windows keep the default icon
                }
                return appIcon;
            }
        }

        /// <summary>Themed title bar and frame (WindowChrome + ChromeWindowTemplate). Borderless windows (message dialogs) keep their own.</summary>
        private static void ApplyChrome(Window w)
        {
            if (w.WindowStyle == WindowStyle.None || w.AllowsTransparency || WindowChrome.GetWindowChrome(w) != null) return;
            // the main window draws its own 48 px header (logo, file, actions) as the title bar; the others get a 36 px one
            bool shell = w is MainWindow;
            var template = w.TryFindResource(shell ? "ShellWindowTemplate" : "ChromeWindowTemplate") as ControlTemplate;
            if (template == null) return;
            bool resizable = w.ResizeMode == ResizeMode.CanResize || w.ResizeMode == ResizeMode.CanResizeWithGrip;
            WindowChrome.SetWindowChrome(w, new WindowChrome
            {
                CaptionHeight = shell ? 48 : 36,
                ResizeBorderThickness = resizable ? new Thickness(6) : new Thickness(0),
                GlassFrameThickness = new Thickness(0, 0, 0, 1),   // keeps the system shadow (and rounded corners on Windows 11)
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            });
            w.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (s, a) => SystemCommands.CloseWindow(w)));
            w.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (s, a) => SystemCommands.MinimizeWindow(w)));
            w.CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (s, a) => SystemCommands.MaximizeWindow(w)));
            w.CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (s, a) => SystemCommands.RestoreWindow(w)));
            w.Template = template;
            w.ApplyTemplate();
            if (resizable) ThemedWindow.FitMaximizedToWorkArea(w);
            if (w.Owner != null)
            {
                // dialogs: no minimize (an owned window minimizes on its own, away from its owner)
                var min = template.FindName("MinButton", w) as UIElement;
                if (min != null) min.Visibility = Visibility.Collapsed;
            }
        }

        private void Application_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            try { Dialogs.Error(null, "Unexpected error", e.Exception.Message, e.Exception.ToString()); }
            catch { MessageBox.Show(e.Exception.ToString(), "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }
}
