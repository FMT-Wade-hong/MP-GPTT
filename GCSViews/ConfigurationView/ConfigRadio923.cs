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
        private static readonly Color Air = Color.FromArgb(107, 231, 189);
        private static readonly Color Changed = Color.FromArgb(255, 199, 102);

        // Indexed by RD923 wire position. Order in the editor groups related parameters.
        private static readonly int[] Order = { 6, 4, 5, 7, 1, 0, 2, 8, 3 };
        private static readonly int[] Shared = { 0, 2, 4 };
        private static readonly string[] Titles = {
            "中心頻率 (kHz)", "飛控 UART (bps)", "空中速率 (bps)", "PA 等級", "網路 ID",
            "節點 ID", "模組角色", "機載端數量", "PA 控制"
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
        private readonly ComboBox ports = new Selector { Name = "radio923Port", Width = 108, AccessibleName = "USB COM 埠" };
        private readonly Label selectedPort = Caption("", Accent);
        private readonly Button refresh, read, write, release, cancel, quality, restore;
        private readonly Button readBoth, sync, writeBoth;
        private readonly ComboBox node = new Selector { Name = "radio923Node", Width = 58,
            AccessibleName = "機載節點", Margin = new Padding(2, 6, 10, 3) };
        private readonly Label remoteHeading = Caption("", Air);
        private readonly Label status = Caption("", Accent);
        private readonly Label changes = Caption("", Changed);
        private readonly Label snapshot = Caption("", Muted);
        private readonly Label[] current = new Label[9];
        private readonly Label[] hints = new Label[9];
        private readonly Control[] editors = new Control[9];
        private readonly Label[] remoteCurrent = new Label[9];
        private readonly Control[] remoteEditors = new Control[9];
        private readonly Func<string, FmtRadio923Session> openSession;
        private Radio923Settings baseline;
        private Radio923RemoteSettings remote;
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
                MaximumSize = new Size(1200, 0)
            };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var header = Strip();
            var title = Caption("FMT Radio923", Ink);
            title.Font = new Font(Font.FontFamily, 15f, FontStyle.Bold);
            title.Margin = new Padding(0, 0, 15, 2);
            header.Controls.Add(title);
            header.Controls.Add(Caption("USB-C   115200 bps / 8N1", Accent));
            header.Controls.Add(Caption("設定時暫停 USB 透傳，寫入後模組會重啟。", Muted));
            content.Controls.Add(header);

            var bar = Strip();
            bar.Margin = new Padding(0, 4, 0, 1);
            ports.Margin = new Padding(0, 6, 6, 3);
            bar.Controls.Add(ports);
            selectedPort.AutoSize = false;
            selectedPort.TextAlign = ContentAlignment.MiddleCenter;
            selectedPort.BackColor = Card;
            selectedPort.Margin = ports.Margin;
            bar.Controls.Add(selectedPort);
            refresh = ActionButton("refresh", "重新整理");
            read = ActionButton("read", "讀取本機", true);
            write = ActionButton("write", "只寫入本機");
            release = ActionButton("release", "退出並釋放");
            cancel = ActionButton("cancel", "取消作業");
            bar.Controls.AddRange(new Control[] { refresh, read, write, release, cancel });
            content.Controls.Add(bar);
            var wireless = Strip();
            node.Items.AddRange(new[] { "1", "2", "3", "4" });
            node.SelectedIndex = 0;
            readBoth = ActionButton("readBoth", "讀取兩端", true);
            sync = ActionButton("sync", "同步共同參數");
            writeBoth = ActionButton("writeBoth", "寫入兩端並驗證", true);
            wireless.Controls.AddRange(new Control[] { Caption("機載節點", Air), node, readBoth, sync, writeBoth,
                Caption("本機 → 機載　頻率、速率、網路 ID", Muted) });
            content.Controls.Add(wireless);
            status.Name = "radio923Status";
            status.Dock = DockStyle.Fill;
            status.Margin = new Padding(1, 4, 0, 7);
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
            snapshot.Visible = false;
            snapshot.TextChanged += (s, e) => snapshot.Visible = snapshot.Text.Length != 0;
            content.Controls.Add(snapshot);
            Controls.Add(content);

            refresh.Click += (s, e) => RefreshPorts();
            read.Click += async (s, e) => await RunAsync(Job.Read);
            write.Click += async (s, e) => await RunAsync(Job.Write);
            readBoth.Click += async (s, e) => await RunAsync(Job.ReadBoth);
            writeBoth.Click += async (s, e) => await RunAsync(Job.WriteBoth);
            sync.Click += (s, e) => SyncShared();
            node.SelectedIndexChanged += (s, e) =>
            {
                ShowRemote(null);
                UpdateButtons();
                Report("已選機載節點 " + node.Text + "，請按「讀取兩端」。本機編輯已保留。");
            };
            quality.Click += async (s, e) => await RunAsync(Job.Quality);
            release.Click += async (s, e) => await RunAsync(Job.Exit);
            cancel.Click += (s, e) => operation?.Cancel();
            restore.Click += (s, e) =>
            {
                ShowSettings(baseline);
                ShowRemote(remote);
                UpdateButtons();
                Report("已還原為上次讀回的數值，未寫入模組。");
            };
            ShowSettings(null);
            ShowRemote(null);
            Report("請選擇 COM 埠。無線設定請接上地面端，選擇機載節點後按「讀取兩端」。");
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

        private sealed class Selector : ComboBox
        {
            internal Selector()
            {
                DropDownStyle = ComboBoxStyle.DropDownList;
                BackColor = Input;
                ForeColor = Ink;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                // The native themed selector can paint a white field behind light text.
                e.Graphics.Clear(BackColor);
                int arrow = SystemInformation.VerticalScrollBarWidth;
                var field = new Rectangle(2, 0, Math.Max(0, Width - arrow - 2), Height);
                TextRenderer.DrawText(e.Graphics, Text, Font, field, Enabled ? Ink : Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                int x = Width - arrow / 2 - 2, y = Height / 2;
                using (var brush = new SolidBrush(Enabled ? Accent : Muted))
                    e.Graphics.FillPolygon(brush, new[] { new Point(x - 4, y - 2), new Point(x + 4, y - 2), new Point(x, y + 2) });
                if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, Ink, BackColor);
            }

            protected override void OnSelectedIndexChanged(EventArgs e)
            {
                base.OnSelectedIndexChanged(e);
                Invalidate();
            }
        }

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
                ColumnCount = 6, Padding = new Padding(9, 3, 7, 7), BackColor = Card, Margin = Padding.Empty
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
            table.Controls.Add(Caption("參數", Ink), 0, 0);
            table.Controls.Add(Caption("本機讀回", Accent), 1, 0);
            table.Controls.Add(Caption("本機新值", Accent), 2, 0);
            table.Controls.Add(remoteHeading, 3, 0);
            table.Controls.Add(Caption("機載新值", Air), 4, 0);
            table.Controls.Add(Caption("參考說明", Muted), 5, 0);
            int row = 0;
            foreach (int index in Order)
            {
                row++;
                var label = Caption(Titles[index], Ink);
                label.Margin = new Padding(3, 4, 9, 4);
                table.Controls.Add(label, 0, row);
                AddEditor(table, index, row, false);
                AddEditor(table, index, row, true);
                hints[index] = Caption(Hints[index], Muted);
                hints[index].Margin = new Padding(3, 4, 5, 4);
                table.Controls.Add(hints[index], 5, row);
            }
            return table;
        }

        private void AddEditor(TableLayoutPanel table, int index, int row, bool air)
        {
            string prefix = air ? "radio923Remote" : "radio923";
            int col = air ? 3 : 1;
            var value = Caption("—", Muted);
            value.Margin = new Padding(3, 4, 5, 4);
            value.Name = prefix + "Current" + index;
            value.MinimumSize = new Size(71, 0);
            (air ? remoteCurrent : current)[index] = value;
            table.Controls.Add(value, col, row);
            Control editor;
            if (Options[index] == null)
                editor = new TextBox { BorderStyle = BorderStyle.FixedSingle };
            else
            {
                var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat };
                combo.Items.AddRange(Options[index]);
                editor = combo;
            }
            editor.Name = prefix + "Value" + index;
            editor.AccessibleName = (air ? "機載端 " : "本機 ") + Titles[index];
            editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            editor.Margin = new Padding(3, 3, 10, 3);
            editor.ForeColor = Ink;
            editor.BackColor = Input;
            editor.TextChanged += (s, e) => UpdateChanges();
            (air ? remoteEditors : editors)[index] = editor;
            table.Controls.Add(editor, col + 1, row);
        }

        private static string FormatValue(int i, uint value)
        {
            var text = value.ToString(CultureInfo.InvariantCulture);
            if (i == 6 || i == 8)
                return Options[i].FirstOrDefault(o => o.StartsWith(text + " ", StringComparison.Ordinal)) ?? text;
            return text;
        }

        private static bool TryValue(Control[] inputs, int i, out uint value)
        {
            var text = inputs[i].Text.Trim();
            if ((i == 6 || i == 8) && Options[i].Contains(text)) text = text.Substring(0, 1);
            return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        private void ShowSettings(Radio923Settings settings)
        {
            baseline = settings;
            hints[8].Text = settings?.V2 == false ? "V1 協定未提供 PA 模式" : Hints[8];
            Populate(settings, editors, current);
        }

        private void ShowRemote(Radio923RemoteSettings settings)
        {
            remote = settings;
            remoteHeading.Text = "機載 " + node.Text + " 讀回";
            Populate(settings?.Settings, remoteEditors, remoteCurrent);
        }

        private void Populate(Radio923Settings settings, Control[] inputs, Label[] values)
        {
            loading = true;
            foreach (int i in Order)
            {
                bool available = settings != null && (i != 8 || settings.V2);
                string text = available ? FormatValue(i, settings[i]) : "";
                values[i].Text = available ? text : "—";
                inputs[i].Text = text;
            }
            loading = false;
            UpdateChanges();
        }

        private void SyncShared()
        {
            if (remote == null || operation != null) return;
            foreach (int i in Shared)
            {
                if (TryValue(editors, i, out _)) continue;
                editors[i].Focus();
                Report("本機" + Titles[i] + " 需為非負整數。未同步。", true);
                return;
            }
            foreach (int i in Shared) remoteEditors[i].Text = editors[i].Text;
            Report("已複製到機載端新值，尚未寫入。更改網路 ID 時，其他節點也需使用新的 ID。");
        }

        private static int MarkChanges(Radio923Settings original, Control[] inputs)
        {
            int count = 0;
            foreach (int i in Order)
            {
                bool changed = original != null && (i != 8 || original.V2) &&
                    (!TryValue(inputs, i, out uint value) || value != original[i]);
                inputs[i].BackColor = changed ? Color.FromArgb(112, 76, 24) : Input;
                if (changed) count++;
            }
            return count;
        }

        private static string Estimate(Control[] inputs)
        {
            bool automatic = TryValue(inputs, 8, out uint mode) && mode == 1;
            string power = TryValue(inputs, 3, out uint pa) && pa <= int.MaxValue ? Radio923Power.Estimate((int)pa) : "—";
            return (automatic ? "上限 " : "") + power;
        }

        private void UpdateChanges()
        {
            if (loading) return;
            int localCount = MarkChanges(baseline, editors);
            int airCount = MarkChanges(remote?.Settings, remoteEditors);
            bool dirty = localCount + airCount > 0;
            hints[3].Text = remote != null ? "本機 " + Estimate(editors) + Environment.NewLine + "機載 " + Estimate(remoteEditors)
                : baseline == null ? Hints[3] : Hints[3] + "   " + Estimate(editors);
            string pending = !dirty ? "" : "尚未寫入　" + (localCount > 0 ? "本機 " + localCount + " 項　" : "")
                + (airCount > 0 ? "節點 " + node.Text + " 共 " + airCount + " 項" : "");
            if (dirty && remote != null && Shared.Any(i => TryValue(editors, i, out uint localValue) &&
                TryValue(remoteEditors, i, out uint airValue) && localValue != airValue))
                pending += "　共同參數不一致，重啟後可能失聯。";
            changes.Text = pending;
            restore.Enabled = dirty && operation == null;
            write.Enabled = localCount > 0 && operation == null && session != null;
            writeBoth.Enabled = dirty && operation == null && session != null && remote != null;
        }

        private Radio923Settings Proposal(Radio923Settings original, Control[] inputs)
        {
            var data = new uint[9];
            foreach (int i in Order)
            {
                if (i == 8 && !original.V2) continue;
                if (TryValue(inputs, i, out data[i])) continue;
                inputs[i].Focus();
                Report(inputs[i].AccessibleName + " 請輸入非負整數，或從選單選取。", true);
                return null;
            }
            return new Radio923Settings(data, original.V2);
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
                : "請選擇 COM 埠。無線設定請接上地面端，選擇機載節點後按「讀取兩端」。");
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
            node.Enabled = readBoth.Enabled = read.Enabled = idle;
            sync.Enabled = idle && connected && remote != null;
            release.Enabled = quality.Enabled = idle && connected;
            cancel.Enabled = !idle;
            foreach (int i in Order)
            {
                editors[i].Enabled = idle && connected && (i != 8 || baseline.V2);
                remoteEditors[i].Enabled = idle && connected && remote != null;
                if (editors[i] is ComboBox combo && !combo.Focused) combo.Select(0, 0);
                if (remoteEditors[i] is ComboBox other && !other.Focused) other.Select(0, 0);
            }
            UpdateChanges();
        }

        private enum Job { Read, ReadBoth, Write, WriteBoth, Quality, Exit }

        private static bool LinkChanged(Radio923Settings old, Radio923Settings proposed) =>
            Shared.Any(i => old[i] != proposed[i]) || old[5] != proposed[5] ||
            old[6] != proposed[6] || old[7] != proposed[7];

        private async Task RunAsync(Job job)
        {
            bool reading = job == Job.Read || job == Job.ReadBoth;
            bool writing = job == Job.Write || job == Job.WriteBoth;
            if (operation != null || (!reading && session == null)) return;
            if (ports.SelectedItem == null)
            {
                Report("請先選擇模組的 COM 埠。", true);
                return;
            }

            var port = ports.Text;
            var device = session;
            var old = baseline;
            var target = remote;
            int address = node.SelectedIndex + 1;
            var airLabel = "機載端 " + address;
            var proposal = writing ? Proposal(old, editors) : null;
            if (writing && proposal == null) return;
            Radio923Settings airProposal = null;
            if (job == Job.WriteBoth)
            {
                if (target == null || target.Node != address) return;
                airProposal = Proposal(target.Settings, remoteEditors);
                if (airProposal == null) return;
            }
            bool changeLocal = writing && !proposal.Equals(old);
            bool changeAir = airProposal != null && !airProposal.Equals(target.Settings);
            if (writing && !changeLocal && !changeAir) return;
            if (reading) ShowRemote(null);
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
            Radio923Settings settings = null;
            Radio923RemoteSettings airSettings = null;
            string[] diagnostic = null;
            uint onlineMask = 0;
            bool checkingAir = false;
            try
            {
                if (reading && device == null)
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
                Report(port + "　" + (job == Job.ReadBoth ? "正在讀取本機與" + airLabel + "…" :
                    job == Job.WriteBoth ? "正在核對兩端，先驗證" + airLabel + "，再處理本機…" :
                    reading ? "正在讀取本機設定…" : job == Job.Quality ? "正在讀取通訊品質…" : "本機寫入驗證中…"));
                string[] lines = null;
                io = Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (reading)
                    {
                        if (device == null) device = openSession(port);
                        settings = device.EnterAndRead(token);
                        if (job == Job.ReadBoth)
                        {
                            try { airSettings = device.GetRemote(address, token); }
                            catch (Radio923RemoteException ex) when (ex.Code == "ERR,OFFLINE")
                            {
                                // A peer can still answer normal MAVLink polls without answering RGET.
                                // Only probe after a complete error reply, never after an uncertain write.
                                try { diagnostic = FmtRadio923Quality.ParseSnapshot(device.ReadQuality(token), out onlineMask); }
                                catch (System.IO.InvalidDataException) { /* Complete reply, invalid snapshot fields. */ }
                                catch (Exception fault) when (fault is TimeoutException || fault is System.IO.IOException)
                                {
                                    throw new System.IO.IOException(ex.Message + " 讀取本機通訊品質失敗，請重新連線。" +
                                        fault.Message, fault);
                                }
                                throw;
                            }
                        }
                    }
                    else if (job == Job.Quality)
                        lines = FmtRadio923Quality.Lines(device.ReadQuality(token));
                    else
                    {
                        if (job == Job.WriteBoth)
                        {
                            // Check both identities before either write. Keep the ground link running
                            // until the addressed peer has saved and independently read back its values.
                            if (!device.Get(token).Equals(old))
                                throw new InvalidOperationException("本機原值已變更，兩端均未寫入。請重新讀取兩端。");
                            // Let the attached firmware validate before the peer changes networks.
                            if (changeLocal) device.CheckLocal(proposal, token);
                            checkingAir = true;
                            device.SetRemoteAndVerify(target, airProposal, token);
                            checkingAir = false;
                        }
                        if (changeLocal)
                        {
                            device.SetAndVerify(old, proposal, token);
                            if (device.Verified) device.Restart(token);
                        }
                    }
                });
                await io;
                if (writing)
                {
                    close = true;
                    message = port + "　本機" + (device.Verified ? "已儲存且回讀一致，已回覆重啟命令。" : "未變更。");
                    if (job == Job.WriteBoth)
                        message += " " + airLabel + (device.RemoteVerified ? " 已儲存且回讀一致，將自動重啟。" : " 未變更。");
                    if (changeLocal && LinkChanged(old, proposal) || changeAir && LinkChanged(target.Settings, airProposal))
                        message += " 連線參數已變更，請檢查節點與其他機載端是否仍可連線。";
                }
                else
                {
                    token.ThrowIfCancellationRequested();
                    if (reading)
                    {
                        session = device;
                        if (job == Job.Read || !settings.Equals(old)) ShowSettings(settings);
                        ShowRemote(airSettings);
                        message = port + "   ·   RD923 " + (settings.V2 ? "V2" : "V1") + "　已讀取本機" +
                            (airSettings == null ? "。無線設定請按「讀取兩端」。" :
                            "及" + airLabel + "。UID " + airSettings.Uid.ToString("X8") + "　設定序號 " + airSettings.Revision);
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
                // A local rejection may follow a successful remote commit.
                warning = true;
                close = device?.RemoteVerified == true;
                message = checkingAir ? airLabel + " 拒絕設定，本機未寫入。" + ex.Message :
                    (close ? airLabel + " 已儲存且回讀一致。" : job == Job.WriteBoth ? airLabel + " 未寫入。" : "") +
                    "本機未寫入。" + ex.Message;
            }
            catch (Radio923RemoteException ex) when (reading && settings != null)
            {
                // A well-framed unsupported/offline reply still leaves the USB session usable.
                warning = true;
                if (!IsDisposed)
                {
                    session = device;
                    if (!settings.Equals(old)) ShowSettings(settings);
                }
                if (ex.Code == "ERR,CMD")
                    message = port + (settings.V2 ? " 設定協定 V2" : " 設定協定 V1") +
                        "，地端不支援 RGET（ERR,CMD）。請確認地端已執行 v1.6 無線設定韌體。";
                else if (diagnostic != null && (onlineMask & (1u << (address - 1))) != 0)
                    message = airLabel + " 數傳在線，遠端設定未回覆（ERR,OFFLINE）。請核對兩端為同套 v1.6，機載端已退出 USB 設定。";
                else
                    message = "已讀取本機。" + airLabel + "　" + ex.Message;
                if (diagnostic != null && !IsDisposed)
                    snapshot.Text = "通訊品質快照   " + DateTime.Now.ToString("HH:mm:ss") + Environment.NewLine +
                                    string.Join(Environment.NewLine, diagnostic);
            }
            catch (Exception ex)
            {
                warning = close = true;
                message = ex is OperationCanceledException ? "作業已取消。" : ex.Message;
                if (writing)
                {
                    string localResult = device?.Verified == true ? "本機已儲存且回讀一致，重啟未確認。" :
                        device?.WriteAttempted == true ? "本機已嘗試寫入，儲存結果未確認。請重讀。" : "本機未寫入。";
                    string airResult = job != Job.WriteBoth ? "" : airLabel + (device?.RemoteVerified == true ?
                        " 已儲存且回讀一致。" : device?.RemoteWriteAttempted == true ?
                        " 儲存結果未確認，請重新讀取。" : " 未寫入。");
                    message = airResult + localResult + message;
                }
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
            ShowRemote(null);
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
