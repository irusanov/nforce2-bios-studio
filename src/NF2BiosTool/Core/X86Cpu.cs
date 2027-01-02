using System;
using System.Collections.Generic;

namespace NF2BiosTool.Core
{
    /// <summary>Raised when the emulated program cannot continue (bad opcode, divide error, ...).</summary>
    public class EmuFault : Exception
    {
        public EmuFault(string message) : base(message) { }
    }

    /// <summary>A jump to itself: the program waits for something that never comes here, such as a reset.</summary>
    public sealed class EndlessLoop : EmuFault
    {
        public EndlessLoop(string message) : base(message) { }
    }

    /// <summary>What the CPU needs from the machine around it.</summary>
    public interface IX86Bus
    {
        uint PortIn(ushort port, int size);
        void PortOut(ushort port, int size, uint value);

        /// <summary>
        /// Called for INT n when the vector still points at the machine's own stub.
        /// Return true when the machine handled it (the CPU then continues after the INT).
        /// </summary>
        bool HandleInterrupt(X86Cpu cpu, byte vector);
    }

    /// <summary>
    /// Real mode x86 interpreter (8086 up to the 386 integer instructions, no protected mode,
    /// no FPU). Enough to run legacy option ROMs. Memory is a flat 1 MB + HMA array.
    /// </summary>
    public sealed class X86Cpu
    {
        public const int ES = 0, CS = 1, SS = 2, DS = 3, FS = 4, GS = 5;
        public const uint CF = 0x001, PF = 0x004, AF = 0x010, ZF = 0x040, SF = 0x080,
                          TF = 0x100, IF = 0x200, DF = 0x400, OF = 0x800;

        public readonly byte[] Mem;

        /// <summary>Optional flash image mapped just below 4 GB (reached with 32-bit addressing).</summary>
        public byte[] Flash;

        /// <summary>Gets the writes to the flash (offset, value) as a chip does, which takes commands. Without it a write just stores the byte.</summary>
        public Action<uint, byte> FlashCommand;
        /// <summary>A write to E0000h-FFFFFh, the BIOS's copy of itself. Returns false to leave the memory as it is.</summary>
        public Func<uint, byte, bool> ShadowWrite { get; set; }

        /// <summary>
        /// The flash service of older MSI boards (K7N2 Delta-L, Delta-ILSR): "out 442Eh,al" raises an SMI that reads 16 bytes of the
        /// flash chip at ESI into EAX, ECX, EDX, EBX (28h) or writes EBX, ECX, EDX, ESI to EDI (2Fh, DX comes in the
        /// upper half of EAX) or ECX bytes of memory at ESI (2Dh). 29h prepares a write. Carry means it failed. Their setup
        /// writes the ROMSIP table back with it on Save and Exit, and tries again until the chip holds it.
        /// </summary>
        public void FlashService(ushort port, uint value)
        {
            if (port != 0x442E || Flash == null) return;
            byte command = (byte)value;
            if (command >= 0x28 && command <= 0x2F) Flags &= ~CF;
            if (command != 0x28 && command != 0x2D && command != 0x2F) return;
            uint at = (command == 0x28 ? R[6] : R[7]) & 0xFFFFFFF0u;
            if (at < (uint)-Flash.Length) return;
            int p = (int)(at - (uint)-Flash.Length);
            if (command == 0x28)
            {
                R[0] = BitConverter.ToUInt32(Flash, p);
                R[1] = BitConverter.ToUInt32(Flash, p + 4);
                R[2] = BitConverter.ToUInt32(Flash, p + 8);
                R[3] = BitConverter.ToUInt32(Flash, p + 12);
                return;
            }
            if (command == 0x2D)
            {
                for (uint i = 0; i < R[1] && p + i < Flash.Length; i++) Flash[p + i] = Rd8(R[6] + i);
                return;
            }
            BitConverter.GetBytes(R[3]).CopyTo(Flash, p);
            BitConverter.GetBytes(R[1]).CopyTo(Flash, p + 4);
            BitConverter.GetBytes(R[2] & 0xFFFF0000 | R[0] >> 16).CopyTo(Flash, p + 8);
            BitConverter.GetBytes(R[6]).CopyTo(Flash, p + 12);
        }

        /// <summary>Model-specific registers (RDMSR/WRMSR); missing ones read 0.</summary>
        public readonly Dictionary<uint, ulong> Msr = new Dictionary<uint, ulong>();

        public X86Cpu() : this(0x110000) { }

        /// <summary>memory: RAM size from address 0. Above 0x110000, addresses past it fault instead of wrapping at 1 MB.</summary>
        public X86Cpu(int memory)
        {
            Mem = new byte[memory];
        }
        public readonly uint[] R = new uint[8];       // EAX ECX EDX EBX ESP EBP ESI EDI
        public readonly ushort[] S = new ushort[6];   // ES CS SS DS FS GS
        public uint Ip;
        public uint Flags = 2;
        public long Count;
        public long InstructionLimit = long.MaxValue;
        public bool Halted;
        public IX86Bus Bus;

        /// <summary>
        /// Lets a program enter protected mode and leave it at once, as BIOS code does to lift the 64 KB segment limits.
        /// There are no limits here, so only the instructions have to pass: LGDT, LIDT and MOV CR0.
        /// </summary>
        public bool SegmentLimitSwitch;
        private uint control0;
        private readonly uint[] control = new uint[5];

        /// <summary>
        /// With SegmentLimitSwitch: a segment register loaded in protected mode takes its base from the GDT and keeps it in real mode until
        /// it is loaded again ("big real mode"), and SMSW works. Without it a selector counts as a real-mode segment.
        /// </summary>
        public bool DescriptorBases;
        private uint gdt;
        private readonly bool[] based = new bool[6];
        private readonly uint[] bases = new uint[6];

        private uint Base(int seg) { return based[seg] ? bases[seg] : (uint)S[seg] << 4; }

        /// <summary>After every load of a segment register by an instruction.</summary>
        private void Loaded(int seg)
        {
            if (!DescriptorBases) return;
            based[seg] = (control0 & 1) != 0;
            if (!based[seg]) return;
            uint d = gdt + (uint)(S[seg] & ~7);
            bases[seg] = (uint)(Rd8(d + 2) | Rd8(d + 3) << 8 | Rd8(d + 4) << 16 | Rd8(d + 7) << 24);
        }

        public bool ProtectedMode { get { return (control0 & 1) != 0; } }

        /// <summary>Real-mode segments again in every register, as after a jump out of a program that was stopped halfway.</summary>
        public void LeaveProtectedMode()
        {
            control0 &= ~1u;
            Array.Clear(based, 0, based.Length);
        }

        /// <summary>What CPUID gives for a function (EAX, EBX, ECX, EDX), null = an Intel processor without functions.</summary>
        public Func<uint, uint[]> Identity;
        /// <summary>What RDTSC gives, null = the instruction count.</summary>
        public Func<ulong> TimeStamp;
        /// <summary>Memory past the array reads 0 and ignores writes, instead of a fault. BIOS code waits for some bits of USB controllers to become 0.</summary>
        public bool OpenBus;

        /// <summary>
        /// With OpenBus: the size of the RAM, when it is more than the array. The rest takes space only where a program stores something
        /// in it, so that BIOS code can find and test a normal amount of memory.
        /// </summary>
        public uint Ram;
        private readonly Dictionary<uint, byte[]> pages = new Dictionary<uint, byte[]>();

        /// <summary>
        /// An FPU for the few things a BIOS does with it: the test whether there is one, and 64-bit integers added, multiplied and divided.
        /// Other FPU instructions do nothing.
        /// </summary>
        public bool Coprocessor;
        private readonly double[] fpu = new double[8];
        private int fpuTop;

        /// <summary>CS:IP the machine treats as "the caller got control back".</summary>
        public int ExitSegment = -1, ExitOffset = -1;
        public bool Exited;

        public const ushort StubSegment = 0xF000, StubOffset = 0xFF53;   // IRET stub for default vectors

        // Recent instruction addresses, for fault reports
        private readonly uint[] ring = new uint[16];
        private int ringPos;

        // Decode state of the instruction in flight
        private int segOverride;
        private bool op32, ad32;
        private int repMode;          // 0 none, 1 = F3, 2 = F2
        private uint startIp;

        private int mMod, mReg, mRm;
        private uint mOff;
        private int mSeg;

        public static readonly string[] RegNames16 = { "AX", "CX", "DX", "BX", "SP", "BP", "SI", "DI" };
        public static readonly string[] SegNames = { "ES", "CS", "SS", "DS", "FS", "GS" };

        // ------------------------------------------------------------------ memory

        public static uint Linear(ushort seg, uint off)
        {
            return ((uint)seg << 4) + off;
        }

        private int Wrap(uint lin)
        {
            if (lin >= (uint)Mem.Length)
            {
                if (Mem.Length > 0x110000) throw new EmuFault(string.Format("Access to unmapped address {0:X8} at {1:X4}:{2:X4}", lin, S[CS], startIp));
                lin &= 0xFFFFF;
            }
            return (int)lin;
        }

        public byte Rd8(uint lin)
        {
            if (Flash != null && lin >= (uint)-Flash.Length) return Flash[lin - (uint)-Flash.Length];
            if (OpenBus && lin >= (uint)Mem.Length)
            {
                byte[] page;
                return lin < Ram && pages.TryGetValue(lin >> 16, out page) ? page[lin & 0xFFFF] : (byte)0;
            }
            return Mem[Wrap(lin)];
        }

        public void Wr8(uint lin, byte v)
        {
            if (Flash != null && lin >= (uint)-Flash.Length)
            {
                uint at = lin - (uint)-Flash.Length;
                if (FlashCommand != null) FlashCommand(at, v); else Flash[at] = v;
                return;
            }
            if (OpenBus && lin >= (uint)Mem.Length)
            {
                byte[] page;
                if (lin >= Ram || !pages.TryGetValue(lin >> 16, out page) && v == 0) return;
                if (page == null) page = pages[lin >> 16] = new byte[0x10000];
                page[lin & 0xFFFF] = v;
                return;
            }
            if ((lin & 0xFFFE0000) == 0xE0000 && ShadowWrite != null && !ShadowWrite(lin, v)) return;
            Mem[Wrap(lin)] = v;
        }

        public uint ReadMem(int seg, uint off, int size)
        {
            uint lin = Base(seg) + off;
            switch (size)
            {
                case 8: return Rd8(lin);
                case 16: return (uint)(Rd8(lin) | Rd8(lin + 1) << 8);
                default: return (uint)(Rd8(lin) | Rd8(lin + 1) << 8 | Rd8(lin + 2) << 16 | Rd8(lin + 3) << 24);
            }
        }

        public void WriteMem(int seg, uint off, int size, uint v)
        {
            uint lin = Base(seg) + off;
            Wr8(lin, (byte)v);
            if (size >= 16) Wr8(lin + 1, (byte)(v >> 8));
            if (size >= 32) { Wr8(lin + 2, (byte)(v >> 16)); Wr8(lin + 3, (byte)(v >> 24)); }
        }

        public void Load(ushort seg, uint off, byte[] data)
        {
            uint lin = Linear(seg, off);
            for (int i = 0; i < data.Length; i++) Wr8(lin + (uint)i, data[i]);
        }

        // ------------------------------------------------------------------ registers

        public uint GetReg(int idx, int size)
        {
            switch (size)
            {
                case 8: return idx < 4 ? R[idx] & 0xFF : (R[idx - 4] >> 8) & 0xFF;
                case 16: return R[idx] & 0xFFFF;
                default: return R[idx];
            }
        }

        public void SetReg(int idx, int size, uint v)
        {
            switch (size)
            {
                case 8:
                    if (idx < 4) R[idx] = (R[idx] & 0xFFFFFF00) | (v & 0xFF);
                    else R[idx - 4] = (R[idx - 4] & 0xFFFF00FF) | ((v & 0xFF) << 8);
                    break;
                case 16: R[idx] = (R[idx] & 0xFFFF0000) | (v & 0xFFFF); break;
                default: R[idx] = v; break;
            }
        }

        public ushort AX { get { return (ushort)R[0]; } set { R[0] = (R[0] & 0xFFFF0000) | value; } }
        public byte AL { get { return (byte)R[0]; } set { R[0] = (R[0] & 0xFFFFFF00) | value; } }
        public byte AH { get { return (byte)(R[0] >> 8); } set { R[0] = (R[0] & 0xFFFF00FF) | ((uint)value << 8); } }
        public ushort BX { get { return (ushort)R[3]; } set { R[3] = (R[3] & 0xFFFF0000) | value; } }
        public byte BL { get { return (byte)R[3]; } }
        public byte BH { get { return (byte)(R[3] >> 8); } }
        public ushort CX { get { return (ushort)R[1]; } set { R[1] = (R[1] & 0xFFFF0000) | value; } }
        public ushort DX { get { return (ushort)R[2]; } set { R[2] = (R[2] & 0xFFFF0000) | value; } }
        public ushort SI { get { return (ushort)R[6]; } }
        public ushort DI { get { return (ushort)R[7]; } }
        public ushort BP { get { return (ushort)R[5]; } }
        public ushort SP { get { return (ushort)R[4]; } }

        public void SetCarry(bool c) { Flags = c ? Flags | CF : Flags & ~CF; }
        public void SetZero(bool z) { Flags = z ? Flags | ZF : Flags & ~ZF; }

        public void Push(uint v, int size)
        {
            int bytes = size / 8;
            ushort sp = (ushort)(R[4] - bytes);
            R[4] = (R[4] & 0xFFFF0000) | sp;
            WriteMem(SS, sp, size, v);
        }

        public uint Pop(int size)
        {
            ushort sp = (ushort)R[4];
            uint v = ReadMem(SS, sp, size);
            R[4] = (R[4] & 0xFFFF0000) | (ushort)(sp + size / 8);
            return v;
        }

        // ------------------------------------------------------------------ fetch

        private byte Fetch8()
        {
            byte b = Rd8(Base(CS) + (Ip & 0xFFFF));
            Ip = (Ip + 1) & 0xFFFF;
            return b;
        }

        private uint Fetch16() { uint lo = Fetch8(); return lo | (uint)Fetch8() << 8; }
        private uint Fetch32() { uint lo = Fetch16(); uint hi = Fetch16(); return lo | hi << 16; }
        private uint FetchSz(int size) { return size == 8 ? Fetch8() : size == 16 ? Fetch16() : Fetch32(); }

        private static uint SignExt8(uint v) { return (uint)(int)(sbyte)v; }

        private uint ImmSigned8(int size)
        {
            uint v = SignExt8(Fetch8());
            return size == 16 ? v & 0xFFFF : v;
        }

        // ------------------------------------------------------------------ ModRM

        private void DecodeModrm(bool addr32)
        {
            byte m = Fetch8();
            mMod = m >> 6;
            mReg = (m >> 3) & 7;
            mRm = m & 7;
            if (mMod == 3) return;

            int defSeg = DS;
            uint off;
            if (!addr32)
            {
                switch (mRm)
                {
                    case 0: off = R[3] + R[6]; break;
                    case 1: off = R[3] + R[7]; break;
                    case 2: off = R[5] + R[6]; defSeg = SS; break;
                    case 3: off = R[5] + R[7]; defSeg = SS; break;
                    case 4: off = R[6]; break;
                    case 5: off = R[7]; break;
                    case 6: off = R[5]; defSeg = SS; break;
                    default: off = R[3]; break;
                }
                if (mMod == 0 && mRm == 6) { off = Fetch16(); defSeg = DS; }
                else if (mMod == 1) off += SignExt8(Fetch8());
                else if (mMod == 2) off += Fetch16();
                off &= 0xFFFF;
            }
            else
            {
                if (mRm == 4)
                {
                    byte sib = Fetch8();
                    int scale = sib >> 6, index = (sib >> 3) & 7, bas = sib & 7;
                    off = 0;
                    if (index != 4) off = R[index] << scale;
                    if (bas == 5 && mMod == 0) off += Fetch32();
                    else
                    {
                        off += R[bas];
                        if (bas == 4 || bas == 5) defSeg = SS;
                    }
                }
                else if (mRm == 5 && mMod == 0)
                {
                    off = Fetch32();
                }
                else
                {
                    off = R[mRm];
                    if (mRm == 5) defSeg = SS;
                }
                if (mMod == 1) off += SignExt8(Fetch8());
                else if (mMod == 2) off += Fetch32();
            }

            mOff = off;
            mSeg = segOverride >= 0 ? segOverride : defSeg;
        }

        private uint ReadRM(int size)
        {
            return mMod == 3 ? GetReg(mRm, size) : ReadMem(mSeg, mOff, size);
        }

        private void WriteRM(int size, uint v)
        {
            if (mMod == 3) SetReg(mRm, size, v);
            else WriteMem(mSeg, mOff, size, v);
        }

        // ------------------------------------------------------------------ flags / ALU

        private static uint Mask(int size) { return size == 8 ? 0xFFu : size == 16 ? 0xFFFFu : 0xFFFFFFFFu; }
        private static uint SignBit(int size) { return size == 8 ? 0x80u : size == 16 ? 0x8000u : 0x80000000u; }

        private static bool Parity(uint v)
        {
            v &= 0xFF;
            v ^= v >> 4; v ^= v >> 2; v ^= v >> 1;
            return (v & 1) == 0;
        }

        private void SetFlag(uint f, bool on) { Flags = on ? Flags | f : Flags & ~f; }

        private void SetSzp(uint res, int size)
        {
            SetFlag(ZF, (res & Mask(size)) == 0);
            SetFlag(SF, (res & SignBit(size)) != 0);
            SetFlag(PF, Parity(res));
        }

        private uint Alu(int op, uint a, uint b, int size)
        {
            uint m = Mask(size), sign = SignBit(size);
            uint c = (Flags & CF) != 0 ? 1u : 0u;
            ulong r;
            uint res;
            switch (op)
            {
                case 0: // add
                case 2: // adc
                    if (op == 0) c = 0;
                    r = (ulong)a + b + c;
                    res = (uint)r & m;
                    SetFlag(CF, r > m);
                    SetFlag(OF, ((a ^ res) & (b ^ res) & sign) != 0);
                    SetFlag(AF, ((a ^ b ^ res) & 0x10) != 0);
                    SetSzp(res, size);
                    return res;
                case 3: // sbb
                case 5: // sub
                case 7: // cmp
                    if (op != 3) c = 0;
                    r = (ulong)a - b - c;
                    res = (uint)r & m;
                    SetFlag(CF, (ulong)a < (ulong)b + c);
                    SetFlag(OF, ((a ^ b) & (a ^ res) & sign) != 0);
                    SetFlag(AF, ((a ^ b ^ res) & 0x10) != 0);
                    SetSzp(res, size);
                    return res;
                case 1: res = (a | b) & m; break;
                case 4: res = (a & b) & m; break;
                default: res = (a ^ b) & m; break;
            }
            SetFlag(CF, false);
            SetFlag(OF, false);
            SetFlag(AF, false);
            SetSzp(res, size);
            return res;
        }

        private uint Inc(uint a, int size, int delta)
        {
            uint m = Mask(size), sign = SignBit(size);
            uint res = (a + (uint)delta) & m;
            bool cf = (Flags & CF) != 0;
            if (delta > 0)
            {
                SetFlag(OF, res == sign);
                SetFlag(AF, ((a ^ 1 ^ res) & 0x10) != 0);
            }
            else
            {
                SetFlag(OF, a == sign);
                SetFlag(AF, ((a ^ 1 ^ res) & 0x10) != 0);
            }
            SetSzp(res, size);
            SetFlag(CF, cf);
            return res;
        }

        private uint Shift(int op, uint val, int count, int size)
        {
            count &= 0x1F;
            if (count == 0) return val;
            uint m = Mask(size), sign = SignBit(size);
            val &= m;
            uint res = val;
            bool cf;
            switch (op)
            {
                case 0: // rol
                    {
                        int n = count % size;
                        res = n == 0 ? val : ((val << n) | (val >> (size - n))) & m;
                        SetFlag(CF, (res & 1) != 0);
                        SetFlag(OF, ((res & sign) != 0) ^ ((res & 1) != 0));
                        return res;
                    }
                case 1: // ror
                    {
                        int n = count % size;
                        res = n == 0 ? val : ((val >> n) | (val << (size - n))) & m;
                        SetFlag(CF, (res & sign) != 0);
                        SetFlag(OF, ((res & sign) != 0) ^ ((res & (sign >> 1)) != 0));
                        return res;
                    }
                case 2: // rcl
                    cf = (Flags & CF) != 0;
                    for (int i = 0; i < count % (size + 1); i++)
                    {
                        bool top = (res & sign) != 0;
                        res = ((res << 1) | (cf ? 1u : 0u)) & m;
                        cf = top;
                    }
                    SetFlag(CF, cf);
                    SetFlag(OF, ((res & sign) != 0) ^ cf);
                    return res;
                case 3: // rcr
                    cf = (Flags & CF) != 0;
                    for (int i = 0; i < count % (size + 1); i++)
                    {
                        bool low = (res & 1) != 0;
                        res = (res >> 1) | (cf ? sign : 0u);
                        cf = low;
                    }
                    SetFlag(CF, cf);
                    SetFlag(OF, ((res & sign) != 0) ^ ((res & (sign >> 1)) != 0));
                    return res;
                case 4:
                case 6: // shl
                    if (count > size)
                    {
                        res = 0; cf = false;
                    }
                    else
                    {
                        cf = ((val >> (size - count)) & 1) != 0;
                        res = count >= 32 ? 0 : (val << count) & m;
                    }
                    SetFlag(CF, cf);
                    SetFlag(OF, ((res & sign) != 0) ^ cf);
                    SetSzp(res, size);
                    return res;
                case 5: // shr
                    if (count > size) { res = 0; cf = false; }
                    else
                    {
                        cf = ((val >> (count - 1)) & 1) != 0;
                        res = count >= 32 ? 0 : val >> count;
                    }
                    SetFlag(CF, cf);
                    SetFlag(OF, (val & sign) != 0);
                    SetSzp(res, size);
                    return res;
                default: // sar
                    {
                        long sv = size == 8 ? (sbyte)val : size == 16 ? (short)val : (int)val;
                        int n = Math.Min(count, 31);
                        cf = ((sv >> (n - 1)) & 1) != 0;
                        res = (uint)(sv >> n) & m;
                        SetFlag(CF, cf);
                        SetFlag(OF, false);
                        SetSzp(res, size);
                        return res;
                    }
            }
        }

        private bool Cond(int cc)
        {
            bool r;
            switch (cc >> 1)
            {
                case 0: r = (Flags & OF) != 0; break;
                case 1: r = (Flags & CF) != 0; break;
                case 2: r = (Flags & ZF) != 0; break;
                case 3: r = (Flags & (CF | ZF)) != 0; break;
                case 4: r = (Flags & SF) != 0; break;
                case 5: r = (Flags & PF) != 0; break;
                case 6: r = ((Flags & SF) != 0) != ((Flags & OF) != 0); break;
                default: r = (Flags & ZF) != 0 || (((Flags & SF) != 0) != ((Flags & OF) != 0)); break;
            }
            return (cc & 1) != 0 ? !r : r;
        }

        // ------------------------------------------------------------------ interrupts

        public void SoftInterrupt(byte vec) => SoftInterrupt(vec, 16);

        private void SoftInterrupt(byte vec, int width)
        {
            uint vOff = (uint)(Rd8((uint)vec * 4) | Rd8((uint)vec * 4 + 1) << 8);
            uint vSeg = (uint)(Rd8((uint)vec * 4 + 2) | Rd8((uint)vec * 4 + 3) << 8);

            if (vSeg == StubSegment && vOff == StubOffset && Bus != null && Bus.HandleInterrupt(this, vec))
                return;

            Push(Flags & 0x00FCFFFF, width);
            Push(S[CS], width);
            Push(Ip, width);
            SetFlag(IF, false);
            SetFlag(TF, false);
            S[CS] = (ushort)vSeg; Loaded(CS);
            Ip = vOff;
        }

        // ------------------------------------------------------------------ execution

        public string DescribeRecent(int n)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = n; i >= 1; i--)
            {
                uint e = ring[(ringPos - i + ring.Length * 2) % ring.Length];
                if (e == 0) continue;
                ushort cs = (ushort)(e >> 16), ip = (ushort)e;
                sb.AppendFormat("  {0:X4}:{1:X4}  ", cs, ip);
                for (int k = 0; k < 6; k++) sb.AppendFormat("{0:X2} ", Rd8(Linear(cs, (uint)(ip + k) & 0xFFFF)));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        /// <summary>Executes one instruction.</summary>
        public void Step()
        {
            if (Halted) return;
            if (ExitSegment >= 0 && S[CS] == ExitSegment && (Ip & 0xFFFF) == ExitOffset)
            {
                Exited = true;
                return;
            }

            ring[ringPos] = (uint)S[CS] << 16 | (Ip & 0xFFFF);
            ringPos = (ringPos + 1) % ring.Length;
            startIp = Ip & 0xFFFF;
            Count++;

            segOverride = -1;
            op32 = false;
            ad32 = false;
            repMode = 0;

            byte op;
            for (;;)
            {
                op = Fetch8();
                switch (op)
                {
                    case 0x26: segOverride = ES; continue;
                    case 0x2E: segOverride = CS; continue;
                    case 0x36: segOverride = SS; continue;
                    case 0x3E: segOverride = DS; continue;
                    case 0x64: segOverride = FS; continue;
                    case 0x65: segOverride = GS; continue;
                    case 0x66: op32 = true; continue;
                    case 0x67: ad32 = true; continue;
                    case 0xF0: continue;
                    case 0xF2: repMode = 2; continue;
                    case 0xF3: repMode = 1; continue;
                }
                break;
            }

            Execute(op);
        }

        private int Osz { get { return op32 ? 32 : 16; } }

        private EmuFault Unsupported(byte op, string what)
        {
            return new EmuFault(string.Format("{0} {1:X2} at {2:X4}:{3:X4}", what, op, S[CS], startIp));
        }

        // Real-mode code segments have a 64 KiB limit even for a dword return frame.
        private static uint CodeOffset(uint offset)
        {
            if (offset > 0xFFFF) throw new EmuFault("Code offset exceeds the real-mode segment limit.");
            return offset;
        }

        private void Jump(uint rel, int size, bool counted = false)
        {
            uint target;
            if (size == 8) target = Ip + SignExt8(rel);
            else if (size == 16) target = Ip + (uint)(short)rel;
            else target = Ip + rel;
            target = size == 32 ? CodeOffset(target) : target & 0xFFFF;
            if (target == startIp && !counted && (Flags & IF) == 0)
                throw new EndlessLoop(string.Format("Endless loop (jump to itself) at {0:X4}:{1:X4}", S[CS], startIp));
            Ip = target;
        }

        private void Execute(byte op)
        {
            int sz;

            // ---- ALU r/m,r  r,r/m  acc,imm  (00-3F, skipping segment and decimal ops)
            if (op < 0x40 && (op & 7) < 6)
            {
                int aop = op >> 3;
                switch (op & 7)
                {
                    case 0:
                    case 1:
                        sz = (op & 1) == 0 ? 8 : Osz;
                        DecodeModrm(ad32);
                        {
                            uint r = Alu(aop, ReadRM(sz), GetReg(mReg, sz), sz);
                            if (aop != 7) WriteRM(sz, r);
                        }
                        return;
                    case 2:
                    case 3:
                        sz = (op & 1) == 0 ? 8 : Osz;
                        DecodeModrm(ad32);
                        {
                            uint r = Alu(aop, GetReg(mReg, sz), ReadRM(sz), sz);
                            if (aop != 7) SetReg(mReg, sz, r);
                        }
                        return;
                    default:
                        sz = (op & 1) == 0 ? 8 : Osz;
                        {
                            uint r = Alu(aop, GetReg(0, sz), FetchSz(sz), sz);
                            if (aop != 7) SetReg(0, sz, r);
                        }
                        return;
                }
            }

            switch (op)
            {
                case 0x06: Push(S[ES], Osz); return;
                case 0x0E: Push(S[CS], Osz); return;
                case 0x16: Push(S[SS], Osz); return;
                case 0x1E: Push(S[DS], Osz); return;
                case 0x07: S[ES] = (ushort)Pop(Osz); Loaded(ES); return;
                case 0x17: S[SS] = (ushort)Pop(Osz); Loaded(SS); return;
                case 0x1F: S[DS] = (ushort)Pop(Osz); Loaded(DS); return;
                case 0x0F: ExecuteTwoByte(); return;

                case 0x27: // daa
                case 0x2F: // das
                    {
                        byte al = AL;
                        bool cf = (Flags & CF) != 0, af = (Flags & AF) != 0, newCf = cf;
                        if ((al & 0x0F) > 9 || af)
                        {
                            al = (byte)(op == 0x27 ? al + 6 : al - 6);
                            SetFlag(AF, true);
                        }
                        else SetFlag(AF, false);
                        if (AL > 0x99 || cf)
                        {
                            al = (byte)(op == 0x27 ? al + 0x60 : al - 0x60);
                            newCf = true;
                        }
                        AL = al;
                        SetFlag(CF, newCf);
                        SetSzp(al, 8);
                        return;
                    }
                case 0x37: // aaa
                case 0x3F: // aas
                    {
                        if ((AL & 0x0F) > 9 || (Flags & AF) != 0)
                        {
                            if (op == 0x37) AX = (ushort)(AX + 0x106); else AX = (ushort)(AX - 0x106);
                            SetFlag(AF, true); SetFlag(CF, true);
                        }
                        else { SetFlag(AF, false); SetFlag(CF, false); }
                        AL = (byte)(AL & 0x0F);
                        return;
                    }

                case 0x60: // pusha
                    {
                        uint sp = R[4];
                        for (int i = 0; i < 8; i++) Push(i == 4 ? sp : R[i], Osz);
                        return;
                    }
                case 0x61: // popa
                    for (int i = 7; i >= 0; i--)
                    {
                        uint v = Pop(Osz);
                        if (i == 4) continue;
                        SetReg(i, Osz, v);
                    }
                    return;
                case 0x62: throw Unsupported(op, "BOUND not supported:");
                case 0x68: Push(Osz == 16 ? Fetch16() : Fetch32(), Osz); return;
                case 0x6A: Push(ImmSigned8(Osz), Osz); return;
                case 0x69:
                case 0x6B:
                    {
                        sz = Osz;
                        DecodeModrm(ad32);
                        long a = SignedOf(ReadRM(sz), sz);
                        long b = op == 0x69 ? SignedOf(FetchSz(sz), sz) : (sbyte)Fetch8();
                        long p = a * b;
                        SetReg(mReg, sz, (uint)p & Mask(sz));
                        bool ov = p != SignedOf((uint)p & Mask(sz), sz);
                        SetFlag(CF, ov); SetFlag(OF, ov);
                        return;
                    }
                case 0x6C: case 0x6D: case 0x6E: case 0x6F:
                    StringIo(op);
                    return;
            }

            if (op >= 0x40 && op <= 0x47) { SetReg(op - 0x40, Osz, Inc(GetReg(op - 0x40, Osz), Osz, 1)); return; }
            if (op >= 0x48 && op <= 0x4F) { SetReg(op - 0x48, Osz, Inc(GetReg(op - 0x48, Osz), Osz, -1)); return; }
            if (op >= 0x50 && op <= 0x57) { Push(op == 0x54 ? GetReg(4, Osz) : GetReg(op - 0x50, Osz), Osz); return; }
            if (op >= 0x58 && op <= 0x5F) { uint v = Pop(Osz); SetReg(op - 0x58, Osz, v); return; }
            if (op >= 0x70 && op <= 0x7F)
            {
                byte rel = Fetch8();
                if (Cond(op & 0xF)) Jump(rel, 8);
                return;
            }

            switch (op)
            {
                case 0x80: case 0x81: case 0x82: case 0x83:
                    {
                        sz = (op & 1) == 0 ? 8 : Osz;
                        DecodeModrm(ad32);
                        uint imm = op == 0x81 ? FetchSz(sz) : (op == 0x83 ? ImmSigned8(sz) : Fetch8());
                        uint r = Alu(mReg, ReadRM(sz), imm, sz);
                        if (mReg != 7) WriteRM(sz, r);
                        return;
                    }
                case 0x84: case 0x85:
                    sz = (op & 1) == 0 ? 8 : Osz;
                    DecodeModrm(ad32);
                    Alu(4, ReadRM(sz), GetReg(mReg, sz), sz);
                    return;
                case 0x86: case 0x87:
                    {
                        sz = (op & 1) == 0 ? 8 : Osz;
                        DecodeModrm(ad32);
                        uint a = ReadRM(sz), b = GetReg(mReg, sz);
                        WriteRM(sz, b);
                        SetReg(mReg, sz, a);
                        return;
                    }
                case 0x88: case 0x89:
                    sz = (op & 1) == 0 ? 8 : Osz;
                    DecodeModrm(ad32);
                    WriteRM(sz, GetReg(mReg, sz));
                    return;
                case 0x8A: case 0x8B:
                    sz = (op & 1) == 0 ? 8 : Osz;
                    DecodeModrm(ad32);
                    SetReg(mReg, sz, ReadRM(sz));
                    return;
                case 0x8C:
                    DecodeModrm(ad32);
                    if (mReg > 5) throw Unsupported(op, "Bad segment register in opcode");
                    if (mMod == 3) SetReg(mRm, Osz, S[mReg]); else WriteMem(mSeg, mOff, 16, S[mReg]);
                    return;
                case 0x8D:
                    DecodeModrm(ad32);
                    if (mMod == 3) throw Unsupported(op, "LEA with register operand:");
                    SetReg(mReg, Osz, mOff & Mask(Osz));
                    return;
                case 0x8E:
                    DecodeModrm(ad32);
                    if (mReg > 5 || mReg == CS) throw Unsupported(op, "Bad segment register in opcode");
                    S[mReg] = (ushort)ReadRM(16);
                    Loaded(mReg);
                    return;
                case 0x8F:
                    {
                        uint v = Pop(Osz);
                        DecodeModrm(ad32);
                        WriteRM(Osz, v);
                        return;
                    }
                case 0x90: return;
                case 0x91: case 0x92: case 0x93: case 0x94: case 0x95: case 0x96: case 0x97:
                    {
                        uint a = GetReg(0, Osz), b = GetReg(op - 0x90, Osz);
                        SetReg(0, Osz, b);
                        SetReg(op - 0x90, Osz, a);
                        return;
                    }
                case 0x98:
                    if (op32) R[0] = (uint)(int)(short)R[0];
                    else AX = (ushort)(short)(sbyte)AL;
                    return;
                case 0x99:
                    if (op32) R[2] = (R[0] & 0x80000000) != 0 ? 0xFFFFFFFF : 0;
                    else DX = (R[0] & 0x8000) != 0 ? (ushort)0xFFFF : (ushort)0;
                    return;
                case 0x9A:
                    {
                        uint off = op32 ? Fetch32() : Fetch16();
                        ushort seg = (ushort)Fetch16();
                        Push(S[CS], Osz);
                        Push(Ip, Osz);
                        S[CS] = seg; Loaded(CS);
                        Ip = CodeOffset(off);
                        return;
                    }
                case 0x9B: return;
                case 0x9C: Push(Flags & 0x00FCFFFF, Osz); return;
                case 0x9D:
                    {
                        uint v = Pop(Osz);
                        Flags = (Flags & ~0x00257FD5u) | (v & 0x00257FD5u) | 2;
                        return;
                    }
                case 0x9E:
                    Flags = (Flags & ~0xD5u) | (AH & 0xD5u) | 2;
                    return;
                case 0x9F:
                    AH = (byte)((Flags & 0xD5) | 2);
                    return;
                case 0xA0: case 0xA1: case 0xA2: case 0xA3:
                    {
                        sz = (op & 1) == 0 ? 8 : Osz;
                        uint off = ad32 ? Fetch32() : Fetch16();
                        int seg = segOverride >= 0 ? segOverride : DS;
                        if (op < 0xA2) SetReg(0, sz, ReadMem(seg, off, sz));
                        else WriteMem(seg, off, sz, GetReg(0, sz));
                        return;
                    }
                case 0xA4: case 0xA5: case 0xA6: case 0xA7:
                case 0xAA: case 0xAB: case 0xAC: case 0xAD: case 0xAE: case 0xAF:
                    StringOp(op);
                    return;
                case 0xA8: Alu(4, AL, Fetch8(), 8); return;
                case 0xA9: Alu(4, GetReg(0, Osz), FetchSz(Osz), Osz); return;
            }

            if (op >= 0xB0 && op <= 0xB7) { SetReg(op - 0xB0, 8, Fetch8()); return; }
            if (op >= 0xB8 && op <= 0xBF) { SetReg(op - 0xB8, Osz, FetchSz(Osz)); return; }

            switch (op)
            {
                case 0xC0: case 0xC1: case 0xD0: case 0xD1: case 0xD2: case 0xD3:
                    {
                        sz = (op & 1) == 0 ? 8 : Osz;
                        DecodeModrm(ad32);
                        int cnt = op < 0xD0 ? Fetch8() : (op < 0xD2 ? 1 : (int)(R[1] & 0xFF));
                        WriteRM(sz, Shift(mReg, ReadRM(sz), cnt, sz));
                        return;
                    }
                case 0xC2:
                    {
                        uint n = Fetch16();
                        Ip = CodeOffset(Pop(Osz));
                        R[4] = (R[4] & 0xFFFF0000) | (ushort)(R[4] + n);
                        return;
                    }
                case 0xC3: Ip = CodeOffset(Pop(Osz)); return;
                case 0xC4: case 0xC5:
                    {
                        DecodeModrm(ad32);
                        if (mMod == 3) throw Unsupported(op, "LES/LDS with register operand:");
                        uint off = ReadMem(mSeg, mOff, Osz);
                        ushort seg = (ushort)ReadMem(mSeg, mOff + (uint)Osz / 8, 16);
                        SetReg(mReg, Osz, off);
                        S[op == 0xC4 ? ES : DS] = seg;
                        Loaded(op == 0xC4 ? ES : DS);
                        return;
                    }
                case 0xC6: case 0xC7:
                    sz = (op & 1) == 0 ? 8 : Osz;
                    DecodeModrm(ad32);
                    WriteRM(sz, FetchSz(sz));
                    return;
                case 0xC8:
                    {
                        uint size = Fetch16();
                        uint level = Fetch8() & 0x1Fu;
                        Push(R[5], Osz);
                        uint frame = R[4] & 0xFFFF;
                        for (uint i = 1; i < level; i++) { R[5] = (R[5] & 0xFFFF0000) | (ushort)(R[5] - Osz / 8); Push(ReadMem(SS, R[5] & 0xFFFF, Osz), Osz); }
                        if (level > 0) Push(frame, Osz);
                        SetReg(5, Osz, frame);
                        R[4] = (R[4] & 0xFFFF0000) | (ushort)(R[4] - size);
                        return;
                    }
                case 0xC9:
                    R[4] = (R[4] & 0xFFFF0000) | (R[5] & 0xFFFF);
                    SetReg(5, Osz, Pop(Osz));
                    return;
                case 0xCA:
                    {
                        uint n = Fetch16();
                        Ip = CodeOffset(Pop(Osz));
                        S[CS] = (ushort)Pop(Osz); Loaded(CS);
                        R[4] = (R[4] & 0xFFFF0000) | (ushort)(R[4] + n);
                        return;
                    }
                case 0xCB:
                    Ip = CodeOffset(Pop(Osz));
                    S[CS] = (ushort)Pop(Osz); Loaded(CS);
                    return;
                case 0xCC: SoftInterrupt(3, Osz); return;
                case 0xCD: { byte v = Fetch8(); SoftInterrupt(v, Osz); return; }
                case 0xCE: if ((Flags & OF) != 0) SoftInterrupt(4, Osz); return;
                case 0xCF:
                    Ip = CodeOffset(Pop(Osz));
                    S[CS] = (ushort)Pop(Osz); Loaded(CS);
                    Flags = (op32 ? Pop(32) : (Flags & ~0xFFFFu) | Pop(16)) | 2;
                    return;
                case 0xD4:
                    {
                        byte b = Fetch8();
                        if (b == 0) throw new EmuFault(string.Format("Divide error (AAM 0) at {0:X4}:{1:X4}", S[CS], startIp));
                        byte al = AL;
                        AH = (byte)(al / b); AL = (byte)(al % b);
                        SetSzp(AL, 8);
                        return;
                    }
                case 0xD5:
                    {
                        byte b = Fetch8();
                        AL = (byte)(AL + AH * b); AH = 0;
                        SetSzp(AL, 8);
                        return;
                    }
                case 0xD6: AL = (Flags & CF) != 0 ? (byte)0xFF : (byte)0; return;
                case 0xD7:
                    {
                        int seg = segOverride >= 0 ? segOverride : DS;
                        AL = (byte)ReadMem(seg, (ad32 ? R[3] : R[3] & 0xFFFF) + AL, 8);
                        return;
                    }
                case 0xD8: case 0xD9: case 0xDA: case 0xDB: case 0xDC: case 0xDD: case 0xDE: case 0xDF:
                    if (!Coprocessor) throw Unsupported(op, "FPU instruction (not emulated):");
                    DecodeModrm(ad32);
                    Fpu(op);
                    return;
                case 0xE0: case 0xE1: case 0xE2:
                    {
                        byte rel = Fetch8();
                        uint cx = (ad32 ? R[1] : R[1] & 0xFFFF) - 1;
                        if (ad32) R[1] = cx; else R[1] = (R[1] & 0xFFFF0000) | (cx & 0xFFFF);
                        bool nz = (ad32 ? R[1] : R[1] & 0xFFFF) != 0;
                        bool go = nz;
                        if (op == 0xE0) go = nz && (Flags & ZF) == 0;
                        else if (op == 0xE1) go = nz && (Flags & ZF) != 0;
                        if (go) Jump(rel, 8, true);
                        return;
                    }
                case 0xE3:
                    {
                        byte rel = Fetch8();
                        if ((ad32 ? R[1] : R[1] & 0xFFFF) == 0) Jump(rel, 8);
                        return;
                    }
                case 0xE4: { byte p = Fetch8(); SetReg(0, 8, Bus.PortIn(p, 8)); return; }
                case 0xE5: { byte p = Fetch8(); SetReg(0, Osz, Bus.PortIn(p, Osz)); return; }
                case 0xE6: { byte p = Fetch8(); Bus.PortOut(p, 8, AL); return; }
                case 0xE7: { byte p = Fetch8(); Bus.PortOut(p, Osz, GetReg(0, Osz)); return; }
                case 0xE8:
                    {
                        uint rel = op32 ? Fetch32() : Fetch16();
                        Push(Ip, Osz);
                        Jump(rel, op32 ? 32 : 16);
                        return;
                    }
                case 0xE9: { uint rel = op32 ? Fetch32() : Fetch16(); Jump(rel, op32 ? 32 : 16); return; }
                case 0xEA:
                    {
                        uint off = op32 ? Fetch32() : Fetch16();
                        ushort seg = (ushort)Fetch16();
                        S[CS] = seg; Loaded(CS);
                        Ip = CodeOffset(off);
                        return;
                    }
                case 0xEB: { byte rel = Fetch8(); Jump(rel, 8); return; }
                case 0xEC: SetReg(0, 8, Bus.PortIn((ushort)R[2], 8)); return;
                case 0xED: SetReg(0, Osz, Bus.PortIn((ushort)R[2], Osz)); return;
                case 0xEE: Bus.PortOut((ushort)R[2], 8, AL); return;
                case 0xEF: Bus.PortOut((ushort)R[2], Osz, GetReg(0, Osz)); return;
                case 0xF4: Halted = true; return;
                case 0xF5: SetFlag(CF, (Flags & CF) == 0); return;
                case 0xF6: case 0xF7: Group3(op); return;
                case 0xF8: SetFlag(CF, false); return;
                case 0xF9: SetFlag(CF, true); return;
                case 0xFA: SetFlag(IF, false); return;
                case 0xFB: SetFlag(IF, true); return;
                case 0xFC: SetFlag(DF, false); return;
                case 0xFD: SetFlag(DF, true); return;
                case 0xFE: case 0xFF: Group45(op); return;
            }

            throw Unsupported(op, "Unsupported opcode");
        }

        private static long SignedOf(uint v, int size)
        {
            return size == 8 ? (sbyte)v : size == 16 ? (short)v : (int)v;
        }

        private void Group3(byte op)
        {
            int sz = (op & 1) == 0 ? 8 : Osz;
            DecodeModrm(ad32);
            uint m = Mask(sz);
            switch (mReg)
            {
                case 0:
                case 1:
                    Alu(4, ReadRM(sz), FetchSz(sz), sz);
                    return;
                case 2: WriteRM(sz, ~ReadRM(sz) & m); return;
                case 3:
                    {
                        uint v = ReadRM(sz);
                        uint r = Alu(5, 0, v, sz);
                        SetFlag(CF, v != 0);
                        WriteRM(sz, r);
                        return;
                    }
                case 4: // mul
                case 5: // imul
                    {
                        uint v = ReadRM(sz);
                        bool signed = mReg == 5;
                        bool ov;
                        if (!signed)
                        {
                            ulong p = (ulong)GetReg(0, sz) * v;
                            ov = (p >> sz) != 0;
                            StoreMul(sz, p);
                        }
                        else
                        {
                            long p = SignedOf(GetReg(0, sz), sz) * SignedOf(v, sz);
                            long low = SignedOf((uint)p & m, sz);
                            ov = p != low;
                            StoreMul(sz, (ulong)p);
                        }
                        SetFlag(CF, ov); SetFlag(OF, ov);
                        return;
                    }
                default: // div / idiv
                    {
                        uint v = ReadRM(sz);
                        if (v == 0) throw new EmuFault(string.Format("Divide error (divide by zero) at {0:X4}:{1:X4}", S[CS], startIp));
                        ulong dividend = sz == 8 ? AX : sz == 16 ? ((ulong)(R[2] & 0xFFFF) << 16 | (R[0] & 0xFFFF)) : ((ulong)R[2] << 32 | R[0]);
                        if (mReg == 6)
                        {
                            ulong q = dividend / v, r = dividend % v;
                            if (q > m) throw new EmuFault(string.Format("Divide error (quotient overflow) at {0:X4}:{1:X4}", S[CS], startIp));
                            StoreDiv(sz, (uint)q, (uint)r);
                        }
                        else
                        {
                            long dd = sz == 8 ? (short)dividend : sz == 16 ? (int)dividend : (long)dividend;
                            long dv = SignedOf(v, sz);
                            if (dd == long.MinValue && dv == -1)
                                throw new EmuFault(string.Format("Divide error (quotient overflow) at {0:X4}:{1:X4}", S[CS], startIp));
                            long q = dd / dv, r = dd % dv;
                            long lim = 1L << (sz - 1);
                            if (q >= lim || q < -lim) throw new EmuFault(string.Format("Divide error (quotient overflow) at {0:X4}:{1:X4}", S[CS], startIp));
                            StoreDiv(sz, (uint)q & m, (uint)r & m);
                        }
                        return;
                    }
            }
        }

        private void StoreMul(int sz, ulong p)
        {
            if (sz == 8) AX = (ushort)p;
            else if (sz == 16) { AX = (ushort)p; DX = (ushort)(p >> 16); }
            else { R[0] = (uint)p; R[2] = (uint)(p >> 32); }
        }

        private void StoreDiv(int sz, uint q, uint r)
        {
            if (sz == 8) { AL = (byte)q; AH = (byte)r; }
            else if (sz == 16) { AX = (ushort)q; DX = (ushort)r; }
            else { R[0] = q; R[2] = r; }
        }

        private void Group45(byte op)
        {
            int sz = (op & 1) == 0 ? 8 : Osz;
            DecodeModrm(ad32);
            switch (mReg)
            {
                case 0: WriteRM(sz, Inc(ReadRM(sz), sz, 1)); return;
                case 1: WriteRM(sz, Inc(ReadRM(sz), sz, -1)); return;
            }
            if (op == 0xFE) throw Unsupported(op, "Bad opcode extension:");
            switch (mReg)
            {
                case 2: // call near
                    {
                        uint t = CodeOffset(ReadRM(Osz));
                        Push(Ip, Osz);
                        Ip = t;
                        return;
                    }
                case 3: // call far
                    {
                        if (mMod == 3) throw Unsupported(op, "Far call with register operand:");
                        uint off = ReadMem(mSeg, mOff, Osz);
                        ushort seg = (ushort)ReadMem(mSeg, mOff + (uint)Osz / 8, 16);
                        Push(S[CS], Osz);
                        Push(Ip, Osz);
                        S[CS] = seg; Loaded(CS);
                        Ip = CodeOffset(off);
                        return;
                    }
                case 4: Ip = CodeOffset(ReadRM(Osz)); return;
                case 5:
                    {
                        if (mMod == 3) throw Unsupported(op, "Far jump with register operand:");
                        uint off = ReadMem(mSeg, mOff, Osz);
                        ushort seg = (ushort)ReadMem(mSeg, mOff + (uint)Osz / 8, 16);
                        S[CS] = seg; Loaded(CS);
                        Ip = CodeOffset(off);
                        return;
                    }
                case 6: Push(ReadRM(Osz), Osz); return;
            }
            throw Unsupported(op, "Bad opcode extension:");
        }

        // ------------------------------------------------------------------ string instructions

        private uint CountReg { get { return ad32 ? R[1] : R[1] & 0xFFFF; } }

        private void DecCount()
        {
            if (ad32) R[1]--; else R[1] = (R[1] & 0xFFFF0000) | ((R[1] - 1) & 0xFFFF);
        }

        private uint IndexReg(int r) { return ad32 ? R[r] : R[r] & 0xFFFF; }

        private void AddIndex(int r, int delta)
        {
            if (ad32) R[r] = (uint)(R[r] + delta);
            else R[r] = (R[r] & 0xFFFF0000) | (ushort)(R[r] + delta);
        }

        // The option ROM runner reports LimitReached after Step. Standalone
        // firmware checks have no outer instruction budget for a single REP.
        private bool RepeatFinished()
        {
            if (InstructionLimit == long.MaxValue && Count > 200000000)
                throw new EmuFault("Instruction limit reached inside a string operation");
            return CountReg == 0 || Count >= InstructionLimit;
        }

        private void Fpu(byte op)
        {
            if (mMod != 3)
            {
                if (op == 0xDD && mReg == 7) WriteMem(mSeg, mOff, 16, 0);               // fnstsw
                else if (op == 0xD9 && mReg == 7) WriteMem(mSeg, mOff, 16, 0x37F);      // fnstcw
                else if (op == 0xDB && mReg == 0) fpu[fpuTop = fpuTop - 1 & 7] = (int)ReadMem(mSeg, mOff, 32);                     // fild
                else if (op == 0xDF && mReg == 5) fpu[fpuTop = fpuTop - 1 & 7] = (long)(ReadMem(mSeg, mOff, 32) | (ulong)ReadMem(mSeg, mOff + 4, 32) << 32);
                else if (op == 0xDB && mReg == 3 || op == 0xDF && mReg == 7)                                                       // fistp
                {
                    long value = (long)Math.Round(fpu[fpuTop], MidpointRounding.ToEven);
                    fpuTop = fpuTop + 1 & 7;
                    WriteMem(mSeg, mOff, 32, (uint)value);
                    if (op == 0xDF) WriteMem(mSeg, mOff + 4, 32, (uint)(value >> 32));
                }
            }
            else if (op == 0xDF && mReg == 4) AX = 0;                                   // fnstsw ax
            else if (op == 0xDB && mReg == 4 && mRm == 3) fpuTop = 0;                   // fninit
            else if (op == 0xDE && mReg != 2 && mReg != 3)                              // faddp, fmulp, fsubrp, fsubp, fdivrp, fdivp
            {
                double top = fpu[fpuTop], other = fpu[fpuTop + mRm & 7];
                fpu[fpuTop + mRm & 7] = mReg == 0 ? other + top : mReg == 1 ? other * top : mReg == 4 ? top - other : mReg == 5 ? other - top :
                    mReg == 6 ? top / other : other / top;
                fpuTop = fpuTop + 1 & 7;
            }
        }

        /// <summary>REP STOSD with zeros over RAM that is not in the array, as a BIOS clears it: hundreds of MB, so not one by one.</summary>
        private void ClearRam()
        {
            uint from = Base(ES) + R[7];
            ulong end = from + (ulong)R[1] * 4;
            if (R[0] != 0 || end <= (uint)Mem.Length || end > Ram || (Flags & DF) != 0) return;
            if (from < (uint)Mem.Length) Array.Clear(Mem, (int)from, Mem.Length - (int)from);
            for (uint at = Math.Max(from, (uint)Mem.Length); at < end; at = (at | 0xFFFF) + 1)
            {
                byte[] page;
                int first = (int)(at & 0xFFFF), last = (int)Math.Min(0x10000, end - (at & 0xFFFF0000));
                if (first == 0 && last == 0x10000) pages.Remove(at >> 16);
                else if (pages.TryGetValue(at >> 16, out page)) Array.Clear(page, first, last - first);
            }
            R[7] += R[1] * 4;
            R[1] = 0;
        }

        private void StringOp(byte op)
        {
            if (op == 0xAB && repMode != 0 && op32 && ad32 && Ram != 0) ClearRam();
            int sz = (op & 1) == 0 ? 8 : Osz;
            int step = sz / 8 * ((Flags & DF) != 0 ? -1 : 1);
            int src = segOverride >= 0 ? segOverride : DS;
            bool compares = op == 0xA6 || op == 0xA7 || op == 0xAE || op == 0xAF;

            while (true)
            {
                if (repMode != 0 && RepeatFinished()) return;

                switch (op)
                {
                    case 0xA4: case 0xA5:
                        WriteMem(ES, IndexReg(7), sz, ReadMem(src, IndexReg(6), sz));
                        AddIndex(6, step); AddIndex(7, step);
                        break;
                    case 0xA6: case 0xA7:
                        Alu(7, ReadMem(src, IndexReg(6), sz), ReadMem(ES, IndexReg(7), sz), sz);
                        AddIndex(6, step); AddIndex(7, step);
                        break;
                    case 0xAA: case 0xAB:
                        WriteMem(ES, IndexReg(7), sz, GetReg(0, sz));
                        AddIndex(7, step);
                        break;
                    case 0xAC: case 0xAD:
                        SetReg(0, sz, ReadMem(src, IndexReg(6), sz));
                        AddIndex(6, step);
                        break;
                    default: // scas
                        Alu(7, GetReg(0, sz), ReadMem(ES, IndexReg(7), sz), sz);
                        AddIndex(7, step);
                        break;
                }

                if (repMode == 0) return;
                DecCount();
                Count++;
                if (compares)
                {
                    bool z = (Flags & ZF) != 0;
                    if (repMode == 1 && !z) return;
                    if (repMode == 2 && z) return;
                }
            }
        }

        private void StringIo(byte op)
        {
            int sz = (op & 1) == 0 ? 8 : Osz;
            int step = sz / 8 * ((Flags & DF) != 0 ? -1 : 1);
            int src = segOverride >= 0 ? segOverride : DS;
            while (true)
            {
                if (repMode != 0 && RepeatFinished()) return;
                if (op <= 0x6D)
                {
                    WriteMem(ES, IndexReg(7), sz, Bus.PortIn((ushort)R[2], sz));
                    AddIndex(7, step);
                }
                else
                {
                    Bus.PortOut((ushort)R[2], sz, ReadMem(src, IndexReg(6), sz));
                    AddIndex(6, step);
                }
                if (repMode == 0) return;
                DecCount();
                Count++;
            }
        }

        // ------------------------------------------------------------------ 0F xx

        private void ExecuteTwoByte()
        {
            byte op = Fetch8();
            int sz = Osz;

            if (op >= 0x80 && op <= 0x8F)
            {
                uint rel = op32 ? Fetch32() : Fetch16();
                if (Cond(op & 0xF)) Jump(rel, op32 ? 32 : 16);
                return;
            }
            if (op >= 0x40 && op <= 0x4F)
            {
                DecodeModrm(ad32);
                uint v = ReadRM(sz);
                if (Cond(op & 0xF)) SetReg(mReg, sz, v);
                return;
            }
            if (op >= 0x90 && op <= 0x9F)
            {
                DecodeModrm(ad32);
                WriteRM(8, Cond(op & 0xF) ? 1u : 0u);
                return;
            }
            if (op >= 0xC8 && op <= 0xCF)
            {
                int r = op - 0xC8;
                uint v = R[r];
                R[r] = (v >> 24) | ((v >> 8) & 0xFF00) | ((v << 8) & 0xFF0000) | (v << 24);
                return;
            }

            switch (op)
            {
                case 0x01:
                    if (!SegmentLimitSwitch) goto case 0x00;
                    DecodeModrm(ad32);
                    if (DescriptorBases && mReg == 4) { if (mMod == 3) SetReg(mRm, Osz, control0 & Mask(Osz)); else WriteMem(mSeg, mOff, 16, control0); return; } // smsw
                    if (mMod == 3 || mReg == 1 || mReg > 3) goto case 0x00;
                    if (DescriptorBases && mReg == 2) gdt = ReadMem(mSeg, mOff + 2, 32) & (op32 ? 0xFFFFFFFF : 0xFFFFFF);
                    return;                           // lgdt / lidt, sgdt stores nothing
                case 0x00:
                    throw new EmuFault(string.Format("Descriptor table / protected mode instruction (0F {0:X2}) at {1:X4}:{2:X4} is not emulated", op, S[CS], startIp));
                case 0x06: return;                    // clts
                case 0x08: case 0x09: return;         // invd / wbinvd
                case 0x0B: throw new EmuFault(string.Format("UD2 at {0:X4}:{1:X4}", S[CS], startIp));
                case 0x20: case 0x22:                 // mov cr
                    if (SegmentLimitSwitch)
                    {
                        DecodeModrm(false);
                        if (mReg == 0) { if (op == 0x20) R[mRm] = control0; else control0 = R[mRm]; return; }
                        if (Coprocessor && mReg <= 4) { if (op == 0x20) R[mRm] = control[mReg]; else control[mReg] = R[mRm]; return; } // cache and paging setup
                    }
                    throw new EmuFault(string.Format("Control register access (MOV CRn) at {0:X4}:{1:X4} is not emulated", S[CS], startIp));
                case 0x31:
                    ulong stamp = TimeStamp == null ? (uint)Count : TimeStamp();
                    R[0] = (uint)stamp; R[2] = (uint)(stamp >> 32);
                    return;
                case 0x30:                            // wrmsr: kept, unknown MSRs read back what was written
                    Msr[R[1]] = (ulong)R[2] << 32 | R[0];
                    return;
                case 0x32:                            // rdmsr: unknown MSRs read 0
                    {
                        ulong v;
                        Msr.TryGetValue(R[1], out v);
                        R[0] = (uint)v; R[2] = (uint)(v >> 32);
                    }
                    return;
                case 0xA2:
                    if (Identity != null)
                    {
                        uint[] id = Identity(R[0]);
                        R[0] = id[0]; R[3] = id[1]; R[1] = id[2]; R[2] = id[3];
                        return;
                    }
                    R[0] = 0; R[3] = 0x756E6547; R[2] = 0x49656E69; R[1] = 0x6C65746E; // "GenuineIntel"
                    return;
                case 0xA0: Push(S[FS], Osz); return;
                case 0xA1: S[FS] = (ushort)Pop(Osz); Loaded(FS); return;
                case 0xA8: Push(S[GS], Osz); return;
                case 0xA9: S[GS] = (ushort)Pop(Osz); Loaded(GS); return;
                case 0xA3: case 0xAB: case 0xB3: case 0xBB:
                    {
                        DecodeModrm(ad32);
                        BitOp(op == 0xA3 ? 4 : op == 0xAB ? 5 : op == 0xB3 ? 6 : 7, GetReg(mReg, sz), sz, true);
                        return;
                    }
                case 0xBA:
                    {
                        DecodeModrm(ad32);
                        if (mReg < 4) throw Unsupported(op, "Bad 0F BA extension:");
                        BitOp(mReg, Fetch8(), sz, false);
                        return;
                    }
                case 0xA4: case 0xA5: case 0xAC: case 0xAD:
                    {
                        DecodeModrm(ad32);
                        int cnt = (op & 1) == 0 ? Fetch8() : (int)(R[1] & 0xFF);
                        cnt &= 0x1F;
                        if (cnt == 0) return;
                        uint dst = ReadRM(sz), src = GetReg(mReg, sz);
                        ulong comb;
                        uint res;
                        bool cf;
                        if (op < 0xA8)
                        {
                            comb = ((ulong)dst << sz) | src;
                            ulong sh = comb << cnt;
                            res = (uint)(sh >> sz) & Mask(sz);
                            cf = ((comb >> (2 * sz - cnt)) & 1) != 0;
                        }
                        else
                        {
                            comb = ((ulong)src << sz) | dst;
                            res = (uint)(comb >> cnt) & Mask(sz);
                            cf = ((comb >> (cnt - 1)) & 1) != 0;
                        }
                        SetFlag(CF, cf);
                        SetFlag(OF, ((dst ^ res) & SignBit(sz)) != 0);
                        SetSzp(res, sz);
                        WriteRM(sz, res);
                        return;
                    }
                case 0xAF:
                    {
                        DecodeModrm(ad32);
                        long p = SignedOf(GetReg(mReg, sz), sz) * SignedOf(ReadRM(sz), sz);
                        SetReg(mReg, sz, (uint)p & Mask(sz));
                        bool ov = p != SignedOf((uint)p & Mask(sz), sz);
                        SetFlag(CF, ov); SetFlag(OF, ov);
                        return;
                    }
                case 0xB6: case 0xB7: case 0xBE: case 0xBF:
                    {
                        DecodeModrm(ad32);
                        int ssz = (op & 1) == 0 ? 8 : 16;
                        uint v = ReadRM(ssz);
                        if (op >= 0xBE) v = ssz == 8 ? SignExt8(v) : (uint)(int)(short)v;
                        SetReg(mReg, sz, v & Mask(sz));
                        return;
                    }
                case 0xB2: case 0xB4: case 0xB5:
                    {
                        DecodeModrm(ad32);
                        if (mMod == 3) throw Unsupported(op, "LSS/LFS/LGS with register operand:");
                        uint off = ReadMem(mSeg, mOff, sz);
                        ushort seg = (ushort)ReadMem(mSeg, mOff + (uint)sz / 8, 16);
                        SetReg(mReg, sz, off);
                        S[op == 0xB2 ? SS : op == 0xB4 ? FS : GS] = seg;
                        Loaded(op == 0xB2 ? SS : op == 0xB4 ? FS : GS);
                        return;
                    }
                case 0xBC: case 0xBD:
                    {
                        DecodeModrm(ad32);
                        uint v = ReadRM(sz);
                        if (v == 0) { SetFlag(ZF, true); return; }
                        SetFlag(ZF, false);
                        int bit;
                        if (op == 0xBC) { bit = 0; while (((v >> bit) & 1) == 0) bit++; }
                        else { bit = sz - 1; while (((v >> bit) & 1) == 0) bit--; }
                        SetReg(mReg, sz, (uint)bit);
                        return;
                    }
                case 0xB0: case 0xB1:
                    {
                        int s2 = (op & 1) == 0 ? 8 : sz;
                        DecodeModrm(ad32);
                        uint dst = ReadRM(s2);
                        Alu(7, GetReg(0, s2), dst, s2);
                        if ((Flags & ZF) != 0) WriteRM(s2, GetReg(mReg, s2));
                        else SetReg(0, s2, dst);
                        return;
                    }
                case 0xC0: case 0xC1:
                    {
                        int s2 = (op & 1) == 0 ? 8 : sz;
                        DecodeModrm(ad32);
                        uint dst = ReadRM(s2), src = GetReg(mReg, s2);
                        uint r = Alu(0, dst, src, s2);
                        SetReg(mReg, s2, dst);
                        WriteRM(s2, r);
                        return;
                    }
            }
            throw Unsupported(op, "Unsupported opcode 0F");
        }

        private void BitOp(int kind, uint bitIndex, int sz, bool regForm)
        {
            // kind: 4 bt, 5 bts, 6 btr, 7 btc
            if (mMod != 3 && regForm)
            {
                // bit string addressing: the index can reach outside the operand
                int bits = sz;
                int idx = (int)SignedOf(bitIndex, sz);
                int unit = idx >= 0 ? idx / bits : -((-idx + bits - 1) / bits);
                mOff = (uint)(mOff + unit * (bits / 8));
                bitIndex = (uint)(idx - unit * bits);
            }
            else bitIndex &= (uint)(sz - 1);

            uint v = ReadRM(sz);
            bool set = ((v >> (int)bitIndex) & 1) != 0;
            SetFlag(CF, set);
            if (kind == 4) return;
            uint bit = 1u << (int)bitIndex;
            if (kind == 5) v |= bit;
            else if (kind == 6) v &= ~bit;
            else v ^= bit;
            WriteRM(sz, v & Mask(sz));
        }
    }
}
