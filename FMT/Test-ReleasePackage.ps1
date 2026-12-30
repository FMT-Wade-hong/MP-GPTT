param(
    [Parameter(Mandatory=$true)][string]$PackagePath,
    [string]$SourceDirectory='bin/Release/net461',
    [string]$Version='',
    [switch]$Candidate
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$Version){$Version=(Get-Content (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()}
if($Version -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid release version'}
$source=(Resolve-Path -LiteralPath $SourceDirectory).Path
$info=(Get-Item -LiteralPath (Join-Path $source 'FMTPlanner.exe')).VersionInfo
if($info.FileVersion -ne "$Version.0" -or $info.ProductVersion -ne "V$Version"){throw 'Executable version mismatch'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath).Path)
$prefix="FMTPlanner-V$Version/"
function Get-StreamHash([IO.Stream]$Stream) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try {return ([BitConverter]::ToString($sha.ComputeHash($Stream))).Replace('-','')}
    finally {$sha.Dispose()}
}
try {
    $names=@($zip.Entries | ForEach-Object FullName)
    if(@($names | Select-Object -Unique).Count -ne $names.Count){throw 'Duplicate ZIP entries'}
    foreach($name in $names) {
        if ($name -match '(?i)\.(rdu|hex|elf|bin|zip|7z)$|/(\.remote-key|remote_key\.h|(?:FMT\.)?(?:USB923Updater|Radio923Setup)\.exe(?:\.config)?)$|/(USB923|Radio923[-_](?:v?\d|private)[^/]*|01_STLINK|02_USB_UPDATE)/') {
            throw "Unexpected firmware, pairing data, utility or nested archive: $name"
        }
        if(!$name.StartsWith($prefix) -or $name -match '(^|/)\.\.(/|$)'){throw "Invalid package path: $name"}
        if($name -match '(?i)/(github-audit-[^/]+|stability-lifecycle-[^/]+|mission-clear-test-data|parameter-download-test-data|parameter-write-test-data)/|/authkeys\.xml$') {
            throw "Regression settings or signing keys in package: $name"
        }
        if($name -match '(?i)H420-source-full|FlightLogViewer|Harness\.exe|crash-test-|/Diagnostics/|/mode-scale-|/screen-\d|/screen-size-|/mission-reset-\d+\.png$|preview\.png$|\.(remember-login|hud-chip)(?:\.[0-9a-f]{32}\.tmp)?$|\.(dpapi|pfx|p12|key|tlog|rlog|dmp|log|pdb)$|/(config\.xml|settings\.json|password\.bin|\.env)$') {
            throw "Private or test artifact in package: $name"
        }
    }
    $files=@{
        'FMTPlanner.exe'="FMTPlanner-V$Version.exe"
        'FMTPlanner.exe.config'="FMTPlanner-V$Version.exe.config"
        'MissionPlanner.Controls.dll'='MissionPlanner.Controls.dll'
        'MissionPlanner.ArduPilot.dll'='MissionPlanner.ArduPilot.dll'
        'MissionPlanner.Utilities.dll'='MissionPlanner.Utilities.dll'
        'MissionPlanner.Comms.dll'='MissionPlanner.Comms.dll'
        'DroneCAN.dll'='DroneCAN.dll'
        'MAVLink.dll'='MAVLink.dll'
    }
    foreach($file in $files.Keys) {
        $entry=$zip.GetEntry($prefix+$files[$file])
        if(!$entry){throw "Missing runtime file: $file"}
        $stream=$entry.Open()
        try {$actual=Get-StreamHash $stream} finally {$stream.Dispose()}
        if($actual -ne (Get-FileHash -LiteralPath (Join-Path $source $file) -Algorithm SHA256).Hash){throw "Runtime hash mismatch: $file"}
    }
    foreach($file in @('README-FMT.md','CHANGELOG-FMT.md',"FMT/RELEASE-AUDIT-V$Version.md")) {
        $entry=$zip.GetEntry($prefix+$file)
        if(!$entry){throw "Missing documentation: $file"}
        $stream=$entry.Open()
        try {$actual=Get-StreamHash $stream} finally {$stream.Dispose()}
        if($actual -ne (Get-FileHash -LiteralPath (Join-Path $root $file) -Algorithm SHA256).Hash){throw "Documentation mismatch: $file"}
    }
    foreach($file in @('README-FIRST.txt','RELEASE-MANIFEST.txt')) {
        $entry=$zip.GetEntry($prefix+$file)
        if(!$entry){throw "Missing release instructions: $file"}
        $reader=[IO.StreamReader]::new($entry.Open())
        try {$content=$reader.ReadToEnd()} finally {$reader.Dispose()}
        $isCandidate=$content -match '(?i)local candidate'
        if(!$Candidate -and $isCandidate){throw 'Candidate package cannot be published as a release'}
        if($Candidate -and !$isCandidate){throw 'Candidate package label missing'}
        if(!$content.Contains($Version)){throw "Incorrect instructions version: $file"}
    }
    foreach($manual in @('README-FMT.md','CHANGELOG-FMT.md')) {
        $reader=[IO.StreamReader]::new($zip.GetEntry($prefix+$manual).Open())
        try {$text=$reader.ReadToEnd()} finally {$reader.Dispose()}
        foreach($match in [regex]::Matches($text, '\]\((FMT/[^)#]+)(?:#[^)]*)?\)')) {
            if(!$zip.GetEntry($prefix+$match.Groups[1].Value)) { throw "Bundled manual link missing: $($match.Groups[1].Value)" }
        }
    }
    "PASS: V$Version package; $($names.Count) unique entries, runtime/document hashes, version, privacy and test-artifact exclusions."
} finally {$zip.Dispose()}
