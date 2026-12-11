using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Utilities;

internal static class LogDownloadRecoveryHarness
{
    private const byte SystemId = 17, ComponentId = 1;
    private const ushort LogId = 42;

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        // Production GetLog uses Path.GetTempFileName. Keep all test data inside this process's fixture.
        string fixture = AppDomain.CurrentDomain.BaseDirectory;
        Environment.SetEnvironmentVariable("TMP", fixture);
        Environment.SetEnvironmentVariable("TEMP", fixture);
        int failed = 0;
        foreach (var scenario in new[] { "exact", "lost-eof", "gap", "window-gaps", "segments", "disconnect", "replace", "switch-target",
            "write-failure", "cancel", "concurrent", "list-gap", "list-cancel", "list-subset", "stalled" })
        {
            try
            {
                var watch = Stopwatch.StartNew();
                Test(scenario);
                Console.WriteLine("PASS " + scenario + " (" + watch.ElapsedMilliseconds + " ms)");
            }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + scenario + ": " + ex.GetBaseException().Message); }
        }
        return failed;
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }

    private static void CheckBusy(Task request)
    {
        Check(Task.WhenAny(request, Task.Delay(1500)).GetAwaiter().GetResult() == request &&
            request.Exception?.GetBaseException() is InvalidOperationException, "concurrent operation was not rejected");
    }

    private static void Test(string scenario)
    {
        Settings.CustomUserDataDirectory = AppDomain.CurrentDomain.BaseDirectory;
        using (var link = new MAVLinkInterface { logreadmode = false })
        using (var wire = new CommsInjection())
        using (var replacement = new CommsInjection())
        using (var cancel = new CancellationTokenSource())
        using (var outgoing = new BlockingCollection<MAVLink.MAVLinkMessage>())
        {
            link.BaseStream = wire;
            link.sysidcurrent = SystemId;
            link.compidcurrent = ComponentId;
            var close = typeof(MAVLinkInterface).GetField("_CommsClose", BindingFlags.Instance | BindingFlags.NonPublic);
            var closeHandler = close.GetValue(link);
            if (scenario.StartsWith("list-"))
            {
                TestList(link, wire, cancel, scenario);
                Check(Equals(closeHandler, close.GetValue(link)), "list close callback leaked");
                return;
            }
            var parser = new MAVLink.MavlinkParse();
            int size = scenario == "exact" || scenario == "lost-eof" ? 90 :
                scenario == "segments" ? 270013 : scenario == "window-gaps" ? 25987 : 213;
            var content = Enumerable.Range(0, size).Select(i => (byte)(i + 1)).ToArray();
            void Inject(MAVLink.MAVLINK_MSG_ID type, object payload, byte sysid = SystemId)
            {
                wire.AppendBuffer(parser.GenerateMAVLinkPacket20(type, payload, false, sysid, ComponentId));
                Check(link.readPacket().msgid == (uint)type, "packet rejected: " + type);
            }
            int samples = 0;
            void Attitude(bool duringTransfer)
            {
                Check(link.IsLogDownloadActive == duringTransfer && !link.giveComport, "telemetry reader unavailable");
                const float radians = (float)(Math.PI / 180);
                float roll = ++samples % 80 - 40, pitch = samples % 40 - 20, yaw = samples % 360;
                Inject(MAVLink.MAVLINK_MSG_ID.ATTITUDE, new MAVLink.mavlink_attitude_t(
                    (uint)samples * 20, roll * radians, pitch * radians, yaw * radians, 0, 0, 0));
                var state = (CurrentState)link.MAV.cs.Clone();
                Check(Math.Abs(state.roll - roll) < .001 && Math.Abs(state.pitch - pitch) < .001 &&
                    Math.Abs(state.yaw - yaw) < .001, "stale attitude during or after log download");
            }
            void Reply(int offset, byte sysid = SystemId, ushort logId = LogId)
            {
                var payload = new byte[90];
                int count = Math.Min(payload.Length, content.Length - offset);
                if (sysid == SystemId && logId == LogId) Array.Copy(content, offset, payload, 0, count);
                var packet = new MAVLink.mavlink_log_data_t((uint)offset, logId, (byte)count, payload);
                Inject(MAVLink.MAVLINK_MSG_ID.LOG_DATA, packet, sysid);
            }

            // Initialize both packet sources before measuring the downloader's own subscription.
            Reply(0);
            Reply(0, SystemId + 1);
            var field = typeof(MAVLinkInterface).GetField("_OnPacketReceived", BindingFlags.Instance | BindingFlags.NonPublic);
            var initialHandler = (Delegate)field.GetValue(link);
            string[] originalFiles = Directory.GetFiles(Path.GetTempPath(), "*.tmp");
            int replacementWrites = 0;
            replacement.WriteCallback += (s, bytes) => Interlocked.Increment(ref replacementWrites);
            wire.WriteCallback += (s, bytes) =>
            {
                var packet = new MAVLink.MAVLinkMessage(bytes.ToArray());
                if (scenario == "write-failure" && packet.msgid == (uint)MAVLink.MAVLINK_MSG_ID.LOG_REQUEST_DATA)
                    throw new IOException("Simulated request write failure");
                outgoing.Add(packet);
            };
            var watch = Stopwatch.StartNew();
            var download = Task.Run(() => scenario == "cancel"
                ? link.GetLog(SystemId, ComponentId, LogId, cancel.Token)
                : link.GetLog(SystemId, ComponentId, LogId));
            int requests = 0, ends = 0;
            while (!download.IsCompleted || outgoing.Count != 0)
            {
                double limit = scenario == "stalled" || scenario == "segments" ? 16 : 5;
                Check(watch.Elapsed.TotalSeconds < limit, "download did not terminate in time");
                if (!outgoing.TryTake(out var packet, 25)) continue;
                if (packet.msgid == (uint)MAVLink.MAVLINK_MSG_ID.LOG_REQUEST_END)
                {
                    var end = packet.ToStructure<MAVLink.mavlink_log_request_end_t>();
                    Check(end.target_system == SystemId && end.target_component == ComponentId, "wrong end target");
                    ends++;
                    continue;
                }
                Check(packet.msgid == (uint)MAVLink.MAVLINK_MSG_ID.LOG_REQUEST_DATA, "unexpected outbound message");
                var request = packet.ToStructure<MAVLink.mavlink_log_request_data_t>();
                Check(request.id == LogId && request.target_system == SystemId && request.target_component == ComponentId,
                    "request went to the wrong log or vehicle");
                requests++;
                switch (scenario)
                {
                    case "exact":
                        Reply(0);
                        Reply(90);
                        break;
                    case "lost-eof":
                        Check(request.ofs == (requests == 1 ? 0 : 90), "did not retry at the missing EOF");
                        Reply((int)request.ofs);
                        break;
                    case "gap":
                        if (requests == 1)
                        {
                            Reply(0);
                            Reply(90, SystemId + 1);
                            Reply(90, SystemId, LogId + 1);
                            Reply(180);
                        }
                        else
                        {
                            Check(request.ofs == 90 && request.count >= 90, "missing region was not requested");
                            Reply(90);
                        }
                        break;
                    case "window-gaps":
                        if (request.count == 90)
                        {
                            Reply((int)request.ofs);
                            break;
                        }
                        // Deliver each span tail first, omit two non-adjacent blocks, and inject
                        // both a delayed duplicate from the previous window and an unaligned block.
                        int start = (int)request.ofs;
                        int stop = (int)Math.Min(content.Length, start + request.count);
                        if (start > 0) Reply(start - 90);
                        Reply(start + 1);
                        for (int offset = (stop - 1) / 90 * 90; offset >= start; offset -= 90)
                        {
                            if (offset == start + 90 || offset == start + 360) continue;
                            Reply(offset);
                            if (offset == start) Reply(offset);
                        }
                        break;
                    case "segments":
                        Check(request.count > 0 && request.count < uint.MaxValue, "unbounded log data request");
                        long endOffset = Math.Min(content.Length, (long)request.ofs + request.count);
                        for (int offset = (int)request.ofs; offset < endOffset; offset += 90)
                        {
                            if (offset / 90 % 10 == 0) Attitude(true);
                            Reply(offset);
                        }
                        break;
                    case "disconnect": Reply(0); wire.Close(); break;
                    case "replace": Reply(0); link.BaseStream = replacement; break;
                    case "switch-target": Reply(0); link.sysidcurrent = SystemId + 1; break;
                    case "cancel": Reply(0); cancel.Cancel(); break;
                    case "concurrent":
                        Check(requests == 1 && link.IsLogDownloadActive, "concurrent download reached transport");
                        CheckBusy(Task.Run(() => link.GetLog(SystemId, ComponentId, LogId + 1)));
                        CheckBusy(Task.Run(() => link.GetLogList(cancel.Token)));
                        Check(link.IsLogDownloadActive && !link.giveComport, "concurrent request disrupted active transfer");
                        Reply(0);
                        Reply(90);
                        Reply(180);
                        break;
                    case "stalled": Reply(180); break; // repeated tail must not reset progress indefinitely
                }
            }

            Check(!link.IsLogDownloadActive, "download active flag leaked");
            Check(!link.giveComport, "serial reader left suspended");
            Check(Equals(initialHandler, field.GetValue(link)), "packet callback leaked");
            Check(Equals(closeHandler, close.GetValue(link)), "close callback leaked");
            Check(replacementWrites == 0, "download wrote to the new connection");
            if (scenario == "exact" || scenario == "lost-eof" || scenario == "gap" || scenario == "window-gaps" ||
                scenario == "segments" || scenario == "concurrent")
            {
                string file = download.GetAwaiter().GetResult();
                Check(File.ReadAllBytes(file).SequenceEqual(content), "file was truncated or contained foreign data");
                if (scenario == "gap") Check(requests == 2, "unexpected number of gap repairs");
                if (scenario == "window-gaps") Check(requests >= 3, "multiple gaps were not repaired");
                if (scenario == "lost-eof") Check(requests == 2, "missing EOF did not trigger exactly one retry");
                if (scenario == "segments")
                {
                    Check(requests > 1 && samples > 1, "long file did not cross a request boundary");
                    Attitude(false);
                    Console.WriteLine("Verified " + samples + " attitude snapshots across " + requests + " requests.");
                }
            }
            else
            {
                Check(download.IsFaulted || download.IsCanceled, "reported a failed transfer as successful");
                if (scenario == "cancel") Check(download.IsCanceled, "cancellation was not propagated");
                if (scenario == "stalled") Check(download.Exception?.GetBaseException() is TimeoutException, "missing timeout");
                if (scenario == "write-failure") Check(download.Exception?.GetBaseException() is IOException, "lost write error");
                Check(!Directory.GetFiles(Path.GetTempPath(), "*.tmp").Except(originalFiles).Any(), "partial file leaked");
            }
            Check(ends == (wire.IsOpen ? 1 : 0), "missing or duplicate LOG_REQUEST_END");
        }
    }

    private static void TestList(MAVLinkInterface link, CommsInjection wire, CancellationTokenSource cancel, string scenario)
    {
        bool abort = scenario == "list-cancel", subset = scenario == "list-subset";
        var parser = new MAVLink.MavlinkParse();
        int requests = 0, ends = 0;
        void Entry(ushort id)
        {
            var entry = new MAVLink.mavlink_log_entry_t(123456, 100, id, (ushort)(subset ? 6 : 3), 3);
            wire.AppendBuffer(parser.GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.LOG_ENTRY, entry, false, SystemId, ComponentId));
        }
        wire.WriteCallback += (sender, bytes) =>
        {
            var message = new MAVLink.MAVLinkMessage(bytes.ToArray());
            if (message.msgid == (uint)MAVLink.MAVLINK_MSG_ID.LOG_REQUEST_END)
            {
                ends++;
                return;
            }
            Check(message.msgid == (uint)MAVLink.MAVLINK_MSG_ID.LOG_REQUEST_LIST, "unexpected log list request");
            var request = message.ToStructure<MAVLink.mavlink_log_request_list_t>();
            Check(request.target_system == SystemId && request.target_component == ComponentId, "wrong list target");
            requests++;
            if (abort) { cancel.Cancel(); return; }
            if (subset)
            {
                Check(request.start == 2 && request.end == 3, "wrong list subset requested");
                Check(requests == 1, "complete subset retried because num_logs described the full directory");
                Entry(3);
                Entry(2);
                return;
            }
            if (requests == 1)
            {
                Entry(3);
                Entry(2);
                Entry(2);
                return;
            }
            Check(request.start <= 1 && request.end >= 1, "list retry skipped missing first log");
            Entry(1);
        };
        var task = Task.Run(async () =>
        {
            if (!subset) return link.GetLogList(cancel.Token);
#pragma warning disable CS0612 // Exercise the existing API for explicit start/end IDs.
            var range = await link.GetLogEntry(2, 3);
#pragma warning restore CS0612
            return range.Values.OrderBy(entry => entry.id).ToList();
        }, cancel.Token);
        Check(Task.WhenAny(task, Task.Delay(abort ? 3000 : 10000)).GetAwaiter().GetResult() == task, "list read hung");
        Check(!link.giveComport && !link.IsLogDownloadActive, "list read retained the serial port");
        if (abort) Check(task.IsCanceled, "list cancellation was not propagated");
        else
        {
            var entries = task.GetAwaiter().GetResult();
            Check(requests == (subset ? 1 : 2) &&
                entries.Select(e => (int)e.id).SequenceEqual(subset ? new[] { 2, 3 } : new[] { 1, 2, 3 }),
                "unordered or duplicate list entries defeated recovery");
        }
        Check(ends == 1, "list transfer did not send one LOG_REQUEST_END");
    }
}
