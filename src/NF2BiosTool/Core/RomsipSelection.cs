using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Finds out when the BIOS uses each ROMSIP table. Award nForce2 BIOSes keep a set of tables in the
    /// system module and, when CPU Interface or the FSB setting changes, copy one of them over the raw MCP
    /// table in flash and reset. The code that picks the table differs per board: NF7 v2.0/AN7 test a host
    /// bridge strap bit and a CPU class flag, newer boards (NF7-S2G, ASUS, MSI, Gigabyte, EPoX) and DFI compare
    /// the FSB setting with thresholds. Instead of matching each variant, the selection code is run in the
    /// x86 emulator for every FSB setting, both pair values, strap on/off and CPU flag on/off, and the table
    /// it lands on is recorded.
    /// </summary>
    public static class RomsipSelection
    {
        public sealed class TableRole
        {
            public int Index;                  // 0-based table index
            public bool Used;
            public bool? PairSecond;           // null: both pair values pick it
            public string PairText;            // "CPU Interface Disabled"
            public string When;                // "FSB 200-219 MHz", "strap bit set"
            public string Group;               // short group label, e.g. "G2"
            public int GroupIndex = -1;
            public bool Boots;                 // picked at stock settings (no strap, no CPU flag, FSB 133-200)

            public string Text
            {
                get
                {
                    if (!Used) return "Not selected by this BIOS";
                    var s = new StringBuilder();
                    if (!string.IsNullOrEmpty(When)) s.Append(When);
                    if (!string.IsNullOrEmpty(PairText)) { if (s.Length > 0) s.Append(" · "); s.Append(PairText); }
                    return s.ToString();
                }
            }
        }

        public sealed class Result
        {
            public List<TableRole> Roles = new List<TableRole>();
            public string Summary;          // one line on how this BIOS picks
            public string PairSetting;      // "CPU Interface"
            public string FsbSetting;       // "External Clock"
            public bool Identified;
            public string Error;
        }

        private const int CodeSeg = 0xE000;

        /// <summary>Reads the table roles. Never throws: an unknown layout gives Identified = false and positional pairs.</summary>
        public static Result Detect(byte[] sys, byte[] ext, byte[] lang, int tablesOffset, int count, int stride = Romsip.TableSize)
        {
            var r = new Result();
            for (int i = 0; i < count; i++) r.Roles.Add(new TableRole { Index = i, Used = true, Group = "G" + (i / 2 + 1), GroupIndex = i / 2, PairSecond = i % 2 == 1 });
            try
            {
                DetectInto(r, sys, ext, lang, tablesOffset, count, stride);
            }
            catch (Exception e)
            {
                r.Identified = false;
                r.Error = e.Message;
            }
            if (!r.Identified)
            {
                foreach (var t in r.Roles)
                {
                    t.Used = true;
                    t.When = "Group " + (t.Index / 2 + 1) + " (not identified)";
                    t.PairText = t.Index % 2 == 0 ? "first of pair" : "second of pair";
                    t.PairSecond = t.Index % 2 == 1;
                    t.Boots = false;
                }
                r.Summary = "The table selection code of this BIOS was not recognised" + (r.Error != null ? " (" + r.Error + ")" : "") + ". Tables are shown as positional pairs.";
            }
            return r;
        }

        private static void DetectInto(Result r, byte[] sys, byte[] ext, byte[] lang, int tablesOffset, int count, int stride)
        {
            if (sys == null || sys.Length < 0x20000 || tablesOffset < 0 || count <= 0) { r.Error = "no tables"; return; }
            int seg = tablesOffset < 0x10000 ? 0 : 0x10000;
            int segBase = seg == 0 ? 0xE000 : 0xF000;

            // mov si, <table> references
            var refs = new List<KeyValuePair<int, int>>();
            for (int k = 0; k < count; k++)
            {
                int imm = (tablesOffset + k * stride) & 0xFFFF;
                for (int o = seg; o + 3 <= seg + 0x10000; o++)
                    if (sys[o] == 0xBE && sys[o + 1] == (byte)imm && sys[o + 2] == (byte)(imm >> 8)) refs.Add(new KeyValuePair<int, int>(o - seg, k));
            }
            if (refs.Count == 0) { r.Error = "no code refers to the tables"; return; }
            refs.Sort((a, b) => a.Key.CompareTo(b.Key));

            // keep the densest cluster (all refs within 0x100 of the first one of the biggest run)
            int bestStart = 0, bestLen = 0;
            for (int i = 0; i < refs.Count; i++)
            {
                int j = i;
                while (j + 1 < refs.Count && refs[j + 1].Key - refs[j].Key < 0x40) j++;
                if (j - i + 1 > bestLen) { bestLen = j - i + 1; bestStart = i; }
            }
            var cluster = refs.Skip(bestStart).Take(bestLen).ToList();
            int first = cluster[0].Key, last = cluster[cluster.Count - 1].Key;
            int join = last + 3;   // every path continues after the last mov si
            var tableAt = new Dictionary<int, int>();
            foreach (var kv in refs) tableAt[(tablesOffset + kv.Value * stride) & 0xFFFF] = kv.Value;

            // entry: first dispatcher return after "push 3000h / pop es" before the refs
            int entry = -1;
            for (int o = first; o > Math.Max(first - 0x200, 0); o--)
            {
                if (sys[seg + o] == 0x68 && sys[seg + o + 1] == 0x00 && sys[seg + o + 2] == 0x30 && sys[seg + o + 3] == 0x07) { entry = o; break; }
            }
            if (entry < 0) { r.Error = "selection entry not found"; return; }
            int start = -1;
            for (int o = entry; o < first; o++)
            {
                // push cs; push imm16 (return); push imm16 (target); jmp far E000:8000
                if (sys[seg + o] == 0x0E && sys[seg + o + 1] == 0x68 && sys[seg + o + 4] == 0x68 && sys[seg + o + 7] == 0xEA)
                {
                    start = sys[seg + o + 2] | sys[seg + o + 3] << 8;
                    break;
                }
            }
            if (start < 0 || start >= first) { r.Error = "selection start not found"; return; }

            // setup items read on the way: mov si, rec followed by a dispatcher call
            var items = new List<int>();
            for (int o = start; o < first; o++)
                if (sys[seg + o] == 0xBE && sys[seg + o + 3] == 0x0E && sys[seg + o + 4] == 0x68) items.Add(sys[seg + o + 1] | sys[seg + o + 2] << 8);

            AwardSetup setup = null;
            try { setup = AwardSetup.Parse(sys, lang); } catch { }
            SetupItem pairItem = null, fsbItem = null;
            TweaksMenu.ItemText pairText = null, fsbText = null;
            foreach (int rec in items)
            {
                var it = setup?.Items.FirstOrDefault(x => x.Offset == rec);
                if (it == null) continue;
                TweaksMenu.ItemText t = null;
                try { t = TweaksMenu.ReadItemText(sys, lang, rec); } catch { }
                int n = t != null ? t.Options.Count : 0;
                if (n >= 2 && n <= 4 && pairItem == null) { pairItem = it; pairText = t; }
                else if (n > 16 && fsbItem == null) { fsbItem = it; fsbText = t; }
            }
            int fsbCount = fsbText != null ? Math.Min(fsbText.Options.Count, 256) : 1;

            // per scenario outcome
            var hits = new Dictionary<int, List<int[]>>();   // table -> list of {fsb, pair, strap, flag}
            int runs = 0, ok = 0;
            // full FSB sweep for the plain case, then only the band edges for the other combinations
            var plain = new int[fsbCount];
            for (int fsb = 0; fsb < fsbCount; fsb++)
            {
                runs++;
                plain[fsb] = Run(sys, ext, segBase, start, join, pairItem, 0, fsbItem, fsb, false, false);
            }
            var probe = new SortedSet<int>();
            for (int fsb = 0; fsb < fsbCount; fsb++)
                if (fsb == 0 || fsb == fsbCount - 1 || plain[fsb] != plain[fsb - 1]) { probe.Add(fsb); if (fsb > 0) probe.Add(fsb - 1); }
            for (int strap = 0; strap < 2; strap++)
                for (int flag = 0; flag < 2; flag++)
                    for (int pair = 0; pair < 2; pair++)
                        for (int fsb = 0; fsb < fsbCount; fsb++)
                        {
                            bool full = strap == 0 && flag == 0 && pair == 0;
                            int si;
                            if (full) si = plain[fsb];
                            else
                            {
                                // band interior: same outcome as the nearest probed value below
                                if (!probe.Contains(fsb)) continue;
                                runs++;
                                si = Run(sys, ext, segBase, start, join, pairItem, pair, fsbItem, fsb, strap == 1, flag == 1);
                            }
                            int t;
                            if (si < 0 || !tableAt.TryGetValue(si, out t)) continue;
                            ok++;
                            List<int[]> l;
                            if (!hits.TryGetValue(t, out l)) hits[t] = l = new List<int[]>();
                            if (full) l.Add(new[] { fsb, pair, strap, flag });
                            else
                            {
                                // expand to the band this probe stands for
                                int lo = fsb, hi = fsb;
                                while (lo > 0 && !probe.Contains(lo - 1) && plain[lo - 1] == plain[fsb]) lo--;
                                while (hi + 1 < fsbCount && !probe.Contains(hi + 1) && plain[hi + 1] == plain[fsb]) hi++;
                                for (int x = lo; x <= hi; x++) l.Add(new[] { x, pair, strap, flag });
                            }
                        }
            if (ok < runs / 2) { r.Error = string.Format("emulation reached a table in {0} of {1} runs", ok, runs); return; }

            r.Identified = true;
            r.PairSetting = pairText?.Name?.Trim();
            r.FsbSetting = fsbText?.Name?.Trim();
            bool fsbMatters = hits.Values.Any(l => l.Select(h => h[0]).Distinct().Count() < fsbCount && l.Count > 0)
                && hits.Count > 2;
            bool strapUsed = false, flagUsed = false;

            bool anyStrap = hits.Values.Any(l => l.Count > 0 && l.All(h => h[2] == 1));
            bool anyFlag = hits.Values.Any(l => l.Count > 0 && l.All(h => h[3] == 1));

            // groups ordered by first table
            var groupOf = new Dictionary<string, int>();
            foreach (var role in r.Roles)
            {
                List<int[]> l;
                if (!hits.TryGetValue(role.Index, out l) || l.Count == 0)
                {
                    role.Used = false; role.When = null; role.PairText = null; role.Group = null; role.PairSecond = null;
                    continue;
                }
                role.Used = true;
                var pairs = l.Select(h => h[1]).Distinct().ToList();
                role.PairSecond = pairs.Count == 1 ? (bool?)(pairs[0] == 1) : null;
                if (pairs.Count == 1 && pairText != null && pairs[0] < pairText.Options.Count)
                    role.PairText = (r.PairSetting ?? "Pair") + " " + pairText.Options[pairs[0]].Trim();
                else if (pairs.Count == 1)
                    role.PairText = pairs[0] == 0 ? "first of pair" : "second of pair";

                var parts = new List<string>();
                var straps = l.Select(h => h[2]).Distinct().ToList();
                var flags = l.Select(h => h[3]).Distinct().ToList();
                bool needStrap = straps.Count == 1 && straps[0] == 1;
                bool needFlag = flags.Count == 1 && flags[0] == 1;
                if (needStrap) { parts.Add("133 MHz strap CPU (F0h strap bit set)"); strapUsed = true; }
                if (needFlag) { parts.Add("CPU class flag 10h"); flagUsed = true; }
                if (!needStrap && straps.Count == 1 && anyStrap) parts.Add("166+ MHz strap CPU");
                if (!needFlag && flags.Count == 1 && anyFlag && !needStrap) parts.Add("no CPU flag");
                if (straps.Count == 2 || !needStrap)
                {
                    // describe FSB ranges for the no-strap, no-flag case when they differ
                    var fsbs = l.Where(h => h[2] == (needStrap ? 1 : 0) && h[3] == (needFlag ? 1 : 0)).Select(h => h[0]).Distinct().OrderBy(x => x).ToList();
                    if (fsbText != null && fsbs.Count > 0 && fsbs.Count < fsbCount)
                        parts.Add((r.FsbSetting ?? "FSB") + " " + Ranges(fsbs, fsbText.Options));
                }
                role.When = parts.Count > 0 ? string.Join(", ", parts) : "any setting";
                string key = role.When;
                int g;
                if (!groupOf.TryGetValue(key, out g)) groupOf[key] = g = groupOf.Count;
                role.GroupIndex = g;
                role.Group = "G" + (g + 1);

                // boots at stock: no strap, no flag, FSB index around 200 MHz/133 MHz
                role.Boots = l.Any(h => h[2] == 0 && h[3] == 0);
            }

            var sb = new StringBuilder();
            sb.Append("This BIOS picks the table by ");
            var by = new List<string>();
            if (strapUsed) by.Add("the CPU's FSB strap (host bridge F0h)");
            if (flagUsed) by.Add("a CPU class flag");
            if (fsbMatters && r.FsbSetting != null) by.Add(r.FsbSetting);
            if (r.PairSetting != null) by.Add(r.PairSetting + " (the pair)");
            sb.Append(by.Count > 0 ? string.Join(", ", by) : "fixed rules");
            int unused = r.Roles.Count(x => !x.Used);
            if (unused > 0) sb.AppendFormat(". {0} of {1} tables are never selected", unused, r.Roles.Count);
            sb.Append('.');
            r.Summary = sb.ToString();
        }

        private static string Ranges(List<int> idx, IList<string> opts)
        {
            var parts = new List<string>();
            int i = 0;
            while (i < idx.Count)
            {
                int j = i;
                while (j + 1 < idx.Count && idx[j + 1] == idx[j] + 1) j++;
                string a = Opt(opts, idx[i]), b = Opt(opts, idx[j]);
                if (idx[i] == 0 && j == idx.Count - 1 && idx[j] < opts.Count - 1) parts.Add("below " + Opt(opts, idx[j] + 1));
                else if (idx[j] == opts.Count - 1 && idx[i] > 0) parts.Add(a + " and up");
                else parts.Add(i == j ? a : a + " to " + b);
                i = j + 1;
            }
            return string.Join(", ", parts);
        }

        private static string Opt(IList<string> opts, int i)
        {
            string s = i < opts.Count ? opts[i].Trim() : i.ToString("X2") + "h";
            if (s.Length > 0 && char.IsDigit(s[s.Length - 1])) s += " MHz";
            return s;
        }

        // ------------------------------------------------------------------ emulation

        private sealed class Bus : IX86Bus
        {
            public byte[] Lo = new byte[128], Hi = new byte[256];
            int lo = -1, hi = -1;
            uint pciAddr;
            public bool Strap;

            public uint PortIn(ushort port, int size)
            {
                switch (port)
                {
                    case 0x71: return lo >= 0 ? Lo[lo & 0x7F] : 0u;
                    case 0x73: case 0x75: return hi >= 0 ? Hi[hi & 0xFF] : 0u;
                    case 0x70: case 0x72: case 0x74: return 0;
                }
                if (port >= 0xCFC && port <= 0xCFF)
                {
                    uint v = PciRead(pciAddr & 0xFFFFFFFC);
                    v >>= (port - 0xCFC) * 8;
                    return size == 8 ? v & 0xFF : size == 16 ? v & 0xFFFF : v;
                }
                if (port == 0xCF8) return pciAddr;
                return 0;
            }

            uint PciRead(uint addr)
            {
                int reg = (int)(addr & 0xFC);
                int devfn = (int)((addr >> 8) & 0xFF);
                if (devfn != 0) return 0;
                if (reg == 0x08) return 0x060000C1;   // host bridge, revision C1
                if (reg == 0xF0) return Strap ? 0x0Fu : 0u;
                return 0;
            }

            public void PortOut(ushort port, int size, uint value)
            {
                switch (port)
                {
                    case 0x70: lo = (int)(value & 0x7F); return;
                    case 0x72: case 0x74: hi = (int)(value & 0xFF); return;
                    case 0x71: if (lo >= 0) Lo[lo] = (byte)value; return;
                    case 0x73: case 0x75: if (hi >= 0) Hi[hi] = (byte)value; return;
                    case 0xCF8: if (size == 32) pciAddr = value; return;
                }
            }

            public bool HandleInterrupt(X86Cpu cpu, byte vector) { return true; }
        }

        private static void Put(X86Cpu cpu, ushort bp, Bus bus, SetupItem it, int value)
        {
            if (it == null || it.CmosMask == 0) return;
            int mask = it.CmosMask, shift = 0;
            while (((mask >> shift) & 1) == 0) shift++;
            bool upper = it.UpperBank || it.CmosIndex >= 0x80;
            var arr = upper ? bus.Hi : bus.Lo;
            int idx = upper ? it.CmosIndex & 0xFF : it.CmosIndex & 0x7F;
            int size = upper ? 0x100 : 0x80;
            int v = arr[idx] | arr[(idx + 1) % size] << 8;
            v = (v & ~mask) | ((value << shift) & mask);
            arr[idx] = (byte)v;
            arr[(idx + 1) % size] = (byte)(v >> 8);
            if (!upper)
            {
                // Award keeps the CMOS image at [bp+index] while POST runs; setup items are read from there
                cpu.Mem[bp + idx] = (byte)v;
                cpu.Mem[bp + idx + 1] = (byte)(v >> 8);
                // DFI style code reads the FSB straight from upper CMOS: mirror a whole-byte value there too
                if (mask == 0xFF) bus.Hi[idx] = (byte)value;
            }
        }

        private static int Run(byte[] sys, byte[] ext, int segBase, int start, int join, SetupItem pairItem, int pair, SetupItem fsbItem, int fsb, bool strap, bool flag)
        {
            var cpu = new X86Cpu();
            var bus = new Bus { Strap = strap };
            const ushort bp = 0x0400;
            Put(cpu, bp, bus, pairItem, pair);
            Put(cpu, bp, bus, fsbItem, fsb);
            cpu.Bus = bus;
            cpu.Load(0xE000, 0, sys);
            if (ext != null) cpu.Load(0x1000, 0, ext);
            cpu.R[5] = bp;
            for (int o = 0x300; o < 0x360; o++) cpu.Mem[bp + o] = (byte)(flag ? 0x10 : 0x00);
            cpu.S[X86Cpu.SS] = 0; cpu.R[4] = 0x7000;
            cpu.S[X86Cpu.DS] = 0; cpu.S[X86Cpu.ES] = 0x3000;
            cpu.S[X86Cpu.CS] = (ushort)segBase;
            cpu.Ip = (uint)start;
            // values a few versions keep on the stack before the selection (pair, then FSB)
            cpu.Push((uint)pair, 2);
            cpu.Push((uint)pair, 2);
            cpu.ExitSegment = segBase;
            cpu.ExitOffset = join;
            cpu.InstructionLimit = 200000;
            try
            {
                while (!cpu.Exited && !cpu.Halted && cpu.Count < cpu.InstructionLimit) cpu.Step();
            }
            catch (EmuFault) { return -1; }
            catch (Exception) { return -1; }
            return cpu.Exited ? cpu.SI : -1;
        }
    }
}
