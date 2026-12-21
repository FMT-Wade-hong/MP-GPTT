using MissionPlanner.Controls;
using MissionPlanner.Utilities;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Collections.Generic;
using MissionPlanner.FMT;

namespace MissionPlanner.GCSViews.ConfigurationView
{
    [PreventTheming]
    public partial class ConfigMotorTest : MyUserControl, IActivate, IDeactivate
    {
        private static readonly FmtMotorTestRunner MotorTests = new FmtMotorTestRunner();
        private static readonly ConditionalWeakTable<MAVState, Stopwatch> MotorStarts =
            new ConditionalWeakTable<MAVState, Stopwatch>();
        private FmtMotorTestRunner.Operation fmtMotorOperation;
        private MAVLinkInterface displayedLink;
        private MAVState displayedVehicle;
        private Comms.ICommsSerial displayedStream;
        private bool awaitingFrame;
        private string unsentAction;
        private const string ReadOnlyReason = "目前連線為唯讀";
        private readonly Timer fmtMotorAvailability = new Timer { Interval = 150 };
        private bool fmtMotorPageActive;

        private FmtMotorFrame frame;
        private List<FmtMotorItem> fmtMotors = new List<FmtMotorItem>();
        private FmtMotorItem tested;
        private FmtMotorOutputs plan;
        private volatile int generation;
        private volatile bool disconnected;
        private bool writing;
        private int parameterCount;
        private MAVLink.MAVLinkParamList parameters;
        private volatile bool parametersChanged;
        private int motormax => fmtMotors.Count;

        public ConfigMotorTest()
        {
            InitializeComponent();
            fmtMotorAvailability.Tick += (sender, args) => UpdateFmtMotorButtons();
            fmtMotorEnableWrites.VisibleChanged += (s,e) => ArrangeMotorPage();
        }

        public void Activate()
        {
            fmtMotorPageActive = true;
            ReloadMotorRows(MainV2.comPort);
            UpdateFmtMotorButtons();
            fmtMotorAvailability.Start();
        }

        public void Deactivate()
        {
            if (!fmtMotorPageActive) return;
            fmtMotorPageActive = false;
            generation++;
            fmtMotorOperation?.CancelPendingStarts();
            fmtMotorAvailability.Stop();
            Unsubscribe();
            tested = null;
            plan = null;
        }

        private void LinkClosed(object sender, EventArgs args) => disconnected = true;
        private void ParametersChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args) =>
            parametersChanged = true;

        private void Unsubscribe()
        {
            if (displayedLink != null) displayedLink.CommsClose -= LinkClosed;
            if (parameters != null) parameters.PropertyChanged -= ParametersChanged;
            parameters = null;
        }

        private void ReloadMotorRows(MAVLinkInterface link)
        {
            generation++;
            fmtMotorOperation?.CancelPendingStarts();
            Unsubscribe();
            disconnected = false;
            displayedLink = link;
            displayedVehicle = link?.MAV;
            displayedStream = link?.BaseStream;
            if (displayedLink != null) displayedLink.CommsClose += LinkClosed;
            unsentAction = null;
            Enabled = true;
            parameterCount = displayedVehicle?.param.Count ?? 0;
            parameters = displayedVehicle?.param;
            parametersChanged = false;
            if (parameters != null) parameters.PropertyChanged += ParametersChanged;
            frame = new FmtMotorFrame(displayedVehicle);
            fmtMotors = frame.Motors;
            awaitingFrame = fmtMotors.Count == 0;
            frameTitle.Text = frame.Title;
            fmtMotorRows.SuspendLayout();
            try
            {
                while (fmtMotorRows.Controls.Count > 0)
                    fmtMotorRows.Controls[0].Dispose();
                foreach (var item in fmtMotors) AddFmtMotorRow(item);
            }
            finally { fmtMotorRows.ResumeLayout(true); }
            fmtMotorDiagram.SetMotors(fmtMotors, frame.Class, frame.Type);
            LoadSpin(armValue, true);
            LoadSpin(minValue, false);
            FinishIdentification("");
            ArrangeMotorPage();
        }

        private string SpinName(bool arm)
        {
            var suffix = arm ? "SPIN_ARM" : "SPIN_MIN";
            var quad = "Q_M_" + suffix;
            var copter = "MOT_" + suffix;
            return frame.QuadPlane && (displayedVehicle.param[quad] != null || displayedVehicle.param[copter] == null)
                ? quad : copter;
        }

        private void LoadSpin(TextBox input, bool arm)
        {
            var name = SpinName(arm);
            var value = displayedVehicle?.param[name];
            input.Text = value == null ? "" : ((float)value.Value).ToString("0.000######", CultureInfo.InvariantCulture);
            tips.SetToolTip(input, value == null ? "飛控尚未提供 " + name : name);
            input.Modified = false;
        }

        private void Feedback(string message, bool alert = false)
        {
            // Keep the exact two changes visible if a blocked write can be retried.
            if (alert && !writing && plan != null && message != plan.Summary)
            {
                fmtMotorHint.Text = message;
                message = plan.Summary;
            }
            feedback.Text = message;
            feedback.ForeColor = alert ? Accent : Muted;
            tips.SetToolTip(feedback, message);
        }

        private void FinishIdentification(string message, bool alert = false)
        {
            tested = null;
            plan = null;
            fmtMotorDiagram.SelectedOrder = 0;
            fmtMotorHint.ForeColor = Muted;
            fmtMotorHint.Text = awaitingFrame ? "尚未取得馬達配置。" :
                fmtMotors[0].HasPosition ? "字母是測試順序，數字是馬達編號。點圖可對照清單。" :
                "尚無此機架的位置資料，請依清單順序測試。";
            Feedback(message, alert);
            RefreshSelection();
        }

        private void RefreshSelection()
        {
            fmtMotorRepeat.Visible = fmtMotorCancel.Visible = tested != null;
            fmtMotorApply.Visible = plan != null;
            tableHeader.Invalidate();
            foreach (Control row in fmtMotorRows.Controls)
            {
                var item = (FmtMotorItem)row.Tag;
                bool selected = item.Order == fmtMotorDiagram.SelectedOrder;
                row.BackColor = selected ? Highlight : PageColor;
                row.Cursor = Cursors.Hand;
                var button = row.Controls[0];
                button.Text = tested == null ? "測試" : "這一顆";
                button.BackColor = selected ? Color.FromArgb(128, 85, 40) : NormalButton;
                row.Invalidate();
            }
            ArrangeMotorPage();
        }

        private void SelectMotor(int order)
        {
            if (!fmtMotorPageActive || writing || MotorTests.IsBusy || order < 1 || order > motormax) return;
            var observed = fmtMotors[order - 1];
            if (tested == null)
            {
                fmtMotorDiagram.SelectedOrder = order;
                Feedback($"{(char)('A' + order - 1)}    {observed.Position}    {observed.OutputText}");
                RefreshSelection();
                return;
            }
            if (!IsDisplayedTarget(MainV2.comPort) || disconnected || displayedStream?.IsOpen != true)
            {
                UpdateFmtMotorButtons();
                return;
            }
            if (observed.IsYawServo)
            {
                plan = null;
                Feedback("尚未變更輸出。");
                RefreshSelection();
                fmtMotorHint.Text = "這是偏航舵機，請選擇實際轉動的馬達。";
                return;
            }
            if (tested.Order == observed.Order)
            {
                FinishIdentification("馬達位置相符，未變更輸出。");
            }
            else
            {
                plan = null;
                try
                {
                    plan = FmtMotorOutputs.Plan(displayedVehicle, tested, observed);
                    fmtMotorDiagram.SelectedOrder = order;
                    fmtMotorHint.Text = $"已選{observed.Position}馬達 {observed.Number}。核對輸出後按「套用交換」。";
                    Feedback(plan.Summary, true);
                    RefreshSelection();
                }
                catch (InvalidOperationException ex) { FinishIdentification(ex.Message, true); }
            }
            UpdateFmtMotorButtons();
        }

        private void CancelIdentification()
        {
            if (writing || MotorTests.IsBusy) return;
            FinishIdentification("已取消辨識，未變更輸出。");
            UpdateFmtMotorButtons();
        }

        private Task RepeatTestAsync() => tested == null ? Task.CompletedTask : RunMotorTestAsync("single", tested.Order);

        private async Task ApplyOutputsAsync()
        {
            var proposal = plan;
            if (proposal == null) return;
            await RunWriteAsync(proposal.ApplyAsync, "兩筆輸出均已收到相符回覆，請重新測試馬達位置。", null);
        }

        private async Task WriteSpinAsync(bool arm)
        {
            var input = arm ? armValue : minValue;
            if ((!float.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                 !float.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) ||
                 float.IsNaN(value) || float.IsInfinity(value))
            {
                Feedback("請輸入有效的旋轉數值。", true);
                input.Focus();
                return;
            }
            var name = SpinName(arm);
            var target = displayedVehicle;
            await RunWriteAsync((link, current) => FmtMotorOutputs.WriteAsync(link, target, name, value, current),
                $"{name}  已確認飛控回覆 {value:R}。", arm);
        }

        private async Task RunWriteAsync(Func<MAVLinkInterface, Func<bool>, Task> send, string result, bool? spinArm)
        {
            if (!fmtMotorPageActive || writing || MotorTests.IsBusy) return;
            var link = MainV2.comPort;
            var reason = IsDisplayedTarget(link) && !disconnected && frame.Matches(displayedVehicle)
                ? MotorLinkProblem(link) : "連線或機體已切換";
            if (reason != null)
            {
                UpdateFmtMotorButtons();
                Feedback(reason + "，未送出參數。", true);
                return;
            }
            var session = generation;
            var target = displayedVehicle;
            var originalFrame = frame;
            var operation = MotorTests.TryBegin();
            if (operation == null) return;
            var transport = new MotorSession(this, operation);
            bool CurrentPage() => generation == session && !disconnected && IsDisplayedTarget(MainV2.comPort);
            // Leaving the page after the first PARAM_SET must not strand a half-swap.
            // The writer independently checks the original vehicle, link, wire and authority.
            bool CurrentFrame() => transport.SameTarget() && originalFrame.Matches(target);
            string error = null;
            writing = true;
            unsentAction = null;
            UpdateFmtMotorButtons();
            Feedback("正在寫入並核對飛控回覆…");
            try
            {
                await send(link, CurrentFrame);
                if (!CurrentPage()) return;
                if (spinArm.HasValue) LoadSpin(spinArm.Value ? armValue : minValue, spinArm.Value);
                FinishIdentification(result);
            }
            catch (Exception ex)
            {
                if (CurrentPage()) FinishIdentification(ex.Message, true);
                if (!spinArm.HasValue) error = ex.Message;
            }
            finally
            {
                string stopFailure = null;
                try
                {
                    if (operation.StopRequested)
                    {
                        await transport.SendAsync(Array.Empty<FmtMotorTestRunner.Command>());
                        if (CurrentPage()) Feedback("飛控已接受全部停止命令。");
                    }
                }
                catch (Exception ex) { stopFailure = ex.Message; }
                finally
                {
                    transport.Dispose();
                    writing = false;
                    if (CurrentPage()) RefreshOutputs();
                    UpdateFmtMotorButtons();
                }
                if (stopFailure != null) CustomMessageBox.Show(stopFailure, "無法確認全部停止");
                if (error != null) CustomMessageBox.Show(error, "馬達輸出交換未完成");
            }
        }

        private void RefreshOutputs()
        {
            foreach (var item in fmtMotors)
                if (item.HasPosition) item.Outputs = FmtMotorOutputs.FindOutputs(displayedVehicle, item.Number);
            fmtMotorRows.Invalidate(true);
        }

        private void UpdateFmtMotorButtons()
        {
            if (IsDisposed || Disposing || !fmtMotorPageActive) return;
            var link = MainV2.comPort;
            if (!IsDisplayedTarget(link) || disconnected || !ReferenceEquals(parameters, displayedVehicle?.param) ||
                !frame.Matches(displayedVehicle))
                ReloadMotorRows(link);
            var busy = MotorTests.IsBusy || writing;
            if (tested != null && (displayedStream?.IsOpen != true || link.logreadmode) && !busy)
                FinishIdentification("連線已變更，已取消辨識。", true);
            if (!busy && tested == null && displayedVehicle != null && !link.IsParameterListLoading &&
                (parametersChanged || parameterCount != displayedVehicle.param.Count))
            {
                parametersChanged = false;
                parameterCount = displayedVehicle.param.Count;
                RefreshOutputs();
                if (!armValue.Modified) LoadSpin(armValue, true);
                if (!minValue.Modified) LoadSpin(minValue, false);
            }
            foreach (Control row in fmtMotorRows.Controls)
                row.Controls[0].Enabled = !busy;
            fmtTestAllButton.Enabled = fmtTestSequenceButton.Enabled = !busy && tested == null;
            NUM_thr_percent.Enabled = NUM_duration.Enabled = !busy;
            armValue.Enabled = minValue.Enabled = !busy;
            but_mot_spin_arm.Enabled = but_mot_spin_min.Enabled = !busy && tested == null;
            fmtMotorRepeat.Enabled = fmtMotorCancel.Enabled = fmtMotorApply.Enabled = !busy;
            fmtStopAllButton.Enabled = !MotorTests.StopRequested;
            fmtStopAllButton.Text = MotorTests.StopRequested ? "正在停止…" : "停止全部馬達";
            var reason = MotorLinkProblem(link, busy);
            var status = reason ?? (writing ? "正在核對參數" : busy ? "正在處理馬達命令" : awaitingFrame ? "等待飛控提供構型參數" : "已連線");
            var address = "";
            try
            {
                var stream = link?.BaseStream;
                if (stream?.IsOpen == true) address = $"{stream.PortName}  SYS {link.sysidcurrent}  |  ";
            }
            catch (ObjectDisposedException) { } // A transport can close between IsOpen and PortName.
            catch (System.Net.Sockets.SocketException) { }
            fmtMotorLinkStatus.Text = address + status + (unsentAction == null ? "" : "  |  " + unsentAction);
            fmtMotorLinkStatus.ForeColor = reason == null && unsentAction == null ? Color.LightGreen : Color.Orange;
            fmtMotorEnableWrites.Visible = !busy && reason == ReadOnlyReason;
        }

        private bool IsDisplayedTarget(MAVLinkInterface link) =>
            ReferenceEquals(displayedLink, link) && ReferenceEquals(displayedVehicle, link?.MAV) &&
            ReferenceEquals(displayedStream, link?.BaseStream);

        private static string MotorLinkProblem(MAVLinkInterface link, bool processingMotorCommand = false)
        {
            if (link?.logreadmode == true) return "正在回放飛行紀錄，請先結束回放";
            if (link?.BaseStream?.IsOpen != true) return "尚未連線飛控";
            if (!FmtRelayControlService.CanLocalStationTransmitControl)
            {
                var owner = FmtRelayControlService.ActiveStation;
                return owner > 0 ? $"控制權在 {owner} 號站，請檢查「接力控制」" : "本站尚未取得控制權，請檢查「接力控制」";
            }
            if (link.ReadOnly) return ReadOnlyReason;
            if (link.IsParameterListLoading) return "正在讀取飛控參數";
            if (link.IsLogDownloadActive) return "正在下載飛控 LOG";
            if (!processingMotorCommand && link.giveComport) return "其他通訊作業進行中";
            return null;
        }

        private void EnableFmtMotorWrites(object sender, EventArgs args)
        {
            var link = MainV2.comPort;
            // Only the operator's explicit click changes the same connection's local flag.
            // Never replay a blocked test or change relay authority.
            if (fmtMotorPageActive && !writing && !MotorTests.IsBusy && IsDisplayedTarget(link) &&
                MotorLinkProblem(link) == ReadOnlyReason)
                link.ReadOnly = false;
            UpdateFmtMotorButtons();
        }

        private async void but_TestAll(object sender, EventArgs e) => await RunMotorTestAsync("all");

        private async void but_TestAllSeq(object sender, EventArgs e) => await RunMotorTestAsync("sequence");

        private bool ConfirmBulkMotorTest(string action)
        {
            return CustomMessageBox.Show(action + "\n\n請確認已移除所有槳葉，是否繼續？",
                       "FMT 馬達安全確認", MessageBoxButtons.YesNo) == (int)DialogResult.Yes;
        }

        private async void but_StopAll(object sender, EventArgs e)
        {
            if (tested != null && !writing) FinishIdentification("");
            if (MotorTests.RequestStop())
            {
                if (writing) Feedback("停止要求已收到，正在等候通訊埠釋放。", true);
                UpdateFmtMotorButtons();
                return;
            }
            await RunMotorTestAsync("stop");
        }

        private async void but_Click(object sender, EventArgs e)
        {
            if (sender is MyButton button && button.Tag is int motor)
            {
                if (tested != null) SelectMotor(motor);
                else await RunMotorTestAsync("single", motor);
            }
        }

        // A test can set the armed bit on the next heartbeat. A blocking mission
        // download here can monopolize the port even after the motor ACK arrives.
        internal static bool TryRequestMotorTestHome(MAVLinkInterface link, MAVState vehicle)
        {
            lock (MotorStarts)
            {
                if (!MotorStarts.TryGetValue(vehicle, out var start) || start.ElapsedMilliseconds > 5000)
                    return false;
                MotorStarts.Remove(vehicle);
            }
            // The normal packet reader applies HOME_POSITION to the sending MAV.
            // Do not take the read loop or clear another command's giveComport flag.
            if (ReferenceEquals(link, MainV2.comPort) && ReferenceEquals(vehicle, link.MAV) &&
                MotorLinkProblem(link) == null)
                link.sendPacket(new MAVLink.mavlink_command_long_t
                {
                    target_system = vehicle.sysid, target_component = vehicle.compid,
                    command = (ushort)MAVLink.MAV_CMD.GET_HOME_POSITION
                }, vehicle.sysid, vehicle.compid);
            return true;
        }

        private async Task RunMotorTestAsync(string mode, int motor = 1)
        {
            if (!fmtMotorPageActive || IsDisposed || Disposing || writing || MotorTests.IsBusy) return;
            var link = MainV2.comPort;
            var problem = IsDisplayedTarget(link) && !disconnected && frame.Matches(displayedVehicle)
                ? MotorLinkProblem(link) : "連線或機體已切換";
            if (problem != null)
            {
                // A blocked click must never become a delayed start when the port is released.
                if (!IsDisplayedTarget(link)) ReloadMotorRows(link);
                unsentAction = mode == "stop" ? "停止命令未送出" : "測試未送出，請重新點選";
                Feedback(problem + "，" + unsentAction + "。", true);
                log4net.LogManager.GetLogger(typeof(ConfigMotorTest)).Warn($"Motor test {mode}: {problem}");
                UpdateFmtMotorButtons();
                return;
            }
            if (motormax == 0 || motor < 1 || motor > motormax)
            {
                Feedback("無法確認馬達數量，命令未送出。", true);
                return;
            }
            var session = generation;
            var operation = MotorTests.TryBegin();
            if (operation == null) return;
            fmtMotorOperation = operation;
            unsentAction = null;
            var transport = new MotorSession(this, operation);
            try
            {
                var motorCount = motormax;
                var speed = (int)NUM_thr_percent.Value;
                var duration = (int)NUM_duration.Value;
                UpdateFmtMotorButtons();
                if (!transport.SameTarget()) throw new InvalidOperationException("連線或機體已切換，未送出馬達命令。");
                // Motor testing itself sets ArduCopter's armed heartbeat flag.
                // Leave arming eligibility to the existing firmware command checks.

                if (mode == "all" && !ConfirmBulkMotorTest("將逐一送出全部測試命令。實際轉動順序及時間由飛控決定。")) return;
                if (mode == "sequence" && !ConfirmBulkMotorTest("馬達將依 A、B、C…順序轉動。")) return;

                if (session != generation || !transport.SameTarget() || operation.Cancelled) return;
                RefreshOutputs();
                var item = fmtMotors[motor - 1];
                FinishIdentification(mode == "stop" ? "正在送出停止命令…" : "正在等待飛控回覆…");
                if (mode == "single")
                {
                    fmtMotorDiagram.SelectedOrder = motor;
                    RefreshSelection();
                }
                var commands = new List<FmtMotorTestRunner.Command>();
                if (mode == "stop") operation.RequestStop();
                else if (mode == "all")
                    for (var i = 1; i <= motorCount; i++) commands.Add(new FmtMotorTestRunner.Command(i, speed, duration));
                else commands.Add(new FmtMotorTestRunner.Command(motor, speed, duration, mode == "sequence" ? motorCount : 0));

                await transport.SendAsync(commands);

                if (session != generation || operation.Cancelled || !transport.SameTarget()) return;
                if (operation.StopRequested)
                    FinishIdentification("飛控已接受全部停止命令。");
                else if (mode == "single" && item.IsYawServo)
                    FinishIdentification("飛控已接受偏航舵機測試，請目視確認舵機動作。");
                else if (mode == "single" && speed != 0 && item.HasPosition && item.Outputs.Length == 1)
                {
                    tested = item;
                    fmtMotorHint.ForeColor = Accent;
                    fmtMotorHint.Text = $"飛控已接受 {item.OutputText} 測試。請點選實際轉動的馬達。";
                    Feedback("請在圖上點選馬達，或在左側按「這一顆」。");
                    RefreshSelection();
                }
                else
                    FinishIdentification(mode == "single" && speed != 0
                        ? "飛控已接受測試。位置或輸出未能唯一對應，請手動核對。" : "飛控已接受命令。");
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing && fmtMotorPageActive && generation == session)
                {
                    FinishIdentification("無法確認馬達命令，請核對連線及馬達狀態。", true);
                    CustomMessageBox.Show(ex is TimeoutException
                        ? "飛控回覆逾時，請確認馬達狀態與連線；本次不再送出後續測試。"
                        : ex.Message, "馬達測試");
                }
            }
            finally
            {
                transport.Dispose();
                fmtMotorOperation = null;
                UpdateFmtMotorButtons();
            }
        }

        // A pending stop belongs to the original link and vehicle. Switching tabs
        // must not discard it or bind it to whatever page happens to be open.
        private sealed class MotorSession : IDisposable
        {
            private readonly MAVLinkInterface link;
            private readonly MAVState target;
            private readonly Comms.ICommsSerial stream;
            private readonly byte sysid, compid;
            private readonly int motorCount;
            private readonly EventHandler disconnected;
            private readonly FmtMotorTestRunner.Operation operation;
            private int connectionLost;

            internal MotorSession(ConfigMotorTest page, FmtMotorTestRunner.Operation owner)
            {
                link = page.displayedLink;
                target = page.displayedVehicle;
                stream = page.displayedStream;
                sysid = target.sysid;
                compid = target.compid;
                motorCount = page.motormax;
                operation = owner;
                disconnected = (s, e) =>
                {
                    System.Threading.Interlocked.Exchange(ref connectionLost, 1);
                    operation.CancelPendingStarts();
                };
                link.CommsClose += disconnected;
            }

            internal bool SameTarget() => ReferenceEquals(link, MainV2.comPort) &&
                System.Threading.Volatile.Read(ref connectionLost) == 0 &&
                ReferenceEquals(target, link.MAV) && ReferenceEquals(stream, link.BaseStream) &&
                stream?.IsOpen == true && link.sysidcurrent == sysid && link.compidcurrent == compid &&
                !link.ReadOnly && !link.logreadmode && FmtRelayControlService.CanLocalStationTransmitControl;

            internal async Task SendAsync(IEnumerable<FmtMotorTestRunner.Command> commands)
            {
                if (motorCount <= 0) throw new InvalidOperationException("無法確認馬達數量，命令未送出。");
                if (!SameTarget()) throw new InvalidOperationException("連線或機體已切換，未送出馬達命令。");
                using (var lease = FmtPageParameterRefresh.TryBeginWrite())
                {
                    if (lease == null) throw new InvalidOperationException("參數通訊中，馬達命令未送出。");
                    await FmtMotorTestRunner.ExecuteAsync(operation, commands, motorCount, command => Task.Run(async () =>
                    {
                        var reason = MotorLinkProblem(link);
                        if (reason != null || !SameTarget())
                            throw new InvalidOperationException((reason ?? "連線或機體已切換") + "，未送出馬達命令。");
                        if (command.Speed != 0 && (operation.Cancelled || operation.StopRequested))
                            return true; // Cancel a start that has not reached the transport yet.
                        try
                        {
                            if (command.Speed != 0)
                            {
                                lock (MotorStarts) MotorStarts.GetOrCreateValue(target).Restart();
                            }
                            return await link.doCommandAsync(sysid, compid, MAVLink.MAV_CMD.DO_MOTOR_TEST,
                                command.Motor, (float)MAVLink.MOTOR_TEST_THROTTLE_TYPE.MOTOR_TEST_THROTTLE_PERCENT,
                                command.Speed, command.Duration, command.Count, 0, 0, true, () =>
                                {
                                    // Interrupt ACK waiting before another start retry.
                                    // The transport unwinds before the queued stop runs.
                                    if (!SameTarget() || (command.Speed != 0 &&
                                        (operation.StopRequested || operation.Cancelled)))
                                        throw new OperationCanceledException("已取消尚未完成的馬達測試命令。");
                                }, stream).ConfigureAwait(false);
                        }
                        finally { link.giveComport = false; }
                    }), SameTarget);
                }
            }

            public void Dispose()
            {
                link.CommsClose -= disconnected;
                operation.Dispose();
            }
        }

        private void linkLabel1_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            try
            {
                Process.Start("https://ardupilot.org/copter/docs/connect-escs-and-motors.html#motor-order-diagrams");
            }
            catch
            {
                CustomMessageBox.Show("無法開啟預設瀏覽器。", Strings.ERROR);
            }
        }

    }
}
