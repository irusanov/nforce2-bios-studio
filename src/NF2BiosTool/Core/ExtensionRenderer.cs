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
        /// flashRead = the BIOS's flash read routine, for values shown from the ROMSIP table (null when there is none).</summary>
        internal static byte[] Build(bool tabbed, int segment, int offset, int valueRole, FlashReader flashRead)
        {
            if (valueRole != 0 && valueRole != 1) throw new ArgumentException("Value colour role must be 0 or 1.");
            var code = (byte[])(tabbed ? TabbedCode : ClassicCode).Clone();
            int[] at = tabbed ? TabbedColorAt : ClassicColorAt;
            byte[] index = tabbed ? TabbedColorIndex : ClassicColorIndex;
            Put(code, tabbed ? TabbedSegmentAt : ClassicSegmentAt, segment);
            for (int i = 0; i < at.Length; i++) Put(code, at[i], offset + (index[i] == 8 ? valueRole : index[i]));
            int read = tabbed ? TabbedFlashReadAt : ClassicFlashReadAt;
            Put(code, read, flashRead == null ? 0 : flashRead.Address);
            if (flashRead != null && !flashRead.Common)
            {
                // "or esi,FFFF0007h" and "mov ecx,16" in flashread, in front of the call
                int source = read - 30, count = read - 20;
                if (BitConverter.ToUInt32(code, source) != 0xFFFF0007 || BitConverter.ToInt32(code, count) != FlashReadSize)
                    throw new InvalidOperationException("The extension's flash read code is not in the expected form.");
                BitConverter.GetBytes(flashRead.Source(0)).CopyTo(code, source);
                Put(code, count, flashRead.Count(FlashReadSize));
            }
            return code;
        }

        /// <summary>
        /// Older versions did not know that Gigabyte's flash read routine counts dwords: an installed page read 64 bytes into 16 on the
        /// stack. Puts the right count into its code; false when there is nothing to repair.
        /// </summary>
        internal static bool RepairRead(byte[] page, FlashReader reader)
        {
            // or esi,source / movzx edi,di / mov ecx,16 / push cs / call flashgate ... push routine
            byte[] old = { 0x66, 0x0F, 0xB7, 0xFF, 0x66, 0xB9, FlashReadSize, 0, 0, 0, 0x0E, 0xE8 };
            bool found = false;
            for (int i = 0; i + 32 <= page.Length; i++)
            {
                if (BitConverter.ToUInt32(page, i) != reader.Source(0) || (page[i + 30] | page[i + 31] << 8) != reader.Address) continue;
                int k = 0;
                while (k < old.Length && page[i + 4 + k] == old[k]) k++;
                if (k < old.Length) continue;
                Put(page, i + 10, reader.Count(FlashReadSize));
                found = true;
            }
            return found;
        }

        /// <summary>The installed renderer (somewhere from start on) draws the selection bar: "sub si,3517", its look at the host page.</summary>
        internal static bool HasBar(byte[] page, int start)
        {
            for (int i = start; i + 4 <= page.Length; i++)
                if (page[i] == 0x81 && page[i + 1] == 0xEE && page[i + 2] == 0xBD && page[i + 3] == 0x0D) return true;
            return false;
        }

        private const int FlashReadSize = 16;

        private static void Put(byte[] b, int at, int v)
        {
            b[at] = (byte)v;
            b[at + 1] = (byte)(v >> 8);
        }
    }
}
