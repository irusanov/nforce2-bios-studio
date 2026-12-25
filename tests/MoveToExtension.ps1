param([string]$Studio,[string]$Image,[string]$Template)
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $Studio))
$raw=[IO.File]::ReadAllBytes($Image)
$templateBytes=[IO.File]::ReadAllBytes((Resolve-Path $Template))
$bios=[NF2BiosTool.Core.AwardBios]
$bios::TableRomTemplate=$templateBytes
$base=$bios::Load($raw)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$serialize=[NF2BiosTool.Core.EarlyHook].GetMethod('Serialize',$flags)
function Get-Fields($doc) {
    $fields=@($doc.EarlyHookInfo.Fields)
    foreach($group in $doc.LateHookInfo.Groups){$fields+=@($group.Fields)}
    foreach($f in $fields){
        $list=[Collections.Generic.List[NF2BiosTool.Core.NftField]]::new()
        $list.Add($f)
        [Convert]::ToBase64String($serialize.Invoke($null,@($list,$true)))
    }
}
function Assert-Migration($bytes,$count) {
    $doc=$bios::Load($bytes)
    $sys=$doc.SystemModule.GetData()
    $lang=($doc.Modules|Where-Object TypeId -eq 0x4029).GetData()
    $ext=($doc.Modules|Where-Object TypeId -eq 0x407F).GetData()
    [NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
    $page=[NF2BiosTool.Core.TweaksMenu]::PageModuleOf($doc)
    $launcher=[NF2BiosTool.Core.SetupScreen]::Load($sys,$lang,$ext,$page).Items|Where-Object {$null -ne $_.Extension}|Select-Object -First 1
    $set=[NF2BiosTool.Core.TweakSet]::ReadExtension($doc,$launcher)
    if ($set.Settings.Count -ne $count) {throw "Wrong extension count $($set.Settings.Count)"}
    $sys=$sys.Clone()
    $null=[NF2BiosTool.Core.TweaksMenu]::LiftExtension($sys,[ref]$lang)
    $live=[NF2BiosTool.Core.LiveValues]::Detect($sys,$lang,$ext)
    $cv=@($set.Settings|Where-Object ExtensionCurrent).Count
    if ($live.Lines.Count+$cv -ne 44) {throw "Lost displays $($live.Lines.Count) + $cv"}
    if (Compare-Object (Get-Fields $base) (Get-Fields $doc)) {throw 'Changed writes or gates'}
    if ($doc.CommandRateHookInfo.CmosBit -ne 4 -or $doc.CommandRateHookInfo.CmosIndex -ne 64) {throw 'Command Rate changed'}
    if ($doc.RomsipProfilesInfo.State -ne 'Applied') {throw 'Selector lost'}
    if ($count -gt 10 -and @($set.Settings|Where-Object DependsOn -eq 'Individual Bytes').Count -ne 14) {throw 'Missing dependencies'}
}
try {
    $null=$bios::MoveToExtension($raw,[int[]]@(0x7b17),-1,'Extra',0,'',$templateBytes)
    throw 'Split dependency accepted'
} catch {if ($_.Exception.Message -notmatch 'Individual Bytes'){throw}}
$one=$bios::MoveToExtension($raw,[int[]](0..9|ForEach-Object {0x7a04+25*$_}),-1,"Extra",0,"",$templateBytes)
Assert-Migration $one.Image 10
$next=$bios::Load($one.Image)
$rows=[NF2BiosTool.Core.AwardSetup]::Parse($next.SystemModule.GetData(),($next.Modules|Where-Object TypeId -eq 0x4029).GetData()).Items
$group=$rows|Where-Object Page -eq 20
$two=$bios::MoveToExtension($one.Image,[int[]]$group.Offset,-1,"Extra",0,"",$templateBytes)
Assert-Migration $two.Image 26
$doc=$bios::Load($two.Image)
$save=$bios.GetMethod('BuildForSave',[Reflection.BindingFlags]'Instance,NonPublic')
Assert-Migration ($save.Invoke($doc,@([Collections.Generic.List[string]]::new(),$null))) 26
'PASS new extension, append, re-save, ownership, gates, CMOS and displays'
