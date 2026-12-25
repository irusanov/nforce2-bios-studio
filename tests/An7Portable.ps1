param([string]$Image='F:\[OC]\Mainboards\s.A\abit\an7\official\an719\an7_19_X1.bin')
$ErrorActionPreference='Stop'
$root="$PSScriptRoot/.."
$null=[Reflection.Assembly]::LoadFrom((Resolve-Path "$root/src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe").Path)
[NF2BiosTool.Core.AwardBios]::TableRomTemplate=[IO.File]::ReadAllBytes((Resolve-Path "$root/Library/ROM/NF2_OROM_v2.0_table.bin").Path)
$mod=[IO.File]::ReadAllBytes($Image)
$a=[NF2BiosTool.Core.AwardBios]::Load($mod)
$sys=$a.SystemModule.GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext(($a.Modules|Where-Object Name -eq 'awardext.rom').GetData())
$ext=($a.Modules|Where-Object TypeId -eq 0x407F).GetData()
[byte[]]$lang=($a.Modules|Where-Object TypeId -eq 0x4029).GetData()
 [NF2BiosTool.Core.UpperCmos]::Current=[NF2BiosTool.Core.UpperCmos]::Detect($sys)
$rom=[NF2BiosTool.Core.NftRom]::Parse($a.FindLegacyRomModule().GetData())
$rom.Fields.AddRange($a.EarlyHookInfo.Fields)
$set=$a.ExportTweaks('AN7 X1',$rom)
$xml=$set.ToXml()
$set=[NF2BiosTool.Core.TweakSet]::FromXml($xml)
function Check($ok,$msg){if(!$ok){throw $msg}}
Check ($set.Settings.Count -eq 31 -and @($set.Settings|Where-Object CurrentInline).Count -eq 28) 'Display export'
Check ($a.IsaModules.Count -eq 0 -and $a.FreeIsaSlot -eq 0x40a4) 'Ghost slot'
Check ([Linq.Enumerable]::SequenceEqual($mod,$a.Build($null))) 'Unchanged build'
$d=[NF2BiosTool.Core.AwardBios]::Load($mod)
$null=$d.RemoveRomsipProfiles()
$null=$d.SetCommandRateHook($false,0x40,4)
$null=$d.SetEarlyWrites([NF2BiosTool.Core.NftField[]]@())
$sys=$d.SystemModule.GetData()
$null=[NF2BiosTool.Core.LiveValues]::Apply($sys,[ref]$lang,$ext,19,[Collections.Generic.List[NF2BiosTool.Core.LiveLine]]::new())
$d.ReplaceModule($d.SystemModule,$sys,$null)
$d.ReplaceModule(($d.Modules|Where-Object TypeId -eq 0x4029),$lang,$null)
$r=[NF2BiosTool.Core.NftRom]::Parse($d.FindLegacyRomModule().GetData())
$null=$set.ApplyTo($sys,[ref]$lang,$r,[NF2BiosTool.Core.ApplyMode]::Merge,$ext)
$null=$d.CommitTweaks($set,$sys,$lang,$ext,$r)
$e=[NF2BiosTool.Core.AwardBios]::Load($d.Build($null))
$live=[NF2BiosTool.Core.LiveValues]::Detect($e.SystemModule.GetData(),($e.Modules|Where-Object TypeId -eq 0x4029).GetData(),$ext)
Check ($live.Lines.Count -eq 28 -and $e.EarlyHookInfo.Fields.Count -eq 28) 'Missing readouts or early writes'
Check ($e.CommandRateHookInfo.State -eq 'Ready') 'Command Rate silently reconnected'
$rp=$e.RomsipProfilesInfo
Check ($rp.CmosIndex -eq 71 -and $rp.CmosMask -eq 128 -and [Linq.Enumerable]::SequenceEqual($a.RomsipProfilesInfo.Profiles[0].Table,$rp.Profiles[0].Table)) 'Profile or binding'
'Portable passed'
$late=$set.Settings|Where-Object {$_.Item.Name -eq 'Super Bypass'}
$late.Early=$false
$sys=$e.SystemModule.GetData()
[byte[]]$lang=($e.Modules|Where-Object TypeId -eq 0x4029).GetData()
$r=[NF2BiosTool.Core.NftRom]::Parse($e.FindLegacyRomModule().GetData())
$r.Fields.AddRange($e.EarlyHookInfo.Fields)
$null=$set.ApplyTo($sys,[ref]$lang,$r,[NF2BiosTool.Core.ApplyMode]::Merge,$ext)
$null=$e.CommitTweaks($set,$sys,$lang,$ext,$r)
$e.LateWritesAsOptionRom=$true
$f=[NF2BiosTool.Core.AwardBios]::Load($e.Build($null))
Check ($f.IsaModules.Count -eq 1) 'Forced ISA fallback'
$e.LateWritesAsOptionRom=$false
$dummy=[byte[]]::new(512)
$dummy[0]=0x55
$dummy[1]=0xaa
$dummy[2]=1
$dummy[3]=0xcb
$dummy[511]=0x35
foreach($slot in 0x40a4,0x40a5,0x40a6){$null=$e.InstallIsa($slot,$dummy,"test$slot.bin")}
$f=[NF2BiosTool.Core.AwardBios]::Load($e.Build($null))
Check ($f.IsaModules.Count -eq 3 -and $f.LateHookInfo.Fields.Count -eq 1 -and $f.EarlyHookInfo.Fields.Count -eq 27) 'Three slots plus both hooks'
$e.LateWritesAsOptionRom=$true
$failed=$false
try{$null=$e.Build($null)}catch{$failed=$_.Exception.Message -match 'slot'}
Check $failed 'Fallback must refuse to overwrite unrelated ISA ROMs'
'Fallback passed'
