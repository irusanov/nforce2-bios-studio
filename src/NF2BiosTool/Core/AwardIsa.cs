using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    public sealed partial class AwardBios
    {
        public List<AwardModule> IsaModules => Modules.Where(m=>m.Kind==ModuleKind.IsaRom).OrderBy(m=>m.TypeId).ToList();

        // Slots the POST can run: those of a loader that is called, or that saving can put back to work (IsaLoader).
        internal static int DetectIsaSlots(byte[] sys)
        {
            var loader=IsaLoader.Detect(sys);
            return loader.Called || loader.CanEnable ? loader.Slots : 1;
        }

        internal IsaLoader.Info IsaLoaderInfo => IsaLoader.Detect(SystemModule?.GetData());

        /// <summary>
        /// The copy that is packed when the BIOS's unused ISA ROM loader has to be turned on for a ROM in the image, or off again
        /// without one. Returns this when nothing changes.
        /// </summary>
        private AwardBios PrepareIsaLoader(List<string> log)
        {
            if (SystemModule==null) return this;
            byte[] sys=SystemModule.GetData();
            var info=IsaLoader.Detect(sys);
            int roms=IsaModules.Count;
            if (roms>0 && !info.Called && !info.CanEnable)
                log?.Add("Warning: could not confirm that this BIOS runs ISA option ROMs. What "+string.Join(", ",IsaModules.Select(m=>m.Name.TrimEnd('\0')))+" does may not happen at boot.");
            var change=IsaLoader.Change(info,roms);
            if (change==null) return this;
            var lines=change(sys);
            log?.AddRange(lines);
            var copy=(AwardBios)MemberwiseClone();
            copy.Modules=Modules.ToList();
            Pack(copy.Modules,SystemModule,sys);
            return copy;
        }

        /// <summary>Warns on opening about ISA ROMs in the image that never run. Saving changes the loader for them.</summary>
        private void CheckIsaLoader()
        {
            if (SystemModule==null || IsaModules.Count==0) return;
            try
            {
                // Table ROMs of older versions become a late hook on saving and leave their slot
                var packed=PrepareLate(null);
                var info=packed.IsaLoaderInfo;
                var roms=packed.IsaModules;
                if (roms.Count==0 || IsaLoader.Change(info,roms.Count)==null) return;
                string Names(IEnumerable<AwardModule> list) => string.Join(", ",list.Select(m=>m.Name.TrimEnd('\0')));
                Warnings.Add(info.CanEnable ? "This BIOS never starts ISA option ROMs by itself: "+Names(roms)+" will not run at boot. Save will repair it."
                    : "This BIOS starts only the first ISA option ROM: "+Names(roms.Skip(1))+" will not run at boot. Save will repair it.");
                NeedsRepair=true;
            }
            catch (Exception) { }          // a damaged or clashing module, reported elsewhere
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
