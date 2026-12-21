param([string]$Directory='bin/FirmwareDetect131/net472', [string]$ManifestPath)
$ErrorActionPreference='Stop'
$dir=(Resolve-Path -LiteralPath $Directory).Path
# Windows PowerShell doesn't apply the executable's System.IO.Ports binding redirect.
Add-Type -TypeDefinition @'
public static class FirmwareTestPorts {
    public static void Bind(string path) {
        var ports = System.Reflection.Assembly.LoadFrom(path);
        System.AppDomain.CurrentDomain.AssemblyResolve += (s,e) =>
            new System.Reflection.AssemblyName(e.Name).Name == "System.IO.Ports" ? ports : null;
    }
}
'@
[FirmwareTestPorts]::Bind((Join-Path $dir 'System.IO.Ports.dll'))
foreach ($dll in 'Newtonsoft.Json.dll','MissionPlanner.ArduPilot.dll','MissionPlanner.Comms.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $dir $dll))
}
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $dir 'FMTPlanner.exe'))
$ports=$assembly.GetType('MissionPlanner.FMT.FmtFirmwarePort',$true)
$page=$assembly.GetType('MissionPlanner.GCSViews.ConfigurationView.ConfigFirmwareManifest',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Static'
function Assert-FirmwareDetection($condition, $message) {
    if (!$condition) { throw $message }
    Write-Output "PASS $message"
}

# Composite MAVLink + SLCAN and the separate USB identity during boot.
$application=[MissionPlanner.ArduPilot.DeviceInfo]@{name='COM82'; board='ARKV6X-bdshot'; description='ArduPilot MAVLink'; hardwareid='USB\VID_1209&PID_5740&REV_0200&MI_00'; usbLocation='socket1'}
$can=[MissionPlanner.ArduPilot.DeviceInfo]@{name='COM81'; board='ARKV6X-bdshot'; description='ArduPilot SLCAN'; usbLocation='socket1'}
$loader=[MissionPlanner.ArduPilot.DeviceInfo]@{name='COM51'; board='ARK BL FMU v6X.x'; hardwareid='USB\VID_3185&PID_0039&REV_0101'; usbLocation='socket1'}
$other=[MissionPlanner.ArduPilot.DeviceInfo]@{name='COM9'; board='ARKV6X'; usbLocation='socket2'}
$live=[MissionPlanner.ArduPilot.DeviceInfo[]]@($can,$other,$application,$application)
$resolve=$ports.GetMethod('Resolve',$flags)
$candidates=$ports.GetMethod('Candidates',$flags).Invoke($null,(,$live))
Assert-FirmwareDetection ($candidates.Count -eq 2) 'deduplicates ports and ignores SLCAN'
Assert-FirmwareDetection ($ports.GetMethod('Preferred',$flags).Invoke($null,@($candidates,'com82')).name -eq 'COM82') 'selected port wins over first enumerated board'
Assert-FirmwareDetection ($null -eq $ports.GetMethod('Preferred',$flags).Invoke($null,@($candidates,'COM51'))) 'missing selection requires an explicit choice among multiple boards'
$remaining=$ports.GetMethod('Candidates',$flags).Invoke($null,(,[MissionPlanner.ArduPilot.DeviceInfo[]]@($other)))
Assert-FirmwareDetection ($null -eq $ports.GetMethod('Preferred',$flags).Invoke($null,@($remaining,'COM51'))) 'unplugging selected port cannot silently select remaining board'
Assert-FirmwareDetection ($resolve.Invoke($null,@($loader,$live)) -eq 'COM82') 'bootloader to MAVLink on the original socket'
Assert-FirmwareDetection ($resolve.Invoke($null,@($application,[MissionPlanner.ArduPilot.DeviceInfo[]]@($other,$loader))) -eq 'COM51') 'MAVLink to bootloader with a different COM number'
$other.name='COM51'
Assert-FirmwareDetection ($null -eq $resolve.Invoke($null,@($loader,[MissionPlanner.ArduPilot.DeviceInfo[]]@($other,$can)))) 'old COM number reused by a different board'

$json=@'
{"firmware":[
  {"board_id":57,"platform":"ARKV6X","mav-type":"Copter","mav-firmware-version-type":"OFFICIAL","url":"https://example.invalid/ARKV6X/a.apj","USBID":["0x1209/0x5740"]},
  {"board_id":57,"platform":"ARKV6X-bdshot","mav-type":"Copter","mav-firmware-version-type":"OFFICIAL","url":"https://example.invalid/ARKV6X-bdshot/a.apj","USBID":["0x1209/0x5740"]},
  {"board_id":57,"platform":"ARKV6X","mav-type":"Copter","mav-firmware-version-type":"BETA","url":"https://example.invalid/beta.apj"},
  {"board_id":57,"platform":"ARKV6X","mav-type":"Copter","mav-firmware-version-type":"OFFICIAL","url":"https://example.invalid/a.hex"},
  {"board_id":56,"platform":"Pixhawk6C","USBID":["0x3162/0x0053"]},
  {"board_id":99,"platform":"Other","USBID":["0x1209/0x5740"]},
  {"board_id":1069,"platform":"CubeRedPrimary"},
  {"board_id":1070,"platform":"CubeRedSecondary"}
]}
'@
$rootType=[MissionPlanner.ArduPilot.APFirmware+ManifestRoot]
$index=[Newtonsoft.Json.JsonConvert]::DeserializeObject($json,$rootType)
foreach ($suffix in '','&REV_0200','&MI_01','\serial') {
    $dev=[MissionPlanner.ArduPilot.DeviceInfo]@{hardwareid=('USB\vid_3162&pid_0053'+$suffix)}
    Assert-FirmwareDetection (($index.GetBoardID($dev) -join ',') -eq '56') "USB ID suffix '$suffix'"
}
foreach ($id in 'USB\VID_3162&PID_00531','USB\VID_3185&PID_003C','') {
    $dev=[MissionPlanner.ArduPilot.DeviceInfo]@{hardwareid=$id}
    Assert-FirmwareDetection ($null -eq $index.GetBoardID($dev)) "no unintended fallback for '$id'"
}
$dev=[MissionPlanner.ArduPilot.DeviceInfo]@{board=' CubeRedSecondary '}
Assert-FirmwareDetection (($index.GetBoardID($dev) -join ',') -eq '1070') 'exact secondary wins over primary alias'
$dev=[MissionPlanner.ArduPilot.DeviceInfo]@{board=' pixhawk6c-bl '}
Assert-FirmwareDetection (($index.GetBoardID($dev) -join ',') -eq '56') 'normalized bootloader name without separate descriptor'
$dev=[MissionPlanner.ArduPilot.DeviceInfo]@{hardwareid='USB\VID_1209&PID_5740'}
Assert-FirmwareDetection ($index.GetBoardID($dev).Length -eq 2) 'shared USB ID preserves multiple choices'
Assert-FirmwareDetection ($index.GetOptions([MissionPlanner.ArduPilot.DeviceInfo]::new()).Count -eq 8) 'empty SITL filter'

if ($ManifestPath) {
    $file=[IO.File]::OpenRead((Resolve-Path -LiteralPath $ManifestPath).Path)
    try {
        $gzip=[IO.Compression.GzipStream]::new($file,[IO.Compression.CompressionMode]::Decompress)
        $reader=[IO.StreamReader]::new($gzip)
        try { $index=[Newtonsoft.Json.JsonConvert]::DeserializeObject($reader.ReadToEnd(),$rootType) }
        finally { $reader.Dispose() }
    } finally { $file.Dispose() }
    Write-Output "Loaded $($index.Firmware.Length) manifest entries"
}
$usbOnly=[MissionPlanner.ArduPilot.DeviceInfo]@{hardwareid='USB\VID_3185&PID_0039'}
$nameOnly=[MissionPlanner.ArduPilot.DeviceInfo]@{board='ARK BL FMU v6X.x'}
$px4=[MissionPlanner.ArduPilot.DeviceInfo]@{name='COM51';board='ARK FMU v6X.x';hardwareid='USB\VID_3185&PID_0039&REV_0101'}
foreach ($dev in $px4,$loader,$usbOnly,$nameOnly,$application) {
    $ids=$index.GetBoardID($dev)
    Assert-FirmwareDetection (($ids -join ',') -eq '57') "ARKV6X board 57 from $($dev.board) $($dev.hardwareid)"
}
$type=[MissionPlanner.ArduPilot.APFirmware+MAV_TYPE]::Copter
$release=[MissionPlanner.ArduPilot.APFirmware+RELEASE_TYPES]::OFFICIAL
$choices=$page.GetMethod('FirmwareChoices',$flags).Invoke($null,@($index,$type,$release,$ids,$false))
Assert-FirmwareDetection ($choices.Platform -contains 'ARKV6X' -and $choices.Platform -contains 'ARKV6X-bdshot') 'both ARKV6X variants offered'
foreach ($fw in $choices) {
    if ($fw.BoardId -ne 57 -or $fw.MavType -ne 'Copter' -or $fw.MavFirmwareVersionType -ne 'OFFICIAL' -or
        $fw.Url.AbsolutePath -notmatch '\.(apj|px4)$') { throw 'Unrelated firmware offered' }
}
Write-Output 'PASS only matching firmware offered. No serial ports opened.'
