using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// Edits the BIOS's own texts and dates (built in code): POST title and copyright lines, BIOS message, BIOS ID string,
    /// BIOS date and the setup's default year. Save runs the apply function; the dialog stays open when it fails.
    /// </summary>
    public sealed class BiosInfoDialog : ThemedWindow
    {
        private readonly List<Tuple<BiosInfoField, TextBox>> boxes = new List<Tuple<BiosInfoField, TextBox>>();

        public BiosInfoDialog(IList<BiosInfoField> fields, bool automatic, Func<IList<BiosInfoField>, bool, bool> apply)
        {
            Title = "BIOS info";
            Width = 720;
            MaxHeight = SystemParameters.WorkArea.Height*0.92;
            SizeToContent = SizeToContent.Height;
            MinWidth = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.CanResizeWithGrip;

            var root = new DockPanel { Margin = new Thickness(12) };
            var intro = Text("Texts and dates the BIOS shows at POST and reports to the OS. Each is changed in place in the loaded image (system BIOS, " +
                             "the default year in awardext); nothing moves. Plain ASCII only.", "Hint");
            intro.Margin = new Thickness(0, 0, 0, 8);
            var texts=new StackPanel();
            texts.Children.Add(intro);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "Save", MinWidth = 90, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            if (fields.Count == 0)
                grid.Children.Add(Text("None of the known fields was found in this image.", "Hint"));
            var palette=fields.SingleOrDefault(f=>f.Kind==BiosInfoKind.SetupColors);
            var shades=fields.SingleOrDefault(f=>f.Kind==BiosInfoKind.SetupShades);
            foreach (var f in fields.Where(f=>f!=palette && f!=shades))
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var cap = Text(f.Name, "Caption");
                cap.Margin = new Thickness(0, 6, 12, 0);
                cap.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(cap, row);
                grid.Children.Add(cap);

                var box = new TextBox { Text = f.Value ?? "", MaxLength = f.MaxLength, Margin = new Thickness(0, 6, 0, 0), FontFamily = Theme.MonoFont };
                if (f.Kind == BiosInfoKind.Year || f.Kind == BiosInfoKind.Date) { box.Width = 110; box.HorizontalAlignment = HorizontalAlignment.Left; }
                Grid.SetRow(box, row);
                Grid.SetColumn(box, 1);
                grid.Children.Add(box);

                var note = Text("", "Hint");
                Action update = () => note.Text = string.Format("{0}  {1}, {2} of {3} characters.", f.Note, f.Where, box.Text.Length, f.MaxLength);
                update();
                box.TextChanged += (s, e) => update();
                note.Margin = new Thickness(0, 1, 0, 2);
                Grid.SetRow(note, row + 1);
                Grid.SetColumn(note, 1);
                grid.Children.Add(note);
                boxes.Add(Tuple.Create(f, box));
                row += 2;
            }
            var dates = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            var today = new Button { Content = "Set dates and year to today", Margin = new Thickness(0, 0, 12, 0),
                IsEnabled = fields.Any(f => f.Kind == BiosInfoKind.Date || f.Kind == BiosInfoKind.Year || f.Kind == BiosInfoKind.IdString) };
            today.Click += (sender, args) =>
            {
                var date = DateTime.Today;
                foreach (var pair in boxes)
                    pair.Item2.Text = BiosInfo.DatedValue(pair.Item1.Kind, pair.Item2.Text, date);
            };
            var auto = new CheckBox { Content = "Update dates and year on every BIOS save", IsChecked = automatic,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Applies to all Award images. Uses the local date for the BIOS date, BIOS ID and default year. Saved in settings.xml beside Studio." };
            dates.Children.Add(today);
            dates.Children.Add(auto);
            texts.Children.Add(dates);
            texts.Children.Add(grid);
            var tabs=new TabControl { Padding=new Thickness(12) };
            tabs.Items.Add(new TabItem { Header="Texts and dates",Content=new ScrollViewer {
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=texts } });
            var colors=new TabItem { Header="Setup colors" };
            var editor=palette!=null ? new SetupColorsEditor(this,palette,shades) : null;
            if (editor!=null) colors.Content=editor;
            else colors.Content=Text("The native Award Setup color table could not be verified in this image.","Hint");
            tabs.Items.Add(colors);
            root.Children.Add(tabs);
            Content = root;

            ok.Click += (s, e) =>
            {
                var edited = boxes.Select(b => new BiosInfoField
                {
                    Key = b.Item1.Key, Name = b.Item1.Name, Kind = b.Item1.Kind, InExt = b.Item1.InExt, Offset = b.Item1.Offset,
                    MaxLength = b.Item1.MaxLength, Note = b.Item1.Note, Where = b.Item1.Where, Value = b.Item2.Text,
                }).ToList();
                if (palette!=null) edited.Add(new BiosInfoField { Key=palette.Key,Name=palette.Name,
                    Kind=palette.Kind,Offset=palette.Offset,Value=editor.Colors });
                if (shades!=null) edited.Add(new BiosInfoField { Key=shades.Key,Name=shades.Name,
                    Kind=shades.Kind,InExt=true,Value=editor.ShadesForImage });
                if (apply(edited, auto.IsChecked == true)) DialogResult = true;
            };
        }

        internal static TextBlock Text(string s, string style)
        {
            var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap };
            var st = Application.Current != null ? Application.Current.TryFindResource(style) as Style : null;
            if (st != null) t.Style = st;
            return t;
        }
    }
}
