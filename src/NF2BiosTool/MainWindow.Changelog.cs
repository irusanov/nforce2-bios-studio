using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    // "Write changelog..." on the Overview page: compares the open image, as it is now, with the original or an earlier release.
    public partial class MainWindow
    {
        private const string ChangelogTitle = "Write changelog";

        private void ChangelogButton_Click(object sender, RoutedEventArgs e)
        {
            if (bios == null) return;
            try { WriteChangelog(); }
            catch (Exception ex) { ShowError(ChangelogTitle, ex); }
        }

        private void WriteChangelog()
        {
            var edited = bios;
            string original = Changelog.OriginalName(edited);
            string path = ChooseFile("Compare with the original BIOS" + (original != null ? " (" + original + ")" : "") + " or your previous release", BiosFilter, null);
            if (path == null) return;

            byte[] data = null;
            var other = BusyWindow.Run(ChangelogTitle, "Reading " + Path.GetFileName(path) + "...", () => BiosImage.Load(data = File.ReadAllBytes(path)));
            string problem = Changelog.Problem(other, edited);
            if (problem != null) { Dialogs.Warning(this, ChangelogTitle, "These two files can't be compared. " + problem); return; }
            if (Changelog.OtherBoard(other, edited) && !Dialogs.Confirm(this, ChangelogTitle,
                Path.GetFileName(path) + " seems to be for another board. The changelog would list every difference between the two boards. Compare anyway?", "Compare")) return;

            string name = Path.GetFileName(biosPath);
            var log = BusyWindow.Run(ChangelogTitle, "Comparing the two images...", () => Changelog.Compare(other, edited, Path.GetFileName(path), name));

            // Edits the image doesn't have yet can't be in the list.
            var left = new List<string>();
            if (romsipEditor?.HasPendingEdits == true) left.Add("ROMSIP edits");
            if (pendingExtension != null) left.Add("Setup extension changes");
            string note = left.Count == 0 ? "" : "\n\nThe " + string.Join(" and ", left) + " you have not applied yet are left out.";
            if (log.Empty)
            {
                bool same = !edited.IsModified && data.SequenceEqual(edited.OriginalImage);
                Dialogs.Info(this, ChangelogTitle, (same ? "The two files are the same."
                    : "No differences were found in Setup, the patches or the modules. The files are not identical, but the rest is something the changelog can't describe.") + note);
                return;
            }

            var save = new SaveFileDialog
            {
                Title = "Save changelog", Filter = "Text files (*.txt)|*.txt|Markdown, for GitHub and forums (*.md)|*.md", DefaultExt = ".txt",
                FileName = Path.GetFileNameWithoutExtension(name) + " changelog.txt", InitialDirectory = Path.GetDirectoryName(biosPath), OverwritePrompt = true,
            };
            if (save.ShowDialog(this) != true) return;
            path = save.FileName;
            bool markdown = save.FilterIndex == 2 || string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(path, markdown ? log.Markdown() : log.PlainText(), new UTF8Encoding(!markdown));
            Log("Changelog written to " + path);
            if (Dialogs.Confirm(this, ChangelogTitle, "Saved as " + Path.GetFileName(path) + ". Read it before you share it: code changes the app doesn't know are not listed." + note, "Open", "Close"))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
    }
}
