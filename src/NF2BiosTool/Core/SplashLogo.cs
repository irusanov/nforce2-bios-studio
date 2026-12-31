using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The full-screen logo POST can show instead of its text. Every Award nForce2 BIOS has the code for it: POST unpacks module 4000h and draws it,
    /// and shows its text when there is no such module. Boards that ship with a logo skip this when "Full Screen LOGO Show" is Disabled.
    /// The others have no such item, so a picture alone would always be shown. For them the call goes through a stub that reads a CMOS bit:
    ///   mov di,4 / or di,8000h   becomes   call stub / 2 x (xchg eax,eax)
    ///   stub: mov di,8004h / pushf / al = CMOS byte / popf / test al,mask / jz +4 / pop ax / jmp "no logo" / ret
    /// Bit clear = shown, so the picture is there on the first start after flashing, whatever Setup last saved.
    /// ASUS A7N8X-X and the 256 KB A7N8X have no item either, but ask a pin of the board (port 44ECh bit 6) right before: call / jc "no logo". With the
    /// stub this call becomes clc / xchg eax,eax and its three bytes are kept behind the stub.
    /// The stub lies in the FFh padding at the end of the E000 half. Award can reuse the zeros below E000:8000h for option ROMs.
    /// </summary>
    public static class SplashLogo
    {
        public const ushort ModuleId = 0x4000;
        public const string Label = "Full Screen LOGO Show";
        public const string ModuleName = "SPLASH.BMP";
        private const string Help = "Shows a picture while the PC starts. TAB switches to the POST text.";
        private const string SmallLogo = "Small Logo(EPA) Show";

        private static readonly int[] StockSpot = { 0xBF, 0x04, 0x00, 0x81, 0xCF, 0x00, 0x80 };
        private static readonly int[] PatchedSpot = { 0xE8, -1, -1, 0x66, 0x90, 0x66, 0x90 };
        private static readonly int[] AfterSpot = { 0xBE, 0x28, 0xF0, 0xE8, -1, -1, 0x0F, 0x82 };    // mov si,F028h / call unpack / jc "no logo"
        private static readonly int[] SkippedPin = { 0xF8, 0x66, 0x90, 0x0F, 0x82 };
        private const int StubLength = 23, Margin = 0x10;

        public sealed class Info
        {
            /// <summary>Why this BIOS can't show a logo, null if it can.</summary>
            public string Reason;
            /// <summary>The BIOS has its own switch: it skips the logo when its Setup item is off.</summary>
            public bool Native;
            /// <summary>CMOS byte and bit the tool's stub reads, Index 0 without a stub.</summary>
            public int Index, Mask;
            /// <summary>The BIOS asks a pin of the board first. The tool's stub replaces that.</summary>
            public bool Pin;
            internal int Spot = -1, NoLogo, Stub = -1;

            public bool Supported { get { return Reason == null; } }
            public bool HasGate { get { return Stub >= 0; } }
            /// <summary>Behind the stub and the bytes of the pin call kept there.</summary>
            internal int StubEnd { get { return Stub + StubLength + (Pin ? 3 : 0); } }
        }

        /// <summary>sys = the system BIOS, E000 half first.</summary>
        public static Info Detect(byte[] sys)
        {
            var info = new Info();
            if (sys == null || sys.Length < 0x10000) { info.Reason = "There is no system BIOS module."; return info; }
            bool patched = false;
            for (int p = 0x10; p + StockSpot.Length + AfterSpot.Length + 2 <= 0x10000; p++)
            {
                bool stock = Match(sys, p, StockSpot);
                if ((!stock && !Match(sys, p, PatchedSpot)) || !Match(sys, p + StockSpot.Length, AfterSpot)) continue;
                if (info.Spot >= 0) { info.Reason = "The code that draws the logo is there more than once."; return info; }
                info.Spot = p;
                patched = !stock;
            }
            if (info.Spot < 0) { info.Reason = "The code that draws the logo was not found."; return info; }
            int end = info.Spot + StockSpot.Length + AfterSpot.Length + 2;
            info.NoLogo = (end + Word(sys, end - 2)) & 0xFFFF;
            if (patched)
            {
                int stub = (info.Spot + 3 + Word(sys, info.Spot + 1)) & 0xFFFF;
                info.Pin = Match(sys, info.Spot - 7, SkippedPin);
                int index = stub + StubLength + 3 <= 0x10000 ? sys[stub + 5] : 0, mask = index == 0 ? 0 : sys[stub + 15];
                if (index == 0 || !sys.Skip(stub).Take(StubLength).SequenceEqual(Build(stub, index, mask, info.NoLogo)))
                {
                    info.Reason = "The code that draws the logo was changed by something else.";
                    return info;
                }
                info.Stub = stub;
                info.Index = index;
                info.Mask = mask;
                return info;
            }
            // mov si,item / call read / or al,al / jz "no logo", or a call that returns the choice in CY (Gigabyte)
            bool call = Match(sys, info.Spot - 7, new[] { 0xE8, -1, -1, 0x0F, 0x82 });
            int target = (info.Spot - 4 + Word(sys, info.Spot - 6)) & 0xFFFF;
            // push cs / push return address / push routine / jmp to awardext.rom
            info.Pin = call && target < 0xFFF0 && Match(sys, target, new[] { 0x0E, 0x68, -1, -1, 0x68, -1, -1, 0xEA, 0x02, 0x00, 0x00, 0x10 });
            info.Native = Match(sys, info.Spot - 12, new[] { 0xBE, -1, -1, 0xE8, -1, -1, 0x0A, 0xC0, 0x0F, 0x84 }) || (call && !info.Pin);
            return info;
        }

        private static byte[] Build(int stub, int index, int mask, int noLogo)
        {
            byte select = (byte)(index < 0x80 ? 0x70 : 0x72);       // the upper bank has ports of its own
            int jump = noLogo - (stub + StubLength - 1);
            return new byte[]
            {
                0xBF, 0x04, 0x80,                                   // mov di,8004h
                0x9C, 0xB0, (byte)index, 0xFA,                      // pushf / mov al,index / cli
                0xE6, select, 0xE6, 0xEB, 0xE4, (byte)(select + 1), // out select,al / out EBh,al (delay) / in al,data
                0x9D, 0xA8, (byte)mask, 0x74, 0x04,                 // popf / test al,mask / jz shown
                0x58, 0xE9, (byte)jump, (byte)(jump >> 8),          // pop ax / jmp "no logo"
                0xC3                                                // shown: ret
            };
        }

        /// <summary>Makes POST show the logo only while this CMOS bit is clear, in place. Replaces a stub that is already there.</summary>
        public static void SetGate(byte[] sys, int index, int mask)
        {
            if (mask <= 0 || mask > 0x80 || (mask & (mask - 1)) != 0 || index < 0x10 || index > 0xFF)
                throw new InvalidOperationException("'" + Label + "' needs one CMOS bit.");
            var info = Detect(sys);
            if (info.Reason != null) throw new InvalidOperationException(info.Reason);
            if (info.Native) throw new InvalidOperationException("This BIOS already has its own '" + Label + "' switch.");
            if (info.HasGate)
            {
                Build(info.Stub, index, mask, info.NoLogo).CopyTo(sys, info.Stub);
                return;
            }
            // Late register writes move behind the stub, so that all the room after them stays usable
            var copy = (byte[])sys.Clone();
            var late = LateHook.Detect(copy);
            bool move = late.State == LateHook.HookState.Applied && !late.MetadataOnly;
            if (move) LateHook.Remove(copy);
            int stub = FreeStub(copy);
            if (stub < 0 && move)
            {
                copy = (byte[])sys.Clone();
                move = false;
                stub = FreeStub(copy);
            }
            if (stub < 0) throw new InvalidOperationException("There is no room for the switch at the end of the E000 half of the system BIOS.");
            Build(stub, index, mask, info.NoLogo).CopyTo(copy, stub);
            if (info.Pin)
            {
                Buffer.BlockCopy(copy, info.Spot - 7, copy, stub + StubLength, 3);
                for (int i = 0; i < 3; i++) copy[info.Spot - 7 + i] = (byte)SkippedPin[i];
            }
            int call = stub - (info.Spot + 3);
            new byte[] { 0xE8, (byte)call, (byte)(call >> 8), 0x66, 0x90, 0x66, 0x90 }.CopyTo(copy, info.Spot);
            if (move)
            {
                try { LateHook.Apply(copy, late.Groups, late.GuardFirst, late.GuardCheck); }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException("The late register writes no longer fit with the switch for the splash screen. " + ex.Message);
                }
            }
            copy.CopyTo(sys, 0);
        }

        private static int FreeStub(byte[] sys)
        {
            int limit = MultiplierPost.PaddingEnd(sys), used = limit;
            while (used > 0x8000 && sys[used - 1] == 0xFF) used--;
            int stub = (used + Margin + 15) & ~15;
            return stub + StubLength + 3 <= Math.Min(limit, 0x10000 - Margin) ? stub : -1;
        }

        /// <summary>Puts the stock code back, in place. The logo is then always shown. Does nothing without the tool's stub.</summary>
        public static void RemoveGate(byte[] sys)
        {
            var info = Detect(sys);
            if (!info.HasGate) return;
            for (int i = 0; i < StockSpot.Length; i++) sys[info.Spot + i] = (byte)StockSpot[i];
            if (info.Pin) Buffer.BlockCopy(sys, info.Stub + StubLength, sys, info.Spot - 7, 3);
            for (int i = 0; i < StubLength + (info.Pin ? 3 : 0); i++) sys[info.Stub + i] = 0xFF;
        }

        // ------------------------------------------------------------------ Setup item

        /// <summary>The item that switches the logo: the one on the stub's bit, or the BIOS's own. Null if there is none.</summary>
        public static SetupItem Item(AwardSetup cmos, Info info)
        {
            if (cmos == null || !info.Supported) return null;
            if (info.HasGate) return MultiplierItem.Find(cmos, info.Index, info.Mask) ?? Only(cmos);
            return info.Native ? cmos.Items.Where(i => i.UsesCmos && Clean(i.Name) == Label).OrderBy(i => i.Page == 0 || (i.Flags & 8) != 0 ? 1 : 0).FirstOrDefault() : null;
        }

        private static SetupItem Only(AwardSetup cmos)
        {
            var named = cmos.MapItems.Where(i => i.UsesCmos && Clean(i.Name) == Label && Bits(i.CmosMask) == 1 && i.CmosMask <= 0x80).ToList();
            return named.Count == 1 ? named[0] : null;
        }

        /// <summary>
        /// Adds "Full Screen LOGO Show" (Enabled, Disabled) and the stub that reads it, on copies of the modules. It goes to the page with
        /// "Small Logo(EPA) Show", otherwise to the first one with room. Returns the page's title; throws an InvalidOperationException that says what is missing.
        /// </summary>
        public static string AddItem(byte[] sys, ref byte[] lang, byte[] ext, AwardSetup cmos, IEnumerable<TweakSetting> pending, bool relocate)
        {
            if (cmos == null) throw new InvalidOperationException("The Setup items of this BIOS could not be read.");
            var staged = pending == null ? null : pending.ToList();
            var bit = cmos.FreeRuns(2, false, -1, staged).Concat(cmos.FreeRuns(2, true, -1, staged))
                .FirstOrDefault(r => !AwardSetup.An7SelectorConflict(sys, r.Item1, r.Item2));
            if (bit == null)
                throw new InvalidOperationException("The item needs one free CMOS bit and there is none left. Enable the upper CMOS bank or remove another setting first.");
            var def = new TweaksMenu.ItemDef { Name = Label, Help = Help, CmosIndex = bit.Item1, CmosMask = bit.Item2 };
            def.Options.Add("Enabled");
            def.Options.Add("Disabled");
            string page = MultiplierItem.AddItem(sys, ref lang, ext, def, relocate, setup => setup.Items
                .Where(i => Clean(i.Name) == SmallLogo && (i.Flags & 8) == 0).Select(i => i.Page).FirstOrDefault());
            SetGate(sys, bit.Item1, bit.Item2);
            return page;
        }

        private static int Bits(int mask) { return Enumerable.Range(0, 16).Count(b => (mask >> b & 1) != 0); }

        private static string Clean(string name) { return (name ?? "").Trim().TrimStart('\u2500', '-', '\u00C4', ' '); }

        private static int Word(byte[] d, int at) { return d[at] | d[at + 1] << 8; }

        private static bool Match(byte[] d, int at, int[] what)
        {
            for (int i = 0; i < what.Length; i++)
                if (what[i] >= 0 && d[at + i] != what[i]) return false;
            return true;
        }
    }
}
