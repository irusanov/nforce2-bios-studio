using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>One item as the setup screen shows it.</summary>
    public sealed class ScreenItem
    {
        internal int NameWord { get; set; }
        public int Offset { get; set; }
        public string Name { get; set; }
        public string Help { get; set; }
        public bool UnreadableHelp { get; set; }
        public int Flags { get; set; }
        public int CmosIndex { get; set; }
        public int Mask { get; set; }
        /// <summary>+06h: the mask the fail-safe default (+13h) is stored under.</summary>
        public int FailSafeMask { get; set; }
        public int Min { get; set; }
        public int Max { get; set; }
        public int Page { get; set; }
        public int Row { get; set; }
        public int Target { get; set; }
        public int FailSafe { get; set; }
        public int Optimized { get; set; }
        public List<string> Options { get; } = new List<string>();
        public List<bool> Hidden { get; } = new List<bool>();
        /// <summary>The label is a field drawn by BIOS code (date, time).</summary>
        public bool NameIsCode { get; set; }

        /// <summary>Flag 0008h: not shown (century).</summary>
        public bool Invisible { get { return (Flags & 0x0008) != 0; } }
        /// <summary>Gigabyte, flag 0001h: shown only after Ctrl+F1 on the main menu (LayoutFormat.CtrlF1).</summary>
        public bool NeedsCtrlF1 { get; internal set; }
        /// <summary>MSI K7N2 Delta2: Shift+F2, Alt+F3 show the item when it is hidden and hide it when it is not (LayoutFormat.KeyToggles).</summary>
        public bool KeyToggles { get; internal set; }
        /// <summary>Hidden until Shift+F2, Alt+F3.</summary>
        public bool NeedsKeys { get { return KeyToggles && Invisible && Page != 0; } }
        /// <summary>POST hides the item at every start, whatever its flags say here (BootHiddenItems).</summary>
        public bool HiddenAtBoot { get; internal set; }
        /// <summary>POST would hide the item, but it was taken off that list.</summary>
        public bool KeptVisible { get; internal set; }
        /// <summary>Flag 0004h: shown, not selectable (CPU name, memory size, day of week).</summary>
        public bool ReadOnly { get { return (Flags & 0x0004) != 0 || Disabled; } }
        /// <summary>Greyed by its parent (a parent/child link: shown without brackets, not selectable), as the BIOS does it.</summary>
        public bool Disabled { get; set; }
        /// <summary>Flag 0010h: a blank line before the item (section break).</summary>
        public bool GapBefore { get { return (Flags & 0x0010) != 0; } }
        public bool IsEntry { get { return CmosIndex == 0xFD; } }
        public bool OpensPage { get { return IsEntry && Target != 0; } }
        public List<ScreenItem> Extension { get; internal set; }
        public bool ExtensionPicker { get; internal set; }
        public string ExtensionPath { get; internal set; } = "";
        public ExtensionLayout Layout { get; internal set; }
        public bool ExtensionTabbed { get; internal set; }
        /// <summary>Installed with the Award-style renderer: Award layout and keys, values kept on Esc.</summary>
        public bool ExtensionAward { get; internal set; }
        /// <summary>The installed renderer draws the bar when the page that opened it has it (SetupScreen.SelectionBar).</summary>
        public bool ExtensionBar { get; internal set; }
        public bool IsExtensionTab { get; internal set; }
        public bool Placeholder { get; internal set; }
        /// <summary>A label line of an extension page (a placeholder row with text), not the DUMMY of an empty page.</summary>
        public bool ExtensionLabelLine { get; internal set; }
        /// <summary>Extension setting defaults (Award's Load Optimized / Fail-Safe Defaults), when the page has them.</summary>
        public int? ExtensionOptimized { get; internal set; }
        public int? ExtensionFailSafe { get; internal set; }
        public bool ExtensionNumber { get; internal set; }
        public bool HexInput { get; internal set; }
        public string Number(int value) => value.ToString(HexInput ? "X2" : "D");
        public bool ExtensionGap { get; internal set; }
        public bool ExtensionSubItem { get; internal set; }
        public bool ExtensionCurrent { get; internal set; }
        /// <summary>Extension setting that depends on another one: greyed (shown, not editable) while the parent disables it.</summary>
        public ScreenItem ExtensionParent { get; internal set; }
        public string ExtensionParentPage { get; internal set; }
        public LinkKind ExtensionParentKind { get; internal set; }
        public int ExtensionParentValue { get; internal set; }
        public string ExtensionCurrentPlaceholder { get; internal set; }
        public string ExtensionLabel => (ExtensionSubItem ? "─ " : "") + Name;
        public IEnumerable<ScreenItem> Controls()
        {
            if (Placeholder) yield break;
            if (Extension == null) yield return this;
            else foreach (var child in Extension)
                foreach (var setting in child.Controls()) yield return setting;
        }
        public int Shift { get { int s = 0; while (s < 16 && ((Mask >> s) & 1) == 0) s++; return s; } }

        public override string ToString() { return string.Format("F000:{0:X4} {1}", Offset, Name); }
    }

    /// <summary>A line of a setup page: one item, or several code-drawn fields on one line (date, time).</summary>
    public sealed class ScreenLine
    {
        public string Label { get; set; }
        public List<ScreenItem> Items { get; } = new List<ScreenItem>();
        public bool Gap { get; set; }
        public ScreenItem Item { get { return Items[0]; } }
        public bool Selectable { get { return Items.Any(i => !i.ReadOnly); } }
    }

    /// <summary>
    /// The setup screens of an Award 6.00PG BIOS rebuilt from its item records, with a virtual CMOS that starts at
    /// the optimized defaults (record word +15h; fail-safe = +13h). Pages are sorted by the row key, ties in record
    /// order, as the setup engine does. Fields drawn by code (date, time, memory size) are approximated.
    /// </summary>
    public sealed class SetupScreen
    {
        private const int F = 0x10000;

        public List<ScreenItem> Items { get; } = new List<ScreenItem>();
        public int MainPage { get; private set; }
        internal byte[] Palette { get; private set; }

        /// <summary>The setup's own shades of the 16 colors (SetupPalette), null without them.</summary>
        internal byte[] Shades { get; private set; }

        // Keep the original UTF-8 bytes intact for export. The real-mode renderer
        // needs only a byte count per visible line, including any line terminator.
        internal static IEnumerable<int> HelpLengths(byte[] text)
        {
            for (int p=0,row=0;p<text.Length && row<16;row++)
            {
                int n=Math.Min(21,text.Length-p);
                int nl=Array.IndexOf(text,(byte)10,p,n);
                if (nl>=0) n=nl-p+1;
                else if (p+n<text.Length)
                {
                    if (text[p+n]==10 || text[p+n]==32) n++;
                    else
                        for (int k=n-1;k>0;k--) if (text[p+k]==32) { n=k+1; break; }
                }
                yield return n;
                p+=n;
            }
        }
        /// <summary>Top-level tabs of a tabbed setup (ASUS); empty for the classic blue main menu.</summary>
        public List<SetupTab> Tabs { get; private set; } = new List<SetupTab>();
        public bool Tabbed { get { return Tabs.Count > 0; } }
        /// <summary>The tabs were made from the classic main menu (ClassicTabs): the lines keep that setup's colours and rules.</summary>
        public bool ClassicTabs { get; private set; }
        /// <summary>A setup that came with tabs: grey ASUS colours, and extensions with tabs by default.</summary>
        public bool StockTabs { get { return Tabbed && !ClassicTabs; } }
        /// <summary>Frame, title, tab bar and key lines as on the ASUS boards; converted setups have that too.</summary>
        public bool StockLook { get { return StockTabs || ClassicTabs && Format.ClassicTabs.StockLook; } }
        /// <summary>The selected line has a bar across the page (the SelectionBar patch); otherwise the BIOS marks the value only.</summary>
        public bool SelectionBar { get { return Format.SelectionBar; } }
        /// <summary>The classic blue main menu page (entries only); never true on a tabbed setup.</summary>
        public bool IsMenu(int page) { return !Tabbed && page == MainPage; }
        /// <summary>Title line at the top of every screen.</summary>
        public string Header { get { return "Phoenix - AwardBIOS CMOS Setup Utility"; } }
        /// <summary>The tab a page belongs to (through the entries that open it), or null.</summary>
        public SetupTab TabOf(int page)
        {
            if (!Tabbed) return null;
            int root = PathTo(page)[0];
            return Tabs.FirstOrDefault(t => t.Page == root);
        }

        // Walk back to a live tab or the classic menu. A page may have
        // several openers, including hidden ones and links through cycles.
        internal List<int> PathTo(int page)
        {
            var pending = new Queue<int>();
            var child = new Dictionary<int, int> { [page] = page };
            pending.Enqueue(page);
            while (pending.Count > 0)
            {
                int p = pending.Dequeue();
                if (IsMenu(p) || Tabs.Any(t => t.Page == p))
                {
                    var path = new List<int> { p };
                    while (p != page) path.Add(p = child[p]);
                    return path;
                }
                foreach (var item in Items.Where(i => i.OpensPage && i.Target == p && i.Page != 0 && (ShowHidden || !i.Invisible && !i.NeedsCtrlF1)))
                {
                    if (child.ContainsKey(item.Page)) continue;
                    child.Add(item.Page, p);
                    pending.Enqueue(item.Page);
                }
            }
            return Tabbed || page == MainPage ? new List<int> { page } : new List<int> { MainPage, page };
        }
        public LayoutFormat Format { get; private set; }
        public Dictionary<int, string> Titles { get; } = new Dictionary<int, string>();
        public byte[] Cmos { get; } = new byte[0x100];
        private readonly Dictionary<int, int> virtualValues = new Dictionary<int, int>();
        /// <summary>Settings with an inline current value (record offset -> characters on screen).</summary>
        internal Dictionary<int,string> CurrentReadings { get; } = new Dictionary<int,string>();
        public Dictionary<int, int> InlineValues { get; private set; } = new Dictionary<int, int>();

        /// <summary>Parent/child links (stock and the tool's own); children are greyed by their parent's value.</summary>
        public List<ItemLink> Links { get; private set; } = new List<ItemLink>();

        /// <summary>page: the image's NF2PAGE.BIN data when it is not the open image (default: TweaksMenu.PageModuleSource).</summary>
        public static SetupScreen Load(byte[] sys, byte[] lang, byte[] ext = null, byte[] page = null)
        {
            var setup = AwardSetup.Parse(sys, lang);
            var st = TweaksMenu.Detect(sys, lang);
            var s = new SetupScreen { Format = setup.Format };
            s.InlineValues = LiveValues.InlineTargets(sys,s.CurrentReadings);
            s.MainPage = st.MainPage != 0 ? st.MainPage : setup.Items.Where(i => i.Page != 0 && i.SubPage != 0).GroupBy(i => i.Page).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            try { s.Tabs = SetupTabs.Detect(sys, lang, ext).Where(t => setup.Items.Any(i => i.Page == t.Page)).ToList(); } catch (Exception) { s.Tabs = new List<SetupTab>(); }
            s.ClassicTabs = s.Tabbed && s.Format.ClassicTabs != null;
            if (s.Tabbed) s.MainPage = s.Tabs[0].Page;
            s.Shades=SetupPalette.Read(ext);
            int palette=BiosInfo.SetupColorsAt(sys,ext);
            s.Palette=palette>=0 ? sys.Skip(palette).Take(8).ToArray() :
                s.StockTabs ? BiosInfo.TabbedSetupColors : BiosInfo.ClassicSetupColors;

            var boot = BootHiddenItems.Find(sys, ext);
            foreach (var it in setup.Items)
            {
                int p = F + it.Offset;
                var t = TweaksMenu.ReadItemTextAt(sys, lang, it.Offset);
                var si = new ScreenItem
                {
                    Offset = it.Offset,
                    NameWord = it.NameWord,
                    Name = t.NameIsCode ? t.Name : new string(t.Prefix.Select(c => (char)c).ToArray()) + t.Name, // with its "- " indent, as drawn
                    Help = t.Help,
                    UnreadableHelp = t.UnreadableHelp,
                    NameIsCode = t.NameIsCode,
                    Flags = it.Flags,
                    NeedsCtrlF1 = setup.Format.CtrlF1 && (it.Flags & 0x0001) != 0,
                    KeyToggles = setup.Format.KeyToggles.Contains(it.Offset),
                    HiddenAtBoot = boot != null && boot.Hidden.Contains(it.Offset),
                    KeptVisible = boot != null && boot.Visible.Contains(it.Offset),
                    HexInput = (it.Flags >> 8) == 7,
                    CmosIndex = it.CmosIndex,
                    Mask = it.CmosMask,
                    FailSafeMask = TweaksMenu.FailSafeMask(sys, it.Offset),
                    Min = it.Min,
                    Max = it.Max,
                    Page = it.Page,
                    Row = it.Row,
                    Target = it.SubPage,
                    FailSafe = sys[p + 0x13] | sys[p + 0x14] << 8,
                    Optimized = sys[p + 0x15] | sys[p + 0x16] << 8,
                };
                si.Options.AddRange(t.Options);
                si.Hidden.AddRange(t.Hidden);
                if (it.Offset == st.ExtensionOffset)
                    si.Extension = ReadExtension(sys, lang, F + st.ExtensionStub, si, page);
                s.Items.Add(si);
            }
            foreach (var it in s.Items.Where(i => i.OpensPage))
                if (!s.Titles.ContainsKey(it.Target) && !string.IsNullOrEmpty(it.Name)) s.Titles[it.Target] = it.Name;
            // the main menu behind the tabs keeps its entries, but no screen shows them
            if (s.ClassicTabs) s.Items.RemoveAll(i => i.Page == s.Format.ClassicTabs.MenuPage);
            try { s.Links = LiveValues.AllLinks(sys, ext); } catch (Exception) { s.Links = new List<ItemLink>(); }
            s.LoadDefaults(false);
            return s;
        }

        /// <summary>
        /// The rows an extension built from this set would show (same order as the builder's descriptors): used to show
        /// staged edits that are not built into the image yet. Replaces the launcher's rows.
        /// </summary>
        public static void ShowExtensionSet(ScreenItem launcher, TweakSet source, bool hostTabbed)
        {
            var set = TweakSet.FromXml(source.ToXml());
            bool tabbed = set.UsesTabs(hostTabbed);
            if (tabbed) set.PrepareTabs();
            var pages = new List<string> { "" };
            foreach (string declared in set.ExtensionPages.Concat(set.Settings.Select(x => x.ExtensionPage)).Where(x => x.Length > 0))
            {
                string path = "";
                foreach (string part in declared.Split('/'))
                {
                    path = path.Length == 0 ? part : path + "/" + part;
                    if (!pages.Contains(path)) pages.Add(path);
                }
            }
            var folders = new Dictionary<string, ScreenItem>();
            var rows = new Dictionary<TweakSetting, ScreenItem>();
            int index = 0;
            string tabBar = " ";
            launcher.Extension = new List<ScreenItem>();
            launcher.ExtensionAward = true;
            launcher.ExtensionBar = true;
            launcher.Layout = set.Layout;
            launcher.ExtensionTabbed = tabbed;
            folders[""] = launcher;
            foreach (var path in pages)
            {
                var into = folders[path].Extension;
                foreach (var x in set.Settings.Where(x => x.ExtensionPage == path))
                {
                    var def = x.Item;
                    var row = new ScreenItem { Name = def.Name, Help = def.Help, CmosIndex = def.CmosIndex, Mask = def.CmosMask,
                        Offset = -1 - index++, ExtensionPicker = true, ExtensionPath = folders[path].ExtensionPath,
                        ExtensionGap = x.BlankLineAbove == true, ExtensionSubItem = x.SubItem == true };
                    if (x.IsLabelLine)
                    {
                        row.Placeholder = true;
                        row.ExtensionLabelLine = true;
                        row.Flags = 4 | (x.Status == TweaksMenu.ItemStatus.Hidden ? 8 : 0);
                    }
                    else
                    {
                        row.Flags = (x.Status == TweaksMenu.ItemStatus.ShowOnly ? 4 : 0) | (x.Status == TweaksMenu.ItemStatus.Hidden ? 8 : 0);
                        row.ExtensionNumber = def.KeyInMax > 0;
                        row.HexInput = row.ExtensionNumber && def.KeyInHex;
                        row.Max = def.KeyInMax > 0 ? def.KeyInMax : def.Options.Count - 1;
                        if (def.KeyInMax == 0)
                        {
                            row.Options.AddRange(def.Options);
                            if (x.HiddenOptions != null && x.HiddenOptions.Any(h => h))
                                for (int k = 0; k <= row.Max; k++) row.Hidden.Add(k < x.HiddenOptions.Count && x.HiddenOptions[k]);
                        }
                        if (x.Optimized.HasValue || x.FailSafe.HasValue)
                        {
                            row.ExtensionOptimized = x.Optimized ?? 0;
                            row.ExtensionFailSafe = x.FailSafe ?? 0;
                        }
                        var live = x.ExtensionCurrent ? LiveValues.ExtensionField(x) : null;
                        if (live != null)
                        {
                            byte[] map;
                            int format = LiveValues.CurrentFormat(x, live, out map);
                            int width = format >= 64 ? format & 31 : live.Mask.ToString(format == 16 ? "X" : "D").Length;
                            row.ExtensionCurrent = true;
                            row.ExtensionCurrentPlaceholder = LiveValues.Placeholder(format, Math.Max(1, Math.Min(18, width)));
                        }
                        rows[x] = row;
                    }
                    into.Add(row);
                }
                string prefix = path == "" ? "" : path + "/";
                var children = pages.Where(c => c.Length > prefix.Length && c.StartsWith(prefix, StringComparison.Ordinal) && c.IndexOf('/', prefix.Length) < 0).ToList();
                if (into.Count == 0 && children.Count == 0)
                    into.Add(new ScreenItem { Name = TweaksMenu.PlaceholderLabel, Placeholder = true, Flags = 4, Offset = -1 - index++,
                        ExtensionPicker = true, ExtensionPath = folders[path].ExtensionPath });
                foreach (var child in children)
                {
                    var link = new ScreenItem { Name = child.Substring(prefix.Length), Offset = -1 - index++, ExtensionPicker = true,
                        ExtensionPath = child, Extension = new List<ScreenItem>(), IsExtensionTab = tabbed && path == "" };
                    if (link.IsExtensionTab)
                    {
                        link.CmosIndex = tabBar.Length;   // the tab's column on the tab bar, as the builder stores it
                        tabBar += " " + link.Name + "  ";
                    }
                    folders[child] = link;
                    into.Add(link);
                }
            }
            foreach (var kv in rows)
            {
                var x = kv.Key;
                if (string.IsNullOrEmpty(x.DependsOn)) continue;
                var parent = rows.Keys.FirstOrDefault(o => o != x && o.ExtensionPage == (x.DependsOnPage ?? "") && o.Item.Name == x.DependsOn);
                if (parent == null) continue;
                kv.Value.ExtensionParent = rows[parent];
                kv.Value.ExtensionParentPage = parent.ExtensionPage;
                kv.Value.ExtensionParentKind = x.DependsKind;
                kv.Value.ExtensionParentValue = x.DependsValue;
            }
        }

        /// <summary>Layout word bit: the page uses the Award-style renderer (fixed strings after the descriptors).</summary>
        internal const int ExtensionAwardStyle = 0x10;
        /// <summary>Texts the Award-style renderer prints, after the 80-character title row (offsets 80, 89, 102, 122, 131, 153, 167).</summary>
        internal const string ExtensionStrings = "Item Help" + "Menu Level   " + "\u0018\u0019:Move ENTER:Accept" + "ESC:Abort" +
            "Key in a DEC number : " + "Min= 0   Max= " + "ENTER:Accept  ESC:Abort";

        internal const string ExtensionKeys1 = "  Up/Down:Move    Enter:Select    +/- or PgUp/PgDn:Change    Esc:Back";
        internal const string ExtensionKeys2 = "  F5:Previous Values    F6:Fail-Safe Defaults    F7:Optimized Defaults";
        internal const string ExtensionKeys3 = "  F10:Save & Exit";
        internal const string ExtensionTabKeys = "    Left/Right:Switch Tab";
        internal static string ExtensionFooter(bool tabs) => ExtensionKeys1.PadRight(80) +
            ExtensionKeys2.PadRight(80) + (ExtensionKeys3 + (tabs ? ExtensionTabKeys : "")).PadRight(80);

        // The Enter callback loads SI with the language-relative descriptor table.
        // Keep these controls separate from editable F000 records.
        internal static List<ScreenItem> ReadExtension(byte[] sys, byte[] lang, int stub, ScreenItem launcher, byte[] pageModule)
        {
            if (lang == null || stub + 39 > sys.Length || sys[stub+25] != 0xbe) return null;
            lang = TweaksMenu.ExtensionBytes(sys, lang, stub, pageModule);
            if (lang == null) return null;
            int table = BitConverter.ToUInt16(sys, stub+26);
            if (table < 4000 || table+2 > lang.Length) return null;
            // Earlier installed screens use Enter to stage and have no picker.
            launcher.ExtensionPicker = new string(Enumerable.Range(0,80)
                .Select(i => (char)lang[table-160+2*i]).ToArray()).Contains("F5 Stage");
            int n = BitConverter.ToUInt16(lang, table);
            if (n>0 && n<=255 && table+6+16*n<=lang.Length && BitConverter.ToUInt16(lang,table+2)==0x584e)
            {
                var root = new List<ScreenItem>();
                int layout=BitConverter.ToUInt16(lang,table+4);
                bool award=(layout&ExtensionAwardStyle)!=0;
                layout&=~ExtensionAwardStyle;
                if (layout!=0 && layout!=1 && layout!=5 && layout!=6) return null;
                int strings=table+6+16*n;
                if (award && strings+80+ExtensionStrings.Length>lang.Length) return null;
                launcher.ExtensionAward=award;
                launcher.ExtensionBar=award && ExtensionRenderer.HasBar(lang, strings);
                launcher.Layout=(ExtensionLayout)(layout&3);
                launcher.ExtensionTabbed=(layout&4)!=0;
                var parents = new Dictionary<int,ScreenItem>();
                var settings = new Dictionary<int,ScreenItem>();
                var defaults = TweaksMenu.ReadExtensionDefaults(sys, launcher.Offset);
                for (int i=0; i<n; i++)
                {
                    int p=table+6+i*16, label=BitConverter.ToUInt16(lang,p+8);
                    int parent=BitConverter.ToUInt16(lang,p+10), text=BitConverter.ToUInt16(lang,p+4);
                    bool numeric=(lang[p+7]&8)!=0 && lang[p+1]!=0;
                    if (label+41>lang.Length || (!numeric && text+30*(lang[p+3]+1)>lang.Length)) return null;
                    string name;
                    if (parent==0 && launcher.ExtensionTabbed)
                    {
                        int column=lang[p],length=lang[p+2];
                        if (column<1 || length<3 || length>43 || column+length>79) return null;
                        name=new string(Enumerable.Range(column+1,length-2)
                            .Select(col=>(char)lang[award ? strings+col : table-4000+2*col]).ToArray());
                    }
                    else name=System.Text.Encoding.ASCII.GetString(lang,label,41).TrimEnd();
                    var row = new ScreenItem { Name=name,
                        CmosIndex=lang[p], Mask=lang[p+1], Max=lang[p+3], Offset=-1-i, ExtensionPicker=true };
                    if (parent==0)
                    {
                        row.IsExtensionTab=launcher.ExtensionTabbed;
                        if (row.IsExtensionTab && (row.Mask!=0 || (lang[p+7]&4)!=0)) return null;
                        root.Add(row);
                    }
                    else
                    {
                        if (!parents.TryGetValue(parent,out var link)) return null;
                        row.ExtensionPath=link.ExtensionPath;
                        link.Extension.Add(row);
                    }
                    if ((lang[p+7]&4)!=0 && row.Mask==0)
                    {
                        row.Placeholder=true;
                        row.Flags=4 | ((lang[p+2]&0x10)!=0 ? 8 : 0);
                        row.ExtensionGap=(lang[p+7]&32)!=0;
                        row.ExtensionSubItem=(lang[p+7]&64)!=0;
                        if ((lang[p+7]&16)!=0 && label>=2)
                        {
                            int len=BitConverter.ToUInt16(lang,label-2);
                            if (len<=label-2) row.Help=System.Text.Encoding.UTF8.GetString(lang,label-2-len,len);
                        }
                    }
                    else if (row.Mask==0)
                    {
                        row.ExtensionPath=(row.ExtensionPath.Length==0 ? "" : row.ExtensionPath+"/")+row.Name;
                        row.Extension=new List<ScreenItem>();
                        parents.Add(p,row);
                    }
                    else
                    {
                        // 40h-79h, or the upper CMOS bank (80h-EFh) when the tool enabled it
                        if (row.CmosIndex<0x40 || (row.CmosIndex>0x79 && row.CmosIndex<0x80) || row.CmosIndex>0xEF) return null;
                        // +2 bits above the shift: 08h show-only, 10h hidden, 20h visible-option list
                        row.Flags=((lang[p+2]&8)!=0 ? 4 : 0) | ((lang[p+2]&0x10)!=0 ? 8 : 0);
                        row.ExtensionNumber=(lang[p+7]&8)!=0;
                        row.HexInput=row.ExtensionNumber && (lang[p+2]&64)!=0;
                        row.ExtensionGap=(lang[p+7]&32)!=0;
                        row.ExtensionSubItem=(lang[p+7]&64)!=0;
                        row.ExtensionCurrent=(lang[p+7]&128)!=0;
                        settings[p]=row;
                        foreach (var d in defaults)
                            if (d.Cmos==row.CmosIndex && (d.Mask&row.Mask)==row.Mask)
                            {
                                int sh=lang[p+2]&7;
                                row.ExtensionOptimized=(d.Optimized&row.Mask)>>sh;
                                row.ExtensionFailSafe=(d.FailSafe&row.Mask)>>sh;
                            }
                        if (row.ExtensionCurrent)
                        {
                            if (label+49>lang.Length) return null;
                            int format=lang[label+48],mask=BitConverter.ToUInt16(lang,label+45);
                            int width=format>=64 ? format&31 : mask.ToString(format==16 ? "X" : "D").Length;
                            if (width<1 || width>18) return null;
                            row.ExtensionCurrentPlaceholder=LiveValues.Placeholder(format,width);
                        }
                        if ((lang[p+7]&16)!=0)
                        {
                            if (label<2) return null;
                            int len=BitConverter.ToUInt16(lang,label-2);
                            if (len>label-2) return null;
                            row.Help=System.Text.Encoding.UTF8.GetString(lang,label-2-len,len);
                        }
                        if (numeric) continue;
                        for (int k=0;k<=row.Max;k++)
                            row.Options.Add(System.Text.Encoding.ASCII.GetString(lang,text+30*k,30).TrimEnd());
                        if ((lang[p+2]&0x20)!=0)
                        {
                            int list=text+30*(row.Max+2);
                            if (list>=lang.Length || list+1+lang[list]>lang.Length) return null;
                            var shown=new HashSet<int>(Enumerable.Range(0,lang[list]).Select(k=>(int)lang[list+1+k]));
                            for (int k=0;k<=row.Max;k++) row.Hidden.Add(!shown.Contains(k));
                        }
                    }
                }
                if (root.Count==0 || parents.Values.Any(x=>x.Extension.Count==0)) return null;
                // a placeholder row is the DUMMY of an empty page only when it is alone with that label
                foreach (var page in new[]{root}.Concat(parents.Values.Select(x=>x.Extension)))
                    foreach (var row in page.Where(x=>x.Placeholder))
                        row.ExtensionLabelLine=!(page.Count==1 && row.Name==TweaksMenu.PlaceholderLabel);
                foreach (var kv in settings)
                {
                    int dep=BitConverter.ToUInt16(lang,kv.Key+SubItemGates.ExtensionParentAt);
                    if (dep==0 || !settings.TryGetValue(dep,out var parentRow) || parentRow==kv.Value) continue;
                    kv.Value.ExtensionParent=parentRow;
                    kv.Value.ExtensionParentPage=parentRow.ExtensionPath;
                    kv.Value.ExtensionParentKind=(LinkKind)(lang[kv.Key+SubItemGates.ExtensionKindAt]&3);
                    kv.Value.ExtensionParentValue=lang[kv.Key+SubItemGates.ExtensionValueAt];
                }
                return root;
            }
            if (n < 1 || n > 22 || table+2+8*n > lang.Length) return null;
            var result = new List<ScreenItem>();
            for (int i=0; i<n; i++)
            {
                int p = table+2+8*i;
                int text = BitConverter.ToUInt16(lang,p+4);
                var row = new ScreenItem { Name = new string(Enumerable.Range(0,41)
                    .Select(j => (char)lang[table-4000+160*(i+1)+6+j*2]).ToArray()).TrimEnd(),
                    CmosIndex = lang[p], Mask = lang[p+1], Max = lang[p+3], Offset=-1-i };
                if (text+(row.Max+1)*30 > lang.Length || row.CmosIndex > 127 || row.Mask == 0) return null;
                for (int k=0; k<=row.Max; k++)
                    row.Options.Add(System.Text.Encoding.ASCII.GetString(lang,text+k*30,30).TrimEnd());
                result.Add(row);
            }
            return result;
        }

        /// <summary>Editor view: Lines also lists items with the hidden flag (0008h), drawn grey.</summary>
        public bool ShowHidden { get; set; }

        /// <summary>Lines of a page in screen order.</summary>
        public List<ScreenLine> Lines(int page)
        {
            var lines = new List<ScreenLine>();
            ScreenLine field = null;
            foreach (var it in Items.Where(i => i.Page == page && (ShowHidden || !i.Invisible && !i.NeedsCtrlF1)).OrderBy(i => i.Row))
            {
                if (it.NameIsCode || string.IsNullOrEmpty(it.Name))
                {
                    // code-drawn fields: date (07h-09h, 32h, FAh-FBh) and time (00h-05h) go on one line each
                    string label = IsDate(it.CmosIndex) ? "Date (mm:dd:yy)" : IsTime(it.CmosIndex) ? "Time (hh:mm:ss)" : "";
                    if (field != null && field.Label == label) { field.Items.Add(it); continue; }
                    field = new ScreenLine { Label = label, Gap = it.GapBefore };
                    field.Items.Add(it);
                    lines.Add(field);
                    continue;
                }
                field = null;
                var line = new ScreenLine { Label = it.Name, Gap = it.GapBefore };
                line.Items.Add(it);
                lines.Add(line);
            }
            return lines;
        }

        private static bool IsDate(int i) { return i == 0x06 || i == 0x07 || i == 0x08 || i == 0x09 || i == 0x32 || i == 0xFA || i == 0xFB; }
        private static bool IsTime(int i) { return i == 0x00 || i == 0x02 || i == 0x04; }

        public string Title(int page)
        {
            string t;
            var tab = Tabs.FirstOrDefault(x => x.Page == page);
            if (tab != null) return tab.Label;
            if (IsMenu(page)) return Header;
            if (page == 0) return "Hidden items (on no page)";
            return Titles.TryGetValue(page, out t) ? t : "Page " + page;
        }

        /// <summary>Pages that some entry opens or that hold items, with their titles.</summary>
        public List<KeyValuePair<int, string>> Pages()
        {
            var list = Items.Where(i => i.Page != 0).Select(i => i.Page).Distinct().OrderBy(p => p)
                .Select(p => new KeyValuePair<int, string>(p, IsMenu(p) ? "Main menu" : Title(p))).ToList();
            if (Items.Any(i => i.Page == 0)) list.Add(new KeyValuePair<int, string>(0, Title(0)));
            return list;
        }

        public void LoadDefaults(bool failSafe)
        {
            foreach (var it in Items)
            {
                if (it.IsEntry || it.Mask == 0) continue;
                int m = failSafe ? it.FailSafeMask : it.Mask;
                int sh = 0;
                while (sh < 16 && ((m >> sh) & 1) == 0) sh++;
                int v = ((failSafe ? it.FailSafe : it.Optimized) & m) >> sh;
                StoreValue(it, Clamp(it, v));
            }
            // Extension settings: the defaults records in front of the launcher (as Award loads them).
            var todo = new Stack<ScreenItem>(Items.Where(i => i.Extension != null));
            while (todo.Count > 0)
                foreach (var row in todo.Pop().Extension)
                {
                    if (row.Extension != null) { todo.Push(row); continue; }
                    int? d = failSafe ? row.ExtensionFailSafe : row.ExtensionOptimized;
                    if (row.Mask != 0 && !row.Placeholder && d.HasValue) StoreValue(row, d.Value);
                }
            UpdateLinks();
        }

        private static bool HasNext(int index) { return index + 1 < (index < 0x80 ? 0x80 : 0xF0); }

        private static int Clamp(ScreenItem it, int v)
        {
            return v < it.Min ? it.Min : v > it.Max ? it.Max : v;
        }

        public int Value(ScreenItem it)
        {
            if (!UpperCmos.IsReal(it.CmosIndex))
            {
                int v;
                return virtualValues.TryGetValue(it.Offset, out v) ? v : it.Min;
            }
            int raw = Cmos[it.CmosIndex] | (HasNext(it.CmosIndex) ? Cmos[it.CmosIndex + 1] << 8 : 0);
            return (raw & it.Mask) >> it.Shift;
        }

        public void SetValue(ScreenItem it, int v)
        {
            StoreValue(it, v);
            UpdateLinks();
        }

        private void StoreValue(ScreenItem it, int v)
        {
            if (!UpperCmos.IsReal(it.CmosIndex))
            {
                virtualValues[it.Offset] = v;
                return;
            }
            int raw = Cmos[it.CmosIndex] | (HasNext(it.CmosIndex) ? Cmos[it.CmosIndex + 1] << 8 : 0);
            raw = (raw & ~it.Mask) | ((v << it.Shift) & it.Mask);
            Cmos[it.CmosIndex] = (byte)raw;
            if (HasNext(it.CmosIndex) && (it.Mask >> 8) != 0) Cmos[it.CmosIndex + 1] = (byte)(raw >> 8);
        }

        /// <summary>Greys the children of every link by its parent's value (the setup engine does it when the parent is drawn or changed).</summary>
        public void UpdateLinks()
        {
            if (Links.Count == 0) return;
            var byOffset = new Dictionary<int, ScreenItem>();
            foreach (var i in Items) if (!byOffset.ContainsKey(i.Offset)) byOffset[i.Offset] = i;
            foreach (var k in Links) foreach (int c in k.Children) { ScreenItem ci; if (byOffset.TryGetValue(c, out ci)) ci.Disabled = false; }
            foreach (var k in Links)
            {
                ScreenItem pi;
                // a show-only or code-drawn parent (Current Frequency) gets its value at run time: not known here
                if (!byOffset.TryGetValue(k.Parent, out pi) || pi.Mask == 0 || (pi.Flags & 0x0004) != 0 || pi.NameIsCode || pi.Invisible) continue;
                if (k.ChildrenEnabled(Value(pi))) continue;
                foreach (int c in k.Children) { ScreenItem ci; if (byOffset.TryGetValue(c, out ci)) ci.Disabled = true; }
            }
        }

        /// <summary>"greyed unless 'Memory Timings' (F000:1459) is 'Manual'" and the like.</summary>
        public string LinkText(ItemLink k)
        {
            var pi = Items.FirstOrDefault(i => i.Offset == k.Parent);
            string name = pi != null ? (pi.Name ?? "").Trim().TrimStart('\u00C4', '-', ' ') : "?";
            return RuleText(k, pi, name) + string.Format(" (F000:{0:X4}{1})", k.Parent, k.Stock ? ", BIOS code" : "");
        }

        /// <summary>The rule of a link alone, without the parent's record: "greyed when 'Memory Timings' is 'Auto'".</summary>
        public string RuleText(ItemLink k)
        {
            var pi = Items.FirstOrDefault(i => i.Offset == k.Parent);
            return RuleText(k, pi, pi != null ? (pi.Name ?? "").Trim().TrimStart('\u00C4', '-', ' ') : "?");
        }

        private static string RuleText(ItemLink k, ScreenItem parent, string name) { return RuleText(k.Kind, name, OptionText(parent, k.Value)); }

        /// <summary>When a child is greyed, by its parent's label and value (as shown).</summary>
        public static string RuleText(LinkKind kind, string name, string value)
        {
            string rule;
            switch (kind)
            {
                case LinkKind.EnableWhenEqual: rule = "editable only when '{0}' is {1}"; break;
                case LinkKind.DisableWhenEqual: rule = "greyed when '{0}' is {1}"; break;
                case LinkKind.DisableWhenBelow: rule = "greyed when '{0}' is below {1}"; break;
                default: rule = "greyed when '{0}' is above {1}"; break;
            }
            return string.Format(rule, name, value);
        }

        /// <summary>An item's value as its option text in quotes, or the number.</summary>
        public static string OptionText(ScreenItem it, int v)
        {
            if (it != null && it.Options.Count > 0 && v >= it.Min && v - it.Min < it.Options.Count) return "'" + it.Options[v - it.Min].Trim() + "'";
            return v.ToString();
        }

        /// <summary>The links that make this item a child.</summary>
        public List<ItemLink> ParentLinks(ScreenItem it) { return Links.Where(k => k.Children.Contains(it.Offset)).ToList(); }

        /// <summary>Values the item can take, in order (hidden options skipped).</summary>
        public List<int> Choices(ScreenItem it)
        {
            var list = new List<int>();
            if (it.Options.Count > 0)
            {
                for (int i = 0; i < it.Options.Count; i++)
                    if (!it.Hidden[i]) list.Add(it.Min + i);
            }
            else if (it.Max - it.Min <= 4096)
            {
                for (int v = it.Min; v <= it.Max; v++) list.Add(v);
            }
            return list;
        }

        /// <summary>Next or previous allowed value (+/-, PgUp/PgDn), wrapping around.</summary>
        public void Step(ScreenItem it, int dir)
        {
            var c = Choices(it);
            if (c.Count == 0) return;
            int k = c.IndexOf(Value(it));
            k = k < 0 ? 0 : (k + dir + c.Count) % c.Count;
            SetValue(it, c[k]);
        }

        public string ValueText(ScreenItem it)
        {
            if (it.IsEntry) return !IsMenu(it.Page) && (it.OpensPage || it.Extension != null) ? "Press Enter" : "";
            int v = Value(it);
            if (it.Options.Count > 0)
            {
                int k = v - it.Min;
                return k >= 0 && k < it.Options.Count ? it.Options[k] : string.Format("({0})", v);
            }
            return it.Number(v);
        }

        /// <summary>The value field of a line, as text between brackets.</summary>
        public string LineValue(ScreenLine line)
        {
            if (line.Items.Count == 1) return ValueText(line.Item);
            bool time = line.Label.StartsWith("Time");
            var parts = line.Items.Where(i => !i.IsEntry).OrderBy(i => i.CmosIndex == 0xFA ? 0 : 1).Select(i => time ? Value(i).ToString("00") : ValueText(i)).ToList();
            return string.Join(time ? " : " : " ", parts);
        }
    }
}
