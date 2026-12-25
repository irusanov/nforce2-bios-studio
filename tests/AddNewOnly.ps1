param([string]$Studio,[string]$Image,[string]$SetFile)
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path $Studio))
$doc=[NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes((Get-Item -LiteralPath $Image).FullName))
$s=$doc.SystemModule.GetData();$l=($doc.Modules|Where-Object TypeId -eq 0x4029).GetData();$e=($doc.Modules|Where-Object TypeId -eq 0x407f).GetData()
[NF2BiosTool.Core.LayoutFormat]::Current=[NF2BiosTool.Core.LayoutFormat]::FromAwardext($e)
[NF2BiosTool.Core.TweaksMenu]::SelectedPage=20
$set=[NF2BiosTool.Core.TweakSet]::FromXml([IO.File]::ReadAllText((Resolve-Path $SetFile)))
$xml=$set.ToXml()
$set.KeepNewOnPage($s,$l)
if ($set.Settings.Count -ne 1 -or $set.Settings[0].Item.Name -ne 'ROMSIP 6Bh'){throw 'Wrong filtered set'}
$setup=[NF2BiosTool.Core.AwardSetup]::Parse($s,$l)
[NF2BiosTool.Core.UpperCmos]::Current=$setup.Upper
$set.MoveClashing($setup,{param($i) $false})
$set.ApplyTo($s,[ref]$l,[NF2BiosTool.Core.NftRom]::new(),[NF2BiosTool.Core.ApplyMode]::Add,$e)
$again=[NF2BiosTool.Core.TweakSet]::FromXml($xml)
$again.KeepNewOnPage($s,$l)
if ($again.Settings.Count){throw 'Repeat added settings'}
$incoming=[NF2BiosTool.Core.TweakSet]::FromXml($xml)
$existing=[NF2BiosTool.Core.TweakSet]::FromXml($xml)
$existing.Settings.RemoveAt(1)
$existing.Settings[0].Item.Name='romsip 48H'
$incoming.Settings[1].DependsOn='ROMSIP 48h'
$incoming.Settings[1].DependsOnIndex=0
$incoming.Settings.Add($incoming.Settings[1])
$before=$existing.ToXml()
$incoming.KeepNewInExtension($existing,'')
if ($incoming.Settings.Count -ne 1 -or $incoming.Settings[0].DependsOn -cne 'romsip 48H' -or
    $null -ne $incoming.Settings[0].DependsOnIndex){throw 'Duplicate or lost parent'}
$combined=$existing.WithExtensionSet($incoming,'',[NF2BiosTool.Core.ApplyMode]::Add)
if ($combined.Settings.Count -ne 15 -or $before -cne $existing.ToXml()){throw 'Changed existing settings'}
$other=[NF2BiosTool.Core.TweakSet]::FromXml($xml)
$other.KeepNewInExtension($combined,'Child')
if ($other.Settings.Count -ne 15){throw 'Filtered across pages'}
'PASS native repeat, extension duplicates, parent and page scope'
