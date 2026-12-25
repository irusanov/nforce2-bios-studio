#if AWARD_PAGE_LAB
using System;
using System.IO;
using System.Linq;
using NF2BiosTool.Core;

// Command line front end of Core/ExtensionBuilder for the Python lab (Tests/AwardPageLab.py). The app itself no longer
// uses it: it builds and checks extensions in-process (Core/ExtensionBuilder.cs, Core/ExtensionLab.cs).
//   AwardPageLab.exe --palette bios.bin                         -> "offset role colours"
//   AwardPageLab.exe bios.bin page host                         -> launcher, callback, data, host, 4 module blobs
//   AwardPageLab.exe bios.bin set.nf2tweaks host --boot template  (stdin: saved CMOS) -> image, replaced, hashes, report
// NF2_ISA_TARGET selects the ISA slot for the option ROM.
static class AwardPageLab
{
    static void Run(string[] args)
    {
        if (args.Length==2 && args[0]=="--palette")
        {
            var p=ExtensionBuilder.Palette(File.ReadAllBytes(args[1]));
            Console.WriteLine("{0} {1} {2}",p.Item1,p.Item2,BitConverter.ToString(p.Item3).Replace("-",""));
            return;
        }
        if (args.Length==5 && args[0]=="--validate")
        {
            // The app's in-process lab (Core/ExtensionLab): bios set host result.bin, as AwardPageLab.py --build writes it.
            ushort slot;
            ushort.TryParse(Environment.GetEnvironmentVariable("NF2_ISA_TARGET"),out slot);
            string library=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","Library","ROM","NF2_OROM_v2.0_table.bin");
            if (!File.Exists(library)) library=Environment.GetEnvironmentVariable("NF2_TABLE_ROM");
            var r=ExtensionLab.Validate(File.ReadAllBytes(args[1]),TweakSet.FromXml(File.ReadAllText(args[2])),
                args[3]=="auto" ? -1 : int.Parse(args[3]),File.ReadAllBytes(library),slot);
            File.WriteAllText(args[4]+".txt",r.Report);
            File.WriteAllBytes(args[4],new[]{(byte)(r.Replaced ? 1 : 0)}.Concat(r.Image).ToArray());
            Console.WriteLine("PASS host="+r.Host);
            return;
        }
        var set = args[1].EndsWith(TweakSet.Extension,StringComparison.OrdinalIgnoreCase)
            ? TweakSet.FromXml(File.ReadAllText(args[1])) : null;
        var text = set == null ? File.ReadAllLines(args[1]) : null;
        int host = args[2] == "auto" ? -1 : int.Parse(args[2]);
        var image = File.ReadAllBytes(args[0]);
        if (args.Length==5 && args[3]=="--boot" && set!=null)
        {
            var cmos = new BinaryReader(Console.OpenStandardInput()).ReadBytes(256);
            if (cmos.Length!=256) throw new InvalidDataException("Missing saved CMOS.");
            ushort target;
            ushort.TryParse(Environment.GetEnvironmentVariable("NF2_ISA_TARGET"),out target);
            var boot = ExtensionBuilder.Boot(image,set,host,cmos,File.ReadAllBytes(args[4]),target);
            using (var output = new BinaryWriter(Console.OpenStandardOutput()))
            {
                output.Write(boot.Image);
                output.Write(boot.Replaced);
                output.Write(boot.Hashes);
                output.Write(System.Text.Encoding.UTF8.GetBytes(boot.Report));
            }
            return;
        }
        var built = ExtensionBuilder.Build(image,set,text,host);
        foreach (var message in built.Messages) Console.Error.WriteLine(message);
        using (var w = new BinaryWriter(Console.OpenStandardOutput()))
        {
            w.Write(built.Launcher); w.Write(built.Callback); w.Write(built.Data); w.Write(built.Host);
            foreach (var b in new[]{built.System,built.Ext,built.Language,built.PageModule}) { w.Write(b.Length); w.Write(b); }
        }
    }

    static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}
#endif
