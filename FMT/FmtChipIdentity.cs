using MissionPlanner.ArduPilot;
using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MissionPlanner.FMT
{
    // The radio can stay open while a replacement autopilot uses the same SYSID/COMPID.
    // Keep freshness information with the MAVState, without retaining closed ports.
    internal sealed class FmtChipIdentity
    {
        private static readonly ConditionalWeakTable<MAVState, FmtChipIdentity> States =
            new ConditionalWeakTable<MAVState, FmtChipIdentity>();

        internal static FmtChipIdentity For(MAVState target) => States.GetOrCreateValue(target);

        private string uid, serial, banner, oldSerial, oldBanner;
        private Version expired;
        private DateTime nextAttempt;
        private int attempts;
        internal DateTime IgnoreStatusThrough { get; private set; }
        internal string Banner => ReferenceEquals(banner, oldBanner) ? null : banner;
        internal string CurrentSerial(MAVState target) =>
            ReferenceEquals(target.SerialString, oldSerial) ? null : target.SerialString;

        internal void LostSignal(MAVState target)
        {
            // Old serial words must not serve as a fallback UID if the next controller
            // only sends a MAVLink 1 version reply with no hardware identifier.
            oldSerial = target.SerialString;
            oldBanner = target.VersionString;
            IgnoreStatusThrough = DateTime.Now;
            if (target.getPacketLast((uint)MAVLink.MAVLINK_MSG_ID.AUTOPILOT_VERSION) == null) return;
            expired = target.cs.version;
            attempts = 0;
            nextAttempt = DateTime.MinValue;
        }

        internal bool IsCurrent(MAVLinkInterface link, MAVState target)
        {
            // Each received AUTOPILOT_VERSION creates a new Version, including for equal numbers.
            if (expired == null || !ReferenceEquals(target.cs.version, expired))
            {
                expired = null;
                return true;
            }

            bool CanRequest() => !link.ReadOnly && !link.logreadmode && !link.giveComport &&
                !link.IsParameterListLoading && link.MAV == target && link.BaseStream?.IsOpen == true;
            if (DateTime.UtcNow >= nextAttempt && CanRequest())
            {
                int attempt = ++attempts;
                // After the initial three attempts, back off until a fresh version arrives.
                nextAttempt = DateTime.UtcNow.AddSeconds(attempt < 3 ? 2 : 30);
                var transport = link.BaseStream;
                var version = expired;
                Task.Run(() =>
                {
                    try
                    {
                        if (MainV2.comPort != link || link.BaseStream != transport ||
                            !ReferenceEquals(version, target.cs.version) || !CanRequest()) return;
                        if (attempt % 2 == 0)
                        {
                            // Some builds only support the newer message request.
                            link.sendPacket(new MAVLink.mavlink_command_long_t
                            {
                                target_system = target.sysid, target_component = target.compid,
                                command = (ushort)MAVLink.MAV_CMD.REQUEST_MESSAGE,
                                param1 = (float)MAVLink.MAVLINK_MSG_ID.AUTOPILOT_VERSION
                            }, target.sysid, target.compid);
                            return;
                        }
                        link.sendPacket(new MAVLink.mavlink_autopilot_version_request_t
                        {
                            target_system = target.sysid, target_component = target.compid
                        }, target.sysid, target.compid);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
                });
            }
            return false;
        }

        internal void Observe(MAVState target, string key)
        {
            if (key.Length != 0)
            {
                if (uid != null && uid != key)
                {
                    // A banner can arrive after the new UID. Do not cache the previous MCU under it.
                    oldSerial = serial;
                    oldBanner = banner;
                    IgnoreStatusThrough = DateTime.Now;
                }
                uid = key;
            }
            serial = target.SerialString;
            banner = target.VersionString;
        }

        internal static Firmwares FirmwareFamily(MAVState target)
        {
            if (target.apname == MAVLink.MAV_AUTOPILOT.GENERIC) return Firmwares.Other;
            var packet = target.getPacketLast((uint)MAVLink.MAVLINK_MSG_ID.HEARTBEAT);
            if (packet == null) return target.cs.firmware;
            var heartbeat = packet.ToStructure<MAVLink.mavlink_heartbeat_t>();
            if (heartbeat.autopilot == (byte)MAVLink.MAV_AUTOPILOT.PX4) return Firmwares.PX4;
            if (heartbeat.autopilot != (byte)MAVLink.MAV_AUTOPILOT.ARDUPILOTMEGA) return target.cs.firmware;
            // The normal connection code sets cs.firmware at first discovery only.
            switch ((MAVLink.MAV_TYPE)heartbeat.type)
            {
                case MAVLink.MAV_TYPE.FIXED_WING:
                case MAVLink.MAV_TYPE.FLAPPING_WING:
                case MAVLink.MAV_TYPE t when t >= MAVLink.MAV_TYPE.VTOL_DUOROTOR && t <= MAVLink.MAV_TYPE.VTOL_RESERVED5:
                    return Firmwares.ArduPlane;
                case MAVLink.MAV_TYPE.QUADROTOR:
                case MAVLink.MAV_TYPE.TRICOPTER:
                case MAVLink.MAV_TYPE.HEXAROTOR:
                case MAVLink.MAV_TYPE.OCTOROTOR:
                case MAVLink.MAV_TYPE.DODECAROTOR:
                case MAVLink.MAV_TYPE.COAXIAL:
                case MAVLink.MAV_TYPE.HELICOPTER:
                    return Firmwares.ArduCopter2;
                case MAVLink.MAV_TYPE.GROUND_ROVER:
                case MAVLink.MAV_TYPE.SURFACE_BOAT:
                    return Firmwares.ArduRover;
                case MAVLink.MAV_TYPE.SUBMARINE: return Firmwares.ArduSub;
                case MAVLink.MAV_TYPE.ANTENNA_TRACKER: return Firmwares.ArduTracker;
                default: return target.cs.firmware;
            }
        }
    }
}
