using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using MissionPlanner.Utilities;

namespace MissionPlanner.FMT
{
    /// <summary>A passive observer of the selected live port. No requests or extra COM handles.</summary>
    internal sealed class FmtRadio923Bar : Control
    {
        private const string ShowKey = "FMT_ShowRadio923Bar";
        internal static bool ShowStatus
        {
            get => Settings.Instance.GetBoolean(ShowKey, true);
            set => Settings.Instance[ShowKey] = value.ToString();
        }

        private readonly Timer timer = new Timer { Interval = 250 };
        private readonly ToolTip tip = new ToolTip { AutoPopDelay = 20000 };
        private readonly object gate = new object();
        private readonly FmtRadio923Telemetry telemetry = new FmtRadio923Telemetry();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly bool zh;
        private readonly string hint;
        private MAVLinkInterface source;
        private object stream;
        private FmtRadio923Telemetry.Report shown;
        private bool expired;
        private static readonly Color Teal = Color.FromArgb(74, 221, 195);
        private static readonly Color Label = Color.FromArgb(169, 199, 216);
        private static readonly Color Warning = Color.FromArgb(255, 193, 104);
        private static readonly Color Dim = Color.FromArgb(138, 163, 182);

        internal FmtRadio923Bar(bool chinese)
        {
            zh = chinese;
            Name = "FmtRadio923Bar";
            AccessibleName = "SI4463 Radio923";
            AutoSize = true;
            Dock = DockStyle.Bottom;
            TabStop = false;
            Visible = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            timer.Tick += Tick;
            hint = zh ?
                "地端 RSSI 是地端收到空端的強度，空端 RSSI 是空端收到地端的強度。\n" +
                "LQ 為最近最多 32 次輪詢的成功比例。PA 為最近發射等級，A 自動，M 手動。\n" +
                "功率依 Si4463 915 MHz 參考曲線估算，未量測本板 923 MHz 天線端輸出。\n" +
                "重送率為兩次回報間的重送次數 ÷ 全部發送次數，含輪詢與回覆。— 代表尚無有效樣本。" :
                "RSSI at each receiver. LQ is the success rate of the last 32 polls or fewer.\n" +
                "PA level used on transmit (A auto, M manual). TX power estimates use the 915 MHz reference curve.\n" +
                "Retries / all attempts since last report, including polls and replies.\n" +
                "A dash indicates no valid sample.";
        }

        internal void Start()
        {
            if (IsDisposed) return;
            timer.Start();
            Tick(this, EventArgs.Empty);
        }

        internal void Stop()
        {
            timer.Stop();
            SetSource(null, null);
            Present(null, 0);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                Stop();
                timer.Dispose();
                tip.Dispose();
            }
            base.Dispose(disposing);
        }

        private void SetSource(MAVLinkInterface link, object serial)
        {
            lock (gate)
            {
                if (ReferenceEquals(source, link) && ReferenceEquals(stream, serial)) return;
                if (source != null) source.OnPacketReceived -= Receive;
                telemetry.Clear();
                source = link;
                stream = serial;
                if (source != null) source.OnPacketReceived += Receive;
            }
        }

        private void Receive(object sender, MAVLink.MAVLinkMessage message)
        {
            if (message == null || (message.msgid != 109 && message.msgid != 385)) return;
            lock (gate)
            {
                if (source != null && ReferenceEquals(sender, source) && !source.logreadmode &&
                    ReferenceEquals(stream, source.BaseStream))
                    telemetry.Accept(message, clock.ElapsedMilliseconds);
            }
        }

        private void Tick(object sender, EventArgs e)
        {
            MAVLinkInterface link = MainV2.comPort;
            try
            {
                var serial = link?.BaseStream;
                if (serial != null && !link.logreadmode && serial.IsOpen) SetSource(link, serial);
                else SetSource(null, null);
            }
            catch (InvalidOperationException) { SetSource(null, null); }
            catch (System.IO.IOException) { SetSource(null, null); }
            FmtRadio923Telemetry.Report report;
            lock (gate) report = telemetry.Last;
            Present(report, clock.ElapsedMilliseconds);
        }

        private int ScalePx(int px) => Math.Max(1, (int)Math.Round(px * DeviceDpi / 96.0));
        private bool IsCompact(int width) => width < ScalePx(1020);
        private bool Compact => IsCompact(ClientSize.Width);
        private bool Narrow => ClientSize.Width < ScalePx(640);
        private static readonly int[] WideColumns = { 10, 10, 10, 12, 21, 21, 8, 8 };
        private static readonly int[] SignalColumns = { 24, 25, 25, 26 };
        private static readonly int[] PowerColumns = { 34, 34, 16, 16 };
        private int Line => ScalePx(23);
        public override Size GetPreferredSize(Size proposedSize)
        {
            if (shown == null) return Size.Empty;
            // Measure the map column before layout, including the first frame after being hidden.
            int width = proposedSize.Width > 0 && proposedSize.Width < int.MaxValue
                ? proposedSize.Width : ClientSize.Width;
            // TableLayoutPanel includes one grid line in the first measurement, but not when painting.
            if (Parent is TableLayoutPanel map && map.CellBorderStyle == TableLayoutPanelCellBorderStyle.Single)
                width = Math.Min(width, Math.Max(0, map.DisplayRectangle.Width - 2));
            int rows = expired ? 1 : (IsCompact(width) ? 2 : 1) * (1 + shown.Nodes.Length);
            return new Size(width, rows * Line + ScalePx(8));
        }

        internal void Present(FmtRadio923Telemetry.Report report, long now)
        {
            if (report != null && (!ShowStatus || now - report.At > 10000)) report = null;
            bool stale = report != null && now - report.At > FmtRadio923Telemetry.TimeoutMs;
            if (ReferenceEquals(shown, report) && stale == expired) return;
            bool resize = shown != null && report != null &&
                (stale != expired || shown.Nodes.Length != report.Nodes.Length);
            shown = report;
            expired = stale;
            if (shown != null && !expired && shown.StandardPair && shown.TxFree <= 100)
            {
                string detail = zh ? "地端累計接收錯誤 {0}，USB 發送佇列剩餘 {1}%" :
                    "Ground RX errors {0}, USB to RF queue free {1}%";
                tip.SetToolTip(this, hint + "\n" + string.Format(detail, shown.RxErrors, shown.TxFree));
            }
            else tip.SetToolTip(this, hint);
            Visible = shown != null;
            if (resize) Parent?.PerformLayout(this, nameof(PreferredSize));
            Invalidate();
        }

        private const string Dash = "—";
        private static string Signal(int raw) => raw <= 0 || raw >= 255 ? Dash :
            (raw * 0.5 - 134).ToString("0.#", CultureInfo.InvariantCulture) + " dBm";
        private static string Power(bool auto, int pa) => pa > 0 ? (auto ? "A" : "M") + pa : Dash;
        private static string Rate(double? rate) => rate.HasValue ?
            rate.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%" : Dash;

        private Rectangle Cell(int index, int line)
        {
            int[] units = !Compact ? WideColumns : index < 4 ? SignalColumns : PowerColumns;
            int col = index % units.Length;
            int offset = 0;
            for (int i = 0; i < col; i++) offset += units[i];
            int margin = ScalePx(10);
            int w = Math.Max(1, Width - margin * 2);
            var box = new Rectangle(margin + w * offset / 100,
                ScalePx(4) + (line + (Compact ? index / 4 : 0)) * Line, w * units[col] / 100, Line);
            return box;
        }

        private void DrawCell(Graphics g, Font font, int index, int line, string value, Color color)
        {
            DrawText(g, font, Cell(index, line), value, color);
        }

        private static void DrawText(Graphics g, Font font, Rectangle box, string value, Color color)
        {
            TextRenderer.DrawText(g, value, font, box, value == Dash ? Dim : color, TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        private void DrawPower(Graphics g, Font font, Font units, int column, int row, bool auto, int level)
        {
            if (level < 1 || level > 127)
            {
                DrawCell(g, font, column, row, Dash, Dim);
                return;
            }
            Rectangle box = Cell(column, row);
            int label = ScalePx((Narrow ? 41 : 47) - (level < 10 ? 13 : level < 100 ? 6 : 0));
            DrawText(g, font, new Rectangle(box.X, box.Y, label, box.Height), Power(auto, level), Teal);
            box.X += label;
            box.Width = Math.Max(1, box.Width - label);
            string estimate = Narrow ? Radio923Power.DbmText(level) + " / " + Radio923Power.MilliwattsText(level)
                                     : Radio923Power.Estimate(level);
            if (!Narrow && TextRenderer.MeasureText(g, estimate, units).Width > box.Width)
                estimate = Radio923Power.DbmText(level) + " dBm · " + Radio923Power.MilliwattsText(level) + " mW";
            DrawText(g, units, box, estimate, Color.White);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Color.FromArgb(16, 40, 57));
            if (shown == null) return;
            using (var accent = new SolidBrush(expired ? Warning : Teal))
                g.FillRectangle(accent, 0, 0, ScalePx(3), Height);
            using (var small = new Font("Microsoft JhengHei UI", ScalePx(12), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var value = new Font("Microsoft JhengHei UI", ScalePx(Narrow ? 12 : 14), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var power = new Font("Microsoft JhengHei UI", ScalePx(Narrow ? 12 : 13), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                if (expired)
                {
                    TextRenderer.DrawText(g, zh ? "   SI4463   數傳回報逾時" : "   SI4463   Radio reports timed out",
                        value, ClientRectangle, Warning, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    return;
                }
                string[] titles = zh
                    ? new[] { "SI4463  ·  節點", "地端 RSSI", "空端 RSSI", "輪詢 LQ", "地端 PA  ·  預估功率", "空端 PA  ·  預估功率", "地端重送率", "空端重送率" }
                    : new[] { "SI4463  ·  Node", "GND RSSI", "Air RSSI", "Poll LQ", "GND PA  ·  Est. TX power", "Air PA  ·  Est. TX power", "GND retry", "Air retry" };
                if (Narrow)
                {
                    titles[4] = zh ? "地 PA 估 dBm / mW" : "GND PA est dBm / mW";
                    titles[5] = zh ? "空 PA 估 dBm / mW" : "Air PA est dBm / mW";
                    titles[6] = zh ? "地端重送" : "GND retry";
                    titles[7] = zh ? "空端重送" : "Air retry";
                }
                for (int i = 0; i < 8; i++)
                    DrawCell(g, small, i, Compact && i >= 4 ? shown.Nodes.Length : 0, titles[i], i == 0 ? Teal : Label);
                for (int i = 0; i < shown.Nodes.Length; i++)
                {
                    var r = shown.Nodes[i];
                    string state = !r.RadioOk ? (zh ? "RF 異常" : "RF error") :
                        r.Online ? (zh ? "已連線" : "Online") : (zh ? "失聯" : "Offline");
                    string lq = r.Total != 0 ? (100.0 * r.Good / r.Total).ToString("0", CultureInfo.InvariantCulture) +
                        "%  " + r.Good + "/" + r.Total : Dash;
                    var fields = new[] { "#" + r.Node + "  " + state,
                        r.Online ? Signal(r.GroundRssi) : Dash, r.Online ? Signal(r.AirRssi) : Dash,
                        r.RadioOk ? lq : Dash, null, null, Rate(r.GroundRate), Rate(r.AirRate) };
                    for (int c = 0; c < 8; c++)
                    {
                        int row = i + 1 + (Compact && c >= 4 ? shown.Nodes.Length : 0);
                        if (c == 4 || c == 5)
                        {
                            bool ground = c == 4;
                            DrawPower(g, value, power, c, row, ground ? r.GroundAuto : r.AirAuto,
                                ground ? (r.RadioOk ? r.GroundPa : 0) : (r.AirFresh ? r.AirPa : 0));
                            continue;
                        }
                        Color color = c == 0 ? (r.Online ? Teal : Warning) :
                            c == 3 && r.Good < r.Total ? Warning : Color.White;
                        DrawCell(g, value, c, row, fields[c], color);
                    }
                }
            }
        }
    }
}
