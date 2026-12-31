using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>
    /// Maps the tables of a ROMSIP set onto the image's tables when the counts differ (or on request). One row per
    /// image table, labelled with when this BIOS uses it (RomsipSelection, read by emulating the BIOS's own
    /// selection code), a set-table picker and the bytes that would change. Fill presets: by role (set pairs onto
    /// the image's groups in order), by position, repeat the set, one table or pair for all.
    /// </summary>
    public sealed class RomsipMapDialog : ThemedWindow
    {
        private const int Keep = -1;
        private static readonly Dictionary<string, int[]> remembered = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

        private readonly byte[][] image, set;
        private readonly RomsipSelection.Result roles;
        private readonly string setKey;
        private readonly int[] map;
        private readonly int[] dupOf;
        private readonly ComboBox[] pickers;
        private readonly TextBlock[] changes, notes;
        private readonly CheckBox keepPairs = new CheckBox { Content = "Keep pairs together", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            ToolTip = "Picking a table for one half of a CPU Interface pair picks the matching half for the other" };
        private readonly CheckBox keepFsb = new CheckBox { Content = "Keep FSB bytes 08–0F from the image", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
            ToolTip = "The BIOS rewrites 08–0F from the FSB setting when it copies a table, so the set's values there do not matter" };
        private readonly TextBlock footer = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        private bool filling;

        /// <summary>The image's tables after mapping (null when cancelled).</summary>
        public byte[][] Result { get; private set; }

        /// <summary>True when the user chose Stage as edits rather than Apply to image.</summary>
        public bool StageOnly { get; private set; }

        public RomsipMapDialog(byte[][] image, string setName, string setKey, byte[][] set, RomsipSelection.Result roles)
        {
            this.image = image;
            this.set = set;
            this.roles = roles;
            this.setKey = (setKey ?? setName) + "|" + image.Length;
            map = new int[image.Length];
            pickers = new ComboBox[image.Length];
            changes = new TextBlock[image.Length];
            notes = new TextBlock[image.Length];
            dupOf = new int[set.Length];
            for (int i = 0; i < set.Length; i++)
            {
                dupOf[i] = -1;
                for (int j = 0; j < i; j++) if (set[j].SequenceEqual(set[i])) { dupOf[i] = j; break; }
            }

            Title = "Map set tables to image tables";
            Width = 980;
            Height = Math.Min(260 + image.Length * 40, 820);
            MinWidth = 760;
            MinHeight = 380;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var muted = (Brush)Application.Current?.TryFindResource("TextMutedBrush") ?? Brushes.SlateGray;
            var root = new DockPanel { Margin = new Thickness(16) };

            // header
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            int unique = dupOf.Count(d => d < 0);
            head.Children.Add(new TextBlock
            {
                Text = string.Format("Image: {0} tables   ·   Set: {1}, {2} tables{3}", image.Length, setName, set.Length,
                    unique < set.Length ? string.Format(" ({0} unique)", unique) : ""),
                FontWeight = FontWeights.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap,
            });
            if (roles != null && !string.IsNullOrEmpty(roles.Summary))
                head.Children.Add(new TextBlock { Text = roles.Summary, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            // fill presets
            var fill = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            fill.Children.Add(new TextBlock { Text = "Fill with", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            var byRole = CommandUi.Button("By role", () => Fill(ByRole()), null, false, "Set pairs onto the image's table groups in order; tables this BIOS never selects stay as they are");
            byRole.Margin = new Thickness(0, 0, 6, 0);
            var byPos = CommandUi.Button("By position", () => Fill(Enumerable.Range(0, image.Length).Select(i => Math.Min(i, set.Length - 1)).ToArray()), null, false, "Image table n takes set table n (the last set table fills the rest)");
            byPos.Margin = new Thickness(0, 0, 6, 0);
            var repeat = CommandUi.Button("Repeat set", () => Fill(Enumerable.Range(0, image.Length).Select(i => i % set.Length).ToArray()), null, false, "The set again and again: 1, 2, ..., 1, 2, ...");
            repeat.Margin = new Thickness(0, 0, 6, 0);
            var oneMenu = new ContextMenu();
            for (int k = 0; k < set.Length; k++)
            {
                if (dupOf[k] >= 0) continue;
                int kk = k;
                bool pairStart = k % 2 == 0 && k + 1 < set.Length;
                oneMenu.Items.Add(CommandUi.Item(pairStart ? string.Format("Pair T{0}–T{1} for every group", k + 1, k + 2) : string.Format("T{0} for every table", k + 1),
                    () => Fill(OneForAll(kk, pairStart))));
            }
            var one = CommandUi.DropDown("One table or pair for all", oneMenu);
            one.ToolTip = "Soft-L12 style: every group gets the same pair, so only CPU Interface matters";
            one.Margin = new Thickness(0);
            fill.Children.Add(byRole);
            fill.Children.Add(byPos);
            fill.Children.Add(repeat);
            fill.Children.Add(one);
            fill.Children.Add(keepPairs);
            fill.Children.Add(keepFsb);
            keepFsb.Checked += (s, e) => UpdateCounts();
            keepFsb.Unchecked += (s, e) => UpdateCounts();
            DockPanel.SetDock(fill, Dock.Top);
            root.Children.Add(fill);

            // footer
            var foot = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 6, 0) };
            var stage = CommandUi.Button("Stage as edits", () => Finish(true), null, false, "Put the mapped tables into the editor as unapplied edits");
            stage.Margin = new Thickness(0, 0, 6, 0);
            var apply = CommandUi.Button("Apply to image", () => Finish(false), null, true);
            apply.IsDefault = true;
            apply.Margin = new Thickness(0);
            buttons.Children.Add(cancel);
            buttons.Children.Add(stage);
            buttons.Children.Add(apply);
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            foot.Children.Add(footer);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);

            // rows
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            string[] heads = { "Image", "Used when (read from this BIOS's code)", "Take from set table", "Changes", "Set table" };
            for (int c = 0; c < heads.Length; c++)
            {
                var h = new TextBlock { Text = heads[c], FontWeight = FontWeights.SemiBold, Foreground = muted, Margin = new Thickness(0, 0, 8, 6) };
                Grid.SetColumn(h, c);
                grid.Children.Add(h);
            }
            for (int i = 0; i < image.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int row = i + 1;
                var role = roles != null && i < roles.Roles.Count ? roles.Roles[i] : null;
                bool unused = role != null && !role.Used;

                var num = new TextBlock { Text = (i + 1).ToString(), FontFamily = Theme.MonoFont, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 8, 3) };
                Add(grid, num, row, 0);

                var when = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 8, 3) };
                when.Children.Add(new TextBlock
                {
                    Text = role == null ? "Group " + (i / 2 + 1) : role.Used ? (role.Group + "  ·  " + (role.PairText ?? "")) : "Not selected by this BIOS",
                    Foreground = unused ? muted : Theme.Brush("TextPrimary"), TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (role != null && role.Used && !string.IsNullOrEmpty(role.When))
                    when.Children.Add(new TextBlock { Text = role.When, Foreground = muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = role.When });
                Add(grid, when, row, 1);

                var pick = new ComboBox { Margin = new Thickness(0, 3, 8, 3), VerticalAlignment = VerticalAlignment.Center };
                pick.Items.Add(new ComboBoxItem { Content = "(keep image table)", Tag = Keep });
                for (int k = 0; k < set.Length; k++)
                    pick.Items.Add(new ComboBoxItem { Content = SetLabel(k), Tag = k });
                int ii = i;
                pick.SelectionChanged += (s, e) => Picked(ii);
                pickers[i] = pick;
                Add(grid, pick, row, 2);

                changes[i] = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 8, 3), FontWeight = FontWeights.SemiBold };
                Add(grid, changes[i], row, 3);
                notes[i] = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 3), Foreground = muted, FontFamily = Theme.MonoFont, FontSize = 11.5 };
                Add(grid, notes[i], row, 4);
            }
            var scroll = new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            root.Children.Add(scroll);
            Content = root;

            int[] start;
            if (!remembered.TryGetValue(this.setKey, out start) || start.Length != image.Length) start = ByRole();
            Fill(start);
        }

        private static void Add(Grid g, UIElement e, int row, int col)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            g.Children.Add(e);
        }

        private string SetLabel(int k)
        {
            string s = string.Format("T{0} · {1}", k + 1, Romsip.DescribeFsbCodes(set[k]));
            if (dupOf[k] >= 0) s += string.Format("  (= T{0})", dupOf[k] + 1);
            return s;
        }

        // ------------------------------------------------------------------ presets

        /// <summary>Image groups in order get set pairs in order; second-of-pair rows take the second table. Unused image tables are kept.</summary>
        private int[] ByRole()
        {
            var r = new int[image.Length];
            int setPairs = Math.Max(1, (set.Length + 1) / 2);
            for (int i = 0; i < image.Length; i++)
            {
                var role = roles != null && i < roles.Roles.Count ? roles.Roles[i] : null;
                if (role != null && !role.Used) { r[i] = Keep; continue; }
                int group = role != null && role.GroupIndex >= 0 ? role.GroupIndex : i / 2;
                bool second = role != null && role.PairSecond.HasValue ? role.PairSecond.Value : i % 2 == 1;
                int pair = Math.Min(group, setPairs - 1);
                int k = pair * 2 + (second ? 1 : 0);
                r[i] = Math.Min(k, set.Length - 1);
            }
            return r;
        }

        private int[] OneForAll(int k, bool pair)
        {
            var r = new int[image.Length];
            for (int i = 0; i < image.Length; i++)
            {
                var role = roles != null && i < roles.Roles.Count ? roles.Roles[i] : null;
                bool second = role != null && role.PairSecond.HasValue ? role.PairSecond.Value : i % 2 == 1;
                r[i] = pair && second ? Math.Min(k + 1, set.Length - 1) : k;
            }
            return r;
        }

        private void Fill(int[] m)
        {
            filling = true;
            for (int i = 0; i < map.Length; i++)
            {
                map[i] = m[i];
                pickers[i].SelectedIndex = m[i] == Keep ? 0 : m[i] + 1;
            }
            filling = false;
            UpdateCounts();
        }

        private void Picked(int i)
        {
            if (filling) return;
            var item = pickers[i].SelectedItem as ComboBoxItem;
            int k = item != null ? (int)item.Tag : Keep;
            map[i] = k;
            if (keepPairs.IsChecked == true && k != Keep)
            {
                // the other half of this image pair takes the other half of the set pair (T1/T2, T3/T4, ...)
                int partner = Partner(i), other = k ^ 1;
                if (partner >= 0 && other < set.Length)
                {
                    map[partner] = other;
                    filling = true;
                    pickers[partner].SelectedIndex = other + 1;
                    filling = false;
                }
            }
            UpdateCounts();
        }

        /// <summary>The other half of image table i's CPU Interface pair (same group), or -1.</summary>
        private int Partner(int i)
        {
            var role = roles != null && i < roles.Roles.Count ? roles.Roles[i] : null;
            if (role != null && roles.Identified)
            {
                if (!role.Used || role.GroupIndex < 0) return -1;
                for (int j = 0; j < image.Length; j++)
                    if (j != i && roles.Roles[j].Used && roles.Roles[j].GroupIndex == role.GroupIndex && roles.Roles[j].PairSecond != role.PairSecond) return j;
                return -1;
            }
            int p = i ^ 1;
            return p < image.Length ? p : -1;
        }

        // ------------------------------------------------------------------ result

        private byte[] Mapped(int i)
        {
            if (map[i] == Keep) return (byte[])image[i].Clone();
            var t = (byte[])set[map[i]].Clone();
            if (keepFsb.IsChecked == true) Array.Copy(image[i], 8, t, 8, 8);
            return t;
        }

        private void UpdateCounts()
        {
            int changed = 0, kept = 0;
            for (int i = 0; i < map.Length; i++)
            {
                if (map[i] == Keep)
                {
                    kept++;
                    changes[i].Text = "—";
                    changes[i].Foreground = Theme.Brush("TextMuted");
                    notes[i].Text = "";
                    continue;
                }
                int n = Romsip.CountDifferences(new[] { Mapped(i) }, new[] { image[i] });
                if (n > 0) changed++;
                changes[i].Text = n == 0 ? "same" : n + " bytes";
                changes[i].Foreground = n == 0 ? Theme.Brush("TextMuted") : (Brush)Application.Current?.TryFindResource("WarningTextBrush") ?? Brushes.DarkOrange;
                notes[i].Text = Romsip.DescribeFsbCodes(set[map[i]]);
            }
            footer.Text = string.Format("{0} image table{1} change{2}{3}", changed, changed == 1 ? "" : "s", changed == 1 ? "s" : "",
                kept > 0 ? string.Format(" · {0} kept as they are", kept) : "");
        }

        private void Finish(bool stage)
        {
            Result = Enumerable.Range(0, image.Length).Select(Mapped).ToArray();
            StageOnly = stage;
            remembered[setKey] = (int[])map.Clone();
            DialogResult = true;
        }
    }
}
