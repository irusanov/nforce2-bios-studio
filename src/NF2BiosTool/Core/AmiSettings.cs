using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// New settings for AMI setup pages: the item, its CMOS bits and defaults, and the register writes for its values
    /// (AmiRegisterWrites). They use the same TweakSetting and set files as Award images.
    ///
    /// CMOS: stock items reach up to A6h. The tables of defaults go on to C7h, but a word behind the fail-safe table tells the BIOS
    /// where CMOS ends: up to there it loads defaults, saves what setup changed and counts the checksum. The first setting that
    /// needs it raises that word, so the BIOS itself looks after the bits of new settings. The first start afterwards may find a
    /// wrong checksum and then loads the fail-safe defaults, once.
    /// </summary>
    public sealed partial class AmiSetup
    {
        private const int NewItem = 1;  // stands for the offset of an item that has none yet; the setup tables are never there
        private const byte ItemFlags = 1; // access level User, as most items of the BIOS
        private const int NumberFormatAt = 10, NumberDigits = 3, NumberHex = 0x40;   // digits that can be typed, and in hex
        public const int HelpWidth = 22;  // the help box cuts longer lines, also those of the BIOS itself

        private AmiRegisterWrites.Info writes;
        private AmiRegisterWrites.Info Writes { get { return writes ?? (writes = AmiRegisterWrites.Detect(slabData)); } }

        /// <summary>Why settings can't write registers on this image, null when they can.</summary>
        public string WritesProblem { get { return Writes.Problem; } }
        private string romsipProblem;
        /// <summary>Why settings can't change the ROMSIP tables of this image, null when they can.</summary>
        public string RomsipProblem { get { return romsipProblem; } }
        private List<byte[]> romsipStored = new List<byte[]>();
        /// <summary>The setting that chooses a stored ROMSIP table, null when there is none.</summary>
        public AmiSetupItem RomsipChooser { get { return Items.FirstOrDefault(IsRomsipChooser); } }
        private bool IsRomsipChooser(AmiSetupItem item)
        {
            var field = WritesOf(item);
            return field != null && RomsipAmi.IsChooser(field);
        }
        /// <summary>Settings with register writes.</summary>
        public int WritesCount { get { return Writes.Fields.Count; } }

        #region CMOS bits

        private int firstNewBit = -1, lastNewBit;

        /// <summary>The CMOS bytes kept for new settings (first, last), Item2 smaller than Item1 when there are none.</summary>
        public Tuple<int, int> NewSettingBytes
        {
            get
            {
                if (firstNewBit < 0) FindNewBytes();
                return Tuple.Create(firstNewBit, lastNewBit);
            }
        }

        private void FindNewBytes()
        {
            firstNewBit = 0;
            lastNewBit = -1;
            if (defaults == null) return;
            // the last index the BIOS keeps out of the checksum is the end of its own ones
            int end = defaults.OutsideChecksum.Where(i => i <= defaults.Last).DefaultIfEmpty(0).Max();
            firstNewBit = defaults.Last <= end || end == 0 ? defaults.Last + 1 : end + 1;
            var taken = new HashSet<int>(CodeBits().Select(b => b >> 3));
            foreach (var item in Items.Where(i => i.HasCode || i.Fields.Count != 1)) foreach (var used in item.CmosBytes()) taken.Add(used.Key);
            lastNewBit = firstNewBit - 1;
            while (lastNewBit < defaults.TableLast && !taken.Contains(lastNewBit + 1)) lastNewBit++;
            // only bytes the tables leave empty
            for (int i = defaults.Last + 1; i <= lastNewBit; i++)
                if (slabData[defaults.FailSafe + i - FirstDefault] != 0 || slabData[defaults.Optimal + i - FirstDefault] != 0) lastNewBit = i - 1;
        }

        private List<int> codeBits;

        /// <summary>
        /// The CMOS bits BIOS code reads or writes by itself, seen in two ways: "mov ax,field / call far function", where the function
        /// is one that also gets fields of setup items, and lists of fields that follow each other.
        /// </summary>
        private List<int> CodeBits()
        {
            if (codeBits != null) return codeBits;
            var calls = new List<KeyValuePair<int, int>>();   // function, field
            var bits = new HashSet<int>();
            var fields = new HashSet<int>(Items.Where(i => i.Kind != AmiItemKind.Password).SelectMany(i => i.Fields).Select(f => f.Key | (f.Value & 15) << 12));
            Func<int, bool> inByte = f => f >> 12 >= 1 && f >> 12 <= 8 && (f & 7) + (f >> 12) <= 8 && (f & 0xFFF) >= FirstDefault * 8 && (f & 0xFFF) < 0x800;
            Action<int> add = f => { for (int i = 0; i < (f >> 12 == 0 ? 16 : f >> 12); i++) bits.Add((f & 0xFFF) + i); };
            foreach (var section in Sections(slabData).Where(s => s.Stored))
            {
                int end = section.Start + (int)section.Size;
                for (int p = section.Start; p + 8 <= end; p++)
                {
                    if (slabData[p] == 0xB8 && slabData[p + 3] == 0x9A) calls.Add(new KeyValuePair<int, int>(BitConverter.ToInt32(slabData, p + 4), Word(slabData, p + 1)));
                    int first = Word(slabData, p), width = first >> 12;
                    if (!inByte(first) || Word(slabData, p + 2) != first + width || Word(slabData, p + 4) != first + 2 * width || Word(slabData, p + 6) != first + 3 * width) continue;
                    for (int i = 0; i < 4; i++) if (inByte(first + i * width)) add(first + i * width);
                }
            }
            foreach (var function in calls.GroupBy(c => c.Key).Where(g => g.Select(c => c.Value).Distinct().Count(fields.Contains) >= 8))
                foreach (var call in function)
                    if (inByte(call.Value) || call.Value >> 12 == 0 && call.Value >= FirstDefault * 8 && call.Value < 0x7F0) add(call.Value);
            return codeBits = bits.OrderBy(b => b).ToList();
        }

        /// <summary>Free bits for a setting with this many values, as (index, mask): the bytes for new settings only.</summary>
        public IEnumerable<Tuple<int, int>> FreeRuns(int values, AmiSetupItem own = null, IEnumerable<TweakSetting> pending = null)
        {
            if (values < 1 || values > 256) return new Tuple<int, int>[0];
            int width = 1;
            while (1 << width < values) width++;
            var runs = new List<Tuple<int, int, int, int>>();
            for (int index = NewSettingBytes.Item1; index <= NewSettingBytes.Item2; index++)
            {
                int free = UnusedBits(index, own);
                foreach (var setting in pending ?? new TweakSetting[0]) if (setting.Item.CmosIndex == index) free &= ~setting.Item.CmosMask;
                int count = Enumerable.Range(0, 8).Count(b => (free & 1 << b) != 0), rank = 0;
                for (int mask = (1 << width) - 1; mask <= 0xFF; mask <<= 1)
                    if ((free & mask) == mask) runs.Add(Tuple.Create(index, mask, rank++, count));
            }
            // fill started bytes first
            return runs.OrderBy(r => r.Item3).ThenBy(r => r.Item4).ThenBy(r => r.Item1).Select(r => Tuple.Create(r.Item1, r.Item2)).ToList();
        }

        /// <summary>The bits of a CMOS byte nothing but own uses.</summary>
        private int UnusedBits(int index, AmiSetupItem own)
        {
            int free = 0;
            for (int b = 0; b < 8; b++)
            {
                var bit = Bits[index, b];
                if (bit.State == CmosBitState.Free || own != null && bit.State == CmosBitState.Setup && bit.Items.All(i => i.Ami == own)) free |= 1 << b;
            }
            return free;
        }

        /// <summary>Makes CMOS reach up to the last byte for new settings.</summary>
        private AmiSetupEdit RaiseLast()
        {
            var edit = new AmiSetupEdit { Slab = (byte[])slabData.Clone(), Language = languageData };
            Put(edit.Slab, defaults.LastAt, NewSettingBytes.Item2);
            edit.Changes.Add(string.Format("the BIOS now also keeps CMOS {0:X2}h to {1:X2}h, with defaults and checksum. The first start may report a wrong CMOS checksum and load the fail-safe defaults, once", defaults.Last + 1, NewSettingBytes.Item2));
            return edit;
        }

        #endregion

        #region Settings

        /// <summary>Null when the options, CMOS bits and register writes of the item can be changed, else why not.</summary>
        public static string SettingProblem(AmiSetupItem item)
        {
            if (item.HasCode) return "BIOS code sets this item up, so only its texts and defaults can be changed.";
            if (item.Kind != AmiItemKind.Number && (item.Kind != AmiItemKind.Options || item.Options.Count == 0)) return "Only lists and numbers can be changed like this.";
            return item.CmosBytes().Count() == 1 ? null : "Its value takes more than one CMOS byte.";
        }

        /// <summary>The item only has bits for new settings, so no BIOS code knows it.</summary>
        public bool IsNewSetting(AmiSetupItem item)
        {
            return SettingProblem(item) == null && item.CmosBytes().All(b => b.Key >= NewSettingBytes.Item1 && b.Key <= NewSettingBytes.Item2);
        }

        private NftField WritesOf(AmiSetupItem item)
        {
            if (item.Fields.Count != 1 || item.CmosBytes().Count() != 1) return null;
            var used = item.CmosBytes().First();
            return Writes.Fields.FirstOrDefault(f => f.CmosIndex == used.Key && f.CmosMask == used.Value);
        }

        /// <summary>Which registers the item writes, for the editor. Empty when none.</summary>
        public string WritesText(AmiSetupItem item)
        {
            var field = WritesOf(item);
            if (field == null) return "";
            if (RomsipAmi.IsChooser(field)) return string.Format("In the flash, with a restart: one of {0} stored ROMSIP tables", romsipStored.Count);
            if (AmiRegisterWrites.ChangesRomsip(field) && field.Actions.All(a => a.IsRomsip)) return "In the flash, with a restart: " + string.Join(", ", field.Actions.Select(NftRom.Describe));
            return (field.Early ? "Early in POST" : "At the end of POST") + (field.Relative ? ", added to what is there: " : ": ") +
                string.Join(", ", field.Actions.Select(a => a.IsRomsip ? NftRom.Describe(a) : string.Format("{0:X2}:{1:X2}.{2} {3:X2}h mask {4:X8}", a.Bus, a.Device, a.Function, a.Register, a.WriteMask)));
        }

        /// <summary>An item as a setting. The parent is given by its label.</summary>
        public TweakSetting ReadSetting(AmiSetupItem item)
        {
            string problem = SettingProblem(item);
            if (problem != null) throw new InvalidOperationException(item.Name.Trim() + ": " + problem);
            var used = item.CmosBytes().First();
            var setting = new TweakSetting
            {
                Optimized = item.OptimalDefault, FailSafe = item.FailSafeDefault, Status = item.Hidden ? TweaksMenu.ItemStatus.Hidden : TweaksMenu.ItemStatus.Normal,
                SubItem = Text(Word(code, item.NameAt)).StartsWith("  "),
            };
            setting.Item.Name = item.Name.Trim();
            setting.Item.Help = item.Help.TrimEnd();
            setting.Item.CmosIndex = used.Key;
            setting.Item.CmosMask = used.Value;
            if (item.Kind == AmiItemKind.Number)
            {
                setting.Item.KeyInMax = item.Max;
                setting.Item.KeyInHex = item.Hex;
            }
            else
            {
                setting.Item.Options.AddRange(item.Options);
                if (item.Options.Contains(HiddenOption)) setting.HiddenOptions = item.Options.Select(o => o == HiddenOption).ToList();
            }
            var rule = SetRule(item);
            if (rule != null)
            {
                setting.DependsOn = item.DependsOn.Name.Trim();
                setting.DependsKind = rule.Kind;
                setting.DependsValue = rule.Value;
            }
            var field = WritesOf(item);
            if (field != null && RomsipAmi.IsChooser(field))
                setting.Profiles.AddRange(romsipStored.Take(item.Options.Count - 1).Select((t, i) => new RomsipProfiles.Profile { Label = item.Options[i + 1].Trim(), Table = (byte[])t.Clone() }));
            else if (field != null)
            {
                setting.Writes.AddRange(field.Actions.Select(a => a.Clone()));
                setting.Lut.AddRange(field.Lut);
                setting.Relative = field.Relative;
                setting.Early = field.Early;
            }
            setting.ExtensionCurrent = ShowsCurrent(item);
            return setting;
        }

        /// <summary>The dependency of an item as the one rule a set holds; null when it has none or its values are not one rule.</summary>
        private static ItemLink SetRule(AmiSetupItem item)
        {
            if (item.DependsOn == null) return null;
            var hidden = item.HiddenBy.Distinct().ToList();
            if (hidden.Count == 1) return new ItemLink { Kind = LinkKind.DisableWhenEqual, Value = hidden[0] };
            var values = Enumerable.Range(0, item.DependsOn.Options.Count).ToList();
            return new[] { LinkKind.EnableWhenEqual, LinkKind.DisableWhenBelow, LinkKind.DisableWhenAbove }
                .SelectMany(kind => values.Select(v => new ItemLink { Kind = kind, Value = v }))
                .FirstOrDefault(link => hidden.Count > 0 && hidden.Count < values.Count && values.All(v => link.ChildrenEnabled(v) != hidden.Contains(v)));
        }

        /// <summary>The settings among these lines that lose their dependency in a set, as a set has no rule for it.</summary>
        public List<string> RulesLeftOut(IEnumerable<AmiSetupLine> lines)
        {
            return lines.Where(l => l.Item != null && CanSave(l.Item) && l.Item.DependsOn != null && SetRule(l.Item) == null)
                .Select(l => l.Item.Name.Trim() + ": " + l.Item.DependsText).Distinct().ToList();
        }

        /// <summary>A set takes settings that work on any board: new ones and those that write registers.</summary>
        public bool CanSave(AmiSetupItem item) { return SettingProblem(item) == null && (IsNewSetting(item) || WritesOf(item) != null); }

        /// <summary>
        /// The lines of a page that go in a set: its settings, each with the label and blank lines right above it. A label line in
        /// front of a BIOS item stays out, as AMI setup doesn't tell the BIOS's own label lines from added ones. The page's title does too.
        /// </summary>
        public List<AmiSetupLine> PageSetLines(AmiSetupPage page)
        {
            var result = new List<AmiSetupLine>();
            var above = new List<AmiSetupLine>();
            for (int i = 0; i < page.Lines.Count; i++)
            {
                var line = page.Lines[i];
                if (i == 0 && line.Kind == AmiLineKind.Heading) continue;
                if (line.Item == null || !CanSave(line.Item))
                {
                    if (line.Kind == AmiLineKind.Gap || line.Kind == AmiLineKind.Heading) above.Add(line);
                    else above.Clear();
                    continue;
                }
                result.AddRange(above);
                above.Clear();
                result.Add(line);
            }
            return result;
        }

        /// <summary>A set with the settings and label lines among these lines, for a set file.</summary>
        public TweakSet ReadSet(string name, IEnumerable<AmiSetupLine> lines)
        {
            var set = new TweakSet { Name = name };
            bool gap = false;
            foreach (var line in lines)
            {
                if (line.Kind == AmiLineKind.Gap) { gap = true; continue; }
                bool label = line.Kind == AmiLineKind.Heading && line.Text.Trim().Length > 0;
                if (!label && (line.Item == null || !CanSave(line.Item))) continue;
                var setting = label ? new TweakSetting { Item = new TweaksMenu.ItemDef { Name = line.Text.Trim(), Help = "" } } : ReadSetting(line.Item);
                if (gap) setting.BlankLineAbove = true;
                gap = false;
                set.Settings.Add(setting);
            }
            foreach (var orphan in set.WithoutParent()) TweakSet.DropParent(orphan);
            return set;
        }

        /// <summary>Adds a setting behind a line of the page or at its end.</summary>
        public AmiSetupEdit AddSetting(AmiSetupPage page, AmiSetupLine behind, TweakSetting setting)
        {
            var edit = NeedsRoomFor(setting) ? RaiseLast() : null;
            return Then(edit, setup => setup.PutSetting(null, setting, edit == null ? page : setup.Pages[Pages.IndexOf(page)], edit == null || behind == null ? behind : setup.Pages[Pages.IndexOf(page)].Lines[page.Lines.IndexOf(behind)]));
        }

        /// <summary>Changes a setting. Its place, access level, parent and Hide switch stay; defaults move along when its CMOS bits change.</summary>
        public AmiSetupEdit ChangeSetting(AmiSetupItem item, TweakSetting setting)
        {
            string problem = SettingProblem(item);
            if (problem != null) throw new InvalidOperationException(problem);
            var edit = NeedsRoomFor(setting) ? RaiseLast() : null;
            return Then(edit, setup => setup.PutSetting(setup.Items[Items.IndexOf(item)], setting, null, null));
        }

        private bool NeedsRoomFor(TweakSetting setting)
        {
            return defaults != null && setting.Item.CmosIndex > defaults.Last && setting.Item.CmosIndex >= NewSettingBytes.Item1 && setting.Item.CmosIndex <= NewSettingBytes.Item2;
        }

        /// <summary>A further change on top of the first one, which may be null.</summary>
        private AmiSetupEdit Then(AmiSetupEdit first, Func<AmiSetup, AmiSetupEdit> next)
        {
            if (first == null) return next(this);
            var copy = Parse(first.Slab, first.Language);
            copy.romsipProblem = romsipProblem;
            copy.romsipStored = first.RomsipStored ?? romsipStored;
            copy.shownProblem = shownProblem;
            copy.shown = first.Shown ?? shown;
            var second = next(copy);
            second.RomsipStored = second.RomsipStored ?? first.RomsipStored;
            second.Shown = second.Shown ?? first.Shown;
            second.Changes.InsertRange(0, first.Changes);
            return second;
        }

        private void CheckSetting(AmiSetupItem item, TweakSetting setting)
        {
            var def = setting.Item;
            string name = (def.Name ?? "").Trim();
            if (name.Length == 0) throw new InvalidOperationException("The setting needs a label.");
            Check(name, MaxNewLabel, "The label");
            CheckHelp(HelpText(def.Help));
            int max = def.KeyInMax;
            if (max == 0)
            {
                if (def.Options.Count < 2) throw new InvalidOperationException(name + ": give at least two options, or a typed number.");
                if (def.Options.Count > 127) throw new InvalidOperationException(name + ": a list can have 127 options at most.");
                foreach (var option in def.Options.Where(o => !IsHidden(o))) Check(option.Trim(), MaxOption, "An option of " + name);
                if (def.Options.All(IsHidden)) throw new InvalidOperationException("At least one option must stay visible.");
                max = def.Options.Count - 1;
            }
            if (def.CmosMask <= 0 || def.CmosMask > 0xFF || !NftRom.IsContiguous((uint)def.CmosMask)) throw new InvalidOperationException(name + ": the mask must be bits next to each other in one byte (01 to FF).");
            int highest = def.CmosMask / (def.CmosMask & -def.CmosMask);
            if (max > highest) throw new InvalidOperationException(string.Format("{0}: {1} values need more bits than the mask {2:X2}h has ({3}).", name, max + 1, def.CmosMask, highest + 1));
            if (def.KeyInMax > 0 && item != null && item.Kind == AmiItemKind.Number && item.Min > max)
                throw new InvalidOperationException(string.Format("{0}: the BIOS takes numbers from {1} on here, so the highest can't be {2}.", name, item.ValueText(item.Min), item.ValueText(max)));
            if (setting.Lut.Count > 255) throw new InvalidOperationException(name + ": too many register values.");

            int index = def.CmosIndex;
            if (defaults == null) throw new InvalidOperationException(DefaultsProblem);
            if (index > defaults.Last || index < FirstDefault || NoDefaults.Contains(index) || defaults.OutsideChecksum.Contains(index))
                throw new InvalidOperationException(string.Format("{0}: the BIOS keeps no value at CMOS {1:X2}h.{2}", name, index, NewSettingBytes.Item2 < NewSettingBytes.Item1 ? "" :
                    string.Format(" New settings go to {0:X2}h-{1:X2}h.", NewSettingBytes.Item1, NewSettingBytes.Item2)));
            bool same = item != null && item.CmosBytes().First().Key == index && item.CmosBytes().First().Value == def.CmosMask;
            if (!same && (UnusedBits(index, item) & def.CmosMask) != def.CmosMask)
                throw new InvalidOperationException(string.Format("{0}: CMOS {1:X2}h / {2:X2}h is in use: {3}", name, index, def.CmosMask, Describe(index)));
            if (setting.Writes.Any(w => w.IsRomsip))
            {
                if (RomsipProblem != null) throw new InvalidOperationException(name + " changes the ROMSIP table, which is not possible on this image: " + RomsipProblem);
                string romsip = RomsipAmi.SettingProblem(setting.Writes);
                if (romsip != null) throw new InvalidOperationException(name + ": " + romsip + ".");
            }
            if (setting.Profiles.Count > 0)
            {
                if (RomsipProblem != null) throw new InvalidOperationException(name + " chooses a ROMSIP table, which is not possible on this image: " + RomsipProblem);
                string stored = ProfilesProblem(setting);
                if (stored != null) throw new InvalidOperationException(name + ": " + stored + ".");
                var other = RomsipChooser;
                if (other != null && other != item) throw new InvalidOperationException(string.Format("{0}: there is already a setting that chooses the ROMSIP table, '{1}'. Delete that one first, or leave this one out.", name, other.Name.Trim()));
                if (def.KeyInMax > 0 || def.Options.Count != setting.Profiles.Count + 1 || def.Options.Any(IsHidden))
                    throw new InvalidOperationException(string.Format("{0}: this setting needs the option Auto and one for each of its {1} stored tables. To add or remove tables, use Profiles > Setup profiles on the ROMSIP tables page.", name, setting.Profiles.Count));
                if (setting.Writes.Count > 0 || setting.Lut.Count > 0) throw new InvalidOperationException(name + ": this setting chooses the ROMSIP table and can't write anything else.");
            }
        }

        private static string ProfilesProblem(TweakSetting setting)
        {
            if (setting.Profiles.Count > RomsipAmi.MaxProfiles) return string.Format("They choose between {0} stored ROMSIP tables, and {1} fit", setting.Profiles.Count, RomsipAmi.MaxProfiles);
            return setting.Profiles.All(p => p.Table != null && p.Table.Length == Romsip.TableSize && Romsip.IsTableAt(p.Table, 0)) ? null : "They store something that is not a ROMSIP table";
        }

        /// <summary>Help as setup shows it: lines that are too long are wrapped.</summary>
        private string HelpText(string help)
        {
            var rows = new List<string>();
            foreach (var row in (help ?? "").Replace("\r", "").TrimEnd().Split('\n'))
            {
                string rest = row.TrimEnd();
                while (rest.Length > HelpWidth)
                {
                    int cut = rest.LastIndexOf(' ', HelpWidth);
                    if (cut <= 0) cut = HelpWidth;
                    rows.Add(rest.Substring(0, cut).TrimEnd());
                    rest = rest.Substring(cut).TrimStart();
                }
                rows.Add(rest);
            }
            return string.Join("\n", rows);
        }

        /// <summary>The longest label the list column shows whole.</summary>
        public int MaxNewLabel { get { return Items.Max(i => Text(Word(code, i.NameAt)).TrimEnd().Length); } }

        private AmiSetupEdit PutSetting(AmiSetupItem item, TweakSetting setting, AmiSetupPage page, AmiSetupLine behind)
        {
            CheckSetting(item, setting);
            var def = setting.Item;
            string name = def.Name.Trim(), help = HelpText(def.Help);
            int shift = 0;
            while ((def.CmosMask >> shift & 1) == 0) shift++;
            int field = def.CmosIndex * 8 + shift, width = 0;
            while (def.CmosMask >> shift + width != 0) width++;

            int min = item != null && item.Kind == AmiItemKind.Number && def.KeyInMax > 0 ? item.Min : -1;   // -1 = was no number

            var edit = Change((layout, texts, e) =>
            {
                var old = item == null ? null : layout.Item(item);
                var depends = item == null || item.DependsAt < 0 ? new byte[0] : old.Data.Skip(item.DependsAt - item.Offset).Take(DependsLength + item.HiddenBy.Count).ToArray();
                int flags = item == null ? ItemFlags | (setting.Status == TweaksMenu.ItemStatus.Hidden ? FlagHidden : 0) : code[item.FlagsAt] & (AccessMask | FlagHidden | ItemFlagDepends);
                string indent = item != null ? Text(Word(code, item.NameAt)).StartsWith("  ") ? "  " : "" : setting.SubItem == true ? "  " : "";
                if ((indent + name).Length > MaxNewLabel) indent = "";
                int text = TextNumber(indent + name, texts);
                var data = new List<byte> { (byte)(def.KeyInMax > 0 ? AmiItemKind.Number : AmiItemKind.Options), (byte)text, (byte)(text >> 8), (byte)field, (byte)(field >> 8 | width << 4),
                    (byte)(flags | (help.Length > 0 ? ItemFlagHelp : 0)) };
                if (def.KeyInMax > 0)
                {
                    // a number that was one keeps its lowest value, and how it is typed while that still fits
                    bool sameFormat = min >= 0 && item.Hex == def.KeyInHex && def.KeyInMax <= item.Max;
                    data.AddRange(new byte[] { (byte)Math.Max(min, 0), (byte)(Math.Max(min, 0) >> 8), (byte)def.KeyInMax, (byte)(def.KeyInMax >> 8),
                        sameFormat ? old.Data[NumberFormatAt] : (byte)(def.KeyInHex ? NumberHex | (def.KeyInMax > 15 ? 2 : 1) : NumberDigits) });
                }
                else data.Add(2);
                if (help.Length > 0)
                {
                    text = TextNumber(help, texts);
                    data.Add((byte)text);
                    data.Add((byte)(text >> 8));
                }
                int dependsAt = depends.Length > 0 ? data.Count : -1;
                data.AddRange(depends);
                if (def.KeyInMax == 0)
                {
                    data.Add((byte)def.Options.Count);
                    foreach (var option in def.Options)
                    {
                        text = IsHidden(option) ? NoText : TextNumber(option.Trim(), texts);
                        data.Add((byte)text);
                        data.Add((byte)(text >> 8));
                    }
                }
                if (item == null)
                {
                    layout.Items.Add(new Record { Old = NewItem, Data = data.ToArray() });
                    Insert(layout, page, behind, new Record { Data = new byte[] { 0x41, NewItem, 0 }, ItemAt = 1 });
                    e.Changes.Add(string.Format("{0}: added the setting '{1}' on CMOS {2:X2}h / {3:X2}h", page.Title, name, def.CmosIndex, def.CmosMask));
                }
                else if (!old.Data.SequenceEqual(data) || texts.Count > 0)
                {
                    old.Data = data.ToArray();
                    old.ItemAt = dependsAt;
                    // a default its options no longer have wouldn't read back; the new ones are written below
                    if (item.OptimalDefault != null)
                        foreach (int table in new[] { defaults.Optimal, defaults.FailSafe }) e.Slab[table + item.CmosBytes().First().Key - FirstDefault] &= (byte)~item.CmosBytes().First().Value;
                    e.Changes.Add(string.Format("changed the setting '{0}'", name));
                }
            });

            // defaults: of a new setting those it brings, else the option (or number) the item had, wherever it is now
            int lowest = def.KeyInMax > 0 ? Math.Max(min, 0) : def.Options.FindIndex(o => !IsHidden(o)), top = def.KeyInMax > 0 ? def.KeyInMax : def.Options.Count - 1;
            var had = new TweaksMenu.ItemDef { KeyInMax = item != null && item.Kind == AmiItemKind.Number ? item.Max : 0 };
            if (item != null) had.Options.AddRange(item.Options);
            Func<int?, int?, int> pick = (now, was) =>
            {
                int value = (item == null ? now : setting.MovedValue(had, was)) ?? lowest;
                return value < lowest || value > top || def.KeyInMax == 0 && IsHidden(def.Options[value]) ? lowest : value;
            };
            int optimal = pick(setting.Optimized, item?.OptimalDefault), failSafe = pick(setting.FailSafe, item?.FailSafeDefault);
            var tables = FindDefaults(edit.Slab);
            var slab = (byte[])edit.Slab.Clone();
            bool moved = item == null || item.CmosBytes().First().Key != def.CmosIndex || item.CmosBytes().First().Value != def.CmosMask;
            if (moved && item != null)
                foreach (int table in new[] { tables.Optimal, tables.FailSafe }) slab[table + item.CmosBytes().First().Key - FirstDefault] &= (byte)~item.CmosBytes().First().Value;
            Action<int, int> set = (table, value) => { int at = table + def.CmosIndex - FirstDefault; slab[at] = (byte)(slab[at] & ~def.CmosMask | value << shift); };
            set(tables.Optimal, optimal);
            set(tables.FailSafe, failSafe);
            if (moved && item != null) edit.Changes.Add(string.Format("{0} now uses CMOS {1:X2}h / {2:X2}h", name, def.CmosIndex, def.CmosMask));
            edit.Slab = slab;

            // register writes, in place of those the item had
            var fields = Writes.Fields.Select(f => f.Clone()).ToList();
            var before = item == null ? null : WritesOf(item);
            int position = before == null ? fields.Count : Writes.Fields.IndexOf(before);
            if (before != null) fields.RemoveAt(position);
            if (setting.Writes.Count > 0 || setting.Profiles.Count > 0)
            {
                var write = new NftField { CmosIndex = (byte)def.CmosIndex, CmosMask = (byte)def.CmosMask, Relative = setting.Relative, Early = setting.Early };
                write.Actions.AddRange(setting.Writes.Select(a => a.Clone()));
                write.Lut.AddRange(setting.Lut);
                if (setting.Profiles.Count > 0)
                {
                    write.Actions.Add(RomsipAmi.Chooser());
                    write.Early = write.Relative = false;
                }
                fields.Insert(position, write);
            }
            edit = SyncWrites(edit, fields);

            // the current value goes with the CMOS bits
            var show = new HashSet<int>(shown);
            bool showed = item != null && show.Remove(FieldWord(item));
            if (showed || setting.ExtensionCurrent || setting.CurrentInline.HasValue) show.Add(field | width << 12);
            if (shownProblem == null && !show.SetEquals(shown)) edit.Shown = show;
            if (setting.Profiles.Count > 0)
            {
                edit.RomsipStored = setting.Profiles.Select(p => (byte[])p.Table.Clone()).ToList();
                if (!SameTables(edit.RomsipStored, romsipStored)) edit.Changes.Add(string.Format("'{0}' chooses between {1} stored ROMSIP tables: {2}", name, edit.RomsipStored.Count, string.Join(", ", setting.Profiles.Select(p => p.Label))));
            }
            return edit;
        }

        #region Current values

        private const int LineRoom = 27;    // from the start of a label to the place of a current value, without its brackets
        private string shownProblem;
        private HashSet<int> shown = new HashSet<int>();

        /// <summary>Why pages can't show current values on this image, null when they can.</summary>
        public string CurrentProblem { get { return shownProblem; } }

        private static int FieldWord(AmiSetupItem item) { return item.Fields.Count == 1 ? item.Fields[0].Key | (item.Fields[0].Value & 15) << 12 : 0; }

        /// <summary>The page shows the value the chipset runs with beside the setting.</summary>
        public bool ShowsCurrent(AmiSetupItem item) { return item.Fields.Count == 1 && shown.Contains(FieldWord(item)); }

        /// <summary>What the current value of a setting is read from, null when there is no such place: without register writes, for example.</summary>
        public LiveLine CurrentLine(AmiSetupItem item)
        {
            var field = WritesOf(item);
            if (field == null || RomsipAmi.IsChooser(field) || SettingProblem(item) != null) return null;
            var setting = ReadSetting(item);
            var line = LiveValues.ExtensionField(setting);
            if (line == null) return null;
            byte[] map;
            line.Format = LiveValues.CurrentFormat(setting, line, out map);
            if (map != null) line.Labels = LiveValues.NativeLabels(map, setting.Item.Options);
            return line;
        }

        /// <summary>The current value has room between the label and the value of the setting.</summary>
        public bool CurrentFits(AmiSetupItem item, LiveLine line) { return Text(Word(code, item.NameAt)).TrimEnd().Length + line.Placeholder.Length <= LineRoom; }

        /// <summary>Shows or hides current values. Those that don't fit are left out and named in the changes.</summary>
        public AmiSetupEdit SetCurrent(IEnumerable<AmiSetupItem> on, IEnumerable<AmiSetupItem> off)
        {
            if (shownProblem != null) throw new InvalidOperationException("This image can't show current values: " + shownProblem);
            var edit = new AmiSetupEdit { Slab = slabData, Language = languageData, Shown = new HashSet<int>(shown) };
            foreach (var item in off) if (edit.Shown.Remove(FieldWord(item))) edit.Changes.Add(item.Name.Trim() + " no longer shows its current value");
            foreach (var item in on) if (edit.Shown.Add(FieldWord(item))) edit.Changes.Add(item.Name.Trim() + " shows its current value");
            return edit;
        }

        /// <summary>The setup program with the current values of these CMOS fields. A field without a setting, a register or room goes.</summary>
        private byte[] ShowValues(byte[] client, HashSet<int> fields, List<string> log)
        {
            var list = new List<AmiCurrentValues.ShownValue>();
            foreach (var item in Items.Where(i => i.Fields.Count == 1 && fields.Contains(FieldWord(i))))
            {
                var line = CurrentLine(item);
                if (line != null && CurrentFits(item, line)) list.Add(new AmiCurrentValues.ShownValue { Field = FieldWord(item), Line = line });
                else log.Add(item.Name.Trim() + (line == null ? ": no register shows its current value" : ": the label leaves no room for the current value"));
            }
            return AmiCurrentValues.Apply(client, list);
        }

        #endregion

        /// <summary>Stores ROMSIP tables with the setting that chooses one of them. The setting is made on the page when there is none yet.</summary>
        public AmiSetupEdit SetProfiles(AmiSetupPage page, IList<RomsipProfiles.Profile> profiles)
        {
            var item = RomsipChooser;
            var setting = item != null ? ReadSetting(item) : new TweakSetting { Item = new TweaksMenu.ItemDef { Name = "ROMSIP Table", Help = "Loads a whole ROMSIP table. Auto = BIOS default" } };
            var run = item == null ? null : Tuple.Create(setting.Item.CmosIndex, setting.Item.CmosMask);
            if (run == null || run.Item2 / (run.Item2 & -run.Item2) < profiles.Count) run = FreeRuns(profiles.Count + 1, item).FirstOrDefault();
            if (run == null) throw new InvalidOperationException("There are no free CMOS bits left for this setting.");
            setting.Item.CmosIndex = run.Item1;
            setting.Item.CmosMask = run.Item2;
            setting.Item.Options.Clear();
            setting.Item.Options.Add("Auto");
            setting.Item.Options.AddRange(profiles.Select(p => p.Label.Trim()));
            setting.Profiles.Clear();
            setting.Profiles.AddRange(profiles.Select(p => p.Clone()));
            return item != null ? ChangeSetting(item, setting) : AddSetting(page, null, setting);
        }

        /// <summary>Takes out the setting that chooses a stored ROMSIP table, with the tables.</summary>
        public AmiSetupEdit RemoveProfiles()
        {
            var item = RomsipChooser;
            var page = item == null ? null : Pages.FirstOrDefault(p => p.Lines.Any(l => l.Item == item));
            if (page == null) throw new InvalidOperationException("The setting that chooses the ROMSIP table is on no page. Put it on a page first.");
            return DeleteSettings(page, page.Lines.Where(l => l.Item == item).ToList());
        }

        /// <summary>Equal in the bytes that are stored.</summary>
        private static bool SameTables(List<byte[]> a, List<byte[]> b)
        {
            return a.Count == b.Count && Enumerable.Range(0, a.Count).All(i => a[i].Skip(0x10).SequenceEqual(b[i].Skip(0x10)));
        }

        /// <summary>
        /// Brings the register writes in line with the items after a change: writes of a removed item go, and a setting that a parent
        /// hides writes nothing, as on Award.
        /// </summary>
        private AmiSetupEdit SyncWrites(AmiSetupEdit edit, List<NftField> fields = null)
        {
            if (edit.Changes.Count == 0 && fields == null) return edit;
            var was = Writes.Fields;
            if (fields == null) fields = was.Select(f => f.Clone()).ToList();
            if (fields.Count == 0 && was.Count == 0) return edit;
            var after = Parse(edit.Slab, edit.Language);
            foreach (var field in fields.ToList())
            {
                var item = after.Items.FirstOrDefault(i => i.Fields.Count == 1 && i.CmosBytes().Count() == 1 && i.CmosBytes().First().Key == field.CmosIndex && i.CmosBytes().First().Value == field.CmosMask);
                if (item == null) { fields.Remove(field); continue; }
                field.Gates.Clear();
                var seen = new HashSet<AmiSetupItem>();
                for (; item.DependsOn != null && seen.Add(item); item = item.DependsOn)
                {
                    var parent = item.DependsOn;
                    if (parent.Fields.Count != 1 || parent.CmosBytes().Count() != 1) continue;
                    var bits = parent.CmosBytes().First();
                    foreach (int value in item.HiddenBy.Distinct())
                        field.Gates.Add(new NftGate { ParentIndex = (byte)bits.Key, ParentMask = bits.Value, Kind = LinkKind.DisableWhenEqual, Value = (ushort)value });
                }
            }
            if (fields.Count == was.Count && Enumerable.Range(0, was.Count).All(i => fields[i].Early == was[i].Early) && EarlyHook.Serialize(fields, true).SequenceEqual(EarlyHook.Serialize(was, true))) return edit;
            var log = new List<string>();
            var changed = AmiRegisterWrites.Apply(edit.Slab, fields, log);
            after = Parse(changed, edit.Language);
            if (after.Writes.Problem != null || after.Writes.Fields.Count != fields.Count) throw new InvalidOperationException("The register writes did not read back correctly. Nothing was changed.");
            var result = new AmiSetupEdit { Slab = changed, Language = edit.Language };
            result.Changes.AddRange(edit.Changes);
            result.Changes.AddRange(log);
            return result;
        }

        #endregion

        #region Sets

        /// <summary>Why a setting of a set can't go onto an AMI page, null when it can.</summary>
        public string SetProblem(TweakSetting setting)
        {
            if (setting.IsLabelLine) return null;
            if (setting.Profiles.Count > 0) return RomsipProblem != null ? "They choose the ROMSIP table from Setup, which is not possible on this image" : ProfilesProblem(setting);
            if (setting.Writes.Any(w => w.IsRomsip))
            {
                if (RomsipProblem != null) return "They change the ROMSIP tables from Setup, which is not possible on this image";
                string romsip = RomsipAmi.SettingProblem(setting.Writes);
                if (romsip != null) return romsip;
            }
            if (setting.IsCommandRate) return "They need the Award boot hook";
            if (setting.Writes.Count > 0 && WritesProblem != null) return "They write registers, which is not possible on this image";
            return null;
        }

        /// <summary>The settings of a set that work here, and what is left out ("label: reason"). A label line goes too when all settings below it do.</summary>
        public TweakSet Usable(TweakSet set, List<string> left)
        {
            left.AddRange(set.Settings.Where(s => SetProblem(s) != null).Select(s => s.Item.Name.Trim() + ": " + SetProblem(s)));
            if (left.Count == 0) return set;
            var stay = new List<TweakSetting>();
            for (int i = 0; i < set.Settings.Count; i++)
            {
                var below = set.Settings.Skip(i + 1).TakeWhile(s => !s.IsLabelLine).ToList();
                if (set.Settings[i].IsLabelLine ? below.Count == 0 || below.Any(s => SetProblem(s) == null) : SetProblem(set.Settings[i]) == null) stay.Add(set.Settings[i]);
            }
            var part = set.Part(set.Name, stay);
            foreach (var orphan in part.WithoutParent().Where(s => set.Settings.Any(x => x.Item.Name == s.DependsOn))) TweakSet.DropParent(orphan);
            return part;
        }

        /// <summary>
        /// Puts the settings of a set onto a page, behind its last line; SetPreview has cut the set down to what is wanted. Each gets
        /// free CMOS bits of its own. Merge changes the page's settings of the same label instead, Replace first removes its settings.
        /// </summary>
        public AmiSetupEdit AddSet(AmiSetupPage page, TweakSet set, AddSetMode mode = AddSetMode.Add)
        {
            int pageNumber = Pages.IndexOf(page);
            AmiSetupEdit edit = null;
            Func<AmiSetup, AmiSetupEdit> nothing = setup => new AmiSetupEdit { Slab = setup.slabData, Language = setup.languageData };
            if (mode == AddSetMode.Replace && page.Lines.Any(l => l.Item != null && IsNewSetting(l.Item)))
                edit = DeleteSettings(page, page.Lines.Where(l => l.Item != null && IsNewSetting(l.Item)).ToList());
            // a label line of the set that the page has: Merge keeps it, Replace moves it to where the set has it, except the page's own title
            Func<AmiSetup, TweakSetting, IEnumerable<AmiSetupLine>> headings = (setup, label) => setup.Pages[pageNumber].Lines.Where(l => l.Kind == AmiLineKind.Heading &&
                string.Equals(l.Text.Trim(), (label.Item.Name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
            if (mode == AddSetMode.Replace)
                edit = Then(edit, setup =>
                {
                    var moving = set.Settings.Where(s => s.IsLabelLine && !string.IsNullOrWhiteSpace(s.Item.Name)).SelectMany(s => headings(setup, s)).Distinct()
                        .Where(l => setup.Pages[pageNumber].Lines.IndexOf(l) > 0).ToList();
                    return moving.Count == 0 ? nothing(setup) : setup.TakeOff(setup.Pages[pageNumber], moving);
                });
            Func<AmiSetup, TweakSetting, bool> onPage = (setup, label) => label.IsLabelLine && !string.IsNullOrWhiteSpace(label.Item.Name) &&
                (mode == AddSetMode.Merge ? headings(setup, label).Any() : mode == AddSetMode.Replace && headings(setup, label).Any(l => setup.Pages[pageNumber].Lines.IndexOf(l) == 0));
            var added = new List<KeyValuePair<TweakSetting, string>>();   // setting and its CMOS bits, by which it is found again
            Func<AmiSetup, string, AmiSetupItem> find = (setup, bits) => setup.Items.First(i => i.CmosText == bits);
            foreach (var source in set.Settings)
            {
                string problem = SetProblem(source);
                if (problem != null) throw new InvalidOperationException(source.Item.Name.Trim() + ": " + problem + ". Leave it out.");
                Func<AmiSetup, AmiSetupItem> match = setup => mode != AddSetMode.Merge || source.IsLabelLine ? null : setup.Pages[pageNumber].Lines.Where(l => l.Item != null && setup.IsNewSetting(l.Item) &&
                    string.Equals(l.Text.Trim(), source.Item.Name.Trim(), StringComparison.OrdinalIgnoreCase)).Select(l => l.Item).FirstOrDefault();
                edit = Then(edit, setup =>
                {
                    var target = setup.Pages[pageNumber];
                    return source.BlankLineAbove == true && match(setup) == null && !onPage(setup, source) && target.Lines.Count > 0 && target.Lines.Last().Kind != AmiLineKind.Gap ? setup.InsertGap(target, null, 0) : nothing(setup);
                });
                edit = Then(edit, setup =>
                {
                    var target = setup.Pages[pageNumber];
                    if (source.IsLabelLine)
                        return string.IsNullOrWhiteSpace(source.Item.Name) ? setup.InsertGap(target, null, 0) :
                            onPage(setup, source) ? nothing(setup) : setup.InsertLabel(target, null, source.Item.Name.Trim());
                    var copy = TweakSet.FromXml(new TweakSet { Settings = { source } }.ToXml()).Settings[0];
                    copy.Item.Help = SetHelp(copy.Item.Help);
                    if (copy.HiddenOptions != null)
                        for (int i = 0; i < copy.Item.Options.Count && i < copy.HiddenOptions.Count; i++) if (copy.HiddenOptions[i]) copy.Item.Options[i] = HiddenOption;
                    int values = (copy.Item.KeyInMax > 0 ? copy.Item.KeyInMax : copy.Item.Options.Count - 1) + 1;
                    var own = match(setup);
                    var bits = own == null ? new KeyValuePair<int, byte>() : own.CmosBytes().First();
                    var run = own != null && bits.Value / (bits.Value & -bits.Value) + 1 >= values ? Tuple.Create(bits.Key, (int)bits.Value) : setup.FreeRuns(values, own).FirstOrDefault();
                    if (run == null) throw new InvalidOperationException(string.Format("There are no free CMOS bits left for {0}. Leave some settings out.", source.Item.Name.Trim()));
                    copy.Item.CmosIndex = run.Item1;
                    copy.Item.CmosMask = run.Item2;
                    added.Add(new KeyValuePair<TweakSetting, string>(source, string.Format("{0:X2}h / {1:X2}h", run.Item1, run.Item2)));
                    return own != null ? setup.ChangeSetting(own, copy) : setup.AddSetting(target, null, copy);
                });
            }
            // parents, once all items are there
            foreach (var child in added.Where(a => a.Key.DependsOn != null))
                edit = Then(edit, setup =>
                {
                    var own = child.Key.DependsOnIndex.HasValue ? added.FirstOrDefault(a => a.Key == set.Settings[child.Key.DependsOnIndex.Value]) :
                        added.FirstOrDefault(a => a.Key != child.Key && a.Key.Item.Name.Trim() == child.Key.DependsOn.Trim());
                    var parent = own.Value != null ? find(setup, own.Value) : setup.Pages[pageNumber].Lines.Where(l => l.Item != null && l.Text.Trim() == child.Key.DependsOn.Trim()).Select(l => l.Item).FirstOrDefault();
                    var item = find(setup, child.Value);
                    string why = parent == null ? "there is no " + child.Key.DependsOn.Trim() + " here" : parent.Kind != AmiItemKind.Options ? parent.Name.Trim() + " has no list of options" :
                        DependsProblem(item);
                    if (why != null)
                    {
                        var same = nothing(setup);
                        if (item.DependsOn == null) same.Changes.Add(item.Name.Trim() + " is always shown: " + why);
                        return same;
                    }
                    var rule = new ItemLink { Kind = child.Key.DependsKind, Value = (ushort)child.Key.DependsValue };
                    return setup.SetDepends(item, parent, Enumerable.Range(0, parent.Options.Count).Where(v => !rule.ChildrenEnabled(v)).ToList());
                });
            edit = edit ?? nothing(this);
            // one line about the register writes says enough
            var writeLines = edit.Changes.Where(c => c.StartsWith(WritesLog)).ToList();
            foreach (var line in writeLines.Take(writeLines.Count - 1)) edit.Changes.Remove(line);
            return edit;
        }

        private const string WritesLog = "register writes for ";
        private const int SetHelpLines = 12;    // in front of the key legend

        /// <summary>Help from a set, without what only holds on Award, and cut at a sentence when it is longer than the help box.</summary>
        private string SetHelp(string help)
        {
            help = (help ?? "").Replace("\r", "").Replace("\n", " ").Replace("  ", " ").Trim();
            help = help.Replace("Set by the option ROM at POST.", "").Replace("Written right after the BIOS's memory init (boot hook); clear CMOS", "Written early in POST; clear CMOS");
            while (HelpText(help).Split('\n').Length > SetHelpLines)
            {
                int cut = help.TrimEnd('.').LastIndexOf(". ", StringComparison.Ordinal);
                if (cut <= 0) { help = string.Join(" ", HelpText(help).Split('\n').Take(SetHelpLines)); break; }
                help = help.Substring(0, cut + 1);
            }
            return help.Trim();
        }

        /// <summary>Removes settings for good that this tool added, with their lines, writes and defaults.</summary>
        public AmiSetupEdit DeleteSettings(AmiSetupPage page, IList<AmiSetupLine> lines)
        {
            var going = lines.Select(l => l.Item).Distinct().ToList();
            var bad = going.FirstOrDefault(i => i == null || !IsNewSetting(i));
            if (going.Contains(null) || bad != null) throw new InvalidOperationException("Only settings made with this tool can be deleted from a page.");
            var numbers = going.Select(i => Items.IndexOf(i)).ToList();
            // clear their defaults, so the bits are as new
            var edit = Then(TakeOff(page, lines), setup => setup.RemoveItems(numbers.Select(n => setup.Items[n]).ToList()));
            var tables = FindDefaults(edit.Slab);
            foreach (var used in going.SelectMany(i => i.CmosBytes()))
                foreach (int table in new[] { tables.Optimal, tables.FailSafe }) edit.Slab[table + used.Key - FirstDefault] &= (byte)~used.Value;
            return edit;
        }

        #endregion
    }
}
