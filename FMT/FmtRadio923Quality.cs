using System;
using System.Globalization;
using System.IO;

namespace MissionPlanner
{
    internal static class FmtRadio923Quality
    {
        private const string Missing = "—";
        private const int StaleMs = 1250; // Radio923 link_mask()

        // The serial session has already verified the frame and CRC.
        internal static string[] Lines(string payload) => ParseSnapshot(payload, out _);

        internal static string[] ParseSnapshot(string payload, out uint onlineMask)
        {
            var fields = (payload ?? "").Split(',');
            bool snapshot = fields[0] == "STAT";
            int stride = fields[0] == "QUAL2" ? 6 : fields[0] == "QUAL" ? 4 : 0;
            if (snapshot ? fields.Length != 8 : stride == 0 || fields.Length < 9)
                throw new InvalidDataException("Radio923 通訊品質回覆格式錯誤。");

            var values = new uint[fields.Length];
            for (int i = 1; i < fields.Length; i++)
                if (!uint.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                    throw new InvalidDataException("Radio923 通訊品質回覆含有無效數值。");

            uint count = snapshot ? 0 : values[8];
            if (!snapshot && (count < 1 || count > 4 || fields.Length != 9 + count * stride))
                throw new InvalidDataException("Radio923 通訊品質回覆的對端數量不符。");
            if (values[1] > 1 || values[2] >= (1u << (snapshot ? 4 : (int)count)))
                throw new InvalidDataException("Radio923 射頻狀態或連線遮罩無效。");

            bool ready = values[1] == 1;
            onlineMask = ready ? values[2] : 0;
            var lines = new string[count + 1];
            string status = (snapshot ? "快照 " : "") + (ready ? "RF 正常" : "RF 未就緒");
            // Keep full 32-bit counter values on a single line even after extended use.
            int digits = fields[3].Length + fields[4].Length + fields[5].Length + fields[6].Length + fields[7].Length;
            lines[0] = status + (digits > 36
                ? $" 發{values[3]} 收{values[4]} 棄{values[5]} 重送{values[6]} 錯{values[7]}"
                : $"  發送 {values[3]}  接收 {values[4]}  丟棄 {values[5]}  重送 {values[6]}  錯誤 {values[7]}");
            for (int i = 0; i < count; i++)
            {
                int p = 9 + i * stride;
                uint local = values[p], good = values[p + 1], total = values[p + 2], age = values[p + 3];
                uint pa = stride == 6 ? values[p + 4] : 0;
                uint remote = stride == 6 ? values[p + 5] : 0;
                if (local > 255 || remote > 255 || pa > 127 || good > total || total > 32 || age > 65535)
                    throw new InvalidDataException($"Radio923 對端 {i + 1} 的通訊品質數值無效。");

                bool fresh = ready && (values[2] & (1u << i)) != 0 && age < StaleMs;
                if (!fresh) onlineMask &= ~(1u << i);
                string state = !ready ? "射頻未就緒" : age == 65535 ? "尚未收訊" : fresh ? "在線" : "失聯";
                string last = age == 65535 ? "" : age == 65534 ? "  ≥ 65 秒前" : $"  {age} ms 前";
                // Ground can continue polling and report 0/32 even after losing a peer.
                string lq = !ready || total == 0 ? Missing : FormattableString.Invariant($"{100.0 * good / total:0}% ({good}/{total})");
                string power = fresh && pa > 0 ? pa.ToString(CultureInfo.InvariantCulture) : Missing;
                lines[i + 1] = $"對端 {i + 1}  {state}  本機 {Signal(local, fresh)}  對端 {Signal(remote, fresh)}" +
                               $"  LQ {lq}  發送 PA {power}{last}";
            }
            return lines;
        }

        private static string Signal(uint raw, bool fresh) => !fresh || raw == 0 || raw == 255 ? Missing :
            (raw / 2.0 - 134).ToString("0.#", CultureInfo.InvariantCulture) + " dBm";
    }
}
