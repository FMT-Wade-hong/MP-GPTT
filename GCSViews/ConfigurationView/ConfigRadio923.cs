using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MissionPlanner.Controls;
using MissionPlanner.Utilities;

namespace MissionPlanner.GCSViews.ConfigurationView
{
    [PreventTheming]
    public sealed class ConfigRadio923 : UserControl, IActivate, IDeactivate
    {
        private static readonly Color Background = Color.FromArgb(22, 35, 43);
        private static readonly Color Card = Color.FromArgb(30, 47, 57);
        private static readonly Color Input = Color.FromArgb(41, 64, 76);
        private static readonly Color Ink = Color.FromArgb(240, 248, 252);
        private static readonly Color Muted = Color.FromArgb(173, 198, 211);
        private static readonly Color Accent = Color.FromArgb(97, 211, 248);
        private static readonly Color Changed = Color.FromArgb(255, 199, 102);

        // Indexed by RD923 wire position. Order in the editor groups related parameters.
        private static readonly int[] Order = { 6, 4, 5, 7, 1, 0, 2, 8, 3 };
        private static readonly string[] Titles = {
            "中心頻率 (kHz)", "飛控 UART (bps)", "空中速率 (bps)", "PA 等級", "網路 ID",
            "本機節點 ID", "模組角色", "機載端數量", "PA 控制"
        };
        private static readonly string[] Hints = {
            "923000 kHz（923 MHz）", "J1 序列埠，需與飛控一致", "100000 bps（100 kbps）",
            "1–127 級", "1–65535，同一組使用相同 ID", "地面端 0，機載端 1–4",
            "1 地面端，0 機載端", "地面端 1–4，機載端填 1", "1 自動調節，0 手動固定"
        };
        private static readonly string[][] Options = {
            new[] { "923000" }, new[] { "9600", "19200", "38400", "57600", "115200" },
            new[] { "100000" }, new[] { "1", "12", "32", "64", "100", "127" }, null,
            new[] { "0", "1", "2", "3", "4" }, new[] { "1 地面端", "0 機載端" },
            new[] { "1", "2", "3", "4" }, new[] { "1 自動", "0 手動" }
        };
        private readonly ComboBox ports = new ComboBox { Name = "radio923Port", Width = 108,
            DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Input, ForeColor = Ink };
        private readonly Label selectedPort = Caption("", Accent);
        private readonly Button refresh, read, write, release, cancel, quality, restore;
        private readonly Label status = Caption("", Accent);
        private readonly Label changes = Caption("", Changed);
        private readonly Label snapshot = Caption("", Muted);
        private readonly Label[] current = new Label[9];
        private readonly Label[] hints = new Label[9];
        private readonly Control[] editors = new Control[9];
        private readonly Func<string, FmtRadio923Session> openSession;
        private Radio923Settings baseline;
        private FmtRadio923Session session;
        private string ownedPort;
        private CancellationTokenSource operation;
        private Func<Task<string>> closePending;
        private bool loading;
        private bool lastWarning;

        public ConfigRadio923() : this(port => new FmtRadio923Session(port)) { }

        internal ConfigRadio923(Func<string, FmtRadio923Session> open)
        {
            openSession = open;
            Name = "ConfigRadio923";
            Dock = DockStyle.Fill;
            AutoScroll = true;
            BackColor = Background;
            ForeColor = Ink;
            Font = new Font("Microsoft JhengHei UI", 10f);
            Padding = new Padding(14, 10, 14, 12);

            var content = new TableLayoutPanel {
                ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, Margin = Padding.Empty, MinimumSize = new Size(650, 0),
                MaximumSize = new Size(1020, 0)
            };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var header = Strip();
            var title = Caption("FMT Radio923", Ink);
            title.Font = new Font(Font.FontFamily, 15f, FontStyle.Bold);
            title.Margin = new Padding(0, 0, 15, 2);
            header.Controls.Add(title);
            header.Controls.Add(Caption("USB-C    115200 bps   /   8N1", Accent));
            content.Controls.Add(header);
            content.Controls.Add(Caption("只調整所選 COM 的模組。進入設定會暫停 USB 透傳，寫入後模組會重啟。", Muted));

            var bar = Strip();
            bar.Margin = new Padding(0, 6, 0, 1);
            ports.Margin = new Padding(0, 6, 6, 3);
            bar.Controls.Add(ports);
            selectedPort.AutoSize = false;
            selectedPort.TextAlign = ContentAlignment.MiddleCenter;
            selectedPort.BackColor = Card;
            selectedPort.Margin = ports.Margin;
            bar.Controls.Add(selectedPort);
            refresh = ActionButton("refresh", "重新整理");
            read = ActionButton("read", "讀取設定", true);
            write = ActionButton("write", "寫入並驗證", true);
            release = ActionButton("release", "退出並釋放");
            cancel = ActionButton("cancel", "取消作業");
            bar.Controls.AddRange(new Control[] { refresh, read, write, release, cancel });
            content.Controls.Add(bar);
            status.Name = "radio923Status";
            status.Dock = DockStyle.Fill;
            status.Margin = new Padding(1, 5, 0, 9);
            content.Controls.Add(status);
            content.Controls.Add(BuildEditor());

            var commands = Strip();
            commands.Margin = new Padding(0, 6, 0, 3);
            restore = ActionButton("restore", "還原編輯");
            quality = ActionButton("quality", "讀取通訊品質");
            changes.Name = "radio923Changes";
            commands.Controls.AddRange(new Control[] { restore, quality, changes });
            content.Controls.Add(commands);
            snapshot.Name = "radio923Snapshot";
            snapshot.Dock = DockStyle.Fill;
            snapshot.BackColor = Card;
            snapshot.Padding = new Padding(10, 8, 10, 8);
            snapshot.Margin = new Padding(0, 3, 0, 0);
            content.Controls.Add(snapshot);
            Controls.Add(content);

            refresh.Click += (s, e) => RefreshPorts();
            read.Click += async (s, e) => await RunAsync(Job.Read);
            write.Click += async (s, e) => await RunAsync(Job.Write);
            quality.Click += async (s, e) => await RunAsync(Job.Quality);
            release.Click += async (s, e) => await RunAsync(Job.Exit);
            cancel.Click += (s, e) => operation?.Cancel();
            restore.Click += (s, e) => ShowSettings(baseline);
            ShowSettings(null);
            Report("請選擇模組的 COM 埠，再按「讀取設定」。");
            UpdateButtons();
        }

        private static FlowLayoutPanel Strip() => new FlowLayoutPanel {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
            WrapContents = true, Margin = Padding.Empty
        };

        private static Label Caption(string text, Color color) => new Label {
            Text = text, ForeColor = color, AutoSize = true, UseMnemonic = false,
            Margin = new Padding(3, 7, 5, 5), Anchor = AnchorStyles.Left
        };

        private sealed class RadioButtonAction : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Enabled) { base.OnPaint(e); return; }
                e.Graphics.Clear(Card);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.FromArgb(137, 164, 179),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private static Button ActionButton(string name, string text, bool primary = false)
        {
            var button = new RadioButtonAction {
                Name = "radio923" + name, Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ForeColor = Ink, BackColor = primary ? Color.FromArgb(0, 113, 153) : Input,
                FlatStyle = FlatStyle.Flat, Padding = new Padding(9, 2, 9, 2), Margin = new Padding(0, 2, 7, 2)
            };
            button.FlatAppearance.BorderSize = 0;
            return button;
        }

        private Control BuildEditor()
        {
            var table = new TableLayoutPanel {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                ColumnCount = 4, Padding = new Padding(9, 3, 7, 7), BackColor = Card, Margin = Padding.Empty
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
            string[] columns = { "參數", "模組讀回", "新值（可輸入）", "v1.5 參考" };
            for (int col = 0; col < columns.Length; col++)
                table.Controls.Add(Caption(columns[col], Accent), col, 0);
            int row = 0;
            foreach (int index in Order)
            {
                row++;
                var label = Caption(Titles[index], Ink);
                label.Margin = new Padding(3, 6, 18, 6);
                table.Controls.Add(label, 0, row);
                current[index] = Caption("—", Muted);
                current[index].MinimumSize = new Size(100, 0);
                table.Controls.Add(current[index], 1, row);
                Control editor;
                if (Options[index] == null)
                    editor = new TextBox { BorderStyle = BorderStyle.FixedSingle };
                else
                {
                    var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat };
                    combo.Items.AddRange(Options[index]);
                    editor = combo;
                }
                editor.Name = "radio923Value" + index;
                editor.AccessibleName = Titles[index];
                editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                editor.Margin = new Padding(3, 3, 13, 3);
                editor.ForeColor = Ink;
                editor.BackColor = Input;
                editor.TextChanged += (s, e) => UpdateChanges();
                editors[index] = editor;
                table.Controls.Add(editor, 2, row);
                hints[index] = Caption(Hints[index], Muted);
                table.Controls.Add(hints[index], 3, row);
            }
            return table;
        }

        private static string FormatValue(int i, uint value)
        {
            var text = value.ToString(CultureInfo.InvariantCulture);
            if (i == 6 || i == 8)
                return Options[i].FirstOrDefault(o => o.StartsWith(text + " ", StringComparison.Ordinal)) ?? text;
            return text;
        }

        private bool TryValue(int i, out uint value)
        {
            var text = editors[i].Text.Trim();
            if ((i == 6 || i == 8) && Options[i].Contains(text)) text = text.Substring(0, 1);
            return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        private void ShowSettings(Radio923Settings settings)
        {
            loading = true;
            baseline = settings;
            foreach (int i in Order)
            {
                bool available = settings != null && (i != 8 || settings.V2);
                string text = available ? FormatValue(i, settings[i]) : "";
                current[i].Text = available ? text : "—";
                editors[i].Text = text;
            }
            hints[8].Text = settings?.V2 == false ? "V1 協定未提供 PA 模式" : Hints[8];
            loading = false;
            UpdateChanges();
        }

        private void UpdateChanges()
        {
            if (loading) return;
            int count = 0;
            foreach (int i in Order)
            {
                bool changed = baseline != null && (i != 8 || baseline.V2) &&
                    (!TryValue(i, out uint value) || value != baseline[i]);
                editors[i].BackColor = changed ? Color.FromArgb(112, 76, 24) : Input;
                if (changed) count++;
            }
            bool automatic = baseline?.V2 == true && TryValue(8, out uint mode) && mode == 1;
            string estimate = TryValue(3, out uint pa) && pa <= int.MaxValue ? Radio923Power.Estimate((int)pa) : "—";
            hints[3].Text = (automatic ? "上限 " : "") + Hints[3] + (estimate == "—" ? "" : "   " + estimate);
            changes.Text = count > 0 ? count + " 項尚未寫入" : "";
            restore.Enabled = count > 0 && operation == null;
            write.Enabled = count > 0 && operation == null && session != null;
        }

        private Radio923Settings Proposal()
        {
            var data = new uint[9];
            foreach (int i in Order)
            {
                if (i == 8 && !baseline.V2) continue;
                if (TryValue(i, out data[i])) continue;
                editors[i].Focus();
                Report(Titles[i] + " 請輸入非負整數，或從選單選取。", true);
                return null;
            }
            return new Radio923Settings(data, baseline.V2);
        }

        public void Activate()
        {
            if (ownedPort == null && operation == null) RefreshPorts(lastWarning);
        }

        public void Deactivate()
        {
            if (operation != null) operation.Cancel();
            else if (session != null) _ = RunAsync(Job.Exit);
        }

        private void RefreshPorts(bool preserveWarning = false)
        {
            string selected = ports.Text;
            ports.Items.Clear();
            ports.Items.AddRange(Comms.SerialPort.GetPortNames()
                .Where(Comms.SerialPort.IsWindowsComPort).Cast<object>().ToArray());
            if (ports.Items.Contains(selected)) ports.SelectedItem = selected;
            if (preserveWarning) return;
            Report(ports.Items.Count == 0 ? "找不到 COM 埠。請接上模組 USB-C，再按「重新整理」。"
                : "選擇要調整的模組，再按「讀取設定」。");
        }

        private void Report(string message, bool warning = false)
        {
            lastWarning = warning;
            status.Text = message;
            status.ForeColor = warning ? Changed : Accent;
        }

        private void UpdateButtons()
        {
            bool idle = operation == null;
            bool connected = session != null && baseline != null;
            refresh.Enabled = ports.Enabled = idle && !connected;
            selectedPort.Text = ports.Text;
            selectedPort.Size = ports.Size;
            selectedPort.Visible = !ports.Enabled;
            ports.Visible = ports.Enabled;
            read.Enabled = idle;
            read.Text = connected ? "重新讀取" : "讀取設定";
            release.Enabled = quality.Enabled = idle && connected;
            cancel.Enabled = !idle;
            foreach (int i in Order)
            {
                editors[i].Enabled = idle && connected && (i != 8 || baseline.V2);
                if (editors[i] is ComboBox combo && !combo.Focused) combo.Select(0, 0);
            }
            UpdateChanges();
        }

        private enum Job { Read, Write, Quality, Exit }

        private async Task RunAsync(Job job)
        {
            if (operation != null || (job != Job.Read && session == null)) return;
            if (ports.SelectedItem == null)
            {
                Report("請先選擇模組的 COM 埠。", true);
                return;
            }

            var proposal = job == Job.Write ? Proposal() : null;
            if (job == Job.Write && (proposal == null || proposal.Equals(baseline))) return;
            var port = ports.Text;
            var device = session;
            var old = baseline;
            operation = new CancellationTokenSource();
            var token = operation.Token;
            Task io = Task.CompletedTask;
            Task<string> closing = null;
            // The UI and Dispose share one close. It runs after the last byte operation
            // even if the WinForms message loop stops before this method resumes.
            closePending = () => closing ?? (closing = io.ContinueWith(_ => CloseDevice(device), TaskScheduler.Default));
            UpdateButtons();
            snapshot.Text = "";
            string message = null;
            bool warning = false;
            bool close = job == Job.Exit;
            try
            {
                if (job == Job.Read && device == null)
                {
                    // Do not release other telemetry links or probe other serial ports.
                    FmtSerialPortHandoff.Prepare(port, MainV2.Comports.ToArray().Concat(new[] { MainV2.comPort }));
                    ownedPort = port;
                    FmtSerialPortHandoff.Register(port, ReleaseForConnection);
                }
                if (job == Job.Exit)
                {
                    Report(port + "　正在退出設定模式…");
                    cancel.Enabled = false;
                    message = port + "　已退出設定模式並釋放序列埠。";
                    return;
                }
                Report(port + (job == Job.Read ? "　讀取模組設定中…" : job == Job.Quality ?
                    "　讀取通訊品質中…" : "　比對原設定、寫入並回讀驗證中…"));
                Radio923Settings settings = null;
                string[] lines = null;
                io = Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (job == Job.Read)
                    {
                        if (device == null) device = openSession(port);
                        settings = device.EnterAndRead(token);
                    }
                    else if (job == Job.Quality)
                        lines = FmtRadio923Quality.Lines(device.ReadQuality(token));
                    else
                    {
                        device.SetAndVerify(old, proposal, token);
                        if (device.Verified) device.Restart(token);
                    }
                });
                await io;
                if (job == Job.Write)
                {
                    close = true;
                    message = port + "　已儲存且回讀一致，模組已回覆重啟命令。重啟後可重新讀取。";
                }
                else
                {
                    token.ThrowIfCancellationRequested();
                    if (job == Job.Read)
                    {
                        session = device;
                        ShowSettings(settings);
                        message = port + "   ·   RD923 " + (settings.V2 ? "V2" : "V1") +
                                  "   已讀取。修改後按「寫入並驗證」，不修改可直接退出。";
                    }
                    else
                    {
                        snapshot.Text = "通訊品質快照   " + DateTime.Now.ToString("HH:mm:ss") + Environment.NewLine +
                                        string.Join(Environment.NewLine, lines);
                        message = port + "　已取得快照。請再按「讀取通訊品質」更新。";
                    }
                }
            }
            catch (Radio923RejectedException ex)
            {
                // ERR,RANGE did not save anything. Keep all edits for a correction.
                warning = true;
                message = ex.Message;
            }
            catch (Exception ex)
            {
                warning = close = true;
                message = ex is OperationCanceledException ? "作業已取消。" : ex.Message;
                if (device?.Verified == true)
                    message = "已儲存且回讀一致，重啟未確認。" + message;
                else if (device?.WriteAttempted == true)
                    message = "已嘗試寫入，儲存結果未確認。請重讀。" + message;
            }
            finally
            {
                if (close || token.IsCancellationRequested || IsDisposed)
                {
                    var problem = await closePending();
                    Detach();
                    if (problem != null)
                    {
                        warning = true;
                        message = (job == Job.Exit ? "" : message + " ") + problem;
                    }
                }
                operation.Dispose();
                operation = null;
                closePending = null;
                if (!IsDisposed)
                {
                    UpdateButtons();
                    Report(message, warning);
                }
            }
        }

        // EXIT is the only cleanup command. A failed or cancelled SET is never
        // resent, and a successful REBOOT already ended the setup session.
        private static string CloseDevice(FmtRadio923Session device)
        {
            if (device == null) return null;
            string problem = null;
            try
            {
                if (device.InSetup)
                    using (var timeout = new CancellationTokenSource(900))
                        device.Exit(timeout.Token);
            }
            catch (Exception ex)
            {
                problem = "未確認退出設定模式，可短按模組 SW1 恢復。 " +
                          (ex is OperationCanceledException ? "EXIT 逾時。" : ex.Message);
            }
            try { device.Dispose(); }
            catch (Exception ex) { problem += "序列埠釋放失敗。" + ex.Message; }
            return problem;
        }

        private void Detach()
        {
            if (ownedPort != null) FmtSerialPortHandoff.Unregister(ownedPort, ReleaseForConnection);
            ownedPort = null;
            session = null;
            if (IsDisposed) return;
            ShowSettings(null);
            snapshot.Text = "";
        }

        // MainV2 invokes handoff synchronously on the UI thread before opening this COM.
        private void ReleaseForConnection()
        {
            if (operation != null)
                throw new InvalidOperationException(ownedPort + " 的 Radio923 作業仍在進行，請稍後重試。");
            string problem = CloseDevice(session);
            Detach();
            UpdateButtons();
            Report(problem ?? "已退出設定模式，序列埠可供飛行連線使用。", problem != null);
            if (problem != null) throw new InvalidOperationException(problem);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                if (operation != null)
                {
                    operation.Cancel();
                    // Allow the USB reply and EXIT to finish during application shutdown.
                    // A stalled driver must not hold up disposal indefinitely.
                    if (closePending().Wait(1800)) Detach();
                }
                else if (session != null)
                {
                    CloseDevice(session);
                    Detach();
                }
            }
            base.Dispose(disposing);
        }
    }
}
