using System;
using System.Collections.Generic;
using System.Text;
using DroneCAN;
using KeyValue = DroneCAN.DroneCAN.uavcan_protocol_debug_KeyValue;

namespace MissionPlanner.ArduPilot
{
    /// <summary>Receives PCB3 fuel broadcasts on one vehicle or SLCAN connection.</summary>
    public sealed class Pcb3FuelTelemetry
    {
        private static readonly byte[] FuelKey = Encoding.ASCII.GetBytes("fuel_level_pct");
        private static readonly byte[] Signature = BitConverter.GetBytes(KeyValue.UAVCAN_PROTOCOL_DEBUG_KEYVALUE_DT_SIG);
        private static readonly TimeSpan SampleLifetime = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan TransferLifetime = TimeSpan.FromSeconds(2);
        private readonly object sync = new object();
        private readonly Dictionary<(byte bus, uint id), PartialTransfer> transfers =
            new Dictionary<(byte bus, uint id), PartialTransfer>();
        private readonly Dictionary<(byte bus, byte node), (DateTime time, float percent)> samples =
            new Dictionary<(byte bus, byte node), (DateTime time, float percent)>();
        private (byte bus, byte node) selected;
        private DateTime lastTime;

        // The exact classic-CAN key/value occupies 18 bytes, plus the transfer CRC.
        private sealed class PartialTransfer
        {
            public readonly byte[] Data = new byte[2 + sizeof(float) + FuelKey.Length];
            public int Count;
            public byte TransferId;
            public bool NextToggle;
            public DateTime Started;
        }

        public void Reset()
        {
            lock (sync)
            {
                transfers.Clear();
                samples.Clear();
                selected = default;
                lastTime = DateTime.MinValue;
            }
        }

        private void AdvanceClock(DateTime now)
        {
            if (now < lastTime)
                Reset();
            lastTime = now;
        }

        public float GetPercent(DateTime now)
        {
            return GetPercent(now, out _, out _);
        }

        internal float GetPercent(DateTime now, out byte bus, out byte node)
        {
            lock (sync)
            {
                AdvanceClock(now);
                if (samples.TryGetValue(selected, out var active) && now - active.time < SampleLifetime)
                {
                    (bus, node) = selected;
                    return active.percent;
                }

                var latest = DateTime.MinValue;
                var percent = float.NaN;
                foreach (var candidate in samples)
                {
                    if (candidate.Value.time <= latest || now - candidate.Value.time >= SampleLifetime)
                        continue;
                    selected = candidate.Key;
                    latest = candidate.Value.time;
                    percent = candidate.Value.percent;
                }
                (bus, node) = selected;
                return percent;
            }
        }

        public void AcceptKeyValue(byte bus, byte node, KeyValue value, DateTime now)
        {
            if (node == 0 || node > 127 || value?.key == null ||
                value.key_len != FuelKey.Length || value.key.Length < FuelKey.Length)
                return;
            for (int i = 0; i < FuelKey.Length; i++)
                if (value.key[i] != FuelKey[i])
                    return;

            lock (sync)
            {
                AdvanceClock(now);
                if (value.value >= 0 && value.value <= 100)
                {
                    samples[(bus, node)] = (now, value.value);
                    if (!samples.TryGetValue(selected, out var active) || now - active.time >= SampleLifetime)
                        selected = (bus, node);
                }
                else
                    samples.Remove((bus, node));
            }
        }

        internal void AcceptFrame(byte bus, uint id, bool fd, int length, byte[] data, DateTime now)
        {
            // Accept the raw 29-bit identifier or the SocketCAN extended-ID flag, never RTR/error frames.
            id &= 0x7fffffff;
            byte node = (byte)(id & 0x7f);
            if ((id & 0x60000080) != 0 || node == 0 ||
                ((id >> 8) & 0xffff) != KeyValue.UAVCAN_PROTOCOL_DEBUG_KEYVALUE_DT_ID ||
                data == null || length < 2 || length > data.Length || length > (fd ? 64 : 8))
                return;

            byte tail = data[length - 1];
            bool start = (tail & 0x80) != 0;
            bool end = (tail & 0x40) != 0;
            bool toggle = (tail & 0x20) != 0;
            byte transferId = (byte)(tail & 0x1f);
            int count = length - 1;
            lock (sync)
            {
                AdvanceClock(now);
                if (fd)
                {
                    // KeyValue fits in a single CAN FD frame. Its explicit key length permits DLC padding.
                    if (!start || !end || toggle || count < sizeof(float) + 1 + FuelKey.Length)
                        return;
                    var bytes = new byte[count];
                    Array.Copy(data, bytes, count);
                    AcceptKeyValue(bus, node, KeyValue.ByteArrayToDroneCANMsg(bytes, 0, true), now);
                    return;
                }

                var source = (bus, id);
                if (start)
                {
                    transfers.Remove(source);
                    if (toggle || end || length != 8)
                        return;
                    transfers[source] = new PartialTransfer { Started = now, TransferId = transferId };
                }
                if (!transfers.TryGetValue(source, out var transfer) || transfer.TransferId != transferId)
                    return;
                if (toggle != transfer.NextToggle || now - transfer.Started >= TransferLifetime ||
                    (!end && length != 8) || transfer.Count + count > transfer.Data.Length)
                {
                    transfers.Remove(source);
                    return;
                }
                Array.Copy(data, 0, transfer.Data, transfer.Count, count);
                transfer.Count += count;
                transfer.NextToggle = !toggle;
                if (!end)
                    return;
                transfers.Remove(source);
                if (transfer.Count != transfer.Data.Length)
                    return;
                var crc = new TransferCRC();
                crc.add(Signature, Signature.Length);
                for (int i = 2; i < transfer.Count; i++)
                    crc.add(transfer.Data[i]);
                if (crc.get() == BitConverter.ToUInt16(transfer.Data, 0))
                    AcceptKeyValue(bus, node, KeyValue.ByteArrayToDroneCANMsg(transfer.Data, 2), now);
            }
        }
    }
}
