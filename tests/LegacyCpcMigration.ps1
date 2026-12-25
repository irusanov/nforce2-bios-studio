param([string]$Image='F:\[OC]\Mainboards\s.A\abit\an7\official\an719\an7_19_X1.bin')
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
$raw=[IO.File]::ReadAllBytes($Image)
$api=[NF2BiosTool.Core.AwardBios]
$a=$api::Load($raw)
$old=$a.CommandRateHookInfo
if($old.State -ne 'Applied' -or $old.TwoTFirst){throw 'Requires a legacy 1T-first hook'}
$on=$a.GetBpl()
foreach($mode in 'convert','320'){
    $data=if($mode -eq 'convert'){[NF2BiosTool.Core.BplCpc]::ConvertToOff($on)}else{[IO.File]::ReadAllBytes("$root/Library/BPL/BPL320-cpc-off.bpl")}
    foreach($upgrade in $true,$false){
        $bios=$api::Load($raw)
        $reason=''
        if(!$bios.CanSelectBpl($data,[ref]$reason) -or !$bios.NeedsHookChange($data) -or $bios.CheckBpl($data,[ref]$reason)){throw "Offer failed $reason"}
        $null=$bios.ChangeBplAndHook($data,$true,$upgrade)
        $check=$api::Load($bios.Build($null))
        $cr=$check.CommandRateHookInfo
        if($upgrade -and ($cr.State -ne 'Applied' -or !$cr.TwoTFirst -or $cr.CmosIndex -ne $old.CmosIndex -or $cr.CmosBit -ne $old.CmosBit)){throw 'Upgrade failed'}
        if(!$upgrade -and $cr.State -ne 'Ready'){throw 'Disconnect failed'}
        if($check.EarlyHookInfo.Fields.Count -ne $a.EarlyHookInfo.Fields.Count){throw 'Early writes changed'}
        if($upgrade){
            $failed=$false
            try{$null=$check.ChangeBplAndHook($on,$true,$true)}catch{$failed=$true}
            if(!$failed -or !$check.CommandRateHookInfo.TwoTFirst -or $check.CommandRateHookInfo.State -ne 'Applied'){throw 'Failed migration changed image'}
            $null=$check.ChangeBplAndHook($on,$true,$false)
            if($api::Load($check.Build($null)).CommandRateHookInfo.State -ne 'Ready'){throw 'Reverse switch failed'}
        }
        "PASS $mode upgrade=$upgrade"
    }
}