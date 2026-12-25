# Builds nForce2 BIOS Studio in Release and packs only what the app needs into package\*.zip.
# Nothing in bin, Library or the source is changed or deleted. Run it through package.bat.
param([string]$Exe)   # an already built nForce2BiosStudio.exe: skips the build
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'src/NF2BiosTool'
$out = Join-Path $root 'package'
$library = Join-Path $root 'Library'

# Setting sets: the Debug folder's, which has the ones saved from the app. The an7_* working sets are left out.
$tweaks = Join-Path $proj 'bin/Debug/net48/Library/Tweaks'
if (-not (Test-Path -LiteralPath $tweaks)) {
    $tweaks = Join-Path $library 'Tweaks'
    Write-Warning "No Library\Tweaks in the Debug folder, using the source Library's sets."
}

if (-not $Exe) {
    # A folder of its own: bin\Release holds old test programs
    $build = Join-Path $proj 'obj/package-build'
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        dotnet build (Join-Path $proj 'NF2BiosTool.csproj') -c Release --no-incremental -o $build
    } else {
        msbuild (Join-Path $proj 'NF2BiosTool.csproj') /restore /t:Rebuild /p:Configuration=Release "/p:OutDir=$build/"
    }
    if ($LASTEXITCODE -ne 0) { throw 'The Release build failed.' }
    $Exe = Join-Path $build 'nForce2BiosStudio.exe'
}

# Source file -> path in the zip
$files = New-Object System.Collections.ArrayList
function Add-One([string]$source, [string]$name) {
    if (-not (Test-Path -LiteralPath $source)) { throw "Missing file: $source" }
    [void]$files.Add([pscustomobject]@{ Source = $source; Name = $name })
}

Add-One $Exe 'nForce2BiosStudio.exe'
Add-One "$Exe.config" 'nForce2BiosStudio.exe.config'
Add-One (Join-Path $proj 'UserGuide.html') 'UserGuide.html'
Add-One (Join-Path $root 'LICENSE') 'LICENSE.txt'
Add-One (Join-Path $root 'NOTICE.txt') 'NOTICE.txt'
if (Select-String -LiteralPath (Join-Path $root 'NOTICE.txt') -SimpleMatch 'ADD THE REPOSITORY ADDRESS' -Quiet) {
    Write-Warning 'NOTICE.txt still needs the address of the source code. Add it before releasing.'
}

# Everything in these Library folders goes in, subfolders too: BPL files, ROMSIP sets and the example BIOS
$folders = 'BPL', 'ROMSIP', 'BIOS'
foreach ($folder in $folders) {
    $dir = Join-Path $library $folder
    if (-not (Test-Path -LiteralPath $dir)) { continue }
    $base = (Get-Item -LiteralPath $dir).FullName
    $found = @(Get-ChildItem -LiteralPath $base -File -Recurse | Where-Object { $_.Name -ne '.gitkeep' } | Sort-Object FullName)
    foreach ($f in $found) { Add-One $f.FullName ("Library/$folder" + $f.FullName.Substring($base.Length).Replace('\', '/')) }
    Write-Host "Library\${folder}: $($found.Count) files"
}

# Our own option ROMs; the table-driven one is the app's template. Other ROMs in the folder stay out.
foreach ($rom in 'NF2_OROM_v2.0_table.bin', 'NF2_ISA_OROM_v1.10.bin') { Add-One (Join-Path $library "ROM/$rom") "Library/ROM/$rom" }
foreach ($f in Get-ChildItem -LiteralPath $tweaks -File) {
    if (($f.Extension -eq '.nf2tweaks' -or ($f.Extension -eq '.nf7tweaks' -and -not (Test-Path -LiteralPath ([IO.Path]::ChangeExtension($f.FullName, '.nf2tweaks'))))) -and $f.Name -notlike 'an7_*') { Add-One $f.FullName "Library/Tweaks/$($f.Name)" }
}

# Plop: the app reads only plpbtrom.c and the plpbtrom*.bin files (Core/PlopRom.cs). The rest is their license texts.
foreach ($p in 'plpbtrom-0.6/src/plpbtrom.c',
               'plpbtrom-0.6/src/COPYING',
               'plpbtrom-0.6/plpbtrom.bin',
               'plpbt-5.0.15/licence.txt',
               'plpbt-5.0.15/plpbtrom.bin',
               'plpbt-5.0.15/pcmcia/plpbtrom.bin',
               'plpbt-5.0.15/experimental/usb4ksector/plpbtrom.bin') {
    Add-One (Join-Path $library "Plop/$p") "Library/Plop/$p"
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
[void](New-Item -ItemType Directory -Force -Path $out)
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).ProductVersion.Split('+')[0]
$zip = Join-Path $out ("NF2BiosStudio-{0}-beta-{1:yyyyMMdd-HHmmss}.zip" -f $version, (Get-Date))
$stream = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
try {
    $archive = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($folder in $folders) { [void]$archive.CreateEntry("Library/$folder/") }   # there even when empty
        foreach ($f in $files) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.Source, $f.Name, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }

Write-Host "$($files.Count) files -> $zip"
Write-Host ("SHA-256 " + (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLower())
