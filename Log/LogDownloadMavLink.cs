using log4net;
using MissionPlanner.Utilities;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MissionPlanner.Log
{
    public partial class LogDownloadMavLink : Form
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private readonly System.Windows.Forms.Timer connectionWatch;
        private readonly Stopwatch elapsed = new Stopwatch();
        private readonly List<MAVLink.mavlink_log_entry_t> logEntries = new List<MAVLink.mavlink_log_entry_t>();
        private MAVLinkInterface logPort;
        private Comms.ICommsSerial logStream;
        private MAVState logVehicle;
        private byte logSystem;
        private byte logComponent;
        private CancellationTokenSource request;
        private bool downloading;
        private bool closed;

        private bool CurrentTarget
        {
            get
            {
                try
                {
                    return logVehicle != null && ReferenceEquals(logPort, MainV2.comPort) &&
                           ReferenceEquals(logStream, logPort.BaseStream) && logStream?.IsOpen == true &&
                           logPort.sysidcurrent == logSystem && logPort.compidcurrent == logComponent &&
                           ReferenceEquals(logVehicle, logPort.MAV);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is IOException)
                {
                    // A disconnect can dispose the stream while the UI timer is checking it.
                    return false;
                }
            }
        }

        public LogDownloadMavLink()
        {
            InitializeComponent();

            labelBytes.Text = "";
            connectionWatch = new System.Windows.Forms.Timer(components) { Interval = 250 };
            connectionWatch.Tick += (s, e) =>
            {
                if (!CurrentTarget) request?.Cancel();
            };
            Disposed += (s, e) => CancelPendingRequest();

            ThemeManager.ApplyThemeTo(this);

            MissionPlanner.Utilities.Tracking.AddPage(this.GetType().ToString(), this.Text);
        }

        private void Log_Load(object sender, EventArgs e)
        {
            LoadLogList();

            if (logVehicle?.cs.armed == true)
                CustomMessageBox.Show("Please disarm the drone before downloading logs!", Strings.ERROR);
        }

        private async void LoadLogList()
        {
            if (request != null || closed) return;
            CHK_logs.Items.Clear();
            logEntries.Clear();
            logPort = MainV2.comPort;
            logStream = logPort?.BaseStream;
            logVehicle = logPort?.MAV;
            logSystem = logVehicle?.sysid ?? 0;
            logComponent = logVehicle?.compid ?? 0;
            if (!CurrentTarget)
            {
                AppendSerialLog(LogStrings.NotConnected);
                BUT_clearlogs.Enabled = false;
                return;
            }

            AppendSerialLog(LogStrings.FetchingLogfileList);
            await RunRequest(false, async token =>
            {
                var entries = await Task.Run(() =>
                {
                    CheckTarget(token);
                    return logPort.GetLogList(token);
                }, token);
                CheckTarget(token);
                foreach (var entry in entries)
                {
                    var caption = entry.id + " " + GetItemCaption(entry) + "  (" + FormatSize(entry.size) + ")";
                    CHK_logs.Items.Add(caption);
                    logEntries.Add(entry);
                }
                AppendSerialLog(entries.Count == 0 ? LogStrings.NoLogsFound :
                    string.Format(LogStrings.SomeLogsFound, entries.Count));
            });
        }

        private void CheckTarget(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!CurrentTarget)
                throw new OperationCanceledException("連線或飛控已變更。");
        }

        private async Task RunRequest(bool download, Func<CancellationToken, Task> work)
        {
            // The destination dialog runs a nested message loop and can outlive its owner.
            if (request != null || closed || Disposing || IsDisposed) return;
            using (var pending = new CancellationTokenSource())
            {
                request = pending;
                downloading = download;
                try
                {
                    BUT_DLall.Enabled = BUT_DLthese.Enabled = BUT_clearlogs.Enabled = false;
                    connectionWatch.Start();
                    await work(pending.Token);
                }
                catch (OperationCanceledException)
                {
                    if (!closed) AppendSerialLog("連線或飛控已變更，請重新讀取 LOG 清單。");
                }
                catch (Exception ex)
                {
                    log.Error("LOG transfer failed", ex);
                    AppendSerialLog(LogStrings.UnhandledException + ex.Message);
                }
                finally
                {
                    request = null;
                    downloading = false;
                    if (!closed && !IsDisposed)
                    {
                        connectionWatch.Stop();
                        progressBar1.Visible = false;
                        labelBytes.Text = "";
                        BUT_DLall.Enabled = BUT_DLthese.Enabled = true;
                        BUT_clearlogs.Enabled = CurrentTarget;
                        if (pending.IsCancellationRequested || !CurrentTarget)
                        {
                            CHK_logs.Items.Clear();
                            logEntries.Clear();
                        }
                    }
                }
            }
        }

        private static string GetItemCaption(MAVLink.mavlink_log_entry_t item)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(item.time_utc).ToLocalTime().ToString();
        }

        private void RunOnUIThread(Action action)
        {
            if (closed || Disposing || IsDisposed || !IsHandleCreated) return;
            if (!InvokeRequired)
            {
                action();
                return;
            }

            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!closed && !Disposing && !IsDisposed) action();
                }));
            }
            catch (InvalidOperationException) when (closed || Disposing || IsDisposed || !IsHandleCreated)
            {
                // The native window was destroyed between the check and BeginInvoke.
            }
        }

        private void BUT_DLall_Click(object sender, EventArgs e) => StartDownload(false);

        private void BUT_DLthese_Click(object sender, EventArgs e) => StartDownload(true);

        private async void StartDownload(bool selectedOnly)
        {
            if (request != null || closed) return;
            if (!CurrentTarget || logEntries.Count == 0)
            {
                LoadLogList();
                return;
            }
            var entries = selectedOnly
                ? CHK_logs.CheckedIndices.Cast<int>().Select(index => logEntries[index]).ToArray()
                : logEntries.ToArray();
            if (entries.Length == 0)
            {
                AppendSerialLog(LogStrings.NothingSelected);
                return;
            }
            if (!TryChooseDownloadDirectory(out string destination)) return;

            elapsed.Restart();
            await RunRequest(true, token => Task.Run(() => DownloadBatch(entries, destination, token), token));
        }

        private bool TryChooseDownloadDirectory(out string destination)
        {
            destination = null;
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "選擇 LOG 存檔資料夾（所有選中的記錄將存入此資料夾）";
                dialog.ShowNewFolderButton = true;
                var previous = Settings.Instance["fmt_log_download_directory"];
                dialog.SelectedPath = Directory.Exists(previous) ? previous : Settings.Instance.LogDir;
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                try
                {
                    destination = Path.GetFullPath(dialog.SelectedPath);
                    Directory.CreateDirectory(destination);
                    // Fail before requesting a log if the destination cannot be written.
                    using (var probe = new FileStream(Path.Combine(destination, ".fmt-write-" + Guid.NewGuid().ToString("N")),
                        FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                    Settings.Instance["fmt_log_download_directory"] = destination;
                    AppendSerialLog(string.Format(LogStrings.DownloadStarting, destination));
                    return true;
                }
                catch (Exception ex)
                {
                    AppendSerialLog("無法使用存檔資料夾：" + ex.Message);
                    destination = null;
                    return false;
                }
            }
        }

        internal static string AvailableDownloadPath(string directory, string filename)
        {
            var path = Path.Combine(directory, Path.GetFileName(filename));
            var stem = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path);
            for (var suffix = 1; File.Exists(path); suffix++)
                path = Path.Combine(directory, stem + " (" + suffix + ")" + extension);
            return path;
        }

        private async Task DownloadBatch(MAVLink.mavlink_log_entry_t[] entries, string destination, CancellationToken token)
        {
            long total = entries.Sum(entry => (long)entry.size);
            long completed = 0;
            foreach (var entry in entries)
            {
                CheckTarget(token);
                string fileName = GetItemCaption(entry);
                AppendSerialLog(string.Format(LogStrings.FetchingLog, fileName));

                long offset = completed;
                void OnProgress(int bytes, string message) =>
                    UpdateProgress(total, offset + Math.Max(0, bytes), token);

                string temporary;
                logPort.Progress += OnProgress;
                try
                {
                    temporary = await logPort.GetLog(logSystem, logComponent, entry.id, token)
                        .ConfigureAwait(false);
                }
                finally
                {
                    logPort.Progress -= OnProgress;
                }

                // Once a complete file is returned, keep it even if the user closes the window.
                SaveDownloadedLog(temporary, destination, entry.id, fileName, entry.size, token);
                completed += entry.size;
                UpdateProgress(total, completed, token);
            }
            AppendSerialLog("Download complete. " + destination);
        }

        private void SaveDownloadedLog(string temporary, string destination, ushort no, string fileName,
            uint expectedSize, CancellationToken token)
        {
            // A flight controller can reply with an empty block on a read error as well as at EOF.
            long received = new FileInfo(temporary).Length;
            if (expectedSize > 0 && received < expectedSize)
                throw new IOException("LOG " + no + " 下載不完整，收到 " + received + " 位元組，預期 " +
                    expectedSize + " 位元組。暫存檔位置：" + temporary);

            string logfile;
            try
            {
                Directory.CreateDirectory(destination);
                logfile = AvailableDownloadPath(destination, no + " " + MakeValidFileName(fileName) + ".bin");
                File.Move(temporary, logfile);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is ArgumentException || ex is NotSupportedException)
            {
                throw new IOException("無法將 LOG 移至 " + destination + "。下載暫存檔位置：" +
                    temporary + "。" + ex.Message, ex);
            }
            if (token.IsCancellationRequested) return;

            try
            {
                DateTime logtime;
                using (var stream = File.OpenRead(logfile))
                using (var data = new DFLogBuffer(stream))
                    logtime = data.dflog.gpsstarttime;

                if (logtime.Year >= 1990 && !token.IsCancellationRequested)
                {
                    var renamed = AvailableDownloadPath(destination, logtime.ToString("yyyy-MM-dd HH-mm-ss") + ".bin");
                    File.Move(logfile, renamed);
                }
            }
            catch (Exception ex)
            {
                // GPS metadata is optional. Keep the completed file and continue with the batch.
                log.Warn("Could not apply GPS log filename", ex);
                AppendSerialLog("無法依 GPS 時間重新命名，已保留 " + logfile + "。");
            }
        }

        private void CancelPendingRequest()
        {
            closed = true;
            request?.Cancel();
        }

        protected override void OnClosed(EventArgs e)
        {
            CancelPendingRequest();
            base.OnClosed(e);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (downloading && CustomMessageBox.Show(LogStrings.CancelDownload, "Cancel Download", MessageBoxButtons.YesNo) ==
                (int)DialogResult.No)
            {
                e.Cancel = true;
                return;
            }
            base.OnClosing(e);
        }

        private string MakeValidFileName(string fileName)
        {
            return fileName.Replace('/', '-').Replace('\\', '-').Replace(':', '-').Replace('?', ' ').Replace('"', '\'').Replace('<', '[').Replace('>', ']').Replace('|', ' ');
        }

        private static string FormatSize(long bytes)
        {
            return bytes > int.MaxValue
                ? (bytes / (1024.0 * 1024 * 1024)).ToString("N2") + " GB"
                : MissionPlanner.Controls.ConnectionStats.ToHumanReadableByteCount((int)bytes);
        }

        private void UpdateProgress(long total, long received, CancellationToken token)
        {
            RunOnUIThread(() =>
            {
                if (request == null || request.Token != token || token.IsCancellationRequested) return;
                long current = Math.Min(total, received);
                progressBar1.Visible = current < total;
                if (current == 0 || current >= total)
                {
                    progressBar1.Value = 0;
                    labelBytes.Text = "";
                    return;
                }

                double fraction = Math.Min(0.999, current / (double)total);
                progressBar1.Maximum = 10000;
                progressBar1.Value = (int)(fraction * progressBar1.Maximum);
                double rate = Math.Max(1, current / Math.Max(0.001, elapsed.Elapsed.TotalSeconds));
                var remaining = TimeSpan.FromSeconds(Math.Min((total - current) / rate, TimeSpan.MaxValue.TotalSeconds - 1));
                labelBytes.Text = FormatSize(current) + " " + fraction.ToString("P1") + " " +
                    FormatSize((long)rate) + "/s " + (int)remaining.TotalHours + remaining.ToString(@"\:mm\:ss") + " left";
            });
        }

        private void BUT_clearlogs_Click(object sender, EventArgs e)
        {
            if (CustomMessageBox.Show(LogStrings.Confirmation, "sure", MessageBoxButtons.YesNo) ==
                (int)System.Windows.Forms.DialogResult.Yes)
            {
                try
                {
                    if (request != null || !CurrentTarget)
                    {
                        AppendSerialLog("連線或飛控已變更，請重新讀取 LOG 清單。");
                        return;
                    }
                    logPort.EraseLog();
                    AppendSerialLog(LogStrings.EraseComplete);
                    CHK_logs.Items.Clear();
                    logEntries.Clear();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(ex.Message, Strings.ERROR);
                }
            }
        }

        private void BUT_redokml_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog openFileDialog1 = new OpenFileDialog())
            {
                openFileDialog1.Filter = "*.log|*.log";
                openFileDialog1.FilterIndex = 2;
                openFileDialog1.RestoreDirectory = true;
                openFileDialog1.Multiselect = true;
                try
                {
                    openFileDialog1.InitialDirectory = Settings.Instance.LogDir + Path.DirectorySeparatorChar;
                }
                catch
                {
                } // incase dir doesnt exist

                if (openFileDialog1.ShowDialog() == DialogResult.OK)
                {
                    foreach (string logfile in openFileDialog1.FileNames)
                    {
                        AppendSerialLog(Environment.NewLine + Environment.NewLine +
                            string.Format(LogStrings.ProcessingLog, logfile));
                        this.Refresh();
                        LogOutput lo = new LogOutput();
                        try
                        {
                            using (TextReader tr = new StreamReader(logfile))
                            {
                                while (tr.Peek() != -1)
                                {
                                    lo.processLine(tr.ReadLine());
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            AppendSerialLog(LogStrings.ErrorProcessingLogfile + Environment.NewLine + ex.ToString());
                        }

                        lo.writeKML(logfile + ".kml");

                        AppendSerialLog(LogStrings.Done);
                    }
                }
            }
        }

        private void AppendSerialLog(string msg)
        {
            RunOnUIThread(new Action(() =>
            {
                TXT_seriallog.AppendText(msg + Environment.NewLine);
            }));
        }


        private void BUT_firstperson_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog openFileDialog1 = new OpenFileDialog())
            {
                openFileDialog1.Filter = "*.log|*.log";
                openFileDialog1.FilterIndex = 2;
                openFileDialog1.RestoreDirectory = true;
                openFileDialog1.Multiselect = true;
                try
                {
                    Directory.CreateDirectory(Settings.Instance.LogDir);
                    openFileDialog1.InitialDirectory = Settings.Instance.LogDir + Path.DirectorySeparatorChar;
                }
                catch
                {
                } // incase dir cannot be created

                if (openFileDialog1.ShowDialog() == DialogResult.OK)
                {
                    foreach (string logfile in openFileDialog1.FileNames)
                    {
                        AppendSerialLog(Environment.NewLine + Environment.NewLine +
                            string.Format(LogStrings.ProcessingLog, logfile));
                        this.Refresh();

                        LogOutput lo = new LogOutput();

                        try
                        {
                            TextReader tr = new StreamReader(logfile);

                            while (tr.Peek() != -1)
                            {
                                lo.processLine(tr.ReadLine());
                            }

                            tr.Close();
                        }
                        catch (Exception ex)
                        {
                            AppendSerialLog(LogStrings.ErrorProcessingLogfile + Environment.NewLine + ex.Message);
                            continue;
                        }

                        lo.writeKMLFirstPerson(logfile + "-fp.kml");

                        AppendSerialLog(LogStrings.Done);
                    }
                }
            }
        }

        private void BUT_bintolog_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Filter = "Binary Log|*.bin;*.BIN";

                ofd.ShowDialog();

                if (File.Exists(ofd.FileName))
                {
                    using (SaveFileDialog sfd = new SaveFileDialog())
                    {
                        sfd.Filter = "log|*.log;*.LOG";

                        DialogResult res = sfd.ShowDialog();

                        if (res == System.Windows.Forms.DialogResult.OK)
                        {
                            BinaryLog.ConvertBin(ofd.FileName, sfd.FileName);
                        }
                    }
                }
            }
        }

    }
}
