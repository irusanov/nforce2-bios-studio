using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The per-CPU table from which nForce2 BIOSes write CLK_CTL (MSR C001001Bh) at POST.
    /// Award: the routine (E000 of the system BIOS; NF7 v27 at 3A95h, table 3AABh) masks CPUID to family/model (stepping 681h is
    /// matched on its own) and walks 14-byte entries: word CPUID, then three dwords:
    ///   +02 PowerNow CPU (CPUID 8000_0007 EDX bit 1 or 2) whose start FID (C0010042h bits 12-8) is 4 or 6 (5x/6x): mobile boot;
    ///   +06 CPU without PowerNow;
    ///   +0A PowerNow CPU with any other start FID.
    /// The table ends with FFFFh. It is identical in all 38 Award nForce2 images checked (Abit NF7/NF7-S2G/AN7, ASUS A7N8X-E,
    /// DFI LanParty, MSI K7N2 Delta2), which is what Restore writes back.
    /// AMD's mobile documents ask for CLK_CTL 6007_9263h before a FID/VID change; the stock table has bit 15 clear in the
    /// PowerNow values (Barton 6A0: 2007_1263h). Experimental: what the bits do on nForce2 is not known.
    /// AMI (ASRock K7NF2-RAID): the routine and its values are in RUN_CSEG of the SLAB part (2B58h, values 3279h). It knows fewer CPUs:
    ///   CPUs with the multiprocessor flag (8000_0001h EDX bit 19) have two values, below 681h and from there on;
    ///   the others have three pairs, below 660h, 660h to 680h and from 681h on. The second value of a pair is for CPUs with
    ///   anything in 8000_0007h EDX, but only when a byte of the BIOS (733Eh) is set. It is 0 in all 14 images checked and nothing
    ///   sets it, so the second values are not used and not shown; mobile CPUs get the first ones.
    /// </summary>
    public static class ClkCtl
    {
        public const int EntrySize = 14;
        public const uint AmdValue = 0x60079263;
        public const uint Bit15 = 0x8000;

        private static readonly string[] AwardColumns = { "PowerNow, boot FID 5x/6x", "No PowerNow", "PowerNow, other boot FID" };
        private static readonly string[] AmiColumns = { "Value" };

        private static readonly byte[] WritePattern = { 0x2E, 0x8B, 0x45, 0x0A, 0x66, 0xB9, 0x1B, 0x00, 0x01, 0xC0, 0x0F, 0x30 };

        private const string AmiSection = "RUN_CSEG";
        private const int Any = -1;

        /// <summary>The AMI routine from the multiprocessor check to the write; Any = an address or a jump length.</summary>
        private static readonly int[] AmiPattern =
        {
            0x66, 0xB8, 0x01, 0x00, 0x00, 0x80, 0x0F, 0xA2, 0x66, 0x0F, 0xBA, 0xE2, 0x13, 0x72, Any,  // cpuid 8000_0001h; bt edx,19; jc
            0x66, 0xB8, 0x00, 0x00, 0x00, 0x80, 0x0F, 0xA2, 0x3C, 0x07, 0x7C, Any,                    // no 8000_0007h?
            0x66, 0xB8, 0x07, 0x00, 0x00, 0x80, 0x0F, 0xA2, 0x66, 0x83, 0xFA, 0x00, 0x74, Any,        // cmp edx,0
            0x26, 0x80, 0x3E, Any, Any, 0x00, 0x74, Any, 0xBB, 0x04, 0x00, 0xEB, Any, 0x33, 0xDB,     // cmp byte es:[733Eh],0; bx = 4 or 0
            0x81, 0xC3, Any, Any, 0x53, 0x66, 0xB8, 0x01, 0x00, 0x00, 0x00, 0x0F, 0xA2, 0x5B,         // add bx,3281h; cpuid 1
            0x3D, 0x60, 0x06, 0x7C, Any, 0x83, 0xC3, 0x08, 0x3D, 0x81, 0x06, 0x7C, Any, 0x83, 0xC3, 0x08, 0xEB, Any,
            0x66, 0xB8, 0x01, 0x00, 0x00, 0x00, 0x0F, 0xA2, 0xBB, Any, Any, 0x3D, 0x81, 0x06, 0x7C, Any, 0xBB, Any, Any,
            0x66, 0x33, 0xD2, 0x66, 0x26, 0x8B, 0x07, 0x66, 0xB9, 0x1B, 0x00, 0x01, 0xC0, 0x0F, 0x30, // wrmsr
        };
        private const int AmiFlagAt = 44, AmiPairsAt = 58, AmiMpAt = 97, AmiMpLaterAt = 105;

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
            public int ValuesAt;        // offset of the first value in the module
            public int Cpuid;
            public string CpuidText;
            public uint[] Values;
            public bool AmdPreset;      // the AMD preset sets it: Athlon XP generation, one CPU
            public uint[] StockValues;  // null when this CPUID is not in the stock table

            internal string name;

            public string CpuName
            {
                get
                {
                    if (name != null) return name;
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
            public string[] ColumnNames = AwardColumns;
            public bool Ami;
            internal int StockCount = Stock.Length;
            internal int AddressBase;     // offset of the segment in the module

            /// <summary>An offset of the module as segment:offset.</summary>
            public string Address(int offset) { return string.Format("{0}:{1:X4}", Ami ? AmiSection : "E000", offset - AddressBase); }

            /// <summary>True for the columns the presets change.</summary>
            public bool IsPresetColumn(int column) { return Ami || column != 1; }

            public bool Found { get { return TableOffset >= 0 && Entries.Count > 0; } }
            public bool IsStock { get { return Found && Entries.All(e => e.StockValues != null && e.Values.SequenceEqual(e.StockValues)) && Entries.Count == StockCount; } }
            public bool CanRestore { get { return Found && Entries.Count == StockCount && Entries.All(e => e.StockValues != null); } }
            public int ChangedValues { get { return Entries.Sum(e => e.StockValues == null ? 0 : Enumerable.Range(0, e.Values.Length).Count(i => e.Values[i] != e.StockValues[i])); } }

            public override string ToString()
            {
                if (!Found) return "No CLK_CTL (MSR C001001Bh) table found in the system BIOS.";
                var barton = Entries.FirstOrDefault(e => e.Cpuid == (Ami ? 0x681 : 0x6A0));
                string b = barton != null ? " Barton: " + string.Join(" / ", barton.Values.Select(v => v.ToString("X8") + "h")) + "." : "";
                string state = IsStock ? "stock" : CanRestore ? string.Format("{0} value(s) changed", ChangedValues) : "not the known stock table";
                return string.Format("Table at {0}, {1} {2}, {3}.{4}", Address(TableOffset), Entries.Count, Ami ? "CPU groups" : "CPUs", state, b);
            }
        }

        public static Info Detect(byte[] sys)
        {
            var info = new Info();
            if (sys == null) return info;
            int p = Find(sys, WritePattern, 0, Math.Min(sys.Length, 0x10000));
            if (p < 0) return DetectAmi(sys);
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
                int id = BitConverter.ToUInt16(sys, o);
                var e = new Entry { ValuesAt = o + 2, Cpuid = id, CpuidText = id.ToString("X3") + "h", AmdPreset = id >= 0x660, Values = ReadValues(sys, o + 2, 3) };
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

        private static uint[] ReadValues(byte[] d, int at, int count)
        {
            return Enumerable.Range(0, count).Select(i => BitConverter.ToUInt32(d, at + 4 * i)).ToArray();
        }

        private static Info DetectAmi(byte[] slab)
        {
            var info = new Info { Ami = true, ColumnNames = AmiColumns, StockCount = 5 };
            byte[] run;
            try { run = AmiSetup.Section(slab, AmiSection, out info.AddressBase); }
            catch (FormatException) { return info; }
            int p = FindAmi(run);
            if (p < 0) return info;
            int flag = BitConverter.ToUInt16(run, p + AmiFlagAt), pairs = BitConverter.ToUInt16(run, p + AmiPairsAt);
            int mp = BitConverter.ToUInt16(run, p + AmiMpAt), mpLater = BitConverter.ToUInt16(run, p + AmiMpLaterAt);
            // with the byte set the second values would count too, which no known image does
            if (flag >= run.Length || run[flag] != 0 || Math.Max(pairs + 24, Math.Max(mp, mpLater) + 4) > run.Length) return info;

            info.CodeOffset = info.AddressBase + p + AmiPattern.Length - 2;
            info.TableOffset = info.AddressBase + Math.Min(pairs, mp);
            Action<int, int, string, string, uint, bool> add = (at, cpuid, text, name, stock, amd) => info.Entries.Add(new Entry
            {
                ValuesAt = info.AddressBase + at, Cpuid = cpuid, CpuidText = text, name = name, AmdPreset = amd,
                Values = ReadValues(run, at, 1), StockValues = new[] { stock },
            });
            add(pairs, 0x600, "below 660h", "Athlon (Thunderbird), Duron (Spitfire)", 0xFFF0D22F, false);
            add(pairs + 8, 0x660, "660h to 680h", "Athlon XP (Palomino, Thoroughbred A), Duron (Morgan)", 0x60031223, true);
            add(pairs + 16, 0x681, "681h and up", "Athlon XP/XP-M (Thoroughbred B, Barton), Sempron, Duron (Applebred)", 0x20031223, true);
            add(mp, 0x600, "below 681h, MP", "Athlon MP, or a CPU modified to one", 0x6003D22F, false);
            add(mpLater, 0x681, "681h and up, MP", "Athlon MP, or a CPU modified to one", 0x2003D22F, false);
            return info;
        }

        private static int FindAmi(byte[] d)
        {
            for (int i = 0; i + AmiPattern.Length <= d.Length; i++)
            {
                int j = 0;
                while (j < AmiPattern.Length && (AmiPattern[j] == Any || d[i + j] == AmiPattern[j])) j++;
                if (j == AmiPattern.Length) return i;
            }
            return -1;
        }

        /// <summary>Writes the values in place; values[i] = the dwords of entry i (same order as Detect). Returns log lines.</summary>
        public static List<string> Write(byte[] sys, IList<uint[]> values)
        {
            var info = Detect(sys);
            if (!info.Found) throw new InvalidOperationException("No CLK_CTL table found in the system BIOS.");
            if (values == null || values.Count != info.Entries.Count) throw new ArgumentException("Expected " + info.Entries.Count + " entries.");
            var log = new List<string>();
            for (int n = 0; n < info.Entries.Count; n++)
            {
                var e = info.Entries[n];
                if (values[n].Length != e.Values.Length) throw new ArgumentException("Expected " + e.Values.Length + " values for " + e.CpuidText + ".");
                for (int i = 0; i < e.Values.Length; i++)
                {
                    uint v = values[n][i];
                    if (v == e.Values[i]) continue;
                    BitConverter.GetBytes(v).CopyTo(sys, e.ValuesAt + i * 4);
                    log.Add(string.Format("CPUID {0}{1}: {2:X8}h -> {3:X8}h ({4})", e.CpuidText, info.Ami ? "" : " " + info.ColumnNames[i], e.Values[i], v, info.Address(e.ValuesAt + i * 4)));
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

        /// <summary>Preset: bit 15 set in the PowerNow values of every entry (Barton mobile boot: 2007_1263h -> 2007_9263h), on AMI in all.</summary>
        public static List<uint[]> PresetBit15(Info info, IList<uint[]> values)
        {
            return values.Select(r => r.Select((v, i) => info.IsPresetColumn(i) ? v | Bit15 : v).ToArray()).ToList();
        }

        /// <summary>Preset: AMD's 6007_9263h in the same columns, for the Athlon XP generation (660h and later).</summary>
        public static List<uint[]> PresetAmd(Info info, IList<uint[]> values)
        {
            return values.Select((r, n) => r.Select((v, i) => info.Entries[n].AmdPreset && info.IsPresetColumn(i) ? AmdValue : v).ToArray()).ToList();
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
