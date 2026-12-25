# Read-only regression. Supply the Studio executable and stock/modified Award image paths.
param([Parameter(Mandatory)][string]$Studio, [Parameter(Mandatory)][string[]]$Images)
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Studio).Path)
foreach ($file in $Images) {
    $b = [NF2BiosTool.Core.AwardBios]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $file).Path))
    $s = $b.SystemModule.GetData()
    $language = $b.Modules | Where-Object TypeId -eq 0x4029
    $l = $language.GetData()
    $e = ($b.Modules | Where-Object TypeId -eq 0x407f).GetData()
    [NF2BiosTool.Core.LayoutFormat]::Current = [NF2BiosTool.Core.LayoutFormat]::FromAwardext($e)
    $items = [NF2BiosTool.Core.AwardSetup]::Parse($s,$l).Items
    $cas = $items | Where-Object Name -Match '^-? *CAS Latency' | Select-Object -First 1
    $stock = [NF2BiosTool.Core.LiveValues]::AllLinks($s,$e) | Where-Object { $_.Children.Contains($cas.Offset) }
    if (!$stock.Stock -or $stock.Children.Count -ne 4) { throw 'Expected a four-item stock group' }

    # Disconnecting just the last child should only change its two-byte pointer to FFFF.
    $solo = $s.Clone()
    $null = [NF2BiosTool.Core.LiveValues]::DisconnectStock($solo,$l,$e,[int[]]@($cas.Offset))
    $bytes = [Collections.Generic.List[byte]]::new()
    foreach ($child in $stock.Children) { $bytes.AddRange([BitConverter]::GetBytes([uint16]$child)) }
    $bytes.AddRange([byte[]]@(255,255))
    $encoding = [Text.Encoding]::GetEncoding(28591)
    $pos = $encoding.GetString($s).IndexOf($encoding.GetString($bytes.ToArray()),65536,[StringComparison]::Ordinal)
    if ($pos -lt 0) { throw 'Missing stock list' }
    $expected = $s.Clone()
    $expected[$pos+6] = $expected[$pos+7] = 255
    if (![Linq.Enumerable]::SequenceEqual($solo,$expected)) { throw 'Unexpected change to stock code or records' }

    $shared = $s.Clone()
    [BitConverter]::GetBytes([uint16]($pos-65536)).CopyTo($shared,0x1fff0)
    $before = $shared.Clone()
    try {
        $null = [NF2BiosTool.Core.LiveValues]::DisconnectStock($shared,$l,$e,[int[]]@($cas.Offset))
        throw 'Shared list accepted'
    } catch [InvalidOperationException] {}
    if (![Linq.Enumerable]::SequenceEqual($before,$shared)) { throw 'Failed edit mutated the image' }

    $group = $s.Clone()
    $null = [NF2BiosTool.Core.LiveValues]::DisconnectStock($group,$l,$e,[int[]]@($stock.Children[1]))
    $trimmed = [NF2BiosTool.Core.LiveValues]::AllLinks($group,$e) | Where-Object Parent -eq $stock.Parent
    if (($trimmed.Children -join ',') -ne ($stock.Children[0,2,3] -join ',')) { throw 'Incorrect child list compaction' }
    $group = $s.Clone()
    $null = [NF2BiosTool.Core.LiveValues]::DisconnectStock($group,$l,$e,$stock.Children.ToArray())
    if ([NF2BiosTool.Core.LiveValues]::AllLinks($group,$e) | Where-Object Parent -eq $stock.Parent) { throw 'Empty rule survived' }

    # Create a native same-page parent in memory, then rebuild and reopen.
    [NF2BiosTool.Core.TweaksMenu]::SelectedPage = $cas.Page
    $null = [NF2BiosTool.Core.TweaksMenu]::Relocate($s,$e,$false)
    $items = [NF2BiosTool.Core.AwardSetup]::Parse($s,$l).Items
    $cas = $items | Where-Object Name -Match '^-? *CAS Latency' | Select-Object -First 1
    $stock = [NF2BiosTool.Core.LiveValues]::AllLinks($s,$e) | Where-Object { $_.Children.Contains($cas.Offset) }
    $def = [NF2BiosTool.Core.TweaksMenu+ItemDef]::new()
    $def.Name = 'Test parent'
    $def.CmosIndex = 0x4D
    $def.CmosMask = 4
    $def.Options.Add('Auto')
    $def.Options.Add('Manual')
    $def.Row = [NF2BiosTool.Core.TweaksMenu]::NextRow([NF2BiosTool.Core.AwardSetup]::Parse($s,$l),$cas.Page)
    $parent = [NF2BiosTool.Core.TweaksMenu]::WriteItem($s,[ref]$l,-1,$def,$null,$null,$e)
    $null = [NF2BiosTool.Core.LiveValues]::DisconnectStock($s,$l,$e,[int[]]@($cas.Offset))
    $link = [NF2BiosTool.Core.ItemLink]::new()
    $link.Parent = $parent
    $link.Children.Add($cas.Offset)
    $link.Value = 1
    $link.Kind = 'EnableWhenEqual'
    $null = [NF2BiosTool.Core.LiveValues]::SetLinks($s,[ref]$l,$e,[NF2BiosTool.Core.ItemLink[]]@($link))
    $b.ReplaceModule($b.SystemModule,$s,$null)
    $b.ReplaceModule($language,$l,$null)
    $saved = [NF2BiosTool.Core.AwardBios]::Load($b.Build([Collections.Generic.List[string]]::new()))
    $s = $saved.SystemModule.GetData()
    $l = ($saved.Modules | Where-Object TypeId -eq 0x4029).GetData()
    $screen = [NF2BiosTool.Core.SetupScreen]::Load($s,$l,$e)
    $pi = $screen.Items | Where-Object Offset -eq $parent
    $ci = $screen.Items | Where-Object Offset -eq $cas.Offset
    $custom = @($screen.Links | Where-Object { $_.Children.Contains($cas.Offset) })
    if ($custom.Count -ne 1 -or $custom[0].Stock -or $custom[0].Parent -ne $parent -or
        $custom[0].Kind -ne $link.Kind -or $custom[0].Value -ne 1) { throw 'Custom parent did not persist' }
    $remaining = $screen.Links | Where-Object { $_.Stock -and $_.Parent -eq $stock.Parent }
    if ($remaining.Children.Count -ne 3 -or $remaining.Children.Contains($cas.Offset)) { throw 'Sibling dependencies lost' }
    foreach ($v in 0,1,0) {
        $screen.SetValue($pi,$v)
        $screen.UpdateLinks()
        if ($ci.Disabled -ne ($v -eq 0)) { throw "Wrong CAS state for $v" }
    }
    Write-Output "PASS $file"
}
