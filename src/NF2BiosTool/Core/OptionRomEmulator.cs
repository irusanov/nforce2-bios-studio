using System;
using System.Collections.Generic;
using System.Text;

namespace NF2BiosTool.Core
{
    public enum EmuStatus
    {
        Returned,        // the ROM did a far return to the caller
        Halted,          // HLT
        Fault,           // unsupported or illegal instruction, divide error...
        LimitReached,    // instruction budget used up (probably a hang)
        BootRequested,   // INT 18h / INT 19h
    }

    public sealed class EmuOptions
    {
        public ushort LoadSegment = 0xC000;
        public long MaxInstructions = 5000000;
        public bool LogPortIo = true;
        public byte[] Cmos = new byte[256];   // 00h-7Fh via ports 70h/71h, all 256 via 72h/73h
        public ushort[] KeyCodes = new ushort[0];   // keys fed to INT 16h: lo = ascii, hi = scan code
    }

    public sealed class PciDevice
    {
        public int Bus, Dev, Fn;
        public ushort Vendor, Device;
        public string Name;
        public byte[] Cfg = new byte[256];
        public byte[] Initial = new byte[256];

        public int DevFn { get { return Dev << 3 | Fn; } }
        public string Address { get { return string.Format("{0:X2}:{1:X2}.{2}", Bus, Dev, Fn); } }

        public uint ReadDword(int reg)
        {
            reg &= 0xFC;
            return (uint)(Cfg[reg] | Cfg[reg + 1] << 8 | Cfg[reg + 2] << 16 | Cfg[reg + 3] << 24);
        }
    }

    public sealed class PciAccess
    {
        public long Seq { get; set; }
        public long Instruction { get; set; }
        public PciDevice Device { get; set; }
        public int Reg { get; set; }
        public int Size { get; set; }
        public int ByteOffset { get; set; }
        public uint Written { get; set; }
        public uint Before { get; set; }
        public uint After { get; set; }
        public string Meaning { get; set; }

        public string DeviceText { get { return Device != null ? Device.Address + " " + Device.Name : "(no device)"; } }
        public string RegText { get { return Reg.ToString("X2"); } }
        public string WrittenText { get { return Written.ToString(Size == 8 ? "X2" : Size == 16 ? "X4" : "X8") + (Size < 32 ? " (" + Size + "-bit at +" + ByteOffset + ")" : ""); } }
        public string BeforeText { get { return Before.ToString("X8"); } }
        public string AfterText { get { return After.ToString("X8"); } }
    }

    public sealed class TextScreen
    {
        public int Cols = 80, Rows = 25, X, Y, Mode = 3;
        public char[] Cells = new char[80 * 60];

        public TextScreen() { Clear(); }

        public void Clear()
        {
            for (int i = 0; i < Cells.Length; i++) Cells[i] = ' ';
            X = 0; Y = 0;
        }

        public void SetMode(int mode)
        {
            Mode = mode;
            Rows = mode == 0x12 ? 30 : 25;
            Clear();
        }

        private void Scroll(int lines)
        {
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < Cols; c++)
                    Cells[r * Cols + c] = r + lines < Rows ? Cells[(r + lines) * Cols + c] : ' ';
        }

        private void NewLine()
        {
            X = 0;
            Y++;
            if (Y >= Rows) { Scroll(1); Y = Rows - 1; }
        }

        public void Tty(char ch)
        {
            switch (ch)
            {
                case '\r': X = 0; return;
                case '\n': NewLine(); return;
                case '\b': if (X > 0) X--; return;
                case '\a': return;
            }
            Cells[Y * Cols + X] = ch;
            X++;
            if (X >= Cols) NewLine();
        }

        public void PutAt(char ch)
        {
            Cells[Y * Cols + X] = ch;
        }

        public void ScrollWindow(int lines, int top, int left, int bottom, int right, bool up)
        {
            if (lines == 0)
            {
                for (int r = top; r <= bottom && r < Rows; r++)
                    for (int c = left; c <= right && c < Cols; c++) Cells[r * Cols + c] = ' ';
                return;
            }
            for (int n = 0; n < lines; n++)
            {
                if (up)
                {
                    for (int r = top; r <= bottom && r < Rows; r++)
                        for (int c = left; c <= right && c < Cols; c++)
                            Cells[r * Cols + c] = r + 1 <= bottom && r + 1 < Rows ? Cells[(r + 1) * Cols + c] : ' ';
                }
                else
                {
                    for (int r = Math.Min(bottom, Rows - 1); r >= top; r--)
                        for (int c = left; c <= right && c < Cols; c++)
                            Cells[r * Cols + c] = r - 1 >= top ? Cells[(r - 1) * Cols + c] : ' ';
                }
            }
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            int last = Rows - 1;
            while (last > 0 && IsBlank(last)) last--;
            for (int r = 0; r <= last; r++)
            {
                var line = new string(Cells, r * Cols, Cols).TrimEnd();
                sb.AppendLine(line);
            }
            return sb.ToString();
        }

        private bool IsBlank(int row)
        {
            for (int c = 0; c < Cols; c++) if (Cells[row * Cols + c] != ' ') return false;
            return true;
        }
    }

    /// <summary>
    /// Runs a legacy option ROM the way the POST does (far call to offset 3 of the ROM image) on a
    /// small model of an nForce2 PC: PCI configuration mechanism #1 with the six host bridge /
    /// memory controller functions, a CMOS you can edit, and the BIOS interrupt services a ROM
    /// normally uses (video, timing, keyboard, PCI BIOS). Nothing here touches real hardware.
    /// </summary>
    public sealed class OptionRomEmulator : IX86Bus
    {
        private const int ExitSeg = 0xF000, ExitOff = 0xE000;
        private const int InitialSp = 0x7004;

        public readonly X86Cpu Cpu = new X86Cpu();
        public readonly EmuOptions Options;
        public readonly TextScreen Screen = new TextScreen();
        public readonly List<PciDevice> PciDevices = new List<PciDevice>();
        public readonly List<PciAccess> PciWrites = new List<PciAccess>();
        public readonly HashSet<int> CmosReads = new HashSet<int>();
        public readonly List<string> Log = new List<string>();
        public readonly byte[] Cmos = new byte[256];

        public EmuStatus Status;
        public string Message = "";
        public long TimeUs;
        public byte LastPostCode;
        public int Interrupts;
        public string RegisterReport = "";
        public string PreservationReport = "";
        public string RomReport = "";

        private uint cf8;
        private byte cmosIndex, upperIndex;
        private int toggle;
        private int keyPos;
        private long seq;
        private bool bootRequested;
        private readonly HashSet<string> noted = new HashSet<string>();

        public OptionRomEmulator(EmuOptions options)
        {
            Options = options;
            Cpu.Bus = this;
            Array.Copy(options.Cmos, Cmos, Math.Min(256, options.Cmos.Length));
            BuildPci();
            BuildBios();
        }

        // ---------------------------------------------------------------- setup

        private void AddPci(int fn, ushort device, string name, ushort cls)
        {
            var d = new PciDevice { Bus = 0, Dev = 0, Fn = fn, Vendor = 0x10DE, Device = device, Name = name };
            for (int i = 0x40; i < 0x100; i++) d.Cfg[i] = 0xA5;   // marker: bits a ROM leaves alone keep this pattern
            d.Cfg[0] = 0xDE; d.Cfg[1] = 0x10;
            d.Cfg[2] = (byte)device; d.Cfg[3] = (byte)(device >> 8);
            d.Cfg[4] = 0x06; d.Cfg[5] = 0x00;
            d.Cfg[8] = 0xA2;
            d.Cfg[0x0A] = (byte)cls; d.Cfg[0x0B] = (byte)(cls >> 8);
            Array.Copy(d.Cfg, d.Initial, 256);
            PciDevices.Add(d);
        }

        private void BuildPci()
        {
            AddPci(0, 0x01E0, "host bridge", 0x0600);
            AddPci(1, 0x01EB, "memory controller 1", 0x0500);
            AddPci(2, 0x01EE, "memory controller 2", 0x0500);
            AddPci(3, 0x01EC, "memory controller 3", 0x0500);
            AddPci(4, 0x01ED, "memory controller 4", 0x0500);
            AddPci(5, 0x01EF, "memory controller 5", 0x0500);
        }

        private void BuildBios()
        {
            // All vectors point at an IRET stub; INT then reaches the services below unless the ROM hooks it.
            for (int v = 0; v < 256; v++)
            {
                Cpu.Mem[v * 4] = (byte)(X86Cpu.StubOffset & 0xFF);
                Cpu.Mem[v * 4 + 1] = (byte)(X86Cpu.StubOffset >> 8);
                Cpu.Mem[v * 4 + 2] = (byte)(X86Cpu.StubSegment & 0xFF);
                Cpu.Mem[v * 4 + 3] = (byte)(X86Cpu.StubSegment >> 8);
            }
            Cpu.Mem[0xF0000 + X86Cpu.StubOffset] = 0xCF;   // IRET
            Cpu.Mem[0xF0000 + ExitOff] = 0xF4;             // HLT, the "return to POST" address

            // BIOS data area
            Cpu.Mem[0x410] = 0x21;                         // equipment: floppy + 80x25 colour
            Cpu.Mem[0x413] = 0x80; Cpu.Mem[0x414] = 0x02;  // 640 KB
            Cpu.Mem[0x449] = 3;
            Cpu.Mem[0x44A] = 80;
            Cpu.Mem[0x484] = 24;
            Cpu.ExitSegment = ExitSeg;
            Cpu.ExitOffset = ExitOff;
        }

        // ---------------------------------------------------------------- run

        public void Run(byte[] rom)
        {
            var info = OptionRom.Parse(rom);
            if (!info.HasSignature) throw new InvalidOperationException("The file does not start with the 55AAh option ROM signature.");
            int size = info.DeclaredSize;
            if (size == 0) throw new InvalidOperationException("The ROM declares a size of 0.");

            var sb = new StringBuilder();
            sb.AppendLine(info.Describe());
            if (size > rom.Length) sb.AppendLine("Warning: the ROM is shorter than its declared size; the rest is read as zero.");
            if (!info.DeclaredChecksumOk) sb.AppendLine("Warning: the declared image checksum is wrong. A BIOS checking this region may skip the ROM.");
            sb.AppendFormat("Loaded at {0:X4}:0000, entry point {0:X4}:0003 (far call, like POST).", Options.LoadSegment).AppendLine();
            RomReport = sb.ToString();

            byte[] image = new byte[size];
            Buffer.BlockCopy(rom, 0, image, 0, Math.Min(size, rom.Length));
            Cpu.Load(Options.LoadSegment, 0, image);

            var cpu = Cpu;
            cpu.InstructionLimit = Options.MaxInstructions;
            cpu.S[X86Cpu.SS] = 0;
            cpu.S[X86Cpu.DS] = 0x0040;
            cpu.S[X86Cpu.ES] = 0;
            cpu.R[4] = InitialSp;
            cpu.R[5] = 0;
            cpu.Flags = 0x202;
            uint[] regs0 = (uint[])cpu.R.Clone();
            ushort[] seg0 = (ushort[])cpu.S.Clone();

            cpu.Push(ExitSeg, 16);
            cpu.Push(ExitOff, 16);
            cpu.S[X86Cpu.CS] = Options.LoadSegment;
            cpu.Ip = 3;

            try
            {
                while (!cpu.Exited && !cpu.Halted && !bootRequested)
                {
                    cpu.Step();
                    if (cpu.Count >= cpu.InstructionLimit)
                    {
                        Status = EmuStatus.LimitReached;
                        Message = string.Format("Stopped after {0:N0} instructions at {1:X4}:{2:X4} - the ROM is probably stuck in a loop.",
                            cpu.Count, cpu.S[X86Cpu.CS], cpu.Ip & 0xFFFF);
                        break;
                    }
                }

                if (Status != EmuStatus.LimitReached)
                {
                    if (bootRequested) { Status = EmuStatus.BootRequested; }
                    else if (cpu.Exited)
                    {
                        Status = EmuStatus.Returned;
                        Message = string.Format("The ROM returned to the caller after {0:N0} instructions.", cpu.Count);
                    }
                    else
                    {
                        Status = EmuStatus.Halted;
                        Message = string.Format("HLT at {0:X4}:{1:X4}.", cpu.S[X86Cpu.CS], (cpu.Ip - 1) & 0xFFFF);
                    }
                }
            }
            catch (EmuFault ex)
            {
                Status = EmuStatus.Fault;
                Message = ex.Message + "\r\nLast instructions:\r\n" + cpu.DescribeRecent(8);
            }

            RegisterReport = FormatRegisters(cpu);
            if (Status == EmuStatus.Returned) PreservationReport = Compare(regs0, seg0);
            else PreservationReport = "";
        }

        private string Compare(uint[] regs0, ushort[] seg0)
        {
            var changed = new List<string>();
            for (int i = 0; i < 8; i++)
                if (Cpu.R[i] != regs0[i]) changed.Add(string.Format("E{0} {1:X8} -> {2:X8}", X86Cpu.RegNames16[i], regs0[i], Cpu.R[i]));
            for (int i = 0; i < 6; i++)
                if (Cpu.S[i] != seg0[i] && i != X86Cpu.CS) changed.Add(string.Format("{0} {1:X4} -> {2:X4}", X86Cpu.SegNames[i], seg0[i], Cpu.S[i]));
            if ((Cpu.R[4] & 0xFFFF) != InitialSp) changed.Add(string.Format("stack not balanced: SP {0:X4} -> {1:X4}", InitialSp, Cpu.R[4] & 0xFFFF));
            return changed.Count == 0
                ? "Registers, segments and stack are the same as on entry."
                : "Changed from the values at entry:\r\n  " + string.Join("\r\n  ", changed.ToArray());
        }

        private static string FormatRegisters(X86Cpu c)
        {
            var sb = new StringBuilder();
            sb.AppendFormat("EAX={0:X8} EBX={1:X8} ECX={2:X8} EDX={3:X8}\r\n", c.R[0], c.R[3], c.R[1], c.R[2]);
            sb.AppendFormat("ESI={0:X8} EDI={1:X8} EBP={2:X8} ESP={3:X8}\r\n", c.R[6], c.R[7], c.R[5], c.R[4]);
            sb.AppendFormat("CS={0:X4} DS={1:X4} ES={2:X4} SS={3:X4}  IP={4:X4}  FLAGS={5:X4}", c.S[1], c.S[3], c.S[0], c.S[2], c.Ip & 0xFFFF, c.Flags & 0xFFFF);
            return sb.ToString();
        }

        // ---------------------------------------------------------------- logging

        public void Event(string text)
        {
            if (Log.Count < 30000)
                Log.Add(string.Format("{0,10}  {1}", Cpu.Count, text));
            else if (Log.Count == 30000)
                Log.Add("... log limit reached, further events are not recorded");
        }

        private void EventOnce(string key, string text)
        {
            if (noted.Add(key)) Event(text);
        }

        // ---------------------------------------------------------------- PCI configuration

        private PciDevice Find(uint addr)
        {
            if ((addr & 0x80000000) == 0) return null;
            int bus = (int)(addr >> 16) & 0xFF;
            int dev = (int)(addr >> 11) & 0x1F;
            int fn = (int)(addr >> 8) & 7;
            foreach (var d in PciDevices)
                if (d.Bus == bus && d.Dev == dev && d.Fn == fn) return d;
            return null;
        }

        private static bool ReadOnlyReg(int reg)
        {
            return reg < 4 || (reg >= 8 && reg < 0x0C) || reg == 0x0E;
        }

        private uint ConfigRead(int byteOffset, int size)
        {
            var d = Find(cf8);
            if (d == null) return size == 8 ? 0xFFu : size == 16 ? 0xFFFFu : 0xFFFFFFFFu;
            int reg = (int)(cf8 & 0xFC) + byteOffset;
            uint v = 0;
            for (int i = 0; i < size / 8; i++) v |= (uint)d.Cfg[(reg + i) & 0xFF] << (8 * i);
            if (Options.LogPortIo)
                Event(string.Format("PCI read   {0} {1} reg {2:X2} ({3}-bit) = {4:X}", d.Address, d.Name, reg, size, v));
            return v;
        }

        private void ConfigWrite(int byteOffset, int size, uint value)
        {
            var d = Find(cf8);
            int reg = (int)(cf8 & 0xFC);
            if (d == null)
            {
                Event(string.Format("PCI write to a device that does not exist: CF8={0:X8} reg {1:X2} = {2:X}", cf8, reg + byteOffset, value));
                return;
            }

            uint before = d.ReadDword(reg);
            for (int i = 0; i < size / 8; i++)
            {
                int r = reg + byteOffset + i;
                if (r > 0xFF) break;
                if (!ReadOnlyReg(r)) d.Cfg[r] = (byte)(value >> (8 * i));
            }
            uint after = d.ReadDword(reg);

            var a = new PciAccess
            {
                Seq = ++seq, Instruction = Cpu.Count, Device = d, Reg = reg, Size = size, ByteOffset = byteOffset,
                Written = value, Before = before, After = after,
                Meaning = Nf2Registers.Describe(d.Fn, reg, after, before),
            };
            PciWrites.Add(a);
            Event(string.Format("PCI write  {0} {1} reg {2:X2}: {3:X8} -> {4:X8}  {5}", d.Address, d.Name, reg, before, after, a.Meaning));
        }

        // ---------------------------------------------------------------- ports

        public uint PortIn(ushort port, int size)
        {
            uint ones = size == 8 ? 0xFFu : size == 16 ? 0xFFFFu : 0xFFFFFFFFu;

            if (port == 0xCF8 && size == 32) return cf8;
            if (port >= 0xCFC && port <= 0xCFF) return ConfigRead(port - 0xCFC, size);

            switch (port)
            {
                case 0x71:
                    {
                        byte v = Cmos[cmosIndex & 0x7F];
                        CmosReads.Add(cmosIndex & 0x7F);
                        Event(string.Format("CMOS read  [{0:X2}] = {1:X2}", cmosIndex & 0x7F, v));
                        return v;
                    }
                case 0x73:
                    {
                        byte v = Cmos[upperIndex];
                        CmosReads.Add(upperIndex);
                        Event(string.Format("CMOS read  [{0:X2}] = {1:X2} (port 73h)", upperIndex, v));
                        return v;
                    }
                case 0x70: case 0x72: return 0xFF;
                case 0x61: toggle ^= 0x10; return (uint)toggle;
                case 0x3DA: toggle ^= 0x09; return (uint)(toggle & 0x09);
                case 0x60: case 0x64: return 0;
                case 0x40: case 0x41: case 0x42: return (uint)Cpu.Count & 0xFF;
                case 0x20: case 0x21: case 0xA0: case 0xA1: return 0;
                case 0x92: return 2;
            }

            if (Options.LogPortIo)
                EventOnce("in" + port, string.Format("IN  port {0:X4} ({1}-bit): no device, returned all ones (logged once)", port, size));
            return ones;
        }

        public void PortOut(ushort port, int size, uint value)
        {
            if (port == 0xCF8 && size == 32) { cf8 = value; return; }
            if (port >= 0xCFC && port <= 0xCFF) { ConfigWrite(port - 0xCFC, size, value); return; }

            switch (port)
            {
                case 0x70: cmosIndex = (byte)(value & 0x7F); return;
                case 0x72: upperIndex = (byte)value; return;
                case 0x73:
                    Event(string.Format("CMOS write [{0:X2}] = {1:X2} (port 73h)", upperIndex, value & 0xFF));
                    Cmos[upperIndex] = (byte)value;
                    return;
                case 0x71:
                    {
                        int i = cmosIndex & 0x7F;
                        Event(string.Format("CMOS write [{0:X2}] = {1:X2}", i, value & 0xFF));
                        Cmos[i] = (byte)value;
                        return;
                    }
                case 0x80:
                    LastPostCode = (byte)value;
                    Event(string.Format("POST code {0:X2}", value & 0xFF));
                    return;
                case 0x20: case 0x21: case 0xA0: case 0xA1: case 0x43: case 0x40: case 0x41: case 0x42: case 0x61:
                case 0x3C0: case 0x3C2: case 0x3C4: case 0x3C5: case 0x3C8: case 0x3C9: case 0x3CE: case 0x3CF: case 0x3D4: case 0x3D5:
                    return;
            }

            if (Options.LogPortIo)
                Event(string.Format("OUT port {0:X4} ({1}-bit) = {2:X}: no device, ignored", port, size, value));
        }

        // ---------------------------------------------------------------- BIOS services

        public bool HandleInterrupt(X86Cpu cpu, byte vector)
        {
            Interrupts++;
            switch (vector)
            {
                case 0x10: Int10(cpu); return true;
                case 0x11: cpu.AX = 0x0021; return true;
                case 0x12: cpu.AX = 640; return true;
                case 0x13: Int13(cpu); return true;
                case 0x15: Int15(cpu); return true;
                case 0x16: Int16(cpu); return true;
                case 0x1A: Int1A(cpu); return true;
                case 0x18:
                case 0x19:
                    Event(string.Format("INT {0:X2}h: the ROM asked the BIOS to boot", vector));
                    bootRequested = true;
                    Message = string.Format("INT {0:X2}h called - the ROM handed over to the boot process.", vector);
                    return true;
                case 0x14: case 0x17:
                    Event(string.Format("INT {0:X2}h AH={1:X2} ignored (no serial/parallel port in the model)", vector, cpu.AH));
                    return true;
                default:
                    Event(string.Format("INT {0:X2}h AX={1:X4} ignored (not emulated)", vector, cpu.AX));
                    return true;
            }
        }

        private void Int10(X86Cpu c)
        {
            switch (c.AH)
            {
                case 0x00:
                    {
                        int mode = c.AL & 0x7F;
                        Screen.SetMode(mode);
                        Cpu.Mem[0x449] = (byte)mode;
                        Event(string.Format("INT 10h video mode {0:X2}h set", mode));
                        break;
                    }
                case 0x01: case 0x05: case 0x0B: break;
                case 0x02: Screen.Y = Math.Min(c.DX >> 8, Screen.Rows - 1); Screen.X = Math.Min(c.DX & 0xFF, Screen.Cols - 1); break;
                case 0x03: c.DX = (ushort)(Screen.Y << 8 | Screen.X); c.CX = 0x0607; break;
                case 0x06:
                case 0x07:
                    Screen.ScrollWindow(c.AL, c.CX >> 8, c.CX & 0xFF, c.DX >> 8, c.DX & 0xFF, c.AH == 0x06);
                    break;
                case 0x08: c.AX = (ushort)(0x0700 | ' '); break;
                case 0x09:
                case 0x0A:
                    {
                        int n = c.CX;
                        int x = Screen.X, y = Screen.Y;
                        for (int i = 0; i < n && x + i < Screen.Cols; i++) Screen.Cells[y * Screen.Cols + x + i] = (char)c.AL;
                        break;
                    }
                case 0x0E: Screen.Tty((char)c.AL); break;
                case 0x0F: c.AX = (ushort)(Screen.Cols << 8 | (Screen.Mode & 0x7F)); c.R[3] &= 0xFFFF00FF; break;
                case 0x12:
                    if (c.BL == 0x10) { c.R[3] = (c.R[3] & 0xFFFF0000) | 0x0003; c.CX = 0; }
                    break;
                case 0x13:
                    {
                        int len = c.CX;
                        bool move = (c.AL & 1) != 0;
                        int sx = c.DX & 0xFF, sy = c.DX >> 8;
                        int oldX = Screen.X, oldY = Screen.Y;
                        Screen.X = Math.Min(sx, Screen.Cols - 1); Screen.Y = Math.Min(sy, Screen.Rows - 1);
                        for (int i = 0; i < len; i++)
                        {
                            Screen.Tty((char)c.ReadMem(X86Cpu.ES, (uint)((c.BP + i) & 0xFFFF), 8));
                            if ((c.AL & 2) != 0) i++;
                        }
                        if (!move) { Screen.X = oldX; Screen.Y = oldY; }
                        break;
                    }
                case 0x1A: c.AX = 0x1A1A; c.R[3] = (c.R[3] & 0xFFFF0000) | 0x0008; break;
                case 0x4F: c.AX = 0x014F; break;
                default:
                    EventOnce("v10" + c.AH, string.Format("INT 10h AH={0:X2} not emulated, ignored", c.AH));
                    break;
            }
        }

        private void Int13(X86Cpu c)
        {
            switch (c.AH)
            {
                case 0x00: c.AH = 0; c.SetCarry(false); break;
                default:
                    EventOnce("v13" + c.AH, string.Format("INT 13h AH={0:X2}: no drives in the model, returned an error", c.AH));
                    c.AH = 0x01; c.SetCarry(true);
                    break;
            }
        }

        private void Int15(X86Cpu c)
        {
            switch (c.AH)
            {
                case 0x86:
                    {
                        long us = ((long)c.CX << 16) | c.DX;
                        TimeUs += us;
                        Event(string.Format("INT 15h/86h wait {0:N0} us (skipped, virtual time {1:N0} us)", us, TimeUs));
                        c.SetCarry(false);
                        break;
                    }
                case 0x88: c.AX = 0xFC00; c.SetCarry(false); break;
                case 0x90: case 0x91: c.AH = 0; c.SetCarry(false); break;
                case 0x4F: c.SetCarry(true); break;
                default:
                    EventOnce("v15" + c.AH, string.Format("INT 15h AH={0:X2} not supported, returned CF=1 AH=86h", c.AH));
                    c.AH = 0x86; c.SetCarry(true);
                    break;
            }
        }

        private void Int16(X86Cpu c)
        {
            switch (c.AH)
            {
                case 0x00: case 0x10:
                    if (keyPos < Options.KeyCodes.Length)
                    {
                        c.AX = Options.KeyCodes[keyPos++];
                        Event(string.Format("INT 16h read key {0:X4}", c.AX));
                    }
                    else
                    {
                        c.AX = 0x011B;
                        EventOnce("keyfeed", "INT 16h waited for a key: the emulator supplied Esc (1B01h)");
                    }
                    break;
                case 0x01: case 0x11:
                    if (keyPos < Options.KeyCodes.Length) { c.AX = Options.KeyCodes[keyPos]; c.SetZero(false); }
                    else c.SetZero(true);
                    break;
                case 0x02: c.AL = 0; break;
                default:
                    EventOnce("v16" + c.AH, string.Format("INT 16h AH={0:X2} not emulated, ignored", c.AH));
                    break;
            }
        }

        private static byte Bcd(int v) { return (byte)((v / 10) << 4 | (v % 10)); }

        private void Int1A(X86Cpu c)
        {
            switch (c.AH)
            {
                case 0x00:
                    {
                        long ticks = TimeUs * 182 / 10000000;
                        c.CX = (ushort)(ticks >> 16); c.DX = (ushort)ticks; c.AL = 0;
                        break;
                    }
                case 0x02:
                    c.R[1] = (uint)(Bcd(12) << 8 | Bcd(0)); c.R[2] = (uint)(Bcd(0) << 8); c.SetCarry(false);
                    break;
                case 0x04:
                    c.R[1] = (uint)(Bcd(20) << 8 | Bcd(26)); c.R[2] = (uint)(Bcd(1) << 8 | Bcd(1)); c.SetCarry(false);
                    break;
                case 0xB1:
                    PciBios(c);
                    break;
                default:
                    EventOnce("v1A" + c.AH, string.Format("INT 1Ah AH={0:X2} not emulated, ignored", c.AH));
                    c.SetCarry(true);
                    break;
            }
        }

        private PciDevice FindBdf(int bdf)
        {
            foreach (var d in PciDevices)
                if (d.Bus == (bdf >> 8) && d.DevFn == (bdf & 0xFF)) return d;
            return null;
        }

        private void PciBios(X86Cpu c)
        {
            byte fn = c.AL;
            c.SetCarry(false);
            switch (fn)
            {
                case 0x01:
                    c.AX = 0x0001;
                    c.R[3] = 0x0210;
                    c.R[1] = (c.R[1] & 0xFFFFFF00) | 0;
                    c.R[2] = 0x20494350;     // "PCI "
                    break;
                case 0x02:
                    {
                        int idx = c.SI;
                        foreach (var d in PciDevices)
                        {
                            if (d.Vendor == c.DX && d.Device == c.CX)
                            {
                                if (idx-- > 0) continue;
                                c.BX = (ushort)(d.Bus << 8 | d.DevFn);
                                c.AH = 0;
                                return;
                            }
                        }
                        c.AH = 0x86;   // device not found
                        c.SetCarry(true);
                        break;
                    }
                case 0x08: case 0x09: case 0x0A:
                    {
                        var d = FindBdf(c.BX);
                        if (d == null) { c.AH = 0x86; c.SetCarry(true); break; }
                        int reg = c.DI & 0xFF;
                        int n = fn == 0x08 ? 1 : fn == 0x09 ? 2 : 4;
                        uint v = 0;
                        for (int i = 0; i < n; i++) v |= (uint)d.Cfg[(reg + i) & 0xFF] << (8 * i);
                        c.R[1] = fn == 0x0A ? v : (c.R[1] & ~(n == 1 ? 0xFFu : 0xFFFFu)) | v;
                        c.AH = 0;
                        break;
                    }
                case 0x0B: case 0x0C: case 0x0D:
                    {
                        var d = FindBdf(c.BX);
                        if (d == null) { c.AH = 0x86; c.SetCarry(true); break; }
                        uint saved = cf8;
                        cf8 = 0x80000000u | (uint)(d.Bus << 16) | (uint)(d.DevFn << 8) | (uint)(c.DI & 0xFC);
                        int n = fn == 0x0B ? 8 : fn == 0x0C ? 16 : 32;
                        ConfigWrite(c.DI & 3, n, c.R[1]);
                        cf8 = saved;
                        c.AH = 0;
                        break;
                    }
                default:
                    c.AH = 0x81;     // function not supported
                    c.SetCarry(true);
                    break;
            }
        }

        // ---------------------------------------------------------------- results

        public string BuildSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine(RomReport);
            sb.AppendLine("Result: " + Status);
            sb.AppendLine(Message);
            sb.AppendLine();
            sb.AppendFormat("Instructions: {0:N0}   BIOS interrupts: {1}   Virtual delay: {2:0.###} s", Cpu.Count, Interrupts, TimeUs / 1000000.0).AppendLine();
            if (LastPostCode != 0) sb.AppendFormat("Last POST code (port 80h): {0:X2}", LastPostCode).AppendLine();
            sb.AppendLine();
            sb.AppendLine("Final registers:");
            sb.AppendLine(RegisterReport);
            if (PreservationReport.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine(PreservationReport);
            }

            sb.AppendLine();
            sb.AppendLine("Net PCI configuration changes:");
            bool any = false;
            foreach (var d in PciDevices)
            {
                for (int reg = 0; reg < 0x100; reg += 4)
                {
                    uint a = (uint)(d.Initial[reg] | d.Initial[reg + 1] << 8 | d.Initial[reg + 2] << 16 | d.Initial[reg + 3] << 24);
                    uint b = d.ReadDword(reg);
                    if (a == b) continue;
                    any = true;
                    sb.AppendFormat("  {0} reg {1:X2}: {2:X8} -> {3:X8}  {4}", d.Address, reg, a, b, Nf2Registers.Describe(d.Fn, reg, b, a)).AppendLine();
                }
            }
            if (!any) sb.AppendLine("  none");

            sb.AppendLine();
            sb.AppendLine("CMOS bytes the ROM changed:");
            bool cm = false;
            for (int i = 0; i < 256; i++)
                if (Cmos[i] != (i < Options.Cmos.Length ? Options.Cmos[i] : 0)) { sb.AppendFormat("  [{0:X2}] {1:X2} -> {2:X2}", i, i < Options.Cmos.Length ? Options.Cmos[i] : 0, Cmos[i]).AppendLine(); cm = true; }
            if (!cm) sb.AppendLine("  none");
            return sb.ToString();
        }
    }

    /// <summary>Names for the memory controller registers the NF7 option ROM programs.</summary>
    public static class Nf2Registers
    {
        public static string Describe(int fn, int reg, uint now, uint before)
        {
            if (fn == 1 && reg == 0x90)
                return string.Format("tRC={0} tRFC={1}  (was {2}/{3})", now & 0x1F, (now >> 8) & 0x1F, before & 0x1F, (before >> 8) & 0x1F);
            if (fn == 1 && reg == 0x60)
                return string.Format("tREF={0:X4}h = {1} cycles", now & 0xFFFF, now & 0xFFFF);
            if (fn == 4 && (reg == 0x64 || reg == 0x70 || reg == 0x7C || reg == 0x80))
                return string.Format("slew/drive bytes {0:X2} {1:X2} {2:X2} {3:X2}", now & 0xFF, (now >> 8) & 0xFF, (now >> 16) & 0xFF, now >> 24);
            return "";
        }
    }
}
