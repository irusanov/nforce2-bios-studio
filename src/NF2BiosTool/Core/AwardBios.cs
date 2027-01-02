using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Award 6.00PG BIOS image for nForce2 boards.
    ///
    /// Layout of a 512 KB image (Abit NF7/AN7, MSI K7N2 Delta2/Delta-L; other sizes are detected the same way):
    ///   00000-xxxxx  ESCD/DMI data, free space
    ///   10000/20000  LZH modules, system BIOS (5000h) first, including the terminator and any system BIOS checksum
    ///   xxxxx-6Cxxx  free space (FFh)
    ///   6Cxxx-6FFFF  decompression block ("= Award Decompression Bios =")
    ///     6FFFE      8-bit sum of the first module .. 6FFFDh (modules + decompression block)
    ///     6FFFF      copy of 6FFFEh
    ///   70000-74BFF  NVIDIA memory init (BPL), raw
    ///   74C00-74FFF  MCP boot strap ROMSIP tables, raw
    ///   7E000-7FFFF  boot block
    /// The ROMSIP set used by the BIOS lives inside the decompressed system BIOS module.
    /// </summary>
    public sealed partial class AwardBios : BiosImage
    {
        private static readonly byte[] DecompSignature = Encoding.ASCII.GetBytes("= Award Decompression Bios =");
        // boot block: mov cl,cs:[si+18h]; shl cx,0Ah; dec cx; xor si,si; lodsb; add ah,al; loop; cmp ah,[si] (decompression block sum)
        private static readonly byte[] DecompSumCode = { 0x8A, 0x4C, 0x18, 0xC1, 0xE1, 0x0A, 0x49, 0x33, 0xF6, 0xAC, 0x02, 0xE0, 0xE2, 0xFB, 0x3A, 0x24 };
        private static readonly byte[] BootBlockSignature = Encoding.ASCII.GetBytes("Award BootBlock");

        private byte[] image;
        private bool updatingProfiles;

        // Only profile operations can replace the paired E000 code and top-bank data.
        private void CommitProfiles(byte[] sys, byte[] work)
        {
            updatingProfiles = true;
            try { ReplaceModule(SystemModule, sys, null); }
            finally { updatingProfiles = false; }
            Buffer.BlockCopy(work, 0, image, 0, image.Length);
        }
        private readonly List<AwardModule> originalModules = new List<AwardModule>();
        private bool bplModified;
        private bool hookModified;
        private string bplVersion;
        private bool bplWritable;

        public List<AwardModule> Modules { get; private set; } = new List<AwardModule>();

        public int ModuleAreaStart { get; private set; } = -1;
        public int ModuleAreaEnd { get; private set; } = -1;     // end of the original module chain including the final trailer
        public int ModuleAreaLimit { get; private set; } = -1;   // first byte the modules must not reach
        public int DecompBlockStart { get; private set; } = -1;
        public int ChecksumOffset { get; private set; } = -1;    // modules checksum, followed by its copy
        public int BootBlockOffset { get; private set; } = -1;
        /// <summary>
        /// Where the second checksum starts, or -1 when the byte after the modules checksum is a plain copy.
        /// Some 256 KB boot blocks (e.g. 8RDA4729) check the decompression block on its own: the byte after the modules
        /// checksum is the 8-bit sum from the decompression block (its signature) up to and including the modules checksum.
        /// A wrong value there sends the boot block into its recovery path, so it is recomputed on save, never copied.
        /// </summary>
        public int DecompChecksumStart { get; private set; } = -1;
        /// <summary>The F000 offset the BPL code is linked for (0 on 512 KB images, 3000h on some 256 KB ones), or -1.</summary>
        public int BplLinkBase { get; private set; } = -1;

        /// <summary>
        /// The F000 offset this image runs its BPL at, or -1. An NVMM BPL doesn't tell it (BplLinkBase is -1), but the BPL runs
        /// from the flash itself, so the place of its area does: 70000h = F000:0000.
        /// </summary>
        public int BplAddress => BplLinkBase >= 0 ? BplLinkBase : BplStart >= 0 && bplWritable ? BplStart & 0xFFFF : -1;

        public int BplStart { get; private set; } = -1;
        public int BplLength { get; private set; }

        public int McpRomsipOffset { get; private set; } = -1;
        public int McpRomsipCount { get; private set; }

        public int RomsipOffset { get; private set; } = -1;      // inside the decompressed system BIOS
        private int romsipCount;
        private bool romsipHalf;                                 // the tables are bytes 80h-FFh only (Romsip.FindHalfTables)

        public override BiosVendor Vendor { get { return BiosVendor.Award; } }

        public override IReadOnlyList<BiosModule> AllModules { get { return Modules; } }

        public override bool CanSave { get { return ChecksumOffset >= 0 && ModuleAreaLimit > ModuleAreaStart; } }

        public override bool IsModified
        {
            get
            {
                // Late hook carriers are not in the flash; their settings count through LateChanged
                var packed = PackedModules.ToList();
                return bplModified || hookModified || packed.Count != originalModules.Count ||
                    packed.Where((m, i) => m.IsModified || !IsOriginal(m, originalModules[i])).Any() || LateChanged;
            }
        }

        private int moduleSuffixLength;

        public override int FreeSpace
        {
            get
            {
                if (!CanSave) return 0;
                int used = PackedModules.Sum(m => m.StoredLength + m.TrailerLength) + RomsipEpoxSize();
                return ModuleAreaLimit - ModuleAreaStart - used - moduleSuffixLength;
            }
        }

        public AwardModule SystemModule
        {
            get { return Modules.FirstOrDefault(m => m.TypeId == ModuleTypes.SystemBios); }
        }

        public override string LayoutSummary
        {
            get
            {
                return string.Format("Award 6.00PG, {0} KB, modules {1}-{2}, decompression block {3}, boot block {4}",
                    OriginalImage.Length / 1024, Hex(ModuleAreaStart), Hex(ModuleAreaLimit), Hex(DecompBlockStart), Hex(BootBlockOffset));
            }
        }

        public override string ChecksumSummary
        {
            get
            {
                if (ChecksumOffset < 0) return LayoutError ?? "not found";
                if (DecompChecksumStart >= 0)
                    return string.Format("{0}: {1:X2}h (8-bit sum of the modules area) {2:X2}h (8-bit sum of the decompression block {3} - {0})",
                        Hex(ChecksumOffset), image[ChecksumOffset], image[ChecksumOffset + 1], Hex(DecompChecksumStart));
                return string.Format("{0}: {1:X2}h {2:X2}h (8-bit sum of the modules area and its copy)",
                    Hex(ChecksumOffset), image[ChecksumOffset], image[ChecksumOffset + 1]);
            }
        }

        private AwardBios() { }

        public static new AwardBios Load(byte[] data)
        {
            var bios = LoadRaw(data);
            bios.TakeOutRomsipEpox();
            bios.LoadLateCarriers();
            var profiles = bios.SystemModule == null ? null : RomsipProfiles.Detect(bios.SystemModule.GetData(), bios.image);
            if (profiles != null && profiles.Outdated)
            {
                bios.NeedsRepair = true;
                bios.Warnings.Add("The ROMSIP profiles in this image were added by an older version. On this board their code " + profiles.OutdatedText +
                    ". Do not flash this file, or keep the ROMSIP profile and table settings on Auto. Save will repair it.");
            }
            bios.RepairTexts();
            bios.RepairExtensionRead();
            bios.CheckIsaLoader();
            return bios;
        }

        /// <summary>See TweaksMenu.MoveEmptyText. The image counts as modified then.</summary>
        private void RepairTexts()
        {
            var texts = Modules.FirstOrDefault(m => m.TypeId == 0x4029);
            byte[] repaired;
            try { repaired = texts == null ? null : TweaksMenu.RepairEmptyText(texts.GetData()); }
            catch (Exception) { return; }          // damaged module, reported elsewhere
            if (repaired == null) return;
            texts.SetData(repaired);
            Warnings.Add("An older version of this program overwrote the empty text of this Setup, so lines without a value show stray characters such as [~`]. Repaired here: save the image and flash the new file.");
        }

        /// <summary>See ExtensionRenderer.RepairRead. The image counts as modified then.</summary>
        private void RepairExtensionRead()
        {
            var reader = SystemModule == null ? null : FlashReader.Find(SystemModule.GetData());
            if (reader == null || !reader.Dwords) return;
            bool repaired = false;
            foreach (var m in Modules.Where(x => x.TypeId == 0x4029 || x.TypeId == TweaksMenu.PageModuleId).ToList())
            {
                byte[] data;
                try { data = m.GetData(); }
                catch (Exception) { continue; }     // damaged module, reported elsewhere
                if (!ExtensionRenderer.RepairRead(data, reader)) continue;
                m.SetData(data);
                repaired = true;
            }
            if (repaired) Warnings.Add("The Setup extension in this image was built by an older version. On this board its page stops with an error after the first ROMSIP values. Repaired here: save the image and flash the new file.");
        }

        /// <summary>The image as stored: no in-memory table ROMs for the late hook's settings.</summary>
        internal static AwardBios LoadRaw(byte[] data)
        {
            var bios = new AwardBios
            {
                OriginalImage = (byte[])data.Clone(),
                image = (byte[])data.Clone(),
            };
            bios.Parse();
            if (bios.SystemModule != null)
                bios.SystemModule.CheckHookOwner = bios.CheckCommandRateOwner;
            return bios;
        }

        #region Parsing

        private void Parse()
        {
            if (image.Length != 0x20000 && image.Length != 0x40000 && image.Length != 0x80000)
                Warnings.Add(string.Format("Unusual image size {0} bytes (expected 128, 256 or 512 KB)", image.Length));

            ParseModules();
            ParseLayout();
            ParseBpl();
            ParseRomsip();
        }

        private void ParseModules()
        {
            int first = -1;
            for (int i = 0; i + 24 < image.Length; i++)
            {
                if (AwardModule.IsHeaderAt(image, i))
                {
                    first = i;
                    break;
                }
            }

            if (first < 0) throw new FormatException("No LZH modules found. This does not look like an Award or AMI BIOS image.");

            ModuleAreaStart = first;
            int pos = first;

            while (true)
            {
                var m = AwardModule.Parse(image, pos);
                Modules.Add(m);
                originalModules.Add(m);

                int end = pos + m.ImageLength;

                // Locate the next header before interpreting any bytes after the terminator.
                int next = -1;
                for (int k = end; k < Math.Min(end + 16, image.Length - 24); k++)
                {
                    if (AwardModule.IsHeaderAt(image, k))
                    {
                        next = k;
                        break;
                    }
                }

                // Some layouts have only 00h. Never consume the next header as a checksum.
                int boundary = next < 0 ? image.Length : next;
                if (m.TypeId == ModuleTypes.SystemBios && end + 1 < boundary && image[end] == 0)
                {
                    byte expected = Sum8(image, pos, end + 1);
                    // An exact two-byte gap establishes the layout even if the sum is bad.
                    // Without a following header, avoid treating arbitrary padding as a trailer.
                    m.HasSystemChecksum = next == end + 2 || image[end + 1] == expected;
                    if (m.HasSystemChecksum && image[end + 1] != expected)
                    {
                        NeedsRepair = true;
                        Warnings.Add(string.Format("System BIOS checksum at {0:X}h is {1:X2}h, expected {2:X2}h. Save will repair it.",
                            end + 1, image[end + 1], expected));
                    }
                }

                if (next < 0)
                {
                    m.ImageLength += m.TrailerLength;
                    ModuleAreaEnd = end + m.TrailerLength;
                    break;
                }

                m.ImageLength = next - pos;
                pos = next;
            }

            if (Modules[0].TypeId != ModuleTypes.SystemBios)
                Warnings.Add(string.Format("The first module is {0} ({1:X4}h), not the system BIOS (5000h)", Modules[0].Name, Modules[0].TypeId));
        }

        /// <summary>Where every 512 KB nForce2 board keeps the modules checksum.</summary>
        private const int UsualChecksum = 0x6FFFE;

        private void ParseLayout()
        {
            int sig = IndexOf(image, DecompSignature, ModuleAreaEnd);
            if (sig < 0)
            {
                LayoutError = "Decompression block signature not found, saving is disabled";
                return;
            }

            // The decompression block starts after the free space that follows the modules
            int p = sig;
            int ffRun = 0;
            int lastData = sig;
            while (p > ModuleAreaEnd)
            {
                p--;
                if (image[p] == 0xFF)
                {
                    ffRun++;
                    if (ffRun >= 64) break;
                }
                else
                {
                    ffRun = 0;
                    lastData = p;
                }
            }
            DecompBlockStart = lastData & ~0xFFF;
            if (DecompBlockStart < ModuleAreaEnd) DecompBlockStart = lastData;

            // A single matching byte can be code inside the decompressor. Require a
            // unique matching pair before the boot block and any known BPL version.
            // The pair is the checksum and its copy, or (8RDA4729-style boot blocks) the checksum and the
            // decompression block's own sum (signature .. checksum).
            int limit = Math.Min(image.Length, sig + 0x10000);
            int boot = IndexOf(image, BootBlockSignature, sig);
            if (boot >= 0) limit = Math.Min(limit, boot);
            int versionAt;
            Bpl.FindVersion(image, sig, limit - sig, out versionAt);
            if (versionAt >= 0) limit = versionAt;
            int candidate = -1;
            bool filler = false;
            int running = 0;
            for (int i = ModuleAreaStart; i + 1 < limit; i++)
            {
                if (i >= sig + DecompSignature.Length && ((i + 2) & 0xFFF) == 0 &&
                    (running & 0xFF) == image[i] && (image[i] == image[i + 1] || image[i + 1] == DecompSum(image, sig, i)))
                {
                    // Fixed bytes elsewhere can match the sum by chance (00 00 at 6EFFEh on an 8RDA3+): the usual place wins.
                    if (image.Length == 0x80000 && i == UsualChecksum)
                    {
                        candidate = i;
                        break;
                    }
                    // When the sum happens to be FFh or 00h, two bytes of erased or zeroed space look like a pair too.
                    // They only count if there is no other one.
                    bool blank = IsFiller(image, i - 14, 16);
                    if (candidate >= 0 && blank != filler)
                    {
                        if (filler) candidate = i;
                        filler = false;
                        running += image[i];
                        continue;
                    }
                    if (candidate >= 0)
                    {
                        LayoutError = "Multiple valid modules checksum pairs found. Saving is disabled.";
                        return;
                    }
                    candidate = i;
                    filler = blank;
                }
                running += image[i];
            }
            if (candidate < 0 && (candidate = ChecksumWithoutCopy(sig, limit)) >= 0)
            {
                NeedsRepair = true;
                Warnings.Add(string.Format("The copy of the modules checksum at {0:X}h is {1:X2}h, expected {2:X2}h. Save will repair it.",
                    candidate + 1, image[candidate + 1], image[candidate]));
            }
            if (candidate < 0)
            {
                LayoutError = "No matching modules checksum and copy found. Saving is disabled.";
                return;
            }
            ChecksumOffset = candidate;
            if (image[candidate + 1] == DecompSum(image, sig, candidate) &&
                (image[candidate + 1] != image[candidate] || IndexOf(image, DecompSumCode, candidate) >= 0))
                DecompChecksumStart = sig;
            decompSignature = sig;

            // Free space between the modules and the decompression block must be FFh
            ModuleAreaLimit = DecompBlockStart;
            for (int i = ModuleAreaEnd; i < DecompBlockStart; i++)
            {
                if (image[i] != 0xFF)
                {
                    // Some Award packers leave 15 FF bytes and a single zero
                    // after the chain. Preserve this suffix on repack only when
                    // the entire remaining gap is erased.
                    if (i == ModuleAreaEnd + 15 && image[i] == 0 && DecompBlockStart - i > 64 &&
                        image.Skip(i + 1).Take(DecompBlockStart - i - 1).All(b => b == 0xFF))
                    {
                        moduleSuffixLength = 16;
                        Warnings.Add(string.Format("Isolated zero at {0:X}h treated as padding. Repacking preserves the 16-byte suffix after the modules.", i));
                        break;
                    }
                    int leftover = LeftoverTail(i);
                    if (leftover > 0)
                    {
                        Notes.Add(string.Format("{0} leftover bytes of an earlier, longer last module at {1:X}h. They are not used and don't limit module space; repacking clears them.", leftover, i));
                        break;
                    }
                    ModuleAreaLimit = i;
                    // A BPL there (256 KB layout, F000:3000) is found by ParseBpl, which rewords this warning
                    pendingDataWarning = Warnings.Count;
                    Warnings.Add(string.Format("Non-empty data at {0:X}h between the modules and the decompression block; module space is limited to it", i));
                    break;
                }
            }

            BootBlockOffset = boot;
        }

        /// <summary>
        /// Some modded 512 KB images (Hellfire, Merlin, Gigabyte F14/F17 betas) have the right modules checksum at 6FFFEh but no valid
        /// copy behind it. Returns that offset, or -1 when the sum is wrong too, or when the boot block checks the second byte.
        /// </summary>
        private int ChecksumWithoutCopy(int sig, int limit)
        {
            const int at = UsualChecksum;
            if (image.Length != 0x80000 || at < sig + DecompSignature.Length || at + 1 >= limit || IsFiller(image, at - 14, 15) ||
                IndexOf(image, DecompSumCode, sig) >= 0) return -1;
            return Sum8(image, ModuleAreaStart, at) == image[at] ? at : -1;
        }

        /// <summary>
        /// A tool that wrote a shorter last module over a longer one can leave the old end behind: the same final bytes as the module
        /// chain has now, a little further on, and erased flash up to the decompression block. Returns their number, 0 = something else.
        /// </summary>
        private int LeftoverTail(int at)
        {
            int end = at;
            while (end < DecompBlockStart && image[end] != 0xFF) end++;
            int n = end - at;
            if (n < 3 || n > 16 || at - ModuleAreaEnd > 64 || DecompBlockStart - end <= 64 || ModuleAreaEnd - n < 0) return 0;
            for (int k = 0; k < n; k++)
                if (image[at + k] != image[ModuleAreaEnd - n + k]) return 0;
            for (int k = end; k < DecompBlockStart; k++)
                if (image[k] != 0xFF) return 0;
            return n;
        }

        private static bool IsFiller(byte[] d, int from, int count)
        {
            for (int i = from; i < from + count; i++)
                if (d[i] != d[from]) return false;
            return true;
        }

        private int decompSignature = -1;
        private int pendingDataWarning = -1;

        private static byte DecompSum(byte[] d, int from, int checksumOffset)
        {
            int sum = 0;
            for (int i = from; i <= checksumOffset; i++) sum += d[i];
            return (byte)sum;
        }

        /// <summary>The byte after the modules checksum: a copy, or the decompression block sum.</summary>
        private byte SecondChecksum(byte[] d)
        {
            return DecompChecksumStart >= 0 ? DecompSum(d, DecompChecksumStart, ChecksumOffset) : d[ChecksumOffset];
        }

        private void ParseBpl()
        {
            if (ChecksumOffset < 0) return;
            // On 256 KB images the first call of the code tells where it is, so a version text elsewhere can't mislead
            if (!ParseBplBeforeDecompBlock(true))
            {
                ParseBplAfterChecksum();
                if (BplStart < 0) ParseBplBeforeDecompBlock(false);
            }
            if (BplStart >= 0) BplLinkBase = Bpl.LinkBase(image, BplStart, BplLength);
        }

        /// <summary>
        /// 256 KB layout (8RDA4729): the BPL sits between the modules and the decompression block, at F000:3000 (33000h-37CFFh,
        /// ending with AA 55), F000:2000 (ASUS) or F000:4000, followed by the MCP strap tables. It is inside the modules checksum.
        /// Some images have leftover bytes between the modules and the BPL: it starts where its link address says.
        /// </summary>
        private bool ParseBplBeforeDecompBlock(bool byLinkBase)
        {
            // Without 64 erased bytes at its end the BPL reads as the start of the decompression block, and there is no warning
            if (decompSignature < 0 || ModuleAreaLimit >= decompSignature || (pendingDataWarning < 0 && image[ModuleAreaLimit] == 0xFF)) return false;
            int start = ModuleAreaLimit;
            int count;
            int mcp = Romsip.FindTableRun(image, start, decompSignature, out count);
            if (mcp <= start) return false;
            if (byLinkBase)
            {
                start = (start + 0xFF) & ~0xFF;
                while (start < mcp && Bpl.LinkBase(image, start, mcp - start) != (start & 0xFFFF)) start += 0x100;
                if (start >= mcp) return false;
            }
            int pos;
            string version = Bpl.FindVersion(image, start, mcp - start, out pos);
            if (version == null) return false;
            BplStart = start;
            BplLength = mcp - start;
            bplVersion = version;
            bplWritable = byLinkBase;
            McpRomsipOffset = mcp;
            McpRomsipCount = count;
            if (pendingDataWarning >= 0 && pendingDataWarning < Warnings.Count) Warnings.RemoveAt(pendingDataWarning);
            if (byLinkBase) Notes.Add(string.Format("This BIOS keeps its BPL ({0}) at {1:X}h, right after the space for modules.", version, start));
            else Warnings.Add(string.Format("BPL ({0}) near {1:X}h, right after the space for modules. Its exact start was not found; it can be exported but not replaced", version, start));
            return true;
        }

        private void ParseBplAfterChecksum()
        {

            int start = ChecksumOffset + 2;
            int searchEnd = BootBlockOffset > start ? BootBlockOffset : image.Length;

            // MCP strap tables right after the BPL
            int count;
            int mcp = Romsip.FindTableRun(image, start, searchEnd, out count);
            if (mcp >= 0)
            {
                McpRomsipOffset = mcp;
                McpRomsipCount = count;
            }

            int pos;
            string version = Bpl.FindVersion(image, start, (mcp > start ? mcp : searchEnd) - start, out pos);
            if (version == null) return;

            BplStart = start;
            bplVersion = version;

            if (mcp > start)
            {
                // The BPL area ends where the MCP strap tables start (70000h-74BFFh on 512 KB images)
                BplLength = mcp - start;
                bplWritable = true;
            }
            else
            {
                BplLength = Math.Min(Bpl.AwardAreaSize, searchEnd - start);
                bplWritable = false;
                Warnings.Add("The end of the BPL area was not found (no MCP ROMSIP tables after it); the BPL can be exported but not replaced");
            }
        }

        private void ParseRomsip()
        {
            RomsipOffset = -1;
            romsipCount = 0;
            romsipHalf = false;
            var sys = SystemModule;
            if (sys == null) return;

            string error;
            if (!sys.TryVerify(out error))
            {
                Warnings.Add("System BIOS module: " + error);
                return;
            }

            byte[] data = sys.GetData();
            int count;
            int at = Romsip.FindTableRun(data, out count);
            if (at >= 0)
            {
                RomsipOffset = at;
                romsipCount = count;
            }
            else if (McpRomsipOffset >= 0 && (at = Romsip.FindHalfTables(data, out count)) >= 0)
            {
                RomsipOffset = at;
                romsipCount = count;
                romsipHalf = true;
                Notes.Add(string.Format("This BIOS stores only bytes 80h-FFh of its {0} ROMSIP tables. Bytes 00h-7Fh are the same for all: they stay as in the raw table in flash, with the clock codes of the FSB setting.", count));
            }
            else
            {
                Warnings.Add("No ROMSIP tables found in the system BIOS module");
            }
        }

        #endregion

        #region ROMSIP

        public override int RomsipCount { get { return romsipCount; } }

        public override int RomsipTablesOffset { get { return RomsipOffset; } }

        public override string RomsipLocation
        {
            get
            {
                if (RomsipOffset < 0) return "not found";
                return string.Format("{0} {4}tables at {1} in the system BIOS module; {2} MCP strap tables at {3}",
                    romsipCount, Hex(RomsipOffset), McpRomsipCount, Hex(McpRomsipOffset), romsipHalf ? "half " : "");
            }
        }

        public override int ExtraRomsipCount { get { return McpRomsipCount; } }

        public override string ExtraRomsipLocation { get { return McpRomsipOffset >= 0 ? Hex(McpRomsipOffset) : null; } }

        public override byte[][] GetRomsipTables()
        {
            if (RomsipOffset < 0) throw new InvalidOperationException("No ROMSIP tables in this image");
            byte[] data = SystemModule.GetData();
            if (!romsipHalf) return ReadTables(data, RomsipOffset, romsipCount);
            var tables = new byte[romsipCount][];
            for (int i = 0; i < romsipCount; i++)
            {
                tables[i] = ReadTables(image, McpRomsipOffset, 1)[0];
                Buffer.BlockCopy(data, RomsipOffset + i * RomsipStride, tables[i], RomsipFirstByte, RomsipStride);
            }
            return tables;
        }

        public override int RomsipFirstByte { get { return romsipHalf ? Romsip.HalfSize : 0; } }

        public override byte[][] GetExtraRomsipTables()
        {
            if (McpRomsipOffset < 0) throw new InvalidOperationException("No raw MCP ROMSIP tables in this image");
            return ReadTables(image, McpRomsipOffset, McpRomsipCount);
        }

        private static byte[][] ReadTables(byte[] d, int offset, int count)
        {
            var r = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                r[i] = new byte[Romsip.TableSize];
                Buffer.BlockCopy(d, offset + i * Romsip.TableSize, r[i], 0, Romsip.TableSize);
            }
            return r;
        }

        public override void ReplaceRomsip(byte[][] tables)
        {
            CheckRomsipCount(tables);
            if (tables.Any(t => t == null || t.Length != Romsip.TableSize || !Romsip.IsTableAt(t, 0)))
                throw new ArgumentException("Expected 256-byte ROMSIP tables with valid signatures.");

            var sys = SystemModule;
            byte[] data = sys.GetData();
            for (int i = 0; i < tables.Length; i++)
                Buffer.BlockCopy(tables[i], RomsipFirstByte, data, RomsipOffset + i * RomsipStride, RomsipStride);

            RomsipProfiles.RefreshStockTables(data, RomsipProfilesInfo);
            sys.SetData(data);
        }

        #endregion

        #region BPL

        public override string BplVersion { get { return bplVersion; } }

        public override bool BplWritable { get { return bplWritable; } }

        public override string BplLocation
        {
            get
            {
                if (BplStart < 0) return "not found";
                return string.Format("{0} - {1} ({2:N0} bytes)", Hex(BplStart), Hex(BplStart + BplLength - 1), BplLength);
            }
        }

        public byte[] GetBpl()
        {
            if (BplStart < 0) throw new InvalidOperationException("No BPL found in this image");
            byte[] r = new byte[BplLength];
            Buffer.BlockCopy(image, BplStart, r, 0, BplLength);
            ClearRomsipRecords(r);
            return r;
        }

        public override byte[] ExportBpl()
        {
            return GetBpl();
        }

        public override bool CheckBpl(byte[] bpl, out string message)
        {
            if (!CanOfferBpl(bpl, out message)) return false;
            string warning = BplConfirmation(bpl);
            if (warning == null) return true;
            message = warning;
            return false;
        }

        private static bool HookMismatch(CommandRateHook.Info hook, byte[] data, int start, int length)
        {
            return hook.State == CommandRateHook.HookState.Applied &&
                (hook.TwoTFirst ? !CommandRateHook.SetsTwoT(data, start, length)
                                : CommandRateHook.SetsTwoT(data, start, length));
        }

        private const string HookConflict = "The 1T/2T BPL mode does not match the installed Command Rate hook. Remove the hook before changing CPC.";

        internal bool CanOfferBpl(byte[] bpl, out string message) => ValidateBpl(bpl, out message, false);

        public bool CanSelectBpl(byte[] bpl, out string message)
        {
            if (!ValidateBpl(bpl, out message, true)) return false;
            if (NeedsHookChange(bpl)) message += " The Command Rate hook must change before applying this BPL.";
            return true;
        }

        public bool NeedsHookChange(byte[] bpl) =>
            HookMismatch(CommandRateHook.Detect(image), bpl, 0, Math.Min(bpl.Length, BplLength));

        // Stage both changes together so a failed hook installation leaves the original intact.
        public List<string> ChangeBplAndHook(byte[] bpl, bool confirmedShort, bool upgrade)
        {
            if (!CanSelectBpl(bpl, out string reason)) throw new InvalidOperationException(reason);
            var old = CommandRateHookInfo;
            if (old.State != CommandRateHook.HookState.Applied || !NeedsHookChange(bpl))
                throw new InvalidOperationException("No conflicting Command Rate hook to change.");
            var work = (AwardBios)MemberwiseClone();
            work.image = (byte[])image.Clone();
            var log = work.SetCommandRateHook(false);
            log.AddRange(work.ReplaceBpl(bpl, confirmedShort));
            if (upgrade) log.AddRange(work.SetCommandRateHook(true, old.CmosIndex, old.CmosBit));
            image = work.image;
            bplModified = hookModified = true;
            bplVersion = work.bplVersion;
            return log;
        }

        private bool ValidateBpl(byte[] bpl, out string message, bool allowHookChange)
        {
            if (BplStart < 0) { message = "This image has no BPL area."; return false; }
            if (!bplWritable) { message = "The exact place of the BPL area is unknown for this image, replacing is disabled."; return false; }
            if (bpl == null || bpl.Length < 0x400 || BplLength < 2)
            {
                message = "BPL is too small.";
                return false;
            }
            // Award images also ship with NVMM's F000 far jump and end marker.
            if (bpl.Take(16).All(x => x == 0 || x == 0xFF))
            {
                message = "BPL entry contains only padding.";
                return false;
            }
            if (Bpl.FindVersion(bpl) == null) { message = "The file has no NVDAMC/NVMM version string."; return false; }
            string conversion = null;
            if (NeedsBplConversion(bpl))
            {
                string error;
                byte[] converted = BplRelocate.Convert(bpl, BplAddress, out error);
                if (converted == null)
                {
                    message = string.Format("This image runs its BPL at F000:{0:X4}, and the file can't be converted to that address: {1}. It would crash here.", BplAddress, error);
                    return false;
                }
                conversion = string.Format("Built for F000:{0:X4}, will be converted to F000:{1:X4} (experimental). ",
                    Bpl.LinkBase(bpl, 0, bpl.Length), BplAddress);
                bpl = converted;
            }

            bool valid = ValidateBplFit(bpl, out message, allowHookChange);
            if (valid) message = conversion + message;
            return valid;
        }

        /// <summary>
        /// The BPL is built for another F000 address than the one this image runs it at (see Bpl.LinkBase). ReplaceBpl converts it.
        /// </summary>
        public bool NeedsBplConversion(byte[] bpl)
        {
            int fileBase = Bpl.LinkBase(bpl, 0, bpl.Length);
            return BplAddress > 0 ? fileBase != BplAddress : fileBase > 0;
        }

        private bool ValidateBplFit(byte[] bpl, out string message, bool allowHookChange)
        {
            if (!allowHookChange && NeedsHookChange(bpl))
            {
                message = HookConflict;
                return false;
            }

            if (bpl.Length == BplLength - 1 && HasBplMarker && bpl[bpl.Length - 1] != 0xAA &&
                bpl[bpl.Length - 1] != 0 && bpl[bpl.Length - 1] != 0xFF)
            {
                message = "Restoring the AA 55 marker would overwrite the last byte of the replacement.";
                return false;
            }

            if (!LeavesRomsipRecords(bpl))
            {
                message = "The ROMSIP profiles lie in the free end of the BPL area, and this BPL needs that room. Remove the profiles first (ROMSIP tables, Profiles).";
                return false;
            }

            if (bpl.Length == BplLength)
            {
                message = "Same size as the BPL area.";
                return true;
            }

            if (bpl.Length < BplLength)
            {
                message = string.Format("{0:N0} bytes shorter than the area, will be padded with zeros.", BplLength - bpl.Length);
                return true;
            }

            // The AA 55 marker belongs to the end of the area the file comes from (256 KB boards), not to the code
            int end = bpl.Length;
            if (end - 2 >= BplLength && bpl[end - 2] == 0xAA && bpl[end - 1] == 0x55) end -= 2;
            for (int i = BplLength; i < end; i++)
            {
                if (bpl[i] != 0x00 && bpl[i] != 0xFF)
                {
                    message = "Too large for the BPL area of this image.";
                    return false;
                }
            }

            message = "Longer than the area, the extra bytes are empty and will be dropped.";
            return true;
        }

        private bool HasBplMarker
        {
            get { return BplLength >= 2 && image[BplStart + BplLength - 2] == 0xAA && image[BplStart + BplLength - 1] == 0x55; }
        }

        // A shorter implementation may be intentional. Compare against the original
        // non-padding extent so that padded truncations also require consent.
        public string BplConfirmation(byte[] bpl)
        {
            int original = Bpl.CodeLength(GetBpl(), BplLength);
            int replacement = Bpl.CodeLength(bpl, BplLength);
            if (bpl.Length >= BplLength && replacement >= original) return null;
            return string.Format("The replacement contains {0:N0} bytes before trailing 00/FF padding. The current BPL contains {1:N0}. " +
                "A truncated BPL can prevent memory initialization and POST. Continue only if this is a complete BPL. Apply it?",
                replacement, original);
        }

        public override List<string> ReplaceBpl(byte[] bpl)
        {
            return ReplaceBpl(bpl, false);
        }

        public List<string> ReplaceBpl(byte[] bpl, bool shortBplConfirmed)
        {
            string check;
            if (!CanOfferBpl(bpl, out check)) throw new InvalidOperationException(check);

            string warning = BplConfirmation(bpl);
            if (warning != null && !shortBplConfirmed) throw new InvalidOperationException(warning);

            var notes = new List<string>();
            if (NeedsBplConversion(bpl))
            {
                string error;
                int fileBase = Bpl.LinkBase(bpl, 0, bpl.Length);
                bpl = BplRelocate.Convert(bpl, BplAddress, out error);
                if (bpl == null) throw new InvalidOperationException(error);
                notes.Add(string.Format("Converted the BPL from F000:{0:X4} to F000:{1:X4}", fileBase, BplAddress));
            }
            int len = Math.Min(bpl.Length, BplLength);
            if (bpl.Length > BplLength) notes.Add(string.Format("Truncated empty bytes past {0} bytes", BplLength));

            byte[] region = new byte[BplLength];
            Buffer.BlockCopy(bpl, 0, region, 0, len);

            // Keep the AA 55 marker at the end of the area if the new file does not carry it
            bool hadMarker = HasBplMarker;
            if (len < BplLength)
                notes.Add(string.Format("Padded with zeros from {0} to {1} bytes", len, BplLength));
            if (hadMarker && (len < BplLength ||
                ((region[BplLength - 2] == 0 || region[BplLength - 2] == 0xFF) &&
                 (region[BplLength - 1] == 0 || region[BplLength - 1] == 0xFF))))
            {
                region[BplLength - 2] = 0xAA;
                region[BplLength - 1] = 0x55;
                notes.Add("Kept the AA 55 marker at the end of the BPL area");
            }
            else if (hadMarker && !(region[BplLength - 2] == 0xAA && region[BplLength - 1] == 0x55))
            {
                notes.Add("Warning: the original BPL area ended with AA 55, the new one does not");
            }

            KeepRomsipRecords(region);
            Buffer.BlockCopy(region, 0, image, BplStart, BplLength);
            bplVersion = Bpl.FindVersion(image, BplStart, BplLength);
            bplModified = true;
            return notes;
        }

        #endregion

        #region Command Rate hook

        /// <summary>State of the early Command Rate hook (see CommandRateHook) in this image.</summary>
        public CommandRateHook.Info CommandRateHookInfo
        {
            get
            {
                var info = CommandRateHook.Detect(image);   // looks through the early hook
                if (info.State == CommandRateHook.HookState.Ready)
                    info.TwoTFirst &= BplStart >= 0 && CommandRateHook.SetsTwoT(image, BplStart, BplLength);
                if (info.State != CommandRateHook.HookState.Unsupported && !CanSave)
                {
                    info.State = CommandRateHook.HookState.Unsupported;
                    info.Reason = "the image cannot be saved (" + (LayoutError ?? "layout not supported") + ")";
                }
                // The E000 spot and stub must sit between the module area and the modules checksum,
                // so that Build keeps them and recomputes the checksum over them
                foreach (var s in info.Sites)
                {
                    if (s.Offset < ChecksumOffset && (s.Offset < ModuleAreaLimit || s.Stub < ModuleAreaLimit || s.Stub < ChecksumOffset && s.Stub + CommandRateHook.StubMax > ChecksumOffset))
                    {
                        info.State = CommandRateHook.HookState.Unsupported;
                        info.Reason = string.Format("spot {0:X}h or its stub {1:X}h overlaps the module area or the checksum", s.Offset, s.Stub);
                    }
                }
                return info;
            }
        }

        /// <summary>Applies or removes the hook in the open image. Save (Build) recomputes the modules checksum.</summary>
        public List<string> SetCommandRateHook(bool on, int cmosIndex = CommandRateHook.DefaultCmosIndex, int cmosBit = CommandRateHook.DefaultCmosBit)
        {
            var info = CommandRateHookInfo;
            if (info.State == CommandRateHook.HookState.Unsupported) throw new InvalidOperationException("Command Rate hook: " + info.Reason);

            byte[] work = (byte[])image.Clone();
            var log = new List<string>();
            // The early register writes hook chains to this one: take it off and put it back around the change
            var early = EarlyHook.Detect(work);
            bool hadEarly = early.State == EarlyHook.HookState.Applied;
            if (on)
            {
                CheckProfileOverlap(cmosIndex, cmosBit);
                if (hadEarly) CheckCommandRateWrites(early.Fields, cmosIndex, cmosBit);
                foreach (var table in InstalledTables()) CheckCommandRateWrites(table.RomFields, cmosIndex, cmosBit);
            }
            if (on && (!info.TwoTFirst || BplStart < 0 || !CommandRateHook.SetsTwoT(work, BplStart, BplLength)))
                throw new InvalidOperationException("Select a CPC off (2T) BPL before installing Command Rate.");
            if (hadEarly) EarlyHook.Remove(work);
            if (info.State == CommandRateHook.HookState.Applied) log.AddRange(CommandRateHook.Remove(work));
            if (on)
            {
                var conditions = CommandConditions(ReadGatePlan(SystemModule.GetData()), cmosIndex, cmosBit, out int first, out int check);
                log.AddRange(CommandRateHook.Apply(work, cmosIndex, cmosBit, conditions, first, check, ChecksumOffset));
                if (conditions.Gates.Count != 0) log.Add("Command Rate uses Auto while disabled by a parent.");
            }
            if (hadEarly) EarlyHook.Apply(work, early.Fields, ModuleAreaLimit, early.GuardFirst, early.GuardCheck);
            Buffer.BlockCopy(work, 0, image, 0, image.Length);
            hookModified = true;
            return log;
        }

        /// <summary>A copy of the image with the boot block as it is now, for MultiplierPins.</summary>
        internal byte[] BootImage() => (byte[])image.Clone();

        /// <summary>
        /// Keeps the CPU's multiplier pins at stock, or puts the BIOS's own code back (MultiplierPins). sys and ext are the caller's module
        /// copies, the boot block is changed in the open image. Save (Build) recomputes the checksums.
        /// </summary>
        internal void SetMultiplierPins(byte[] sys, byte[] ext, bool keep)
        {
            byte[] work = (byte[])image.Clone();
            MultiplierPins.Set(sys, ext, work, keep);
            if (work.SequenceEqual(image)) return;
            image = work;
            hookModified = true;
        }

        /// <summary>Returns the undo for SetMultiplierPins' change to the image.</summary>
        internal Action SaveBootState()
        {
            byte[] old = (byte[])image.Clone();
            bool modified = hookModified;
            return () =>
            {
                image = old;
                hookModified = modified;
            };
        }

        /// <summary>Setup-selectable whole-table ROMSIP profiles (see RomsipProfiles) in this image.</summary>
        public RomsipProfiles.Info RomsipProfilesInfo
        {
            get
            {
                if (SystemModule == null) return new RomsipProfiles.Info { State = RomsipProfiles.HookState.Unsupported, Reason = "no system BIOS module" };
                var info = RomsipProfiles.Detect(SystemModule.GetData(), image);
                if (info.State == RomsipProfiles.HookState.Ready && !CanSave)
                {
                    info.State = RomsipProfiles.HookState.Unsupported;
                    info.Reason = "the image cannot be saved (" + (LayoutError ?? "layout not supported") + ")";
                }
                return info;
            }
        }

        /// <summary>
        /// Installs or replaces the ROMSIP profiles: tables into the top flash bank, hooks into the system module.
        /// cmosIndex/cmosMask: the setup field that picks them (0 = Auto). Emulator-checked; nothing changes on failure.
        /// </summary>
        public List<string> SetRomsipProfiles(IList<RomsipProfiles.Profile> profiles, int cmosIndex, int cmosMask, bool requiresSelector = false)
        {
            if (SystemModule == null) throw new InvalidOperationException("No system BIOS module.");
            byte[] sys = SystemModule.GetData();
            if (cmosIndex >= 0x80)
            {
                var upper = UpperCmos.Detect(sys);
                if (!ProfileBankContains(upper, cmosIndex))
                    throw new InvalidOperationException("The selected byte is outside the saved upper CMOS range.");
            }
            var ext = Modules.FirstOrDefault(m => m.TypeId == 0x407F);
            byte[] work = (byte[])image.Clone();
            RomsipSelector.CheckBinding(this, cmosIndex, cmosMask, requiresSelector);
            var log = RomsipProfiles.Apply(sys, ext != null ? ext.GetData() : null, work, profiles, cmosIndex, cmosMask, requiresSelector);
            CommitProfiles(sys, work);
            hookModified = true;
            return log;
        }

        public List<string> RemoveRomsipProfiles()
        {
            if (SystemModule == null) throw new InvalidOperationException("No system BIOS module.");
            byte[] sys = SystemModule.GetData();
            byte[] work = (byte[])image.Clone();
            var log = RomsipProfiles.Remove(sys, work);
            CommitProfiles(sys, work);
            hookModified = true;
            return log;
        }

        /// <summary>State of the early register writes hook (see EarlyHook) in this image.</summary>
        public EarlyHook.Info EarlyHookInfo
        {
            get
            {
                var info = EarlyHook.Detect(image);
                if (info.State != EarlyHook.HookState.Unsupported && !CanSave)
                {
                    info.State = EarlyHook.HookState.Unsupported;
                    info.Reason = "the image cannot be saved (" + (LayoutError ?? "layout not supported") + ")";
                }
                foreach (var s in info.Sites.Concat(info.Ends))
                {
                    if (s.Offset < ChecksumOffset && s.Offset < ModuleAreaLimit)
                    {
                        info.State = EarlyHook.HookState.Unsupported;
                        info.Reason = string.Format("spot {0:X}h is inside the module area", s.Offset);
                    }
                }
                return info;
            }
        }

        /// <summary>
        /// Makes the early hook write exactly these fields (none = remove it). Returns the log; no change when the hook
        /// already holds the same fields. Save (Build) recomputes the modules checksum.
        /// </summary>
        /// <param name="upper">The upper CMOS bank of the system BIOS that goes with it (edited copy); null = read from the
        /// system module. Needed only when a field uses an index of 80h or more.</param>
        public List<string> SetEarlyWrites(IList<NftField> fields, UpperCmos.Info upper = null)
        {
            foreach (var rom in InstalledTables()) CheckOverlap(rom, fields);
            return WriteEarlyHook(fields, upper);
        }

        // Setup moves fields between stages. Compare the two proposed sets, since
        // the old ROM still contains any setting being moved to the early hook.
        internal List<string> SyncEarlyWrites(NftRom proposed, byte[] system, bool replacingLegacy = true)
        {
            var fields = proposed.EarlyFields;
            if (replacingLegacy && LiftedEarly != null)
            {
                if (fields.Any(f => LiftedEarly.Any(x => x.CmosIndex == f.CmosIndex && (x.CmosMask & f.CmosMask) != 0)))
                    throw new InvalidOperationException("Native writes overlap a Setup extension field.");
                fields.AddRange(LiftedEarly);
            }
            CheckProfileWrites(proposed.RomFields);
            CheckCommandRateWrites(proposed.RomFields);
            CheckOverlap(proposed, fields);
            // Only the table being edited can move a field between stages.
            var replacing = replacingLegacy ? FindLegacyRomModule() : null;
            foreach (var module in WriteSources.Where(m => m != replacing))
            {
                var data = module.GetData();
                if (NftRom.IsTableRom(data)) CheckOverlap(NftRom.Parse(data), fields);
            }
            CheckTableBank(proposed, system);
            return WriteEarlyHook(fields, UpperCmos.Detect(system));
        }

        private void CheckProfileOverlap(int index, int mask)
        {
            if (SystemModule == null) return;
            var p = RomsipProfilesInfo;
            if (p.State == RomsipProfiles.HookState.Applied && p.CmosIndex == index && (p.CmosMask & mask) != 0)
                throw new InvalidOperationException("The ROMSIP selector uses these CMOS bits. Move or remove the profiles first.");
        }

        private void CheckProfileWrites(IEnumerable<NftField> fields)
        {
            foreach (var field in fields.Where(f => f.Actions.Count != 0))
                CheckProfileOverlap(field.CmosIndex, field.CmosMask);
        }

        internal bool ProfileConflict(int index, int mask) => ProfileConflicts()(index, mask);

        /// <summary>The test of ProfileConflict for many settings: the hooks and tables of the image are read once.</summary>
        internal Func<int, int, bool> ProfileConflicts()
        {
            var cr = CommandRateHookInfo;
            bool hooked = cr.State == CommandRateHook.HookState.Applied;
            var early = EarlyHookInfo;
            var fields = InstalledTables().SelectMany(rom => rom.RomFields).ToList();
            if (early.State == EarlyHook.HookState.Applied) fields.AddRange(early.Fields);
            fields.RemoveAll(f => f.Actions.Count == 0);
            return (index, mask) => (hooked && cr.CmosIndex == index && (cr.CmosBit & mask) != 0) ||
                fields.Any(f => f.CmosIndex == index && (f.CmosMask & mask) != 0);
        }

        private List<string> WriteEarlyHook(IList<NftField> fields, UpperCmos.Info upper)
        {
            CheckProfileWrites(fields);
            CheckCommandRateWrites(fields);
            int gf = -1, gc = -1;
            if (fields.Any(f => f.NeedsUpper))
            {
                if (upper == null && SystemModule != null) upper = UpperCmos.Detect(SystemModule.GetData());
                if (upper == null || !upper.Applied) throw new InvalidOperationException("Early register writes require an enabled upper CMOS bank for this setting or its upper CMOS parent.");
                gf = upper.First;
                gc = upper.Check;
            }
            var log = new List<string>();
            var info = EarlyHookInfo;
            bool applied = info.State == EarlyHook.HookState.Applied;
            if (fields.Count == 0 && !applied) return log;
            if (info.State == EarlyHook.HookState.Unsupported)
                throw new InvalidOperationException("Early register writes (settings marked 'after memory init') are not possible in this image: " + info.Reason);
            if (applied && info.LowerGuard && !info.TooEarly && !info.Sites.Any(s => s.UnguardedParents) && SameEarly(info.Fields, fields) && (gf < 0 || (info.GuardFirst == gf && info.GuardCheck == gc))) return log;

            byte[] work = (byte[])image.Clone();
            if (applied) log.AddRange(EarlyHook.Remove(work));
            if (fields.Count > 0) log.AddRange(EarlyHook.Apply(work, fields, ModuleAreaLimit, gf, gc));
            if (ChecksumOffset >= 0 && work.Skip(ChecksumOffset).Take(2).SequenceEqual(image.Skip(ChecksumOffset).Take(2)) == false)
                throw new InvalidOperationException("Early register writes would touch the modules checksum");
            Buffer.BlockCopy(work, 0, image, 0, image.Length);
            hookModified = true;
            return log;
        }

        /// <summary>
        /// Brings the sub-item gates of the table option ROMs and of the early hook in line with the setup's parent/child
        /// links and the extension's dependencies (SubItemGates): a sub-item whose parent disables it keeps its CMOS value,
        /// but its registers are not written. Only the ROMs and the hook whose gates change are rebuilt. Returns the log.
        /// </summary>
        public List<string> SyncSubItemGates() => SyncSubItemGates(false);

        // Only the flash bytes and changed ISA tables are written during gate
        // synchronization. Leave unchanged module identities intact for packing.
        internal byte[] BuildForSave(List<string> log, DateTime? updateDates = null)
        {
            var work = (AwardBios)MemberwiseClone();
            work.image = (byte[])image.Clone();
            work.Modules = Modules.ToList();
            work.lateCarriers = lateCarriers.ToList();
            if (updateDates.HasValue)
            {
                var system = work.SystemModule;
                var extension = work.Modules.FirstOrDefault(m => m.TypeId == 0x407F);
                var sys = (byte[])system.GetData().Clone();
                var ext = (byte[])extension?.GetData()?.Clone();
                var dates = BiosInfo.Read(sys, ext).Where(f => f.Kind == BiosInfoKind.Date ||
                    f.Kind == BiosInfoKind.Year || f.Kind == BiosInfoKind.IdString).ToList();
                foreach (var f in dates) f.Value = BiosInfo.DatedValue(f.Kind, f.Value, updateDates.Value);
                var edits = BiosInfo.Write(sys, ext, dates);
                if (!sys.SequenceEqual(system.GetData())) work.Modules[work.Modules.IndexOf(system)] = system.WithData(sys);
                if (ext != null && !ext.SequenceEqual(extension.GetData()))
                    work.Modules[work.Modules.IndexOf(extension)] = extension.WithData(ext);
                log?.AddRange(edits);
            }
            var changes = work.SyncSubItemGates(true);
            log?.AddRange(changes);
            return work.Build(log);
        }

        // Extension rows are stored in the renderer descriptors, outside
        // Award's native setup ranges. Only expose the owner we can rebind
        // unambiguously when rebuilding the extension after an edit.
        public SetupItem ExtensionCommandRateChoice()
        {
            var sys = SystemModule.GetData();
            var lang = Modules.Single(m => m.TypeId == 0x4029).GetData();
            var ext = Modules.Single(m => m.TypeId == 0x407F).GetData();
            var screen = SetupScreen.Load(sys, lang, ext, TweaksMenu.PageModuleOf(this));
            var launcher = screen.Items.FirstOrDefault(x => x.Extension != null);
            if (launcher == null) return null;
            var choices = TweakSet.ReadExtension(this, launcher).Settings.Where(x => x.IsCommandRate).ToList();
            if (choices.Count != 1) return null;
            var item = choices[0].Item;
            return new SetupItem { Offset = -1, Name = item.Name, CmosIndex = (byte)item.CmosIndex,
                CmosMask = (ushort)item.CmosMask };
        }

        private SubItemGates.Plan ReadGatePlan(byte[] sys)
        {
            var langModule = Modules.FirstOrDefault(m => m.TypeId == 0x4029);
            var extModule = Modules.FirstOrDefault(m => m.TypeId == 0x407F);
            var previous = TweaksMenu.PageModuleSource;
            SubItemGates.Plan plan;
            try
            {
                TweaksMenu.PageModuleSource = () => TweaksMenu.PageModuleOf(this);
                plan = SubItemGates.Read(sys, langModule?.GetData(), extModule?.GetData());
            }
            finally { TweaksMenu.PageModuleSource = previous; }
            return plan;
        }

        private NftField CommandConditions(SubItemGates.Plan plan, int index, int bit, out int first, out int check)
        {
            var conditions = new NftField();
            conditions.Gates.AddRange(plan.For(index, bit));
            first = check = -1;
            if (conditions.HasUpperParent)
            {
                var bank = UpperCmos.Detect(SystemModule.GetData());
                if (!bank.Applied || !conditions.ParentsInRange(bank.First, bank.Check))
                    throw new InvalidOperationException("Command Rate requires its parent to be in the enabled upper CMOS bank.");
                first = bank.First;
                check = bank.Check;
            }
            return conditions;
        }

        private List<string> SyncSubItemGates(bool copyOnWrite)
        {
            var log = new List<string>();
            if (SystemModule == null) return log;
            byte[] sys = SystemModule.GetData();
            var plan = ReadGatePlan(sys);
            var cr = CommandRateHookInfo;
            if (cr.State == CommandRateHook.HookState.Applied)
            {
                var conditions = CommandConditions(plan, cr.CmosIndex, cr.CmosBit, out int first, out int check);
                var site = cr.Sites[0];
                if (!NftGate.SameList(site.Conditions.Gates, conditions.Gates) || first != site.UpperFirst || check != site.UpperCheck)
                    log.AddRange(SetCommandRateHook(true, cr.CmosIndex, cr.CmosBit));
            }
            foreach (var module in WriteSources)
            {
                byte[] data = module.GetData();
                if (!NftRom.IsTableRom(data)) continue;
                var rom = NftRom.Parse(data);
                int changes = plan.Assign(rom.Fields);
                if (changes == 0 && !rom.UnguardedParents) continue;
                if (rom.RomFields.Any(f => f.NeedsUpper))
                {
                    var bank = UpperCmos.Detect(sys);
                    rom.UpperFirst = bank.Applied ? bank.First : -1;
                    rom.UpperCheck = bank.Applied ? bank.Check : -1;
                }
                byte[] built = rom.Build();
                if (built.SequenceEqual(data)) continue;
                if (copyOnWrite)
                {
                    var owner = lateCarriers.Contains(module) ? lateCarriers : Modules;
                    owner[owner.IndexOf(module)] = module.WithData(built);
                }
                else module.SetData(built);
                log.Add(string.Format("Sub-item gates: {0} rebuilt, {1} of {2} register settings skip their writes while their parent disables them",
                    module.Name.TrimEnd('\0'), rom.Fields.Count(f => f.Gates.Count > 0), rom.Fields.Count));
            }
            var info = EarlyHookInfo;
            if (info.State == EarlyHook.HookState.Applied)
            {
                var fields = info.Fields.Select(f => f.Clone()).ToList();
                if (plan.Assign(fields) > 0 || info.Sites.Any(s => s.UnguardedParents))
                {
                    log.AddRange(WriteEarlyHook(fields, null));
                    log.Add(string.Format("Sub-item gates: {0} of {1} early settings skip their writes while their parent disables them",
                        fields.Count(f => f.Gates.Count > 0), fields.Count));
                }
                else if (info.TooEarly)
                {
                    log.AddRange(WriteEarlyHook(fields, null));
                    log.Add("Early register writes moved to the end of memory init: the BIOS's 200 MHz table could undo them.");
                }
            }
            return log;
        }

        private static bool SameEarly(IList<NftField> a, IList<NftField> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i];
                var y = b[i];
                if (x.CmosIndex != y.CmosIndex || x.CmosMask != y.CmosMask || x.Relative != y.Relative || !x.Lut.SequenceEqual(y.Lut) || x.Actions.Count != y.Actions.Count) return false;
                if (!NftGate.SameList(x.Gates, y.Gates)) return false;
                for (int j = 0; j < x.Actions.Count; j++)
                    if (x.Actions[j].PciAddress != y.Actions[j].PciAddress || x.Actions[j].WriteMask != y.Actions[j].WriteMask || x.Actions[j].Multiplier != y.Actions[j].Multiplier) return false;
            }
            return true;
        }

        #endregion

        #region Modules

        public ushort NextPciTypeId()
        {
            for (ushort id = ModuleTypes.FirstPciRom; id <= ModuleTypes.LastPciRom; id++)
                if (!Modules.Any(m => m.TypeId == id)) return id;
            throw new InvalidOperationException("No free PCI ROM module ids left");
        }

        private AwardModule Own(BiosModule module)
        {
            var m = module as AwardModule;
            if (m == null || (!Modules.Contains(m) && !lateCarriers.Contains(m))) throw new ArgumentException("Module is not part of this image");
            return m;
        }

        private static bool ProfileBankContains(UpperCmos.Info upper, int index) =>
            upper.Contains(index) || (upper.Native && index <= upper.NativeTop && (!upper.Applied || index < upper.Check));

        private RomsipProfiles.Info CheckProfiles(byte[] sys, bool saving)
        {
            var info = RomsipProfiles.Detect(sys, image);
            if (info.InvalidHook) throw new InvalidOperationException(info.Reason);
            if (info.State != RomsipProfiles.HookState.Applied) return info;
            if (saving && ProfileConflict(info.CmosIndex, info.CmosMask))
                throw new InvalidOperationException("The ROMSIP profile selector conflicts with Command Rate or register writes.");
            if (saving && info.Legacy)
                throw new InvalidOperationException("Reapply or remove the older ROMSIP profiles before saving to prevent repeated flash updates.");
            if (info.CmosIndex >= 0x80)
            {
                var upper = UpperCmos.Detect(sys);
                if (!ProfileBankContains(upper, info.CmosIndex))
                    throw new InvalidOperationException("The ROMSIP profile selector requires upper CMOS. Remove or rebind it first.");
            }
            return info;
        }

        private void CheckProfileOwner(byte[] proposed)
        {
            var next = CheckProfiles(proposed, false);
            var current = SystemModule.GetData();
            var old = RomsipProfiles.Detect(current, image);
            if (old.InvalidHook) throw new InvalidOperationException(old.Reason);
            bool installed = old.State == RomsipProfiles.HookState.Applied;
            if (!installed && next.State != RomsipProfiles.HookState.Applied) return;
            if (!installed || next.State != RomsipProfiles.HookState.Applied ||
                !RomsipProfiles.SameHook(current, old, proposed, next))
                throw new InvalidOperationException("Remove ROMSIP profiles before replacing the profile hook.");

            string[] Owners(byte[] sys) => AwardSetup.Parse(sys, null).Items
                .Where(x => x.UsesCmos && x.CmosBytes().Any(c => c.Key == old.CmosIndex && (c.Value & old.CmosMask) != 0))
                .Select(x => $"{x.NameWord}/{x.CmosIndex}/{x.CmosMask}").OrderBy(x => x).ToArray();
            if (!Owners(current).SequenceEqual(Owners(proposed)))
                throw new InvalidOperationException("This edit changes the ROMSIP selector. Remove the profiles before deleting or reassigning its CMOS field.");
        }

        // The Command Rate hook lives outside the system module. Moving setup
        // records is fine, but the hook must still read the same one-bit setting.
        internal void CheckCommandRateOwner(byte[] proposed)
        {
            if (!updatingProfiles) CheckProfileOwner(proposed);
            var hook = CommandRateHook.Detect(image);
            if (hook.State != CommandRateHook.HookState.Applied) return;
            bool UsesBit(SetupItem item) => item.CmosBytes().Any(c =>
                c.Key == hook.CmosIndex && (c.Value & hook.CmosBit) != 0);
            var owners = AwardSetup.Parse(SystemModule.GetData(), null).Items.Where(UsesBit).ToList();
            var next = AwardSetup.Parse(proposed, null).Items.Where(UsesBit).ToList();
            // A standalone hook still consumes its bit. Assigning a setup
            // owner requires removing it and explicitly binding it again.
            if (owners.Count == 0 && next.Count != 0)
                throw new InvalidOperationException(string.Format(
                    "The standalone Command Rate hook reserves CMOS {0:X2}h/{1:X2}h. Choose other bits or remove the hook before assigning this setting.",
                    hook.CmosIndex, hook.CmosBit));
            bool SameOwner(SetupItem x, SetupItem y) => x.CmosIndex == y.CmosIndex &&
                x.CmosMask == y.CmosMask && x.NameWord == y.NameWord;
            if (owners.Count != next.Count || owners.Any(x => !next.Any(y => SameOwner(x, y))))
                throw new InvalidOperationException("This edit changes the setting used by the Command Rate hook. Remove the hook first on the BIOS patches tab.");
        }

        private IEnumerable<NftRom> InstalledTables()
        {
            foreach (var module in WriteSources)
            {
                var data = module.GetData();
                if (NftRom.IsTableRom(data)) yield return NftRom.Parse(data);
            }
        }

        private static void CheckCommandRateWrites(IEnumerable<NftField> fields, int index, int bit)
        {
            if (fields.Any(f => f.CmosIndex == index && (f.CmosMask & bit) != 0 && f.Actions.Count != 0))
                throw new InvalidOperationException(string.Format(
                    "The Command Rate hook and register writes both use CMOS {0:X2}h/{1:X2}h. Remove the conflicting writes or the hook before continuing.",
                    index, bit));
        }

        private void CheckCommandRateWrites(IEnumerable<NftField> fields)
        {
            var hook = CommandRateHook.Detect(image);
            if (hook.State == CommandRateHook.HookState.Applied)
                CheckCommandRateWrites(fields, hook.CmosIndex, hook.CmosBit);
        }

        private static void CheckOverlap(NftRom table, IList<NftField> early)
        {
            var field = table.FindStageConflict(early);
            if (field != null)
                throw new InvalidOperationException(string.Format(
                    "NFT and early register writes overlap at CMOS {0:X2}h/{1:X2}h. Keep the setting in only one stage.",
                    field.CmosIndex, field.CmosMask));
        }

        private static void CheckTableBank(NftRom table, byte[] system)
        {
            var upper = table.RomFields.Where(f => f.NeedsUpper).ToList();
            if (upper.Count == 0) return;
            var bank = UpperCmos.Detect(system);
            if (!bank.Applied || bank.First != table.UpperFirst || bank.Check != table.UpperCheck ||
                upper.Any(f => (f.CmosIndex >= 0x80 && !bank.Contains(f.CmosIndex)) || !f.ParentsInRange(bank.First, bank.Check)))
                throw new InvalidOperationException("NFT register writes require the same upper CMOS checksum range. Remove or move the upper settings first.");
        }

        private void CheckTableImport(byte[] data)
        {
            if (!NftRom.IsTableRom(data)) return;
            var table = NftRom.Parse(data);
            if (table.UnguardedParents)
                throw new InvalidOperationException("Rebuild the NFT ROM to protect its upper CMOS parent checks.");
            CheckProfileWrites(table.RomFields);
            CheckCommandRateWrites(table.RomFields);
            CheckTableBank(table, SystemModule.GetData());
            var early = EarlyHook.Detect(image);
            if (early.State == EarlyHook.HookState.Applied) CheckOverlap(table, early.Fields);
        }

        // The early stub embeds the checksum boundaries, not just the CMOS index.
        private void CheckEarlyBank(byte[] system)
        {
            var early = EarlyHook.Detect(image);
            if (early.State != EarlyHook.HookState.Applied) return;
            if (early.Sites.Any(s => s.UnguardedParents))
                throw new InvalidOperationException("Rebuild the early hook to protect its upper CMOS parent checks.");
            if (!early.Fields.Any(f => f.NeedsUpper)) return;
            var bank = UpperCmos.Detect(system);
            if (!bank.Applied || bank.First != early.GuardFirst || bank.Check != early.GuardCheck ||
                early.Fields.Any(f => (f.CmosIndex >= 0x80 && !bank.Contains(f.CmosIndex)) || !f.ParentsInRange(bank.First, bank.Check)))
                throw new InvalidOperationException("Early register writes require the same upper CMOS checksum range. Remove or move the upper settings first.");
        }

        internal bool HasAttachedEarlyWrites(BiosModule module)
        {
            if (module == null || module.Kind != ModuleKind.IsaRom ||
                EarlyHookInfo.State != EarlyHook.HookState.Applied || !NftRom.IsTableRom(module.GetData())) return false;
            if (SkipExtensionRom || HasExtensionLauncher()) return TweakSet.IsExtensionRom(module);
            // The early hook carries no ISA slot ID. Only infer ownership when
            // there is a single table. Slot order and filenames are editable.
            return WriteSources.Count(m => NftRom.IsTableRom(m.GetData())) == 1;
        }

        private void CheckExtensionName(string name, AwardModule replacing = null)
        {
            if (!string.IsNullOrEmpty(name) &&
                string.Equals(AwardModule.SanitizeName(name), "NF2SETUP.BIN", StringComparison.OrdinalIgnoreCase) &&
                WriteSources.Any(m => m != replacing && TweakSet.IsExtensionRom(m)))
                throw new InvalidOperationException("An extension ROM is already installed. Edit it from its Setup page.");
        }

        public override void ReplaceModule(BiosModule module, byte[] data, string newName)
        {
            var m = Own(module);
            CheckIsaOwnership(m);
            if (m == SystemModule && data != null && data.Length != 0)
            {
                CheckEarlyBank(data);
                foreach (var table in InstalledTables()) CheckTableBank(table, data);
            }
            if (HasAttachedEarlyWrites(m) && !NftRom.IsTableRom(data))
                throw new InvalidOperationException("Remove the NFT ROM and its early register writes before installing a different legacy ROM.");
            if (m.Kind == ModuleKind.IsaRom)
            {
                CheckExtensionName(newName, m);
                CheckTableImport(data);
            }
            m.SetData(data);
            if (!string.IsNullOrEmpty(newName)) m.Name = AwardModule.SanitizeName(newName);
            if (m == SystemModule) ParseRomsip();
        }

        /// <summary>Remembers the whole image as it is now, for edits that change the boot hooks and several modules. The action puts it back.</summary>
        internal Action SaveEditState()
        {
            var modules = Modules.ToList();
            var carriers = lateCarriers.ToList();
            bool bpl = bplModified;
            var undo = SaveBootState();
            foreach (var m in modules.Concat(carriers))
            {
                string name = m.Name;
                undo += m.SaveState() + (() => m.Name = name);
            }
            return () =>
            {
                undo();
                Modules = modules;
                lateCarriers = carriers;
                bplModified = bpl;
                ParseRomsip();
            };
        }

        /// <summary>Remembers the system and language modules; the action puts them back exactly as they are now, unmodified ones too.</summary>
        internal Action SaveSetupState(AwardModule system, AwardModule language)
        {
            var undo = system.SaveState() + language.SaveState();
            return () => { undo(); ParseRomsip(); };
        }

        /// <summary>
        /// Packs modules tighter until the image has room again: first the given one, then the others from large to small, the
        /// system BIOS last. Contents don't change. If that isn't enough, everything stays as it was, undo is null and missing
        /// tells how many bytes are still needed. Otherwise packed lists what was done and undo reverts it.
        /// </summary>
        internal Action MakeRoom(AwardModule first, List<string> packed, out int missing)
        {
            Action undo = () => { };
            var order = Modules.OrderBy(m => m == first ? 0 : m == SystemModule ? 2 : 1).ThenByDescending(m => m.PackedLength).ToList();
            foreach (var m in order)
            {
                if (FreeSpace >= 0) break;
                undo += m.SaveState();
                int saved;
                try { saved = m.PackTight(); }
                catch (InvalidOperationException) { continue; }      // a module that doesn't unpack stays as it is
                if (saved > 0) packed.Add(PackedLine(m, saved));
            }
            missing = Math.Max(0, -FreeSpace);
            if (missing == 0) return undo;
            undo();
            packed.Clear();
            return null;
        }

        /// <summary>Whether modules may be packed tighter when they don't fit. One object for an image and its working copies.</summary>
        internal sealed class RepackChoice { public bool Allowed; }
        internal RepackChoice Repacking { get; set; } = new RepackChoice();

        /// <summary>Asks the user before the first repack of an image: the bytes needed and what would get smaller. Null = never repack.</summary>
        internal static Func<int, IList<string>, bool> AskRepack { get; set; }

        /// <summary>When the modules don't fit, packs as many of them tighter as it takes. Only with the user's yes, contents unchanged.</summary>
        private void Repack(List<string> log)
        {
            int needed = -FreeSpace, missing;
            if (needed <= 0 || (!Repacking.Allowed && AskRepack == null)) return;
            var packed = new List<string>();
            var undo = MakeRoom(null, packed, out missing);
            if (undo == null)
                throw new InvalidOperationException(string.Format("Not enough space for the modules: {0:N0} more bytes are needed, even with all modules packed tighter.", missing));
            if (!Repacking.Allowed && !AskRepack(needed, packed))
            {
                undo();
                return;
            }
            Repacking.Allowed = true;
            foreach (string line in packed) log?.Add("Packed tighter: " + line + ", contents unchanged");
        }

        /// <summary>Packs every module as tight as possible, contents unchanged. packed lists what got smaller, the result reverts it.</summary>
        internal Action PackAll(List<string> packed)
        {
            Action undo = () => { };
            var modules = Modules.ToList();
            foreach (var m in modules) undo += m.SaveState();
            var saved = new int[modules.Count];
            Parallel.For(0, modules.Count, i =>
            {
                try { saved[i] = modules[i].PackTight(); }
                catch (InvalidOperationException) { }      // a module that doesn't unpack stays as it is
            });
            for (int i = 0; i < modules.Count; i++)
                if (saved[i] > 0) packed.Add(PackedLine(modules[i], saved[i]));
            return undo;
        }

        private static string PackedLine(AwardModule m, int saved) { return string.Format("{0}, {1:N0} bytes smaller", m.Name, saved); }

        public AwardModule AddModule(string name, ushort typeId, byte[] data)
        {
            if (ModuleTypes.KindOf(typeId)==ModuleKind.IsaRom)
            {
                if (!IsaSlots.Contains(typeId) || Modules.Any(x=>x.TypeId==typeId))
                    throw new InvalidOperationException("ISA slot is unavailable.");
                CheckExtensionName(name);
                CheckTableImport(data);
            }
            var m = AwardModule.Create(name, typeId, 0, data);
            Modules.Add(m);
            return m;
        }

        public override void RemoveModule(BiosModule module)
        {
            var m = Own(module);
            CheckIsaOwnership(m);
            RemoveOwnedModule(m);
        }

        internal void RemoveOwnedModule(AwardModule m, bool earlyHandled = false)
        {
            if (m.IsEssential) throw new InvalidOperationException("The system BIOS module cannot be removed");
            if (!earlyHandled && HasAttachedEarlyWrites(m))
            {
                if (EarlyHookInfo.State != EarlyHook.HookState.Applied)
                    throw new InvalidOperationException("Cannot safely remove the attached early register writes.");
                SetEarlyWrites(Array.Empty<NftField>());
            }
            if (!lateCarriers.Remove(m)) Modules.Remove(m);
        }

        public override string LegacyRomSlotDescription => IsaSlotCount==1 ? "Single ISA slot (additional slots unverified)" :
            $"Award ISA ROMs execute in ascending slot order ({IsaModules.Count}/{IsaSlotCount} used)" +
            (IsaLoaderInfo.CanEnable ? ". This BIOS never starts them by itself. Saving with a ROM here turns that on." :
             IsaSlotCount > 1 && !IsaLoaderInfo.RunsAll ? ". This BIOS starts only the first one by itself. Saving with more than one makes it run them all." : "");

        public override BiosModule FindLegacyRomModule()
        {
            var list=WriteSources;
            if (SkipExtensionRom) list=list.Where(m=>!TweakSet.IsExtensionRom(m)).ToList();
            if (list.Count<2) return list.FirstOrDefault();
            return list.FirstOrDefault(TweakSet.IsExtensionRom) ??
                list.FirstOrDefault(m=>m.Name.Equals("NF2_OROM_TABLE.BIN",StringComparison.OrdinalIgnoreCase) && NftRom.IsTableRom(m.GetData())) ??
                list.FirstOrDefault(m=>NftRom.IsTableRom(m.GetData())) ?? list.FirstOrDefault();
        }

        public override bool CanAddLegacyRom { get { return true; } }

        public override BiosModule InsertLegacyRom(byte[] data, string name)
        {
            OptionRom.Parse(data).RequireComplete();
            var isa = FindLegacyRomModule();
            if (isa != null)
            {
                ReplaceModule(isa, data, name);
                return isa;
            }
            ushort slot = SkipExtensionRom ? FreeIsaSlot : ModuleTypes.IsaRom;
            if (slot == 0) throw new InvalidOperationException("No free ISA slot for the option ROM of the regular pages.");
            return AddModule(name, slot, data);
        }

        public override BiosModule AddPciRom(byte[] data, string name, OptionRom info)
        {
            return AddModule(name, NextPciTypeId(), data);
        }

        #endregion

        #region Building

        private static byte Sum8(byte[] data, int start, int endExclusive)
        {
            int sum = 0;
            for (int i = start; i < endExclusive; i++) sum += data[i];
            return (byte)(sum & 0xFF);
        }

        /// <summary>
        /// Builds the modified image: modules from the first changed one onwards are rewritten
        /// back to back (including the terminator and any system BIOS checksum), the rest of the module space is filled with FFh
        /// and the checksum is corrected. The result is parsed again and verified.
        /// </summary>
        public override byte[] Build(List<string> log) => BuildImage(log, true);

        // A legacy profile must be removed from a working copy before the final save check.
        internal byte[] ProfileSnapshot() => BuildImage(null, false);

        private byte[] BuildImage(List<string> log, bool saving)
        {
            var packed = PrepareLate(log);
            if (packed != this) return packed.BuildImage(log, saving);
            packed = PrepareIsaLoader(log);
            if (packed != this) return packed.BuildImage(log, saving);
            packed = PrepareRomsipOverrides(log);
            if (packed != this) return packed.BuildImage(log, saving);
            packed = PrepareRomsipEpox(log);
            if (packed != this) return packed.BuildImage(log, saving);
            if (lateCarriers.Count != 0) throw new InvalidOperationException("Late hook settings were not packed.");
            if (!CanSave) throw new InvalidOperationException(LayoutError ?? "This image layout is not supported for saving");
            if (Modules.Any(m => m.IsEssential && m.OriginalSize == 0))
                throw new InvalidOperationException("The system BIOS module cannot be empty.");
            if (SystemModule != null)
            {
                var sys = SystemModule.GetData();
                CheckEarlyBank(sys);
                CheckProfiles(sys, saving);
            }
            if (IsaModules.Count(TweakSet.IsExtensionRom) > 1)
                throw new InvalidOperationException("Only one Setup extension ROM is allowed.");
            var early = EarlyHook.Detect(image);
            if (early.State == EarlyHook.HookState.Applied) CheckCommandRateWrites(early.Fields);
            if (IsaModules.GroupBy(m=>m.TypeId).Any(g=>g.Count()>1))
                throw new InvalidOperationException("Multiple ISA ROMs occupy the same POST slot.");
            foreach (var module in IsaModules)
                CheckTableImport(module.GetData());

            Repack(log);
            byte[] output = (byte[])image.Clone();

            // Leading modules that are unchanged and in their original position are kept byte for byte
            int keep = 0;
            while (keep < Modules.Count && keep < originalModules.Count &&
                   ReferenceEquals(Modules[keep], originalModules[keep]) && !Modules[keep].IsModified)
            {
                keep++;
            }

            int writePos = keep < originalModules.Count ? originalModules[keep].ImageOffset : ModuleAreaEnd;

            if (keep < Modules.Count || keep < originalModules.Count)
            {
                for (int i = writePos; i < ModuleAreaLimit; i++) output[i] = 0xFF;

                for (int i = keep; i < Modules.Count; i++)
                {
                    var m = Modules[i];
                    byte[] header = m.BuildHeader();
                    int moduleStart = writePos;
                    int need = header.Length + m.CompressedData.Length + m.TrailerLength;
                    if (writePos + need + moduleSuffixLength > ModuleAreaLimit)
                        throw new InvalidOperationException(string.Format(
                            "Not enough space for the modules: {0} more bytes are needed", writePos + need + moduleSuffixLength - ModuleAreaLimit));

                    Buffer.BlockCopy(header, 0, output, writePos, header.Length);
                    Buffer.BlockCopy(m.CompressedData, 0, output, writePos + header.Length, m.CompressedData.Length);
                    writePos += header.Length + m.CompressedData.Length;
                    output[writePos++] = 0x00;
                    if (m.HasSystemChecksum)
                    {
                        output[writePos] = Sum8(output, moduleStart, writePos);
                        writePos++;
                    }

                    if (log != null)
                        log.Add(string.Format("Wrote {0} at {1:X}h ({2} bytes)", m.Name, moduleStart, need));
                }
                if (moduleSuffixLength != 0) output[writePos + moduleSuffixLength - 1] = 0;
            }

            // Repair a damaged trailer in the unchanged prefix without repacking it.
            for (int i = 0; i < keep; i++)
            {
                var m = Modules[i];
                if (!m.HasSystemChecksum) continue;
                int at = m.ImageOffset + 2 + output[m.ImageOffset] + m.PackedLength + 1;
                output[at] = Sum8(output, m.ImageOffset, at);
            }

            // Modules checksum and its copy (cbrom writes the same value twice)
            byte sum = Sum8(output, ModuleAreaStart, ChecksumOffset);
            output[ChecksumOffset] = sum;
            output[ChecksumOffset + 1] = SecondChecksum(output);

            if (log != null)
                log.Add(DecompChecksumStart >= 0
                    ? string.Format("Checksum at {0:X}h: {1:X2}h, decompression block checksum {2:X2}h", ChecksumOffset, sum, output[ChecksumOffset + 1])
                    : string.Format("Checksum at {0:X}h: {1:X2}h {1:X2}h", ChecksumOffset, sum));

            VerifyBytes(output, keep);
            Verify(output, log);
            return output;
        }

        // Walk from the known start using encoded lengths, without searching for
        // headers or rediscovering the checksum offset with the input parser.
        private void VerifyBytes(byte[] output, int keep)
        {
            int pos = ModuleAreaStart;
            for (int i = 0; i < Modules.Count; i++)
            {
                var m = Modules[i];
                if (pos > ModuleAreaLimit - 24 || !AwardModule.IsHeaderAt(output, pos))
                    throw new InvalidOperationException("Invalid header at module " + i);
                int data = pos + 2 + output[pos];
                int packed = BitConverter.ToInt32(output, pos + 7);
                if (packed != m.PackedLength || packed > ModuleAreaLimit - data - m.TrailerLength ||
                    BitConverter.ToInt32(output, pos + 11) != m.OriginalSize ||
                    BitConverter.ToUInt16(output, pos + 15) != m.LoadOffset)
                    throw new InvalidOperationException("Invalid module bounds or metadata: " + m.Name);
                int end = data + packed;
                if (output[end] != 0 || (m.HasSystemChecksum && output[end + 1] != Sum8(output, pos, end + 1)))
                    throw new InvalidOperationException("Invalid module trailer: " + m.Name);
                int next = end + m.TrailerLength;
                if (i < keep)
                {
                    int originalEnd = m.ImageOffset + m.ImageLength;
                    if (pos != m.ImageOffset || originalEnd < next || originalEnd > ModuleAreaLimit)
                        throw new InvalidOperationException("Unexpected original module boundary: " + m.Name);
                    for (int k = pos; k < originalEnd; k++)
                        if (output[k] != image[k] && !(m.HasSystemChecksum && k == end + 1))
                            throw new InvalidOperationException("Unexpected change to " + m.Name);
                    next = originalEnd;
                }
                pos = next;
            }
            if (moduleSuffixLength != 0)
            {
                if (pos + moduleSuffixLength > ModuleAreaLimit ||
                    !output.Skip(pos).Take(moduleSuffixLength).SequenceEqual(image.Skip(ModuleAreaEnd).Take(moduleSuffixLength)))
                    throw new InvalidOperationException("Unexpected module padding after repack.");
                pos += moduleSuffixLength;
            }
            // an unchanged chain keeps what the image had behind it (LeftoverTail); a rewritten one is followed by erased bytes
            bool rewritten = keep < Modules.Count || keep < originalModules.Count;
            for (int i = pos; i < ModuleAreaLimit; i++)
                if (output[i] != 0xFF && (rewritten || output[i] != image[i])) throw new InvalidOperationException("Unexpected data after module chain");
            int sum = 0;
            for (int i = 0; i < output.Length; i++)
            {
                if (i >= ModuleAreaStart && i < ChecksumOffset) sum += output[i];
                if ((i < ModuleAreaStart || i >= ModuleAreaLimit) && i != ChecksumOffset && i != ChecksumOffset + 1 &&
                    output[i] != image[i])
                    throw new InvalidOperationException("Unexpected write at " + Hex(i));
            }
            if ((sum & 255) != output[ChecksumOffset] || output[ChecksumOffset + 1] != SecondChecksum(output))
                throw new InvalidOperationException("Global checksum or copy is invalid");
        }

        private void Verify(byte[] output, List<string> log)
        {
            var check = LoadRaw(output);

            if (check.Modules.Count != Modules.Count)
                throw new InvalidOperationException(string.Format("Verification failed: {0} modules written, {1} found", Modules.Count, check.Modules.Count));

            for (int i = 0; i < Modules.Count; i++)
            {
                string error;
                if (Modules[i].HasSystemChecksum && !check.Modules[i].HasSystemChecksum)
                    throw new InvalidOperationException("Verification failed: missing or invalid system BIOS checksum");
                if (!check.Modules[i].TryVerify(out error))
                    throw new InvalidOperationException("Verification failed: " + error);
                var data = check.Modules[i].GetData();
                check.Modules[i].ValidateOptionRom(data);
                if (!data.SequenceEqual(Modules[i].GetData()))
                    throw new InvalidOperationException("Verification failed: contents differ for " + Modules[i].Name);
                if (check.Modules[i].Name != Modules[i].Name || check.Modules[i].TypeId != Modules[i].TypeId)
                    throw new InvalidOperationException("Verification failed: module " + i + " differs");
            }

            if (check.ChecksumOffset != ChecksumOffset || check.DecompChecksumStart != DecompChecksumStart ||
                output[ChecksumOffset + 1] != SecondChecksum(output))
                throw new InvalidOperationException(string.Format("Verification failed: the modules checksum does not match (at {0:X}h, found {1:X}h)", ChecksumOffset, check.ChecksumOffset));

            if (RomsipOffset >= 0 && (check.RomsipOffset != RomsipOffset || check.RomsipCount != RomsipCount || check.RomsipFirstByte != RomsipFirstByte))
                throw new InvalidOperationException("Verification failed: ROMSIP tables moved");

            if (BplStart >= 0 && check.BplVersion != BplVersion)
                throw new InvalidOperationException("Verification failed: BPL version differs");

            if (BplStart >= 0 && HookMismatch(CommandRateHook.Detect(output), output, BplStart, BplLength))
                throw new InvalidOperationException(HookConflict);

            if (log != null)
                log.Add(string.Format("Verified: {0} modules decompress with matching CRCs, checksum OK", check.Modules.Count));
        }

        #endregion
    }
}
