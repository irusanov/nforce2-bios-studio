param([string]$Python = "python", [string]$Compiler = "")
$ErrorActionPreference = 'Stop'
if (!$Compiler) {
    $finder = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $finder) {
        $Compiler = & $finder -latest -products '*' -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
    }
    if (!$Compiler) { $Compiler = (Get-Command csc.exe).Source }
}
& $Python -c "import tkinter, unicorn, keystone"
if ($LASTEXITCODE) { throw 'Python requires Tk, unicorn and keystone-engine. See AwardSpace.md.' }
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    $dir = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
    $exe = Join-Path $dir.FullName 'AwardPageLab.exe'
    & $Compiler /nologo /langversion:7.3 /r:System.Xml.Linq.dll /define:AWARD_PAGE_LAB /out:"$exe" Core/*.cs Tests/AwardPageLab.cs
    if ($LASTEXITCODE) { throw 'Could not build the Award page lab.' }
    & $Python -B Tests/AwardPageBuilder.py $exe
    if ($LASTEXITCODE) { throw 'The builder exited with an error.' }
} finally {
    Pop-Location
}
