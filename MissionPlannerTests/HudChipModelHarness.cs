using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Controls;
using MissionPlanner.GCSViews;
using MissionPlanner.GCSViews.ConfigurationView;
using MissionPlanner.Utilities;

internal static class HudChipModelHarness
{
    private const string Model = "STM32H743";
    private const string Mixed = "AIDC 黑翼 " + Model;
    private const string MixedFull = Mixed + "VIT6";
    private const string Firmware = "ArduCopter V4.7.3";
    private const string UidA = "1234567890abcd123456789A000000000000";
    private const string UidB = "1234567890abcd123456789B000000000000";
    private const string ManualB = "舊機 STM32F765";
    private const string Delayed = "備用 STM32H753";
    private const string LegacyDraft = "AIDC 黑翼 STM32H743";
    private static string ChipFile => Path.Combine(Settings.GetUserDataDirectory(), Settings.FileName + ".hud-chip");

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            string file = Path.Combine(args[0], name + (name == "FMTPlanner" ? ".exe" : ".dll"));
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        try { InitProfile(args[1], args[3]); Verify(args[2], args[3]); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }

    private static Form Host(Control control, Size size)
    {
        var form = new Form { ClientSize = size, ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) };
        control.Dock = DockStyle.Fill;
        form.Controls.Add(control);
        form.Show();
        Application.DoEvents();
        return form;
    }

    private static void InitProfile(string profile, string phase)
    {
        Application.EnableVisualStyles();
        Settings.CustomUserDataDirectory = profile;
        Settings.AppConfigName = "HudChipModelTest";
        Settings.FileName = phase.StartsWith("legacy") ? "legacy.xml" : "hud-chip-test.xml";
        if (phase == "legacy")
        {
            Directory.CreateDirectory(Settings.GetUserDataDirectory());
            File.WriteAllText(ChipFile, "<MainChipModel show=\"true\">" + LegacyDraft + "</MainChipModel>");
        }
        Settings.Instance["FMT_ShowAirspace"] = "False";
        GMap.NET.GMaps.Instance.Mode = GMap.NET.AccessMode.CacheOnly;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("zh-TW");
        ThemeManager.LoadTheme("FMT-SkyBlue.mpsystheme");
    }

    private static void Verify(string output, string phase)
    {
        using (var link = new MAVLinkInterface { sysidcurrent = 1, compidcurrent = 1 })
        using (var stream = new CommsInjection())
        {
            int writes = 0;
            stream.WriteCallback += (sender, bytes) => Interlocked.Increment(ref writes);
            stream.Close();
            link.BaseStream = stream;
            MainV2.comPort = link;
            var page = new ConfigPlanner();
            var form = Host(page, new Size(1080, 890));
            page.Activate();
            ThemeManager.ApplyThemeTo(page);
            var title = page.Controls.Find("LBL_FmtChipModel", true)[0];
            var show = (CheckBox)page.Controls.Find("CHK_FmtShowChipModel", true)[0];
            var input = (TextBox)page.Controls.Find("TXT_FmtChipModel", true)[0];
            Require(title.Text == "主晶片型號" && show.Visible && input.Visible && input.Enabled && !input.ReadOnly,
                "Missing title, checkbox or editable input");
            Require(title.Right < show.Left && show.Right < input.Left &&
                input.Top > page.Controls.Find("BUT_FmtMapIcons", true)[0].Bottom, "Chip row overlaps adjacent controls");
            foreach (Control c in page.Controls)
                Require(!(c is Label && c.Visible && c.Left >= input.Right && c.Top < input.Bottom && c.Bottom > input.Top),
                    "Unexpected description after the chip input");
            string draft = phase.StartsWith("legacy") ? LegacyDraft : phase == "edit" ? "" : "離線草稿";
            Require(show.Checked == (phase != "hidden") && input.Text == draft,
                "Unexpected model or checkbox on startup in " + phase);
            var refresh = typeof(ConfigPlanner).GetMethod("RefreshChipModel", BindingFlags.NonPublic | BindingFlags.Instance);
            Action sync = () => refresh.Invoke(page, null);
            if (phase.StartsWith("legacy"))
            {
                TestMigration(phase, link, stream, input, sync);
                form.Dispose();
            }
            else if (phase == "edit")
            {
                VerifyDetection();
                input.Text = "離線草稿";
                stream.Open();
                SelectBoard(link, UidA);
                sync();
                Require(input.Text == "", "Offline draft applied to an unknown board");
                input.Text = MixedFull;
                Thread.Sleep(650);
                Application.DoEvents();
                using (var image = new Bitmap(page.Width, page.Height))
                {
                    page.DrawToBitmap(image, page.ClientRectangle);
                    var preview = Rectangle.Intersect(page.ClientRectangle, new Rectangle(0, input.Top - 85, 680, 128));
                    using (var row = image.Clone(preview, image.PixelFormat))
                        row.Save(Path.Combine(output, "chip-settings.png"), ImageFormat.Png);
                }
                Require(File.ReadAllText(ChipFile).Contains("manual=\"" + MixedFull + "\""),
                    "The idle timer did not persist the model before closing the page");
                form.Dispose();
            }
            else
            {
                if (phase == "restore")
                {
                    TestLink(link, stream, show, input, sync);
                    show.Checked = false;
                    Require(input.Text == MixedFull, "Unchecking erased the saved model");
                    form.Dispose(); // No idle tick before closing. The next process must still see the change.
                    Render(output, new Size(320, 240), false);
                    Render(output, new Size(704, 396), false);
                    Render(output, new Size(480, 360), true);
                }
                else
                {
                    stream.Open();
                    SelectBoard(link, UidB);
                    sync();
                    Require(input.Text == ManualB, "Manual override for B was not persisted");
                    SelectBoard(link, UidA.ToUpperInvariant());
                    sync();
                    Require(input.Text == MixedFull, "Switching UIDs overwrote the first board");
                    SelectBoard(link, new string('0', 36), 77);
                    sync();
                    Require(input.Text == Delayed, "Delayed legacy UID was not persisted");
                    form.Dispose();
                }
            }
            Require(writes == 0, "Unexpected writes to the simulated transport");
            Console.WriteLine("PASS chip model " + phase + ", zero vehicle writes");
        }
    }

    private static void VerifyDetection()
    {
        var type = typeof(FlightData).Assembly.GetType("MissionPlanner.FMT.FmtChipDetection", true);
        var extract = type.GetMethod("ExtractModel", BindingFlags.NonPublic | BindingFlags.Static);
        string detect(string text) => (string)extract.Invoke(null, new object[] { text });
        Require(detect("# board\nMCU STM32H7xx STM32H743xx\n") == Model, "Missing hwdef MCU");
        Require(detect("AIDC STM32H743") == Model, "Missing board MCU");
        Require(string.IsNullOrEmpty(detect("Custom-Board 12345678 01234567 ABCDEF12")), "Guessed MCU from serial number");
        Require(string.IsNullOrEmpty(detect("MCU STM32H7xx")), "Reported family as exact MCU");
    }

    private static void TestMigration(string phase, MAVLinkInterface link, CommsInjection stream, TextBox input, Action sync)
    {
        using (var view = new FlightData())
        {
            var update = typeof(FlightData).GetMethod("updateBindingSourceWork", BindingFlags.NonPublic | BindingFlags.Instance);
            void check(string model, string manual = "", string firmware = "ArduPlane V4.7.4-beta1")
            {
                sync();
                update.Invoke(view, null);
                Require(input.Text == manual && FlightData.myhud.MainChipModel == model &&
                    FlightData.myhud.MainChipFirmware == firmware,
                    $"Unexpected editor/HUD in {phase}: '{input.Text}', '{FlightData.myhud.MainChipModel}', '{FlightData.myhud.MainChipFirmware}'");
            }

            stream.Open();
            var mav = link.MAV;
            mav.lastvalidpacket = DateTime.UtcNow;
            mav.VersionString = "ArduPlane V4.7.4-beta1 (87818d91)";
            if (phase == "legacy")
            {
                // MAVLink 1 ChibiOS serial words are little-endian. These bytes are UidA in MAVLink 2.
                mav.SoftwareVersions = "ChibiOS: 1234abcd";
                mav.SerialString = "CustomBoard 78563412 12CDAB90 9A785634";
                check("主晶片未識別");
                foreach (ToolStripItem item in input.ContextMenuStrip.Items)
                    if (item.Text == "套用離線草稿") item.PerformClick();
                check(LegacyDraft, LegacyDraft);
                mav.SoftwareVersions = "NuttX";
                check("主晶片未識別");
                mav.SoftwareVersions = "ChibiOS: 1234abcd";
                check(LegacyDraft, LegacyDraft);
                mav.SerialString = "STM32F765 78563412 12CDAB90 9B785634";
                check("STM32F765", "", "韌體未識別");
                mav.VersionString = "ArduPlane V4.7.4-beta1 (2132cdef)";
                check("STM32F765");
            }
            else
            {
                // After restart the same two controllers send UID2 before either sends its hardware banner.
                mav.cs.uid2 = UidA;
                check(LegacyDraft, LegacyDraft);
                mav.cs.uid2 = UidB;
                check(phase == "legacy-reload" ? "STM32F765" : "STM32H753", "", "韌體未識別");
                mav.VersionString = "ArduPlane V4.7.4-beta1 (2132cdef)";
                check(phase == "legacy-reload" ? "STM32F765" : "STM32H753");
                if (phase == "legacy-updated") return;
                mav.SerialString = "STM32H753 78563412 12CDAB90 9B785634";
                check("STM32H753");
            }

            // Wait for the actual writer. Polling the file can race the Windows replacement operation.
            var automatic = phase == "legacy" ? "STM32F765" : "STM32H753";
            var type = typeof(FlightData).Assembly.GetType("MissionPlanner.FMT.FmtMainChipModel", true);
            var pending = (System.Threading.Tasks.Task)type.GetField("pendingWrite",
                BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            Require(pending.Wait(3000) && File.ReadAllText(ChipFile).Contains("auto=\"" + automatic + "\""),
                "Automatic model cache did not reach disk");
        }
    }

    private static void SelectBoard(MAVLinkInterface link, string uid, ulong legacy = 7)
    {
        link.MAV.cs.uid2 = uid;
        link.MAV.cs.uid = legacy;
        link.MAV.SerialString = "AIDC STM32H743";
        link.MAV.VersionString = Firmware + " (abcd1234)";
        link.MAV.lastvalidpacket = DateTime.UtcNow;
    }

    private static void TestLink(MAVLinkInterface link, CommsInjection stream, CheckBox show, TextBox input, Action sync)
    {
        // Leave the view unhosted so its normal telemetry loop and map downloads cannot start.
        using (var view = new FlightData())
        {
            var update = typeof(FlightData).GetMethod("updateBindingSourceWork", BindingFlags.NonPublic | BindingFlags.Instance);
            void check(string expected, string test, string version = Firmware)
            {
                update.Invoke(view, null);
                var hud = FlightData.myhud;
                if (expected == "") version = "";
                Require((hud.MainChipModel ?? "") == expected && (hud.MainChipFirmware ?? "") == version,
                    $"HUD during {test}: '{hud.MainChipModel}' / '{hud.MainChipFirmware}' expected '{expected}' / '{version}'");
                sync();
            }
            stream.Open();
            link.MAV.lastvalidpacket = DateTime.MinValue;
            check("", "open port without telemetry");
            SelectBoard(link, UidA.ToUpperInvariant());
            check(MixedFull, "restored manual model preferred to automatic");
            Require(input.Text == MixedFull, "Manual override missing from settings");
            link.logreadmode = true;
            check("", "TLOG playback");
            link.logreadmode = false;
            check(MixedFull, "live data");
            stream.Close();
            check("", "disconnect");
            stream.Open();
            link.MAV.lastvalidpacket = DateTime.UtcNow.AddSeconds(-5);
            check("", "stale data");
            link.MAV.lastvalidpacket = DateTime.UtcNow;
            check(MixedFull, "reconnection");
            show.Checked = false;
            check("", "hidden");
            show.Checked = true;
            input.Text = "   ";
            check(Model, "blank override returns to automatic");
            input.Text = " " + Mixed + " ";
            check(Mixed, "trimmed text");
            input.Text = MixedFull;
            check(MixedFull, "full Chinese and Latin model");

            // Same SYSID, legacy UID and MAVState, different extended UID. Switch before the save timer fires.
            SelectBoard(link, UidB);
            link.MAV.SerialString = "STM32F765";
            link.MAV.VersionString = "ArduPlane V4.6.2 (aaaabbbb)";
            check("STM32F765", "different UID on reused connection", "ArduPlane V4.6.2");
            Require(input.Text == "", "A's manual override leaked to B's editor");
            input.Text = ManualB;
            check(ManualB, "second manual model", "ArduPlane V4.6.2");

            link.sysidcurrent = 2;
            link.MAV.lastvalidpacket = DateTime.UtcNow;
            check("主晶片未識別", "unknown vehicle without a UID", "韌體未識別");
            Require(input.Text == "", "Pending UID inherited an old edit");
            // CurrentState initially inherits the last GCS preference until a heartbeat identifies the vehicle.
            link.MAV.apname = MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA;
            link.MAV.aptype = MAVLink.MAV_TYPE.QUADROTOR;
            link.setAPType(link.MAV.sysid, link.MAV.compid);
            link.MAV.cs.version = new Version(4, 7, 3, 255);
            input.Text = Delayed;
            check(Delayed, "pending manual override and numeric firmware");
            link.MAV.cs.uid2 = new string('0', 36);
            link.MAV.cs.uid = 77;
            check(Delayed, "late legacy UID");
            input.Text = Delayed + "A";
            check(Delayed + "A", "new edit before the pending UID write is flushed");
            input.Text = Delayed;
            link.MAV.VersionString = "ArduPlane V4.6.2 (older banner)";
            check(Delayed, "numeric firmware supersedes an out-of-date banner");
            link.sysidcurrent = 1;
            link.MAV.lastvalidpacket = DateTime.UtcNow;
            check(ManualB, "return to previous system", "ArduPlane V4.6.2");
            SelectBoard(link, UidA);
            check(MixedFull, "return to first UID");
            Console.WriteLine("PASS automatic detection, UID2 switching, delayed legacy UID, firmware, disconnect and playback");
        }
    }

    private static void Render(string output, Size size, bool gl)
    {
        var hud = new HUD { opengl = gl, streamjpgenable = gl, connected = true,
            SixteenXNine = size.Width * 9 == size.Height * 16, airspeed = 18, groundspeed = 16, alt = 72,
            groundColor1 = ThemeManager.HudGroundTop, groundColor2 = ThemeManager.HudGroundBot,
            skyColor1 = ThemeManager.HudSkyTop, skyColor2 = ThemeManager.HudSkyBot, hudcolor = ThemeManager.HudText,
            batterylevel = 23.4f, batteryremaining = 83, current = 4.6f,
            altunit = "m", speedunit = "m/s", distunit = "m", gpsfix = 3, prearmstatus = true,
            mode = "LOITER", linkqualitygcs = 95, heading = 90, targetheading = 90, batteryon2 = false };
        using (var form = Host(hud, size))
        {
            if (gl && !hud.opengl) { Console.WriteLine("SKIP OpenGL context unavailable"); return; }
            Bitmap capture(string text)
            {
                hud.MainChipModel = text;
                Application.DoEvents();
                Thread.Sleep(55);
                hud.Refresh();
                return hud.GetSnapshot();
            }
            int redPixels(string text, string preview = null)
            {
                using (var image = capture(text))
                {
                    Require(image.Size == size, "Unexpected HUD size");
                    if (preview != null)
                        image.Save(Path.Combine(output, "hud-chip-" + preview + size.Width + ".png"), ImageFormat.Png);
                    int red = 0;
                    for (int y = size.Height / 15; y < size.Height / 5; y++)
                    for (int x = size.Width * 2 / 3; x < size.Width; x++)
                    {
                        var c = image.GetPixel(x, y);
                        if (c.R > 150 && c.G < 110 && c.B < 110) red++;
                    }
                    return red;
                }
            }
            // Compare the suffix pixels rather than just the properties to catch clipping or a lost second line.
            int changedRow(Bitmap before, Bitmap after, string message)
            {
                int count = 0, sum = 0;
                for (int y = size.Height / 15; y < size.Height / 5; y++)
                for (int x = size.Width * 2 / 3; x < size.Width; x++)
                {
                    var a = before.GetPixel(x, y);
                    var b = after.GetPixel(x, y);
                    if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 40)
                    {
                        count++;
                        sum += y;
                    }
                }
                Require(count >= 4, message);
                return sum / count;
            }
            int baseline = redPixels("");
            int modelOnly = redPixels(Model);
            Require(modelOnly > baseline + 30, "No red chip text in upper right");
            hud.MainChipFirmware = Firmware;
            Require(redPixels(Model, "") > modelOnly + 15, "No red firmware text in upper right");
            using (var both = capture(Model))
            using (var changedModel = capture("STM32H723"))
            {
                hud.MainChipFirmware = "ArduCopter V4.7.8";
                using (var changedFirmware = capture(Model))
                {
                    int y1 = changedRow(both, changedModel, "Model suffix missing");
                    int y2 = changedRow(both, changedFirmware, "Firmware suffix missing");
                    Require(y2 > y1 + 2, "Firmware did not render below the main chip");
                }
            }
            hud.MainChipFirmware = Firmware;
            hud.connected = false;
            Require(redPixels(Model) == baseline, "Disconnected HUD retained chip or firmware text");
            hud.connected = true;
            hud.MainChipFirmware = "";
            Require(redPixels("") == baseline, "Clearing the model left stale pixels");
            hud.MainChipFirmware = Firmware;
            void checkFullText(string text, string preview)
            {
                int first = redPixels(text, preview);
                Require(first > baseline + 30 && hud.MainChipModel == text, "Model was lost: " + text);
                Require(redPixels(text) == first, "Model moved on its second frame: " + text);
                using (var image = hud.GetSnapshot())
                {
                    // Leave the gap between the roll scale and the text free of red annotation pixels.
                    for (int y = size.Height / 15; y < size.Height / 5; y++)
                    for (int x = size.Width * 3 / 5; x < size.Width * 16 / 25; x++)
                    {
                        var c = image.GetPixel(x, y);
                        Require(c.R < 150 || c.G >= 110 || c.B >= 110, "Model overlaps the roll scale");
                    }
                }
                // Identical prefixes and equal-length suffixes expose truncation even if the property is intact.
                string prefix = text.Substring(0, text.Length - 4);
                using (var ones = capture(prefix + "1111"))
                using (var eights = capture(prefix + "8888"))
                    changedRow(ones, eights, "Model suffix not visible: " + text);
            }
            checkFullText(Mixed, "mixed-");
            checkFullText(MixedFull, "mixed-full-");
            checkFullText(new string('W', 64), "64-");
            if (!hud.SixteenXNine)
            {
                var original = size;
                int before = redPixels(MixedFull);
                form.ClientSize = size = new Size(640, 480);
                Require(redPixels(MixedFull) > before, "Chip layout did not grow with the live HUD");
                form.ClientSize = size = original;
                Require(redPixels(MixedFull) == before, "Chip layout changed after restoring HUD size");
            }
            hud.connected = false;
            Require(redPixels(MixedFull) == baseline, "Disconnected HUD retained mixed text");
            Require(!gl || hud.opengl, "OpenGL fell back to GDI during rendering");
            Console.WriteLine("PASS " + (gl ? "OpenGL " : "GDI ") + size + " two red lines, mixed and 64-character suffixes, removal");
        }
    }
}
