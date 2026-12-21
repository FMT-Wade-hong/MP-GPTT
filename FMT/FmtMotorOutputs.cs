using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MissionPlanner.Comms;

namespace MissionPlanner.FMT
{
    internal sealed class FmtMotorItem
    {
        internal int Order { get; set; }
        internal int Number { get; set; }
        internal string Rotation { get; set; } = "?";
        internal float X { get; set; }
        internal float Y { get; set; }
        internal bool HasPosition { get; set; }
        internal bool IsYawServo { get; set; }
        internal string DisplayName => IsYawServo ? "偏航舵機" : HasPosition ? $"馬達 {Number}" : $"測試 {Order}";
        internal string Position { get; set; } = "—";
        internal int[] Outputs { get; set; } = Array.Empty<int>();
        internal string OutputText => Outputs?.Length > 0 ? "Servo " + string.Join(", ", Outputs) : "—";
    }

    // A motor's A/B/... test order, its ArduPilot motor number, and its
    // configured SERVO output are independent. Only the last two map here.
    internal sealed class FmtMotorOutputs
    {
        private readonly MAVState vehicle;
        private readonly ICommsSerial stream;
        private readonly byte systemId, componentId;
        private readonly int testedMotor, observedMotor, testedChannel, observedChannel;
        internal string Summary { get; }

        // ArduPilot libraries/SRV_Channel/SRV_Channel.h, get_motor_function.
        private static int MotorFunction(int number)
        {
            if (number < 1 || number > 32) return -1;
            if (number <= 8) return 33 + number - 1;
            if (number <= 12) return 82 + number - 9;
            return 160 + number - 13;
        }

        private static string Parameter(int channel) => $"SERVO{channel}_FUNCTION";

        internal static int[] FindOutputs(MAVState vehicle, int motorNumber)
        {
            var function = MotorFunction(motorNumber);
            if (vehicle == null || function < 0) return Array.Empty<int>();
            var matches = new List<int>();
            for (var channel = 1; channel <= 32; channel++)
                if (vehicle.param[Parameter(channel)]?.Value == function)
                    matches.Add(channel);
            return matches.ToArray();
        }

        private static int UniqueChannel(MAVState vehicle, FmtMotorItem item)
        {
            var outputs = FindOutputs(vehicle, item.Number);
            if (outputs.Length != 1)
                throw new InvalidOperationException(outputs.Length == 0
                    ? $"找不到馬達 {item.Number} 的輸出，請先核對 SERVO 功能。"
                    : $"馬達 {item.Number} 對應多個輸出，請在舵機輸出頁核對。");
            if (item.Outputs == null || !outputs.SequenceEqual(item.Outputs))
                throw new InvalidOperationException("測試時的輸出已變更，請重新核對馬達。");
            return outputs[0];
        }

        internal static FmtMotorOutputs Plan(MAVState vehicle, FmtMotorItem tested, FmtMotorItem observed)
        {
            if (vehicle == null || tested == null || observed == null)
                throw new InvalidOperationException("缺少飛控或馬達資料。");
            if (tested.IsYawServo || observed.IsYawServo)
                throw new InvalidOperationException("偏航舵機不屬於旋轉馬達。請在舵機輸出頁核對其功能。");
            if (tested.Number == observed.Number)
                throw new InvalidOperationException("馬達位置相符，無需交換輸出。");
            return new FmtMotorOutputs(vehicle, tested, observed);
        }

        private FmtMotorOutputs(MAVState target, FmtMotorItem tested, FmtMotorItem observed)
        {
            // Snapshot only scalars so a UI refresh can't change a reviewed plan.
            vehicle = target;
            stream = target.parent?.BaseStream;
            systemId = target.sysid;
            componentId = target.compid;
            testedMotor = tested.Number;
            observedMotor = observed.Number;
            testedChannel = UniqueChannel(target, tested);
            observedChannel = UniqueChannel(target, observed);
            if (testedChannel == observedChannel)
                throw new InvalidOperationException("兩個馬達的輸出重疊，請重新核對參數。");
            Summary = $"{Parameter(testedChannel)}  {MotorFunction(testedMotor)} → {MotorFunction(observedMotor)}（馬達 {observedMotor}）\r\n" +
                      $"{Parameter(observedChannel)}  {MotorFunction(observedMotor)} → {MotorFunction(testedMotor)}（馬達 {testedMotor}）";
        }

        // During the two writes there is briefly a duplicate assignment. Verify
        // both expected channels, including absence of extra outputs, at each step.
        private void CheckMapping(int completed)
        {
            var first = FindOutputs(vehicle, testedMotor);
            var second = FindOutputs(vehicle, observedMotor);
            var matches = completed == 1
                ? first.Length == 0 && second.Length == 2 &&
                  second.Contains(testedChannel) && second.Contains(observedChannel)
                : first.Length == 1 && second.Length == 1 &&
                  first[0] == (completed == 0 ? testedChannel : observedChannel) &&
                  second[0] == (completed == 0 ? observedChannel : testedChannel);
            if (!matches) throw new InvalidOperationException("目前的馬達輸出與預期不同，請重新讀取 SERVO 功能。");
        }

        internal Task ApplyAsync(MAVLinkInterface link, Func<bool> current)
        {
            return WithLinkAsync(link, vehicle, current, async valid =>
            {
                if (!ReferenceEquals(link.BaseStream, stream) ||
                    systemId != link.sysidcurrent || componentId != link.compidcurrent)
                    throw new InvalidOperationException("連線已切換，請重新核對馬達。");
                var first = Parameter(testedChannel);
                var second = Parameter(observedChannel);
                CheckMapping(0);
                if (!vehicle.param_types.ContainsKey(first) || !vehicle.param_types.ContainsKey(second))
                    throw new InvalidOperationException("輸出參數型別不完整，請重新讀取參數。");
                var confirmed = 0;
                try
                {
                    await WriteCheckedAsync(link, vehicle, first, MotorFunction(observedMotor), valid).ConfigureAwait(false);
                    confirmed++;
                    CheckMapping(1);
                    await WriteCheckedAsync(link, vehicle, second, MotorFunction(testedMotor), valid).ConfigureAwait(false);
                    confirmed++;
                    CheckMapping(2);
                }
                catch (Exception ex)
                {
                    var progress = confirmed == 0 ? $"{first} 未確認，{second} 尚未送出。" :
                        confirmed == 1 ? $"{first} 已確認，{second} 未確認。" : "兩項曾收到相符回覆，但輸出已變更。";
                    throw new InvalidOperationException($"交換未完成。{progress}\r\n{ex.Message}\r\n請重新讀取並核對兩個輸出。", ex);
                }
            });
        }

        internal static Task WriteAsync(MAVLinkInterface link, MAVState vehicle, string name, float value, Func<bool> current)
            => WithLinkAsync(link, vehicle, current, valid => WriteCheckedAsync(link, vehicle, name, value, valid));

        private static async Task WithLinkAsync(MAVLinkInterface link, MAVState target, Func<bool> current,
            Func<Func<bool>, Task> write)
        {
            var wire = link?.BaseStream;
            if (wire == null || target == null || current == null)
                throw new InvalidOperationException("尚未連線飛控。");
            var system = target.sysid;
            var component = target.compid;
            var disconnected = 0;
            EventHandler closed = (s, e) => Interlocked.Exchange(ref disconnected, 1);
            // setParamCheckedAsync owns giveComport while receiving a reply.
            // Check that flag before each request, not from its retry callback.
            bool Valid() => Volatile.Read(ref disconnected) == 0 && ReferenceEquals(link, MainV2.comPort) &&
                ReferenceEquals(wire, link.BaseStream) && wire.IsOpen && ReferenceEquals(target, link.MAV) &&
                link.sysidcurrent == system && link.compidcurrent == component &&
                !link.ReadOnly && !link.logreadmode && !link.IsParameterListLoading && !link.IsLogDownloadActive &&
                current() && FmtRelayControlService.CanLocalStationTransmitControl;

            using (var lease = FmtPageParameterRefresh.TryBeginWrite())
            {
                if (lease == null || link.giveComport || link.IsParameterListLoading || link.IsLogDownloadActive)
                    throw new InvalidOperationException("其他通訊作業進行中，尚未送出參數。");
                link.CommsClose += closed;
                try
                {
                    if (link.ReadOnly) throw new InvalidOperationException("目前連線為唯讀，尚未送出參數。");
                    if (!Valid()) throw new InvalidOperationException("連線、機體或控制權已變更，尚未送出參數。");
                    await Task.Run(() => write(Valid)).ConfigureAwait(false);
                }
                finally { link.CommsClose -= closed; }
            }
        }

        private static async Task WriteCheckedAsync(MAVLinkInterface link, MAVState target, string name,
            float value, Func<bool> valid)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidOperationException("請輸入有效數值。");
            if (!valid() || link.giveComport)
                throw new InvalidOperationException($"通訊狀態已變更，未送出 {name}。");
            if (target.param[name] == null || !target.param_types.TryGetValue(name, out var type))
                throw new InvalidOperationException($"找不到 {name} 的完整參數資料。");
            // Force an actual PARAM_VALUE response from this system/component.
            if (!await link.setParamCheckedAsync(target.sysid, target.compid, name, value, true, valid).ConfigureAwait(false)
                || !valid())
                throw new InvalidOperationException($"無法確認 {name} 的寫入結果。");
            var reply = target.param[name];
            if (reply == null) throw new InvalidOperationException($"未取得 {name} 的回傳值。");
            if (reply.TypeAP != type)
                throw new InvalidOperationException($"{name} 的參數型別不符，預期 {type}，飛控回傳 {reply.TypeAP}。");
            var actual = reply.Type == MAVLink.MAV_PARAM_TYPE.REAL32 ? reply.float_value : (float)reply.Value;
            if (actual != value)
                throw new InvalidOperationException($"{name} 要求值 {value:R}，飛控回傳 {actual:R}。");
        }
    }
}
