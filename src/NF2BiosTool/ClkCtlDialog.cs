using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// Edits the per-CPU CLK_CTL (MSR C001001Bh) table (built in code): one row per CPUID, the three values as hex.
    /// Cells that differ from stock are amber, invalid ones red. Save runs the apply function; the dialog stays open when it fails.
    /// </summary>
    public sealed class ClkCtlDialog : ThemedWindow
    {
        private readonly ClkCtl.Info info;
        private readonly TextBox[,] boxes;

        public ClkCtlDialog(ClkCtl.Info info, Func<IList<uint[]>, bool> apply)
        {
            this.info = info;
            boxes = new TextBox[info.Entries.Count, info.ColumnNames.Length];
            Title = "CPU clock control (CLK_CTL)";
            Width = 780;
            SizeToContent = SizeToContent.Height;
            MinWidth = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.CanResizeWithGrip;

            var root = new DockPanel { Margin = new Thickness(12) };
            var intro = Text(info.Ami
                ? "At POST the BIOS writes MSR C001001Bh (CLK_CTL) from this table, picked by CPUID. A mobile CPU gets the same value as a desktop one. " +
                  "AMD's mobile documents ask for 6007_9263h before a multiplier change; the stock value of a Barton is 2003_1223h, with bit 15 clear. " +
                  "Experimental: test on a board you can recover (keep a second BIOS chip or a hot-flash option). Values in hex; amber = changed from stock."
                : "At POST the BIOS writes MSR C001001Bh (CLK_CTL) from this table, picked by CPUID and by whether the CPU has PowerNow " +
                             "(FID/VID control) and boots at 5x/6x. AMD's mobile documents ask for 6007_9263h before a multiplier change; the stock " +
                             "PowerNow values have bit 15 clear (Barton: 2007_1263h). Experimental: test on a board you can recover (keep a second BIOS chip " +
                             "or a hot-flash option). Values in hex; amber = changed from stock.", "Hint");
            intro.Margin = new Thickness(0, 0, 0, 8);
            DockPanel.SetDock(intro, Dock.Top);
            root.Children.Add(intro);

            var presets = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            var bit15 = new Button { Content = info.Ami ? "Set bit 15" : "Set bit 15 (PowerNow columns)",
                ToolTip = info.Ami ? "Barton 2003_1223h -> 2003_9223h." : "Barton mobile boot 2007_1263h -> 2007_9263h, the value suggested for the first test." };
            var amd = new Button { Content = info.Ami ? "AMD 6007__9263h (660h+)" : "AMD 6007__9263h (PowerNow, 660h+)",
                ToolTip = info.Ami ? "AMD's value for FID/VID changes for Palomino and later, without the MP rows." : "AMD's value for FID/VID changes in both PowerNow columns of Palomino and later." };
            var stock = new Button { Content = "Stock values", IsEnabled = info.CanRestore };
            presets.Children.Add(bit15);
            presets.Children.Add(amd);
            presets.Children.Add(stock);
            DockPanel.SetDock(presets, Dock.Top);
            root.Children.Add(presets);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "Save", MinWidth = 90, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            var note = Text(string.Format("Table at {0} of the system BIOS, written by the code at {1}. ", info.Address(info.TableOffset), info.Address(info.CodeOffset)) +
                            (info.Ami ? "The MP rows are for CPUs that report multiprocessor support." : "Stepping 681h has its own row; other CPUs match on family/model."), "Hint");
            note.Margin = new Thickness(0, 8, 0, 0);
            DockPanel.SetDock(note, Dock.Bottom);
            root.Children.Add(note);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foreach (var _ in info.ColumnNames) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 110 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Add(grid, Text("CPUID", "Caption"), 0, 0);
            Add(grid, Text("CPU", "Caption"), 0, 1);
            for (int i = 0; i < info.ColumnNames.Length; i++) Add(grid, Text(info.ColumnNames[i], "Caption"), 0, 2 + i);
            var mono = Theme.MonoFont;
            for (int n = 0; n < info.Entries.Count; n++)
            {
                var e = info.Entries[n];
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var id = new TextBlock { Text = e.CpuidText, FontFamily = mono, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                Add(grid, id, n + 1, 0);
                Add(grid, new TextBlock { Text = e.CpuName, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }, n + 1, 1);
                for (int i = 0; i < e.Values.Length; i++)
                {
                    var box = new TextBox { Text = e.Values[i].ToString("X8"), MaxLength = 8, FontFamily = mono, Margin = new Thickness(0, 3, 6, 0) };
                    if (e.StockValues != null) box.ToolTip = "Stock " + e.StockValues[i].ToString("X8") + "h";
                    int nn = n, ii = i;
                    box.TextChanged += (s, a) => Mark(nn, ii);
                    boxes[n, i] = box;
                    Add(grid, box, n + 1, 2 + i);
                    Mark(n, i);
                }
            }
            root.Children.Add(grid);
            Content = root;

            bit15.Click += (s, a) => { var v = Current(); if (v != null) Fill(ClkCtl.PresetBit15(info, v)); };
            amd.Click += (s, a) => { var v = Current(); if (v != null) Fill(ClkCtl.PresetAmd(info, v)); };
            stock.Click += (s, a) => Fill(info.Entries.Select(e => (uint[])e.StockValues.Clone()).ToList());
            ok.Click += (s, a) =>
            {
                var v = Current();
                if (v == null) { Dialogs.Show(this, "Every value must be 8 hex digits.", "CLK_CTL", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                if (apply(v)) DialogResult = true;
            };
        }

        private List<uint[]> Current()
        {
            var list = new List<uint[]>();
            for (int n = 0; n < info.Entries.Count; n++)
            {
                var r = new uint[info.Entries[n].Values.Length];
                for (int i = 0; i < r.Length; i++)
                    if (!TryParse(boxes[n, i].Text, out r[i])) return null;
                list.Add(r);
            }
            return list;
        }

        private void Fill(IList<uint[]> v)
        {
            for (int n = 0; n < v.Count; n++)
                for (int i = 0; i < v[n].Length; i++) boxes[n, i].Text = v[n][i].ToString("X8");
        }

        private void Mark(int n, int i)
        {
            var box = boxes[n, i];
            if (box == null) return;
            uint v;
            var e = info.Entries[n];
            if (!TryParse(box.Text, out v)) box.Background = Theme.Brush("DangerBg");
            else if (e.StockValues != null && v != e.StockValues[i]) box.Background = Theme.Brush("DiffEditedBg");
            else box.ClearValue(Control.BackgroundProperty);
        }

        private static bool TryParse(string s, out uint v)
        {
            s = (s ?? "").Trim();
            if (s.EndsWith("h", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 1);
            s = s.Replace("_", "");
            return s.Length > 0 && s.Length <= 8 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) || Fail(out v);
        }

        private static bool Fail(out uint v) { v = 0; return false; }

        private static void Add(Grid g, UIElement e, int row, int col)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }

        private static TextBlock Text(string s, string style)
        {
            var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) };
            var st = Application.Current != null ? Application.Current.TryFindResource(style) as Style : null;
            if (st != null) t.Style = st;
            return t;
        }
    }
}
