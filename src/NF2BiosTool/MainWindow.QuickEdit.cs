using System;
using System.Linq;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    // What keeps the small edits of the Setup editor quick: results that are kept while the image is unchanged, and row edits
    // on an extension page without a window.
    public partial class MainWindow
    {
        #region Kept while the image is unchanged

        private static object Stamp(AwardModule module)
        {
            try { return module?.DataStamp; }
            catch (Exception) { return null; }
        }

        /// <summary>Everything the setup pages of the image are read from. The same objects = the same result.</summary>
        private object[] ImageStamp(AwardBios award) => new[]
        {
            award, Stamp(award.SystemModule), Stamp(LanguageModule(award)), Stamp(award.Modules.FirstOrDefault(m => m.TypeId == 0x407F)),
            Stamp(award.Modules.FirstOrDefault(m => m.TypeId == TweaksMenu.PageModuleId)),
            LayoutFormat.Current, UpperCmos.Current, AwardSetup.HeldBits, TweaksMenu.HeldPage, TweaksMenu.SelectedPage,
        };

        private object layoutStamp;
        private LayoutFormat layout;

        /// <summary>LayoutFormat.FromAwardext of the module, the same object while its contents are the same.</summary>
        private LayoutFormat LayoutOf(AwardModule ext)
        {
            object stamp = Stamp(ext);
            if (stamp == null) return LayoutFormat.FromAwardext(null);
            if (layout == null || !ReferenceEquals(stamp, layoutStamp))
            {
                layout = LayoutFormat.FromAwardext(SafeData(ext));
                layoutStamp = stamp;
            }
            return layout;
        }

        private object[] tweaksStamp;
        private TweaksMenu.State keptTweaks;

        /// <summary>The custom pages and the room for settings, as if the extension were taken off. For reading: it is kept until the image changes.</summary>
        private TweaksMenu.State CurrentTweaksState()
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return null;
            var stamp = ImageStamp(award);
            if (tweaksStamp != null && tweaksStamp.SequenceEqual(stamp)) return keptTweaks;
            try { keptTweaks = TweaksMenu.DetectAroundExtension(award.SystemModule.GetData(), SafeData(LanguageModule(award))); }
            catch (Exception) { keptTweaks = null; }
            tweaksStamp = stamp;
            return keptTweaks;
        }

        #endregion

        #region Row edits on an extension page

        private static readonly string[] RowEdits =
        {
            "Up", "Down", "Gap", "GapOn", "GapOff", "Indent", "IndentOn", "IndentOff", "StatusNormal", "StatusShowOnly", "StatusHidden",
        };

        /// <summary>Commands that only change the order or the look of rows and ask nothing.</summary>
        private static bool IsRowEdit(string command) => RowEdits.Contains(command);

        /// <summary>Does such a command and stages the result, as every edit of the extension; "Validate and apply" builds it.</summary>
        private bool EditExtensionRows(ScreenItem folder, ScreenItem item, string command, ScreenItem[] selection)
        {
            if (item == null || item.Extension != null || (item.Placeholder && !item.ExtensionLabelLine)) return false;
            var screen = LoadSetupScreen();
            var installed = screen.Items.FirstOrDefault(i => i.Extension != null);
            if (installed == null) return false;
            if (romsipEditor?.HasPendingEdits == true)
                throw new InvalidOperationException("Apply or discard pending ROMSIP edits before building an extension.");
            var set = pendingExtension != null ? TweakSet.FromXml(pendingExtension.ToXml()) : TweakSet.ReadExtension((AwardBios)bios, installed);
            var indices = RowIndices(set, folder, selection ?? new[] { item });
            if (set.UsesTabs(screen.StockTabs)) set.PrepareTabs();   // moves lines without a tab to one; the rows keep their places
            if (!EditRows(set, indices, command)) return false;
            set.Name = (set.Name ?? "").Trim();
            pendingExtension = TweakSet.FromXml(set.ToXml());
            RefreshSetupEditor();
            RefreshSaveState();
            return true;
        }

        /// <summary>The places in the set of rows shown on one of its pages, in order.</summary>
        private static int[] RowIndices(TweakSet set, ScreenItem folder, ScreenItem[] rows) => rows.Select(row =>
        {
            int ordinal = folder.Extension.IndexOf(row);
            int index = ordinal < 0 ? -1 : set.Settings.FindIndex(x => x.ExtensionPage == (folder.ExtensionPath ?? "") && ordinal-- == 0);
            if (index < 0 || (row.Placeholder && !row.ExtensionLabelLine) || row.Extension != null ||
                set.Settings[index].Item.Name.TrimEnd() != row.Name ||
                set.Settings[index].Item.CmosIndex != row.CmosIndex || set.Settings[index].Item.CmosMask != row.Mask)
                throw new InvalidOperationException("The selected setting changed. Reopen the preview.");
            return index;
        }).OrderBy(x => x).ToArray();

        /// <summary>False when nothing changed, such as the first row moved up.</summary>
        private static bool EditRows(TweakSet set, int[] indices, string command)
        {
            bool changed = false;
            if (command == "Up" || command == "Down")
            {
                int step = command == "Up" ? -1 : 1;
                string page = set.Settings[indices[0]].ExtensionPage;
                // Visit the leading edge first. A blocked group at a boundary stays in order.
                int blocked = -1;
                var relink = set.KeepParents();
                foreach (int k in step < 0 ? indices.AsEnumerable() : indices.Reverse())
                {
                    int j = k + step;
                    while (j >= 0 && j < set.Settings.Count && set.Settings[j].ExtensionPage != page) j += step;
                    if (j < 0 || j >= set.Settings.Count || j == blocked) { blocked = k; continue; }
                    var temp = set.Settings[k]; set.Settings[k] = set.Settings[j]; set.Settings[j] = temp;
                    changed = true;
                }
                relink();
                return changed;
            }
            if (command.StartsWith("Status"))
            {
                var status = (TweaksMenu.ItemStatus)Enum.Parse(typeof(TweaksMenu.ItemStatus), command.Substring(6));
                foreach (int k in indices)
                {
                    var x = set.Settings[k];
                    var want = status == TweaksMenu.ItemStatus.Normal || (x.IsLabelLine && status == TweaksMenu.ItemStatus.ShowOnly) ? (TweaksMenu.ItemStatus?)null : status;
                    changed |= x.Status != want;
                    x.Status = want;
                }
                return changed;
            }
            bool gap = command.StartsWith("Gap");
            var first = set.Settings[indices[0]];
            bool on = command.EndsWith("On") || (!command.EndsWith("Off") && (gap ? first.BlankLineAbove : first.SubItem) != true);
            foreach (int k in indices)
                if (gap) set.Settings[k].BlankLineAbove = on;
                else set.Settings[k].SubItem = on;
            return true;
        }

        #endregion
    }
}
