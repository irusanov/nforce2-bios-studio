using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NF2BiosTool
{
    /// <summary>
    /// Base for the code-built windows (XAML windows call Prepare): turns off the Windows open/close zoom animation
    /// (DWM transitions) for the window. The theme and frame come from App.ThemeWindow.
    /// </summary>
    public class ThemedWindow : Window
    {
        public ThemedWindow()
        {
            Prepare(this);
        }

        public static void Prepare(Window w)
        {
            w.SourceInitialized += (s, e) => NoTransitions(w);
        }

        private static void NoTransitions(Window w)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                int on = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref on, sizeof(int));
            }
            catch (Exception) { }   // no DWM (very old Windows): keep the default
        }

        /// <summary>
        /// A WindowChrome window maximizes to the whole monitor plus its hidden resize border, so it hangs off the screen
        /// edges and covers the taskbar. Answering WM_GETMINMAXINFO with the monitor's work area makes it maximize exactly
        /// onto the work area (any monitor, any taskbar position, auto-hide aside).
        /// </summary>
        public static void FitMaximizedToWorkArea(Window w)
        {
            // Second line of defence: WPF's own WM_GETMINMAXINFO handling can run first and swallow the message, and then
            // the window still maximizes over the screen edges. Measure the real overhang and pad the frame by it.
            w.StateChanged += (s, e) => PadMaximized(w);
            w.SizeChanged += (s, e) => PadMaximized(w);
            w.LocationChanged += (s, e) => PadMaximized(w);

            var source = PresentationSource.FromVisual(w) as HwndSource;
            if (source != null) source.AddHook(MaxInfoHook);
            else w.SourceInitialized += (s, e) =>
            {
                var src = PresentationSource.FromVisual(w) as HwndSource;
                if (src != null) src.AddHook(MaxInfoHook);
            };
        }

        private static void PadMaximized(Window w)
        {
            var frame = w.Template != null ? w.Template.FindName("Frame", w) as FrameworkElement : null;
            if (frame == null) return;
            var pad = new Thickness(0);
            try
            {
                var source = PresentationSource.FromVisual(w) as HwndSource;
                if (w.WindowState == WindowState.Maximized && source != null && source.CompositionTarget != null)
                {
                    IntPtr hwnd = source.Handle;
                    RECT rect;
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                    IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (GetWindowRect(hwnd, out rect) && monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                    {
                        var m = source.CompositionTarget.TransformFromDevice;   // device pixels -> WPF units (DPI)
                        pad = new Thickness(
                            Math.Max(0, info.rcWork.Left - rect.Left) * m.M11,
                            Math.Max(0, info.rcWork.Top - rect.Top) * m.M22,
                            Math.Max(0, rect.Right - info.rcWork.Right) * m.M11,
                            Math.Max(0, rect.Bottom - info.rcWork.Bottom) * m.M22);
                    }
                }
            }
            catch (Exception) { }
            if (frame.Margin != pad) frame.Margin = pad;
        }

        private static IntPtr MaxInfoHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;
            try
            {
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return IntPtr.Zero;
                var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
                var mmi = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO));
                // position is relative to the monitor's top-left corner
                mmi.ptMaxPosition.X = info.rcWork.Left - info.rcMonitor.Left;
                mmi.ptMaxPosition.Y = info.rcWork.Top - info.rcMonitor.Top;
                mmi.ptMaxSize.X = info.rcWork.Right - info.rcWork.Left;
                mmi.ptMaxSize.Y = info.rcWork.Bottom - info.rcWork.Top;
                Marshal.StructureToPtr(mmi, lParam, true);
            }
            catch (Exception) { }   // keep the system's answer
            return IntPtr.Zero;     // not handled: WPF still applies MinWidth/MinHeight on top
        }

        private const int WM_GETMINMAXINFO = 0x0024;
        private const int MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
