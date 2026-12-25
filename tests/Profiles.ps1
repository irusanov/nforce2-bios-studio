# Build with dotnet build NF2BiosTool.sln -c Release, then run in a fresh PowerShell process.
# All BIOS edits are in memory. The five input files are read only.
param([string]$BoardRoot = 'F:\[OC]\Mainboards\s.A')
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot '../src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe'
$null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $exe).Path)

function Assert-Condition($ok, $reason) {
    if (!$ok) { throw $reason }
}
function Assert-Rejected([scriptblock]$action, $reason) {
    try { $null = & $action } catch {
        if ($_.Exception.GetBaseException().Message -notmatch $reason) { throw }
        return
    }
    throw "Expected rejection matching $reason"
}
function Assert-Frame([byte[]]$code, $bytes, $resume, $cleanup) {
    $cpu = [NF2BiosTool.Core.X86Cpu]::new(0x110000)
    $cpu.R[4] = 0x8000
    $cpu.Load(0, 0, $code)
    $cpu.Step()
    Assert-Condition ($cpu.R[4] -eq (0x8000 - $bytes)) 'CALL frame size'
    $cpu.Step()
    Assert-Condition ($cpu.R[4] -eq (0x8000 + $cleanup) -and $cpu.Ip -eq $resume) 'RET frame'
}
Assert-Frame @(0x66,0xe8,1,0,0,0,0x90,0x66,0xc3) 4 6 0
Assert-Frame @(0x66,0x9a,9,0,0,0,0,0,0x90,0x66,0xca,2,0) 8 8 2
Assert-Frame @(0x66,0xff,0x16,10,0,0x66,0xc2,2,0,0,5,0,0,0) 4 5 2
Assert-Frame @(0x66,0xff,0x1e,8,0,0x66,0xcb,0,5,0,0,0,0,0) 8 5 0
Assert-Frame @(0xe8,1,0,0x90,0xc3) 2 3 0

foreach ($wide in $false,$true) {
    $cpu = [NF2BiosTool.Core.X86Cpu]::new(0x110000)
    $cpu.R[4] = 0x8000
    $cpu.Mem[64] = 0x80
    $prefix = if ($wide) { @(0x66) }
    $cpu.Load(0,0,[byte[]](@($prefix | Where-Object { $_ }) + @(0xCD,0x10)))
    $cpu.Load(0,128,[byte[]](@($prefix | Where-Object { $_ }) + @(0xCF)))
    $cpu.Step()
    Assert-Condition ($cpu.R[4] -eq (0x8000 - 6 * (1 + [int]$wide))) 'INT frame size'
    $cpu.Step()
    Assert-Condition ($cpu.R[4] -eq 0x8000 -and $cpu.Ip -eq (2 + [int]$wide)) 'IRET stack imbalance'
}

$selector = [NF2BiosTool.RomsipProfileField]::new()
$selector.Options.Add('Auto')
$selector.Options.Add('Stock')
$selector.Max = 1
$labels = [Collections.Generic.List[string]]::new()
$labels.Add('Stock')
$labels.Add('Custom')
Assert-Condition ($selector.CheckOptions($labels)) 'Short menu accepted'
$selector.Max = 2
$selector.Options.Add('Custom')
Assert-Condition (!$selector.CheckOptions($labels)) 'Valid menu rejected'
$labels.Reverse()
Assert-Condition ($selector.CheckOptions($labels)) 'Stale menu order accepted'

$template = [IO.File]::ReadAllBytes((Join-Path (Split-Path $exe) 'Library/ROM/NF2_OROM_v2.0_table.bin'))
. "$PSScriptRoot/AwardSafety.ps1"
Test-EditorSafety

function Get-TestScreen($image) {
    $lang = ($image.Modules | Where-Object TypeId -eq 0x4029).GetData()
    $ext = ($image.Modules | Where-Object TypeId -eq 0x407F).GetData()
    $screen = [NF2BiosTool.Core.SetupScreen]::Load($image.SystemModule.GetData(), $lang, $ext,
        [NF2BiosTool.Core.TweaksMenu]::PageModuleOf($image))
    return $screen
}

function Get-Selector($image, $name='ROMSIP Profile') {
    $screen = Get-TestScreen $image
    foreach ($item in $screen.Items) {
        foreach ($control in $item.Controls()) {
            if ($control.Name -eq $name) { return $control }
        }
    }
    throw 'Selector missing'
}

function Test-SelectorSync($raw, $profiles) {
    $set = [NF2BiosTool.Core.TweakSet]::new()
    $set.Name = 'Timing'
    $row = [NF2BiosTool.Core.TweakSetting]::new()
    $row.Item.Name = 'ROMSIP Profile'
    $row.Item.CmosIndex = 0x70
    $row.Item.CmosMask = 7
    $row.Item.Options.Add('Auto')
    $row.Item.Options.Add('Old')
    $row.ExtensionPage = 'Memory'
    $set.Settings.Add($row)
    $set.ExtensionPages.Add('Memory')
    if ($file.StartsWith('abit/')) {
        $other = [NF2BiosTool.Core.TweakSetting]::new()
        $other.Item.Name = 'Alternate'
        $other.Item.CmosIndex = 0x71
        $other.Item.CmosMask = 7
        $other.Item.Options.Add('Auto')
        $other.Item.Options.Add('On')
        $other.ExtensionPage = 'Memory'
        $set.Settings.Add($other)
        $log = [Collections.Generic.List[string]]::new()
        $api = [NF2BiosTool.Core.RomsipSelector]
        $test = [NF2BiosTool.Core.ExtensionLab]::Validate($raw,$set,-1,$template,0)
        $base = [NF2BiosTool.Core.AwardBios]::Load($test.Image)
        $sel = Get-Selector $base
        $screen = Get-TestScreen $base
        $screen.Items.Add($sel)
        Assert-Condition (!( $api::Candidates($base,$screen) | Where-Object Name -eq $sel.Name )) 'Duplicate selector offered'
        $first = $api::Apply($base,$profiles,$sel.CmosIndex,$sel.Mask,$template,$log)
        # A show-only selector is no longer eligible for binding. Removing the
        # profiles must still work without rewriting the now-ineligible item.
        $locked = [NF2BiosTool.Core.TweakSet]::ReadExtension($first,
            ((Get-TestScreen $first).Items | Where-Object Extension -ne $null | Select-Object -First 1))
        $locked.Settings[0].Status = [NF2BiosTool.Core.TweaksMenu+ItemStatus]::ShowOnly
        $validation = [NF2BiosTool.Core.ExtensionLab]::Validate($first.Build($null),$locked,$test.Host,$template,0)
        $lockedImage = [NF2BiosTool.Core.AwardBios]::Load($validation.Image)
        $removed = $api::Apply($lockedImage,$null,0,0,$template,$log)
        Assert-Condition ($removed.RomsipProfilesInfo.State -eq 'Ready') 'Unable to remove ineligible selector'
        Assert-Condition (((Get-Selector $removed).Options -join ',') -eq 'Auto,Stock,Custom') 'Modified an ineligible setting'
        $alt = Get-Selector $first 'Alternate'
        $second = $api::Apply($first,$profiles,$alt.CmosIndex,$alt.Mask,$template,$log)
        Assert-Condition (((Get-Selector $second).Options -join ',') -eq 'Auto') 'Previous selector still active'
        Assert-Condition (((Get-Selector $second 'Alternate').Options -join ',') -eq 'Auto,Stock,Custom') 'Rebinding failed'

        $other.DependsOn = $row.Item.Name
        $other.DependsOnPage = 'Memory'
        $other.DependsKind = [NF2BiosTool.Core.LinkKind]::EnableWhenEqual
        $other.DependsValue = 1
        $test = [NF2BiosTool.Core.ExtensionLab]::Validate($raw,$set,-1,$template,0)
        $base = [NF2BiosTool.Core.AwardBios]::Load($test.Image)
        $sel = Get-Selector $base
        $first = $api::Apply($base,$profiles,$sel.CmosIndex,$sel.Mask,$template,$log)
        $choices = $first.RomsipProfilesInfo.Profiles
        $choices.Reverse()
        $second = $api::Apply($first,$choices,$sel.CmosIndex,$sel.Mask,$template,$log)
        Assert-Condition ((Get-Selector $second 'Alternate').ExtensionParentValue -eq 2) 'Child still references old profile number'
        Assert-Rejected { $api::Apply($second,$null,0,0,$template,$log) } 'dependency'
        $set.Settings.RemoveAt(1)

        $row.Item.Name = 'Command Rate'
        $row.Item.Options[1] = '2T'
        $row.Item.CmosMask = 1
        $test = [NF2BiosTool.Core.ExtensionLab]::Validate($raw,$set,-1,$template,0)
        $base = [NF2BiosTool.Core.AwardBios]::Load($test.Image)
        Assert-Condition ($base.CommandRateHookInfo.State -ne 'Applied') 'Import connected Command Rate automatically'
        $null = $base.ReplaceBpl([NF2BiosTool.Core.BplCpc]::ConvertToOff($base.GetBpl()))
        $null = $base.SetCommandRateHook($true,$row.Item.CmosIndex,$row.Item.CmosMask)
        $cr = $base.CommandRateHookInfo
        $one = [Collections.Generic.List[NF2BiosTool.Core.RomsipProfiles+Profile]]::new()
        $one.Add($profiles[0])
        Assert-Condition ($cr.CmosBit -gt 0) 'Missing Command Rate fixture'
        Assert-Rejected { $api::Apply($base,$one,$cr.CmosIndex,$cr.CmosBit,$template,$log) } 'dedicated'
        $row.Item.Name = 'ROMSIP Profile'
        $row.Item.Options[1] = 'Old'
        $row.Item.CmosMask = 7
    }
    $build = [NF2BiosTool.Core.ExtensionLab]::Validate($raw, $set, -1, $template, 0)
    $extension = [NF2BiosTool.Core.AwardBios]::Load($build.Image)
    $sel = Get-Selector $extension
    $row.Item.CmosIndex = $sel.CmosIndex
    $row.Item.CmosMask = $sel.Mask
    $regular = [NF2BiosTool.Core.AwardBios]::Load($raw)
    $sys = $regular.SystemModule.GetData()
    $lm = $regular.Modules | Where-Object TypeId -eq 0x4029
    $xm = $regular.Modules | Where-Object TypeId -eq 0x407F
    $lang = $lm.GetData()
    $ext = $xm.GetData()
    [NF2BiosTool.Core.LayoutFormat]::Current = [NF2BiosTool.Core.LayoutFormat]::FromAwardext($ext)
    $st = [NF2BiosTool.Core.TweaksMenu]::Detect($sys,$lang)
    if (!$st.Relocated) {
        $null = [NF2BiosTool.Core.TweaksMenu]::Relocate($sys,$ext,($st.CanPackExtra -and $st.ExtraRange))
    }
    [NF2BiosTool.Core.TweaksMenu]::SelectedPage = $build.Host
    $null = [NF2BiosTool.Core.TweaksMenu]::WriteItem($sys,[ref]$lang,-1,$row.Item,$null,$null,$ext)
    $regular.ReplaceModule($regular.SystemModule,$sys,$null)
    $regular.ReplaceModule($lm,$lang,$null)
    $regular.ReplaceModule($xm,$ext,$null)
    foreach ($image in @($regular,$extension)) {
        $names = @('Auto,Stock,Custom','Auto,Renamed,Stock','Auto,Stock','Auto','Auto,Stock,Custom')
        $choices = $profiles
        $log = [Collections.Generic.List[string]]::new()
        for ($i = 0; $i -lt $names.Count; $i++) {
            $out = [NF2BiosTool.Core.RomsipSelector]::Apply($image,$choices,$sel.CmosIndex,$sel.Mask,$template,$log)
            $image = [NF2BiosTool.Core.AwardBios]::Load($out.Build($null))
            $item = Get-Selector $image
            Assert-Condition (($item.Options -join ',') -ceq $names[$i]) "Wrong selector at step $i"
            Assert-Condition ($item.Min -eq 0 -and $item.Max -eq ($item.Options.Count - 1)) 'Wrong option range'
            Assert-Condition ($item.CmosIndex -eq $sel.CmosIndex -and $item.Mask -eq $sel.Mask) 'Selector moved'
            if (!$item.ExtensionPicker) {
                if ($i -eq 0) {
                    if ($file.StartsWith('abit/')) { Test-NativeDependency $image $item }
                    $sys = $image.SystemModule.GetData()
                    $lang = ($image.Modules | Where-Object TypeId -eq 0x4029).GetData()
                    $null = [NF2BiosTool.Core.TweaksMenu]::SetDefaults($sys,$lang,$item.Offset,1,2)
                    $image.ReplaceModule($image.SystemModule,$sys,$null)
                }
                if ($i -in 1,2) {
                    $defaults = [NF2BiosTool.Core.TweaksMenu]::ReadDefaults($image.SystemModule.GetData(),$item.Offset)
                    $expected = if ($i -eq 1) { '2,1' } else { '1,0' }
                    Assert-Condition (($defaults -join ',') -eq $expected) 'Profile defaults lost their mapping'
                }
            } else {
                Assert-Condition ($item.ExtensionPath -eq 'Memory') 'Lost nested extension page'
            }
            if ($i -eq 0 -and !$item.ExtensionPicker) {
                $moved = $image.SystemModule.GetData()
                $moved[0x10000 + $item.Offset + 8] = 0xFD
                Assert-Rejected { $image.ReplaceModule($image.SystemModule,$moved,$null) } 'selector'
            }
            $choices = $image.RomsipProfilesInfo.Profiles
            if ($i -eq 3) {
                Assert-Condition ($image.RomsipProfilesInfo.State -eq 'Ready') 'Last profile left hooks installed'
            } else {
                Assert-Condition (('Auto,' + ($choices.Label -join ',')) -ceq $names[$i]) 'Menu and profile records differ'
            }
            switch ($i) {
                0 { $choices.Reverse(); $choices[0].Label = 'Renamed' }
                1 { $choices.RemoveAt(0) }
                2 { $choices = $null }
                3 { $choices = $profiles }
            }
        }
    }
}

$files = @(
    'abit/nf7_rev2.0/bios/official/nf7d27/NF7D_27.BIN'
    'msi/beta/W6570NMS.B72'
    'msi/beta/B72c/W6570NMS.B72'
    'msi/K7N2 Delta2/digitalbath/Delta2_B72_ED55_3_B5.BIN'
    'asus/a7n8x-e_deluxe/digitalbath/A7N8X-E_ED55_A6/A7N8X-E_ED55_A6.BIN'
)
foreach ($file in $files) {
    $raw = [IO.File]::ReadAllBytes([IO.Path]::Combine($BoardRoot, $file))
    $bios = [NF2BiosTool.Core.BiosImage]::Load($raw)
    $baseline = $bios.Build($null)
    $stock = [NF2BiosTool.Core.RomsipProfiles+Profile]::new()
    $stock.Label = 'Stock'
    $stock.Table = $bios.GetRomsipTables()[0]
    $custom = $stock.Clone()
    $custom.Label = 'Custom'
    $custom.Table[0x14] = $custom.Table[0x14] -bxor 1
    $profiles = [Collections.Generic.List[NF2BiosTool.Core.RomsipProfiles+Profile]]::new()
    $profiles.Add($stock)
    $profiles.Add($custom)
    Assert-Rejected { $bios.SetRomsipProfiles($profiles, 0x41, 5) } 'consecutive'
    # Allocate a real free two-bit field. 41h overlaps stock AGP settings on NF7.
    $map = [NF2BiosTool.Core.AwardSetup]::Parse($bios.SystemModule.GetData(), $null)
    $mask = 0
    foreach ($index in 0x40..0x79) {
        $free = $map.MaskOf($index,[NF2BiosTool.Core.CmosBitState]::Free)
        foreach ($candidate in 6,3,12,24,48,96,192) {
            if (($free -band $candidate) -eq $candidate) { $mask = $candidate; break }
        }
        if ($mask) { break }
    }
    Assert-Condition ($mask -gt 0) 'No free test field'
    foreach ($reserved in 0,12,0x2F,0x7F) {
        Assert-Rejected { $bios.SetRomsipProfiles($profiles,$reserved,3) } 'reserved'
    }
    foreach ($name in 'Auto','sTOck') {
        $custom.Label = $name
        Assert-Rejected { $bios.SetRomsipProfiles($profiles,$index,$mask) } 'distinct'
    }
    $custom.Label = 'Custom'
    $null = $bios.SetRomsipProfiles($profiles,$index,$mask)
    $map = [NF2BiosTool.Core.AwardSetup]::Parse($bios.SystemModule.GetData(), $null)
    Assert-Condition (!( $map.MaskOf($index,[NF2BiosTool.Core.CmosBitState]::Free) -band $mask)) 'Manual selector still allocatable'
    $built = $bios.Build($null)
    $current = [NF2BiosTool.Core.BiosImage]::Load($built)
    $info = $current.RomsipProfilesInfo
    Assert-Condition (!$info.RequiresSelector -and $info.State -eq 'Applied' -and $info.Profiles.Count -eq 2) 'Missing profiles'
    $sys = $current.SystemModule.GetData()
    $ext = ($current.Modules | Where-Object TypeId -eq 0x407F).GetData()
    $log = [Collections.Generic.List[string]]::new()
    $err = [NF2BiosTool.Core.RomsipProfiles]::Verify($sys,$ext,$built,$log)
    Assert-Condition (!$err) "$file $err"
    Assert-Condition ($log -match 'Auto CPU Interface matches stock: update') 'Stock CPU Interface update not exercised'
    Assert-Condition ($log -match 'profile value 0 \(was 0\): no update needed') 'Auto not exercised'
    Assert-Condition (!($log -match 'profile value 0 \(was 0\): flagged')) 'Unchanged Auto requested a rewrite'
    Assert-Condition ($log -match 'profile value 0 \(was 1\): flagged') 'No return to stock'
    # Replacing a profile set must also work after reopening a compressed image.
    $null = $current.SetRomsipProfiles($profiles,$index,$mask)
    $sys = $current.SystemModule.GetData()
    $fresh = [NF2BiosTool.Core.BiosImage]::Load($raw)
    Assert-Rejected { $fresh.ReplaceModule($fresh.SystemModule, $sys, $null) } 'profile'
    Assert-Rejected { $current.ReplaceModule($current.SystemModule, $fresh.SystemModule.GetData(), $null) } 'profile'
    $damaged = $sys.Clone()
    $damaged[$info.CopySite+4] = 0x91
    Assert-Rejected { $fresh.ReplaceModule($fresh.SystemModule,$damaged,$null) } 'profile'
    $damaged = $sys.Clone()
    $damaged[$info.Block+4] = 1
    [BitConverter]::GetBytes([uint16]($info.BlockLength+30)).CopyTo($damaged,$info.Block+42)
    Assert-Rejected { [NF2BiosTool.Core.RomsipProfiles]::Remove($damaged,$built.Clone()) } 'profile'
    $bad = $built.Clone()
    $pos = $info.RawBase + 0x34
    $bad[$pos] = $bad[$pos] -bxor 1
    $broken = [NF2BiosTool.Core.BiosImage]::Load($bad)
    Assert-Rejected { $broken.Build($null) } 'profile'
    $bad = $built.Clone()
    $bad[$info.RawBase + 0x28] = $bad[$info.RawBase + 0x28] -bxor 1
    Assert-Rejected { [NF2BiosTool.Core.BiosImage]::Load($bad).Build($null) } 'profile'
    $null = $current.RemoveRomsipProfiles()
    $restored = [NF2BiosTool.Core.BiosImage]::Load($current.Build($null))
    Assert-Condition ($restored.RomsipProfilesInfo.State -eq 'Ready') 'Removal failed'
    Assert-Condition ([Convert]::ToBase64String($restored.SystemModule.GetData()) -eq [Convert]::ToBase64String($fresh.SystemModule.GetData())) 'System module not restored'
    Assert-Condition ([Convert]::ToBase64String($restored.OriginalImage, $raw.Length-65536, 65536) -eq [Convert]::ToBase64String($baseline, $raw.Length-65536, 65536)) 'Flash bank not restored'
    if ($file.StartsWith('abit/')) {
        $bound = [NF2BiosTool.Core.AwardBios]::Load($built)
        $bit = $mask -band (-$mask)
        Assert-Rejected { $bound.SetCommandRateHook($true,$index,$bit) } 'ROMSIP'
        Assert-Rejected { [NF2BiosTool.Core.RomsipSelector]::Apply($fresh,$profiles,0x53,0x3F,$null,$log) } 'dedicated'
        Assert-Rejected { $fresh.SetRomsipProfiles($profiles,0x41,6) } 'Setup item'
        $upper = [NF2BiosTool.Core.BiosImage]::Load($raw)
        $system = $upper.SystemModule.GetData()
        $null = [NF2BiosTool.Core.UpperCmos]::Apply($system)
        $upper.ReplaceModule($upper.SystemModule,$system,$null)
        $bank = [NF2BiosTool.Core.UpperCmos]::Detect($system)
        Assert-Rejected { $upper.SetRomsipProfiles($profiles,$bank.Check,3) } 'upper CMOS'
        $null = $upper.SetRomsipProfiles($profiles,$bank.First,3)
        $system = $upper.SystemModule.GetData()
        $null = [NF2BiosTool.Core.UpperCmos]::Remove($system)
        Assert-Rejected { $upper.ReplaceModule($upper.SystemModule,$system,$null) } 'upper CMOS'
        $pci = $fresh.Modules | Where-Object Kind -eq PciRom | Select-Object -First 1
        $rom = $pci.GetData()
        $header = [NF2BiosTool.Core.OptionRom]::Parse($rom)
        Assert-Condition (!$pci.NeedsRomChecksumWarning($header)) 'Good PCI checksum rejected'
        $changed = $rom.Clone()
        $changed[100] = $changed[100] -bxor 1
        Assert-Condition ($pci.NeedsRomChecksumWarning([NF2BiosTool.Core.OptionRom]::Parse($changed))) 'Missing checksum warning'
        $ami = [NF2BiosTool.Core.AmiModule]::CreatePciRom($header,$rom)
        Assert-Rejected { $ami.SetData([byte[]]@(1,2,3)) } 'signature'
        Assert-Rejected { $ami.SetData($template) } 'PCI data structure'
        Assert-Rejected { $ami.SetData([byte[]]$rom[0..255]) } 'Truncated'
        Assert-Condition ([Linq.Enumerable]::SequenceEqual($ami.GetData(),$rom)) 'Rejected AMI import mutated PCI data'
        $ami.SetData([NF2BiosTool.Core.OptionRom]::WithIds($rom,0x10DE,0x008C))
        $otherHeader = [NF2BiosTool.Core.OptionRom]::Parse($ami.GetData())
        Assert-Condition ($ami.PciBinding($otherHeader) -eq $ami.RealCS -and $otherHeader.DeviceId -ne $ami.PciDevice) 'Lost AMI binding'
        Assert-Condition ($pci.PciBinding($otherHeader) -eq 0x008C10DE) 'Award binding'
        $null = $fresh.InstallIsa($fresh.FreeIsaSlot,$rom,'NF2SETUP.BIN',$false)
        $second = $fresh.InstallIsa($fresh.FreeIsaSlot,$rom,'other.bin',$false)
        Assert-Rejected { $fresh.ReplaceModule($second,$rom,'nf2setup.bin') } 'extension ROM'
        Assert-Rejected { $fresh.AddModule('NF2SETUP.BIN',$fresh.FreeIsaSlot,$rom) } 'extension ROM'
        Assert-Condition ($second.Name -eq 'other.bin') 'Rejected rename changed the module'
    }
    Test-AwardSafety $raw
    Test-SelectorSync $raw $profiles
    Write-Output "PASS $file $($log[-1])"
}

