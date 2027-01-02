namespace NF2BiosTool.Core
{
    /// <summary>
    /// The BIOS's own flash read routine in the F000 half of the system module. ES:DI = target, ESI = source with FFFFh in the
    /// upper half, ECX = count; called through the E000:8000 gate. Award changed its arguments between BIOSes:
    ///  - ABIT, DFI, MSI...: ESI bits 0-3 = the 64 KB bank (7 = the top one of 512 KB), ECX = bytes;
    ///  - EPoX and Gigabyte 512 KB: the same bank code, ECX = dwords;
    ///  - MSI K7N2 Delta2, ASUS A7N8X, most Gigabyte: the bank code only for DI below 1000h (see BankedOnlyBelow1000);
    ///  - 256 KB images: ESI is the plain address, ECX = dwords (EPoX, Shuttle, Gigabyte 7N400-L1, MSI 5.0) or bytes (ASUS, ECS, other MSI 5.x).
    /// Found by its own code, not by its callers: those differ from board to board.
    /// </summary>
    internal sealed class FlashReader
    {
        /// <summary>F000 offset of the routine.</summary>
        public int Address { get; private set; }
        /// <summary>ECX counts dwords instead of bytes.</summary>
        public bool Dwords { get; private set; }
        /// <summary>ESI bits 0-3 are the bank; otherwise they are part of the address.</summary>
        public bool Banked { get; private set; }

        /// <summary>The first form, the only one the ROMSIP profile hook can call.</summary>
        public bool Common { get { return Banked && !Dwords; } }

        /// <summary>The routine by its own code, else by the call in the ROMSIP check (MSI, ASUS: more code, the same arguments). Null = none.</summary>
        public static FlashReader Detect(byte[] sys, byte[] image)
        {
            var found = Find(sys);
            if (found != null) return found;
            int called = RomsipProfiles.Detect(sys, image).ReadFn;
            return called > 0 ? new FlashReader { Address = called, Banked = true } : null;
        }

        /// <summary>
        /// MSI K7N2 Delta2 and ASUS A7N8X: "mov eax,edi / and eax,0F000h / jnz" skips the bank step, so with DI at 1000h or above ESI is the
        /// plain address and its bits 0-3 are part of it. Callers of a <see cref="Common"/> reader have to keep DI below that.
        /// </summary>
        public static bool BankedOnlyBelow1000(byte[] sys, int address)
        {
            int[] test = { 0x66, 0x8B, 0xC7, 0x66, 0x25, 0x00, 0xF0, 0x00, 0x00, 0x66, 0x83, 0xF8, 0x00, 0x66, 0x58, 0x0F, 0x85 };
            for (int i = 0x10000 + address; i < 0x10000 + address + 0x60 && i + test.Length <= sys.Length; i++)
                if (Match(sys, i, test)) return true;
            return false;
        }

        // push eax / mov eax,esi / and eax,FFFF0000h / pop eax / jz / push ds / push es / pushad / push es / push cs / push ret / push / jmp gate
        private static readonly int[] Start =
        {
            0x66, 0x50, 0x66, 0x8B, 0xC6, 0x66, 0x25, 0x00, 0x00, 0xFF, 0xFF, 0x66, 0x58, 0x0F, 0x84, -1, -1, 0x1E, 0x06, 0x66, 0x60,
            0x06, 0x0E, 0x68, -1, -1, 0x68, -1, -1, 0xEA, -1, -1, -1, -1
        };
        // xor eax,eax / pop ax / shl eax,4
        private static readonly int[] Target = { 0x66, 0x33, 0xC0, 0x58, 0x66, 0xC1, 0xE0, 0x04 };
        // movzx ebx,si / and esi,FFF0h / or esi,FFF80000h / and ebx,0Fh / shl ebx,10h / add esi,ebx
        private static readonly int[] Bank =
        {
            0x66, 0x0F, 0xB7, 0xDE, 0x66, 0x81, 0xE6, 0xF0, 0xFF, 0x00, 0x00, 0x66, 0x81, 0xCE, 0x00, 0x00, 0xF8, 0xFF,
            0x66, 0x83, 0xE3, 0x0F, 0x66, 0xC1, 0xE3, 0x10, 0x66, 0x03, 0xF3
        };
        // movzx ecx,cx (Gigabyte, in front of the bank step)
        private static readonly int[] WordCount = { 0x66, 0x0F, 0xB7, 0xC9 };
        // push eax / mov eax,edi / and eax,0F000h / cmp eax,0 / pop eax / jnz over the bank step
        private static readonly int[] LowOnly =
        {
            0x66, 0x50, 0x66, 0x8B, 0xC7, 0x66, 0x25, 0x00, 0xF0, 0x00, 0x00, 0x66, 0x83, 0xF8, 0x00, 0x66, 0x58, 0x0F, 0x85, 0x1D, 0x00
        };
        // movzx ecx,cx / and esi,FFFFh / or esi,FFFF0000h
        private static readonly int[] Plain = { 0x66, 0x0F, 0xB7, 0xC9, 0x66, 0x81, 0xE6, 0xFF, 0xFF, 0x00, 0x00, 0x66, 0x81, 0xCE, 0x00, 0x00, 0xFF, 0xFF };
        // push di / xor edi,edi / pop di / add edi,eax / xor ax,ax / mov ds,ax / mov es,ax
        private static readonly int[] Segments = { 0x57, 0x66, 0x33, 0xFF, 0x5F, 0x66, 0x03, 0xF8, 0x33, 0xC0, 0x8E, 0xD8, 0x8E, 0xC0 };
        private static readonly int[] ToDwords = { 0x66, 0xC1, 0xE9, 0x02 };
        // add ecx,3 / and ecx,FFFFFFFCh, in front of that on MSI 5.7 and newer, K7N2 Delta2
        private static readonly int[] RoundUp = { 0x66, 0x83, 0xC1, 0x03, 0x66, 0x83, 0xE1, 0xFC };
        // rep movsd (32-bit addresses) / clc / popad / pop es / pop ds / ret
        private static readonly int[] End = { 0x67, 0xF3, 0x66, 0xA5, 0xF8, 0x66, 0x61, 0x07, 0x1F, 0xC3 };

        /// <summary>The routine of this 128 KB system module; null when it is missing, there twice, or different in any instruction.</summary>
        public static FlashReader Find(byte[] sys)
        {
            if (sys == null || sys.Length < 0x20000) return null;
            FlashReader found = null;
            for (int i = 0x10000; i < 0x1FF00; i++)
            {
                if (sys[i] != 0x66 || !Match(sys, i, Start)) continue;
                var one = Read(sys, i);
                if (one == null) continue;
                if (found != null) return null;
                found = one;
            }
            return found;
        }

        private static FlashReader Read(byte[] sys, int at)
        {
            int p = at + Start.Length;
            // the gate comes back right behind its jump
            if ((sys[at + 24] | sys[at + 25] << 8) != (p & 0xFFFF)) return null;
            if (!Skip(sys, ref p, Target)) return null;
            bool banked = !Skip(sys, ref p, Plain);
            if (banked)
            {
                Skip(sys, ref p, WordCount);
                Skip(sys, ref p, LowOnly);
                if (!Skip(sys, ref p, Bank)) return null;
            }
            if (!Skip(sys, ref p, Segments)) return null;
            bool rounded = Skip(sys, ref p, RoundUp), bytes = Skip(sys, ref p, ToDwords);
            if (rounded && !bytes) return null;
            return Match(sys, p, End) ? new FlashReader { Address = at & 0xFFFF, Dwords = !bytes, Banked = banked } : null;
        }

        /// <summary>ESI for an address in the top 64 KB of the flash chip.</summary>
        public uint Source(int offset)
        {
            return 0xFFFF0000u | (uint)(offset & 0xFFF0) | (Banked ? 7u : 0u);
        }

        /// <summary>ECX for this many bytes.</summary>
        public int Count(int bytes) { return Dwords ? bytes / 4 : bytes; }

        private static bool Skip(byte[] d, ref int p, int[] pattern)
        {
            if (!Match(d, p, pattern)) return false;
            p += pattern.Length;
            return true;
        }

        private static bool Match(byte[] d, int at, int[] pattern)
        {
            if (at + pattern.Length > d.Length) return false;
            for (int i = 0; i < pattern.Length; i++) if (pattern[i] >= 0 && d[at + i] != pattern[i]) return false;
            return true;
        }
    }
}
