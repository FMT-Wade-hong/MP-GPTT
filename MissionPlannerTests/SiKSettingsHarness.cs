using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using MissionPlanner.Comms;
using MissionPlanner.Radio;
using Settings = MissionPlanner.Utilities.Settings;
using RFD.RFD900;

// Drives the real SiK editors and command handler against an in-memory radio pair.
internal static class SiKSettingsHarness
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const string SampleKey = "ab42ef29ab42ef29ab42ef29ab42ef29";
    static readonly string[] Names = ("FORMAT SERIAL_SPEED AIR_SPEED NETID TXPOWER ECC MAVLINK OPPRESEND " +
        "MIN_FREQ MAX_FREQ NUM_CHANNELS DUTY_CYCLE LBT_RSSI MANCHESTER RTSCTS MAX_WINDOW AUTO_POWER").Split(' ');

    sealed class Wire : CommsInjection, ICommsSerial
    {
        public readonly List<string> Commands = new List<string>();
        public readonly int[] Local = { 26, 57, 64, 25, 20, 0, 1, 0, 433050, 434790, 10, 100, 0, 0, 0, 131, 1 };
        public readonly int[] Remote;
        public int DescriptionCount = Names.Length;
        public bool RemoteMissing, Truncated;
        public string Reject, Ignore;
        public bool KeyAvailable;

        public Wire()
        {
            PortName = "MOCK_ONLY";
            BaudRate = 57600;
            Remote = (int[])Local.Clone();
            WriteCallback += (sender, bytes) =>
            {
                string command = Encoding.ASCII.GetString(bytes.ToArray()).Trim();
                if (command.Length != 0) Commands.Add(command);
                string reply = command.Length == 0 ? null : Answer(command);
                // The firmware echoes printable characters in uppercase and resets silently on Z.
                AppendBuffer(Encoding.ASCII.GetBytes(command.ToUpperInvariant() + "\r\n" +
                    (reply == null ? "" : reply + "\r\n")));
            };
        }

        // CommsInjection.ReadExisting() returns an empty array even when there is pending data.
        string ICommsSerial.ReadExisting()
        {
            var data = new byte[BytesToRead];
            return data.Length == 0 ? "" : Encoding.ASCII.GetString(data, 0, Read(data, 0, data.Length));
        }

        string Answer(string command)
        {
            if (command == Reject) return "ERROR";
            var values = command.StartsWith("R") ? Remote : Local;
            string op = command.Substring(1);
            switch (op)
            {
                case "TI": return "SiK 2.2-FMT-T2 on HM-TRP";
                case "TI2": return "78";
                case "TI3": return "67";
                case "TI7": return "L/R RSSI: 155/160";
                case "TI10:0": return "2.2-FMT-T2";
                case "TI5":
                case "TI5?":
                    if (values == Remote && RemoteMissing) return "ERROR";
                    int count = op.EndsWith("?") ? DescriptionCount : Truncated ? 2 : Names.Length;
                    if (count == 0) return "ERROR";
                    return string.Join("\r\n", Names.Take(count).Select((name, i) => "S" + i + ":" + name + "=" + values[i]));
                case "T&E?": return KeyAvailable ? SampleKey.ToUpperInvariant() : "ERROR";
                case "T&T":
                case "T&W":
                case "++": return "OK";
                case "TZ":
                case "TO": return null;
            }
            if (op.StartsWith("T&E=") && KeyAvailable) return "OK";
            if (op.StartsWith("TS"))
            {
                var parts = op.Substring(2).Split('=');
                if (parts.Length == 2 && int.TryParse(parts[0], out int i) && i >= 1 && i < values.Length &&
                    int.TryParse(parts[1], out int number))
                {
                    if (command != Ignore) values[i] = number;
                    return "OK";
                }
            }
            return "ERROR";
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            var file = Path.Combine(args[0], name + (name == "FMTPlanner" ? ".exe" : ".dll"));
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        try
        {
            var run = AppDomain.CurrentDomain.BaseDirectory;
            Environment.SetEnvironmentVariable("TEMP", run);
            Environment.SetEnvironmentVariable("TMP", run);
            Run(run);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException());
            return 1;
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void Run(string run)
    {
        Settings.CustomUserDataDirectory = run;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        using (var wire = new Wire())
        using (var radio = new Sikradio(true))
        {
            radio.EmbeddedPortProvider = () => wire;
            radio.BindingContext = new BindingContext();
            radio.CreateControl();
            object Call(string method, params object[] parameters) =>
                (typeof(Sikradio).GetMethod(method, Private) ?? throw new MissingMethodException(method)).Invoke(radio, parameters);
            Control Field(string name) => radio.Controls.Find(name, true).SingleOrDefault()
                ?? throw new InvalidOperationException("Missing control " + name);
            TSettings Loaded(string side) => (TSettings)typeof(Sikradio).GetField("_" + side + "Settings", Private).GetValue(radio);
            int Value(string name) => (int)Call("GetValueFromControl", Field(name));
            TSession CommandSession()
            {
                var session = (TSession)Call("GetSession");
                Check(ReferenceEquals(session.Port, wire), "Only the simulated port may be used");
                session.AssumeMode(TSession.TMode.AT_COMMAND);
                wire.Commands.Clear();
                return session;
            }
            void Read(bool expectRemote = true)
            {
                CommandSession();
                Call("ReadCurrentSettings");
                Check(wire.Commands.Contains("ATI5") && (!expectRemote || wire.Commands.Contains("RTI5")), "Missing primary read");
                Check(!wire.Commands.Any(c => c.Contains("=") || c.EndsWith("&W") || c.EndsWith("TZ")), "Read changed the radio");
            }
            string Save(bool expectSuccess)
            {
                object[] args = { CommandSession(), null };
                // The normal button handler disables both group boxes during the transaction.
                Call("EnableConfigControls", false, false);
                bool ok;
                try
                {
                    Check(!Field("NETID").Enabled && !Field("RNETID").Enabled, "Parent containers still enabled");
                    ok = (bool)Call("TrySaveRadioSettings", args);
                }
                finally { Call("RestoreRadioControls"); }
                var message = (string)args[1];
                Check(ok == expectSuccess, "Unexpected save result " + ok + " " + message + " (" + string.Join(" ", wire.Commands) + ")");
                if (!ok) Check(!string.IsNullOrWhiteSpace(message), "No reason for failed save");
                return message;
            }
            void CheckValues()
            {
                foreach (string side in new[] { "Local", "Remote" })
                {
                    string prefix = side == "Remote" ? "R" : "";
                    var expected = side == "Remote" ? wire.Remote : wire.Local;
                    var settings = Loaded(side).Settings;
                    Check(settings.Count == Names.Length, side + " incomplete read, got " + settings.Count);
                    for (int i = 1; i < Names.Length; i++)
                    {
                        string name = prefix + Names[i];
                        Check(settings[Names[i]].Designator == "S" + i, name + " wrong register");
                        var field = Field(name);
                        Check(field.Enabled && (!(field is ComboBox) || !string.IsNullOrEmpty(field.Text)) &&
                            Value(name) == expected[i], name + " expected " + expected[i] + ", got " + field.Text);
                    }
                }
            }
            var retry = CommandSession();
            retry.AssumeMode(TSession.TMode.UNKNOWN);
            Check(retry.PutIntoATCommandMode() == TSession.TMode.AT_COMMAND &&
                wire.Commands.Contains("ATI") && !wire.Commands.Contains("+++"),
                "A previous failed detection prevented recognizing an SiK modem already in AT mode");
            Console.WriteLine("PASS reconnect from unknown mode recognizes the SiK banner");
            Read();
            CheckValues();
            Console.WriteLine("PASS full local and remote T2 data, including MANCHESTER and AUTO_POWER");
            var primary = "S0: FORMAT=26\r\nS1: NETID=88\r\nS2:AIR_SPEED=64\r\nS3:SERIAL_SPEED=57\r\n";
            var session = CommandSession();
            foreach (string extra in new[] { "ERROR\r\n", "S3:NETID=25\r\n" })
            {
                var mixed = session.GetSettings(extra, session.Board, primary, Loaded("Local").Settings, out _);
                Check(mixed["NETID"].Designator == "S1" && mixed["NETID"].GetValueAsString() == "88" &&
                    mixed["SERIAL_SPEED"].Designator == "S3" && !mixed.ContainsKey("AUTO_POWER"),
                    "Metadata overrode primary register numbers, values or names");
            }
            Console.WriteLine("PASS remote register numbers and primary values take priority over metadata");
            var invalidFile = Path.Combine(run, "bad.ini");
            File.WriteAllText(invalidFile, "DUTY_CYCLE = 70\r\nNETID = broken");
            var copy = Loaded("Local").Clone();
            Check(copy.LoadFromFile(invalidFile) == null && copy.Settings["NETID"].GetValueAsString() == "25" &&
                copy.Settings["DUTY_CYCLE"].GetValueAsString() == "100", "Invalid import partially applied or became zero");
            Console.WriteLine("PASS malformed numeric import rejected without changing the value");

            foreach (int[] side in new[] { wire.Local, wire.Remote })
            {
                side[3] = 999;
                side[4] = 30;
                side[11] = 75;
                side[12] = 25;
            }
            wire.Remote[9] = 434750;
            wire.Remote[12] = 42;
            wire.DescriptionCount = 0;
            Read();
            CheckValues();
            Save(true);
            Check(wire.Commands.Count == 0, "Saving unchanged values sent commands");
            Console.WriteLine("PASS missing descriptions retain unlisted values with no unintended writes");
            Call("BUT_Syncoptions_Click", null, EventArgs.Empty);
            Check(Value("RMAX_FREQ") == 434790 && Value("RLBT_RSSI") == 25, "Pairing settings were not copied");
            Field("RAUTO_POWER").Text = "0";
            Field("RMANCHESTER").Text = "1";
            Check(wire.Commands.Count == 0, "Copy wrote to the radio");
            Save(true);
            Check(wire.Remote[9] == 434790 && wire.Remote[12] == 25 && wire.Remote[16] == 0 && wire.Remote[13] == 1 &&
                wire.Commands.Count(c => c.StartsWith("RTS")) == 4 &&
                !wire.Commands.Any(c => c.StartsWith("AT") && c != "AT&T"),
                "Remote-only changes also wrote unrelated values");
            Console.WriteLine("PASS off-grid frequency and LBT copy with remote-only MANCHESTER and AUTO_POWER edits");

            wire.Local[3] = wire.Remote[3] = 25;
            wire.DescriptionCount = 2;
            Read();
            CheckValues();
            Console.WriteLine("PASS two-line supplemental query keeps all primary values");
            Field("NETID").Text = "invalid";
            Save(false);
            Check(!wire.Commands.Any(c => c.Contains("=") || c.EndsWith("&W") || c.EndsWith("TZ")),
                "Malformed numeric edit changed settings");
            Console.WriteLine("PASS invalid direct entry cannot become zero");
            wire.Truncated = true;
            Field("NETID").Text = "26";
            Save(false);
            Check(wire.Commands.Contains("ATI5") && !wire.Commands.Any(c => c.Contains("=") || c.EndsWith("&W") || c.EndsWith("TZ")),
                "Incomplete preflight snapshot permitted a write");
            wire.Truncated = false;
            Console.WriteLine("PASS incomplete preflight read prevents writing stale registers");
            foreach (var target in new[] { 1201, 25 })
            {
                Field("NETID").Text = Field("RNETID").Text = target.ToString();
                Save(true);
                foreach (string prefix in new[] { "AT", "RT" })
                {
                    string set = prefix + "S3=" + target;
                    int send = wire.Commands.IndexOf(set);
                    int verify = wire.Commands.LastIndexOf(prefix + "I5");
                    int persist = wire.Commands.IndexOf(prefix + "&W");
                    int reset = wire.Commands.IndexOf(prefix + "Z");
                    Check(send >= 0 && verify > send && persist > verify && reset > persist &&
                        wire.Commands.Count(c => c == prefix + "Z") == 1, "Wrong write/verify/save/reset sequence for " + set);
                }
                Check(wire.Local[3] == target && wire.Remote[3] == target, "NETID did not change");
            }
            Console.WriteLine("PASS direct entry and second save back to the original value without re-reading");
            Console.WriteLine("PASS setting values retained when the UI disables parent controls during save");

            Field("RNETID").Text = "26";
            wire.Reject = "RTS3=26";
            Save(false);
            Check(wire.Commands.Contains(wire.Reject) && !wire.Commands.Any(c => c.EndsWith("&W") || c.EndsWith("TZ")), "Rejected command persisted");
            Console.WriteLine("PASS rejected parameter does not persist or reset");
            wire.Reject = null;
            wire.Ignore = "RTS3=26";
            Save(false);
            Check(wire.Commands.Contains(wire.Ignore) && !wire.Commands.Any(c => c.EndsWith("&W") || c.EndsWith("TZ")), "Unverified command persisted");
            Console.WriteLine("PASS acknowledged change with incorrect readback fails");
            wire.Ignore = null;
            wire.Reject = "RT&W";
            Save(false);
            Check(wire.Commands.Contains("RT&W") && !wire.Commands.Contains("RTZ"), "Remote save failure was ignored");
            Console.WriteLine("PASS remote EEPROM failure reported without reboot");

            Field("NETID").Text = Field("RNETID").Text = "27";
            wire.Reject = "AT&W";
            var partial = Save(false);
            Check(wire.Commands.Contains("RT&W") && wire.Commands.IndexOf("AT&W") > wire.Commands.IndexOf("RT&W") &&
                !wire.Commands.Any(c => c.EndsWith("TZ")) && partial.Contains("遠端") && partial.Contains("本機") &&
                partial.Contains("儲存") && partial.Contains("確認") && partial.Contains("重啟") &&
                Loaded("Remote").Settings["NETID"].GetValueAsString() == "27" &&
                Loaded("Local").Settings["NETID"].GetValueAsString() == "25",
                "Partial EEPROM success was not correctly recorded or reported");
            Console.WriteLine("PASS remote EEPROM success and local EEPROM failure keep separate saved values");
            wire.Reject = null;
            Save(true);
            Check(!wire.Commands.Any(c => c.StartsWith("RTS") || c == "RT&W") && wire.Commands.Contains("AT&W") &&
                wire.Commands.Count(c => c == "RTZ") == 1 && wire.Commands.Count(c => c == "ATZ") == 1 &&
                wire.Commands.IndexOf("RTZ") < wire.Commands.IndexOf("ATZ") &&
                Loaded("Local").Settings["NETID"].GetValueAsString() == "27", "Retry did not recover local save and both resets");
            Console.WriteLine("PASS retry persists only the remaining change and completes both pending restarts");

            Field("NETID").Text = "28";
            wire.Reject = "AT&W";
            Save(false);
            Check(wire.Commands.Contains("AT&W") && !wire.Commands.Contains("ATZ") &&
                !wire.Commands.Any(c => c.StartsWith("RT")) && Field("BUT_savesettings").Enabled,
                "Failed local-only save restarted or blocked the controls");
            Console.WriteLine("PASS local-only EEPROM failure avoids reset and restores the controls");
            wire.Reject = null;

            wire.RemoteMissing = true;
            Read();
            Check(Loaded("Remote") == null && Loaded("Local").Settings.Count == Names.Length &&
                Field("lbl_status").Text.Contains("遠端") && Field("BUT_savesettings").Enabled,
                "Missing remote settings left a stale snapshot or blocked local setup");
            Field("NETID").Text = "55";
            Save(true);
            Check(wire.Local[3] == 55 && !wire.Commands.Any(c => c.StartsWith("RT")), "Local-only write attempted missing remote");
            Console.WriteLine("PASS unreadable remote is reported and local settings still work");

            Field("SERIAL_SPEED").Text = "115200";
            Save(true);
            Check(wire.Local[1] == 115 && wire.Commands.Count(c => c == "ATS1=115") == 1 &&
                wire.Commands.Count(c => c == "ATZ") == 1 && wire.Commands.Last() == "ATZ" &&
                !wire.Commands.Any(c => c.StartsWith("RT")), "Serial speed edit repeated reset or probed old baud");
            Console.WriteLine("PASS baud-only change sends the device code and one reboot without probing old baud");

            wire.RemoteMissing = false;
            wire.DescriptionCount = Names.Length;
            wire.Truncated = true;
            Read(false);
            Check(Field("lbl_status").Text.Contains("不完整") &&
                (Loaded("Local") == null || Loaded("Local").Settings.Keys.All(k => k == "FORMAT" || k == "SERIAL_SPEED")) &&
                (Loaded("Remote") == null || Loaded("Remote").Settings.Keys.All(k => k == "FORMAT" || k == "SERIAL_SPEED")),
                "A short primary reply was accepted as complete or metadata introduced unconfirmed settings");
            wire.Truncated = false;
            Read();
            CheckValues();
            Check(!Field("lbl_status").Text.Contains("不完整") && Field("BUT_savesettings").Enabled, "Complete re-read did not recover");
            Console.WriteLine("PASS short initial primary read stays incomplete until a full re-read");
            wire.Reject = "ATI3";
            Read();
            CheckValues();
            Check(Field("BUT_savesettings").Enabled && Field("ATI3").Text.Contains("未識別"),
                "Unknown band blocked otherwise valid settings");
            wire.Reject = null;
            Console.WriteLine("PASS missing band information preserves editable settings");
            TestKeyPrivacy(radio, wire, Field("lbl_status"));
        }
    }

    static void TestKeyPrivacy(Sikradio radio, Wire wire, Control status)
    {
        var captured = new List<string>();
        status.TextChanged += (sender, args) => captured.Add(status.Text);
        var appender = new log4net.Appender.MemoryAppender();
        log4net.Config.BasicConfigurator.Configure(log4net.LogManager.GetRepository(typeof(Sikradio).Assembly), appender);
        log4net.LogManager.GetLogger(typeof(Sikradio)).Info("test log marker");
        wire.Commands.Clear();
        try
        {
            radio.doCommand(wire, "ATI\r\nATI5");
            throw new InvalidOperationException("Accepted a multi-line command");
        }
        catch (FormatException) { }
        Check(wire.Commands.Count == 0, "Malformed command reached the wire");
        Console.WriteLine("PASS embedded newline rejected before transport");
        wire.KeyAvailable = true;
        foreach (string prefix in new[] { "AT", "RT" })
        {
            Check(radio.doCommand(wire, prefix + "&E=" + SampleKey).Contains("OK"), "Uppercase key echo not accepted");
            Check(radio.doCommand(wire, prefix + "&E?").Trim() == SampleKey.ToUpperInvariant(), "Lost raw key reply");
        }
        captured.AddRange(appender.GetEvents().Select(e => e.RenderedMessage));
        Check(captured.Contains("test log marker"), "Log test appender not receiving messages");
        Check(!captured.Any(s => s.IndexOf(SampleKey, StringComparison.OrdinalIgnoreCase) >= 0), "Key exposed in status or logs");
        Console.WriteLine("PASS key read/write echoed in uppercase and redacted in status and logs");
    }
}
