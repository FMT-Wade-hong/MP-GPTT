using MissionPlanner.Comms;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MissionPlanner
{
    public partial class MAVLinkInterface
    {
        private int activeLogDownloads;
        public bool IsLogDownloadActive => Volatile.Read(ref activeLogDownloads) != 0;

        // LOG_REQUEST_END applies to the whole transfer, including listing logs. Only its
        // owner can end it, and only on the connection that started it.
        private sealed class LogTransfer : IDisposable
        {
            private readonly MAVLinkInterface link;
            private readonly ICommsSerial stream;
            private readonly byte system, component;
            private readonly MAVState selectedVehicle;
            private readonly CancellationToken token;
            private volatile bool closed;
            private bool requested;

            internal LogTransfer(MAVLinkInterface link, byte system, byte component, CancellationToken token)
            {
                this.link = link;
                this.system = system;
                this.component = component;
                this.token = token;
                selectedVehicle = link.MAV;
                stream = link.BaseStream;
                Check();
                if (link.giveComport || Interlocked.CompareExchange(ref link.activeLogDownloads, 1, 0) != 0)
                    throw new InvalidOperationException("連線正在進行其他傳輸，請稍後再試。");
                link.CommsClose += OnClose;
            }

            private void OnClose(object sender, EventArgs e) => closed = true;
            private bool Connected => !closed && ReferenceEquals(stream, link.BaseStream) && stream?.IsOpen == true;
            private bool SameSelection => ReferenceEquals(selectedVehicle, link.MAV);
            internal bool Interrupted => token.IsCancellationRequested || !Connected || !SameSelection;

            internal void Check()
            {
                token.ThrowIfCancellationRequested();
                if (!Connected) throw new IOException("LOG 連線已關閉或變更。");
                if (!SameSelection) throw new OperationCanceledException("已切換飛控。");
            }

            internal void Request(MAVLINK_MSG_ID type, object request)
            {
                Check();
                requested = true;
                link.GeneratePacketCore((int)type, request, system, component, false, false, stream);
            }

            public void Dispose()
            {
                try
                {
                    if (requested && Connected)
                        link.GeneratePacketCore((int)MAVLINK_MSG_ID.LOG_REQUEST_END,
                            new mavlink_log_request_end_t(system, component), system, component, false, false, stream);
                }
                catch (Exception ex)
                {
                    // A disconnect during cleanup must not hide the original transport error.
                    log.Warn("Could not end the log transfer", ex);
                }
                finally
                {
                    link.CommsClose -= OnClose;
                    Interlocked.Exchange(ref link.activeLogDownloads, 0);
                }
            }
        }

        // Keep the serial reader free of disk I/O. Buffer only the requested span, even
        // on a long download with other telemetry or repeated / out-of-order responses.
        private sealed class LogWindow
        {
            private const int Block = 90;
            private const int BlocksPerRequest = 128;
            private readonly bool[] received = new bool[BlocksPerRequest];
            internal readonly byte[] Bytes = new byte[BlocksPerRequest * Block];
            internal uint Offset { get; private set; }
            internal int Count { get; private set; }
            private int length, highWater;
            internal bool Last { get; private set; }
            internal bool Complete => Count == length;
            internal bool HasGap => highWater == length && !Complete;

            internal void Start(long offset)
            {
                Offset = checked((uint)offset);
                Array.Clear(received, 0, received.Length);
                Count = highWater = 0;
                length = Bytes.Length;
                Last = false;
            }

            internal void Accept(mavlink_log_data_t data)
            {
                if (data.ofs < Offset || data.count > Block) return;
                uint pos = data.ofs - Offset;
                if (pos % Block != 0 || pos >= length || received[pos / Block]) return;
                int end = (int)pos + data.count;
                if (data.count < Block)
                {
                    // A short (including empty) final block can arrive before a gap.
                    if (end < highWater || (Last && end != length)) return;
                    length = end;
                    Last = true;
                }
                if (data.count != 0)
                    Buffer.BlockCopy(data.data, 0, Bytes, (int)pos, data.count);
                received[pos / Block] = true;
                highWater = Math.Max(highWater, end);
                Count += data.count;
            }

            internal mavlink_log_request_data_t Missing(byte system, byte component, ushort id)
            {
                int first = Array.IndexOf(received, false);
                int next = Array.IndexOf(received, true, first);
                if (next < 0) next = received.Length;
                return new mavlink_log_request_data_t(checked(Offset + (uint)(first * Block)),
                    (uint)((next - first) * Block), id, system, component);
            }
        }

        public Task<string> GetLog(byte sysid, byte compid, ushort no) =>
            GetLog(sysid, compid, no, CancellationToken.None);

        public async Task<string> GetLog(byte sysid, byte compid, ushort no, CancellationToken cancellationToken)
        {
            using (var transfer = new LogTransfer(this, sysid, compid, cancellationToken))
            {
                var window = new LogWindow();
                void Receive(object sender, MAVLinkMessage message)
                {
                    if (message.msgid != (uint)MAVLINK_MSG_ID.LOG_DATA ||
                        message.sysid != sysid || message.compid != compid) return;
                    var data = message.ToStructure<mavlink_log_data_t>();
                    if (data.id == no)
                        lock (window) window.Accept(data);
                }

                string path = Path.GetTempFileName();
                try
                {
                    using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
                    {
                        var report = Stopwatch.StartNew();
                        Progress?.Invoke(0, "");
                        OnPacketReceived += Receive;
                        do
                        {
                            int lastCount = 0, retries = 0;
                            var idle = Stopwatch.StartNew();
                            mavlink_log_request_data_t request;
                            lock (window)
                            {
                                window.Start(file.Position);
                                request = window.Missing(sysid, compid, no);
                            }
                            transfer.Request(MAVLINK_MSG_ID.LOG_REQUEST_DATA, request);
                            while (true)
                            {
                                await Task.Delay(15, cancellationToken).ConfigureAwait(false);
                                transfer.Check();
                                int count;
                                bool retry;
                                lock (window)
                                {
                                    if (window.Complete) break;
                                    count = window.Count;
                                    if (count != lastCount)
                                    {
                                        lastCount = count;
                                        retries = 0;
                                        idle.Restart();
                                    }
                                    // Once the tail arrived, allow for reordering before repairing a gap.
                                    int wait = retries > 0 ? 3000 : window.HasGap ? 150 : 1200;
                                    retry = idle.ElapsedMilliseconds >= wait;
                                    if (retry) request = window.Missing(sysid, compid, no);
                                }
                                if (report.ElapsedMilliseconds >= 250)
                                {
                                    Progress?.Invoke((int)Math.Min(int.MaxValue, file.Position + count), "");
                                    report.Restart();
                                }
                                if (!retry) continue;
                                if (++retries > 3) throw new TimeoutException("讀取 LOG " + no + " 逾時。");
                                transfer.Request(MAVLINK_MSG_ID.LOG_REQUEST_DATA, request);
                                idle.Restart();
                            }

                            // All accepted blocks are immutable until Start resets the window.
                            file.Write(window.Bytes, 0, window.Count);
                            if (window.Last || report.ElapsedMilliseconds >= 250)
                            {
                                Progress?.Invoke((int)Math.Min(int.MaxValue, file.Position), "");
                                report.Restart();
                            }
                        } while (!window.Last);
                    }
                    return path;
                }
                catch
                {
                    try { File.Delete(path); }
                    catch (Exception ex) { log.Warn("Could not remove partial log " + path, ex); }
                    throw;
                }
                finally { OnPacketReceived -= Receive; }
            }
        }

        [Obsolete]
        public List<mavlink_log_entry_t> GetLogList() => GetLogList(CancellationToken.None);

        public List<mavlink_log_entry_t> GetLogList(CancellationToken cancellationToken) =>
            ReadLogEntries(0, ushort.MaxValue, cancellationToken).GetAwaiter().GetResult()
                .Values.OrderBy(entry => entry.id).ToList();

        [Obsolete]
        public Task<Dictionary<ushort, mavlink_log_entry_t>> GetLogEntry(ushort startno = 0,
            ushort endno = ushort.MaxValue) => ReadLogEntries(startno, endno, CancellationToken.None);

        private async Task<Dictionary<ushort, mavlink_log_entry_t>> ReadLogEntries(ushort first, ushort last,
            CancellationToken token)
        {
            var entries = new Dictionary<ushort, mavlink_log_entry_t>();
            if (first > last) return entries;
            var target = MAV;
            var request = new mavlink_log_request_list_t
            {
                target_system = target.sysid, target_component = target.compid, start = first, end = last
            };
            using (var transfer = new LogTransfer(this, target.sysid, target.compid, token))
            {
                giveComport = true;
                try
                {
                    int retries = 0;
                    var idle = Stopwatch.StartNew();
                    transfer.Request(MAVLINK_MSG_ID.LOG_REQUEST_LIST, request);
                    while (true)
                    {
                        transfer.Check();
                        if (idle.ElapsedMilliseconds >= 3000)
                        {
                            if (++retries > 3) throw new TimeoutException("讀取 LOG 清單逾時。");
                            // Keep the original range. The first reply may have been the last entry.
                            transfer.Request(MAVLINK_MSG_ID.LOG_REQUEST_LIST, request);
                            idle.Restart();
                        }
                        var message = await readPacketAsync(() => transfer.Interrupted || idle.ElapsedMilliseconds >= 3000)
                            .ConfigureAwait(false);
                        if (message.msgid != (uint)MAVLINK_MSG_ID.LOG_ENTRY ||
                            message.sysid != target.sysid || message.compid != target.compid) continue;
                        var entry = message.ToStructure<mavlink_log_entry_t>();
                        if (entry.num_logs == 0 && entry.last_log_num == 0 && entries.Count == 0) return entries;
                        if (entry.num_logs == 0) continue;
                        if (entry.id < first || entry.id > last || entries.ContainsKey(entry.id)) continue;
                        entries.Add(entry.id, entry);
                        idle.Restart();
                        retries = 0;
                        int expected = entry.num_logs;
                        if (first != 0 || last != ushort.MaxValue)
                        {
                            // ArduPilot reports num_logs for the whole directory, but last_log_num
                            // is the end of the requested range. Log numbers normally start at 1.
                            int start = first == 0 && !entries.ContainsKey(0) ? 1 : first;
                            int end = entry.last_log_num >= entry.id ? Math.Min(last, entry.last_log_num) : last;
                            expected = Math.Min(expected, end - start + 1);
                        }
                        if (entries.Count >= expected) return entries;
                    }
                }
                finally { giveComport = false; }
            }
        }
    }
}
