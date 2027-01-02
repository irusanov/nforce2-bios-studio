using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    // The "Highlight bar" card of the BIOS patches page: the whole selected line of the BIOS setup is marked, not only its value.
    public partial class MainWindow
    {
        private const string BarTitle = "Highlight bar";

        private void RefreshSelectionBar(AwardBios award)
        {
            SelectionBarCheck.IsEnabled = false;
            SelectionBarCheck.IsChecked = false;
            SelectionBarCard.Status = PatchStatus.Unavailable;
            SelectionBarCard.State = "Award BIOS images only.";
            if (award == null || award.SystemModule == null) return;
            try
            {
                byte[] ext = SafeData(ExtModule(award));
                bool on = SelectionBar.IsOn(ext);
                string reason = SelectionBar.Check(ext);
                SelectionBarCheck.IsChecked = on;
                if (reason != null) { SelectionBarCard.State = "Unavailable. " + reason; return; }
                if (!award.CanSave) { SelectionBarCard.State = "Unavailable. Studio cannot save this image."; return; }
                var tabs = ClassicTabs.Read(ext);
                bool old = on && SelectionBar.IsOld(ext), ofTabs = tabs != null && tabs.OldBar;
                SelectionBarCard.State = on ? "The selected line is marked from the left border to the scroll bar." + (!old ? "" : " Update needed: an earlier version added it, and on the board it disappears after about a second on some lines. " +
                        (ofTabs ? "The button on the 'Setup with tabs' card corrects that." : "Clear the box and tick it again to correct that.")) + ExtensionBarNote()
                    : "The BIOS marks the selected line its own way.";
                SelectionBarCard.Status = old ? PatchStatus.Update : StatusOf(true, on);
                SelectionBarCheck.IsEnabled = true;
            }
            catch (Exception ex) { SelectionBarCard.State = ex.Message; }
        }

        /// <summary>An extension built before the bar existed draws its pages without it.</summary>
        private string ExtensionBarNote()
        {
            var state = ImageStamp((AwardBios)bios);
            if (barNote != null && barNoteStamp.SequenceEqual(state)) return barNote;
            string note = ReadBarNote();
            barNoteStamp = state;
            return barNote = note;
        }

        private string barNote;
        private object[] barNoteStamp;

        private string ReadBarNote()
        {
            var old = LoadSetupScreen(false).Items.FirstOrDefault(i => i.Extension != null && !i.ExtensionBar);
            return old == null ? "" : " The extension \"" + old.Name.Trim() + "\" was built by an earlier version and marks only the value on its pages. " +
                "Run Manage set, Validate and apply once to give it the bar.";
        }

        private void SelectionBarCheck_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return;
            bool on = SelectionBarCheck.IsChecked == true;
            var undo = award.SaveEditState();
            try
            {
                var module = ExtModule(award);
                Patch(BarTitle, () =>
                {
                    byte[] ext = module.GetData();
                    SelectionBar.Set(ref ext, on);
                    award.ReplaceModule(module, ext, null);
                    return new List<string>();
                });
                if (on && !FitMultiplier(award, module, ref undo, "highlight bar")) { RefreshAll(); return; }
                Log(on ? "Setup: highlight bar across the selected line" : "Setup: highlight bar removed");
            }
            catch (Exception ex)
            {
                undo();
                ShowError(BarTitle, ex);
            }
            RefreshAll();   // the setup preview reads it from awardext.rom
        }
    }
}
