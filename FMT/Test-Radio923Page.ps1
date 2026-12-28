param([string]$Directory = 'bin/Local135/net472')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$out = [IO.Directory]::CreateDirectory((Join-Path $root 'tmp/Radio923')).FullName
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
foreach ($test in 'Radio923QualityHarness','Radio923PageHarness') {
    $exe = Join-Path $out "$test.exe"
    $inputs = @(Join-Path $root "MissionPlannerTests/$test.cs")
    if ($test -eq 'Radio923QualityHarness') { $inputs += Join-Path $PSScriptRoot 'FmtRadio923Quality.cs' }
    & $compiler /nologo /target:exe /utf8output /codepage:65001 "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll $inputs
    if ($LASTEXITCODE) { throw "$test compilation failed" }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($exe + '.config') -Force
    & $exe $binary $out
    if ($LASTEXITCODE) { throw "$test failed" }
}
