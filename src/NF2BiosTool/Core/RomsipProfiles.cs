using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Whole-table ROMSIP profiles picked in BIOS Setup.
    ///
    /// Award nForce2 BIOSes keep their ROMSIP tables in the system module as a source library. On Save &amp; Exit a check
    /// routine compares CPU Interface and the FSB item with the RTC values and the live flash slot's clock row (08h-0Fh);
    /// on a change it sets AA55h in upper CMOS FAh/FBh. The next POST reads the top flash bank into 3000:0, picks a
    /// table, saves a few dwords of the slot (08h-0Fh, 50h-57h, more on ASUS/MSI), copies the table over the slot with
    /// rep movsb, puts the saved dwords back, writes the bank back and resets.
    ///
    /// This adds up to 15 imported tables (profiles) and one setup field (CMOS index/mask): 0 = Auto (the BIOS's own
    /// choice), 1..n = profile n. Two hooks in the system module's E000 half:
    ///  - copy hook (POST, at "push di / mov ecx,100h" before the rep movsb): with a profile selected it reads the
    ///    profile from flash straight into the slot buffer and points DS:SI at it, so the copy is a no-op and Award's own
    ///    save/restore of the board's kept dwords and its flash write and reset do the rest;
    ///  - check hook (Save &amp; Exit, at the check routine's end): hashes the live slot in 32-byte chunks (the same read the
    ///    stock check does, into 3000:0000-001F) without the kept dwords, and sets Award's own flag when the slot does not
    ///    hold the selected profile, or once when returning from a committed profile to Auto.
    /// The profiles live in the zero padding of the top flash bank (records "$RSR" + label + table, 120h bytes each, never
    /// adjacent tables), read with the BIOS's own flash read routine. The code and data block "$RSP" sits in the FFh
    /// padding at the end of the E000 half, like the upper CMOS block. Where that is too small (DFI N24LDB24) it goes into the
    /// zeros below E000:8000h: both hooks run before Award can give that space to option ROMs (the flash update early in POST,
    /// Save &amp; Exit from Setup), as the current values on the Setup pages do.
    ///
    /// MSI K7N2 Delta-L and Delta-ILSR (7.x) have no flag and no update in POST: their check calls the update routine itself, before the
    /// reset (Info.Direct). The hooks are the same, "set Award's own flag" is then "run Award's own update".
    ///
    /// 256 KB images (ASUS A7N8X 1010, ECS, Shuttle AN35N, MSI K7N2 5.x, Gigabyte 7N400-L1; Info.Small): the same routines, but the flash read
    /// takes a plain address, and the update covers the first A000h bytes of the bank only, corrects the two checksums at 9FFEh for the table
    /// it changed and writes one or two parts of it back. All of that stays Award's. The bank has no zero padding there, so the
    /// records lie at the end of the BPL area, as on EPoX.
    ///
    /// With settings that target the ROMSIP table the block is written in another form, see RomsipOverrides.cs.
    /// </summary>
    public static partial class RomsipProfiles
    {
        public const int RecordSize = 0x120;
        public const int LabelMax = 26;
        public const int MaxProfiles = 15;
        private const int BankReserveTop = 0x4000;   // keep away from the 16 KB below the top bank's end (boot block, hooks)
        private static readonly byte[] BlockSig = Encoding.ASCII.GetBytes("$RSP");
        private static readonly byte[] RecordSig = Encoding.ASCII.GetBytes("$RSR");
        private const byte Version = 3;
        private const int UpperHalf = 0x8000, LowerMin = 0x1000, LowerMargin = 0x40;     // the zeros below E000:8000h

        public enum HookState { Unsupported, Ready, Applied }

        public sealed class Profile
        {
            public string Label { get; set; } = "";
            public byte[] Table { get; set; }
            // One-based value before editing, used to follow defaults across moves and renames.
            public int OriginalValue { get; set; }
            public Profile Clone() { return new Profile { Label = Label, Table = (byte[])Table.Clone(), OriginalValue = OriginalValue }; }
        }

        /// <summary>One "push di / mov ecx,100h / rep movsb" table copy and the update routine around it.</summary>
        public sealed class CopyPoint
        {
            public int Site, UpdateStart, AfterCopy;
            public List<int> Kept = new List<int>();
            public byte[] Original;
            public bool Patched;
            /// <summary>The update of a 256 KB image, see Info.Small.</summary>
            public bool Small;
        }

        public sealed class Info
        {
            public HookState State;
            public string Reason;
            /// <summary>The flash read routine takes the bank only for a target below 1000h (MSI, ASUS, see FlashReader).</summary>
            public bool LowTarget;
            /// <summary>Hook code of an older version on such a board: it reads the profile 7 bytes off. Saving the image replaces it.</summary>
            public bool Shifted;
            /// <summary>The flash read routine counts dwords, not bytes (Chaintech 7NJS, MSI 7.0, Gigabyte).</summary>
            public bool Dwords;
            /// <summary>Hook code of an older version on such a board: it reads four times too much, over what follows the table. Saving the image replaces it.</summary>
            public bool TooLong;
            /// <summary>Hook code that has to be replaced, and why.</summary>
            public bool Outdated { get { return Shifted || TooLong; } }
            internal string OutdatedText { get { return TooLong ? "reads four times too much and overwrites what follows the profile table in the flash chip" : "reads the profile tables 7 bytes off"; } }
            internal bool CountsDwords { get { return Dwords && !TooLong; } }
            /// <summary>FlagFn is the update routine itself: Save &amp; Exit writes the table, not the next POST.</summary>
            public bool Direct;
            /// <summary>A 256 KB image: plain flash addresses, an update of A000h bytes, the records behind the BPL.</summary>
            public bool Small;
            /// <summary>Direct or Small: the flash write routine the update ends with.</summary>
            internal int WriteFn = -1;
            public int CheckEntry = -1, CheckSite = -1, FlagFn = -1, SlotVar = -1, ReadFn = -1;
            /// <summary>Every table copy into the slot buffer; [0] follows the Save &amp; Exit check (the update it flags).</summary>
            public List<CopyPoint> Copies = new List<CopyPoint>();
            public int UpdateStart { get { return Copies.Count > 0 ? Copies[0].UpdateStart : -1; } }
            public int CopySite { get { return Copies.Count > 0 ? Copies[0].Site : -1; } }
            public int AfterCopy { get { return Copies.Count > 0 ? Copies[0].AfterCopy : -1; } }
            public List<int> Kept = new List<int>();          // byte offsets of the dwords Award keeps from the slot
            public int PadStart = -1, PadEnd = -1;            // free FFh room at the end of E000 (sys offsets)
            public int RawStart = -1, RawEnd = -1;            // free zero room in the image's top bank (image offsets)
            public bool InvalidHook, Legacy, RequiresSelector;
            internal byte Format = Version;
            internal int CustomMask;
            internal byte[] Overrides;                        // table settings (RomsipOverrides.cs), null = none
            internal int StockAt, StockCount;                 // the BIOS's own tables, set with Overrides
            public int Block = -1, BlockLength;
            public int CmosIndex = -1, CmosMask;
            public int RawBase = -1;
            public List<Profile> Profiles = new List<Profile>();
            public byte[] OriginalCheck;

            /// <summary>An EPoX BIOS (RomsipEpox.cs): the hook is made when the image is packed, the records here are all there is of it.</summary>
            internal EpoxSite Epox;

            /// <summary>An AMI image: RomsipAmi stores the tables, a setting of the setup chooses one.</summary>
            public bool Ami;
            /// <summary>Characters of a label that fit.</summary>
            public int LongestLabel = LabelMax;

            public bool Supported { get { return State != HookState.Unsupported; } }
            public int Capacity { get { return Ami ? RomsipAmi.MaxProfiles : RawStart < 0 ? 0 : Math.Min(MaxProfiles, (RawEnd - RawStart) / RecordSize); } }

            public string Sites { get { return string.Join(", ", Copies.Select(c => c.Site.ToString("X4"))); } }

            public string KeptText
            {
                get { return string.Join(", ", Kept.Select(k => string.Format("{0:X2}-{1:X2}h", k, k + 3))); }
            }

            public string Describe()
            {
                switch (State)
                {
                    case HookState.Applied:
                        if (Epox != null) return string.Format("{0} profile(s) on CMOS {1:X2}h mask {2:X2}h (0 = Auto); EPoX hook in awardext.rom, called from E000:{3:X4} and E000:{4:X4}; kept from the slot: {5}",
                            Profiles.Count, CmosIndex, CmosMask, Epox.Copy, Epox.Check, KeptText);
                        if (Legacy) return "Older ROMSIP hook. Reapply or remove profiles before saving to prevent repeated flash updates.";
                        if (Outdated) return "Older ROMSIP hook. On this board it " + OutdatedText + ". Saving the image repairs it.";
                        return string.Format("{0} profile(s) on CMOS {1:X2}h mask {2:X2}h (0 = Auto); copy hook{3} E000:{4}, check hook E000:{5:X4}; kept from the slot: {6}",
                            Profiles.Count, CmosIndex, CmosMask, Copies.Count > 1 ? "s" : "", Sites, CheckSite, KeptText);
                    case HookState.Ready:
                        if (Epox != null) return string.Format("Ready: room for {0} profiles; EPoX hook in awardext.rom, called from E000:{1:X4} and E000:{2:X4}; kept from the slot: {3}",
                            Capacity, Epox.Copy, Epox.Check, KeptText);
                        return string.Format("Ready: room for {0} profiles; copy E000:{1}, check E000:{2:X4}; kept from the slot: {3}",
                            Capacity, Sites, CheckSite, KeptText);
                    default:
                        return "Not available: " + Reason;
                }
            }
        }

        // ------------------------------------------------------------------ detection

        /// <summary>sys: the 128 KB system module; image: the whole flash image (profiles live in its top bank).</summary>
        // The aligned block survives damage to the dispatch or copy instructions.
        internal static bool ManualField(byte[] sys, out int index, out int mask)
        {
            int block = FindBlock(sys);
            index = block < 0 ? -1 : sys[block + DIdx];
            mask = block < 0 ? 0 : sys[block + DMask];
            return block >= 0 && sys[block + DBound] == 0;
        }

        private static int FindBlock(byte[] sys)
        {
            if (sys != null && sys.Length >= 0x10000)
                for (int b = 0x10000 - DSiteList; b >= LowerMin; b -= 16)
                    if (sys[b] == BlockSig[0] && Matches(sys, b, BlockSig) &&
                        sys[b + DCount] > 0 && sys[b + DCount] <= MaxProfiles &&
                        sys[b + DSites] > 0 && sys[b + DSites] <= 4 &&
                        sys[b + 4] >= 1 && sys[b + 4] <= OverrideVersion) return b;
            return -1;
        }

        public static Info Detect(byte[] sys, byte[] image) { return Detect(sys, image, -1, 0); }

        /// <summary>hole, holeLength: where a hook was that has just been taken out. Other code can sit after it, so its room is not at the end.</summary>
        private static Info Detect(byte[] sys, byte[] image, int hole, int holeLength)
        {
            var info = DetectCore(sys, image, hole, holeLength);
            if (info.State != HookState.Applied && FindBlock(sys) >= 0)
            {
                info.InvalidHook = true;
                info.State = HookState.Unsupported;
                info.Reason = "The ROMSIP profile hook and flash records do not match.";
            }
            if (info.State == HookState.Unsupported && !info.InvalidHook && info.Copies.Count == 0)
            {
                var reader = FlashReader.Find(sys);
                if (reader != null && !reader.Common)
                {
                    string reason;
                    var epox = FindEpox(sys, out reason);
                    if (epox != null) return DetectEpox(sys, image, new Info { State = HookState.Unsupported }, epox);
                    info.Reason = reason;
                }
            }
            return info;
        }

        private static Info DetectCore(byte[] sys, byte[] image, int hole, int holeLength)
        {
            var info = new Info { State = HookState.Unsupported };
            if (sys == null || sys.Length < 0x20000) { info.Reason = "needs the 128 KB system BIOS"; return info; }
            if (image == null || image.Length < 0x40000) { info.Reason = "needs the flash image"; return info; }

            // Table copies: (push dword es:[di+k])* / push di / mov ecx,100h / rep movsb / pop di / (pop dword es:[di+k])*,
            // or the same with "E9 rel16 90 90 90 90" in place of "push di / mov ecx,100h" once hooked
            int[] plain = { 0x57, 0x66, 0xB9, 0x00, 0x01, 0x00, 0x00, 0xF3, 0xA4, 0x5F };
            int[] hooked = { 0xE9, -1, -1, 0x90, 0x90, 0x90, 0x90, 0xF3, 0xA4, 0x5F };
            int[] readBank = { 0x68, 0x00, 0x30, 0x07, 0x66, 0x33, 0xFF, 0x6A, 0x00, 0x1F, 0x66, 0xBE, 0x07, 0x00, 0xFF, 0xFF, 0x66, 0xB9, 0xFF, 0xFF, 0x00, 0x00 };
            int[] readSmall = { 0x68, 0x00, 0x30, 0x07, 0x66, 0x33, 0xFF, 0x6A, 0x00, 0x1F, 0x66, 0xBE, 0x00, 0x00, 0xFF, 0xFF, 0x66, 0xB9, 0x00, 0xA0, 0x00, 0x00 };
            bool small = image.Length == 0x40000;
            var copies = new List<CopyPoint>();
            for (int i = 0; i + 10 <= 0x10000; i++)
            {
                bool isPlain = Match(sys, i, plain), isHooked = !isPlain && Match(sys, i, hooked);
                if (!isPlain && !isHooked) continue;
                var cp = ParseCopy(sys, i, isHooked);
                if (cp == null) continue;
                cp.UpdateStart = FindLast(sys, Math.Max(0, i - 0x200), i, small ? readSmall : readBank);
                if (cp.UpdateStart < 0) continue;
                cp.Small = small;
                copies.Add(cp);
            }
            if (copies.Count == 0) { info.Reason = "the ROMSIP copy (push di / mov ecx,100h / rep movsb) was not found"; return info; }

            info.FlagFn = Find(sys, 0, 0x10000, new[] { 0xB0, 0xFA, 0xB4, 0xAA, 0xE8, -1, -1, 0xB0, 0xFB, 0xB4, 0x55, 0xE8, -1, -1, 0xC3 });
            bool direct = info.FlagFn < 0;

            // The primary copy is the one whose update routine follows the Save & Exit check
            CopyPoint primary = null;
            foreach (var cp in copies)
            {
                int entry = FindLast(sys, Math.Max(0, cp.UpdateStart - 0x200), cp.UpdateStart, new[] { 0x1E, 0x06, 0x66, 0x60, 0xBE });
                if (entry < 0) continue;
                int site = -1;
                for (int i = entry; i + 8 <= cp.UpdateStart; i++)
                {
                    int to = sys[i] == 0xE8 ? (i + 3 + (short)W(sys, i + 1)) & 0xFFFF : -1;
                    // without the flag: the start of the update (mov dx,4002h / in ax,dx / and ax,0FEFFh / out dx,ax), before its bank read
                    bool call = to >= 0 && (direct ? to < cp.UpdateStart && to >= cp.UpdateStart - 0x60 && Match(sys, to, UpdateHead) : to == info.FlagFn);
                    if (call && sys[i + 3] == 0x66 && sys[i + 4] == 0x61 && sys[i + 5] == 0x07 && sys[i + 6] == 0x1F && sys[i + 7] == 0xC3) { site = i + 3; break; }
                    if (call && sys[i + 3] == 0xE9 && sys[i + 6] == 0x1F && sys[i + 7] == 0xC3) { site = i + 3; break; }
                }
                if (site < 0) continue;
                if (cp.Small)
                {
                    info.WriteFn = SmallWriteFn(sys, cp.AfterCopy);
                    if (info.WriteFn < 0) continue;
                    info.Small = true;
                }
                if (direct)
                {
                    // push 3000h / pop ds / mov esi,FFFF0000h / push 0 / pop es / mov edi,FFFF0007h / mov ecx,0FFFFh / call write
                    if (!cp.Small)
                    {
                        if (!Match(sys, cp.AfterCopy, BankWrite)) continue;
                        info.WriteFn = W(sys, cp.AfterCopy + 30);
                    }
                    info.FlagFn = (site + (short)W(sys, site - 2)) & 0xFFFF;
                    info.Direct = true;
                }
                primary = cp;
                info.CheckEntry = entry;
                info.CheckSite = site;
                break;
            }
            if (primary == null && direct) { info.Reason = "the update flag routine (CMOS FAh/FBh = AA55h) was not found"; return info; }
            if (primary == null) { info.Reason = "the Save & Exit check before the ROMSIP update was not found"; return info; }
            info.Kept = primary.Kept;
            info.Copies.Add(primary);
            // other updates (AN7: the uGuru path) get the same hook when they keep the same slot fields
            foreach (var cp in copies)
                if (cp != primary && cp.Kept.SequenceEqual(primary.Kept) && cp.Patched == primary.Patched) info.Copies.Add(cp);

            int sv = Find(sys, info.CheckEntry, info.CheckSite, new[] { 0xBB, -1, -1, 0x2E, 0x66, 0x8B, 0x37 });
            int su = Find(sys, primary.UpdateStart, primary.Site, new[] { 0xBB, -1, -1, 0x2E, 0x66, 0x8B, 0x3F });
            if (sv < 0 || su < 0 || W(sys, sv + 1) != W(sys, su + 1)) { info.Reason = "the live slot pointer was not found"; return info; }
            info.SlotVar = W(sys, sv + 1);
            int[] readCall = { 0x66, 0x33, 0xFF, 0x0E, 0x68, -1, -1, 0x68, -1, -1, 0xEA, 0x00, 0x80, 0x00, 0xE0 };
            int rf = Find(sys, info.CheckEntry, info.CheckSite, new[] { 0x66, 0xB9, 0x20, 0x00, 0x00, 0x00 }.Concat(readCall).ToArray()) + 6;
            if (rf < 6) rf = Find(sys, info.CheckEntry, info.CheckSite, new[] { 0xB9, 0x20, 0x00 }.Concat(readCall).ToArray()) + 3;     // mov cx (Chaintech 7NJS 0414)
            if (rf < 3) { info.Reason = "the flash read call in the check was not found"; return info; }
            info.ReadFn = W(sys, rf + 8);
            info.LowTarget = !info.Small && FlashReader.BankedOnlyBelow1000(sys, info.ReadFn);
            var reader = FlashReader.Find(sys);
            bool known = reader != null && reader.Address == info.ReadFn;
            info.Dwords = known && reader.Dwords;
            if (info.Small ? !known || reader.Banked : known && !reader.Banked) { info.Reason = "the flash read routine takes other arguments than the hook code uses"; return info; }

            int e = MultiplierPost.PaddingEnd(sys);
            while (e > 0x8000 && sys[e - 1] == 0xFF) e--;
            info.PadStart = (e + 0x10 + 15) & ~15;
            info.PadEnd = 0x10000 - 0x10;
            if (hole >= UpperHalf)
            {
                int end = hole;
                while (end < info.PadEnd && sys[end] == 0xFF) end++;
                if (end < info.PadEnd) end = Math.Max(hole + holeLength, end - 0x10);
                if (end - hole > info.PadEnd - info.PadStart) { info.PadStart = hole; info.PadEnd = end; }
            }
            if (!primary.Patched) FindRoomBetweenHooks(sys, info);

            if (primary.Patched)
            {
                int target = (primary.Site + 3 + (short)W(sys, primary.Site + 1)) & 0xFFFF;
                if (!ReadBlock(sys, image, info, target))
                {
                    info.InvalidHook = true;
                    info.Reason = "The ROMSIP profile hook and flash records do not match.";
                    return info;
                }
                info.State = HookState.Applied;
            }
            else
            {
                if (sys[info.CheckSite] != 0x66) { info.Reason = "the check routine is already patched by something else"; return info; }
                info.State = HookState.Ready;
                info.OriginalCheck = Sub(sys, info.CheckSite, 3);
                foreach (var cp in info.Copies) cp.Original = Sub(sys, cp.Site, 7);
            }
            if (info.Small) FindEpoxRoom(image, info);
            else FindRawRoom(image, info);
            if (info.State == HookState.Ready && info.Capacity < 1)
            {
                info.State = HookState.Unsupported;
                info.Reason = info.Small ? "no free room behind the BPL for the profiles" : "no free room in the top flash bank for the profiles";
            }
            if (info.State == HookState.Ready && info.PadEnd - info.PadStart < CodeSize(1, info.Copies.Count) &&
                !UseLowerRoom(sys, info, CodeSize(1, info.Copies.Count)))
            {
                info.State = HookState.Unsupported;
                info.Reason = "no free room in the E000 half for the hook code";
            }
            return info;
        }

        /// <summary>
        /// Taking the profiles out leaves their room in front of code that was added after them: the splash screen switch, the late
        /// register writes, the upper CMOS code, the extension's defaults. Uses that room when it is larger than what is free at the end. Only code of this
        /// tool is stepped over, FFh bytes further down can belong to the BIOS.
        /// </summary>
        private static void FindRoomBetweenHooks(byte[] sys, Info info)
        {
            var hooks = new List<Tuple<int, int>>();       // start, end
            var splash = SplashLogo.Detect(sys);
            if (splash.HasGate) hooks.Add(Tuple.Create(splash.Stub, splash.StubEnd));
            var late = LateHook.Detect(sys);
            if (late.State == LateHook.HookState.Applied && late.Relocated) hooks.Add(Tuple.Create(late.CodeBegin, late.Stub + late.Length));
            var upper = UpperCmos.Detect(sys);
            if (upper.Applied && upper.Block >= 0x8000) hooks.Add(Tuple.Create(upper.Block, upper.Block + upper.BlockLength));
            var defaults = DefaultsRoutine.Find(sys);
            if (defaults != null && defaults.Far) hooks.Add(Tuple.Create(defaults.At, defaults.At + defaults.Length));

            int e = MultiplierPost.PaddingEnd(sys);
            while (true)
            {
                while (e > 0x8000 && sys[e - 1] == 0xFF) e--;
                // a hook can end with FFh bytes of its own
                var hook = hooks.FirstOrDefault(h => h.Item1 < e && e <= h.Item2);
                if (hook == null) return;
                int end = hook.Item1 - 0x10;
                e = hook.Item1;
                int used = e;
                while (used > 0x8000 && sys[used - 1] == 0xFF) used--;
                int start = (used + 0x10 + 15) & ~15;
                if (end - start > info.PadEnd - info.PadStart) { info.PadStart = start; info.PadEnd = end; }
            }
        }

        /// <summary>
        /// Takes the zeros below E000:8000h as room for the hook code when it has at least that many bytes there. It goes to the start
        /// of the largest run, so what is left stays in one piece for the current values and the list of the late writes.
        /// </summary>
        private static bool UseLowerRoom(byte[] sys, Info info, int size)
        {
            int from = -1, to = -1;
            for (int i = LowerMin; i < UpperHalf; i++)
            {
                if (sys[i] != 0) continue;
                int start = i;
                while (i < UpperHalf && sys[i] == 0) i++;
                if (i - start > to - from) { from = start; to = i; }
            }
            if (from < 0) return false;
            from = (from + LowerMargin + 15) & ~15;
            to -= LowerMargin;
            if (to - from < size) return false;
            info.PadStart = from;
            info.PadEnd = to;
            return true;
        }

        private static readonly int[] BankWrite =
        {
            0x68, 0x00, 0x30, 0x1F, 0x66, 0xBE, 0x00, 0x00, 0xFF, 0xFF, 0x6A, 0x00, 0x07, 0x66, 0xBF, 0x07, 0x00, 0xFF, 0xFF,
            0x66, 0xB9, 0xFF, 0xFF, 0x00, 0x00, 0x0E, 0x68, -1, -1, 0x68, -1, -1, 0xEA, 0x00, 0x80, 0x00, 0xE0
        };
        // The write routine of a 256 KB update: both parts of the bank go through push cs / push ret / push write / jmp gate, nothing else does.
        private static int SmallWriteFn(byte[] sys, int from)
        {
            int[] call = { 0x0E, 0x68, -1, -1, 0x68, -1, -1, 0xEA, 0x00, 0x80, 0x00, 0xE0 };
            int first = Find(sys, from, from + 0xE0, call);
            int second = first < 0 ? -1 : Find(sys, first + 1, from + 0xE0, call);
            return second >= 0 && W(sys, first + 5) == W(sys, second + 5) ? W(sys, first + 5) : -1;
        }

        /// <summary>The records of a 256 KB image with the hook in its system BIOS (Info.Small); empty when there are none.</summary>
        internal static void SmallRecordRange(byte[] image, out int start, out int length)
        {
            start = -1;
            length = 0;
            if (image == null || image.Length != 0x40000 || FindEpoxRecords(image) >= 0) return;
            for (int p = image.Length - 0x10000; p < image.Length - BankReserveTop - RecordSize && start < 0; p += 16)
                if (image[p] == RecordSig[0] && Matches(image, p, RecordSig) && image[p + 4] == 1 && Romsip.IsTableAt(image, p + 0x20)) start = p;
            if (start < 0) return;
            for (int n = 1; n <= MaxProfiles && Matches(image, start + length, RecordSig) && image[start + length + 4] == n; n++) length += RecordSize;
        }

        /// <summary>The bytes the room of those records is filled with: they never reach its end.</summary>
        internal static byte SmallFill(byte[] image)
        {
            int start, length;
            SmallRecordRange(image, out start, out length);
            return image[start + length];
        }

        private static readonly int[] UpdateHead = { 0xBA, 0x02, 0x40, 0xED, 0x25, 0xFF, 0xFE, 0xEF };

        private static CopyPoint ParseCopy(byte[] sys, int copy, bool hooked)
        {
            var cp = new CopyPoint { Site = copy, Patched = hooked };
            int p = copy;
            var kept = new List<int>();
            while (p >= 5 && sys[p - 5] == 0x26 && sys[p - 4] == 0x66 && sys[p - 3] == 0xFF && sys[p - 2] == 0x75) { kept.Add(sys[p - 1]); p -= 5; }
            if (kept.Count == 0 || kept.Any(k => (k & 3) != 0 || k > 0xFC)) return null;
            kept.Reverse();
            int q = copy + 10;
            for (int i = kept.Count - 1; i >= 0; i--)
            {
                if (!(sys[q] == 0x26 && sys[q + 1] == 0x66 && sys[q + 2] == 0x8F && sys[q + 3] == 0x45 && sys[q + 4] == kept[i])) return null;
                q += 5;
            }
            cp.Kept = kept.OrderBy(k => k).ToList();
            cp.AfterCopy = q;
            return cp;
        }

        private static bool Match(byte[] d, int i, int[] pat)
        {
            if (i < 0 || i + pat.Length > d.Length) return false;
            for (int j = 0; j < pat.Length; j++) if (pat[j] >= 0 && d[i + j] != pat[j]) return false;
            return true;
        }

        private static void FindRawRoom(byte[] image, Info info)
        {
            int bank = image.Length - 0x10000, top = image.Length - BankReserveTop;
            int bestS = -1, bestL = 0;
            int i = bank;
            while (i < top)
            {
                if (image[i] != 0 && !(info.RawBase >= 0 && i >= info.RawBase && i < info.RawBase + info.Profiles.Count * RecordSize)) { i++; continue; }
                int s = i;
                while (i < top && (image[i] == 0 || (info.RawBase >= 0 && i >= info.RawBase && i < info.RawBase + info.Profiles.Count * RecordSize))) i++;
                if (i - s > bestL) { bestL = i - s; bestS = s; }
            }
            if (bestS < 0) return;
            info.RawStart = (bestS + 0x40 + 0xFF) & ~0xFF;
            info.RawEnd = (bestS + bestL - 0x40) & ~0xF;
            if (info.RawEnd <= info.RawStart) info.RawStart = info.RawEnd = -1;
        }

        // Data block layout (offsets from the block)
        // 00 "$RSP", 04 version, 05 CMOS index, 06 mask, 07 shift, 08 profiles n, 09 copy sites s, 0A slot pointer variable,
        // 0C flash read routine (F000), 0E flag routine, 10 check site, 14 raw base (image offset), 18 original check bytes,
        // 22 kept-dword bitmap (8 bytes), 2A block length, 30 sites (s x [site, 7 original bytes]), then n flash pointers,
        // n hashes, the check hook's and each copy hook's block offset, code.
        private const int DIdx = 5, DMask = 6, DShift = 7, DCount = 8, DSites = 9, DSlot = 0x0A, DRead = 0x0C, DFlag = 0x0E,
            DCheck = 0x10, DCustom = 0x12, DRaw = 0x14, DOrigCheck = 0x18, DSkip = 0x22, DLength = 0x2A, DBound = 0x2E, DSiteList = 0x30, SiteEntry = 9;

        private static int PtrsOffset(int sites) { return (DSiteList + sites * SiteEntry + 3) & ~3; }

        private static bool ReadBlock(byte[] sys, byte[] image, Info info, int codeAddr)
        {
            // The copy hook's code follows the data; find the block by its signature before it
            int b = -1;
            for (int d = codeAddr - DSiteList; d >= Math.Max(LowerMin, codeAddr - 0x300); d--)
                if (Matches(sys, d, BlockSig)) { b = d; break; }
            if (b < 0 || (sys[b + 4] > OverrideVersion || sys[b + 4] < 1)) return false;
            info.Format = sys[b + 4];
            info.Legacy = info.Format == 1;
            info.Shifted = info.LowTarget && !Matches(sys, codeAddr, LowTargetCode);
            info.RequiresSelector = sys[b + DBound] != 0;
            int n = sys[b + DCount], sites = sys[b + DSites];
            if (n < 1 || n > MaxProfiles || sites < 1 || sites > 4) return false;
            info.Block = b;
            info.CmosIndex = sys[b + DIdx];
            info.CmosMask = sys[b + DMask];
            info.RawBase = (int)BitConverter.ToUInt32(sys, b + DRaw);
            info.OriginalCheck = Sub(sys, b + DOrigCheck, 3);
            info.BlockLength = W(sys, b + DLength);
            if (info.BlockLength < DSiteList || b + info.BlockLength > 0x10000) return false;
            if (W(sys, b + DCheck) != info.CheckSite) return false;
            var stored = new List<CopyPoint>();
            for (int k = 0; k < sites; k++)
            {
                int site = W(sys, b + DSiteList + k * SiteEntry);
                var cp = info.Copies.FirstOrDefault(c => c.Site == site);
                if (cp == null) return false;
                cp.Original = Sub(sys, b + DSiteList + k * SiteEntry + 2, 7);
                stored.Add(cp);
            }
            if (stored[0] != info.Copies[0]) return false;
            info.Copies = stored;
            int raw = info.RawBase, bank = image.Length - 0x10000;
            if (raw < bank || (raw & 15) != 0 || raw > image.Length - BankReserveTop - n * RecordSize ||
                info.CmosIndex > 0xEF || MaskCapacity(info.CmosMask) < n ||
                (info.CmosMask >> sys[b + DShift]) != MaskCapacity(info.CmosMask) || sys[b + DShift] > 7 ||
                info.BlockLength < HookOffsets(n, sites) + 2 + 2 * sites ||
                !info.OriginalCheck.SequenceEqual(new byte[] { 0x66, 0x61, 7 }) ||
                stored.Any(c => !c.Original.SequenceEqual(new byte[] { 0x57, 0x66, 0xB9, 0, 1, 0, 0 }))) return false;
            int ptrs = b + PtrsOffset(sites);
            for (int i = 0; i <= sites; i++)
            {
                int site = i == 0 ? info.CheckSite : stored[i - 1].Site;
                int off = W(sys, b + HookOffsets(n, sites) + 2 * i);
                if (off >= info.BlockLength || sys[site] != 0xE9 ||
                    ((site + 3 + W(sys, site + 1)) & 0xFFFF) != b + off) return false;
            }
            for (int k = 0; k < n; k++)
            {
                int r = info.RawBase + k * RecordSize;
                if (!Matches(image, r, RecordSig) || image[r + 4] != k + 1) return false;
                if (!Romsip.IsTableAt(image, r + 32) ||
                    BitConverter.ToUInt32(sys, ptrs + k * 4) != (0xFFFF0000u | (info.Small ? 0u : 7u) | (uint)(r + 32 - bank)) ||
                    BitConverter.ToUInt32(sys, ptrs + (n + k) * 4) != Hash(image, info.Kept, r + 32)) return false;
                int len = Math.Min((int)image[r + 5], LabelMax);
                info.Profiles.Add(new Profile { OriginalValue = k + 1, Label = Encoding.ASCII.GetString(image, r + 6, len), Table = Sub(image, r + 0x20, 0x100) });
            }
            if (info.Format >= 3) info.CustomMask = CustomProfiles(sys, info, info.Profiles);
            if (info.Format >= LongOverrideVersion && !ReadOverrides(sys, info)) return false;
            // Reconstruct v1 too. Never clear a length taken on trust from an old header.
            var expected = Build(info, b, info.Profiles, info.CmosIndex, info.CmosMask,
                sys[b + DShift], raw, image);
            if (expected.Length == info.BlockLength && Matches(sys, b, expected)) return true;
            if (!info.Dwords) return false;
            info.TooLong = true;
            expected = Build(info, b, info.Profiles, info.CmosIndex, info.CmosMask, sys[b + DShift], raw, image);
            return expected.Length == info.BlockLength && Matches(sys, b, expected);
        }

        public static int MaskCapacity(int mask)
        {
            if (mask <= 0 || mask > 255) return 0;
            while ((mask & 1) == 0) mask >>= 1;
            return (mask & (mask + 1)) == 0 ? mask : 0;
        }

        // ------------------------------------------------------------------ apply / remove

        /// <summary>
        /// Installs (or replaces) the profiles, in place on both arrays. cmosIndex/cmosMask: the setup field (8-bit mask;
        /// value 0 = Auto, 1..n = profile). Emulator-checked; throws and leaves both arrays unchanged on any failure.
        /// </summary>
        public static List<string> Apply(byte[] sys, byte[] ext, byte[] image, IList<Profile> profiles, int cmosIndex, int cmosMask, bool requiresSelector = false, byte[] overrides = null)
        {
            if (profiles == null || profiles.Count == 0) throw new InvalidOperationException("Add at least one profile.");
            if (AwardSetup.ReservedIndex(cmosIndex))
                throw new InvalidOperationException("The selected CMOS byte is reserved by the RTC or BIOS.");
            string labelError = LabelError(profiles.Select(p => p.Label));
            if (labelError != null) throw new InvalidOperationException(labelError);
            if (profiles.Count > MaxProfiles) throw new InvalidOperationException(string.Format("At most {0} profiles.", MaxProfiles));
            if (cmosIndex < 0 || cmosIndex > 0xEF || MaskCapacity(cmosMask) == 0)
                throw new InvalidOperationException("Pick consecutive bits in one CMOS byte.");
            int shift = 0;
            while (((cmosMask >> shift) & 1) == 0) shift++;
            if ((cmosMask >> shift) < profiles.Count) throw new InvalidOperationException(string.Format(
                "CMOS mask {0:X2}h holds values up to {1}, too few for Auto + {2} profiles.", cmosMask, cmosMask >> shift, profiles.Count));
            foreach (var pr in profiles)
                if (pr.Table == null || pr.Table.Length != 0x100 || !Romsip.IsTableAt(pr.Table, 0))
                    throw new InvalidOperationException("Profile '" + pr.Label + "' is not a 256-byte ROMSIP table.");

            if (Detect(sys, image).Epox != null) return ApplyEpox(sys, ext, image, profiles, cmosIndex, cmosMask, requiresSelector);

            byte[] sys0 = (byte[])sys.Clone(), img0 = (byte[])image.Clone();
            var log = new List<string>();
            try
            {
                var info = Detect(sys, image);
                if (info.State == HookState.Applied) { log.AddRange(Remove(sys, image)); info = Detect(sys, image, info.Block, info.BlockLength); }
                if (info.State != HookState.Ready) throw new InvalidOperationException("ROMSIP profiles: " + info.Reason);
                if (profiles.Count > info.Capacity) throw new InvalidOperationException(string.Format(
                    "ROMSIP profiles: room for {0} in the top flash bank, {1} given.", info.Capacity, profiles.Count));

                info.RequiresSelector = requiresSelector;
                if (HasOverrides(overrides)) UseOverrides(sys, info, overrides);
                // behind a BPL as far back as possible, which leaves the most room for a longer one
                int raw = info.Small ? (info.RawEnd - profiles.Count * RecordSize) & ~15 : info.RawStart;
                if (info.PadStart + Build(info, info.PadStart, profiles, cmosIndex, cmosMask, shift, raw, image).Length > info.PadEnd && MoveSplashSwitch(sys))
                {
                    // the switch now lies in front of the room, so all of it up to the end is free
                    info = Detect(sys, image);
                    if (info.State != HookState.Ready) throw new InvalidOperationException("ROMSIP profiles: " + info.Reason);
                    info.RequiresSelector = requiresSelector;
                    if (HasOverrides(overrides)) UseOverrides(sys, info, overrides);
                    log.Add("Moved the switch of the splash screen to make room for the ROMSIP profiles.");
                }
                int needed = Build(info, info.PadStart, profiles, cmosIndex, cmosMask, shift, raw, image).Length;
                if (info.PadStart + needed > info.PadEnd) UseLowerRoom(sys, info, needed);
                for (int k = 0; k < profiles.Count; k++)
                {
                    int r = raw + k * RecordSize;
                    Array.Clear(image, r, RecordSize);
                    Buffer.BlockCopy(RecordSig, 0, image, r, 4);
                    image[r + 4] = (byte)(k + 1);
                    byte[] label = Encoding.ASCII.GetBytes(CleanLabel(profiles[k].Label));
                    image[r + 5] = (byte)label.Length;
                    Buffer.BlockCopy(label, 0, image, r + 6, label.Length);
                    Buffer.BlockCopy(profiles[k].Table, 0, image, r + 0x20, 0x100);
                }

                info.CustomMask = CustomProfiles(sys, info, profiles);
                int block = info.PadStart;
                byte[] code = Build(info, block, profiles, cmosIndex, cmosMask, shift, raw, image);
                if (block + code.Length > info.PadEnd) throw new InvalidOperationException(string.Format(
                    "ROMSIP profiles: the {0} bytes of hook code do not fit in the E000 half ({1} bytes free).{2}", code.Length, info.PadEnd - block,
                    info.Overrides == null ? "" : " Remove some of the settings that change the ROMSIP table."));
                Buffer.BlockCopy(code, 0, sys, block, code.Length);
                int field = HookOffsets(profiles.Count, info.Copies.Count);
                int checkHook = block + BitConverter.ToUInt16(code, field);
                sys[info.CheckSite] = 0xE9;
                WriteU16(sys, info.CheckSite + 1, (ushort)(checkHook - (info.CheckSite + 3)));
                for (int k = 0; k < info.Copies.Count; k++)
                {
                    int site = info.Copies[k].Site;
                    int copyHook = block + BitConverter.ToUInt16(code, field + 2 + 2 * k);
                    sys[site] = 0xE9;
                    WriteU16(sys, site + 1, (ushort)(copyHook - (site + 3)));
                    for (int i = 3; i < 7; i++) sys[site + i] = 0x90;
                }

                log.Add(string.Format("ROMSIP profiles: {0} table(s) at {1:X}h in the top flash bank, setup field CMOS {2:X2}h mask {3:X2}h (0 = Auto), code at E000:{4:X4} ({5} bytes), copy hook{6} at E000:{7}; kept from the slot: {8}",
                    profiles.Count, raw, cmosIndex, cmosMask, block, code.Length, info.Copies.Count > 1 ? "s" : "", info.Sites, info.KeptText));
                if (info.Overrides != null) log.Add(string.Format("ROMSIP table settings: {0} table field(s) patched into the selected table", CountOverrides(info.Overrides)));
                string error = Verify(sys, ext, image, null);
                if (error != null) throw new InvalidOperationException("ROMSIP profiles emulator check failed, nothing changed: " + error);
                log.Add("ROMSIP profiles: emulator check passed (Save & Exit flags, POST writes the profile, Auto restores the BIOS's choice, no repeat flash)");
                return log;
            }
            catch
            {
                Buffer.BlockCopy(sys0, 0, sys, 0, sys.Length);
                Buffer.BlockCopy(img0, 0, image, 0, image.Length);
                throw;
            }
        }

        /// <summary>Puts the splash screen switch at the start of the free room, in place. False if there is none or nothing is gained.</summary>
        private static bool MoveSplashSwitch(byte[] sys)
        {
            var splash = SplashLogo.Detect(sys);
            if (!splash.HasGate) return false;
            var copy = (byte[])sys.Clone();
            SplashLogo.RemoveGate(copy);
            try { SplashLogo.SetGate(copy, splash.Index, splash.Mask); }
            catch (InvalidOperationException) { return false; }
            if (SplashLogo.Detect(copy).Stub >= splash.Stub) return false;
            copy.CopyTo(sys, 0);
            return true;
        }

        public static List<string> Remove(byte[] sys, byte[] image)
        {
            var info = Detect(sys, image);
            if (info.State != HookState.Applied) throw new InvalidOperationException("No ROMSIP profiles are installed.");
            if (info.Epox != null) return RemoveEpox(image);
            Buffer.BlockCopy(info.OriginalCheck, 0, sys, info.CheckSite, 3);
            foreach (var cp in info.Copies) Buffer.BlockCopy(cp.Original, 0, sys, cp.Site, 7);
            for (int i = 0; i < info.BlockLength; i++) sys[info.Block + i] = (byte)(info.Block < UpperHalf ? 0 : 0xFF);
            byte fill = info.Small ? image[info.RawBase + info.Profiles.Count * RecordSize] : (byte)0;
            for (int i = 0; i < info.Profiles.Count * RecordSize; i++) image[info.RawBase + i] = fill;
            return new List<string> { string.Format("ROMSIP profiles removed ({0} table(s) at {1:X}h cleared, code at E000:{2:X4} cleared)", info.Profiles.Count, info.RawBase, info.Block) };
        }

        public static string LabelError(IEnumerable<string> labels)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Auto" };
            foreach (var label in labels.Select(CleanLabel))
            {
                if (label.Length == 0) return "Each profile needs a label.";
                if (!used.Add(label)) return "Profile names must be distinct. Auto is reserved.";
            }
            return null;
        }

        public static string CleanLabel(string label)
        {
            var sb = new StringBuilder();
            foreach (char c in (label ?? "").Trim()) if (c >= 0x20 && c < 0x7F) sb.Append(c);
            string s = sb.ToString();
            return s.Length > LabelMax ? s.Substring(0, LabelMax).TrimEnd() : s;
        }

        /// <summary>The hash the check hook computes: rol 5 / xor over the table's dwords, the kept ones left out.</summary>
        public static uint Hash(byte[] table, IList<int> kept, int offset = 0)
        {
            uint h = 0;
            for (int i = 0; i < 64; i++)
            {
                if (kept.Contains(i * 4)) continue;
                h = (h << 5 | h >> 27) ^ BitConverter.ToUInt32(table, offset + i * 4);
            }
            return h;
        }

        // A stock source can also be offered as a named profile. Never infer a
        // stale custom slot from those hashes, or Auto can flash on every save.
        private static int CustomProfiles(byte[] sys, Info info, IList<Profile> profiles)
        {
            int count;
            int first = Romsip.FindTableRun(sys, out count);
            if (first < 0 || count < 2) return 0;
            var stock = new HashSet<uint>();
            for (int i = 0; i < count; i++)
                stock.Add(Hash(sys, info.Kept, first + i * Romsip.TableSize));
            int bits = 0;
            for (int i = 0; i < profiles.Count; i++)
                if (!stock.Contains(Hash(profiles[i].Table, info.Kept))) bits |= 1 << i;
            return bits;
        }

        internal static void RefreshStockTables(byte[] sys, Info info)
        {
            if (info.State == HookState.Applied && info.Epox == null && info.Format >= 3)
                WriteU16(sys, info.Block + DCustom, (ushort)CustomProfiles(sys, info, info.Profiles));
        }

        internal static bool SameHook(byte[] current, Info old, byte[] proposed, Info next)
        {
            if (old.Epox != null || next.Epox != null) return old.Epox != null && next.Epox != null;    // made anew when packed
            // Detect has independently verified both blocks. Only the derived
            // stock membership mask may change when the source library changes.
            if (old.Block != next.Block || old.BlockLength != next.BlockLength || old.Format != next.Format)
                return false;
            for (int i = 0; i < old.BlockLength; i++)
            {
                if (old.Format >= 3 && (i == DCustom || i == DCustom + 1)) continue;
                if (current[old.Block + i] != proposed[next.Block + i]) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ code

        private static int HookOffsets(int n, int sites) { return PtrsOffset(sites) + 8 * n; }   // check hook, then each copy hook (block-relative words)
        private static int CodeSize(int n, int sites) { return HookOffsets(n, sites) + 2 + 2 * sites + 200 + 50 * sites; }

        // push es / push di / push ax / mov ax,es / shr di,4 / add ax,di / mov es,ax / pop ax / pop di / push di / and di,15
        private static readonly byte[] LowTargetCode =
            { 0x06, 0x57, 0x50, 0x8C, 0xC0, 0xC1, 0xEF, 0x04, 0x03, 0xC7, 0x8E, 0xC0, 0x58, 0x5F, 0x57, 0x83, 0xE7, 0x0F };

        /// <summary>A copy hook: "call body" in front of the instructions the jump replaced. With LowTarget the body gets the same
        /// address in ES:DI with DI below 16, where the flash read routine takes the bank.</summary>
        private static void CopyHook(Asm a, Info info, int k, Action body)
        {
            a.L("copy" + k);
            if (info.LowTarget && !info.Shifted) a.E(LowTargetCode.Select(x => (int)x).ToArray());
            a.E(0xE8); body();                               // call body
            if (info.LowTarget && !info.Shifted) a.E(0x5F, 0x07);             // pop di / pop es
            a.E(0x57);                                       // push di
            a.E(0x66, 0xB9, 0x00, 0x01, 0x00, 0x00);         // mov ecx,100h
            a.E(0xE9); a.Rel16To(info.Copies[k].Site + 7);   // jmp rep movsb
        }

        private sealed class Asm
        {
            public readonly List<byte> B = new List<byte>();
            public readonly int Org;
            private readonly Dictionary<string, int> labels = new Dictionary<string, int>();
            private readonly List<Tuple<int, string, int>> fix = new List<Tuple<int, string, int>>();  // pos, label, kind 1=rel8 2=rel16 3=abs16
            public Asm(int org) { Org = org; }
            public int Here { get { return Org + B.Count; } }
            public void L(string name) { labels[name] = Here; }
            public void LabelAt(string name, int address) { labels[name] = address; }
            public void E(params int[] bytes) { foreach (int b in bytes) B.Add((byte)b); }
            public void W(int v) { B.Add((byte)v); B.Add((byte)(v >> 8)); }
            public void D(uint v) { W((int)(v & 0xFFFF)); W((int)(v >> 16)); }
            public void Rel8(string l) { fix.Add(Tuple.Create(B.Count, l, 1)); B.Add(0); }
            public void Rel16(string l) { fix.Add(Tuple.Create(B.Count, l, 2)); W(0); }
            public void Abs16(string l) { fix.Add(Tuple.Create(B.Count, l, 3)); W(0); }
            public void Jcc(int op, string l) { E(op); Rel8(l); }
            public void Rel16To(int target) { int at = Here + 2; W(target - at); }
            public int Of(string l) { return labels[l]; }
            public byte[] Done()
            {
                foreach (var f in fix)
                {
                    int t = labels[f.Item2];
                    if (f.Item3 == 1)
                    {
                        int d = t - (Org + f.Item1 + 1);
                        if (d < -128 || d > 127) throw new InvalidOperationException("short jump out of range: " + f.Item2);
                        B[f.Item1] = (byte)(sbyte)d;
                    }
                    else
                    {
                        int v = f.Item3 == 2 ? t - (Org + f.Item1 + 2) : t;
                        B[f.Item1] = (byte)v; B[f.Item1 + 1] = (byte)(v >> 8);
                    }
                }
                return B.ToArray();
            }
        }

        private static byte[] Build(Info info, int block, IList<Profile> profiles, int idx, int mask, int shift, int raw, byte[] image)
        {
            int n = profiles.Count;
            var a = new Asm(block);
            // ---- data
            a.E(BlockSig.Select(x => (int)x).ToArray());
            int sites = info.Copies.Count;
            a.E(info.Format, idx, mask, shift, n, sites);
            a.W(info.SlotVar); a.W(info.ReadFn); a.W(info.FlagFn); a.W(info.CheckSite); a.W(info.CustomMask);
            a.D((uint)raw);
            a.E(info.OriginalCheck.Select(x => (int)x).ToArray());
            while (a.B.Count < DSkip) a.E(0);
            for (int c = 0; c < 8; c++)
            {
                int bits = 0;
                for (int j = 0; j < 8; j++) if (info.Kept.Contains((c * 8 + j) * 4)) bits |= 1 << j;
                a.E(bits);
            }
            a.W(0);                                       // length, set below
            // Unlike the live-slot comparison, cover labels and preserved dwords too.
            if (!info.Legacy)
            {
                a.W(Crc16.Compute(image, raw, n * RecordSize));
                a.E(info.RequiresSelector ? 1 : 0);
            }
            while (a.B.Count < DSiteList) a.E(0);
            foreach (var cp in info.Copies) { a.W(cp.Site); a.E(cp.Original.Select(x => (int)x).ToArray()); }
            while (a.B.Count < PtrsOffset(sites)) a.E(0);
            int bank = image.Length - 0x10000;
            a.L("ptrs");
            for (int k = 0; k < n; k++)
            {
                int t = raw + k * RecordSize + 0x20 - bank;          // offset in the top bank, 16-aligned
                a.D(0xFFFF0000u | (uint)(t & 0xFFF0) | (info.Small ? 0u : 7u));
            }
            a.L("hashes");
            foreach (var pr in profiles) a.D(Hash(pr.Table, info.Kept));
            a.Abs16("check");
            for (int k = 0; k < sites; k++) a.Abs16("copy" + k);
            // the words become block-relative after assembly (see below)

            if (info.Overrides != null) return AddOverrideCode(a, info, block, n, idx, mask, shift);

            // ---- common: AL = selected profile - 1 (FFh = Auto / invalid)
            Action readSel = () =>
            {
                a.E(0x8A, 0x86); a.W(idx);              // mov al,[bp+idx]
                a.E(0x24, mask);                         // and al,mask
                if (shift > 0) a.E(0xC0, 0xE8, shift);   // shr al,shift
                a.E(0xFE, 0xC8);                         // dec al
            };

            // ---- copy hooks (POST): each replaces "push di / mov ecx,100h" before its rep movsb
            for (int k = 0; k < sites; k++) CopyHook(a, info, k, () => a.Rel16("body"));
            // body: with a profile selected, read it from flash into ES:DI and point DS:SI there (the copy is then a no-op)
            a.L("body");
            a.E(0x50);                                   // push ax
            readSel();
            a.E(0x3C, n);                                // cmp al,n
            a.Jcc(0x73, "c9");                           // jae c9 (Auto or invalid)
            a.E(0x66, 0x60);                             // pushad
            a.E(0x1E);                                   // push ds
            a.E(0x32, 0xE4, 0x8B, 0xD8, 0xC1, 0xE3, 0x02);   // xor ah,ah / mov bx,ax / shl bx,2
            a.E(0x2E, 0x66, 0x8B, 0xB7); a.Abs16("ptrs");     // mov esi,cs:[ptrs+bx]
            a.E(0x66, 0x0F, 0xB7, 0xFF);                 // movzx edi,di
            a.E(0x66, 0xB9); a.D(info.CountsDwords ? 0x40u : 0x100u);   // mov ecx,100h
            a.E(0x0E, 0x68); a.Abs16("c1");              // push cs / push c1
            a.E(0x68); a.W(info.ReadFn);                 // push readFn
            a.E(0xEA, 0x00, 0x80, 0x00, 0xE0);           // jmp far E000:8000 (Award's F000 call gate)
            a.L("c1");
            a.E(0x1F);                                   // pop ds
            a.E(0x66, 0x61);                             // popad
            a.E(0x06, 0x1F);                             // push es / pop ds
            a.E(0x8B, 0xF7);                             // mov si,di
            a.L("c9");
            a.E(0x58);                                   // pop ax
            a.E(0xC3);                                   // ret

            // ---- check hook (Save & Exit): replaces "popad / pop es" at the end of the check
            a.L("check");
            readSel();
            a.E(0x3C, n);                                // cmp al,n
            a.Jcc(0x72, "k1");                           // jb k1
            if (info.Legacy) a.E(0xB0, 0xFF); // v1 validation only
            else
            {
                // A stock table may also be a profile. Only leaving a committed
                // profile requests an update here. Preserve Award's own flag.
                int port = idx < 0x80 ? 0x70 : 0x72;
                a.E(0xB0, idx, 0xE6, port, 0xEB, 0, 0xE4, port + 1, 0x24, mask);
                if (shift > 0) a.E(0xC0, 0xE8, shift);
                a.E(0xFE, 0xC8, 0x3C, n);
                if (info.Format >= 3)
                {
                    // RTC can already say Auto while the last custom slot persists.
                    a.Jcc(0x72, "leaving");
                    a.E(0xB0, 0xFF);
                    a.Jcc(0xEB, "k1");
                    a.L("leaving");
                }
                else a.Jcc(0x73, "autoDone");
                a.E(0xE8); a.Rel16To(info.FlagFn);
                a.L("autoDone");
                a.E(0x66, 0x61, 0x07, 0x1F, 0xC3);
            }
            a.L("k1");
            a.E(0x50);                                   // push ax
            a.E(0xBB); a.W(info.SlotVar);                // mov bx,slotVar
            a.E(0x2E, 0x66, 0x8B, 0x37);                 // mov esi,cs:[bx]
            a.E(0x66, 0x83, 0xE6, 0xF0);                 // and esi,FFFFFFF0h
            a.E(0x66, 0x33, 0xD2);                       // xor edx,edx
            a.E(0x33, 0xC9);                             // xor cx,cx
            a.L("k2");
            a.E(0x51, 0x66, 0x52, 0x66, 0x56);           // push cx / push edx / push esi
            a.E(0x83, 0xCE, info.Small ? 0 : 7);         // or si,7 (top bank; none in a plain address)
            a.E(0x68, 0x00, 0x30, 0x07);                 // push 3000h / pop es
            a.E(0x6A, 0x00, 0x1F);                       // push 0 / pop ds
            a.E(0x66, 0xB9); a.D(info.CountsDwords ? 8u : 0x20u);       // mov ecx,20h
            a.E(0x66, 0x33, 0xFF);                       // xor edi,edi
            a.E(0x0E, 0x68); a.Abs16("k3");              // push cs / push k3
            a.E(0x68); a.W(info.ReadFn);                 // push readFn
            a.E(0xEA, 0x00, 0x80, 0x00, 0xE0);           // jmp far E000:8000
            a.L("k3");
            a.E(0x66, 0x5E, 0x66, 0x5A, 0x59);           // pop esi / pop edx / pop cx
            a.E(0x68, 0x00, 0x30, 0x07);                 // push 3000h / pop es
            a.E(0x8B, 0xD9);                             // mov bx,cx
            a.E(0x2E, 0x8A, 0xA7); a.W(block + DSkip);   // mov ah,cs:[skip+bx]
            a.E(0x33, 0xFF);                             // xor di,di
            a.L("k4");
            a.E(0xD0, 0xEC);                             // shr ah,1
            a.Jcc(0x72, "k5");                           // jc k5 (kept dword)
            a.E(0x66, 0xC1, 0xC2, 0x05);                 // rol edx,5
            a.E(0x26, 0x66, 0x33, 0x15);                 // xor edx,es:[di]
            a.L("k5");
            a.E(0x83, 0xC7, 0x04);                       // add di,4
            a.E(0x83, 0xFF, 0x20);                       // cmp di,20h
            a.Jcc(0x72, "k4");                           // jb k4
            a.E(0x66, 0x83, 0xC6, 0x20);                 // add esi,20h
            a.E(0x41);                                   // inc cx
            a.E(0x83, 0xF9, 0x08);                       // cmp cx,8
            a.E(0x73, 0x03);                             // jae +3
            a.E(0xE9); a.Rel16("k2");                    // jmp k2
            a.E(0x58);                                   // pop ax
            if (info.Format != 2) { a.E(0x3C, 0xFF); a.Jcc(0x74, "legacyAuto"); }
            a.E(0x32, 0xE4, 0x8B, 0xD8, 0xC1, 0xE3, 0x02);   // xor ah,ah / mov bx,ax / shl bx,2
            a.E(0x2E, 0x66, 0x3B, 0x97); a.Abs16("hashes");   // cmp edx,cs:[hashes+bx]
            a.Jcc(0x75, "flag");                         // jne flag
            a.Jcc(0xEB, "done");                         // jmp done
            if (info.Format != 2)
            {
                a.L("legacyAuto");
                if (!info.Legacy) { a.E(0x2E, 0xA1); a.W(block + DCustom); } // mov ax,cs:[custom mask]
                a.E(0xB9); a.W(n);
                a.E(0x33, 0xDB);
                a.L("legacyNext");
                if (!info.Legacy)
                {
                    a.E(0xD1, 0xE8);                         // shr ax,1
                    a.Jcc(0x73, "skipStock");
                }
                a.E(0x2E, 0x66, 0x3B, 0x97); a.Abs16("hashes");
                a.Jcc(0x74, "flag");
                a.L("skipStock");
                a.E(0x83, 0xC3, 0x04, 0xE2); a.Rel8("legacyNext");
                a.Jcc(0xEB, "done");
            }
            a.L("flag");
            a.E(0xE8); a.Rel16To(info.FlagFn);           // call flag (CMOS FAh/FBh = AA55h)
            a.L("done");
            a.E(0x66, 0x61, 0x07, 0x1F, 0xC3);           // popad / pop es / pop ds / ret
            byte[] code = a.Done();
            WriteU16(code, DLength, (ushort)code.Length);
            int f = HookOffsets(n, sites);
            WriteU16(code, f, (ushort)(a.Of("check") - block));
            for (int k = 0; k < sites; k++) WriteU16(code, f + 2 + 2 * k, (ushort)(a.Of("copy" + k) - block));
            return code;
        }

        // ------------------------------------------------------------------ emulator check

        /// <summary>
        /// Runs the BIOS's own Save &amp; Exit check and POST update with the hooks, for every profile, Auto and an invalid
        /// value, with both CPU Interface values: a changed choice must flag, the update must write the expected table
        /// (profile without the kept dwords, or the BIOS's own table for Auto), and a second save must not flag again.
        /// log (optional) gets one line per case. Returns null when everything passes, else the first failure.
        /// </summary>
        public static string Verify(byte[] sys, byte[] ext, byte[] image, List<string> log)
        {
            var info = Detect(sys, image);
            if (info.State != HookState.Applied) return "no profiles installed";
            if (info.Epox != null) return VerifyEpox(sys, ext, image, log);
            if (info.Legacy) return "Reapply the profiles to upgrade the Auto check.";
            if (info.Outdated) return "On this board the installed hook code " + info.OutdatedText + ". Save the image to replace it.";
            var lang = (byte[])null;
            var setup = AwardSetup.Parse(sys, lang);
            SetupItem pairItem = null, fsbItem = null;
            ItemsInCheck(sys, info, setup, out pairItem, out fsbItem);
            if (pairItem == null) return "the CPU Interface item of the check was not found";

            int n = info.Profiles.Count;
            int shift = 0;
            while (((info.CmosMask >> shift) & 1) == 0) shift++;
            var values = Enumerable.Range(0, n + 1).ToList();
            if ((info.CmosMask >> shift) > n) values.Add(n + 1);            // one invalid value: must act as Auto
            byte[] stockSys = (byte[])sys.Clone();
            Buffer.BlockCopy(info.OriginalCheck, 0, stockSys, info.CheckSite, 3);
            foreach (var cp in info.Copies) Buffer.BlockCopy(cp.Original, 0, stockSys, cp.Site, 7);
            var fsbs = fsbItem == null ? new List<int> { 0 } : new List<int> { fsbItem.Min, fsbItem.Max }.Distinct().ToList();
            var order = values.Concat(new[] { 0, n }).Concat(values.AsEnumerable().Reverse()).ToList();
            var profileHashes = info.Profiles.Select(pr => Hash(pr.Table, info.Kept)).ToList();
            int cases = 0, skipped = 0;

            foreach (bool strap in new[] { false, true })
                foreach (int fsb in fsbs)
                    for (int pair = 0; pair < 2; pair++)
                    {
                        var m = new Machine(sys, ext, image, info, pairItem, fsbItem) { Strap = strap };
                        var stock = new Machine(stockSys, ext, image, info, pairItem, fsbItem) { Strap = strap };
                        string err = m.Update(pair, fsb, 0);      // boot state: the BIOS's own table written once
                        if (err != null) return err;
                        // Change CPU Interface with Auto staged and committed. Compare
                        // both the update request and the resulting bank to unhooked Award.
                        stock.SetFlash(m.Flash);
                        bool requested, original;
                        // A mod can hide the FSB item (Chaintech 7NJS 619XT): the check then reads its default only, and for any other value
                        // asks for the update on every save, without the hooks too.
                        err = stock.Save(pair, fsb, 0, 0, out original);
                        if (err != null) return err;
                        if (original) { skipped++; continue; }
                        stock.SetFlash(m.Flash);
                        err = m.Save(pair, fsb, 0, 0, out requested, 1 - pair);
                        if (err != null) return err;
                        err = stock.Save(pair, fsb, 0, 0, out original, 1 - pair);
                        if (err != null) return err;
                        if (requested != original) return "Auto changed Award's CPU Interface update request";
                        if (original)
                        {
                            err = m.Update(1 - pair, fsb, 0) ?? stock.Update(1 - pair, fsb, 0);
                            if (err != null) return err;
                            if (!stock.Flash.SequenceEqual(m.Flash)) return "Auto changed Award's stock flash result";
                            err = m.Update(pair, fsb, 0);
                            if (err != null) return err;
                        }
                        if (log != null) log.Add("Auto CPU Interface matches stock: " + (original ? "update" : "unchanged"));
                        cases++;
                        int prev = 0;
                        foreach (int v in order)
                        {
                            string where = string.Format("strap {0}, FSB value {1}, CPU Interface {2}, profile value {3} (was {4})", strap ? 1 : 0, fsb, pair, v, prev);
                            bool flagged;
                            byte[] before = m.Slot();
                            err = m.Save(pair, fsb, v, prev, out flagged);
                            if (err != null) return where + ": " + err;
                            int sel = v >= 1 && v <= n ? v : 0;
                            uint hb = Hash(before, info.Kept);
                            byte[] expected;
                            if (sel > 0) expected = Merge(info.Profiles[sel - 1].Table, before, info.Kept);
                            else
                            {
                                stock.SetFlash(m.Flash);
                                err = stock.Update(pair, fsb, 0);
                                if (err != null) return where + ": stock BIOS run: " + err;
                                expected = stock.Slot();
                            }
                            bool expectFlag = sel > 0 ? hb != profileHashes[sel - 1] : prev >= 1 && prev <= n;
                            if (flagged != expectFlag) return where + ": Save & Exit " + (flagged ? "flagged an update that was not needed" : "did not flag the update");
                            if (flagged)
                            {
                                err = m.Update(pair, fsb, v);
                                if (err != null) return where + ": " + err;
                                if (!m.Slot().SequenceEqual(expected)) return where + ": the update wrote a different table than expected";
                                bool again;
                                err = m.Save(pair, fsb, v, v, out again);
                                if (err != null) return where + ": " + err;
                                if (again) return where + ": a second Save & Exit flags again (repeat flash)";
                            }
                            else if (!m.Slot().SequenceEqual(expected)) return where + ": unexpected live table after an unchanged save";
                            if (log != null) log.Add(where + (flagged ? ": flagged, slot written, second save clean" : ": no update needed"));
                            if (info.Format >= 3 && sel > 0)
                            {
                                // A save with an already-cleared selector must recover a
                                // custom-only slot, but leave a BIOS source table alone.
                                // (on another board: with Info.Direct the save writes the table)
                                var probe = new Machine(sys, ext, image, info, pairItem, fsbItem) { Strap = strap };
                                probe.SetFlash(m.Flash);
                                bool repair;
                                err = probe.Save(pair, fsb, 0, 0, out repair);
                                if (err != null) return where + ": " + err;
                                if (repair != ((info.CustomMask & (1 << (sel - 1))) != 0))
                                    return where + ": incorrect Auto recovery flag";
                                if (repair)
                                {
                                    var recovery = new Machine(sys, ext, image, info, pairItem, fsbItem) { Strap = strap };
                                    recovery.SetFlash(m.Flash);
                                    stock.SetFlash(m.Flash);
                                    err = recovery.Update(pair, fsb, 0) ?? stock.Update(pair, fsb, 0);
                                    if (err != null) return where + ": " + err;
                                    if (!recovery.Flash.SequenceEqual(stock.Flash))
                                        return where + ": recovery differs from stock";
                                    bool repeat;
                                    err = recovery.Save(pair, fsb, 0, 0, out repeat);
                                    if (err != null) return where + ": " + err;
                                    if (repeat) return where + ": repeated Auto recovery";
                                }
                                if (log != null) log.Add(where + (repair ? ": Auto recovery requested" : ": Auto accepted BIOS table"));
                            }
                            prev = v;
                            cases++;
                        }
                        // the other update paths (AN7 uGuru) write the same choice
                        foreach (var cp in info.Copies.Skip(1))
                            foreach (int v in values)
                            {
                                string where = string.Format("update at E000:{0:X4}, strap {1}, FSB value {2}, CPU Interface {3}, profile value {4}", cp.Site, strap ? 1 : 0, fsb, pair, v);
                                byte[] before = m.Slot();
                                byte[] flashBefore = (byte[])m.Flash.Clone();
                                err = m.Update(pair, fsb, v, cp);
                                if (err != null) return where + ": " + err;
                                int sel = v >= 1 && v <= n ? v : 0;
                                byte[] expected;
                                if (sel > 0) expected = Merge(info.Profiles[sel - 1].Table, before, info.Kept);
                                else
                                {
                                    var s0 = new Machine(stockSys, ext, image, info, pairItem, fsbItem) { Strap = strap };
                                    s0.SetFlash(flashBefore);
                                    err = s0.Update(pair, fsb, 0, cp);
                                    if (err != null) return where + ": stock BIOS run: " + err;
                                    expected = s0.Slot();
                                }
                                if (!m.Slot().SequenceEqual(expected)) return where + ": the update wrote a different table than expected";
                                cases++;
                            }
                    }
            if (cases == 0) return "the BIOS's own check asks for an update on every save";
            if (info.Overrides != null)
            {
                string failed = VerifyOverrides(sys, stockSys, ext, image, info, pairItem, fsbItem, log, ref cases);
                if (failed != null) return "ROMSIP table settings: " + failed;
            }
            if (log != null) log.Add(cases + " cases passed" + (skipped > 0 ? ", " + skipped + " settings left out that the BIOS itself updates on every save" : ""));
            return null;
        }

        private static byte[] Merge(byte[] table, byte[] slot, IList<int> kept)
        {
            var r = (byte[])table.Clone();
            foreach (int k in kept) Buffer.BlockCopy(slot, k, r, k, 4);
            return r;
        }

        private static void ItemsInCheck(byte[] sys, Info info, AwardSetup setup, out SetupItem pair, out SetupItem fsb)
        {
            pair = fsb = null;
            var refs = new List<int>();
            for (int i = info.CheckEntry; i < info.CheckSite; i++)
                if (sys[i] == 0xBE && sys[i + 3] == 0x0E && sys[i + 4] == 0x68) refs.Add(W(sys, i + 1));
            var items = refs.Distinct().Select(r => setup.Items.FirstOrDefault(it => it.Offset == r)).Where(it => it != null).ToList();
            if (items.Count > 0) pair = items[0];
            if (items.Count > 1) fsb = items[1];
        }

        /// <summary>Emulated board: RTC CMOS, setup image at [bp], flash, the system module and awardext.</summary>
        private sealed class Machine
        {
            private readonly byte[] sys, ext;
            private readonly Info info;
            private readonly SetupItem pairItem, fsbItem;
            public byte[] Flash;
            public bool Strap;
            private readonly byte[] lo = new byte[128], hi = new byte[256];
            private const ushort Bp = 0x0400;
            private int slotOffset = -1;
            // CMOS bytes behind the table settings: staged in Setup, and saved in the RTC
            public readonly byte[] Staged = new byte[256], Saved = new byte[256];
            private readonly byte[] used;

            public Machine(byte[] sys, byte[] ext, byte[] image, Info info, SetupItem pairItem, SetupItem fsbItem)
            {
                this.sys = sys; this.ext = ext; this.info = info; this.pairItem = pairItem; this.fsbItem = fsbItem;
                Flash = (byte[])image.Clone();
                for (int i = 0; i < 256; i++) hi[i] = 0xFF;
                used = OverrideBits(info);
            }

            public void SetFlash(byte[] f) { Flash = (byte[])f.Clone(); }

            private int SlotOffset()
            {
                if (slotOffset >= 0) return slotOffset;
                int ptrAt = Flash.Length - 0x20 + (Strap ? 0x0C : 0x04);
                uint p = BitConverter.ToUInt32(Flash, ptrAt);
                slotOffset = (int)(p - (uint)(0x100000000L - Flash.Length));
                return slotOffset;
            }

            /// <summary>The staged CMOS as the hooks see it, with the profile, CPU Interface and FSB items in place.</summary>
            public byte[] StagedCmos(int pair, int fsb, int profile)
            {
                Bus bus;
                return Sub(NewCpu(pair, fsb, profile, profile, out bus).Mem, Bp, 256);
            }

            public byte[] Slot() { return Sub(Flash, SlotOffset(), 0x100); }

            private X86Cpu NewCpu(int pair, int fsb, int profile, int committedProfile, out Bus bus)
            {
                var cpu = new X86Cpu(0x110000);
                bus = new Bus(lo, hi) { Strap = Strap };
                cpu.Bus = bus;
                cpu.Load(0xE000, 0, sys);
                if (ext != null) cpu.Load(0x1000, 0, ext);
                cpu.Flash = Flash;
                cpu.R[5] = Bp;
                cpu.S[X86Cpu.SS] = 0; cpu.R[4] = 0x7000;
                for (int i = 0; i < 256; i++)
                {
                    if (used[i] == 0) continue;
                    cpu.Mem[Bp + i] = (byte)(Staged[i] & used[i]);
                    if (i < 0x80) lo[i] = (byte)(Saved[i] & used[i]);
                    else hi[i] = (byte)(Saved[i] & used[i]);
                }
                // RTC holds the committed values, [bp] the staged ones
                Put(cpu, pairItem, pair, true); Put(cpu, fsbItem, fsb, true);
                PutRaw(cpu, info.CmosIndex, info.CmosMask, committedProfile, false);
                PutRaw(cpu, info.CmosIndex, info.CmosMask, profile, true);
                // slot pointer the POST init keeps in the E000 shadow
                uint ptr = BitConverter.ToUInt32(Flash, Flash.Length - 0x20 + (Strap ? 0x0C : 0x04)) + 8;
                for (int i = 0; i < 4; i++) cpu.Mem[0xE0000 + info.SlotVar + i] = (byte)(ptr >> (8 * i));
                return cpu;
            }

            private void Put(X86Cpu cpu, SetupItem it, int value, bool both)
            {
                if (it == null || it.CmosMask == 0) return;
                PutWord(cpu, it.CmosIndex, it.CmosMask, value, both);
            }

            private void PutRaw(X86Cpu cpu, int idx, int mask, int value, bool staged)
            {
                int shift = 0;
                while (((mask >> shift) & 1) == 0) shift++;
                if (staged)
                {
                    byte v = cpu.Mem[Bp + idx];
                    cpu.Mem[Bp + idx] = (byte)((v & ~mask) | ((value << shift) & mask));
                }
                else if (idx < 0x80) lo[idx] = (byte)((lo[idx] & ~mask) | ((value << shift) & mask));
                else hi[idx] = (byte)((hi[idx] & ~mask) | ((value << shift) & mask));
            }

            private void PutWord(X86Cpu cpu, int idx, int mask, int value, bool both)
            {
                int shift = 0;
                while (((mask >> shift) & 1) == 0) shift++;
                int v = cpu.Mem[Bp + idx] | cpu.Mem[Bp + idx + 1] << 8;
                v = (v & ~mask) | ((value << shift) & mask);
                cpu.Mem[Bp + idx] = (byte)v; cpu.Mem[Bp + idx + 1] = (byte)(v >> 8);
                if (both && idx < 0x7F) { lo[idx] = (byte)v; lo[idx + 1] = (byte)(v >> 8); }
                if (mask == 0xFF && idx < 0x100) hi[idx] = (byte)value;
            }

            private string Run(X86Cpu cpu, int start, int exit)
            {
                cpu.S[X86Cpu.CS] = 0xE000;
                cpu.S[X86Cpu.DS] = 0; cpu.S[X86Cpu.ES] = 0;
                cpu.Ip = (uint)start;
                cpu.ExitSegment = 0xE000;
                cpu.ExitOffset = exit;
                cpu.InstructionLimit = 2000000;
                try
                {
                    while (!cpu.Exited && !cpu.Halted && cpu.Count < cpu.InstructionLimit)
                    {
                        if (cpu.S[X86Cpu.CS] == 0xF000 && cpu.Ip == (uint)info.ReadFn) { FlashRead(cpu); continue; }
                        if (info.WriteFn >= 0 && cpu.S[X86Cpu.CS] == 0xF000 && cpu.Ip == (uint)info.WriteFn) { FlashWrite(cpu); continue; }
                        cpu.Step();
                    }
                }
                catch (Exception ex) { return "emulation stopped: " + ex.Message; }
                if (!cpu.Exited) return "emulation did not reach E000:" + exit.ToString("X4");
                return null;
            }

            // The BIOS's flash read (F000 code, enters big real mode): ESI = offset | bank nibble, EDI = DI + ES*16,
            // ECX bytes (dwords copied). Emulated natively, then "ret".
            private void FlashRead(X86Cpu cpu)
            {
                uint esi = cpu.R[6];
                if ((esi & 0xFFFF0000) == 0) throw new EmuFault("flash read without the upper ESI bits");
                uint si = esi & 0xFFFF;
                bool plain = info.Small || (info.LowTarget && (cpu.R[7] & 0xF000) != 0);
                uint src = plain ? esi : 0xFFF80000u + ((si & 0xF) << 16) + (si & 0xFFF0);
                uint dst = (cpu.R[7] & 0xFFFF) + ((uint)cpu.S[X86Cpu.ES] << 4);
                // counting dwords, Award's "whole bank" (0FFFFh) runs on past it; the bytes behind it are not used
                uint count = info.Dwords ? Math.Min(cpu.R[1], 0x4000u) : cpu.R[1] >> 2;
                for (uint i = 0; i < count * 4; i++) cpu.Wr8(dst + i, cpu.Rd8(src + i));
                cpu.Ip = cpu.Pop(16);
            }

            // Direct: the update inside Save & Exit writes the bank at 3000:0 back (FFFCh bytes, like the read)
            private void FlashWrite(X86Cpu cpu)
            {
                if (info.Small) { WriteSmall(cpu); return; }
                if (cpu.S[X86Cpu.DS] != 0x3000 || cpu.R[6] != 0xFFFF0000u || cpu.R[7] != 0xFFFF0007u || cpu.R[1] != 0xFFFF)
                    throw new EmuFault("unexpected flash write");
                string error = Write(cpu.Mem, 0xFFFC);
                if (error != null) throw new EmuFault(error);
                writes++;
                cpu.Ip = cpu.Pop(16);
            }

            // 256 KB: ECX bytes from DS:SI to the address in EDI. Only the slot and the two checksums may differ from what is there.
            private void WriteSmall(X86Cpu cpu)
            {
                int bank = Flash.Length - 0x10000, slot = SlotOffset() - bank, from = (int)(cpu.R[6] & 0xFFFF), to = (int)(cpu.R[7] & 0xFFFF);
                if (cpu.S[X86Cpu.DS] != 0x3000 || cpu.R[7] >> 16 != 0xFFFF || from != to || (to & 0xFFF) != 0 || to + cpu.R[1] > SmallUpdate)
                    throw new EmuFault("unexpected flash write");
                for (int i = to; i < to + (int)cpu.R[1]; i++)
                {
                    if ((i < slot || i >= slot + 256) && i < SmallUpdate - 2 && Flash[bank + i] != cpu.Mem[0x30000 + i])
                        throw new EmuFault(string.Format("the update changed a byte outside the slot at {0:X}h", bank + i));
                    Flash[bank + i] = cpu.Mem[0x30000 + i];
                }
                writes++;
                cpu.Ip = cpu.Pop(16);
            }

            private const int SmallUpdate = 0xA000;

            // the sum the BIOS keeps at 9FFEh, without what the slot adds to it, and the same of the next byte without that sum
            private int SmallSums()
            {
                int end = Flash.Length - 0x10000 + SmallUpdate, sum = Flash[end - 2], outer = Flash[end - 1];
                return (byte)(sum - Slot().Sum(x => x)) | (byte)(outer - sum) << 8;
            }

            private string Write(byte[] memory, int length)
            {
                int bank = Flash.Length - 0x10000, at = SlotOffset() - bank;
                if (at < 0 || at > 0xFF00) return "POST slot outside top flash bank";
                for (int i = 0; i < length; i++)
                    if ((i < at || i >= at + 256) && Flash[bank + i] != memory[0x30000 + i])
                        return string.Format("POST changed a byte outside the slot at {0:X}h", bank + i);
                Buffer.BlockCopy(memory, 0x30000, Flash, bank, length);
                return null;
            }

            private int writes;              // by FlashWrite, in the last save
            private byte[] savedSlot;        // the slot after such a save, null = no write

            private const ushort ExitStub = 0xFFF0;   // E000:FFF0 is padding: used as the fake return address

            /// <summary>Save &amp; Exit: [bp] = staged values, RTC = committed. Returns whether CMOS FAh/FBh got AA55h
            /// (Direct: whether it wrote the table).</summary>
            public string Save(int pair, int fsb, int profile, int committed, out bool flagged, int stagedPair = -1)
            {
                flagged = false;
                Bus bus;
                var cpu = NewCpu(pair, fsb, profile, committed, out bus);
                if (stagedPair >= 0) Put(cpu, pairItem, stagedPair, false);
                hi[0xFA] = hi[0xFB] = 0xFF;
                cpu.Push(ExitStub, 16);
                writes = 0;
                if (info.Direct) Buffer.BlockCopy(Flash, Flash.Length - 4, cpu.Mem, 0x3FFFC, 4);      // not transferred, compared after the write on the Delta-ILSR
                int sums = info.Small ? SmallSums() : 0;
                string err = Run(cpu, info.CheckEntry, ExitStub);
                if (err != null) return "Save & Exit check: " + err;
                if (info.Small && sums != SmallSums()) return "Save & Exit left a wrong checksum";
                flagged = info.Direct ? writes > 0 : hi[0xFA] == 0xAA && hi[0xFB] == 0x55;
                savedSlot = writes > 0 ? Slot() : null;
                PutRaw(cpu, info.CmosIndex, info.CmosMask, profile, false);   // the save commits the value
                Buffer.BlockCopy(Staged, 0, Saved, 0, 256);
                return null;
            }

            /// <summary>
            /// POST update: runs from the bank read to after the copy, then writes the slot back like the BIOS. Direct: the save has done all
            /// that already, doing it again must not change anything.
            /// </summary>
            public string Update(int pair, int fsb, int profile, CopyPoint via = null)
            {
                Bus bus;
                var cpu = NewCpu(pair, fsb, profile, profile, out bus);
                var cp = via ?? info.Copies[0];
                int bank = Flash.Length - 0x10000;
                // The FFFFh bank request transfers FFFCh bytes via the dword reader.
                // Seed the last dword so we can detect stray writes there too.
                Buffer.BlockCopy(Flash, bank + 0xFFFC, cpu.Mem, 0x3FFFC, 4);
                string err;
                if (info.Small)
                {
                    // to its end: the checksums and both writes are part of it
                    cpu.Push(ExitStub, 16);
                    writes = 0;
                    int sums = SmallSums();
                    err = Run(cpu, cp.UpdateStart, ExitStub);
                    if (err != null) return "POST update: " + err;
                    if (writes == 0) return "the POST update wrote nothing";
                    if (sums != SmallSums()) return "the POST update left a wrong checksum";
                }
                else
                {
                    err = Run(cpu, cp.UpdateStart, cp.AfterCopy);
                    if (err != null) return "POST update: " + err;
                    err = Write(cpu.Mem, 0x10000);
                    if (err != null) return err;
                }
                if (savedSlot != null && !savedSlot.SequenceEqual(Slot())) return "Save & Exit wrote another table";
                savedSlot = null;
                hi[0xFA] = hi[0xFB] = 0xFF;
                return null;
            }

            /// <summary>Brings the slot to what the BIOS writes for these settings (first boot after a save).</summary>
        }

        private sealed class Bus : IX86Bus
        {
            private readonly byte[] lo, hi;
            private int l = -1, h = -1;
            private uint pciAddr;
            public bool Strap;
            public int Revision = 0xC1;
            public Bus(byte[] lo, byte[] hi) { this.lo = lo; this.hi = hi; }

            public uint PortIn(ushort port, int size)
            {
                switch (port)
                {
                    case 0x71: return l >= 0 ? lo[l & 0x7F] : 0u;
                    case 0x73: case 0x75: return h >= 0 ? hi[h & 0xFF] : 0u;
                    case 0x70: case 0x72: case 0x74: return 0;
                }
                if (port >= 0xCFC && port <= 0xCFF)
                {
                    uint v = PciRead(pciAddr & 0xFFFFFFFC);
                    v >>= (port - 0xCFC) * 8;
                    return size == 8 ? v & 0xFF : size == 16 ? v & 0xFFFF : v;
                }
                if (port == 0xCF8) return pciAddr;
                return 0;
            }

            private uint PciRead(uint addr)
            {
                int reg = (int)(addr & 0xFC);
                int devfn = (int)((addr >> 8) & 0xFF);
                if (devfn != 0) return 0;
                if (reg == 0x08) return 0x06000000u | (uint)Revision;
                if (reg == 0xF0) return Strap ? 0x0Fu : 0u;
                return 0;
            }

            public void PortOut(ushort port, int size, uint value)
            {
                switch (port)
                {
                    case 0x70: l = (int)(value & 0x7F); return;
                    case 0x72: case 0x74: h = (int)(value & 0xFF); return;
                    case 0x71: if (l >= 0) lo[l] = (byte)value; return;
                    case 0x73: case 0x75: if (h >= 0) hi[h] = (byte)value; return;
                    case 0xCF8: if (size == 32) pciAddr = value; return;
                }
            }

            public bool HandleInterrupt(X86Cpu cpu, byte vector) { return true; }
        }

        // ------------------------------------------------------------------ helpers

        private static int W(byte[] d, int o) { return d[o] | d[o + 1] << 8; }
        private static void WriteU16(byte[] d, int o, ushort v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }
        private static byte[] Sub(byte[] d, int o, int n) { var r = new byte[n]; Buffer.BlockCopy(d, o, r, 0, n); return r; }

        private static bool Matches(byte[] d, int o, byte[] sig)
        {
            if (o < 0 || o + sig.Length > d.Length) return false;
            for (int i = 0; i < sig.Length; i++) if (d[o + i] != sig[i]) return false;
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

        private static int FindLast(byte[] d, int from, int to, int[] pat)
        {
            int r = -1;
            for (int i = Math.Max(0, from); i + pat.Length <= Math.Min(to + pat.Length, d.Length) && i < to; i++)
            {
                int j = 0;
                while (j < pat.Length && (pat[j] < 0 || d[i + j] == pat[j])) j++;
                if (j == pat.Length) r = i;
            }
            return r;
        }
    }
}
