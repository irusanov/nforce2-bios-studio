param([string]$Folder='F:\[OC]\Mainboards\s.A\abit\an7\official\an719',[switch]$Emulate)
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
$template=[IO.File]::ReadAllBytes("$root/Library/ROM/NF2_OROM_v2.0_table.bin")
[NF2BiosTool.Core.AwardBios]::TableRomTemplate=$template
$raw=[io.file]::ReadAllBytes("$Folder/an7_19.bin")
$b=[NF2BiosTool.Core.AwardBios]::Load($raw)
$old=$b.SystemModule.GetData()
[scriptblock]$read={param($file) [NF2BiosTool.Core.TweakSet]::FromXml([IO.File]::ReadAllText("$root/$file.nf2tweaks"))}
function Test-Selector($image){
    $info=$image.RomsipProfilesInfo
    if($info.Profiles.Count -ne 1 -or $info.CmosIndex -ne 0xB4 -or $info.CmosMask -ne 1){throw 'Wrong AN7 selector'}
    $errorText=[NF2BiosTool.Core.RomsipProfiles]::Verify($image.SystemModule.GetData(),
        ($image.Modules|Where-Object TypeId -eq 0x407F).GetData(),$image.Build($null),$null)
    if($errorText){throw $errorText}
}
function Test-Bytes($set){
    $rows=@($set.Settings|Where-Object {$_.Item.Name -match '^ROMSIP [0-9A-F]{2}h$'})
    $expected=@(0x48,0x4c,0x4d,0x50)+(0x65..0x6d)+@(0x6f,0x74)
    if($rows.Count -ne 15){throw 'Missing rows'}
    foreach($reg in $expected){
        $row=$rows|Where-Object {$_.Item.Name -eq ('ROMSIP {0:X2}h' -f $reg)}
        if(!$row.Item.KeyInHex -or $row.Item.KeyInMax -ne 255 -or !$row.Early){throw "Wrong input $reg"}
        $write=$row.Writes[0]
        $factor=1 -shl (($reg%4)*8)
        if($write.PciAddress -ne (2147484416+($reg -band 252)) -or $write.Multiplier -ne $factor -or $write.WriteMask -ne (255L*$factor)){throw "Write mismatch $reg"}
    }
}
$set=& $read 'src/NF2BiosTool/Tests/An7Advanced'
Test-Bytes ([NF2BiosTool.Core.TweakSet]::FromXml($set.ToXml()))
Test-Bytes (& $read 'Library/Tweaks/nForce2 ROMSIP bytes (experimental)')
$stockMap=[NF2BiosTool.Core.AwardSetup]::Parse($old,$null)
if($stockMap.Bits[0x47,7].State -ne 'Reserved' -or $stockMap.UsedMask(0x47) -ne 0x7F -or
   $stockMap.MaskOf(0x47,[NF2BiosTool.Core.CmosBitState]::Free) -ne 0){throw 'Stock AN7 47h ownership'}
$other=[byte[]]$old.Clone()
$id=[Text.Encoding]::ASCII.GetString($other).IndexOf('6A61BA1DC-19')
if($id -lt 0){throw 'Missing AN7 ID'}
$other[$id+7]=0x42
if([NF2BiosTool.Core.AwardSetup]::Parse($other,$null).Bits[0x47,7].State -ne 'Free'){throw 'Reservation leaked to another board'}
$null=[NF2BiosTool.Core.UpperCmos]::Apply($old,[int[]]@([NF2BiosTool.Core.AwardSetup]::Parse($old,($b.Modules|Where-Object TypeId -eq 0x4029).GetData()).Items|Where-Object {$_.CmosIndex -ge 128 -and $_.CmosIndex -lt 240 -and $_.CmosMask}|ForEach-Object {$_.CmosIndex}))
$b.ReplaceModule($b.SystemModule,$old,$null)
$raw=$b.Build($null)
foreach($layout in 'Classic','Tabbed'){
    $set.Layout=$layout
    if($layout -eq 'Tabbed'){
        ($set.Settings|Where-Object {$_.Item.Name -eq 'Command Rate'}).Item.Options[0]='Auto'
    }
    $build=[NF2BiosTool.Core.ExtensionLab]::Validate($raw,$set,-1,[NF2BiosTool.Core.AwardBios]::TableRomTemplate,0)
    $image=[NF2BiosTool.Core.AwardBios]::Load($build.Image)
    $sys=$image.SystemModule.GetData()
    $lang=($image.Modules|Where-Object TypeId -eq 0x4029).GetData()
    $ext=($image.Modules|Where-Object TypeId -eq 0x407F).GetData()
    [NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
    [NF2BiosTool.Core.UpperCmos]::Current=[NF2BiosTool.Core.UpperCmos]::Detect($sys)
    $screen=[NF2BiosTool.Core.SetupScreen]::Load($sys,$lang,$ext,[NF2BiosTool.Core.TweaksMenu]::PageModuleOf($image))
    $launcher=$screen.Items|Where-Object Extension -ne $null|Select-Object -First 1
    Test-Bytes ([NF2BiosTool.Core.TweakSet]::ReadExtension($image,$launcher))
    Test-Selector $image
    # Award's page scanner ignores page zero, even during Load Defaults.
    $defaults=[NF2BiosTool.Core.TweaksMenu]::ReadExtensionDefaults($sys,$launcher.Offset)
    if($defaults.Count -ne 38){throw 'Expected 38 extension defaults records'}
    $native=[NF2BiosTool.Core.AwardSetup]::Parse($sys,$lang)
    for($i=1;$i -le $defaults.Count;$i++){
        $p=$sys[65536+$launcher.Offset-25*$i+17]
        if(!$p -or $p -in $native.Items.Page -or $p -in $native.Items.SubPage){throw 'Unsafe defaults page'}
    }
    $edit=[NF2BiosTool.Core.TweakSet]::ReadExtension($image,$launcher)
    $edit.Name='Edited tweaks'
    if($layout -eq 'Classic'){
        $unbound=[NF2BiosTool.Core.ExtensionLab]::Validate($build.Image,$edit,$launcher.Page,$template,0)
        if([NF2BiosTool.Core.AwardBios]::Load($unbound.Image).CommandRateHookInfo.State -eq 'Applied'){
            throw 'Editing auto-connected Command Rate'
        }
    }
    $choice=$image.ExtensionCommandRateChoice()
    if(!$choice -or $image.CommandRateHookInfo.State -eq 'Applied'){throw 'Expected an unbound Command Rate choice'}
    if(!$image.CommandRateHookInfo.TwoTFirst){
        $null=$image.ReplaceBpl([NF2BiosTool.Core.BplCpc]::ConvertToOff($image.GetBpl()))
    }
    $null=$image.SetCommandRateHook($true,$choice.CmosIndex,$choice.CmosMask)
    $linked=$image.Build($null)
    $edited=[NF2BiosTool.Core.ExtensionLab]::Validate($linked,$edit,$launcher.Page,$template,0)
    $reopened=[NF2BiosTool.Core.AwardBios]::Load($edited.Image)
    $hook=$reopened.CommandRateHookInfo
    if($hook.State -ne 'Applied' -or $hook.CmosIndex -ne $choice.CmosIndex -or $hook.CmosBit -ne $choice.CmosMask -or
       $hook.Sites.Count -ne 2 -or !$reopened.ExtensionCommandRateChoice()){throw 'Command Rate link lost on edit'}
    foreach($site in $hook.Sites){
        if(!$site.Conditions.Gates.Count){throw 'Command Rate parent lost'}
    }
    $oldProfile=$image.RomsipProfilesInfo
    $newProfile=$reopened.RomsipProfilesInfo
    if($newProfile.Profiles.Count -ne 1 -or $newProfile.CmosIndex -ne $oldProfile.CmosIndex -or
       $newProfile.CmosMask -ne $oldProfile.CmosMask -or
       [BitConverter]::ToString($newProfile.Profiles[0].Table) -ne [BitConverter]::ToString($oldProfile.Profiles[0].Table)){
        throw 'Edit changed the ROMSIP selector or profile'
    }
    $updated=[NF2BiosTool.Core.SetupScreen]::Load($reopened.SystemModule.GetData(),
        ($reopened.Modules|Where-Object TypeId -eq 0x4029).GetData(),$ext,[NF2BiosTool.Core.TweaksMenu]::PageModuleOf($reopened))
    $entry=$updated.Items|Where-Object {$_.Extension -ne $null -and $_.Name.Trim() -eq $edit.Name}|Select-Object -First 1
    if(!$entry){throw 'Extension rename missing'}
    Test-Bytes ([NF2BiosTool.Core.TweakSet]::ReadExtension($reopened,$entry))
    "PASS $layout"
}
$a=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes("$Folder/an7_19_X1.bin"))
$sys=$a.SystemModule.GetData()
[byte[]]$lang=($a.Modules|Where-Object TypeId -eq 0x4029).GetData()
$ext=($a.Modules|Where-Object TypeId -eq 0x407F).GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
[NF2BiosTool.Core.UpperCmos]::Current=[NF2BiosTool.Core.UpperCmos]::Detect($sys)
$set=& $read 'src/NF2BiosTool/Tests/An7Advanced'
$before=[NF2BiosTool.Core.LiveValues]::Detect($sys,$lang,$ext)
$original=[byte[]]$sys.Clone()
foreach($bad in 0x1dec0,0x1df40){
    $blocked=[byte[]]$sys.Clone()
    $blocked[$bad]=$blocked[$bad] -bxor 1
    $text=[byte[]]$lang.Clone()
    $fields=[NF2BiosTool.Core.NftRom]::Parse($a.FindLegacyRomModule().GetData())
    $fields.Fields.AddRange($a.EarlyHookInfo.Fields)
    try{
        $null=$set.ApplyTo($blocked,[ref]$text,$fields,[NF2BiosTool.Core.ApplyMode]::Merge,$ext)
        throw 'Unexpected use of occupied or unverified space'
    }catch{
        if($_.Exception.Message -notmatch 'No room for more items'){throw}
    }
}
$r=[NF2BiosTool.Core.NftRom]::Parse($a.FindLegacyRomModule().GetData())
$r.Fields.AddRange($a.EarlyHookInfo.Fields)
$null=$set.ApplyTo($sys,[ref]$lang,$r,[NF2BiosTool.Core.ApplyMode]::Merge,$ext)
$log=$a.CommitTweaks($set,$sys,$lang,$ext,$r)
$e=[NF2BiosTool.Core.AwardBios]::Load($a.Build($null))
$l=($e.Modules|Where-Object TypeId -eq 0x4029).GetData()
$s=$e.SystemModule.GetData()
$live=[NF2BiosTool.Core.LiveValues]::Detect($s,$l,$ext)
$rows=[NF2BiosTool.Core.AwardSetup]::Parse($s,$l).Items|Where-Object Name -match '^ROMSIP ..h$'
if($rows.Count -ne 15){throw 'Native rows missing'}
$rr=[NF2BiosTool.Core.NftRom]::Parse($e.FindLegacyRomModule().GetData())
$rr.Fields.AddRange($e.EarlyHookInfo.Fields)
if($Emulate){
    [Convert]::ToBase64String($s) | py "$root/src/NF2BiosTool/Tests/test_award_live.py" --split $live.Dispatch $live.PutsFar $live.Lines.Count
    if($LASTEXITCODE){throw 'Split handler emulation failed'}
}
Test-Selector $e
$after=$e.ExportTweaks("test",$rr)
Test-Bytes $after
if($after.Settings.Count -ne 54 -or $set.Settings.Count -ne 54){throw 'Expected all 54 settings'}
foreach($entry in $set.Settings){
    $match=@($after.Settings|Where-Object {$_.Item.Name -eq $entry.Item.Name})
    if($match.Count -ne 1 -or $match[0].Item.CmosIndex -ne $entry.Item.CmosIndex -or
       $match[0].Item.CmosMask -ne $entry.Item.CmosMask){throw "Missing or moved $($entry.Item.Name)"}
}
if($live.Dispatch -lt 0 -or $live.Lines.Count -ne 45 -or $live.Links.Count -ne 1 -or
   $live.Links[0].Children.Count -ne 15 -or $e.RomsipProfilesInfo.Profiles.Count -ne 1 -or
   [NF2BiosTool.Core.LiveValues]::InlineTargets($s).Count -ne 45){throw 'Missing native display, link or profile'}
foreach($line in $before.Lines){
    if($line.After -notin $live.Lines.After){throw "Lost existing display $($line.Label)"}
}
$warning=$log|Where-Object {$_ -like 'Current Values limit*'}
foreach($row in $rows){
    $def=[NF2BiosTool.Core.TweaksMenu]::ReadItem($s,$l,$row.Offset)
    $line=$live.Lines|Where-Object After -eq $row.Offset
    if(!$def.KeyInHex -or ($row.Flags -shr 8) -ne 7 -or ($line -and !$line.Hex)){throw "Native hex failed $($row.Name)"}
    if(!$line -and (!$warning -or !$warning.Contains($row.Name.Trim()))){throw "Unreported missing display $($row.Name)"}
}
if([BitConverter]::ToString($s,0x1ddf0,0xd2) -ne [BitConverter]::ToString($original,0x1ddf0,0xd2)){throw 'PCI routing data changed'}
$null=$set.ApplyTo($s,[ref]$l,$rr,[NF2BiosTool.Core.ApplyMode]::Merge,$ext)
$null=$e.CommitTweaks($set,$s,$l,$ext,$rr)
$again=[NF2BiosTool.Core.AwardBios]::Load($e.Build($null))
$s=$again.SystemModule.GetData()
[byte[]]$l=($again.Modules|Where-Object TypeId -eq 0x4029).GetData()
if([NF2BiosTool.Core.LiveValues]::Detect($s,$l,$ext).Lines.Count -ne 45){throw 'Repeated merge failed'}
$null=[NF2BiosTool.Core.LiveValues]::Apply($s,[ref]$l,$ext,19,[NF2BiosTool.Core.LiveLine[]]@())
if([BitConverter]::ToString($s,0x1dec2,0x13e) -ne [BitConverter]::ToString($original,0x1dec2,0x13e)){throw 'Stale dispatcher'}
'PASS native X1 merge, 54 settings, 45 Current Values, repeated import and removal'

$prior=[IO.File]::ReadAllBytes("$Folder/an7_19_X1_EX_mod.bin")
$legacy=[NF2BiosTool.Core.AwardBios]::Load($prior)
$sys=$legacy.SystemModule.GetData()
$lang=($legacy.Modules|Where-Object TypeId -eq 0x4029).GetData()
$ext=($legacy.Modules|Where-Object TypeId -eq 0x407F).GetData()
$pg=[NF2BiosTool.Core.TweaksMenu]::PageModuleOf($legacy)
$map=[NF2BiosTool.Core.AwardSetup]::ParseCmos($sys,$lang,$pg)
if(!$map.Bits[0x47,7].BoardReserved -or $map.Bits[0x47,7].State -ne 'Shared'){throw 'Missing legacy conflict'}
$screen=[NF2BiosTool.Core.SetupScreen]::Load($sys,$lang,$ext,$pg)
$launcher=$screen.Items|Where-Object Extension -ne $null|Select-Object -First 1
$edit=[NF2BiosTool.Core.TweakSet]::ReadExtension($legacy,$launcher)
$built=[NF2BiosTool.Core.ExtensionLab]::Validate($prior,$edit,-1,$template,0)
Test-Selector ([NF2BiosTool.Core.AwardBios]::Load($built.Image))
'PASS legacy extension selector migration'
