using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>Edits the label, help and option texts of any setup item (built in code, no XAML).</summary>
    public sealed class ItemTextDialog : ThemedWindow
    {
        private readonly TweaksMenu.ItemText text;
        private readonly TextBox nameBox, helpBox, optionsBox;

        public string NameText { get; private set; }
        public string HelpText { get; private set; }
        /// <summary>The new option texts, or null when they did not change.</summary>
        public List<string> OptionTexts { get; private set; }

        public ItemTextDialog(TweaksMenu.ItemText text, string where)
        {
            this.text = text;
            Title = "Edit setup item texts";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var panel = new StackPanel { Margin = new Thickness(12) };
            panel.Children.Add(Hint(string.Format("F000:{0:X4}{1}. New texts go into the last string group of _EN_CODE.BIN and only this item points to them; " +
                "other items that shared the old strings keep them. CMOS slot, values and position do not change.", text.Offset, where)));

            panel.Children.Add(Caption("Label"));
            nameBox = new TextBox { Text = text.Name, IsEnabled = !text.NameIsCode, FontFamily = Theme.MonoFont };
            panel.Children.Add(nameBox);
            panel.Children.Add(Hint(text.NameIsCode
                ? "This label is a field drawn by BIOS code (date, time); it cannot be edited."
                : "Plain ASCII. Labels on setup pages fit about 26 characters before the value field."));

            panel.Children.Add(Caption("Help (Item Help panel / main menu bottom line)"));
            helpBox = new TextBox { Text = (text.Help ?? "").Replace("\n", Environment.NewLine), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80,
                                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Theme.MonoFont };
            panel.Children.Add(helpBox);
            panel.Children.Add(Hint(text.UnreadableHelp ? "The original help cannot be displayed. Leave blank to preserve it or enter replacement text." :
                "A new line is stored as 0Bh (line break in the help panel). Leave empty for no help."));

            panel.Children.Add(Caption(text.HasOptions ? string.Format("Options ({0}, one per line, in value order)", text.Options.Count) : "Options"));
            optionsBox = new TextBox
            {
                Text = string.Join(Environment.NewLine, text.Options),
                AcceptsReturn = true,
                IsEnabled = text.HasOptions,
                Height = Math.Min(200, 22 + 16 * Math.Max(1, text.Options.Count)),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = Theme.MonoFont,
            };
            panel.Children.Add(optionsBox);
            int hidden = text.Hidden.Count(h => h);
            panel.Children.Add(Hint(text.HasOptions
                ? "Same number of lines: each line is one value. " + (hidden > 0 ? hidden + " of them the BIOS hides (ended by 01h); they stay hidden. " : "") +
                  "To change the number of options or the CMOS slot, use Edit setting in the Setup editor (custom settings)."
                : "This item shows a number or a field drawn by code, not an option list."));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            var cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true, Margin = new Thickness(0) };
            ok.Click += Ok_Click;
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (s, e) => { (nameBox.IsEnabled ? nameBox : helpBox).Focus(); };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            NameText = text.NameIsCode ? null : nameBox.Text.Trim();
            HelpText = helpBox.Text.Replace("\r", "").Trim();
            OptionTexts = null;
            if (text.HasOptions)
            {
                var lines = text.OptionLines(optionsBox.Text);
                if (!lines.SequenceEqual(text.Options))
                {
                    if (lines.Count != text.Options.Count)
                    {
                        Dialogs.Show(this, string.Format("Give exactly {0} option lines (you have {1}).", text.Options.Count, lines.Count), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    OptionTexts = lines;
                }
            }
            if (NameText != null && NameText.Length == 0)
            {
                Dialogs.Show(this, "The label must not be empty.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            DialogResult = true;
        }

        private static TextBlock Caption(string s)
        {
            return new TextBlock { Text = s, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) };
        }

        private static TextBlock Hint(string s)
        {
            return new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush("TextMuted"), Margin = new Thickness(0, 2, 0, 0) };
        }
    }
}

namespace NF2BiosTool
{
    /// <summary>Which option values of an item the BIOS shows (built in code, no XAML).</summary>
    public sealed class OptionsShownDialog : ThemedWindow   // ThemedWindow: no Windows open animation, like the other dialogs
    {
        private readonly System.Collections.Generic.List<System.Windows.Controls.CheckBox> boxes = new System.Collections.Generic.List<System.Windows.Controls.CheckBox>();

        /// <summary>New hidden flag per option.</summary>
        public System.Collections.Generic.List<bool> Hidden { get; private set; }

        public OptionsShownDialog(NF2BiosTool.Core.TweaksMenu.ItemText text, string defaultsNote)
        {
            Title = "Options shown in setup";
            Width = 420;
            Height = 560;
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            var root = new System.Windows.Controls.DockPanel { Margin = new System.Windows.Thickness(12) };
            var head = new System.Windows.Controls.TextBlock
            {
                Text = string.Format("'{0}' (F000:{1:X4}). Unticked options are skipped by setup (string ends with 01h instead of 00h). {2}", text.Name, text.Offset, defaultsNote),
                TextWrapping = System.Windows.TextWrapping.Wrap,
                Margin = new System.Windows.Thickness(0, 0, 0, 8),
            };
            System.Windows.Controls.DockPanel.SetDock(head, System.Windows.Controls.Dock.Top);
            root.Children.Add(head);
            var buttons = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new System.Windows.Thickness(0, 8, 0, 0) };
            var all = new System.Windows.Controls.Button { Content = "Show all", MinWidth = 80, Margin = new System.Windows.Thickness(0, 0, 6, 0) };
            all.Click += (s, e) => { foreach (var b in boxes) b.IsChecked = true; };
            var ok = new System.Windows.Controls.Button { Content = "OK", MinWidth = 80, IsDefault = true, Margin = new System.Windows.Thickness(0, 0, 6, 0) };
            ok.Click += (s, e) => { Hidden = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(boxes, b => b.IsChecked != true)); DialogResult = true; };
            var cancel = new System.Windows.Controls.Button { Content = "Cancel", MinWidth = 80, IsCancel = true, Margin = new System.Windows.Thickness(0) };
            buttons.Children.Add(all);
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            System.Windows.Controls.DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Bottom);
            root.Children.Add(buttons);
            var list = new System.Windows.Controls.StackPanel();
            for (int i = 0; i < text.Options.Count; i++)
            {
                var cb = new System.Windows.Controls.CheckBox { Content = text.Options[i], IsChecked = !text.Hidden[i], Margin = new System.Windows.Thickness(0, 1, 0, 1), FontFamily = Theme.MonoFont };
                boxes.Add(cb);
                list.Children.Add(cb);
            }
            root.Children.Add(new System.Windows.Controls.ScrollViewer { Content = list, VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto });
            Content = root;
        }
    }
}
