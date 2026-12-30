param(
    [string]$SourceDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'bin\Release\net461'),
    [string]$ReleaseVersion = '',
    [string]$OutputPath = '',
    [switch]$Candidate
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$versionFile = Join-Path $PSScriptRoot 'VERSION'
if ([string]::IsNullOrWhiteSpace($ReleaseVersion)) {
    if (-not [string]::IsNullOrWhiteSpace($env:FMTPLANNER_VERSION)) {
        $ReleaseVersion = $env:FMTPLANNER_VERSION
    }
    elseif (Test-Path -LiteralPath $versionFile -PathType Leaf) {
        $ReleaseVersion = (Get-Content -LiteralPath $versionFile -Raw).Trim()
    }
}
if ($ReleaseVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw "ReleaseVersion must use X.X.X format. Received '$ReleaseVersion'."
}
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $projectRoot ("bin\Package\FMTPlanner-V{0}.zip" -f $ReleaseVersion)
}

$sourcePath = (Resolve-Path -LiteralPath $SourceDirectory).Path
$applicationPath = Join-Path $sourcePath 'FMTPlanner.exe'
if (-not (Test-Path -LiteralPath $applicationPath -PathType Leaf)) {
    throw "FMTPlanner.exe was not found in $sourcePath. Build Release first."
}
if ((Get-Item -LiteralPath $applicationPath).VersionInfo.FileVersion -ne "$ReleaseVersion.0") {
    throw 'Executable version does not match the requested package version.'
}

$outputFullPath = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = Split-Path $outputFullPath -Parent
if (-not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory | Out-Null
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$temporaryOutput = Join-Path $outputDirectory ('.fmtplanner-' + [Guid]::NewGuid().ToString('N') + '.zip')
$rootFolder = "FMTPlanner-V$ReleaseVersion"
$versionedExecutableName = "FMTPlanner-V$ReleaseVersion.exe"
$versionedConfigName = "$versionedExecutableName.config"
$documentationFiles = @(
    [PSCustomObject]@{
        Source = Join-Path $projectRoot 'README-FMT.md'
        Entry = "$rootFolder/README-FMT.md"
    },
    [PSCustomObject]@{
        Source = Join-Path $projectRoot 'CHANGELOG-FMT.md'
        Entry = "$rootFolder/CHANGELOG-FMT.md"
    }
)
$documentationAssetRoot = Join-Path $projectRoot 'FMT'
# Ship only embedded/public artwork, never unrelated local image drafts.
$projectXml = [xml](Get-Content -LiteralPath (Join-Path $projectRoot 'MissionPlanner.csproj') -Raw)
$publicArtwork = @($projectXml.SelectNodes('//EmbeddedResource[@Include]') |
    Where-Object { $_.Include -like 'FMT\Assets\*' } |
    ForEach-Object { [IO.Path]::GetFileName($_.Include) })
$publicArtwork += @('fmt-login-v111.png', 'fmt-splash-v111.png') # Screenshots linked by the public manual.
$guides = @('README.md', 'FrameParams/README.md', 'MQTT-EMBEDDED.md', 'SIK-SETTINGS.md', 'P400-AT-README.md',
    "RELEASE-AUDIT-V$ReleaseVersion.md", 'RELEASE-AUDIT-V1.3.5.md', 'RELEASE-AUDIT-V1.3.4.md', 'RELEASE-AUDIT-V1.3.3.md', 'RELEASE-AUDIT-V1.3.2.md', 'RELEASE-AUDIT-V1.3.1.md', 'RELEASE-AUDIT-V1.3.0.md', 'RELEASE-AUDIT-V1.2.4.md',
    'RELEASE-AUDIT-V1.2.5.md', 'RELEASE-AUDIT-V1.2.6.md',
    'GitHubIssueAudit-20261127.txt', 'FullFunction-Verification-20261127.txt',
    'Stability-Verification-20261127.txt', 'ParameterDownload-Verification-20261127.txt') | Select-Object -Unique
foreach ($guide in $guides) {
    $documentationFiles += [PSCustomObject]@{
        Source = Join-Path $documentationAssetRoot $guide
        Entry = "$rootFolder/FMT/$guide"
    }
}
foreach ($assetDirectory in 'Assets', 'ManualImages', 'ParameterAudit', 'TranslationAudit') {
    $assetPath = Join-Path $documentationAssetRoot $assetDirectory
    if (Test-Path -LiteralPath $assetPath -PathType Container) {
        foreach ($asset in Get-ChildItem -LiteralPath $assetPath -Recurse -File) {
            if ($assetDirectory -eq 'Assets' -and $publicArtwork -notcontains $asset.Name) { continue }
            $relativeAsset = $asset.FullName.Substring($projectRoot.Length).TrimStart('\', '/')
            $documentationFiles += [PSCustomObject]@{
                Source = $asset.FullName
                Entry = ($rootFolder + '/' + $relativeAsset.Replace('\', '/'))
            }
        }
    }
}
$staleMissionPlannerOutputs = @(
    'MissionPlanner.exe',
    'MissionPlanner.exe.config',
    'MissionPlanner.pdb'
)
$excludedFiles = @()
$excludedBytes = 0L

function Test-Radio923PrivateFile([string]$RelativePath) {
    $path = $RelativePath.Replace('\', '/')
    return $path -match '(?i)\.(rdu|hex|elf)$|(^|/)(\.remote-key|remote_key\.h|(?:FMT\.)?(?:USB923Updater|Radio923Setup)\.exe(?:\.config)?)$|(^|/)(?:USB923|Radio923[-_](?:v?\d|private)[^/]*|01_STLINK|02_USB_UPDATE)/'
}

function Get-ReleaseExclusionReason([string]$RelativePath) {
    if (Test-Radio923PrivateFile $RelativePath) {
        return 'private radio firmware, pairing data or update utility'
    }
    if ($RelativePath -match '(?i)(^|[\\/])(github-audit-[^\\/]+|stability-lifecycle-[^\\/]+|mission-clear-test-data|parameter-download-test-data|parameter-write-test-data)([\\/]|$)') {
        return 'isolated regression settings, signing fixtures and downloaded test data'
    }
    if ($RelativePath -match '(?i)(^|[\\/])(crash-test-[^\\/]+|Diagnostics)([\\/]|$)') {
        return 'local crash diagnostics and regression artifacts'
    }
    if ($RelativePath -match '(?i)(^|[\\/])[^\\/]*Harness\.exe(?:\.config)?$') {
        return 'offline regression test harness'
    }
    if ($RelativePath -match '(?i)^(hud-.*\.png|home-(join-.*|symbol)\.png|screen-size-.*|screen-\d+(?:\.\d+)?-\d+-\d+\.png|mode-scale-.*|mission-reset-\d+\.png|caa-update-test-[^\\/]+([\\/].*)?)$') {
        return 'local display and airspace regression artifacts'
    }
    $entryName = $rootFolder + '/' + $RelativePath.Replace('\', '/')
    if ($RelativePath -in @('README-FIRST.txt', 'RELEASE-MANIFEST.txt') -or
        @($documentationFiles | Where-Object { $_.Entry -eq $entryName }).Count -gt 0) {
        return 'documentation regenerated from release sources'
    }
    if ($RelativePath -match '(?i)(H420-source-full|\.bin$)') {
        return 'raw logs or local binary data'
    }
    if ($RelativePath -match '(?i)(frequency-tests-|P400FrequencyPlans|TestReference|FrequencyReference|preview\.png$|swarm-tab-.*\.png$|(?:resource|source)-icon\.png$|parameter-translation-audit\.json$|\.bak$|\.zip$|\.sha256$)') {
        return 'local test results and backups'
    }
    $extension = [IO.Path]::GetExtension($RelativePath)
    if ($RelativePath -match '(?i)(^|[\\/])(private-signing|tmp|logs|gmapcache|mqtt|\.git)([\\/]|$)' -or
        $RelativePath -match '(?i)(^|[\\/])(config\.xml|authkeys\.xml|settings\.json|password\.bin|\.env)$' -or
        $RelativePath -match '(?i)\.(remember-login|hud-chip)(?:\.[0-9a-f]{32}\.tmp)?$' -or
        $extension -match '(?i)^\.(dpapi|pfx|p12|key|tlog|rlog|dmp|log)$') {
        return 'private configuration, credentials, logs or test artifacts'
    }
    if ($staleMissionPlannerOutputs -contains $RelativePath) {
        return 'stale Mission Planner output'
    }
    if ($extension -ieq '.pdb') {
        return 'debug symbols'
    }
    if ($extension -ieq '.so' -or $extension -ieq '.dylib') {
        return 'non-Windows native library'
    }
    if ($RelativePath -like 'plugins\example*.cs') {
        return 'developer example plugin source'
    }
    if ($RelativePath -match '(?i)^FMTPlanner-V\d+\.\d+\.\d+(?:-IconTest)?\.exe(?:\.config)?$' -or
        $RelativePath -match '(?i)^FMTPlanner-.*-IconTest\.exe(?:\.config)?$') {
        return 'stale versioned executable copy'
    }
    return $null
}

function Get-ReleaseEntryRelativePath([string]$RelativePath) {
    if ($RelativePath -ieq 'FMTPlanner.exe') {
        return $versionedExecutableName
    }
    if ($RelativePath -ieq 'FMTPlanner.exe.config') {
        return $versionedConfigName
    }
    return $RelativePath
}

try {
    $stream = [IO.File]::Open($temporaryOutput, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new(
            $stream, [IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            $files = @()
            foreach ($runtimeFile in Get-ChildItem -LiteralPath $sourcePath -Recurse -File) {
                $relative = $runtimeFile.FullName.Substring($sourcePath.Length).TrimStart('\', '/')
                $reason = Get-ReleaseExclusionReason $relative
                if ($null -ne $reason) {
                    $excludedFiles += [PSCustomObject]@{
                        Path = $relative
                        Reason = $reason
                        Bytes = $runtimeFile.Length
                    }
                    $excludedBytes += $runtimeFile.Length
                    continue
                }
                $files += $runtimeFile
            }

            foreach ($file in $files) {
                $relativePath = $file.FullName.Substring($sourcePath.Length).TrimStart('\', '/')
                $releaseRelativePath = Get-ReleaseEntryRelativePath $relativePath
                $entryName = ($rootFolder + '/' + $releaseRelativePath.Replace('\', '/'))
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive,
                    $file.FullName,
                    $entryName,
                    [IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }

            foreach ($document in $documentationFiles) {
                if (Test-Radio923PrivateFile $document.Entry) {
                    throw "Private radio file in documentation: $($document.Entry)"
                }
                if (-not (Test-Path -LiteralPath $document.Source -PathType Leaf)) {
                    throw "Release documentation file was not found: $($document.Source)"
                }
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive,
                    $document.Source,
                    $document.Entry,
                    [IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }

            $readmeEntry = $archive.CreateEntry(
                "$rootFolder/README-FIRST.txt",
                [IO.Compression.CompressionLevel]::Optimal)
            $writer = [IO.StreamWriter]::new($readmeEntry.Open(), [Text.UTF8Encoding]::new($true))
            try {
                $writer.WriteLine('FMTPlanner V' + $ReleaseVersion)
                if ($Candidate) { $writer.WriteLine('LOCAL CANDIDATE: not a validated stable release; outstanding release checks remain.') }
                $writer.WriteLine('')
                $writer.WriteLine('1. Extract this ZIP to a normal local folder.')
                $writer.WriteLine('2. Run ' + $versionedExecutableName + '.')
                $writer.WriteLine('3. Do not run files directly from inside the ZIP viewer.')
                $writer.WriteLine('4. Open README-FMT.md for the Traditional Chinese illustrated user manual.')
                $writer.WriteLine('')
                $writer.WriteLine('Publisher: FMT飛貓科技')
                $writer.WriteLine('Website: https://www.feimaotec.com')
                $writer.WriteLine('')
                $writer.WriteLine('This portable ZIP avoids self-extracting launchers that can trigger antivirus heuristics.')
            }
            finally {
                $writer.Dispose()
            }

            $manifestEntry = $archive.CreateEntry(
                "$rootFolder/RELEASE-MANIFEST.txt",
                [IO.Compression.CompressionLevel]::Optimal)
            $manifestWriter = [IO.StreamWriter]::new($manifestEntry.Open(), [Text.UTF8Encoding]::new($true))
            try {
                if ($Candidate) { $manifestWriter.WriteLine('FMTPlanner Windows local candidate package manifest') }
                else { $manifestWriter.WriteLine('FMTPlanner Windows stable package manifest') }
                $manifestWriter.WriteLine('Version: ' + $ReleaseVersion)
                $manifestWriter.WriteLine('Runtime files: ' + $files.Count)
                $manifestWriter.WriteLine('Excluded non-runtime/developer files: ' + $excludedFiles.Count)
                $manifestWriter.WriteLine('Excluded bytes: ' + $excludedBytes)
                $manifestWriter.WriteLine('')
                $manifestWriter.WriteLine('Exclusion policy:')
                $manifestWriter.WriteLine('- PDB debug symbols are retained in build output, not in the public ZIP.')
                $manifestWriter.WriteLine('- macOS/Linux .dylib/.so files are not included in the Windows ZIP.')
                $manifestWriter.WriteLine('- plugins/example*.cs developer samples remain in source control, not in the stable ZIP.')
                $manifestWriter.WriteLine('- Operational DLL plugins, drivers, maps, languages and scripts remain bundled.')
            }
            finally {
                $manifestWriter.Dispose()
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }

    Move-Item -LiteralPath $temporaryOutput -Destination $outputFullPath -Force
    $outputFile = Get-Item -LiteralPath $outputFullPath
    [PSCustomObject]@{
        Output = $outputFile.FullName
        Packaging = 'Portable ZIP (no self-extracting launcher)'
        FilesBundled = $files.Count + $documentationFiles.Count + 2
        FilesExcluded = $excludedFiles.Count
        BytesExcluded = $excludedBytes
        SizeBytes = $outputFile.Length
        SHA256 = (Get-FileHash -LiteralPath $outputFullPath -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
finally {
    if (Test-Path -LiteralPath $temporaryOutput -PathType Leaf) {
        Remove-Item -LiteralPath $temporaryOutput -Force -ErrorAction SilentlyContinue
    }
}
