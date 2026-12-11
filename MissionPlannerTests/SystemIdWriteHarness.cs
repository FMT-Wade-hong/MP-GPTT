using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Utilities;
using static MAVLink;

internal static class SystemIdWriteHarness
{
    const byte Old = 1, Next = 54, Component = 1;
    const string Id = "MAV_SYSID", OldName = "SYSID_THISMAV", Normal = "MAV_GCS_SYSID";
    const MAV_PARAM_TYPE Type = MAV_PARAM_TYPE.INT16;

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try
        {
            Run(args.Contains("--baseline"), args.Skip(1).FirstOrDefault(arg => arg != "--baseline"));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    // Use the production packet encoder, reader and subscription paths. No serial port or socket.
    sealed class Vehicle : IDisposable
    {
        internal readonly MAVLinkInterface Link = new MAVLinkInterface();
        internal readonly CommsInjection Wire = new CommsInjection();
        readonly MavlinkParse parser = new MavlinkParse();
        readonly MAVState original;
        readonly int subscriptions;
        readonly string name;
        internal int Sets, Reads;
        internal Action OnSet, OnRead;
        Exception wireFailure;

        internal Vehicle(string parameter = Id)
        {
            name = parameter;
            Link.BaseStream = Wire;
            Heartbeat(Old);
            original = Link.MAV;
            Check(original.sysid == Old && original.compid == Component &&
                original.apname == MAV_AUTOPILOT.ARDUPILOTMEGA, "ArduPilot vehicle did not initialize");
            original.param[name] = new MAVLinkParam(name, BitConverter.GetBytes((float)Old), MAV_PARAM_TYPE.REAL32, Type, Old);
            original.param_types[name] = Type;
            original.param["TEST_KEEP"] = new MAVLinkParam("TEST_KEEP", 19, MAV_PARAM_TYPE.REAL32);
            subscriptions = ParamSubscriptions();
            Wire.WriteCallback += (s, bytes) =>
            {
                try
                {
                    var frame = bytes.ToArray();
                    var packet = new MAVLinkMessage(frame);
                    // MAVLink 2 signatures follow the CRC and are not part of its input.
                    var crc = MavlinkCRC.crc_calculate(frame, frame.Length - 2 - (packet.sig?.Length ?? 0));
                    Check(MavlinkCRC.crc_accumulate(MAVLINK_MESSAGE_INFOS.GetMessageInfo(packet.msgid).crc, crc)
                        == packet.crc16, "Invalid outgoing CRC");
                    if (packet.msgid == (uint)MAVLINK_MSG_ID.PARAM_SET || packet.msgid == (uint)MAVLINK_MSG_ID.PARAM_REQUEST_READ)
                        Check(!original.signing || packet.sig != null, "Missing signature on outgoing parameter request");
                    if (packet.msgid == (uint)MAVLINK_MSG_ID.PARAM_SET)
                    {
                        var request = packet.ToStructure<mavlink_param_set_t>();
                        Sets++;
                        Check(request.target_system == Old && request.target_component == Component &&
                            Encoding.ASCII.GetString(request.param_id).TrimEnd('\0') == name &&
                            request.param_type == (byte)Type && request.param_value == Next,
                            "Wrong PARAM_SET target, name, type or value");
                        OnSet?.Invoke();
                    }
                    else if (packet.msgid == (uint)MAVLINK_MSG_ID.PARAM_REQUEST_READ)
                    {
                        var request = packet.ToStructure<mavlink_param_request_read_t>();
                        Reads++;
                        Check(request.target_system == Next && request.target_component == Component &&
                            request.param_index == -1 && Encoding.ASCII.GetString(request.param_id).TrimEnd('\0') == name,
                            "Unexpected readback target, name or index");
                        OnRead?.Invoke();
                    }
                    else if (packet.msgid == (uint)MAVLINK_MSG_ID.COMMAND_LONG)
                    {
                        var command = (MAV_CMD)packet.ToStructure<mavlink_command_long_t>().command;
                        // New MAVState objects can also trigger device discovery queries.
                        Check(command == MAV_CMD.DO_SEND_BANNER || command == MAV_CMD.REQUEST_MESSAGE,
                            "Unexpected command " + command);
                    }
                    else throw new Exception("Unexpected packet " + packet.msgid);
                }
                catch (Exception e) { wireFailure = e; }
            };
        }

        internal void Heartbeat(byte system)
        {
            Wire.AppendBuffer(parser.GenerateMAVLinkPacket20(MAVLINK_MSG_ID.HEARTBEAT, new mavlink_heartbeat_t
            {
                autopilot = (byte)MAV_AUTOPILOT.ARDUPILOTMEGA, type = (byte)MAV_TYPE.GROUND_ROVER,
                mavlink_version = 3
            }, false, system, Component));
            Link.readPacketAsync().GetAwaiter().GetResult();
        }

        internal void EnableSigning()
        {
            // An ephemeral test key for this in-memory connection only.
            var field = typeof(MAVState).GetField("signingKey", BindingFlags.NonPublic | BindingFlags.Instance);
            parser.signingKey = new byte[32];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(parser.signingKey);
            field.SetValue(original, parser.signingKey);
            field.SetValue(Link.MAVlist[Next, Component], parser.signingKey);
            original.signing = true;
        }

        internal void Reply(byte system, byte component = Component, string key = null, float value = Next,
            MAV_PARAM_TYPE type = Type, bool v1 = false, bool sign = false)
        {
            var id = new byte[16];
            Encoding.ASCII.GetBytes(key ?? name).CopyTo(id, 0);
            var response = new mavlink_param_value_t { param_id = id, param_value = value,
                param_type = (byte)type, param_count = 1186, param_index = ushort.MaxValue };
            Wire.AppendBuffer(v1 ? parser.GenerateMAVLinkPacket10(MAVLINK_MSG_ID.PARAM_VALUE, response, system, component)
                                 : parser.GenerateMAVLinkPacket20(MAVLINK_MSG_ID.PARAM_VALUE, response, sign, system, component));
        }

        int ParamSubscriptions()
        {
            var list = (IEnumerable)typeof(MAVLinkInterface).GetField("Subscriptions",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Link);
            return list.Cast<object>().Count(item =>
                (MAVLINK_MSG_ID)item.GetType().GetField("Item1").GetValue(item) == MAVLINK_MSG_ID.PARAM_VALUE);
        }

        internal bool Write(Func<bool> canContinue = null)
        {
            try
            {
                var result = canContinue == null ? Link.setParamAsync(Old, Component, name, Next) :
                    Link.setParamCheckedAsync(Old, Component, name, Next, true, canContinue);
                return result.GetAwaiter().GetResult();
            }
            finally
            {
                if (wireFailure != null) throw wireFailure;
                Check(!Link.giveComport && ParamSubscriptions() == subscriptions, "Port or subscription leaked");
                Check(Link.sysidcurrent == Old && Link.compidcurrent == Component && Link.MAV == original &&
                    Link.MAV.param["TEST_KEEP"].Value == 19, "Selected vehicle or other parameters changed");
                if (Link.MAVlist.Contains(Next, Component))
                    Check(!Link.MAVlist[Next, Component].param.ContainsKey("TEST_KEEP"), "Caches merged across vehicles");
            }
        }

        internal void Success()
        {
            Check(Write(), "Write returned false for " + name);
            var p = Link.MAV.param[name];
            Check(p.Value == Next && p.TypeAP == Type && p.default_value == Old,
                "Lost " + name + " value, type or default on the original vehicle");
        }

        internal void NoSuccess()
        {
            bool ok;
            try { ok = Write(); }
            catch (TimeoutException) { ok = false; }
            Check(!ok && Link.MAV.param[name].Value != Next, "Unconfirmed write was treated as a success");
        }

        public void Dispose() { Link.Dispose(); Wire.Dispose(); }
    }

    static void Run(bool baseline, string replyPath)
    {
        Settings.CustomUserDataDirectory = AppDomain.CurrentDomain.BaseDirectory;
        // Captured PARAM_VALUE only. The vehicle replied as 54/1 before its first new heartbeat.
        var frame = replyPath != null ? File.ReadAllBytes(replyPath) : new byte[]
        {
            0xFD, 0x19, 0x00, 0x00, 0xBE, 0x36, 0x01, 0x16, 0x00, 0x00,
            0x00, 0x00, 0x58, 0x42, 0xA2, 0x04, 0xFF, 0xFF,
            0x4D, 0x41, 0x56, 0x5F, 0x53, 0x59, 0x53, 0x49, 0x44,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x30, 0xEF
        };
        Check(frame.Length == 37 && frame[0] == 0xFD && frame[5] == Next && frame[6] == Component &&
            frame[7] == (byte)MAVLINK_MSG_ID.PARAM_VALUE && Encoding.ASCII.GetString(frame, 18, 16).TrimEnd('\0') == Id &&
            BitConverter.ToSingle(frame, 10) == Next && BitConverter.ToUInt16(frame, 14) == 1186 &&
            BitConverter.ToUInt16(frame, 16) == ushort.MaxValue && frame[34] == (byte)Type, "Unexpected PARAM_VALUE fixture");
        using (var v = new Vehicle())
        {
            v.OnSet = () => v.Reply(Old);
            v.Success();
            Check(v.Sets == 1 && v.Reads == 0, "Old ID acknowledgement caused duplicate traffic");
            Console.WriteLine("PASS original ID acknowledgement");
        }
        if (baseline)
        {
            using (var v = new Vehicle())
            {
                v.OnSet = () => v.Wire.AppendBuffer(frame);
                v.NoSuccess();
                Check(v.Sets > 1 && v.Reads == 0, "Baseline did not reproduce ignored new-ID replies");
                Console.WriteLine("BASELINE new ID acknowledged 54 but write failed after " + v.Sets + " PARAM_SET frames");
            }
            return;
        }
        foreach (var name in new[] { Id, OldName })
        using (var v = new Vehicle(name))
        {
            if (name == Id) v.OnSet = () => v.Wire.AppendBuffer(frame);
            else
            {
                // Discovery can create a placeholder even before seeing a single packet.
                Check(v.Link.MAVlist[Next, Component].param.Count == 0, "Unexpected pre-existing parameters");
                v.OnSet = () => v.Reply(Next, v1: true);
            }
            v.Success();
            Check(v.Sets == 1 && v.Reads == 0, "New ID acknowledgement caused duplicate traffic");
            var received = v.Link.MAVlist[Next, Component].param[name];
            Check(received?.Value == Next && received.TypeAP == Type, "Wrong pre-heartbeat numeric decoding");
            Console.WriteLine("PASS " + name + " from new ID on MAVLink " + (name == Id ? "2" : "1"));
        }
        using (var v = new Vehicle())
        {
            v.Link.MAV.param[Id] = new MAVLinkParam(Id, BitConverter.GetBytes((float)Next), MAV_PARAM_TYPE.REAL32, Type, Old);
            v.OnSet = () => v.Reply(Next);
            v.Success();
            Check(v.Sets == 1 && v.Reads == 0, "Cached ID caused false success without sending the request");
            Console.WriteLine("PASS stale value on original ID does not skip the write");
        }
        foreach (bool validReply in new[] { false, true })
        using (var v = new Vehicle())
        {
            v.OnSet = () =>
            {
                v.Reply(55);
                v.Reply(Next, 2);
                v.Reply(Next, key: "MAV_SYSID_GCS");
                if (validReply)
                {
                    v.Reply(Next, value: 53);
                    v.Reply(Next);
                }
            };
            if (validReply) v.Success();
            else v.NoSuccess();
            Check(v.Sets == 1 && (!validReply || v.Reads == 0), "Unexpected traffic after unrelated messages");
            Console.WriteLine("PASS unrelated system, component and name " + (validReply ? "before correct echo" : "without echo"));
        }
        foreach (bool wrongType in new[] { false, true })
        using (var v = new Vehicle())
        {
            v.OnSet = () => v.Reply(Next, value: wrongType ? Next : 53, type: wrongType ? MAV_PARAM_TYPE.REAL32 : Type);
            v.NoSuccess();
            Check(v.Sets == 1, "Invalid reply caused a duplicate ID change");
            Console.WriteLine("PASS incorrect " + (wrongType ? "type" : "value") + " from new ID");
        }
        using (var v = new Vehicle())
        {
            v.OnSet = () => v.Reply(Old, type: MAV_PARAM_TYPE.REAL32);
            v.NoSuccess();
            Check(v.Sets == 1 && v.Link.MAV.param_types[Id] == Type && v.Link.MAV.param[Id].TypeAP == Type,
                "Wrong type at original address damaged the next write");
            Console.WriteLine("PASS wrong type at original ID cannot replace cached parameter type");
        }
        using (var v = new Vehicle())
        {
            v.OnSet = () => v.Reply(Old, value: Old);
            v.NoSuccess();
            Check(v.Sets == 1, "Rejected ID was sent again");
            Console.WriteLine("PASS rejection at original ID");
        }
        using (var v = new Vehicle())
        {
            v.OnRead = () => v.Reply(Next);
            v.Success();
            Check(v.Sets == 1 && v.Reads == 1, "Missing echo must only trigger a read of the new ID");
            Console.WriteLine("PASS missing echo verified by readback without duplicate write");
        }
        using (var v = new Vehicle())
        {
            v.NoSuccess();
            Check(v.Sets == 1 && v.Reads == 1, "Unexpected traffic while ID change was unconfirmed");
            Console.WriteLine("PASS no response remains unconfirmed");
        }
        using (var v = new Vehicle())
        {
            v.Heartbeat(Next);
            v.OnSet = v.OnRead = () => v.Reply(Next);
            v.NoSuccess();
            Check(v.Sets == 1 && v.Reads == 0, "Expected a single write and no readback from another vehicle");
            Console.WriteLine("PASS existing vehicle with matching ID cannot confirm another vehicle's change");
        }
        foreach (bool signedReply in new[] { false, true })
        using (var v = new Vehicle())
        {
            v.EnableSigning();
            v.OnSet = () => v.Reply(Next, sign: signedReply);
            if (signedReply) v.Success();
            else v.NoSuccess();
            Check(v.Sets == 1 && v.Reads == (signedReply ? 0 : 1), "Unexpected traffic on signed connection");
            Console.WriteLine("PASS signed link " + (signedReply ? "accepts signed" : "rejects unsigned") + " reply from new ID");
        }
        foreach (var name in new[] { Normal, "MAV_GCS_SYSID_HI" })
        using (var v = new Vehicle(name))
        {
            v.OnSet = () => v.Reply(v.Sets == 1 ? Next : Old);
            v.Success();
            Check(v.Sets == 2 && v.Reads == 0, "Ordinary parameter accepted wrong source or lost retry");
            Console.WriteLine("PASS " + name + " retains strict targeting and normal retry");
        }
        using (var v = new Vehicle())
        {
            try { v.Write(() => false); throw new Exception("Early cancellation ignored"); }
            catch (OperationCanceledException) { }
            Check(v.Sets == 0 && v.Reads == 0, "Request transmitted after cancellation");
            try { v.Write(() => v.Sets == 0); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { }
            Check(v.Sets == 1 && v.Reads == 0, "Cancellation caused more traffic");
            Console.WriteLine("PASS cancellation releases both subscriptions and the port");
        }
        using (var v = new Vehicle())
        {
            v.OnSet = v.Wire.Close;
            try { v.Write(); throw new Exception("Disconnected stream treated as successful"); }
            catch (IOException) { }
            Check(v.Sets == 1 && v.Reads == 0, "Attempted to retry on a disconnected stream");
            Console.WriteLine("PASS disconnect aborts the write and releases subscriptions");
        }
    }
}
