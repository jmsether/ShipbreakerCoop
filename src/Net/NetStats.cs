using System;
using System.Globalization;
using System.Text;

namespace ShipbreakerCoop
{
    /// <summary>
    /// Traffic counters: bytes and packets per message type, for what was sent, what was received and what
    /// Steam refused to send. Engine-free (no Unity, BepInEx or Steam types), so tests/CoreTests runs it
    /// without the game.
    ///
    /// Rail: every input is accepted and corrected. Any byte is a valid type, a negative length counts as an
    /// empty packet, a lane outside the three is clamped to the nearest one, and a window that is not a
    /// positive number of seconds is treated as a very short one. Count never throws and never allocates, so
    /// the send and receive paths call it unguarded.
    /// </summary>
    internal static class NetStats
    {
        public const int Sent = 0;
        public const int Received = 1;
        public const int Refused = 2;

        private const int kLanes = 3;
        private const int kTypes = 256;
        private static readonly string[] kLaneNames = { "sent", "received", "refused" };
        private static readonly long[] sBytes = new long[kLanes * kTypes];
        private static readonly long[] sPackets = new long[kLanes * kTypes];

        public static void Count(int lane, byte type, int bytes)
        {
            int i = Math.Min(Math.Max(lane, 0), kLanes - 1) * kTypes + type;
            sBytes[i] += Math.Max(bytes, 0);
            sPackets[i]++;
        }

        /// <summary>
        /// One line describing the window since the last call, as rates per second: a total per lane, then each
        /// message type with traffic, biggest first. A lane with no traffic reads "sent 0"; the refused lane is
        /// left out unless something was refused. The counters start again from zero.
        /// </summary>
        public static string Flush(double seconds, Func<byte, string> nameOf)
        {
            double window = seconds > 0.001 ? seconds : 0.001; // also true for NaN
            var sb = new StringBuilder(256);
            var order = new int[kTypes];
            for (int lane = 0; lane < kLanes; lane++)
            {
                int first = lane * kTypes;
                long bytes = 0;
                long packets = 0;
                int used = 0;
                for (int t = 0; t < kTypes; t++)
                {
                    if (sPackets[first + t] == 0)
                    {
                        continue;
                    }
                    bytes += sBytes[first + t];
                    packets += sPackets[first + t];
                    order[used++] = t;
                }
                if (used == 0 && lane == Refused)
                {
                    continue;
                }
                if (sb.Length > 0)
                {
                    sb.Append(" | ");
                }
                sb.Append(kLaneNames[lane]);
                if (used == 0)
                {
                    sb.Append(" 0");
                    continue;
                }
                AppendRates(sb, bytes, packets, window, " pkt/s");
                Array.Sort(order, 0, used, new BiggestFirst(first));
                for (int k = 0; k < used; k++)
                {
                    int t = order[k];
                    sb.Append(k == 0 ? " (" : ", ").Append(NameOf(nameOf, (byte)t));
                    AppendRates(sb, sBytes[first + t], sPackets[first + t], window, "/s");
                }
                sb.Append(')');
            }
            Reset();
            return sb.ToString();
        }

        /// <summary>Throws the current window away and starts again from zero.</summary>
        public static void Reset()
        {
            Array.Clear(sBytes, 0, sBytes.Length);
            Array.Clear(sPackets, 0, sPackets.Length);
        }

        private static void AppendRates(StringBuilder sb, long bytes, long packets, double window, string packetUnit)
        {
            sb.Append(' ').Append((bytes / 1024.0 / window).ToString("0.00", CultureInfo.InvariantCulture)).Append(" KB/s ")
              .Append((packets / window).ToString("0.0", CultureInfo.InvariantCulture)).Append(packetUnit);
        }

        private static string NameOf(Func<byte, string> nameOf, byte type)
        {
            try
            {
                string name = nameOf?.Invoke(type);
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }
            }
            catch (Exception)
            {
                // A broken name lookup must not cost the whole stats line; the number says enough.
            }
            return "#" + type.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Orders message types by bytes, most first; equal bytes by type, so the line is deterministic.</summary>
        private sealed class BiggestFirst : System.Collections.Generic.IComparer<int>
        {
            private readonly int mFirst;

            public BiggestFirst(int first)
            {
                mFirst = first;
            }

            public int Compare(int a, int b)
            {
                int byBytes = sBytes[mFirst + b].CompareTo(sBytes[mFirst + a]);
                return byBytes != 0 ? byBytes : a.CompareTo(b);
            }
        }
    }
}
