using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Every nForce2 board can set the CPU's multiplier pins from the BIOS's own multiplier item. A locked CPU ignores them, but the
    /// northbridge also seems to start from them: an AN7 stopped at POST code F1 (memory initialization) once they differed from
    /// the CPU's real multiplier. So the multiplier patch keeps the pins at the CPU's own multiplier when it takes over that item.
    /// Each board family does it in its own way, so each has its own short patch, found by the code around it:
    ///   Abit AN7: awardext.rom sends the item to uGuru (commands 4Ch and 09h). The function returns at once (first byte pushaw -> ret).
    ///   Abit NF7: awardext.rom puts the item's FID into [bp+315h], which goes to the clock chip. It now puts the startup FID there.
    ///   Abit, both: a "CPU Operating Speed" whose MHz differ from the measured ones makes the BIOS fall back to safe settings.
    ///   ASUS: the boot block sets the pins if "CPU Frequency Multiple Setting" is Menu. It now always takes the Auto way.
    ///   MSI, EPoX: the boot block sets them unless the item is Default. It now always takes the Default way.
    ///   DFI: the system BIOS passes the item to the boot block in CMOS A5h. It now always passes Default.
    /// The Auto and Default ways also release pins that an earlier start had set.
    /// </summary>
    public static class MultiplierPins
    {
        private const int Any = -1;
        private enum Where { System, Extension, Boot }

        private sealed class Edit
        {
            public readonly Where Module;
            /// <summary>The code around the edit, Any = not compared. The edited bytes themselves are compared with Stock and Kept.</summary>
            public readonly int[] Code;
            public readonly int At;
            public readonly byte[] Stock, Kept;
            /// <summary>The code can be there this many times. Then every copy is edited.</summary>
            public readonly int Copies;

            public Edit(Where module, string code, int at, string stock, string kept, int copies = 1)
            {
                Copies = copies;
                Module = module;
                Code = code.Split(' ').Select(x => x == "??" ? Any : Convert.ToInt32(x, 16)).ToArray();
                At = at;
                Stock = Bytes(stock);
                Kept = Bytes(kept);
            }

            private static byte[] Bytes(string hex) { return hex.Split(' ').Select(x => Convert.ToByte(x, 16)).ToArray(); }

            private bool Matches(byte[] data, int p, byte[] edited)
            {
                for (int i = 0; i < Code.Length; i++)
                {
                    int want = i >= At && i < At + edited.Length ? edited[i - At] : Code[i];
                    if (want != Any && data[p + i] != want) return false;
                }
                return true;
            }

            /// <summary>Offsets of the edited bytes, none if the code is missing or there too often. kept = all of them have the changed code.</summary>
            public List<int> Find(byte[] data, out bool kept)
            {
                var found = new List<int>();
                kept = true;
                // The boot block is in the last 64 KB
                for (int p = Module == Where.Boot && data != null ? Math.Max(0, data.Length - 0x10000) : 0; data != null && p + Code.Length <= data.Length; p++)
                {
                    bool now = Matches(data, p, Kept);
                    if (!now && !Matches(data, p, Stock)) continue;
                    found.Add(p + At);
                    kept &= now;
                }
                if (found.Count > Copies) found.Clear();
                kept &= found.Count > 0;
                return found;
            }
        }

        private sealed class Board
        {
            /// <summary>The item has no option that leaves the CPU alone (Abit).</summary>
            public bool NoDefault;
            /// <summary>MSI K7N2: only the boot block reads the item, four CMOS bits (MultiplierListMsi).</summary>
            public bool Msi;
            public Edit[] Edits;
        }

        // cmp al,0 / je / call compare / je same / mov ax,F000h / mov ds,ax / or byte [bp+3xxh],1
        private static readonly Edit AbitCheck = new Edit(Where.Extension, "0C 00 74 1A E8 ?? ?? 74 15 B8 00 F0 8E D8 80 8E ?? 03 01", 7, "74", "EB");

        private const string AbitItem = "8A 46 38 B4 F8 E8 ?? ?? 50 66 B8 01 00 00 00 0F A2 24 F0 3C 50 77 11 58 3C 10 75 04 B0 0F EB 09 3C 12 75 05 B0 10 EB 01 58 50 3C 0F";

        private static readonly Board[] Boards =
        {
            // AN7 BIOS 19: pushaw / mov eax,1 / cpuid / cmp ax,681h / jne / mov al,[bp+38h]
            new Board { NoDefault = true, Edits = new[] { new Edit(Where.Extension, "60 66 B8 01 00 00 00 0F A2 3D 81 06 75 ?? 8A 46 38", 0, "60", "C3"), AbitCheck } },
            // AN7 up to BIOS 18: pushaw / mov al,[bp+38h]
            new Board { NoDefault = true, Edits = new[] { new Edit(Where.Extension, "60 " + AbitItem + " B6 10", 0, "60", "C3"), AbitCheck } },
            // NF7: mov ecx,C0010015h / rdmsr / shr eax,16 / and al,8 / shl al,3 / and ah,0Fh / or al,ah / mov ah,[bp+315h] / and ah,B0h / or al,ah / mov [bp+315h],al / ret
            new Board { NoDefault = true, Edits = new[] { new Edit(Where.Extension, AbitItem + " B4 40 77 02 32 E4 8A 86 15 03 24 BF 0A C4 88 86 15 03 58 8D 36", 8,
                "50 66 B8 01 00 00 00 0F A2 24 F0 3C 50 77 11 58 3C 10 75 04 B0 0F EB 09 3C 12 75 05 B0 10 EB 01 58 50 3C 0F",
                "66 B9 15 00 01 C0 0F 32 66 C1 E8 10 24 08 C0 E0 03 80 E4 0F 0A C4 8A A6 15 03 80 E4 B0 0A C4 88 86 15 03 C3"), AbitCheck } },
            // ASUS: CMOS 55h / test al,10h / jne menu / clock chip 6Eh register 2. Older A7N8X and A7N8X-X BIOSes (up to 1005) have it twice
            new Board { Edits = new[] { new Edit(Where.Boot, "B0 55 BC ?? ?? E9 ?? ?? ?? ?? A8 10 75 53 B3 6E B0 02 BF", 12, "75 53", "90 90", 2) } },
            // MSI: and ax,0Fh / je default / mov si,table. The K7N2 Delta-L has it twice
            new Board { Msi = true, Edits = new[] { new Edit(Where.Boot, "83 E0 0F 74 65 BE ?? ?? 03 F0 2E 8A 24 B3 36 B0 24", 3, "74", "EB", 2) } },
            // EPoX: cmp al,0 / jne set / stc / jmp si
            new Board { Edits = new[] { new Edit(Where.Boot, "24 3F D2 E8 3C 00 75 03 F9 FF E6 66 B8 01 00 00 00 0F A2", 6, "75 03", "90 90") } },
            // DFI: mov si,item / call read / movzx bx,al -> xor bx,bx / mov si,table / mov ah,cs:[bx+si] / mov al,A5h
            new Board { Edits = new[] { new Edit(Where.System, "BE ?? ?? E8 ?? ?? 0F B6 D8 BE ?? ?? 2E 8A 20 B0 A5 0E 68", 6, "0F B6 D8", "33 DB 90") } }
        };

        private static byte[] Data(Edit edit, byte[] sys, byte[] ext, byte[] image)
        {
            return edit.Module == Where.System ? sys : edit.Module == Where.Extension ? ext : image;
        }

        private static Board Find(byte[] sys, byte[] ext, byte[] image)
        {
            bool kept;
            return Boards.FirstOrDefault(b => b.Edits.All(e => e.Find(Data(e, sys, ext, image), out kept).Count > 0));
        }

        /// <summary>The code that sets the pins is known. sys, ext = the system BIOS and awardext.rom, image = the whole image (for the boot block).</summary>
        public static bool Supported(byte[] sys, byte[] ext, byte[] image) { return Find(sys, ext, image) != null; }

        /// <summary>The BIOS's own item has no "Default" or "Auto": the CPU always runs at what it is set to.</summary>
        public static bool NoDefault(byte[] sys, byte[] ext, byte[] image)
        {
            var board = Find(sys, ext, image);
            return board != null && board.NoDefault;
        }

        /// <summary>The code of the MSI K7N2 boards.</summary>
        internal static bool IsMsi(byte[] sys, byte[] ext, byte[] image)
        {
            var board = Find(sys, ext, image);
            return board != null && board.Msi;
        }

        /// <summary>The BIOS leaves the pins at the CPU's own multiplier.</summary>
        public static bool Kept(byte[] sys, byte[] ext, byte[] image)
        {
            var board = Find(sys, ext, image);
            if (board == null) return false;
            foreach (var edit in board.Edits)
            {
                bool kept;
                edit.Find(Data(edit, sys, ext, image), out kept);
                if (!kept) return false;
            }
            return true;
        }

        /// <summary>Changes the copies given in place; keep = false puts the BIOS's own code back. Does nothing on other BIOSes.</summary>
        public static void Set(byte[] sys, byte[] ext, byte[] image, bool keep)
        {
            var board = Find(sys, ext, image);
            if (board == null)
            {
                if (keep) throw new InvalidOperationException("The code that sets the CPU's multiplier pins was not found in this BIOS.");
                return;
            }
            foreach (var edit in board.Edits)
            {
                bool kept;
                byte[] data = Data(edit, sys, ext, image);
                foreach (int at in edit.Find(data, out kept)) (keep ? edit.Kept : edit.Stock).CopyTo(data, at);
            }
        }
    }
}
