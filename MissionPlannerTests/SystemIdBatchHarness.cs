using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.ArduPilot;
using MissionPlanner.Comms;
using MissionPlanner.GCSViews.ConfigurationView;
using static MAVLink;

internal static class SystemIdBatchHarness
{
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
    const byte Old = 1, Next = 54, Component = 1;
    const string Id = "MAV_SYSID", Gcs = "MAV_GCS_SYSID", Other = "Z_TEST";
    static readonly List<string> Messages = new List<string>();

    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            string path = Path.Combine(args[0], name + (name == "FMTPlanner" ? ".exe" : ".dll"));
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try { Run(); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason + " / " + string.Join(" | ", Messages));
    }

    static void Run()
    {
        // Invoke the actual handlers on unshown controls. Never open a window,
        // activate the metadata downloader or attach a serial/network transport.
        WindowsFormsSynchronizationContext.AutoInstall = false;
        CustomMessageBox.ShowEvent += (text, caption, buttons, icon, yes, no) =>
        {
            Messages.Add(text);
            return buttons == CustomMessageBox.MessageBoxButtons.YesNo
                ? CustomMessageBox.DialogResult.Yes : CustomMessageBox.DialogResult.OK;
        };
        foreach (bool raw in new[] { true, false })
        {
            Test(raw, "ok");
            Test(raw, "ok", "SYSID_THISMAV");
            Test(raw, "clamp");
            Test(raw, "missing");
            Test(raw, "switch");
            Test(raw, "busy");
            Test(raw, "cached");
        }
        Console.WriteLine("PASS 14 offline editor batches: ID last, both names, clamped/missing replies, switches, busy port, restored parameter types.");
    }

    static void Test(bool raw, string scenario, string id = Id)
    {
        Messages.Clear();
        var edits = new Dictionary<string, double> { [id] = Next, [Other] = 1.2345678, [Gcs] = 86 };
        var sent = new List<string>();
        var parser = new MavlinkParse();
        using (var link = new MAVLinkInterface())
        using (var wire = new CommsInjection())
        {
            link.BaseStream = wire;
            link.sysidcurrent = Old;
            link.compidcurrent = Component;
            MainV2.comPort = link;
            var vehicle = link.MAV;
            vehicle.apname = MAV_AUTOPILOT.ARDUPILOTMEGA;
            foreach (var name in edits.Keys)
            {
                if (scenario == "missing" && name == Other) continue;
                var type = name == Other ? MAV_PARAM_TYPE.REAL32 : MAV_PARAM_TYPE.INT16;
                vehicle.param[name] = new MAVLinkParam(name, BitConverter.GetBytes(1f), MAV_PARAM_TYPE.REAL32, type);
                vehicle.param_types[name] = type;
            }
            vehicle.param.TotalReported = vehicle.param.Count;
            if (scenario == "cached")
            {
                vehicle.param[Gcs].Value = edits[Gcs];
                var json = ParameterCacheSnapshot.Write(vehicle.param);
                vehicle.param.Clear();
                vehicle.param_types.Clear();
                Require(ParameterCacheSnapshot.TryRestore(vehicle, json) && vehicle.param_types[id] == MAV_PARAM_TYPE.INT16 &&
                    vehicle.param[id].Type == MAV_PARAM_TYPE.REAL32 && vehicle.param[Gcs].Value == edits[Gcs],
                    "Lost cached integer type or value");
                Require(!ParameterCacheSnapshot.TryRestore(vehicle, "[]") && vehicle.param.Count == edits.Count &&
                    vehicle.param_types.Count == edits.Count, "Bad cache replaced live values");
            }
            Exception failure = null;
            wire.WriteCallback += (sender, bytes) =>
            {
                try
                {
                    var packet = new MAVLinkMessage(bytes.ToArray(), DateTime.UtcNow);
                    if (packet.msgid != (uint)MAVLINK_MSG_ID.PARAM_SET) return;
                    var request = packet.ToStructure<mavlink_param_set_t>();
                    var name = Encoding.ASCII.GetString(request.param_id).TrimEnd('\0');
                    sent.Add(name);
                    Require(request.target_system == Old && request.target_component == Component &&
                        request.param_value == (float)edits[name], "Unexpected target/value " + name);
                    if (scenario == "switch") { link.sysidcurrent = Old + 1; return; }
                    var reply = new mavlink_param_value_t
                    {
                        param_id = request.param_id, param_type = request.param_type,
                        param_value = scenario == "clamp" && name == Other ? 0.5f : request.param_value,
                        param_index = ushort.MaxValue, param_count = (ushort)vehicle.param.Count
                    };
                    wire.AppendBuffer(parser.GenerateMAVLinkPacket20(MAVLINK_MSG_ID.PARAM_VALUE,
                        reply, false, name == id ? Next : Old, Component));
                }
                catch (Exception e) { failure = e; }
            };

            using (Control page = raw ? (Control)new ConfigRawParams() : new ConfigFriendlyParams())
            {
                var type = page.GetType();
                type.GetField("boundParameterVehicle", Hidden).SetValue(page, vehicle);
                var changes = (IDictionary)type.GetField(raw ? "_changes" : "_params_changed", Hidden).GetValue(page);
                var cells = new Dictionary<string, DataGridViewCell>();
                foreach (var edit in edits)
                {
                    changes[edit.Key] = raw ? (object)edit.Value : edit.Value.ToString("R", CultureInfo.InvariantCulture);
                    if (!raw) continue;
                    var grid = (DataGridView)type.GetField("Params", Hidden).GetValue(page);
                    var row = grid.Rows[grid.Rows.Add()];
                    row.Cells["Command"].Value = edit.Key;
                    cells[edit.Key] = row.Cells["Value"];
                    cells[edit.Key].Value = edit.Value;
                    cells[edit.Key].Style.BackColor = Color.Green;
                }
                if (scenario == "busy") link.giveComport = true;
                type.GetMethod("BUT_writePIDS_Click", Hidden).Invoke(page, new object[] { null, EventArgs.Empty });
                if (failure != null) throw failure;
                bool success = scenario == "ok" || scenario == "cached";
                var expected = success ? new[] { Gcs, Other, id } : scenario == "busy" ? new string[0] :
                    scenario == "clamp" ? new[] { Gcs, Other } : new[] { Gcs };
                Require(sent.SequenceEqual(expected), scenario + " wrong writes " + string.Join(",", sent));
                Require(link.giveComport == (scenario == "busy") && link.sysidcurrent == (scenario == "switch" ? Old + 1 : Old),
                    "Port leaked or selected target changed");
                if (scenario == "busy") link.giveComport = false;
                foreach (var name in edits.Keys)
                {
                    var pending = scenario == "switch" || scenario == "busy" || (!success && name != Gcs);
                    Require(changes.Contains(name) == pending, scenario + " wrong pending state " + name);
                    if (raw) Require((cells[name].Style.BackColor == Color.Green) == pending, "Wrong highlight " + name);
                }
                if (success) Require(Messages.Any(m => m.Contains(id + " = 54") &&
                    m.Contains("重新連線")), "Missing system ID confirmation");
                else Require(Messages.Any(m => m.Contains("已保留")), "Missing pending edit notice");
                if (scenario == "clamp") Require(Messages.Any(m => m.Contains(Other) && m.Contains(0.5f.ToString("R"))),
                    "Clamped response not reported");
                Console.WriteLine("PASS " + type.Name + " " + scenario + " " + id);
            }
        }
    }
}
