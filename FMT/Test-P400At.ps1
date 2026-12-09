param([string]$Directory = 'bin/P400AtTest/net461')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$exe = (Resolve-Path "$Directory/FMTPlanner.exe").Path
[Reflection.Assembly]::LoadFrom($exe) | Out-Null
Set-Location (Split-Path $exe)
# Windows PowerShell Add-Type assumes DLL metadata references.
Copy-Item -LiteralPath $exe -Destination 'P400TestReference.dll' -Force
Add-Type -ReferencedAssemblies @((Join-Path (Get-Location) 'P400TestReference.dll'), 'System.Core.dll') -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Threading;
using MissionPlanner.FMT;
public class FakeP400 : IP400Transport {
    public List<string> Commands = new List<string>();
    public Dictionary<int,string> Values = new Dictionary<int,string>();
    public string Identity = "P400";
    public string Fault = "";
    string pending = "";
    public FakeP400() { foreach(int n in P400AtClient.Registers) Values[n]="1"; Values[128]="2"; Values[101]="2"; Values[108]="20"; }
    public void Write(string text) {
        string c=text.Trim(); Commands.Add(c);
        if(Fault=="timeout" && c=="AT") return;
        string result="";
        if(c=="ATI1") result=Identity;
        if(c.StartsWith("ATS")) {
            int end=c.IndexOfAny(new char[]{'?','='}); int n=int.Parse(c.Substring(3,end-3));
            if(c=="ATS128?" && Fault=="mode-unsupported") {pending="ERROR\r\n"; return;}
            if(c.Contains("=")) {
                if(Fault=="reject") {pending="ERROR\r\n"; return;}
                if(Fault=="timeout-set") return;
                if(Fault!="mismatch") Values[n]=c.Substring(end+1)+(Fault=="channel"&&(n==131||n==132)?"-840.125000":"");
            } else result=Values[n];
        }
        if(c=="AT&W" && Fault=="save-reject") {pending="ERROR\r\n"; return;}
        pending=c+"\r\n"+result+"\r\nOK\r\n";
    }
    public string ReadExisting(){string r=pending;pending="";return r;}
    public void Dispose(){}
}
public static class P400Tests {
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS: "+name);}
    public static void Run(){
        Check(P400AtClient.IsValid(2,102,7)&&P400AtClient.IsValid(2,102,15),"baud outside manual range can reach device");
        foreach(int reg in new[]{102,110,116,128,142,150,151,153,213,217}) {
            var wire=new FakeP400(); wire.Values[151]="200";
            var client=new P400AtClient(wire,null);client.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();
            var entry=client.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult().Find(s=>s.Register==reg);
            entry.Proposed=reg==151?"300":reg==128?"0":"2";
            if(reg==153)entry.Proposed="0";
            client.WriteAndSaveAsync(new List<P400Setting>{entry},CancellationToken.None).GetAwaiter().GetResult();
            Check(entry.Editable&&wire.Commands.Contains("AT&W"),"documented editable S"+reg);
        }
        Check(P400AtClient.IsValid(0,125,2)&&P400AtClient.IsValid(0,131,63)&&P400AtClient.IsValid(0,132,0)&&P400AtClient.IsValid(2,131,1),"mode does not restrict settings");
        var serialWire=new FakeP400();var serialClient=new P400AtClient(serialWire,null);
        serialClient.EnterAsync(false,CancellationToken.None).GetAwaiter().GetResult();
        var serialEntry=serialClient.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult().Find(s=>s.Register==102);serialEntry.Proposed="7";
        bool serialBlocked=false;try{serialClient.WriteAndSaveAsync(new List<P400Setting>{serialEntry},CancellationToken.None).GetAwaiter().GetResult();}catch(InvalidOperationException){serialBlocked=true;}
        Check(!serialBlocked&&serialWire.Commands.Contains("ATS102=7")&&serialWire.Commands.Contains("AT&W"),"baud write works after normal AT entry");
        Check(P400AtClient.IsValid(0,104,100),"network ID editable in NB");
        Check(P400AtClient.IsValid(2,108,33),"power value decided by device");
        Check(P400AtClient.IsValid(2,103,7),"unlisted link-rate editable");
        Check(P400AtClient.IsValid(2,104,4000000000L),"network ID supports unsigned range");
        bool invalid=false;try{P400AtClient.NumericValue("1\rAT&W");}catch(FormatException){invalid=true;}
        Check(invalid,"command injection rejected");
        foreach(string fault in new[]{"", "reject", "mismatch"}) {
            var wire=new FakeP400();var c=new P400AtClient(wire,null);
            c.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();
            var values=c.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult();
            var item=values.Find(s=>s.Register==104); item.Proposed="42";
            wire.Fault=fault;bool failed=false;
            try{c.WriteAndSaveAsync(new List<P400Setting>{item},CancellationToken.None).GetAwaiter().GetResult();}catch(Exception){failed=true;}
            Check(fault=="" ? !failed && wire.Commands.Contains("AT&W") && !c.Unsaved : failed && !wire.Commands.Contains("AT&W") && c.Unsaved,"write/save scenario: "+(fault==""?"success":fault));
            if(fault=="") {c.ReturnToDataAsync(CancellationToken.None).GetAwaiter().GetResult();Check(wire.Commands.Contains("ATA")&&!c.Ready,"explicit DATA exit");}
            c.Dispose();
        }
        var wrong=new FakeP400{Identity="P900"};var bad=new P400AtClient(wrong,null);bool blocked=false;
        try{bad.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();}catch(InvalidOperationException){blocked=true;}
        Check(!blocked&&bad.Ready&&!wrong.Commands.Contains("AT&W"),"AT identity is displayed without a model allowlist");
        var timeout=new FakeP400{Fault="timeout"};var tc=new P400AtClient(timeout,null);blocked=false;
        try{tc.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();}catch(TimeoutException){blocked=true;}
        Check(blocked&&!tc.Ready,"bounded timeout");
        var cancel=new CancellationTokenSource();cancel.Cancel();var cw=new FakeP400();blocked=false;
        try{new P400AtClient(cw,null).EnterAsync(false,cancel.Token).GetAwaiter().GetResult();}catch(OperationCanceledException){blocked=true;}
        Check(blocked&&cw.Commands.Count==0,"cancel before escape sends nothing");
        var denied=new FakeP400();blocked=false;
        try{new P400AtClient(denied,()=>{throw new InvalidOperationException();}).EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();}catch(InvalidOperationException){blocked=true;}
        Check(blocked&&denied.Commands.Count==0,"telemetry guard sends nothing");
        foreach(string fault in new[]{"", "reject"}) {
            var pw=new FakeP400(); pw.Values[107]="****";
            var pc=new P400AtClient(pw,null);pc.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();
            var pi=pc.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult().Find(s=>s.Register==107);
            Check(pi.Editable&&pi.Value=="****"&&pi.Proposed=="","masked password is editable without default write");
            pi.Proposed="Test_Key-123";pw.Fault=fault; string error="";
            try{pc.WriteAndSaveAsync(new List<P400Setting>{pi},CancellationToken.None).GetAwaiter().GetResult();}catch(Exception ex){error=ex.Message;}
            Check(fault=="" ? error==""&&pw.Commands.Contains("AT&W") : error!=""&&!error.Contains(pi.Proposed)&&!pw.Commands.Contains("AT&W"),"password acknowledgement or redacted rejection");
        }
        foreach(string value in new[]{"abc\rAT&W","abc;AT&W","","abc\u0000"}) {
            bool rejected=false;try{P400AtClient.ValidatePassword(value);}catch(FormatException){rejected=true;}
            Check(rejected,"invalid command framing rejected");
        }
        P400AtClient.ValidatePassword(new string('a',32));
        Check(true,"password length is left to firmware");

        foreach(int mode in new[]{0,1,2,3,99}) {
            var wire=new FakeP400{Identity="p400-840"}; wire.Values[128]=mode.ToString();
            wire.Values[131]="1-000.000000";wire.Values[132]="1-000.000000";
            var client=new P400AtClient(wire,null);client.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();
            var settings=client.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult();
            Check(settings.TrueForAll(s=>s.Editable==(s.Register!=123&&s.Register!=124)),"only RSSI read-only for mode "+mode);
            var changes=new List<P400Setting>();
            foreach(int reg in new[]{102,108,154,105,101,150,133,128,142}) {
                var entry=settings.Find(s=>s.Register==reg);
                entry.Proposed=reg==108?"45":reg==102?"99":reg==101||reg==133?"0":reg==150?"1":reg==128?"3":"7";
                changes.Add(entry);
            }
            client.WriteAndSaveAsync(changes,CancellationToken.None).GetAwaiter().GetResult();
            Check(wire.Commands.Contains("ATS102=99")&&wire.Commands.Contains("ATS108=45")&&wire.Commands.Contains("ATS154=7")&&wire.Commands.Contains("AT&W"),"engineering batch saved for mode "+mode);
            Check(wire.Commands.IndexOf("ATS154=7")<wire.Commands.IndexOf("ATS102=99"),"connection changes ordered last for mode "+mode);
            client.Dispose();
        }
        foreach(string fault in new[]{"channel","reject","mismatch","save-reject","timeout-set","changed","malformed"}) {
            var wire=new FakeP400{Identity="p400-840"};wire.Values[128]="3";wire.Values[131]="1-000.000000";
            var client=new P400AtClient(wire,null);client.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();
            var item=client.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult().Find(s=>s.Register==131);
            Check(item.Editable&&item.Value=="1-000.000000"&&item.Proposed=="1","composite channel preserves raw readback and editable code");
            item.Proposed=fault=="malformed"?"2\rAT&W":"2";wire.Fault=fault;
            if(fault=="changed")wire.Values[131]="8-840.000000";
            bool failed=false;try{client.WriteAndSaveAsync(new List<P400Setting>{item},CancellationToken.None).GetAwaiter().GetResult();}catch(Exception){failed=true;}
            if(fault=="channel") Check(!failed&&!client.Unsaved&&wire.Commands.Contains("AT&W"),"composite channel verifies and saves");
            else if(fault=="changed"||fault=="malformed") Check(failed&&!wire.Commands.Exists(s=>s.StartsWith("ATS131="))&&!wire.Commands.Contains("AT&W"),"no partial commands for "+fault);
            else Check(failed&&client.Unsaved&&(fault=="save-reject"||!wire.Commands.Contains("AT&W")),"failure reported without false success: "+fault);
            if(fault=="timeout-set") Check(!client.Ready,"transport timeout requires framing recovery");
            client.Dispose();
        }
        Check(!P400AtClient.MatchesReadback(131,"2-840.000000","1")&&!P400AtClient.MatchesReadback(108,"45 dBm","45"),"unrecognized or different readbacks never claim success");
        var noModeWire=new FakeP400{Fault="mode-unsupported"};
        var noModeClient=new P400AtClient(noModeWire,null);noModeClient.EnterAsync(true,CancellationToken.None).GetAwaiter().GetResult();
        var noModeSettings=noModeClient.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult();
        var noModePower=noModeSettings.Find(s=>s.Register==108);noModePower.Proposed="33";
        noModeClient.WriteAndSaveAsync(new List<P400Setting>{noModePower},CancellationToken.None).GetAwaiter().GetResult();
        Check(noModeClient.Mode==-1&&!noModeSettings.Find(s=>s.Register==128).Editable&&noModeWire.Commands.Contains("ATS108=33")&&noModeWire.Commands.Contains("AT&W"),"unreadable mode does not block other settings");
        noModeClient.Dispose();
    }
}
'@
[P400Tests]::Run()
$page = New-Object MissionPlanner.GCSViews.ConfigurationView.ConfigP400
if ($page.Controls.Count -eq 0) { throw 'Page did not load' }
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$wire = New-Object FakeP400
$wire.Values[107] = '****'
$client = New-Object MissionPlanner.FMT.P400AtClient($wire, $null)
$client.EnterAsync($true, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
$page.GetType().GetField('client',$flags).SetValue($page,$client)
$cts = New-Object Threading.CancellationTokenSource
$page.GetType().GetField('cancellation',$flags).SetValue($page,$cts)
$page.GetType().GetMethod('ReadAsync',$flags).Invoke($page,@()).GetAwaiter().GetResult()
$left = $page.GetType().GetField('grid',$flags).GetValue($page)
$right = $page.GetType().GetField('rightGrid',$flags).GetValue($page)
if ($left.Rows.Count -ne 12 -or $right.Rows.Count -ne 15) { throw 'AT&V column counts' }
if ($left.Rows[0].Tag.Register -ne 101 -or $right.Rows[0].Tag.Register -ne 102 -or $right.Rows[11].Tag.Register -ne 128) { throw 'AT&V ordering' }
foreach ($table in @($left,$right)) {
    foreach ($row in $table.Rows) {
        if ($row.Cells['proposed'] -is [Windows.Forms.DataGridViewComboBoxCell]) {
            if ($row.Cells['proposed'].Value -notmatch '^\d+$') { throw 'Dropdown must retain numeric protocol code' }
            if (-not $row.Tag.Editable) { throw 'Read-only field became editable' }
        }
    }
}
'PASS: AT&V two-column order and input construction'
foreach ($table in @($left,$right)) {
    foreach ($row in $table.Rows) {
        if ([string]::IsNullOrWhiteSpace($row.Cells['default'].Value)) { throw 'Missing manual default annotation' }
        if ($row.Cells['default'].Value -ne [MissionPlanner.FMT.P400SettingInfo]::ManualDefault(2,$row.Tag.Register)) { throw 'Default replaced with live value' }
        if ($row.Tag.Register -eq 107 -and (!$row.Tag.Editable -or $row.Tag.Value -ne '****' -or $row.Tag.Proposed -ne '' -or $row.Cells['proposed'] -isnot [Windows.Forms.DataGridViewButtonCell])) { throw 'Password masked editor missing' }
    }
}
if ([MissionPlanner.FMT.P400SettingInfo]::ManualDefault(2,154) -match '\d') { throw 'Invented S154 default' }
if ([MissionPlanner.FMT.P400SettingInfo]::ManualDefault(0,158) -eq [MissionPlanner.FMT.P400SettingInfo]::ManualDefault(2,158)) { throw 'FEC modes mixed' }
'PASS: manual defaults independent of readback; S107 strings; unknown S154; NB/FH defaults'
foreach ($mode in @(3,99)) {
    $wire.Values[128] = [string]$mode
    $wire.Values[131] = '1-000.000000'
    $wire.Values[132] = '1-000.000000'
    $wire.Values[108] = '33'
    $page.GetType().GetMethod('ReadAsync',$flags).Invoke($page,@()).GetAwaiter().GetResult()
    foreach ($table in @($left,$right)) {
        foreach ($row in $table.Rows) {
            $measurement=$row.Tag.Register -in @(123,124)
            if ($row.Cells['proposed'].ReadOnly -ne $measurement) { throw "Incorrect engineering edit state S$($row.Tag.Register) mode $mode" }
            if (!$measurement -and $row.Tag.Register -ne 107 -and $row.Cells['proposed'] -isnot [Windows.Forms.DataGridViewTextBoxCell]) { throw 'Engineering field must allow direct input' }
        }
    }
}
$wire.Values[128]='3'
$page.GetType().GetMethod('ReadAsync',$flags).Invoke($page,@()).GetAwaiter().GetResult()
$page.GetType().GetMethod('UpdateButtons',$flags).Invoke($page,@())
if (!$page.GetType().GetField('write',$flags).GetValue($page).Enabled) { throw 'Engineering write button disabled for connected mode 3' }
'PASS: engineering write button enabled after mode 3 settings load'
'PASS: mode 3 and future mode 99 retain direct numeric input; RSSI measurements remain read-only'
$page.Size = New-Object Drawing.Size 1800,900
$page.CreateControl()
$page.PerformLayout()
$image = New-Object Drawing.Bitmap 1800,900
$page.DrawToBitmap($image, (New-Object Drawing.Rectangle 0,0,1800,900))
$image.Save((Join-Path (Get-Location) 'P400-settings-preview.png'))
$image.Dispose()
$page.Dispose()
$cts.Dispose()
'PASS: settings page constructs/disposes without hardware'
