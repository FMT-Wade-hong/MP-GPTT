using System;
using System.Collections.Generic;
using System.Linq;
using MissionPlanner.ArduPilot;
using MissionPlanner.Comms;

namespace MissionPlanner.FMT
{
    internal static class FmtFirmwarePort
    {
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal static List<DeviceInfo> Candidates(IEnumerable<DeviceInfo> ports)
        {
            // SetupAPI can enumerate the same port once as USB and once as COM.
            return ports.Where(p => !string.IsNullOrWhiteSpace(p.name))
                .GroupBy(p => p.name, Names)
                .Where(group => !group.Any(p => IsSlcan(p.description) || IsSlcan(p.board)))
                .Select(group => group.OrderByDescending(p => !string.IsNullOrEmpty(p.usbLocation))
                    .ThenByDescending(p => !string.IsNullOrWhiteSpace(p.board))
                    .ThenByDescending(p => !string.IsNullOrWhiteSpace(p.hardwareid)).First())
                .ToList();
        }

        private static bool IsSlcan(string value)
        {
            return value?.IndexOf("SLCAN", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static DeviceInfo? Preferred(List<DeviceInfo> ports, string selected)
        {
            foreach (var port in ports)
                if (Names.Equals(port.name, selected?.Trim()))
                    return port;
            if (ports.Count == 1 && !SerialPort.IsWindowsComPort(selected?.Trim()))
                return ports[0];
            return null;
        }

        internal static string Resolve(DeviceInfo target, IEnumerable<DeviceInfo> ports)
        {
            var candidates = Candidates(ports);
            if (string.IsNullOrEmpty(target.usbLocation))
                return candidates.FirstOrDefault(p => Names.Equals(p.name, target.name)).name;

            // A reboot can change the COM number, VID/PID and product string together.
            // Never follow the previous COM number to a different USB socket.
            var sameSocket = candidates.Where(p => Names.Equals(p.usbLocation, target.usbLocation)).ToList();
            if (sameSocket.Count == 1)
                return sameSocket[0].name;
            return Preferred(sameSocket, target.name)?.name;
        }

        internal static string CurrentName(DeviceInfo target)
        {
            if (!string.IsNullOrEmpty(target.usbLocation))
                return Resolve(target, Win32DeviceMgmt.GetAllCOMPorts());
            return SerialPort.GetPortNames().FirstOrDefault(name => Names.Equals(name, target.name));
        }

        internal static long? IdentifyBootloader(string port)
        {
            using (var uploader = new px4uploader.Uploader(port, 115200))
            {
                uploader.identify();
                return uploader.board_type > 0 ? (long?)uploader.board_type : null;
            }
        }
    }
}
