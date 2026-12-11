using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.GCSViews.ConfigurationView;
using Can = DroneCAN.DroneCAN;

internal static class FuelCanForwardingHarness
{
    private const byte SystemId = 74;
    private const byte ComponentId = 1;
    private const ushort KeyValueDataType = 16370;

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private sealed class FlightSession : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly MAVLink.MavlinkParse mavlink = new MAVLink.MavlinkParse();
        private readonly IDisposable service;
        private readonly Type serviceType;
        private DateTime now = DateTime.UtcNow;
        private byte firmwareTransferId;
        private byte filterBus;
        private Exception wireError;

        public readonly MAVLinkInterface Link = new MAVLinkInterface();
        public readonly CommsInjection Wire = new CommsInjection();
        public readonly List<byte> Forward = new List<byte>();
        public byte ForwardBus { get; private set; }
        public bool BroadcastFuelOnCan2 { get; set; }
        public int Writes { get; private set; }

        public FlightSession(bool alreadyConnected)
        {
            Link.BaseStream = Wire;
            MainV2.comPort = Link;
            Wire.WriteCallback += (sender, data) =>
            {
                try { Observe(data.ToArray()); }
                catch (Exception error) { wireError = error; }
            };
            if (alreadyConnected) Connect();
            else Wire.Close();
            serviceType = typeof(MainV2).Assembly.GetType("MissionPlanner.FMT.FmtFuelCanForwarding", true);
            service = (IDisposable)Activator.CreateInstance(serviceType, Private, null, new object[] { menu }, null);
        }

        public void Call(string name, params object[] args)
        {
            var method = serviceType.GetMethod(name, Private);
            Require(method != null, "Missing flight data lifecycle method " + name);
            method.Invoke(service, args);
        }

        public void Tick(int seconds = 1)
        {
            now = now.AddSeconds(seconds);
            Call("Tick", now);
            if (BroadcastFuelOnCan2 && ForwardBus == 2) ReceiveFuel();
        }

        public ToolStripMenuItem Mode(string prefix)
        {
            var root = (ToolStripMenuItem)menu.Items[0];
            return root.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text.StartsWith(prefix));
        }

        public void Connect()
        {
            if (!Wire.IsOpen) Wire.Open();
            Receive(MAVLink.MAVLINK_MSG_ID.HEARTBEAT, new MAVLink.mavlink_heartbeat_t
            {
                type = (byte)MAVLink.MAV_TYPE.QUADROTOR,
                autopilot = (byte)MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA,
                mavlink_version = 3
            });
            Require(Link.MAV.sysid == SystemId && Link.MAV.apname == MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA &&
                    Link.MAV.mavlinkv2, "MAVLink reader did not recognize ArduPilot on the in-memory link");
        }

        private void Receive(MAVLink.MAVLINK_MSG_ID type, object payload)
        {
            Wire.AppendBuffer(mavlink.GenerateMAVLinkPacket20(type, payload, false, SystemId, ComponentId));
            Require(Link.readPacket().msgid == (uint)type, "MAVLink serial reader discarded " + type);
        }

        public void ReceiveFuel()
        {
            // PCB3 v0.1.0 ARM ELF capture: libcanard's three frames for fuel_level_pct = 62.5.
            // Change only the source node and transfer ID to exercise normal dynamic-node traffic.
            byte[][] payloads =
            {
                new byte[] { 0xe6, 0x17, 0x00, 0x00, 0x7a, 0x42, 0x66, 0x80 },
                new byte[] { 0x75, 0x65, 0x6c, 0x5f, 0x6c, 0x65, 0x76, 0x20 },
                new byte[] { 0x65, 0x6c, 0x5f, 0x70, 0x63, 0x74, 0x40 }
            };
            foreach (var payload in payloads)
            {
                int length = payload.Length;
                payload[length - 1] |= (byte)(firmwareTransferId & 31);
                var data = new byte[8];
                Array.Copy(payload, data, length);
                const uint extendedCanId = 0x80000000u | 0x183ff200u | 92u;
                Receive(MAVLink.MAVLINK_MSG_ID.CAN_FRAME,
                    new MAVLink.mavlink_can_frame_t(extendedCanId, 255, 190, 1, (byte)length, data));
            }
            firmwareTransferId++;
        }

        private void Observe(byte[] data)
        {
            using (var bytes = new MemoryStream(data))
            {
                var packet = mavlink.ReadPacket(bytes);
                Require(packet != null && packet.header == MAVLink.MAVLINK_STX, "Invalid MAVLink 2 packet or CRC");
                Writes++;
                if (packet.msgid == (uint)MAVLink.MAVLINK_MSG_ID.CAN_FILTER_MODIFY)
                {
                    var filter = packet.ToStructure<MAVLink.mavlink_can_filter_modify_t>();
                    Require(filter.target_system == SystemId && filter.target_component == ComponentId &&
                            filter.operation == (byte)MAVLink.CAN_FILTER_OP.CAN_FILTER_REPLACE &&
                            (filter.bus == 1 || filter.bus == 2), "Incorrect CAN filter target, operation or bus");
                    Require(filter.num_ids == 0 || (filter.num_ids == 1 && filter.ids[0] == KeyValueDataType),
                        "Forwarding requested unrelated DroneCAN traffic");
                    Require(filter.num_ids != 0 || ForwardBus == 0, "Released type filter while forwarding was still running");
                    filterBus = filter.num_ids == 0 ? (byte)0 : filter.bus;
                }
                else
                {
                    Require(packet.msgid == (uint)MAVLink.MAVLINK_MSG_ID.COMMAND_LONG, "Unexpected write " + packet.msgid);
                    var command = packet.ToStructure<MAVLink.mavlink_command_long_t>();
                    Require(command.target_system == SystemId && command.target_component == ComponentId &&
                            command.command == (ushort)MAVLink.MAV_CMD.CAN_FORWARD, "Incorrect forwarding command");
                    ForwardBus = (byte)command.param1;
                    Require(ForwardBus == 0 || (ForwardBus == filterBus && (ForwardBus == 1 || ForwardBus == 2)),
                        "CAN_FORWARD started without a KeyValue filter for the selected bus");
                    Forward.Add(ForwardBus);
                }
            }
        }

        public void SetParam(string name, int value)
        {
            Link.MAV.param[name] = new MAVLink.MAVLinkParam(name, value, MAVLink.MAV_PARAM_TYPE.INT32);
        }

        public void RejectForward(byte targetSysid)
        {
            Receive(MAVLink.MAVLINK_MSG_ID.COMMAND_ACK, new MAVLink.mavlink_command_ack_t
            {
                command = (ushort)MAVLink.MAV_CMD.CAN_FORWARD,
                result = (byte)MAVLink.MAV_RESULT.UNSUPPORTED,
                target_system = targetSysid,
                target_component = (byte)MAVLink.MAV_COMPONENT.MAV_COMP_ID_MISSIONPLANNER
            });
            // Advance receive time with the same clock used to drive the lease timer.
            Link.MAV.getPacketLast((uint)MAVLink.MAVLINK_MSG_ID.COMMAND_ACK).rxtime = now;
        }

        public void Dispose()
        {
            service.Dispose();
            menu.Dispose();
            Link.Dispose();
            if (wireError != null) throw new InvalidOperationException("Invalid MAVLink request", wireError);
        }
    }

    private static void AutoDiscover(bool alreadyConnected)
    {
        using (var session = new FlightSession(alreadyConnected))
        {
            session.Call("Activate");
            if (!alreadyConnected)
            {
                session.Tick();
                Require(session.Writes == 0, "Opening flight data with no connection wrote to a transport");
                session.Connect();
            }
            session.BroadcastFuelOnCan2 = true;
            Require(float.IsNaN(session.Link.MAV.cs.fuel_percent), "Fuel visible without any PCB3 packet");
            for (int i = 0; i < 35 && float.IsNaN(session.Link.MAV.cs.fuel_percent); i++)
                session.Tick();
            Require(session.Forward.Contains(1) && session.ForwardBus == 2 &&
                    session.Link.MAV.cs.fuel_percent == 62.5f,
                "Default flight view did not discover the CAN2 sensor on node 92 and deliver 62.5%");
            session.Forward.Clear();
            for (int i = 0; i < 20; i++) session.Tick();
            Require(session.Forward.Count > 1 && session.Forward.All(bus => bus == 2),
                "The receiver continued switching buses with fresh CAN2 fuel");
            Require(session.Mode("已接收").Text.Contains("CAN2") && session.Mode("已接收").Text.Contains("92"),
                "The HUD status did not identify the measured source");

            session.Call("SetToolActive", true);
            Require(session.ForwardBus == 0, "DroneCAN configuration tool did not get the forwarder");
            int handoverWrites = session.Writes;
            session.Tick(30);
            Require(session.Writes == handoverWrites, "HUD requested forwarding while the configuration tool was active");
            session.Call("SetToolActive", false);
            session.Call("Stop");
            int stoppedWrites = session.Writes;
            session.Tick(30);
            Require(session.Writes == stoppedWrites, "Inactive flight page requested forwarding");
        }
    }

    private static void ConfiguredBusAndManualModes()
    {
        using (var session = new FlightSession(true))
        {
            session.SetParam("CAN_P1_DRIVER", 0);
            session.SetParam("CAN_P2_DRIVER", 2);
            session.SetParam("CAN_D2_PROTOCOL", 1);
            session.Call("Activate");
            session.Tick();
            Require(session.ForwardBus == 2 && !session.Forward.Contains(1),
                "A known disabled CAN1 was probed before the configured CAN2");
            session.Mode("僅接收").PerformClick();
            Require(session.ForwardBus == 0, "Passive choice did not stop CAN2");
            int count = session.Writes;
            session.Tick(15);
            Require(session.Writes == count, "Passive selection wrote to the link");
            session.ReceiveFuel();
            Require(session.Link.MAV.cs.fuel_percent == 62.5f && session.Writes == count,
                "Passive session missed existing CAN_FRAME traffic");

            session.Mode("從 CAN1").PerformClick();
            session.Tick(2);
            Require(session.ForwardBus == 1, "Manual CAN1 was overridden by the parameter-based scan");
            session.Mode("從 CAN2").PerformClick();
            session.Tick(2);
            Require(session.ForwardBus == 2, "Manual CAN2 could not take over CAN1");
            session.Link.giveComport = true;
            count = session.Writes;
            session.Tick(2);
            Require(session.Writes == count, "Forwarding wrote during exclusive MAVLink work");
            session.Link.giveComport = false;
            session.Wire.Close();
            session.Tick();
            Require(session.Writes == count && float.IsNaN(session.Link.MAV.cs.fuel_percent),
                "Disconnected vehicle sent commands or displayed stale fuel");
        }
    }

    private static void NoSensorAndReplay()
    {
        using (var session = new FlightSession(true))
        {
            session.Call("Activate");
            session.Link.logreadmode = true;
            session.Tick();
            Require(session.Writes == 0, "Replay requested live forwarding");
            session.Link.logreadmode = false;
            session.Link.ReadOnly = true;
            session.Tick();
            Require(session.Writes == 0, "Read-only link requested forwarding");
            session.Link.ReadOnly = false;
            for (int i = 0; i < 40 && !(session.ForwardBus == 0 && session.Forward.Contains(2)); i++)
                session.Tick();
            Require(session.Forward.Contains(1) && session.Forward.Contains(2) && session.ForwardBus == 0 &&
                float.IsNaN(session.Link.MAV.cs.fuel_percent), "Search did not release the link or displayed missing fuel");
            int writes = session.Writes;
            for (int i = 0; i < 5; i++) session.Tick();
            Require(session.Writes == writes, "Receiver did not pause between unsuccessful searches");
            session.BroadcastFuelOnCan2 = true;
            for (int i = 0; i < 45 && float.IsNaN(session.Link.MAV.cs.fuel_percent); i++) session.Tick();
            Require(session.Link.MAV.cs.fuel_percent == 62.5f, "Sensor that appeared later was never discovered");
        }
    }

    private static void ReplaceTransport()
    {
        using (var session = new FlightSession(true))
        using (var replacement = new CommsInjection())
        {
            session.Call("Activate");
            session.Tick();
            Require(session.ForwardBus != 0, "No lease was available to test handover");
            int writesToReplacement = 0;
            replacement.WriteCallback += (s, data) => writesToReplacement++;
            session.Link.BaseStream = replacement;
            session.Call("Stop");
            Require(writesToReplacement == 0, "Releasing the previous aircraft wrote to its replacement transport");
        }
    }

    private static void ExistingForwarder()
    {
        using (var session = new FlightSession(true))
        {
            session.ReceiveFuel();
            session.Call("Activate");
            session.Tick();
            Require(session.Link.MAV.cs.fuel_percent == 62.5f && session.Writes == 0,
                "Flight data took over an existing forwarder already delivering fuel");
            session.Call("Stop");
            Require(session.Writes == 0, "Closing flight data stopped another forwarder");
        }
    }

    private static void RejectedRequest()
    {
        using (var session = new FlightSession(true))
        {
            session.Call("Activate");
            session.Tick();
            Require(session.ForwardBus == 1, "No default request to acknowledge");
            session.RejectForward((byte)(MAVLinkInterface.gcssysid - 1));
            session.Tick();
            Require(session.Mode("已要求 CAN1") != null, "Displayed a rejection addressed to another ground station");
            session.RejectForward(MAVLinkInterface.gcssysid);
            session.Tick();
            Require(session.Mode("CAN1 轉送未成功").Text.Contains("UNSUPPORTED") &&
                float.IsNaN(session.Link.MAV.cs.fuel_percent),
                "Missing or misleading UI after our request was rejected");
        }
    }

    private static void ManualToolHandover(bool changeAircraft, bool disposeDirectly)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var toolType = typeof(ConfigDroneCAN);
        var parser = new MAVLink.MavlinkParse();
        using (var link = new MAVLinkInterface())
        using (var wire = new CommsInjection())
        using (var replacement = new MAVLinkInterface())
        using (var secondWire = new CommsInjection())
        using (var tool = new ConfigDroneCAN())
        {
            link.BaseStream = wire;
            replacement.BaseStream = secondWire;
            MainV2.comPort = link;
            foreach (var vehicle in new[] { link, replacement })
            {
                vehicle.sysidcurrent = SystemId;
                vehicle.compidcurrent = ComponentId;
                vehicle.MAV.mavlinkv2 = true;
            }
            int misdirected = 0;
            secondWire.WriteCallback += (s, bytes) => Interlocked.Increment(ref misdirected);
            var subs = (System.Collections.IList)typeof(MAVLinkInterface).GetField("Subscriptions", fields).GetValue(link);
            int baseline = subs.Count;
            int otherFrames = 0;
            int observer = link.SubscribeToPacketType(MAVLink.MAVLINK_MSG_ID.CAN_FRAME, m => { otherFrames++; return true; }, SystemId, ComponentId);
            // Setup runs a cancellable modal dialog. Retain its result for diagnostics
            // so a closed session doesn't surface as an unrelated reflection error.
            MissionPlanner.Utilities.ProgressWorkerEventArgs setup = null;
            using (var observe = new System.Windows.Forms.Timer { Interval = 100 })
            {
                observe.Tick += (s, e) =>
                {
                    setup = Application.OpenForms.OfType<MissionPlanner.Controls.ProgressReporterDialogue>()
                        .FirstOrDefault()?.doWorkArgs;
                    if (setup != null) observe.Stop();
                };
                observe.Start();
                toolType.GetMethod("StartMavlinkCAN", fields).Invoke(tool, new object[] { (byte)2 });
            }
            var can = (Can)toolType.GetField("can", fields).GetValue(tool);
            Require(can != null, $"CAN2 setup disconnected before handover: cancelled={setup?.CancelRequested}, " +
                $"error={setup?.ErrorMessage}, open={wire.IsOpen}, sameLink={ReferenceEquals(MainV2.comPort, link)}");
            var input = (Stream)typeof(Can).GetField("sr", fields).GetValue(can);
            Require(input != null, "CAN2 setup completed without an input stream");
            var sample = new Can.uavcan_protocol_debug_KeyValue { key = System.Text.Encoding.ASCII.GetBytes("fuel_level_pct"), key_len = 14, value = 62.5f };
            // Independent FD capture of the sensor message, from the board's native DSDL and libcanard.
            byte[] nativeFuel = {
                0x00, 0x00, 0x7a, 0x42, 0x39, 0x99, 0xd5, 0x95, 0xb1, 0x7d,
                0xb1, 0x95, 0xd9, 0x95, 0xb1, 0x7d, 0xc1, 0x8d, 0xd0, 0xc5
            };
            byte len = (byte)nativeFuel.Length;
            var data = new byte[64];
            Array.Copy(nativeFuel, data, len);
            MAVLink.mavlink_canfd_frame_t? outgoing = null;
            wire.WriteCallback += (sender, bytes) =>
            {
                var msg = new MAVLink.MavlinkParse().ReadPacket(new MemoryStream(bytes.ToArray()));
                if (msg.msgid == (uint)MAVLink.MAVLINK_MSG_ID.CANFD_FRAME)
                    outgoing = msg.ToStructure<MAVLink.mavlink_canfd_frame_t>();
            };
            var encoder = new Can { SourceNode = 92 };
            can.WriteToStreamSLCAN(encoder.PackageMessageSLCAN(0, 16, 5, sample, true));
            Require(outgoing.HasValue && outgoing.Value.bus == 1 && outgoing.Value.id == 0x903ff25c &&
                    outgoing.Value.target_system == SystemId && outgoing.Value.target_component == ComponentId &&
                    outgoing.Value.len == len && outgoing.Value.data.Take(len).SequenceEqual(data.Take(len)),
                    "Tool did not send the original FD wire bytes or length over MAVLink CAN2");
            const uint id = 0x983ff25c;
            void Receive(MAVLink.MAVLINK_MSG_ID type, object payload)
            {
                wire.AppendBuffer(parser.GenerateMAVLinkPacket20(type, payload, false, SystemId, ComponentId));
                Require(link.readPacket().msgid == (uint)type, "Test CAN frame discarded");
            }
            using (var decoded = new ManualResetEventSlim())
            {
                can.MessageReceived += (frame, msg, tid) =>
                {
                    if (frame.FDCan && frame.SourceNode == 92 && tid == 5 && msg is Can.uavcan_protocol_debug_KeyValue kv &&
                        kv.value == 62.5f && kv.key_len == 14) decoded.Set();
                };
                long initialLength = input.Length;
                Receive(MAVLink.MAVLINK_MSG_ID.CANFD_FRAME, new MAVLink.mavlink_canfd_frame_t(id, 255, 190, 0, len, data));
                Require(input.Length == initialLength, "Manual session consumed a different CAN bus");
                Receive(MAVLink.MAVLINK_MSG_ID.CANFD_FRAME, new MAVLink.mavlink_canfd_frame_t(id, 255, 190, 1, len, data));
                Require(decoded.Wait(5000), "Manual CAN FD path lost the original DLC, transfer tail or FD type");
                var classic = new MAVLink.mavlink_can_frame_t(id, 255, 190, 1, 8,
                    new byte[] { 0xe6, 0x17, 0, 0, 0x7a, 0x42, 0x66, 0x80 });
                Receive(MAVLink.MAVLINK_MSG_ID.CAN_FRAME, classic);
                Require(otherFrames == 1, "Manual tool replaced an existing CAN observer");
            }
            if (changeAircraft) MainV2.comPort = replacement;
            if (disposeDirectly) tool.Dispose();
            else if (!changeAircraft) tool.Disconnect();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 1300)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            if (!disposeDirectly) tool.Disconnect();
            link.UnSubscribeToPacketType(observer);
            Require(misdirected == 0 && subs.Count == baseline, "Manual tool wrote to replacement aircraft or kept a subscription");
        }
    }

    private static void FdWireFormat()
    {
        var encoder = new Can { SourceNode = 92 };
        var decoder = new Can();
        byte[] expectedData = null;
        int received = 0;
        decoder.MessageReceived += (frame, message, tid) =>
        {
            var file = message as Can.uavcan_protocol_file_Read_res;
            Require(frame.FDCan && tid == 5 && file != null && file.data_len == expectedData.Length &&
                    file.data.Take(file.data_len).SequenceEqual(expectedData), "FD transfer did not round-trip");
            received++;
        };
        // Reference transfers from the board's native libcanard with CANARD_ENABLE_CANFD.
        // These independently cover a padded single frame and a padded multi-frame CRC.
        string[] nativeSingle = { "B103003DCB00000E00810182028303840485058606870000C5" };
        string[] nativeMulti = {
            "B103003DCFFE98000059008101820283038404850586068707880889098A0A8B0B8C0C8D0D8E0E8F0F90109111921293139414951596169717981899199A1A9B1B9C1C9D85",
            "B103003DCE1D9E1E9F1FA020A121A222A323A424A525A626A727A828A929AA2AAB2BAC2C8000000000000000000000000000000065"
        };
        for (int i = 0; i <= 256; i++)
        {
            expectedData = Enumerable.Range(1, i).Select(x => (byte)x).ToArray();
            var file = new Can.uavcan_protocol_file_Read_res { data = expectedData, data_len = (ushort)i };
            var lines = encoder.PackageMessageSLCAN(3, 16, 5, file, true)
                .Split(new[] { '\r' }, StringSplitOptions.RemoveEmptyEntries);
            if (i == 14 || i == 89)
                Require(lines.SequenceEqual(i == 14 ? nativeSingle : nativeMulti), "Wire bytes differ from native libcanard");
            foreach (var line in lines) decoder.ReadMessageSLCAN(line);
            Require(received == i + 1, "FD decoder dropped payload length " + i);
        }
        Console.WriteLine("PASS: 257 single/multi-frame CAN FD payload lengths, two independent libcanard wire captures");
    }

    private static void ContinuousFuel(int transfers, int reconnects)
    {
        using (var session = new FlightSession(true))
        {
            for (int reconnect = 0; reconnect < reconnects; reconnect++)
            {
                session.Wire.Close();
                Require(float.IsNaN(session.Link.MAV.cs.fuel_percent), "Disconnect retained stale fuel");
                session.Connect();
                Require(float.IsNaN(session.Link.MAV.cs.fuel_percent), "Reconnect before first sample retained stale fuel");
                for (int i = reconnect; i < transfers; i += reconnects)
                {
                    session.ReceiveFuel();
                    Require(session.Link.MAV.cs.fuel_percent == 62.5f, "Continuous firmware transfer dropped");
                }
            }
        }
        Console.WriteLine("PASS: " + transfers + " firmware transfers / " + (3 * transfers) + " serial CAN frames / " + reconnects + " reconnects");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            using (var session = new FlightSession(true))
            {
                session.ReceiveFuel();
                Require(session.Link.MAV.cs.fuel_percent == 62.5f, "PCB3 firmware capture did not survive the live MAVLink reader");
                Console.WriteLine("PASS: firmware reference transfer decoded from the serial stream");
            }
            AutoDiscover(true);
            AutoDiscover(false);
            ConfiguredBusAndManualModes();
            NoSensorAndReplay();
            ReplaceTransport();
            ExistingForwarder();
            RejectedRequest();
            int transfers = args.Length == 0 ? 100 : int.Parse(args[0]);
            int reconnects = args.Length <= 1 ? 4 : int.Parse(args[1]);
            Require(transfers >= reconnects && reconnects > 0, "Expected at least one transfer per reconnect");
            ContinuousFuel(transfers, reconnects);
            FdWireFormat();
            int toolCycles = args.Length <= 2 ? 1 : int.Parse(args[2]);
            for (int i = 0; i < toolCycles; i++)
                ManualToolHandover(i % 2 == 0, i % 4 >= 2);
            Console.WriteLine("PASS: " + toolCycles + " manual tool cycles, FD on selected bus, observers preserved, no outgoing traffic to replacement");
            Console.WriteLine("PASS: pre-connected and later-connected flight page found 62.5% on CAN2/node 92 via the serial MAVLink reader");
            Console.WriteLine("PASS: configured and manual buses, source retention, passive mode, tool handover, no sensor, replay, read-only and disconnect");
            Console.WriteLine("PASS: only a rejection addressed to this ground station is reported");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
