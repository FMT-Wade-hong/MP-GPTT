param([string]$Directory = 'bin/SwarmMenu/net461')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Test-RoverChinese.ps1" -Directory $Directory
$swarmType = $assembly.GetType('MissionPlanner.GCSViews.ConfigurationView.ConfigFmtSwarm',$true)
$page = [Activator]::CreateInstance($swarmType)
$hostForm = New-Object Windows.Forms.Form
try {
    $hostForm.ClientSize = New-Object Drawing.Size 1020,570
    $hostForm.ShowInTaskbar = $false
    $hostForm.StartPosition = 'Manual'
    $hostForm.Location = New-Object Drawing.Point -32000,-32000
    $page.Dock = 'Fill'
    $hostForm.Controls.Add($page)
    $hostForm.Show()
    $page.Activate()
    [Windows.Forms.Application]::DoEvents()
    $fields = [Reflection.BindingFlags]'Instance,NonPublic'
    $button = $swarmType.GetField('formation',$fields).GetValue($page)
    if ($button.Enabled) { throw 'Swarm control enabled without a connected autopilot' }
    $label = $swarmType.GetField('status',$fields).GetValue($page)
    if ([string]::IsNullOrWhiteSpace($label.Text)) { throw 'Missing status' }
    $bitmap = New-Object Drawing.Bitmap $hostForm.Width,$hostForm.Height
    try { $hostForm.DrawToBitmap($bitmap,(New-Object Drawing.Rectangle 0,0,$hostForm.Width,$hostForm.Height)); $bitmap.Save((Join-Path (Resolve-Path $Directory) 'swarm-menu-preview.png')) }
    finally { $bitmap.Dispose() }
    # Inspect the built navigation instead of matching a specific C# if statement.
    $software = $assembly.GetType('MissionPlanner.GCSViews.SoftwareConfig',$true)
    $comms = [Reflection.Assembly]::LoadFrom((Join-Path $binaryDirectory 'MissionPlanner.Comms.dll'))
    $link = [MissionPlanner.MainV2]::comPort
    $stream = [Activator]::CreateInstance($comms.GetType('MissionPlanner.Comms.CommsInjection',$true))
    $link.BaseStream = $stream
    try {
        foreach ($state in 'disconnected','loading','complete') {
            if ($state -eq 'disconnected') { $stream.Close() }
            elseif (!$stream.IsOpen) { $stream.Open() }
            $link.MAV.param.TotalReported = $link.MAV.param.TotalReceived + [int]($state -ne 'complete')
            $settings = [Activator]::CreateInstance($software)
            try {
                if ($settings.isConnected -ne ($state -ne 'disconnected') -or
                    $settings.gotAllParams -ne ($state -eq 'complete')) { throw "Bad test setup for $state" }
                $null = $settings.Handle
                $view = $software.GetField('backstageView',$fields).GetValue($settings)
                $entries = @($view.Pages | Where-Object { $_.PageType -eq $swarmType })
                if ($entries.Count -ne 1) { throw "Expected one swarm menu while $state, found $($entries.Count)" }
            } finally { $settings.Dispose() }
        }
    } finally { $stream.Dispose() }
    'PASS: swarm menu present exactly once when disconnected, loading or complete; disconnected control disabled; offline preview rendered'
} finally { $hostForm.Dispose() }
