using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// ASUS-style tabs for a setup with the classic blue main menu, and back. Those BIOSes (Abit, DFI, EPoX...) have the same
    /// setup engine as the tabbed ASUS ones, with a tab table of one entry (the main menu) and an empty tab switch routine.
    /// The patch appends the missing code (Tests/ClassicTabs.asm) and a tab table to awardext.rom and leads eight places of the
    /// engine to it. Every page the main menu opens becomes a tab. The menu's other lines (defaults, password, save, exit)
    /// move to a new page, the Exit tab; only the layout words of their records change. A menu without such lines, because they were
    /// moved to a page of their own before, needs no such tab: its pages are the tabs.
    /// Frame, title, tab bar and key lines take the palette roles and the single lines that the ASUS setups give them.
    /// The end of the added block holds what Remove needs to put everything back.
    /// </summary>
    public sealed partial class ClassicTabs
    {
        private const int F = 0x10000;
        private const int BarWidth = 78;
        private const string Signature = "NF2TABS\u0001";
        private const int SignatureAt = 15, HeaderAt = SignatureAt + 8;
        /// <summary>Entry points at the start of the block (three-byte jumps).</summary>
        private const int SwitchJump = 0, TitleJump = 3, FirstJump = 6, ArrowsJump = 9, EscJump = 12, BarJump = HeaderAt + 6, FrameJump = BarJump + 3, KeysJump = BarJump + 6;

        private sealed class Patch { public int At; public byte[] Old; }
        /// <summary>A main menu line that moved to the Exit tab: its label and the layout word it had.</summary>
        private sealed class Moved { public int Name; public int Layout; }

        /// <summary>The main menu's page. It keeps its entries, but nothing shows it.</summary>
        public int MenuPage { get; private set; }
        /// <summary>The added page for the main menu's other lines, 0 when it had none.</summary>
        public int ExitPage { get; private set; }
        public List<SetupTab> Tabs { get; } = new List<SetupTab>();
        /// <summary>
        /// The tab code draws the bar of the selected line itself. False for tabs made before that (for a short time there was a
        /// sixth patch of five bytes that marked the label), and when the setup had the bar already: it is a block of its own
        /// then, behind the tabs. SelectionBar switches it on and off.
        /// </summary>
        public bool HasBar { get { return Bar != null; } }
        /// <summary>The screens are drawn like those of the ASUS setups. False for tabs made before that; Update changes them.</summary>
        public bool StockLook { get { return Frame != null; } }
        internal int BarSite { get { return Bar.At; } }
        internal byte[] BarOld { get { return Bar.Old; } }
        internal int BarEntry { get { return start + BarJump; } }
        /// <summary>The bar of these tabs disappears when the BIOS reads its sensors (SelectionBar.IsOld). Update changes that.</summary>
        public bool OldBar { get; private set; }
        // behind the five places every version has: a call for the bar, mov si,template for the frame
        private Patch Bar { get { return patches.Skip(5).Take(1).FirstOrDefault(p => p.Old.Length == 3 && p.Old[0] == 0xE8); } }
        private Patch Frame { get { return patches.Skip(5).FirstOrDefault(p => p.Old.Length == 3 && p.Old[0] == 0xBE); } }
        private int start, length;
        private readonly List<Patch> patches = new List<Patch>();
        private readonly List<Moved> moved = new List<Moved>();

        public bool IsTab(int page) { return Tabs.Any(t => t.Page == page); }

        #region Setup engine

        // The places in awardext.rom. Groups are the words the code needs; the frame offsets differ from board to board.
        private static readonly Regex
            // push ds; push bx; test word [page],mask; jz; mov si; call; mov byte [cursor+1],1; call; dec di; shl di,1
            Title = Pattern(@"\x1E\x53\xF7\x86(?<page>..)(?<mask>..)\x74.\xBE..\xE8..\xC6\x86(?<row>..)\x01\xE8..\x4F\xD1\xE7\x8B\x9B"),
            // the empty tab switch (mov byte [flag],0; clc; ret), then the cursor key test: Up, Down, cmp ax,[left]; je; cmp ax,[right]
            Keys = Pattern(@"(?<stub>\xC6\x86(?<flag>..)\x00\xF8\xC3).{0,8}\x8B\x86(?<key>..)\x3B\x86..\x74\x14\x3D\x00\x50\x74\x0F\x3D\x00\x48\x74\x0A(?<at>\x3B\x86(?<left>..)\x74\x04\x3B\x86(?<right>..))"),
            FirstPage = Pattern(@"\xE8..\x75\x03\xE8..(?<at>\xE8(?<rel>..))\xC3"),
            Escape = Pattern(@"(?<at>\xF7\x86(?<page>..)..)\x75\x11\x80\xBE..[\x0A-\x0C]"),
            // the end of the line routine: call place; call add column; call value; popa; call; pop ax; mov [attribute],al; ret
            Line = Pattern(@"\xE8..\x72.\x74.\xE8(?<place>..)\xE8..(?<at>\xE8(?<rel>..))\x61\xE8..\x58\x88\x86(?<attr>..)\xC3"),
            // used as they are
            Label = Pattern(@"\xBF(?<label>..)\x8B\xF7\xF7\x86(?<page>..)(?<mask>..)\x75\x06\xBF(?<menu>..)\xBE(?<selected>..)\xE8..\xE8..\xBF\k<menu>\xBE\k<selected>\xE8"),
            // mov ax,si; cmp bx,[selected record]; je; mov ax,di; call ax
            Current = Pattern(@"\x8B\xC6\x3B\x9E(?<current>..)\x74\x02\x8B\xC7\xFF\xD0"),
            SetPage = Pattern(@"\x66\x89\x86(?<page>..)\xE8(?<rel>..)\x1F\xC3"),
            PutChar = Pattern(@"\xB0\x10\xE8(?<rel>..)\x66\xC1\xE9"),
            PutString = Pattern(@"\x1E\x0E\x1F\xE8\xF2\xFF\x1F\xC3"),
            Selection = Pattern(@"\x89\x9E(?<sel>..)\x8B\x86..\x89\x86"),
            Attribute = Pattern(@"\x8A\xBE(?<attr>..)\xCD\x10"),
            // mov si,page template; test word [page],mask; jnz; mov si,main menu template; call print
            Template = Pattern(@"(?<at>\xBE(?<text>..))\xF7\x86(?<page>..)(?<mask>..)\x75\x03\xBE..\xE8"),
            // the template, from its box of double lines to its end: the strings for Item Help, the title and the keys
            PageText = Pattern(@"\G\x12\x02\x36\x16\x4F\x16\x00\x02\x00\x02\x4F\x16\x01\x02\x36\x02\x36\x16\x00\x02\x36\x04\x4F\x04\x00\x04\xFF\xFF(?<help>..)\x05\x36\x02\xD1\x05\x36\x16\xCF\x05\x36\x04\xC3\x05\x4F\x04\xB6\x04\xFF\xFF(?<title>..)\x04\xFF\xFF(?<keys>..)\x00"),
            // push word [attribute]; mov ax,[..]; mov ds,ax; mov si,[..]; call colour role 0; call print; pop word [attribute]; pop ds
            KeyLines = Pattern(@"\xFF\xB6(?<attr>..)\x8B\x86..\x8E\xD8\x8B\xB6..(?<at>\xE8..)\xE8..\x8F\x86\k<attr>\x1F"),
            // the title: its place, then colour role 0
            Header = Pattern(@"\G\x05(?<place>.\x00)\x08[\x20-\x7E]"),
            // the two writers of the palette's address (BiosInfo.SetupColorsAt)
            Colors = Pattern(@"\xA8\x10.{12}\xB8..\x80\xBE.{3}\x74\x03\xB8..\x89\x86(?<colors>..)\xC3"),
            // mov si,end; mov [..],si; mov si,start; mov [..],si: the tab table
            Table = Pattern(@"\xBE(?<end>..)\x89\xB6..\xBE(?<start>..)\x89\xB6..\xE8..\xC6");

        private static readonly Encoding Bytes = Encoding.GetEncoding(28591);

        private static Regex Pattern(string text) { return new Regex(text, RegexOptions.Singleline | RegexOptions.CultureInvariant); }

        private sealed class Engine
        {
            public int Stub, Title, First, Arrows, Escape, Line, Frame, Keys, MenuPage;
            public bool Wide;
            public readonly int[] Values = new int[Enum.GetValues(typeof(Symbol)).Length];
        }

        /// <summary>The engine's addresses, or null when this isn't the classic setup engine as known.</summary>
        private static Engine FindEngine(byte[] sys, byte[] ext)
        {
            if (sys == null || sys.Length != 0x20000 || ext == null || ext.Length < 0x4000 || ext.Length > 0xFC00) return null;
            string code = Bytes.GetString(ext);
            Match Find(Regex pattern, bool only)
            {
                var m = pattern.Match(code);
                return m.Success && only && pattern.Match(code, m.Index + 1).Success ? Match.Empty : m;
            }
            // a place that gets patched must be the only one of its kind
            Match title = Find(Title, true), keys = Find(Keys, true),
                first = Find(FirstPage, true), escape = Find(Escape, true), table = Find(Table, true),
                line = Find(Line, true), label = Find(Label, true), current = Find(Current, true), set = Find(SetPage, true), put = Find(PutChar, false), text = Find(PutString, true),
                sel = Find(Selection, false), attr = Find(Attribute, false),
                template = Find(Template, true), colors = Find(Colors, true), keyLines = Find(KeyLines, true);
            if (new[] { template, colors, keyLines, title, keys, first, escape, table, line, label, current, set, put, text, sel, attr }.Any(m => !m.Success)) return null;

            Match lines = PageText.Match(code, Math.Min(code.Length, Word(template, "text")));
            if (!lines.Success) return null;
            Match header = Header.Match(code, Math.Min(code.Length, Word(lines, "title")));
            if (!header.Success) return null;

            int page = Word(title, "page"), mask = Word(title, "mask");
            if (Word(template, "page") != page || Word(template, "mask") != mask) return null;
            if (Word(escape, "page") != page || Word(set, "page") != page || Word(label, "page") != page || Word(label, "mask") != mask || (mask != 0x3E0 && mask != 0xFC0)) return null;
            var format = LayoutFormat.FromAwardext(ext);
            if (format.PageBits != (mask == 0x3E0 ? 5 : 6)) return null;
            int start = Word(table, "start");
            if (Word(table, "end") != start + 3) return null;   // more than one entry: this setup has tabs

            var e = new Engine
            {
                Stub = keys.Groups["stub"].Index, Title = title.Index, First = first.Groups["at"].Index, Arrows = keys.Groups["at"].Index,
                Escape = escape.Groups["at"].Index, Line = line.Groups["at"].Index, Frame = template.Index, Keys = keyLines.Groups["at"].Index, MenuPage = sys[F + start], Wide = mask == 0xFC0
            };
            void Set(Symbol s, int value) { e.Values[(int)s] = value & 0xFFFF; }
            int Target(Match m, string group = "rel") { var g = m.Groups[group]; return g.Index + 2 + Word(m, group); }
            Set(Symbol.vFLAG, Word(keys, "flag"));
            Set(Symbol.vKEY, Word(keys, "key"));
            Set(Symbol.vPAGE, page);
            Set(Symbol.vSEL, Word(sel, "sel"));
            Set(Symbol.vCURSOR, Word(title, "row") - 1);
            Set(Symbol.vATTR, Word(attr, "attr"));
            Set(Symbol.vLEFT, Word(keys, "left"));
            Set(Symbol.vRIGHT, Word(keys, "right"));
            Set(Symbol.vCURRENT, Word(current, "current"));
            Set(Symbol.vCOLORS, Word(colors, "colors"));
            Set(Symbol.vPLACE, Word(header, "place"));
            Set(Symbol.wHEADER, Word(lines, "title") + 4);
            Set(Symbol.wKEYS, Word(lines, "keys"));
            Set(Symbol.wITEMHELP, Word(lines, "help"));
            Set(Symbol.wLABEL, Word(label, "label"));
            Set(Symbol.wSELECTED, Word(label, "selected"));
            Set(Symbol.aARROWS, keys.Groups["at"].Index + keys.Groups["at"].Length);
            Set(Symbol.aSETPAGE, Target(set));
            Set(Symbol.aFIRST, Target(first));
            Set(Symbol.aTITLE, title.Index + 8);
            Set(Symbol.aPUTC, Target(put));
            Set(Symbol.aPUTS, text.Index);
            Set(Symbol.aVALUE, Target(line));
            Set(Symbol.aPLACE, Target(line, "place"));
            int shown = SelectionBar.ShownTest(ext, SelectionBar.ValueRoutine(ext, Target(line) & 0xFFFF));
            if (shown < 0) return null;
            Set(Symbol.aSHOWN, shown);
            return e;
        }

        private static int Word(Match m, string group) { string s = m.Groups[group].Value; return s[0] | s[1] << 8; }

        #endregion

        #region The block in awardext.rom

        /// <summary>The installed tabs, or null.</summary>
        public static ClassicTabs Read(byte[] ext)
        {
            if (ext == null) return null;
            for (int at = 0; at + BarJump <= ext.Length; at += 16)
            {
                if (ext[at] != 0xE9 || !Holds(ext, at + SignatureAt, Signature)) continue;
                try { return Parse(ext, at); }
                catch (IndexOutOfRangeException) { return null; }
                catch (FormatException) { return null; }
            }
            return null;
        }

        private static ClassicTabs Parse(byte[] ext, int at)
        {
            var tabs = new ClassicTabs { start = at };
            int first = W(ext, at + HeaderAt), end = W(ext, at + HeaderAt + 2), p = W(ext, at + HeaderAt + 4);
            if (first <= at + BarJump || end <= first || (end - first) % 3 != 0 || p < end) throw new FormatException();
            for (int e = first; e < end; e += 3)
            {
                int label = W(ext, e + 1), stop = Array.IndexOf(ext, (byte)0, label);
                if (label < end || stop < 0 || stop >= p) throw new FormatException();
                tabs.Tabs.Add(new SetupTab { Page = ext[e], Label = Encoding.ASCII.GetString(ext, label, stop - label), Entry = -1 });
            }
            tabs.length = W(ext, p);
            tabs.MenuPage = ext[p + 2];
            tabs.ExitPage = ext[p + 3];
            int count = ext[p + 4];
            p += 5;
            for (int i = 0; i < count; i++)
            {
                int size = ext[p + 2];
                tabs.patches.Add(new Patch { At = W(ext, p), Old = ext.Skip(p + 3).Take(size).ToArray() });
                p += 3 + size;
            }
            count = ext[p++];
            for (int i = 0; i < count; i++, p += 4) tabs.moved.Add(new Moved { Name = W(ext, p), Layout = W(ext, p + 2) });
            if (tabs.length > at || at - tabs.length > 15 || tabs.patches.Any(x => x.At + x.Old.Length > tabs.length)) throw new FormatException();
            tabs.End = p;
            tabs.OldBar = tabs.HasBar && !SelectionBar.TestsPage(ext, tabs.BarEntry);
            return tabs;
        }

        private int End { get; set; }

        internal int MaxLabel(int page) { return BarWidth - 2 - Tabs.Where(t => t.Page != page).Sum(t => t.Label.Length + 2); }

        /// <summary>Two tabs trade places in the tab table. Nothing moves, so it doesn't matter what is behind the block.</summary>
        internal void Swap(byte[] ext, int a, int b)
        {
            int table = W(ext, start + HeaderAt);
            SetupTabs.Swap(ext, table + 3 * a, table + 3 * b);
        }

        /// <summary>
        /// Gives one tab another name. The labels lie between the tab table and the undo data, so only those two move; the code stays.
        /// With something else behind the block, its end keeps its place and the labels must fit where they are.
        /// </summary>
        internal static void Rename(ref byte[] ext, int page, string label)
        {
            var work = ext;
            var shades = SetupPalette.Detach(ref work);
            bool bar = SelectionBar.Detach(ref work);
            RenameTab(ref work, page, label);
            if (bar) SelectionBar.Set(ref work, true);
            if (shades != null) SetupPalette.Set(ref work, shades);
            ext = work;
        }

        private static void RenameTab(ref byte[] ext, int page, string label)
        {
            var tabs = Read(ext);
            int table = W(ext, tabs.start + HeaderAt), end = W(ext, tabs.start + HeaderAt + 2), undo = W(ext, tabs.start + HeaderAt + 4);
            tabs.Tabs.First(t => t.Page == page).Label = label;
            var data = ext.Take(end).ToList();
            foreach (var tab in tabs.Tabs)
            {
                data[table + 1] = (byte)data.Count;
                data[table + 2] = (byte)(data.Count >> 8);
                table += 3;
                data.AddRange(Encoding.ASCII.GetBytes(tab.Label));
                data.Add(0);
            }
            if (tabs.End < ext.Length)
            {
                if (data.Count > undo)
                    throw new InvalidOperationException(string.Format("Something was added to awardext.rom after the tabs, so the names can't get longer in all. " +
                        "Shorten this one or another tab by {0} characters first.", data.Count - undo));
                data.AddRange(new byte[undo - data.Count]);
            }
            int moved = data.Count;
            data.AddRange(ext.Skip(undo));
            if (data.Count > 0xFFF0) throw new InvalidOperationException("awardext.rom has no room for a longer name.");
            var result = data.ToArray();
            PutW(result, tabs.start + HeaderAt + 4, moved);
            var check = Read(result);
            if (check == null || !check.Tabs.Select(t => t.ToString()).SequenceEqual(tabs.Tabs.Select(t => t.ToString())))
                throw new InvalidOperationException("The tab code could not be read back.");
            ext = result;
        }

        private static byte[] Block(Engine engine, int origin, ClassicTabs tabs)
        {
            var code = (byte[])Code.Clone();
            if (engine.Wide) for (int i = 0; i < WideAt.Length; i++) code[WideAt[i]] = WideTo[i];
            int first = origin + Code.Length, end = first + 3 * tabs.Tabs.Count;
            engine.Values[(int)Symbol.ORIGIN] = origin;
            engine.Values[(int)Symbol.TABEND] = end;
            foreach (Symbol s in Enum.GetValues(typeof(Symbol)))
                foreach (int at in Places[(int)s])
                    // calls and jumps out of the block are relative to it
                    PutW(code, at, W(code, at) + engine.Values[(int)s] - (s >= Symbol.aARROWS ? origin : 0));

            var table = new List<byte>();
            var labels = new List<byte>();
            foreach (var tab in tabs.Tabs)
            {
                table.Add((byte)tab.Page);
                AddW(table, end + labels.Count);
                labels.AddRange(Encoding.ASCII.GetBytes(tab.Label));
                labels.Add(0);
            }
            PutW(code, HeaderAt, first);
            PutW(code, HeaderAt + 2, end);
            PutW(code, HeaderAt + 4, end + labels.Count);
            var undo = new List<byte>();
            AddW(undo, tabs.length);
            undo.Add((byte)tabs.MenuPage);
            undo.Add((byte)tabs.ExitPage);
            undo.Add((byte)tabs.patches.Count);
            foreach (var p in tabs.patches)
            {
                AddW(undo, p.At);
                undo.Add((byte)p.Old.Length);
                undo.AddRange(p.Old);
            }
            undo.Add((byte)tabs.moved.Count);
            foreach (var m in tabs.moved) { AddW(undo, m.Name); AddW(undo, m.Layout); }
            return code.Concat(table).Concat(labels).Concat(undo).ToArray();
        }

        #endregion

        #region Classic to tabs

        /// <summary>The tabs Apply would make, or null with the reason.</summary>
        public static ClassicTabs Plan(byte[] sys, byte[] lang, byte[] ext, out string reason)
        {
            Engine engine;
            List<SetupItem> exit;
            return Plan(sys, lang, ext, out engine, out exit, out reason);
        }

        private static ClassicTabs Plan(byte[] sys, byte[] lang, byte[] ext, out Engine engine, out List<SetupItem> exit, out string reason)
        {
            exit = null;
            engine = FindEngine(sys, ext);
            reason = SetupTabs.Tables(ext).Any(t => t.Value - t.Key > 3) ? "This setup has tabs already." : "The setup engine of this BIOS is not a known one.";
            if (engine == null) return null;
            int menuPage = engine.MenuPage;
            var setup = AwardSetup.Parse(sys, lang);
            var format = setup.Format;
            var menu = setup.Items.Where(i => i.Page == menuPage && (i.Flags & 0x0008) == 0).OrderBy(i => i.Row).ToList();
            var filled = new HashSet<int>(setup.Items.Where(i => (i.Flags & 0x0008) == 0).Select(i => i.Page));
            var pages = new List<SetupItem>();
            exit = new List<SetupItem>();
            foreach (var item in menu)
                if (item.SubPage == 0 || !filled.Contains(item.SubPage)) exit.Add(item);
                else if (item.SubPage != menuPage && pages.All(p => p.SubPage != item.SubPage)) pages.Add(item);
            reason = "The main menu was not found in the setup items.";
            if (pages.Count < 2) return null;

            var used = new HashSet<int>(setup.Items.SelectMany(i => new[] { i.Page, i.SubPage }));
            int exitPage = exit.Count == 0 ? 0 : Enumerable.Range(9, 4).Concat(Enumerable.Range(13, Math.Max(0, format.MaxPage - 12)))
                .Where(p => p <= format.MaxPage && !used.Contains(p)).DefaultIfEmpty(-1).First();
            reason = "Every setup page number is in use; the Exit tab needs one.";
            if (exitPage < 0) return null;

            var tabs = new ClassicTabs { MenuPage = menuPage, ExitPage = exitPage };
            var names = ShortLabels(pages.Select(p => p.Name).ToList());
            reason = "The main menu opens too many pages for one tab bar.";
            if (names == null) return null;
            for (int i = 0; i < pages.Count; i++) tabs.Tabs.Add(new SetupTab { Page = pages[i].SubPage, Label = names[i], Entry = -1 });
            if (exitPage != 0) tabs.Tabs.Add(new SetupTab { Page = exitPage, Label = "Exit", Entry = -1 });
            reason = null;
            return tabs;
        }

        /// <summary>Changes the setup to tabs. ext grows; sys changes in place. LayoutFormat.Current must be read from ext again.</summary>
        public static ClassicTabs Apply(byte[] sys, byte[] lang, ref byte[] ext)
        {
            // a bar and shades the setup has already stay what they are, behind the tabs
            var work = ext;
            var shades = SetupPalette.Detach(ref work);
            bool bar = SelectionBar.Detach(ref work);
            var tabs = AddTabs(sys, lang, ref work, !bar);
            if (bar) SelectionBar.Set(ref work, true);
            if (shades != null) SetupPalette.Set(ref work, shades);
            ext = work;
            return tabs;
        }

        private static ClassicTabs AddTabs(byte[] sys, byte[] lang, ref byte[] ext, bool withBar)
        {
            Engine engine;
            List<SetupItem> exit;
            string reason;
            if (Read(ext) != null) throw new InvalidOperationException("The setup is already converted to tabs.");
            var tabs = Plan(sys, lang, ext, out engine, out exit, out reason);
            if (tabs == null) throw new InvalidOperationException(reason);

            int origin = (ext.Length + 15) & ~15;
            tabs.start = origin;
            tabs.length = ext.Length;
            var work = LeadAll(engine, tabs, ext, origin, withBar);

            var format = LayoutFormat.FromAwardext(ext);
            var records = new byte[sys.Length];
            Array.Copy(sys, records, sys.Length);
            for (int i = 0; i < exit.Count; i++)
            {
                tabs.moved.Add(new Moved { Name = exit[i].NameWord, Layout = exit[i].Layout });
                // lines past the last row number share it: the engine keeps those in record order
                PutW(records, F + exit[i].Offset + 0x11, format.Make(tabs.ExitPage, Math.Min(i + 1, format.MaxRow), exit[i].SubPage));
            }
            var result = Join(work, origin, Block(engine, origin, tabs), tabs);
            Array.Copy(records, sys, sys.Length);
            ext = result;
            return tabs;
        }

        /// <summary>awardext.rom with the engine's places leading to a block at origin; their old bytes go to tabs.</summary>
        private static byte[] LeadAll(Engine engine, ClassicTabs tabs, byte[] ext, int origin, bool withBar)
        {
            var work = (byte[])ext.Clone();
            void Lead(int at, int size, bool call, int entry)
            {
                tabs.patches.Add(new Patch { At = at, Old = work.Skip(at).Take(size).ToArray() });
                work[at] = (byte)(call ? 0xE8 : 0xE9);
                PutW(work, at + 1, origin + entry - at - 3);
                for (int i = at + 3; i < at + size; i++) work[i] = 0x90;
            }
            Lead(engine.Stub, 3, false, SwitchJump);
            Lead(engine.Title, 3, false, TitleJump);
            Lead(engine.First, 3, true, FirstJump);
            Lead(engine.Arrows, 3, false, ArrowsJump);
            Lead(engine.Escape, 6, true, EscJump);
            if (withBar) Lead(engine.Line, 3, true, BarJump);
            Lead(engine.Frame, 3, true, FrameJump);
            Lead(engine.Keys, 3, true, KeysJump);
            return work;
        }

        private static byte[] Join(byte[] work, int origin, byte[] block, ClassicTabs tabs)
        {
            if (origin + block.Length > 0xFFF0) throw new InvalidOperationException("awardext.rom has no room for the tab code.");
            tabs.End = origin + block.Length;
            var result = work.Concat(new byte[origin - work.Length]).Concat(block).ToArray();
            var check = Read(result);
            if (check == null || !check.Tabs.Select(t => t.ToString()).SequenceEqual(tabs.Tabs.Select(t => t.ToString())))
                throw new InvalidOperationException("The tab code could not be read back.");
            return result;
        }

        /// <summary>
        /// Gives tabs from an earlier version the code of this one. The tabs, their names and order, the pages and the settings stay,
        /// and so does the way back to the classic menu.
        /// </summary>
        public static void Update(byte[] sys, ref byte[] ext)
        {
            var work = ext;
            var tabs = Read(ext);
            if (tabs == null) throw new InvalidOperationException("This setup was not converted to tabs by this tool.");
            var shades = SetupPalette.Detach(ref work);
            bool on = SelectionBar.IsOn(ext), behind = SelectionBar.Detach(ref work);
            tabs = Read(work);
            var stock = Stock(work, tabs);
            var engine = FindEngine(sys, stock);
            if (engine == null) throw new InvalidOperationException("The setup engine of this BIOS is not a known one.");
            tabs.patches.Clear();
            int origin = tabs.start;
            var result = LeadAll(engine, tabs, stock, origin, !behind);
            result = Join(result, origin, Block(engine, origin, tabs), tabs);
            SelectionBar.Set(ref result, on);
            if (shades != null) SetupPalette.Set(ref result, shades);
            ext = result;
        }

        /// <summary>awardext.rom without the tab code.</summary>
        private static byte[] Stock(byte[] ext, ClassicTabs tabs)
        {
            if (tabs.End != ext.Length) throw new InvalidOperationException("Something was added to awardext.rom after the tabs. Remove that first.");
            foreach (var p in tabs.patches)
            {
                // the bar was switched off
                if (p == tabs.Bar && ext.Skip(p.At).Take(p.Old.Length).SequenceEqual(p.Old)) continue;
                int target = p.At + 3 + W(ext, p.At + 1) & 0xFFFF;
                if ((ext[p.At] != 0xE8 && ext[p.At] != 0xE9) || target < tabs.start || target > tabs.start + KeysJump)
                    throw new InvalidOperationException(string.Format("awardext.rom was changed at {0:X4}h after the tabs were added.", p.At));
            }
            var result = ext.Take(tabs.length).ToArray();
            foreach (var p in tabs.patches) p.Old.CopyTo(result, p.At);
            return result;
        }

        // Main menu entries by word, and what fits on a tab
        private static readonly string[,] KnownLabels =
        {
            { "Power BIOS", "PowerBIOS" }, { "Reloaded", "CMOS" }, { "Xtreme", "Xtreme" }, { "SoftMenu", "SoftMenu" }, { "Standard", "Standard" }, { "Chipset", "Chipset" }, { "BIOS Features", "BIOS" }, { "Peripherals", "Periph" },
            { "Power Management", "Power" }, { "PnP", "PnP/PCI" }, { "Health", "Health" }, { "Hardware Monitor", "Health" },
            { "Frequency", "Freq/Volt" }, { "Genie", "Genie" }
        };
        private static readonly Regex Filler = new Regex(@"\b(Setup|Set|Menu|Features?|Advanced|Settings?|Configurations?|Controls?|Status|Options?|Page)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Tab labels for main menu entries that fit side by side, or null.</summary>
        internal static List<string> ShortLabels(List<string> entries)
        {
            var labels = new List<string>();
            foreach (var entry in entries)
            {
                string name = new string((entry ?? "").Select(c => c >= 32 && c < 127 ? c : ' ').ToArray()).Trim(), label = null;
                for (int i = 0; i < KnownLabels.GetLength(0) && label == null; i++)
                    if (name.IndexOf(KnownLabels[i, 0], StringComparison.OrdinalIgnoreCase) >= 0) label = KnownLabels[i, 1];
                if (label == null) label = Regex.Replace(Filler.Replace(name, " "), " +", " ").Trim();
                if (label.Length == 0) label = name.Length > 0 ? name : "Page";
                if (labels.Contains(label)) label = name;   // two entries with the same key word
                labels.Add(label);
            }
            // cut the longest until the bar fits, with a blank on both sides of every label
            while (labels.Sum(l => l.Length + 2) + "Exit".Length + 2 > BarWidth)
            {
                int k = labels.FindIndex(l => l.Length == labels.Max(x => x.Length));
                if (labels[k].Length <= 4) return null;
                labels[k] = labels[k].Substring(0, labels[k].Length - 1).TrimEnd();
            }
            return labels;
        }

        #endregion

        #region Back to the classic menu

        /// <summary>
        /// Puts the main menu back. The changed places get their stock bytes and awardext.rom its old length, so without edits
        /// in between both modules are as before. Edits made on the tabs stay. Lines still on the Exit tab return to their
        /// place in the menu; entries added there go to its end. Settings can't be on the main menu and must be moved first.
        /// </summary>
        public static List<string> Remove(byte[] sys, byte[] lang, ref byte[] ext)
        {
            var work = ext;
            var shades = SetupPalette.Detach(ref work);
            bool bar = SelectionBar.Detach(ref work);
            var log = RemoveTabs(sys, lang, ref work);
            if (bar) SelectionBar.Set(ref work, true);
            if (shades != null) SetupPalette.Set(ref work, shades);
            ext = work;
            return log;
        }

        private static List<string> RemoveTabs(byte[] sys, byte[] lang, ref byte[] ext)
        {
            var tabs = Read(ext);
            if (tabs == null) throw new InvalidOperationException("This setup was not converted to tabs by this tool.");
            var result = Stock(ext, tabs);

            var setup = AwardSetup.Parse(sys, lang);
            var format = setup.Format;
            // without an added page nothing has to go back (page 0 holds the hidden items)
            var left = setup.Items.Where(i => tabs.ExitPage != 0 && i.Page == tabs.ExitPage).OrderBy(i => i.Row).ToList();
            var places = tabs.moved.ToList();
            var put = new List<KeyValuePair<SetupItem, int>>();
            void Return(SetupItem item, Moved place)
            {
                put.Add(new KeyValuePair<SetupItem, int>(item, place.Layout));
                places.Remove(place);
                left.Remove(item);
            }
            foreach (var item in left.ToList())
            {
                var place = places.FirstOrDefault(m => m.Name == item.NameWord);
                if (place != null) Return(item, place);
            }
            var settings = left.Where(i => i.CmosIndex != 0xFD || (i.Flags & 0x0004) != 0).ToList();
            if (settings.Count > 0)
                throw new InvalidOperationException("Move these off the Exit tab first, the main menu can't hold them: " +
                    string.Join(", ", settings.Select(i => "'" + (i.Name ?? "").Trim() + "'")) + ".");
            // renamed lines
            foreach (var item in left.Where(i => i.SubPage == 0).ToList())
                if (places.Count > 0) Return(item, places[0]);
            int row = setup.Items.Where(i => i.Page == tabs.MenuPage).Select(i => i.Row)
                .Concat(put.Select(p => format.Row(p.Value))).DefaultIfEmpty(0).Max();
            var log = new List<string>();
            foreach (var item in left)
            {
                if (++row > format.MaxRow) throw new InvalidOperationException("The main menu has no row left for '" + (item.Name ?? "").Trim() + "'. Move it off the Exit tab first.");
                put.Add(new KeyValuePair<SetupItem, int>(item, format.Make(tabs.MenuPage, row, item.SubPage)));
                log.Add("'" + (item.Name ?? "").Trim() + "' is now at the end of the main menu");
            }
            var st = TweaksMenu.Detect(sys, lang);
            foreach (var p in put) PutW(sys, F + p.Key.Offset + 0x11, p.Value);
            // Make room while the tabs were on left a copy of the records behind. Nothing uses it, but it goes back too.
            if (st.OldStart >= 0)
                for (int o = st.OldStart; o + SetupItem.RecordSize <= Math.Min(0x10000, st.OldStart + st.RangeEnd - st.RangeStart); o += SetupItem.RecordSize)
                {
                    var place = tabs.moved.FirstOrDefault(m => m.Name == W(sys, F + o + 2) && format.Page(W(sys, F + o + 0x11)) == tabs.ExitPage);
                    if (place != null) PutW(sys, F + o + 0x11, place.Layout);
                }
            ext = result;
            return log;
        }

        #endregion

        private static bool Holds(byte[] d, int at, string text)
        {
            for (int i = 0; i < text.Length; i++) if (d[at + i] != text[i]) return false;
            return true;
        }
        private static int W(byte[] d, int o) { return d[o] | d[o + 1] << 8; }
        private static void PutW(byte[] d, int o, int v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }
        private static void AddW(List<byte> d, int v) { d.Add((byte)v); d.Add((byte)(v >> 8)); }
    }
}
