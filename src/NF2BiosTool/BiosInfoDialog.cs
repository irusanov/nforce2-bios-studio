using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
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
            foreach (var f in fields.Where(f=>f!=palette))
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
            Func<string> readColors=null;
            if (palette!=null) colors.Content=PaletteEditor(palette,out readColors);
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
                    Kind=palette.Kind,Offset=palette.Offset,Value=readColors() });
                if (apply(edited, auto.IsChecked == true)) DialogResult = true;
            };
        }

        private FrameworkElement PaletteEditor(BiosInfoField field,out Func<string> read)
        {
            string[] names=SetupColorPreset.Names, roles=SetupColorPreset.Roles;
            var original=Enumerable.Range(0,8).Select(i=>Convert.ToByte(field.Value.Substring(i*2,2),16)).ToArray();
            var values=(byte[])original.Clone();
            read=()=>BitConverter.ToString(values).Replace("-","");
            var panel=new StackPanel();
            panel.Children.Add(Text("Award Setup at "+field.Where+". The preview and new extensions use these colors. For an older extension, run Manage set → Validate and apply once. POST and some fixed screen elements use separate colors.","Hint"));
            var grid=new Grid { Margin=new Thickness(0,10,0,10) };
            for (int c=0;c<4;c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            void Cell(FrameworkElement element,int row,int col)
            {
                if (col==0) grid.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
                element.Margin=new Thickness(3);
                element.VerticalAlignment=VerticalAlignment.Center;
                Grid.SetRow(element,row);
                Grid.SetColumn(element,col);
                grid.Children.Add(element);
            }
            string[] headings={"Role","Text","Background","Sample"};
            for (int c=0;c<4;c++) Cell(Text(headings[c],"Caption"),0,c);
            var resets=new WrapPanel();
            var setters=new List<Action<byte>>();
            void AddButton(string label,string tip,Action click)
            {
                var button=new Button { Content=label,ToolTip=tip };
                button.Click+=(s,e)=>click();
                resets.Children.Add(button);
            }
            void SetColors(byte[] colors) { for (int i=0;i<8;i++) setters[i](colors[i]); }
            void AddReset(string label,byte[] colors,string tip) => AddButton(label,tip,()=>SetColors(colors));
            AddReset("Reset to loaded colors",original,"The colors this image had when the window was opened.");
            AddReset("Reset to classic",BiosInfo.ClassicSetupColors,"The blue colors of the classic Award Setup.");
            AddReset("Reset to tabbed",BiosInfo.TabbedSetupColors,"The grey colors of the Award Setup with tabs on ASUS boards. Only the colors change, not the layout.");
            AddButton("Load preset...","Fills in the colors from a preset file. The image changes when you press Save.",()=>
            {
                var dlg=new OpenFileDialog { Title="Load color preset",Filter=SetupColorPreset.FileFilter };
                if (dlg.ShowDialog(this)!=true) return;
                try { SetColors(SetupColorPreset.Load(dlg.FileName)); }
                catch (Exception ex) { Dialogs.Error(this,"Load color preset",ex.Message); }
            });
            AddButton("Save preset...","Saves the colors shown here to a file, for use in other images.",()=>
            {
                var dlg=new SaveFileDialog { Title="Save color preset",Filter=SetupColorPreset.FileFilter,
                    DefaultExt=SetupColorPreset.Extension,FileName="Setup colors",OverwritePrompt=true };
                if (dlg.ShowDialog(this)!=true) return;
                try { SetupColorPreset.Save(dlg.FileName,values); }
                catch (Exception ex) { Dialogs.Error(this,"Save color preset",ex.Message); }
            });
            var warning=Text("","Hint");
            Brush Ink(int n) => new SolidColorBrush(TextScreenView.ToColor((UiColor)n));
            for (int row=0;row<8;row++)
            {
                int i=row;
                var fg=new ComboBox { ItemsSource=names, SelectedIndex=original[i]&15 };
                var bg=new ComboBox { ItemsSource=names.Take(8).ToArray(), SelectedIndex=(original[i]>>4)&7 };
                var sample=new TextBlock { Text=roles[i],FontFamily=Theme.MonoFont,
                    Padding=new Thickness(4,6,4,6),TextAlignment=TextAlignment.Center };
                Cell(Text(roles[i],"Caption"),i+1,0);
                Cell(fg,i+1,1);
                Cell(bg,i+1,2);
                Cell(sample,i+1,3);
                void Update()
                {
                    if (fg.SelectedIndex<0 || bg.SelectedIndex<0) return;
                    values[i]=(byte)((original[i]&128)|(bg.SelectedIndex<<4)|fg.SelectedIndex);
                    sample.Foreground=Ink(fg.SelectedIndex);
                    sample.Background=Ink(bg.SelectedIndex);
                    sample.ToolTip=values[i].ToString("X2")+"h";
                    warning.Text=values.Any(v=>(v&15)==((v>>4)&7)) ? "Matching text and background colors make text invisible." : "";
                }
                fg.SelectionChanged+=(s,e)=>Update();
                bg.SelectionChanged+=(s,e)=>Update();
                setters.Add(v=>{ fg.SelectedIndex=v&15; bg.SelectedIndex=(v>>4)&7; });
                Update();
            }
            panel.Children.Add(grid);
            panel.Children.Add(warning);
            panel.Children.Add(resets);
            return new ScrollViewer { Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        }

        private static TextBlock Text(string s, string style)
        {
            var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap };
            var st = Application.Current != null ? Application.Current.TryFindResource(style) as Style : null;
            if (st != null) t.Style = st;
            return t;
        }
    }
}
