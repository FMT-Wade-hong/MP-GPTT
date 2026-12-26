using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.ArduPilot;
using MissionPlanner.Comms;
using MissionPlanner.GCSViews.ConfigurationView;
using MissionPlanner.Controls;
using MissionPlanner.Utilities;

internal static class ParameterWriteReadbackHarness
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Check(bool condition, string reason) { if (!condition) throw new Exception(reason); }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    // Target the editor's WM_CHAR handler directly, never send keys to other apps.
    private static void TypeCharacter(TextBoxBase input, char c)
    {
        SendMessage(input.Handle, 0x0102, (IntPtr)c, (IntPtr)1);
    }

    private static void CheckRawYawKeyboard(MAVLinkInterface link, List<string> failures, Func<string> lastPrompt)
    {
        const string key = "ATC_RAT_YAW_P";
        const decimal value = 0.1651867m;
        var mav = link.MAV;
        mav.cs.firmware = Firmwares.ArduCopter2;
        mav.aptype = MAVLink.MAV_TYPE.QUADROTOR;
        mav.VersionString = "ArduCopter V4.7.2";
        ParameterMetaDataRepository.VehicleTypeResolver = family => "Copter4.7.2";
        mav.param.Clear();
        mav.param.Add(new MAVLink.MAVLinkParam(key, 0.2, MAVLink.MAV_PARAM_TYPE.REAL32));
        using (var host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new System.Drawing.Point(-30000, -30000), ClientSize = new System.Drawing.Size(1440, 960) })
        using (var page = new ConfigRawParams { Dock = DockStyle.Fill })
        {
            host.Controls.Add(page);
            host.Show();
            Application.DoEvents();
            var type = typeof(ConfigRawParams);
            // Populate only our fake link's parameters without starting the online preset lookup in Activate().
            type.GetField("startup", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, true);
            type.GetMethod("processToScreen", Hidden).Invoke(page, null);
            type.GetMethod("EnableFmtEditing", Hidden).Invoke(page, null);
            Application.DoEvents();
            var grid = (DataGridView)type.GetField("Params", Hidden).GetValue(page);
            var pending = (Hashtable)type.GetField("_changes", Hidden).GetValue(page);
            var panel = (Control)type.GetField("optionsControl", Hidden).GetValue(page);
            var editor = panel.Controls.OfType<NumericUpDown>().Single();
            var input = editor.Controls.OfType<TextBoxBase>().Single();
            Check(mav.cs.armed && !input.ReadOnly && editor.Focus(), "Raw yaw input blocked");
            input.SelectAll();
            foreach (char c in value.ToString(CultureInfo.CurrentCulture))
            {
                TypeCharacter(input, c);
                if (!editor.ContainsFocus || pending.Count != 0)
                {
                    failures.Add("Raw YAW editor lost focus or staged incomplete text after " + c);
                    return;
                }
            }
            grid.Focus();
            Application.DoEvents();
            Check(pending.ContainsKey(key) && (double)pending[key] == (double)value,
                "Raw YAW editor did not stage the complete typed number on blur");
            // Ctrl+S validates the current editor while the user is still in it.
            const decimal revised = 0.0851234m;
            Check(editor.Focus(), "Unable to return to the raw YAW editor");
            input.SelectAll();
            foreach (char c in revised.ToString(CultureInfo.CurrentCulture)) TypeCharacter(input, c);
            Check(editor.ContainsFocus && (double)pending[key] == (double)value, "Raw second edit lost focus");
            // The harness declines the actual review dialog. Ctrl+S must retain the edited value for review.
            var command = type.GetMethod("ProcessCmdKey", Hidden);
            Check((bool)command.Invoke(page, new object[] { new Message(), Keys.Control | Keys.S }),
                "Raw YAW Ctrl+S was not handled");
            Check((double)pending[key] == (double)revised,
                "Raw YAW Ctrl+S left " + pending[key] + " pending while input was " + input.Text);
            Check(lastPrompt() != null && lastPrompt().Contains(key) &&
                lastPrompt().Contains(revised.ToString(CultureInfo.CurrentCulture)),
                "Raw YAW review omitted the edited value: " + lastPrompt());
            input.SelectAll();
            TypeCharacter(input, '-');
            Check(input.Text == "-" && !(bool)type.GetMethod("CommitYawEditor", Hidden).Invoke(page, null) &&
                (double)pending[key] == (double)revised, "An incomplete YAW edit replaced the staged value");
            Check((float)mav.param[key].Value == 0.2f, "Typing changed the raw vehicle cache");
        }
    }

    private static void CheckArmedYawKeyboard(MAVLinkInterface link, CommsInjection stream, Func<string> lastPrompt)
    {
        var mav = link.MAV;
        int packets = 0;
        stream.WriteCallback += (sender, data) => Interlocked.Increment(ref packets);
        var failures = new List<string>();
        using (var host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new System.Drawing.Point(-30000, -30000), ClientSize = new System.Drawing.Size(1440, 960) })
        using (var page = new ConfigArducopter())
        {
            host.Controls.Add(page);
            host.Show();
            Application.DoEvents();
            var pending = (Hashtable)typeof(ConfigArducopter).GetField("changes", Hidden).GetValue(page);
            foreach (string vehicle in new[] { "Copter4.6.3", "Copter4.7.2", "Heli4.7.2", "Plane4.7.2" })
            {
                bool quadPlane = vehicle.StartsWith("Plane");
                var prefix = quadPlane ? "Q_A_" : "ATC_";
                mav.cs.firmware = quadPlane ? Firmwares.ArduPlane : Firmwares.ArduCopter2;
                mav.aptype = quadPlane ? MAVLink.MAV_TYPE.VTOL_QUADROTOR :
                    vehicle.StartsWith("Heli") ? MAVLink.MAV_TYPE.HELICOPTER : MAVLink.MAV_TYPE.QUADROTOR;
                mav.VersionString = (quadPlane ? "ArduPlane V" : "ArduCopter V") + vehicle.Substring(vehicle.Length - 5);
                ParameterMetaDataRepository.VehicleTypeResolver = family => vehicle;
                mav.param.Clear();
                if (quadPlane) mav.param.Add(new MAVLink.MAVLinkParam("Q_ENABLE", 1, MAVLink.MAV_PARAM_TYPE.REAL32));
                var fields = new[] {
                    new { Key = prefix + "RAT_YAW_P", Initial = 0.2, Typed = 0.0851234m },
                    new { Key = prefix + "RAT_YAW_I", Initial = 0.02, Typed = 0.0165123m },
                    new { Key = prefix + "RAT_YAW_D", Initial = 0.001, Typed = vehicle.StartsWith("Heli") ? 0.00001234m : 0.0000123m },
                    new { Key = prefix + "ANG_YAW_P", Initial = 4.0, Typed = 2.25m }
                };
                foreach (var field in fields)
                {
                    mav.param.Add(new MAVLink.MAVLinkParam(field.Key, field.Initial, MAVLink.MAV_PARAM_TYPE.REAL32));
                    mav.param_types[field.Key] = MAVLink.MAV_PARAM_TYPE.REAL32;
                }
                page.Activate();
                Application.DoEvents();
                foreach (var field in fields)
                {
                    var editor = (MavlinkNumericUpDown)page.Controls.Find(field.Key, true).Single();
                    var input = editor.Controls.OfType<TextBoxBase>().Single();
                    Check(mav.cs.armed && editor.Enabled && !input.ReadOnly && editor.Focus(),
                        "Blocked " + vehicle + " " + field.Key + ", host active=" + (Form.ActiveForm == host));
                    input.SelectAll();
                    string typed = field.Typed.ToString(CultureInfo.CurrentCulture);
                    foreach (char c in typed) TypeCharacter(input, c);
                    Check(input.Text == typed, field.Key + " rejected keystrokes: " + input.Text);
                    page.Controls.Find("BUT_writePIDS", true).Single().Focus();
                    Application.DoEvents();
                    if (!decimal.TryParse(editor.Text, out var shown) || shown != field.Typed ||
                        !pending.ContainsKey(field.Key) || (float)pending[field.Key] != (float)field.Typed ||
                        editor.BackColor != System.Drawing.Color.Green)
                        failures.Add(vehicle + " " + field.Key + " expected " + typed + ", shown " + editor.Text +
                            ", pending " + pending[field.Key]);
                    Check((float)mav.param[field.Key].Value == (float)field.Initial, "Typing changed the vehicle cache");
                }
                Check(pending.Count == fields.Length, "Yaw edits lost after changing focus");
                if (vehicle == "Copter4.7.2" && failures.Count == 0)
                {
                    Check(packets == 0, "Typing YAW sent packets before the write button");
                    var writing = typeof(ConfigArducopter).GetField("writeCancellation", Hidden);
                    ((IButtonControl)page.Controls.Find("BUT_writePIDS", true).Single()).PerformClick();
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    while (writing.GetValue(page) != null && timer.ElapsedMilliseconds < 6000)
                    {
                        Application.DoEvents();
                        Thread.Sleep(1);
                    }
                    Check(mav.cs.armed && writing.GetValue(page) == null && pending.Count == 0 &&
                        packets == 2 * fields.Length, "Armed YAW writes/readbacks were incomplete");
                    foreach (var field in fields)
                    {
                        var actual = (float)mav.param[field.Key].Value;
                        Check(actual == (float)field.Typed, "Wrong readback for " + field.Key);
                        Console.WriteLine("PASS simulated " + field.Key + " requested " + field.Typed +
                            " read back " + actual.ToString("F7", CultureInfo.InvariantCulture));
                    }
                    packets = 0;
                }
                page.Deactivate();
            }
        }
        CheckRawYawKeyboard(link, failures, lastPrompt);
        Check(packets == 0, "Yaw editing sent packets without an explicit write");
        Check(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Console.WriteLine("PASS: 16 armed YAW keyboard edits across Copter 4.6/4.7, Heli and QuadPlane, raw table focus, no automatic writes.");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Settings.CustomUserDataDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "parameter-write-test-data");
        Settings.AppConfigName = "ParameterWriteReadbackTest";
        Settings.FileName = "pid-test.xml";
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        using (var link = new MAVLinkInterface())
        using (var page = new ConfigArducopter())
        {
            var stream = new CommsInjection();
            link.BaseStream = stream;
            link.sysidcurrent = 1; link.compidcurrent = 1;
            var mav = link.MAVlist[1, 1];
            mav.cs.armed = args.Contains("--armed");
            mav.apname = MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA;
            mav.param["ATC_ANG_RLL_P"] = new MAVLink.MAVLinkParam("ATC_ANG_RLL_P", 4, MAVLink.MAV_PARAM_TYPE.REAL32);
            mav.param_types["ATC_ANG_RLL_P"] = MAVLink.MAV_PARAM_TYPE.REAL32;
            MainV2.comPort = link;
            var changes = (Hashtable)typeof(ConfigArducopter).GetField("changes", Hidden).GetValue(page);
            mav.cs.firmware = Firmwares.ArduCopter2;
            mav.VersionString = "ArduCopter V4.7.2";
            ParameterMetaDataRepository.VehicleTypeResolver = vehicle => "Copter4.7.2";
            bool activationFailed = false;
            try { page.Activate(); } catch (ArgumentNullException) { activationFailed = true; }
            var editor = (MavlinkNumericUpDown)typeof(ConfigArducopter).GetField("STB_RLL_P", Hidden).GetValue(page);
            editor.Text = "6";
            typeof(NumericUpDown).GetMethod("ValidateEditText", Hidden).Invoke(editor, null);
            if (args.Contains("--baseline"))
            {
                Console.WriteLine("BASELINE activation: null-binding exception="+activationFailed+", pending edits="+changes.Count);
                Check(activationFailed && changes.Count == 0, "Expected activation failure to suppress all editing");
            }
            else
            {
                Check(!activationFailed && changes.ContainsKey("ATC_ANG_RLL_P") && (float)changes["ATC_ANG_RLL_P"] == 6,
                    "Actual typed edit was ignored after partial parameter-list activation");
                Check(editor.BackColor == System.Drawing.Color.Green, "Actual edit was not highlighted");
            }
            int sets = 0, reads = 0;
            float reply = 4;
            var yawValues = new Dictionary<string, float>();
            var parser = new MAVLink.MavlinkParse();
            stream.WriteCallback += (sender, data) =>
            {
                MAVLink.MAVLinkMessage message;
                using (var input = new MemoryStream(data.ToArray())) message = parser.ReadPacket(input);
                if (message == null) return;
                byte[] name;
                if (message.msgid == (uint)MAVLink.MAVLINK_MSG_ID.PARAM_SET)
                {
                    sets++;
                    var packet = message.ToStructure<MAVLink.mavlink_param_set_t>();
                    name = packet.param_id;
                    string key = Encoding.ASCII.GetString(name).TrimEnd('\0');
                    if (key.Contains("_YAW_")) yawValues[key] = packet.param_value;
                }
                else if (message.msgid == (uint)MAVLink.MAVLINK_MSG_ID.PARAM_REQUEST_READ)
                {
                    reads++;
                    name = message.ToStructure<MAVLink.mavlink_param_request_read_t>().param_id;
                }
                else return;
                var response = yawValues.TryGetValue(Encoding.ASCII.GetString(name).TrimEnd('\0'), out float yaw) ? yaw : reply;
                stream.AppendBuffer(parser.GenerateMAVLinkPacket10(MAVLink.MAVLINK_MSG_ID.PARAM_VALUE,
                    new MAVLink.mavlink_param_value_t {param_id=name, param_value=response,
                        param_type=(byte)MAVLink.MAV_PARAM_TYPE.REAL32, param_count=1, param_index=0}, 1, 1));
            };
            changes["ATC_ANG_RLL_P"] = 6f;
            if (args.Contains("--baseline"))
            {
                typeof(ConfigArducopter).GetMethod("BUT_writePIDS_Click", Hidden).Invoke(page, new object[] {null, EventArgs.Empty});
                Console.WriteLine("BASELINE: requested=6, vehicle=4, sets="+sets+", readbacks="+reads+", pending="+changes.Count);
                Check(sets == 1 && reads == 0 && changes.Count == 0 && mav.param["ATC_ANG_RLL_P"].Value == 4,
                    "Expected rejected value to be incorrectly cleared by the old page");
                return 0;
            }
            var write = typeof(ConfigArducopter).GetMethod("WriteStagedParameterAsync", Hidden);
            Func<Task> execute = () => (Task)write.Invoke(page, new object[] {link, mav, "ATC_ANG_RLL_P", 6f,
                (Func<bool>)(() => true), CancellationToken.None});
            var rejected = execute();
            while (!rejected.IsCompleted) { Application.DoEvents(); Thread.Sleep(1); }
            try { rejected.GetAwaiter().GetResult(); throw new Exception("Rejected value reported success"); }
            catch (InvalidOperationException ex) { Check(ex.Message.Contains("6") && ex.Message.Contains("4"), "Missing requested/readback values"); }
            Check(sets == 1 && reads == 1 && changes.ContainsKey("ATC_ANG_RLL_P"), "Rejected edit lost or readback missing");
            reply = 6;
            var accepted = execute();
            while (!accepted.IsCompleted) { Application.DoEvents(); Thread.Sleep(1); }
            accepted.GetAwaiter().GetResult();
            Check(sets == 2 && reads == 2 && changes.Count == 0, "Confirmed retry did not clear the edit");
            // A stale optimistic cache must not suppress transmission of an explicit staged edit.
            changes["ATC_ANG_RLL_P"] = 6f;
            var sameCache = execute();
            while (!sameCache.IsCompleted) { Application.DoEvents(); Thread.Sleep(1); }
            sameCache.GetAwaiter().GetResult();
            Check(sets == 3 && reads == 3 && changes.Count == 0 && !link.giveComport, "Cache shortcut skipped write/readback");
            float smallChange = 6.000001f;
            changes["ATC_ANG_RLL_P"] = smallChange;
            var tiny = (Task)write.Invoke(page, new object[] {link, mav, "ATC_ANG_RLL_P", smallChange,
                (Func<bool>)(() => true), CancellationToken.None});
            while (!tiny.IsCompleted) { Application.DoEvents(); Thread.Sleep(1); }
            try { tiny.GetAwaiter().GetResult(); throw new Exception("Small rejected PID change was hidden by a fixed tolerance"); }
            catch (InvalidOperationException) { }
            Check(changes.ContainsKey("ATC_ANG_RLL_P"), "Small rejected edit disappeared");
            int sentBeforeCancel = sets;
            var cancelled = (Task)write.Invoke(page, new object[] {link, mav, "ATC_ANG_RLL_P", smallChange,
                (Func<bool>)(() => true), new CancellationToken(true)});
            while (!cancelled.IsCompleted) { Application.DoEvents(); Thread.Sleep(1); }
            try { cancelled.GetAwaiter().GetResult(); throw new Exception("Cancelled edit sent"); }
            catch (OperationCanceledException) { }
            Check(sets == sentBeforeCancel && changes.ContainsKey("ATC_ANG_RLL_P"), "Cancellation sent/lost the edit");
            if (args.Contains("--armed"))
            {
                changes.Clear();
                string prompt = null;
                CustomMessageBox.ShowEvent += (text, caption, buttons, icon, yes, no) =>
                {
                    prompt = text;
                    return CustomMessageBox.DialogResult.No;
                };
                int priorReads = reads;
                reply = 5;
                var refresh = (Control)typeof(ConfigArducopter).GetField("BUT_rerequestparams", Hidden).GetValue(page);
                var pending = typeof(ConfigArducopter).GetField("refreshCancellation", Hidden);
                Check(mav.cs.armed && refresh.Enabled && editor.Enabled, "Armed PID controls were disabled");
                typeof(ConfigArducopter).GetMethod("BUT_rerequestparams_Click", Hidden)
                    .Invoke(page, new object[] {refresh, EventArgs.Empty});
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (pending.GetValue(page) != null && timer.ElapsedMilliseconds < 6000)
                {
                    Application.DoEvents();
                    Thread.Sleep(1);
                }
                Check(prompt == null && pending.GetValue(page) == null && reads == priorReads + 1 &&
                    sets == sentBeforeCancel && refresh.Enabled && editor.Enabled && editor.Value == 5,
                    "Armed PID refresh did not read and restore the editor: " + prompt);
                // Keep the relay service offline and simulate a station with and without control.
                var relay = typeof(MainV2).Assembly.GetType("MissionPlanner.FMT.FmtRelayControlService", true);
                const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
                relay.GetField("stopping", statics).SetValue(null, true);
                relay.GetField("listenerStation", statics).SetValue(null, 1);
                var station = relay.GetField("activeStation", statics);
                station.SetValue(null, 2);
                editor.Text = "6";
                typeof(NumericUpDown).GetMethod("ValidateEditText", Hidden).Invoke(editor, null);
                var click = typeof(ConfigArducopter).GetMethod("BUT_writePIDS_Click", Hidden);
                var writing = typeof(ConfigArducopter).GetField("writeCancellation", Hidden);
                click.Invoke(page, new object[] {null, EventArgs.Empty});
                Check(prompt != null && sets == sentBeforeCancel && changes.ContainsKey("ATC_ANG_RLL_P"),
                    "Station without control sent or discarded a staged edit");
                station.SetValue(null, 1);
                prompt = null;
                reply = 6;
                click.Invoke(page, new object[] {null, EventArgs.Empty});
                timer.Restart();
                while (writing.GetValue(page) != null && timer.ElapsedMilliseconds < 6000)
                {
                    Application.DoEvents();
                    Thread.Sleep(1);
                }
                Check(writing.GetValue(page) == null && mav.cs.armed && changes.Count == 0 &&
                    sets == sentBeforeCancel + 1 && reads == priorReads + 2 && editor.Enabled &&
                    (float)mav.param["ATC_ANG_RLL_P"].Value == 6, "Armed PID write button failed: " + prompt);
                Console.WriteLine("PASS: armed PID activation, page refresh, control ownership, write button and readback via simulated MAVLink.");
                try { CheckArmedYawKeyboard(link, stream, () => prompt); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
                    return 1;
                }
                Check(sets == sentBeforeCancel + 5 && reads == priorReads + 6 && yawValues.Count == 4,
                    "Expected one parameter set and readback for each YAW field");
            }
            Console.WriteLine("PASS: actual tuning page, rejected readback retained, confirmed retry, explicit write despite equal cache, small PID mismatch, cancellation; in-memory MAVLink only.");
        }
        return 0;
    }
}
