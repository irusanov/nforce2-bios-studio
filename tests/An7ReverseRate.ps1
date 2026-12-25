param([string]$Image='F:\[OC]\Mainboards\s.A\abit\an7\official\an719\an7_19_X1.bin')
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
[NF2BiosTool.Core.AwardBios]::TableRomTemplate=[IO.File]::ReadAllBytes((Resolve-Path "$root/Library/ROM/NF2_OROM_v2.0_table.bin").Path)
$mod=[IO.File]::ReadAllBytes($Image)
$a=[NF2BiosTool.Core.AwardBios]::Load($mod)
$out=$mod.Clone()
if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($mod)) -ne '6FB8AB1DDC10B1A1EC307111D49FBA23DA6726CDAFD65A51607613B20D0A457D') { throw 'Unexpected X1' }
$off=[IO.File]::ReadAllBytes((Resolve-Path "$root/Library/BPL/BPL302-cpc-off.bpl").Path)
$off.CopyTo($out,0x70000)
$busType=$a.CommandRateHookInfo.GetType().DeclaringType.GetNestedType('CheckBus','NonPublic')
foreach($site in $a.CommandRateHookInfo.Sites){
 $i=$site.Stub
 $out[$i+40]=12 # checksum mismatch -> 1T body
 $out[$i+51]=0x85 # jnz skip when 2T requested
 ([byte[]]@(0x25,255,255,255,0xdf)).CopyTo($out,$i+54+17)
 foreach($j in 40,61,82,103,124,163){
  $out[$i+54+$j+12]=0
  $out[$i+54+$j+16]=0x2d
 }
 foreach($case in 'Auto','2T','invalid'){
  $bus=[Activator]::CreateInstance($busType,$true)
  $bus.Cmos=[byte[]]::new(256)
  if($case -ne 'Auto'){$bus.Cmos[64]=4}
  if($case -eq '2T'){$bus.Cmos[124]=4}
  $regs=[uint32[]]@(2147484036,2147484056,2147484052)
  $values= [uint32[]]@(0x230f13f2,0x02652200,0x30030200)
  for($k=0;$k -lt 3;$k++){$bus.Pci[$regs[$k]]=$values[$k]}
  $cpu=[NF2BiosTool.Core.X86Cpu]::new()
  $cpu.Bus=$bus
  $cpu.ExitSegment=$cpu.S[1]=if($i -lt 0x70000){0xe000}else{0xf000}
  $cpu.ExitOffset=$site.Next -band 65535
  $base=$i -band 0xf0000
  $plain=[NF2BiosTool.Core.EarlyHook]::Strip($out.Clone())
  $cpu.Load($cpu.ExitSegment,0,[byte[]]$plain[$base..($base+65535)])
  $cpu.Ip=$site.Offset -band 65535
  for($n=0;$n -lt 5000 -and !$cpu.Exited;$n++){$cpu.Step()}
  if(!$cpu.Exited -or $cpu.SI -ne $site.ReturnSi){throw 'Return failed'}
  if($case -ne '2T'){$values=[uint32[]]@(0x030f13f2,0x01541100,0x20030200)}
  elseif($bus.Writes.Count){throw 'Unexpected write'}
  foreach($k in 0..2){if($bus.Pci[$regs[$k]] -ne $values[$k]){throw "Bad register $case $k"}}
  "$i $case verified"
 }
}
$sum=0
for($j=$a.ModuleAreaStart;$j -lt $a.ChecksumOffset;$j++){$sum+=$out[$j]}
$out[$a.ChecksumOffset]=$sum -band 255
$out[$a.ChecksumOffset+1]=$a.GetType().GetMethod('SecondChecksum',[Reflection.BindingFlags]'NonPublic,Instance').Invoke($a,(,$out))
$reopen=[NF2BiosTool.Core.AwardBios]::Load($out)
if(!$reopen.CanSave -or $reopen.ChecksumOffset -ne $a.ChecksumOffset){throw 'Checksum failed'}
if (![Linq.Enumerable]::SequenceEqual($out,$reopen.Build($null))){throw 'Image failed round trip'}
if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($out)) -ne 'F6CD8A95FCE762CFB780CEFBD5AD5176933FF999D3AA1483D79274C178C0D1C5'){throw 'Diagnostic image mismatch'}

$library="$root/Library/BPL"
$api=[NF2BiosTool.Core.BplCpc]
foreach($version in '302','304','317','319','320'){
    $on=[IO.File]::ReadAllBytes("$library/BPL$version-cpc-on.bpl")
    $converted=$api::ConvertToOff($on)
    if(!$converted -or $api::ConvertToOff($converted)){throw "Conversion state $version"}
    if($version -ne '319'){
        $expected=[IO.File]::ReadAllBytes("$library/BPL$version-cpc-off.bpl")
        if(![Linq.Enumerable]::SequenceEqual($converted,$expected)){throw "Wrong conversion $version"}
    }
    for($i=0;$i -lt $on.Length;$i++){if($on[$i] -ne $converted[$i]){$pos=$i;break}}
    $on[$pos+10]=$on[$pos+10] -bxor 1
    if($api::ConvertToOff($on)){throw 'Unknown timing block converted'}
}
if($api::ConvertToOff([IO.File]::ReadAllBytes("$library/nvmm435-cpc-on.bpl"))){throw 'NVMM conversion'}
if($a.CommandRateHookInfo.TwoTFirst){throw 'Legacy detection'}
$null=$a.SetCommandRateHook($false,64,4)
$on=$a.GetBpl()
$null=$a.ReplaceBpl($api::ConvertToOff($on))
$null=$a.SetCommandRateHook($true,64,4)
if(![Linq.Enumerable]::SequenceEqual($a.Build($null),$out)){throw 'Studio did not reproduce the hardware-tested T3 image'}
if(!$reopen.CommandRateHookInfo.TwoTFirst -or $reopen.EarlyHookInfo.State -ne 'Applied'){throw 'T3 detection'}
$reason=''
if($reopen.CheckBpl($on,[ref]$reason)){throw 'Incompatible BPL allowed'}
$null=$reopen.SetCommandRateHook($false,64,4)
if(![Linq.Enumerable]::SequenceEqual($reopen.GetBpl(),$off)){throw 'Disconnect changed BPL'}
$null=$reopen.ReplaceBpl($on)
if($reopen.CommandRateHookInfo.TwoTFirst){throw 'Stale hook direction'}
'PASS BPL conversion, T3 reproduction, removal and BPL compatibility'
