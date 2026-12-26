using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The CMOS defaults of an AMIBIOS 8 image: two tables with a byte for each CMOS index from 10h up. The one in RUN_CSEG is
    /// the fail-safe set POST loads when the battery or checksum is bad, the one in POST_CSEG the optimal set of setup's
    /// "Load Optimal Defaults" (function 4000:08B6h, DI = 0 or 1).
    ///
    /// RUN_CSEG: "$SDS", at 0Ah the last index of the table (word), at 0Ch the indexes no checksum covers and no defaults are
    /// loaded for (words, 0 ends), the fields counted in bytes instead of bits (words, 0 ends: the two passwords), the table,
    /// then the last index again and the last index that counts. POST_CSEG: "$SDSPOST", a count, a byte, the table.
    /// </summary>
    public sealed partial class AmiSetup
    {
        private sealed class DefaultTables
        {
            public int FailSafe, Optimal;  // offset of the byte for CMOS index 10h in the SLAB part
            public int Last;               // last index defaults are loaded for
            public int LastAt, TableLast;  // the word that says so, and how far the tables go
            public HashSet<int> OutsideChecksum = new HashSet<int>();
            public HashSet<int> ByteFields = new HashSet<int>();
        }

        private const int FirstDefault = 0x10;
        /// <summary>More indexes POST loads no defaults for (a list in its code): memory sizes and the day of the alarm.</summary>
        private static readonly int[] NoDefaults = { 0x15, 0x16, 0x17, 0x18, 0x30, 0x31, 0x7F };

        private DefaultTables defaults;
        /// <summary>Why the defaults can't be shown, null when they can.</summary>
        public string DefaultsProblem { get; private set; }

        private void ReadDefaults()
        {
            try { defaults = FindDefaults(slabData); }
            catch (FormatException ex) { DefaultsProblem = ex.Message; return; }
            catch (IndexOutOfRangeException) { DefaultsProblem = "The tables of defaults run past the end of their section."; return; }

            foreach (var item in Items.Where(HasDefault))
            {
                item.OptimalDefault = ReadDefault(slabData, defaults.Optimal, item.Fields[0]);
                item.FailSafeDefault = ReadDefault(slabData, defaults.FailSafe, item.Fields[0]);
            }
            // tables read at a wrong place give values setup has no option for
            var wrong = Items.FirstOrDefault(i => i.OptimalDefault != null && (Bad(i, i.OptimalDefault.Value) || Bad(i, i.FailSafeDefault.Value)));
            if (wrong != null)
            {
                foreach (var item in Items) item.OptimalDefault = item.FailSafeDefault = null;
                defaults = null;
                DefaultsProblem = "The tables of defaults don't fit the options of " + wrong.Name.Trim() + ".";
                return;
            }
            foreach (var item in Items.Where(i => i.Kind == AmiItemKind.Password))
            {
                int field = Word(code, item.Offset + 3);
                if (defaults.ByteFields.Contains(field)) item.Fields.Add(new KeyValuePair<int, int>(field & 0xFFF, 8 * (field >> 12)));
            }
        }

        private static bool Bad(AmiSetupItem item, int value) { return item.Options.Count > 0 && value >= item.Options.Count; }

        private bool HasDefault(AmiSetupItem item)
        {
            if (item.Kind != AmiItemKind.Options && item.Kind != AmiItemKind.Number) return false;
            return item.CmosBytes().All(c => c.Key >= FirstDefault && c.Key <= defaults.Last && !NoDefaults.Contains(c.Key) && !defaults.OutsideChecksum.Contains(c.Key));
        }

        private static DefaultTables FindDefaults(byte[] slab)
        {
            var tables = new DefaultTables();
            int runStart, postStart;
            byte[] run = Section(slab, "RUN_CSEG", out runStart), post = Section(slab, "POST_CSEG", out postStart);
            int s = IndexOf(run, Encoding.ASCII.GetBytes("$SDS"), 0, run.Length), q = IndexOf(post, Encoding.ASCII.GetBytes("$SDSPOST"), 0, post.Length);
            if (s < 0 || q < 0) throw new FormatException("No tables of defaults ($SDS).");

            int end = Word(run, s + 0x0A), p = s + 0x0C;
            for (; Word(run, p) != 0; p += 2) tables.OutsideChecksum.Add(Word(run, p));
            for (p += 2; Word(run, p) != 0; p += 2) tables.ByteFields.Add(Word(run, p));
            p += 2;
            int after = p + end - FirstDefault + 1, count = Word(post, q + 8);
            if (end < FirstDefault || end > 0xFF || Word(run, after) != end || Word(run, after + 2) > end || Word(run, after + 4) != end ||
                q + 0x0B + end - FirstDefault >= post.Length) throw new FormatException("Tables of defaults not recognized ($SDS).");
            tables.FailSafe = runStart + p;
            tables.Optimal = postStart + q + 0x0B;
            tables.Last = Math.Min(Word(run, after + 2), count - 1);
            tables.LastAt = runStart + after + 2;
            tables.TableLast = Math.Min(end, count - 1);
            return tables;
        }

        private static int ReadDefault(byte[] slab, int table, KeyValuePair<int, int> field)
        {
            int value = 0;
            for (int i = 0; i < field.Value; i++)
            {
                int bit = field.Key + i;
                if ((slab[table + (bit >> 3) - FirstDefault] & 1 << (bit & 7)) != 0) value |= 1 << i;
            }
            return value;
        }

        /// <summary>The last CMOS index with a default, 0 when unknown.</summary>
        public int LastDefault { get { return defaults == null ? 0 : defaults.Last; } }

        /// <summary>Puts a set of defaults into a copy of CMOS, as the BIOS does.</summary>
        public void CopyDefaults(byte[] cmos, bool optimal)
        {
            if (defaults != null) Buffer.BlockCopy(slabData, optimal ? defaults.Optimal : defaults.FailSafe, cmos, FirstDefault, defaults.Last - FirstDefault + 1);
        }

        /// <summary>New defaults for an item (null = keep).</summary>
        public AmiSetupEdit SetDefaults(AmiSetupItem item, int? optimal, int? failSafe)
        {
            if (item.OptimalDefault == null) throw new InvalidOperationException(DefaultsProblem ?? "The BIOS loads no defaults for the CMOS bits of this item.");
            var edit = new AmiSetupEdit { Slab = (byte[])slabData.Clone(), Language = languageData };
            Action<int?, int, int, string> set = (now, was, table, what) =>
            {
                if (now == null || now == was) return;
                int width = item.Fields[0].Value;
                bool valid = now >= 0 && now < 1 << width;
                if (item.Kind == AmiItemKind.Number) valid &= now >= item.Min && now <= item.Max;
                if (item.Options.Count > 0) valid &= now < item.Options.Count && item.Options[Math.Min(now.Value, item.Options.Count - 1)] != HiddenOption;
                if (!valid) throw new InvalidOperationException(string.Format("{0} is not a value {1} can have.", now, item.Name.Trim()));
                for (int i = 0; i < width; i++)
                {
                    int bit = item.Fields[0].Key + i, at = table + (bit >> 3) - FirstDefault, mask = 1 << (bit & 7);
                    edit.Slab[at] = (byte)((now.Value & 1 << i) != 0 ? edit.Slab[at] | mask : edit.Slab[at] & ~mask);
                }
                edit.Changes.Add(string.Format("{0} default {1} -> {2}", what, item.ValueText(was), item.ValueText(now.Value)));
            };
            set(optimal, item.OptimalDefault.Value, defaults.Optimal, "optimal");
            set(failSafe, item.FailSafeDefault.Value, defaults.FailSafe, "fail-safe");
            if (edit.Changes.Count == 0) return edit;

            var after = Parse(edit.Slab, edit.Language);
            bool same = after.Items.Count == Items.Count;
            for (int i = 0; same && i < Items.Count; i++)
            {
                bool mine = Items[i] == item;
                same = after.Items[i].OptimalDefault == (mine ? optimal ?? item.OptimalDefault : Items[i].OptimalDefault) &&
                    after.Items[i].FailSafeDefault == (mine ? failSafe ?? item.FailSafeDefault : Items[i].FailSafeDefault);
            }
            if (!same) throw new InvalidOperationException("The changed defaults did not read back correctly. Nothing was changed.");
            return edit;
        }
    }
}
