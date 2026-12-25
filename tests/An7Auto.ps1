# Run in a fresh PowerShell process after building Release. Firmware inputs stay read-only.
param([string]$Folder='F:\[OC]\Mainboards\s.A\abit\an7\official\an719')
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
[NF2BiosTool.Core.AwardBios]::TableRomTemplate=[IO.File]::ReadAllBytes("$root/Library/ROM/NF2_OROM_v2.0_table.bin")
function Test-Auto($image,$recovery){
    $bios=[NF2BiosTool.Core.AwardBios]::Load($image)
    $sys=$bios.SystemModule.GetData()
    $ext=($bios.Modules|Where-Object TypeId -eq 0x407F).GetData()
    $log=[Collections.Generic.List[string]]::new()
    $err=[NF2BiosTool.Core.RomsipProfiles]::Verify($sys,$ext,$image,$log)
    if($err){throw $err}
    if(!($log -match 'profile value 0 \(was 1\): flagged, slot written, second save clean')){throw 'Missing return to Auto'}
    if($recovery){
        $p=$bios.RomsipProfilesInfo
        $stock=@($bios.GetRomsipTables()|ForEach-Object {[NF2BiosTool.Core.RomsipProfiles]::Hash($_,$p.Kept)})
        for($i=0;$i -lt $p.Profiles.Count;$i++){
            $hash=[NF2BiosTool.Core.RomsipProfiles]::Hash($p.Profiles[$i].Table,$p.Kept)
            $action=if($stock -contains $hash){'Auto accepted BIOS table'}else{'Auto recovery requested'}
            if(!($log -match ("profile value "+($i+1)+" .*: "+$action))){throw "Missing $action for profile $i"}
        }
    }
}
foreach($name in 'X1_N','X1_EX','X1_ED55_EX'){
    $raw=[IO.File]::ReadAllBytes("$Folder/an7_19_$name.bin")
    $bios=[NF2BiosTool.Core.AwardBios]::Load($raw)
    $sys=$bios.SystemModule.GetData()
    $ext=($bios.Modules|Where-Object TypeId -eq 0x407F).GetData()
    [NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
    [NF2BiosTool.Core.UpperCmos]::Current=[NF2BiosTool.Core.UpperCmos]::Detect($sys)
    # AN7 Awardext calls the pre-save handler, then F000:27AC -> E000:A700.
    if([BitConverter]::ToString($ext,0x7238,8) -ne '9A-3E-AC-00-E0-68-AC-27' -or
       [BitConverter]::ToString($sys,0x127ac,3) -ne '68-00-A7' -or
       [BitConverter]::ToString($sys,0xa774,4) -ne 'B5-80-B1-F5'){throw 'Recheck AN7 save order'}
    Test-Auto $raw $false
    $p=$bios.RomsipProfilesInfo
    $null=$bios.SetRomsipProfiles($p.Profiles,$p.CmosIndex,$p.CmosMask,$p.RequiresSelector)
    Test-Auto ($bios.Build($null)) $true
    if($name -eq 'X1_EX'){
        $other=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes("$Folder/an7_19_X1_ED55_EX.bin"))
        $bios.ReplaceRomsip($other.GetRomsipTables())
        Test-Auto ($bios.Build($null)) $true
    }
    "PASS $name existing and regenerated Auto transitions"
}
