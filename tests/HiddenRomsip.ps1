# Exercise the editor without opening any windows. Run in Windows PowerShell -STA.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$exe = Join-Path $PSScriptRoot '../src/NF2BiosTool/bin/Release/net48/nForce2BiosStudio.exe'
$null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $exe).Path)
$actions = [NF2BiosTool.RomsipEditorActions]::new()
$getter = [AppDomain].GetProperty('CurrentDomain').GetGetMethod()
$actions.ImageIdentity = [Delegate]::CreateDelegate([Func[object]],$getter)
$script:tables = [byte[][]]::new(1)
$script:tables[0] = [byte[]]::new(256)
$actions.Current = { return ,$script:tables }
$actions.Loaded = { return ,$script:tables }
$actions.LibraryDir = { return $PSScriptRoot }
$script:scans = 0
$actions.Roles = { $script:scans++; return $null }
$editor = [NF2BiosTool.RomsipEditorView]::new($actions)
$editor.Reload()
$type = $editor.GetType()
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$staged = [byte[][]]::new(1)
$staged[0] = [byte[]]::new(256)
$staged[0][20] = 85
$type.GetField('current',$flags).SetValue($editor,$script:tables)
$type.GetField('work',$flags).SetValue($editor,$staged)
if (!$editor.HasPendingEdits) { throw 'Fixture did not stage edits' }
$roles = $type.GetMethod('Roles',$flags)
$null = $roles.Invoke($editor,$null)
$null = $roles.Invoke($editor,$null)
if ($script:scans -ne 1) { throw 'Role cache did not retain the current result' }
$editor.Reload()
$null = $roles.Invoke($editor,$null)
if ($script:scans -ne 2 -or !$editor.HasPendingEdits) { throw 'Roles stale or pending changes lost after code replacement' }
$script:tables = $staged
$editor.Reload()
if ($editor.HasPendingEdits) { throw 'Hidden editor still dirty after apply' }
Write-Output 'PASS hidden ROMSIP editor and role cache'
