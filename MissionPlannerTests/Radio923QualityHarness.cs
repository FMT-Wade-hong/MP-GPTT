using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace MissionPlanner
{
    // Compile with FMT/FmtRadio923Quality.cs, System.Drawing and System.Windows.Forms.
    internal static class Radio923QualityHarness
    {
        private static void Check(bool ok, string test)
        {
            if (!ok) throw new Exception(test);
        }

        private static void Reject(string payload)
        {
            try { FmtRadio923Quality.Lines(payload); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted invalid response " + payload);
        }

        [STAThread]
        private static void Main()
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            const string start = "QUAL2,1,1,102,90,2,12,3,1,";
            var lines = FmtRadio923Quality.Lines(start + "143,31,32,12,127,140");
            Check(lines.Length == 2 && lines[0].Contains("發送 102  接收 90  丟棄 2  重送 12  錯誤 3"), "Counters");
            Check(lines[1].Contains("-62.5 dBm") && lines[1].Contains("-64 dBm") &&
                  lines[1].Contains("97% (31/32)") && lines[1].Contains("PA 127"), "Current");
            Console.WriteLine(string.Join(Environment.NewLine, lines));

            var peers = FmtRadio923Quality.Lines("QUAL2,1,5,0,0,0,0,0,4," +
                "144,0,0,1249,100,120,144,0,32,65534,99,110,0,0,1,0,0,255,0,0,0,65535,0,0");
            Check(peers.Length == 5 && peers[1].Contains("在線") && peers[1].Contains("LQ —"), "Fresh");
            Check(peers[2].Contains("失聯") && peers[2].Contains("0% (0/32)") &&
                  peers[2].Contains("≥ 65 秒前") && !peers[2].Contains("dBm") && peers[2].Contains("PA —"), "Stale");
            Check(peers[3].Contains("在線") && !peers[3].Contains("dBm") && peers[3].Contains("PA —"), "Unknown measurements");
            Check(peers[4].Contains("尚未收訊") && !peers[4].Contains("65535"), "Never seen");
            Check(FmtRadio923Quality.Lines(start + "144,1,1,1250,30,140")[1].Contains("失聯"), "Boundary");
            Check(FmtRadio923Quality.Lines("QUAL2,0,0,0,0,0,0,0,1,144,1,2,8,31,150")[1]
                .Contains("LQ —  發送 PA —"), "RF unavailable");
            var legacy = FmtRadio923Quality.Lines("QUAL,1,1,0,0,0,0,0,1,144,3,4,25")[1];
            Check(legacy.Contains("-62 dBm") && legacy.Contains("對端 —") && legacy.Contains("PA —"), "Legacy");
            var snapshot = FmtRadio923Quality.Lines("STAT,0,0,4294967295,4294967295,4294967295,4294967295,4294967295");
            Check(snapshot.Length == 1 && snapshot[0].Contains("快照") && snapshot[0].Contains("RF 未就緒"), "Snapshot");

            Reject(null);
            Reject("STAT,1,16,0,0,0,0,0");
            Reject("STAT,1,0,4294967296,0,0,0,0");
            Reject("STAT,1,0,1,0,0,0,0,0");
            Reject("QUAL,1,2,0,0,0,0,0,1,1,1,1,1");
            Reject("QUAL,1,0,0,0,0,0,0,0");
            Reject("QUAL2,1,1,0,0,0,0,0,4294967295");
            Reject(start + "144,0,1,1");
            Reject(start + "144,0,1,1,1,-2");
            Reject(start + "144,2,1,1,1,1");
            Reject(start + "144,0,33,1,1,1");
            Reject(start + "144,0,1,65536,1,1");
            Reject(start + "144,0,1,1,128,1");
            Reject(start + "144,0,1,1,1,256");
            Reject(start + "256,0,1,1,1,1");

            var longest = FmtRadio923Quality.Lines(start + "1,32,32,1249,127,1")[1];
            using (var font = new Font("Microsoft JhengHei UI", 10))
            using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
            {
                foreach (var text in new[] { longest, snapshot[0] })
                {
                    var width = TextRenderer.MeasureText(graphics, text, font).Width * 96 / graphics.DpiX;
                    Console.WriteLine("{0} px at 96 dpi: {1}", width, text);
                    Check(width <= 610, "Line too wide");
                }
            }
            Console.WriteLine("PASS Radio923 quality");
        }
    }
}
