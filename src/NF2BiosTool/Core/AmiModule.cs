using System;
using System.Collections.Generic;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// One part of an AMIBIOS 8 image. Parts are chained from the top of the module area
    /// downwards; each header points to the next (lower) one.
    ///
    /// Header, 0Ch bytes for stored parts or 14h bytes for compressed ones:
    ///   00  previous part address, offset (low word, 0..Fh) and segment (high word); FFFF:FFFF ends the chain
    ///   04  slot size (compressed size rounded up to 4, or the stored size); FFFFh/0 when larger, see below.
    ///       Counted from 0Ch for every part, so for compressed ones it includes the two size fields
    ///   06  part id (20h PCI option ROM, 1Bh SLAB, 04h setup...)
    ///   07  flags, 80h = stored (not compressed)
    ///   08  RealCS: PCI vendor | device &lt;&lt; 16 for part 20h, language for 21h
    ///   0C  compressed size, including this field and the next (compressed parts)
    ///   10  expanded size (compressed parts)
    /// The 8 bytes before the header hold the slot size as a dword and a dword that makes the
    /// sum of those 8 bytes, the header and the slot zero. AMI's tools write it; the BIOS only reads
    /// the size, for parts too large for the 16-bit field.
    /// </summary>
    public sealed class AmiModule : BiosModule
    {
        public const int StoredHeaderSize = 0x0C;
        public const int CompressedHeaderSize = 0x14;
        public const byte PciRomId = 0x20;
        public const byte ImageInfoId = 0x80;

        private static readonly Dictionary<byte, string> PartNames = new Dictionary<byte, string>
        {
            { 0x00, "POST" }, { 0x01, "Setup Server" }, { 0x02, "Runtime" }, { 0x03, "DIM" },
            { 0x04, "Setup Client" }, { 0x05, "Remote Server" }, { 0x06, "DMI Data" }, { 0x07, "Green PC" },
            { 0x08, "Interface" }, { 0x09, "MP" }, { 0x0A, "Notebook" }, { 0x0B, "Int 10h" },
            { 0x0C, "ROM-ID" }, { 0x0D, "Int 13h" }, { 0x0E, "OEM Logo" }, { 0x0F, "ACPI Table" },
            { 0x10, "ACPI AML" }, { 0x11, "CPU Microcode" }, { 0x12, "Configuration" }, { 0x13, "DMI Code" },
            { 0x14, "System Health" }, { 0x15, "Memory Sizing" }, { 0x16, "Memory Test" }, { 0x17, "Debug" },
            { 0x18, "ADM (Display Manager)" }, { 0x19, "ADM Font" }, { 0x1A, "Small Logo" }, { 0x1B, "SLAB" },
            { 0x1C, "BCP Info" }, { 0x1D, "Dual Logo" }, { 0x1E, "Intel OSB" }, { 0x20, "PCI option ROM" },
            { 0x21, "Multilanguage" }, { 0x22, "User defined" }, { 0x23, "ASCII Font" }, { 0x24, "BIG5 Font" },
            { 0x25, "OEM Logo" }, { 0x2A, "User ROM" }, { 0x2B, "PXE Code" }, { 0x2C, "AMI Font" },
            { 0x2E, "User ROM" }, { 0x2F, "Serial Redirection" }, { 0x30, "Font Database" }, { 0x31, "OEM Logo Data" },
            { 0x32, "Graphic Logo Code" }, { 0x33, "Graphic Logo Data" }, { 0x34, "Action Logo Code" }, { 0x35, "Action Logo Data" },
            { 0x37, "Online Menu" }, { 0x80, "Image Info" },
        };

        // Parts the BIOS or its setup cannot run without: they may be replaced, not removed. Setup draws its screens
        // with the display manager and its font (18h, 19h) and takes every text from the language part (21h).
        private static readonly HashSet<byte> EssentialIds = new HashSet<byte> { 0x00, 0x01, 0x02, 0x04, 0x08, 0x0C, 0x18, 0x19, 0x1B, 0x21, 0x80 };

        private byte[] stored;        // compressed or stored bytes
        private byte[] decompressed;

        public byte PartId { get; private set; }
        public byte Flags { get; private set; }
        public uint RealCS { get; private set; }
        public bool IsCompressed { get { return (Flags & 0x80) == 0; } }

        /// <summary>Header position in the image it was loaded from, or -1 for new parts.</summary>
        public int HeaderOffset { get; private set; } = -1;

        /// <summary>Slot size from the original header (may be larger than the data).</summary>
        public int OriginalSlot { get; private set; }

        public byte[] StoredData { get { return stored; } }

        public int HeaderSize { get { return IsCompressed ? CompressedHeaderSize : StoredHeaderSize; } }

        /// <summary>Data size as the header gives it: everything after the first 0Ch bytes, with the size fields of a compressed part.</summary>
        public int DataSize { get { return HeaderSize - StoredHeaderSize + stored.Length; } }

        /// <summary>Bytes from the end of the 0Ch byte header to the end of the part.</summary>
        public int SlotSize { get { return IsCompressed ? (DataSize + 3) & ~3 : DataSize; } }

        /// <summary>Header and slot together.</summary>
        public int TotalSize { get { return StoredHeaderSize + SlotSize; } }

        public ushort PciVendor { get { return (ushort)(RealCS & 0xFFFF); } }
        public ushort PciDevice { get { return (ushort)(RealCS >> 16); } }

        public override int PackedLength { get { return stored.Length; } }
        public override bool IsNew { get { return HeaderOffset < 0; } }
        public override bool IsEssential { get { return EssentialIds.Contains(PartId); } }
        public override string TypeIdText { get { return PartId.ToString("X2") + "h"; } }

        public override ModuleKind Kind
        {
            get
            {
                if (PartId == PciRomId) return ModuleKind.PciRom;
                if (PartId == 0x1B || PartId == 0x00 || PartId == 0x08) return ModuleKind.SystemBios;
                return ModuleKind.Other;
            }
        }

        public override string TypeName
        {
            get
            {
                string name;
                if (!PartNames.TryGetValue(PartId, out name)) name = "Unknown";
                if (PartId == PciRomId) return string.Format("{0} {1:X4}:{2:X4}", name, PciVendor, PciDevice);
                if (PartId == 0x21)
                {
                    char a = (char)((RealCS >> 8) & 0xFF), b = (char)(RealCS & 0xFF);
                    if (char.IsLetter(a) && char.IsLetter(b)) return string.Format("{0} ({1}{2})", name, a, b);
                }
                return name;
            }
        }

        private AmiModule() { }

        /// <summary>Parses the part header at <paramref name="h"/>; returns the address of the next part or -1.</summary>
        internal static AmiModule Parse(byte[] d, int h, int baseAddress, out int previous)
        {
            if (h < 8 || h + StoredHeaderSize > d.Length) throw new FormatException(string.Format("AMI part header out of range at {0:X}h", h));

            ushort preLo = BitConverter.ToUInt16(d, h);
            ushort preHi = BitConverter.ToUInt16(d, h + 2);
            int csize = BitConverter.ToUInt16(d, h + 4);

            var m = new AmiModule
            {
                PartId = d[h + 6],
                Flags = d[h + 7],
                RealCS = BitConverter.ToUInt32(d, h + 8),
                HeaderOffset = h,
                OriginalSlot = csize,
            };

            int dataStart, length;
            if (m.IsCompressed)
            {
                if (h + CompressedHeaderSize > d.Length) throw new FormatException("AMI part header truncated");
                length = BitConverter.ToInt32(d, h + 0x0C) - (CompressedHeaderSize - StoredHeaderSize);
                m.OriginalSize = BitConverter.ToInt32(d, h + 0x10);
                dataStart = h + CompressedHeaderSize;
            }
            else
            {
                length = csize;
                if (length == 0 || length == 0xFFFF) length = BitConverter.ToInt32(d, h - 8);
                m.OriginalSize = length;
                dataStart = h + StoredHeaderSize;
            }

            if (length < 0 || dataStart + length > d.Length || m.OriginalSize < 0 || m.OriginalSize > 0x400000)
                throw new FormatException(string.Format("AMI part {0:X2}h at {1:X}h has an invalid size", m.PartId, h));

            m.stored = new byte[length];
            Buffer.BlockCopy(d, dataStart, m.stored, 0, length);
            m.Name = m.DefaultName();

            previous = preLo == 0xFFFF || preHi == 0xFFFF ? -1 : (preHi << 4) + preLo - baseAddress;
            return m;
        }

        public static AmiModule CreatePciRom(OptionRom info, byte[] data)
        {
            info = OptionRom.Parse(data);
            info.RequireComplete(requirePci: true);
            var m = new AmiModule
            {
                PartId = PciRomId,
                Flags = 0x00, // compressed
                RealCS = (uint)(info.VendorId | info.DeviceId << 16),
            };
            m.SetData(data);
            m.Name = m.DefaultName();
            return m;
        }

        private string DefaultName()
        {
            if (PartId == PciRomId) return string.Format("PCI ROM {0:X4}:{1:X4}", PciVendor, PciDevice);
            string name;
            return PartNames.TryGetValue(PartId, out name) ? name : "Part " + PartId.ToString("X2") + "h";
        }

        public override byte[] GetData()
        {
            if (decompressed == null)
            {
                decompressed = IsCompressed ? Lh5.Decode(stored, OriginalSize) : (byte[])stored.Clone();
            }
            return (byte[])decompressed.Clone();
        }

        public void SetData(byte[] data) => SetData(data, allowLegacy: false);

        internal void SetData(byte[] data, bool allowLegacy)
        {
            if (Kind == ModuleKind.PciRom)
                OptionRom.Parse(data).RequireComplete(requirePci: !allowLegacy);
            if (IsCompressed)
            {
                byte[] comp = Lh5.Encode(data);
                byte[] check = Lh5.Decode(comp, data.Length);
                for (int i = 0; i < data.Length; i++)
                {
                    if (check[i] != data[i]) throw new InvalidOperationException("LH5 encoder self-check failed for " + Name);
                }
                stored = comp;
            }
            else
            {
                stored = (byte[])data.Clone();
            }

            OriginalSize = data.Length;
            decompressed = (byte[])data.Clone();
            IsModified = true;
        }

        /// <summary>Writes the 8 byte record, the header and the slot at <paramref name="h"/>.</summary>
        internal void Write(byte[] d, int h, int previousAddress, int baseAddress)
        {
            int slot = SlotSize;

            if (previousAddress < 0)
            {
                d[h] = 0xFF; d[h + 1] = 0xFF; d[h + 2] = 0xFF; d[h + 3] = 0xFF;
            }
            else
            {
                int linear = previousAddress + baseAddress;
                WriteUInt16(d, h, linear & 0xF);
                WriteUInt16(d, h + 2, linear >> 4);
            }

            WriteUInt16(d, h + 4, slot > 0xFFFF ? 0xFFFF : slot);
            d[h + 6] = PartId;
            d[h + 7] = Flags;
            WriteUInt32(d, h + 8, RealCS);

            if (IsCompressed)
            {
                WriteUInt32(d, h + 0x0C, (uint)DataSize);
                WriteUInt32(d, h + 0x10, (uint)OriginalSize);
            }

            int dataStart = h + HeaderSize;
            Buffer.BlockCopy(stored, 0, d, dataStart, stored.Length);
            for (int i = dataStart + stored.Length; i < h + TotalSize; i++) d[i] = 0x00;

            // Record before the header: slot size and a dword that zeroes the dword sum of the record
            WriteUInt32(d, h - 8, (uint)slot);
            UpdateRecordChecksum(d, h, slot);
        }

        /// <summary>Dword sum of the 8 byte record, the 0Ch byte header and the slot; zero when the record is intact.</summary>
        internal static uint RecordSum(byte[] d, int h, int slot)
        {
            return AmiBios.DwordSum(d, h - 8, 8 + StoredHeaderSize + slot);
        }

        internal static void UpdateRecordChecksum(byte[] d, int h, int slot)
        {
            WriteUInt32(d, h - 4, 0);
            uint sum = RecordSum(d, h, slot);
            WriteUInt32(d, h - 4, (uint)-sum);
        }

        internal static void WriteUInt16(byte[] d, int o, int v)
        {
            d[o] = (byte)v;
            d[o + 1] = (byte)(v >> 8);
        }

        internal static void WriteUInt32(byte[] d, int o, uint v)
        {
            d[o] = (byte)v;
            d[o + 1] = (byte)(v >> 8);
            d[o + 2] = (byte)(v >> 16);
            d[o + 3] = (byte)(v >> 24);
        }
    }
}
