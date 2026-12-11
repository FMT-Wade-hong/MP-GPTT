using System;
using System.Collections.Generic;
using MissionPlanner.Comms;

namespace MissionPlanner
{
    // Only tools that own a port and can safely relinquish it opt in. These callbacks
    // run on the UI thread, before the connection dialog starts its background worker.
    internal static class FmtSerialPortHandoff
    {
        private static readonly Dictionary<string, Action> Owners =
            new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase);

        internal static void Register(string portName, Action release)
        {
            lock (Owners) Owners[portName.Trim()] = release;
        }

        internal static void Unregister(string portName, Action release)
        {
            lock (Owners)
            {
                if (Owners.TryGetValue(portName.Trim(), out var registered) && registered == release)
                    Owners.Remove(portName.Trim());
            }
        }

        internal static void Release(string portName)
        {
            Action release;
            lock (Owners) Owners.TryGetValue(portName.Trim(), out release);
            release?.Invoke();
        }

        internal static void Prepare(string portName, IEnumerable<MAVLinkInterface> links)
        {
            if (!SerialPort.IsWindowsComPort(portName)) return;
            foreach (var link in links)
            {
                var port = link?.BaseStream as SerialPort;
                if (port != null && string.Equals(port.PortName, portName, StringComparison.OrdinalIgnoreCase) &&
                    port.IsOpen)
                    throw new InvalidOperationException(portName + " 已有 FMTPlanner 遙測連線，請切換至該連線或先中斷。");
            }

            CommsSerialScan.CancelPort(portName);
            Release(portName);
        }

        internal static void Disconnect(MAVLinkInterface link)
        {
            // A removed USB device can throw while lowering DTR. Close must still run.
            try
            {
                if (link.BaseStream != null) link.BaseStream.DtrEnable = false;
            }
            finally { link.Close(); }
        }
    }
}
