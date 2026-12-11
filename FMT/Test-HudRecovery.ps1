param([string]$Directory = 'bin/HudRecovery130/net472')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Test-RoverChinese.ps1" -Directory $Directory
$controls = [Reflection.Assembly]::LoadFrom((Join-Path $binaryDirectory 'MissionPlanner.Controls.dll'))
$hudType = $controls.GetType('MissionPlanner.Controls.HUD', $true)
$instanceFields = [Reflection.BindingFlags]'Instance,NonPublic'
$contextField = $hudType.BaseType.GetField('_context', $instanceFields)
$countDate = $hudType.GetField('countdate', $instanceFields)
$paintTime = $hudType.GetField('lastPaintTimestamp', $instanceFields)
if (!$contextField -or !$countDate -or !$paintTime) { throw 'HUD recovery test fields not found.' }

Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;

public sealed class ClosedHudOutput : StringWriter {
    public bool Attempted;
    public override void WriteLine(string text) {
        Attempted = true;
        throw new IOException("Simulated closed console");
    }
}

// Intercept just one OpenTK operation. All other operations use the real context.
public sealed class HudFaultContext : RealProxy {
    readonly object original;
    readonly string fault;
    public bool Triggered;
    public HudFaultContext(object hud, FieldInfo field, string method) : base(field.FieldType) {
        original = field.GetValue(hud);
        fault = method;
        field.SetValue(hud, GetTransparentProxy());
    }
    public override IMessage Invoke(IMessage message) {
        var call = (IMethodCallMessage)message;
        if (call.MethodName == fault) {
            Triggered = true;
            return new ReturnMessage(new InvalidOperationException("Simulated GL " + fault + " failure"), call);
        }
        var result = call.MethodBase.Invoke(original, call.Args);
        return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
    }
}
'@

function Assert-HudRepaint($Hud, [string]$Step) {
    # Observe actual JPEG publication, not the number of requested repaints.
    $previous = $Hud.streamjpg
    Start-Sleep -Milliseconds 55
    $Hud.roll += 5
    $Hud.pitch += 1
    $Hud.alt += 10
    $Hud.Update()
    if ([object]::ReferenceEquals($Hud.streamjpg, $previous) -or !$Hud.streamjpg.Length) {
        throw "HUD did not publish a new frame during $Step"
    }
}

foreach ($scenario in 'GDI', 'MakeCurrent', 'SwapBuffers', 'Update') {
    $form = New-Object Windows.Forms.Form
    $hud = [Activator]::CreateInstance($hudType)
    $gpu = $scenario -ne 'GDI'
    try {
        $form.ShowInTaskbar = $false
        $form.StartPosition = 'Manual'
        $form.Location = [Drawing.Point]::new(-30000, -30000)
        $form.ClientSize = [Drawing.Size]::new(480, 360)
        $hud.opengl = $gpu
        $hud.streamjpgenable = $true
        $hud.Size = $form.ClientSize
        $form.Controls.Add($hud)
        $form.Show()
        [Windows.Forms.Application]::DoEvents()
        Assert-HudRepaint $hud 'initial drawing'
        $hud.Hide()
        $hud.Show()
        $hud.Size = [Drawing.Size]::new(460, 345)
        $countDate.SetValue($hud, [DateTime]::Now.AddMinutes(3).AddSeconds(2))
        Assert-HudRepaint $hud 'show, resize and future wall-clock time'
        $stamp = $paintTime.GetValue($hud)
        if ($stamp -le 0 -or $stamp -gt [Diagnostics.Stopwatch]::GetTimestamp()) { throw 'Invalid monotonic paint time.' }

        $originalOutput = [Console]::Out
        $closed = [ClosedHudOutput]::new()
        try {
            [Console]::SetOut($closed)
            $countDate.SetValue($hud, [DateTime]::Now.AddSeconds(-2))
            Assert-HudRepaint $hud 'closed console'
        } finally { [Console]::SetOut($originalOutput) }
        if (!$closed.Attempted) { throw 'Diagnostic failure was not exercised.' }
        Assert-HudRepaint $hud 'restored console'
        if ($hud.opengl -ne $gpu) { throw "Unexpected renderer before $scenario" }

        if ($gpu) {
            $context = $contextField.GetValue($hud)
            $failure = [HudFaultContext]::new($hud, $contextField, $scenario)
            try {
                if ($scenario -eq 'Update') { $hud.Size = [Drawing.Size]::new(420, 315) }
                Assert-HudRepaint $hud $scenario
                if (!$failure.Triggered -or $hud.opengl) { throw "No GDI fallback after $scenario" }
            } finally { $contextField.SetValue($hud, $context) }
            $hud.Size = [Drawing.Size]::new(440, 330)
            Assert-HudRepaint $hud 'resize after GDI fallback'
        }
    } finally { $form.Dispose(); $hud.Dispose() }
    if ($gpu -and !$context.IsDisposed) { throw "Context retained after $scenario" }
    "PASS HUD $scenario, frame publication and cleanup"
}
