using System;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The POST side of the multiplier patch with a Setup item (MultiplierSmi, MultiplierItem). Award's POST runs a table of 150 tasks
    /// (LateHook describes the dispatcher). Two of them are empty (clc; ret) on every nForce2 board that has this table, and now
    /// point to a 12-byte stub that sends SMI command B1h:
    ///   2Eh: after the BIOS measured the CPU clock and took the FSB from it (29h). It divides by the startup multiplier, so an
    ///        earlier switch would give a wrong FSB. The SMM code is in place since task 1Dh. Older versions used 2Ah, but the AN7
    ///        can restart the board in task 2Dh, and the attempt then looked like one that hung.
    ///   The last empty one before the first task that can open Setup: the switch counts as survived. Setup opens in 6Bh on most boards, so
    ///        that is 6Ah, and in 75h on the AN7, EPoX 8RDA6+ and MSI Delta2, there it is 74h. A restart from Setup must not count as a hang.
    ///        Up to version 1.0.5 it was 5Eh (5Fh on Gigabyte), right after the memory test, and a start that hung later was not caught.
    ///        On no known image a task in between restarts the board or writes the mark's CMOS byte.
    /// The Gigabyte 7N400 Pro2 has the same tasks in two tables, 1 to 127 and 130 to 150, each with its own call of the dispatcher.
    /// The handler marks a running attempt in a CMOS bit. The BIOS copied CMOS to ss:[bp+index] in task 02h and
    /// writes that copy back later, so the stub also clears the bit there.
    /// The stub takes the last 16 bytes of the E000 half, which all other patches leave alone. PaddingEnd keeps them out of their
    /// search for free room.
    /// Version 1.0.5 and older end the stub with clc / ret. They only look for 5Eh and 5Fh when they take it out, which would leave the later task without
    /// its code. The new stub ends with ret alone (AND clears the carry as well), so they don't take it for theirs and leave it in place.
    /// </summary>
    public static class MultiplierPost
    {
        private const int Stub = 0xFFF0, StubLength = 13;     // the old one; the new one is a byte shorter
        private const int SwitchTask = 0x2E, OldSwitchTask = 0x2A, TaskCount = 150;
        private const int FirstSurvived = 0x5E, LastSurvived = 0x7E;
        private static readonly int[] OldSurvivedTasks = { 0x5E, 0x5F }, SurvivedTasks = Enumerable.Range(FirstSurvived, LastSurvived - FirstSurvived + 1).ToArray();
        // push ds / mov ax,40h / mov ds,ax / test byte [B6h],2 / pop ds: the routine that opens Setup if DEL was pressed
        private static readonly byte[] OpenSetup = { 0x1E, 0xB8, 0x40, 0x00, 0x8E, 0xD8, 0xF6, 0x06, 0xB6, 0x00, 0x02, 0x1F };
        private const int SplitAt = 127, SplitResume = 130;

        /// <summary>End of the FFh padding of the E000 half: below the stub if there is one.</summary>
        internal static int PaddingEnd(byte[] sys)
        {
            return HasStub(sys) ? Stub : 0x10000;
        }

        /// <summary>The CMOS bit the installed stub clears, false without a stub. No other setting may use it.</summary>
        internal static bool Mark(byte[] sys, out int index, out int bit)
        {
            bool there = HasStub(sys);
            index = there ? sys[Stub + 8] : 0;
            bit = there ? ~sys[Stub + 10] & 0xFF : 0;
            return there;
        }

        private static byte[] Build(int port, int index, int bit, bool old = false)
        {
            var stub = new byte[]
            {
                0xBA, (byte)port, (byte)(port >> 8),                                    // mov dx,port
                0xB0, MultiplierSmi.PostCommand, 0xEE,                                  // mov al,B1h / out dx,al
                0x80, 0xA6, (byte)index, 0, (byte)~bit,          // and byte [bp+index],not bit
                0xC3, 0xFF                                                              // ret
            };
            if (old) { stub[11] = 0xF8; stub[12] = 0xC3; }                              // clc / ret
            return stub;
        }

        private static bool HasStub(byte[] sys)
        {
            return sys != null && sys.Length >= 0x10000 && sys[Stub] == 0xBA && sys[Stub + 3] == 0xB0 && sys[Stub + 4] == MultiplierSmi.PostCommand &&
                   sys[Stub + 5] == 0xEE && sys[Stub + 6] == 0x80 && sys[Stub + 7] == 0xA6 && (sys[Stub + 11] == 0xC3 || sys[Stub + 11] == 0xF8 && sys[Stub + 12] == 0xC3);
        }

        /// <summary>Null if POST can be hooked (or already is), otherwise the reason why not.</summary>
        public static string Check(byte[] sys)
        {
            int table;
            string reason = FindTable(sys, out table);
            if (reason != null || HasStub(sys)) return reason;
            if (!Empty(sys, Slot(table, SwitchTask)) || SurvivedSlot(sys, table) < 0) return "the POST tasks it needs are in use.";
            for (int i = Stub; i < 0x10000; i++)
                if (sys[i] != 0xFF) return "the end of the E000 half of the system BIOS is in use.";
            return null;
        }

        /// <summary>The stub for this mark is there and both tasks point to it.</summary>
        public static bool IsInstalled(byte[] sys, int port, int index, int bit)
        {
            int table;
            return HasStub(sys) && FindTable(sys, out table) == null &&
                   Word(sys, Slot(table, SwitchTask)) == Stub && SurvivedTasks.Any(t => Word(sys, Slot(table, t)) == Stub) &&
                   (sys.Skip(Stub).Take(StubLength).SequenceEqual(Build(port, index, bit)) || sys.Skip(Stub).Take(StubLength).SequenceEqual(Build(port, index, bit, true)));
        }

        /// <summary>The switch already counts as survived after the memory test (version 1.0.5 or older), although this BIOS has an empty task closer to Setup.</summary>
        public static bool EndsEarly(byte[] sys)
        {
            int table;
            if (!HasStub(sys) || FindTable(sys, out table) != null) return false;
            int slot = SurvivedSlot(sys, table);
            return slot >= 0 && Word(sys, slot) != Stub;
        }

        /// <summary>Installs the stub in place and returns the two tasks it replaces, which Remove needs.</summary>
        public static int[] Install(byte[] sys, int port, int index, int bit)
        {
            string reason = Check(sys);
            if (reason != null) throw new InvalidOperationException("The multiplier can't be set during startup on this BIOS: " + reason);
            if (HasStub(sys)) throw new InvalidOperationException("The startup hook of the multiplier patch is already installed.");
            int table;
            FindTable(sys, out table);
            int survived = SurvivedSlot(sys, table);
            var tasks = new[] { Word(sys, Slot(table, SwitchTask)), Word(sys, survived) };
            Build(port, index, bit).CopyTo(sys, Stub);
            SetWord(sys, Slot(table, SwitchTask), Stub);
            SetWord(sys, survived, Stub);
            SetLine(sys, true);
            return tasks;
        }

        /// <summary>Puts the two tasks back and clears the stub, in place. Does nothing without a stub.</summary>
        public static void Remove(byte[] sys, int[] tasks)
        {
            int table;
            if (!HasStub(sys)) return;
            string reason = FindTable(sys, out table);
            if (reason != null) throw new InvalidOperationException("The startup hook can't be removed: " + reason);
            foreach (int task in tasks)
                if (task < 0x1000 || !IsReturn(sys, task)) throw new InvalidOperationException("The startup hook can't be removed: the original POST tasks are not known.");
            foreach (int task in new[] { SwitchTask, OldSwitchTask })
                if (Word(sys, Slot(table, task)) == Stub) SetWord(sys, Slot(table, task), tasks[0]);
            foreach (int task in SurvivedTasks)
                if (Word(sys, Slot(table, task)) == Stub) SetWord(sys, Slot(table, task), tasks[1]);
            for (int i = Stub; i < Stub + StubLength; i++) sys[i] = 0xFF;
            SetLine(sys, false);
        }

        // Abit and EPoX show the CPU clock as "2000MHz (200x11.0)". The multiplier comes from the startup FID, so after a switch only the
        // MHz are right. The code after "mov ax,FSB":
        //   cmp bx,99 (EPoX: bl) / ja +7 / callf two digits / jmp / LINE: call three digits (a far jump with pushed return addresses) /
        //   mov al,'x' / call print / call startup multiplier / mov al,cs:[si] / then the multiplier x 2 in AL is printed
        // becomes, in the same space:
        //   push ax / LINE / mov al,'x' / call print / pop cx / mov ax,[bp+MHz] / jcxz done / shl ax,2 / cwd / div cx / inc ax / shr ax,1 / done: nop
        // which is MHz x 2 / FSB, rounded. An FSB below 100 is then printed by the routine for three digits too.
        private static readonly byte[] LineCompare = { 0x63, 0x77, 0x07, 0x9A };
        private static readonly byte[] LineMath = { 0xE3, 0x09, 0xC1, 0xE0, 0x02, 0x99, 0xF7, 0xF1, 0x40, 0xD1, 0xE8, 0x90 };
        private static readonly byte[] LineLoad = { 0x2E, 0x8A, 0x04 };
        private static readonly byte[] LineRest = { 0x50, 0xD0, 0xE8, 0x3C, 0x0A, 0x72, 0x07, 0x9A };
        // mov ecx,C0010015h / rdmsr / shr eax,12 / shr al,7 / ror ax,1 / shr ax,11 / mov si,ax / call
        private static readonly byte[] StartupMultiplier =
        {
            0x66, 0xB9, 0x15, 0x00, 0x01, 0xC0, 0x0F, 0x32, 0x66, 0xC1, 0xE8, 0x0C, 0xC0, 0xE8, 0x07, 0xD1, 0xC8, 0xC1, 0xE8, 0x0B, 0x8B, 0xF0, 0xE8
        };

        /// <summary>The BIOS has the frequency line above and still shows the startup multiplier in it.</summary>
        public static bool LineShowsStartup(byte[] sys)
        {
            return sys != null && SetLine((byte[])sys.Clone(), true);
        }

        /// <summary>Makes the frequency line follow the switch, or puts the stock code back, in place. False if there was nothing to change.</summary>
        private static bool SetLine(byte[] sys, bool on)
        {
            int startup = Single(sys, StartupMultiplier), clock = ClockAt(sys);
            if (startup < 0 || clock == 0) return false;
            int found = -1, thunk = 0;
            for (int i = 0x100; i < 0xFF00; i++)
                foreach (int length in new[] { 15, 17 })
                    if (IsLine(sys, i, length, on, startup, clock))
                    {
                        if (found >= 0) return false;
                        found = i;
                        thunk = length;
                    }
            if (found < 0) return false;

            int from = found + (on ? 12 : 1), to = found + (on ? 1 : 12);
            byte[] line = sys.Skip(from).Take(thunk).ToArray();
            int print = from + thunk + 5 + Word(sys, from + thunk + 3);
            SetWord(line, thunk - 13, to + thunk);                      // its return address
            int rest = found + 23 + thunk;
            byte[] digits = sys.Skip(rest + 7).Take(5).ToArray();       // the call for two digits is there a second time
            if (on)
            {
                sys[found] = 0x50;
            }
            else
            {
                bool word = sys[found - 2] == 0x8B;                     // mov ax,bx or movzx ax,bl
                new byte[] { (byte)(word ? 0x83 : 0x80), 0xFB, 0x63, 0x77, 0x07 }.CopyTo(sys, found);
                digits.CopyTo(sys, found + 5);
                sys[found + 10] = 0xEB;
                sys[found + 11] = (byte)thunk;
            }
            line.CopyTo(sys, to);
            int p = to + thunk;
            sys[p] = 0xB0;
            sys[p + 1] = (byte)'x';
            sys[p + 2] = 0xE8;
            SetWord(sys, p + 3, print - (p + 5));
            p += 5;
            if (on)
            {
                sys[p] = 0x59;
                sys[p + 1] = 0x8B;
                sys[p + 2] = 0x86;
                SetWord(sys, p + 3, clock);
                LineMath.CopyTo(sys, p + 5);
            }
            else
            {
                sys[p] = 0xE8;
                SetWord(sys, p + 1, startup - (p + 3));
                LineLoad.CopyTo(sys, p + 3);
            }
            return true;
        }

        /// <summary>The code of the line starts at i: the stock code, or the changed one. thunk = length of the far jump with its pushes.</summary>
        private static bool IsLine(byte[] sys, int i, int thunk, bool stock, int startup, int clock)
        {
            bool word = sys[i - 2] == 0x8B && sys[i - 1] == 0xC3, small = sys[i - 3] == 0x0F && sys[i - 2] == 0xB6 && sys[i - 1] == 0xC3;
            int line = i + (stock ? 12 : 1), p = line + thunk, rest = i + 23 + thunk;
            if ((!word && !small) || !Same(sys, rest, LineRest) || sys[p] != 0xB0 || sys[p + 1] != 'x' || sys[p + 2] != 0xE8) return false;
            // push cs (or push E000h) / push return address / push x / push y / jmp far
            if (thunk == 15 ? sys[line] != 0x0E : sys[line] != 0x68 || Word(sys, line + 1) != 0xE000) return false;
            if (sys[p - 14] != 0x68 || Word(sys, p - 13) != p || sys[p - 11] != 0x68 || sys[p - 8] != 0x68 || sys[p - 5] != 0xEA) return false;
            if (!stock)
                return sys[i] == 0x50 && sys[p + 5] == 0x59 && sys[p + 6] == 0x8B && sys[p + 7] == 0x86 && Word(sys, p + 8) == clock && Same(sys, p + 10, LineMath);
            return sys[i] == (word ? 0x83 : 0x80) && sys[i + 1] == 0xFB && Same(sys, i + 2, LineCompare) && sys[i + 10] == 0xEB && sys[i + 11] == thunk &&
                   sys.Skip(i + 5).Take(5).SequenceEqual(sys.Skip(rest + 7).Take(5)) &&
                   sys[p + 5] == 0xE8 && ((p + 8 + Word(sys, p + 6)) & 0xFFFF) == startup && Same(sys, p + 8, LineLoad);
        }

        private static bool Same(byte[] d, int at, byte[] what)
        {
            for (int i = 0; i < what.Length; i++)
                if (d[at + i] != what[i]) return false;
            return true;
        }

        /// <summary>Offset of the only place in the E000 half with these bytes, otherwise -1.</summary>
        private static int Single(byte[] sys, byte[] what)
        {
            int found = -1;
            for (int i = 0; sys != null && i + what.Length <= Math.Min(sys.Length, 0x10000); i++)
            {
                if (sys[i] != what[0] || !Same(sys, i, what)) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }

        /// <summary>
        /// Where POST keeps the CPU clock in MHz, as an offset from its BP, 0 if not found. Task 29h stores it after rounding:
        /// mov cx,20 / idiv cx / call / any number of (cmp ax,n / jne / inc ax) / mov [bp+n],ax
        /// </summary>
        public static int ClockAt(byte[] sys)
        {
            int found = 0;
            for (int i = 0; sys != null && i + 18 < Math.Min(sys.Length, 0x10000); i++)
            {
                if (sys[i] != 0xB9 || sys[i + 1] != 0x14 || sys[i + 2] != 0 || sys[i + 3] != 0xF7 || sys[i + 4] != 0xF9 || sys[i + 5] != 0xE8) continue;
                int p = i + 8;
                while (p + 9 < sys.Length && sys[p] == 0x3D && sys[p + 3] == 0x75 && sys[p + 5] == 0x40) p += 6;
                if (sys[p] != 0x89 || sys[p + 1] != 0x86) continue;
                if (found != 0) return 0;
                found = Word(sys, p + 2);
            }
            return found < 0x1000 ? found : 0;
        }

        private static string FindTable(byte[] sys, out int table)
        {
            var post = LateHook.Detect(sys);
            table = post.Table;
            if (table < 0) return post.Reason + ".";
            if (post.FirstTask == 1 && post.Tasks == TaskCount) return null;
            if (post.FirstTask == SplitResume && post.Tasks == TaskCount - SplitResume + 1)
            {
                table = FirstTable(sys, post.Dispatcher);
                if (table >= 0) return null;
            }
            return "its POST task table has a different layout.";
        }

        /// <summary>The table with tasks 1 to 127: mov cx,1 / nop / mov di,table / call dispatcher. -1 if it is not there once.</summary>
        private static int FirstTable(byte[] sys, int dispatcher)
        {
            int found = -1;
            for (int i = 0; i + 10 <= 0x10000; i++)
            {
                if (sys[i] != 0xB9 || Word(sys, i + 1) != 1 || sys[i + 3] != 0x90 || sys[i + 4] != 0xBF || sys[i + 7] != 0xE8) continue;
                int target = (i + 10 + Word(sys, i + 8)) & 0xFFFF, table = Word(sys, i + 5), n = 0;
                if (target > dispatcher || dispatcher - target > 0x30) continue;
                while (table + 2 * n + 2 <= 0x10000 && Word(sys, table + 2 * n) != 0) n++;
                if (n != SplitAt) continue;
                if (found >= 0) return -1;
                found = table;
            }
            return found;
        }

        /// <summary>The slot of the last empty task (or the one with the stub) before Setup can open. If that place is not known, of the first one after the memory test. -1 if there is none.</summary>
        private static int SurvivedSlot(byte[] sys, int table)
        {
            Func<int, bool> free = t => Empty(sys, Slot(table, t)) || HasStub(sys) && Word(sys, Slot(table, t)) == Stub;
            int setup = SetupTask(sys, table);
            int task = setup < 0 ? 0 : SurvivedTasks.Where(t => t < setup && free(t)).DefaultIfEmpty(0).Last();
            if (task == 0) task = OldSurvivedTasks.Where(free).DefaultIfEmpty(0).First();
            return task == 0 ? -1 : Slot(table, task);
        }

        /// <summary>The first task after the memory test that calls the routine which opens Setup, -1 if not found.</summary>
        private static int SetupTask(byte[] sys, int table)
        {
            int open = Single(sys, OpenSetup);
            if (open < 0) return -1;
            var starts = Enumerable.Range(1, SplitAt).Select(t => Word(sys, Slot(table, t))).ToList();
            for (int t = FirstSurvived; t <= LastSurvived + 1; t++)
            {
                int from = starts[t - 1], to = Math.Min(starts.Where(s => s > from).DefaultIfEmpty(0x10000).Min(), Math.Min(from + 0x50, 0xFFFD));
                for (int i = from; i < to; i++)
                    if (sys[i] == 0xE8 && (i + 3 + Word(sys, i + 1) & 0xFFFF) == open) return t;
            }
            return -1;
        }

        private static int Slot(int table, int task) { return table + 2 * (task - 1); }

        private static bool Empty(byte[] sys, int slot) { return IsReturn(sys, Word(sys, slot)); }

        private static bool IsReturn(byte[] sys, int at)
        {
            return at + 1 < 0x10000 && (sys[at] == 0xC3 || (sys[at] == 0xF8 && sys[at + 1] == 0xC3));
        }

        private static int Word(byte[] d, int at) { return d[at] | d[at + 1] << 8; }

        private static void SetWord(byte[] d, int at, int value)
        {
            d[at] = (byte)value;
            d[at + 1] = (byte)(value >> 8);
        }
    }
}
