using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Utilities;

internal static class SerialPortRecoveryHarness
{
    // Reimplement the interface so the production SerialPort wrapper uses this in-memory
    // transport. Neither the happy path nor a retry can ever open a Windows serial device.
    private sealed class ScriptedPort : CommsInjection, ICommsSerial
    {
        internal int Opens, Closes, DtrChanges, Writes;
        internal bool FailDtr;
        internal Action<int> OnOpen;

        internal ScriptedPort()
        {
            base.Close();
            WriteCallback += (sender, data) => Writes++;
        }

        void ICommsSerial.Open()
        {
            Opens++;
            OnOpen?.Invoke(Opens);
            base.Open();
        }

        void ICommsSerial.Close()
        {
            Closes++;
            base.Close();
        }

        bool ICommsSerial.DtrEnable
        {
            get => base.DtrEnable;
            set
            {
                DtrChanges++;
                if (FailDtr) throw new IOException("Unplugged while changing DTR");
                base.DtrEnable = value;
            }
        }
    }

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        return Run(args[0]);
    }

    private static int Run(string directory)
    {
        Settings.CustomUserDataDirectory = AppDomain.CurrentDomain.BaseDirectory;
        var original = SerialPort.DefaultType;
        SerialPort.DefaultType = (self, name, baud) => new ScriptedPort();
        int failed = 0;
        try
        {
            foreach (string scenario in new[] { "first-open", "temporarily-busy", "busy", "denied",
                "device-removed", "missing-port", "cancel-before", "cancel-retry", "replace",
                "rename", "open-bg-replace", "non-com-name", "non-serial", "unexpected-io",
                "invalid-setting", "disconnect-dtr", "disconnect-unplugged", "active-link" })
            {
                var watch = Stopwatch.StartNew();
                try
                {
                    Test(directory, scenario);
                    Console.WriteLine($"PASS {scenario} ({watch.ElapsedMilliseconds} ms)");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"FAIL {scenario}: {ex.GetBaseException().Message}");
                    failed++;
                }
            }
        }
        finally { SerialPort.DefaultType = original; }
        return failed;
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static void Test(string directory, string scenario)
    {
        const string name = "COM914";
        using (var link = new MAVLinkInterface())
        using (var replacement = new ScriptedPort { PortName = "COM915" })
        {
            var serial = new SerialPort(scenario == "non-com-name" ? "TCP" : name, 57600);
            var wire = (ScriptedPort)serial._baseport;
            ICommsSerial stream = scenario == "non-serial" ? (ICommsSerial)wire : serial;
            link.BaseStream = stream;
            if (scenario == "active-link")
            {
                stream.Open();
                var handoff = Assembly.LoadFrom(Path.Combine(directory, "FMTPlanner.exe"))
                    .GetType("MissionPlanner.FmtSerialPortHandoff", true);
                var prepare = handoff.GetMethod("Prepare", BindingFlags.NonPublic | BindingFlags.Static);
                prepare.Invoke(null, new object[] { "COM91", new[] { link } });
                bool busy = false;
                try { prepare.Invoke(null, new object[] { "com914", new[] { link } }); }
                catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException)
                { busy = true; }
                Check(busy && wire.IsOpen && wire.Closes == 0 && wire.Writes == 0, "active telemetry link was disturbed");
                return;
            }
            if (scenario == "disconnect-dtr" || scenario == "disconnect-unplugged")
            {
                if (scenario == "disconnect-dtr") stream.Open();
                wire.FailDtr = true;
                link.giveComport = true;
                int callbacks = 0;
                link.CommsClose += (sender, e) => callbacks++;
                var type = Assembly.LoadFrom(Path.Combine(directory, "FMTPlanner.exe"))
                    .GetType("MissionPlanner.FmtSerialPortHandoff", true);
                bool propagated = false;
                try
                {
                    type.GetMethod("Disconnect", BindingFlags.NonPublic | BindingFlags.Static)
                        .Invoke(null, new object[] { link });
                }
                catch (TargetInvocationException ex) when (ex.InnerException is IOException) { propagated = true; }
                Check(propagated, "DTR failure was hidden");
                Check(wire.DtrChanges == 1 && wire.Closes == 1 && !wire.IsOpen, "DTR failure prevented closing");
                Check(!link.giveComport && callbacks == 1 && wire.Writes == 0, "disconnect cleanup did not run exactly once");
                return;
            }

            var reporter = (IProgressReporterDialogue)Activator.CreateInstance(
                typeof(MAVLinkInterface).GetNestedType("NoUIReporter", BindingFlags.NonPublic), true);
            var open = typeof(MAVLinkInterface).GetMethod("OpenConnectionStream",
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { typeof(ICommsSerial), typeof(IProgressReporterDialogue) }, null);
            if (scenario == "cancel-before") reporter.doWorkArgs.CancelRequested = true;
            Exception fault = new UnauthorizedAccessException("Access denied");
            if (scenario == "busy" || scenario == "temporarily-busy")
                fault = new IOException("Sharing violation", unchecked((int)0x80070020));
            if (scenario == "device-removed") fault = new IOException("Missing device", unchecked((int)0x800701B1));
            if (scenario == "missing-port") fault = new IOException("通訊埠 'COM914' 不存在。");
            if (scenario == "unexpected-io") fault = new IOException("Invalid device response");
            if (scenario == "invalid-setting") fault = new ArgumentException("Invalid baud rate");
            wire.OnOpen = attempt =>
            {
                if (scenario == "first-open" || (scenario == "temporarily-busy" && attempt == 3)) return;
                if (scenario == "cancel-retry") reporter.doWorkArgs.CancelRequested = true;
                if (scenario == "rename") stream.PortName = "COM915";
                if (scenario == "replace" || scenario == "open-bg-replace") link.BaseStream = replacement;
                throw fault;
            };

            if (scenario == "open-bg-replace")
            {
                // The actual background connector must close its own failed attempt, never
                // a replacement transport that is already carrying another connection.
                replacement.Open();
                link.Open(false, false, false);
                Check(wire.Opens == 1 && wire.Closes > 0 && ReferenceEquals(link.BaseStream, replacement) &&
                    replacement.IsOpen && replacement.Closes == 0 && replacement.Writes == 0,
                    $"background connection cleanup: attempts={wire.Opens}, old closes={wire.Closes}, " +
                    $"replacement closes={replacement.Closes}, still open={replacement.IsOpen}");
                return;
            }

            Check(open != null, "OpenConnectionStream missing");
            Exception error = null;
            try { open.Invoke(link, new object[] { stream, reporter }); }
            catch (TargetInvocationException ex) { error = ex.InnerException; }
            string detail = reporter.doWorkArgs.ErrorMessage ?? "";
            Check(wire.Writes == 0 && replacement.Writes == 0, "unexpected data write");
            if (scenario == "first-open" || scenario == "temporarily-busy")
            {
                Check(error == null && wire.IsOpen && wire.Opens == (scenario == "first-open" ? 1 : 3),
                    $"expected success, got {wire.Opens} attempts and {error?.Message}");
                Check(detail.Length == 0, "stale error shown after successful retry");
                return;
            }
            Check(!wire.IsOpen && error != null, "failure reported success");
            if (scenario == "cancel-before" || scenario == "cancel-retry")
            {
                Check(error is OperationCanceledException && wire.Opens == (scenario == "cancel-before" ? 0 : 1),
                    "cancellation allowed further attempts");
            }
            else if (scenario == "replace" || scenario == "rename")
            {
                Check(error is OperationCanceledException && wire.Opens == 1 && replacement.Opens == 0 && replacement.Closes == 0 &&
                    ReferenceEquals(link.BaseStream, scenario == "replace" ? replacement : stream),
                    "retry affected the replacement connection");
            }
            else if (scenario == "non-com-name" || scenario == "non-serial" ||
                     scenario == "unexpected-io" || scenario == "invalid-setting")
            {
                Check(wire.Opens == 1 && ReferenceEquals(fault, error), "unrelated fault was retried or replaced");
            }
            else
            {
                Check(wire.Opens > 1 && wire.Opens <= 4, "expected 2 to 4 attempts, got " + wire.Opens);
                Check(detail.Contains(name), "error omitted port name: " + detail);
                bool missing = scenario == "missing-port" || scenario == "device-removed";
                Check(Regex.IsMatch(detail, missing ? "找不到|不存在|未偵測|拔除|移除|未連接" : "占用|佔用|使用中|正在使用|拒絕|權限"),
                    "unhelpful busy/missing error: " + detail);
            }
        }
    }
}
