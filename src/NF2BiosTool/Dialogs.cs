using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace NF2BiosTool
{
    /// <summary>Kind of a message: sets the badge colour and glyph.</summary>
    public enum DialogKind { Info, Success, Warning, Error, Question }

    /// <summary>How a dialog button looks.</summary>
    public enum ChoiceStyle { Secondary, Primary, Danger }

    /// <summary>One button of a dialog. With a Description, the dialog shows its choices as large option cards.</summary>
    public sealed class DialogChoice
    {
        public string Label { get; set; }
        public string Description { get; set; }
        public MessageBoxResult Result { get; set; }
        public ChoiceStyle Style { get; set; }
        public bool IsDefault { get; set; }
        public bool IsCancel { get; set; }

        public DialogChoice(string label, MessageBoxResult result, ChoiceStyle style = ChoiceStyle.Secondary)
        {
            Label = label;
            Result = result;
            Style = style;
        }

        public static DialogChoice Cancel(string label = "Cancel")
        {
            return new DialogChoice(label, MessageBoxResult.Cancel) { IsCancel = true };
        }
    }

    /// <summary>
    /// Themed replacements for MessageBox: a card with a coloured badge, title, selectable message, optional details
    /// (e.g. a stack trace) and buttons or option cards. Enter picks the default, Esc cancels.
    /// </summary>
    public static class Dialogs
    {
        /// <summary>Drop-in for MessageBox.Show(owner, message, title, buttons, image).</summary>
        public static MessageBoxResult Show(Window owner, string message, string title,
            MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
            MessageBoxResult defaultResult = MessageBoxResult.None)
        {
            var kind = KindOf(image, buttons);
            var choices = new List<DialogChoice>();
            switch (buttons)
            {
                case MessageBoxButton.OK:
                    choices.Add(new DialogChoice("OK", MessageBoxResult.OK, ChoiceStyle.Primary) { IsCancel = true });
                    break;
                case MessageBoxButton.OKCancel:
                    choices.Add(DialogChoice.Cancel());
                    choices.Add(new DialogChoice("OK", MessageBoxResult.OK, ChoiceStyle.Primary));
                    break;
                case MessageBoxButton.YesNo:
                    choices.Add(new DialogChoice("No", MessageBoxResult.No) { IsCancel = true });
                    choices.Add(new DialogChoice("Yes", MessageBoxResult.Yes, ChoiceStyle.Primary));
                    break;
                default:
                    choices.Add(DialogChoice.Cancel());
                    choices.Add(new DialogChoice("No", MessageBoxResult.No));
                    choices.Add(new DialogChoice("Yes", MessageBoxResult.Yes, ChoiceStyle.Primary));
                    break;
            }
            if (defaultResult != MessageBoxResult.None && choices.Any(c => c.Result == defaultResult))
                foreach (var c in choices) c.IsDefault = c.Result == defaultResult;
            return Ask(owner, kind, title, message, null, choices.ToArray());
        }

        public static void Info(Window owner, string title, string message)
        {
            Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        public static void Warning(Window owner, string title, string message)
        {
            Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>An error, with optional details (shown collapsed, selectable, with a Copy button).</summary>
        public static void Error(Window owner, string title, string message, string details = null)
        {
            Ask(owner, DialogKind.Error, title, message, details, new DialogChoice("OK", MessageBoxResult.OK, ChoiceStyle.Primary) { IsCancel = true });
        }

        /// <summary>Yes/No question; danger = the Yes button is red (deleting, overwriting...).</summary>
        public static bool Confirm(Window owner, string title, string message, string yes = "Yes", string no = "Cancel", bool danger = false)
        {
            return Ask(owner, danger ? DialogKind.Warning : DialogKind.Question, title, message, null,
                new DialogChoice(no, MessageBoxResult.No) { IsCancel = true },
                new DialogChoice(yes, MessageBoxResult.Yes, danger ? ChoiceStyle.Danger : ChoiceStyle.Primary)) == MessageBoxResult.Yes;
        }

        /// <summary>The general form: any buttons (or option cards when choices have descriptions).</summary>
        public static MessageBoxResult Ask(Window owner, DialogKind kind, string title, string message, string details, params DialogChoice[] choices)
        {
            if (owner == null) owner = ActiveWindow();
            var dlg = new DialogWindow(kind, title, message, details, choices);
            if (owner != null && owner.IsLoaded && owner != dlg)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                dlg.ShowInTaskbar = false;
            }
            else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowDialog();
            return dlg.Result;
        }

        private static Window ActiveWindow()
        {
            var app = Application.Current;
            if (app == null) return null;
            return app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? app.MainWindow;
        }

        private static DialogKind KindOf(MessageBoxImage image, MessageBoxButton buttons)
        {
            switch (image)
            {
                case MessageBoxImage.Error: return DialogKind.Error;          // also Hand, Stop
                case MessageBoxImage.Warning: return DialogKind.Warning;      // also Exclamation
                case MessageBoxImage.Question: return DialogKind.Question;
                case MessageBoxImage.Information: return DialogKind.Info;     // also Asterisk
                default: return buttons == MessageBoxButton.OK ? DialogKind.Info : DialogKind.Question;
            }
        }

        private sealed class DialogWindow : ThemedWindow
        {
            public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;
            private readonly MessageBoxResult cancelResult;

            public DialogWindow(DialogKind kind, string title, string message, string details, DialogChoice[] choices)
            {
                if (choices == null || choices.Length == 0) choices = new[] { new DialogChoice("OK", MessageBoxResult.OK, ChoiceStyle.Primary) { IsCancel = true } };
                if (!choices.Any(c => c.IsDefault))
                {
                    var def = choices.FirstOrDefault(c => c.Style != ChoiceStyle.Secondary && !c.IsCancel) ?? choices.FirstOrDefault(c => !c.IsCancel) ?? choices[0];
                    def.IsDefault = true;
                }
                var cancel = choices.FirstOrDefault(c => c.IsCancel);
                cancelResult = cancel != null ? cancel.Result : choices.Any(c => c.Result == MessageBoxResult.Cancel) ? MessageBoxResult.Cancel
                    : choices.Any(c => c.Result == MessageBoxResult.No) ? MessageBoxResult.No : choices.Last().Result;

                Title = title ?? "";
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                ResizeMode = ResizeMode.NoResize;
                SizeToContent = SizeToContent.WidthAndHeight;
                ShowInTaskbar = true;
                FontFamily = Res<FontFamily>("UiFont", new FontFamily("Segoe UI"));
                FontSize = 13;
                UseLayoutRounding = true;

                Brush accent, soft;
                string glyph;
                switch (kind)
                {
                    case DialogKind.Error: accent = Brush("DangerBrush"); soft = Brush("DangerSoftBrush"); glyph = "✕"; break;
                    case DialogKind.Warning: accent = Brush("WarningBrush"); soft = Brush("WarningSoftBrush"); glyph = "!"; break;
                    case DialogKind.Success: accent = Brush("SuccessBrush"); soft = Brush("SuccessSoftBrush"); glyph = "✓"; break;
                    case DialogKind.Question: accent = Brush("InfoBrush"); soft = Brush("InfoSoftBrush"); glyph = "?"; break;
                    default: accent = Brush("InfoBrush"); soft = Brush("InfoSoftBrush"); glyph = "i"; break;
                }

                var badge = new Border
                {
                    Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = soft,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 16, 0),
                    Child = new TextBlock
                    {
                        Text = glyph, Foreground = accent, FontSize = 18, FontWeight = FontWeights.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                };

                var body = new StackPanel();
                body.Children.Add(new TextBlock
                {
                    Text = title ?? "", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brush("TextBrush"),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
                });
                // selectable message text
                var text = new TextBox
                {
                    Text = message ?? "", IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                    Padding = new Thickness(0), MinHeight = 0, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextSecondaryBrush"),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 360, Focusable = true, IsTabStop = false,
                    Cursor = Cursors.IBeam,
                };
                text.Template = PlainTextTemplate();
                body.Children.Add(text);

                if (!string.IsNullOrEmpty(details))
                {
                    var detailBox = new TextBox
                    {
                        Text = details, IsReadOnly = true, AcceptsReturn = true, FontFamily = Res<FontFamily>("MonoFont", Theme.MonoFont), FontSize = 11.5,
                        TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 220, Margin = new Thickness(0, 6, 0, 0),
                        VerticalContentAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
                    };
                    var toggle = new Button { Content = "Show details", Style = Res<Style>("GhostButton", null), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 8, 6, 0), MinWidth = 0 };
                    var copy = new Button { Content = "Copy", Style = Res<Style>("GhostButton", null), Margin = new Thickness(0, 8, 0, 0), MinWidth = 0, Visibility = Visibility.Collapsed };
                    toggle.Click += (s, e) =>
                    {
                        bool show = detailBox.Visibility != Visibility.Visible;
                        detailBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                        copy.Visibility = detailBox.Visibility;
                        toggle.Content = show ? "Hide details" : "Show details";
                    };
                    copy.Click += (s, e) => { try { Clipboard.SetText((message ?? "") + Environment.NewLine + Environment.NewLine + details); } catch { } };
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(toggle);
                    row.Children.Add(copy);
                    body.Children.Add(row);
                    body.Children.Add(detailBox);
                }

                var top = new DockPanel { Margin = new Thickness(24, 22, 24, 18) };
                DockPanel.SetDock(badge, Dock.Left);
                top.Children.Add(badge);
                top.Children.Add(body);

                // buttons or option cards
                var footer = new Border
                {
                    Background = Brush("SubtleBrush"), BorderBrush = Brush("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0),
                    CornerRadius = new CornerRadius(0, 0, 12, 12), Padding = new Thickness(24, 12, 18, 12),
                };
                var layout = new DockPanel();
                bool cards = choices.Any(c => !string.IsNullOrEmpty(c.Description));
                if (cards)
                {
                    var list = new StackPanel { Margin = new Thickness(80, 0, 24, 8) };
                    foreach (var c in choices.Where(c => !c.IsCancel)) list.Children.Add(ChoiceCard(c));
                    DockPanel.SetDock(top, Dock.Top);
                    layout.Children.Add(top);
                    DockPanel.SetDock(list, Dock.Top);
                    layout.Children.Add(list);
                    var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                    foreach (var c in choices.Where(c => c.IsCancel)) row.Children.Add(PlainButton(c));
                    footer.Child = row;
                    if (row.Children.Count == 0) footer.Visibility = Visibility.Collapsed;
                }
                else
                {
                    DockPanel.SetDock(top, Dock.Top);
                    layout.Children.Add(top);
                    var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                    foreach (var c in choices) row.Children.Add(PlainButton(c));
                    footer.Child = row;
                }
                DockPanel.SetDock(footer, Dock.Bottom);
                layout.Children.Insert(0, footer);

                var card = new Border
                {
                    Background = Brush("SurfaceBrush"), BorderBrush = Brush("BorderBrush"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10), Margin = new Thickness(20), MinWidth = 380, MaxWidth = 640,
                    Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Direction = 270, Opacity = Theme.Mode == ThemeMode.Dark ? 0.5 : 0.2, Color = Color.FromRgb(0x0F, 0x17, 0x2A) },
                    Child = layout,
                };
                Content = card;

                card.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch (InvalidOperationException) { } } };
                PreviewKeyDown += (s, e) =>
                {
                    if (e.Key == Key.Escape) { Result = cancelResult; e.Handled = true; Close(); }
                    else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !(Keyboard.FocusedElement is TextBox && ((TextBox)Keyboard.FocusedElement).SelectionLength > 0))
                    {
                        try { Clipboard.SetText((title ?? "") + Environment.NewLine + (message ?? "") + (details != null ? Environment.NewLine + details : "")); } catch { }
                        e.Handled = true;
                    }
                };
                Loaded += (s, e) =>
                {
                    var def = FindDefault(this);
                    if (def != null) def.Focus();
                    if (kind == DialogKind.Error) System.Media.SystemSounds.Hand.Play();
                    else if (kind == DialogKind.Warning) System.Media.SystemSounds.Exclamation.Play();
                };
                Closing += (s, e) => { if (Result == MessageBoxResult.None) Result = cancelResult; };
            }

            private Button PlainButton(DialogChoice c)
            {
                var b = new Button
                {
                    Content = c.Label, IsDefault = c.IsDefault, Margin = new Thickness(6, 0, 0, 0), MinWidth = 88,
                };
                if (c.Style == ChoiceStyle.Primary) b.Style = Res<Style>("PrimaryButton", null);
                else if (c.Style == ChoiceStyle.Danger) b.Style = Res<Style>("DangerButton", null);
                else if (c.IsDefault) b.Style = Res<Style>("PrimaryButton", null);
                b.Click += (s, e) => { Result = c.Result; Close(); };
                return b;
            }

            private Button ChoiceCard(DialogChoice c)
            {
                var content = new StackPanel();
                content.Children.Add(new TextBlock
                {
                    Text = c.Label, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                    Foreground = c.Style == ChoiceStyle.Danger ? Brush("DangerBrush") : Brush("TextBrush"),
                });
                content.Children.Add(new TextBlock
                {
                    Text = c.Description, TextWrapping = TextWrapping.Wrap, Foreground = Brush("TextMutedBrush"), Margin = new Thickness(0, 2, 0, 0),
                });
                var b = new Button { Content = content, IsDefault = c.IsDefault, Style = Res<Style>("ChoiceButton", null), MaxWidth = 520 };
                b.Click += (s, e) => { Result = c.Result; Close(); };
                return b;
            }

            private static Button FindDefault(DependencyObject root)
            {
                int n = VisualTreeHelper.GetChildrenCount(root);
                for (int i = 0; i < n; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    var b = child as Button;
                    if (b != null && b.IsDefault) return b;
                    var found = FindDefault(child);
                    if (found != null) return found;
                }
                return null;
            }

            private static ControlTemplate PlainTextTemplate()
            {
                var t = new ControlTemplate(typeof(TextBox));
                var sv = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
                sv.SetValue(ScrollViewer.FocusableProperty, false);
                t.VisualTree = sv;
                return t;
            }
        }

        private static Brush Brush(string key)
        {
            return Res<Brush>(key, Brushes.Gray);
        }

        private static T Res<T>(string key, T fallback) where T : class
        {
            var app = Application.Current;
            return (app != null ? app.TryFindResource(key) as T : null) ?? fallback;
        }
    }
}
