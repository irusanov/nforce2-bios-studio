using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// AMIBIOS 8 image for nForce2 boards (ASRock K7NF2-RAID and similar).
    ///
    /// Layout of the 512 KB ASRock K7NF2-RAID 1.30 image:
    ///   00000-221E7  free space (FFh)
    ///   221E8-5FFE9  parts, packed downwards from the top, chained top to bottom
    ///   5FFEA        "AMIBIOSC0800", followed by:
    ///                  word  area length in 8 byte units (the area ends at 60000h)
    ///                  dword makes the dword sum of the area zero
    ///                  dword address of the top part (offset:segment)
    ///   70000-7FFFF  boot block ("AMIBOOT ROM"), its dword sum is zero (dword at 7FF50h)
    ///     72000      NVIDIA memory init (NVMM 4.85), far jump entry, ends with FF AA AA BA 00 00 FF FF FF FF
    ///     7EC00      MCP boot strap ROMSIP tables (4 x 256 bytes)
    /// The parts carry no CRC of their own: the area checksum is all that protects them.
    /// </summary>
    public sealed class AmiBios : BiosImage
    {
        private static readonly byte[] AbcSignature = Encoding.ASCII.GetBytes("AMIBIOSC");
        private static readonly byte[] BootSignature = Encoding.ASCII.GetBytes("AMIBOOT ROM");

        // The legacy option ROM goes in place of the onboard LAN PXE ROM, as in digitalbath's K7NF2 mods
        private const uint LegacyRomTarget = 0x008610DE; // 10DE:0086

        private byte[] image;
        private readonly List<AmiModule> originalModules = new List<AmiModule>();
        private bool bootModified;
        private string bplVersion;

        /// <summary>Parts in chain order, top (highest address) first.</summary>
        public List<AmiModule> Modules { get; } = new List<AmiModule>();

        public int BaseAddress { get; private set; }             // linear address of image offset 0
        public int AbcOffset { get; private set; } = -1;
        public int AreaEnd { get; private set; } = -1;           // end of the checksummed module area
        public int AreaStart { get; private set; } = -1;
        public bool AreaChecksumOk { get; private set; }
        public int TopSlotEnd { get; private set; } = -1;        // parts must end below this
        public int Floor { get; private set; } = -1;             // parts must start at or above this

        public int BootStart { get; private set; } = -1;
        public int BootChecksumOffset { get; private set; } = -1;
        public bool BootChecksumOk { get; private set; }

        public int BplStart { get; private set; } = -1;
        public int BplEntryDelta { get; private set; }
        public int BplCodeEnd { get; private set; } = -1;        // end of the FF AA AA BA .. marker
        public int BplAreaEnd { get; private set; } = -1;        // end of the zero padding after it

        public int RawRomsipOffset { get; private set; } = -1;
        private int rawRomsipCount;

        public override BiosVendor Vendor { get { return BiosVendor.Ami; } }

        public override IReadOnlyList<BiosModule> AllModules { get { return Modules; } }

        public override bool CanSave { get { return LayoutError == null; } }

        public override bool IsModified
        {
            get { return bootModified || Modules.Count != originalModules.Count || Modules.Where((m, i) => m.IsModified || !ReferenceEquals(m, originalModules[i])).Any(); }
        }

        public override int FreeSpace
        {
            get
            {
                if (!CanSave) return 0;
                int used = Modules.Sum(m => 8 + m.TotalSize + 7);
                return TopSlotEnd - Floor - used;
            }
        }

        public override string LayoutSummary
        {
            get
            {
                return string.Format("AMIBIOS 8, {0} KB, parts {1}-{2}, AMIBIOSC at {3}, boot block {4}",
                    OriginalImage.Length / 1024, Hex(AreaStart), Hex(TopSlotEnd), Hex(AbcOffset), Hex(BootStart));
            }
        }

        public override string ChecksumSummary
        {
            get
            {
                if (AbcOffset < 0) return LayoutError ?? "not found";
                return string.Format("Parts area dword sum {0}, boot block dword sum {1} ({2})",
                    AreaChecksumOk ? "zero" : "NOT zero", BootChecksumOk ? "zero" : "NOT zero", Hex(BootChecksumOffset));
            }
        }

        public static bool IsAmiImage(byte[] d)
        {
            return FindAbc(d) >= 0 && IndexOf(d, BootSignature, 0) >= 0;
        }

        private static int FindAbc(byte[] d)
        {
            int at = 0;
            while (true)
            {
                at = IndexOf(d, AbcSignature, at);
                if (at < 0 || at + 22 > d.Length) return -1;
                // "AMIBIOSC" followed by "AMINCBLK" is a different structure
                if (d[at + 8] != 'A' || d[at + 9] != 'M') return at;
                at++;
            }
        }

        private AmiBios() { }

        public static new AmiBios Load(byte[] data)
        {
            var bios = new AmiBios
            {
                OriginalImage = (byte[])data.Clone(),
                image = (byte[])data.Clone(),
            };
            bios.Parse();
            return bios;
        }

        internal static uint DwordSum(byte[] d, int offset, int length)
        {
            uint sum = 0;
            int end = offset + length;
            int i = offset;
            for (; i + 4 <= end; i += 4) sum += BitConverter.ToUInt32(d, i);
            if (i < end)
            {
                uint last = 0;
                for (int k = 0; i + k < end; k++) last |= (uint)d[i + k] << (8 * k);
                sum += last;
            }
            return sum;
        }

        #region Parsing

        private void Parse()
        {
            if (image.Length > 0x100000) throw new NotSupportedException("AMI images larger than 1 MB are not supported");
            BaseAddress = 0x100000 - image.Length;

            ParseModules();
            ParseBootBlock();
        }

        private void ParseModules()
        {
            AbcOffset = FindAbc(image);
            if (AbcOffset < 0) throw new FormatException("AMIBIOSC structure not found");

            int crcLen = BitConverter.ToUInt16(image, AbcOffset + 12);
            int beginLo = BitConverter.ToUInt16(image, AbcOffset + 18);
            int beginHi = BitConverter.ToUInt16(image, AbcOffset + 20);

            AreaEnd = (AbcOffset + 22 + 0xFFFF) & ~0xFFFF;
            AreaStart = AreaEnd - crcLen * 8;
            AreaChecksumOk = AreaStart >= 0 && DwordSum(image, AreaStart, AreaEnd - AreaStart) == 0;

            int h = (beginHi << 4) + beginLo - BaseAddress;
            var seen = new HashSet<int>();
            while (h >= 0)
            {
                if (!seen.Add(h) || Modules.Count > 0x80) throw new FormatException("AMI part chain loops");
                int previous;
                var m = AmiModule.Parse(image, h, BaseAddress, out previous);
                Modules.Add(m);
                originalModules.Add(m);
                if (previous >= h) throw new FormatException("AMI part chain does not go downwards");
                h = previous;
            }

            if (Modules.Count == 0) throw new FormatException("No AMI parts found");

            var top = Modules[0];
            TopSlotEnd = top.HeaderOffset + AmiModule.StoredHeaderSize + Math.Max(top.OriginalSlot, top.DataSize);
            if (TopSlotEnd > AbcOffset) TopSlotEnd = top.HeaderOffset + AmiModule.StoredHeaderSize + top.DataSize;

            // Free space below the lowest part
            int lowest = Math.Min(AreaStart, Modules[Modules.Count - 1].HeaderOffset - 8);
            int f = lowest;
            while (f > 0 && image[f - 1] == 0xFF) f--;
            Floor = (f + 7) & ~7;

            if (!AreaChecksumOk)
                LayoutError = "The AMI parts area checksum (after AMIBIOSC) does not verify, saving is disabled to protect the image";
        }

        private void ParseBootBlock()
        {
            int boot = IndexOf(image, BootSignature, 0);
            if (boot < 0) return;

            BootStart = boot & ~0xFFFF;
            int bootLength = image.Length - BootStart;
            BootChecksumOffset = image.Length - 0xB0;
            BootChecksumOk = bootLength == 0x10000 && DwordSum(image, BootStart, bootLength) == 0;

            if (!BootChecksumOk)
                Warnings.Add("The boot block dword sum is not zero; ROMSIP and BPL changes are disabled");

            int count;
            int at = Romsip.FindTableRun(image, BootStart, image.Length, out count);
            if (at >= 0)
            {
                RawRomsipOffset = at;
                rawRomsipCount = count;
            }
            else
            {
                Warnings.Add("No ROMSIP tables found in the boot block");
            }

            int pos;
            bplVersion = Bpl.FindVersion(image, BootStart, bootLength, out pos);
            if (bplVersion == null) return;

            // The BPL starts with a far jump to its own code, a little before the version string
            for (int s = pos; s >= Math.Max(BootStart, pos - 0x800); s--)
            {
                int delta;
                if (Bpl.TryGetFarJumpEntry(image, s, s - BootStart, out delta))
                {
                    BplStart = s;
                    BplEntryDelta = delta;
                    break;
                }
            }

            if (BplStart < 0)
            {
                Warnings.Add("The start of the BPL (far jump entry) was not found; the BPL cannot be exported or replaced");
                return;
            }

            BplCodeEnd = Bpl.FindEndMarker(image, pos, Math.Min(image.Length, BplStart + 0x8000));
            if (BplCodeEnd < 0)
            {
                Warnings.Add("The end marker of the BPL was not found; the BPL cannot be exported or replaced");
                BplStart = -1;
                return;
            }

            int e = BplCodeEnd;
            while (e < image.Length && image[e] == 0) e++;
            BplAreaEnd = e;
        }

        #endregion

        #region ROMSIP

        public override int RomsipCount { get { return rawRomsipCount; } }

        public override int RomsipTablesOffset { get { return RawRomsipOffset; } }

        public override string RomsipLocation
        {
            get
            {
                if (RawRomsipOffset < 0) return "not found";
                return string.Format("{0} MCP strap tables at {1} in the boot block", rawRomsipCount, Hex(RawRomsipOffset));
            }
        }

        public override byte[][] GetRomsipTables()
        {
            if (RawRomsipOffset < 0) throw new InvalidOperationException("No ROMSIP tables in this image");
            var r = new byte[rawRomsipCount][];
            for (int i = 0; i < rawRomsipCount; i++)
            {
                r[i] = new byte[Romsip.TableSize];
                Buffer.BlockCopy(image, RawRomsipOffset + i * Romsip.TableSize, r[i], 0, Romsip.TableSize);
            }
            return r;
        }

        public override void ReplaceRomsip(byte[][] tables)
        {
            CheckRomsipCount(tables);
            if (!BootChecksumOk) throw new InvalidOperationException("The boot block checksum does not verify, ROMSIP changes are disabled");

            byte[] before = HasRomsipCopies ? RomsipSector() : null;
            for (int i = 0; i < tables.Length; i++)
                Buffer.BlockCopy(tables[i], 0, image, RawRomsipOffset + i * Romsip.TableSize, Romsip.TableSize);
            if (before != null) RomsipAmi.FollowEdit(before, RomsipSector()).CopyTo(image, RomsipSectorOffset);

            FixBootChecksum(image);
            bootModified = true;
        }

        private int RomsipSectorOffset { get { return RawRomsipOffset - RomsipAmi.TablesAt; } }

        private byte[] RomsipSector() { return image.Skip(RomsipSectorOffset).Take(RomsipAmi.SectorSize).ToArray(); }

        /// <summary>Why settings can't change the tables (RomsipAmi), null when they can.</summary>
        internal string RomsipSettingsProblem
        {
            get
            {
                if (!BootChecksumOk) return "the boot block checksum does not verify.";
                if (RawRomsipOffset < 0 || rawRomsipCount != 4 || RomsipSectorOffset != image.Length - 2 * RomsipAmi.SectorSize) return "its ROMSIP tables are not where the known boards have them.";
                // the chipset finds the tables of the four FSB straps through these pointers
                for (int i = 0; i < 4; i++)
                    if (BitConverter.ToUInt32(image, image.Length - 0x20 + 4 * i) != unchecked((uint)(RawRomsipOffset + i * Romsip.TableSize - image.Length)) ||
                        image[RawRomsipOffset + i * Romsip.TableSize + 0x0C] != 0x0C + 4 * i) return "its ROMSIP tables are not in the order of the known boards.";
                return RomsipAmi.IsFree(RomsipSector()) ? null : "there is other data in front of the ROMSIP tables.";
            }
        }

        /// <summary>The image holds copies of the tables for settings that change them.</summary>
        internal bool HasRomsipCopies { get { return RomsipSettingsProblem == null && RomsipAmi.HasCopies(RomsipSector()); } }

        /// <summary>The tables a setting can choose from.</summary>
        internal List<byte[]> RomsipStored { get { return HasRomsipCopies ? RomsipAmi.ReadProfiles(RomsipSector()) : new List<byte[]>(); } }

        /// <summary>
        /// Keeps the copies while settings change the tables, and takes them out again, with the tables as they were.
        /// stored: the tables a setting chooses from.
        /// </summary>
        internal void SetRomsipCopies(bool on, IList<byte[]> stored)
        {
            if (RomsipSettingsProblem != null) return;
            byte[] before = RomsipSector(), sector = before;
            if (on != RomsipAmi.HasCopies(sector)) sector = on ? RomsipAmi.AddCopies(sector) : RomsipAmi.RemoveCopies(sector);
            if (on) sector = RomsipAmi.WriteProfiles(sector, stored);
            if (sector.SequenceEqual(before)) return;
            sector.CopyTo(image, RomsipSectorOffset);
            FixBootChecksum(image);
            bootModified = true;
        }

        private void FixBootChecksum(byte[] d)
        {
            AmiModule.WriteUInt32(d, BootChecksumOffset, 0);
            uint sum = DwordSum(d, BootStart, d.Length - BootStart);
            AmiModule.WriteUInt32(d, BootChecksumOffset, (uint)-sum);
        }

        #endregion

        #region BPL

        public override string BplVersion { get { return bplVersion; } }

        public override bool BplWritable { get { return BplStart >= 0 && BootChecksumOk; } }

        public override string BplLocation
        {
            get
            {
                if (BplStart < 0) return bplVersion != null ? "found, but its start or end could not be located" : "not found";
                return string.Format("{0} - {1}, code {2:N0} bytes, area {3:N0} bytes (F000:{4:X4} entry)",
                    Hex(BplStart), Hex(BplAreaEnd - 1), BplCodeEnd - BplStart, BplAreaEnd - BplStart, BplStart - BootStart + BplEntryDelta);
            }
        }

        /// <summary>The BPL as a .bpl file: code relocated to F000:0000 and padded with zeros to 19 KB, like the HWBOT files.</summary>
        public override byte[] ExportBpl()
        {
            if (BplStart < 0) throw new InvalidOperationException("No BPL found in this image");
            int code = BplCodeEnd - BplStart;
            byte[] r = new byte[Math.Max(code, Bpl.AwardAreaSize)];
            Buffer.BlockCopy(image, BplStart, r, 0, code);
            AmiModule.WriteUInt16(r, 1, BplEntryDelta);
            return r;
        }

        public override bool CheckBpl(byte[] bpl, out string message)
        {
            if (BplStart < 0) { message = "The BPL area of this image could not be located."; return false; }
            if (!BootChecksumOk) { message = "The boot block checksum does not verify, BPL changes are disabled."; return false; }
            int version;
            if (Bpl.FindVersion(bpl, 0, bpl.Length, out version) == null) { message = "The file has no NVDAMC/NVMM version string."; return false; }

            int delta;
            if (!Bpl.TryGetFarJumpEntry(bpl, 0, 0, out delta))
            {
                message = "This BPL has no far jump entry (Award-native format, e.g. NVDAMC 3.xx). AMI boot blocks need a BPL taken from an AMI image.";
                return false;
            }

            int code = Bpl.FindEndMarker(bpl, 0, bpl.Length);
            if (code < 0 || version >= code - Bpl.EndMarker.Length || version > 0x800 ||
                delta >= code - Bpl.EndMarker.Length)
            {
                message = "Incomplete AMI BPL. Check the entry jump, version and end marker.";
                return false;
            }
            int area = BplAreaEnd - BplStart;
            if (code > area)
            {
                message = string.Format("The BPL code is {0:N0} bytes, the BPL area of this image is {1:N0} bytes.", code, area);
                return false;
            }

            message = string.Format("{0:N0} of {1:N0} bytes used, the rest is zero filled. Experimental: no AMI BPL swap has been tested on hardware.", code, area);
            return true;
        }

        public override List<string> ReplaceBpl(byte[] bpl)
        {
            string check;
            if (!CheckBpl(bpl, out check)) throw new InvalidOperationException(check);

            int delta;
            Bpl.TryGetFarJumpEntry(bpl, 0, 0, out delta);
            int code = Bpl.FindEndMarker(bpl, 0, bpl.Length);
            int area = BplAreaEnd - BplStart;

            for (int i = 0; i < area; i++) image[BplStart + i] = 0;
            Buffer.BlockCopy(bpl, 0, image, BplStart, code);

            // Relocate the entry jump to the BPL's position in segment F000
            int target = BplStart - BootStart + delta;
            AmiModule.WriteUInt16(image, BplStart + 1, target);

            FixBootChecksum(image);
            bootModified = true;

            int pos;
            bplVersion = Bpl.FindVersion(image, BootStart, image.Length - BootStart, out pos);
            BplCodeEnd = BplStart + code;
            BplEntryDelta = delta;

            return new List<string>
            {
                string.Format("Wrote {0:N0} bytes at {1:X}h, entry relocated to F000:{2:X4}", code, BplStart, target),
                "Boot block checksum updated",
            };
        }

        #endregion

        #region Option ROMs and modules

        private AmiModule Own(BiosModule module)
        {
            var m = module as AmiModule;
            if (m == null || !Modules.Contains(m)) throw new ArgumentException("Part is not part of this image");
            return m;
        }

        public override string LegacyRomSlotDescription
        {
            get { return "AMI has no ISA ROM slot: the ROM replaces the onboard LAN PXE ROM (PCI 10DE:0086), as in digitalbath's K7NF2 mods. LAN and LAN boot must be enabled in setup."; }
        }

        public override BiosModule FindLegacyRomModule()
        {
            return Modules.FirstOrDefault(m => m.PartId == AmiModule.PciRomId && m.RealCS == LegacyRomTarget);
        }

        public override bool CanAddLegacyRom { get { return false; } }

        public override BiosModule InsertLegacyRom(byte[] data, string name)
        {
            var target = FindLegacyRomModule();
            if (target == null)
                throw new InvalidOperationException("This image has no LAN option ROM part (PCI 10DE:0086) to put a legacy ROM in. Add it as a PCI ROM with a matching PCI header instead.");
            // This LAN slot also accepts signed legacy ROMs without PCIR.
            Own(target).SetData(data, allowLegacy: true);
            return target;
        }

        public override BiosModule FindMatchingPciModule(OptionRom rom)
        {
            if (rom == null || !rom.IsPci) return null;
            // The part is bound to a PCI id (RealCS) that can differ from the ROM's own header
            // (the K7NF2 LAN part is bound to 10DE:0086, its ROM says 10DE:008C): match either
            uint id = (uint)(rom.VendorId | rom.DeviceId << 16);
            var bound = Modules.FirstOrDefault(m => m.PartId == AmiModule.PciRomId && m.RealCS == id);
            return bound ?? base.FindMatchingPciModule(rom);
        }

        public override BiosModule AddPciRom(byte[] data, string name, OptionRom info)
        {
            if (info == null || !info.IsPci) throw new InvalidOperationException("Only ROMs with a PCI data structure can be added to an AMI image");
            var m = AmiModule.CreatePciRom(info, data);

            // Insert just above the Image Info part at the bottom, so fewer parts move
            int at = Modules.Count;
            if (at > 0 && Modules[at - 1].PartId == AmiModule.ImageInfoId) at--;
            Modules.Insert(at, m);
            return m;
        }

        public override void ReplaceModule(BiosModule module, byte[] data, string newName)
        {
            var m = Own(module);
            m.SetData(data);
        }

        public override void RemoveModule(BiosModule module)
        {
            var m = Own(module);
            if (m.IsEssential) throw new InvalidOperationException(m.TypeName + " is required by the BIOS and cannot be removed");
            if (Modules.IndexOf(m) == 0) throw new InvalidOperationException("The top part cannot be removed");
            Modules.Remove(m);
        }

        #endregion

        #region Building

        /// <summary>
        /// Parts above the first changed one keep their place. The rest are packed downwards
        /// below them (8 byte record + header + data, headers 8 byte aligned), the chain pointers
        /// and the area length are updated and both checksums are corrected.
        /// </summary>
        public override byte[] Build(List<string> log)
        {
            if (!CanSave) throw new InvalidOperationException(LayoutError);

            byte[] output = (byte[])image.Clone();

            int keep = 0;
            while (keep < Modules.Count && keep < originalModules.Count &&
                   ReferenceEquals(Modules[keep], originalModules[keep]) && !Modules[keep].IsModified)
            {
                keep++;
            }

            bool partsChanged = keep < Modules.Count || keep < originalModules.Count;
            int lowestRecord = AreaStart;

            if (partsChanged)
            {
                // Below the untouched part above, or below the top slot when the top part changes
                int ceiling = keep > 0 ? Modules[keep - 1].HeaderOffset - 8 : TopSlotEnd;
                for (int i = Floor; i < ceiling; i++) output[i] = 0xFF;

                var headers = new int[Modules.Count];
                for (int i = 0; i < keep; i++) headers[i] = Modules[i].HeaderOffset;

                for (int i = keep; i < Modules.Count; i++)
                {
                    var m = Modules[i];
                    int h = (ceiling - m.TotalSize) & ~7;
                    if (h - 8 < Floor)
                        throw new InvalidOperationException(string.Format("Not enough space for the parts: {0} more bytes are needed", Floor - (h - 8)));
                    headers[i] = h;
                    ceiling = h - 8;
                }

                for (int i = keep; i < Modules.Count; i++)
                {
                    int previous = i + 1 < Modules.Count ? headers[i + 1] : -1;
                    Modules[i].Write(output, headers[i], previous, BaseAddress);
                    if (log != null)
                        log.Add(string.Format("Wrote {0} at {1:X}h ({2} bytes)", Modules[i].TypeName, headers[i], Modules[i].TotalSize));
                }

                // The part above the rebuilt ones (or AMIBIOSC for the top part) points to the first of them
                int pointer = keep > 0 ? headers[keep - 1] : AbcOffset + 18;
                int link = keep < Modules.Count ? headers[keep] + BaseAddress : -1;
                if (link < 0)
                {
                    AmiModule.WriteUInt32(output, pointer, 0xFFFFFFFF);
                }
                else
                {
                    AmiModule.WriteUInt16(output, pointer, link & 0xF);
                    AmiModule.WriteUInt16(output, pointer + 2, link >> 4);
                }

                // Relinking changes the preceding part's header, which participates
                // in its own record checksum. Keep its original slot and padding.
                if (keep > 0 && BitConverter.ToUInt32(output, pointer) != BitConverter.ToUInt32(image, pointer))
                {
                    var previous = Modules[keep - 1];
                    int slot = BitConverter.ToInt32(output, pointer - 8);
                    int ceilingAbove = keep == 1 ? AbcOffset : headers[keep - 2] - 8;
                    if (slot < previous.DataSize || slot > ceilingAbove - pointer - AmiModule.StoredHeaderSize)
                        throw new InvalidOperationException("Invalid slot size for relinked AMI part " + previous.TypeName);
                    AmiModule.UpdateRecordChecksum(output, pointer, slot);
                    if (AmiModule.RecordSum(output, pointer, slot) != 0)
                        throw new InvalidOperationException("Invalid checksum on relinked AMI part");
                }

                lowestRecord = (headers[Modules.Count - 1] - 8) & ~7;
            }

            // Area length and checksum after AMIBIOSC
            int crcLen = (AreaEnd - lowestRecord) / 8;
            if (crcLen > 0xFFFF) throw new InvalidOperationException("The parts area is too large");
            AmiModule.WriteUInt16(output, AbcOffset + 12, crcLen);
            AmiModule.WriteUInt32(output, AbcOffset + 14, 0);
            uint sum = DwordSum(output, lowestRecord, AreaEnd - lowestRecord);
            AmiModule.WriteUInt32(output, AbcOffset + 14, (uint)-sum);

            if (BootChecksumOk) FixBootChecksum(output);

            if (log != null)
                log.Add(string.Format("Parts area {0:X}h-{1:X}h ({2} x 8 bytes), checksum {3:X8}h; boot block checksum at {4:X}h",
                    lowestRecord, AreaEnd, crcLen, BitConverter.ToUInt32(output, AbcOffset + 14), BootChecksumOffset));

            VerifyRecords(output, keep);
            Verify(output, log);
            return output;
        }

        private void VerifyRecords(byte[] output, int keep)
        {
            int link = AbcOffset + 18;
            int ceiling = AbcOffset;
            for (int i = 0; i < Modules.Count; i++)
            {
                int h = (BitConverter.ToUInt16(output, link + 2) << 4) + BitConverter.ToUInt16(output, link) - BaseAddress;
                var m = Modules[i];
                if (h < 8 || h > ceiling - AmiModule.StoredHeaderSize - m.DataSize)
                    throw new InvalidOperationException("AMI part outside its slot: " + m.TypeName);
                if (i >= keep && (h - 8 < Floor || h + m.TotalSize > ceiling ||
                    BitConverter.ToInt32(output, h - 8) != m.SlotSize ||
                    AmiModule.RecordSum(output, h, m.SlotSize) != 0))
                    throw new InvalidOperationException("Invalid rebuilt AMI record: " + m.TypeName);
                ceiling = h - 8;
                link = h;
            }
            int end = keep == 0 ? TopSlotEnd : Modules[keep - 1].HeaderOffset - 8;
            for (int i = 0; i < output.Length; i++)
            {
                if (output[i] == image[i]) continue;
                if (i >= AbcOffset + 12 && i < AbcOffset + (keep == 0 ? 22 : 18)) continue;
                if (BootChecksumOk && i >= BootChecksumOffset && i < BootChecksumOffset + 4) continue;
                if (keep < Modules.Count || keep < originalModules.Count)
                {
                    if (i >= Floor && i < end) continue;
                    if (keep > 0 && i >= end + 4 && i < end + 12) continue;
                }
                throw new InvalidOperationException("Unexpected AMI write at " + Hex(i));
            }
        }

        private void Verify(byte[] output, List<string> log)
        {
            var check = Load(output);

            if (!check.AreaChecksumOk) throw new InvalidOperationException("Verification failed: parts area checksum");
            if (BootChecksumOk && !check.BootChecksumOk) throw new InvalidOperationException("Verification failed: boot block checksum");

            if (check.Modules.Count != Modules.Count)
                throw new InvalidOperationException(string.Format("Verification failed: {0} parts written, {1} found", Modules.Count, check.Modules.Count));

            for (int i = 0; i < Modules.Count; i++)
            {
                var a = Modules[i];
                var b = check.Modules[i];
                if (a.PartId != b.PartId || a.RealCS != b.RealCS || a.IsCompressed != b.IsCompressed)
                    throw new InvalidOperationException("Verification failed: part " + i + " differs");
                if (!a.GetData().SequenceEqual(b.GetData()))
                    throw new InvalidOperationException("Verification failed: contents of " + a.TypeName + " differ");
            }

            if (RawRomsipOffset >= 0 && !Romsip.Join(check.GetRomsipTables()).SequenceEqual(Romsip.Join(GetRomsipTables())))
                throw new InvalidOperationException("Verification failed: ROMSIP tables differ");

            if (check.BplVersion != BplVersion || check.BplStart != BplStart ||
                check.BplCodeEnd != BplCodeEnd || check.BplEntryDelta != BplEntryDelta)
                throw new InvalidOperationException("Verification failed: AMI BPL location, entry or version differs");

            if (log != null)
                log.Add(string.Format("Verified: {0} parts read back with identical contents, both checksums OK", check.Modules.Count));
        }

        #endregion
    }
}
