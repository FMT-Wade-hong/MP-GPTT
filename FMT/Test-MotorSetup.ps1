param([Parameter(Mandatory=$true)][string]$Directory)
$ErrorActionPreference = 'Stop'
# Use a disposable build copy. Test binaries, the profile and previews stay in that copy.
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$refs = @('FMTPlanner.exe','MissionPlanner.ArduPilot.dll','MissionPlanner.Comms.dll','MissionPlanner.Controls.dll',
    'MAVLink.dll','MissionPlanner.Utilities.dll','log4net.dll','Interfaces.dll','System.Reactive.dll','Newtonsoft.Json.dll') |
    ForEach-Object { '/r:' + (Join-Path $binary $_) }
$exe = Join-Path $binary 'MotorSetupHarness.exe'
& $compiler /nologo /target:exe /codepage:65001 "/out:$exe" /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    '/r:C:/Program Files (x86)/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll' `
    $refs "$PSScriptRoot/../MissionPlannerTests/MotorSetupHarness.cs"
if ($LASTEXITCODE) { throw 'Motor setup harness compilation failed' }
Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($exe + '.config') -Force
& $exe
if ($LASTEXITCODE) { throw 'Motor setup checks failed' }
