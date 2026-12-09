param([string]$Directory = 'bin/ParameterChineseFullTest/net461',
      [string]$CachedMetadataPath = 'C:/ProgramData/Mission Planner/ArduCopter.apm.pdef.xml')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path "$Directory/FMTPlanner.exe"))
$type = $assembly.GetType('MissionPlanner.GCSViews.ConfigurationView.ConfigRawParams')
$flags = [Reflection.BindingFlags]'NonPublic,Static'
$describe = $type.GetMethod('GetFmtTooltipDescription', $flags)
$options = $type.GetMethod('LocalizeFmtOptions', $flags)
$culture = [Threading.Thread]::CurrentThread.CurrentUICulture
try {
    [Threading.Thread]::CurrentThread.CurrentUICulture = [Globalization.CultureInfo]::GetCultureInfo('zh-TW')
    $english = 'Capacity of the battery in mAh when full'
    $translated = $describe.Invoke($null, @('BATT_CAPACITY', $english))
    if ($translated -eq $english -or !$translated.Contains($english)) { throw 'Description must contain translation and original' }
    $unknown = 'An unfamiliar firmware restriction: do not exceed 12.'
    if (!$describe.Invoke($null, @('NEW_PARAM', $unknown)).Contains($unknown)) { throw 'Unknown restriction lost' }
    $source = '-1:None,0:Disabled,1:Enabled,0.15:Default,99:Unrecognized firmware option'
    $result = $options.Invoke($null, @($source))
    $oldKeys = ($source.Split(',') | ForEach-Object { $_.Split(':')[0] }) -join ','
    $newKeys = ($result.Split(',') | ForEach-Object { $_.Split(':')[0] }) -join ','
    if ($oldKeys -ne $newKeys -or !$result.Contains('99:Unrecognized firmware option') -or $result -eq $source) { throw 'Option translation changed keys or unknown text' }
    'PASS: Chinese descriptions preserve original; unknown descriptions and numeric option keys preserved'
    [xml]$metadata = Get-Content ParameterMetaDataBackup.xml -Raw -Encoding UTF8
    $sources = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($node in $metadata.SelectNodes('//Description')) { $sources.Add($node.InnerText) | Out-Null }
    $cached = $null
    if ($CachedMetadataPath -and (Test-Path -LiteralPath $CachedMetadataPath)) {
        [xml]$cached = Get-Content -LiteralPath $CachedMetadataPath -Raw -Encoding UTF8
    }
    $translations = $type.GetField('FmtDescriptionTranslations', $flags).GetValue($null)
    $missing = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($key in $translations.Keys) {
        if (!$sources.Contains($key)) { [void]$missing.Add($key) }
    }
    foreach ($file in Get-ChildItem (Join-Path $PSScriptRoot '../ExtLibs/Utilities/ParameterMetadata') -Filter '*.apm.pdef.xml.gz') {
        if (!$missing.Count) { break }
        $stream = [IO.File]::OpenRead($file.FullName)
        try {
            $gzip = [IO.Compression.GZipStream]::new($stream, [IO.Compression.CompressionMode]::Decompress)
            try {
                $reader = [Xml.XmlReader]::Create($gzip)
                try {
                    while ($missing.Count -and $reader.ReadToFollowing('param')) {
                        [void]$missing.Remove($reader.GetAttribute('documentation'))
                    }
                } finally { $reader.Dispose() }
            } finally { $gzip.Dispose() }
        } finally { $stream.Dispose() }
    }
    # Some historical descriptions predate the bundled XML. Only the archived English keys are source evidence.
    $historical = $missing.Count
    if ($historical) {
        [Reflection.Assembly]::LoadFrom((Resolve-Path "$Directory/Newtonsoft.Json.dll")) | Out-Null
        $catalog = [Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Localization/Parameters.zh-TW.draft.json')))
        foreach ($entry in $catalog.Properties()) { [void]$missing.Remove($entry.Name) }
    }
    if ($missing.Count) { throw "Missing metadata source: $($missing -join '; ')" }
    "PASS: $($translations.Count - $historical) translation sources match bundled metadata; $historical match historical English source keys"
    $display = $type.GetMethod('GetFmtDisplayDescription', $flags)
    $option = $type.GetMethod('LocalizeFmtOption', $flags)
    $ek3 = @($metadata.Params.ArduCopter2.ChildNodes | Where-Object Name -like 'EK3_*')
    foreach ($node in $ek3) {
        $sourceDescription = [string]$node.Description
        $text = $display.Invoke($null, @([string]$node.Name, $sourceDescription))
        if ($text.Contains('機譯')) { throw "Unreviewed draft displayed: $($node.Name)" }
        foreach ($list in @([string]$node.Values, [string]$node.Bitmask)) {
            foreach ($entry in $list.Split(',')) {
                $colon = $entry.IndexOf(':')
                if ($colon -lt 0) { continue }
                $label = $entry.Substring($colon + 1).Trim()
                $local = $option.Invoke($null, @($label))
                if ($local.Contains('機譯')) { throw "Unreviewed option displayed: $label" }
            }
        }
    }
    "PASS: $($ek3.Count) bundled EK3 entries exclude machine drafts; technical labels and unreviewed prose may remain English"
    if ($cached) {
        $cachedEk3 = $cached.SelectNodes('//param[starts-with(@name,"EK3_")]')
        foreach ($node in $cachedEk3) {
            $sourceDescription = [string]$node.documentation
            if ($display.Invoke($null, @([string]$node.name, $sourceDescription)).Contains('機譯')) { throw "Unreviewed cached parameter: $($node.name)" }
            $labels = @($node.values.value | ForEach-Object { $_.InnerText })
            foreach ($field in @($node.field | Where-Object name -eq 'Bitmask')) {
                $labels += @($field.InnerText.Split(',') | ForEach-Object { $_.Substring($_.IndexOf(':') + 1).Trim() })
            }
            foreach ($label in $labels) {
                if ($label -and $option.Invoke($null, @([string]$label)).Contains('機譯')) { throw "Unreviewed cached option: $label" }
            }
        }
        "PASS: $($cachedEk3.Count) cached EK3 entries use dictionary text or original English, not machine drafts"
        $allParameters = $cached.SelectNodes('//param')
        $draftCount = 0
        $humanCount = 0
        foreach ($node in $allParameters) {
            $sourceDescription = [string]$node.documentation
            if ([string]::IsNullOrWhiteSpace($sourceDescription)) { continue }
            $local = $display.Invoke($null, @([string]$node.name, $sourceDescription))
            if ($local.Contains('機譯')) { throw "Unreviewed full-table translation: $($node.name)" }
            if ($local -eq $sourceDescription) { $draftCount++ } else { $humanCount++ }
        }
        "PASS: full table has $humanCount dictionary descriptions and $draftCount original-English fallbacks (not a semantic-completeness claim)"
    }
    $draftType = $assembly.GetType('MissionPlanner.FMT.FmtParameterDrafts')
    $draftTranslate = $draftType.GetMethod('Translate', $flags)
    foreach ($literal in @('0','115200','1.5MBaud','10Hz','-1','0.15','50%')) {
        if ($draftTranslate.Invoke($null, @($literal)) -ne $literal) { throw "Numeric or unit label changed: $literal" }
    }
    'PASS: numeric and unit-only labels preserved exactly'
    [Threading.Thread]::CurrentThread.CurrentUICulture = [Globalization.CultureInfo]::GetCultureInfo('en-US')
    if ($describe.Invoke($null, @('BATT_CAPACITY', $english)) -ne $english -or $options.Invoke($null, @($source)) -ne $source) { throw 'English locale changed' }
    'PASS: English locale unchanged'
} finally { [Threading.Thread]::CurrentThread.CurrentUICulture = $culture }
