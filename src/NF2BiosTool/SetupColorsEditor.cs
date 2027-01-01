using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// The Setup colors tab of the BIOS info window: the colors of the eight roles, and the shades of the 16 colors they are picked
    /// from. Other shades and bright backgrounds need the patch of SetupPalette, which is only used when one of them is there.
    /// </summary>
    internal sealed class SetupColorsEditor : ScrollViewer
    {
        /// <summary>One of the 16 colors in the lists. The brush changes with the shade.</summary>
        private sealed class Ink
        {
            public string Name { get; set; }
            public SolidColorBrush Brush { get; set; }
        }

        private readonly Window owner;
        private readonly bool patched, offered;
        private readonly byte[] original, loaded, loadedShades, shades;
        private readonly Ink[] inks;
        private readonly ComboBox[] texts = new ComboBox[8], backgrounds = new ComboBox[8];
        private readonly TextBlock[] samples = new TextBlock[8];
        private readonly TextBlock warning, caption;
        private readonly RadioButton[] swatches = new RadioButton[16];
        private readonly TextBox hex = new TextBox { Width = 92, MaxLength = 7, FontFamily = Theme.MonoFont, VerticalAlignment = VerticalAlignment.Center };
        private readonly Slider[] sliders = new Slider[3];
        private readonly TextBlock[] numbers = new TextBlock[3];
        private int selected;
        private bool filling;

        /// <param name="colors">The color table of the image.</param>
        /// <param name="shade">The shades of the image. MaxLength 0 = the patch can't be used.</param>
        public SetupColorsEditor(Window owner, BiosInfoField colors, BiosInfoField shade)
        {
            this.owner = owner;
            original = Bytes(colors.Value);
            offered = shade != null && shade.MaxLength > 0;
            patched = shade != null && !string.IsNullOrEmpty(shade.Value);
            // without the patch bit 7 is no color
            loaded = original.Select(c => patched ? c : (byte)(c & 127)).ToArray();
            loadedShades = patched ? Bytes(shade.Value) : SetupPalette.Standard;
            shades = (byte[])loadedShades.Clone();
            inks = SetupColorPreset.Names.Select((name, i) => new Ink { Name = name, Brush = new SolidColorBrush(ShadeColor(i)) }).ToArray();

            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            var panel = new StackPanel();
            panel.Children.Add(Text("Award Setup at " + colors.Where + ". The preview and new extensions use these colors. For an older extension, run Manage set → Validate and apply once. POST and some fixed screen elements use separate colors.", "Hint"));
            panel.Children.Add(Roles());
            warning = Text("", "Hint");
            panel.Children.Add(warning);

            var heading = Text("Shades", "Caption");
            heading.Margin = new Thickness(0, 10, 0, 2);
            panel.Children.Add(heading);
            panel.Children.Add(Text(offered
                ? "What the 16 colors look like in Setup. Other shades or a background from Dark gray to White add a small routine to awardext.rom. It goes away again when neither is used. So far it only ran in an emulator, not on a board."
                : "This image keeps the standard shades and eight backgrounds. " + (shade != null ? shade.Note : ""), "Hint"));
            caption = Text("", "Caption");
            if (offered) panel.Children.Add(Shades());
            panel.Children.Add(Buttons());
            Content = panel;
            for (int i = 0; i < 8; i++) ShowSample(i);
            if (offered) swatches[0].IsChecked = true;
        }

        /// <summary>The eight colors for the image.</summary>
        public string Colors
        {
            // an untouched blink bit of the image stays
            get { return Hex(Values.Select((v, i) => NeedsPatch || patched || v != loaded[i] ? v : original[i]).ToArray()); }
        }

        /// <summary>The shades for the image, empty when it doesn't need the patch.</summary>
        public string ShadesForImage { get { return NeedsPatch ? Hex(shades) : ""; } }

        private byte[] Values { get { return Enumerable.Range(0, 8).Select(i => (byte)(backgrounds[i].SelectedIndex << 4 | texts[i].SelectedIndex)).ToArray(); } }

        private bool NeedsPatch { get { return !SetupPalette.IsStandard(shades) || Values.Any(v => v >= 0x80); } }

        private static byte[] Bytes(string hex) { return Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray(); }
        private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", ""); }

        #region Roles

        private FrameworkElement Roles()
        {
            var grid = new Grid { Margin = new Thickness(0, 10, 0, 6) };
            for (int c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            void Cell(FrameworkElement element, int row, int col)
            {
                if (col == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                element.Margin = new Thickness(3);
                element.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(element, row);
                Grid.SetColumn(element, col);
                grid.Children.Add(element);
            }
            string[] headings = { "Role", "Text", "Background", "Sample" };
            for (int c = 0; c < 4; c++) Cell(Text(headings[c], "Caption"), 0, c);
            for (int row = 0; row < 8; row++)
            {
                int i = row;
                texts[i] = new ComboBox { ItemsSource = inks, ItemTemplate = InkTemplate(), SelectedIndex = loaded[i] & 15 };
                backgrounds[i] = new ComboBox { ItemsSource = inks.Take(offered ? 16 : 8).ToArray(), ItemTemplate = InkTemplate(), SelectedIndex = loaded[i] >> 4 };
                TextSearch.SetTextPath(texts[i], "Name");
                TextSearch.SetTextPath(backgrounds[i], "Name");
                samples[i] = new TextBlock { Text = SetupColorPreset.Roles[i], FontFamily = Theme.MonoFont, Padding = new Thickness(4, 6, 4, 6), TextAlignment = TextAlignment.Center };
                Cell(Text(SetupColorPreset.Roles[i], "Caption"), i + 1, 0);
                Cell(texts[i], i + 1, 1);
                Cell(backgrounds[i], i + 1, 2);
                Cell(samples[i], i + 1, 3);
                texts[i].SelectionChanged += (s, e) => ShowSample(i);
                backgrounds[i].SelectionChanged += (s, e) => ShowSample(i);
            }
            return grid;
        }

        private static DataTemplate InkTemplate()
        {
            var chip = new FrameworkElementFactory(typeof(Border));
            chip.SetValue(WidthProperty, 22.0);
            chip.SetValue(HeightProperty, 14.0);
            chip.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
            chip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
            chip.SetBinding(Border.BackgroundProperty, new Binding("Brush"));
            chip.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var name = new FrameworkElementFactory(typeof(TextBlock));
            name.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var line = new FrameworkElementFactory(typeof(StackPanel));
            line.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            line.AppendChild(chip);
            line.AppendChild(name);
            return new DataTemplate { VisualTree = line };
        }

        private void ShowSample(int i)
        {
            if (texts[i].SelectedIndex < 0 || backgrounds[i].SelectedIndex < 0) return;
            samples[i].Foreground = inks[texts[i].SelectedIndex].Brush;
            samples[i].Background = inks[backgrounds[i].SelectedIndex].Brush;
            samples[i].ToolTip = Values[i].ToString("X2") + "h";
            ShowWarning();
        }

        private void ShowWarning()
        {
            if (warning == null) return;
            warning.Text = Values.Any(v => SetupPalette.ToRgb(shades, v & 15) == SetupPalette.ToRgb(shades, v >> 4)) ? "Matching text and background colors make text invisible." : "";
        }

        #endregion

        #region Shades

        private FrameworkElement Shades()
        {
            var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
            var grid = new UniformGrid { Columns = 8 };
            for (int k = 0; k < 16; k++)
            {
                int i = k;
                swatches[i] = new RadioButton { Template = SwatchTemplate(), DataContext = inks[i], Margin = new Thickness(2), ToolTip = inks[i].Name };
                System.Windows.Automation.AutomationProperties.SetName(swatches[i], inks[i].Name);
                swatches[i].Checked += (s, e) => { selected = i; ShowShade(true); };
                grid.Children.Add(swatches[i]);
            }
            panel.Children.Add(grid);

            var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            caption.Width = 96;
            caption.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(caption);
            line.Children.Add(hex);
            var standard = new Button { Content = "Standard", ToolTip = "The usual shade of this color.", Margin = new Thickness(10, 0, 0, 0) };
            standard.Click += (s, e) =>
            {
                Array.Copy(SetupPalette.Standard, selected * 3, shades, selected * 3, 3);
                ShowShade(true);
            };
            DockPanel.SetDock(standard, Dock.Right);
            line.Children.Add(standard);
            hex.ToolTip = "Red, green and blue as #RRGGBB. The graphics card has 64 steps of each, so the color moves to the nearest one.";
            hex.TextChanged += (s, e) =>
            {
                if (filling || !Regex.IsMatch(hex.Text.Trim(), "^#?[0-9A-Fa-f]{6}$")) return;
                SetupPalette.SetRgb(shades, selected, Convert.ToInt32(hex.Text.Trim().TrimStart('#'), 16));
                ShowShade(false);
            };
            hex.LostKeyboardFocus += (s, e) => ShowShade(true);

            var bars = new UniformGrid { Columns = 3, Margin = new Thickness(6, 0, 0, 0) };
            string[] names = { "Red", "Green", "Blue" };
            for (int k = 0; k < 3; k++)
            {
                int part = k;
                var bar = new DockPanel { Margin = new Thickness(6, 0, 0, 0) };
                var label = Text(names[part].Substring(0, 1), "Hint");
                label.VerticalAlignment = VerticalAlignment.Center;
                numbers[part] = Text("", "Hint");
                numbers[part].Width = 18;
                numbers[part].TextAlignment = TextAlignment.Right;
                numbers[part].VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(numbers[part], Dock.Right);
                sliders[part] = new Slider { Maximum = 63, SmallChange = 1, LargeChange = 8, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(4, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = names[part] + ", 0 to 63" };
                System.Windows.Automation.AutomationProperties.SetName(sliders[part], names[part]);
                sliders[part].ValueChanged += (s, e) =>
                {
                    if (filling) return;
                    shades[selected * 3 + part] = (byte)Math.Round(sliders[part].Value);
                    ShowShade(true);
                };
                bar.Children.Add(label);
                bar.Children.Add(numbers[part]);
                bar.Children.Add(sliders[part]);
                bars.Children.Add(bar);
            }
            line.Children.Add(bars);
            panel.Children.Add(line);
            return panel;
        }

        private static ControlTemplate SwatchTemplate()
        {
            var ring = new FrameworkElementFactory(typeof(Border), "Ring");
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            ring.SetValue(Border.PaddingProperty, new Thickness(2));
            ring.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            ring.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
            var chip = new FrameworkElementFactory(typeof(Border));
            chip.SetValue(HeightProperty, 24.0);
            chip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
            chip.SetBinding(Border.BackgroundProperty, new Binding("Brush"));
            ring.AppendChild(chip);
            var template = new ControlTemplate(typeof(RadioButton)) { VisualTree = ring };
            foreach (var property in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty, ToggleButton.IsCheckedProperty })
            {
                var trigger = new Trigger { Property = property, Value = true };
                trigger.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension(property == ToggleButton.IsCheckedProperty ? "AccentBrush" : "BorderStrongBrush"), "Ring"));
                template.Triggers.Add(trigger);
            }
            return template;
        }

        private Color ShadeColor(int i)
        {
            int rgb = SetupPalette.ToRgb(shades, i);
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        /// <summary>Brings the lists, samples and fields in line with the selected shade. text = also the hex field, unless it is being typed in.</summary>
        private void ShowShade(bool text)
        {
            inks[selected].Brush.Color = ShadeColor(selected);
            caption.Text = inks[selected].Name;
            filling = true;
            for (int i = 0; i < 3; i++)
            {
                sliders[i].Value = shades[selected * 3 + i];
                numbers[i].Text = shades[selected * 3 + i].ToString();
            }
            if (text) hex.Text = "#" + SetupPalette.ToRgb(shades, selected).ToString("X6");
            filling = false;
            ShowWarning();
        }

        #endregion

        #region Buttons

        private FrameworkElement Buttons()
        {
            var line = new WrapPanel();
            void Add(string label, string tip, Action click)
            {
                var button = new Button { Content = label, ToolTip = tip };
                button.Click += (s, e) => click();
                line.Children.Add(button);
            }
            Add("Reset to loaded colors", "The colors and shades this image had when the window was opened.", () => SetColors(loaded, loadedShades));
            Add("Reset to classic", "The blue colors of the classic Award Setup, in the standard shades.", () => SetColors(BiosInfo.ClassicSetupColors, SetupPalette.Standard));
            Add("Reset to tabbed", "The grey colors of the Award Setup with tabs on ASUS boards, in the standard shades. Only the colors change, not the layout.",
                () => SetColors(BiosInfo.TabbedSetupColors, SetupPalette.Standard));
            Add("Load preset...", "Fills in the colors and shades from a preset file. The image changes when you press Save.", () =>
            {
                var dlg = new OpenFileDialog { Title = "Load color preset", Filter = SetupColorPreset.FileFilter };
                if (dlg.ShowDialog(owner) != true) return;
                try
                {
                    byte[] own, colors = SetupColorPreset.Load(dlg.FileName, out own);
                    if (!offered && (!SetupPalette.IsStandard(own) || colors.Any(c => c >= 0x80)))
                        throw new InvalidOperationException("This preset has its own shades or bright backgrounds, which this image can't use. Nothing was changed.");
                    SetColors(colors, own);
                }
                catch (Exception ex) { Dialogs.Error(owner, "Load color preset", ex.Message); }
            });
            Add("Save preset...", "Saves the colors and shades shown here to a file, for use in other images.", () =>
            {
                var dlg = new SaveFileDialog { Title = "Save color preset", Filter = SetupColorPreset.FileFilter,
                    DefaultExt = SetupColorPreset.Extension, FileName = "Setup colors", OverwritePrompt = true };
                if (dlg.ShowDialog(owner) != true) return;
                try { SetupColorPreset.Save(dlg.FileName, Values, shades); }
                catch (Exception ex) { Dialogs.Error(owner, "Save color preset", ex.Message); }
            });
            return line;
        }

        private void SetColors(byte[] colors, byte[] own)
        {
            own.CopyTo(shades, 0);
            for (int i = 0; i < 16; i++) inks[i].Brush.Color = ShadeColor(i);
            for (int i = 0; i < 8; i++)
            {
                texts[i].SelectedIndex = colors[i] & 15;
                backgrounds[i].SelectedIndex = colors[i] >> 4;
            }
            if (offered) ShowShade(true);
        }

        #endregion

        private static TextBlock Text(string s, string style) { return BiosInfoDialog.Text(s, style); }
    }
}
