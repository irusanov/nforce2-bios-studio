using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Late register writes without an ISA option ROM: Award's POST dispatcher (system module, E000 half) walks a table of
    /// near task pointers ("mov ax,cs:[di] / inc di / inc di / or ax,ax / jz" with the task number on port 80h). The last
    /// entry points to code in the trailing FF padding of upper E000. Lower E000 can be reused during PCI POST,
    /// so only offline editor data stays there. The stub saves all registers, writes the settings with the
    /// same generated code as the early hook (EarlyHook.BuildBody) and jumps on to the original task. It runs after Setup,
    /// the option ROM scan (139) and final init (148), every cold boot; like the old option ROM, not on S3 resume.
    /// Data referenced by the six bytes before the code ($NL2, dw data offset): "$NFL", version, flags (40h gates, 20h lower guard), upper guard first/check (FFh = none),
    /// dw table slot, dw original entry, group count, then per group dw ISA slot, name length, name, field list
    /// (EarlyHook.Serialize). The settings run in group order.
    /// </summary>
    public static class LateHook
    {
        internal sealed class CapacityException : InvalidOperationException
        {
            internal CapacityException(string message) : base(message) { }
        }

        public enum HookState { Unsupported, Ready, Applied }

        private static readonly byte[] Signature = Encoding.ASCII.GetBytes("$NFL");
        private static readonly byte[] Split = Encoding.ASCII.GetBytes("$NL2");
        private const int Header = 6;
        private const byte Version = 1;
        private const byte GatesFlag = 0x40, LowerGuardFlag = 0x20;
        /// <summary>The linker gap ends where E8POST is ORGed (E000:8000).</summary>
        public const int GapEnd = 0x8000;
        private const int Margin = 0x10;
        internal static readonly byte[] Prologue = { 0x66, 0x60, 0x1E, 0x06, 0x0F, 0xA0, 0x0F, 0xA8, 0x9C, 0xFA };   // pushad / push ds,es,fs,gs / pushf / cli
        internal static readonly byte[] Epilogue = { 0x9D, 0x0F, 0xA9, 0x0F, 0xA1, 0x07, 0x1F, 0x66, 0x61 };          // popf / pop gs,fs,es,ds / popad
        private static readonly byte[] Loop = { 0x2E, 0x8B, 0x05, 0x47, 0x47, 0x0B, 0xC0, 0x74 };                   // mov ax,cs:[di] / inc di x2 / or ax,ax / jz

        /// <summary>The settings of one table option ROM the hook stands in for: its ISA slot and file name are kept so the
        /// tool can show (and edit) them as that ROM again.</summary>
        public sealed class Group
        {
            public ushort Slot;
            public string Name = "";
            public List<NftField> Fields = new List<NftField>();
        }

        public sealed class Info
        {
            public HookState State;
            public string Reason;
            public int Dispatcher = -1;     // E000 offset of the table walk
            public int Table = -1;          // E000 offset of the table holding the last task
            public int FirstTask;           // task number of the table's first entry (CX)
            public int Tasks;               // entries in that table
            public int Slot = -1;           // E000 offset of the last entry
            public int Entry = -1;          // original last task (E000 offset)
            public int Stub = -1, Length;   // installed stub
            public int FreeStart, FreeEnd;  // the gap (without the stub)
            public int GuardFirst = -1, GuardCheck = -1;
            public bool LowerGuard;
            // Keep the serialized groups for the editor even when no POST code is needed.
            public bool MetadataOnly;
            public int Data = -1, DataLength;
            public int CodeStart;
            public int CodeRoom => Math.Max(0, 0x10000 - Margin - CodeStart - Header);
            public bool Relocated => Data >= 0;
            /// <summary>Start of the relocated code with its header.</summary>
            internal int CodeBegin => Stub - Header;
            public List<Group> Groups = new List<Group>();
            public List<NftField> Fields { get { return Groups.SelectMany(g => g.Fields).ToList(); } }

            public int Room { get { return FreeEnd - FreeStart; } }

            public string Describe()
            {
                switch (State)
                {
                    case HookState.Applied:
                        if (MetadataOnly) return "No late writes. Original POST task unchanged.";
                        return string.Format("Applied: {0} setting(s) written before POST task {1:X2}h (stub at E000:{2:X4}h, {3} bytes)",
                            Fields.Count(f => f.Actions.Count != 0), FirstTask + Tasks - 1, Stub, Length);
                    case HookState.Ready:
                        return string.Format("Ready: POST task {0:X2}h at E000:{1:X4}h, {2} bytes free at E000:{3:X4}h",
                            FirstTask + Tasks - 1, Entry, CodeRoom, CodeStart + Header);
                    default:
                        return "Not available: " + Reason;
                }
            }
        }

        // ------------------------------------------------------------------ detection

        /// <summary>sys: the decompressed system BIOS module (E000 half first).</summary>
        public static Info Detect(byte[] sys)
        {
            var info = new Info();
            if (sys == null || sys.Length < 0x10000) { info.Reason = "no system BIOS module"; return info; }
            info.Dispatcher = IndexOf(sys, Loop, 0, 0x10000);
            if (info.Dispatcher < 0) { info.Reason = "the POST task dispatcher was not found"; return info; }
            if (IndexOf(sys, Loop, info.Dispatcher + 1, 0x10000) >= 0) { info.Reason = "more than one POST task dispatcher"; return info; }

            // Callers: mov cx,first / mov di,table / call dispatcher (just before the loop)
            for (int i = 0; i + 9 <= 0x10000; i++)
            {
                if (sys[i] != 0xB9 || sys[i + 3] != 0xBF || sys[i + 6] != 0xE8) continue;
                int target = (i + 9 + (short)ReadU16(sys, i + 7)) & 0xFFFF;
                if (target > info.Dispatcher || info.Dispatcher - target > 0x30) continue;
                int table = ReadU16(sys, i + 4), first = ReadU16(sys, i + 1);
                int n = 0;
                while (table + 2 * n + 2 <= 0x10000 && ReadU16(sys, table + 2 * n) != 0) n++;
                if (n < 2 || table + 2 * n + 2 > 0x10000) continue;
                if (info.Table < 0 || first + n > info.FirstTask + info.Tasks)
                {
                    info.Table = table; info.FirstTask = first; info.Tasks = n;
                }
            }
            if (info.Table < 0) { info.Reason = "the POST task table was not found"; return info; }
            info.Slot = info.Table + 2 * (info.Tasks - 1);
            int entry = ReadU16(sys, info.Slot);

            if (entry >= GapEnd + Header && Matches(sys, entry - Header, Split))
            {
                int data = ReadU16(sys, entry - 2);
                if (data < 0x1000 || data >= GapEnd || !ReadStub(sys, entry, info, data))
                {
                    info.Reason = "damaged upper E000 late hook";
                    return info;
                }
                info.Stub = entry;
                FindGap(sys, info, data);
                info.State = HookState.Applied;
                return info;
            }
            if (entry >= GapEnd && Matches(sys, entry, Prologue))
            {
                info.Reason = "unrecognized final POST hook";
                return info;
            }
            if (entry < GapEnd && Matches(sys, entry, Prologue))
            {
                if (!ReadStub(sys, entry, info))
                {
                    info.Reason = string.Format("the last POST task points to E000:{0:X4}h, which holds a damaged late hook", entry);
                    return info;
                }
                info.Stub = entry;
                FindGap(sys, info, entry);
                info.State = HookState.Applied;
                return info;
            }
            info.Entry = entry;
            if (entry < GapEnd) { info.Reason = string.Format("the last POST task (E000:{0:X4}h) is below E000:8000h", entry); return info; }
            // An empty carrier has no dispatcher reference. Verify the complete
            // serialized block and its canonical position before claiming it.
            for (int p = GapEnd - Margin - 16; p >= 0x1000; p -= 16)
            {
                if (!Matches(sys, p, Prologue)) continue;
                var candidate = new Info { Slot = info.Slot };
                if (!ReadStub(sys, p, candidate) || candidate.Entry != entry ||
                    p != ((GapEnd - Margin - candidate.Length) & ~15) ||
                    candidate.Fields.Any(f => f.Actions.Count != 0)) continue;
                info.Stub = p;
                info.Length = candidate.Length;
                info.Groups = candidate.Groups;
                info.LowerGuard = candidate.LowerGuard;
                info.MetadataOnly = true;
                info.State = HookState.Applied;
                FindGap(sys, info, p);
                return info;
            }
            FindGap(sys, info, -1);
            if (info.Room < 0x100) { info.Reason = "no free space below E000:8000h"; return info; }
            info.State = HookState.Ready;
            return info;
        }

        private static void FindGap(byte[] sys, Info info, int stub)
        {
            int top = info.Relocated ? info.Stub - Header : MultiplierPost.PaddingEnd(sys);
            while (top > GapEnd && sys[top - 1] == 0xFF) top--;
            info.CodeStart = (top + Margin + 15) & ~15;
            int end = GapEnd;
            if (stub >= 0) end = stub;   // the stub sits at the top of the gap
            int e = end;
            while (e > 0x1000 && sys[e - 1] == 0) e--;
            info.FreeStart = (e + Margin + 15) & ~15;
            info.FreeEnd = (stub >= 0 ? GapEnd : end) - Margin;
            if (info.FreeEnd < info.FreeStart) info.FreeEnd = info.FreeStart;
        }

        private static bool ReadStub(byte[] sys, int stub, Info info, int data = -1)
        {
            for (int d = data >= 0 ? data : stub + Prologue.Length; d + 12 <= GapEnd && (data < 0 || d == data); d++)
            {
                if (!Matches(sys, d, Signature)) continue;
                try
                {
                    int p = d + 4;
                    if (sys[p++] != Version) return false;
                    byte flags = sys[p++];
                    int gf = sys[p++], gc = sys[p++];
                    int slot = ReadU16(sys, p), entry = ReadU16(sys, p + 2);
                    p += 4;
                    if (slot != info.Slot) return false;
                    int count = sys[p++];
                    var groups = new List<Group>();
                    for (int g = 0; g < count; g++)
                    {
                        var grp = new Group { Slot = ReadU16(sys, p) };
                        int len = sys[p + 2];
                        grp.Name = Encoding.ASCII.GetString(sys, p + 3, len);
                        p += 3 + len;
                        grp.Fields = EarlyHook.Deserialize(sys, ref p, (flags & GatesFlag) != 0);
                        foreach (var f in grp.Fields) f.Early = false;
                        groups.Add(grp);
                    }
                    int guardFirst = gf == 0xFF ? -1 : gf, guardCheck = gc == 0xFF ? -1 : gc;
                    bool lower = (flags & LowerGuardFlag) != 0;
                    byte[] built = Build(stub, entry, info.Slot, groups, guardFirst, guardCheck, lower);
                    if (data >= 0)
                    {
                        int n = p - data, code = built.Length - n;
                        if (entry < GapEnd || entry >= stub - Header || (stub - Header) % 16 != 0 ||
                            stub + code > 0x10000 - Margin || data != ((GapEnd - Margin - n) & ~15) ||
                            !Matches(sys, stub, built.Take(code).ToArray()) ||
                            !Matches(sys, data, built.Skip(code).ToArray())) return false;
                        info.Data = data;
                        info.DataLength = n;
                        info.Length = code;
                    }
                    else
                    {
                        if (stub + built.Length > GapEnd || !Matches(sys, stub, built)) return false;
                        info.Length = built.Length;
                    }
                    info.Entry = entry;
                    info.Groups = groups;
                    info.GuardFirst = guardFirst;
                    info.GuardCheck = guardCheck;
                    info.LowerGuard = lower;
                    return true;
                }
                catch (ArgumentException) { return false; }
                catch (IndexOutOfRangeException) { return false; }
            }
            return false;
        }

        // ------------------------------------------------------------------ apply / remove

        /// <summary>
        /// Installs the late writes into sys (in place). Takes off an installed late hook first. Emulator-checked; throws
        /// and leaves sys unchanged on failure. An empty list just removes the hook.
        /// </summary>
        public static List<string> Apply(byte[] sys, IList<NftField> fields, int guardFirst = -1, int guardCheck = -1)
        {
            return Apply(sys, new[] { new Group { Fields = fields.ToList() } }, guardFirst, guardCheck);
        }

        /// <summary>As Apply, for several table ROMs' settings (run in the given order). Empty groups are kept (no code).</summary>
        public static List<string> Apply(byte[] sys, IList<Group> groups, int guardFirst = -1, int guardCheck = -1)
        {
            // A setting without register writes (only a CMOS value for Setup) is kept in the data, but needs no code
            var fields = groups.SelectMany(g => g.Fields).Where(f => f.Actions.Count > 0).ToList();
            var log = new List<string>();
            byte[] original = (byte[])sys.Clone();
            var info = Detect(sys);
            if (info.State == HookState.Applied) { log.AddRange(Remove(sys)); info = Detect(sys); }
            if (groups.Count == 0) return log;
            if (info.State != HookState.Ready)
            {
                Buffer.BlockCopy(original, 0, sys, 0, sys.Length);
                throw new InvalidOperationException("Late register writes: " + info.Reason);
            }
            if (!fields.Any(f => f.NeedsUpper)) guardFirst = guardCheck = -1;
            var errors = EarlyHook.Validate(fields, guardFirst, guardCheck).Select(e => e.Replace("early", "late").Replace("Early", "Late")).ToList();
            if (errors.Count > 0)
            {
                Buffer.BlockCopy(original, 0, sys, 0, sys.Length);
                throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
            }

            if (groups.Count > 255 || groups.Any(g => Encoding.ASCII.GetByteCount(g.Name ?? "") > 64))
            {
                Buffer.BlockCopy(original, 0, sys, 0, sys.Length);
                throw new InvalidOperationException("Late register writes: too many option ROMs or a name too long.");
            }
            var copy = groups.Select(g => new Group { Slot = g.Slot, Name = g.Name ?? "", Fields = g.Fields.Select(f => { var c = f.Clone(); c.Early = false; return c; }).ToList() }).ToList();
            var list = copy.SelectMany(g => g.Fields).Where(f => f.Actions.Count > 0).ToList();
            // Leave no executable dependency on lower E000. The legacy empty
            // carrier remains byte-identical and never redirects the dispatcher.
            int stub = info.CodeStart + Header;
            int code;
            byte[] built = Build(stub, info.Entry, info.Slot, copy, guardFirst, guardCheck, true, out code);
            if (list.Count == 0) code = 0;
            int data = (GapEnd - Margin - (built.Length - code)) & ~15;
            if (data < info.FreeStart || code > info.CodeRoom || (code > 0 && info.Entry >= info.CodeStart))
            {
                Buffer.BlockCopy(original, 0, sys, 0, sys.Length);
                throw new CapacityException(string.Format(
                    "Late writes need {0} executable bytes in upper E000 and {1} data bytes below 8000h. Available: {2} and {3}.",
                    code, built.Length - code, info.CodeRoom, info.Room));
            }
            if (code == 0)
            {
                built = Build(data, info.Entry, info.Slot, copy, guardFirst, guardCheck, true);
                Buffer.BlockCopy(built, 0, sys, data, built.Length);
                log.Add("No late register writes. Retained the editor data without redirecting POST.");
                return log;
            }
            Buffer.BlockCopy(built, code, sys, data, built.Length - code);
            Buffer.BlockCopy(Split, 0, sys, stub - Header, Split.Length);
            WriteU16(sys, stub - 2, (ushort)data);
            Buffer.BlockCopy(built, 0, sys, stub, code);
            WriteU16(sys, info.Slot, (ushort)stub);
            log.Add(string.Format("Late register writes: POST task {0:X2}h (E000:{1:X4}h) now runs E000:{2:X4}h first", info.FirstTask + info.Tasks - 1, info.Entry, stub));
            log.Add(string.Format("Late register writes: {0} bytes of code for {1} settings ({2} bytes left)", code, list.Count, info.CodeRoom - code));

            string error = Check(sys, stub, info.Entry, list, log, guardFirst, guardCheck);
            if (error != null)
            {
                Buffer.BlockCopy(original, 0, sys, 0, sys.Length);
                throw new InvalidOperationException("Late register writes check failed, nothing changed: " + error);
            }
            return log;
        }

        /// <summary>Points the last POST task back at its original code and blanks the stub (in place).</summary>
        public static List<string> Remove(byte[] sys)
        {
            var info = Detect(sys);
            if (info.State != HookState.Applied) throw new InvalidOperationException("The late hook is not applied");
            if (info.Relocated)
            {
                Array.Clear(sys, info.Data, info.DataLength);
                for (int i = -Header; i < info.Length; i++) sys[info.Stub + i] = 0xFF;
            }
            else Array.Clear(sys, info.Stub, info.Length);
            WriteU16(sys, info.Slot, (ushort)info.Entry);
            return new List<string> { string.Format("Late register writes removed (POST task back to E000:{0:X4}h)", info.Entry) };
        }

        /// <summary>A copy of sys without the late hook (the same bytes when none is installed).</summary>
        public static byte[] Strip(byte[] sys)
        {
            var copy = (byte[])sys.Clone();
            if (Detect(copy).State == HookState.Applied) Remove(copy);
            return copy;
        }

        /// <summary>Emulator check of the installed hook (Applied info), random cases or just the given CMOS. Null = pass.</summary>
        public static string Check(byte[] sys, Info info, List<string> log, byte[] cmos = null)
        {
            if (info.State != HookState.Applied) return "the late hook is not installed";
            if (info.MetadataOnly) return ReadU16(sys, info.Slot) == info.Entry ? null : "The original POST task changed.";
            return Check(sys, info.Stub, info.Entry, info.Fields.Where(f => f.Actions.Count > 0).ToList(), log, info.GuardFirst, info.GuardCheck, cmos);
        }

        /// <summary>Combined code and data bytes, excluding the split header. Apply checks each area independently.</summary>
        public static int Size(IList<NftField> fields, int guardFirst = -1, int guardCheck = -1)
        {
            if (!fields.Any(f => f.NeedsUpper)) guardFirst = guardCheck = -1;
            return Build(0, 0x8800, 0x8DAB, new[] { new Group { Name = "NF2_OROM_TABLE.BIN", Fields = fields.ToList() } }, guardFirst, guardCheck, true).Length;
        }

        private static byte[] Build(int stub, int entry, int slot, IList<Group> groups, int guardFirst, int guardCheck, bool lowerGuard)
            => Build(stub, entry, slot, groups, guardFirst, guardCheck, lowerGuard, out _);

        private static byte[] Build(int stub, int entry, int slot, IList<Group> groups, int guardFirst, int guardCheck, bool lowerGuard, out int codeLength)
        {
            var all = groups.SelectMany(g => g.Fields).ToList();
            var fields = all.Where(f => f.Actions.Count > 0).ToList();
            var b = new List<byte>(Prologue);
            b.AddRange(EarlyHook.BuildBody(fields, guardFirst, guardCheck, false, lowerGuard));
            b.AddRange(Epilogue);
            b.Add(0xE9);
            b.AddRange(BitConverter.GetBytes((ushort)((entry - (stub + b.Count + 2)) & 0xFFFF)));   // jmp original task
            codeLength = b.Count;
            b.AddRange(Signature);
            b.Add(Version);
            bool gated = all.Any(f => f.Gates.Count > 0);
            b.Add((byte)((gated ? GatesFlag : 0) | (lowerGuard ? LowerGuardFlag : 0)));
            b.Add(guardFirst < 0 ? (byte)0xFF : (byte)guardFirst);
            b.Add(guardCheck < 0 ? (byte)0xFF : (byte)guardCheck);
            b.AddRange(BitConverter.GetBytes((ushort)slot));
            b.AddRange(BitConverter.GetBytes((ushort)entry));
            b.Add((byte)groups.Count);
            foreach (var g in groups)
            {
                byte[] name = Encoding.ASCII.GetBytes(g.Name ?? "");
                b.AddRange(BitConverter.GetBytes(g.Slot));
                b.Add((byte)name.Length);
                b.AddRange(name);
                b.AddRange(EarlyHook.Serialize(g.Fields, gated));
            }
            return b.ToArray();
        }

        // ------------------------------------------------------------------ emulator check

        private sealed class CheckBus : IX86Bus
        {
            public byte[] Cmos = new byte[256];
            public byte LastIndex;
            public uint Address;
            public readonly Dictionary<uint, uint> Pci = new Dictionary<uint, uint>();
            public readonly List<uint> Writes = new List<uint>();
            public string Bad;

            public uint PortIn(ushort port, int size)
            {
                if (port == 0x73) return Cmos[LastIndex];
                if (port == 0xCFC && size == 32) { uint v; return Pci.TryGetValue(Address, out v) ? v : 0u; }
                Bad = Bad ?? string.Format("read port {0:X}h", port);
                return 0;
            }

            public void PortOut(ushort port, int size, uint value)
            {
                if (port == 0x72) LastIndex = (byte)value;
                else if (port == 0xCF8 && size == 32) Address = value;
                else if (port == 0xCFC && size == 32) { Pci[Address] = value; Writes.Add(Address); }
                else Bad = Bad ?? string.Format("wrote port {0:X}h", port);
            }

            public bool HandleInterrupt(X86Cpu cpu, byte vector) { Bad = Bad ?? "interrupt"; return false; }
        }

        /// <summary>
        /// Runs the stub from the dispatcher's call to the original task with random CMOS, PCI, registers and flags
        /// (1000 cases): writes must match EarlyHook.Model and every register, segment, ESP, flag and the stack contents
        /// above ESP must be as they were. Returns null when all pass.
        /// </summary>
        internal static string Check(byte[] sys, int stub, int entry, List<NftField> fields, List<string> log, int guardFirst, int guardCheck,
            byte[] savedCmos = null)
        {
            var rnd = new Random(17);
            int failures = 0, cases = savedCmos == null ? 1000 : 1;
            string first = null;
            var addrs = fields.SelectMany(f => f.Actions.Select(a => a.PciAddress)).Distinct().ToList();
            var idx = fields.Select(f => (int)f.CmosIndex).Distinct().ToList();
            var gates = fields.SelectMany(f => f.Gates).ToList();
            byte[] blockE = new byte[0x10000], blockF = new byte[0x10000];
            Buffer.BlockCopy(sys, 0, blockE, 0, 0x10000);
            if (sys.Length >= 0x20000) Buffer.BlockCopy(sys, 0x10000, blockF, 0, 0x10000);

            for (int t = 0; t < cases; t++)
            {
                var bus = new CheckBus();
                rnd.NextBytes(bus.Cmos);
                foreach (int i in idx) if (rnd.Next(4) == 0) bus.Cmos[i] = 0;
                foreach (var g in gates)
                {
                    if (rnd.Next(2) == 0) continue;
                    int sh = 0;
                    while (sh < 16 && (g.ParentMask & (1 << sh)) == 0) sh++;
                    int v = Math.Max(0, g.Value + rnd.Next(3) - 1) << sh;
                    int raw = (bus.Cmos[g.ParentIndex] | bus.Cmos[(g.ParentIndex + 1) & 0xFF] << 8) & ~g.ParentMask | v & g.ParentMask;
                    bus.Cmos[g.ParentIndex] = (byte)raw;
                    bus.Cmos[(g.ParentIndex + 1) & 0xFF] = (byte)(raw >> 8);
                }
                if (rnd.Next(4) != 0) UpperCmos.SetChecksum(bus.Cmos, EarlyHook.LowerFirst, EarlyHook.LowerCheck);
                if (guardFirst >= 0 && rnd.Next(4) != 0) UpperCmos.SetChecksum(bus.Cmos, guardFirst, guardCheck);
                if (savedCmos != null) Array.Copy(savedCmos, bus.Cmos, Math.Min(256, savedCmos.Length));
                foreach (uint a in addrs) bus.Pci[a] = NextU32(rnd);
                var expect = new Dictionary<uint, uint>(bus.Pci);
                var expWrites = new List<uint>();
                EarlyHook.Model(fields, i => bus.Cmos[i], expect, expWrites, guardFirst, guardCheck, true);

                var cpu = new X86Cpu { Bus = bus, ExitSegment = 0xE000, ExitOffset = entry };
                cpu.Load(0xE000, 0, blockE);
                cpu.Load(0xF000, 0, blockF);
                for (int r = 0; r < 8; r++) cpu.R[r] = NextU32(rnd);
                cpu.R[4] = (uint)(0x6000 + 2 * rnd.Next(0x800));   // a POST stack in segment 0
                for (int r = 0; r < 6; r++) cpu.S[r] = (ushort)rnd.Next(0x10000);
                cpu.S[X86Cpu.CS] = 0xE000;
                cpu.S[X86Cpu.SS] = 0;
                cpu.Flags = 2 | (uint)(rnd.Next(2) * 0x200) | (uint)(rnd.Next(2) * 0x400) | (uint)(rnd.Next(2) * X86Cpu.CF);
                for (int k = 0; k < 16; k++) cpu.Wr8((uint)(cpu.R[4] + k), (byte)rnd.Next(256));   // the dispatcher's frame
                byte[] frame = Enumerable.Range(0, 16).Select(k => cpu.Rd8((uint)(cpu.R[4] + k))).ToArray();
                uint[] before = (uint[])cpu.R.Clone();
                ushort[] segs = (ushort[])cpu.S.Clone();
                uint flags = cpu.Flags;
                cpu.Ip = (uint)stub;

                string why = null;
                try
                {
                    for (int n = 0; n < 400000 && !cpu.Exited; n++) cpu.Step();
                    if (!cpu.Exited) why = "did not reach the original POST task";
                    else if (bus.Bad != null) why = bus.Bad;
                    else if (!cpu.R.SequenceEqual(before)) why = "changed a register";
                    else if (!cpu.S.SequenceEqual(segs)) why = "changed a segment register";
                    else if ((cpu.Flags & 0xFD5) != (flags & 0xFD5)) why = "changed the flags";
                    else if (Enumerable.Range(0, 16).Any(k => cpu.Rd8((uint)(before[4] + k)) != frame[k])) why = "changed the caller's stack";
                    else if (!bus.Writes.SequenceEqual(expWrites)) why = "wrote different registers";
                    else if (addrs.Any(a => bus.Pci[a] != expect[a])) why = "wrote different values";
                }
                catch (EmuFault ex) { why = ex.Message; }

                if (why != null)
                {
                    failures++;
                    if (first == null) first = why;
                }
            }
            log.Add(string.Format("Late register writes check: {0} emulated cases, {1} failures", cases, failures));
            return failures == 0 ? null : first;
        }

        // ------------------------------------------------------------------ helpers

        private static uint NextU32(Random r) { return (uint)r.Next(0x10000) << 16 | (uint)r.Next(0x10000); }
        private static ushort ReadU16(byte[] d, int o) { return (ushort)(d[o] | d[o + 1] << 8); }
        private static void WriteU16(byte[] d, int o, ushort v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }

        private static bool Matches(byte[] d, int o, byte[] pat)
        {
            if (o < 0 || o + pat.Length > d.Length) return false;
            for (int i = 0; i < pat.Length; i++) if (d[o + i] != pat[i]) return false;
            return true;
        }

        private static int IndexOf(byte[] d, byte[] pat, int from, int end)
        {
            for (int i = from; i + pat.Length <= end; i++) if (Matches(d, i, pat)) return i;
            return -1;
        }
    }
}
