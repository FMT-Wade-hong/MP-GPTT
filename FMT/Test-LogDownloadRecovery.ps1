param([string]$Directory = 'bin/HudLogFix130/net472')
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $installation 'MSBuild/Current/Bin/Roslyn/csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2'
$references = 'MissionPlanner.ArduPilot.dll','MissionPlanner.Comms.dll','MissionPlanner.Utilities.dll','MAVLink.dll','Interfaces.dll','System.Memory.dll' |
    ForEach-Object { '/r:' + (Join-Path $binary $_) }
$work = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('fmt-log-' + [Guid]::NewGuid().ToString('N')))).FullName
try {
    $harness = Join-Path $work 'LogDownloadRecovery.exe'
    & $compiler /nologo /target:exe "/out:$harness" "/r:$framework/Facades/netstandard.dll" $references "$PSScriptRoot/../MissionPlannerTests/LogDownloadRecoveryHarness.cs"
    if ($LASTEXITCODE) { throw 'Log download harness compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($harness + '.config')
    & $harness $binary
    if ($LASTEXITCODE) { throw 'Log download recovery tests failed.' }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^fmt-log-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
