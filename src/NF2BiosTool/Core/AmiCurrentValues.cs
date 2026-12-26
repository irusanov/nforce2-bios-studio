using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The value the chipset runs with beside a setting on an AMI setup page, as "(8)" just left of the setting's own value.
    ///
    /// The code (Tests/AmiCurrentValues.asm) and its list go behind the Setup Client (part 04h). POST loads that part into memory it
    /// allocates by the part's size, so it can grow. The client draws the frame of every setting with one function, which it finds in
    /// a table; the table points to the code here, which calls that function first. An entry of the list belongs to the setting with
    /// the same CMOS field, and holds the register or the place in the ROMSIP table, and texts for its values, as on Award (LiveValues).
    /// </summary>
    public static partial class AmiCurrentValues
    {
        private const int PreviewAt = 5, SizeAt = 6, OldAt = 8, DrawAt = 10, PosAt = 12, PutAt = 14, ColorAt = 16, ListAt = 18, EntrySize = 12;
        private const byte Version = 1;
        private static readonly byte[] Mark = Encoding.ASCII.GetBytes("$NFV");
        private const string Unknown = "the setup program of this BIOS is not known.";

        internal sealed class ShownValue
        {
            /// <summary>First CMOS bit and, from bit 12 on, the number of bits: as in the setup item.</summary>
            public int Field;
            public LiveLine Line;
        }

        /// <summary>Why this setup program can't show current values, null when it can.</summary>
        internal static string Problem(byte[] client)
        {
            try { Find(Remove(client)); return null; }
            catch (FormatException ex) { return ex.Message; }
            catch (IndexOutOfRangeException) { return Unknown; }
        }

        private static int Start(byte[] client)
        {
            for (int p = 0; p + Code.Length <= client.Length; p += 16)
                if (Mark.SequenceEqual(client.Skip(p).Take(4)) && p + Word(client, p + SizeAt) == client.Length)
                {
                    if (client[p + 4] != Version) throw new FormatException("the current values were made by another version of this tool.");
                    return p;
                }
            return -1;
        }

        /// <summary>The CMOS fields of the settings that show their current value.</summary>
        internal static List<int> Read(byte[] client)
        {
            var fields = new List<int>();
            int start = Start(client);
            if (start < 0) return fields;
            for (int p = Word(client, start + ListAt); Word(client, p) != 0; p += EntrySize) fields.Add(Word(client, p));
            return fields;
        }

        /// <summary>The setup program as the BIOS had it.</summary>
        internal static byte[] Remove(byte[] client)
        {
            int start = Start(client);
            if (start < 0) return client;
            var r = client.Take(Word(client, start + OldAt)).ToArray();
            Put(r, Only(r, Table(start + Entry)) + 1, Word(client, start + DrawAt));
            return r;
        }

        /// <summary>The setup program that shows exactly these values.</summary>
        internal static byte[] Apply(byte[] client, IList<ShownValue> entries)
        {
            var old = Remove(client);
            if (entries.Count == 0) return old;
            var places = Find(old);
            int start = old.Length + 15 & ~15;
            var part = new List<byte>(Code);
            foreach (int at in Fixups)
            {
                int value = part[at] + (part[at + 1] << 8) + start;
                part[at] = (byte)value;
                part[at + 1] = (byte)(value >> 8);
            }
            int list = part.Count, next = list + EntrySize * entries.Count + 2;
            var labels = new List<byte>();
            var known = new Dictionary<string, int>();
            foreach (var entry in entries)
            {
                int text = 0;
                if ((entry.Line.Format & 0x80) != 0)
                {
                    string key = Convert.ToBase64String(entry.Line.Labels);
                    if (!known.TryGetValue(key, out text))
                    {
                        known[key] = text = start + next + labels.Count;
                        labels.AddRange(entry.Line.Labels);
                    }
                }
                part.AddRange(BitConverter.GetBytes((ushort)entry.Field));
                part.AddRange(BitConverter.GetBytes(entry.Line.PciAddress));
                part.AddRange(BitConverter.GetBytes((ushort)entry.Line.Mask));
                part.Add((byte)entry.Line.Shift);
                part.Add(entry.Line.Format);
                part.AddRange(BitConverter.GetBytes((ushort)text));
            }
            part.AddRange(new byte[2]);
            part.AddRange(labels);
            if (start + part.Count > 0xF000) throw new InvalidOperationException("Too many current values.");
            var r = new byte[start + part.Count];
            old.CopyTo(r, 0);
            part.CopyTo(r, start);
            foreach (var x in new[] { new[] { SizeAt, part.Count }, new[] { OldAt, old.Length }, new[] { DrawAt, places[0] }, new[] { PosAt, places[2] }, new[] { PutAt, places[3] },
                new[] { ColorAt, places[1] }, new[] { ListAt, start + list } }) Put(r, start + x[0], x[1]);
            Put(r, places[4], start + Entry);
            return r;
        }

        /// <summary>The setup program for the screen preview, which has no chipset: question marks for the values.</summary>
        internal static byte[] Preview(byte[] client)
        {
            int start = Start(client);
            if (start < 0) return client;
            var r = (byte[])client.Clone();
            r[start + PreviewAt] = 1;
            return r;
        }

        /// <summary>Offsets in the client: draws the frame of a setting, colour, cursor, character, and the table entry for the first.</summary>
        private static int[] Find(byte[] client)
        {
            // pushad / call base / test word [esi+22h],2 / jz / mov ah,[esi+5] / mov al,[esi] / call colour / mov al,20h / mov edi,[esi+4Dh]
            int draw = Only(client, "66 60 E8 ? ? 67 F7 46 22 02 00 74 ? 67 8A 66 05 67 8A 06 E8 ? ? B0 20 67 66 8B 7E 4D");
            int color = draw + 0x17 + (short)Word(client, draw + 0x15);
            return new[] { draw, color, Only(client, "9C 50 52 B8 0F 00 50 E8"), Only(client, "9C 50 53 0F B6 DC 53 32 E4 50 B8 17 00 50 E8"), Only(client, Table(draw)) + 1 };
        }

        /// <summary>The table entry: function 2, its address, then the entry of function 8.</summary>
        private static string Table(int draw) { return string.Format("02 {0:X2} {1:X2} 08", draw & 0xFF, draw >> 8); }

        private static int Only(byte[] d, string pattern)
        {
            int at = RomsipAmi.FindOnly(d, pattern);
            if (at < 0) throw new FormatException(Unknown);
            return at;
        }

        private static int Word(byte[] d, int o) { return d[o] | d[o + 1] << 8; }
        private static void Put(byte[] d, int at, int value) { d[at] = (byte)value; d[at + 1] = (byte)(value >> 8); }
    }
}
