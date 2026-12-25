param([string]$Image='F:\[OC]\Mainboards\s.A\abit\an7\official\an719\an7_19_X1_EX.bin')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$bin=(Resolve-Path "$PSScriptRoot/../src/NF2BiosTool/bin/Release/net48").Path
$asm=[Reflection.Assembly]::LoadFrom("$bin/nForce2BiosStudio.exe")
[Windows.Application]::ResourceAssembly=$asm
$app=New-Object NF2BiosTool.App
$app.InitializeComponent()
try { $window=New-Object NF2BiosTool.MainWindow } catch {throw $_.Exception.GetBaseException().Message}
[NF2BiosTool.Core.AwardBios]::TableRomTemplate=[IO.File]::ReadAllBytes("$bin/Library/ROM/NF2_OROM_v2.0_table.bin")
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$bios=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes($Image))
$type=$window.GetType()
$type.GetField('bios',$flags).SetValue($window,$bios)
$type.GetField('biosPath',$flags).SetValue($window,$Image)
function Test-Picker($applied){
    $type.GetMethod('RefreshAll',$flags).Invoke($window,$null)
    $box=$window.FindName('TweaksCrItemBox')
    $apply=$window.FindName('TweaksCrApplyButton')
    $remove=$window.FindName('TweaksCrRemoveButton')
    $window.FindName('TweaksCrStateText').Text
    if(!$box.IsEnabled -or !$apply.IsEnabled -or $box.SelectedItem.ToString() -notmatch 'Command Rate.*40h/04h' -or
       $remove.IsEnabled -ne $applied){throw 'Wrong extension hook controls'}
    $box.SelectedItem.ToString()
}
if($bios.CommandRateHookInfo.State -eq 'Applied'){$null=$bios.SetCommandRateHook($false)}
Test-Picker $false
$null=$bios.SetCommandRateHook($true,0x40,4)
Test-Picker $true
$null=$bios.SetCommandRateHook($false)
Test-Picker $false
'PASS extension Command Rate picker before and after apply and remove'

$map=$type.GetField('setup',$flags).GetValue($window)
if($map.ExtensionItems.Count -ne 54){throw 'Expected 54 extension settings'}
if($map.Bits[0x47,7].State -ne 'Reserved' -or $map.Bits[0xb4,0].Items[0].Name -ne 'ROMSIP Table'){throw 'Wrong AN7 map'}
$export=$map.ExportText()
if($export -notmatch '40h   SSSESESS  FFh   00h' -or $export -notmatch 'A4h   EEEEEEEE  FFh   00h'){throw 'Mixed or upper byte incorrectly exported'}
foreach($item in $map.ExtensionItems){
    if(($map.UsedMask($item.CmosIndex) -band $item.CmosMask) -ne $item.CmosMask -or
       !$export.Contains($item.ExtensionPath+' / '+$item.Name)){throw "Missing $($item.Name)"}
}
$grid=$window.FindName('CmosGrid')
$row=$grid.ItemsSource|Where-Object Index -eq 64
if($row.Bits[5].Text -ne 'E' -or $row.Bits[5].Tip -notmatch 'Command Rate' -or
   $row.Bits[6].Text -ne 'S' -or $row.Bits[6].Brush -eq $row.Bits[5].Brush){throw 'Wrong bit styling'}
$window.FindName('CmosAllItems').IsChecked=$false
$grid.SelectedItem=$row
$details=$window.FindName('SetupItemGrid')
$details.SelectedItem=$details.ItemsSource|Where-Object Name -eq 'Command Rate'
if($details.SelectedItem.OffsetText -ne 'EXT' -or $window.FindName('SetupEditButton').IsEnabled){throw 'Invalid extension record selection'}
foreach($upper in $true,$false){
    foreach($run in $map.FreeRuns(2,$upper)){
        if($map.UsedMask($run.Item1) -band $run.Item2){throw 'Allocated an occupied bit'}
    }
}
$probe=New-Object NF2BiosTool.Core.TweakSet
foreach($index in 64,164){
    $field=New-Object NF2BiosTool.Core.TweakSetting
    $field.Item.Name="Probe $index"
    $field.Item.CmosIndex=$index
    $field.Item.CmosMask=4
    $field.Item.Options.Add('Auto')
    $field.Item.Options.Add('Enabled')
    $probe.Settings.Add($field)
}
$own=[Func[NF2BiosTool.Core.SetupItem,bool]]{param($i) return $false}
if($probe.Conflicts($map,$own).Count -ne 2){throw 'Missing extension conflicts'}
$null=$probe.MoveClashing($map,$own)
if($probe.Conflicts($map,$own).Count){throw 'Allocator failed'}
'PASS extension CMOS map, details, export, conflicts and automatic allocation'
# Only replace a temporary copy. Check that the saved image is the new discard baseline.
$temp=[IO.Path]::GetTempFileName()
try{
    [IO.File]::WriteAllBytes($temp,[IO.File]::ReadAllBytes($Image))
    $copy=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes($temp))
    $null=$copy.SetCommandRateHook($true,64,4)
    $output=$copy.Build($null)
    $save=$type.GetMethod('SaveImage',[Reflection.BindingFlags]'Static,NonPublic')
    $saved=$save.Invoke($null,@($temp,$output))
    $null=$saved.SetCommandRateHook($false)
    foreach($bytes in @($saved.OriginalImage,[IO.File]::ReadAllBytes($temp))){
        $check=[NF2BiosTool.Core.AwardBios]::Load($bytes)
        if($check.CommandRateHookInfo.State -ne 'Applied' -or !$check.ExtensionCommandRateChoice()){throw 'Wrong saved baseline'}
    }
    'PASS overwrite, reopen and discard baseline on temporary X1 EX'
}finally{[IO.File]::Delete($temp)}
