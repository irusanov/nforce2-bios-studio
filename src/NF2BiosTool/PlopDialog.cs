using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// Builds a Plop Boot Manager option ROM (built in code): boot manager file, its settings (plpcfgbt), the ROM options
    /// (plpbtrom), the device it is bound to and the boot device label. Apply runs the callback and stays open on failure.
    /// </summary>
    public sealed class PlopDialog : ThemedWindow
    {
        public sealed class Source
        {
            public string Label { get; set; }
            public string Path { get; set; }
            public byte[] Data { get; set; }
        }

        public sealed class Target
        {
            public string Label { get; set; }
            public ushort VendorId { get; set; }
            public ushort DeviceId { get; set; }
            public object Module { get; set; }
            public bool IsLan { get; set; }
        }

        public sealed class Result
        {
            public byte[] Rom { get; set; }
            public Target Target { get; set; }
            public bool RenameBootLabel { get; set; }
            public bool RenameLanRomItem { get; set; }
            public string SourceLabel { get; set; }
            public PlopRom.Config Config { get; set; }
        }

        private readonly PlopRom.Template template;
        private readonly List<Source> sources;
        private readonly List<Target> targets;
        private readonly ComboBox sourceBox = new ComboBox(), targetBox = new ComboBox();
        private readonly ComboBox video = Combo(PlopRom.Config.VideoModes), defaultBoot = Combo(PlopRom.Config.DefaultBoots),
            usb1 = Combo(PlopRom.Config.Usb1Modes), font = Combo(PlopRom.Config.Fonts), hookMode = Combo(new[]
            {
                "BIOS boot device (PnP): pick it in the boot order, as LAN",
                "Before all boot devices (hook INT 19h)",
                "After all boot devices fail (hook INT 18h)",
            });
        private readonly CheckBox countdown = new CheckBox { Content = "Countdown, seconds:", VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBox seconds = new TextBox { Width = 50, Margin = new Thickness(6, 0, 0, 0) };
        private readonly CheckBox startHidden = new CheckBox { Content = "Start hidden (boot the default device without showing the menu)" };
        private readonly CheckBox starfield = new CheckBox { Content = "Starfield" };
        private readonly CheckBox zoom = new CheckBox { Content = "Zoom animation", Margin = new Thickness(12, 0, 0, 0) };
        private readonly CheckBox hotkey = new CheckBox { Content = "Startup hotkey", Margin = new Thickness(12, 0, 0, 0) };
        private readonly CheckBox romText = new CheckBox { Content = "Show the ROM's POST message" };
        private readonly CheckBox allowDisable = new CheckBox { Content = "Allow 'press D to disable' at POST (3 s)", Margin = new Thickness(12, 0, 0, 0) };
        private readonly CheckBox compress = new CheckBox { Content = "Compress (about 29 KB instead of 44 KB)" };
        private readonly CheckBox rename = new CheckBox();
        private readonly CheckBox renameItem = new CheckBox();
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        public PlopDialog(PlopRom.Template template, List<Source> sources, PlopRom.Info current, List<Target> targets, int target,
            string renameText, bool renameEnabled, bool renameChecked, string itemText, bool itemEnabled, Func<Result, bool> apply)
        {
            this.template = template;
            this.sources = sources;
            this.targets = targets;
            Title = "Plop Boot Manager (USB boot)";
            Width = 720;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            foreach (var s in sources) sourceBox.Items.Add(s.Label);
            foreach (var t in targets) targetBox.Items.Add(t.Label);
            sourceBox.SelectedIndex = sources.Count > 0 ? 0 : -1;
            targetBox.SelectedIndex = targets.Count > 0 ? Math.Max(0, Math.Min(target, targets.Count - 1)) : -1;
            rename.Content = renameText;
            renameItem.Content = itemText;
            Action updateLabels = () =>
            {
                bool lan = targetBox.SelectedIndex >= 0 && targets[targetBox.SelectedIndex].IsLan;
                rename.IsEnabled = lan && renameEnabled;
                renameItem.IsEnabled = lan && itemEnabled;
                rename.IsChecked = rename.IsEnabled && renameChecked;
                renameItem.IsChecked = renameItem.IsEnabled && renameChecked;
            };
            targetBox.SelectionChanged += (sender, args) => updateLabels();
            updateLabels();

            var o = current != null ? current.Options : new PlopRom.RomOptions();
            romText.IsChecked = !o.Hidden;
            allowDisable.IsChecked = o.AllowDisable;
            compress.IsChecked = current == null || o.Compress;
            hookMode.SelectedIndex = !o.ForceInt ? 0 : o.Int18 ? 2 : 1;
            if (current != null && current.Config != null) Show(current.Config);
            else if (sources.Count > 0) Show(PlopRom.Config.X1Preset(sources[0].Data));
            sourceBox.SelectionChanged += (s, e) => UpdateStatus();
            compress.Checked += (s, e) => UpdateStatus();
            compress.Unchecked += (s, e) => UpdateStatus();

            var root = new StackPanel { Margin = new Thickness(12) };
            root.Children.Add(Hint("Plop Boot Manager (www.plop.at, Elmar Hanlhofer) boots from USB on boards whose BIOS can't, with its own USB 1.1/2.0 drivers. " +
                "The tool builds the ROM like plpbtrom and plpcfgbt (same bytes) from the Plop downloads in Library\\Plop. The ROM's PnP header says it is a network boot device, " +
                "so bound to the LAN chip the BIOS boots it as 'LAN' in the boot order; Onboard LAN and its Boot ROM item must be enabled in setup."));

            var g = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            AddRow(g, row++, "Boot manager", sourceBox);
            AddRow(g, row++, "Device", targetBox);
            AddRow(g, row++, "Start", hookMode);
            AddRow(g, row++, "Video mode", video);
            AddRow(g, row++, "Default boot", defaultBoot);
            var cnt = new StackPanel { Orientation = Orientation.Horizontal };
            cnt.Children.Add(countdown);
            cnt.Children.Add(seconds);
            AddRow(g, row++, "", cnt);
            AddRow(g, row++, "", startHidden);
            AddRow(g, row++, "Font", font);
            AddRow(g, row++, "Force USB 1.1", usb1);
            var looks = new StackPanel { Orientation = Orientation.Horizontal };
            looks.Children.Add(starfield);
            looks.Children.Add(zoom);
            looks.Children.Add(hotkey);
            AddRow(g, row++, "", looks);
            var romRow = new StackPanel { Orientation = Orientation.Horizontal };
            romRow.Children.Add(romText);
            romRow.Children.Add(allowDisable);
            AddRow(g, row++, "ROM", romRow);
            AddRow(g, row++, "", compress);
            AddRow(g, row++, "Boot order", rename);
            AddRow(g, row++, "Setup item", renameItem);
            root.Children.Add(g);

            var presets = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var x1 = new Button { Content = "Settings like X1" };
            x1.Click += (s, e) => { var src = Selected(); if (src != null) Show(PlopRom.Config.X1Preset(src.Data)); };
            var stock = new Button { Content = "Plop defaults" };
            stock.Click += (s, e) => { var src = Selected(); if (src != null) Show(PlopRom.Config.Read(src.Data)); };
            presets.Children.Add(x1);
            presets.Children.Add(stock);
            root.Children.Add(presets);
            root.Children.Add(status);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var save = new Button { Content = "Save ROM...", Margin = new Thickness(0, 0, 6, 0) };
            var ok = new Button { Content = "Put in BIOS", MinWidth = 100, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new Thickness(0) };
            save.Click += (s, e) =>
            {
                var r = Build();
                if (r == null) return;
                var dlg = new SaveFileDialog { Title = "Save Plop ROM", Filter = "Option ROM (*.rom;*.bin)|*.rom;*.bin|All files (*.*)|*.*", FileName = "plpbt.rom", OverwritePrompt = true };
                if (dlg.ShowDialog(this) != true) return;
                try { File.WriteAllBytes(dlg.FileName, r.Rom); }
                catch (Exception ex)
                {
                    Dialogs.Error(this, "Save ROM failed", ex.Message);
                    return;
                }
                status.Text = string.Format("Saved {0} ({1} bytes).", dlg.FileName, r.Rom.Length);
            };
            ok.Click += (s, e) =>
            {
                var r = Build();
                if (r != null && apply(r)) DialogResult = true;
            };
            ok.IsEnabled = save.IsEnabled = template != null && sources.Count > 0;
            buttons.Children.Add(save);
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            root.Children.Add(buttons);

            Content = root;
            UpdateStatus();
        }

        private Source Selected()
        {
            int i = sourceBox.SelectedIndex;
            return i >= 0 && i < sources.Count ? sources[i] : null;
        }

        private void UpdateStatus()
        {
            if (template == null) { status.Text = "plpbtrom.c (plpbtrom 0.6 source) not found in Library\\Plop: it holds the ROM header the tool needs."; return; }
            var src = Selected();
            if (src == null) { status.Text = "No boot manager file (plpbtrom.bin) in Library\\Plop."; return; }
            status.Text = string.Format("{0}: {1} bytes ({2}). ROM header and decoder from {3}.", src.Label, src.Data.Length, PlopRom.VersionOf(src.Data), Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(template.Source))) ?? template.Source);
        }

        private void Show(PlopRom.Config c)
        {
            video.SelectedIndex = c.VideoMode;
            defaultBoot.SelectedIndex = c.DefaultBoot;
            countdown.IsChecked = c.Countdown;
            seconds.Text = c.CountdownSeconds.ToString();
            startHidden.IsChecked = c.StartHidden;
            starfield.IsChecked = c.Starfield;
            zoom.IsChecked = c.ZoomAnimation;
            hotkey.IsChecked = c.Hotkey;
            font.SelectedIndex = c.Font;
            usb1.SelectedIndex = c.ForceUsb1;
        }

        private Result Build()
        {
            try
            {
                var src = Selected();
                var target = targetBox.SelectedIndex >= 0 ? targets[targetBox.SelectedIndex] : null;
                if (src == null || template == null) throw new InvalidOperationException("No boot manager file or ROM header.");
                if (target == null) throw new InvalidOperationException("Pick the device the ROM is for.");
                int sec;
                if (!int.TryParse(seconds.Text.Trim(), out sec)) throw new ArgumentException("Countdown seconds must be a number (1-99).");
                var c = PlopRom.Config.Read(src.Data);
                c.VideoMode = Math.Max(0, video.SelectedIndex);
                c.DefaultBoot = Math.Max(0, defaultBoot.SelectedIndex);
                c.Countdown = countdown.IsChecked == true;
                c.CountdownSeconds = sec;
                c.StartHidden = startHidden.IsChecked == true;
                c.Starfield = starfield.IsChecked == true;
                c.ZoomAnimation = zoom.IsChecked == true;
                c.Hotkey = hotkey.IsChecked == true;
                c.Font = Math.Max(0, font.SelectedIndex);
                c.ForceUsb1 = Math.Max(0, usb1.SelectedIndex);
                var o = new PlopRom.RomOptions
                {
                    VendorId = target.VendorId, DeviceId = target.DeviceId,
                    Hidden = romText.IsChecked != true, AllowDisable = allowDisable.IsChecked == true, Compress = compress.IsChecked == true,
                    ForceInt = hookMode.SelectedIndex > 0, Int18 = hookMode.SelectedIndex == 2,
                };
                byte[] rom = PlopRom.Build(template, c.ApplyTo(src.Data), o);
                return new Result { Rom = rom, Target = target, RenameBootLabel = rename.IsEnabled && rename.IsChecked == true, RenameLanRomItem = renameItem.IsEnabled && renameItem.IsChecked == true, SourceLabel = src.Label, Config = c };
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, "Build Plop ROM", ex.Message, ex.ToString());
                return null;
            }
        }

        private static ComboBox Combo(IEnumerable<string> items)
        {
            var c = new ComboBox();
            foreach (var s in items) c.Items.Add(s);
            c.SelectedIndex = 0;
            return c;
        }

        private void AddRow(Grid g, int row, string caption, FrameworkElement e)
        {
            while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var c = new TextBlock { Text = caption, Margin = new Thickness(0, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
            var st = Application.Current != null ? Application.Current.TryFindResource("Caption") as Style : null;
            if (st != null) { c.Style = st; c.Margin = new Thickness(0, 4, 10, 4); c.VerticalAlignment = VerticalAlignment.Center; }
            Grid.SetRow(c, row);
            g.Children.Add(c);
            e.Margin = new Thickness(e.Margin.Left, 3, 0, 3);
            Grid.SetRow(e, row);
            Grid.SetColumn(e, 1);
            g.Children.Add(e);
        }

        private static TextBlock Hint(string text)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            var st = Application.Current != null ? Application.Current.TryFindResource("Hint") as Style : null;
            if (st != null) t.Style = st;
            return t;
        }
    }
}
