using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Controls;
using MissionPlanner.GCSViews;
using MissionPlanner.GCSViews.ConfigurationView;
using MissionPlanner.Utilities;

internal static class Radio923LayoutHarness
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Setting = "FMT_ShowRadio923Bar";

    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            var file = Path.Combine(args[0], name + (name == "FMTPlanner" ? ".exe" : ".dll"));
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        try { Verify(args[1]); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static object Report(Type type, int count)
    {
        var report = Activator.CreateInstance(type, true);
        var nodes = type.GetField("Nodes");
        var row = nodes.FieldType.GetElementType();
        var data = Array.CreateInstance(row, count);
        for (int i = 0; i < count; i++) data.SetValue(Activator.CreateInstance(row, true), i);
        nodes.SetValue(report, data);
        return report; // At = 0, elapsed time is supplied to Present.
    }

    private static CheckBox Toggle(ConfigPlanner page) =>
        (CheckBox)page.Controls.Find("CHK_FmtShowRadio923", true)[0];

    private static void Verify(string profile)
    {
        Application.EnableVisualStyles();
        System.Threading.Thread.CurrentThread.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("zh-TW");
        Settings.CustomUserDataDirectory = profile;
        Settings.AppConfigName = "Radio923Layout";
        Settings.FileName = "layout.xml";
        Settings.Instance["FMT_ShowAirspace"] = "False";
        GMap.NET.GMaps.Instance.Mode = GMap.NET.AccessMode.CacheOnly;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        using (var link = new MAVLinkInterface { sysidcurrent = 1, compidcurrent = 1 })
        using (var stream = new CommsInjection())
        {
            stream.WriteCallback += (sender, bytes) => throw new InvalidOperationException("Unexpected vehicle write");
            link.BaseStream = stream;
            MainV2.comPort = link;
            using (var view = new FlightData())
            using (var form = new Form { ClientSize = new Size(1100, 800), ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) })
            {
                // Keep the normal telemetry worker stopped and drive the real bar with synthetic reports.
                view.Load -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), view,
                    typeof(FlightData).GetMethod("FlightData_Load", Hidden));
                T Field<T>(string name) => (T)typeof(FlightData).GetField(name, Hidden).GetValue(view);
                Field<HUD>("hud1").opengl = false;
                var left = Field<SplitContainer>("SubMainLeft");
                var tabs = view.tabControlactions;
                var map = Field<TableLayoutPanel>("tableMap");
                var options = Field<Control>("panel1");
                var bar = Field<Control>("fmtRadio923");
                var present = bar.GetType().GetMethod("Present", Hidden);
                var reportType = present.GetParameters()[0].ParameterType;
                var single = Report(reportType, 1);
                var four = Report(reportType, 4);
                form.Controls.Add(view);
                form.Show();
                // Size the child independently of the physical desktop.
                int Px(int logical) => (int)Math.Round(logical * bar.DeviceDpi / 96.0);
                view.Size = new Size(Px(1700), Px(800));
                Application.DoEvents();
                var leftBounds = left.Bounds;
                var tabBounds = tabs.Bounds;
                int fullHeight = options.Bottom;
                int optionHeight = options.Height;
                Check(map.Parent == view.MainHcopy.Panel2 && bar.Parent == map && map.GetRow(bar) == 3,
                    "Radio strip must be in the fourth map row");

                void VerifyBounds(bool visible)
                {
                    Application.DoEvents();
                    Check(left.Bounds == leftBounds && tabs.Bounds == tabBounds, "Left information pane changed");
                    Check(bar.Visible == visible && options.Height == optionHeight, "Wrong visibility or options height");
                    // tableMap can have a one-pixel grid line at each cell boundary.
                    if (visible)
                        Check(bar.Height > 0 && bar.Width == options.Width && bar.Left == options.Left &&
                            bar.Top >= options.Bottom && bar.Top <= options.Bottom + 1 &&
                            Math.Abs(bar.Bottom - map.ClientSize.Height) <= 1,
                            $"Radio strip {bar.Bounds} not flush below options {options.Bounds} on map {map.ClientSize}");
                    else
                        Check(options.Bottom == fullHeight && map.ClientSize.Height - options.Bottom <= 2,
                            "Hidden strip still reserves map space");
                }
                void Show(object report, long now, bool visible)
                {
                    present.Invoke(bar, new object[] { report, now });
                    VerifyBounds(visible);
                }
                VerifyBounds(false);
                Show(single, 0, true);
                int wide = bar.Height;
                view.Width += Px(580) - map.Width;
                VerifyBounds(true);
                int narrow = bar.Height;
                Check(narrow > wide, "Resizing did not wrap telemetry");
                Show(four, 0, true);
                Check(bar.Height > narrow, "Extra nodes did not expand the strip");
                Show(four, 3201, true);
                Check(bar.Height < wide, "Timeout did not collapse to one line");
                Show(four, 10001, false);
                Show(single, 0, true);
                view.Width += Px(1150) - map.Width;
                VerifyBounds(true);
                Check(bar.Height == wide, "Wide layout not restored");
                for (int i = 0; i < 10; i++)
                {
                    view.Width += Px(1020) - (i % 2) - options.Width;
                    VerifyBounds(true);
                    Check(bar.Height == (i % 2 == 0 ? wide : narrow),
                        $"Wrong height near wrap threshold: {bar.Bounds}, preferred {bar.GetPreferredSize(bar.Size)}, map {map.ClientSize}, iteration {i}");
                }
                view.Width += Px(1150) - map.Width;
                VerifyBounds(true);

                var swap = typeof(FlightData).GetMethod("SwapHud1AndMap", Hidden);
                swap.Invoke(view, null);
                VerifyBounds(true);
                Check(map.Parent == left.Panel1 && bar.Parent == map, "Radio strip did not follow swapped map");
                swap.Invoke(view, null);
                VerifyBounds(true);
                using (var page = new ConfigPlanner())
                {
                    page.CreateControl();
                    page.PerformLayout();
                    var toggle = Toggle(page);
                    Check(toggle.Checked && toggle.Enabled && toggle.Visible, "Show radio must default to enabled");
                    foreach (Control other in page.Controls)
                        if (other != toggle && other.Visible)
                            Check(!toggle.Bounds.IntersectsWith(other.Bounds), "Radio checkbox overlaps " + other.Name);
                    toggle.Checked = false;
                    Check(!Settings.Instance.GetBoolean(Setting, true), "Disable preference missing");
                    Show(single, 0, false);
                    Show(four, 0, false);
                    Settings.Instance.Save();
                    Settings.config.Remove(Setting);
                    Settings.Instance.Load();
                }
                using (var page = new ConfigPlanner())
                {
                    var toggle = Toggle(page);
                    Check(!toggle.Checked, "Settings page forgot the disabled preference");
                    toggle.Checked = true;
                    Check(Settings.Instance.GetBoolean(Setting, false), "Enable preference missing");
                    Show(four, 0, true);
                    Show(null, 0, false);
                }
            }
        }
        Console.WriteLine("PASS: Radio923 map-only layout, resize, 1/4 nodes, timeout, clear, HUD swap and settings.");
    }
}
