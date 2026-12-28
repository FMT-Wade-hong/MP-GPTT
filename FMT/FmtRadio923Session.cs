using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Threading;

namespace MissionPlanner
{
    // RD923 config.c wire order: kHz, J1 baud, air bps, PA, network, node,
    // role, node count, automatic PA (V2 only). The board owns value ranges.
    internal sealed class Radio923Settings : IEquatable<Radio923Settings>
    {
        private readonly uint[] values = new uint[9];
        internal uint this[int index] => values[index];
        internal bool V2 { get; }
        internal string Fields { get; }

        internal Radio923Settings(uint[] values, bool v2)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            int count = v2 ? 9 : 8;
            if (!v2 && values.Length == 9 && values[8] != 0)
                throw new InvalidDataException("RD923 V1 協定沒有 PA 模式欄位，無法傳送此設定。");
            if (values.Length != count && (v2 || values.Length != 9))
                throw new InvalidDataException("RD923 設定欄位數量不符。");
            V2 = v2;
            Array.Copy(values, this.values, count);
            var fields = new string[count];
            for (int i = 0; i < count; i++)
                fields[i] = this.values[i].ToString(CultureInfo.InvariantCulture);
            Fields = string.Join(",", fields);
        }

        internal static Radio923Settings Parse(string payload)
        {
            string[] parts = (payload ?? "").Split(',');
            bool v2 = parts.Length == 12 && parts[2] == "V2";
            if ((!v2 && (parts.Length != 11 || parts[2] != "V1")) ||
                parts[0] != "CFG" || parts[1] != "RD923")
                throw new InvalidDataException("RD923 設定回覆的識別碼、協定版本或欄位數不符。");
            var data = new uint[parts.Length - 3];
            for (int i = 0; i < data.Length; i++)
            {
                if (!uint.TryParse(parts[i + 3], NumberStyles.None, CultureInfo.InvariantCulture, out data[i]))
                    throw new InvalidDataException("RD923 設定回覆含有無效數值。");
            }
            return new Radio923Settings(data, v2);
        }

        public bool Equals(Radio923Settings other) => other != null && V2 == other.V2 && Fields == other.Fields;
        public override bool Equals(object obj) => Equals(obj as Radio923Settings);
        public override int GetHashCode() => Fields.GetHashCode() ^ V2.GetHashCode();
    }

    internal interface IRadio923Wire : IDisposable
    {
        void Write(string bytes);
        int ReadByte(int timeoutMs);
    }

    internal sealed class Radio923RejectedException : IOException
    {
        internal Radio923RejectedException() : base("模組不接受這組參數（ERR,RANGE），請檢查數值和角色組合。") { }
    }

    // One owner serializes operations on one selected USB COM port. The page
    // explicitly requests EXIT or REBOOT before disposing the wire.
    internal sealed class FmtRadio923Session : IDisposable
    {
        private sealed class SerialWire : IRadio923Wire
        {
            private readonly SerialPort port;

            internal SerialWire(string portName)
            {
                port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
                {
                    Handshake = Handshake.None, DtrEnable = false, RtsEnable = false,
                    ReadTimeout = 40, WriteTimeout = 1000
                };
                try
                {
                    port.Open();
                    port.DiscardInBuffer();
                }
                catch
                {
                    port.Dispose();
                    throw;
                }
            }

            public void Write(string bytes) => port.Write(bytes);

            public int ReadByte(int timeoutMs)
            {
                if (port.ReadTimeout != timeoutMs) port.ReadTimeout = timeoutMs;
                try { return port.ReadByte(); }
                catch (TimeoutException) { return -1; }
            }

            public void Dispose() => port.Dispose();
        }

        internal const string Wake = "+++RD923CFG\r\n";
        private const string Pong = "PONG,RD923,V1";
        private readonly IRadio923Wire wire;
        private readonly char[] frame = new char[192];
        private bool? v2;
        private string qualityCommand;
        private bool disposed;

        internal bool InSetup { get; private set; }
        internal bool WriteAttempted { get; private set; }
        internal bool Verified { get; private set; }

        internal FmtRadio923Session(string portName) : this(new SerialWire(portName)) { }
        internal FmtRadio923Session(IRadio923Wire wire)
        {
            this.wire = wire ?? throw new ArgumentNullException(nameof(wire));
        }

        internal Radio923Settings EnterAndRead(CancellationToken token)
        {
            if (disposed) throw new ObjectDisposedException(nameof(FmtRadio923Session));
            if (InSetup) return Get(token);
            // Firmware requires at least 180 ms idle before the first '+'.
            if (token.WaitHandle.WaitOne(250)) token.ThrowIfCancellationRequested();
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 5000)
            {
                token.ThrowIfCancellationRequested();
                wire.Write(Wake);
                // Once WAKE is on the wire, finish this short handshake so a
                // cancellation can still release a confirmed board with EXIT.
                string response = Receive(Math.Min(850, 5000 - (int)timer.ElapsedMilliseconds), CancellationToken.None);
                if (response == null) continue;
                if (response != Pong)
                    throw new IOException("未收到 RD923 設定模式確認，裝置回覆「" + response + "」。");

                InSetup = true;
                WriteAttempted = Verified = false;
                v2 = null;
                qualityCommand = null;
                // Only this initial, explicit unknown-command reply permits V1.
                // Never retry a timed-out write or silently omit a V2 field.
                string reply = Command("GET2", "CFG,RD923,V2,", token, allowUnknown: true);
                bool useV2 = reply != "ERR,CMD";
                if (!useV2) reply = Command("GET", "CFG,RD923,V1,", token);
                var settings = Radio923Settings.Parse(reply);
                v2 = useV2;
                return settings;
            }
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("5 秒內未收到 RD923 回應，請確認模組 USB 線與 COM 埠。");
        }

        private string ConfigPrefix => v2 == true ? "CFG,RD923,V2," : "CFG,RD923,V1,";

        internal Radio923Settings Get(CancellationToken token)
        {
            if (!v2.HasValue) throw new InvalidOperationException("請先讀取 RD923 設定。");
            return Radio923Settings.Parse(Command(v2.Value ? "GET2" : "GET", ConfigPrefix, token));
        }

        internal void SetAndVerify(Radio923Settings baseline, Radio923Settings proposal, CancellationToken token)
        {
            if (baseline == null || proposal == null || v2 != baseline.V2 || v2 != proposal.V2)
                throw new InvalidOperationException("RD923 設定版本不符，請先重新讀取。");
            if (WriteAttempted)
                throw new InvalidOperationException("已送出寫入要求，請重新連線並確認板端設定。");
            if (!Get(token).Equals(baseline))
                throw new IOException("板端設定已變更，未寫入。請重新讀取。");
            if (baseline.Equals(proposal)) return;

            string request = (proposal.V2 ? "SET2," : "SET,") + proposal.Fields;
            var saved = Radio923Settings.Parse(Command(request, ConfigPrefix, token, 5000, writing: true));
            var readback = Get(token);
            if (!saved.Equals(proposal) || !readback.Equals(proposal))
                throw new IOException("RD923 儲存回覆或獨立回讀與送出值不符，請重新連線後讀取。");
            Verified = true;
        }

        internal string ReadQuality(CancellationToken token)
        {
            if (!v2.HasValue) throw new InvalidOperationException("請先讀取 RD923 設定。");
            // Negotiate once. Cache legacy support only after an explicit ERR,CMD.
            if ((qualityCommand == null && v2.Value) || qualityCommand == "QUALITY2")
            {
                string result = Command("QUALITY2", "QUAL2,", token, 900, allowUnknown: qualityCommand == null);
                if (result != "ERR,CMD")
                {
                    qualityCommand = "QUALITY2";
                    return result;
                }
            }
            if (qualityCommand != "STATUS")
            {
                string result = Command("QUALITY", "QUAL,", token, 900, allowUnknown: qualityCommand == null);
                if (result != "ERR,CMD")
                {
                    qualityCommand = "QUALITY";
                    return result;
                }
                qualityCommand = "STATUS";
            }
            return Command("STATUS", "STAT,", token);
        }

        internal void Restart(CancellationToken token)
        {
            Command("REBOOT", "OK,REBOOT", token);
            InSetup = false;
        }

        internal void Exit(CancellationToken token)
        {
            Command("EXIT", "OK,EXIT", token);
            InSetup = false;
        }

        private string Command(string payload, string expected, CancellationToken token, int timeoutMs = 2500,
            bool allowUnknown = false, bool writing = false)
        {
            if (!InSetup) throw new InvalidOperationException("尚未進入 RD923 設定模式。");
            token.ThrowIfCancellationRequested();
            if (writing) WriteAttempted = true;
            wire.Write(Frame(payload));
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < timeoutMs)
            {
                string response = Receive(timeoutMs - (int)timer.ElapsedMilliseconds, token);
                if (response == null) break;
                if (response == Pong) continue;
                if (response == expected || (expected.EndsWith(",", StringComparison.Ordinal) &&
                    response.StartsWith(expected, StringComparison.Ordinal)) || (allowUnknown && response == "ERR,CMD"))
                    return response;
                if (response.StartsWith("ERR,", StringComparison.Ordinal))
                {
                    if (writing) WriteAttempted = false;
                    switch (response)
                    {
                        case "ERR,RANGE" when writing: throw new Radio923RejectedException();
                        case "ERR,WRITE": throw new IOException("模組儲存設定失敗（ERR,WRITE），請重新讀取確認。");
                        case "ERR,CRC": throw new IOException("模組回報命令校驗失敗（ERR,CRC）。");
                        case "ERR,CMD": throw new IOException("模組不支援 " + payload.Split(',')[0] + "（ERR,CMD）。");
                    }
                }
                // A cancelled GET/SET/QUALITY may have left one reply ahead of
                // EXIT. Only an exact OK,EXIT confirms return to transparent mode.
                if (payload == "EXIT" && (response.StartsWith("CFG,", StringComparison.Ordinal) ||
                    response.StartsWith("QUAL,", StringComparison.Ordinal) ||
                    response.StartsWith("QUAL2,", StringComparison.Ordinal) ||
                    response.StartsWith("STAT,", StringComparison.Ordinal))) continue;
                throw new IOException("RD923 回覆與命令不符「" + response + "」。");
            }
            throw new TimeoutException("等待 RD923 " + payload.Split(',')[0] + " 回覆逾時。");
        }

        private string Receive(int timeoutMs, CancellationToken token)
        {
            var timer = Stopwatch.StartNew();
            int used = -1;
            while (timer.ElapsedMilliseconds < timeoutMs)
            {
                token.ThrowIfCancellationRequested();
                int remaining = timeoutMs - (int)timer.ElapsedMilliseconds;
                int next = wire.ReadByte(Math.Max(1, Math.Min(40, remaining)));
                if (next < 0) continue;
                if (next == '@')
                {
                    used = 0;
                    continue;
                }
                if (used < 0) continue;
                if (next == '\n')
                {
                    int marker = used - 6; // *CCCC\r
                    if (marker > 0 && frame[marker] == '*' && frame[used - 1] == '\r')
                    {
                        string payload = new string(frame, 0, marker);
                        if (new string(frame, marker + 1, 4) == Checksum(payload)) return payload;
                    }
                    used = -1;
                }
                else if (used == frame.Length || next > 126 || (next < 32 && next != '\r') ||
                         (used > 0 && frame[used - 1] == '\r'))
                    used = -1;
                else
                    frame[used++] = (char)next;
            }
            token.ThrowIfCancellationRequested();
            return null;
        }

        private static string Checksum(string payload)
        {
            ushort crc = 0xFFFF;
            foreach (char ch in payload)
            {
                crc ^= (ushort)(ch << 8);
                for (int i = 0; i < 8; i++)
                    crc = (ushort)((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021));
            }
            return crc.ToString("X4", CultureInfo.InvariantCulture);
        }

        internal static string Frame(string payload) => "@" + payload + "*" + Checksum(payload) + "\r\n";

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            InSetup = false;
            wire.Dispose();
        }
    }
}
