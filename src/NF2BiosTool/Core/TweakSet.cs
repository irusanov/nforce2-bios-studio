using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace NF2BiosTool.Core
{
    public enum ApplyMode { Replace, Merge, Add }
    public enum ExtensionLayout { Classic, Automatic, Tabbed }

    /// <summary>A Setup Tweaks setting: what setup shows and saves, and what the option ROM writes for it.</summary>
    public sealed class TweakSetting
    {
        public string ExtensionPage { get; set; } = "";
        public int ExtensionWriteOrder { get; set; } = int.MaxValue;
        internal bool IsCommandRate => Item.Name == "Command Rate" && Writes.Count == 0 &&
            Item.KeyInMax == 0 && Item.CmosMask > 0 && Item.CmosMask <= 255 &&
            (Item.CmosMask & (Item.CmosMask - 1)) == 0 && Item.Options.Count == 2 &&
            (Item.Options[0] == "Auto" || Item.Options[0] == "1T") && Item.Options[1] == "2T";

        public TweaksMenu.ItemDef Item { get; set; } = new TweaksMenu.ItemDef();
        // Omitted attributes in template sets leave the target's metadata alone on merge.
        public int? FailSafe { get; set; }
        public int? Optimized { get; set; }
        public TweaksMenu.ItemStatus? Status { get; set; }
        public bool? BlankLineAbove { get; set; }
        public bool? SubItem { get; set; }
        public bool ExtensionCurrent { get; set; }
        public bool? CurrentInline { get; set; } // null = no native display requested
        /// <summary>Whether an extension page shows the running value; a set made for a regular page asks for it with CurrentInline.</summary>
        internal bool ShowsCurrent
        {
            get { return ExtensionCurrent || CurrentInline.HasValue; }
            set { ExtensionCurrent = value; if (!value) CurrentInline = null; }
        }
        public List<RomsipProfiles.Profile> Profiles { get; } = new List<RomsipProfiles.Profile>();
        public List<bool> HiddenOptions { get; set; }
        public List<NftAction> Writes { get; } = new List<NftAction>();

        /// <summary>Register value for options 1..n (empty = the option number).</summary>
        public List<ushort> Lut { get; } = new List<ushort>();

        /// <summary>The writes add to what the BIOS already set (needs the $NFT v2 ROM).</summary>
        public bool Relative { get; set; }

        /// <summary>Written right after the BIOS's memory init by the early boot hook (EarlyHook) instead of the option ROM.</summary>
        public bool Early { get { return early || Writes.Any(w => w.IsRomsip); } set { early = value; } }
        private bool early;

        /// <summary>
        /// The label of the setting this one depends on (null = none), on page DependsOnPage. While the
        /// parent disables it (DependsKind, DependsValue = the parent's option number) the page greys it, its value stays
        /// in CMOS and its register writes are skipped at boot.
        /// </summary>
        /// <summary>A text line on an extension page: no CMOS field, no register writes (cmos/mask 00 in a set).</summary>
        public bool IsLabelLine => Item.CmosMask == 0;
        public string DependsOn { get; set; }
        // Only needed when multiple native settings share the parent's label.
        public int? DependsOnIndex { get; set; }
        public string DependsOnPage { get; set; } = "";
        public LinkKind DependsKind { get; set; }
        public int DependsValue { get; set; }

        /// <summary>
        /// After Edit setting: takes over from the setting before the edit what that dialog does not show (page, order,
        /// marks, parent, status, defaults, hidden options, ROMSIP profiles). Defaults and hidden flags stay with their
        /// option when options are added, removed or reordered.
        /// </summary>
        public void KeepDetails(TweakSetting old)
        {
            ExtensionPage = old.ExtensionPage;
            ExtensionWriteOrder = old.ExtensionWriteOrder;
            BlankLineAbove = old.BlankLineAbove;
            SubItem = old.SubItem;
            CurrentInline = old.CurrentInline;
            Status = old.Status;
            DependsOn = old.DependsOn;
            DependsOnIndex = old.DependsOnIndex;
            DependsOnPage = old.DependsOnPage;
            DependsKind = old.DependsKind;
            DependsValue = old.DependsValue;
            Profiles.Clear();
            Profiles.AddRange(old.Profiles.Select(p => p.Clone()));

            var source = OldOptions(old.Item);
            Optimized = MovedValue(old.Item, old.Optimized);
            FailSafe = MovedValue(old.Item, old.FailSafe);
            HiddenOptions = source == null || old.HiddenOptions == null ? null :
                source.Select(k => k >= 0 && k < old.HiddenOptions.Count && old.HiddenOptions[k]).ToList();
        }

        /// <summary>A value of the setting before the edit, as this one counts it. Null when its option is gone.</summary>
        internal int? MovedValue(TweaksMenu.ItemDef old, int? value)
        {
            if (!value.HasValue) return null;
            var source = OldOptions(old);
            if (source == null)   // typed number before or after: the value is the number itself
                return value.Value <= (Item.KeyInMax > 0 ? Item.KeyInMax : Item.Options.Count - 1) ? value : null;
            int at = source.IndexOf(value.Value);
            return at < 0 ? (int?)null : at;
        }

        /// <summary>For each option its number before the edit (-1 = new option); null when either setting is a typed number.</summary>
        private List<int> OldOptions(TweaksMenu.ItemDef old)
        {
            if (Item.KeyInMax > 0 || old.KeyInMax > 0) return null;
            var now = Item.Options;
            var map = Enumerable.Repeat(-1, now.Count).ToList();
            var free = Enumerable.Range(0, old.Options.Count).ToList();
            void Match(int k, int j) { map[k] = j; free.Remove(j); }
            // unchanged in place, then moved, then renamed in place
            for (int k = 0; k < now.Count; k++)
                if (k < old.Options.Count && now[k] == old.Options[k].Trim()) Match(k, k);
            for (int k = 0; k < now.Count; k++)
                if (map[k] < 0)
                {
                    int f = free.FindIndex(j => old.Options[j].Trim() == now[k]);
                    if (f >= 0) Match(k, free[f]);
                }
            if (now.Count == old.Options.Count)
                for (int k = 0; k < now.Count; k++)
                    if (map[k] < 0 && free.Contains(k)) Match(k, k);
            return map;
        }
    }

    /// <summary>
    /// A set of Setup Tweaks settings, saved as XML, that can be applied to any prepared image in one step.
    /// </summary>
    public sealed partial class TweakSet
    {
        public const string Extension = ".nf2tweaks";
        /// <summary>The extension and root element sets had before they were renamed. Still read, never written.</summary>
        private const string OldExtension = ".nf7tweaks", RootName = "NF2Tweaks", OldRootName = "NF7Tweaks";
        private const string OtherFiles = "|XML files (*.xml)|*.xml|All files (*.*)|*.*";
        public const string FileFilter = "Tweak sets (*.nf2tweaks, *.nf7tweaks)|*.nf2tweaks;*.nf7tweaks" + OtherFiles;
        public const string SaveFilter = "Tweak sets (*.nf2tweaks)|*.nf2tweaks" + OtherFiles;

        /// <summary>The sets in a folder by name, old .nf7tweaks files included unless the same name exists as .nf2tweaks.</summary>
        public static List<string> FilesIn(string folder)
        {
            if (!Directory.Exists(folder)) return new List<string>();
            return Directory.GetFiles(folder, "*" + Extension)
                .Concat(Directory.GetFiles(folder, "*" + OldExtension).Where(f => !File.Exists(Path.ChangeExtension(f, Extension))))
                .OrderBy(f => f).ToList();
        }

        public string Name { get; set; }
        public List<TweakSetting> Settings { get; } = new List<TweakSetting>();
        public List<string> ExtensionPages { get; } = new List<string>();
        public ExtensionLayout Layout { get; set; }

        public bool UsesTabs(bool hostTabbed) => Layout==ExtensionLayout.Tabbed ||
            (Layout==ExtensionLayout.Automatic && hostTabbed);

        // The root of a tabbed extension contains only links. Preserve a flat
        // set by putting its controls on a new tab without changing write order.
        public void PrepareTabs()
        {
            var names=new HashSet<string>(ExtensionPages.Concat(Settings.Select(s=>s.ExtensionPage))
                .Where(p=>p.Length>0).Select(p=>p.Split('/')[0]),StringComparer.OrdinalIgnoreCase);
            if (names.Count!=0 && Settings.All(s=>s.ExtensionPage.Length!=0)) return;
            string tab="Main";
            for (int i=2;names.Contains(tab);i++) tab="Main "+i;
            ExtensionPages.Insert(0,tab);
            foreach (var s in Settings)
            {
                if (s.ExtensionPage.Length == 0) s.ExtensionPage = tab;
                if (s.DependsOn != null && string.IsNullOrEmpty(s.DependsOnPage)) s.DependsOnPage = tab;
            }
        }

        /// <summary>
        /// Changes the layout. A single tab holds everything only because tabs need one (PrepareTabs), so without tabs its
        /// lines go straight on the extension's page. Several tabs stay as [Press Enter] pages.
        /// </summary>
        public void ChangeLayout(ExtensionLayout layout, bool hostTabbed)
        {
            bool tabs=UsesTabs(hostTabbed);
            Layout=layout;
            if (!tabs || UsesTabs(hostTabbed)) return;
            var top=ExtensionPages.Concat(Settings.Select(s=>s.ExtensionPage)).Select(p=>p.Split('/')[0]).Distinct().ToList();
            if (top.Count==1 && top[0].Length>0) DissolvePage(top[0]);
        }

        /// <summary>Removes a page but keeps its lines: its settings and subpages move to the page above it.</summary>
        public void DissolvePage(string path)
        {
            int slash=path.LastIndexOf('/');
            string parent=slash<0 ? "" : path.Substring(0,slash), below=path+"/";
            string Up(string p) => p==path ? parent : p.StartsWith(below,StringComparison.Ordinal) ?
                (parent.Length==0 ? "" : parent+"/")+p.Substring(below.Length) : p;
            var pages=ExtensionPages.Concat(Settings.Select(s=>s.ExtensionPage)).Distinct().ToList();
            var taken=new HashSet<string>(pages.Where(p=>Up(p)==p),StringComparer.OrdinalIgnoreCase);
            string clash=pages.FirstOrDefault(p=>p.StartsWith(below,StringComparison.Ordinal) && taken.Contains(Up(p)));
            if (clash!=null) throw new InvalidOperationException("The page above already has a page called "+clash.Substring(below.Length)+". Rename one of them first.");
            // checks for equal labels before it changes anything
            MoveSettings(Settings.Where(s=>s.ExtensionPage==path).ToList(),parent);
            foreach (var s in Settings)
            {
                s.ExtensionPage=Up(s.ExtensionPage);
                if (s.DependsOn!=null) s.DependsOnPage=Up(s.DependsOnPage ?? "");
            }
            var kept=ExtensionPages.Where(p=>p!=path).Select(Up).ToList();
            ExtensionPages.Clear();
            ExtensionPages.AddRange(kept);
        }

        /// <summary>The settings only the ROMSIP profile hook can apply: the profile selector, and those that write nothing but the ROMSIP table.</summary>
        internal List<TweakSetting> NeedRomsipHook()
        {
            return Settings.Where(x => x.Profiles.Count > 0 || (x.Writes.Count > 0 && x.Writes.All(w => w.IsRomsip))).ToList();
        }

        /// <summary>Removes these settings, and the label lines that had only them below.</summary>
        internal void RemoveWithLabels(IList<TweakSetting> selected)
        {
            var gone = new HashSet<TweakSetting>(selected);
            foreach (var page in Settings.GroupBy(x => x.ExtensionPage))
            {
                var rows = page.ToList();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (!rows[i].IsLabelLine) continue;
                    var below = rows.Skip(i + 1).TakeWhile(x => !x.IsLabelLine).ToList();
                    if (below.Count > 0 && below.All(gone.Contains)) gone.Add(rows[i]);
                }
            }
            RemoveSettings(gone);
        }

        public void RemoveSettings(IEnumerable<TweakSetting> selected)
        {
            var gone = new HashSet<TweakSetting>(selected);
            var numbered = Settings.Where(x => x.DependsOn != null && x.DependsOnIndex.HasValue).ToDictionary(x => x, x => Settings.ElementAtOrDefault(x.DependsOnIndex.Value));
            var relink = KeepParents();
            Settings.RemoveAll(gone.Contains);
            relink();
            foreach (var child in Settings.Where(x => x.DependsOn != null))
            {
                TweakSetting parent;
                if (numbered.TryGetValue(child, out parent) ? !gone.Contains(parent) : !gone.Any(x => !x.IsLabelLine && x.Item.Name == child.DependsOn &&
                    x.ExtensionPage == (child.DependsOnPage ?? ""))) continue;
                DropParent(child);
            }
        }

        /// <summary>
        /// Call it before settings are added, removed or reordered; the action it returns points the parents that are given by their
        /// number (DependsOnIndex) at the same settings again. A parent that is gone goes by its label then.
        /// </summary>
        public Action KeepParents()
        {
            var links = Settings.Where(x => x.DependsOnIndex.HasValue).Select(x => new { Child = x, Parent = Settings.ElementAtOrDefault(x.DependsOnIndex.Value) }).ToList();
            return () =>
            {
                foreach (var link in links)
                {
                    int at = link.Parent == null ? -1 : Settings.IndexOf(link.Parent);
                    link.Child.DependsOnIndex = at < 0 ? (int?)null : at;
                }
            };
        }

        /// <summary>
        /// A set of its own with copies of these settings of one page, in this set's order. The page paths go. A setting whose
        /// parent is not among them keeps the parent's label, so it links to a setting of that label where the set is added;
        /// the rule goes when that label would name another setting of the part.
        /// </summary>
        public TweakSet Part(string name, IEnumerable<TweakSetting> selected)
        {
            var wanted = new HashSet<TweakSetting>(selected);
            var rows = Settings.Where(wanted.Contains).ToList();
            var part = new TweakSet { Name = name };
            foreach (var row in rows)
            {
                // the XML copy keeps this set's own settings as they are
                var copy = FromXml(new TweakSet { Settings = { row } }.ToXml()).Settings[0];
                copy.ExtensionPage = "";
                copy.DependsOnPage = "";
                copy.DependsOnIndex = null;
                if (row.DependsOn != null)
                {
                    var parent = row.DependsOnIndex.HasValue ? Settings.ElementAtOrDefault(row.DependsOnIndex.Value) :
                        Settings.FirstOrDefault(x => !x.IsLabelLine && x.Item.Name == row.DependsOn && x.ExtensionPage == (row.DependsOnPage ?? ""));
                    int at = parent == null ? -1 : rows.IndexOf(parent);
                    if (at >= 0) copy.DependsOnIndex = row.DependsOnIndex.HasValue ? at : (int?)null;
                    else if (rows.Any(x => !x.IsLabelLine && x.Item.Name == row.DependsOn)) DropParent(copy);
                }
                part.Settings.Add(copy);
            }
            return part;
        }

        /// <summary>The settings whose parent is not in the set.</summary>
        public List<TweakSetting> WithoutParent() => Settings.Where(c => c.DependsOn != null && !Settings.Any(x => !x.IsLabelLine &&
            x.Item.Name == c.DependsOn && x.ExtensionPage == (c.DependsOnPage ?? ""))).ToList();

        public static void DropParent(TweakSetting child)
        {
            child.DependsOn = null;
            child.DependsOnIndex = null;
            child.DependsOnPage = "";
            child.DependsValue = 0;
        }

        public void RemoveExtensionPage(string path)
        {
            bool Below(string p) => p == path || p.StartsWith(path + "/", StringComparison.Ordinal);
            ExtensionPages.RemoveAll(Below);
            RemoveSettings(Settings.Where(x => Below(x.ExtensionPage)));
        }

        public void MoveSettings(IEnumerable<TweakSetting> selected, string destination)
        {
            var moved = new HashSet<TweakSetting>(selected);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in Settings.Where(x => !x.IsLabelLine && (moved.Contains(x) || x.ExtensionPage == destination)))
                if (!names.Add(row.Item.Name))
                    throw new InvalidOperationException("Duplicate setting on the destination page: " + row.Item.Name);
            foreach (var child in Settings.Where(x => x.DependsOn != null))
                if (moved.Any(x => !x.IsLabelLine && x.Item.Name == child.DependsOn &&
                    x.ExtensionPage == (child.DependsOnPage ?? ""))) child.DependsOnPage = destination;
            foreach (var row in moved) row.ExtensionPage = destination;
        }

        // Filter the incoming set before reserving CMOS or installing any bindings.
        public void KeepNewOnPage(byte[] sys, byte[] lang) => KeepNew(SetPreview.ForPage(this, sys, lang));

        public void KeepNewInExtension(TweakSet existing, string target) => KeepNew(SetPreview.ForExtension(this, existing, target));

        private void KeepNew(SetPreview preview) => preview.Apply(Settings.Select(s => true).ToArray(), AddSetMode.NewOnly);

        public TweakSet WithExtensionSet(TweakSet source, string page, ApplyMode mode)
        {
            string PathOnPage(string child) => page=="" ? child : child=="" ? page : page+"/"+child;
            var result=new TweakSet { Name=Name, Layout=Layout };
            result.Settings.AddRange(Settings.Where(x=>mode!=ApplyMode.Replace || x.ExtensionPage!=page));
            result.ExtensionPages.AddRange(ExtensionPages);
            foreach (var child in source.ExtensionPages.Select(PathOnPage))
                if (!result.ExtensionPages.Contains(child)) result.ExtensionPages.Add(child);
            var original=result.Settings.ToList();
            var updated=new HashSet<TweakSetting>();
            var incoming=FromXml(source.ToXml());
            var replacedBy=new Dictionary<TweakSetting,TweakSetting>();
            var links=new[]{this,incoming}.SelectMany(set=>set.Settings.Where(x=>x.DependsOnIndex.HasValue).Select(x=>
                new { Child=x, Parent=set.Settings.ElementAtOrDefault(x.DependsOnIndex.Value) })).ToList();
            foreach (var x in incoming.Settings)
            {
                x.ExtensionPage=PathOnPage(x.ExtensionPage);
                if (x.DependsOn!=null) x.DependsOnPage=PathOnPage(x.DependsOnPage ?? "");
                var existing=original.Where(y=>y.ExtensionPage==x.ExtensionPage).ToList();
                var match=existing.Where(y=>y.IsLabelLine==x.IsLabelLine && string.Equals(y.Item.Name,x.Item.Name,StringComparison.OrdinalIgnoreCase)).ToList();
                if (mode==ApplyMode.Merge && !x.IsLabelLine && match.Count==0)
                    match=existing.Where(y=>y.Item.CmosIndex==x.Item.CmosIndex && y.Item.CmosMask==x.Item.CmosMask).ToList();
                if (match.Count==0)
                {
                    if (Settings.Count!=0) x.ExtensionWriteOrder=int.MaxValue;
                    result.Settings.Add(x);
                }
                else
                {
                    if (mode!=ApplyMode.Merge || match.Count!=1 || !updated.Add(match[0]))
                        throw new InvalidOperationException("Duplicate or ambiguous setting on this page: "+x.Item.Name);
                    x.ExtensionWriteOrder=match[0].ExtensionWriteOrder;
                    result.Settings[result.Settings.IndexOf(match[0])]=x;
                    replacedBy.Add(match[0],x);
                }
            }
            // parents given by their number have another one here; this set's own settings stay as they are
            foreach (var link in links.Select(k=>
            {
                TweakSetting now=null;
                if (k.Parent!=null && !replacedBy.TryGetValue(k.Parent,out now)) now=k.Parent;
                return new { k.Child, At=result.Settings.IndexOf(k.Child), Parent=now==null ? -1 : result.Settings.IndexOf(now) };
            }).ToList())
            {
                if (link.At<0 || link.Child.DependsOnIndex==link.Parent) continue;
                var child=original.Contains(link.Child) ? FromXml(new TweakSet { Settings={ link.Child } }.ToXml()).Settings[0] : link.Child;
                child.DependsOnIndex=link.Parent<0 ? (int?)null : link.Parent;
                result.Settings[link.At]=child;
            }
            return result;
        }

        // The menu defines the controls. Only the extension's own ISA ROM and
        // matching early-hook fields supply register actions.
        /// <summary>The extension's rows as settings, without what the boot code does with them (writes, hooks, ROMSIP profiles).</summary>
        internal static TweakSet ReadExtensionRows(ScreenItem launcher)
        {
            var set = new TweakSet { Name=launcher.Name.Trim(), Layout=launcher.Layout };
            void ReadPage(ScreenItem page)
            {
                if (page.ExtensionPath.Length>0) set.ExtensionPages.Add(page.ExtensionPath);
                foreach (var row in page.Extension)
                {
                    if (row.Extension!=null) { ReadPage(row); continue; }
                    if (row.Placeholder && !row.ExtensionLabelLine) continue;
                    var setting=new TweakSetting { ExtensionPage=page.ExtensionPath };
                    var def=setting.Item;
                    def.Name=row.Name;
                    if (row.Invisible) setting.Status=TweaksMenu.ItemStatus.Hidden;
                    else if (!row.Placeholder && (row.Flags&4)!=0) setting.Status=TweaksMenu.ItemStatus.ShowOnly;
                    if (row.Hidden.Any(h=>h)) setting.HiddenOptions=row.Hidden.ToList();
                    setting.Optimized=row.ExtensionOptimized;
                    setting.FailSafe=row.ExtensionFailSafe;
                    if (row.Placeholder)
                    {
                        def.Help=row.Help ?? "";
                        if (row.ExtensionGap) setting.BlankLineAbove=true;
                        if (row.ExtensionSubItem) setting.SubItem=true;
                        set.Settings.Add(setting);
                        continue;
                    }
                    if (row.ExtensionGap) setting.BlankLineAbove=true;
                    if (row.ExtensionSubItem) setting.SubItem=true;
                    setting.ExtensionCurrent=row.ExtensionCurrent;
                    if (row.ExtensionParent!=null)
                    {
                        setting.DependsOn=row.ExtensionParent.Name;
                        setting.DependsOnPage=row.ExtensionParentPage ?? "";
                        setting.DependsKind=row.ExtensionParentKind;
                        setting.DependsValue=row.ExtensionParentValue;
                    }
                    def.Help=row.Help ?? "";
                    def.CmosIndex=row.CmosIndex;
                    def.CmosMask=row.Mask;
                    if (row.ExtensionNumber) { def.KeyInMax=row.Max; def.KeyInHex=row.HexInput; }
                    else def.Options.AddRange(row.Options);
                    set.Settings.Add(setting);
                }
            }
            ReadPage(launcher);
            return set;
        }

        public static TweakSet ReadExtension(AwardBios bios, ScreenItem launcher)
        {
            var set=ReadExtensionRows(launcher);
            int order=0;
            void Bind(NftField field,bool early)
            {
                var match=set.Settings.SingleOrDefault(x=>x.Item.CmosIndex==field.CmosIndex && x.Item.CmosMask==field.CmosMask);
                if (match==null || match.Writes.Count!=0)
                    throw new InvalidOperationException("A register write cannot be matched to a unique extension setting.");
                match.Writes.AddRange(field.Actions.Select(a=>a.Clone()));
                match.Lut.AddRange(field.Lut);
                match.Relative=field.Relative;
                match.Early=early;
                match.ExtensionWriteOrder=order++;
            }
            var rom=bios.ExtensionRom;
            if (IsExtensionRom(rom))
                foreach (var field in NftRom.Parse(rom.GetData()).Fields) Bind(field,false);
            var hook=bios.EarlyHookInfo;
            if (hook.State==EarlyHook.HookState.Applied)
                foreach (var field in hook.Fields)
                    if (set.OwnsField(field.CmosIndex, field.CmosMask)) Bind(field,true);
            set.CaptureBindings(bios);
            var cr=bios.CommandRateHookInfo;
            if (cr.State==CommandRateHook.HookState.Applied && set.OwnsField(cr.CmosIndex, cr.CmosBit) &&
                !set.Settings.Any(x=>x.IsCommandRate && x.Item.CmosIndex==cr.CmosIndex && x.Item.CmosMask==cr.CmosBit))
                throw new InvalidOperationException("The Command Rate hook belongs to another setting.");
            return set;
        }

        internal bool OwnsField(int index, int mask) => Settings.Any(x => !x.IsLabelLine &&
            x.Item.CmosIndex == index && (x.Item.CmosMask & mask) != 0);

        public static bool IsExtensionRom(BiosModule module) =>
            module!=null && string.Equals(module.Name.TrimEnd('\0'),"NF2SETUP.BIN",StringComparison.OrdinalIgnoreCase);

        #region From / to an image

        /// <summary>The lines of the selected page that go in a set, top to bottom: its settings and the label lines the user added.</summary>
        public static List<SetupItem> PageLines(byte[] sys, byte[] lang, byte[] ext)
        {
            var st = TweaksMenu.Detect(sys, lang);
            // current value lines have the shape of label lines
            var records = ext == null ? new List<int>() : LiveValues.Detect(sys, lang, ext).Records;
            return AwardSetup.Parse(sys, lang).Items.Where(i => st.IsSetting(i) || (st.HasWorkPage && i.Page == st.Page &&
                TweaksMenu.IsOwnLabelLine(st, sys, i) && !records.Contains(i.Offset))).OrderBy(i => i.Row).ToList();
        }

        /// <summary>The settings on the custom page, top to bottom, with their option ROM entries; labelLines adds the user's label lines.</summary>
        public static TweakSet FromImage(byte[] sys, byte[] lang, NftRom rom, string name, byte[] ext = null, bool labelLines = false)
        {
            var set = new TweakSet { Name = name };
            var setup = AwardSetup.Parse(sys, lang);
            var st = TweaksMenu.Detect(sys, lang);
            if (!st.HasWorkPage) return set;
            var links = LiveValues.AllLinks(sys, ext).Where(k => !k.Stock).ToList();
            var live = ext == null ? null : LiveValues.Detect(sys, lang, ext);
            var lines = labelLines ? PageLines(sys, lang, ext) : setup.Items.Where(i => st.IsSetting(i)).OrderBy(i => i.Row).ToList();
            var records = lines.Select(l => setup.Items.First(i => i.Offset == l.Offset)).ToList();
            var labels = records.Select(i => st.IsSetting(i) ? TweaksMenu.ReadItem(sys, lang, i.Offset).Name : null).ToList();
            foreach (var it in records)
            {
                if (!st.IsSetting(it))
                {
                    set.Settings.Add(new TweakSetting
                    {
                        Item = new TweaksMenu.ItemDef { Name = (TweaksMenu.ReadItemTextAt(sys, lang, it.Offset).Name ?? "").Trim(), Help = "" },
                        Status = TweaksMenu.GetStatus(sys, it.Offset) == TweaksMenu.ItemStatus.Hidden ? TweaksMenu.ItemStatus.Hidden : (TweaksMenu.ItemStatus?)null,
                        BlankLineAbove = TweaksMenu.GetBlankLineAbove(sys, it.Offset),
                        SubItem = TweaksMenu.IsSubItem(sys, lang, it.Offset),
                    });
                    continue;
                }
                var s = new TweakSetting { Item = TweaksMenu.ReadItem(sys, lang, it.Offset) };
                var display = live?.Lines.FirstOrDefault(l => l.After == it.Offset);
                if (display != null) s.CurrentInline = display.Inline;
                var defaults = TweaksMenu.ReadDefaults(sys, it.Offset);
                s.FailSafe = defaults[0];
                s.Optimized = defaults[1];
                s.Status = TweaksMenu.GetStatus(sys, it.Offset);
                s.BlankLineAbove = TweaksMenu.GetBlankLineAbove(sys, it.Offset);
                s.SubItem = TweaksMenu.IsSubItem(sys, lang, it.Offset);
                // The indentation flag and the runtime grey-out rule are independent.
                foreach (var link in links.Where(k => k.Children.Contains(it.Offset)))
                {
                    if (s.DependsOn != null)
                        throw new InvalidOperationException("Multiple dependency rules for " + s.Item.Name);
                    var parent = setup.Items.Single(p => p.Offset == link.Parent && p.Page == it.Page);
                    s.DependsOn = TweaksMenu.ReadItem(sys, lang, parent.Offset).Name;
                    int index = records.IndexOf(parent);
                    if (index >= 0 && labels.Count(label => label == s.DependsOn) > 1)
                        s.DependsOnIndex = index;
                    if (index < 0 && labels.Contains(s.DependsOn))
                        throw new InvalidOperationException("A stock parent shares the label '" + s.DependsOn + "' with a custom setting. Rename the custom setting before exporting.");
                    s.DependsKind = link.Kind;
                    s.DependsValue = link.Value;
                }
                if (s.Item.KeyInMax == 0)
                    s.HiddenOptions = TweaksMenu.ReadItemTextAt(sys, lang, it.Offset).Hidden;
                var f = rom != null ? rom.FindField(it.CmosIndex, it.CmosMask) : null;
                if (f != null)
                {
                    s.Writes.AddRange(f.Actions.Select(a => a.Clone()));
                    s.Lut.AddRange(f.Lut);
                    s.Relative = f.Relative;
                    s.Early = f.Early;
                }
                set.Settings.Add(s);
            }
            return set;
        }

        // Resolve against the original page. An earlier update must not become
        // the slot match for a later setting in the same import. An item whose label is in
        // the set belongs to that setting, also when another one was moved to its CMOS bits.
        private List<SetupItem> MergeTargets(byte[] sys, byte[] lang, List<SetupItem> items)
        {
            var names = items.ToDictionary(i => i.Offset, i => TweaksMenu.ReadItem(sys, lang, i.Offset).Name);
            var labels = new HashSet<string>(Settings.Where(s => !s.IsLabelLine).Select(s => s.Item.Name?.Trim() ?? ""), StringComparer.OrdinalIgnoreCase);
            var unnamed = items.Where(i => !labels.Contains(names[i.Offset] ?? "")).ToList();
            return Settings.Select(s =>
            {
                if (s.IsLabelLine) return null;
                var named = items.Where(i => string.Equals(names[i.Offset], s.Item.Name?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count == 1) return named[0];
                var slot = (named.Count > 0 ? named : unnamed).FirstOrDefault(i =>
                    i.CmosIndex == s.Item.CmosIndex && i.CmosMask == s.Item.CmosMask);
                if (named.Count > 1 && slot == null)
                    throw new InvalidOperationException("Ambiguous setting label: " + s.Item.Name);
                return slot;
            }).ToList();
        }

        internal HashSet<int> TargetOffsets(byte[] sys, byte[] lang, ApplyMode mode)
        {
            if (mode == ApplyMode.Add) return new HashSet<int>();
            var items = PageItems(sys, lang);
            if (mode == ApplyMode.Merge) items = MergeTargets(sys, lang, items);
            return new HashSet<int>(items.Where(i => i != null).Select(i => i.Offset));
        }

        internal string RetainedConflict(IEnumerable<SetupItem> retained)
        {
            foreach (var s in Settings)
            {
                var owner = retained.FirstOrDefault(i => i.CmosBytes().Any(c =>
                    c.Key == s.Item.CmosIndex && (c.Value & s.Item.CmosMask) != 0));
                if (owner != null)
                    return "'" + s.Item.Name + "' overlaps '" + owner.Name + "'. Move the conflicting CMOS bits before merging.";
            }
            return null;
        }

        /// <summary>
        /// Applies the set to a prepared image. replace: the page's current settings (and their ROM entries) are
        /// deleted first; otherwise a setting with the same label or the same CMOS bits is updated and the rest are added.
        /// Returns what was done, one line per setting.
        /// </summary>
        public List<string> ApplyTo(byte[] sys, ref byte[] lang, NftRom rom, bool replace)
        {
            return ApplyTo(sys, ref lang, rom, replace ? ApplyMode.Replace : ApplyMode.Merge);
        }

        /// <summary>
        /// Replace: the page's settings go first. Merge: a setting with the same label or CMOS bits is updated, the rest
        /// are added. Add: every setting is added as a new one (move clashing CMOS bits first, see MoveClashing).
        /// </summary>
        public List<string> ApplyTo(byte[] sys, ref byte[] lang, NftRom rom, ApplyMode mode, byte[] ext = null)
        {
            bool replace = mode == ApplyMode.Replace;
            var log = new List<string>();
            if (Settings.Count == 0) throw new InvalidOperationException("The set has no settings.");

            var headings = new HashSet<TweakSetting>();   // label lines of the set that the page keeps its own line for
            if (replace) RemoveHeadings(sys, lang, ext, headings, log);
            var items = PageItems(sys, lang);
            List<SetupItem> targets = null;
            List<SetupItem> retained = null;
            if (mode == ApplyMode.Merge)
            {
                targets = MergeTargets(sys, lang, items);
                var matched = targets.Where(i => i != null).ToList();
                if (matched.Distinct().Count() != matched.Count)
                    throw new InvalidOperationException("Multiple imported settings match the same setup item.");
                string conflict = RetainedConflict(items.Except(matched).ToList());
                if (conflict != null) throw new InvalidOperationException(conflict);
                // Detach moved entries together so a swap cannot update the wrong field.
                retained = AwardSetup.Parse(sys, lang).Items.Where(i => !matched.Any(m => m.Offset == i.Offset)).ToList();
                for (int k = 0; k < targets.Count; k++)
                {
                    var old = targets[k];
                    var dest = Settings[k].Item;
                    if (old != null && (old.CmosIndex != dest.CmosIndex || old.CmosMask != dest.CmosMask))
                        rom.RemoveUnusedField(retained, old.CmosIndex, old.CmosMask);
                }
            }

            var imported = new Dictionary<TweakSetting, int>();
            var retainedPositions = new List<int>();
            var retainedOffsets = new List<int>();
            var newOffsets = new List<int>();
            int page = TweaksMenu.Detect(sys, lang).Page;
            if (replace)
            {
                // Removing settings compacts both the record range and the rows.
                // Save display positions first and obtain the new offsets afterwards.
                var removing = new HashSet<int>(items.Select(i => i.Offset));
                var order = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page).OrderBy(i => i.Row).ToList();
                for (int i = 0; i < order.Count; i++)
                    if (!removing.Contains(order[i].Offset)) retainedPositions.Add(i);
                foreach (var it in items.OrderByDescending(i => i.Offset))
                {
                    TweaksMenu.DeleteItem(sys, it.Offset, lang);
                    if (!PageItems(sys, lang, true).Any(o => o.CmosIndex == it.CmosIndex && o.CmosMask == it.CmosMask))
                        rom.RemoveField(it.CmosIndex, it.CmosMask);
                }
                retainedOffsets.AddRange(AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page)
                    .OrderBy(i => i.Row).Select(i => i.Offset));
                log.Add("Removed the page's settings");
            }

            for (int k = 0; k < Settings.Count; k++)
            {
                var s = Settings[k];
                var match = targets == null ? null : targets[k];
                if (s.IsLabelLine)
                {
                    if (headings.Contains(s)) continue;
                    int line = WriteLabelLine(sys, ref lang, page, s, mode == ApplyMode.Merge, imported.Values, log);
                    if (line < 0) continue;
                    imported.Add(s, line);
                    if (replace) newOffsets.Add(line);
                    continue;
                }
                byte[] langNow = lang;
                if (mode == ApplyMode.Add && items.Any(it => string.Equals(TweaksMenu.ReadItem(sys, langNow, it.Offset).Name, s.Item.Name, StringComparison.OrdinalIgnoreCase)))
                    log.Add(string.Format("Note: the page already has a setting labelled '{0}'", s.Item.Name));

                var def2 = Copy(s.Item);
                // a new one goes after the last line of the page (stock items and label lines included)
                def2.Row = match != null ? match.Row : TweaksMenu.NextRow(AwardSetup.Parse(sys, lang), TweaksMenu.Detect(sys, lang).Page);
                // A new default may be hidden in the old list. Reveal it before
                // changing defaults, then hide options only after defaults are valid.
                if (match != null && s.HiddenOptions != null)
                {
                    var old = TweaksMenu.ReadItemTextAt(sys, lang, match.Offset).Hidden;
                    if (old.Any(h => h))
                        TweaksMenu.SetOptionsHidden(sys, ref lang, match.Offset, new bool[old.Count]);
                }
                var previous = replace ? items.FirstOrDefault(i =>
                    i.CmosIndex == def2.CmosIndex && i.CmosMask == def2.CmosMask) : null;
                int offset = TweaksMenu.WriteItem(sys, ref lang, match != null ? match.Offset : -1, def2, previous, s.HiddenOptions, ext);
                imported.Add(s, offset);
                if (replace)
                {
                    int reused = retainedOffsets.IndexOf(offset);
                    if (reused >= 0)
                    {
                        retainedPositions.RemoveAt(reused);
                        retainedOffsets.RemoveAt(reused);
                    }
                    newOffsets.Add(offset);
                }
                if (s.FailSafe.HasValue || s.Optimized.HasValue)
                    TweaksMenu.SetDefaults(sys, lang, offset, s.FailSafe, s.Optimized);
                if (s.HiddenOptions != null && def2.KeyInMax == 0 && s.HiddenOptions.Any(h => h))
                    TweaksMenu.SetOptionsHidden(sys, ref lang, offset, s.HiddenOptions);
                if (s.Status.HasValue) TweaksMenu.SetStatus(sys, lang, offset, s.Status.Value);
                if (s.BlankLineAbove.HasValue) TweaksMenu.SetBlankLineAbove(sys, lang, offset, s.BlankLineAbove.Value);
                if (s.SubItem.HasValue && TweaksMenu.IsSubItem(sys, lang, offset) != s.SubItem.Value)
                    TweaksMenu.SetSubItem(sys, ref lang, offset, s.SubItem.Value);
                // Merge targets may swap slots. Only the controls outside the
                // merge still own their original slots throughout the import.
                IEnumerable<SetupItem> otherOwners = mode == ApplyMode.Merge
                    ? (IEnumerable<SetupItem>)retained
                    : AwardSetup.Parse(sys, lang).Items.Where(i => i.Offset != offset);
                rom.SetField(-1, -1, def2.CmosIndex, def2.CmosMask, s.Writes, s.Lut, s.Relative, s.Early, otherOwners);
                log.Add(string.Format("{0} '{1}' (CMOS {2:X2}h/{3:X2}h, {4}, {5} writes{6})",
                    match != null ? "Updated" : "Added", def2.Name, def2.CmosIndex, def2.CmosMask,
                    def2.KeyInMax > 0 ? "typed number 0-" + def2.KeyInMax : def2.Options.Count + " options", s.Writes.Count, s.Early ? " after memory init" : ""));
            }
            if (replace)
            {
                for (int i = 0; i < retainedPositions.Count; i++)
                    newOffsets.Insert(Math.Min(retainedPositions[i], newOffsets.Count), retainedOffsets[i]);
                TweaksMenu.SetPageOrder(sys, lang, page, newOffsets);
            }
            else TweaksMenu.CompactRows(sys);
            if (replace) log.AddRange(PruneRom(sys, lang, rom));
            log.AddRange(TweaksMenu.EnsureNotEmpty(sys, ref lang, page));
            if (Settings.Any(s => s.DependsOn != null))
                log.AddRange(RestoreDependencies(sys, ref lang, ext, page, imported));
            return log;
        }

        private static List<SetupItem> PageHeadings(byte[] sys, byte[] lang, int page, string text) =>
            AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page && i.SubPage == 0 && TweaksMenu.IsLabelLine(sys, i.Offset) &&
                text.Length > 0 && string.Equals((TweaksMenu.ReadItemTextAt(sys, lang, i.Offset).Name ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase)).ToList();

        // Replace: a label line that comes back with the set goes first, so it ends up where the set has it. One that cannot
        // be removed stays, and the set's line is left out.
        private void RemoveHeadings(byte[] sys, byte[] lang, byte[] ext, HashSet<TweakSetting> kept, List<string> log)
        {
            int page = TweaksMenu.Detect(sys, lang).Page;
            foreach (var group in Settings.Where(s => s.IsLabelLine).GroupBy(s => (s.Item.Name ?? "").Trim(), StringComparer.OrdinalIgnoreCase))
            {
                var onPage = PageHeadings(sys, lang, page, group.Key).OrderByDescending(i => i.Offset).ToList();
                int left = 0;
                foreach (var line in onPage)
                {
                    if (ext != null && TweaksMenu.CanRemove(sys, lang, ext, line.Offset) == null) TweaksMenu.RemoveItem(sys, lang, ext, line.Offset);
                    else left++;
                }
                foreach (var s in group.Take(left))
                {
                    kept.Add(s);
                    log.Add(string.Format("Kept the page's label line '{0}'", s.Item.Name));
                }
            }
        }

        /// <summary>Adds a label line at the end of the page; merge updates the marks of a line with the same text instead. -1 = left out.</summary>
        private static int WriteLabelLine(byte[] sys, ref byte[] lang, int page, TweakSetting s, bool merge, ICollection<int> used, List<string> log)
        {
            string text = (s.Item.Name ?? "").Trim();
            var match = merge ? PageHeadings(sys, lang, page, text).FirstOrDefault(i => !used.Contains(i.Offset)) : null;
            if (match == null && !TweaksMenu.Detect(sys, lang).Relocated)
            {
                log.Add(string.Format("Left out the label line '{0}': it needs Make room", text));
                return -1;
            }
            int offset = match != null ? match.Offset : TweaksMenu.AddLabelLine(sys, ref lang, page, text);
            if (s.BlankLineAbove.HasValue) TweaksMenu.SetBlankLineAbove(sys, lang, offset, s.BlankLineAbove.Value);
            if (s.SubItem.HasValue && text.Length > 0 && TweaksMenu.IsSubItem(sys, lang, offset) != s.SubItem.Value)
                TweaksMenu.SetSubItem(sys, ref lang, offset, s.SubItem.Value);
            if (s.Status == TweaksMenu.ItemStatus.Hidden) TweaksMenu.SetStatus(sys, lang, offset, TweaksMenu.ItemStatus.Hidden);
            log.Add(string.Format("{0} the label line '{1}'", match != null ? "Updated" : "Added", text));
            return offset;
        }

        // Resolve after all records exist. A parent can follow its children in the
        // file, and Add can remap both CMOS fields onto a page with duplicate names.
        private List<string> RestoreDependencies(byte[] sys, ref byte[] lang, byte[] ext,
            int page, Dictionary<TweakSetting, int> imported)
        {
            if (ext == null) throw new InvalidOperationException("Restoring dependencies requires awardext.rom.");
            var info = LiveValues.Detect(sys, lang, ext);
            if (info.Unsupported != null) throw new InvalidOperationException(info.Unsupported);
            var links = info.Links.Select(k => k.Copy()).ToList();
            var items = AwardSetup.Parse(sys, lang).Items.Where(i => i.Page == page).ToList();
            var language = lang;
            var stock = LiveValues.AllLinks(sys, ext).Where(k => k.Stock).ToList();
            foreach (var child in Settings.Where(s => s.DependsOn != null))
            {
                int offset = imported[child];
                var matches = Settings.Where(s => !s.IsLabelLine && s.Item.Name == child.DependsOn &&
                    s.ExtensionPage == (child.DependsOnPage ?? "")).Select(s => imported[s]).ToList();
                if (child.DependsOnIndex.HasValue)
                {
                    int index = child.DependsOnIndex.Value;
                    if (index < 0 || index >= Settings.Count || !matches.Contains(imported[Settings[index]]))
                        throw new InvalidOperationException("Invalid dependency index for " + child.Item.Name);
                    matches = new List<int> { imported[Settings[index]] };
                }
                if (matches.Count == 0 && string.IsNullOrEmpty(child.DependsOnPage))
                    matches = items.Where(i => i.UsesCmos && !imported.ContainsValue(i.Offset) &&
                        TweaksMenu.ReadItem(sys, language, i.Offset).Name == child.DependsOn).Select(i => i.Offset).ToList();
                if (matches.Count != 1)
                    throw new InvalidOperationException("Missing or ambiguous parent '" + child.DependsOn + "' for " + child.Item.Name);
                int parent = matches[0];
                var record = items.Single(i => i.Offset == parent);
                if (child.DependsValue < record.Min || child.DependsValue > record.Max)
                    throw new InvalidOperationException("Invalid dependency value for " + child.DependsOn);
                if (stock.Any(k => k.Children.Contains(offset)))
                    throw new InvalidOperationException(child.Item.Name + " already has a firmware dependency.");
                foreach (var link in links) link.Children.Remove(offset);
                var rule = links.FirstOrDefault(k => k.Parent == parent && k.Kind == child.DependsKind && k.Value == child.DependsValue);
                if (rule == null)
                {
                    rule = new ItemLink { Parent = parent, Kind = child.DependsKind, Value = child.DependsValue };
                    links.Add(rule);
                }
                rule.Children.Add(offset);
            }
            links.RemoveAll(k => k.Children.Count == 0);
            foreach (var child in Settings.Where(s => s.DependsOn != null))
            {
                var visited = new HashSet<int>();
                int at = imported[child];
                while (visited.Add(at))
                {
                    var rule = links.FirstOrDefault(k => k.Children.Contains(at));
                    if (rule == null) break;
                    at = rule.Parent;
                    if (visited.Contains(at)) throw new InvalidOperationException("Circular dependency for " + child.Item.Name);
                }
            }
            return LiveValues.SetLinks(sys, ref lang, ext, links);
        }

        /// <summary>The BIOS or a patch uses the CMOS bit, so a setting with this mask can't have it.</summary>
        private static bool IsReserved(CmosBitInfo bit, int b, int mask) =>
            bit.BoardReserved || (bit.State == CmosBitState.Reserved && !(bit.MultiplierMark && MultiplierItem.HasMark(mask, 1 << b)));

        /// <summary>CMOS bits the set uses that the image already uses for something else (outside the page).</summary>
        public List<string> Conflicts(AwardSetup setup, Func<SetupItem, bool> own)
        {
            var list = new List<string>();
            foreach (var s in Settings)
                for (int b = 0; b < 8; b++)
                {
                    if ((s.Item.CmosMask & (1 << b)) == 0) continue;
                    var bit = setup.Bits[s.Item.CmosIndex, b];
                    if (IsReserved(bit, b, s.Item.CmosMask))
                        list.Add(string.Format("{0}: CMOS {1:X2}h bit {2} is reserved ({3})", s.Item.Name, s.Item.CmosIndex, b, bit.ReservedReason));
                    foreach (var it in bit.Items.Where(i => !own(i)))
                        list.Add(string.Format("{0}: CMOS {1:X2}h bit {2} is used by {3}", s.Item.Name, s.Item.CmosIndex, b, it.IsExtension ? "extension " + it.Name : it.Name));
                }

            // Two settings of the set on the same bits
            for (int i = 0; i < Settings.Count; i++)
                for (int j = i + 1; j < Settings.Count; j++)
                {
                    var a = Settings[i].Item;
                    var c = Settings[j].Item;
                    if (a.CmosIndex == c.CmosIndex && (a.CmosMask & c.CmosMask) != 0)
                        list.Add(string.Format("{0} and {1} share CMOS {2:X2}h bits {3:X2}h", a.Name, c.Name, a.CmosIndex, a.CmosMask & c.CmosMask));
                }
            return list.Distinct().ToList();
        }

        /// <summary>Removes ROM entries that no setting on the custom page uses (e.g. the template's when its items are absent).</summary>
        public static List<string> PruneRom(byte[] sys, byte[] lang, NftRom rom)
        {
            var items = PageItems(sys, lang, true);
            var log = new List<string>();
            foreach (var f in rom.Fields.ToList())
                if (!items.Any(i => i.CmosIndex == f.CmosIndex && i.CmosMask == f.CmosMask))
                {
                    rom.RemoveField(f.CmosIndex, f.CmosMask);
                    log.Add(string.Format("removed the option ROM entry for CMOS {0:X2}h/{1:X2}h (no setting uses it)", f.CmosIndex, f.CmosMask));
                }
            return log;
        }

        /// <summary>
        /// Moves each setting whose CMOS bits clash with the BIOS (bits used by items outside the custom page, or reserved)
        /// to a free run of the same width. Extensions prioritize wide fields and avoid splitting free bytes.
        /// Returns one line per moved setting and leaves the set unchanged if allocation fails.
        /// </summary>
        public List<string> MoveClashing(AwardSetup setup, Func<SetupItem, bool> own, bool extension = false)
            => AllocateFields(setup,own,extension,false);

        /// <summary>
        /// Moves the settings saved with an upper CMOS byte this BIOS can't give them (no upper bank, not enabled, another range)
        /// to free bits. The rest of the set keeps its bits, clashing or not. All or nothing, one line per moved setting.
        /// </summary>
        public List<string> MoveUnavailable(AwardSetup setup, Func<SetupItem, bool> own)
            => AllocateFields(setup, own, false, false, true);

        private static bool IsUnavailable(AwardSetup setup, TweakSetting s) =>
            s.Item.CmosIndex >= AwardSetup.CmosSize && (setup.Upper == null || !setup.Upper.CanAllocate(s.Item.CmosIndex));

        private List<string> AllocateFields(AwardSetup setup, Func<SetupItem, bool> own, bool extension, bool repack, bool unavailableOnly = false)
        {
            var log = new List<string>();
            var taken = new int[0x100];
            Func<int, int, bool> clashes = (idx, mask) =>
            {
                for (int b = 0; b < 8; b++)
                {
                    if ((mask & (1 << b)) == 0) continue;
                    var bit = setup.Bits[idx, b];
                    if (IsReserved(bit, b, mask) || bit.Items.Any(i => !own(i))) return true;
                }
                return (taken[idx] & mask) != 0;
            };

            var moving = new List<TweakSetting>();
            foreach (var s in Settings.Where(x => !x.IsLabelLine))
            {
                if (repack || IsUnavailable(setup, s) || !unavailableOnly && clashes(s.Item.CmosIndex, s.Item.CmosMask)) moving.Add(s);
                else taken[s.Item.CmosIndex] |= s.Item.CmosMask;
            }

            var plan = new List<KeyValuePair<TweakSetting, int>>();
            int Width(int mask) => Enumerable.Range(0,8).Count(bit => (mask & (1<<bit)) != 0);
            foreach (var s in moving.OrderByDescending(x => extension ? Width(x.Item.CmosMask) : 0))
            {
                int width = Width(s.Item.CmosMask);
                int newIdx = -1, newMask = 0;
                var slots = Enumerable.Range(0x40, 0x3A).ToList();
                // Extensions use the upper bank too: the page reads and writes Setup's CMOS buffer by index (SS:[BP+index]).
                if (setup.Upper != null && setup.Upper.Applied) slots.AddRange(Enumerable.Range(setup.Upper.AllocationFirst, setup.Upper.Check - setup.Upper.AllocationFirst));
                if (extension)
                    slots = slots.OrderBy(i => Width(setup.MaskOf(i,CmosBitState.Free) & ~taken[i]))
                        .ThenBy(i => i == s.Item.CmosIndex ? 0 : 1).ToList();
                foreach (int i in slots)
                {
                    if (newIdx >= 0) break;
                    // free in the BIOS, or used only by the custom page itself (those items are replaced or updated)
                    int free = setup.MaskOf(i, CmosBitState.Free);
                    for (int b = 0; b < 8; b++)
                        if (!setup.Bits[i, b].BoardReserved && setup.Bits[i, b].Items.Count > 0 && setup.Bits[i, b].Items.All(own)) free |= 1 << b;
                    // the multiplier item can stay on its mark
                    if (i == s.Item.CmosIndex)
                        for (int b = 0; b < 8; b++)
                            if ((s.Item.CmosMask & (1 << b)) != 0 && setup.Bits[i, b].MultiplierMark && !clashes(i, s.Item.CmosMask)) free |= 1 << b;
                    free &= ~taken[i];
                    for (int shift = 0; shift + width <= 8; shift++)
                    {
                        int mask = ((1 << width) - 1) << shift;
                        if ((free & mask) == mask) { newIdx = i; newMask = mask; break; }
                    }
                }
                // Retry from scratch only if preserving the existing assignments fragmented the bank.
                if (newIdx < 0 && extension && !repack) return AllocateFields(setup,own,true,true);
                if (newIdx < 0 && extension) throw new InvalidOperationException(
                    $"Cannot fit '{s.Item.Name}' in {width} contiguous bits in extension CMOS 40h-79h" +
                    (setup.Upper != null && setup.Upper.Applied ? $" or {setup.Upper.AllocationFirst:X2}h-{setup.Upper.Last:X2}h. Reduce the set."
                     : setup.Upper != null && setup.Upper.Supported ? ". Enable the upper CMOS bank or reduce the set." : ". Reduce the set."));
                if (newIdx < 0) throw new InvalidOperationException(string.Format("No free run of {0} CMOS bits in 40h-79h{2} for '{1}'. Nothing was changed; free some CMOS bits (delete or move settings){3} or use a smaller set.", width, s.Item.Name,
                    setup.Upper != null && setup.Upper.Applied ? string.Format(" or {0:X2}h-{1:X2}h", setup.Upper.AllocationFirst, setup.Upper.Last) : "",
                    setup.Upper != null && setup.Upper.Supported && !setup.Upper.Applied ? ", enable the upper CMOS bank" : ""));
                taken[newIdx] |= newMask;
                if (newIdx == s.Item.CmosIndex && newMask == s.Item.CmosMask) continue;
                log.Add(string.Format("Moved '{0}' from CMOS {1:X2}h/{2:X2}h to {3:X2}h/{4:X2}h", s.Item.Name, s.Item.CmosIndex, s.Item.CmosMask, newIdx, newMask));
                plan.Add(new KeyValuePair<TweakSetting, int>(s, newIdx << 8 | newMask));
            }
            // all or nothing: the set is changed only when every clashing setting found room
            foreach (var m in plan)
            {
                m.Key.Item.CmosIndex = m.Value >> 8;
                m.Key.Item.CmosMask = m.Value & 0xFF;
            }
            return log;
        }

        /// <summary>The settings of the selected custom page, or of every custom page.</summary>
        private static List<SetupItem> PageItems(byte[] sys, byte[] lang, bool allPages = false)
        {
            var st = TweaksMenu.Detect(sys, lang);
            return AwardSetup.Parse(sys, lang).Items.Where(i => st.IsSetting(i, allPages)).ToList();
        }

        private static TweaksMenu.ItemDef Copy(TweaksMenu.ItemDef d)
        {
            var c = new TweaksMenu.ItemDef { Name = d.Name, Help = d.Help, CmosIndex = d.CmosIndex, CmosMask = d.CmosMask, Row = d.Row, KeyInMax = d.KeyInMax, KeyInHex = d.KeyInHex };
            c.Options.AddRange(d.Options);
            return c;
        }

        #endregion

        #region File

        public string ToXml()
        {
            var root = new XElement(RootName, new XAttribute("version", 2));
            if (!string.IsNullOrEmpty(Name)) root.Add(new XAttribute("name", Name));
            if (Layout!=ExtensionLayout.Classic) root.Add(new XAttribute("extensionLayout",Layout));
            foreach (string path in ExtensionPages) root.Add(new XElement("ExtensionPage",new XAttribute("path",path)));
            foreach (var s in Settings)
            {
                var e = new XElement("Setting",
                    new XAttribute("label", s.Item.Name ?? ""),
                    new XAttribute("cmos", s.Item.CmosIndex.ToString("X2")),
                    new XAttribute("mask", s.Item.CmosMask.ToString("X2")));
                if (s.Relative) e.Add(new XAttribute("relative", "1"));
                if (!string.IsNullOrEmpty(s.ExtensionPage)) e.Add(new XAttribute("extensionPage",s.ExtensionPage));
                if (s.ExtensionWriteOrder!=int.MaxValue) e.Add(new XAttribute("extensionWriteOrder",s.ExtensionWriteOrder));
                if (s.Early) e.Add(new XAttribute("early", "1"));
                if (s.FailSafe.HasValue) e.Add(new XAttribute("failSafe", s.FailSafe.Value.ToString("X")));
                if (s.Optimized.HasValue) e.Add(new XAttribute("optimized", s.Optimized.Value.ToString("X")));
                if (s.Status.HasValue) e.Add(new XAttribute("status", s.Status.Value.ToString()));
                if (s.BlankLineAbove.HasValue) e.Add(new XAttribute("blankLineAbove", s.BlankLineAbove.Value ? "1" : "0"));
                if (s.SubItem.HasValue) e.Add(new XAttribute("subItem", s.SubItem.Value ? "1" : "0"));
                if (s.ExtensionCurrent) e.Add(new XAttribute("extensionCurrent","1"));
                if (s.CurrentInline.HasValue) e.Add(new XAttribute("currentValue", s.CurrentInline.Value ? "inline" : "line"));
                foreach (var profile in s.Profiles)
                    e.Add(new XElement("RomsipProfile", new XAttribute("label", profile.Label), Convert.ToBase64String(profile.Table)));
                if (s.DependsOn!=null)
                {
                    e.Add(new XAttribute("dependsOn",s.DependsOn));
                    if (s.DependsOnIndex.HasValue) e.Add(new XAttribute("dependsOnIndex",s.DependsOnIndex.Value));
                    if (!string.IsNullOrEmpty(s.DependsOnPage)) e.Add(new XAttribute("dependsOnPage",s.DependsOnPage));
                    e.Add(new XAttribute("dependsRule",s.DependsKind==LinkKind.DisableWhenEqual ? "greyedWhen" : s.DependsKind==LinkKind.DisableWhenBelow ? "greyedBelow" :
                        s.DependsKind==LinkKind.DisableWhenAbove ? "greyedAbove" : "editableWhen"));
                    e.Add(new XAttribute("dependsValue",s.DependsValue.ToString("X")));
                }
                if (s.HiddenOptions != null && s.Item.KeyInMax == 0)
                    e.Add(new XAttribute("hiddenOptions", string.Concat(s.HiddenOptions.Select(h => h ? "1" : "0"))));
                if (s.Item.KeyInMax > 0) e.Add(new XAttribute("keyin", s.Item.KeyInMax.ToString("X")));
                if (s.Item.KeyInMax > 0 && s.Item.KeyInHex) e.Add(new XAttribute("keyinHex", "1"));
                if (!string.IsNullOrEmpty(s.Item.Help)) e.Add(new XElement("Help", s.Item.Help));
                foreach (var label in s.Item.Options)
                    e.Add(new XElement("Option", new XAttribute("label", label)));
                if (s.Lut.Count > 0)
                    e.Add(new XElement("Lookup", s.Lut.Select(v => new XElement("Entry", new XAttribute("value", v.ToString("X"))))));
                foreach (var w in s.Writes)
                    if (w.IsRomsip) e.Add(new XElement("Write",
                        new XAttribute("romsip", w.Register.ToString("X2")),
                        new XAttribute("rows", w.EveryRow ? "all" : "one"),
                        w.OneIsZero ? new XAttribute("oneIsZero", "1") : null,
                        new XAttribute("mask", w.WriteMask.ToString("X8")),
                        new XAttribute("multiplier", w.Multiplier.ToString("X8"))));
                    else e.Add(new XElement("Write",
                        new XAttribute("bus", w.Bus.ToString("X2")),
                        new XAttribute("dev", w.Device.ToString("X2")),
                        new XAttribute("fn", w.Function.ToString()),
                        new XAttribute("reg", w.Register.ToString("X2")),
                        new XAttribute("mask", w.WriteMask.ToString("X8")),
                        new XAttribute("multiplier", w.Multiplier.ToString("X8"))));
                root.Add(e);
            }
            return new XDocument(
                new XComment(" Setup Tweaks settings for nForce2 BIOS Studio. Numbers are hex. Option 0 is Auto; " +
                             "Lookup entries map inputs starting at 1. Inputs past the last entry skip writes. Without Lookup the input is used directly. " +
                             "early=\"1\": written right after memory init (boot hook) instead of by the option ROM. " +
                             "Write romsip=\"offset\": changes the ROMSIP table instead of a register (rows=\"all\": every multiplier row from there). " +
                             "keyin=\"max\": a typed number 0..max instead of options (0 = Auto). "),
                root).ToString();
        }

        public static TweakSet FromXml(string xml)
        {
            XDocument doc;
            try { doc = XDocument.Parse(xml); }
            catch (Exception ex) { throw new FormatException("Not a Setup Tweaks set: " + ex.Message); }

            var root = doc.Root;
            if (root == null || (root.Name != RootName && root.Name != OldRootName)) throw new FormatException("Expected a Setup Tweaks XML file.");
            if ((string)root.Attribute("version") != "2") throw new FormatException("Expected a version 2 Setup Tweaks set.");

            var set = new TweakSet { Name = (string)root.Attribute("name") };
            if (root.Attribute("extensionLayout")!=null)
            {
                if (!Enum.TryParse((string)root.Attribute("extensionLayout"),out ExtensionLayout layout) ||
                    !Enum.IsDefined(typeof(ExtensionLayout),layout)) throw new FormatException("Unknown extension layout.");
                set.Layout=layout;
            }
            foreach (var page in root.Elements("ExtensionPage"))
                set.ExtensionPages.Add((string)page.Attribute("path") ?? "");
            int n = 0;
            foreach (var e in root.Elements("Setting"))
            {
                n++;
                string where = "Setting " + n;
                var s = new TweakSetting();
                s.Item.Name = (string)e.Attribute("label") ?? "";
                s.ExtensionPage = (string)e.Attribute("extensionPage") ?? "";
                s.ExtensionWriteOrder = (int?)e.Attribute("extensionWriteOrder") ?? int.MaxValue;
                s.Item.Help = ((string)e.Element("Help") ?? "").Replace("\r", "");
                s.Item.CmosIndex = (int)Hex(e, "cmos", 0xEF, where);
                s.Item.CmosMask = (int)Hex(e, "mask", 0xFF, where);
                s.Relative = (string)e.Attribute("relative") == "1";
                s.Early = (string)e.Attribute("early") == "1";
                if (e.Attribute("keyin") != null) s.Item.KeyInMax = (int)Hex(e, "keyin", 999, where);
                s.Item.KeyInHex = (string)e.Attribute("keyinHex") == "1";
                if (s.Item.KeyInHex && (s.Item.KeyInMax < 1 || s.Item.KeyInMax > 255))
                    throw new FormatException("Hexadecimal input requires a maximum from 01 to FF.");

                if (e.Elements("Option").Attributes("value").Any())
                    throw new FormatException(where + ": version 2 uses Lookup entries for register values.");
                if (s.Item.KeyInMax == 0)
                    s.Item.Options.AddRange(e.Elements("Option").Select(o => (string)o.Attribute("label") ?? ""));
                if (e.Attribute("failSafe") != null) s.FailSafe = (int)Hex(e, "failSafe", 0xFFFF, where);
                if (e.Attribute("optimized") != null) s.Optimized = (int)Hex(e, "optimized", 0xFFFF, where);
                string status = (string)e.Attribute("status");
                if (e.Attribute("blankLineAbove") != null) s.BlankLineAbove = Hex(e, "blankLineAbove", 1, where) == 1;
                if (e.Attribute("subItem") != null) s.SubItem = Hex(e, "subItem", 1, where) == 1;
                if (e.Attribute("currentValue") != null)
                {
                    string mode = (string)e.Attribute("currentValue");
                    if (mode != "inline" && mode != "line") throw new FormatException(where + ": invalid current value mode.");
                    s.CurrentInline = mode == "inline";
                }
                foreach (var profile in e.Elements("RomsipProfile"))
                {
                    if (profile.Value.Length > 512 || s.Profiles.Count >= RomsipProfiles.MaxProfiles)
                        throw new FormatException(where + ": invalid ROMSIP profile size or count.");
                    var bytes = Convert.FromBase64String(profile.Value);
                    if (bytes.Length != 256) throw new FormatException(where + ": expected a 256-byte ROMSIP table.");
                    s.Profiles.Add(new RomsipProfiles.Profile { Label = (string)profile.Attribute("label") ?? "", Table = bytes });
                }
                if (e.Attribute("extensionCurrent")!=null) s.ExtensionCurrent=Hex(e,"extensionCurrent",1,where)==1;
                if (e.Attribute("dependsOn")!=null)
                {
                    s.DependsOn=(string)e.Attribute("dependsOn");
                    s.DependsOnIndex=(int?)e.Attribute("dependsOnIndex");
                    s.DependsOnPage=(string)e.Attribute("dependsOnPage") ?? "";
                    switch ((string)e.Attribute("dependsRule") ?? "editableWhen")
                    {
                        case "editableWhen": s.DependsKind=LinkKind.EnableWhenEqual; break;
                        case "greyedWhen": s.DependsKind=LinkKind.DisableWhenEqual; break;
                        case "greyedBelow": s.DependsKind=LinkKind.DisableWhenBelow; break;
                        case "greyedAbove": s.DependsKind=LinkKind.DisableWhenAbove; break;
                        default: throw new FormatException(where + ": dependsRule must be editableWhen, greyedWhen, greyedBelow or greyedAbove.");
                    }
                    s.DependsValue=(int)Hex(e,"dependsValue",0xFF,where);
                }
                if (status != null)
                {
                    if (!Enum.IsDefined(typeof(TweaksMenu.ItemStatus), status)) throw new FormatException(where + ": invalid status.");
                    s.Status = (TweaksMenu.ItemStatus)Enum.Parse(typeof(TweaksMenu.ItemStatus), status);
                }
                string flags = (string)e.Attribute("hiddenOptions");
                if (flags != null)
                {
                    if (s.Item.KeyInMax > 0 || flags.Length != s.Item.Options.Count || flags.Any(c => c != '0' && c != '1'))
                        throw new FormatException(where + ": expected one visibility flag per option.");
                    s.HiddenOptions = flags.Select(c => c == '1').ToList();
                }
                var lookup = e.Element("Lookup");
                if (lookup != null)
                {
                    if (e.Elements("Lookup").Skip(1).Any() || !lookup.HasElements ||
                        lookup.Elements().Any(child => child.Name != "Entry"))
                        throw new FormatException(where + ": invalid Lookup table.");
                    foreach (var entry in lookup.Elements("Entry"))
                        s.Lut.Add((ushort)Hex(entry, "value", 0xFFFF, where));
                }

                foreach (var w in e.Elements("Write"))
                {
                    if (w.Attribute("romsip") != null)
                    {
                        int offset = (int)Hex(w, "romsip", 0xFF, where);
                        if ((offset & 3) != 0 || offset < 4) throw new FormatException(where + ": ROMSIP offsets are 04 to FC, dword aligned.");
                        string rows = (string)w.Attribute("rows") ?? "one";
                        if (rows != "all" && rows != "one") throw new FormatException(where + ": rows must be all or one.");
                        string zero = (string)w.Attribute("oneIsZero") ?? "0";
                        if (zero != "0" && zero != "1") throw new FormatException(where + ": oneIsZero must be 0 or 1.");
                        s.Writes.Add(new NftAction
                        {
                            PciAddress = NftAction.MakeRomsipAddress(offset, rows == "all", zero == "1"),
                            WriteMask = Hex(w, "mask", uint.MaxValue, where),
                            Multiplier = Hex(w, "multiplier", uint.MaxValue, where),
                        });
                        continue;
                    }
                    int reg = (int)Hex(w, "reg", 0xFF, where);
                    if ((reg & 3) != 0) throw new FormatException(where + ": register " + reg.ToString("X2") + " is not dword aligned.");
                    s.Writes.Add(new NftAction
                    {
                        PciAddress = NftAction.MakeAddress((int)Hex(w, "bus", 0xFF, where), (int)Hex(w, "dev", 0x1F, where), (int)Hex(w, "fn", 7, where), reg),
                        WriteMask = Hex(w, "mask", uint.MaxValue, where),
                        Multiplier = Hex(w, "multiplier", uint.MaxValue, where),
                    });
                }
                set.Settings.Add(s);
            }
            set.CheckBindings();
            return set;
        }

        private static uint Hex(XElement e, string attr, uint max, string where)
        {
            string s = (string)e.Attribute(attr);
            uint v;
            if (s == null || !uint.TryParse(s.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) || v > max)
                throw new FormatException(string.Format("{0}: '{1}' must be a hex number up to {2:X}.", where, attr, max));
            return v;
        }

        #endregion
    }
}
