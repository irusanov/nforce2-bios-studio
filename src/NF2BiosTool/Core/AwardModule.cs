using System;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// One LZH compressed module of an Award 6.00PG BIOS image (LHA level-1 header).
    ///
    /// Header layout (offsets from the start of the header):
    ///   00     header size, excluding these first 2 bytes
    ///   01     header checksum, 8-bit sum of bytes 02 .. 02 + size
    ///   02-06  method, "-lh5-"
    ///   07-0A  compressed size
    ///   0B-0E  original size
    ///   0F-10  load offset          (LHA: time)
    ///   11-12  type / segment id    (LHA: date), e.g. 5000h system BIOS, 40A4h ISA ROM
    ///   13     attribute (20h)
    ///   14     header level (1)
    ///   15     name length, followed by the name
    ///   +0     CRC-16 of the original data
    ///   +2     OS id (20h)
    ///   +3     next extended header size (0)
    /// The compressed data follows the header, then cbrom writes a 00h byte.
    /// The system BIOS may also carry an 8-bit sum immediately after that byte.
    /// </summary>
    public sealed class AwardModule : BiosModule
    {
        private byte[] decompressed;

        public string Method { get; private set; } = "-lh5-";
        public ushort TypeId { get; set; }
        internal void ChangeIsaSlot(ushort slot)
        {
            TypeId=slot;
            IsModified=true;
        }
        public ushort LoadOffset { get; set; }
        public byte Attribute { get; private set; } = 0x20;
        public byte OsId { get; private set; } = 0x20;
        public ushort Crc { get; private set; }
        public byte[] CompressedData { get; private set; }

        /// <summary>Position of the header in the image it was loaded from, or -1 for new modules.</summary>
        public int ImageOffset { get; internal set; } = -1;

        /// <summary>Header + data + trailing gap bytes as they were in the original image.</summary>
        public int ImageLength { get; internal set; }

        // Keep the source layout across edits, even when recompression moves the trailer.
        internal bool HasSystemChecksum { get; set; }
        internal int TrailerLength { get { return HasSystemChecksum ? 2 : 1; } }

        public int StoredLength { get { return HeaderSizeFor(Name) + CompressedData.Length; } }

        public override ModuleKind Kind { get { return ModuleTypes.KindOf(TypeId); } }

        public override string TypeName { get { return ModuleTypes.Describe(TypeId); } }

        public override string TypeIdText { get { return TypeId.ToString("X4") + "h"; } }

        public override int PackedLength { get { return CompressedData.Length; } }

        public override bool IsNew { get { return ImageOffset < 0; } }

        public override bool IsEssential { get { return TypeId == ModuleTypes.SystemBios; } }

        private AwardModule() { }

        public static int HeaderSizeFor(string name)
        {
            // 2 (size + checksum) + 19 (method .. level) + 1 (name length) + name + 2 (crc) + 1 (os) + 2 (ext size)
            return 2 + 19 + 1 + Encoding.ASCII.GetByteCount(name) + 2 + 1 + 2;
        }

        public static bool IsHeaderAt(byte[] d, int o)
        {
            if (o < 0 || o + 24 > d.Length) return false;
            if (d[o + 2] != '-' || d[o + 3] != 'l' || d[o + 4] != 'h' || d[o + 6] != '-') return false;

            int hs = d[o];
            if (hs < 22 || o + 2 + hs > d.Length) return false;

            int sum = 0;
            for (int i = o + 2; i < o + 2 + hs; i++) sum += d[i];
            if ((sum & 0xFF) != d[o + 1]) return false;

            if (d[o + 20] != 1) return false; // only level-1 headers are used by Award

            return true;
        }

        public static AwardModule Parse(byte[] d, int o)
        {
            if (!IsHeaderAt(d, o)) throw new FormatException(string.Format("No valid LZH header at {0:X}h", o));

            int hs = d[o];
            var m = new AwardModule();
            m.Method = Encoding.ASCII.GetString(d, o + 2, 5);
            int comp = BitConverter.ToInt32(d, o + 7);
            m.OriginalSize = BitConverter.ToInt32(d, o + 11);
            m.LoadOffset = BitConverter.ToUInt16(d, o + 15);
            m.TypeId = BitConverter.ToUInt16(d, o + 17);
            m.Attribute = d[o + 19];
            int nameLen = d[o + 21];
            m.Name = Encoding.ASCII.GetString(d, o + 22, nameLen);
            int p = o + 22 + nameLen;
            m.Crc = BitConverter.ToUInt16(d, p);
            m.OsId = d[p + 2];
            int extSize = BitConverter.ToUInt16(d, p + 3);

            int dataStart = o + 2 + hs;

            // Level-1: the compressed size includes the extended headers
            int ext = 0;
            while (extSize != 0)
            {
                if (dataStart + ext + extSize > d.Length) throw new FormatException("Bad LZH extended header");
                int next = BitConverter.ToUInt16(d, dataStart + ext + extSize - 2);
                ext += extSize;
                extSize = next;
            }
            if (ext != 0)
                throw new NotSupportedException("LZH extended headers are not supported (module " + m.Name + ")");

            if (comp < 0 || dataStart + comp > d.Length) throw new FormatException("Module " + m.Name + " runs past the end of the image");
            if (m.Method != "-lh5-" && m.Method != "-lh0-")
                throw new NotSupportedException("Unsupported compression " + m.Method + " in module " + m.Name);

            m.CompressedData = new byte[comp];
            Buffer.BlockCopy(d, dataStart, m.CompressedData, 0, comp);
            m.ImageOffset = o;
            m.ImageLength = 2 + hs + comp;
            return m;
        }

        /// <summary>Creates a new module, compressing the data with -lh5-.</summary>
        public static AwardModule Create(string name, ushort typeId, ushort loadOffset, byte[] data)
        {
            var m = new AwardModule
            {
                Name = SanitizeName(name),
                TypeId = typeId,
                LoadOffset = loadOffset,
            };
            m.SetData(data);
            return m;
        }

        public static string SanitizeName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
            {
                if (c > 32 && c < 127) sb.Append(c);
            }
            string s = sb.ToString();
            if (s.Length == 0) s = "MODULE.BIN";
            if (s.Length > 64) s = s.Substring(0, 64);
            return s;
        }

        /// <summary>Decompressed contents, verified against the header CRC.</summary>
        public override byte[] GetData()
        {
            if (decompressed != null) return (byte[])decompressed.Clone();

            byte[] data;
            if (Method == "-lh0-")
            {
                data = (byte[])CompressedData.Clone();
                if (data.Length != OriginalSize) throw new InvalidOperationException("Stored module size mismatch in " + Name);
            }
            else
            {
                data = Lh5.Decode(CompressedData, OriginalSize);
            }

            ushort crc = Crc16.Compute(data);
            if (crc != Crc)
                throw new InvalidOperationException(string.Format("CRC mismatch in module {0}: header {1:X4}h, data {2:X4}h", Name, Crc, crc));

            decompressed = data;
            return (byte[])data.Clone();
        }

        /// <summary>
        /// Stands for the contents: the same object until they change, and again after a cancelled edit puts them back
        /// (SaveState). Results read from the module can be kept while it is the same. Not for reading the data.
        /// </summary>
        internal object DataStamp
        {
            get
            {
                if (decompressed == null) GetData();
                return decompressed;
            }
        }

        internal Action<byte[]> CheckHookOwner { get; set; }

        /// <param name="checkOwner">false: the caller itself rewrites a hook that CheckHookOwner guards</param>
        internal AwardModule WithData(byte[] data, bool checkOwner = true)
        {
            var copy = (AwardModule)MemberwiseClone();
            var owner = copy.CheckHookOwner;
            if (!checkOwner) copy.CheckHookOwner = null;
            copy.SetData(data);
            copy.CheckHookOwner = owner;
            return copy;
        }

        /// <summary>This stored module without a hook that packing adds again: counts as unmodified.</summary>
        internal AwardModule WithoutHook(byte[] data)
        {
            var copy = WithData(data, false);
            copy.IsModified = false;
            return copy;
        }

        public void SetData(byte[] data)
        {
            if (IsEssential && (data == null || data.Length == 0))
                throw new InvalidOperationException("The system BIOS module cannot be empty.");
            ValidateOptionRom(data);
            CheckHookOwner?.Invoke(data);

            byte[] comp = Lh5.Encode(data);

            // Make sure the encoder output decodes back to the same bytes before using it
            byte[] check = Lh5.Decode(comp, data.Length);
            for (int i = 0; i < data.Length; i++)
            {
                if (check[i] != data[i]) throw new InvalidOperationException("LH5 encoder self-check failed for " + Name);
            }

            Method = "-lh5-";
            CompressedData = comp;
            OriginalSize = data.Length;
            Crc = Crc16.Compute(data);
            decompressed = (byte[])data.Clone();
            IsModified = true;
        }

        /// <summary>Packs the same contents tighter. Returns the bytes saved, 0 if it doesn't get smaller.</summary>
        internal int PackTight()
        {
            if (Method != "-lh5-") return 0;
            byte[] data = GetData();
            byte[] comp = Lh5.EncodeTight(data);
            int saved = CompressedData.Length - comp.Length;
            if (saved <= 0) return 0;
            byte[] check = Lh5.Decode(comp, data.Length);
            for (int i = 0; i < data.Length; i++)
                if (check[i] != data[i]) throw new InvalidOperationException("LH5 encoder self-check failed for " + Name);
            CompressedData = comp;
            IsModified = true;
            return saved;
        }

        /// <summary>Returns an action that puts the module's data back exactly as it is now, including how it was packed.</summary>
        internal Action SaveState()
        {
            string method = Method;
            byte[] comp = CompressedData, data = decompressed;
            int size = OriginalSize;
            ushort crc = Crc;
            bool modified = IsModified;
            return () =>
            {
                Method = method;
                CompressedData = comp;
                decompressed = data;
                OriginalSize = size;
                Crc = crc;
                IsModified = modified;
            };
        }

        internal void ValidateOptionRom(byte[] data)
        {
            // Some legacy slots contain raw code. Check signed option ROMs and
            // require a complete header for PCI slots, including generic imports.
            if (Kind != ModuleKind.PciRom && Kind != ModuleKind.IsaRom && TypeId != 0x4080) return;
            var info = OptionRom.Parse(data);
            if (Kind == ModuleKind.PciRom || info.HasSignature)
                info.RequireComplete(requirePci: Kind == ModuleKind.PciRom);
        }

        public void MarkModified()
        {
            IsModified = true;
        }

        public byte[] BuildHeader()
        {
            byte[] nameBytes = Encoding.ASCII.GetBytes(Name);
            if (nameBytes.Length > 255 - 27) throw new InvalidOperationException("Module name too long: " + Name);

            int total = HeaderSizeFor(Name);
            byte[] h = new byte[total];
            h[0] = (byte)(total - 2);
            Encoding.ASCII.GetBytes(Method, 0, 5, h, 2);
            BitConverter.GetBytes(CompressedData.Length).CopyTo(h, 7);
            BitConverter.GetBytes(OriginalSize).CopyTo(h, 11);
            BitConverter.GetBytes(LoadOffset).CopyTo(h, 15);
            BitConverter.GetBytes(TypeId).CopyTo(h, 17);
            h[19] = Attribute;
            h[20] = 1;
            h[21] = (byte)nameBytes.Length;
            nameBytes.CopyTo(h, 22);
            int p = 22 + nameBytes.Length;
            BitConverter.GetBytes(Crc).CopyTo(h, p);
            h[p + 2] = OsId;
            h[p + 3] = 0;
            h[p + 4] = 0;

            int sum = 0;
            for (int i = 2; i < total; i++) sum += h[i];
            h[1] = (byte)sum;
            return h;
        }

        public override string ToString()
        {
            return string.Format("{0} [{1:X4}h] {2} -> {3} bytes", Name, TypeId, CompressedData.Length, OriginalSize);
        }
    }
}
