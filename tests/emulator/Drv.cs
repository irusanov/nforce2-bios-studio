using System; using System.IO; using System.Text; using NF2BiosTool.Core;
class NullBus : IX86Bus {
  public uint PortIn(ushort p,int s){return 0;} public void PortOut(ushort p,int s,uint v){}
  public bool HandleInterrupt(X86Cpu c, byte v){return false;}
}
class D {
  static byte[] H(string s){ var b=new byte[s.Length/2]; for(int i=0;i<b.Length;i++) b[i]=Convert.ToByte(s.Substring(i*2,2),16); return b; }
  static string X(byte[] b,int o,int n){ var sb=new StringBuilder(); for(int i=0;i<n;i++) sb.Append(b[o+i].ToString("x2")); return sb.ToString(); }
  static void Main(string[] a){
    string line;
    while((line=Console.ReadLine())!=null){
      var f=line.Split(' ');
      var c=new X86Cpu(); c.Bus=new NullBus();
      byte[] code=H(f[0]);
      for(int i=0;i<8;i++) c.R[i]=Convert.ToUInt32(f[1+i],16);
      c.Flags=Convert.ToUInt32(f[9],16)|2;
      c.S[3]=0x1000; c.S[0]=0x1000; c.S[2]=0x2000; c.S[1]=0x3000; c.S[4]=0x1000; c.S[5]=0x1000;
      byte[] ds=H(f[10]); byte[] ss=H(f[11]);
      c.Load(0x1000,0,ds); c.Load(0x2000,0,ss); c.Load(0x3000,0,code);
      c.Ip=0; string err="";
      try { int n=0; while((c.Ip&0xFFFF)<code.Length && n++<2000) c.Step(); }
      catch(EmuFault e){ err="FAULT "+e.Message.Replace(' ','_'); }
      var sb=new StringBuilder();
      for(int i=0;i<8;i++) sb.Append(c.R[i].ToString("x8")+" ");
      sb.Append((c.Flags&0xFFFF).ToString("x4")+" ");
      sb.Append(X(c.Mem,0x10000,ds.Length)+" "+X(c.Mem,0x20000,ss.Length)+" "+err);
      Console.WriteLine(sb.ToString().TrimEnd());
    }
  }
}
