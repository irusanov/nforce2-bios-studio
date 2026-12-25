param([string]$Studio,[string]$Image,[string]$Template)
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $Studio))
$raw=[IO.File]::ReadAllBytes($Image)
$templateBytes=[IO.File]::ReadAllBytes((Resolve-Path $Template))
$bios=[NF2BiosTool.Core.AwardBios]
$bios::TableRomTemplate=$templateBytes
$base=$bios::Load($raw)
$set=[NF2BiosTool.Core.TweakSet]::FromXml(@'
<NF2Tweaks version="2" name="Shared test">
<Setting label="Enable" cmos="A0" mask="01"><Option label="Auto"/><Option label="On"/></Setting>
<Setting label="Extra" cmos="A0" mask="02" early="1"><Option label="Auto"/><Option label="On"/><Write bus="00" dev="00" fn="1" reg="B0" mask="00000010" multiplier="00000010"/></Setting>
<Setting label="Late" cmos="A0" mask="04"><Option label="Auto"/><Option label="On"/><Write bus="00" dev="00" fn="1" reg="B0" mask="00000020" multiplier="00000020"/></Setting>
</NF2Tweaks>
'@)
$set.Settings[1].DependsOn='Enable'
$set.Settings[1].DependsValue=1
# Exercise the hook merger on the exact input before making room for the UI.
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$merge=[NF2BiosTool.Core.ExtensionBuilder].GetMethod('VerifyBoot',$flags)
$serialize=[NF2BiosTool.Core.EarlyHook].GetMethod('Serialize',$flags)
function Get-FieldSignature($fields) {
    [Convert]::ToBase64String($serialize.Invoke($null,@($fields,$true)))
}
function Assert-NativeHooks($candidate,$extra) {
    $early=$candidate.EarlyHookInfo.Fields
    if ($early.Count -ne 42+$extra -or (Get-FieldSignature ($early.GetRange(0,42))) -ne $native) {throw 'Native early fields or gates changed'}
    $late=$candidate.LateHookInfo.Groups
    if ($late.Count -ne 1+$extra -or (Get-FieldSignature $late[0].Fields) -ne $nativeLate) {throw 'Native late fields or gates changed'}
    $cr=$candidate.CommandRateHookInfo
    if ($cr.State -ne 'Applied' -or $cr.CmosIndex -ne 64 -or $cr.CmosBit -ne 4 -or !$cr.TwoTFirst -or
        $cr.Sites.Count -ne 2 -or $cr.Sites[0].Conditions.Gates.Count -ne 1) {throw 'Native Command Rate changed'}
}
$native=Get-FieldSignature $base.EarlyHookInfo.Fields
$nativeLate=Get-FieldSignature $base.LateHookInfo.Groups[0].Fields
$bad=[NF2BiosTool.Core.TweakSet]::FromXml($set.ToXml())
$bad.Settings[0].Item.CmosIndex=0x40
$bad.Settings[0].Item.CmosMask=4
try {
    $null=$merge.Invoke($null,@($bios::Load($raw),$bad,[byte[]]::new(256),$templateBytes,[ushort]0,[ushort]0,$false))
    throw 'Command Rate conflict accepted'
} catch { if ($_.Exception.Message -notmatch 'overlaps an existing boot hook') { throw } }
$probe=$merge.Invoke($null,@($bios::Load($raw),$set,[byte[]]::new(256),$templateBytes,[ushort]0,[ushort]0,$false))
Assert-NativeHooks ($bios::Load($probe.Image)) 1
# Only 32 bytes free on this fixture. Reduce displays on a private copy for the 117-byte launcher.
$lv=[NF2BiosTool.Core.LiveValues]
$s=$base.SystemModule.GetData()
$lm=$base.Modules|Where-Object TypeId -eq 0x4029
$l=$lm.GetData()
$e=($base.Modules|Where-Object TypeId -eq 0x407f).GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($e)
$lines=$lv::Detect($s,$l,$e).Lines
$lines.RemoveRange(20,$lines.Count-20)
$null=$lv::Apply($s,[ref]$l,$e,19,$lines,$null)
$base.ReplaceModule($base.SystemModule,$s,$null)
$base.ReplaceModule($lm,$l,$null)
$raw=$base.Build($null)
$boot=[NF2BiosTool.Core.ExtensionLab]::Validate($raw,$set,-1,$templateBytes,0)
$n=$bios::Load($boot.Image)
Assert-NativeHooks $n 1
if ($n.EarlyHookInfo.Fields[42].Gates.Count -ne 1) { throw 'Extension gate missing' }
$save=$bios.GetMethod('BuildForSave',[Reflection.BindingFlags]'Instance,NonPublic')
$saved=$save.Invoke($n,@([Collections.Generic.List[string]]::new(),$null))
Assert-NativeHooks ($bios::Load($saved)) 1
$set.Name='Rebuilt'
$again=[NF2BiosTool.Core.ExtensionBuilder]::Boot($saved,$set,-1,[byte[]]::new(256),$templateBytes,0)
$removed=$bios::Load([NF2BiosTool.Core.TweaksMenu]::RemoveExtension($again.Image))
Assert-NativeHooks ($bios::Load($again.Image)) 1
Assert-NativeHooks $removed 0
'PASS native and extension writes, dependencies, Command Rate, validation, rebuild and removal'
