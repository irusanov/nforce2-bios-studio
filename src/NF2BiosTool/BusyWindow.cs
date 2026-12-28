using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace NF2BiosTool
{
    /// <summary>
    /// Runs work that takes a while on another thread. The windows of the app keep painting but take no input meanwhile, and
    /// after a moment a small window says what is going on. Work that is done sooner shows nothing. The work must not touch
    /// controls; Log and the question about packing modules tighter may be used from it.
    /// </summary>
    internal sealed class BusyWindow : ThemedWindow
    {
        private const int Delay = 150;   // ms without a window
        private bool done;
        private static int working;

        /// <summary>Work is running on another thread and may be changing the image.</summary>
        public static bool Working => working > 0;

        public static void Run(string title, string message, Action work)
        {
            Run(title, message, () => { work(); return true; });
        }

        /// <summary>The result of the work; an exception in it comes out here as it was thrown.</summary>
        public static T Run<T>(string title, string message, Func<T> work)
        {
            var app = Application.Current;
            if (app == null || !app.Dispatcher.CheckAccess()) return work();
            working++;
            try { return Wait(title, message, Task.Run(work)); }
            finally { working--; }
        }

        private static T Wait<T>(string title, string message, Task<T> task)
        {
            if (Task.WaitAny(new Task[] { task }, Delay) < 0)
            {
                var window = new BusyWindow(title, message);
                task.ContinueWith(t => window.Dispatcher.BeginInvoke(new Action(() => { window.done = true; window.Close(); })));
                window.ShowDialog();
            }
            return task.GetAwaiter().GetResult();
        }

        /// <summary>The window in front: the last one opened by the main window or by one of its windows.</summary>
        public static Window Front()
        {
            var window = Application.Current?.MainWindow;
            while (window != null)
            {
                var next = window.OwnedWindows.OfType<Window>().LastOrDefault(w => w.IsVisible);
                if (next == null) break;
                window = next;
            }
            return window;
        }

        private BusyWindow(string title, string message)
        {
            var front = Front();
            if (front != null && front.IsVisible && front != this) Owner = front;
            WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            Title = title;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            FontFamily = TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
            FontSize = 13;
            UseLayoutRounding = true;
            var body = new StackPanel { Margin = new Thickness(24, 20, 24, 22) };
            body.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush("TextPrimary"), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = message, Foreground = Theme.Brush("TextSecondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) });
            body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4 });
            Content = new Border
            {
                Background = Theme.Brush("Surface"), BorderBrush = Theme.Brush("BorderDefault"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Margin = new Thickness(20), Width = 380, Child = body,
                Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Direction = 270, Opacity = Theme.Mode == ThemeMode.Dark ? 0.5 : 0.2, Color = Color.FromRgb(0x0F, 0x17, 0x2A) },
            };
            Closing += (s, e) => e.Cancel = !done;
        }
    }
}
