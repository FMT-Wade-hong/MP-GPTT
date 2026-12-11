param([string]$Directory = 'bin/SystemIdFix130/net472', [switch]$Baseline, [string]$ReplyPath)
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $installation 'MSBuild/Current/Bin/Roslyn/csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2'
$references = 'MissionPlanner.ArduPilot.dll','MissionPlanner.Comms.dll','MissionPlanner.Utilities.dll','MAVLink.dll','Interfaces.dll' |
    ForEach-Object { '/r:' + (Join-Path $binary $_) }
$work = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('fmt-sysid-' + [Guid]::NewGuid().ToString('N')))).FullName
try {
    $harness = Join-Path $work 'SystemIdWriteHarness.exe'
    & $compiler /nologo /target:exe "/out:$harness" "/r:$framework/Facades/netstandard.dll" $references "$PSScriptRoot/../MissionPlannerTests/SystemIdWriteHarness.cs"
    if ($LASTEXITCODE) { throw 'System ID write harness compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($harness + '.config')
    $options = @($binary)
    if ($Baseline) { $options += '--baseline' }
    if ($ReplyPath) { $options += (Resolve-Path -LiteralPath $ReplyPath).Path }
    & $harness @options
    if ($LASTEXITCODE) { throw 'System ID write regression failed.' }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^fmt-sysid-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
