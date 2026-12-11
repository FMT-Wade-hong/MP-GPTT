using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using log4net;
using MissionPlanner.Comms;
using MissionPlanner.Controls;
using MissionPlanner.MsgBox;
using MissionPlanner.Radio;
using MissionPlanner.Utilities;
using Microsoft.VisualBasic;

namespace MissionPlanner.Radio
{
    public partial class Sikradio : UserControl, SikRadio.ISikRadioForm
    {
        public delegate void LogEventHandler(string message, int level = 0);

        public delegate void ProgressEventHandler(double completed);

        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private bool beta;

        private string firmwarefile = Path.GetTempFileName();
        private Dictionary<ComboBox, object> _DefaultCBObjects = new Dictionary<ComboBox, object>();
        RFD.RFD900.TSession _Session;
        ExtraParamControlsSet _LocalExtraParams;
        ExtraParamControlsSet _RemoteExtraParams;

        RFDLib.GUI.Settings.TDynamicLabelEditorPairRegister _DynamicLabelEditorPairRegister;

        RFDLib.GUI.Settings.TLabelEditorPairRegister _LocalLabelEditorPairs = new RFDLib.GUI.Settings.TLabelEditorPairRegister();
        RFDLib.GUI.Settings.TLabelEditorPairRegister _RemoteLabelEditorPairs = new RFDLib.GUI.Settings.TLabelEditorPairRegister();
        Dictionary<string, string> _KnownNameDescriptions = new Dictionary<string, string>()
        {
            {"RSSI_IN_DBM", "RSSI in dBm"},
            {"AUXSER_SPEED", "Aux Baud"},
            {"AIR_FRAMELEN", "Air Frame Length"},
        };

        RFD.RFD900.TSettings _LocalSettings, _RemoteSettings;

        public event Action DoDisconnectReconnect;

        /*
ATI5
S0: FORMAT=25
S1: SERIAL_SPEED=57
S2: AIR_SPEED=64
S3: NETID=40
S4: TXPOWER=30
S5: ECC=1
S6: MAVLINK=1
S7: OPPRESEND=1
S8: MIN_FREQ=915000
S9: MAX_FREQ=928000
S10: NUM_CHANNELS=50
S11: DUTY_CYCLE=100
S12: LBT_RSSI=0
S13: MANCHESTER=0
S14: RTSCTS=0
S15: MAX_WINDOW=131
         */

        public Sikradio() : this(false) { }

        public Sikradio(bool useFmtChinese)
        {
            // Older zh-TW resources describe an obsolete, narrower SiK layout.
            // Use current neutral geometry, then translate captions explicitly.
            var originalCulture = Thread.CurrentThread.CurrentUICulture;
            try
            {
                if (useFmtChinese) Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;
                InitializeComponent();
            }
            finally { Thread.CurrentThread.CurrentUICulture = originalCulture; }
            if (useFmtChinese) ConfigureFmtChinese();

            // hide advanced view
            //SPLIT_local.Panel2Collapsed = true;
            //SPLIT_remote.Panel2Collapsed = true;

            _LocalExtraParams = new ExtraParamControlsSet(lblNODEID, NODEID,
                lblDESTID, DESTID, lblTX_ENCAP_METHOD, TX_ENCAP_METHOD, lblRX_ENCAP_METHOD, RX_ENCAP_METHOD,
                lblMAX_DATA, MAX_DATA, lblMAX_RETRIES, MAX_RETRIES,
                new Control[] {
                lblGLOBAL_RETRIES, GLOBAL_RETRIES, lblSER_BRK_DETMS, SER_BRK_DETMS}, false);

            _RemoteExtraParams = new ExtraParamControlsSet(lblRNODEID, RNODEID,
                lblRDESTID, RDESTID, lblRTX_ENCAP_METHOD, RTX_ENCAP_METHOD, lblRRX_ENCAP_METHOD, RRX_ENCAP_METHOD,
                lblRMAX_DATA, RMAX_DATA, lblRMAX_RETRIES, RMAX_RETRIES,
                new Control[] {
                lblRGLOBAL_RETRIES, RGLOBAL_RETRIES, lblRSER_BRK_DETMS, RSER_BRK_DETMS}, true);

            // These lists are suggestions. The firmware owns the set of valid values.
            foreach (var box in new[] { groupBoxLocal, groupBoxRemote })
                foreach (var combo in box.Controls.OfType<ComboBox>())
                    combo.DropDownStyle = ComboBoxStyle.DropDown;

            NETID.DataSource = Enumerable.Range(0, 500).ToArray();
            RNETID.DataSource = Enumerable.Range(0, 500).ToArray();

            MAVLINK.DisplayMember = "Value";
            MAVLINK.ValueMember = "Key";
            SetupComboForMavlink(MAVLINK, false);
            RMAVLINK.DisplayMember = "Value";
            RMAVLINK.ValueMember = "Key";
            SetupComboForMavlink(RMAVLINK, false);

            MAX_WINDOW.DataSource = Enumerable.Range(33, 131 - 32).ToArray();
            RMAX_WINDOW.DataSource = Enumerable.Range(33, 131 - 32).ToArray();

            ENCRYPTION_LEVEL.TextUpdate += ENCRYPTION_LEVEL_CheckedChanged;
            RENCRYPTION_LEVEL.TextUpdate += RENCRYPTION_LEVEL_CheckedChanged;
            SaveDefaultCBObjects(SERIAL_SPEED);
            SaveDefaultCBObjects(RSERIAL_SPEED);

            SaveDefaultCBObjects(AIR_SPEED);
            SaveDefaultCBObjects(RAIR_SPEED);

            SaveDefaultCBObjects(NETID);
            SaveDefaultCBObjects(RNETID);

            SaveDefaultCBObjects(NUM_CHANNELS);
            SaveDefaultCBObjects(RNUM_CHANNELS);

            SaveDefaultCBObjects(MAX_WINDOW);
            SaveDefaultCBObjects(RMAX_WINDOW);

            RFDLib.GUI.Settings.TDynamicLabelEditorPair SBUSIN = new RFDLib.GUI.Settings.TDynamicLabelEditorPair(lblSBUSIN, GPO1_3SBUSIN,
                new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair[]
                {
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("GPO1_3SBUSIN", "GPO1_3SBUSIN"),
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("GPO1_1SBUSIN", "GPO1_1SBUSIN"),
                });
            RFDLib.GUI.Settings.TDynamicLabelEditorPair RSBUSIN = new RFDLib.GUI.Settings.TDynamicLabelEditorPair(lblRSBUSIN, RGPO1_3SBUSIN,
                new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair[]
                {
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("RGPO1_3SBUSIN", "GPO1_3SBUSIN"),
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("RGPO1_1SBUSIN", "GPO1_1SBUSIN"),
                });
            RFDLib.GUI.Settings.TDynamicLabelEditorPair SBUSOUT = new RFDLib.GUI.Settings.TDynamicLabelEditorPair(lblSBUSOUT, GPO1_3SBUSOUT,
                new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair[]
                {
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("GPO1_3SBUSOUT", "GPO1_3SBUSOUT"),
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("GPO1_1SBUSOUT", "GPO1_1SBUSOUT"),
                });
            RFDLib.GUI.Settings.TDynamicLabelEditorPair RSBUSOUT = new RFDLib.GUI.Settings.TDynamicLabelEditorPair(lblRSBUSOUT, RGPO1_3SBUSOUT,
                new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair[]
                {
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("RGPO1_3SBUSOUT", "GPO1_3SBUSOUT"),
                    new RFDLib.GUI.Settings.TDynamicLabelEditorPair.TSettingNameLabelTextPair("RGPO1_1SBUSOUT", "GPO1_1SBUSOUT"),
                });
            _DynamicLabelEditorPairRegister = new RFDLib.GUI.Settings.TDynamicLabelEditorPairRegister(new RFDLib.GUI.Settings.TDynamicLabelEditorPair[]
                {
                    SBUSIN, RSBUSIN, SBUSOUT, RSBUSOUT,
                });

            _LocalLabelEditorPairs.Add(lblNODEID, NODEID, toolTip1);
            _LocalLabelEditorPairs.Add(lblDESTID, DESTID, toolTip1);
            _LocalLabelEditorPairs.Add(lblTX_ENCAP_METHOD, TX_ENCAP_METHOD, toolTip1);
            _LocalLabelEditorPairs.Add(lblRX_ENCAP_METHOD, RX_ENCAP_METHOD, toolTip1);
            _LocalLabelEditorPairs.Add(lblMAX_DATA, MAX_DATA, toolTip1);
            _LocalLabelEditorPairs.Add(lblMAX_RETRIES, MAX_RETRIES, toolTip1);
            _LocalLabelEditorPairs.Add(lblGLOBAL_RETRIES, GLOBAL_RETRIES, toolTip1);
            _LocalLabelEditorPairs.Add(lblSER_BRK_DETMS, SER_BRK_DETMS, toolTip1);
            _LocalLabelEditorPairs.Add(label54, FSFRAMELOSS, toolTip1);
            _LocalLabelEditorPairs.Add(lblNETID, NETID, toolTip1);
            _LocalLabelEditorPairs.Add(lblTXPOWER, TXPOWER, toolTip1);
            _LocalLabelEditorPairs.Add(lblECC, ECC, toolTip1);
            _LocalLabelEditorPairs.Add(lblMAVLINK, MAVLINK, toolTip1);
            _LocalLabelEditorPairs.Add(lblOPPRESEND, OPPRESEND, toolTip1);
            _LocalLabelEditorPairs.Add(lblGPI1_1R_CIN, GPI1_1R_CIN, toolTip1);
            _LocalLabelEditorPairs.Add(lblGPO1_1R_COUT, GPO1_1R_COUT, toolTip1);
            _LocalLabelEditorPairs.Add(lblGPO1_3STATLED, GPO1_3STATLED, toolTip1);
            _LocalLabelEditorPairs.Add(lblGPI1_2AUXIN, GPI1_2AUXIN, toolTip1);
            _LocalLabelEditorPairs.Add(lblGPO1_3AUXOUT, GPO1_3AUXOUT, toolTip1);
            _LocalLabelEditorPairs.Add(lblMIN_FREQ, MIN_FREQ, toolTip1);
            _LocalLabelEditorPairs.Add(lblMAX_FREQ, MAX_FREQ, toolTip1);
            _LocalLabelEditorPairs.Add(lblNUM_CHANNELS, NUM_CHANNELS, toolTip1);
            _LocalLabelEditorPairs.Add(lblDUTY_CYCLE, DUTY_CYCLE, toolTip1);
            _LocalLabelEditorPairs.Add(lblLBT_RSSI, LBT_RSSI, toolTip1);
            _LocalLabelEditorPairs.Add(lblRTSCTS, RTSCTS, toolTip1);
            _LocalLabelEditorPairs.Add(lblMAX_WINDOW, MAX_WINDOW, toolTip1);
            _LocalLabelEditorPairs.Add(lblENCRYPTION_LEVEL, ENCRYPTION_LEVEL, toolTip1);
            _LocalLabelEditorPairs.Add(lblGPO1_0TXEN485, GPO1_0TXEN485, toolTip1);
            _LocalLabelEditorPairs.Add(lblGPIO1_1FUNC, GPIO1_1FUNC, toolTip1);

            _RemoteLabelEditorPairs.Add(lblRNODEID, RNODEID, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRDESTID, RDESTID, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRTX_ENCAP_METHOD, RTX_ENCAP_METHOD, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRRX_ENCAP_METHOD, RRX_ENCAP_METHOD, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRMAX_DATA, RMAX_DATA, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRMAX_RETRIES, RMAX_RETRIES, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGLOBAL_RETRIES, RGLOBAL_RETRIES, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRSER_BRK_DETMS, RSER_BRK_DETMS, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRFSFRAMELOSS, RFSFRAMELOSS, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRNETID, RNETID, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRTXPOWER, RTXPOWER, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRECC, RECC, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRMAVLINK, RMAVLINK, toolTip1);
            _RemoteLabelEditorPairs.Add(lblROPPRESEND, ROPPRESEND, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGPI1_1R_CIN, RGPI1_1R_CIN, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGPO1_1R_COUT, RGPO1_1R_COUT, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGPO1_3STATLED, RGPO1_3STATLED, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGPI1_2AUXIN, RGPI1_2AUXIN, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGPO1_3AUXOUT, RGPO1_3AUXOUT, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRMIN_FREQ, RMIN_FREQ, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRMAX_FREQ, RMAX_FREQ, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRNUM_CHANNELS, RNUM_CHANNELS, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRDUTY_CYCLE, RDUTY_CYCLE, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRLBT_RSSI, RLBT_RSSI, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRRTSCTS, RRTSCTS, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRMAX_WINDOW, RMAX_WINDOW, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRENCRYPTION_LEVEL, RENCRYPTION_LEVEL, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGPO1_0TXEN485, RGPO1_0TXEN485, toolTip1);
            _RemoteLabelEditorPairs.Add(lblRGPIO1_1FUNC, RGPIO1_1FUNC, toolTip1);

            this.Disposed += DisposedEvtHdlr;
        }

        static void getTelemPortWithRadio(ref ICommsSerial comPort)
        {
            // try telem1

            comPort = new MAVLinkSerialPort(MainV2.comPort, (int)MAVLink.SERIAL_CONTROL_DEV.TELEM1);

            comPort.ReadTimeout = 4000;

            comPort.Open();
        }

        public static bool Connect(ref ICommsSerial Port)
        {
            try
            {
                if (MainV2.comPort.BaseStream.PortName.Contains("TCP"))
                {
                    Port = new TcpSerial();
                    Port.BaudRate = MainV2.comPort.BaseStream.BaudRate;
                    Port.ReadTimeout = 4000;
                    Port.Open();
                }
                else
                {
                    Port = new SerialPort();

                    if (MainV2.comPort.BaseStream.IsOpen)
                    {
                        getTelemPortWithRadio(ref Port);
                    }
                    else
                    {
                        Port.PortName = MainV2.comPort.BaseStream.PortName;
                        Port.BaudRate = MainV2.comPort.BaseStream.BaudRate;
                    }

                    Port.ReadTimeout = 4000;

                    Port.Open();
                }

                return true;
            }
            catch
            {
                return false;
            }
        }


        public void Connect()
        {
            var S = GetSession();
        }

        public void Disconnect()
        {
            try
            {
                var S = _Session;
                if ((S != null) && S.Port.IsOpen) S.PutIntoTransparentMode();
            }
            finally
            {
                EndSession();
                if (EmbeddedPortProvider == null)
                    MissionPlanner.Radio.ComPort.FinishedWithComPortForSiKRadio();
            }
        }

        void DisposedEvtHdlr(object sender, EventArgs e)
        {
            RequestEmbeddedDisconnect();
        }

        private void SaveDefaultCBObjects(ComboBox CB)
        {
            if (CB.DataSource == null)
            {
                List<object> LO = new List<object>();
                foreach (var O in CB.Items)
                {
                    LO.Add(O);
                }
                _DefaultCBObjects[CB] = LO;
            }
            else
            {
                _DefaultCBObjects[CB] = CB.DataSource;
            }
        }

        private void RestoreAllDefaultCBObjects()
        {
            foreach (var kvp in _DefaultCBObjects)
            {
                if (kvp.Value is List<object>)
                {
                    kvp.Key.DataSource = null;
                    kvp.Key.Items.Clear();
                    List<object> LO = (List<object>)kvp.Value;
                    foreach (var O in LO)
                    {
                        kvp.Key.Items.Add(O);
                    }
                }
                else
                {
                    kvp.Key.DataSource = kvp.Value;
                }
            }
        }

        private bool getFirmware(Uploader.Board device, RFD.RFD900.RFD900 RFD900, bool custom = false)
        {
            if (custom)
            {
                return getFirmwareLocal(RFD900);
            }
            
            firmwarefile = Path.GetTempFileName();

            if (device == Uploader.Board.DEVICE_ID_HM_TRP)
            {
                if (beta)
                {
                    return Download.getFilefromNet("http://firmware.ardupilot.org/SiK/beta/radio~hm_trp.ihx", firmwarefile);
                }
                return Download.getFilefromNet("http://firmware.ardupilot.org/SiK/stable/radio~hm_trp.ihx",
                    firmwarefile);
            }
            if (device == Uploader.Board.DEVICE_ID_RFD900)
            {
                if (beta)
                {
                    return Download.getFilefromNet("http://firmware.ardupilot.org/SiK/beta/radio~rfd900.ihx", firmwarefile);
                }
                return Download.getFilefromNet("http://firmware.ardupilot.org/SiK/stable/radio~rfd900.ihx", firmwarefile);
            }
            if (device == Uploader.Board.DEVICE_ID_RFD900A)
            {
                if (beta)
                {
                    return Download.getFilefromNet("http://firmware.ardupilot.org/SiK/beta/radio~rfd900a.ihx",
                        firmwarefile);
                }
                return Download.getFilefromNet("http://firmware.ardupilot.org/SiK/stable/radio~rfd900a.ihx", firmwarefile);
            }
            if (device == Uploader.Board.DEVICE_ID_RFD900U)
            {
                if (beta)
                {
                    return Download.getFilefromNet("http://files.rfdesign.com.au/Files/firmware/MPSiK%20V2.6%20rfd900u.ihx", firmwarefile);
                }
                return Download.getFilefromNet("http://files.rfdesign.com.au/Files/firmware/RFDSiK%20V1.9%20rfd900u.ihx", firmwarefile);
            }
            if (device == Uploader.Board.DEVICE_ID_RFD900P)
            {
                if (beta)
                {
                    return Download.getFilefromNet("http://files.rfdesign.com.au/Files/firmware/MPSiK%20V2.6%20rfd900p.ihx", firmwarefile);
                }
                return Download.getFilefromNet("http://files.rfdesign.com.au/Files/firmware/RFDSiK%20V1.9%20rfd900p.ihx", firmwarefile);
            }
            if (device == Uploader.Board.DEVICE_ID_RFD900X)
            {
                return Download.getFilefromNet("http://files.rfdesign.com.au/Files/firmware/RFDSiK%20V2.60%20rfd900x.bin", firmwarefile);
            }
            return false;
        }

        /// <summary>
        /// Loads a local firmware file after prompting user for file.
        /// </summary>
        /// <returns></returns>
        private bool getFirmwareLocal(RFD.RFD900.RFD900 RFD900)
        {
            using (var openFileDialog1 = new OpenFileDialog())
            {
                string Filter = fmtChinese ? "韌體檔案|" : "Firmware|";
                string[] Exts = RFD900.FirmwareFileNameExtensions;
                for (int n = 0; n < Exts.Length; n++)
                {
                    if (n != 0)
                    {
                        Filter += ";";
                    }
                    Filter += "*." + Exts[n];
                }

                openFileDialog1.Filter = Filter;
                openFileDialog1.RestoreDirectory = true;
                openFileDialog1.Multiselect = false;

                if (openFileDialog1.ShowDialog() == DialogResult.OK)
                {
                    try
                    {
                        firmwarefile = openFileDialog1.FileName;
                        //File.Copy(openFileDialog1.FileName, firmwarefile, true);
                    }
                    catch (Exception ex)
                    {
                        ShowRadioMessage("Error copying file\n" + ex, "ERROR");
                        return false;
                    }
                    return true;
                }

                return false;
            }
        }

        private void Sleep(int mstimeout, ICommsSerial comPort = null)
        {
            var endtime = DateTime.Now.AddMilliseconds(mstimeout);

            while (DateTime.Now < endtime)
            {
                Thread.Sleep(1);
                Application.DoEvents();

                // prime the mavlinkserial loop with data.
                if (comPort != null)
                {
                    var test = comPort.BytesToRead;
                    test++;
                }
            }
        }

        private void BUT_upload_Click(object sender, EventArgs e)
        {
            ExecuteEmbeddedOperation(() => ProgramFirmware(false));
        }

        private void iHex_ProgressEvent(double completed)
        {
            try
            {
                Progressbar.Value = (int) (completed*100);
                Application.DoEvents();
            }
            catch
            {
            }
        }

        private void uploader_LogEvent(string message, int level = 0)
        {
            try
            {
                if (level == 0)
                {
                    Console.Write(message);
                    lbl_status.Text = message;
                    log.Info(message);
                    Application.DoEvents();
                }
                else if (level < 5) // 5 = byte data
                {
                    log.Debug(message);
                }
            }
            catch
            {
            }
        }

        private void iHex_LogEvent(string message, int level = 0)
        {
            try
            {
                if (level == 0)
                {
                    lbl_status.Text = message;
                    Console.WriteLine(message);
                    log.Info(message);
                    Application.DoEvents();
                }
            }
            catch
            {
            }
        }

        private void uploader_ProgressEvent(double completed)
        {
            try
            {
                Progressbar.Value = (int)Math.Min (completed*100,100);
                Application.DoEvents();
            }
            catch
            {
            }
        }

        string GetParamNumber(string Part1)
        {
            Part1 = Part1.Trim();
            int S = Part1.IndexOf('S');
            return Part1.Substring(S + 1);
        }

        int GetValueFromControl(Control control)
        {
            if (control.GetType() == typeof(CheckBox))
            {
                return ((CheckBox)control).Checked ? 1 : 0;
            }
            else if (control is ComboBox)
            {
                string CBValue = GetCBValue((ComboBox)control);

                int Result;

                if (int.TryParse(CBValue, out Result))
                {
                    return Result;
                }
                else
                {
                    return 0;
                }
            }
            else
            {
                return 0;
            }
        }

        class TBaseSetting
        {
        }

        class TSetting<T> : TBaseSetting
        {
            public T Value;

            public TSetting(T Value)
            {
                this.Value = Value;
            }
        }

        TBaseSetting GetSettingFromControl(Control control)
        {
            if (control.GetType() == typeof(CheckBox))
            {
                var check = (CheckBox)control;
                if (check.CheckState == CheckState.Indeterminate && check.Tag is int original)
                    return new TSetting<int>(original);
                return new TSetting<int>(check.Checked ? 1 : 0);
            }
            else if (control is TextBox)
            {
                return new TSetting<string>(control.Text);
            }
            else if (control is ComboBox)
            {
                int x;

                if (int.TryParse(GetCBValue((ComboBox)control), out x))
                {
                    return new TSetting<int>(x);
                }
            }

            return null;
        }

        /// <summary>
        /// Returns whether x is different to y.
        /// </summary>
        /// <param name="x"></param>
        /// <param name="y"></param>
        /// <returns></returns>
        bool GetIsDifferent(RFD.RFD900.TBaseSetting x, TBaseSetting y)
        {
            if (y is TSetting<int>)
            {
                return x is RFD.RFD900.TShortSetting numeric && numeric.Value != ((TSetting<int>)y).Value;
            }
            else if (y is TSetting<string>)
            {
                return x is RFD.RFD900.TTextSetting && ((RFD.RFD900.TTextSetting)x).Text != ((TSetting<string>)y).Value;
            }
            else
            {
                return false;
            }
        }

        /// <summary>
        /// Make a clone of the given original setting.  Update it's value with Value, and return it.
        /// </summary>
        /// <param name="Orig">The original setting.  Must not be null.</param>
        /// <param name="Value">The new value for the setting.  Must not be null.</param>
        /// <returns>The new cloned setting with updated value.  Never null.</returns>
        RFD.RFD900.TBaseSetting UpdateSetting(RFD.RFD900.TBaseSetting Orig, TBaseSetting Value)
        {
            if (Value is TSetting<int>)
            {
                var y = (RFD.RFD900.TShortSetting)Orig.Clone();
                y.Value = ((TSetting<int>)Value).Value;
                return y;
            }
            else
            {
                RFD.RFD900.TTextSetting y = (RFD.RFD900.TTextSetting)Orig.Clone();
                y.Text = ((TSetting<string>)Value).Value;
                return y;
            }
        }

        /// <summary>
        /// Figure out which settings in the GUI have different values to the given original settings.
        /// Return a list of the settings which have changed, and their new values.
        /// </summary>
        /// <param name="Orig">The original settings and their values.  Must not be null.</param>
        /// <param name="GB">The relevant groupbox.  Must not be null.</param>
        /// <param name="Remote">true if the remote modem, false if the local modem.</param>
        /// <returns></returns>
        Dictionary<string, RFD.RFD900.TBaseSetting> GetUpdatedSettingsFromGroupBox(
            Dictionary<string, RFD.RFD900.TBaseSetting> Orig, GroupBox GB, 
            bool Remote)
        {
            Dictionary<string, RFD.RFD900.TBaseSetting> Result = new Dictionary<string, RFD.RFD900.TBaseSetting>();

            foreach (var kvp in Orig)
            {
                if (kvp.Key == "FORMAT") continue;
                var control = FindControlInGroupBox(GB, (Remote ? "R" : "") + kvp.Key);

                if (control != null)
                {
                    var S = GetSettingFromControl(control);
                    if (S == null && control is ComboBox && kvp.Value is RFD.RFD900.TShortSetting)
                        throw new FormatException((Remote ? "遠端 " : "本機 ") + kvp.Key + " 請輸入整數。");

                    if (S != null)
                    {
                        if (GetIsDifferent(kvp.Value, S))
                        {
                            Result[kvp.Key] = UpdateSetting(kvp.Value, S);
                        }
                    }
                }
            }

            return Result;
        }

        /// <summary>
        /// Returns whether encryption is enabled, as per the given combo box.
        /// </summary>
        /// <param name="CB">The combo box which is used to set encryption level.  Must not be null.</param>
        /// <returns>true if enabled, otherwise false.</returns>
        bool GetIsEncryptionEnabled(ComboBox CB)
        {
            return GetEncryptionLevelValue(CB) != 0;
        }

        /// <summary>
        /// Get the max encryption key length in hex numerals.
        /// </summary>
        /// <param name="CB">The encryption level setting combo box.  Must not be null.</param>
        /// <returns>The max encryption key length, in hex numerals.</returns>
        int GetEncryptionMaxKeyLength(ComboBox CB)
        {
            if (CB.Text.Contains("b"))
            {
                var Parts = CB.Text.Split('b');
                if (Parts.Length >= 1)
                {
                    int QTYBits;

                    if (int.TryParse(Parts[0], out QTYBits))
                    {
                        return QTYBits / 4;
                    }
                }

                return 0;
            }
            else
            {
                switch (GetEncryptionLevelValue(CB) & 0xf)
                {
                    case 0: return 0;
                    case 2: return 48;
                    case 3: return 64;
                    default: return 32;
                }
            }
        }

        /// <summary>
        /// Get the encryption level setting number value.
        /// </summary>
        /// <param name="CB">The combo box to get number value for.  Must not be null.</param>
        /// <returns>The level setting number value.</returns>
        int GetEncryptionLevelValue(ComboBox CB)
        {
            if (CB.Tag != null)
            {
                RFD.RFD900.TSetting Setting = (RFD.RFD900.TSetting)CB.Tag;

                if (Setting.Options != null)
                {
                    foreach (var O in Setting.Options)
                    {
                        if (O.OptionName == CB.Text)
                        {
                            return O.Value;
                        }
                    }
                }
            }

            int Result;
            if (int.TryParse(CB.Text, out Result))
            {
                return Result;
            }
            return 0;
        }

        private void BUT_savesettings_Click(object sender, EventArgs e)
        {
            ExecuteEmbeddedOperation(SaveCurrentSettings);
        }

        /// <summary>
        /// Return an array of ints in a linear progression, but end is always included as the end.
        /// </summary>
        /// <param name="start">The start</param>
        /// <param name="step">The step</param>
        /// <param name="end">The end, always included</param>
        /// <returns>The array of ints, never null</returns>
        public static IEnumerable<int> Range(int start, int step, int end)
        {
            bool GotEnd = false;
            /*
             * To speed things up, might be best to use array and calculate
             * length ahead of time.
             * 
             * length = ((end - start - 1) / step) + 2
             * 
             * 1, 13, 3 = 5
             * 1, 14, 3 = 6
             * 1, 15, 3 = 6
             * 
             */

            try
            {

                int[] list;
                int index = 0;

                if (start == end)
                {
                    list = new int[1];
                }
                else
                {
                    list = new int[((end - start - 1) / step) + 2];
                }

                for (var a = start; a <= end; a += step)
                {
                    if (a == end)
                    {
                        GotEnd = true;
                    }
                    list[index++] = a;
                }

                if (!GotEnd)
                {
                    list[index++] = end;
                }

                return list;
            }
            catch (Exception e)
            {
                //Console.WriteLine();

                throw e;
            }
        }

        private void SetupCBWithDefaultEncryptionOptions(ComboBox CB)
        {
            CB.Tag = null;
            CB.DataSource = Range(0, 1, 1);
            CB.Text = "0";
        }

        /// <summary>
        /// Set the given combo box to use the corresponding setting in the given dictionary of
        /// settings.  If no corresponding setting exists in that dictionary, just set it to the 
        /// given value.
        /// </summary>
        /// <param name="CB">The combo box.  Must not be null.</param>
        /// <param name="Settings">The settings.  Must not be null.</param>
        /// <param name="Value">The string value representation to set it to.  Must not be null.</param>
        /// <param name="Remote">true if it is a remote modem setting, false if local.</param>
        /// <returns></returns>
        private bool SetupCBWithSetting(ComboBox CB, Dictionary<string, RFD.RFD900.TBaseSetting> Settings,
            string Value, bool Remote, string SettingName)
        {
            if (!int.TryParse(Value, out var number))
                return false;

            // Legacy SiK reports only a number. A value missing from a list must
            // never turn into its first entry when the user saves other fields.
            CB.DropDownStyle = ComboBoxStyle.DropDown;
            Settings.TryGetValue(SettingName, out var entry);
            var setting = entry as RFD.RFD900.TSetting;
            CB.Tag = null;
            var display = number.ToString();
            if (setting?.Options != null && setting.Options.Length > 0)
            {
                // Some modems report a literal baud rate (57600) where the
                // fallback list uses 57600 as the label for register value 57.
                // Keep that side in literal units without changing shared metadata.
                if (!setting.Options.Any(o => o.Value == number) &&
                    setting.Options.Any(o => o.OptionName == display))
                {
                    setting = (RFD.RFD900.TSetting)setting.Clone();
                    setting.Options = setting.Options.Select(o => int.TryParse(o.OptionName, out var raw)
                        ? new RFD.RFD900.TSetting.TOption(raw, o.OptionName) : o).ToArray();
                }
                CB.Tag = setting;
                if (SettingName == "MAVLINK")
                {
                    // Preserve the numeric SelectedValue used by the quick presets.
                    CB.DataSource = setting.Options.Select(o =>
                        new KeyValuePair<int, string>(o.Value, o.OptionName)).ToArray();
                }
                else
                {
                    CB.DataSource = setting.GetOptionNames();
                }
                display = setting.GetOptionNameForValue(display) ?? display;
            }
            else if (SettingName == "MAVLINK")
            {
                // Use the labels from this modem's simple/full list, if present.
                foreach (var item in CB.Items.OfType<KeyValuePair<int, string>>())
                    if (item.Key == number) display = item.Value;
            }
            else if (setting?.Range != null)
            {
                CB.DataSource = setting.Range.GetOptionsIncludingValue(number);
            }
            else if (SettingName == "TXPOWER")
            {
                var board = Remote && !string.IsNullOrEmpty(RTI2?.Text)
                    ? RTI2.Text : _Session?.Board.ToString();
                CB.DataSource = board != null && board.StartsWith("DEVICE_ID_RFD", StringComparison.Ordinal)
                    ? Range(0, 1, 30) : new[] { 1, 2, 5, 8, 11, 14, 17, 20 };
            }
            else if (SettingName == "MANCHESTER" || SettingName == "AUTO_POWER")
            {
                CB.DataSource = new[] { 0, 1 };
            }

            CB.SelectedIndex = -1;
            CB.Text = display;
            return int.TryParse(GetCBValue(CB), out var shown) && shown == number;
        }

        private string GetCBValue(ComboBox CB)
        {
            var text = CB.Text.Trim();
            if (CB.Tag is RFD.RFD900.TSetting setting && setting.Options != null)
            {
                foreach (var O in setting.Options)
                {
                    if (O.OptionName == text)
                    {
                        return O.Value.ToString();
                    }
                }
            }

            // SelectedValue can still refer to the old item while the user types.
            if (CB.SelectedItem is KeyValuePair<int, string> selected && selected.Value == text)
                return selected.Key.ToString();
            return text;
        }

        void SetupComboForMavlink(ComboBox CB,  bool Simple)
        {
            Dictionary<int, string> dict;
            if (Simple)
            {
                dict = Enum.GetValues(typeof(mavlink_option_simple))
                    .Cast<mavlink_option_simple>()
                    .ToDictionary(t => (int)t, t => t.ToString());
            }
            else
            {
                dict = Enum.GetValues(typeof(mavlink_option))
                    .Cast<mavlink_option>()
                    .ToDictionary(t => (int)t, t => t.ToString());
            }

            CB.DataSource = dict.ToArray();
        }

        Control FindControlInGroupBox(GroupBox GB, string Name)
        {
            Name = Name.Replace("/", "_");
            Control Result = _DynamicLabelEditorPairRegister.FindAndSetUpEditorWithSettingName(Name);
            if (Result == null)
            {
                var Array = GB.Controls.Find(Name, true);

                if (Array.Length == 0)
                {
                    return null;
                }
                else
                {
                    return Array[0];
                }
            }
            else
            {
                return Result;
            }
        }

        /// <summary>
        /// Configure and return a spare editor if one is available.
        /// </summary>
        /// <param name="ThisSetting">The name of the setting to get the editor for.  Must not be null.</param>
        /// <param name="Setting">The setting to get the editor for.  Must not be null.</param>
        /// <param name="Remote">Whether it is the remote set of settings.</param>
        /// <returns>A control to use, or null if none available.</returns>
        Control GetSpareEditor(string ThisSetting, RFD.RFD900.TSetting Setting, bool Remote)
        {
            RFDLib.GUI.Settings.TLabelEditorPairRegister Reg = Remote ? _RemoteLabelEditorPairs : _LocalLabelEditorPairs;
            Control Result = null;
            string Description = Remote ? ThisSetting.Substring(1) : ThisSetting;

            // HM-TRP reports these as plain S registers, without ranges or enums.
            // Use the spare multipoint fields on each P2P modem independently.
            if (Description == "MANCHESTER" || Description == "AUTO_POWER")
            {
                var autoPower = Description == "AUTO_POWER";
                string label = fmtChinese ? (autoPower ? "自動功率" : "曼徹斯特編碼")
                    : (autoPower ? "Auto power" : "Manchester");
                var combo = Reg.GetSpareComboBox(ThisSetting, label);
                if (combo != null)
                {
                    var hint = fmtChinese ? "（0 關閉，1 開啟）" : " (0 off, 1 on)";
                    if (autoPower)
                        hint += fmtChinese ? "。開啟時，發射功率為上限。" : ". TX power is the limit when enabled.";
                    toolTip1.SetToolTip(combo, Description + hint);
                }
                return combo;
            }

            if (Setting.Range == null && Setting.Options == null)
                return null;

            if (_KnownNameDescriptions.ContainsKey(Description))
            {
                Description = _KnownNameDescriptions[Description];
            }

            if (Setting.GetIsFlag())
            {
                Result = Reg.GetSpareCheckbox(ThisSetting, Description);
            }

            if (Result == null)
            {
                Result = Reg.GetSpareComboBox(ThisSetting, Description);
            }

            return Result;
        }

        /// <summary>
        /// Update the given setting control with the given setting value
        /// </summary>
        /// <param name="control">The control to update.  Must not be null.</param>
        /// <param name="Settings">All of the settings read from the modem.  Must not be null.</param>
        /// <param name="SettingName">The name of the setting the control is for.  Must not be null.</param>
        /// <param name="Value">The setting value as text.  Must not be null.</param>
        /// <param name="Remote">true if remote modem, false if local modem.</param>
        /// <returns>true if failed, false if successful.</returns>
        bool UpdateControlWithValue(Control control, 
            Dictionary<string, RFD.RFD900.TBaseSetting> Settings, 
            string SettingName, 
            string Value,
            bool Remote)
        {
            control.Parent.Enabled = true;
            control.Enabled = true;

            if (control is CheckBox check)
            {
                if (!int.TryParse(Value, out var number))
                    return true;
                check.Tag = number;
                check.CheckState = number == 0 ? CheckState.Unchecked :
                    number == 1 ? CheckState.Checked : CheckState.Indeterminate;
            }
            else if (control is TextBox)
            {
                ((TextBox)control).Text = Value;
            }
            else if (control is ComboBox combo)
            {
                return !SetupCBWithSetting(combo, Settings, Value, Remote, SettingName);
            }
            return false;
        }

        /// <summary>
        /// Update the settings controls in the given groupbox with the given set of settings.
        /// </summary>
        /// <param name="GB">The group box.  Must not be null.</param>
        /// <param name="Remote">true if it is for the remote modem, false if for the local modem.</param>
        /// <param name="Settings">The settings.  Must not be null.</param>
        void UpdateControlsWithValues(GroupBox GB, bool Remote, Dictionary<string, RFD.RFD900.TBaseSetting> Settings)
        {
            foreach (var kvp in Settings)
            {
                string EditorName = (Remote ? "R" : "") + kvp.Key;

                var control = FindControlInGroupBox(GB, EditorName);

                if (control != null)
                {
                    UpdateControlWithValue(control, Settings, kvp.Key, kvp.Value.GetValueAsString(), Remote);
                }
            } 
        }

        /// <summary>
        /// Given a groupbox containing a set of controls, load them with the given values and settings.
        /// </summary>
        /// <param name="GB">The groupbox.  Must not be null.</param>
        /// <param name="Remote">true if it is the remote groupbox, false if it is the local groupbox.</param>
        /// <param name="items">The lines returned by ATI5 command.  Must not be null.</param>
        /// <param name="Settings">The settings parsed from the modem.  Must not be null.</param>
        /// <returns>true if at least one setting had an invalid value, otherwise false.</returns>
        bool SetUpControlsWithValues(GroupBox GB, bool Remote, string[] items, Dictionary<string, RFD.RFD900.TBaseSetting> Settings)
        {
            var register = Remote ? _RemoteLabelEditorPairs : _LocalLabelEditorPairs;
            var prefix = Remote ? "R" : "";
            register.SetUp(Settings.Keys.Select(name => prefix + name.Replace("/", "_")).ToList());

            bool SomeSettingsInvalid = false;

            foreach (var item in items)
            {
                var values = item.Split(new char[] { ':', '=' }, StringSplitOptions.RemoveEmptyEntries);

                if (values.Length == 3)
                {
                    string SettingName = values[1].Trim();
                    string EditorName = values[1].Replace("/", "_").Trim();
                    if (SettingName == "FORMAT") continue;
                    var control = FindControlInGroupBox(GB, prefix + EditorName);

                    if (control == null && Settings.TryGetValue(SettingName, out var setting) &&
                        setting is RFD.RFD900.TSetting numeric)
                        control = GetSpareEditor(prefix + EditorName, numeric, Remote);

                    if (control != null)
                    {
                        GB.Enabled = true;
                        SomeSettingsInvalid |= UpdateControlWithValue(control, Settings,
                            SettingName, values[2].Trim(), Remote);
                    }
                }
            }

            return SomeSettingsInvalid;
        }

        /// <summary>
        /// Get the country code from the modem as a string, or "--" if unknown or not locked to country.
        /// </summary>
        /// <param name="Session">The session.  Must not be null.</param>
        /// <param name="GetCC">The function to get the country code, given the modem object.  Must not be null.</param>
        /// <returns>The country code string.</returns>
        string GetCountryCodeFromSession(RFD.RFD900.TSession Session, 
            Func<RFD.RFD900.RFD900xuxRevN, RFD.RFD900.RFD900xux.TCountry> GetCC)
        {
            RFD.RFD900.RFD900xux.TCountry CC;
            var Mdm = Session.GetModemObject();

            if (Mdm == null || !(Mdm is RFD.RFD900.RFD900xuxRevN) ||
                !RFD.RFD900.RFD900xux.GetIsCountryLocked(CC = GetCC((RFD.RFD900.RFD900xuxRevN)Mdm)))
            {
                return "--";
            }
            else
            {
                return CC.ToString();
            }
        }

        /// <summary>
        /// Load settings button evt hdlr
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void BUT_getcurrent_Click(object sender, EventArgs e)
        {
            ExecuteEmbeddedOperation(ReadCurrentSettings);
        }

        private void ReadCurrentSettings()
        {
            //System.Diagnostics.Stopwatch SW = new System.Diagnostics.Stopwatch();
            //SW.Start();
            //EndSession();
            var Session = GetSession();

            if (Session == null)
            {
                return;
            }

            _AlreadyInEncCheckChangedEvtHdlr = true;
            bool entered = false, remoteRead = false;
            try
            {
                ClearEmbeddedSettings();
                _LocalLabelEditorPairs.Reset();
                _RemoteLabelEditorPairs.Reset();
                ResetAllControls(groupBoxLocal);
                ResetAllControls(groupBoxRemote);
                SetupCBWithDefaultEncryptionOptions(ENCRYPTION_LEVEL);
                SetupCBWithDefaultEncryptionOptions(RENCRYPTION_LEVEL);
                EnableConfigControls(false, false);
                EnableProgrammingControls(false);
                lbl_status.Text = "Connecting";
                entered = Session.PutIntoATCommandMode() == RFD.RFD900.TSession.TMode.AT_COMMAND;
                if (entered)
                {
                    doCommand(Session.Port, "AT&T", false, 1);
                    ATI.Text = doCommand(Session.Port, "ATI").Trim();
                    string LocalFWVer = RFD.RFD900.RFD900.ATIResponseToFWVersion(ATI.Text);
                    string bandReply = doCommand(Session.Port, "ATI3").Trim();
                    bool multipoint = ATI.Text.StartsWith("[") || bandReply.StartsWith("[");
                    // The board and band identify menu suggestions. An unknown ID
                    // must not discard an otherwise readable set of S registers.
                    var freq = TryRadioId(bandReply, out var band)
                        ? (Uploader.Frequency)band : Uploader.Frequency.FAILED;
                    ATI3.Text = freq == Uploader.Frequency.FAILED ? "未識別" : freq.ToString();
                    Session.Board = TryRadioId(doCommand(Session.Port, "ATI2"), out var id)
                        ? (Uploader.Board)id : Uploader.Board.FAILED;
                    txtCountry.Text = GetCountryCodeFromSession(Session,
                                    (m) => m.GetCountryCode());

                    ATI2.Text = Session.Board == Uploader.Board.FAILED ? "未識別" : Session.Board.ToString();

                    if (Session.Board == Uploader.Board.DEVICE_ID_RFD900X)
                    {
                        //RFD900x has a new set of acceptable settings ranges...
                        SERIAL_SPEED.DataSource = new int[] { 1, 2, 4, 9, 19, 38, 57, 115, 230, 460 };
                        RSERIAL_SPEED.DataSource = new int[] { 1, 2, 4, 9, 19, 38, 57, 115, 230, 460 };

                        AIR_SPEED.DataSource = new int[] { 4, 64, 125, 250, 500 };
                        RAIR_SPEED.DataSource = new int[] { 4, 64, 125, 250, 500 };

                        if (ATI.Text.Contains("ASYNC"))
                        {
                            NETID.DataSource = Range(0, 1, 255);
                            RNETID.DataSource = Range(0, 1, 255);
                        }
                        else
                        {
                            NETID.DataSource = Range(0, 1, 65535);
                            RNETID.DataSource = Range(0, 1, 65535);
                        }

                        MIN_FREQ.DataSource = Range(902000, 1000, 927000);
                        RMIN_FREQ.DataSource = Range(902000, 1000, 927000);

                        MAX_FREQ.DataSource = Range(903000, 1000, 928000);
                        RMAX_FREQ.DataSource = Range(903000, 1000, 928000);

                        NUM_CHANNELS.DataSource = Range(1, 1, 50);
                        RNUM_CHANNELS.DataSource = Range(1, 1, 50);

                        MAX_WINDOW.DataSource = Range(20, 1, 400);
                        RMAX_WINDOW.DataSource = Range(20, 1, 400);

                    }
                    else
                    {
                        RestoreAllDefaultCBObjects();
                    }

                    // 8 and 9
                    if (freq == Uploader.Frequency.FREQ_915)
                    {
                        MIN_FREQ.DataSource = Range(902000, 1000, 927000);
                        RMIN_FREQ.DataSource = Range(902000, 1000, 927000);

                        MAX_FREQ.DataSource = Range(903000, 1000, 928000);
                        RMAX_FREQ.DataSource = Range(903000, 1000, 928000);
                    }
                    else if (freq == Uploader.Frequency.FREQ_433)
                    {
                        MIN_FREQ.DataSource = Range(414000, 50, 460000);
                        RMIN_FREQ.DataSource = Range(414000, 50, 460000);

                        MAX_FREQ.DataSource = Range(414000, 50, 460000);
                        RMAX_FREQ.DataSource = Range(414000, 50, 460000);
                    }
                    else if (freq == Uploader.Frequency.FREQ_470)
                    {
                        MIN_FREQ.DataSource = Range(450000, 50, 490000);
                        RMIN_FREQ.DataSource = Range(450000, 50, 490000);
                        MAX_FREQ.DataSource = Range(450000, 50, 490000);
                        RMAX_FREQ.DataSource = Range(450000, 50, 490000);
                    }
                    else if (freq == Uploader.Frequency.FREQ_868)
                    {
                        MIN_FREQ.DataSource = Range(849000, 1000, 889000);
                        RMIN_FREQ.DataSource = Range(849000, 1000, 889000);

                        MAX_FREQ.DataSource = Range(849000, 1000, 889000);
                        RMAX_FREQ.DataSource = Range(849000, 1000, 889000);
                    }

                    DUTY_CYCLE.DataSource = Range(0, 1, 100);
                    RDUTY_CYCLE.DataSource = Range(0, 1, 100);
                    LBT_RSSI.DataSource = new[] { 0 }.Concat(Range(25, 1, 220)).ToArray();
                    RLBT_RSSI.DataSource = new[] { 0 }.Concat(Range(25, 1, 220)).ToArray();

                    SetupComboForMavlink(MAVLINK, multipoint);
                    RSSI.Text = doCommand(Session.Port, "ATI7").Trim();
                    bool localIncomplete = ReadRadioSide(Session, false, Session.Board, null, out var local);
                    if (local == null)
                    {
                        lbl_status.Text = "本機參數不完整，請重新讀取。";
                        return;
                    }
                    _LocalSettings = local;
                    bool remoteIncomplete = false;
                    string remoteInfo = doCommand(Session.Port, "RTI").Trim();
                    RTI.Text = remoteInfo.Length < 5 || ReplyLine(remoteInfo).StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)
                        ? "" : remoteInfo;
                    if (RTI.Text.Length > 0)
                    {
                        remoteRead = true;
                        txtRCountry.Text = GetCountryCodeFromSession(Session, m => m.GetRemoteCountryCode());
                        var remoteBoard = TryRadioId(doCommand(Session.Port, "RTI2"), out var remoteId)
                            ? (Uploader.Board)remoteId : Uploader.Board.FAILED;
                        RTI2.Text = remoteBoard == Uploader.Board.FAILED ? "未識別" : remoteBoard.ToString();
                        SetupComboForMavlink(RMAVLINK, multipoint || RTI.Text.StartsWith("["));
                        var remoteVersion = RFD.RFD900.RFD900.ATIResponseToFWVersion(RTI.Text);
                        remoteIncomplete = ReadRadioSide(Session, true, remoteBoard,
                            LocalFWVer != null && LocalFWVer == remoteVersion ? local.Settings : null, out _RemoteSettings);
                    }
                    lbl_status.Text = (localIncomplete ? "本機參數不完整" : "本機已讀取") +
                        (RTI.Text.Length == 0 ? "，遠端未連線。" :
                         remoteIncomplete ? "，遠端參數不完整。" : "，遠端已讀取。") +
                        (localIncomplete || remoteIncomplete ? " 請重新讀取。" : "");
                }
                else
                {
                    lbl_status.Text = "Fail";
                    ShowRadioMessage("Failed to enter command mode.  Try power-cycling modem.");
                }
            }
            catch (Exception ex)
            {
                lbl_status.Text = (remoteRead ? "本機已讀取，遠端未讀取。" : "本機設定未讀取。") + ex.Message;
            }
            finally
            {
                try { if (entered && Session.Port.IsOpen) Session.PutIntoTransparentMode(); }
                catch (Exception ex) { lbl_status.Text += " 結束通訊失敗。" + ex.Message; }
                _AlreadyInEncCheckChangedEvtHdlr = false;
                RestoreRadioControls();
            }
        }

        private static bool TryRadioId(string reply, out byte value)
        {
            var text = ReplyLine(reply);
            bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            return byte.TryParse(hex ? text.Substring(2) : text,
                hex ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        // Only bind values that the selected side actually returned. A missing
        // remote must neither invalidate the local modem nor reuse an old remote.
        private bool ReadRadioSide(RFD.RFD900.TSession session, bool remote, Uploader.Board board,
            Dictionary<string, RFD.RFD900.TBaseSetting> ranges, out RFD.RFD900.TSettings result)
        {
            result = null;
            string response = null;
            Dictionary<string, RFD.RFD900.TBaseSetting> settings = null;
            bool incomplete = true;
            for (int attempt = 0; attempt < 2 && incomplete; attempt++)
            {
                string raw = doCommand(session.Port, remote ? "RTI5" : "ATI5", true);
                if (!RFD.RFD900.TSession.TryParseSettingsSnapshot(raw, out var snapshot) ||
                    snapshot.Keys.All(k => k == "FORMAT")) continue;
                var parsed = session.GetSettings(remote, board, raw, ranges, out _);
                if (parsed.Count < snapshot.Count) continue;
                bool partial = session.LastSnapshotIncomplete ||
                    (board == Uploader.Board.DEVICE_ID_HM_TRP && snapshot.ContainsKey("FORMAT") &&
                     (!snapshot.ContainsKey("NETID") || !snapshot.ContainsKey("AIR_SPEED")));
                if (partial && settings != null && parsed.Count <= settings.Count) continue;
                response = raw;
                settings = parsed;
                incomplete = partial;
            }
            if (settings == null) return true;
            var group = remote ? groupBoxRemote : groupBoxLocal;
            var register = remote ? _RemoteLabelEditorPairs : _LocalLabelEditorPairs;
            var extra = remote ? _RemoteExtraParams : _LocalExtraParams;
            var banner = remote ? RTI.Text : ATI.Text;
            var model = banner.Contains("ASYNC") ? Model.ASYNC :
                banner.Contains("MP on") && board == Uploader.Board.DEVICE_ID_RFD900X ? Model.MULTIPOINT_X :
                response.TrimStart().StartsWith("[") ? Model.MULTIPOINT : Model.P2P;
            if (!remote) DisableRFD900xControls();
            register.Reset();
            extra.SetModel(model, settings);
            var rows = settings.Values.OfType<RFD.RFD900.TShortSetting>()
                .Select(s => s.Designator + ":" + s.Name + "=" + s.GetValueAsString()).ToArray();
            bool invalid = SetUpControlsWithValues(group, remote, rows, settings);
            var key = remote ? RAESKEY : AESKEY;
            var level = remote ? RENCRYPTION_LEVEL : ENCRYPTION_LEVEL;
            key.Text = settings.TryGetValue("AESKEY", out var value) ? value.GetValueAsString() : "";
            key.Enabled = settings.ContainsKey("ENCRYPTION_LEVEL") && GetIsEncryptionEnabled(level);
            if (!remote) btnRandom.Enabled = key.Enabled;
            result = new RFD.RFD900.TSettings(settings);
            return invalid || incomplete;
        }
        void UpdateSetPPMFailSafeButtons()
        {
            BUT_SetPPMFailSafe.Enabled = GPO1_1R_COUT.Enabled && GPO1_1R_COUT.Checked;
            BUT_SetPPMFailSafeRemote.Enabled = RGPO1_1R_COUT.Enabled && RGPO1_1R_COUT.Checked;
        }

        /// <summary>
        /// Tries to put the radio into AT command mode.
        /// </summary>
        /// <param name="comPort"></param>
        /// <returns></returns>
        public bool doConnect(ICommsSerial comPort)
        {
            try
            {
                Console.WriteLine("doConnect");

                var trys = 1;

                // setup a known enviroment
                comPort.Write("ATO\r\n");

                retry:

                // wait
                Sleep(1500, comPort);
                comPort.DiscardInBuffer();
                // send config string
                comPort.Write("+");
                Sleep(200, comPort);
                comPort.Write("+");
                Sleep(200, comPort);
                comPort.Write("+");
                Sleep(1500, comPort);
                // check for config response "OK"
                log.Info("Connect btr " + comPort.BytesToRead + " baud " + comPort.BaudRate);
                // allow time for data/response

                if (comPort.BytesToRead == 0 && trys <= 3)
                {
                    trys++;
                    log.Info("doConnect retry");
                    goto retry;
                }

                var buffer = new byte[20];
                var len = comPort.Read(buffer, 0, buffer.Length);
                var conn = Encoding.ASCII.GetString(buffer, 0, len);
                log.Info("Connect first response " + conn.Replace('\0', ' ') + " " + conn.Length);
                if (conn.Contains("OK"))
                {
                    //return true;
                }
                else
                {
                    // cleanup incase we are already in cmd mode
                    comPort.Write("\r\n");
                }

                doCommand(comPort, "AT&T", false, 1);

                var version = doCommand(comPort, "ATI");

                log.Info("Connect Version: " + version.Trim() + "\n");

                var regex = new Regex(@"SiK\s+(.*)\s+on\s+(.*)");

                if (regex.IsMatch(version))
                {
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private void BUT_Syncoptions_Click(object sender, EventArgs e)
        {
            if (_LocalSettings == null || _RemoteSettings == null)
            {
                lbl_status.Text = fmtChinese ? "請先讀取本機與遠端設定。" : "Read both radios before copying.";
                return;
            }

            // Copy by protocol value. The two radios can have different lists,
            // labels, register numbers and optional features.
            var skipped = new List<string>();
            var wasUpdating = _AlreadyInEncCheckChangedEvtHdlr;
            _AlreadyInEncCheckChangedEvtHdlr = true;
            try
            {
                foreach (var name in new[] { "AIR_SPEED", "NETID", "ECC", "MAVLINK", "MIN_FREQ", "MAX_FREQ",
                    "NUM_CHANNELS", "LBT_RSSI", "MAX_WINDOW", "MANCHESTER", "ENCRYPTION_LEVEL" })
                {
                    if (!_LocalSettings.Settings.ContainsKey(name)) continue;
                    var source = FindControlInGroupBox(groupBoxLocal, name);
                    var target = FindControlInGroupBox(groupBoxRemote, "R" + name);
                    var value = source is ComboBox combo ? GetCBValue(combo) :
                        source is CheckBox check && check.CheckState != CheckState.Indeterminate
                            ? (check.Checked ? "1" : "0") : null;
                    if (!_RemoteSettings.Settings.ContainsKey(name) || target == null ||
                        !int.TryParse(value, out _) ||
                        UpdateControlWithValue(target, _RemoteSettings.Settings, name, value, true))
                    {
                        skipped.Add(name);
                        continue;
                    }

                    if (name == "ENCRYPTION_LEVEL")
                    {
                        RAESKEY.Enabled = GetIsEncryptionEnabled(RENCRYPTION_LEVEL);
                        if (RAESKEY.Enabled)
                        {
                            if (string.IsNullOrWhiteSpace(AESKEY.Text)) skipped.Add("AESKEY");
                            else RAESKEY.Text = AESKEY.Text;
                        }
                    }
                }
            }
            finally
            {
                _AlreadyInEncCheckChangedEvtHdlr = wasUpdating;
            }
            lbl_status.Text = skipped.Count == 0
                ? (fmtChinese ? "已複製至遠端欄位，尚未寫入。" : "Copied to remote fields. Changes are not saved.")
                : (fmtChinese ? "尚未寫入，以下欄位未複製 " : "Not saved. Skipped ") + string.Join(", ", skipped);
        }

        private void linkLabel1_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            ShowRadioMessage(@"The Sik Radios have 2 status LEDs, one red and one green.
green LED blinking - searching for another radio 
green LED solid - link is established with another radio 
red LED flashing - transmitting data 
red LED solid - in firmware update mode");
        }

        private void BUT_resettodefault_Click(object sender, EventArgs e)
        {
            ExecuteEmbeddedOperation(ResetRadioDefaults);
        }

        void UpdateStatus(string Status)
        {
            //lblStatus.Text = Status;
            lbl_status.Text = Status;
            Application.DoEvents();
        }

        void UpdateStatusCallback(string Status, double Progress)
        {
            if (Status != null)
            {
                UpdateStatus(Status);
            }
            if (!double.IsNaN(Progress))
            {
                ProgressEvtHdlr(Progress);
            }
        }

        void EnableConfigControls(bool Enable, bool SaveSettingsEnable)
        {
            groupBoxLocal.Enabled = SaveSettingsEnable;
            groupBoxRemote.Enabled = SaveSettingsEnable && _RemoteSettings != null;
            BUT_Syncoptions.Enabled = SaveSettingsEnable && _RemoteSettings != null;
            BUT_SetPPMFailSafe.Enabled = SaveSettingsEnable;
            BUT_getcurrent.Enabled = Enable;
            BUT_savesettings.Enabled = SaveSettingsEnable;
            BUT_resettodefault.Enabled = Enable;
        }
        public static void ResetAllControls(Control form)
        {
            {
                foreach (Control control in form.Controls)
                {
                    control.Enabled = control is Label || (control is TextBox text && text.ReadOnly);
                    if (control is TextBox)
                    {
                        TextBox textBox = (TextBox)control;
                        textBox.Text = null;
                    }

                    if (control is ComboBox)
                    {
                        ComboBox comboBox = (ComboBox)control;
                        if (comboBox.Items.Count > 0)
                            comboBox.SelectedIndex = 0;
                    }

                    if (control is CheckBox)
                    {
                        CheckBox checkBox = (CheckBox)control;
                        checkBox.Checked = false;
                    }

                    if (control is ListBox)
                    {
                        ListBox listBox = (ListBox)control;
                        listBox.ClearSelected();
                    }
                }
            }
        }

        void EnableProgrammingControls(bool Enable)
        {
            BUT_loadcustom.Enabled = Enable;
        }

        void DisableRFD900xControls()
        {
            GPI1_1R_CIN.Enabled = false;
            RGPI1_1R_CIN.Enabled = false;
            GPO1_1R_COUT.Enabled = false;
            RGPO1_1R_COUT.Enabled = false;
        }

        private void BUT_loadcustom_Click(object sender, EventArgs e)
        {
            ExecuteEmbeddedOperation(() => ProgramFirmware(true));
        }

        void ProgramFirmware(bool Custom)
        {
            if (!ConfirmEmbeddedWrite("更新韌體", "數傳將暫時中斷。請確認硬體型號、韌體來源與供電穩定。")) return;
            EnableProgrammingControls(false);
            EnableConfigControls(false, false);

            try
            {
                //EndSession();
                var Session = GetSession();
                if (Session == null) return;
                UpdateStatus("Determining mode...");
                var Mode = Session.GetMode();
                UpdateStatus("Mode is " + Mode.ToString());
                //Console.WriteLine("Mode is " + Mode.ToString());
                //port.Close();

                RFD.RFD900.RFD900 RFD900 = _Session.GetModemObject();

                if (RFD900 == null)
                {
                    UpdateStatus("Unknown modem");
                    ShowRadioMessage("Couldn't communicate with modem.  Try power-cycling modem.");
                    EndSession();
                }
                else
                {
                    if (Custom)
                    {
                        UpdateStatus("Asking user for firmware file");
                    }
                    else
                    {
                        UpdateStatus("Getting firmware from internet");
                    }
                    if (getFirmware(RFD900.Board, RFD900, Custom))
                    {
                        UpdateStatus("Programming firmware into device");
                        if (RFD900.ProgramFirmware(firmwarefile, UpdateStatusCallback))
                        {
                            UpdateStatus("Programmed firmware into device");
                        }
                        else
                        {
                            UpdateStatus("Programming failed.  (Try again?)");
                        }
                        EndSession();
                    }
                    else
                    {
                        UpdateStatus("Firmware file selection cancelled");
                    }
                }
            }
            catch
            {
                try
                {
                    UpdateStatus("Programming failed.  (Try again?)");
                    EndSession();
                }
                catch
                {
                }
            }
            finally
            {
                EnableProgrammingControls(true);
                EnableConfigControls(true, false);
            }
            //UploadFW(true);
        }

        void ProgressEvtHdlr(double Completed)
        {
            try
            {
                Progressbar.Minimum = 0;
                Progressbar.Maximum = 100;
                Progressbar.Value = Math.Min((int)(Completed * 100F), 100);
                Application.DoEvents();
                
            }
            catch
            {
                //Console.WriteLine("Failed");
            }
        }

        private void Progressbar_Click(object sender, EventArgs e)
        {
            beta = !beta;
            ShowRadioMessage("Beta set to " + beta);
        }

        private void linkLabel_mavlink_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            MAVLINK.SelectedValue = 1;
            MAX_WINDOW.Text = 131.ToString();

            RMAVLINK.SelectedValue = 1;
            RMAX_WINDOW.Text = 131.ToString();
        }

        private void linkLabel_lowlatency_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            MAVLINK.SelectedValue = 2;
            MAX_WINDOW.Text = 33.ToString();

            RMAVLINK.SelectedValue = 2;
            RMAX_WINDOW.Text = 33.ToString();
        }

        public enum mavlink_option
        {
            RawData = 0,
            Mavlink = 1,
            LowLatency = 2
        }

        private enum mavlink_option_simple
        {
            RawData = 0,
            Mavlink = 1,
        }

        private void BUT_SetPPMFailSafe_Click(object sender, EventArgs e)
        {
            ExecuteEmbeddedOperation(() =>
            {
                if (ConfirmEmbeddedWrite("設定 PPM 失控保護", "將記錄本機目前 PPM 訊號作為失控保護值。"))
                    SetPPMFailSafe("AT&R", "AT&W");
            });
        }

        RFD.RFD900.TSession GetSession()
        {

            if (EmbeddedPortProvider != null)
            {
                try
                {
                    // The embedded page owns a dedicated port; never close or
                    // reconfigure MainV2.comPort to acquire the radio.
                    var port = EmbeddedPortProvider();
                    if (port == null) return null;
                    if (_Session == null) _Session = new RFD.RFD900.TSession(port, port.BaudRate);
                    return _Session;
                }
                catch (Exception ex) { ShowRadioMessage("Invalid ComPort or in use" + "\r\n" + ex.Message); return null; }
            }

            if (_Session == null)
            {
                try
                {
                    var p = MissionPlanner.Radio.ComPort.GetComPortForSiKRadio();

                    if (p != null)
                    {
                        _Session = new RFD.RFD900.TSession(p, MainV2.comPort.BaseStream.BaudRate);
                    }
                }
                catch
                {
                    ShowRadioMessage("Invalid ComPort or in use");
                    return null;
                }
            }
            else if (_Session.Port.BaudRate != MainV2.comPort.BaseStream.BaudRate ||
                (MainV2.comPort.BaseStream.PortName != "TCP" && (_Session.Port.PortName != MainV2.comPort.BaseStream.PortName)))
            {
                _Session.Dispose();
                _Session = null;
                return GetSession();
            }
            return _Session;
        }

        private void EndSession()
        {
            if (_Session != null)
            {
                _Session.Dispose();
                _Session = null;
            }
            if (DoDisconnectReconnect != null)
            {
                DoDisconnectReconnect();
            }
            if (EmbeddedPortProvider != null) EmbeddedPortRelease?.Invoke();
        }

        // Selection, direct input, file import and copy only stage the new level.
        // Send it together with the key when the user explicitly saves.
        private bool _AlreadyInEncCheckChangedEvtHdlr;

        private void ENCRYPTION_LEVEL_CheckedChanged(object sender, EventArgs e)
        {
            if (!_AlreadyInEncCheckChangedEvtHdlr && ENCRYPTION_LEVEL.Enabled)
                AESKEY.Enabled = btnRandom.Enabled = GetIsEncryptionEnabled(ENCRYPTION_LEVEL);
        }

        private void RENCRYPTION_LEVEL_CheckedChanged(object sender, EventArgs e)
        {
            if (!_AlreadyInEncCheckChangedEvtHdlr && RENCRYPTION_LEVEL.Enabled)
                RAESKEY.Enabled = GetIsEncryptionEnabled(RENCRYPTION_LEVEL);
        }
        /// <summary>
        /// Get a random key as a hex numeral string, with the given QTY of hex numerals.
        /// </summary>
        /// <param name="QTYHexDigits">The QTY of hex numerals.</param>
        /// <returns>The key.  Never null.</returns>
        string GetRandomKey(int QTYHexDigits)
        {
            var bytes = new byte[(QTYHexDigits + 1) / 2];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").Substring(0, QTYHexDigits);
        }

        private void btnRandom_Click(object sender, EventArgs e)
        {
            AESKEY.Text = GetRandomKey(GetEncryptionMaxKeyLength(ENCRYPTION_LEVEL));
            RAESKEY.Text = AESKEY.Text;
        }

        private void btnCommsLog_Click(object sender, EventArgs e)
        {
            
        }

        private void BUT_SetPPMFailSafeRemote_Click(object sender, EventArgs e)
        {
            ExecuteEmbeddedOperation(() =>
            {
                if (ConfirmEmbeddedWrite("設定遠端 PPM 失控保護", "將記錄遠端目前 PPM 訊號作為失控保護值。"))
                    SetPPMFailSafe("RT&R", "RT&W");
            });
        }

        /// <summary>
        /// Save settings from GUI to file.  
        /// </summary>
        /// <param name="S">The settings read from the modem.  Must not be null.</param>
        /// <param name="GB">The relevant GUI groupbox.</param>
        /// <param name="Remote">true if remote modem, false if local modem.</param>
        void SaveToFile(RFD.RFD900.TSettings S, GroupBox GB,
            bool Remote)
        {
            if (S == null) { ShowRadioMessage("Please read settings first."); return; }
            //Get the settings which have changed in the GUI, and their values.
            Dictionary<string, RFD.RFD900.TBaseSetting> Updated;
            try { Updated = GetUpdatedSettingsFromGroupBox(S.Settings, GB, Remote); }
            catch (FormatException ex) { ShowRadioMessage(ex.Message); return; }

            //Include the settings which haven't changed.
            foreach (var kvp in S.Settings)
            {
                if (!Updated.ContainsKey(kvp.Key))
                {
                    Updated[kvp.Key] = kvp.Value;
                }
            }

            //Save to file...
            RFD.RFD900.TSettings ToSave = new RFD.RFD900.TSettings(Updated);

            if (dlgSave.ShowDialog() == DialogResult.OK)
            {
                if (ToSave.SaveToFile(dlgSave.FileName))
                {
                    ShowRadioMessage("Saved settings to " + dlgSave.FileName + " OK");
                }
                else
                {
                    ShowRadioMessage("Failed to save settings to " + dlgSave.FileName);
                }
            }
        }

        private void btnSaveToFile_Click(object sender, EventArgs e)
        {
            SaveToFile(_LocalSettings, groupBoxLocal, false);
        }

        /// <summary>
        /// Load settings from file into the GUI.
        /// </summary>
        /// <param name="S">The settings loaded from the modem.  These aren't modified by this function.  Must not be null.</param>
        /// <param name="GB">The relevant GUI groupbox.  Must not be null.</param>
        /// <param name="Remote">true if for the remote modem, false if for the local modem.</param>
        private void LoadFromFile(RFD.RFD900.TSettings S, GroupBox GB, bool Remote)
        {
            if (S == null) { ShowRadioMessage("Please read settings first."); return; }
            if (dlgOpen.ShowDialog() == DialogResult.OK)
            {
                S = S.Clone();

                var x = S.LoadFromFile(dlgOpen.FileName);

                if (x == null)
                {
                    ShowRadioMessage("Failed to load settings from " + dlgOpen.FileName);
                }
                else
                {
                    UpdateControlsWithValues(GB, Remote, S.Settings);

                    string Temp = "Loaded\n";

                    foreach (var kvp in x)
                    {
                        Temp += kvp.Value.Name + " = " + (kvp.Key == "AESKEY" ? "******" : kvp.Value.Value) + "\n";
                    }

                    Temp += "from " + dlgOpen.FileName + " OK";

                    ShowRadioMessage(Temp);
                }
            }
        }


        private void btnLoadFromFile_Click(object sender, EventArgs e)
        {
            LoadFromFile(_LocalSettings, groupBoxLocal, false);
        }

        private void btnRemoteLoadFromFile_Click(object sender, EventArgs e)
        {
            LoadFromFile(_RemoteSettings, groupBoxRemote, true);
        }

        private void btnRemoteSaveToFile_Click(object sender, EventArgs e)
        {
            SaveToFile(_RemoteSettings, groupBoxRemote, true);
        }

        public string Header
        {
            get
            {
                return "Settings";
            }
        }

    }
}
