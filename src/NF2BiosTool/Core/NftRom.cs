using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NF2BiosTool.Core
{
    /// <summary>One register write of a tweak field.</summary>
    public sealed class NftAction
    {
        /// <summary>CF8h address: 80000000h | bus&lt;&lt;16 | dev&lt;&lt;11 | fn&lt;&lt;8 | reg (dword aligned).</summary>
        public uint PciAddress { get; set; }
        public uint WriteMask { get; set; }
        public uint Multiplier { get; set; }

        public int Bus { get { return (int)((PciAddress >> 16) & 0xFF); } }
        public int Device { get { return (int)((PciAddress >> 11) & 0x1F); } }
        public int Function { get { return (int)((PciAddress >> 8) & 0x07); } }
        public int Register { get { return (int)(PciAddress & 0xFC); } }

        // A write into the ROMSIP table instead of a PCI register. Bit 31 stays clear, so it can never be sent to CF8h.
        private const uint RomsipSpace = 0x52530000u;
        private const uint RomsipRows = 0x100, RomsipZero = 0x200;

        /// <summary>
        /// The write changes the ROMSIP table the BIOS programs into its flash slot (RomsipOverrides), not a register:
        /// Register is the table offset, EveryRow repeats it for each 8-byte multiplier row from there on.
        /// </summary>
        public bool IsRomsip { get { return IsRomsipAddress(PciAddress); } }
        internal static bool IsRomsipAddress(uint address) { return (address & 0xFFFF0000u) == RomsipSpace; }
        public bool EveryRow { get { return IsRomsip && (PciAddress & RomsipRows) != 0; } }

        /// <summary>
        /// A typed 1 writes 0 into the table. Setup saves 0 for Auto, so a number typed in Setup could not reach 0 otherwise.
        /// </summary>
        public bool OneIsZero { get { return IsRomsip && (PciAddress & RomsipZero) != 0; } }

        /// <summary>The place the write goes to, without OneIsZero: the same for all writes to one register or table dword.</summary>
        internal uint TargetAddress { get { return OneIsZero ? PciAddress & ~RomsipZero : PciAddress; } }

        public static uint MakeRomsipAddress(int offset, bool everyRow, bool oneIsZero = false)
        {
            return RomsipSpace | (everyRow ? RomsipRows : 0u) | (oneIsZero ? RomsipZero : 0u) | (uint)(offset & 0xFC);
        }

        public static uint MakeAddress(int bus, int dev, int fn, int reg)
        {
            return 0x80000000u | (uint)(bus & 0xFF) << 16 | (uint)(dev & 0x1F) << 11 | (uint)(fn & 7) << 8 | (uint)(reg & 0xFC);
        }

        public NftAction Clone()
        {
            return new NftAction { PciAddress = PciAddress, WriteMask = WriteMask, Multiplier = Multiplier };
        }
    }

    /// <summary>
    /// A condition on a parent setting that must hold for a field's register writes to run (a sub-item whose parent
    /// disables it keeps its CMOS value, but its registers are left alone). Parent value = (CMOS[index] | CMOS[index+1] &lt;&lt; 8
    /// &amp; mask) &gt;&gt; lowest mask bit, read straight from the RTC (70h/71h below 80h, 72h/73h above), the same value the setup
    /// engine compares when it greys the child.
    /// </summary>
    public sealed class NftGate
    {
        public byte ParentIndex { get; set; }
        public ushort ParentMask { get; set; }
        public LinkKind Kind { get; set; }
        public ushort Value { get; set; }

        /// <summary>Whether the children's registers are written for this parent value.</summary>
        public bool Allows(int parentValue)
        {
            return new ItemLink { Kind = Kind, Value = Value }.ChildrenEnabled(parentValue);
        }

        /// <summary>The parent's value as the gate reads it.</summary>
        public int ParentValue(Func<int, byte> cmos)
        {
            int raw = cmos(ParentIndex) | cmos((ParentIndex + 1) & 0xFF) << 8;
            int m = ParentMask;
            raw &= m;
            while (m != 0 && (m & 1) == 0) { m >>= 1; raw >>= 1; }
            return raw;
        }

        public NftGate Clone() { return new NftGate { ParentIndex = ParentIndex, ParentMask = ParentMask, Kind = Kind, Value = Value }; }

        public bool SameAs(NftGate g) { return g != null && g.ParentIndex == ParentIndex && g.ParentMask == ParentMask && g.Kind == Kind && g.Value == Value; }

        public override string ToString()
        {
            string rule;
            switch (Kind)
            {
                case LinkKind.EnableWhenEqual: rule = "= {2}"; break;
                case LinkKind.DisableWhenEqual: rule = "is not {2}"; break;
                case LinkKind.DisableWhenBelow: rule = ">= {2}"; break;
                default: rule = "<= {2}"; break;
            }
            return string.Format("CMOS {0:X2}h/{1:X4}h " + rule, ParentIndex, ParentMask, Value);
        }

        /// <summary>Every gate of the list allows the writes (an empty list always does).</summary>
        public static bool AllAllow(IEnumerable<NftGate> gates, Func<int, byte> cmos)
        {
            return gates == null || gates.All(g => g.Allows(g.ParentValue(cmos)));
        }

        public static bool SameList(IList<NftGate> a, IList<NftGate> b)
        {
            int na = a == null ? 0 : a.Count, nb = b == null ? 0 : b.Count;
            if (na != nb) return false;
            for (int i = 0; i < na; i++) if (!a[i].SameAs(b[i])) return false;
            return true;
        }
    }

    /// <summary>
    /// A tweak field: CMOS bits whose value (0 = Auto, skipped) is written to chipset registers,
    /// directly or through a lookup table.
    /// </summary>
    public sealed class NftField
    {
        public byte CmosIndex { get; set; }
        public byte CmosMask { get; set; }
        public List<NftAction> Actions { get; } = new List<NftAction>();

        /// <summary>Option n (1-based) writes Lut[n-1]; empty = the value itself is written.</summary>
        public List<ushort> Lut { get; } = new List<ushort>();

        /// <summary>
        /// $NFT v2: the value is added to the register's current contents instead of replacing them:
        /// reg = (reg &amp; ~mask) | ((reg + v * multiplier) &amp; mask). A negative (two's complement) multiplier subtracts.
        /// </summary>
        public bool Relative { get; set; }

        /// <summary>
        /// Written by the early boot hook (EarlyHook, right after the BIOS's memory init) instead of the option ROM.
        /// Such fields live in the system image, not in the ROM's table; NftRom only carries them for editing.
        /// </summary>
        public bool Early { get { return early || Actions.Any(a => a.IsRomsip); } set { early = value; } }
        private bool early;   // ROMSIP table writes are always kept with the early settings

        /// <summary>
        /// Conditions on parent settings (all must hold) for the writes to run: a sub-item whose parent disables it keeps
        /// its value in CMOS, but its registers are not written. Derived from the setup's parent/child links (SubItemGates).
        /// </summary>
        public List<NftGate> Gates { get; } = new List<NftGate>();

        internal bool HasUpperParent => Gates.Any(g => g.ParentIndex >= 0x80 ||
            (g.ParentIndex == 0x7F && g.ParentMask > 0xFF));
        internal bool NeedsUpper => CmosIndex >= 0x80 || HasUpperParent;

        internal bool ParentsInRange(int first, int check) => Gates.All(g =>
        {
            int last = g.ParentIndex + (g.ParentMask > 0xFF ? 1 : 0);
            return last < 0x80 || (first >= 0x80 && g.ParentIndex >= first && last < check);
        });

        public NftField Clone()
        {
            var f = new NftField { CmosIndex = CmosIndex, CmosMask = CmosMask, Relative = Relative, Early = Early };
            f.Actions.AddRange(Actions.Select(a => a.Clone()));
            f.Lut.AddRange(Lut);
            f.Gates.AddRange(Gates.Select(g => g.Clone()));
            return f;
        }

        /// <summary>Highest value the CMOS bits can hold.</summary>
        public int MaxValue
        {
            get
            {
                int m = CmosMask;
                if (m == 0) return 0;
                while ((m & 1) == 0) m >>= 1;
                return m;
            }
        }
    }

    /// <summary>
    /// The data-driven nForce2 option ROM: a generic POST routine followed by a "$NFT" table
    /// (format in NF7_OROM_TABLE.ASM). The code before the table is kept byte for byte, since it
    /// addresses the field list at a fixed offset (signature + 6); everything from the signature on is rebuilt.
    ///
    /// Table: "$NFT", db version (1 or 2), db 0;
    ///   fields: db cmos_index, db cmos_mask, db action_count, db lut_count, dw lut_offset (from ROM start, 0 = none),
    ///           (v2: lut_count bit 7 = relative field, count in bits 0-6)
    ///           then action_count x { dd pci_address, dd write_mask, dd multiplier }; db 0FFh ends the list;
    ///   then the LUTs (dw entries).
    /// </summary>
    public sealed class NftRom
    {
        public static readonly byte[] Signature = Encoding.ASCII.GetBytes("$NFT");
        /// <summary>The Library\ROM file with the current ROM code.</summary>
        public const string TemplateName = "NF2_OROM_v2.0_table.bin";
        public const int HeaderSize = 6;
        public const int FieldSize = 6;
        public const int ActionSize = 12;

        /// <summary>ROM bytes before the "$NFT" signature (header, code, banner).</summary>
        public byte[] Code { get; private set; }
        public byte Version { get; private set; }
        public List<NftField> Fields { get; } = new List<NftField>();

        /// <summary>
        /// Upper CMOS bank range (UpperCmos: data UpperFirst..UpperCheck-1, checksum at UpperCheck); -1 = none. Fields at
        /// 80h and up need it: Build then makes the CMOS read go through a routine (after the table) that reads them
        /// through ports 72h/73h, and only when the bank's checksum is right (else the field is Auto).
        /// </summary>
        public int UpperFirst { get; set; } = -1;
        public int UpperCheck { get; set; } = -1;
        internal bool UnguardedParents { get; private set; }

        // The ROM code's CMOS read: mov al,bl / out 70h,al / in al,71h / and al,bh
        private static readonly byte[] ReadPlain = { 0x88, 0xD8, 0xE6, 0x70, 0xE4, 0x71, 0x20, 0xF8 };
        private static readonly byte[] UpperSignature = Encoding.ASCII.GetBytes("$NFU");
        private static readonly byte[] GateSignature = Encoding.ASCII.GetBytes("$NFG");
        private const int GateEntrySize = 8;

        public int TableOffset { get { return Code.Length; } }

        public static int FindSignature(byte[] rom)
        {
            if (rom == null) return -1;
            for (int i = 0; i + Signature.Length <= rom.Length; i++)
            {
                int j = 0;
                while (j < Signature.Length && rom[i + j] == Signature[j]) j++;
                if (j == Signature.Length) return i;
            }
            return -1;
        }

        private static bool Matches(byte[] d, int o, byte[] pat)
        {
            if (o < 0 || o + pat.Length > d.Length) return false;
            for (int i = 0; i < pat.Length; i++) if (d[o + i] != pat[i]) return false;
            return true;
        }

        /// <summary>Whether the ROM is a table-driven nForce2 ROM.</summary>
        public static bool IsTableRom(byte[] rom)
        {
            return rom != null && rom.Length >= 3 && rom[0] == 0x55 && rom[1] == 0xAA && FindSignature(rom) > 0;
        }

        public static NftRom Parse(byte[] rom)
        {
            if (rom == null || rom.Length < 3 || rom[0] != 0x55 || rom[1] != 0xAA) throw new FormatException("Not an option ROM (no 55AAh header).");
            int t = FindSignature(rom);
            if (t < 0) throw new FormatException("No $NFT table found. Select a table-driven nForce2 option ROM.");
            if (t + HeaderSize > rom.Length) throw new FormatException("$NFT table header is cut off.");

            var nft = new NftRom { Code = rom.Take(t).ToArray(), Version = rom[t + 4] };
            // A ROM built with upper CMOS fields or sub-item gates: put the plain read back, keep the range and the gates
            var gateEntries = new Dictionary<int, List<NftGate>>();
            for (int i = 0; i + ReadPlain.Length <= nft.Code.Length; i++)
            {
                if (!(nft.Code[i] == 0x88 && nft.Code[i + 1] == 0xD8 && nft.Code[i + 2] == 0xE8 && nft.Code[i + 5] == 0x90 && nft.Code[i + 6] == 0x20 && nft.Code[i + 7] == 0xF8)) continue;
                int target = (i + 5 + (short)(nft.Code[i + 3] | nft.Code[i + 4] << 8)) & 0xFFFF;
                int upper = target;
                int gsig = target - 8;
                bool gated = gsig >= t && target + 3 <= rom.Length && Matches(rom, gsig, GateSignature);
                int entries = 0, count = 0;
                if (gated)
                {
                    entries = rom[gsig + 4] | rom[gsig + 5] << 8;
                    count = rom[gsig + 6] | rom[gsig + 7] << 8;
                    if (entries < t || entries + GateEntrySize * count > gsig) continue;
                    for (int k = 0; k < count; k++)
                    {
                        int e = entries + GateEntrySize * k;
                        int key = rom[e] | rom[e + 1] << 8;
                        List<NftGate> list;
                        if (!gateEntries.TryGetValue(key, out list)) gateEntries[key] = list = new List<NftGate>();
                        list.Add(new NftGate { ParentIndex = rom[e + 2], Kind = (LinkKind)(rom[e + 3] & 3), ParentMask = (ushort)(rom[e + 4] | rom[e + 5] << 8), Value = (ushort)(rom[e + 6] | rom[e + 7] << 8) });
                    }
                    // the gate routine starts with a call to the read it wraps: the upper routine or its own
                    upper = rom[target] == 0xE8 ? (target + 3 + (short)(rom[target + 1] | rom[target + 2] << 8)) & 0xFFFF : -1;
                }
                int sig = upper - 6;
                bool hasUpper = upper >= 0 && sig >= t && upper < rom.Length && Matches(rom, sig, UpperSignature);
                if (!gated && !hasUpper) continue;
                if (hasUpper)
                {
                    nft.UpperFirst = rom[sig + 4];
                    nft.UpperCheck = rom[sig + 5];
                }
                if (gated && gateEntries.Values.SelectMany(x => x).Any(g => g.ParentIndex >= 0x80))
                    nft.UnguardedParents = !hasUpper ||
                        !Matches(rom, upper, UpperReadRoutine(rom[sig + 4], rom[sig + 5], true)) ||
                        !Matches(rom, target, GateReadRoutine(target, entries, count, upper, true));
                Array.Copy(ReadPlain, 0, nft.Code, i, ReadPlain.Length);
                break;
            }
            if (nft.Version != 1 && nft.Version != 2) throw new FormatException(string.Format("$NFT table version {0} is not supported (expected 1 or 2).", nft.Version));

            int p = t + HeaderSize;
            while (true)
            {
                if (p >= rom.Length) throw new FormatException("$NFT table has no end marker (FFh).");
                if (rom[p] == 0xFF) break;
                if (p + FieldSize > rom.Length) throw new FormatException("$NFT field is cut off at " + p.ToString("X") + "h.");

                var f = new NftField { CmosIndex = rom[p], CmosMask = rom[p + 1] };
                int actions = rom[p + 2];
                int lutCount = rom[p + 3];
                if (nft.Version >= 2)
                {
                    f.Relative = (lutCount & 0x80) != 0;
                    lutCount &= 0x7F;
                }
                int lutOffset = rom[p + 4] | rom[p + 5] << 8;
                p += FieldSize;
                List<NftGate> gates;
                if (gateEntries.TryGetValue(p, out gates)) f.Gates.AddRange(gates);

                for (int a = 0; a < actions; a++)
                {
                    if (p + ActionSize > rom.Length) throw new FormatException("$NFT action is cut off at " + p.ToString("X") + "h.");
                    f.Actions.Add(new NftAction
                    {
                        PciAddress = BitConverter.ToUInt32(rom, p),
                        WriteMask = BitConverter.ToUInt32(rom, p + 4),
                        Multiplier = BitConverter.ToUInt32(rom, p + 8),
                    });
                    p += ActionSize;
                }

                if (lutOffset != 0 && lutCount > 0)
                {
                    if (lutOffset + 2 * lutCount > rom.Length) throw new FormatException("$NFT lookup table points past the end of the ROM.");
                    for (int i = 0; i < lutCount; i++) f.Lut.Add(BitConverter.ToUInt16(rom, lutOffset + 2 * i));
                }

                nft.Fields.Add(f);
                if (nft.Fields.Count > 255) throw new FormatException("$NFT table has too many fields.");
            }
            return nft;
        }

        /// <summary>The field that reads exactly these CMOS bits, or null.</summary>
        public NftField FindField(int cmosIndex, int cmosMask)
        {
            return Fields.FirstOrDefault(f => f.CmosIndex == cmosIndex && f.CmosMask == cmosMask);
        }

        /// <summary>
        /// Sets the register writes of the setting stored in (cmosIndex, cmosMask), replacing the field that
        /// read (oldIndex, oldMask). No writes removes the field. An empty LUT writes the option number itself.
        /// </summary>
        public void SetField(int oldIndex, int oldMask, int cmosIndex, int cmosMask, IList<NftAction> actions, IList<ushort> lut,
            bool relative = false, bool early = false, IEnumerable<SetupItem> otherOwners = null)
        {
            // Copy first: the caller may pass the field's own lists
            var newActions = actions == null ? new List<NftAction>() : actions.Select(a => a.Clone()).ToList();
            var newLut = lut == null ? new List<ushort>() : lut.ToList();

            bool moving = oldIndex >= 0 && (oldIndex != cmosIndex || oldMask != cmosMask);
            var destination = FindField(cmosIndex, cmosMask);
            // A second setup control can share an existing slot without
            // supplying writes of its own. Do not clear the first control's field.
            bool addingOwner = oldIndex < 0 && otherOwners != null && InUse(otherOwners, cmosIndex, cmosMask);
            if (addingOwner && newActions.Count == 0) return;
            if ((moving || addingOwner) && destination != null)
                throw new InvalidOperationException(string.Format(
                    "CMOS {0:X2}h/{1:X2}h already has register writes. Choose a free slot.", cmosIndex, cmosMask));
            var field = moving ? FindField(oldIndex, oldMask) : destination;
            if (moving && otherOwners != null && InUse(otherOwners, oldIndex, oldMask)) field = null;
            if (newActions.Count == 0)
            {
                if (field != null) Fields.Remove(field);
                return;
            }
            if (field == null)
            {
                field = new NftField();
                Fields.Add(field);
            }
            field.CmosIndex = (byte)cmosIndex;
            field.CmosMask = (byte)cmosMask;
            field.Actions.Clear();
            field.Actions.AddRange(newActions);
            field.Lut.Clear();
            field.Lut.AddRange(newLut);
            field.Relative = relative;
            field.Early = early;
        }

        /// <summary>Fields the option ROM itself programs (not the early hook's).</summary>
        public IEnumerable<NftField> RomFields { get { return Fields.Where(f => !f.Early); } }

        /// <summary>Fields the early boot hook writes.</summary>
        public List<NftField> EarlyFields { get { return Fields.Where(f => f.Early).ToList(); } }

        internal NftField FindStageConflict(IList<NftField> early)
        {
            return RomFields.FirstOrDefault(f =>
                early.Any(e => e.CmosIndex == f.CmosIndex && (e.CmosMask & f.CmosMask) != 0));
        }

        /// <summary>This ROM's fields with another ROM's code and table version (to upgrade the code).</summary>
        public NftRom WithCodeOf(NftRom template)
        {
            var r = new NftRom { Code = (byte[])template.Code.Clone(), Version = template.Version, UpperFirst = UpperFirst, UpperCheck = UpperCheck };
            r.Fields.AddRange(Fields.Select(f => f.Clone()));
            return r;
        }

        /// <summary>The ROM shows the text from before the template was made generic ("ABIT NF7 v2 -- OC OPTION ROM").</summary>
        public bool HasOldBanner { get { return Encoding.ASCII.GetString(Code).Contains("ABIT NF7 v2 -- OC OPTION ROM"); } }

        /// <summary>The ROM's code handles relative fields ($NFT v2).</summary>
        public bool SupportsRelative { get { return Version >= 2; } }

        public void RemoveField(int cmosIndex, int cmosMask)
        {
            var f = FindField(cmosIndex, cmosMask);
            if (f != null) Fields.Remove(f);
        }

        private static bool InUse(IEnumerable<SetupItem> items, int index, int mask)
        {
            return items.Any(i => i.CmosBytes().Any(c => c.Key == index && (c.Value & mask) != 0));
        }

        internal void RemoveUnusedField(IEnumerable<SetupItem> remaining, int index, int mask)
        {
            if (!InUse(remaining, index, mask)) RemoveField(index, mask);
        }

        /// <summary>Problems that stop the ROM from being built.</summary>
        public List<string> Validate()
        {
            var errors = new List<string>();
            for (int i = 0; i < Fields.Count; i++)
            {
                var f = Fields[i];
                string n = string.Format("Field {0} (CMOS {1:X2}h/{2:X2}h)", i + 1, f.CmosIndex, f.CmosMask);
                if (f.CmosIndex >= 0x80 && !f.Early && (UpperFirst < 0 || f.CmosIndex < UpperFirst || f.CmosIndex >= UpperCheck))
                    errors.Add(n + (UpperFirst < 0 ? ": the CMOS index must be 00h-7Fh (enable the upper CMOS bank for 80h and up)." : string.Format(": the CMOS index must be 00h-7Fh or {0:X2}h-{1:X2}h.", UpperFirst, UpperCheck - 1)));
                if (!f.Early && !f.ParentsInRange(UpperFirst, UpperCheck))
                    errors.Add(n + ": upper CMOS parent outside the checksum range.");
                if (f.CmosIndex == 0xFF) errors.Add(n + ": FFh is the end marker.");
                if (f.CmosMask == 0) errors.Add(n + ": the CMOS mask is empty.");
                else if (!IsContiguous(f.CmosMask)) errors.Add(n + ": the CMOS mask must be contiguous bits.");
                if (f.Actions.Count == 0) errors.Add(n + ": no register writes.");
                if (f.Actions.Count > 255) errors.Add(n + ": more than 255 register writes.");
                if (f.Lut.Count > (Version >= 2 ? 127 : 255)) errors.Add(string.Format("{0}: the lookup table has more than {1} entries.", n, Version >= 2 ? 127 : 255));
                if (f.Relative && !f.Early && Version < 2) errors.Add(n + ": relative register writes require the $NFT v2 template from Library\\ROM. This ROM uses v1.");
                if (f.Lut.Count > 0 && f.Lut.Count < f.MaxValue)
                    errors.Add(string.Format("{0}: warning only: values {1}-{2} are past the lookup table and are skipped like Auto.", n, f.Lut.Count + 1, f.MaxValue));
                foreach (var g in f.Gates)
                    if (g.ParentMask == 0) errors.Add(n + ": a parent condition has an empty CMOS mask.");
                if (f.Relative && f.Actions.Any(a => a.IsRomsip)) errors.Add(n + ": a ROMSIP table write cannot be relative.");
                foreach (var a in f.Actions)
                {
                    if (a.IsRomsip && a.Register < 4) errors.Add(n + ": ROMSIP bytes 00h-03h are the table's signature.");
                    if (a.OneIsZero && f.Lut.Count > 0) errors.Add(n + ": a ROMSIP write where 1 gives 0 is for typed numbers, not for a list of values.");
                    if (!a.IsRomsip && (a.PciAddress & 0x80000000u) == 0) errors.Add(n + ": a PCI address lacks the enable bit (80000000h).");
                    if ((a.PciAddress & 3) != 0) errors.Add(n + ": a PCI register is not dword aligned.");
                    if (a.WriteMask == 0) errors.Add(n + ": a register write has an empty write mask.");
                }
            }

            // Two fields writing the same register bits: the later one wins, usually a mistake
            var owners = new Dictionary<uint, uint>();
            foreach (var f in Fields)
                foreach (var a in f.Actions)
                {
                    uint prev;
                    owners.TryGetValue(a.TargetAddress, out prev);
                    if ((prev & a.WriteMask) != 0)
                        errors.Add(string.Format("Warning only: register {0} bits {1:X8}h are written by more than one action.", Describe(a), prev & a.WriteMask));
                    owners[a.TargetAddress] = prev | a.WriteMask;
                }
            return errors;
        }

        public static bool IsError(string message)
        {
            return !message.Contains("warning only") && !message.StartsWith("Warning only");
        }

        /// <summary>Builds the ROM: code, table, LUTs, padding to 512-byte blocks, size byte and checksum.</summary>
        public byte[] Build()
        {
            var errors = Validate().Where(IsError).ToList();
            if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));

            var table = new List<byte>();
            table.AddRange(Signature);
            table.Add(Version);
            table.Add(0);

            var romFields = RomFields.ToList();
            var gateKeys = new List<KeyValuePair<int, NftField>>();
            int fieldsSize = romFields.Sum(f => FieldSize + ActionSize * f.Actions.Count) + 1;
            int lutPos = Code.Length + HeaderSize + fieldsSize;
            var luts = new List<byte>();

            foreach (var f in romFields)
            {
                int lutOffset = 0;
                if (f.Lut.Count > 0)
                {
                    lutOffset = lutPos + luts.Count;
                    if (lutOffset > 0xFFFF) throw new InvalidOperationException("The ROM is too large for the 16-bit lookup table offsets.");
                    foreach (ushort v in f.Lut) luts.AddRange(BitConverter.GetBytes(v));
                }
                table.Add(f.CmosIndex);
                table.Add(f.CmosMask);
                table.Add((byte)f.Actions.Count);
                table.Add((byte)(f.Lut.Count | (f.Relative ? 0x80 : 0)));
                table.Add((byte)lutOffset);
                table.Add((byte)(lutOffset >> 8));
                if (f.Gates.Count > 0) gateKeys.Add(new KeyValuePair<int, NftField>(Code.Length + table.Count, f));
                foreach (var a in f.Actions)
                {
                    table.AddRange(BitConverter.GetBytes(a.PciAddress));
                    table.AddRange(BitConverter.GetBytes(a.WriteMask));
                    table.AddRange(BitConverter.GetBytes(a.Multiplier));
                }
            }
            table.Add(0xFF);
            table.AddRange(luts);

            byte[] code = (byte[])Code.Clone();
            bool needUpper = romFields.Any(f => f.NeedsUpper);
            bool guardParents = romFields.Any(f => f.HasUpperParent);
            if (needUpper || gateKeys.Count > 0)
            {
                int site = -1;
                for (int i = 0; i + ReadPlain.Length <= code.Length && site < 0; i++)
                    if (ReadPlain.Select((b, k) => code[i + k] == b).All(x => x)) site = i;
                if (site < 0) throw new InvalidOperationException(needUpper
                    ? "This option ROM's code has no known CMOS read to route upper CMOS fields through; use the current Library template."
                    : "This option ROM's code has no known CMOS read to check sub-item parents at; use the current Library template.");
                int routine = -1;
                if (needUpper)
                {
                    table.AddRange(UpperSignature);
                    table.Add((byte)UpperFirst);
                    table.Add((byte)UpperCheck);
                    routine = Code.Length + table.Count;
                    table.AddRange(UpperReadRoutine(UpperFirst, UpperCheck, guardParents));
                }
                if (gateKeys.Count > 0)
                {
                    // entries (key = offset of the field's first action, where SI points while the field's CMOS is read),
                    // "$NFG" dw entries, dw count, then the routine the read calls
                    int entries = Code.Length + table.Count;
                    int count = 0;
                    foreach (var kv in gateKeys)
                        foreach (var g in kv.Value.Gates)
                        {
                            table.Add((byte)kv.Key); table.Add((byte)(kv.Key >> 8));
                            table.Add(g.ParentIndex); table.Add((byte)g.Kind);
                            table.Add((byte)g.ParentMask); table.Add((byte)(g.ParentMask >> 8));
                            table.Add((byte)g.Value); table.Add((byte)(g.Value >> 8));
                            count++;
                        }
                    table.AddRange(GateSignature);
                    table.Add((byte)entries); table.Add((byte)(entries >> 8));
                    table.Add((byte)count); table.Add((byte)(count >> 8));
                    int gate = Code.Length + table.Count;
                    table.AddRange(GateReadRoutine(gate, entries, count, routine, guardParents));
                    routine = gate;
                }
                code[site + 2] = 0xE8;
                int rel = routine - (site + 5);
                code[site + 3] = (byte)rel;
                code[site + 4] = (byte)(rel >> 8);
                code[site + 5] = 0x90;
            }

            int used = Code.Length + table.Count + 1; // + checksum byte
            int size = (used + 511) / 512 * 512;
            if (size > 0x10000 - 512) throw new InvalidOperationException("The ROM would be larger than 63.5 KB.");

            var rom = new byte[size];
            Array.Copy(code, rom, code.Length);
            table.CopyTo(rom, Code.Length);
            rom[2] = (byte)(size / 512);

            int sum = 0;
            for (int i = 0; i < size - 1; i++) sum += rom[i];
            rom[size - 1] = (byte)(-sum & 0xFF);
            return rom;
        }

        // AL = index: below 80h as before (70h/71h); else 72h/73h when the upper checksum is right, else 0 (Auto).
        // Keeps every register but AL.
        private static byte[] UpperReadRoutine(int first, int check, bool guardParents)
        {
            var b = new List<byte> { 0x3C, 0x80, 0x73, 0x05, 0xE6, 0x70, 0xE4, 0x71, 0xC3 };      // cmp al,80h / jae up / out 70h / in 71h / ret
            b.AddRange(new byte[] { 0x52, 0x56, 0x50, 0x31, 0xF6, 0xB2, (byte)first });         // up: push dx,si,ax / xor si,si / mov dl,First
            int loop = b.Count;
            b.AddRange(new byte[] { 0x88, 0xD0, 0xE6, 0x72, 0xE4, 0x73, 0xB4, 0x00, 0x01, 0xC6, 0xFE, 0xC2, 0x80, 0xFA, (byte)check });
            b.Add(0x72); b.Add((byte)(loop - (b.Count + 1)));
            b.AddRange(new byte[] { 0xB0, (byte)check, 0xE6, 0x72, 0xE4, 0x73, 0x88, 0xC4, 0xB0, (byte)(check + 1), 0xE6, 0x72, 0xE4, 0x73 });
            b.AddRange(new byte[] { 0x39, 0xF0, 0x58, 0x5E, 0x5A, 0x75, 0x05, 0xE6, 0x72, 0xE4, 0x73, 0xC3, 0x30, 0xC0, 0xC3 }); // cmp ax,si / pop / jne bad / out 72h / in 73h / ret / bad: xor al,al / ret
            // Success keeps CF clear from the equal checksum comparison.
            // On failure report carry as well as Auto, so even an "equals 0"
            // dependency cannot enable a write using an invalid bank.
            if (guardParents) b.Insert(b.Count - 1, 0xF9); // stc
            return b.ToArray();
        }

        // Called at the field's CMOS read (AL = index, SI = the field's first action): AL = the CMOS byte, through the
        // upper routine when there is one; then AL = 0 (like Auto: no writes) unless every gate keyed to SI holds.
        // Keeps every register but AL. Assembled from Tests/NftGate.asm (nasm, bits 16).
        private static readonly byte[] GateRoutineBytes =
        {
            0xE8,0x6D,0x00,0x53,0x51,0x52,0x57,0x56,0x50,0x89,0xF7,0xBE,0x00,0x00,0xB9,0x00,0x00,0xE3,0x56,0x39,0x3C,0x75,0x47,0x8A,
            0x44,0x02,0x88,0xC3,0xFE,0xC0,0xE8,0x4F,0x00,0x88,0xC6,0x88,0xD8,0xE8,0x48,0x00,0x88,0xC2,0x8B,0x44,0x04,0x21,0xC2,0xA8,
            0x01,0x75,0x06,0xD1,0xE8,0xD1,0xEA,0xEB,0xF6,0x3B,0x54,0x06,0x9F,0x8A,0x44,0x03,0x84,0xC0,0x75,0x05,0x9E,0x75,0x1D,0xEB,
            0x15,0x3C,0x01,0x75,0x05,0x9E,0x74,0x14,0xEB,0x0C,0x3C,0x02,0x75,0x05,0x9E,0x72,0x0B,0xEB,0x03,0x9E,0x77,0x06,0x83,0xC6,
            0x08,0x49,0xEB,0xAD,0x58,0x30,0xC0,0xEB,0x01,0x58,0x5E,0x5F,0x5A,0x59,0x5B,0xC3,0x3C,0x80,0x73,0x05,0xE6,0x70,0xE4,0x71,
            0xC3,0xE6,0x72,0xE4,0x73,0xC3
        };

        // Parent low-byte read in Tests/NftGate.asm. An upper parent must
        // pass the checksum before either byte can affect the comparison.
        private static byte[] ParentRead(int at, int upperRoutine)
        {
            int start = GateRoutineBytes.Length;
            int rel = upperRoutine - (at + start + 7);
            return new byte[] {
                0x3C, 0x80, 0x72, (byte)(112 - start - 4), // cmp al,80h / jb rd
                0xE8, (byte)rel, (byte)(rel >> 8),         // call upper
                0x73, 3, 0x58, 0xEB, (byte)(100 - start - 12), // jnc ok / drop return / jmp gfail
                0xC3                                        // ok: ret
            };
        }

        private static byte[] GateReadRoutine(int at, int entries, int count, int upperRoutine, bool guardParents)
        {
            var b = (byte[])GateRoutineBytes.Clone();
            if (upperRoutine >= 0)
            {
                int rel = upperRoutine - (at + 3);
                b[1] = (byte)rel;
                b[2] = (byte)(rel >> 8);
            }
            b[12] = (byte)entries; b[13] = (byte)(entries >> 8);
            b[15] = (byte)count; b[16] = (byte)(count >> 8);
            if (guardParents)
            {
                b[38] = (byte)(b.Length - 40); // redirect call at 37 to ParentRead
                return b.Concat(ParentRead(at, upperRoutine)).ToArray();
            }
            return b;
        }

        /// <summary>Bytes the table takes (with its header, end marker and LUTs).</summary>
        public int TableSize
        {
            get
            {
                int gates = RomFields.Sum(f => f.Gates.Count);
                return HeaderSize + RomFields.Sum(f => FieldSize + ActionSize * f.Actions.Count + 2 * f.Lut.Count) + 1
                    + (RomFields.Any(f => f.NeedsUpper) ? UpperSignature.Length + 2 + UpperReadRoutine(0x90, 0xEE, false).Length : 0)
                    + (RomFields.Any(f => f.HasUpperParent) ? 1 + ParentRead(0, 0).Length : 0)
                    + (gates > 0 ? GateEntrySize * gates + GateSignature.Length + 4 + GateRoutineBytes.Length : 0);
            }
        }

        public static bool IsContiguous(uint mask)
        {
            if (mask == 0) return false;
            while ((mask & 1) == 0) mask >>= 1;
            return (mask & (mask + 1)) == 0;
        }

        public static string Describe(NftAction a)
        {
            if (a.IsRomsip) return string.Format("ROMSIP {0:X2}h{1}", a.Register,
                a.EveryRow ? (a.OneIsZero ? " (every multiplier, 1 = 0)" : " (every multiplier)") : a.OneIsZero ? " (1 = 0)" : "");
            return string.Format("{0:X2}:{1:X2}.{2} {3:X2}h", a.Bus, a.Device, a.Function, a.Register);
        }

        /// <summary>
        /// What one action writes for a field value v (after the LUT), as the register bits it sets.
        /// </summary>
        public static uint WrittenBits(NftAction a, uint v)
        {
            return unchecked(v * a.Multiplier) & a.WriteMask;
        }
    }
}
