using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    // VGA text-mode nibble order.
    public enum UiColor : byte { Black, Blue, Green, Cyan, Red, Magenta, Brown, Gray,
        DarkGray, LightBlue, LightGreen, LightCyan, LightRed, LightMagenta, Yellow, White }

    public enum UiKey { Up, Down, Left, Right, Enter, Escape, Plus, Minus, PageUp, PageDown, Home, End, F6, F7, F10, Yes, No, Back, Digit, F5 }

    /// <summary>80x25 text screen with CGA colours (UiColor).</summary>
    public sealed class SetupText
    {
        public const int Cols = 80, Rows = 25;
                                                                
        public readonly char[,] Ch = new char[Rows, Cols];
        public readonly UiColor[,] Fg = new UiColor[Rows, Cols];
        public readonly UiColor[,] Bg = new UiColor[Rows, Cols];

        /// <summary>The 16 colors as 0xRRGGBB when Setup loads its own (SetupPalette), else null.</summary>
        public int[] Shades { get; }
        /// <summary>Bit 7 of a color is a bright background. Otherwise it would blink, which isn't shown.</summary>
        public bool BrightBackgrounds { get; }

        public SetupText(int[] shades = null, bool brightBackgrounds = false)
        {
            Shades = shades;
            BrightBackgrounds = brightBackgrounds;
        }

        private const string Cp437High = "ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜ¢£¥₧ƒáíóúñÑªº¿⌐¬½¼¡«»░▒▓│┤╡╢╖╕╣║╗╝╜╛┐└┴┬├─┼╞╟╚╔╩╦╠═╬╧╨╤╥╙╘╒╓╫╪┘┌█▄▌▐▀αßΓπΣσµτΦΘΩδ∞φε∩≡±≥≤⌠⌡÷≈°∙·√ⁿ²■ ";

        /// <summary>BIOS text (one char per byte) as the VGA font shows it.</summary>
        public static string FromBios(string s)
        {
            if (s == null) return "";
            var c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++)
                if (c[i] >= 0x80 && c[i] <= 0xFF) c[i] = Cp437High[c[i] - 0x80];
                else if (c[i] < 0x20) c[i] = ' ';
            return new string(c);
        }

        private static UiColor Fore(byte attr) => (UiColor)(attr&15);
        private UiColor Back(byte attr) => (UiColor)((attr>>4)&(BrightBackgrounds ? 15 : 7));
        public void Fill(int r0,int c0,int r1,int c1,byte attr) => Fill(r0,c0,r1,c1,Fore(attr),Back(attr));
        /// <summary>Changes the colours of a part of a row and leaves its text.</summary>
        public void Paint(int r, int c0, int c1, byte attr)
        {
            for (int c = c0; c <= c1; c++) { Fg[r, c] = Fore(attr); Bg[r, c] = Back(attr); }
        }
        internal void PutReading(int row,int bracket,string placeholder,byte attr)
        {
            string text=" ("+placeholder+") ";
            Put(row,bracket-text.Length,text,attr);
        }

        public void Put(int r,int c,string text,byte attr,int width=-1) => Put(r,c,text,Fore(attr),Back(attr),width);
        public void Center(int r,int c0,int c1,string text,byte attr) => Center(r,c0,c1,text,Fore(attr),Back(attr));
        public void Box(int r0,int c0,int r1,int c1,byte attr,bool dbl) => Box(r0,c0,r1,c1,Fore(attr),Back(attr),dbl);

        public void Fill(int r0, int c0, int r1, int c1, UiColor fg, UiColor bg)
        {
            for (int r = Math.Max(0, r0); r <= Math.Min(Rows - 1, r1); r++)
                for (int c = Math.Max(0, c0); c <= Math.Min(Cols - 1, c1); c++)
                {
                    Ch[r, c] = ' ';
                    Fg[r, c] = fg;
                    Bg[r, c] = bg;
                }
        }

        public void Put(int r, int c, string s, UiColor fg, UiColor? bg = null, int width = -1)
        {
            if (r < 0 || r >= Rows) return;
            if (width >= 0) s = s.Length > width ? s.Substring(0, width) : s.PadRight(width);
            for (int i = 0; i < s.Length; i++)
            {
                int x = c + i;
                if (x < 0 || x >= Cols) continue;
                Ch[r, x] = s[i];
                Fg[r, x] = fg;
                if (bg.HasValue) Bg[r, x] = bg.Value;
            }
        }

        public void Center(int r, int c0, int c1, string s, UiColor fg, UiColor? bg = null)
        {
            int w = c1 - c0 + 1;
            if (s.Length > w) s = s.Substring(0, w);
            Put(r, c0 + (w - s.Length) / 2, s, fg, bg);
        }

        /// <summary>Box with single (double = false) or double lines.</summary>
        public void Box(int r0, int c0, int r1, int c1, UiColor fg, UiColor bg, bool dbl)
        {
            Fill(r0, c0, r1, c1, fg, bg);
            char h = dbl ? '═' : '─', v = dbl ? '║' : '│';
            for (int c = c0 + 1; c < c1; c++) { Put(r0, c, h.ToString(), fg); Put(r1, c, h.ToString(), fg); }
            for (int r = r0 + 1; r < r1; r++) { Put(r, c0, v.ToString(), fg); Put(r, c1, v.ToString(), fg); }
            Put(r0, c0, dbl ? "╔" : "┌", fg);
            Put(r0, c1, dbl ? "╗" : "┐", fg);
            Put(r1, c0, dbl ? "╚" : "└", fg);
            Put(r1, c1, dbl ? "╝" : "┘", fg);
        }

        public void Shadow(int r0, int c0, int r1, int c1)
        {
            for (int r = r0 + 1; r <= r1 + 1 && r < Rows; r++)
                for (int c = c1 + 1; c <= c1 + 2 && c < Cols; c++) { Bg[r, c] = UiColor.Black; Fg[r, c] = UiColor.DarkGray; }
            for (int c = c0 + 2; c <= c1 + 2 && c < Cols; c++)
                if (r1 + 1 < Rows) { Bg[r1 + 1, c] = UiColor.Black; Fg[r1 + 1, c] = UiColor.DarkGray; }
        }
    }

    /// <summary>
    /// The Award 6.00PG setup program as a state machine over a SetupScreen: main menu, pages, submenus, Item Help,
    /// option and number pop-ups, Y/N prompts. Draw() gives the 80x25 screen; the window only shows it and passes keys.
    /// </summary>
    public sealed class SetupScreenUi
    {
        private sealed class Level
        {
            public int Page;
            public int Sel;
            public int Top;
        }

        private enum Popup { None, Options, Number, Confirm, Message }

        private SetupScreen model;
        private readonly List<Level> stack = new List<Level>();

        // pop-up state
        private Popup popup;
        private ScreenItem popItem;
        private List<int> popValues;
        private int popSel, popTop;
        private string popText = "";
        private Action popYes;

        private const int ListTop = 3, ListRows = 18;

        private ScreenItem extension;
        private ScreenItem tabRoot;
        private int tabIndex;
        private void OpenTab(int index)
        {
            if (tabRoot==null || index<0 || index>=tabRoot.Extension.Count) return;
            parents.Clear();
            tabIndex=index;
            extension=tabRoot.Extension[index];
            firstVisible=cursorRow=0;
            AwardSettle();
        }

        public void SelectExtensionTab(string path)
        {
            if (tabRoot!=null && extension!=null && !Choosing && !string.IsNullOrEmpty(path))
                OpenTab(tabRoot.Extension.FindIndex(t=>t.ExtensionPath==path ||
                    path.StartsWith(t.ExtensionPath+"/",StringComparison.Ordinal)));
        }
        private Dictionary<ScreenItem,int> staged;
        private readonly Stack<Tuple<ScreenItem,int,int>> parents = new Stack<Tuple<ScreenItem,int,int>>();
        private int firstVisible;
        public ScreenItem ExtensionPage => extension;
        public bool HasExtensionTabs => extension!=null && tabRoot!=null;
        /// <summary>The open extension page uses the Award-style renderer (Award keys; Esc keeps the values).</summary>
        public bool ExtensionAwardStyle => extension!=null && award;
        public ScreenItem ExtensionSelection => extension?.Extension[cursorRow];
        public bool Choosing => extension != null && (award ? awardPopup != 0 : pendingChoice >= 0);
        public void SelectExtension(int index)
        {
            cursorRow = Math.Max(0,Math.Min(index,extension.Extension.Count-1));
            if (award) { AwardEnsure(); return; }
            int oldTop=firstVisible, space=22;
            firstVisible=cursorRow;
            while (true)
            {
                space-=extension.Extension[firstVisible].ExtensionGap ? 2 : 1;
                if (space<0) { firstVisible++; break; }
                if (firstVisible==0 || firstVisible<=oldTop) break;
                firstVisible--;
            }
        }
        private int cursorRow;
        private int pendingChoice = -1;
        private bool replaceNumber;
        public bool PopupOpen { get { return popup != Popup.None || extension != null; } }

        public void ClosePopup() { popup = Popup.None; extension = null; awardPopup = 0; }

        #region Model

        /// <summary>Shows a (re)loaded model; keepState keeps the page path, selection and CMOS values.</summary>
        public void SetModel(SetupScreen m, bool keepState)
        {
            extension = null;
            if (keepState && model != null)
            {
                Array.Copy(model.Cmos, m.Cmos, m.Cmos.Length);
                m.UpdateLinks();
            }
            if (!keepState || model == null) Marked.Clear(); else PruneMarks(m);
            model = m;
            if (!keepState || stack.Count == 0) { stack.Clear(); stack.Add(new Level { Page = model.MainPage }); }
            while (stack.Count > 1 && !model.Items.Any(i => i.Page == Current.Page)) stack.RemoveAt(stack.Count - 1);
            if (!model.Items.Any(i => i.Page == Current.Page)) GoTo(model.MainPage);
            else if (!ValidPath())
            {
                var previous = Current;
                GoTo(previous.Page);
                Current.Sel = previous.Sel;
                Current.Top = previous.Top;
            }
            popup = Popup.None;
            Clamp(OnMain ? model.Lines(Current.Page).Count : Rows(Current.Page).Count);
        }

        private bool ValidPath()
        {
            int root = stack[0].Page;
            if (!model.IsMenu(root) && !model.Tabs.Any(t => t.Page == root)) return false;
            for (int k = 1; k < stack.Count; k++)
                if (!model.Items.Any(i => i.Page == stack[k - 1].Page && i.OpensPage &&
                    i.Target == stack[k].Page && (model.ShowHidden || !i.Invisible && !i.NeedsCtrlF1))) return false;
            return true;
        }

        public SetupScreen Model { get { return model; } }

        /// <summary>Marked records (Space), for actions on several items at once; kept across pages and reloads.</summary>
        public HashSet<int> Marked { get; } = new HashSet<int>();

        /// <summary>Marks or unmarks the selected line's item (not on the main menu); false when nothing to mark.</summary>
        public bool ToggleMark()
        {
            if (model == null || OnMain) return false;
            var line = SelectedLine();
            if (line == null) return false;
            var it = line.Items.FirstOrDefault(i => !i.NameIsCode) ?? line.Item;
            if (!Marked.Remove(it.Offset)) Marked.Add(it.Offset);
            return true;
        }

        /// <summary>Compaction can put another record at a marked offset.
        /// Drop uncertain marks instead of applying a batch edit to a replacement.</summary>
        private void PruneMarks(SetupScreen next)
        {
            Marked.RemoveWhere(o =>
            {
                var previous = model.Items.FirstOrDefault(i => i.Offset == o);
                var current = next.Items.FirstOrDefault(i => i.Offset == o);
                return previous == null || current == null || previous.NameWord != current.NameWord ||
                    previous.Name != current.Name || previous.CmosIndex != current.CmosIndex ||
                    previous.Mask != current.Mask || previous.Target != current.Target || previous.Page != current.Page;
            });
        }

        /// <summary>The page on screen.</summary>
        public int Page { get { return Current.Page; } }

        private Level Current { get { return stack[stack.Count - 1]; } }
        public bool OnMain { get { return model.IsMenu(Current.Page); } }

        /// <summary>Display rows of a page: a line, or null for a blank row.</summary>
        private List<ScreenLine> Rows(int page)
        {
            var rows = new List<ScreenLine>();
            foreach (var l in model.Lines(page))
            {
                if (l.Gap && rows.Count > 0) rows.Add(null);
                rows.Add(l);
            }
            return rows;
        }

        public ScreenLine SelectedLine()
        {
            if (OnMain)
            {
                var entries = model.Lines(Current.Page);
                return Current.Sel >= 0 && Current.Sel < entries.Count ? entries[Current.Sel] : null;
            }
            var rows = Rows(Current.Page);
            return Current.Sel >= 0 && Current.Sel < rows.Count ? rows[Current.Sel] : null;
        }

        #endregion

        #region Drawing

        private byte Normal => model.Palette[0];
        private byte Highlight => model.Palette[1];
        private byte Selection => model.Palette[2];
        private byte Warning => model.Palette[3];
        private byte MenuBar => model.Palette[4];
        private byte Help => model.Palette[5];
        private byte ShowOnly => model.Palette[6];
        private byte ActiveTab => model.Palette[7];
        private byte ValueColor => model.StockTabs ? Normal : Highlight;
        // What the setup code of the boards gives these parts (read from the screens it draws: Abit NF7 and AN7, DFI, EPoX and
        // two ASUS A7N8X). The classic setups and the ASUS ones differ; a converted setup has the frame, title and tab bar of the ASUS ones
        // (from the tab code), except when an earlier version converted it.
        private byte TitleColor => model.StockLook ? Warning : Normal;
        private byte FrameColor => model.StockLook ? Normal : Warning;
        private byte BarColor => model.StockLook ? MenuBar : Normal;
        private byte BarTabColor => model.StockLook ? ActiveTab : (byte)(Normal << 4 | Normal >> 4);

        /// <summary>The screen as the BIOS would draw it now.</summary>
        public SetupText Draw()
        {
            var s = NewText();
            if (extension != null && award) return DrawAward();
            if (extension != null)
            {
                s.Box(0,0,23,79,Normal,false);
                s.Put(0,0,"┌"+new string('─',78)+"┐",MenuBar);
                s.Fill(24,0,24,79,Help);
                var root=parents.Count==0 ? extension : parents.Last().Item1;
                if (tabRoot==null) s.Center(0,1,78," "+root.Name+" ",MenuBar);
                else
                {
                    s.Fill(0,0,0,79,MenuBar);
                    int column=1;
                    foreach (var tab in tabRoot.Extension)
                    {
                        s.Put(0,column," "+tab.Name+" ",tab==root ? ActiveTab : MenuBar);
                        column+=tab.Name.Length+2;
                    }
                }
                for (int line=1;line<=22;line++) s.Put(line,55,"│",Normal);
                s.Put(23,55,"┴",Normal);
                s.Put(2,55,"├"+new string('─',23)+"┤",Normal);
                s.Put(1,63,"Item Help",Help);
                var selected=ExtensionSelection;
                string fullName=selected.Name.PadRight(41);
                s.Put(3,57,fullName.Substring(0,21),Highlight);
                s.Put(4,57,fullName.Substring(21,20),Highlight);
                byte[] help=System.Text.Encoding.UTF8.GetBytes(selected.Help ?? "");
                int pos=0,helpRow=7;
                foreach (int length in SetupScreen.HelpLengths(help))
                {
                    var text=new string(help.Skip(pos).Take(length).Where(b=>b!=10)
                        .Select(b=>b<32 || b>126 ? '?' : (char)b).ToArray());
                    s.Put(helpRow++,57,text,Help);
                    pos+=length;
                }
                int lastVisible=firstVisible-1;
                for (int i=firstVisible,r=0; i<extension.Extension.Count; i++)
                {
                    var item = extension.Extension[i];
                    r+=item.ExtensionGap ? 2 : 1;
                    if (r>22) break;
                    lastVisible=i;
                    s.Put(r,3,item.ExtensionLabel,Normal,27);
                    if (item.ExtensionCurrent)
                        s.PutReading(r,30,item.ExtensionCurrentPlaceholder,Normal);
                    string value=item.Placeholder ? "" : item.Extension!=null ? "[Press Enter]" :
                        item.ExtensionNumber ? item.Number(i==cursorRow && Choosing ? pendingChoice : staged[item]) :
                        staged[item] > item.Max ? "(unassigned)" : item.Options[staged[item]];
                    value=value.Substring(0,Math.Min(22,value.Length)).TrimEnd();
                    if (!item.Placeholder && item.Extension==null)
                    {
                        s.Put(r,30,"[",Normal);
                        s.Put(r,31+Math.Max(1,value.Length),"]",Normal);
                    }
                    s.Put(r,31,value,i!=cursorRow ? ValueColor : Choosing && item.ExtensionNumber ? Highlight : Selection,Math.Max(1,value.Length));
                }
                if (parents.Count>0 || tabRoot!=null) s.Put(23,3,extension.Name,Highlight,41);
                if (firstVisible>0) s.Put(23,74,"↑",Highlight);
                if (lastVisible+1<extension.Extension.Count) s.Put(23,76,"↓",Highlight);
                if (tabRoot!=null) s.Put(24,0,"Left/Right Tab   Up/Down Select   +/- Change   Enter Edit   F5 Stage   Esc Back",Help);
                else s.Put(24,3,extension.ExtensionPicker
                    ? "Up/Down Select   Left/Right Change   Enter List/Type   F5 Stage   Esc Back"
                    : "Up/Down Select   Left/Right Change   Enter Stage   Esc Cancel",Help);
                if (Choosing && ExtensionSelection.ExtensionNumber)
                    s.Put(23,3,"Type 0-"+ExtensionSelection.Number(ExtensionSelection.Max)+"   Backspace Delete digit   Enter OK   Esc Cancel",Highlight);
                else if (pendingChoice >= 0)
                {
                    var options = extension.Extension[cursorRow].Options;
                    int count = Math.Min(12, options.Count);
                    int top = Math.Max(0, Math.Min(pendingChoice-5,options.Count-count));
                    s.Box(5,20,6+count,53,Normal,false);
                    for (int i=0; i<count; i++)
                    {
                        bool active = top+i == pendingChoice;
                        s.Put(6+i,22,options[top+i].PadRight(30),active ? Selection : Normal);
                    }
                }
                return s;
            }
            if (OnMain) DrawMain(s); else DrawPage(s);
            switch (popup)
            {
                case Popup.Options: DrawOptions(s); break;
                case Popup.Number: DrawNumber(s); break;
                case Popup.Confirm:
                case Popup.Message: DrawConfirm(s); break;
            }
            return s;
        }

        /// <summary>First row of the main menu's lines: the BIOS centres up to 7 with a blank row between them.</summary>
        private static int MenuTop(int left) => left <= 7 ? 10 - left : 3;

        private void DrawMain(SetupText s)
        {
            var entries = model.Lines(Current.Page);
            Clamp(entries.Count);
            int left = (entries.Count + 1) / 2;
            int step = left <= 7 ? 2 : 1;
            int top = MenuTop(left);
            int sep = left <= 7 ? 17 : Math.Min(19, top + left + 1);

            s.Fill(0, 0, 24, 79, Normal);
            s.Center(0, 0, 79, model.Header, TitleColor);
            s.Box(1, 0, sep + 5, 79, FrameColor, true);
            s.Fill(2, 1, sep + 4, 78, Normal);
            s.Put(1, 40, "╤", FrameColor);
            for (int r = 2; r < sep; r++) s.Put(r, 40, "│", FrameColor);
            s.Put(sep, 0, "╟" + new string('─', 78) + "╢", FrameColor);
            s.Put(sep, 40, "┴", FrameColor);
            s.Put(sep + 3, 0, "╟" + new string('─', 78) + "╢", FrameColor);
            for (int k = 0; k < entries.Count; k++)
            {
                var it = entries[k].Item;
                int col = k < left ? 3 : 43;
                int row = top + (k < left ? k : k - left) * step;
                if (row >= sep) continue;
                string text = (it.OpensPage || it.Extension != null ? "► " : "  ") + SetupText.FromBios(entries[k].Label);
                bool sel = k == Current.Sel && popup != Popup.Options;
                // the BIOS marks the text only, the bar (SelectionBar) fills this half of the menu
                s.Put(row, col, text, sel ? Selection : Highlight, 35);
                if (sel && model.SelectionBar) s.Paint(row, k < left ? 1 : 41, k < left ? 39 : 78, Selection);
            }

            s.Put(sep + 1, 2, "Esc : Quit", Normal);
            s.Put(sep + 1, 42, "\u2191 \u2193 \u2192 \u2190   : Select Item", Normal);
            s.Put(sep + 2, 2, "F10 : Save & Exit Setup", Normal);
            var cur = SelectedLine();
            s.Center(sep + 4, 1, 78, cur != null ? SetupText.FromBios(FirstLine(cur.Item.Help)) : "", Highlight);
        }

        private void DrawPage(SetupText s)
        {
            var rows = Rows(Current.Page);
            Clamp(rows.Count);
            if (Current.Sel < Current.Top) Current.Top = Current.Sel;
            if (Current.Sel >= Current.Top + ListRows) Current.Top = Current.Sel - ListRows + 1;

            s.Fill(0, 0, 0, 79, TitleColor);
            s.Fill(1, 0, 1, 79, BarColor);
            s.Center(0, 0, 79, model.Header, TitleColor);
            if (model.Tabbed && stack.Count == 1) DrawTabs(s);
            else s.Center(1, 0, 79, SetupText.FromBios(model.Title(Current.Page)), BarColor);
            // the classic setups have double lines around the page
            bool twice = !model.StockLook;
            s.Box(2, 0, 22, 79, FrameColor, twice);
            s.Fill(3, 1, 21, 78, Normal);
            s.Fill(23, 0, 24, 79, TitleColor);
            s.Put(2, 54, twice ? "╤" : "┬", FrameColor);
            for (int r = 3; r <= 21; r++) s.Put(r, 54, "│", FrameColor);
            s.Put(22, 54, twice ? "╧" : "┴", FrameColor);
            s.Put(4, 54, "├" + new string('─', 24) + (twice ? "╢" : "┤"), FrameColor);
            s.Center(3, 56, 78, "Item Help", FrameColor);
            s.Put(23, 2, "↑↓→←:Move  Enter:Select  +/-/PU/PD:Value  F10:Save  ESC:Exit  F1:General Help", TitleColor);
            s.Put(24, 2, "  F5: Previous Values     F6: Fail-Safe Defaults     F7: Optimized Defaults", TitleColor);

            for (int k = 0; k < ListRows && Current.Top + k < rows.Count; k++)
            {
                var line = rows[Current.Top + k];
                if (line == null) continue;
                int r = ListTop + k;
                bool sel = Current.Top + k == Current.Sel;
                var it = line.Item;
                if (it.OpensPage || it.Extension != null) s.Put(r, 1, "►", Normal);
                if (line.Items.Any(i => Marked.Contains(i.Offset))) s.Put(r, 2, "•", Highlight);
                string label = SetupText.FromBios(line.Label);
                bool hidden = line.Items.All(i => i.Invisible || i.NeedsCtrlF1);
                int width = it.CmosIndex == 0xFD && !it.OpensPage && model.LineValue(line).Length == 0 ? 50 : 27; // label lines
                s.Put(r, 3, label, hidden || !line.Selectable ? ShowOnly : Normal, Math.Min(width, Math.Max(label.Length, 1)));
                int iw;
                string value = SetupText.FromBios(model.LineValue(line));
                model.CurrentReadings.TryGetValue(it.Offset,out var reading);
                if (model.InlineValues.TryGetValue(it.Offset, out iw))
                    s.PutReading(r,31,reading ?? new string('?', iw - 2),hidden || !line.Selectable ? ShowOnly : Normal);
                else if (reading!=null) value=reading;
                bool ro = !line.Selectable;
                string field = ro ? value : "[" + value + "]";
                if (ro && value.Length == 0) field = "";
                if (sel)
                {
                    // ASUS changes the label's colour too, and has nothing else for lines without a value
                    if (field.Length == 0 || model.StockTabs) s.Put(r, 3, label, model.StockTabs ? Highlight : Selection, Math.Min(width, Math.Max(label.Length, 1)));
                    if (field.Length > 0) s.Put(r, 31, field, Selection, Math.Min(24, field.Length));
                    // date and time: several fields in a row, only one of them is marked
                    if (model.SelectionBar && (it.Flags & 0x40) == 0) s.Paint(r, 1, 51, Selection);
                }
                else s.Put(r, 31, field, hidden || ro ? ShowOnly : ValueColor, Math.Min(24, field.Length));
            }
            if (Current.Top > 0) s.Put(ListTop, 53, "↑", Help);
            if (Current.Top + ListRows < rows.Count) s.Put(ListTop + ListRows - 1, 53, "↓", Help);

            s.Put(5, 57, "Menu Level   " + new string('►', Math.Max(1, stack.Count - 1)), Help);
            var cur = SelectedLine();
            if (cur != null)
            {
                int r = 7;
                foreach (var l in Wrap(SetupText.FromBios(cur.Item.Help), 21))
                {
                    if (r > 20) break;
                    s.Put(r++, 57, l, Help);
                }
            }
        }

        /// <summary>Tab bar of a tabbed setup (ASUS): the current tab highlighted; Left/Right switch tabs.</summary>
        private void DrawTabs(SetupText s)
        {
            int col = 1;
            var cur = model.TabOf(stack[0].Page);
            foreach (var t in model.Tabs)
            {
                string text = " " + SetupText.FromBios(t.Label).Trim() + " ";
                if (col + text.Length > 79) break;
                bool sel = cur != null && cur.Page == t.Page;
                s.Put(1, col, text, sel ? BarTabColor : BarColor, text.Length);
                col += text.Length + (model.ClassicTabs ? 0 : 1);
            }
        }

        private void DrawOptions(SetupText s)
        {
            var it = popItem;
            var texts = popValues.Select(v => SetupText.FromBios(OptionText(it, v)).TrimEnd()).ToList();
            string title = SetupText.FromBios(it.Name).Trim();
            int inner = Math.Max(Math.Max(texts.Count == 0 ? 0 : texts.Max(t => t.Length) + 10, title.Length + 4), 30);
            int visible = Math.Min(12, texts.Count);
            int w = inner + 2, h = visible + 5;
            int c0 = Math.Max(0, (80 - w) / 2), r0 = Math.Max(1, (25 - h) / 2);
            int c1 = c0 + w - 1, r1 = r0 + h - 1;
            s.Box(r0, c0, r1, c1, Help, false);
            s.Shadow(r0, c0, r1, c1);
            s.Center(r0, c0 + 1, c1 - 1, " " + title + " ", Normal);
            if (popSel < popTop) popTop = popSel;
            if (popSel >= popTop + visible) popTop = popSel - visible + 1;
            for (int k = 0; k < visible; k++)
            {
                int i = popTop + k;
                string dots = texts[i].PadRight(inner - 5, '.');
                // the mark is the cursor, nothing else changes
                s.Put(r0 + 1 + k, c0 + 1, " " + dots + "[" + (i == popSel ? "■" : " ") + "] ", Help, inner);
            }
            if (popTop > 0) s.Put(r0 + 1, c1, "↑", Help);
            if (popTop + visible < texts.Count) s.Put(r0 + visible, c1, "↓", Help);
            s.Put(r0 + visible + 1, c0, "├" + new string('─', w - 2) + "┤", Help);
            s.Center(r0 + visible + 2, c0 + 1, c1 - 1, "↑↓:Move ENTER:Accept", Help);
            s.Center(r0 + visible + 3, c0 + 1, c1 - 1, "ESC:Abort", Help);
        }

        internal static int DigitValue(char ch, bool hex)
        {
            ch = char.ToUpperInvariant(ch);
            if (ch >= '0' && ch <= '9') return ch - '0';
            return hex && ch >= 'A' && ch <= 'F' ? ch - 'A' + 10 : -1;
        }

        private void DrawNumber(SetupText s)
        {
            var it = popItem;
            string title = SetupText.FromBios(it.Name).Trim();
            int w = Math.Max(40, title.Length + 6), h = 6;
            int c0 = (80 - w) / 2, r0 = 9, c1 = c0 + w - 1, r1 = r0 + h - 1;
            s.Box(r0, c0, r1, c1, Help, false);
            s.Shadow(r0, c0, r1, c1);
            s.Center(r0, c0 + 1, c1 - 1, " " + title + " ", Normal);
            s.Center(r0 + 1, c0 + 1, c1 - 1, string.Format("Min= {0}   Max= {1}", it.Number(it.Min), it.Number(it.Max)), Help);
            s.Put(r0 + 3, c0 + 3, it.HexInput ? "Key in a HEX number : " : "Key in a DEC number : ", Help);
            s.Put(r0 + 3, c0 + 25, popText.PadRight(6), Selection);
            s.Center(r0 + 4, c0 + 1, c1 - 1, "ENTER:Accept  ESC:Abort", Help);
        }

        private void DrawConfirm(SetupText s)
        {
            string text = popText + (popup == Popup.Confirm ? " (Y/N)? N" : "");
            int w = Math.Min(76, Math.Max(36, text.Length + 6)), h = 3;
            int c0 = (80 - w) / 2, r0 = 11, c1 = c0 + w - 1, r1 = r0 + h - 1;
            s.Box(r0, c0, r1, c1, Selection, false);
            s.Shadow(r0, c0, r1, c1);
            s.Center(r0 + 1, c0 + 1, c1 - 1, text, Selection);
        }

        private static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int n = s.IndexOf('\n');
            return n >= 0 ? s.Substring(0, n) : s;
        }

        private static IEnumerable<string> Wrap(string text, int width)
        {
            foreach (var para in (text ?? "").Split('\n'))
            {
                var words = para.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string line = "";
                foreach (var w0 in words)
                {
                    string w = w0;
                    while (w.Length > width)
                    {
                        if (line.Length > 0) { yield return line; line = ""; }
                        yield return w.Substring(0, width);
                        w = w.Substring(width);
                    }
                    if (line.Length == 0) line = w;
                    else if (line.Length + 1 + w.Length <= width) line += " " + w;
                    else { yield return line; line = w; }
                }
                yield return line;
            }
        }

        private string OptionText(ScreenItem it, int v)
        {
            int k = v - it.Min;
            return it.Options.Count > 0 ? (k >= 0 && k < it.Options.Count ? it.Options[k] : v.ToString()) : v.ToString();
        }

        private void Clamp(int count)
        {
            var l = Current;
            if (count == 0) { l.Sel = 0; l.Top = 0; return; }
            if (l.Sel >= count) l.Sel = count - 1;
            if (l.Sel < 0) l.Sel = 0;
            if (OnMain) return;
            var rows = Rows(l.Page);
            if (!CanSelect(rows[l.Sel]))
            {
                int k = NextSelectable(rows, l.Sel, 1, false);
                if (k < 0) k = NextSelectable(rows, l.Sel, -1, false);
                if (k >= 0) l.Sel = k;
            }
        }

        /// <summary>Editor mode: the cursor also stops on show-only lines, labels and hidden items, so they can be edited.</summary>
        public bool EditMode { get; set; }

        private bool CanSelect(ScreenLine l) { return l != null && (l.Selectable || EditMode); }

        private int NextSelectable(List<ScreenLine> rows, int from, int dir, bool skipSelf)
        {
            int n = rows.Count;
            for (int i = skipSelf ? 1 : 0; i <= n; i++)
            {
                int k = from + dir * i;
                if (k < 0 || k >= n) return -1;
                if (CanSelect(rows[k])) return k;
            }
            return -1;
        }

        /// <summary>Record details of the selected line.</summary>
        public string InfoText()
        {
            var line = SelectedLine();
            if (line == null) return "";
            var parts = line.Items.Select(it =>
            {
                string cmos = it.CmosIndex == 0xFD ? (it.OpensPage ? "opens page " + it.Target : "action/info line") :
                    !UpperCmos.IsReal(it.CmosIndex) ? string.Format("virtual {0:X2}h", it.CmosIndex) :
                    string.Format("CMOS {0:X2}h mask {1}", it.CmosIndex, it.Mask > 0xFF ? it.Mask.ToString("X4") + "h" : it.Mask.ToString("X2") + "h");
                string val = it.IsEntry ? "" : string.Format(", value {0} (range {1}-{2}, optimized {3}, fail-safe {4})", model.Value(it), it.Min, it.Max,
                    (it.Optimized & it.Mask) >> it.Shift, (it.FailSafe & it.Mask) >> it.Shift);
                string text = string.Format("F000:{0:X4}  {1}{2}, row key {3}, flags {4:X4}h", it.Offset, cmos, val, it.Row, it.Flags);
                foreach (var k in model.ParentLinks(it)) text += Environment.NewLine + "  depends on: " + model.LinkText(k) + (it.Disabled ? " - greyed now" : "");
                int kids = model.Links.Where(k => k.Parent == it.Offset).Sum(k => k.Children.Count);
                if (kids > 0) text += string.Format("{0}  parent of {1} item{2}", Environment.NewLine, kids, kids == 1 ? "" : "s");
                return text;
            });
            return string.Join(Environment.NewLine, parts);
        }

        #endregion

        #region Keys

        /// <summary>Handles a key; digit is the character for UiKey.Digit.</summary>
        public void Key(UiKey key, char digit = '0')
        {
            if (model == null) return;
            if (extension != null && award) { AwardKey(key, digit); return; }
            if (extension != null)
            {
                var selected = ExtensionSelection;
                if (pendingChoice >= 0)
                {
                    if (selected.ExtensionNumber)
                    {
                        if (key==UiKey.Back) { pendingChoice/=selected.HexInput ? 16 : 10; replaceNumber=false; }
                        if (key==UiKey.Digit && DigitValue(digit,selected.HexInput)>=0)
                        {
                            int next=(replaceNumber ? 0 : pendingChoice*(selected.HexInput ? 16 : 10))+DigitValue(digit,selected.HexInput);
                            if (next<=selected.Max) { pendingChoice=next; replaceNumber=false; }
                        }
                    }
                    else
                    {
                        if (key == UiKey.Up) pendingChoice = Math.Max(0,pendingChoice-1);
                        if (key == UiKey.Down) pendingChoice = Math.Min(selected.Max,pendingChoice+1);
                    }
                    if (key == UiKey.Enter) staged[selected] = pendingChoice;
                    if (key == UiKey.Enter || key == UiKey.Escape) pendingChoice = -1;
                    return;
                }
                if (tabRoot!=null)
                {
                    if (key==UiKey.Left || key==UiKey.Right)
                    {
                        OpenTab(tabIndex+(key==UiKey.Left ? -1 : 1));
                        return;
                    }
                    if (key==UiKey.Plus) key=UiKey.Right;
                    if (key==UiKey.Minus) key=UiKey.Left;
                }
                if (key==UiKey.Escape && parents.Count>0)
                {
                    var previous=parents.Pop();
                    extension=previous.Item1;
                    cursorRow=previous.Item2;
                    firstVisible=previous.Item3;
                    return;
                }
                if (key==UiKey.Enter && selected.Extension!=null)
                {
                    parents.Push(Tuple.Create(extension,cursorRow,firstVisible));
                    extension=selected;
                    firstVisible=cursorRow=0;
                    return;
                }
                if (!selected.Placeholder && extension.ExtensionPicker && key == UiKey.Enter)
                {
                    replaceNumber=true;
                    pendingChoice = !selected.ExtensionNumber && staged[selected] > selected.Max ? 0 : staged[selected];
                    return;
                }
                if (key == UiKey.Up || key == UiKey.Down)
                    SelectExtension(cursorRow + (key == UiKey.Up ? -1 : 1));
                if (!selected.Placeholder && selected.Extension==null && (key == UiKey.Left || key == UiKey.Right))
                {
                    int max = extension.Extension[cursorRow].Max;
                    int v = staged[selected];
                    staged[selected] = key == UiKey.Left ? (v <= 0 || v > max ? max : v-1) : (v >= max ? 0 : v+1);
                }
                bool stage = key == (extension.ExtensionPicker ? UiKey.F5 : UiKey.Enter);
                if (stage)
                    foreach (var pair in staged) model.SetValue(pair.Key,pair.Value);
                if (stage || key == UiKey.Escape) extension = null;
                return;
            }
            if (popup == Popup.Options) OptionsKey(key);
            else if (popup == Popup.Number) NumberKey(key, digit);
            else if (popup == Popup.Confirm) ConfirmKey(key);
            else if (popup == Popup.Message) popup = Popup.None;
            else if (OnMain) MainKey(key);
            else PageKey(key);
        }

        private void MainKey(UiKey key)
        {
            var entries = model.Lines(Current.Page);
            int n = entries.Count, left = (n + 1) / 2;
            var l = Current;
            switch (key)
            {
                case UiKey.Up: l.Sel = l.Sel > 0 ? l.Sel - 1 : n - 1; break;
                case UiKey.Down: l.Sel = l.Sel < n - 1 ? l.Sel + 1 : 0; break;
                // both go to the other half
                case UiKey.Right:
                case UiKey.Left: if (l.Sel >= left) l.Sel -= left; else if (l.Sel + left < n) l.Sel += left; break;
                case UiKey.Enter: Enter(entries.Count > 0 ? entries[l.Sel] : null); break;
                case UiKey.Escape: Confirm("Quit Without Saving", () => Status("Quit without saving: nothing to do in the emulator.")); break;
                case UiKey.F10: Confirm("SAVE to CMOS and EXIT", () => Status("The emulator keeps its values only in this window.")); break;
            }
        }

        private void PageKey(UiKey key)
        {
            var rows = Rows(Current.Page);
            var l = Current;
            var line = SelectedLine();
            switch (key)
            {
                case UiKey.Up:
                {
                    int k = NextSelectable(rows, l.Sel, -1, true);
                    if (k < 0) k = NextSelectable(rows, rows.Count - 1, -1, false);
                    if (k >= 0) l.Sel = k;
                    break;
                }
                case UiKey.Down:
                {
                    int k = NextSelectable(rows, l.Sel, 1, true);
                    if (k < 0) k = NextSelectable(rows, 0, 1, false);
                    if (k >= 0) l.Sel = k;
                    break;
                }
                case UiKey.Enter: Enter(line); break;
                case UiKey.Left: case UiKey.Right:
                    if (model.Tabbed && stack.Count == 1) SwitchTab(key == UiKey.Right ? 1 : -1);
                    break;
                case UiKey.Escape:
                    if (model.Tabbed && stack.Count == 1) Confirm("Quit Without Saving", () => Status("Quit without saving: nothing to do in the emulator."));
                    else Back();
                    break;
                case UiKey.Plus: case UiKey.PageUp: StepValue(line, 1); break;
                case UiKey.Minus: case UiKey.PageDown: StepValue(line, -1); break;
                case UiKey.F6: Confirm("Load Fail-Safe Defaults", () => { model.LoadDefaults(true); Status("Fail-safe defaults loaded."); }); break;
                case UiKey.F7: Confirm("Load Optimized Defaults", () => { model.LoadDefaults(false); Status("Optimized defaults loaded."); }); break;
                case UiKey.F10: Confirm("SAVE to CMOS and EXIT", () => Status("The emulator keeps its values only in this window.")); break;
            }
        }

        /// <summary>The value can be changed here: not show-only; an item greyed by its parent only in the editor view.</summary>
        private bool Editable(ScreenItem i) { return (i.Flags & 0x0004) == 0 && (!i.Disabled || EditMode); }

        private void StepValue(ScreenLine line, int dir)
        {
            if (line == null) return;
            var it = line.Items.FirstOrDefault(i => Editable(i) && !i.IsEntry);
            if (it == null) return;
            model.Step(it, dir);
        }

        private void Enter(ScreenLine line)
        {
            if (line == null) return;
            var it = line.Items.FirstOrDefault(Editable);
            if (it == null) return;
            if (it.Extension != null)
            {
                extension = it;
                pendingChoice = -1;
                cursorRow = 0;
                parents.Clear();
                firstVisible=0;
                staged = it.Controls().ToDictionary(x=>x,model.Value);
                tabRoot=it.ExtensionTabbed ? it : null;
                award=it.ExtensionAward;
                awardLaunch=it;
                awardPopup=0;
                OpenTab(0);
                AwardSettle();
                return;
            }
            if (it.OpensPage)
            {
                if (!model.Items.Any(i => i.Page == it.Target))
                {
                    Message(string.Format("Page {0} has no item records (drawn by BIOS code).", it.Target));
                    return;
                }
                stack.Add(new Level { Page = it.Target });
                Clamp(OnMain ? model.Lines(Current.Page).Count : Rows(Current.Page).Count);
                return;
            }
            if (it.IsEntry)
            {
                string name = SetupText.FromBios(it.Name).Trim();
                if (name.IndexOf("Fail", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0)
                    Confirm(name, () => { model.LoadDefaults(true); Status("Fail-safe defaults loaded."); });
                else if (name.IndexOf("Default", StringComparison.OrdinalIgnoreCase) >= 0)
                    Confirm(name, () => { model.LoadDefaults(false); Status("Optimized defaults loaded."); });
                else if (name.Length > 0)
                    Confirm(name, () => Status("'" + name + "' is done by BIOS code; nothing to do in the emulator."));
                return;
            }
            if (line.Items.Count > 1) return; // date/time fields: +/- only
            popItem = it;
            if (it.Options.Count > 0)
            {
                popValues = model.Choices(it);
                if (popValues.Count == 0) return;
                popSel = Math.Max(0, popValues.IndexOf(model.Value(it)));
                popTop = 0;
                popup = Popup.Options;
            }
            else
            {
                popText = "";
                popup = Popup.Number;
            }
        }

        private void SwitchTab(int dir)
        {
            var cur = model.TabOf(stack[0].Page);
            int k = cur != null ? model.Tabs.IndexOf(cur) : 0;
            k = (k + dir + model.Tabs.Count) % model.Tabs.Count;
            stack.Clear();
            stack.Add(new Level { Page = model.Tabs[k].Page });
            Clamp(Rows(Current.Page).Count);
            var rows = Rows(Current.Page);
            int first = NextSelectable(rows, 0, 1, false);
            if (first >= 0) Current.Sel = first;
        }

        private void Back()
        {
            if (stack.Count > 1)
            {
                stack.RemoveAt(stack.Count - 1);
            }
        }

        private void OptionsKey(UiKey key)
        {
            int n = popValues.Count;
            switch (key)
            {
                case UiKey.Up: popSel = popSel > 0 ? popSel - 1 : n - 1; break;
                case UiKey.Down: popSel = popSel < n - 1 ? popSel + 1 : 0; break;
                case UiKey.PageUp: popSel = Math.Max(0, popSel - 12); break;
                case UiKey.PageDown: popSel = Math.Min(n - 1, popSel + 12); break;
                case UiKey.Home: popSel = 0; break;
                case UiKey.End: popSel = n - 1; break;
                case UiKey.Enter: model.SetValue(popItem, popValues[popSel]); popup = Popup.None; break;
                case UiKey.Escape: popup = Popup.None; break;
            }
        }

        private void NumberKey(UiKey key, char digit)
        {
            int kind = popItem.Flags >> 8;
            int digits = popItem.HexInput || kind == 3 ? 2 : kind == 11 ? 3 : 5;
            if (key == UiKey.Digit && popText.Length < digits && DigitValue(digit, popItem.HexInput) >= 0) popText += char.ToUpperInvariant(digit);
            else if (key == UiKey.Back && popText.Length > 0) popText = popText.Substring(0, popText.Length - 1);
            else if (key == UiKey.Escape) popup = Popup.None;
            else if (key == UiKey.Enter)
            {
                int v;
                if (int.TryParse(popText, popItem.HexInput ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v))
                {
                    if (v < popItem.Min || v > popItem.Max)
                    {
                        popText = "";
                        Status(string.Format("{0} is out of range {1}-{2}.", v, popItem.Min, popItem.Max));
                        return;
                    }
                    model.SetValue(popItem, v);
                }
                popup = Popup.None;
            }
        }

        private void ConfirmKey(UiKey key)
        {
            if (key == UiKey.Yes)
            {
                popup = Popup.None;
                var a = popYes;
                popYes = null;
                if (a != null) a();
            }
            else if (key == UiKey.No || key == UiKey.Escape || key == UiKey.Enter) popup = Popup.None;
        }

        private void Confirm(string text, Action yes)
        {
            popText = text;
            popYes = yes;
            popup = Popup.Confirm;
        }

        private void Message(string text)
        {
            popText = text;
            popup = Popup.Message;
        }

        /// <summary>Message for the status line (set by actions; the window shows and clears it).</summary>
        public string StatusText { get; set; }

        private void Status(string text)
        {
            StatusText = text;
        }

        /// <summary>A click on text cell (r, c); a double click also presses Enter.</summary>
        public void Click(int r, int c, bool twice)
        {
            if (extension!=null && award) { AwardClick(r, c, twice); return; }
            if (extension!=null)
            {
                if (Choosing)
                {
                    if (ExtensionSelection.ExtensionNumber) return;
                    int count=Math.Min(12,ExtensionSelection.Options.Count);
                    if (r<6 || r>=6+count || c<21 || c>52) return;
                    pendingChoice=Math.Max(0,Math.Min(pendingChoice-5,ExtensionSelection.Options.Count-count))+r-6;
                }
                else
                {
                    if (r==0 && tabRoot!=null)
                    {
                        int column=1;
                        for (int i=0;i<tabRoot.Extension.Count;i++)
                        {
                            int end=column+tabRoot.Extension[i].Name.Length+2;
                            if (c>=column && c<end) { OpenTab(i); break; }
                            column=end;
                        }
                        return;
                    }
                    if (r<1 || r>22 || c<1 || c>=55) return;
                    int index=firstVisible;
                    while (index<extension.Extension.Count)
                    {
                        r-=extension.Extension[index].ExtensionGap ? 2 : 1;
                        if (r==0) break;
                        if (r<0) return;
                        index++;
                    }
                    if (index==extension.Extension.Count) return;
                    SelectExtension(index);
                }
                if (twice) Key(UiKey.Enter);
                return;
            }
            if (popup != Popup.None || model == null) return;
            if (OnMain)
            {
                var entries = model.Lines(Current.Page);
                int left = (entries.Count + 1) / 2, step = left <= 7 ? 2 : 1, top = MenuTop(left);
                if (r < top || r >= 19 || (r - top) % step != 0 || c < 1 || c == 40 || c > 78) return;
                int k = (r - top) / step + (c > 40 ? left : 0);
                if (k >= entries.Count || (c < 40 && k >= left)) return;
                Current.Sel = k;
            }
            else
            {
                var rows = Rows(Current.Page);
                int k = Current.Top + r - ListTop;
                if (r < ListTop || r >= ListTop + ListRows || c > 54 || k >= rows.Count || !CanSelect(rows[k])) return;
                Current.Sel = k;
            }
            if (twice) Enter(SelectedLine());
        }

        /// <summary>
        /// The page's records in a new order with the selected line moved one line up (dir -1) or down (+1), or null
        /// when it cannot move (top/bottom, or a line drawn by code such as date/time is involved; reason in StatusText).
        /// Hidden records travel with the line before them.
        /// </summary>
        public List<int> MoveOrder(int dir)
        {
            if (model == null || popup != Popup.None) return null;
            var sel = SelectedLine();
            if (sel == null) return null;
            int page = Current.Page;
            var lines = model.Lines(page);
            var lineOf = new Dictionary<int, int>();
            for (int k = 0; k < lines.Count; k++) foreach (var it in lines[k].Items) lineOf[it.Offset] = k;
            var units = lines.Select(l => new List<ScreenItem>()).ToList();
            int last = 0;
            foreach (var it in model.Items.Where(i => i.Page == page).OrderBy(i => i.Row))
            {
                int u;
                if (lineOf.TryGetValue(it.Offset, out u)) last = u; else u = last;
                units[u].Add(it);
            }
            int from = lineOf[sel.Item.Offset], to = from + dir;
            if (to < 0 || to >= units.Count) return null;
            Func<List<ScreenItem>, bool> code = u => u.Any(i => i.NameIsCode || string.IsNullOrEmpty(i.Name));
            if (code(units[from]) || code(units[to]))
            {
                Status("Lines drawn by BIOS code (date, time) stay where they are.");
                return null;
            }
            var tmp = units[from];
            units[from] = units[to];
            units[to] = tmp;
            return units.SelectMany(u => u.Select(i => i.Offset)).ToList();
        }

        /// <summary>Selects the line holding a record (after a reload).</summary>
        public void SelectOffset(int offset)
        {
            if (model == null) return;
            if (OnMain)
            {
                var lines = model.Lines(Current.Page);
                int k = lines.FindIndex(l => l.Items.Any(i => i.Offset == offset));
                if (k >= 0) Current.Sel = k;
                return;
            }
            var rows = Rows(Current.Page);
            int r = rows.FindIndex(l => l != null && l.Items.Any(i => i.Offset == offset));
            if (r >= 0) Current.Sel = r;
        }

        /// <summary>Jumps to a page through the menu path that opens it (Esc goes back along it).</summary>
        public void GoTo(int page)
        {
            if (model == null) return;
            extension = null;
            stack.Clear();
            foreach (int p in model.PathTo(page)) stack.Add(new Level { Page = p });
            popup = Popup.None;
            Clamp(OnMain ? model.Lines(Current.Page).Count : Rows(Current.Page).Count);
        }

        #endregion

        #region Award-style extension page

        // Mirrors Tests/AwardControls.asm: the page looks and works like an Award page. Values change with
        // +/- or PgUp/PgDn, Enter opens the option list or the number box, Esc goes back and keeps the values,
        // F5 reloads them from CMOS, and F6/F7/F10 close the page and go to the host page.
        private bool award;
        private ScreenItem awardLaunch;
        private int awardPopup;          // 0 none, 1 option list, 2 typed number
        private int awardChoice, awardFirst, awardTyped, awardNumber;

        private ScreenItem AwardSelected => extension.Extension[cursorRow];

        /// <summary>The rows shown from the first visible one: a blank line above a setting except at the top, 18 rows.</summary>
        private List<Tuple<int,int>> AwardRows(out bool more)
        {
            var list = new List<Tuple<int,int>>();
            var page = extension.Extension;
            int r = 3, room = 18;
            more = true;
            for (int i = firstVisible; ; i++)
            {
                if (AwardHidden(page[i]))
                {
                    if (i == page.Count - 1) { more = false; break; }
                    continue;
                }
                if (list.Count > 0 && page[i].ExtensionGap)
                {
                    r++;
                    if (--room == 0) break;
                }
                list.Add(Tuple.Create(i, r));
                if (i == page.Count - 1) { more = false; break; }
                r++;
                if (--room == 0)
                {
                    // full: the arrow only when a shown row follows
                    more = page.Skip(i + 1).Any(x => !AwardHidden(x));
                    break;
                }
            }
            return list;
        }

        private void AwardEnsure()
        {
            if (cursorRow < firstVisible) { firstVisible = cursorRow; return; }
            var page = extension.Extension;
            while (true)
            {
                int count = 1;
                for (int d = firstVisible + 1; d <= cursorRow; d++) if (!AwardHidden(page[d])) count += page[d].ExtensionGap ? 2 : 1;
                if (count <= 18) return;
                firstVisible++;
            }
        }

        private bool AwardTabLevel => tabRoot != null && parents.Count == 0;

        private static string AwardField(string text, int width)
        {
            text = (text ?? "").PadRight(width);
            return text.Substring(0, width).TrimEnd();
        }

        private SetupText NewText() { return new SetupText(SetupPalette.Colors(model.Shades), model.Shades != null); }

        private SetupText DrawAward()
        {
            var s = NewText();
            DrawPage(s);
            s.Put(21, 0, "└" + new string('─', 54) + "┴" + new string('─', 23) + "┘", Normal);
            var hints = SetupScreen.ExtensionFooter(tabRoot != null);
            for (int i = 0; i < 3; i++) s.Put(22 + i, 0, hints.Substring(80 * i, 80), Help);
            int level = 0;
            for (int c = 57; c <= 78; c++) if (s.Ch[5, c] == '►') level++;
            s.Fill(1, 0, 1, 79, MenuBar);
            s.Fill(2, 0, 20, 79, Normal);
            s.Put(2, 0, "┌" + new string('─', 78) + "┐", Normal);
            s.Put(2, 55, "┬", Normal);
            for (int r = 3; r <= 20; r++) { s.Put(r, 0, "│", Normal); s.Put(r, 55, "│", Normal); s.Put(r, 79, "│", Normal); }
            s.Put(4, 55, "├" + new string('─', 23) + "┤", Normal);
            s.Put(3, 63, "Item Help", Help);
            s.Put(5, 57, "Menu Level   ", Help);
            s.Put(5, 70, new string('►', Math.Min(9, level + 1 + parents.Count)), Help);
            if (AwardTabLevel)
            {
                int col = 1;
                foreach (var tab in tabRoot.Extension)
                {
                    s.Put(1, col, " " + tab.Name + " ", tab == extension ? ActiveTab : MenuBar);
                    col += tab.Name.Length + 3;
                }
            }
            else
            {
                string title = AwardField(SetupText.FromBios(extension.Name), parents.Count == 0 ? 78 : 41);
                s.Put(1, (80 - title.Length) / 2, title, MenuBar);
            }
            bool more;
            foreach (var row in AwardRows(out more))
            {
                AwardRow(s, row.Item1, row.Item2);
                if (row.Item1 == cursorRow && model.SelectionBar && awardLaunch.ExtensionBar) s.Paint(row.Item2, 1, 51, Selection);
            }
            if (more) s.Put(20, 53, "↓", Highlight);
            if (extension.Extension.Take(firstVisible).Any(x => !AwardHidden(x))) s.Put(3, 53, "↑", Highlight);
            var sel = AwardSelected;
            if (!string.IsNullOrEmpty(sel.Help))
            {
                byte[] help = System.Text.Encoding.UTF8.GetBytes(sel.Help);
                int pos = 0, r = 7;
                foreach (int length in SetupScreen.HelpLengths(help))
                {
                    if (r > 20) break;
                    s.Put(r++, 57, new string(help.Skip(pos).Take(length).Where(b => b != 10)
                        .Select(b => b < 32 || b > 126 ? '?' : (char)b).ToArray()), Help);
                    pos += length;
                }
            }
            if (awardPopup == 1) DrawAwardOptions(s);
            if (awardPopup == 2) DrawAwardNumber(s);
            return s;
        }

        private void AwardRow(SetupText s, int i, int r)
        {
            var item = extension.Extension[i];
            bool sel = i == cursorRow;
            if (item.Extension != null) s.Put(r, 1, "►", Normal);
            bool grey = AwardLocked(item) || item.Invisible;   // hidden rows show (greyed) only in the editor view
            byte attr = item.Placeholder ? (sel ? Selection : ShowOnly) : grey ? ShowOnly : Normal;
            s.Put(r, 3, ((item.ExtensionSubItem ? "─ " : "") + item.Name.PadRight(41)).Substring(0, 27), attr);
            if (item.ExtensionCurrent) s.PutReading(r, 31, item.ExtensionCurrentPlaceholder, Normal);
            if (item.Placeholder) return;
            byte value = sel ? Selection : grey ? ShowOnly : ValueColor;
            if (item.Extension != null) { s.Put(r, 31, "[Press Enter]", value); return; }
            int v = staged[item];
            string text = item.ExtensionNumber ? item.Number(v) :
                AwardField(v > item.Max ? "(unassigned)" : item.Options[v], 22);
            s.Put(r, 31, "[" + (text.Length == 0 ? " " : text) + "]", value);
        }

        /// <summary>
        /// A setting greyed by its parent's current value, or by a greyed parent (8 levels, as the renderer): shown, not
        /// editable. Its value stays as it is; the boot code skips its register writes.
        /// </summary>
        private bool AwardGrey(ScreenItem it)
        {
            for (int k = 0; k < 8 && it != null && it.ExtensionParent != null && !it.Placeholder && it.Extension == null; k++)
            {
                var parent = it.ExtensionParent;
                int v;
                if (!staged.TryGetValue(parent, out v)) v = model.Value(parent);
                if (!new ItemLink { Kind = it.ExtensionParentKind, Value = it.ExtensionParentValue }.ChildrenEnabled(v)) return true;
                it = parent;
            }
            return false;
        }

        /// <summary>Greyed by its parent or show-only (status 08h): shown, never changed on the page.</summary>
        private bool AwardLocked(ScreenItem it) => AwardGrey(it) || (!it.Placeholder && it.Extension == null && (it.Flags & 4) != 0);

        /// <summary>Hidden rows (status 10h) take no line on the page; the editor view (ShowHidden) shows them greyed.</summary>
        private bool AwardHidden(ScreenItem it) => it.Invisible && !model.ShowHidden;

        /// <summary>The option values the option box offers: all, or only those not hidden.</summary>
        private static List<int> AwardChoices(ScreenItem it)
            => Enumerable.Range(0, it.Max + 1).Where(k => k >= it.Hidden.Count || !it.Hidden[k]).ToList();

        private void AwardBox(SetupText s, int r0, int c0, int w, int h)
        {
            s.Box(r0, c0, r0 + h - 1, c0 + w - 1, Normal, false);
            for (int r = r0 + 1; r < r0 + h; r++)
                for (int c = c0 + w; c <= c0 + w + 1; c++) { s.Fg[r, c] = UiColor.DarkGray; s.Bg[r, c] = UiColor.Black; }
            if (r0 + h < SetupText.Rows)
                for (int c = c0 + 2; c <= c0 + w + 1; c++) { s.Fg[r0 + h, c] = UiColor.DarkGray; s.Bg[r0 + h, c] = UiColor.Black; }
            string title = AwardField(AwardSelected.Name, 41);
            s.Put(r0, c0 + 1 + (w - 4 - title.Length) / 2, " " + title + " ", MenuBar);
        }

        private int AwardOptionWidth()
        {
            var it = AwardSelected;
            int longest = AwardChoices(it).Max(k => AwardField(it.Options[k], 30).Length);
            return Math.Max(Math.Max(longest + 10, AwardField(it.Name, 41).Length + 4), 30);
        }

        private void DrawAwardOptions(SetupText s)
        {
            var it = AwardSelected;
            var choices = AwardChoices(it);
            int inner = AwardOptionWidth(), visible = Math.Min(12, choices.Count), w = inner + 2;
            int c0 = (80 - w) / 2, r0 = (25 - (visible + 5)) / 2;
            AwardBox(s, r0, c0, w, visible + 5);
            for (int k = 0; k < visible; k++)
            {
                int j = awardFirst + k, v = choices[j];
                string text = AwardField(it.Options[v], 30);
                string line = " " + text + new string('.', inner - 5 - text.Length) + "[" + (v == staged[it] ? "■" : " ") + "] ";
                s.Put(r0 + 1 + k, c0 + 1, line, j == awardChoice ? Selection : Normal);
            }
            if (awardFirst > 0) s.Put(r0 + 1, c0 + inner + 1, "↑", Highlight);
            if (awardFirst + visible <= choices.Count - 1) s.Put(r0 + visible, c0 + inner + 1, "↓", Highlight);
            s.Put(r0 + visible + 1, c0, "├" + new string('─', inner) + "┤", Normal);
            s.Put(r0 + visible + 2, c0 + 1 + (inner - 20) / 2, "↑↓:Move ENTER:Accept", Help);
            s.Put(r0 + visible + 3, c0 + 1 + (inner - 9) / 2, "ESC:Abort", Help);
        }

        private void DrawAwardNumber(SetupText s)
        {
            var it = AwardSelected;
            int w = Math.Max(40, AwardField(it.Name, 41).Length + 6), inner = w - 2, c0 = (80 - w) / 2, r0 = 9;
            AwardBox(s, r0, c0, w, 6);
            string limit = "Min= 0   Max= " + it.Number(it.Max);
            s.Put(r0 + 1, c0 + 1 + (inner - limit.Length) / 2, limit, Normal);
            s.Put(r0 + 3, c0 + 3, it.HexInput ? "Key in a HEX number : " : "Key in a DEC number : ", Normal);
            s.Put(r0 + 3, c0 + 25, (awardTyped > 0 ? awardNumber.ToString(it.HexInput ? "X" : "D").PadLeft(awardTyped, '0') : "").PadRight(6), Selection);
            s.Put(r0 + 4, c0 + 1 + (inner - 23) / 2, "ENTER:Accept  ESC:Abort", Help);
        }

        private void AwardScroll()
        {
            int visible = Math.Min(12, AwardChoices(AwardSelected).Count);
            if (awardChoice < awardFirst) awardFirst = awardChoice;
            else if (awardChoice >= awardFirst + visible) awardFirst = awardChoice - visible + 1;
        }

        private void AwardKey(UiKey key, char digit)
        {
            var it = AwardSelected;
            if (awardPopup == 1)
            {
                var choices = AwardChoices(it);
                int last = choices.Count - 1;
                switch (key)
                {
                    case UiKey.Escape: awardPopup = 0; return;
                    case UiKey.Enter: staged[it] = choices[awardChoice]; awardPopup = 0; return;
                    case UiKey.Up: awardChoice = awardChoice > 0 ? awardChoice - 1 : last; break;
                    case UiKey.Down: awardChoice = awardChoice < last ? awardChoice + 1 : 0; break;
                    case UiKey.PageUp: awardChoice = Math.Max(0, awardChoice - 12); break;
                    case UiKey.PageDown: awardChoice = Math.Min(last, awardChoice + 12); break;
                    case UiKey.Home: awardChoice = 0; break;
                    case UiKey.End: awardChoice = last; break;
                }
                AwardScroll();
                return;
            }
            if (awardPopup == 2)
            {
                if (key == UiKey.Escape) awardPopup = 0;
                else if (key == UiKey.Enter)
                {
                    if (awardTyped == 0) awardPopup = 0;
                    else if (awardNumber > it.Max)
                    {
                        Status(string.Format("{0} is out of range 0-{1}.", awardNumber, it.Max));
                        awardTyped = awardNumber = 0;
                    }
                    else { staged[it] = awardNumber; awardPopup = 0; }
                }
                else if (key == UiKey.Back && awardTyped > 0) { awardTyped--; awardNumber /= it.HexInput ? 16 : 10; }
                else if (key == UiKey.Digit && DigitValue(digit, it.HexInput) >= 0 && awardTyped < (it.HexInput ? 2 : 3))
                {
                    awardTyped++;
                    awardNumber = awardNumber * (it.HexInput ? 16 : 10) + DigitValue(digit, it.HexInput);
                }
                return;
            }
            var page = extension.Extension;
            bool field = !it.Placeholder && it.Extension == null;
            if (field && (AwardLocked(it) || it.Invisible) && (key == UiKey.Plus || key == UiKey.PageUp || key == UiKey.Minus || key == UiKey.PageDown || key == UiKey.Enter))
            {
                var parent = it.ExtensionParent;
                Status(AwardGrey(it)
                    ? string.Format("'{0}' is greyed by '{1}': its value is kept, its registers are not written at boot.", it.Name.Trim(), parent.Name.Trim())
                    : string.Format("'{0}' is {1}: its value is kept and its registers are written as set.", it.Name.Trim(), it.Invisible ? "hidden" : "show-only"));
                return;
            }
            var stepChoices = field && !it.ExtensionNumber ? AwardChoices(it) : null;
            switch (key)
            {
                case UiKey.Plus: case UiKey.PageUp:
                    if (stepChoices != null && stepChoices.Count <= it.Max)
                    {
                        int pos = stepChoices.IndexOf(staged[it]);
                        staged[it] = stepChoices[(pos + 1) % stepChoices.Count];
                    }
                    else if (field) staged[it] = staged[it] < it.Max ? staged[it] + 1 : 0;
                    break;
                case UiKey.Minus: case UiKey.PageDown:
                    if (stepChoices != null && stepChoices.Count <= it.Max)
                    {
                        int pos = stepChoices.IndexOf(staged[it]);
                        if (pos < 0) pos = stepChoices.Count;
                        staged[it] = stepChoices[pos > 0 ? pos - 1 : stepChoices.Count - 1];
                    }
                    else if (field) { int v = staged[it]; staged[it] = v > it.Max ? 0 : v == 0 ? it.Max : v - 1; }
                    break;
                case UiKey.Up: case UiKey.Down: AwardMove(key == UiKey.Down); break;
                case UiKey.Enter:
                    if (it.Placeholder) break;
                    if (it.Extension != null)
                    {
                        parents.Push(Tuple.Create(extension, cursorRow, firstVisible));
                        extension = it;
                        firstVisible = cursorRow = 0;
                    }
                    else if (it.ExtensionNumber) { awardPopup = 2; awardTyped = awardNumber = 0; }
                    else
                    {
                        awardPopup = 1;
                        awardChoice = Math.Max(0, AwardChoices(it).IndexOf(staged[it]));
                        awardFirst = 0;
                        AwardScroll();
                    }
                    break;
                case UiKey.Escape:
                    if (parents.Count > 0)
                    {
                        var previous = parents.Pop();
                        extension = previous.Item1;
                        cursorRow = previous.Item2;
                        firstVisible = previous.Item3;
                        AwardEnsure();
                    }
                    else AwardLeave(null);
                    break;
                case UiKey.F5:
                    foreach (var control in staged.Keys.ToList()) staged[control] = model.Value(control);
                    break;
                case UiKey.F6: case UiKey.F7: case UiKey.F10:
                    AwardLeave(key);
                    break;
                case UiKey.Left: case UiKey.Right:
                    if (AwardTabLevel)
                    {
                        int n = tabRoot.Extension.Count;
                        OpenTab((tabIndex + (key == UiKey.Left ? n - 1 : 1)) % n);
                    }
                    break;
            }
            AwardSettle();
        }

        // label lines, hidden rows, greyed and show-only settings never hold the cursor (a page of only those keeps it put)
        private bool AwardSelectable(ScreenItem it) => !it.Placeholder && !AwardHidden(it) && (it.Extension != null || !AwardLocked(it));

        /// <summary>Up/Down jump over settings their parent greys, like a stock Award page (all greyed: stay put).</summary>
        private void AwardMove(bool down)
        {
            var page = extension.Extension;
            int start = cursorRow, i = cursorRow;
            do i = down ? (i < page.Count - 1 ? i + 1 : 0) : (i > 0 ? i - 1 : page.Count - 1);
            while (i != start && !AwardSelectable(page[i]));
            cursorRow = i;
            AwardEnsure();
        }

        /// <summary>The cursor never rests on a greyed setting (page opened, F5, tab change): it moves down to the next one.</summary>
        private void AwardSettle()
        {
            if (extension == null || !award || awardPopup != 0 || AwardSelectable(AwardSelected)) return;
            AwardMove(true);
        }

        /// <summary>Writes the values back and closes the page; F6/F7/F10 then go to the host page.</summary>
        private void AwardLeave(UiKey? pass)
        {
            foreach (var pair in staged) model.SetValue(pair.Key, pair.Value);
            extension = null;
            awardPopup = 0;
            if (pass.HasValue) PageKey(pass.Value);
        }

        private void AwardClick(int r, int c, bool twice)
        {
            if (awardPopup == 1)
            {
                var it = AwardSelected;
                int inner = AwardOptionWidth(), visible = Math.Min(12, it.Max + 1), c0 = (80 - inner - 2) / 2, r0 = (25 - (visible + 5)) / 2;
                if (r <= r0 || r > r0 + visible || c <= c0 || c > c0 + inner) return;
                awardChoice = awardFirst + r - r0 - 1;
                if (twice) AwardKey(UiKey.Enter, '0');
                return;
            }
            if (awardPopup != 0) return;
            if (r == 1 && AwardTabLevel)
            {
                int col = 1;
                for (int i = 0; i < tabRoot.Extension.Count; i++)
                {
                    int end = col + tabRoot.Extension[i].Name.Length + 2;
                    if (c >= col && c < end) { OpenTab(i); return; }
                    col = end + 1;
                }
                return;
            }
            if (c < 1 || c >= 55) return;
            bool more;
            var row = AwardRows(out more).FirstOrDefault(x => x.Item2 == r);
            if (row == null) return;
            if (!AwardSelectable(extension.Extension[row.Item1])) return;   // the Award page never selects a greyed setting
            cursorRow = row.Item1;
            AwardEnsure();
            if (twice) AwardKey(UiKey.Enter, '0');
        }

        #endregion
    }
}
