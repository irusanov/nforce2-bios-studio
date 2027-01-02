using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Runs the setup program of an Award 6.00PG image itself: awardext.rom with the system BIOS, the texts and the page modules of the
    /// image on X86Cpu. SetupScreen draws the pages from the item records; here the board's own code does it, with every patch in it.
    /// The machine around it is small: a text screen, a keyboard, a clock, CMOS with the image's defaults, the flash chip and the uGuru
    /// chip of the Abit boards. There is no chipset, so what BIOS code measures or reads from hardware is meaningless.
    ///
    /// POST starts setup with a short routine in F000 (mov [bp+n],sp / push entry / call loader / mov sp,[bp+n] / ret) with AL = AAh. The
    /// loader puts awardext.rom at 1000:0; the texts belong at 2000:0. SS is 0 and BP 1000h, where POST keeps its variables. The image of
    /// CMOS setup works on starts there too.
    /// </summary>
    public sealed class AwardSetupScreen : IX86Bus
    {
        public const ushort KeyUp = 0x4800, KeyDown = 0x5000, KeyLeft = 0x4B00, KeyRight = 0x4D00, KeyEnter = 0x1C0D;

        private const ushort ExtSegment = 0x1000, TextSegment = 0x2000, Frame = 0x1000;
        private const uint TextScreen = 0xB8000;
        // awardext: looks through a segment for a text, up to FF00h: push cx / push si / push ds / push cs / pop ds / cld / repe cmpsb / ...
        private static readonly int[] Search = { 0x51, 0x56, 0x1E, 0x0E, 0x1F, 0xFC, 0xF3, 0xA6, 0x1F, 0x5E, 0x59, 0x75, 0x09, 0x26, 0x83, 0x3D, 0xFF, 0x74, 0x03, 0xE8, -1, -1, 0x81, 0xFF, 0x00, 0xFF, 0x72 };
        private const int SearchEnd = 0x16;                // cmp di,FF00h
        private const int IdlePolls = 40;                  // empty keyboard polls in a row = the program waits for a key
        private const long KeyLimit = 150000000;           // instructions one key may take
        private static readonly int[] Launch = { 0x89, 0xA6, -1, -1, 0x68, -1, -1, 0xE8, -1, -1, 0x8B, 0xA6, -1, -1, 0xC3 };
        // E000: for (si = 0; si < 80h or 100h; si++) [bp+si] = cmos[si], the start of a routine or behind one call
        private static readonly int[] ReadLoop = { 0xB9, -1, -1, 0xBE, 0, 0, 0x8B, 0xC6, 0xBF, -1, -1 };
        // E000: the routine that writes them back: pusha / mov ah,[bp+32h] / push n / call thunk / mov [bp+32h],ah
        private static readonly int[] WriteBack = { 0x60, 0x8A, 0x66, 0x32, 0x68, -1, -1, 0xE8, -1, -1, 0x88, 0x66, 0x32 };

        private readonly byte[] system, ext, texts, flash, optimal, failSafe;
        private readonly Dictionary<int, byte[]> modules = new Dictionary<int, byte[]>();
        private readonly Dictionary<int, uint> addresses = new Dictionary<int, uint>();
        private readonly byte[] cmos = new byte[0x100];
        internal byte[] Cmos { get { return cmos; } }
        private readonly int launch, loader, search, readCmos, writeCmos;
        private readonly Queue<ushort> keys = new Queue<ushort>();
        private byte[] before;
        private X86Cpu cpu;
        private readonly bool chipset, asus;
        private readonly byte[] dac = new byte[0x100 * 3];  // the graphics card's colors: red, green, blue, 0-63
        private bool bright;                               // bit 7 of a color is a bright background instead of blinking
        private int polls, cursor, cmosIndex, cmosHighIndex, ticks;
        private byte port61, timer, guruCommand, monitor, guruChannel;
        private uint configAddress;
        private bool waiting;
        private int idle = IdlePolls;
        private DateTime clock;
        private TimeSpan clockOffset;                      // to the time of this computer, after a change in setup
        private long liveTick;                             // the timer tick Idle has come to

        /// <summary>The program ended itself (saved or not) and would restart the board now.</summary>
        public bool Ended { get; private set; }
        /// <summary>Why the program stopped, null while it runs.</summary>
        public string Error { get; private set; }
        /// <summary>The recent instructions when it stopped with an error.</summary>
        public string ErrorDetails { get; private set; }
        /// <summary>The CMOS bytes the program has written differently since it was started: index, old and new value.</summary>
        public IReadOnlyList<Tuple<int, byte, byte>> SavedChanges =>
            Enumerable.Range(0x10, 0xF0).Where(i => i != 0x32 && cmos[i] != before[i]).Select(i => Tuple.Create(i, before[i], cmos[i])).ToList();

        private AwardSetupScreen(AwardBios bios)
        {
            bios = bios.WithRomsipEpox();
            chipset = RomsipProfiles.FindEpox(bios.SystemModule?.GetData(), out _) != null;
            Func<ushort, byte[]> module = id => bios.Modules.FirstOrDefault(m => m.TypeId == id)?.GetData();
            system = bios.SystemModule?.GetData();
            ext = module(0x407F);
            var language = bios.Modules.FirstOrDefault(m => m.TypeId == 0x4029) ?? bios.Modules.FirstOrDefault(m => m.Name.EndsWith("_CODE.BIN", StringComparison.OrdinalIgnoreCase));
            texts = language?.GetData();
            if (system == null || system.Length != 0x20000 || ext == null || texts == null)
                throw new FormatException("The image has no complete setup program (system BIOS, awardext.rom and the texts).");
            launch = FindLaunch(system);
            if (launch < 0) throw new FormatException("The code that starts setup is not recognized in this BIOS, so it can't be run.");
            readCmos = Find(system, ReadLoop, 0, 0x10000);
            writeCmos = Find(system, WriteBack, 0, 0x10000);
            if (readCmos < 0 || writeCmos < 0) throw new FormatException("The code that reads and writes CMOS is not recognized in this BIOS, so its setup can't be run.");
            if (system[readCmos - 3] == 0xE8 && system[readCmos - 6] == 0x68) readCmos -= 6;
            search = Find(ext, Search, 0, Math.Min(ext.Length, 0x10000));
            int di, segment, offset;
            loader = TweaksMenu.FindModuleLoader(ext, out di, out offset, out _, out segment) ? offset : -1;
            foreach (var m in bios.Modules.Where(m => m.TypeId >= 0x4000 && m.TypeId < 0x4100))
                if (!modules.ContainsKey(m.TypeId))
                {
                    modules[m.TypeId] = m.GetData();
                    if (m.ImageOffset >= 0) addresses[m.TypeId] = (uint)(0x100000000 - bios.BootImage().Length + m.ImageOffset);
                }
            modules[0x4029] = texts;
            // code that reads the chip (ROMSIP profiles, current values) sees the image as it would be saved
            try { flash = bios.ProfileSnapshot(); }
            catch (InvalidOperationException) { flash = bios.BootImage(); }

            var items = SetupScreen.Load(system, texts, ext, TweaksMenu.PageModuleOf(bios));
            asus = items.StockTabs;
            optimal = (byte[])items.Cmos.Clone();
            Array.Clear(items.Cmos, 0, items.Cmos.Length);
            items.LoadDefaults(true);
            failSafe = (byte[])items.Cmos.Clone();
        }

        /// <summary>Loads the setup program of the image as it is now, with its changes, and runs it to the first screen.</summary>
        public static AwardSetupScreen Load(AwardBios bios)
        {
            var screen = Open(bios);
            screen.Restart(true);
            return screen;
        }

        /// <summary>Loads the setup program without running it: StoreDefaults and then Startup or Start do that.</summary>
        public static AwardSetupScreen Open(AwardBios bios)
        {
            if (bios == null) throw new ArgumentNullException(nameof(bios));
            return new AwardSetupScreen(bios);
        }

        internal static int Find(byte[] data, int[] pattern, int from, int to)
        {
            for (int p = from; p + pattern.Length <= to; p++)
            {
                int i = 0;
                while (i < pattern.Length && (pattern[i] < 0 || data[p + i] == pattern[i])) i++;
                if (i == pattern.Length) return p;
            }
            return -1;
        }

        private static int FindLaunch(byte[] system)
        {
            for (int p = 0x10000; (p = Find(system, Launch, p, system.Length)) >= 0; p++)
                if (system[p + 2] == system[p + 12] && system[p + 3] == system[p + 13]) return p - 0x10000;
            return -1;
        }

        /// <summary>Starts setup again on a CMOS with the optimized or the fail-safe defaults.</summary>
        public void Restart(bool optimized) { if (StoreDefaults(optimized)) Start(); }

        /// <summary>Puts the optimized or the fail-safe defaults into CMOS. False = it failed, see Error.</summary>
        public bool StoreDefaults(bool optimized)
        {
            Reset();
            byte[] values = optimized ? optimal : failSafe;
            Array.Clear(cmos, 0, cmos.Length);
            // the BIOS stores them itself, which adds its checksums
            for (int i = 0x10; i < 0xF0; i++) cpu.Wr8((uint)(Frame + i), values[i]);
            // the drive types say which floppy drives there are, setup does the same when it saves
            cpu.Wr8(Frame + 0x14, (byte)(values[0x14] & 0x3E | ((values[0x10] & 0xF0) != 0 ? 1 : 0) | ((values[0x10] & 0x0F) != 0 ? 0x40 : 0)));
            Write(Frame + 0x15, 640);                      // base memory, found by POST
            // Gigabyte reads every byte back and writes it again until it is the same, and the clock has its own century
            cpu.Wr8(Frame + 0x32, (byte)(clock.Year / 100));
            return Call(writeCmos);
        }

        /// <summary>Starts setup from its first page. CMOS keeps what the last run saved.</summary>
        /// <param name="startup">The startup that came to setup. Null = it runs now, unseen.</param>
        public void Start(AwardStartup startup = null)
        {
            if (startup?.Variables == null) startup = Measure();
            Reset();
            if (startup != null)
            {
                cpu.Load(0, (int)Frame, startup.Variables);
                foreach (var part in startup.Notes) cpu.Load(0, (uint)part.Key, part.Value);
                // The system BIOS lies in RAM and POST changes it: it hides lines, fills in values and gives some items other texts, such as the
                // multiplier list of the ASUS boards, which depends on the processor
                cpu.Load(0, 0xE0000, startup.SystemBios());
            }
            before = (byte[])cmos.Clone();
            if (!Call(readCmos)) return;                   // what POST did with CMOS before it starts setup
            cpu.S[X86Cpu.CS] = ExtSegment;
            cpu.S[X86Cpu.DS] = cpu.S[X86Cpu.ES] = 0xF000;
            cpu.Ip = Word(0xF0000 + (uint)launch + 5);
            cpu.SetReg(4, 16, Frame - 0x100);
            Write(Frame + (uint)Word(0xF0000 + (uint)launch + 2), Frame - 0x100); // where setup finds the way back, from any page
            PushReturn();
            cpu.AL = 0xAA;                                 // called by POST, not by a test of the factory
            Run();
        }

        /// <summary>The startup of the board with the CMOS as it is now: what comes before setup. Throws when its code is not recognized.</summary>
        public AwardStartup Startup() { return new AwardStartup(system, flash, modules, addresses, cmos, launch, loader) { Clock = DateTime.Now + clockOffset }; }

        /// <summary>Runs POST for what it leaves for setup, such as the speed of the processor. Null = it does not get there.</summary>
        private AwardStartup Measure()
        {
            try
            {
                var startup = Startup();
                startup.EnterSetup();
                startup.Run(false);
                return startup.Variables == null ? null : startup;
            }
            catch (Exception ex) when (ex is FormatException || ex is IndexOutOfRangeException) { return null; }
        }

        /// <summary>A machine as POST leaves it: the parts of the BIOS in place, an empty screen.</summary>
        private void Reset()
        {
            cpu = new X86Cpu(0x200000) { Bus = this, SegmentLimitSwitch = true, DescriptorBases = true, OpenBus = true, Ram = AwardStartup.Ram, InstructionLimit = long.MaxValue - 1, Identity = AwardStartup.Processor, Flash = (byte[])flash.Clone() };
            keys.Clear();
            Ended = false;
            Error = ErrorDetails = null;
            clock = DateTime.Now + clockOffset;
            liveTick = 0;
            cursor = 0;
            StandardColors();

            cpu.Load(0xE000, 0, system);
            cpu.Load(ExtSegment, 0, ext);
            cpu.Load(TextSegment, 0, texts);
            for (uint v = 0; v < 0x100; v++) { Write(v * 4, X86Cpu.StubOffset); Write(v * 4 + 2, X86Cpu.StubSegment); }
            Write(0x410, 0x0226);                          // equipment
            Write(0x413, 640);
            Write(0x41A, 0x1E);                            // an empty keyboard buffer
            Write(0x41C, 0x1E);
            Write(0x480, 0x1E);
            Write(0x482, 0x3E);
            Write(0x449, SetupText.Cols << 8 | 3);
            Write(0x44C, 0x1000);
            Write(0x460, 0x0607);
            Write(0x463, 0x3D4);
            Write(0x484, 16 << 8 | SetupText.Rows - 1);
            Clear(0x07, 0, 0, SetupText.Rows - 1, SetupText.Cols - 1);
            cpu.SetReg(5, 16, Frame);
            cpu.SetReg(4, 16, Frame - 0x100);
        }

        private void PushReturn()
        {
            cpu.Push(0xF000, 16);
            cpu.Push((uint)launch + 10, 16);
        }

        /// <summary>Runs a far routine in E000 to its end. False = it failed, see Error.</summary>
        private bool Call(int offset)
        {
            cpu.S[X86Cpu.CS] = 0xE000;
            cpu.S[X86Cpu.DS] = cpu.S[X86Cpu.ES] = 0xF000;
            cpu.Ip = (uint)offset;
            PushReturn();
            Run();
            if (Ended) { Ended = false; return true; }
            Error = Error ?? "the code that reads or writes CMOS waits for a key.";
            return false;
        }

        private void Write(uint address, int value) { cpu.Wr8(address, (byte)value); cpu.Wr8(address + 1, (byte)(value >> 8)); }
        private ushort Word(uint address) { return (ushort)(cpu.Rd8(address) | cpu.Rd8(address + 1) << 8); }

        #region Run

        /// <summary>Runs until the program waits for a key or ends.</summary>
        private void Run()
        {
            if (Ended || Error != null) return;
            polls = 0;
            waiting = false;
            long limit = cpu.Count + KeyLimit;
            try
            {
                while (!waiting && (polls < idle || keys.Count > 0))
                {
                    ushort cs = cpu.S[X86Cpu.CS];
                    if (cs == 0xE000 && cpu.Ip == loader) AwardStartup.LoadModule(cpu, modules);
                    else if (cs == 0xF000 && (cpu.Ip == launch + 10 || cpu.Ip == 0xFFF0 || cpu.Ip == 0xE05B) || cs == 0xFFFF && cpu.Ip == 0) Ended = true;
                    else if (cs == ExtSegment && cpu.Ip == search && cpu.CX > 0) SkipSearch();
                    if (Ended) return;
                    cpu.Step();
                    if (cpu.Halted) throw new EmuFault("it halted the CPU.");
                    if (cpu.Count > limit) throw new EmuFault(string.Format("it does not come back to the keyboard (at {0:X4}:{1:X4}).", cpu.S[X86Cpu.CS], cpu.Ip));
                }
            }
            catch (EndlessLoop) { Ended = true; }          // the board was told to restart and that takes a moment
            catch (EmuFault ex) { Error = ex.Message; ErrorDetails = cpu.DescribeRecent(8); }
        }

        /// <summary>
        /// Does the search of awardext up to the next hit or the end: setup starts with a dozen of them, most of its time. As repe cmpsb does,
        /// it goes on behind the byte that differs.
        /// </summary>
        private void SkipSearch()
        {
            uint text = ((uint)ExtSegment << 4) + cpu.SI, segment = (uint)cpu.S[X86Cpu.ES] << 4;
            int di = cpu.DI, length = cpu.CX;
            while (di < 0xFF00)
            {
                int i = 0;
                while (i < length && cpu.Rd8(text + (uint)i) == cpu.Rd8(segment + (uint)(di + i & 0xFFFF))) i++;
                if (i == length) break;                    // the program looks at it itself
                di += i + 1;
            }
            cpu.SetReg(7, 16, (uint)di & 0xFFFF);
            if (di >= 0xFF00) cpu.Ip += SearchEnd;
        }

        private const double TicksPerSecond = 1193182.0 / 65536;
        private const int LoopPolls = 200, MaxTicks = 4, LostTicks = 40;

        /// <summary>
        /// Lets setup go on without a key for the time that has passed since the last call, as on the board. Its loop asks for a key 200 times, then
        /// draws the date and the time and, in every 32nd tick of the timer (0040:006C), so every 1.76 seconds, draws the values of the sensors
        /// again. Here the loop runs once per tick, on the board much more often. True if the screen or the state changed.
        /// </summary>
        public bool Idle()
        {
            if (Ended || Error != null) return false;
            clock = DateTime.Now + clockOffset;
            long now = (long)(clock.TimeOfDay.TotalSeconds * TicksPerSecond);
            if (liveTick == 0 || now < liveTick || now - liveTick > LostTicks) liveTick = now - 1;
            var screen = ScreenBytes();
            for (int i = 0; i < MaxTicks && liveTick < now && !Ended && Error == null; i++)
            {
                liveTick++;
                Tick(liveTick);
            }
            return Ended || Error != null || !ScreenBytes().SequenceEqual(screen);
        }

        /// <summary>One round of setup's loop at a tick of the timer (Idle, tests).</summary>
        internal void Tick(long tick)
        {
            for (int i = 0; i < 4; i++) cpu.Wr8(0x46C + (uint)i, (byte)(tick >> 8 * i));
            Wait(LoopPolls);
        }

        private byte[] ScreenBytes() { return cpu.Mem.Skip((int)TextScreen).Take(SetupText.Cols * SetupText.Rows * 2).ToArray(); }

        /// <summary>Lets setup run without a key until it has asked for one so many times.</summary>
        internal void Wait(int emptyPolls)
        {
            idle = emptyPolls;
            try { Run(); }
            finally { idle = IdlePolls; }
        }

        /// <summary>Presses a key (scan code in the high byte, character in the low one) and runs until setup waits again.</summary>
        public void Press(ushort key)
        {
            if (Ended || Error != null) return;
            keys.Enqueue(key);
            Run();
        }

        bool IX86Bus.HandleInterrupt(X86Cpu c, byte vector)
        {
            switch (vector)
            {
                case 0x10: Video(); break;
                case 0x16: Keyboard(); break;
                case 0x1A:
                    c.SetCarry(false);
                    if (c.AH == 0) { ticks++; c.CX = (ushort)(ticks >> 16); c.SetReg(2, 16, (uint)ticks & 0xFFFF); c.AL = 0; }
                    else if (c.AH == 2) { c.CX = (ushort)(Bcd(clock.Hour) << 8 | Bcd(clock.Minute)); c.SetReg(2, 16, (uint)Bcd(clock.Second) << 8); }
                    else if (c.AH == 4) { c.CX = (ushort)(Bcd(clock.Year / 100) << 8 | Bcd(clock.Year % 100)); c.SetReg(2, 16, (uint)(Bcd(clock.Month) << 8 | Bcd(clock.Day))); }
                    else c.SetCarry(true);
                    break;
                case 0x15: c.SetCarry(true); c.AH = 0x86; break;
                case 0x13: c.SetCarry(true); c.AH = 0x01; break;
                case 0x19: Ended = true; break;
            }
            return true;
        }

        private void Keyboard()
        {
            switch (cpu.AH & 0xEF)
            {
                case 0:
                    polls = 0;
                    if (keys.Count > 0) { cpu.AX = keys.Dequeue(); break; }
                    waiting = true;                        // the call is made again when there is a key
                    cpu.Ip = cpu.Ip - 2 & 0xFFFF;
                    break;
                case 1:
                    cpu.SetZero(keys.Count == 0);
                    if (keys.Count == 0) polls++;
                    else { cpu.AX = keys.Peek(); polls = 0; }
                    break;
                case 2: cpu.AL = 0; break;
                case 5:                                    // the page of a Setup extension hands keys back this way
                    var rest = keys.ToArray();
                    keys.Clear();
                    keys.Enqueue(cpu.CX);
                    foreach (ushort key in rest) keys.Enqueue(key);
                    cpu.AL = 0;
                    break;
            }
        }

        private void Video()
        {
            uint at = TextScreen + (uint)cursor * 2;
            bool inside = cursor < SetupText.Cols * SetupText.Rows;
            switch (cpu.AH)
            {
                case 0x00: Clear(0x07, 0, 0, SetupText.Rows - 1, SetupText.Cols - 1); cursor = 0; StandardColors(); break;
                case 0x02: cursor = (cpu.DX >> 8) * SetupText.Cols + (cpu.DX & 0xFF); break;
                case 0x03: cpu.SetReg(2, 16, (uint)(cursor / SetupText.Cols << 8 | cursor % SetupText.Cols)); cpu.CX = 0x0607; break;
                case 0x06: case 0x07: Scroll(cpu.AH == 0x06); break;
                case 0x08: if (inside) cpu.AX = Word(at); break;
                case 0x09: case 0x0A:
                    for (int i = cursor; i < Math.Min(cursor + cpu.CX, SetupText.Cols * SetupText.Rows); i++)
                    {
                        cpu.Wr8(TextScreen + (uint)i * 2, cpu.AL);
                        if (cpu.AH == 0x09) cpu.Wr8(TextScreen + (uint)i * 2 + 1, cpu.BL);
                    }
                    break;
                case 0x0E: if (inside) { cpu.Wr8(at, cpu.AL); cursor++; } break;
                case 0x0F: cpu.AX = SetupText.Cols << 8 | 3; cpu.BX = cpu.BL; break;
                case 0x10:
                    int register = cpu.BX & 0xFF;
                    if (cpu.AL == 0x03) bright = cpu.BL == 0;
                    else if (cpu.AL == 0x07) cpu.BX = (ushort)(DacOf(cpu.BL & 15) << 8 | cpu.BL);
                    else if (cpu.AL == 0x10)
                    {
                        dac[register * 3] = (byte)(cpu.DX >> 8 & 63);
                        dac[register * 3 + 1] = (byte)(cpu.CX >> 8 & 63);
                        dac[register * 3 + 2] = (byte)(cpu.CX & 63);
                    }
                    break;
                case 0x1A: cpu.AX = 0x001A; cpu.BX = 8; break;
            }
        }

        /// <summary>The register of the graphics card's color table a text color uses.</summary>
        private static int DacOf(int color) { return color == 6 ? 0x14 : color < 8 ? color : 0x30 + color; }

        private void StandardColors()
        {
            bright = false;
            byte[] standard = SetupPalette.Standard;
            for (int i = 0; i < 16; i++) Array.Copy(standard, i * 3, dac, DacOf(i) * 3, 3);
        }

        /// <summary>The shades the graphics card shows now.</summary>
        internal byte[] Shades { get { return Enumerable.Range(0, 16).SelectMany(i => dac.Skip(DacOf(i) * 3).Take(3)).ToArray(); } }

        private void Clear(byte attribute, int top, int left, int bottom, int right)
        {
            for (int row = top; row <= Math.Min(bottom, SetupText.Rows - 1); row++)
                for (int column = left; column <= Math.Min(right, SetupText.Cols - 1); column++) Write(TextScreen + (uint)(row * SetupText.Cols + column) * 2, attribute << 8 | 0x20);
        }

        private void Scroll(bool up)
        {
            int top = cpu.CX >> 8, left = cpu.CX & 0xFF, bottom = Math.Min(cpu.DX >> 8, SetupText.Rows - 1), right = Math.Min(cpu.DX & 0xFF, SetupText.Cols - 1);
            int lines = cpu.AL == 0 || cpu.AL > bottom - top ? bottom - top + 1 : cpu.AL;
            for (int i = 0; i <= bottom - top - lines; i++)
            {
                int to = up ? top + i : bottom - i, from = up ? to + lines : to - lines;
                for (int column = left; column <= right; column++)
                    Write(TextScreen + (uint)(to * SetupText.Cols + column) * 2, Word(TextScreen + (uint)(from * SetupText.Cols + column) * 2));
            }
            if (up) Clear(cpu.BH, bottom - lines + 1, left, bottom, right);
            else Clear(cpu.BH, top, left, top + lines - 1, right);
        }

        internal static byte Bcd(int value) { return (byte)(value / 10 << 4 | value % 10); }

        #endregion

        #region Hardware

        uint IX86Bus.PortIn(ushort port, int size)
        {
            switch (port)
            {
                case 0x40: case 0x42: return timer -= 77;
                case 0x61: return port61 ^= 0x10;          // the refresh bit delay loops wait for
                case 0x64: return 0x1C;                    // keyboard controller ready
                case 0x70: return (uint)cmosIndex;
                case 0x71: return ReadCmos(cmosIndex);
                case 0x72: return (uint)cmosHighIndex;
                case 0x73: return ReadCmos(0x80 | cmosHighIndex);
                case 0x92: return 2;
                case 0xE4: return 1;                       // uGuru: an answer is ready
                case 0xE0: return Guru(guruCommand, guruChannel);
                case 0x296: return AwardStartup.Sensor(monitor); // the late EPoX setup divides by zero without them
                case 0xCF8: if (size == 32) return configAddress; break;
                case 0xCFC:                                // EPoX: the ROMSIP check finds the slot with these, the same chipset as in AwardStartup
                    if (chipset && configAddress == 0x800000F0) return 0;
                    if (chipset && configAddress == 0x80000008) return size == 8 ? 0xA2u : size == 16 ? 0x00A2u : 0x060000A2u;
                    break;
            }
            return size == 8 ? 0xFF : size == 16 ? 0xFFFF : 0xFFFFFFFF;
        }

        void IX86Bus.PortOut(ushort port, int size, uint value)
        {
            if (port == 0x70) cmosIndex = (int)(value & 0x7F);
            else if (port == 0x72) cmosHighIndex = (int)(value & 0x7F);
            else if (port == 0x71)
            {
                cmos[cmosIndex] = (byte)value;
                if (cmosIndex < 0x0A) SetClock(cmosIndex, (byte)value);
            }
            else if (port == 0x73) cmos[0x80 | cmosHighIndex] = (byte)value;
            else if (port == 0xCF8 && size == 32) configAddress = value;
            else if (port == 0x442E) cpu.FlashService(port, value);
            else if (port == 0x295) monitor = (byte)value;
            else if (port == 0xE4) { guruCommand = (byte)value; guruChannel = 0; }
            else if (port == 0xE0) guruChannel = (byte)value;
            else if (port == 0x64 && (byte)value == 0xFE || port == 0xCF9 && (value & 4) != 0) Ended = true; // reset
        }

        /// <summary>
        /// The answer of the Abit uGuru chip: temperatures of 35 degrees, fans of 3000 rpm and the nominal voltages (in steps of
        /// 3500/256 mV behind the board's dividers), 0 for the rest. Without plausible temperatures the AN7 setup divides by zero.
        /// </summary>
        internal static byte Guru(byte command, byte channel)
        {
            if (command == 0x26) return 50;
            if (command != 0x21) return 0;
            switch (channel)
            {
                case 0x03: return 121;                     // CPU core 1.65 V
                case 0x04: return 190;                     // DDR 2.6 V
                case 0x05: case 0x0D: return 193;          // 3.3 V
                case 0x06: case 0x0B: return 204;          // 5 V
                case 0x08: return 211;                     // 12 V
                case 0x09: return 110;                     // AGP 1.5 V
                case 0x0A: return 95;                      // DDR termination
                default: return 35;
            }
        }

        /// <summary>Setup writes the date and the time to the clock chip at once, one register after the other.</summary>
        private void SetClock(int register, byte value)
        {
            int n = (value >> 4) * 10 + (value & 15);
            int year = clock.Year, month = clock.Month, day = clock.Day, hour = clock.Hour, minute = clock.Minute, second = clock.Second;
            switch (register)
            {
                case 0x00: second = n; break;
                case 0x02: minute = n; break;
                case 0x04: hour = n; break;
                case 0x07: day = n; break;
                case 0x08: month = n; break;
                case 0x09: year = year / 100 * 100 + n; break;
                default: return;
            }
            if (second > 59 || minute > 59 || hour > 23 || month < 1 || month > 12 || day < 1) return;
            var changed = new DateTime(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)), hour, minute, second);
            if (changed == new DateTime(clock.Year, clock.Month, clock.Day, clock.Hour, clock.Minute, clock.Second)) return;
            clockOffset += changed - clock;
            clock = changed;
        }

        private byte ReadCmos(int index)
        {
            switch (index)
            {
                case 0x00: return Bcd(clock.Second);
                case 0x02: return Bcd(clock.Minute);
                case 0x04: return Bcd(clock.Hour);
                case 0x06: return (byte)(clock.DayOfWeek + 1);
                case 0x07: return Bcd(clock.Day);
                case 0x08: return Bcd(clock.Month);
                case 0x09: return Bcd(clock.Year % 100);
                case 0x0A: return 0x26;
                case 0x0B: return 0x02;
                case 0x0D: return 0x80;
                case 0x32: return Bcd(clock.Year / 100);
                default: return cmos[index];
            }
        }

        #endregion

        #region Screen

        /// <summary>
        /// Moves the selection to the line in a row of the screen with the arrow keys, as far as it goes: an option of an open list, else
        /// a line of the page. In a main menu with two columns the screen column says which one.
        /// </summary>
        public void Select(int row, int column)
        {
            int at;
            var screen = Draw();
            if (OptionRow(screen) >= 0 ? RowText(screen, row).IndexOf("..... [", StringComparison.Ordinal) < 0 : row < 3 || row > 21) return;
            bool twoColumns = Enumerable.Range(38, 5).Any(c => screen.Ch[1, c] == '╤');
            for (int side = 0; side < 2 && twoColumns && Selected(out at) >= 0 && at < 40 != column < 40; side++) Press(column < 40 ? KeyLeft : KeyRight);
            for (int from = Selected(out at), i = 0; from >= 0 && from != row && i < SetupText.Rows; i++)
            {
                bool down = from < row;
                Press(down ? KeyDown : KeyUp);
                int now = Selected(out at);
                if (now < 0 || (down ? now <= from || now > row : now >= from || now < row)) break; // nothing to select on that row
                from = now;
            }
        }

        /// <summary>The row and first column of the selected option or line, -1 when nothing is.</summary>
        private int Selected(out int column)
        {
            column = 0;
            var screen = Draw();
            int option = OptionRow(screen);
            if (option >= 0) return option;
            // tabbed setups of ASUS: the label in the Highlight colour, the others: the value in the Selection colour
            int table = BiosInfo.SetupColorsAt(system, ext);
            byte[] colors = table >= 0 ? system.Skip(table).Take(8).ToArray() : asus ? BiosInfo.TabbedSetupColors : BiosInfo.ClassicSetupColors;
            byte mark = (byte)(colors[asus ? 1 : 2] & (bright ? 0xFF : 0x7F));
            for (int row = 3; row < SetupText.Rows; row++)
                for (int c = 0; c < SetupText.Cols; c++)
                    if (((int)screen.Bg[row, c] << 4 | (int)screen.Fg[row, c]) == mark)
                    {
                        column = c;
                        return row;
                    }
            return -1;
        }

        /// <summary>The row of the marked option while a list is open over the page, else -1.</summary>
        private static int OptionRow(SetupText screen)
        {
            return Enumerable.Range(0, SetupText.Rows).Where(r => RowText(screen, r).IndexOf("..... [■]", StringComparison.Ordinal) >= 0).DefaultIfEmpty(-1).First();
        }

        private static string RowText(SetupText screen, int row)
        {
            return new string(Enumerable.Range(0, SetupText.Cols).Select(c => screen.Ch[row, c]).ToArray());
        }

        /// <summary>The 80x25 screen.</summary>
        public SetupText Draw()
        {
            return ToText(Enumerable.Range(0, SetupText.Cols * SetupText.Rows).Select(i => (ushort)(cpu.Mem[TextScreen + i * 2] | cpu.Mem[TextScreen + i * 2 + 1] << 8)).ToArray(), SetupPalette.Colors(Shades), bright);
        }

        /// <summary>Cells of a text screen as the video memory has them: character and attribute.</summary>
        public static SetupText ToText(ushort[] cells, int[] shades = null, bool brightBackgrounds = false)
        {
            var text = new SetupText(shades, brightBackgrounds);
            for (int i = 0; i < SetupText.Cols * SetupText.Rows; i++) text.Put(i / SetupText.Cols, i % SetupText.Cols, ToChar((byte)cells[i]).ToString(), (byte)(cells[i] >> 8));
            return text;
        }

        public static char ToChar(byte c) { return c < 0x20 ? AmiSetupScreen.LowCharacters[c] : SetupText.FromBios(((char)c).ToString())[0]; }

        #endregion
    }
}
