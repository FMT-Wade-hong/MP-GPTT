using MissionPlanner.Comms;
using System;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Header = MissionPlanner.ArduPilot.Mavlink.MAVFtp.FTPPayloadHeader;
using Op = MissionPlanner.ArduPilot.Mavlink.MAVFtp.FTPOpcode;

namespace MissionPlanner.FMT
{
    // Owned by the UI thread. A worker only returns a result to the connection which started it.
    internal sealed class FmtChipDetection : IDisposable
    {
        private static readonly Regex Chip = new Regex(
            @"(?<![a-z0-9])(?<model>STM32[a-z]\d[0-9a-wyz]\d)(?:xx|[a-wyz][a-z0-9]{1,5})?(?![a-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex MainBanner = new Regex(
            @"^\s*(?:(?:Main\s+)?MCU\b|FMU\b|STM32|Board\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private const uint FtpId = (uint)MAVLink.MAVLINK_MSG_ID.FILE_TRANSFER_PROTOCOL;
        private static int nextSession = Environment.TickCount;

        private MAVLinkInterface link;
        private ICommsSerial stream;
        private MAVState vehicle;
        private string uid, lastSerial, model = "";
        private DateTime lastStatus, idleSince;
        private MAVLink.MAVLinkMessage lastFtp;
        private CancellationTokenSource cancel;
        private Task<string> probe;

        internal static string ExtractModel(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("IOMCU", StringComparison.OrdinalIgnoreCase) >= 0)
                return "";
            // Discard the generic family (STM32H7xx) and the wildcard suffix of STM32H743xx.
            var match = Chip.Match(text);
            return match.Success ? match.Groups["model"].Value.ToUpperInvariant() : "";
        }

        internal string Update(MAVLinkInterface current, MAVState target, string identity)
        {
            try
            {
                var now = DateTime.UtcNow;
                var source = FmtChipIdentity.For(target);
                if (link != current || vehicle != target || stream != current.BaseStream || uid != identity)
                {
                    Reset();
                    link = current;
                    vehicle = target;
                    stream = current.BaseStream;
                    uid = identity;
                    idleSince = now;
                    lastStatus = source.IgnoreStatusThrough;
                }

                if (model.Length != 0) return model;
                var serial = source.CurrentSerial(target);
                if (lastSerial != serial)
                {
                    lastSerial = serial;
                    model = ExtractModel(lastSerial);
                }
                var messages = target.cs.messages;
                if (messages != null && model.Length == 0)
                {
                    lock (messages)
                    {
                        for (int i = messages.Count - 1; i >= 0 && i >= messages.Count - 48; --i)
                        {
                            var item = messages[i];
                            if (item.time <= lastStatus) break;
                            if (item.message == null || !MainBanner.IsMatch(item.message)) continue;
                            model = ExtractModel(item.message);
                            if (model.Length != 0) break;
                        }
                        if (messages.Count > 0) lastStatus = messages[messages.Count - 1].time;
                    }
                }
                if (model.Length != 0)
                {
                    cancel?.Cancel();
                    return model;
                }
                if (probe != null)
                {
                    if (probe.Status == TaskStatus.RanToCompletion) model = probe.Result;
                    return model;
                }

                var packet = target.getPacketLast(FtpId);
                if (packet != lastFtp || !Available(current, target))
                {
                    lastFtp = packet;
                    idleSince = now;
                }
                else if ((now - idleSince).TotalMilliseconds >= 3500)
                {
                    // Parameter FTP may leave an idle handle open for three seconds.
                    cancel = new CancellationTokenSource();
                    var token = cancel.Token;
                    var transport = stream;
                    probe = Task.Run(() => ReadDefinition(current, target, transport, packet, token));
                }
            }
            catch (Exception ex)
            {
                // A disappearing link must never interrupt the HUD binding loop.
                Debug.WriteLine(ex.Message);
            }
            return model;
        }

        private static bool Available(MAVLinkInterface port, MAVState mav)
        {
            return !port.ReadOnly && !port.logreadmode && !port.giveComport && !port.IsParameterListLoading &&
                mav.apname == MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA &&
                (mav.cs.capabilities & (uint)MAVLink.MAV_PROTOCOL_CAPABILITY.FTP) != 0 &&
                port.BaseStream?.IsOpen == true && port.MAV == mav;
        }

        // MAVFtp.GetFile resets ALL sessions. Instead use one private, non-zero session and
        // just the prefix of ArduPilot's expanded hardware definition, never a burst or reset.
        private static string ReadDefinition(MAVLinkInterface port, MAVState mav, ICommsSerial transport,
            MAVLink.MAVLinkMessage previous, CancellationToken token)
        {
            try
            {
                int id = Interlocked.Increment(ref nextSession) & 0x3fff;
                byte session = (byte)(128 + id % 126);
                ushort sequence = (ushort)(0x8000 + id);
                var serial = mav.cs.uid2;
                var legacy = mav.cs.uid;
                bool interrupted = false;
                bool Active() => !interrupted && !token.IsCancellationRequested && port.BaseStream == transport &&
                    mav.cs.uid2 == serial && mav.cs.uid == legacy && Available(port, mav);

                Header? Request(Op op, uint offset = 0, byte size = 0, byte[] data = null)
                {
                    var request = new Header
                    {
                        opcode = op, session = session, seq_number = sequence, offset = offset,
                        size = size, data = data
                    };
                    sequence += 2; // The intervening sequence belongs to the ACK.
                    var message = new MAVLink.mavlink_file_transfer_protocol_t
                    {
                        target_system = mav.sysid, target_component = mav.compid, payload = request
                    };
                    for (int attempt = 0; attempt < 2 && Active(); attempt++)
                    {
                        if (mav.getPacketLast(FtpId) != previous) return null;
                        port.sendPacket(message, mav.sysid, mav.compid);
                        if (op == Op.kCmdTerminateSession) return null;
                        var timer = Stopwatch.StartNew();
                        while (timer.ElapsedMilliseconds < 900 && Active())
                        {
                            var packet = mav.getPacketLast(FtpId);
                            if (packet == null || packet == previous) { Thread.Sleep(25); continue; }
                            previous = packet;
                            var response = packet.ToStructure<MAVLink.mavlink_file_transfer_protocol_t>();
                            Header reply = response.payload;
                            if (response.target_system != MAVLinkInterface.gcssysid ||
                                response.target_component != (byte)MAVLink.MAV_COMPONENT.MAV_COMP_ID_MISSIONPLANNER ||
                                reply.session != session)
                            {
                                interrupted = true;
                                return null;
                            }
                            if (reply.req_opcode != op || reply.seq_number != request.seq_number + 1) continue;
                            if (reply.opcode != Op.kRspAck || reply.size > reply.data.Length ||
                                (op == Op.kCmdReadFile && (reply.offset != offset || reply.size > size))) return null;
                            return reply;
                        }
                    }
                    return null;
                }

                var opened = Request(Op.kCmdOpenFileRO, data: Encoding.ASCII.GetBytes("@ROMFS/hwdef.dat"));
                if (!opened.HasValue) return "";
                try
                {
                    if (opened.Value.size != 4) return "";
                    uint length = BitConverter.ToUInt32(opened.Value.data, 0);
                    var prefix = new StringBuilder();
                    for (int n = 0; n < 6 && prefix.Length < length; n++)
                    {
                        var offset = (uint)prefix.Length;
                        var block = Request(Op.kCmdReadFile, offset, (byte)Math.Min(160u, length - offset));
                        if (!block.HasValue || block.Value.size == 0) break;
                        prefix.Append(Encoding.ASCII.GetString(block.Value.data, 0, block.Value.size));
                        var text = prefix.ToString();
                        // Only top-level MCU directives identify the main processor, not peripheral defines.
                        var complete = prefix.Length == length ? text : text.Substring(0, text.LastIndexOf('\n') + 1);
                        var line = Regex.Match(complete, @"(?m)^[ \t]*MCU[ \t]+[^#\r\n]+");
                        if (line.Success) return ExtractModel(line.Value);
                    }
                }
                finally { Request(Op.kCmdTerminateSession); }
            }
            catch (Exception ex) { Debug.WriteLine(ex.Message); }
            return "";
        }

        internal void Reset()
        {
            cancel?.Cancel();
            cancel?.Dispose();
            cancel = null;
            probe = null;
            link = null;
            stream = null;
            vehicle = null;
            lastFtp = null;
            uid = lastSerial = null;
            lastStatus = DateTime.MinValue;
            model = "";
        }

        public void Dispose() => Reset();
    }
}
