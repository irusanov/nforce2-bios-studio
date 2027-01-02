using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>A setup item (native page or Setup extension) that can pick the ROMSIP profile.</summary>
    public sealed class RomsipProfileField
    {
        public string Text { get; set; }
        public int CmosIndex { get; set; }
        public int Mask { get; set; }
        public List<string> Options { get; set; } = new List<string>();
        public int Min, Max;
        public List<bool> Hidden = new List<bool>();

        public string CheckOptions(IList<string> labels)
        {
            if (Min != 0 || Max != labels.Count || Options.Count != labels.Count + 1 ||
                Hidden.Take(labels.Count + 1).Any(h => h))
                return $"The selector needs Auto and {labels.Count} visible profiles, numbered 0 to {labels.Count}.";
            var names = new[] { "Auto" }.Concat(labels).ToList();
            for (int i = 0; i < names.Count; i++)
                if (string.IsNullOrWhiteSpace(names[i]) || !string.Equals(names[i], Options[i], StringComparison.OrdinalIgnoreCase))
                    return $"Option {i} is '{Options[i]}'. Expected '{names[i]}'. Reapply the profiles to update Setup.";
            return null;
        }
        public override string ToString() { return Text; }
    }

    /// <summary>
    /// Setup-selectable ROMSIP profiles: whole 256-byte tables (from the image, a library set or a file) stored in the
    /// BIOS and picked by one setup field (0 = Auto, the BIOS's own choice). See Core/RomsipProfiles.
    /// </summary>
    public sealed class RomsipProfilesDialog : ThemedWindow
    {
        public sealed class Source
        {
            public string Name;
            public Func<byte[][]> Tables;
            public Func<int, string> Role;   // optional: "used when" text per table (image sources)
            public override string ToString() { return Name; }
        }

        private sealed class Row
        {
            public string Label;
            public int OriginalValue;
            public string From;
            public byte[] Table;
        }

        private readonly RomsipProfiles.Info info;
        private readonly List<Row> rows = new List<Row>();
        private readonly StackPanel list = new StackPanel();
        private readonly ComboBox sourceBox = new ComboBox { MinWidth = 260, Margin = new Thickness(0, 0, 6, 6), VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox tableBox = new ComboBox { MinWidth = 300, Margin = new Thickness(0, 0, 6, 6), VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox fieldBox = new ComboBox { MinWidth = 420, Margin = new Thickness(0, 0, 6, 6), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBox indexBox = new TextBox { Width = 56, Margin = new Thickness(8, 0, 16, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBox maskBox = new TextBox { Width = 56, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel manual = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
        private readonly TextBlock fieldInfo = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        private readonly TextBlock footer = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button apply;
        private readonly Brush muted, warn;
        private const string ManualText = "Other CMOS bits (type index and mask)";

        public List<RomsipProfiles.Profile> Profiles { get; private set; }
        public int CmosIndex { get; private set; } = -1;
        public int CmosMask { get; private set; }
        public bool RemoveAll { get; private set; }

        public RomsipProfilesDialog(RomsipProfiles.Info info, IList<Source> sources, IList<RomsipProfileField> fields, Func<string> chooseFile)
        {
            this.info = info;
            Title = "Setup ROMSIP profiles";
            Width = 900;
            Height = 700;
            MinWidth = 720;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            muted = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.SlateGray;
            warn = (Brush)Application.Current?.TryFindResource("WarningTextBrush") ?? Brushes.DarkOrange;

            var root = new DockPanel { Margin = new Thickness(16) };

            // header
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            head.Children.Add(new TextBlock { Text = "Whole ROMSIP tables picked in BIOS Setup", FontWeight = FontWeights.SemiBold, FontSize = 14 });
            head.Children.Add(new TextBlock
            {
                Text = info.Ami ? "The setting's value 0 is Auto (the BIOS's own tables), 1 is the first profile, 2 the second and so on. After a change in setup the next start " +
                       "writes the chosen table over the ones for 133, 166 and 200 MHz in the flash chip and restarts. The one for 100 MHz never changes. The table's FSB bytes " +
                       "(00h-0Fh) and board bytes (50h-57h) stay those of this BIOS. Other ROMSIP settings change the chosen table." :
                       "The setup field's value 0 is Auto (the BIOS picks its own table as before), 1 is the first profile, 2 the second and so on. " +
                       "Auto leaves Award in control. Returning from a profile requests one stock update. " + (info.Direct ? "Save & Exit" : "POST") + " copies the selected table " +
                       "the way the BIOS handles a CPU Interface change. The BIOS keeps its own bytes " + info.KeptText + " from the slot (FSB clock row and board fields).",
                Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0),
            });
            if (!info.Ami || !info.Supported) head.Children.Add(new TextBlock { Text = info.Ami ? "Not available on this image: " + info.Reason : info.Describe(), Foreground = info.Supported ? muted : warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            // footer
            var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            if (info.State == RomsipProfiles.HookState.Applied)
            {
                var remove = CommandUi.Button("Remove profiles", () =>
                {
                    if (!Dialogs.Confirm(this, "Remove ROMSIP profiles", info.Ami ? "Remove the profiles and the setting that chooses one?" :
                        "Remove the profiles and both hooks? A verified selector will return to Auto only. If it can no longer be identified safely, its menu will stay unchanged.", "Remove", "Cancel", true)) return;
                    RemoveAll = true;
                    DialogResult = true;
                }, null, false, "Take the profiles and hooks out (the BIOS's own tables are untouched)");
                var dangerStyle = Application.Current?.TryFindResource("DangerOutlineButton") as Style;
                if (dangerStyle != null) remove.Style = dangerStyle;
                remove.Margin = new Thickness(0, 0, 18, 0);
                buttons.Children.Add(remove);
            }
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            apply = CommandUi.Button("Apply to image", Finish, CommandUi.Check, true, info.Ami ? "Write the profiles and the setting into the BIOS image" : "Write the profiles and hooks into the BIOS image (emulator-checked)");
            apply.Margin = new Thickness(0);
            buttons.Children.Add(cancel);
            buttons.Children.Add(apply);
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            foot.Children.Add(footer);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);

            // setup field
            var fieldCard = Card("Setup field");
            var fieldRow = new StackPanel { Orientation = Orientation.Horizontal };
            fieldRow.Children.Add(fieldBox);
            var copy = CommandUi.Button("Copy option names", CopyOptionNames, null, false, "Auto plus the profile labels, one per line, to paste as the item's options in the Setup editor");
            if (!info.Ami) fieldRow.Children.Add(copy);
            ((StackPanel)fieldCard.Child).Children.Add(fieldRow);
            manual.Children.Add(new TextBlock { Text = "CMOS index (hex)", VerticalAlignment = VerticalAlignment.Center });
            manual.Children.Add(indexBox);
            manual.Children.Add(new TextBlock { Text = "mask (hex)", VerticalAlignment = VerticalAlignment.Center });
            manual.Children.Add(maskBox);
            ((StackPanel)fieldCard.Child).Children.Add(manual);
            ((StackPanel)fieldCard.Child).Children.Add(fieldInfo);
            foreach (var f in fields) fieldBox.Items.Add(f);
            if (!info.Ami) fieldBox.Items.Add(ManualText);
            DockPanel.SetDock(fieldCard, Dock.Top);
            root.Children.Add(fieldCard);

            // add a profile
            var addCard = Card("Add a profile");
            var addRow = new WrapPanel();
            foreach (var s in sources) sourceBox.Items.Add(s);
            addRow.Children.Add(sourceBox);
            addRow.Children.Add(tableBox);
            var add = CommandUi.Button("Add", AddSelected, null, false, "Add the chosen table as the next profile");
            add.Margin = new Thickness(0, 0, 6, 6);   // same bottom margin as the combos and the other buttons
            addRow.Children.Add(add);
            addRow.Children.Add(CommandUi.Button("From file...", () => AddFromFile(chooseFile), null, false, "A 256-byte table, or one table of a set file"));
            ((StackPanel)addCard.Child).Children.Add(addRow);
            DockPanel.SetDock(addCard, Dock.Top);
            root.Children.Add(addCard);

            // profiles
            var listCard = Card("Profiles (value 1 = first)");
            ((StackPanel)listCard.Child).Children.Add(list);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = listCard };
            root.Children.Add(scroll);
            Content = root;

            sourceBox.SelectionChanged += (s, e) => FillTables();
            fieldBox.SelectionChanged += (s, e) => { manual.Visibility = fieldBox.SelectedItem as string == ManualText ? Visibility.Visible : Visibility.Collapsed; Validate(); };
            indexBox.TextChanged += (s, e) => Validate();
            maskBox.TextChanged += (s, e) => Validate();

            // current state
            foreach (var p in info.Profiles) rows.Add(new Row { OriginalValue = p.OriginalValue, Label = p.Label, From = "in this BIOS", Table = (byte[])p.Table.Clone() });
            if (info.CmosIndex >= 0)
            {
                var match = fields.FirstOrDefault(f => f.CmosIndex == info.CmosIndex && f.Mask == info.CmosMask);
                if (match != null) fieldBox.SelectedItem = match;
                else { fieldBox.SelectedItem = ManualText; indexBox.Text = info.CmosIndex.ToString("X2"); maskBox.Text = info.CmosMask.ToString("X2"); }
            }
            else if (info.Ami) fieldBox.SelectedIndex = 0;
            else if (fields.Count(f => f.Text.IndexOf("ROMSIP", StringComparison.OrdinalIgnoreCase) >= 0) == 1)
                fieldBox.SelectedItem = fields.Single(f => f.Text.IndexOf("ROMSIP", StringComparison.OrdinalIgnoreCase) >= 0);
            else fieldBox.SelectedItem = ManualText;
            manual.Visibility = fieldBox.SelectedItem as string == ManualText ? Visibility.Visible : Visibility.Collapsed;
            if (sourceBox.Items.Count > 0) sourceBox.SelectedIndex = 0;
            if (!info.Supported) apply.IsEnabled = false;
            Rebuild();
        }

        private Border Card(string title)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            return new Border
            {
                Child = panel, Padding = new Thickness(14, 12, 14, 8), Margin = new Thickness(0, 0, 0, 10), CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1), BorderBrush = (Brush)Application.Current?.TryFindResource("BorderBrush") ?? Brushes.Gainsboro,
                Background = Theme.Brush("Surface"),
            };
        }

        private void FillTables()
        {
            tableBox.Items.Clear();
            var src = sourceBox.SelectedItem as Source;
            var t = src?.Tables();
            if (t == null) return;
            for (int k = 0; k < t.Length; k++)
            {
                string role = src.Role?.Invoke(k);
                tableBox.Items.Add(string.Format("T{0}{1}", k + 1, string.IsNullOrEmpty(role) ? "" : "  ·  " + role));
            }
            if (t.Length > 0) tableBox.SelectedIndex = 0;
        }

        private void AddSelected()
        {
            var src = sourceBox.SelectedItem as Source;
            var t = src?.Tables();
            int k = tableBox.SelectedIndex;
            if (t == null || k < 0 || k >= t.Length) return;
            string set = src.Name.StartsWith("Set: ", StringComparison.Ordinal) ? src.Name.Substring(5) : src.Name;
            int paren = set.LastIndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) set = set.Substring(0, paren);
            string number = " T" + (k + 1);
            if (set.Length + number.Length > info.LongestLabel)
            {
                // the names of the library files are longer than an option of AMI setup
                if (set.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) set = set.Substring(0, set.Length - 4);
                if (set.StartsWith("ROMSIP-", StringComparison.OrdinalIgnoreCase)) set = set.Substring(7);
                set = set.Substring(0, Math.Min(set.Length, info.LongestLabel - number.Length)).TrimEnd();
            }
            AddRow(set + number, string.Format("{0}, table {1}", src.Name, k + 1), t[k]);
        }

        private void AddFromFile(Func<string> chooseFile)
        {
            string path = chooseFile?.Invoke();
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var tables = Romsip.Split(File.ReadAllBytes(path));
                if (tables.Length == 1)
                {
                    AddRow(Path.GetFileNameWithoutExtension(path), path, tables[0]);
                    return;
                }
                // a set: offer it as a source, the user picks the table and presses Add
                var src = new Source { Name = string.Format("Set: {0} ({1} tables)", Path.GetFileNameWithoutExtension(path), tables.Length), Tables = () => tables };
                sourceBox.Items.Add(src);
                sourceBox.SelectedItem = src;
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, "Add profile", ex.Message, ex.ToString());
            }
        }

        private string Fit(string label) { return label.Length <= info.LongestLabel ? label : label.Substring(0, info.LongestLabel).TrimEnd(); }

        private void AddRow(string label, string from, byte[] table)
        {
            if (!Romsip.IsTableAt(table, 0)) { Dialogs.Warning(this, "Add profile", "That is not a ROMSIP table (no 65 D0 16 2B signature)."); return; }
            if (rows.Count >= Math.Max(1, info.Capacity)) { Dialogs.Warning(this, "Add profile", string.Format("This BIOS has room for {0} profiles.", info.Capacity)); return; }
            rows.Add(new Row { Label = Fit(RomsipProfiles.CleanLabel(label)), From = from, Table = (byte[])table.Clone() });
            Rebuild();
        }

        private void Rebuild()
        {
            list.Children.Clear();
            if (rows.Count == 0)
                list.Children.Add(new TextBlock { Text = "No profiles yet. Pick a source and a table above, then Add.", Foreground = muted });
            for (int i = 0; i < rows.Count; i++)
            {
                int k = i;
                var r = rows[k];
                var line = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                line.Children.Add(new TextBlock { Text = (k + 1).ToString(), Width = 26, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var up = CommandUi.Icon(CommandUi.Up, "Move up", () => Move(k, -1));
                up.IsEnabled = k > 0;
                var down = CommandUi.Icon(CommandUi.Down, "Move down", () => Move(k, 1));
                down.IsEnabled = k < rows.Count - 1;
                actions.Children.Add(up);
                actions.Children.Add(down);
                actions.Children.Add(CommandUi.Icon(CommandUi.Delete, "Remove", () => { rows.RemoveAt(k); Rebuild(); }));
                DockPanel.SetDock(actions, Dock.Right);
                line.Children.Add(actions);
                var name = new TextBox { Text = r.Label, Width = 230, MaxLength = info.LongestLabel, VerticalAlignment = VerticalAlignment.Center, ToolTip = string.Format("Label (stored in the BIOS, up to {0} characters)", info.LongestLabel) };
                name.TextChanged += (s, e) => { r.Label = name.Text; Validate(); };
                line.Children.Add(name);
                string same = SameAs(k);
                line.Children.Add(new TextBlock
                {
                    Text = r.From + (same != null ? "  ·  same as " + same : ""), Foreground = same != null ? warn : muted, Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                });
                list.Children.Add(line);
            }
            Validate();
        }

        private string SameAs(int k)
        {
            uint h = RomsipProfiles.Hash(rows[k].Table, info.Kept);
            for (int j = 0; j < k; j++) if (RomsipProfiles.Hash(rows[j].Table, info.Kept) == h) return "profile " + (j + 1);
            return null;
        }

        private void Move(int k, int d)
        {
            int j = k + d;
            if (j < 0 || j >= rows.Count) return;
            var t = rows[k]; rows[k] = rows[j]; rows[j] = t;
            Rebuild();
        }

        private bool ReadField(out int index, out int mask, out RomsipProfileField field)
        {
            index = -1; mask = 0; field = fieldBox.SelectedItem as RomsipProfileField;
            if (field != null) { index = field.CmosIndex; mask = field.Mask; return true; }
            if (fieldBox.SelectedItem as string != ManualText) return false;
            return int.TryParse(indexBox.Text.Trim().TrimEnd('h', 'H'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out index) &&
                   int.TryParse(maskBox.Text.Trim().TrimEnd('h', 'H'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mask) &&
                   index >= 0 && index <= 0xEF && mask > 0 && mask <= 0xFF;
        }

        private string Validate()
        {
            string error = null, note = null;
            int index, mask;
            RomsipProfileField field;
            bool ok = ReadField(out index, out mask, out field);
            if (!info.Supported) error = "ROMSIP profiles are not available in this BIOS: " + info.Reason;
            else if (rows.Count == 0 && info.State == RomsipProfiles.HookState.Applied)
                note = info.Ami ? "Apply to remove all profiles and the setting." : "Apply to remove all profiles. Only verified selectors are reset to Auto.";
            else if (rows.Count == 0) error = "Add at least one profile.";
            else if (RomsipProfiles.LabelError(rows.Select(r => r.Label)) is string labelError) error = labelError;
            else if (rows.Count > info.Capacity) error = string.Format("This BIOS has room for {0} profiles.", info.Capacity);
            else if (ok && !info.Ami && AwardSetup.ReservedIndex(index)) error = "This CMOS byte is reserved by the RTC or BIOS.";
            else if (!ok) error = info.Ami ? "Pick where the setting goes." : "Pick the setup field that chooses the profile (or type its CMOS index and mask).";
            else
            {
                if (!info.Ami && RomsipProfiles.MaskCapacity(mask) < rows.Count)
                    error = "Use consecutive CMOS bits with room for Auto and all profiles.";
                if (field == null)
                    field = fieldBox.Items.OfType<RomsipProfileField>().FirstOrDefault(f => f.CmosIndex == index && f.Mask == mask);
                if (field != null)
                {
                    note = "Setup options on Apply: Auto, " + string.Join(", ", rows.Select(r => RomsipProfiles.CleanLabel(r.Label)));
                }
                else
                    note = "Manual binding. Verify that Setup uses these bits and the copied option order.";
            }
            fieldInfo.Foreground = error != null ? warn : muted;
            fieldInfo.Text = note ?? "";
            fieldInfo.Visibility = string.IsNullOrEmpty(fieldInfo.Text) ? Visibility.Collapsed : Visibility.Visible;
            footer.Text = error ?? string.Format(info.Ami ? "{0} profile(s) ready." : "{0} profile(s) ready. Apply writes them and both hooks, then checks every case in the emulator.", rows.Count);
            footer.Foreground = error != null ? warn : muted;
            if (apply != null) apply.IsEnabled = error == null;
            return error;
        }

        private void CopyOptionNames()
        {
            var lines = new List<string> { "Auto" };
            lines.AddRange(rows.Select(r => RomsipProfiles.CleanLabel(r.Label)));
            try { Clipboard.SetText(string.Join(Environment.NewLine, lines)); }
            catch (Exception ex) { Dialogs.Error(this, "Copy option names", ex.Message, ex.ToString()); }
        }

        private void Finish()
        {
            string error = Validate();
            if (error != null) { Dialogs.Warning(this, "Setup ROMSIP profiles", error); return; }
            if (rows.Count == 0)
            {
                RemoveAll = true;
                DialogResult = true;
                return;
            }
            int index, mask;
            RomsipProfileField field;
            ReadField(out index, out mask, out field);
            field = field ?? fieldBox.Items.OfType<RomsipProfileField>().FirstOrDefault(f => f.CmosIndex == index && f.Mask == mask);
            if (!info.Ami && field != null && (!info.RequiresSelector || info.CmosIndex != index || info.CmosMask != mask) &&
                !Dialogs.Confirm(this, "Link ROMSIP selector", "Replace the options of " + field.Text +
                    " with Auto and the profile names? Its defaults will start at Auto.", "Link selector", "Cancel", true)) return;
            CmosIndex = index;
            CmosMask = mask;
            Profiles = rows.Select(r => new RomsipProfiles.Profile { OriginalValue = r.OriginalValue, Label = RomsipProfiles.CleanLabel(r.Label), Table = (byte[])r.Table.Clone() }).ToList();
            DialogResult = true;
        }
    }
}
