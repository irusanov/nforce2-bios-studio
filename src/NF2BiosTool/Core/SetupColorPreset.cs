using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>A file with the eight Award Setup colors, by role and color name, so it can move between images and be edited by hand.</summary>
    internal static class SetupColorPreset
    {
        public const string Extension = ".nf2colors";
        public const string FileFilter = "Setup color presets (*.nf2colors)|*.nf2colors|All files (*.*)|*.*";

        /// <summary>The 16 VGA text colors. Only the first eight can be a background.</summary>
        public static readonly string[] Names = { "Black", "Blue", "Green", "Cyan", "Red", "Magenta", "Brown", "Light gray",
            "Dark gray", "Light blue", "Light green", "Light cyan", "Light red", "Light magenta", "Yellow", "White" };

        /// <summary>The roles in the order of the BIOS's color table.</summary>
        public static readonly string[] Roles = { "Normal", "Highlight", "Selection", "Warning", "Menu bar", "Help", "Read-only", "Active tab" };

        public static void Save(string path, byte[] colors)
        {
            if (colors.Length != Roles.Length) throw new ArgumentException("Eight Setup colors expected.");
            new XDocument(new XElement("SetupColors", new XAttribute("version", 1),
                Roles.Select((role, i) => new XElement("Color", new XAttribute("role", role),
                    new XAttribute("text", Names[colors[i] & 15]), new XAttribute("background", Names[(colors[i] >> 4) & 7]))))).Save(path);
        }

        /// <summary>Reads a preset. Throws InvalidDataException with a readable message when the file is not a complete one.</summary>
        public static byte[] Load(string path)
        {
            XElement root;
            try { root = XElement.Load(path); }
            catch (XmlException) { throw new InvalidDataException("This file is not a Setup color preset."); }
            if (root.Name != "SetupColors") throw new InvalidDataException("This file is not a Setup color preset.");
            if ((string)root.Attribute("version") != "1") throw new InvalidDataException("This preset was made by a newer version of the program.");
            return Roles.Select(role =>
            {
                var found = root.Elements("Color").Where(e => Same((string)e.Attribute("role"), role)).ToList();
                if (found.Count != 1) throw new InvalidDataException("The preset must have one color entry for \"" + role + "\".");
                return (byte)(Index(found[0], "text", role, 16) | Index(found[0], "background", role, 8) << 4);
            }).ToArray();
        }

        private static int Index(XElement color, string attribute, string role, int count)
        {
            string name = (string)color.Attribute(attribute);
            int i = Array.FindIndex(Names, 0, count, n => Same(n, name));
            if (i < 0) throw new InvalidDataException(string.Format("{0}: \"{1}\" is not a valid {2} color.", role, name, attribute));
            return i;
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
