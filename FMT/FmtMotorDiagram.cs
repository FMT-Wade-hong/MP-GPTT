using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MissionPlanner.FMT
{
    // The view reports the test order only. All command and output decisions belong to the page.
    internal sealed class FmtMotorDiagram : Control
    {
        private static readonly Color Orange = Color.FromArgb(255, 155, 31);
        private static readonly Color Silver = Color.FromArgb(167, 173, 181);
        private readonly List<Rotor> rotors = new List<Rotor>();
        private PointF origin;
        private float radius;
        private int selected, hover;
        private bool grid, hFrame;

        private sealed class Rotor
        {
            internal FmtMotorItem Item;
            internal PointF Location;
            internal PointF Hub;
        }

        internal event Action<int> MotorClicked;
        internal int SelectedOrder
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                Invalidate();
            }
        }

        internal FmtMotorDiagram()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(41, 43, 46);
            AccessibleName = "馬達位置與旋向";
            TabStop = false;
        }

        internal void SetMotors(IReadOnlyList<FmtMotorItem> motors, int frameClass, int frameType)
        {
            rotors.Clear();
            if (motors != null)
                foreach (var motor in motors.OrderBy(m => m.Order))
                    rotors.Add(new Rotor { Item = motor });
            hFrame = frameType == 3 && frameClass >= 1 && frameClass <= 4;
            hover = 0;
            Cursor = Cursors.Default;
            Arrange();
            Invalidate();
        }

        internal Point GetMotorCenter(int order)
        {
            var rotor = rotors.Find(r => r.Item.Order == order);
            return rotor == null ? Point.Empty : Point.Round(rotor.Location);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange();
        }

        private static float Distance(PointF a, PointF b)
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        private void Arrange()
        {
            if (rotors == null || rotors.Count == 0) return;
            float width = ClientSize.Width, height = ClientSize.Height;
            grid = rotors.Any(r => !r.Item.HasPosition || float.IsNaN(r.Item.X) || float.IsNaN(r.Item.Y) ||
                float.IsInfinity(r.Item.X) || float.IsInfinity(r.Item.Y)) ||
                rotors.All(r => r.Item.X == rotors[0].Item.X && r.Item.Y == rotors[0].Item.Y);
            if (grid)
            {
                // The test order alone does not describe the physical position of a motor.
                int columns = 1;
                float cell = 0;
                for (int n = 1; n <= rotors.Count; n++)
                {
                    var fit = Math.Min(width / n, Math.Max(1, height - 28) / ((rotors.Count + n - 1) / n));
                    if (fit <= cell) continue;
                    cell = fit;
                    columns = n;
                }
                int rows = (rotors.Count + columns - 1) / columns;
                radius = cell * .32f;
                for (int i = 0; i < rotors.Count; i++)
                    rotors[i].Location = new PointF(width / 2 + (i % columns - (columns - 1) / 2f) * cell,
                        height / 2 + 12 + (i / columns - (rows - 1) / 2f) * cell);
                return;
            }

            // Keep the documented front/right axes. Split coaxial motors tangentially
            // around their shared attachment point, without inferring top/bottom order.
            var groups = rotors.GroupBy(r => new PointF(r.Item.X, r.Item.Y)).ToList();
            foreach (var group in groups)
            {
                var hub = group.Key;
                float arm = Distance(PointF.Empty, hub);
                int count = group.Count(), index = 0;
                float gap = Math.Min(arm * .72f, groups.Where(g => g != group)
                    .Select(g => Distance(g.Key, hub)).DefaultIfEmpty(arm).Min() * .51f);
                foreach (var rotor in group)
                {
                    float offset = (index++ - (count - 1) / 2f) * gap;
                    rotor.Hub = hub;
                    rotor.Location = arm > 0
                        ? new PointF(hub.X - offset * hub.Y / arm, hub.Y + offset * hub.X / arm)
                        : hub;
                }
            }

            var span = Math.Max(rotors.Max(r => Math.Abs(r.Item.X)), rotors.Max(r => Math.Abs(r.Item.Y)));
            radius = span * .51f;
            foreach (var a in rotors)
                foreach (var b in rotors)
                    if (a != b) radius = Math.Min(radius, Distance(a.Location, b.Location) * .352f);

            float x0 = Math.Min(0, rotors.Min(r => r.Location.X)), x1 = Math.Max(0, rotors.Max(r => r.Location.X));
            float y0 = Math.Min(0, rotors.Min(r => r.Location.Y)), y1 = Math.Max(0, rotors.Max(r => r.Location.Y));
            float scale = Math.Min(width / (x1 - x0 + 2.84f * radius), height / (y1 - y0 + 2.84f * radius));
            origin = new PointF((width - (x0 + x1) * scale) / 2, (height - (y0 + y1) * scale) / 2);
            radius *= scale;
            foreach (var r in rotors)
            {
                r.Location = new PointF(origin.X + scale * r.Location.X, origin.Y + scale * r.Location.Y);
                r.Hub = new PointF(origin.X + scale * r.Hub.X, origin.Y + scale * r.Hub.Y);
            }
        }

        private RectangleF ServoBounds(PointF p) =>
            new RectangleF(p.X - 2.6f * radius, p.Y - .65f * radius, 5.2f * radius, 1.3f * radius);

        private int Hit(Point point)
        {
            if (radius >= 6)
                foreach (var rotor in rotors)
                    if (rotor.Item.IsYawServo ? ServoBounds(rotor.Location).Contains(point) :
                        Distance(point, rotor.Location) <= radius * 1.1f) return rotor.Item.Order;
            return 0;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = Hit(e.Location);
            if (next == hover) return;
            hover = next;
            Cursor = hover == 0 ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = 0;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (!Enabled || e.Button != MouseButtons.Left || e.Clicks != 1) return;
            var order = Hit(e.Location);
            if (order > 0) MotorClicked?.Invoke(order);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            if (rotors.Count == 0 || radius < 6)
            {
                TextRenderer.DrawText(g, rotors.Count == 0 ? "尚無馬達配置資料" : "請在清單中選擇馬達",
                    Font, ClientRectangle, Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            if (grid)
                TextRenderer.DrawText(g, "位置未知，依測試順序排列", Font,
                    new Rectangle(0, 0, Width, 24), Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            else
                DrawFrame(g);
            using (var number = new Font("Segoe UI", Math.Max(9, Math.Min(24, radius * .32f)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var order = new Font("Segoe UI", Math.Max(9, Math.Min(24, radius * .31f)), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var turn = new Font("Segoe UI", Math.Max(8, Math.Min(20, radius * .247f)), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var align = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                foreach (var rotor in rotors) DrawMotor(g, rotor, number, order, turn, align);
        }

        private void DrawFrame(Graphics g)
        {
            using (var arm = new Pen(Color.FromArgb(103, 108, 115), Math.Max(2, radius * .103f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                foreach (var rotor in rotors)
                {
                    var joint = hFrame ? new PointF(rotor.Hub.X, origin.Y) : origin;
                    g.DrawLine(arm, origin, joint);
                    g.DrawLine(arm, joint, rotor.Hub);
                    if (rotor.Location != rotor.Hub) g.DrawLine(arm, rotor.Hub, rotor.Location);
                }
            }
            if (rotors.Any(r => r.Location == origin)) return;
            float x = origin.X, y = origin.Y, s = radius * .43f;
            var hull = new[] { new PointF(x, y - 1.65f * s), new PointF(x + s, y - .78f * s),
                new PointF(x + s, y + 1.16f * s), new PointF(x + .73f * s, y + 1.44f * s),
                new PointF(x - .73f * s, y + 1.44f * s), new PointF(x - s, y + 1.16f * s),
                new PointF(x - s, y - .78f * s) };
            using (var fill = new SolidBrush(Color.FromArgb(63, 67, 72)))
            using (var stroke = new Pen(Color.FromArgb(137, 143, 150), Math.Max(1, s * .075f)))
            {
                g.FillPolygon(fill, hull);
                g.DrawPolygon(stroke, hull);
                g.FillPolygon(Brushes.WhiteSmoke, new[] {new PointF(x, y - s), new PointF(x + .54f * s, y + .32f * s),
                    new PointF(x, y + .05f * s), new PointF(x - .54f * s, y + .32f * s)});
            }
        }

        private void DrawMotor(Graphics g, Rotor rotor, Font number, Font order, Font turn, StringFormat align)
        {
            var item = rotor.Item;
            bool active = item.Order == selected, highlight = item.Order == hover;
            var color = active ? Orange : highlight ? Color.WhiteSmoke : Silver;
            var p = rotor.Location;
            float r = radius, x = p.X, y = p.Y;
            int direction = item.Rotation == "CW" ? 1 : item.Rotation == "CCW" ? -1 : 0;
            int side = grid || p.Y <= origin.Y ? -1 : 1;
            var ring = new RectangleF(x - r, y - r, r * 2, r * 2);
            using (var background = new SolidBrush(BackColor))
            using (var tint = new SolidBrush(Color.FromArgb(active ? 52 : highlight ? 28 : 0, color)))
            using (var center = new SolidBrush(active ? Orange : Color.FromArgb(75, 80, 86)))
            using (var pen = new Pen(color, Math.Max(1.4f, r * .044f)))
            using (var accent = new SolidBrush(color))
            {
                if (item.IsYawServo)
                {
                    var bounds = ServoBounds(p);
                    g.FillRectangle(background, bounds);
                    g.FillRectangle(tint, bounds);
                    g.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width, bounds.Height);
                    var label = ((char)('A' + item.Order - 1)) + "  " + item.DisplayName;
                    if (g.MeasureString(label, order).Width > bounds.Width)
                        label = ((char)('A' + item.Order - 1)) + " 舵機";
                    g.DrawString(label, order, accent, p, align);
                    return;
                }
                g.FillEllipse(background, ring);
                g.FillEllipse(tint, ring);
                if (direction == 0)
                {
                    pen.DashStyle = DashStyle.Dash;
                    g.DrawEllipse(pen, ring);
                }
                else
                {
                    for (int i = 0; i < 2; i++)
                    {
                        float angle = 180 * i;
                        g.DrawArc(pen, ring, angle + direction * 8, direction * 162);
                        var dx = i == 0 ? r : -r;
                        var dy = direction * dx;
                        g.FillPolygon(accent, new[] { new PointF(x + dx, y + .022f * dy),
                            new PointF(x + 1.085f * dx, y - .17f * dy), new PointF(x + .89f * dx, y - .17f * dy) });
                    }
                }
                float disc = Math.Max(r * .335f, number.Size * (item.Number > 9 ? .84f : .72f));
                g.FillEllipse(center, x - disc, y - disc, disc * 2, disc * 2);
                g.DrawString(item.Number.ToString(), number, Brushes.White, p, align);
                float letterX = x + (!grid && x < origin.X ? -1 : 1) * r * .99f;
                g.DrawString(((char)('A' + item.Order - 1)).ToString(), order,
                    active ? accent : Brushes.WhiteSmoke, letterX, y + side * r * .92f, align);
                if (r >= 13)
                {
                    var text = direction == 0 ? "?" : item.Rotation;
                    var size = g.MeasureString(text, turn);
                    var top = y + side * r;
                    g.FillRectangle(background, x - size.Width / 2, top - size.Height / 2, size.Width, size.Height);
                    g.DrawString(text, turn, accent, x, top, align);
                }
            }
        }
    }
}
