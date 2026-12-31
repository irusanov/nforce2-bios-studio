using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// CPU multiplier (FID) change from the running OS through a BIOS SMI command, for Award nForce2 BIOSes (AMI: MultiplierAmi.cs, late EPoX: MultiplierProtected.cs).
    /// The SMM module (awardeyt.rom, type 400Eh) runs at SMBASE+8000h (A800:0 or B800:0) in real mode. Every Award nForce2 BIOS
    /// seen has the same dispatcher for software SMIs: it reads the command from the SMI port and looks it up in a table of
    /// (command byte, handler word) entries that only its "mov di,table" refers to. The patch appends a copy of that table with
    /// the new commands and the handler (Tests/MultiplierSmi.asm) and points the mov at it:
    ///   ret, table, B0h + 60h-7Fh entries, FFh, padding to 8, Code moved to its place, [trailer "SP" + original stack pointer]
    /// With P = the SMI port of the board (442Eh, Gigabyte 142Eh; it is taken from the dispatcher):
    ///   out P+1,FID; out P,B0h                switch (FID bit 7 = even if already there); P+1 returns the new FID,
    ///                                         FEh = I/O lag after the switch, FDh = no usable special cycle address, FFh = bad FID,
    ///                                         FCh = CPU without multiplier control (its MSRs are not touched)
    ///   out P+1,20h+FID; out P,B0h            try the switch even on such a CPU; FBh = the CPU refused (#GP caught)
    ///   out P+1,40h/41h/42h; out P,B0h        read the current / maximum / startup FID in P+1
    ///   out P+1,43h; out P,B0h                read bits 1-4 of MobilDebug (MSR C0011014h); P+1 returns 60h + the bits, FBh = no such register
    ///   out P+1,C0h+bits (1Eh); out P,B0h     set them, same answer
    ///   out P,60h+FID                         switch with one byte
    /// The loader copies the module by its size, and the SMM stack grows down towards its end. Boards without enough room for the
    /// stack (A7N8X-E) get it moved up to 7DF0h, just below the CPU's save state, where MSI and the NF7-S2G have it.
    /// The CPU limits software changes to its own maximum FID unless MobilDebug bit 3 is set. The handler sets it for a switch above
    /// the maximum, and bits 3 and 4 (4 = FID MSRs usable without FID control) for a forced one. It also sets both when the OS turns
    /// ACPI on (SMI command A1h on all these boards) before it goes on to the board's own handler, and at the first command after a boot.
    /// At both moments it also loads a microcode update into a locked CPU (from nf2-fidchg by StaAVK, GPL-2.0-only), so that CPUID 80000007h
    /// reports multiplier control and other programs read the current multiplier. The ACPI tables are not touched.
    /// The variant that takes the multiplier from Setup (MultiplierItem: the BIOS's own item, or a new one) also has SetupCode after Code
    /// and the command B1h, which POST sends twice (MultiplierPost): the handler switches to the chosen multiplier before Setup and
    /// before the OS starts, unless the CPU started with it.
    /// </summary>
    public static partial class MultiplierSmi
    {
        public const ushort SmmModuleId = 0x400E;
        public const ushort AcpiModuleId = 0x4003;

        // jmp ss:0005; mov eax,cr3; mov cr3,eax; jmp $+2; cli; mov ax,cs; mov ss,ax; mov esp,top
        private const string EntryPattern = "EA 05 00 ?? ?? 0F 20 D8 0F 22 D8 EB 00 FA 8C C8 8E D0 66 BC ?? ?? 00 00";
        private const int SegmentAt = 3, StackAt = 20;
        // mov di,table; mov dx,port; in al,dx; out EBh,al; loop: cmp byte cs:[di],FF; je none; cmp al,cs:[di]; jne next;
        // mov si,cs:[di+1]; call si; jmp done; next: add di,3; jmp loop; done: stc; ret; none: clc; ret
        private const string DispatchPattern = "BF ?? ?? BA ?? ?? EC E6 EB 2E 80 3D FF 0F 84 18 00 2E 38 05 0F 85 09 00 " +
                                               "2E 8B 75 01 FF D6 EB 07 90 81 C7 03 00 EB E2 F9 C3 F8 C3";
        private const int DispatchLength = 43;
        private const int TableSearch = 0x20;      // the stock table follows the dispatcher, on some boards after a small function
        private const int MaxEntries = 64;         // stock tables have 8-12, the handler adds 33
        private const byte SwitchCommand = 0xB0, OneByteCommand = 0x60, AcpiOnCommand = 0xA1;
        internal const byte PostCommand = 0xB1;
        internal const int MaxOptions = 48;
        internal const int LongFrom = 0x20;
        internal const byte NoFid = 0xFF;

        // Room between the end of the module and the stack top: the handler builds the 960-byte microcode update 100h below the stack
        // in use. The tightest stock BIOS (A7N8X-E: module end 6D70h, stack top 6FF0h) leaves only 280h
        private const int MinFree = 960 + 0x180;
        private const int HighStack = 0x7DF0;
        private const int TrailerLength = 4;

        // The module of AN7 BIOS 17, 18 and 19, the one the handler was tested on
        private const string An7Hash = "92959e163d5af3b8ef598d9ce269f1388a504722945c9d2a2e39ce956af65af8";

        public enum State { Unsupported, Stock, Applied, OtherVersion }

        /// <summary>What the handler has to know about the Setup item (MultiplierItem.Choice fills it in).</summary>
        public sealed class SetupChoice
        {
            /// <summary>The item's CMOS bits.</summary>
            public int Index, Mask;
            /// <summary>The CMOS bit that marks a running attempt.</summary>
            public int MarkIndex, Mark;
            /// <summary>The checksum over the mark's byte: First..Check-1 are summed in Check (high byte) and Check+1.</summary>
            public int First, Check;
            /// <summary>FID for each option, NoFid = keep the startup multiplier.</summary>
            public byte[] Fids = Enumerable.Repeat(NoFid, MaxOptions).ToArray();
            /// <summary>The option value Fids starts with: 0, or LongFrom for a list whose "Menu" bit is above five bits (MultiplierList). Smaller values keep the startup multiplier.</summary>
            public int From;
            /// <summary>FID bits to compare with the startup FID.</summary>
            public int Same = 0x1F;
            /// <summary>The item is the tool's own "CPU Multiplier", which also holds the mark.</summary>
            public bool OwnItem { get { return MarkIndex == Index; } }
            /// <summary>The POST tasks that the startup hook replaced (MultiplierPost.Install returns them).</summary>
            public int[] Tasks = new int[2];
            /// <summary>Where POST keeps the CPU clock in MHz, relative to its BP (MultiplierPost.ClockAt). 0 = unknown, the BIOS then shows the startup clock.</summary>
            public int Mhz;

            /// <summary>Everything but the tasks and the clock, which come from the system BIOS, is the same.</summary>
            public bool SameAs(SetupChoice other)
            {
                return Index == other.Index && Mask == other.Mask && MarkIndex == other.MarkIndex && Mark == other.Mark && First == other.First &&
                       Check == other.Check && Same == other.Same && From == other.From && Fids.SequenceEqual(other.Fids);
            }
        }

        public sealed class Info
        {
            public State State;
            public string Reason;
            /// <summary>The ACPI tables use the handler (the test image with automatic switching).</summary>
            public bool AcpiUsesIt;
            /// <summary>The module is the one the handler ran on (AN7 17-19).</summary>
            public bool Tested;
            /// <summary>The SMM stack has to move (or was moved) to make room.</summary>
            public bool MovesStack;
            /// <summary>The BIOS runs its SMI code in protected mode (MultiplierProtected.cs).</summary>
            public bool Protected;
            /// <summary>SMI command port; the data/status port is the next one.</summary>
            public int Port;
            /// <summary>The Setup item of the variant that has one, otherwise null.</summary>
            public SetupChoice Setup;

            public bool CanApply { get { return State == State.Stock || State == State.OtherVersion; } }
            public bool CanRemove { get { return (State == State.Applied || State == State.OtherVersion) && !AcpiUsesIt; } }

            public override string ToString()
            {
                if (State == State.Unsupported) return "Not available: " + Reason;
                string ports = string.Format(" Ports {0:X}h/{1:X}h.", Port, Port + 1);
                string tested = Tested ? " Tested on this BIOS (AN7 17-19), also on a locked CPU."
                                       : " The handler fits this BIOS, but was never run on this board. Keep a way to reflash the chip at hand.";
                string stack = MovesStack ? " This BIOS also needs its SMM stack moved to make room, which makes it the least certain case." : "";
                if (Protected) stack = " This BIOS runs its SMI code in protected mode, so it gets its own version of the handler, which was only simulated so far.";
                string acpi = AcpiUsesIt ? " The ACPI tables of this image call the handler too (automatic switching), so it can't be removed here. Start from an image without them." : "";
                switch (State)
                {
                    case State.Stock: return "Not installed." + tested + stack + ports;
                    case State.Applied:
                        return (Setup == null ? "Installed." + tested
                            : string.Format("Installed, takes the multiplier from the Setup item at CMOS {0:X2}h/{1:X2}h. Setting the multiplier at startup was tested on an Abit AN7, on other boards it was only simulated. Keep a way to reflash the chip at hand.", Setup.Index, Setup.Mask)) + stack + ports + acpi;
                    default: return "A different version of the handler is installed. Update replaces it with the one in this tool. The first versions hang the system on a multiplier-locked CPU, and older ones stop at the CPU's maximum multiplier." + tested + stack + ports + acpi;
                }
            }
        }

        /// <summary>Where things are in an SMM module.</summary>
        private sealed class Layout
        {
            public int Dispatcher;
            public int Port;
            public int Table;
            public int Entries;
        }

        /// <summary>smm = the 400Eh module, acpi = the 4003h module, either may be null; isNForce2 = the image has ROMSIP tables.</summary>
        public static Info Detect(byte[] smm, byte[] acpi, bool isNForce2)
        {
            var info = new Info();
            if (smm == null) { info.Reason = "this image has no readable SMM module (awardeyt.rom)."; return info; }
            if (!isNForce2) { info.Reason = "no ROMSIP tables were found, so this doesn't look like an nForce2 BIOS."; return info; }
            byte[] stock = Strip(smm) ?? smm;
            string reason = Check(stock);
            if (reason != null) { info.Reason = reason; return info; }
            info.Setup = ReadSetup(smm);
            byte[] patched = Patch(stock, info.Setup);
            info.State = ReferenceEquals(stock, smm) ? State.Stock : smm.SequenceEqual(patched) ? State.Applied : State.OtherVersion;
            info.Port = Find(stock).Port;
            info.Tested = IsAn7(stock);
            info.Protected = IsProtected(stock);
            info.MovesStack = Word(patched, StackAt) != Word(stock, StackAt);
            info.AcpiUsesIt = info.State != State.Stock && acpi != null && Contains(acpi, Encoding.ASCII.GetBytes("_PCT"));
            return info;
        }

        /// <summary>The SMM module with the handler, without a Setup item; replaces another version of it.</summary>
        public static byte[] Apply(byte[] smm, bool isNForce2)
        {
            var info = Detect(smm, null, isNForce2);
            if (info.State == State.Unsupported) throw new InvalidOperationException(info.ToString());
            return Patch(Strip(smm) ?? smm, null);
        }

        /// <summary>The SMM module with the handler that also takes the multiplier from Setup. The item and the startup hook are separate.</summary>
        public static byte[] ApplySetup(byte[] smm, bool isNForce2, SetupChoice choice)
        {
            var info = Detect(smm, null, isNForce2);
            if (info.State == State.Unsupported) throw new InvalidOperationException(info.ToString());
            if (choice.Mask <= 0 || choice.Mask > 0xFF || choice.Mark == 0 || (choice.Mark & (choice.Mark - 1)) != 0 || choice.Fids.Length != MaxOptions || (choice.From != 0 && choice.From != LongFrom) ||
                (choice.OwnItem && (choice.Mask & choice.Mark) != 0) || choice.MarkIndex < choice.First || choice.MarkIndex >= choice.Check || choice.Check > 0xFE)
                throw new ArgumentException("The multiplier patch needs a CMOS bit in a byte with a checksum.");
            byte[] stock = Strip(smm) ?? smm;
            string reason = Check(stock, true);
            if (reason != null) throw new InvalidOperationException("Not available with the Setup item: " + reason);
            return Patch(stock, choice);
        }

        /// <summary>The Setup item's data in a patched module, or null. The entry of command B1h leads there.</summary>
        private static SetupChoice ReadSetup(byte[] smm)
        {
            var at = Find(smm);
            bool own = IsProtected(smm);
            int length = own ? ProtectedLength : Code.Length, post = (own ? ProtectedPost : PostEntry) - length;
            for (int i = 0; i < at.Entries; i++)
            {
                if (smm[at.Table + i * 3] != PostCommand) continue;
                int p = Word(smm, at.Table + i * 3 + 1) - post;
                if (p < 0 || p + post > smm.Length) return null;
                var choice = ReadChoice(smm, p, p + (own ? ProtectedMhzAt : PostMhzAt) - length);
                int limit = p + (own ? ProtectedLimitAt : PostLimitAt) - length;
                if (choice != null && limit + 4 <= smm.Length && smm[limit] == 0x3C && smm[limit + 1] == LongFrom && smm[limit + 2] == 0x0F && smm[limit + 3] == 0x82) choice.From = LongFrom;
                return choice;
            }
            return null;
        }

        /// <summary>The data at the start of the Setup code at p. mhz = where the place of the clock is.</summary>
        private static SetupChoice ReadChoice(byte[] d, int p, int mhz)
        {
            int q = p + PostTasksAt - Code.Length + 4;
            if (q + 2 + MaxOptions > d.Length) return null;
            var choice = new SetupChoice
            {
                First = d[p], Check = d[p + 1], Index = d[p + 2], Mask = d[p + 3], Mark = d[p + 4], MarkIndex = d[q], Same = d[q + 1],
                Fids = d.Skip(q + 2).Take(MaxOptions).ToArray()
            };
            for (int t = 0; t < 2; t++) choice.Tasks[t] = Word(d, p + PostTasksAt - Code.Length + 2 * t);
            // The first test versions end without it
            choice.Mhz = mhz + 2 <= d.Length ? Word(d, mhz) : 0;
            return choice;
        }

        private static void WriteChoice(byte[] d, int p, SetupChoice setup, int mhz)
        {
            int shift = 0;
            while ((setup.Mask >> shift & 1) == 0) shift++;
            foreach (int value in new[] { setup.First, setup.Check, setup.Index, setup.Mask, setup.Mark, shift }) d[p++] = (byte)value;
            for (int t = 0; t < 2; t++, p += 2) SetWord(d, p, setup.Tasks[t]);
            d[p++] = (byte)setup.MarkIndex;
            d[p++] = (byte)setup.Same;
            setup.Fids.CopyTo(d, p);
            SetWord(d, mhz, setup.Mhz);
        }

        /// <summary>The original SMM module, byte for byte.</summary>
        public static byte[] Remove(byte[] smm, byte[] acpi, bool isNForce2)
        {
            var info = Detect(smm, acpi, isNForce2);
            if (!info.CanRemove) throw new InvalidOperationException(info.State == State.Stock ? "The handler is not installed." : info.ToString());
            return Strip(smm);
        }

        /// <summary>Null if the handler fits this unpatched module, otherwise the reason why not.</summary>
        private static string Check(byte[] d, bool setup = false)
        {
            const string Unknown = "the SMM module (awardeyt.rom) of this image doesn't have the known layout";
            if (IsProtected(d)) return CheckProtected(d, setup);
            if (!Matches(d, 0, EntryPattern)) return Unknown + " (entry code).";
            int segment = Word(d, SegmentAt);
            if (segment != 0xA800 && segment != 0xB800) return Unknown + " (segment).";
            var at = Find(d);
            if (at == null) return Unknown + " (SMI command dispatcher).";
            if ((at.Port & 0xFF) != 0x2E) return string.Format("the SMI command port {0:X}h is not one the handler knows.", at.Port);
            if (at.Table < at.Dispatcher + DispatchLength || at.Table > at.Dispatcher + DispatchLength + TableSearch || at.Entries <= 0)
                return Unknown + " (SMI command table).";
            for (int i = 0; i < at.Entries; i++)
            {
                byte command = d[at.Table + i * 3];
                if (command == SwitchCommand || command == PostCommand || (command & 0xE0) == OneByteCommand)
                    return string.Format("the BIOS already uses SMI command {0:X2}h, which the handler needs.", command);
                if (Word(d, at.Table + i * 3 + 1) >= d.Length) return Unknown + " (SMI command table).";
            }
            if (d.Length % 16 != 0) return Unknown + " (length).";
            int end = CodeOffset(d.Length, at.Entries, setup) + Code.Length + (setup ? SetupCode.Length : 0) + TrailerLength;
            if (Math.Max(Word(d, StackAt), HighStack) - end < MinFree) return "the SMM memory has no room for the handler.";
            return null;
        }

        private static int CodeOffset(int length, int entries, bool setup)
        {
            return (length + 1 + (entries + (setup ? 34 : 33)) * 3 + 1 + 7) & ~7;
        }

        private static byte[] Patch(byte[] stock, SetupChoice setup)
        {
            if (IsProtected(stock)) return PatchProtected(stock, setup);
            var at = Find(stock);
            int code = CodeOffset(stock.Length, at.Entries, setup != null), end = code + Code.Length + (setup != null ? SetupCode.Length : 0);
            bool moveStack = Word(stock, StackAt) - end < MinFree;
            var d = new byte[end + (moveStack ? TrailerLength : 0)];
            Buffer.BlockCopy(stock, 0, d, 0, stock.Length);

            // The last entry of some of the module's own word tables points at its end: a ret there
            int p = stock.Length;
            d[p++] = 0xC3;
            SetWord(d, at.Dispatcher + 1, p);
            Buffer.BlockCopy(stock, at.Table, d, p, at.Entries * 3);
            int acpiOn = -1;
            for (int i = at.Entries - 1; i >= 0; i--)
                if (d[p + i * 3] == AcpiOnCommand) acpiOn = p + i * 3 + 1;      // the dispatcher takes the first match
            p += at.Entries * 3;
            d[p++] = SwitchCommand;
            SetWord(d, p, code + SwitchEntry);
            p += 2;
            for (int fid = 0; fid < 32; fid++)
            {
                d[p++] = (byte)(OneByteCommand + fid);
                SetWord(d, p, code + OneByteEntry);
                p += 2;
            }
            if (setup != null)
            {
                d[p++] = PostCommand;
                SetWord(d, p, code + PostEntry);
                p += 2;
            }
            d[p++] = 0xFF;
            while (p < code) d[p++] = 0x90;

            Code.CopyTo(d, code);
            foreach (int i in OriginAt) SetWord(d, code + i, Word(d, code + i) + code);
            foreach (int i in PortAt) SetWord(d, code + i, Word(d, code + i) + (at.Port & 0xFF00));

            if (setup != null)
            {
                p = code + Code.Length;
                SetupCode.CopyTo(d, p);
                foreach (int i in SetupOriginAt) SetWord(d, code + i, Word(d, code + i) + code);
                foreach (int i in SetupPortAt) SetWord(d, code + i, Word(d, code + i) + (at.Port & 0xFF00));
                WriteChoice(d, p, setup, code + PostMhzAt);
                if (setup.From != 0)
                {
                    SetFrom(d, code + PostLimitAt, setup.From);
                }
            }

            if (acpiOn >= 0)
            {
                SetWord(d, code + AcpiOnNext, Word(d, acpiOn));
                SetWord(d, acpiOn, code + AcpiOnEntry);
            }

            if (moveStack)
            {
                d[end] = (byte)'S';
                d[end + 1] = (byte)'P';
                SetWord(d, end + 2, Word(stock, StackAt));
                SetWord(d, StackAt, HighStack);
            }
            return d;
        }

        /// <summary>Makes the option list of the Setup part start at from. The code there: cmp al,options / jae out / movzx si,al / mov bl,cs:[si+fids]</summary>
        private static void SetFrom(byte[] d, int limit, int from)
        {
            d[limit + 1] = (byte)from;
            d[limit + 3] = 0x82;                                    // jb
            SetWord(d, limit + 12, Word(d, limit + 12) - from);
        }

        /// <summary>The module without the handler (any version of it), or null if there is none.</summary>
        private static byte[] Strip(byte[] smm)
        {
            if (IsProtected(smm)) return StripProtected(smm);
            var at = Find(smm);
            if (at == null) return null;
            int length = at.Table - 1;
            if (length < at.Dispatcher + DispatchLength + TableSearch || length % 16 != 0 || smm[length] != 0xC3) return null;

            // The stock table is still in its place: the new one starts with a copy of it, followed by B0h
            int entries = 0;
            while (entries < at.Entries && smm[at.Table + entries * 3] != SwitchCommand) entries++;
            if (entries == 0 || entries == at.Entries) return null;
            int stock = -1;
            for (int t = at.Dispatcher + DispatchLength; t <= at.Dispatcher + DispatchLength + TableSearch && stock < 0; t++)
                if (t + entries * 3 < length && smm[t + entries * 3] == 0xFF && SameTable(smm, t, at.Table, entries)) stock = t;
            if (stock < 0) return null;

            var d = new byte[length];
            Buffer.BlockCopy(smm, 0, d, 0, length);
            SetWord(d, at.Dispatcher + 1, stock);
            int trailer = smm.Length - TrailerLength;
            if (Word(smm, StackAt) == HighStack && smm[trailer] == 'S' && smm[trailer + 1] == 'P') SetWord(d, StackAt, Word(smm, trailer + 2));
            return d;
        }

        /// <summary>The dispatcher and the table it uses now; null if there isn't exactly one.</summary>
        private static Layout Find(byte[] d)
        {
            if (IsProtected(d)) return FindProtected(d);
            Layout found = null;
            for (int i = 0; i + DispatchLength <= d.Length; i++)
            {
                if (d[i] != 0xBF || !Matches(d, i, DispatchPattern)) continue;
                if (found != null) return null;
                found = new Layout { Dispatcher = i, Table = Word(d, i + 1), Port = Word(d, i + 4) };
            }
            return found == null ? null : CountEntries(d, found);
        }

        private static Layout CountEntries(byte[] d, Layout found)
        {
            int entries = 0;
            while (entries <= MaxEntries && found.Table + entries * 3 < d.Length && d[found.Table + entries * 3] != 0xFF) entries++;
            if (entries > MaxEntries || found.Table + entries * 3 >= d.Length) return null;
            found.Entries = entries;
            return found;
        }

        private static readonly Dictionary<string, int[]> Patterns = new Dictionary<string, int[]>
        {
            { EntryPattern, Parse(EntryPattern) },
            { DispatchPattern, Parse(DispatchPattern) },
            { ProtectedTablePattern, Parse(ProtectedTablePattern) },
            { ProtectedEntryPattern, Parse(ProtectedEntryPattern) },
            { ProtectedDispatchPattern, Parse(ProtectedDispatchPattern) },
            { AmiEntryPattern, Parse(AmiEntryPattern) },
            { AmiDispatchPattern, Parse(AmiDispatchPattern) },
            { AmiPortPattern, Parse(AmiPortPattern) },
            { AmiOrderPattern, Parse(AmiOrderPattern) },
            { AmiCommandPattern, Parse(AmiCommandPattern) },
            { AmiAthlonPattern, Parse(AmiAthlonPattern) },
            { AmiMeasuredPattern, Parse(AmiMeasuredPattern) },
            { AmiRoundedPattern, Parse(AmiRoundedPattern) },
        };

        private static int[] Parse(string pattern)
        {
            return pattern.Split(' ').Select(x => x == "??" ? -1 : Convert.ToInt32(x, 16)).ToArray();
        }

        private static bool Matches(byte[] d, int at, string pattern)
        {
            int[] p = Patterns[pattern];
            if (at + p.Length > d.Length) return false;
            for (int i = 0; i < p.Length; i++)
                if (p[i] >= 0 && d[at + i] != p[i]) return false;
            return true;
        }

        private static int Word(byte[] d, int at) { return d[at] | d[at + 1] << 8; }

        private static void SetWord(byte[] d, int at, int value)
        {
            d[at] = (byte)value;
            d[at + 1] = (byte)(value >> 8);
        }

        /// <summary>The stock table and its copy: only the handler of the ACPI on command may differ.</summary>
        private static bool SameTable(byte[] d, int stock, int copy, int entries)
        {
            for (int i = 0; i < entries * 3; i += 3)
                if (d[stock + i] != d[copy + i] ||
                    (Word(d, stock + i + 1) != Word(d, copy + i + 1) && d[stock + i] != AcpiOnCommand)) return false;
            return true;
        }

        private static bool IsAn7(byte[] d)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(d).Select(b => b.ToString("x2"))) == An7Hash;
        }

        private static bool Contains(byte[] d, byte[] what)
        {
            for (int i = 0; i + what.Length <= d.Length; i++)
            {
                int j = 0;
                while (j < what.Length && d[i + j] == what[j]) j++;
                if (j == what.Length) return true;
            }
            return false;
        }
    }
}
