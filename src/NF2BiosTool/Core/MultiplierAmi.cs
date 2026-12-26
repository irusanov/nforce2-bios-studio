using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The multiplier patch for AMI BIOSes of nForce2 boards. Commands, answers and the switch itself are the same as on Award; the
    /// ports and the command that turns ACPI on come from the BIOS. What is different is the way into the handler, all of it in the SLAB
    /// part. The numbers are those of the ASRock K7NF2-RAID (ports 412Eh/412Fh), the only such board an image was available of; the code
    /// takes them from the image and refuses one where a piece is not recognized:
    ///   SMI_BSPENTRYSEG (A0000h)  SMM entry, SMBASE is 98000h. Stack at A760:0800.
    ///   SMI_BSPCSEG (A8000h)      code. It calls the handlers of the records below until one returns AX = 0.
    ///   SMI_STRUCSEG (ADAA0h)     records of 18h bytes: "$SMIxx", word flags (bit 0 = on, POST sets it), then four far pointers:
    ///                             two for POST, one that checks for the SMI, one that handles it. "$DEF" is the last record.
    /// POST moves $SMIED (command DEh) to the front and always switches it on. The patch points its handler at AmiCode, which takes the
    /// multiplier commands and passes everything else on. ACPI on is command E1h here (A1h on Award).
    /// The handler goes behind the records: SMI_STRUCSEG gets longer, and the BIOS copies the section by its length. Added part:
    ///   "$NFM", word length of the added part, zeros up to 10h, Code, AmiCode
    /// The memory up to B0000h behind the records belongs to no section, and the CPU's save state is below it (A7E00h to A7FFFh).
    /// </summary>
    public static partial class MultiplierSmi
    {
        private const string AmiEntrySection = "SMI_BSPENTRYSEG", AmiCodeSection = "SMI_BSPCSEG", AmiRecordSection = "SMI_STRUCSEG", AmiPostSection = "POST_CSEG";
        private const int AmiSaveState = 0x7E00, AmiSaveStateEnd = 0x8000;       // behind the entry (SMBASE + 8000h)
        private const int AmiRecordSize = 0x18, AmiHandlerAt = 0x14, AmiHeader = 0x10;
        private const int AmiStackUsed = 0x100;     // the most the BIOS has on its stack when the handler builds the microcode update

        // cli; mov ax,stack segment; mov ss,ax; mov sp,top; call far
        private const string AmiEntryPattern = "FA B8 ?? ?? 8E D0 BC ?? ?? 9A";
        // push records; pop gs; xor di,di; dec cx; mov ax,gs:[di+6]; and ax,1; je next; push cx; push gs; push di; call far gs:[di+14h];
        // pop di; pop gs; pop cx; jcxz end; cmp ax,0; je end; next: mov bx,18h; add di,bx
        private const string AmiDispatchPattern = "68 ?? ?? 0F A9 33 FF 49 65 8B 45 06 83 E0 01 74 ?? 51 0F A8 57 65 FF 5D 14 5F 0F A9 59 E3 ?? 83 F8 00 74 ?? BB 18 00 03 FB";
        // Reads the command: status and enable bit 2 at PM+1 and PM+5, then PM+2Eh. After it: clears the status
        private const string AmiPortPattern = "52 BA 01 ?? EC A8 04 74 0F BA 05 ?? EC A8 04 74 07 BA 2E ?? EC F8 5A C3 F9 5A C3 " +
                                              "52 50 BA 01 ?? EC 24 04 74 11 EE BA 01 ?? B0 04 EE BA 00 ?? B0 01 EE";
        // lea si,[list]; mov ax,list end; sub ax,list: the records that POST puts first
        private const string AmiOrderPattern = "8D 36 ?? ?? B8 ?? ?? 2D ?? ?? C1 E8 02 8B C8";

        // The BIOS's own commands: mov si,table; mov di,targets; next: cmp si,length; jae none; mov cx,cs:[si]; cmp al,cl; je found; add si,2
        private const string AmiCommandPattern = "BE ?? ?? BF ?? ?? 81 FE ?? ?? 73 ?? 2E 8B 0C 38 C8 74 ?? 83 C6 02";
        // mov ecx,C001001Bh (CLK_CTL), a register only the Athlon family of Socket A has
        private const string AmiAthlonPattern = "66 B9 1B 00 01 C0";

        private static readonly byte[] AmiMark = Encoding.ASCII.GetBytes("$NFM");

        /// <summary>slab = the SLAB part (1Bh) of an AMI image, may be null; isNForce2 = the image has ROMSIP tables.</summary>
        public static Info DetectAmi(byte[] slab, bool isNForce2)
        {
            var info = new Info();
            if (slab == null) { info.Reason = "this image has no readable SLAB part."; return info; }
            if (!isNForce2) { info.Reason = "no ROMSIP tables were found, so this doesn't look like an nForce2 BIOS."; return info; }
            try
            {
                byte[] stock = StripAmi(slab) ?? slab;
                info.Port = CheckAmi(stock);
                info.State = ReferenceEquals(stock, slab) ? State.Stock : slab.SequenceEqual(PatchAmi(stock, info.Port)) ? State.Applied : State.OtherVersion;
            }
            catch (FormatException ex)
            {
                info.State = State.Unsupported;
                info.Reason = ex.Message;
            }
            return info;
        }

        /// <summary>The SLAB part with the handler; replaces another version of it.</summary>
        public static byte[] ApplyAmi(byte[] slab, bool isNForce2)
        {
            var info = DetectAmi(slab, isNForce2);
            if (info.State == State.Unsupported) throw new InvalidOperationException(info.ToString());
            return PatchAmi(StripAmi(slab) ?? slab, info.Port);
        }

        /// <summary>The SLAB part as it was before ApplyAmi.</summary>
        public static byte[] RemoveAmi(byte[] slab, bool isNForce2)
        {
            var info = DetectAmi(slab, isNForce2);
            if (!info.CanRemove) throw new InvalidOperationException(info.State == State.Stock ? "The handler is not installed." : info.ToString());
            return StripAmi(slab);
        }

        /// <summary>The SMI command port if the handler fits this unpatched part, otherwise throws.</summary>
        private static int CheckAmi(byte[] slab)
        {
            const string Unknown = "the SMM code of this image doesn't have the known layout";
            byte[] entry = AmiSection(slab, AmiEntrySection), code = AmiSection(slab, AmiCodeSection), records = AmiSection(slab, AmiRecordSection), post = AmiSection(slab, AmiPostSection);
            if (Enumerable.Range(0, slab.Length).All(i => !Matches(slab, i, AmiAthlonPattern))) throw new FormatException("this doesn't look like a BIOS for Athlon XP boards.");

            // The entry jumps over a few bytes. Its stack has to be in the same 64 KB as the handler, below the save state
            int start = entry.Length > 2 && entry[0] == 0xEB ? 2 + entry[1] : -1;
            int smm = AmiSmmBase(slab);
            if (smm % 0x1000 != 0 || start < 0 || !Matches(entry, start, AmiEntryPattern))
                throw new FormatException(Unknown + " (entry code).");
            int stack = Word(entry, start + 2) * 16, top = stack + Word(entry, start + 7);
            int block = top - AmiStackUsed - 0x100;      // the 960-byte microcode update ends here or above, it must not cross a 4 KB page
            if (stack < smm || top > smm + AmiSaveState || top - stack < MinFree + AmiStackUsed || (block - 960 - 16) / 0x1000 != (top - 0x100) / 0x1000)
                throw new FormatException(Unknown + " (stack).");

            long address = AmiSetup.SectionAddress(slab, AmiRecordSection);
            int dispatcher = Only(code, AmiDispatchPattern), ports = Only(code, AmiPortPattern);
            if (dispatcher < 0 || Word(code, dispatcher + 1) * 16 != address) throw new FormatException(Unknown + " (SMI dispatcher).");
            int port = ports < 0 ? 0 : Word(code, ports + 18);
            if (ports < 0 || new[] { 3, 11, 31, 40, 46 }.Any(i => code[ports + i] != port >> 8)) throw new FormatException(Unknown + " (SMI command port).");
            int acpiOn = AcpiOn(slab, port);
            if (acpiOn < 0) throw new FormatException("the ACPI table doesn't name the SMI command that turns ACPI on.");

            int commands = Only(code, AmiCommandPattern), table = commands < 0 ? 0 : Word(code, commands + 1), length = commands < 0 ? 0 : Word(code, commands + 8);
            if (commands < 0 || table + length > code.Length) throw new FormatException(Unknown + " (SMI command table).");
            foreach (int c in Enumerable.Range(0, length / 2).Select(i => (int)code[table + 2 * i]).Concat(new[] { acpiOn }))
                if (c == SwitchCommand || c == PostCommand || (c & 0xE0) == OneByteCommand)
                    throw new FormatException(string.Format("the BIOS already uses SMI command {0:X2}h, which the handler needs.", c));

            int record = AmiFirstRecord(records, post, address), init = record < 0 ? -1 : Word(records, record + 8);
            if (record < 0) throw new FormatException(Unknown + " (SMI handler records).");
            if (init + 3 > post.Length || post[init] != 0xB0 || post[init + 1] != 1 || post[init + 2] != 0xCB)      // mov al,1; retf
                throw new FormatException(Unknown + " (the first SMI handler is not always on).");

            long end = address + records.Length;
            if (end % 16 != 0) throw new FormatException(Unknown + " (length).");
            long added = end + AmiHeader + Code.Length + AmiCode.Length;
            if (address < smm || added > Math.Min(smm + 0x10000, AmiSetup.SectionLimit(slab, AmiRecordSection)) || (end < smm + AmiSaveStateEnd && added > smm + AmiSaveState))
                throw new FormatException("the SMM memory has no room for the handler.");
            return port;
        }

        private static byte[] PatchAmi(byte[] stock, int port)
        {
            byte[] records = AmiSection(stock, AmiRecordSection);
            long address = AmiSetup.SectionAddress(stock, AmiRecordSection);
            int smm = AmiSmmBase(stock);
            int code = records.Length + AmiHeader, record = AmiFirstRecord(records, AmiSection(stock, AmiPostSection), address);
            var d = new byte[code + Code.Length + AmiCode.Length];
            records.CopyTo(d, 0);
            AmiMark.CopyTo(d, records.Length);
            SetWord(d, records.Length + 4, d.Length - records.Length);
            Code.CopyTo(d, code);
            AmiCode.CopyTo(d, code + Code.Length);
            int origin = (int)(address + code - smm);
            foreach (int i in OriginAt.Concat(AmiOriginAt)) SetWord(d, code + i, Word(d, code + i) + origin);
            foreach (int i in PortAt.Concat(AmiPortAt)) SetWord(d, code + i, Word(d, code + i) + (port & 0xFF00));
            SetWord(d, code + AcpiOnNext, origin + AmiReturn);
            d[code + AmiAcpiOnAt] = (byte)AcpiOn(stock, port);
            Buffer.BlockCopy(d, record + AmiHandlerAt, d, code + AmiNextAt, 4);
            SetWord(d, record + AmiHandlerAt, origin + AmiEntry);
            SetWord(d, record + AmiHandlerAt + 2, smm / 16);
            return AmiSetup.ReplaceSection(stock, AmiRecordSection, d);
        }

        /// <summary>The part without the handler (any version of it), or null if there is none.</summary>
        private static byte[] StripAmi(byte[] slab)
        {
            byte[] records = AmiSection(slab, AmiRecordSection);
            long address = AmiSetup.SectionAddress(slab, AmiRecordSection);
            int smm = AmiSmmBase(slab);
            int record = AmiFirstRecord(records, AmiSection(slab, AmiPostSection), address);
            if (record < 0 || Word(records, record + AmiHandlerAt + 2) != smm / 16) return null;
            for (int p = 0; p + AmiHeader < records.Length; p += 16)
            {
                if (!AmiMark.SequenceEqual(records.Skip(p).Take(4)) || Word(records, p + 4) != records.Length - p) continue;
                // the BIOS's own handler is kept in front of the entry
                int next = smm + Word(records, record + AmiHandlerAt) - AmiEntry + AmiNextAt - (int)address;
                if (next < p || next + 4 > records.Length) return null;
                Buffer.BlockCopy(records, next, records, record + AmiHandlerAt, 4);
                return AmiSetup.ReplaceSection(slab, AmiRecordSection, records.Take(p).ToArray());
            }
            return null;
        }

        /// <summary>The record that POST puts first, one of those in front of "$DEF". -1 if it is not known.</summary>
        private static int AmiFirstRecord(byte[] records, byte[] post, long address)
        {
            int order = Only(post, AmiOrderPattern), first = order < 0 ? -1 : Word(post, order + 2);
            if (first < 0 || first + 4 > post.Length || Word(post, first + 2) * 16 != address) return -1;
            int record = Word(post, first);
            if (record % AmiRecordSize != 0 || record + AmiRecordSize > records.Length) return -1;
            for (int i = 0; i <= record; i += AmiRecordSize)
                if (Encoding.ASCII.GetString(records, i, 4) != "$SMI") return -1;
            return record;
        }

        /// <summary>Where SMM starts: SMBASE + 8000h.</summary>
        private static int AmiSmmBase(byte[] slab) { return (int)AmiSetup.SectionAddress(slab, AmiEntrySection); }

        /// <summary>The SMI command that turns ACPI on, from the ACPI table (FACP) that names the command port. -1 if there is none.</summary>
        private static int AcpiOn(byte[] slab, int port)
        {
            var name = Encoding.ASCII.GetBytes("FACP");
            for (int i = 0; i + 0x35 <= slab.Length; i++)
                if (slab[i] == name[0] && slab[i + 1] == name[1] && slab[i + 2] == name[2] && slab[i + 3] == name[3] && BitConverter.ToInt32(slab, i + 0x30) == port)
                    return slab[i + 0x34] != 0 ? slab[i + 0x34] : -1;
            return -1;
        }

        private static byte[] AmiSection(byte[] slab, string name)
        {
            int start;
            byte[] data = AmiSetup.Section(slab, name, out start);
            if (data == null) throw new FormatException("this image has no " + name + ".");
            return data;
        }

        /// <summary>Where the pattern is, -1 if it isn't there exactly once.</summary>
        private static int Only(byte[] d, string pattern)
        {
            int found = -1;
            for (int i = 0; i < d.Length; i++)
            {
                if (!Matches(d, i, pattern)) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }
    }
}
