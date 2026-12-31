using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Defaults of a Setup extension without a record per CMOS byte pair, for item areas too small for those records (EPoX).
    /// Award's Load Defaults (F000, also run by POST when the CMOS checksum is wrong) walks the Setup pages and has four 3-byte
    /// fillers behind its loader call. The first one becomes a call of the routine here, which clears a list of bits in the BIOS's
    /// CMOS copy (SS:[BP+index]) when fail-safe (DI = 13h) or optimized (DI = 15h) defaults are loaded. So it can only stand
    /// for settings whose defaults are both 0 (Auto); other defaults keep their records.
    /// List: runs of (first index, count, count bytes with the bits to keep), ended by a count of 0.
    /// </summary>
    internal static class DefaultsRoutine
    {
        private const int F = 0x10000;
        private const int TailStart = 0xDF84, TailEnd = 0xDFFE;    // the empty space in front of F000:E000
        private const int Gap = 2;                                 // zeros left on both sides
        private const int Smallest = 48;                           // the code and a short list
        private const int ListAt = 13;                             // place of the list's address in Code
        // mov al,cl / call / jnc / call loader / 2E 8B C0 x4 / pop cx / inc cl / cmp cl,..
        private static readonly int[] Loop = { 0x8A, 0xC1, 0xE8, -1, -1, 0x73, -1, 0xE8, -1, -1, -1, -1, -1,
            0x2E, 0x8B, 0xC0, 0x2E, 0x8B, 0xC0, 0x2E, 0x8B, 0xC0, 0x59, 0xFE, 0xC1, 0x80, 0xF9 };
        private const int CallAt = 10;
        private static readonly byte[] Filler = { 0x2E, 0x8B, 0xC0 };

        private static readonly byte[] Code =
        {
            0x83, 0xFF, 0x13,             // cmp di,13h
            0x74, 0x05,                   // jz go
            0x83, 0xFF, 0x15,             // cmp di,15h
            0x75, 0x19,                   // jnz out
            0x60, 0xFC,                   // go: pusha / cld
            0xBE, 0x00, 0x00,             // mov si,list
            0x2E, 0xAD,                   // run: lodsw cs:
            0x0F, 0xB6, 0xCC,             // movzx cx,ah
            0xE3, 0x0C,                   // jcxz end
            0x0F, 0xB6, 0xF8,             // movzx di,al
            0x2E, 0xAC,                   // next: lodsb cs:
            0x20, 0x03,                   // and [bp+di],al
            0x47,                         // inc di
            0xE2, 0xF9,                   // loop next
            0xEB, 0xED,                   // jmp run
            0x61,                         // end: popa
            0xC3,                         // out: ret
        };

        /// <summary>The filler in the Load Defaults loop as an F000 offset, or -1.</summary>
        private static int FindSite(byte[] sys)
        {
            int found = -1;
            for (int p = F; p + Loop.Length <= F + 0xFF00; p++)
            {
                int i = 0;
                while (i < Loop.Length && (Loop[i] < 0 || sys[p + i] == Loop[i])) i++;
                if (i < Loop.Length) continue;
                if (found >= 0) return -1;
                found = p + CallAt - F;
            }
            return found;
        }

        /// <summary>The installed routine: its call, its place in F000, its length with the list and the listed bits per CMOS index.</summary>
        private static bool Find(byte[] sys, out int site, out int at, out int length, out SortedDictionary<int, int> bits)
        {
            at = length = 0;
            bits = null;
            site = sys != null && sys.Length == 0x20000 ? FindSite(sys) : -1;
            if (site < 0 || sys[F + site] != 0xE8) return false;
            at = (site + 3 + BitConverter.ToInt16(sys, F + site + 1)) & 0xFFFF;
            if (at + Code.Length + 2 > 0x10000) return false;
            for (int i = 0; i < Code.Length; i++)
                if (i != ListAt && i != ListAt + 1 && sys[F + at + i] != Code[i]) return false;
            if (BitConverter.ToUInt16(sys, F + at + ListAt) != at + Code.Length) return false;
            var list = new SortedDictionary<int, int>();
            int p = at + Code.Length;
            for (;;)
            {
                if (p + 2 > 0x10000) return false;
                int first = sys[F + p], count = sys[F + p + 1];
                p += 2;
                if (count == 0) break;
                if (first + count > 0x100 || p + count > 0x10000) return false;
                for (int i = 0; i < count; i++, p++)
                    if (sys[F + p] != 0xFF) list[first + i] = (byte)~sys[F + p];
            }
            length = p - at;
            bits = list;
            return true;
        }

        internal static bool Installed(byte[] sys) { return Find(sys, out _, out _, out _, out _); }

        /// <summary>The bits per CMOS index the installed routine clears; empty without one.</summary>
        internal static SortedDictionary<int, int> Read(byte[] sys)
        {
            return Find(sys, out _, out _, out _, out var bits) ? bits : new SortedDictionary<int, int>();
        }

        internal static void Remove(byte[] sys)
        {
            if (!Find(sys, out int site, out int at, out int length, out _)) return;
            Array.Clear(sys, F + at, length);
            Filler.CopyTo(sys, F + site);
        }

        /// <summary>
        /// Installs the routine for these bits. leftOut: the CMOS indexes it has no room for, which need records after all.
        /// Returns its F000 offset, or -1 when this BIOS can't have it (nothing changed).
        /// </summary>
        internal static int Install(byte[] sys, byte[] ext, IDictionary<int, int> bits, out List<int> leftOut)
        {
            leftOut = new List<int>();
            int site = FindSite(sys);
            if (site < 0 || bits.Count == 0 || !sys.Skip(F + site).Take(3).SequenceEqual(Filler)) return -1;
            var left = new SortedDictionary<int, int>(bits);
            var free = FreeParts(sys, ext);
            while (left.Count > 0)
            {
                var runs = Runs(left);
                var list = new List<byte>();
                foreach (var run in runs)
                {
                    list.Add((byte)run.Key);
                    list.Add((byte)run.Value);
                    for (int i = 0; i < run.Value; i++) list.Add((byte)(left.TryGetValue(run.Key + i, out int mask) ? ~mask : 0xFF));
                }
                list.AddRange(new byte[2]);
                int size = Code.Length + list.Count;
                foreach (var part in free.Where(x => x.Value >= size))
                {
                    var code = Code.Concat(list).ToArray();
                    BitConverter.GetBytes((ushort)(part.Key + Code.Length)).CopyTo(code, ListAt);
                    string error = Check(code, part.Key, left);
                    if (error != null) throw new InvalidOperationException("The routine for the extension's defaults failed its check: " + error);
                    code.CopyTo(sys, F + part.Key);
                    sys[F + site] = 0xE8;
                    BitConverter.GetBytes(unchecked((short)(part.Key - site - 3))).CopyTo(sys, F + site + 1);
                    return part.Key;
                }
                // the shortest run costs the least when it gets records instead
                var least = runs.OrderBy(x => x.Value).First();
                for (int i = least.Key; i < least.Key + least.Value; i++)
                    if (left.Remove(i)) leftOut.Add(i);
            }
            leftOut.Clear();
            return -1;
        }

        // First index and count. A single unlisted byte between two runs costs less than a new run.
        private static List<KeyValuePair<int, int>> Runs(SortedDictionary<int, int> bits)
        {
            var runs = new List<KeyValuePair<int, int>>();
            int first = -1, last = -1;
            foreach (int i in bits.Keys)
            {
                if (first >= 0 && i - last > 2) { runs.Add(new KeyValuePair<int, int>(first, last - first + 1)); first = -1; }
                if (first < 0) first = i;
                last = i;
            }
            runs.Add(new KeyValuePair<int, int>(first, last - first + 1));
            return runs;
        }

        /// <summary>
        /// Unused zeros of F000 outside the item ranges and the item area: the space in front of E000h first, then the largest. The other
        /// ones end at every address that any code names, also where it may well mean another segment.
        /// </summary>
        private static List<KeyValuePair<int, int>> FreeParts(byte[] sys, byte[] ext)
        {
            var parts = new List<KeyValuePair<int, int>>();
            var setup = AwardSetup.Parse(sys, null);
            var st = TweaksMenu.Detect(sys);
            Func<int, int, bool> taken = (a, b) => setup.Ranges.Any(r => r.Key < b && r.Value > a) || st.CheckStart < b && st.CheckEnd > a;
            string next = System.Text.Encoding.ASCII.GetString(sys, F + 0xE000, 6);
            if ((next == "Phoeni" || next == "Award ") && Zero(sys, TailStart - Gap, 0xE000) && !taken(TailStart - Gap, 0xE000) &&
                !Enumerable.Range(TailStart, TailEnd - TailStart).Any(p => TweaksMenu.AreaRefs(sys, ext, p, setup)))
                parts.Add(new KeyValuePair<int, int>(TailStart, TailEnd - TailStart));
            var others = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < 0xE000;)
            {
                if (sys[F + i] != 0) { i++; continue; }
                int from = i;
                while (i < 0xE000 && sys[F + i] == 0) i++;
                if (i - from < Smallest + 2 * Gap || i > TailStart - Gap || taken(from, i)) continue;
                int begin = from + Gap;
                for (int p = begin; p <= i - Gap; p++)
                {
                    if (p < i - Gap && TweaksMenu.CodeRefs(sys, ext, p, setup).Count == 0) continue;
                    if (p - begin >= Smallest) others.Add(new KeyValuePair<int, int>(begin, p - begin));
                    begin = p + 1;
                }
            }
            parts.AddRange(others.OrderByDescending(x => x.Value));
            return parts;
        }

        private static bool Zero(byte[] sys, int from, int to)
        {
            for (int i = from; i < to; i++) if (sys[F + i] != 0) return false;
            return true;
        }

        /// <summary>Runs the routine: it must clear exactly these bits for both kinds of defaults, nothing for another DI, and keep the registers.</summary>
        private static string Check(byte[] code, int at, IDictionary<int, int> bits)
        {
            const uint frame = 0x1000;
            foreach (int di in new[] { 0x13, 0x15, 0xFFFF })
                foreach (byte fill in new byte[] { 0xFF, 0xA5 })
                {
                    var cpu = new X86Cpu { InstructionLimit = 10000 };
                    cpu.Load(0xF000, (uint)at, code);
                    for (uint i = 0; i < 0x200; i++) cpu.Wr8(frame - 0x80 + i, fill);
                    cpu.S[X86Cpu.CS] = 0xF000;
                    cpu.S[X86Cpu.DS] = cpu.S[X86Cpu.ES] = 0x3000;
                    cpu.S[X86Cpu.SS] = 0;
                    for (int i = 0; i < 8; i++) cpu.R[i] = 0x11110000u + (uint)(0x1234 * i);
                    cpu.R[4] = 0xF00;
                    cpu.R[5] = frame;
                    cpu.R[7] = (uint)di;
                    var before = (uint[])cpu.R.Clone();
                    cpu.Push(0xFFF0, 16);
                    cpu.ExitSegment = 0xF000;
                    cpu.ExitOffset = 0xFFF0;
                    cpu.Ip = (uint)at;
                    try { while (!cpu.Exited && cpu.Count < cpu.InstructionLimit) cpu.Step(); }
                    catch (Exception ex) { return ex.Message; }
                    if (!cpu.Exited) return "it does not end";
                    if (!cpu.R.Take(8).SequenceEqual(before.Take(8))) return "a register changed";
                    for (int i = -0x80; i < 0x180; i++)
                    {
                        int mask = di != 0xFFFF && bits.TryGetValue(i, out int m) ? m : 0;
                        if (cpu.Rd8((uint)(frame + i)) != (byte)(fill & ~mask)) return string.Format("wrong value for CMOS {0:X2}h", i);
                    }
                }
            return null;
        }
    }
}
