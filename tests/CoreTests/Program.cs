using System;
using System.Globalization;

namespace ShipbreakerCoop.Tests
{
    /// <summary>Checks for the engine-free parts of the mod. Exit code = number of failed checks.</summary>
    internal static class Program
    {
        private static int sChecks;
        private static int sFailed;

        private static void Check(bool ok, string what)
        {
            sChecks++;
            if (!ok)
            {
                sFailed++;
                Console.WriteLine("FAIL  " + what);
            }
        }

        private static void Same(string expected, string actual, string what)
        {
            Check(expected == actual, what + "\n      expected: " + expected + "\n      actual:   " + actual);
        }

        private static int Main()
        {
            NetStatsTests();
            Console.WriteLine(sFailed == 0 ? "ALL OK (" + sChecks + " checks)" : sFailed + " of " + sChecks + " checks FAILED");
            return sFailed;
        }

        private static string Name(byte type)
        {
            return type == 40 ? "Poses" : type == 10 ? "PlayerState" : "T" + type;
        }

        private static void NetStatsTests()
        {
            NetStats.Flush(1, Name); // start from a clean window whatever ran before

            Same("sent 0 | received 0", NetStats.Flush(30, Name), "an empty window reports zero both ways and no refused section");

            // 300 x 1105 B = 331500 B and 60 x 44 B = 2640 B sent, 600 x 44 B = 26400 B received, over 30 s.
            for (int i = 0; i < 300; i++) NetStats.Count(NetStats.Sent, 40, 1105);
            for (int i = 0; i < 60; i++) NetStats.Count(NetStats.Sent, 10, 44);
            for (int i = 0; i < 600; i++) NetStats.Count(NetStats.Received, 10, 44);
            Same("sent 10.88 KB/s 12.0 pkt/s (Poses 10.79 KB/s 10.0/s, PlayerState 0.09 KB/s 2.0/s) | received 0.86 KB/s 20.0 pkt/s (PlayerState 0.86 KB/s 20.0/s)",
                NetStats.Flush(30, Name), "rates are per second over the window, per type, biggest first");

            Same("sent 0 | received 0", NetStats.Flush(30, Name), "flushing resets the counters");

            // What Steam refused to send is reported on its own, and only when there was any.
            NetStats.Count(NetStats.Refused, 22, 196000);
            NetStats.Count(NetStats.Refused, 22, 196000);
            Same("sent 0 | received 0 | refused 38.28 KB/s 0.2 pkt/s (T22 38.28 KB/s 0.2/s)", NetStats.Flush(10, Name), "refused sends get their own section");

            // Types with equal bytes come out in type order, so the line is deterministic.
            NetStats.Count(NetStats.Sent, 7, 1024);
            NetStats.Count(NetStats.Sent, 3, 1024);
            NetStats.Count(NetStats.Sent, 5, 2048);
            Same("sent 4.00 KB/s 3.0 pkt/s (T5 2.00 KB/s 1.0/s, T3 1.00 KB/s 1.0/s, T7 1.00 KB/s 1.0/s) | received 0", NetStats.Flush(1, Name), "ties are ordered by type");

            // Worst-case inputs are corrected, never thrown on: a negative length counts as an empty packet,
            // a lane outside the three is clamped to the nearest one.
            NetStats.Count(NetStats.Sent, 255, -500);
            NetStats.Count(-9, 0, 1024);
            NetStats.Count(99, 0, 1024);
            Same("sent 1.00 KB/s 2.0 pkt/s (T0 1.00 KB/s 1.0/s, T255 0.00 KB/s 1.0/s) | received 0 | refused 1.00 KB/s 1.0 pkt/s (T0 1.00 KB/s 1.0/s)",
                NetStats.Flush(1, Name), "negative lengths and out-of-range lanes are corrected");

            // A window of zero, negative or NaN seconds still gives finite numbers.
            foreach (double bad in new[] { 0.0, -5.0, double.NaN })
            {
                NetStats.Count(NetStats.Sent, 40, 100);
                string line = NetStats.Flush(bad, Name);
                Check(line.StartsWith("sent ") && !line.Contains("NaN") && !line.Contains("Infinity") && !line.Contains("∞"), "a " + bad + " s window gives finite numbers: " + line);
            }

            // A missing or failing name lookup falls back to the type number.
            NetStats.Count(NetStats.Sent, 40, 1024);
            Same("sent 1.00 KB/s 1.0 pkt/s (#40 1.00 KB/s 1.0/s) | received 0", NetStats.Flush(1, null), "no name lookup: type number");
            NetStats.Count(NetStats.Sent, 40, 1024);
            Same("sent 1.00 KB/s 1.0 pkt/s (#40 1.00 KB/s 1.0/s) | received 0", NetStats.Flush(1, t => throw new InvalidOperationException("boom")), "failing name lookup: type number");
            NetStats.Count(NetStats.Sent, 40, 1024);
            Same("sent 1.00 KB/s 1.0 pkt/s (#40 1.00 KB/s 1.0/s) | received 0", NetStats.Flush(1, t => ""), "empty name: type number");

            // The log line looks the same on a PC that writes decimals with a comma.
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                NetStats.Count(NetStats.Sent, 40, 1536);
                Same("sent 1.50 KB/s 1.0 pkt/s (Poses 1.50 KB/s 1.0/s) | received 0", NetStats.Flush(1, Name), "numbers do not depend on the PC's language");
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }

            // Reset throws the current window away without reporting it.
            NetStats.Count(NetStats.Sent, 40, 5000);
            NetStats.Count(NetStats.Refused, 40, 5000);
            NetStats.Reset();
            Same("sent 0 | received 0", NetStats.Flush(1, Name), "reset discards the window");

            // Totals do not overflow on a long, busy window: 3 million packets of 1105 B.
            for (int i = 0; i < 3000000; i++) NetStats.Count(NetStats.Sent, 40, 1105);
            Same("sent 3237.30 KB/s 3000.0 pkt/s (Poses 3237.30 KB/s 3000.0/s) | received 0", NetStats.Flush(1000, Name), "large totals do not overflow");
        }
    }
}
