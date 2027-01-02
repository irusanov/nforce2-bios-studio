using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The code that runs the BIOS's own ISA option ROMs (40A4h-40A6h) during the option ROM scan, POST step 8Bh:
    /// a near routine in the E000 half that walks dword addresses at 0000:6294h-629Fh, one per module.
    ///
    /// Most boards call it from the scan: [other ROMs] / call loader / call C / call D / call E / mov si,1. Some BIOSes
    /// (MSI K7N2 Delta-L 5.9 and Delta-ILSR 7.x, DFI LANParty) hold the same routine but leave that call out, so an ISA ROM
    /// in the image never runs. Apply puts it back without needing room: the scan calls the loader where it called C, and the
    /// loader's RET (followed by the filler 2E 8B C0) becomes JMP C. The order is then the one of the other boards.
    /// The loader also loses ES while it runs a ROM, so it finds only the first one, on the boards that call it too. RunAll swaps its
    /// first instructions so that every round sets ES again (9 bytes, no room needed). Apply includes that.
    /// </summary>
    internal static class IsaLoader
    {
        internal sealed class Info
        {
            public int Loader = -1;      // E000 offset of the routine
            public int Slots = 1;
            public bool Called;          // the POST runs it
            public bool Applied;         // ... because of this patch
            public int Call = -1;        // the scan's call to C
            public int Next = -1;        // C
            public bool RunsAll;         // every round sets ES: all ROMs run, not only the first
            public bool CanEnable { get { return !Called && Call >= 0; } }
        }

        // -1 = any byte; the slot end (A0h, or 9Ch with two slots) is at SlotEnd
        private static readonly int[] Body =
        {
            0x1E, 0x06, 0x55, -1, -1, -1, -1, -1, -1, -1, -1, 0x57, 0x66, 0x26, 0x8B, 0x9D, 0, 0x60,
            0x66, 0x0B, 0xDB, 0x74, 0x14, 0x66, 0x81, 0xFB, 0xFF, 0xFF, 0, 0, 0x74, 0x0B, 0xE8, -1, -1, 0x72, 6,
            0xB8, 0, 0x40, 0xE8, -1, -1, 0x5F, 0x83, 0xC7, 4, 0x81, 0xFF, -1, 2, 0x72, -1, 0x5D, 7, 0x1F
        };
        private const int SlotEnd = 49;
        // mov bx,0 / mov es,bx / mov di,294h, then the loop; with the patch mov di comes first and the loop starts at mov bx,0
        private const int Start = 3, Back = 52;
        private static readonly byte[] Once = { 0xBB, 0, 0, 0x8E, 0xC3, 0xBF, 0x94, 2 }, Every = { 0xBF, 0x94, 2, 0xBB, 0, 0, 0x8E, 0xC3 };
        private const byte BackOnce = 0xD6, BackEvery = 0xD1;
        private static readonly byte[] Tail = { 0xC3, 0x2E, 0x8B };     // ret, then the first two filler bytes

        public static Info Detect(byte[] sys)
        {
            var info = new Info();
            if (sys == null) return info;
            int end = Math.Min(sys.Length, 0x10000), ret = Body.Length;
            for (int p = 0; p + Body.Length + Tail.Length <= end; p++)
            {
                if (sys[p] != Body[0] || sys[p + SlotEnd] != 0xA0 && sys[p + SlotEnd] != 0x9C) continue;
                int j = 1;
                while (j < Body.Length && (Body[j] < 0 || sys[p + j] == Body[j])) j++;
                if (j < Body.Length || sys[p + ret] != 0xC3 && sys[p + ret] != 0xE9) continue;
                bool all = Starts(sys, p, Every, BackEvery);
                if (!all && (sys[p + ret] == 0xE9 || !Starts(sys, p, Once, BackOnce))) continue;
                info.RunsAll = all;
                info.Loader = p;
                info.Slots = (sys[p + SlotEnd] - 0x94) / 4;
                break;
            }
            if (info.Loader < 0) return info;
            int tail = info.Loader + ret;
            for (int i = 0; i + 3 <= end && !info.Called; i++) info.Called = sys[i] == 0xE8 && Target(sys, i) == info.Loader;
            int call = ScanCall(sys, end);
            if (sys[tail] == 0xE9)
            {
                info.Applied = info.Called && call >= 0 && Target(sys, call) == info.Loader;
                info.Next = Target(sys, tail);
                info.Call = info.Applied ? call : -1;
                info.Called = info.Applied;
            }
            else if (!info.Called && !info.RunsAll && call >= 0 && Tail.SequenceEqual(sys.Skip(tail).Take(Tail.Length)))
            {
                info.Call = call;
                info.Next = Target(sys, call);
            }
            return info;
        }

        private static bool Starts(byte[] sys, int loader, byte[] start, byte back)
        {
            return sys[loader + Back] == back && start.SequenceEqual(sys.Skip(loader + Start).Take(start.Length));
        }

        private static void SetStart(byte[] sys, int loader, byte[] start, byte back)
        {
            Buffer.BlockCopy(start, 0, sys, loader + Start, start.Length);
            sys[loader + Back] = back;
        }

        /// <summary>The third call before "mov si,1 / call / cmp byte [bp+nn],0AAh / jne" in the option ROM scan, or -1 unless there is exactly one scan.</summary>
        private static int ScanCall(byte[] sys, int end)
        {
            int found = -1;
            for (int p = 9; p + 13 <= end; p++)
            {
                if (sys[p] != 0xBE || sys[p + 1] != 1 || sys[p + 2] != 0 || sys[p + 3] != 0xE8 || sys[p + 6] != 0x80 || sys[p + 7] != 0xBE ||
                    sys[p + 9] != 2 || sys[p + 10] != 0xAA || sys[p + 11] != 0x75) continue;
                if (sys[p - 3] != 0xE8 || sys[p - 6] != 0xE8 || sys[p - 9] != 0xE8) continue;
                if (found >= 0) return -1;
                found = p - 9;
            }
            return found;
        }

        public static List<string> Apply(byte[] sys)
        {
            var info = Detect(sys);
            if (!info.CanEnable) throw new InvalidOperationException("The ISA option ROM loader of this BIOS cannot be turned on.");
            int tail = info.Loader + Body.Length;
            Jump(sys, info.Call, 0xE8, info.Loader);
            Jump(sys, tail, 0xE9, info.Next);
            SetStart(sys, info.Loader, Every, BackEvery);
            if (!Detect(sys).Applied) throw new InvalidOperationException("The ISA option ROM loader check failed.");
            return new List<string> { string.Format("This BIOS never runs ISA option ROMs by itself. Its own loader at E000:{0:X4}h ({1} slots) is now called from the option ROM scan.", info.Loader, info.Slots) };
        }

        public static List<string> Remove(byte[] sys)
        {
            var info = Detect(sys);
            if (!info.Applied) throw new InvalidOperationException("The ISA option ROM loader call is not applied.");
            Jump(sys, info.Call, 0xE8, info.Next);
            Buffer.BlockCopy(Tail, 0, sys, info.Loader + Body.Length, Tail.Length);
            SetStart(sys, info.Loader, Once, BackOnce);
            return new List<string> { "No ISA option ROM in the image: the call to the BIOS's ROM loader was taken out again." };
        }

        /// <summary>What saving with this many ISA ROMs has to change: nothing, the loader's call (Apply, Remove) or its loop (RunAll).</summary>
        public static Func<byte[], List<string>> Change(Info info, int roms)
        {
            if (info.CanEnable) return roms > 0 ? Apply : (Func<byte[], List<string>>)null;
            if (info.Applied) return roms > 0 ? (Func<byte[], List<string>>)null : Remove;
            if (!info.Called || info.RunsAll == roms > 1) return null;
            return sys => RunAll(sys, roms > 1);
        }

        /// <summary>On a BIOS that calls the loader itself: lets it go on after the first ROM, or puts the stock code back.</summary>
        public static List<string> RunAll(byte[] sys, bool all)
        {
            var info = Detect(sys);
            if (!info.Called || info.Applied) throw new InvalidOperationException("The ISA option ROM loader of this BIOS cannot be changed.");
            SetStart(sys, info.Loader, all ? Every : Once, all ? BackEvery : BackOnce);
            return new List<string> { all ? string.Format("The BIOS's ISA option ROM loader at E000:{0:X4}h stops after the first ROM. It now runs all of them.", info.Loader)
                : "One ISA option ROM or none in the image: the BIOS's own ROM loader code was put back." };
        }

        private static int Target(byte[] sys, int at) { return at + 3 + BitConverter.ToInt16(sys, at + 1) & 0xFFFF; }

        private static void Jump(byte[] sys, int at, byte op, int target)
        {
            int distance = target - (at + 3);
            sys[at] = op;
            sys[at + 1] = (byte)distance;
            sys[at + 2] = (byte)(distance >> 8);
        }
    }
}
