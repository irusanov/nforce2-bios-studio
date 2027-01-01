using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Defaults of a Setup extension without a record per CMOS byte pair, for item areas too small for those records (EPoX).
    /// Award's Load Defaults (F000, also run by POST when the CMOS checksum is wrong) walks the Setup pages and has four 3-byte
    /// fillers behind its loader call. The first one becomes a call of the routine here, which clears a list of bits in the BIOS's
    /// CMOS copy (SS:[BP+index]) when fail-safe (DI = 13h) or optimized (DI = 15h) defaults are loaded. With CodeSet it also sets
    /// bits, for settings whose two defaults are the same but not 0 (Auto). Others keep their records.
    /// List: runs of (first index, count, count bytes with the bits to keep), ended by a count of 0. CodeSet reads on from there:
    /// (index, bits to set), ended by bits of 0.
    /// Without enough room in F000 (MSI K7N2 Delta2) the routine goes into the FFh padding at the end of E000, and the first two
    /// fillers become a far call of it.
    /// </summary>
    internal static class DefaultsRoutine
    {
        private const int F = 0x10000;
        private const int TailStart = 0xDF84, TailEnd = 0xDFFE;    // the empty space in front of F000:E000
        private const int Gap = 2;                                 // zeros left on both sides
        private const int Smallest = 48;                           // the code and a short list
        private const int ListAt = 13;                             // place of the list's address in Code
        // mov al,cl / call / jnc / call loader / 2E 8B C0 x4 / pop cx / inc cl / cmp cl,..
        private static readonly int[] Loop = { 0x8A, 0xC1, 0xE8, -1, -1, 0x73, -1, 0xE8, -1, -1, -1, -1, -1, -1, -1, -1,
            0x2E, 0x8B, 0xC0, 0x2E, 0x8B, 0xC0, 0x59, 0xFE, 0xC1, 0x80, 0xF9 };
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

        // another loop in front of popa
        private static readonly byte[] CodeSet = Code.Take(Code.Length - 2).Concat(new byte[]
        {
            0x2E, 0xAD,                   // end: lodsw cs:
            0x84, 0xE4,                   // test ah,ah
            0x74, 0x07,                   // jz done
            0x0F, 0xB6, 0xF8,             // movzx di,al
            0x08, 0x23,                   // or [bp+di],ah
            0xEB, 0xF3,                   // jmp end
            0x61,                         // done: popa
            0xC3,                         // ret
        }).Select((b, i) => i == JumpOut ? (byte)(b + 13) : b).ToArray();
        private const int JumpOut = 9;                             // place of the distance to ret in Code

        private static byte[] CodeFor(bool set, bool far)
        {
            var code = (set ? CodeSet : Code).ToArray();
            if (far) code[code.Length - 1] = 0xCB;                 // retf
            return code;
        }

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

        /// <summary>The routine in an image. Offsets are those of the 128 KB system BIOS, E000 first.</summary>
        internal sealed class Place
        {
            internal int Site, At, Length;
            internal bool Far;
            internal List<TweaksMenu.ExtensionDefault> Fields;
        }

        internal static Place Find(byte[] sys)
        {
            int site = sys != null && sys.Length == 0x20000 ? FindSite(sys) : -1;
            if (site < 0) return null;
            bool far = sys[F + site] == 0x9A && BitConverter.ToUInt16(sys, F + site + 3) == 0xE000;
            if (!far && sys[F + site] != 0xE8) return null;
            int half = far ? 0 : F;
            int at = far ? BitConverter.ToUInt16(sys, F + site + 1) : (site + 3 + BitConverter.ToInt16(sys, F + site + 1)) & 0xFFFF;
            bool set = false;
            byte[] code = null;
            foreach (bool s in new[] { false, true })
            {
                var c = CodeFor(s, far);
                if (at + c.Length + 2 > 0x10000 || Enumerable.Range(0, c.Length).Any(i => i != ListAt && i != ListAt + 1 && sys[half + at + i] != c[i])) continue;
                code = c;
                set = s;
            }
            if (code == null || BitConverter.ToUInt16(sys, half + at + ListAt) != at + code.Length) return null;
            var bits = new SortedDictionary<int, int>();
            var values = new Dictionary<int, int>();
            int p = at + code.Length;
            for (;;)
            {
                if (p + 2 > 0x10000) return null;
                int first = sys[half + p], count = sys[half + p + 1];
                p += 2;
                if (count == 0) break;
                if (first + count > 0x100 || p + count > 0x10000) return null;
                for (int i = 0; i < count; i++, p++)
                    if (sys[half + p] != 0xFF) bits[first + i] = (byte)~sys[half + p];
            }
            while (set)
            {
                if (p + 2 > 0x10000) return null;
                int index = sys[half + p], value = sys[half + p + 1];
                p += 2;
                if (value == 0) break;
                values[index] = value;
            }
            return new Place
            {
                Site = site, At = half + at, Length = p - at, Far = far,
                Fields = bits.Select(b =>
                {
                    values.TryGetValue(b.Key, out int value);
                    return new TweaksMenu.ExtensionDefault { Cmos = b.Key, Mask = b.Value, FailSafe = value, Optimized = value };
                }).ToList()
            };
        }

        internal static bool Installed(byte[] sys) { return Find(sys) != null; }

        /// <summary>The fields the installed routine sets; empty without one.</summary>
        internal static List<TweaksMenu.ExtensionDefault> Read(byte[] sys)
        {
            var place = Find(sys);
            return place == null ? new List<TweaksMenu.ExtensionDefault>() : place.Fields;
        }

        internal static void Remove(byte[] sys)
        {
            var place = Find(sys);
            if (place == null) return;
            for (int i = 0; i < place.Length; i++) sys[place.At + i] = (byte)(place.Far ? 0xFF : 0);
            Filler.CopyTo(sys, F + place.Site);
            if (place.Far) Filler.CopyTo(sys, F + place.Site + Filler.Length);
        }

        /// <summary>
        /// Installs the routine for these fields, whose two defaults are the same. leftOut: the CMOS indexes it has no room for,
        /// which need records after all. Returns its offset in the system BIOS, or -1 when this BIOS can't have it (nothing changed).
        /// </summary>
        internal static int Install(byte[] sys, byte[] ext, IList<TweaksMenu.ExtensionDefault> fields, out List<int> leftOut)
        {
            leftOut = new List<int>();
            int site = FindSite(sys);
            if (site < 0 || fields.Count == 0 || !sys.Skip(F + site).Take(3).SequenceEqual(Filler)) return -1;
            var left = new SortedDictionary<int, int>(fields.ToDictionary(f => f.Cmos, f => f.Mask));
            var values = fields.Where(f => (f.Optimized & f.Mask) != 0).ToDictionary(f => f.Cmos, f => f.Optimized & f.Mask);
            var free = FreeParts(sys, ext);
            bool twoFillers = sys.Skip(F + site + 3).Take(3).SequenceEqual(Filler);
            int pad = MultiplierPost.PaddingEnd(sys), padEnd = Math.Min(pad, 0x10000 - 0x10);
            while (pad > 0x8000 && sys[pad - 1] == 0xFF) pad--;
            pad = (pad + 0x10 + 15) & ~15;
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
                var set = values.Where(v => left.ContainsKey(v.Key)).ToDictionary(v => v.Key, v => v.Value);
                foreach (var v in set) { list.Add((byte)v.Key); list.Add((byte)v.Value); }
                if (set.Count > 0) list.AddRange(new byte[2]);
                int size = CodeFor(set.Count > 0, false).Length + list.Count;
                int at = free.Where(x => x.Value >= size).Select(x => F + x.Key).DefaultIfEmpty(-1).First();
                if (at < 0 && twoFillers && pad >= 0x8000 && pad + size <= padEnd) at = pad;
                if (at >= 0)
                {
                    bool far = at < F;
                    var code = CodeFor(set.Count > 0, far).Concat(list).ToArray();
                    BitConverter.GetBytes((ushort)(at + code.Length - list.Count)).CopyTo(code, ListAt);
                    string error = Check(code, at, left, set);
                    if (error != null) throw new InvalidOperationException("The routine for the extension's defaults failed its check: " + error);
                    code.CopyTo(sys, at);
                    if (far)
                    {
                        new byte[] { 0x9A, (byte)at, (byte)(at >> 8), 0x00, 0xE0, 0x90 }.CopyTo(sys, F + site);     // call far / nop
                        return at;
                    }
                    sys[F + site] = 0xE8;
                    BitConverter.GetBytes(unchecked((short)(at - F - site - 3))).CopyTo(sys, F + site + 1);
                    return at;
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
        /// Unused zeros of F000 outside the item ranges and the item area: the space in front of E000h first, then the others.
        /// Those are the padding behind a routine, from its return to the first address any code names. Zeros behind a named
        /// address are left alone, they can be a table that the BIOS fills while it starts (the hard disk parameters: MSI K7N2 Delta2
        /// F000:9720, EPoX 8RDA+ F000:A5C0). The zeros behind the calls into awardext (DFI, EPoX) end the code of F000 and stay
        /// as they are, so there the addresses only decide which part is used first.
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
            var behindCalls = new List<KeyValuePair<int, int>>();
            var whole = new KeyValuePair<int, int>();
            for (int i = 8; i < 0xE000;)
            {
                if (sys[F + i] != 0) { i++; continue; }
                int from = i;
                while (i < 0xE000 && sys[F + i] == 0) i++;
                int last = sys[F + from - 1];
                if (i - from < Smallest + 2 * Gap || i > TailStart - Gap || taken(from, i) || last != 0xC3 && last != 0xCB) continue;
                // call far 1000:xxxx / ret
                if (last == 0xC3 && sys[F + from - 2] == 0x10 && sys[F + from - 3] == 0 && sys[F + from - 6] == 0x9A)
                {
                    int begin = from + Gap;
                    if (i - Gap - begin > whole.Value) whole = new KeyValuePair<int, int>(begin, i - Gap - begin);
                    for (int p = begin; p <= i - Gap; p++)
                    {
                        if (p < i - Gap && TweaksMenu.CodeRefs(sys, ext, p, setup).Count == 0) continue;
                        if (p - begin >= Smallest) behindCalls.Add(new KeyValuePair<int, int>(begin, p - begin));
                        begin = p + 1;
                    }
                    continue;
                }
                int end = from;
                while (end < i && !Named(sys, ext, end, setup)) end++;
                if (end - from >= Smallest + 2 * Gap) others.Add(new KeyValuePair<int, int>(from + Gap, end - from - 2 * Gap));
            }
            parts.AddRange(others.OrderByDescending(x => x.Value));
            parts.AddRange(behindCalls.OrderByDescending(x => x.Value));
            if (whole.Value > 0) parts.Add(whole);
            return parts;
        }

        /// <summary>Whether code names this address: as a value, or in an addition or a memory operand.</summary>
        private static bool Named(byte[] sys, byte[] ext, int offset, AwardSetup setup)
        {
            if (TweaksMenu.AreaRefs(sys, ext, offset, setup)) return true;
            foreach (var d in new[] { sys, ext })
                for (int i = 2; d != null && i + 2 < d.Length; i++)
                {
                    if (d[i] != (byte)offset || d[i + 1] != offset >> 8) continue;
                    int op = d[i - 2], x = d[i - 1];
                    if (op == 0x81 && x >= 0xC0) return true;                                          // add/cmp/.. register,address
                    bool memory = (x & 0xC7) == 0x06 || (x & 0xC0) == 0x80;                            // [address] or [register+address]
                    if (memory && (op < 0x40 && (op & 7) < 4 || op >= 0x80 && op <= 0x8F || op == 0xC6 || op == 0xC7 || op >= 0xD0 && op <= 0xD3 ||
                        op == 0xF6 || op == 0xF7 || op == 0xFE || op == 0xFF || op == 0xB6 || op == 0xB7)) return true;
                    if (d == sys && (x == 0x05 || x == 0xB8 || x >= 0xA0 && x <= 0xA3) && !InCall(d, i)) return true;
                }
            return false;
        }

        private static bool InCall(byte[] d, int at)
        {
            return at >= 3 && (d[at - 2] == 0xE8 || d[at - 3] == 0xE8);
        }

        private static bool Zero(byte[] sys, int from, int to)
        {
            for (int i = from; i < to; i++) if (sys[F + i] != 0) return false;
            return true;
        }

        /// <summary>Runs the routine: it must clear exactly these bits and set those values for both kinds of defaults, nothing for another DI, and keep the registers.</summary>
        private static string Check(byte[] code, int at, IDictionary<int, int> bits, IDictionary<int, int> values)
        {
            const uint frame = 0x1000;
            foreach (int di in new[] { 0x13, 0x15, 0xFFFF })
                foreach (byte fill in new byte[] { 0xFF, 0xA5 })
                {
                    var cpu = new X86Cpu { InstructionLimit = 10000 };
                    ushort segment = (ushort)(at < F ? 0xE000 : 0xF000);
                    cpu.Load(segment, (uint)(at & 0xFFFF), code);
                    for (uint i = 0; i < 0x200; i++) cpu.Wr8(frame - 0x80 + i, fill);
                    cpu.S[X86Cpu.CS] = segment;
                    cpu.S[X86Cpu.DS] = cpu.S[X86Cpu.ES] = 0x3000;
                    cpu.S[X86Cpu.SS] = 0;
                    for (int i = 0; i < 8; i++) cpu.R[i] = 0x11110000u + (uint)(0x1234 * i);
                    cpu.R[4] = 0xF00;
                    cpu.R[5] = frame;
                    cpu.R[7] = (uint)di;
                    var before = (uint[])cpu.R.Clone();
                    if (at < F) cpu.Push(0xF000, 16);
                    cpu.Push(0xFFF0, 16);
                    cpu.ExitSegment = 0xF000;
                    cpu.ExitOffset = 0xFFF0;
                    cpu.Ip = (uint)(at & 0xFFFF);
                    try { while (!cpu.Exited && cpu.Count < cpu.InstructionLimit) cpu.Step(); }
                    catch (Exception ex) { return ex.Message; }
                    if (!cpu.Exited) return "it does not end";
                    if (!cpu.R.Take(8).SequenceEqual(before.Take(8))) return "a register changed";
                    for (int i = -0x80; i < 0x180; i++)
                    {
                        int mask = di != 0xFFFF && bits.TryGetValue(i, out int m) ? m : 0;
                        int value = di != 0xFFFF && values.TryGetValue(i, out int v) ? v : 0;
                        if (cpu.Rd8((uint)(frame + i)) != (byte)(fill & ~mask | value)) return string.Format("wrong value for CMOS {0:X2}h", i);
                    }
                }
            return null;
        }
    }
}
