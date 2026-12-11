param([string]$Directory = 'bin/HudLogFix130/net472')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
# Windows PowerShell does not apply the application's binding redirects.
Add-Type -TypeDefinition @'
public static class LogWindowResolver {
    public static void Install(string directory) {
        System.AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
            var name = new System.Reflection.AssemblyName(e.Name).Name;
            var path = System.IO.Path.Combine(directory, name + ".dll");
            return System.IO.File.Exists(path) ? System.Reflection.Assembly.LoadFrom(path) : null;
        };
    }
}
'@
[LogWindowResolver]::Install((Resolve-Path $Directory).Path)
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path "$Directory/FMTPlanner.exe"))
$method = $assembly.GetType('MissionPlanner.Log.LogDownloadMavLink').GetMethod('AvailableDownloadPath', [Reflection.BindingFlags]'Static,NonPublic')
$fixture = Join-Path (Resolve-Path 'bin').Path ('log-path-tests-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$requested = Join-Path $fixture 'flight.bin'
if ($method.Invoke($null, @([string]$fixture, 'flight.bin')) -ne $requested) { throw 'Wrong destination' }
[IO.File]::WriteAllText($requested, 'existing-log')
$second = $method.Invoke($null, @([string]$fixture, 'flight.bin'))
if ($second -ne (Join-Path $fixture 'flight (1).bin')) { throw 'Collision not handled' }
[IO.File]::WriteAllText($second, 'second-log')
if ($method.Invoke($null, @([string]$fixture, 'flight.bin')) -ne (Join-Path $fixture 'flight (2).bin')) { throw 'Repeated collision not handled' }
if ([IO.File]::ReadAllText($requested) -ne 'existing-log') { throw 'Existing log changed' }
'PASS: selected destination and non-overwriting numbered filenames'
$type = $method.DeclaringType
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$window = [Activator]::CreateInstance($type)
try {
    # Never show the form or fire Load, so no connection or real device is used.
    $save = $type.GetMethod('SaveDownloadedLog', $flags)
    $temporary = [string](Join-Path $fixture 'complete.tmp')
    [IO.File]::WriteAllText($temporary, 'complete')
    $cancelled = [Threading.CancellationToken]::new($true)
    try {
        $save.Invoke($window, @($temporary, [string]$fixture, [uint16]1, 'flight', [uint32]999, $cancelled))
        throw 'Short transfer was accepted as a complete download'
    } catch {
        $message = $_.Exception.ToString()
        if (!$message.Contains($temporary) -or $message -notmatch '\b999\b' -or $message -notmatch '\b8\b' -or
            [IO.File]::ReadAllText($temporary) -ne 'complete' -or [IO.File]::Exists((Join-Path $fixture '1 flight.bin'))) { throw }
    }
    'PASS: premature EOF retains the short download and reports both sizes and the path'
    try {
        $save.Invoke($window, @($temporary, [string]$requested, [uint16]1, 'flight', [uint32]8, $cancelled))
        throw 'Saving to a file instead of a directory succeeded'
    } catch {
        if (!$_.Exception.ToString().Contains($temporary) -or ![IO.File]::Exists($temporary)) { throw }
    }
    $save.Invoke($window, @($temporary, [string]$fixture, [uint16]1, 'flight', [uint32]8, $cancelled))
    if ([IO.File]::ReadAllText((Join-Path $fixture '1 flight.bin')) -ne 'complete') { throw 'Completed download lost at cancellation' }
    'PASS: failed move retains and reports the temporary file; cancellation keeps completed logs'

    $run = $type.GetMethod('RunRequest', $flags)
    $request = $type.GetField('request', $flags)
    $failed = [Func[Threading.CancellationToken,Threading.Tasks.Task]]{
        param($token)
        return [Threading.Tasks.Task]::FromException([IO.IOException]::new('Simulated transport failure'))
    }
    $run.Invoke($window, @($false, $failed)).GetAwaiter().GetResult() | Out-Null
    if ($request.GetValue($window) -or !$type.GetField('BUT_DLall', $flags).GetValue($window).Enabled) {
        throw 'Cannot retry after list failure'
    }
    $null = $window.Handle
    $progress = $type.GetMethod('UpdateProgress', $flags)
    $bar = $type.GetField('progressBar1', $flags).GetValue($window)
    $state = @{ Cancelled = $false; Started = $false; Progress = $false }
    $close = [Func[Threading.CancellationToken,Threading.Tasks.Task]]{
        param($token)
        $state.Started = !$token.IsCancellationRequested
        $progress.Invoke($window, @([long]4GB, [long]2GB, $token))
        $state.Progress = $bar.Value -eq $bar.Maximum / 2
        $progress.Invoke($window, @([long]4GB, [long](4GB - 1), $token))
        $state.Progress = $state.Progress -and $bar.Value -lt $bar.Maximum
        $type.GetMethod('OnClosed', $flags).Invoke($window, @([EventArgs]::Empty))
        $state.Cancelled = $token.IsCancellationRequested
        return [Threading.Tasks.Task]::CompletedTask
    }
    $run.Invoke($window, @($true, $close)).GetAwaiter().GetResult() | Out-Null
    if (!$state.Started -or !$state.Cancelled -or $request.GetValue($window)) { throw 'Close did not cancel the active download' }
    if (!$state.Progress) { throw 'Large batch progress wrapped or reported completion too early' }
    $state.Started = $false
    $run.Invoke($window, @($true, $close)).GetAwaiter().GetResult() | Out-Null
    if ($state.Started) { throw 'A second request started after closing the window' }
    'PASS: retry after list failure, 4 GiB progress, cancellation and no restart after close'
} finally {
    $window.Dispose()
    foreach ($name in 'flight.bin', 'flight (1).bin', 'complete.tmp', '1 flight.bin') {
        [IO.File]::Delete((Join-Path $fixture $name))
    }
    [IO.Directory]::Delete($fixture)
}
$source = Get-Content (Join-Path $PSScriptRoot '../Log/LogDownloadMavLink.cs') -Raw
if (!$source.Contains('=> StartDownload(false)') -or !$source.Contains('=> StartDownload(true)') -or
    !$source.Contains('if (!TryChooseDownloadDirectory(out string destination)) return;') -or
    !$source.Contains('SaveDownloadedLog(temporary, destination,') -or
    [regex]::Matches($source, 'AvailableDownloadPath\(destination,').Count -ne 2) { throw 'Batch destination or dialog cancellation lost' }
if (!$source.Contains('logPort.GetLogList(token)') -or !$source.Contains('logPort.GetLog(logSystem, logComponent, entry.id, token)') -or
    $source -notmatch 'finally\s*\{\s*logPort\.Progress -= OnProgress;') { throw 'Missing request cancellation, target or progress cleanup' }
'PASS: both buttons share destination and cancellation; progress is detached in finally (source checks)'
