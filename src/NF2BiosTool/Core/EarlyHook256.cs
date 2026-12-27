using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The early register writes on 256 KB images. Both copies of the memory init code (behind the BPL, and in the boot block)
    /// run in segment F000 there, so SS can't tell them apart. SP can: the code calls memory init without a stack, with SP on a
    /// return address inside its own copy, and the real SP waits in the upper half of ESP. Each copy ends with
    ///   mov ax,cs / mov ss,ax / shr esp,10h / clc / ret
    /// The first three instructions become a near jump to one shared copy of the code in unused (00h or FFh) space of the F000 block; it writes
    /// the settings, runs the three instructions and goes back behind them, to the copy SP points into.
    /// </summary>
    public static partial class EarlyHook
    {
        internal const int SmallImageSize = 0x40000;
        private const int SmallBase = 0x30000;            // file offset of F000:0000
        private const int SmallBoot = 0x3C000;            // the boot block's copy is above this, the other one below
        private const byte SmallVersion = 3;
        private static readonly byte[] SmallEnd = { 0x8C, 0xC8, 0x8E, 0xD0, 0x66, 0xC1, 0xEC, 0x10, 0xF8, 0xC3 };
        private static readonly byte[] SmallStart = { 0x8C, 0xC8, 0x8E, 0xD0, 0x66, 0xC1, 0xE4, 0x10 };       // mov ax,cs / mov ss,ax / shl esp,10h
        private const int SmallLength = 8;

        internal static bool IsSmall(byte[] img) { return img != null && img.Length == SmallImageSize; }

        /// <summary>
        /// Unused parts (all 00h or all FFh) of the F000 block that hooks may use, as offset and length: behind the first copy's code, and in the boot
        /// block. 3A000h-3BFFFh stays out (the BIOS stores ESCD and DMI data there), and 16 bytes at both ends of each part.
        /// </summary>
        internal static List<KeyValuePair<int, int>> SmallRoom(byte[] img)
        {
            var list = new List<KeyValuePair<int, int>>();
            foreach (var area in new[] { new[] { 0x38000, 0x39400 }, new[] { SmallBoot, 0x3E000 } })
                for (int from = area[0], p; from < area[1]; from = p)
                {
                    for (p = from + 1; p < area[1] && img[p] == img[from]; p++) { }
                    if (p - from > 0x40 && (img[from] == 0x00 || img[from] == 0xFF)) list.Add(new KeyValuePair<int, int>(from + 16, p - from - 32));
                }
            return list;
        }

        private static Info DetectSmall(byte[] img)
        {
            var info = new Info();
            var applied = ReadSmall(img);
            byte[] plain = applied != null ? Strip(img) : img;
            info.Ends = SmallSites(plain);
            if (info.Ends == null)
            {
                info.Ends = new List<Site>();
                info.Reason = "the end of memory init was not found in both copies of the code";
                return info;
            }
            info.Sites = applied ?? info.Ends;
            if (applied != null)
            {
                if (applied.Any(x => !info.Ends.Any(y => y.Offset == x.Offset)))
                {
                    info.Reason = "the end of memory init is not where the early hook was installed";
                    return info;
                }
                info.State = HookState.Applied;
                info.Fields = applied[0].Fields;
                info.GuardFirst = applied[0].GuardFirst;
                info.GuardCheck = applied[0].GuardCheck;
                info.LowerGuard = applied[0].LowerGuard;
            }
            else if (SmallRoom(img).Any(r => r.Value >= 0x100)) info.State = HookState.Ready;
            else info.Reason = "no free space for the code next to the boot block";
            return info;
        }

        /// <summary>The end of each copy, the one behind the BPL first; null unless both are there and laid out as expected.</summary>
        private static List<Site> SmallSites(byte[] plain)
        {
            var list = new List<Site>();
            for (int end = SmallBase; end + SmallEnd.Length <= plain.Length; end++)
            {
                if (!Matches(plain, end, SmallEnd)) continue;
                int start = end - 1;
                while (start >= end - 0x200 && !Matches(plain, start, SmallStart)) start--;
                if (start < end - 0x200) return null;
                // mov bx/si/di,next / jmp near: the return address shows the segment
                int link = start + SmallStart.Length;
                if (plain[link] != 0xBB && plain[link] != 0xBE && plain[link] != 0xBF || plain[link + 3] != 0xE9 ||
                    ReadU16(plain, link + 1) != ((link + 6) & 0xFFFF)) return null;
                // every stackless call in between keeps SP inside this copy
                bool called = false;
                for (int p = link; p + 3 < end; p++)
                {
                    if (plain[p] != 0xBC || plain[p + 3] != 0xE9 && plain[p + 3] != 0xEB && plain[p + 3] != 0xEA) continue;
                    if ((ReadU16(plain, p + 1) >= (SmallBoot & 0xFFFF)) != (end >= SmallBoot)) return null;
                    called |= plain[p + 3] == 0xEA;
                }
                if (!called) return null;
                list.Add(new Site { Offset = end, Original = plain.Skip(end).Take(SmallLength).ToArray(), Cs = SharedSegment, Shared = true });
            }
            return list.Count == 2 && list[0].Offset < SmallBoot && list[1].Offset >= SmallBoot ? list : null;
        }

        // The installed code, found by its data; every byte is compared with what this version builds. Null = not installed.
        private static List<Site> ReadSmall(byte[] img)
        {
            for (int d = 0x38000; d + 14 <= 0x3E000; d++)
            {
                if (!Matches(img, d, SharedSignature) || img[d + 4] != SmallVersion) continue;
                try
                {
                    int p = d + 5;
                    byte flags = img[p++];
                    int gf = img[p] == 0xFF ? -1 : img[p];
                    int gc = img[p + 1] == 0xFF ? -1 : img[p + 1];
                    int code = SmallBase + ReadU16(img, p + 2);
                    var sites = new[] { p + 4, p + 6 }.Select(x => new Site
                    {
                        Offset = SmallBase + ReadU16(img, x), Original = SmallEnd.Take(SmallLength).ToArray(), Cs = SharedSegment, Shared = true
                    }).ToList();
                    p += 8;
                    var list = Deserialize(img, ref p, (flags & GatesFlag) != 0);
                    bool lg = (flags & LowerGuardFlag) != 0;
                    byte[] built = BuildSmall(code, sites, list, gf, gc, lg);
                    if (!Matches(img, code, built) || sites.Any(x => !Matches(img, x.Offset, SmallJump(x, code)))) continue;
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

        // What an end site holds: jmp near to the shared code, then nops
        private static byte[] SmallJump(Site x, int code)
        {
            var b = new byte[] { 0xE9, 0, 0, 0x90, 0x90, 0x90, 0x90, 0x90 };
            WriteU16(b, 1, (ushort)(code - (x.Offset + 3)));
            return b;
        }

        /// <summary>
        /// The writes, then for each copy its three instructions and the jump back, then the data: "$NFF", version 3, flags, upper
        /// guard first/check, dw code offset, two dw site offsets (all in F000), then the fields.
        /// </summary>
        private static byte[] BuildSmall(int code, IList<Site> sites, IList<NftField> fields, int guardFirst, int guardCheck, bool lowerGuard)
        {
            var b = new List<byte>(BuildBody(fields, guardFirst, guardCheck, false, lowerGuard));
            b.AddRange(new byte[] { 0x81, 0xFC, 0x00, SmallBoot >> 8 & 0xFF, 0x73, SmallLength + 3 });       // cmp sp,0C000h / jae boot block's
            foreach (var x in sites)
            {
                b.AddRange(x.Original);
                b.Add(0xE9);
                b.AddRange(BitConverter.GetBytes((ushort)(x.Offset + SmallLength - (code + b.Count + 2))));
            }

            b.AddRange(SharedSignature);
            b.Add(SmallVersion);
            bool gated = fields.Any(f => f.Gates.Count > 0);
            b.Add((byte)((gated ? GatesFlag : 0) | (lowerGuard ? LowerGuardFlag : 0)));
            b.Add(guardFirst < 0 ? (byte)0xFF : (byte)guardFirst);
            b.Add(guardCheck < 0 ? (byte)0xFF : (byte)guardCheck);
            b.AddRange(BitConverter.GetBytes((ushort)code));
            foreach (var x in sites) b.AddRange(BitConverter.GetBytes((ushort)x.Offset));
            b.AddRange(Serialize(fields, gated));
            return b.ToArray();
        }

        // Apply on a 256 KB image: the arguments are checked and the image is known to be ready
        private static List<string> ApplySmall(byte[] img, List<Site> sites, List<NftField> list, int guardFirst, int guardCheck)
        {
            int size = BuildSmall(SmallBase, sites, list, guardFirst, guardCheck, true).Length;
            var room = SmallRoom(img).OrderByDescending(r => r.Value).First();
            int code = (room.Key + room.Value - size) & ~0x0F;
            if (code < room.Key)
                throw new InvalidOperationException(string.Format(
                    "Early register writes: the {0} bytes of code for {1} settings do not fit in the {2} free bytes at {3:X}h. Use fewer early settings.",
                    size, list.Count, room.Value, room.Key));

            byte[] original = (byte[])img.Clone();
            byte[] built = BuildSmall(code, sites, list, guardFirst, guardCheck, true);
            Buffer.BlockCopy(built, 0, img, code, built.Length);
            var log = new List<string>();
            foreach (var x in sites)
            {
                Buffer.BlockCopy(SmallJump(x, code), 0, img, x.Offset, SmallLength);
                x.Stub = code;
                x.Length = built.Length;
                x.GuardFirst = guardFirst;
                x.GuardCheck = guardCheck;
                x.LowerGuard = true;
                log.Add(string.Format("Early register writes: end of memory init {0:X}h -> F000:{1:X4}h", x.Offset, code & 0xFFFF));
            }
            log.Add(string.Format("Early register writes: {0} bytes of code for {1} settings at {2:X}h ({3} bytes left)", built.Length, list.Count, code, code - room.Key));

            string error = ReadSmall(img) == null ? "the installed code can't be read back" : Check(img, sites, list, log, guardFirst, guardCheck);
            if (error != null)
            {
                Buffer.BlockCopy(original, 0, img, 0, img.Length);
                throw new InvalidOperationException("Early register writes check failed, nothing changed: " + error);
            }
            return log;
        }
    }
}
