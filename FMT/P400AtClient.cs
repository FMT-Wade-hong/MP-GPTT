using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MissionPlanner.FMT
{
    public interface IP400Transport : IDisposable
    {
        void Write(string text);
        string ReadExisting();
    }

    public sealed class P400SerialTransport : IP400Transport
    {
        private readonly SerialPort port;
        public P400SerialTransport(string name, int baud)
        {
            port = new SerialPort(name, baud, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None, WriteTimeout = 1500,
                DtrEnable = true, RtsEnable = true
            };
            try { port.Open(); } catch { port.Dispose(); throw; }
        }
        public void Write(string text) { port.Write(text); }
        public string ReadExisting() { return port.ReadExisting(); }
        public void Dispose() { port.Dispose(); }
    }

    public sealed class P400Setting
    {
        public int Register { get; private set; }
        public string Name { get; private set; }
        public string Value { get; set; }
        public string Proposed { get; set; }
        public bool Editable { get; set; }
        public string Note { get; set; }
        public P400Setting(int register, string name)
        { Register = register; Name = name; }
    }

    // P400 manual v1.33 pp.37-38, 104-115, 125. No SiK command assumptions.
    public sealed class P400AtClient : IDisposable
    {
        private readonly IP400Transport transport;
        private readonly Action checkAccess;
        public bool Ready { get; private set; }
        public bool Unsaved { get; private set; }
        public int Mode { get; private set; } = -1;
        public string Identity { get; private set; }
        public bool ForcedCommandMode { get; private set; }

        public P400AtClient(IP400Transport transport, Action checkAccess)
        { this.transport = transport; this.checkAccess = checkAccess ?? (() => { }); }

        public static readonly int[] Registers = { 128, 101, 102, 103, 104, 105, 108, 110, 113, 125, 131, 132, 133, 140, 141, 158, 116, 123, 142, 150, 153, 107, 213, 124, 217, 151, 154 };
        private static readonly string[] Names = {
            "機型模式（唯讀）", "網路角色", "DATA 鮑率代碼（唯讀）", "無線速率代碼",
            "網路 ID", "本機地址", "發射功率 dBm", "DATA 格式（唯讀）", "封包重傳次數",
            "NB 頻寬（唯讀）", "NB TX 頻道（唯讀）", "NB RX 頻道（唯讀）", "網路類型",
            "目的地址", "中繼器有無", "FEC 代碼", "字元逾時", "上行 RSSI", "串列介面模式", "同步模式", "地址標記", "通訊密碼（Static Mask）", "封包重試限制", "下行 RSSI", "協定類型", "快速同步逾時", "多主站模式" };

        public async Task EnterAsync(bool alreadyInCommandMode, CancellationToken token)
        {
            ForcedCommandMode = alreadyInCommandMode;
            checkAccess();
            transport.ReadExisting();
            if (!alreadyInCommandMode)
            {
                await Task.Delay(1100, token).ConfigureAwait(false);
                checkAccess();
                transport.Write("+++"); // No CR; one second guard time on each side.
                await Task.Delay(1100, token).ConfigureAwait(false);
                transport.ReadExisting();
            }
            await ExchangeAsync("AT", token).ConfigureAwait(false);
            Identity = await ExchangeAsync("ATI1", token).ConfigureAwait(false);
            // Engineering edition: display the identity; the device decides which S commands it supports.
            Ready = true;
        }

        public static string Payload(string response, string command)
        {
            return string.Join("\r\n", response.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s != "OK" && !s.Equals(command, StringComparison.OrdinalIgnoreCase)));
        }

        private async Task<string> ExchangeAsync(string command, CancellationToken token, bool raw = false)
        {
            var commandLabel = command.StartsWith("ATS107=", StringComparison.OrdinalIgnoreCase) ? "ATS107=[隱藏]" : command;
            token.ThrowIfCancellationRequested();
            checkAccess();
            transport.ReadExisting();
            transport.Write(command + (raw ? "" : "\r"));
            var text = new StringBuilder();
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 5000)
            {
                token.ThrowIfCancellationRequested();
                checkAccess();
                text.Append(transport.ReadExisting());
                if (text.Length > 131072) { Ready = false; throw new IOException("回覆過長，已停止。"); }
                var reply = text.ToString();
                if (Regex.IsMatch(reply, @"(^|[\r\n])\s*ERROR[^\r\n]*[\r\n]", RegexOptions.IgnoreCase))
                    throw new InvalidOperationException(commandLabel + "：模組拒絕指令。");
                if (Regex.IsMatch(reply, @"(^|[\r\n])\s*OK\s*[\r\n]"))
                    return Payload(reply, command);
                await Task.Delay(30, token).ConfigureAwait(false);
            }
            Ready = false;
            throw new TimeoutException(commandLabel + " 回覆逾時；停止後續寫入，請釋放序列埠再重新讀取。");
        }

        private void EnsureReady()
        { if (!Ready) throw new InvalidOperationException("請先確認 P400 身分並進入 AT 模式。"); }

        public async Task<string> ReadConfigurationAsync(CancellationToken token)
        { EnsureReady(); return await ExchangeAsync("AT&V", token).ConfigureAwait(false); }

        public async Task<string> ReadFrequencyTableAsync(CancellationToken token)
        { return await ReadFrequencyTableAsync(0, token).ConfigureAwait(false); }

        public async Task<string> ReadFrequencyTableAsync(int table, CancellationToken token)
        {
            EnsureReady();
            if (table != 0 && table != 1) throw new ArgumentOutOfRangeException(nameof(table));
            return await ExchangeAsync("ATP" + table + "?", token).ConfigureAwait(false);
        }

        public async Task WriteFrequencyTableAsync(int table, P400FrequencyPlan plan, P400FrequencyPlan original, CancellationToken token)
        {
            EnsureReady();
            if (table != 0 && table != 1) throw new ArgumentOutOfRangeException(nameof(table));
            plan.ValidateForRadio(); original.ValidateForRadio();
            var current = P400FrequencyPlan.Parse(await ReadFrequencyTableAsync(table, token).ConfigureAwait(false));
            if (!current.Frequencies.SequenceEqual(original.Frequencies)) throw new InvalidOperationException("頻率表已改變，請重新讀取及確認。");
            token.ThrowIfCancellationRequested(); checkAccess();
            Unsaved = true;
            try
            {
                // Manual pp.76-78: text-file transfer, all 50 CR/LF lines, automatic save.
                // No per-line OK is expected; completion OK follows the complete table.
                await ExchangeAsync("ATP" + table + "=\r" + string.Join("\r\n", plan.Frequencies) + "\r\n", token, true).ConfigureAwait(false);
                var readback = P400FrequencyPlan.Parse(await ReadFrequencyTableAsync(table, token).ConfigureAwait(false));
                if (!readback.Frequencies.SequenceEqual(plan.Frequencies)) throw new IOException("頻率讀回不符；可能已部分或全部保存，未自動回復。");
                Unsaved = false;
            }
            catch { Ready = false; throw; } // Unknown editor state: require release/reconnect, never more AT commands.
        }

        public async Task<string> ReadHelpAsync(int register, CancellationToken token)
        {
            EnsureReady();
            if (!Registers.Contains(register)) throw new ArgumentOutOfRangeException(nameof(register));
            return await ExchangeAsync("ATS" + register + " /?", token).ConfigureAwait(false);
        }

        public static long NumericValue(string payload)
        {
            long value;
            if (!long.TryParse(payload.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                throw new FormatException("請使用單一整數代碼，不可含 AT 指令或其他文字：" + payload);
            return value;
        }

        public async Task<List<P400Setting>> ReadSettingsAsync(CancellationToken token)
        {
            EnsureReady();
            Mode = -1; // A missing/extended mode reply must not prevent the other settings from loading.
            var settings = new List<P400Setting>();
            for (int i = 0; i < Registers.Length; i++)
            {
                var item = new P400Setting(Registers[i], Names[i].Replace("（唯讀）", ""));
                try
                {
                    item.Value = await ExchangeAsync("ATS" + item.Register + "?", token).ConfigureAwait(false);
                    item.Proposed = item.Value;
                    long reportedMode;
                    if (item.Register == 128 && long.TryParse(item.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out reportedMode)
                        && reportedMode >= int.MinValue && reportedMode <= int.MaxValue) Mode = (int)reportedMode;
                    if (item.Register == 107)
                    {
                        item.Value = "****"; item.Proposed = ""; item.Editable = true;
                        item.Note = "輸入新密碼才更新；讀回遮蔽，無法驗證原文。";
                        settings.Add(item); continue;
                    }
                    if (new[] { 123, 124 }.Contains(item.Register))
                    {
                        item.Note = "唯讀；字串、N/A 或複合回覆均保留原值，不作整數轉換。";
                        settings.Add(item);
                        continue;
                    }
                    item.Editable = true;
                    item.Note = "工程版：可直接輸入整數代碼，模式與手冊範圍不限制寫入；由模組回覆與讀回確認。";
                    long value;
                    if (TryReadInteger(item.Register, item.Value, out value))
                        item.Proposed = value.ToString(CultureInfo.InvariantCulture);
                }
                catch (InvalidOperationException ex) { item.Note = ex.Message; }
                catch (FormatException ex) { item.Note = ex.Message; }
                settings.Add(item);
            }
            return settings;
        }

        public static bool IsValid(int mode, int register, long value)
        {
            // Mode/ranges belong to device firmware, not a client-side safety allowlist.
            // RSSI registers are measurements; S107 has its own text command encoding.
            return Registers.Contains(register) && register != 107 && register != 123 && register != 124;
        }

        public static bool TryReadInteger(int register, string payload, out long value)
        {
            if (long.TryParse((payload ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
            // Channel readbacks can include their frequency, e.g. S131: 1-000.000000.
            if (register == 131 || register == 132)
            {
                var match = Regex.Match(payload ?? "", @"\A\s*(\d+)\s*-\s*\d+(?:\.\d+)?\s*\z");
                if (match.Success) return long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out value);
            }
            return false;
        }

        public static bool MatchesReadback(int register, string first, string second)
        {
            long a, b;
            if (TryReadInteger(register, first, out a) && TryReadInteger(register, second, out b)) return a == b;
            return string.Equals((first ?? "").Trim(), (second ?? "").Trim(), StringComparison.Ordinal);
        }

        public async Task WriteAndSaveAsync(List<P400Setting> changes, CancellationToken token)
        {
            EnsureReady();
            if (changes.Count == 0) throw new InvalidOperationException("沒有修改項目。");
            // Validate every change and its original value BEFORE any write.
            foreach (var item in changes)
            {
                if (item.Register == 107)
                {
                    if (!item.Editable) throw new InvalidOperationException("S107 尚未成功讀取。");
                    ValidatePassword(item.Proposed); continue;
                }
                if (!item.Editable || !IsValid(Mode, item.Register, NumericValue(item.Proposed)))
                    throw new InvalidOperationException("S" + item.Register + " 是量測值或尚未成功讀取。");
                var current = await ExchangeAsync("ATS" + item.Register + "?", token).ConfigureAwait(false);
                if (!MatchesReadback(item.Register, current, item.Value)) throw new InvalidOperationException("參數已變動，請重新讀取。");
            }
            // Send settings that can change the command connection last, without blocking a mixed batch.
            foreach (var item in changes.OrderBy(s => new[] {102, 110, 128, 142}.Contains(s.Register) ? 1 : 0))
            {
                Unsaved = true; // Even an uncertain write must be treated as potentially applied.
                if (item.Register == 107)
                {
                    await ExchangeAsync("ATS107=" + item.Proposed, token).ConfigureAwait(false);
                    continue; // Masked replies cannot prove password equality. Only command acknowledgement is available.
                }
                var value = NumericValue(item.Proposed);
                await ExchangeAsync("ATS" + item.Register + "=" + value.ToString(CultureInfo.InvariantCulture), token).ConfigureAwait(false);
                var readback = await ExchangeAsync("ATS" + item.Register + "?", token).ConfigureAwait(false);
                if (!MatchesReadback(item.Register, readback, value.ToString(CultureInfo.InvariantCulture)))
                    throw new IOException("S" + item.Register + " 讀回不符（要求 " + value + "，讀回 " + readback + "），未執行永久儲存。");
            }
            await ExchangeAsync("AT&W", token).ConfigureAwait(false);
            Unsaved = false;
        }

        public static void ValidatePassword(string value)
        {
            if (string.IsNullOrEmpty(value) || !Regex.IsMatch(value, @"\A[\x20-\x7E]+\z") || value.Contains(";"))
                throw new FormatException("S107 請輸入單行 ASCII 文字；不可含換行、控制字元或 AT 命令分隔符號（;）。");
        }

        public async Task ReturnToDataAsync(CancellationToken token)
        {
            EnsureReady();
            checkAccess(); token.ThrowIfCancellationRequested();
            transport.Write("ATA\r");
            Ready = false; // ATA may return CONNECT or enter streaming mode, not necessarily OK.
            await Task.Delay(200, token).ConfigureAwait(false);
        }
        public void Dispose() { Ready = false; transport.Dispose(); }
    }
}
