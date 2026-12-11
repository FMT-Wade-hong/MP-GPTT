using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MissionPlanner.Comms;
using MissionPlanner.Utilities;
using Scan = MissionPlanner.Comms.CommsSerialScan;

internal static class SerialScanRecoveryHarness
{
    private static readonly ConcurrentDictionary<string, FakePort> Ports =
        new ConcurrentDictionary<string, FakePort>(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<ICommsSerial> Results = new ConcurrentQueue<ICommsSerial>();
    private static string[] names;
    private static int writes;

    private sealed class FakePort : CommsInjection, ICommsSerial
    {
        public int Opens, Closes, Disposals;
        public readonly ManualResetEventSlim Resume = new ManualResetEventSlim();
        public FakePort()
        {
            base.Close();
            WriteCallback += (sender, bytes) => Interlocked.Increment(ref writes);
        }
        void ICommsSerial.Open()
        {
            base.Open();
            Interlocked.Increment(ref Opens);
            Ports[PortName] = this;
            if (PortName == "COM45") throw new IOException("Partial open");
        }
        void ICommsSerial.DiscardInBuffer()
        {
            if (PortName == "COM46") throw new IOException("Discard failed");
            if (PortName == "COM47") Resume.Wait(5000);
        }
        int ICommsSerial.BytesToRead => 128;
        int ICommsSerial.Read(byte[] buffer, int offset, int count)
        {
            if (PortName == "COM48") throw new IOException("Read failed");
            var parser = new MAVLink.MavlinkParse();
            var data = PortName == "COM52" ?
                parser.GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.ATTITUDE, new MAVLink.mavlink_attitude_t()) :
                parser.GenerateMAVLinkPacket20(MAVLink.MAVLINK_MSG_ID.HEARTBEAT, new MAVLink.mavlink_heartbeat_t());
            Array.Copy(data, 0, buffer, offset, data.Length);
            return data.Length;
        }
        void ICommsSerial.Close() { base.Close(); Interlocked.Increment(ref Closes); }
        void IDisposable.Dispose() { base.Dispose(); Interlocked.Increment(ref Disposals); }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Wait(Func<bool> ready, string message)
    {
        Check(SpinWait.SpinUntil(ready, 5000), message);
    }

    private static bool Released(string name)
    {
        return Ports.TryGetValue(name, out var value) && value.Disposals == 1 && !value.IsOpen &&
            value.Opens == 1 && value.Closes == 1;
    }

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try { Run(); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void Run()
    {
        // The process only exposes injected names and injected byte streams.
        var reader = typeof(SerialPort).GetField("SystemPortReader", BindingFlags.NonPublic | BindingFlags.Static);
        reader.SetValue(null, (Func<string[]>)(() => names));
        SerialPort.GetCustomPorts = null;
        SerialPort.DefaultType = (self, name, baud) => new FakePort();
        Scan.doConnect += Results.Enqueue;
        AutoConnect.NewMavlinkConnection += (sender, port) => Results.Enqueue(port);
        try
        {
            names = Array.Empty<string>();
            Scan.Scan(true);
            Check(Scan.run == 0 && Scan.running == 0 && !Scan.foundport, "empty scan stuck");

            names = new[] { "COM4", "COM40", "COM45", "COM46", "COM48" };
            Scan.Scan(true);
            Wait(() => Ports.ContainsKey("COM4") && Ports.ContainsKey("COM40"), "scanner did not open test ports");
            var timer = Stopwatch.StartNew();
            Scan.CancelPort(" com4 ");
            Wait(() => Released("COM4"), "manual takeover left scanner on COM4");
            Check(timer.ElapsedMilliseconds < 1000 && Ports["COM40"].IsOpen, "wrong port released or cancellation slept");
            Wait(() => Scan.run == 0, "worker count stuck");
            Check(Scan.running == 0 && Scan.foundport && Scan.portinterface.Count == 1, "wrong scan result accounting");
            Check(Released("COM45") && Released("COM46") && Released("COM48"), "driver failure leaked a handle");
            Check(Results.TryDequeue(out var queued) && queued.PortName == "COM40" && Scan.IsCurrent(queued) &&
                !queued.IsOpen && Ports["COM40"].Disposals == 0, "bad handoff");
            Scan.CancelPort("COM40");
            Check(!Scan.IsCurrent(queued), "already queued result remained usable");
            queued.Dispose();
            Console.WriteLine("PASS empty list, exact port, driver errors, single count, queued UI result");

            names = new[] { "COM47" };
            Scan.Scan(true);
            Wait(() => Ports.ContainsKey("COM47"), "no delayed worker");
            names = new[] { "COM49" };
            Scan.Scan(true);
            Wait(() => Ports.ContainsKey("COM49"), "replacement scan missing");
            Ports["COM47"].Resume.Set();
            Wait(() => Released("COM47"), "old worker did not release");
            Check(Scan.run == 1 && Scan.running == 1 && !Scan.foundport, "old worker corrupted replacement scan");
            Scan.Cancel();
            Wait(() => Released("COM49"), "cancel failed to close active worker");
            Check(Scan.run == 0 && Scan.running == 0 && Results.IsEmpty, "cancel published late port");
            Console.WriteLine("PASS old worker isolated, cancel releases and suppresses discovery");

            using (var enumerating = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                reader.SetValue(null, (Func<string[]>)(() => {
                    enumerating.Set(); release.Wait(1500); return new[] { "COM50" };
                }));
                var pending = Task.Run(() => Scan.Scan(true));
                Check(enumerating.Wait(1000), "enumeration not started");
                Scan.CancelPort("COM50");
                release.Set();
                Check(pending.Wait(2000), "enumeration did not return");
                Wait(() => Scan.run == 0, "cancelled pending scan did not complete");
                Check(!Ports.ContainsKey("COM50") && Results.IsEmpty, "cancelled queued worker opened COM50");
            }
            Console.WriteLine("PASS manual priority while enumeration pending");

            reader.SetValue(null, (Func<string[]>)(() => names));
            names = new[] { "COM51", "COM52", "COM53" };
            AutoConnect.ProcessEntry(new AutoConnect.ConnectionInfo("test", true, 57600, AutoConnect.ProtocolType.Serial,
                AutoConnect.ConnectionFormat.MAVLink, AutoConnect.Direction.Outbound, ""));
            Wait(() => Ports.ContainsKey("COM51"), "serial autoconnect missing");
            Scan.CancelPort("COM51");
            Wait(() => Released("COM51") && Released("COM52") && !Results.IsEmpty, "autoconnect cancellation/filter");
            Check(Results.TryDequeue(out var serial) && serial.PortName == "COM53" && serial.BaudRate == 57600 &&
                Scan.IsCurrent(serial) && !serial.IsOpen && Results.IsEmpty, "autoconnect wrong baud/result");
            Scan.Cancel();
            Check(!Scan.IsCurrent(serial), "cancelled autoconnect delivered stale result");
            serial.Dispose();
            using (var independent = new CommsInjection())
                Check(Scan.IsCurrent(independent), "unrelated transport affected by scanner");
            Check(writes == 0, "scanner sent data");
            Console.WriteLine("PASS auto serial heartbeat filter, cancellation, no writes, unrelated transport unchanged");
        }
        finally
        {
            if (Ports.TryGetValue("COM47", out var held)) held.Resume.Set();
            Scan.Cancel();
        }
    }
}
