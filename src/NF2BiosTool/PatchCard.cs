using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NF2BiosTool
{
    /// <summary>State of a patch for the open image: sets the badge of its card.</summary>
    public enum PatchStatus { None, Available, NotReady, Update, Applied, Unavailable }

    /// <summary>
    /// A card of the BIOS patches page: title (Header), badge (Status), one-line Summary, current State, and the actions
    /// (Content) at the bottom edge. The long description (Details) and the uncut State open in a popup from the info
    /// button, so cards stay the same height. Template in Themes/Controls.xaml.
    /// </summary>
    public class PatchCard : HeaderedContentControl
    {
        public static readonly DependencyProperty SummaryProperty = Register("Summary", typeof(string), "");
        public static readonly DependencyProperty DetailsProperty = Register("Details", typeof(string), "");
        public static readonly DependencyProperty StateProperty = Register("State", typeof(string), "");
        public static readonly DependencyProperty StatusProperty = Register("Status", typeof(PatchStatus), PatchStatus.None);
        public static readonly DependencyProperty StateMaxHeightProperty = Register("StateMaxHeight", typeof(double), 48.0);
        public static readonly DependencyProperty IsDetailsOpenProperty = Register("IsDetailsOpen", typeof(bool), false);

        public string Summary { get { return (string)GetValue(SummaryProperty); } set { SetValue(SummaryProperty, value); } }
        public string Details { get { return (string)GetValue(DetailsProperty); } set { SetValue(DetailsProperty, value); } }
        public string State { get { return (string)GetValue(StateProperty); } set { SetValue(StateProperty, value); } }
        public PatchStatus Status { get { return (PatchStatus)GetValue(StatusProperty); } set { SetValue(StatusProperty, value); } }
        /// <summary>Height the state text may take on the card (three lines by default); the popup shows all of it.</summary>
        public double StateMaxHeight { get { return (double)GetValue(StateMaxHeightProperty); } set { SetValue(StateMaxHeightProperty, value); } }
        public bool IsDetailsOpen { get { return (bool)GetValue(IsDetailsOpenProperty); } set { SetValue(IsDetailsOpenProperty, value); } }

        public PatchCard()
        {
            Focusable = false;
        }

        private static DependencyProperty Register(string name, Type type, object value)
        {
            return DependencyProperty.Register(name, type, typeof(PatchCard), new PropertyMetadata(value));
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && IsDetailsOpen)
            {
                IsDetailsOpen = false;
                e.Handled = true;
            }
            base.OnPreviewKeyDown(e);
        }
    }

    /// <summary>
    /// Lays cards out in as many equal columns as fit (up to MaxColumns) and gives every card the height of the tallest.
    /// Children with FullRow="True" (section headings) take a row of their own at their own height.
    /// </summary>
    public class CardGrid : Panel
    {
        public static readonly DependencyProperty FullRowProperty = DependencyProperty.RegisterAttached(
            "FullRow", typeof(bool), typeof(CardGrid), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

        public static bool GetFullRow(DependencyObject o) { return (bool)o.GetValue(FullRowProperty); }
        public static void SetFullRow(DependencyObject o, bool value) { o.SetValue(FullRowProperty, value); }

        public double MinCardWidth { get; set; } = 300;
        public int MaxColumns { get; set; } = 3;
        public double Gap { get; set; } = 12;

        private double cardHeight;

        private int Columns(double width)
        {
            return Math.Max(1, Math.Min(MaxColumns, (int)((width + Gap) / (MinCardWidth + Gap))));
        }

        private double CardWidth(double width)
        {
            int n = Columns(width);
            return Math.Max(0, (width - (n - 1) * Gap) / n);
        }

        protected override Size MeasureOverride(Size available)
        {
            double width = double.IsInfinity(available.Width) ? MaxColumns * (MinCardWidth + Gap) - Gap : available.Width;
            double card = CardWidth(width);
            cardHeight = 0;
            foreach (UIElement child in InternalChildren)
            {
                bool full = GetFullRow(child);
                child.Measure(new Size(full ? width : card, double.PositiveInfinity));
                if (!full) cardHeight = Math.Max(cardHeight, child.DesiredSize.Height);
            }
            return new Size(width, Place(width, false));
        }

        protected override Size ArrangeOverride(Size final)
        {
            Place(final.Width, true);
            return final;
        }

        /// <summary>Walks the rows; returns the total height.</summary>
        private double Place(double width, bool arrange)
        {
            int columns = Columns(width), column = 0;
            double card = CardWidth(width), y = 0, bottom = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child.Visibility == Visibility.Collapsed) continue;
                if (GetFullRow(child))
                {
                    if (column > 0) { y += cardHeight + Gap; column = 0; }
                    if (arrange) child.Arrange(new Rect(0, y, width, child.DesiredSize.Height));
                    y += child.DesiredSize.Height;
                    bottom = y;
                    continue;
                }
                if (arrange) child.Arrange(new Rect(column * (card + Gap), y, card, cardHeight));
                bottom = y + cardHeight;
                if (++column == columns) { column = 0; y += cardHeight + Gap; }
            }
            return bottom;
        }
    }
}
