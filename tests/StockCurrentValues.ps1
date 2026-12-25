param([Parameter(Mandatory)][string]$Studio, [Parameter(Mandatory)][string[]]$Images)
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $Studio))
$tm = [NF2BiosTool.Core.TweaksMenu]
$lv = [NF2BiosTool.Core.LiveValues]
foreach ($file in $Images) {
    $b = [NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes($file))
    $s = $b.SystemModule.GetData()
    $language = $b.Modules | Where-Object TypeId -eq 0x4029
    $l = $language.GetData()
    $e = ($b.Modules | Where-Object TypeId -eq 0x407f).GetData()
    [NF2BiosTool.Core.LayoutFormat]::Current = [NF2BiosTool.Core.LayoutFormat]::FromAwardext($e)
    $cas=[NF2BiosTool.Core.AwardSetup]::Parse($s,$l).Items | Where-Object Name -Match 'CAS Latency' | Select-Object -First 1
    $tm::SelectedPage=$cas.Page
    $null=$tm::Relocate($s,$e,$false)
    $lines=$lv::Suggest($s,$l,$null,-1,0)
    if ($lines.Count) { throw "Unexpected automatic stock reading" }
    $items = [NF2BiosTool.Core.AwardSetup]::Parse($s,$l).Items | Where-Object Page -eq $cas.Page
    $state = $tm::Detect($s,$l)
    $eligible = $lv.GetMethod('CanMapStock',[Reflection.BindingFlags]'Static,NonPublic')
    foreach ($item in $items) {
        $field = $item.CmosIndex * 256 + $item.CmosMask
        if ($field -notin 0x4130,0x3478,0x3507,0x3538) { continue }
        if (!$eligible.Invoke($null,@($state,$item.psobject.BaseObject))) { throw "Unavailable stock item $field" }
        if ($field -eq 0x4130) {
            $null=$tm::SetItemText($s,[ref]$l,$item.Offset,'Custom CL',$null,$null)
            $item.Name='Custom CL'
            $lines.Add($lv::ManualReading($item,0,1,0xB0,0x70,$false,$true))
            foreach ($bad in 0,5,0x100,0x1ffff) {
                try { $null=$lv::ManualReading($item,0,1,0x93,$bad,$false,$false); throw "Bad mask accepted" }
                catch [ArgumentException] {}
            }
        } elseif ($field -eq 0x3478) { $lines.Add($lv::ManualReading($item,0,1,0x90,0x78000,$false,$false)) }
        elseif ($field -eq 0x3507) { $lines.Add($lv::ManualReading($item,0,1,0x92,0xF0,$false,$false)) }
        else { $lines.Add($lv::ManualReading($item,0,1,0x93,0xF0,$true,$false)) }
    }
    foreach($line in $lines){$line.Inline=$true}
    $null=$lv::Apply($s,[ref]$l,$e,$cas.Page,$lines,$null)
    $b.ReplaceModule($b.SystemModule,$s,$null)
    $b.ReplaceModule($language,$l,$null)
    $new=[NF2BiosTool.Core.AwardBios]::Load($b.Build([Collections.Generic.List[string]]::new()))
    $s=$new.SystemModule.GetData();$l=($new.Modules|Where-Object TypeId -eq 0x4029).GetData()
    $info=$lv::Detect($s,$l,$e)
    if ($info.Unsupported -or $info.Lines.Count -ne 4 -or $new.Modules.Count -ne $b.Modules.Count) {
        throw "Unexpected display or module count in $file"
    }
    $items = [NF2BiosTool.Core.AwardSetup]::Parse($s,$l).Items
    foreach ($shift in 4,15,20,28) {
        $line = $info.Lines | Where-Object Shift -eq $shift
        $item = $items | Where-Object Offset -eq $line.After
        $field = @{4=0x4130;15=0x3478;20=0x3507;28=0x3538}[$shift]
        if (!$line.Inline -or ($item.CmosIndex * 256 + $item.CmosMask) -ne $field) {
            throw "Wrong stock binding at shift $shift in $file"
        }
        if ($shift -eq 4) {
            if ($item.Name -notmatch 'Custom CL') { throw 'Rename lost' }
            $labels = $line.GetType().GetField('Labels',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($line)
            if ($line.PciAddress -ne 2147484080 -or $line.Mask -ne 7 -or
                ($labels -join ',') -ne '3,2,0,3,50,46,48,6,0,3,50,46,53,3,0,3,51,46,48') {
                throw "Invalid CAS readback in $file"
            }
        } elseif ($line.PciAddress -ne 2147484048 -or $line.Mask -ne 15 -or $line.Hex -ne ($shift -eq 28)) {
            throw "Invalid timing readback in $file"
        }
    }
    "PASS $file"
}
