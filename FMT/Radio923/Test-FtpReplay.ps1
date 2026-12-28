[CmdletBinding()]
param(
    [string]$Directory = 'bin/Release/net461',
    [string]$Baseline = '3fb4a66a99a8bad3e3b03e1c07da79b78edfd066',
    [switch]$BaselineOnly
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$relative = 'ExtLibs/ArduPilot/Mavlink/MAVFtp.cs'
$retry = 'ExtLibs/ArduPilot/RetryTimeout.cs'
if (-not [IO.Path]::IsPathRooted($Directory)) { $Directory = Join-Path $root $Directory }
$binary = (Resolve-Path -LiteralPath $Directory).Path
$out = Join-Path $root 'bin/Radio923/replay'
$null = [IO.Directory]::CreateDirectory($out)
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath
$compiler = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$facade = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2/Facades/netstandard.dll'
$refs = @('MAVLink.dll', 'MissionPlanner.Utilities.dll', 'log4net.dll', 'Newtonsoft.Json.dll',
    'System.Reactive.dll', 'System.Memory.dll', 'Interfaces.dll')
$dependencies = $refs + @('System.Runtime.CompilerServices.Unsafe.dll', 'System.Buffers.dll',
    'System.Numerics.Vectors.dll', 'System.Threading.Tasks.Extensions.dll')
foreach ($dll in $dependencies) {
    Copy-Item -LiteralPath (Join-Path $binary $dll) -Destination (Join-Path $out $dll)
}
$references = @($refs | ForEach-Object { '/r:' + (Join-Path $out $_) })
$commit = & git -C $root rev-parse --verify ($Baseline + '^{commit}')
if ($LASTEXITCODE) { throw "Cannot resolve git baseline $Baseline" }
function Export-FtpBaselineSource([string]$RelativePath) {
    $destination = Join-Path $out ('baseline-' + [IO.Path]::GetFileName($RelativePath))
    # Preserve the git blob byte-for-byte, including UTF-8 and original line endings.
    $blob = & git -C $root rev-parse --verify ($commit + ':' + $RelativePath)
    if ($LASTEXITCODE -or $blob -notmatch '^[0-9a-f]{40,64}$') { throw "Cannot locate $RelativePath at $commit" }
    $start = [Diagnostics.ProcessStartInfo]::new((Get-Command git.exe).Source, "cat-file blob $blob")
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $stream = [IO.File]::Create($destination)
        try { $proc.StandardOutput.BaseStream.CopyTo($stream) } finally { $stream.Dispose() }
        $proc.WaitForExit()
        if ($proc.ExitCode -ne 0) { throw "Cannot export $RelativePath at $commit" }
    } finally { $proc.Dispose() }
    if ((& git -C $root hash-object --no-filters $destination) -ne $blob) { throw "Source checksum mismatch for $RelativePath" }
    return $destination
}
function Invoke-FtpRegression([string]$Label, [string]$Source, [string]$RetrySource) {
    $exe = Join-Path $out ("replay-$Label.exe")
    # Apply only the version redirects; the planner's logging configuration must not run.
    $configName = 'FMTPlanner.exe.config'
    if (!(Test-Path -LiteralPath (Join-Path $binary $configName))) {
        $versioned = @(Get-ChildItem -LiteralPath $binary -File -Filter 'FMTPlanner-V*.exe.config')
        if ($versioned.Count -ne 1) { throw 'Expected exactly one versioned FMTPlanner configuration' }
        $configName = $versioned[0].Name
    }
    $config = [xml](Get-Content -LiteralPath (Join-Path $binary $configName) -Raw)
    $redirects = $config.configuration.runtime.OuterXml
    [IO.File]::WriteAllText($exe + '.config', "<configuration>$redirects</configuration>")
    & $compiler /nologo /target:exe /langversion:latest /codepage:65001 /define:FMT_RADIO923_REPLAY "/out:$exe" "/r:$facade" /r:System.Windows.Forms.dll /r:System.Drawing.dll $references $Source $RetrySource (Join-Path $PSScriptRoot 'FtpReplay.cs')
    if ($LASTEXITCODE) { throw "Compilation failed for $Label" }
    & $exe $Label
    if ($LASTEXITCODE) { throw "Replay failed for $Label" }
}
Write-Output "MAVFTP baseline $commit"
Invoke-FtpRegression 'baseline' (Export-FtpBaselineSource $relative) (Export-FtpBaselineSource $retry)
if (-not $BaselineOnly) {
    Invoke-FtpRegression 'current' (Join-Path $root $relative) (Join-Path $root $retry)
}
