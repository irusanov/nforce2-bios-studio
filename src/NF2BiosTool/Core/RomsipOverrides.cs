using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Setup settings that change fields of the ROMSIP table (NftAction.IsRomsip), for chipset values that are read-only
    /// registers loaded from the table at reset, such as the S2K delays.
    ///
    /// They are ordinary Setup items. Their list is stored with the early settings (EarlyHook), which skips them. When the
    /// image is saved, this list goes into the profile block (version 5, or 6 when all settings have the same parent) together with other hook code
    /// (Tests/RomsipOverride.asm). The app works with the list in the form of version 4, which has every value in a fixed
    /// place, and packs it for the block. Blocks of version 4 hold it as is and are still read:
    ///  - POST: the copy hook takes the selected profile, or with Auto the BIOS's own table, and patches the settings into
    ///    it before Award writes the slot and resets. Auto in a setting leaves the table's own value.
    ///  - Save &amp; Exit: the check hook requests that update when the slot does not hold the selected table with these
    ///    settings, also when it still carries them after CMOS was cleared.
    /// Without such settings the block keeps the plain form.
    /// </summary>
    public static partial class RomsipProfiles
    {
        private const byte OverrideVersion = 6, PackedOverrideVersion = 5, LongOverrideVersion = 4;
        private const int EntryHeader = 16, GateSize = 6;
        private const int ThunkSize = 13;
        private const int EveryRowFlag = 1, CountingFlag = 2, OneIsZeroFlag = 4;
        private const int RawKind = 0, RawZeroKind = 1, CountKind = 2, ByteKind = 3, WordKind = 4, LongForm = 2;

        private static bool HasOverrides(byte[] list) { return list != null && list.Length > 1; }

        /// <summary>The ROMSIP table writes among these fields in the long form (format in RomsipOverride4.asm); null when there are none.</summary>
        internal static byte[] EncodeOverrides(IEnumerable<NftField> fields)
        {
            var list = new List<byte>();
            foreach (var f in fields ?? Enumerable.Empty<NftField>())
                foreach (var a in f.Actions.Where(x => x.IsRomsip))
                {
                    string where = string.Format("ROMSIP table setting at CMOS {0:X2}h/{1:X2}h: ", f.CmosIndex, f.CmosMask);
                    if (f.Relative) throw new InvalidOperationException(where + "relative writes are not possible.");
                    if (a.Register < 4 || a.WriteMask == 0 || f.CmosMask == 0) throw new InvalidOperationException(where + "invalid write.");
                    if (a.OneIsZero && f.Lut.Count > 0) throw new InvalidOperationException(where + "1 = 0 is for typed numbers, not for a list of values.");
                    bool counting = f.Lut.Count > 0 && f.Lut.Select((v, i) => v == i).All(x => x);
                    int words = counting ? 0 : f.Lut.Count;
                    int size = EntryHeader + 2 * words + GateSize * f.Gates.Count;
                    if (size > 255 || f.Lut.Count > 255) throw new InvalidOperationException(where + "too many options or parent settings.");
                    list.AddRange(new[] { (byte)size, f.CmosIndex, f.CmosMask, (byte)ShiftOf(f.CmosMask), (byte)f.Lut.Count, (byte)a.Register,
                        (byte)((a.EveryRow ? EveryRowFlag : 0) | (counting ? CountingFlag : 0) | (a.OneIsZero ? OneIsZeroFlag : 0)), (byte)f.Gates.Count });
                    list.AddRange(BitConverter.GetBytes(a.WriteMask));
                    list.AddRange(BitConverter.GetBytes(a.Multiplier));
                    if (!counting) foreach (ushort v in f.Lut) list.AddRange(BitConverter.GetBytes(v));
                    foreach (var g in f.Gates)
                    {
                        if (g.ParentMask == 0) throw new InvalidOperationException(where + "invalid parent setting.");
                        list.Add(g.ParentIndex);
                        // the parent values the write runs for: 1 = below, 2 = equal, 4 = above the gate's value
                        list.Add((byte)(g.Kind == LinkKind.EnableWhenEqual ? 2 : g.Kind == LinkKind.DisableWhenEqual ? 5 : g.Kind == LinkKind.DisableWhenBelow ? 6 : 3));
                        list.AddRange(BitConverter.GetBytes(g.ParentMask));
                        list.AddRange(BitConverter.GetBytes(g.Value));
                    }
                }
            if (list.Count == 0) return null;
            list.Add(0);
            return list.ToArray();
        }

        /// <summary>Whether the installed block already carries exactly these table settings.</summary>
        internal static bool SameOverrides(Info info, byte[] list)
        {
            return HasOverrides(list) ? info.Overrides != null && info.Overrides.SequenceEqual(list) : info.Overrides == null;
        }

        /// <summary>Rewrites the installed block with these table settings (null = the plain form), in place on both arrays.</summary>
        internal static List<string> SetOverrides(byte[] sys, byte[] ext, byte[] image, byte[] list)
        {
            var info = Detect(sys, image);
            if (info.State != HookState.Applied) throw new InvalidOperationException("No ROMSIP profiles are installed.");
            return Apply(sys, ext, image, info.Profiles, info.CmosIndex, info.CmosMask, info.RequiresSelector, list);
        }

        private static int ShiftOf(int mask)
        {
            int shift = 0;
            while (mask != 0 && ((mask >> shift) & 1) == 0) shift++;
            return shift;
        }

        private static IEnumerable<int> Entries(byte[] list)
        {
            for (int p = 0; list != null && list[p] != 0; p += list[p]) yield return p;
        }

        private static int CountOverrides(byte[] list) { return Entries(list).Count(); }

        private static void UseOverrides(byte[] sys, Info info, byte[] list)
        {
            int count;
            int first = Romsip.FindTableRun(sys, out count);
            if (first < 0 || count < 1 || first + count * Romsip.TableSize > 0x10000)
                throw new InvalidOperationException("Settings that change the ROMSIP table need the BIOS's own tables in the E000 half of the system BIOS.");
            foreach (int p in Entries(list))
                foreach (int at in Targets(list, p))
                    if (info.Kept.Contains(at)) throw new InvalidOperationException(string.Format(
                        "ROMSIP bytes {0:X2}-{1:X2}h cannot be a Setup setting: this BIOS keeps them from the flash slot.", at, at + 3));
            info.Overrides = list;
            info.Format = SharedGate(list) != null ? OverrideVersion : PackedOverrideVersion;
            info.StockAt = first;
            info.StockCount = count;
        }

        /// <summary>The dwords of the table an entry changes.</summary>
        private static IEnumerable<int> Targets(byte[] list, int entry)
        {
            for (int at = list[entry + 5]; at < 0x100; at += 8)
            {
                yield return at;
                if ((list[entry + 6] & EveryRowFlag) == 0) yield break;
            }
        }

        /// <summary>The gate that comes first in every entry, null when they differ. Version 6 stores it once.</summary>
        private static byte[] SharedGate(byte[] list)
        {
            byte[] shared = null;
            foreach (int p in Entries(list))
            {
                if (list[p + 7] == 0) return null;
                byte[] gate = Sub(list, p + list[p] - GateSize * list[p + 7], GateSize);
                if (shared != null && !shared.SequenceEqual(gate)) return null;
                shared = gate;
            }
            return shared;
        }

        /// <summary>
        /// The list as the hook reads it (format in RomsipOverride.asm), without the gate that the block stores once.
        /// Unpack gives back exactly the same list.
        /// </summary>
        private static byte[] Pack(byte[] list, bool sharedGate)
        {
            int skip = sharedGate ? 1 : 0;
            var r = new List<byte>();
            foreach (int p in Entries(list))
            {
                int options = list[p + 4], flags = list[p + 6], gates = list[p + 7] - skip;
                uint mask = BitConverter.ToUInt32(list, p + 8), multiplier = BitConverter.ToUInt32(list, p + 12);
                var words = (flags & CountingFlag) != 0 ? new int[0] : Enumerable.Range(0, options).Select(i => (int)W(list, p + EntryHeader + 2 * i)).ToArray();
                int kind = options == 0 ? (flags & OneIsZeroFlag) != 0 ? RawZeroKind : RawKind
                    : (flags & CountingFlag) != 0 ? CountKind : words.All(v => v < 256) ? ByteKind : WordKind;
                int shift = 0, width = 0;
                while (((mask >> shift) & 1) == 0) shift++;
                while (shift + width < 32 && ((mask >> (shift + width)) & 1) != 0) width++;
                // a shift by 32 does nothing on x86, so a whole dword takes the long form
                bool longForm = gates > 0 || width == 32 || mask != ((1u << width) - 1) << shift || multiplier != 1u << shift;
                var e = new List<byte> { 0, list[p + 1], list[p + 2],
                    (byte)(list[p + 5] | ((flags & EveryRowFlag) != 0 ? 1 : 0) | (longForm ? LongForm : 0)), (byte)((longForm ? 0 : shift) | kind << 5) };
                if (kind >= CountKind) e.Add((byte)options);
                foreach (int v in words)
                {
                    e.Add((byte)v);
                    if (kind == WordKind) e.Add((byte)(v >> 8));
                }
                if (longForm)
                {
                    e.AddRange(Sub(list, p + 8, 8));
                    e.Add((byte)gates);
                    e.AddRange(Sub(list, p + list[p] - GateSize * gates, GateSize * gates));
                }
                else e.Add((byte)width);
                e[0] = (byte)e.Count;                            // never longer than the entry it comes from
                r.AddRange(e);
            }
            r.Add(0);
            return r.ToArray();
        }

        /// <summary>The list a block carries in its packed form; null when it is not one Pack makes.</summary>
        private static byte[] Unpack(byte[] packed, byte[] sharedGate)
        {
            var r = new List<byte>();
            for (int p = 0; packed[p] != 0; p += packed[p])
            {
                int end = p + packed[p], at = p + 5, form = packed[p + 3], kind = packed[p + 4] >> 5, shift = packed[p + 4] & 31;
                if (kind > WordKind || packed[p + 2] == 0) return null;
                int options = kind >= CountKind ? packed[at++] : 0, size = kind == ByteKind ? 1 : kind == WordKind ? 2 : 0;
                bool longForm = (form & LongForm) != 0;
                if (at + options * size + (longForm ? 9 : 1) > end) return null;
                var words = new List<byte>();
                for (int i = 0; i < options && size > 0; i++, at += size)
                {
                    words.Add(packed[at]);
                    words.Add(size == 2 ? packed[at + 1] : (byte)0);
                }
                uint mask, multiplier;
                int gates = 0;
                if (longForm)
                {
                    mask = BitConverter.ToUInt32(packed, at);
                    multiplier = BitConverter.ToUInt32(packed, at + 4);
                    gates = packed[at + 8];
                    at += 9;
                }
                else
                {
                    int width = packed[at++];
                    if (width < 1 || width + shift > 32 || width == 32) return null;
                    mask = ((1u << width) - 1) << shift;
                    multiplier = 1u << shift;
                }
                int all = gates + (sharedGate == null ? 0 : 1), length = EntryHeader + words.Count + GateSize * all;
                if (mask == 0 || length > 255 || at + GateSize * gates != end) return null;
                r.AddRange(new[] { (byte)length, packed[p + 1], packed[p + 2], (byte)ShiftOf(packed[p + 2]), (byte)options, (byte)(form & 0xFC),
                    (byte)((form & 1) | (kind == CountKind ? CountingFlag : 0) | (kind == RawZeroKind ? OneIsZeroFlag : 0)), (byte)all });
                r.AddRange(BitConverter.GetBytes(mask));
                r.AddRange(BitConverter.GetBytes(multiplier));
                r.AddRange(words);
                if (sharedGate != null) r.AddRange(sharedGate);
                r.AddRange(Sub(packed, at, GateSize * gates));
            }
            r.Add(0);
            var list = r.ToArray();
            return Pack(list, sharedGate != null).SequenceEqual(packed) ? list : null;
        }

        private static byte[] OverrideCode(int format) { return format == LongOverrideVersion ? RomsipOverrideCode.Code4 : format == PackedOverrideVersion ? RomsipOverrideCode.Code5 : RomsipOverrideCode.Code; }
        private static int[] OverrideRelocations(int format) { return format == LongOverrideVersion ? RomsipOverrideCode.Relocations4 : format == PackedOverrideVersion ? RomsipOverrideCode.Relocations5 : RomsipOverrideCode.Relocations; }

        private static int OverrideCodeAt(Info info, int n, int sites)
        {
            return HookOffsets(n, sites) + 2 + 2 * sites + (ThunkSize + (info.LowTarget && !info.Shifted ? LowTargetCode.Length + 2 : 0)) * sites;
        }

        // The list ends the block. ReadBlock then rebuilds the whole block and compares it.
        private static bool ReadOverrides(byte[] sys, Info info)
        {
            int start = info.Block + OverrideCodeAt(info, info.Profiles.Count, info.Copies.Count) + OverrideCode(info.Format).Length;
            int end = info.Block + info.BlockLength;
            byte[] shared = null;
            if (info.Format == OverrideVersion)
            {
                if (start + GateSize > end) return false;
                shared = Sub(sys, start, GateSize);
                start += GateSize;
            }
            int p = start;
            while (p < end && sys[p] != 0)
            {
                if (sys[p] < (info.Format == LongOverrideVersion ? EntryHeader : 6) || p + sys[p] >= end) return false;
                p += sys[p];
            }
            if (p == start || p + 1 != end) return false;
            byte format = info.Format;
            byte[] list = Sub(sys, start, end - start);
            if (format != LongOverrideVersion && (list = Unpack(list, shared)) == null) return false;
            try { UseOverrides(sys, info, list); }
            catch (InvalidOperationException) { return false; }
            info.Format = format;
            return true;
        }

        /// <summary>Completes a version 4 to 6 block after its data: hook entries, the assembled code, then the settings.</summary>
        private static byte[] AddOverrideCode(Asm a, Info info, int block, int n, int idx, int mask, int shift)
        {
            int sites = info.Copies.Count;
            int code = block + OverrideCodeAt(info, n, sites);
            byte[] body = (byte[])OverrideCode(info.Format).Clone();
            if (info.CountsDwords)
                for (int i = 0; i + 6 <= body.Length; i++)
                    if (Match(body, i, new[] { 0x66, 0xB9, -1, -1, 0x00, 0x00 })) WriteU16(body, i + 2, (ushort)(W(body, i + 2) / 4));   // mov ecx,100h / 20h
            if (info.Small) body[Find(body, 0, body.Length, new[] { 0x83, 0xCE, 0x07 }) + 2] = 0;      // or si,7: no bank in the address
            foreach (int r in OverrideRelocations(info.Format)) WriteU16(body, r, (ushort)(W(body, r) + code));
            for (int k = 0; k < sites; k++) CopyHook(a, info, k, () => a.Rel16To(W(body, 20)));
            WriteU16(body, 0, (ushort)info.SlotVar);
            WriteU16(body, 2, (ushort)info.ReadFn);
            WriteU16(body, 4, (ushort)info.FlagFn);
            body[6] = (byte)idx; body[7] = (byte)mask; body[8] = (byte)shift; body[9] = (byte)n;
            WriteU16(body, 10, (ushort)a.Of("ptrs"));
            WriteU16(body, 12, (ushort)(block + DSkip));
            WriteU16(body, 14, (ushort)info.StockAt);
            WriteU16(body, 16, (ushort)info.StockCount);
            byte[] shared = info.Format == OverrideVersion ? SharedGate(info.Overrides) : new byte[0];
            WriteU16(body, 18, (ushort)(code + body.Length + shared.Length));
            a.E(body.Select(x => (int)x).ToArray());
            a.E(shared.Select(x => (int)x).ToArray());
            a.E((info.Format == LongOverrideVersion ? info.Overrides : Pack(info.Overrides, shared.Length > 0)).Select(x => (int)x).ToArray());
            a.LabelAt("check", W(body, 22));
            byte[] built = a.Done();
            WriteU16(built, DLength, (ushort)built.Length);
            int f = HookOffsets(n, sites);
            WriteU16(built, f, (ushort)(a.Of("check") - block));
            for (int k = 0; k < sites; k++) WriteU16(built, f + 2 + 2 * k, (ushort)(a.Of("copy" + k) - block));
            return built;
        }

        // ------------------------------------------------------------------ emulator check

        /// <summary>The CMOS bits the settings and their parents use, per index.</summary>
        private static byte[] OverrideBits(Info info)
        {
            var used = new byte[256];
            foreach (int p in Entries(info.Overrides))
            {
                used[info.Overrides[p + 1]] |= info.Overrides[p + 2];
                foreach (int g in EntryGates(info.Overrides, p))
                {
                    int i = info.Overrides[g];
                    used[i] |= info.Overrides[g + 2];
                    used[(i + 1) & 0xFF] |= info.Overrides[g + 3];
                }
            }
            return used;
        }

        private static IEnumerable<int> EntryGates(byte[] list, int entry)
        {
            int count = list[entry + 7];
            for (int i = 0; i < count; i++) yield return entry + list[entry] - GateSize * (count - i);
        }

        /// <summary>The table with the settings in these CMOS bytes applied: the reference for the hook code.</summary>
        internal static byte[] Patch(byte[] table, byte[] list, Func<int, byte> cmos)
        {
            var r = (byte[])table.Clone();
            foreach (int p in Entries(list))
            {
                int option = (cmos(list[p + 1]) & list[p + 2]) >> list[p + 3], options = list[p + 4];
                if (option == 0 || (options != 0 && option > options)) continue;
                if (!EntryGates(list, p).All(g =>
                {
                    int m = W(list, g + 2), v = (cmos(list[g]) | cmos((list[g] + 1) & 0xFF) << 8) & m;
                    int relation = (v >> ShiftOf(m)).CompareTo(W(list, g + 4));
                    return (list[g + 1] & (relation < 0 ? 1 : relation == 0 ? 2 : 4)) != 0;
                })) continue;
                uint value = options == 0 ? (option == 1 && (list[p + 6] & OneIsZeroFlag) != 0 ? 0 : (uint)option) : (list[p + 6] & CountingFlag) != 0 ? (uint)option - 1 : (uint)W(list, p + EntryHeader + 2 * (option - 1));
                uint writeMask = BitConverter.ToUInt32(list, p + 8);
                value = unchecked(value * BitConverter.ToUInt32(list, p + 12)) & writeMask;
                foreach (int at in Targets(list, p))
                    Buffer.BlockCopy(BitConverter.GetBytes((BitConverter.ToUInt32(r, at) & ~writeMask) | value), 0, r, at, 4);
            }
            return r;
        }

        /// <summary>
        /// Changes the profile and the table settings at random and checks each Save &amp; Exit and POST: the slot must end up
        /// as the selected table with the settings, nothing may ask for a second update, and after CMOS is cleared the next
        /// save must bring back the BIOS's own table.
        /// </summary>
        private static string VerifyOverrides(byte[] sys, byte[] stockSys, byte[] ext, byte[] image, Info info,
            SetupItem pairItem, SetupItem fsbItem, List<string> log, ref int cases)
        {
            var random = new Random(462);
            var used = OverrideBits(info);
            var parents = new byte[256];                        // the bits that switch settings on and off
            foreach (int p in Entries(info.Overrides))
                foreach (int g in EntryGates(info.Overrides, p))
                {
                    parents[info.Overrides[g]] |= info.Overrides[g + 2];
                    parents[(info.Overrides[g] + 1) & 0xFF] |= info.Overrides[g + 3];
                }
            bool gated = parents.Any(x => x != 0);
            int n = info.Profiles.Count, fsb = fsbItem == null ? 0 : fsbItem.Min;
            foreach (bool strap in new[] { false, true })
                for (int pair = 0; pair < 2; pair++)
                {
                    var m = new Machine(sys, ext, image, info, pairItem, fsbItem) { Strap = strap };
                    var stock = new Machine(stockSys, ext, image, info, pairItem, fsbItem) { Strap = strap };
                    string err = stock.Update(pair, fsb, 0);
                    if (err != null) return err;
                    byte[] own = stock.Slot();              // what the BIOS picks for this board state
                    err = m.Update(pair, fsb, 0);
                    if (err != null) return err;
                    if (!m.Slot().SequenceEqual(own)) return "Auto changed the BIOS's own table";
                    int saved = 0;
                    for (int step = 0; step < 14; step++)
                    {
                        // steps 5 and 11: CMOS was cleared, so Setup and RTC both hold zeros while the slot keeps its table
                        bool cleared = step % 6 == 5;
                        int profile = cleared ? 0 : step % 3 == 0 ? saved : random.Next(n + 1);
                        // steps 4, 7 and 10 only switch parents, all of them or some, and leave the settings alone
                        bool switched = gated && step > 0 && step % 3 == 1 && step != 1;
                        if (switched)
                        {
                            for (int i = 0; i < 256; i++) m.Staged[i] ^= step == 7 ? parents[i] : (byte)(random.Next(256) & parents[i]);
                            profile = saved;
                        }
                        else if (cleared) { Array.Clear(m.Staged, 0, 256); Array.Clear(m.Saved, 0, 256); saved = 0; }
                        else
                            for (int i = 0; i < 256; i++)
                                if (used[i] != 0 && random.Next(3) != 0) m.Staged[i] = (byte)(random.Next(256) & used[i]);
                        string where = string.Format("strap {0}, CPU Interface {1}, step {2}, profile value {3} (was {4})", strap ? 1 : 0, pair, step, profile, saved);
                        bool same = profile == saved && m.Staged.SequenceEqual(m.Saved);
                        byte[] before = m.Slot();
                        byte[] cmos = m.StagedCmos(pair, fsb, profile);
                        Func<byte[], byte[]> finished = auto => Merge(Patch(profile > 0 ? info.Profiles[profile - 1].Table : auto, info.Overrides, i => cmos[i]), before, info.Kept);
                        byte[] expected = finished(own);
                        bool flagged;
                        err = m.Save(pair, fsb, profile, saved, out flagged);
                        if (err != null) return where + ": " + err;
                        // On Auto the hook leaves any of the BIOS's own tables in the slot, as long as it carries these settings.
                        // A profile that equals one of them can stay behind this way.
                        bool settled = before.SequenceEqual(expected) || (profile == 0 && Enumerable.Range(0, info.StockCount)
                            .Any(t => finished(Sub(stockSys, info.StockAt + t * Romsip.TableSize, Romsip.TableSize)).SequenceEqual(before)));
                        if (!flagged && !settled) return where + ": Save & Exit did not flag the update";
                        if (flagged && same && before.SequenceEqual(expected)) return where + ": Save & Exit flagged an update that was not needed";
                        saved = profile;
                        if (flagged)
                        {
                            err = m.Update(pair, fsb, profile);
                            if (err != null) return where + ": " + err;
                            if (!m.Slot().SequenceEqual(expected)) return where + ": the update wrote a different table than expected";
                            err = m.Save(pair, fsb, profile, profile, out flagged);
                            if (err != null) return where + ": " + err;
                            if (flagged) return where + ": a second Save & Exit flags again (repeat flash)";
                        }
                        // the other update paths (AN7 uGuru) must patch the table they pick themselves
                        byte[] flash = (byte[])m.Flash.Clone();
                        foreach (var cp in info.Copies.Skip(1))
                        {
                            stock.SetFlash(flash);
                            err = stock.Update(pair, fsb, 0, cp) ?? m.Update(pair, fsb, profile, cp);
                            if (err != null) return where + ": " + err;
                            if (!m.Slot().SequenceEqual(finished(stock.Slot()))) return where + string.Format(": the update at E000:{0:X4} wrote a different table than expected", cp.Site);
                            m.SetFlash(flash);
                        }
                        cases++;
                    }
                }
            if (log != null) log.Add("ROMSIP table settings: random changes, cleared CMOS and repeated saves passed");
            return null;
        }
    }
}
