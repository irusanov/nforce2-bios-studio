using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Moves an NVDAMC 3.xx Award BPL to another address in F000. The code is linked for one address: 0 on 512 KB boards,
    /// 2000h, 3000h or 4000h on 256 KB ones. Only two kinds of words depend on it, and nothing outside the BPL is used:
    /// near addresses (return addresses of the stackless calls, jump tables, cs: operands, text and table pointers) and
    /// five copies of its data segment.
    ///
    /// The rules below find exactly the words that differ between official BIOSes with the same build at two addresses
    /// (EPoX 3.09 at 0 and 3000h, ASUS 3.04 and 3.09 at 0 and 2000h, Gigabyte 3.02 at 0 and 4000h).
    /// </summary>
    public static class BplRelocate
    {
        // Near addresses in the known builds. Another number means a build these rules were not checked with.
        private static readonly int[] KnownNearCounts = { 52, 58, 60, 70, 78 };
        private const int SegmentCount = 5;
        private const int DispatchEntries = 16;
        private const int SwitchEntries = 9;

        /// <summary>A copy of the BPL that runs at F000:<paramref name="targetBase"/>, or null with the reason.</summary>
        public static byte[] Convert(byte[] bpl, int targetBase, out string error)
        {
            int from = Bpl.LinkBase(bpl, 0, bpl.Length);
            if (from < 0)
            {
                error = "the address it is built for could not be read (only NVDAMC 3.xx Award BPLs can be converted)";
                return null;
            }
            if (targetBase < 0 || (targetBase & 0xFF) != 0 || targetBase + Bpl.AwardAreaSize > 0x10000)
            {
                error = string.Format("F000:{0:X4} is not a valid address for a BPL", targetBase);
                return null;
            }
            SortedSet<int> near, segments;
            if (!FindSites(bpl, from, out near, out segments))
            {
                error = "its address words were not all recognized, it is an unknown build";
                return null;
            }

            var moved = (byte[])bpl.Clone();
            foreach (int at in near) SetWord(moved, at, Word(bpl, at) + targetBase - from);
            foreach (int at in segments) SetWord(moved, at, Word(bpl, at) + (targetBase - from) / 16);

            // The result must read as a BPL for the new address, with the same words
            SortedSet<int> nearAfter, segmentsAfter;
            if (Bpl.LinkBase(moved, 0, moved.Length) != targetBase || !FindSites(moved, targetBase, out nearAfter, out segmentsAfter) ||
                !nearAfter.SetEquals(near) || !segmentsAfter.SetEquals(segments))
            {
                error = "the converted copy did not pass its check";
                return null;
            }
            error = null;
            return moved;
        }

        /// <summary>Offsets of the words that depend on the address; false when they are not those of a known build.</summary>
        internal static bool FindSites(byte[] d, int linkBase, out SortedSet<int> near, out SortedSet<int> segments)
        {
            near = new SortedSet<int>();
            segments = new SortedSet<int>();
            if (d.Length < 0x1000 || d[8] != 0xB8 || !Match(d, 11, 0x8E, 0xD8, 0x8E, 0xC0)) return false;   // mov ax,data / mov ds,ax / mov es,ax

            int dataSegment = Word(d, 9);
            int data = (dataSegment - 0xF000) * 16 - linkBase;      // the code ends where the data starts
            if (data < 0x1000 || data > d.Length - 0x10) return false;

            int dispatch = -1;
            for (int i = 0; i < data; i++)
            {
                // mov ax,data / mov sreg,ax
                if (d[i] == 0xB8 && Word(d, i + 1) == dataSegment && d[i + 3] == 0x8E) segments.Add(i + 1);
                // mov ecx,segment / mov eax,segment / sub
                if (Match(d, i, 0x66, 0xB9) && Match(d, i + 4, 0, 0, 0x66, 0xB8) && Match(d, i + 10, 0, 0, 0x66, 0x2B))
                {
                    segments.Add(i + 2);
                    segments.Add(i + 8);
                }

                int target = Word(d, i + 1) - linkBase;
                // mov bp,return / jmp
                if (d[i] == 0xBD && InCode(target) &&
                    (target == i + 6 && d[i + 3] == 0xE9 || target == i + 5 && d[i + 3] == 0xEB || i < 0x400)) near.Add(i + 1);
                // shl esi,16 / mov si,return / ror esi,16
                if (d[i] == 0xBE && i >= 4 && Match(d, i - 4, 0x66, 0xC1, 0xE6, 0x10) && Match(d, i + 3, 0x66, 0xC1, 0xCE, 0x10)) near.Add(i + 1);
                // cs:[address] and cs:[register + address]
                if (d[i] == 0x2E)
                {
                    int op = d[i + 1] == 0x66 ? i + 2 : i + 1;
                    bool jump = d[op] == 0xFF;
                    if (!TakesAddress(d[op])) continue;
                    if (d[op] == 0x0F) op++;
                    int modrm = d[op + 1], address = Word(d, op + 2) - linkBase;
                    if (((modrm & 0xC7) != 0x06 && (modrm & 0xC0) != 0x80) || !InCode(address)) continue;
                    near.Add(op + 2);
                    if (jump) dispatch = address;
                }
            }

            // jump table of the register script interpreter
            if (dispatch < 0 || dispatch + 2 * DispatchEntries > d.Length) return false;
            for (int n = 0; n < DispatchEntries; n++)
            {
                int target = Word(d, dispatch + 2 * n) - linkBase;
                if (target <= 0x100 || target >= 0x700) return false;
                near.Add(dispatch + 2 * n);
            }

            // the C part: pointers to texts and tables between the code and the data segment
            for (int i = 0x700; i < data; i++)
            {
                int value = Word(d, i + 1) - linkBase;
                bool table = value > 0x2000 && value < data;
                if (d[i] == 0xBF && table && Match(d, i - 3, 0x55, 0x8B, 0xEC)) near.Add(i + 1);
                if (d[i] == 0xBE && table && (d[i - 1] == 0x56 || d[i - 1] == 0x1E || Match(d, i - 2, 0x8E, 0xD8) || Match(d, i - 2, 0x0E, 0x1F))) near.Add(i + 1);
                if (d[i] == 0xBE && value > 0x1000 && value < data && Match(d, i - 3, 0x1A, 0x8B, 0xEC)) near.Add(i + 1);

                int second = Word(d, i + 2) - linkBase, third = Word(d, i + 3) - linkBase;
                if (Match(d, i, 0x81, 0xFE) && second > 0x1000 && second < data) near.Add(i + 2);                                   // cmp si,end of table
                if (Match(d, i, 0xC7, 0x46) && third > 0x1000 && third < data && (Match(d, i + 5, 0xC7, 0x46) || Match(d, i + 5, 0x83, 0xC6)))
                    near.Add(i + 3);                                                                                               // mov [bp+x],table
                if (Match(d, i, 0x2E, 0x8B, 0x9F) && Match(d, i - 2, 0xD1, 0xE3))                                                 // shl bx,1 / mov bx,cs:[bx+table]
                    for (int n = 0; n < SwitchEntries; n++)
                    {
                        int target = third + 2 * n + 2 <= data && third > 0 ? Word(d, third + 2 * n) - linkBase : 0;
                        if (target <= 0x1000 || target >= third + 0x200) return false;
                        near.Add(third + 2 * n);
                    }
            }
            return segments.Count == SegmentCount && KnownNearCounts.Contains(near.Count);
        }

        private static bool InCode(int address)
        {
            return address >= 0x10 && address < Bpl.AwardAreaSize;
        }

        private static bool TakesAddress(byte op)
        {
            return op >= 0xD8 && op <= 0xDF || op == 0x03 || op == 0x0F || op == 0x2B || op == 0x3B || op == 0x80 || op == 0x83 ||
                op == 0x8A || op == 0x8B || op == 0x8D || op == 0xA1 || op == 0xF7 || op == 0xFF;
        }

        private static bool Match(byte[] d, int at, params byte[] bytes)
        {
            if (at < 0 || at + bytes.Length > d.Length) return false;
            for (int i = 0; i < bytes.Length; i++)
                if (d[at + i] != bytes[i]) return false;
            return true;
        }

        private static int Word(byte[] d, int at)
        {
            return d[at] | d[at + 1] << 8;
        }

        private static void SetWord(byte[] d, int at, int value)
        {
            d[at] = (byte)value;
            d[at + 1] = (byte)(value >> 8);
        }
    }
}
