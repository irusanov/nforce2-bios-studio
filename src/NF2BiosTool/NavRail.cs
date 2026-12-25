using System.Windows;

namespace NF2BiosTool
{
    /// <summary>The main window's left rail: IsCompact (inherited) hides the labels and section headings of its items.</summary>
    public static class NavRail
    {
        public static readonly DependencyProperty IsCompactProperty = DependencyProperty.RegisterAttached(
            "IsCompact", typeof(bool), typeof(NavRail), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

        public static bool GetIsCompact(DependencyObject o) { return (bool)o.GetValue(IsCompactProperty); }
        public static void SetIsCompact(DependencyObject o, bool value) { o.SetValue(IsCompactProperty, value); }
    }
}
