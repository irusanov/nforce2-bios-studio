using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>The cells every settings table shows, whether the row is a BIOS item or an extension setting. Null = nothing to show.</summary>
    public class SetupItemCells : INotifyPropertyChanged
    {
        /// <summary>F000 offset of a BIOS item, position of an extension row.</summary>
        public object First { get; set; }
        public string Label { get; set; }
        public string Type { get; set; }
        public string Cmos { get; set; }
        public string Defaults { get; set; }
        public string Status { get; set; }
        public string AppliedBy { get; set; }
        public int? Writes { get; set; }
        public string DependsOn { get; set; }
        public string Marks { get; set; }
        public string PageText { get; set; }
        /// <summary>The page has a blank line above the item; the table draws it as an empty line above the row.</summary>
        public bool Gap { get; set; }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Takes over the cells of another row. A table showing this one draws only those again that differ.</summary>
        public void CopyCells(SetupItemCells from)
        {
            if (!Equals(First, from.First)) { First = from.First; Raise(nameof(First)); }
            if (Label != from.Label) { Label = from.Label; Raise(nameof(Label)); }
            if (Type != from.Type) { Type = from.Type; Raise(nameof(Type)); }
            if (Cmos != from.Cmos) { Cmos = from.Cmos; Raise(nameof(Cmos)); }
            if (Defaults != from.Defaults) { Defaults = from.Defaults; Raise(nameof(Defaults)); }
            if (Status != from.Status) { Status = from.Status; Raise(nameof(Status)); }
            if (AppliedBy != from.AppliedBy) { AppliedBy = from.AppliedBy; Raise(nameof(AppliedBy)); }
            if (Writes != from.Writes) { Writes = from.Writes; Raise(nameof(Writes)); }
            if (DependsOn != from.DependsOn) { DependsOn = from.DependsOn; Raise(nameof(DependsOn)); }
            if (Marks != from.Marks) { Marks = from.Marks; Raise(nameof(Marks)); }
            if (PageText != from.PageText) { PageText = from.PageText; Raise(nameof(PageText)); }
            if (Gap != from.Gap) { Gap = from.Gap; Raise(nameof(Gap)); }
        }

        protected void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    /// <summary>
    /// Columns and wording shared by the settings tables: the Setup editor (BIOS and extension pages) and the extension's
    /// Manage set dialog. Change them here, so the tables keep saying the same thing the same way.
    /// </summary>
    internal static class SetupItemTable
    {
        /// <summary>The value is patched into the ROMSIP table the BIOS programs before it resets (RomsipOverrides).</summary>
        public const string RomsipTable = "ROMSIP table";
        public static bool AllRomsip(IList<NftAction> writes) { return writes.Count > 0 && writes.All(w => w.IsRomsip); }

        public const string CmosOnly = "CMOS only";
        private const double GapHeight = 22;

        public sealed class Columns
        {
            /// <summary>"F000" on BIOS pages, "#" for extension rows.</summary>
            public DataGridColumn First;
            /// <summary>Only useful while the rows are on different pages.</summary>
            public DataGridColumn Page;
        }

        public static Columns AddColumns(DataGrid grid)
        {
            // A star column shrinks the others to their minimum, so each keeps enough to be read; the table scrolls below that,
            // with the first column and the label staying in view.
            DataGridTextColumn Add(string header, string property, double min, double width, bool mono = false)
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(property)));
                var c = new DataGridTextColumn
                {
                    Header = header, Binding = new Binding(property), ElementStyle = style, MinWidth = min,
                    Width = width < 10 ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width),
                };
                if (mono) c.FontFamily = Theme.MonoFont;
                grid.Columns.Add(c);
                return c;
            }
            var columns = new Columns { First = Add("#", nameof(SetupItemCells.First), 56, 56, true) };
            Add("Label", nameof(SetupItemCells.Label), 160, 1);
            Add("Type", nameof(SetupItemCells.Type), 115, 125);
            Add("CMOS / mask", nameof(SetupItemCells.Cmos), 98, 98, true);
            Add("Applied by", nameof(SetupItemCells.AppliedBy), 116, 116);
            Add("Writes", nameof(SetupItemCells.Writes), 60, 60);
            Add("Depends on", nameof(SetupItemCells.DependsOn), 190, 1.5);
            Add("Marks", nameof(SetupItemCells.Marks), 100, 130);
            Add("Defaults (opt / safe)", nameof(SetupItemCells.Defaults), 136, 136);
            Add("Status", nameof(SetupItemCells.Status), 76, 108);
            columns.Page = Add("Page", nameof(SetupItemCells.PageText), 60, 80);
            grid.FrozenColumnCount = 2;
            var rowStyle = new Style(typeof(DataGridRow), grid.TryFindResource(typeof(DataGridRow)) as Style ?? Application.Current?.TryFindResource(typeof(DataGridRow)) as Style);
            var gap = new DataTrigger { Binding = new Binding(nameof(SetupItemCells.Gap)), Value = true };
            gap.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, GapHeight, 0, 0)));
            rowStyle.Triggers.Add(gap);
            grid.RowStyle = rowStyle;
            return columns;
        }

        #region Wording

        public static string List(int options) => "List, " + options + (options == 1 ? " option" : " options");
        public static string Number(string min, string max, bool hex) => (hex ? "Hex, " : "Number, ") + min + "-" + max;
        public static string LabelLine => "Label line";
        public static string Cmos(int index, int mask) => string.Format("{0:X2}h / {1}h", index, mask.ToString(mask > 0xFF ? "X4" : "X2"));
        public static string Defaults(string optimized, string failSafe) => optimized + " / " + failSafe;
        /// <summary>The status of an item POST hides at every start; also found by the Setup editor's search box, like KeptVisible.</summary>
        public const string HiddenAtBoot = "Hidden at boot";
        /// <summary>The mark of an item taken off the list of those.</summary>
        public const string KeptVisible = "kept visible";
        /// <summary>The status of an item Gigabyte's Setup shows only after Ctrl+F1 on the main menu.</summary>
        public const string NeedsCtrlF1 = "Ctrl+F1";
        /// <summary>The status of an item MSI's Setup shows only after Shift+F2 and then Alt+F3.</summary>
        public const string NeedsKeys = "Shift+F2, Alt+F3";
        /// <summary>The mark of a visible item those keys hide.</summary>
        public const string KeysHide = "hidden by " + NeedsKeys;
        public static string Status(bool hidden, bool showOnly, bool hiddenAtBoot = false, bool needsCtrlF1 = false, bool needsKeys = false) => needsKeys ? NeedsKeys : hidden ? "Hidden" : needsCtrlF1 ? NeedsCtrlF1 : hiddenAtBoot ? HiddenAtBoot : showOnly ? "Show-only" : null;

        public static string Marks(bool subItem, bool gap, int children, bool current, int hiddenOptions, bool keptVisible = false, bool keysHide = false)
        {
            var marks = new List<string>();
            if (subItem) marks.Add("sub-item");
            if (gap) marks.Add("gap above");
            if (children > 0) marks.Add("parent of " + children);
            if (current) marks.Add("current value");
            if (keptVisible) marks.Add(KeptVisible);
            if (keysHide) marks.Add(KeysHide);
            if (hiddenOptions > 0) marks.Add(hiddenOptions + (hiddenOptions == 1 ? " option hidden" : " options hidden"));
            return marks.Count == 0 ? null : string.Join(", ", marks);
        }

        #endregion

        #region Extension rows

        /// <summary>
        /// Fills the cells of an extension setting or label line. appliedBy (CMOS index, mask, writes, early) names what
        /// applies the setting at boot, null when nothing does; no appliedBy = not known.
        /// </summary>
        public static T Fill<T>(T row, TweakSet set, TweakSetting x, Func<int, int, int, bool, string> appliedBy) where T : SetupItemCells
        {
            var def = x.Item;
            row.Label = (x.SubItem == true ? "─ " : "") + def.Name;
            row.PageText = x.ExtensionPage == "" ? "Root" : x.ExtensionPage;
            row.Status = Status(x.Status == TweaksMenu.ItemStatus.Hidden, !x.IsLabelLine && x.Status == TweaksMenu.ItemStatus.ShowOnly);
            row.Marks = Marks(x.SubItem == true, x.BlankLineAbove == true,
                x.IsLabelLine ? 0 : set.Settings.Count(c => c != x && c.DependsOn == def.Name && (c.DependsOnPage ?? "") == x.ExtensionPage),
                x.ShowsCurrent, def.KeyInMax > 0 || x.HiddenOptions == null ? 0 : x.HiddenOptions.Count(h => h));
            row.Gap = x.BlankLineAbove == true;
            row.DependsOn = DependsText(set, x);
            if (x.IsLabelLine) { row.Type = LabelLine; return row; }
            row.Type = def.KeyInMax > 0 ? Number(def.KeyInHex ? "00" : "0", def.KeyInMax.ToString(def.KeyInHex ? "X2" : "D"), def.KeyInHex) : List(def.Options.Count);
            row.Cmos = Cmos(def.CmosIndex, def.CmosMask);
            // with one default set, the BIOS loads 0 for the other
            if (x.Optimized.HasValue || x.FailSafe.HasValue) row.Defaults = Defaults(ValueText(def, x.Optimized ?? 0), ValueText(def, x.FailSafe ?? 0));
            if (appliedBy != null)
            {
                row.Writes = x.Writes.Count;
                row.AppliedBy = AllRomsip(x.Writes) ? RomsipTable : appliedBy(def.CmosIndex, def.CmosMask, x.Writes.Count, x.Early) ?? (x.Profiles.Count > 0 ? "ROMSIP profile" : CmosOnly);
            }
            return row;
        }

        /// <summary>Fills the cells of a row that opens an extension page (lines = settings, label lines and pages on it).</summary>
        public static T FillLink<T>(T row, string label, string page, bool tab, int lines) where T : SetupItemCells
        {
            row.Label = label;
            row.PageText = page == "" ? "Root" : page;
            row.Type = (tab ? "Tab, " : "[Press Enter], ") + lines + (lines == 1 ? " item" : " items");
            return row;
        }

        private static string ValueText(TweaksMenu.ItemDef def, int v) =>
            def.KeyInMax == 0 && v >= 0 && v < def.Options.Count ? def.Options[v].Trim() : v.ToString(def.KeyInHex ? "X2" : "D");

        private static string DependsText(TweakSet set, TweakSetting x)
        {
            if (x.DependsOn == null) return null;
            var parent = set.Settings.FirstOrDefault(p => p != x && p.Item.Name == x.DependsOn && p.ExtensionPage == (x.DependsOnPage ?? ""));
            string value = parent != null && parent.Item.KeyInMax == 0 && x.DependsValue >= 0 && x.DependsValue < parent.Item.Options.Count
                ? "'" + parent.Item.Options[x.DependsValue].Trim() + "'" : x.DependsValue.ToString();
            return SetupScreen.RuleText(x.DependsKind, x.DependsOn.Trim(), value) + (parent == null ? " (missing)" : "");
        }

        #endregion
    }
}
