using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>How the ticked settings of a set go onto a page that already has lines.</summary>
    public enum AddSetMode { Add, NewOnly, Merge, Replace }

    /// <summary>
    /// Add set to page before anything is changed: what each setting of a set would do on the page, and the set cut down to
    /// the ticked settings. Works for BIOS pages and extension pages; rows are the set's settings by index.
    /// </summary>
    public sealed class SetPreview
    {
        public enum Action { None, Add, AddSecond, Update, Skip, Clash }
        public enum ParentLink { None, InSet, OnPage, Dropped }

        /// <summary>What happens to one setting.</summary>
        public sealed class Row
        {
            public Action Action { get; internal set; }
            /// <summary>The line of the page the action is about (updated, repeated), or null.</summary>
            public string Line { get; internal set; }
            public ParentLink Parent { get; internal set; }
            /// <summary>Label of the parent on the page (Parent = OnPage).</summary>
            public string PageParent { get; internal set; }
            /// <summary>Goes onto the page.</summary>
            public bool Added => Action == Action.Add || Action == Action.AddSecond || Action == Action.Update;

            internal int Match = -1;
            internal int ParentIndex = -1;
        }

        private sealed class PageLine
        {
            public string Name;
            public string Page;
            public bool IsLabelLine;
            /// <summary>A text line of a BIOS page: Update matching keeps it for a label line with the same text.</summary>
            public bool IsHeading;
            /// <summary>Replace the page removes it, Update matching can update it.</summary>
            public bool IsSetting;
            public int CmosIndex, CmosMask, Min, Max;
        }

        private readonly TweakSet set;
        private readonly bool extension;
        private readonly string target;
        private readonly List<PageLine> lines;

        public TweakSet Set => set;
        /// <summary>The page has no lines the modes differ on.</summary>
        public bool PageEmpty => !lines.Any(l => target == "" || l.Page == target || l.Page.StartsWith(target + "/", StringComparison.Ordinal));
        /// <summary>The lines are BIOS items that move onto a new page only when the ticked settings use their CMOS bits.</summary>
        private bool adopted;
        /// <summary>Replace the page moves the page's label lines that the set has too, instead of adding them again.</summary>
        private bool replacesHeadings;

        private SetPreview(TweakSet set, bool extension, string target, IEnumerable<PageLine> lines)
        {
            this.set = set;
            this.extension = extension;
            this.target = target;
            this.lines = lines.ToList();
        }

        /// <summary>For the selected BIOS page. Pages inside the set are ignored there, all its settings go onto the one page.</summary>
        public static SetPreview ForPage(TweakSet set, byte[] sys, byte[] lang)
        {
            var state = TweaksMenu.Detect(sys, lang);
            var preview = new SetPreview(set, false, "", AwardSetup.Parse(sys, lang).Items
                .Where(i => i.Page == state.Page && !string.IsNullOrWhiteSpace(i.Name))
                .Select(i => new PageLine
                {
                    Page = "", IsLabelLine = !i.UsesCmos, IsSetting = state.IsSetting(i), IsHeading = i.SubPage == 0 && TweaksMenu.IsLabelLine(sys, i.Offset),
                    // without the sub-item mark, as sets store the label
                    Name = i.UsesCmos ? TweaksMenu.ReadItem(sys, lang, i.Offset).Name : i.Name.Trim(),
                    CmosIndex = i.CmosIndex, CmosMask = i.CmosMask, Min = i.Min, Max = i.Max,
                }));
            preview.replacesHeadings = true;
            return preview;
        }

        /// <summary>For a page of an AMI setup. CMOS bits in a set mean nothing there, so lines match by their label only.</summary>
        public static SetPreview ForAmi(TweakSet set, AmiSetup setup, AmiSetupPage page)
        {
            var preview = new SetPreview(set, false, "", page.Lines.Where(l => l.Kind != AmiLineKind.Gap && l.Text.Trim().Length > 0).Select(l => new PageLine
            {
                Page = "", Name = l.Text.Trim(), IsLabelLine = l.Item == null, IsSetting = l.Item != null && setup.IsNewSetting(l.Item), IsHeading = l.Kind == AmiLineKind.Heading,
                CmosIndex = -1, Min = 0, Max = l.Item == null || l.Item.Kind != AmiItemKind.Options ? -1 : l.Item.Options.Count - 1,
            }));
            preview.replacesHeadings = true;
            return preview;
        }

        /// <summary>
        /// For the page Prepare BIOS makes. sys and lang are copies that already have it, with the BIOS items on it that share
        /// CMOS bits with the whole set. An item goes there only with a ticked setting.
        /// </summary>
        public static SetPreview ForFirstPage(TweakSet set, byte[] sys, byte[] lang)
        {
            var preview = ForPage(set, sys, lang);
            preview.adopted = true;
            return preview;
        }

        /// <summary>For page target of an extension. Pages inside the set go below it.</summary>
        public static SetPreview ForExtension(TweakSet set, TweakSet existing, string target)
        {
            return new SetPreview(set, true, target, existing.Settings.Select(s => new PageLine
            {
                Name = s.Item.Name, Page = s.ExtensionPage, IsLabelLine = s.IsLabelLine, IsSetting = true,
                CmosIndex = s.Item.CmosIndex, CmosMask = s.Item.CmosMask,
                Max = s.Item.KeyInMax > 0 ? s.Item.KeyInMax : s.Item.Options.Count - 1,
            }));
        }

        private string Destination(string page)
        {
            page = page ?? "";
            return !extension ? "" : target == "" ? page : page == "" ? target : target + "/" + page;
        }

        private static bool Same(string a, string b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        private bool IsParent(int index, TweakSetting child)
        {
            var p = set.Settings[index];
            return !p.IsLabelLine && p.Item.Name == child.DependsOn && p.ExtensionPage == (child.DependsOnPage ?? "");
        }

        /// <summary>Index of the setting this one depends on inside the set, -1 when it has none there.</summary>
        public int ParentOf(int index)
        {
            var child = set.Settings[index];
            if (child.DependsOn == null) return -1;
            if (child.DependsOnIndex.HasValue)
            {
                int i = child.DependsOnIndex.Value;
                if (i < 0 || i >= set.Settings.Count)
                    throw new InvalidOperationException("Invalid dependency index for " + child.Item.Name);
                return i;
            }
            var found = Enumerable.Range(0, set.Settings.Count).Where(i => IsParent(i, child)).ToList();
            return found.Count == 1 ? found[0] : -1;
        }

        /// <summary>What each setting would do with these ticked.</summary>
        public Row[] Plan(IList<bool> ticked, AddSetMode mode)
        {
            var present = adopted ? lines.Where(l => set.Settings.Where((x, i) => ticked[i]).Any(x => SameSlot(l, x))).ToList() :
                mode != AddSetMode.Replace ? lines : lines.Where(l => extension ? l.Page != target : !l.IsSetting).ToList();
            var rows = set.Settings.Select(s => new Row()).ToArray();
            for (int i = 0; i < rows.Length; i++)
            {
                if (!ticked[i]) continue;
                var x = set.Settings[i];
                var row = rows[i];
                string page = Destination(x.ExtensionPage);
                var same = present.Where(l => l.Page == page && Same(l.Name, x.Item.Name)).ToList();
                row.Action = Action.Add;
                if (x.IsLabelLine && !extension && (mode == AddSetMode.Merge || (mode == AddSetMode.Replace && replacesHeadings)))
                {
                    var heading = same.FirstOrDefault(l => l.IsHeading && !rows.Any(r => r.Match == lines.IndexOf(l)));
                    if (heading != null)
                    {
                        row.Match = lines.IndexOf(heading);
                        row.Line = heading.Name;
                        row.Action = Action.Update;
                    }
                    continue;
                }
                if (mode == AddSetMode.NewOnly)
                {
                    bool repeated = Enumerable.Range(0, i).Any(k => rows[k].Added &&
                        Destination(set.Settings[k].ExtensionPage) == page && Same(set.Settings[k].Item.Name, x.Item.Name));
                    if (same.Count > 0 || repeated) row.Action = Action.Skip;
                }
                else if (mode == AddSetMode.Merge)
                {
                    var match = Matches(x, page, present, ticked);
                    if (match == null) row.Action = Action.Clash;
                    else if (match.Count > 0)
                    {
                        row.Match = lines.IndexOf(match[0]);
                        row.Line = match[0].Name;
                        row.Action = rows.Any(r => r != row && r.Match == row.Match) ? Action.Clash : Action.Update;
                    }
                }
                else
                {
                    if (extension) same = same.Where(l => l.IsLabelLine == x.IsLabelLine).ToList();
                    if (same.Count > 0) row.Action = extension ? Action.Clash : Action.AddSecond;
                }
                if (row.Line == null && same.Count > 0) row.Line = same[0].Name;
            }
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Added && set.Settings[i].DependsOn != null) Link(i, rows, present);
            return rows;
        }

        private static bool SameSlot(PageLine l, TweakSetting x) => l.CmosIndex == x.Item.CmosIndex && l.CmosMask == x.Item.CmosMask;

        /// <summary>The line Update matching updates (none = the setting is added), null when several fit. Same rules as the import.</summary>
        private List<PageLine> Matches(TweakSetting x, string page, List<PageLine> present, IList<bool> ticked)
        {
            var own = present.Where(l => l.IsSetting && l.Page == page && l.IsLabelLine == x.IsLabelLine).ToList();
            var named = own.Where(l => Same(l.Name, x.Item.Name)).ToList();
            if (named.Count == 1) return named;
            bool Slot(PageLine l) => SameSlot(l, x);
            if (extension)
            {
                if (named.Count == 0 && !x.IsLabelLine) named = own.Where(Slot).ToList();
                return named.Count > 1 ? null : named;
            }
            var slot = (named.Count > 0 ? named : own.Where(l => !set.Settings.Where((s, i) => ticked[i] && !s.IsLabelLine).Any(s => Same(s.Item.Name, l.Name)))).Where(Slot).Take(1).ToList();
            return named.Count > 1 && slot.Count == 0 ? null : slot;
        }

        private void Link(int index, Row[] rows, List<PageLine> present)
        {
            var child = set.Settings[index];
            var row = rows[index];
            int parent = ParentOf(index);
            if (parent < 0 || !rows[parent].Added)
            {
                // a namesake that does go onto the page serves as well
                var others = Enumerable.Range(0, rows.Length).Where(i => i != index && rows[i].Added && IsParent(i, child)).ToList();
                parent = others.Count == 1 ? others[0] : -1;
            }
            if (parent >= 0)
            {
                row.Parent = ParentLink.InSet;
                row.ParentIndex = parent;
                return;
            }
            string page = Destination(child.DependsOnPage);
            var updated = new HashSet<int>(rows.Where(r => r.Match >= 0).Select(r => r.Match));
            // the import finds a parent on a BIOS page only for a rule without a page of its own
            var found = !extension && !string.IsNullOrEmpty(child.DependsOnPage) ? new List<PageLine>() :
                present.Where(l => !l.IsLabelLine && l.Page == page && Same(l.Name, child.DependsOn) && !updated.Contains(lines.IndexOf(l))).ToList();
            if (found.Count == 1 && child.DependsValue >= found[0].Min && child.DependsValue <= found[0].Max)
            {
                row.Parent = ParentLink.OnPage;
                row.PageParent = found[0].Name;
            }
            else row.Parent = ParentLink.Dropped;
        }

        /// <summary>
        /// Leaves only the settings that go onto the page in the set. A setting whose parent stays out depends on the page's
        /// setting of that label when there is one, else its rule is dropped.
        /// </summary>
        public void Apply(IList<bool> ticked, AddSetMode mode)
        {
            var rows = Plan(ticked, mode);
            int clash = Array.FindIndex(rows, r => r.Action == Action.Clash);
            if (clash >= 0) throw new InvalidOperationException("Duplicate or ambiguous setting on this page: " + set.Settings[clash].Item.Name);
            var all = set.Settings.ToArray();
            var position = new int[rows.Length];
            for (int i = 0, n = 0; i < rows.Length; i++) position[i] = rows[i].Added ? n++ : -1;
            for (int i = 0; i < rows.Length; i++)
            {
                var x = all[i];
                if (!rows[i].Added || x.DependsOn == null) continue;
                if (rows[i].Parent == ParentLink.InSet)
                {
                    if (x.DependsOnIndex.HasValue) x.DependsOnIndex = position[rows[i].ParentIndex];
                    continue;
                }
                x.DependsOnIndex = null;
                if (rows[i].Parent == ParentLink.OnPage) { x.DependsOn = rows[i].PageParent; continue; }
                x.DependsOn = null;
                x.DependsOnPage = "";
                x.DependsValue = 0;
            }
            set.Settings.Clear();
            set.Settings.AddRange(all.Where((x, i) => rows[i].Added));
            // a page of the set that lost all its settings is not created; one that was empty in the file stays
            bool Below(TweakSetting x, string page) => x.ExtensionPage == page || x.ExtensionPage.StartsWith(page + "/", StringComparison.Ordinal);
            set.ExtensionPages.RemoveAll(p => all.Any(x => Below(x, p)) && !set.Settings.Any(x => Below(x, p)));
        }
    }
}
