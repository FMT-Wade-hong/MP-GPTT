param(
    [string]$Directory = 'bin/FuelStability126/net472',
    [string]$Output = 'tmp/fmt-hud-fuel'
)
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$images = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)).FullName
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $installation 'MSBuild/Current/Bin/Roslyn/csc.exe'
$dependencies = @(
    'MissionPlanner.ArduPilot.dll', 'MissionPlanner.Controls.dll', 'MissionPlanner.Comms.dll',
    'Interfaces.dll', 'MAVLink.dll', 'DroneCAN.dll', 'OpenTK.GLControl.dll', 'OpenTK.dll',
    'GMap.NET.Core.dll', 'MissionPlanner.Utilities.dll', 'System.Memory.dll', 'System.Reactive.dll', 'log4net.dll'
)
$references = $dependencies | ForEach-Object { '/r:' + (Join-Path $binary $_) }
$netstandard = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll'
$harness = Join-Path $binary 'HudFuelHarness.exe'
& $compiler /nologo /target:exe "/out:$harness" "/r:$netstandard" /r:System.Windows.Forms.dll /r:System.Drawing.dll $references "$PSScriptRoot/../MissionPlannerTests/HudFuelHarness.cs"
if ($LASTEXITCODE) { throw 'Fuel HUD harness compilation failed' }
Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($harness + '.config') -Force
$designer = Get-Content "$PSScriptRoot/../GCSViews/FlightData.Designer.cs" -Raw
if ($designer -notmatch 'Binding\("fuelPercent",\s*this\.bindingSourceHud,\s*"fuel_percent"') {
    throw 'The Flight Data HUD does not bind the fuel indicator to fuel_percent'
}
& $harness $images
if ($LASTEXITCODE) { throw 'Fuel HUD regression failed' }
