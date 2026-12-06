using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ShipbreakerCoop.Tests
{
    /// <summary>Checks for the engine-free parts of the mod. Exit code = number of failed checks.</summary>
    internal static partial class Program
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
            ContactClaimTests();
            SameIdsTests();
            SalvageTotalsTests();
            ReplyTimerTests();
            LogTextTests();
            AvatarTests();
            FigureTests();
            PeerVersionTests();
            UpdateTests();
            SessionTests();
            Console.WriteLine(sFailed == 0 ? "ALL OK (" + sChecks + " checks)" : sFailed + " of " + sChecks + " checks FAILED");
            return sFailed;
        }

        private static KeyValuePair<string, string> Player(string name, string version)
        {
            return new KeyValuePair<string, string>(name, version);
        }

        /// <summary>Writes a string the way the mod's messages carry one: a 16-bit length, then UTF-8.</summary>
        private static void WriteStr(BinaryWriter w, string s)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(s);
            w.Write((ushort)bytes.Length);
            w.Write(bytes);
        }

        private static string ReadStr(BinaryReader r)
        {
            return Encoding.UTF8.GetString(r.ReadBytes(r.ReadUInt16()));
        }

        private static string ReadVersion(params byte[] tail)
        {
            using (var r = new BinaryReader(new MemoryStream(tail)))
            {
                return PeerVersion.TryRead(r);
            }
        }

        /// <summary>The mod version at the end of the join messages, and the reminder when two players' versions differ.</summary>
        private static void PeerVersionTests()
        {
            // A version is digits and dots. Anything else counts as unknown, which is "" and never an error.
            Same("0.5.7", PeerVersion.Clean("0.5.7"), "a plain version is kept");
            Same("0.5.4.1", PeerVersion.Clean("  0.5.4.1 "), "spaces around a version are dropped");
            Same("", PeerVersion.Clean(null), "no version is unknown");
            Same("", PeerVersion.Clean(""), "an empty version is unknown");
            Same("", PeerVersion.Clean("..."), "dots alone are not a version");
            Same("", PeerVersion.Clean("0.5.7-beta"), "letters make a version unknown");
            Same("", PeerVersion.Clean("0.5\n7"), "a line break makes a version unknown");
            Same("", PeerVersion.Clean("０.５"), "digits from other scripts are not accepted");
            Same("", PeerVersion.Clean("1.2.3.4.5.6.7.8.9.10.11"), "an over-long version is unknown");
            Same("", PeerVersion.Clean("123456789012345678901"), "twenty-one characters are one too many");
            Same("12345678901234567890", PeerVersion.Clean("12345678901234567890"), "twenty characters still fit");

            // On the wire it is the last field of Hello and Welcome: a 16-bit length, then the text.
            Same("0.5.7", ReadVersion(5, 0, (byte)'0', (byte)'.', (byte)'5', (byte)'.', (byte)'7'), "a version is read from its bytes");
            Same("", ReadVersion(), "a message from 0.5.6 or older has no version: unknown");
            Same("", ReadVersion(5), "half a length is unknown");
            Same("", ReadVersion(0, 0), "an empty version field is unknown");
            Same("", ReadVersion(200, 0, (byte)'0', (byte)'.', (byte)'5'), "a length that runs past the message is unknown");
            Same("", ReadVersion(3, 0, 0xFF, 0xFE, 0xFD), "bytes that are not text are unknown");
            Same("", ReadVersion(255, 255), "the largest length with nothing behind it is unknown");
            Same("", ReadVersion(9, 0, (byte)'0', (byte)'.', (byte)'5'), "a short length that still runs past the message is unknown, not the part that is there");
            Same("", PeerVersion.TryRead(null), "no message at all is unknown, not an error");
            var closed = new BinaryReader(new MemoryStream(new byte[] { 5, 0, 48, 46, 53, 46, 55 }));
            closed.Dispose();
            Same("", PeerVersion.TryRead(closed), "a message that can no longer be read is unknown, not an error");

            // The layout of a Hello with the version added as its last field (the test writes it itself; the mod's
            // own writer is not engine-free): a reader of the first three fields is unaffected, a newer one reads the fourth.
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(6);
                WriteStr(w, "1.3.0");
                WriteStr(w, "Bob");
                WriteStr(w, "0.5.7");
            }
            using (var r = new BinaryReader(new MemoryStream(ms.ToArray())))
            {
                Check(r.ReadInt32() == 6 && ReadStr(r) == "1.3.0" && ReadStr(r) == "Bob", "a field added at the end leaves the first three readable as before");
                Same("0.5.7", PeerVersion.TryRead(r), "the version is read right after the first three fields");
            }
            using (var r = new BinaryReader(new MemoryStream(ms.ToArray(), 0, (int)ms.Length - 7)))
            {
                Check(r.ReadInt32() == 6 && ReadStr(r) == "1.3.0" && ReadStr(r) == "Bob", "the same message without the last field reads the same way");
                Same("", PeerVersion.TryRead(r), "and its missing version is unknown");
            }

            // The reminder only says that versions differ and what to do. It never says who is behind:
            // after a release is withdrawn, the newer build is the one to replace.
            Same("", PeerVersion.Reminder("0.5.7", new KeyValuePair<string, string>[0]), "alone, there is nothing to remind of");
            Same("", PeerVersion.Reminder("0.5.7", null), "no player list at all is nothing to remind of");
            Same("", PeerVersion.Reminder("0.5.7", new[] { Player("Bob", "0.5.7"), Player("Ann", "0.5.7") }), "equal versions need no reminder");
            Same("", PeerVersion.Reminder(" 0.5.7", new[] { Player("Bob", "0.5.7 ") }), "spaces around a version do not make it differ");
            Same("Mod versions differ: you have 0.5.7, Bob has 0.5.8. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player("Bob", "0.5.8") }), "a newer friend is named with both versions");
            Same("Mod versions differ: you have 0.5.7, Bob has 0.5.5. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player("Bob", "0.5.5") }), "an older friend reads the same way");
            Same("Mod versions differ: you have 0.5.7, Bob has 0.5.6 or older. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player("Bob", "") }), "a friend whose build sends no version is 0.5.6 or older");
            Same("Mod versions differ: you have 0.5.7, Bob has 0.5.6 or older. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player("Bob", "not a version") }), "a damaged version reads as unknown, not as an error");
            Same("Mod versions differ: you have 0.5.7, Bob has 0.5.5, Cy has 0.5.6 or older. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player("Ann", "0.5.7"), Player("Bob", "0.5.5"), Player("Cy", null) }), "only the players who differ are named");
            Same("Mod versions differ: you have 0.5.7, a player has 0.5.5. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player(null, "0.5.5") }), "a player without a name is still counted");
            Same("Mod versions differ: you have 0.5.7, " + new string('x', 32) + " has 0.5.5. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player(new string('x', 500), "0.5.5") }), "a very long name is cut to 32 characters");
            Same("Mod versions differ: you have 0.5.7, Bob Lee has 0.5.5. Install the latest version on every PC.",
                PeerVersion.Reminder("0.5.7", new[] { Player("Bob\r\nLee", "0.5.5") }), "line breaks in a name become one space");
            string start = "Mod versions differ: you have 0.5.7, ", end = " has 0.5.5. Install the latest version on every PC.";
            Same(start + new string('x', 31) + end, PeerVersion.Reminder("0.5.7", new[] { Player(new string('x', 31) + "\U0001F680", "0.5.5") }),
                "a name is never cut through the middle of a two-part character");
            Same(start + new string('x', 31) + end, PeerVersion.Reminder("0.5.7", new[] { Player(new string('x', 31) + " yz", "0.5.5") }),
                "a name cut at a space does not end in that space or run past 32 characters");
            Same(start + "Bob" + end, PeerVersion.Reminder("0.5.7", new[] { Player("  \tBob  ", "0.5.5") }), "spaces and tabs around a name are dropped");
            Same(start + "a player" + end, PeerVersion.Reminder("0.5.7", new[] { Player("  \t ", "0.5.5") }), "a name of nothing but spaces counts as no name");
        }

        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// The astronaut model (assets/Avatar.bin, made by tools/avatar/make_avatar.py), read the way the mod reads
        /// it. Avatar space: origin = the player's eyes, +X = their right, +Y = up, +Z = where they look, metres.
        /// </summary>
        private static void AvatarTests()
        {
            // Bad data is refused with an exception; the mod then draws the simple figure.
            Check(Throws(() => AvatarData.Decode(null)), "no model data is refused");
            Check(Throws(() => AvatarData.Decode(new byte[0])), "empty model data is refused");
            Check(Throws(() => AvatarData.Decode(Encoding.ASCII.GetBytes("XXXX\u0010\0\0\0junkjunk"))), "model data without the format mark is refused");
            Check(Throws(() => AvatarData.Decode(Encoding.ASCII.GetBytes("SCA1\0\0\0\0junkjunk"))), "model data that claims to be empty is refused");
            Check(Throws(() => AvatarData.Decode(Encoding.ASCII.GetBytes("SCA1\u0010\0\0\0junkjunk"))), "model data that does not unpack is refused");

            byte[] blob = null;
            using (Stream s = typeof(Program).Assembly.GetManifestResourceStream(AvatarData.ResourceName))
            {
                if (s != null)
                {
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        blob = ms.ToArray();
                    }
                }
            }
            Check(blob != null, "the astronaut model is built into the test program under the mod's resource name");
            if (blob == null)
            {
                return;
            }
            var half = new byte[blob.Length / 2];
            Array.Copy(blob, half, half.Length);
            Check(Throws(() => AvatarData.Decode(half)), "a model cut off halfway is refused");

            AvatarData d = AvatarData.Decode(blob);
            Check(d.Triangles.Length == 6, "the model has the six material slots the mod colours (" + d.Triangles.Length + ")");
            if (d.Triangles.Length != 6)
            {
                return;
            }
            string[] slotNames = { "visor", "visor ring", "suit", "accent", "cuffs", "hoses" };
            for (int s = 0; s < 6; s++)
            {
                Check(d.Triangles[s].Length >= 3, "the " + slotNames[s] + " slot is not empty");
            }

            // Unity draws a triangle from the side where its corners run clockwise, which is the side
            // cross(b - a, c - a) points to. Each triangle must face the way its normals point (a mirrored export
            // fails that), and together they must enclose a positive volume (an export with triangles and normals
            // both turned inside out passes the first check and fails this one).
            float[] p = d.Positions;
            int facingAway = 0;
            double volume = 0;
            var area = new double[6];
            float[] top = new float[6], bottom = new float[6], height = new float[6], toMuzzle = new float[6];
            for (int s = 0; s < 6; s++)
            {
                int[] tris = d.Triangles[s];
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    int a = tris[i] * 3, b = tris[i + 1] * 3, c = tris[i + 2] * 3;
                    double ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2];
                    double vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
                    double fx = uy * vz - uz * vy, fy = uz * vx - ux * vz, fz = ux * vy - uy * vx;
                    double nx = d.Normals[a] + d.Normals[b] + d.Normals[c], ny = d.Normals[a + 1] + d.Normals[b + 1] + d.Normals[c + 1], nz = d.Normals[a + 2] + d.Normals[b + 2] + d.Normals[c + 2];
                    if (!(fx * nx + fy * ny + fz * nz > 0))
                    {
                        facingAway++;
                    }
                    area[s] += 0.5 * Math.Sqrt(fx * fx + fy * fy + fz * fz);
                    volume += (p[a] * ((double)p[b + 1] * p[c + 2] - (double)p[b + 2] * p[c + 1])
                             + p[a + 1] * ((double)p[b + 2] * p[c] - (double)p[b] * p[c + 2])
                             + p[a + 2] * ((double)p[b] * p[c + 1] - (double)p[b + 1] * p[c])) / 6;
                }
                top[s] = float.MinValue;
                bottom[s] = toMuzzle[s] = float.MaxValue;
                double heights = 0;
                foreach (int v in tris)
                {
                    float x = p[v * 3] - d.Muzzle[0], y = p[v * 3 + 1], z = p[v * 3 + 2] - d.Muzzle[2];
                    top[s] = Math.Max(top[s], y);
                    bottom[s] = Math.Min(bottom[s], y);
                    heights += y;
                    toMuzzle[s] = Math.Min(toMuzzle[s], (float)Math.Sqrt(x * x + (y - d.Muzzle[1]) * (y - d.Muzzle[1]) + z * z));
                }
                height[s] = (float)(heights / Math.Max(1, tris.Length));
            }
            Check(facingAway == 0, "every triangle faces the way its normals point (" + facingAway + " do not)");
            Check(volume > 0.1, "the figure is not inside out: its triangles enclose " + volume.ToString("0.000", CultureInfo.InvariantCulture) + " cubic metres");

            // Every slot's colour is on the parts it is meant for. Swapping any two slots breaks at least one of these.
            for (int s = 0; s < 6; s++)
            {
                Check(s == AvatarData.SlotSuit || area[AvatarData.SlotSuit] > 2 * area[s], "most of the figure is suit: more than twice the " + slotNames[s] + " slot");
                Check(s == AvatarData.SlotVisor || area[AvatarData.SlotVisor] < area[s], "the visor is the smallest slot: smaller than the " + slotNames[s] + " slot");
            }
            Check(Array.IndexOf(top, Max(top)) == AvatarData.SlotAccent, "the stripe over the top of the helmet is in the player's colour");
            Check(Array.IndexOf(bottom, Min(bottom)) == AvatarData.SlotHoses, "the boot soles, the lowest part, are in the hoses slot");
            Check(Array.IndexOf(toMuzzle, Min(toMuzzle)) == AvatarData.SlotVisorRing, "the barrel beams start from is metal (the visor ring slot)");
            Check(Array.IndexOf(height, Min(height)) == AvatarData.SlotCuffs && top[AvatarData.SlotCuffs] < -0.2f,
                "gloves, joints and boots (the cuffs slot) are all below the chest: highest at " + top[AvatarData.SlotCuffs]);

            // The visor's slot also colours a small screen on the chest, so only the part at the head counts here.
            float[] visor = Centroid(d, AvatarData.SlotVisor, 0.35f), suit = Centroid(d, AvatarData.SlotSuit, float.MaxValue);
            Check(visor[2] > suit[2] + 0.05f, "the visor is at the front (+Z): visor z " + visor[2] + ", suit z " + suit[2]);
            Check(visor[1] > suit[1] + 0.2f, "the head is at the top (+Y): visor y " + visor[1] + ", suit y " + suit[1]);
            Check(Math.Abs(visor[0]) < 0.02f && Math.Abs(visor[1]) < 0.1f && visor[2] > 0.05f && visor[2] < 0.3f,
                "the visor sits just in front of the eyes: " + visor[0] + ", " + visor[1] + ", " + visor[2]);

            float[] lo = { float.MaxValue, float.MaxValue, float.MaxValue }, hi = { float.MinValue, float.MinValue, float.MinValue };
            for (int i = 0; i < d.VertexCount * 3; i++)
            {
                lo[i % 3] = Math.Min(lo[i % 3], p[i]);
                hi[i % 3] = Math.Max(hi[i % 3], p[i]);
            }
            // The simple figure reaches from +0.22 to -1.70 and name tags are drawn at +0.45.
            Check(hi[1] >= 0.15f && hi[1] <= 0.30f, "the top of the figure stays below the name tag: " + hi[1]);
            Check(lo[1] >= -1.75f && lo[1] <= -1.4f, "the figure is about as tall as the simple one: feet at " + lo[1]);
            Check(lo[0] >= -0.6f && hi[0] <= 0.6f && lo[2] >= -0.6f && hi[2] <= 0.8f,
                "the figure stays within arm's reach of the eyes: x " + lo[0] + ".." + hi[0] + ", z " + lo[2] + ".." + hi[2]);
            Check(d.Muzzle[0] > 0.1f && d.Muzzle[2] > 0.3f && d.Muzzle[1] < -0.2f && d.Muzzle[1] > -0.7f,
                "beams start at the right hand, in front and below the eyes: " + d.Muzzle[0] + ", " + d.Muzzle[1] + ", " + d.Muzzle[2]);
            Check(Min(toMuzzle) < 0.03f && Math.Abs(d.Muzzle[2] - hi[2]) < 0.01f,
                "beams start at the very tip of the tool: nearest point " + Min(toMuzzle) + " m away, the figure reaches forward to " + hi[2]);
        }

        private static float Max(float[] values)
        {
            float best = float.MinValue;
            foreach (float v in values)
            {
                best = Math.Max(best, v);
            }
            return best;
        }

        private static float Min(float[] values)
        {
            float best = float.MaxValue;
            foreach (float v in values)
            {
                best = Math.Min(best, v);
            }
            return best;
        }

        /// <summary>The average position of one material slot's triangle corners that lie within reach metres of the eyes.</summary>
        private static float[] Centroid(AvatarData d, int slot, float reach)
        {
            var sum = new double[3];
            int n = 0;
            foreach (int v in d.Triangles[slot])
            {
                float x = d.Positions[v * 3], y = d.Positions[v * 3 + 1], z = d.Positions[v * 3 + 2];
                if (x * x + y * y + z * z <= (double)reach * reach)
                {
                    sum[0] += x;
                    sum[1] += y;
                    sum[2] += z;
                    n++;
                }
            }
            n = Math.Max(1, n);
            return new[] { (float)(sum[0] / n), (float)(sum[1] / n), (float)(sum[2] / n) };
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

        // ---------------------------------------------------------------- SyncRails: who may take control of a touched piece

        private static void ContactClaimTests()
        {
            // playerForceShare is the game's own answer to "how much of a push between these two goes into the player":
            // below 1 the piece moves, at 1 the piece is too heavy for the player to move.
            Check(SyncRails.ForContact(0.3f, false, 0f) == SyncRails.ContactClaim.Claim, "a piece the player can move, at rest for the host, is claimed");
            Check(SyncRails.ForContact(0f, false, 0f) == SyncRails.ContactClaim.Claim, "a very light piece is claimed");
            Check(SyncRails.ForContact(1f, false, 0f) == SyncRails.ContactClaim.BodyTooHeavy, "a piece the player cannot move is not claimed");
            Check(SyncRails.ForContact(float.NaN, false, 0f) == SyncRails.ContactClaim.BodyTooHeavy, "a garbage mass answer is not claimed");
            Check(SyncRails.ForContact(-1f, false, 0f) == SyncRails.ContactClaim.BodyTooHeavy, "the game's error value (-1) is not claimed");
            Check(SyncRails.ForContact(7f, false, 0f) == SyncRails.ContactClaim.BodyTooHeavy, "a share above 1 is not claimed");

            // A piece the host is already moving stays the host's: debris flying at the player must not become the player's.
            Check(SyncRails.ForContact(0.3f, true, 3f) == SyncRails.ContactClaim.HostIsMovingIt, "a piece flying on the host is not claimed");
            Check(SyncRails.ForContact(0.3f, true, SyncRails.HostMovingSpeed) == SyncRails.ContactClaim.HostIsMovingIt, "exactly at the speed limit counts as moving");
            Check(SyncRails.ForContact(0.3f, true, 0.4f) == SyncRails.ContactClaim.Claim, "a piece drifting slowly on the host can still be bumped");
            Check(SyncRails.ForContact(0.3f, true, float.NaN) == SyncRails.ContactClaim.HostIsMovingIt, "a garbage host speed is treated as moving (not claimed)");
            Check(SyncRails.ForContact(0.3f, true, float.PositiveInfinity) == SyncRails.ContactClaim.HostIsMovingIt, "an infinite host speed is treated as moving");
            Check(SyncRails.ForContact(0.3f, false, 99f) == SyncRails.ContactClaim.Claim, "a stale speed is ignored when the host is not reporting movement");
            Check(SyncRails.ForContact(1f, true, 3f) == SyncRails.ContactClaim.BodyTooHeavy, "too heavy is reported before host movement");
        }

        // ---------------------------------------------------------------- SyncRails: is this exactly the set of pieces the host named?

        private static void SameIdsTests()
        {
            Check(SyncRails.SameIds(new uint[] { 1, 2, 3 }, new uint[] { 3, 1, 2 }), "the same ids in another order match");
            Check(SyncRails.SameIds(new uint[] { 9 }, new uint[] { 9 }), "one id matches itself");
            Check(!SyncRails.SameIds(new uint[] { 1, 2 }, new uint[] { 1, 2, 3 }), "an extra piece here does not match");
            Check(!SyncRails.SameIds(new uint[] { 1, 2, 3 }, new uint[] { 1, 2 }), "a missing piece here does not match");
            Check(!SyncRails.SameIds(new uint[] { 1, 2 }, new uint[] { 1, 4 }), "a different piece does not match");
            Check(!SyncRails.SameIds(new uint[0], new uint[0]), "nothing named is never a match");
            Check(!SyncRails.SameIds(null, new uint[] { 1 }), "a missing host list is never a match");
            Check(!SyncRails.SameIds(new uint[] { 1 }, null), "a missing local list is never a match");
            Check(!SyncRails.SameIds(new uint[] { 1, 1, 2 }, new uint[] { 1, 2, 2 }), "repeated ids are malformed and never match");
            Check(!SyncRails.SameIds(new uint[] { 1, 1 }, new uint[] { 1, 1 }), "repeated ids never match, even when both lists agree");
            Check(!SyncRails.SameIds(new uint[] { 0, 5 }, new uint[] { 0, 5 }), "id 0 means 'no id' and never matches");
            Check(!SyncRails.SameIds(new uint[] { 1, 2 }, new uint[] { 1, 1 }), "a repeated local id does not stand in for a missing one");
            Check(!SyncRails.SameIds(new uint[] { 1, 2 }, new uint[] { 1, 0 }), "a local 0 never matches");
        }

        // ---------------------------------------------------------------- SyncRails: the host's salvage totals for the goals bar

        private static void SalvageTotalsTests()
        {
            SyncRails.SalvageTotals t = SyncRails.SalvageTotals.Clamp(100f, 30f, 20f);
            Check(t.Known && t.Total == 100f && t.Salvaged == 30f && t.Destroyed == 20f, "valid totals pass through unchanged");

            Check(!SyncRails.SalvageTotals.None.Known, "the named default is 'not known'");
            Check(!SyncRails.SalvageTotals.Clamp(-1f, -1f, -1f).Known, "-1 (the host has no ship) is 'not known'");
            Check(!SyncRails.SalvageTotals.Clamp(0f, 0f, 0f).Known, "a ship worth nothing is 'not known' (the bar would divide by zero)");
            Check(!SyncRails.SalvageTotals.Clamp(float.NaN, 1f, 1f).Known, "a NaN total is 'not known'");
            Check(!SyncRails.SalvageTotals.Clamp(float.PositiveInfinity, 1f, 1f).Known, "an infinite total is 'not known'");

            t = SyncRails.SalvageTotals.Clamp(100f, 150f, 20f);
            Check(t.Known && t.Salvaged == 100f && t.Destroyed == 0f, "salvaged is capped at the total and destroyed gets what is left");
            t = SyncRails.SalvageTotals.Clamp(100f, 70f, 50f);
            Check(t.Known && t.Salvaged == 70f && t.Destroyed == 30f, "salvaged plus destroyed never exceeds the total");
            t = SyncRails.SalvageTotals.Clamp(100f, -5f, float.NaN);
            Check(t.Known && t.Salvaged == 0f && t.Destroyed == 0f, "negative and NaN parts become zero");
            t = SyncRails.SalvageTotals.Clamp(100f, float.PositiveInfinity, float.NegativeInfinity);
            Check(t.Known && t.Salvaged == 100f && t.Destroyed == 0f, "infinite parts are clamped into range");

            // On the wire the totals are 12 bytes appended to an existing message, so a message from an older
            // build simply has none: that must read as 'not known', never throw.
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    SyncRails.SalvageTotals.Clamp(2500.5f, 1200.25f, 300f).Write(w);
                }
                Check(ms.Length == 12, "the totals take exactly 12 bytes");
                ms.Position = 0;
                using (var r = new BinaryReader(ms))
                {
                    SyncRails.SalvageTotals back = SyncRails.SalvageTotals.TryRead(r);
                    Check(back.Known && back.Total == 2500.5f && back.Salvaged == 1200.25f && back.Destroyed == 300f, "totals survive a round trip");
                }
            }
            using (var r = new BinaryReader(new MemoryStream(new byte[0])))
            {
                Check(!SyncRails.SalvageTotals.TryRead(r).Known, "no bytes left (older host) reads as 'not known'");
            }
            using (var r = new BinaryReader(new MemoryStream(new byte[] { 1, 2, 3, 4, 5 })))
            {
                Check(!SyncRails.SalvageTotals.TryRead(r).Known, "a cut-off tail reads as 'not known'");
                Check(r.BaseStream.Position == 0, "and is left unread (no half-read, no exception used as the check)");
            }
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    SyncRails.SalvageTotals.None.Write(w);
                }
                long written = ms.Length;
                ms.Position = 0;
                using (var r = new BinaryReader(ms))
                {
                    Check(written == 12 && !SyncRails.SalvageTotals.TryRead(r).Known, "'not known' is written as 12 bytes and reads back as 'not known'");
                }
            }
            // Bytes that did not come from our own writer are clamped on the way in, like any other input.
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(100f);
                    w.Write(150f);
                    w.Write(-3f);
                }
                ms.Position = 0;
                using (var r = new BinaryReader(ms))
                {
                    SyncRails.SalvageTotals raw = SyncRails.SalvageTotals.TryRead(r);
                    Check(raw.Known && raw.Total == 100f && raw.Salvaged == 100f && raw.Destroyed == 0f, "out-of-range values off the wire are clamped");
                }
            }
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(float.NaN);
                    w.Write(5f);
                    w.Write(5f);
                }
                ms.Position = 0;
                using (var r = new BinaryReader(ms))
                {
                    Check(!SyncRails.SalvageTotals.TryRead(r).Known, "a NaN total off the wire is 'not known'");
                }
            }
            Check(SyncRails.SalvageTotals.Clamp(100f, 30f, 20f).SameAs(SyncRails.SalvageTotals.Clamp(100f, 30f, 20f)), "equal totals compare equal");
            Check(!SyncRails.SalvageTotals.Clamp(100f, 30f, 20f).SameAs(SyncRails.SalvageTotals.Clamp(100f, 31f, 20f)), "different totals compare different");
            Check(SyncRails.SalvageTotals.None.SameAs(SyncRails.SalvageTotals.Clamp(float.NaN, 0f, 0f)), "two 'not known' values compare equal");
        }

        // ---------------------------------------------------------------- SyncRails: text from another PC that goes into the log

        private static void LogTextTests()
        {
            Same("poseSnaps=3  cutsForwarded=12", SyncRails.LogText("poseSnaps=3  cutsForwarded=12", 100), "ordinary text passes through");
            Same("", SyncRails.LogText(null, 100), "missing text becomes empty");
            Same("", SyncRails.LogText("", 100), "empty text stays empty");
            // A line break would let another PC write what looks like a separate log line of ours.
            Same("a [Info: fake] b c", SyncRails.LogText("a\r\n[Info: fake]\tb\0c", 100), "line breaks, tabs and other control characters become single spaces");
            Same("abcde...", SyncRails.LogText("abcdefghij", 5), "long text is cut at the limit and marked");
            Same("abcde", SyncRails.LogText("abcde", 5), "text exactly at the limit is not marked");
            Same("", SyncRails.LogText("abc", 0), "a zero limit gives empty text");
            Same("", SyncRails.LogText("abc", -4), "a negative limit gives empty text");
            Same("caf? ?", SyncRails.LogText("caf" + (char)0xE9 + " " + (char)0x2028, 100), "characters outside plain ASCII become '?'");
        }

        // ---------------------------------------------------------------- ReplyTimer: how long until the host's answer showed up

        private static void ReplyTimerTests()
        {
            var t = new ReplyTimer();
            Same("", t.Flush(100), "nothing asked: nothing to report");

            t.Asked(7, 10.0);
            t.Answered(7, "Split", 10.1);
            Same("Split 1 (avg 0.10 s, max 0.10 s)", t.Flush(11), "one answer is reported with its delay");
            Same("", t.Flush(12), "flushing resets the report");

            // Only the first answer counts; later messages about the same id are not feedback for that cut.
            t.Asked(7, 20.0);
            t.Answered(7, "Effect", 20.05);
            t.Answered(7, "Destroy", 23.0);
            Same("Effect 1 (avg 0.05 s, max 0.05 s)", t.Flush(24), "the first answer closes the question");

            t.Answered(99, "Split", 30.0);
            Same("", t.Flush(31), "an answer nobody asked for is ignored");

            // Several, of different kinds: average and worst case per kind, kinds in alphabetical order.
            t.Asked(1, 40.0); t.Asked(2, 40.0); t.Asked(3, 40.0); t.Asked(4, 40.0);
            t.Answered(1, "Split", 40.1);
            t.Answered(2, "Split", 40.3);
            t.Answered(3, "Destroy", 43.0);
            t.Answered(4, "Destroy", 42.0);
            Same("Destroy 2 (avg 2.50 s, max 3.00 s), Split 2 (avg 0.20 s, max 0.30 s)", t.Flush(44), "per-kind average and maximum");

            // Asking again before the answer keeps the first time (the wait started with the first shot).
            t.Asked(5, 50.0);
            t.Asked(5, 51.0);
            t.Answered(5, "Split", 51.5);
            Same("Split 1 (avg 1.50 s, max 1.50 s)", t.Flush(52), "a repeated question keeps its first time");

            // A question that is still open is not reported yet; one that never got an answer is, as "none".
            t.Asked(6, 60.0);
            Same("", t.Flush(62), "an open question younger than the limit is not reported");
            Same("none 1", t.Flush(71), "an unanswered question is reported once it is 10 s old");
            Same("", t.Flush(80), "and only once");
            t.Answered(6, "Split", 81.0);
            Same("", t.Flush(82), "an answer after the limit is ignored");

            // Bounded: with more open questions than the capacity, the extra ones are counted, not stored.
            var small = new ReplyTimer(2, 10.0);
            small.Asked(1, 0.0); small.Asked(2, 0.0); small.Asked(3, 0.0); small.Asked(4, 0.0);
            small.Answered(1, "Split", 0.5);
            Same("Split 1 (avg 0.50 s, max 0.50 s), untracked 2", small.Flush(1), "questions over the capacity are counted as untracked");
            Same("", small.Flush(2), "the untracked count is reported once");
            Same("none 1", small.Flush(10.0), "a question exactly at the age limit counts as unanswered");

            // A delay is never reported as more than a day, whatever the clock does.
            var capped = new ReplyTimer();
            capped.Asked(21, 0.0);
            capped.Answered(21, "Split", 1e6);
            Same("Split 1 (avg 86400.00 s, max 86400.00 s)", capped.Flush(1e6), "a delay is capped at one day");

            // Reset also forgets what was counted but not yet reported.
            var counted = new ReplyTimer(1, 10.0);
            counted.Asked(1, 0.0);
            counted.Asked(2, 0.0);     // over capacity: untracked
            counted.Reset();
            counted.Asked(3, 0.0);
            Same("none 1", counted.Flush(20), "reset forgets untracked questions (only the new one is reported)");

            // Worst-case inputs: time running backwards or NaN gives a zero delay, never a negative or NaN one.
            t.Asked(8, 90.0);
            t.Answered(8, "Split", 89.0);
            Same("Split 1 (avg 0.00 s, max 0.00 s)", t.Flush(91), "a negative delay is clamped to zero");
            t.Asked(9, 92.0);
            t.Answered(9, "Split", double.NaN);
            Same("Split 1 (avg 0.00 s, max 0.00 s)", t.Flush(93), "a NaN time is clamped to zero");
            t.Asked(10, 94.0);
            t.Answered(10, null, 94.2);
            t.Asked(11, 94.0);
            t.Answered(11, "", 94.4);
            Same("? 2 (avg 0.30 s, max 0.40 s)", t.Flush(95), "a missing kind name is reported as '?'");

            // Reset forgets everything, including open questions.
            t.Asked(12, 100.0);
            t.Answered(12, "Split", 100.1);
            t.Asked(13, 100.0);
            t.Reset();
            Same("", t.Flush(200), "reset forgets answers and open questions");

            // The line looks the same on a PC that writes decimals with a comma.
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                t.Asked(14, 300.0);
                t.Answered(14, "Split", 300.25);
                Same("Split 1 (avg 0.25 s, max 0.25 s)", t.Flush(301), "numbers do not depend on the PC's language");
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }
    }
}
