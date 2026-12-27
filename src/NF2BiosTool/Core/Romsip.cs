using System;
using System.Collections.Generic;
using System.IO;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// nForce2 ROMSIP tables. Each table is 256 bytes and starts with 65 D0 16 2B.
    /// The set used by the BIOS (6 tables on most boards, 10 on DFI) is stored inside the
    /// compressed system BIOS module; the MCP boot strap tables are stored raw in the image.
    /// </summary>
    public static class Romsip
    {
        public const int TableSize = 0x100;
        private static readonly byte[] Signature = { 0x65, 0xD0, 0x16, 0x2B };

        public static bool IsTableAt(byte[] d, int o)
        {
            if (d == null || o < 0 || o > d.Length - TableSize) return false;
            for (int i = 0; i < Signature.Length; i++)
            {
                if (d[o + i] != Signature[i]) return false;
            }
            return true;
        }

        /// <summary>Finds the longest run of consecutive tables (256 byte stride). Returns the start offset or -1.</summary>
        public static int FindTableRun(byte[] d, out int count)
        {
            return FindTableRun(d, 0, d.Length, out count);
        }

        public static int FindTableRun(byte[] d, int from, int to, out int count)
        {
            int bestStart = -1;
            count = 0;

            for (int i = from; i + TableSize <= to; i++)
            {
                if (!IsTableAt(d, i)) continue;
                if (IsTableAt(d, i - TableSize) && i - TableSize >= from) continue; // not the first of a run

                int n = 0;
                while (i + (n + 1) * TableSize <= to && IsTableAt(d, i + n * TableSize)) n++;

                if (n > count)
                {
                    count = n;
                    bestStart = i;
                }
            }

            return bestStart;
        }

        /// <summary>
        /// The tables of the oldest nForce2 BIOSes (NF7 1.x, NF7 d10, A7N8X 1002-1003, 8RDA+ 2C10-3129): bytes 80h-FFh only, back to back
        /// without a signature. The code that copies one over the raw table names them:
        ///   mov si,table (one per table) ... add di,70h / mov ecx,80h / rep movsb
        /// Returns the first table's offset in the E000 half, or -1.
        /// </summary>
        public static int FindHalfTables(byte[] sys, out int count)
        {
            byte[] copy = { 0x83, 0xC7, 0x70, 0x66, 0xB9, HalfSize, 0x00, 0x00, 0x00, 0xF3, 0xA4 };
            count = 0;
            int found = -1;
            for (int i = 0x40; sys != null && i + copy.Length <= Math.Min(sys.Length, 0x10000); i++)
            {
                int k = 0;
                while (k < copy.Length && sys[i + k] == copy[k]) k++;
                if (k < copy.Length) continue;
                if (found >= 0) { count = 0; return -1; }
                var tables = new SortedSet<int>();
                for (int p = i - 0x30; p + 3 <= i; p++)
                    if (sys[p] == 0xBE) tables.Add(sys[p + 1] | sys[p + 2] << 8);
                // Every reference must be one of an unbroken row of 4 or 6 tables behind the code
                int first = tables.Count > 0 ? tables.Min : 0;
                if (tables.Count != 4 && tables.Count != 6 || first < i || tables.Max + HalfSize > 0x10000 ||
                    tables.Max != first + (tables.Count - 1) * HalfSize) return -1;
                foreach (int t in tables)
                {
                    if ((t - first) % HalfSize != 0) return -1;
                    // the CPU's start bit is always 1, the last SIP byte uses two bits
                    for (int row = t; row < t + HalfSize; row += 8)
                        if ((sys[row] & 1) == 0 || sys[row + 4] > 3) return -1;
                }
                found = first;
                count = tables.Count;
            }
            return found;
        }

        public const int HalfSize = 0x80;

        public static byte[][] Split(byte[] data)
        {
            if (data.Length == 0 || data.Length % TableSize != 0)
                throw new InvalidDataException(string.Format("ROMSIP file size {0} is not a multiple of 256 bytes", data.Length));

            int n = data.Length / TableSize;
            var tables = new byte[n][];
            for (int i = 0; i < n; i++)
            {
                tables[i] = new byte[TableSize];
                Buffer.BlockCopy(data, i * TableSize, tables[i], 0, TableSize);
            }
            return tables;
        }

        public static byte[] Join(IList<byte[]> tables)
        {
            byte[] r = new byte[tables.Count * TableSize];
            for (int i = 0; i < tables.Count; i++) Buffer.BlockCopy(tables[i], 0, r, i * TableSize, TableSize);
            return r;
        }

        public static List<string> Validate(byte[][] tables)
        {
            var problems = new List<string>();
            if (tables == null || tables.Length == 0)
            {
                problems.Add("No ROMSIP tables supplied.");
                return problems;
            }
            for (int i = 0; i < tables.Length; i++)
            {
                if (tables[i] == null || tables[i].Length != TableSize)
                    problems.Add(string.Format("Table {0} must contain exactly 256 bytes.", i + 1));
                else if (!IsTableAt(tables[i], 0))
                    problems.Add(string.Format("Table {0} does not start with 65 D0 16 2B", i + 1));
            }
            return problems;
        }

        // Conventional low FID mapping. High multiplier aliases vary by CPU.
        public static string Multiplier(int offset)
        {
            if (offset < 0x80 || offset >= TableSize) throw new ArgumentOutOfRangeException(nameof(offset));
            int fid = (offset - 0x80) / 8;
            return (fid < 4 ? 11 + fid / 2 : 3 + fid / 2) + (fid % 2 == 0 ? "x" : ".5x");
        }

        public static string DescribeByte(int offset, byte value)
        {
            if (offset < 4) return "Table signature (read-only)";
            if (offset >= 12 && offset <= 15)
            {
                string code = FsbName(value);
                return "FSB code " + code + (code.EndsWith("h") ? " (unknown)" : " MHz");
            }
            if (offset < 128) return "Shared table data";
            return string.Format("FID {0:X}h, nominal {1}, timing byte {2}/8", (offset - 128) / 8,
                Multiplier(offset), offset % 8 + 1);
        }

        // Validate every destination before making the first change.
        public static int CopyTo(byte[][] tables, int source, string destinations, int? entryByte = null)
        {
            var problems = Validate(tables);
            if (problems.Count != 0) throw new ArgumentException(problems[0]);
            if (source < 0 || source >= tables.Length) throw new ArgumentOutOfRangeException(nameof(source));
            if (entryByte.HasValue && (entryByte < 128 || entryByte >= TableSize))
                throw new ArgumentException("Select a timing byte from 80h through FFh.");
            var targets = new HashSet<int>();
            string text = (destinations ?? "").Trim();
            if (text.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                for (int k = 0; k < tables.Length; k++) if (k != source) targets.Add(k);
            }
            else foreach (string part in text.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int n;
                if (!int.TryParse(part, out n) || n < 1 || n > tables.Length)
                    throw new ArgumentException("Invalid target table '" + part + "'. No changes made.");
                if (n - 1 != source) targets.Add(n - 1);
            }
            if (targets.Count == 0) throw new ArgumentException("Select at least one other table.");
            int start = entryByte.HasValue ? entryByte.Value & ~7 : 4;
            int end = entryByte.HasValue ? start + 8 : TableSize;
            int changed = 0;
            foreach (int k in targets)
                for (int i = start; i < end; i++)
                {
                    if ((i >= 12 && i <= 15) || tables[k][i] == tables[source][i]) continue;
                    tables[k][i] = tables[source][i];
                    changed++;
                }
            return changed;
        }

        /// <summary>FSB codes on the first line (bytes 0Ch-0Fh): 0Ch = 100, 10h = 133, 14h = 166, 18h = 200 MHz.</summary>
        public static string DescribeFsbCodes(byte[] table)
        {
            var parts = new List<string>();
            for (int i = 0x0C; i <= 0x0F; i++) parts.Add(FsbName(table[i]));
            return string.Join(" ", parts);
        }

        private static string FsbName(byte b)
        {
            switch (b)
            {
                case 0x0C: return "100";
                case 0x10: return "133";
                case 0x14: return "166";
                case 0x18: return "200";
                default: return b.ToString("X2") + "h";
            }
        }

        // Match the same run AwardBios.ParseRomsip will select after replacement.
        internal static bool MatchesSystemModule(byte[][] current, byte[] replacement)
        {
            int count, first = 0;
            int start = FindTableRun(replacement, out count);
            if (start < 0)
            {
                start = FindHalfTables(replacement, out count);
                first = HalfSize;
            }
            if (count != current.Length) return false;
            for (int t = 0; t < count; t++)
                for (int i = first; i < TableSize; i++)
                    if (current[t][i] != replacement[start + t * (TableSize - first) + i - first]) return false;
            return true;
        }

        public static int CountDifferences(byte[][] a, byte[][] b)
        {
            int n = 0;
            for (int t = 0; t < Math.Min(a.Length, b.Length); t++)
            {
                for (int i = 0; i < TableSize; i++)
                {
                    if (a[t][i] != b[t][i]) n++;
                }
            }
            return n;
        }
    }
}
