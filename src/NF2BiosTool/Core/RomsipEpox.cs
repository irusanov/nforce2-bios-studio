using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// ROMSIP profiles and table settings on EPoX 8RDA+ / 8RDA3+ boards. Their BIOS does the same as the others, but with other
    /// code: Save &amp; Exit requests the update with bit 0 of CMOS C8h, the next start copies the table and writes the flash, and
    /// 256 KB images also correct their two checksums. E000 has no room for the hook, so it goes to the end of awardext.rom
    /// (Tests/RomsipEpox.asm), which is loaded at segment 1000h in both places.
    ///
    /// The profile records in the flash are the whole configuration. The hook in the two modules is made from them and from the
    /// table settings of the early hook when the image is packed, and taken out when an image is opened (AwardRomsipEpox.cs).
    /// The editors only ever see the modules without it. Nothing here runs for a BIOS that FindEpox does not recognize.
    /// </summary>
    public static partial class RomsipProfiles
    {
        private static readonly byte[] EpoxHeader = Encoding.ASCII.GetBytes("$RSE"), EpoxCode = Encoding.ASCII.GetBytes("$RSX");
        private const byte EpoxVersion = 1;
        // header of the records: 0 signature, 4 version, 5 CMOS index, 6 mask, 7 shift, 8 profiles, 9 what the area was filled with,
        // 0A CRC of the records, 0C CRC of the 12 bytes before it
        private const int EpoxHeaderSize = 16;
        // header of the hook: 0 signature, 4 length of awardext without it, 6 length, 8 CRC of the code behind the header
        private const int EpoxCodeHeader = 10;
        private const int EpoxSegmentTop = 0xFE00;
        private const int SmallSum = 0x39FFE, SmallDecomp = 0x39400;

        private static readonly int[] EpoxCopyStock = { 0x57, 0x66, 0xB9, 0x00, 0x01, 0x00, 0x00, 0xF3, 0xA4, 0x5F };
        private static readonly int[] EpoxCopyHooked = { 0x57, 0x9A, -1, -1, 0x00, 0x10, 0x90, 0xF3, 0xA4, 0x5F };
        // je done / or byte [bp+0C8h],1 / jmp done
        private static readonly int[] EpoxCheckStock = { 0x0F, 0x84, -1, -1, 0x80, 0x8E, 0xC8, 0x00, 0x01, 0xE9, -1, -1 };
        private static readonly int[] EpoxCheckHooked = { 0x90, 0x90, 0x90, 0x90, 0x9A, -1, -1, 0x00, 0x10, 0xE9, -1, -1 };
        // push ds / push es / pushad / test byte [bp+0C8h],8 / jz / mov si,CPU Interface
        private static readonly int[] EpoxEntry = { 0x1E, 0x06, 0x66, 0x60, 0xF6, 0x86, 0xC8, 0x00, 0x08, 0x74, -1, 0xBE };
        // movzx ax,al / shl ax / mov si,rows / add si,ax / mov ah,[bp+0C6h] / mov al,[bp+0C7h] / cmp cs:[si],ah / jnz / cmp cs:[si+n],al
        private static readonly int[] EpoxRow1 = { 0x0F, 0xB6, 0xC0, 0xD1, 0xE0 }, EpoxRowN = { 0x0F, 0xB6, 0xC0, 0xC1, 0xE0, -1 };
        private static readonly int[] EpoxRow = { 0xBE, -1, -1, 0x03, 0xF0, 0x8A, 0xA6, 0xC6, 0x00, 0x8A, 0x86, 0xC7, 0x00, 0x2E, 0x38, 0x24, 0x75, -1, 0x2E, 0x38, 0x44, -1 };
        // call the strap routine in awardext / mov cx,0F0h / call PCI read / test bl,al
        private static readonly int[] EpoxStrap = { 0x9A, -1, -1, 0x00, 0x10, 0xB9, 0xF0, 0x00, 0xE8, -1, -1, 0x84, 0xC3 };
        private static readonly int[] EpoxWrite = { 0x66, 0x57, 0x66, 0x55, 0x66, 0x0F, 0xB7, 0xEC, 0x83, 0xEC, 0x14, 0x67, 0xC6, 0x45, 0xEC, 0x00, 0x68, 0x00, 0xF0, 0x0F, 0xA9, 0xE8 };

        /// <summary>The places in an EPoX system BIOS that the hook needs.</summary>
        internal sealed class EpoxSite
        {
            public int Entry, Check, Exit, Copy, Strap, Write, Slot, RowAt, RowShift, RowSecond, Pair, Fsb;
            public List<int> Kept = new List<int>();
            public FlashReader Read;
            public bool Hooked;
        }

        /// <summary>Null for every BIOS but the EPoX ones whose code matches in all places, with or without the hook.</summary>
        internal static EpoxSite FindEpox(byte[] sys, out string reason)
        {
            reason = "this BIOS updates its ROMSIP table with code of its own that the profile selector does not know";
            if (sys == null || sys.Length < 0x20000) return null;
            var reader = FlashReader.Find(sys);
            if (reader == null || !reader.Dwords) return null;
            var x = new EpoxSite { Read = reader, Entry = Only(sys, EpoxEntry, 0, 0x10000) };
            if (x.Entry < 0) return null;
            int end = Math.Min(0x10000, x.Entry + 0x300);
            int stock = Only(sys, EpoxCheckStock, x.Entry, end), hooked = Only(sys, EpoxCheckHooked, x.Entry, end);
            x.Hooked = hooked >= 0;
            x.Check = x.Hooked ? hooked : stock;
            x.Copy = Only(sys, x.Hooked ? EpoxCopyHooked : EpoxCopyStock, x.Entry, end);
            if (x.Check < 0 || x.Copy < x.Check || (stock >= 0) == x.Hooked) return null;
            x.Exit = (x.Check + 12 + (short)W(sys, x.Check + 10)) & 0xFFFF;
            // popad / pop es / pop ds / ret
            if (!Match(sys, x.Exit, new[] { 0x66, 0x61, 0x07, 0x1F, 0xC3 }) || x.Exit < x.Copy) return null;
            if (!x.Hooked && ((x.Check + 4 + (short)W(sys, x.Check + 2)) & 0xFFFF) != x.Exit) return null;
            for (int p = x.Copy; p >= 5 && sys[p - 5] == 0x26 && sys[p - 4] == 0x66 && sys[p - 3] == 0xFF && sys[p - 2] == 0x75; p -= 5) x.Kept.Insert(0, sys[p - 1]);
            if (x.Kept.Count == 0 || x.Kept.Any(k => (k & 3) != 0 || k > 0xFC)) return null;
            for (int i = x.Kept.Count - 1, q = x.Copy + 10; i >= 0; i--, q += 5)
                if (!Match(sys, q, new[] { 0x26, 0x66, 0x8F, 0x45, x.Kept[i] })) return null;
            x.Kept.Sort();

            int row = Only(sys, EpoxRow, x.Entry, x.Check);
            if (row < 0) return null;
            if (Match(sys, row - 5, EpoxRow1)) x.RowShift = 1;
            else if (Match(sys, row - 6, EpoxRowN)) x.RowShift = sys[row - 1];
            else return null;
            x.RowAt = W(sys, row + 1);
            x.RowSecond = sys[row + EpoxRow.Length - 1];
            int slot = Find(sys, x.Check, x.Copy, new[] { 0xBB, -1, -1, 0x2E, 0x66, 0x8B, 0x3F });
            int strap = Only(sys, EpoxStrap, x.Check, x.Copy);
            int write = Only(sys, EpoxWrite, 0x10000, 0x20000);
            if (slot < 0 || strap < 0 || write < 0) return null;
            x.Slot = W(sys, slot + 1);
            x.Strap = W(sys, strap + 1);
            x.Write = write - 0x10000;
            // the two items the check compares: mov si,item / push cs
            x.Pair = W(sys, x.Entry + 12);
            int fsb = Find(sys, x.Entry + 14, x.Check, new[] { 0xBE, -1, -1, 0x0E, 0x68 });
            if (fsb < 0) return null;
            x.Fsb = W(sys, fsb + 1);
            reason = null;
            return x;
        }

        private static int Only(byte[] d, int[] pattern, int from, int to)
        {
            int at = Find(d, from, to, pattern);
            return at >= 0 && Find(d, at + 1, to, pattern) < 0 ? at : -1;
        }

        // ------------------------------------------------------------------ records in the flash

        private static int FindEpoxRecords(byte[] image)
        {
            if (image != null)
                for (int p = image.Length - 0x10000; p >= 0 && p < image.Length - BankReserveTop; p += 16)
                    if (image[p] == EpoxHeader[0] && Matches(image, p, EpoxHeader)) return p;
            return -1;
        }

        /// <summary>The bytes of the image that hold the records; empty when there are none.</summary>
        internal static void EpoxRecordRange(byte[] image, out int start, out int length)
        {
            start = FindEpoxRecords(image);
            length = start < 0 || image[start + 8] < 1 || image[start + 8] > MaxProfiles ? 0 : EpoxHeaderSize + image[start + 8] * RecordSize;
        }

        internal static byte EpoxFill(byte[] image, int start) { return image[start + 9]; }

        private static bool ReadEpoxRecords(byte[] image, int at, Info info)
        {
            int n = image[at + 8];
            if (image[at + 4] != EpoxVersion || n < 1 || n > MaxProfiles || at + EpoxHeaderSize + n * RecordSize > image.Length - BankReserveTop ||
                W(image, at + 0x0C) != Crc16.Compute(image, at, 0x0C) || W(image, at + 0x0A) != Crc16.Compute(image, at + EpoxHeaderSize, n * RecordSize) ||
                MaskCapacity(image[at + 6]) < n || ShiftOf(image[at + 6]) != image[at + 7] || image[at + 5] > 0xEF) return false;
            info.CmosIndex = image[at + 5];
            info.CmosMask = image[at + 6];
            info.RequiresSelector = true;
            info.RawBase = at + EpoxHeaderSize;
            for (int k = 0; k < n; k++)
            {
                int r = info.RawBase + k * RecordSize;
                if (!Matches(image, r, RecordSig) || image[r + 4] != k + 1 || !Romsip.IsTableAt(image, r + 0x20)) return false;
                info.Profiles.Add(new Profile { OriginalValue = k + 1, Label = Encoding.ASCII.GetString(image, r + 6, Math.Min((int)image[r + 5], LabelMax)), Table = Sub(image, r + 0x20, 0x100) });
            }
            return true;
        }

        /// <summary>The largest empty area for records. On 256 KB images that is the end of the BPL area, see AwardBios.KeepRomsipRecords.</summary>
        private static void FindEpoxRoom(byte[] image, Info info)
        {
            int start, length, best = 0, at = -1, header = info.Small ? 0 : EpoxHeaderSize;
            byte filled = 0;
            if (info.Small)
            {
                start = info.RawBase;
                length = start < 0 ? 0 : info.Profiles.Count * RecordSize;
                if (length > 0) filled = image[start + length];
            }
            else
            {
                EpoxRecordRange(image, out start, out length);
                if (length > 0) filled = EpoxFill(image, start);
            }
            int from = image.Length - 0x10000, top = image.Length - BankReserveTop;
            if (image.Length == 0x40000)
            {
                // The bank of a 256 KB image also holds modules, and the ESCD and DMI area that the BIOS writes. Only the room
                // between the BPL and the raw ROMSIP tables behind it is free.
                top = from + Enumerable.Range(0, 4).Select(k => W(image, image.Length - 0x20 + 4 * k) & 0xFFF0).Min();
                from = top - 0x2000;
                if (from < image.Length - 0x10000 || top > SmallDecomp) return;
            }
            Func<int, byte> value = i => length > 0 && i >= start && i < start + length ? filled : image[i];
            for (int i = from, p; i < top; i = p)
            {
                byte fill = value(i);
                for (p = i + 1; p < top && value(p) == fill; p++) { }
                if ((fill != 0 && fill != 0xFF) || p - i <= best) continue;
                best = p - i;
                at = i;
            }
            int start16 = (at + (info.Small ? 0x2F : 0x4F)) & ~15, end16 = (at + best - 0x10) & ~15;
            if (at < 0 || end16 - start16 < header + RecordSize) return;
            info.RawStart = start16 + header;
            info.RawEnd = end16;
        }

        // ------------------------------------------------------------------ state

        private static Info DetectEpox(byte[] sys, byte[] image, Info info, EpoxSite x)
        {
            info.Epox = x;
            info.Kept = x.Kept;
            info.ReadFn = x.Read.Address;
            info.CheckEntry = x.Entry;
            info.CheckSite = x.Check;
            int count, first = Romsip.FindTableRun(sys, out count), at = FindEpoxRecords(image);
            if (first < 0 || count < 1 || first + count * Romsip.TableSize > 0x10000)
            {
                info.Reason = "the BIOS's own ROMSIP tables were not found";
                info.InvalidHook = at >= 0 || x.Hooked;
                return info;
            }
            info.StockAt = first;
            info.StockCount = count;
            FindEpoxRoom(image, info);
            if (at >= 0 || x.Hooked)
            {
                if (at < 0 || !ReadEpoxRecords(image, at, info))
                {
                    info.InvalidHook = true;
                    info.Reason = "The ROMSIP profile hook and flash records do not match.";
                    return info;
                }
                info.State = HookState.Applied;
            }
            else if (info.Capacity < 1) info.Reason = "no free room in the top flash bank for the profiles";
            else info.State = HookState.Ready;
            return info;
        }

        // ------------------------------------------------------------------ records in and out

        private static List<string> ApplyEpox(byte[] sys, byte[] ext, byte[] image, IList<Profile> profiles, int cmosIndex, int cmosMask, bool requiresSelector)
        {
            if (!requiresSelector) throw new InvalidOperationException("On this board the profiles need a Setup item. Pick a Setup field that has one.");
            if (ext == null) throw new InvalidOperationException("The image has no awardext.rom module.");
            byte[] image0 = (byte[])image.Clone();
            try
            {
                var info = Detect(sys, image);
                if (info.State == HookState.Applied) { RemoveEpox(image); info = Detect(sys, image); }
                if (info.State != HookState.Ready) throw new InvalidOperationException("ROMSIP profiles: " + info.Reason);
                if (profiles.Count > info.Capacity) throw new InvalidOperationException(string.Format("ROMSIP profiles: room for {0} in the top flash bank, {1} given.", info.Capacity, profiles.Count));
                int size = EpoxHeaderSize + profiles.Count * RecordSize;
                // behind a BPL as far back as possible, which leaves the most room for a longer one
                int at = image.Length == 0x40000 ? (info.RawEnd - size) & ~15 : info.RawStart - EpoxHeaderSize;
                byte fill = image[at];
                Array.Clear(image, at, size);
                Buffer.BlockCopy(EpoxHeader, 0, image, at, 4);
                image[at + 4] = EpoxVersion; image[at + 5] = (byte)cmosIndex; image[at + 6] = (byte)cmosMask; image[at + 7] = (byte)ShiftOf(cmosMask);
                image[at + 8] = (byte)profiles.Count; image[at + 9] = fill;
                for (int k = 0; k < profiles.Count; k++)
                {
                    int r = at + EpoxHeaderSize + k * RecordSize;
                    byte[] label = Encoding.ASCII.GetBytes(CleanLabel(profiles[k].Label));
                    Buffer.BlockCopy(RecordSig, 0, image, r, 4);
                    image[r + 4] = (byte)(k + 1);
                    image[r + 5] = (byte)label.Length;
                    Buffer.BlockCopy(label, 0, image, r + 6, label.Length);
                    Buffer.BlockCopy(profiles[k].Table, 0, image, r + 0x20, 0x100);
                }
                WriteU16(image, at + 0x0A, Crc16.Compute(image, at + EpoxHeaderSize, size - EpoxHeaderSize));
                WriteU16(image, at + 0x0C, Crc16.Compute(image, at, 0x0C));
                string error = VerifyEpox(sys, ext, image, null);
                if (error != null) throw new InvalidOperationException("ROMSIP profiles emulator check failed, nothing changed: " + error);
                return new List<string>
                {
                    string.Format("ROMSIP profiles: {0} table(s) at {1:X}h, setup field CMOS {2:X2}h mask {3:X2}h (0 = Auto); kept from the slot: {4}", profiles.Count, at, cmosIndex, cmosMask, info.KeptText),
                    "ROMSIP profiles: emulator check passed (Save & Exit asks for the update, the next start writes the profile, Auto restores the BIOS's choice, no repeat flash). The code goes into awardext.rom when the image is saved."
                };
            }
            catch
            {
                Buffer.BlockCopy(image0, 0, image, 0, image.Length);
                throw;
            }
        }

        private static List<string> RemoveEpox(byte[] image)
        {
            int at, length;
            EpoxRecordRange(image, out at, out length);
            int n = image[at + 8];
            byte fill = EpoxFill(image, at);
            for (int i = 0; i < length; i++) image[at + i] = fill;
            return new List<string> { string.Format("ROMSIP profiles removed ({0} table(s) at {1:X}h cleared)", n, at) };
        }

        // ------------------------------------------------------------------ the hook in the modules

        /// <summary>The settings that change the ROMSIP table, from the early hook of the image; null = none.</summary>
        private static byte[] EpoxOverrides(byte[] image)
        {
            var early = EarlyHook.Detect(image);
            return early.State == EarlyHook.HookState.Applied ? EncodeOverrides(early.Fields) : null;
        }

        /// <summary>Puts the hook into copies of the two modules. The result depends only on the arguments.</summary>
        internal static void AddEpoxHook(ref byte[] sys, ref byte[] ext, byte[] image, out int length, out int settings)
        {
            var info = Detect(sys, image);
            var x = info.Epox;
            if (x == null || info.State != HookState.Applied || x.Hooked) throw new InvalidOperationException("ROMSIP profiles: " + (info.Reason ?? "the hook is already installed"));
            byte[] list = EpoxOverrides(image), shared = new byte[0], packed = { 0 };
            settings = 0;
            if (HasOverrides(list))
            {
                UseOverrides(sys, info, list);
                shared = SharedGate(list) ?? shared;
                packed = Pack(list, shared.Length > 0);
                settings = CountOverrides(list);
            }
            bool common = shared.Length > 0;
            byte[] code = (byte[])(x.Read.Banked ? common ? RomsipEpoxCode.BankedShared : RomsipEpoxCode.Banked : common ? RomsipEpoxCode.PlainShared : RomsipEpoxCode.Plain).Clone();
            int[] relocations = x.Read.Banked ? common ? RomsipEpoxCode.BankedSharedRelocations : RomsipEpoxCode.BankedRelocations
                : common ? RomsipEpoxCode.PlainSharedRelocations : RomsipEpoxCode.PlainRelocations;
            int start = (ext.Length + 15) & ~15, org = start + EpoxCodeHeader, n = info.Profiles.Count;
            int entries = org + code.Length + shared.Length, skip = entries + packed.Length, pointers = skip + 8, end = pointers + 4 * n;
            if (end > EpoxSegmentTop) throw new InvalidOperationException("ROMSIP profiles: awardext.rom has no room left for the hook code.");
            foreach (int r in relocations) WriteU16(code, r, (ushort)(W(code, r) + org));
            WriteU16(code, 0, (ushort)x.Strap);
            WriteU16(code, 2, (ushort)x.Read.Address);
            code[6] = (byte)info.CmosIndex; code[7] = (byte)info.CmosMask; code[8] = (byte)ShiftOf(info.CmosMask); code[9] = (byte)n;
            WriteU16(code, 10, (ushort)pointers);
            WriteU16(code, 12, (ushort)skip);
            WriteU16(code, 14, (ushort)info.StockAt);
            WriteU16(code, 16, (ushort)info.StockCount);
            WriteU16(code, 18, (ushort)entries);
            int body = W(code, 20), check = W(code, 22);

            var made = new byte[end];
            Buffer.BlockCopy(ext, 0, made, 0, ext.Length);
            Buffer.BlockCopy(code, 0, made, org, code.Length);
            Buffer.BlockCopy(shared, 0, made, org + code.Length, shared.Length);
            Buffer.BlockCopy(packed, 0, made, entries, packed.Length);
            foreach (int k in x.Kept) made[skip + k / 32] |= (byte)(1 << (k / 4 & 7));
            int bank = image.Length - 0x10000;
            for (int k = 0; k < n; k++)
                Buffer.BlockCopy(BitConverter.GetBytes(x.Read.Source(info.RawBase + k * RecordSize + 0x20 - bank)), 0, made, pointers + 4 * k, 4);
            Buffer.BlockCopy(EpoxCode, 0, made, start, 4);
            WriteU16(made, start + 4, (ushort)ext.Length);
            WriteU16(made, start + 6, (ushort)(end - start));
            WriteU16(made, start + 8, Crc16.Compute(made, org, end - org));
            length = end - start;

            var patched = (byte[])sys.Clone();
            // the flags of the last comparison reach the hook: not equal = the BIOS's own request
            Put(patched, x.Check, 0x90, 0x90, 0x90, 0x90, 0x9A, check, check >> 8, 0x00, 0x10);
            Put(patched, x.Copy + 1, 0x9A, body, body >> 8, 0x00, 0x10, 0x90);
            sys = patched;
            ext = made;
        }

        private static void Put(byte[] d, int at, params int[] bytes) { foreach (int b in bytes) d[at++] = (byte)b; }

        /// <summary>Takes the hook out of the two modules. False: there is none, or it is damaged and stays (Detect then reports it).</summary>
        internal static bool TakeEpoxHook(ref byte[] sys, ref byte[] ext, byte[] image)
        {
            string reason;
            var x = FindEpox(sys, out reason);
            if (x == null || !x.Hooked || ext == null || Detect(sys, image).State != HookState.Applied) return false;
            int check = W(sys, x.Check + 5), body = W(sys, x.Copy + 2), start = -1;
            for (int p = body & ~15; p >= 0 && p > body - 0x100; p -= 16)
                if (Matches(ext, p, EpoxCode)) { start = p; break; }
            if (start < 0) return false;
            int before = W(ext, start + 4), length = W(ext, start + 6);
            if (before > start || start - before > 15 || start + length != ext.Length || check <= start || check >= ext.Length || length <= EpoxCodeHeader ||
                W(ext, start + 8) != Crc16.Compute(ext, start + EpoxCodeHeader, length - EpoxCodeHeader)) return false;
            var stock = (byte[])sys.Clone();
            int jump = x.Exit - (x.Check + 4);
            Put(stock, x.Check, 0x0F, 0x84, jump, jump >> 8, 0x80, 0x8E, 0xC8, 0x00, 0x01);
            Put(stock, x.Copy + 1, 0x66, 0xB9, 0x00, 0x01, 0x00, 0x00);
            sys = stock;
            ext = Sub(ext, 0, before);
            return true;
        }

        // ------------------------------------------------------------------ emulator check

        private static string lastEpoxCheck;

        /// <summary>
        /// Random changes of the profile, the table settings and the BIOS's own two items, cleared CMOS and unchanged saves, on both
        /// slots and both chipset revisions. Every Save &amp; Exit and update runs with the hook and in the BIOS without it, and the
        /// flash must be what the BIOS writes, with the chosen table in the slot. sys and ext are the modules without the hook.
        /// </summary>
        private static string VerifyEpox(byte[] sys, byte[] ext, byte[] image, List<string> log)
        {
            var info = Detect(sys, image);
            if (info.State != HookState.Applied) return info.Reason ?? "no profiles installed";
            byte[] list = EpoxOverrides(image);
            if (HasOverrides(list)) UseOverrides(sys, info, list);
            byte[] hookedSys = sys, hookedExt = ext;
            int length, settings;
            AddEpoxHook(ref hookedSys, ref hookedExt, image, out length, out settings);

            string key;
            using (var hash = System.Security.Cryptography.SHA256.Create())
                key = Convert.ToBase64String(hash.ComputeHash(hookedSys.Concat(hookedExt).Concat(image.Skip(image.Length - 0x10000)).ToArray()));
            if (key == lastEpoxCheck && log == null) return null;

            var x = info.Epox;
            var items = AwardSetup.Parse(sys, null).Items;
            SetupItem pair = items.FirstOrDefault(i => i.Offset == x.Pair), fsb = items.FirstOrDefault(i => i.Offset == x.Fsb);
            if (pair == null || fsb == null || !pair.UsesCmos || !fsb.UsesCmos) return "the CPU Interface or FSB item of the check was not found";
            var used = OverrideBits(info);
            used[info.CmosIndex] &= (byte)~info.CmosMask;
            foreach (var item in new[] { pair, fsb })
                foreach (var b in item.CmosBytes()) used[b.Key] &= (byte)~b.Value;
            used[0xC6] = used[0xC7] = used[0xC8] = 0;
            int n = info.Profiles.Count, highest = info.CmosMask >> ShiftOf(info.CmosMask), cases = 0, bank = image.Length - 0x10000;
            var stockTables = Enumerable.Range(0, info.StockCount).Select(t => Sub(sys, info.StockAt + t * Romsip.TableSize, Romsip.TableSize)).ToList();
            var random = new Random(462);
            foreach (int revision in new[] { 0xA2, 0xC1 })
                foreach (bool strap in new[] { false, true })
                {
                    var stock = new EpoxMachine(sys, ext, info) { Strap = strap, Revision = revision };
                    var board = new EpoxMachine(hookedSys, hookedExt, info) { Strap = strap, Revision = revision };
                    byte[] flash = (byte[])image.Clone(), staged = new byte[256], saved = new byte[256];
                    int last = 0;
                    for (int step = 0; step < 16; step++)
                    {
                        // step 5 and 11: CMOS was cleared. Steps 3, 8 and 13: saved without a change.
                        bool cleared = step % 6 == 5, same = step % 5 == 3 && !cleared;
                        if (cleared) { Array.Clear(staged, 0, 256); Array.Clear(saved, 0, 256); }
                        else if (!same)
                        {
                            for (int i = 0; i < 256; i++) if (used[i] != 0 && random.Next(3) != 0) staged[i] = (byte)(random.Next(256) & used[i]);
                            last = step <= n ? step : random.Next(highest + 1);
                            PutBits(staged, info.CmosIndex, info.CmosMask, last);
                            if (step % 4 == 0)
                            {
                                PutBits(staged, fsb.CmosIndex, fsb.CmosMask, random.Next(fsb.Min, Math.Min(fsb.Max, fsb.Min + 0x80) + 1));
                                PutBits(staged, pair.CmosIndex, pair.CmosMask, random.Next(2));
                            }
                        }
                        if (cleared) last = 0;
                        int profile = last >= 1 && last <= n ? last : 0;
                        // the clocks of the saved FSB, which the BIOS keeps in C6h and C7h
                        int cell = x.RowAt + (ReadBits(staged, fsb.CmosIndex, fsb.CmosMask) << x.RowShift);
                        staged[0xC6] = saved[0xC6] = sys[cell];
                        staged[0xC7] = saved[0xC7] = sys[cell + x.RowSecond];
                        string where = string.Format("revision {0:X2}h, strap {1}, step {2}, profile value {3}", revision, strap ? 1 : 0, step, last);
                        bool asks, stockAsks, again;
                        string error = stock.Save(staged, saved, flash, out stockAsks);
                        if (error != null) return where + ": " + error;
                        error = board.Save(staged, saved, flash, out asks);
                        if (error != null) return where + ": " + error;
                        byte[] own = (byte[])flash.Clone();
                        error = stock.Update(staged, own);
                        if (error != null) return where + ": " + error;
                        int slot = stock.Slot;
                        byte[] before = Sub(flash, bank + slot, 0x100), auto = Sub(own, bank + slot, 0x100);
                        // the update itself writes the clocks into two of the kept dwords, so those come from the BIOS's own result
                        Func<byte[], byte[], byte[]> finished = (t, kept) => Merge(info.Overrides == null ? t : Patch(t, info.Overrides, i => staged[i]), kept, info.Kept);
                        byte[] chosen = profile > 0 ? info.Profiles[profile - 1].Table : auto, expected = finished(chosen, auto);
                        // on Auto the hook leaves any of the BIOS's own tables in the slot, as long as it carries these settings
                        bool settled = finished(chosen, before).SequenceEqual(before) || (profile == 0 && stockTables.Any(t => finished(t, before).SequenceEqual(before)));
                        if (stockAsks && !asks) return where + ": Save & Exit lost the BIOS's own request";
                        if (!settled && !asks) return where + ": Save & Exit did not ask for the update";
                        if (asks && settled && !stockAsks && staged.SequenceEqual(saved)) return where + ": Save & Exit asked for an update that was not needed";
                        Buffer.BlockCopy(staged, 0, saved, 0, 256);
                        cases++;
                        if (!asks) continue;
                        byte[] next = (byte[])flash.Clone();
                        error = board.Update(staged, next);
                        if (error != null) return where + ": " + error;
                        if (board.Slot != slot || !Sub(next, bank + slot, 0x100).SequenceEqual(expected)) return where + ": the update wrote a different table than expected";
                        bool sums = image.Length == 0x40000;
                        for (int i = 0; i < next.Length; i++)
                            if (next[i] != flash[i] && (i < bank + slot || i >= bank + slot + 0x100) && !(sums && (i == SmallSum || i == SmallSum + 1)))
                                return where + string.Format(": the update changed a byte outside the slot at {0:X}h", i);
                        if (sums && (SumError(next, 0, SmallSum) != SumError(flash, 0, SmallSum) || SumError(next, SmallDecomp, SmallSum + 1) != SumError(flash, SmallDecomp, SmallSum + 1)))
                            return where + ": the update left a wrong checksum";
                        flash = next;
                        error = board.Save(staged, saved, flash, out again);
                        if (error != null) return where + ": " + error;
                        if (again) return where + ": a second Save & Exit asks again (repeat flash)";
                    }
                }
            lastEpoxCheck = key;
            if (log != null) log.Add(cases + " cases passed");
            return null;
        }

        private static byte SumError(byte[] d, int from, int at)
        {
            int sum = 0;
            for (int i = from; i < at; i++) sum += d[i];
            return (byte)(sum - d[at]);
        }

        private static void PutBits(byte[] cmos, int index, int mask, int value)
        {
            int v = (cmos[index] | cmos[index + 1] << 8) & ~mask | (value << ShiftOf(mask) & mask);
            cmos[index] = (byte)v;
            if (mask > 0xFF) cmos[index + 1] = (byte)(v >> 8);
        }

        private static int ReadBits(byte[] cmos, int index, int mask) { return ((cmos[index] | cmos[index + 1] << 8) & mask) >> ShiftOf(mask); }

        /// <summary>One EPoX board: runs the BIOS's routine for the check and for the update, only the flash chip is made up.</summary>
        private sealed class EpoxMachine
        {
            private const ushort Bp = 0x1000, Return = 0xFFF0;
            private readonly byte[] sys, ext;
            private readonly EpoxSite x;
            public bool Strap;
            public int Revision;
            /// <summary>The slot the last update worked on, an offset in the top bank.</summary>
            public int Slot { get; private set; }

            public EpoxMachine(byte[] sys, byte[] ext, Info info) { this.sys = sys; this.ext = ext; x = info.Epox; }

            public string Save(byte[] staged, byte[] saved, byte[] flash, out bool asks)
            {
                byte[] mem;
                string error = Run(staged, saved, (byte[])flash.Clone(), 8, out mem);
                asks = error == null && (mem[Bp + 0xC8] & 1) != 0;
                return error == null ? null : "Save & Exit check: " + error;
            }

            /// <summary>The update of the next start, in place on flash.</summary>
            public string Update(byte[] staged, byte[] flash)
            {
                byte[] mem;
                string error = Run(staged, staged, flash, 0, out mem);
                if (error != null) return "update: " + error;
                Slot = W(mem, 0xE0000 + x.Slot) & 0xFFF0;
                return Slot <= 0xFF00 ? null : "the update has no slot";
            }

            private string Run(byte[] staged, byte[] saved, byte[] flash, byte request, out byte[] mem)
            {
                var low = new byte[128];
                var high = new byte[256];
                Buffer.BlockCopy(saved, 0, low, 0, 128);
                Buffer.BlockCopy(saved, 128, high, 128, 128);
                Buffer.BlockCopy(saved, 128, high, 0, 128);            // port 72h takes the index with and without bit 7
                var cpu = new X86Cpu(0x110000) { Bus = new Bus(low, high) { Strap = Strap, Revision = Revision }, Flash = flash, SegmentLimitSwitch = true, DescriptorBases = true };
                cpu.Load(0xE000, 0, sys);
                cpu.Load(0x1000, 0, ext);
                // the update first writes a message through the graphics card's INT 10h: every interrupt returns at once
                cpu.Mem[0x600] = 0xCF;
                for (int i = 0; i < 256; i++) WriteU16(cpu.Mem, 4 * i, 0x600);
                Buffer.BlockCopy(staged, 0, cpu.Mem, Bp, 256);
                cpu.Mem[Bp + 0xC8] = request;
                cpu.R[5] = Bp;
                cpu.R[4] = 0x0F00;
                cpu.S[X86Cpu.CS] = 0xE000;
                cpu.S[X86Cpu.DS] = cpu.S[X86Cpu.ES] = cpu.S[X86Cpu.SS] = 0;
                cpu.Push(Return, 16);
                cpu.Ip = (uint)x.Entry;
                cpu.ExitSegment = 0xE000;
                cpu.ExitOffset = Return;
                cpu.InstructionLimit = 5000000;
                bool written = false;
                mem = cpu.Mem;
                try
                {
                    while (!cpu.Exited && !cpu.Halted && cpu.Count < cpu.InstructionLimit)
                    {
                        if (cpu.S[X86Cpu.CS] == 0xF000 && cpu.Ip == (uint)x.Read.Address) ReadFlash(cpu);
                        else if (cpu.S[X86Cpu.CS] == 0xF000 && cpu.Ip == (uint)x.Write)
                        {
                            if (request != 0) return "it wrote the flash";
                            string error = WriteFlash(cpu, flash);
                            if (error != null) return error;
                            written = true;
                        }
                        else cpu.Step();
                    }
                }
                catch (Exception ex) { return "emulation stopped: " + ex.Message; }
                if (!cpu.Exited) return "the routine does not come to an end";
                if (request == 0 && !written) return "the flash was not written";
                if (cpu.R[4] != 0x0F00 || cpu.R[5] != Bp) return "the routine lost its stack";
                for (int i = 0; i < ext.Length; i++) if (cpu.Mem[0x10000 + i] != ext[i]) return string.Format("awardext changed at {0:X4}h", i);
                return null;
            }

            private void ReadFlash(X86Cpu cpu)
            {
                uint source = cpu.R[6];
                if ((source & 0xFFFF0000) == 0) throw new EmuFault("flash read without the upper ESI bits");
                source &= 0xFFFF;
                source = x.Read.Banked ? 0xFFF80000u + ((source & 15) << 16) + (source & 0xFFF0) : 0xFFFF0000u + source;
                uint target = (cpu.R[7] & 0xFFFF) + ((uint)cpu.S[X86Cpu.ES] << 4), count = (cpu.R[1] & 0xFFFF) * 4;
                // the BIOS asks for 64 KB with FFFFh dwords; what comes after the end of the address space is not used
                for (uint i = 0; i < count && source + i >= source; i++) cpu.Wr8(target + i, cpu.Rd8(source + i));
                cpu.Flags &= ~1u;
                cpu.Ip = cpu.Pop(16);
            }

            private string WriteFlash(X86Cpu cpu, byte[] flash)
            {
                uint count = cpu.R[1], to = cpu.R[7] & 0xFFFF, from = ((uint)cpu.S[X86Cpu.DS] << 4) + (cpu.R[6] & 0xFFFF);
                if (x.Read.Banked)
                {
                    if ((to & 15) != 7) return "a write to another flash bank";
                    to &= 0xFFF0;
                }
                if (count + to > 0x10000) return "a write past the end of the flash";
                for (uint i = 0; i < count; i++) flash[flash.Length - 0x10000 + to + i] = cpu.Rd8(from + i);
                cpu.Flags &= ~1u;
                cpu.Ip = cpu.Pop(16);
                return null;
            }
        }
    }
}
