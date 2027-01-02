using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Train at 2T. Auto restores the 1T timing fields after memory initialization.
    /// Both stub directions are recognized so older images can still be edited.
    /// The spot in the E000 block and its stub are inside the Award modules checksum, so the image
    /// must be saved through AwardBios.Build, which recomputes it.
    /// </summary>
    public static class CommandRateHook
    {
        public const int ImageSize = 0x80000;
        public const int DefaultCmosIndex = 0x75;
        public const int DefaultCmosBit = 0x20;
        // Leave the two checksum bytes and one padding byte untouched.
        private const int GatedMax = 0x1FD;
        public const int StubMax = 0x100;

        // Award's own lower CMOS checksum: 40h-7Ah summed into 7Bh (high) / 7Ch (low), on NF7 and AN7 alike. The stub
        // acts only when it holds, so a cleared or garbage CMOS (the hook runs long before Award checks it) boots at 1T.
        public const int GuardFirst = 0x40, GuardCheck = 0x7B;

        private static readonly byte[] SitePattern = { 0x8C, 0xC8, 0x8E, 0xD0, 0x73, 0x10, 0xB3, 0x01, 0xBC };
        private const int SiteOffset = 0x16;

        // Stub location per 64 KB block (file offsets): FFh padding before the modules checksum in
        // the E000 block, zero padding below the 8 KB boot block in the F000 block.
        private static readonly Dictionary<int, int> StubAt = new Dictionary<int, int> { { 0x60000, 0x6FE00 }, { 0x70000, 0x7DE00 } };

        // Where the BIOS keeps code of its own in that E000 padding (MSI K7N2 Delta-L/ILSR, Chaintech 7NJS, EPoX 8RGA, Gigabyte
        // 7N400 Pro F12), both spots use one stub in the F000 block, entered from E000 by a far jump as the early hook does.
        private const int SharedStub = 0x7DE00;
        private const ushort TopSegment = 0xF000;

        public enum HookState { Unsupported, Ready, Applied }

        public sealed class Site
        {
            public NftField Conditions = new NftField();
            public int UpperFirst = -1, UpperCheck = -1;
            public int Offset;          // file offset of the patched spot
            public int Stub;            // file offset of its stub
            public ushort ReturnSi;     // SI the original code loads
            public int Next;            // file offset of the original jump target
            public int Cs = -1;         // segment the spot runs in, set with Info.Shared
            public bool TwoTFirst;
            public int CmosIndex = -1, CmosBit = -1;   // read back from an applied stub
        }

        public sealed class Info
        {
            public HookState State;
            public string Reason;
            public List<Site> Sites = new List<Site>();
            public int CmosIndex = -1, CmosBit = -1;
            public bool TwoTFirst;
            public bool Shared;             // one stub in F000 for both spots
            public int CrConstant = -1;     // file offset of memory init's D0F1 84h base constant, -1 = not found
            public string Warning;          // set when the image could not be confirmed as 1T

            public string Describe()
            {
                switch (State)
                {
                    case HookState.Applied:
                        return (TwoTFirst ? "2T initialization. " : "Legacy 1T initialization. Remove this hook before changing CPC. ") + string.Format("Applied: CMOS {0:X2}h bit mask {1:X2}h selects 2T, spots {2}",
                            CmosIndex, CmosBit, string.Join(", ", Sites.Select(s => s.Offset.ToString("X") + "h")));
                    case HookState.Ready:
                        return "Not applied (spots found at " + string.Join(", ", Sites.Select(s => s.Offset.ToString("X") + "h")) + ")" +
                            (Warning != null ? ". Warning: " + Warning : (TwoTFirst ? ". CPC off (2T)" : ". Select or convert to CPC off on the BPL tab first."));
                    default:
                        return "Not available: " + Reason;
                }
            }
        }

        // ------------------------------------------------------------------ detection

        public static Info Detect(byte[] img)
        {
            var info = new Info();
            bool small = EarlyHook.IsSmall(img);
            if (img == null || img.Length != ImageSize && !small)
            {
                info.Reason = "needs a 256 or 512 KB image";
                return info;
            }

            // The early register writes hook (EarlyHook) may sit in front: look at the spots as they are without it
            img = EarlyHook.Strip(img);
            var spots = FindSpots(img);
            if (spots.Count != 2)
            {
                info.Reason = string.Format("expected 2 post-memory-init spots, found {0}", spots.Count);
                return info;
            }

            if (!small && ReadShared(img, spots, info)) return info;

            int applied = 0;
            int[] room = small ? SmallStubs(img, new[] { StubMax, StubMax }) : null;
            foreach (int s in spots)
            {
                int blk = s & ~0xFFFF;
                int stub = -1;
                if (small && s + 6 <= img.Length && blk == 0x30000)
                {
                    // 256 KB: both copies run in F000, and the stubs are wherever there was unused space
                    if (img[s] == 0xE9) stub = blk | ((s + 3 + (short)ReadU16(img, s + 1)) & 0xFFFF);
                    else if (room != null) stub = room[spots.IndexOf(s)];
                    else
                    {
                        info.Reason = "no free space for the code next to the boot block";
                        return info;
                    }
                }
                else if (s + 6 > img.Length || !StubAt.TryGetValue(blk, out stub))
                {
                    info.Reason = string.Format("spot {0:X}h is not in the E000 or F000 block", s);
                    return info;
                }

                var site = new Site { Offset = s, Stub = stub };
                if (img[s] == 0xBE && img[s + 3] == 0xE9)
                {
                    site.ReturnSi = ReadU16(img, s + 1);
                    site.Next = blk | ((s + 6 + (short)ReadU16(img, s + 4)) & 0xFFFF);
                    if (!small && !IsBlank(img, stub, StubMax))
                    {
                        if (blk != 0x60000)
                        {
                            info.Reason = string.Format("the stub area at {0:X}h is not empty", stub);
                            return info;
                        }
                        info.Shared = true;
                    }
                }
                else if (img[s] == 0xE9 && img[s + 3] == 0x90 && img[s + 4] == 0x90 && img[s + 5] == 0x90 &&
                         (blk | ((s + 3 + (short)ReadU16(img, s + 1)) & 0xFFFF)) == stub && ReadStub(img, site))
                {
                    applied++;
                }
                else
                {
                    // Native CMOS test followed by the D0F1 84h 1T adjustment.
                    byte[] native = { 0xB0, 0x64, 0xE6, 0x72, 0xE4, 0x73, 0x24, 0x80, 0xA8, 0x80, 0x75, 0x48,
                        0x66, 0xB8, 0x84, 0x01, 0, 0x80, 0xBA, 0xF8, 0x0C, 0x66, 0xEF, 0xBA, 0xFC, 0x0C,
                        0x66, 0xED, 0x66, 0x2D, 0, 0, 0, 0x20, 0x66, 0xEF };
                    var code = img.Skip(s).Take(native.Length).ToArray();
                    if (code.Length > 11 && code[11] == 0x30) code[11] = 0x48;     // DFI N24LDC31 leaves one of the three registers alone
                    info.Reason = code.SequenceEqual(native)
                        ? "the BIOS already controls Command Rate using CMOS 64h/80h. A second hook would conflict"
                        : string.Format("spot {0:X}h holds unexpected code", s);
                    return info;
                }
                info.Sites.Add(site);
            }

            if (info.Shared)
            {
                // the E000 spot cannot have a stub of its own
                string why = applied > 0 ? "only one spot is hooked" : ShareStub(img, info.Sites);
                if (why != null)
                {
                    info.Reason = why;
                    return info;
                }
            }

            if (applied == 0)
            {
                var consts = FindBases(img, img.Length - 0x10000, 0x10000);
                info.TwoTFirst = IsTwoT(img, consts);
                if (consts.Count == 1) info.CrConstant = consts[0];
                else info.Warning = "Cannot identify a unique Command Rate base.";
                info.State = HookState.Ready;
            }
            else if (applied == spots.Count && info.Sites.All(x => x.CmosIndex == info.Sites[0].CmosIndex && x.CmosBit == info.Sites[0].CmosBit && x.TwoTFirst == info.Sites[0].TwoTFirst &&
                x.UpperFirst == info.Sites[0].UpperFirst && x.UpperCheck == info.Sites[0].UpperCheck &&
                NftGate.SameList(x.Conditions.Gates, info.Sites[0].Conditions.Gates)))
            {
                info.State = HookState.Applied;
                info.TwoTFirst = info.Sites[0].TwoTFirst;
                info.CmosIndex = info.Sites[0].CmosIndex;
                info.CmosBit = info.Sites[0].CmosBit;
            }
            else
            {
                info.Reason = "only one spot is hooked, or the two stubs differ";
            }
            return info;
        }

        /// <summary>Points both unhooked spots at the one stub in F000. Returns why that is not possible, or null.</summary>
        private static string ShareStub(byte[] img, List<Site> sites)
        {
            if (sites[0].Offset >> 16 != 6 || sites[1].Offset >> 16 != 7)
                return string.Format("the stub area at {0:X}h is not empty", sites[0].Stub);
            if (!IsBlank(img, SharedStub, GatedMax + 1))
                return string.Format("the stub areas at {0:X}h and {1:X}h are not empty", sites[0].Stub, SharedStub);
            foreach (var s in sites)
            {
                // "mov si" loads the address behind the spot, in the segment it runs in
                int start = EarlyHook.Phys(s.Offset + 6) - s.ReturnSi;
                if (start < 0 || start > 0xFFFF0 || (start & 15) != 0) return string.Format("the code segment at spot {0:X}h could not be worked out", s.Offset);
                s.Cs = start >> 4;
                int next = EarlyHook.Phys(s.Next) - start;
                if (next < 0 || next > 0xFFFF) return string.Format("the code segment at spot {0:X}h could not be worked out", s.Offset);
            }
            if (sites[0].Cs == TopSegment || sites[1].Cs != TopSegment) return "the two spots do not run in the E000 and F000 segments";
            foreach (var s in sites) s.Stub = SharedStub;
            return null;
        }

        // jmp far F000:stub / nop
        private static readonly byte[] SharedJump = { 0xEA, SharedStub & 0xFF, SharedStub >> 8 & 0xFF, TopSegment & 0xFF, TopSegment >> 8, 0x90 };

        /// <summary>
        /// The stub for both spots: a short jump over what it was made from, the parent checks, the selector and the register writes as in
        /// a stub of its own, then back by SS, which the BIOS has set to the segment each spot runs in.
        /// </summary>
        private static byte[] SharedCode(List<Site> sites)
        {
            Site low = sites[0], top = sites[1];
            int Ip(Site s) => EarlyHook.Phys(s.Next) - (s.Cs << 4);
            var gates = top.Conditions.Gates;
            var b = new List<byte> { 0xEB, (byte)(17 + 6 * gates.Count), (byte)'C', (byte)'S', (byte)gates.Count,
                (byte)top.CmosIndex, (byte)top.CmosBit, (byte)Math.Max(0, top.UpperFirst), (byte)Math.Max(0, top.UpperCheck) };
            foreach (int v in new[] { low.ReturnSi, Ip(low), low.Cs, top.ReturnSi, Ip(top) }) b.AddRange(BitConverter.GetBytes((ushort)v));
            b.AddRange(GateData(gates));
            b.AddRange(GateChecks(top));
            byte[] plain = BuildStub(0, 0, 0, top.CmosIndex, top.CmosBit, true);
            b.AddRange(plain.Take(plain.Length - 6));                                   // without its "mov si / jmp"
            b.AddRange(new byte[] { 0x8C, 0xD6, 0x81, 0xFE, TopSegment & 0xFF, TopSegment >> 8, 0x74, 0x08 });   // mov si,ss / cmp si,0F000h / je top
            b.Add(0xBE); b.AddRange(BitConverter.GetBytes(low.ReturnSi));
            b.Add(0xEA); b.AddRange(BitConverter.GetBytes((ushort)Ip(low))); b.AddRange(BitConverter.GetBytes((ushort)low.Cs));
            b.Add(0xBE); b.AddRange(BitConverter.GetBytes(top.ReturnSi));
            b.Add(0xE9); b.AddRange(BitConverter.GetBytes((ushort)(Ip(top) - ((SharedStub & 0xFFFF) + b.Count + 2))));
            return b.ToArray();
        }

        // Rebuilds the stub from its data and compares all of it, as for the stubs with parent checks.
        private static bool ReadShared(byte[] img, List<int> spots, Info info)
        {
            const int st = SharedStub;
            if (spots[0] >> 16 != 6 || spots[1] >> 16 != 7 || !img.Skip(spots[0]).Take(6).SequenceEqual(SharedJump) ||
                img[st] != 0xEB || img[st + 2] != 'C' || img[st + 3] != 'S') return false;
            var one = new Site { Stub = st, TwoTFirst = true };
            if (img[st + 4] > 7 || !ReadSelector(img, st + 4, st + 19, one)) return false;
            var sites = new List<Site>();
            for (int i = 0; i < 2; i++)
            {
                int cs = i == 0 ? ReadU16(img, st + 13) : TopSegment;
                int ret = ReadU16(img, st + (i == 0 ? 9 : 15)), ip = ReadU16(img, st + (i == 0 ? 11 : 17));
                sites.Add(new Site { Offset = spots[i], Stub = st, TwoTFirst = true, CmosIndex = one.CmosIndex, CmosBit = one.CmosBit, Conditions = one.Conditions,
                    UpperFirst = one.UpperFirst, UpperCheck = one.UpperCheck, Cs = cs, ReturnSi = (ushort)ret, Next = (cs << 4) + ip - 0x80000 });
                if (EarlyHook.Phys(spots[i] + 6) - ret != cs << 4 || sites[i].Next >> 16 != spots[i] >> 16) return false;
            }
            byte[] code = SharedCode(sites);
            if (code.Length > GatedMax || !img.Skip(st).Take(code.Length).SequenceEqual(code) || !img.Skip(spots[1]).Take(6).SequenceEqual(NearJump(sites[1]))) return false;
            info.Sites = sites;
            info.Shared = true;
            info.State = HookState.Applied;
            info.TwoTFirst = true;
            info.CmosIndex = one.CmosIndex;
            info.CmosBit = one.CmosBit;
            return true;
        }

        // jmp near stub / nop / nop / nop
        private static byte[] NearJump(Site s)
        {
            int rel = (s.Stub & 0xFFFF) - ((s.Offset & 0xFFFF) + 3);
            return new byte[] { 0xE9, (byte)rel, (byte)(rel >> 8), 0x90, 0x90, 0x90 };
        }

        /// <summary>
        /// Places for the two stubs of a 256 KB image: the smallest unused part that holds both, so that the early register writes
        /// keep the largest. One unused byte stays between and behind them (Remove looks at it). Null = no room.
        /// </summary>
        private static int[] SmallStubs(byte[] img, int[] lengths)
        {
            foreach (var part in EarlyHook.SmallRoom(img).OrderBy(r => r.Value))
            {
                int second = (part.Key + part.Value - lengths[1] - 1) & ~15, first = (second - lengths[0] - 1) & ~15;
                if (first >= part.Key) return new[] { first, second };
            }
            return null;
        }

        private static List<int> FindBases(byte[] data, int start, int length)
        {
            var matches = new List<int>();
            for (int i = start; i + 4 <= start + length; i++)
                if (data[i] == 0xF2 && data[i + 1] == 0x13 && data[i + 2] == 0x0F && (data[i + 3] & 0xDF) == 0x03)
                    matches.Add(i);
            return matches;
        }

        private static bool IsTwoT(byte[] data, List<int> matches)
        {
            return matches.Count == 1 && (data[matches[0] + 3] & 0x20) != 0;
        }

        internal static bool SetsTwoT(byte[] data, int start, int length)
        {
            return IsTwoT(data, FindBases(data, start, length));
        }

        /// <summary>File offsets of the post-memory-init spots ("mov si,ret / jmp next" after the stackless memory init).</summary>
        public static List<int> FindSpots(byte[] img)
        {
            var spots = new List<int>();
            if (img == null) return spots;
            for (int i = IndexOf(img, SitePattern, 0); i >= 0; i = IndexOf(img, SitePattern, i + 1))
            {
                int start = i + SiteOffset;
                // Some layouts program three PCI BARs before the stackless call.
                // Leave all three writes intact, including when detecting an installed hook.
                int end = start + 75;
                if (end + 12 <= img.Length && start >> 16 == (end+11) >> 16 &&
                    BarWrite(img,start,0x10,0x51) && BarWrite(img,start+25,0x50,0x50) &&
                    BarWrite(img,start+50,0x54,0x51) && img[end+6]==0xBE && img[end+9]==0xE9 &&
                    ReadU16(img,end+7)==((ReadU16(img,i+9)+95)&0xffff) &&
                    (img[end]==0xE9 || (img[end]==0xEA && img[end+5]==0x90) || (img[end]==0xBE && img[end+3]==0xE9 &&
                     ReadU16(img,end+1)==((ReadU16(img,end+7)-6)&0xffff))))
                    start=end;
                spots.Add(AfterBars(img, start, ReadU16(img, i + 9)));
            }
            // A short jump in the retry loop brings the JNC target one byte earlier.
            byte[] compact = { 0x8C, 0xC8, 0x8E, 0xD0, 0x73, 0x0F, 0xB3, 0x01, 0xBC };
            for (int i = IndexOf(img, compact, 0); i >= 0; i = IndexOf(img, compact, i + 1))
            {
                int s = i + 21;
                if (s + 6 > img.Length || img[i + 11] != 0xEB ||
                    ReadU16(img, i + 13) != ((ReadU16(img, i + 9) + 2) & 0xFFFF) ||
                    ReadU16(img, i + 15) != 0xC933 || ReadU16(img, i + 17) != 0xFEE2 ||
                    ReadU16(img, i + 19) != 0xF1EB) continue;
                if (img[s] == 0xBE && ReadU16(img, s + 1) != ((ReadU16(img, i + 9) + 14) & 0xFFFF)) continue;
                spots.Add(AfterBars(img, s, ReadU16(img, i + 9)));
            }
            // Longer stackless retry path. JNC +1Dh lands directly on the
            // same six-byte mov si,return / jmp near sequence (or its hook).
            byte[] retry = { 0x8C, 0xC8, 0x8E, 0xD0, 0x73, 0x1D, 0xEB, 0x34, 0xBC };
            for (int i = IndexOf(img, retry, 0); i >= 0; i = IndexOf(img, retry, i + 1))
            {
                int s = i + 35;
                if (s + 11 > img.Length || img[i + 11] != 0xE9 || img[i + 16] != 0xE9 ||
                    img[i + 19] != 0xB3 || img[i + 20] != 1 || img[i + 21] != 0xBC || img[i + 24] != 0xE9 ||
                    img[s - 2] != 0xEB || img[s - 1] != 0xED || img[s + 6] != 0xEB || img[s + 8] != 0xE9)
                    continue;
                if (img[s] == 0xBE && ReadU16(img, s + 1) != ((ReadU16(img, i + 9) + 27) & 0xFFFF)) continue;
                spots.Add(s);
            }
            spots.Sort();
            return spots;
        }

        // MSI K7N2 Delta: the three PCI BAR writes are followed by the one "mov si,return / jmp near" (or a hook's jump)
        private static int AfterBars(byte[] img, int start, int sp)
        {
            int end = start + 75;
            if (end + 6 > img.Length || !BarWrite(img, start, 0x10, 0x51) || !BarWrite(img, start + 25, 0x50, 0x50) || !BarWrite(img, start + 50, 0x54, 0x50, 0x40)) return start;
            bool stock = img[end] == 0xBE && img[end + 3] == 0xE9 && ReadU16(img, end + 1) == ((sp + 89) & 0xFFFF);
            bool hooked = img[end] == 0xE9 && img[end + 3] == 0x90 && img[end + 4] == 0x90 && img[end + 5] == 0x90 || img[end] == 0xEA && img[end + 5] == 0x90;
            return stock || hooked ? end : start;
        }

        private static bool BarWrite(byte[] image,int offset,byte register,byte value,byte low=0)
        {
            byte[] pattern = { 0x66,0xB8,0,0,0,0x80,0xB8,register,9,0xBA,0xF8,0x0C,0x66,
                0xEF,0x66,0xB8,low,value,0,0,0x80,0xC2,4,0x66,0xEF };
            return image.Skip(offset).Take(pattern.Length).SequenceEqual(pattern);
        }

        // Reads CMOS slot, return SI and jump target back from an applied stub
        private static bool ReadStub(byte[] img, Site site)
        {
            if (img[site.Stub] == 0xEB) return ReadParentStub(img, site);
            return ReadGuardedStub(img, site) || ReadLegacyStub(img, site);
        }

        // A short jump skips the parent descriptors. Recreate and compare the entire
        // stub before trusting the metadata, including both branch destinations.
        private static bool ReadParentStub(byte[] img, Site site)
        {
            int st = site.Stub;
            if (st + GatedMax > img.Length || img[st+2] != 'C' || img[st+3] != 'R') return false;
            int count = img[st+4];
            if (count < 1 || count > 7) return false;
            site.TwoTFirst = true;
            if (!ReadSelector(img, st+4, st+9, site)) return false;
            int len = SiteCode(site).Length;
            if (len > GatedMax) return false;
            int end = st + len;
            site.ReturnSi = ReadU16(img, end-5);
            site.Next = (st & ~65535) | ((end + (short)ReadU16(img, end-2)) & 65535);
            return img.Skip(st).Take(len).SequenceEqual(SiteCode(site));
        }

        // at: number of parents, CMOS index, bit, upper CMOS range; gates: the parents
        private static bool ReadSelector(byte[] img, int at, int gates, Site site)
        {
            int count = img[at];
            site.CmosIndex = img[at+1];
            site.CmosBit = img[at+2];
            if (site.CmosIndex > 127 || site.CmosBit == 0 || (site.CmosBit & (site.CmosBit-1)) != 0) return false;
            if (img[at+3] != 0)
            {
                site.UpperFirst = img[at+3];
                site.UpperCheck = img[at+4];
                if (site.UpperFirst < 128 || site.UpperCheck <= site.UpperFirst || site.UpperCheck > 254) return false;
            }
            for (int p = gates; p < gates+6*count; p += 6)
            {
                if (img[p+1] > 3 || ReadU16(img,p+2) == 0) return false;
                site.Conditions.Gates.Add(new NftGate { ParentIndex = img[p], Kind = (LinkKind)img[p+1],
                    ParentMask = ReadU16(img,p+2), Value = ReadU16(img,p+4) });
            }
            return site.Conditions.HasUpperParent == (site.UpperFirst >= 0) &&
                site.Conditions.ParentsInRange(site.UpperFirst, site.UpperCheck);
        }

        private static byte[] SiteCode(Site site)
        {
            int offset = site.Stub & 65535;
            byte[] Plain(int start) => BuildStub(start, site.ReturnSi, site.Next & 65535, site.CmosIndex, site.CmosBit, site.TwoTFirst);
            var gates = site.Conditions.Gates;
            if (gates.Count == 0) return Plain(offset);
            var prefix = new List<byte> { 0xEB, (byte)(7 + 6*gates.Count), (byte)'C', (byte)'R', (byte)gates.Count,
                (byte)site.CmosIndex, (byte)site.CmosBit, (byte)Math.Max(0,site.UpperFirst), (byte)Math.Max(0,site.UpperCheck) };
            prefix.AddRange(GateData(gates));
            prefix.AddRange(GateChecks(site));
            prefix.AddRange(Plain(offset + prefix.Count));
            return prefix.ToArray();
        }

        private static byte[] GateData(IList<NftGate> gates)
        {
            var data = new List<byte>();
            foreach (var g in gates)
            {
                data.Add(g.ParentIndex);
                data.Add((byte)g.Kind);
                data.AddRange(BitConverter.GetBytes(g.ParentMask));
                data.AddRange(BitConverter.GetBytes(g.Value));
            }
            return data.ToArray();
        }

        /// <summary>The upper CMOS and parent checks in front of BuildStub's code. Empty without parents.</summary>
        private static byte[] GateChecks(Site site)
        {
            var checks = new List<byte>();
            if (site.Conditions.Gates.Count == 0) return checks.ToArray();
            // Disabled parents and invalid upper CMOS branch past the selector
            // test into the same 1T path as Auto. Leave the saved CMOS bit alone.
            int test = 12 + (Guarded(site.CmosIndex) ? UpperCmos.GuardNoStack(GuardFirst, GuardCheck).Length : 0);
            var code = EarlyHook.GateCode(site.Conditions.Gates, new List<byte>(), test);
            if (site.UpperFirst >= 0)
            {
                byte[] guard = UpperCmos.GuardNoStack(site.UpperFirst, site.UpperCheck);
                WriteU16(guard, guard.Length-2, (ushort)(code.Length + test));
                checks.AddRange(guard);
            }
            checks.AddRange(code);
            return checks.ToArray();
        }

        // Guarded stub: [lower checksum guard] mov al,idx / out 72h / in 73h / test al,bit / jz near skip / body / skip: mov si / jmp
        private static bool ReadGuardedStub(byte[] img, Site site)
        {
            int st = site.Stub;
            foreach (bool guard in new[] { true, false })
            {
                int h = st + (guard ? UpperCmos.GuardNoStack(GuardFirst, GuardCheck).Length : 0);
                if (h + 12 > img.Length || img[h] != 0xB0 || img[h + 2] != 0xE6 || img[h + 3] != 0x72 || img[h + 4] != 0xE4 ||
                    img[h + 5] != 0x73 || img[h + 6] != 0xA8 || img[h + 8] != 0x0F || (img[h + 9] != 0x84 && img[h + 9] != 0x85)) continue;
                bool reverse = img[h + 9] == 0x85;
                int idx = img[h + 1], bit = img[h + 7];
                if (guard != Guarded(idx)) continue;
                int p = h + 12 + GuardedBody().Length;
                if (p + 6 > img.Length || img[p] != 0xBE || img[p + 3] != 0xE9) continue;
                ushort ret = ReadU16(img, p + 1);
                int next = (p + 6 + (short)ReadU16(img, p + 4)) & 0xFFFF;
                byte[] expect = BuildStub(st & 0xFFFF, ret, next, idx, bit, reverse);
                if (!img.Skip(st).Take(expect.Length).SequenceEqual(expect)) continue;
                site.CmosIndex = idx;
                site.TwoTFirst = reverse;
                site.CmosBit = bit;
                site.ReturnSi = ret;
                site.Next = (st & ~0xFFFF) | next;
                return true;
            }
            return false;
        }

        /// <summary>Length of the stub at site.Stub as installed (guarded or the first, unguarded layout).</summary>
        private static int StubLength(byte[] img, Site site)
        {
            int p = site.Stub;
            if (img[p] == 0xB0 && img[p + 8] == 0x74) return 10 + LegacyBody().Length + 6;
            return SiteCode(site).Length;
        }

        private static bool Guarded(int cmosIndex) { return cmosIndex >= GuardFirst && cmosIndex < GuardCheck; }

        // The first layout (Dec 16 2026): no checksum guard, carrying adds.
        private static bool ReadLegacyStub(byte[] img, Site site)
        {
            int st = site.Stub;
            byte[] head = img.Skip(st).Take(10).ToArray();
            if (head[0] != 0xB0 || head[2] != 0xE6 || head[3] != 0x72 || head[4] != 0xE4 || head[5] != 0x73 ||
                head[6] != 0xA8 || head[8] != 0x74) return false;
            byte[] body = LegacyBody();
            if (head[9] != body.Length) return false;
            for (int i = 0; i < body.Length; i++) if (img[st + 10 + i] != body[i]) return false;
            int p = st + 10 + body.Length;
            if (img[p] != 0xBE || img[p + 3] != 0xE9) return false;
            site.CmosIndex = head[1];
            site.CmosBit = head[7];
            site.ReturnSi = ReadU16(img, p + 1);
            site.Next = (st & ~0xFFFF) | ((p + 6 + (short)ReadU16(img, p + 4)) & 0xFFFF);
            return true;
        }

        // ------------------------------------------------------------------ patching

        /// <summary>Hooks both spots (in place). Runs the emulator check and throws if it fails.</summary>
        public static List<string> Apply(byte[] img, int cmosIndex = DefaultCmosIndex, int cmosBit = DefaultCmosBit)
            => Apply(img, cmosIndex, cmosBit, new NftField(), -1, -1, 0x6FFFE);

        internal static List<string> Apply(byte[] img, int cmosIndex, int cmosBit, NftField conditions, int first, int check, int limit)
        {
            if (cmosIndex < 0 || cmosIndex > 0x7F) throw new ArgumentException("The CMOS index must be 00h-7Fh");
            if (cmosBit <= 0 || cmosBit > 0xFF || (cmosBit & (cmosBit - 1)) != 0) throw new ArgumentException("The CMOS bit must be a single bit");

            if (EarlyHook.Detect(img).State == EarlyHook.HookState.Applied) throw new InvalidOperationException("Remove the early register writes hook first");
            var info = Detect(img);
            if (info.State == HookState.Applied) throw new InvalidOperationException("The Command Rate hook is already applied");
            if (info.State != HookState.Ready) throw new InvalidOperationException("Command Rate hook: " + info.Reason);

            if (!info.TwoTFirst) throw new InvalidOperationException("Command Rate requires CPC off (2T) memory initialization.");
            byte[] original = (byte[])img.Clone();
            var log = new List<string>();
            foreach (var s in info.Sites)
            {
                s.TwoTFirst = true;
                s.CmosIndex = cmosIndex;
                s.CmosBit = cmosBit;
                s.Conditions = conditions;
                s.UpperFirst = first;
                s.UpperCheck = check;
            }
            if (EarlyHook.IsSmall(img))
            {
                int[] at = SmallStubs(img, info.Sites.Select(s => SiteCode(s).Length).ToArray());
                if (at == null) throw new InvalidOperationException("Insufficient blank space for the Command Rate parent checks.");
                for (int i = 0; i < at.Length; i++) info.Sites[i].Stub = at[i];
            }
            byte[] Code(Site s) => info.Shared ? SharedCode(info.Sites) : SiteCode(s);
            foreach (var s in info.Sites)
            {
                byte[] stub = Code(s);
                if (conditions.Gates.Count > 7 || stub.Length > GatedMax ||
                    (s.Stub < limit && s.Stub + stub.Length >= limit) || !IsBlank(img, s.Stub, stub.Length + 1))
                    throw new InvalidOperationException("Insufficient blank space for the Command Rate parent checks.");
            }
            foreach (var s in info.Sites)
            {
                byte[] stub = Code(s), jump = info.Shared && s.Cs != TopSegment ? SharedJump : NearJump(s);
                Buffer.BlockCopy(stub, 0, img, s.Stub, stub.Length);
                Buffer.BlockCopy(jump, 0, img, s.Offset, jump.Length);
                log.Add(string.Format("Command Rate hook: spot {0:X}h -> stub {1:X}h ({2} bytes), then SI={3:X4}h, jmp {4:X}h",
                    s.Offset, s.Stub, stub.Length, s.ReturnSi, s.Next));
            }

            string error = Check(original, img, info.Sites, cmosIndex, cmosBit, log);
            if (error != null)
            {
                Buffer.BlockCopy(original, 0, img, 0, img.Length);
                throw new InvalidOperationException("Command Rate hook check failed, nothing changed: " + error);
            }
            return log;
        }

        /// <summary>Puts the original code back (in place) and blanks the stubs.</summary>
        public static List<string> Remove(byte[] img)
        {
            if (EarlyHook.Detect(img).State == EarlyHook.HookState.Applied) throw new InvalidOperationException("Remove the early register writes hook first");
            var info = Detect(img);
            if (info.State != HookState.Applied) throw new InvalidOperationException("The Command Rate hook is not applied");

            var log = new List<string>();
            foreach (var s in info.Sites)
            {
                // Blank the stub the way the area looked: FFh after FFh padding, else zeros
                int len = info.Shared ? SharedCode(info.Sites).Length : StubLength(img, s);
                byte fill = s.Stub + len < img.Length && img[s.Stub + len] == 0xFF ? (byte)0xFF : (byte)0x00;
                for (int i = 0; i < len; i++) img[s.Stub + i] = fill;

                img[s.Offset] = 0xBE;
                WriteU16(img, s.Offset + 1, s.ReturnSi);
                img[s.Offset + 3] = 0xE9;
                WriteU16(img, s.Offset + 4, (ushort)((s.Next & 0xFFFF) - ((s.Offset & 0xFFFF) + 6)));
                log.Add(string.Format("Command Rate hook removed at {0:X}h (stub {1:X}h cleared)", s.Offset, s.Stub));
            }
            return log;
        }

        private static byte[] LegacyBody()
        {
            var b = new List<byte>();
            b.AddRange(PciRmw(0x80000184, 0x0D, 0x20000000));   // or
            b.AddRange(PciRmw(0x80000198, 0x05, 0x01111100));   // add
            b.AddRange(PciRmw(0x80000194, 0x05, 0x10000000));   // add
            return b.ToArray();
        }

        // 2T: D0F1 84h bit 29 set; D0F1 98h nibbles at bits 8,12,16,20,24 +1 and 94h TDOE (bits 28-30) +1, each only
        // below its maximum, so a nibble at Fh (or TDOE at 7) stays and never carries into its neighbour.
        private static byte[] GuardedBody(bool reverse = false)
        {
            var b = new List<byte>();
            b.AddRange(reverse ? PciRmw(0x80000184, 0x25, 0xDFFFFFFF) : PciRmw(0x80000184, 0x0D, 0x20000000));
            b.AddRange(PciRead(0x80000198));
            foreach (int sh in new[] { 8, 12, 16, 20, 24 }) b.AddRange(TimingStep(sh, 0x0F, reverse));
            b.AddRange(new byte[] { 0x66, 0xEF });                // out dx,eax
            b.AddRange(PciRead(0x80000194));
            b.AddRange(TimingStep(28, 0x07, reverse));
            b.AddRange(new byte[] { 0x66, 0xEF });
            return b.ToArray();
        }

        // mov eax,reg / mov dx,0CF8h / out dx,eax / mov dx,0CFCh / in eax,dx
        private static byte[] PciRead(uint reg)
        {
            var b = new List<byte> { 0x66, 0xB8 };
            b.AddRange(BitConverter.GetBytes(reg));
            b.AddRange(new byte[] { 0xBA, 0xF8, 0x0C, 0x66, 0xEF, 0xBA, 0xFC, 0x0C, 0x66, 0xED });
            return b.ToArray();
        }

        // mov esi,eax / shr esi,sh / and si,max / cmp si,max / je +6 / add eax,1<<sh
        private static byte[] TimingStep(int sh, int max, bool reverse)
        {
            var b = new List<byte> { 0x66, 0x89, 0xC6, 0x66, 0xC1, 0xEE, (byte)sh, 0x83, 0xE6, (byte)max, 0x83, 0xFE, (byte)(reverse ? 0 : max), 0x74, 0x06, 0x66, (byte)(reverse ? 0x2D : 0x05) };
            b.AddRange(BitConverter.GetBytes(1u << sh));
            return b.ToArray();
        }

        /// <summary>The register values the 2T stub leaves (guarded layout).</summary>
        internal static void TwoT(ref uint r84, ref uint r98, ref uint r94)
        {
            r84 |= 0x20000000u;
            foreach (int sh in new[] { 8, 12, 16, 20, 24 }) if (((r98 >> sh) & 0xF) != 0xF) r98 += 1u << sh;
            if (((r94 >> 28) & 7) != 7) r94 += 1u << 28;
        }

        // mov eax,reg / mov dx,0CF8h / out dx,eax / mov dx,0CFCh / in eax,dx / <op> eax,imm / out dx,eax
        private static byte[] PciRmw(uint reg, byte op, uint imm)
        {
            var b = new List<byte> { 0x66, 0xB8 };
            b.AddRange(BitConverter.GetBytes(reg));
            b.AddRange(new byte[] { 0xBA, 0xF8, 0x0C, 0x66, 0xEF, 0xBA, 0xFC, 0x0C, 0x66, 0xED, 0x66, op });
            b.AddRange(BitConverter.GetBytes(imm));
            b.AddRange(new byte[] { 0x66, 0xEF });
            return b.ToArray();
        }

        private static byte[] BuildStub(int stubOfs, ushort retSi, int nextOfs, int cmosIndex, int cmosBit, bool reverse)
        {
            byte[] body = GuardedBody(reverse);
            var s = new List<byte>();
            int guardJump = -1;
            if (Guarded(cmosIndex))
            {
                s.AddRange(UpperCmos.GuardNoStack(GuardFirst, GuardCheck));   // ends with jne rel16 -> skip
                guardJump = s.Count;
            }
            s.AddRange(new byte[] { 0xB0, (byte)cmosIndex, 0xE6, 0x72, 0xE4, 0x73, 0xA8, (byte)cmosBit, 0x0F, (byte)(reverse ? 0x85 : 0x84) });
            s.AddRange(BitConverter.GetBytes((ushort)body.Length));
            s.AddRange(body);
            if (guardJump >= 0)
            {
                // Invalid CMOS means Auto. Skip the bit test and enter the 1T body.
                int delta = reverse ? 12 : s.Count - guardJump;
                s[guardJump - 2] = (byte)delta;
                s[guardJump - 1] = (byte)(delta >> 8);
            }
            s.Add(0xBE);
            s.AddRange(BitConverter.GetBytes(retSi));
            int here = stubOfs + s.Count + 3;
            s.Add(0xE9);
            s.AddRange(BitConverter.GetBytes((ushort)(nextOfs - here)));
            if (s.Count > StubMax) throw new InvalidOperationException("Command Rate stub too long");
            return s.ToArray();
        }

        // ------------------------------------------------------------------ emulator check

        private sealed class CheckBus : IX86Bus
        {
            public byte[] Cmos = new byte[256];
            public byte LastIndex;
            public uint Address;
            public readonly Dictionary<uint, uint> Pci = new Dictionary<uint, uint>();
            public readonly List<uint> Writes = new List<uint>();

            public uint PortIn(ushort port, int size)
            {
                if (port == 0x73) return Cmos[LastIndex];
                if (port == 0xCFC) { uint v; return Pci.TryGetValue(Address, out v) ? v : 0u; }
                return 0;
            }

            public void PortOut(ushort port, int size, uint value)
            {
                if (port == 0x72) LastIndex = (byte)value;
                else if (port == 0xCF8) Address = value;
                else if (port == 0xCFC) { Pci[Address] = value; Writes.Add(Address); }
            }

            public bool HandleInterrupt(X86Cpu cpu, byte vector) { return false; }
        }

        /// <summary>
        /// Runs each hooked spot to its original jump target with random PCI values and CMOS bytes
        /// (1000 cases per spot) and checks SI, which registers were written and their values.
        /// Returns null when all pass.
        /// </summary>
        internal static string Check(byte[] original, byte[] patched, List<Site> sites, int cmosIndex, int cmosBit, List<string> log,
            byte[] savedCmos = null)
        {
            var rnd = new Random(7);
            int cases = 0, failures = 0;
            string first = null;
            foreach (var s in sites)
            {
                int blk = s.Offset & ~0xFFFF;
                ushort seg = blk == 0x60000 ? (ushort)0xE000 : (ushort)0xF000;
                ushort expSi = ReadU16(original, s.Offset + 1);
                int next = (s.Offset + 6 + (short)ReadU16(original, s.Offset + 4)) & 0xFFFF, ip = s.Offset & 0xFFFF;
                byte[] block = new byte[0x10000], top = null;
                Buffer.BlockCopy(patched, blk, block, 0, block.Length);
                if (s.Cs >= 0)
                {
                    // one stub for both: run each spot in its real segment, with the top block there too
                    int nextAt = EarlyHook.Phys(blk | next);
                    seg = (ushort)s.Cs;
                    next = nextAt - (s.Cs << 4);
                    ip = EarlyHook.Phys(s.Offset) - (s.Cs << 4);
                    top = new byte[0x10000];
                    Buffer.BlockCopy(patched, patched.Length - 0x10000, top, 0, top.Length);
                }

                for (int t = 0; t < (savedCmos == null ? 1000 : 1); t++)
                {
                    uint r84 = (NextU32(rnd) & ~0x20000000u) | (s.TwoTFirst ? 0x20000000u : 0u);
                    uint r98 = NextU32(rnd);                  // any nibbles, Fh included: the stub must not carry
                    uint r94 = NextU32(rnd);
                    if (t % 4 == 1) r98 |= 0x0FFFFF00u;       // all saturated
                    if (t % 4 == 2) r94 |= 0x70000000u;
                    var cmos = new byte[256];
                    if (savedCmos != null) Array.Copy(savedCmos, cmos, Math.Min(256, savedCmos.Length));
                    else
                    {
                        for (int k = 0; k < 256; k++) cmos[k] = (byte)rnd.Next(256);
                        if (s.UpperFirst >= 0 && t % 8 != 6) UpperCmos.SetChecksum(cmos, s.UpperFirst, s.UpperCheck);
                        if (t % 8 != 7) UpperCmos.SetChecksum(cmos, GuardFirst, GuardCheck);   // 1 in 8: garbage CMOS
                    }
                    byte c = cmos[cmosIndex];
                    bool valid = !Guarded(cmosIndex) || UpperCmos.ChecksumOk(k => cmos[k], GuardFirst, GuardCheck);

                    valid &= (s.UpperFirst < 0 || UpperCmos.ChecksumOk(k => cmos[k], s.UpperFirst, s.UpperCheck))
                        && NftGate.AllAllow(s.Conditions.Gates, k => cmos[k]);
                    var bus = new CheckBus { Cmos = cmos };
                    bus.Pci[0x80000184] = r84; bus.Pci[0x80000198] = r98; bus.Pci[0x80000194] = r94;
                    var cpu = new X86Cpu { Bus = bus, ExitSegment = seg, ExitOffset = next };
                    cpu.Load(blk == 0x60000 ? (ushort)0xE000 : TopSegment, 0, block);
                    if (top != null) cpu.Load(TopSegment, 0, top);
                    cpu.S[X86Cpu.CS] = seg;
                    cpu.S[X86Cpu.SS] = seg;              // no stack there: the BIOS has set SS = CS
                    cpu.Ip = (uint)ip;

                    string why = null;
                    try
                    {
                        for (int n = 0; n < 5000 && !cpu.Exited; n++) cpu.Step();
                        if (!cpu.Exited) why = "did not reach the original jump target";
                        else if (cpu.SI != expSi) why = string.Format("SI {0:X4}h, expected {1:X4}h", cpu.SI, expSi);
                        else if ((valid && (c & cmosBit) != 0) != s.TwoTFirst)
                        {
                            uint e84 = r84, e98 = r98, e94 = r94;
                            if (s.TwoTFirst)
                            {
                                e84 &= ~0x20000000u;
                                for (int shift = 8; shift <= 24; shift += 4)
                                    if (((e98 >> shift) & 15) != 0) e98 -= 1u << shift;
                                if ((e94 & 0x70000000) != 0) e94 -= 1u << 28;
                            }
                            else TwoT(ref e84, ref e98, ref e94);
                            if (!bus.Writes.SequenceEqual(new uint[] { 0x80000184, 0x80000198, 0x80000194 }) ||
                                bus.Pci[0x80000184] != e84 || bus.Pci[0x80000198] != e98 || bus.Pci[0x80000194] != e94)
                                why = "Command Rate writes differ";
                        }
                        else if (bus.Writes.Count != 0) why = "Unexpected Command Rate writes";
                    }
                    catch (EmuFault ex) { why = ex.Message; }

                    cases++;
                    if (why != null)
                    {
                        failures++;
                        if (first == null) first = string.Format("spot {0:X}h, CMOS {1:X2}h: {2}", s.Offset, c, why);
                    }
                }
            }
            log.Add(string.Format("Command Rate hook check: {0} emulated cases, {1} failures", cases, failures));
            return failures == 0 ? null : first;
        }

        // ------------------------------------------------------------------ helpers

        private static uint NextU32(Random r) { return (uint)r.Next(0x10000) << 16 | (uint)r.Next(0x10000); }

        private static ushort ReadU16(byte[] d, int o) { return (ushort)(d[o] | d[o + 1] << 8); }

        private static void WriteU16(byte[] d, int o, ushort v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }

        private static bool IsBlank(byte[] d, int o, int n)
        {
            if (o + n > d.Length) return false;
            byte f = d[o];
            if (f != 0x00 && f != 0xFF) return false;
            for (int i = 0; i < n; i++) if (d[o + i] != f) return false;
            return true;
        }

        private static int IndexOf(byte[] d, byte[] pat, int from)
        {
            for (int i = from; i <= d.Length - pat.Length; i++)
            {
                int j = 0;
                while (j < pat.Length && d[i + j] == pat[j]) j++;
                if (j == pat.Length) return i;
            }
            return -1;
        }
    }
}
