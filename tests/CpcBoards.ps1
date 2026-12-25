param([string]$BoardRoot='F:\[OC]\Mainboards\s.A')
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
$off=[IO.File]::ReadAllBytes("$root/Library/BPL/BPL317-cpc-off.bpl")
foreach($file in @('abit/nf7_rev2.0/bios/official/nf7d27/NF7D_27.BIN','msi/beta/W6570NMS.B72','msi/beta/B72c/W6570NMS.B72','msi/K7N2 Delta2/digitalbath/Delta2_B72_ED55_3_B5.BIN','asus/a7n8x-e_deluxe/digitalbath/A7N8X-E_ED55_A6/A7N8X-E_ED55_A6.BIN')){
 $z=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes("$BoardRoot/$file"))
 $converted=[NF2BiosTool.Core.BplCpc]::ConvertToOff($z.GetBpl())
 if($file.StartsWith('msi/')){
     if($converted){throw "Unexpected NVMM conversion $file"}
     # Exercise an explicitly selected library BPL. This is an offline hook test only.
     $null=$z.ReplaceBpl($off,$true)
 }else{
     if(!$converted){throw "No CPC converter $file"}
     $null=$z.ReplaceBpl($converted)
 }
 $baseline=$z.Build($null)
 $null=$z.SetCommandRateHook($true,0x40,4)
 $e=[NF2BiosTool.Core.AwardBios]::Load($z.Build($null))
 $cr=$e.CommandRateHookInfo
 if($cr.State -ne 'Applied' -or !$cr.TwoTFirst -or $cr.Sites.Count -ne 2){throw "Reopen failed $file"}
 $null=$e.SetCommandRateHook($false,0x40,4)
 if(![Linq.Enumerable]::SequenceEqual($baseline,$e.Build($null))){throw "Removal failed $file"}
 "PASS $file"
}
