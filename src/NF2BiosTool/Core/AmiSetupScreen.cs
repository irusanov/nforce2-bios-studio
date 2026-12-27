using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Runs the setup program of an AMIBIOS 8 image itself: the Setup Client (part 04h) with its display module (18h), the
    /// texts (21h) and the runtime sections of the SLAB part (1Bh), on X86Cpu. So the screen shows what the edited setup data
    /// does with the board's own code. The machine around it is small: a text screen, a keyboard, a clock and CMOS holding
    /// the image's optimal defaults. There is no chipset, so what BIOS code measures or reads from hardware is meaningless.
    ///
    /// POST starts the client by writing five far pointers after its first jump: CMOS functions (+3), memory allocator (+7),
    /// display module (+0Bh), setup data (+0Fh) and setup services (+13h).
    /// </summary>
    public sealed class AmiSetupScreen : IX86Bus
    {
        private const ushort ClientSegment = 0x5000, DisplaySegment = 0x6000, TextSegment = 0x7000, StackSegment = 0x1000;
        private const uint ScreenStub = 0x500, ReturnStub = 0x510, TextDirectory = 0x900;
        private const byte ScreenVector = 0x60;            // the display module calls INT 10h by its address, so that needs real code
        private const uint LowMemory = 0x80000, HighMemory = 0x200000;
        private const int MemorySize = 0x600000;
        private const int IdlePolls = 60;                  // empty keyboard polls in a row = the program waits for a key
        private const long KeyLimit = 60000000;            // instructions one key may take

        private readonly byte[] slab, client, display, texts;
        private readonly byte[] cmos = new byte[0x100];
        private readonly byte[] characters = new byte[SetupText.Cols * SetupText.Rows], attributes = new byte[SetupText.Cols * SetupText.Rows];
        private X86Cpu cpu;
        private readonly Queue<ushort> keys = new Queue<ushort>();
        private int polls, cursor, cmosIndex, cmosHighIndex;
        private byte port61;
        private Func<uint, uint> registers;
        private byte[] flash;
        private uint configAddress;
        private readonly SortedList<uint, uint> blocks = new SortedList<uint, uint>(); // allocated memory: address, size
        private ushort allocatorSegment, allocatorOffset, entrySegment, entryOffset;
        private uint cmosFunctions;
        private DateTime clock;
        private bool pressed;
        private AmiSetupPage lastPage;
        private AmiSetupLine lastLine;

        /// <summary>The setup data the program runs with.</summary>
        public AmiSetup Setup { get; private set; }
        /// <summary>The program ended itself (saved, discarded or loaded defaults and left).</summary>
        public bool Ended { get; private set; }
        /// <summary>Why the program stopped, null while it runs.</summary>
        public string Error { get; private set; }

        private AmiSetupScreen(byte[] slab, byte[] client, byte[] display, byte[] texts)
        {
            this.slab = slab;
            this.client = client;
            this.display = display;
            this.texts = texts;
        }

        public static AmiSetupScreen Load(AmiBios bios)
        {
            if (bios == null) throw new ArgumentNullException(nameof(bios));
            return Load(id =>
            {
                var part = bios.Modules.FirstOrDefault(m => m.PartId == id);
                if (part == null) throw new FormatException(string.Format("The image has no part {0:X2}h, which setup needs.", id));
                return id == 0x04 ? AmiCurrentValues.Preview(part.GetData()) : part.GetData();
            });
        }

        /// <summary>With registers (by the address for port CF8h) and the flash chip, so that current values are read and shown.</summary>
        internal static AmiSetupScreen Load(AmiBios bios, Func<uint, uint> registers, byte[] flash)
        {
            return Load(id => bios.Modules.First(m => m.PartId == id).GetData(), registers, flash);
        }

        public static AmiSetupScreen Load(Func<byte, byte[]> part) { return Load(part, null, null); }

        private static AmiSetupScreen Load(Func<byte, byte[]> part, Func<uint, uint> registers, byte[] flash)
        {
            var screen = new AmiSetupScreen(part(0x1B), part(0x04), part(0x18), part(0x21)) { registers = registers, flash = flash };
            screen.Setup = AmiSetup.Parse(screen.slab, screen.texts);
            screen.Restart(true);
            return screen;
        }

        /// <summary>Starts setup again on a CMOS with the optimal or the fail-safe defaults.</summary>
        public void Restart(bool optimal)
        {
            Array.Clear(cmos, 0, cmos.Length);
            Setup.CopyDefaults(cmos, optimal);
            Start();
        }

        #region Start

        /// <summary>Starts setup from its first page. CMOS keeps what the last run saved.</summary>
        public void Start()
        {
            pressed = false;
            cpu = new X86Cpu(MemorySize) { Bus = this, SegmentLimitSwitch = true, Flash = flash };
            keys.Clear();
            Ended = false;
            Error = null;
            blocks.Clear();
            lastPage = null;
            lastLine = null;
            clock = DateTime.Now;
            for (int i = 0; i < characters.Length; i++) { characters[i] = 0x20; attributes[i] = 7; }

            LoadSections();
            cpu.Load(ClientSegment, 0, client);
            cpu.Load(DisplaySegment, 0, display);
            cpu.Load(TextSegment, 0, texts);
            for (uint v = 0; v < 0x100; v++) { Write(v * 4, X86Cpu.StubOffset); Write(v * 4 + 2, X86Cpu.StubSegment); }
            Write(0x10 * 4, (ushort)ScreenStub);
            Write(0x10 * 4 + 2, 0);
            cpu.Load(0, ScreenStub, new byte[] { 0xCD, ScreenVector, 0xCF });
            cpu.Load(0, 0x449, new byte[] { 3, SetupText.Cols, 0 });
            Write(0x460, 0x0607);
            Write(0x463, 0x3D4);
            cpu.Load(0, 0x484, new byte[] { SetupText.Rows - 1, 16 });

            // one language: "HMLM", its code, where the list starts, its length, the list (code, address)
            Write(TextDirectory, 0x4D48);
            Write(TextDirectory + 2, 0x4D4C);
            ushort language = Word(texts, 4);
            Write(TextDirectory + 4, language);
            Write(TextDirectory + 6, 0x10);
            Write(TextDirectory + 8, 1);
            Write(TextDirectory + 0x10, language);
            Write(TextDirectory + 0x12, TextSegment << 4 & 0xFFFF);
            Write(TextDirectory + 0x14, TextSegment >> 12);

            var post = AmiSetup.Section(slab, "POST_CSEG", out _);
            Launch(post);
            cpu.S[X86Cpu.SS] = StackSegment;
            cpu.S[X86Cpu.GS] = 0xF000;
            cpu.S[X86Cpu.FS] = DataSegment(post);
            cpu.ExitSegment = (int)(ReturnStub >> 4);
            cpu.ExitOffset = 0;
            CallDisplay(1);                                // text mode
            CallDisplay(6, (ushort)TextDirectory, 0);      // where the texts are
            CallDisplay(5, language);
            cpu.S[X86Cpu.DS] = 0x40;
            cpu.S[X86Cpu.ES] = 0;
            cpu.R[0] = cmosFunctions;                       // POST still has their address in EAX, the routine keeps it
            Call(entrySegment, entryOffset);
            Run();
        }

        private void LoadSections()
        {
            int count = Word(slab, 0);
            long at = Word(slab, 2);
            for (int i = 0; i < count; i++)
            {
                uint address = BitConverter.ToUInt32(slab, 4 + 8 * i), size = BitConverter.ToUInt32(slab, 8 + 8 * i);
                if ((size & 0x80000000) == 0) continue;
                size &= 0x7FFFFFFF;
                if (address >= 0x1000 && address + size <= 0x100000) Buffer.BlockCopy(slab, (int)at, cpu.Mem, (int)address, (int)size);
                at += size;
            }
        }

        /// <summary>The far pointers POST gives the client, read from its code: push segment, push offset, pop dword [si+n].</summary>
        private void Launch(byte[] post)
        {
            // 68 sg sg 68 of of 66 8F 44 0F (data), the same to 07 (allocator), 66 64 FF 36 .. .. 66 8F 44 0B (display module),
            // 68 sg sg 68 of of 66 58 66 89 44 03 (CMOS functions)
            var code = new[] { 0x68, -1, -1, 0x68, -1, -1, 0x66, 0x8F, 0x44, 0x0F, 0x68, -1, -1, 0x68, -1, -1, 0x66, 0x8F, 0x44, 0x07,
                0x66, 0x64, 0xFF, 0x36, -1, -1, 0x66, 0x8F, 0x44, 0x0B, 0x68, -1, -1, 0x68, -1, -1, 0x66, 0x58, 0x66, 0x89, 0x44, 0x03 };
            int found = Find(post, code, 0);
            if (found < 0 || Find(post, code, found + 1) >= 0) throw new FormatException("The code that starts setup is not recognized in this BIOS, so its screen can't be shown.");
            uint header = (uint)ClientSegment << 4;
            Action<int, int> pointer = (field, at) => { Write(header + (uint)field, Word(post, at + 4)); Write(header + (uint)field + 2, Word(post, at + 1)); };
            pointer(0x0F, found);
            pointer(0x07, found + 10);
            pointer(0x03, found + 30);
            cmosFunctions = (uint)(Word(post, found + 31) << 16 | Word(post, found + 34));
            allocatorSegment = Word(post, found + 11);
            allocatorOffset = Word(post, found + 14);
            Write(header + 0x0B, 0);
            Write(header + 0x0D, DisplaySegment);

            // POST leaves the client's address in GS and calls a routine beside the setup data, which adds the services (+13h)
            int slot = Find(post, new[] { 0x65, 0x89, 0x36 }, found - 0x20), call = Find(post, new[] { 0x9A, -1, -1, post[found + 1], post[found + 2] }, found + code.Length);
            if (slot < 0 || slot > found || call < 0 || call > found + 0x60) throw new FormatException("The code that starts setup is not recognized in this BIOS, so its screen can't be shown.");
            Write(0xF0000 + (uint)Word(post, slot + 3), 0);
            Write(0xF0000 + (uint)Word(post, slot + 3) + 2, ClientSegment);
            // POST sets the last CMOS index the BIOS uses: mov cx, cs:[n] / inc cx / xor bx, bx / call the CMOS read
            int last = Find(post, new[] { 0x2E, 0x8B, 0x0E, -1, -1, 0x41, 0x33, 0xDB, 0x9A }, 0);
            if (last >= 0 && Setup.LastDefault > 0) Write(((uint)Word(post, found + 31) << 4) + Word(post, last + 3), (ushort)Setup.LastDefault);
            entrySegment = Word(post, call + 3);
            entryOffset = Word(post, call + 1);
        }

        /// <summary>The segment most of POST's code loads into FS.</summary>
        private static ushort DataSegment(byte[] post)
        {
            var seen = new Dictionary<ushort, int>();
            for (int p = 0; (p = Find(post, new[] { 0x68, -1, -1, 0x0F, 0xA1 }, p)) >= 0; p++)
            {
                int n;
                seen.TryGetValue(Word(post, p + 1), out n);
                seen[Word(post, p + 1)] = n + 1;
            }
            if (seen.Count == 0) throw new FormatException("The BIOS data segment is not recognized.");
            return seen.OrderByDescending(s => s.Value).First().Key;
        }

        private static int Find(byte[] data, int[] pattern, int from)
        {
            for (int p = from; p + pattern.Length <= data.Length; p++)
            {
                int i = 0;
                while (i < pattern.Length && (pattern[i] < 0 || data[p + i] == pattern[i])) i++;
                if (i == pattern.Length) return p;
            }
            return -1;
        }

        private static ushort Word(byte[] data, int at) { return (ushort)(data[at] | data[at + 1] << 8); }
        private void Write(uint address, ushort value) { cpu.Wr8(address, (byte)value); cpu.Wr8(address + 1, (byte)(value >> 8)); }
        private uint ReadStack(uint at, int size) { return cpu.ReadMem(X86Cpu.SS, (ushort)(cpu.SP + at), size); }

        /// <summary>Calls a function of the display module: its number and arguments are on the stack, last pushed first.</summary>
        private void CallDisplay(ushort function, params ushort[] arguments)
        {
            cpu.SetReg(4, 16, 0xFF00);
            for (int i = arguments.Length - 1; i >= 0; i--) cpu.Push(arguments[i], 16);
            cpu.Push(function, 16);
            Call(DisplaySegment, 0);
            Run();
            if (Error != null) throw new FormatException("The display module of setup does not run: " + Error);
            Ended = false;
        }

        private void Call(ushort segment, ushort offset)
        {
            cpu.Push((uint)cpu.ExitSegment, 16);
            cpu.Push((uint)cpu.ExitOffset, 16);
            cpu.S[X86Cpu.CS] = segment;
            cpu.Ip = offset;
            cpu.Exited = false;
        }

        #endregion

        #region Run

        /// <summary>Runs until the program waits for a key or ends.</summary>
        private void Run()
        {
            if (Ended || Error != null) return;
            polls = 0;
            long limit = cpu.Count + KeyLimit;
            try
            {
                while (polls < IdlePolls || keys.Count > 0)
                {
                    if (cpu.S[X86Cpu.CS] == allocatorSegment && cpu.Ip == allocatorOffset) Allocate();
                    cpu.Step();
                    // back to POST, or a restart by the reset vector after saving
                    if (cpu.Exited || (cpu.S[X86Cpu.CS] << 4) + cpu.Ip == 0xFFFF0) { Ended = true; return; }
                    if (cpu.Halted) throw new EmuFault("it halted the CPU.");
                    if (cpu.Count > limit) throw new EmuFault(string.Format("it does not come back to the keyboard (at {0:X4}:{1:X4}).", cpu.S[X86Cpu.CS], cpu.Ip));
                }
            }
            catch (EmuFault ex) { Error = ex.Message; }
        }

        /// <summary>The far call to POST's memory manager: function 0 allocates (paragraphs, handle, flags), 2 frees.</summary>
        private void Allocate()
        {
            uint address = 0;
            uint function = ReadStack(4, 16);
            if (function == 0)
            {
                uint size = Math.Max(16, ReadStack(6, 32) << 4);
                bool low = (ReadStack(14, 16) & 2) == 0;
                uint at = low ? LowMemory : HighMemory, end = low ? 0xA0000 : (uint)MemorySize;
                foreach (var block in blocks)              // sorted, so the first gap that is large enough
                    if (block.Key >= at && block.Key < end)
                    {
                        if (at + size <= block.Key) break;
                        at = block.Key + block.Value;
                    }
                if (size < end && at + size <= end) blocks[address = at] = size;
            }
            else if (function == 2 && !blocks.Remove(ReadStack(6, 32))) address = 0x10001; // not allocated
            cpu.AX = (ushort)address;
            cpu.SetReg(2, 16, address >> 16);
            cpu.Ip = (ushort)cpu.Pop(16);
            cpu.S[X86Cpu.CS] = (ushort)cpu.Pop(16);
        }

        /// <summary>Presses a key (scan code in the high byte, character in the low one) and runs until setup waits again.</summary>
        public void Press(ushort key)
        {
            pressed = true;
            if (Ended || Error != null) return;
            keys.Enqueue(key);
            Run();
        }

        bool IX86Bus.HandleInterrupt(X86Cpu c, byte vector)
        {
            switch (vector)
            {
                case ScreenVector: Video(); break;
                case 0x16: Keyboard(); break;
                case 0x1A:
                    c.SetCarry(false);
                    if (c.AH == 2) { c.CX = (ushort)(Bcd(clock.Hour) << 8 | Bcd(clock.Minute)); c.SetReg(2, 16, (uint)Bcd(clock.Second) << 8); }
                    else if (c.AH == 4) { c.CX = (ushort)(Bcd(clock.Year / 100) << 8 | Bcd(clock.Year % 100)); c.SetReg(2, 16, (uint)(Bcd(clock.Month) << 8 | Bcd(clock.Day))); }
                    else if (c.AH == 0) { uint ticks = (uint)(clock.TimeOfDay.TotalSeconds * 18.2065); c.CX = (ushort)(ticks >> 16); c.SetReg(2, 16, ticks & 0xFFFF); c.AL = 0; }
                    break;
                case 0x15: c.SetCarry(true); c.AH = 0x86; break;
            }
            return true;
        }

        private void Keyboard()
        {
            switch (cpu.AH & 0xEF)
            {
                case 0:
                    if (keys.Count == 0) throw new EmuFault("it waits for a key in a way this preview does not know.");
                    cpu.AX = keys.Dequeue();
                    polls = 0;
                    break;
                case 1:
                    cpu.SetZero(keys.Count == 0);
                    if (keys.Count == 0) polls++;
                    else { cpu.AX = keys.Peek(); polls = 0; }
                    break;
                case 2: cpu.AL = 0; break;
            }
        }

        private void Video()
        {
            int size = characters.Length;
            switch (cpu.AH)
            {
                case 0x02: cursor = (cpu.DX >> 8) * SetupText.Cols + (cpu.DX & 0xFF); break;
                case 0x03: cpu.SetReg(2, 16, (uint)(cursor / SetupText.Cols << 8 | cursor % SetupText.Cols)); cpu.CX = 0x0607; break;
                case 0x06:
                case 0x07:
                    for (int row = cpu.CX >> 8; row <= Math.Min(cpu.DX >> 8, SetupText.Rows - 1); row++)
                        for (int column = cpu.CX & 0xFF; column <= Math.Min(cpu.DX & 0xFF, SetupText.Cols - 1); column++)
                            if (cpu.AL == 0) { characters[row * SetupText.Cols + column] = 0x20; attributes[row * SetupText.Cols + column] = cpu.BH; }
                    break;
                case 0x08: if (cursor < size) cpu.AX = (ushort)(attributes[cursor] << 8 | characters[cursor]); break;
                case 0x09:
                case 0x0A:
                    for (int i = cursor; i < Math.Min(cursor + cpu.CX, size); i++)
                    {
                        characters[i] = cpu.AL;
                        if (cpu.AH == 0x09) attributes[i] = cpu.BL;
                    }
                    break;
                case 0x0E: if (cursor < size) characters[cursor++] = cpu.AL; break;
                case 0x0F: cpu.AX = SetupText.Cols << 8 | 3; cpu.BX = cpu.BL; break;
                case 0x1A: cpu.AX = 0x001A; cpu.BX = 8; break;
            }
        }

        private static int Bcd(int value) { return value / 10 << 4 | value % 10; }

        uint IX86Bus.PortIn(ushort port, int size)
        {
            switch (port)
            {
                case 0x61: return port61 ^= 0x10;          // the refresh bit delay loops wait for
                case 0x70: return (uint)cmosIndex;
                case 0x71: return ReadCmos(cmosIndex);
                case 0x72: return (uint)cmosHighIndex;
                case 0x73: return ReadCmos(0x80 | cmosHighIndex);
                case 0xCF8: if (size == 32) return configAddress; break;
                case 0xCFC: if (size == 32 && registers != null) return registers(configAddress); break;
            }
            return size == 8 ? 0xFF : size == 16 ? 0xFFFF : 0xFFFFFFFF;
        }

        void IX86Bus.PortOut(ushort port, int size, uint value)
        {
            if (port == 0x70) cmosIndex = (int)(value & 0x7F);
            else if (port == 0xCF8 && size == 32) configAddress = value;
            else if (port == 0x72) cmosHighIndex = (int)(value & 0x7F);
            else if (port == 0x71) cmos[cmosIndex] = (byte)value;
            else if (port == 0x73) cmos[0x80 | cmosHighIndex] = (byte)value;
        }

        private byte ReadCmos(int index)
        {
            switch (index)
            {
                case 0x00: return (byte)Bcd(clock.Second);
                case 0x02: return (byte)Bcd(clock.Minute);
                case 0x04: return (byte)Bcd(clock.Hour);
                case 0x06: return (byte)(clock.DayOfWeek + 1);
                case 0x07: return (byte)Bcd(clock.Day);
                case 0x08: return (byte)Bcd(clock.Month);
                case 0x09: return (byte)Bcd(clock.Year % 100);
                case 0x0A: return 0x26;
                case 0x0B: return 0x02;
                case 0x0D: return 0x80;
                case 0x32: return (byte)Bcd(clock.Year / 100);
                default: return cmos[index];
            }
        }

        #endregion

        #region Screen

        /// <summary>The 80x25 screen.</summary>
        public SetupText Draw()
        {
            var text = new SetupText();
            for (int i = 0; i < characters.Length; i++)
            {
                char c = characters[i] < 0x20 ? LowCharacters[characters[i]] : SetupText.FromBios(((char)characters[i]).ToString())[0];
                text.Put(i / SetupText.Cols, i % SetupText.Cols, c.ToString(), attributes[i]);
            }
            return text;
        }

        private const int FirstColumn = 1, LastColumn = 52, FirstRow = 3, LastRow = 22;  // the lines of a page
        private const byte Highlight = 0x7F;                                             // white on grey

        private string Row(int row, int from, int to)
        {
            var text = new StringBuilder();
            for (int c = from; c <= to; c++) text.Append((char)characters[row * SetupText.Cols + c]);
            return text.ToString();
        }

        /// <summary>The screen row of the selected line, -1 when none is (an open pop-up covers it, or the page has nothing to select).</summary>
        private int SelectedRow()
        {
            for (int row = FirstRow; row <= LastRow; row++)
                for (int c = FirstColumn; c <= LastColumn; c++)
                    if (attributes[row * SetupText.Cols + c] == Highlight && characters[row * SetupText.Cols + c] > 0x20) return row;
            return -1;
        }

        /// <summary>A row shows a line when it starts with its label, after the arrow of a submenu.</summary>
        private bool Shows(int row, AmiSetupLine line)
        {
            string label = line.Text.Trim(), text = Row(row, FirstColumn, LastColumn).Substring(1);
            if (label.Length == 0) return false;
            if (line.Target != null && text[0] == 0x10) text = text.Substring(1);
            text = text.TrimStart();
            if (text.StartsWith(label, StringComparison.Ordinal)) return text.Length == label.Length || text[label.Length] == ' ';
            int value = text.IndexOf('[');                       // a long label is cut at the value
            return value > 20 && label.Length >= value - 1 && label.StartsWith(text.Substring(0, value).TrimEnd(), StringComparison.Ordinal);
        }

        /// <summary>
        /// The page on the screen and its selected line; null when unknown. It is the page most lines fit. Of equal ones (the
        /// IDE drives) it is the page of the last call, or the one its selected line opens.
        /// </summary>
        public AmiSetupPage CurrentPage(out AmiSetupLine line)
        {
            line = null;
            if (Ended || Error != null) return null;
            var rows = Enumerable.Range(FirstRow, LastRow - FirstRow + 1).ToList();
            var fits = Setup.Pages.Select(p => new { Page = p, Fit = rows.Count(r => p.AllLines.Any(l => Shows(r, l))) }).ToList();
            int best = fits.Max(p => p.Fit);
            if (best == 0) return null;
            var pages = fits.Where(p => p.Fit == best).Select(p => p.Page).ToList();
            var page = pages.Contains(lastPage) ? lastPage : lastLine?.Target != null && pages.Contains(lastLine.Target) ? lastLine.Target : pages[0];
            int selected = SelectedRow();
            if (selected >= 0)
            {
                var same = page.Lines.Where(l => Shows(selected, l)).ToList();
                if (same.Count > 0) line = same[Math.Min(rows.Count(r => r < selected && Shows(r, same[0])), same.Count - 1)];
            }
            if (line != null || page != lastPage) { lastPage = page; lastLine = line; }
            return page;
        }

        /// <summary>Goes to a page and line with the keys a user would press, starting setup again first. False when the menus don't lead there.</summary>
        public bool Open(AmiSetupPage page, AmiSetupLine line)
        {
            if (page == null) return false;
            var from = new Dictionary<AmiSetupPage, AmiSetupLine>();   // the submenu line that opens a page
            var owner = new Dictionary<AmiSetupLine, AmiSetupPage>();
            var queue = new Queue<AmiSetupPage>(Setup.Tabs);
            foreach (var tab in Setup.Tabs) from[tab] = null;
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                foreach (var l in p.Lines.Where(l => l.Target != null && !from.ContainsKey(l.Target)))
                {
                    from[l.Target] = l;
                    owner[l] = p;
                    queue.Enqueue(l.Target);
                }
            }
            if (!from.ContainsKey(page)) return false;
            var path = new List<AmiSetupLine>();
            var top = page;
            for (; from[top] != null; top = owner[from[top]]) path.Insert(0, from[top]);

            if (pressed) Start();   // the keys lead there from the first screen
            for (int i = Setup.Tabs.IndexOf(top); i > 0; i--) Press(KeyRight);
            foreach (var link in path)
            {
                if (!Select(link)) return false;
                lastPage = owner[link];
                lastLine = link;
                Press(KeyEnter);
            }
            lastPage = page;
            return line == null || Select(line);
        }

        /// <summary>Selects the line on a screen row, as a click would if setup had a mouse.</summary>
        public void SelectRow(int row)
        {
            int at = SelectedRow();
            if (at < 0 || row < FirstRow || row > LastRow) return;
            ushort key = row < at ? KeyUp : KeyDown;
            for (int i = 0; i < 25 && at >= 0 && at != row; i++)
            {
                Press(key);
                int now = SelectedRow();
                // nothing to select on that row: stop at the next line that has something
                if (now < 0 || (key == KeyDown ? now <= at || now > row : now >= at || now < row)) return;
                at = now;
            }
        }

        private bool Select(AmiSetupLine line)
        {
            for (int i = 0; i < 100 && Error == null && !Ended; i++)
            {
                int row = SelectedRow();
                if (row < 0) return false;
                if (Shows(row, line)) return true;
                Press(KeyDown);
            }
            return false;
        }

        public const ushort KeyUp = 0x4800, KeyDown = 0x5000, KeyLeft = 0x4B00, KeyRight = 0x4D00, KeyEnter = 0x1C0D, KeyEscape = 0x011B;

        internal const string LowCharacters = " \u263A\u263B\u2665\u2666\u2663\u2660\u2022\u25D8\u25CB\u25D9\u2642\u2640\u266A\u266B\u263C\u25BA\u25C4\u2195\u203C\u00B6\u00A7\u25AC\u21A8\u2191\u2193\u2192\u2190\u221F\u2194\u25B2\u25BC";

        #endregion
    }
}
