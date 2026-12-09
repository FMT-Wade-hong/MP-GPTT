using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Controls;
using Can = DroneCAN.DroneCAN;

internal static class HudFuelHarness
{
    private const string FuelKey = "fuel_level_pct";
    private static readonly MAVLink.MavlinkParse Writer = new MAVLink.MavlinkParse();
    private static readonly Can Transmitter = new Can();
    private static byte nextTransfer;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Deliver(MAVLinkInterface link, MAVLink.MAVLINK_MSG_ID type, object data, byte sysid = 1)
    {
        var bytes = Writer.GenerateMAVLinkPacket20(type, data, false, sysid, 1);
        var field = typeof(MAVLinkInterface).GetField("_OnPacketReceived", BindingFlags.NonPublic | BindingFlags.Instance);
        var onPacket = (EventHandler<MAVLink.MAVLinkMessage>)field.GetValue(link);
        onPacket(link, new MAVLink.MAVLinkMessage(bytes));
    }

    private static void KeyValue(MAVLinkInterface link, byte node, string key, float value,
        byte bus = 0, bool fd = false, bool dropLast = false, bool corrupt = false, byte sysid = 1)
    {
        var text = Encoding.ASCII.GetBytes(key);
        var msg = new Can.uavcan_protocol_debug_KeyValue { value = value, key = text, key_len = (byte)text.Length };
        Transmitter.SourceNode = node;
        var frames = Transmitter.PackageMessage(0, 16, (byte)(nextTransfer++ & 31), msg, fd);
        for (int i = 0; i < frames.Count - (dropLast ? 1 : 0); i++)
        {
            var frame = frames[i];
            uint id = BitConverter.ToUInt32(frame.cf.packet_data, 0) | 0x80000000U;
            byte[] payload = frame.payload.packet_data;
            var data = new byte[fd ? 64 : 8];
            // CAN FD pads *before* the transfer tail to a valid DLC length.
            byte length = fd ? Can.dlcToDataLength(Can.dataLengthToDlc(payload.Length)) : (byte)payload.Length;
            Array.Copy(payload, data, payload.Length - 1);
            data[length - 1] = payload[payload.Length - 1];
            if (corrupt && i == 0) data[0] ^= 1;
            if (fd)
                Deliver(link, MAVLink.MAVLINK_MSG_ID.CANFD_FRAME, new MAVLink.mavlink_canfd_frame_t(id, 255, 190, bus, length, data), sysid);
            else
                Deliver(link, MAVLink.MAVLINK_MSG_ID.CAN_FRAME, new MAVLink.mavlink_can_frame_t(id, 255, 190, bus, length, data), sysid);
        }
    }

    private static void CheckTelemetry(MAVLinkInterface link, CurrentState state)
    {
        Require(float.IsNaN(state.fuel_percent), "No fuel source should be shown on startup");
        Deliver(link, MAVLink.MAVLINK_MSG_ID.SYS_STATUS, new MAVLink.mavlink_sys_status_t { battery_remaining = 75 });
        KeyValue(link, 43, "FUEL_LEVEL_PCT", 85);
        KeyValue(link, 0, FuelKey, 55);
        KeyValue(link, 43, FuelKey, -1);
        KeyValue(link, 43, FuelKey, 101);
        KeyValue(link, 43, FuelKey, float.NaN);
        KeyValue(link, 43, FuelKey, 50, sysid: 2);
        KeyValue(link, 43, FuelKey, 50, dropLast: true);
        KeyValue(link, 43, FuelKey, 50, corrupt: true);
        Require(float.IsNaN(state.fuel_percent), "Invalid, partial or unrelated telemetry activated fuel");

        KeyValue(link, 43, FuelKey, 0);
        Require(state.fuel_percent == 0, "Valid zero was hidden");
        link.lastlogread = link.lastlogread.AddMilliseconds(500);
        KeyValue(link, 72, FuelKey, 100);
        KeyValue(link, 43, FuelKey, 87, bus: 1);
        Require(state.fuel_percent == 0, "Conflicting source overwrote fresh fuel");
        KeyValue(link, 43, FuelKey, 47.5f);
        Require(state.fuel_percent == 47.5f, "The active source did not update");
        link.lastlogread = link.lastlogread.AddSeconds(4);
        Require(float.IsNaN(state.fuel_percent), "Expired fuel remained visible");
        KeyValue(link, 72, FuelKey, 100, bus: 1, fd: true);
        Require(state.fuel_percent == 100, "CAN FD source could not take over after expiry");
        var snapshot = (CurrentState)state.Clone();
        link.lastlogread = link.lastlogread.AddSeconds(-5);
        Require(float.IsNaN(state.fuel_percent), "Seeking to an earlier TLOG time retained future telemetry");
        Require(snapshot.fuel_percent == 100, "A previously captured HUD state changed with the replay");
        Console.WriteLine("PASS DroneCAN key, vehicle, bus, node selection, CRC, packet loss, CAN FD, expiry and replay seeking");
    }

    private static Bitmap Capture(HUD hud, Binding fuel)
    {
        fuel.ReadValue();
        Application.DoEvents();
        Thread.Sleep(55);
        hud.Refresh();
        return hud.GetSnapshot();
    }

    private static int Changed(Bitmap left, Bitmap right, Rectangle area)
    {
        int differences = 0;
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
                if (left.GetPixel(x, y) != right.GetPixel(x, y)) differences++;
        return differences;
    }

    private static void CheckLayout(MAVLinkInterface link, CurrentState state, Size size, string directory, bool openGl = false)
    {
        using (var form = new Form())
        using (var source = new BindingSource { DataSource = state })
        {
            var hud = new HUD {
                opengl = openGl, streamjpgenable = openGl, connected = true, airspeed = 18, groundspeed = 16,
                alt = 72, batterylevel = 22.7f, batteryremaining = 78, current = 3.4f,
                altunit = "m", speedunit = "m/s", distunit = "m", gpsfix = 3,
                prearmstatus = true, mode = "LOITER", heading = 90, targetheading = 90,
                batteryon2 = false, SixteenXNine = (size.Width * 9 == size.Height * 16), Dock = DockStyle.Fill
            };
            form.ClientSize = size;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-30000, -30000);
            form.ShowInTaskbar = false;
            form.Controls.Add(hud);
            var fuel = hud.DataBindings.Add("fuelPercent", source, "fuel_percent", true, DataSourceUpdateMode.Never);
            form.Show();
            Application.DoEvents();
            if (openGl && !hud.opengl)
            {
                Console.WriteLine("SKIP OpenGL: the local driver could not initialize the HUD context");
                return;
            }
            string prefix = openGl ? "hud-fuel-gl-" : "hud-fuel-";
            int tapeBottom = size.Height * 3 / 4;
            int batteryTop = (int)(size.Height - 6 - 3 * (size.Height / 28) * 1.3f);
            var strip = Rectangle.FromLTRB(0, tapeBottom, size.Width / 5 + 15, batteryTop);
            var leftHud = new Rectangle(0, 0, strip.Width, size.Height);

            using (var absent = Capture(hud, fuel))
            {
                Require(absent.Size == size, "Snapshot size " + absent.Size + " differs from " + size);
                if (size.Width == 480) absent.Save(Path.Combine(directory, prefix + "hidden.png"), ImageFormat.Png);
                Bitmap previous = null;
                try
                {
                    foreach (int percent in new[] { 0, 50, 100 })
                    {
                        KeyValue(link, 43, FuelKey, percent);
                        using (var picture = Capture(hud, fuel))
                        {
                            Require(hud.fuelPercent == percent, "WinForms binding lost " + percent + "%");
                            int inStrip = Changed(absent, picture, strip);
                            Require(inStrip > 40, "Fuel gauge missing at " + size + " / " + percent + "%");
                            Require(Changed(absent, picture, leftHud) == inStrip, "Fuel overlaps airspeed or battery at " + size);
                            if (previous != null)
                            {
                                int gaugeRight = Math.Min(3 + (int)(34 * ((size.Width / 8f + 13) / 75)), strip.Right);
                                var dial = Rectangle.FromLTRB(0, strip.Top, gaugeRight, strip.Bottom);
                                var digits = Rectangle.FromLTRB(gaugeRight, strip.Top, strip.Right, strip.Bottom);
                                Require(Changed(previous, picture, dial) > 2, "Needle did not move at " + size);
                                Require(Changed(previous, picture, digits) > 4, "Percentage did not change at " + size);
                            }
                            if (size.Width == 480)
                                picture.Save(Path.Combine(directory, prefix + percent + ".png"), ImageFormat.Png);
                            previous?.Dispose();
                            previous = (Bitmap)picture.Clone();
                        }
                    }
                }
                finally { previous?.Dispose(); }
                link.lastlogread = link.lastlogread.AddSeconds(4);
                using (var expired = Capture(hud, fuel))
                    Require(float.IsNaN(hud.fuelPercent) && Changed(absent, expired, strip) == 0,
                        "Stale gauge was not fully erased at " + size);
            }
            Require(!openGl || hud.opengl, "OpenGL fell back to GDI during fuel rendering");
            Console.WriteLine("PASS WinForms " + (openGl ? "OpenGL " : "GDI ") + size.Width + "x" + size.Height + " empty/half/full/hidden, AS and battery spacing");
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            using (var link = new MAVLinkInterface(new MemoryStream()) {
                sysidcurrent = 1, compidcurrent = 1, lastlogread = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)
            })
            {
                var state = link.MAV.cs;
                CheckTelemetry(link, state);
                foreach (var size in new[] { new Size(320, 240), new Size(480, 360), new Size(704, 396) })
                    CheckLayout(link, state, size, args[0]);
                CheckLayout(link, state, new Size(480, 360), args[0], true);
                link.logreadmode = false;
                var stream = new CommsInjection();
                link.BaseStream = stream;
                KeyValue(link, 9, FuelKey, 21);
                Require(state.fuel_percent == 21, "Live connection did not receive fuel");
                stream.Close();
                Require(float.IsNaN(state.fuel_percent), "Disconnected vehicle retained its fuel value");
                Console.WriteLine("PASS live connection and immediate disconnect");
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
