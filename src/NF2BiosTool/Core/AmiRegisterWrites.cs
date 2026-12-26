using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// Register writes for setup settings of an AMI BIOS, made by code in the SLAB part, so no option ROM is needed.
    ///
    /// SMI_STRUCSEG (ADAA0h on the ASRock K7NF2-RAID) holds the records of the BIOS's SMI handlers: "$SMIxx", word flags, then
    /// four far pointers. POST calls the first pointer of every record at checkpoint 20h, before it sets up the PCI devices, and the
    /// second one at checkpoint 90h, behind the option ROMs and its own chipset code. Both are called once, with the SMM memory
    /// open. The writes go in front of the two functions of one record:
    ///   early settings   checkpoint 20h
    ///   the others       checkpoint 90h
    /// POST checks CMOS at checkpoint 04h and loads the fail-safe defaults when it is bad, so the code needs no check of its own.
    ///
    /// The added part follows the records (and stays in front of the multiplier handler, MultiplierAmi.cs):
    ///   "$NFW", word length of the part, byte version, byte settings with parents, word offset of the record, the two pointers of
    ///   the BIOS, the settings (EarlyHook.Serialize, the early ones first, their number in front), the code, zeros up to a multiple of 16
    /// and, when settings change the ROMSIP tables, the code for that (RomsipAmi) with its list and its 4 KB buffer.
    /// </summary>
    public static class AmiRegisterWrites
    {
        private const string RecordSection = "SMI_STRUCSEG", PostSection = "POST_CSEG";
        private const int RecordSize = 0x18, PostFunctions = 8, Header = 0x12;
        private const byte Version = 1;
        private static readonly byte[] Mark = Encoding.ASCII.GetBytes("$NFW"), MultiplierMark = Encoding.ASCII.GetBytes("$NFM");
        private static readonly byte[] AlwaysOn = { 0xB0, 0x01, 0xCB };     // mov al,1; retf: the handler reports that it is there

        public sealed class Info
        {
            /// <summary>Why this image can't have register writes, null when it can.</summary>
            public string Problem { get; internal set; }
            /// <summary>In the order they are written: the early ones, then the others.</summary>
            public List<NftField> Fields { get; } = new List<NftField>();
            /// <summary>Bytes of the added part.</summary>
            public int Length { get; internal set; }
            internal int Start = -1, Record;
            internal byte[] Pointers;
        }

        public static Info Detect(byte[] slab)
        {
            var info = new Info();
            try
            {
                int start;
                byte[] d = AmiSetup.Section(slab, RecordSection, out start);
                Read(d, info);
                if (info.Start < 0) FindRecord(d, AmiSetup.Section(slab, PostSection, out start), info);
            }
            catch (FormatException ex) { info.Problem = ex.Message; }
            catch (IndexOutOfRangeException) { info.Problem = "the records of the SMI handlers run past their section."; }
            return info;
        }

        private static void Read(byte[] d, Info info)
        {
            for (int p = 0; p + Header < d.Length; p += 16)
            {
                int length = Word(d, p + 4), end = p + length;
                if (!Mark.SequenceEqual(d.Skip(p).Take(4)) || length % 16 != 0 || end > d.Length || end < d.Length && !MultiplierMark.SequenceEqual(d.Skip(end).Take(4))) continue;
                if (d[p + 6] != Version) throw new FormatException("the register writes were made by another version of this tool.");
                info.Start = p;
                info.Length = length;
                info.Record = Word(d, p + 8);
                info.Pointers = d.Skip(p + 10).Take(8).ToArray();
                int at = p + Header, early = d[at++];
                info.Fields.AddRange(EarlyHook.Deserialize(d, ref at, d[p + 7] != 0));
                for (int i = 0; i < info.Fields.Count; i++) info.Fields[i].Early = i < early;
                return;
            }
        }

        /// <summary>The last record whose handler reports that it is always there, but not the first: that one is for the multiplier handler.</summary>
        private static void FindRecord(byte[] d, byte[] post, Info info)
        {
            const string Unknown = "the SMI handler records of this image don't have the known layout.";
            int postSegment = -1, count = 0;
            for (; count * RecordSize + RecordSize <= d.Length && Encoding.ASCII.GetString(d, count * RecordSize, 4) == "$SMI"; count++)
            {
                int p = count * RecordSize + PostFunctions, code = Word(d, p);
                if (code + 3 > post.Length || !post.Skip(code).Take(3).SequenceEqual(AlwaysOn)) continue;
                if (postSegment >= 0 && Word(d, p + 2) != postSegment) continue;
                postSegment = Word(d, p + 2);
                info.Record = p - PostFunctions;
            }
            // POST calls both functions with "call far gs:[di+8]" and "call far gs:[di+0Ch]"
            if (count < 2 || info.Record == 0 || !Contains(post, 0x65, 0xFF, 0x5D, 0x08) || !Contains(post, 0x65, 0xFF, 0x5D, 0x0C)) throw new FormatException(Unknown);
            info.Pointers = d.Skip(info.Record + PostFunctions).Take(8).ToArray();
        }

        /// <summary>The SLAB part with exactly these writes; an empty list takes the code out. Fields without a register write are left out.</summary>
        public static byte[] Apply(byte[] slab, IEnumerable<NftField> fields, List<string> log = null)
        {
            var list = fields.Where(f => f.Actions.Count > 0).OrderBy(f => f.Early ? 0 : 1).ThenBy(f => f.CmosIndex < 0x80 ? 0 : 1).ToList();   // the lower bank first, as EarlyHook.Model
            var info = Detect(slab);
            if (info.Problem != null)
            {
                if (list.Count == 0) return slab;
                throw new InvalidOperationException("This BIOS can't write registers for settings: " + info.Problem);
            }
            if (list.Count == 0 && info.Start < 0) return slab;
            bool romsip = list.Any(ChangesRomsip);
            if (romsip && RomsipAmi.Problem(slab) != null) throw new InvalidOperationException("Settings can't change the ROMSIP tables of this image: " + RomsipAmi.Problem(slab));
            var errors = EarlyHook.Validate(list, 0x80, 0x100).Select(e => e.Replace("Early s", "S").Replace(" early", "")).ToList();
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));

            // the multiplier handler is written for its place, so it comes out and goes in again
            var multiplier = MultiplierSmi.DetectAmi(slab, true);
            bool again = multiplier.State == MultiplierSmi.State.Applied || multiplier.State == MultiplierSmi.State.OtherVersion;
            byte[] result = again ? MultiplierSmi.RemoveAmi(slab, true) : slab;

            int start;
            byte[] records = AmiSetup.Section(result, RecordSection, out start);
            if (info.Start >= 0)
            {
                Buffer.BlockCopy(info.Pointers, 0, records, info.Record + PostFunctions, 8);
                if (records.Length != info.Start + info.Length) throw new InvalidOperationException("There is unknown data behind the register writes.");
                Array.Resize(ref records, info.Start);
            }
            long address = AmiSetup.SectionAddress(result, RecordSection);
            if (list.Count > 0)
            {
                if ((address + records.Length) % 16 != 0) throw new InvalidOperationException("The SMI handler records of this image don't end on a paragraph.");
                int early, late;
                int segment = (int)((address + records.Length) >> 4);
                byte[] part = Build(list, info, segment, romsip ? slab : null, out early, out late);
                long end = address + records.Length + part.Length, limit = Math.Min(AmiSetup.SectionLimit(result, RecordSection), (address | 0xFFFF) + 1);
                if (end > limit) throw new InvalidOperationException(string.Format("The register writes need {0} bytes and {1} are free. Use fewer settings.", part.Length, limit - address - records.Length));
                if (early >= 0) SetPointer(records, info.Record + PostFunctions, segment, early);
                if (late >= 0) SetPointer(records, info.Record + PostFunctions + 4, segment, late);
                records = records.Concat(part).ToArray();
                Check(records, address, info, list, romsip ? RomsipAmi.Find(slab) : null);
                log?.Add(string.Format("register writes for {0} setting{1}: {2} bytes at {3:X5}h, called by POST at checkpoint {4}", list.Count, list.Count == 1 ? "" : "s", part.Length, segment * 16,
                    late < 0 ? "20h" : early < 0 ? "90h" : "20h and 90h"));
                if (romsip) log?.Add("settings change the ROMSIP tables: POST writes them to the flash chip and restarts when they changed");
            }
            else log?.Add("no register writes any more, their code is removed");
            result = AmiSetup.ReplaceSection(result, RecordSection, records);
            return again ? MultiplierSmi.ApplyAmi(result, true, multiplier.Setup) : result;
        }

        internal static bool ChangesRomsip(NftField field) { return field.Actions.Any(a => a.IsRomsip); }

        private static bool WritesRegisters(NftField field) { return field.Actions.Any(a => !a.IsRomsip); }

        /// <summary>romsip: the SLAB part when settings change the ROMSIP tables, else null.</summary>
        private static byte[] Build(IList<NftField> fields, Info info, int segment, byte[] romsip, out int early, out int late)
        {
            bool gated = fields.Any(f => f.Gates.Count > 0);
            var b = new List<byte>(Mark) { 0, 0, Version, (byte)(gated ? 1 : 0), (byte)info.Record, (byte)(info.Record >> 8) };
            b.AddRange(info.Pointers);
            b.Add((byte)fields.Count(f => f.Early));
            b.AddRange(EarlyHook.Serialize(fields, gated));
            early = AddCode(b, fields.Where(f => f.Early && WritesRegisters(f)).ToList(), info.Pointers.Take(4), false);
            late = AddCode(b, fields.Where(f => !f.Early && WritesRegisters(f)).ToList(), info.Pointers.Skip(4), romsip != null);
            while (b.Count % 16 != 0) b.Add(0);
            if (romsip != null)
            {
                int entry, place = segment + b.Count / 16;
                byte[] code = RomsipAmi.Build(romsip, fields.Where(ChangesRomsip), out entry);
                b[late + 1] = (byte)entry; b[late + 2] = (byte)(entry >> 8);
                b[late + 3] = (byte)place; b[late + 4] = (byte)(place >> 8);
                b.AddRange(code);
                while (b.Count % 16 != 0) b.Add(0);
            }
            if (b.Count > 0xFFF0) throw new InvalidOperationException("Too many register writes.");
            var d = b.ToArray();
            d[4] = (byte)d.Length;
            d[5] = (byte)(d.Length >> 8);
            return d;
        }

        /// <summary>The writes with every register saved, then a jump to the function of the BIOS. Returns where the code starts.</summary>
        private static int AddCode(List<byte> b, IList<NftField> fields, IEnumerable<byte> next, bool romsip)
        {
            if (fields.Count == 0 && !romsip) return -1;
            int start = b.Count;
            if (romsip) b.AddRange(new byte[] { 0x9A, 0, 0, 0, 0 });    // call far, the address follows
            if (fields.Count > 0)
            {
                b.AddRange(LateHook.Prologue);
                foreach (var f in fields) b.AddRange(EarlyHook.FieldCode(f));
                b.AddRange(LateHook.Epilogue);
            }
            b.Add(0xEA);        // jmp far
            b.AddRange(next);
            return start;
        }

        #region Emulator check

        private sealed class CheckBus : IX86Bus
        {
            public readonly byte[] Cmos = new byte[256];
            public readonly Dictionary<uint, uint> Pci = new Dictionary<uint, uint>();
            public readonly List<uint> Writes = new List<uint>();
            public string Bad;
            public byte[] Flash, Before;        // with settings that change the ROMSIP tables
            public RomsipAmi.Places Places;
            public int Erased, Written, BadWrites, Restarts;
            public bool Other;          // another kind of chip
            private byte index;
            private uint address;

            public uint PortIn(ushort port, int size)
            {
                uint value = 0;
                if (port == 0x73 && size == 8) return Cmos[index];
                if (port != 0xCFC || size != 32) Bad = Bad ?? string.Format("reads port {0:X}h", port);
                else Pci.TryGetValue(address, out value);
                return value;
            }

            public void PortOut(ushort port, int size, uint value)
            {
                if (port == 0x72 && size == 8) index = (byte)value;
                else if (port == 0xCF8 && size == 32) address = value;
                else if (port == 0xCF9 && size == 8 && Flash != null) { if (value == 6) Restarts++; }
                else if (port == 0xCFC && size == 32) { Pci[address] = value; Writes.Add(address); }
                else Bad = Bad ?? string.Format("writes port {0:X}h", port);
            }

            /// <summary>F1h and F2h stand for the flash functions of the BIOS.</summary>
            public bool HandleInterrupt(X86Cpu cpu, byte vector)
            {
                if (Flash == null || vector != 0xF1 && vector != 0xF2) { Bad = Bad ?? "interrupt"; return false; }
                if (vector == 0xF1)
                {
                    cpu.Mem[0xF0000 + Places.Found] = (byte)(Other ? 0 : Places.Chip);
                    cpu.Mem[0xF0001 + Places.Found] = (byte)(Places.Chip >> 8);
                    cpu.Mem[0xF0000 + Places.Unit] = 0;
                    cpu.Mem[0xF0001 + Places.Unit] = RomsipAmi.SectorSize >> 8;
                    return true;
                }
                int call = (int)(cpu.R[5] & 0xFFFF) - Places.Chip;
                if (Other || cpu.R[6] != 0xFFFFE000 || cpu.R[1] != RomsipAmi.SectorSize || call != 2 && call != 4) { Bad = Bad ?? "writes a wrong part of the flash chip"; return true; }
                int at = Flash.Length - 2 * RomsipAmi.SectorSize;
                for (int i = 0; i < RomsipAmi.SectorSize; i++) Flash[at + i] = call == 2 ? (byte)0xFF : (byte)(Flash[at + i] & cpu.Rd8(cpu.R[7] + (uint)i));
                if (call == 2) Erased++;
                else if (++Written <= BadWrites) Flash[at + 0xD40] ^= 4;
                return true;
            }
        }

        /// <summary>Calls both functions as POST does, with random CMOS and registers, and compares with the model of the writes. Throws when something differs.</summary>
        private static void Check(byte[] records, long address, Info info, List<NftField> fields, RomsipAmi.Places romsip)
        {
            const int Cases = 150;
            var random = new Random(17);
            var addresses = fields.SelectMany(f => f.Actions).Select(a => a.PciAddress).Distinct().ToList();
            for (int n = 0; n < 2 * Cases; n++)
            {
                bool early = n < Cases, tables = romsip != null && !early;
                var mine = fields.Where(f => f.Early == early && WritesRegisters(f)).ToList();
                if (mine.Count == 0 && !tables || tables && n >= Cases + RomsipCases) continue;
                var bus = new CheckBus();
                random.NextBytes(bus.Cmos);
                foreach (var f in fields)
                {
                    // zero, small and parent values often
                    if (random.Next(4) == 0) bus.Cmos[f.CmosIndex] &= (byte)~f.CmosMask;
                    foreach (var g in f.Gates.Where(g => random.Next(3) == 0 && g.ParentMask < 0x100))
                        bus.Cmos[g.ParentIndex] = (byte)(bus.Cmos[g.ParentIndex] & ~g.ParentMask | g.Value * (g.ParentMask & -g.ParentMask) & g.ParentMask);
                }
                foreach (uint a in addresses) bus.Pci[a] = (uint)random.Next(0x10000) << 16 | (uint)random.Next(0x10000);
                var expected = new Dictionary<uint, uint>(bus.Pci);
                var writes = new List<uint>();
                EarlyHook.Model(mine, i => bus.Cmos[i], expected, writes, unguarded: true);

                int pointer = info.Record + PostFunctions + (early ? 0 : 4), next = early ? 0 : 4;
                var cpu = new X86Cpu { Bus = bus, ExitSegment = (ushort)Word(info.Pointers, next + 2), ExitOffset = Word(info.Pointers, next) };
                cpu.Load((ushort)(address >> 4), 0, records);
                byte[] wanted = null;
                if (tables) wanted = PrepareRomsip(cpu, bus, romsip, fields, random, n - Cases);
                for (int r = 0; r < 8; r++) cpu.R[r] = (uint)random.Next(0x10000) << 16 | (uint)random.Next(0x10000);
                for (int r = 0; r < 6; r++) cpu.S[r] = (ushort)random.Next(0x10000);
                cpu.R[4] = (uint)(0x3000 + 2 * random.Next(0x800));
                cpu.S[X86Cpu.SS] = 0x53;    // the stack of POST
                cpu.S[X86Cpu.CS] = (ushort)Word(records, pointer + 2);
                cpu.Ip = (uint)Word(records, pointer);
                cpu.Flags = 2 | (uint)(random.Next(2) * 0x200) | (uint)(random.Next(2) * X86Cpu.CF);
                uint[] registers = (uint[])cpu.R.Clone();
                ushort[] segments = (ushort[])cpu.S.Clone();
                uint flags = cpu.Flags;
                string why = null;
                try
                {
                    for (int k = 0; k < 400000 && !cpu.Exited && bus.Restarts == 0; k++) cpu.Step();
                    if (tables)
                    {
                        // a changed table is in the flash before the restart, and the next start finds nothing to do
                        int at = bus.Flash.Length - wanted.Length;
                        bool right = bus.Flash.Skip(at).SequenceEqual(wanted), needed = !bus.Before.SequenceEqual(wanted);
                        if (bus.Bad != null) why = bus.Bad;
                        else if (!right) why = "leaves a wrong ROMSIP table in the flash chip";
                        else if (bus.Restarts != (needed ? 1 : 0) || bus.Erased != (needed ? bus.BadWrites + 1 : 0)) why = "writes the ROMSIP tables when it should not, or the other way round";
                        if (why == null && needed) continue;
                    }
                    if (why != null) { }
                    else if (!cpu.Exited) why = "does not reach the function of the BIOS";
                    else if (bus.Bad != null) why = bus.Bad;
                    else if (!cpu.R.SequenceEqual(registers) || !cpu.S.Where((s, i) => i != X86Cpu.CS).SequenceEqual(segments.Where((s, i) => i != X86Cpu.CS)) || (cpu.Flags & 0xFD5) != (flags & 0xFD5)) why = "changes the registers of POST";
                    else if (!bus.Writes.SequenceEqual(writes) || addresses.Any(a => bus.Pci[a] != expected[a])) why = "writes other values than the settings ask for";
                }
                catch (EmuFault ex) { why = ex.Message; }
                if (why != null) throw new InvalidOperationException("The code for the register writes failed its check, nothing was changed: it " + why + ".");
            }
        }

        private const int RomsipCases = 16;

        /// <summary>
        /// A flash chip with random tables, some of them changed by a start before, and the flash functions of the BIOS as interrupts.
        ///
        /// Returns what must be in the last 8 KB of the chip afterwards.
        /// </summary>
        private static byte[] PrepareRomsip(X86Cpu cpu, CheckBus bus, RomsipAmi.Places romsip, List<NftField> fields, Random random, int n)
        {
            const int Size = 2 * RomsipAmi.SectorSize;
            var sector = new byte[RomsipAmi.SectorSize];
            for (int i = RomsipAmi.TablesAt; i < sector.Length; i++) sector[i] = (byte)random.Next(256);
            byte[] list = RomsipAmi.Encode(fields.Where(ChangesRomsip));
            if (n != 1) sector = RomsipAmi.AddCopies(sector);       // 1: flashed without the boot block
            if (n != 1 && fields.Any(RomsipAmi.IsChooser))
                sector = RomsipAmi.WriteProfiles(sector, Enumerable.Range(0, random.Next(RomsipAmi.MaxProfiles + 1)).Select(i => { var t = new byte[Romsip.TableSize]; random.NextBytes(t); return t; }).ToList());
            byte[] expected = RomsipAmi.Expected(sector, list, i => bus.Cmos[i]);
            if (n == 2) sector = expected;                          // nothing to do
            else if (n > 2 && n % 2 == 0)                           // other settings before
            {
                var other = new byte[256];
                random.NextBytes(other);
                sector = RomsipAmi.Expected(sector, list, i => other[i]);
                expected = RomsipAmi.Expected(sector, list, i => bus.Cmos[i]);
            }
            bus.Other = n == 3;                                     // a chip with larger sectors
            if (bus.Other) expected = sector;
            bus.BadWrites = n == 5 ? 2 : 0;
            bus.Places = romsip;
            bus.Flash = new byte[Size];
            sector.CopyTo(bus.Flash, 0);
            cpu.Flash = bus.Flash;
            bus.Before = (byte[])bus.Flash.Clone();
            cpu.SegmentLimitSwitch = true;
            foreach (int vector in new[] { 0xF1, 0xF2 })
                cpu.Load(0, (uint)(4 * vector), BitConverter.GetBytes((uint)X86Cpu.StubSegment << 16 | X86Cpu.StubOffset));
            cpu.Load(0xF000, (ushort)romsip.Open, new byte[] { 0xCD, 0xF1, 0xCB });
            cpu.Load(0xF000, (ushort)romsip.Write, new byte[] { 0xCD, 0xF2, 0xCB });
            return expected.Concat(new byte[RomsipAmi.SectorSize]).ToArray();
        }

        #endregion

        private static void SetPointer(byte[] d, int at, int segment, int offset)
        {
            d[at] = (byte)offset; d[at + 1] = (byte)(offset >> 8);
            d[at + 2] = (byte)segment; d[at + 3] = (byte)(segment >> 8);
        }

        private static int Word(byte[] d, int o) { return d[o] | d[o + 1] << 8; }

        private static bool Contains(byte[] d, params byte[] what)
        {
            for (int i = 0; i + what.Length <= d.Length; i++)
            {
                int k = 0;
                while (k < what.Length && d[i + k] == what[k]) k++;
                if (k == what.Length) return true;
            }
            return false;
        }
    }
}
