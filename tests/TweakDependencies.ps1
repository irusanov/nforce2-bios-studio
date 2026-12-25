param([string]$Image="$PSScriptRoot/../../AN7-diagnostics/AN7_T2.BIN")
$ErrorActionPreference='Stop'
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/../src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
$mod=[IO.File]::ReadAllBytes($Image)
$a=[NF2BiosTool.Core.AwardBios]::Load($mod)
$sys=$a.SystemModule.GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext(($a.Modules|Where-Object Name -eq 'awardext.rom').GetData());
$ext=($a.Modules|Where-Object Name -eq 'awardext.rom').GetData()
[byte[]]$lang=($a.Modules|Where-Object Name -eq '_EN_CODE.BIN').GetData()
[NF2BiosTool.Core.UpperCmos]::Current=[NF2BiosTool.Core.UpperCmos]::Detect($sys)
$base=$sys.Clone()
$strings=$lang.Clone()
$items=[NF2BiosTool.Core.AwardSetup]::Parse($sys,$lang).Items | Where-Object Page -eq 19
$links=[Collections.Generic.List[NF2BiosTool.Core.ItemLink]]::new()
foreach ($kind in 'EnableWhenEqual','DisableWhenEqual') {
    $link=[NF2BiosTool.Core.ItemLink]::new()
    $link.Kind=$kind
    $link.Parent=$items[0].Offset
    $link.Value=$links.Count
    $link.Children.Add($items[2+$links.Count].Offset)
    $links.Add($link)
}
$null=[NF2BiosTool.Core.LiveValues]::SetLinks($sys,[ref]$lang,$ext,$links)
function Export-Page {
    [NF2BiosTool.Core.TweakSet]::FromImage($sys,$lang,$null,'Test',$ext)
}
$xml=(Export-Page).ToXml()
if ($xml -notmatch 'dependsOn="Timings"' -or $xml -notmatch 'editableWhen' -or $xml -notmatch 'greyedWhen') {throw 'Export failed'}
foreach ($mode in 'Merge','Replace') {
    $sys=$base.Clone()
    $lang=$strings.Clone()
    $set=[NF2BiosTool.Core.TweakSet]::FromXml($xml)
    $rom=[NF2BiosTool.Core.NftRom]::Parse($a.FindLegacyRomModule().GetData())
    $null=$set.ApplyTo($sys,[ref]$lang,$rom,[NF2BiosTool.Core.ApplyMode]$mode,$ext)
    $restored=Export-Page
    foreach ($n in 2,3) {
        $child=$restored.Settings[$n]
        if ($child.DependsOn -ne 'Timings' -or $child.DependsKind -ne $links[$n-2].Kind -or $child.DependsValue -ne ($n-2)) {throw "Wrong dependency $mode $n"}
    }
    $plan=[NF2BiosTool.Core.SubItemGates]::Read($sys,$lang,$ext)
    foreach ($n in 2,3) {
        $item=$restored.Settings[$n].Item
        $g=$plan.For($item.CmosIndex,$item.CmosMask)
        if ($g.Count -ne 1 -or $g[0].ParentIndex -ne 0x40 -or $g[0].ParentMask -ne 0x10 -or $g[0].Kind -ne $links[$n-2].Kind) {throw 'Wrong boot gate'}
    }
    "PASS $mode"
}
$sys=$base.Clone()
$lang=$strings.Clone()
$part=[NF2BiosTool.Core.TweakSet]::new()
foreach ($n in 2,3,0) {$part.Settings.Add($set.Settings[$n])}
$null=$part.MoveClashing([NF2BiosTool.Core.AwardSetup]::Parse($sys,$lang),[Func[NF2BiosTool.Core.SetupItem,bool]]{param($i) $false})
$null=$part.ApplyTo($sys,[ref]$lang,$rom,[NF2BiosTool.Core.ApplyMode]::Add,$ext)
$plan=[NF2BiosTool.Core.SubItemGates]::Read($sys,$lang,$ext)
$parent=$part.Settings[2].Item
if ($parent.CmosIndex -eq 0x40 -and $parent.CmosMask -eq 0x10) {throw 'Expected remap'}
foreach ($n in 0,1) {
    $child=$part.Settings[$n].Item
    $gate=$plan.For($child.CmosIndex,$child.CmosMask)
    if ($gate.Count -ne 1 -or $gate[0].ParentIndex -ne $parent.CmosIndex -or $gate[0].ParentMask -ne $parent.CmosMask) {throw 'Missed remapped parent'}
}
'PASS Add with duplicate names, parent last and remapped CMOS'

$again=[NF2BiosTool.Core.TweakSet]::FromXml((Export-Page).ToXml())
if (@($again.Settings|Where-Object {$null -ne $_.DependsOnIndex}).Count -ne 2) {throw 'Duplicate parent lost'}
$null=$again.ApplyTo($sys,[ref]$lang,$rom,[NF2BiosTool.Core.ApplyMode]::Merge,$ext)
$plan=[NF2BiosTool.Core.SubItemGates]::Read($sys,$lang,$ext)
$g=$plan.For($child.CmosIndex,$child.CmosMask)
if ($g.Count -ne 1 -or $g[0].ParentIndex -ne $parent.CmosIndex -or $g[0].ParentMask -ne $parent.CmosMask) {throw 'Wrong duplicate after merge'}
'PASS duplicate parent XML round trip'
