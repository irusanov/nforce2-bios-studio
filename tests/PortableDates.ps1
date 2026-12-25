param([string]$BoardRoot='F:\[OC]\Mainboards\s.A')
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
function Get-Fields($bios){
    $ext=($bios.Modules|Where-Object TypeId -eq 0x407F).GetData()
    $values=@{}
    foreach($field in [NF2BiosTool.Core.BiosInfo]::Read($bios.SystemModule.GetData(),$ext)){$values[$field.Key]=$field.Value}
    return $values
}
$settings=[NF2BiosTool.Core.BiosInfo].Assembly.GetType('NF2BiosTool.StudioSettings')
$folder=[IO.Directory]::CreateTempSubdirectory()
try{
    $s=[Activator]::CreateInstance($settings,(,$folder.FullName))
    $s.Load()
    if($s.AutoUpdateDates){throw 'Should start disabled'}
    $s.SetAutoUpdateDates($true)
    $s=[Activator]::CreateInstance($settings,(,$folder.FullName))
    $s.Load()
    if(!$s.AutoUpdateDates){throw 'Preference missing'}
    $s.SetAutoUpdateDates($false)
    $s.Load()
    if($s.AutoUpdateDates){throw 'Disable failed'}
}finally{
    [IO.File]::Delete((Join-Path $folder.FullName 'settings.xml'))
    $folder.Delete()
}
foreach($file in @('abit/nf7_rev2.0/bios/official/nf7d27/NF7D_27.BIN','msi/beta/W6570NMS.B72','msi/beta/B72c/W6570NMS.B72','msi/K7N2 Delta2/digitalbath/Delta2_B72_ED55_3_B5.BIN','asus/a7n8x-e_deluxe/digitalbath/A7N8X-E_ED55_A6/A7N8X-E_ED55_A6.BIN')){
 $z=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes("$BoardRoot/$file"))
 $before=Get-Fields $z
 $method=$z.GetType().GetMethod('BuildForSave',[Reflection.BindingFlags]'Instance,NonPublic')
 $output=$method.Invoke($z,@($null,[datetime]::new(2028,2,29)))
 $saved=[NF2BiosTool.Core.AwardBios]::Load($output)
 $after=Get-Fields $saved
 $src=$z.SystemModule.GetData()
 $dst=$saved.SystemModule.GetData()
 $id=[NF2BiosTool.Core.BiosInfo]::Read($src,$null)|Where-Object Key -eq id
 for($i=$id.Offset+10;$i -lt $id.Offset+$id.MaxLength;$i++){
    if($src[$i] -ne $dst[$i]){throw "OEM ID changed at $i"}
 }
 $unchanged=Get-Fields ([NF2BiosTool.Core.AwardBios]::Load($method.Invoke($z,@($null,$null))))
 foreach($key in $before.Keys){
    $expected=switch($key){
        'year' {'2028'}
        'date' {'02/29/28'}
        'id' {'02/29/2028'+$before.id.Substring(10)}
        default {$before[$key]}
    }
    if($after[$key] -ne $expected -or $before[$key] -ne $unchanged[$key]){throw "$file $key expected $expected got $($after[$key])"}
 }
 "PASS $file $($after.date) $($after.id) $($after.year)"
}