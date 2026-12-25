using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    // Offsets are zero-based within the eight-byte FID entry.
    public sealed class FidTiming
    {
        public int Table { get; internal set; }
        public int Fid { get; internal set; }
        public int Offset => 128+8*Fid;
        public string Multiplier => Romsip.Multiplier(Offset);
        public string Group { get; internal set; }
        public string Format { get; internal set; }
        public string Entry { get; internal set; }
        public string Timing { get; internal set; }
        public int Occurrences { get; internal set; }
        public string Note { get; internal set; }
        public bool Highlight => Note.Length!=0;
        public int Input { get; internal set; }
        public int Output { get; internal set; }
        public int WriteData { get; internal set; }
        public int ReadToWrite { get; internal set; }
        public int WriteToRead { get; internal set; }
        public string Estimate => $"IN {Input}   OUT {Output}   WRDATA {WriteData}   RD→WR {ReadToWrite}   WR→RD {WriteToRead}";
        // Only the five delay fields. Excludes arbitration counts, reserved bits and disconnect controls.
        public const uint DelayMask=0x75bf;
        public uint ExpectedBits => (uint)(Input | Output<<4 | (ReadToWrite-1)<<7 | (WriteToRead-1)<<10 | WriteData<<12);
        public string CompareRegister(uint value)
        {
            var fields=new List<string>();
            if ((value&15)!=Input) fields.Add("IN");
            if (((value>>4)&3)!=Output) fields.Add("OUT");
            if (((value>>7)&3)+1!=ReadToWrite) fields.Add("RD→WR");
            if (((value>>10)&1)+1!=WriteToRead) fields.Add("WR→RD");
            if (((value>>12)&7)!=WriteData) fields.Add("WRDATA");
            return fields.Count==0 ? "All five delay fields match." : "Different fields • "+string.Join(", ",fields);
        }
        public string Source { get; internal set; }
        public string Difference { get; internal set; }
    }

    public static class RomsipAnalysis
    {
        // Encode only the five candidate timing fields. Both bytes have two
        // undocumented high bits which must survive every edit.
        public static void SetDelays(byte[] table,int fid,int input,int output,int writeData,int readToWrite,int writeToRead)
        {
            if (table==null || table.Length!=Romsip.TableSize || !Romsip.IsTableAt(table,0))
                throw new ArgumentException("Expected a complete ROMSIP table.",nameof(table));
            if (fid<0 || fid>15) throw new ArgumentOutOfRangeException(nameof(fid));
            if (input<0 || input>15) throw new ArgumentOutOfRangeException(nameof(input));
            if (output<0 || output>3) throw new ArgumentOutOfRangeException(nameof(output));
            if (writeData<0 || writeData>7) throw new ArgumentOutOfRangeException(nameof(writeData));
            if (readToWrite<1 || readToWrite>4) throw new ArgumentOutOfRangeException(nameof(readToWrite));
            if (writeToRead<1 || writeToRead>2) throw new ArgumentOutOfRangeException(nameof(writeToRead));
            int p=128+8*fid;
            table[p+6]=(byte)((table[p+6]&0xc0) | (output<<4) | input);
            table[p+7]=(byte)((table[p+7]&0xc0) | (writeData<<3) | ((writeToRead-1)<<2) | (readToWrite-1));
        }

        // Count timing triplets within each source independently. CPU halves can
        // match even when FSB and other fields in the first half differ.
        public static List<FidTiming> Analyze(byte[][] tables,string source="Edits",byte[][] baseline=null)
        {
            if (tables==null || tables.Any(t=>t==null || t.Length!=Romsip.TableSize))
                throw new ArgumentException("Expected 256-byte ROMSIP tables.");
            var rows=new List<FidTiming>();
            var groups=new Dictionary<string,string>();
            for (int i=0;i<tables.Length;i++)
            {
                var t=tables[i];
                string key=Convert.ToBase64String(t,128,128);
                if (!groups.TryGetValue(key,out string group))
                    groups.Add(key,group="G"+(groups.Count+1));
                for (int fid=0;fid<16;fid++)
                {
                    int p=128+fid*8;
                    string format=BitConverter.ToString(t,p+3,2).Replace('-',' ');
                    int flags=t[p+1]&0x28;
                    bool high=(t[p+2]&128)!=0;
                    var notes=new List<string>();
                    if (format=="00 00")
                    {
                        if (high) notes.Add("Unusual byte 2");
                    }
                    else if (format=="3A 02" || format=="CA 02")
                    {
                        if (!high || flags!=(format=="3A 02" ? 0x20 : 0x28)) notes.Add("Check flags");
                    }
                    else notes.Add("Other format");
                    var reference=baseline!=null && i<baseline.Length ? baseline[i] : null;
                    string diff="—";
                    if (reference!=null && reference.Length==256)
                        diff=string.Join(" ",Enumerable.Range(0,8).Where(j=>t[p+j]!=reference[p+j]));
                    // Candidate packing based on the HWBOT and Hardwareluxx timing comparisons.
                    rows.Add(new FidTiming {
                        Source=source,Table=i+1,Fid=fid,Group=group,Format=format,
                        Entry=BitConverter.ToString(t,p,8).Replace('-',' '),
                        Timing=BitConverter.ToString(t,p+5,3).Replace('-',' '),
                        Input=t[p+6]&15, Output=(t[p+6]>>4)&3, WriteData=(t[p+7]>>3)&7,
                        ReadToWrite=(t[p+7]&3)+1,WriteToRead=((t[p+7]>>2)&1)+1,
                        Note=string.Join(", ",notes),Difference=diff
                    });
                }
            }
            foreach (var group in rows.GroupBy(r=>r.Timing))
            {
                int count=group.Count();
                foreach (var row in group)
                {
                    row.Occurrences=count;
                    if (count==1) row.Note+=(row.Note.Length==0 ? "" : ", ")+"Seen once";
                }
            }
            return rows;
        }
    }
}
