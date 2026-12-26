using MissionPlanner.ArduPilot;
using MissionPlanner.Controls;
using MissionPlanner.Utilities;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace MissionPlanner.GCSViews.ConfigurationView
{
    public partial class ConfigArducopter : MyUserControl, IActivate, IDeactivate
    {
        // from http://stackoverflow.com/questions/2512781/winforms-big-paragraph-tooltip/2512895#2512895
        private const int maximumSingleLineTooltipLength = 50;
        private static Hashtable tooltips = new Hashtable();
        private readonly Hashtable changes = new Hashtable();
        internal bool startup = true;
        private CancellationTokenSource refreshCancellation;
        private CancellationTokenSource writeCancellation;
        private readonly MavlinkNumericUpDown THR_HOVER = new MavlinkNumericUpDown();

        public void Deactivate() { refreshCancellation?.Cancel(); writeCancellation?.Cancel(); }

        public ConfigArducopter()
        {
            InitializeComponent();
            AddHoverControl();
            groupBox4.Text = "WPNav (m/s；半徑 m)";
            label16.Text = "速度 m/s";
            label15.Text = "半徑 m";
            label27.Text = "上升 m/s";
            label13.Text = "下降 m/s";
            label9.Text = "Loiter m/s";
            BUT_rerequestparams.Text = "更新當頁參數";
            Disposed += (s, e) => { refreshCancellation?.Cancel(); writeCancellation?.Cancel(); };
        }

        private void AddHoverControl()
        {
            var oldBottom = groupBox2.Bottom;
            var rowHeight = Math.Max(24, THR_ACCEL_IMAX.Height + 4);
            THR_HOVER.Name = "THR_HOVER";
            THR_HOVER.SetBounds(THR_ACCEL_IMAX.Left, THR_ACCEL_IMAX.Top + rowHeight,
                THR_ACCEL_IMAX.Width, THR_ACCEL_IMAX.Height);
            THR_HOVER.DecimalPlaces = 4;
            THR_HOVER.Increment = 0.001m;
            THR_HOVER.Minimum = 0.125m;
            THR_HOVER.Maximum = 0.6875m;
            THR_HOVER.TabIndex = THR_ACCEL_IMAX.TabIndex + 1;
            THR_HOVER.ValueUpdated += numeric_ValueUpdated;
            groupBox2.Controls.Add(THR_HOVER);
            groupBox2.Controls.Add(new Label { Name = "FMT_HoverLabel", Text = "HOVER",
                AutoSize = false, Location = new Point(8, THR_HOVER.Top),
                Size = new Size(THR_HOVER.Left - 12, THR_HOVER.Height),
                TextAlign = ContentAlignment.MiddleLeft });
            groupBox2.Height = Math.Max(groupBox2.Height, THR_HOVER.Bottom + 12);
            var extra = groupBox2.Bottom - oldBottom;
            foreach (Control control in Controls)
                if (control != groupBox2 && control.Top >= oldBottom)
                    control.Top += extra;

            // Resource positions put the RC selectors across the group borders. Keep
            // each selector row below its heading and use one consistent row spacing.
            TUNE.Top = groupBox5.Bottom + 6;
            myLabel2.Top = TUNE.Top;
            TUNE_LOW.Top = TUNE_HIGH.Top = TUNE.Bottom + 8;
            myLabel3.Top = TUNE_LOW.Top;
            var options = new Control[] { CH6_OPTION, CH7_OPTION, CH8_OPTION, CH9_OPTION, CH10_OPTION };
            var captions = new Control[] { label52, myLabel1, myLabel4, myLabel5, myLabel6 };
            var optionTop = groupBox7.Bottom + 6;
            var optionStep = Math.Max(27, CH6_OPTION.Height + 7);
            for (int i = 0; i < options.Length; i++)
            {
                options[i].Top = optionTop + i * optionStep;
                captions[i].Top = options[i].Top;
            }
        }

        internal void BindHoverControl(MAVLink.MAVLinkParamList parameters, bool quadPlane)
        {
            // Never bind a different vehicle family's hover parameter as a fallback.
            THR_HOVER.setup(0.125f, 0.6875f, 1, 0.001f,
                quadPlane ? "Q_M_THST_HOVER" : "MOT_THST_HOVER", parameters);
            THR_HOVER.DecimalPlaces = Math.Max(4, THR_HOVER.DecimalPlaces);
            toolTip1.SetToolTip(THR_HOVER, THR_HOVER.ParamName +
                "：懸停所需的正規化推力，0.35 表示 35%（不是 PWM 或油門搖桿位置）。" +
                "啟用 HOVER_LEARN 時，飛控仍可能更新此值；本欄不變更學習設定。按「寫入參數」才送出。");
        }

        public void Activate()
        {
            if (refreshCancellation != null || writeCancellation != null) return;
            if (!MainV2.comPort.BaseStream.IsOpen)
            {
                Enabled = false;
                return;
            }

            if (MainV2.comPort.MAV.cs.firmware == Firmwares.ArduCopter2 || MainV2.comPort.MAV.param.ContainsKey("Q_ENABLE") && MainV2.comPort.MAV.param["Q_ENABLE"].Value != 0)
            {
                Enabled = true;
            }
            else
            {
                Enabled = false;
                return;
            }

            startup = true;
            try
            {
            changes.Clear();
            BindHoverControl(MainV2.comPort.MAV.param,
                MainV2.comPort.MAV.cs.firmware != Firmwares.ArduCopter2);

            // ensure the fields are populated before setting them
            TUNE.setup(
                ParameterMetaDataRepository
                    .GetParameterOptionsInt("TUNE", MainV2.comPort.MAV.cs.firmware.ToString())
                    .ToList(), "TUNE", MainV2.comPort.MAV.param);

            CH6_OPTION.setup(new[] { "CH6_OPT", "CH6_OPTION", "RC6_OPTION", "RC6_OPTION" }, MainV2.comPort.MAV.param);
            CH7_OPTION.setup(new[] {"CH7_OPT", "CH7_OPTION", "RC7_OPTION", "RC7_OPTION"}, MainV2.comPort.MAV.param);
            CH8_OPTION.setup(new[] {"CH8_OPT", "CH8_OPTION", "RC8_OPTION", "RC8_OPTION"}, MainV2.comPort.MAV.param);
            CH9_OPTION.setup(new[] {"CH9_OPT", "CH9_OPTION", "RC9_OPTION", "RC9_OPTION"}, MainV2.comPort.MAV.param);
            CH10_OPTION.setup(new[] {"CH10_OPT", "CH10_OPTION", "RC10_OPTION", "RC10_OPTION"}, MainV2.comPort.MAV.param);

            TUNE_LOW.setup(0, 10000, 1, 0.01f, new[] {"TUNE_LOW", "TUNE_MIN"},
                MainV2.comPort.MAV.param);
            TUNE_HIGH.setup(0, 10000, 1, 0.01f, new[] {"TUNE_HIGH", "TUNE_MAX"},
                MainV2.comPort.MAV.param);

            BindPositionControls(MainV2.comPort.MAV.param);
            LOITER_LAT_D.setup(0, 0, 1, 0.001f, new[] {"LOITER_LAT_D", "PSC_VELXY_D", "Q_P_VELXY_D", "PSC_NE_VEL_D", "Q_P_NE_VEL_D"},
                MainV2.comPort.MAV.param);
            LOITER_LAT_I.setup(0, 0, 1, 0.001f, new[] {"LOITER_LAT_I", "VEL_XY_I", "PSC_VELXY_I", "Q_P_VELXY_I", "PSC_NE_VEL_I", "Q_P_NE_VEL_I"},
                MainV2.comPort.MAV.param);
            LOITER_LAT_P.setup(0, 0, 1, 0.001f, new[] {"LOITER_LAT_P", "VEL_XY_P", "PSC_VELXY_P", "Q_P_VELXY_P", "PSC_NE_VEL_P", "Q_P_NE_VEL_P"},
                MainV2.comPort.MAV.param);

            RATE_PIT_P.setup(0, 0, 1, 0.001f, new[] { "RATE_PIT_P", "ATC_RAT_PIT_P", "Q_A_RAT_PIT_P" }, MainV2.comPort.MAV.param);
            RATE_PIT_I.setup(0, 0, 1, 0.001f, new[] { "RATE_PIT_I", "ATC_RAT_PIT_I", "Q_A_RAT_PIT_I" }, MainV2.comPort.MAV.param);
            RATE_PIT_D.setup(0, 0, 1, 0.0001f, new[] {"RATE_PIT_D", "ATC_RAT_PIT_D", "Q_A_RAT_PIT_D"}, MainV2.comPort.MAV.param);
            if (MainV2.comPort.MAV.param.ContainsKey("ATC_RAT_PIT_IMAX") || MainV2.comPort.MAV.param.ContainsKey("Q_A_RAT_PIT_IMAX")) // 3.4 changes scaling
                RATE_PIT_IMAX.setup(0, 0, 1, 1f, new[] {"ATC_RAT_PIT_IMAX", "Q_A_RAT_PIT_IMAX"},  MainV2.comPort.MAV.param);
            else
                RATE_PIT_IMAX.setup(0, 0, 10, 1f, new[] {"RATE_PIT_IMAX", "RATE_PIT_IMAX"}, MainV2.comPort.MAV.param);
            RATE_PIT_FILT.setup(0, 0, 1, 0.001f, new[] {"RATE_PIT_FILT", "ATC_RAT_PIT_FILT", "ATC_RAT_PIT_FLTE", "Q_A_RAT_PIT_FLTE"}, MainV2.comPort.MAV.param);
            ATC_RAT_PIT_FLTD.setup(0, 0, 1, 1f, new[] { "ATC_RAT_PIT_FLTD", "Q_A_RAT_PIT_FLTD" }, MainV2.comPort.MAV.param);
            ATC_RAT_PIT_FLTT.setup(0, 0, 1, 1f, new[] { "ATC_RAT_PIT_FLTT", "Q_A_RAT_PIT_FLTT" }, MainV2.comPort.MAV.param);

            RATE_RLL_P.setup(0, 0, 1, 0.001f, new[] { "RATE_RLL_P", "ATC_RAT_RLL_P", "Q_A_RAT_RLL_P" }, MainV2.comPort.MAV.param);
            RATE_RLL_I.setup(0, 0, 1, 0.001f, new[] { "RATE_RLL_I", "ATC_RAT_RLL_I", "Q_A_RAT_RLL_I" }, MainV2.comPort.MAV.param);
            RATE_RLL_D.setup(0, 0, 1, 0.0001f, new[] {"RATE_RLL_D", "ATC_RAT_RLL_D", "Q_A_RAT_RLL_D"}, MainV2.comPort.MAV.param);
            if (MainV2.comPort.MAV.param.ContainsKey("ATC_RAT_RLL_IMAX") || MainV2.comPort.MAV.param.ContainsKey("Q_A_RAT_RLL_IMAX")) // 3.4 changes scaling
                RATE_RLL_IMAX.setup(0, 0, 1, 1f, new[] {"ATC_RAT_RLL_IMAX", "Q_A_RAT_RLL_IMAX"}, MainV2.comPort.MAV.param);
            else
                RATE_RLL_IMAX.setup(0, 0, 10, 1f, new[] {"RATE_RLL_IMAX"}, MainV2.comPort.MAV.param);
            RATE_RLL_FILT.setup(0, 0, 1, 0.001f, new[] {"RATE_RLL_FILT", "ATC_RAT_RLL_FILT", "ATC_RAT_RLL_FLTE", "Q_A_RAT_RLL_FLTE"}, MainV2.comPort.MAV.param);
            ATC_RAT_RLL_FLTD.setup(0, 0, 1, 1f, new[] { "ATC_RAT_RLL_FLTD", "Q_A_RAT_RLL_FLTD" }, MainV2.comPort.MAV.param);
            ATC_RAT_RLL_FLTT.setup(0, 0, 1, 1f, new[] { "ATC_RAT_RLL_FLTT", "Q_A_RAT_RLL_FLTT" }, MainV2.comPort.MAV.param);

            RATE_YAW_P.setup(0, 0, 1, 0.001f, new[] { "RATE_YAW_P", "ATC_RAT_YAW_P", "Q_A_RAT_YAW_P" }, MainV2.comPort.MAV.param);
            RATE_YAW_I.setup(0, 0, 1, 0.001f, new[] { "RATE_YAW_I", "ATC_RAT_YAW_I", "Q_A_RAT_YAW_I" }, MainV2.comPort.MAV.param);
            RATE_YAW_D.setup(0, 0, 1, 0.0001f, new[] {"RATE_YAW_D", "ATC_RAT_YAW_D", "Q_A_RAT_YAW_D"}, MainV2.comPort.MAV.param);
            if (MainV2.comPort.MAV.param.ContainsKey("ATC_RAT_YAW_IMAX") || MainV2.comPort.MAV.param.ContainsKey("Q_A_RAT_YAW_IMAX")) // 3.4 changes scaling
                RATE_YAW_IMAX.setup(0, 0, 1, 1f, new[] {"ATC_RAT_YAW_IMAX", "Q_A_RAT_YAW_IMAX"}, MainV2.comPort.MAV.param);
            else
                RATE_YAW_IMAX.setup(0, 0, 10, 1f, new[] {"RATE_YAW_IMAX"}, MainV2.comPort.MAV.param);
            RATE_YAW_FILT.setup(0, 0, 1, 0.001f, new[] {"RATE_YAW_FILT", "ATC_RAT_YAW_FILT", "ATC_RAT_YAW_FLTE", "Q_A_RAT_YAW_FLTE"}, MainV2.comPort.MAV.param);
            ATC_RAT_YAW_FLTD.setup(0, 0, 1, 1f, new[] { "ATC_RAT_YAW_FLTD", "Q_A_RAT_YAW_FLTD" }, MainV2.comPort.MAV.param);
            ATC_RAT_YAW_FLTT.setup(0, 0, 1, 1f, new[] { "ATC_RAT_YAW_FLTT", "Q_A_RAT_YAW_FLTT" }, MainV2.comPort.MAV.param);

            STB_PIT_P.setup(0, 0, 1, 0.001f, new[] {"STB_PIT_P", "ATC_ANG_PIT_P", "Q_A_ANG_PIT_P"},
                MainV2.comPort.MAV.param);
            STB_RLL_P.setup(0, 0, 1, 0.001f, new[] {"STB_RLL_P", "ATC_ANG_RLL_P", "Q_A_ANG_RLL_P"},
                MainV2.comPort.MAV.param);
            STB_YAW_P.setup(0, 0, 1, 0.001f, new[] {"STB_YAW_P", "ATC_ANG_YAW_P", "Q_A_ANG_YAW_P"},
                MainV2.comPort.MAV.param);
            foreach (var yaw in new[] { STB_YAW_P, RATE_YAW_P, RATE_YAW_I, RATE_YAW_D })
                FmtYawPid.AllowDirectEntry(yaw, yaw.ParamName);


            THR_ACCEL_P.setup(0, 0, 1, 0.001f, new[] { "THR_ACCEL_P", "ACCEL_Z_P", "PSC_ACCZ_P", "Q_P_ACCZ_P", "PSC_D_ACC_P", "Q_P_D_ACC_P" },
                MainV2.comPort.MAV.param);
            // Copter 4.6 PSC_ACCZ_P permits 0.200..1.500. Missing or stale
            // metadata must not prevent entering the supported lower endpoint.
            // Do not apply this range to the renamed 4.7 parameters (different units).
            if (THR_ACCEL_P.ParamName == "PSC_ACCZ_P")
            {
                var currentP = THR_ACCEL_P.Value;
                THR_ACCEL_P.Minimum = Math.Min(0.2m, currentP);
                THR_ACCEL_P.Maximum = Math.Max(1.5m, currentP);
                THR_ACCEL_P.DecimalPlaces = 3;
                THR_ACCEL_P.Increment = 0.001m;
            }
            THR_ACCEL_I.setup(0, 0, 1, 0.001f, new[] { "THR_ACCEL_I", "ACCEL_Z_I", "PSC_ACCZ_I", "Q_P_ACCZ_I", "PSC_D_ACC_I", "Q_P_D_ACC_I" },
                MainV2.comPort.MAV.param);
            THR_ACCEL_D.setup(0, 0, 1, 0.001f, new[] {"THR_ACCEL_D", "ACCEL_Z_D", "PSC_ACCZ_D", "Q_P_ACCZ_D", "PSC_D_ACC_D", "Q_P_D_ACC_D"},
                MainV2.comPort.MAV.param);

            THR_ALT_P.setup(0, 0, 1, 0.001f, new[] {"THR_ALT_P", "POS_Z_P", "PSC_POSZ_P", "Q_P_POSZ_P","PSC_D_POS_P","Q_P_D_POS_P"},
                MainV2.comPort.MAV.param);
            THR_RATE_P.setup(0, 0, 1, 0.001f, new[] {"THR_RATE_P", "VEL_Z_P", "PSC_VELZ_P", "Q_P_VELZ_P", "PSC_D_VEL_P", "Q_P_D_VEL_P"},
                MainV2.comPort.MAV.param);

            SetupWpNavMetric(WPNAV_LOIT_SPEED, new[] {"WPNAV_LOIT_SPEED", "LOIT_SPEED", "Q_LOIT_SPEED", "LOIT_SPEED_MS", "Q_LOIT_SPEED_MS"},
                MainV2.comPort.MAV.param);
            SetupWpNavMetric(WPNAV_RADIUS, new[] {"WPNAV_RADIUS", "Q_WP_RADIUS", "WP_RADIUS_M", "Q_WP_RADIUS_M"}, MainV2.comPort.MAV.param);
            SetupWpNavMetric(WPNAV_SPEED, new[] {"WPNAV_SPEED", "Q_WP_SPEED", "WP_SPD", "Q_WP_SPD"}, MainV2.comPort.MAV.param);
            SetupWpNavMetric(WPNAV_SPEED_DN, new[] {"WPNAV_SPEED_DN", "Q_WP_SPEED_DN", "WP_SPD_DN", "Q_WP_SPD_DN"}, MainV2.comPort.MAV.param);
            SetupWpNavMetric(WPNAV_SPEED_UP, new[] {"WPNAV_SPEED_UP", "Q_WP_SPEED_UP", "WP_SPD_UP", "Q_WP_SPD_UP"}, MainV2.comPort.MAV.param);

            INS_GYRO_FILTER.setup(0, 0, 1, 1f, new[] { "INS_GYRO_FILTER" }, MainV2.comPort.MAV.param);
            INS_ACCEL_FILTER.setup(0, 0, 1, 1f, new[] { "INS_ACCEL_FILTER" }, MainV2.comPort.MAV.param);

            INS_LOG_BAT_MASK.setup(new[] { "INS_LOG_BAT_MASK" }, MainV2.comPort.MAV.param);
            INS_LOG_BAT_OPT.setup(0, 0, 1, 1f, new[] { "INS_LOG_BAT_OPT" }, MainV2.comPort.MAV.param);

            INS_NOTCH_ENABLE.setup(new[] { "INS_NOTCH_ENABLE" }, MainV2.comPort.MAV.param);
            INS_NOTCH_FREQ.setup(0, 0, 1, 1f, new[] { "INS_NOTCH_FREQ" }, MainV2.comPort.MAV.param);
            INS_NOTCH_BW.setup(0, 0, 1, 1f, new[] { "INS_NOTCH_BW" }, MainV2.comPort.MAV.param);
            INS_NOTCH_ATT.setup(0, 0, 1, 1f, new[] { "INS_NOTCH_ATT" }, MainV2.comPort.MAV.param);

            INS_HNTCH_ENABLE.setup(new[] { "INS_HNTCH_ENABLE" }, MainV2.comPort.MAV.param);
            INS_HNTCH_MODE.setup(0, 0, 1, 1f, new[] { "INS_HNTCH_MODE" }, MainV2.comPort.MAV.param);
            INS_HNTCH_REF.setup(0, 0, 1, 1f, new[] { "INS_HNTCH_REF" }, MainV2.comPort.MAV.param);
            INS_HNTCH_FREQ.setup(0, 0, 1, 1f, new[] { "INS_HNTCH_FREQ" }, MainV2.comPort.MAV.param);
            INS_HNTCH_ATT.setup(0, 0, 1, 1f, new[] { "INS_HNTCH_ATT" }, MainV2.comPort.MAV.param);
            INS_HNTCH_BW.setup(0, 0, 1, 1f, new[] { "INS_HNTCH_BW" }, MainV2.comPort.MAV.param);
            INS_HNTCH_OPTS.setup(0, 0, 1, 1f, new[] { "INS_HNTCH_OPTS" }, MainV2.comPort.MAV.param);
            INS_HNTCH_HMNCS.setup(0, 0, 1, 1f, new[] { "INS_HNTCH_HMNCS" }, MainV2.comPort.MAV.param);

            mavlinkNumericUpDownatc_accel_r_max.setup(0, 0, 1, 0.001f, new[] {"ATC_ACCEL_R_MAX", "Q_A_ACCEL_R_MAX", "ATC_ACC_R_MAX", "Q_A_ACC_R_MAX"},
                MainV2.comPort.MAV.param);
            mavlinkNumericUpDownatc_accel_p_max.setup(0, 0, 1, 0.001f, new[] {"ATC_ACCEL_P_MAX", "Q_A_ACCEL_P_MAX", "ATC_ACC_P_MAX", "Q_A_ACC_P_MAX"},
                MainV2.comPort.MAV.param);
            mavlinkNumericUpDownatc_accel_y_max.setup(0, 0, 1, 0.001f, new[] {"ATC_ACCEL_Y_MAX", "Q_A_ACCEL_Y_MAX", "ATC_ACC_Y_MAX", "Q_A_ACC_Y_MAX"},
                MainV2.comPort.MAV.param);
            mavlinkNumericUpDownatc_input_tc.setup(0, 0, 1, 0.001f, new[] {"ATC_INPUT_TC", "Q_A_INPUT_TC"},
                MainV2.comPort.MAV.param);


            // unlock entries if they differ
            if (RATE_RLL_P.Value != RATE_PIT_P.Value || RATE_RLL_I.Value != RATE_PIT_I.Value
                                                     || RATE_RLL_D.Value != RATE_PIT_D.Value ||
                                                     RATE_RLL_IMAX.Value != RATE_PIT_IMAX.Value)
            {
                CHK_lockrollpitch.Checked = false;
            }

            if (MainV2.comPort.MAV.param["H_SWASH_TYPE"] != null)
            {
                CHK_lockrollpitch.Checked = false;
            }

            // add tooltips to all controls
            foreach (Control control1 in Controls)
            {
                foreach (Control control2 in control1.Controls)
                {
                    if (control2 == THR_HOVER) continue;
                    if (control2 is MavlinkNumericUpDown)
                    {
                        var ParamName = ((MavlinkNumericUpDown) control2).ParamName;
                        if (string.IsNullOrWhiteSpace(ParamName)) continue;
                        toolTip1.SetToolTip(control2,
                            $"{ParamName}:\n{ParameterMetaDataRepository.GetParameterMetaData(ParamName, ParameterMetaDataConstants.Description, MainV2.comPort.MAV.cs.firmware.ToString())}");
                    }

                    if (control2 is MavlinkComboBox)
                    {
                        var ParamName = ((MavlinkComboBox) control2).ParamName;
                        if (string.IsNullOrWhiteSpace(ParamName)) continue;
                        toolTip1.SetToolTip(control2,
                            $"{ParamName}:\n{ParameterMetaDataRepository.GetParameterMetaData(ParamName, ParameterMetaDataConstants.Description, MainV2.comPort.MAV.cs.firmware.ToString())}");
                    }
                }
            }

            }
            catch
            {
                Enabled = false;
                throw;
            }
            finally { startup = false; }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.S))
            {
                BUT_writePIDS_Click(null, null);
                return true;
            }

            return false;
        }

        private static string AddNewLinesForTooltip(string text)
        {
            if (text.Length < maximumSingleLineTooltipLength)
                return text;
            var lineLength = (int)Math.Sqrt(text.Length) * 2;
            var sb = new StringBuilder();
            var currentLinePosition = 0;
            for (var textIndex = 0; textIndex < text.Length; textIndex++)
            {
                // If we have reached the target line length and the next
                // character is whitespace then begin a new line.
                if (currentLinePosition >= lineLength &&
                    char.IsWhiteSpace(text[textIndex]))
                {
                    sb.Append(Environment.NewLine);
                    currentLinePosition = 0;
                }
                // If we have just started a new line, skip all the whitespace.
                if (currentLinePosition == 0)
                    while (textIndex < text.Length && char.IsWhiteSpace(text[textIndex]))
                        textIndex++;
                // Append the next character.
                if (textIndex < text.Length) sb.Append(text[textIndex]);
                currentLinePosition++;
            }
            return sb.ToString();
        }

        private void disableNumericUpDownControls(Control inctl)
        {
            foreach (Control ctl in inctl.Controls)
            {
                if (ctl.Controls.Count > 0)
                {
                    disableNumericUpDownControls(ctl);
                }
                if (ctl.GetType() == typeof(NumericUpDown))
                {
                    ctl.Enabled = false;
                }
            }
        }

        internal void EEPROM_View_float_TextChanged(object sender, EventArgs e)
        {
            if (startup)
                return;

            float value = 0;
            var name = ((Control)sender).Name;

            // do domainupdown state check
            try
            {
                if (sender.GetType() == typeof(MavlinkNumericUpDown))
                {
                    value = ((MAVLinkParamChanged)e).value;
                    changes[name] = value;
                }
                else if (sender.GetType() == typeof(MavlinkComboBox))
                {
                    value = ((MAVLinkParamChanged)e).value;
                    changes[name] = value;
                }
                ((Control)sender).BackColor = Color.Green;
            }
            catch (Exception)
            {
                ((Control)sender).BackColor = Color.Red;
            }

            try
            {
                // enable roll and pitch pairing for ac2
                if (CHK_lockrollpitch.Checked)
                {
                    if (name.StartsWith("RATE_") || name.StartsWith("STB_") || name.StartsWith("ACRO_"))
                    {
                        if (name.Contains("_RLL_"))
                        {
                            var newname = name.Replace("_RLL_", "_PIT_");
                            var arr = Controls.Find(newname, true);
                            changes[newname] = value;

                            if (arr.Length > 0)
                            {
                                arr[0].Text = ((Control)sender).Text;
                                arr[0].BackColor = Color.Green;
                            }
                        }
                        else if (name.Contains("_PIT_"))
                        {
                            var newname = name.Replace("_PIT_", "_RLL_");
                            var arr = Controls.Find(newname, true);
                            changes[newname] = value;

                            if (arr.Length > 0)
                            {
                                arr[0].Text = ((Control)sender).Text;
                                arr[0].BackColor = Color.Green;
                            }
                        }
                    }
                }
                // keep nav_lat and nav_lon paired
                if (name.Contains("NAV_LAT_"))
                {
                    var newname = name.Replace("NAV_LAT_", "NAV_LON_");
                    var arr = Controls.Find(newname, true);
                    changes[newname] = value;

                    if (arr.Length > 0)
                    {
                        arr[0].Text = ((Control)sender).Text;
                        arr[0].BackColor = Color.Green;
                    }
                }
                // keep loiter_lat and loiter_lon paired
                if (name.Contains("LOITER_LAT_"))
                {
                    var newname = name.Replace("LOITER_LAT_", "LOITER_LON_");
                    var arr = Controls.Find(newname, true);
                    changes[newname] = value;

                    if (arr.Length > 0)
                    {
                        arr[0].Text = ((Control)sender).Text;
                        arr[0].BackColor = Color.Green;
                    }
                }
            }
            catch
            {
            }
        }

        private async void BUT_writePIDS_Click(object sender, EventArgs e)
        {
            if (startup || writeCancellation != null || refreshCancellation != null) return;
            if (!ValidateChildren()) return;
            var temp = (Hashtable)changes.Clone();
            if (temp.Count == 0)
            {
                CustomMessageBox.Show("目前沒有待寫入的修改。修改欄位後會以綠色標示。", "寫入參數");
                return;
            }
            var link = MainV2.comPort;
            var target = link?.MAV;
            var stream = link?.BaseStream;
            if (stream == null || !stream.IsOpen || link.ReadOnly || link.logreadmode ||
                !FMT.FmtRelayControlService.CanLocalStationTransmitControl)
            {
                CustomMessageBox.Show("目前無可寫入的飛控連線或控制權。", "寫入參數");
                return;
            }
            if (link.giveComport || link.IsParameterListLoading || link.IsLogDownloadActive)
            {
                CustomMessageBox.Show("請等待目前的通訊作業完成後再寫入。", "寫入參數");
                return;
            }
            using (var lease = FmtPageParameterRefresh.TryBeginWrite())
            {
                if (lease == null)
                {
                    CustomMessageBox.Show("已有參數作業進行中，請等待完成後再寫入。", "寫入參數");
                    return;
                }
                using (var cancellation = new CancellationTokenSource())
                using (var editors = new FmtPageParameterRefresh.EditorLock(this))
                {
                    writeCancellation = cancellation;
                    var systemId = target.sysid;
                    var componentId = target.compid;
                    Func<bool> current = () => !cancellation.IsCancellationRequested && !IsDisposed &&
                        ReferenceEquals(MainV2.comPort, link) && ReferenceEquals(link.MAV, target) &&
                        ReferenceEquals(link.BaseStream, stream) && stream.IsOpen && !link.ReadOnly && !link.logreadmode &&
                        target.sysid == systemId && target.compid == componentId &&
                        FMT.FmtRelayControlService.CanLocalStationTransmitControl;
                    var failures = new List<string>();
                    int confirmed = 0;
                    try
                    {
                        foreach (string name in temp.Keys)
                        {
                            if (!current()) { failures.Add("連線、頁面或控制權已變更，後續寫入已停止。"); break; }
                            var requested = (float)temp[name];
                            var previous = target.param[name];
                            if (previous == null) { failures.Add(name + "：飛控未提供此參數。"); continue; }
                            if (requested > (float)previous * 2f && CustomMessageBox.Show(
                                name + " 的新值超過原值兩倍，是否繼續寫入？", "參數變更確認",
                                MessageBoxButtons.YesNo) != (int)DialogResult.Yes) continue;
                            try
                            {
                                await WriteStagedParameterAsync(link, target, name, requested, current, cancellation.Token);
                                confirmed++;
                            }
                            catch (OperationCanceledException) { failures.Add("操作已停止，未確認的修改已保留。"); break; }
                            catch (Exception ex)
                            {
                                failures.Add(name + "：" + ex.Message);
                                FMT.FmtCrashDiagnostics.Record("PID parameter " + name, ex);
                            }
                        }
                        if (!IsDisposed && !cancellation.IsCancellationRequested)
                            CustomMessageBox.Show("已寫入並讀回確認 " + confirmed + " 項。" +
                                (failures.Count == 0 ? "" : "\r\n未確認的修改已保留：\r\n" + string.Join("\r\n", failures)),
                                "參數寫入結果");
                    }
                    finally { writeCancellation = null; }
                }
            }
        }

        internal async Task WriteStagedParameterAsync(MAVLinkInterface link, MAVState target, string name,
            float requested, Func<bool> current, CancellationToken cancellation)
        {
            var systemId = target.sysid;
            var componentId = target.compid;
            var actual = await Task.Run(() => FmtPageParameterRefresh.WriteReadAsync(
                () => link.setParamCheckedAsync(systemId, componentId, name, requested, true, current),
                async () => (double)await link.GetParamAsync(systemId, componentId, name).ConfigureAwait(false),
                current, cancellation));
            // Compare at MAVLink REAL32 precision, including small PID changes.
            if (float.IsNaN((float)actual) || (float)actual != requested)
                throw new InvalidOperationException("要求值 " + requested.ToString("G9") +
                    "，飛控讀回 " + ((float)actual).ToString("G9") + "，未確認寫入成功。");
            if (IsDisposed || cancellation.IsCancellationRequested || !current())
                throw new OperationCanceledException();
            if (changes.ContainsKey(name) && (float)changes[name] == requested)
            {
                changes.Remove(name);
                foreach (Control editor in Controls.Find(name, true))
                    editor.BackColor = Color.FromArgb(0x43, 0x44, 0x45);
            }
        }

        /// <summary>
        ///     Handles the Click event of the BUT_rerequestparams control.
        /// </summary>
        /// <param name="sender">The source of the event.</param>
        /// <param name="e">The <see cref="System.EventArgs" /> instance containing the event data.</param>
        protected void BUT_rerequestparams_Click(object sender, EventArgs e)
        {
            BUT_refreshpart_Click(sender, e);
        }

        private async void BUT_refreshpart_Click(object sender, EventArgs e)
        {
            if (refreshCancellation != null || writeCancellation != null) return;
            using (var cancellation = new CancellationTokenSource())
            {
                refreshCancellation = cancellation;
                try
                {
                    await FmtPageParameterRefresh.RefreshAsync(this, sender as Control,
                        GetBoundRefreshParameters(this), () =>
                        {
                            refreshCancellation = null;
                            changes.Clear();
                            Activate();
                        }, changes.Count > 0, cancellation.Token);
                }
                finally { refreshCancellation = null; }
            }
        }

        internal static string[] GetBoundRefreshParameters(Control parentctl)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Control ctl in parentctl.Controls)
            {
                var name = (ctl as MavlinkNumericUpDown)?.ParamName ??
                    (ctl as MavlinkComboBox)?.ParamName;
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
                foreach (var nested in GetBoundRefreshParameters(ctl)) names.Add(nested);
            }
            return names.ToArray();
        }

        internal void BindPositionControls(MAVLink.MAVLinkParamList parameters)
        {
            HLD_LAT_P.setup(0, 0, 1, 0.001f,
                new[] { "PSC_NE_POS_P", "Q_P_NE_POS_P", "HLD_LAT_P", "POS_XY_P", "PSC_POSXY_P", "Q_P_POSXY_P" }, parameters);
            SetupPositionImax(LOITER_LAT_IMAX, parameters,
                new[] { "PSC_NE_VEL_IMAX", "Q_P_NE_VEL_IMAX" },
                new[] { "LOITER_LAT_IMAX", "VEL_XY_IMAX", "PSC_VELXY_IMAX", "Q_P_VELXY_IMAX" }, 10);
            SetupPositionImax(THR_ACCEL_IMAX, parameters,
                new[] { "PSC_D_ACC_IMAX", "Q_P_D_ACC_IMAX" },
                new[] { "THR_ACCEL_IMAX", "ACCEL_Z_IMAX", "PSC_ACCZ_IMAX", "Q_P_ACCZ_IMAX" }, 1);
            toolTip1.SetToolTip(LOITER_LAT_IMAX, LOITER_LAT_IMAX.ParamName +
                "：4.7 的 NE_VEL_IMAX 直接顯示 m/s²；舊版欄位保留原有顯示倍率。");
            toolTip1.SetToolTip(THR_ACCEL_IMAX, THR_ACCEL_IMAX.ParamName +
                "：4.7 的 D_ACC_IMAX 直接顯示 0–1 正規化推力（0.8 = 80%）；舊版欄位保留原有顯示倍率。");
        }

        private static void SetupPositionImax(MavlinkNumericUpDown editor, MAVLink.MAVLinkParamList parameters,
            string[] currentNames, string[] legacyNames, float currentMaximum)
        {
            var currentName = currentNames.FirstOrDefault(parameters.ContainsKey);
            // 4.7 already transmits SI/normalised values. Applying the legacy /10
            // display scale here also makes a typed value stage a tenfold write.
            if (currentName != null)
            {
                editor.setup(0, currentMaximum, 1, 0.01f, currentName, parameters);
                // Metadata's arrow-key increment may be 1, but the wire value is
                // still a float: typing 8.5 must not silently stage 9.
                editor.DecimalPlaces = Math.Max(2, editor.DecimalPlaces);
            }
            else
                editor.setup(0, 0, 10, 1f, legacyNames, parameters);
        }

        internal static void SetupWpNavMetric(MavlinkNumericUpDown editor, string[] aliases,
            MAVLink.MAVLinkParamList parameters)
        {
            var name = aliases.FirstOrDefault(parameters.ContainsKey) ?? aliases[0];
            // ArduPilot 4.7 renamed these fields when converting their wire units to metres.
            bool metric = name.EndsWith("_SPEED_MS", StringComparison.Ordinal) ||
                name.EndsWith("_RADIUS_M", StringComparison.Ordinal) ||
                name == "WP_SPD" || name == "Q_WP_SPD" ||
                name == "WP_SPD_UP" || name == "Q_WP_SPD_UP" ||
                name == "WP_SPD_DN" || name == "Q_WP_SPD_DN";
            float scale = metric ? 1f : 100f;
            var firmware = MainV2.comPort.MAV.cs.firmware.ToString();
            double min = 0, max = 0, increment = 0;
            bool hasRange = ParameterMetaDataRepository.GetParameterRange(name, ref min, ref max, firmware);
            ParameterMetaDataRepository.GetParameterIncrement(name, ref increment, firmware);
            editor.setup(0, 0, scale, 0.01f, aliases, parameters);
            // The shared editor scales the value/event, but not metadata limits or increments.
            if (hasRange && min < max)
            {
                var value = editor.Value;
                editor.Minimum = Math.Min(value, (decimal)(min / scale));
                editor.Maximum = Math.Max(value, (decimal)(max / scale));
            }
            editor.DecimalPlaces = 3;
            editor.Increment = increment > 0 ? (decimal)(increment / scale) : 0.01m;
        }

        private void numeric_ValueUpdated(object sender, EventArgs e)
        {
            EEPROM_View_float_TextChanged(sender, e);
        }

        private void OnEnter_NumUpDown(object sender, EventArgs e)
        {
            if (sender is MavlinkNumericUpDown editor)
                editor.Select(0, editor.Text.Length);
            // show unit change warning for Copter 4.7 renamed parameters
            if (VersionDetection.TryGetVersion(MainV2.comPort?.MAV?.VersionString, out var version)
                && version >= new Version(4, 7)
                && sender is MavlinkNumericUpDown mnud)
            {
                var warning = ParamChanges47.changedByNewParamWarning(mnud.ParamName);
                if (warning != null)
                {
                    lblUnitWarning.Text = "Change in 4.7: " + warning;
                    lblUnitWarning.Visible = true;
                    lblUnitWarning.ForeColor = Color.Red;
                    return;
                }
            }

            lblUnitWarning.Visible = false;
        }
    }
}
