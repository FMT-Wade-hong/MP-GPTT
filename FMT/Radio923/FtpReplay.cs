#if FMT_RADIO923_REPLAY
// Test-only serial substitute. Test-FtpReplay.ps1 compiles both complete production
// source files against the deployed MAVLink types. No radio or parameter file is used.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MissionPlanner.ArduPilot.Mavlink;
using Header = MissionPlanner.ArduPilot.Mavlink.MAVFtp.FTPPayloadHeader;
using Op = MissionPlanner.ArduPilot.Mavlink.MAVFtp.FTPOpcode;
using Packet = MAVLink.mavlink_file_transfer_protocol_t;

namespace MissionPlanner
{
    public sealed class MAVLinkInterface
    {
        private const string FileName = "@PARAM/param.pck?withdefaults=1";
        private enum Scenario { Replay, Interference, LostTail, LostTailUnknownSize, OrdinaryFile, Cancel }
        private readonly byte ReadSize;
        private readonly Scenario scenario;
        private const int Advertised = 12912;
        private const int Actual = 12214;
        // Observed missing offsets in the initial burst. Only lengths and offsets
        // are retained. All payload bytes below are generated deterministically.
        private static readonly uint[] TraceGaps = { 4510, 4730, 4840, 6050, 7700, 7810, 9130, 10780, 11110 };
        private static readonly byte[] FileBytes = Enumerable.Range(0, Actual)
            .Select(x => (byte)(x * 37 + x / 251 + 1)).ToArray();
        private readonly MAVLink.MavlinkParse encoder = new MAVLink.MavlinkParse();
        private readonly Queue<Header> requests = new Queue<Header>();
        private readonly List<uint> reads = new List<uint>();
        private readonly uint[] Gaps;
        private readonly HashSet<uint> pending;
        private CancellationTokenSource cancellation;
        private Func<MAVLink.MAVLinkMessage, bool> callback;
        private int burstRequests, firstPass, returned;
        private bool pumping, completed;

        private MAVLinkInterface(byte size, Scenario test)
        {
            ReadSize = size;
            scenario = test;
            // 105/92 runs use the same dropped chunk indices, not recorded byte offsets.
            if (test == Scenario.OrdinaryFile)
                Gaps = Array.Empty<uint>();
            else if (test == Scenario.LostTail || test == Scenario.LostTailUnknownSize)
                Gaps = new[] { (uint)((Actual - 1) / ReadSize * ReadSize) };
            else
                Gaps = TraceGaps.Select(n => n / 110 * ReadSize).ToArray();
            pending = new HashSet<uint>(Gaps);
        }

        // Other production methods use this property for write progress only.
        public IObservable<int> BytesSent => throw new NotSupportedException("This replay is read-only.");

        public int SubscribeToPacketType(MAVLink.MAVLINK_MSG_ID id, Func<MAVLink.MAVLinkMessage, bool> function,
            byte sysid, byte compid, bool exclusive = false)
        {
            Check(id == MAVLink.MAVLINK_MSG_ID.FILE_TRANSFER_PROTOCOL && sysid == 1 && compid == 1, "FTP subscription");
            Check(callback == null, "Only one file transfer allowed");
            callback = function;
            return 1;
        }

        public void UnSubscribeToPacketType(int id)
        {
            Check(id == 1 && callback != null, "Subscription released once");
            callback = null;
        }

        public void sendPacket(object indata, int sysid, int compid)
        {
            var packet = (Packet)indata;
            Check(sysid == 1 && compid == 1 && packet.target_system == 1 && packet.target_component == 1, "Target");
            Header request = packet.payload;
            if (scenario == Scenario.OrdinaryFile && request.opcode == Op.kCmdOpenFileRO)
            {
                Respond(new Header { opcode = Op.kRspAck, req_opcode = request.opcode, session = 7,
                    seq_number = (ushort)(request.seq_number + 1), data = BitConverter.GetBytes(Actual) });
                return;
            }
            Check(request.size == ReadSize && request.session == (scenario == Scenario.OrdinaryFile ? 7 : 0),
                "Session and block size must match the open file");
            if (request.opcode == Op.kCmdBurstReadFile)
            {
                Check(request.offset == 0 && ++burstRequests == 1, "Unexpected second burst");
            }
            else
            {
                Check(request.opcode == Op.kCmdReadFile && request.offset < Actual, "Invalid recovery request");
                reads.Add(request.offset);
                Check(reads.Count <= 256, "Unbounded recovery traffic");
            }
            requests.Enqueue(request);
            if (pumping) return;
            // A write from inside a callback queues a request. All burst data
            // and the late EOF precede replies to any such requests on the wire.
            pumping = true;
            try
            {
                while (requests.Count != 0 && !completed)
                {
                    Header command = requests.Dequeue();
                    ushort seq = (ushort)(command.seq_number + 1);
                    if (command.opcode == Op.kCmdBurstReadFile)
                    {
                        for (uint offset = 0; offset < Actual; offset += ReadSize, seq++)
                        {
                            if (pending.Contains(offset)) continue;
                            firstPass++;
                            Data(command.opcode, seq, offset);
                            if (scenario == Scenario.Cancel && firstPass == 3)
                            {
                                cancellation.Cancel();
                                return;
                            }
                            if (scenario == Scenario.Interference && firstPass == 5)
                            {
                                // Same start as a merged interval, and a nested duplicate.
                                // Poison data makes accidental overwrites observable.
                                Data(command.opcode, (ushort)(command.seq_number + 1), 0, true);
                                Data(command.opcode, seq, offset, true);
                            }
                        }
                        Respond(new Header { opcode = Op.kRspNak, req_opcode = command.opcode,
                            seq_number = seq, offset = scenario == Scenario.LostTailUnknownSize ? 0u : Actual,
                            data = new[] { (byte)MAVFtp.FTPErrorCode.kErrEOF } });
                    }
                    else
                    {
                        if (scenario == Scenario.Interference && returned == 0)
                        {
                            int sent = reads.Count;
                            Data(Op.kCmdBurstReadFile, seq, command.offset, true);
                            Data(command.opcode, (ushort)(seq - 1), command.offset, true);
                            Data(command.opcode, seq, Gaps[1], true);
                            Data(command.opcode, seq, command.offset, true, 1);
                            Check(reads.Count == sent, "Unrelated ACK triggered an extra request");
                        }
                        returned++;
                        pending.Remove(command.offset);
                        Data(command.opcode, seq, command.offset);
                        if (scenario == Scenario.Interference && returned == 1)
                            Data(command.opcode, seq, command.offset, true);
                    }
                }
            }
            finally { pumping = false; }
        }

        private void Data(Op request, ushort seq, uint offset, bool poison = false, byte session = 0)
        {
            var data = new byte[Math.Min(ReadSize, Actual - (int)offset)];
            Array.Copy(FileBytes, (int)offset, data, 0, data.Length);
            if (poison) data[0] ^= 0xff;
            Respond(new Header { opcode = Op.kRspAck, req_opcode = request,
                seq_number = seq, offset = offset, data = data,
                session = scenario == Scenario.OrdinaryFile ? (byte)7 : session,
                // An ordinary kCmdReadFile reply need not carry the burst-complete flag.
                burst_complete = (byte)(offset + data.Length == Actual &&
                    !(scenario == Scenario.LostTailUnknownSize && request == Op.kCmdReadFile) ? 1 : 0) });
        }

        private void Respond(Header header)
        {
            var packet = new Packet { target_system = 255, target_component = 190, payload = header };
            byte[] wire = encoder.GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.FILE_TRANSFER_PROTOCOL,
                packet, false, 1, 1);
            callback(new MAVLink.MAVLinkMessage(wire));
        }

        private static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidDataException(reason);
        }

        private void Run(bool baseline)
        {
            var ftp = new MAVFtp(this, 1, 1);
            ftp.Progress += (message, progress) => { if (progress == 100) completed = true; };
            using (cancellation = new CancellationTokenSource())
            {
                if (scenario == Scenario.Cancel)
                {
                    try
                    {
                        using (ftp.kCmdBurstReadFile(FileName, Advertised, cancellation, ReadSize))
                            throw new InvalidDataException("Cancelled read returned a file");
                    }
                    catch (OperationCanceledException)
                    {
                        Check(firstPass == 3 && reads.Count == 0 && callback == null && !completed,
                            "Cancellation must stop requests, release subscription and withhold 100% progress");
                        Console.WriteLine("current Cancel: first-pass=3, requests=0, subscription released");
                        return;
                    }
                }
                VerifyFile(ftp, baseline);
            }
        }

        private void VerifyFile(MAVFtp ftp, bool baseline)
        {
            bool ordinary = scenario == Scenario.OrdinaryFile;
            if (ordinary)
                Check(ftp.kCmdOpenFileRO("fixture.bin", out var length, cancellation) && length == Actual,
                    "Ordinary file opened in a nonzero session");
            using (var result = ftp.kCmdBurstReadFile(ordinary ? "fixture.bin" : FileName,
                ordinary ? Actual : Advertised, cancellation, ReadSize))
            {
                bool exact = result != null && result.ToArray().SequenceEqual(FileBytes);
                Console.WriteLine("{0} {8} {9}B: burst={1}, first-pass={2}, missing={3}, requests={4}, distinct={5}, replies={6}, exact={7}",
                    baseline ? "baseline" : "current", burstRequests, firstPass, Gaps.Length,
                    reads.Count, reads.Distinct().Count(), returned, exact, scenario, ReadSize);
                Check(callback == null, "FTP subscription was not released");
                Check(firstPass == (Actual + ReadSize - 1) / ReadSize - Gaps.Length && burstRequests == 1 &&
                    completed && pending.Count == 0 && exact, "Transfer integrity");
                if (baseline)
                {
                    Check(reads.Count == 128 && reads.Distinct().Count() == 61 && returned == 127,
                        "Baseline should reproduce the original duplicate requests");
                    Check(reads.Take(6).SequenceEqual(new uint[] {4510, 4510, 4730, 4620, 4620, 4840}),
                        "Unexpected baseline request order");
                }
                else
                {
                    Check(reads.Count == Gaps.Length && reads.OrderBy(x => x).SequenceEqual(Gaps),
                        "Each missing offset must be requested exactly once");
                }
            }
        }

        public static int Main(string[] args)
        {
            try
            {
                Check(args.Length == 1 && (args[0] == "baseline" || args[0] == "current"), "Expected replay type");
                bool baseline = args[0] == "baseline";
                new MAVLinkInterface(110, Scenario.Replay).Run(baseline);
                if (!baseline)
                {
                    foreach (byte size in new byte[] { 105, 92 })
                    {
                        new MAVLinkInterface(size, Scenario.Replay).Run(false);
                        new MAVLinkInterface(size, Scenario.Interference).Run(false);
                        new MAVLinkInterface(size, Scenario.LostTail).Run(false);
                        new MAVLinkInterface(size, Scenario.LostTailUnknownSize).Run(false);
                    }
                    new MAVLinkInterface(80, Scenario.OrdinaryFile).Run(false);
                    new MAVLinkInterface(105, Scenario.Cancel).Run(false);
                }
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
    }
}
#endif
