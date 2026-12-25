using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace NF2BiosTool
{
    public enum ThemeMode { Light, Dark }

    /// <summary>
    /// Design-system tokens (DESIGN_SYSTEM.md): one brush per semantic token, light and dark values.
    /// The brushes live in Application.Resources under their token key (CanvasBrush, SurfaceBrush, AccentBrush...) and
    /// under the older key names the windows used before (WindowBrush, TextBrush, PrimaryBrush...), which share the same
    /// brush object. Switching theme recolours the brushes in place, so XAML (DynamicResource), code that looked a brush
    /// up once (TryFindResource, Theme.Brush) and already built views all follow without being rebuilt. A brush that WPF
    /// froze can't be recoloured: it is replaced, and Set swaps the old object for the new one in every open window.
    /// </summary>
    public static class Theme
    {
        // token name -> light, dark
        private static readonly string[,] Tokens =
        {
            // surfaces
            { "Canvas",          "#F4F6F9", "#0B111A" },
            { "Surface",         "#FFFFFF", "#111824" },
            { "Subtle",          "#F8FAFC", "#161F2E" },
            { "Hover",           "#F1F5F9", "#1D283A" },
            { "Selected",        "#E8F1FE", "#172B49" },
            { "SelectedStrong",  "#D6E6FD", "#1E3A63" },
            { "Terminal",        "#0F172A", "#070B12" },
            { "Scrim",           "#73000000", "#99000000" },
            // borders
            { "BorderSubtle",    "#E9EEF4", "#1E293B" },
            { "BorderDefault",   "#D8E0EA", "#293548" },
            { "BorderStrong",    "#BCC8D8", "#3C4D66" },
            // text
            { "TextPrimary",     "#0F172A", "#F1F5F9" },
            { "TextSecondary",   "#475569", "#B6C2D2" },
            { "TextMuted",       "#64748B", "#8494AA" },
            { "TextDisabled",    "#A3B0C2", "#56657A" },
            { "TextInverse",     "#FFFFFF", "#0B111A" },
            { "OnAccent",        "#FFFFFF", "#FFFFFF" },
            // accent
            { "Accent",          "#1B6EF3", "#3B82F6" },
            { "AccentHover",     "#1558CC", "#2563EB" },
            { "AccentPressed",   "#1248A8", "#1D4ED8" },
            { "AccentSoft",      "#EAF2FE", "#172B49" },
            { "AccentBorder",    "#B8D4FC", "#2563EB" },
            { "AccentText",      "#1558CC", "#7AB3FF" },
            { "AccentDisabled",  "#A9C8FA", "#22406E" },
            // status
            { "SuccessBg",       "#ECFDF3", "#0D291C" },
            { "SuccessBorder",   "#ABEFC6", "#1A5C3A" },
            { "SuccessText",     "#067647", "#6CE9A6" },
            { "Success",         "#079455", "#17B26A" },
            { "WarnBg",          "#FFFAEB", "#2E2109" },
            { "WarnBorder",      "#FEDF89", "#7A4F0B" },
            { "WarnText",        "#B54708", "#FDB022" },
            { "Warn",            "#DC6803", "#F79009" },
            { "DangerBg",        "#FEF3F2", "#321315" },
            { "DangerBorder",    "#FECDCA", "#7F2323" },
            { "DangerText",      "#B42318", "#FDA29B" },
            { "Danger",          "#D92D20", "#E5484D" },
            { "DangerHover",     "#B42318", "#D13438" },
            { "DangerPressed",   "#912018", "#B42318" },
            // ROMSIP hex diff states (edited > set > file)
            { "DiffEditedBg",    "#FEF3C7", "#3D2B07" },
            { "DiffEditedBorder","#F59E0B", "#D97706" },
            { "DiffEditedText",  "#92400E", "#FCD34D" },
            { "DiffFileBg",      "#DBEAFE", "#132A4F" },
            { "DiffFileBorder",  "#60A5FA", "#3B82F6" },
            { "DiffFileText",    "#1E40AF", "#93C5FD" },
            { "DiffSetBg",       "#FEE2E2", "#3B1518" },
            { "DiffSetBorder",   "#F87171", "#EF4444" },
            { "DiffSetText",     "#991B1B", "#FCA5A5" },
            // CMOS bit occupancy map
            { "BitFreeBg",       "#DCFCE7", "#0F2E1E" },
            { "BitFreeBorder",   "#86EFAC", "#1E6B40" },
            { "BitNativeBg",     "#DBEAFE", "#152D52" },
            { "BitNativeBorder", "#93C5FD", "#2F60AD" },
            { "BitNativeText",   "#1D4ED8", "#93C5FD" },
            { "BitExtBg",        "#F3E8FF", "#2B1745" },
            { "BitExtBorder",    "#D8B4FE", "#7C3AED" },
            { "BitExtText",      "#7E22CE", "#D8B4FE" },
            { "BitSharedBg",     "#FEF3C7", "#38270A" },
            { "BitSharedBorder", "#FCD34D", "#B45309" },
            { "BitSharedText",   "#B45309", "#FCD34D" },
            { "BitReservedBg",   "#E2E8F0", "#1E293B" },
            { "BitReservedBorder","#CBD5E1","#475569" },
            { "BitReservedText", "#334155", "#CBD5E1" },
            // misc
            { "Shadow",          "#0F172A", "#000000" },
            { "Transparent",     "#00FFFFFF", "#00000000" },
        };

        // older resource keys -> token (same brush object)
        private static readonly string[,] Aliases =
        {
            { "WindowBrush", "Canvas" }, { "SurfaceBrush", "Surface" }, { "SubtleBrush", "Subtle" },
            { "MutedSurfaceBrush", "Hover" }, { "BorderBrush", "BorderDefault" }, { "InputBorderBrush", "BorderDefault" },
            { "InputHoverBorderBrush", "BorderStrong" }, { "TextBrush", "TextPrimary" },
            { "TextDisabledBrush", "TextDisabled" }, { "PrimaryBrush", "Accent" }, { "PrimaryHoverBrush", "AccentHover" },
            { "PrimaryPressedBrush", "AccentPressed" }, { "PrimarySoftBrush", "AccentSoft" }, { "SelectionBrush", "Selected" },
            { "FocusBrush", "Accent" }, { "FocusRingBrush", "AccentBorder" }, { "DangerSoftBrush", "DangerBg" },
            { "WarningBrush", "Warn" }, { "WarningTextBrush", "WarnText" }, { "WarningSoftBrush", "WarnBg" },
            { "SuccessSoftBrush", "SuccessBg" }, { "InfoBrush", "AccentText" }, { "InfoSoftBrush", "AccentSoft" },
        };

        private static readonly Dictionary<string, SolidColorBrush> brushes = new Dictionary<string, SolidColorBrush>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.Ordinal);
        // brushes that something froze and that were replaced by a new object -> their token
        private static readonly Dictionary<SolidColorBrush, string> stale = new Dictionary<SolidColorBrush, string>();

        public static ThemeMode Mode { get; private set; }

        /// <summary>Raised after the theme changed (brushes are already recoloured).</summary>
        public static event EventHandler Changed;

        static Theme()
        {
            for (int i = 0; i < Tokens.GetLength(0); i++)
            {
                index[Tokens[i, 0]] = i;
                brushes[Tokens[i, 0]] = new SolidColorBrush(Parse(Tokens[i, 1]));
            }
        }

        /// <summary>The live brush of a token ("Accent", "DiffEditedBg"...). Never frozen: it recolours with the theme.</summary>
        public static SolidColorBrush Brush(string token)
        {
            SolidColorBrush b;
            if (!brushes.TryGetValue(token, out b)) throw new ArgumentException("Unknown theme token " + token, "token");
            return b;
        }

        /// <summary>The current colour of a token.</summary>
        public static Color Color(string token) { return Brush(token).Color; }

        /// <summary>Puts every token brush (and the older key names) into the application resources, with the fonts.</summary>
        public static void Install(Application app, ThemeMode mode)
        {
            Mode = mode;
            Recolour();
            var res = app.Resources;
            foreach (var kv in brushes) res[kv.Key + "Brush"] = kv.Value;
            for (int i = 0; i < Aliases.GetLength(0); i++) res[Aliases[i, 0]] = brushes[Aliases[i, 1]];
            res["ShadowColor"] = Color("Shadow");
            res["UiFont"] = UiFont;
            res["MonoFont"] = MonoFont;
        }

        public static void Set(ThemeMode mode)
        {
            if (mode == Mode) return;
            Mode = mode;
            bool replaced = Recolour();
            var app = Application.Current;
            if (app != null)
            {
                app.Resources["ShadowColor"] = Color("Shadow");
                // code that set a now-replaced brush object directly (not by resource reference) still holds the old,
                // frozen colour: swap it for the live brush in every open window
                if (replaced) foreach (Window w in app.Windows) ReplaceStale(w, new HashSet<DependencyObject>());
            }
            var h = Changed;
            if (h != null) h(null, EventArgs.Empty);
        }

        public static void Toggle() { Set(Mode == ThemeMode.Light ? ThemeMode.Dark : ThemeMode.Light); }

        private static bool Recolour()
        {
            bool replaced = false;
            int col = Mode == ThemeMode.Dark ? 2 : 1;
            var app = Application.Current;
            foreach (var kv in index)
            {
                var b = brushes[kv.Key];
                var c = Parse(Tokens[kv.Value, col]);
                if (b.IsFrozen)
                {
                    // something froze it (a style sealed a StaticResource reference): replace it, DynamicResource users follow
                    stale[b] = kv.Key;
                    b = new SolidColorBrush(c);
                    brushes[kv.Key] = b;
                    replaced = true;
                    if (app != null)
                    {
                        app.Resources[kv.Key + "Brush"] = b;
                        for (int i = 0; i < Aliases.GetLength(0); i++) if (Aliases[i, 1] == kv.Key) app.Resources[Aliases[i, 0]] = b;
                    }
                }
                else b.Color = c;
            }
            return replaced;
        }

        private static void ReplaceStale(DependencyObject d, HashSet<DependencyObject> seen)
        {
            if (d == null || !seen.Add(d)) return;
            var fixes = new List<KeyValuePair<DependencyProperty, SolidColorBrush>>();
            var e = d.GetLocalValueEnumerator();
            while (e.MoveNext())
            {
                var sb = e.Current.Value as SolidColorBrush;
                string token;
                if (sb != null && !e.Current.Property.ReadOnly && stale.TryGetValue(sb, out token))
                    fixes.Add(new KeyValuePair<DependencyProperty, SolidColorBrush>(e.Current.Property, brushes[token]));
            }
            foreach (var f in fixes) d.SetValue(f.Key, f.Value);
            // visual children (template parts) and logical children (pages and tabs not shown right now)
            if (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
            {
                int n = VisualTreeHelper.GetChildrenCount(d);
                for (int i = 0; i < n; i++) ReplaceStale(VisualTreeHelper.GetChild(d, i), seen);
            }
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                ReplaceStale(child as DependencyObject, seen);
            var fe = d as FrameworkElement;
            if (fe != null && fe.ContextMenu != null) ReplaceStale(fe.ContextMenu, seen);
        }

        /// <summary>A pastel category colour (bit field groups) for the current theme: as is in light, a dim blend with the
        /// surface in dark, so the theme's text stays readable on it.</summary>
        public static Brush Tint(Color c)
        {
            if (Mode == ThemeMode.Light) return new SolidColorBrush(c);
            var s = Color("Surface");
            Func<byte, byte, byte> mix = (a, b) => (byte)(a * 0.28 + b * 0.72);
            return new SolidColorBrush(System.Windows.Media.Color.FromRgb(mix(c.R, s.R), mix(c.G, s.G), mix(c.B, s.B)));
        }

        private static Color Parse(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        // Standard Windows fonts: Segoe UI for the UI, Consolas for hex, offsets, registers and sizes. (The embedded
        // Public Sans / JetBrains Mono of the design system rendered badly under WPF's GDI-compatible text, Dec 21.)
        private static FontFamily uiFont, monoFont;

        public static FontFamily UiFont
        {
            get
            {
                if (uiFont == null) uiFont = new FontFamily("Segoe UI");
                return uiFont;
            }
        }

        public static FontFamily MonoFont
        {
            get
            {
                if (monoFont == null) monoFont = new FontFamily("Consolas, Courier New");
                return monoFont;
            }
        }
    }
}
