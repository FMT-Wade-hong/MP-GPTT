using log4net;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MissionPlanner.Comms
{
    public class CommsSerialScan
    {
        public static volatile bool foundport;
        public static ConcurrentBag<ICommsSerial> portinterface = new ConcurrentBag<ICommsSerial>();
        public static volatile int run;
        public static volatile int running;
        public static event doconnect doConnect;
        public delegate void doconnect(ICommsSerial port);

        private static readonly ILog Log = LogManager.GetLogger(typeof(CommsSerialScan));
        private static readonly int[] Bauds = { 0, 115200, 57600, 38400, 19200, 9600 };
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Probe> Active =
            new Dictionary<string, Probe>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, long> PortCancellation =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConditionalWeakTable<ICommsSerial, Probe> Offered =
            new ConditionalWeakTable<ICommsSerial, Probe>();
        private static long generation, cancelledThrough;

        private sealed class Probe
        {
            internal readonly string Name;
            internal readonly long Generation;
            internal readonly ManualResetEventSlim Stop = new ManualResetEventSlim();

            internal Probe(string name, long generation)
            {
                Name = name;
                Generation = generation;
            }

            // Under Gate, this also excludes stale workers still enumerating or queued.
            internal bool Current => Generation > cancelledThrough &&
                (!PortCancellation.TryGetValue(Name, out var through) || Generation > through);
        }

        // Recheck results dispatched to the UI before a manual connection or cancellation.
        // Other sources, including UDP and TCP, are unaffected.
        public static bool IsCurrent(ICommsSerial port)
        {
            lock (Gate) return port != null && (!Offered.TryGetValue(port, out var probe) || probe.Current);
        }

        public static void Cancel()
        {
            lock (Gate)
            {
                cancelledThrough = generation;
                PortCancellation.Clear();
                foreach (var probe in Active.Values) probe.Stop.Set();
                foundport = false;
                run = running = 0;
            }
        }

        public static void CancelPort(string portName)
        {
            if (string.IsNullOrWhiteSpace(portName)) return;
            portName = portName.Trim();
            lock (Gate)
            {
                PortCancellation[portName] = generation;
                if (!Active.TryGetValue(portName, out var probe)) return;
                probe.Stop.Set();
                WaitForRelease(probe);
            }
        }

        // Let a signalled worker release its own handle. Bound the wait for a stalled driver.
        private static void WaitForRelease(Probe probe)
        {
            var timer = Stopwatch.StartNew();
            while (Active.TryGetValue(probe.Name, out var owner) && ReferenceEquals(owner, probe))
            {
                int remaining = 250 - (int)timer.ElapsedMilliseconds;
                if (remaining <= 0) return;
                Monitor.Wait(Gate, remaining);
            }
        }

        public static void Scan(bool connect = false)
        {
            long current;
            lock (Gate)
            {
                Cancel();
                current = ++generation;
                portinterface = new ConcurrentBag<ICommsSerial>();
                run = 1;
            }
            StartWorkers(current, null, connect ? (Action<ICommsSerial>)(port => doConnect?.Invoke(port)) : null);
        }

        // The optional Serial AutoConnect profile still checks one baud rate and only heartbeats.
        internal static void ScanForHeartbeats(int baud, Action<ICommsSerial> onFound)
        {
            long current;
            lock (Gate) current = ++generation;
            Task.Run(() => StartWorkers(current, baud, onFound));
        }

        private static void StartWorkers(long current, int? baud, Action<ICommsSerial> onFound)
        {
            string[] names;
            try { names = SerialPort.GetPortNames(); }
            catch (Exception ex)
            {
                Log.Warn("Failed to enumerate serial ports", ex);
                names = Array.Empty<string>();
            }
            lock (Gate)
            {
                if (current <= cancelledThrough) return;
                if (!baud.HasValue)
                {
                    running = names.Length;
                    run = names.Length == 0 ? 0 : 1;
                }
            }

            foreach (var name in names)
            {
                var probe = new Probe(name, current);
                try
                {
                    new Thread(() => ReadPort(probe, baud, onFound)) { IsBackground = true }.Start();
                }
                catch (Exception ex)
                {
                    Log.Warn("Could not start serial scan for " + name, ex);
                    Finish(probe, baud.HasValue);
                }
            }
        }

        private static void ReadPort(Probe probe, int? baud, Action<ICommsSerial> onFound)
        {
            ICommsSerial port = null;
            try
            {
                lock (Gate)
                {
                    if (!probe.Current) return;
                    if (Active.TryGetValue(probe.Name, out var old) && old.Stop.IsSet)
                        WaitForRelease(old);
                    if (!probe.Current || Active.ContainsKey(probe.Name)) return;
                    Active.Add(probe.Name, probe);
                }

                port = baud.HasValue ? new SerialPort(probe.Name, baud.Value) : new SerialPort(probe.Name);
                if (baud.HasValue) port.ReadBufferSize = 1024 * 300;
                foreach (var speed in baud.HasValue ? new[] { baud.Value } : Bauds)
                {
                    if (probe.Stop.IsSet) return;
                    if (speed != 0) port.BaudRate = speed;
                    bool detected;
                    try
                    {
                        port.Open();
                        if (!baud.HasValue) port.DiscardInBuffer();
                        if (probe.Stop.Wait(baud.HasValue ? 1200 : 2000)) return;
                        detected = HasPacket(port, baud.HasValue);
                    }
                    finally { port.Close(); }

                    if (detected)
                    {
                        lock (Gate)
                        {
                            if (!probe.Current) return;
                            Offered.Add(port, probe);
                            if (!baud.HasValue)
                            {
                                portinterface.Add(port);
                                foundport = true;
                            }
                        }
                        onFound?.Invoke(port);
                        // The result list or the connection handler now owns this closed port.
                        port = null;
                        return;
                    }
                    if (!baud.HasValue && foundport) return;
                }
            }
            catch (Exception ex) { Log.Debug("Serial scan failed for " + probe.Name, ex); }
            finally
            {
                try { port?.Dispose(); }
                catch (Exception ex) { Log.Debug("Could not dispose serial scan port " + probe.Name, ex); }
                Finish(probe, baud.HasValue);
            }
        }

        private static bool HasPacket(ICommsSerial port, bool heartbeatOnly)
        {
            int available = port.BytesToRead;
            if (available <= 0) return false;
            var buffer = new byte[available];
            int read = port.Read(buffer, 0, available);
            using (var input = new MemoryStream(buffer, 0, read))
            {
                var parser = new MAVLink.MavlinkParse();
                while (input.Position < input.Length)
                {
                    MAVLink.MAVLinkMessage packet;
                    try { packet = parser.ReadPacket(input); }
                    catch (EndOfStreamException) { break; }
                    if (packet != null && packet.Length > 0 &&
                        (!heartbeatOnly || packet.msgid == (uint)MAVLink.MAVLINK_MSG_ID.HEARTBEAT))
                        return true;
                }
            }
            return false;
        }

        private static void Finish(Probe probe, bool background)
        {
            lock (Gate)
            {
                if (Active.TryGetValue(probe.Name, out var active) && ReferenceEquals(active, probe))
                    Active.Remove(probe.Name);
                probe.Stop.Dispose();
                if (!background && probe.Generation > cancelledThrough)
                {
                    running--;
                    if (running == 0) run = 0;
                }
                Monitor.PulseAll(Gate);
            }
        }
    }
}
