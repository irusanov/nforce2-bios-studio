using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>A top-level tab of a tabbed setup (ASUS style: Main, Advanced, Power, ... Exit).</summary>
    public sealed class SetupTab
    {
        public int Page { get; set; }
        public string Label { get; set; }
        /// <summary>F000 offset of the 3-byte entry (page, label pointer).</summary>
        public int Entry { get; set; }
        /// <summary>For a tab made by Add: the blank label the slot had before. -1 on the BIOS's own tabs.</summary>
        internal int BlankLabel { get; set; } = -1;
        /// <summary>The tab was added by the tool (it can be removed again).</summary>
        public bool Added { get { return BlankLabel >= 0; } }
        public override string ToString() { return Label + " (page " + Page + ")"; }
    }

    /// <summary>
    /// Tabbed Award 6.00PG setups (ASUS A7N8X and similar) have no blue main menu: awardext loads a tab table into
    /// [bp+304h] (start) and [bp+302h] (end) with 'mov si,start; mov [bp+304h],si'. Each 3-byte entry is the page byte
    /// (FFh = empty slot) and an F000 pointer to the tab label record: column byte, attribute byte, string word (index, group), 00.
    /// Pages a tab opens are top-level pages that no item record opens.
    /// </summary>
    public static class SetupTabs
    {
        private const int F = 0x10000;

        internal static IEnumerable<KeyValuePair<int, int>> Tables(byte[] ext)
        {
            if (ext == null) yield break;
            for (int i = 0; i + 14 <= ext.Length; i++)
            {
                // mov si,end; mov [bp+302h],si; mov si,start; mov [bp+304h],si
                if (ext[i] != 0xBE || ext[i + 3] != 0x89 || ext[i + 4] != 0xB6 || ext[i + 5] != 0x02 || ext[i + 6] != 0x03) continue;
                if (ext[i + 7] != 0xBE || ext[i + 10] != 0x89 || ext[i + 11] != 0xB6 || ext[i + 12] != 0x04 || ext[i + 13] != 0x03) continue;
                int end = W(ext, i + 1), start = W(ext, i + 8);
                if (end <= start || (end - start) % 3 != 0 || end - start > 3 * 16) continue;
                yield return new KeyValuePair<int, int>(start, end);
            }
        }

        public static List<SetupTab> Detect(byte[] sys, byte[] lang, byte[] ext)
        {
            var classic = ClassicTabs.Read(ext);
            return classic != null ? classic.Tabs : ReadTabs(sys, lang, Tables(ext));
        }

        internal static List<SetupTab> ReadTabs(byte[] sys, byte[] lang, LayoutFormat format)
        {
            return format.ClassicTabs != null ? format.ClassicTabs.Tabs : ReadTabs(sys, lang, format.TabTables);
        }

        internal static List<SetupTab> ReadTabs(byte[] sys, byte[] lang, IEnumerable<KeyValuePair<int, int>> tables)
        {
            var tabs = new List<SetupTab>();
            if (sys == null || sys.Length < 0x20000) return tabs;
            foreach (var table in tables)
            {
                int start = table.Key, end = table.Value;
                var list = new List<SetupTab>();
                bool ok = true;
                for (int e = start; e < end && ok; e += 3)
                {
                    int page = sys[F + e];
                    int ptr = W(sys, F + e + 1);
                    if (page == 0xFF) continue;
                    if (ptr < 0x100 || F + ptr + 4 > sys.Length) { ok = false; break; }
                    string label = null;
                    try
                    {
                        var raw = TweaksMenu.RawTextOf(sys, lang, W(sys, F + ptr + 2));
                        if (raw != null) label = new string(raw.Where(b => b >= 0x20 && b < 0x7F).Select(b => (char)b).ToArray()).Trim();
                    }
                    catch (Exception) { }
                    list.Add(new SetupTab { Page = page, Label = string.IsNullOrEmpty(label) ? "Tab " + (list.Count + 1) : label, Entry = e,
                        BlankLabel = BlankLabelOf(sys, lang, table, ptr) });
                }
                if (ok && list.Count >= 2) return list;
            }
            return tabs;
        }

        /// <summary>
        /// The blank string an added tab's label record had. The label records lie side by side (5 bytes each) and use
        /// consecutive string numbers, so the other tabs give the original number. -1 when the record still has it,
        /// or when that string isn't blank (one of the BIOS's own tabs).
        /// </summary>
        private static int BlankLabelOf(byte[] sys, byte[] lang, KeyValuePair<int, int> table, int ptr)
        {
            if (lang == null || !IsLabelRecord(sys, ptr)) return -1;
            var votes = new List<int>();
            for (int e = table.Key; e < table.Value; e += 3)
            {
                int p = W(sys, F + e + 1);
                if (p != ptr && (p - ptr) % 5 == 0 && IsLabelRecord(sys, p)) votes.Add(W(sys, F + p + 2) + (ptr - p) / 5);
            }
            var best = votes.GroupBy(v => v).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (best == null || best.Count() < 2 || best.Key == W(sys, F + ptr + 2)) return -1;
            var text = TweaksMenu.RawTextOf(sys, lang, best.Key);
            return text != null && text.Length > 0 && text.All(b => b == 32) ? best.Key : -1;
        }

        private static bool IsLabelRecord(byte[] sys, int p)
        {
            return p >= 0x100 && p + 5 <= 0x10000 && sys[F + p] == 0x20 && sys[F + p + 1] == 0x15 && sys[F + p + 4] == 0;
        }

        /// <summary>F000 offsets of the string words of all tab labels.</summary>
        internal static List<int> LabelWords(byte[] sys, IEnumerable<KeyValuePair<int, int>> tables)
        {
            var words = new List<int>();
            foreach (var table in tables)
                for (int e = table.Key; e < table.Value; e += 3)
                {
                    int p = W(sys, F + e + 1);
                    if (IsLabelRecord(sys, p) && !words.Contains(p + 2)) words.Add(p + 2);
                }
            return words;
        }

        /// <summary>Frees the slot of an added tab: page FFh and the blank label again. The page's records are not touched.</summary>
        internal static void Release(byte[] sys, SetupTab tab)
        {
            if (!tab.Added) throw new InvalidOperationException("'" + tab.Label + "' is one of the BIOS's own tabs.");
            int word = F + W(sys, F + tab.Entry + 1) + 2;
            sys[word] = (byte)tab.BlankLabel;
            sys[word + 1] = (byte)(tab.BlankLabel >> 8);
            sys[F + tab.Entry] = 0xFF;
        }

        public static int Add(byte[] sys, ref byte[] lang, string label)
        {
            var st = TweaksMenu.Detect(sys, lang);
            if (st.Format.ClassicTabs != null)
                throw new InvalidOperationException("Tabs added by the BIOS patches tab come from the main menu. Change back to the classic menu, add the page there and convert again.");
            if (!st.Tabbed || !st.Relocated || st.FreeRecords < 1 || st.NextFreePage < 1)
                throw new InvalidOperationException("A tabbed setup with room for a new page and item is required.");
            var tables = st.Format.TabTables;
            var tabs = ReadTabs(sys, lang, tables);
            var table = tables.First(t => tabs[0].Entry >= t.Key && tabs[0].Entry < t.Value);
            label = (label ?? "").Trim();
            if (label.Length == 0 || label.Any(c => c < 32 || c > 126))
                throw new ArgumentException("Enter a nonempty plain ASCII tab label.");
            var pages = new HashSet<int>(AwardSetup.Parse(sys, lang).Items.Select(i => i.Page));
            var abandoned = tabs.Where(t => t.Added && !pages.Contains(t.Page)).ToList();
            int width = tabs.Where(t => pages.Contains(t.Page)).Sum(t => t.Label.Length + 3);
            if (width + label.Length + 3 > 79)
                throw new ArgumentException("The tab bar has insufficient space for this label.");
            var work = (byte[])sys.Clone();
            // tabs that lost their last line in an earlier version still hold their slots
            foreach (var t in abandoned) Release(work, t);
            for (int e = table.Key; e < table.Value; e += 3)
            {
                if (work[F + e] != 0xFF) continue;
                int p = W(sys, F + e + 1);
                if (p < 0x100 || p + 5 > 65536 || work[F + p] != 0x20 || work[F + p + 1] != 0x15 ||
                    work[F + p + 4] != 0) continue;
                bool shared = false;
                for (int at = table.Key; at < table.Value; at += 3)
                    if (at != e && W(sys, F + at + 1) == p) shared = true;
                if (shared) continue;
                var blank = TweaksMenu.RawTextOf(work, lang, W(work, F + p + 2));
                if (blank == null || blank.Length < label.Length || blank.Any(b => b != 32)) continue;
                // Stage both allocations before publishing the new table entry.
                var copy = (byte[])work.Clone();
                int index;
                var strings = TweaksMenu.AddStrings(lang, new[] { label + " " }, out index, st.StringGroup);
                copy[F + p + 2] = (byte)index;
                copy[F + p + 3] = (byte)st.StringGroup;
                copy[F + e] = (byte)st.NextFreePage;
                TweaksMenu.AddLabelLine(copy, ref strings, st.NextFreePage, TweaksMenu.PlaceholderLabel);
                Array.Copy(copy, sys, sys.Length);
                lang = strings;
                return st.NextFreePage;
            }
            throw new InvalidOperationException("No unused tab slot with a suitable blank label was found.");
        }

        private static int W(byte[] d, int o) { return d[o] | (d[o + 1] << 8); }
    }
}
