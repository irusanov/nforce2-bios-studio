using System;
using System.Text;
using System.Text.RegularExpressions;

namespace NF2BiosTool.Core
{
    /// <summary>Legacy x86 option ROM (55AAh) information and checksum helpers.</summary>
    public sealed class OptionRom
    {
        public bool HasSignature { get; private set; }
        public int DeclaredSize { get; private set; }
        public int PciImageSize { get; private set; }
        public int FileSize { get; private set; }
        public int ChecksumSize { get; private set; }
        public bool DeclaredChecksumOk { get; private set; }
        public bool ChecksumOk { get; private set; }
        public bool HasPcir { get; private set; }
        private int pcirOffset, pcirLength;
        public ushort VendorId { get; private set; }
        public ushort DeviceId { get; private set; }
        public int ClassCode { get; private set; }
        public byte CodeType { get; private set; }
        public string Version { get; private set; }
        public string Title { get; private set; }

        public bool IsPci { get { return HasSignature && HasPcir; } }

        public static OptionRom Parse(byte[] d)
        {
            var r = new OptionRom { FileSize = d.Length };
            if (d.Length < 3 || d[0] != 0x55 || d[1] != 0xAA) return r;

            r.HasSignature = true;
            r.DeclaredSize = d[2] * 512;

            int len = Math.Min(r.DeclaredSize, d.Length);
            int sum = 0;
            for (int i = 0; i < len; i++) sum += d[i];
            r.ChecksumSize = r.DeclaredSize;
            r.DeclaredChecksumOk = r.DeclaredSize > 0 && r.DeclaredSize <= d.Length && (sum & 0xFF) == 0;
            r.ChecksumOk = r.DeclaredChecksumOk;

            if (d.Length >= 0x1A)
            {
                int p = BitConverter.ToUInt16(d, 0x18);
                if (p > 0 && p + 0x18 <= d.Length && d[p] == 'P' && d[p + 1] == 'C' && d[p + 2] == 'I' && d[p + 3] == 'R')
                {
                    r.HasPcir = true;
                    r.pcirOffset = p;
                    r.pcirLength = BitConverter.ToUInt16(d, p + 0x0A);
                    r.PciImageSize = BitConverter.ToUInt16(d, p + 0x10) * 512;
                    if (r.PciImageSize > d.Length) r.ChecksumOk = false;
                    r.VendorId = BitConverter.ToUInt16(d, p + 4);
                    r.DeviceId = BitConverter.ToUInt16(d, p + 6);
                    r.ClassCode = d[p + 0x0D] | d[p + 0x0E] << 8 | d[p + 0x0F] << 16;
                    r.CodeType = d[p + 0x14];
                }
            }

            // NF7D_27 4250.bin has a 42 KiB PCI image and a separate checksum
            // at the end of its 48 KiB container. Never infer this from a zero
            // full-file sum alone. PCIR IDs can change when rebinding a ROM.
            if (!r.DeclaredChecksumOk && r.IsPaddedSiliconImage(d))
            {
                r.ChecksumSize = d.Length;
                for (int i = len; i < d.Length; i++) sum += d[i];
                r.ChecksumOk = (sum & 255) == 0;
            }
            ScanStrings(d, r);
            return r;
        }

        private bool IsPaddedSiliconImage(byte[] data)
        {
            if (!IsPci || FileSize != 0xC000 || DeclaredSize != 0xA800 || PciImageSize != DeclaredSize ||
                BitConverter.ToUInt16(data, 0x18) != 0x3A || CodeType != 0 ||
                Encoding.ASCII.GetString(data, 6, 13) != "SILICON IMAGE" ||
                Encoding.ASCII.GetString(data, 0x1C, 4) != "SIMG" ||
                Encoding.ASCII.GetString(data, 0x28, 6) != "4.2.50") return false;
            for (int i = DeclaredSize; i < FileSize - 1; i++)
                if (data[i] != 0xFF) return false;
            return true;
        }

        private static void ScanStrings(byte[] d, OptionRom r)
        {
            int limit = Math.Min(d.Length, 0x4000);
            var text = new StringBuilder();
            var strings = new System.Collections.Generic.List<string>();

            for (int i = 0; i < limit; i++)
            {
                byte b = d[i];
                if (b >= 0x20 && b < 0x7F)
                {
                    text.Append((char)b);
                }
                else
                {
                    if (text.Length >= 5) strings.Add(text.ToString().Trim());
                    text.Clear();
                }
            }

            var verRx = new Regex(@"(?:v|ver\.?|version)?\s*(\d+\.\d+(?:\.\d+){0,2})", RegexOptions.IgnoreCase);
            foreach (string s in strings)
            {
                if (r.Title == null && Regex.IsMatch(s, "[A-Za-z]{4,}") && !s.StartsWith("PCIR")) r.Title = s;

                var m = verRx.Match(s);
                if (r.Version == null && m.Success)
                {
                    r.Version = m.Groups[1].Value;
                    if (Regex.IsMatch(s, "[A-Za-z]{3,}")) r.Title = s;
                }
            }
        }

        /// <summary>
        /// Missing bytes cannot be reconstructed by repairing the checksum.
        /// </summary>
        public void RequireComplete(bool requirePci = false)
        {
            if (!HasSignature) throw new InvalidOperationException("Not an option ROM (no 55AAh signature).");
            if (requirePci && !IsPci)
                throw new InvalidOperationException("A PCI slot requires a PCI data structure (PCIR).");
            if (IsPci && CodeType != 0)
                throw new InvalidOperationException(string.Format("Unsupported PCI code type {0:X2}h. The first image must be legacy x86 (00h).", CodeType));
            if (DeclaredSize == 0) throw new InvalidOperationException("Option ROM declares a size of 0.");
            int required = Math.Max(DeclaredSize, PciImageSize);
            if (FileSize < required)
                throw new InvalidOperationException(string.Format("Truncated option ROM. Expected at least {0} bytes, found {1}.", required, FileSize));
            if (IsPci && (pcirOffset < 0x1A || pcirLength < 0x18 ||
                pcirOffset + pcirLength > Math.Min(DeclaredSize, PciImageSize)))
                throw new InvalidOperationException("Invalid PCIR length or location in the first PCI image.");
        }

        /// <summary>
        /// A copy of a PCI option ROM with other vendor/device ids in its PCI data structure (PCIR), checksum fixed: how a
        /// boot manager such as Plop is bound to a device of the board so the BIOS runs it for that device.
        /// </summary>
        public static byte[] WithIds(byte[] d, ushort vendor, ushort device)
        {
            var info = Parse(d);
            info.RequireComplete(requirePci: true);
            byte[] r = (byte[])d.Clone();
            int p = BitConverter.ToUInt16(r, 0x18);
            r[p + 4] = (byte)vendor; r[p + 5] = (byte)(vendor >> 8);
            r[p + 6] = (byte)device; r[p + 7] = (byte)(device >> 8);
            UpdateChecksum(r, info.ChecksumSize);
            return r;
        }

        public static byte[] FixChecksum(byte[] d)
        {
            var info = Parse(d);
            info.RequireComplete();
            byte[] r = (byte[])d.Clone();
            UpdateChecksum(r, info.ChecksumSize);
            return r;
        }

        private static void UpdateChecksum(byte[] r, int size)
        {
            // Plop reserves a header byte. The last byte may be payload.
            int offset = PlopRom.IsPlop(r) && BitConverter.ToUInt16(r, 0x18) == 0x1C ? 13 : size - 1;
            r[offset] = 0;
            int sum = 0;
            for (int i = 0; i < size; i++) sum += r[i];
            r[offset] = unchecked((byte)-sum);
        }

        public string Describe()
        {
            if (!HasSignature) return "no 55AAh signature";
            var sb = new StringBuilder();
            if (HasPcir) sb.AppendFormat("PCI {0:X4}:{1:X4} class {2:X6}, ", VendorId, DeviceId, ClassCode);
            else sb.Append("ISA/legacy, ");
            sb.AppendFormat("{0} KB", DeclaredSize / 1024.0);
            if (Version != null) sb.AppendFormat(", v{0}", Version);
            if (ChecksumSize != DeclaredSize)
                sb.AppendFormat(", {0} KB module checksum {1}, declared image checksum BAD", ChecksumSize / 1024, ChecksumOk ? "OK" : "BAD");
            else sb.Append(ChecksumOk ? ", checksum OK" : ", checksum BAD");
            return sb.ToString();
        }
    }
}
