param([string]$Directory = 'bin/PortRecovery130/net472')
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$run = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('fmt-radio-handoff-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
    $compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
    $references = 'FMTPlanner.exe','MissionPlanner.Comms.dll','MissionPlanner.Controls.dll','MissionPlanner.ArduPilot.dll','MAVLink.dll',
        'MissionPlanner.Utilities.dll','Interfaces.dll','System.Memory.dll' |
        ForEach-Object { '/r:' + (Join-Path $binary $_) }
    $facade = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll'
    $exe = Join-Path $run 'RadioPortHandoffHarness.exe'
    & $compiler /nologo /target:exe "/out:$exe" "/r:$facade" /r:System.Windows.Forms.dll /r:System.Drawing.dll $references "$PSScriptRoot/../MissionPlannerTests/RadioPortHandoffHarness.cs"
    if ($LASTEXITCODE) { throw 'Radio handoff harness compilation failed' }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($exe + '.config')
    & $exe $binary
    if ($LASTEXITCODE) { throw 'Radio handoff regression' }
} finally {
    $resolved = (Resolve-Path -LiteralPath $run).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^fmt-radio-handoff-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
