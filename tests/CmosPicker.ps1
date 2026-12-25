param([string]$BoardRoot='F:\[OC]\Mainboards\s.A')
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)

foreach($file in @('abit/an7/official/an719/an7_19_X1.bin','abit/nf7_rev2.0/bios/official/nf7d27/NF7D_27.BIN','msi/beta/W6570NMS.B72','msi/beta/B72c/W6570NMS.B72','msi/K7N2 Delta2/digitalbath/Delta2_B72_ED55_3_B5.BIN','asus/a7n8x-e_deluxe/digitalbath/A7N8X-E_ED55_A6/A7N8X-E_ED55_A6.BIN')){
 $z=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes("$BoardRoot/$file"))
 $sys=$z.SystemModule.GetData()
 $lang=($z.Modules|Where-Object TypeId -eq 0x4029).GetData()
 $ext=($z.Modules|Where-Object TypeId -eq 0x407F).GetData()
 [NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
 $map=[NF2BiosTool.Core.AwardSetup]::Parse($sys,$lang)
 if(!$map.Upper.Applied){
    if(@($map.FreeRuns(2,$true,-1,$null)).Count){throw "Disabled bank offered $file"}
    $used=[int[]]@($map.Items|Where-Object {$_.CmosIndex -ge 128 -and $_.CmosIndex -lt 240 -and $_.CmosMask}|ForEach-Object {$_.CmosIndex})
    $null=[NF2BiosTool.Core.UpperCmos]::Apply($sys,$used)
    $map=[NF2BiosTool.Core.AwardSetup]::Parse($sys,$lang)
 }
 if(!$map.Upper.Applied){throw "Missing upper CMOS $file"}
 $all=@($map.FreeRuns(2,$true,-1,$null))
 if(!$all.Count){throw "No upper candidates $file"}
 if(($all.Item1|Sort-Object -Unique).Count -gt 1 -and $all[0].Item1 -eq $all[1].Item1){throw 'Repeated byte'}
 $pending=[Collections.Generic.List[NF2BiosTool.Core.TweakSetting]]::new()
 $item=[NF2BiosTool.Core.TweakSetting]::new()
 $item.Item.CmosIndex=$all[0].Item1
 $item.Item.CmosMask=$all[0].Item2
 $pending.Add($item)
 foreach($count in 2,3,16,17,256,257){
    foreach($upper in $true,$false){
        foreach($pair in $map.FreeRuns($count,$upper,-1,$pending)){
            $idx=$pair.Item1
            $mask=$pair.Item2
            if($upper -ne $map.Upper.CanAllocate($idx)){throw "Wrong bank $file"}
            if(($map.MaskOf($idx,'Free') -band $mask) -ne $mask){throw 'Reserved bits offered'}
            if($idx -eq $item.Item.CmosIndex -and ($mask -band $item.Item.CmosMask)){throw 'Pending collision'}
            while(!($mask -band 1)){$mask=$mask -shr 1}
            if($mask -lt ($count-1) -or ($mask -shr 1) -ge ($count-1) -or ($mask -band ($mask+1))){throw 'Wrong mask'}
        }
    }
 }
 "PASS $file $($all.Count) available upper bits"
}