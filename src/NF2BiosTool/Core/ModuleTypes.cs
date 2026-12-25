using System.Collections.Generic;

namespace NF2BiosTool.Core
{
    public enum ModuleKind
    {
        SystemBios,
        PciRom,
        IsaRom,
        Other,
    }

    /// <summary>
    /// Award module type ids (header bytes 11h-12h). The names are the cbrom switches that
    /// produce them; the ids were taken from the Abit NF7 D27 based images.
    /// </summary>
    public static class ModuleTypes
    {
        public const ushort SystemBios = 0x5000;
        public const ushort IsaRom = 0x40A4;
        public const ushort FirstPciRom = 0x4086;
        public const ushort LastPciRom = 0x409F;

        private static readonly Dictionary<ushort, string> Names = new Dictionary<ushort, string>
        {
            { 0x5000, "System BIOS" },
            { 0x4000, "Full-screen logo (/logo)" },
            { 0x402A, "GROUP1 (/group1)" },
            { 0x4008, "Font 0 (/fnt0)" },
            { 0x4009, "Font 1 (/fnt1)" },
            { 0x400A, "Font 2 (/fnt2)" },
            { 0x4011, "Logo 1 (/logo1)" },
            { 0x4080, "VGA BIOS (/vga)" },
            { 0x4002, "EPA logo (/epa)" },
            { 0x4003, "ACPI table (/acpi)" },
            { 0x400E, "YGROUP (/ygroup)" },
            { 0x4012, "OEM0 (/oem0)" },
            { 0x4029, "GROUP0 / language (/group0)" },
            { 0x407F, "XGROUP (/xgroup)" },
            { 0x40A4, "ISA option ROM (/isa)" },
            { 0x40B6, "Setup extension page (NF2PAGE)" },
        };

        public static ModuleKind KindOf(ushort typeId)
        {
            if (typeId == SystemBios) return ModuleKind.SystemBios;
            if (typeId >= IsaRom && typeId <= IsaRom+2) return ModuleKind.IsaRom;
            if (typeId >= FirstPciRom && typeId <= LastPciRom) return ModuleKind.PciRom;
            return ModuleKind.Other;
        }

        public static string Describe(ushort typeId)
        {
            string name;
            if (Names.TryGetValue(typeId, out name)) return name;
            if (typeId >= 0x4013 && typeId <= 0x4019) return "OEM" + (typeId - 0x4012) + " (/oem" + (typeId - 0x4012) + ")";
            if (typeId >= 0x4020 && typeId <= 0x4025) return "Logo " + (typeId - 0x401E) + " (/logo" + (typeId - 0x401E) + ")";
            if (KindOf(typeId)==ModuleKind.IsaRom) return "ISA option ROM (/isa)";
            if (typeId >= FirstPciRom && typeId <= LastPciRom) return "PCI option ROM (/pci)";
            return "Unknown";
        }
    }
}
