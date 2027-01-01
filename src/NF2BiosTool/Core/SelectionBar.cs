using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The highlight bar across the selected line of the BIOS setup, on or off. Award's setup engine marks the value only (ASUS
    /// also changes the label's text colour). The patch appends a small routine (Tests/SelectionBar.asm) to awardext.rom and
    /// leads one call of the engine to it. Tabs made by ClassicTabs have the same routine in their own block; there only the
    /// call is changed. Works on the classic and the tabbed engine of Award 6.00PG.
    /// </summary>
    public static partial class SelectionBar
    {
        private const string Signature = "NF2LINE";
        private const int SignatureAt = 3, VersionAt = SignatureAt + 7, LengthAt = VersionAt + 1, SiteAt = LengthAt + 2, OldAt = SiteAt + 2;
        private const int CallSize = 3;
        /// <summary>Version 1 left the classic main menu as it was.</summary>
        private const int FirstLength = 135;

        private static readonly Encoding Bytes = Encoding.GetEncoding(28591);
        private static readonly Regex
            // the end of the line routine: call place; call add column; call value; popa; call; pop ax; mov [attribute],al; ret
            Line = Pattern(@"\xE8..\x72.\x74.\xE8(?<place>..)\xE8..(?<at>\xE8(?<rel>..))\x61\xE8..\x58\x88\x86(?<attr>..)\xC3"),
            // classic: the colour routines of a page's label, and of the main menu's lines
            Classic = Pattern(@"\xBF(?<label>..)\x8B\xF7\xF7\x86(?<page>..)(?<mask>..)\x75\x06\xBF(?<menu>..)\xBE(?<selected>..)\xE8..\xE8..\xBF\k<menu>\xBE\k<selected>\xE8"),
            // tabbed: label normal and selected, then value normal and selected
            Tabbed = Pattern(@"\x60\xBF(?<label>..)\xBE..\xE8..\xE8..\xBF(?<value>..)\xBE(?<selected>..)\xE8(?=..\xE8..\x72)"),
            Current = Pattern(@"\x8B\xC6\x3B\x9E(?<current>..)\x74\x02\x8B\xC7\xFF\xD0"),
            SetPage = Pattern(@"\x66\x89\x86(?<page>..)\xE8..\x1F\xC3"),
            // the label routine's place on the main menu: row - top; past the left half: column + 40, - count; * 2, + first row
            Menu = Pattern(@"\x8A\x8E(?<row>..)\x2A\x8E(?<top>..)\x3A\x8E(?<count>..)\x72\x09\x80\x86..\x28\x2A\x8E\k<count>\xB0\x02\xF6\xE1\x02\x86(?<base>..)\x88\x86\k<row>"),
            // the end of the place routine: mov ax,[di+5]; mov [cursor],ax; popa; pop es; pop ds; ret
            Place = Pattern(@"\x8B\x45\x05\x89\x86(?<cursor>..)\x61\x07\x1F\xC3");

        private static Regex Pattern(string text) { return new Regex(text, RegexOptions.Singleline | RegexOptions.CultureInvariant); }

        /// <summary>The selected line has the bar. Quick: looks at the added blocks only.</summary>
        public static bool IsOn(byte[] ext)
        {
            int at = Find(ext);
            if (at >= 0 && Leads(ext, W(ext, at + SiteAt), at)) return true;
            var tabs = ClassicTabs.Read(ext);
            return tabs != null && tabs.HasBar && Leads(ext, tabs.BarSite, tabs.BarEntry);
        }

        /// <summary>The bar is on, from a version that didn't mark the classic main menu.</summary>
        public static bool IsOld(byte[] ext)
        {
            int at = Find(ext);
            return at >= 0 && ext[at + VersionAt] == 1 && Leads(ext, W(ext, at + SiteAt), at) && ClassicTabs.Read(ext) == null;
        }

        /// <summary>Null when the bar can be switched on, or the reason why not.</summary>
        public static string Check(byte[] ext)
        {
            int site;
            int[] values;
            if (IsOn(ext) || Find(ext) >= 0) return null;
            var tabs = ClassicTabs.Read(ext);
            if (tabs != null && tabs.HasBar) return null;
            return FindEngine(ext, out site, out values) ? null : tabs != null
                ? "An earlier version made these tabs. Go back to the classic menu and convert again first."
                : "The setup engine of this BIOS is not a known one.";
        }

        /// <summary>Switches the bar on or off. Off gives back the bytes from before.</summary>
        public static void Set(ref byte[] ext, bool on)
        {
            if (IsOn(ext) == on) return;
            var work = (byte[])ext.Clone();
            var shades = SetupPalette.Detach(ref work);
            SetBlock(ref work, on);
            if (shades != null) SetupPalette.Set(ref work, shades);
            if (IsOn(work) != on) throw new InvalidOperationException("The bar code could not be read back.");
            ext = work;
        }

        private static void SetBlock(ref byte[] work, bool on)
        {
            var tabs = ClassicTabs.Read(work);
            int at = Find(work);
            if (tabs != null && tabs.HasBar)
            {
                if (on) Lead(work, tabs.BarSite, tabs.BarEntry);
                else tabs.BarOld.CopyTo(work, tabs.BarSite);
            }
            else if (!on)
            {
                Array.Copy(work, at + OldAt, work, W(work, at + SiteAt), CallSize);
                // behind something else the block stays, unused
                if (at + Length(work, at) == work.Length) work = work.Take(W(work, at + LengthAt)).ToArray();
            }
            else if (at >= 0) Lead(work, W(work, at + SiteAt), at);
            else work = Append(work);
        }

        /// <summary>
        /// Takes the block off the end of awardext.rom, for changes to the tab code in front of it. True when it was there; then
        /// Set(on) puts it back afterwards.
        /// </summary>
        internal static bool Detach(ref byte[] ext)
        {
            int at = Find(ext);
            if (at < 0 || at + Length(ext, at) != ext.Length || !Leads(ext, W(ext, at + SiteAt), at)) return false;
            Set(ref ext, false);
            return true;
        }

        private static byte[] Append(byte[] ext)
        {
            int site;
            int[] values;
            if (!FindEngine(ext, out site, out values)) throw new InvalidOperationException("The setup engine of this BIOS is not a known one.");
            int origin = (ext.Length + 15) & ~15;
            if (origin + Code.Length > 0xFFF0) throw new InvalidOperationException("awardext.rom has no room for the bar code.");
            var code = (byte[])Code.Clone();
            values[(int)Symbol.ORIGIN] = origin;
            foreach (Symbol s in Enum.GetValues(typeof(Symbol)))
                foreach (int p in Places[(int)s])
                    // calls out of the block are relative to it
                    PutW(code, p, W(code, p) + values[(int)s] - (s >= Symbol.aVALUE ? origin : 0));
            PutW(code, LengthAt, ext.Length);
            PutW(code, SiteAt, site);
            Array.Copy(ext, site, code, OldAt, CallSize);
            var result = ext.Concat(new byte[origin - ext.Length]).Concat(code).ToArray();
            Lead(result, site, origin);
            return result;
        }

        private static bool FindEngine(byte[] ext, out int site, out int[] values)
        {
            site = 0;
            values = new int[Enum.GetValues(typeof(Symbol)).Length];
            if (ext == null || ext.Length < 0x4000 || ext.Length > 0xFC00) return false;
            string code = Bytes.GetString(ext);
            Match Only(Regex pattern)
            {
                var m = pattern.Match(code);
                return m.Success && pattern.Match(code, m.Index + 1).Success ? Match.Empty : m;
            }
            Match line = Only(Line), classic = Only(Classic), tabbed = Only(Tabbed), current = Only(Current), page = Only(SetPage), place = Only(Place), menu = Only(Menu);
            var colors = classic.Success ? classic : tabbed;
            if (new[] { line, colors, current, page, place }.Any(m => !m.Success) || classic.Success && (tabbed.Success || !menu.Success)) return false;
            if (classic.Success ? Word(classic, "page") != Word(page, "page") : Word(tabbed, "label") != Word(tabbed, "value")) return false;
            int into = place.Index - Target(line, "place");
            if (into < 0 || into > 80) return false;
            site = line.Groups["at"].Index;
            values[(int)Symbol.vPAGE] = Word(page, "page");
            values[(int)Symbol.vCURSOR] = Word(place, "cursor");
            values[(int)Symbol.vATTR] = Word(line, "attr");
            values[(int)Symbol.vCURRENT] = Word(current, "current");
            if (classic.Success)
            {
                values[(int)Symbol.vTOP] = Word(menu, "top");
                values[(int)Symbol.vCOUNT] = Word(menu, "count");
                values[(int)Symbol.vBASE] = Word(menu, "base");
            }
            values[(int)Symbol.wLABEL] = Word(colors, "label");
            values[(int)Symbol.wSELECTED] = Word(colors, "selected");
            // a tabbed setup has no main menu
            values[(int)Symbol.wMASK] = classic.Success ? Word(classic, "mask") : 0xFFFF;
            values[(int)Symbol.aVALUE] = Target(line, "rel");
            values[(int)Symbol.aPLACE] = Target(line, "place");
            return true;
        }

        private static int Target(Match m, string group) { var g = m.Groups[group]; return g.Index + 2 + Word(m, group) & 0xFFFF; }
        private static int Word(Match m, string group) { string s = m.Groups[group].Value; return s[0] | s[1] << 8; }

        private static int Find(byte[] ext)
        {
            if (ext == null) return -1;
            for (int at = 0; at + FirstLength <= ext.Length; at += 16)
            {
                if (ext[at] != 0xE9) continue;
                int k = 0;
                while (k < Signature.Length && ext[at + SignatureAt + k] == Signature[k]) k++;
                if (k == Signature.Length && (ext[at + VersionAt] == 1 || ext[at + VersionAt] == Code[VersionAt]) && at + Length(ext, at) <= ext.Length && W(ext, at + SiteAt) + CallSize <= at && W(ext, at + LengthAt) <= at) return at;
            }
            return -1;
        }

        private static int Length(byte[] ext, int at) { return ext[at + VersionAt] == 1 ? FirstLength : Code.Length; }

        private static bool Leads(byte[] ext, int site, int entry) { return ext[site] == 0xE8 && (site + CallSize + W(ext, site + 1) & 0xFFFF) == entry; }
        private static void Lead(byte[] ext, int site, int entry)
        {
            ext[site] = 0xE8;
            PutW(ext, site + 1, entry - site - CallSize);
        }
        private static int W(byte[] d, int o) { return d[o] | d[o + 1] << 8; }
        private static void PutW(byte[] d, int o, int v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }
    }
}
