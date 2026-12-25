using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The per-CPU table from which Award nForce2 BIOSes write CLK_CTL (MSR C001001Bh) at POST.
    /// The routine (E000 of the system BIOS; NF7 v27 at 3A95h, table 3AABh) masks CPUID to family/model (stepping 681h is
    /// matched on its own) and walks 14-byte entries: word CPUID, then three dwords:
    ///   +02 PowerNow CPU (CPUID 8000_0007 EDX bit 1 or 2) whose start FID (C0010042h bits 12-8) is 4 or 6 (5x/6x): mobile boot;
    ///   +06 CPU without PowerNow;
    ///   +0A PowerNow CPU with any other start FID.
    /// The table ends with FFFFh. It is identical in all 38 Award nForce2 images checked (Abit NF7/NF7-S2G/AN7, ASUS A7N8X-E,
    /// DFI LanParty, MSI K7N2 Delta2), which is what Restore writes back.
    /// AMD's mobile documents ask for CLK_CTL 6007_9263h before a FID/VID change; the stock table has bit 15 clear in the
    /// PowerNow values (Barton 6A0: 2007_1263h). Experimental: what the bits do on nForce2 is not known.
    /// </summary>
    public static class ClkCtl
    {
        public const int EntrySize = 14;
        public const uint AmdValue = 0x60079263;
        public const uint Bit15 = 0x8000;

        public static readonly string[] ColumnNames = { "PowerNow, boot FID 5x/6x", "No PowerNow", "PowerNow, other boot FID" };

        private static readonly byte[] WritePattern = { 0x2E, 0x8B, 0x45, 0x0A, 0x66, 0xB9, 0x1B, 0x00, 0x01, 0xC0, 0x0F, 0x30 };

        /// <summary>The stock table (CPUID, then the three values), the same in every image checked.</summary>
        public static readonly uint[][] Stock =
        {
            new uint[] { 0x630, 0xFFF49223, 0xFFF0D22F, 0xFFF0D22F },
            new uint[] { 0x640, 0xFFF49223, 0xFFF0D22F, 0xFFF0D22F },
            new uint[] { 0x650, 0x60071263, 0xFFF0D22F, 0xFFF0D22F },
            new uint[] { 0x660, 0x60071263, 0x60031223, 0x60031223 },
            new uint[] { 0x670, 0x60071263, 0x60031223, 0x60031223 },
            new uint[] { 0x680, 0x60071263, 0x60031223, 0x60031223 },
            new uint[] { 0x681, 0x20071263, 0x20031223, 0x60031223 },
            new uint[] { 0x690, 0x60071263, 0x6003D223, 0x600BD223 },
            new uint[] { 0x6A0, 0x20071263, 0x20031223, 0x20031223 },
        };

        public sealed class Entry
        {
            public int Offset;          // in the system module
            public int Cpuid;
            public uint[] Values = new uint[3];
            public uint[] StockValues;  // null when this CPUID is not in the stock table

            public string CpuName
            {
                get
                {
                    switch (Cpuid)
                    {
                        case 0x630: return "Duron (Spitfire)";
                        case 0x640: return "Athlon (Thunderbird)";
                        case 0x660: return "Athlon XP/MP (Palomino)";
                        case 0x670: return "Duron (Morgan)";
                        case 0x680: return "Athlon XP (Thoroughbred)";
                        case 0x681: return "Athlon XP (Thoroughbred B)";
                        case 0x6A0: return "Athlon XP/XP-M (Barton)";
                        default: return "";
                    }
                }
            }
        }

        public sealed class Info
        {
            public int CodeOffset = -1;   // the WRMSR sequence
            public int TableOffset = -1;
            public List<Entry> Entries = new List<Entry>();

            public bool Found { get { return TableOffset >= 0 && Entries.Count > 0; } }
            public bool IsStock { get { return Found && Entries.All(e => e.StockValues != null && e.Values.SequenceEqual(e.StockValues)) && Entries.Count == Stock.Length; } }
            public bool CanRestore { get { return Found && Entries.Count == Stock.Length && Entries.All(e => e.StockValues != null); } }
            public int ChangedValues { get { return Entries.Sum(e => e.StockValues == null ? 0 : Enumerable.Range(0, 3).Count(i => e.Values[i] != e.StockValues[i])); } }

            public override string ToString()
            {
                if (!Found) return "No CLK_CTL (MSR C001001Bh) table found in the system BIOS.";
                var barton = Entries.FirstOrDefault(e => e.Cpuid == 0x6A0);
                string b = barton != null ? string.Format(" Barton: {0:X8}h / {1:X8}h / {2:X8}h.", barton.Values[0], barton.Values[1], barton.Values[2]) : "";
                string state = IsStock ? "stock" : CanRestore ? string.Format("{0} value(s) changed", ChangedValues) : "not the known stock table";
                return string.Format("Table at E000:{0:X4}, {1} CPUs, {2}.{3}", TableOffset, Entries.Count, state, b);
            }
        }

        public static Info Detect(byte[] sys)
        {
            var info = new Info();
            if (sys == null) return info;
            int p = Find(sys, WritePattern, 0, Math.Min(sys.Length, 0x10000));
            if (p < 0) return info;
            info.CodeOffset = p;
            // "and al,0F0h; mov di,table" before the write
            int t = -1;
            for (int i = Math.Max(0, p - 0x80); i < p - 4; i++)
                if (sys[i] == 0x24 && sys[i + 1] == 0xF0 && sys[i + 2] == 0xBF) { t = BitConverter.ToUInt16(sys, i + 3); break; }
            if (t < 0 || t + EntrySize > sys.Length) return info;
            var list = new List<Entry>();
            int o = t;
            while (o + 2 <= sys.Length && BitConverter.ToUInt16(sys, o) != 0xFFFF)
            {
                if (o + EntrySize > sys.Length || list.Count >= 32) return info;
                var e = new Entry { Offset = o, Cpuid = BitConverter.ToUInt16(sys, o) };
                for (int i = 0; i < 3; i++) e.Values[i] = BitConverter.ToUInt32(sys, o + 2 + i * 4);
                var s = Stock.FirstOrDefault(r => r[0] == e.Cpuid);
                if (s != null) e.StockValues = new[] { s[1], s[2], s[3] };
                list.Add(e);
                o += EntrySize;
            }
            // sanity: CPUIDs must look like family 6 signatures
            if (list.Count == 0 || list.Any(e => (e.Cpuid & 0xF00) != 0x600)) return info;
            info.TableOffset = t;
            info.Entries = list;
            return info;
        }

        /// <summary>Writes the values in place; values[i] = the three dwords of entry i (same order as Detect). Returns log lines.</summary>
        public static List<string> Write(byte[] sys, IList<uint[]> values)
        {
            var info = Detect(sys);
            if (!info.Found) throw new InvalidOperationException("No CLK_CTL table found in the system BIOS.");
            if (values == null || values.Count != info.Entries.Count) throw new ArgumentException("Expected " + info.Entries.Count + " entries.");
            var log = new List<string>();
            for (int n = 0; n < info.Entries.Count; n++)
            {
                var e = info.Entries[n];
                for (int i = 0; i < 3; i++)
                {
                    uint v = values[n][i];
                    if (v == e.Values[i]) continue;
                    BitConverter.GetBytes(v).CopyTo(sys, e.Offset + 2 + i * 4);
                    log.Add(string.Format("CPUID {0:X3}h {1}: {2:X8}h -> {3:X8}h (E000:{4:X4})", e.Cpuid, ColumnNames[i], e.Values[i], v, e.Offset + 2 + i * 4));
                }
            }
            return log;
        }

        /// <summary>Writes the stock values back.</summary>
        public static List<string> Restore(byte[] sys)
        {
            var info = Detect(sys);
            if (!info.CanRestore) throw new InvalidOperationException("The table is not the known stock layout, so there is nothing to restore it to.");
            return Write(sys, info.Entries.Select(e => (uint[])e.StockValues.Clone()).ToList());
        }

        /// <summary>Preset: bit 15 set in both PowerNow values of every entry (Barton mobile boot: 2007_1263h -> 2007_9263h).</summary>
        public static List<uint[]> PresetBit15(Info info)
        {
            return info.Entries.Select(e => new[] { e.Values[0] | Bit15, e.Values[1], e.Values[2] | Bit15 }).ToList();
        }

        /// <summary>Preset: AMD's 6007_9263h in both PowerNow values of the Athlon XP generation (660h and later).</summary>
        public static List<uint[]> PresetAmd(Info info)
        {
            return info.Entries.Select(e => e.Cpuid >= 0x660 ? new[] { AmdValue, e.Values[1], AmdValue } : (uint[])e.Values.Clone()).ToList();
        }

        private static int Find(byte[] d, byte[] pat, int from, int to)
        {
            for (int i = from; i + pat.Length <= to; i++)
            {
                int j = 0;
                while (j < pat.Length && d[i + j] == pat[j]) j++;
                if (j == pat.Length) return i;
            }
            return -1;
        }
    }
}
