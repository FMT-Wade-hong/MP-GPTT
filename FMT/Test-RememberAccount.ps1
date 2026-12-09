param(
    [string]$Directory = 'bin/RememberAccount126/net472'
)
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Directory).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $installation 'MSBuild/Current/Bin/Roslyn/csc.exe'
$netstandard = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('fmt-remember-' + [Guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($fixture)
try {
    $harness = Join-Path $fixture 'RememberAccountHarness.exe'
    $utilities = Join-Path $binary 'MissionPlanner.Utilities.dll'
    & $compiler /nologo /target:exe "/out:$harness" "/r:$netstandard" "/r:$utilities" /r:System.Windows.Forms.dll /r:System.Xml.Linq.dll "$PSScriptRoot/../MissionPlannerTests/RememberAccountHarness.cs"
    if ($LASTEXITCODE) { throw 'Remember account harness compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $binary 'FMTPlanner.exe.config') -Destination ($harness + '.config')
    $failed = @()
    $phases = @(
        'prepare', 'fresh', 'remember', 'restore', 'reject', 'restore',
        'uncheck-close', 'forgotten', 'remember', 'uncheck-signin', 'forgotten',
        'stale-remember', 'restore', 'locked-uncheck-signin', 'forgotten',
        'seed-legacy', 'account-only', 'stale-uncheck', 'forgotten',
        'remember', 'corrupt-secret', 'account-only',
        'unreadable-secret', 'account-only'
    )
    foreach ($phase in $phases) {
        & $harness $binary $phase
        if ($LASTEXITCODE) {
            $failed += $phase
            Write-Host "FAIL $phase"
            if ($phase -eq 'prepare') { break }
        } else {
            Write-Host "PASS $phase"
        }
    }
    if ($failed.Count) { throw ("Remember account regressions in " + ($failed -join ', ')) }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved) -match '^fmt-remember-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
