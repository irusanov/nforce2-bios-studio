#if AWARD_CHECKSUM_TEST
// Compile as a console program with Core/*.cs and /define:AWARD_CHECKSUM_TEST.
// With Mono mcs omit LiveValues, SetupScreen*, SetupTabs, Tweak* and VoltageExtensions.
using System;
using System.Linq;
using System.Text;
using NF2BiosTool.Core;

static class AwardChecksum
{
    const int Global = 0x6FFFE;
    static byte Sum(byte[] b, int start, int end)
    {
        return (byte)(b.Skip(start).Take(end - start).Sum(x => (int)x) & 255);
    }

    static void Check(bool ok, string error)
    {
        if (!ok) throw new Exception(error);
    }

    static byte[] TestRom()
    {
        var data = new byte[512];
        data[0] = 0x55;
        data[1] = 0xAA;
        data[2] = 1;
        data[0x18] = 0x20;
        Encoding.ASCII.GetBytes("PCIR").CopyTo(data, 0x20);
        data[0x2A] = 0x18;
        data[0x30] = 1;
        data[0x35] = 0x80;
        return OptionRom.FixChecksum(data);
    }

    static void Test(int start, bool checksum, bool following)
    {
        var rom = Enumerable.Repeat((byte)255, 0x80000).ToArray();
        var sys = AwardModule.Create("SYS.BIN", ModuleTypes.SystemBios, 0, new byte[4096]);
        int p = start;
        foreach (byte value in sys.BuildHeader().Concat(sys.CompressedData)) rom[p++] = value;
        rom[p++] = 0;
        if (checksum) { rom[p] = Sum(rom, start, p); p++; }
        var other = AwardModule.Create("PCI.BIN", ModuleTypes.FirstPciRom, 0, TestRom());
        if (following)
        {
            foreach (byte value in other.BuildHeader().Concat(other.CompressedData)) rom[p++] = value;
            rom[p++] = 0;
        }
        Encoding.ASCII.GetBytes("= Award Decompression Bios =").CopyTo(rom, 0x6C000);
        rom[Global] = rom[Global+1] = Sum(rom, start, Global);
        var bios = AwardBios.Load(rom);
        Check(bios.Build(null).SequenceEqual(rom), "unchanged image");
        Check(bios.FreeSpace == 0x6C000 - p, "original free space");
        if (start == 0x10000 && following) TestAwardEdits(rom);

        var data = new byte[8192];
        new Random(start == 0x10000 ? 42 : 17).NextBytes(data);
        bios.ReplaceModule(bios.SystemModule, data, "ROM-SYSTEM.IMG");
        var output = bios.Build(null);
        int end = start + 2 + output[start] + BitConverter.ToInt32(output, start + 7);
        Check(output[end++] == 0, "terminator");
        if (checksum)
        {
            Check(output[end] == Sum(output, start, end), "local checksum");
            Console.WriteLine("sum8 {0:X2} at {1:X}", output[end], end);
            end++;
        }
        if (following) Check(AwardModule.IsHeaderAt(output, end), "next header");
        else Check(output[end] == 255, "padding");
        Check(output[Global] == Sum(output, start, Global) && output[Global+1] == output[Global], "global sum");
        var loaded = AwardBios.Load(output);
        Check(loaded.SystemModule.GetData().SequenceEqual(data), "system data");
        Check(loaded.ModuleAreaEnd == 0x6C000 - bios.FreeSpace, "rebuilt free space");
        if (!following)
        {
            loaded.AddModule("PCI.BIN", ModuleTypes.FirstPciRom, TestRom());
            Check(AwardModule.IsHeaderAt(loaded.Build(null), end), "append");
        }
    }

    static void Reject(Action action, string error)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception(error);
    }

    static void TestAwardEdits(byte[] source)
    {
        var rom = (byte[])source.Clone();
        const int start = Global + 2, size = Bpl.AwardAreaSize;
        Array.Clear(rom, start, size);
        Encoding.ASCII.GetBytes("NVDAMC/09/08/2003/v3.19").CopyTo(rom, start);
        rom[start + 0x3FFF] = 1;
        rom[start + size - 2] = 0xAA;
        rom[start + size - 1] = 0x55;
        var signature = new byte[] { 0x65, 0xD0, 0x16, 0x2B };
        signature.CopyTo(rom, start + size);
        var bios = AwardBios.Load(rom);
        Reject(() => bios.ReplaceModule(bios.SystemModule, new byte[0], "empty.bin"), "empty system accepted");
        Check(!bios.IsModified && bios.Build(null).SequenceEqual(rom), "empty replacement changed image");

        var full = bios.GetBpl();
        string message;
        Check(bios.CheckBpl(full, out message), "unchanged BPL rejected");
        foreach (byte pad in new byte[] { 0, 0xFF })
        {
            foreach (bool marker in new[] { false, true })
            {
                var cut = (byte[])full.Clone();
                for (int i = 0x1600; i < size - (marker ? 2 : 0); i++) cut[i] = pad;
                Check(!bios.CheckBpl(cut, out message) && bios.CanOfferBpl(cut, out message), "missing BPL warning");
                Reject(() => bios.ReplaceBpl(cut), "padded BPL accepted silently");
                Check(!bios.IsModified && bios.Build(null).SequenceEqual(rom), "rejected BPL changed image");
                var confirmed = AwardBios.Load(rom);
                confirmed.ReplaceBpl(cut, true);
                var saved = AwardBios.Load(confirmed.Build(null)).GetBpl();
                Check(saved.Take(size - 2).SequenceEqual(cut.Take(size - 2)) &&
                    saved.Skip(size - 2).SequenceEqual(full.Skip(size - 2)), "confirmed BPL payload or marker changed");
            }
        }

        bios.AddModule("LAST.BIN", ModuleTypes.LastPciRom, TestRom());
        for (ushort id = ModuleTypes.FirstPciRom + 1; id < ModuleTypes.LastPciRom; id++)
            Check(((AwardModule)bios.AddPciRom(TestRom(), "PCI.BIN", null)).TypeId == id, "PCI gap skipped");
        Reject(() => bios.NextPciTypeId(), "full PCI range accepted");
        bios.RemoveModule(bios.Modules.First(m => m.TypeId == ModuleTypes.FirstPciRom));
        Check(AwardBios.Load(bios.Build(null)).NextPciTypeId() == ModuleTypes.FirstPciRom, "freed PCI ID skipped");

        var sys = new byte[1024];
        signature.CopyTo(sys, 0);
        signature.CopyTo(sys, 256);
        bios.ReplaceModule(bios.SystemModule, sys, null);
        var tables = bios.GetRomsipTables();
        var moved = new byte[1024];
        Array.Copy(sys, 0, moved, 512, 512);
        Check(Romsip.MatchesSystemModule(tables, moved), "relocation would discard edits");
        moved[600]++;
        Check(!Romsip.MatchesSystemModule(tables, moved), "changed table not detected");
        moved[600]--;
        moved[768] = 0;
        Check(!Romsip.MatchesSystemModule(tables, moved), "reduced table count not detected");
        Check(!Romsip.MatchesSystemModule(tables, new byte[1024]), "missing tables not detected");
        Console.WriteLine("Passed Award module, BPL, PCI ID and ROMSIP replacement checks");
    }

    static void Main()
    {
        Test(0x10000, true, true);
        Test(0x20F88, true, true);
        Test(0x10000, true, false);
        Test(0x20000, false, true);
        Console.WriteLine("PASS");
    }
}
#endif
