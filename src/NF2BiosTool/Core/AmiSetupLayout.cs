using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Changes to the lines of the AMI setup pages. The items, the menu bar and the pages are one block between other data and code
    /// of SETSVR_CSEG, so it is laid out again for every change: records move, the words that point at them follow, and the block
    /// must stay within its room. No BIOS code points into the block: setup gets to it through the words behind "$MPT" only, and
    /// finds an item through the line that shows it.
    ///
    /// The room is the block itself and the zeros that pad it to 16 bytes, and the place AddRoom adds (AmiSetupRoom.cs), which takes
    /// what doesn't fit in the block: pages, and behind them items. Bytes a change frees are filled with F4h, so that the
    /// next one can tell them from data.
    /// </summary>
    public sealed partial class AmiSetup
    {
        private const byte Filler = 0xF4;
        private const int DependsLength = 2;

        /// <summary>An item or a line of a page. Pointers in Data hold the old offsets until the block is written.</summary>
        private sealed class Record
        {
            public int Old = -1;
            public byte[] Data;
            public int ItemAt = -1, PageAt = -1;  // where Data points at an item or a page
        }

        private sealed class Layout
        {
            /// <summary>The last ItemsAdded of them go into the added part.</summary>
            public List<Record> Items;
            public int ItemsAdded;
            /// <summary>The menu bar, then the pages: old offset and lines, the title lines too.</summary>
            public List<KeyValuePair<int, List<Record>>> Pages;

            public List<Record> Page(AmiSetupPage page) { return Pages.First(p => p.Key == page.Offset).Value; }
            public Record Item(AmiSetupItem item) { return Items.First(i => i.Old == item.Offset); }
            public int Length { get { return Items.Sum(i => i.Data.Length) + 1 + Pages.Sum(PageLength); } }
            public static int PageLength(KeyValuePair<int, List<Record>> page) { return page.Value.Sum(l => l.Data.Length) + 1; }
        }

        /// <summary>First offset behind the room of the block.</summary>
        private int RoomEnd
        {
            get
            {
                int p = pagesEnd;
                if (p < code.Length && code[p] == Filler) { while (p < code.Length && code[p] == Filler) p++; return p; }
                while (p < code.Length && (p & 15) != 0 && code[p] == 0) p++;
                return p;
            }
        }

        /// <summary>Bytes left for more lines. A line that shows an item takes 3, a label line 4, a blank line 2.</summary>
        public int FreeBytes { get { return RoomEnd - pagesEnd + unusedBytes + (extension == null ? 0 : extension.End - extension.PagesEnd); } }

        private Layout ReadLayout()
        {
            Func<int, int, byte[]> cut = (at, length) => code.Skip(at).Take(length).ToArray();
            Func<AmiSetupLine, Record> line = l => new Record
            {
                Old = l.Offset, Data = cut(l.Offset, l.Length),
                ItemAt = l.Kind == AmiLineKind.Item ? 1 : l.DependsAt >= 0 ? l.DependsAt - l.Offset : -1,
                PageAt = l.Kind == AmiLineKind.Page ? 4 : -1,
            };
            var layout = new Layout
            {
                Items = Items.Select(i => new Record { Old = i.Offset, Data = cut(i.Offset, i.Length), ItemAt = i.DependsAt < 0 ? -1 : i.DependsAt - i.Offset }).ToList(),
                Pages = new List<KeyValuePair<int, List<Record>>> { new KeyValuePair<int, List<Record>>(Word(code, barPointer), menuBar.Select(line).ToList()) },
            };
            layout.Pages.AddRange(Pages.Select(p => new KeyValuePair<int, List<Record>>(p.Offset, p.AllLines.Select(line).ToList())));
            return layout;
        }

        /// <summary>Changes the layout and writes it. The change says what it did in edit.Changes; without that nothing is written.</summary>
        private AmiSetupEdit Change(Action<Layout, List<string>, AmiSetupEdit> change, AmiSetupPage removed = null)
        {
            var layout = ReadLayout();
            var edit = new AmiSetupEdit { Slab = (byte[])slabData.Clone(), Language = languageData };
            var texts = new List<string>();
            change(layout, texts, edit);
            if (edit.Changes.Count == 0) return edit;

            int room = RoomEnd - itemsStart, need = layout.Length;
            var unused = UnusedPages.Where(u => RemovePageProblem(u) == null).Select(u => "'" + u.Title + "'").ToList();
            int inBlock = PagesInBlock(layout);
            if (inBlock < 0 && need <= room + (extension == null ? 0 : extension.Length))
                throw new InvalidOperationException("There are enough free bytes, but they are in two places and the pages don't fit in either as they are. Remove or shorten a line first.");
            if (inBlock < 0)
                throw new InvalidOperationException(string.Format("This needs {0} more byte{1} than the setup pages have room for. Hide or remove a line or an item first ({2} byte{3} free now).{4}",
                    need - room - (extension == null ? 0 : extension.Length), need - room - (extension == null ? 0 : extension.Length) == 1 ? "" : "s", FreeBytes, FreeBytes == 1 ? "" : "s",
                    unused.Count == 0 ? "" : " No menu entry opens the page" + (unused.Count == 1 ? " " : "s ") + string.Join(" and ", unused) + ", so removing " + (unused.Count == 1 ? "it" : "them") + " costs nothing and frees room.") +
                    (RoomToAdd > 0 ? " Make room on the BIOS patches page adds " + RoomToAdd + " bytes." : ""));
            var itemMoves = new Dictionary<int, int>();
            var pageMoves = new Dictionary<int, int>();
            int p = itemsStart, itemsInBlock = layout.Items.Count - layout.ItemsAdded;
            foreach (var item in layout.Items.Take(itemsInBlock)) { itemMoves.Add(item.Old, p); p += item.Data.Length; }
            p++;
            for (int i = 0; i < layout.Pages.Count; i++)
            {
                if (i == inBlock) p = extension.Start;
                pageMoves.Add(layout.Pages[i].Key, p);
                p += Layout.PageLength(layout.Pages[i]);
            }
            if (inBlock == layout.Pages.Count && extension != null) p = extension.Start;
            foreach (var item in layout.Items.Skip(itemsInBlock)) { itemMoves.Add(item.Old, p); p += item.Data.Length; }

            p = codeStart + itemsStart;
            Action<Record> write = record =>
            {
                record.Data.CopyTo(edit.Slab, p);
                if (record.ItemAt >= 0) Put(edit.Slab, p + record.ItemAt, itemMoves[Word(record.Data, record.ItemAt)]);
                if (record.PageAt >= 0) Put(edit.Slab, p + record.PageAt, pageMoves[Word(record.Data, record.PageAt)]);
                p += record.Data.Length;
            };
            foreach (var item in layout.Items.Take(itemsInBlock)) write(item);
            edit.Slab[p++] = 0;
            int blockEnd = codeStart + itemsStart + room;
            foreach (var page in layout.Pages.Take(inBlock)) { foreach (var line in page.Value) write(line); edit.Slab[p++] = 0; }
            if (need != pagesEnd - itemsStart || extension != null)
                while (p < blockEnd) edit.Slab[p++] = Filler;
            if (extension != null)
            {
                p = SlabAt(extension.Start);
                foreach (var page in layout.Pages.Skip(inBlock)) { foreach (var line in page.Value) write(line); edit.Slab[p++] = 0; }
                foreach (var item in layout.Items.Skip(itemsInBlock)) write(item);
                while (p < SlabAt(extension.Start) + extension.Length) edit.Slab[p++] = Filler;
            }
            Put(edit.Slab, codeStart + barPointer, pageMoves[layout.Pages[0].Key]);
            if (texts.Count > 0) edit.Language = AddTexts(languageData, texts);
            VerifyLayout(edit, layout, itemMoves, pageMoves, room, removed);
            return edit;
        }

        /// <summary>Reads the result again: the records must come back as they were laid out, and every page must still have its menu entry (but one removed on purpose).</summary>
        private void VerifyLayout(AmiSetupEdit edit, Layout layout, Dictionary<int, int> itemMoves, Dictionary<int, int> pageMoves, int room, AmiSetupPage removed)
        {
            AmiSetup after;
            try { after = Parse(edit.Slab, edit.Language); }
            catch (FormatException ex) { throw new InvalidOperationException("The changed setup could not be read back. Nothing was changed. " + ex.Message, ex); }
            bool same = after.strings.Take(strings.Length).SequenceEqual(strings) &&
                after.Items.Select(i => i.Offset).SequenceEqual(layout.Items.Select(i => itemMoves[i.Old])) &&
                after.Items.Select(i => i.Length).SequenceEqual(layout.Items.Select(i => i.Data.Length)) &&
                after.Pages.Select(p => p.Offset).SequenceEqual(layout.Pages.Skip(1).Select(p => pageMoves[p.Key])) &&
                after.Pages.Select(p => p.AllLines.Count).SequenceEqual(layout.Pages.Skip(1).Select(p => p.Value.Count)) &&
                after.RoomEnd - after.itemsStart == room && after.defaults != null == (defaults != null);
            for (int i = 0; same && i < code.Length; i++)
                same = code[i] == after.code[i] || i >= itemsStart && i < itemsStart + room || extension != null && i >= extension.Start && i < extension.End || i == barPointer || i == barPointer + 1;
            if (!same) throw new InvalidOperationException("The changed setup did not read back correctly. Nothing was changed.");
            var reached = Reached(after).Select(p => p.Offset).ToList();
            var lost = Reached(this).FirstOrDefault(p => p != removed && !reached.Contains(pageMoves[p.Offset]));
            if (lost != null) throw new InvalidOperationException(string.Format("Then nothing would open the page {0} any more.", lost.Title));
        }

        private static HashSet<AmiSetupPage> Reached(AmiSetup setup)
        {
            var seen = new HashSet<AmiSetupPage>();
            var todo = new Stack<AmiSetupPage>(setup.Tabs);
            while (todo.Count > 0)
            {
                var page = todo.Pop();
                if (seen.Add(page)) foreach (var line in page.Lines.Where(l => l.Target != null)) todo.Push(line.Target);
            }
            return seen;
        }

        /// <summary>The setup lines of a page in its current order, by their place in the page's Lines.</summary>
        private static List<Record> Take(Layout layout, AmiSetupPage page, IEnumerable<AmiSetupLine> lines)
        {
            var records = layout.Page(page);
            return lines.Select(l => records.First(r => r.Old == l.Offset)).OrderBy(records.IndexOf).ToList();
        }

        private static string Names(IEnumerable<AmiSetupLine> lines)
        {
            return string.Join(", ", lines.Select(LineName));
        }

        public static string LineName(AmiSetupLine line)
        {
            if (line.Kind == AmiLineKind.Gap) return line.GapStyle == 0 ? "blank line" : "separator";
            return line.Text.Trim().Length > 0 ? line.Text.Trim() : "empty text line";
        }

        /// <summary>Moves lines of a page up (-1) or down (1).</summary>
        public AmiSetupEdit MoveLines(AmiSetupPage page, IList<AmiSetupLine> lines, int step)
        {
            return Change((layout, texts, edit) =>
            {
                var records = layout.Page(page);
                var moving = Take(layout, page, lines);
                int first = page.TitleLines, last = records.Count - 1;
                if (step > 0) moving.Reverse();
                foreach (var record in moving)
                {
                    int at = records.IndexOf(record), to = at + Math.Sign(step);
                    // a block at the edge stays together
                    if (to < first || to > last || moving.Contains(records[to])) continue;
                    records.RemoveAt(at);
                    records.Insert(to, record);
                    if (edit.Changes.Count == 0) edit.Changes.Add(string.Format("{0}: moved {1} {2}", page.Title, Names(lines), step < 0 ? "up" : "down"));
                }
            });
        }

        /// <summary>Moves lines to the end of another page.</summary>
        public AmiSetupEdit MoveToPage(AmiSetupPage page, IList<AmiSetupLine> lines, AmiSetupPage target)
        {
            return Change((layout, texts, edit) =>
            {
                if (page == target || lines.Count == 0) return;
                var twice = lines.FirstOrDefault(l => l.Item != null && l.Item.Pages.Contains(target));
                if (twice != null) throw new InvalidOperationException(string.Format("{0} is already on the page {1}.", twice.Text.Trim(), target.Title));
                var moving = Take(layout, page, lines);
                layout.Page(page).RemoveAll(moving.Contains);
                layout.Page(target).AddRange(moving);
                edit.Changes.Add(string.Format("moved {0} from {1} to {2}", Names(lines), page.Title, target.Title));
            });
        }


        /// <summary>Takes lines off a page. Items stay in the BIOS with their CMOS bits and defaults; gaps and label lines are gone.</summary>
        public AmiSetupEdit TakeOff(AmiSetupPage page, IList<AmiSetupLine> lines)
        {
            return Change((layout, texts, edit) =>
            {
                var fixedLine = lines.FirstOrDefault(l => !CanTakeOff(l));
                if (fixedLine != null) throw new InvalidOperationException(string.Format("{0} can't be taken off the page: there would be no way to bring it back. Hide it instead.", LineName(fixedLine)));
                if (lines.Count == 0) return;
                var going = Take(layout, page, lines);
                layout.Page(page).RemoveAll(going.Contains);
                edit.Changes.Add(string.Format("{0}: took off {1}", page.Title, Names(lines)));
            });
        }

        public static bool CanTakeOff(AmiSetupLine line) { return line.Kind == AmiLineKind.Item || line.Kind == AmiLineKind.Gap || line.Kind == AmiLineKind.Heading; }

        /// <summary>
        /// Switches lines off or on again, as "Show" of AMIBCP does. They keep their place and defaults. An item has one switch, so it
        /// goes on or off on every page that shows it.
        /// </summary>
        public AmiSetupEdit SetHidden(AmiSetupPage page, IList<AmiSetupLine> lines, bool hidden)
        {
            return Change((layout, texts, edit) =>
            {
                var changed = lines.Where(l => l.Hidden != hidden).ToList();
                foreach (var line in changed) SetFlags(layout, line, FlagHidden, hidden ? FlagHidden : 0);
                if (changed.Count > 0) edit.Changes.Add(string.Format("{0}: {1} {2}", page.Title, hidden ? "hid" : "shows", Names(changed)));
            });
        }

        /// <summary>Changes the access level of items, submenus and commands. What setup does with it depends on the User Access Level setting.</summary>
        public AmiSetupEdit SetAccess(AmiSetupPage page, IList<AmiSetupLine> lines, int access)
        {
            return Change((layout, texts, edit) =>
            {
                if (access < 0 || access >= AccessLevels.Length) throw new ArgumentOutOfRangeException(nameof(access));
                var changed = lines.Where(l => l.HasAccess && l.Access != access).ToList();
                foreach (var line in changed) SetFlags(layout, line, AccessMask, access);
                if (changed.Count > 0) edit.Changes.Add(string.Format("{0}: access level of {1} -> {2}", page?.Title ?? "Setup", Names(changed), AccessLevels[access]));
            });
        }

        private static void SetFlags(Layout layout, AmiSetupLine line, int mask, int value)
        {
            var record = line.Item != null ? layout.Item(line.Item) : layout.Pages.SelectMany(p => p.Value).First(r => r.Old == line.Offset);
            int at = line.FlagsAt - record.Old;
            record.Data[at] = (byte)(record.Data[at] & ~mask | value);
        }

        /// <summary>Setup can draw the item: it has options or BIOS code that gives them.</summary>
        public static bool CanShow(AmiSetupItem item) { return item.Kind != AmiItemKind.Options || item.Options.Count > 0 || item.OptionsFromCode; }

        /// <summary>Shows items on a page, behind a line or at the end.</summary>
        public AmiSetupEdit ShowItems(IList<AmiSetupItem> items, AmiSetupPage page, AmiSetupLine behind = null)
        {
            return Change((layout, texts, edit) =>
            {
                foreach (var item in behind == null ? items : items.Reverse())
                {
                    if (!CanShow(item)) throw new InvalidOperationException(string.Format("{0} has no options in this BIOS, so setup can't show it.", item.Name.Trim()));
                    if (item.Pages.Contains(page)) throw new InvalidOperationException(string.Format("{0} is already on the page {1}.", item.Name.Trim(), page.Title));
                    Insert(layout, page, behind, new Record { Data = new byte[] { 0x41, (byte)item.Offset, (byte)(item.Offset >> 8) }, ItemAt = 1 });
                    edit.Changes.Add(string.Format("{0}: shows {1}", page.Title, item.Name.Trim()));
                }
            });
        }

        private static void Insert(Layout layout, AmiSetupPage page, AmiSetupLine behind, Record record)
        {
            var records = layout.Page(page);
            int at = behind == null ? records.Count : records.FindIndex(r => r.Old == behind.Offset) + 1;
            records.Insert(at, record);
        }

        /// <summary>A blank line (0), a single (1) or a double line (2) behind a line of the page or at its end.</summary>
        public AmiSetupEdit InsertGap(AmiSetupPage page, AmiSetupLine behind, int style)
        {
            return Change((layout, texts, edit) =>
            {
                Insert(layout, page, behind, new Record { Data = new byte[] { 0x43, (byte)style } });
                edit.Changes.Add(string.Format("{0}: added a {1}", page.Title, style == 0 ? "blank line" : "separator"));
            });
        }

        public AmiSetupEdit InsertLabel(AmiSetupPage page, AmiSetupLine behind, string text)
        {
            return Change((layout, texts, edit) =>
            {
                text = (text ?? "").TrimEnd();
                if (text.Length == 0) throw new InvalidOperationException("The text must not be empty.");
                Check(text, MaxHeading, "The text");
                int number = TextNumber(text, texts);
                Insert(layout, page, behind, new Record { Data = new byte[] { 0x44, 0, (byte)number, (byte)(number >> 8) } });
                edit.Changes.Add(string.Format("{0}: added the text line '{1}'", page.Title, text.Trim()));
            });
        }

        /// <summary>The longest text line this image has.</summary>
        public int MaxHeading { get { return Pages.SelectMany(p => p.AllLines).Where(l => l.Kind == AmiLineKind.Heading).Max(l => l.Text.Length); } }

        /// <summary>Null when the item can be removed for good, else why not.</summary>
        public string RemoveProblem(AmiSetupItem item, ICollection<AmiSetupItem> together = null)
        {
            if (item.Pages.Count > 0) return item.Name.Trim() + " is still on a page. Take it off first.";
            var user = Items.FirstOrDefault(i => i.DependsOn == item && i != item && (together == null || !together.Contains(i)));
            return user != null ? string.Format("{0} depends on {1}.", user.Name.Trim(), item.Name.Trim()) : null;
        }

        /// <summary>Removes items that are on no page, which frees their bytes for other lines. Their CMOS bits keep getting defaults.</summary>
        public AmiSetupEdit RemoveItems(IList<AmiSetupItem> items)
        {
            return SyncWrites(Change((layout, texts, edit) =>
            {
                foreach (var item in items)
                {
                    string problem = RemoveProblem(item, items);
                    if (problem != null) throw new InvalidOperationException(problem);
                    layout.Items.Remove(layout.Item(item));
                    edit.Changes.Add("removed " + item.Name.Trim());
                }
            }));
        }

        /// <summary>Null when a dependency can be set, else why not. Setup lets the BIOS code of an item overrule it.</summary>
        public static string DependsProblem(AmiSetupItem item)
        {
            if (item.HasCode) return "BIOS code sets this item up and decides when it is shown.";
            return item.Kind == AmiItemKind.Number || item.Kind == AmiItemKind.Options && item.Options.Count > 0 ? null : "Only items with a list of options or a typed number can depend on another one.";
        }

        /// <summary>
        /// Hides the item while the other one has one of the values; no other item, or no values, takes the dependency away. Setup
        /// leaves the line out then, and draws the page again when the value changes.
        /// </summary>
        public AmiSetupEdit SetDepends(AmiSetupItem item, AmiSetupItem other, IList<int> values)
        {
            return SyncWrites(Change((layout, texts, edit) =>
            {
                string problem = DependsProblem(item);
                if (problem != null) throw new InvalidOperationException(problem);
                values = (values ?? new int[0]).Distinct().OrderBy(v => v).ToList();
                if (values.Count == 0) other = null;
                if (other == item) throw new InvalidOperationException("An item can't depend on itself.");
                if (other == item.DependsOn && (other == null || values.SequenceEqual(item.HiddenBy.OrderBy(v => v)))) return;
                if (other != null && (other.Kind != AmiItemKind.Options || values.Any(v => v < 0 || v > 0x7F || v >= 1 << other.Fields[0].Value)))
                    throw new InvalidOperationException(string.Format("{0} can't be used for this.", other.Name.Trim()));
                for (var up = other; up != null && up.DependsOn != up; up = up.DependsOn)
                    if (up.DependsOn == item) throw new InvalidOperationException(string.Format("{0} already depends on {1}.", other.Name.Trim(), item.Name.Trim()));

                var record = layout.Item(item);
                var data = record.Data.ToList();
                // behind the type, name, CMOS word, flags, list byte or number range, and help: the dependency comes before the options
                int at = item.Kind == AmiItemKind.Number ? data.Count : item.OptionsAt - item.Offset - 1;
                if (item.DependsAt >= 0)
                {
                    at = item.DependsAt - item.Offset;
                    data.RemoveRange(at, DependsLength + item.HiddenBy.Count);
                }
                data[5] = (byte)(other == null ? data[5] & ~ItemFlagDepends : data[5] | ItemFlagDepends);
                record.ItemAt = -1;
                if (other != null)
                {
                    data.InsertRange(at, new[] { (byte)other.Offset, (byte)(other.Offset >> 8) }.Concat(values.Select((v, i) => (byte)(i == values.Count - 1 ? v | 0x80 : v))));
                    record.ItemAt = at;
                }
                record.Data = data.ToArray();
                edit.Changes.Add(other == null ? "always shown" :
                    string.Format("hidden when {0} is {1}", other.Name.Trim(), string.Join(" or ", values.Select(other.ValueText))));
            }));
        }
    }
}
