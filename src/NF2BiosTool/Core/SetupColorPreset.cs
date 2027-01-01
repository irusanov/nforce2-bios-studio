using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>A file with the eight Award Setup colors, by role and color name, and the shades of the 16 colors when they aren't the standard ones,
    /// so it can move between images and be edited by hand. Version 1 has no shades and only the first eight colors as background.</summary>
    internal static class SetupColorPreset
    {
        public const string Extension = ".nf2colors";
        public const string FileFilter = "Setup color presets (*.nf2colors)|*.nf2colors|All files (*.*)|*.*";

        /// <summary>The 16 VGA text colors. Without the patch of SetupPalette only the first eight can be a background.</summary>
        public static readonly string[] Names = { "Black", "Blue", "Green", "Cyan", "Red", "Magenta", "Brown", "Light gray",
            "Dark gray", "Light blue", "Light green", "Light cyan", "Light red", "Light magenta", "Yellow", "White" };

        /// <summary>The roles in the order of the BIOS's color table.</summary>
        public static readonly string[] Roles = { "Normal", "Highlight", "Selection", "Warning", "Menu bar", "Help", "Read-only", "Active tab" };

        /// <summary>shades: as in SetupPalette, null for the standard ones.</summary>
        public static void Save(string path, byte[] colors, byte[] shades = null)
        {
            if (colors.Length != Roles.Length) throw new ArgumentException("Eight Setup colors expected.");
            bool own = !SetupPalette.IsStandard(shades);
            new XDocument(new XElement("SetupColors", new XAttribute("version", own || colors.Any(c => c >= 0x80) ? 2 : 1),
                own ? Names.Select((name, i) => new XElement("Shade", new XAttribute("name", name),
                    new XAttribute("rgb", "#" + SetupPalette.ToRgb(shades, i).ToString("X6")))) : null,
                Roles.Select((role, i) => new XElement("Color", new XAttribute("role", role),
                    new XAttribute("text", Names[colors[i] & 15]), new XAttribute("background", Names[colors[i] >> 4]))))).Save(path);
        }

        /// <summary>Reads a preset. Throws InvalidDataException with a readable message when the file is not a complete one.</summary>
        public static byte[] Load(string path, out byte[] shades)
        {
            XElement root;
            try { root = XElement.Load(path); }
            catch (XmlException) { throw new InvalidDataException("This file is not a Setup color preset."); }
            if (root.Name != "SetupColors") throw new InvalidDataException("This file is not a Setup color preset.");
            string version = (string)root.Attribute("version");
            if (version != "1" && version != "2") throw new InvalidDataException("This preset was made by a newer version of the program.");
            shades = SetupPalette.Standard;
            var named = new HashSet<int>();
            foreach (var shade in root.Elements("Shade"))
            {
                int i = Index(shade, "name", "Shade", 16);
                string rgb = (string)shade.Attribute("rgb") ?? "";
                if (!Regex.IsMatch(rgb, "^#[0-9A-Fa-f]{6}$")) throw new InvalidDataException(string.Format("{0}: \"{1}\" is not a shade like #1F6F8B.", Names[i], rgb));
                if (!named.Add(i)) throw new InvalidDataException("The preset has more than one shade for \"" + Names[i] + "\".");
                SetupPalette.SetRgb(shades, i, Convert.ToInt32(rgb.Substring(1), 16));
            }
            return Roles.Select(role =>
            {
                var found = root.Elements("Color").Where(e => Same((string)e.Attribute("role"), role)).ToList();
                if (found.Count != 1) throw new InvalidDataException("The preset must have one color entry for \"" + role + "\".");
                return (byte)(Index(found[0], "text", role, 16) | Index(found[0], "background", role, version == "1" ? 8 : 16) << 4);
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
