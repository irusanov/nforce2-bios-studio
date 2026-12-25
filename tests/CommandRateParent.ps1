param([string]$Image="$PSScriptRoot/../../AN7-diagnostics/AN7_X1_T3.bin")
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
[NF2BiosTool.Core.AwardBios]::TableRomTemplate=[IO.File]::ReadAllBytes((Resolve-Path "$root/Library/ROM/NF2_OROM_v2.0_table.bin").Path)
$mod=[IO.File]::ReadAllBytes($Image)
$a=[NF2BiosTool.Core.AwardBios]::Load($mod)
$null=$a.SetCommandRateHook($false,64,4)
if(!$a.CommandRateHookInfo.TwoTFirst){$null=$a.ReplaceBpl([NF2BiosTool.Core.BplCpc]::ConvertToOff($a.GetBpl()))}
$null=$a.SetCommandRateHook($true,64,4)
$sys=$a.SystemModule.GetData()
$ext=($a.Modules|Where-Object TypeId -eq 0x407F).GetData()
[byte[]]$lang=($a.Modules|Where-Object TypeId -eq 0x4029).GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
[NF2BiosTool.Core.UpperCmos]::Current=[NF2BiosTool.Core.UpperCmos]::Detect($sys)
$li=[NF2BiosTool.Core.LiveValues]::Detect($sys,$lang,$ext)
$items=[NF2BiosTool.Core.AwardSetup]::Parse($sys,$lang).Items
$link=[NF2BiosTool.Core.ItemLink]::new()
$link.Parent=($items|Where-Object Name -eq 'Super Bypass').Offset
$link.Children.Add(($items|Where-Object Name -eq 'Command Rate').Offset)
$link.Kind='EnableWhenEqual'
$link.Value=1
$li.Links.Add($link)
$null=[NF2BiosTool.Core.LiveValues]::SetLinks($sys,[ref]$lang,$ext,$li.Links)
$a.ReplaceModule($a.SystemModule,$sys,$null)
$a.ReplaceModule(($a.Modules|Where-Object TypeId -eq 0x4029),$lang,$null)
$null=$a.SyncSubItemGates()
$out=$a.Build($null)
$a=[NF2BiosTool.Core.AwardBios]::Load($out)
if($a.CommandRateHookInfo.Sites[0].Conditions.Gates.Count -ne 1){throw 'Missing parent'}
if($a.SyncSubItemGates().Count){throw 'Gate not stable'}
$busType=$a.CommandRateHookInfo.GetType().DeclaringType.GetNestedType('CheckBus','NonPublic')
foreach($site in $a.CommandRateHookInfo.Sites){
 $i=$site.Stub
 foreach($case in '2T','disabled','2T','Auto','invalid'){
  $bus=[Activator]::CreateInstance($busType,$true)
  $bus.Cmos=[byte[]]::new(256)
  if($case -ne 'Auto'){$bus.Cmos[64]=4}
  if($case -ne 'disabled'){$bus.Cmos[68]=64}
  if($case -ne 'invalid'){$bus.Cmos[124]=$bus.Cmos[64]+$bus.Cmos[68]}
  $saved=$bus.Cmos.Clone()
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
  if(![Linq.Enumerable]::SequenceEqual($saved,$bus.Cmos)){throw "CMOS changed"}
  "$i $case verified"
 }
}

$null=$a.SetCommandRateHook($false,64,4)
$null=$a.SetCommandRateHook($true,64,4)
if(![Linq.Enumerable]::SequenceEqual($out,$a.Build($null))){throw 'Reinstall changed gated BIOS'}
