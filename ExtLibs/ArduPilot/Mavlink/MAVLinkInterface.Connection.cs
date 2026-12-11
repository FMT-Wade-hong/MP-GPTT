using MissionPlanner.Comms;
using MissionPlanner.Utilities;
using System;
using System.IO;

namespace MissionPlanner
{
    public partial class MAVLinkInterface
    {
        private enum PortFailure { Other, Busy, Missing }

        private static PortFailure ClassifyPortFailure(Exception error)
        {
            if (error is UnauthorizedAccessException) return PortFailure.Busy;
            if (!(error is IOException)) return PortFailure.Other;

            // Win32 sharing violation, access denied, device busy, or a USB device
            // which has not finished re-enumerating after a reset.
            switch (error.HResult & 0xffff)
            {
                case 5:
                case 32:
                case 33:
                case 170:
                    return PortFailure.Busy;
                case 2:
                case 3:
                case 433:
                case 1167:
                    return PortFailure.Missing;
            }

            // Framework's SerialStream may discard ERROR_FILE_NOT_FOUND and return
            // a generic COR_E_IO with only the localized port-not-found message.
            string text = error.Message;
            if ((text.Contains("不存在") && (text.Contains("通訊埠") || text.Contains("裝置") ||
                text.Contains("端口") || text.Contains("设备"))) ||
                (text.IndexOf("port", StringComparison.OrdinalIgnoreCase) >= 0 &&
                 text.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) >= 0))
                return PortFailure.Missing;
            return PortFailure.Other;
        }

        private void OpenConnectionStream(ICommsSerial stream, IProgressReporterDialogue sender)
        {
            ThrowIfConnectCancelled(sender);
            if (!(stream is SerialPort) || !SerialPort.IsWindowsComPort(stream.PortName))
            {
                stream.Open();
                return;
            }

            string port = stream.PortName;
            const int retries = 3;
            for (int attempt = 0; ; attempt++)
            {
                ThrowIfConnectCancelled(sender);
                if (!ReferenceEquals(stream, BaseStream) ||
                    !string.Equals(port, stream.PortName, StringComparison.OrdinalIgnoreCase))
                    throw new OperationCanceledException("連線目標已變更。");
                try
                {
                    stream.Open();
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    var failure = ClassifyPortFailure(ex);
                    if (failure == PortFailure.Other || stream.IsOpen) throw;
                    if (attempt == retries)
                    {
                        sender.doWorkArgs.ErrorMessage = failure == PortFailure.Busy
                            ? port + " 仍被占用或存取遭拒，請關閉使用此埠的程式或檢查權限。"
                            : "找不到 " + port + "，請檢查 USB 連接，重新整理並確認埠號。";
                        throw;
                    }

                    string reason = failure == PortFailure.Busy ? "等待釋放 " : "等待裝置 ";
                    sender.UpdateProgressAndStatus(-1, $"{reason}{port}，重試 {attempt + 1}/{retries}");
                    log.Info($"Retrying {port} ({failure}), {attempt + 1}/{retries}");
                    WaitForConnectSettle(sender, 200 << attempt);
                }
            }
        }
    }
}
