using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The Extension Lab, in-process: builds a Setup extension (ExtensionBuilder) and runs it in the x86 emulator before the
    /// app accepts it. It runs Award's own special-list scanner and Enter handler with the new launcher, drives the page with
    /// scripted keys and checks every screen against a reference model (Nav) of the Award-style page, then runs Award's
    /// Save &amp; Exit code on the chosen values and boots the register writes (option ROM, early hook, Command Rate hook)
    /// against the saved CMOS. A C# port of Tests/AwardPageLab.py (kept for reference; the app no longer uses Python).
    /// </summary>
    public static partial class ExtensionLab
    {
        public sealed class Result
        {
            public byte[] Image;
            /// <summary>The option ROM replaced an existing ISA ROM.</summary>
            public bool Replaced;
            public string Report;
            public int Host;
        }

        sealed class LabFailure : InvalidOperationException
        {
            public LabFailure(string message) : base(message) { }
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new LabFailure(message);
        }

        static int Word(byte[] data, int pos) => data[pos] | data[pos + 1] << 8;

        static string Text(byte[] data) => new string(data.Select(b => (char)b).ToArray());

        /// <summary>A byte pattern as Python's re saw it: \xHH escapes become the byte (a metacharacter stays one).</summary>
        static Regex Pattern(string python)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < python.Length; i++)
            {
                if (python[i] == '\\' && i + 3 < python.Length && python[i + 1] == 'x')
                {
                    sb.Append((char)Convert.ToInt32(python.Substring(i + 2, 2), 16));
                    i += 3;
                }
                else sb.Append(python[i]);
            }
            return new Regex(sb.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant);
        }

        static int Locate(byte[] data, string python) => Locate(data, Pattern(python));

        static int Locate(byte[] data, Regex pattern)
        {
            var hits = pattern.Matches(Text(data));
            Check(hits.Count == 1, "Missing or ambiguous firmware signature " + pattern);
            return hits[0].Index;
        }

        static Regex Literal(byte[] bytes) => new Regex(Regex.Escape(Text(bytes)), RegexOptions.Singleline | RegexOptions.CultureInvariant);

        static byte[] Slice(byte[] data, int start, int length)
        {
            var r = new byte[Math.Max(0, Math.Min(length, data.Length - start))];
            if (r.Length > 0) Array.Copy(data, start, r, 0, r.Length);
            return r;
        }

        static byte[] RStrip(byte[] data)
        {
            int n = data.Length;
            while (n > 0 && data[n - 1] == 32) n--;
            return Slice(data, 0, n);
        }

        static byte[] Bytes(string s) => s.Select(c => (byte)c).ToArray();

        // ------------------------------------------------------------------ machine

        /// <summary>The emulated PC: callbacks for port I/O and interrupts, and a run loop with address hooks.</summary>
        sealed class Machine : IX86Bus
        {
            public readonly X86Cpu Cpu;
            public Func<ushort, int, uint> In = (p, s) => { throw new LabFailure(string.Format("Unexpected port read {0:X}", p)); };
            public Action<ushort, int, uint> Out = (p, s, v) => { throw new LabFailure(string.Format("Unexpected port write {0:X}", p)); };
            public Action<byte> Interrupt = n => { throw new LabFailure("Unexpected interrupt " + n.ToString("x")); };
            public readonly Dictionary<uint, Action> Hooks = new Dictionary<uint, Action>();

            public Machine(int memory)
            {
                Cpu = new X86Cpu(memory) { Bus = this };
                for (int v = 0; v < 256; v++)
                {
                    Cpu.Mem[v * 4] = (byte)(X86Cpu.StubOffset & 0xFF);
                    Cpu.Mem[v * 4 + 1] = (byte)(X86Cpu.StubOffset >> 8);
                    Cpu.Mem[v * 4 + 2] = (byte)(X86Cpu.StubSegment & 0xFF);
                    Cpu.Mem[v * 4 + 3] = (byte)(X86Cpu.StubSegment >> 8);
                }
            }

            public uint PortIn(ushort port, int size) => In(port, size);
            public void PortOut(ushort port, int size, uint value) => Out(port, size, value);
            public bool HandleInterrupt(X86Cpu cpu, byte vector) { Interrupt(vector); return true; }

            public uint Pc => X86Cpu.Linear(Cpu.S[X86Cpu.CS], Cpu.Ip & 0xFFFF);

            /// <summary>Runs from CS:begin until the linear address until, or count instructions (as unicorn's emu_start).</summary>
            public void Run(uint begin, uint until, long count)
            {
                Cpu.Ip = begin - (uint)Cpu.S[X86Cpu.CS] * 16;
                for (long n = 0; n < count; n++)
                {
                    uint pc = Pc;
                    if (pc == until) return;
                    Action hook;
                    if (Hooks.TryGetValue(pc, out hook))
                    {
                        hook();
                        if (Pc != pc) { n--; continue; }   // the hook moved the CPU (an emulated far call)
                    }
                    if (Cpu.Halted) throw new LabFailure(string.Format("HLT at {0:X4}:{1:X4}", Cpu.S[X86Cpu.CS], Cpu.Ip));
                    Cpu.Step();
                }
            }

            public void Write(uint at, byte[] data) { for (int i = 0; i < data.Length; i++) Cpu.Wr8(at + (uint)i, data[i]); }
            public byte[] Read(uint at, int length) { var r = new byte[length]; for (int i = 0; i < length; i++) r[i] = Cpu.Rd8(at + (uint)i); return r; }
            public void Put(uint at, int value) { Cpu.Wr8(at, (byte)value); Cpu.Wr8(at + 1, (byte)(value >> 8)); }
            public ushort Reg(int index) => (ushort)Cpu.R[index];
            public void SetReg(int index, int value) => Cpu.R[index] = (Cpu.R[index] & 0xFFFF0000) | (ushort)value;
        }

        const int AX = 0, CX = 1, DX = 2, BX = 3, SP = 4, BP = 5, SI = 6, DI = 7;
        const int ES = X86Cpu.ES, CS = X86Cpu.CS, SS = X86Cpu.SS, DS = X86Cpu.DS, FS = X86Cpu.FS;

        // ------------------------------------------------------------------ Award Save & Exit

        /// <summary>Runs the confirmed Save &amp; Exit branch through the board's post-save callbacks. Returns the 256-byte CMOS.</summary>
        static byte[] SaveCmos(byte[] system, byte[] ext, byte[] staged, byte[] flash, UpperCmos.Info upper = null)
        {
            var e = Slice(system, 0, 65536);
            int anchor = Locate(e, @"\x33\xff\xe8..\xbf..\xb5\x10\xb1\x7f\xe8");
            int start = Locate(e, @"\x60\x8a\x66\x32\x68..\xe8..\x88\x66\x32\x80\x7e\x19\x2f");
            Check(0 < anchor - start && anchor - start < 256, "Unexpected Save_All_Cmos layout");
            int table = 65536 + Word(e, anchor + 6);
            Check(flash.Length == 524288 || flash.Length == 262144, "Expected a 256 or 512 KiB flash map");
            var u = new Machine(0x200000);
            u.Cpu.Mem[0x100000] = (byte)'A';   // A20 enabled
            u.Cpu.Flash = (byte[])flash.Clone();
            // Early ASUS, Jetway and MSI Delta-ILSR code switches to protected mode for a moment to reach all memory through DS
            u.Cpu.SegmentLimitSwitch = u.Cpu.DescriptorBases = true;
            // Early EPoX code clears the screen or moves the cursor in between; that changes nothing here
            u.Interrupt = n =>
            {
                int function = u.Reg(AX) >> 8;
                Check(n == 0x10 && function <= 0x0F, string.Format("Unexpected interrupt {0:x} AX={1:x4}", n, u.Reg(AX)));
            };
            u.Write(0xe0000, system);
            u.Write(0x10000, ext);
            var bank = staged.Take(128).Concat(new byte[128]).ToArray();
            if (upper != null && upper.Applied)
                for (int i = upper.First; i < upper.Check; i++) bank[i] = staged[i];
            bank[0x32] = 20;
            // Keep the test stack below 10000h. Some OEM callbacks copy flash to 30000h onward.
            u.Write(0x1000, bank);
            var cmos = new byte[256];
            var index = new int[2];
            var writes = new HashSet<int>();
            u.Out = (port, size, value) =>
            {
                u.Cpu.FlashService(port, value);
                if (port < 0x70 || port > 0x73) return;   // peripheral writes remain isolated in the simulation
                Check(size == 8, string.Format("Unexpected CMOS OUT {0:x}", port));
                int n = (port - 0x70) / 2;
                if ((port & 1) != 0)
                {
                    cmos[index[n]] = (byte)value;
                    writes.Add(index[n]);
                }
                else index[n] = n != 0 ? (int)(value & 255) : (int)(value & 127);
            };
            u.In = (port, size) =>
            {
                if (port == 0xe4) return 1;   // simulated controller ready, output buffer full
                if (port != 0x71 && port != 0x73) return 0;
                Check(size == 8, string.Format("Unexpected CMOS IN {0:x}", port));
                return cmos[index[(port - 0x70) / 2]];
            };
            // ECS has no second system BIOS call after the save: it clears the screen and goes to the shared exit.
            // The second branch handles No. Both it and Escape return without saving.
            int work = Locate(ext, @"\xe8..\x8b\x46\x30\x89\x46\x17\x80\x66\x14\x3d" + @".{18,30}\x75.\x9a..\x00\xe0\x68..\xe8..(?:\x9a..\x00\xe0|\xe8..\xeb.\xc3)");
            int decision = work - 4;
            bool separate = !(ext[decision] == 0x75 && ext[decision + 2] == 0x72);
            if (separate)
            {
                // Some builds share the save body between two menu actions.
                var callers = Pattern(@"\x75.\x72.\xe8..").Matches(Text(ext)).Cast<Match>().Select(m => m.Index)
                    .Where(m => m + 7 + (short)Word(ext, m + 5) == work).ToList();
                Check(callers.Count == 1, "No unique confirmation call to Save & Exit");
                decision = callers[0];
            }
            int gate = work + Locate(Slice(ext, work, 65), @"\x75.\x9a..\x00\xe0\x68..\xe8..(?:\x9a..\x00\xe0|\xe8..\xeb.\xc3)");
            int guard = gate + (short)Word(ext, gate - 2);
            Check(ext[guard] == 0x80 && ext[guard + 1] == 0xbe && ext[guard + 4] == 0xaa && ext[guard + 5] == 0xc3, "Unknown POST Setup guard");
            u.Cpu.Wr8(0x1000 + (uint)Word(ext, guard + 2), 0xaa);
            int finish = gate + 2 + ext[gate + 1];
            if (separate)
            {
                Check(ext[finish] == 0xc3, "Unexpected shared save return");
                finish = decision + 7;
            }
            int visits = 0;
            u.Hooks[0xe0000 + (uint)start] = () => visits++;
            u.Cpu.S[CS] = 0x1000; u.Cpu.S[SS] = 0x100; u.SetReg(SP, 0xeffe); u.SetReg(BP, 0); u.Cpu.S[DS] = 0xf000;
            foreach (uint flags in new uint[] { 0x202, 0x243 })
            {
                u.Cpu.Flags = flags;
                u.SetReg(SP, 0xeffe);
                u.Write(0xfffe, new byte[] { 0xfe, 0xff });
                u.Run(0x10000 + (uint)decision, 0x1fffe, 100);
                Check((u.Cpu.Ip & 0xFFFF) == 0xfffe && writes.Count == 0 && visits == 0, "Cancel reached CMOS");
            }
            u.Cpu.Flags = 0x242;
            u.SetReg(SP, 0xeffe);
            u.Run(0x10000 + (uint)decision, 0x10000 + (uint)finish, 50000000);
            Check(u.Reg(SP) == 0xeffe && u.Cpu.S[CS] == 0x1000 && (u.Cpu.Ip & 0xFFFF) == finish && visits == 1,
                string.Format("Save did not reach Setup cleanup ({0:X4}:{1:X4}, {2} saves)", u.Cpu.S[CS], u.Cpu.Ip & 0xFFFF, visits));
            Check(Enumerable.Range(16, 112).All(writes.Contains), "Incomplete lower CMOS save");
            if (writes.Contains(128))
                Check(Enumerable.Range(128, 56).All(writes.Contains), "Incomplete second CMOS bank save");
            int checks = 0;
            while (system[table] != 0)
            {
                int lo = system[table], hi = system[table + 1], dest = system[table + 2];
                Check(lo <= hi && hi < 128 && dest < 127 && checks < 16, "Unexpected checksum descriptor");
                int sum = 0;
                for (int k = lo; k <= hi; k++) sum += cmos[k];
                Check(sum == (cmos[dest] << 8 | cmos[dest + 1]), "Wrong CMOS checksum");
                table += 3;
                checks++;
            }
            Check(checks > 0, "No verified CMOS checksums");
            if (upper != null && upper.Applied)
            {
                Check(Enumerable.Range(upper.First, upper.Check + 2 - upper.First).All(writes.Contains), "Incomplete upper CMOS bank save");
                int sum = 0;
                for (int k = upper.First; k < upper.Check; k++) sum += cmos[k];
                Check((sum & 0xFFFF) == (cmos[upper.Check] << 8 | cmos[upper.Check + 1]), string.Format("Wrong upper CMOS checksum {0:X4} vs {1:X2}{2:X2} (buffer {3:X2}{4:X2})", sum & 0xFFFF, cmos[upper.Check], cmos[upper.Check + 1], bank[upper.Check], bank[upper.Check + 1]));
                var changed = Enumerable.Range(upper.First, upper.Check - upper.First).Where(k => cmos[k] != staged[k]).ToList();
                if (changed.Count > 0 && upper.CodeUse >= 0) throw new LabFailure(upper.Describe());
                Check(changed.Count == 0, "Upper CMOS bank not saved from Setup's buffer: " + string.Join(" ", changed.Take(8).Select(k => string.Format("{0:X2}h {1:X2} -> {2:X2}", k, staged[k], cmos[k]))));
            }
            return cmos;
        }

        // ------------------------------------------------------------------ the page test

        /// <summary>A descriptor of the page data: CMOS index, mask, +2 flags (bits 0-2 shift), maximum, +4 option texts.</summary>
        struct Row
        {
            public int Index, Mask, Flags, Max, Options;
        }

        /// <summary>Builds the extension of set on host (-1 = choose) and checks it. template: the table option ROM
        /// (Library\ROM\NF2_OROM_v2.0_table.bin); isaTarget 0 = the previous extension ROM's slot or a free one.</summary>
        /// <summary>progress gets a line for the user when a step begins.</summary>
        public static Result Validate(byte[] flash, TweakSet set, int host, byte[] template, ushort isaTarget, Action<string> progress = null)
        {
            if (set == null || template == null) throw new ArgumentNullException();
            var lab = new PageTest(flash, set, host, template, isaTarget) { Progress = progress ?? (text => { }) };
            return lab.Run();
        }

        sealed partial class PageTest
        {
            public Action<string> Progress;
            readonly byte[] flash, template;
            readonly TweakSet set;
            readonly ushort isaTarget;
            int host;
            string messages;
            int launcher, callback, offset;
            byte[] system, ext, language, pagemod, lang;
            bool tabbed;
            int address, valueRole;
            byte[] palette;
            int baseAt;
            List<int> descriptors;
            List<Row> rows;
            List<Row> fields;
            Dictionary<int, List<int>> children;
            Dictionary<int, Tuple<int, int, int>> depends;
            int? target;

            // The script chooses Home, Down in the visible list, which may omit
            // option 1 or contain just one value. Numeric controls enter 1.
            int TestValue(int i)
            {
                var row = rows[i];
                if ((row.Flags & 0x20) == 0) return Math.Min(1, (int)row.Max);
                int p = row.Options + 30 * (row.Max + 2);
                return lang[p + Math.Min(2, (int)lang[p])];
            }

            Machine u;
            uint registerSample;
            int mode = 0x5003;
            List<int> keys = new List<int>();
            List<int> calls = new List<int>();
            List<int> pushed = new List<int>();
            List<int> loads = new List<int>();
            List<uint> reads = new List<uint>();
            uint savedSelector = 0x80000780, selector;
            Nav nav;
            int scratch, key, table, enter, scanner, marker;
            bool statusCheck;
            byte[] candidate;
            bool replacesIsa;
            HashSet<int> skipped = new HashSet<int>();

            public PageTest(byte[] flash, TweakSet set, int host, byte[] template, ushort isaTarget)
            {
                this.flash = flash; this.set = set; this.host = host; this.template = template; this.isaTarget = isaTarget;
            }

            public Result Run()
            {
                Progress("Step 1 of 4: building the extension...");
                var built = ExtensionBuilder.Build(flash, set, null, host);
                Progress("Step 2 of 4: testing the page in the BIOS's own Setup...");
                messages = string.Join("\n", built.Messages).Trim();
                address = built.PaletteAt;
                valueRole = built.ValueRole;
                palette = built.Palette;
                launcher = built.Launcher; callback = built.Callback; offset = built.Data; host = built.Host;
                system = built.System; ext = built.Ext; language = built.Language; pagemod = built.PageModule;
                // On an edit the profile hook is already installed. Use the same
                // pre-hook Setup baseline as a first install. Award's flash updater
                // switches CPU modes and is outside the real-mode CMOS test.
                if (RomsipProfiles.Detect(system,flash).State==RomsipProfiles.HookState.Applied)
                {
                    system=(byte[])system.Clone();
                    RomsipProfiles.Remove(system,(byte[])flash.Clone());
                }
                // The page data: NF2PAGE.BIN (loaded into 2000:0 in place of _EN_CODE.BIN while the page is open), or the
                // tail of _EN_CODE.BIN for older layouts.
                lang = pagemod.Length > 0 ? pagemod : language;
                Check(system.Length == 131072 && ext.Length <= 65536 && lang.Length >= offset + 4000, "Unexpected module layout");
                Locate(system, @"\xb9(?:\x80\x00|\x00\x01)\xbe\x00\x00\x8b\xc6\xbf..(?:\x3c\x80\x72\x03\xbf..)?\x0c\x80\x57\xe8..\x88\x02\x46\xe2");
                baseAt = offset + 4000;
                tabbed = built.Tabbed;
                Check(((Word(lang, baseAt + 4) & 4) != 0) == tabbed, "Extension layout detection disagrees with renderer");
                descriptors = Enumerable.Range(0, Word(lang, baseAt)).Select(i => baseAt + 6 + 16 * i).ToList();
                rows = descriptors.Select(p => new Row { Index = lang[p], Mask = lang[p + 1], Flags = lang[p + 2], Max = lang[p + 3], Options = Word(lang, p + 4) }).ToList();
                fields = rows.Where(r => r.Mask != 0).ToList();
                children = new Dictionary<int, List<int>>();
                for (int i = 0; i < descriptors.Count; i++)
                {
                    int parent = Word(lang, descriptors[i] + 10);
                    if (!children.ContainsKey(parent)) children[parent] = new List<int>();
                    children[parent].Add(i);
                }
                // Settings that depend on a parent (descriptor +12 = parent descriptor, +14 kind, +15 value)
                depends = new Dictionary<int, Tuple<int, int, int>>();
                for (int i = 0; i < descriptors.Count; i++)
                {
                    int p = descriptors[i];
                    if (rows[i].Mask != 0 && Word(lang, p + 12) != 0) depends[i] = Tuple.Create(Word(lang, p + 12), (int)lang[p + 14], (int)lang[p + 15]);
                }
                target = null;
                for (int i = 0; i < rows.Count; i++)
                    if (rows[i].Mask != 0 && rows[i].Max > 0 && (rows[i].Flags & 0x18) == 0 && TestValue(i) != 0 && !depends.ContainsKey(i) && (target == null || rows[i].Max > rows[target.Value].Max)) target = i;
                if (address >= 0)
                    Check(palette.SequenceEqual(Slice(system, 65536 + address, 8)), "Palette changed during build");
                Locate(ext, @"\xbf\xa8\x80\xbe\x00\x20");
                scanner = Locate(ext, @"\x8c\xc8\xe8..\x2e\xa1..\xe8..\x2e\xa1..\xe8..\xc7\x07\xff\xff\xc3");
                marker = Locate(ext, Literal(Bytes("$SpeCR\xff\xff")));
                int descriptor = Locate(ext, Literal(new[] { (byte)marker, (byte)(marker >> 8), (byte)4, (byte)0 }));
                table = Word(ext, descriptor - 2);
                enter = Locate(ext, @"\x81\xbe..\x0d\x1c\x74\x02\xf8\xc3\xe8..\x74.");
                key = Word(ext, enter + 2);
                int jump = enter + 15 + ext[enter + 14];
                Check(ext[jump] == 0x60 && ext[jump + 1] == 0xba && Word(ext, jump + 2) == table, "Enter table mismatch");
                statusCheck = ext[jump + 4] == 0x60 && ext[jump + 5] == 0xb9 && ext[jump + 6] == 1 && ext[jump + 7] == 0;
                int dispatch = jump + (statusCheck ? 17 : 4);
                Check(ext[dispatch] == 0xe8 && ext[dispatch + 3] == 0x9f && ext[dispatch + 4] == 0x80 && ext[dispatch + 5] == 0xf9 && ext[dispatch + 6] == 1,
                    "Unsupported intermediate Enter handler");
                int lookup = Locate(ext, @"\x1e\xff\xb6..\x1f\x8b\xf2\x83\x3c\xff\xb1\x00\xf8");
                scratch = Word(ext, lookup + 3);

                u = new Machine(0x110000);
                u.Write(0xe0000, system);
                u.Write(0x10000, ext);
                u.Write(0x20000, language);
                if (pagemod.Length > 0) HookModuleLoader();
                HookFlashRead();
                // Emulate PCI configuration mechanism 1 in memory. Never forward port I/O.
                selector = savedSelector;
                u.Out = (port, size, value) =>
                {
                    Check(port == 0xcf8 && size == 32, "Unexpected extension port write");
                    selector = value;
                };
                u.In = (port, size) =>
                {
                    Check((port == 0xcf8 || port == 0xcfc) && size == 32, "Unexpected extension port read");
                    if (port == 0xcf8) return selector;
                    reads.Add(selector);
                    return registerSample;
                };
                var parentScreen = Enumerable.Range(0, 4000).Select(n => (byte)((n * 17 + 3) & 255)).ToArray();
                u.Write(0xb8000, parentScreen);

                // REPE CMPSB can skip literal matches. Compare actual firmware scans.
                u.Cpu.Wr8(0xf0000 + (uint)callback - 12, 0);
                var baseline = Scan();
                u.Cpu.Wr8(0xf0000 + (uint)callback - 12, (byte)'$');
                var pairs = Scan();
                Check(pairs.Where(x => x.Item1 == launcher).Select(x => x.Item2).SequenceEqual(new[] { callback }), "Launcher not registered");
                Check(baseline.SequenceEqual(pairs.Where(x => x.Item1 != launcher)), "Other actions changed");

                u.Interrupt = Interrupt;
                u.Put(0x50000 + (uint)scratch, 0x4000);
                if (statusCheck)
                {
                    // Model the active item in the Setup status cache.
                    int cache = Locate(ext, @"\x1e\x52\xff\xb6..\x1f\xb2\x01\xbf..\x57\x83\x3d\x00");
                    Check(Word(ext, cache + 4) == scratch, "Unexpected status cache segment");
                    u.Put(0x40000 + (uint)Word(ext, cache + 10), launcher);
                }
                // Setup's CMOS buffer at SS:BP (5000:0): lower bank, plus the upper bank's data range when the tool enabled it.
                upper = UpperCmos.Detect(system);
                var staged = new byte[256];
                for (int i = 0; i < 256; i++) staged[i] = (byte)(i < 128 || upper.Contains(i) ? 0xa5 : 0);
                if (upper.Applied)
                    Check(!upper.Contains(key) && !upper.Contains(key + 1) && !upper.Contains(scratch) && !upper.Contains(scratch + 1),
                        "Setup variables overlap the upper CMOS bank");
                foreach (var f in fields)
                    Check(f.Index < 128 || upper.Contains(f.Index), string.Format("Extension field {0:X2}h outside the CMOS banks", f.Index));
                foreach (var f in fields) staged[f.Index] &= (byte)~f.Mask;
                u.Write(0x50000, staged);

                var log = new List<string>();
                var attempts = new[] {
                    Tuple.Create(0x011b, 0x5083, new int[0]), Tuple.Create(0x1c0d, 0x5087, new[] { 16 }),
                    Tuple.Create(0x1c0d, 0x5003, new[] { 16, 22, 22 }), Tuple.Create(0x1c0d, 0x5003, new[] { 16, 22, 22 }),
                    Tuple.Create(0x1c0d, 0x5083, new[] { 16, 22, 22 }), Tuple.Create(0x1c0d, 0x5003, new[] { 16, 22, 22 }) };
                // Cover zero, a four-digit refresh interval, both boolean states, and a value outside typical lookup tables.
                // As host bridge F0h they also select each of the four ROMSIP slots, in different multiplier rows.
                var samples = new uint[] { 0, 0, 0x00020c30, 0x30001265, 0xa57b39ce, 0x51111119 };
                for (int attempt = 0; attempt < attempts.Length; attempt++)
                {
                    int k = attempts[attempt].Item1;
                    mode = attempts[attempt].Item2;
                    var expected = attempts[attempt].Item3.ToList();
                    calls.Clear(); pushed.Clear(); loads.Clear();
                    if (attempt == 5)
                    {
                        // a setup with the highlight bar: the host page's selected line has a bar, so this page draws one too
                        for (int c = 1; c <= 51; c++) parentScreen[21 * 160 + 2 * c + 1] = palette[2];
                        u.Write(0xb8000, parentScreen);
                    }
                    registerSample = samples[attempt];
                    keys = new List<int> { 0x4800, 0x011b };
                    if (attempt >= 2)
                    {
                        skipped.Clear();
                        keys = Script(attempt);
                        expected = new[] { 16 }.Concat(Enumerable.Repeat(22, keys.Count + (attempt == 4 ? 1 : 0))).ToList();
                        nav = new Nav(this, CmosNow(), u.Read(0xb8000, 4000));
                    }
                    u.Put(0x50000 + (uint)key, k);
                    u.SetReg(BP, 0); u.SetReg(BX, launcher); u.Cpu.S[DS] = 0xf000; u.Cpu.S[ES] = 0x4000; u.Cpu.Flags = 0x202;
                    u.Cpu.S[FS] = 0x3100;
                    // Exercise a colour edit after assembly, only in the emulator's RAM.
                    byte[] originalPalette = null;
                    if (address >= 0 && attempt == 4)
                    {
                        originalPalette = palette;
                        palette = new byte[] { 0x78, 0x69, 0x5a, 0x4b, 0x3c, 0x2d, 0x1e, 0x0f };
                        u.Write(0xf0000 + (uint)address, palette);
                    }
                    Call(enter);
                    if (originalPalette != null)
                    {
                        palette = originalPalette;
                        u.Write(0xf0000 + (uint)address, palette);
                    }
                    Check(u.Cpu.S[FS] == 0x3100, "FS not restored");
                    if (attempt >= 2)
                    {
                        Check(nav.Done && keys.Count == 0, "Page did not close on the last key");
                        Check(pushed.SequenceEqual(attempt == 4 ? new[] { 0x4400 } : new int[0]), "Wrong key handed to Award");
                        nav.Commit(staged);
                        if (attempt == 2)
                        {
                            Check(Enumerable.Range(0, rows.Count).All(i => rows[i].Mask == 0 || nav.Values[i] == 0), "Attempt 2 changed a value");
                            Progress("Step 3 of 4: testing the CMOS save, register writes and boot hooks...");
                            ValidateBoot(staged);
                            Progress("Step 4 of 4: testing with every setting changed...");
                        }
                        if (attempt == 3 && target != null) Check(nav.Values[target.Value] == TestValue(target.Value), "Target not set");
                        if (attempt == 4 && target != null) Check(nav.Values[target.Value] == TestValue(target.Value), "F5 did not restore the previous value");
                        if (attempt == 5)
                        {
                            // a greyed setting keeps its value: its parent did not allow the edit
                            var unset = Enumerable.Range(0, rows.Count).Where(i => rows[i].Mask != 0 && rows[i].Max > 0 && nav.Values[i] != TestValue(i) && !nav.Blocked.Contains(i) && !skipped.Contains(i))
                                .Select(i => Encoding.GetEncoding(28591).GetString(RStrip(nav.Label(i)))).ToList();
                            Check(unset.Count == 0, "Not every setting set: " + string.Join(", ", unset));
                        }
                        Check(nav.Blocked.Count == 0, "An edit key reached a greyed setting");
                        Check(u.Read(0x50000, 256).SequenceEqual(staged), "Unexpected staged CMOS change");
                    }
                    // A queued key is lost if Enter returns carry set: Award redraws
                    // the page and clears its keyboard buffer before reading the key.
                    bool redraw = attempt >= 2 && pushed.Count == 0;
                    Check(calls.SequenceEqual(expected) && ((u.Cpu.Flags & 1) != 0) == redraw, $"Wrong key handling (case {attempt})");
                    Check(u.Reg(BX) == launcher && u.Reg(BP) == 0 && u.Cpu.S[DS] == 0xf000 && u.Cpu.S[ES] == 0x4000, "Register leak");
                    if (pagemod.Length > 0)
                        Check(loads.SequenceEqual(attempt >= 2 ? new[] { pageDi, langDi } : new int[0]),
                            "Page module not loaded, or _EN_CODE.BIN not reloaded (" + string.Join(",", loads.Select(x => x.ToString("X4"))) + ")");
                    Check(u.Read(0xb8000, 4000).SequenceEqual(parentScreen) && u.Read(0x20000, language.Length).SequenceEqual(language),
                        "Display or language data not restored");
                }
                string report = ValidateBoot(staged);
                return new Result
                {
                    Image = candidate, Replaced = replacesIsa, Host = host,
                    Report = string.Join("\n", new[] { messages, report }.Where(s => !string.IsNullOrEmpty(s)))
                };
            }

            int langDi, pageDi, loader;
            UpperCmos.Info upper;

            /// <summary>Award's E000 module loader: decompresses the module whose pool slot DI names into segment SI.</summary>
            void HookModuleLoader()
            {
                var found = Pattern(@"\xbf(..)\xbe\x00\x20\x0e\x68..\x68(..)\xea(..)\x00\xf0").Match(Text(ext));
                Check(found.Success, "Module loader not found");
                Func<int, int> group = g => found.Groups[g].Value[0] | found.Groups[g].Value[1] << 8;
                langDi = group(1); loader = group(2);
                int thunk = group(3);
                pageDi = 0x8000 | ((0xB6 + 1) * 4);
                u.Hooks[0xf0000 + (uint)thunk] = () =>
                {
                    uint sp = u.Reg(SP);
                    uint at = X86Cpu.Linear(u.Cpu.S[SS], sp);
                    int called = u.Cpu.Rd8(at) | u.Cpu.Rd8(at + 1) << 8;
                    int ret = u.Cpu.Rd8(at + 2) | u.Cpu.Rd8(at + 3) << 8;
                    int seg = u.Cpu.Rd8(at + 4) | u.Cpu.Rd8(at + 5) << 8;
                    Check(called == loader && u.Reg(SI) == 0x2000, "Unexpected module loader call");
                    int di = u.Reg(DI);
                    Check(di == langDi || di == pageDi, string.Format("Unexpected module {0:X4}", di));
                    u.Write(0x20000, di == pageDi ? pagemod : language);
                    loads.Add(di);
                    u.SetReg(SP, (int)sp + 6);
                    u.Cpu.S[CS] = (ushort)seg;
                    u.Cpu.Ip = (uint)ret;
                    u.Cpu.Flags &= ~1u;
                };
            }

            // The BIOS's flash read routine switches CPU modes, which the emulator doesn't: ESI = 16-byte aligned offset with
            // the 64 KB bank in bits 0-3, ES:DI, ECX bytes (EPoX: see FlashReader). The real call gate around it does run.
            void HookFlashRead()
            {
                var read = FlashReader.Detect(system, flash);
                if (read == null) return;
                u.Hooks[0xf0000 + (uint)read.Address] = () =>
                {
                    uint esi = u.Cpu.R[SI], count = u.Cpu.R[CX];
                    Check((u.Cpu.Flags & X86Cpu.IF) == 0 && count == (read.Dwords ? 4 : 16) && esi >> 16 == 0xFFFF && (esi & 15) == (read.Banked ? 7 : 0), "Unexpected flash read");
                    u.Write(X86Cpu.Linear(u.Cpu.S[ES], u.Reg(DI)), Slice(flash, flash.Length - 0x10000 + (int)(esi & 0xFFF0), 16));
                    u.Cpu.Ip = u.Cpu.Pop(16);
                };
            }

            /// <summary>The dword the page must show for a ROMSIP field: the table and row that F0h (the sample) selects.</summary>
            long LoadedRomsip(uint address, uint strap)
            {
                int top = flash.Length - 0x10000;
                int pointer = top + ((strap & 8) != 0 ? ((strap & 1) != 0 ? 0xFFEC : 0xFFE8) : (strap & 1) != 0 ? 0xFFE4 : 0xFFE0);
                int at = top + (Word(flash, pointer) & 0xFFF0) + (int)(address & 0xFF) + ((address & 0x100) != 0 ? (int)(strap >> 28) * 8 : 0);
                return BitConverter.ToUInt32(flash, at);
            }

            void Call(int pc)
            {
                u.Cpu.S[CS] = 0x1000;
                u.Cpu.S[SS] = 0x5000;
                u.SetReg(SP, 0xeffe);
                u.Put(0x5effe, 0xfffe);
                u.Run(0x10000 + (uint)pc, 0x1fffe, 30000000);
                Check(u.Cpu.S[CS] == 0x1000 && (u.Cpu.Ip & 0xFFFF) == 0xfffe && u.Reg(SP) == 0xf000, "Bad return or stack");
            }

            List<Tuple<int, int>> Scan()
            {
                u.Cpu.S[DS] = 0x4000; u.SetReg(BX, table); u.SetReg(SI, marker); u.SetReg(CX, 6); u.SetReg(BP, 4);
                Call(scanner);
                int size = u.Reg(BX) - table;
                Check(0 < size && size <= 508 && size % 4 == 0, "Invalid runtime list size");
                var data = u.Read(0x40000 + (uint)table, size);
                return Enumerable.Range(0, size / 4).Select(i => Tuple.Create(Word(data, 4 * i), Word(data, 4 * i + 2))).ToList();
            }

            byte[] CmosNow() => u.Read(0x50000, 256);

            void Interrupt(byte number)
            {
                calls.Add(number);
                int ah = u.Reg(AX) >> 8;
                if (number == 0x10 && ah == 15)
                {
                    u.SetReg(AX, mode);
                    u.SetReg(BX, 0);
                }
                else if (number == 0x16 && ah == 5) pushed.Add(u.Reg(CX));
                else if (number == 0x16 && ah == 0)
                {
                    List<uint> expectedReads;
                    var expectedScreen = nav.Screen(out expectedReads);
                    var video = u.Read(0xb8000, 4000);
                    if (!video.SequenceEqual(expectedScreen))
                    {
                        int cell = 0;
                        while (video[2 * cell] == expectedScreen[2 * cell] && video[2 * cell + 1] == expectedScreen[2 * cell + 1]) cell++;
                        int r = cell / 80, c = cell % 80;
                        Func<byte[], string> line = s => new string(Enumerable.Range(0, 80).Select(x => (char)s[r * 160 + 2 * x]).ToArray());
                        throw new LabFailure(string.Format("Screen differs at row {0} column {1} (char {2:X2}/{3:X2}, colour {4:X2}/{5:X2}):\n{6}\n{7}",
                            r, c, video[2 * cell], expectedScreen[2 * cell], video[2 * cell + 1], expectedScreen[2 * cell + 1], line(video), line(expectedScreen)));
                    }
                    Check(reads.SequenceEqual(expectedReads), "Unexpected PCI reads");
                    reads.Clear();
                    Check(selector == savedSelector, "PCI address selector was not restored");
                    Check(keys.Count > 0, "Unexpected key read");
                    int code = keys[0];
                    keys.RemoveAt(0);
                    nav.Key(code);
                    u.SetReg(AX, code);
                }
                else throw new LabFailure("Unexpected interrupt " + number.ToString("x"));
            }

            /// <summary>Saves values with Award's own code, checks the extension's fields survive unchanged and without
            /// side effects, then installs the register writes and checks them with the saved CMOS.</summary>
            string ValidateBoot(byte[] values)
            {
                var persisted = SaveCmos(system, ext, values, flash, upper);
                foreach (var f in fields)
                    Check(((persisted[f.Index] ^ values[f.Index]) & f.Mask) == 0, string.Format("Save changed extension field {0:X2}h/{1:X2}h", f.Index, f.Mask));
                // Firmware can set unrelated bits (e.g. 41h bit 0). Compare with its own save of the same buffer with the
                // extension controls set to Auto.
                var baseline = (byte[])values.Clone();
                foreach (var f in fields) baseline[f.Index] &= (byte)~f.Mask;
                if (!baseline.SequenceEqual(values))
                {
                    var reference = SaveCmos(system, ext, baseline, flash, upper);
                    for (int index = 128; index < 256; index++)
                        if (!upper.Contains(index) && !(upper.Applied && (index == upper.Check || index == upper.Check + 1)))
                            Check(persisted[index] == reference[index], string.Format("Extension affected upper CMOS {0:X2}h", index));
                    for (int index = 64; index < 256; index++)
                        if (index < 122 || upper.Contains(index))
                            Check((persisted[index] ^ reference[index]) == (values[index] ^ baseline[index]), string.Format("Unexpected side effect at CMOS {0:X2}h", index));
                }
                var boot = ExtensionBuilder.Boot(flash, set, host, persisted, template, isaTarget);
                Check(boot.Image.Length == flash.Length, "Incomplete boot validation result");
                // All cases must produce identical bytes. Check the real profile
                // code once, including hooks reused unchanged on an edit.
                if (candidate == null)
                {
                    var saved = AwardBios.Load(boot.Image);
                    if (saved.RomsipProfilesInfo.State == RomsipProfiles.HookState.Applied &&
                        !saved.RomsipProfilesInfo.Legacy)
                    {
                        var error = RomsipProfiles.Verify(saved.SystemModule.GetData(), ext, boot.Image, null);
                        if (error != null) throw new LabFailure("ROMSIP profile validation failed. " + error);
                    }
                }
                byte[] hashes;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    hashes = new[] { ExtensionBuilder.SetupBytes(system, 0x5000), ext, language }.SelectMany(sha.ComputeHash).ToArray();
                Check(boot.Hashes.SequenceEqual(hashes), "Setup modules changed during boot validation");
                Check(candidate == null || candidate.SequenceEqual(boot.Image), "Firmware changed between test cases");
                Check(SaveCmos(system, ext, values, boot.Image, upper).SequenceEqual(persisted), "Final flash image changed CMOS save behavior");
                candidate = boot.Image;
                replacesIsa = boot.Replaced;
                return "CMOS save and checksums passed. " + boot.Report.Trim();
            }
        }
    }
}
