using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using MissionPlanner.FMT;

namespace MissionPlanner.GCSViews.ConfigurationView
{
    partial class ConfigMotorTest
    {
        private void SizeFonts(int pixels)
        {
            if (pixels == fontPixels) return;
            fontPixels = pixels;
            var previous = new[] { pageFont, boldFont, headingFont };
            pageFont = new Font("Microsoft JhengHei UI", pixels, FontStyle.Regular, GraphicsUnit.Pixel);
            boldFont = new Font(pageFont, FontStyle.Bold);
            headingFont = new Font(pageFont.FontFamily, pixels + 8, FontStyle.Bold, GraphicsUnit.Pixel);
            Font = pageFont;
            title.Font = headingFont;
            foreach (var card in new[] { testCard, spinCard, diagramCard, guideCard })
                foreach (Control child in card.Controls)
                    if (child.Name == "heading") child.Font = boldFont;
            fmtStopAllButton.Font = boldFont;
            foreach (var font in previous) font?.Dispose();
        }

        // Use the available client area, including after the setup navigation
        // changes width. Only a long motor list needs a vertical scrollbar.
        private void ArrangeMotorPage()
        {
            if (layingOut || IsDisposed || Disposing || ClientSize.Width < 80 || ClientSize.Height < 80) return;
            layingOut = true;
            SuspendLayout();
            try
            {
                int fullWidth = Math.Min(1280, ClientSize.Width);
                int height = Math.Min(850, ClientSize.Height);
                double scale = Math.Max(.65, Math.Min(fullWidth / 1100.0, height / 720.0));
                int Px(int size) => (int)Math.Round(size * scale);
                SizeFonts(Math.Max(12, Px(14)));
                // At high Windows scaling the setup pane can be under 500 logical
                // pixels tall. Keep commands and editors in view before subtitles.
                bool compact = height < 530;
                bool showSections = height >= 430;
                int gap = compact ? 4 : Px(12);
                int pad = compact ? 10 : Px(16);
                int edge = compact ? 10 : Px(24);
                int width = fullWidth - edge * 2;
                int left = (width - gap) * 57 / 100;
                int right = width - left - gap;
                int second = edge + left + gap;
                int top = gap;
                int titleWidth = compact ? 110 : Math.Min(left, Math.Max(Px(370), 316));
                title.SetBounds(edge, top, titleWidth, Math.Max(30, Px(34)));
                subtitle.Visible = !compact;
                subtitle.SetBounds(edge, title.Bottom, titleWidth, Math.Max(20, Px(24)));
                int headerBottom = compact ? title.Bottom : subtitle.Bottom;
                int enableWidth = Math.Max(120, Px(140));
                fmtMotorEnableWrites.SetBounds(edge + width - enableWidth, top + (compact ? 1 : gap), enableWidth, Math.Max(28, Px(35)));
                int statusRight = fmtMotorEnableWrites.Visible ? fmtMotorEnableWrites.Left - gap : edge + width;
                int statusX = title.Right + gap;
                fmtMotorLinkStatus.SetBounds(statusX, top, statusRight - statusX, headerBottom - top);
                warning.SetBounds(edge, headerBottom + gap, width, compact ? 28 : Math.Max(34, Px(43)));
                warningText.SetBounds(Px(44), 1, width - Px(54), warning.Height - 2);
                top = warning.Bottom + gap;
                int footHeight = compact ? 40 : Math.Max(45, Px(54));
                footer.SetBounds(edge, height - footHeight - gap, width, footHeight);
                int available = footer.Top - gap - top;
                int tableHeight = compact ? 22 : Math.Max(24, Px(32));
                int testHeight, spinHeight, testHeading, spinHeading;
                if (compact)
                {
                    // Reserve four complete Quad X rows. The two cards share
                    // five input lines, two headings and four vertical gaps.
                    testHeading = spinHeading = showSections ? 18 : 0;
                    int inputs = available - tableHeight - 4 * gap - testHeading - spinHeading - 4 * (fontPixels + 14);
                    int inputHeight = Math.Max(26, Math.Min(31, inputs / 5));
                    testHeight = testHeading + 3 * inputHeight + gap;
                    spinHeight = spinHeading + 2 * inputHeight + gap;
                }
                else
                {
                    testHeight = Math.Max(117, available * 32 / 100);
                    spinHeight = Math.Max(89, available * 25 / 100);
                    testHeading = (testHeight - gap) / 4;
                    spinHeading = (spinHeight - gap) / 3;
                }
                int line = (testHeight - gap - testHeading) / 3;
                int box = Px(124), actionWidth = Math.Max(72, Px(100));
                testCard.SetBounds(edge, top, left, testHeight);
                testTitle.Visible = spinTitle.Visible = showSections;
                testTitle.SetBounds(pad, gap / 2, left - pad * 2, testHeading);
                throttleText.SetBounds(pad, testTitle.Bottom, left - box - pad * 2, line);
                durationText.SetBounds(pad, throttleText.Bottom, throttleText.Width, line);
                bulkText.SetBounds(pad, durationText.Bottom, left - actionWidth * 2 - pad * 3, line);
                void Center(Control control, Control row, int offset, int w, int h) =>
                    control.SetBounds(offset, row.Top + (row.Height - h) / 2, w, h);
                Center(NUM_thr_percent, throttleText, left - pad - box, box, NUM_thr_percent.PreferredHeight);
                Center(NUM_duration, durationText, left - pad - box, box, NUM_duration.PreferredHeight);
                Center(fmtTestSequenceButton, bulkText, left - pad - actionWidth, actionWidth, line - 5);
                Center(fmtTestAllButton, bulkText, fmtTestSequenceButton.Left - gap / 2 - actionWidth, actionWidth, line - 5);

                spinCard.SetBounds(edge, top + available - spinHeight, left, spinHeight);
                line = (spinHeight - gap - spinHeading) / 2;
                spinTitle.SetBounds(pad, gap / 2, left - pad * 2, spinHeading);
                int writeWidth = Math.Max(52, Px(72));
                int valueX = left - pad - writeWidth - gap - box;
                armText.SetBounds(pad, spinTitle.Bottom, valueX - pad, line);
                minText.SetBounds(pad, armText.Bottom, armText.Width, line);
                Center(armValue, armText, valueX, box, armValue.PreferredHeight);
                Center(minValue, minText, valueX, box, minValue.PreferredHeight);
                Center(but_mot_spin_arm, armText, left - pad - writeWidth, writeWidth, line - 5);
                Center(but_mot_spin_min, minText, left - pad - writeWidth, writeWidth, line - 5);
                tableHeader.SetBounds(edge, testCard.Bottom + gap, left, tableHeight);
                fmtMotorRows.SetBounds(edge, tableHeader.Bottom, left, spinCard.Top - gap - tableHeader.Bottom);
                ResizeMotorRows();

                int guideHeight = Math.Max(64, Px(80));
                guideCard.SetBounds(second, top + available - guideHeight, right, guideHeight);
                guide.SetBounds(right - pad - actionWidth, (guideHeight - Px(34)) / 2, actionWidth, Px(34));
                guideTitle.SetBounds(pad, gap / 2, guide.Left - pad - gap, compact ? 22 : guideHeight / 2 - gap);
                guideText.SetBounds(pad, guideTitle.Bottom, guideTitle.Width, guideHeight - guideTitle.Bottom - 4);
                diagramCard.SetBounds(second, top, right, available - guideHeight - gap);
                frameTitle.SetBounds(pad, gap, right - pad * 2, Math.Max(20, Px(25)));
                fmtMotorHint.SetBounds(pad, frameTitle.Bottom, frameTitle.Width, Math.Max(36, Px(42)));
                fmtMotorHint.TextAlign = ContentAlignment.TopLeft;
                fmtMotorDiagram.SetBounds(gap, fmtMotorHint.Bottom, right - gap * 2,
                    diagramCard.Height - fmtMotorHint.Bottom - gap);

                int buttonHeight = Math.Max(30, Px(36));
                int y = (footHeight - buttonHeight) / 2;
                bool narrow = width < 600;
                fmtStopAllButton.SetBounds(0, 3, narrow ? 100 : Px(184), footHeight - 6);
                int x = fmtStopAllButton.Right + gap;
                void FooterButton(Control b, int size)
                {
                    int w = narrow ? (b == fmtMotorCancel ? 42 : 60) : Math.Max(55, Px(size));
                    b.SetBounds(x, y, w, buttonHeight);
                    if (b.Visible) x = b.Right + gap / 2;
                }
                FooterButton(fmtMotorRepeat, 98);
                FooterButton(fmtMotorCancel, 72);
                FooterButton(fmtMotorApply, 104);
                feedback.SetBounds(x + gap / 2, 0, width - x - gap / 2, footHeight);
            }
            finally
            {
                ResumeLayout(false);
                layingOut = false;
            }
        }

        private void AddFmtMotorRow(FmtMotorItem item)
        {
            var row = new Surface { Tag = item, BackColor = PageColor, Margin = Padding.Empty };
            row.Paint += (s,e) => DrawRow(e.Graphics, row, item);
            row.Click += (s,e) => SelectMotor(item.Order);
            var button = ActionButton(row, "測試", but_Click);
            button.Tag = item.Order;
            button.AccessibleName = $"{(char)('A' + item.Order - 1)} {item.DisplayName} {item.Position}";
            fmtMotorRows.Controls.Add(row);
        }

        private void ResizeMotorRows()
        {
            if (resizingRows || fmtMotorRows.IsDisposed || fmtMotorRows.Controls.Count == 0) return;
            resizingRows = true;
            fmtMotorRows.SuspendLayout();
            try
            {
                // Use the outer bounds so a scrollbar left over from the last
                // width cannot force both scrollbars to stay visible.
                int count = fmtMotorRows.Controls.Count;
                int h = Math.Max(fontPixels + 14, fmtMotorRows.Height / Math.Max(4, count));
                bool scroll = h * count > fmtMotorRows.Height;
                fmtMotorRows.AutoScroll = scroll;
                int w = fmtMotorRows.Width - (scroll ? SystemInformation.VerticalScrollBarWidth + 1 : 0);
                foreach (Control row in fmtMotorRows.Controls)
                {
                    row.Size = new Size(Math.Max(1, w), h);
                    row.Controls[0].SetBounds(w * 78 / 100, 2, w - w * 78 / 100 - 2, h - 5);
                }
                tableHeader.Invalidate();
            }
            finally
            {
                fmtMotorRows.ResumeLayout(true);
                resizingRows = false;
            }
        }

        private static void DrawSeparators(Graphics g, Control card, params int[] ys)
        {
            using (var pen = new Pen(EdgeColor))
                foreach (var y in ys) g.DrawLine(pen, 12, y, card.Width - 12, y);
        }

        private void PaintWarning(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var x = warningText.Left / 2;
            var y = warning.Height / 2;
            using (var pen = new Pen(Color.FromArgb(255, 126, 140), 1.7f) { LineJoin = LineJoin.Round })
            {
                g.DrawPolygon(pen, new[] { new Point(x, y - 9), new Point(x + 10, y + 8), new Point(x - 10, y + 8) });
                g.DrawLine(pen, x, y - 3, x, y + 2);
                g.DrawLine(pen, x, y + 4, x, y + 6);
            }
        }

        private void DrawRow(Graphics g, Control row, FmtMotorItem item)
        {
            int w = item == null && fmtMotorRows.Controls.Count != 0 ? fmtMotorRows.Controls[0].Width : row.Width;
            int h = row.Height;
            bool selected = item != null && item.Order == fmtMotorDiagram.SelectedOrder;
            var text = selected ? Color.White : item == null ? Muted : Ink;
            void Column(int start, int end, string value, bool bold = false)
            {
                var rect = new Rectangle(w * start / 100 + 3, 0, w * (end - start) / 100 - 3, h);
                TextRenderer.DrawText(g, value, bold ? boldFont : pageFont, rect, text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                    (w < 345 ? TextFormatFlags.NoPadding : TextFormatFlags.Default));
            }
            if (item == null)
            {
                Column(1, 26, "馬達"); Column(26, 43, "位置"); Column(43, 57, "旋向"); Column(57, 78, "輸出");
                Column(78, 100, tested == null ? "測試" : "哪顆轉動？");
                return;
            }
            Column(1, 8, ((char)('A' + item.Order - 1)).ToString(), true);
            Column(8, 26, item.DisplayName);
            Column(26, 43, item.Position);
            Column(43, 57, item.Rotation == "?" ? "—" : item.Rotation);
            Column(57, 78, item.OutputText);
            using (var pen = new Pen(EdgeColor)) g.DrawLine(pen, 0, h - 1, w, h - 1);
        }
    }
}
