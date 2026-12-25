using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Wider chipset voltage ranges (CMOS 55h bits 5-3, 4 steps -> 8).
    /// NF7-S v2.0 (port of NF7DVDD3): the item's max goes 3 -> 7, its option list gets 8 labels, and the awardext routine
    /// that turns the CMOS value into SMBus device 4Eh register 0Ah bits 5-3 is rewritten in place with an 8-entry table
    /// (same entry points, same module sum).
    /// AN7 (uGuru): NB Core Voltage is sent to the uGuru as a step number (command 2Ch on ports E0h/E4h) through an
    /// identity table 00 01 02 03; the lookup is replaced by 'mov dl, al' so steps 4-7 reach the uGuru too (5 bytes in
    /// place, module sum kept). What the uGuru firmware does with steps 4-7 is decided by that firmware.
    /// </summary>
    public static class VoltageExtensions
    {
        private const int F = 0x10000;

        private const int ExtAt = 0x351F;

        public static readonly string[] DefaultChipsetLabels = { "1.4v", "1.5v", "1.6v", "1.7v", "1.84", "1.90", "2.00", "2.15" };

        /// <summary>AN7 NB Core Voltage: stock 1.60-1.75v in 50 mV steps, continued.</summary>
        public static readonly string[] DefaultAn7Labels = { "1.60v", "1.65v", "1.70v", "1.75v", "1.80v", "1.85v", "1.90v", "1.95v" };

        // AN7 awardext NB routine: lea si,[table]; mov al,[bp+55h]; mov ah,38h; call get; xor ah,ah | add si,ax; mov dl,cs:[si] | mov dh,2Ch
        private static readonly byte[] An7Old = { 0x03, 0xF0, 0x2E, 0x8A, 0x14 };
        // mov dl,al; cmp ah,0E9h (flags only, keeps the module sum)
        private static readonly byte[] An7New = { 0x8A, 0xD0, 0x80, 0xFC, 0xE9 };

        public enum Board { None, Nf7, An7 }

        // awardext.rom: chipset (and AGP) voltage routines, stock NF7 v2.0 d2x / X1
        private static readonly byte[] OldExt = Hex(
            "8D3658348A4655B438E8094332E403F02E8A248A86160324C70AC488861603C3" +
            "8D365E348A4655B4C0E8E94232E403F02E8A248A861603243F0AC488861603C3");

        private static readonly byte[] NewExt = Hex(
            "8A4655C0E8032407" + "98BE503501C62E8A" + "2480A61603C708A6" + "1603C39090909090" +
            "8A4655F6D024C080" + "A616033F08861603" + "C338302818201008" + "00909090909090" + "9F");

        public enum State { Unsupported, Stock, Extended }

        public sealed class Info
        {
            public State State { get; set; }
            public Board Board { get; set; }
            public string ItemName { get; set; } = "Chipset Voltage";
            public string[] Defaults { get { return Board == Board.An7 ? DefaultAn7Labels : DefaultChipsetLabels; } }
            public string Reason { get; set; }
            public int Record { get; set; } = -1;
            public int ExtOffset { get; set; } = -1;
            public List<string> Labels { get; } = new List<string>();
            public override string ToString()
            {
                switch (State)
                {
                    case State.Stock: return ItemName + ": stock 4 steps (" + string.Join(", ", Labels) + "); can be extended to 8 steps" +
                                              (Board == Board.An7 ? " (steps 4-7 go to the uGuru)." : " up to 2.15 V.");
                    case State.Extended: return ItemName + ": extended, 8 steps (" + string.Join(", ", Labels) + ").";
                    default: return "Chipset voltage extension: " + Reason;
                }
            }
        }

        /// <summary>Whether the chipset voltage extension fits this image (item and routine match the stock code), or is already in.</summary>
        public static Info DetectChipset(byte[] sys, byte[] lang, byte[] ext)
        {
            var info = new Info { State = State.Unsupported };
            if (sys == null || lang == null || ext == null) { info.Reason = "needs the system BIOS, _EN_CODE.BIN and awardext.rom."; return info; }
            SetupItem item;
            try
            {
                item = AwardSetup.Parse(sys, lang).Items.FirstOrDefault(i => i.CmosIndex == 0x55 && i.CmosMask == 0x38 && i.OptionWord != 0 &&
                                                                             (i.Max == 3 || i.Max == 7) && i.Min == 0);
            }
            catch (FormatException ex) { info.Reason = ex.Message; return info; }
            if (item == null) { info.Reason = "no supported chipset voltage item on CMOS 55h bits 5-3."; return info; }
            info.Record = item.Offset;
            var text = TweaksMenu.ReadItemText(sys, lang, item.Offset);
            info.ItemName = text.Name;
            info.Labels.AddRange(text.Options);
            int an7 = FindAn7(ext);
            if (an7 >= 0)
            {
                info.Board = Board.An7;
                info.ExtOffset = an7;
                bool patched = Match(ext, an7 + 14, An7New);
                if (item.Max == 3 && !patched) { info.State = State.Stock; return info; }
                if (item.Max == 7 && patched && info.Labels.Count == 8) { info.State = State.Extended; return info; }
                info.Reason = "the NB voltage item and the awardext.rom routine don't match (a different mod?).";
                return info;
            }
            info.Board = Board.Nf7;
            // the new routine addresses its table absolutely (mov si, 3550h), so the block must sit at 351Fh
            int o = Find(ext, OldExt), n = Find(ext, NewExt);
            if (o != ExtAt) o = -1;
            if (n != ExtAt) n = -1;
            if (item.Max == 3 && o >= 0) { info.State = State.Stock; info.ExtOffset = o; return info; }
            if (item.Max == 7 && n >= 0 && info.Labels.Count == 8) { info.State = State.Extended; info.ExtOffset = n; return info; }
            info.Board = Board.None;
            info.Reason = item.Max == 3
                ? "the chipset voltage routine in awardext.rom does not match a supported layout."
                : "the item has 8 steps but awardext.rom does not hold the matching routine (a different mod?).";
            return info;
        }

        /// <summary>
        /// Extends Chipset Voltage to 8 steps with the given labels (null = defaults). The item's option
        /// entry is repointed to the new text (other users of that entry see the new list too, as in
        /// NF7DVDD3). The fail-safe and optimized defaults stay.
        /// </summary>
        public static List<string> ExtendChipset(byte[] sys, ref byte[] lang, byte[] ext, IList<string> labels = null)
        {
            var info = DetectChipset(sys, lang, ext);
            if (info.State == State.Extended) return SetChipsetLabels(sys, ref lang, ext, labels);
            if (info.State != State.Stock) throw new InvalidOperationException(info.ToString());
            if (Sum(OldExt) != Sum(NewExt) || Sum(An7Old) != Sum(An7New)) throw new InvalidOperationException("Internal: routine sums differ.");
            labels = CheckLabels(labels ?? info.Defaults);
            var log = new List<string>();
            int p = F + info.Record;
            WriteLabels(sys, ref lang, info.Record, labels);
            PutW(sys, p + 0x0F, 7);
            if (info.Board == Board.An7)
            {
                Array.Copy(An7New, 0, ext, info.ExtOffset + 14, An7New.Length);
                log.Add(string.Format("awardext.rom {0:X4}: the NB step goes to the uGuru as is (was looked up in an identity table of 4; module sum unchanged)", info.ExtOffset + 14));
            }
            else
            {
                Array.Copy(NewExt, 0, ext, info.ExtOffset, NewExt.Length);
                log.Add(string.Format("awardext.rom {0:X4}-{1:X4}: chipset voltage routine with an 8-entry table (entry points and module sum unchanged)", info.ExtOffset, info.ExtOffset + NewExt.Length - 1));
            }
            log.Insert(0, string.Format("{0} (F000:{1:X4}) now has 8 steps: {2}", info.ItemName, info.Record, string.Join(", ", labels)));
            return log;
        }

        /// <summary>Changes the 8 labels of an extended Chipset Voltage item.</summary>
        public static List<string> SetChipsetLabels(byte[] sys, ref byte[] lang, byte[] ext, IList<string> labels)
        {
            var info = DetectChipset(sys, lang, ext);
            if (info.State != State.Extended) throw new InvalidOperationException(info.ItemName + " is not extended.");
            labels = CheckLabels(labels ?? info.Defaults);
            if (labels.SequenceEqual(info.Labels)) return new List<string>();
            WriteLabels(sys, ref lang, info.Record, labels);
            return new List<string> { info.ItemName + " labels: " + string.Join(", ", labels) };
        }

        /// <summary>Back to 4 steps: the stock routine, max 3, and the first four labels. A value of 4-7 saved in CMOS reads as 1.7v... after this, so load defaults once.</summary>
        public static List<string> RestoreChipset(byte[] sys, ref byte[] lang, byte[] ext)
        {
            var info = DetectChipset(sys, lang, ext);
            if (info.State != State.Extended) throw new InvalidOperationException(info.ItemName + " is not extended.");
            RestoreSteps(sys, ref lang, info.Record, info.Labels);
            if (info.Board == Board.An7) Array.Copy(An7Old, 0, ext, info.ExtOffset + 14, An7Old.Length);
            else Array.Copy(OldExt, 0, ext, info.ExtOffset, OldExt.Length);
            return new List<string> { info.ItemName + " back to the stock 4 steps and routine" };
        }


        #region ASUS CPU Vcore range (A7N8X series)

        /// <summary>
        /// ASUS A7N8X series: CPU Vcore (CMOS 59h bits 5-1) is a 5-bit index into the AMD VID table, 1.850v (0) to 1.100v (30),
        /// written to the voltage controller on SMBus 5Ah register 89h. On setup entry awardext reads the CPU's own VID from
        /// register 88h and hides the options below it and those more than 10 steps (250 mV) above it, so the list depends
        /// on the CPU. The patch jumps over that hiding (2 bytes, a third byte of the skipped code keeps the module sum).
        /// 1.850v is the top of the regulator's VID table, so the range can't go higher from the BIOS.
        /// </summary>
        public sealed class AsusVcoreInfo
        {
            public State State { get; set; }
            public string Reason { get; set; }
            public int ExtOffset { get; set; } = -1;
            public int Record { get; set; } = -1;
            public override string ToString()
            {
                switch (State)
                {
                    case State.Stock: return "CPU Vcore: the list is limited to the CPU's VID up to +250 mV; the patch shows all 31 steps (1.100v-1.850v) for any CPU.";
                    case State.Extended: return "CPU Vcore: full range (1.100v-1.850v) for any CPU.";
                    default: return "ASUS CPU Vcore range: " + Reason;
                }
            }
        }

        // push ax; inc al; mov bl,al; mov ax,[rec+0Fh]; mov bh,al; mov dh,1; mov si,rec
        private static readonly byte[] AsusVcoreOld = { 0x50, 0xFE, 0xC0, 0x8A, 0xD8, 0xA1 };

        public static AsusVcoreInfo DetectAsusVcore(byte[] ext)
        {
            var info = new AsusVcoreInfo { State = State.Unsupported, Reason = "no ASUS VID-limited CPU Vcore code in awardext.rom (ASUS A7N8X series only)." };
            if (ext == null) return info;
            for (int i = 0; i + 0x40 <= ext.Length; i++)
            {
                bool stock = Match(ext, i, AsusVcoreOld);
                bool patched = ext[i] == 0xEB && ext[i + 1] == 0x37 && Match(ext, i + 3, new byte[] { 0x8A, 0xD8, 0xA1 });
                if (!stock && !patched) continue;
                int rec = W(ext, i + 13);
                if (ext[i + 8] != 0x8A || ext[i + 9] != 0xF8 || ext[i + 10] != 0xB6 || ext[i + 11] != 0x01 || ext[i + 12] != 0xBE) continue;
                if (W(ext, i + 6) != rec + 0x0F) continue;
                // pop ax; cmp al,0Ah; jna +19h; sub al,0Bh; mov bx,[rec+0Dh]
                if (!Match(ext, i + 0x1B, new byte[] { 0x58, 0x3C, 0x0A, 0x76, 0x19, 0x2C, 0x0B, 0x8B, 0x1E }) || W(ext, i + 0x24) != rec + 0x0D) continue;
                info.ExtOffset = i;
                info.Record = rec;
                info.State = stock ? State.Stock : State.Extended;
                info.Reason = null;
                return info;
            }
            return info;
        }

        public static List<string> PatchAsusVcore(byte[] ext)
        {
            var info = DetectAsusVcore(ext);
            if (info.State != State.Stock) throw new InvalidOperationException(info.ToString());
            int i = info.ExtOffset;
            int before = ext[i] + ext[i + 1] + ext[i + 2];
            ext[i] = 0xEB; ext[i + 1] = 0x37;                                  // jmp short over the hiding (to the code after the second call)
            ext[i + 2] = (byte)(before - ext[i] - ext[i + 1]);                // skipped byte: module sum unchanged
            return new List<string> { string.Format("awardext.rom {0:X4}: CPU Vcore (F000:{1:X4}) no longer hides options by the CPU's VID; all 31 steps 1.100v-1.850v are shown (module sum unchanged)", i, info.Record) };
        }

        public static List<string> RestoreAsusVcore(byte[] ext)
        {
            var info = DetectAsusVcore(ext);
            if (info.State != State.Extended) throw new InvalidOperationException("The CPU Vcore patch is not applied.");
            Array.Copy(AsusVcoreOld, 0, ext, info.ExtOffset, 3);
            return new List<string> { "CPU Vcore: the stock VID-based limit is back" };
        }

        #endregion

        #region DDR voltage (NF7)

        /// <summary>
        /// NF7 DDR SDRAM Voltage: CMOS 55h bits 2-0, 4 steps. awardext turns the step into bits 2-0 of the voltage
        /// register byte ([bp+316h] on v27, sent to register 8Dh) through the table 03 01 07 02 (2.4-2.7v). Codes 0, 4, 5
        /// and 6 are never used by the stock BIOS. Read as a 3-bit weighted divider the four known points give
        /// code 0 = 2.8v, 6 = 2.9v, 4 = 3.0v (5 = 2.7v again): the extension adds those three steps. These voltages are
        /// predicted from the bit pattern, not known from the board.
        /// </summary>
        public static readonly string[] DefaultDdrLabels = { "2.4v", "2.5v", "2.6v", "2.7v", "2.8v", "2.9v", "3.0v" };

        /// <summary>Register codes per step (index 7 is never selected: the lowest code, to be safe).</summary>
        private static readonly byte[] DdrCodes = { 0x03, 0x01, 0x07, 0x02, 0x00, 0x06, 0x04, 0x03 };
        private static readonly byte[] DdrStockCodes = { 0x03, 0x01, 0x07, 0x02 };
        private const int DdrRoutineSize = 32;

        public sealed class DdrInfo
        {
            public State State { get; set; }
            public string ItemName { get; set; } = "DDR SDRAM Voltage";
            public string Reason { get; set; }
            public int Record { get; set; } = -1;
            public int ExtOffset { get; set; } = -1;
            /// <summary>Stock: the old table and the bit-get routine (needed to restore).</summary>
            public int OldTable { get; set; } = -1;
            public int GetRoutine { get; set; } = -1;
            public int RegByte { get; set; }
            public List<string> Labels { get; } = new List<string>();
            public override string ToString()
            {
                switch (State)
                {
                    case State.Stock: return ItemName + ": stock 4 steps (" + string.Join(", ", Labels) + "); can be extended to 7 steps.";
                    case State.Extended: return ItemName + ": extended, 7 steps (" + string.Join(", ", Labels) + ").";
                    default: return "DDR voltage extension: " + Reason;
                }
            }
        }

        public static DdrInfo DetectDdr(byte[] sys, byte[] lang, byte[] ext)
        {
            var info = new DdrInfo { State = State.Unsupported };
            if (sys == null || lang == null || ext == null) { info.Reason = "needs the system BIOS, _EN_CODE.BIN and awardext.rom."; return info; }
            SetupItem item;
            try
            {
                item = AwardSetup.Parse(sys, lang).Items.FirstOrDefault(i => i.CmosIndex == 0x55 && i.CmosMask == 0x07 && i.OptionWord != 0 &&
                                                                             (i.Max == 3 || i.Max == 6) && i.Min == 0 && (i.Flags & 0x0004) == 0);
            }
            catch (FormatException ex) { info.Reason = ex.Message; return info; }
            if (item == null) { info.Reason = "no supported four-step DDR voltage item on CMOS 55h bits 2-0."; return info; }
            info.Record = item.Offset;
            var text = TweaksMenu.ReadItemText(sys, lang, item.Offset);
            info.ItemName = text.Name;
            info.Labels.AddRange(text.Options);
            if ((item.OptionWord >> 8) > W(lang, 0x10)) { info.Reason = "the item's options are not a string entry in _EN_CODE.BIN (older BIOS layout)."; return info; }

            int r = FindDdrStock(ext);
            if (r >= 0 && item.Max == 3)
            {
                info.State = State.Stock;
                info.ExtOffset = r;
                info.OldTable = W(ext, r + 2);
                info.GetRoutine = (r + 12 + W(ext, r + 10)) & 0xFFFF;
                info.RegByte = W(ext, r + 21);
                return info;
            }
            r = FindDdrNew(ext);
            if (r >= 0 && item.Max == 6 && info.Labels.Count == 7)
            {
                info.State = State.Extended;
                info.ExtOffset = r;
                info.RegByte = W(ext, r + 16);
                return info;
            }
            info.Reason = item.Max == 3
                ? "the DDR voltage routine in awardext.rom does not match a supported layout."
                : "the item has 7 steps but awardext.rom does not hold the matching routine (a different mod?).";
            return info;
        }

        // lea si,[t]; mov al,[bp+55h]; mov ah,07; call get; xor ah,ah; add si,ax; mov ah,cs:[si]; mov al,[bp+r]; and al,F8h; or al,ah; mov [bp+r],al; ret
        private static int FindDdrStock(byte[] ext)
        {
            for (int i = 0; i + DdrRoutineSize <= ext.Length; i++)
            {
                if (ext[i] != 0x8D || ext[i + 1] != 0x36 || !Match(ext, i + 4, new byte[] { 0x8A, 0x46, 0x55, 0xB4, 0x07, 0xE8 })) continue;
                if (!Match(ext, i + 12, new byte[] { 0x32, 0xE4, 0x03, 0xF0, 0x2E, 0x8A, 0x24, 0x8A, 0x86 })) continue;
                if (!Match(ext, i + 23, new byte[] { 0x24, 0xF8, 0x0A, 0xC4, 0x88, 0x86 }) || W(ext, i + 29) != W(ext, i + 21) || ext[i + 31] != 0xC3) continue;
                int t = W(ext, i + 2);
                if (t + 4 > ext.Length || !Match(ext, t, DdrStockCodes)) continue;
                return i;
            }
            return -1;
        }

        private static byte[] DdrNewRoutine(int at, int regByte)
        {
            int table = at + 24;
            var b = new List<byte>
            {
                0x8A, 0x46, 0x55,                                   // mov al,[bp+55h]
                0x24, 0x07,                                         // and al,7
                0x98,                                               // cbw
                0xBE, (byte)table, (byte)(table >> 8),              // mov si,table
                0x03, 0xF0,                                         // add si,ax
                0x2E, 0x8A, 0x24,                                   // mov ah,cs:[si]
                0x80, 0xA6, (byte)regByte, (byte)(regByte >> 8), 0xF8, // and byte [bp+r],0F8h
                0x08, 0xA6, (byte)regByte, (byte)(regByte >> 8),    // or [bp+r],ah
                0xC3,                                               // ret
            };
            b.AddRange(DdrCodes);
            return b.ToArray();
        }

        private static int FindDdrNew(byte[] ext)
        {
            for (int i = 0; i + DdrRoutineSize <= ext.Length; i++)
            {
                if (!Match(ext, i, new byte[] { 0x8A, 0x46, 0x55, 0x24, 0x07, 0x98, 0xBE })) continue;
                int reg = W(ext, i + 16);
                if (Match(ext, i, DdrNewRoutine(i, reg))) return i;
            }
            return -1;
        }

        /// <summary>DDR voltage to 7 steps (labels null = defaults). The routine is rewritten in its own 32 bytes; the old table stays.</summary>
        public static List<string> ExtendDdr(byte[] sys, ref byte[] lang, byte[] ext, IList<string> labels = null)
        {
            var info = DetectDdr(sys, lang, ext);
            if (info.State == State.Extended) return SetDdrLabels(sys, ref lang, ext, labels);
            if (info.State != State.Stock) throw new InvalidOperationException(info.ToString());
            labels = CheckLabels(labels ?? DefaultDdrLabels, 7);
            WriteLabels(sys, ref lang, info.Record, labels);
            PutW(sys, F + info.Record + 0x0F, 6);
            var code = DdrNewRoutine(info.ExtOffset, info.RegByte);
            Array.Copy(code, 0, ext, info.ExtOffset, code.Length);
            return new List<string>
            {
                string.Format("{0} (F000:{1:X4}) now has 7 steps: {2}", info.ItemName, info.Record, string.Join(", ", labels)),
                string.Format("awardext.rom {0:X4}-{1:X4}: DDR voltage routine with its own 8-entry code table 03 01 07 02 00 06 04 (entry point kept)",
                              info.ExtOffset, info.ExtOffset + DdrRoutineSize - 1),
            };
        }

        public static List<string> SetDdrLabels(byte[] sys, ref byte[] lang, byte[] ext, IList<string> labels)
        {
            var info = DetectDdr(sys, lang, ext);
            if (info.State != State.Extended) throw new InvalidOperationException(info.ItemName + " is not extended.");
            labels = CheckLabels(labels ?? DefaultDdrLabels, 7);
            if (labels.SequenceEqual(info.Labels)) return new List<string>();
            WriteLabels(sys, ref lang, info.Record, labels);
            return new List<string> { info.ItemName + " labels: " + string.Join(", ", labels) };
        }

        /// <summary>Back to 4 steps and the stock routine (rebuilt from the old table, which the extension leaves in place).</summary>
        public static List<string> RestoreDdr(byte[] sys, ref byte[] lang, byte[] ext)
        {
            var info = DetectDdr(sys, lang, ext);
            if (info.State != State.Extended) throw new InvalidOperationException(info.ItemName + " is not extended.");
            int r = info.ExtOffset;
            // the stock table and the bit-get routine: table = 03 01 07 02 before the routine; get = target of the CPU voltage routine's call
            int table = -1;
            for (int t = r - 1; t >= Math.Max(0, r - 0x400) && table < 0; t--) if (Match(ext, t, DdrStockCodes)) table = t;
            int get = -1;
            for (int i = r - 8; i >= Math.Max(0, r - 0x400) && get < 0; i--)
                if (Match(ext, i, new byte[] { 0x8A, 0x46 }) && ext[i + 3] == 0xB4 && ext[i + 5] == 0xE8 && ext[i + 2] >= 0x50 && ext[i + 2] <= 0x56)
                    get = (i + 8 + W(ext, i + 6)) & 0xFFFF;
            if (table < 0 || get < 0) throw new InvalidOperationException("The stock DDR table or the bit-get routine was not found; restore from the original file instead.");
            int reg = info.RegByte;
            var old = new byte[]
            {
                0x8D, 0x36, (byte)table, (byte)(table >> 8), 0x8A, 0x46, 0x55, 0xB4, 0x07, 0xE8, 0, 0,
                0x32, 0xE4, 0x03, 0xF0, 0x2E, 0x8A, 0x24, 0x8A, 0x86, (byte)reg, (byte)(reg >> 8),
                0x24, 0xF8, 0x0A, 0xC4, 0x88, 0x86, (byte)reg, (byte)(reg >> 8), 0xC3,
            };
            PutW(old, 10, (get - (r + 12)) & 0xFFFF);
            RestoreSteps(sys, ref lang, info.Record, info.Labels);
            Array.Copy(old, 0, ext, r, old.Length);
            return new List<string> { info.ItemName + " back to the stock 4 steps and routine" };
        }

        #endregion

        private static IList<string> CheckLabels(IList<string> labels, int count = 8)
        {
            labels = labels.Select(l => (l ?? "").Trim()).ToList();
            if (labels.Count != count) throw new ArgumentException("Give " + count + " labels.");
            if (labels.Any(l => l.Length == 0 || l.Length > 12 || l.Any(c => c < 0x20 || c > 0x7E))) throw new ArgumentException("Labels must be 1-12 plain ASCII characters.");
            return labels;
        }

        private static void RestoreSteps(byte[] sys, ref byte[] lang, int record, IList<string> labels)
        {
            var hidden = TweaksMenu.ReadItemTextAt(sys, lang, record).Hidden;
            if (TweaksMenu.ReadDefaults(sys, record).Any(d => d.HasValue && (d.Value > 3 || hidden[d.Value])))
                throw new InvalidOperationException("Set both fail-safe and optimized defaults to visible options among the first four voltage steps before restoring.");
            WriteLabels(sys, ref lang, record, labels.Take(4).ToList());
            PutW(sys, F + record + 0x0F, 3);
        }

        /// <summary>Keep the original option word, including any references from firmware code.</summary>
        private static void WriteLabels(byte[] sys, ref byte[] lang, int record, IList<string> labels)
        {
            int word = W(sys, F + record + 0x0B);
            int idx = word & 0xFF, grp = word >> 8;
            if (grp > W(lang, 0x10)) throw new InvalidOperationException("The item's options are not a string entry.");
            int gp = W(lang, 0x12 + 2 * grp);
            if (gp == 0 || idx >= W(lang, gp)) throw new InvalidOperationException("The item's option string entry is missing.");
            int width = labels.Max(l => l.Length);
            var block = new List<byte>();
            var hidden = TweaksMenu.ReadItemTextAt(sys, lang, record).Hidden;
            for (int i = 0; i < labels.Count; i++)
            {
                block.AddRange(Encoding.ASCII.GetBytes(labels[i].PadRight(width)));
                block.Add(i < hidden.Count && hidden[i] ? (byte)1 : (byte)0);
            }
            TweaksMenu.PutText(sys, ref lang, F + record + 0x0B, block.ToArray(), grp, hidden.Count, updateShared: true);
        }

        /// <summary>The AN7 NB voltage routine (lea si,[t]; mov al,[bp+55h]; mov ah,38h; call; xor ah,ah; ...; mov dh,2Ch) with t = 00 01 02 03, or -1.</summary>
        private static int FindAn7(byte[] ext)
        {
            for (int i = 0; i + 21 <= ext.Length; i++)
            {
                if (ext[i] != 0x8D || ext[i + 1] != 0x36 || !Match(ext, i + 4, new byte[] { 0x8A, 0x46, 0x55, 0xB4, 0x38, 0xE8 })) continue;
                if (!Match(ext, i + 12, new byte[] { 0x32, 0xE4 }) || ext[i + 20] != 0x2C || ext[i + 19] != 0xB6) continue;
                if (!Match(ext, i + 14, An7Old) && !Match(ext, i + 14, An7New)) continue;
                int t = W(ext, i + 2);
                if (t + 4 > ext.Length || !Match(ext, t, new byte[] { 0, 1, 2, 3 })) continue;
                return i;
            }
            return -1;
        }

        private static bool Match(byte[] d, int at, byte[] pat)
        {
            if (at < 0 || at + pat.Length > d.Length) return false;
            for (int k = 0; k < pat.Length; k++) if (d[at + k] != pat[k]) return false;
            return true;
        }

        private static int Find(byte[] d, byte[] pat)
        {
            for (int i = 0; i + pat.Length <= d.Length; i++)
            {
                int k = 0;
                while (k < pat.Length && d[i + k] == pat[k]) k++;
                if (k == pat.Length) return i;
            }
            return -1;
        }

        private static int Sum(byte[] d) { int s = 0; foreach (var b in d) s += b; return s & 0xFF; }
        private static int W(byte[] d, int o) { return d[o] | (d[o + 1] << 8); }
        private static void PutW(byte[] d, int o, int v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }

        private static byte[] Hex(string s)
        {
            var b = new byte[s.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(s.Substring(2 * i, 2), 16);
            return b;
        }
    }
}
