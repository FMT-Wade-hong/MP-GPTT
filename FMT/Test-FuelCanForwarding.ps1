param([string]$Directory = 'bin/FuelStability126/net472', [int]$Transfers = 100, [int]$Reconnects = 4,
    [ValidateRange(1,100)][int]$ToolCycles = 1)

$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $installation 'MSBuild/Current/Bin/Roslyn/csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2'
$references = @('FMTPlanner.exe', 'MissionPlanner.ArduPilot.dll', 'MissionPlanner.Comms.dll',
    'MissionPlanner.Utilities.dll', 'MissionPlanner.Controls.dll', 'DroneCAN.dll', 'Interfaces.dll', 'MAVLink.dll') | ForEach-Object { '/r:' + (Join-Path $binary $_) }
$harness = Join-Path $binary 'FuelCanForwardingHarness.exe'
& $compiler /nologo /target:exe "/out:$harness" "/r:$framework/Facades/netstandard.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll $references "$PSScriptRoot/../MissionPlannerTests/FuelCanForwardingHarness.cs"
if ($LASTEXITCODE) { throw 'Fuel CAN forwarding harness compilation failed' }
Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($harness + '.config') -Force
& $harness $Transfers $Reconnects $ToolCycles
if ($LASTEXITCODE) { throw 'Fuel CAN forwarding regression failed' }
