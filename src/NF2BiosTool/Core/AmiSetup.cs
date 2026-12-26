using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    public enum AmiItemKind { Options = 1, Date = 2, Time = 3, Password = 4, Number = 6 }

    /// <summary>A setup item of an AMIBIOS 8 image.</summary>
    public sealed class AmiSetupItem
    {
        /// <summary>Offset in the setup section of the SLAB part.</summary>
        public int Offset { get; internal set; }
        public AmiItemKind Kind { get; internal set; }
        public string Name { get; internal set; }
        public string Help { get; internal set; } = "";
        /// <summary>(first CMOS bit counted from index 00h bit 0, number of bits). Date and time have one per part, passwords none.</summary>
        public List<KeyValuePair<int, int>> Fields { get; } = new List<KeyValuePair<int, int>>();
        public List<string> Options { get; } = new List<string>();
        /// <summary>BIOS code picks the options at run time, so the image has no list of them.</summary>
        public bool OptionsFromCode { get; internal set; }
        public int Min { get; internal set; }
        public int Max { get; internal set; }
        /// <summary>A number that is typed and shown in hex.</summary>
        public bool Hex { get; internal set; }
        /// <summary>Offset of the item this one depends on, -1 for none.</summary>
        public int DependsOffset { get; internal set; } = -1;
        public AmiSetupItem DependsOn { get; internal set; }
        /// <summary>The values of DependsOn that hide this item.</summary>
        public List<int> HiddenBy { get; } = new List<int>();
        /// <summary>BIOS code sets this item up when it is drawn, and it also decides if the item is shown or greyed out.</summary>
        public bool HasCode { get; internal set; }
        /// <summary>The value "Load Optimal Defaults" sets, null when the BIOS has none for its CMOS bits.</summary>
        public int? OptimalDefault { get; internal set; }
        /// <summary>The value POST sets when the CMOS battery or checksum is bad.</summary>
        public int? FailSafeDefault { get; internal set; }
        /// <summary>Pages that show the item; empty when none does.</summary>
        public List<AmiSetupPage> Pages { get; } = new List<AmiSetupPage>();

        /// <summary>Where the text numbers are in the setup section, -1 when the item has none.</summary>
        internal int NameAt = -1, HelpAt = -1, OptionsAt = -1, DependsAt = -1, FlagsAt = -1;
        internal int Length;
        /// <summary>The item is switched off by its flags: setup leaves its line out.</summary>
        public bool Hidden { get; internal set; }
        /// <summary>Who can change the item, as a number of AmiSetup.AccessLevels.</summary>
        public int Access { get; internal set; }

        public string PageText { get { return Pages.Count == 0 ? "Not on a page" : string.Join(", ", Pages.Select(p => p.Title)); } }

        public string TypeText
        {
            get
            {
                switch (Kind)
                {
                    case AmiItemKind.Date: return "Date";
                    case AmiItemKind.Time: return "Time";
                    case AmiItemKind.Password: return "Password";
                    case AmiItemKind.Number: return string.Format(Hex ? "Hex number, {0:X}-{1:X}" : "Number, {0}-{1}", Min, Max);
                    default: return OptionsFromCode ? "List, set by BIOS code" : Options.Count == 0 ? "List, options not given" : string.Format("List, {0} option{1}", Options.Count, Options.Count == 1 ? "" : "s");
                }
            }
        }

        /// <summary>The used bits of each CMOS byte.</summary>
        public IEnumerable<KeyValuePair<int, byte>> CmosBytes()
        {
            return Fields.SelectMany(f => Enumerable.Range(f.Key, f.Value)).GroupBy(bit => bit >> 3)
                .Select(g => new KeyValuePair<int, byte>(g.Key, (byte)g.Aggregate(0, (mask, bit) => mask | 1 << (bit & 7))));
        }

        /// <summary>A value as setup shows it.</summary>
        public string ValueText(int value)
        {
            return Kind == AmiItemKind.Options && value < Options.Count ? Options[value] : value.ToString(Hex ? "X" : "D");
        }


        public string DependsText
        {
            get
            {
                if (DependsOn == null) return "";
                return string.Format("Hidden when {0} is {1}", DependsOn.Name.Trim(), string.Join(" or ", HiddenBy.Select(DependsOn.ValueText)));
            }
        }

        public string CmosText
        {
            get
            {
                if (Fields.Count == 0) return "not decoded";
                return string.Join(", ", CmosBytes().Select(c => string.Format("{0:X2}h / {1:X2}h", c.Key, c.Value)));
            }
        }
    }

    public enum AmiLineKind { Heading, Gap, Item, Info, Page, Command }

    /// <summary>A line of a setup page.</summary>
    public sealed class AmiSetupLine
    {
        public AmiLineKind Kind { get; internal set; }
        public string Text { get; internal set; } = "";
        public string Help { get; internal set; } = "";
        public AmiSetupItem Item { get; internal set; }
        /// <summary>Offset in the setup section.</summary>
        public int Offset { get; internal set; } = -1;
        public int TargetOffset { get; internal set; } = -1;
        public AmiSetupPage Target { get; internal set; }

        /// <summary>What a gap draws: 0 nothing, 1 a single line, 2 a double line.</summary>
        public int GapStyle { get; internal set; }

        internal int TextAt = -1, HelpAt = -1, DependsAt = -1, FlagsAt = -1;
        internal int Length;
        /// <summary>The line is switched off by its flags: it stays on the page but setup leaves it out.</summary>
        public bool Hidden { get; internal set; }
        /// <summary>Who can use an item, submenu or command, as a number of AmiSetup.AccessLevels.</summary>
        public int Access { get; internal set; }
        public bool HasAccess { get { return Kind == AmiLineKind.Item || Kind == AmiLineKind.Page || Kind == AmiLineKind.Command; } }
        /// <summary>The label is a text of the image that belongs to this line. Info lines are drawn by code and keep theirs.</summary>
        public bool CanEditText { get { return TextAt >= 0; } }
        public bool CanEditHelp { get { return HelpAt >= 0; } }
    }

    /// <summary>The image parts after an edit of the setup texts.</summary>
    public sealed class AmiSetupEdit
    {
        public byte[] Slab { get; internal set; }
        public byte[] Language { get; internal set; }
        /// <summary>What changed, for the log. Empty when the texts are the same as before.</summary>
        public List<string> Changes { get; } = new List<string>();
        /// <summary>The ROMSIP tables a setting chooses from, null when the edit leaves them as they are.</summary>
        internal List<byte[]> RomsipStored { get; set; }
        /// <summary>CMOS fields of the settings that show their current value, null when the edit leaves them as they are.</summary>
        internal HashSet<int> Shown { get; set; }
        /// <summary>Settings of the changed setup write the ROMSIP tables (RomsipAmi).</summary>
        public bool ChangesRomsip { get { return AmiRegisterWrites.Detect(Slab).Fields.Any(AmiRegisterWrites.ChangesRomsip); } }
    }

    public sealed class AmiSetupPage
    {
        public int Offset { get; internal set; }
        public string Title { get; internal set; }
        public List<AmiSetupLine> Lines { get; } = new List<AmiSetupLine>();
        /// <summary>The title lines before Lines.</summary>
        internal int TitleLines;
        internal List<AmiSetupLine> AllLines;
    }

    /// <summary>
    /// The setup pages and items of an AMIBIOS 8 image and the CMOS bits they use. This part reads them and changes their texts
    /// (EditTexts); AmiSetupLayout.cs changes the pages and AmiSetupDefaults.cs the defaults. Worked out on the ASRock
    /// K7NF2-RAID 1.20 BIOS. Anything that does not match this format throws instead of giving a half-read setup.
    ///
    /// The SLAB part (1Bh) holds the BIOS segments: section count, header size, (address, size) dwords with bit 31 of the
    /// size = has data, the names, then the data of those sections in order. Setup is in SETSVR_CSEG, where "$MPT" is
    /// followed by a space, a 06h and words pointing at the items and at the menu bar; the pages follow the menu bar.
    /// Texts are numbered strings of the language part (21h).
    ///
    /// Item: kind, name string, CMOS words (one; date 4, time 3), flags. A CMOS word is the bit address in its low 12
    /// bits (index * 8 + bit) and the width in the top 4 (0 = 16 bits). A number then has min, max and a format byte, a list
    /// a byte that is 02h, or 00h without a list (code supplies the options, or the item is not on any page). The flags say what comes next: 80h help string, 20h or
    /// 40h code pointer (40h = code supplies the options), 10h the item it depends on and the values of that item that hide
    /// this one out, the last with bit 7 set. Lists end with the option count and strings.
    ///
    /// Page line: 44h heading (type byte 01h = title of the page), 43h gap (0 blank, 1 single line, 2 double line), 41h item,
    /// 45h text drawn by code, 42h page to open (kind 1) or command (kind 6) with the same flags as an item (04h = a key does the same), 00h end of the page. Option string FFFFh = setup
    /// skips the value.
    ///
    /// Bit 3 of the flags of an item or line (the byte behind the kind of a 43h-45h line) switches it off, bits 0-1 are the access
    /// level of an item, submenu or command; both as AMIBCP 3.37 writes them.
    /// Setup ignores the switch on an entry of the menu bar.
    /// </summary>
    public sealed partial class AmiSetup : CmosMap
    {
        private const int ItemFlagHelp = 0x80, ItemFlagCodeOptions = 0x40, ItemFlagCode = 0x20, ItemFlagDepends = 0x10, FlagHidden = 8, LineFlagKey = 4, AccessMask = 3;
        /// <summary>The names AMIBCP gives the access levels.</summary>
        public static readonly string[] AccessLevels = { "Supervisor", "User", "Extended User", "Reserved" };
        private const string SetupSection = "SETSVR_CSEG";

        private static readonly Tuple<int, int, string>[] ReservedRanges =
        {
            Tuple.Create(0x00, 0x09, "RTC time and date"),
            Tuple.Create(0x0A, 0x0D, "RTC status registers A-D"),
            Tuple.Create(0x0E, 0x0E, "POST diagnostic status"),
            Tuple.Create(0x0F, 0x0F, "Shutdown status"),
            Tuple.Create(0x10, 0x2D, "Standard AT area (drive types, equipment, memory size, HDD parameters)"),
            Tuple.Create(0x2E, 0x2F, "Standard CMOS checksum"),
            Tuple.Create(0x30, 0x31, "Extended memory size"),
            Tuple.Create(0x32, 0x32, "Century"),
        };

        private readonly List<SetupItem> mapItems = new List<SetupItem>();
        private readonly Dictionary<int, AmiSetupItem> byOffset = new Dictionary<int, AmiSetupItem>();
        private byte[] code;
        private string[] strings;
        private byte[] slabData, languageData;
        private int codeStart;  // of the setup section in the SLAB part
        private Extension extension;  // the second place for pages, null when the image has none
        private List<AmiSetupLine> menuBar;
        private int itemsStart, pagesEnd, barPointer, unusedBytes;  // in the setup section

        public List<AmiSetupItem> Items { get; } = new List<AmiSetupItem>();
        /// <summary>The pages of the menu bar, in order.</summary>
        public List<AmiSetupPage> Tabs { get; } = new List<AmiSetupPage>();
        public List<AmiSetupPage> Pages { get; } = new List<AmiSetupPage>();
        public override IEnumerable<SetupItem> MapItems { get { return mapItems; } }

        private AmiSetup() { }

        public static AmiSetup Load(AmiBios bios)
        {
            if (bios == null) throw new ArgumentNullException(nameof(bios));
            var slab = Part(bios, 0x1B);
            var language = Part(bios, 0x21);
            if (slab == null) throw new FormatException("No SLAB part (1Bh).");
            if (language == null) throw new FormatException("No Multilanguage part (21h).");
            var setup = Parse(slab.GetData(), language.GetData());
            setup.romsipProblem = bios.RomsipSettingsProblem ?? RomsipAmi.Problem(setup.slabData);
            setup.romsipStored = bios.RomsipStored;
            var client = Part(bios, 0x04);
            setup.shownProblem = client == null ? "the image has no setup program." : AmiCurrentValues.Problem(client.GetData());
            if (setup.shownProblem == null) setup.shown = new HashSet<int>(AmiCurrentValues.Read(client.GetData()));
            return setup;
        }

        private static AmiModule Part(AmiBios bios, byte id) { return bios.Modules.FirstOrDefault(m => m.PartId == id); }

        /// <summary>Puts an edit into the image it was read from.</summary>
        public static void Replace(AmiBios bios, AmiSetupEdit edit)
        {
            bool romsip = edit.ChangesRomsip;
            if (romsip && bios.RomsipSettingsProblem != null) throw new InvalidOperationException("Settings can't change the ROMSIP tables of this image: " + bios.RomsipSettingsProblem);
            edit.Slab = MultiplierItem.SyncAmi(edit.Slab, edit.Language, edit.Changes);
            var client = Part(bios, 0x04);
            byte[] clientData = client == null ? null : client.GetData(), clientNew = clientData;
            if (client != null && AmiCurrentValues.Problem(clientData) == null)
                clientNew = Parse(edit.Slab, edit.Language).ShowValues(clientData, edit.Shown ?? new HashSet<int>(AmiCurrentValues.Read(clientData)), edit.Changes);
            var language = Part(bios, 0x21);
            if (!language.GetData().SequenceEqual(edit.Language)) bios.ReplaceModule(language, edit.Language, null);
            bios.ReplaceModule(Part(bios, 0x1B), edit.Slab, null);
            if (client != null && !clientNew.SequenceEqual(clientData)) bios.ReplaceModule(client, clientNew, null);
            bool chooses = AmiRegisterWrites.Detect(edit.Slab).Fields.Any(RomsipAmi.IsChooser);
            bios.SetRomsipCopies(romsip, chooses ? edit.RomsipStored ?? bios.RomsipStored : new List<byte[]>());
        }

        public static AmiSetup Parse(byte[] slab, byte[] language)
        {
            if (slab.Length < 4) throw new FormatException("SLAB section table not recognized.");
            var setup = new AmiSetup();
            try
            {
                setup.strings = ReadStrings(language);
                setup.code = Section(slab, SetupSection, out setup.codeStart);
                setup.ReadExtension(slab);
                setup.ReadSetup();
            }
            catch (IndexOutOfRangeException ex)
            {
                throw new FormatException("AMI setup data runs past its end.", ex);
            }
            setup.slabData = slab;
            setup.languageData = language;
            setup.ReadDefaults();
            setup.BuildMap();
            return setup;
        }

        #region Containers

        /// <summary>The data of a named section of the decompressed SLAB part.</summary>
        internal static byte[] Section(byte[] slab, string name, out int start)
        {
            start = -1;
            int count = Word(slab, 0), header = Word(slab, 2);
            int names = 4 + 8 * count;
            if (count == 0 || count > 0x100 || header < names || header > slab.Length) throw new FormatException("SLAB section table not recognized.");

            List<string> found = null;
            for (int p = names; p < header && found == null; p++) found = SectionNames(slab, p, header, count);
            if (found == null) throw new FormatException("SLAB section names not recognized.");

            long at = header;
            byte[] result = null;
            for (int i = 0; i < count; i++)
            {
                uint size = BitConverter.ToUInt32(slab, 8 + 8 * i);
                if ((size & 0x80000000) == 0) continue;
                size &= 0x7FFFFFFF;
                if (at + size > slab.Length) throw new FormatException("SLAB section outside its part.");
                if (found[i] == name)
                {
                    start = (int)at;
                    result = new byte[size];
                    Buffer.BlockCopy(slab, (int)at, result, 0, (int)size);
                }
                at += size;
            }
            if (at != slab.Length) throw new FormatException("SLAB sections don't add up to the size of the part.");
            if (result == null) throw new FormatException("No " + name + " section in the SLAB part.");
            return result;
        }

        /// <summary>
        /// The names at p, one for each section: a word pointing back at the section's table entry (04h, 0Ch, 14h...), the
        /// name and a byte. Null when they are not there.
        /// </summary>
        private static List<string> SectionNames(byte[] slab, int p, int end, int count)
        {
            var list = new List<string>();
            for (int i = 0; i < count; i++)
            {
                if (p + 2 >= end || Word(slab, p) != 4 + 8 * i) return null;
                p += 2;
                int stop = Array.IndexOf(slab, (byte)0, p, end - p);
                if (stop <= p) return null;
                list.Add(Encoding.ASCII.GetString(slab, p, stop - p));
                p = stop + 2;
            }
            return list;
        }

        private static string[] ReadStrings(byte[] d)
        {
            const int table = StringTable;
            if (d.Length < table + 2 || Encoding.ASCII.GetString(d, 0, 6) != "GNALSU") throw new FormatException("Multilanguage part not recognized.");
            int count = Word(d, table) / 2;
            if (count == 0 || table + 2 * count > d.Length) throw new FormatException("Multilanguage string table not recognized.");
            var list = new string[count];
            for (int i = 0; i < count; i++)
            {
                int start = table + Word(d, table + 2 * i);
                int end = start < d.Length ? Array.IndexOf(d, (byte)0, start) : -1;
                if (end < 0) throw new FormatException("Multilanguage string " + i + " is outside the part.");
                var text = new StringBuilder();
                for (int k = start; k < end; k++) text.Append(Char(d[k]));
                list[i] = text.ToString();
            }
            return list;
        }

        /// <summary>A text byte: ASCII, a line break, and the half and quarter signs of the PC character set (floppy sizes).</summary>
        private static char Char(byte c)
        {
            return c == '\r' ? '\n' : c == 0xAB ? '\u00BD' : c == 0xAC ? '\u00BC' : c >= 0x20 && c < 0x7F ? (char)c : ' ';
        }

        private static int IndexOf(byte[] d, byte[] what, int from, int end)
        {
            for (int i = from; i + what.Length <= end; i++)
            {
                int k = 0;
                while (k < what.Length && d[i + k] == what[k]) k++;
                if (k == what.Length) return i;
            }
            return -1;
        }

        private static int Word(byte[] d, int o) { return d[o] | d[o + 1] << 8; }

        #endregion

        #region Items and pages

        private string Text(int id)
        {
            if (id >= strings.Length) throw new FormatException(string.Format("Setup text {0} does not exist.", id));
            return strings[id];
        }

        private string Label(int id) { return Text(id).Replace('\n', ' ').Trim(); }

        private void ReadSetup()
        {
            byte[] mark = Encoding.ASCII.GetBytes("$MPT \u0006");
            int start = IndexOf(code, mark, 0, code.Length);
            // the first word points back at the mark
            if (start < 0 || start + 12 > code.Length) throw new FormatException("Setup tables not found ($MPT).");
            int p = Word(code, start + 6), bar = Word(code, start + 8);
            if (p <= start || bar <= p || bar >= code.Length) throw new FormatException("Setup tables not recognized ($MPT).");

            itemsStart = p;
            barPointer = start + 8;
            while (p < bar - 1)
            {
                // hand edited images have items written over others, with zeros between them
                if (code[p] == 0) { p++; unusedBytes++; continue; }
                var item = ReadItem(ref p);
                Items.Add(item);
                byOffset.Add(item.Offset, item);
            }
            if (p + 1 != bar || code[p] != 0) throw new FormatException(string.Format("Setup items end at {0:X4}h, expected {1:X4}h.", p + 1, bar));

            p = bar;
            var tabs = ReadLines(ref p);
            menuBar = tabs;
            if (tabs.Count == 0 || tabs.Any(t => t.Kind != AmiLineKind.Page)) throw new FormatException("Setup menu bar not recognized.");
            // the pages follow each other; every one starts with its title bar
            p = ReadPages(p);
            pagesEnd = p;
            if (extension != null) extension.PagesEnd = ReadPages(extension.Start);
            // an item another one depends on may be known only from here; ItemAt adds it to the list
            for (int i = 0; i < Items.Count; i++)
                if (Items[i].DependsOffset >= 0) Items[i].DependsOn = ItemAt(Items[i].DependsOffset);
            if (extension != null) extension.PagesEnd = Items.Where(i => i.Offset >= extension.Start).Select(i => i.Offset + i.Length).Concat(new[] { extension.PagesEnd }).Max();
            Items.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            foreach (var line in tabs.Concat(Pages.SelectMany(x => x.Lines)).Where(l => l.Kind == AmiLineKind.Page))
            {
                line.Target = Pages.FirstOrDefault(x => x.Offset == line.TargetOffset);
                if (line.Target == null) throw new FormatException(string.Format("Setup page {0:X4}h ({1}) not found.", line.TargetOffset, line.Text));
            }
            foreach (var tab in tabs)
            {
                tab.Target.Title = tab.Text;
                Tabs.Add(tab.Target);
            }
        }

        /// <summary>Reads the pages that follow each other from p on and returns where they end.</summary>
        private int ReadPages(int p)
        {
            while (NextPage(ref p))
            {
                var page = new AmiSetupPage { Offset = p };
                page.Lines.AddRange(ReadLines(ref p));
                var headings = page.Lines.TakeWhile(l => l.Kind == AmiLineKind.Heading).ToList();
                page.Title = (headings.Count > 1 ? headings[1] : headings[0]).Text;
                page.AllLines = page.Lines.ToList();
                page.TitleLines = Math.Min(2, headings.Count);
                page.Lines.RemoveRange(0, page.TitleLines);
                foreach (var line in page.Lines.Where(l => l.Item != null))
                    if (!line.Item.Pages.Contains(page)) line.Item.Pages.Add(page);
                Pages.Add(page);
            }
            return p;
        }

        /// <summary>
        /// Moves p to the page that follows. Hand edited images can have an item or the rest of an old line there first; behind
        /// those only a page that a submenu line opens counts, because the block may just as well end there.
        /// </summary>
        private bool NextPage(ref int p)
        {
            const int longestGap = 64;
            int unused = 0;
            for (int at = p; at + 1 < code.Length && unused <= longestGap; )
            {
                AmiSetupItem item;
                if (code[at] == 0x44 && (code[at + 1] & ~FlagHidden) == 0x01 && (at == p || HasLinkTo(at)))
                {
                    unusedBytes += unused;
                    p = at;
                    return true;
                }
                if (byOffset.TryGetValue(at, out item)) at += item.Length;
                else { at++; unused++; }
            }
            return false;
        }

        private bool HasLinkTo(int page)
        {
            for (int i = Word(code, barPointer); i + 5 < code.Length; i++)
                if (code[i] == 0x42 && code[i + 3] == 1 && Word(code, i + 4) == page) return true;
            return false;
        }

        private AmiSetupItem ItemAt(int offset)
        {
            AmiSetupItem item;
            if (byOffset.TryGetValue(offset, out item)) return item;
            // hand edited images also have items between the pages
            if (offset <= Word(code, barPointer)) throw new FormatException(string.Format("No setup item at {0:X4}h.", offset));
            int p = offset;
            item = ReadItem(ref p);
            Items.Add(item);
            byOffset.Add(offset, item);
            return item;
        }

        private AmiSetupItem ReadItem(ref int p)
        {
            var item = new AmiSetupItem { Offset = p, Kind = (AmiItemKind)code[p] };
            if (!Enum.IsDefined(typeof(AmiItemKind), item.Kind)) throw new FormatException(string.Format("Unknown setup item type {0:X2}h at {1:X4}h.", code[p], p));
            item.Name = Label(Word(code, p + 1));
            item.NameAt = p + 1;
            p += 3;

            int words = item.Kind == AmiItemKind.Date ? 4 : item.Kind == AmiItemKind.Time ? 3 : 1;
            for (int i = 0; i < words; i++, p += 2)
            {
                if (item.Kind == AmiItemKind.Password) continue; // a pointer; where the password is stored is not decoded
                int field = Word(code, p), first = field & 0xFFF, width = field >> 12 == 0 ? 16 : field >> 12;
                if (first + width > 0x100 * 8) throw new FormatException(string.Format("{0}: CMOS bit {1:X3}h is out of range.", item.Name, first));
                item.Fields.Add(new KeyValuePair<int, int>(first, width));
            }

            item.FlagsAt = p;
            int flags = code[p++];
            item.Hidden = (flags & FlagHidden) != 0;
            item.Access = flags & AccessMask;
            bool listed = false;
            if (item.Kind == AmiItemKind.Number)
            {
                item.Min = Word(code, p);
                item.Max = Word(code, p + 2);
                item.Hex = (code[p + 4] & NumberHex) != 0;
                p += 5;
            }
            else if (item.Kind == AmiItemKind.Options)
            {
                item.OptionsFromCode = (flags & ItemFlagCodeOptions) != 0;
                listed = code[p] == 2;
                if (code[p] != 0 && !listed || listed && item.OptionsFromCode) throw new FormatException(string.Format("{0}: item at {1:X4}h not recognized.", item.Name, item.Offset));
                p++;
            }
            if ((flags & ItemFlagHelp) != 0) { item.Help = Text(Word(code, p)); item.HelpAt = p; p += 2; }
            if ((flags & ItemFlagCodeOptions) != 0) p += 2;
            if ((flags & ItemFlagCode) != 0) p += 2;
            item.HasCode = (flags & (ItemFlagCode | ItemFlagCodeOptions)) != 0;
            if ((flags & ItemFlagDepends) != 0)
            {
                item.DependsAt = p;
                item.DependsOffset = Word(code, p);
                p += 2;
                do item.HiddenBy.Add(code[p] & 0x7F); while ((code[p++] & 0x80) == 0);
            }
            if (listed)
            {
                int count = code[p++];
                if (count == 0) throw new FormatException(string.Format("{0}: item at {1:X4}h has no options.", item.Name, item.Offset));
                item.OptionsAt = p;
                for (int i = 0; i < count; i++, p += 2)
                {
                    int text = Word(code, p);
                    item.Options.Add(text == NoText ? HiddenOption : Label(text));
                }
            }
            item.Length = p - item.Offset;
            return item;
        }

        /// <summary>The lines up to the 00h that ends a page or the menu bar; p moves behind it.</summary>
        private List<AmiSetupLine> ReadLines(ref int p)
        {
            var lines = new List<AmiSetupLine>();
            while (code[p] != 0)
            {
                var line = new AmiSetupLine { Offset = p };
                switch (code[p])
                {
                    case 0x44:
                        line.Kind = AmiLineKind.Heading;
                        line.Text = Label(Word(code, p + 2));
                        line.TextAt = p + 2;
                        line.FlagsAt = p + 1;
                        p += 4;
                        break;
                    case 0x43:
                        line.Kind = AmiLineKind.Gap;
                        line.GapStyle = code[p + 1] & 3;
                        line.FlagsAt = p + 1;
                        p += 2;
                        break;
                    case 0x41:
                        line.Kind = AmiLineKind.Item;
                        line.Item = ItemAt(Word(code, p + 1));
                        line.Text = line.Item.Name;
                        line.Help = line.Item.Help;
                        line.TextAt = line.Item.NameAt;
                        line.HelpAt = line.Item.HelpAt;
                        line.FlagsAt = line.Item.FlagsAt;
                        p += 3;
                        break;
                    case 0x45:
                        line.Kind = AmiLineKind.Info;
                        line.Text = Label(Word(code, p + 2));
                        line.FlagsAt = p + 1;
                        p += 6;
                        break;
                    case 0x42:
                        line.Text = Label(Word(code, p + 1));
                        line.TextAt = p + 1;
                        int kind = code[p + 3], flags = code[p + 6];
                        if (kind != 1 && kind != 6) throw new FormatException(string.Format("Unknown setup line type 42h/{0:X2}h at {1:X4}h.", kind, p));
                        line.Kind = kind == 1 ? AmiLineKind.Page : AmiLineKind.Command;
                        if (kind == 1) line.TargetOffset = Word(code, p + 4); // of a command it is the question
                        line.FlagsAt = p + 6;
                        p += 8;
                        if ((flags & ItemFlagHelp) != 0) { line.Help = Text(Word(code, p)); line.HelpAt = p; p += 2; }
                        if ((flags & ItemFlagCode) != 0) p += 2;
                        if ((flags & ItemFlagDepends) != 0)
                        {
                            line.DependsAt = p;
                            p += 2;
                            while ((code[p++] & 0x80) == 0) { }
                        }
                        if ((flags & LineFlagKey) != 0) p += 2; // the key that does the same
                        break;
                    default:
                        throw new FormatException(string.Format("Unknown setup line {0:X2}h at {1:X4}h.", code[p], p));
                }
                line.Length = p - line.Offset;
                if (line.FlagsAt >= 0) line.Hidden = (code[line.FlagsAt] & FlagHidden) != 0;
                if (line.HasAccess) line.Access = code[line.FlagsAt] & AccessMask;
                lines.Add(line);
            }
            p++;
            return lines;
        }

        #endregion

        #region Editing texts

        /// <summary>Shown for an option value setup skips (string number FFFFh).</summary>
        public const string HiddenOption = "(not used)";
        private const int NoText = 0xFFFF;
        private const int StringTable = 0x18;
        /// <summary>Header dword: where the texts end that POST copies for use after boot, counted from the string table like the table's words.</summary>
        private const int BootTextsEnd = 0x14;

        /// <summary>The label as it is stored, with the spaces that indent it.</summary>
        public string EditableLabel(AmiSetupLine line) { return line.CanEditText ? Text(Word(code, line.TextAt)).TrimEnd() : line.Text; }

        /// <summary>The line of an item, also when no page shows it.</summary>
        public static AmiSetupLine LineOf(AmiSetupItem item)
        {
            return new AmiSetupLine { Kind = AmiLineKind.Item, Offset = item.Offset, Item = item, Text = item.Name, Help = item.Help, TextAt = item.NameAt, HelpAt = item.HelpAt, FlagsAt = item.FlagsAt, Hidden = item.Hidden, Access = item.Access };
        }

        /// <summary>
        /// Longest label (on the same kind of line), option and help line, and most help lines, that this image itself uses. New texts stay within them, because
        /// setup draws them in fixed columns.
        /// </summary>
        public int MaxLabel(AmiSetupLine line) { return EditableLines.Where(l => l.Kind == line.Kind).Max(l => EditableLabel(l).Length); }
        public int MaxOption { get { return Items.SelectMany(i => i.Options).Select(o => o.Length).DefaultIfEmpty(0).Max(); } }
        public int MaxHelpWidth { get { return EditableLines.SelectMany(l => l.Help.Split('\n')).Max(l => l.Length); } }
        public int MaxHelpLines { get { return EditableLines.Max(l => l.Help.Split('\n').Length); } }

        private IEnumerable<AmiSetupLine> EditableLines { get { return Items.Select(LineOf).Concat(Pages.SelectMany(p => p.Lines).Where(l => l.CanEditText && l.Item == null)); } }

        /// <summary>
        /// New label, help and option texts for one line (null = keep). An empty option hides that value. The old strings stay, as
        /// other items and BIOS code may use them: the new ones are added to the language part and only this line points to them.
        /// </summary>
        public AmiSetupEdit EditTexts(AmiSetupLine line, string label, string help, IList<string> options)
        {
            var item = line.Item;
            var edit = new AmiSetupEdit { Slab = (byte[])slabData.Clone(), Language = languageData };
            var added = new List<string>();
            Action<int, string, string, string> set = (at, was, now, what) =>
            {
                Put(edit.Slab, SlabAt(at), now == null ? NoText : TextNumber(now, added));
                edit.Changes.Add(string.Format("{0} '{1}' -> {2}", what, was.Replace('\n', ' ').Trim(), now == null ? "hidden" : "'" + now.Replace('\n', ' ').Trim() + "'"));
            };

            if (label != null && label.TrimEnd() != EditableLabel(line))
            {
                if (!line.CanEditText) throw new InvalidOperationException("This label is drawn by BIOS code and can't be changed.");
                if (label.Trim().Length == 0) throw new InvalidOperationException("The label must not be empty.");
                Check(label.TrimEnd(), MaxLabel(line), "The label");
                string old = Text(Word(code, line.TextAt));
                // some labels are padded, which leaves room for what code draws behind them
                set(line.TextAt, old, old.EndsWith(" ") ? label.TrimEnd().PadRight(old.Length) : label.TrimEnd(), "label");
            }
            help = help?.Replace("\r", "").TrimEnd();
            if (help != null && help != line.Help.TrimEnd())
            {
                if (!line.CanEditHelp) throw new InvalidOperationException("This line has no help text to change.");
                CheckHelp(help);
                set(line.HelpAt, line.Help, help, "help");
            }
            if (options != null)
            {
                if (item == null || item.OptionsAt < 0) throw new InvalidOperationException("The options of this item are not in the image.");
                if (options.Count != item.Options.Count) throw new InvalidOperationException(string.Format("Give exactly {0} option lines (there are {1}); leave a line empty to hide that value.", item.Options.Count, options.Count));
                // setup looks for the first and last value it can show, and never stops when there is none
                if (options.All(o => IsHidden(o))) throw new InvalidOperationException("At least one option must stay visible.");
                for (int i = 0; i < options.Count; i++)
                {
                    string now = IsHidden(options[i]) ? null : options[i].Trim();
                    if ((now ?? HiddenOption) == item.Options[i]) continue;
                    if (now != null) Check(now, MaxOption, "An option");
                    set(item.OptionsAt + 2 * i, item.Options[i], now, "option " + i);
                }
            }
            if (edit.Changes.Count == 0) return edit;
            if (added.Count > 0) edit.Language = AddTexts(languageData, added);
            Verify(edit, line);
            return edit;
        }

        private void CheckHelp(string help)
        {
            var rows = help.Split('\n');
            if (rows.Length > MaxHelpLines) throw new InvalidOperationException(string.Format("The help has {0} lines; at most {1} fit.", rows.Length, MaxHelpLines));
            foreach (var row in rows) Check(row, MaxHelpWidth, "A help line");
        }

        private static bool IsHidden(string option) { return option.Trim().Length == 0 || option.Trim() == HiddenOption; }

        private static void Check(string text, int max, string what)
        {
            if (text.Length > max) throw new InvalidOperationException(string.Format("{0} has {1} characters; at most {2} fit: '{3}'", what, text.Length, max, text));
            foreach (char c in text)
                if (!CanStore(c)) throw new InvalidOperationException(string.Format("{0} has a character the BIOS can't show: '{1}'", what, c));
        }

        private static bool CanStore(char c) { return c >= 0x20 && c < 0x7F || c == '\u00BC' || c == '\u00BD'; }

        /// <summary>The number of a text setup already uses, or the next free one.</summary>
        private int TextNumber(string text, List<string> added)
        {
            foreach (int at in Items.SelectMany(i => new[] { i.NameAt, i.HelpAt }.Concat(Enumerable.Range(0, i.OptionsAt < 0 ? 0 : i.Options.Count).Select(k => i.OptionsAt + 2 * k))))
            {
                int number = at < 0 ? NoText : Word(code, at);
                if (number != NoText && strings[number] == text) return number;
            }
            if (!added.Contains(text)) added.Add(text);
            return strings.Length + added.IndexOf(text);
        }

        /// <summary>
        /// The language part with more strings at the end. The table of offsets sits before the strings, so every offset moves by its
        /// growth. So does the end of the boot texts: POST looks that value up in the table to know how many texts to copy.
        /// </summary>
        private static byte[] AddTexts(byte[] d, List<string> texts)
        {
            int count = Word(d, StringTable) / 2, grow = 2 * texts.Count;
            int bootEnd = BitConverter.ToInt32(d, BootTextsEnd);
            // flag bits 0 and 1 mean other string formats
            if (BitConverter.ToInt32(d, 8) != StringTable || (Word(d, 6) & 3) != 0 || !Enumerable.Range(0, count).Any(i => Word(d, StringTable + 2 * i) == bootEnd))
                throw new InvalidOperationException("The language part of this BIOS has a layout that can't be extended.");
            var result = new List<byte>(d);
            result.InsertRange(StringTable + 2 * count, new byte[grow]);
            var numbers = new int[count + texts.Count];
            for (int i = 0; i < count; i++) numbers[i] = Word(d, StringTable + 2 * i) + grow;
            for (int i = 0; i < texts.Count; i++)
            {
                numbers[count + i] = result.Count - StringTable;
                result.AddRange(texts[i].Select(c => c == '\n' ? (byte)0x0D : c == '\u00BD' ? (byte)0xAB : c == '\u00BC' ? (byte)0xAC : (byte)c));
                result.Add(0);
            }
            if (numbers.Max() > 0xFFFF) throw new InvalidOperationException("The language part has no room for more texts (64 KB).");
            var data = result.ToArray();
            for (int i = 0; i < numbers.Length; i++) Put(data, StringTable + 2 * i, numbers[i]);
            AmiModule.WriteUInt32(data, BootTextsEnd, (uint)(bootEnd + grow));
            return data;
        }

        private static void Put(byte[] d, int at, int value)
        {
            d[at] = (byte)value;
            d[at + 1] = (byte)(value >> 8);
        }

        /// <summary>Reads the result again: every text but those of the edited line must be as before.</summary>
        private void Verify(AmiSetupEdit edit, AmiSetupLine line)
        {
            var after = Parse(edit.Slab, edit.Language);
            bool same = after.strings.Take(strings.Length).SequenceEqual(strings) && after.Items.Count == Items.Count && after.Pages.Count == Pages.Count;
            for (int i = 0; same && i < code.Length; i++)
                if (code[i] != after.code[i]) same = Within(i, line.TextAt, 1) || Within(i, line.HelpAt, 1) || line.Item != null && Within(i, line.Item.OptionsAt, line.Item.Options.Count);
            if (!same) throw new InvalidOperationException("The changed setup did not read back correctly. Nothing was changed.");
        }

        private static bool Within(int i, int at, int words) { return at >= 0 && i >= at && i < at + 2 * words; }

        #endregion

        #region CMOS map

        private void BuildMap()
        {
            MapSize = 0x100;
            foreach (var range in ReservedRanges)
                for (int i = range.Item1; i <= range.Item2; i++)
                    for (int b = 0; b < 8; b++)
                    {
                        Bits[i, b].State = CmosBitState.Reserved;
                        Bits[i, b].ReservedReason = range.Item3;
                    }

            if (defaults != null)
            {
                foreach (int i in new[] { 0x3E, 0x3F }) Reserve(i, "CMOS checksum (extended)");
                foreach (int i in defaults.OutsideChecksum.Where(i => i < MapSize)) Reserve(i, "Used by BIOS code, outside the checksum");
            }

            foreach (int bit in CodeBits())
                if (Bits[bit >> 3, bit & 7].State == CmosBitState.Free)
                {
                    Bits[bit >> 3, bit & 7].State = CmosBitState.Reserved;
                    Bits[bit >> 3, bit & 7].ReservedReason = "Used by BIOS code";
                }

            foreach (var item in Items)
            {
                var entry = new SetupItem
                {
                    Offset = item.Offset, Name = item.Name, Ami = item, Min = (ushort)item.Min,
                    Max = (ushort)(item.Options.Count > 0 ? item.Options.Count - 1 : item.Max),
                    FirstOption = item.Options.FirstOrDefault() ?? "",
                };
                mapItems.Add(entry);
                foreach (var used in item.CmosBytes())
                    for (int b = 0; b < 8; b++)
                        if ((used.Value & 1 << b) != 0) Bits[used.Key, b].Items.Add(entry);
            }

            for (int i = 0x0E; i < MapSize; i++) // below: RTC registers, whatever setup shows there
                for (int b = 0; b < 8; b++)
                    if (Bits[i, b].Items.Count > 0)
                        Bits[i, b].State = Bits[i, b].Items.Count > 1 ? CmosBitState.Shared : CmosBitState.Setup;
        }

        private void Reserve(int index, string reason)
        {
            for (int b = 0; b < 8; b++)
            {
                if (Bits[index, b].State != CmosBitState.Free) continue;
                Bits[index, b].State = CmosBitState.Reserved;
                Bits[index, b].ReservedReason = reason;
            }
        }

        public override string Describe(int index)
        {
            var parts = ItemsAt(index).Select(i => string.Format("{0} [{1:X2}h, {2}]", i.Name,
                i.CmosBytes().First(c => c.Key == index).Value, i.Ami.PageText)).ToList();
            string reserved = Enumerable.Range(0, 8).Select(b => Bits[index, b].ReservedReason).FirstOrDefault(r => r != null);
            if (reserved != null) parts.Add("(" + reserved + ")");
            return string.Join("; ", parts);
        }

        public override string ExportText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("CMOS map from the AMI BIOS setup items");
            sb.AppendLine(string.Format("{0} items on {1} pages. Bits 7..0: S = setup item, X = shared by several items, R = reserved, . = free", Items.Count, Pages.Count));
            sb.AppendLine("Free = not used by any setup item or by BIOS code in one of the known ways; other uses by BIOS code are not detected.");
            if (defaults != null) sb.AppendLine(string.Format("Checksums: 10h-2Dh in 2Eh/2Fh, 37h-{0:X2}h in 3Eh/3Fh. Above {0:X2}h no checksum and no defaults.", defaults.Last));
            sb.AppendLine();
            sb.AppendLine("CMOS  bits      used  free  items / notes");
            for (int i = 0; i < MapSize; i++)
            {
                var bits = new string(Enumerable.Range(0, 8).Select(k =>
                {
                    var state = Bits[i, 7 - k].State;
                    return state == CmosBitState.Setup ? 'S' : state == CmosBitState.Shared ? 'X' : state == CmosBitState.Reserved ? 'R' : '.';
                }).ToArray());
                sb.AppendLine(string.Format("{0:X2}h   {1}  {2:X2}h   {3:X2}h   {4}", i, bits, UsedMask(i), MaskOf(i, CmosBitState.Free), Describe(i)));
            }
            foreach (var group in Items.GroupBy(i => i.PageText))
            {
                sb.AppendLine();
                sb.AppendLine(group.Key);
                foreach (var item in group)
                    sb.AppendLine(string.Format("  {0:X4}  {1}  [{2}]  {3}{4}", item.Offset, item.Name, item.CmosText, item.TypeText,
                        item.Options.Count > 0 ? ": " + string.Join(" / ", item.Options) : ""));
            }
            return sb.ToString();
        }

        #endregion
    }
}
