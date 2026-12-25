using System;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The Setup extension's renderer (Tests/AwardControls.asm), assembled ahead of time in a classic and a tabbed
    /// variant (ExtensionRenderer.g.cs, regenerate with Tests/GenerateRenderer.py after editing the source). Colours are
    /// read at run time from segment:offset + role (0 normal, 1 highlight, 2 selected, 4 menu, 5 help, 6 show-only,
    /// 7 active tab; value colour = role 0 or 1).
    /// </summary>
    internal static partial class ExtensionRenderer
    {
        /// <summary>The renderer for one page: palette at segment:offset (BIOS F000 table, or a copy in the page data).
        /// flashRead = the BIOS's flash read routine in F000, for values shown from the ROMSIP table (0 when none are).</summary>
        internal static byte[] Build(bool tabbed, int segment, int offset, int valueRole, int flashRead)
        {
            if (valueRole != 0 && valueRole != 1) throw new ArgumentException("Value colour role must be 0 or 1.");
            var code = (byte[])(tabbed ? TabbedCode : ClassicCode).Clone();
            int[] at = tabbed ? TabbedColorAt : ClassicColorAt;
            byte[] index = tabbed ? TabbedColorIndex : ClassicColorIndex;
            Put(code, tabbed ? TabbedSegmentAt : ClassicSegmentAt, segment);
            for (int i = 0; i < at.Length; i++) Put(code, at[i], offset + (index[i] == 8 ? valueRole : index[i]));
            Put(code, tabbed ? TabbedFlashReadAt : ClassicFlashReadAt, flashRead);
            return code;
        }

        private static void Put(byte[] b, int at, int v)
        {
            b[at] = (byte)v;
            b[at + 1] = (byte)(v >> 8);
        }
    }
}
