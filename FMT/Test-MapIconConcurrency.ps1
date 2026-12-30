param([string]$Directory = 'bin/Release/net461')
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$facade = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll'
$run = [IO.Directory]::CreateDirectory((Join-Path (Split-Path $PSScriptRoot -Parent) 'tmp/MapIconConcurrency')).FullName
$refs = foreach ($lib in 'GMap.NET.Core.dll', 'GMap.NET.Drawing.dll', 'Interfaces.dll') {
    Copy-Item -LiteralPath (Join-Path $binary $lib) -Destination $run -Force
    '/r:' + (Join-Path $run $lib)
}
$exe = Join-Path $run 'MapIconConcurrencyHarness.exe'
& $compiler /nologo /target:exe "/out:$exe" "/r:$facade" /r:System.Drawing.dll $refs "$PSScriptRoot/../MissionPlannerTests/MapIconConcurrencyHarness.cs"
if ($LASTEXITCODE) { throw 'Map icon concurrency harness compilation failed.' }
& $exe
if ($LASTEXITCODE) { throw 'Map icon cache concurrency regression.' }
