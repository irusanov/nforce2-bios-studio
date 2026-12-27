using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NF2BiosTool
{
    /// <summary>
    /// Makes the column dividers of a DataGrid work. While a table has star columns, WPF gives a dragged column only the
    /// room it can take from the others, so nothing moves in a table that already scrolls sideways, and a column never gets
    /// narrower than the minimum of its first layout. App registers Begin for every column header: from the first drag on,
    /// the columns keep the widths they have on screen, and the user sizes them freely.
    /// </summary>
    internal static class ColumnResize
    {
        private const double MinWidth = 36;

        /// <summary>PreviewMouseLeftButtonDown class handler for DataGridColumnHeader (see App). Runs before WPF starts the resize.</summary>
        public static void Begin(object sender, MouseButtonEventArgs e)
        {
            var header = (DataGridColumnHeader)sender;
            if (Up<Thumb>(e.OriginalSource as DependencyObject, header) == null) return;
            var grid = Up<DataGrid>(header, null);
            if (grid == null) return;
            // read all widths first: setting one can move the others; star columns first, so the rest no longer give way to them
            var widths = grid.Columns.Where(c => c.Visibility == Visibility.Visible)
                .Select(c => new { Column = c, Width = c.ActualWidth }).OrderBy(x => x.Column.Width.IsStar ? 0 : 1).ToList();
            foreach (var x in widths) x.Column.Width = new DataGridLength(x.Width);
            foreach (var x in widths)
                if (x.Column.CanUserResize && x.Column.MinWidth > MinWidth) x.Column.MinWidth = MinWidth;
        }

        /// <summary>The nearest T from d up, d included; null when there is none before stop.</summary>
        private static T Up<T>(DependencyObject d, DependencyObject stop) where T : DependencyObject
        {
            for (; d != null && d != stop; d = d is Visual ? VisualTreeHelper.GetParent(d) : null)
                if (d is T found) return found;
            return null;
        }
    }
}
