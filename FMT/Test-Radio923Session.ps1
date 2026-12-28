$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$out = [IO.Directory]::CreateDirectory((Join-Path $root 'tmp/Radio923')).FullName
$exe = Join-Path $out 'Radio923SessionHarness.exe'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
& $compiler /nologo /target:exe /utf8output /codepage:65001 /define:FMT_RADIO923_SESSION_TEST "/out:$exe" `
    (Join-Path $PSScriptRoot 'FmtRadio923Session.cs') (Join-Path $root 'MissionPlannerTests/Radio923SessionHarness.cs')
if ($LASTEXITCODE) { throw 'Radio923 session harness could not be compiled' }
& $exe
if ($LASTEXITCODE) { throw 'Radio923 session regression' }
