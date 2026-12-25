# AN7 an7_19_base.bin with 44 inline values and the original DF2F dispatcher.
# All edits are in memory. The expected hash is the hardware-tested DED3 image.
param([string]$Studio,[string]$Image)
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $Studio))
$bios=[NF2BiosTool.Core.AwardBios]
$lv=[NF2BiosTool.Core.LiveValues]
$tm=[NF2BiosTool.Core.TweaksMenu]
$raw=[IO.File]::ReadAllBytes((Get-Item -LiteralPath $Image).FullName)
function Get-Digest([byte[]]$data) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($data)).Replace('-','') }
    finally { $sha.Dispose() }
}
if ((Get-Digest $raw) -ne '38CF343B9937033D7288CA5106C6802FF927DAFF4BBA9653AD848C2D7686BEB5') {
    throw 'Expected the original AN7 44-value test fixture'
}
$expected='5BAEF934D09F087569F4CDA46127FB40A78FA61794166764EB525811F6DDDC2C'
foreach ($start in 0xDF2F,0xDED3) {
    $doc=$bios::Load($raw)
    $sys=$doc.SystemModule.GetData()
    $lm=$doc.Modules|Where-Object TypeId -eq 0x4029
    $lang=$lm.GetData()
    $ext=($doc.Modules|Where-Object TypeId -eq 0x407F).GetData()
    [NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
    $info=$lv::Detect($sys,$lang,$ext)
    if ($info.Unsupported -or $info.Dispatch -ne $start -or $info.Lines.Count -ne 44 -or $info.Links.Count -ne 3) {
        throw 'Failed to read the dispatcher, values or links'
    }
    $null=$lv::Apply($sys,[ref]$lang,$ext,19,$info.Lines,$info.Links)
    $doc.ReplaceModule($doc.SystemModule,$sys,$null)
    $doc.ReplaceModule($lm,$lang,$null)
    $raw=$doc.Build($null)
    if ((Get-Digest $raw) -ne $expected) { throw 'Rebuild differs from the hardware-tested BIOS' }
}
$info=$lv::Detect($sys,$lang,$ext)
$info.Lines.RemoveRange(22,22)
$null=$lv::Apply($sys,[ref]$lang,$ext,19,$info.Lines,$info.Links)
$small=$lv::Detect($sys,$lang,$ext)
if ($small.Dispatch -ne -1 -or $small.Lines.Count -ne 22 -or $small.Unsupported) { throw 'Inline dispatcher changed' }
if ($sys[0x1DED3..0x1DFEF] -ne 0) { throw 'Spare slots or footer left behind' }

# A reference immediately before the previous location must still allow all
# 44 slots there. A reference inside it must prevent that placement.
$find=$tm.GetMethod('FindDispatchStart',[Reflection.BindingFlags]'Static,NonPublic')
foreach ($case in @(@(0xDF2E,0xDF2F),@(0xDF2F,-1))) {
    $probe=$ext.Clone()
    $probe[0]=0xBB
    $probe[1]=$case[0] -band 255
    $probe[2]=$case[0] -shr 8
    $result=$find.Invoke($null,@($sys,$probe,0xDF2F,0xDFF0,4))
    if ($result -ne $case[1]) { throw "Incorrect placement near a firmware reference: $result" }
}
'PASS AN7 hardware image, repeat rebuild, inline fallback, cleanup and reference boundaries'
