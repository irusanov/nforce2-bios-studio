using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The items the BIOS hides at every start. A step of POST calls Award's DisableSetupItems, which walks a list of item records
    /// in awardext.rom and sets flag 0008h (hidden) in the shadow copy of each, so a board doesn't show them although their records
    /// say it should. The list ends with a zero word. An item is kept visible by moving its word behind that zero: POST stops in
    /// front of it, and the word stays there to put the item back. The list and its zero take the same room either way.
    /// Known on NF7 and AN7. DFI has such a list too, but goes through it only when the monitor chip doesn't answer: not a list of
    /// items that are always hidden, so it is not taken for one.
    /// </summary>
    public sealed class BootHiddenItems
    {
        private const int F = 0x10000, RecordSize = 25, MaxItems = 64;

        /// <summary>Address of the list in awardext.rom.</summary>
        private int at;
        /// <summary>Records POST hides, in the order of the list.</summary>
        public List<int> Hidden { get; } = new List<int>();
        /// <summary>Records from the list that are kept visible.</summary>
        public List<int> Visible { get; } = new List<int>();

        private BootHiddenItems() { }

        /// <summary>The list of this image, or null when it has none that is known.</summary>
        public static BootHiddenItems Find(byte[] sys, byte[] ext)
        {
            if (sys == null || ext == null || sys.Length < 2 * F) return null;
            BootHiddenItems found = null;
            // push es / push bx / push F000h / pop es / call / next: mov bx,[si] / or bx,bx / jz / or word es:[bx],8 / inc si / inc si / loop
            int[] routine = { 0x06, 0x53, 0x68, 0x00, 0xF0, 0x07, 0xE8, -1, -1, 0x8B, 0x1C, 0x0B, 0xDB, 0x74, -1, 0x26, 0x83, 0x0F, 0x08, 0x46, 0x46, 0xE2 };
            for (int r = F; (r = AwardSetupScreen.Find(sys, routine, r, 2 * F)) >= 0; r++)
            {
                // push ds / push cs / pop ds / mov si,list / call far F000:routine / pop ds / ret, and the list
                int[] call = { 0x1E, 0x0E, 0x1F, 0xBE, -1, -1, 0x9A, r & 0xFF, (r >> 8) & 0xFF, 0x00, 0xF0, 0x1F, 0xC3 };
                for (int c = 0; (c = AwardSetupScreen.Find(ext, call, c, Math.Min(ext.Length, F))) >= 0; c++)
                {
                    int list = ext[c + 4] | ext[c + 5] << 8;
                    // the POST step: pusha / push cs / push return / push routine / jmp far
                    int[] step = { 0x60, 0x0E, 0x68, -1, -1, 0x68, c & 0xFF, c >> 8, 0xEA };
                    if (list != c + call.Length || AwardSetupScreen.Find(sys, step, 0, F) < 0) continue;
                    if (found != null) return null;
                    found = new BootHiddenItems { at = list };
                }
            }
            return found != null && found.Read(ext, sys) ? found : null;
        }

        private bool Read(byte[] ext, byte[] sys)
        {
            var records = new HashSet<int>();
            foreach (var range in AwardSetup.Parse(sys, null).Ranges)
                for (int o = range.Key; o + RecordSize <= range.Value; o += RecordSize) records.Add(o);
            int p = at;
            for (; ; p += 2)
            {
                if (p + 2 > ext.Length || p + 2 > F || Hidden.Count > MaxItems) return false;
                int word = ext[p] | ext[p + 1] << 8;
                if (word == 0) break;
                if (!records.Contains(word)) return false;
                Hidden.Add(word);
            }
            for (p += 2; p + 2 <= ext.Length && p + 2 <= F && Hidden.Count + Visible.Count < MaxItems; p += 2)
            {
                int word = ext[p] | ext[p + 1] << 8;
                if (!records.Contains(word) || Hidden.Contains(word) || Visible.Contains(word)) break;
                Visible.Add(word);
            }
            return true;
        }

        /// <summary>Keeps items of the list visible, or lets POST hide them again. Changes awardext.rom, not its size.</summary>
        public static void Set(byte[] sys, byte[] ext, ICollection<int> offsets, bool visible)
        {
            var list = Find(sys, ext);
            if (list == null) throw new InvalidOperationException("The list of items this BIOS hides at boot was not found.");
            int other = offsets.FirstOrDefault(o => !list.Hidden.Contains(o) && !list.Visible.Contains(o));
            if (other != 0) throw new InvalidOperationException(string.Format("F000:{0:X4} is not on the list of items this BIOS hides at boot.", other));
            var from = visible ? list.Hidden : list.Visible;
            var to = visible ? list.Visible : list.Hidden;
            var move = from.Where(offsets.Contains).ToList();
            from.RemoveAll(move.Contains);
            to.AddRange(move);
            int p = list.at;
            foreach (int word in list.Hidden.Concat(new[] { 0 }).Concat(list.Visible))
            {
                ext[p++] = (byte)word;
                ext[p++] = (byte)(word >> 8);
            }
            var check = Find(sys, ext);
            if (check == null || !check.Hidden.SequenceEqual(list.Hidden) || !check.Visible.SequenceEqual(list.Visible))
                throw new InvalidOperationException("The changed list could not be read back.");
        }
    }
}
