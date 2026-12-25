param([string]$BoardDir='F:\[OC]\Mainboards\s.A\abit\an7\official\an719', [string]$DiagnosticPath)
$ErrorActionPreference='Stop'
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
$dir=$BoardDir
$raw=[io.file]::ReadAllBytes("$dir\an7_19.bin")
$mod=[io.file]::ReadAllBytes("$dir\an7_19_mod.bin")
$a=[NF2BiosTool.Core.AwardBios]::Load($mod)
$b=[NF2BiosTool.Core.AwardBios]::Load($raw)
$sys=$a.SystemModule.GetData()
$old=$b.SystemModule.GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext(($a.Modules|Where-Object Name -eq 'awardext.rom').GetData())

$u=[NF2BiosTool.Core.AwardSetup]::Parse($sys,$null)
if (!$u.Upper.Native -or $u.Upper.First -ne 0x90) {throw 'Expected legacy native checksum'}
foreach ($i in 0x90..0x93) {
    if ($u.Upper.CanAllocate($i) -or $u.MaskOf($i,[NF2BiosTool.Core.CmosBitState]::Free)) {throw "Unsafe index $i"}
}
$copy=$old.Clone()
$null=[NF2BiosTool.Core.UpperCmos]::Apply($copy,[int[]]@(0xb7))
$bank=[NF2BiosTool.Core.UpperCmos]::Detect($copy)
if (!$bank.CanAllocate(0x94) -or $bank.First -ne 0x94 -or $bank.Check -ne 0xb5) {throw 'New bank'}
foreach ($op in @('B0-A8-E6-72-E3-00-E4-73','B0-A8-E6-72-B0-00-E6-73')) {
    $copy=$old.Clone()
    [byte[]]$bytes=$op.Split('-')|ForEach-Object {[Convert]::ToByte($_,16)}
    $bytes.CopyTo($copy,0x7000)
    if ([NF2BiosTool.Core.UpperCmos]::Detect($copy).Check -ne 0xa6) {throw 'Missed direct access'}
}
$active=$old.Clone()
$fields=[NF2BiosTool.Core.NftField[]]@($a.EarlyHookInfo.Fields | Where-Object { !$_.NeedsUpper } | Select-Object -First 1)
$null=[NF2BiosTool.Core.LateHook]::Apply($active,$fields)
$hook=[NF2BiosTool.Core.LateHook]::Detect($active)
$log=[Collections.Generic.List[string]]::new()
if ($hook.MetadataOnly -or [NF2BiosTool.Core.LateHook]::Check($active,$hook,$log)) {throw 'Late write execution'}
$null=[NF2BiosTool.Core.LateHook]::Remove($active)
if (![Linq.Enumerable]::SequenceEqual($active,$old)) {throw 'Late removal'}
foreach ($file in 'an7_19 memory tweaks','an7_19_mod memory tweaks_working') {
    $path="$PSScriptRoot/../src/NF2BiosTool/bin/Debug/net48/Library/Tweaks/$file.nf2tweaks"
    if (!(Test-Path -LiteralPath $path)) {continue}
    foreach ($extension in $false,$true) {
        $set=[NF2BiosTool.Core.TweakSet]::FromXml([IO.File]::ReadAllText($path))
        $null=$set.MoveClashing($u,[Func[NF2BiosTool.Core.SetupItem,bool]]{param($item) $item.Page -eq 19},$extension)
        if ($set.Settings.Item.CmosIndex | Where-Object {$_ -in 0x90..0x93}) {throw "Unsafe allocation in $file"}
        "PASS $file extension=$extension"
    }
}
$out=$a.Build($null)
$c=[NF2BiosTool.Core.AwardBios]::Load($out)
$expected=$sys.Clone()
[array]::Copy($old,$a.LateHookInfo.Slot,$expected,$a.LateHookInfo.Slot,2)
if ($a.LateHookInfo.MetadataOnly -or !$c.LateHookInfo.MetadataOnly -or
    ![Linq.Enumerable]::SequenceEqual($expected,$c.SystemModule.GetData()) -or
    ![Linq.Enumerable]::SequenceEqual($c.Build($null),$out)) {throw 'Unexpected POST migration'}
if ($a.Modules.Count -ne $c.Modules.Count) {throw 'Module count'}
for ($i=0;$i -lt $a.Modules.Count;$i++) {
    $m=$a.Modules[$i]
    if ($m -eq $a.SystemModule) {continue}
    if ($m.Name -ne $c.Modules[$i].Name -or ![Linq.Enumerable]::SequenceEqual($m.GetData(),$c.Modules[$i].GetData())) {throw $m.Name}
}
$expected=$mod.Clone()
[array]::Copy($out,0,$expected,0,0x6d000)
[array]::Copy($out,0x6fffe,$expected,0x6fffe,2)
if (![Linq.Enumerable]::SequenceEqual($expected,$out)) {throw 'Raw boot region changed'}
[byte[]]$lang=($a.Modules|Where-Object Name -eq '_EN_CODE.BIN').GetData()
$root=[NF2BiosTool.Core.TweaksMenu]::Detect($sys,$lang).MainPage
$null=[NF2BiosTool.Core.TweaksMenu]::AddSubmenu($sys,[ref]$lang,$root,'Test menu')
function Get-Link { [NF2BiosTool.Core.AwardSetup]::Parse($sys,$lang).Items|Where-Object Name -eq 'Test menu' }
$link=Get-Link
if (!$link.SubPage -or $link.OptionWord) {throw 'Main menu value'}
[NF2BiosTool.Core.TweaksMenu]::MoveToPage($sys,$lang,$link.Offset,1)
if ((Get-Link).FirstOption -notmatch 'Enter') {throw 'Nested value missing'}
[NF2BiosTool.Core.TweaksMenu]::MoveToPage($sys,$lang,$link.Offset,$root)
if ((Get-Link).OptionWord) {throw 'Moved link value'}
if ($DiagnosticPath) {
    $stream=[IO.File]::Open($DiagnosticPath,[IO.FileMode]::CreateNew)
    try {$stream.Write($out,0,$out.Length)} finally {$stream.Dispose()}
}
'PASS AN7'
