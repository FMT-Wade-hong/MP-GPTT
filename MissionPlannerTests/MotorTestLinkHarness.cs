using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.GCSViews.ConfigurationView;
using MissionPlanner.Utilities;

internal static class MotorTestLinkHarness
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type Page = typeof(ConfigMotorTest);
    private static readonly ConcurrentQueue<byte[]> Packets = new ConcurrentQueue<byte[]>();
    private static string dialog;

    private static void Check(bool valid, string reason)
    {
        if (dialog != null) throw new Exception("Unexpected dialog: " + dialog);
        if (!valid) throw new Exception(reason);
    }

    private static void SetAuthority(int active)
    {
        // Process-local fixtures only. Do not claim a station file or open a UDP listener.
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var identity = Page.Assembly.GetType("MissionPlanner.FMT.FmtRelayStationIdentity", true);
        identity.GetField("initialized", flags).SetValue(null, true);
        identity.GetField("stationNumber", flags).SetValue(null, 1);
        var relay = Page.Assembly.GetType("MissionPlanner.FMT.FmtRelayControlService", true);
        relay.GetField("stopping", flags).SetValue(null, true);
        relay.GetField("listenerStation", flags).SetValue(null, 1);
        relay.GetField("activeStation", flags).SetValue(null, active);
    }

    private static MAVLinkInterface Vehicle(string port)
    {
        var wire = new CommsInjection { PortName = port };
        var link = new MAVLinkInterface { BaseStream = wire, sysidcurrent = 17, compidcurrent = 1 };
        link.MAV.aptype = MAVLink.MAV_TYPE.GROUND_ROVER;
        link.MAV.apname = MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA;
        wire.WriteCallback += (sender, bytes) =>
        {
            var packet = bytes.ToArray();
            Packets.Enqueue(packet);
            using (var input = new MemoryStream(packet))
            {
                var cmd = new MAVLink.MavlinkParse().ReadPacket(input).ToStructure<MAVLink.mavlink_command_long_t>();
                if (cmd.command == (ushort)MAVLink.MAV_CMD.GET_HOME_POSITION)
                {
                    // Withhold HOME until after the next motor click.
                    return;
                }
            }
            // doCommandAsync reads this reply from the injected stream itself.
            wire.AppendBuffer(new MAVLink.MavlinkParse().GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.COMMAND_ACK,
                new MAVLink.mavlink_command_ack_t { command = (ushort)MAVLink.MAV_CMD.DO_MOTOR_TEST,
                    result = (byte)MAVLink.MAV_RESULT.ACCEPTED }, false, 17, 1));
        };
        return link;
    }

    private static void PumpUntil(Func<bool> complete)
    {
        var timer = Stopwatch.StartNew();
        while (!complete())
        {
            Application.DoEvents();
            Check(timer.ElapsedMilliseconds < 4000, "Timed out waiting for the test page");
            Thread.Sleep(5);
        }
    }

    private static void Test(ConfigMotorTest page, MAVLinkInterface link, MAVLinkInterface second)
    {
        var label = (Label)Page.GetField("fmtMotorLinkStatus", Hidden).GetValue(page);
        var enable = (Button)Page.GetField("fmtMotorEnableWrites", Hidden).GetValue(page);
        Action refresh = () => Page.GetMethod("UpdateFmtMotorButtons", Hidden).Invoke(page, null);
        Action unlock = () => Page.GetMethod("EnableFmtMotorWrites", Hidden).Invoke(page, new object[] { enable, EventArgs.Empty });
        Action<string> status = expected =>
        {
            refresh();
            Check(label.Text.Contains(expected) && label.Text.Contains("唯讀") == (expected == "唯讀"),
                "Expected " + expected + ", got " + label.Text);
        };
        Action blockedClick = () =>
        {
            var task = (Task)Page.GetMethod("RunMotorTestAsync", Hidden).Invoke(page, new object[] { "single", 1 });
            PumpUntil(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
            Check(Packets.IsEmpty, "Blocked click sent a command");
        };

        link.ReadOnly = true;
        status("唯讀");
        Check(enable.Visible && enable.Enabled, "Read-only action unavailable");
        foreach (var width in new[] { 768, 1024, 1366, 768 })
        {
            page.Width = width;
            page.Height = 560;
            page.PerformLayout();
            Application.DoEvents();
            var duration = (NumericUpDown)Page.GetField("NUM_duration", Hidden).GetValue(page);
            var sequence = (Button)Page.GetField("fmtTestSequenceButton", Hidden).GetValue(page);
            var panel = (FlowLayoutPanel)Page.GetField("fmtMotorRows", Hidden).GetValue(page);
            Check(!panel.HorizontalScroll.Visible && duration.Width >= 48 && duration.Value == 2 &&
                sequence.Right <= sequence.Parent.ClientSize.Width &&
                label.Right <= enable.Left && enable.Right <= enable.Parent.ClientSize.Width,
                "A motor control or the current status was clipped at " + width);
        }
        blockedClick();
        Check(link.ReadOnly, "Motor click changed the read-only setting");
        second.ReadOnly = true;
        MainV2.comPort = second;
        unlock();
        Check(link.ReadOnly && second.ReadOnly, "Stale action changed a different link");
        MainV2.comPort = link;
        status("唯讀");
        link.sysidcurrent = 18;
        unlock();
        Check(link.ReadOnly, "Stale action changed another target");
        link.sysidcurrent = 17;
        status("唯讀");
        enable.PerformClick();
        Check(!link.ReadOnly && second.ReadOnly && Packets.IsEmpty, "Write enable must affect only the displayed link");

        link.logreadmode = true;
        status("回放");
        blockedClick();
        link.logreadmode = false;
        link.BaseStream.Close();
        status("未連線");
        blockedClick();
        link.BaseStream.Open();
        SetAuthority(2);
        status("控制權");
        blockedClick();
        SetAuthority(1);
        foreach (var field in new[] { "activeParamDownloads", "activeLogDownloads" })
        {
            var count = typeof(MAVLinkInterface).GetField(field, Hidden);
            count.SetValue(link, 1);
            status(field == "activeParamDownloads" ? "參數" : "LOG");
            blockedClick();
            count.SetValue(link, 0);
        }
        link.giveComport = true;
        status("通訊");
        blockedClick();
        Check(link.giveComport, "Motor click released another operation's port");
        link.giveComport = false;
        var recovery = Stopwatch.StartNew();
        PumpUntil(() => recovery.ElapsedMilliseconds > 400);
        Check(Packets.IsEmpty, "Restoring access replayed a previous click");
        Console.WriteLine("PASS: seven distinct link states, stale action isolation, no popups or queued starts");

        var rows = (FlowLayoutPanel)Page.GetField("fmtMotorRows", Hidden).GetValue(page);
        var button = rows.Controls[0].Controls.OfType<Button>().Single();
        button.PerformClick();
        PumpUntil(() => !Packets.IsEmpty && button.Enabled && !link.giveComport);
        Check(Packets.Count == 1, "Expected exactly one motor-test packet");
        MAVLink.MAVLinkMessage message;
        using (var input = new MemoryStream(Packets.Single())) message = new MAVLink.MavlinkParse().ReadPacket(input);
        Check(message != null && message.msgid == (uint)MAVLink.MAVLINK_MSG_ID.COMMAND_LONG, "Unexpected packet");
        var request = message.ToStructure<MAVLink.mavlink_command_long_t>();
        Check(request.command == (ushort)MAVLink.MAV_CMD.DO_MOTOR_TEST && request.target_system == 17 &&
            request.target_component == 1 && request.param1 == 1 && request.param2 == 0 && request.param3 == 5 &&
            request.param4 == 2 && request.param5 == 0, "Wrong single-motor request");
        Console.WriteLine("PASS: first button sent one DO_MOTOR_TEST to simulated 17/1, ACK received and controls restored");

        var home = Page.GetMethod("TryRequestMotorTestHome", BindingFlags.NonPublic | BindingFlags.Static);
        Func<MAVLinkInterface, bool> requestHome = port =>
            (bool)home.Invoke(null, new object[] { port, port.MAV });
        Check(!requestHome(second) && Packets.Count == 1, "Unrelated vehicle took the motor-test path");
        Check(requestHome(link) && !link.giveComport && Packets.Count == 2, "Home lookup took exclusive access");
        using (var input = new MemoryStream(Packets.Last())) message = new MAVLink.MavlinkParse().ReadPacket(input);
        var query = message.ToStructure<MAVLink.mavlink_command_long_t>();
        Check(query.command == (ushort)MAVLink.MAV_CMD.GET_HOME_POSITION && query.target_system == 17 &&
            query.target_component == 1 && !requestHome(link), "Home query was duplicated or sent to the wrong target");
        button.PerformClick();
        PumpUntil(() => Packets.Count == 3 && button.Enabled && !link.giveComport);
        ((CommsInjection)link.BaseStream).AppendBuffer(new MAVLink.MavlinkParse().GenerateMAVLinkPacket20(
            MAVLink.MAVLINK_MSG_ID.HOME_POSITION, new MAVLink.mavlink_home_position_t
            { latitude = 240000000, longitude = 1210000000, altitude = 123000 }, false, 17, 1));
        var read = link.readPacketAsync();
        PumpUntil(() => read.IsCompleted);
        Check(read.GetAwaiter().GetResult().msgid == (uint)MAVLink.MAVLINK_MSG_ID.HOME_POSITION &&
            link.MAV.cs.HomeLocation.Lat == 24 && link.MAV.cs.HomeLocation.Lng == 121 &&
            link.MAV.cs.HomeLocation.Alt == 123, "Delayed HOME was not applied by the normal reader");
        Console.WriteLine("PASS: motor-test HOME read was nonexclusive, another click worked, late HOME updated the correct vehicle");
        link.giveComport = true;
        Check(requestHome(link) && link.giveComport && Packets.Count == 3, "Busy HOME probe took over the port");
        link.giveComport = false;
        link.sysidcurrent = 21;
        refresh();
        Check(page.Enabled && rows.Controls.Count == 0, "Missing frame left stale motors on the new vehicle");
        link.MAV.aptype = MAVLink.MAV_TYPE.SURFACE_BOAT;
        refresh();
        Check(rows.Controls.Count == 4 && Packets.Count == 3, "Late frame data did not restore the controls passively");
        Console.WriteLine("PASS: narrow layout, busy HOME isolation, passive recovery after target switch");
    }

    [STAThread]
    private static int Main()
    {
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Settings.CustomUserDataDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "motor-link-profile");
            CustomMessageBox.ShowEvent += (text, title, buttons, icon, yes, no) =>
            {
                dialog = title + " " + text;
                return CustomMessageBox.DialogResult.Cancel;
            };
            SetAuthority(1);
            ThemeManager.thmColor = new ThemeColorTable();
            ThemeManager.thmColor.InitColors();
            ThemeManager.thmColor.SetTheme();
            ThemeManager.LoadTheme("FMT-SkyBlue.mpsystheme");
            using (var link = Vehicle("COM501"))
            using (var second = Vehicle("COM502"))
            {
                MainV2.comPort = link;
                using (var page = new ConfigMotorTest())
                {
                    page.CreateControl();
                    page.Activate();
                    try { Test(page, link, second); }
                    finally { page.Deactivate(); }
                }
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
