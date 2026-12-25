using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NF2BiosTool
{
    /// <summary>
    /// WPF's Border rounds its own background and outline but not its child, so a child with a background (a table
    /// header row, a DataGrid, a shaded strip) paints square corners over the rounded card. App registers Attach for
    /// every Border: a Border with rounded corners clips its child to the inside of its outline. Set
    /// RoundClip.IsEnabled="False" on a Border whose child must draw outside it.
    /// </summary>
    public static class RoundClip
    {
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(RoundClip), new PropertyMetadata(true, (d, e) => Update(d as Border)));

        public static bool GetIsEnabled(DependencyObject d) { return (bool)d.GetValue(IsEnabledProperty); }
        public static void SetIsEnabled(DependencyObject d, bool value) { d.SetValue(IsEnabledProperty, value); }

        private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
            "Hooked", typeof(bool), typeof(RoundClip), new PropertyMetadata(false));

        /// <summary>Loaded class handler for Border (see App).</summary>
        public static void Attach(object sender, RoutedEventArgs e)
        {
            var b = sender as Border;
            if (b == null || !ReferenceEquals(e.OriginalSource, b)) return;
            if (!(bool)b.GetValue(HookedProperty))
            {
                b.SetValue(HookedProperty, true);
                b.SizeChanged += (s, a) => Update(b);
                var fe = b.Child as FrameworkElement;
                if (fe != null) fe.SizeChanged += (s, a) => Update(b);
            }
            Update(b);
        }

        private static bool NeedsClip(Border b)
        {
            var r = b.CornerRadius;
            // uniform corners only (a header strip rounded on top only keeps its own shape)
            return GetIsEnabled(b) && r.TopLeft >= 4 && r.TopRight == r.TopLeft && r.BottomLeft == r.TopLeft && r.BottomRight == r.TopLeft;
        }

        private static void Update(Border b)
        {
            if (b == null) return;
            var child = b.Child;
            if (child == null) return;
            if (!NeedsClip(b) || b.ActualWidth <= 0 || b.ActualHeight <= 0 || !child.IsArrangeValid)
            {
                if (!NeedsClip(b) && child.Clip != null && child.ReadLocalValue(UIElement.ClipProperty) != DependencyProperty.UnsetValue) child.ClearValue(UIElement.ClipProperty);
                return;
            }
            try
            {
                var t = b.BorderThickness;
                var inner = new Rect(t.Left, t.Top, Math.Max(0, b.ActualWidth - t.Left - t.Right), Math.Max(0, b.ActualHeight - t.Top - t.Bottom));
                Point at = child.TranslatePoint(new Point(0, 0), b);   // child's top-left inside the border
                inner.Offset(-at.X, -at.Y);
                double radius = Math.Max(0, b.CornerRadius.TopLeft - Math.Max(t.Left, t.Top) / 2);
                var clip = new RectangleGeometry(inner, radius, radius);
                clip.Freeze();
                var old = child.Clip as RectangleGeometry;
                if (old == null || old.Rect != clip.Rect || old.RadiusX != clip.RadiusX) child.Clip = clip;
            }
            catch (InvalidOperationException) { }   // not in the same visual tree yet
        }
    }
}
