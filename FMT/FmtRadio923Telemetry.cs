using System;

namespace MissionPlanner.FMT
{
    // Called only for packets already accepted by MAVLinkInterface (CRC checked).
    // RADIO_STATUS has no profile identifier. Require the matching R923 extension
    // before interpreting the vendor-specific RSSI scale or displaying the bar.
    internal sealed class FmtRadio923Telemetry
    {
        internal const int TimeoutMs = 3200;
        internal sealed class Row
        {
            public int Node, GroundRssi, AirRssi, Good, Total, GroundPa, AirPa;
            public bool RadioOk, Online, GroundAuto, AirAuto, AirFresh;
            public int GroundTx, GroundRetries, AirTx, AirRetries, AirEpoch;
            public double? GroundRate, AirRate;
        }

        internal sealed class Report
        {
            public long At;
            public int Epoch;
            public Row[] Nodes;
            public bool StandardPair;
            public int RxErrors, TxFree;
        }

        internal Report Last { get; private set; }
        private long standardAt;
        private int standardSeq = -1, rssi, remote, rxErrors, txFree;

        internal void Clear()
        {
            Last = null;
            standardSeq = -1;
        }

        private static int U16(byte[] data, int pos) => data[pos] | (data[pos + 1] << 8);

        private static double? Rate(int tx, int retries, int prevTx, int prevRetries)
        {
            int attempts = (tx - prevTx) & 0xffff;
            int resent = (retries - prevRetries) & 0xffff;
            // 60-byte half-duplex packets at 100 kbit/s, no more than 3.2s apart.
            if (attempts == 0 || attempts > 1000 || resent > attempts) return null;
            return resent * 100.0 / attempts;
        }

        internal void Accept(MAVLink.MAVLinkMessage m, long now)
        {
            if (m == null || m.sysid != 51 || m.compid != 68 || !m.ismavlink2 ||
                m.buffer.Length < m.payloadlength + 12) return;
            if (m.msgid == 109 && m.payloadlength == 9)
            {
                standardSeq = m.seq;
                standardAt = now;
                rxErrors = U16(m.buffer, 10);
                txFree = m.buffer[16];
                rssi = m.buffer[14];
                remote = m.buffer[15];
                return;
            }
            if (m.msgid != 385 || m.payloadlength < 11 || m.payloadlength > 133) return;
            // MAVLink 2 omits trailing zeros, including whole counter fields.
            byte[] p = new byte[133];
            Buffer.BlockCopy(m.buffer, 10, p, 0, m.payloadlength);
            int count = p[10];
            if (U16(p, 0) != 0xa923 || p[2] != 255 || p[3] != 190 ||
                p[5] != 'R' || p[6] != '9' || p[7] != '2' || p[8] != '3' ||
                p[9] != 1 || count < 1 || count > 4 || p[4] != 8 + count * 18 ||
                m.payloadlength > 5 + p[4]) return;

            var next = new Report { At = now, Epoch = U16(p, 11), Nodes = new Row[count] };
            var prev = Last;
            bool continuous = prev != null && prev.Epoch == next.Epoch && prev.Nodes.Length == count &&
                              now >= prev.At && now - prev.At <= TimeoutMs;
            int weakest = 0;
            for (int i = 0; i < count; i++)
            {
                int o = 13 + i * 18, flags = p[o + 1];
                if (p[o] != i + 1 || flags > 31 || p[o + 4] > p[o + 5] || p[o + 5] > 32 ||
                    p[o + 6] > 127 || p[o + 7] > 127) return;
                var row = new Row
                {
                    Node = i + 1, RadioOk = (flags & 1) != 0, Online = (flags & 3) == 3,
                    GroundAuto = (flags & 4) != 0, AirFresh = (flags & 11) == 11, AirAuto = (flags & 16) != 0,
                    GroundRssi = p[o + 2], AirRssi = p[o + 3], Good = p[o + 4], Total = p[o + 5],
                    GroundPa = p[o + 6], AirPa = p[o + 7], GroundTx = U16(p, o + 8),
                    GroundRetries = U16(p, o + 10), AirTx = U16(p, o + 12),
                    AirRetries = U16(p, o + 14), AirEpoch = U16(p, o + 16)
                };
                next.Nodes[i] = row;
                if (row.GroundRssi < next.Nodes[weakest].GroundRssi) weakest = i;
                if (!continuous || !row.Online) continue;
                var prior = prev.Nodes[i];
                if (!prior.Online || row.AirEpoch != prior.AirEpoch) continue;
                row.GroundRate = Rate(row.GroundTx, row.GroundRetries, prior.GroundTx, prior.GroundRetries);
                if (row.AirFresh && prior.AirFresh)
                    row.AirRate = Rate(row.AirTx, row.AirRetries, prior.AirTx, prior.AirRetries);
            }
            // On a multi-node network 109 represents just the weakest node.
            // If that message was lost, every row still has its own RSSI pair.
            var pair = next.Nodes[weakest];
            if (standardSeq >= 0 && m.seq == ((standardSeq + 1) & 255) && now >= standardAt &&
                now - standardAt <= 500 && pair.GroundRssi == rssi && pair.AirRssi == remote)
            {
                next.StandardPair = true;
                next.RxErrors = rxErrors;
                next.TxFree = txFree;
                pair.GroundRssi = rssi;
                pair.AirRssi = remote;
            }
            standardSeq = -1;
            Last = next;
        }
    }
}
