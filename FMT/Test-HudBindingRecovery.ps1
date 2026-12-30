param([string]$Directory = 'bin/HudLogFix130/net472')
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$run = Join-Path ([IO.Path]::GetTempPath()) ('fmt-hud-binding-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($run)
try {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
    $compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
    $references = @('FMTPlanner.exe', 'MissionPlanner.ArduPilot.dll', 'MissionPlanner.Comms.dll',
        'MissionPlanner.Controls.dll', 'MissionPlanner.Utilities.dll', 'GMap.NET.Core.dll', 'GMap.NET.Drawing.dll', 'MAVLink.dll',
        'Interfaces.dll', 'System.Memory.dll', 'System.Reactive.dll', 'OpenTK.GLControl.dll', 'OpenTK.dll',
        'log4net.dll') | ForEach-Object { '/r:' + (Join-Path $binary $_) }
    $facade = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll'
    $exe = Join-Path $run 'HudBindingRecoveryHarness.exe'
    & $compiler /nologo /target:exe "/out:$exe" "/r:$facade" /r:System.Device.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll $references "$PSScriptRoot/../MissionPlannerTests/HudBindingRecoveryHarness.cs"
    if ($LASTEXITCODE) { throw 'HUD binding harness compilation failed' }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($exe + '.config')
    & $exe $binary $run
    if ($LASTEXITCODE) { throw 'HUD binding recovery regression' }
} finally {
    $resolved = (Resolve-Path -LiteralPath $run).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^fmt-hud-binding-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
