# Run with -Studio <exe> -Image <an7_19_base.bin>. All mutations stay in memory.
param([Parameter(Mandatory)][string]$Studio, [Parameter(Mandatory)][string]$Image)
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $Studio))
$b=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes($Image))
$e=($b.Modules|Where-Object TypeId -eq 0x407f).GetData()
$s=$b.SystemModule.GetData()
$l=($b.Modules|Where-Object TypeId -eq 0x4029).GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($e)
$tm=[NF2BiosTool.Core.TweaksMenu]
$setup=[NF2BiosTool.Core.AwardSetup]::Parse($s,$l)

$heading = 0x7A04
$slew = 0x7A9A
if (($setup.Items | Where-Object Offset -eq $heading).Name -ne 'DRAM Drive & Slew' -or
    ($setup.Items | Where-Object Offset -eq $slew).Name -ne 'DIMM2 Slew Rate') { throw 'Wrong fixture' }
$site = 'awardext+7A83'
if ($tm::CodeRefs($s,$e,$slew,$setup) -contains $site) { throw 'Local data pinned the setting' }

# Break segment setup, restore, call, local RET or service stub individually.
foreach ($pos in 0x7A81,0x7A89,0x7A86,0x7A99,0x7684,0xC838) {
    $changed = $e.Clone()
    $changed[$pos] = 0x90
    if ($tm::CodeRefs($s,$changed,$slew,$setup) -notcontains $site) { throw "Unprotected after mutation at $pos" }
}
# A second reference loads F000 into DS and reads the setting via LODSB.
$changed = $e.Clone()
([byte[]](0x68,0,0xF0,0x1F,0xBE,0x9A,0x7A,0xAC)).CopyTo($changed,0x100)
if ($tm::CanRemove($s,$l,$changed,$heading) -notmatch 'awardext\+0104') { throw 'F000 reference lost' }
$system = $s.Clone()
[Array]::Copy($e,0x7A80,$system,0x7A80,10)
if ($tm::CodeRefs($system,$e,$slew,$setup) -notcontains 'E000:7A83') { throw 'System reference lost' }

$tm::RemoveItem($s,$l,$e,$heading)
$after = [NF2BiosTool.Core.AwardSetup]::Parse($s,$l)
if ($after.Items.Count -ne $setup.Items.Count - 1) { throw 'Wrong record count' }
foreach ($item in $setup.Items | Where-Object { $_.Offset -gt $heading -and $_.Offset -le $slew }) {
    $shifted = $after.Items | Where-Object Offset -eq ($item.Offset - 25)
    if ($shifted.Name -ne $item.Name -or $shifted.CmosIndex -ne $item.CmosIndex -or
        $shifted.CmosMask -ne $item.CmosMask) { throw "Incorrect shift for $($item.Name)" }
}
'PASS AN7 local data, F000 protection and record compaction'
