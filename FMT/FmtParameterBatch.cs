using System;
using System.Collections.Generic;
using System.Linq;
using MissionPlanner.Utilities;

namespace MissionPlanner
{
    // Capture the destination before the review dialog. A change of system ID may
    // immediately invalidate the original address, including during a retry.
    internal sealed class FmtParameterBatch
    {
        private readonly MAVLinkInterface link;
        private readonly MAVState target;
        private readonly byte systemId;
        private readonly byte componentId;
        private readonly List<string> errors = new List<string>();
        private string changedId;

        internal readonly Func<bool> IsCurrent;
        internal readonly List<string> Names;
        internal readonly List<string> Confirmed = new List<string>();

        internal FmtParameterBatch(MAVState target, IEnumerable<string> names)
        {
            link = MainV2.comPort;
            this.target = target;
            var stream = link?.BaseStream;
            systemId = target?.sysid ?? 0;
            componentId = target?.compid ?? 0;
            IsCurrent = () => target != null && stream != null && ReferenceEquals(link, MainV2.comPort) &&
                ReferenceEquals(stream, link.BaseStream) && stream.IsOpen && systemId == link.sysidcurrent &&
                componentId == link.compidcurrent && ReferenceEquals(target, link.MAV);

            var ordered = names.ToList();
            ordered.SortENABLE();
            Names = ordered.OrderBy(MAVLinkInterface.IsVehicleSystemIdParameter).ToList();
        }

        internal void Write(Func<string, double> requestedValue)
        {
            // Share the transport lease with page refreshes and the tuning editors.
            using (var lease = FmtPageParameterRefresh.TryBeginWrite())
            {
                if (lease == null || (link != null && (link.giveComport || link.IsParameterListLoading || link.IsLogDownloadActive)))
                {
                    errors.Add("連線正在處理其他通訊作業，尚未送出參數。");
                    return;
                }
                WritePending(requestedValue);
            }
        }

        private void WritePending(Func<string, double> requestedValue)
        {
            foreach (var name in Names)
            {
                var isId = MAVLinkInterface.IsVehicleSystemIdParameter(name);
                if (isId && errors.Count > 0)
                {
                    errors.Add(name + " 未送出，請先確認其他參數的寫入結果。");
                    break;
                }
                try
                {
                    if (!IsCurrent())
                    {
                        errors.Add("連線已中斷或目標已切換，已停止寫入。");
                        break;
                    }
                    var value = requestedValue(name);
                    // An explicitly staged edit requires a response even if a stale cache already matches.
                    if (!link.setParamCheckedAsync(systemId, componentId, name, value, true, IsCurrent).AwaitSync())
                    {
                        errors.Add(name + " 寫入失敗，目標的參數表中找不到此參數。");
                        continue;
                    }
                    // The transport validates a system-ID reply even when it comes from
                    // the new address. Ordinary replies update the original MAVState.
                    if (!isId)
                    {
                        var reply = target.param[name];
                        if (reply == null)
                            throw new InvalidOperationException("未取得飛控回傳值。");
                        // Value rounds REAL32 for display. Compare the actual wire value.
                        var floating = reply.TypeAP == MAVLink.MAV_PARAM_TYPE.REAL32;
                        if (floating ? reply.float_value != (float)value : reply.Value != value)
                        {
                            var actual = floating ? reply.float_value.ToString("R") : reply.Value.ToString("R");
                            errors.Add($"{name} 要求值 {value:R}，飛控回傳 {actual}。");
                            continue;
                        }
                    }
                    Confirmed.Add(name);
                    if (isId && value != systemId)
                    {
                        changedId = $"已確認 {name} = {value}，請重新連線並確認系統編號。";
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    errors.Add(name + " 的寫入已取消，請確認連線和目標機體。");
                    break;
                }
                catch (Exception ex)
                {
                    errors.Add(name + " 未能確認寫入：" + ex.Message);
                    FMT.FmtCrashDiagnostics.Record("Parameter write " + name, ex);
                }
            }
        }

        internal void ShowResult()
        {
            var remaining = Names.Count - Confirmed.Count;
            var text = $"已確認 {Confirmed.Count} 項參數。";
            if (changedId != null) text += "\r\n" + changedId;
            if (remaining > 0) text += $"\r\n已保留 {remaining} 項未確認的修改。";
            if (errors.Count > 0) text += "\r\n" + string.Join("\r\n", errors.Take(10));
            if (errors.Count > 10) text += $"\r\n另有 {errors.Count - 10} 項錯誤。";
            CustomMessageBox.Show(text, "參數寫入結果");
        }
    }
}
