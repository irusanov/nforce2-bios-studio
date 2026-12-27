using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>What the AMI setup page editor asks the window to do.</summary>
    public sealed class AmiSetupActions
    {
        /// <summary>Makes a change and puts it into the image; the window then calls Show again.</summary>
        public Func<string, Func<AmiSetup, AmiSetupEdit>, bool> Apply;
        /// <summary>Opens the setup screen window on a page and line.</summary>
        public Action<AmiSetupPage, AmiSetupLine> OpenScreen;
        /// <summary>Edits the setting of a line, or adds one behind it (null = at the end of the page).</summary>
        public Func<AmiSetupPage, AmiSetupLine, bool, bool> EditSetting;
        public Func<AmiSetupPage, bool> AddSet;
        public Func<AmiSetupPage, IList<AmiSetupLine>, bool> SaveSet;
        public Func<AmiSetupPage, bool> ExportPage;
        /// <summary>Picks which settings of the page show the value the chipset runs with.</summary>
        public Func<AmiSetupPage, bool> CurrentValues;
        public Func<bool> MakeRoom;
    }

    // Settings on AMI setup pages: the same dialogs and set files as on Award, saved through AmiSetup (Core/AmiSettings.cs).
    public partial class MainWindow
    {
        /// <summary>About one setting with a few options; below that Make room is offered first.</summary>
        private const int AmiRoomForSetting = 40;

        private AmiSetupView CreateAmiSetupView()
        {
            return new AmiSetupView(new AmiSetupActions
            {
                Apply = ApplyAmiEdit, OpenScreen = OpenAmiScreen, EditSetting = EditAmiSetting, AddSet = AddAmiSet, SaveSet = SaveAmiSet, ExportPage = ExportAmiPage, CurrentValues = AmiCurrentValuesOf,
                MakeRoom = () => MakeAmiRoom(cmosMap as AmiSetup),
            });
        }

        private bool MakeAmiRoom(AmiSetup amiSetup)
        {
            return amiSetup != null && amiSetup.RoomToAdd > 0 && Dialogs.Confirm(this, "Make room",
                string.Format("Adds {0:N0} bytes for settings, setup pages, submenus and lines ({1} are free now).{2}{2}", amiSetup.RoomToAdd, amiSetup.FreeBytes, Environment.NewLine) +
                "They go into memory behind another part of the BIOS that no part claims. Checked with the BIOS's own loader and setup in the emulator, not on a board. " +
                "AMIBCP may not open the image once pages use the added room.", "Make room", "Cancel") && ApplyAmiEdit("room", s => s.AddRoom());
        }

        /// <summary>The setup of the image, with room for new settings when the user wants it. Null = cancelled or no setup.</summary>
        private AmiSetup AmiSetupWithRoom(int needed = AmiRoomForSetting)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null || amiSetup.FreeBytes >= needed || amiSetup.RoomToAdd <= 0) return amiSetup;
            return MakeAmiRoom(amiSetup) ? cmosMap as AmiSetup : null;
        }

        private string AmiWritesState()
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return "The setup of this image could not be read.";
            if (amiSetup.WritesProblem != null) return "Not available on this image: " + amiSetup.WritesProblem;
            return (amiSetup.WritesCount == 0 ? "No setting writes registers yet." : string.Format("{0} setting{1} registers.", amiSetup.WritesCount, amiSetup.WritesCount == 1 ? " writes" : "s write")) +
                " AMI images need no option ROM for this: the code goes behind the records of the SMI handlers, which POST calls. The LAN boot ROM stays.";
        }

        private bool EditAmiSetting(AmiSetupPage page, AmiSetupLine line, bool add)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return false;
            int pageNumber = amiSetup.Pages.IndexOf(page), lineNumber = page == null ? -1 : line == null ? page.Lines.Count - 1 : page.Lines.IndexOf(line), item = add ? -1 : amiSetup.Items.IndexOf(line.Item);
            if (add) amiSetup = AmiSetupWithRoom();
            if (amiSetup == null) return false;
            SettingDialog dialog = null;
            var source = new AmiSettingSource(this, pageNumber, lineNumber, item, () => dialog);
            dialog = new SettingDialog(source, false, true, amiSetup) { Owner = this };
            bool ok = dialog.ShowDialog() == true || dialog.SavedAny;
            if (ok) source.Reveal();
            return ok;
        }

        private bool AddAmiSet(AmiSetupPage page)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return false;
            int number = amiSetup.Pages.IndexOf(page);
            string path = PickTweakSet(this, page.Title);
            if (path == null) return false;
            try
            {
                var left = new List<string>();
                var set = amiSetup.Usable(TweakSet.FromXml(File.ReadAllText(path)), left);
                string name = set.Name ?? Path.GetFileNameWithoutExtension(path);
                string leftOut = string.Join("\n\n", left.GroupBy(l => l.Substring(l.LastIndexOf(": ", StringComparison.Ordinal) + 2))
                    .Select(g => g.Key + ":\n" + string.Join(", ", g.Select(l => l.Substring(0, l.LastIndexOf(": ", StringComparison.Ordinal))))));
                if (!set.Settings.Any(s => !s.IsLabelLine))
                {
                    Dialogs.Show(this, "Nothing in this set works on an AMI image.\n\n" + leftOut, "Add set to page", MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
                }
                int works = set.Settings.Count(s => !s.IsLabelLine);
                if (left.Count > 0 && !Dialogs.Confirm(this, "Add set to page", string.Format("{0} of the {1} settings in this set can't go on an AMI image:\n\n{2}\n\n" +
                        "Go on with the other {3}?", left.Count, left.Count + works, leftOut, works), "Continue", "Cancel"))
                    return false;
                amiSetup = AmiSetupWithRoom();
                if (amiSetup == null) return false;
                page = amiSetup.Pages[number];
                var preview = BusyWindow.Run("Add set to page", "Checking which settings fit this BIOS...", () => SetPreview.ForAmi(set, amiSetup, page));
                var dialog = new AddSetDialog(page.Title, name, preview, (index, mask, writes, early) => writes == 0 ? null : InRomsip(preview, index, mask) ? "ROMSIP table" : early ? "Early in POST" : "End of POST", null, left.Count == 0 ? null : left.Count + " settings of the set are left out, not possible on AMI images.",
                    "The next start writes it to the flash and restarts.") { Owner = this };
                if (dialog.ShowDialog() != true) return false;
                preview.Apply(dialog.Ticked, dialog.Mode);
                var mode = dialog.Mode;
                return ApplyAmiEdit(name, s => s.AddSet(page, set, mode));
            }
            catch (Exception ex)
            {
                ShowError("Add set to page", ex);
                return false;
            }
        }

        /// <summary>The setting of the set with these CMOS bits changes the ROMSIP tables.</summary>
        private static bool InRomsip(SetPreview preview, int index, int mask)
        {
            return preview.Set.Settings.Any(s => s.Item.CmosIndex == index && s.Item.CmosMask == mask && s.Writes.Any(w => w.IsRomsip));
        }

        /// <summary>The stored ROMSIP tables of an AMI image, for the window that edits them.</summary>
        private RomsipProfiles.Info AmiProfilesInfo()
        {
            var amiSetup = cmosMap as AmiSetup;
            string problem = amiSetup == null ? "the setup of this image could not be read." : amiSetup.RomsipProblem ?? amiSetup.WritesProblem;
            var info = new RomsipProfiles.Info { Ami = true, Reason = problem };
            if (problem != null) return info;
            info.LongestLabel = Math.Min(info.LongestLabel, amiSetup.MaxOption);
            var chooser = amiSetup.RomsipChooser;
            info.State = chooser == null ? RomsipProfiles.HookState.Ready : RomsipProfiles.HookState.Applied;
            if (chooser == null) return info;
            var bits = chooser.CmosBytes().First();
            info.CmosIndex = bits.Key;
            info.CmosMask = bits.Value;
            info.Profiles.AddRange(amiSetup.ReadSetting(chooser).Profiles);
            return info;
        }

        private const int NewAmiProfileField = 0x100;   // plus the number of the page

        /// <summary>The setting that chooses the table, or the pages a new one can go on.</summary>
        private List<RomsipProfileField> AmiProfileFields()
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return new List<RomsipProfileField>();
            var chooser = amiSetup.RomsipChooser;
            if (chooser != null)
            {
                var bits = chooser.CmosBytes().First();
                return new List<RomsipProfileField> { new RomsipProfileField { Text = string.Format("{0}   (CMOS {1})", chooser.Name.Trim(), chooser.CmosText), CmosIndex = bits.Key, Mask = bits.Value } };
            }
            return amiSetup.Pages.Select((p, i) => new RomsipProfileField { Text = string.Format("New setting \"ROMSIP Table\" on {0}", p.Title), CmosIndex = NewAmiProfileField + i, Mask = 0x0F }).ToList();
        }

        /// <summary>Stores these tables with the setting that chooses one; null takes both out.</summary>
        private bool ApplyAmiProfiles(IList<RomsipProfiles.Profile> profiles, int index)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return false;
            bool add = amiSetup.RomsipChooser == null;
            if (add && (profiles == null || AmiSetupWithRoom() == null)) return false;
            return ApplyAmiEdit("ROMSIP profiles", s => profiles == null ? s.RemoveProfiles() : s.SetProfiles(add ? s.Pages[index - NewAmiProfileField] : null, profiles));
        }

        /// <summary>Asked once per image, when the first setting that changes the ROMSIP tables goes in.</summary>
        private bool ConfirmAmiRomsip(Window owner)
        {
            return Dialogs.Confirm(owner, "Settings that change the ROMSIP tables",
                "The chipset loads these values from the flash chip before the BIOS runs. So after a change in setup the board writes the 4 KB with its ROMSIP tables again during startup and restarts once.\n\n" +
                "\u2022 The tables for 133, 166 and 200 MHz change. The one for 100 MHz never does.\n" +
                "\u2022 Flash the image with its boot block, or the settings do nothing.\n" +
                "\u2022 Don't switch the board off while it restarts: if the power fails during that write, only an external programmer helps.\n" +
                "\u2022 If a value keeps the board from starting: clear CMOS, set the FSB jumpers to 100 MHz and start once. That writes the BIOS's own tables back.\n\n" +
                "Tested only in an emulator, with the BIOS's own flash code. Have an external programmer or a spare BIOS chip at hand for the first try.", "Go on", "Cancel");
        }

        private bool SaveAmiSet(AmiSetupPage page, IList<AmiSetupLine> lines)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return false;
            try
            {
                var left = lines.Where(l => l.Kind != AmiLineKind.Gap && l.Kind != AmiLineKind.Heading && (l.Item == null || !amiSetup.CanSave(l.Item))).Select(l => AmiSetup.LineName(l)).ToList();
                int saved = lines.Count(l => l.Kind == AmiLineKind.Heading || l.Item != null && amiSetup.CanSave(l.Item));
                if (left.Count > 0 && !Dialogs.Confirm(this, "Save as set", "A set holds label lines and the settings made in the Studio, not the BIOS's own items or submenus. These stay out:\n\n" +
                        string.Join(", ", left) + "\n\nSave the other " + saved + "?", "Save", "Cancel"))
                    return false;
                return ConfirmRulesLeftOut(amiSetup, lines, "Save as set") && SaveSelectedSet(this, amiSetup.ReadSet(page.Title, lines));
            }
            catch (Exception ex)
            {
                ShowError("Save as set", ex);
                return false;
            }
        }

        /// <summary>Page menu, Export page's settings as set: names the BIOS's own items that stay out, then writes the rest.</summary>
        private bool ExportAmiPage(AmiSetupPage page)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return false;
            try
            {
                var set = amiSetup.ReadSet(page.Title, amiSetup.PageSetLines(page));
                var left = page.Lines.Where(l => l.Kind != AmiLineKind.Gap && l.Kind != AmiLineKind.Heading && !l.Hidden && (l.Item == null || !amiSetup.CanSave(l.Item)))
                    .Select(l => l.Text.Trim()).Where(n => n.Length > 0).Distinct().ToList();
                return ConfirmPageExport(left, set.Settings) && ConfirmRulesLeftOut(amiSetup, amiSetup.PageSetLines(page), "Export page's settings as set") && SaveSelectedSet(this, set);
            }
            catch (Exception ex)
            {
                ShowError("Export page's settings as set", ex);
                return false;
            }
        }

        /// <summary>Names the settings whose dependency a set has no rule for. True = go on without it.</summary>
        private bool ConfirmRulesLeftOut(AmiSetup amiSetup, IEnumerable<AmiSetupLine> lines, string title)
        {
            var rules = amiSetup.RulesLeftOut(lines);
            return rules.Count == 0 || Dialogs.Confirm(this, title, "A set can't hold these dependencies. The settings are saved, but will always be shown where the set is added:\n\n" +
                string.Join("\n", rules), "Save", "Cancel");
        }

        /// <summary>Page menu, Current values: a list of the settings whose value can be read back.</summary>
        private bool AmiCurrentValuesOf(AmiSetupPage page)
        {
            var amiSetup = cmosMap as AmiSetup;
            if (amiSetup == null) return false;
            try
            {
                var choices = page.Lines.Where(l => l.Item != null).Select(l => l.Item).Distinct().Select(i => new { Item = i, Line = amiSetup.CurrentLine(i) }).Where(c => c.Line != null).ToList();
                var room = choices.Where(c => amiSetup.CurrentFits(c.Item, c.Line)).ToList();
                string tight = choices.Count == room.Count ? "" : "\n\nThe label is too long to show the value beside it: " + string.Join(", ", choices.Except(room).Select(c => c.Item.Name.Trim()));
                if (room.Count == 0)
                {
                    Dialogs.Show(this, "No setting on this page has a value that can be read back. Only settings that write a register or the ROMSIP table do." + tight, "Current values", MessageBoxButton.OK, MessageBoxImage.Information);
                    return false;
                }
                var dialog = new CheckListDialog("Current values", "Setup shows the value the board runs with in front of the setting's own value, such as (8) [Auto]. It comes from the first register the setting writes, or from the ROMSIP table the chipset loaded. " +
                    "The preview shows question marks. Experimental." + tight, room.Select(c => c.Line.Description).ToList(), room.Select(c => amiSetup.ShowsCurrent(c.Item)).ToList(), "Apply") { Owner = this };
                if (dialog.ShowDialog() != true) return false;
                var numbers = room.Select(c => amiSetup.Items.IndexOf(c.Item)).ToList();
                var ticked = dialog.Checked;
                return ApplyAmiEdit("current values", s => s.SetCurrent(numbers.Where((n, i) => ticked[i]).Select(n => s.Items[n]), numbers.Where((n, i) => !ticked[i]).Select(n => s.Items[n])));
            }
            catch (Exception ex)
            {
                ShowError("Current values", ex);
                return false;
            }
        }

        /// <summary>The settings of an AMI page for the setting dialog. Pages and items go by their number, as every save reads the setup again.</summary>
        private sealed class AmiSettingSource : ISettingSource
        {
            private readonly MainWindow main;
            private readonly int page;
            private readonly Func<Window> owner;
            private int behind, item;

            public AmiSettingSource(MainWindow main, int page, int behind, int item, Func<Window> owner)
            {
                this.main = main;
                this.page = page;
                this.behind = behind;
                this.item = item;
                this.owner = owner;
            }

            private AmiSetup Setup { get { return (AmiSetup)main.cmosMap; } }
            private AmiSetupItem Item { get { return item < 0 ? null : Setup.Items[item]; } }
            private AmiSetupPage Page { get { return page < 0 ? null : Setup.Pages[page]; } }

            public string Target { get { return "the image"; } }
            public string Title { get { return item < 0 ? "New setting on " + Page.Title : Item.Name.Trim() + " \u00B7 Setting on CMOS " + Item.CmosText; } }

            public TweakSettingData Load()
            {
                var data = new TweakSettingData();
                if (item < 0)
                {
                    data.Options.Add(new TweakOptionRow { Label = "Auto" });
                    return data;
                }
                var setting = Setup.ReadSetting(Item);
                var def = setting.Item;
                data.Name = def.Name;
                data.Help = def.Help.Replace("\n", Environment.NewLine);
                data.Cmos = def.CmosIndex.ToString("X2");
                data.Mask = def.CmosMask.ToString("X2");
                data.KeyIn = def.KeyInMax > 0;
                data.KeyInMax = def.KeyInMax > 0 ? def.KeyInMax.ToString() : "";
                data.KeyInHex = def.KeyInHex;
                data.HasHiddenOptions = def.Options.Contains(AmiSetup.HiddenOption);
                data.Options.AddRange(LookupRows(def, setting.Lut));
                data.Writes.AddRange(setting.Writes.Select(TweakWriteRow.From));
                data.Relative = setting.Relative;
                data.Early = setting.Early;
                return data;
            }

            public bool Save(TweakSettingData data)
            {
                var setting = ParseSetting(data);
                // the stored ROMSIP tables aren't in the dialog
                if (item >= 0) setting.Profiles.AddRange(Setup.ReadSetting(Item).Profiles);
                bool same = false;
                Func<AmiSetup, AmiSetupEdit> change;
                if (item < 0) change = s => s.AddSetting(s.Pages[page], behind < 0 ? null : s.Pages[page].Lines[behind], setting);
                else
                {
                    var old = Item;
                    var used = old.CmosBytes().First();
                    bool moved = used.Key != setting.Item.CmosIndex || used.Value != setting.Item.CmosMask, other = setting.Item.KeyInMax > 0 != (old.Kind == AmiItemKind.Number) ||
                        setting.Item.KeyInMax == 0 && setting.Item.Options.Count != old.Options.Count;
                    if (!Setup.IsNewSetting(old) && (moved || other) && !Dialogs.Confirm(owner() ?? main, "Item of the BIOS",
                            string.Format("{0} is an item of the BIOS. Its code may read CMOS {1} by itself and expects the values it knows, so {2} can break the item.", old.Name.Trim(), old.CmosText,
                            moved ? "other CMOS bits" : "other options"), "Save anyway", "Cancel"))
                        return false;
                    change = s => s.ChangeSetting(s.Items[item], setting);
                }
                bool done = main.ApplyAmiEdit(setting.Item.Name.Trim(), s =>
                {
                    var edit = change(s);
                    same = edit.Changes.Count == 0;
                    return edit;
                });
                if (!done) return same;
                if (item < 0)
                {
                    behind++;
                    item = Setup.Items.IndexOf(Page.Lines[behind].Item);
                }
                return true;
            }

            /// <summary>The page's settings from top to bottom.</summary>
            private List<int> Order()
            {
                return Page == null ? new List<int>() : Page.Lines.Where(l => l.Item != null && AmiSetup.SettingProblem(l.Item) == null).Select(l => Setup.Items.IndexOf(l.Item)).Distinct().ToList();
            }

            public bool CanMove(int direction)
            {
                var order = Order();
                int k = order.IndexOf(item);
                return k >= 0 && k + direction >= 0 && k + direction < order.Count;
            }

            public void Move(int direction)
            {
                if (CanMove(direction)) item = Order()[Order().IndexOf(item) + direction];
            }

            public string Position
            {
                get
                {
                    if (item < 0) return "new";
                    var order = Order();
                    return order.Contains(item) ? order.IndexOf(item) + 1 + " of " + order.Count : null;
                }
            }

            public IEnumerable<Tuple<int, int>> FreeRuns(int count, bool upper) { return Setup.FreeRuns(count, Item); }

            /// <summary>Selects the line of the setting in the editor.</summary>
            public void Reveal()
            {
                if (Page != null && Item != null) main.amiSetupView.Reveal(Page, Page.Lines.FirstOrDefault(l => l.Item == Item));
            }
        }
    }
}
