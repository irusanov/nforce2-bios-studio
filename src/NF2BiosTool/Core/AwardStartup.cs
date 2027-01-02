using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Runs the whole startup (POST) of an Award 6.00PG image on X86Cpu, from the state the boot block leaves to "DISK BOOT FAILURE": the
    /// full-screen logo, the POST text with the small logos, the summary tables and the option ROMs of the image come from the board's own
    /// code. The machine is made up: an Athlon XP 3200+, 512 MB, a floppy drive, a disk, a CD drive, an nForce2 without anything behind its
    /// registers. AwardSetupScreen runs setup itself; this ends where POST would start it.
    ///
    /// POST is a table of near routines in E000 (steps 01 to about 96h) with a loop around it: mov ax,cs:[di] / inc di / inc di / or ax,ax ...
    /// call ax. A step that asks hardware for something that isn't there can fail. It is left then and the next one runs, as if it had returned.
    /// The boot block has done this before: the block with the decompressor lies at 1000:0 (2000:0 in 256 KB images), 0:6000h points to its entry
    /// and 0:6004h holds the flash address of each module. SS is 0, SP F00h and BP 1000h, where POST keeps its variables.
    /// </summary>
    public sealed class AwardStartup : IX86Bus
    {
        public const int Width = 640, Height = 480;

        /// <summary>What the monitor shows: a text screen, or a picture with the text of the BIOS over it.</summary>
        public sealed class Frame
        {
            /// <summary>The colors of the picture as RGB, null on a text screen.</summary>
            public byte[] Picture;
            /// <summary>Character (code page 437) and attribute of each cell. Over a picture, spaces show it.</summary>
            public ushort[] Cells;
            public int Rows;
        }

        public enum State { Running, Setup, NoSystem, Stopped }

        private const int Columns = 80;
        private const uint TextScreen = 0xB8000, Window = 0xA0000;
        internal const uint Ram = 512u << 20;
        private const ulong Instruction = 50, PortAccess = 500, QuickPortAccess = 7600, TimerTick = 54925000, Slice = 10000000; // ns
        private const long StepLimit = 60000000;           // instructions a step may take without waiting for a key
        private const int FailureLimit = 60;
        private const byte Sensors = 0x5A;                 // SMBus address of the chip on the ASUS boards
        private static readonly int[] Loop = { 0x2E, 0x8B, 0x05, 0x47, 0x47, 0x0B, 0xC0, 0x74, -1, 0x57, 0x51, 0xE8, -1, -1 };
        private static readonly int[] FirstCall = { 0xB9, 0x01, 0x00, 0x90, 0xBF, -1, -1, 0xE8, -1, -1 };
        private static readonly int[] Decompressor = { 0x66, 0x50, 0x53, 0x06, 0x8E, 0xDA };
        // E000: mov bx,1000h / mov es,bx / push cs / pop ds / xor di,di: looks for the decompressor there
        private static readonly int[] BlockSearch = { 0xBB, 0x00, -1, 0x8E, 0xC3, 0x0E, 0x1F, 0x33, 0xFF };

        // E000: push ds / mov ax,0F000h / mov ds,ax / mov eax,[start of the ACPI memory] / and eax,0FFFFFF00h
        private static readonly int[] AcpiBase = { 0x1E, 0xB8, 0x00, 0xF0, 0x8E, 0xD8, 0x66, 0xA1, -1, -1, 0x66, 0x25, 0x00, 0xFF, 0xFF, 0xFF };

        private readonly byte[] system, flash, cmos;
        private readonly Dictionary<int, byte[]> modules;
        private readonly Dictionary<int, uint> addresses;
        private readonly int launch, loader, entry, call;
        private readonly Dictionary<uint, byte[]> pci = new Dictionary<uint, byte[]>();
        private readonly List<string> failures = new List<string>();
        private DateTime clock = DateTime.Now;
        /// <summary>The time on the board when it starts, if setup changed it.</summary>
        internal DateTime Clock { set { clock = value; } }
        private volatile bool stop, hurry, entering;       // hurry: not at the pace of the board
        private bool reset;
        private int left;                                  // steps that were left, those after a restart as well
        private readonly HashSet<int> resets = new HashSet<int>();     // steps that did it
        private X86Cpu cpu;
        private static readonly int[] ChipAddresses = { 0, 0x2AA, 0x555, 0xAAA, 0x2AAA, 0x5555 };
        private static readonly byte[] ChipCommands = { 0xAA, 0x55, 0x90, 0xF0, 0xFF };   // unlock, read the type, back to reading
        private uint lastShadow;
        private readonly List<Tuple<int, byte>> smiCommands = new List<Tuple<int, byte>>();
        /// <summary>What POST sent to the SMM code: step and command (tests). There is no SMM here.</summary>
        internal IReadOnlyList<Tuple<int, byte>> SmiCommands { get { return smiCommands; } }
        /// <summary>The 128 KB of the system BIOS as POST left them: it runs in RAM and changes some of it.</summary>
        internal byte[] SystemBios() { var part = new byte[0x20000]; Array.Copy(cpu.Mem, 0xE0000, part, 0, part.Length); return part; }
        /// <summary>A byte of the memory POST left, by linear address (tests).</summary>
        internal byte Memory(int address) { return cpu.Mem[address]; }
        private int step;
        private ushort stack;
        private long stepStart;
        private ulong now, nextTick;

        /// <summary>What the program is doing, or how it ended.</summary>
        public State Status { get; private set; }
        /// <summary>The steps that were left because of an error.</summary>
        public IReadOnlyList<string> Failures { get { lock (failures) return failures.ToList(); } }
        /// <summary>Something is on the screen: before that POST has no graphics card.</summary>
        public bool Visible { get; private set; }
        /// <summary>It does nothing until a key is pressed.</summary>
        public bool Waiting { get; private set; }
        /// <summary>The variables of POST when it comes to setup.</summary>
        public byte[] Variables { get; private set; }
        /// <summary>
        /// More memory that setup needs as POST left it, by linear address: the extended BIOS data area with the drives and its segment, and in F000
        /// where the ACPI tables are (the memory map of INT 15h, E820h). Setup of the late EPoX BIOSes detects drives and makes the tables again.
        /// </summary>
        public Dictionary<int, byte[]> Notes { get; } = new Dictionary<int, byte[]>();

        internal AwardStartup(byte[] system, byte[] flash, Dictionary<int, byte[]> modules, Dictionary<int, uint> addresses, byte[] cmos, int launch, int loader)
        {
            this.system = system;
            this.flash = (byte[])flash.Clone();
            this.modules = modules;
            this.addresses = addresses;
            this.cmos = (byte[])cmos.Clone();
            this.launch = launch;
            this.loader = loader;
            int loop = AwardSetupScreen.Find(system, Loop, 0, 0x10000);
            entry = Enumerable.Range(Math.Max(0, loop - 0x30), loop < 0 ? 0 : 0x30).Where(i => system[i] == 0xB9 && system[i + 1] == 1 && system[i + 2] == 0 && system[i + 3] == 0xBF)
                .DefaultIfEmpty(-1).Last();                // mov cx,1 / mov di,table
            // Gigabyte has the first tasks in a table of their own, elsewhere: mov cx,1 / nop / mov di,table / call the loop
            if (entry < 0 && loop >= 0)
                for (int i = 0; (i = AwardSetupScreen.Find(system, FirstCall, i, 0x10000)) >= 0; i++)
                {
                    int start = i + 10 + (system[i + 8] | system[i + 9] << 8) & 0xFFFF;
                    if (start > loop || loop - start > 0x30) continue;
                    entry = i;
                    break;
                }
            call = loop < 0 ? -1 : AwardSetupScreen.Find(system, new[] { 0xFF, 0xD0 }, loop + Loop.Length, loop + Loop.Length + 4);
            if (call < 0 || entry < 0 || loader < 0) throw new FormatException("The startup code of this BIOS is not recognized, so it can't be run.");
            Prepare();
        }

        private void Prepare()
        {
            cpu = new X86Cpu(0x200000)
            {
                Bus = this, SegmentLimitSwitch = true, DescriptorBases = true, OpenBus = true, Ram = Ram, Coprocessor = true, Flash = flash,
                FlashCommand = (at, value) => { },         // the chip is read-only
                ShadowWrite = KeepsShadow,
                InstructionLimit = long.MaxValue - 1, TimeStamp = () => now * 11 / 5, Identity = Processor,
            };
            cpu.Load(0xE000, 0, system);

            // a graphics card: its BIOS only sets the INT 10h vector, the calls are answered in Video
            var card = new byte[0x8000];
            card[0] = 0x55; card[1] = 0xAA; card[2] = 0x40; card[3] = 0xCB; card[0x100] = 0xCF;
            card[card.Length - 1] = (byte)-card.Sum(b => b);
            cpu.Load(0xC000, 0, card);

            byte[] name = Encoding.ASCII.GetBytes("= Award Decompression Bios =");
            int[] pattern = name.Select(b => (int)b).ToArray();
            int block = AwardSetupScreen.Find(flash, pattern, 0, flash.Length) & ~0xFFFF;
            int unpack = block < 0 ? -1 : AwardSetupScreen.Find(flash, Decompressor, block, Math.Min(block + 0x10000, flash.Length));
            int search = AwardSetupScreen.Find(system, BlockSearch, 0, 0x10000);
            if (unpack >= 0)
            {
                Buffer.BlockCopy(flash, block, cpu.Mem, search < 0 ? 0x10000 : system[search + 2] << 12, 0x10000);
                Write(0x6000, (uint)(unpack - block), 32);
            }
            foreach (var module in addresses) Write(0x6004 + (uint)(module.Key & 0xFF) * 4, module.Value, 32);

            int[] bridge = { 0x01E0, 0x01EB, 0x01EE, 0x01ED, 0x01EC, 0x01EF };
            for (int f = 0; f < bridge.Length; f++) Device(0, f, bridge[f], f == 0 ? 0x060000 : 0x050000);
            pci[0x300][0x7C] = 0x66;                       // memory as fast as the front side bus
            Device(1, 0, 0x0060, 0x060100);
            Device(1, 1, 0x0064, 0x0C0500);
            Device(2, 0, 0x0067, 0x0C0310);
            Device(2, 1, 0x0067, 0x0C0310);
            Device(2, 2, 0x0068, 0x0C0320);
            for (int f = 0; f < 3; f++) { pci[(uint)(0x1000 | f << 8)][0x13] = 0xE0; pci[(uint)(0x1000 | f << 8)][0x11] = (byte)(f << 4); }
            Device(9, 0, 0x0065, 0x01018A);

            cpu.S[X86Cpu.CS] = 0xE000;
            cpu.S[X86Cpu.SS] = 0;
            cpu.Ip = (uint)entry;
            cpu.SetReg(4, 16, 0xF00);
            cpu.SetReg(5, 16, 0x1000);
        }

        /// <summary>
        /// Some BIOSes ask for the flash chip's type through F000, where the chip answers on a board. Their commands must not end up in the code there.
        /// Anything else, copying for example, is written. False for a command.
        /// </summary>
        private bool KeepsShadow(uint address, byte value)
        {
            bool next = address == lastShadow + 1;
            lastShadow = address;
            if (next || Array.IndexOf(ChipAddresses, (int)(address & 0xFFFF)) < 0 || Array.IndexOf(ChipCommands, value) < 0) return true;
            lastShadow = 0;
            return false;
        }

        private void Write(uint address, uint value, int size) { for (int i = 0; i < size / 8; i++) cpu.Wr8(address + (uint)i, (byte)(value >> 8 * i)); }
        private uint Word(uint address) { return (uint)(cpu.Rd8(address) | cpu.Rd8(address + 1) << 8); }

        #region Run

        /// <summary>Ends Run from another thread.</summary>
        public void Stop() { stop = true; }

        /// <summary>
        /// Presses DEL. The BIOS finishes some steps before it opens setup, and late in the startup it doesn't look at the key any more, so from
        /// here Run doesn't keep the pace of the board and ends as well when a key is needed or nothing to start from is found.
        /// </summary>
        public void EnterSetup()
        {
            Press(0x53);
            entering = hurry = true;
        }

        /// <summary>
        /// Runs the startup until setup is entered, no system is found or Stop is called. realTime: not faster than the board's clock, so that
        /// the screens can be read; it waits for keys then. Else it ends as well when it waits for a key.
        /// </summary>
        public void Run(bool realTime)
        {
            hurry |= !realTime;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            ulong slice = now + Slice, offset = now;
            uint low = 0, high = 0x10000;
            int quick = 0;
            Status = State.Running;
            while (!stop)
            {
                ushort cs = cpu.S[X86Cpu.CS];
                if (cs == 0xE000)
                {
                    if (cpu.Ip == call)
                    {
                        if (cpu.CX < step) { Status = State.NoSystem; return; } // behind the last step, which looks for a system
                        step = cpu.CX;
                        stack = cpu.SP;
                        stepStart = cpu.Count;
                    }
                    else if (cpu.Ip == loader) { LoadModule(cpu, modules); continue; }
                }
                else if (cs == 0xC000)
                {
                    if (cpu.Ip == 3) StartCard();
                    else if (cpu.Ip == 0x100) Video();
                }
                else if (cs == 0xF000)
                {
                    if (cpu.Ip == 0xE82E) stepStart = cpu.Count;   // INT 16h: it may be waiting for a key, that can take any time
                    if (cpu.Ip == 0xE6F2) failedBoot = true;       // INT 19h: there is nothing to start from
                    if (cpu.Ip == launch) { KeepForSetup(); Status = State.Setup; return; }
                    if (cpu.Ip == 0xFFF0 || cpu.Ip == 0xE05B) { Reset(); continue; }
                }
                try
                {
                    cpu.Step();
                    now += Instruction;
                    if (cpu.Halted) { cpu.Halted = false; now = Math.Max(now, nextTick); }
                    if ((cpu.Flags & X86Cpu.IF) != 0 && !cpu.ProtectedMode) Interrupts();
                }
                catch (EmuFault ex)
                {
                    if (ex is EndlessLoop) reset = true; else { Leave(ex.Message); continue; } // it waits for a chip to restart the board
                }
                if (reset) { Reset(); continue; }
                if (cpu.S[X86Cpu.CS] != 0xF000) low = 0;
                else if (cpu.Ip < low || cpu.Ip > high) { low = Math.Min(low, cpu.Ip); high = Math.Max(high, cpu.Ip); }
                if (cpu.Count - stepStart > StepLimit) { Leave("it does not come to an end"); continue; }
                if (now < slice && (quick == 0 || --quick > 0)) continue;

                // the loop in the BIOS's INT 16h, which lies between two entries with fixed addresses
                bool waiting = low >= 0xE82E && high < 0xE987 && Word(0x41A) == Word(0x41C) && incoming.Count == 0;
                Waiting = waiting;
                if (waiting) stepStart = cpu.Count;
                if (waiting && failedBoot) { Status = State.NoSystem; if (hurry) return; }
                if (waiting && hurry && pressed.IsEmpty) return;
                now = Math.Max(now, slice);
                slice = now + Slice;
                quick = waiting ? 2000 : 0;                // enough to see a key; the rest of the slice passes at once
                low = 0xFFFF;
                high = 0;
                if (hurry) continue;
                long ahead = (long)((now - offset) / 1000000) - watch.ElapsedMilliseconds;
                if (!Visible || ahead < -100) offset = now - (ulong)watch.ElapsedMilliseconds * 1000000; // never hurries to catch up
                else if (ahead > 1) Thread.Sleep((int)Math.Min(ahead, 50));
            }
            Status = State.Stopped;
        }

        private void KeepForSetup()
        {
            Variables = cpu.Mem.Skip(0x1000).Take(0x1000).ToArray();
            Notes.Clear();
            Action<int, int> note = (from, to) => Notes[from] = cpu.Mem.Skip(from).Take(to - from).ToArray();
            int extended = (int)Word(0x40E) << 4;
            if (extended >= 0x90000 && extended < Window) { note(0x40E, 0x410); note(extended, (int)Window); }
            for (int p = 0; (p = AwardSetupScreen.Find(system, AcpiBase, p, 0x10000)) >= 0; p++)
            {
                int at = 0xF0000 + (system[p + 8] | system[p + 9] << 8);
                note(at, at + 4);
            }
        }

        /// <summary>The board restarts, as after a changed processor setting. A step that does it again waits for a chip that is not here.</summary>
        private void Reset()
        {
            reset = false;
            if (!resets.Add(step)) { Leave("it restarts the board"); return; }
            Visible = failedBoot = false;
            step = 0;
            stepStart = 0;
            pci.Clear();
            incoming.Clear();
            Prepare();
        }

        /// <summary>Leaves the step that runs as if it had returned.</summary>
        private void Leave(string why)
        {
            string failure = string.Format("Step {0:X2}: {1}", step, why);
            lock (failures) if (!failures.Contains(failure)) failures.Add(failure);
            if (++left > FailureLimit || stack == 0) { stop = true; return; }
            stepStart = cpu.Count;
            cpu.LeaveProtectedMode();
            cpu.S[X86Cpu.CS] = 0xE000;
            cpu.Ip = (uint)call + 2;
            cpu.S[X86Cpu.SS] = cpu.S[X86Cpu.DS] = cpu.S[X86Cpu.ES] = 0;
            cpu.SetReg(4, 16, stack);
            cpu.SetReg(5, 16, 0x1000);
        }

        private void Interrupts()
        {
            if (now >= nextTick && (mask & 1) == 0) { nextTick = now + TimerTick; cpu.SoftInterrupt(0x08); }
            else if (floppyInterrupt && (mask & 0x40) == 0) { floppyInterrupt = false; cpu.SoftInterrupt(0x0E); }
            else if (driveInterrupt[0] && (mask & 4) == 0 && (slaveMask & 0x40) == 0) { driveInterrupt[0] = false; cpu.SoftInterrupt(0x76); }
            else if (driveInterrupt[1] && (mask & 4) == 0 && (slaveMask & 0x80) == 0) { driveInterrupt[1] = false; cpu.SoftInterrupt(0x77); }
            else if (keyInterrupt && incoming.Count > 0 && (mask & 2) == 0) { keyInterrupt = false; cpu.SoftInterrupt(0x09); }
            else if (pressed.Count > 0 && incoming.Count == 0 && (mask & 2) == 0 && now >= nextKey)
            {
                byte code;
                if (!pressed.TryDequeue(out code)) return;
                nextKey = now + 20000000;
                Send(code);
            }
        }

        /// <summary>
        /// Award's module loader (E000, near call): DI = the low byte of the module's type + 1, times 4; bit 14 only asks whether it is there.
        /// Bit 15 = SI says where to: a segment, or F0nn = the megabyte nn/10h above. Without it the module goes to 4000:0. EBX and EDX = the
        /// unpacked length. Carry = no such module.
        /// </summary>
        internal static void LoadModule(X86Cpu cpu, Dictionary<int, byte[]> modules)
        {
            byte[] data;
            bool found = modules.TryGetValue(0x4000 | (cpu.DI & 0x3FFF) / 4 - 1 & 0xFF, out data);
            if (found && (cpu.DI & 0x4000) == 0)
            {
                uint to = (cpu.DI & 0x8000) == 0 ? 0x40000 : (cpu.SI & 0xF000) == 0xF000 ? (uint)(cpu.SI & 0xFF) << 16 : (uint)cpu.SI << 4;
                for (int i = 0; i < data.Length; i++) cpu.Wr8(to + (uint)i, data[i]);
                cpu.SetReg(2, 32, (uint)data.Length);
                cpu.SetReg(3, 32, (uint)data.Length);
            }
            cpu.SetCarry(!found);
            cpu.Ip = cpu.Pop(16);
        }

        #endregion

        #region Screen

        private readonly byte[] pixels = new byte[Width * Height];         // of the 256-color modes
        private readonly byte[] banks = new byte[0x80000];
        private readonly byte[][] planes = Enumerable.Range(0, 4).Select(i => new byte[0x10000]).ToArray();
        private readonly byte[] shown = new byte[0x10000];                 // the window as it was after the last change of planes
        private readonly byte[] palette = new byte[256 * 3], colors = new byte[16];
        private readonly ushort[] text = new ushort[Columns * 30];         // of the graphics modes, text modes have it in memory
        private int mode = 3, rows = 25, cursor, bank, planeMask = 0x0F, sequencer, colorIndex;

        private bool Graphics { get { return mode != 3; } }

        private void StartCard()
        {
            Write(0x40, 0xC0000100, 32);
            Write(0x463, 0x3D4, 16);
            SetMode(3);
        }

        private void SetMode(int value)
        {
            mode = value == 0x12 || value == 0x101 ? value : 3;
            rows = Graphics ? 30 : 25;
            cursor = bank = 0;
            planeMask = 0x0F;
            Array.Clear(text, 0, text.Length);
            Array.Clear(banks, 0, banks.Length);
            Array.Clear(shown, 0, shown.Length);
            foreach (var plane in planes) Array.Clear(plane, 0, plane.Length);
            for (int i = 0; i < 0x10000; i++) cpu.Mem[Window + i] = 0;
            // the 64 colors of an EGA card, and the sixteen that programs mean by 0 to 15
            for (int i = 0; i < 64; i++)
                for (int c = 0; c < 3; c++) palette[i * 3 + c] = (byte)((i >> 2 - c & 1) * 42 + (i >> 5 - c & 1) * 21);
            for (int i = 0; i < 16; i++) colors[i] = (byte)(i == 6 ? 0x14 : i < 8 ? i : i + 0x30);
            if (!Graphics) Clear(7, 0, 0, rows - 1, Columns - 1);
            cpu.Wr8(0x449, (byte)value);
            Write(0x44A, Columns, 16);
            cpu.Wr8(0x484, (byte)(rows - 1));
            cpu.Wr8(0x485, 16);
        }

        private ushort Cell(int at) { return Graphics ? text[at] : (ushort)Word(TextScreen + (uint)at * 2); }

        private void Cell(int at, int value)
        {
            if ((uint)at >= Columns * rows) return;
            if (Graphics) text[at] = (ushort)value;
            else Write(TextScreen + (uint)at * 2, (uint)value, 16);
            if ((byte)value != 0x20 && (byte)value != 0) Visible = true;
        }

        private void Clear(int attribute, int top, int left, int bottom, int right)
        {
            for (int row = top; row <= bottom; row++)
                for (int column = left; column <= right; column++) Cell(row * Columns + column, attribute << 8 | 0x20);
        }

        private void Scroll(bool up)
        {
            int top = cpu.CX >> 8, left = cpu.CX & 0xFF, bottom = Math.Min(cpu.DX >> 8, rows - 1), right = Math.Min(cpu.DX & 0xFF, Columns - 1);
            int lines = cpu.AL == 0 || cpu.AL > bottom - top ? bottom - top + 1 : cpu.AL;
            for (int i = 0; i <= bottom - top - lines; i++)
            {
                int to = up ? top + i : bottom - i, from = up ? to + lines : to - lines;
                for (int column = left; column <= right; column++) Cell(to * Columns + column, Cell(from * Columns + column));
            }
            if (up) Clear(cpu.BH, bottom - lines + 1, left, bottom, right);
            else Clear(cpu.BH, top, left, top + lines - 1, right);
        }

        private void Type(byte c)
        {
            if (c == 13) cursor -= cursor % Columns;
            else if (c == 10) cursor += Columns;
            else if (c == 8) { if (cursor % Columns > 0) cursor--; }
            else if (c != 7)
            {
                Cell(cursor, (Graphics ? cpu.BL << 8 : Cell(cursor) & 0xFF00) | c);
                cursor++;
            }
            if (cursor < Columns * rows) return;
            for (int i = 0; i < Columns * (rows - 1); i++) Cell(i, Cell(i + Columns));
            Clear(7, rows - 1, 0, rows - 1, Columns - 1);
            cursor -= Columns;
        }

        private void Video()
        {
            cursor = cpu.Rd8(0x451) * Columns + cpu.Rd8(0x450);
            switch (cpu.AH)
            {
                case 0x00: SetMode(cpu.AL & 0x7F); break;
                case 0x02: cursor = (cpu.DX >> 8) * Columns + (cpu.DX & 0xFF); break;
                case 0x03: cpu.SetReg(2, 16, (uint)(cursor / Columns << 8 | cursor % Columns)); cpu.CX = 0x0607; break;
                case 0x06: case 0x07: Scroll(cpu.AH == 0x06); break;
                case 0x08: if (cursor < Columns * rows) cpu.AX = Cell(cursor); break;
                case 0x09: for (int i = 0; i < cpu.CX && cursor + i < Columns * rows; i++) Cell(cursor + i, cpu.BL << 8 | cpu.AL); break;
                case 0x0A: for (int i = 0; i < cpu.CX && cursor + i < Columns * rows; i++) Cell(cursor + i, Cell(cursor + i) & 0xFF00 | cpu.AL); break;
                case 0x0E: Type(cpu.AL); break;
                case 0x0F: cpu.AX = (ushort)(Columns << 8 | (mode == 0x101 ? 3 : mode)); cpu.BX = cpu.BL; break;
                case 0x10: Colors(); break;
                case 0x12: if (cpu.BL == 0x10) { cpu.BX = 3; cpu.CX = 9; } break;
                case 0x1A: cpu.AX = 0x001A; cpu.BX = 8; break;
                case 0x4F: Vesa(); break;
            }
            cpu.Wr8(0x450, (byte)(cursor % Columns));
            cpu.Wr8(0x451, (byte)(cursor / Columns));
        }

        private uint Pointer { get { return ((uint)cpu.S[X86Cpu.ES] << 4) + cpu.DX; } }

        private void Colors()
        {
            if (cpu.AL == 0x00 && cpu.BL < 16) colors[cpu.BL] = (byte)(cpu.BH & 0x3F);
            else if (cpu.AL == 0x02) for (int i = 0; i < 16; i++) colors[i] = (byte)(cpu.Rd8(Pointer + (uint)i) & 0x3F);
            else if (cpu.AL == 0x10) { palette[(byte)cpu.BX * 3] = (byte)(cpu.DX >> 8); palette[(byte)cpu.BX * 3 + 1] = (byte)(cpu.CX >> 8); palette[(byte)cpu.BX * 3 + 2] = (byte)cpu.CX; }
            else if (cpu.AL == 0x12) for (int i = 0; i < cpu.CX * 3 && cpu.BX * 3 + i < palette.Length; i++) palette[cpu.BX * 3 + i] = cpu.Rd8(Pointer + (uint)i);
        }

        private void Vesa()
        {
            byte function = cpu.AL;
            cpu.AX = 0x004F;
            if (function == 0x02) { SetMode(cpu.BX & 0x1FF); Visible = true; }
            else if (function == 0x03) cpu.BX = (ushort)mode;
            else if (function == 0x05)
            {
                if (cpu.BH != 0) { cpu.SetReg(2, 16, (uint)bank); return; }
                Buffer.BlockCopy(cpu.Mem, (int)Window, banks, bank * 0x10000, 0x10000);
                bank = cpu.DX & 7;
                Buffer.BlockCopy(banks, bank * 0x10000, cpu.Mem, (int)Window, 0x10000);
            }
            else if (function == 0x00)
            {
                uint at = ((uint)cpu.S[X86Cpu.ES] << 4) + cpu.DI;
                Write(at, 0x41534556, 32);                 // "VESA"
                Write(at + 4, 0x0102, 16);
            }
            else if (function != 0x01) cpu.AX = 0x014F;
        }

        /// <summary>What the program has written to the window goes to the planes that were chosen for it.</summary>
        private void KeepPlanes()
        {
            for (int i = 0; i < Width / 8 * Height; i++)
            {
                byte value = cpu.Mem[Window + i];
                if (value == shown[i]) continue;
                for (int plane = 0; plane < 4; plane++) if ((planeMask >> plane & 1) != 0) planes[plane][i] = value;
                shown[i] = value;
            }
        }

        private void ChoosePlanes(int value)
        {
            KeepPlanes();
            planeMask = value & 0x0F;
            int first = Enumerable.Range(0, 4).FirstOrDefault(i => (planeMask >> i & 1) != 0);
            Buffer.BlockCopy(planes[first], 0, shown, 0, shown.Length);
            Buffer.BlockCopy(shown, 0, cpu.Mem, (int)Window, shown.Length);
        }

        /// <summary>The screen as it is now. Called while Run works on another thread: a picture can be half drawn, as on a monitor.</summary>
        public Frame Draw()
        {
            var frame = new Frame { Rows = rows, Cells = new ushort[Columns * rows] };
            bool graphics = Graphics;
            for (int i = 0; i < frame.Cells.Length; i++) frame.Cells[i] = graphics ? text[i] : (ushort)(cpu.Mem[TextScreen + i * 2] | cpu.Mem[TextScreen + i * 2 + 1] << 8);
            if (!graphics) return frame;

            frame.Picture = new byte[Width * Height * 3];
            for (int i = 0; i < Width * Height; i++)
            {
                int color;
                if (mode == 0x101) color = i >> 16 == bank ? cpu.Mem[Window + (i & 0xFFFF)] : banks[i];
                else
                {
                    color = 0;
                    byte window = cpu.Mem[Window + i / 8];
                    for (int plane = 0; plane < 4; plane++)
                    {
                        byte value = window != shown[i / 8] && (planeMask >> plane & 1) != 0 ? window : planes[plane][i / 8];
                        color |= (value >> 7 - (i & 7) & 1) << plane;
                    }
                    color = colors[color];
                }
                for (int c = 0; c < 3; c++) frame.Picture[i * 3 + c] = (byte)((palette[color * 3 + c] & 0x3F) * 255 / 63);
            }
            return frame;
        }


        #endregion

        #region Keyboard

        private readonly Queue<byte> incoming = new Queue<byte>();
        private readonly System.Collections.Concurrent.ConcurrentQueue<byte> pressed = new System.Collections.Concurrent.ConcurrentQueue<byte>();
        private byte keyboardData, controllerCommand, keyboardCommand;
        private bool keyInterrupt;
        private ulong nextKey;

        /// <summary>Presses a key: its scan code.</summary>
        public void Press(byte scan)
        {
            pressed.Enqueue(scan);
            pressed.Enqueue((byte)(scan | 0x80));
        }

        private void Send(params byte[] data)
        {
            foreach (byte b in data) incoming.Enqueue(b);
            keyInterrupt = true;
        }

        private void KeyboardPort(byte value)
        {
            if (controllerCommand != 0) { controllerCommand = 0; return; }         // data of a command
            if (keyboardCommand != 0) { keyboardCommand = 0; Send(0xFA); return; }
            if (value == 0xED || value == 0xF3 || value == 0xF0) keyboardCommand = value;
            if (value == 0xFF) Send(0xFA, 0xAA);
            else if (value == 0xF2) Send(0xFA, 0xAB, 0x83);
            else if (value == 0xEE) Send(0xEE);
            else Send(0xFA);
        }

        private void ControllerPort(byte value)
        {
            controllerCommand = value >= 0x60 && value < 0x80 || value >= 0xD1 && value <= 0xD4 ? value : (byte)0;
            if (value == 0xAA) Send(0x55);
            else if (value == 0xAB) Send(0x00);
            else if (value == 0xA9) Send(0x01);            // no mouse
            else if (value == 0x20) Send(0x45);
            else if (value == 0xC0) Send(0xBF);
            else if (value == 0xD0) Send(0xDF);
            else if (value == 0xFE) reset = true;
        }

        #endregion

        #region Drives

        private readonly Queue<byte> floppyReply = new Queue<byte>();
        private readonly List<byte> floppyCommand = new List<byte>();
        private int floppyTrack;
        private byte floppyStatus = 0xC0;
        private bool floppyInterrupt, failedBoot;

        /// <summary>The floppy controller: one drive with an empty slot, so it seeks but reads nothing.</summary>
        private void Floppy(byte value)
        {
            floppyCommand.Add(value);
            int command = floppyCommand[0] & 0x1F;
            int length = command == 0x03 || command == 0x0F ? 3 : command == 0x07 || command == 0x04 || command == 0x0A ? 2 : command == 0x05 || command == 0x06 || command == 0x02 ? 9 : 1;
            if (floppyCommand.Count < length) return;
            floppyReply.Clear();
            int drive = length > 1 ? floppyCommand[1] & 3 : 0;
            if (command == 0x07 || command == 0x0F)
            {
                floppyTrack = command == 0x07 ? 0 : floppyCommand[2];
                floppyStatus = (byte)((drive == 0 ? 0x20 : 0x70) | drive);
                floppyInterrupt = true;
            }
            else if (command == 0x08) { floppyReply.Enqueue(floppyStatus); floppyReply.Enqueue((byte)floppyTrack); }
            else if (command == 0x04) floppyReply.Enqueue((byte)(0x28 | drive | (drive == 0 && floppyTrack == 0 ? 0x10 : 0)));
            else if (length == 9 || command == 0x0A)
            {
                foreach (byte b in new byte[] { 0x40, 0x01, 0, 0, 0, 1, 2 }) floppyReply.Enqueue(b);
                floppyInterrupt = true;
            }
            else if (command != 0x03) floppyReply.Enqueue(0x80);
            floppyCommand.Clear();
        }

        private readonly byte[][] driveRegisters = { new byte[8], new byte[8] };
        private readonly Queue<byte>[] driveData = { new Queue<byte>(), new Queue<byte>() };
        private readonly byte[] driveStatus = { 0x50, 0x50 }, driveError = { 1, 1 };
        private readonly bool[] driveInterrupt = new bool[2];
        private int packet;

        /// <summary>Whether the selected drive of a channel is there: a disk and a CD drive, the master of each channel.</summary>
        private bool DriveSelected(int channel) { return (driveRegisters[channel][6] & 0x10) == 0; }

        private uint DriveIn(int channel, int register, int size)
        {
            if (!DriveSelected(channel)) return size == 8 ? 0xFFu : 0xFFFF;
            if (register == 0)
            {
                uint value = 0;
                for (int i = 0; i < size / 8; i++) if (driveData[channel].Count > 0) value |= (uint)driveData[channel].Dequeue() << 8 * i;
                if (driveData[channel].Count == 0) driveStatus[channel] = 0x50;
                return value;
            }
            return register == 7 ? driveStatus[channel] : register == 1 ? driveError[channel] : driveRegisters[channel][register];
        }

        private void DriveOut(int channel, int register, byte value)
        {
            if (register == 0 && channel == 1 && packet > 0)
            {
                packet -= 2;
                if (packet > 0) return;
                driveStatus[channel] = 0x51;               // the CD drive takes the command and has no disc for it
                driveError[channel] = 0x20;
                driveInterrupt[channel] = true;
            }
            if (register != 7) { driveRegisters[channel][register] = value; return; }
            if (!DriveSelected(channel)) return;
            bool cd = channel == 1;
            driveData[channel].Clear();
            driveStatus[channel] = 0x50;
            driveError[channel] = 0;
            driveInterrupt[channel] = true;
            if (value == (cd ? 0xA1 : 0xEC))
            {
                foreach (byte b in Identity(cd)) driveData[channel].Enqueue(b);
                driveStatus[channel] = 0x58;
            }
            else if (value == 0x08 || value == 0x90) DriveReset(channel);
            else if (cd && value == 0xA0) { driveStatus[channel] = 0x58; packet = 12; }
            else if (cd || value == 0x20 || value == 0x21 || value == 0xC4 || value == 0xC8 || value == 0x25) { driveStatus[channel] = 0x51; driveError[channel] = 4; } // nothing to read
        }

        private void DriveReset(int channel)
        {
            byte[] r = driveRegisters[channel];
            driveStatus[channel] = (byte)(channel == 1 ? 0x00 : 0x50);
            driveError[channel] = 1;
            r[2] = r[3] = 1;
            r[4] = (byte)(channel == 1 ? 0x14 : 0);        // the signature of a CD drive
            r[5] = (byte)(channel == 1 ? 0xEB : 0);
        }

        private static byte[] Identity(bool cd)
        {
            var words = new ushort[256];
            Action<int, int, string> name = (at, length, value) =>
            {
                value = value.PadRight(length * 2);
                for (int i = 0; i < length; i++) words[at + i] = (ushort)(value[i * 2] << 8 | value[i * 2 + 1]);
            };
            words[0] = (ushort)(cd ? 0x85C0 : 0x0040);
            words[1] = 16383; words[3] = 16; words[6] = 63;
            name(10, 10, "1");
            name(23, 4, "1.0");
            name(27, 20, cd ? "BIOS STUDIO CD-ROM" : "BIOS STUDIO 80GB");
            words[47] = 0x8010;
            words[49] = 0x0F00;
            words[51] = words[52] = 0x0200;
            words[53] = 7;
            words[54] = 16383; words[55] = 16; words[56] = 63;
            words[57] = 0xFC10; words[58] = 0x00FB;
            words[60] = 0xF8B0; words[61] = 0x0950;        // 156301488 sectors
            words[63] = 0x0007;
            words[64] = 3;
            words[65] = words[66] = words[67] = words[68] = 120;
            words[80] = 0x003E;
            words[88] = 0x0007;                            // UDMA 33: a faster disk makes POST ask for an 80-wire cable
            if (cd) words[60] = words[61] = words[57] = words[58] = 0;
            return words.SelectMany(w => new[] { (byte)w, (byte)(w >> 8) }).ToArray();
        }

        #endregion

        #region Hardware

        private byte mask = 0xFF, slaveMask = 0xFF, port61, guruCommand, guruChannel, superIo, monitor, busAddress, busRegister;
        private int cmosIndex, cmosHighIndex;
        private uint configAddress;
        private readonly int[] latch = { -1, -1, -1 }, reload = { 0x10000, 0x10000, 0x10000 }, access = { 3, 3, 3 };
        private readonly bool[] second = new bool[3];

        private void Device(int device, int function, int id, int kind)
        {
            var c = new byte[256];
            c[0] = 0xDE; c[1] = 0x10; c[2] = (byte)id; c[3] = (byte)(id >> 8);
            c[8] = 0xA2; c[9] = (byte)kind; c[10] = (byte)(kind >> 8); c[11] = (byte)(kind >> 16);
            if (function == 0 && device < 3) c[14] = 0x80;
            pci[(uint)(device << 11 | function << 8)] = c;
        }

        private static uint Characters(string text, int at) { return (uint)(text[at] | text[at + 1] << 8 | text[at + 2] << 16 | text[at + 3] << 24); }

        internal static uint[] Processor(uint function)
        {
            switch (function)
            {
                case 0: case 0x80000000: return new[] { function == 0 ? 1u : 0x80000008u, Characters("AuthenticAMD", 0), Characters("AuthenticAMD", 8), Characters("AuthenticAMD", 4) };
                case 1: return new[] { 0x6A0u, 0u, 0u, 0x0383FBFFu };
                case 0x80000001: return new[] { 0x7A0u, 0u, 0u, 0xC1C3FBFFu };
                case 0x80000002: case 0x80000003: case 0x80000004:
                    string part = "AMD Athlon(tm) XP 3200+".PadRight(48, '\0').Substring((int)(function - 0x80000002) * 16);
                    return new[] { Characters(part, 0), Characters(part, 4), Characters(part, 8), Characters(part, 12) };
                case 0x80000005: return new[] { 0x0408FF08u, 0xFF20FF10u, 0x40020140u, 0x40020140u };
                case 0x80000006: return new[] { 0u, 0x41004100u, 0x02008140u, 0u };
            }
            return new uint[4];
        }

        private int Timer(int channel) { return reload[channel] - 1 - (int)((ulong)(now * 0.001193182) % (ulong)reload[channel]); }

        uint IX86Bus.PortIn(ushort port, int size)
        {
            now += entering ? QuickPortAccess : PortAccess;    // most ports are read to pass the time
            if (port >= 0x1F0 && port < 0x1F8) return DriveIn(0, port & 7, size);
            if (port >= 0x170 && port < 0x178) return DriveIn(1, port & 7, size);
            switch (port)
            {
                case 0x20: case 0xA0: case 0x80: case 0xEB: return 0;
                case 0x21: return mask;
                case 0xA1: return slaveMask;
                case 0x2E: return superIo;
                case 0x2F: return superIo == 0x20 ? 0x87u : superIo == 0x21 ? 0x12u : 0; // the ID of the ASUS boards' chip, which they wait for
                case 0x40: case 0x41: case 0x42:
                    int c = port & 3, count = latch[c] >= 0 ? latch[c] : Timer(c);
                    if (access[c] != 3) return (byte)(access[c] == 1 ? count : count >> 8);
                    second[c] = !second[c];
                    if (!second[c]) latch[c] = -1;
                    return (byte)(second[c] ? count : count >> 8);
                case 0x60: if (incoming.Count > 0) { keyboardData = incoming.Dequeue(); keyInterrupt = incoming.Count > 0; } return keyboardData;
                case 0x61: return (uint)(port61 & 0x0F | (now / 15085 % 2 == 1 ? 0x10 : 0) | (Timer(2) < reload[2] / 2 ? 0x20 : 0));
                case 0x64: return (uint)(0x14 | (incoming.Count > 0 ? 1 : 0));
                case 0x70: return (uint)cmosIndex;
                case 0x71: return ReadCmos(cmosIndex);
                case 0x72: return (uint)cmosHighIndex;
                case 0x73: return ReadCmos(0x80 | cmosHighIndex);
                case 0x92: return 2;
                case 0xE0: return AwardSetupScreen.Guru(guruCommand, guruChannel);
                case 0xE4: return 1;
                case 0x296: return Monitor();
                case 0x376: case 0x3F6: return DriveSelected(port == 0x376 ? 1 : 0) ? driveStatus[port == 0x376 ? 1 : 0] : 0u;
                case 0x3DA: return (uint)(now / 8000000 % 2 * 9);
                case 0x3F4: return floppyReply.Count > 0 ? 0xD0u : 0x80u;
                case 0x3F5: return floppyReply.Count > 0 ? floppyReply.Dequeue() : 0u;
                case 0x3F7: return 0;
                case 0xCF8: if (size == 32) return configAddress; break;
                case 0xCFC: case 0xCFD: case 0xCFE: case 0xCFF:
                    byte[] device;
                    if ((configAddress >> 31) == 0 || !pci.TryGetValue(configAddress & 0xFFFF00, out device)) break;
                    uint value = 0;
                    for (int i = 0; i < size / 8; i++) value |= (uint)device[(configAddress & 0xFC) + (port & 3) + i & 0xFF] << 8 * i;
                    return value;
            }
            if (port == 0x5504 && busAddress >> 1 == Sensors >> 1 && (busRegister == 5 || busRegister > 0x40 && busRegister < 0x47)) return 0; // no alarms, the case is closed
            if (port == 0x44EC) return 0x40;               // a pin of the ASUS boards, low = no full-screen logo
            if (port >= 0x4000 && port < 0x4500) return 0;
            return size == 8 ? 0xFF : size == 16 ? 0xFFFF : 0xFFFFFFFF;
        }

        void IX86Bus.PortOut(ushort port, int size, uint data)
        {
            now += entering ? QuickPortAccess : PortAccess;    // most ports are read to pass the time
            byte value = (byte)data;
            if (port >= 0x1F0 && port < 0x1F8) { DriveOut(0, port & 7, value); return; }
            if (port >= 0x170 && port < 0x178) { DriveOut(1, port & 7, value); return; }
            switch (port)
            {
                case 0x21: mask = value; break;
                case 0xA1: slaveMask = value; break;
                case 0x2E: superIo = value; break;
                case 0x40: case 0x41: case 0x42: SetTimer(port & 3, value); break;
                case 0x43:
                    int c = value >> 6;
                    if (c == 3) break;
                    if ((value & 0x30) == 0) latch[c] = Timer(c); else access[c] = value >> 4 & 3;
                    second[c] = false;
                    break;
                case 0x60: KeyboardPort(value); break;
                case 0x61: port61 = value; break;
                case 0x64: ControllerPort(value); break;
                case 0x70: cmosIndex = value & 0x7F; break;
                case 0x71: cmos[cmosIndex] = value; break;
                case 0x72: cmosHighIndex = value & 0x7F; break;
                case 0x73: cmos[0x80 | cmosHighIndex] = value; break;
                case 0x142E: case 0x442E: smiCommands.Add(Tuple.Create(step, value)); break;
                case 0xE0: guruChannel = value; break;
                case 0xE4: guruCommand = value; guruChannel = 0; break;
                case 0x295: monitor = value; break;
                case 0x5502: busAddress = value; break;
                case 0x5503: busRegister = value; break;
                case 0x376: case 0x3F6: if ((value & 4) != 0) DriveReset(port == 0x376 ? 1 : 0); break;
                case 0x3C4: sequencer = value; if (size == 16 && value == 2) ChoosePlanes((int)data >> 8); break;
                case 0x3C5: if (sequencer == 2) ChoosePlanes(value); break;
                case 0x3C8: colorIndex = value * 3; break;
                case 0x3C9: palette[colorIndex] = value; colorIndex = (colorIndex + 1) % palette.Length; break;
                case 0x3F2: floppyCommand.Clear(); floppyReply.Clear(); if ((value & 4) != 0) { floppyStatus = 0xC0; floppyInterrupt = true; } break;
                case 0x3F5: Floppy(value); break;
                case 0xCF8: if (size == 32) configAddress = data; break;
                case 0xCF9: if ((value & 4) != 0) reset = true; break;
                case 0xCFC: case 0xCFD: case 0xCFE: case 0xCFF: Configure((int)(configAddress & 0xFC) + (port & 3), size, data); break;
            }
        }

        private void SetTimer(int channel, byte value)
        {
            if (access[channel] == 3) second[channel] = !second[channel];
            bool low = access[channel] == 1 || access[channel] == 3 && second[channel];
            int count = low ? (access[channel] == 1 ? 0 : reload[channel] & 0xFF00) | value : (access[channel] == 2 ? 0 : reload[channel] & 0xFF) | value << 8;
            reload[channel] = count == 0 ? 0x10000 : count;
        }

        /// <summary>A write to the configuration space of a device. Only the USB controllers want memory (4 KB), the rest has no addresses to set.</summary>
        private void Configure(int register, int size, uint data)
        {
            byte[] device;
            if ((configAddress >> 31) == 0 || !pci.TryGetValue(configAddress & 0xFFFF00, out device)) return;
            for (int i = register; i < register + size / 8 && i < 256; i++, data >>= 8)
                if (i >= 0x10 && i < 0x28) device[i] = device[11] != 0x0C || device[10] != 3 || i > 0x13 || i == 0x10 ? (byte)0 : i == 0x11 ? (byte)(data & 0xF0) : (byte)data;
                else if (i >= 4 && (i < 8 || i > 11) && i != 14) device[i] = (byte)data;
            // host bridge, function 2: a command for the AGP address buffers, which is done at once (Gigabyte 7N400-VL waits for it)
            if ((configAddress & 0xFFFF00) == 0x200 && register <= 0xB4 && register + size / 8 > 0xB4) device[0xB4] &= 0xFC;
        }

        private byte Monitor() { return monitor >= 0x28 && monitor <= 0x2A && superIo == 0x20 ? (byte)0x60 : Sensor(monitor); }

        /// <summary>The sensors of the Super I/O chips: 35 to 40 degrees and fans that turn, whatever the board has connected where.</summary>
        internal static byte Sensor(byte register)
        {
            if (register == 0x27) return 0x23;
            if (register == 0x48) return 0x2D;             // its address on the SMBus: POST hides the lines of the hardware monitor if that is wrong
            if (register == 0x58) return 0x21;             // W83627HF
            return register < 0x10 || register >= 0x40 || register >= 0x28 && register <= 0x2A ? (byte)0x28 : (byte)0x60;
        }

        private byte ReadCmos(int index)
        {
            var time = clock.AddSeconds(now / 1e9);
            switch (index)
            {
                case 0x00: return AwardSetupScreen.Bcd(time.Second);
                case 0x02: return AwardSetupScreen.Bcd(time.Minute);
                case 0x04: return AwardSetupScreen.Bcd(time.Hour);
                case 0x06: return (byte)(time.DayOfWeek + 1);
                case 0x07: return AwardSetupScreen.Bcd(time.Day);
                case 0x08: return AwardSetupScreen.Bcd(time.Month);
                case 0x09: return AwardSetupScreen.Bcd(time.Year % 100);
                case 0x0A: return (byte)(now / 1000 % 1000000 < 2000 ? 0xA6 : 0x26);
                case 0x0B: return 0x02;
                case 0x0D: return 0x80;
                case 0x32: return AwardSetupScreen.Bcd(time.Year / 100);
                default: return cmos[index];
            }
        }

        bool IX86Bus.HandleInterrupt(X86Cpu c, byte vector) { return false; }

        #endregion
    }
}
