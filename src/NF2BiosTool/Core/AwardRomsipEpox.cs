using System;
using System.Collections.Generic;
using System.Linq;

namespace NF2BiosTool.Core
{
    /// <summary>
    /// The ROMSIP hook of EPoX boards (RomsipEpox.cs) around loading and saving: an opened image gets its two modules without the
    /// hook, and packing puts it back in. On every other board there are no such records and nothing here changes anything.
    /// </summary>
    public sealed partial class AwardBios
    {
        // stored module with the hook -> the same module without it, as it was made when the image was opened
        private readonly Dictionary<AwardModule, AwardModule> withoutRomsipHook = new Dictionary<AwardModule, AwardModule>();
        private bool romsipPacked;
        private object[] romsipSizeKey;
        private int romsipSize;

        private AwardModule ExtensionModule { get { return Modules.FirstOrDefault(m => m.TypeId == 0x407F); } }

        private bool IsOriginal(AwardModule module, AwardModule original)
        {
            AwardModule bare;
            return ReferenceEquals(module, original) || (withoutRomsipHook.TryGetValue(original, out bare) && ReferenceEquals(module, bare));
        }

        private bool HasRomsipRecords(out int start, out int length)
        {
            RomsipProfiles.EpoxRecordRange(image, out start, out length);
            return length > 0;
        }

        private void TakeOutRomsipEpox()
        {
            int start, length;
            AwardModule system = SystemModule, extension = ExtensionModule;
            if (!HasRomsipRecords(out start, out length) || system == null || extension == null) return;
            byte[] sys = system.GetData(), ext = extension.GetData();
            if (!RomsipProfiles.TakeEpoxHook(ref sys, ref ext, image))
            {
                string reason;
                var site = RomsipProfiles.FindEpox(sys, out reason);
                if (site == null || site.Hooked || RomsipProfiles.Detect(sys, image).State != RomsipProfiles.HookState.Applied) return;
                Warnings.Add("The image holds ROMSIP profiles, but its system BIOS lacks the code for them. Save adds it, or remove the profiles.");
                hookModified = true;
                return;
            }
            foreach (var part in new[] { Tuple.Create(system, sys), Tuple.Create(extension, ext) })
            {
                var bare = part.Item1.WithoutHook(part.Item2);
                Modules[Modules.IndexOf(part.Item1)] = bare;
                withoutRomsipHook[part.Item1] = bare;
            }
        }

        /// <summary>The image with the hook in its modules, as it would be saved; this one when it needs none.</summary>
        internal AwardBios WithRomsipEpox()
        {
            try { return PrepareRomsipEpox(null, false); }
            catch (InvalidOperationException) { return this; }
        }

        private AwardBios PrepareRomsipEpox(List<string> log, bool check = true)
        {
            int start, length;
            if (romsipPacked || !HasRomsipRecords(out start, out length) || SystemModule == null || ExtensionModule == null) return this;
            byte[] sys = SystemModule.GetData(), ext = ExtensionModule.GetData();
            var info = RomsipProfiles.Detect(sys, image);
            if (info.Epox == null || info.State != RomsipProfiles.HookState.Applied || info.Epox.Hooked) return this;
            byte[] hookedSys = sys, hookedExt = ext;
            int size, settings;
            RomsipProfiles.AddEpoxHook(ref hookedSys, ref hookedExt, image, out size, out settings);
            var copy = (AwardBios)MemberwiseClone();
            copy.romsipPacked = true;
            copy.Modules = Modules.ToList();
            // an unchanged module stays as it is stored, byte for byte
            bool stored = Pack(copy.Modules, SystemModule, hookedSys) & Pack(copy.Modules, ExtensionModule, hookedExt);
            copy.SystemModule.CheckHookOwner = copy.CheckCommandRateOwner;
            if (stored || !check) return copy;
            string error = RomsipProfiles.Verify(sys, ext, image, null);
            if (error != null) throw new InvalidOperationException("ROMSIP profiles emulator check failed: " + error);
            log?.Add(string.Format("ROMSIP profiles: {0} bytes of code in awardext.rom, {1} table setting(s); emulator check passed", size, settings));
            return copy;
        }

        private bool Pack(List<AwardModule> modules, AwardModule module, byte[] data)
        {
            var original = originalModules.FirstOrDefault(m => m.TypeId == module.TypeId && m.Name == module.Name);
            bool same = original != null && original.GetData().SequenceEqual(data);
            modules[modules.IndexOf(module)] = same ? original : module.WithData(data, false);
            return same;
        }

        /// <summary>What the hook adds to the packed modules.</summary>
        private int RomsipEpoxSize()
        {
            int start, length;
            if (romsipPacked || !HasRomsipRecords(out start, out length) || SystemModule == null || ExtensionModule == null) return 0;
            var key = new object[] { SystemModule.CompressedData, ExtensionModule.CompressedData, Crc16.Compute(image) };
            if (romsipSizeKey == null || !ReferenceEquals(romsipSizeKey[0], key[0]) || !ReferenceEquals(romsipSizeKey[1], key[1]) || !romsipSizeKey[2].Equals(key[2]))
            {
                var packed = WithRomsipEpox();
                romsipSize = packed == this ? 0 : packed.SystemModule.StoredLength + packed.ExtensionModule.StoredLength - SystemModule.StoredLength - ExtensionModule.StoredLength;
                romsipSizeKey = key;
            }
            return romsipSize;
        }

        // ------------------------------------------------------------------ records behind the BPL (256 KB images)

        // Where the records overlap the BPL area: offsets in that area. Empty on 512 KB images, whose room is behind the area.
        private bool RecordsInBpl(out int from, out int to)
        {
            int start, length;
            from = to = 0;
            if (BplStart < 0 || !RecordRange(out start, out length)) return false;
            from = Math.Max(start - BplStart, 0);
            to = Math.Min(start + length - BplStart, BplLength);
            return from < to;
        }

        // those of EPoX, or of the other boards (Info.Small)
        private bool RecordRange(out int start, out int length)
        {
            if (HasRomsipRecords(out start, out length)) return true;
            RomsipProfiles.SmallRecordRange(image, out start, out length);
            return length > 0;
        }

        private bool LeavesRomsipRecords(byte[] bpl)
        {
            int from, to;
            return !RecordsInBpl(out from, out to) || Enumerable.Range(from, to - from).All(i => i >= bpl.Length || bpl[i] == 0 || bpl[i] == 0xFF);
        }

        private void KeepRomsipRecords(byte[] region)
        {
            int from, to;
            if (RecordsInBpl(out from, out to)) Buffer.BlockCopy(image, BplStart + from, region, from, to - from);
        }

        private void ClearRomsipRecords(byte[] region)
        {
            int from, to, start, length;
            if (!RecordsInBpl(out from, out to)) return;
            byte fill = HasRomsipRecords(out start, out length) ? RomsipProfiles.EpoxFill(image, start) : RomsipProfiles.SmallFill(image);
            for (int i = from; i < to; i++) region[i] = fill;
        }
    }
}
