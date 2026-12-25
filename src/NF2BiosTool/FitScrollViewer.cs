using System;
using System.Windows;
using System.Windows.Controls;

namespace NF2BiosTool
{
    /// <summary>
    /// Scroll host for a tab: its content fills the tab like before when there is room (star rows and grids keep working),
    /// and keeps ContentMinWidth x ContentMinHeight with scrollbars when the window is smaller than that.
    /// </summary>
    public class FitScrollViewer : ScrollViewer
    {
        public double ContentMinWidth { get; set; } = 760;
        public double ContentMinHeight { get; set; } = 420;

        public FitScrollViewer()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Focusable = false;
            SizeChanged += (s, e) => Fit();
            Loaded += (s, e) => Fit();
        }

        private void Fit()
        {
            var child = Content as FrameworkElement;
            if (child == null || ActualWidth <= 0 || ActualHeight <= 0) return;
            double w = ActualWidth, h = ActualHeight;
            bool vbar = h < ContentMinHeight, hbar = w < ContentMinWidth;
            if (vbar) w -= SystemParameters.VerticalScrollBarWidth;
            if (hbar) h -= SystemParameters.HorizontalScrollBarHeight;
            if (!vbar && h < ContentMinHeight) { vbar = true; w -= SystemParameters.VerticalScrollBarWidth; }
            if (!hbar && w < ContentMinWidth) { hbar = true; h -= SystemParameters.HorizontalScrollBarHeight; }
            double m = child.Margin.Left + child.Margin.Right, n = child.Margin.Top + child.Margin.Bottom;
            child.Width = Math.Max(Math.Max(w, ContentMinWidth) - m, 0);
            child.Height = Math.Max(Math.Max(h, ContentMinHeight) - n, 0);
        }
    }
}
