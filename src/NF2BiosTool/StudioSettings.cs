using System;
using System.IO;
using System.Xml.Linq;

namespace NF2BiosTool
{
    internal sealed class StudioSettings
    {
        private readonly string path;
        public StudioSettings(string directory = null)
        {
            path = Path.Combine(directory ?? AppDomain.CurrentDomain.BaseDirectory, "settings.xml");
        }

        public bool AutoUpdateDates { get; private set; }

        /// <summary>"Light" (default) or "Dark".</summary>
        public string Theme { get; private set; }

        public void Load()
        {
            if (!File.Exists(path)) return;
            var root = XElement.Load(path);
            if (root.Name != "Settings") throw new InvalidDataException("Unexpected settings.xml format.");
            AutoUpdateDates = (bool?)root.Element("AutoUpdateDates") ?? false;
            Theme = (string)root.Element("Theme");
        }

        public void SetAutoUpdateDates(bool enabled)
        {
            if (enabled == AutoUpdateDates) return;
            Save("AutoUpdateDates", enabled);
            AutoUpdateDates = enabled;
        }

        public void SetTheme(string theme)
        {
            if (theme == Theme) return;
            Save("Theme", theme);
            Theme = theme;
        }

        private void Save(string name, object value)
        {
            var root = File.Exists(path) ? XElement.Load(path) : new XElement("Settings");
            if (root.Name != "Settings") throw new InvalidDataException("Unexpected settings.xml format.");
            root.SetElementValue(name, value);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                root.Save(temp);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
