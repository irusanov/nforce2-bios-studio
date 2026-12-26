using System.IO;
using System.Windows.Media;
using NF2BiosTool.Core;

namespace NF2BiosTool
{
    public sealed class ModuleRow
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public string TypeName { get; set; }
        public string TypeIdText { get; set; }
        public int Packed { get; set; }
        public int Size { get; set; }
        public string Info { get; set; }
        public string State { get; set; }
        public BiosModule Module { get; set; }
    }

    public sealed class RomsipItem
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public byte[][] Tables { get; set; }
        public string Display { get { return string.Format("{0}  ({1} tables)", Name, Tables.Length); } }

        public static RomsipItem TryLoad(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0 || fi.Length > 0x10000 || fi.Length % Romsip.TableSize != 0) return null;

            byte[] data = File.ReadAllBytes(path);
            var tables = Romsip.Split(data);
            if (Romsip.Validate(tables).Count > 0) return null;

            return new RomsipItem { Name = fi.Name, Path = path, Tables = tables };
        }
    }

    public sealed class RomsipRow
    {
        public string CpuGroup { get; set; }
        public int Index { get; set; }
        public string Offset { get; set; }
        public string Current { get; set; }
        public string Selected { get; set; }
        public string Changed { get; set; }
        public string Role { get; set; }
    }

    public sealed class BplItem
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public byte[] Data { get; set; }
        public string Version { get; set; }
        public string SizeText { get { return string.Format("{0:N0}", Data.Length); } }

        public static BplItem TryLoad(string path)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < 0x400 || fi.Length > 0x10000) return null;

            byte[] data = File.ReadAllBytes(path);
            string version = Bpl.FindVersion(data);
            if (version == null) return null;

            return new BplItem { Name = fi.Name, Path = path, Data = data, Version = version };
        }
    }

    public sealed class PendingRom
    {
        public string Name { get; set; }
        public byte[] Data { get; set; }
        public OptionRom Info { get; set; }
    }

    public sealed class CmosBitCell
    {
        public string Text { get; set; }
        /// <summary>Chip fill, outline and letter colour: design-system bit tokens (live, follow the theme).</summary>
        public Brush Brush { get; set; }
        public Brush Border { get; set; }
        public Brush Fore { get; set; }
        public string Tip { get; set; }

        public static CmosBitCell From(int index, int bit, CmosBitInfo info)
        {
            var cell = new CmosBitCell();
            string head = string.Format("CMOS {0:X2}h bit {1}: ", index, bit);
            switch (info.State)
            {
                case CmosBitState.Setup:
                case CmosBitState.Shared:
                    bool extension = info.Items.Count == 1 && info.Items[0].IsExtension;
                    cell.Text = info.State == CmosBitState.Shared ? "M" : extension ? "E" : "S";
                    cell.Paint(info.State == CmosBitState.Shared ? "BitShared" : extension ? "BitExt" : "BitNative");
                    var names = new System.Collections.Generic.List<string>();
                    foreach (var it in info.Items) names.Add(it.IsExtension
                        ? it.Name + " (extension " + it.ExtensionPath + ")"
                        : it.Ami != null ? string.Format("{0} ({1})", it.Name, it.Ami.PageText)
                        : string.Format("{0} (page {1}, F000:{2:X4})", it.Name, it.Page, it.Offset));
                    if (info.BoardReserved) names.Add(info.ReservedReason);
                    cell.Tip = head + string.Join(System.Environment.NewLine, names);
                    break;
                case CmosBitState.Reserved:
                    cell.Text = "R";
                    cell.Paint("BitReserved");
                    cell.Tip = head + info.ReservedReason;
                    break;
                default:
                    cell.Text = "";
                    cell.Paint("BitFree");
                    cell.Tip = head + "free (no setup item)";
                    break;
            }
            return cell;
        }

        private void Paint(string token)
        {
            Brush = Theme.Brush(token + "Bg");
            Border = Theme.Brush(token + "Border");
            Fore = token == "BitFree" ? Border : Theme.Brush(token + "Text");
        }
    }

    public sealed class CmosRow
    {
        public int Index { get; set; }
        public string IndexText { get { return Index.ToString("X2") + "h"; } }

        /// <summary>Bits 7..0 (element 0 is bit 7).</summary>
        public CmosBitCell[] Bits { get; set; }
        public string UsedText { get; set; }
        public string FreeText { get; set; }
        public bool HasFree { get; set; }
        public string Description { get; set; }
    }

    public sealed class SetupItemRow
    {
        public SetupItem Item { get; set; }
        public string OffsetText { get { return Item.IsExtension ? "EXT" : Item.Offset.ToString("X4"); } }
        public string Name { get { return Item.Name; } }
        public string CmosText { get { return Item.CmosText; } }
        public string RangeText { get { return Item.Ami != null && Item.Max == 0 ? "" : string.Format("{0}-{1}", Item.Min, Item.Max); } }
        public string PageText { get { return Item.Ami != null ? Item.Ami.PageText : Item.IsExtension ? Item.ExtensionPath : Item.SubPage != 0 ? string.Format("{0} > {1}", Item.Page, Item.SubPage) : Item.Page.ToString(); } }
        public string FirstOption { get { return Item.FirstOption; } }

        /// <summary>Whether the Tweaks ROM table has a field for this item (Tweaks menu tab).</summary>
        public string RomText { get; set; }
    }
}

namespace NF2BiosTool
{
    using System;
    using System.Globalization;
    using System.Linq;

    internal static class HexText
    {
        public static uint Parse(string text, uint max, string what)
        {
            string s = (text ?? "").Trim();
            if (s.EndsWith("h", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 1);
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = s.Replace("_", "").Replace(" ", "");
            uint v;
            if (s.Length == 0 || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                throw new FormatException(what + ": enter a hex number");
            if (v > max) throw new FormatException(string.Format("{0}: at most {1:X}h", what, max));
            return v;
        }
    }

    /// <summary>An option of a Setup Tweaks setting, edited in the grid.</summary>
    public sealed class TweakOptionRow
    {
        public string Label { get; set; }

        /// <summary>Register value for this option (hex), empty = the option number.</summary>
        public string Value { get; set; }
    }

    /// <summary>A register write of a Setup Tweaks setting, edited in the grid (hex texts).</summary>
    public sealed class TweakWriteRow
    {
        // What the write changes: a PCI register, or the ROMSIP table the BIOS programs before it resets (RomsipOverrides)
        public const string Pci = "PCI";
        public const string RomsipOnce = "ROMSIP";
        public const string RomsipRows = "ROMSIP, all FIDs";
        private const string OneIsZero = " (1 = 0)";    // NftAction.OneIsZero
        public static readonly string[] Targets = { Pci, RomsipOnce, RomsipRows, RomsipOnce + OneIsZero, RomsipRows + OneIsZero };

        public TweakWriteRow()
        {
            Target = Pci;
            Bus = "00";
            Device = "00";
            Function = "0";
            Register = "00";
            WriteMask = "000000FF";
            Multiplier = "00000001";
        }

        public string Target { get; set; }
        public string Bus { get; set; }
        public string Device { get; set; }
        public string Function { get; set; }
        public string Register { get; set; }
        public string WriteMask { get; set; }
        public string Multiplier { get; set; }

        public static TweakWriteRow From(NftAction a)
        {
            if (a.IsRomsip)
                return new TweakWriteRow
                {
                    Target = (a.EveryRow ? RomsipRows : RomsipOnce) + (a.OneIsZero ? OneIsZero : ""),
                    Bus = "", Device = "", Function = "",
                    Register = a.Register.ToString("X2"),
                    WriteMask = a.WriteMask.ToString("X8"),
                    Multiplier = a.Multiplier.ToString("X8"),
                };
            return new TweakWriteRow
            {
                Bus = a.Bus.ToString("X2"),
                Device = a.Device.ToString("X2"),
                Function = a.Function.ToString(),
                Register = a.Register.ToString("X2"),
                WriteMask = a.WriteMask.ToString("X8"),
                Multiplier = a.Multiplier.ToString("X8"),
            };
        }

        public NftAction ToAction(int number)
        {
            string w = "Register write " + number + ", ";
            int reg = (int)HexText.Parse(Register, 0xFF, w + "register");
            if ((reg & 3) != 0) throw new FormatException(w + "register: dword aligned (00, 04 ... FC); pick the byte with the write mask");
            uint mask = HexText.Parse(WriteMask, uint.MaxValue, w + "write mask");
            if (mask == 0) throw new FormatException(w + "write mask is empty");
            bool zero = (Target ?? "").EndsWith(OneIsZero), romsip = Target != Pci && Array.IndexOf(Targets, Target) >= 0;
            if (romsip && reg < 4) throw new FormatException(w + "register: ROMSIP bytes 00-03 are the table's signature");
            return new NftAction
            {
                PciAddress = romsip ? NftAction.MakeRomsipAddress(reg, Target.StartsWith(RomsipRows), zero) : NftAction.MakeAddress((int)HexText.Parse(Bus, 0xFF, w + "bus"), (int)HexText.Parse(Device, 0x1F, w + "device"),
                                                   (int)HexText.Parse(Function, 7, w + "function"), reg),
                WriteMask = mask,
                Multiplier = HexText.Parse(Multiplier, uint.MaxValue, w + "multiplier"),
            };
        }
    }
}
