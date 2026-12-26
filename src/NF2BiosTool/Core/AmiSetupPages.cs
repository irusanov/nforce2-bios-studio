using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// New, renamed and removed AMI setup pages. A page is its title bar (44 01, the program's name), its own title (44 00), lines
    /// and a 00h; what opens it is a submenu line of another page or an entry of the menu bar (42h, type 01). A submenu with help
    /// takes 21 bytes, 23 with a separator below its title.
    /// </summary>
    public sealed partial class AmiSetup
    {
        private const int NewPage = 0xFFFF;  // stands for the offset of a page that has none yet
        private const int LinkLength = 8;     // without help
        private const byte OpensPage = 1, LinkFlags = 0x03, BarFlags = 0x01;

        /// <summary>The menu bar has two spaces before and behind each name.</summary>
        private const int BarWidth = 80, BarGap = 4;

        /// <summary>Longest name another tab can have.</summary>
        public int MaxTab { get { return BarWidth - BarGap - menuBar.Sum(t => t.Text.Length + BarGap); } }

        /// <summary>Longest text of a submenu line.</summary>
        public int MaxSubmenu { get { return EditableLines.Where(l => l.Kind == AmiLineKind.Page).Select(EditableLabel).Select(l => l.Length).DefaultIfEmpty(30).Max(); } }

        /// <summary>Pages no menu entry opens.</summary>
        public List<AmiSetupPage> UnusedPages
        {
            get
            {
                var reached = Reached(this);
                return Pages.Where(p => !reached.Contains(p)).ToList();
            }
        }

        /// <summary>
        /// A new page behind a submenu line. Lines of the parent page go into it, and the submenu line takes the place of the first
        /// one; without lines it goes behind the given line or to the end. The help is left out when there is no room for it.
        /// </summary>
        public AmiSetupEdit AddPage(AmiSetupPage parent, AmiSetupLine behind, IList<AmiSetupLine> lines, string title, string help)
        {
            return Change((layout, texts, edit) =>
            {
                var link = Link(title, help, NewPage, texts);
                var records = layout.Page(parent);
                var moving = Take(layout, parent, lines);
                int at = moving.Count > 0 ? records.IndexOf(moving[0]) : behind == null ? records.Count : records.FindIndex(r => r.Old == behind.Offset) + 1;
                records.RemoveAll(moving.Contains);
                records.Insert(at, link);
                AddPage(layout, texts, title, moving);
                string note = "";
                if (link.Data.Length > LinkLength && PagesInBlock(layout) < 0)
                {
                    link.Data = link.Data.Take(LinkLength).ToArray();   // the page matters more than the help of its submenu line
                    link.Data[6] = LinkFlags;
                    note = ", without help for its submenu line because there is no room";
                }
                edit.Changes.Add(string.Format("{0}: added the page '{1}'{2}{3}", parent.Title, title.Trim(), lines.Count > 0 ? " with " + Names(lines) : "", note));
            });
        }

        /// <summary>A new page in the menu bar, in front of the last one, which is the exit page.</summary>
        public AmiSetupEdit AddTab(string title)
        {
            return Change((layout, texts, edit) =>
            {
                CheckTitle(title, Math.Min(MaxTab, MaxHeading));
                int name = TextNumber(title.Trim(), texts);
                var bar = layout.Pages[0].Value;
                bar.Insert(bar.Count - 1, new Record { Data = new byte[] { 0x42, (byte)name, (byte)(name >> 8), OpensPage, 0xFF, 0xFF, BarFlags, 0 }, PageAt = 4 });
                AddPage(layout, texts, title, new List<Record>());
                edit.Changes.Add(string.Format("added the page '{0}' to the menu bar", title.Trim()));
            });
        }

        private void AddPage(Layout layout, List<string> texts, string title, List<Record> lines)
        {
            // the title bar is the same on every page; the separator below the title is worth its two bytes only when they are there
            var first = Pages[0].AllLines[0];
            int name = TextNumber(title.Trim(), texts);
            var page = new List<Record>
            {
                new Record { Data = code.Skip(first.Offset).Take(first.Length).ToArray() },
                new Record { Data = new byte[] { 0x44, 0, (byte)name, (byte)(name >> 8) } },
            };
            page.AddRange(lines);
            layout.Pages.Add(new KeyValuePair<int, List<Record>>(NewPage, page));
            page.Insert(2, new Record { Data = new byte[] { 0x43, 1 } });
            if (PagesInBlock(layout) < 0) page.RemoveAt(2);
        }

        private Record Link(string title, string help, int target, List<string> texts)
        {
            CheckTitle(title, Math.Min(MaxSubmenu, MaxHeading));
            help = (help ?? "").Replace("\r", "").TrimEnd();
            CheckHelp(help);
            int name = TextNumber(title.Trim(), texts);
            var data = new List<byte> { 0x42, (byte)name, (byte)(name >> 8), OpensPage, (byte)target, (byte)(target >> 8), LinkFlags, 0 };
            if (help.Length > 0)
            {
                int text = TextNumber(help, texts);
                data[6] |= ItemFlagHelp;
                data.Add((byte)text);
                data.Add((byte)(text >> 8));
            }
            return new Record { Data = data.ToArray(), PageAt = 4 };
        }

        private static void CheckTitle(string title, int max)
        {
            if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("The page needs a title.");
            if (max < 1) throw new InvalidOperationException("The menu bar is full.");
            Check(title.Trim(), max, "The title");
        }

        /// <summary>A submenu line for a page of the BIOS that no menu entry opens.</summary>
        public AmiSetupEdit LinkPage(AmiSetupPage parent, AmiSetupLine behind, AmiSetupPage target, string title, string help)
        {
            return Change((layout, texts, edit) =>
            {
                if (!UnusedPages.Contains(target)) throw new InvalidOperationException(string.Format("The page {0} already has a menu entry.", target.Title));
                if (UnusedPages.Contains(parent)) throw new InvalidOperationException(string.Format("Nothing opens the page {0} itself.", parent.Title));
                Insert(layout, parent, behind, Link(title, help, target.Offset, texts));
                edit.Changes.Add(string.Format("{0}: added a submenu for the page {1}", parent.Title, target.Title));
            });
        }

        /// <summary>Changes the title of a page and, for a page of the menu bar, its name there.</summary>
        public AmiSetupEdit RenamePage(AmiSetupPage page, string title)
        {
            return Change((layout, texts, edit) =>
            {
                var tab = menuBar.FirstOrDefault(t => t.Target == page);
                int max = MaxPageTitle(page);
                CheckTitle(title, max);
                title = title.Trim();
                if (title == page.Title) return;
                int name = TextNumber(title, texts);
                var record = tab != null ? layout.Pages[0].Value[menuBar.IndexOf(tab)] : layout.Page(page)[page.TitleLines - 1];
                Put(record.Data, tab != null ? 1 : 2, name);
                edit.Changes.Add(string.Format("page {0} renamed to {1}", page.Title, title));
            });
        }

        public int MaxPageTitle(AmiSetupPage page)
        {
            var tab = menuBar.FirstOrDefault(t => t.Target == page);
            return tab == null ? MaxHeading : MaxTab + BarGap + tab.Text.Length;
        }

        /// <summary>Null when the page can be removed, else why not.</summary>
        public string RemovePageProblem(AmiSetupPage page)
        {
            if (UnusedPages.Contains(page)) return null;
            if (Tabs.Contains(page) && page == Tabs.Last()) return "The last page of the menu bar can't be removed: it is the way out of setup.";
            var keep = page.Lines.FirstOrDefault(l => l.Kind != AmiLineKind.Item && !CanTakeOff(l));
            return keep == null ? null : string.Format("Move {0} to another page first: there would be no way to bring it back.", LineName(keep));
        }

        /// <summary>Removes a page and what opens it. Its items stay in the BIOS, on no page.</summary>
        public AmiSetupEdit RemovePage(AmiSetupPage page)
        {
            string problem = RemovePageProblem(page);
            if (problem != null) throw new InvalidOperationException(problem);
            return Change((layout, texts, edit) =>
            {
                layout.Pages.RemoveAll(p => p.Key == page.Offset);
                foreach (var other in layout.Pages) other.Value.RemoveAll(l => l.PageAt >= 0 && Word(l.Data, l.PageAt) == page.Offset);
                edit.Changes.Add("removed the page " + page.Title);
            }, page);
        }
    }
}
