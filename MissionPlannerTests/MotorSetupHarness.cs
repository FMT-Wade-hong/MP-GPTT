using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.ArduPilot;
using MissionPlanner.Comms;
using MissionPlanner.GCSViews.ConfigurationView;
using MissionPlanner.Utilities;

internal static class MotorSetupHarness
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly ConcurrentQueue<string> Traffic = new ConcurrentQueue<string>();
    private static readonly string DirectoryPath = AppDomain.CurrentDomain.BaseDirectory;
    private static string dialog;
    private static volatile bool delayNextReply;
    private static volatile Action pendingReply;
    private static bool expectInterruptedSwap;
    private static CustomMessageBox.DialogResult? batchAnswer;
    private static bool changingStream;

    private static void Check(bool ok, string reason)
    {
        if (dialog != null) throw new Exception("Unexpected dialog: " + dialog);
        if (!ok) throw new Exception(reason + " [wire: " + string.Join(", ", Traffic) + "]");
    }

    private static T Field<T>(ConfigMotorTest page, string name) =>
        (T)typeof(ConfigMotorTest).GetField(name, Members).GetValue(page);

    private static T Prop<T>(object item, string name) =>
        (T)item.GetType().GetProperty(name, Members).GetValue(item);

    private static void Until(Func<bool> complete, string message)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            Check(elapsed.ElapsedMilliseconds < 6000, message);
            if (complete()) return;
            Thread.Sleep(5);
        } while (true);
    }

    private static void Isolate()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls = true;
        Settings.CustomUserDataDirectory = Path.Combine(DirectoryPath, "motor-setup-profile");
        CustomMessageBox.ShowEvent += (text, title, buttons, icon, yes, no) =>
        {
            if (batchAnswer.HasValue && title == "FMT 馬達安全確認" && buttons == CustomMessageBox.MessageBoxButtons.YesNo)
            {
                var answer = batchAnswer.Value;
                batchAnswer = null;
                return answer;
            }
            if (changingStream && title == "馬達測試" &&
                (text.Contains("取消") || text.Contains("切換") || text.Contains("Connection changed")))
                return CustomMessageBox.DialogResult.OK;
            if (expectInterruptedSwap && title.Contains("馬達輸出交換未完成") &&
                text.Contains("SERVO1_FUNCTION 未確認") && text.Contains("SERVO4_FUNCTION 尚未送出"))
                expectInterruptedSwap = false;
            else dialog = title + " " + text;
            return CustomMessageBox.DialogResult.Cancel;
        };
        // Use the bundled definitions and an in-process authority fixture. Never claim a real station.
        ParameterMetaDataRepository.VehicleTypeResolver = family => "Copter4.7.3";
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var app = typeof(ConfigMotorTest).Assembly;
        var identity = app.GetType("MissionPlanner.FMT.FmtRelayStationIdentity", true);
        identity.GetField("initialized", flags).SetValue(null, true);
        identity.GetField("stationNumber", flags).SetValue(null, 1);
        var relay = app.GetType("MissionPlanner.FMT.FmtRelayControlService", true);
        relay.GetField("stopping", flags).SetValue(null, true);
        relay.GetField("listenerStation", flags).SetValue(null, 1);
        relay.GetField("activeStation", flags).SetValue(null, 1);
        ThemeManager.thmColor = new ThemeColorTable();
        ThemeManager.thmColor.InitColors();
        ThemeManager.thmColor.SetTheme();
        ThemeManager.LoadTheme("FMT-SkyBlue.mpsystheme");
    }

    private static MAVLink.MAVLinkParam Parameter(string name, float value, MAVLink.MAV_PARAM_TYPE type) =>
        new MAVLink.MAVLinkParam(name, BitConverter.GetBytes(value), MAVLink.MAV_PARAM_TYPE.REAL32, type);

    private static MAVLinkInterface Quad(string port = "COM501")
    {
        var wire = new CommsInjection { PortName = port };
        var link = new MAVLinkInterface { BaseStream = wire, sysidcurrent = 17, compidcurrent = 1 };
        var mav = link.MAV;
        mav.apname = MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA;
        mav.aptype = MAVLink.MAV_TYPE.QUADROTOR;
        mav.cs.firmware = Firmwares.ArduCopter2;
        mav.VersionString = "ArduCopter V4.7.3";
        void Param(string name, float value, MAVLink.MAV_PARAM_TYPE type)
        {
            mav.param[name] = Parameter(name, value, type);
            mav.param_types[name] = type;
        }
        Param("FRAME_CLASS", 1, MAVLink.MAV_PARAM_TYPE.INT8);
        Param("FRAME_TYPE", 1, MAVLink.MAV_PARAM_TYPE.INT8);
        Param("SERVO1_FUNCTION", 36, MAVLink.MAV_PARAM_TYPE.INT16);
        Param("SERVO2_FUNCTION", 34, MAVLink.MAV_PARAM_TYPE.INT16);
        Param("SERVO3_FUNCTION", 35, MAVLink.MAV_PARAM_TYPE.INT16);
        Param("SERVO4_FUNCTION", 33, MAVLink.MAV_PARAM_TYPE.INT16);
        Param("MOT_SPIN_ARM", 0.20f, MAVLink.MAV_PARAM_TYPE.REAL32);
        Param("MOT_SPIN_MIN", 0.25f, MAVLink.MAV_PARAM_TYPE.REAL32);
        mav.param.TotalReported = mav.param.Count;
        var parser = new MAVLink.MavlinkParse();
        wire.WriteCallback += (sender, data) =>
        {
            MAVLink.MAVLinkMessage message;
            using (var input = new MemoryStream(data.ToArray())) message = parser.ReadPacket(input);
            Check(message != null, "Invalid MAVLink frame");
            if (message.msgid == (uint)MAVLink.MAVLINK_MSG_ID.COMMAND_LONG)
            {
                var cmd = message.ToStructure<MAVLink.mavlink_command_long_t>();
                bool stop = cmd.param3 == 0 && cmd.param4 == 0 && cmd.param5 == 0;
                bool sequence = cmd.param1 == 1 && cmd.param5 == 4;
                Check(cmd.target_system == 17 && cmd.target_component == 1 &&
                    cmd.command == (ushort)MAVLink.MAV_CMD.DO_MOTOR_TEST && cmd.param2 == 0 &&
                    cmd.param1 >= 1 && cmd.param1 <= 4 && cmd.param1 == (int)cmd.param1 &&
                    cmd.param6 == 0 && cmd.param7 == 0 &&
                    (stop || cmd.param3 == 5 && cmd.param4 == 2 && (cmd.param5 == 0 || sequence)),
                    "Unexpected motor command");
                Traffic.Enqueue(stop ? "STOP" + cmd.param1 : sequence ? "SEQ4" : ((char)('A' + (int)cmd.param1 - 1)).ToString());
                wire.AppendBuffer(parser.GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.COMMAND_ACK,
                    new MAVLink.mavlink_command_ack_t { command = cmd.command, result = (byte)MAVLink.MAV_RESULT.ACCEPTED },
                    false, 17, 1));
                return;
            }
            Check(message.msgid == (uint)MAVLink.MAVLINK_MSG_ID.PARAM_SET, "Unexpected packet " + message.msgid);
            var set = message.ToStructure<MAVLink.mavlink_param_set_t>();
            var name = Encoding.ASCII.GetString(set.param_id).TrimEnd('\0');
            Check(set.target_system == 17 && set.target_component == 1 &&
                mav.param_types.TryGetValue(name, out var type) && set.param_type == (byte)type,
                "Wrong parameter write destination or type for " + name);
            Traffic.Enqueue(name + "=" + set.param_value.ToString("R", CultureInfo.InvariantCulture));
            void Reply() => wire.AppendBuffer(parser.GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.PARAM_VALUE,
                new MAVLink.mavlink_param_value_t { param_id = set.param_id, param_type = set.param_type,
                    param_count = (ushort)mav.param.Count, param_index = ushort.MaxValue, param_value = set.param_value },
                false, 17, 1));
            if (delayNextReply)
            {
                delayNextReply = false;
                pendingReply = Reply;
            }
            else Reply();
        };
        return link;
    }

    private static void Mapping(ConfigMotorTest page, params int[] outputs)
    {
        var motors = Field<IEnumerable>(page, "fmtMotors").Cast<object>().ToArray();
        Check(motors.Length == 4, "Quad X must have four motors");
        int[] numbers = { 1, 4, 2, 3 };
        string[] directions = { "CCW", "CW", "CCW", "CW" };
        string[] positions = { "右前", "右後", "左後", "左前" };
        for (int i = 0; i < motors.Length; i++)
        {
            var m = motors[i];
            Check(Prop<int>(m, "Order") == i + 1 && Prop<int>(m, "Number") == numbers[i] &&
                Prop<string>(m, "Rotation") == directions[i] && Prop<string>(m, "Position") == positions[i] &&
                Prop<int[]>(m, "Outputs").SequenceEqual(new[] { outputs[i] }) &&
                Prop<string>(m, "OutputText").Contains(outputs[i].ToString()), "Wrong mapping for " + (char)('A' + i));
        }
    }

    private static Point Center(Control diagram, int order) =>
        (Point)diagram.GetType().GetMethod("GetMotorCenter", Members).Invoke(diagram, new object[] { order });

    private static void Preview(ConfigMotorTest page, string state)
    {
        var diagram = Field<Control>(page, "fmtMotorDiagram");
        var rows = Field<FlowLayoutPanel>(page, "fmtMotorRows");
        foreach (var size in new[] { new Size(1100, 740), new Size(650, 390), new Size(680, 430),
                     new Size(720, 470), new Size(820, 500), new Size(850, 570), new Size(1366, 800) })
        {
            page.Size = size;
            page.PerformLayout();
            Application.DoEvents();
            Check(!rows.HorizontalScroll.Visible && !rows.VerticalScroll.Visible, $"Quad X scrollbars in {state} at {size}");
            Check(rows.Controls.Cast<Control>().All(r => r.Height >= 24 && rows.ClientRectangle.Contains(r.Bounds)),
                $"Quad X row clipped in {state} at {size}");
            using (var bitmap = new Bitmap(page.Width, page.Height))
            {
                page.DrawToBitmap(bitmap, page.ClientRectangle);
                bitmap.Save(Path.Combine(DirectoryPath, $"motor-setup-{state}-{size.Width}x{size.Height}-preview.png"), ImageFormat.Png);
            }
            var p = new[] { Center(diagram, 1), Center(diagram, 2), Center(diagram, 3), Center(diagram, 4) };
            Check(Enumerable.All(p, point => diagram.ClientRectangle.Contains(point)) &&
                p[0].X > p[3].X && p[1].X > p[2].X && p[0].Y < p[1].Y && p[3].Y < p[2].Y,
                "Incorrect Quad X coordinates at " + size);
            var right = 0;
            foreach (var name in new[] { "fmtStopAllButton", "fmtMotorRepeat", "fmtMotorCancel", "fmtMotorApply" })
            {
                var button = Field<Button>(page, name);
                var expected = name == "fmtStopAllButton" || (name == "fmtMotorApply" ? state == "swap" : state != "idle");
                Check(button.Visible == expected, $"Unexpected visibility of {name} in {state} at {size}");
                if (!expected) continue;
                Check(button.Enabled && !button.InvokeRequired && button.Left >= right &&
                    button.Parent.ClientRectangle.Contains(button.Bounds) &&
                    page.ClientRectangle.Contains(page.RectangleToClient(button.RectangleToScreen(button.ClientRectangle))),
                    $"Invalid {name} in {state} at {size}, bounds {button.Bounds}");
                right = button.Right;
            }
        }
    }

    private static void TestSpinValues(ConfigMotorTest page, MAVLinkInterface link)
    {
        void Edit(string field, string button, string parameter, float before, float after)
        {
            var count = Traffic.Count;
            var input = Field<TextBox>(page, field);
            var write = Field<Button>(page, button);
            Check(input.Visible && input.Enabled && !input.ReadOnly &&
                (float.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                 float.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) &&
                value == before, "Incorrect initial value or editor unavailable for " + parameter);
            var text = after.ToString("R", CultureInfo.InvariantCulture);
            input.Text = text;
            var wait = Stopwatch.StartNew();
            Until(() => wait.ElapsedMilliseconds > 350, "Spin editor did not settle");
            Check(Traffic.Count == count && link.MAV.param[parameter].float_value == before,
                "Editing " + parameter + " wrote without clicking");
            Check(write.Visible && write.Enabled, "Write unavailable for " + parameter);
            write.PerformClick();
            Until(() => !link.giveComport && write.Enabled && Traffic.Count > count &&
                link.MAV.param[parameter].float_value == after, "Missing PARAM_VALUE for " + parameter);
            Check(Traffic.Count == count + 1 && Traffic.Last() == parameter + "=" + text,
                "Unexpected write for " + parameter);
        }

        Edit("minValue", "but_mot_spin_min", "MOT_SPIN_MIN", 0.25f, 0.30f);
        Edit("armValue", "but_mot_spin_arm", "MOT_SPIN_ARM", 0.20f, 0.25f);
        Console.WriteLine("PASS: direct spin edits stayed local until clicked, verified MIN=0.3 and ARM=0.25 replies");
    }

    private static void TestSameCountRefresh(ConfigMotorTest page, MAVState mav)
    {
        var count = Traffic.Count;
        var arm = Field<TextBox>(page, "armValue");
        var min = Field<TextBox>(page, "minValue");
        MAVLink.MAVLinkParam NewValue(string name, float value) => Parameter(name, value, mav.param_types[name]);
        var original = mav.param.ToArray();
        min.Text = "0.357";
        min.Modified = true;
        mav.param["SERVO1_FUNCTION"] = NewValue("SERVO1_FUNCTION", 36);
        mav.param["SERVO4_FUNCTION"] = NewValue("SERVO4_FUNCTION", 33);
        mav.param["MOT_SPIN_ARM"] = NewValue("MOT_SPIN_ARM", 0.27f);
        mav.param["MOT_SPIN_MIN"] = NewValue("MOT_SPIN_MIN", 0.33f);
        Until(() => arm.Text == "0.270", "Same-count parameter update was stale");
        Mapping(page, 4, 1, 2, 3);
        Check(min.Modified && min.Text == "0.357", "Refresh overwrote a pending edit");
        min.Modified = false;
        mav.param.Clear();
        mav.param.TotalReported = original.Length;
        mav.param.AddRange(original);
        Until(() => arm.Text == "0.250" && min.Text == "0.300", "Same-count full reload was stale");
        Mapping(page, 1, 4, 2, 3);
        Check(Traffic.Count == count, "Parameter refresh sent an unsolicited command");
        Console.WriteLine("PASS: same-count updates and full reload refreshed outputs and preserved pending edits");
    }

    private static void TestBatches(ConfigMotorTest page, MAVLinkInterface link)
    {
        void Batch(string field, params string[] expected)
        {
            var button = Field<Button>(page, field);
            var start = Traffic.Count;
            batchAnswer = expected.Length == 0 ? CustomMessageBox.DialogResult.No : CustomMessageBox.DialogResult.Yes;
            button.PerformClick();
            Until(() => !batchAnswer.HasValue && button.Enabled && !link.giveComport, field + " did not finish");
            Check(Traffic.Skip(start).SequenceEqual(expected), field + " sent unexpected packets");
        }
        Batch("fmtTestAllButton");
        Batch("fmtTestSequenceButton");
        Console.WriteLine("PASS: declining either batch confirmation sent no commands");
        Batch("fmtTestAllButton", "A", "B", "C", "D");
        Batch("fmtTestSequenceButton", "SEQ4");
        Console.WriteLine("PASS: all issued orders 1 to 4 individually, sequence sent just order 1 with count 4");
    }

    private static void TestBlockedPortChange(ConfigMotorTest page)
    {
        var original = MainV2.comPort;
        var before = Traffic.Count;
        using (var link = Quad("COM503"))
        {
            try
            {
                MainV2.comPort = link;
                page.Activate();
                var rows = Field<FlowLayoutPanel>(page, "fmtMotorRows");
                Button First() => rows.Controls[0].Controls.OfType<Button>().Single();
                var replacement = new CommsInjection { PortName = "COM504" };
                replacement.WriteCallback += (sender, data) =>
                {
                    Traffic.Enqueue("UNEXPECTED WRITE TO COM504");
                    replacement.AppendBuffer(new MAVLink.MavlinkParse().GenerateMAVLinkPacket20(
                        MAVLink.MAVLINK_MSG_ID.COMMAND_ACK, new MAVLink.mavlink_command_ack_t
                        {
                            command = (ushort)MAVLink.MAV_CMD.DO_MOTOR_TEST,
                            result = (byte)MAVLink.MAV_RESULT.ACCEPTED
                        }, false, 17, 1));
                };
                changingStream = true;
                // The worker has already checked the link when it takes exclusive read
                // access. Hold the packet write lock to replace only the underlying wire.
                lock (link.writelock)
                {
                    First().PerformClick();
                    Until(() => link.giveComport, "Motor test did not reach the blocked write");
                    Check(Traffic.Count == before, "Command bypassed the write lock");
                    link.BaseStream = replacement;
                }
                Until(() => !link.giveComport && First().Enabled, "Blocked command did not release the connection");
                Check(Traffic.Count == before, "A waiting motor command escaped to an old or replacement stream");
            }
            finally
            {
                changingStream = false;
                MainV2.comPort = original;
                page.Activate();
            }
        }
        Console.WriteLine("PASS: replacing BaseStream during a blocked write sent no command to either stream");
    }

    private static void Test(ConfigMotorTest page, MAVLinkInterface link)
    {
        var rows = Field<FlowLayoutPanel>(page, "fmtMotorRows");
        var diagram = Field<Control>(page, "fmtMotorDiagram");
        var repeat = Field<Button>(page, "fmtMotorRepeat");
        var apply = Field<Button>(page, "fmtMotorApply");
        var cancel = Field<Button>(page, "fmtMotorCancel");
        Button Row(int index) => rows.Controls[index].Controls.OfType<Button>().Single();
        bool Available(Button button) => button.Visible && button.Enabled;
        bool Idle() => rows.Controls.Count == 4 && Available(Row(0)) && !Available(repeat) && !Available(apply);
        void IdentifyA()
        {
            var count = Traffic.Count;
            Row(0).PerformClick();
            Until(() => Traffic.Count == count + 1 && !link.giveComport && Available(repeat),
                "A did not enter identification mode");
            Check(Traffic.Last() == "A", "Expected one A test");
        }
        Check(rows.Controls.Count == 4, "Missing Quad X output rows");
        Mapping(page, 4, 1, 2, 3);
        Preview(page, "idle");
        Check(Traffic.IsEmpty, "Opening or resizing sent a command");
        Console.WriteLine("PASS: Quad X A/B/C/D = Motor 1/4/2/3, Servo 4/1/2/3, seven preview sizes");
        for (int trial = 1; trial <= 2; trial++)
        {
            IdentifyA();
            if (trial == 1)
            {
                Preview(page, "identify");
                var b = Center(diagram, 2);
                diagram.GetType().GetMethod("OnMouseClick", Members).Invoke(diagram,
                    new object[] { new MouseEventArgs(MouseButtons.Left, 1, b.X, b.Y, 0) });
            }
            else Row(1).PerformClick();
            Until(() => apply.Enabled && apply.Visible, "Observed B did not offer a swap");
            Mapping(page, 4, 1, 2, 3);
            Check(Traffic.Count == trial && Traffic.All(packet => packet == "A"), "Observation sent a command or write");
            if (trial == 1)
            {
                Preview(page, "swap");
                cancel.PerformClick();
                Until(() => Row(0).Enabled && (!apply.Visible || !apply.Enabled), "Cancel did not return to idle");
                Mapping(page, 4, 1, 2, 3);
                Check(Traffic.Count == 1, "Cancel sent an unsolicited write");
                Console.WriteLine("PASS: diagram B staged a swap and Cancel discarded it without writing");
            }
        }
        apply.PerformClick();
        Until(() => !link.giveComport && Traffic.Count >= 4 && Row(0).Enabled && (!apply.Visible || !apply.Enabled),
            "Output swap did not finish");
        Check(Traffic.SequenceEqual(new[] { "A", "A", "SERVO4_FUNCTION=36", "SERVO1_FUNCTION=33" }),
            "Unexpected write count, order or values");
        Check(link.MAV.param["SERVO4_FUNCTION"].Value == 36 && link.MAV.param["SERVO1_FUNCTION"].Value == 33 &&
            link.MAV.param["SERVO2_FUNCTION"].Value == 34 && link.MAV.param["SERVO3_FUNCTION"].Value == 35,
            "Vehicle cache did not reflect the simulated replies");
        Mapping(page, 1, 4, 2, 3);
        Console.WriteLine("PASS: row B staged the swap, Apply sent exactly two writes, verified replies and refreshed outputs");

        IdentifyA();
        Row(0).PerformClick();
        Until(Idle, "Matching A did not finish identification");
        Check(Traffic.Count == 5, "Matching A sent an extra command or write");
        Mapping(page, 1, 4, 2, 3);
        Console.WriteLine("PASS: observed A matched tested A and exited without writing");

        TestSpinValues(page, link);

        IdentifyA();
        Row(1).PerformClick();
        Until(() => Available(apply), "Could not stage swap before switching targets");
        var status = Field<Label>(page, "fmtMotorLinkStatus");
        // Same SYS/COMP and frame, but a different connection with its original mapping.
        using (var second = Quad("COM502"))
        {
            try
            {
                MainV2.comPort = second;
                Until(() => status.Text.Contains("COM502") && Idle(), "Switching links left a stale swap");
                Mapping(page, 4, 1, 2, 3);
            }
            finally { MainV2.comPort = link; }
            Until(() => status.Text.Contains("COM501") && Idle(), "Returning to first link restored a stale swap");
            Mapping(page, 1, 4, 2, 3);
            Check(Traffic.Count == 8, "Switching links sent an extra command or write");
        }
        Console.WriteLine("PASS: switching between two links with identical SYS/COMP discarded the pending swap");

        TestSameCountRefresh(page, link.MAV);
        TestBatches(page, link);
        TestBlockedPortChange(page);
        var stop = Field<Button>(page, "fmtStopAllButton");
        // Hold the first echo until a UI action has run with the write in flight.
        Action BeginDelayedSwap(int first)
        {
            IdentifyA();
            Row(1).PerformClick();
            Until(() => Available(apply), "Could not stage delayed swap");
            delayNextReply = true;
            apply.PerformClick();
            Until(() => pendingReply != null, "First PARAM_SET not sent");
            var reply = pendingReply;
            pendingReply = null;
            Check(link.giveComport && !apply.Enabled && Traffic.Last() == $"SERVO{first}_FUNCTION=36",
                "First PARAM_SET was not in flight");
            return reply;
        }
        void Release(Action reply, int start)
        {
            var wait = Stopwatch.StartNew();
            Until(() => wait.ElapsedMilliseconds >= 200, "Could not hold PARAM_VALUE");
            Check(Traffic.Count == start + 2, "Command sent before the first reply");
            reply();
        }

        var before = Traffic.Count;
        var respond = BeginDelayedSwap(1);
        page.Deactivate();
        Release(respond, before);
        Until(() => !Field<bool>(page, "writing") && !link.giveComport, "Swap hung after leaving page");
        page.Activate();
        Check(Traffic.Skip(before).SequenceEqual(new[] { "A", "SERVO1_FUNCTION=36", "SERVO4_FUNCTION=33" }),
            "Leaving the page interrupted the swap");
        Mapping(page, 4, 1, 2, 3);
        Console.WriteLine("PASS: leaving the page during the first write completed both assignments on the same vehicle");

        void StopDuringSwap(int first, bool leave, bool reopen)
        {
            var other = first == 4 ? 1 : 4;
            var start = Traffic.Count;
            var reply = BeginDelayedSwap(first);
            stop.PerformClick();
            Check(!stop.Enabled, "Stop was not queued during a swap");
            if (leave) page.Deactivate();
            if (reopen) page.Activate();
            Release(reply, start);
            Until(() => Traffic.Count >= start + 7 && !link.giveComport, "Pending stop did not finish");
            if (leave && !reopen) page.Activate();
            Until(() => Idle() && Available(stop), "Controls did not recover after queued stop");
            Check(Traffic.Skip(start).SequenceEqual(new[] { "A", $"SERVO{first}_FUNCTION=36", $"SERVO{other}_FUNCTION=33",
                "STOP1", "STOP2", "STOP3", "STOP4" }), "Stops interleaved with assignments or were lost");
            Mapping(page, other, first, 2, 3);
            Console.WriteLine($"PASS: queued stop sent four zero-throttle commands after both writes (leave={leave}, reopen before reply={reopen})");
        }
        StopDuringSwap(4, false, false);
        StopDuringSwap(1, true, false);
        StopDuringSwap(4, true, true);

        using (var second = Quad("COM502"))
        {
            before = Traffic.Count;
            respond = BeginDelayedSwap(1);
            try
            {
                expectInterruptedSwap = true;
                MainV2.comPort = second;
                respond();
                Until(() => !expectInterruptedSwap && !link.giveComport && status.Text.Contains("COM502") && Idle(),
                    "Missing interrupted swap notice or new link not ready");
                Mapping(page, 4, 1, 2, 3);
                Check(Traffic.Skip(before).SequenceEqual(new[] { "A", "SERVO1_FUNCTION=36" }),
                    "Switching links sent the remaining assignment to another vehicle");
            }
            finally { MainV2.comPort = link; }
        }
        Console.WriteLine("PASS: changing links during the first write reported partial progress without a second write");
    }

    private static void TestTricopter(ConfigMotorTest page)
    {
        var saved = MainV2.comPort;
        using (var link = Quad("COM505"))
        {
            try
            {
                MainV2.comPort = link;
                link.MAV.aptype = MAVLink.MAV_TYPE.TRICOPTER;
                void Set(string name, float value) => link.MAV.param[name] = new MAVLink.MAVLinkParam(name,
                    BitConverter.GetBytes(value), MAVLink.MAV_PARAM_TYPE.REAL32, link.MAV.param_types[name]);
                Set("FRAME_CLASS", 7);
                Set("SERVO3_FUNCTION", 39);
                foreach (var type in new[] { 0, 6 })
                {
                    Set("FRAME_TYPE", type);
                    page.Activate();
                    page.Size = new Size(850, 570);
                    var rows = Field<FlowLayoutPanel>(page, "fmtMotorRows");
                    var order = type == 6 ? 2 : 3;
                    var servo = rows.Controls[order - 1].Tag;
                    Check(Prop<bool>(servo, "IsYawServo") && Prop<string>(servo, "DisplayName") == "偏航舵機" &&
                        Prop<string>(servo, "Position") == (type == 6 ? "正前" : "正後") &&
                        Prop<string>(servo, "OutputText") == "Servo 3", "Incorrect TRI yaw servo");
                    var repeat = Field<Button>(page, "fmtMotorRepeat");
                    var apply = Field<Button>(page, "fmtMotorApply");
                    Button Row(int index) => rows.Controls[index].Controls.OfType<Button>().Single();
                    var before = Traffic.Count;
                    Row(order - 1).PerformClick();
                    Until(() => Traffic.Count > before && Row(0).Enabled, "TRI yaw servo command did not settle");
                    Check(Traffic.Last() == (type == 6 ? "B" : "C") && !repeat.Visible && !apply.Visible,
                        "Yaw servo entered propeller identification or used the wrong test order");
                    Row(0).PerformClick();
                    Until(() => repeat.Visible && repeat.Enabled, "TRI motor A did not enter identification");
                    Row(order - 1).PerformClick();
                    Check(!apply.Visible && Traffic.Count == before + 2, "Yaw servo entered a motor swap");
                    Field<Button>(page, "fmtMotorCancel").PerformClick();
                    using (var bitmap = new Bitmap(page.Width, page.Height))
                    {
                        page.DrawToBitmap(bitmap, page.ClientRectangle);
                        bitmap.Save(Path.Combine(DirectoryPath, $"motor-tri-{type}-preview.png"), ImageFormat.Png);
                    }
                }
                Console.WriteLine("PASS: TRI yaw servo on Servo 3, standard C / reversed B, no automatic motor swap");
            }
            finally { MainV2.comPort = saved; }
        }
    }

    private static void TestLayouts(ConfigMotorTest page, MAVLinkInterface link)
    {
        var file = Path.Combine(DirectoryPath, "APMotorLayout.json");
        var layouts = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(file))["layouts"].ToArray();
        var rows = Field<FlowLayoutPanel>(page, "fmtMotorRows");
        var diagram = Field<Control>(page, "fmtMotorDiagram");
        var click = diagram.GetType().GetMethod("OnMouseClick", Members);
        var selected = diagram.GetType().GetProperty("SelectedOrder", Members);
        var before = Traffic.Count;
        int points = 0;
        foreach (var layout in layouts)
        {
            var param = link.MAV.param;
            foreach (var name in new[] { "Class", "Type" })
            {
                var key = "FRAME_" + name.ToUpperInvariant();
                param[key] = new MAVLink.MAVLinkParam(key, BitConverter.GetBytes((float)layout[name]),
                    MAVLink.MAV_PARAM_TYPE.REAL32, MAVLink.MAV_PARAM_TYPE.INT8);
            }
            page.Activate();
            var motors = layout["motors"].OrderBy(m => (int)m["TestOrder"]).ToArray();
            var actual = Field<IEnumerable>(page, "fmtMotors").Cast<object>().ToArray();
            var title = Field<Label>(page, "frameTitle").Text;
            Check(actual.Length == motors.Length && rows.Controls.Count == motors.Length, "Unexpected count for " + title);
            foreach (var size in new[] { new Size(768, 560), new Size(1100, 740), new Size(1366, 800) })
            {
                page.Size = size;
                page.PerformLayout();
                Application.DoEvents();
                Check(!rows.HorizontalScroll.Visible, "Unexpected horizontal scroll for " + title + " at " + size);
                for (var i = 0; i < actual.Length; i++)
                {
                    Check(Prop<int>(actual[i], "Number") == (int)motors[i]["Number"] &&
                        Prop<int>(actual[i], "Order") == i + 1, "Motor order changed for " + title);
                    Check(Prop<bool>(actual[i], "IsYawServo") == ((int)layout["Class"] == 7 &&
                        (int)motors[i]["Number"] == 7), "Incorrect yaw servo classification for " + title);
                    var center = Center(diagram, i + 1);
                    click.Invoke(diagram, new object[] { new MouseEventArgs(MouseButtons.Left, 1, center.X, center.Y, 0) });
                    Check((int)selected.GetValue(diagram) == i + 1, $"Cannot select {title} #{i+1} at {size}");
                    points++;
                }
            }
        }
        Check(layouts.Length > 0 && Traffic.Count == before, "Layout navigation sent a command or catalog was empty");
        Console.WriteLine($"PASS: {layouts.Length} bundled frames, {points} diagram clicks in three sizes with no commands");
    }

    // Native edits need a visible parent for WM_PRINT. Keep it off screen and
    // run the normal WinForms message loop for async command continuations.
    private sealed class PreviewHost : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    [STAThread]
    private static int Main()
    {
        try
        {
            Isolate();
            using (var link = Quad())
            {
                MainV2.comPort = link;
                using (var host = new PreviewHost
                {
                    ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, AutoScaleMode = AutoScaleMode.None,
                    StartPosition = FormStartPosition.Manual, Location = new Point(-16000, -16000),
                    ClientSize = new Size(1366, 800), Opacity = 0
                })
                using (var page = new ConfigMotorTest())
                {
                    host.Controls.Add(page);
                    var completed = false;
                    host.Shown += (s, e) =>
                    {
                        page.Activate();
                        try { Test(page, link); TestLayouts(page, link); TestTricopter(page); completed = true; }
                        finally { page.Deactivate(); host.Close(); }
                    };
                    Application.Run(host);
                    Check(completed, "Preview host closed before the tests completed");
                }
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
