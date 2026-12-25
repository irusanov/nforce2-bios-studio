using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NF2BiosTool.Core
{
    public sealed partial class AwardBios
    {
        public IEnumerable<ushort> AvailableModuleTypes()
        {
            var ids = new List<ushort>();
            // Offer deleted slots first, including board-specific types.
            ids.AddRange(originalModules.Select(m => m.TypeId));
            ids.AddRange(new ushort[] { 0x4000, 0x4002, 0x4003, 0x4008, 0x4009, 0x400A,
                0x400E, 0x4011, 0x4029, 0x402A, 0x407F, 0x4080 });
            ids.AddRange(Enumerable.Range(0x4012, 8).Select(i => (ushort)i));
            ids.AddRange(Enumerable.Range(0x4020, 6).Select(i => (ushort)i));
            ids.AddRange(IsaSlots);
            if (Modules.Count(m => m.Kind == ModuleKind.PciRom) <= ModuleTypes.LastPciRom - ModuleTypes.FirstPciRom)
                ids.Add(NextPciTypeId());
            return ids.Distinct().Where(id => id != ModuleTypes.SystemBios && id != TweaksMenu.PageModuleId &&
                !Modules.Any(m => m.TypeId == id) && (ModuleTypes.KindOf(id) != ModuleKind.IsaRom || IsaSlots.Contains(id)));
        }

        public static byte[] ImportPayload(ushort type, byte[] file)
        {
            if (file == null || file.Length == 0) throw new InvalidDataException("The selected module is empty.");
            if (!AwardBitmap.IsLogo(type)) return file;
            if (file.Length >= 2 && file[0] == 'B' && file[1] == 'M') return AwardBitmap.FromBmp(file);
            if (AwardBitmap.HasMagic(file) && AwardBitmap.Describe(file) == null)
                throw new InvalidDataException("Invalid or unsupported AWBM dimensions, data or palette.");
            return file;
        }

        public void ReplaceModuleFile(AwardModule module, byte[] payload, string name)
        {
            // Preserve header padding on a round trip, including embedded NULs.
            bool same = string.Equals(name, module.ExtractionName(), StringComparison.Ordinal);
            ReplaceModule(module, payload, same ? null : name);
        }

        public AwardModule AddModuleFile(string name, ushort id, byte[] file)
        {
            if (!CanSave || !AvailableModuleTypes().Contains(id))
                throw new InvalidOperationException("This module slot is occupied, reserved or unavailable.");
            byte[] data = ImportPayload(id, file);
            var prior = originalModules.FirstOrDefault(m => m.TypeId == id);
            var module = ModuleTypes.KindOf(id) == ModuleKind.IsaRom
                ? InstallIsa(id, data, name) : AddModule(name, id, data);
            try
            {
                if (prior != null)
                {
                    module.LoadOffset = prior.LoadOffset;
                    if (string.Equals(name, prior.ExtractionName(), StringComparison.OrdinalIgnoreCase) ||
                        (AwardBitmap.IsLogo(id) && string.Equals(Path.GetFileNameWithoutExtension(name),
                            Path.GetFileNameWithoutExtension(prior.ExtractionName()), StringComparison.OrdinalIgnoreCase)))
                        module.Name = prior.Name;
                    // Reuse the original position even if several modules were deleted.
                    Modules.Remove(module);
                    int index = Modules.FindIndex(m => m.ImageOffset < 0 || m.ImageOffset > prior.ImageOffset);
                    Modules.Insert(index < 0 ? Modules.Count : index, module);
                }
                if (FreeSpace < 0) throw new InvalidOperationException($"Module exceeds available space by {-FreeSpace} bytes.");
                return module;
            }
            catch
            {
                Modules.Remove(module);
                throw;
            }
        }
    }
}
