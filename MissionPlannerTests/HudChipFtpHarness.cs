using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Utilities;
using Header = MissionPlanner.ArduPilot.Mavlink.MAVFtp.FTPPayloadHeader;
using Op = MissionPlanner.ArduPilot.Mavlink.MAVFtp.FTPOpcode;

internal static class HudChipFtpHarness
{
    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            var path = Path.Combine(args[0], name + (name == "FMTPlanner" ? ".exe" : ".dll"));
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try { Run(args[1]); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void Run(string profile)
    {
        Settings.CustomUserDataDirectory = profile;
        Settings.AppConfigName = "HudChipFtpTest";
        Settings.FileName = "hud-chip-ftp-test.xml";
        var type = typeof(MainV2).Assembly.GetType("MissionPlanner.FMT.FmtChipDetection", true);
        var cases = Enum.GetValues(typeof(Scenario)).Cast<Scenario>().Select(s => new Vehicle(type, s)).ToArray();
        try
        {
            // Exercise the real quiet period and retry timers on independent in-memory links.
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 12500)
            {
                foreach (var test in cases) test.Tick();
                if (timer.ElapsedMilliseconds >= 8500 && cases.All(c => c.Complete)) break;
                Thread.Sleep(50);
            }
            foreach (var test in cases) test.Verify();
        }
        finally { foreach (var test in cases) test.Dispose(); }
        RadioReconnect();
    }

    // A radio can stay open while the airframe is replaced. Reuse the same MAVState, SYSID,
    // component, legacy UID and version number so only the real packets distinguish A and B.
    private static void RadioReconnect()
    {
        const byte sysid = 37, compid = 1;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var type = typeof(MainV2).Assembly.GetType("MissionPlanner.FMT.FmtMainChipModel", true);
        var refresh = (Action<MAVLinkInterface>)type.GetMethod("Refresh", flags)
            .CreateDelegate(typeof(Action<MAVLinkInterface>));
        var manual = type.GetProperty("Model", flags);
        string Text(string name) => (string)type.GetProperty(name, flags).GetValue(null);
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Radio reconnect: " + message +
                " (" + Text("DisplayModel") + " / " + Text("DisplayFirmware") + ")");
        }

        var parse = new MAVLink.MavlinkParse();
        var outbound = new ConcurrentQueue<byte[]>();
        using (var stream = new CommsInjection())
        using (var link = new MAVLinkInterface { BaseStream = stream, sysidcurrent = sysid, compidcurrent = compid })
        {
            MainV2.comPort = link;
            stream.WriteCallback += (sender, bytes) => outbound.Enqueue(bytes.ToArray());
            void Receive(MAVLink.MAVLINK_MSG_ID id, object payload)
            {
                stream.AppendBuffer(parse.GenerateMAVLinkPacket20(id, payload, false, sysid, compid));
                var message = link.readPacket();
                Check(message != null && message.msgid == (uint)id, "Could not parse " + id);
            }
            void Heartbeat(MAVLink.MAV_TYPE frame) =>
                Receive(MAVLink.MAVLINK_MSG_ID.HEARTBEAT, new MAVLink.mavlink_heartbeat_t
                {
                    type = (byte)frame, autopilot = (byte)MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA, mavlink_version = 3
                });
            void Version(byte serial) =>
                Receive(MAVLink.MAVLINK_MSG_ID.AUTOPILOT_VERSION, new MAVLink.mavlink_autopilot_version_t
                {
                    flight_sw_version = 0x040703ff, uid = serial == 0 ? 0UL : 7UL, uid2 = Enumerable.Repeat(serial, 18).ToArray(),
                    flight_custom_version = new byte[8], middleware_custom_version = new byte[8], os_custom_version = new byte[8]
                });
            void Reconnect(MAVLink.MAV_TYPE frame, byte serial)
            {
                link.MAV.lastvalidpacket = DateTime.UtcNow.AddSeconds(-5);
                refresh(link);
                Check(Text("DisplayModel") == "" && Text("DisplayFirmware") == "", "Stale data after timeout");
                Heartbeat(frame);
                for (int i = 0; i < 100; i++)
                {
                    refresh(link);
                    Check(Text("DisplayModel") != "Airframe A" && Text("DisplayModel") != "STM32H743" &&
                        !Text("DisplayFirmware").Contains("4.7.3"), "Stale data while waiting for fresh UID");
                    if (i >= 5 && !outbound.IsEmpty) break;
                    Thread.Sleep(15);
                }
                Check(outbound.TryDequeue(out var bytes) && outbound.IsEmpty, "Expected one version request");
                using (var memory = new MemoryStream(bytes))
                {
                    var msg = parse.ReadPacket(memory);
                    Check(msg != null && msg.msgid == (uint)MAVLink.MAVLINK_MSG_ID.AUTOPILOT_VERSION_REQUEST,
                        "Unexpected command during reconnect");
                    var request = msg.ToStructure<MAVLink.mavlink_autopilot_version_request_t>();
                    Check(request.target_system == sysid && request.target_component == compid, "Wrong request target");
                }
                Version(serial);
                refresh(link);
                Check(outbound.IsEmpty, "Unexpected command after UID reply");
            }

            Heartbeat(MAVLink.MAV_TYPE.QUADROTOR);
            // OnMAVDetected schedules unrelated camera and gimbal discovery at the same 2 s
            // mark as the retry. This fake autopilot has neither peripheral.
            link.MAV.Camera = null;
            link.MAV.GimbalManager = null;
            Version(0xA1);
            link.MAV.VersionString = "ArduCopter V4.7.3 (abc12345)";
            link.MAV.SerialString = "AIDC STM32H743";
            refresh(link);
            manual.SetValue(null, "Airframe A");
            Check(Text("DisplayModel") == "Airframe A" && Text("DisplayFirmware") == "ArduCopter V4.7.3" &&
                outbound.IsEmpty, "First board was not identified");
            Reconnect(MAVLink.MAV_TYPE.FIXED_WING, 0xB2);
            Check(Text("Model") == "" && Text("DisplayModel") != "STM32H743" &&
                Text("DisplayFirmware") == "ArduPlane V4.7.3", "Board B inherited board A metadata");
            Reconnect(MAVLink.MAV_TYPE.QUADROTOR, 0xA1);
            Check(Text("DisplayModel") == "Airframe A" && Text("DisplayFirmware") == "ArduCopter V4.7.3",
                "Board A was not restored");
            Console.WriteLine("PASS same-SYSID radio reconnect A / B / A, one targeted version request per switch");

            // Ignore the legacy request and respond only to the modern read-only message query.
            link.MAV.lastvalidpacket = DateTime.UtcNow.AddSeconds(-5);
            refresh(link);
            Heartbeat(MAVLink.MAV_TYPE.QUADROTOR);
            refresh(link);
            Check(SpinWait.SpinUntil(() => !outbound.IsEmpty, 1000) && outbound.TryDequeue(out _),
                "Missing initial version query");
            Thread.Sleep(2050);
            Heartbeat(MAVLink.MAV_TYPE.QUADROTOR);
            refresh(link);
            Check(SpinWait.SpinUntil(() => !outbound.IsEmpty, 1000), "Missing fallback version query");
            Check(outbound.TryDequeue(out var fallback) && outbound.IsEmpty, "Repeated fallback query");
            using (var memory = new MemoryStream(fallback))
            {
                var msg = parse.ReadPacket(memory);
                Check(msg.msgid == (uint)MAVLink.MAVLINK_MSG_ID.COMMAND_LONG, "Unexpected retry message");
                var request = msg.ToStructure<MAVLink.mavlink_command_long_t>();
                Check(request.command == (ushort)MAVLink.MAV_CMD.REQUEST_MESSAGE &&
                    request.param1 == (float)MAVLink.MAVLINK_MSG_ID.AUTOPILOT_VERSION &&
                    request.target_system == sysid && request.target_component == compid,
                    "Retry must only request AUTOPILOT_VERSION from the selected target");
            }
            Version(0xA1);
            refresh(link);
            Check(Text("DisplayModel") == "Airframe A" && outbound.IsEmpty, "Failed to resume after retry");
            Console.WriteLine("PASS same-UID radio recovery after dropped version reply");

            // A's ChibiOS serial encodes its UID2. B has no UID and has not sent a serial.
            link.MAV.SoftwareVersions = "ChibiOS: 1234abcd";
            link.MAV.SerialString = "STM32H743 A1A1A1A1 A1A1A1A1 A1A1A1A1";
            refresh(link);
            Reconnect(MAVLink.MAV_TYPE.FIXED_WING, 0);
            Check(Text("Model") == "" && Text("DisplayModel") == "主晶片未識別" &&
                Text("DisplayFirmware") == "ArduPlane V4.7.3" &&
                !(bool)type.GetProperty("HasUid", flags).GetValue(null), "Reused an expired ChibiOS serial");
            link.MAV.SerialString = "STM32F765 12345678 01234567 23456789";
            refresh(link);
            Check(Text("DisplayModel") == "STM32F765" && (bool)type.GetProperty("HasUid", flags).GetValue(null),
                "Did not accept a fresh serial after reconnect");
            Console.WriteLine("PASS no UID after radio switch, discarded old ChibiOS serial and accepted a new one");
        }
    }

    private enum Scenario { Success, SwitchUid, MissingFile, ReadNak, WrongSession, WrongSequence, Timeout, OtherTransfer, Unsupported, PortInUse }

    private sealed class Vehicle : IDisposable
    {
        private readonly Scenario scenario;
        private readonly IDisposable detector;
        private readonly Func<MAVLinkInterface, MAVState, string, string> update;
        private readonly MAVLinkInterface link = new MAVLinkInterface();
        private readonly CommsInjection stream = new CommsInjection();
        private readonly ConcurrentQueue<byte[]> outbound = new ConcurrentQueue<byte[]>();
        private readonly MAVLink.MavlinkParse parse = new MAVLink.MavlinkParse();
        private readonly byte sysid;
        private int opened, reads, closed, ticks;
        private byte session;
        private bool switched;
        private string model;

        public Vehicle(Type type, Scenario scenario)
        {
            this.scenario = scenario;
            detector = (IDisposable)Activator.CreateInstance(type, true);
            update = (Func<MAVLinkInterface, MAVState, string, string>)type
                .GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance)
                .CreateDelegate(typeof(Func<MAVLinkInterface, MAVState, string, string>), detector);
            sysid = (byte)(17 + (int)scenario);
            link.BaseStream = stream;
            link.sysidcurrent = sysid;
            link.compidcurrent = 1;
            link.MAV.mavlinkv2 = true;
            link.MAV.cs.uid = 1;
            link.MAV.apname = MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA;
            link.MAV.SerialString = "Custom-Flight-Controller";
            if (scenario != Scenario.Unsupported) link.MAV.cs.capabilities |= (uint)MAVLink.MAV_PROTOCOL_CAPABILITY.FTP;
            if (scenario == Scenario.PortInUse) link.giveComport = true;
            stream.WriteCallback += (sender, bytes) => outbound.Enqueue(bytes.ToArray());
        }

        private void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(scenario + ": " + message);
        }

        private void Poll()
        {
            link.MAV.lastvalidpacket = DateTime.UtcNow;
            model = update(link, link.MAV, "UID_" + link.MAV.cs.uid.ToString("X16"));
            if (!string.IsNullOrEmpty(model))
                Require(scenario == Scenario.Success && model == "STM32H743" ||
                    scenario == Scenario.SwitchUid && switched && model == "STM32F765", "Stale or invalid MCU " + model);
        }

        public void Tick()
        {
            if (scenario == Scenario.OtherTransfer && ticks++ % 10 == 0)
                Receive(new Header { opcode = Op.kRspAck, req_opcode = Op.kCmdReadFile, session = 7, seq_number = 38,
                    data = Encoding.ASCII.GetBytes("MCU STM32H7xx STM32H753xx\n") });
            Poll();
            if (!outbound.TryDequeue(out var bytes)) return;
            using (var memory = new MemoryStream(bytes))
            {
                var msg = parse.ReadPacket(memory);
                Require(msg != null && msg.msgid == (uint)MAVLink.MAVLINK_MSG_ID.FILE_TRANSFER_PROTOCOL,
                    "Unexpected outbound command");
                var packet = msg.ToStructure<MAVLink.mavlink_file_transfer_protocol_t>();
                Require(packet.target_system == sysid && packet.target_component == 1, "Wrong target");
                Serve(packet.payload);
            }
        }

        private void Serve(Header request)
        {
            // Split the MCU directive between blocks and put a misleading peripheral model first.
            string prefix = scenario == Scenario.Success ? "# IOMCU STM32F103".PadRight(145) + "\n" : "# Unknown board\n";
            byte[] file = Encoding.ASCII.GetBytes(prefix + (switched ? "MCU STM32F7xx STM32F765xx\n" : "MCU STM32H7xx STM32H743xx\n"));
            var response = new Header { opcode = Op.kRspAck, req_opcode = request.opcode,
                seq_number = (ushort)(request.seq_number + 1), session = request.session, offset = request.offset };
            switch (request.opcode)
            {
                case Op.kCmdOpenFileRO:
                    opened++;
                    Require(request.session != 0 && Encoding.ASCII.GetString(request.data, 0, request.size).TrimEnd('\0')
                        == "@ROMFS/hwdef.dat", "Unexpected session or path");
                    session = request.session;
                    if (scenario == Scenario.Timeout) return;
                    if (scenario == Scenario.MissingFile)
                    {
                        response.opcode = Op.kRspNak;
                        response.data = new byte[] { 10 }; // FileNotFound
                    }
                    else response.data = BitConverter.GetBytes(file.Length);
                    break;
                case Op.kCmdReadFile:
                    reads++;
                    Require(request.session == session && request.offset == (scenario == Scenario.Success && reads == 2 ? 160 : 0)
                        && request.size > 0 && request.size <= 160, "Invalid read");
                    response.data = file.Skip((int)request.offset).Take(request.size).ToArray();
                    if (scenario == Scenario.ReadNak)
                    {
                        response.opcode = Op.kRspNak;
                        response.data = new byte[] { 6 }; // EOF
                    }
                    if (scenario == Scenario.WrongSession) response.session++;
                    if (scenario == Scenario.WrongSequence) response.seq_number++;
                    if (scenario == Scenario.SwitchUid && !switched)
                    {
                        // Same sysid and transport. Deliver A's reply only after the UI has switched to B.
                        switched = true;
                        link.MAV.cs.uid = 2;
                        Poll();
                    }
                    break;
                case Op.kCmdTerminateSession:
                    closed++;
                    Require(request.session == session && reads > 0, "Closed an unrelated session");
                    break;
                default: throw new Exception("Unexpected MAVFTP command " + request.opcode);
            }
            Receive(response);
        }

        private void Receive(Header response)
        {
            stream.AppendBuffer(parse.GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.FILE_TRANSFER_PROTOCOL,
                new MAVLink.mavlink_file_transfer_protocol_t { target_system = MAVLinkInterface.gcssysid,
                    target_component = 190, payload = response }, false, sysid, 1));
            var received = link.readPacket();
            Require(received != null && received.msgid == (uint)MAVLink.MAVLINK_MSG_ID.FILE_TRANSFER_PROTOCOL,
                "Bad simulated response");
        }

        public bool Complete => scenario != Scenario.Success && scenario != Scenario.SwitchUid ||
            !string.IsNullOrEmpty(model) && closed == 1;

        public void Verify()
        {
            var stats = $"open={opened}, read={reads}, close={closed}, model={model}";
            bool expected;
            switch (scenario)
            {
                case Scenario.Success: expected = opened == 1 && reads == 2 && model == "STM32H743"; break;
                case Scenario.SwitchUid: expected = opened == 2 && reads == 2 && model == "STM32F765"; break;
                case Scenario.MissingFile: expected = opened == 1 && reads == 0 && closed == 0; break;
                case Scenario.ReadNak: expected = opened == 1 && reads == 1 && closed == 1; break;
                case Scenario.WrongSession: expected = opened == 1 && reads == 1 && closed == 0; break;
                case Scenario.WrongSequence: expected = opened == 1 && reads == 2 && closed == 1; break;
                case Scenario.Timeout: expected = opened >= 1 && opened <= 2 && reads == 0 && closed == 0; break;
                default: expected = opened == 0 && reads == 0 && closed == 0; break;
            }
            Require(Complete && expected && outbound.IsEmpty, stats);
            Console.WriteLine("PASS MAVFTP " + scenario + " " + stats);
        }

        public void Dispose()
        {
            detector.Dispose();
            link.Dispose();
        }
    }
}
