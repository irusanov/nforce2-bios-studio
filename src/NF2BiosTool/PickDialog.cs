using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>A message and one or more labelled choice lists (built in code, no XAML).</summary>
    public sealed class PickDialog : ThemedWindow
    {
        public sealed class Choice
        {
            public string Label { get; set; }
            public List<KeyValuePair<int, string>> Items { get; } = new List<KeyValuePair<int, string>>();
            public int Selected { get; set; }
        }

        private readonly List<ComboBox> boxes = new List<ComboBox>();

        /// <summary>The picked keys, one per choice.</summary>
        public int[] Result { get; private set; }

        /// <summary>The text box's text, when the dialog has one.</summary>
        public string TextResult { get; private set; }

        public PickDialog(string title, string message, IList<Choice> choices, string okText = "OK", string textLabel = null, string text = null, int maxLength = 30)
        {
            Title = title;
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var panel = new StackPanel { Margin = new Thickness(12) };
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            foreach (var c in choices)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var label = new TextBlock { Text = c.Label, Width = 130, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(label, Dock.Left);
                row.Children.Add(label);
                var box = new ComboBox { ItemsSource = c.Items, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = c.Selected, FontFamily = Theme.MonoFont };
                if (box.SelectedIndex < 0 && c.Items.Count > 0) box.SelectedIndex = 0;
                row.Children.Add(box);
                boxes.Add(box);
                panel.Children.Add(row);
            }
            TextBox textBox = null;
            if (textLabel != null)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var label = new TextBlock { Text = textLabel, Width = 130, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(label, Dock.Left);
                row.Children.Add(label);
                textBox = new TextBox { Text = text ?? "", MaxLength = maxLength, FontFamily = Theme.MonoFont };
                row.Children.Add(textBox);
                panel.Children.Add(row);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var ok = new Button { Content = okText, MinWidth = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0) };
            ok.Click += (s, e) =>
            {
                if (boxes.Any(b => b.SelectedValue == null)) return;
                Result = boxes.Select(b => (int)b.SelectedValue).ToArray();
                TextResult = textBox != null ? textBox.Text : null;
                DialogResult = true;
            };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;
            if (textBox != null) Loaded += (s, e) => { textBox.Focus(); textBox.SelectAll(); };
        }
    }
}

namespace NF2BiosTool
{
    /// <summary>A message and a list of check boxes (built in code).</summary>
    internal sealed class RegisterReadingDialog : ThemedWindow
    {
        internal LiveLine Reading { get; private set; }

        internal RegisterReadingDialog(List<SetupItem> stock, List<LiveLine> lines)
        {
            Title = "Stock current value";
            Width = 470;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var panel = new StackPanel { Margin = new Thickness(16) };
            Content = panel;
            void Note(string label) => panel.Children.Add(new TextBlock {
                Text = label, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) });
            TextBox Field(string label)
            {
                Note(label);
                var box = new TextBox();
                panel.Children.Add(box);
                return box;
            }
            Note("Stock setting");
            var target = new ComboBox { ItemsSource = stock.Select(i => $"{i.Offset:X4}   {i.Name}").ToList() };
            panel.Children.Add(target);
            Note("Preset");
            var presets = new[]
            {
                new { Name = "Manual", Register = "", Mask = "", Cas = false },
                new { Name = "tRAS", Register = "90", Mask = "78000", Cas = false },
                new { Name = "tRCD Read", Register = "92", Mask = "F0", Cas = false },
                new { Name = "tRP", Register = "93", Mask = "F0", Cas = false },
                new { Name = "CAS Latency", Register = "B0", Mask = "70", Cas = true }
            };
            var preset = new ComboBox { ItemsSource = presets.Select(p => p.Name).ToList(), SelectedIndex = 0 };
            panel.Children.Add(preset);
            var device = Field("PCI device (decimal, bus 0)");
            var function = Field("Function (decimal)");
            var register = Field("Register offset (hex)");
            var mask = Field("Mask starting at that byte (hex, before shifting)");
            var hex = new CheckBox { Content = "Show hexadecimal", Margin = new Thickness(0,10,0,4) };
            panel.Children.Add(hex);
            var cas = new CheckBox { Content = "Decode CAS latency (2.0, 2.5, 3.0)" };
            panel.Children.Add(cas);
            panel.Children.Add(new TextBlock { Text = "Choose a timing to fill in its PCI field or enter a known readable field manually. Editing a preset switches back to Manual.",
                TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush("TextMuted"), Margin = new Thickness(0, 6, 0, 0) });
            bool filling = false;
            preset.SelectionChanged += (sender, args) =>
            {
                if (preset.SelectedIndex <= 0) return;
                var p = presets[preset.SelectedIndex];
                filling = true;
                device.Text = "0";
                function.Text = "1";
                register.Text = p.Register;
                mask.Text = p.Mask;
                hex.IsChecked = false;
                cas.IsChecked = p.Cas;
                filling = false;
            };
            foreach (var box in new[] { device, function, register, mask })
                box.TextChanged += (sender, args) => { if (!filling) preset.SelectedIndex = 0; };
            hex.Click += (sender, args) => preset.SelectedIndex = 0;
            cas.Click += (sender, args) => preset.SelectedIndex = 0;
            target.SelectionChanged += (sender, args) =>
            {
                if (target.SelectedIndex < 0) return;
                preset.SelectedIndex = 0;
                var l = lines.FirstOrDefault(x => x.After == stock[target.SelectedIndex].Offset);
                device.Text = l == null ? "0" : ((l.PciAddress >> 11) & 31).ToString();
                function.Text = l == null ? "1" : ((l.PciAddress >> 8) & 7).ToString();
                register.Text = l == null ? "" : (l.PciAddress & 252).ToString("X2");
                mask.Text = l == null ? "" : ((uint)l.Mask << l.Shift).ToString("X");
                hex.IsChecked = l?.Hex == true;
                cas.IsChecked = l?.Format == 0x83 && l.PciAddress == 0x800001B0 && l.Shift == 4 && l.Mask == 7;
            };
            target.SelectedIndex = 0;
            var ok = new Button { Content = "Set reading", IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            ok.Click += (sender, args) =>
            {
                try
                {
                    if (!int.TryParse(device.Text, out int d) || !int.TryParse(function.Text, out int f) ||
                        !int.TryParse(register.Text, System.Globalization.NumberStyles.HexNumber, null, out int r) ||
                        !uint.TryParse(mask.Text, System.Globalization.NumberStyles.HexNumber, null, out uint m))
                        throw new ArgumentException("Enter decimal device and function numbers and plain hex register and mask digits.");
                    Reading = LiveValues.ManualReading(stock[target.SelectedIndex], d, f, r, m, hex.IsChecked == true, cas.IsChecked == true);
                    DialogResult = true;
                }
                catch (ArgumentException ex) { Dialogs.Error(this, Title, ex.Message, null); }
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0) });
            panel.Children.Add(buttons);
        }
    }

    public sealed class CheckListDialog : ThemedWindow
    {
        private readonly List<CheckBox> boxes = new List<CheckBox>();

        /// <summary>Which entries are ticked, in list order.</summary>
        public bool[] Checked { get; private set; }

        public CheckListDialog(string title, string message, IList<string> items, IList<bool> ticked, string okText = "OK",
            Func<Window, int> mapStock = null)
        {
            Title = title;
            Width = 640;
            Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var root = new DockPanel { Margin = new Thickness(12) };
            var msg = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(msg, Dock.Top);
            root.Children.Add(msg);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var all = new Button { Content = "All", MinWidth = 60, Margin = new Thickness(0, 0, 6, 0) };
            all.Click += (s, e) => { foreach (var b in boxes) b.IsChecked = true; };
            var none = new Button { Content = "None", MinWidth = 60, Margin = new Thickness(0, 0, 18, 0) };
            none.Click += (s, e) => { foreach (var b in boxes) b.IsChecked = false; };
            var ok = new Button { Content = okText, MinWidth = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0) };
            ok.Click += (s, e) => { Checked = boxes.Select(b => b.IsChecked == true).ToArray(); DialogResult = true; };
            buttons.Children.Add(all);
            buttons.Children.Add(none);
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            var list = new StackPanel();
            for (int i = 0; i < items.Count; i++)
            {
                var cb = new CheckBox { Content = items[i], IsChecked = i < ticked.Count && ticked[i], Margin = new Thickness(0, 0, 0, 3), FontFamily = Theme.MonoFont };
                boxes.Add(cb);
                list.Children.Add(cb);
            }
            if (mapStock != null)
            {
                var map = new Button { Content = "Map stock item...", Margin = new Thickness(0,0,12,0) };
                buttons.Children.Insert(0, map);
                map.Click += (s, e) =>
                {
                    int index = mapStock(this);
                    if (index < 0) return;
                    if (index == boxes.Count)
                    {
                        var box = new CheckBox { FontFamily = Theme.MonoFont };
                        boxes.Add(box);
                        list.Children.Add(box);
                    }
                    boxes[index].Content = items[index];
                    boxes[index].IsChecked = true;
                    boxes[index].BringIntoView();
                };
            }
            root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;
        }
    }
}
