# Invoked by Profiles.ps1 after loading the release assembly. No firmware files are written.
function New-ReviewSet($name,$mask) {
    $t = [NF2BiosTool.Core.TweakSet]::new()
    $t.Name = 'Tweaks'
    $r = [NF2BiosTool.Core.TweakSetting]::new()
    $r.Item.Name = $name
    $r.Item.CmosMask = $mask
    if ($mask) {
        $r.Item.CmosIndex = 0x70
        $r.Item.Options.Add('Auto')
        $r.Item.Options.Add('On')
    }
    $t.Settings.Add($r)
    return $t
}

function Test-EditorSafety {
    $cpu = [NF2BiosTool.Core.X86Cpu]::new(0x110000)
    $cpu.Load(0,0,[byte[]]@(0x66,0xF7,0xF9)) # IDIV ECX
    $cpu.R[2] = [uint32]2147483648
    $cpu.R[1] = [uint32]::MaxValue
    Assert-Rejected { $cpu.Step() } 'quotient overflow'

    $t = New-ReviewSet 'Old Heading' 0
    $u = New-ReviewSet 'New Heading' 0
    $m = $t.WithExtensionSet($u,'',[NF2BiosTool.Core.ApplyMode]::Merge)
    Assert-Condition ($m.Settings.Count -eq 2 -and $m.Settings[0].Item.Name -eq 'Old Heading') 'Lost label on merge'
    $t = New-ReviewSet 'Parent' 1
    $c = (New-ReviewSet 'Child' 2).Settings[0]
    $c.DependsOn = 'Parent'
    $c.ExtensionPage = 'Other'
    $t.Settings.Add($c)
    $t.PrepareTabs()
    Assert-Condition ($c.DependsOnPage -eq 'Main') 'Lost cross-page dependency'
    $dup = (New-ReviewSet 'Parent' 4).Settings[0]
    $dup.ExtensionPage = 'Other'
    $t.Settings.Add($dup)
    $selection = [NF2BiosTool.Core.TweakSetting[]]@($t.Settings[0])
    Assert-Rejected { $t.MoveSettings($selection,'Other') } 'duplicate'
    Assert-Condition ($c.DependsOnPage -eq 'Main') 'Failed move modified child'
    $t.RemoveExtensionPage('Main')
    Assert-Condition ($null -eq $c.DependsOn) 'Orphaned child after deleting page'
    $c.DependsOn = 'Parent'
    $c.DependsOnPage = 'Other'
    $t.RemoveSettings([NF2BiosTool.Core.TweakSetting[]]@($dup))
    Assert-Condition ($null -eq $c.DependsOn) 'Orphaned child after deleting setting'
}

function Test-AwardSafety($raw) {
    $bios = [NF2BiosTool.Core.AwardBios]::Load($raw)
    $sys = $bios.SystemModule.GetData().Clone()
    [Text.Encoding]::ASCII.GetBytes('$RSP').CopyTo($sys,0xFFC0)
    Assert-Condition (![NF2BiosTool.Core.RomsipProfiles]::Detect($sys,$raw).InvalidHook) 'Stray marker blocked saving'

    $t = New-ReviewSet 'Mode' 3
    $t.Settings[0].Item.Options.Add('Third')
    $other = (New-ReviewSet 'Other' 1).Settings[0]
    $other.Item.CmosIndex = 0x71
    $t.Settings.Add($other)
    foreach ($mode in 'ShowOnly','Hidden','HideOption','Normal') {
        $t.Settings[0].Status = $null
        $t.Settings[0].HiddenOptions = $null
        if ($mode -in 'ShowOnly','Hidden') { $t.Settings[0].Status = [NF2BiosTool.Core.TweaksMenu+ItemStatus]$mode }
        if ($mode -eq 'HideOption') { $t.Settings[0].HiddenOptions = [bool[]]@($false,$true,$false) }
        $x = [NF2BiosTool.Core.ExtensionLab]::Validate($raw,$t,-1,$template,0)
    }
    $a = [NF2BiosTool.Core.AwardBios]::Load($x.Image)
    $pm = $a.Modules | Where-Object TypeId -eq 0x40B6
    Assert-Condition ($null -ne $pm) 'Expected a separate extension module'
    Assert-Rejected { $a.RemoveModule($pm) } 'page module'
    Assert-Rejected { $a.ReplaceModule($pm,[byte[]]@(1,2),'other.bin') } 'page module'
    $null = $a.Build($null)
    $null = $bios.AddModule('OEM.BIN',0x40B6,[byte[]]@(1,2,3,4))
    Assert-Rejected { [NF2BiosTool.Core.ExtensionLab]::Validate($bios.Build($null),$t,-1,$template,0) } 'occupied'

    $other.Item.Name = 'Command Rate'
    $other.Item.Options[1] = '2T'
    $other.DependsOn = 'Mode'
    $other.DependsValue = 1
    $linked = [NF2BiosTool.Core.ExtensionLab]::Validate($raw,$t,-1,$template,0)
    Assert-Condition ([NF2BiosTool.Core.AwardBios]::Load($linked.Image).CommandRateHookInfo.State -ne 'Applied') 'Parent link automatically installed Command Rate'

    if ($file.StartsWith('abit/')) {
        $dependent = [NF2BiosTool.Core.AwardBios]::Load($linked.Image)
        $null = $dependent.ReplaceBpl([NF2BiosTool.Core.BplCpc]::ConvertToOff($dependent.GetBpl()))
        $screen = Get-TestScreen $dependent
        $captured = [NF2BiosTool.Core.TweakSet]::ReadExtension($dependent, ($screen.Items | Where-Object Extension -ne $null | Select-Object -First 1))
        $child = $captured.Settings[1].Item
        $null = $dependent.SetCommandRateHook($true,$child.CmosIndex,$child.CmosMask)
        $again = [NF2BiosTool.Core.AwardBios]::Load($dependent.Build($null))
        Assert-Condition ($again.CommandRateHookInfo.Sites[0].Conditions.Gates.Count -eq 1) 'Extension Command Rate parent lost'
        $captured.Settings[1].DependsValue = 2
        $edited = [NF2BiosTool.Core.ExtensionLab]::Validate($again.Build($null),$captured,-1,$template,0)
        $updated = [NF2BiosTool.Core.AwardBios]::Load($edited.Image)
        Assert-Condition ($updated.CommandRateHookInfo.Sites[0].Conditions.Gates[0].Value -eq 2) 'Stale Command Rate dependency after extension edit'
    }

    $f = [NF2BiosTool.Core.NftField]::new()
    $f.CmosIndex = 0x70
    $f.CmosMask = 1
    $action = [NF2BiosTool.Core.NftAction]::new()
    $action.PciAddress = [NF2BiosTool.Core.NftAction]::MakeAddress(0,0,1,0x84)
    $action.WriteMask = $action.Multiplier = 1
    $f.Actions.Add($action)
    $g = [NF2BiosTool.Core.NftGate]::new()
    $g.ParentIndex = 0x90
    $g.ParentMask = 1
    $f.Gates.Add($g)
    $fields = [Collections.Generic.List[NF2BiosTool.Core.NftField]]::new()
    $fields.Add($f)
    $a = [NF2BiosTool.Core.AwardBios]::Load($raw)
    Assert-Rejected { $a.SetEarlyWrites($fields) } 'upper CMOS parent'
    $rom = [NF2BiosTool.Core.NftRom]::Parse($template)
    $rom.Fields.Clear()
    $rom.Fields.Add($f)
    Assert-Rejected { $a.InstallIsa($a.FreeIsaSlot,$rom.Build(),'bad.bin',$false) } 'upper CMOS parent'
}

function Test-NativeDependency($image,$item) {
    $bios = [NF2BiosTool.Core.AwardBios]::Load($image.Build($null))
    $screen = Get-TestScreen $bios
    $child = $screen.Items | Where-Object { $_.Page -eq $item.Page -and $_.Offset -ne $item.Offset -and !$_.IsEntry -and $_.Mask } | Select-Object -First 1
    Assert-Condition ($null -ne $child) 'Missing native child'
    $sys = $bios.SystemModule.GetData()
    $lm = $bios.Modules | Where-Object TypeId -eq 0x4029
    $lang = $lm.GetData()
    $ext = ($bios.Modules | Where-Object TypeId -eq 0x407F).GetData()
    $link = [NF2BiosTool.Core.ItemLink]::new()
    $link.Parent = $item.Offset
    $link.Children.Add($child.Offset)
    $link.Kind = [NF2BiosTool.Core.LinkKind]::EnableWhenEqual
    $link.Value = 1
    $links = [NF2BiosTool.Core.LiveValues]::Detect($sys,$lang,$ext).Links
    $links.Add($link)
    $null = [NF2BiosTool.Core.LiveValues]::SetLinks($sys,[ref]$lang,$ext,$links)
    $bios.ReplaceModule($bios.SystemModule,$sys,$null)
    $bios.ReplaceModule($lm,$lang,$null)
    $choices = $bios.RomsipProfilesInfo.Profiles
    $choices.Reverse()
    $api = [NF2BiosTool.Core.RomsipSelector]
    $reordered = $api::Apply($bios,$choices,$item.CmosIndex,$item.Mask,$template,$log)
    $updated = (Get-TestScreen $reordered).Links | Where-Object { $_.Parent -eq $item.Offset -and !$_.Stock }
    Assert-Condition ($updated.Value -eq 2) 'Native profile dependency lost'
    Assert-Rejected { $api::Apply($reordered,$null,0,0,$template,$log) } 'dependency'
}
