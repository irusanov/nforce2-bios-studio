#if EXTENSION_INTEGRATION
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using NF2BiosTool;
using NF2BiosTool.Core;

class ExtensionIntegration
{
    static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    // Drive only this test process's windows and keep all changes in memory.
    static void CheckEditor(byte[] image, bool sets=false, bool current=false)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source=new Uri("/NF2BiosTool;component/Themes/Light.xaml", UriKind.Relative) });
        EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s,e)=> { var w=(Window)s; w.Opacity=0; w.ShowInTaskbar=false; }));
        var main=new MainWindow { Opacity=0,ShowInTaskbar=false };
        const BindingFlags privateInstance=BindingFlags.Instance|BindingFlags.NonPublic;
        void Set(string name,object value) => typeof(MainWindow).GetField(name,privateInstance).SetValue(main,value);
        object Call(string name,params object[] args) => typeof(MainWindow).GetMethod(name,privateInstance).Invoke(main,args);
        main.Show();
        Set("bios",AwardBios.Load(image));
        Set("biosPath","editor-test.bin");
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(100) };
        var started=DateTime.UtcNow;
        int picked=0;
        bool checkingGrid=false;
        timer.Tick+=(s,e)=>{
            if ((DateTime.UtcNow-started).TotalSeconds>40) Environment.Exit(7);
            var w=app.Windows.OfType<Window>().LastOrDefault(x=>x!=main && x.IsVisible && x.IsEnabled);
            if (w==null) return;
            var controls=Descendants(w).ToList();
            if (checkingGrid && w.Title.StartsWith("Setup extension  "))
            {
                var list=controls.OfType<DataGrid>().Single();
                var edit=controls.OfType<Button>().Single(b=>Equals(b.Content,"Edit..."));
                if (list.Columns[2].Visibility!=Visibility.Visible || list.SelectedIndex!=28 || !edit.IsEnabled)
                    throw new Exception("Nested selection lost");
                list.SelectedIndex=list.Items.Count-1;
                if (edit.IsEnabled) throw new Exception("Page link enabled setting actions");
                w.Width=w.MinWidth;
                w.UpdateLayout();
                if (list.ActualHeight<100) throw new Exception("Narrow grid collapsed");
                checkingGrid=false;
                controls.OfType<Button>().Single(b=>Equals(b.Content,"Cancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            if (current && w is CheckListDialog && w.Title=="Current values")
            {
                var options=controls.OfType<CheckBox>().ToList();
                if (options.Count<2 || options.Any(x=>x.IsChecked==true)) throw new Exception("Unexpected live defaults");
                options[0].IsChecked=true;
                controls.OfType<Button>().Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            if (sets && w.Title=="Add set to page")
            {
                if (w is PickDialog)
                {
                    var box=controls.OfType<ComboBox>().Single();
                    string prefix=picked==0 ? "nForce2 memory tweaks + Command Rate" : "nForce2 ROMSIP";
                    box.SelectedItem=box.Items.Cast<System.Collections.Generic.KeyValuePair<int,string>>().Single(k=>k.Value.StartsWith(prefix));
                    controls.OfType<Button>().Single(b=>Equals(b.Content,"Next")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else
                {
                    picked++;
                    controls.OfType<Button>().Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                return;
            }
            if (sets && w.Title.StartsWith("Setup extension  "))
            {
                var list=controls.OfType<DataGrid>().Single();
                if (list.Items.Count!=new[]{0,29,34}[picked]) throw new Exception("Set append lost settings");
                if (!list.IsReadOnly || list.CanUserSortColumns || list.Columns.Count!=8 ||
                    list.Columns[2].Visibility!=Visibility.Collapsed)
                    throw new Exception("Extension grid layout or order");
                if (picked==1)
                {
                    list.SelectedIndex=0;
                    list.ScrollIntoView(list.Items[0]);
                    list.UpdateLayout();
                    string Cell(int i)=>((TextBlock)list.Columns[i].GetCellContent(list.Items[0])).Text;
                    if (Cell(0)!="1" || Cell(1)!="tRC" || !Cell(4).EndsWith("h") || Cell(6)!="1" ||
                        !controls.OfType<Button>().Single(b=>Equals(b.Content,"Edit...")).IsEnabled)
                        throw new Exception("Incorrect extension grid cells or selection");
                }
                var button=controls.OfType<Button>().Single(b=>Equals(b.Content,picked<2 ? "Add set to page..." : "Cancel"));
                w.Dispatcher.BeginInvoke(new Action(()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))));
                return;
            }
            if (w is SettingDialog)
                ((TextBox)typeof(SettingDialog).GetField("name",privateInstance).GetValue(w)).Text="Edited item";
            if (w is PickDialog && w.Title=="Add extension page")
            {
                controls.OfType<TextBox>().First().Text="More settings";
                controls.OfType<Button>().Single(b=>Equals(b.Content,"Add page")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else if (w is SettingDialog || w.Title=="Apply Setup extension?")
            {
                var button=controls.OfType<Button>().FirstOrDefault(b=>Equals(b.Content,"Save") || Equals(b.Content,"Apply"));
                if (button!=null) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else if (!w.Title.StartsWith("Setup extension  "))
            {
                Console.WriteLine(w.Title+" "+string.Join(" ",controls.OfType<TextBlock>().Select(t=>t.Text)));
                Environment.Exit(8);
            }
        };
        timer.Start();
        if (sets)
        {
            Call("OpenExtensionLab",1);
            timer.Stop();
            if (picked!=2) throw new Exception("Missing dropdown");
            Console.WriteLine("PASS two dropdown imports, 34 settings");
            Set("bios",null);
            main.Close();
            app.Shutdown();
            return;
        }
        var root=((SetupScreen)Call("LoadSetupScreen")).Items.Single(x=>x.Extension!=null);
        var actions=(SetupActions)Call("SetupItemActions");
        var preview=new SetupScreenWindow(()=> (SetupScreen)Call("LoadSetupScreen"),actions,"Preview test")
            { Owner=main,Opacity=0,ShowInTaskbar=false };
        preview.Show();
        if (current)
        {
            preview.ShowItem(root.Page,root.Offset,"",0);
            Descendants(preview).OfType<Button>().Single(b=>Equals(b.Tag,"Current")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            timer.Stop();
            var updated=((SetupScreen)Call("LoadSetupScreen")).Items.Single(x=>x.Extension!=null);
            if (updated.Controls().Count(x=>x.ExtensionCurrent)!=1) throw new Exception("Current value selection lost");
            Console.WriteLine("PASS current values checklist and rebuild");
            preview.Close();
            Set("bios",null);
            main.Close();
            app.Shutdown();
            return;
        }
        preview.ShowItem(root.Page,root.Offset,"Nested",1);
        var buttons=Descendants(preview).OfType<Button>().Where(b=>b.IsVisible).ToArray();
        if (buttons.Any(b=>Equals(b.Content,"Edit label / help... (F2)"))) throw new Exception("Host actions leaked");
        checkingGrid=true;
        buttons.Single(b=>Equals(b.Tag,"Manage")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (checkingGrid) throw new Exception("Extension grid did not open");
        foreach (string tag in new[]{"Gap","Indent"})
            buttons.Single(b=>Equals(b.Tag,tag)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        buttons.Single(b=>Equals(b.Tag,"Edit")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        buttons.Single(b=>Equals(b.Tag,"Subpage")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        timer.Stop();
        preview.Close();
        root=((SetupScreen)Call("LoadSetupScreen")).Items.Single(x=>x.Extension!=null);
        if (root.Extension.Last().Extension[1].Name!="Edited item" || root.Controls().Count()!=32)
            throw new Exception("Nested edit lost");
        var edited=root.Extension.Last().Extension[1];
        if (!edited.ExtensionGap || !edited.ExtensionSubItem) throw new Exception("Nested edit lost spacing");
        var link=root.Extension.Last().Extension.Single(x=>x.Name=="More settings");
        if (!link.Extension.Single().Placeholder) throw new Exception("New page should be empty");
        var ui=new SetupScreenUi();
        ui.SetModel((SetupScreen)Call("LoadSetupScreen"),false);
        ui.GoTo(root.Page);
        ui.SelectOffset(root.Offset);
        ui.Key(UiKey.Enter);
        ui.SelectExtension(root.Extension.Count-1);
        ui.Key(UiKey.Enter);
        ui.SelectExtension(root.Extension.Last().Extension.IndexOf(link));
        ui.Key(UiKey.Enter);
        ui.Draw();
        ui.Key(UiKey.Enter);
        if (!ui.ExtensionSelection.Placeholder || ui.Choosing) throw new Exception("DUMMY was editable");
        ui.Key(UiKey.Escape);
        if (ui.ExtensionSelection.Name!="More settings") throw new Exception("Wrong parent selection");
        Console.WriteLine("PASS nested setting dialog and revalidation");
        var editor=(SetupEditorView)typeof(MainWindow).GetField("setupEditor",privateInstance).GetValue(main);
        editor.Reload();
        var tree=editor.Children.OfType<DockPanel>().SelectMany(p=>p.Children.OfType<TreeView>()).Single();
        FindEntry(tree.Items).IsSelected=true;
        var grid=editor.Children.OfType<DockPanel>().SelectMany(p=>p.Children.OfType<DataGrid>()).Single();
        grid.SelectedItems.Clear();
        foreach (int i in new[]{4,1,0}) grid.SelectedItems.Add(grid.Items[i]);
        started=DateTime.UtcNow;
        timer.Start();
        foreach (var command in new[]{"Up","Indent","Gap","Down"})
        {
            if (!(bool)typeof(SetupEditorView).GetMethod("ExtensionCommand",privateInstance).Invoke(editor,new object[]{command}))
                throw new Exception("Batch command failed "+command);
            var selected=grid.SelectedItems.Cast<SetupEditorRow>().Select(r=>r.Item).ToArray();
            if (!selected.Select(x=>x.Name).SequenceEqual(new[]{"Field 00","Field 01","Field 04"}))
                throw new Exception("Lost batch selection "+command);
            if (command=="Down" && (selected.Any(x=>!x.ExtensionGap || !x.ExtensionSubItem) ||
                !grid.SelectedItems.Cast<SetupEditorRow>().Select(r=>grid.Items.IndexOf(r)).SequenceEqual(new[]{1,2,4})))
                throw new Exception("Batch formatting or reordering failed");
        }
        timer.Stop();
        Console.WriteLine("PASS batch formatting, selection and boundary reorder");
        Set("bios",null);
        main.Close();
        app.Shutdown();
    }
    static TreeViewItem FindEntry(ItemCollection items)
    {
        foreach (TreeViewItem child in items)
        {
            if (child.Tag is ScreenItem) return child;
            var found = FindEntry(child.Items);
            if (found != null) return found;
        }
        return null;
    }

    static ScreenItem Check(byte[] image, int host)
    {
        var bios = AwardBios.Load(image);
        if (!bios.Build(null).SequenceEqual(image)) throw new Exception("Save changed the image");
        var ext = bios.Modules.Single(m=>m.TypeId==0x407F).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        var model = SetupScreen.Load(bios.SystemModule.GetData(),bios.Modules.Single(m=>m.TypeId==0x4029).GetData(),ext,TweaksMenu.PageModuleOf(bios));
        var launch = model.Items.Single(i=>i.Extension!=null);
        Console.WriteLine("{0} on page {1} {2} settings flags {3:X} CMOS {4:X}",launch.Name,launch.Page,launch.Controls().Count(),launch.Flags,launch.CmosIndex);
        if (launch.Invisible || launch.ReadOnly || (host>0 && launch.Page!=host)) throw new Exception("Bad launcher");
        var editor = new SetupEditorView(new SetupEditorActions { Load = () => model });
        editor.Reload();
        var tree = editor.Children.OfType<DockPanel>().SelectMany(p=>p.Children.OfType<TreeView>()).Single();
        var node = FindEntry(tree.Items);
        if (node == null) throw new Exception("Missing extension in WPF tree");
        node.IsSelected = true;
        var grid = editor.Children.OfType<DockPanel>().SelectMany(p=>p.Children.OfType<DataGrid>()).Single();
        if ((grid.SelectedItem as SetupEditorRow)?.Item != launch.Extension.First() || grid.Items.Count!=launch.Extension.Count)
            throw new Exception("Tree did not show extension controls");
        if (node.Items.Count>0)
        {
            ((TreeViewItem)node.Items[0]).IsSelected=true;
            if ((grid.SelectedItem as SetupEditorRow)?.Item != launch.Extension.Last().Extension.First())
                throw new Exception("Nested sidebar selection");
        }
        var ui = new SetupScreenUi();
        ui.SetModel(model,false);
        var colorField=BiosInfo.Read(bios.SystemModule.GetData(),ext).SingleOrDefault(f=>f.Kind==BiosInfoKind.SetupColors);
        void ColorAt(SetupText screen,int row,int col,int role)
        {
            if (colorField==null) return;
            int attr=Convert.ToByte(colorField.Value.Substring(2*role,2),16);
            if ((int)screen.Fg[row,col]!=(attr&15) || (int)screen.Bg[row,col]!=((attr>>4)&7))
                throw new Exception("Wrong preview color at "+row+","+col+" for role "+role);
        }
        ColorAt(ui.Draw(),0,0,4);
        ui.GoTo(launch.Page);
        ui.SelectOffset(launch.Offset);
        var field = launch.Extension.First();
        model.SetValue(field,0);
        ui.Key(UiKey.Enter);
        if (!ui.PopupOpen) throw new Exception("Missing extension");
        var pageScreen=ui.Draw();
        // Award layout: header row 0, title row 1, items from row 3. No blank line above the top row.
        const int selectedRow=3;
        ColorAt(pageScreen,0,3,4);
        ColorAt(pageScreen,1,3,4);
        ColorAt(pageScreen,selectedRow,3,0);
        ColorAt(pageScreen,selectedRow,31,2);
        if (pageScreen.Ch[2,55]!='┬' || pageScreen.Ch[4,55]!='├' || pageScreen.Ch[21,55]!='┴' ||
            pageScreen.Ch[24,79]!='┘' || pageScreen.Ch[3,63]!='I' || pageScreen.Ch[5,57]!='M')
            throw new Exception("Missing Item Help pane");
        ui.Click(3,60,true);
        if (ui.Choosing || ui.ExtensionSelection!=field) throw new Exception("Help pane captured a setting click");
        ColorAt(pageScreen,22,3,5);
        if (launch.Extension.Count>1)
            ColorAt(pageScreen,selectedRow+(launch.Extension[1].ExtensionGap ? 2 : 1),31,model.Tabbed ? 0 : 1);
        if (launch.Extension.Count>22)
        {
            if (field.ExtensionGap)
            {
                var saved=TweakSet.FromXml(TweakSet.ReadExtension(bios,launch).ToXml());
                if (saved.Settings.Count(x=>x.BlankLineAbove==true)!=5 || saved.Settings.Count(x=>x.SubItem==true)!=3)
                    throw new Exception("Lost extension layout");
                if (ui.Draw().Ch[3,3]!='─') throw new Exception("Sub-item mark");
                // Rows 3-5 hold Field 00-02, row 6 is the blank line above Field 03.
                ui.Click(6,3,true);
                if (ui.Choosing || ui.ExtensionSelection!=field) throw new Exception("Spacer click");
                ui.Click(4,3,false);
                if (ui.ExtensionSelection!=launch.Extension[1]) throw new Exception("Row click offset");
                ui.SelectExtension(0);
            }
            string Top(SetupText t) => new string(Enumerable.Range(3,8).Select(j=>t.Ch[3,j]).ToArray()).TrimStart('─',' ');
            string first=Top(ui.Draw());
            int presses=0;
            while (Top(ui.Draw())==first && presses++<launch.Extension.Count) ui.Key(UiKey.Down);
            var screen=ui.Draw();
            if (!Top(screen).StartsWith("Field 0") || Top(screen)==first || screen.Ch[20,53]!='↓' || screen.Ch[3,53]!='↑')
                throw new Exception("Scroll did not advance");
            ui.SelectExtension(launch.Extension.Count-1);
            var last=ui.ExtensionSelection;
            ui.Key(UiKey.Enter);
            if (ui.ExtensionPage!=last) throw new Exception("Subpage not opened");
            if (ui.Draw().Ch[5,72]!='►') throw new Exception("Subpage menu level");
            ui.Key(UiKey.Escape);
            if (ui.ExtensionSelection!=last) throw new Exception("Lost parent cursor");
            ui.SelectExtension(0);
        }
        // As on an Award page: +/- change the value, F5 restores it, Enter opens the list, Esc keeps the values.
        ui.Key(UiKey.Plus);
        if (model.Value(field)!=0 || !ui.PopupOpen) throw new Exception("Value written before leaving the page");
        ui.Key(UiKey.F5);
        ui.Key(UiKey.Enter);
        if (!ui.Choosing || !Enumerable.Range(0,25).Any(r=>new string(Enumerable.Range(0,80).Select(c=>ui.Draw().Ch[r,c]).ToArray()).Contains("ESC:Abort")))
            throw new Exception("Missing choice list");
        ui.Key(UiKey.Down);
        ui.Key(UiKey.Escape);
        if (ui.Choosing || !ui.PopupOpen) throw new Exception("Esc did not close only the list");
        ui.Key(UiKey.Enter);
        ui.Key(UiKey.Down);
        ui.Key(UiKey.Enter);
        if (!ui.PopupOpen || model.Value(field)!=0) throw new Exception("Value written too soon");
        ui.Key(UiKey.Escape);
        if (model.Value(field)!=1 || ui.PopupOpen) throw new Exception("Esc did not keep the value");
        return launch;
    }

    static void CheckColors(string[] paths)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source=new Uri("/NF2BiosTool;component/Themes/Light.xaml", UriKind.Relative) });
        foreach (var path in paths)
        {
            var award=AwardBios.Load(File.ReadAllBytes(path));
            var sys=award.SystemModule.GetData();
            var original=(byte[])sys.Clone();
            var ext=award.Modules.Single(m=>m.TypeId==0x407F).GetData();
            var fields=BiosInfo.Read(sys,ext);
            var palette=fields.Single(f=>f.Kind==BiosInfoKind.SetupColors);
            var bad=(byte[])sys.Clone();
            bad[palette.Offset-1]^=1;
            if (BiosInfo.Read(bad,ext).Any(f=>f.Kind==palette.Kind) ||
                BiosInfo.Read(sys,ext.Concat(ext).ToArray()).Any(f=>f.Kind==palette.Kind))
                throw new Exception("Unverified palette accepted");
            var dialog=new BiosInfoDialog(fields,edited=>{
                if (BiosInfo.Write(sys,ext,edited).Count!=1) throw new Exception("Unexpected field changes");
                return true;
            }) { Opacity=0,ShowInTaskbar=false };
            dialog.ContentRendered+=(s,e)=>{
                var controls=Descendants(dialog).ToArray();
                var tabs=controls.OfType<TabControl>().Single();
                foreach (double width in new[]{dialog.Width,dialog.MinWidth})
                {
                    dialog.Width=width;
                    foreach (int index in new[]{0,1})
                    {
                        tabs.SelectedIndex=index;
                        dialog.UpdateLayout();
                        var view=(ScrollViewer)tabs.SelectedContent;
                        var origin=view.TranslatePoint(new Point(),tabs);
                        if (origin.X<11 || origin.Y<((TabItem)tabs.SelectedItem).ActualHeight+10 ||
                            tabs.ActualWidth-origin.X-view.ActualWidth<11 || view.ScrollableWidth>0 ||
                            view.ActualHeight<=0)
                            throw new Exception("BIOS info tab layout "+index+" at "+width);
                    }
                }
                var picks=controls.OfType<ComboBox>().ToArray();
                if (picks.Length!=16) throw new Exception("Missing color picker");
                picks[0].SelectedIndex=12;
                controls.OfType<Button>().Single(b=>Equals(b.Content,"Reset to loaded colors")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (picks[0].SelectedIndex!=(original[palette.Offset]&15)) throw new Exception("Palette reset");
                for (int i=0;i<8;i++) { picks[i*2].SelectedIndex=8+i; picks[i*2+1].SelectedIndex=7-i; }
                controls.OfType<Button>().Single(b=>Equals(b.Content,"Save")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            if (dialog.ShowDialog()!=true) throw new Exception("Palette save");
            var expected=(byte[])original.Clone();
            for (int i=0;i<8;i++) expected[palette.Offset+i]=(byte)(((7-i)<<4)+8+i);
            if (!sys.SequenceEqual(expected)) throw new Exception("Unexpected BIOS changes");
            award.ReplaceModule(award.SystemModule,sys,null);
            var reopened=AwardBios.Load(award.Build(null));
            var saved=reopened.SystemModule.GetData();
            var newExt=reopened.Modules.Single(m=>m.TypeId==0x407F).GetData();
            if (!ext.SequenceEqual(newExt) || BiosInfo.Read(saved,newExt).Single(f=>f.Kind==palette.Kind).Value!="78695A4B3C2D1E0F")
                throw new Exception("Reopened palette");
            LayoutFormat.Current=LayoutFormat.FromAwardext(newExt);
            var model=SetupScreen.Load(saved,reopened.Modules.Single(m=>m.TypeId==0x4029).GetData(),newExt,TweaksMenu.PageModuleOf(reopened));
            var preview=new SetupScreenUi();
            preview.SetModel(model,false);
            var screen=preview.Draw();
            if (screen.Fg[0,0]!=UiColor.LightRed || screen.Bg[0,0]!=UiColor.Cyan ||
                screen.Fg[2,0]!=UiColor.DarkGray || screen.Bg[2,0]!=UiColor.Gray)
                throw new Exception("Preview ignored edited palette");
            if (model.Tabbed && (screen.Fg[1,1]!=UiColor.White || screen.Bg[1,1]!=UiColor.Black))
                throw new Exception("Active tab ignored edited palette");
            BiosInfo.Write(saved,newExt,new[]{palette});
            if (!saved.SequenceEqual(original)) throw new Exception("Restore mismatch");
            Console.WriteLine("PASS "+path+" "+palette.Where+" "+palette.Value);
        }
        app.Shutdown();
    }

    static void CheckTimings(string[] paths)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source=new Uri("/NF2BiosTool;component/Themes/Light.xaml", UriKind.Relative) });
        EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s,e)=> { var w=(Window)s; w.Opacity=0; w.ShowInTaskbar=false; }));
        foreach (var path in paths)
        {
            var tables=AwardBios.Load(File.ReadAllBytes(path)).GetRomsipTables();
            byte[][] applied=null;
            var view=new RomsipEditorView(new RomsipEditorActions { Current=()=>applied??tables,Loaded=()=>tables,
                Apply=(data,what)=>{ applied=data; return true; },LibraryDir=()=>"Library/ROMSIP" });
            var host=new Window { Content=view,Opacity=0,ShowInTaskbar=false };
            host.Show();
            view.Reload();
            var library=Descendants(view).OfType<ListBox>().Single(b=>b.GetType()==typeof(ListBox));
            library.SelectedItem=library.Items.Cast<RomsipItem>().First(x=>x.Tables.Length==10);
            bool done=false;
            host.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                var win=app.Windows.OfType<Window>().Single(w=>w!=host);
                var ui=Descendants(win).ToList();
                var grid=ui.OfType<DataGrid>().Single();
                if (grid.Items.Count!=256) throw new Exception("Mixed library comparison failed");
                var readback=ui.OfType<TextBox>().Single(b=>b.MaxLength==10);
                readback.Text="0x"+RomsipAnalysis.Analyze(tables)[0].ExpectedBits.ToString("X8");
                if (!ui.OfType<TextBlock>().Any(t=>t.Text.Contains("five delay fields match")))
                    throw new Exception("Masked E4 comparison failed");
                readback.Text="xyz";
                if (!ui.OfType<TextBlock>().Any(t=>t.Text.Contains("hexadecimal digits")))
                    throw new Exception("Invalid E4 value accepted");
                ui.OfType<ComboBox>().Single().SelectedIndex=13;
                if (grid.Items.Count!=16) throw new Exception("FID filter failed");
                var boxes=ui.OfType<CheckBox>().ToList();
                void Toggle(string name)
                {
                    var box=boxes.Single(b=>Equals(b.Content,name));
                    box.IsChecked=box.IsChecked!=true;
                    box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Toggle("Show library set");
                Toggle("Group identical CPU halves");
                if (grid.Items.Count!=tables.Select(t=>Convert.ToBase64String(t,128,128)).Distinct().Count())
                    throw new Exception("Grouping failed");
                Toggle("Only flagged rows");
                Toggle("Only flagged rows");
                ui.OfType<Button>().Single(b=>Equals(b.Content,"Go to working row")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                done=true;
            }));
            Descendants(view).OfType<Button>().Single(b=>Equals(b.Content,"Compare FIDs / S2K...")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!done || view.HasPendingEdits || (int)typeof(RomsipEditorView).GetField("focused",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(view)!=0xe5)
                throw new Exception("Comparison navigation changed the image or reached the wrong row");
            void Click(string caption) => Descendants(view).OfType<Button>().Single(b=>Equals(b.Content,caption))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Edit(bool cancel)
            {
                host.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    var dlg=app.Windows.OfType<PickDialog>().Single();
                    var controls=Descendants(dlg).ToList();
                    if (!controls.OfType<TextBlock>().Any(x=>x.Text.Contains("Experimental mapping")))
                        throw new Exception("Missing experimental warning");
                    var boxes=controls.OfType<ComboBox>().ToList();
                    int[] values={8,2,4,4,2};
                    for (int j=0;j<values.Length;j++) boxes[j].SelectedValue=values[j];
                    if (cancel) dlg.DialogResult=false;
                    else controls.OfType<Button>().Single(b=>Equals(b.Content,"Stage edit")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
                Click("Edit S2K timings...");
            }
            Edit(true);
            if (view.HasPendingEdits) throw new Exception("Cancel changed timings");
            Edit(false);
            if (!view.HasPendingEdits || applied!=null) throw new Exception("Timing edit was not staged");
            Click("Undo");
            if (view.HasPendingEdits) throw new Exception("Undo failed");
            Click("Redo");
            Click("Apply edits to image");
            var expected=Romsip.Join(tables);
            expected[0xe6]=0x28;
            expected[0xe7]=0x27;
            if (view.HasPendingEdits || !Romsip.Join(applied).SequenceEqual(expected)) throw new Exception("Apply changed unexpected bytes");
            host.Close();
            Console.WriteLine("PASS timing comparison "+path);
        }
        app.Shutdown();
    }

    [STAThread]
    static void Main(string[] args)
    {
        if (args[0]=="timings") { CheckTimings(args.Skip(1).ToArray()); return; }
        if (args[0]=="colors") { CheckColors(args.Skip(1).ToArray()); return; }
        var build = typeof(NF2BiosTool.MainWindow).GetMethod("BuildExtension",BindingFlags.Static|BindingFlags.NonPublic);
        foreach (var path in args.Skip(1))
        {
            Console.WriteLine(path);
            var image = File.ReadAllBytes(path);
            if (args[0]=="sets") { CheckEditor(image,true); return; }
            if (args[0]=="scroll" || args[0]=="editor" || args[0]=="spacing")
            {
                var set=new TweakSet { Name="Scrolling" };
                for (int i=0;i<32;i++)
                {
                    var setting=new TweakSetting { ExtensionPage=i<27 ? "" : i<30 ? "Nested" : "Nested/More" };
                    setting.Item.Name="Field "+i.ToString("D2");
                    if (args[0]=="spacing")
                    {
                        setting.BlankLineAbove=i==0 || i==3 || i==7 || i==21 || i==27;
                        if (i%2==0) setting.Item.Help="First line\nHelp wraps across several lines in the right pane.";
                        setting.SubItem=i==0 || i==4 || i==27;
                        if (i==4) setting.Item.Name=setting.Item.Name.PadRight(41,'x');
                    }
                    setting.Item.CmosIndex=0x40+i/8;
                    setting.Item.CmosMask=1<<(i%8);
                    setting.Item.Options.AddRange(new[]{"Auto","On"});
                    set.Settings.Add(setting);
                }
                var built=(Tuple<byte[],bool,string>)build.Invoke(null,new object[]{image,set.ToXml(),1});
                if (args[0]=="editor") { CheckEditor(built.Item1); return; }
                var launcher=Check(built.Item1,1);
                if (launcher.Controls().Count()!=32 || launcher.Extension.Count!=28) throw new Exception("Lost nested rows");
                continue;
            }
            if (args[0]=="tabs" || args[0]=="auto-layout")
            {
                var mode=args[0]=="tabs" ? ExtensionLayout.Tabbed : ExtensionLayout.Automatic;
                var set=new TweakSet { Name="Tuning",Layout=mode };
                set.ExtensionPages.AddRange(new[]{"Memory","Memory/Details","Bus","Empty"});
                foreach (string pathName in new[]{"Memory","Memory/Details","Bus"})
                {
                    var setting=new TweakSetting { ExtensionPage=pathName };
                    setting.Item.Name="Choice "+set.Settings.Count;
                    setting.Item.CmosIndex=0x40+set.Settings.Count;
                    setting.Item.CmosMask=3;
                    setting.Item.Options.AddRange(new[]{"Auto","On","Off"});
                    set.Settings.Add(setting);
                }
                var built=(Tuple<byte[],bool,string>)build.Invoke(null,new object[]{image,set.ToXml(),1});
                var bios=AwardBios.Load(built.Item1);
                var ext=bios.Modules.Single(m=>m.TypeId==0x407F).GetData();
                LayoutFormat.Current=LayoutFormat.FromAwardext(ext);
                var model=SetupScreen.Load(bios.SystemModule.GetData(),bios.Modules.Single(m=>m.TypeId==0x4029).GetData(),ext,TweaksMenu.PageModuleOf(bios));
                var entry=model.Items.Single(x=>x.Extension!=null);
                var saved=TweakSet.FromXml(TweakSet.ReadExtension(bios,entry).ToXml());
                if (saved.Layout!=mode || entry.ExtensionTabbed!=set.UsesTabs(model.Tabbed) ||
                    !saved.ExtensionPages.SequenceEqual(set.ExtensionPages) || saved.Settings.Count!=3)
                    throw new Exception("Extension layout round trip");
                var ui=new SetupScreenUi();
                ui.SetModel(model,false);
                ui.GoTo(entry.Page);
                ui.SelectOffset(entry.Offset);
                ui.Key(UiKey.Enter);
                if (entry.ExtensionTabbed)
                {
                    if (ui.ExtensionPage.Name!="Memory" || ui.Draw().Ch[1,2]!='M') throw new Exception("Missing first tab");
                    ui.Key(UiKey.Down);
                    ui.Key(UiKey.Enter);
                    if (ui.ExtensionPage.Name!="Details") throw new Exception("Nested tab page");
                    ui.Key(UiKey.Left);
                    if (ui.ExtensionPage.Name!="Details") throw new Exception("Tabs switched from a subpage");
                    ui.Key(UiKey.Escape);
                    ui.Key(UiKey.Right);
                    if (ui.ExtensionPage.Name!="Bus") throw new Exception("Right tab");
                    ui.Key(UiKey.Left);
                    ui.Click(1,11,false);
                    if (ui.ExtensionPage.Name!="Bus") throw new Exception("Click tab");
                    ui.Key(UiKey.Plus);
                    ui.Key(UiKey.Escape);
                    if (model.Value(entry.Extension[1].Extension[0])!=1 || ui.PopupOpen) throw new Exception("Tab value not kept");
                }
                else if (ui.ExtensionPage!=entry) throw new Exception("Classic launcher");
                Console.WriteLine("PASS "+mode+" tabbed="+entry.ExtensionTabbed);
                continue;
            }
            if (args[0]=="native" || args[0]=="native-standard")
            {
                TweaksMenu.SelectedPage=0;
                var award=AwardBios.Load(image);
                var lm=award.Modules.Single(m=>m.TypeId==0x4029);
                var xm=award.Modules.Single(m=>m.TypeId==0x407F);
                var sys=award.SystemModule.GetData();
                var lang=lm.GetData();
                var ext=xm.GetData();
                LayoutFormat.Current=LayoutFormat.FromAwardext(ext);
                var st=TweaksMenu.Detect(sys,lang);
                if (!st.Relocated) TweaksMenu.Relocate(sys,ext,args[0]=="native" && st.CanPackExtra && st.ExtraRange);
                TweaksMenu.SelectedPage=1;
                var info=LiveValues.Detect(sys,lang,ext);
                if (info.Unsupported!=null) throw new Exception(info.Unsupported);
                var def=new TweaksMenu.ItemDef { Name="Test",CmosIndex=0x41,CmosMask=6,
                    Row=TweaksMenu.NextRow(AwardSetup.Parse(sys,lang),1) };
                def.Options.AddRange(new[]{"Auto","Disabled","Enabled"});
                int record=TweaksMenu.WriteItem(sys,ref lang,-1,def,ext:ext);
                var rom=new NftRom();
                var field=new NftField { CmosIndex=0x41,CmosMask=6 };
                field.Actions.Add(new NftAction { PciAddress=0x80000080,WriteMask=16,Multiplier=16 });
                field.Lut.AddRange(new ushort[]{0,1});
                rom.Fields.Add(field);
                var line=LiveValues.Suggest(sys,lang,rom).Single(l=>l.After==record);
                line.Inline=true;
                if (line.Placeholder!="????????") throw new Exception("Missing decoded width");
                var original=(byte[])sys.Clone();
                int free=TweaksMenu.Detect(sys,lang).FreeRecords;
                var lines=new System.Collections.Generic.List<LiveLine>{line};
                if (free>=4)
                {
                    def.Name="Test B";
                    def.Row=TweaksMenu.NextRow(AwardSetup.Parse(sys,lang),1);
                    def.CmosIndex=0x42;
                    int second=TweaksMenu.WriteItem(sys,ref lang,-1,def,ext:ext);
                    field.CmosIndex=0x42;
                    var other=LiveValues.Suggest(sys,lang,rom).Single(l=>l.After==second);
                    other.Inline=true;
                    lines.Add(other);
                    original=(byte[])sys.Clone();
                    free=TweaksMenu.Detect(sys,lang).FreeRecords;
                }
                LiveValues.Apply(sys,ref lang,ext,1,lines);
                LiveValues.SetLinks(sys,ref lang,ext,new ItemLink[0]);
                award.ReplaceModule(award.SystemModule,sys,null);
                award.ReplaceModule(lm,lang,null);
                award.ReplaceModule(xm,ext,null);
                var reload=AwardBios.Load(award.Build(null));
                sys=reload.SystemModule.GetData();
                lang=reload.Modules.Single(m=>m.TypeId==0x4029).GetData();
                ext=reload.Modules.Single(m=>m.TypeId==0x407F).GetData();
                var readings=SetupScreen.Load(sys,lang,ext).InlineValues;
                if (LiveValues.Detect(sys,lang,ext).Lines.Count!=lines.Count ||
                    lines.Any(l=>readings[l.After]!=10))
                    throw new Exception("Native current value lost on reload");
                var live=LiveValues.Detect(sys,lang,ext);
                // Optional Unicorn test of the actual saved handler chain.
                string emulator=Environment.GetEnvironmentVariable("NF2_LIVE_TEST");
                if (!string.IsNullOrEmpty(emulator))
                {
                    var start=new System.Diagnostics.ProcessStartInfo("python",
                        $"\"{emulator}\" {live.Slot} {live.PutsFar} {lines.Count}")
                        { UseShellExecute=false,RedirectStandardInput=true,CreateNoWindow=true };
                    using (var proc=System.Diagnostics.Process.Start(start))
                    {
                        proc.StandardInput.BaseStream.Write(sys,0,sys.Length);
                        proc.StandardInput.Close();
                        proc.WaitForExit();
                        if (proc.ExitCode!=0) throw new Exception("Native dispatcher emulation failed");
                    }
                }
                var active=TweaksMenu.Detect(sys,lang);
                if (active.ExtraRange)
                {
                    if (active.FreeRecords>=free || active.Limit>live.Block-16 ||
                        live.Block+live.BlockSize>active.CheckEnd-2)
                        throw new Exception("Current value space was not reserved");
                    foreach (int p in new[]{active.RangeEnd,live.Block,active.CheckEnd-1})
                    {
                        var broken=(byte[])sys.Clone();
                        broken[0x10000+p]^=1;
                        if (TweaksMenu.Detect(broken,lang).Unsupported==null)
                            throw new Exception("Unowned bytes accepted in extra setup range");
                    }
                }
                LiveValues.Apply(sys,ref lang,ext,1,new LiveLine[0]);
                if (!sys.SequenceEqual(original) || TweaksMenu.Detect(sys,lang).FreeRecords!=free)
                    throw new Exception("Removing the reading did not restore the system BIOS");
                Console.WriteLine("PASS native, {0} bytes at F000:{1:X4}, {2} records left",live.BlockSize,live.Block,active.FreeRecords);
                continue;
            }
            if (args[0]=="empty")
            {
                var award = AwardBios.Load(image);
                var lm = award.Modules.Single(m=>m.TypeId==0x4029);
                var xm = award.Modules.Single(m=>m.TypeId==0x407F);
                var sys = award.SystemModule.GetData();
                var lang = lm.GetData();
                var ext = xm.GetData();
                LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
                var st = TweaksMenu.Detect(sys,lang);
                if (!st.Relocated) TweaksMenu.Relocate(sys,ext,st.CanPackExtra && st.ExtraRange);
                TweaksMenu.AddSubmenu(sys,ref lang,1,"Advanced Tweaks");
                int page = TweaksMenu.SelectedPage;
                TweaksMenu.EnsureNotEmpty(sys,ref lang,page);
                award.ReplaceModule(award.SystemModule,sys,null);
                award.ReplaceModule(lm,lang,null);
                award.ReplaceModule(xm,ext,null);
                st = TweaksMenu.Detect(sys,lang);
                Console.WriteLine("Page {0} end {1:X} limit {2:X}",page,st.RangeEnd,st.Limit);
                var single = new TweakSet { Name = "Tweaks" };
                var setting = new TweakSetting();
                setting.Item.Name = "Test";
                setting.Item.CmosIndex = 0x41;
                setting.Item.CmosMask = 6;
                setting.Item.Options.AddRange(new[]{"Auto","On","Off"});
                single.Settings.Add(setting);
                var output = (Tuple<byte[],bool,string>)build.Invoke(null,new object[]{award.Build(null),single.ToXml(),page});
                var entry = Check(output.Item1,page);
                if (entry.Offset != st.RangeEnd-25 || entry.Extension.Single().Name != "Test" || output.Item2)
                    throw new Exception("Expected a replacement launcher and unchanged ISA ROM");
                var restored=AwardBios.Load(TweaksMenu.RemoveExtension(output.Item1));
                var hostItems=AwardSetup.Parse(restored.SystemModule.GetData(),restored.Modules.Single(m=>m.TypeId==0x4029).GetData())
                    .Items.Where(i=>i.Page==page).ToList();
                if (hostItems.Count!=1 || hostItems[0].Name.Trim()!="DUMMY")
                    throw new Exception("Empty native page lost its placeholder");
                continue;
            }
            if (args[0]=="inspect") { Check(image,0); continue; }
            if (args[0]=="combined" || args[0]=="current" || args[0]=="combined-tabs")
            {
                var memory=TweakSet.FromXml(File.ReadAllText("src/NF2BiosTool/Tests/Sets/nForce2 memory tweaks + Command Rate + per-DIMM drive (experimental).nf2tweaks"));
                var sip=TweakSet.FromXml(File.ReadAllText("src/NF2BiosTool/Tests/Sets/nForce2 ROMSIP bytes (experimental).nf2tweaks"));
                memory.Name="Tweaks";
                byte[] Install(byte[] data,TweakSet set) =>
                    ((Tuple<byte[],bool,string>)build.Invoke(null,new object[]{data,set.ToXml(),1})).Item1;
                SetupScreen Open(AwardBios b)
                {
                    var ext=b.Modules.Single(m=>m.TypeId==0x407F).GetData();
                    LayoutFormat.Current=LayoutFormat.FromAwardext(ext);
                    return SetupScreen.Load(b.SystemModule.GetData(),b.Modules.Single(m=>m.TypeId==0x4029).GetData(),ext,TweaksMenu.PageModuleOf(b));
                }
                var firstImage=Install(image,memory);
                if (args[0]=="current") { CheckEditor(firstImage,current:true); return; }
                var firstBios=AwardBios.Load(firstImage);
                var combined=TweakSet.ReadExtension(firstBios,Open(firstBios).Items.Single(i=>i.Extension!=null));
                bool tabbed=args[0]=="combined-tabs";
                if (tabbed)
                {
                    combined.Layout=ExtensionLayout.Tabbed;
                    combined.ExtensionPages.AddRange(new[]{"Memory","ROMSIP"});
                    foreach (var row in combined.Settings) row.ExtensionPage="Memory";
                }
                combined=combined.WithExtensionSet(sip,tabbed ? "ROMSIP" : "",ApplyMode.Add);
                foreach (var setting in combined.Settings)
                    setting.ExtensionCurrent=LiveValues.ExtensionField(setting)!=null;
                var finalImage=Install(firstImage,combined);
                var finalBios=AwardBios.Load(finalImage);
                if (finalBios.IsaModules.Count>1)
                {
                    var warnings=finalBios.IsaWarnings();
                    // The MSI B5 ROM includes conditional D0F3 48h writes. ASUS A6 only
                    // shares memory and drive settings with these two sets.
                    bool expectsEarly=finalBios.IsaModules.Any(m=>m.Name=="Delta2_ISA_orom_B5.BIN");
                    if (warnings.Any(x=>x.Contains("override early writes") && x.Contains("48h"))!=expectsEarly ||
                        !warnings.Any(x=>x.Contains("90h mask")))
                        throw new Exception("Missing existing ISA ROM conflict warning");
                }
                var model=Open(finalBios);
                var root=model.Items.Single(i=>i.Extension!=null);
                var restoredSet=TweakSet.ReadExtension(finalBios,root);
                if (!restoredSet.Settings.Any(x=>x.ExtensionCurrent) ||
                    !restoredSet.Settings.Select(x=>x.ExtensionCurrent).SequenceEqual(combined.Settings.Select(x=>x.ExtensionCurrent)))
                    throw new Exception("Current value flags lost");
                var numbers=root.Controls().Where(i=>i.ExtensionNumber).ToList();
                if (restoredSet.Settings.Count!=34 || numbers.Count!=5 || numbers.Any(i=>i.Max!=255 || i.Options.Count!=0) ||
                    numbers.Select(i=>i.CmosIndex).Distinct().Count()!=5 ||
                    !restoredSet.Settings.Select(x=>x.Writes.Count).SequenceEqual(combined.Settings.Select(x=>x.Writes.Count)))
                    throw new Exception("Combined extension lost controls or writes");
                var ui=new SetupScreenUi();
                var field=numbers.First();
                ui.SetModel(model,false);
                model.SetValue(field,0);
                ui.GoTo(root.Page);
                ui.SelectOffset(root.Offset);
                ui.Key(UiKey.Enter);
                var lang=finalBios.Modules.Single(m=>m.TypeId==0x4029).GetData();
                var sys=finalBios.SystemModule.GetData();
                int table=BitConverter.ToUInt16(sys,65536+TweaksMenu.Detect(sys,lang).RangeEnd+12+26);
                void ExpectReading(string name,uint register,string expected,string placeholder)
                {
                    var item=root.Controls().Single(x=>x.Name==name);
                    int descriptor=table+6+16*(-item.Offset-1);
                    int live=BitConverter.ToUInt16(lang,descriptor+8)+41;
                    int fmt=lang[live+7];
                    uint raw=(register>>lang[live+6])&BitConverter.ToUInt16(lang,live+4);
                    string actual=fmt==1 ? (raw+1)+"T" : raw.ToString((fmt&32)!=0 ? "X" : "D");
                    if ((fmt&128)!=0)
                    {
                        int map=BitConverter.ToUInt16(lang,live+8);
                        for (int j=0;j<lang[map];j++)
                        {
                            int entry=map+1+j*4;
                            if (BitConverter.ToUInt16(lang,entry)==raw)
                                actual=item.Options[lang[entry+2]].Substring(0,lang[entry+3]);
                        }
                    }
                    if (actual!=expected || item.ExtensionCurrentPlaceholder!=placeholder)
                        throw new Exception(name+" decoded to "+actual+" ("+item.ExtensionCurrentPlaceholder+")");
                    ui.SelectExtension(ui.ExtensionPage.Extension.IndexOf(item));
                    var view=ui.Draw();
                    string prefix="("+placeholder+") [";
                    if (!Enumerable.Range(1,22).Any(r=>new string(Enumerable.Range(31-prefix.Length,prefix.Length)
                        .Select(c=>view.Ch[r,c]).ToArray())==prefix))
                        throw new Exception("Missing preview width for "+name);
                }
                ExpectReading("tREF",0x00020c30,"3120","????");
                ExpectReading("tREF",0x1264,"4708","????");
                ExpectReading("Auto Precharge",0x00020c30,"Enabled","????????");
                ExpectReading("Auto Precharge",0x1264,"Disabled","????????");
                ExpectReading("Data Scavenged Rate",0x1264,"Normal","??????");
                ExpectReading("DIMM1 Drive Strength",0x11111111,"1","??");
                ExpectReading("DIMM1 Drive Strength",0xa57b39ce,"39","??");
                ExpectReading("Command Rate",0xa57b39ce,"2T","?T");
                if (tabbed) ui.Key(UiKey.Right);
                ui.SelectExtension(ui.ExtensionPage.Extension.IndexOf(field));
                var inline=ui.Draw();
                if (!Enumerable.Range(1,22).Any(r=>new string(Enumerable.Range(24,7).Select(c=>inline.Ch[r,c]).ToArray())=="(???) ["))
                    throw new Exception("Missing inline current value");
                ui.Key(UiKey.Enter);
                ui.Draw();
                foreach (char digit in "259") ui.Key(UiKey.Digit,digit);
                ui.Key(UiKey.Back);
                foreach (char digit in "55") ui.Key(UiKey.Digit,digit);
                ui.Key(UiKey.Enter);
                ui.Key(UiKey.Enter);
                ui.Key(UiKey.Digit,'0');
                ui.Key(UiKey.Escape);
                if (model.Value(field)!=0) throw new Exception("Number staged before F5");
                ui.Key(UiKey.F5);
                if (model.Value(field)!=255) throw new Exception("Decimal entry failed");
                if (!finalImage.SequenceEqual(Install(finalImage,restoredSet))) throw new Exception("CMOS assignments changed on reopen");
                Console.WriteLine("PASS "+args[0]+", language bytes "+lang.Length+", renderer bytes "+
                    (lang.Length-BitConverter.ToUInt16(sys,65536+TweaksMenu.Detect(sys,lang).RangeEnd+12+29)));
                continue;
            }
            if (args[0]=="portable" || args[0]=="early" || args[0]=="pages")
            {
                bool pages=args[0]=="pages";
                var input=pages ? new TweakSet { Name="Settings" } : TweakSet.FromXml(File.ReadAllText(
                    args[0]=="early" ? "src/NF2BiosTool/Tests/Sets/nForce2 S2K bus (experimental).nf2tweaks" : "src/NF2BiosTool/Tests/MemoryCommandRate.nf2tweaks"));
                input.Name="Settings";
                input.ExtensionPages.Add("Advanced");
                int hostId=1;
                ScreenItem Read(byte[] data,out TweakSet settings)
                {
                    var b=AwardBios.Load(data);
                    var ext=b.Modules.Single(m=>m.TypeId==0x407F).GetData();
                    LayoutFormat.Current=LayoutFormat.FromAwardext(ext);
                    var model=SetupScreen.Load(b.SystemModule.GetData(),b.Modules.Single(m=>m.TypeId==0x4029).GetData(),ext,TweaksMenu.PageModuleOf(b));
                    var root=model.Items.Single(x=>x.Extension!=null);
                    settings=TweakSet.ReadExtension(b,root);
                    return root;
                }
                byte[] Rebuild(byte[] data,TweakSet settings)
                {
                    return ((Tuple<byte[],bool,string>)build.Invoke(null,new object[]{data,settings.ToXml(),hostId})).Item1;
                }
                var first=Rebuild(image,input);
                var originalIsa=AwardBios.Load(image).IsaModules;
                var installedBios=AwardBios.Load(first);
                foreach (var old in originalIsa)
                    if (!installedBios.IsaModules.Single(m=>m.TypeId==old.TypeId).GetData().SequenceEqual(old.GetData()))
                        throw new Exception("Installing extension replaced an existing ISA ROM");
                if (args[0]=="portable" && originalIsa.Count>0)
                {
                    if (installedBios.ExtensionRom.TypeId!=0x40A5) throw new Exception("Expected second ISA slot");
                    bool protectedRom=false;
                    try { installedBios.RemoveModule(installedBios.ExtensionRom); }
                    catch (InvalidOperationException) { protectedRom=true; }
                    if (!protectedRom) throw new Exception("Raw removal detached active extension");
                    installedBios.MoveIsa(installedBios.ExtensionRom,-1);
                    first=installedBios.Build(null);
                }
                var launcher=Read(first,out var recovered);
                if (!launcher.Extension.Last().Extension.Single().Placeholder ||
                    recovered.Settings.Sum(x=>x.Writes.Count)!=input.Settings.Sum(x=>x.Writes.Count) ||
                    recovered.Settings.Count(x=>x.Early)!=input.Settings.Count(x=>x.Early))
                    throw new Exception("Recovery lost actions or empty page");
                recovered.Name="Renamed";
                var extra=new TweakSetting { ExtensionPage="Advanced" };
                extra.Item.Name="New option";
                extra.Item.Help="Keep this help";
                extra.Item.CmosIndex=0x40;
                extra.Item.CmosMask=3;
                extra.Item.KeyInMax=3;
                recovered.Settings.Add(extra);
                recovered.ExtensionPages.Add("Advanced/Child");
                var second=Rebuild(first,recovered);
                if (args[0]=="portable" && originalIsa.Count>0 && AwardBios.Load(second).ExtensionRom.TypeId!=0x40A4)
                    throw new Exception("Editing changed ISA execution order");
                var edited=Read(second,out var after);
                var nested=edited.Extension.Last().Extension;
                if (edited.Offset!=launcher.Offset || edited.Name.Trim()!="Renamed" || nested.Count!=2 ||
                    !nested.Last().Extension.Single().Placeholder || after.Settings.Last().Item.KeyInMax!=3 ||
                    after.Settings.Last().Item.Help!=extra.Item.Help || after.Settings.Sum(x=>x.Writes.Count)!=input.Settings.Sum(x=>x.Writes.Count))
                    throw new Exception("Portable edit changed data");
                if (!second.SequenceEqual(Rebuild(second,after))) throw new Exception("Repeated build changed bytes");
                var cleared=AwardBios.Load(TweaksMenu.RemoveExtension(second));
                if (cleared.IsaModules.Count!=originalIsa.Count || originalIsa.Any(old=>
                    !cleared.IsaModules.Any(m=>m.Name==old.Name && m.GetData().SequenceEqual(old.GetData()))))
                    throw new Exception("Removing extension changed another ROM");
                if (TweakSet.IsExtensionRom(cleared.FindLegacyRomModule()) ||
                    cleared.EarlyHookInfo.State==EarlyHook.HookState.Applied ||
                    cleared.CommandRateHookInfo.State==CommandRateHook.HookState.Applied ||
                    SetupScreen.Load(cleared.SystemModule.GetData(),cleared.Modules.Single(m=>m.TypeId==0x4029).GetData(),
                        cleared.Modules.Single(m=>m.TypeId==0x407F).GetData(),TweaksMenu.PageModuleOf(cleared)).Items.Any(i=>i.Extension!=null))
                    throw new Exception("Extension removal left a launcher or hook");
                Console.WriteLine("PASS "+args[0]);
                continue;
            }
            var host = int.Parse(args[0]);
            var xml = File.ReadAllText("src/NF2BiosTool/Tests/MemoryCommandRate.nf2tweaks");
            var result = (Tuple<byte[],bool,string>)build.Invoke(null,new object[]{image,xml,host});
            if (Check(result.Item1,host).Extension.Count != TweakSet.FromXml(xml).Settings.Count) throw new Exception("Missing settings");
        }
    }
}
#endif
