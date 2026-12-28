using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    public static partial class ExtensionLab
    {
        sealed partial class PageTest
        {
            const int UP = 0x4800, DOWN = 0x5000, ENTER = 0x1c0d, ESC = 0x011b, PLUS = 0x4e2b, MINUS = 0x4a2d;
            const int PGUP = 0x4900, PGDN = 0x5100, HOME = 0x4700, END = 0x4f00, BACK = 0x0e08, F5 = 0x3f00, F10 = 0x4400;
            const int LEFT = 0x4b00, RIGHT = 0x4d00;

            static bool Fails(int kind, int v, int value) =>
                (kind == 0 && v != value) || (kind == 1 && v == value) || (kind == 2 && v < value) || (kind == 3 && v > value);

            int ValueOf(byte[] cmos, Row r) => r.Mask != 0 ? (cmos[r.Index] & r.Mask) >> (r.Flags & 7) : 0;

            /// <summary>Keys for one session. Attempt 2 leaves every value at 0, 3 sets the widest list to 1, 4 changes it,
            /// restores it with F5 and leaves with F10, 5 sets every setting to 1.</summary>
            List<int> Script(int attempt)
            {
                var output = new List<int>();
                // Track the values the keys set, so a setting its parent greys gets no edit keys (the page ignores them
                // there, and a list's keys would move the cursor instead).
                var initial = CmosNow();
                var vals = rows.Select(r => ValueOf(initial, r)).ToList();
                Func<int, bool> greyed = i =>
                {
                    for (int n = 0; n < 8; n++)
                    {
                        Tuple<int, int, int> d;
                        if (!depends.TryGetValue(i, out d)) return false;
                        int parent = descriptors.IndexOf(d.Item1);
                        if (Fails(d.Item2, vals[parent], d.Item3)) return true;
                        i = parent;
                    }
                    return false;
                };
                Action<int> visit = null;
                visit = parent =>
                {
                    var page = children[parent];
                    for (int j = 0; j < page.Count; j++)
                    {
                        int row = page[j];
                        int flags = lang[descriptors[row] + 7];
                        if ((rows[row].Mask != 0 && (greyed(row) || (rows[row].Flags & 0x18) != 0)) || (flags & 4) != 0)
                        {
                            // the cursor jumps over greyed, show-only and hidden settings and label lines
                            if (rows[row].Mask != 0) skipped.Add(row);
                            continue;
                        }
                        if ((flags & 4) != 0) output.Add(ENTER);
                        else if (rows[row].Mask == 0)
                        {
                            output.Add(ENTER);
                            visit(descriptors[row]);
                            output.Add(ESC);
                        }
                        else
                        {
                            bool numeric = (flags & 8) != 0;
                            int top = rows[row].Max;
                            bool hex = (rows[row].Flags & 64) != 0;
                            Func<int, IEnumerable<int>> digits = v => v.ToString(hex ? "X" : "D").Select(c => (int)c);
                            if (attempt == 2)
                            {
                                if ((rows[row].Flags & 0x20) == 0)
                                    output.AddRange(new[] { PLUS, MINUS, MINUS, PLUS, PGUP, PGDN });
                                if (numeric)
                                {
                                    if (hex && top >= 0xED)
                                    {
                                        output.AddRange(new[] { ENTER, 'e', 'D', ENTER, ENTER });
                                        output.AddRange(digits(vals[row]));
                                        output.Add(ENTER);
                                    }
                                    output.Add(ENTER); output.AddRange(digits(top)); output.AddRange(new[] { '9', BACK, ESC });
                                    if (top < (hex ? 255 : 999))
                                    {
                                        output.Add(ENTER); output.AddRange(digits(top + 1)); output.AddRange(new[] { ENTER, ESC });
                                    }
                                }
                                else if (row == target)
                                {
                                    output.Add(ENTER);
                                    output.AddRange(Enumerable.Repeat(DOWN, Math.Min(13, top)));
                                    output.AddRange(new[] { PGUP, END, PGDN, HOME, UP, UP, ESC });
                                }
                            }
                            if (attempt == 3 && row == target)
                            {
                                output.AddRange(numeric ? new[] { ENTER, '1', ENTER } : new[] { ENTER, HOME, DOWN, ENTER });
                                vals[row] = TestValue(row);
                            }
                            if (attempt == 4 && row == target)
                            {
                                output.AddRange(new[] { MINUS, MINUS, F5 });
                                vals = rows.Select(r => ValueOf(initial, r)).ToList();
                            }
                            if (attempt == 5 && top > 0)
                            {
                                output.AddRange(numeric ? new[] { ENTER, '1', ENTER } : new[] { ENTER, HOME, DOWN, ENTER });
                                vals[row] = TestValue(row);
                            }
                        }
                        if (j + 1 < page.Count) output.Add(DOWN);
                    }
                    if (attempt == 5 && page.Count > 1)
                    {
                        output.AddRange(new[] { DOWN, UP });
                        output.AddRange(Enumerable.Repeat(UP, page.Count - 1));
                        output.AddRange(new[] { UP, DOWN });
                    }
                };
                if (tabbed)
                {
                    var tabs = children[0];
                    for (int i = 0; i < tabs.Count; i++)
                    {
                        visit(descriptors[tabs[i]]);
                        if (i + 1 < tabs.Count) output.Add(RIGHT);
                    }
                    if (tabs.Count > 1) output.AddRange(new[] { RIGHT, LEFT, LEFT, RIGHT });
                }
                else visit(0);
                output.Add(attempt == 4 ? F10 : ESC);
                return output;
            }

            sealed class Popup
            {
                public bool List;     // option box, else "Key in a DEC number"
                public int A, B;      // list: choice, first shown; number: digits typed, value
            }

            /// <summary>Reference model of the Award-style extension page: state, keys and the expected screen.</summary>
            sealed class Nav
            {
                readonly PageTest t;
                readonly byte[] parentScreen, lang;
                readonly List<int> addr;
                readonly Dictionary<int, int> index;
                readonly int[] flags;
                public List<int> Values;
                readonly Dictionary<int, int> savedTop = new Dictionary<int, int>();
                int sel, top;
                Popup popup;
                public bool Done;
                public readonly HashSet<int> Blocked = new HashSet<int>();
                readonly int strings;

                public Nav(PageTest test, byte[] cmos, byte[] parentScreen)
                {
                    t = test;
                    lang = t.lang;
                    this.parentScreen = parentScreen;
                    addr = t.descriptors;
                    index = new Dictionary<int, int>();
                    for (int i = 0; i < addr.Count; i++) index[addr[i]] = i;
                    flags = addr.Select(p => (int)lang[p + 7]).ToArray();
                    Values = t.rows.Select(r => t.ValueOf(cmos, r)).ToList();
                    sel = t.tabbed ? index[Word(lang, addr[0] + 12)] : 0;
                    top = sel;
                    strings = t.baseAt + 6 + 16 * addr.Count;
                    Settle();
                }

                Row R(int i) => t.rows[i];
                int? Parent(int i) { int p = Word(lang, addr[i] + 10); return p == 0 ? (int?)null : index[p]; }
                int Child(int i) => index[Word(lang, addr[i] + 12)];

                /// <summary>Greyed by its parent's value (or a greyed parent, up to 8 levels): shown, not editable.</summary>
                bool Grey(int i)
                {
                    for (int n = 0; n < 8; n++)
                    {
                        Tuple<int, int, int> d;
                        if (Mask(i) == 0 || !t.depends.TryGetValue(i, out d)) return false;
                        int parent = index[d.Item1];
                        if (Fails(d.Item2, Values[parent], d.Item3)) return true;
                        i = parent;
                    }
                    return false;
                }

                bool ShowOnly(int i) => Mask(i) != 0 && (R(i).Flags & 8) != 0;
                bool Hidden(int i) => (Mask(i) != 0 || Placeholder(i)) && (R(i).Flags & 0x10) != 0;
                bool Locked(int i) => ShowOnly(i) || Grey(i);

                /// <summary>Option values the box offers: all, or the visible list after the option texts (+2 bit 20h).</summary>
                List<int> Choices(int i)
                {
                    if (Mask(i) != 0 && (R(i).Flags & 0x20) != 0)
                    {
                        int p = R(i).Options + 30 * (Maximum(i) + 2);
                        return Enumerable.Range(0, lang[p]).Select(k => (int)lang[p + 1 + k]).ToList();
                    }
                    return Enumerable.Range(0, Maximum(i) + 1).ToList();
                }

                bool First(int i) => (flags[i] & 1) != 0;
                bool Last(int i) => (flags[i] & 2) != 0;
                bool Gap(int i) => (flags[i] & 32) != 0;
                bool Placeholder(int i) => (flags[i] & 4) != 0;
                bool HexInput(int i) => (R(i).Flags & 64) != 0;
                bool Numeric(int i) => (flags[i] & 8) != 0;
                int Mask(int i) => R(i).Mask;
                int Maximum(int i) => R(i).Max;

                public byte[] Label(int i) => Slice(lang, Word(lang, addr[i] + 8), 41);

                byte[] Option(int i, int k, int length) => Slice(lang, R(i).Options + 30 * k, length);

                void Ensure()
                {
                    if (sel < top)
                    {
                        top = sel;
                        return;
                    }
                    while (true)
                    {
                        int count = 1;
                        for (int d = top + 1; d <= sel; d++)
                            if (!Hidden(d)) count += 1 + (Gap(d) ? 1 : 0);
                        if (count <= 18) return;
                        top++;
                    }
                }

                int OptionWidth()
                {
                    int i = sel;
                    int longest = Choices(i).Max(k => RStrip(Option(i, k, 30)).Length);
                    return Math.Max(Math.Max(longest + 10, RStrip(Label(i)).Length + 4), 30);
                }

                public int? Key(int code)
                {
                    var result = Key1(code);
                    Settle();
                    return result;
                }

                int? Key1(int code)
                {
                    int al = code & 255, ah = code >> 8;
                    int i = sel;
                    if (popup != null)
                    {
                        if (popup.List)
                        {
                            int choice = popup.A, last = Choices(i).Count - 1;
                            if (ah == 1) popup = null;
                            else if (ah == 28)
                            {
                                Values[i] = Choices(i)[choice];
                                popup = null;
                            }
                            else
                            {
                                if (ah == 72) choice = choice > 0 ? choice - 1 : last;
                                else if (ah == 80) choice = choice < last ? choice + 1 : 0;
                                else if (ah == 73) choice = Math.Max(0, choice - 12);
                                else if (ah == 81) choice = Math.Min(last, choice + 12);
                                else if (ah == 71) choice = 0;
                                else if (ah == 79) choice = last;
                                popup = new Popup { List = true, A = choice, B = popup.B };
                                Scroll();
                            }
                        }
                        else
                        {
                            int typed = popup.A, value = popup.B;
                            if (ah == 1) popup = null;
                            else if (ah == 28)
                            {
                                if (typed == 0) popup = null;
                                else if (value > Maximum(i)) popup = new Popup { A = 0, B = 0 };
                                else
                                {
                                    Values[i] = value;
                                    popup = null;
                                }
                            }
                            else if (ah == 14)
                            {
                                if (typed != 0) popup = new Popup { A = typed - 1, B = value / (HexInput(i) ? 16 : 10) };
                            }
                            else
                            {
                                int digit = SetupScreenUi.DigitValue((char)al, HexInput(i));
                                if (digit >= 0 && typed < (HexInput(i) ? 2 : 3))
                                    popup = new Popup { A = typed + 1, B = value * (HexInput(i) ? 16 : 10) + digit };
                            }
                        }
                        return null;
                    }
                    if (al == 43 || (al != 45 && ah == 73))
                    {
                        if (Mask(i) != 0 && Locked(i)) Blocked.Add(i);
                        else if (Mask(i) != 0 && (R(i).Flags & 0x20) != 0)
                        {
                            var c = Choices(i);
                            int pos = c.IndexOf(Values[i]);
                            Values[i] = c[(pos + 1) % c.Count];
                        }
                        else if (Mask(i) != 0) Values[i] = Values[i] < Maximum(i) ? Values[i] + 1 : 0;
                    }
                    else if (al == 45 || ah == 81)
                    {
                        if (Mask(i) != 0 && Locked(i)) Blocked.Add(i);
                        else if (Mask(i) != 0 && (R(i).Flags & 0x20) != 0)
                        {
                            var c = Choices(i);
                            int pos = c.Contains(Values[i]) ? c.IndexOf(Values[i]) : c.Count;
                            Values[i] = c[pos > 0 ? pos - 1 : c.Count - 1];
                        }
                        else if (Mask(i) != 0)
                        {
                            int v = Values[i];
                            Values[i] = v > Maximum(i) ? 0 : v == 0 ? Maximum(i) : v - 1;
                        }
                    }
                    else if (ah == 72 || ah == 80)
                    {
                        // Up/Down skip greyed settings, like a stock Award page
                        int start = i;
                        for (int n = 0; n < 64; n++)
                        {
                            i = Step(i, ah == 80);
                            if (Selectable(i) || i == start) break;
                        }
                        sel = i;
                        Ensure();
                    }
                    else if (ah == 28)
                    {
                        if (Placeholder(i)) { }
                        else if (Mask(i) == 0)
                        {
                            savedTop[i] = top;
                            sel = top = Child(i);
                        }
                        else if (Locked(i)) Blocked.Add(i);
                        else if (Numeric(i)) popup = new Popup { A = 0, B = 0 };
                        else
                        {
                            var c = Choices(i);
                            popup = new Popup { List = true, A = c.Contains(Values[i]) ? c.IndexOf(Values[i]) : 0, B = 0 };
                            Scroll();
                        }
                    }
                    else if (ah == 1)
                    {
                        var p = Parent(i);
                        if (p == null || (t.tabbed && Parent(p.Value) == null)) Done = true;
                        else
                        {
                            sel = p.Value;
                            top = savedTop[p.Value];
                            Ensure();
                        }
                    }
                    else if (ah == 63)
                    {
                        var now = t.CmosNow();
                        Values = t.rows.Select(r => t.ValueOf(now, r)).ToList();
                    }
                    else if (ah == 64 || ah == 65 || ah == 68)
                    {
                        Done = true;
                        return code;
                    }
                    else if (t.tabbed && (ah == 75 || ah == 77))
                    {
                        int tab = Parent(i).Value;
                        if (Parent(tab) == null)
                        {
                            if (ah == 75)
                            {
                                if (First(tab)) { while (!Last(tab)) tab++; }
                                else tab--;
                            }
                            else
                            {
                                if (Last(tab)) { while (!First(tab)) tab--; }
                                else tab++;
                            }
                            sel = top = Child(tab);
                        }
                    }
                    return null;
                }

                bool Selectable(int i) => !(Placeholder(i) || Hidden(i) || (Mask(i) != 0 && Locked(i)));

                int Step(int i, bool down)
                {
                    if (down)
                    {
                        if (Last(i)) { while (!First(i)) i--; }
                        else i++;
                    }
                    else
                    {
                        if (First(i)) { while (!Last(i)) i++; }
                        else i--;
                    }
                    return i;
                }

                /// <summary>The cursor never rests on a greyed setting: move down to the next selectable row.</summary>
                void Settle()
                {
                    if (popup != null || Done || Selectable(sel)) return;
                    int start = sel, i = sel;
                    for (int n = 0; n < 64; n++)
                    {
                        i = Step(i, true);
                        if (Selectable(i) || i == start) break;
                    }
                    sel = i;
                    Ensure();
                }

                void Scroll()
                {
                    int choice = popup.A, first = popup.B;
                    int visible = Math.Min(12, Choices(sel).Count);
                    if (choice < first) first = choice;
                    else if (choice >= first + visible) first = choice - visible + 1;
                    popup = new Popup { List = true, A = choice, B = first };
                }

                public void Commit(byte[] cmos)
                {
                    for (int i = 0; i < t.rows.Count; i++)
                    {
                        var r = R(i);
                        if (r.Mask != 0) cmos[r.Index] = (byte)((cmos[r.Index] & ~r.Mask & 255) | ((Values[i] << (r.Flags & 7)) & 255));
                    }
                }

                // ---------------------------------------------------------- expected screen

                byte[] s;

                void Put(int r, int c, byte[] text, int attr)
                {
                    for (int k = 0; k < text.Length; k++)
                        if (c + k >= 0 && c + k < 80)
                        {
                            s[r * 160 + 2 * (c + k)] = text[k];
                            s[r * 160 + 2 * (c + k) + 1] = (byte)attr;
                        }
                }

                static byte[] Fill(byte b, int n) => Enumerable.Repeat(b, n).ToArray();
                static byte[] Cat(params byte[][] parts) => parts.SelectMany(x => x).ToArray();

                int NORMAL, HIGHLIGHT, SELECTED, MENU, HELP, SHOWONLY, ACTIVE, VALUE;

                public byte[] Screen(out List<uint> expectedReads)
                {
                    s = (byte[])parentScreen.Clone();
                    var palette = t.palette;
                    NORMAL = palette[0]; HIGHLIGHT = palette[1]; SELECTED = palette[2]; MENU = palette[4];
                    HELP = palette[5]; SHOWONLY = palette[6]; ACTIVE = palette[7]; VALUE = palette[t.valueRole];
                    Put(21, 0, Cat(new byte[] { 192 }, Fill(196, 54), new byte[] { 193 }, Fill(196, 23), new byte[] { 217 }), NORMAL);
                    var hints = SetupScreen.ExtensionFooter(t.tabbed);
                    for (int line = 0; line < 3; line++) Put(22 + line, 0, Bytes(hints.Substring(80 * line, 80)), HELP);
                    Put(1, 0, Fill(32, 80), MENU);
                    for (int r = 2; r < 21; r++) Put(r, 0, Fill(32, 80), NORMAL);
                    Put(2, 0, Cat(new byte[] { 0xda }, Fill(0xc4, 78), new byte[] { 0xbf }), NORMAL);
                    Put(2, 55, new byte[] { 0xc2 }, NORMAL);
                    for (int r = 3; r < 21; r++)
                        foreach (int c in new[] { 0, 55, 79 }) Put(r, c, new byte[] { 0xb3 }, NORMAL);
                    Put(4, 55, Cat(new byte[] { 0xc3 }, Fill(0xc4, 23), new byte[] { 0xb4 }), NORMAL);
                    var text = Slice(lang, strings + 80, 110);
                    Put(3, 63, Slice(text, 0, 9), HELP);
                    Put(5, 57, Slice(text, 9, 13), HELP);
                    int level = Enumerable.Range(57, 22).Count(c => parentScreen[5 * 160 + 2 * c] == 16);
                    var p = Parent(top);
                    while (p != null)
                    {
                        level++;
                        p = Parent(p.Value);
                    }
                    level += 1 - (t.tabbed ? 1 : 0);
                    Put(5, 70, Fill(0x10, Math.Min(9, Math.Max(0, level))), HELP);
                    p = Parent(top);
                    if (p == null || (t.tabbed && Parent(p.Value) == null))
                    {
                        Put(1, 0, Slice(lang, strings, 80), MENU);
                        if (t.tabbed)
                        {
                            int col = lang[addr[p.Value]], length = lang[addr[p.Value] + 2];
                            for (int c = col; c < col + length; c++) s[160 + 2 * c + 1] = (byte)ACTIVE;
                        }
                    }
                    else
                    {
                        var title = RStrip(Label(p.Value));
                        Put(1, (80 - title.Length) / 2, title, MENU);
                    }
                    expectedReads = new List<uint>();
                    int row = 3, d = top, room = 18;
                    bool first = true, more = true;
                    while (true)
                    {
                        if (Hidden(d))
                        {
                            if (Last(d))
                            {
                                more = false;
                                break;
                            }
                            d++;
                            continue;
                        }
                        if (!first && Gap(d))
                        {
                            row++;
                            room--;
                            if (room == 0) break;
                        }
                        first = false;
                        DrawRow(d, row, expectedReads);
                        // the bar of a converted classic setup, when the host page's own selected line has it
                        if (d == sel && Enumerable.Range(3, 19).Any(r => parentScreen[r * 160 + 3] == SELECTED && parentScreen[r * 160 + 103] == SELECTED))
                            for (int c = 1; c <= 51; c++) s[row * 160 + 2 * c + 1] = (byte)SELECTED;
                        row++;
                        room--;
                        if (room == 0)
                        {
                            // full: the arrow only when a shown row follows
                            more = false;
                            while (!Last(d))
                            {
                                d++;
                                if (!Hidden(d))
                                {
                                    more = true;
                                    break;
                                }
                            }
                            break;
                        }
                        if (Last(d))
                        {
                            more = false;
                            break;
                        }
                        d++;
                    }
                    if (more) Put(20, 53, new byte[] { 0x19 }, HIGHLIGHT);
                    d = top;
                    while (!First(d))
                    {
                        d--;
                        if (!Hidden(d))
                        {
                            Put(3, 53, new byte[] { 0x18 }, HIGHLIGHT);
                            break;
                        }
                    }
                    int i = sel;
                    if ((flags[i] & 16) != 0)
                    {
                        int label = Word(lang, addr[i] + 8);
                        int ptr = label + 41;
                        if ((flags[i] & 128) != 0) ptr += (lang[ptr + 7] & 128) != 0 ? 10 : 8;
                        int start = label - 2 - Word(lang, label - 2);
                        int r = 7;
                        while (r <= 20)
                        {
                            int count = lang[ptr];
                            if (count == 0) break;
                            var line = Slice(lang, start, count).Where(c => c != 10).Select(c => c >= 32 && c < 127 ? c : (byte)63).ToArray();
                            Put(r, 57, line, HELP);
                            start += count;
                            ptr++;
                            r++;
                        }
                    }
                    if (popup != null)
                    {
                        if (popup.List) OptionBox();
                        else NumberBox();
                    }
                    return s;
                }

                void DrawRow(int d, int r, List<uint> reads)
                {
                    int f = flags[d];
                    if (Mask(d) == 0 && !Placeholder(d)) Put(r, 1, new byte[] { 0x10 }, NORMAL);
                    int attr = Placeholder(d) ? (d == sel ? SELECTED : SHOWONLY) : Locked(d) ? SHOWONLY : NORMAL;
                    var text = Cat((f & 64) != 0 ? new byte[] { 0xc4, 32 } : new byte[0], Label(d));
                    Put(r, 3, Slice(text, 0, 27), attr);
                    if ((f & 128) != 0)
                    {
                        int livePtr = Word(lang, addr[d] + 8) + 41;
                        uint address = BitConverter.ToUInt32(lang, livePtr);
                        int mask = Word(lang, livePtr + 4), shift = lang[livePtr + 6], fmt = lang[livePtr + 7];
                        bool table = NftAction.IsRomsipAddress(address);
                        reads.Add(table ? 0x800000F0u : address);
                        long raw = ((table ? t.LoadedRomsip(address, t.registerSample) : t.registerSample) >> shift) & mask;
                        string digits = fmt == 1 ? (raw + 1) + "T" : (fmt & 32) != 0 ? raw.ToString("X") : raw.ToString();
                        if ((fmt & 128) != 0)
                        {
                            int mapping = Word(lang, livePtr + 8);
                            for (int j = 0; j < lang[mapping]; j++)
                            {
                                int at = mapping + 1 + j * 4;
                                int keyBits = Word(lang, at), idx = lang[at + 2], length = lang[at + 3];
                                if (keyBits == raw)
                                {
                                    int option = R(d).Options + idx * 30;
                                    digits = Encoding.ASCII.GetString(lang, option, length);
                                    break;
                                }
                            }
                        }
                        var inline = Bytes(" (" + digits + ") ");
                        Put(r, 31 - inline.Length, inline, NORMAL);
                    }
                    if (Placeholder(d)) return;
                    attr = d == sel ? SELECTED : Locked(d) ? SHOWONLY : VALUE;
                    if (Mask(d) == 0)
                    {
                        Put(r, 31, RStrip(Slice(lang, R(d).Options, 22)), attr);
                        return;
                    }
                    byte[] value;
                    if (Numeric(d)) value = Bytes(Values[d].ToString(HexInput(d) ? "X2" : "D"));
                    else
                    {
                        int k = Math.Min(Values[d], Maximum(d) + 1);
                        value = RStrip(Option(d, k, 22));
                        if (value.Length == 0) value = new byte[] { 32 };
                    }
                    Put(r, 31, Cat(new byte[] { (byte)'[' }, value, new byte[] { (byte)']' }), attr);
                }

                void Box(int r0, int c0, int w, int h)
                {
                    for (int k = 0; k < h; k++)
                    {
                        byte left, mid, right;
                        if (k == 0) { left = 0xda; mid = 0xc4; right = 0xbf; }
                        else if (k == h - 1) { left = 0xc0; mid = 0xc4; right = 0xd9; }
                        else { left = 0xb3; mid = 32; right = 0xb3; }
                        Put(r0 + k, c0, Cat(new[] { left }, Fill(mid, w - 2), new[] { right }), NORMAL);
                        if (k != 0)
                            foreach (int c in new[] { c0 + w, c0 + w + 1 }) s[(r0 + k) * 160 + 2 * c + 1] = 8;
                    }
                    if (r0 + h < 25)
                        for (int c = c0 + 2; c < c0 + w + 2; c++) s[(r0 + h) * 160 + 2 * c + 1] = 8;
                    var title = RStrip(Label(sel));
                    Put(r0, c0 + 1 + (w - 4 - title.Length) / 2, Cat(new byte[] { 32 }, title, new byte[] { 32 }), MENU);
                }

                void OptionBox()
                {
                    int i = sel, choice = popup.A, first = popup.B;
                    int inner = OptionWidth();
                    var c = Choices(i);
                    int visible = Math.Min(12, c.Count);
                    int w = inner + 2, c0 = (80 - w) / 2, r0 = (25 - (visible + 5)) / 2;
                    Box(r0, c0, w, visible + 5);
                    for (int k = 0; k < visible; k++)
                    {
                        int j = first + k, v = c[j];
                        var text = RStrip(Option(i, v, 30));
                        var line = Cat(new byte[] { 32 }, text, Fill((byte)'.', Math.Max(0, inner - 5 - text.Length)),
                            new byte[] { (byte)'[', v == Values[i] ? (byte)0xfe : (byte)32, (byte)']', 32 });
                        Put(r0 + 1 + k, c0 + 1, line, j == choice ? SELECTED : NORMAL);
                    }
                    if (first > 0) Put(r0 + 1, c0 + inner + 1, new byte[] { 0x18 }, HIGHLIGHT);
                    if (first + visible <= c.Count - 1) Put(r0 + visible, c0 + inner + 1, new byte[] { 0x19 }, HIGHLIGHT);
                    Put(r0 + visible + 1, c0, Cat(new byte[] { 0xc3 }, Fill(0xc4, inner), new byte[] { 0xb4 }), NORMAL);
                    var text2 = Slice(lang, strings + 80, 110);
                    Put(r0 + visible + 2, c0 + 1 + (inner - 20) / 2, Slice(text2, 22, 20), HELP);
                    Put(r0 + visible + 3, c0 + 1 + (inner - 9) / 2, Slice(text2, 42, 9), HELP);
                }

                void NumberBox()
                {
                    int i = sel, typed = popup.A, value = popup.B;
                    int w = Math.Max(40, RStrip(Label(i)).Length + 6), inner = w - 2, c0 = (80 - w) / 2, r0 = 9;
                    Box(r0, c0, w, 6);
                    var text = Slice(lang, strings + 80, 110);
                    var limit = Cat(Slice(text, 73, 14), Bytes(Maximum(i).ToString(HexInput(i) ? "X2" : "D")));
                    Put(r0 + 1, c0 + 1 + (inner - limit.Length) / 2, limit, NORMAL);
                    Put(r0 + 3, c0 + 3, HexInput(i) ? Bytes("Key in a HEX number : ") : Slice(text, 51, 22), NORMAL);
                    var digits = Bytes((typed != 0 ? value.ToString(HexInput(i) ? "X" : "D").PadLeft(typed, '0') : "").PadRight(6));
                    Put(r0 + 3, c0 + 25, digits, SELECTED);
                    Put(r0 + 4, c0 + 1 + (inner - 23) / 2, Slice(text, 87, 23), HELP);
                }
            }
        }
    }
}
