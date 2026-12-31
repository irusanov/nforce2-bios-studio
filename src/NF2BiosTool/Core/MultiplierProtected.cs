using System;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The multiplier patch for Award BIOSes that run their SMI code in 16-bit protected mode (EPoX 8RPP5215, also known as 8RDA6+ Pro). Their SMM module is
    /// 64 KB with a GDT at its start, the entry at 8000h and the stack in segment A0000h. awardext.rom (POST task 1Dh) copies it to the top of memory - 1 MB, sets SMBASE there and
    /// puts that address into the GDT. A real mode handler can't run at that address, so Tests/MultiplierSmi.asm has a variant that stays in
    /// protected mode (PMODE). Commands and answers are the same.
    /// The command dispatcher does the same as on other boards, only with its table read through FS. The new table and the handler go into
    /// the empty end of the module (zeros from E6B0h on, which no code of the module refers to), so its length doesn't change:
    ///   F000h: table, B0h + 60h-7Fh (+ B1h) entries, FFh, padding to 8, handler
    /// The handler also uses E800h-EBBFh for the microcode update and the page at 6000h as page directory, whose content it puts back.
    /// </summary>
    public static partial class MultiplierSmi
    {
        // GDTR (limit, base 8), null descriptor, 08h code, 10h data: the loader fills in their base; 18h: data 64 KB further on; 20h: 4 GB from 0
        private const string ProtectedTablePattern = "7F 00 08 00 00 00 8B C0 00 00 00 00 00 00 00 00 FF FF ?? ?? ?? 9A 00 ?? FF FF ?? ?? ?? 92 00 ?? " +
                                                     "FF FF ?? ?? ?? 92 00 ?? FF FF 00 00 00 92 CF 00";
        // jmp $+2; mov ax,F000h; mov es,ax; mov si,idt; lidt es:[si]; cli; xor ax,ax; mov ds,ax; mov ebx,0; lgdt cs:[ebx]; CR0: PE on, CD and NW off;
        // jmp 08h:8034h; mov ax,10h; mov ds/es/fs/gs,ax; mov ax,70h; mov ss,ax; mov esp,EFF0h
        private const string ProtectedEntryPattern = "EB 00 B8 00 F0 8E C0 BE ?? ?? 26 0F 01 1C FA 33 C0 8E D8 66 BB 00 00 00 00 66 67 2E 0F 01 13 0F 20 C0 66 25 FF FF FF 9F " +
                                                     "66 83 C8 01 0F 22 C0 EA 34 80 08 00 B8 10 00 8E D8 8E C0 8E E0 8E E8 B8 70 00 8E D0 66 BC F0 EF 00 00";
        // mov di,table; mov dx,port; in al,dx; out EBh,al; loop: cmp byte fs:[di],FF; je none; cmp fs:[di],al; jne next;
        // mov si,fs:[di+1]; call si; jmp done; next: add di,3; jmp loop; done: stc; ret; none: clc; ret
        private const string ProtectedDispatchPattern = "BF ?? ?? BA ?? ?? EC E6 EB 64 80 3D FF 74 15 64 38 05 75 08 64 8B 75 01 FF D6 EB 06 81 C7 03 00 EB E7 F9 C3 F8 C3";
        private const int ProtectedDispatchLength = 38;
        private const int ProtectedEntry = 0x8000;
        private const int ProtectedTable = 0xF000;                  // where the new table goes
        private const int ProtectedEnd = 0xFC00;                    // the CPU's save state is above it
        // Fixed in MultiplierSmi.asm: page directory and microcode update
        private const int ProtectedPage = 0x6000, ProtectedPageEnd = 0x7000, ProtectedBlock = 0xE800, ProtectedBlockEnd = 0xEBC0;

        private static bool IsProtected(byte[] d)
        {
            return d.Length > ProtectedTable && d.Length <= 0x10000 && Matches(d, 0, ProtectedTablePattern) && Matches(d, ProtectedEntry, ProtectedEntryPattern);
        }

        private static Layout FindProtected(byte[] d)
        {
            var places = Enumerable.Range(0, d.Length).Where(i => d[i] == 0xBF && Matches(d, i, ProtectedDispatchPattern)).ToList();
            return places.Count != 1 ? null : CountEntries(d, new Layout { Dispatcher = places[0], Table = Word(d, places[0] + 1), Port = Word(d, places[0] + 4) });
        }

        /// <summary>Null if the handler fits this unpatched module, otherwise the reason why not.</summary>
        private static string CheckProtected(byte[] d, bool setup)
        {
            const string Unknown = "the SMM module (awardeyt.rom) of this image runs in protected mode, but doesn't have the known layout";
            var at = FindProtected(d);
            if (at == null) return Unknown + " (SMI command dispatcher).";
            if ((at.Port & 0xFF) != 0x2E) return string.Format("the SMI command port {0:X}h is not one the handler knows.", at.Port);
            int first = at.Dispatcher + ProtectedDispatchLength;
            if (at.Table < first || at.Table > first + TableSearch || at.Entries <= 0) return Unknown + " (SMI command table).";
            for (int i = 0; i < at.Entries; i++)
            {
                byte command = d[at.Table + i * 3];
                if (command == SwitchCommand || command == PostCommand || (command & 0xE0) == OneByteCommand)
                    return string.Format("the BIOS already uses SMI command {0:X2}h, which the handler needs.", command);
            }
            int end = ProtectedCodeOffset(at.Entries, setup) + (setup ? ProtectedCode.Length : ProtectedLength);
            if (end > Math.Min(d.Length, ProtectedEnd) || !Zeros(d, ProtectedTable, d.Length) || !Zeros(d, ProtectedBlock, ProtectedBlockEnd) || !Zeros(d, ProtectedPage, ProtectedPageEnd))
                return "the SMM module has no room for the handler.";
            return null;
        }

        private static bool Zeros(byte[] d, int from, int to)
        {
            for (int i = from; i < to; i++) if (d[i] != 0) return false;
            return true;
        }

        private static int ProtectedCodeOffset(int entries, bool setup)
        {
            return (ProtectedTable + (entries + (setup ? 34 : 33)) * 3 + 1 + 7) & ~7;
        }

        private static byte[] PatchProtected(byte[] stock, SetupChoice setup)
        {
            var at = FindProtected(stock);
            int code = ProtectedCodeOffset(at.Entries, setup != null), length = setup != null ? ProtectedCode.Length : ProtectedLength;
            var d = (byte[])stock.Clone();
            int p = ProtectedTable;
            Action<int, int> entry = (command, offset) => { d[p] = (byte)command; SetWord(d, p + 1, offset); p += 3; };

            Buffer.BlockCopy(ProtectedCode, 0, d, code, length);
            foreach (int i in ProtectedOriginAt.Where(i => i < length)) SetWord(d, code + i, Word(d, code + i) + code);
            foreach (int i in ProtectedPortAt.Where(i => i < length)) SetWord(d, code + i, Word(d, code + i) + (at.Port & 0xFF00));

            SetWord(d, at.Dispatcher + 1, ProtectedTable);
            bool acpi = false;
            for (int i = 0; i < at.Entries; i++)
            {
                int command = stock[at.Table + i * 3], handler = Word(stock, at.Table + i * 3 + 1);
                if (command == AcpiOnCommand && !acpi)      // the dispatcher takes the first match
                {
                    acpi = true;
                    SetWord(d, code + ProtectedAcpiNext, handler);
                    handler = code + ProtectedAcpiOn;
                }
                entry(command, handler);
            }
            entry(SwitchCommand, code + ProtectedSwitch);
            for (int fid = 0; fid < 32; fid++) entry(OneByteCommand + fid, code + ProtectedOneByte);
            if (setup != null) entry(PostCommand, code + ProtectedPost);
            d[p] = 0xFF;

            if (setup != null)
            {
                WriteChoice(d, code + ProtectedLength, setup, code + ProtectedMhzAt);
                if (setup.From != 0) SetFrom(d, code + ProtectedLimitAt, setup.From);
            }
            return d;
        }

        /// <summary>The module without the handler (any version of it), or null if there is none.</summary>
        private static byte[] StripProtected(byte[] smm)
        {
            var at = FindProtected(smm);
            if (at == null || at.Table != ProtectedTable) return null;
            int entries = 0;
            while (entries < at.Entries && smm[at.Table + entries * 3] != SwitchCommand) entries++;
            if (entries == 0 || entries == at.Entries) return null;
            int first = at.Dispatcher + ProtectedDispatchLength;
            int stock = Enumerable.Range(first, TableSearch + 1).Where(t => smm[t + entries * 3] == 0xFF && SameTable(smm, t, at.Table, entries)).DefaultIfEmpty(-1).First();
            if (stock < 0) return null;
            var d = (byte[])smm.Clone();
            Array.Clear(d, ProtectedTable, d.Length - ProtectedTable);
            SetWord(d, at.Dispatcher + 1, stock);
            return d;
        }
    }
}
