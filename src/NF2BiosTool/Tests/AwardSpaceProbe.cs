#if AWARD_SPACE_PROBE
using System;
using System.IO;
using System.Linq;
using System.Text;
using NF2BiosTool.Core;

// Offline only. No firmware files are written. Compile with Core/*.cs.
static class AwardSpaceProbe
{
    static int Count(byte[] data, params byte[] pattern)
    {
        int n = 0;
        for (int i = 0; i <= data.Length - pattern.Length; i++)
            if (data[i] == pattern[0] && !pattern.Where((v,j) => data[i+j] != v).Any()) n++;
        return n;
    }

    static void Probe(string path, bool rebuild)
    {
        var image = AwardBios.Load(File.ReadAllBytes(path));
        var sys = image.SystemModule.GetData();
        var ext = image.Modules.First(m => m.TypeId == 0x407F).GetData();
        var lang = image.Modules.First(m => m.TypeId == 0x4029).GetData();
        LayoutFormat.Current = LayoutFormat.FromAwardext(ext);
        var setup = AwardSetup.Parse(sys, lang);
        if (setup.RangeTableOffset < 0 || !setup.Items.Any()) throw new InvalidDataException("No setup ranges");
        var st = TweaksMenu.Detect(sys, lang);
        string mode = st.Relocated ? "prepared" : st.ExtraRange ? "extra" : st.NoRoom ? "limited" :
            st.Unsupported == null ? "ordinary" : "other";
        int empty = setup.Ranges.Count(r => r.Key == r.Value);
        int loader = Count(ext, 0xBF,0xD8,0x82,0xBE,0,0x20);
        int text = Count(ext, 0xBF,0xA8,0x80,0xBE,0,0x20);
        int segment = Count(ext,0x36,0xFF,0x36,4,15) + Count(sys,0x36,0xFF,0x36,4,15);
        var enter = Encoding.ASCII.GetBytes("$SpeCR");
        int lists = Count(sys.Skip(65536).Take(65536).ToArray(), enter);
        int dispatch = Count(ext, enter);
        Console.WriteLine("{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}|{8}|{9}", Path.GetFileName(path), mode, empty, image.FreeSpace, loader, text, segment, setup.Items.Count, lists, dispatch);
        if (!rebuild) return;
        const int F = 65536;
        for (int i = 0; i < F;)
        {
            int start = i;
            byte v = sys[F+i++];
            while (i < F && sys[F+i] == v) i++;
            if (i-start >= 25 && (v == 0 || v == 255))
                Console.WriteLine("  [{0:X4},{1:X4}) {2:X2} x {3}", start,i,v,i-start);
        }
        if (image.Modules.Any(m => m.TypeId == 0x40B5)) throw new InvalidDataException("SETUP0 already present");
        var payload = new byte[16 + 64 * 25];
        Encoding.ASCII.GetBytes("_ITEM.BIN").CopyTo(payload,0);
        for (int i = 0; i < 64; i++)
            Array.Copy(sys,F+setup.Items[i % setup.Items.Count].Offset,payload,16+25*i,25);
        int free = image.FreeSpace;
        image.AddModule("_ITEM.BIN",0x40B5,payload);
        var reopened = AwardBios.Load(image.Build(null));
        if (!reopened.Modules.Single(m => m.TypeId == 0x40B5).GetData().SequenceEqual(payload) ||
            !reopened.SystemModule.GetData().SequenceEqual(sys) ||
            !reopened.Modules.Single(m => m.TypeId == 0x407F).GetData().SequenceEqual(ext) ||
            !reopened.Modules.Single(m => m.TypeId == 0x4029).GetData().SequenceEqual(lang))
            throw new InvalidDataException("Round trip mismatch");
        Console.WriteLine("  64 copied records round-tripped, module space cost {0}", free-reopened.FreeSpace);
    }

    static int Main(string[] args)
    {
        int errors = 0;
        foreach (var arg in args)
        {
            bool folder = Directory.Exists(arg);
            foreach (var path in folder ? Directory.GetFiles(arg,"*.rom") : new[]{arg})
                try { Probe(path,!folder); }
                catch (Exception e) { Console.Error.WriteLine("{0} | {1}",path,e.Message); errors++; }
        }
        return errors == 0 ? 0 : 1;
    }
}
#endif
