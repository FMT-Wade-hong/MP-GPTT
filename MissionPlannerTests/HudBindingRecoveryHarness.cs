using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MissionPlanner;
using MissionPlanner.Comms;
using MissionPlanner.Controls;
using MissionPlanner.GCSViews;
using MissionPlanner.Utilities;

internal static class HudBindingRecoveryHarness
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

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

    private static void Verify(string profile)
    {
        Settings.CustomUserDataDirectory = profile;
        Settings.AppConfigName = "HudBindingRecovery";
        Settings.FileName = "hud-binding.xml";
        Settings.Instance["FMT_ShowAirspace"] = "False";
        GMap.NET.GMaps.Instance.Mode = GMap.NET.AccessMode.CacheOnly;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls = true;
        using (var link = new MAVLinkInterface { sysidcurrent = 1, compidcurrent = 1 })
        using (var stream = new CommsInjection())
        {
            int writes = 0;
            stream.WriteCallback += (sender, bytes) => Interlocked.Increment(ref writes);
            link.BaseStream = stream;
            MainV2.comPort = link;
            using (var view = new FlightData())
            using (var form = new Form { ClientSize = new Size(1300, 800), ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) })
            {
                // Drive the production scheduling method directly so the normal loop cannot race the test.
                var type = typeof(FlightData);
                view.Load -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), view,
                    type.GetMethod("FlightData_Load", Hidden));
                var hud = (HUD)type.GetField("hud1", Hidden).GetValue(view);
                hud.opengl = false;
                form.Controls.Add(view);
                view.Dock = DockStyle.Fill;
                form.Show();
                Application.DoEvents();
                var state = link.MAV.cs;
                var update = type.GetMethod("updateBindingSource", Hidden);
                var pending = type.GetField("pendingBindingUpdate", Hidden);
                var run = type.GetMethod("RunBindingSourceUpdate", Hidden);
                Action queue = () =>
                {
                    Thread.Sleep(125);
                    state.roll += 1;
                    state.alt = 100 + state.roll;
                    Task.Run(() => update.Invoke(view, null)).GetAwaiter().GetResult();
                };
                Action<string> verify = phase =>
                {
                    Application.DoEvents();
                    if (hud.roll != state.roll || hud.alt != state.alt)
                        throw new InvalidOperationException($"{phase}: HUD roll/alt {hud.roll}/{hud.alt}, expected {state.roll}/{state.alt}");
                };
                queue();
                verify("initial binding");
                for (int i = 0; i < 4; i++)
                {
                    view.Hide();
                    queue();
                    verify("hidden page");
                    view.Show();
                    queue();
                    verify("restored page");
                }
                stream.Close();
                stream.Open();
                queue();
                verify("reconnected stream");
                queue();
                link.sysidcurrent = 2;
                state = link.MAV.cs;
                state.roll = 30;
                state.alt = 130;
                verify("vehicle changed with a pending update");
                link.sysidcurrent = 1;
                state = link.MAV.cs;
                queue();
                verify("original vehicle");
                queue();
                typeof(Control).GetMethod("RecreateHandle", Hidden).Invoke(view, null);
                Application.DoEvents();
                queue();
                verify("normal handle recreation");

                for (int i = 0; i < 4; i++)
                {
                    queue();
                    var obsolete = pending?.GetValue(view);
                    typeof(Control).GetMethod("DestroyHandle", Hidden).Invoke(view, null);
                    _ = view.Handle;
                    view.Hide();
                    view.Show();
                    Application.DoEvents();
                    queue();
                    if (pending != null)
                    {
                        var current = pending.GetValue(view);
                        if (current == null || obsolete == null || ReferenceEquals(current, obsolete))
                            throw new InvalidOperationException("Recreated handle did not schedule a fresh update.");
                        var before = hud.roll;
                        run.Invoke(view, new[] { obsolete });
                        if (hud.roll != before)
                            throw new InvalidOperationException("Obsolete callback refreshed the HUD.");
                        if (!ReferenceEquals(current, pending.GetValue(view)))
                            throw new InvalidOperationException("Obsolete callback released the new update.");
                        Task.Run(() => update.Invoke(view, null)).GetAwaiter().GetResult();
                        if (!ReferenceEquals(current, pending.GetValue(view)))
                            throw new InvalidOperationException("Concurrent requests were not coalesced.");
                    }
                    verify("destroyed and restored handle");
                    queue();
                    verify("subsequent refresh");
                }
            }
            if (writes != 0) throw new InvalidOperationException("Unexpected writes to test transport.");
        }
        Console.WriteLine("PASS: HUD page changes, reconnect, discarded and obsolete callbacks, subsequent updates. No vehicle writes.");
    }
}
