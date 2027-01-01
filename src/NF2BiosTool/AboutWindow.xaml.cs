using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;

namespace NF2BiosTool
{
    /// <summary>Version, links, credits and license of the app. Opened from the left rail.</summary>
    public partial class AboutWindow : Window
    {
        /// <summary>The app's version as set in the project file, for example "1.0.5".</summary>
        public static string AppVersion
        {
            get { return typeof(AboutWindow).Assembly.GetName().Version.ToString(3); }
        }

        public AboutWindow()
        {
            InitializeComponent();
            ThemedWindow.Prepare(this);
            // the largest picture in the icon file; an Image with the .ico as its Source shows the 16 px one
            var icon = App.AppIcon as BitmapFrame;
            if (icon != null) Logo.Source = icon.Decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            VersionText.Text = "Version " + AppVersion;
        }

        private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            e.Handled = true;
            try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { Dialogs.Error(this, "Open link failed", ex.Message, ex.ToString()); }
        }
    }
}
