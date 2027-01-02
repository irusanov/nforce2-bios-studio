using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// A readable list of what differs between two BIOS images of the same board: the original (or an earlier release) and the
    /// edited one. Setup is compared setting by setting: they are paired by their CMOS bits and names, so renamed and moved ones are
    /// told apart from new ones. Then come the patches of this app, the BPL, the ROMSIP tables and the modules. Code changes that
    /// nothing here knows are not found. Neither image is changed.
    /// </summary>
    public sealed class Changelog
    {
        private const char Bold = '\u0001', Italic = '\u0002';   // switched on and off by the same mark; the writers replace them

        private sealed class Setting
        {
            public string Name, Page, Group, Help = "", Default;
            public List<string> Options = new List<string>();      // the ones Setup offers
            public List<string> AllOptions = new List<string>();
            public string Range = "";                              // what a setting without options takes
            /// <summary>First CMOS bit and a mask of the bits from there; null when no CMOS bits belong to it.</summary>
            public int Index = -1, Mask;
            public bool Shown;
        }

        /// <summary>One image as the comparison needs it.</summary>
        private sealed class Side
        {
            public BiosImage Bios;
            public List<Setting> Settings = new List<Setting>();
            public Dictionary<string, string> Info = new Dictionary<string, string>();
            public byte[] Main, Palette, Shades;
            public bool Tabs, Bar, Upper, CommandRate, PostFrequency, CurrentValues, IsaLoader, IsaAll;
            public MultiplierSmi.Info Multiplier;
            public ClkCtl.Info Clock;
            public string Text(string key) { string v; return Info.TryGetValue(key, out v) ? v : ""; }
        }

        private sealed class Line { public int Level; public string Text; }   // 0 = text, 1-3 = heading, 4 = list entry, 5 = subheading in a list

        private readonly List<Line> lines = new List<Line>();
        private bool any;

        /// <summary>Nothing was found that differs. The files can still differ in parts this comparison doesn't know.</summary>
        public bool Empty { get { return !any; } }

        private Changelog() { }

        // ------------------------------------------------------------------ what the app asks before comparing

        /// <summary>The file name the board maker gave the BIOS, which stays in the image (Award: the name of the system module), or null.</summary>
        public static string OriginalName(BiosImage bios)
        {
            var award = bios as AwardBios;
            var m = award == null || award.SystemModule == null ? null : Regex.Match(award.SystemModule.Name ?? "", @"^[\w\-. ]*\.(BIN|ROM|AWD)", RegexOptions.IgnoreCase);
            return m != null && m.Success ? m.Value : null;
        }

        /// <summary>Why the two images can't be compared, or null.</summary>
        public static string Problem(BiosImage original, BiosImage edited)
        {
            if (original.Vendor != edited.Vendor) return "One file is an Award BIOS and the other an AMI BIOS.";
            var award = edited as AwardBios;
            if (award != null && (award.SystemModule == null || ((AwardBios)original).SystemModule == null)) return "The system BIOS module could not be read.";
            return null;
        }

        /// <summary>The images are probably for different boards (by the board code in the BIOS ID, or by size).</summary>
        public static bool OtherBoard(BiosImage original, BiosImage edited)
        {
            if (original.OriginalImage != null && edited.OriginalImage != null && original.OriginalImage.Length != edited.OriginalImage.Length) return true;
            string a = BoardCode(original), b = BoardCode(edited);
            return a != null && b != null && !Same(a, b);
        }

        // 12/28/2026-nVidia-nForce-6A61BA1DC-X4: the part number without the release at the end
        private static string BoardCode(BiosImage bios)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return null;
            var id = BiosInfo.Read(award.SystemModule.GetData(), Data(award, 0x407F)).FirstOrDefault(f => f.Key == "id");
            var parts = id == null || id.Value == null ? new string[0] : id.Value.Split('-');
            return parts.Length >= 5 ? string.Join("-", parts.Skip(3).Take(parts.Length - 4)).Trim() : null;
        }

        // ------------------------------------------------------------------ reading an image

        private static Side Read(BiosImage bios)
        {
            var side = new Side { Bios = bios };
            var ami = bios as AmiBios;
            if (ami != null) ReadAmi(side, ami);
            else ReadAward(side, (AwardBios)bios);
            return side;
        }

        private static byte[] Data(AwardBios bios, int type)
        {
            return Data(bios.Modules.FirstOrDefault(m => m.TypeId == type));
        }

        private static byte[] Data(BiosModule module)
        {
            if (module == null) return null;
            try { return module.GetData(); }
            catch (Exception) { return null; }   // a damaged module is as good as none here
        }

        private static T Try<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception) { return default(T); }
        }

        private static void ReadAward(Side side, AwardBios bios)
        {
            // The setup model reads these for the image the app has open. They belong to that image again afterwards.
            var format = LayoutFormat.Current;
            var upper = UpperCmos.Current;
            var bootUse = UpperCmos.BootUse;
            var page = TweaksMenu.PageModuleSource;
            var held = AwardSetup.HeldBits;
            int selected = TweaksMenu.SelectedPage;
            try
            {
                byte[] sys = bios.SystemModule.GetData(), ext = Data(bios, 0x407F);
                byte[] lang = Data(bios.Modules.FirstOrDefault(m => m.TypeId == 0x4029) ??
                                   bios.Modules.FirstOrDefault(m => m.Name.EndsWith("_CODE.BIN", StringComparison.OrdinalIgnoreCase)));
                byte[] pages = TweaksMenu.PageModuleOf(bios);
                AwardSetup.HeldBits = null;
                TweaksMenu.SelectedPage = 0;
                TweaksMenu.PageModuleSource = () => pages;
                LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
                UpperCmos.Current = null;
                UpperCmos.BootUse = UpperCmos.FindUse(bios);
                UpperCmos.Current = Try(() => AwardSetup.Parse(sys, null).Upper);

                side.Main = sys;
                foreach (var f in BiosInfo.Read(sys, ext)) side.Info[f.Key] = (f.Value ?? "").Trim();
                var screen = SetupScreen.Load(sys, lang, ext, pages);
                AddSettings(side, screen);
                side.Palette = screen.Palette;
                side.Shades = screen.Shades;
                side.Tabs = screen.Tabbed;
                side.Bar = screen.SelectionBar;
                side.Upper = UpperCmos.Current != null && UpperCmos.Current.Applied;
                side.CommandRate = Try(() => bios.CommandRateHookInfo.State == CommandRateHook.HookState.Applied);
                var isa = Core.IsaLoader.Detect(sys);
                side.IsaLoader = isa.Applied;
                side.IsaAll = isa.RunsAll && !isa.Applied;
                side.PostFrequency = PostFrequency.Detect(sys) == Core.PostFrequency.State.Applied;
                side.Multiplier = Try(() => MultiplierSmi.Detect(Data(bios, MultiplierSmi.SmmModuleId), Data(bios, MultiplierSmi.AcpiModuleId),
                    bios.RomsipOffset >= 0 || bios.McpRomsipOffset >= 0));
                side.Clock = Try(() => ClkCtl.Detect(sys));
            }
            finally
            {
                LayoutFormat.Current = format;
                UpperCmos.Current = upper;
                UpperCmos.BootUse = bootUse;
                TweaksMenu.PageModuleSource = page;
                AwardSetup.HeldBits = held;
                TweaksMenu.SelectedPage = selected;
            }
        }

        private static void AddSettings(Side side, SetupScreen screen)
        {
            // pages a user can get to
            var reached = new HashSet<int>(screen.Tabs.Select(t => t.Page)) { screen.MainPage };
            for (bool more = true; more;)
            {
                more = false;
                foreach (var i in screen.Items)
                    if (i.OpensPage && !i.Invisible && !i.NeedsCtrlF1 && !i.HiddenAtBoot && reached.Contains(i.Page) && reached.Add(i.Target)) more = true;
            }
            foreach (var i in screen.Items.OrderBy(x => x.Page).ThenBy(x => x.Row))
            {
                if (i.NameIsCode) continue;
                string name = Clean(i.Name);
                if (!name.Any(char.IsLetter)) continue;      // the lines of a drive list, drawn at run time
                bool shown = !i.Invisible && !i.NeedsCtrlF1 && !i.HiddenAtBoot && i.Page != 0 && reached.Contains(i.Page);
                if (i.Extension != null) { if (shown) AddExtension(side, i, name); }
                else if (!i.IsEntry && i.Mask != 0) side.Settings.Add(Read(i, name, Clean(screen.Title(i.Page)), null, shown));
            }
        }

        private static void AddExtension(Side side, ScreenItem opener, string page)
        {
            string group = null;
            foreach (var row in opener.Extension)
            {
                string name = Clean(row.Name);
                if (row.ExtensionLabelLine) { group = name == "" ? null : name; continue; }
                if (name == "" || row.Placeholder) continue;
                if (row.Extension != null) AddExtension(side, row, page + " > " + name);
                else if (row.Mask != 0) side.Settings.Add(Read(row, name, page, group, true));
            }
        }

        private static Setting Read(ScreenItem item, string name, string page, string group, bool shown)
        {
            var s = new Setting { Name = name, Page = page, Group = group, Help = (item.Help ?? "").Trim(), Shown = shown, Index = item.CmosIndex, Mask = item.Mask };
            for (int k = 0; k < item.Options.Count; k++)
            {
                string option = Clean(item.Options[k]);
                s.AllOptions.Add(option);
                if (k >= item.Hidden.Count || !item.Hidden[k]) s.Options.Add(option);
            }
            int value = item.ExtensionOptimized ?? (item.Optimized & item.Mask) >> item.Shift;
            value = Math.Max(item.Min, Math.Min(item.Max, value));
            if (item.Options.Count == 0)
            {
                bool hex = item.HexInput || item.ExtensionNumber;
                s.Range = item.Max > item.Min ? string.Format(hex ? "a hex value from {0:X2} to {1:X2}" : "a number from {0} to {1}", item.Min, item.Max) : "";
                s.Default = value.ToString(hex ? "X2" : "D");
            }
            else s.Default = value - item.Min < s.AllOptions.Count ? s.AllOptions[value - item.Min] : null;
            return s;
        }

        private static void ReadAmi(Side side, AmiBios bios)
        {
            byte[] slab = Data(bios.Modules.FirstOrDefault(m => m.PartId == 0x1B));
            side.Main = slab;
            side.Multiplier = Try(() => MultiplierSmi.DetectAmi(slab, bios.RomsipTablesOffset >= 0));
            side.Clock = Try(() => ClkCtl.Detect(slab));
            var setup = AmiSetup.Load(bios);
            side.CurrentValues = setup.Items.Any(setup.ShowsCurrent);
            foreach (var page in setup.Pages)
                foreach (var line in page.Lines)
                    if (line.Item != null) Add(side, setup, line.Item, page.Title, !line.Hidden && !line.Item.Hidden);
            foreach (var item in setup.Items.Where(i => i.Pages.Count == 0)) Add(side, setup, item, "", false);
        }

        private static void Add(Side side, AmiSetup setup, AmiSetupItem item, string page, bool shown)
        {
            string name = Clean(item.Name);
            if (name == "" || item.Fields.Count != 1) return;
            var s = new Setting { Name = name, Page = Clean(page), Help = (item.Help ?? "").Trim(), Shown = shown, Index = item.Fields[0].Key, Mask = item.Fields[0].Value };
            s.AllOptions = item.Options.Select(Clean).ToList();
            s.Options = s.AllOptions.Where(o => o != AmiSetup.HiddenOption).ToList();
            if (item.Kind == AmiItemKind.Number) s.Range = string.Format(item.Hex ? "a hex value from {0:X} to {1:X}" : "a number from {0} to {1}", item.Min, item.Max);
            if (item.OptimalDefault.HasValue) s.Default = Clean(item.ValueText(item.OptimalDefault.Value));
            side.Settings.Add(s);
        }

        /// <summary>A label without the drawing characters, sub-item dashes and trailing colons of the setup screen.</summary>
        private static string Clean(string text)
        {
            text = new string((text ?? "").Where(c => c >= ' ' && c < 127).ToArray()).Trim();
            text = Regex.Replace(text, @"^-+\s+(?=\S)", "");
            return Regex.Replace(text, @"\s*:$", "").Trim();
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // ------------------------------------------------------------------ pairing

        /// <summary>How much two option lists agree, 0 to 1. An option that was not offered may get another text.</summary>
        private static double Alike(Setting a, Setting b)
        {
            int n = Math.Min(a.AllOptions.Count, b.AllOptions.Count);
            if (n == 0) return a.AllOptions.Count == b.AllOptions.Count && a.Range == b.Range ? 0.6 : 0;
            return Enumerable.Range(0, n).Count(k => Same(a.AllOptions[k], b.AllOptions[k])) / (double)n;
        }

        private static Dictionary<Setting, Setting> Pair(Side from, Side to)
        {
            var pairs = new Dictionary<Setting, Setting>();   // new -> old
            var free = new List<Setting>(from.Settings);
            bool ami = from.Bios.Vendor == BiosVendor.Ami;
            Func<Setting, Setting, bool> slot = (a, b) => a.Index == b.Index && (ami ? a.Mask == b.Mask : (a.Mask & b.Mask) != 0);
            Action<Func<Setting, Setting, bool>> pass = fits =>
            {
                foreach (var b in to.Settings.Where(x => !pairs.ContainsKey(x)).OrderByDescending(x => x.Shown))
                {
                    var a = free.Where(x => fits(x, b)).OrderByDescending(x => x.Shown == b.Shown).ThenByDescending(x => Alike(x, b)).FirstOrDefault();
                    if (a == null) continue;
                    pairs[b] = a;
                    free.Remove(a);
                }
            };
            pass((a, b) => slot(a, b) && Same(a.Name, b.Name) && Same(a.Page, b.Page));
            pass((a, b) => slot(a, b) && Same(a.Name, b.Name));
            pass((a, b) => a.Index == b.Index && Same(a.Name, b.Name) && Same(a.Page, b.Page));       // a longer option list needs more bits
            pass((a, b) => Same(a.Name, b.Name) && a.Shown && b.Shown && Alike(a, b) >= 0.5);          // now on other CMOS bits
            pass((a, b) => Same(a.Name, b.Name) && Same(a.Page, b.Page) && a.Shown && b.Shown && a.Options.Count > 2 && a.Options.All(o => b.Options.Any(x => Same(x, o))));    // the same on a much longer list
            pass((a, b) => a.Index == b.Index && a.Mask == b.Mask && Alike(a, b) >= 0.5);             // renamed
            return pairs;
        }

        // Pages that only got another name: most of what was there is now on one page that didn't exist before.
        private static Dictionary<string, string> RenamedPages(Side from, Side to, Dictionary<Setting, Setting> pairs)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<Side, string, bool> has = (side, page) => side.Settings.Any(s => s.Shown && Same(s.Page, page));
            foreach (var g in pairs.Where(p => p.Key.Shown && p.Value.Shown).GroupBy(p => p.Value.Page, StringComparer.OrdinalIgnoreCase))
            {
                if (has(to, g.Key)) continue;
                var target = g.GroupBy(p => p.Key.Page, StringComparer.OrdinalIgnoreCase).OrderByDescending(t => t.Count()).First();
                if (!has(from, target.Key) && 2 * target.Count() > g.Count() && !result.Values.Any(v => Same(v, target.Key))) result[g.Key] = target.Key;
            }
            return result;
        }

        // ------------------------------------------------------------------ writing

        /// <summary>name and originalName are the file names for the heading.</summary>
        public static Changelog Compare(BiosImage original, BiosImage edited, string originalName, string name)
        {
            string problem = Problem(original, edited);
            if (problem != null) throw new InvalidOperationException(problem);
            var log = new Changelog();
            Side a = Read(original), b = Read(edited);
            log.Add(1, name);
            if (b.Text("message") != "") log.Add(0, Bold + b.Text("message") + Bold);
            var dated = new[] { a.Text("message"), a.Text("date") == "" ? "" : "dated " + a.Text("date") }.Where(x => x != "").ToList();
            log.Add(0, "Changes from " + originalName + (dated.Count > 0 ? " (" + string.Join(", ", dated) + ")" : "") + "." +
                (b.Text("date") != "" && b.Text("date") != a.Text("date") ? " New BIOS date: " + b.Text("date") + "." : ""));
            int start = log.lines.Count;
            log.WriteSettings(a, b);
            log.WriteOther(a, b);
            log.any = log.lines.Count > start;
            if (!log.any) log.Add(0, "No differences were found in Setup, the patches or the modules.");
            return log;
        }

        private void Add(int level, string text) { lines.Add(new Line { Level = level, Text = text }); }

        private void Section(string title, List<string> entries)
        {
            if (entries.Count == 0) return;
            Add(2, title);
            foreach (string e in entries) Add(4, e);
        }

        private static string B(string text) { return Bold + text + Bold; }

        private void WriteSettings(Side a, Side b)
        {
            var pairs = Pair(a, b);
            var pages = RenamedPages(a, b, pairs);

            var added = b.Settings.Where(s => s.Shown && !pairs.ContainsKey(s)).ToList();
            if (added.Count > 0)
            {
                Add(2, "New settings in Setup (" + added.Count + ")");
                foreach (var page in added.GroupBy(s => s.Page))
                {
                    Add(3, page.Key);
                    foreach (var group in page.GroupBy(s => s.Group ?? ""))
                    {
                        if (group.Key != "") Add(5, group.Key);
                        // settings with the same choices share a line
                        foreach (var same in group.GroupBy(s => Choices(s) + "\n" + s.Default))
                        {
                            var first = same.First();
                            string choices = Choices(first);
                            Add(4, string.Join(", ", same.Select(s => B(s.Name))) + (choices == "" ? "" : ": " + choices) +
                                (first.Default != null && first.Options.Count > 0 ? ". Default " + first.Default : ""));
                        }
                    }
                }
            }

            var changed = new List<KeyValuePair<string, string>>();
            var defaults = new List<string>();
            var shown = new List<string>();
            var gone = new List<string>();
            int help = 0;
            foreach (var now in b.Settings)
            {
                Setting old;
                if (!pairs.TryGetValue(now, out old)) continue;
                if (!now.Shown)
                {
                    if (old.Shown && !b.Settings.Any(x => x.Shown && Same(x.Name, old.Name))) gone.Add(old.Name + " (was on " + old.Page + ")");
                    continue;
                }
                if (!old.Shown) shown.Add(B(now.Name) + " (" + now.Page + ")");
                string page, oldPage = pages.TryGetValue(old.Page, out page) ? page : old.Page;
                bool renamed = !Same(old.Name, now.Name);
                var what = new List<string>();
                if (old.Shown && !Same(oldPage, now.Page)) what.Add("moved here from " + oldPage);
                string options = OptionChange(old, now);
                if (options != null) what.Add(options);
                if (old.Shown ? what.Count > 0 || renamed : options != null)
                    changed.Add(new KeyValuePair<string, string>(now.Page, B(now.Name) + (renamed ? " (was " + old.Name + ")" : "") + (what.Count > 0 ? ": " + string.Join("; ", what) : "")));
                if (old.Help != now.Help) help++;
                if (old.Default != null && now.Default != null && !Same(old.Default, now.Default) && !OnlyRelabelled(old, now))
                    defaults.Add(B(now.Name) + ": " + now.Default + " (was " + old.Default + ")");
            }
            // Setup can show one setting on two pages, and a replaced one is among the new settings.
            gone.AddRange(a.Settings.Where(s => s.Shown && !pairs.ContainsValue(s) &&
                !b.Settings.Any(x => x.Shown && (Same(x.Name, s.Name) || x.Index == s.Index && x.Mask == s.Mask && Alike(s, x) >= 0.5))).Select(s => s.Name + " (was on " + s.Page + ")"));

            if (pages.Count + changed.Count > 0)
            {
                Add(2, "Changed settings");
                foreach (var p in pages) Add(4, "Page " + p.Key + " is now " + B(p.Value));
                foreach (var page in changed.GroupBy(c => c.Key))
                {
                    Add(3, page.Key);
                    foreach (var c in page) Add(4, c.Value);
                }
            }
            if (help > 0) helpText = "Help text changed for " + help + " setting" + (help == 1 ? "" : "s");
            Section("Settings that were hidden and now show", shown);
            Section("New defaults (Load Optimized Defaults)", defaults);
            Section("No longer in Setup", gone);
        }

        private string helpText;

        // The same option under another text is not another default.
        private static bool OnlyRelabelled(Setting old, Setting now)
        {
            int k = old.AllOptions.IndexOf(old.Default);
            return k >= 0 && old.AllOptions.Count == now.AllOptions.Count && now.AllOptions.IndexOf(now.Default) == k &&
                !old.Options.Contains(now.Default) && old.Options.Contains(old.Default);
        }

        private static string OptionChange(Setting old, Setting now)
        {
            if (old.Range != now.Range) return "now takes " + Choices(now);
            var added = now.Options.Where(o => !old.Options.Any(x => Same(x, o))).ToList();
            var lost = old.Options.Where(o => !now.Options.Any(x => Same(x, o))).ToList();
            if (added.Count + lost.Count == 0) return null;
            if (lost.Count == 0) return "new choice" + (added.Count == 1 ? " " : "s ") + Shorten(added);
            var other = old.Options.Count == now.Options.Count ? Enumerable.Range(0, now.Options.Count).Where(k => !Same(old.Options[k], now.Options[k])).ToList() : null;
            if (other != null && other.Count <= 8 && added.Count == lost.Count && other.Count == added.Count)
                return string.Join(", ", other.Select(k => "\"" + old.Options[k] + "\" is now \"" + now.Options[k] + "\""));
            return "choices are now " + Shorten(now.Options);
        }

        private static string Choices(Setting s) { return s.Options.Count == 0 ? s.Range : Shorten(s.Options); }

        /// <summary>A list of options with number series as "1 to 15" and the middle of a long list left out.</summary>
        private static string Shorten(List<string> options)
        {
            var parts = new List<string>();
            for (int k = 0; k < options.Count;)
            {
                int end = k, first;
                if (Regex.IsMatch(options[k], @"^\d{1,3}$") && int.TryParse(options[k], out first))
                    while (end + 1 < options.Count && options[end + 1] == (first + end + 1 - k).ToString()) end++;
                if (end - k >= 2) parts.Add(options[k] + " to " + options[end]);
                else parts.AddRange(options.Skip(k).Take(end - k + 1));
                k = end + 1;
            }
            if (parts.Count <= 10) return string.Join(", ", parts);
            bool auto = Same(parts[0], "Auto");
            return (auto ? parts[0] + ", " + parts[1] : parts[0]) + " ... " + parts[parts.Count - 1] + " (" + options.Count + " choices)";
        }

        // ------------------------------------------------------------------ everything but Setup's settings

        private void WriteOther(Side a, Side b)
        {
            var list = new List<string>();
            string oldBpl = BplName(a.Bios.BplVersion), newBpl = BplName(b.Bios.BplVersion);
            if (oldBpl != newBpl) list.Add("Memory initialization code (BPL): " + newBpl + " (was " + oldBpl + ")");
            else if (!Equal(Try(() => a.Bios.ExportBpl()), Try(() => b.Bios.ExportBpl()))) list.Add("Memory initialization code (BPL): same version (" + newBpl + "), changed contents");
            Tables(list, "Chipset timing tables (ROMSIP)", Try(() => a.Bios.GetRomsipTables()), Try(() => b.Bios.GetRomsipTables()));
            if (a.Bios.ExtraRomsipCount > 0 && b.Bios.ExtraRomsipCount > 0)
                Tables(list, "Startup ROMSIP tables in the boot area", Try(() => a.Bios.GetExtraRomsipTables()), Try(() => b.Bios.GetExtraRomsipTables()));

            bool hadMultiplier = Installed(a.Multiplier), hasMultiplier = Installed(b.Multiplier);
            if (hasMultiplier && !hadMultiplier) list.Add("The CPU multiplier can be changed from Windows");
            else if (hadMultiplier && !hasMultiplier) list.Add("The CPU multiplier can no longer be changed from Windows");
            Switch(list, hadMultiplier && a.Multiplier.Setup != null, hasMultiplier && b.Multiplier.Setup != null,
                "The multiplier chosen in Setup is set at startup, also on locked CPUs", "The multiplier chosen in Setup is no longer set at startup on locked CPUs");
            Switch(list, a.CommandRate, b.CommandRate, "Command Rate from Setup is set during memory initialization", "Command Rate is no longer set from Setup");
            Switch(list, a.IsaLoader, b.IsaLoader, "The BIOS runs ISA option ROMs, which the original never does", "The BIOS no longer runs ISA option ROMs");
            Switch(list, a.IsaAll, b.IsaAll, "The BIOS runs all ISA option ROMs, the original stops after the first", "The BIOS stops after the first ISA option ROM again");
            Switch(list, a.PostFrequency, b.PostFrequency, "The memory frequency on the startup screen is corrected", "The memory frequency on the startup screen is no longer corrected");
            Switch(list, a.Upper, b.Upper, "Setup uses more CMOS memory. After flashing, open Setup once and save with F10", "Setup no longer uses the extra CMOS memory");
            if (a.Clock != null && b.Clock != null && a.Clock.Found && b.Clock.Found)
            {
                var cpus = b.Clock.Entries.Where(e => !a.Clock.Entries.Any(x => x.Cpuid == e.Cpuid && x.Values.SequenceEqual(e.Values)))
                    .Select(e => string.IsNullOrEmpty(e.CpuName) ? "CPU " + e.CpuidText : e.CpuName).Distinct().ToList();
                if (cpus.Count > 0) list.Add("CPU clock control (CLK_CTL) changed for " + string.Join(", ", cpus));
            }
            Switch(list, a.Tabs, b.Tabs, "Setup has tabs instead of the main menu", "Setup has the classic main menu instead of tabs");
            Switch(list, a.Bar, b.Bar, "A highlight bar marks the selected line in Setup", "No highlight bar on the selected line in Setup");
            Switch(list, a.CurrentValues, b.CurrentValues, "Setup shows the current values of settings", "Setup no longer shows current values");
            if (a.Palette != null && b.Palette != null && !a.Palette.SequenceEqual(b.Palette)) list.Add("New Setup colors");
            if (!Equal(a.Shades ?? SetupPalette.Standard, b.Shades ?? SetupPalette.Standard))
                list.Add(SetupPalette.IsStandard(b.Shades) ? "Setup has the standard shades of the 16 colors again" : "Setup has its own shades of the 16 colors");
            Text(list, a, b, "title", "Startup title");
            Text(list, a, b, "cpuname", "Name shown for unknown CPUs");
            Modules(list, a.Bios, b.Bios);
            if (helpText != null) list.Add(helpText);
            Section("Other changes", list);
        }

        private static void Text(List<string> list, Side a, Side b, string key, string what)
        {
            if (a.Text(key) != b.Text(key) && b.Text(key) != "") list.Add(what + ": " + b.Text(key));
        }

        private static bool Installed(MultiplierSmi.Info info)
        {
            return info != null && (info.State == MultiplierSmi.State.Applied || info.State == MultiplierSmi.State.OtherVersion);
        }

        private static void Switch(List<string> list, bool before, bool after, string on, string off)
        {
            if (before != after) list.Add(after ? on : off);
        }

        // "NVDAMC/09/08/2003/v3.19" -> "3.19"; "NVMM 4.34 (03/23/04)" stays
        private static string BplName(string version)
        {
            if (string.IsNullOrEmpty(version)) return "unknown version";
            string last = version.Split('/').Last();
            return Regex.IsMatch(last, @"^v\d") ? last.Substring(1) : version;
        }

        private static void Tables(List<string> list, string what, byte[][] a, byte[][] b)
        {
            if (a == null || b == null) return;
            if (a.Length != b.Length) { list.Add(string.Format("{0}: now {1} tables (was {2})", what, b.Length, a.Length)); return; }
            int changed = Enumerable.Range(0, b.Length).Count(i => !a[i].SequenceEqual(b[i]));
            if (changed > 0) list.Add(what + ": " + (changed == b.Length ? b.Length == 1 ? "changed" : "all " + changed + " changed" : changed + " of " + b.Length + " changed"));
        }

        private static bool Equal(byte[] a, byte[] b) { return a == null || b == null ? a == b : a.SequenceEqual(b); }

        /// <summary>The parts whose changes are described above, or that hold the code of this app's settings.</summary>
        private static bool Covered(BiosModule m)
        {
            var award = m as AwardModule;
            if (award != null)
                return award.TypeId == 0x5000 || award.TypeId == 0x407F || award.TypeId == 0x4029 || award.TypeId == TweaksMenu.PageModuleId ||
                    award.TypeId == MultiplierSmi.SmmModuleId || NftRom.IsTableRom(Data(m) ?? new byte[0]);
            var ami = m as AmiModule;
            return ami != null && (ami.PartId == 0x1B || ami.PartId == 0x21 || ami.PartId == 0x04 || ami.PartId == AmiModule.ImageInfoId);
        }

        private static void Modules(List<string> list, BiosImage a, BiosImage b)
        {
            Func<BiosModule, OptionRom> rom = m => { var r = Try(() => OptionRom.Parse(Data(m) ?? new byte[0])); return r != null && r.HasSignature ? r : null; };
            var before = a.AllModules.Where(m => !Covered(m)).ToList();
            var after = b.AllModules.Where(m => !Covered(m)).ToList();
            foreach (var m in after.ToList())      // the same contents, whatever name or place they have
            {
                byte[] data = Data(m);
                var twin = before.FirstOrDefault(x => Equal(Data(x), data));
                if (twin == null) continue;
                before.Remove(twin);
                after.Remove(m);
            }
            foreach (var m in after)
            {
                byte[] data = Data(m) ?? new byte[0];
                var header = rom(m);
                bool pci = header != null && header.HasPcir;
                var old = before.FirstOrDefault(x =>
                {
                    var r = rom(x);
                    if (pci) return r != null && r.HasPcir && r.VendorId == header.VendorId && r.DeviceId == header.DeviceId;
                    return (r == null) == (header == null) && x.TypeIdText == m.TypeIdText;
                });
                if (old != null) before.Remove(old);
                string logo = LogoName(m);
                if (PlopRom.IsPlop(data)) list.Add(old != null && PlopRom.IsPlop(Data(old) ?? new byte[0]) ? "Plop boot manager updated" : "Plop boot manager added" + (old != null ? " in place of " + RomName(rom(old), old) : ""));
                else if (logo != null) list.Add((old != null ? "New " : "Added a ") + logo);
                else if (header != null)
                {
                    string name = RomName(header, m), oldName = old == null ? null : RomName(rom(old), old);
                    list.Add(old == null ? "Option ROM added: " + name : name == oldName ? "Option ROM changed: " + name : "Option ROM updated: " + name + " (was " + oldName + ")");
                }
                else list.Add((old != null ? "Changed module: " : "Added module: ") + ModuleName(m));
            }
            foreach (var m in before)
            {
                list.Add("Removed: " + (LogoName(m) ?? (rom(m) != null ? RomName(rom(m), m) : ModuleName(m))));
            }
        }

        private static string LogoName(BiosModule m)
        {
            var award = m as AwardModule;
            return award == null || !AwardBitmap.IsLogo(award.TypeId) ? null : award.TypeId == SplashLogo.ModuleId ? "splash screen" : "small logo";
        }

        private static string ModuleName(BiosModule m)
        {
            string name = Clean(m.Name);
            return name == "" || Same(name, m.TypeName) ? m.TypeName : name + " (" + m.TypeName + ")";
        }

        private static string RomName(OptionRom rom, BiosModule m)
        {
            string title = Clean(rom == null ? null : rom.Title);
            // stray bytes in front of the maker's name, such as "XSILICON IMAGE"
            title = Regex.Replace(title, @"^.{0,4}?(?=SILICON IMAGE)|^[^A-Za-z]+", "", RegexOptions.IgnoreCase);
            if (title == "" || title.StartsWith("Version ", StringComparison.OrdinalIgnoreCase)) title = (Clean(m.Name) + " " + title).Trim();
            if (title == "") title = m.TypeName;
            return !string.IsNullOrEmpty(rom == null ? null : rom.Version) && rom.Version.Length > 2 && title.IndexOf(rom.Version, StringComparison.Ordinal) < 0 ? title + " " + rom.Version : title;
        }

        // ------------------------------------------------------------------ output

        public string Markdown()
        {
            var s = new StringBuilder();
            int last = -1;
            foreach (var l in lines)
            {
                string text = Regex.Replace(l.Text, @"[*<`\\]", @"\$0").Replace(Bold.ToString(), "**").Replace(Italic.ToString(), "*");
                if (last >= 0 && !(l.Level == 4 && last == 4)) s.AppendLine();
                s.AppendLine((l.Level == 4 ? "- " : l.Level == 5 ? "*" : l.Level > 0 ? new string('#', l.Level) + " " : "") + text + (l.Level == 5 ? "*" : ""));
                last = l.Level;
            }
            return s.ToString();
        }

        public string PlainText()
        {
            var s = new StringBuilder();
            int last = -1;
            foreach (var l in lines)
            {
                string text = l.Text.Replace(Bold.ToString(), "").Replace(Italic.ToString(), "");
                if (last >= 0 && !(l.Level == 4 && last >= 2) && !(l.Level == 3 && last == 2) && !(l.Level == 5 && last == 3)) s.AppendLine();
                if (l.Level == 2 && last >= 0) s.AppendLine();
                s.AppendLine(l.Level == 4 ? "  - " + text : l.Level == 3 ? "[" + text + "]" : l.Level == 5 ? "  " + text + ":" : text);
                if (l.Level == 1 || l.Level == 2) s.AppendLine(new string(l.Level == 1 ? '=' : '-', text.Length));
                last = l.Level;
            }
            return s.ToString();
        }
    }
}
