using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Early register writes: setup settings that are programmed right after the BIOS's own memory init, at the two
    /// post-memory-init spots the Command Rate hook uses, instead of by the option ROM (which runs much later, at POST).
    /// Meant for registers memory init itself programs, such as the S2K bus delays (D0F0 E4h) and the ROMSIP-mapped
    /// D0F3 bytes; the option ROM's late writes would come after the system has already run on the BIOS's values.
    ///
    /// Each spot ("mov si,ret / jmp next", or the Command Rate hook's "jmp stub") becomes "jmp stub". The stub reads
    /// each field's CMOS bits through ports 72h/73h and, unless they are 0 (Auto) or past the field's lookup table,
    /// writes the registers the same way the $NFT option ROM does:
    ///   reg = (reg &amp; ~mask) | ((v * multiplier) &amp; mask)          (relative: (reg + v * multiplier) &amp; mask)
    /// then runs the spot's original instructions (so a Command Rate hook still runs after it).
    ///
    /// There is no stack at that point (SS:SP points into the ROM), so the stub is straight-line code that only uses
    /// EAX, EDX and ESI; ESI is dead there (the code after the spot loads SI and the routine it calls starts with
    /// "shl esi,10h", which Detect checks). The field list is kept after the code ("$NFE" data) so the tool can read
    /// it back. Like the Command Rate hook, the E000 stub is inside the modules checksum: save through AwardBios.Build.
    /// </summary>
    public static partial class EarlyHook
    {
        public const int ImageSize = 0x80000;
        public const int MaxStub = 0x800;
        private const byte DataVersion = 1;
        private const byte GuardVersion = 2;       // data also holds the upper CMOS checksum range
        private const byte ParentGuardVersion = 3; // checksum also protects lower settings with upper parents
        private const byte GatesFlag = 0x40;       // version bit: each field is followed by its sub-item gates
        private const byte LowerGuardFlag = 0x20;  // version bit: settings in 40h-7Ah act only while Award's 40h-7Ah checksum (7Bh/7Ch) holds
        /// <summary>Award's lower CMOS checksum range (NF7 and AN7): 40h-7Ah summed into 7Bh/7Ch.</summary>
        public const int LowerFirst = 0x40, LowerCheck = 0x7B;
        internal static bool InLowerGuard(int index) { return index >= LowerFirst && index < LowerCheck; }
        private static readonly byte[] DataSignature = Encoding.ASCII.GetBytes("$NFE");

        // Shared layout (Dec 20 2026): one copy of the code in the top flash bank's free zeros, entered from both spots by
        // far jumps; it picks the way back by SS (each spot runs with SS = its own CS). The old layout (a near stub per
        // spot at the end of each 64 KB block, ~1.2 KB on NF7) is still read and removed.
        private static readonly byte[] SharedSignature = Encoding.ASCII.GetBytes("$NFF");
        private const byte SharedVersion = 1;
        // Version 2 (Dec 23 2026): the settings run at the end of memory init. At 200 MHz and above the BIOS loads 24 chipset
        // registers (drive strengths, slew rates, D0F3 40h-58h, 74h...) from a fixed table right after the old spots, and then
        // applies fixes for certain modules, so writes made at the old spots were lost. Both paths leave through
        // "mov ax,gs / mov ds,ax / jmp end", which is where the shared code is entered now. This also puts it after the Command
        // Rate hook, whose 1T step took 1 off a tDOE set in Setup (D0F1 94h) when it ran second.
        private const byte EndVersion = 2;
        private static readonly byte[] ExitJump = { 0x8C, 0xE8, 0x8E, 0xD8, 0xE9 };                                   // mov ax,gs / mov ds,ax / jmp near
        private static readonly byte[] ExitTarget = { 0x8C, 0xC8, 0x8E, 0xD0, 0x66, 0xC1, 0xEC, 0x10, 0xF8 };         // mov ax,cs / mov ss,ax / shr esp,10h / clc (then ret or retf)
        private const int ExitLength = 7;
        /// <summary>Shared code area (file offsets): above the ROMSIP profiles' records (they keep 16 KB below the boot block
        /// clear), below the Command Rate hook's F000 stub at 7DE00h.</summary>
        public const int SharedFloor = 0x7C000, SharedEnd = 0x7DE00;
        private const ushort SharedSegment = 0xF000;
        /// <summary>Real-mode address of a file offset (the 512 KB image ends at 1 MB: 60000h = E0000h).</summary>
        internal static int Phys(int file) { return file + 0x80000; }

        // Each stub ends just below this file offset (the Command Rate hook's fixed stub areas start there).
        private static readonly Dictionary<int, int> AreaEnd = new Dictionary<int, int> { { 0x60000, 0x6FE00 }, { 0x70000, 0x7DE00 } };

        public enum HookState { Unsupported, Ready, Applied }

        public sealed class Site
        {
            public int Offset;              // file offset of the spot
            public int Stub = -1;           // file offset of the applied stub
            public int Length;              // bytes of the applied stub (code + data)
            public byte[] Original;         // the spot's 6 bytes without this hook
            internal List<NftField> Fields;
            internal bool UnguardedParents;
            internal int GuardFirst = -1, GuardCheck = -1;
            internal bool LowerGuard;
            /// <summary>Code segment the spot runs in (CS base = spot - "mov si" return offset); 0 = legacy near stub.</summary>
            public ushort Cs;
            /// <summary>The applied code is the shared copy in the top bank (both sites name it).</summary>
            public bool Shared;
            /// <summary>The end of memory init (7 bytes, 8 on 256 KB images), not the post-memory-init spot (6 bytes).</summary>
            public bool AtEnd { get { return Original != null && Original.Length >= ExitLength; } }
            internal bool Small { get { return Original != null && Original.Length == SmallLength; } }
        }

        public sealed class Info
        {
            public HookState State;
            public string Reason;
            public List<Site> Sites = new List<Site>();
            public List<NftField> Fields = new List<NftField>();
            /// <summary>Upper CMOS checksum range the stub checks before upper-bank settings (-1 = none).</summary>
            public int GuardFirst = -1, GuardCheck = -1;
            /// <summary>Settings in 40h-7Ah are skipped while Award's lower checksum is wrong (cleared or garbage CMOS).</summary>
            public bool LowerGuard;
            /// <summary>The jumps at the end of memory init the settings are written at (empty = not found: the old spots are used).</summary>
            internal List<Site> Ends = new List<Site>();
            /// <summary>Applied at the old spots although this BIOS has the later ones: its 200 MHz table can undo the writes.</summary>
            public bool TooEarly { get { return State == HookState.Applied && Ends.Count > 0 && !Sites.Any(s => s.AtEnd); } }

            public string Describe()
            {
                switch (State)
                {
                    case HookState.Applied:
                        return string.Format("Applied: {0} setting{1} written after memory init ({2} at {3})", Fields.Count, Fields.Count == 1 ? "" : "s",
                            Sites.Any(s => s.Shared) ? "shared code" : "stubs",
                            string.Join(", ", Sites.Select(s => s.Stub).Distinct().Select(x => x.ToString("X") + "h")));
                    case HookState.Ready:
                        return "Not applied (spots at " + string.Join(", ", Sites.Select(s => s.Offset.ToString("X") + "h")) + ")";
                    default:
                        return "Not available: " + Reason;
                }
            }
        }

        // ------------------------------------------------------------------ detection

        public static Info Detect(byte[] img)
        {
            if (IsSmall(img)) return DetectSmall(img);
            var info = new Info();
            if (img == null || img.Length != ImageSize)
            {
                info.Reason = "needs a 256 or 512 KB image";
                return info;
            }
            var spots = HookSpots(img);
            if (spots.Count != 2)
            {
                info.Reason = string.Format("expected 2 post-memory-init spots, found {0}", spots.Count);
                return info;
            }

            var end = ReadEnd(img, spots);
            var found = end != null ? new Dictionary<int, Site>() : ReadAll(img, spots);
            int applied = 0;
            List<NftField> fields = null;
            foreach (int s in spots)
            {
                int blk = s & ~0xFFFF;
                if (!AreaEnd.ContainsKey(blk))
                {
                    info.Reason = string.Format("spot {0:X}h is not in the E000 or F000 block", s);
                    return info;
                }
                var site = new Site { Offset = s, Original = img.Skip(s).Take(6).ToArray() };
                Site hit;
                if (found.TryGetValue(s, out hit))
                {
                    site = hit;
                    applied++;
                }
                info.Sites.Add(site);
            }
            if (end != null)
            {
                applied = spots.Count;
                fields = end[0].Fields;
                info.GuardFirst = end[0].GuardFirst;
                info.GuardCheck = end[0].GuardCheck;
                info.LowerGuard = end[0].LowerGuard;
            }
            else if (applied > 0)
            {
                fields = found.Values.First().Fields;
                info.GuardFirst = found.Values.First().GuardFirst;
                info.GuardCheck = found.Values.First().GuardCheck;
                info.LowerGuard = found.Values.First().LowerGuard;
            }

            if (applied != 0 && applied != spots.Count)
            {
                info.Reason = "only one of the two spots carries the early hook";
                return info;
            }

            // The code after each spot must be what the stub assumes: the original "mov si / jmp", or the Command
            // Rate hook's jump, and a called routine that starts with "shl esi,10h" (ESI is free to use)
            byte[] plain = applied > 0 ? Strip(img) : img;
            // the Command Rate hook of the plain image, read once and only if a spot jumps to it
            var cr = new Lazy<CommandRateHook.Info>(() => CommandRateHook.Detect(plain));
            info.Ends = EndSites(plain, spots, cr);
            if (end != null && (info.Ends.Count != spots.Count || end.Any(x => !info.Ends.Any(y => y.Offset == x.Offset && y.Cs == x.Cs))))
            {
                info.Reason = "the end of memory init is not where the early hook was installed";
                return info;
            }
            foreach (var site in info.Sites)
            {
                string why = CheckChain(plain, site.Offset, cr);
                if (why != null)
                {
                    info.Reason = why;
                    return info;
                }
                if (applied == 0)
                {
                    int cs = SpotSegment(plain, site.Offset, cr);
                    if (cs < 0)
                    {
                        info.Reason = string.Format("the code segment at spot {0:X}h could not be worked out", site.Offset);
                        return info;
                    }
                    site.Cs = (ushort)cs;
                }
            }
            // Both paths must run in different segments: the shared code tells them apart by SS
            if (applied == 0 && info.Sites[0].Cs == info.Sites[1].Cs)
            {
                info.Reason = "both spots run in the same code segment";
                return info;
            }

            if (applied > 0)
            {
                info.State = HookState.Applied;
                info.Fields = fields;
                if (end != null) info.Sites = end;
            }
            else
            {
                if (!IsBlank(img, SharedEnd - 0x200, 0x200))
                {
                    info.Reason = string.Format("the area below {0:X}h in the top flash bank is not empty", SharedEnd);
                    return info;
                }
                info.State = HookState.Ready;
            }
            return info;
        }

        /// <summary>
        /// The spots this hook patches: CommandRateHook.FindSpots' ones, or, where the BIOS runs its own Command Rate code
        /// there (DFI LanParty: CMOS 64h bit 7), the "mov si / jmp" that code ends at. Newer DFI BIOSes (from 131 and 215) set their own
        /// memory timings in between, so there it stands further on (NativeEnd).
        /// </summary>
        internal static List<int> HookSpots(byte[] img)
        {
            var list = new List<int>();
            byte[] native = { 0xB0, 0x64, 0xE6, 0x72, 0xE4, 0x73, 0x24, 0x80, 0xA8, 0x80, 0x75 };
            foreach (int s in CommandRateHook.FindSpots(img))
            {
                int spot = s;
                if (Matches(img, s, native))
                {
                    int t = s + 12 + (sbyte)img[s + 11];
                    if (t > s && t + 6 <= img.Length &&
                        ((img[t] == 0xBE && img[t + 3] == 0xE9) || (img[t] == 0xEA && img[t + 5] == 0x90) ||
                         (img[t] == 0xE9 && img[t + 3] == 0x90 && img[t + 4] == 0x90 && img[t + 5] == 0x90))) spot = t;
                    else
                    {
                        int end = NativeEnd(img, s);
                        if (end >= 0) spot = end;
                    }
                }
                list.Add(spot);
            }
            return list;
        }

        /// <summary>
        /// The "mov si,return / jmp" behind the BIOS's own code at a spot, or -1: the only one within 400h bytes that stands right before
        /// "jmp short / ExitTarget" and whose return offset fits the segment the retry loop before the spot runs in ("mov sp,spot-8").
        /// </summary>
        private static int NativeEnd(byte[] img, int spot)
        {
            if (spot < 14 || img[spot - 14] != 0xBC) return -1;
            int ip = ReadU16(img, spot - 13) + 8, hit = -1;
            int limit = Math.Min(spot + 0x400, (spot | 0xFFFF) + 1 - ExitTarget.Length);
            for (int i = spot; i + 8 < limit; i++)
            {
                if (img[i] != 0xBE || img[i + 3] != 0xE9 || img[i + 6] != 0xEB || !Matches(img, i + 8, ExitTarget)) continue;
                if (hit >= 0 || ReadU16(img, i + 1) != ((ip + i - spot + 6) & 0xFFFF)) return -1;
                hit = i;
            }
            return hit;
        }

        /// <summary>
        /// The segment the code at a spot runs in, from the return offset its "mov si" loads (= the spot + 6 in that
        /// segment); for a spot the Command Rate hook took over, from that hook's record. -1 = unknown.
        /// </summary>
        private static int SpotSegment(byte[] plain, int spot, Lazy<CommandRateHook.Info> hook)
        {
            int si;
            if (plain[spot] == 0xBE && plain[spot + 3] == 0xE9) si = ReadU16(plain, spot + 1);
            else if (plain[spot] == 0xE9 || plain[spot] == 0xEA)
            {
                var cr = hook.Value;
                var site = cr.State == CommandRateHook.HookState.Applied ? cr.Sites.FirstOrDefault(x => x.Offset == spot) : null;
                if (site == null) return -1;
                si = site.ReturnSi;
            }
            else return -1;
            int baseAddr = Phys(spot + 6) - si;
            if ((baseAddr & 0x0F) != 0 || baseAddr < 0 || baseAddr > 0xFFFF0) return -1;
            int cs = baseAddr >> 4;
            int ip = Phys(spot) - baseAddr;
            return ip >= 0 && ip < 0x10000 ? cs : -1;
        }

        private static string CheckChain(byte[] img, int spot, Lazy<CommandRateHook.Info> hook)
        {
            int blk = spot & ~0xFFFF;
            int next;
            if (img[spot] == 0xBE && img[spot + 3] == 0xE9)
                next = blk | ((spot + 6 + (short)ReadU16(img, spot + 4)) & 0xFFFF);
            else if (img[spot] == 0xE9 || img[spot] == 0xEA)     // the stub, or the one both spots share
            {
                var cr = hook.Value;
                var site = cr.State == CommandRateHook.HookState.Applied ? cr.Sites.FirstOrDefault(x => x.Offset == spot) : null;
                if (site == null) return string.Format("spot {0:X}h jumps somewhere unknown (not the Command Rate hook)", spot);
                next = site.Next;
            }
            else return string.Format("spot {0:X}h holds unexpected code", spot);

            if (!(img[next] == 0x66 && img[next + 1] == 0xC1 && img[next + 2] == 0xE6 && img[next + 3] == 0x10))
                return string.Format("the routine after spot {0:X}h ({1:X}h) does not start with 'shl esi,10h', so ESI may be in use", spot, next);
            return null;
        }

        /// <summary>A copy of the image with the spots as they are without this hook (stubs left in place).</summary>
        public static byte[] Strip(byte[] img)
        {
            var copy = (byte[])img.Clone();
            if (IsSmall(img))
            {
                foreach (var site in ReadSmall(img) ?? new List<Site>())
                    Buffer.BlockCopy(site.Original, 0, copy, site.Offset, site.Original.Length);
                return copy;
            }
            if (img == null || img.Length != ImageSize) return copy;
            var spots = HookSpots(img);
            foreach (var site in ReadEnd(img, spots) ?? ReadAll(img, spots).Values.ToList())
                Buffer.BlockCopy(site.Original, 0, copy, site.Offset, site.Original.Length);
            return copy;
        }

        /// <summary>
        /// The jumps that leave memory init, one per spot (plain = the image without this hook): "mov ax,gs / mov ds,ax /
        /// jmp end" in the spot's 64 KB block, where end is the code a few bytes after the spot that restores SS and SP and
        /// returns. Empty unless each spot has exactly one.
        /// </summary>
        private static List<Site> EndSites(byte[] plain, List<int> spots, Lazy<CommandRateHook.Info> hook)
        {
            var list = new List<Site>();
            foreach (int spot in spots)
            {
                int blk = spot & ~0xFFFF, hit = -1, cs = SpotSegment(plain, spot, hook);
                if (cs < 0) return new List<Site>();
                for (int i = spot; i + ExitLength <= blk + 0x10000; i++)
                {
                    if (!Matches(plain, i, ExitJump)) continue;
                    int t = i + ExitLength + (short)ReadU16(plain, i + 5);
                    if (t < spot + 6 || t > spot + 0x40) continue;
                    // Some MSI BIOSes go through one more routine first: mov si,next / jmp routine, back at next
                    if (plain[t] == 0xBE && plain[t + 3] == 0xE9 && ReadU16(plain, t + 1) == ((t + 6 + 0x80000 - (cs << 4)) & 0xFFFF)) t += 6;
                    if (!Matches(plain, t, ExitTarget)) continue;
                    byte ret = plain[t + ExitTarget.Length];
                    if (ret != 0xC3 && ret != 0xCB) continue;
                    if (hit >= 0) return new List<Site>();
                    hit = i;
                }
                if (hit < 0) return new List<Site>();
                list.Add(new Site { Offset = hit, Original = plain.Skip(hit).Take(ExitLength).ToArray(), Cs = (ushort)cs, Shared = true });
            }
            return list;
        }

        // The version 2 layout: the data names the start of the code and every patched place. Null = not installed.
        private static List<Site> ReadEnd(byte[] img, List<int> spots)
        {
            for (int d = SharedFloor; d + 14 <= SharedEnd; d++)
            {
                if (!Matches(img, d, SharedSignature) || img[d + 4] != EndVersion) continue;
                try
                {
                    int p = d + 5;
                    byte flags = img[p++];
                    int gf = img[p] == 0xFF ? -1 : img[p];
                    int gc = img[p + 1] == 0xFF ? -1 : img[p + 1];
                    p += 2;
                    int code = SharedFloor + ReadU16(img, p);
                    p += 2;
                    int n = img[p++];
                    var sites = new List<Site>();
                    for (int i = 0; i < n; i++)
                    {
                        sites.Add(new Site { Offset = BitConverter.ToInt32(img, p), Cs = ReadU16(img, p + 4), Original = img.Skip(p + 6).Take(ExitLength).ToArray(), Shared = true });
                        p += 6 + ExitLength;
                    }
                    if (n != spots.Count) continue;
                    var list = Deserialize(img, ref p, (flags & GatesFlag) != 0);
                    bool lg = (flags & LowerGuardFlag) != 0;
                    byte[] built = BuildEnd(code, sites, list, gf, gc, lg);
                    if (code + built.Length > SharedEnd || !Matches(img, code, built)) continue;
                    if (sites.Any(x => !Matches(img, x.Offset, FarJump(x, code)))) continue;
                    foreach (var x in sites)
                    {
                        x.Stub = code;
                        x.Length = built.Length;
                        x.Fields = list;
                        x.GuardFirst = gf;
                        x.GuardCheck = gc;
                        x.LowerGuard = lg;
                    }
                    return sites;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IndexOutOfRangeException || ex is InvalidOperationException)
                {
                }
            }
            return null;
        }

        // What a patched place holds: jmp far to the shared code, then nops.
        private static byte[] FarJump(Site x, int code)
        {
            var b = new List<byte> { 0xEA };
            b.AddRange(BitConverter.GetBytes((ushort)(code - 0x70000)));
            b.AddRange(BitConverter.GetBytes(SharedSegment));
            while (b.Count < x.Original.Length) b.Add(0x90);
            return b.ToArray();
        }

        // Applied stubs by spot: the shared copy (far jumps), or the old per-spot stubs (the F000 stub keeps the field list,
        // the E000 one is checked against it).
        private static Dictionary<int, Site> ReadAll(byte[] img, List<int> spots)
        {
            var shared = ReadShared(img, spots);
            if (shared != null) return shared;
            var result = new Dictionary<int, Site>();
            List<NftField> fields = null;
            foreach (int s in spots.OrderByDescending(x => x))
            {
                if (img[s] != 0xE9 || img[s + 3] != 0x90 || img[s + 4] != 0x90 || img[s + 5] != 0x90) continue;
                int blk = s & ~0xFFFF;
                int target = blk | ((s + 3 + (short)ReadU16(img, s + 1)) & 0xFFFF);
                byte[] orig;
                List<NftField> f;
                int len, gf, gc;
                if (!ReadStub(img, target, s, fields, out orig, out f, out len, out gf, out gc, out bool unsafeParents, out bool lowerGuard)) continue;
                if (fields == null) fields = f;
                result[s] = new Site { Offset = s, Stub = target, Length = len, Original = orig, Fields = f, UnguardedParents = unsafeParents, GuardFirst = gf, GuardCheck = gc, LowerGuard = lowerGuard };
            }
            return result;
        }

        // The shared layout: every spot is "jmp far F000:code / nop" to the same code, whose data names the spots.
        private static Dictionary<int, Site> ReadShared(byte[] img, List<int> spots)
        {
            int code = -1;
            foreach (int s in spots)
            {
                if (s + 6 > img.Length || img[s] != 0xEA || img[s + 5] != 0x90) return null;
                int t = ((ReadU16(img, s + 3) << 4) + ReadU16(img, s + 1)) - 0x80000;
                if (code >= 0 && t != code) return null;
                code = t;
            }
            if (code < SharedFloor || code >= SharedEnd) return null;
            for (int d = code; d + SharedSignature.Length <= SharedEnd; d++)
            {
                if (!Matches(img, d, SharedSignature)) continue;
                try
                {
                    int p = d + 4;
                    if (img[p++] != SharedVersion) continue;
                    byte flags = img[p++];
                    int gf = img[p] == 0xFF ? -1 : img[p];
                    int gc = img[p + 1] == 0xFF ? -1 : img[p + 1];
                    p += 2;
                    int n = img[p++];
                    var sites = new List<Site>();
                    for (int i = 0; i < n; i++, p += 12)
                        sites.Add(new Site { Offset = BitConverter.ToInt32(img, p), Original = img.Skip(p + 4).Take(6).ToArray(), Cs = ReadU16(img, p + 10), Shared = true });
                    if (sites.Count != spots.Count || sites.Any(x => !spots.Contains(x.Offset))) continue;
                    var list = Deserialize(img, ref p, (flags & GatesFlag) != 0);
                    bool lg = (flags & LowerGuardFlag) != 0;
                    byte[] built = BuildShared(code, sites, list, gf, gc, lg);
                    if (code + built.Length > SharedEnd || !Matches(img, code, built)) continue;
                    var result = new Dictionary<int, Site>();
                    foreach (var x in sites)
                    {
                        x.Stub = code;
                        x.Length = built.Length;
                        x.Fields = list;
                        x.GuardFirst = gf;
                        x.GuardCheck = gc;
                        x.LowerGuard = lg;
                        result[x.Offset] = x;
                    }
                    return result;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IndexOutOfRangeException || ex is InvalidOperationException)
                {
                }
            }
            return null;
        }

        private static bool ReadStub(byte[] img, int stub, int spot, List<NftField> known, out byte[] orig, out List<NftField> fields, out int length,
            out int guardFirst, out int guardCheck, out bool unsafeParents, out bool lowerGuard)
        {
            unsafeParents = false;
            lowerGuard = false;
            orig = null;
            fields = null;
            length = 0;
            guardFirst = guardCheck = -1;
            int blk = spot & ~0xFFFF;
            int end;
            if ((stub & ~0xFFFF) != blk || !AreaEnd.TryGetValue(blk, out end) || stub >= end) return false;

            for (int d = stub; d + DataSignature.Length <= end; d++)
            {
                if (!Matches(img, d, DataSignature)) continue;
                try
                {
                    int p = d + 4;
                    byte ver = img[p++];
                    int v = ver & 0x1F;
                    bool lg = (ver & LowerGuardFlag) != 0;
                    bool withGates = (ver & GatesFlag) != 0;
                    if (v != DataVersion && v != GuardVersion && v != ParentGuardVersion) continue;
                    byte[] o = img.Skip(p).Take(6).ToArray();
                    p += 6;
                    int gf = -1, gc = -1;
                    if (v == GuardVersion || v == ParentGuardVersion) { gf = img[p]; gc = img[p + 1]; p += 2; }
                    List<NftField> list;
                    if ((ver & 0x80) != 0)
                    {
                        if (known == null) continue;
                        list = known;
                    }
                    else
                    {
                        int count = img[p++];
                        list = new List<NftField>();
                        for (int i = 0; i < count; i++)
                        {
                            var f = new NftField { CmosIndex = img[p], CmosMask = img[p + 1], Relative = (img[p + 2] & 1) != 0, Early = true };
                            int actions = img[p + 3], lut = img[p + 4];
                            p += 5;
                            for (int a = 0; a < actions; a++, p += 12)
                                f.Actions.Add(new NftAction { PciAddress = BitConverter.ToUInt32(img, p), WriteMask = BitConverter.ToUInt32(img, p + 4), Multiplier = BitConverter.ToUInt32(img, p + 8) });
                            for (int a = 0; a < lut; a++, p += 2) f.Lut.Add(ReadU16(img, p));
                            if (withGates)
                            {
                                int gates = img[p++];
                                for (int a = 0; a < gates; a++, p += 6)
                                    f.Gates.Add(new NftGate { ParentIndex = img[p], Kind = (LinkKind)(img[p + 1] & 3), ParentMask = ReadU16(img, p + 2), Value = ReadU16(img, p + 4) });
                            }
                            list.Add(f);
                        }
                        if (known != null && !SameFields(known, list)) continue;
                    }
                    byte[] built = BuildStub(stub & 0xFFFF, spot & 0xFFFF, o, list, (ver & 0x80) == 0, gf, gc, v != ParentGuardVersion, lg);
                    if (stub + built.Length > end || !Matches(img, stub, built)) continue;
                    unsafeParents = v != ParentGuardVersion && list.Any(f => f.CmosIndex < 0x80 && f.HasUpperParent);
                    guardFirst = gf;
                    guardCheck = gc;
                    lowerGuard = lg;
                    orig = o;
                    fields = list;
                    length = built.Length;
                    return true;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IndexOutOfRangeException || ex is InvalidOperationException)
                {
                }
            }
            return false;
        }

        private static bool SameFields(List<NftField> a, List<NftField> b)
        {
            return Serialize(a, true).SequenceEqual(Serialize(b, true));
        }

        // ------------------------------------------------------------------ patching

        /// <summary>Problems with fields for the early hook (empty = fine).</summary>
        public static List<string> Validate(IList<NftField> fields, int guardFirst = -1, int guardCheck = -1)
        {
            var errors = new List<string>();
            if (fields.Count > 255) errors.Add("At most 255 early settings.");
            foreach (var f in fields)
            {
                string n = string.Format("Early setting CMOS {0:X2}h/{1:X2}h", f.CmosIndex, f.CmosMask);
                if (f.CmosIndex >= 0x80 && (guardFirst < 0 || f.CmosIndex < guardFirst || f.CmosIndex >= guardCheck))
                    errors.Add(n + (guardFirst < 0 ? ": the CMOS index must be 00h-7Fh (enable the upper CMOS bank for 80h and up)." : string.Format(": the CMOS index must be 00h-7Fh or {0:X2}h-{1:X2}h.", guardFirst, guardCheck - 1)));
                if (f.CmosMask == 0 || !NftRom.IsContiguous(f.CmosMask)) errors.Add(n + ": the CMOS mask must be contiguous bits.");
                if (f.Actions.Count == 0) errors.Add(n + ": no register writes.");
                if (f.Actions.Count > 255 || f.Lut.Count > 255) errors.Add(n + ": too many register writes or lookup values.");
                if (!f.ParentsInRange(guardFirst, guardCheck)) errors.Add(n + ": upper CMOS parent outside the checksum range.");
                if (f.Gates.Count > 255 || f.Gates.Any(g => g.ParentMask == 0)) errors.Add(n + ": bad parent conditions.");
                if (f.Actions.Any(a => (!a.IsRomsip && (a.PciAddress & 0x80000003u) != 0x80000000u) || a.WriteMask == 0))
                    errors.Add(n + ": a register write has a bad PCI address or an empty mask.");
            }
            return errors;
        }

        /// <summary>
        /// Hooks both spots (in place) with the given fields: one shared copy of the code in the top flash bank
        /// (SharedFloor..SharedEnd), entered from each spot by a far jump. The image must not carry the early hook (Remove
        /// first). floorE000 is no longer used (the old layout's E000 stub had to stay above the module area).
        /// Emulator-checked; throws if anything fails, leaving the image unchanged.
        /// </summary>
        public static List<string> Apply(byte[] img, IList<NftField> fields, int floorE000 = 0, int guardFirst = -1, int guardCheck = -1)
        {
            if (!fields.Any(f => f.NeedsUpper)) guardFirst = guardCheck = -1;
            var errors = Validate(fields, guardFirst, guardCheck);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
            if (fields.Count == 0) throw new InvalidOperationException("No early settings to write.");
            var info = Detect(img);
            if (info.State == HookState.Applied) throw new InvalidOperationException("The early hook is already applied");
            if (info.State != HookState.Ready) throw new InvalidOperationException("Early register writes: " + info.Reason);

            var list = fields.Select(f => { var c = f.Clone(); c.Early = true; return c; }).ToList();
            if (IsSmall(img)) return ApplySmall(img, info.Ends, list, guardFirst, guardCheck);
            var sites = info.Sites.Select(x => new Site { Offset = x.Offset, Original = x.Original, Cs = x.Cs, Shared = true }).ToList();
            bool atEnd = info.Ends.Count > 0;
            if (atEnd) sites = info.Ends;
            byte[] Code(int at) => atEnd ? BuildEnd(at, sites, list, guardFirst, guardCheck, true) : BuildShared(at, sites, list, guardFirst, guardCheck, true);
            int size = Code(SharedFloor).Length;
            int code = (SharedEnd - size) & ~0x0F;
            if (code < SharedFloor || !IsBlank(img, code, SharedEnd - code))
                throw new InvalidOperationException(string.Format(
                    "Early register writes: the {0} bytes of code for {1} settings do not fit in the free space at {2:X}h-{3:X}h. Use fewer early settings.",
                    size, list.Count, SharedFloor, SharedEnd));

            byte[] original = (byte[])img.Clone();
            byte[] built = Code(code);
            Buffer.BlockCopy(built, 0, img, code, built.Length);
            var log = new List<string>();
            foreach (var x in sites)
            {
                byte[] jump = FarJump(x, code);
                Buffer.BlockCopy(jump, 0, img, x.Offset, jump.Length);
                x.Stub = code;
                x.Length = built.Length;
                x.GuardFirst = guardFirst;
                x.GuardCheck = guardCheck;
                x.LowerGuard = true;
                log.Add(string.Format("Early register writes: {3} {0:X}h (CS {1:X4}h) -> F000:{2:X4}h", x.Offset, x.Cs, ReadU16(jump, 1), x.AtEnd ? "end of memory init" : "spot"));
            }
            log.Add(string.Format("Early register writes: {0} bytes of code for {1} settings at {2:X}h ({3} bytes left)", built.Length, list.Count, code, code - SharedFloor));

            string error = Check(img, sites, list, log, guardFirst, guardCheck);
            if (error != null)
            {
                Buffer.BlockCopy(original, 0, img, 0, img.Length);
                throw new InvalidOperationException("Early register writes check failed, nothing changed: " + error);
            }
            return log;
        }

        /// <summary>Bytes of shared code (and data) these fields take; the room is SharedEnd - SharedFloor.</summary>
        public static int SharedSize(IList<NftField> fields, int guardFirst = -1, int guardCheck = -1)
        {
            var sites = new List<Site>
            {
                new Site { Offset = 0x6D000, Original = new byte[] { 0xBE, 0, 0, 0xE9, 0, 0 }, Cs = 0xED00 },
                new Site { Offset = 0x75000, Original = new byte[] { 0xBE, 0, 0, 0xE9, 0, 0 }, Cs = 0xF000 },
            };
            return BuildEnd(SharedFloor, sites.Select(x => new Site { Offset = x.Offset, Cs = x.Cs, Original = ExitJump.Concat(new byte[2]).ToArray() }).ToList(),
                fields, guardFirst, guardCheck, true).Length;
        }

        /// <summary>Puts the spots back and blanks the stubs (in place).</summary>
        public static List<string> Remove(byte[] img)
        {
            var info = Detect(img);
            if (info.State != HookState.Applied) throw new InvalidOperationException("The early hook is not applied");
            var log = new List<string>();
            var cleared = new HashSet<int>();
            foreach (var s in info.Sites)
            {
                byte fill = img[s.Stub - 1] == 0xFF ? (byte)0xFF : (byte)0x00;
                if (s.Shared && !s.Small) fill = 0x00;
                if (cleared.Add(s.Stub))
                    for (int i = 0; i < s.Length; i++) img[s.Stub + i] = fill;
                Buffer.BlockCopy(s.Original, 0, img, s.Offset, s.Original.Length);
                log.Add(string.Format("Early register writes removed at {0:X}h (stub {1:X}h cleared)", s.Offset, s.Stub));
            }
            return log;
        }

        // ------------------------------------------------------------------ code generation

        /// <summary>Stub at segment offset stubOfs for the spot at spotOfs: code, the spot's original instructions, data.</summary>
        private static byte[] BuildStub(int stubOfs, int spotOfs, byte[] orig, IList<NftField> fields, bool withFields, int guardFirst = -1, int guardCheck = -1, bool legacy = false,
            bool lowerGuard = false)
        {
            var b = new List<byte>(BuildBody(fields, guardFirst, guardCheck, legacy, lowerGuard));
            bool guardedParents = !legacy && fields.Any(f => f.CmosIndex < 0x80 && f.HasUpperParent);
            var upper = fields.Where(x => x.CmosIndex >= 0x80).ToList();

            // The spot's own instructions, with the jump re-aimed from here
            if (orig[0] == 0xBE && orig[3] == 0xE9)
            {
                int target = (spotOfs + 6 + (short)(orig[4] | orig[5] << 8)) & 0xFFFF;
                b.Add(0xBE); b.Add(orig[1]); b.Add(orig[2]);
                b.Add(0xE9);
                b.AddRange(BitConverter.GetBytes((ushort)(target - (stubOfs + b.Count + 2))));
            }
            else if (orig[0] == 0xE9)
            {
                int target = (spotOfs + 3 + (short)(orig[1] | orig[2] << 8)) & 0xFFFF;
                b.Add(0xE9);
                b.AddRange(BitConverter.GetBytes((ushort)(target - (stubOfs + b.Count + 2))));
            }
            else throw new InvalidOperationException("The spot holds unexpected code");

            // Data: the spot's original bytes, and (in the F000 stub only, to save room in E000) the field list
            b.AddRange(DataSignature);
            byte ver = guardedParents ? ParentGuardVersion : upper.Count > 0 ? GuardVersion : DataVersion;
            if (lowerGuard) ver |= LowerGuardFlag;
            bool gated = fields.Any(f => f.Gates.Count > 0);
            if (gated) ver |= GatesFlag;
            b.Add(withFields ? ver : (byte)(ver | 0x80));
            b.AddRange(orig.Take(6));
            if (upper.Count > 0 || guardedParents) { b.Add((byte)guardFirst); b.Add((byte)guardCheck); }
            if (withFields) b.AddRange(Serialize(fields, gated));
            return b.ToArray();
        }

        /// <summary>
        /// The register writes of the fields as straight-line code that uses only EAX, EDX and ESI and no stack: each field
        /// reads its CMOS bits through 72h/73h; upper-bank settings (and lower ones with upper parents) run only while the
        /// upper checksum holds, settings in 40h-7Ah (lowerGuard) only while Award's 40h-7Ah checksum holds.
        /// Shared by the early hook (both layouts) and the late POST hook (LateHook).
        /// </summary>
        internal static byte[] BuildBody(IList<NftField> fields, int guardFirst, int guardCheck, bool legacy, bool lowerGuard)
        {
            var b = new List<byte>();
            bool guardedParents = !legacy && fields.Any(f => f.CmosIndex < 0x80 && f.HasUpperParent);
            byte[] Wrap(byte[] code, int first, int check)
            {
                byte[] g = UpperCmos.GuardNoStack(first, check);
                g[g.Length - 2] = (byte)code.Length;
                g[g.Length - 1] = (byte)(code.Length >> 8);
                return g.Concat(code).ToArray();
            }
            void Guarded(IEnumerable<byte> payload)
            {
                if (guardFirst < 0) throw new InvalidOperationException("Upper CMOS settings need the upper bank's checksum range");
                b.AddRange(Wrap(payload.ToArray(), guardFirst, guardCheck));
            }

            if (!lowerGuard)
            {
                // Preserve write order even when a lower setting has an upper parent.
                foreach (var f in fields.Where(x => x.CmosIndex < 0x80))
                    if (guardedParents && f.HasUpperParent) Guarded(FieldCode(f));
                    else b.AddRange(FieldCode(f));
            }
            else
            {
                // Same order; consecutive settings with the same guards share one checksum loop. A setting in 40h-7Ah
                // runs only when Award's lower checksum holds (inner), one with an upper parent also needs the upper one.
                var lower = fields.Where(x => x.CmosIndex < 0x80).ToList();
                for (int i = 0; i < lower.Count; )
                {
                    bool up = guardedParents && lower[i].HasUpperParent, lo = InLowerGuard(lower[i].CmosIndex);
                    var code = new List<byte>();
                    for (; i < lower.Count && (guardedParents && lower[i].HasUpperParent) == up && InLowerGuard(lower[i].CmosIndex) == lo; i++)
                        code.AddRange(FieldCode(lower[i]));
                    byte[] c = code.ToArray();
                    if (lo) c = Wrap(c, LowerFirst, LowerCheck);
                    if (up) Guarded(c); else b.AddRange(c);
                }
            }
            var upper = fields.Where(x => x.CmosIndex >= 0x80).ToList();
            if (upper.Count > 0) Guarded(upper.SelectMany(f => FieldCode(f)));
            return b.ToArray();
        }

        /// <summary>
        /// The shared code at file offset code (top bank, run as F000): the fields' writes, then for each spot (told apart
        /// by SS, which each spot path set to its own CS) its original instructions with the jump made far, then the data:
        /// "$NFF", version, flags (40h gates, 20h lower guard), upper guard first/check (FFh = none), spot count,
        /// per spot dd file offset / 6 original bytes / dw CS, then the field list.
        /// </summary>
        private static byte[] BuildShared(int code, IList<Site> sites, IList<NftField> fields, int guardFirst, int guardCheck, bool lowerGuard)
        {
            var b = new List<byte>(BuildBody(fields, guardFirst, guardCheck, false, lowerGuard));
            AddExits(b, sites);

            b.AddRange(SharedSignature);
            b.Add(SharedVersion);
            bool gated = fields.Any(f => f.Gates.Count > 0);
            byte flags = (byte)((gated ? GatesFlag : 0) | (lowerGuard ? LowerGuardFlag : 0));
            b.Add(flags);
            b.Add(guardFirst < 0 ? (byte)0xFF : (byte)guardFirst);
            b.Add(guardCheck < 0 ? (byte)0xFF : (byte)guardCheck);
            b.Add((byte)sites.Count);
            foreach (var x in sites)
            {
                b.AddRange(BitConverter.GetBytes(x.Offset));
                b.AddRange(x.Original.Take(6));
                b.AddRange(BitConverter.GetBytes(x.Cs));
            }
            b.AddRange(Serialize(fields, gated));
            return b.ToArray();
        }

        // For each site (told apart by SS = its CS): its original instructions with the jump made far
        private static void AddExits(List<byte> b, IList<Site> sites)
        {
            for (int i = 0; i < sites.Count; i++)
            {
                var x = sites[i];
                byte[] o = x.Original;
                int ip = Phys(x.Offset) - (x.Cs << 4);
                var exit = new List<byte>();
                int target;
                if (x.AtEnd)
                {
                    target = (ip + ExitLength + (short)(o[5] | o[6] << 8)) & 0xFFFF;
                    exit.AddRange(o.Take(4));                                            // mov ax,gs / mov ds,ax
                }
                else if (o[0] == 0xBE && o[3] == 0xE9)
                {
                    target = (ip + 6 + (short)(o[4] | o[5] << 8)) & 0xFFFF;
                    exit.Add(0xBE); exit.Add(o[1]); exit.Add(o[2]);                       // mov si,ret
                }
                else if (o[0] == 0xE9) target = (ip + 3 + (short)(o[1] | o[2] << 8)) & 0xFFFF;   // the Command Rate hook's stub
                else if (o[0] == 0xEA) target = -1;                                                         // the one both its spots share
                else throw new InvalidOperationException("The spot holds unexpected code");
                if (target < 0) exit.AddRange(o.Take(5));
                else { exit.Add(0xEA); exit.AddRange(BitConverter.GetBytes((ushort)target)); exit.AddRange(BitConverter.GetBytes(x.Cs)); }   // jmp far cs:target
                if (i < sites.Count - 1)
                {
                    b.AddRange(new byte[] { 0x8C, 0xD0, 0x3D });                         // mov ax,ss / cmp ax,cs
                    b.AddRange(BitConverter.GetBytes(x.Cs));
                    b.Add(0x75); b.Add((byte)exit.Count);                                // jne next
                }
                b.AddRange(exit);
            }
        }

        /// <summary>
        /// The version 2 shared code: the writes and the way back, then the data: "$NFF", version 2, flags, upper guard first/check,
        /// dw code start (from SharedFloor), site count, per site dd file offset / dw CS / 7 original bytes, then the fields.
        /// </summary>
        private static byte[] BuildEnd(int code, IList<Site> sites, IList<NftField> fields, int guardFirst, int guardCheck, bool lowerGuard)
        {
            var b = new List<byte>(BuildBody(fields, guardFirst, guardCheck, false, lowerGuard));
            AddExits(b, sites);

            b.AddRange(SharedSignature);
            b.Add(EndVersion);
            bool gated = fields.Any(f => f.Gates.Count > 0);
            b.Add((byte)((gated ? GatesFlag : 0) | (lowerGuard ? LowerGuardFlag : 0)));
            b.Add(guardFirst < 0 ? (byte)0xFF : (byte)guardFirst);
            b.Add(guardCheck < 0 ? (byte)0xFF : (byte)guardCheck);
            b.AddRange(BitConverter.GetBytes((ushort)(code - SharedFloor)));
            b.Add((byte)sites.Count);
            foreach (var x in sites)
            {
                b.AddRange(BitConverter.GetBytes(x.Offset));
                b.AddRange(BitConverter.GetBytes(x.Cs));
                b.AddRange(x.Original);
            }
            b.AddRange(Serialize(fields, gated));
            return b.ToArray();
        }

        /// <summary>Reads a field list written by Serialize; p ends past it.</summary>
        internal static List<NftField> Deserialize(byte[] img, ref int p, bool gates)
        {
            int count = img[p++];
            var list = new List<NftField>();
            for (int i = 0; i < count; i++)
            {
                var f = new NftField { CmosIndex = img[p], CmosMask = img[p + 1], Relative = (img[p + 2] & 1) != 0, Early = true };
                int actions = img[p + 3], lut = img[p + 4];
                p += 5;
                for (int a = 0; a < actions; a++, p += 12)
                    f.Actions.Add(new NftAction { PciAddress = BitConverter.ToUInt32(img, p), WriteMask = BitConverter.ToUInt32(img, p + 4), Multiplier = BitConverter.ToUInt32(img, p + 8) });
                for (int a = 0; a < lut; a++, p += 2) f.Lut.Add(ReadU16(img, p));
                if (gates)
                {
                    int n = img[p++];
                    for (int a = 0; a < n; a++, p += 6)
                        f.Gates.Add(new NftGate { ParentIndex = img[p], Kind = (LinkKind)(img[p + 1] & 3), ParentMask = ReadU16(img, p + 2), Value = ReadU16(img, p + 4) });
                }
                list.Add(f);
            }
            return list;
        }

        internal static byte[] Serialize(IList<NftField> fields, bool gates)
        {
            var b = new List<byte> { (byte)fields.Count };
            foreach (var f in fields)
            {
                b.Add(f.CmosIndex);
                b.Add(f.CmosMask);
                b.Add((byte)(f.Relative ? 1 : 0));
                b.Add((byte)f.Actions.Count);
                b.Add((byte)f.Lut.Count);
                foreach (var a in f.Actions)
                {
                    b.AddRange(BitConverter.GetBytes(a.PciAddress));
                    b.AddRange(BitConverter.GetBytes(a.WriteMask));
                    b.AddRange(BitConverter.GetBytes(a.Multiplier));
                }
                foreach (ushort v in f.Lut) b.AddRange(BitConverter.GetBytes(v));
                if (!gates) continue;
                b.Add((byte)f.Gates.Count);
                foreach (var g in f.Gates)
                {
                    b.Add(g.ParentIndex);
                    b.Add((byte)g.Kind);
                    b.AddRange(BitConverter.GetBytes(g.ParentMask));
                    b.AddRange(BitConverter.GetBytes(g.Value));
                }
            }
            return b.ToArray();
        }

        private static int Shift(byte mask)
        {
            int s = 0;
            while (s < 8 && (mask & (1 << s)) == 0) s++;
            return s;
        }

        // One field: read the CMOS bits, skip on 0 (or past the LUT), value in ESI, then each register write
        internal static byte[] FieldCode(NftField f)
        {
            // ROMSIP table writes are only listed here; RomsipOverrides carries them out before the reset
            var registers = f.Actions.Where(a => !a.IsRomsip).ToList();
            if (registers.Count == 0 && f.Actions.Count != 0) return new byte[0];
            var body = new List<byte>();
            int sh = Shift(f.CmosMask);
            if (sh > 0) body.AddRange(new byte[] { 0xC0, 0xE8, (byte)sh });           // shr al,sh
            body.AddRange(new byte[] { 0x66, 0x0F, 0xB6, 0xF0 });                       // movzx esi,al

            var actions = new List<byte>();
            foreach (var a in registers)
            {
                actions.Add(0x66); actions.Add(0xB8); actions.AddRange(BitConverter.GetBytes(a.PciAddress));   // mov eax,addr
                actions.AddRange(new byte[] { 0xBA, 0xF8, 0x0C, 0x66, 0xEF });                                // mov dx,0CF8h / out dx,eax
                actions.AddRange(new byte[] { 0xB2, 0xFC, 0x66, 0xED });                                      // mov dl,0FCh / in eax,dx
                actions.AddRange(new byte[] { 0x66, 0x69, 0xD6 }); actions.AddRange(BitConverter.GetBytes(a.Multiplier)); // imul edx,esi,mult
                if (f.Relative) actions.AddRange(new byte[] { 0x66, 0x01, 0xC2 });                            // add edx,eax
                actions.AddRange(new byte[] { 0x66, 0x81, 0xE2 }); actions.AddRange(BitConverter.GetBytes(a.WriteMask));  // and edx,mask
                actions.AddRange(new byte[] { 0x66, 0x25 }); actions.AddRange(BitConverter.GetBytes(~a.WriteMask));       // and eax,~mask
                actions.AddRange(new byte[] { 0x66, 0x09, 0xD0 });                                            // or eax,edx
                actions.AddRange(new byte[] { 0xBA, 0xFC, 0x0C, 0x66, 0xEF });                                // mov dx,0CFCh / out dx,eax
            }

            int step;
            if (f.Lut.Count > 0 && IsLinear(f.Lut, out step))
            {
                // Evenly spaced values (the usual "option n = n-1"): cmp al,n / ja skip / ESI = step*v + (lut[0]-step)
                int n = f.Lut.Count;
                var conv = new List<byte>();
                int c = f.Lut[0] - step;
                if (step != 1) { conv.AddRange(new byte[] { 0x66, 0x69, 0xF6 }); conv.AddRange(BitConverter.GetBytes(step)); }   // imul esi,esi,step
                if (c == -1) conv.AddRange(new byte[] { 0x66, 0x4E });                                                            // dec esi
                else if (c != 0) { conv.AddRange(new byte[] { 0x66, 0x81, 0xC6 }); conv.AddRange(BitConverter.GetBytes(c)); }    // add esi,c
                body.AddRange(new byte[] { 0x3C, (byte)n, 0x0F, 0x87 });
                body.AddRange(BitConverter.GetBytes((ushort)(conv.Count + actions.Count)));
                body.AddRange(conv);
            }
            else if (f.Lut.Count > 0)
            {
                // cmp al,i / jne next / mov si,lut[i-1] / jmp have ... then jmp skip (past the table = like Auto)
                int n = f.Lut.Count;
                for (int i = 0; i < n; i++)
                {
                    body.AddRange(new byte[] { 0x3C, (byte)(i + 1), 0x75, 0x06, 0xBE });
                    body.AddRange(BitConverter.GetBytes(f.Lut[i]));
                    body.Add(0xE9);
                    body.AddRange(BitConverter.GetBytes((ushort)(10 * (n - i - 1) + 3)));
                }
                body.Add(0xE9);
                body.AddRange(BitConverter.GetBytes((ushort)actions.Count));
            }
            body.AddRange(actions);

            var b = new List<byte> { 0xB0, f.CmosIndex, 0xE6, 0x72, 0xE4, 0x73, 0x24, f.CmosMask, 0x0F, 0x84 };   // mov al,idx / out 72h / in al,73h / and al,mask / jz skip
            b.AddRange(BitConverter.GetBytes((ushort)body.Count));
            b.AddRange(body);
            return GateCode(f.Gates, b);
        }

        // Sub-item gates in front of a field's code: each reads the parent's two CMOS bytes (raw, like the option ROM),
        // masks and shifts them, compares with the value and jumps past the field when the parent disables it.
        internal static byte[] GateCode(IList<NftGate> gates, List<byte> field, int skipAfter = 0)
        {
            if (gates.Count == 0) return field.ToArray();
            var blocks = new List<List<byte>>();
            foreach (var g in gates)
            {
                int sh = 0;
                while (sh < 16 && (g.ParentMask & (1 << sh)) == 0) sh++;
                var c = new List<byte> { 0xB0, (byte)(g.ParentIndex + 1), 0xE6, 0x72, 0xE4, 0x73, 0x88, 0xC4,   // mov al,idx+1 / out 72h / in al,73h / mov ah,al
                                         0xB0, g.ParentIndex, 0xE6, 0x72, 0xE4, 0x73, 0x25 };                  // mov al,idx / out 72h / in al,73h / and ax,
                c.AddRange(BitConverter.GetBytes(g.ParentMask));
                if (sh > 0) c.AddRange(new byte[] { 0xC1, 0xE8, (byte)sh });                                    // shr ax,sh
                c.Add(0x3D); c.AddRange(BitConverter.GetBytes(g.Value));                                       // cmp ax,value
                c.Add(0x0F);
                switch (g.Kind)                                                                                // skip when the children are disabled
                {
                    case LinkKind.EnableWhenEqual: c.Add(0x85); break;    // jne
                    case LinkKind.DisableWhenEqual: c.Add(0x84); break;   // je
                    case LinkKind.DisableWhenBelow: c.Add(0x82); break;   // jb
                    default: c.Add(0x87); break;                          // ja
                }
                blocks.Add(c);
            }
            var r = new List<byte>();
            for (int i = 0; i < blocks.Count; i++)
            {
                int rest = blocks.Skip(i + 1).Sum(x => x.Count + 2) + field.Count + skipAfter;
                r.AddRange(blocks[i]);
                r.AddRange(BitConverter.GetBytes((ushort)rest));
            }
            r.AddRange(field);
            return r.ToArray();
        }

        private static bool IsLinear(List<ushort> lut, out int step)
        {
            step = lut.Count > 1 ? lut[1] - lut[0] : 1;
            for (int i = 1; i < lut.Count; i++) if (lut[i] - lut[i - 1] != step) return false;
            return true;
        }

        // ------------------------------------------------------------------ reference model

        /// <summary>What the stub does to the registers for these CMOS bytes (the $NFT semantics).</summary>
        public static void Model(IList<NftField> fields, Func<int, byte> cmos, Dictionary<uint, uint> regs, List<uint> writes, int guardFirst = -1, int guardCheck = -1,
            bool lowerGuard = false, bool unguarded = false)
        {
            bool upperOk = unguarded || guardFirst >= 0 && UpperCmos.ChecksumOk(cmos, guardFirst, guardCheck);
            bool lowerOk = !lowerGuard || UpperCmos.ChecksumOk(cmos, LowerFirst, LowerCheck);
            foreach (var f in fields.Where(x => x.CmosIndex < 0x80).Concat(fields.Where(x => x.CmosIndex >= 0x80 && upperOk)))
            {
                if (!lowerOk && InLowerGuard(f.CmosIndex)) continue;
                if (f.HasUpperParent && !upperOk) continue;
                uint v = (uint)((cmos(f.CmosIndex) & f.CmosMask) >> Shift(f.CmosMask));
                if (v == 0) continue;
                if (!NftGate.AllAllow(f.Gates, cmos)) continue;
                if (f.Lut.Count > 0)
                {
                    if (v > f.Lut.Count) continue;
                    v = f.Lut[(int)v - 1];
                }
                foreach (var a in f.Actions.Where(x => !x.IsRomsip))
                {
                    uint r;
                    regs.TryGetValue(a.PciAddress, out r);
                    uint p = unchecked(v * a.Multiplier);
                    uint n = (r & ~a.WriteMask) | ((f.Relative ? unchecked(r + p) : p) & a.WriteMask);
                    regs[a.PciAddress] = n;
                    writes.Add(a.PciAddress);
                }
            }
        }

        // ------------------------------------------------------------------ emulator check

        private sealed class CheckBus : IX86Bus
        {
            public byte[] Cmos = new byte[256];
            public byte LastIndex;
            public uint Address;
            public readonly Dictionary<uint, uint> Pci = new Dictionary<uint, uint>();
            public readonly List<uint> Writes = new List<uint>();
            public string Bad;

            public uint PortIn(ushort port, int size)
            {
                if (port == 0x73) return Cmos[LastIndex];
                if (port == 0xCFC && size == 32) { uint v; return Pci.TryGetValue(Address, out v) ? v : 0u; }
                Bad = Bad ?? string.Format("read port {0:X}h", port);
                return 0;
            }

            public void PortOut(ushort port, int size, uint value)
            {
                if (port == 0x72) LastIndex = (byte)value;
                else if (port == 0xCF8 && size == 32) Address = value;
                else if (port == 0xCFC && size == 32) { Pci[Address] = value; Writes.Add(Address); }
                else Bad = Bad ?? string.Format("wrote port {0:X}h", port);
            }

            public bool HandleInterrupt(X86Cpu cpu, byte vector) { Bad = Bad ?? "interrupt"; return false; }
        }

        /// <summary>
        /// Runs each spot to where its original instructions jump, with random CMOS, PCI and register contents
        /// (1000 cases per spot): register writes must match Model, SI must be what the spot loads, and EBX, ECX, EDI,
        /// EBP, ESP and the segment registers must be untouched. Returns null when all pass.
        /// </summary>
        internal static string Check(byte[] img, List<Site> sites, List<NftField> fields, List<string> log, int guardFirst, int guardCheck,
            byte[] savedCmos = null)
        {
            var rnd = new Random(11);
            int cases = 0, failures = 0;
            string first = null;
            var addrs = fields.SelectMany(f => f.Actions.Where(a => !a.IsRomsip).Select(a => a.PciAddress)).Distinct().ToList();
            var idx = fields.Select(f => (int)f.CmosIndex).Distinct().ToList();
            var gates = fields.SelectMany(f => f.Gates).ToList();
            foreach (var s in sites)
            {
                int blk = s.Offset & ~0xFFFF;
                // Old layout: run the block as its own segment. Shared layout: the spot's real CS (SS = CS there)
                ushort seg = s.Cs != 0 ? s.Cs : blk == 0x60000 ? (ushort)0xE000 : (ushort)0xF000;
                int spotIp = s.Cs != 0 && !s.Small ? Phys(s.Offset) - (s.Cs << 4) : s.Offset & 0xFFFF;
                byte[] o = s.Original;
                int exit;
                ushort exitSeg = seg;
                int expSi = -1;
                if (s.Small) exit = spotIp + SmallLength;
                else if (s.AtEnd) exit = (spotIp + ExitLength + (short)(o[5] | o[6] << 8)) & 0xFFFF;
                else if (o[0] == 0xBE) { exit = (spotIp + 6 + (short)(o[4] | o[5] << 8)) & 0xFFFF; expSi = o[1] | o[2] << 8; }
                else if (o[0] == 0xEA) { exit = o[1] | o[2] << 8; exitSeg = (ushort)(o[3] | o[4] << 8); }
                else exit = (spotIp + 3 + (short)(o[1] | o[2] << 8)) & 0xFFFF;
                byte[] blockE = new byte[0x10000], blockF = new byte[0x10000];
                Buffer.BlockCopy(img, img.Length - 0x20000, blockE, 0, blockE.Length);
                Buffer.BlockCopy(img, img.Length - 0x10000, blockF, 0, blockF.Length);
                byte[] block = s.Cs != 0 ? null : blk == 0x60000 ? blockE : blockF;

                for (int t = 0; t < (savedCmos == null ? 1000 : 1); t++)
                {
                    var bus = new CheckBus();
                    rnd.NextBytes(bus.Cmos);
                    // Often Auto, sometimes in range: exercise both
                    foreach (int i in idx) if (rnd.Next(4) == 0) bus.Cmos[i] = 0;
                    // Parents often at, below or above the value a gate tests
                    foreach (var g in gates)
                    {
                        if (rnd.Next(2) == 0) continue;
                        int sh = 0;
                        while (sh < 16 && (g.ParentMask & (1 << sh)) == 0) sh++;
                        int v = Math.Max(0, g.Value + rnd.Next(3) - 1) << sh;
                        int raw = (bus.Cmos[g.ParentIndex] | bus.Cmos[(g.ParentIndex + 1) & 0xFF] << 8) & ~g.ParentMask | v & g.ParentMask;
                        bus.Cmos[g.ParentIndex] = (byte)raw;
                        bus.Cmos[(g.ParentIndex + 1) & 0xFF] = (byte)(raw >> 8);
                    }
                    if (s.LowerGuard && rnd.Next(4) != 0) UpperCmos.SetChecksum(bus.Cmos, LowerFirst, LowerCheck);
                    if (guardFirst >= 0 && rnd.Next(4) != 0) UpperCmos.SetChecksum(bus.Cmos, guardFirst, guardCheck);
                    if (savedCmos != null) Array.Copy(savedCmos, bus.Cmos, 256);
                    foreach (uint a in addrs) bus.Pci[a] = NextU32(rnd);
                    var expect = new Dictionary<uint, uint>(bus.Pci);
                    var expWrites = new List<uint>();
                    Model(fields, i => bus.Cmos[i], expect, expWrites, guardFirst, guardCheck, s.LowerGuard);

                    var cpu = new X86Cpu { Bus = bus, ExitSegment = exitSeg, ExitOffset = exit };
                    if (block != null) cpu.Load(seg, 0, block);
                    else { cpu.Load(0xE000, 0, blockE); cpu.Load(0xF000, 0, blockF); }
                    cpu.S[X86Cpu.CS] = seg;
                    for (int r = 0; r < 8; r++) cpu.R[r] = NextU32(rnd);
                    cpu.R[4] = (cpu.R[4] & 0xFFFF0000u) | (s.Small ? (uint)spotIp : 0x1234);   // 256 KB: a return address in this copy
                    for (int r = 0; r < 6; r++) if (r != X86Cpu.CS) cpu.S[r] = (ushort)rnd.Next(0x10000);
                    if (s.Cs != 0) cpu.S[X86Cpu.SS] = seg;
                    uint[] before = (uint[])cpu.R.Clone();
                    ushort[] segs = (ushort[])cpu.S.Clone();
                    segs[X86Cpu.CS] = exitSeg;
                    if (s.Small) before[4] >>= 16;                                  // the site's own "shr esp,10h"
                    else if (s.AtEnd) segs[X86Cpu.DS] = segs[X86Cpu.GS];   // the site's own "mov ax,gs / mov ds,ax"
                    cpu.Ip = (uint)spotIp;

                    string why = null;
                    try
                    {
                        for (int n = 0; n < 200000 && !cpu.Exited; n++) cpu.Step();
                        if (!cpu.Exited) why = "did not reach the spot's jump target";
                        else if (bus.Bad != null) why = bus.Bad;
                        else if (expSi >= 0 && cpu.SI != expSi) why = string.Format("SI {0:X4}h, expected {1:X4}h", cpu.SI, expSi);
                        else if (new[] { 1, 3, 4, 5, 7 }.Any(r => cpu.R[r] != before[r])) why = "changed EBX, ECX, ESP, EBP or EDI";
                        else if (!cpu.S.SequenceEqual(segs)) why = "changed a segment register";
                        else if (!bus.Writes.SequenceEqual(expWrites)) why = "wrote different registers";
                        else if (addrs.Any(a => bus.Pci[a] != expect[a])) why = "wrote different values";
                    }
                    catch (EmuFault ex) { why = ex.Message; }

                    cases++;
                    if (why != null)
                    {
                        failures++;
                        if (first == null) first = string.Format("spot {0:X}h: {1}", s.Offset, why);
                    }
                }
            }
            log.Add(string.Format("Early register writes check: {0} emulated cases, {1} failures", cases, failures));
            return failures == 0 ? null : first;
        }

        // ------------------------------------------------------------------ helpers

        private static uint NextU32(Random r) { return (uint)r.Next(0x10000) << 16 | (uint)r.Next(0x10000); }

        private static ushort ReadU16(byte[] d, int o) { return (ushort)(d[o] | d[o + 1] << 8); }

        private static void WriteU16(byte[] d, int o, ushort v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }

        private static bool Matches(byte[] d, int o, byte[] pat)
        {
            if (o < 0 || o + pat.Length > d.Length) return false;
            for (int i = 0; i < pat.Length; i++) if (d[o + i] != pat[i]) return false;
            return true;
        }

        private static bool IsBlank(byte[] d, int o, int n)
        {
            if (o < 0 || o + n > d.Length || n <= 0) return n == 0;
            byte f = d[o];
            if (f != 0x00 && f != 0xFF) return false;
            for (int i = 0; i < n; i++) if (d[o + i] != f) return false;
            return true;
        }
    }
}
