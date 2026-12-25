using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Plop Boot Manager (www.plop.at, Elmar Hanlhofer) as a PCI option ROM: a port of plpbtrom 0.6 (ROM builder) and
    /// plpcfgbt 0.11 (settings) so the tool builds the ROM itself. The boot manager binary (plpbtrom.bin) and the ROM
    /// header and decoder (the byte arrays in plpbtrom.c) are read from the Plop downloads in Library\Plop, not shipped
    /// in the tool. Output is byte-identical to plpbtrom/plpcfgbt (checked against the X1 bootmngr.rom).
    /// </summary>
    public static class PlopRom
    {
        /// <summary>plpcfgbt: offset of the settings block in plpbt.bin / plpbtrom.bin and of its version byte.</summary>
        public const int ConfigOffset = 0x288;
        public const int ConfigVersionOffset = 0x287;
        public const int VersionOffset = 0x284;

        /// <summary>ROM header flag bytes written by plpbtrom.</summary>
        private const int FlagForceInt = 0x55, FlagInt18 = 0x56, FlagHidden = 0x57, FlagDisable = 0x58;

        public sealed class RomOptions
        {
            public ushort VendorId { get; set; }
            public ushort DeviceId { get; set; }
            /// <summary>-hidden: no option ROM text at POST.</summary>
            public bool Hidden { get; set; }
            /// <summary>Not -nodisable: "press D to disable the boot manager" for 3 seconds at POST.</summary>
            public bool AllowDisable { get; set; } = true;
            /// <summary>-forceINT: hook INT 19h/18h even with a PnP BIOS (no boot device entry).</summary>
            public bool ForceInt { get; set; }
            /// <summary>-INT18: hook INT 18h (after all boot devices fail) instead of INT 19h.</summary>
            public bool Int18 { get; set; }
            /// <summary>-compress: LZARI-packed boot manager with a decoder stub (about 29 KB instead of 44 KB).</summary>
            public bool Compress { get; set; } = true;
            /// <summary>-size in bytes, 0 = smallest multiple of 512.</summary>
            public int Size { get; set; }
        }

        /// <summary>The plpcfgbt settings (only the ones plpcfgbt itself sets).</summary>
        public sealed class Config
        {
            public static readonly string[] VideoModes = { "Text mode", "640x480", "800x600", "1024x768", "1280x1024" };
            public static readonly string[] DefaultBoots = { "Off", "Profile", "Floppy", "CD-ROM", "USB" };
            public static readonly string[] Usb1Modes = { "Off", "Mode 1: skip EHCI", "Mode 2: EHCI to companion" };
            public static readonly string[] Fonts = { "Boot manager", "BIOS" };

            public int VideoMode { get; set; }
            public int DefaultBoot { get; set; }
            public int DefaultProfile { get; set; }
            public bool Countdown { get; set; }
            public int CountdownSeconds { get; set; } = 15;
            public bool StartHidden { get; set; }
            public bool Starfield { get; set; }
            public int Font { get; set; }
            public bool ZoomAnimation { get; set; }
            public int ForceUsb1 { get; set; }
            public bool UseInt19h { get; set; }
            public bool Hotkey { get; set; }
            public bool SkipPcmcia { get; set; }
            public bool FastPcmcia { get; set; }
            public int IgnoreUsbDevices { get; set; }
            public bool ShowExtended { get; set; }

            // struct _config field offsets (plpcfgbt.c)
            private const int OVideo = 0, ODefBoot = 2, ODefPrf = 3, OCnt = 4, OCntVal = 5, OHidden = 11, OStars = 13,
                OFont = 17, OZoom = 18, OUsb1 = 23, OInt19 = 24, OHotkey = 26, OSkipPc = 28, OFastPc = 29, OIgnUsb = 30, OShowExt = 31;

            public static Config Read(byte[] bin)
            {
                CheckBin(bin);
                int o = ConfigOffset;
                return new Config
                {
                    VideoMode = Clamp(bin[o + OVideo], 4), DefaultBoot = Clamp(bin[o + ODefBoot], 4), DefaultProfile = Clamp(bin[o + ODefPrf], 15),
                    Countdown = bin[o + OCnt] != 0, CountdownSeconds = bin[o + OCntVal], StartHidden = bin[o + OHidden] != 0,
                    Starfield = bin[o + OStars] != 0, Font = Clamp(bin[o + OFont], 1), ZoomAnimation = bin[o + OZoom] != 0,
                    ForceUsb1 = Clamp(bin[o + OUsb1], 2), UseInt19h = bin[o + OInt19] != 0, Hotkey = bin[o + OHotkey] != 0,
                    SkipPcmcia = bin[o + OSkipPc] != 0, FastPcmcia = bin[o + OFastPc] != 0, IgnoreUsbDevices = bin[o + OIgnUsb],
                    ShowExtended = bin[o + OShowExt] != 0,
                };
            }

            /// <summary>Writes the settings into a copy of the boot manager, as plpcfgbt does.</summary>
            public byte[] ApplyTo(byte[] bin)
            {
                CheckBin(bin);
                if (CountdownSeconds < 1 || CountdownSeconds > 99) throw new ArgumentException("Countdown must be 1-99 seconds.");
                if (IgnoreUsbDevices < 0 || IgnoreUsbDevices > 99) throw new ArgumentException("Ignored USB devices must be 0-99.");
                if (StartHidden && (!Countdown || DefaultBoot == 0))
                    throw new ArgumentException("Hidden start needs the countdown and a default boot device (plpcfgbt rule).");
                byte[] r = (byte[])bin.Clone();
                int o = ConfigOffset;
                r[o + OVideo] = (byte)VideoMode; r[o + ODefBoot] = (byte)DefaultBoot; r[o + ODefPrf] = (byte)DefaultProfile;
                r[o + OCnt] = B(Countdown); r[o + OCntVal] = (byte)CountdownSeconds; r[o + OHidden] = B(StartHidden);
                r[o + OStars] = B(Starfield); r[o + OFont] = (byte)Font; r[o + OZoom] = B(ZoomAnimation);
                r[o + OUsb1] = (byte)ForceUsb1; r[o + OInt19] = B(UseInt19h); r[o + OHotkey] = B(Hotkey);
                r[o + OSkipPc] = B(SkipPcmcia); r[o + OFastPc] = B(FastPcmcia); r[o + OIgnUsb] = (byte)IgnoreUsbDevices;
                r[o + OShowExt] = B(ShowExtended);
                return r;
            }

            /// <summary>The settings of Ivan's NF7 X1 bootmngr.rom: text mode, USB after 5 s, BIOS font, no starfield or zoom.</summary>
            public static Config X1Preset(byte[] bin)
            {
                var c = Read(bin);
                c.VideoMode = 0; c.DefaultBoot = 4; c.Countdown = true; c.CountdownSeconds = 5;
                c.Starfield = false; c.Font = 1; c.ZoomAnimation = false;
                return c;
            }

            public string Describe()
            {
                return string.Format("{0}, default boot {1}{2}{3}, font {4}{5}{6}",
                    VideoModes[VideoMode], DefaultBoots[DefaultBoot], Countdown ? " after " + CountdownSeconds + " s" : " (no countdown)",
                    StartHidden ? ", hidden" : "", Fonts[Font], ForceUsb1 != 0 ? ", USB 1.1 " + ForceUsb1 : "", Hotkey ? ", hotkey" : "");
            }

            private static byte B(bool v) { return (byte)(v ? 1 : 0); }
            private static int Clamp(int v, int max) { return v < 0 ? 0 : v > max ? max : v; }
        }

        /// <summary>What a Plop ROM in the image holds.</summary>
        public sealed class Info
        {
            public bool Compressed { get; set; }
            public ushort VendorId { get; set; }
            public ushort DeviceId { get; set; }
            public RomOptions Options { get; set; }
            /// <summary>The boot manager itself (decompressed), or null when it can't be read.</summary>
            public byte[] Payload { get; set; }
            public Config Config { get; set; }
            public string Version { get; set; }
        }

        private static readonly byte[] Signature = Encoding.ASCII.GetBytes("Plop - Elmar Hanlhofer");
        private static readonly byte[] PayloadEnd = Encoding.ASCII.GetBytes("plpbtchk");

        public static bool IsPlop(byte[] rom)
        {
            return rom != null && rom.Length > 0x100 && rom[0] == 0x55 && rom[1] == 0xAA && IndexOf(rom, Signature, 0, 0x100) >= 0;
        }

        public static bool IsLanTarget(ushort vendor, ushort device, byte[] original)
        {
            // The Plop template advertises class 000002 even on USB and IDE.
            if (vendor == 0x10DE && device == 0x0066) return true;
            if (original == null || IsPlop(original)) return false;
            var pci = OptionRom.Parse(original);
            return pci.IsPci && pci.VendorId == vendor && pci.DeviceId == device &&
                (pci.ClassCode == 2 || pci.ClassCode >> 16 == 2);
        }

        public static void Install(AwardBios image, BiosModule existing, BiosModule target, byte[] rom,
            BiosModule language, bool renameBoot, bool renameItem)
        {
            var pci = OptionRom.Parse(rom);
            if (!IsPlop(rom) || !pci.IsPci) throw new InvalidOperationException("Invalid Plop PCI ROM.");
            pci.RequireComplete();
            bool lan = IsLanTarget(pci.VendorId, pci.DeviceId, target?.GetData());
            byte[] updated = null;
            if (language != null && (lan ? renameBoot || renameItem : existing != null))
            {
                var original = language.GetData();
                if (!lan || renameBoot)
                    updated = lan ? RenameBootLabel(original, LanLabel, PlopLabel)
                                  : RenameBootLabel(original, PlopLabel, LanLabel);
                if (!lan || renameItem)
                    updated = RenameLanRomItem(updated ?? original, lan) ?? updated;
            }
            // Reuse the old slot when moving to an unoccupied PCI device.
            if (target == null && existing == null) image.AddPciRom(rom, "plpbt.rom", pci);
            else image.ReplaceModule(target ?? existing, rom, target == null || target == existing ? null : "plpbt.rom");
            if (target != null && existing != null && existing != target) image.RemoveModule(existing);
            if (updated != null) image.ReplaceModule(language, updated, null);
        }

        private static void CheckBin(byte[] bin)
        {
            if (bin == null || bin.Length < ConfigOffset + 1280)
                throw new InvalidOperationException("Not a Plop Boot Manager binary (too small for its settings block).");
        }

        public static string VersionOf(byte[] bin)
        {
            if (bin == null || bin.Length < ConfigOffset) return "?";
            return string.Format("major {0}, settings block v{1}", bin[VersionOffset], bin[ConfigVersionOffset]);
        }

        // ---------------------------------------------------------------- header and decoder from plpbtrom.c

        public sealed class Template
        {
            public byte[] Header { get; set; }
            public byte[] Decoder { get; set; }
            public string Source { get; set; }
        }

        /// <summary>Reads the pciheader[] and decoder[] arrays of plpbtrom.c (plpbtrom 0.6 source).</summary>
        public static Template ReadTemplate(string plpbtromC)
        {
            string s = File.ReadAllText(plpbtromC);
            var t = new Template { Header = Array(s, "pciheader"), Decoder = Array(s, "decoder"), Source = plpbtromC };
            if (t.Header.Length < 0x100 || t.Header[0] != 0x55 || t.Header[1] != 0xAA)
                throw new InvalidOperationException("plpbtrom.c: pciheader[] is not an option ROM header.");
            return t;
        }

        private static byte[] Array(string s, string name)
        {
            var m = Regex.Match(s, @"char\s+" + name + @"\s*\[\s*\]\s*=\s*\{(.*?)\}\s*;", RegexOptions.Singleline);
            if (!m.Success) throw new InvalidOperationException("plpbtrom.c: no " + name + "[] array.");
            return Regex.Matches(m.Groups[1].Value, @"0x([0-9a-fA-F]{1,2})").Cast<Match>().Select(x => Convert.ToByte(x.Groups[1].Value, 16)).ToArray();
        }

        /// <summary>The newest plpbtrom.c under a folder (Library\Plop), or null.</summary>
        public static string FindSource(string dir)
        {
            if (dir == null || !Directory.Exists(dir)) return null;
            return Directory.EnumerateFiles(dir, "plpbtrom.c", SearchOption.AllDirectories).OrderByDescending(p => p).FirstOrDefault();
        }

        /// <summary>Boot manager binaries for a ROM under a folder (plpbtrom.bin files; plpbt.bin reboots on Esc instead of returning).</summary>
        public static List<string> FindPayloads(string dir)
        {
            if (dir == null || !Directory.Exists(dir)) return new List<string>();
            return Directory.EnumerateFiles(dir, "plpbtrom*.bin", SearchOption.AllDirectories)
                .OrderBy(p => p.IndexOf("plpbtrom-", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
                .ThenBy(p => p.IndexOf("experimental", StringComparison.OrdinalIgnoreCase) >= 0 || p.IndexOf("pcmcia", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0)
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ---------------------------------------------------------------- build (plpbtrom main)

        public static byte[] Build(Template t, byte[] payload, RomOptions o)
        {
            if (t == null) throw new ArgumentNullException("t");
            CheckBin(payload);
            byte[] body = o.Compress ? Lzari.Encode(payload) : payload;
            int used = t.Header.Length + (o.Compress ? t.Decoder.Length : 0) + body.Length;
            if (o.Size < 0 || o.Size % 512 != 0) throw new ArgumentException("ROM size must be a multiple of 512 bytes.");
            int full = o.Size > 0 ? o.Size : ((used + 511) / 512) * 512;
            if (used > full) throw new InvalidOperationException(string.Format("The ROM needs {0} bytes, more than the size set ({1}).", used, full));
            if (full / 512 > 255) throw new InvalidOperationException("The ROM is larger than 127.5 KB.");
            var r = new byte[full];
            Buffer.BlockCopy(t.Header, 0, r, 0, t.Header.Length);
            int p = t.Header.Length;
            if (o.Compress) { Buffer.BlockCopy(t.Decoder, 0, r, p, t.Decoder.Length); p += t.Decoder.Length; }
            Buffer.BlockCopy(body, 0, r, p, body.Length);
            r[0x02] = (byte)(full >> 9);
            r[0x2C] = (byte)(full >> 9);
            if (o.VendorId != 0) { r[0x20] = (byte)o.VendorId; r[0x21] = (byte)(o.VendorId >> 8); }
            if (o.DeviceId != 0) { r[0x22] = (byte)o.DeviceId; r[0x23] = (byte)(o.DeviceId >> 8); }
            r[FlagForceInt] = (byte)(o.ForceInt ? 1 : 0);
            r[FlagInt18] = (byte)(o.Int18 ? 1 : 0);
            r[FlagHidden] = (byte)(o.Hidden ? 1 : 0);
            r[FlagDisable] = (byte)(o.AllowDisable ? 1 : 0);
            r[13] = 0;
            int sum = 0;
            for (int i = 0; i < full; i++) sum += r[i];
            r[13] = (byte)(0x100 - (sum & 0xFF));
            return r;
        }

        /// <summary>Reads a Plop ROM: its flags, ids and, when the header matches the template, the boot manager and its settings.</summary>
        public static Info Inspect(byte[] rom, Template t)
        {
            if (!IsPlop(rom)) return null;
            var info = new Info
            {
                VendorId = BitConverter.ToUInt16(rom, 0x20), DeviceId = BitConverter.ToUInt16(rom, 0x22),
                Options = new RomOptions
                {
                    VendorId = BitConverter.ToUInt16(rom, 0x20), DeviceId = BitConverter.ToUInt16(rom, 0x22),
                    ForceInt = rom[FlagForceInt] != 0, Int18 = rom[FlagInt18] != 0, Hidden = rom[FlagHidden] != 0, AllowDisable = rom[FlagDisable] != 0,
                    Size = rom[2] * 512,
                },
            };
            try
            {
                int hdr = t != null ? t.Header.Length : 0;
                if (hdr > 0 && t.Decoder.Length > 16 && rom.Length > hdr + t.Decoder.Length + 4 && SameBytes(rom, hdr, t.Decoder, 16))
                {
                    info.Compressed = true;
                    info.Payload = Lzari.Decode(rom, hdr + t.Decoder.Length);
                }
                else if (hdr > 0 && rom.Length > hdr + ConfigOffset + 1280)
                {
                    // Strip only known padding after the payload trailer. Unknown
                    // versions keep every byte, including any meaningful zeros.
                    int end = rom.Length;
                    while (end > hdr && rom[end - 1] == 0) end--;
                    if (end < hdr + PayloadEnd.Length || !SameBytes(rom, end - PayloadEnd.Length, PayloadEnd, PayloadEnd.Length))
                        end = rom.Length;
                    var p = new byte[end - hdr];
                    Buffer.BlockCopy(rom, hdr, p, 0, p.Length);
                    info.Payload = p;
                }
                if (info.Payload != null)
                {
                    info.Config = Config.Read(info.Payload);
                    info.Version = VersionOf(info.Payload);
                }
            }
            catch (Exception) { info.Payload = null; info.Config = null; }
            info.Options.Compress = info.Compressed;
            return info;
        }

        private static bool SameBytes(byte[] a, int at, byte[] b, int n)
        {
            for (int i = 0; i < n; i++) if (a[at + i] != b[i]) return false;
            return true;
        }

        private static int IndexOf(byte[] d, byte[] pat, int from, int limit)
        {
            int end = Math.Min(d.Length - pat.Length, limit);
            for (int i = from; i <= end; i++)
            {
                int k = 0;
                while (k < pat.Length && d[i + k] == pat[k]) k++;
                if (k == pat.Length) return i;
            }
            return -1;
        }

        // ---------------------------------------------------------------- boot device label

        /// <summary>
        /// The "LAN" entry of the First/Second/Third Boot Device option list in _EN_CODE.BIN (the list with CDROM in it).
        /// The BIOS boots Plop through it, because the ROM's PnP header says it is a network boot device (BEV).
        /// Returns the offset and padded width, or -1.
        /// </summary>
        public static int FindBootLabel(byte[] lang, string label, out int width)
        {
            width = 0;
            if (lang == null) return -1;
            byte[] key = Encoding.ASCII.GetBytes(label);
            for (int i = 1; i + key.Length < lang.Length; i++)
            {
                if (lang[i - 1] != 0 || !SameBytes(lang, i, key, key.Length)) continue;
                int e = i + key.Length;
                while (e < lang.Length && lang[e] == 0x20) e++;
                if (e >= lang.Length || lang[e] != 0) continue;
                int w = e - i;
                // the boot device list: CDROM within the 12 entries before it, all padded to the same width
                int from = Math.Max(0, i - 16 * (w + 1));
                string before = Encoding.ASCII.GetString(lang, from, i - from);
                if (before.IndexOf("CDROM", StringComparison.Ordinal) < 0) continue;
                width = w;
                return i;
            }
            return -1;
        }

        public const string LanRomItem = "LAN Boot ROM";
        public const string PlopRomItem = "PlopBoot ROM";

        /// <summary>
        /// Offsets of the setup item "LAN Boot ROM" (Abit: "- LAN Boot ROM" sub-item, "Lan" on the NF7-S2G) in _EN_CODE.BIN,
        /// or of "PlopBoot ROM" (X1's name, same length) with plop true. Empty on boards whose item is named otherwise
        /// (ASUS, DFI): the rename is then not offered.
        /// </summary>
        public static List<int> FindLanRomItem(byte[] lang, bool plop)
        {
            var r = new List<int>();
            if (lang == null) return r;
            byte[] a = Encoding.ASCII.GetBytes(plop ? PlopRomItem : LanRomItem);
            for (int i = 1; i + a.Length < lang.Length; i++)
            {
                if (lang[i + a.Length] != 0) continue;
                bool same = true;
                for (int k = 0; k < a.Length && same; k++)
                    same = lang[i + k] == a[k] || (!plop && k == 1 && lang[i + k] == (byte)'a') || (!plop && k == 2 && lang[i + k] == (byte)'n' && lang[i + 1] == (byte)'a');
                if (!same) continue;
                // a whole label: NUL before it, or the sub-item prefix (C4h or '-', then a space) after a NUL
                bool whole = lang[i - 1] == 0 || (i >= 3 && lang[i - 1] == 0x20 && (lang[i - 2] == 0xC4 || lang[i - 2] == (byte)'-') && lang[i - 3] == 0);
                if (whole) r.Add(i);
            }
            return r;
        }

        /// <summary>Renames the LAN boot ROM setup item in place (same length); null when it isn't there.</summary>
        public static byte[] RenameLanRomItem(byte[] lang, bool toPlop)
        {
            var at = FindLanRomItem(lang, !toPlop);
            if (at.Count == 0) return null;
            byte[] r = (byte[])lang.Clone();
            byte[] t = Encoding.ASCII.GetBytes(toPlop ? PlopRomItem : LanRomItem);
            foreach (int i in at) Buffer.BlockCopy(t, 0, r, i, t.Length);
            return r;
        }

        public const string LanLabel = "LAN";
        public const string PlopLabel = "USB (Plop)";

        /// <summary>Renames the boot device entry in place (same width); returns the new _EN_CODE or null when not found.</summary>
        public static byte[] RenameBootLabel(byte[] lang, string from, string to)
        {
            int w;
            int at = FindBootLabel(lang, from, out w);
            if (at < 0) return null;
            if (to.Length > w) throw new InvalidOperationException(string.Format("'{0}' is longer than the boot device entry ({1} characters).", to, w));
            byte[] r = (byte[])lang.Clone();
            byte[] t = Encoding.ASCII.GetBytes(to.PadRight(w));
            Buffer.BlockCopy(t, 0, r, at, w);
            return r;
        }
    }

    /// <summary>
    /// LZARI (Haruhiko Okumura, 1989; "use, distribute, and modify this program freely"), as modified by Elmar Hanlhofer
    /// for plpbtrom: 4-byte little-endian length, then LZSS (N 4096, F 60) with adaptive arithmetic coding. Same output.
    /// </summary>
    public sealed class Lzari
    {
        private const int N = 4096, F = 60, Threshold = 2, Nil = N;
        private const int M = 15;
        private const uint Q1 = 1u << M, Q2 = 2 * Q1, Q3 = 3 * Q1, Q4 = 4 * Q1, MaxCum = Q1 - 1;
        private const int NChar = 256 - Threshold + F;

        private readonly byte[] textBuf = new byte[N + F - 1];
        private int matchPosition, matchLength;
        private readonly int[] lson = new int[N + 1], rson = new int[N + 257], dad = new int[N + 1];
        private uint low, high = Q4, value;
        private int shifts;
        private readonly int[] charToSym = new int[NChar], symToChar = new int[NChar + 1];
        private readonly uint[] symFreq = new uint[NChar + 1], symCum = new uint[NChar + 1], positionCum = new uint[N + 1];

        private readonly List<byte> output = new List<byte>();
        private uint putBuffer, putMask = 128;
        private byte[] input; private int inOfs;
        private uint getBuffer, getMask;

        public static byte[] Encode(byte[] data) { return new Lzari().DoEncode(data); }
        public static byte[] Decode(byte[] src, int offset) { return new Lzari().DoDecode(src, offset); }

        private void PutBit(int bit)
        {
            if (bit != 0) putBuffer |= putMask;
            if ((putMask >>= 1) == 0) { output.Add((byte)putBuffer); putBuffer = 0; putMask = 128; }
        }

        private void FlushBitBuffer() { for (int i = 0; i < 7; i++) PutBit(0); }

        private int GetBit()
        {
            if ((getMask >>= 1) == 0) { getBuffer = inOfs < input.Length ? input[inOfs] : 0u; inOfs++; getMask = 128; }
            return (getBuffer & getMask) != 0 ? 1 : 0;
        }

        private void InitTree()
        {
            for (int i = N + 1; i <= N + 256; i++) rson[i] = Nil;
            for (int i = 0; i < N; i++) dad[i] = Nil;
        }

        private void InsertNode(int r)
        {
            int i, p, cmp = 1, temp;
            p = N + 1 + textBuf[r];
            rson[r] = lson[r] = Nil; matchLength = 0;
            for (; ; )
            {
                if (cmp >= 0)
                {
                    if (rson[p] != Nil) p = rson[p];
                    else { rson[p] = r; dad[r] = p; return; }
                }
                else
                {
                    if (lson[p] != Nil) p = lson[p];
                    else { lson[p] = r; dad[r] = p; return; }
                }
                for (i = 1; i < F; i++)
                    if ((cmp = textBuf[r + i] - textBuf[p + i]) != 0) break;
                if (i > Threshold)
                {
                    if (i > matchLength)
                    {
                        matchPosition = (r - p) & (N - 1);
                        if ((matchLength = i) >= F) break;
                    }
                    else if (i == matchLength)
                    {
                        if ((temp = (r - p) & (N - 1)) < matchPosition) matchPosition = temp;
                    }
                }
            }
            dad[r] = dad[p]; lson[r] = lson[p]; rson[r] = rson[p];
            dad[lson[p]] = r; dad[rson[p]] = r;
            if (rson[dad[p]] == p) rson[dad[p]] = r; else lson[dad[p]] = r;
            dad[p] = Nil;
        }

        private void DeleteNode(int p)
        {
            int q;
            if (dad[p] == Nil) return;
            if (rson[p] == Nil) q = lson[p];
            else if (lson[p] == Nil) q = rson[p];
            else
            {
                q = lson[p];
                if (rson[q] != Nil)
                {
                    do { q = rson[q]; } while (rson[q] != Nil);
                    rson[dad[q]] = lson[q]; dad[lson[q]] = dad[q];
                    lson[q] = lson[p]; dad[lson[p]] = q;
                }
                rson[q] = rson[p]; dad[rson[p]] = q;
            }
            dad[q] = dad[p];
            if (rson[dad[p]] == p) rson[dad[p]] = q; else lson[dad[p]] = q;
            dad[p] = Nil;
        }

        private void StartModel()
        {
            symCum[NChar] = 0;
            for (int sym = NChar; sym >= 1; sym--)
            {
                int ch = sym - 1;
                charToSym[ch] = sym; symToChar[sym] = ch;
                symFreq[sym] = 1;
                symCum[sym - 1] = symCum[sym] + symFreq[sym];
            }
            symFreq[0] = 0;
            positionCum[N] = 0;
            for (int i = N; i >= 1; i--) positionCum[i - 1] = positionCum[i] + (uint)(10000 / (i + 200));
        }

        private void UpdateModel(int sym)
        {
            int i;
            if (symCum[0] >= MaxCum)
            {
                uint c = 0;
                for (i = NChar; i > 0; i--) { symCum[i] = c; c += (symFreq[i] = (symFreq[i] + 1) >> 1); }
                symCum[0] = c;
            }
            for (i = sym; symFreq[i] == symFreq[i - 1]; i--) { }
            if (i < sym)
            {
                int chI = symToChar[i], chSym = symToChar[sym];
                symToChar[i] = chSym; symToChar[sym] = chI;
                charToSym[chI] = sym; charToSym[chSym] = i;
            }
            symFreq[i]++;
            while (--i >= 0) symCum[i]++;
        }

        private void Output(int bit)
        {
            PutBit(bit);
            for (; shifts > 0; shifts--) PutBit(bit == 0 ? 1 : 0);
        }

        private void Normalize()
        {
            for (; ; )
            {
                if (high <= Q2) Output(0);
                else if (low >= Q2) { Output(1); low -= Q2; high -= Q2; }
                else if (low >= Q1 && high <= Q3) { shifts++; low -= Q1; high -= Q1; }
                else break;
                low += low; high += high;
            }
        }

        private void EncodeChar(int ch)
        {
            int sym = charToSym[ch];
            ulong range = high - low;
            high = low + (uint)(range * symCum[sym - 1] / symCum[0]);
            low += (uint)(range * symCum[sym] / symCum[0]);
            Normalize();
            UpdateModel(sym);
        }

        private void EncodePosition(int position)
        {
            ulong range = high - low;
            high = low + (uint)(range * positionCum[position] / positionCum[0]);
            low += (uint)(range * positionCum[position + 1] / positionCum[0]);
            Normalize();
        }

        private void EncodeEnd()
        {
            shifts++;
            Output(low < Q1 ? 0 : 1);
            FlushBitBuffer();
        }

        private byte[] DoEncode(byte[] data)
        {
            int size = data.Length;
            output.Add((byte)size); output.Add((byte)(size >> 8)); output.Add((byte)(size >> 16)); output.Add((byte)(size >> 24));
            if (size == 0) return output.ToArray();
            StartModel(); InitTree();
            int inPos = 0, s = 0, r = N - F, len, i;
            for (i = s; i < r; i++) textBuf[i] = 0x20;
            for (len = 0; len < F && inPos < size; len++) textBuf[r + len] = data[inPos++];
            for (i = 1; i <= F; i++) InsertNode(r - i);
            InsertNode(r);
            do
            {
                if (matchLength > len) matchLength = len;
                if (matchLength <= Threshold) { matchLength = 1; EncodeChar(textBuf[r]); }
                else { EncodeChar(255 - Threshold + matchLength); EncodePosition(matchPosition - 1); }
                int last = matchLength;
                for (i = 0; i < last && inPos < size; i++)
                {
                    byte c = data[inPos++];
                    DeleteNode(s); textBuf[s] = c;
                    if (s < F - 1) textBuf[s + N] = c;
                    s = (s + 1) & (N - 1);
                    r = (r + 1) & (N - 1);
                    InsertNode(r);
                }
                while (i++ < last)
                {
                    DeleteNode(s);
                    s = (s + 1) & (N - 1);
                    r = (r + 1) & (N - 1);
                    if (--len != 0) InsertNode(r);
                }
            } while (len > 0);
            EncodeEnd();
            return output.ToArray();
        }

        private static int BsrcSym(uint[] cum, uint x)
        {
            int i = 1, j = NChar;
            while (i < j) { int k = (i + j) / 2; if (cum[k] > x) i = k + 1; else j = k; }
            return i;
        }

        private static int BsrcPos(uint[] cum, uint x)
        {
            int i = 1, j = N;
            while (i < j) { int k = (i + j) / 2; if (cum[k] > x) i = k + 1; else j = k; }
            return i - 1;
        }

        private void DecodeNormalize()
        {
            for (; ; )
            {
                if (low >= Q2) { value -= Q2; low -= Q2; high -= Q2; }
                else if (low >= Q1 && high <= Q3) { value -= Q1; low -= Q1; high -= Q1; }
                else if (high > Q2) break;
                low += low; high += high;
                value = 2 * value + (uint)GetBit();
            }
        }

        private byte[] DoDecode(byte[] src, int offset)
        {
            if (src.Length < offset + 4) throw new InvalidOperationException("LZARI data is cut off.");
            input = src; inOfs = offset + 4;
            long size = BitConverter.ToUInt32(src, offset);
            if (size <= 0 || size > 1 << 20) throw new InvalidOperationException("Not LZARI data (length " + size + ").");
            var outBuf = new byte[size];
            for (int k = 0; k < M + 2; k++) value = 2 * value + (uint)GetBit();
            StartModel();
            for (int k = 0; k < N - F; k++) textBuf[k] = 0x20;
            int r = N - F, count = 0;
            while (count < size)
            {
                ulong range = high - low;
                int sym = BsrcSym(symCum, (uint)(((value - low + 1) * (ulong)symCum[0] - 1) / range));
                high = low + (uint)(range * symCum[sym - 1] / symCum[0]);
                low += (uint)(range * symCum[sym] / symCum[0]);
                DecodeNormalize();
                int c = symToChar[sym];
                UpdateModel(sym);
                if (c < 256)
                {
                    outBuf[count++] = (byte)c; textBuf[r++] = (byte)c; r &= N - 1;
                }
                else
                {
                    range = high - low;
                    int pos = BsrcPos(positionCum, (uint)(((value - low + 1) * (ulong)positionCum[0] - 1) / range));
                    high = low + (uint)(range * positionCum[pos] / positionCum[0]);
                    low += (uint)(range * positionCum[pos + 1] / positionCum[0]);
                    DecodeNormalize();
                    int i = (r - pos - 1) & (N - 1);
                    int j = c - 255 + Threshold;
                    for (int k = 0; k < j && count < size; k++)
                    {
                        byte b = textBuf[(i + k) & (N - 1)];
                        outBuf[count++] = b; textBuf[r++] = b; r &= N - 1;
                    }
                }
                if (inOfs > src.Length + 8) throw new InvalidOperationException("LZARI data is cut off.");
            }
            return outBuf;
        }
    }
}
