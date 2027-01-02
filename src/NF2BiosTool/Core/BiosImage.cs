using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    public enum BiosVendor
    {
        Award,
        Ami,
    }

    /// <summary>A module of a BIOS image (Award LZH module or AMIBIOS 8 part).</summary>
    public abstract class BiosModule
    {
        public string Name { get; set; }
        public int OriginalSize { get; protected set; }
        public bool IsModified { get; protected set; }

        public abstract int PackedLength { get; }
        public abstract string TypeName { get; }
        public abstract string TypeIdText { get; }
        public abstract ModuleKind Kind { get; }
        public abstract bool IsNew { get; }

        /// <summary>Modules the BIOS cannot work without; they can be replaced but not removed.</summary>
        public abstract bool IsEssential { get; }

        /// <summary>Decompressed contents (verified where the format allows it).</summary>
        public abstract byte[] GetData();

        // An AMI part can dispatch a different PCI device from the embedded ROM header.
        public uint? PciBinding(OptionRom header)
        {
            if (this is AmiModule ami && Kind == ModuleKind.PciRom) return ami.RealCS;
            if (header == null || !header.IsPci) return null;
            return (uint)header.VendorId | ((uint)header.DeviceId << 16);
        }

        public bool NeedsRomChecksumWarning(OptionRom rom)
        {
            return rom.HasSignature && !rom.ChecksumOk &&
                (Kind == ModuleKind.PciRom || Kind == ModuleKind.IsaRom ||
                 (this is AwardModule award && award.TypeId == 0x4080) ||
                 (Kind != ModuleKind.SystemBios && rom.IsPci));
        }

        public string ExtractionName()
        {
            string name = this is AmiModule ? TypeIdText + "_" + Name.Replace(' ', '_') + ".bin" : Name.Split('\0')[0];
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..") name = TypeIdText + ".bin";
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.TrimEnd(' ', '.');
            if (name.Length == 0) name = TypeIdText + ".bin";
            return name;
        }

        public static string BatchExportPath(string name, int index, ISet<string> used)
        {
            if (used.Add(name)) return name;
            string dir = "Module " + index.ToString("D3");
            while (!used.Add(dir)) dir += "_";
            return System.IO.Path.Combine(dir, name);
        }

        public bool TryVerify(out string error)
        {
            try
            {
                GetData();
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public override string ToString()
        {
            return string.Format("{0} [{1}] {2} -> {3} bytes", Name, TypeIdText, PackedLength, OriginalSize);
        }
    }

    /// <summary>Common operations on an nForce2 BIOS image, implemented by Award and AMI images.</summary>
    public abstract class BiosImage
    {
        public byte[] OriginalImage { get; protected set; }
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Facts about this image's layout that need no attention.</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>Why saving is disabled, or null.</summary>
        public string LayoutError { get; protected set; }

        public abstract BiosVendor Vendor { get; }
        public abstract bool CanSave { get; }
        public abstract bool IsModified { get; }
        /// <summary>A warning on opening said that saving repairs the image, so it can be saved without any change.</summary>
        public bool NeedsRepair { get; protected set; }
        public abstract int FreeSpace { get; }
        public abstract IReadOnlyList<BiosModule> AllModules { get; }

        public abstract string LayoutSummary { get; }
        public abstract string ChecksumSummary { get; }

        /// <summary>
        /// Loads an Award 6.00PG or AMIBIOS 8 image.
        /// </summary>
        public static BiosImage Load(byte[] data)
        {
            if (AmiBios.IsAmiImage(data)) return AmiBios.Load(data);
            return AwardBios.Load(data);
        }

        #region ROMSIP

        /// <summary>Tables that "Apply ROMSIP" replaces: the BIOS set (Award) or the boot strap tables (AMI).</summary>
        public abstract int RomsipCount { get; }

        /// <summary>Offset of the first table: in the decompressed system BIOS (Award) or in the image (AMI).</summary>
        public abstract int RomsipTablesOffset { get; }

        /// <summary>
        /// First byte the image stores per ROMSIP table: 0, or 80h on the oldest boards. Those keep only the FID entries (80h-FFh); their
        /// GetRomsipTables shows the shared bytes of the raw table in flash in front, and ReplaceRomsip leaves those alone.
        /// </summary>
        public virtual int RomsipFirstByte { get { return 0; } }

        /// <summary>Bytes from one stored ROMSIP table to the next.</summary>
        public int RomsipStride { get { return Romsip.TableSize - RomsipFirstByte; } }
        public abstract string RomsipLocation { get; }
        public abstract byte[][] GetRomsipTables();
        public abstract void ReplaceRomsip(byte[][] tables);

        /// <summary>Additional raw MCP strap tables that can be exported (Award only).</summary>
        public virtual int ExtraRomsipCount { get { return 0; } }
        public virtual string ExtraRomsipLocation { get { return null; } }
        public virtual byte[][] GetExtraRomsipTables() { throw new InvalidOperationException("No additional ROMSIP tables in this image"); }

        protected void CheckRomsipCount(byte[][] tables)
        {
            if (RomsipCount <= 0) throw new InvalidOperationException("No ROMSIP tables in this image");
            if (tables.Length != RomsipCount)
                throw new InvalidOperationException(string.Format(
                    "The ROMSIP set has {0} tables, this BIOS uses {1}. Sets with a different table count (Award boards use 6, DFI 10, AMI boards 4) cannot be used as-is.",
                    tables.Length, RomsipCount));

            var problems = Romsip.Validate(tables);
            if (problems.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
        }

        #endregion

        #region BPL

        public abstract string BplVersion { get; }
        public abstract string BplLocation { get; }
        public abstract bool BplWritable { get; }

        /// <summary>The BPL as a .bpl file (19 KB, the layout used by the HWBOT .bpl files).</summary>
        public abstract byte[] ExportBpl();

        /// <summary>Whether a BPL file can be applied, with a message for the user.</summary>
        public abstract bool CheckBpl(byte[] bpl, out string message);

        public abstract List<string> ReplaceBpl(byte[] bpl);

        #endregion

        #region Option ROMs and modules

        /// <summary>Header text for the legacy option ROM section.</summary>
        public abstract string LegacyRomSlotDescription { get; }

        /// <summary>The module a legacy (ISA) option ROM goes into, or null when it will be added.</summary>
        public abstract BiosModule FindLegacyRomModule();

        /// <summary>Whether a legacy ROM can be inserted when there is no such module yet.</summary>
        public abstract bool CanAddLegacyRom { get; }

        public abstract BiosModule InsertLegacyRom(byte[] data, string name);

        public abstract BiosModule AddPciRom(byte[] data, string name, OptionRom info);

        public abstract void ReplaceModule(BiosModule module, byte[] data, string newName);

        public abstract void RemoveModule(BiosModule module);

        public OptionRom GetOptionRomInfo(BiosModule module)
        {
            try
            {
                var r = OptionRom.Parse(module.GetData());
                return r.HasSignature ? r : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>The module a PCI ROM would replace (same vendor and device), or null.</summary>
        public virtual BiosModule FindMatchingPciModule(OptionRom rom)
        {
            if (rom == null || !rom.IsPci) return null;
            foreach (var m in AllModules)
            {
                if (m.Kind == ModuleKind.SystemBios || m.Kind == ModuleKind.IsaRom) continue;
                var info = GetOptionRomInfo(m);
                if (info != null && info.IsPci && info.VendorId == rom.VendorId && info.DeviceId == rom.DeviceId) return m;
            }
            return null;
        }

        #endregion

        /// <summary>Builds and verifies the modified image.</summary>
        public abstract byte[] Build(List<string> log);

        #region Helpers

        protected static int IndexOf(byte[] d, byte[] pattern, int from, int to = -1)
        {
            if (to < 0 || to > d.Length) to = d.Length;
            for (int i = Math.Max(0, from); i <= to - pattern.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && d[i + j] == pattern[j]) j++;
                if (j == pattern.Length) return i;
            }
            return -1;
        }

        protected static string Hex(int value)
        {
            return value < 0 ? "-" : value.ToString("X") + "h";
        }

        #endregion
    }
}
