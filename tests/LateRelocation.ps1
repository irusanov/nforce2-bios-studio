param([string]$BoardRoot='F:\[OC]\Mainboards\s.A', [string]$DiagnosticPath)
$ErrorActionPreference='Stop'
Push-Location "$PSScriptRoot/../src/NF2BiosTool"
try {
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path bin/Release/net48/nForce2BiosStudio.exe).Path)
$mod=[IO.File]::ReadAllBytes("$BoardRoot/abit/an7/official/an719/an7_19_mod.bin")
$a=[NF2BiosTool.Core.AwardBios]::Load($mod)
$sys=$a.SystemModule.GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext(($a.Modules|Where-Object Name -eq 'awardext.rom').GetData());
$template=[IO.File]::ReadAllBytes((Resolve-Path bin/Release/net48/Library/ROM/NF2_OROM_v2.0_table.bin).Path)
[NF2BiosTool.Core.AwardBios]::TableRomTemplate=$template
$a=[NF2BiosTool.Core.AwardBios]::Load($mod)
$fields=$a.EarlyHookInfo.Fields
$one=$fields[24].Clone()
if($one.CmosIndex -ne 68 -or $one.CmosMask -ne 192 -or $one.Actions[0].PciAddress -ne 2147484156){throw 'Wrong field'}
$one.Early=$false
$fields.RemoveAt(24)
$null=$a.SetEarlyWrites($fields)
$m=$a.FindLegacyRomModule()
$r=[NF2BiosTool.Core.NftRom]::Parse($m.GetData())
$r.Fields.Add($one)
$a.ReplaceModule($m,$r.Build(),$null)
$log=[Collections.Generic.List[string]]::new()
$save=$a.GetType().GetMethod('BuildForSave',[Reflection.BindingFlags]'Instance,NonPublic')
$out=$save.Invoke($a,@(,$log))
$c=[NF2BiosTool.Core.AwardBios]::Load($out)
$h=$c.LateHookInfo
$h.Describe()
$c.EarlyHookInfo.Describe()
$log|Select-Object -First 4
$cs=$c.SystemModule.GetData()
if(!$h.Relocated -or $h.Fields.Count -ne 1 -or $c.EarlyHookInfo.Fields.Count -ne 27){throw 'bad counts'}
if(![Linq.Enumerable]::SequenceEqual([NF2BiosTool.Core.LateHook]::Strip($cs),[NF2BiosTool.Core.LateHook]::Strip($sys))){throw 'system mismatch'}
if(![Linq.Enumerable]::SequenceEqual($out,$save.Invoke($c,@(,$log)))){throw 'roundtrip'}

if (![Linq.Enumerable]::SequenceEqual($out,[NF2BiosTool.Core.AwardBios]::Load($out).Build($null))) {throw 'Repack mismatch'}
$active=$cs.Clone()
[Array]::Clear($active,0,0x8000)
if ([NF2BiosTool.Core.LateHook]::Check($active,$h,$log)) {throw 'Lower shadow dependency'}
$broken=$cs.Clone()
$broken[$h.Data+5]=$broken[$h.Data+5] -bxor 32
if ([NF2BiosTool.Core.LateHook]::Detect($broken).State -ne 'Unsupported') {throw 'Corruption accepted'}
$c.LateWritesAsOptionRom=$true
function Assert-Isa([byte[]]$image) {
    $back=[NF2BiosTool.Core.AwardBios]::Load($image)
    $isa=@($back.IsaModules | Where-Object Name -like 'NF2_OROM_TABLE.BIN*')[0]
    if ($back.LateHookInfo.State -eq 'Applied' -or $back.IsLateCarrier($isa) -or
        $isa.GetData()[3] -eq 0xcb -or [NF2BiosTool.Core.NftRom]::Parse($isa.GetData()).Fields.Count -ne 1) {throw 'ISA fallback'}
}
Assert-Isa ($c.Build($log))
$full=[NF2BiosTool.Core.LateHook]::Strip($cs)
$full[0xffef]=0
$a.ReplaceModule($a.SystemModule,$full,$null)
Assert-Isa ($a.Build($null))
'PASS AN7 active, lower shadow cleared, corruption, forced and automatic fallback'
$paths=@(
'abit/nf7_rev1.x/tictac/Abit-NF7-R1X-23-4247/NF7_23.BIN',
'dfi/nf2_lanparty_b/digitalbath/DFI_LPB_11-24-2004_PCIB2A/bin/original.BIN',
'abit/nf7_rev2.0/bios/official/nf7d27/NF7D_27.BIN',
'msi/beta/W6570NMS.B72',
'msi/beta/B72c/W6570NMS.B72',
'msi/K7N2 Delta2/digitalbath/Delta2_B72_ED55_3_B5.BIN',
'asus/a7n8x-e_deluxe/digitalbath/A7N8X-E_ED55_A6/A7N8X-E_ED55_A6.BIN',
'asus/a7n8x-x/uber/1007X-Uber/C18X10U7.BIN',
'asus/a7n8x-x/trats/1010-XMOD2/1010-XMOD2.BIN',
'epox/8rda+/merlin/8RDA+_Johnson_SE_E4_ED_Bpl_3.09C_28.01.05/8RDA4729.BIN')
foreach ($path in $paths) {
    $raw=[IO.File]::ReadAllBytes("$BoardRoot/$path")
    $bios=[NF2BiosTool.Core.AwardBios]::Load($raw)
    $orig=$bios.SystemModule.GetData()
    $fallback = $path -match '^(epox/|dfi/|abit/nf7_rev1)'
    if (($bios.LateHookInfo.CodeRoom -lt $h.Length) -ne $fallback) {throw "Unexpected capacity $path"}
    if ($fallback) {
        $null=$bios.AddModule('NF2_OROM_TABLE.BIN',$bios.FreeIsaSlot,$r.Build())
        $packed=$bios.Build($log)
        Assert-Isa $packed
        "PASS $($raw.Length/1024) KB $($bios.LateHookInfo.CodeRoom) bytes ISA fallback $path"
        continue
    }
    $copy=$orig.Clone()
    $null=[NF2BiosTool.Core.LateHook]::Apply($copy,[NF2BiosTool.Core.NftField[]]@($one))
    $hook=[NF2BiosTool.Core.LateHook]::Detect($copy)
    if (!$hook.Relocated -or $hook.Stub -lt 0x8000 -or ![Linq.Enumerable]::SequenceEqual($orig,[NF2BiosTool.Core.LateHook]::Strip($copy))) {throw $path}
    if ($path -match '/trats/') {
        # The module area is tight even though the decompressed code fits.
        $null=$bios.AddModule('NF2_OROM_TABLE.BIN',$bios.FreeIsaSlot,$r.Build())
        try {
            $packed=$bios.Build($log)
            if (![NF2BiosTool.Core.AwardBios]::Load($packed).LateHookInfo.Relocated) {throw $path}
        } catch {
            if ($_.Exception.GetBaseException().Message -notmatch 'Not enough space for the modules') {throw}
            "PASS rejected full module area: $($_.Exception.GetBaseException().Message)"
        }
    } elseif ($raw.Length -eq 262144) {
        $null=$bios.AddModule('NF2_OROM_TABLE.BIN',$bios.FreeIsaSlot,$r.Build())
        $packed=$bios.Build($log)
        $again=[NF2BiosTool.Core.AwardBios]::Load($packed)
        if (!$again.LateHookInfo.Relocated -or ![Linq.Enumerable]::SequenceEqual($packed,$again.Build($log))) {throw $path}
    }
    [Array]::Clear($copy,0,0x8000)
    if ([NF2BiosTool.Core.LateHook]::Check($copy,$hook,$log)) {throw $path}
    "PASS $($raw.Length/1024) KB $($hook.CodeRoom) bytes $path"
}
if ($DiagnosticPath) {
    $stream=[IO.File]::Open($DiagnosticPath,[IO.FileMode]::CreateNew)
    try {$stream.Write($out,0,$out.Length)} finally {$stream.Dispose()}
}
} finally {Pop-Location}
