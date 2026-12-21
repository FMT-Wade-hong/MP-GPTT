using log4net;
using MissionPlanner.ArduPilot;
using MissionPlanner.FMT;
using MissionPlanner.Controls;
using MissionPlanner.test;
using MissionPlanner.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MissionPlanner.GCSViews.ConfigurationView
{
    public partial class ConfigFirmwareManifest : UserControl, IActivate, IDeactivate
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        APFirmware.RELEASE_TYPES REL_Type = APFirmware.RELEASE_TYPES.OFFICIAL;
        private bool uploading;
        private int activation;

        public ConfigFirmwareManifest()
        {
            InitializeComponent();

            pictureAntennaTracker.Tag = APFirmware.MAV_TYPE.ANTENNA_TRACKER;
            pictureBoxHeli.Tag = APFirmware.MAV_TYPE.HELICOPTER;
            pictureBoxSub.Tag = APFirmware.MAV_TYPE.SUBMARINE;
            pictureBoxRover.Tag = APFirmware.MAV_TYPE.GROUND_ROVER;
            pictureBoxOctaQuad.Tag = APFirmware.MAV_TYPE.Copter;
            pictureBoxOcta.Tag = APFirmware.MAV_TYPE.Copter;
            pictureBoxY6.Tag = APFirmware.MAV_TYPE.Copter;
            pictureBoxTri.Tag = APFirmware.MAV_TYPE.Copter;
            pictureBoxHexa.Tag = APFirmware.MAV_TYPE.Copter;
            pictureBoxQuad.Tag = APFirmware.MAV_TYPE.Copter;
            pictureBoxPlane.Tag = APFirmware.MAV_TYPE.FIXED_WING;
        }

        public async void Activate()
        {
            MainV2.instance.DeviceChanged -= Instance_DeviceChanged;
            MainV2.instance.DeviceChanged += Instance_DeviceChanged;
            int request = ++activation;
            var release = REL_Type;
            var images = Controls.OfType<ImageLabel>().Where(image => image.Tag is APFirmware.MAV_TYPE).ToList();
            foreach (var image in images)
                image.Enabled = false;
            lbl_alloptions.Enabled = lbl_devfw.Enabled = false;
            ShowPorts();

            try
            {
                var options = await Task.Run(() =>
                {
                    APFirmware.GetList("https://firmware.oborne.me/manifest.json.gz");
                    if (APFirmware.Manifest?.Firmware == null)
                        throw new InvalidDataException("Firmware manifest unavailable");
                    return APFirmware.GetReleaseNewest(release);
                });
                if (request != activation || IsDisposed || Disposing)
                    return;

                foreach (var image in images)
                {
                    var first = options.FirstOrDefault(item => item.MavType == image.Tag.ToString());
                    if (first == null)
                        continue;
                    var version = string.IsNullOrEmpty(first.MavFirmwareVersionStr)
                        ? first.MavFirmwareVersion.ToString() : first.MavFirmwareVersionStr;
                    image.Text = $"{first.VehicleType} {version} {first.MavFirmwareVersionType}";
                    image.Enabled = true;
                }
                lbl_alloptions.Enabled = lbl_devfw.Enabled = true;
            }
            catch (Exception ex)
            {
                log.Error("Loading firmware list", ex);
                if (request == activation && !IsDisposed && !Disposing)
                    lbl_status.Text = "韌體清單載入失敗，請確認網路後重新開啟韌體安裝頁。";
            }
        }

        public void Deactivate()
        {
            MainV2.instance.DeviceChanged -= Instance_DeviceChanged;
            activation++;
            REL_Type = APFirmware.RELEASE_TYPES.OFFICIAL;
        }

        private void Instance_DeviceChanged(MainV2.WM_DEVICECHANGE_enum cause)
        {
            if (!uploading && (cause == MainV2.WM_DEVICECHANGE_enum.DBT_DEVICEARRIVAL ||
                               cause == MainV2.WM_DEVICECHANGE_enum.DBT_DEVICEREMOVECOMPLETE))
                this.BeginInvokeIfRequired(() => ShowPorts());
        }

        private static List<ArduPilot.DeviceInfo> ReadPorts()
        {
            var ports = Win32DeviceMgmt.GetAllCOMPorts();
            ports.AddRange(Linux.GetAllCOMPorts());
            if (ExtraDeviceInfo != null)
            {
                try { ports.AddRange(ExtraDeviceInfo()); }
                catch (Exception ex) { log.Warn("Unable to read additional firmware ports", ex); }
            }
            return FmtFirmwarePort.Candidates(ports);
        }

        private static string SelectedPort => MainV2._connectionControl?.CMB_serialport?.Text ?? MainV2.comPortName;

        private static string Description(ArduPilot.DeviceInfo port)
        {
            return $"{port.name}  {port.board ?? port.description}  {port.hardwareid}".Trim();
        }

        private void ShowPorts()
        {
            if (IsDisposed || Disposing || uploading)
                return;
            var ports = ReadPorts();
            var selected = FmtFirmwarePort.Preferred(ports, SelectedPort);
            lbl_status.Text = selected.HasValue ? Description(selected.Value) :
                ports.Count == 0 ? "未偵測到飛控序列埠，請用 USB 連接飛控。" :
                "請選擇飛控的 COM 埠：" + string.Join("、", ports.Select(p => p.name));
        }

        private ArduPilot.DeviceInfo? SelectDevice()
        {
            var ports = ReadPorts();
            var selected = FmtFirmwarePort.Preferred(ports, SelectedPort);
            if (selected.HasValue)
                return selected;
            if (ports.Count == 0)
            {
                CustomMessageBox.Show("未偵測到可用的飛控序列埠。請用 USB 連接飛控，確認 Windows 顯示 MAVLink 或 Bootloader 的 COM 埠後重試。", Strings.ERROR);
                return null;
            }

            using (var form = new OptionForm())
            {
                form.Text = "選擇要安裝韌體的飛控";
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.StartPosition = FormStartPosition.CenterParent;
                form.Combobox.DropDownStyle = ComboBoxStyle.DropDownList;
                form.Combobox.Width = 510;
                form.Combobox.Items.AddRange(ports.Select(Description).ToArray());
                form.Button1.Text = "選擇";
                form.Button1.DialogResult = DialogResult.OK;
                form.Button1.Enabled = false;
                form.Combobox.SelectedIndexChanged += (s, e) => form.Button1.Enabled = form.Combobox.SelectedIndex >= 0;
                if (ports.Count == 1)
                    form.Combobox.SelectedIndex = 0;
                form.Button2.Text = "取消";
                if (form.ShowDialog(this) != DialogResult.OK || form.Combobox.SelectedIndex < 0)
                    return null;
                return ports[form.Combobox.SelectedIndex];
            }
        }

        private void PictureBox_Click(object sender, EventArgs e)
        {
            var image = (ImageLabel)sender;
            LookForPort((APFirmware.MAV_TYPE)image.Tag, false, image.Text);
        }

        private void LookForPort(APFirmware.MAV_TYPE mavtype, bool alloptions, string caption)
        {
            if (uploading)
                return;
            uploading = true;
            try
            {
                var target = alloptions ? null : SelectDevice();
                if (!alloptions && !target.HasValue)
                    return;
                var device = target.GetValueOrDefault();
                var manifest = APFirmware.Manifest;
                if (manifest?.Firmware == null)
                {
                    CustomMessageBox.Show("韌體清單尚未載入，請稍後重試。", Strings.ERROR);
                    return;
                }
                if (!alloptions && CustomMessageBox.Show(Strings.AreYouSureYouWantToUpload + caption +
                    Strings.QuestionMark + "\r\n" + Description(device), Strings.Continue, MessageBoxButtons.YesNo)
                    != (int)DialogResult.Yes)
                    return;

                var ids = alloptions ? null : manifest.GetBoardID(device);
                if (!alloptions && (ids == null || ids.Length > 1))
                {
                    // Probe only the confirmed port. An ID must not survive an unplug or a new upload.
                    var port = FmtFirmwarePort.CurrentName(device);
                    if (port != null)
                    {
                        try
                        {
                            var board = FmtFirmwarePort.IdentifyBootloader(port);
                            if (board.HasValue)
                                ids = new[] { board.Value };
                        }
                        catch (Exception ex) { log.Debug("No bootloader response on " + port, ex); }
                    }
                }

                var choices = FirmwareChoices(manifest, mavtype, REL_Type, ids, alloptions);
                if (choices.Count == 0)
                {
                    CustomMessageBox.Show(Strings.No_firmware_available_for_this_board + "\r\n" +
                        Description(device) + "\r\n可使用「所有選項」手動選擇。", Strings.ERROR);
                    return;
                }

                bool manual = alloptions || ids == null;
                if (manual && !alloptions)
                    CustomMessageBox.Show("無法自動辨識板型，請在下一步手動選擇飛控平台。\r\n" + Description(device), "韌體安裝");

                var url = choices[0].Url.AbsoluteUri;
                if (manual || choices.Count > 1)
                {
                    var selection = new FirmwareSelection(choices, manual ? (ArduPilot.DeviceInfo?)null : device);
                    selection.ShowXamarinControl(550, 400);
                    url = selection.FinalResult;
                    if (url == null)
                        return;
                }
                if (alloptions)
                {
                    target = SelectDevice();
                    if (!target.HasValue)
                        return;
                    device = target.Value;
                }

                lbl_status.Text = Description(device);
                DownloadAndUpload(device, mavtype, url);
            }
            catch (Exception ex)
            {
                log.Error("Firmware installation failed", ex);
                CustomMessageBox.Show(ex.Message, Strings.ERROR);
            }
            finally { uploading = false; }
        }

        internal static List<APFirmware.FirmwareInfo> FirmwareChoices(APFirmware.ManifestRoot manifest,
            APFirmware.MAV_TYPE mavtype, APFirmware.RELEASE_TYPES release, long[] ids, bool alloptions)
        {
            var items = manifest.Firmware.Where(item => item?.Url != null && item.Url.IsAbsoluteUri &&
                (item.Url.AbsolutePath.EndsWith(".apj", StringComparison.OrdinalIgnoreCase) ||
                 item.Url.AbsolutePath.EndsWith(".px4", StringComparison.OrdinalIgnoreCase)));
            if (!alloptions)
            {
                string vehicle = mavtype.ToString();
                string channel = release.ToString();
                items = items.Where(item => item.MavType == vehicle && item.MavFirmwareVersionType == channel &&
                    item.BoardId > 0 && (ids == null || ids.Contains(item.BoardId)));
            }
            return items.ToList();
        }

        private void DownloadAndUpload(ArduPilot.DeviceInfo device, APFirmware.MAV_TYPE mavtype, string url)
        {
            var tempfile = Path.GetTempFileName();
            try
            {
                var start = DateTime.Now;
                try
                {
                    fw_Progress1(0, Strings.DownloadingFromInternet);
                    using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                    {
                        client.DefaultRequestHeaders.Add("User-Agent", Settings.Instance.UserAgent);
                        using (var response = client.GetAsync(url).GetAwaiter().GetResult())
                        {
                            response.EnsureSuccessStatusCode();
                            using (var file = File.Create(tempfile))
                            {
                                response.Content.CopyToAsync(file).GetAwaiter().GetResult();
                                var length = response.Content.Headers.ContentLength;
                                if (file.Length == 0 || (length.HasValue && file.Length != length.Value))
                                    throw new InvalidDataException("Incomplete firmware download");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.Error("Firmware download failed", ex);
                    CustomMessageBox.Show(Strings.FailedDownload, Strings.ERROR);
                    return;
                }

                Tracking.AddTiming("Firmware Download", device.board, (DateTime.Now - start).TotalMilliseconds, device.description);
                fw_Progress1(100, Strings.DownloadedFromInternet);
                Tracking.AddFW(mavtype.ToString(), device.board);
                var fw = new Firmware();
                fw.Progress += fw_Progress1;
                start = DateTime.Now;
                bool result = Comms.SerialPort.IsWindowsComPort(device.name)
                    ? fw.UploadPX4(tempfile, device)
                    : fw.UploadFlash(device.name, tempfile, BoardDetect.boards.pass);
                if (!result)
                    CustomMessageBox.Show("韌體上傳未完成，請確認飛控型號與 USB 連線。\r\n" + Description(device), Strings.ERROR);
                Tracking.AddTiming("Firmware Upload", device.board, (DateTime.Now - start).TotalMilliseconds, device.description);
            }
            finally
            {
                try { File.Delete(tempfile); }
                catch (Exception ex) { log.Warn("Could not remove temporary firmware file", ex); }
            }
        }

        public static Func<List<ArduPilot.DeviceInfo>> ExtraDeviceInfo;

        /// <summary>
        ///     for when updating fw to hardware
        /// </summary>
        /// <param name="progress"></param>
        /// <param name="status"></param>
        private void fw_Progress1(int progress, string status)
        {
            this.BeginInvokeIfRequired(() =>
            {
                var change = false;

                if (progress != -1)
                {
                    if (this.progress.Value != progress)
                    {
                        this.progress.Value = progress;
                        change = true;
                    }
                }

                if (lbl_status.Text != status)
                {
                    lbl_status.Text = status;
                    change = true;
                }

                if (change)
                    this.Refresh();
            });
        }

        private void Lbl_devfw_Click(object sender, EventArgs e)
        {
            REL_Type = APFirmware.RELEASE_TYPES.BETA;
            Activate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Q))
            {
                CustomMessageBox.Show(Strings.TrunkWarning, Strings.Trunk);
                REL_Type = APFirmware.RELEASE_TYPES.DEV;
                Activate();
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private string custom_fw_dir = Settings.Instance["FirmwareFileDirectory"] ?? "";

        private void Lbl_Custom_firmware_label_Click(object sender, EventArgs e)
        {
            using (var fd = new OpenFileDialog
                {Filter = "Firmware (*.hex;*.px4;*.vrx;*.apj)|*.hex;*.px4;*.vrx;*.apj|DFU|*.hex;*.bin;*.dfu|All files (*.*)|*.*"})
            {
                if (Directory.Exists(custom_fw_dir))
                    fd.InitialDirectory = custom_fw_dir;
                fd.ShowDialog();
                if (File.Exists(fd.FileName))
                {
                    custom_fw_dir = Path.GetDirectoryName(fd.FileName);
                    Settings.Instance["FirmwareFileDirectory"] = custom_fw_dir;

                    var fw = new Firmware();

                    fw.Progress += fw_Progress1;

                    var boardtype = BoardDetect.boards.none;
                    try
                    {
                        if (fd.FileName.ToLower().EndsWith(".dfu"))
                        {
                            DFU.Progress = fw_Progress1;
                            DFU.Flash(fd.FileName);
                            return;
                        }
                        else if (fd.FileName.ToLower().EndsWith(".hex"))
                        {
                            DFU.Progress = fw_Progress1;
                            if (CustomMessageBox.Show("Do you want to upload this via DFU?", "", CustomMessageBox.MessageBoxButtons.OKCancel) == CustomMessageBox.DialogResult.OK)
                            {
                                DFU.Flash(fd.FileName);
                                return;
                            }
                        }
                        else if(fd.FileName.ToLower().EndsWith(".bin"))
                        {
                            DFU.Progress = fw_Progress1;
                            if (CustomMessageBox.Show("Flashing image to 0x08000000", "", CustomMessageBox.MessageBoxButtons.OKCancel) == CustomMessageBox.DialogResult.OK)
                                DFU.Flash(fd.FileName, 0x08000000);
                            return;
                        }
                        else if (fd.FileName.ToLower().EndsWith(".px4") || fd.FileName.ToLower().EndsWith(".apj"))
                        {
                            if (solo.Solo.is_solo_alive &&
                                CustomMessageBox.Show("Solo", "Is this a Solo?",
                                    CustomMessageBox.MessageBoxButtons.YesNo) == CustomMessageBox.DialogResult.Yes)
                            {
                                boardtype = BoardDetect.boards.solo;
                            }
                            else
                            {
                                boardtype = BoardDetect.boards.px4v2;
                            }
                        }
                        else
                        {
                            var ports = Win32DeviceMgmt.GetAllCOMPorts();
                            ports.AddRange(Linux.GetAllCOMPorts());

                            if (ExtraDeviceInfo != null)
                            {
                                try
                                {
                                    ports.AddRange(ExtraDeviceInfo.Invoke());
                                }
                                catch
                                {

                                }
                            }

                            boardtype = BoardDetect.DetectBoard(MainV2.comPortName, ports);
                        }

                        if (boardtype == BoardDetect.boards.none)
                        {
                            CustomMessageBox.Show(Strings.CantDetectBoardVersion);
                            return;
                        }
                    }
                    catch
                    {
                        CustomMessageBox.Show(Strings.CanNotConnectToComPortAnd, Strings.ERROR);
                        return;
                    }

                    try
                    {
                        fw.UploadFlash(MainV2.comPortName, fd.FileName, boardtype);
                    }
                    catch (Exception ex)
                    {
                        CustomMessageBox.Show(ex.ToString(), Strings.ERROR);
                    }
                }
            }

        }

        private void Lbl_px4bl_Click(object sender, EventArgs e)
        {
            try
            {
                MainV2.comPort.Open(false);

                if (MainV2.comPort.BaseStream.IsOpen)
                {
                    MainV2.comPort.doReboot(true, false);
                    CustomMessageBox.Show("Please ignore the unplug and plug back in when uploading flight firmware.");
                }
                else
                {
                    throw new Exception();
                }
            }
            catch
            {
                CustomMessageBox.Show("Failed to connect and send the reboot command", Strings.ERROR);
            }
        }

        private void Lbl_bootloaderupdate_Click(object sender, EventArgs e)
        {
            // connect to mavlink
            var mav = new MAVLinkInterface();
            MainV2.instance.doConnect(mav, MainV2._connectionControl.CMB_serialport.Text,
                MainV2._connectionControl.CMB_baudrate.Text, false);

            if (mav.BaseStream == null || !mav.BaseStream.IsOpen)
            {
                CustomMessageBox.Show("Failed to find device on mavlink");
                return;
            }

            if (CustomMessageBox.Show("Are you sure you want to upgrade the bootloader? This can brick your board",
                    "BL Update", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == (int)DialogResult.Yes)
                if (CustomMessageBox.Show("Are you sure you want to upgrade the bootloader? This can brick your board, Please allow 5 mins for this process",
                        "BL Update", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == (int)DialogResult.Yes)
                    if (mav.doCommand(MAVLink.MAV_CMD.FLASH_BOOTLOADER, 0, 0, 0, 0, 290876, 0, 0))
                    {
                        CustomMessageBox.Show("Upgraded bootloader");
                    }
                    else
                    {
                        CustomMessageBox.Show("Failed to upgrade bootloader");
                    }

            mav?.Close();
        }

        private void lbl_alloptions_Click(object sender, EventArgs e)
        {
            LookForPort(APFirmware.MAV_TYPE.Copter, true, lbl_alloptions.Text);
        }
    }
}
