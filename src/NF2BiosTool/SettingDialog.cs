using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NF2BiosTool
{
    /// <summary>
    /// What a SettingDialog edits: the current setting, how to save it, and (optionally) the settings before and after it
    /// on the same page, so several settings can be edited one after another without closing the window.
    /// </summary>
    public interface ISettingSource
    {
        string Title { get; }
        MainWindow.TweakSettingData Load();
        /// <summary>Saves the setting to its target. False keeps the dialog as it is (nothing typed is lost).</summary>
        bool Save(MainWindow.TweakSettingData d);
        /// <summary>Where Save puts the setting, for the texts: "the image", "the extension".</summary>
        string Target { get; }
        /// <summary>-1 previous, +1 next: is there such a setting?</summary>
        bool CanMove(int direction);
        void Move(int direction);
        /// <summary>"3 of 21" or null.</summary>
        string Position { get; }
        IEnumerable<Tuple<int, int>> FreeRuns(int count, bool upper);
    }

    /// <summary>
    /// Adds or edits a setting of a custom page (built in code): label, help, CMOS slot, options with register values,
    /// register writes, typed number, early write, relative. Save runs the apply function; the dialog stays open when it
    /// fails, so nothing typed is lost. [Prev] [Next] walk the page's settings and Save / Save &amp; Close / Cancel let the user edit them one after another.
    /// </summary>
    public sealed class SettingDialog : ThemedWindow
    {
        private readonly ISettingSource source;
        private readonly Button prevButton = new Button { Content = "\u2039  Prev", MinWidth = 80, ToolTip = "Previous setting on this page (Alt+Left)" };
        private readonly Button nextButton = new Button { Content = "Next  \u203A", MinWidth = 80, ToolTip = "Next setting on this page (Alt+Right)" };
        private readonly TextBlock positionText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 6) };
        private readonly TextBlock statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 6), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ProgressBar progress = new ProgressBar { IsIndeterminate = true, Width = 90, Height = 4, Margin = new Thickness(0, 0, 10, 6), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        private readonly TextBlock hiddenHint;
        private DockPanel root, footer;
        private StackPanel buttonsPanel, navPanel;
        private string baseline;
        private bool busy, closingOk;

        /// <summary>True when at least one Save went through (the caller refreshes even after Cancel).</summary>
        public bool SavedAny { get; private set; }
        private readonly TextBox name = new TextBox { MaxLength = 28 };
        private readonly TextBox help = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 54, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly TextBox cmos = new TextBox { Width = 50, FontFamily = Theme.MonoFont, ToolTip = "CMOS index, hex" };
        private readonly TextBox mask = new TextBox { Width = 50, FontFamily = Theme.MonoFont, ToolTip = "Bits of that byte, hex, contiguous (e.g. 0F, 70)" };
        private readonly CheckBox keyIn = new CheckBox { Content = "Typed number, maximum (decimal)", VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox keyInHex = new CheckBox
        {
            Content = "Hex input", Margin = new Thickness(12,0,0,0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "The number is typed and shown in hex. A current value beside it is shown in hex too."
        };
        // Setup extension only: the running value beside the setting
        private readonly CheckBox current = new CheckBox
        {
            Content = "Show the current value", Margin = new Thickness(12,0,0,0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Shows the value the board runs with beside the setting, read from its first register or from the ROMSIP table."
        };
        private readonly TextBox keyInMax = new TextBox { Width = 60, Margin = new Thickness(6, 0, 0, 0), FontFamily = Theme.MonoFont };
        private readonly CheckBox early = new CheckBox { Content = "Write right after memory init (boot hook), not from the option ROM", Margin = new Thickness(0, 4, 0, 0) };
        private readonly CheckBox relative = new CheckBox { Content = "Relative: add value x multiplier to what the BIOS set", Margin = new Thickness(0, 4, 0, 0) };
        private readonly ObservableCollection<TweakOptionRow> options;
        private readonly ObservableCollection<TweakWriteRow> writes;
        private readonly DataGrid optionGrid, writeGrid;

        /// <summary>ami: the setting is on a page of this AMI setup, null on Award images.</summary>
        public SettingDialog(ISettingSource source, bool upperEnabled, bool canPickBits = true, Core.AmiSetup ami = null)
        {
            this.source = source;
            if (ami != null)
            {
                name.MaxLength = ami.MaxNewLabel;
                early.Content = "Write early in POST, before the PCI devices are set up, not at its end";
                help.ToolTip = string.Format("Lines are wrapped at {0} characters, as wide as the help box of setup.", Core.AmiSetup.HelpWidth);
            }
            var d = source.Load();
            Title = source.Title;
            Func<int, bool, IEnumerable<Tuple<int, int>>> pickBits = canPickBits ? (Func<int, bool, IEnumerable<Tuple<int, int>>>)source.FreeRuns : null;
            Width = 860;
            Height = 600;
            MinWidth = 640;
            MinHeight = 440;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            options = new ObservableCollection<TweakOptionRow>();
            writes = new ObservableCollection<TweakWriteRow>();
            hiddenHint = Hint("Show all hidden options before converting this setting to a typed number.");

            root = new DockPanel { Margin = new Thickness(12) };

            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.RowDefinitions.Add(new RowDefinition());
            top.RowDefinitions.Add(new RowDefinition());
            top.RowDefinitions.Add(new RowDefinition());
            AddRow(top, 0, "Label", name);
            AddRow(top, 1, "Item help", help);
            var slot = new StackPanel { Orientation = Orientation.Horizontal };
            slot.Children.Add(cmos);
            slot.Children.Add(Caption("Mask", new Thickness(10, 0, 6, 0)));
            slot.Children.Add(mask);
            string where = ami == null ? null : string.Format("the bytes for new settings ({0:X2}h\u2013{1:X2}h)", ami.NewSettingBytes.Item1, ami.NewSettingBytes.Item2);
            void AddPicker(bool upper)
            {
                var pick = new Button { Content = upper ? "Pick upper bits" : "Pick free bits",
                    Margin = new Thickness(10, 0, 0, 0), IsEnabled = pickBits != null && (!upper || upperEnabled) };
                ToolTipService.SetShowOnDisabled(pick, true);
                pick.ToolTip = where != null ? "Use " + where + ". Click again for another candidate." : upper && !upperEnabled ? "Enable upper CMOS on the BIOS patches tab first." :
                    (upper ? "Use only the enabled upper CMOS range. " : "Use lower CMOS (40h–79h). ") +
                    "Click again for another candidate. Firmware may use bits outside Setup.";
                pick.Click += (s, e) =>
                {
                    Commit();
                    int count = Math.Max(2, options.Count(o => !string.IsNullOrWhiteSpace(o.Label) || !string.IsNullOrWhiteSpace(o.Value)));
                    if (keyIn.IsChecked == true)
                    {
                        if (!int.TryParse(keyInMax.Text, out int max) || max < 1 || max > 255)
                        {
                            Dialogs.Show(this, "Enter a decimal maximum from 1 to 255 for a single CMOS byte.", Title);
                            return;
                        }
                        count = max + 1;
                    }
                    var runs = pickBits(count, upper).ToList();
                    if (runs.Count == 0)
                    {
                        Dialogs.Show(this, "No contiguous bits for " + count + " values in " +
                            (where != null ? where + "." : upper ? "the enabled upper CMOS range." : "lower CMOS (40h–79h)."), Title);
                        return;
                    }
                    int current = runs.FindIndex(r => string.Equals(cmos.Text.Trim(), r.Item1.ToString("X2"), StringComparison.OrdinalIgnoreCase)
                        && string.Equals(mask.Text.Trim(), r.Item2.ToString("X2"), StringComparison.OrdinalIgnoreCase));
                    var next = runs[(current + 1) % runs.Count];
                    cmos.Text = next.Item1.ToString("X2");
                    mask.Text = next.Item2.ToString("X2");
                };
                slot.Children.Add(pick);
            }
            AddPicker(false);
            if (ami == null) AddPicker(true);
            AddRow(top, 2, "CMOS", slot);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // footer: [Prev] [Next] n of m   status ...   [Save] [Save & Close] [Cancel]
            footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
            var buttons = buttonsPanel = new StackPanel { Orientation = Orientation.Horizontal };
            // not IsCancel: that would close at once, past the unsaved-changes question
            var cancel = new Button { Content = "Cancel", MinWidth = 80, ToolTip = "Close without saving (Esc)" };
            cancel.Click += (s, e) => Close();
            InputBindings.Add(new KeyBinding(new RelayCommand(Close), Key.Escape, ModifierKeys.None));
            var save = new Button { Content = "Save", MinWidth = 80, ToolTip = "Save this setting to " + source.Target + " and keep editing (Ctrl+S)" };
            save.Click += (s, e) => SaveCurrent(false);
            var saveClose = new Button { Content = "Save & Close", MinWidth = 110, IsDefault = true };
            saveClose.Click += (s, e) => SaveCurrent(true);
            buttons.Children.Add(save);
            buttons.Children.Add(saveClose);
            InputBindings.Add(new KeyBinding(new RelayCommand(() => SaveCurrent(false)), Key.S, ModifierKeys.Control));
            buttons.Children.Add(cancel);
            DockPanel.SetDock(buttons, Dock.Right);
            footer.Children.Add(buttons);
            var nav = navPanel = new StackPanel { Orientation = Orientation.Horizontal };
            prevButton.Click += (s, e) => MoveTo(-1);
            nextButton.Click += (s, e) => MoveTo(1);
            InputBindings.Add(new KeyBinding(new RelayCommand(() => MoveTo(-1)), Key.Left, ModifierKeys.Alt));
            InputBindings.Add(new KeyBinding(new RelayCommand(() => MoveTo(1)), Key.Right, ModifierKeys.Alt));
            nav.Children.Add(prevButton);
            nav.Children.Add(nextButton);
            nav.Children.Add(positionText);
            DockPanel.SetDock(nav, Dock.Left);
            footer.Children.Add(nav);
            var state = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            state.Children.Add(progress);
            state.Children.Add(statusText);
            footer.Children.Add(state);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var bottom = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            bottom.Children.Add(Hint("Each write: register = (register AND NOT mask) OR ((value x multiplier) AND mask), on PCI bus/device/function, dword register (hex). The multiplier shifts the value into place (100 = shift left 8) and can repeat it (11 = both nibbles)." + (ami == null ? RomsipHint : ami.RomsipProblem == null ? AmiRomsipHint : "")));
            var k = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            k.Children.Add(keyIn);
            k.Children.Add(keyInMax);
            keyIn.Checked += (s,e) => keyInHex.IsEnabled = true;
            keyIn.Unchecked += (s,e) => keyInHex.IsEnabled = false;
            k.Children.Add(keyInHex);
            k.Children.Add(current);
            bottom.Children.Add(k);
            bottom.Children.Add(hiddenHint);
            bottom.Children.Add(early);
            bottom.Children.Add(relative);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            var label = Caption("First row is Auto. Register values are hex. Blank uses the input number. Use skip for trailing options. Typed inputs beyond a lookup table skip writes." +
                (ami == null ? "" : string.Format(" Setup shows {0} characters of an option.", ami.MaxOption)), new Thickness(0, 8, 0, 4));
            label.TextWrapping = TextWrapping.Wrap;
            DockPanel.SetDock(label, Dock.Top);
            root.Children.Add(label);

            var grids = new Grid();
            grids.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            grids.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grids.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            optionGrid = MakeGrid(options);
            optionGrid.Columns.Add(Col("Option label", "Label", -1, false));
            optionGrid.Columns.Add(Col("Register value", "Value", 107, true));
            writeGrid = MakeGrid(writes);
            if (ami == null || ami.RomsipProblem == null) writeGrid.Columns.Add(TargetColumn());
            writeGrid.Columns.Add(Col("Bus", "Bus", 47, true));
            writeGrid.Columns.Add(Col("Dev", "Device", 47, true));
            writeGrid.Columns.Add(Col("Fn", "Function", 42, true));
            writeGrid.Columns.Add(Col("Reg", "Register", 52, true));
            writeGrid.Columns.Add(Col("Write mask", "WriteMask", -1, true));
            writeGrid.Columns.Add(Col("Multiplier", "Multiplier", -1, true));
            Grid.SetColumn(optionGrid, 0);
            Grid.SetColumn(writeGrid, 2);
            grids.Children.Add(optionGrid);
            grids.Children.Add(writeGrid);
            root.Children.Add(grids);

            Content = root;
            Fill(d);
            Loaded += (s, e) => { name.Focus(); name.SelectAll(); };
            Closing += (s, e) =>
            {
                if (busy) { e.Cancel = true; return; }
                if (!closingOk && !LeaveCurrent("close")) e.Cancel = true;
            };
        }

        /// <summary>Shows a setting's values (first open, after a save, after Prev/Next).</summary>
        private void Fill(MainWindow.TweakSettingData d)
        {
            name.Text = d.Name ?? "";
            help.Text = d.Help ?? "";
            cmos.Text = d.Cmos ?? "";
            mask.Text = d.Mask ?? "";
            keyIn.IsChecked = d.KeyIn;
            keyIn.IsEnabled = keyInMax.IsEnabled = !d.HasHiddenOptions;
            keyInMax.Text = d.KeyInMax ?? "";
            keyInHex.IsChecked = d.KeyInHex;
            keyInHex.IsEnabled = d.KeyIn;
            current.IsChecked = d.ShowCurrent == true;
            current.Visibility = d.ShowCurrent.HasValue ? Visibility.Visible : Visibility.Collapsed;
            early.IsChecked = d.Early;
            relative.IsChecked = d.Relative;
            hiddenHint.Visibility = d.HasHiddenOptions ? Visibility.Visible : Visibility.Collapsed;
            options.Clear();
            foreach (var o in d.Options) options.Add(o);
            writes.Clear();
            foreach (var w in d.Writes) writes.Add(w);
            Title = source.Title;
            baseline = Fingerprint(Result());
            UpdateNav();
        }

        private void UpdateNav()
        {
            prevButton.IsEnabled = !busy && source.CanMove(-1);
            nextButton.IsEnabled = !busy && source.CanMove(1);
            positionText.Text = source.Position ?? "";
        }

        private static string Fingerprint(MainWindow.TweakSettingData d)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(d.Name).Append('\u0001').Append((d.Help ?? "").Replace("\r\n", "\n")).Append('\u0001').Append(d.Cmos).Append('\u0001').Append(d.Mask)
              .Append('\u0001').Append(d.KeyIn).Append(d.KeyInHex).Append(d.ShowCurrent).Append(d.KeyInMax).Append(d.Early).Append(d.Relative);
            foreach (var o in d.Options) sb.Append('\u0002').Append(o.Label).Append('\u0001').Append(o.Value);
            foreach (var w in d.Writes) sb.Append('\u0003').Append(w.Target).Append(w.Bus).Append(w.Device).Append(w.Function).Append(w.Register).Append(w.WriteMask).Append(w.Multiplier);
            return sb.ToString();
        }

        private bool Dirty()
        {
            Commit();
            return Fingerprint(Result()) != baseline;
        }

        /// <summary>Before Prev/Next/Cancel: unsaved edits are saved, dropped, or the move is called off.</summary>
        private bool LeaveCurrent(string what)
        {
            if (!Dirty()) return true;
            var r = Dialogs.Ask(this, DialogKind.Question, "Unsaved changes", "This setting has changes that are not saved yet.", null,
                new DialogChoice("Save", MessageBoxResult.Yes, ChoiceStyle.Primary) { IsDefault = true, Description = "Save them to " + source.Target + ", then " + what },
                new DialogChoice("Discard", MessageBoxResult.No, ChoiceStyle.Danger) { Description = "Drop the changes and " + what },
                DialogChoice.Cancel("Keep editing"));
            if (r == MessageBoxResult.Yes) return SaveNow();
            return r == MessageBoxResult.No;
        }

        private void MoveTo(int direction)
        {
            if (busy || !source.CanMove(direction)) return;
            if (!LeaveCurrent(direction < 0 ? "go to the previous setting" : "go to the next setting")) return;
            source.Move(direction);
            Fill(source.Load());
            statusText.Text = "";
            name.Focus();
            name.SelectAll();
        }

        /// <summary>Save, or Save &amp; Close. While saving everything is locked and a progress bar runs.</summary>
        private void SaveCurrent(bool close)
        {
            if (busy) return;
            Commit();
            if (!close && !Dirty()) { statusText.Text = "No changes to save."; statusText.Foreground = Theme.Brush("TextMuted"); return; }
            SetBusy(true);
            // let the progress state paint before the (blocking) image update runs
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                bool ok = false;
                try { ok = SaveNow(); }
                finally { SetBusy(false); }
                if (ok && close) { closingOk = true; DialogResult = true; }
            }));
        }

        /// <summary>Runs the save synchronously; on success reloads the saved setting. False: nothing changed.</summary>
        private bool SaveNow()
        {
            Commit();
            var data = Result();
            bool ok;
            try { ok = source.Save(data); }
            catch (Exception ex) { Dialogs.Error(this, Title, ex.Message, ex.ToString()); ok = false; }
            if (!ok)
            {
                statusText.Text = "Not saved.";
                statusText.Foreground = Theme.Brush("DangerText");
                return false;
            }
            SavedAny = true;
            Fill(source.Load());
            statusText.Text = "\u2713 Saved " + DateTime.Now.ToString("HH:mm:ss");
            statusText.Foreground = Theme.Brush("SuccessText");
            return true;
        }

        private void SetBusy(bool on)
        {
            busy = on;
            // everything but the footer's progress/status locks while the image is written
            foreach (UIElement child in root.Children) if (!ReferenceEquals(child, footer)) child.IsEnabled = !on;
            buttonsPanel.IsEnabled = !on;
            if (navPanel != null) navPanel.IsEnabled = !on;
            progress.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) { statusText.Text = "Saving to " + source.Target + "..."; statusText.Foreground = Theme.Brush("TextMuted"); }
            Cursor = on ? Cursors.Wait : null;
            UpdateNav();
        }

        private static DataGrid MakeGrid(System.Collections.IEnumerable source)
        {
            return new DataGrid
            {
                ItemsSource = source, AutoGenerateColumns = false, CanUserAddRows = true, CanUserDeleteRows = true, CanUserSortColumns = false,
                HeadersVisibility = DataGridHeadersVisibility.Column, SelectionUnit = DataGridSelectionUnit.FullRow,
            };
        }

        private const string RomsipTarget = " Target ROMSIP changes the ROMSIP table instead: Reg is the table offset, and all FIDs repeats the write in every 8-byte multiplier row from there. (1 = 0) is for typed numbers: 1 writes 0 into the table, because Setup keeps 0 for Auto.";
        internal const string RomsipHint = RomsipTarget + " It takes effect through the ROMSIP profile selector, on the reset after Save and Exit.";
        private const string AmiRomsipHint = RomsipTarget + " The next start writes the tables for 133, 166 and 200 MHz to the flash and restarts.";

        internal static DataGridColumn TargetColumn()
        {
            return new DataGridComboBoxColumn { Header = "Target", ItemsSource = TweakWriteRow.Targets, SelectedItemBinding = new Binding("Target"), Width = 150 };
        }

        private static DataGridTextColumn Col(string header, string path, double width, bool mono)
        {
            var c = new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = width < 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width) };
            if (mono) c.FontFamily = Theme.MonoFont;
            return c;
        }

        private void AddRow(Grid g, int row, string caption, UIElement e)
        {
            var c = Caption(caption, new Thickness(0, 4, 10, 4));
            c.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(c, row);
            g.Children.Add(c);
            var fe = e as FrameworkElement;
            if (fe != null) fe.Margin = new Thickness(0, 2, 0, 2);
            Grid.SetRow(e, row);
            Grid.SetColumn(e, 1);
            g.Children.Add(e);
        }

        private TextBlock Caption(string text, Thickness margin)
        {
            var t = new TextBlock { Text = text, Margin = margin, VerticalAlignment = VerticalAlignment.Center };
            var st = Application.Current != null ? Application.Current.TryFindResource("Caption") as Style : null;
            if (st != null) t.Style = st;
            t.Margin = margin;
            return t;
        }

        private TextBlock Hint(string text)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            var st = Application.Current != null ? Application.Current.TryFindResource("Hint") as Style : null;
            if (st != null) t.Style = st;
            return t;
        }

        private void Commit()
        {
            optionGrid.CommitEdit(DataGridEditingUnit.Row, true);
            writeGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }

        private MainWindow.TweakSettingData Result()
        {
            return new MainWindow.TweakSettingData
            {
                Name = name.Text, Help = help.Text, Cmos = cmos.Text, Mask = mask.Text,
                KeyIn = keyIn.IsChecked == true, KeyInHex = keyInHex.IsChecked == true, KeyInMax = keyInMax.Text,
                ShowCurrent = current.Visibility == Visibility.Visible ? current.IsChecked == true : (bool?)null,
                Options = options.Where(r => !string.IsNullOrWhiteSpace(r.Label) || !string.IsNullOrWhiteSpace(r.Value)).ToList(),
                Writes = writes.ToList(),
                Relative = relative.IsChecked == true, Early = early.IsChecked == true,
            };
        }
    }

    /// <summary>A command that runs an action (keyboard shortcuts of code-built windows).</summary>
    internal sealed class RelayCommand : ICommand
    {
        private readonly Action run;
        public RelayCommand(Action run) { this.run = run; }
        public event EventHandler CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object parameter) { return true; }
        public void Execute(object parameter) { run(); }
    }
}
