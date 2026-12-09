using System;
using System.Windows.Forms;
using MissionPlanner.Comms;
using DroneCanKeyValue = DroneCAN.DroneCAN.uavcan_protocol_debug_KeyValue;

namespace MissionPlanner.FMT
{
    internal sealed class FmtFuelCanForwarding : IDisposable
    {
        private const int Automatic = -1;
        private readonly Timer timer = new Timer { Interval = 1000 };
        private readonly ToolStripMenuItem[] modes = new ToolStripMenuItem[4];
        private readonly ToolStripMenuItem status = new ToolStripMenuItem("等待飛控連線") { Enabled = false };
        private int mode = Automatic;
        private bool pageActive;
        private bool toolActive;
        private MAVLinkInterface port;
        private MAVState vehicle;
        private ICommsSerial stream;
        private byte activeBus;
        private int triedBuses;
        private DateTime probeStarted, probeUntil, retryAt, nextRenew;

        internal FmtFuelCanForwarding(ContextMenuStrip hudMenu)
        {
            var menu = new ToolStripMenuItem("油量遙測（DroneCAN）");
            hudMenu.Items.Add(menu);
            var labels = new[] { "自動搜尋 CAN", "僅接收現有遙測", "從 CAN1 接收", "從 CAN2 接收" };
            for (int i = 0; i < labels.Length; i++)
            {
                int selected = i - 1;
                modes[i] = new ToolStripMenuItem(labels[i], null, (s, e) => SelectMode(selected));
                menu.DropDownItems.Add(modes[i]);
            }
            menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add(status);
            modes[0].Checked = true;
            timer.Tick += (s, e) => Tick(DateTime.UtcNow);
        }

        internal void Activate()
        {
            pageActive = true;
            timer.Start();
        }

        internal void SetToolActive(bool active)
        {
            toolActive = active;
            if (active)
            {
                Release();
                status.Text = "DroneCAN 工具使用中";
            }
            RestartSearch();
        }

        private void SelectMode(int selected)
        {
            if (mode == selected) return;
            Release();
            modes[mode + 1].Checked = false;
            mode = selected;
            modes[mode + 1].Checked = true;
            RestartSearch();
            Tick(DateTime.UtcNow);
        }

        private void RestartSearch()
        {
            triedBuses = 0;
            retryAt = DateTime.MinValue;
        }

        internal void Tick(DateTime now)
        {
            if (!pageActive || toolActive) return;
            try
            {
                Update(now);
            }
            catch (Exception ex)
            {
                Release();
                retryAt = now.AddSeconds(12);
                status.Text = "轉送失敗：" + ex.Message;
                log4net.LogManager.GetLogger(typeof(FmtFuelCanForwarding)).Warn("Fuel CAN forwarding", ex);
            }
        }

        private void Update(DateTime now)
        {
            var link = MainV2.comPort;
            var transport = link?.BaseStream;
            var target = transport?.IsOpen == true || link?.logreadmode == true ? link.MAV : null;
            if (!ReferenceEquals(port, link) || !ReferenceEquals(vehicle, target) || !ReferenceEquals(stream, transport))
            {
                Release();
                port = link;
                vehicle = target;
                stream = transport;
                RestartSearch();
            }

            string unavailable = UnavailableReason(target, link);
            byte bus = 0, node = 0;
            float percent = float.NaN;
            bool fresh = target != null && target.cs.TryGetFuelSource(out bus, out node, out percent);
            string reading = fresh ? $"已接收 CAN{bus + 1}，節點 {node}，油量 {percent:0.#}%" : null;
            if (unavailable != null)
            {
                Release();
                status.Text = reading ?? unavailable;
                return;
            }

            if (link.giveComport)
            {
                status.Text = reading ?? "等待遙測連線釋放";
                return;
            }
            if (mode == Automatic && fresh)
            {
                // A different owner may already be delivering fuel; leave its shared forwarder alone.
                if (activeBus != bus + 1)
                {
                    activeBus = 0;
                    RestartSearch();
                    status.Text = reading;
                    return;
                }
                probeUntil = now.AddSeconds(6);
            }
            if (mode == Automatic && activeBus == 0 && RecentCanFrame(target, now))
            {
                status.Text = "已收到 CAN 轉送，等待油量。請確認 PCB3 油量模式與空／滿校正";
                return;
            }
            if (now < retryAt)
            {
                status.Text = $"尚未收到油量，{Math.Ceiling((retryAt - now).TotalSeconds):0} 秒後重試";
                return;
            }
            if (mode == Automatic && activeBus != 0 && now >= probeUntil)
                Release();
            if (activeBus == 0)
            {
                byte next = mode == Automatic ? NextBus(target, triedBuses) : (byte)mode;
                if (next == 0)
                {
                    status.Text = triedBuses == 0 ? "飛控參數未啟用 DroneCAN" : "本輪搜尋完成，尚未收到有效油量";
                    triedBuses = 0;
                    retryAt = now.AddSeconds(12);
                    return;
                }
                activeBus = next;
                triedBuses |= 1 << next;
                probeStarted = now;
                probeUntil = now.AddSeconds(6);
                nextRenew = DateTime.MinValue;
            }
            if (now >= nextRenew)
            {
                // This filter selects the data type on every node. Set it before requesting raw CAN traffic.
                port.sendPacket(CreateFilter(target.sysid, target.compid, activeBus, true), target.sysid, target.compid);
                port.sendPacket(CreateForward(target.sysid, target.compid, activeBus), target.sysid, target.compid);
                nextRenew = now.AddSeconds(2);
            }
            status.Text = reading ?? WaitingForFuel(now);
        }

        private string UnavailableReason(MAVState target, MAVLinkInterface link)
        {
            if (target == null) return "等待飛控連線";
            if (link.logreadmode) return "日誌回放中";
            if (mode == 0) return "被動接收中";
            if (link.ReadOnly) return "連線為唯讀";
            if (!target.mavlinkv2) return "等待 MAVLink 2 連線";
            if (target.apname != MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA || target.sysid == 0) return "等待 ArduPilot 飛控心跳";
            return null;
        }

        private string WaitingForFuel(DateTime now)
        {
            var reply = vehicle.getPacketLast((uint)MAVLink.MAVLINK_MSG_ID.COMMAND_ACK);
            if (reply != null && reply.rxtime >= probeStarted)
            {
                var ack = reply.ToStructure<MAVLink.mavlink_command_ack_t>();
                if (ack.command == (ushort)MAVLink.MAV_CMD.CAN_FORWARD &&
                    ack.target_system == MAVLinkInterface.gcssysid &&
                    ack.target_component == (byte)MAVLink.MAV_COMPONENT.MAV_COMP_ID_MISSIONPLANNER &&
                    ack.result != (byte)MAVLink.MAV_RESULT.ACCEPTED && ack.result != (byte)MAVLink.MAV_RESULT.IN_PROGRESS)
                    return $"CAN{activeBus} 轉送未成功。飛控回覆 {(MAVLink.MAV_RESULT)ack.result}";
            }
            string action = RecentCanFrame(vehicle, now) ? "收到 CAN 封包" : $"已要求 CAN{activeBus}";
            return action + "，等待油量。請確認 PCB3 油量模式與空／滿校正";
        }

        private static bool RecentCanFrame(MAVState target, DateTime now)
        {
            var last = target.getPacketLast((uint)MAVLink.MAVLINK_MSG_ID.CAN_FRAME)?.rxtime ?? DateTime.MinValue;
            var lastFd = target.getPacketLast((uint)MAVLink.MAVLINK_MSG_ID.CANFD_FRAME)?.rxtime ?? DateTime.MinValue;
            var latest = last > lastFd ? last : lastFd;
            return latest <= now && now - latest < TimeSpan.FromSeconds(3);
        }

        private static byte NextBus(MAVState target, int tried)
        {
            byte unknown = 0;
            var parameters = target.param;
            for (byte bus = 1; bus <= 2; bus++)
            {
                if ((tried & (1 << bus)) != 0) continue;
                var driver = parameters[$"CAN_P{bus}_DRIVER"];
                if (driver != null && driver.Value <= 0) continue;
                var protocol = driver == null ? null : parameters[$"CAN_D{(int)driver.Value}_PROTOCOL"];
                if (protocol != null)
                {
                    if (protocol.Value == 1) return bus;
                    continue;
                }
                // When parameters are missing or still downloading, try the physical ports in order.
                if (unknown == 0) unknown = bus;
            }
            return unknown;
        }

        private void Release()
        {
            if (activeBus == 0) return;
            try
            {
                if (ReferenceEquals(stream, port.BaseStream) && stream.IsOpen && !port.logreadmode &&
                    !port.ReadOnly && !port.giveComport && port.MAVlist.Contains(vehicle.sysid, vehicle.compid) &&
                    ReferenceEquals(port.MAVlist[vehicle.sysid, vehicle.compid], vehicle))
                {
                    port.sendPacket(CreateForward(vehicle.sysid, vehicle.compid, 0), vehicle.sysid, vehicle.compid);
                    port.sendPacket(CreateFilter(vehicle.sysid, vehicle.compid, activeBus, false), vehicle.sysid, vehicle.compid);
                }
            }
            catch (Exception ex)
            {
                log4net.LogManager.GetLogger(typeof(FmtFuelCanForwarding)).Warn("Could not release fuel CAN forwarding", ex);
            }
            activeBus = 0;
        }

        internal void Stop()
        {
            pageActive = false;
            timer.Stop();
            Release();
            vehicle = null;
            stream = null;
            port = null;
            RestartSearch();
        }

        internal static MAVLink.mavlink_can_filter_modify_t CreateFilter(byte sysid, byte compid, byte bus, bool active)
        {
            var ids = new ushort[16];
            if (active) ids[0] = DroneCanKeyValue.UAVCAN_PROTOCOL_DEBUG_KEYVALUE_DT_ID;
            return new MAVLink.mavlink_can_filter_modify_t(ids, sysid, compid, bus,
                (byte)MAVLink.CAN_FILTER_OP.CAN_FILTER_REPLACE, (byte)(active ? 1 : 0));
        }

        internal static MAVLink.mavlink_command_long_t CreateForward(byte sysid, byte compid, byte bus)
        {
            return new MAVLink.mavlink_command_long_t
            {
                target_system = sysid,
                target_component = compid,
                command = (ushort)MAVLink.MAV_CMD.CAN_FORWARD,
                param1 = bus
            };
        }

        public void Dispose()
        {
            Stop();
            timer.Dispose();
        }
    }
}
