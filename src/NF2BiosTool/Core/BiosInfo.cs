using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    public enum BiosInfoKind
    {
        Text,      // NUL-terminated, edited in place
        IdString,  // length byte in front, NUL after
        Date,      // MM/DD/YY, exactly 8 characters
        Year,      // the setup's fallback year (awardext)
        SetupColors,
        SetupShades,  // the setup's own shades of the 16 colors (SetupPalette)
    }

    /// <summary>One editable piece of BIOS information.</summary>
    public sealed class BiosInfoField
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Note { get; set; }
        public BiosInfoKind Kind { get; set; }
        /// <summary>true: in the awardext module, else in the system BIOS (index into the 128 KB image).</summary>
        public bool InExt { get; set; }
        public int Offset { get; set; }
        public int MaxLength { get; set; }
        public string Value { get; set; }
        /// <summary>Address as the BIOS sees it, for display.</summary>
        public string Where { get; set; }
    }

    /// <summary>
    /// The BIOS's own texts and dates in an Award 6.00PG system BIOS: the POST title and copyright lines, the BIOS message
    /// line (F000:E0C1), the BIOS ID string (length-prefixed, "MM/DD/YYYY-chipset-ID"), the BIOS date at F000:FFF5 and the
    /// year the setup falls back to when the RTC year is out of range (awardext: century 13h, year 63h = 1999).
    /// Every field is found by pattern and written in place; a field that is not found is left out.
    /// </summary>
    public static class BiosInfo
    {
        /// <summary>Ready-made name for mobile Bartons, which no nForce2 BIOS knows.</summary>
        public const string AthlonXpMName = "AMD Athlon XP-M";

        private const int F = 0x10000;

        public static List<BiosInfoField> Read(byte[] sys, byte[] ext)
        {
            var list = new List<BiosInfoField>();
            if (sys == null || sys.Length < 0x20000) return list;

            // POST title and copyright: printed just before the BIOS message (mov si,imm16; call puts ... mov si,0E0C1h)
            int msgRef = Find(sys, 0, F, 0xBE, 0xC1, 0xE0, 0xE8);
            if (msgRef >= 0)
            {
                var refs = new List<int>();
                for (int p = Math.Max(0, msgRef - 48); p < msgRef; p++)
                    if (sys[p] == 0xBE && sys[p + 3] == 0xE8) refs.Add(W(sys, p + 1));
                int title = refs.FirstOrDefault(r => TextAt(sys, F + r).Contains("BIOS"));
                int copy = refs.FirstOrDefault(r => TextAt(sys, F + r).IndexOf("Copyright", StringComparison.OrdinalIgnoreCase) >= 0);
                // NF7 prints two adjacent, length-prefixed slots with the same
                // routine as the message. Their text can be changed or cleared.
                var printed = new List<int>();
                int puts = (msgRef + W(sys, msgRef + 4)) & 0xFFFF;
                for (int p = Math.Max(0, msgRef - 48); p + 6 <= msgRef; p++)
                    if (sys[p] == 0xBE && sys[p + 3] == 0xE8 && ((p + W(sys, p + 4)) & 0xFFFF) == puts)
                        printed.Add(F + W(sys, p + 1));
                int titleSize = printed.Count == 2 ? PostCapacity(sys, printed[0]) : 0;
                int copySize = printed.Count == 2 ? PostCapacity(sys, printed[1]) : 0;
                bool paired = titleSize > 0 && copySize > 0 && printed[0] + titleSize + 2 == printed[1];
                if (paired)
                {
                    title = printed[0] - F;
                    copy = printed[1] - F;
                }
                if (title != 0)
                    list.Add(InPlace("title", "POST title", F + title, "Line 1 of the POST screen.", sys, paired ? titleSize : 0));
                if (copy != 0)
                    list.Add(InPlace("copyright", "Copyright line", F + copy, "Line 2 of the POST screen.", sys, paired ? copySize : 0));

                // BIOS message at E0C1: printed after the copyright line; its area runs to the first byte that is no text
                int m = F + 0xE0C1, end = m;
                while (end < F + 0xE0C1 + 80 && (sys[end] == 0 || (sys[end] >= 0x20 && sys[end] < 0x7F))) end++;
                if (end - m >= 16)
                    list.Add(new BiosInfoField
                    {
                        Key = "message", Name = "BIOS message", Kind = BiosInfoKind.Text, Offset = m, MaxLength = end - m - 1,
                        Value = TextAt(sys, m), Where = "F000:E0C1",
                        Note = "Line 3 of the POST screen (the board/BIOS name line). Empty on stock BIOSes.",
                    });
            }

            var id = ReadId(sys);
            if (id != null) list.Add(id);

            // name shown for a CPU the BIOS doesn't know (e.g. mobile Athlon XP-M): the string before "AMD Athlon(tm) XP" in E000's CPU name table
            byte[] known = Encoding.ASCII.GetBytes("\0AMD Athlon(tm) XP\0");
            for (int i = 1; i + known.Length <= F; i++)
            {
                int k = 0;
                while (k < known.Length && sys[i + k] == known[k]) k++;
                if (k < known.Length) continue;
                int st = i;
                while (st > 0 && i - st < 40 && sys[st - 1] >= 0x20 && sys[st - 1] < 0x7F) st--;
                if (i - st < 8 || sys[st - 1] != 0xFF) break;
                list.Add(new BiosInfoField
                {
                    Key = "cpuname", Name = "Unknown CPU name", Kind = BiosInfoKind.Text, Offset = st, MaxLength = i - st,
                    Value = Encoding.ASCII.GetString(sys, st, i - st).TrimEnd(), Where = string.Format("E000:{0:X4}", st),
                    Note = "Shown at POST and in setup for a CPU the BIOS has no name for (stock 'Unknown CPU Type'), e.g. 'AMD Athlon XP-M' for mobile Bartons.",
                });
                break;
            }

            // BIOS date F000:FFF5
            int d = F + 0xFFF5;
            if (Digit(sys, d) && Digit(sys, d + 1) && sys[d + 2] == '/' && Digit(sys, d + 3) && Digit(sys, d + 4) && sys[d + 5] == '/' && Digit(sys, d + 6) && Digit(sys, d + 7))
                list.Add(new BiosInfoField
                {
                    Key = "date", Name = "BIOS date", Kind = BiosInfoKind.Date, Offset = d, MaxLength = 8,
                    Value = Encoding.ASCII.GetString(sys, d, 8), Where = "F000:FFF5",
                    Note = "MM/DD/YY, read by DOS/Windows and flash tools (BIOS date).",
                });

            // setup fallback year (awardext)
            int y = YearAt(ext);
            if (y >= 0)
                list.Add(new BiosInfoField
                {
                    Key = "year", Name = "Default year", Kind = BiosInfoKind.Year, InExt = true, Offset = y, MaxLength = 4,
                    Value = (ext[y + 3] * 100 + ext[y + 7]).ToString(), Where = string.Format("awardext {0:X4}h", y),
                    Note = "The year the setup sets when the RTC year is out of range (dead battery, cleared CMOS). 1980-2099.",
                });
            int colors=SetupColorsAt(sys,ext);
            if (colors>=0)
                list.Add(new BiosInfoField { Key="setupColors", Name="Setup colors", Kind=BiosInfoKind.SetupColors,
                    Offset=colors, MaxLength=16, Where="F000:"+(colors-F).ToString("X4"),
                    Value=BitConverter.ToString(sys,colors,8).Replace("-","") });
            if (colors>=0)
            {
                var shades=SetupPalette.Read(ext);
                // empty = the patch isn't there; MaxLength 0 and a reason in Note = it can't be
                string reason=SetupPalette.Check(ext);
                list.Add(new BiosInfoField { Key=ShadesKey, Name="Setup shades", Kind=BiosInfoKind.SetupShades, InExt=true,
                    MaxLength=reason==null ? SetupPalette.Size*2 : 0, Where="awardext", Note=reason,
                    Value=shades==null ? "" : BitConverter.ToString(shades).Replace("-","") });
            }
            return list;
        }

        private const string ShadesKey="setupShades";

        /// <summary>Stock Setup colors by role: the classic menu's blue ones and the grey ones of ASUS boards with tabs.</summary>
        internal static byte[] ClassicSetupColors => new byte[]{0x1f,0x1e,0x4f,0x1f,0x17,0x17,0x13,0x71};
        internal static byte[] TabbedSetupColors => new byte[]{0x71,0x7f,0x07,0x30,0x17,0x70,0x78,0x71};

        private const int MoreColors=16, HelpRole=5;

        /// <summary>
        /// Gigabyte's colors 8 to 23, for words inside a text (control code 16h): all 16 text colors on blue, [Disabled] in the help is yellow for example.
        /// Gives them the background of the help. A text color that would vanish on it becomes the one of the help.
        /// </summary>
        private static void FollowHelp(byte[] sys,int table,byte help)
        {
            int old=sys[table+HelpRole];
            Func<int,int,byte> word=(own,i)=>(byte)(own>>4!=i || i==1 ? own&0xF0|i : own);
            if (Enumerable.Range(0,MoreColors).Any(i=>sys[table+8+i]!=word(old,i))) return;
            for (int i=0;i<MoreColors;i++) sys[table+8+i]=word(help,i);
        }

        // Award SETUP.ASM selects VGA_Buffer directly. Verify both writers of
        // Color_Offset and USERINT.ASM's indexed reader, independent of palette values.
        internal static int SetupColorsAt(byte[] sys,byte[] ext)
        {
            if (ext==null || sys==null || sys.Length<2*F) return -1;
            int result=-1;
            for (int p=0; p+32<=ext.Length; p++)
            {
                if (ext[p]!=0xA8 || ext[p+1]!=0x10 || ext[p+14]!=0xB8 ||
                    W(ext,p+17)!=0xBE80 || W(ext,p+22)!=0x0374 || ext[p+24]!=0xB8 ||
                    W(ext,p+27)!=0x8689 || ext[p+31]!=0xC3) continue;
                int v=W(ext,p+15), lo=ext[p+29], hi=ext[p+30];
                int more=W(ext,p+25)-v-8;                  // Gigabyte has 16 colors more between the two tables
                if (v<8 || v>0xFFD0 || more!=0 && more!=MoreColors) continue;
                int o=F+v;
                if (Find(sys,o-8,o,7,15,0x70,7,0x70,0x78,7,0x70)<0 ||
                    Find(sys,o+8+more,o+16+more,7,15,0x70,7,13,10,0x74,12)<0) continue;
                // Check_Display_Mode switches from MONO_Buffer to VGA_Buffer for modes other than 7.
                int mode=Find(sys,F,2*F,0x3C,7,0x74,8,0xB4,1,0xC7,0x86,lo,hi,v&255,v>>8);
                if (mode<F+10 || W(sys,mode-10)!=0x86C7 || W(sys,mode-8)!=W(ext,p+29) ||
                    W(sys,mode-6)!=v-8 || Find(sys,F,2*F,0x53,0x8B,0x9E,lo,hi,3,0xD8,0x2E,0x8A,7,0x88,0x86)<0)
                    continue;
                if (result>=0) return -1;
                result=o;
            }
            return result;
        }

        public static string DatedValue(BiosInfoKind kind, string value, DateTime date)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            switch (kind)
            {
                case BiosInfoKind.Date: return date.ToString("MM/dd/yy", culture);
                case BiosInfoKind.Year: return date.ToString("yyyy", culture);
                case BiosInfoKind.IdString:
                    return value.Length >= 11 && value[10] == '-'
                        ? date.ToString("MM/dd/yyyy", culture) + value.Substring(10) : value;
                default: return value;
            }
        }

        /// <summary>Writes the changed fields in place. Returns a log line per change. New Setup shades need the other overload.</summary>
        public static List<string> Write(byte[] sys, byte[] ext, IList<BiosInfoField> fields)
        {
            var same = ext;
            var log = Write(sys, ref same, fields);
            if (!ReferenceEquals(same, ext)) throw new InvalidOperationException("Setup shades change the length of awardext.rom.");
            return log;
        }

        /// <summary>Writes the changed fields. ext gets another length when Setup shades are added or removed.</summary>
        public static List<string> Write(byte[] sys, ref byte[] ext, IList<BiosInfoField> fields)
        {
            var log = new List<string>();
            var shades = fields.FirstOrDefault(f => f.Kind == BiosInfoKind.SetupShades);
            if (shades != null)
            {
                byte[] old = SetupPalette.Read(ext), wanted = null;
                string hex = shades.Value ?? "";
                if (hex != "")
                {
                    if (hex.Length != SetupPalette.Size * 2 || !hex.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid Setup shades.");
                    wanted = Enumerable.Range(0, SetupPalette.Size).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
                }
                SetupPalette.Set(ref ext, wanted);
                bool on = wanted != null;
                if (on != (old != null)) log.Add(on ? "Setup loads its own 16 colors, with bright backgrounds" : "Setup uses the graphics card's 16 colors again");
                else if (on && !wanted.SequenceEqual(old)) log.Add("Setup shades changed");
            }
            var now = Read(sys, ext).ToDictionary(f => f.Key);
            foreach (var f in fields.Where(f => f != shades))
            {
                BiosInfoField cur;
                if (!now.TryGetValue(f.Key, out cur) || cur.Offset != f.Offset) throw new InvalidOperationException(f.Name + ": not found in this image any more.");
                string v = f.Value ?? "";
                if (v == cur.Value) continue;
                if (v.Any(c => c < 0x20 || c > 0x7E)) throw new ArgumentException(f.Name + ": only plain ASCII characters.");
                switch (cur.Kind)
                {
                    case BiosInfoKind.SetupColors:
                    {
                        if (v.Length!=16 || !v.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid Setup colors.");
                        var colors=Enumerable.Range(0,8).Select(i=>Convert.ToByte(v.Substring(i*2,2),16)).ToArray();
                        // without the patch bit 7 makes the text blink
                        bool bright=SetupPalette.Read(ext)!=null;
                        for (int i=0;i<8;i++)
                        {
                            int old=sys[cur.Offset+i], attr=colors[i];
                            if (!bright && (attr&~old&128)!=0) throw new ArgumentException("Bright backgrounds need the Setup shades.");
                            if (attr!=old && (attr&15)==((attr>>4)&(bright ? 15 : 7)))
                                throw new ArgumentException("Choose different text and background colors.");
                        }
                        FollowHelp(sys,cur.Offset,colors[HelpRole]);
                        colors.CopyTo(sys,cur.Offset);
                        break;
                    }
                    case BiosInfoKind.Text:
                    {
                        if (v.Length > cur.MaxLength) throw new ArgumentException(string.Format("{0}: at most {1} characters.", f.Name, cur.MaxLength));
                        if (f.Key == "cpuname")
                        {
                            // fixed slot between two strings of a table: pad with spaces, keep the NUL that ends it
                            for (int k = 0; k < cur.MaxLength; k++) sys[cur.Offset + k] = k < v.Length ? (byte)v[k] : (byte)' ';
                            break;
                        }
                        int oldLen = cur.Value.Length;
                        for (int k = 0; k < Math.Max(oldLen, v.Length) + 1; k++) sys[cur.Offset + k] = k < v.Length ? (byte)v[k] : (byte)0;
                        break;
                    }
                    case BiosInfoKind.IdString:
                    {
                        if (v.Length > cur.MaxLength || v.Length < 12) throw new ArgumentException(string.Format("{0}: 12 to {1} characters.", f.Name, cur.MaxLength));
                        if (!System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{2}/\d{2}/\d{4}-"))
                            throw new ArgumentException("The BIOS ID must start with MM/DD/YYYY-.");
                        // Some OEM IDs contain non-ASCII bytes rendered as '?' in the editor.
                        // Leave the original suffix and padding intact for date-only edits.
                        if (v.Substring(10) == cur.Value.Substring(10))
                        {
                            Encoding.ASCII.GetBytes(v, 0, 10, sys, cur.Offset);
                            break;
                        }
                        sys[cur.Offset - 1] = (byte)(v.Length + 1);
                        for (int k = 0; k <= cur.MaxLength; k++) sys[cur.Offset + k] = k < v.Length ? (byte)v[k] : (byte)0;
                        break;
                    }
                    case BiosInfoKind.Date:
                    {
                        DateTime dt;
                        if (v.Length != 8 || !DateTime.TryParseExact(v, "MM/dd/yy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt))
                            throw new ArgumentException(f.Name + ": MM/DD/YY, e.g. 01/12/19.");
                        for (int k = 0; k < 8; k++) sys[cur.Offset + k] = (byte)v[k];
                        break;
                    }
                    case BiosInfoKind.Year:
                    {
                        int year;
                        if (!int.TryParse(v, out year) || year < 1980 || year > 2099) throw new ArgumentException(f.Name + ": 1980 to 2099.");
                        int o = cur.Offset;
                        byte c = (byte)(year / 100), yy = (byte)(year % 100);
                        int w = YearWordAt(ext, o);
                        ext[o + 3] = c; ext[o + 7] = yy; ext[o + 9] = c; ext[o + 12] = yy;
                        ext[w] = (byte)year; ext[w + 1] = (byte)(year >> 8);
                        break;
                    }
                }
                log.Add(string.Format("{0} ({1}): '{2}' -> '{3}'", f.Name, cur.Where, cur.Value, v));
            }
            return log;
        }

        // mov byte [bp+32h],cc; mov byte [bp+09h],yy; mov ax,cc; mov dx,yy ... popa; mov ax,cc*100+yy
        private static int YearAt(byte[] ext)
        {
            if (ext == null) return -1;
            for (int i = 0; i + 40 < ext.Length; i++)
            {
                if (!(ext[i] == 0xC6 && ext[i + 1] == 0x46 && ext[i + 2] == 0x32 && ext[i + 4] == 0xC6 && ext[i + 5] == 0x46 && ext[i + 6] == 0x09 &&
                      ext[i + 8] == 0xB8 && ext[i + 10] == 0x00 && ext[i + 11] == 0xBA && ext[i + 13] == 0x00)) continue;
                if (ext[i + 9] != ext[i + 3] || ext[i + 12] != ext[i + 7]) continue;
                if (YearWordAt(ext, i) < 0) continue;
                return i;
            }
            return -1;
        }

        private static int YearWordAt(byte[] ext, int i)
        {
            int year = ext[i + 3] * 100 + ext[i + 7];
            for (int p = i + 14; p < i + 40 && p + 3 <= ext.Length; p++)
                if (ext[p] == 0x61 && ext[p + 1] == 0xB8 && W(ext, p + 2) == year) return p + 2;
            return -1;
        }

        private static int IdCapacity(byte[] sys, int prefix, int length)
        {
            // NF7D_27: 37 bytes and a NUL immediately before the segment-save
            // sequence. Never infer extra capacity from a run of zeros alone.
            const int capacity = 37;
            int end = prefix + capacity + 2;
            if (prefix != F + 0xEC70 || length >= capacity ||
                Find(sys, end, end + 8, 0x1E, 0x50, 0xB8, 0x40, 0, 0x8E, 0xD8, 0xF7) != end)
                return length;
            for (int p = prefix + 1 + length; p < end; p++)
                if (sys[p] != 0) return length;
            return capacity;
        }

        private static int PostCapacity(byte[] sys, int at)
        {
            if (at <= F || at >= sys.Length) return 0;
            int capacity = sys[at - 1] - 2;
            if (capacity <= 0 || at + capacity >= sys.Length) return 0;
            int n = TextAt(sys, at).Length;
            if (n > capacity) return 0;
            for (int p = n; p <= capacity; p++)
                if (sys[at + p] != 0) return 0;
            return capacity;
        }

        private static BiosInfoField InPlace(string key, string name, int at, string note, byte[] sys, int capacity)
        {
            string v = TextAt(sys, at);
            return new BiosInfoField { Key = key, Name = name, Kind = BiosInfoKind.Text, Offset = at, MaxLength = Math.Max(v.Length, capacity), Value = v, Note = note, Where = string.Format("F000:{0:X4}", at - F) };
        }

        /// <summary>The BIOS ID string, [length] "MM/DD/YYYY-..." NUL, or null. The only field of Read that the CMOS map needs.</summary>
        internal static BiosInfoField ReadId(byte[] sys)
        {
            if (sys == null || sys.Length < 0x20000) return null;
            for (int i = F + 0xC000; i + 12 < sys.Length; i++)
            {
                int n = sys[i] - 1;   // the length byte counts the NUL
                if (n < 12 || n > 64 || i + 1 + n >= sys.Length || sys[i + 1 + n] != 0) continue;
                if (!(Digit(sys, i + 1) && Digit(sys, i + 2) && sys[i + 3] == '/' && Digit(sys, i + 4) && Digit(sys, i + 5) && sys[i + 6] == '/' &&
                      Digit(sys, i + 7) && Digit(sys, i + 8) && Digit(sys, i + 9) && Digit(sys, i + 10) && sys[i + 11] == '-')) continue;
                return new BiosInfoField
                {
                    Key = "id", Name = "BIOS ID string", Kind = BiosInfoKind.IdString, Offset = i + 1, MaxLength = IdCapacity(sys, i, n),
                    Value = Encoding.ASCII.GetString(sys, i + 1, n), Where = string.Format("F000:{0:X4}", i + 1 - F),
                    Note = "Bottom line of the POST screen: date-chipset-part number. Keep the part number (e.g. 6A61BA1BC): Award flash tools compare it with the board's.",
                };
            }
            return null;
        }

        private static string TextAt(byte[] d, int at)
        {
            var sb = new StringBuilder();
            for (int p = at; p < d.Length && d[p] != 0 && sb.Length < 200; p++)
            {
                if (d[p] < 0x20 || d[p] > 0x7E) return "";
                sb.Append((char)d[p]);
            }
            return sb.ToString();
        }

        private static bool Digit(byte[] d, int i) { return i < d.Length && d[i] >= '0' && d[i] <= '9'; }

        private static int W(byte[] d, int i) { return d[i] | (d[i + 1] << 8); }

        private static int Find(byte[] d, int from, int to, params int[] pat)
        {
            for (int i = from; i + pat.Length <= to; i++)
            {
                int k = 0;
                while (k < pat.Length && d[i + k] == pat[k]) k++;
                if (k == pat.Length) return i;
            }
            return -1;
        }
    }
}
