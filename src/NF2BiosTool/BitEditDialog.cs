using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NF2BiosTool
{
    /// <summary>
    /// Bit editor in the style of RWEverything's register edit: per byte a bordered table with the address and a hex box,
    /// bit numbers 7..0 and clickable bit values (1 in green). Up to four bytes per line. Optional named bit fields are
    /// tinted in the number strip and decoded live below (used for the S2K fields of a ROMSIP FID entry).
    /// </summary>
    public sealed class BitEditDialog : ThemedWindow
    {
        /// <summary>A named bit field: byte index in the edited block, lowest bit, width (may run into the next bytes, little endian); Format turns the raw value into text.</summary>
        public sealed class Field
        {
            public string Name { get; set; }
            public int Byte { get; set; }
            public int Shift { get; set; }
            public int Width { get; set; }
            public Func<int, string> Format { get; set; }
            public Color Tint { get; set; }
            /// <summary>Heading this field is listed under (fields keep their order inside a group).</summary>
            public string Group { get; set; }
        }

        // design-system tokens (live: they follow the light/dark theme)
        private static Brush OneBrush { get { return Theme.Brush("SuccessText"); } }
        private static Brush ZeroBrush { get { return Theme.Brush("TextDisabled"); } }
        private static Brush ShadeA { get { return Theme.Brush("Subtle"); } }
        private static Brush ShadeB { get { return Theme.Brush("Hover"); } }
        private static Brush Changed { get { return Theme.Brush("DiffEditedBg"); } }
        private static Brush Line { get { return Theme.Brush("BorderSubtle"); } }
        private static Brush Frame { get { return Theme.Brush("BorderDefault"); } }
        private static Brush HoverBack { get { return Theme.Brush("Hover"); } }
        private const double BitWidth = 28;
        private static readonly FontFamily Mono = Theme.MonoFont;

        private readonly byte[] original, value;
        private readonly bool[] readOnly;
        private readonly TextBlock[,] bitText;
        private readonly Border[,] bitCell;
        private readonly bool[,] hovered;
        private readonly TextBox[] hex;
        private readonly IList<Field> fields;
        private readonly List<TextBlock> fieldValues = new List<TextBlock>();
        private bool updating;

        /// <summary>The edited bytes after Done (null when cancelled).</summary>
        public byte[] Result { get; private set; }

        /// <param name="labels">Caption above each byte, e.g. "86h".</param>
        /// <param name="locked">Bytes that may not change (signature).</param>
        public BitEditDialog(string title, byte[] bytes, string[] labels, bool[] locked = null, IList<Field> fields = null, string note = null)
        {
            Title = title;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            original = (byte[])bytes.Clone();
            value = (byte[])bytes.Clone();
            readOnly = locked ?? new bool[bytes.Length];
            this.fields = fields ?? new List<Field>();
            int n = bytes.Length;
            bitText = new TextBlock[n, 8];
            bitCell = new Border[n, 8];
            hovered = new bool[n, 8];
            hex = new TextBox[n];

            var root = new DockPanel { Margin = new Thickness(14) };
            var buttons = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            var done = new Button { Content = "Done", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 0, 8) };
            done.Click += (s, e) => { if (!CommitHex()) return; Result = value; DialogResult = true; };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 0, 8) };
            var reset = new Button { Content = "Reset", MinWidth = 90, Margin = new Thickness(0), ToolTip = "Back to the values this window opened with" };
            reset.Click += (s, e) => { Array.Copy(original, value, n); Refresh(); };
            buttons.Children.Add(done);
            buttons.Children.Add(cancel);
            buttons.Children.Add(reset);
            DockPanel.SetDock(buttons, Dock.Right);
            root.Children.Add(buttons);

            // Ivan: bits on two lines (four bytes each), notes wrap to that width, the field list under them, one field per row.
            int perLine = Math.Min(n, 4);
            double bodyWidth = perLine * (8 * BitWidth + 2 + 10) - 10;
            var body = new StackPanel { Width = Math.Max(bodyWidth, 260) };
            var muted = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.Gray;
            if (note != null) body.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), Foreground = muted });
            for (int line = 0; line * perLine < n; line++)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
                for (int b = line * perLine; b < Math.Min(n, line * perLine + perLine); b++) row.Children.Add(ByteBlock(b, labels != null && b < labels.Length ? labels[b] : ""));
                body.Children.Add(row);
            }
            if (this.fields.Count > 0)
            {
                // the decoded fields as a bordered table: Field | Bits | Value, group headings as shaded rows
                var table = new Grid();
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                int r = 0;
                Action<UIElement, int, int, Brush> cell = (child, row, col, back) =>
                {
                    var c = new Border { Child = child, Background = back, BorderBrush = Line, Padding = new Thickness(10, 4, 10, 4),
                        BorderThickness = new Thickness(0, row == 0 ? 0 : 1, col < 2 ? 1 : 0, 0) };
                    Grid.SetRow(c, row); Grid.SetColumn(c, col);
                    table.Children.Add(c);
                };
                Func<string, TextBlock> head = t => new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, Foreground = muted, FontSize = 11.5 };
                table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cell(head("Field"), r, 0, ShadeA); cell(head("Bits"), r, 1, ShadeA); cell(head("Value"), r, 2, ShadeA);
                r++;
                string group = null;
                foreach (var f in this.fields)
                {
                    if (f.Group != null && f.Group != group)
                    {
                        group = f.Group;
                        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        var g = new Border { Background = ShadeA, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 5, 10, 5),
                            Child = new TextBlock { Text = group, FontWeight = FontWeights.SemiBold } };
                        Grid.SetRow(g, r++);
                        Grid.SetColumnSpan(g, 3);
                        table.Children.Add(g);
                    }
                    table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var sw = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = Theme.Tint(f.Tint), BorderBrush = Frame,
                        BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    var name = new StackPanel { Orientation = Orientation.Horizontal };
                    name.Children.Add(sw);
                    name.Children.Add(new TextBlock { Text = f.Name, VerticalAlignment = VerticalAlignment.Center });
                    int lo = f.Byte * 8 + f.Shift, hi = lo + f.Width - 1;
                    Func<int, string> lab = k => labels != null && k < labels.Length ? labels[k] : "byte " + k;
                    string where = hi / 8 == lo / 8
                        ? lab(lo / 8) + " " + (hi == lo ? (lo % 8).ToString() : string.Format("{0}:{1}", hi % 8, lo % 8))
                        : string.Format("{0}.{1} – {2}.{3}", lab(lo / 8), lo % 8, lab(hi / 8), hi % 8);
                    var bits = new TextBlock { Text = where, FontFamily = Mono, Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
                    var val = new TextBlock { FontFamily = Mono, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    fieldValues.Add(val);
                    cell(name, r, 0, null); cell(bits, r, 1, null); cell(val, r, 2, null);
                    r++;
                }
                body.Children.Add(new Border { BorderBrush = Frame, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                    Background = Theme.Brush("Surface"), Child = table, Margin = new Thickness(0, 2, 0, 0) });
            }
            root.Children.Add(body);
            Content = root;
            Refresh();
            Loaded += (s, e) => { var first = hex.FirstOrDefault(h => h.IsEnabled); first?.Focus(); first?.SelectAll(); };
        }

        /// <summary>One byte as a small bordered table: header (address + hex box), bit numbers 7..0 (tinted by field),
        /// clickable bit values. Hairlines between all cells.</summary>
        private UIElement ByteBlock(int b, string label)
        {
            var g = new Grid();
            for (int c = 0; c < 8; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BitWidth) });
            for (int r = 0; r < 3; r++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new DockPanel { LastChildFill = false };
            header.Children.Add(new TextBlock { Text = label, FontFamily = Mono, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var box = new TextBox { FontFamily = Mono, MaxLength = 2, Width = 52, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = !readOnly[b],
                Padding = new Thickness(2, 1, 2, 1), ToolTip = readOnly[b] ? "Read-only" : "Hex value; Enter or leaving the box applies it" };
            DockPanel.SetDock(box, Dock.Right);
            header.Children.Add(box);
            var head = new Border { Background = ShadeA, BorderBrush = Frame, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 5, 5, 5),
                CornerRadius = new CornerRadius(5, 5, 0, 0), Child = header };
            Grid.SetColumnSpan(head, 8);
            g.Children.Add(head);

            for (int c = 0; c < 8; c++)
            {
                int bit = 7 - c;
                int abs = b * 8 + bit;
                var field = fields.FirstOrDefault(f => abs >= f.Byte * 8 + f.Shift && abs < f.Byte * 8 + f.Shift + f.Width);
                var num = new Border
                {
                    Background = field != null ? Theme.Tint(field.Tint) : null, BorderBrush = Line, Height = 22,
                    BorderThickness = new Thickness(0, 0, c < 7 ? 1 : 0, 1),
                    Child = new TextBlock { Text = bit.ToString(), FontFamily = Mono, FontSize = 11.5, Foreground = field != null ? Theme.Brush("TextPrimary") : Theme.Brush("TextMuted"),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    ToolTip = field != null ? field.Name : null,
                };
                Grid.SetRow(num, 1);
                Grid.SetColumn(num, c);
                g.Children.Add(num);
                var t = new TextBlock { FontFamily = Mono, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var cell = new Border { Height = 28, Child = t, Cursor = readOnly[b] ? Cursors.Arrow : Cursors.Hand, BorderBrush = Line,
                    BorderThickness = new Thickness(0, 0, c < 7 ? 1 : 0, 0),
                    CornerRadius = new CornerRadius(0, 0, c == 7 ? 5 : 0, c == 0 ? 5 : 0),
                    ToolTip = field != null ? field.Name + ", bit " + bit : "Bit " + bit };
                int bb = b, bi = bit;
                cell.MouseLeftButtonDown += (s, e) => { if (readOnly[bb]) return; value[bb] ^= (byte)(1 << bi); Refresh(); e.Handled = true; };
                cell.MouseEnter += (s, e) => { hovered[bb, bi] = !readOnly[bb]; PaintCell(bb, bi); };
                cell.MouseLeave += (s, e) => { hovered[bb, bi] = false; PaintCell(bb, bi); };
                bitText[b, bit] = t;
                bitCell[b, bit] = cell;
                Grid.SetRow(cell, 2);
                Grid.SetColumn(cell, c);
                g.Children.Add(cell);
            }
            int bx = b;
            box.TextChanged += (s, e) => { if (!updating && box.Text.Length == 2) ApplyHex(bx); };
            box.LostKeyboardFocus += (s, e) => ApplyHex(bx);
            box.GotKeyboardFocus += (s, e) => box.SelectAll();
            hex[b] = box;
            return new Border { BorderBrush = Frame, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Background = Theme.Brush("Surface"),
                Margin = new Thickness(0, 0, 10, 0), Child = g };
        }

        private void PaintCell(int b, int bit)
        {
            bool changed = ((value[b] ^ original[b]) >> bit & 1) != 0;
            bitCell[b, bit].Background = changed ? Changed : hovered[b, bit] ? HoverBack : Brushes.Transparent;
        }

        private bool ApplyHex(int b)
        {
            if (readOnly[b]) return true;
            byte v;
            string text = hex[b].Text.Trim();
            if (!byte.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
            {
                hex[b].BorderBrush = (Brush)Application.Current?.TryFindResource("DangerBrush") ?? Brushes.Red;
                return false;
            }
            hex[b].ClearValue(Control.BorderBrushProperty);
            if (value[b] != v) { value[b] = v; Refresh(); }
            return true;
        }

        private bool CommitHex()
        {
            for (int b = 0; b < hex.Length; b++) if (!ApplyHex(b)) { hex[b].Focus(); return false; }
            return true;
        }

        private void Refresh()
        {
            updating = true;
            for (int b = 0; b < value.Length; b++)
            {
                for (int bit = 0; bit < 8; bit++)
                {
                    bool on = (value[b] >> bit & 1) != 0;
                    bitText[b, bit].Text = on ? "1" : "0";
                    bitText[b, bit].Foreground = on ? OneBrush : ZeroBrush;
                    bitText[b, bit].FontWeight = on ? FontWeights.Bold : FontWeights.Normal;
                    PaintCell(b, bit);
                }
                string h = value[b].ToString("X2");
                if (!hex[b].IsKeyboardFocused || hex[b].Text.Length == 2) hex[b].Text = h;
            }
            for (int i = 0; i < fields.Count && i < fieldValues.Count; i++)
            {
                var f = fields[i];
                int raw = 0;
                for (int k = 0; k < f.Width; k++)
                {
                    int at = f.Byte * 8 + f.Shift + k;
                    if (at / 8 < value.Length && (value[at / 8] >> (at % 8) & 1) != 0) raw |= 1 << k;
                }
                string bin = Convert.ToString(raw, 2).PadLeft(f.Width, '0');
                fieldValues[i].Text = f.Format != null ? f.Format(raw) + "  " + bin + "b" : raw + "  " + bin + "b";
            }
            updating = false;
        }
    }
}
