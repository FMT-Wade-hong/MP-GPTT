using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Threading;
using System.Windows.Forms;

// Exercise the built WinForms page, including async COM handoff, with an in-memory RD923.
internal static class Radio923PageHarness
{
    const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public | BindingFlags.Static;
    static Assembly app;
    static Control page;
    static MockRadio wire;
    static string output;
    static int checks;
    static Control Find(string name) => page.Controls.Find("radio923" + name, true).Single();
    static string Status => Find("Status").Text;
    static void Check(bool result, string text)
    {
        if (!result) throw new Exception(text + " / " + Status);
        checks++;
    }

    sealed class MockRadio : RealProxy
    {
        public int Opened, Closed, Sets, Exits, Restarts;
        public bool Legacy, Rejected, FailRestart, Stall, FailExit;
        public readonly ManualResetEvent QualitySent = new ManualResetEvent(false);
        public string Settings = "923000,57600,100000,100,25,0,1,1,1";
        readonly Queue<int> input = new Queue<int>();
        readonly MethodInfo frame;
        public MockRadio(Type contract, Type session) : base(contract)
        {
            frame = session.GetMethod("Frame", Any);
        }

        public override IMessage Invoke(IMessage call)
        {
            var m = (IMethodCallMessage)call;
            object result = null;
            switch (m.MethodName)
            {
                case "Dispose": Closed++; break;
                case "ReadByte":
                    if (input.Count == 0) { Thread.Sleep(5); result = -1; }
                    else result = input.Dequeue();
                    break;
                case "Write":
                    var text = (string)m.Args[0];
                    string request = text.StartsWith("@") ? text.Substring(1, text.IndexOf('*') - 1) : text;
                    string reply;
                    switch (request)
                    {
                        case "+++RD923CFG\r\n": reply = "PONG,RD923,V1"; break;
                        case "GET2": reply = Legacy ? "ERR,CMD" : "CFG,RD923,V2," + Settings; break;
                        case "GET": reply = "CFG,RD923,V1," + Settings; break;
                        case "QUALITY2":
                            QualitySent.Set();
                            reply = Stall ? null : "QUAL2,1,1,102,90,2,12,3,1,143,31,32,12,94,140";
                            break;
                        case "QUALITY": reply = "ERR,CMD"; break;
                        case "STATUS": reply = "STAT,1,1,3,1,0,0,0"; break;
                        case "REBOOT": Restarts++; reply = FailRestart ? "ERR,CMD" : "OK,REBOOT"; break;
                        case "EXIT": Exits++; reply = FailExit ? "ERR,CMD" : "OK,EXIT"; break;
                        default:
                            string prefix = Legacy ? "SET," : "SET2,";
                            if (!request.StartsWith(prefix)) throw new InvalidDataException(request);
                            Sets++;
                            if (Rejected) { reply = "ERR,RANGE"; break; }
                            Settings = request.Substring(prefix.Length);
                            reply = (Legacy ? "CFG,RD923,V1," : "CFG,RD923,V2,") + Settings;
                            break;
                    }
                    if (reply != null)
                        foreach (char c in (string)frame.Invoke(null, new object[] {reply})) input.Enqueue(c);
                    break;
                default: throw new Exception(m.MethodName);
            }
            return new ReturnMessage(result, null, 0, m.LogicalCallContext, m);
        }
    }

    static object Open(string port)
    {
        if (port != "COM9876") throw new InvalidOperationException(port);
        wire.Opened++;
        var session = app.GetType("MissionPlanner.FmtRadio923Session", true);
        return session.GetConstructor(Any, null, new[] {app.GetType("MissionPlanner.IRadio923Wire", true)}, null)
            .Invoke(new[] {wire.GetTransparentProxy()});
    }

    static Control MakePage()
    {
        var session = app.GetType("MissionPlanner.FmtRadio923Session", true);
        wire = new MockRadio(app.GetType("MissionPlanner.IRadio923Wire", true), session);
        var factory = typeof(Func<,>).MakeGenericType(typeof(string), session);
        var port = Expression.Parameter(typeof(string), "port");
        var create = Expression.Lambda(factory, Expression.Convert(Expression.Call(
            typeof(Radio923PageHarness).GetMethod("Open", Any), port), session), port).Compile();
        return (Control)Activator.CreateInstance(app.GetType("MissionPlanner.GCSViews.ConfigurationView.ConfigRadio923",true),
            Any, null, new object[] {create}, null);
    }

    static void Wait()
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if (page.GetType().GetField("operation", Any).GetValue(page) == null) return;
            Thread.Sleep(8);
        } while (clock.ElapsedMilliseconds < 8000);
        throw new TimeoutException(Status);
    }

    static void Click(string name, bool wait = true)
    {
        var btn = (Button)Find(name);
        Check(btn.Enabled && btn.Visible, "expected enabled " + name);
        btn.PerformClick();
        if (wait) Wait();
    }

    static void Render(string file, int width, int height)
    {
        page.Parent.Size = new Size(width, height);
        Application.DoEvents();
        var view = (UserControl)page;
        Check(!view.HorizontalScroll.Visible && (height < 645 || !view.VerticalScroll.Visible), "unexpected scrolling");
        Console.WriteLine("Page {0}: {1}, content {2}, scroll {3}/{4}", file, page.Size,
            page.Controls[0].Size, view.HorizontalScroll.Visible, view.VerticalScroll.Visible);
        using (var bmp = new Bitmap(page.Width, page.Height))
        {
            page.DrawToBitmap(bmp, page.ClientRectangle);
            bmp.Save(Path.Combine(output, file + ".png"));
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            output = args[1];
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            // Manual DoEvents without Application.Run otherwise loses the WinForms
            // context between button clicks. Keep async continuations on the UI thread.
            WindowsFormsSynchronizationContext.AutoInstall = false;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            Control.CheckForIllegalCrossThreadCalls = true;
            app = Assembly.LoadFrom(Path.Combine(args[0], "FMTPlanner.exe"));
            using (var panel = new Panel { Size = new Size(1000,700) })
            using (page = MakePage())
            {
                panel.Controls.Add(page);
                panel.CreateControl();
                page.GetType().GetMethod("Activate").Invoke(page,null);
                var ports = (ComboBox)Find("Port");
                ports.Items.Clear();
                Click("read");
                Check(wire.Opened == 0 && !Find("write").Enabled,"offline");
                ports.Items.Add("COM9876");
                ports.SelectedIndex = 0;
                Render("radio923-offline", 970, 645);
                Click("read", false);
                Check(!Find("read").Enabled && !ports.Enabled, "read ownership");
                Wait();
                Check(Find("Value3").Text == "100" && Find("Value8").Text.Contains("自動") && wire.Sets == 0,"read only");
                Check(!Find("write").Enabled, "no change");
                Find("Value4").Text = "1,2";
                Click("write");
                Check(wire.Sets == 0 && Status.Contains("網路 ID"), "reject malformed integer");
                Click("restore");
                Check(Find("Value4").Text == "25", "restore");
                Find("Value3").Text = "127";
                Click("quality");
                Check(Find("Snapshot").Text.Contains("97%") && Find("Changes").Text.Contains("1 項"), "quality preserves changes");
                Render("radio923-settings", 970, 645);
                Render("radio923-small", 785, 560);
                wire.Rejected = true;
                Find("Value0").Text = "924999";
                Click("write");
                Check(wire.Sets == 1 && wire.Closed == 0 && Find("Value0").Text == "924999" && Status.Contains("ERR,RANGE"), "correction");
                wire.Rejected = false;
                Find("Value0").Text = "923000";
                Click("write");
                Check(wire.Settings == "923000,57600,100000,127,25,0,1,1,1" && wire.Restarts == 1 &&
                    wire.Closed == 1 && ports.Enabled && !Find("write").Enabled && Status.Contains("回讀一致"), "verified restart");
                Click("read");
                Check(Find("Value3").Text == "127", "readback");
                var handoff = app.GetType("MissionPlanner.FmtSerialPortHandoff").GetMethod("Release", Any);
                handoff.Invoke(null, new object[] {"COM9875"});
                Check(wire.Closed == 1, "different port");
                handoff.Invoke(null, new object[] {"COM9876"});
                Check(wire.Exits == 1 && wire.Closed == 2 && ports.Enabled, "idle handoff");

                Click("read");
                wire.Stall = true;
                Click("quality", false);
                try { handoff.Invoke(null, new object[] {"COM9876"}); throw new Exception("handoff during command"); }
                catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { }
                Click("cancel");
                Check(wire.Exits == 2 && ports.Enabled && wire.Closed == 3 && Status.Contains("取消"), "cancel and release");
                wire.Legacy = true;
                wire.Settings = "925000,57600,100000,42,25,1,7,1";
                Click("read");
                Check(!Find("Value8").Enabled && Find("Value6").Text == "7" && Find("Value0").Enabled, "unknown values and V1");
                Click("quality");
                Check(Find("Snapshot").Text.Contains("快照"),"legacy status");
                Find("Value6").Text = "0 機載端";
                wire.FailRestart = true;
                Click("write");
                Check(wire.Settings == "925000,57600,100000,42,25,1,0,1" && Status.Contains("重啟未確認"),"restart failure");
                Click("read");
                Click("release");
                Check(ports.Enabled && !Find("Value1").Enabled, "exit button");
                Click("read");
                wire.FailExit = true;
                page.GetType().GetMethod("Deactivate").Invoke(page, null);
                Wait();
                Check(wire.Opened == wire.Closed && wire.Restarts == 2 && ports.Enabled, "deactivated");
                page.GetType().GetMethod("Activate").Invoke(page,null);
                Check(Status.Contains("未確認退出"), "exit failure remains visible after reactivation");
                wire.FailExit = false;
                ports.Items.Add("COM9876");
                ports.SelectedItem = "COM9876";
                Click("read");
                page.Dispose();
                Check(wire.Opened == wire.Closed && wire.Sets == 3, "dispose");
                wire.QualitySent.Dispose();
                Console.WriteLine("PASS Radio923 page: " + checks + " checks, " + wire.Closed + " sessions, no hardware.");
            }
            using (var panel = new Panel { Size = new Size(960, 660) })
            using (page = MakePage())
            using (wire.QualitySent)
            {
                panel.Controls.Add(page);
                panel.CreateControl();
                var ports = (ComboBox)Find("Port");
                ports.Items.Add("COM9876");
                ports.SelectedIndex = 0;
                Click("read");
                wire.Stall = true;
                Click("quality", false);
                Check(wire.QualitySent.WaitOne(1500), "quality not started");
                page.Dispose();
                // No UI messages pumped after Dispose. EXIT cannot rely on the UI continuation.
                Check(wire.Exits == 1 && wire.Closed == 1 && wire.Sets == 0, "shutdown cleanup");
                Wait();
                Check(wire.Exits == 1 && wire.Closed == 1, "no duplicate release");
                Console.WriteLine("PASS mid-command shutdown, " + checks + " total checks.");
            }
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
