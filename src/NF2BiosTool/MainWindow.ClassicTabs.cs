using System;
using System.Linq;
using System.Windows;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    // The "Setup with tabs" card of the BIOS patches page: the classic main menu made into ASUS-style tabs, and back.
    public partial class MainWindow
    {
        private const string TabsTitle = "Setup with tabs";

        private void RefreshClassicTabs(AwardBios award)
        {
            ClassicTabsButton.IsEnabled = false;
            ClassicTabsButton.Content = "Convert to tabs...";
            ClassicTabsUpdateButton.Visibility = Visibility.Collapsed;
            ClassicTabsCard.Status = PatchStatus.Unavailable;
            ClassicTabsCard.State = "Award BIOS images only.";
            if (award == null || award.SystemModule == null) return;
            try
            {
                byte[] ext = SafeData(ExtModule(award));
                var tabs = ClassicTabs.Read(ext);
                if (tabs != null)
                {
                    ClassicTabsCard.State = "Tabs: " + TabNames(tabs) + "." + (tabs.StockLook ? "" :
                        " An earlier version made them; 'Update the look' gives them the frame, title and tab bar of the ASUS setups.") + (!SelectionBar.IsOld(ext) || !tabs.OldBar ? "" :
                        " Their highlight bar disappears after about a second on some lines; '" + (tabs.StockLook ? "Fix the highlight bar" : "Update the look") + "' corrects that.");
                    ClassicTabsButton.Content = "Back to classic menu...";
                }
                else
                {
                    string reason;
                    var plan = ClassicTabs.Plan(SafeData(award.SystemModule), SafeData(LanguageModule(award)), ext, out reason);
                    ClassicTabsCard.State = plan == null ? "Unavailable. " + reason : "Classic main menu. It can become the tabs " + TabNames(plan) + ".";
                    if (plan == null) return;
                }
                if (!award.CanSave) { ClassicTabsCard.State = "Unavailable. Studio cannot save this image."; return; }
                ClassicTabsCard.Status = StatusOf(true, tabs != null);
                ClassicTabsButton.IsEnabled = true;
                if (tabs != null && (!tabs.StockLook || tabs.OldBar))
                {
                    ClassicTabsUpdateButton.Content = tabs.StockLook ? "Fix the highlight bar" : "Update the look";
                    ClassicTabsUpdateButton.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex) { ClassicTabsCard.State = ex.Message; }
        }

        // Tabs from an earlier version get the current code. Names, order, pages and settings stay, so there is nothing to ask.
        private void ClassicTabsUpdateButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return;
            var undo = award.SaveEditState();
            try
            {
                var extModule = ExtModule(award);
                byte[] sys = award.SystemModule.GetData(), ext = extModule.GetData();
                Patch(TabsTitle, () =>
                {
                    ClassicTabs.Update(sys, ref ext);
                    award.ReplaceModule(extModule, ext, null);
                    return new System.Collections.Generic.List<string>();
                });
                if (!FitMultiplier(award, extModule, ref undo, "tabs")) { RefreshAll(); return; }
                Log("Setup: tabs updated to the current version");
            }
            catch (Exception ex)
            {
                undo();
                ShowError(TabsTitle, ex);
            }
            RefreshAll();
        }

        private static string TabNames(ClassicTabs tabs) { return string.Join(", ", tabs.Tabs.Select(t => t.Label)); }

        private void ClassicTabsButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return;
            string nl = Environment.NewLine;
            bool back = ClassicTabs.Read(SafeData(ExtModule(award))) != null;
            string text = back
                ? "Bring the classic main menu back?" + nl + nl + "Changes made to pages and settings in the meantime stay."
                : "Turn the classic main menu into tabs?" + nl + nl +
                  "Every page the main menu opens becomes a tab; the menu's other lines (defaults, password, save, exit) move to a tab named Exit. Left and Right switch tabs, and the selected line gets a bar across the page. " +
                  "Settings, their values and defaults stay as they are, and this card can change the setup back." + nl + nl +
                  "Experimental: so far this only ran in an emulator, with the BIOS's own setup code, not on a board. Keep a way to reflash the chip at hand.";
            if (!Dialogs.Confirm(this, TabsTitle, text, back ? "Back to classic menu" : "Convert to tabs", "Cancel")) return;

            var undo = award.SaveEditState();
            try
            {
                var extModule = ExtModule(award);
                byte[] sys = award.SystemModule.GetData(), lang = LanguageModule(award).GetData(), ext = extModule.GetData();
                var log = Patch(TabsTitle, () =>
                {
                    var lines = back ? ClassicTabs.Remove(sys, lang, ref ext)
                        : new System.Collections.Generic.List<string> { "tabs: " + TabNames(ClassicTabs.Apply(sys, lang, ref ext)) };
                    award.ReplaceModule(award.SystemModule, sys, null);
                    award.ReplaceModule(extModule, ext, null);
                    return lines;
                });
                if (!back && !FitMultiplier(award, extModule, ref undo, "tabs")) { RefreshAll(); return; }
                Log(back ? "Setup: classic main menu restored" : "Setup: main menu converted to tabs");
                LogLines(log);
            }
            catch (Exception ex)
            {
                undo();
                ShowError(TabsTitle, ex);
            }
            RefreshAll();   // reads the layout from awardext.rom again
        }
    }
}
