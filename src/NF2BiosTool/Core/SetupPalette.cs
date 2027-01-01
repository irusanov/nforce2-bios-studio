using System;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Other shades for the 16 colors of the Award Setup, and all 16 of them as backgrounds. The patch appends a small routine
    /// (Tests/SetupPalette.asm) to awardext.rom and leads the last text mode call of Setup's start to it. It loads the shades into
    /// the graphics card and turns blinking off, which makes bit 7 of a color a bright background. Without the patch the graphics
    /// card's own colors show. Only Setup changes: the board restarts when it ends, and that brings the usual colors back.
    /// </summary>
    public static class SetupPalette
    {
        /// <summary>Length of the shades: red, green and blue of 16 colors, 0 to 63 each.</summary>
        public const int Size = 48;
        private const string Signature = "NF2DACS";
        private const int SignatureAt = 3, VersionAt = SignatureAt + 7, LengthAt = VersionAt + 1, SiteAt = LengthAt + 2, TableAt = SiteAt + 2, CodeAt = TableAt + Size;
        private const byte Version = 1;
        /// <summary>The word in the code that holds the address of the shades.</summary>
        private const int PointerAt = 12;

        private static readonly byte[] Code =
        {
            0xCD, 0x10, 0xFC, 0x60, 0xB8, 0x03, 0x10, 0x31, 0xDB, 0xCD, 0x10, 0xBE, 0x0F, 0x00, 0x31, 0xDB, 0xB8, 0x07, 0x10, 0xCD,
            0x10, 0x53, 0x88, 0xFB, 0x30, 0xFF, 0x2E, 0xAC, 0x88, 0xC6, 0x2E, 0xAC, 0x88, 0xC5, 0x2E, 0xAC, 0x88, 0xC1, 0xB8, 0x10,
            0x10, 0xCD, 0x10, 0x5B, 0x43, 0x80, 0xFB, 0x10, 0x72, 0xDE, 0x61, 0x55, 0x89, 0xE5, 0x8B, 0x46, 0x02, 0x87, 0x46, 0x04,
            0x5D, 0x83, 0xC4, 0x02, 0xC3,
        };
        private static readonly int BlockLength = CodeAt + Code.Length;

        // mov ax,83h; xor cl,cl; push cx; int 10h; pop ax; call: the last mode set. The marked three bytes become a call.
        private static readonly int[] Start = { 0xB8, 0x83, 0x00, 0x32, 0xC9, 0x51, 0xCD, 0x10, 0x58, 0xE8 };
        private const int StartCall = 6, CallSize = 3;

        /// <summary>The colors a graphics card shows by itself, as shades.</summary>
        public static byte[] Standard
        {
            get { return Enumerable.Range(0, 16).SelectMany(StandardShade).ToArray(); }
        }

        private static byte[] StandardShade(int n)
        {
            int bright = n >= 8 ? 21 : 0;
            return new[] { (byte)(bright + ((n & 4) != 0 ? 42 : 0)), (byte)(n == 6 ? 21 : bright + ((n & 2) != 0 ? 42 : 0)), (byte)(bright + ((n & 1) != 0 ? 42 : 0)) };
        }

        public static bool IsStandard(byte[] shades) { return shades == null || shades.SequenceEqual(Standard); }

        /// <summary>A shade as 0xRRGGBB, the way a monitor shows it.</summary>
        public static int ToRgb(byte[] shades, int color)
        {
            return Enumerable.Range(0, 3).Aggregate(0, (rgb, i) => rgb << 8 | shades[color * 3 + i] << 2 | shades[color * 3 + i] >> 4);
        }

        /// <summary>Sets a shade to the nearest one the graphics card has (64 steps of each part).</summary>
        public static void SetRgb(byte[] shades, int color, int rgb)
        {
            for (int i = 0; i < 3; i++) shades[color * 3 + i] = (byte)(((rgb >> 16 - 8 * i & 255) * 63 + 127) / 255);
        }

        /// <summary>The 16 colors as 0xRRGGBB, or null for the standard ones.</summary>
        public static int[] Colors(byte[] shades)
        {
            return IsStandard(shades) ? null : Enumerable.Range(0, 16).Select(i => ToRgb(shades, i)).ToArray();
        }

        /// <summary>The shades of the patch, or null when it is not in use.</summary>
        public static byte[] Read(byte[] ext)
        {
            int at = Find(ext);
            return at >= 0 && Leads(ext, at) ? ext.Skip(at + TableAt).Take(Size).ToArray() : null;
        }

        /// <summary>Null when the patch can be used, or the reason why not.</summary>
        public static string Check(byte[] ext)
        {
            if (Find(ext) >= 0) return null;
            if (ext == null || Site(ext) < 0) return "The start of this BIOS's Setup is not a known one.";
            return Origin(ext) + BlockLength > 0xFFF0 ? "awardext.rom has no room for the color code." : null;
        }

        /// <summary>Puts the patch in, changes its shades, or takes it out (null). Out gives back the bytes from before.</summary>
        public static void Set(ref byte[] ext, byte[] shades)
        {
            if (shades != null && (shades.Length != Size || shades.Any(s => s > 63))) throw new ArgumentException("48 values from 0 to 63 expected.", nameof(shades));
            byte[] now = Read(ext), work;
            if (shades == null ? now == null : now != null && now.SequenceEqual(shades)) return;
            int at = Find(ext);
            if (shades == null)
            {
                work = (byte[])ext.Clone();
                Array.Copy(new byte[] { 0xCD, 0x10, 0x58 }, 0, work, W(work, at + SiteAt), CallSize);
                // behind something else the block stays, unused
                if (at + BlockLength == work.Length) work = work.Take(W(work, at + LengthAt)).ToArray();
            }
            else if (at >= 0)
            {
                work = (byte[])ext.Clone();
                int site = W(work, at + SiteAt);
                work[site] = 0xE8;
                PutW(work, site + 1, at - site - CallSize);
                shades.CopyTo(work, at + TableAt);
            }
            else
            {
                string reason = Check(ext);
                if (reason != null) throw new InvalidOperationException(reason);
                int origin = Origin(ext), site = Site(ext);
                work = new byte[origin + BlockLength];
                ext.CopyTo(work, 0);
                work[origin] = 0xE9;
                PutW(work, origin + 1, CodeAt - CallSize);
                for (int i = 0; i < Signature.Length; i++) work[origin + SignatureAt + i] = (byte)Signature[i];
                work[origin + VersionAt] = Version;
                PutW(work, origin + LengthAt, ext.Length);
                PutW(work, origin + SiteAt, site);
                shades.CopyTo(work, origin + TableAt);
                Code.CopyTo(work, origin + CodeAt);
                PutW(work, origin + CodeAt + PointerAt, origin + TableAt);
                work[site] = 0xE8;
                PutW(work, site + 1, origin - site - CallSize);
            }
            var check = Read(work);
            if (shades == null ? check != null : check == null || !check.SequenceEqual(shades)) throw new InvalidOperationException("The color code could not be read back.");
            ext = work;
        }

        /// <summary>
        /// Takes the patch off the end of awardext.rom, for changes to the code in front of it. Returns the shades; Set puts them back
        /// afterwards. Null when there is none, or something else behind it.
        /// </summary>
        internal static byte[] Detach(ref byte[] ext)
        {
            int at = Find(ext);
            var shades = Read(ext);
            if (shades == null || at + BlockLength != ext.Length) return null;
            Set(ref ext, null);
            return shades;
        }

        private static int Origin(byte[] ext) { return (ext.Length + 15) & ~15; }

        private static int Site(byte[] ext)
        {
            int at = AwardSetupScreen.Find(ext, Start, 0, Math.Min(ext.Length, 0x10000));
            return at < 0 || AwardSetupScreen.Find(ext, Start, at + 1, Math.Min(ext.Length, 0x10000)) >= 0 ? -1 : at + StartCall;
        }

        private static int Find(byte[] ext)
        {
            if (ext == null) return -1;
            for (int at = 0; at + BlockLength <= ext.Length; at += 16)
            {
                if (ext[at] != 0xE9) continue;
                int k = 0;
                while (k < Signature.Length && ext[at + SignatureAt + k] == Signature[k]) k++;
                if (k < Signature.Length || ext[at + VersionAt] != Version || W(ext, at + LengthAt) > at) continue;
                int start = W(ext, at + SiteAt) - StartCall;
                if (start >= 0 && start + Start.Length <= at && Enumerable.Range(0, StartCall).All(i => ext[start + i] == Start[i])) return at;
            }
            return -1;
        }

        private static bool Leads(byte[] ext, int at)
        {
            int site = W(ext, at + SiteAt);
            return ext[site] == 0xE8 && (site + CallSize + W(ext, site + 1) & 0xFFFF) == at;
        }

        private static int W(byte[] d, int o) { return d[o] | d[o + 1] << 8; }
        private static void PutW(byte[] d, int o, int v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }
    }
}
