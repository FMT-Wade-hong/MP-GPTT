param([string]$Directory = 'bin/SystemIdFix130/net472')
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $installation 'MSBuild/Current/Bin/Roslyn/csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2'
$references = 'FMTPlanner.exe','MissionPlanner.ArduPilot.dll','MissionPlanner.Comms.dll','MissionPlanner.Utilities.dll',
    'MissionPlanner.Controls.dll','MAVLink.dll','Interfaces.dll','log4net.dll' | ForEach-Object { '/r:' + (Join-Path $binary $_) }
$temp = [IO.Path]::GetTempPath()
$work = [IO.Directory]::CreateDirectory((Join-Path $temp ('fmt-batch-' + [Guid]::NewGuid().ToString('N')))).FullName
try {
    $exe = Join-Path $work 'SystemIdBatchHarness.exe'
    & $compiler /nologo /target:exe /codepage:65001 "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll "/r:$framework/Facades/netstandard.dll" $references "$PSScriptRoot/../MissionPlannerTests/SystemIdBatchHarness.cs"
    if ($LASTEXITCODE) { throw 'System ID batch harness compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($exe + '.config')
    & $exe $binary
    if ($LASTEXITCODE) { throw 'System ID batch regression failed.' }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $temp.TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^fmt-batch-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
