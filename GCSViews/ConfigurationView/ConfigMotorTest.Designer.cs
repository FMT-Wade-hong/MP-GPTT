using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using MissionPlanner.Controls;
using MissionPlanner.FMT;

namespace MissionPlanner.GCSViews.ConfigurationView
{
    partial class ConfigMotorTest
    {
        private static readonly Color PageColor = Color.FromArgb(30, 31, 33);
        private static readonly Color CardColor = Color.FromArgb(41, 43, 46);
        private static readonly Color EdgeColor = Color.FromArgb(65, 67, 70);
        private static readonly Color Muted = Color.FromArgb(187, 190, 196);
        private static readonly Color Accent = Color.FromArgb(255, 166, 54);
        private static readonly Color Ink = Color.FromArgb(241, 242, 244);
        private static readonly Color Highlight = Color.FromArgb(93, 64, 33);
        private static readonly Color NormalButton = Color.FromArgb(62, 64, 68);
        private static readonly Color Red = Color.FromArgb(221, 46, 67);
        private Font pageFont, boldFont, headingFont;
        private int fontPixels;
        private Panel testCard, spinCard, diagramCard, guideCard, warning, tableHeader, footer;
        private Label title, subtitle, warningText, testTitle, throttleText, durationText, bulkText;
        private Label spinTitle, armText, minText, frameTitle, guideTitle, guideText, feedback;
        private Label fmtMotorLinkStatus, fmtMotorHint;
        private NumericUpDown NUM_thr_percent, NUM_duration;
        private TextBox armValue, minValue;
        private FlowLayoutPanel fmtMotorRows;
        private FmtMotorDiagram fmtMotorDiagram;
        private MyButton fmtTestAllButton, fmtTestSequenceButton, fmtStopAllButton, fmtMotorEnableWrites;
        private MyButton but_mot_spin_arm, but_mot_spin_min, fmtMotorApply, fmtMotorCancel, fmtMotorRepeat, guide;
        private readonly ToolTip tips = new ToolTip { AutoPopDelay = 15000 };
        private bool layingOut, resizingRows;

        private static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private sealed class Surface : Panel
        {
            internal bool Border;
            internal Color Stroke = EdgeColor;
            internal Surface() { DoubleBuffered = ResizeRedraw = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Border && Width > 4 && Height > 4)
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.Clear(PageColor);
                    using (var path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 8))
                    using (var pen = new Pen(Stroke))
                    using (var brush = new SolidBrush(BackColor))
                    {
                        e.Graphics.FillPath(brush, path);
                        e.Graphics.DrawPath(pen, path);
                    }
                }
                base.OnPaint(e);
            }
        }

        private sealed class MotorButton : MyButton
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width < 3 || Height < 3) return;
                var g = e.Graphics;
                g.Clear(Parent?.BackColor ?? PageColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var hover = ClientRectangle.Contains(PointToClient(MousePosition));
                var fill = !Enabled ? Color.FromArgb(49, 51, 54) : !hover ? BackColor :
                    Control.MouseButtons == System.Windows.Forms.MouseButtons.Left ? ControlPaint.Dark(BackColor, .1f) : ControlPaint.Light(BackColor, .17f);
                using (var path = Rounded(new Rectangle(0, 0, Width - 1, Height - 1), 5))
                using (var brush = new SolidBrush(fill))
                using (var pen = new Pen(Focused && ShowFocusCues ? Accent : ControlPaint.Light(fill, .08f)))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Color.FromArgb(133, 136, 141),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                    TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            }
        }

        private static Label Caption(Control parent, string text, Color color, bool bold = false) =>
            new Label { Text = text, Parent = parent, AutoSize = false, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = color, Tag = "custom",
                BackColor = Color.Transparent, UseMnemonic = false, Name = bold ? "heading" : "" };

        private static MotorButton ActionButton(Control parent, string text, EventHandler handler, Color? color = null)
        {
            var button = new MotorButton { Parent = parent, Text = text, BackColor = color ?? NormalButton,
                ForeColor = color == Accent ? PageColor : Ink, UseVisualStyleBackColor = false, Cursor = Cursors.Hand,
                Margin = Padding.Empty, AutoSize = false };
            button.Click += handler;
            return button;
        }

        private static NumericUpDown NumberEntry(Control parent, string label, int min, int max, int value) =>
            new NumericUpDown { Parent = parent, AccessibleName = label, Minimum = min, Maximum = max, Value = value,
                BackColor = NormalButton, ForeColor = Ink, TextAlign = HorizontalAlignment.Right,
                BorderStyle = BorderStyle.FixedSingle, AutoSize = false };

        private static TextBox SpinEntry(Control parent, string name) =>
            new TextBox { Parent = parent, AccessibleName = name, TextAlign = HorizontalAlignment.Right,
                BackColor = NormalButton, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle };

        private void InitializeComponent()
        {
            SuspendLayout();
            Name = "ConfigMotorTest";
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = PageColor;
            ForeColor = Ink;
            Size = new Size(1080, 720);
            title = Caption(this, "馬達設定", Ink);
            subtitle = Caption(this, "逐一測試馬達，核對安裝位置、旋轉方向與輸出通道。", Muted);
            fmtMotorLinkStatus = Caption(this, "", Muted);
            fmtMotorLinkStatus.TextAlign = ContentAlignment.MiddleRight;
            fmtMotorEnableWrites = ActionButton(this, "取消此連線唯讀", EnableFmtMotorWrites);
            fmtMotorEnableWrites.Visible = false;
            warning = new Surface { Parent = this, BackColor = Color.FromArgb(61, 35, 40),
                Stroke = Color.FromArgb(157, 58, 72), Border = true };
            warningText = Caption(warning, "測試前請先拆下所有螺旋槳。按下測試後馬達可能立即轉動，請保持周圍淨空。", Color.FromArgb(255, 217, 221));
            warning.Paint += PaintWarning;
            testCard = Card();
            testTitle = Caption(testCard, "測試設定", Ink, true);
            throttleText = Caption(testCard, "測試油門  (%)", Ink);
            durationText = Caption(testCard, "持續時間  (秒)", Ink);
            bulkText = Caption(testCard, "全部馬達", Ink);
            NUM_thr_percent = NumberEntry(testCard, throttleText.Text, -100, 100, 5);
            NUM_duration = NumberEntry(testCard, durationText.Text, 0, 999, 2);
            fmtTestAllButton = ActionButton(testCard, "全部測試", but_TestAll);
            fmtTestSequenceButton = ActionButton(testCard, "依序測試", but_TestAllSeq);
            testCard.Paint += (s, e) => DrawSeparators(e.Graphics, testCard, throttleText.Bottom, durationText.Bottom);
            tableHeader = new Surface { Parent = this, BackColor = Color.FromArgb(51, 53, 57) };
            tableHeader.Paint += (s, e) => DrawRow(e.Graphics, tableHeader, null);
            fmtMotorRows = new FlowLayoutPanel { Parent = this, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, BackColor = PageColor, Margin = Padding.Empty, Padding = Padding.Empty };
            fmtMotorRows.ClientSizeChanged += (s, e) => ResizeMotorRows();
            spinCard = Card();
            spinTitle = Caption(spinCard, "低速旋轉設定", Ink, true);
            armText = Caption(spinCard, "解鎖旋轉值", Ink);
            minText = Caption(spinCard, "飛行最低旋轉值", Ink);
            armValue = SpinEntry(spinCard, armText.Text);
            minValue = SpinEntry(spinCard, minText.Text);
            but_mot_spin_arm = ActionButton(spinCard, "寫入", async (s,e) => await WriteSpinAsync(true));
            but_mot_spin_min = ActionButton(spinCard, "寫入", async (s,e) => await WriteSpinAsync(false));
            spinCard.Paint += (s, e) => DrawSeparators(e.Graphics, spinCard, armText.Bottom);
            diagramCard = Card();
            frameTitle = Caption(diagramCard, "", Ink, true);
            fmtMotorHint = Caption(diagramCard, "", Muted);
            fmtMotorDiagram = new FmtMotorDiagram { Parent = diagramCard, BackColor = CardColor };
            fmtMotorDiagram.MotorClicked += SelectMotor;
            guideCard = Card();
            guideTitle = Caption(guideCard, "馬達接線指南", Ink, true);
            guideText = Caption(guideCard, "查看 ArduPilot 接線順序與旋向。", Muted);
            guide = ActionButton(guideCard, "閱讀指南", (s,e) => linkLabel1_LinkClicked(s, null));
            footer = new Surface { Parent = this, BackColor = PageColor };
            fmtStopAllButton = ActionButton(footer, "停止全部馬達", but_StopAll, Red);
            fmtMotorRepeat = ActionButton(footer, "再測一次", async (s,e) => await RepeatTestAsync());
            fmtMotorCancel = ActionButton(footer, "取消", (s,e) => CancelIdentification());
            fmtMotorApply = ActionButton(footer, "套用交換", async (s,e) => await ApplyOutputsAsync(), Accent);
            feedback = Caption(footer, "", Muted);
            fmtMotorApply.Visible = fmtMotorCancel.Visible = fmtMotorRepeat.Visible = false;
            Resize += (s, e) => ArrangeMotorPage();
            ResumeLayout(false);
            ArrangeMotorPage();
        }

        private Surface Card() => new Surface { Parent = this, BackColor = CardColor, Border = true };

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Deactivate();
                fmtMotorAvailability.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
            if (disposing)
            {
                pageFont?.Dispose();
                boldFont?.Dispose();
                headingFont?.Dispose();
            }
        }
    }
}
