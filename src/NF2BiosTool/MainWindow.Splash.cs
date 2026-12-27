using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    /// <summary>The "Splash screen" card on the BIOS patches page (Core/SplashLogo.cs, Core/SplashPicture.cs).</summary>
    public partial class MainWindow
    {
        private const string SplashTitle = "Splash screen";
        private SplashPicture genericSplash;
        private SplashPicture chosenSplash;     // null = the generic one

        private SplashPicture GenericSplash()
        {
            if (genericSplash == null)
                using (var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/splash-generic.bmp")).Stream)
                using (var copy = new MemoryStream())
                {
                    stream.CopyTo(copy);
                    genericSplash = SplashPicture.Generic(copy.ToArray());
                }
            return genericSplash;
        }

        private static AwardModule SplashModule(AwardBios award)
        {
            return award == null ? null : award.Modules.FirstOrDefault(m => m.TypeId == SplashLogo.ModuleId);
        }

        /// <summary>POST reads this item itself to show or skip the splash screen, so it needs no register writes.</summary>
        private bool IsSplashItem(SetupItem item)
        {
            var award = bios as AwardBios;
            if (item == null || award == null || award.SystemModule == null) return false;
            var info = SplashLogo.Detect(SafeData(award.SystemModule));
            return info.HasGate && item.CmosIndex == info.Index && item.CmosMask == info.Mask;
        }

        private void RefreshSplash(AwardBios award)
        {
            SplashChooseButton.IsEnabled = SplashApplyButton.IsEnabled = SplashRemoveButton.IsEnabled = false;
            SplashItemButton.Visibility = Visibility.Collapsed;
            SplashApplyButton.Content = "Add";
            SplashNameText.Text = "";
            SplashImage.Source = null;
            SplashCard.State = "Award BIOS images only.";
            SplashCard.Status = PatchStatus.Unavailable;
            if (award == null || award.SystemModule == null) return;
            try
            {
                var info = SplashLogo.Detect(SafeData(award.SystemModule));
                var module = SplashModule(award);
                if (!info.Supported)
                {
                    SplashCard.State = info.Reason;
                    return;
                }
                var picture = chosenSplash ?? GenericSplash();
                byte[] installed = SafeData(module);
                int used;
                bool generic = installed != null && installed.SequenceEqual(GenericSplash().Build(256, out used));
                SplashChooseButton.IsEnabled = true;
                SplashApplyButton.IsEnabled = module == null || chosenSplash != null || !generic;
                SplashApplyButton.Content = module == null ? "Add" : chosenSplash == null ? "Use generic" : "Replace";
                SplashRemoveButton.IsEnabled = module != null || info.HasGate;

                bool showInstalled = module != null && chosenSplash == null;
                SplashNameText.Text = !showInstalled ? picture.Name : generic ? GenericSplash().Name : "In this BIOS: " + module.Name;
                SplashNameText.ToolTip = SplashNameText.Text;
                byte[] shown = showInstalled ? installed : picture.Build(256, out used);
                SplashImage.Source = AwardBitmap.Describe(shown) == null ? null : LoadPicture(AwardBitmap.ToBmp(shown));

                var item = SplashLogo.Item(setup, info);
                bool hidden = item != null && !item.IsExtension && (item.Page == 0 || (item.Flags & 8) != 0);
                string setupText = item == null ? null : hidden ? "'" + SplashLogo.Label + "' is hidden in Setup." : "'" + SplashLogo.Label + "' in Setup switches it.";
                if (module == null)
                {
                    SplashCard.Status = PatchStatus.Available;
                    SplashCard.State = "No splash screen in this BIOS. " + (setupText ?? "Setup gets an item to switch it.");
                    return;
                }
                SplashCard.Status = PatchStatus.Applied;
                SplashCard.State = string.Format("In this BIOS: {0}, {1} packed. {2}", AwardBitmap.Describe(installed) ?? module.Name, Kb(module.StoredLength),
                    setupText ?? (info.Pin ? "There is no Setup item for it. This BIOS only shows it if a pin of the board says so." : "It is always shown: there is no Setup item for it."));
                if (!info.Native && !info.HasGate) SplashItemButton.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                SplashCard.State = "Splash screen: " + ex.Message;
            }
        }

        private static BitmapSource LoadPicture(byte[] file)
        {
            using (var stream = new MemoryStream(file))
            {
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return frame;
            }
        }

        private void SplashChooseButton_Click(object sender, RoutedEventArgs e)
        {
            string path = ChooseFile("Picture for the splash screen", "Pictures (*.bmp;*.png;*.jpg;*.jpeg;*.gif)|*.bmp;*.png;*.jpg;*.jpeg;*.gif|" + AnyFilter, null);
            if (path == null) return;
            try
            {
                byte[] file = File.ReadAllBytes(path);
                chosenSplash = BusyWindow.Run(SplashTitle, "Reading the picture...", () => ReadPicture(Path.GetFileName(path), file));
            }
            catch (Exception ex) when (ex is NotSupportedException || ex is FileFormatException)
            {
                ShowError(SplashTitle, new InvalidOperationException("This file is not a picture Windows can read. Use a BMP, PNG or JPG.", ex));
                return;
            }
            catch (Exception ex)
            {
                ShowError(SplashTitle, ex);
                return;
            }
            RefreshSplash(bios as AwardBios);
        }

        private static SplashPicture ReadPicture(string name, byte[] file)
        {
            // Pbgra32: transparent parts end up on black
            var picture = new FormatConvertedBitmap(LoadPicture(file), PixelFormats.Pbgra32, null, 0);
            var pixels = new int[picture.PixelWidth * picture.PixelHeight];
            picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
            return SplashPicture.FromFile(name, file, picture.PixelWidth, picture.PixelHeight, pixels);
        }

        private void SplashApplyButton_Click(object sender, RoutedEventArgs e) { ApplySplash(chosenSplash ?? GenericSplash()); }

        private void SplashItemButton_Click(object sender, RoutedEventArgs e) { ApplySplash(null); }

        /// <summary>Puts the picture into the BIOS (null = keep the one that is there), and the Setup item where the BIOS has no switch of its own.</summary>
        private void ApplySplash(SplashPicture picture)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return;
            var info = SplashLogo.Detect(SafeData(award.SystemModule));
            if (!info.Supported) return;
            string nl = Environment.NewLine;
            bool adding = SplashModule(award) == null, item = !info.Native && !info.HasGate, relocate = false;
            if (adding || picture == null)
            {
                string text = picture == null ? "" : "POST shows '" + picture.Name + "' instead of its text. TAB switches to the text and DEL opens Setup.";
                if (item)
                {
                    var st = TweaksMenu.Detect(SafeData(award.SystemModule), SafeData(LanguageModule(award)));
                    relocate = st.Unsupported == null && !st.Relocated && !st.BlanksOnly;
                    text += (text == "" ? "" : nl + nl) + "Adds '" + SplashLogo.Label + "' to Setup, set to Enabled." +
                        (!relocate ? "" : nl + nl + "This BIOS has no room for new Setup items yet. " + (st.ExtraRange ? ExtraRangeNotice(st) :
                            string.Format("Make room copies the main menu item range (F000:{0:X4}-{1:X4}) to the free area at F000:{2:X4} and moves the references to it. " +
                                          "Before flashing, boot the current BIOS to DOS and check that 'debug' > '{3}' shows only zeros: that area must be unused at run time.",
                                          st.RangeStart, st.RangeEnd, st.FreeStart, st.DebugCommand)));
                }
                if (!Dialogs.Confirm(this, SplashTitle, text + nl + nl + "So far this only ran in an emulator, with the BIOS's own code. Keep a way to reflash the chip at hand.",
                        relocate ? "Make room and add" : "Add", "Cancel")) return;
            }

            Action undo = award.SaveEditState();
            try
            {
                string page = null, failed = null;
                if (item && (adding || picture == null))
                {
                    // With a Setup extension installed, items can only be added while it is taken off
                    AroundExtension(() =>
                    {
                        try { page = Patch(SplashTitle, () => AddSplashItem(award, relocate)); }
                        catch (InvalidOperationException ex) { failed = ex.Message; }
                        return page != null;
                    });
                    if (bios != award) return;      // the extension could not be put back: the image was opened again, with a message
                    if (page == null) undo();
                    if (failed != null && picture == null) throw new InvalidOperationException(failed);
                    if (failed != null && !Dialogs.Confirm(this, SplashTitle, "The Setup item can't be added: " + failed + nl + nl +
                            "Add the picture without it? " + (info.Pin ? "This BIOS then only shows it if a pin of the board says so." : "It is then always shown.") + " TAB still switches to the POST text.", "Add picture only", "Cancel"))
                    {
                        RefreshAll();
                        return;
                    }
                }
                if (picture != null)
                {
                    int used = 0, first = 0;
                    var module = Patch(SplashTitle, () => PutSplash(award, picture, out first, out used));
                    if (!FitMultiplier(award, module, ref undo, "splash screen")) { RefreshAll(); return; }
                    Log(string.Format("Splash screen: '{0}', {1} colors{2}, {3} packed", picture.Name, used,
                        used < first ? " (reduced from " + first + " to fit)" : "", Kb(module.StoredLength)));
                    if (used < first)
                        Dialogs.Info(this, SplashTitle, string.Format("The picture now has {0} colors instead of {1}, so that it fits into the image.", used, first));
                    chosenSplash = null;
                }
                if (page != null)
                {
                    Log(string.Format("Setup item '{0}' added on {1}", SplashLogo.Label, page));
                    Dialogs.Show(this, "Added '" + SplashLogo.Label + "' to " + page + ", set to Enabled. You can move it to another page in the Setup editor.", SplashTitle);
                }
            }
            catch (Exception ex)
            {
                undo();
                ShowError(SplashTitle, ex);
            }
            RefreshAll();
        }

        private string AddSplashItem(AwardBios award, bool relocate)
        {
            AwardModule sysModule, langModule;
            byte[] ext;
            if (!SetupModules(out sysModule, out langModule, out ext)) throw new InvalidOperationException("The Setup items of this BIOS could not be read.");
            byte[] sys = sysModule.GetData(), lang = langModule.GetData(), oldExt = ext == null ? null : (byte[])ext.Clone();
            string page = SplashLogo.AddItem(sys, ref lang, ext, setup, pendingExtension == null ? null : pendingExtension.Settings, relocate);
            var rom = ReadTableRom();
            if (rom != null) SyncSetup(rom, sys, ref lang);
            bios.ReplaceModule(langModule, lang, null);
            if (oldExt != null && !ext.SequenceEqual(oldExt)) bios.ReplaceModule(award.Modules.First(m => m.TypeId == 0x407F), ext, null);
            bios.ReplaceModule(sysModule, sys, null);
            return page;
        }

        /// <summary>Puts the picture in, with fewer colors if it doesn't fit otherwise. first = its colors before that, used = now.</summary>
        private static AwardModule PutSplash(AwardBios award, SplashPicture picture, out int first, out int used)
        {
            byte[] data = picture.Build(SplashPicture.ColorSteps[0], out first);
            used = first;
            var module = SplashModule(award);
            if (module == null) module = award.AddModule(SplashLogo.ModuleName, SplashLogo.ModuleId, data);
            else award.ReplaceModule(module, data, SplashLogo.ModuleName);
            foreach (int colors in SplashPicture.ColorSteps.Skip(1))
            {
                if (award.FreeSpace >= 0 || picture.IsGeneric) break;
                if (colors >= used) continue;
                award.ReplaceModule(module, picture.Build(colors, out used), null);
            }
            return module;
        }

        private void SplashRemoveButton_Click(object sender, RoutedEventArgs e)
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null) return;
            var info = SplashLogo.Detect(SafeData(award.SystemModule));
            var item = info.HasGate ? SplashLogo.Item(setup, info) : null;
            if (item != null && item.IsExtension)
            {
                Dialogs.Show(this, "'" + SplashLogo.Label + "' is on the Setup extension page (" + item.ExtensionPath + "). Remove it there first.", SplashTitle);
                return;
            }
            if (item != null)
            {
                // The Setup editor's own checks and question. SyncSplashItem then takes the switch out
                AroundExtension(() => RemoveSetupItem(item.Offset, this));
                award = (AwardBios)bios;
                if (SplashLogo.Detect(SafeData(award.SystemModule)).HasGate) return;
            }
            else if (!Confirm("Remove the splash screen? POST shows its text again.", "Remove splash screen")) return;

            var undo = award.SaveEditState();
            try
            {
                byte[] sys = award.SystemModule.GetData();
                if (SplashLogo.Detect(sys).HasGate)
                {
                    SplashLogo.RemoveGate(sys);
                    award.ReplaceModule(award.SystemModule, sys, null);
                }
                var module = SplashModule(award);
                if (module != null) award.RemoveModule(module);
                Log("Splash screen removed");
            }
            catch (Exception ex)
            {
                undo();
                ShowError(SplashTitle, ex);
            }
            RefreshAll();
        }

        /// <summary>
        /// After an edit of the Setup items: the switch follows its item to another CMOS bit. When the item is gone, the switch goes too and the picture is
        /// always shown. Only touches a changed image that has the tool's switch.
        /// </summary>
        private void SyncSplashItem()
        {
            var award = bios as AwardBios;
            if (award == null || award.SystemModule == null || !award.IsModified) return;
            var info = SplashLogo.Detect(SafeData(award.SystemModule));
            if (!info.HasGate) return;
            var undo = award.SaveEditState();
            try
            {
                byte[] sys = award.SystemModule.GetData();
                var item = SplashLogo.Item(AwardSetup.ParseCmos(sys, SafeData(LanguageModule(award)), TweaksMenu.PageModuleOf(award)), info);
                if (item == null && (liftedExtension ||     // it may be on the extension, which comes back after the edit
                    (pendingExtension != null && pendingExtension.Settings.Any(x => !x.IsLabelLine && x.Item.Name.Trim() == SplashLogo.Label)))) return;
                if (item != null && item.CmosIndex == info.Index && item.CmosMask == info.Mask) return;
                if (item != null) SplashLogo.SetGate(sys, item.CmosIndex, item.CmosMask);
                else SplashLogo.RemoveGate(sys);
                award.ReplaceModule(award.SystemModule, sys, null);
                Log(item != null ? string.Format("Splash screen: now switched by CMOS {0:X2}h/{1:X2}h", item.CmosIndex, item.CmosMask)
                    : SplashModule(award) == null ? "Splash screen: the switch was taken out with its Setup item" : "Splash screen: no Setup item for it any more, so Setup can't switch it off");
            }
            catch (Exception ex)
            {
                undo();
                ShowError(SplashTitle, ex);
            }
        }
    }
}
