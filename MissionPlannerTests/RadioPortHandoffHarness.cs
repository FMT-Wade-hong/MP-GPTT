using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.FMT;
using MissionPlanner.GCSViews.ConfigurationView;
using MissionPlanner.Radio;
using MissionPlanner.Utilities;

internal static class RadioPortHandoffHarness
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    private sealed class FakeP400 : IP400Transport
    {
        public int Writes, Disposals;
        public void Write(string text) { Writes++; }
        public string ReadExisting() => "";
        public void Dispose() { Disposals++; }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            string file = Path.Combine(args[0], name + (name == "FMTPlanner" ? ".exe" : ".dll"));
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        try
        {
            var run = AppDomain.CurrentDomain.BaseDirectory;
            Environment.SetEnvironmentVariable("TEMP", run);
            Environment.SetEnvironmentVariable("TMP", run);
            Test(run);
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static void ExpectBusy(Action<string> release, string port)
    {
        try { release(port); }
        catch (InvalidOperationException ex) when (ex.Message.Contains(port)) { return; }
        throw new Exception("Active radio operation was not protected on " + port);
    }

    private static void Test(string run)
    {
        Settings.CustomUserDataDirectory = run;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var p400Type = typeof(ConfigP400);
        var sikType = typeof(ConfigSiKRadio);
        var handoff = p400Type.Assembly.GetType("MissionPlanner.FmtSerialPortHandoff", true);
        var prepare = (Action<string, IEnumerable<MAVLinkInterface>>)Delegate.CreateDelegate(
            typeof(Action<string, IEnumerable<MAVLinkInterface>>),
            handoff.GetMethod("Prepare", BindingFlags.Static | BindingFlags.NonPublic));
        Action<string> release = name => prepare(name, Array.Empty<MAVLinkInterface>());
        var attach = p400Type.GetMethod("AttachClient", Instance);
        var busy = p400Type.GetField("busy", Instance);
        var modem = new FakeP400();
        using (var p400 = new ConfigP400())
        using (var sik = new ConfigSiKRadio())
        using (var wire = new CommsInjection { PortName = "COM71", BaudRate = 57600 })
        {
            int writes = 0;
            wire.WriteCallback += (sender, data) => writes++;
            attach.Invoke(p400, new object[] { "COM7", new P400AtClient(modem, null) });
            sikType.GetMethod("AttachPort", Instance).Invoke(sik, new object[] { wire });
            var radio = (Sikradio)sikType.GetField("radio", Instance).GetValue(sik);
            var session = typeof(Sikradio).GetField("_Session", Instance);
            session.SetValue(radio, new RFD.RFD900.TSession(wire, wire.BaudRate));
            var active = typeof(Sikradio).GetProperty("EmbeddedOperationActive");

            release("COM5");
            busy.SetValue(p400, true);
            active.SetValue(radio, true);
            ExpectBusy(release, "COM7");
            ExpectBusy(release, "COM71");
            Check(modem.Disposals == 0 && wire.IsOpen && session.GetValue(radio) != null,
                "Unrelated request or busy check closed a port");
            Console.WriteLine("PASS unrelated port and both active operations retained");

            busy.SetValue(p400, false);
            release("com7");
            release("COM7");
            Check(modem.Disposals == 1 && modem.Writes == 0 && wire.IsOpen, "P400 release crossed ports or sent commands");
            Check(((Button)p400Type.GetField("connect", Instance).GetValue(p400)).Enabled, "P400 cannot reconnect");
            Console.WriteLine("PASS P400 released once without ATA or save, leaving COM71 alone");

            active.SetValue(radio, false);
            release("COM71");
            Check(!wire.IsOpen && session.GetValue(radio) == null && writes == 0, "SiK session leaked or sent commands");
            Check(!((Button)sikType.GetField("release", Instance).GetValue(sik)).Enabled, "SiK still claims port");
            Console.WriteLine("PASS SiK port and session released without AT commands");

            var next = new FakeP400();
            attach.Invoke(p400, new object[] { "COM71", new P400AtClient(next, null) });
            sik.Dispose();
            release("COM71");
            Check(next.Disposals == 1 && next.Writes == 0, "Old page removed the new owner's registration");
            Console.WriteLine("PASS new owner survived disposal of the previous page");
        }
    }
}
