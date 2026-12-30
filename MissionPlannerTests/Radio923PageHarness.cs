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
        public bool Legacy, RejectPreflight, Rejected, FailRestart, Stall, FailExit;
        public readonly ManualResetEvent QualitySent = new ManualResetEvent(false);
        public string Settings = "923000,57600,100000,100,25,0,1,1,1";
        public readonly List<string> Requests = new List<string>();
        public readonly string[] Aircraft = Enumerable.Range(1, 4)
            .Select(node => $"923000,115200,100000,{40 + node},25,{node},0,1,0").ToArray();
        readonly uint[] revisions = { 8, 11, 27, 42 };
        public string RemoteReadError, RemoteWriteError;
        public ManualResetEvent HoldRemoteAcknowledgement;
        public int RemoteSets;
        readonly Queue<int> input = new Queue<int>();
        readonly MethodInfo frame;
        public MockRadio(Type contract, Type session) : base(contract)
        {
            frame = session.GetMethod("Frame", Any);
        }

        string Remote(string request)
        {
            string[] fields = request.Split(',');
            int node = int.Parse(fields[1]);
            int index = node - 1;
            uint uid = 4000000000u + (uint)node;
            if (fields[0] == "RSET")
            {
                RemoteSets++;
                if (fields.Length != 13 || fields[2] != uid.ToString() || fields[3] != revisions[index].ToString())
                    return "ERR,CONFLICT";
                if (RemoteWriteError != null) return RemoteWriteError;
                Aircraft[index] = string.Join(",", fields.Skip(4));
                revisions[index]++;
                if (HoldRemoteAcknowledgement != null)
                {
                    HoldRemoteAcknowledgement.Set();
                    return null;
                }
            }
            else
            {
                if (fields.Length != 2) return "ERR,CMD";
                if (RemoteReadError != null) return RemoteReadError;
            }
            return $"RCFG,{node},{uid},{revisions[index]},{Aircraft[index]}";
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
                    Requests.Add(request);
                    string reply;
                    switch (request)
                    {
                        case "+++RD923CFG\r\n": reply = "PONG,RD923,V1"; break;
                        case "GET2": reply = Legacy ? "ERR,CMD" : "CFG,RD923,V2," + Settings; break;
                        case "GET": reply = "CFG,RD923,V1," + Settings; break;
                        case "QUALITY2":
                            QualitySent.Set();
                            reply = Stall ? null : Settings.Split(',')[7] == "4"
                                ? "QUAL2,1,15,102,90,2,12,3,4,143,31,32,12,94,140,145,32,32,24,90,142," +
                                  "151,32,32,36,86,151,141,30,32,48,100,143"
                                : "QUAL2,1,1,102,90,2,12,3,1,143,31,32,12,94,140";
                            break;
                        case "QUALITY": reply = "ERR,CMD"; break;
                        case "STATUS": reply = "STAT,1,1,3,1,0,0,0"; break;
                        case "REBOOT": Restarts++; reply = FailRestart ? "ERR,CMD" : "OK,REBOOT"; break;
                        case "EXIT": Exits++; reply = FailExit ? "ERR,CMD" : "OK,EXIT"; break;
                        default:
                            if (request.StartsWith("CHECK2,"))
                            {
                                reply = RejectPreflight || request.Split(',').Length != 10 ? "ERR,RANGE" : "OK,CHECK2";
                                break;
                            }
                            if (request.StartsWith("RGET,") || request.StartsWith("RSET,"))
                            {
                                reply = Remote(request);
                                break;
                            }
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
        Console.WriteLine("Page {0}: {1}, content {2}, scroll {3}/{4}", file, page.Size,
            page.Controls[0].Size, view.HorizontalScroll.Visible, view.VerticalScroll.Visible);
        using (var bmp = new Bitmap(page.Width, page.Height))
        {
            page.DrawToBitmap(bmp, page.ClientRectangle);
            bmp.Save(Path.Combine(output, file + ".png"));
        }
        Check(!view.HorizontalScroll.Visible && (height < 645 || !view.VerticalScroll.Visible), "unexpected scrolling: " + file);
    }

    static void WirelessPage(Action<ComboBox> verify)
    {
        using (var panel = new Panel { Size = new Size(970, 645) })
        using (page = MakePage())
        using (wire.QualitySent)
        {
            wire.Settings = "923000,57600,100000,100,25,0,1,4,1";
            panel.Controls.Add(page);
            panel.CreateControl();
            var ports = (ComboBox)Find("Port");
            ports.Items.Clear();
            ports.Items.Add("COM9876");
            ports.SelectedIndex = 0;
            verify((ComboBox)Find("Node"));
            if (Find("release").Enabled) Click("release");
            Check(wire.Opened == wire.Closed && ports.Enabled, "wireless COM release");
        }
    }

    static void VerifyWireless()
    {
        WirelessPage(nodes =>
        {
            Check(nodes.Items.Count == 4 && nodes.SelectedIndex == 0, "node selector");
            for (int node = 1; node <= 4; node++)
            {
                nodes.SelectedIndex = node - 1;
                if (node > 1)
                    Check(!Find("RemoteValue3").Enabled && !Find("writeBoth").Enabled &&
                        Find("Value3").Text == "99", "node switch retained stale air data or lost ground edits");
                Click("readBoth");
                Check(wire.Requests.Last() == "RGET," + node && Find("Value3").Text == (node == 1 ? "100" : "99") &&
                    Find("RemoteValue5").Text == node.ToString() &&
                    Find("RemoteCurrent3").Text == (40 + node).ToString() &&
                    Find("RemoteValue3").Text == (40 + node).ToString(), "wrong readback for node " + node);
                if (node > 1)
                {
                    Check(Find("writeBoth").Enabled, "local edits lost after remote read");
                    Click("restore");
                }
                Check(!Find("writeBoth").Enabled, "clean wireless form");
                if (node < 4)
                {
                    Find("Value3").Text = "99";
                    Find("RemoteValue3").Text = "83";
                }
            }
            Check(wire.Sets == 0 && wire.RemoteSets == 0 && wire.Restarts == 0, "read must not write");
            var others = wire.Aircraft.Take(3).ToArray();
            var privateFields = new[] { 1, 3, 5, 6, 7, 8 };
            var before = privateFields.Select(i => Find("RemoteValue" + i).Text).ToArray();
            Find("Value0").Text = "924123";
            Find("Value2").Text = "120000";
            Find("Value4").Text = "225";
            Click("sync");
            Check(Find("RemoteValue0").Text == "924123" && Find("RemoteValue2").Text == "120000" &&
                Find("RemoteValue4").Text == "225", "sync must copy proposed frequency, air rate and network");
            Check(before.SequenceEqual(privateFields.Select(i => Find("RemoteValue" + i).Text)) &&
                wire.Sets == 0 && wire.RemoteSets == 0, "sync changed private settings or wrote to hardware");
            Click("restore");
            Check(Find("Value4").Text == "25" && Find("RemoteValue4").Text == "25", "restore both");
            Find("Value3").Text = "111";
            Find("RemoteValue3").Text = "61";
            Render("radio923-wireless", 970, 645);
            Click("quality");
            Check(Find("Snapshot").Text.Contains("對端 4") && Find("Value3").Text == "111" &&
                Find("RemoteValue3").Text == "61", "four-node quality or pending dual settings lost");
            Render("radio923-wireless-quality", 970, 710);
            Render("radio923-wireless-small", 785, 560);
            for (int i = 0; i < 9; i++)
            {
                var local = Find("Value" + i);
                var remote = Find("RemoteValue" + i);
                Check(local.Visible && remote.Visible && local.Width >= 60 && remote.Width >= 60 &&
                    !local.RectangleToScreen(local.ClientRectangle).IntersectsWith(
                        remote.RectangleToScreen(remote.ClientRectangle)), "dual editor layout " + i);
            }
            wire.Requests.Clear();
            Click("writeBoth");
            Check(wire.Requests.Select(s => s.Split(',')[0]).SequenceEqual(new[]
                { "GET2", "CHECK2", "RGET", "RSET", "RGET", "GET2", "SET2", "GET2", "REBOOT" }),
                "preflight, remote verification or local write order: " + string.Join(" / ", wire.Requests));
            Check(wire.Requests[1] == "CHECK2,923000,57600,100000,111,25,0,1,4,1",
                "preflight must validate the proposed local fields");
            Check(wire.Aircraft[3] == "923000,115200,100000,61,25,4,0,1,0" &&
                wire.Settings == "923000,57600,100000,111,25,0,1,4,1" && others.SequenceEqual(wire.Aircraft.Take(3)) &&
                wire.RemoteSets == 1 && wire.Sets == 1 && wire.Restarts == 1 && Status.Contains("回讀一致"),
                "save both changed the wrong device or failed to confirm");
        });

        WirelessPage(nodes =>
        {
            nodes.SelectedIndex = 1;
            Click("readBoth");
            Find("RemoteValue3").Text = "64";
            Click("writeBoth");
            Check(!wire.Requests.Any(r => r.StartsWith("CHECK2,")), "local preflight on air-only write");
            Check(wire.Aircraft[1] == "923000,115200,100000,64,25,2,0,1,0" &&
                wire.RemoteSets == 1 && wire.Sets == 0 && wire.Restarts == 0, "air-only write restarted ground");
        });

        foreach (string error in new[] { "ERR,CMD", "ERR,OFFLINE" })
            WirelessPage(nodes =>
            {
                wire.RemoteReadError = error;
                Click("readBoth");
                Check(Status.Contains(error) && !Find("RemoteValue3").Enabled && !Find("writeBoth").Enabled &&
                    wire.Sets == 0 && wire.RemoteSets == 0, "remote failure " + error);
                if (error == "ERR,CMD")
                    Check(Status.Contains("地端") && Status.Contains("RGET") && !wire.Requests.Contains("QUALITY2"),
                        "unsupported ground command should not be presented as a failed radio link");
                else
                    Check(Status.Contains("數傳在線") && Find("Snapshot").Text.Contains("31/32"),
                        "online data link with no management reply");
                Click("read");
                Check(Find("Value3").Enabled && Find("Value3").Text == "100", "local fallback after " + error);
            });

        WirelessPage(nodes =>
        {
            wire.RemoteReadError = "ERR,OFFLINE";
            wire.Stall = true;
            Click("readBoth");
            Check(Status.Contains("ERR,OFFLINE") && Status.Contains("重新連線") && wire.Closed == 1 &&
                wire.Sets == 0 && wire.RemoteSets == 0 && !Find("writeBoth").Enabled && !Find("write").Enabled,
                "quality timeout after failed RGET must release the port and invalidate the session");
        });

        WirelessPage(nodes =>
        {
            wire.Legacy = true;
            wire.Settings = "923000,57600,100000,12,25,0,1,1";
            wire.RemoteReadError = "ERR,CMD";
            Click("readBoth");
            Check(Status.Contains("協定 V1") && Status.Contains("地端") && Status.Contains("ERR,CMD") &&
                Find("Value3").Text == "12" && Find("Value3").Enabled && wire.Sets == 0,
                "legacy ground GET2 and RGET rejection");
        });

        WirelessPage(nodes =>
        {
            nodes.SelectedIndex = 3;
            wire.Settings = "923000,57600,100000,100,25,0,1,1,1";
            wire.RemoteReadError = "ERR,OFFLINE";
            Click("readBoth");
            Check(Status.Contains("ERR,OFFLINE") && !Status.Contains("數傳在線") && wire.Sets == 0,
                "node 1 link must not be attributed to missing node 4");
        });

        WirelessPage(nodes =>
        {
            Click("readBoth");
            Find("Value3").Text = "78";
            Find("RemoteValue3").Text = "97";
            wire.Settings = wire.Settings.Replace(",100,", ",30,");
            Click("writeBoth");
            Check(wire.RemoteSets == 0 && wire.Sets == 0, "stale ground data must stop both writes");
        });

        WirelessPage(nodes =>
        {
            Click("readBoth");
            Find("Value3").Text = "128";
            Find("RemoteValue3").Text = "97";
            wire.Requests.Clear();
            wire.RejectPreflight = true;
            Click("writeBoth");
            Check(wire.Requests.Take(2).SequenceEqual(new[] { "GET2", "CHECK2,923000,57600,100000,128,25,0,1,4,1" }) &&
                !wire.Requests.Any(r => r.StartsWith("RGET,") || r.StartsWith("RSET,") || r.StartsWith("SET2,")) &&
                wire.Restarts == 0 && Status.Contains("ERR,RANGE"), "rejected preflight must stop before any air request or save");
        });

        WirelessPage(nodes =>
        {
            Click("readBoth");
            Find("Value3").Text = "78";
            Find("RemoteValue3").Text = "97";
            using (wire.HoldRemoteAcknowledgement = new ManualResetEvent(false))
            {
                Click("writeBoth", false);
                Check(wire.HoldRemoteAcknowledgement.WaitOne(1800) && !nodes.Enabled &&
                    !Find("writeBoth").Enabled, "no exclusive target during remote commit");
                Click("cancel");
                Check(wire.RemoteSets == 1 && wire.Sets == 0 && wire.Restarts == 0 && wire.Exits == 1 &&
                    Status.Contains("未確認") && Status.Contains("取消"), "cancelled RSET reported success or retried");
            }
        });

        WirelessPage(nodes =>
        {
            nodes.SelectedIndex = 2;
            Click("readBoth");
            Find("Value3").Text = "78";
            Find("RemoteValue3").Text = "97";
            wire.RemoteWriteError = "ERR,RANGE";
            Click("writeBoth");
            Check(wire.RemoteSets == 1 && wire.Sets == 0 && wire.Restarts == 0 && Status.Contains("ERR,RANGE") &&
                Find("RemoteValue3").Text == "97" && Find("Value3").Text == "78",
                "ground write after remote rejection or lost edits");
            wire.RemoteWriteError = null;
            wire.Rejected = true;
            Click("writeBoth");
            Check(wire.RemoteSets == 2 && wire.Sets == 1 && wire.Restarts == 0 &&
                wire.Aircraft[2] == "923000,115200,100000,97,25,3,0,1,0" && Status.Contains("機載端") &&
                Status.Contains("ERR,RANGE"), "partial result must report confirmed air write and ground failure");
        });
        Console.WriteLine("PASS dual-end wireless UI, nodes 1-4, selected writes, sync, partial failure and legacy fallback.");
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
            VerifyWireless();
            Console.WriteLine("PASS Radio923 total: " + checks + " checks, no hardware.");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
