using System;
using System.Text;
using System.Text.RegularExpressions;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// NVIDIA nForce2 memory init code (BPL).
    ///
    /// Version strings:
    ///   NVDAMC 3.xx:  "NVDAMC/09/08/2003/v3.19"
    ///   NVMM 4.xx:    "NVMM" 00 00 00 00 "4.35" 00 00 00 00 "07/02/04"
    ///
    /// .bpl files are 19 KB (4C00h), the BPL area of a 512 KB Award image. BPLs taken from AMI images
    /// start with a far jump to their own code (EA xx xx 00 F0) and end with
    /// FF AA AA BA 00 00 FF FF FF FF, with one 00 in NVMM 4.08.
    /// </summary>
    public static class Bpl
    {
        public const int AwardAreaSize = 0x4C00;

        private static readonly Regex VersionRx = new Regex(
            @"NVDAMC/\d\d/\d\d/\d{4}/v\d+\.\d+|NVMM\x00{0,8}(\d+\.\d+)\x00{0,8}(\d\d/\d\d/\d\d)|NVMM/\d+\.\d+/\d\d/\d\d/\d\d",
            RegexOptions.Compiled);

        public static readonly byte[] EndMarker = { 0xFF, 0xAA, 0xAA, 0xBA, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF };
        private static readonly byte[] ShortMarker = { 0xFF, 0xAA, 0xAA, 0xBA, 0x00, 0xFF, 0xFF, 0xFF, 0xFF };

        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static string FindVersion(byte[] d)
        {
            return FindVersion(d, 0, d.Length);
        }

        public static string FindVersion(byte[] d, int offset, int length)
        {
            int pos;
            return FindVersion(d, offset, length, out pos);
        }

        public static string FindVersion(byte[] d, int offset, int length, out int position)
        {
            // Latin1 keeps a 1:1 byte to char mapping so match indexes are file offsets
            string s = Latin1.GetString(d, offset, length);
            var m = VersionRx.Match(s);
            position = m.Success ? offset + m.Index : -1;
            if (!m.Success) return null;

            if (m.Groups[1].Success) return string.Format("NVMM {0} ({1})", m.Groups[1].Value, m.Groups[2].Value);
            return m.Value;
        }

        /// <summary>
        /// The F000 offset an Award BPL is linked for, from its first stackless call near the start:
        /// "mov si,target; shl esi,16; mov si,return; ror esi,16; jmp target": return is the address right after the jmp.
        /// 0 for 512 KB images (70000h = F000:0000), 3000h for 8RDA4729. -1 when the pattern is not there (e.g. AMI BPLs).
        /// </summary>
        public static int LinkBase(byte[] d, int offset, int length)
        {
            int end = Math.Min(d.Length - 10, offset + Math.Min(length, 0x80));
            for (int i = offset; i < end; i++)
            {
                if (d[i] == 0x66 && d[i + 1] == 0xC1 && d[i + 2] == 0xE6 && d[i + 3] == 0x10 && d[i + 4] == 0xBE &&
                    d[i + 7] == 0x66 && d[i + 8] == 0xC1 && d[i + 9] == 0xCE && d[i + 10] == 0x10 && i + 11 < d.Length && d[i + 11] == 0xE9)
                {
                    int ret = d[i + 5] | (d[i + 6] << 8);
                    int at = i + 14 - offset;   // the instruction after the jmp
                    int b = ret - at;
                    return b >= 0 && (b & 0xFF) == 0 ? b : -1;
                }
            }
            return -1;
        }

        /// <summary>Short form such as "3.19" or "4.35".</summary>
        public static string ShortVersion(string full)
        {
            if (full == null) return null;
            var m = Regex.Match(full, @"NVDAMC/.*?/v(\d+\.\d+)");
            if (m.Success) return m.Groups[1].Value;
            m = Regex.Match(full, @"NVMM[ /](\d+\.\d+)");
            return m.Success ? m.Groups[1].Value : full;
        }

        /// <summary>
        /// Checks for the AMI style entry, a far jump to F000:(start + delta).
        /// segmentOffset is the offset of <paramref name="start"/> inside segment F000.
        /// </summary>
        public static bool TryGetFarJumpEntry(byte[] d, int start, int segmentOffset, out int delta)
        {
            delta = 0;
            if (start < 0 || start + 5 > d.Length) return false;
            if (d[start] != 0xEA || d[start + 3] != 0x00 || d[start + 4] != 0xF0) return false;

            int target = d[start + 1] | d[start + 2] << 8;
            delta = target - segmentOffset;
            return delta >= 5 && delta <= 0x40;
        }

        /// <summary>End of the end marker, or -1. Its four FFh start at an even address, so only one 00h comes before them when it starts at an odd one.</summary>
        public static int FindEndMarker(byte[] d, int from, int to)
        {
            to = Math.Min(to, d.Length);
            for (int i = Math.Max(0, from); i <= to - ShortMarker.Length; i++)
                foreach (var marker in new[] { EndMarker, ShortMarker })
                {
                    int j = 0;
                    while (j < marker.Length && i + j < to && d[i + j] == marker[j]) j++;
                    if (j == marker.Length) return i + marker.Length;
                }
            return -1;
        }

        /// <summary>Estimate the Award payload extent for the completeness warning only.</summary>
        public static int CodeLength(byte[] bpl, int areaSize = AwardAreaSize)
        {
            int n = Math.Min(bpl.Length, areaSize);
            if (n == areaSize && n >= 2 && bpl[n - 2] == 0xAA && bpl[n - 1] == 0x55) n -= 2;
            while (n > 0 && (bpl[n - 1] == 0 || bpl[n - 1] == 0xFF)) n--;
            return n;
        }
    }
}
