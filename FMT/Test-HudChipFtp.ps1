param([string]$Directory = 'bin/Publish134/net472')
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$run = Join-Path ([IO.Path]::GetTempPath()) ('fmt-chip-ftp-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($run)
try {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
    $compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
    $refs = @('FMTPlanner.exe','MissionPlanner.ArduPilot.dll','MissionPlanner.Comms.dll','MAVLink.dll',
        'MissionPlanner.Utilities.dll','log4net.dll','Interfaces.dll','System.Reactive.dll','System.Memory.dll',
        'Newtonsoft.Json.dll') | ForEach-Object { '/r:' + (Join-Path $binary $_) }
    $facade = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll'
    $exe = Join-Path $run 'HudChipFtpHarness.exe'
    & $compiler /nologo /target:exe /codepage:65001 "/out:$exe" "/r:$facade" /r:System.Windows.Forms.dll /r:System.Drawing.dll $refs "$PSScriptRoot/../MissionPlannerTests/HudChipFtpHarness.cs"
    if ($LASTEXITCODE) { throw 'Chip MAVFTP harness compilation failed' }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($exe + '.config')
    & $exe $binary $run
    if ($LASTEXITCODE) { throw 'Chip MAVFTP regression' }
} finally {
    $resolved = (Resolve-Path -LiteralPath $run).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^fmt-chip-ftp-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
