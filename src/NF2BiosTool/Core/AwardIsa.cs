using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    public sealed partial class AwardBios
    {
        public List<AwardModule> IsaModules => Modules.Where(m=>m.Kind==ModuleKind.IsaRom).OrderBy(m=>m.TypeId).ToList();

        // POST walks a table of dword addresses indexed by (module ID + 1).
        // Require an actual near call to the routine, not just unused loader code.
        internal static int DetectIsaSlots(byte[] sys)
        {
            if (sys==null) return 1;
            byte[] pattern = {0x1e,6,0x55,0xbb,0,0,0x8e,0xc3,0xbf,0x94,2,0x57,0x66,0x26,0x8b,0x9d,0,0x60,
                0x66,0x0b,0xdb,0x74,0x14,0x66,0x81,0xfb,0xff,0xff,0,0,0x74,0x0b,0xe8,0,0,0x72,6,
                0xb8,0,0x40,0xe8,0,0,0x5f,0x83,0xc7,4,0x81,0xff,0xa0,2,0x72,0xd6,0x5d,7,0x1f,0xc3};
            for (int p=0; p+pattern.Length<=Math.Min(sys.Length,65536); p++)
            {
                if (sys[p]!=pattern[0]) continue;
                int j=1;
                for (;j<pattern.Length;j++)
                    if (j!=33 && j!=34 && j!=41 && j!=42 && j!=49 && sys[p+j]!=pattern[j]) break;
                if (j!=pattern.Length || (sys[p+49]!=0xa0 && sys[p+49]!=0x9c)) continue;
                for (int i=Math.Max(0,p-32770);i<p-2;i++)
                    if (sys[i]==0xe8 && i+3+BitConverter.ToInt16(sys,i+1)==p)
                        return (sys[p+49]-0x94)/4;
            }
            return 1;
        }

        public int IsaSlotCount => DetectIsaSlots(SystemModule?.GetData());
        public IEnumerable<ushort> IsaSlots => Enumerable.Range(ModuleTypes.IsaRom,IsaSlotCount).Select(n=>(ushort)n);
        public ushort FreeIsaSlot => IsaSlots.FirstOrDefault(id=>!Modules.Any(m=>m.TypeId==id));
        public AwardModule ExtensionRom => WriteSources.SingleOrDefault(TweakSet.IsExtensionRom);

        private bool HasExtensionLauncher()
        {
            var lang=Modules.FirstOrDefault(m=>m.TypeId==0x4029);
            return lang!=null && TweaksMenu.Detect(SystemModule.GetData(),lang.GetData()).ExtensionOffset>=0;
        }

        /// <summary>Set while the Setup extension is lifted for a regular page edit: legacy ROM lookups skip the
        /// extension's own ROM, so regular settings get a table ROM of their own in another ISA slot.</summary>
        public bool SkipExtensionRom { get; set; }
        // Snapshot before lifting the launcher. Pending edits may use different bits.
        internal List<NftField> LiftedEarly;

        private void CheckIsaOwnership(AwardModule module)
        {
            if (module.TypeId == TweaksMenu.PageModuleId && (SkipExtensionRom || HasExtensionLauncher()))
                throw new InvalidOperationException("This page module belongs to the Setup extension. Edit or remove it in the Setup editor.");
            if (module.Kind==ModuleKind.IsaRom && TweakSet.IsExtensionRom(module) && (SkipExtensionRom || HasExtensionLauncher()))
                throw new InvalidOperationException("This ROM belongs to the Setup extension. Edit or remove its page in the Setup editor first.");
        }

        public AwardModule InstallIsa(ushort slot,byte[] data,string name,bool replace=false)
        {
            if (!IsaSlots.Contains(slot)) throw new InvalidOperationException("ISA slot is outside the detected POST loader.");
            var old=IsaModules.SingleOrDefault(m=>m.TypeId==slot);
            if (old!=null && !replace) throw new InvalidOperationException("ISA slot is occupied. Choose another slot or explicitly replace it.");
            OptionRom.Parse(data).RequireComplete();
            if (string.Equals(name,"NF2SETUP.BIN",StringComparison.OrdinalIgnoreCase) &&
                IsaModules.Any(m=>m!=old && TweakSet.IsExtensionRom(m)))
                throw new InvalidOperationException("An extension ROM is already installed. Edit it from its Setup page.");
            if (old==null) return AddModule(name,slot,data);
            ReplaceModule(old,data,name);
            return old;
        }

        public void MoveIsa(AwardModule module,int direction)
        {
            var list=IsaModules;
            int index=list.IndexOf(module);
            if (index<0 || (direction!=1 && direction!=-1) || index+direction<0 || index+direction>=list.Count ||
                list.Any(m=>!IsaSlots.Contains(m.TypeId)) || list.Select(m=>m.TypeId).Distinct().Count()!=list.Count)
                throw new InvalidOperationException("Cannot change this ISA execution order.");
            var other=list[index+direction];
            ushort old=module.TypeId;
            module.ChangeIsaSlot(other.TypeId);
            other.ChangeIsaSlot(old);
        }

        // Known tables supply exact masks. For other ROMs sample offline PCI writes.
        // A path that depends on hardware or different CMOS values may be missed.
        public List<string> IsaWarnings()
        {
            var messages=new List<string>();
            var modules=IsaModules.Concat(lateCarriers.Where(m => NftRom.Parse(m.GetData()).RomFields.Any(f => f.Actions.Count != 0))).ToList();
            if (modules.Count==0) return messages;
            if (modules.Any(m=>!IsaSlots.Contains(m.TypeId))) messages.Add("POST support for one or more ISA slots could not be verified.");
            var early=EarlyHookInfo;
            bool hooked=early.State==EarlyHook.HookState.Applied;
            bool cr=CommandRateHookInfo.State==CommandRateHook.HookState.Applied;
            if (modules.Count==1 && !hooked && !cr) return messages;
            var writes=new List<KeyValuePair<string,Dictionary<uint,uint>>>();
            var reads=new Dictionary<string,Dictionary<int,int>>();
            void ReadFields(string name,Dictionary<int,int> fields)
            {
                foreach (var other in reads)
                {
                    var shared=fields.Where(f=>other.Value.TryGetValue(f.Key,out int mask) && (mask & f.Value)!=0)
                        .Select(f=>$"{f.Key:X2}h").ToList();
                    if (shared.Count>0) messages.Add(name+" and "+other.Key+" may share CMOS bits in "+string.Join(", ",shared)+".");
                }
                reads[name]=fields;
            }
            Dictionary<int,int> Bits(IEnumerable<NftField> fields) => fields.GroupBy(f=>(int)f.CmosIndex)
                .ToDictionary(g=>g.Key,g=>g.Aggregate(0,(mask,f)=>mask|f.CmosMask));
            void Record(string name,Dictionary<uint,uint> masks)
            {
                foreach (var prev in writes)
                {
                    var conflicts=new List<string>();
                    foreach (var pair in masks)
                    {
                        if (!prev.Value.TryGetValue(pair.Key,out uint first) || (first & pair.Value)==0) continue;
                        var a=new NftAction { PciAddress=pair.Key };
                        conflicts.Add($"{a.Bus:X2}:{a.Device:X2}.{a.Function} {a.Register:X2}h mask {first & pair.Value:X8}h");
                    }
                    if (conflicts.Count>0) messages.Add(name+" may override "+prev.Key+" at "+string.Join(", ",conflicts)+".");
                }
                writes.Add(new KeyValuePair<string,Dictionary<uint,uint>>(name,masks));
            }
            Dictionary<uint,uint> Table(IEnumerable<NftField> fields) => fields.SelectMany(f=>f.Actions)
                .GroupBy(a=>a.PciAddress).ToDictionary(g=>g.Key,g=>g.Aggregate(0u,(v,a)=>v|a.WriteMask));
            if (hooked)
            {
                Record("early writes",Table(early.Fields));
                ReadFields("early writes",Bits(early.Fields));
            }
            if (cr)
            {
                Record("Command Rate",new Dictionary<uint,uint>{{NftAction.MakeAddress(0,0,1,0x84),1u<<29}});
                ReadFields("Command Rate",new Dictionary<int,int>{{CommandRateHookInfo.CmosIndex,CommandRateHookInfo.CmosBit}});
            }
            foreach (var m in modules)
            {
                string name=IsLateCarrier(m) ? "Late writes " + m.Name : $"{m.TypeId:X4}h {m.Name}";
                try
                {
                    byte[] data=m.GetData();
                    if (NftRom.IsTableRom(data))
                    {
                        var fields=NftRom.Parse(data).RomFields;
                        Record(name,Table(fields));
                        ReadFields(name,Bits(fields));
                        continue;
                    }
                    var masks=new Dictionary<uint,uint>();
                    var sampled=new Dictionary<int,int>();
                    bool complete=true;
                    foreach (byte value in new byte[]{0,1,3,7,15,31,0x55,0xaa,0xff})
                    {
                        var emu=new OptionRomEmulator(new EmuOptions { LogPortIo=false, MaxInstructions=30000,
                            Cmos=Enumerable.Repeat(value,256).ToArray() });
                        emu.Run(data);
                        foreach (var index in emu.CmosReads) sampled[index]=255;
                        complete &= emu.Status==EmuStatus.Returned;
                        foreach (var a in emu.PciWrites.Where(a=>a.Device!=null))
                        {
                            uint key=NftAction.MakeAddress(a.Device.Bus,a.Device.Dev,a.Device.Fn,a.Reg);
                            masks.TryGetValue(key,out uint bits);
                            masks[key]=bits | (a.Before ^ a.After);
                        }
                    }
                    messages.Add(name+(complete ? " was sampled in the emulator." : " could not be fully emulated.")+
                        " CMOS reads are compared by byte. Other register writes may go undetected.");
                    Record(name,masks);
                    ReadFields(name,sampled);
                }
                catch (Exception ex) { messages.Add(name+" could not be checked. "+ex.Message); }
            }
            return messages;
        }
    }
}
