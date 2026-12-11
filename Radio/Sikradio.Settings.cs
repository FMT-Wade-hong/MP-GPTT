using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using MissionPlanner.Comms;
using RFD.RFD900;
using RadioValues = System.Collections.Generic.Dictionary<string, RFD.RFD900.TBaseSetting>;

namespace MissionPlanner.Radio
{
    public partial class Sikradio
    {
        // A modem may prefix lines with the multipoint node number.
        private static string ReplyLine(string line)
        {
            return Regex.Replace(line.Trim(), @"^\[\d+\]\s*", "");
        }

        private static bool IsRadioAcknowledged(string reply)
        {
            if (string.IsNullOrWhiteSpace(reply)) return false;
            var lines = reply.Split('\n').Select(ReplyLine).Where(s => s.Length > 0).ToArray();
            return lines.Any(s => s.Equals("OK", StringComparison.OrdinalIgnoreCase)) &&
                   !lines.Any(s => s.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase) ||
                                   s.StartsWith("FAIL", StringComparison.OrdinalIgnoreCase));
        }

        private static string ReadRadioLine(ICommsSerial port, int timeout)
        {
            var line = new StringBuilder();
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < timeout)
            {
                if (!port.IsOpen) throw new IOException("數傳序列埠已關閉。");
                if (port.BytesToRead == 0) { Thread.Sleep(2); continue; }
                int b = port.ReadByte();
                if (b < 0) break;
                line.Append((char)b);
                if (b == '\n') return line.ToString();
                if (line.Length > 4096) throw new InvalidDataException("數傳回覆單行過長。");
            }
            // A truncated numeric value must not be interpreted as the complete setting.
            if (line.Length != 0 && line.ToString().Trim().Length != 0)
                throw new InvalidDataException("數傳回覆中斷，請重新讀取。");
            return "";
        }

        public string doCommand(ICommsSerial comPort, string cmd, bool multiLineResponce = false, int level = 0)
        {
            if (!comPort.IsOpen) throw new IOException("數傳序列埠已關閉。");
            if (string.IsNullOrEmpty(cmd) || cmd.Any(c => c < ' ' || c > '~'))
                throw new FormatException("數傳指令格式錯誤。");
            bool secret = cmd.IndexOf("&E", StringComparison.OrdinalIgnoreCase) >= 0;
            string shown = secret ? "AES" : cmd;
            lbl_status.Text = "Doing Command " + shown;
            log.Info("Doing Command " + shown);
            bool reboot = cmd == "ATZ" || cmd == "RTZ";
            bool query = cmd.StartsWith("ATI", StringComparison.Ordinal) ||
                         cmd.StartsWith("RTI", StringComparison.Ordinal) || cmd.EndsWith("?", StringComparison.Ordinal);
            // Reads can be repeated. A timed-out mutation may have taken effect already.
            int attempts = query && level == 0 ? 2 : 1;
            int oldTimeout = comPort.ReadTimeout;
            try
            {
                comPort.ReadTimeout = 1000;
                for (int attempt = 0; attempt < attempts; attempt++)
                {
                    comPort.DiscardInBuffer();
                    comPort.Write("\r\n");
                    ReadRadioLine(comPort, 150);
                    Thread.Sleep(50);
                    comPort.Write(cmd + "\r\n");
                    // SiK restarts without an OK. Do not repeat Z or probe at the old baud rate.
                    if (reboot) return "";
                    string echo = ReplyLine(ReadRadioLine(comPort, 1000));
                    if (!echo.Equals(cmd, StringComparison.OrdinalIgnoreCase)) continue;
                    if (cmd == "AT&T" || cmd == "RT&T") return "";
                    string first = ReadRadioLine(comPort, 1300);
                    if (first.Length == 0) continue;
                    if (!multiLineResponce) return first;

                    var reply = new StringBuilder(first);
                    var elapsed = Stopwatch.StartNew();
                    while (true)
                    {
                        if (reply.Length > 65536 || elapsed.ElapsedMilliseconds > 8000)
                            throw new InvalidDataException("數傳多行回覆未正常結束。");
                        string next = ReadRadioLine(comPort, 700);
                        if (next.Length == 0) break;
                        reply.Append(next);
                    }
                    return reply.ToString();
                }
                return "";
            }
            finally { if (comPort.IsOpen) comPort.ReadTimeout = oldTimeout; }
        }

        private void RequireRadioAck(ICommsSerial port, string command)
        {
            bool key = command.Contains("&E");
            string response = doCommand(port, command, key);
            if (!IsRadioAcknowledged(response))
            {
                string operation = key ? command.Substring(0, 2) + " AES" : command;
                throw new IOException(operation + (string.IsNullOrWhiteSpace(response)
                    ? " 未收到確認。" : " 回覆異常或遭拒絕。"));
            }
        }

        private sealed class RadioEdits
        {
            internal bool Remote;
            internal RadioValues Original, Changes;
            internal string Key;
            internal string Prefix => Remote ? "RT" : "AT";
            internal string Side => Remote ? "遠端" : "本機";
            internal bool HasChanges => Changes.Count > 0 || Key != null;
        }

        // RT&W can succeed before AT&W fails. Retain that acknowledgement only
        // for the same live session, so an explicit retry can finish both resets.
        private TSession pendingRemoteRestart;

        private RadioEdits CollectRadioEdits(bool remote)
        {
            var settings = remote ? _RemoteSettings : _LocalSettings;
            var edits = new RadioEdits { Remote = remote, Original = settings.Settings };
            edits.Changes = GetUpdatedSettingsFromGroupBox(edits.Original,
                remote ? groupBoxRemote : groupBoxLocal, remote);
            // AES is sent exactly once, after its level, padded to the device's key length.
            edits.Changes.Remove("AESKEY");
            var level = remote ? RENCRYPTION_LEVEL : ENCRYPTION_LEVEL;
            var box = remote ? RAESKEY : AESKEY;
            if (edits.Original.ContainsKey("ENCRYPTION_LEVEL") && GetIsEncryptionEnabled(level))
            {
                string oldKey = edits.Original.TryGetValue("AESKEY", out var value) ? value.GetValueAsString() : "";
                string key = box.Text.Trim();
                if (edits.Changes.ContainsKey("ENCRYPTION_LEVEL") ||
                    !string.Equals(oldKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    int size = GetEncryptionMaxKeyLength(level);
                    if (key.Length > size || !Regex.IsMatch(key, @"\A[0-9a-fA-F]+\z"))
                        throw new FormatException(edits.Side + " AES 金鑰須為 1～" + size + " 個十六進位字元。");
                    edits.Key = key.ToUpperInvariant().PadRight(size, '0');
                }
            }
            foreach (var entry in edits.Changes)
                if (!(entry.Value is TShortSetting) || !Regex.IsMatch(entry.Value.Designator ?? "", @"\AS[0-9]+\z"))
                    throw new FormatException(edits.Side + " " + entry.Key + " 參數格式無效。");
            return edits;
        }

        private void VerifyRadioValues(ICommsSerial port, RadioEdits edits, bool written)
        {
            string response = doCommand(port, edits.Prefix + "I5", true);
            if (!TSession.TryParseSettingsSnapshot(response, out var actual))
                throw new IOException(edits.Side + "未收到完整的參數回覆。");
            foreach (var item in edits.Original)
            {
                if (!(item.Value is TShortSetting)) continue;
                if (!actual.TryGetValue(item.Key, out var value) || value.Designator != item.Value.Designator)
                    throw new IOException(edits.Side + " " + item.Key + " 遺失或參數編號已改變。");
                if (written && edits.Changes.TryGetValue(item.Key, out var target) &&
                    value.GetValueAsString() != target.GetValueAsString())
                    throw new IOException(edits.Side + " " + item.Key + " 回讀不符，預期 " +
                        target.GetValueAsString() + "，實際 " + value.GetValueAsString() + "。");
            }
            if (written && edits.Key != null && !string.Equals(edits.Key,
                ReplyLine(doCommand(port, edits.Prefix + "&E?")), StringComparison.OrdinalIgnoreCase))
                throw new IOException(edits.Side + " AES 金鑰回讀不符。");
        }

        private void WriteRadioValues(ICommsSerial port, RadioEdits edits)
        {
            foreach (var pair in edits.Changes)
            {
                var setting = (TShortSetting)pair.Value;
                RequireRadioAck(port, edits.Prefix + setting.Designator + "=" +
                    setting.Value.ToString(CultureInfo.InvariantCulture));
                if (pair.Key == "GPO1_1R_COUT" || pair.Key == "GPO1_3SBUSOUT")
                    RequireRadioAck(port, edits.Prefix + (setting.Value == 1 ? "PO=1" : "PI=1"));
                else if (pair.Key == "GPI1_1R_CIN" || pair.Key == "GPO1_3SBUSIN")
                    RequireRadioAck(port, edits.Prefix + "PI=1");
            }
            if (edits.Key != null) RequireRadioAck(port, edits.Prefix + "&E=" + edits.Key);
        }

        private void RememberSavedValues(RadioEdits edits)
        {
            foreach (var pair in edits.Changes)
                edits.Original[pair.Key] = pair.Value;
            if (edits.Key == null) return;
            edits.Original["AESKEY"] = new TTextSetting { Name = "AESKEY", Designator = "&E", Text = edits.Key };
            (edits.Remote ? RAESKEY : AESKEY).Text = edits.Key;
        }

        // Called only after command mode has been established. Check both sides before any
        // write and check every edited value before either modem is told to save or reboot.
        internal bool TrySaveRadioSettings(TSession session, out string detail)
        {
            var saved = new List<string>();
            bool started = false;
            string stage = "";
            try
            {
                if (_LocalSettings == null) throw new InvalidOperationException("請先讀取數傳設定。");
                var edits = new List<RadioEdits>();
                if (_RemoteSettings != null) edits.Add(CollectRadioEdits(true));
                edits.Add(CollectRadioEdits(false));
                edits.RemoveAll(e => !e.HasChanges);
                if (edits.Count == 0)
                {
                    detail = pendingRemoteRestart == session
                        ? "遠端已儲存但尚未重啟，請核對兩端設定。"
                        : "沒有變更，未寫入。";
                    return pendingRemoteRestart != session;
                }

                var port = session.Port;
                doCommand(port, "AT&T", false, 1);
                foreach (var edit in edits)
                {
                    stage = edit.Side + "寫入前檢查";
                    VerifyRadioValues(port, edit, false);
                }
                started = true;
                foreach (var edit in edits)
                {
                    stage = edit.Side + "設定";
                    WriteRadioValues(port, edit);
                }
                foreach (var edit in edits)
                {
                    stage = edit.Side + "回讀";
                    VerifyRadioValues(port, edit, true);
                }
                foreach (var edit in edits)
                {
                    stage = edit.Side + "儲存";
                    RequireRadioAck(port, edit.Prefix + "&W");
                    saved.Add(edit.Side);
                    RememberSavedValues(edit);
                    if (edit.Remote) pendingRemoteRestart = session;
                }
                if (pendingRemoteRestart == session)
                {
                    stage = "遠端重啟";
                    RequestRadioRestart(session, true);
                    pendingRemoteRestart = null;
                }
                if (edits.Any(e => !e.Remote))
                {
                    stage = "本機重啟";
                    RequestRadioRestart(session, false);
                }
                detail = string.Join("、", saved) + "回讀一致，儲存已確認。已送出重啟指令，重啟後請重新讀取。";
                return true;
            }
            catch (Exception ex)
            {
                detail = (stage.Length == 0 ? "" : stage + "失敗。") + ex.Message;
                if (saved.Count > 0) detail += " " + string.Join("、", saved) + "已確認儲存。";
                if (pendingRemoteRestart == session)
                    detail += " 遠端尚待重啟，可在本頁重試寫入以完成兩端重啟。";
                else if (started) detail += " 部分變更可能已生效，請重新讀取確認。";
                return false;
            }
        }

        private void RequestRadioRestart(TSession session, bool remote)
        {
            doCommand(session.Port, remote ? "RTZ" : "ATZ");
            if (remote) Thread.Sleep(350); // Allow the local modem to forward RTZ before its own reset.
            else session.MarkRestarted();
        }

        private void SaveCurrentSettings()
        {
            if (_LocalSettings == null) { ShowRadioMessage("Please read settings first."); return; }
            if (!ConfirmEmbeddedWrite("寫入設定", "只寫入已修改的設定。回讀一致並確認儲存後，會送出重啟指令。" +
                (pendingRemoteRestart == null ? "" : "先前已儲存的遠端也將重啟。"))) return;
            var session = GetSession();
            if (session == null) return;
            bool entered = false;
            bool newBaud = false;
            try
            {
                EnableConfigControls(false, false);
                EnableProgrammingControls(false);
                lbl_status.Text = "Connecting";
                if (session.PutIntoATCommandMode() != TSession.TMode.AT_COMMAND)
                {
                    lbl_status.Text = "Fail";
                    ShowRadioMessage("Failed to enter command mode");
                    return;
                }
                entered = true;
                _LocalSettings.Settings.TryGetValue("SERIAL_SPEED", out var oldSpeed);
                bool ok = TrySaveRadioSettings(session, out var detail);
                newBaud = oldSpeed != null &&
                    oldSpeed.GetValueAsString() != _LocalSettings.Settings["SERIAL_SPEED"].GetValueAsString();
                if (newBaud) detail += " 本機鮑率已改，請選擇新鮑率重連。";
                lbl_status.Text = detail;
                if (!ok || newBaud) ShowRadioMessage(detail);
            }
            catch (Exception ex)
            {
                lbl_status.Text = "寫入未確認，請重新讀取。";
                ShowRadioMessage(lbl_status.Text + "\r\n" + ex.Message);
            }
            finally
            {
                try
                {
                    if (newBaud) EndSession();
                    else if (entered && session.Port.IsOpen) session.PutIntoTransparentMode();
                }
                catch (Exception ex) { lbl_status.Text += " 結束通訊失敗。" + ex.Message; }
                RestoreRadioControls();
            }
        }

        private void RestoreRadioControls()
        {
            if (IsDisposed) return;
            EnableProgrammingControls(true);
            EnableConfigControls(true, _LocalSettings != null);
            bool hasRemote = _RemoteSettings != null;
            groupBoxRemote.Enabled = hasRemote;
            BUT_Syncoptions.Enabled = _LocalSettings != null && hasRemote;
            btnRemoteSaveToFile.Enabled = btnRemoteLoadFromFile.Enabled = hasRemote;
            btnSaveToFile.Enabled = btnLoadFromFile.Enabled = _LocalSettings != null;
            UpdateSetPPMFailSafeButtons();
        }

        private void ResetRadioDefaults()
        {
            bool remote = _RemoteSettings != null;
            if (!ConfirmEmbeddedWrite("恢復預設", "將覆寫" + (remote ? "本機及遠端" : "本機") +
                "數傳設定並重新啟動。")) return;
            var session = GetSession();
            if (session == null) return;
            bool remoteSaved = false;
            bool entered = false;
            try
            {
                entered = session.PutIntoATCommandMode() == TSession.TMode.AT_COMMAND;
                if (!entered) { ShowRadioMessage("Failed to enter command mode"); return; }
                ClearEmbeddedSettings();
                doCommand(session.Port, "AT&T", false, 1);
                if (remote) RequireRadioAck(session.Port, "RT&F");
                RequireRadioAck(session.Port, "AT&F");
                if (remote)
                {
                    RequireRadioAck(session.Port, "RT&W");
                    remoteSaved = true;
                }
                RequireRadioAck(session.Port, "AT&W");
                if (remote) RequestRadioRestart(session, true);
                RequestRadioRestart(session, false);
                lbl_status.Text = "已確認儲存預設值並送出重啟指令。請以預設鮑率重新讀取。";
                EndSession();
            }
            catch (Exception ex)
            {
                lbl_status.Text = "重設未完成。" + (remoteSaved ? "遠端已確認儲存。" : "") + ex.Message;
                ShowRadioMessage(lbl_status.Text);
            }
            finally
            {
                try { if (entered && session == _Session && session.Port.IsOpen) session.PutIntoTransparentMode(); }
                catch (Exception ex) { lbl_status.Text += " 結束通訊失敗。" + ex.Message; }
                RestoreRadioControls();
            }
        }

        private void SetPPMFailSafe(string setCommand, string saveCommand)
        {
            var session = GetSession();
            if (session == null) return;
            bool entered = false;
            try
            {
                entered = session.PutIntoATCommandMode() == TSession.TMode.AT_COMMAND;
                if (!entered) { lbl_status.Text = "Fail"; ShowRadioMessage("Failed to enter command mode"); return; }
                RequireRadioAck(session.Port, setCommand);
                RequireRadioAck(session.Port, saveCommand);
                lbl_status.Text = "PPM 設定與儲存已確認。";
            }
            catch (Exception ex)
            {
                lbl_status.Text = "PPM 設定或儲存未確認。" + ex.Message;
                ShowRadioMessage(lbl_status.Text);
            }
            finally
            {
                try { if (entered && session.Port.IsOpen) session.PutIntoTransparentMode(); }
                catch (Exception ex) { lbl_status.Text += " 結束通訊失敗。" + ex.Message; }
            }
        }
    }
}
