using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The upper CMOS bank (indexes 80h-FFh, ports 72h/73h) as room for setup settings.
    ///
    /// Award setup keeps a RAM copy of CMOS at ss:[bp+index] (256 bytes; the stock NF7 code only loads and saves
    /// 00h-7Fh of it, bp+F0h.. holds the hard disk and date fields). On a BIOS that does not use the upper bank
    /// (NF7 v2.0) this patches the system BIOS so setup:
    ///   - loads First..Check+1 from the upper bank into the RAM copy (after the stock 00h-7Fh load),
    ///   - saves them back (after the stock 10h-7Fh save),
    ///   - keeps a checksum of First..Check-1 in Check (high byte) / Check+1 (low byte), checked and recomputed
    ///     by the stock checksum routine right after its own ranges (bad sum = "CMOS checksum error", defaults
    ///     loaded, like the stock ranges),
    ///   - and its "previous values" key (F5) keeps an upper-bank setting's value instead of reading index&amp;7Fh.
    /// A BIOS that already loads and saves the upper bank (AN7 uGuru: 00h-FFh load, 80h-F5h save) only gets the
    /// checksum; the range then stops below the lowest upper index its own setup items use.
    ///
    /// The early hook and the option ROM read upper-bank settings only when that checksum is right (otherwise the
    /// setting is treated as Auto), because the bank is not cleared by the BIOS: after a flash or CMOS clear it can
    /// hold anything until setup saves once.
    ///
    /// Indexes 80h-8Fh are left alone (the BIOS keeps CPU data at 80h-8Eh), as are F0h-FFh (FAh/FBh flag word).
    /// Code and data go into the E000 FFh padding of the system BIOS ("$NFC" block). A native BIOS with only a few bytes of
    /// padding (EPoX 8RDA4729) gets the checksum code there and the data at 7FE0h. The BIOS clears or overwrites E000:0-7FFF
    /// while it starts, so no code can go there, but only this tool reads the data, from the image.
    /// Newer DFI BIOSes (N24LDB24) save the CMOS like the NF7 but have little padding as well: there only short calls go into it,
    /// the loops and the data into the zeros below F000:8000, which stay as they are during startup and setup. The FFh bytes at
    /// F000:5F5F of that BIOS are no room: it fills them while it starts.
    /// </summary>
    public static class UpperCmos
    {
        public const int DefaultFirst = 0x90;
        // Native upper-bank firmware can use 90h-93h outside the Setup item
        // array. Keep these bytes out of both new allocations and new checksums.
        public const int NativeFirst = 0x94;
        // EPoX boards keep the network MAC address at 90h-95h (the BIOS copies it to and from the bank).
        public const int NativeFirstEpox = 0x96;
        public const int DefaultCheck = 0xEE;      // data 90h-EDh, checksum EEh (high) / EFh (low)
        public const int MinBytes = 8;
        private const int SmallRange = 16;         // a native range this short gives way to a larger one between the BIOS's own items
        private const int LowData = 0x7FE0, LowDataLength = 0x20;
        private const int FarEnd = 0x18000, FarMargin = 0x10;     // the zeros below F000:8000
        private const byte DataVersion = 1;
        private static readonly byte[] Signature = Encoding.ASCII.GetBytes("$NFC");

        public sealed class Info
        {
            public string Reason;                  // null = supported
            public bool Native;                    // the BIOS loads and saves the upper bank itself
            public bool Applied;
            public int First = DefaultFirst;
            public int Check = DefaultCheck;       // checksum high byte; low byte at Check+1
            public int Block = -1;                 // sys offset of the code when applied
            public int BlockLength;
            public int DataAt = -1;                // sys offset of the data when it is not behind the code
            public int NativeFloor = NativeFirst;  // first index new settings may use on a native BIOS
            public int NativeTop = -1;             // highest index the BIOS saves (native)
            /// <summary>
            /// Applied by an older version over a byte the BIOS's own code changes (that index), or -1. The checksum can
            /// then go bad between two starts and the BIOS loads defaults; disabling and enabling picks a safe range.
            /// </summary>
            public int CodeUse = -1;
            /// <summary>All of those bytes.</summary>
            public List<int> Taken = new List<int>();
            internal List<Patch> Patches = new List<Patch>();
            internal int LoadSite = -1, SaveSite = -1, SumSite = -1, SumFail = -1, OldSite = -1, OldRead = -1;
            internal ushort LoadPush;
            internal int SaveCall = -1, SumEnd = -1;
            internal int FreeStart = -1, FreeEnd = -1;

            public bool Supported { get { return Reason == null; } }
            /// <summary>Offset of the loops in the F000 half when only short calls to them fit into the E000 padding, or -1. The data follows them.</summary>
            public int FarAt = -1;
            internal int FarLength;
            /// <summary>Setup keeps its upper-bank items in real CMOS: the BIOS does that itself, or the tool's code does.</summary>
            public bool Loaded { get { return Native || (Supported && Applied); } }
            // Keep First intact when opening an older image: existing checksum
            // routines and register hooks must still agree on the physical range.
            public int AllocationFirst => Native ? Math.Max(First, NativeFloor) : First;
            public bool CanAllocate(int index) => Contains(index) && index >= AllocationFirst && !Taken.Contains(index);
            public int Last { get { return Check - 1; } }

            /// <summary>Whether a setting may use this CMOS index (the bank is applied and the index is in the data range).</summary>
            public bool Contains(int index) { return Applied && index >= First && index < Check; }

            public string Describe()
            {
                if (!Supported) return "Not available: " + Reason;
                string range = string.Format("{0:X2}h-{1:X2}h ({2} bytes, checksum in {3:X2}h/{4:X2}h)", AllocationFirst, Last, Math.Max(0, Check - AllocationFirst), Check, Check + 1);
                if (Applied && CodeUse >= 0)
                    return string.Format("Enabled, but the BIOS itself uses {0} in {1:X2}h-{2:X2}h, for example for the network (MAC) address. Settings there can be overwritten, and a CMOS checksum error can follow. " +
                        "Take the settings off the upper bank, disable it and enable it again.", Ranges(Taken), First, Last);
                if (Applied) return "Enabled: settings can use " + range;
                return (Native ? "Not enabled (this BIOS loads and saves the upper bank itself; enabling adds the checksum): " : "Not enabled: would add ") + range;
            }
        }

        private static string Ranges(List<int> list)
        {
            var text = new List<string>();
            for (int i = 0, n; i < list.Count; i = n)
            {
                for (n = i + 1; n < list.Count && list[n] == list[n - 1] + 1;) n++;
                text.Add(n - i == 1 ? list[i].ToString("X2") + "h" : string.Format("{0:X2}h-{1:X2}h", list[i], list[n - 1]));
            }
            return string.Join(", ", text);
        }

        internal sealed class Patch
        {
            public int Offset;
            public byte[] Original;
        }

        /// <summary>The current BIOS's state, for code that has no sys image at hand (set in RefreshAll, like LayoutFormat.Current).</summary>
        public static Info Current { get; set; }

        /// <summary>
        /// Upper-bank indexes the BIOS uses outside the system module (FindUse), set in RefreshAll as well. Gigabyte's memory init
        /// writes C3h at every start: a range over it would lose a setting there and fail its checksum. awardext keeps the network
        /// (MAC) address at 90h-95h on most boards.
        /// </summary>
        public static IReadOnlyList<int> BootUse { get; set; } = new int[0];

        /// <summary>The indexes that code at the end of the flash (memory init, decompression block, boot block) selects with mov al,index / out 72h,al.</summary>
        public static List<int> FindBootUse(byte[] flash)
        {
            var used = new SortedSet<int>();
            flash = WithoutOwnHooks(flash);
            for (int p = Math.Max(0, (flash?.Length ?? 0) - 0x13000); flash != null && p + 3 < flash.Length; p++)
                if (flash[p] == 0xB0 && flash[p + 1] >= 0x80 && flash[p + 2] == 0xE6 && flash[p + 3] == 0x72) used.Add(flash[p + 1]);
            return used.ToList();
        }

        /// <summary>
        /// The indexes awardext reads in a loop when it writes the network (MAC) address, or a FireWire one, from CMOS into the chip:
        /// mov dl,index / mov ecx,count / mov al,dl / out 72h,al. The same bytes are written when that address is typed in Setup.
        /// </summary>
        public static List<int> FindAddressUse(byte[] awardext)
        {
            var used = new SortedSet<int>();
            for (int p = 0; awardext != null && p + 12 <= awardext.Length; p++)
            {
                if (awardext[p] != 0xB2 || awardext[p + 1] < 0x80 || awardext[p + 4] == 0 || awardext[p + 4] > 16 ||
                    !Matches(awardext, p + 2, new byte[] { 0x66, 0xB9, awardext[p + 4], 0, 0, 0, 0x8A, 0xC2, 0xE6, 0x72 })) continue;
                for (int i = 0; i < awardext[p + 4]; i++) used.Add(awardext[p + 1] + i);
            }
            return used.ToList();
        }

        /// <summary>What BootUse is set to for an image: its startup code's indexes and awardext's.</summary>
        public static List<int> FindUse(AwardBios bios)
        {
            return FindBootUse(bios.OriginalImage).Union(FindAddressUse(bios.Modules.FirstOrDefault(m => m.TypeId == 0x407F)?.GetData())).OrderBy(i => i).ToList();
        }

        /// <summary>The image with the early and Command Rate hooks' code blanked: they read the settings' bytes, which is no use by the BIOS.</summary>
        private static byte[] WithoutOwnHooks(byte[] flash)
        {
            if (flash == null) return null;
            var copy = (byte[])flash.Clone();
            var early = EarlyHook.Detect(flash);
            if (early.State == EarlyHook.HookState.Applied)
            {
                copy = EarlyHook.Strip(flash);
                foreach (var site in early.Sites.Where(s => s.Stub >= 0)) Array.Clear(copy, site.Stub, Math.Min(site.Length, copy.Length - site.Stub));
            }
            try { if (CommandRateHook.Detect(copy).State == CommandRateHook.HookState.Applied) CommandRateHook.Remove(copy); }
            catch (InvalidOperationException) { }
            return copy;
        }

        /// <summary>Whether an item at this CMOS index keeps a real CMOS value in the current BIOS (lower bank, or an upper
        /// bank the BIOS loads; F0h and up are setup's own RAM fields).</summary>
        public static bool IsReal(int index)
        {
            return index < 0x80 || (index < 0xF0 && Current != null && Current.Loaded);
        }

        /// <summary>Whether a setting may store its value at this CMOS index in the current BIOS.</summary>
        public static bool IsUsable(int index)
        {
            return index < 0x80 || (Current != null && Current.Contains(index) && index >= Current.AllocationFirst);
        }

        // ------------------------------------------------------------------ detection

        /// <summary>
        /// usedUpper: upper CMOS indexes the BIOS's own setup items use (for a BIOS that already loads the bank);
        /// AwardSetup.Parse passes them.
        /// </summary>
        public static Info Detect(byte[] sys, IEnumerable<int> usedUpper = null)
        {
            var info = new Info();
            if (sys == null || sys.Length < 0x20000)
            {
                info.Reason = "needs the 128 KB system BIOS";
                return info;
            }

            // The checksum routine: mov si,table / lodsb / or al,al / jne / jmp end ... cmp [bp+si],bh / jne fail /
            // cmp [bp+si+1],bl / je ok
            int sum = Find(sys, 0, 0x10000, new int[] { 0xBE, -1, -1, 0xAC, 0x0A, 0xC0, 0x75, 0x03, 0xE9, -1, -1 });
            int fail = sum >= 0 ? Find(sys, sum, Math.Min(0x10000, sum + 0x40), new int[] { 0x38, 0x3A, 0x75, 0x05, 0x38, 0x5A, 0x01, 0x74 }) : -1;
            if (sum < 0 || fail < 0 || Find(sys, sum + 1, 0x10000, new int[] { 0xBE, -1, -1, 0xAC, 0x0A, 0xC0, 0x75, 0x03, 0xE9 }) >= 0)
            {
                info.Reason = "the setup CMOS checksum routine was not found";
                return info;
            }
            info.SumSite = sum + 8;
            info.SumFail = fail + 9;

            // Native upper bank (AN7): load 100h bytes, 70h/71h below 80h else the upper routine; save ... mov ch,80h / mov cl,top
            int nload = Find(sys, 0, 0x10000, new int[] { 0xB9, 0x00, 0x01, 0xBE, 0x00, 0x00, 0x8B, 0xC6, 0xBF, -1, -1, 0x3C, 0x80, 0x72, 0x03, 0xBF });
            int nsave = Find(sys, 0, 0x10000, new int[] { 0xB5, 0x80, 0xB1, -1, 0xE8 });
            if (nload >= 0 && nsave >= 0)
            {
                info.Native = true;
                info.NativeTop = sys[nsave + 3];
                // mov al,C2h / out 72h,al / out EBh,al: the flag bytes C2h-C8h of EPoX system BIOSes
                if (Find(sys, 0, sys.Length, new int[] { 0xB0, 0xC2, 0xE6, 0x72, 0xE6, 0xEB }) >= 0) info.NativeFloor = NativeFirstEpox;
            }
            else
            {
                // Stock 00h-7Fh load: mov cx,80h / mov si,0 / L: mov ax,si / mov di,read / or al,80h / push di / call far
                // / mov [bp+si],al / inc si / loop L / push imm
                int load = Find(sys, 0, 0x10000, new int[] { 0xB9, 0x80, 0x00, 0xBE, 0x00, 0x00, 0x8B, 0xC6, 0xBF, -1, -1, 0x0C, 0x80, 0x57, 0xE8, -1, -1, 0x88, 0x02, 0x46, 0xE2, 0xF0, -1 });
                // save: mov di,table / mov ch,10h / mov cl,7Fh / call write_range
                int save = Find(sys, 0, 0x10000, new int[] { 0xBF, -1, -1, 0xB5, 0x10, 0xB1, 0x7F, 0xE8 });
                // F5 (previous values): xor dx,dx / mov al,[bx+8] / mov ah,al / call read / mov dl,al / test word [bx+9],0FF00h
                // / je / mov al,ah / inc al / call read / mov dh,al / and dx,[bx+9] / shr dx,cl
                int old = Find(sys, 0x10000, 0x20000, new int[] { 0x33, 0xD2, 0x8A, 0x47, 0x08, 0x8A, 0xE0, 0xE8, -1, -1, 0x8A, 0xD0, 0xF7, 0x47, 0x09, 0x00, 0xFF,
                    0x74, 0x09, 0x8A, 0xC4, 0xFE, 0xC0, 0xE8, -1, -1, 0x8A, 0xF0, 0x23, 0x57, 0x09, 0xD3, 0xEA });
                int oldRead = -1;
                if (old >= 0) oldRead = (old + 10 + (short)W(sys, old + 8)) & 0xFFFF;
                else
                {
                    // already rewritten by us: mov al,[bx+8] / cmp al,80h / jae / cbw / xchg ax,dx / mov al,dl / call read
                    old = Find(sys, 0x10000, 0x20000, new int[] { 0x8A, 0x47, 0x08, 0x3C, 0x80, 0x73, -1, 0x98, 0x92, 0x8A, 0xC2, 0xE8 });
                    if (old >= 0) oldRead = (old + 14 + (short)W(sys, old + 12)) & 0xFFFF;
                }
                if (load < 0 || save < 0 || old < 0)
                {
                    info.Reason = "this BIOS's setup CMOS load/save code is not the known Award 6.00PG layout";
                    return info;
                }
                int r1 = oldRead, r2 = sys[old] == 0x33 ? (old + 26 + (short)W(sys, old + 24)) & 0xFFFF : r1;
                if (r1 != r2)
                {
                    info.Reason = "the previous-values code reads CMOS through two different routines";
                    return info;
                }
                info.LoadSite = load + 22;
                info.LoadPush = W(sys, load + 23);
                info.SaveSite = save + 7;
                info.SaveCall = (save + 10 + (short)W(sys, save + 8)) & 0xFFFF;
                info.OldSite = old;
                info.OldRead = r1;
            }
            info.SumEnd = (info.SumSite + 3 + (short)W(sys, info.SumSite + 1)) & 0xFFFF;

            // Applied?
            if (ReadBlock(sys, info))
            {
                info.CodeUse = LowestCodeUse(sys, info.First, info.Check + 2);
                // the late hook reads the settings' bytes, which is no use by the BIOS
                if (info.CodeUse >= 0) info.CodeUse = LowestCodeUse(LateHook.Strip(sys), info.First, info.Check + 2);
                info.Taken = BootUse.Where(u => u >= info.First && u < info.Check + 2).ToList();
                if (info.CodeUse >= 0 && !info.Taken.Contains(info.CodeUse)) info.Taken.Insert(0, info.CodeUse);
                if (info.CodeUse < 0) info.CodeUse = info.Taken.DefaultIfEmpty(-1).First();
                return info;
            }
            if (sys[info.SumSite] != 0xE9) { info.Reason = "the checksum routine is patched by something else"; return info; }

            // Range: from 90h up to the checksum word, below anything the BIOS's own items use (and below its native save top)
            int limit = 0xF0;
            if (info.Native) limit = Math.Min(limit, info.NativeTop + 1);
            info.First = info.Native ? info.NativeFloor : DefaultFirst;
            if (usedUpper != null)
                foreach (int u in usedUpper) if (u >= info.First && u < limit) limit = u;
            // keep code-only accesses outside the checksum's span as well
            var written = SharedWrites(sys, info.First, limit).Concat(BootUse.Where(u => u >= info.First && u < limit)).Distinct().OrderBy(u => u).ToList();
            if (written.Count > 0) LargestFreeRange(sys, written, ref info.First, ref limit);
            int code = LowestCodeUse(sys, info.First, limit);
            if (code >= 0) limit = code;
            if (info.Native && usedUpper != null && limit - 2 - info.First < SmallRange)
            {
                // The BIOS's own items start too low (8RDA6+ Pro: 94h): take the largest part between them
                // (MSI K7N2 Delta2: A6h-CFh instead of 94h-9Fh, where 94h-95h also belong to the network MAC address)
                int top = Math.Min(0xF0, info.NativeTop + 1);
                info.First = info.NativeFloor;
                limit = top;
                var taken = usedUpper.Concat(SharedWrites(sys, info.First, top)).Concat(BootUse).Where(u => u >= info.First && u < top).Distinct().OrderBy(u => u).ToList();
                LargestFreeRange(sys, taken, ref info.First, ref limit);
            }
            info.Check = limit - 2;
            if (info.Check - info.First < MinBytes)
            {
                info.Reason = string.Format("the BIOS uses the upper bank itself, no {0} free bytes in a row are left", MinBytes + 2);
                return info;
            }

            // Free E000 room: the FFh padding at the end of the E000 half
            int e = MultiplierPost.PaddingEnd(sys);
            while (e > 0 && sys[e - 1] == 0xFF) e--;
            info.FreeStart = (e + 0x10 + 15) & ~15;
            info.FreeEnd = 0x10000 - 0x10;
            if (info.FreeEnd - info.FreeStart < 0x100)
            {
                // the checksum code alone, right behind the BIOS's own bytes (4 kept free), with the data out of the way
                if (info.Native && e + 4 + BuildCode(info, 0).Code.Length <= info.FreeEnd &&
                    sys.Skip(LowData - 0x100).Take(0x100 + LowDataLength).All(b => b == 0))
                {
                    info.FreeStart = e + 4;
                    info.DataAt = LowData;
                    return info;
                }
                if (!info.Native)
                {
                    int far = FarStart(info);
                    if (e + 4 + BuildCode(info, 0, far).Code.Length <= info.FreeEnd && sys.Skip(far - FarMargin).Take(FarEnd - far + FarMargin).All(b => b == 0))
                    {
                        info.FreeStart = e + 4;
                        info.FarAt = far;
                        return info;
                    }
                }
                info.Reason = "no free space at the end of the E000 half";
                return info;
            }
            return info;
        }

        /// <summary>Where the loops start so that they and the data end below F000:8000.</summary>
        private static int FarStart(Info info)
        {
            var patches = SiteBytes(info, 0).Select(x => new Patch { Offset = x.Key, Original = x.Value }).ToList();
            return (FarEnd - FarMargin - BuildCode(info, 0, FarEnd).Far.Length - Data(info, 0, patches).Length) & ~15;
        }

        /// <summary>
        /// The lowest upper-bank index in from..to-1 that the system module's code reads or writes by itself, or -1:
        /// mov al,index / out 72h / [I/O delays] / in al,73h, or [delays] mov al,value (or a RAM copy) / out 73h.
        /// The delays are jcxz +0 (AN7) or out EBh,al (EPoX).
        /// </summary>
        private static int LowestCodeUse(byte[] sys, int from, int to)
        {
            int lowest = SharedWrites(sys, from, to).DefaultIfEmpty(-1).First();
            for (int p = 0; p + 5 < sys.Length; p++)
            {
                if (sys[p] != 0xB0 || sys[p + 1] < from || sys[p + 1] >= to ||
                    sys[p + 2] != 0xE6 || sys[p + 3] != 0x72) continue;
                int q = p + 4;
                while (q + 1 < sys.Length && (sys[q] == 0xE3 && sys[q + 1] == 0 || sys[q] == 0xE6 && sys[q + 1] == 0xEB)) q += 2;
                if (q + 1 >= sys.Length) continue;
                bool read = sys[q] == 0xE4 && sys[q + 1] == 0x73;
                if (sys[q] == 0xB0) q += 2;                                                        // mov al,value
                else if (q + 1 < sys.Length && sys[q] == 0x8A && sys[q + 1] == 0x86) q += 4;       // mov al,[bp+index]
                if ((read || (q + 1 < sys.Length && sys[q] == 0xE6 && sys[q + 1] == 0x73)) && (lowest < 0 || sys[p + 1] < lowest))
                    lowest = sys[p + 1];
            }
            return lowest;
        }

        /// <summary>
        /// The upper-bank indexes in from..to-1 (ascending) that E000 code writes through a shared F000 routine: mov al,index /
        /// [mov ah,value] / push cs / push return / push routine / jmp far E000:8000, with a routine that does out 72h / out 73h. DFI
        /// (A5h) and Gigabyte (96h, C0h, C1h, DDh) store CPU data that way when setup saves, after the checksum was made.
        /// </summary>
        private static List<int> SharedWrites(byte[] sys, int from, int to)
        {
            var list = new SortedSet<int>();
            for (int p = 0; p + 16 < sys.Length; p++)
            {
                if (sys[p] != 0xB0 || sys[p + 1] < from || sys[p + 1] >= to) continue;
                int q = p + 2;
                if (sys[q] == 0x8A && sys[q + 1] >= 0xE0 && sys[q + 1] <= 0xE7 || sys[q] == 0x32 && sys[q + 1] == 0xE4 || sys[q] == 0xB4) q += 2;
                if (sys[q] != 0x0E || sys[q + 1] != 0x68 || sys[q + 4] != 0x68 || sys[q + 7] != 0xEA || W(sys, q + 8) != 0x8000 || W(sys, q + 10) != 0xE000) continue;
                int routine = 0x10000 + W(sys, q + 5);
                int select = Find(sys, routine, Math.Min(sys.Length, routine + 24), new int[] { 0xE6, 0x72 });
                if (select >= 0 && Find(sys, select, Math.Min(sys.Length, routine + 24), new int[] { 0xE6, 0x73 }) >= 0) list.Add(sys[p + 1]);
            }
            return list.ToList();
        }

        /// <summary>Narrows first..limit-1 to the largest part between the taken indexes, each part ending at the lowest other index the code uses.</summary>
        private static void LargestFreeRange(byte[] sys, List<int> written, ref int first, ref int limit)
        {
            int bestFirst = first, bestLimit = first, start = first;
            foreach (int end in written.Concat(new[] { limit }))
            {
                int code = LowestCodeUse(sys, start, end), stop = code >= 0 ? code : end;
                if (stop - start > bestLimit - bestFirst) { bestFirst = start; bestLimit = stop; }
                start = end + 1;
            }
            first = bestFirst;
            limit = bestLimit;
        }

        private static bool ReadBlock(byte[] sys, Info info)
        {
            for (int d = LowData; d + 16 <= FarEnd; d++)
            {
                if (d > LowData && d < 0x8000 || d > 0xFFF0 && d < FarEnd - 0x200) continue;
                bool far = d >= 0x10000;
                if (!Matches(sys, d, Signature)) continue;
                try
                {
                    int p = d + 4;
                    if (sys[p++] != DataVersion) continue;
                    int first = sys[p++], check = sys[p++];
                    bool native = sys[p++] != 0;
                    int code = W(sys, p); p += 2;
                    int n = sys[p++];
                    var patches = new List<Patch>();
                    for (int i = 0; i < n; i++)
                    {
                        int off = W(sys, p) | sys[p + 2] << 16, len = sys[p + 3];
                        patches.Add(new Patch { Offset = off, Original = sys.Skip(p + 4).Take(len).Select(x => far ? (byte)~x : x).ToArray() });
                        p += 4 + len;
                    }
                    if (native != info.Native || (d == LowData ? !native || code < 0x8000 : far ? native || code < 0x8000 : code >= d)) continue;
                    var probe = new Info
                    {
                        Native = native, First = first, Check = check, LoadSite = info.LoadSite, LoadPush = info.LoadPush, SaveSite = info.SaveSite,
                        SaveCall = info.SaveCall, SumSite = info.SumSite, SumFail = info.SumFail, OldSite = info.OldSite, OldRead = info.OldRead,
                    };
                    // the sites hold our patches now: take the originals from the block
                    foreach (var pt in patches)
                    {
                        if (pt.Offset == info.LoadSite) probe.LoadPush = W(pt.Original, 1);
                        if (pt.Offset == info.SaveSite) probe.SaveCall = (pt.Offset + 3 + (short)W(pt.Original, 1)) & 0xFFFF;
                        if (pt.Offset == info.SumSite) probe.SumEnd = (pt.Offset + 3 + (short)W(pt.Original, 1)) & 0xFFFF;
                    }
                    if (probe.SumEnd < 0) continue;
                    if (far) probe.FarAt = d - BuildCode(probe, code, 0x10000).Far.Length;
                    var layout = BuildCode(probe, code, probe.FarAt);
                    byte[] built = layout.Code, data = Data(probe, code, patches);
                    if (d != LowData && !far) built = built.Concat(data).ToArray();
                    if (!Matches(sys, d, data) || !Matches(sys, code, built) || far && !Matches(sys, probe.FarAt, layout.Far)) continue;
                    var sites = SiteBytes(probe, code);
                    if (sites.Any(s => !Matches(sys, s.Key, s.Value))) continue;

                    info.Applied = true;
                    info.First = first;
                    info.Check = check;
                    info.Block = code;
                    info.BlockLength = built.Length;
                    info.DataAt = d == LowData ? d : -1;
                    info.FarAt = probe.FarAt;
                    info.FarLength = far ? layout.Far.Length + data.Length : 0;
                    info.Patches = patches;
                    info.LoadPush = probe.LoadPush;
                    info.SaveCall = probe.SaveCall;
                    info.SumEnd = probe.SumEnd;
                    return true;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IndexOutOfRangeException)
                {
                }
            }
            return false;
        }

        // ------------------------------------------------------------------ patching

        /// <summary>Enables the upper bank (in place). Emulator-checked; throws leaving sys unchanged.</summary>
        public static List<string> Apply(byte[] sys, IEnumerable<int> usedUpper = null)
        {
            var info = Detect(sys, usedUpper);
            if (!info.Supported) throw new InvalidOperationException("Upper CMOS bank: " + info.Reason);
            if (info.Applied) throw new InvalidOperationException("The upper CMOS bank is already enabled.");

            int code = info.FreeStart;
            var sitesProbe = SiteBytes(info, code);
            var patches = sitesProbe.Select(s => new Patch { Offset = s.Key, Original = sys.Skip(s.Key).Take(s.Value.Length).ToArray() }).ToList();
            var layout = BuildCode(info, code, info.FarAt);
            byte[] built = layout.Code, data = Data(info, code, patches);
            if (info.DataAt >= 0)
            {
                if (data.Length > LowDataLength) throw new InvalidOperationException("Upper CMOS bank: the data does not fit.");
            }
            else if (info.FarAt >= 0)
            {
                data = layout.Far.Concat(data).ToArray();
                if (info.FarAt + data.Length > FarEnd) throw new InvalidOperationException("Upper CMOS bank: the code does not fit below F000:8000.");
            }
            else { built = built.Concat(data).ToArray(); data = null; }
            if (code + built.Length > info.FreeEnd) throw new InvalidOperationException("Upper CMOS bank: the code does not fit in the E000 padding.");

            byte[] original = (byte[])sys.Clone();
            Buffer.BlockCopy(built, 0, sys, code, built.Length);
            if (data != null) Buffer.BlockCopy(data, 0, sys, info.FarAt >= 0 ? info.FarAt : info.DataAt, data.Length);
            foreach (var s in sitesProbe) Buffer.BlockCopy(s.Value, 0, sys, s.Key, s.Value.Length);

            var log = new List<string>
            {
                string.Format("Upper CMOS bank: {0:X2}h-{1:X2}h, checksum {2:X2}h/{3:X2}h, code at E000:{4:X4} ({5} bytes){6}{7}",
                    info.First, info.Last, info.Check, info.Check + 1, code, built.Length, info.Native ? ", load/save are the BIOS's own" : "",
                    info.FarAt >= 0 ? string.Format(" and F000:{0:X4} ({1} bytes)", info.FarAt & 0xFFFF, data.Length) : "")
            };
            info.Block = code;
            string error = Check(sys, info, log);
            if (error != null)
            {
                Buffer.BlockCopy(original, 0, sys, 0, sys.Length);
                throw new InvalidOperationException("Upper CMOS bank check failed, nothing changed: " + error);
            }
            return log;
        }

        /// <summary>Puts the original code back and clears the block (in place).</summary>
        public static List<string> Remove(byte[] sys)
        {
            var info = Detect(sys);
            if (!info.Applied) throw new InvalidOperationException("The upper CMOS bank is not enabled.");
            foreach (var p in info.Patches) Buffer.BlockCopy(p.Original, 0, sys, p.Offset, p.Original.Length);
            for (int i = 0; i < info.BlockLength; i++) sys[info.Block + i] = 0xFF;
            if (info.DataAt >= 0) Array.Clear(sys, info.DataAt, LowDataLength);
            if (info.FarAt >= 0) Array.Clear(sys, info.FarAt, info.FarLength);
            return new List<string> { string.Format("Upper CMOS bank removed (code at E000:{0:X4} cleared)", info.Block) };
        }

        // Code offsets inside the block, in order: load, save, checksum, then data
        private sealed class Layout
        {
            public int Load = -1, Save = -1, Sum;
            public byte[] Code;
            public byte[] Far;       // the loops in the F000 half, null when they are in Code
        }

        // Short calls in the E000 half, the loops in the F000 half (far = their offset in the system BIOS)
        private static Layout BuildFar(Info info, int at, int far)
        {
            var b = new List<byte>();
            var f = new List<byte>();
            var l = new Layout();
            Action call = () => { b.Add(0x9A); b.AddRange(U16((far + f.Count) & 0xFFFF)); b.AddRange(U16(0xF000)); };   // call far F000:the next loop
            Action<byte[]> loop = body =>
            {
                f.Add(0xBE); f.AddRange(U16(info.First));                          // mov si,First
                int start = f.Count;
                f.AddRange(body);
                f.AddRange(new byte[] { 0x81, 0xFE }); f.AddRange(U16(info.Check + 2));   // cmp si,Check+2
                f.Add(0x72); f.Add((byte)(start - (f.Count + 1)));                 // jb start
            };

            l.Load = at + b.Count;
            call();
            b.Add(0x5E);                                                           // pop si (return address)
            b.Add(0x68); b.AddRange(U16(info.LoadPush));                           // push imm (the replaced instruction)
            b.Add(0x56);                                                           // push si
            b.AddRange(new byte[] { 0xBE, 0x80, 0x00, 0xC3 });                     // mov si,80h (as the stock loop leaves it) / ret
            f.Add(0x50);                                                           // push ax
            loop(new byte[] { 0x8B, 0xC6, 0xE6, 0x72, 0xE3, 0x00, 0xE3, 0x00, 0xE4, 0x73, 0xE3, 0x00, 0xE3, 0x00, 0x88, 0x02, 0x46 });   // as in BuildCode
            f.AddRange(new byte[] { 0x58, 0xCB });                                 // pop ax / retf

            l.Save = at + b.Count;
            b.Add(0xE8); b.AddRange(U16(info.SaveCall - (at + b.Count + 2)));      // call write_range
            call();
            b.Add(0xC3);
            loop(new byte[] { 0x8B, 0xC6, 0xE6, 0x72, 0xE3, 0x00, 0xE3, 0x00, 0x8A, 0x02, 0xE6, 0x73, 0xE3, 0x00, 0xE3, 0x00, 0x46 });
            f.Add(0xCB);

            // carry = wrong sum; the stock failure path wants SI on the stack
            l.Sum = at + b.Count;
            b.Add(0x56);                                                           // push si
            call();
            b.AddRange(new byte[] { 0x72, 0x04, 0x5E });                           // jc fail / pop si
            b.Add(0xE9); b.AddRange(U16(info.SumEnd - (at + b.Count + 2)));        // jmp end
            b.Add(0xE9); b.AddRange(U16(info.SumFail - (at + b.Count + 2)));       // fail: jmp stock failure path
            f.AddRange(new byte[] { 0x33, 0xDB, 0x32, 0xE4 });                     // xor bx,bx / xor ah,ah
            f.Add(0xBE); f.AddRange(U16(info.First));                              // mov si,First
            int sum = f.Count;
            f.AddRange(new byte[] { 0x8A, 0x02, 0x03, 0xD8, 0x46 });               // mov al,[bp+si] / add bx,ax / inc si
            f.AddRange(new byte[] { 0x81, 0xFE }); f.AddRange(U16(info.Check));    // cmp si,Check
            f.Add(0x72); f.Add((byte)(sum - (f.Count + 1)));                       // jb
            f.AddRange(new byte[] { 0x0B, 0xFF, 0x74, 0x0B });                     // or di,di / je store
            f.AddRange(new byte[] { 0x38, 0x3A, 0x75, 0x05, 0x38, 0x5A, 0x01, 0x74, 0x07 }); // cmp [bp+si],bh / jne fail / cmp [bp+si+1],bl / je ok
            f.AddRange(new byte[] { 0xF9, 0xCB });                                 // fail: stc / retf
            f.AddRange(new byte[] { 0x88, 0x3A, 0x88, 0x5A, 0x01 });               // store: mov [bp+si],bh / mov [bp+si+1],bl
            f.AddRange(new byte[] { 0xF8, 0xCB });                                 // ok: clc / retf
            l.Code = b.ToArray();
            l.Far = f.ToArray();
            return l;
        }

        private static Layout BuildCode(Info info, int at, int far = -1)
        {
            if (far >= 0) return BuildFar(info, at, far);
            var b = new List<byte>();
            var l = new Layout();
            if (!info.Native)
            {
                // load: called in place of "push imm" right after the stock loop
                l.Load = at + b.Count;
                b.Add(0x50);                                                       // push ax
                b.Add(0xBE); b.AddRange(U16(info.First));                          // mov si,First
                int loop = b.Count;
                b.AddRange(new byte[] { 0x8B, 0xC6, 0xE6, 0x72, 0xE3, 0x00, 0xE3, 0x00, 0xE4, 0x73, 0xE3, 0x00, 0xE3, 0x00, 0x88, 0x02, 0x46 }); // mov ax,si / out 72h / delays / in al,73h / delays / mov [bp+si],al / inc si
                b.AddRange(new byte[] { 0x81, 0xFE }); b.AddRange(U16(info.Check + 2));   // cmp si,Check+2
                b.Add(0x72); b.Add((byte)(loop - (b.Count + 1)));                  // jb loop
                b.Add(0x58);                                                       // pop ax
                b.Add(0x5E);                                                       // pop si (return address)
                b.Add(0x68); b.AddRange(U16(info.LoadPush));                       // push imm (the replaced instruction)
                b.Add(0x56);                                                       // push si
                b.AddRange(new byte[] { 0xBE, 0x80, 0x00 });                       // mov si,80h (as the stock loop leaves it)
                b.Add(0xC3);                                                       // ret

                // save: called in place of the stock "call write_range"
                l.Save = at + b.Count;
                b.Add(0xE8); b.AddRange(U16(info.SaveCall - (at + b.Count + 2)));  // call write_range
                b.Add(0xBE); b.AddRange(U16(info.First));                          // mov si,First
                loop = b.Count;
                b.AddRange(new byte[] { 0x8B, 0xC6, 0xE6, 0x72, 0xE3, 0x00, 0xE3, 0x00, 0x8A, 0x02, 0xE6, 0x73, 0xE3, 0x00, 0xE3, 0x00, 0x46 }); // mov ax,si / out 72h / delays / mov al,[bp+si] / out 73h / delays / inc si
                b.AddRange(new byte[] { 0x81, 0xFE }); b.AddRange(U16(info.Check + 2));
                b.Add(0x72); b.Add((byte)(loop - (b.Count + 1)));
                b.Add(0xC3);
            }

            // checksum: jumped to where the stock routine ends its table (no more ranges)
            l.Sum = at + b.Count;
            b.Add(0x56);                                                           // push si
            b.AddRange(new byte[] { 0x33, 0xDB, 0x32, 0xE4 });                     // xor bx,bx / xor ah,ah
            b.Add(0xBE); b.AddRange(U16(info.First));                              // mov si,First
            int sloop = b.Count;
            b.AddRange(new byte[] { 0x8A, 0x02, 0x03, 0xD8, 0x46 });               // mov al,[bp+si] / add bx,ax / inc si
            b.AddRange(new byte[] { 0x81, 0xFE }); b.AddRange(U16(info.Check));    // cmp si,Check
            b.Add(0x72); b.Add((byte)(sloop - (b.Count + 1)));                     // jb
            b.AddRange(new byte[] { 0x0B, 0xFF, 0x74, 0x0C });                     // or di,di / je store
            b.AddRange(new byte[] { 0x38, 0x3A, 0x75, 0x05, 0x38, 0x5A, 0x01, 0x74, 0x08 }); // cmp [bp+si],bh / jne fail / cmp [bp+si+1],bl / je ok
            b.Add(0xE9); b.AddRange(U16(info.SumFail - (at + b.Count + 2)));       // fail: jmp stock failure path
            b.AddRange(new byte[] { 0x88, 0x3A, 0x88, 0x5A, 0x01 });               // store: mov [bp+si],bh / mov [bp+si+1],bl
            b.Add(0x5E);                                                           // ok: pop si
            b.Add(0xE9); b.AddRange(U16(info.SumEnd - (at + b.Count + 2)));        // jmp end
            l.Code = b.ToArray();
            return l;
        }

        private static byte[] Data(Info info, int at, List<Patch> patches)
        {
            var b = new List<byte>(Signature);
            b.Add(DataVersion);
            b.Add((byte)info.First);
            b.Add((byte)info.Check);
            b.Add((byte)(info.Native ? 1 : 0));
            b.AddRange(U16(at));
            b.Add((byte)patches.Count);
            foreach (var p in patches)
            {
                b.AddRange(U16(p.Offset));
                b.Add((byte)(p.Offset >> 16));
                b.Add((byte)p.Original.Length);
                // inverted in the F000 half, where the search for the previous-values code would find its copy
                b.AddRange(info.FarAt >= 0 ? p.Original.Select(x => (byte)~x) : p.Original);
            }
            return b.ToArray();
        }

        // What each patched site holds with the code at 'at'
        private static List<KeyValuePair<int, byte[]>> SiteBytes(Info info, int at)
        {
            var l = BuildCode(info, at, info.FarAt);
            var r = new List<KeyValuePair<int, byte[]>>();
            if (!info.Native)
            {
                r.Add(new KeyValuePair<int, byte[]>(info.LoadSite, Call(info.LoadSite, l.Load, 0xE8)));
                r.Add(new KeyValuePair<int, byte[]>(info.SaveSite, Call(info.SaveSite, l.Save, 0xE8)));
                r.Add(new KeyValuePair<int, byte[]>(info.OldSite, OldValues(info)));
            }
            r.Add(new KeyValuePair<int, byte[]>(info.SumSite, Call(info.SumSite, l.Sum, 0xE9)));
            return r;
        }

        // F5 rewritten (33 bytes, same length): an upper-bank item keeps the RAM copy's value (DX from the call before)
        private static byte[] OldValues(Info info)
        {
            int s = info.OldSite & 0xFFFF;
            var b = new List<byte> { 0x8A, 0x47, 0x08, 0x3C, 0x80, 0x73, 0x00 };    // mov al,[bx+8] / cmp al,80h / jae end
            b.AddRange(new byte[] { 0x98, 0x92, 0x8A, 0xC2 });                      // cbw / xchg ax,dx / mov al,dl
            b.Add(0xE8); b.AddRange(U16(info.OldRead - (s + b.Count + 2)));         // call read
            b.AddRange(new byte[] { 0x86, 0xC2, 0x40, 0xF6, 0x47, 0x0A, 0xFF, 0x74, 0x05 }); // xchg al,dl / inc ax / test byte [bx+0Ah],0FFh / je
            b.Add(0xE8); b.AddRange(U16(info.OldRead - (s + b.Count + 2)));         // call read
            b.AddRange(new byte[] { 0x8A, 0xF0, 0x23, 0x57, 0x09, 0xD3, 0xEA });   // mov dh,al / and dx,[bx+9] / shr dx,cl
            b[6] = (byte)(b.Count - 7);
            if (b.Count != 33) throw new InvalidOperationException("internal: previous-values code is " + b.Count + " bytes");
            return b.ToArray();
        }

        private static byte[] Call(int site, int target, byte op)
        {
            var b = new List<byte> { op };
            b.AddRange(U16((target - (site + 3)) & 0xFFFF));
            return b.ToArray();
        }

        // ------------------------------------------------------------------ guard code for the early hook / option ROM

        /// <summary>
        /// Straight-line code (EAX, EDX, ESI only, no stack) that sums First..Check-1 through ports 72h/73h and
        /// compares it with the checksum word; ends with "jne rel16" whose rel16 (last two bytes) the caller fills in.
        /// </summary>
        public static byte[] GuardNoStack(int first, int check)
        {
            var b = new List<byte> { 0x66, 0x31, 0xF6, 0xB2, (byte)first };         // xor esi,esi / mov dl,First
            int loop = b.Count;
            b.AddRange(new byte[] { 0x88, 0xD0, 0xE6, 0x72, 0xE4, 0x73, 0xB4, 0x00, 0x01, 0xC6, 0xFE, 0xC2, 0x80, 0xFA, (byte)check }); // mov al,dl / out / in / mov ah,0 / add si,ax / inc dl / cmp dl,Check
            b.Add(0x72); b.Add((byte)(loop - (b.Count + 1)));                       // jb loop
            b.AddRange(new byte[] { 0xB0, (byte)check, 0xE6, 0x72, 0xE4, 0x73, 0x88, 0xC4, 0xB0, (byte)(check + 1), 0xE6, 0x72, 0xE4, 0x73 }); // ax = [Check]:[Check+1]
            b.AddRange(new byte[] { 0x39, 0xF0, 0x0F, 0x85, 0x00, 0x00 });          // cmp ax,si / jne ...
            return b.ToArray();
        }

        /// <summary>16-bit sum of First..Check-1 and whether Check/Check+1 hold it (big-endian, like Award's own ranges).</summary>
        public static bool ChecksumOk(Func<int, byte> cmos, int first, int check)
        {
            int sum = 0;
            for (int i = first; i < check; i++) sum += cmos(i);
            return (ushort)sum == (ushort)(cmos(check) << 8 | cmos(check + 1));
        }

        public static void SetChecksum(byte[] cmos, int first, int check)
        {
            int sum = 0;
            for (int i = first; i < check; i++) sum += cmos[i];
            cmos[check] = (byte)(sum >> 8);
            cmos[check + 1] = (byte)sum;
        }

        // ------------------------------------------------------------------ emulator check

        private sealed class Bus : IX86Bus
        {
            public byte[] Cmos = new byte[256];
            public int Index = -1;
            public bool Upper;
            public string Bad;
            public List<int> Written = new List<int>();

            public uint PortIn(ushort port, int size)
            {
                if (port == 0x73 && Upper && Index >= 0) return Cmos[Index];
                if (port == 0x71 && !Upper && Index >= 0) return Cmos[Index & 0x7F];
                Bad = Bad ?? string.Format("read port {0:X}h", port);
                return 0;
            }

            public void PortOut(ushort port, int size, uint value)
            {
                if (port == 0x72) { Index = (byte)value; Upper = true; }
                else if (port == 0x70) { Index = (byte)value; Upper = false; }
                else if (port == 0x73 && Upper && Index >= 0) { Cmos[Index] = (byte)value; Written.Add(Index); }
                else Bad = Bad ?? string.Format("wrote port {0:X}h", port);
            }

            public bool HandleInterrupt(X86Cpu cpu, byte vector) { Bad = Bad ?? "interrupt"; return false; }
        }

        private const ushort StackSeg = 0x1000, BpBase = 0x1000;

        private static X86Cpu NewCpu(byte[] sys, ushort seg, Bus bus, Random rnd)
        {
            var cpu = new X86Cpu { Bus = bus };
            cpu.Load(0xE000, 0, sys.Take(0x20000).ToArray());
            for (int r = 0; r < 8; r++) cpu.R[r] = (uint)rnd.Next(0x10000);
            cpu.S[X86Cpu.CS] = seg;
            cpu.S[X86Cpu.SS] = StackSeg;
            cpu.R[4] = 0xFF00;
            cpu.R[5] = BpBase;
            for (int i = 0; i < 0x100; i++) cpu.WriteMem(X86Cpu.SS, (uint)(BpBase + i), 8, (uint)rnd.Next(256));
            return cpu;
        }

        private static bool RunTo(X86Cpu cpu, params int[] stops)
        {
            ushort cs = cpu.S[X86Cpu.CS];
            for (int n = 0; n < 100000; n++)
            {
                if (cpu.S[X86Cpu.CS] == cs && stops.Contains((int)(cpu.Ip & 0xFFFF))) return true;
                cpu.Step();
            }
            return false;
        }

        private static byte Ram(X86Cpu cpu, int i) { return (byte)cpu.ReadMem(X86Cpu.SS, (uint)(BpBase + i), 8); }

        /// <summary>Runs each piece with random CMOS and RAM (300 cases each). Returns null when all pass.</summary>
        private static string Check(byte[] sys, Info info, List<string> log)
        {
            var rnd = new Random(7);
            int cases = 0;
            string fail = null;
            Action<string> bad = s => { if (fail == null) fail = s; };

            for (int t = 0; t < 300 && fail == null; t++)
            {
                if (!info.Native)
                {
                    // load: call at the site, back at site+3 with the replaced push done, SI=80h, AX kept
                    var bus = new Bus();
                    rnd.NextBytes(bus.Cmos);
                    var cpu = NewCpu(sys, 0xE000, bus, rnd);
                    byte[] ram0 = Enumerable.Range(0, 256).Select(i => Ram(cpu, i)).ToArray();
                    ushort ax = cpu.AX, sp = cpu.SP;
                    cpu.Ip = (uint)info.LoadSite;
                    try
                    {
                        if (!RunTo(cpu, info.LoadSite + 3)) bad("load: did not return");
                        else if (bus.Bad != null) bad("load: " + bus.Bad);
                        else if (cpu.SP != sp - 2 || cpu.ReadMem(X86Cpu.SS, cpu.SP, 16) != info.LoadPush) bad("load: the replaced push is wrong");
                        else if (cpu.SI != 0x80 || cpu.AX != ax || cpu.BP != BpBase) bad("load: SI, AX or BP wrong");
                        else
                            for (int i = 0; i < 256; i++)
                            {
                                byte want = i >= info.First && i <= info.Check + 1 ? bus.Cmos[i] : ram0[i];
                                if (Ram(cpu, i) != want) { bad(string.Format("load: RAM copy byte {0:X2}h wrong", i)); break; }
                            }
                    }
                    catch (EmuFault ex) { bad("load: " + ex.Message); }

                    // save: stub calls the stock writer (made a ret here), then writes the range
                    bus = new Bus();
                    rnd.NextBytes(bus.Cmos);
                    byte[] cm0 = (byte[])bus.Cmos.Clone();
                    var copy = (byte[])sys.Clone();
                    copy[info.SaveCall] = 0xC3;
                    cpu = NewCpu(copy, 0xE000, bus, rnd);
                    sp = cpu.SP;
                    cpu.Ip = (uint)info.SaveSite;
                    try
                    {
                        if (!RunTo(cpu, info.SaveSite + 3)) bad("save: did not return");
                        else if (bus.Bad != null) bad("save: " + bus.Bad);
                        else if (cpu.SP != sp || cpu.BP != BpBase) bad("save: stack or BP wrong");
                        else
                            for (int i = 0; i < 256; i++)
                            {
                                byte want = i >= info.First && i <= info.Check + 1 ? Ram(cpu, i) : cm0[i];
                                if (bus.Cmos[i] != want) { bad(string.Format("save: CMOS {0:X2}h wrong", i)); break; }
                            }
                    }
                    catch (EmuFault ex) { bad("save: " + ex.Message); }

                    // F5: lower items read CMOS (both bytes for a word mask), upper ones keep DX
                    bus = new Bus();
                    rnd.NextBytes(bus.Cmos);
                    cpu = NewCpu(sys, 0xF000, bus, rnd);
                    int idx = rnd.Next(2) == 0 ? rnd.Next(0x10, 0x7F) : rnd.Next(info.First, info.Check);
                    ushort mask = rnd.Next(3) == 0 ? (ushort)0x0FF0 : (ushort)(0x0F << rnd.Next(5));
                    int sh = 0;
                    while (((mask >> sh) & 1) == 0) sh++;
                    cpu.S[X86Cpu.DS] = 0x2000;
                    cpu.R[3] = 0x0100;
                    cpu.WriteMem(X86Cpu.DS, 0x108, 8, (uint)idx);
                    cpu.WriteMem(X86Cpu.DS, 0x109, 16, mask);
                    cpu.R[1] = (uint)sh;
                    ushort dx0 = cpu.DX;
                    cpu.Ip = (uint)(info.OldSite & 0xFFFF);
                    try
                    {
                        int end = (info.OldSite & 0xFFFF) + 33;
                        if (!RunTo(cpu, end)) bad("previous values: did not finish");
                        else if (bus.Bad != null) bad("previous values: " + bus.Bad);
                        else
                        {
                            int want = idx >= 0x80 ? dx0 : ((bus.Cmos[idx] | (mask > 0xFF ? bus.Cmos[idx + 1] << 8 : 0)) & mask) >> sh;
                            if (cpu.DX != want) bad(string.Format("previous values: DX {0:X4}h, expected {1:X4}h (index {2:X2}h)", cpu.DX, want, idx));
                            else if (cpu.BX != 0x100 || cpu.CX != sh) bad("previous values: BX or CX changed");
                        }
                    }
                    catch (EmuFault ex) { bad("previous values: " + ex.Message); }
                }

                // checksum: di=0 stores, di=1 compares; ends at the stock end or failure path
                for (int di = 0; di < 2; di++)
                {
                    var bus = new Bus();
                    var cpu = NewCpu(sys, 0xE000, bus, rnd);
                    cpu.R[7] = (uint)di;
                    if (di == 1 && rnd.Next(2) == 0)
                    {
                        var ram = Enumerable.Range(0, 256).Select(i => Ram(cpu, i)).ToArray();
                        SetChecksum(ram, info.First, info.Check);
                        cpu.WriteMem(X86Cpu.SS, (uint)(BpBase + info.Check), 8, ram[info.Check]);
                        cpu.WriteMem(X86Cpu.SS, (uint)(BpBase + info.Check + 1), 8, ram[info.Check + 1]);
                    }
                    bool okBefore = ChecksumOk(i => Ram(cpu, i), info.First, info.Check);
                    ushort sp = cpu.SP, si = cpu.SI;
                    cpu.Ip = (uint)info.SumSite;
                    try
                    {
                        if (!RunTo(cpu, info.SumEnd, info.SumFail)) bad("checksum: did not finish");
                        else if (bus.Bad != null) bad("checksum: " + bus.Bad);
                        else
                        {
                            bool atEnd = (cpu.Ip & 0xFFFF) == info.SumEnd;
                            bool sumOk = ChecksumOk(i => Ram(cpu, i), info.First, info.Check);
                            if (di == 0 && (!atEnd || !sumOk)) bad("checksum: store did not set the sum");
                            else if (di == 1 && atEnd != okBefore) bad("checksum: compare gave the wrong result");
                            else if (atEnd && (cpu.SP != sp || cpu.SI != si)) bad("checksum: stack or SI wrong at the end");
                            else if (!atEnd && (cpu.SP != sp - 2 || cpu.ReadMem(X86Cpu.SS, cpu.SP, 16) != si)) bad("checksum: failure path stack wrong");
                        }
                    }
                    catch (EmuFault ex) { bad("checksum: " + ex.Message); }
                }
                cases++;
            }
            log.Add(string.Format("Upper CMOS bank check: {0} emulated cases, {1}", cases, fail == null ? "0 failures" : "failed"));
            return fail;
        }

        // ------------------------------------------------------------------ helpers

        private static byte[] U16(int v) { return new[] { (byte)v, (byte)(v >> 8) }; }

        private static ushort W(byte[] d, int o) { return (ushort)(d[o] | d[o + 1] << 8); }

        private static bool Matches(byte[] d, int o, byte[] pat)
        {
            if (o < 0 || o + pat.Length > d.Length) return false;
            for (int i = 0; i < pat.Length; i++) if (d[o + i] != pat[i]) return false;
            return true;
        }

        private static int Find(byte[] d, int from, int to, int[] pat)
        {
            for (int i = Math.Max(0, from); i + pat.Length <= Math.Min(to, d.Length); i++)
            {
                int j = 0;
                while (j < pat.Length && (pat[j] < 0 || d[i + j] == pat[j])) j++;
                if (j == pat.Length) return i;
            }
            return -1;
        }
    }
}
