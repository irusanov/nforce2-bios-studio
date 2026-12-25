# Pass the compiled Studio executable and original Award BIOS paths. No files are modified.
param([Parameter(Mandatory)][string]$Studio, [Parameter(Mandatory)][string[]]$Images)
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Studio).Path)
$used = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$null = $used.Add('ROMSIP.bin')
foreach ($name in 'AwardBmp.bmp','awardbmp.BMP','ROMSIP.bin','123_OEM.bin') {
    $path = [NF2BiosTool.Core.BiosModule]::BatchExportPath($name,$used.Count,$used)
    if ([IO.Path]::GetFileName($path) -cne $name) { throw "Filename changed: $path" }
    if (($name -cin 'AwardBmp.bmp','123_OEM.bin') -ne ($path -ceq $name)) { throw "Collision handling: $path" }
}
function Assert-EqualBytes([byte[]]$a,[byte[]]$b,$what) {
    if (![Linq.Enumerable]::SequenceEqual($a,$b)) { throw "$what mismatch" }
}
function Rebuild($bios) {
    $out = $bios.Build([Collections.Generic.List[string]]::new())
    return [NF2BiosTool.Core.AwardBios]::Load($out)
}
foreach ($image in $Images) {
    $source = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $image).Path)
    $original = [NF2BiosTool.Core.AwardBios]::Load($source)
    $count = 0
    foreach ($m in $original.Modules) {
        if (![NF2BiosTool.Core.AwardBitmap]::IsLogo($m.TypeId)) { continue }
        $raw = $m.GetData()
        if (![NF2BiosTool.Core.AwardBitmap]::HasMagic($raw)) { continue }
        $bmp = [NF2BiosTool.Core.AwardBitmap]::ToBmp($raw)
        if ([BitConverter]::ToUInt16($bmp,0) -ne 0x4d42) { throw 'No BM signature' }
        $bits = $bmp[28]
        $palette = $raw.Length - 3 * (1 -shl $bits)
        for ($c=0; $c -lt (1 -shl $bits); $c++) {
            $blue = if ($bits -eq 4) { 0 } else { 2 }
            if ($bmp[54 + $c*4] -ne 4 * $raw[$palette + $c*3 + $blue]) { throw 'CBROM palette order' }
        }
        Assert-EqualBytes $raw ([NF2BiosTool.Core.AwardBitmap]::FromBmp($bmp)) 'Logo round trip'
        $bios = [NF2BiosTool.Core.AwardBios]::Load($source)
        $slot = $m.TypeId
        $target = $bios.Modules | Where-Object TypeId -eq $slot
        $index = $bios.Modules.IndexOf($target)
        $bios.RemoveModule($target)
        $removed = Rebuild $bios
        if ($slot -notin $removed.AvailableModuleTypes() -or $slot -in $removed.Modules.TypeId) { throw 'Missing released slot' }
        $fresh = $removed.AddModuleFile('NEW.BMP',$slot,$bmp)
        $rebuilt = Rebuild $removed
        $appended = $rebuilt.Modules | Where-Object TypeId -eq $slot
        Assert-EqualBytes $raw $appended.GetData() 'New module after reopen'
        try { $null = $removed.AddModuleFile('DUP.BMP',$slot,$bmp); throw 'Duplicate slot accepted' }
        catch [InvalidOperationException] {}
        $added = $bios.AddModuleFile($m.ExtractionName(),$slot,$bmp)
        if ($slot -in $bios.AvailableModuleTypes() -or $bios.Modules.IndexOf($added) -ne $index) { throw 'Incorrect slot/order' }
        $saved = Rebuild $bios
        if ($saved.Modules.Count -ne $original.Modules.Count) { throw 'Module count changed' }
        for ($i=0; $i -lt $saved.Modules.Count; $i++) {
            $a = $original.Modules[$i]
            $b = $saved.Modules[$i]
            if ($a.TypeId -ne $b.TypeId -or $a.LoadOffset -ne $b.LoadOffset -or $a.Name -cne $b.Name) { throw 'Header mismatch' }
            Assert-EqualBytes $a.GetData() $b.GetData() $a.Name
        }
        $bmp[54] = $bmp[54] -bxor 4
        $edited = [NF2BiosTool.Core.AwardBios]::ImportPayload($slot,$bmp)
        $saved.ReplaceModuleFile($saved.Modules[$index],$edited,$m.ExtractionName())
        $replaced = Rebuild $saved
        if ($replaced.Modules[$index].Name -cne $m.Name) { throw 'Replacement changed the filename' }
        Assert-EqualBytes $edited $replaced.Modules[$index].GetData() 'Replacement'
        $count++
    }
    if (!$count) { throw "No AWBM fixtures in $image" }
    $pci = $original.Modules | Where-Object Kind -eq 'PciRom' | Select-Object -First 1
    if ($pci) {
        $index = $original.Modules.IndexOf($pci)
        $payload = $pci.GetData()
        $original.ReplaceModuleFile($pci,$payload,'NewVersion.bin')
        $updated = (Rebuild $original).Modules[$index]
        if ($updated.Name -cne 'NewVersion.bin' -or $updated.TypeId -ne $pci.TypeId) { throw 'Replacement name or PCI slot mismatch' }
        Assert-EqualBytes $payload $updated.GetData() 'Renamed PCI module'
    }
    if (0x4019 -in $original.AvailableModuleTypes()) {
        $payload = [byte[]](1,2,3,4,5,6,7,8)
        $null = $original.AddModuleFile('NEW.BIN',0x4019,$payload)
        $addedImage = Rebuild $original
        $oem = $addedImage.Modules | Where-Object TypeId -eq 0x4019
        Assert-EqualBytes $payload $oem.GetData() 'New OEM slot'
    }
    Write-Output "PASS $image ($count logos)"
}
foreach ($bits in 4,8) {
    $bad = [byte[]]$bmp.Clone()
    $bad[28] = $bits
    [Array]::Copy([BitConverter]::GetBytes([int]::MaxValue),0,$bad,10,4)
    try { [void][NF2BiosTool.Core.AwardBitmap]::FromBmp($bad); throw 'Invalid offset accepted' }
    catch [IO.InvalidDataException] {}
}
