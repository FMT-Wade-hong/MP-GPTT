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

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            string file = Path.Combine(args[0], name + (name == "FMTPlanner" ? ".exe" : ".dll"));
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        try { InitProfile(args[1]); Verify(args[2], args[3]); return 0; }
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

    private static void InitProfile(string profile)
    {
        Application.EnableVisualStyles();
        Settings.CustomUserDataDirectory = profile;
        Settings.AppConfigName = "HudChipModelTest";
        Settings.FileName = "hud-chip-test.xml";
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
            Require(show.Checked == (phase == "restore") && input.Text == (phase == "edit" ? "" : Model),
                "Unexpected model or checkbox on startup in " + phase);
            if (phase == "edit")
            {
                input.Text = Model;
                show.Checked = true;
                Thread.Sleep(650);
                Application.DoEvents();
                using (var image = new Bitmap(page.Width, page.Height))
                {
                    page.DrawToBitmap(image, page.ClientRectangle);
                    var preview = Rectangle.Intersect(page.ClientRectangle, new Rectangle(0, input.Top - 85, 680, 128));
                    using (var row = image.Clone(preview, image.PixelFormat))
                        row.Save(Path.Combine(output, "chip-settings.png"), ImageFormat.Png);
                }
                // Exit without disposing the page to verify the idle save on the next process start.
            }
            else
            {
                if (phase == "restore")
                {
                    TestLink(link, stream, show, input);
                    Render(output, new Size(320, 240), false);
                    Render(output, new Size(704, 396), false);
                    Render(output, new Size(480, 360), true);
                    show.Checked = false;
                    Require(input.Text == Model, "Unchecking erased the saved model");
                }
                form.Dispose(); // No idle tick before closing. The next process must still see the change.
            }
            Require(writes == 0, "Unexpected writes to the simulated transport");
            Console.WriteLine("PASS chip model " + phase + ", zero vehicle writes");
        }
    }

    private static void TestLink(MAVLinkInterface link, CommsInjection stream, CheckBox show, TextBox input)
    {
        // Leave the view unhosted so its normal telemetry loop and map downloads cannot start.
        using (var view = new FlightData())
        {
            var update = typeof(FlightData).GetMethod("updateBindingSourceWork", BindingFlags.NonPublic | BindingFlags.Instance);
            Action<string, string> check = (expected, test) =>
            {
                update.Invoke(view, null);
                Require((FlightData.myhud.MainChipModel ?? "") == expected, "Unexpected HUD model during " + test);
            };
            stream.Open();
            link.MAV.lastvalidpacket = DateTime.MinValue;
            check("", "open port without telemetry");
            link.MAV.lastvalidpacket = DateTime.UtcNow;
            check(Model, "connection");
            link.logreadmode = true;
            check("", "TLOG playback");
            link.logreadmode = false;
            check(Model, "live data");
            stream.Close();
            check("", "disconnect");
            stream.Open();
            link.MAV.lastvalidpacket = DateTime.UtcNow.AddSeconds(-5);
            check("", "stale data");
            link.MAV.lastvalidpacket = DateTime.UtcNow;
            check(Model, "reconnection");
            show.Checked = false;
            check("", "hidden");
            show.Checked = true;
            input.Text = "   ";
            check("", "blank");
            input.Text = " " + Model + " ";
            check(Model, "trimmed text");
            input.Text = MixedFull;
            check(MixedFull, "full Chinese and Latin model");
            input.Text = Model;
            stream.Close();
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
            int baseline = redPixels("");
            Require(redPixels(Model, "") > baseline + 30, "No red chip text in upper right");
            hud.connected = false;
            Require(redPixels(Model) == baseline, "Disconnected HUD retained chip text");
            hud.connected = true;
            Require(redPixels("") == baseline, "Clearing the model left stale pixels");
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
                {
                    int changed = 0;
                    for (int y = size.Height / 15; y < size.Height / 5; y++)
                    for (int x = size.Width * 2 / 3; x < size.Width; x++)
                    {
                        var a = ones.GetPixel(x, y);
                        var b = eights.GetPixel(x, y);
                        if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 40) changed++;
                    }
                    Require(changed >= 4, "Model suffix not visible: " + text);
                }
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
            Console.WriteLine("PASS " + (gl ? "OpenGL " : "GDI ") + size + " red text, mixed and 64-character suffixes, removal");
        }
    }
}
