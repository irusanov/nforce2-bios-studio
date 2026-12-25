using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    public partial class EmulatorWindow : Window
    {
        private byte[] rom;
        private string romName;
        private bool running;

        public EmulatorWindow()
        {
            InitializeComponent();
            ThemedWindow.Prepare(this);
        }

        /// <summary>Sets the ROM to run. The window can be opened without one and a file loaded later.</summary>
        public void SetRom(string name, byte[] data)
        {
            rom = data;
            romName = name;
            var info = OptionRom.Parse(data);
            RomText.Text = string.Format("{0}: {1}", name, info.Describe());
            RunButton.IsEnabled = info.HasSignature;
            StatusText.Foreground = Theme.Brush("TextSecondary");
            StatusText.Text = info.HasSignature
                ? "Ready. Set the CMOS values, then Run."
                : "This is not an option ROM: it has no 55AAh signature.";
        }

        private void LoadButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Choose an option ROM",
                Filter = "Option ROMs (*.bin;*.rom)|*.bin;*.rom|All files (*.*)|*.*",
            };
            if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files.Length > 0) LoadFile(files[0]);
        }

        private void LoadFile(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (fi.Length > 0x20000) throw new InvalidDataException("The file is too big for a legacy option ROM (128 KB limit).");
                SetRom(fi.Name, File.ReadAllBytes(path));
            }
            catch (Exception ex)
            {
                Dialogs.Show(this, ex.Message, "Load option ROM", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ZeroCmosButton_Click(object sender, RoutedEventArgs e)
        {
            Cmos75Box.Text = "00";
            Cmos76Box.Text = "00";
            Cmos77Box.Text = "00";
            Cmos78Box.Text = "00";
            CmosOtherBox.Text = "";
        }

        private static byte ParseByte(string text, string what)
        {
            string t = (text ?? "").Trim();
            if (t.Length == 0) return 0;
            if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t.Substring(2);
            byte v;
            if (!byte.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                throw new FormatException(what + " must be a hex byte (00-FF)");
            return v;
        }

        private EmuOptions ReadOptions()
        {
            var o = new EmuOptions();
            o.Cmos[0x75] = ParseByte(Cmos75Box.Text, "CMOS 75h");
            o.Cmos[0x76] = ParseByte(Cmos76Box.Text, "CMOS 76h");
            o.Cmos[0x77] = ParseByte(Cmos77Box.Text, "CMOS 77h");
            o.Cmos[0x78] = ParseByte(Cmos78Box.Text, "CMOS 78h");

            foreach (string token in CmosOtherBox.Text.Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = token.Split('=');
                if (kv.Length != 2) throw new FormatException("Other CMOS: write index=value, for example 79=0F");
                byte idx = ParseByte(kv[0], "CMOS index");
                if (idx > 0x7F) throw new FormatException("CMOS index " + kv[0] + " is above 7F");
                o.Cmos[idx] = ParseByte(kv[1], "CMOS value");
            }

            var keys = new List<ushort>();
            foreach (string token in KeysBox.Text.Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                ushort k;
                if (!ushort.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out k))
                    throw new FormatException("Keys: " + token + " is not a 16-bit hex value (for example 1C0D for Enter)");
                keys.Add(k);
            }
            o.KeyCodes = keys.ToArray();

            long limit;
            if (!long.TryParse(LimitBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit < 1000 || limit > 200000000)
                throw new FormatException("The instruction limit must be between 1000 and 200000000");
            o.MaxInstructions = limit;
            o.LogPortIo = LogIoCheck.IsChecked == true;
            return o;
        }

        private async void RunButton_Click(object sender, RoutedEventArgs e)
        {
            if (rom == null || running) return;

            EmuOptions options;
            try
            {
                options = ReadOptions();
            }
            catch (FormatException ex)
            {
                Dialogs.Show(this, ex.Message, "Emulator settings", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            running = true;
            RunButton.IsEnabled = false;
            StatusText.Foreground = Theme.Brush("TextSecondary");
            StatusText.Text = "Running...";

            var emu = new OptionRomEmulator(options);
            string error = null;
            byte[] image = rom;
            try
            {
                await Task.Run(() => emu.Run(image));
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            running = false;
            RunButton.IsEnabled = true;

            if (error != null)
            {
                StatusText.Foreground = Theme.Brush("DangerText");
                StatusText.Text = error;
                return;
            }

            SummaryBox.Text = emu.BuildSummary();
            ScreenBox.Text = emu.Screen.ToString();
            PciGrid.ItemsSource = emu.PciWrites;
            LogBox.Text = string.Join(Environment.NewLine, emu.Log.ToArray());

            bool ok = emu.Status == EmuStatus.Returned;
            StatusText.Foreground = ok ? Theme.Brush("SuccessText") : Theme.Brush("DangerText");
            string first = emu.Message;
            int nl = first.IndexOf('\r');
            if (nl > 0) first = first.Substring(0, nl);
            StatusText.Text = string.Format("{0}: {1} PCI writes, {2} instructions. {3}", romName, emu.PciWrites.Count, emu.Cpu.Count, first);
            ResultTabs.SelectedIndex = 0;
        }
    }
}
