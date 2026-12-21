param([Parameter(Mandatory=$true)][string]$Directory)
$ErrorActionPreference = 'Stop'
# Use a test copy of the build so the harness shares the app's dependencies.
$binary = (Resolve-Path -LiteralPath $Directory).Path
$compiler = 'C:/Program Files/Microsoft Visual Studio/2022/Community/MSBuild/Current/Bin/Roslyn/csc.exe'
$refs = @('FMTPlanner.exe','MissionPlanner.ArduPilot.dll','MissionPlanner.Comms.dll','MissionPlanner.Controls.dll',
    'MAVLink.dll','MissionPlanner.Utilities.dll','log4net.dll','Interfaces.dll','System.Reactive.dll') |
    ForEach-Object { '/r:' + (Join-Path $binary $_) }
$exe = Join-Path $binary 'MotorTestLinkHarness.exe'
& $compiler /nologo /target:exe /codepage:65001 "/out:$exe" /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    '/r:C:/Program Files (x86)/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll' `
    $refs "$PSScriptRoot/../MissionPlannerTests/MotorTestLinkHarness.cs"
if ($LASTEXITCODE) { throw 'Motor test link harness compilation failed' }
Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($exe + '.config') -Force
& $exe
if ($LASTEXITCODE) { throw 'Motor test link checks failed' }
