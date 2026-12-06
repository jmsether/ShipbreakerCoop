using System;
using System.IO;
using System.IO.Compression;

namespace ShipbreakerCoop.Tests
{
    internal static partial class Program
    {
        /// <summary>
        /// The jointed figure: its packed data, the joint arithmetic (checked against the real model by skinning it
        /// here the way the game's renderer does), the rule that fits the figure into the free room above and
        /// below the player, and the animation on top of that.
        ///
        /// Space: the player's point is the origin (the middle of their collision ball, 0.32 m radius), +Y is up for
        /// that player, +Z is where they look, metres. "Sticks out" is how far the figure reaches past the free room
        /// above plus how far past the free room below.
        /// </summary>
        private static void FigureTests()
        {
            FigureDataTests();
            AvatarData d = LoadFigure();
            if (d == null)
            {
                return;
            }
            var rig = new FigureRig(d);
            FigureRigTests(d, rig);
            if (!rig.Jointed)
            {
                return; // reported above; nothing below can be measured on a stiff model
            }
            FigureFitTests(d, rig);
            FigureAnimatorTests(d, rig);
        }

        // ------------------------------------------------------------------ packed data

        private static AvatarData LoadFigure()
        {
            using (Stream s = typeof(Program).Assembly.GetManifestResourceStream(AvatarData.ResourceName))
            using (var ms = new MemoryStream())
            {
                if (s == null)
                {
                    return null; // AvatarTests reports the missing model
                }
                s.CopyTo(ms);
                return AvatarData.Decode(ms.ToArray());
            }
        }

        /// <summary>The container AvatarData.Decode reads, around an unpacked mesh.</summary>
        private static byte[] PackFigure(byte[] raw)
        {
            byte[] packed;
            using (var ms = new MemoryStream())
            {
                using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true))
                {
                    z.Write(raw, 0, raw.Length);
                }
                packed = ms.ToArray();
            }
            var blob = new byte[8 + packed.Length];
            blob[0] = (byte)'S';
            blob[1] = (byte)'C';
            blob[2] = (byte)'A';
            blob[3] = (byte)'1';
            BitConverter.GetBytes(raw.Length).CopyTo(blob, 4);
            uint key = 0x5EED1E55;
            for (int i = 0; i < packed.Length; i++)
            {
                key = unchecked(key * 1664525u + 1013904223u);
                blob[8 + i] = (byte)(packed[i] ^ (byte)(key >> 24));
            }
            return blob;
        }

        /// <summary>One triangle in one slot, in the given format version; joints writes what follows the muzzle.</summary>
        private static byte[] TinyFigure(int version, Action<BinaryWriter> joints)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(0x56414353u);
                w.Write(version);
                w.Write(3);
                w.Write(1);
                foreach (float f in new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f })
                {
                    w.Write(f);
                }
                for (int i = 0; i < 3; i++)
                {
                    w.Write((sbyte)0);
                    w.Write((sbyte)0);
                    w.Write((sbyte)127);
                }
                w.Write(3);
                w.Write((ushort)0);
                w.Write((ushort)1);
                w.Write((ushort)2);
                w.Write(0.1f);
                w.Write(0.2f);
                w.Write(0.3f);
                joints?.Invoke(w);
                w.Flush();
                return PackFigure(ms.ToArray());
            }
        }

        private static void Bone(BinaryWriter w, int parent, float headY, float tailY)
        {
            w.Write((sbyte)parent);
            w.Write(0f);
            w.Write(headY);
            w.Write(0f);
            w.Write(0f);
            w.Write(tailY);
            w.Write(0f);
        }

        /// <summary>Two bones, the second on the first; the three points follow the first, both, the second.</summary>
        private static Action<BinaryWriter> TwoBones(int bones = 2, int rootParent = -1, int secondParent = 0, float secondHead = 1f, int strayBone = 1, int muzzleBone = 1, bool cut = false)
        {
            return w =>
            {
                w.Write(bones);
                Bone(w, rootParent, 0f, 0f);
                Bone(w, secondParent, secondHead, 2f);
                foreach (byte b in new byte[] { 0, 0, 255, 0, (byte)strayBone, 128, 1, 1, 255 })
                {
                    w.Write(b);
                }
                if (!cut)
                {
                    w.Write((byte)muzzleBone);
                }
            };
        }

        private static AvatarData DecodeOrNull(byte[] blob)
        {
            try
            {
                return AvatarData.Decode(blob);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Why a model is refused; empty when it loads.</summary>
        private static string Refusal(byte[] blob)
        {
            try
            {
                AvatarData.Decode(blob);
                return string.Empty;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static void FigureDataTests()
        {
            // A model from before there were joints is one stiff piece: a single bone that everything follows.
            AvatarData v1 = DecodeOrNull(TinyFigure(1, null));
            Check(v1 != null && v1.VertexCount == 3, "a model without joints still loads");
            if (v1 != null)
            {
                Check(v1.BoneCount == 1 && v1.BoneParent != null && v1.BoneParent.Length == 1 && v1.BoneParent[0] == -1, "a model without joints has one bone, the root (" + v1.BoneCount + ")");
                Check(v1.BoneHead != null && v1.BoneHead.Length == 3 && v1.BoneHead[0] == 0f && v1.BoneHead[1] == 0f && v1.BoneHead[2] == 0f, "that bone sits at the origin");
                bool all = v1.Bone0 != null && v1.Bone1 != null && v1.Share0 != null && v1.Bone0.Length == 3 && v1.Bone1.Length == 3 && v1.Share0.Length == 3;
                for (int i = 0; all && i < 3; i++)
                {
                    all = v1.Bone0[i] == 0 && v1.Bone1[i] == 0 && v1.Share0[i] == 255;
                }
                Check(all, "every point of a model without joints follows that bone alone");
                Check(v1.MuzzleBone == 0, "and so does its muzzle");
                Check(!new FigureRig(v1).Jointed, "a model without joints is shown stiff");
                var none = new float[FigureRig.BoneCount];
                none[0] = 5f;
                new FigureRig(v1).Angles(new FigurePose { HipR = 90f, KneeL = 90f, ShoulderL = 30f }, none);
                Check(none[0] == 0f && none[1] == 0f && none[4] == 0f && none[7] == 0f, "a stiff model turns no bone, whatever the pose asks");
            }

            AvatarData v2 = DecodeOrNull(TinyFigure(2, TwoBones()));
            Check(v2 != null, "a model with joints loads");
            if (v2 != null)
            {
                Check(v2.BoneCount == 2 && v2.BoneParent[0] == -1 && v2.BoneParent[1] == 0, "its bones and what each hangs on are read");
                Check(v2.BoneHead[4] == 1f && v2.BoneTail[4] == 2f, "a bone's two ends are read (" + v2.BoneHead[4] + ", " + v2.BoneTail[4] + ")");
                Check(v2.Bone0[1] == 0 && v2.Bone1[1] == 1 && v2.Share0[1] == 128, "a point between two bones keeps both and the first one's share");
                Check(v2.Bone0[2] == 1 && v2.Share0[2] == 255, "a point on one bone keeps that bone");
                Check(v2.MuzzleBone == 1, "the muzzle's bone is read");
                Check(v2.Muzzle[0] == 0.1f && v2.Muzzle[2] == 0.3f && v2.Triangles[0].Length == 3, "the mesh in front of the joints is read as before");
                Check(!new FigureRig(v2).Jointed, "a model with other bones than the figure's is shown stiff");
            }

            // Anything that does not add up is refused, each for its own reason; the mod then draws the simple figure.
            Check(Refusal(TinyFigure(3, TwoBones())) == "unsupported avatar mesh version", "a model in a newer format is refused");
            Check(DecodeOrNull(TinyFigure(2, null)) == null, "a jointed model without its joints is refused");
            Check(DecodeOrNull(TinyFigure(2, TwoBones(cut: true))) == null, "a jointed model cut off before the muzzle's bone is refused");
            Check(Refusal(TinyFigure(2, TwoBones(bones: 0))) == "bad avatar bone count", "a model that claims no bones is refused for that");
            Check(Refusal(TinyFigure(2, TwoBones(bones: 17))) == "bad avatar bone count", "a model that claims more bones than the mod handles is refused for that, before any is read");
            Check(Refusal(TinyFigure(2, TwoBones(rootParent: 0))) == "bad avatar bone parent", "a first bone that hangs on a bone is refused");
            Check(Refusal(TinyFigure(2, TwoBones(secondParent: 1))) == "bad avatar bone parent", "a bone that hangs on itself is refused");
            Check(Refusal(TinyFigure(2, TwoBones(secondParent: -1))) == "bad avatar bone parent", "a second root is refused");
            Check(Refusal(TinyFigure(2, TwoBones(strayBone: 2))) == "bad avatar vertex bone", "a point that follows a bone the model does not have is refused");
            Check(Refusal(TinyFigure(2, TwoBones(muzzleBone: 2))) == "bad avatar muzzle bone", "a muzzle on a bone the model does not have is refused");
            Check(Refusal(TinyFigure(2, TwoBones(secondHead: float.NaN))) == "bad avatar joint", "a joint that is not a number is refused");
            Check(Refusal(TinyFigure(2, TwoBones(secondHead: float.PositiveInfinity))) == "bad avatar joint", "a joint at infinity is refused");
        }

        // ------------------------------------------------------------------ skinning, as the renderer does it

        private static float[] sSkinBuffer = new float[0];

        /// <summary>
        /// Every point of the posed figure, relative to the player's point. Mirrors what the mod sets up in the game:
        /// each bone turns about its head on its own left-right axis by FigureRig.Angles (Unity's
        /// Quaternion.Euler(angle, 0, 0): y, z become y cos - z sin, y sin + z cos), a child bone turns with its
        /// parent, a point between two bones is the weighted mix of where each would put it; the whole figure is
        /// then lifted by Slide and tipped about the player's point by Quaternion.Euler(LeanPitch, 0, -LeanRoll).
        /// </summary>
        private static float[] Skin(AvatarData d, FigureRig rig, FigurePose pose)
        {
            int nb = d.BoneCount;
            var deg = new float[Math.Max(nb, FigureRig.BoneCount)];
            rig.Angles(pose, deg);
            var cos = new double[nb];
            var sin = new double[nb];
            var ty = new double[nb];
            var tz = new double[nb];
            for (int i = 0; i < nb; i++)
            {
                int parent = d.BoneParent[i];
                double total = deg[i] * Math.PI / 180.0;
                double hy = d.BoneHead[i * 3 + 1], hz = d.BoneHead[i * 3 + 2];
                double py = hy, pz = hz; // where the parent puts this bone's head
                if (parent >= 0)
                {
                    total += Math.Atan2(sin[parent], cos[parent]);
                    py = hy * cos[parent] - hz * sin[parent] + ty[parent];
                    pz = hy * sin[parent] + hz * cos[parent] + tz[parent];
                }
                cos[i] = Math.Cos(total);
                sin[i] = Math.Sin(total);
                ty[i] = py - (hy * cos[i] - hz * sin[i]);
                tz[i] = pz - (hy * sin[i] + hz * cos[i]);
            }
            double pitch = pose.LeanPitch * Math.PI / 180.0, roll = -pose.LeanRoll * Math.PI / 180.0;
            double cp = Math.Cos(pitch), sp = Math.Sin(pitch), cr = Math.Cos(roll), sr = Math.Sin(roll);
            if (sSkinBuffer.Length != d.VertexCount * 3)
            {
                sSkinBuffer = new float[d.VertexCount * 3];
            }
            float[] o = sSkinBuffer;
            for (int v = 0; v < d.VertexCount; v++)
            {
                double x = d.Positions[v * 3], y = d.Positions[v * 3 + 1], z = d.Positions[v * 3 + 2];
                int a = d.Bone0[v], b = d.Bone1[v];
                double w = d.Share0[v] / 255.0;
                double ya = y * cos[a] - z * sin[a] + ty[a], za = y * sin[a] + z * cos[a] + tz[a];
                double yb = y * cos[b] - z * sin[b] + ty[b], zb = y * sin[b] + z * cos[b] + tz[b];
                double sy = ya * w + yb * (1 - w) + pose.Slide, sz = za * w + zb * (1 - w);
                // Euler(pitch, 0, roll): about the forward axis first, then about the left-right axis.
                double rx = x * cr - sy * sr, ry = x * sr + sy * cr;
                o[v * 3] = (float)rx;
                o[v * 3 + 1] = (float)(ry * cp - sz * sp);
                o[v * 3 + 2] = (float)(ry * sp + sz * cp);
            }
            return o;
        }

        private struct Extent
        {
            public float Lowest, Highest, Reach;

            /// <summary>How far the figure reaches past the free room above and below the player's point.</summary>
            public float SticksOut(float roomUp, float roomDown)
            {
                return Math.Max(0f, Highest - roomUp) + Math.Max(0f, -roomDown - Lowest);
            }
        }

        private static Extent Measure(AvatarData d, FigureRig rig, FigurePose pose)
        {
            float[] p = Skin(d, rig, pose);
            var e = new Extent { Lowest = float.MaxValue, Highest = float.MinValue };
            double far = 0;
            for (int v = 0; v < d.VertexCount; v++)
            {
                float x = p[v * 3], y = p[v * 3 + 1], z = p[v * 3 + 2];
                e.Lowest = Math.Min(e.Lowest, y);
                e.Highest = Math.Max(e.Highest, y);
                far = Math.Max(far, (double)x * x + (double)y * y + (double)z * z);
            }
            e.Reach = (float)Math.Sqrt(far);
            return e;
        }

        private static int NearestPoint(AvatarData d, float x, float y, float z)
        {
            int best = 0;
            double bestD = double.MaxValue;
            for (int v = 0; v < d.VertexCount; v++)
            {
                double dx = d.Positions[v * 3] - x, dy = d.Positions[v * 3 + 1] - y, dz = d.Positions[v * 3 + 2] - z;
                double dist = dx * dx + dy * dy + dz * dz;
                if (dist < bestD)
                {
                    bestD = dist;
                    best = v;
                }
            }
            return best;
        }

        private static bool Near(float a, float b, float tolerance)
        {
            return Math.Abs(a - b) <= tolerance;
        }

        private static FigurePose Legs(FigurePose from, float hip, float knee)
        {
            from.HipR = hip;
            from.HipL = hip;
            from.KneeR = knee;
            from.KneeL = knee;
            return from;
        }

        // ------------------------------------------------------------------ the model's joints

        private static void FigureRigTests(AvatarData d, FigureRig rig)
        {
            Check(d.BoneCount == FigureRig.BoneCount, "the model has the figure's nine bones (" + d.BoneCount + ")");
            Check(rig.Jointed, "the mod takes the model as jointed");
            if (d.BoneCount != FigureRig.BoneCount || !rig.Jointed)
            {
                return;
            }
            int[] parents = { -1, FigureRig.Body, FigureRig.ThighR, FigureRig.Body, FigureRig.ThighL, FigureRig.Body, FigureRig.UpperArmR, FigureRig.Body, FigureRig.UpperArmL };
            bool hang = true;
            for (int i = 0; i < parents.Length; i++)
            {
                hang &= d.BoneParent[i] == parents[i];
            }
            Check(hang, "shins hang on thighs, forearms on upper arms, thighs and upper arms on the body");
            Check(d.MuzzleBone == FigureRig.ForeArmR, "the muzzle follows the right forearm (bone " + d.MuzzleBone + ")");
            Check(d.BoneHead[FigureRig.ThighR * 3] > 0f && d.BoneHead[FigureRig.ThighL * 3] < 0f && d.BoneHead[FigureRig.UpperArmR * 3] > 0f && d.BoneHead[FigureRig.UpperArmL * 3] < 0f, "bones named right are on the figure's right");

            // Which bones the points follow.
            int[] alone = new int[FigureRig.BoneCount];
            int[] between = new int[FigureRig.BoneCount];
            bool pairs = true;
            int top = 0, bottom = 0;
            for (int v = 0; v < d.VertexCount; v++)
            {
                int a = d.Bone0[v], b = d.Bone1[v];
                if (d.Share0[v] == 255 || a == b)
                {
                    alone[a]++;
                }
                else
                {
                    pairs &= b == a + 1 && d.BoneParent[b] == a; // an upper bone and the lower bone that hangs on it
                    between[b]++;
                }
                if (d.Positions[v * 3 + 1] > d.Positions[top * 3 + 1])
                {
                    top = v;
                }
                if (d.Positions[v * 3 + 1] < d.Positions[bottom * 3 + 1])
                {
                    bottom = v;
                }
            }
            Check(pairs, "a point between two bones is between the two bones of one limb");
            Check(alone[FigureRig.Body] > d.VertexCount / 3, "the body is the largest stiff piece (" + alone[FigureRig.Body] + " points)");
            foreach (int lower in new[] { FigureRig.ShinR, FigureRig.ShinL, FigureRig.ForeArmR, FigureRig.ForeArmL })
            {
                Check(between[lower] > 200 && alone[lower] > 200 && alone[lower - 1] > 200, "limb of bone " + lower + ": points on each bone and points that bend with the joint (" + alone[lower - 1] + ", " + between[lower] + ", " + alone[lower] + ")");
            }
            Check(d.Bone0[top] == FigureRig.Body && d.Share0[top] == 255, "the top of the helmet follows the body");
            Check((d.Bone0[bottom] == FigureRig.ShinR || d.Bone0[bottom] == FigureRig.ShinL) && d.Share0[bottom] == 255, "the lowest point, a boot sole, follows a shin");
            int atMuzzle = NearestPoint(d, d.Muzzle[0], d.Muzzle[1], d.Muzzle[2]);
            Check(d.Bone0[atMuzzle] == FigureRig.ForeArmR && d.Share0[atMuzzle] == 255, "the tool's barrel follows the right forearm");

            // The pose "as modelled" leaves every point where the model has it.
            FigurePose modelled = rig.Modelled;
            Check(Near(modelled.HipR, 27.2f, 0.5f) && Near(modelled.KneeR, 53.7f, 0.5f) && Near(modelled.HipL, 35.4f, 0.5f) && Near(modelled.KneeL, 56.1f, 0.5f),
                "the legs as modelled: right hip " + modelled.HipR + " knee " + modelled.KneeR + ", left hip " + modelled.HipL + " knee " + modelled.KneeL);
            float[] p = Skin(d, rig, modelled);
            double moved = 0;
            for (int i = 0; i < p.Length; i++)
            {
                moved = Math.Max(moved, Math.Abs(p[i] - d.Positions[i]));
            }
            Check(moved < 1e-4, "posed as modelled, no point moves (" + moved + ")");
            Extent e = Measure(d, rig, modelled);
            Check(Near(e.Lowest, -1.714f, 0.002f) && Near(e.Highest, 0.205f, 0.002f), "as modelled the figure spans -1.714 to +0.205 (" + e.Lowest + ", " + e.Highest + ")");

            // The joint arithmetic against the measurements the design was made with (tools: Blender-free Python,
            // turning the leg points about hip and knee): lowest point for both legs at the given hip / knee flexion.
            Check(Near(Measure(d, rig, Legs(modelled, 70f, 100f)).Lowest, -1.511f, 0.004f), "hips 70, knees 100: lowest point -1.511 (" + Measure(d, rig, Legs(modelled, 70f, 100f)).Lowest + ")");
            Check(Near(Measure(d, rig, Legs(modelled, 110f, 140f)).Lowest, -1.221f, 0.004f), "hips 110, knees 140: lowest point -1.221 (" + Measure(d, rig, Legs(modelled, 110f, 140f)).Lowest + ")");
            Check(Near(Measure(d, rig, Legs(modelled, 115f, 145f)).Lowest, -1.187f, 0.004f), "hips 115, knees 145: lowest point -1.187 (" + Measure(d, rig, Legs(modelled, 115f, 145f)).Lowest + ")");
            FigurePose lifted = Legs(modelled, 70f, 100f);
            lifted.Slide = 0.45f;
            e = Measure(d, rig, lifted);
            Check(Near(e.Lowest, -1.061f, 0.004f) && Near(e.Highest, 0.655f, 0.002f) && Near(e.Reach, 1.113f, 0.01f), "the same, lifted 0.45: from -1.061 to +0.655, reach 1.11 (" + e.Lowest + ", " + e.Highest + ", " + e.Reach + ")");

            // Which way each number bends its joint.
            int knee = NearestPoint(d, d.BoneTail[FigureRig.ThighR * 3], d.BoneTail[FigureRig.ThighR * 3 + 1] - 0.2f, d.BoneTail[FigureRig.ThighR * 3 + 2]);
            int foot = bottom;
            FigurePose more = modelled;
            more.HipR += 20f;
            more.HipL += 20f;
            p = Skin(d, rig, more);
            Check(p[foot * 3 + 2] > d.Positions[foot * 3 + 2] + 0.1f, "more hip flexion brings the foot forward");
            more = modelled;
            more.KneeR += 20f;
            more.KneeL += 20f;
            p = Skin(d, rig, more);
            Check(p[foot * 3 + 2] < d.Positions[foot * 3 + 2] - 0.05f && p[foot * 3 + 1] > d.Positions[foot * 3 + 1], "more knee flexion takes the foot back and up");
            Check(knee >= 0 && d.Bone0[knee] != FigureRig.Body, "the point picked below the knee is on the leg");
            int hand = NearestPoint(d, d.BoneTail[FigureRig.ForeArmL * 3], d.BoneTail[FigureRig.ForeArmL * 3 + 1], d.BoneTail[FigureRig.ForeArmL * 3 + 2]);
            more = modelled;
            more.ShoulderL = 20f;
            p = Skin(d, rig, more);
            Check(p[hand * 3 + 2] > d.Positions[hand * 3 + 2] + 0.05f, "a positive shoulder angle swings the hand forward");
            Check(Math.Abs(p[atMuzzle * 3 + 2] - d.Positions[atMuzzle * 3 + 2]) < 1e-4, "the left shoulder does not move the right hand's tool");
            more = modelled;
            more.ElbowL = 20f;
            p = Skin(d, rig, more);
            Check(p[hand * 3 + 1] > d.Positions[hand * 3 + 1] + 0.03f, "a positive elbow angle lifts the hand");
            more = modelled;
            more.ShoulderR = -15f;
            p = Skin(d, rig, more);
            Check(p[atMuzzle * 3 + 1] < d.Positions[atMuzzle * 3 + 1] - 0.03f, "a negative right shoulder angle lowers the tool");
            more = modelled;
            more.LeanPitch = 10f;
            p = Skin(d, rig, more);
            Check(p[top * 3 + 2] > d.Positions[top * 3 + 2] + 0.02f, "a positive lean pitch tips the head forward");
            more = modelled;
            more.LeanRoll = 10f;
            p = Skin(d, rig, more);
            Check(p[top * 3] > d.Positions[top * 3] + 0.02f, "a positive lean roll tips the head to the right");
        }

        // ------------------------------------------------------------------ fitting into the free room

        private static readonly float[] kRooms = { 0f, 0.2f, 0.32f, 0.5f, 0.7f, 0.9f, 1.2f, 1.6f, 9f };

        private static void FigureFitTests(AvatarData d, FigureRig rig)
        {
            float s, t, s2, t2;

            // The numbers the rule works with, against the model.
            Check(Near(Measure(d, rig, FigureFit.Pose(0f, 0f)).Highest, FigureFit.Top, 0.002f), "the rule's top of the figure is the model's (" + FigureFit.Top + ")");
            float worst = 0f;
            for (int i = 0; i <= 10; i++)
            {
                float tuck = i / 10f;
                float lowest = Measure(d, rig, FigureFit.Pose(0f, tuck)).Lowest;
                worst = Math.Max(worst, Math.Abs(lowest - FigureFit.Bottom(tuck)));
                Check(lowest >= FigureFit.Bottom(tuck) - 0.008f, "tucked " + tuck + ": the figure's lowest point is where the rule takes it to be (" + lowest + " vs " + FigureFit.Bottom(tuck) + ")");
            }
            Check(worst < 0.012f && Near(FigureFit.Bottom(0f), FigureFit.BottomRelaxed, 1e-6f) && Near(FigureFit.Bottom(1f), FigureFit.BottomTucked, 1e-6f), "the rule's lowest point follows the model within 12 mm (" + worst + ")");
            Check(FigureFit.BottomRelaxed < FigureFit.BottomTucked && FigureFit.BottomTucked < 0f, "tucking the legs raises the lowest point");
            Check(FigureFit.MinSlide < FigureFit.DefaultSlide && FigureFit.DefaultSlide < FigureFit.MaxSlide, "the figure may slide both ways from where it rests");
            Check(FigureFit.MinSlide + FigureFit.Top <= 0.32f, "at its lowest slide the helmet stays inside the player's collision ball");

            // Free room: the resting figure, the named default.
            FigureFit.Fit(9f, 9f, out s, out t);
            Check(s == FigureFit.DefaultSlide && t == 0f, "with room on both sides the figure rests: slide " + s + ", tuck " + t);
            FigureFit.Fit(FigureFit.OpenRoom, FigureFit.OpenRoom, out s2, out t2);
            Check(s2 == s && t2 == t, "room beyond 'open' changes nothing");
            FigureFit.Fit(float.PositiveInfinity, float.MaxValue, out s2, out t2);
            Check(s2 == s && t2 == t, "endless room is open room");
            FigurePose rest = FigureFit.Pose(s, t);
            Check(rest.Slide == s && rest.LeanPitch == 0f && rest.LeanRoll == 0f && rest.ShoulderR == 0f && rest.ElbowL == 0f, "the still figure does not lean and holds its arms as modelled");
            Check(rest.HipL > rest.HipR && rest.KneeL > rest.KneeR, "the still figure's left leg is bent a little more than the right, as the model's was");

            // Bad readings are taken as no room at all.
            FigureFit.Fit(0f, 0f, out s, out t);
            FigureFit.Fit(float.NaN, float.NaN, out s2, out t2);
            Check(s2 == s && t2 == t, "room that is not a number counts as none");
            FigureFit.Fit(-3f, float.NegativeInfinity, out s2, out t2);
            Check(s2 == s && t2 == t, "negative room counts as none");
            Check(t == 1f && Near(s + (FigureFit.Top + FigureFit.BottomTucked) / 2f, 0f, 1e-4f), "with no room either way the figure is fully tucked and centred on the player (slide " + s + ")");

            // One surface.
            FigureFit.Fit(9f, 0.9f, out s, out t);
            Check(s == FigureFit.DefaultSlide && t > 0.1f && t < 1f, "a floor coming up is met by tucking the legs first (slide " + s + ", tuck " + t + ")");
            FigureFit.Fit(9f, 0.32f, out s, out t);
            Check(t == 1f && s == FigureFit.MaxSlide, "standing on a floor: fully tucked and slid up as far as allowed (slide " + s + ")");
            FigureFit.Fit(0.32f, 9f, out s, out t);
            Check(t == 0f && Near(s, 0.32f - FigureFit.Top, 1e-5f), "under a ceiling: slid down until the helmet clears it, legs relaxed (slide " + s + ")");
            FigureFit.Fit(0.1f, 9f, out s, out t);
            Check(s == FigureFit.MinSlide, "the figure never slides below its lowest place (" + s + ")");

            // No jumps: a small change of room is a small change of the figure, everywhere.
            float jumpSlide = 0f, jumpTuck = 0f;
            bool inRange = true, monotone = true;
            const float step = 0.01f;
            for (float up = -0.1f; up <= 2.3f; up += step)
            {
                float lastS = float.NaN, lastT = float.NaN;
                for (float down = -0.1f; down <= 2.3f; down += step)
                {
                    FigureFit.Fit(up, down, out s, out t);
                    inRange &= s >= FigureFit.MinSlide && s <= FigureFit.MaxSlide && t >= 0f && t <= 1f;
                    if (!float.IsNaN(lastS))
                    {
                        jumpSlide = Math.Max(jumpSlide, Math.Abs(s - lastS));
                        jumpTuck = Math.Max(jumpTuck, Math.Abs(t - lastT));
                        monotone &= t <= lastT + 1e-6f; // more room below never tucks the legs further
                    }
                    FigureFit.Fit(up + step, down, out s2, out t2);
                    jumpSlide = Math.Max(jumpSlide, Math.Abs(s - s2));
                    jumpTuck = Math.Max(jumpTuck, Math.Abs(t - t2));
                    lastS = s;
                    lastT = t;
                }
            }
            float tuckPerMetre = 1f / (FigureFit.BottomTucked - FigureFit.BottomRelaxed);
            Check(inRange, "slide and tuck stay within their limits for any room");
            Check(jumpSlide <= step * 1.02f, "the slide never changes faster than the room does (" + jumpSlide + " per " + step + ")");
            Check(jumpTuck <= step * tuckPerMetre * 1.02f, "the tuck never jumps (" + jumpTuck + " per " + step + ")");
            Check(monotone, "more room below never tucks the legs further");

            // What it buys, measured on the model: never worse than the figure as it was placed before (as modelled,
            // eyes on the player's point), and no worse than the resting figure left alone.
            Extent before = Measure(d, rig, rig.Modelled);
            Extent resting = Measure(d, rig, FigureFit.Pose(FigureFit.DefaultSlide, 0f));
            Check(Near(before.Reach, 1.74f, 0.02f) && resting.Reach < 1.19f, "the resting figure reaches " + resting.Reach + " m from the player's point; as placed before it reached " + before.Reach);
            bool neverWorse = true, helps = true;
            string worstCase = string.Empty;
            foreach (float up in kRooms)
            {
                foreach (float down in kRooms)
                {
                    FigureFit.Fit(up, down, out s, out t);
                    float fitted = Measure(d, rig, FigureFit.Pose(s, t)).SticksOut(up, down);
                    if (fitted > before.SticksOut(up, down) + 0.002f)
                    {
                        neverWorse = false;
                        worstCase = "up " + up + " down " + down + ": " + fitted + " vs " + before.SticksOut(up, down);
                    }
                    helps &= fitted <= resting.SticksOut(up, down) + 0.008f;
                }
            }
            Check(neverWorse, "fitted, the figure never sticks out more than it did as placed before " + worstCase);
            Check(helps, "fitted, the figure never sticks out more than the resting figure would");
            foreach (float[] rooms in new[] { new[] { 9f, 9f }, new[] { 9f, 0.9f }, new[] { 0.32f, 9f }, new[] { 0.7f, 0.8f }, new[] { 1.0f, 0.5f } })
            {
                FigureFit.Fit(rooms[0], rooms[1], out s, out t);
                float fitted = Measure(d, rig, FigureFit.Pose(s, t)).SticksOut(rooms[0], rooms[1]);
                Check(fitted <= 0.008f, "room " + rooms[0] + " up, " + rooms[1] + " down is enough: the fitted figure stays inside it (" + fitted + ")");
            }
            FigureFit.Fit(9f, 0.32f, out s, out t);
            float onFloor = Measure(d, rig, FigureFit.Pose(s, t)).SticksOut(9f, 0.32f);
            Check(onFloor < 0.14f && before.SticksOut(9f, 0.32f) > 1.38f, "standing on a floor the figure goes " + onFloor + " m through it; before it was " + before.SticksOut(9f, 0.32f));
            FigureFit.Fit(0.32f, 0.32f, out s, out t);
            Extent squeezed = Measure(d, rig, FigureFit.Pose(s, t));
            Check(squeezed.SticksOut(0.32f, 0.32f) < 0.81f && Near(squeezed.Highest - 0.32f, -0.32f - squeezed.Lowest, 0.02f) && before.SticksOut(0.32f, 0.32f) > 1.38f,
                "between a floor and a ceiling the figure sticks out " + squeezed.SticksOut(0.32f, 0.32f) + " m, shared evenly; before it was " + before.SticksOut(0.32f, 0.32f));
        }

        // ------------------------------------------------------------------ animation

        /// <summary>Moves a made-up player and feeds the animator what the game would: place, facing, room, time.</summary>
        private sealed class FigureDriver
        {
            public readonly FigureAnimator Animator;
            public float X, Y, Z, Yaw;
            public float RoomUp = 9f, RoomDown = 9f;
            public bool Tool;
            public FigurePose Pose;

            public FigureDriver(int seed)
            {
                Animator = new FigureAnimator(seed);
            }

            /// <summary>One step with the given speed in the player's own frame (right, up, forward) and turn rate (to the right).</summary>
            public FigurePose Step(float right, float up, float forward, float turn, float dt, bool restart = false)
            {
                Yaw += turn * dt;
                float c = (float)Math.Cos(Yaw), s = (float)Math.Sin(Yaw);
                X += (right * c + forward * s) * dt;
                Y += up * dt;
                Z += (-right * s + forward * c) * dt;
                return Feed(dt, restart);
            }

            public FigurePose Feed(float dt, bool restart = false)
            {
                Pose = Animator.Step(new FigureInput
                {
                    X = X, Y = Y, Z = Z,
                    Qx = 0f, Qy = (float)Math.Sin(Yaw / 2f), Qz = 0f, Qw = (float)Math.Cos(Yaw / 2f),
                    RoomUp = RoomUp, RoomDown = RoomDown, ToolActive = Tool, Dt = dt, Restart = restart
                });
                return Pose;
            }

            public FigurePose Run(float right, float up, float forward, float turn, float seconds)
            {
                Step(right, up, forward, turn, 1f / 60f, true);
                for (int i = 1; i < seconds * 60f; i++)
                {
                    Step(right, up, forward, turn, 1f / 60f);
                }
                return Pose;
            }
        }

        private static bool Finite(FigurePose p)
        {
            foreach (float f in new[] { p.Slide, p.LeanPitch, p.LeanRoll, p.HipR, p.KneeR, p.HipL, p.KneeL, p.ShoulderR, p.ElbowR, p.ShoulderL, p.ElbowL })
            {
                if (float.IsNaN(f) || float.IsInfinity(f))
                {
                    return false;
                }
            }
            return true;
        }

        private static float Differ(FigurePose a, FigurePose b)
        {
            float[] x = { a.Slide * 100f, a.LeanPitch, a.LeanRoll, a.HipR, a.KneeR, a.HipL, a.KneeL, a.ShoulderR, a.ElbowR, a.ShoulderL, a.ElbowL };
            float[] y = { b.Slide * 100f, b.LeanPitch, b.LeanRoll, b.HipR, b.KneeR, b.HipL, b.KneeL, b.ShoulderR, b.ElbowR, b.ShoulderL, b.ElbowL };
            float most = 0f;
            for (int i = 0; i < x.Length; i++)
            {
                most = Math.Max(most, Math.Abs(x[i] - y[i]));
            }
            return most;
        }

        /// <summary>Within the figure's limits, and never straighter in the legs than the still figure for the same room.</summary>
        private static bool Allowed(FigurePose p, FigurePose still)
        {
            return Finite(p)
                && p.Slide >= FigureFit.MinSlide && p.Slide <= FigureFit.MaxSlide
                && Math.Abs(p.LeanPitch) <= FigureAnimator.MaxLean && Math.Abs(p.LeanRoll) <= FigureAnimator.MaxLean
                && p.HipR >= still.HipR - 0.01f && p.HipL >= still.HipL - 0.01f && p.KneeR >= still.KneeR - 0.01f && p.KneeL >= still.KneeL - 0.01f
                && p.HipR <= FigureFit.MaxHip && p.HipL <= FigureFit.MaxHip && p.KneeR <= FigureFit.MaxKnee && p.KneeL <= FigureFit.MaxKnee
                && Math.Abs(p.ShoulderR) <= 40f && Math.Abs(p.ShoulderL) <= 40f && Math.Abs(p.ElbowR) <= 40f && Math.Abs(p.ElbowL) <= 40f;
        }

        private static void FigureAnimatorTests(AvatarData d, FigureRig rig)
        {
            float s, t;
            FigureFit.Fit(9f, 9f, out s, out t);
            FigurePose still = FigureFit.Pose(s, t);
            Check(FigureAnimator.MaxLean > 3f && FigureAnimator.MaxLean <= 12f, "the figure may lean, a little (" + FigureAnimator.MaxLean + " degrees at most)");

            // The first step is the still figure for the room: nothing glides in from somewhere else.
            var f = new FigureDriver(1);
            FigurePose first = f.Step(0f, 0f, 0f, 0f, 1f / 60f, true);
            Check(first.Slide == still.Slide && Allowed(first, still) && Math.Abs(first.LeanPitch) < 0.01f && Math.Abs(first.LeanRoll) < 0.01f, "the first pose is the fitted still figure, upright (slide " + first.Slide + ")");

            // Hovering: alive, but calm.
            FigurePose hover = f.Run(0f, 0f, 0f, 0f, 3f);
            FigurePose later = f.Run(0f, 0f, 0f, 0f, 5f);
            Check(Allowed(hover, still) && Math.Abs(hover.LeanPitch) < 0.5f && Math.Abs(hover.LeanRoll) < 0.5f, "hovering, the figure stays upright");
            Check(hover.KneeR - still.KneeR < 12f && hover.HipR - still.HipR < 12f && Math.Abs(hover.ShoulderL) < 12f, "hovering, the limbs only drift a little");
            bool moves = false;
            var idle = new FigureDriver(1);
            idle.Step(0f, 0f, 0f, 0f, 1f / 60f, true);
            FigurePose reference = idle.Pose;
            for (int i = 0; i < 600; i++)
            {
                moves |= Differ(idle.Step(0f, 0f, 0f, 0f, 1f / 60f), reference) > 1.5f;
            }
            Check(moves, "hovering, the figure is not frozen: a joint drifts by more than a degree and a half within ten seconds");
            Check(Differ(hover, later) < 30f, "hovering never builds up into a big movement");
            var other = new FigureDriver(2);
            other.Run(0f, 0f, 0f, 0f, 3f);
            Check(Differ(other.Pose, hover) > 0.3f, "two players' figures do not drift in step");
            var same = new FigureDriver(2);
            same.Run(0f, 0f, 0f, 0f, 3f);
            Check(Differ(same.Pose, other.Pose) == 0f, "the same player, places and times give the same pose");

            // Moving: the limbs and the lean follow the direction of travel.
            FigurePose forward = new FigureDriver(1).Run(0f, 0f, 3f, 0f, 3f);
            Check(forward.LeanPitch > 3f && forward.KneeR > still.KneeR + 10f && forward.KneeL > still.KneeL + 10f && forward.ShoulderL < -6f, "flying forward: head forward, heels trailing, free arm back (lean " + forward.LeanPitch + ", knee " + forward.KneeR + ", arm " + forward.ShoulderL + ")");
            FigurePose backward = new FigureDriver(1).Run(0f, 0f, -3f, 0f, 3f);
            Check(backward.LeanPitch < -3f && backward.HipR > still.HipR + 8f && backward.ShoulderL > 6f, "flying backward: head back, knees up, free arm forward (lean " + backward.LeanPitch + ", hip " + backward.HipR + ")");
            FigurePose right = new FigureDriver(1).Run(3f, 0f, 0f, 0f, 3f);
            FigurePose left = new FigureDriver(1).Run(-3f, 0f, 0f, 0f, 3f);
            Check(right.LeanRoll > 3f && left.LeanRoll < -3f && Math.Abs(right.LeanPitch) < 1f, "flying sideways: the head tips the way the figure goes (" + right.LeanRoll + ", " + left.LeanRoll + ")");
            FigurePose down = new FigureDriver(1).Run(0f, -3f, 0f, 0f, 3f);
            Check(down.HipR > still.HipR + 5f && down.KneeR > still.KneeR + 5f, "sinking: the legs come up");
            FigurePose up = new FigureDriver(1).Run(0f, 3f, 0f, 0f, 3f);
            Check(Allowed(up, still) && up.HipR - still.HipR < 12f && up.KneeR - still.KneeR < 12f, "rising: the legs cannot stretch past the still figure, so they stay");
            FigurePose slow = new FigureDriver(1).Run(0f, 0f, 0.5f, 0f, 3f);
            Check(slow.LeanPitch > 0.2f && slow.LeanPitch < forward.LeanPitch * 0.5f, "a slow drift leans the figure less than full speed (" + slow.LeanPitch + ")");
            FigurePose fast = new FigureDriver(1).Run(0f, 0f, 12f, 0f, 3f);
            Check(Allowed(fast, still) && Near(fast.LeanPitch, forward.LeanPitch, 1.5f), "no speed bends the figure further than full speed does");
            // Facing another way changes nothing: the pose follows the player's own frame.
            var turned = new FigureDriver(1) { Yaw = 2.2f };
            turned.Run(0f, 0f, 3f, 0f, 3f);
            Check(Differ(turned.Pose, forward) < 0.05f, "flying forward looks the same whichever way the player faces (" + Differ(turned.Pose, forward) + ")");

            // Turning swings the limbs a little, and only so far.
            FigurePose turn = new FigureDriver(1).Run(0f, 0f, 0f, 1.5f, 3f);
            FigurePose turnBack = new FigureDriver(1).Run(0f, 0f, 0f, -1.5f, 3f);
            Check(Allowed(turn, still) && turn.LeanRoll > 0.5f && turnBack.LeanRoll < -0.5f, "turning banks the figure into the turn (" + turn.LeanRoll + ", " + turnBack.LeanRoll + ")");
            Check(Math.Abs((turn.KneeL - turn.KneeR) - (turnBack.KneeL - turnBack.KneeR)) > 4f, "turning trails the outer leg");
            FigurePose spin = new FigureDriver(1).Run(0f, 0f, 0f, 60f, 3f);
            Check(Allowed(spin, still) && Differ(spin, turn) < 12f, "spinning wildly swings the limbs no further than a brisk turn (" + Differ(spin, turn) + ")");

            // The tool arm: lowered while nothing is out, up to the modelled aim when a beam or rope is.
            var tool = new FigureDriver(1);
            FigurePose lowered = tool.Run(0f, 0f, 0f, 0f, 2f);
            Check(lowered.ShoulderR < -5f, "with no beam out, the tool hangs lower than modelled (" + lowered.ShoulderR + ")");
            tool.Tool = true;
            for (int i = 0; i < 30; i++)
            {
                tool.Step(0f, 0f, 0f, 0f, 1f / 60f);
            }
            Check(Math.Abs(tool.Pose.ShoulderR) < 3f && Math.Abs(tool.Pose.ElbowR) < 3f, "half a second after a beam starts, the tool is where the model aims it (" + tool.Pose.ShoulderR + ", " + tool.Pose.ElbowR + ")");
            tool.Run(0f, 0f, 3f, 0f, 2f);
            Check(Math.Abs(tool.Pose.ShoulderR) < 3f && Math.Abs(tool.Pose.ElbowR) < 3f, "the aim holds while flying");

            // Room: the figure eases into what the room allows, and a restart takes it there at once.
            var room = new FigureDriver(1);
            room.Run(0f, 0f, 0f, 0f, 2f);
            room.RoomDown = 0.32f;
            float before = room.Pose.Slide;
            FigurePose one = room.Step(0f, 0f, 0f, 0f, 1f / 60f);
            Check(one.Slide > before && one.Slide - before < 0.1f && one.KneeR > still.KneeR, "a floor that appears is eased into, not jumped to (slide " + before + " to " + one.Slide + ")");
            for (int i = 0; i < 90; i++)
            {
                room.Step(0f, 0f, 0f, 0f, 1f / 60f);
            }
            FigureFit.Fit(9f, 0.32f, out s, out t);
            FigurePose onFloor = FigureFit.Pose(s, t);
            Check(Near(room.Pose.Slide, s, 0.01f) && room.Pose.KneeR >= onFloor.KneeR - 1f, "a second and a half later the figure is fitted to the floor (slide " + room.Pose.Slide + ")");
            var shown = new FigureDriver(1);
            shown.Run(0f, 0f, 0f, 0f, 1f);
            shown.RoomDown = 0.32f;
            FigurePose again = shown.Step(0f, 0f, 0f, 0f, 1f / 60f, true);
            Check(again.Slide == s && again.KneeR >= onFloor.KneeR - 0.01f, "a figure shown again starts fitted to its room (slide " + again.Slide + ")");
            var slideOnly = new FigureDriver(1);
            slideOnly.RoomDown = 0.32f;
            FigurePose pinned = slideOnly.Run(0f, 0f, 3f, 0f, 3f);
            Check(Math.Abs(pinned.LeanPitch) < 0.2f && Allowed(pinned, onFloor), "pressed against a floor the figure does not lean (" + pinned.LeanPitch + ")");
            // The lean comes and goes with the room over a few frames: a surface at the edge of what is measured must not flick the figure.
            slideOnly.RoomDown = 9f;
            FigurePose freed = slideOnly.Step(0f, 0f, 3f, 0f, 1f / 60f);
            Check(freed.LeanPitch > pinned.LeanPitch && freed.LeanPitch - pinned.LeanPitch < 2f, "when the floor is gone the lean comes in, not all at once (" + pinned.LeanPitch + " to " + freed.LeanPitch + " in a frame)");
            for (int i = 0; i < 60; i++)
            {
                slideOnly.Step(0f, 0f, 3f, 0f, 1f / 60f);
            }
            float leaning = slideOnly.Pose.LeanPitch;
            slideOnly.RoomDown = 0.32f;
            FigurePose met = slideOnly.Step(0f, 0f, 3f, 0f, 1f / 60f);
            Check(leaning > 3f && met.LeanPitch < leaning && leaning - met.LeanPitch < 2f, "a floor that appears under a flying figure takes the lean away, not all at once (" + leaning + " to " + met.LeanPitch + " in a frame)");
            for (int i = 0; i < 60; i++)
            {
                slideOnly.Step(0f, 0f, 3f, 0f, 1f / 60f);
            }
            Check(Math.Abs(slideOnly.Pose.LeanPitch) < 0.2f, "and a second later it is gone (" + slideOnly.Pose.LeanPitch + ")");
            var reshown = new FigureDriver(1);
            reshown.Run(0f, 0f, 3f, 0f, 2f);
            reshown.RoomDown = 0.32f;
            float most = Math.Abs(reshown.Step(0f, 0f, 3f, 0f, 1f / 60f, true).LeanPitch);
            for (int i = 0; i < 30; i++)
            {
                most = Math.Max(most, Math.Abs(reshown.Step(0f, 0f, 3f, 0f, 1f / 60f).LeanPitch));
            }
            Check(most < 0.2f, "a figure shown again on a floor does not bring a lean along from the open room it was in (" + most + ")");

            // Time and place that make no sense.
            var odd = new FigureDriver(1);
            odd.Run(0f, 0f, 2f, 0f, 2f);
            FigurePose held = odd.Pose;
            Check(Differ(odd.Feed(0f), held) == 0f && Differ(odd.Feed(0f), held) == 0f, "a step of no time changes nothing");
            Check(Differ(odd.Feed(-1f), held) == 0f && Differ(odd.Feed(float.NaN), held) == 0f, "a step of negative or unknown time changes nothing");
            odd.Z += 2f * 0.3f;
            FigurePose hitch = odd.Feed(0.3f);
            Check(Allowed(hitch, still) && hitch.LeanPitch > 1f && Differ(hitch, held) < 12f, "a frame that took 0.3 s while flying on keeps the pose it had, more or less (" + Differ(hitch, held) + ")");
            var jump = new FigureDriver(1);
            jump.Run(0f, 0f, 0f, 0f, 2f);
            jump.X += 50f;
            FigurePose landed = jump.Feed(1f / 60f);
            Check(Allowed(landed, still) && Math.Abs(landed.LeanPitch) < 0.5f && Math.Abs(landed.LeanRoll) < 0.5f && landed.KneeR - still.KneeR < 12f, "a player who is suddenly somewhere else is not taken to have flown there (lean " + landed.LeanPitch + ", " + landed.LeanRoll + ")");
            FigurePose settled = jump.Step(0f, 0f, 0f, 0f, 1f / 60f);
            Check(Math.Abs(settled.LeanRoll) < 0.5f && Math.Abs(settled.LeanPitch) < 0.5f, "and stays calm in the next frame");
            // A gap in the reports as the game draws it: the drawn place glides after the last reported one
            // (RemotePlayers.UpdateAvatars), stands still while nothing comes, then catches up faster than anyone flies.
            var late = new FigureDriver(1);
            float reported = 0f, worstStep = 0f, leastLean = float.MaxValue, fastest = 0f;
            FigurePose lastPose = default(FigurePose);
            for (int i = 0; i < 210; i++)
            {
                float time = i / 60f;
                if (time < 2f || time >= 2.25f)
                {
                    reported = 10f * time; // flying at 10 m/s, silent for a quarter of a second
                }
                float glide = (reported - late.Z) * (1f - (float)Math.Exp(-14f / 60f));
                late.Z += glide;
                FigurePose p = late.Feed(1f / 60f, i == 0);
                if (time >= 2f)
                {
                    worstStep = Math.Max(worstStep, Differ(p, lastPose));
                    fastest = Math.Max(fastest, glide * 60f);
                }
                if (time >= 2.25f)
                {
                    leastLean = Math.Min(leastLean, p.LeanPitch);
                }
                lastPose = p;
            }
            Check(fastest > 25f, "after the gap the drawn place catches up faster than anyone flies (" + fastest + " m/s)");
            Check(worstStep < 6f && leastLean > 3f, "a gap in the reports does not make a flying figure snap upright and start again (largest change in a frame " + worstStep + ", least lean while catching up " + leastLean + ")");

            // One such step on its own, for a figure flying at less than full speed: its limbs and lean stay as they
            // were (the speed is neither dropped nor taken from the step), and the fit is still eased, not set.
            var skipped = new FigureDriver(1);
            skipped.Run(0f, 0f, 1.5f, 0f, 2f);
            FigurePose slowFlight = skipped.Pose;
            skipped.Z += 1f;
            FigurePose caughtUp = skipped.Feed(1f / 60f);
            Check(slowFlight.LeanPitch > 2f && slowFlight.LeanPitch < 6f && Differ(caughtUp, slowFlight) < 0.5f, "a step faster than anyone flies leaves a slowly flying figure as it was (lean " + slowFlight.LeanPitch + ", changed by " + Differ(caughtUp, slowFlight) + ")");
            skipped.RoomDown = 0.32f;
            skipped.Z += 1f;
            FigurePose caughtUpOnFloor = skipped.Feed(1f / 60f);
            Check(caughtUpOnFloor.Slide > caughtUp.Slide && caughtUpOnFloor.Slide - caughtUp.Slide < 0.1f, "a floor that appears in such a step is still eased into (slide " + caughtUp.Slide + " to " + caughtUpOnFloor.Slide + ")");

            // What the game is to draw without a glide: a player reported further away than anyone flies between two reports.
            Check(!FigureAnimator.Jumped(0f, 0f, 0f) && !FigureAnimator.Jumped(3f, -4f, 5f) && !FigureAnimator.Jumped(0f, 0f, -9f) && !FigureAnimator.Jumped(6f, 8f, 0f), "a player reported up to 10 m from where the figure is drawn has flown there");
            Check(FigureAnimator.Jumped(0f, 30f, 0f) && FigureAnimator.Jumped(-8f, 8f, 8f) && FigureAnimator.Jumped(0f, 0f, 11f) && FigureAnimator.Jumped(0f, 10.01f, 0f), "a player reported further away has jumped: the figure is put there and starts over");
            Check(FigureAnimator.Jumped(float.NaN, 0f, 0f) && FigureAnimator.Jumped(0f, float.NegativeInfinity, 0f) && FigureAnimator.Jumped(float.MaxValue, float.MaxValue, 0f), "a distance that is not a number, or beyond numbers, counts as a jump, so the next good report puts the figure right");
            var gap = new FigureDriver(1);
            gap.Run(0f, 0f, 3f, 0f, 2f);
            gap.Z += 20f;
            FigurePose back = gap.Feed(1f / 60f, true);
            Check(Math.Abs(back.LeanPitch) < 0.01f && back.KneeR - still.KneeR < 12f, "a figure shown again after a gap starts without the speed it had before");
            var broken = new FigureDriver(1);
            broken.Run(0f, 0f, 1f, 0f, 1f);
            broken.X = float.NaN;
            FigurePose nan = broken.Feed(1f / 60f);
            broken.X = 0f;
            broken.Yaw = float.NaN;
            FigurePose nan2 = broken.Feed(1f / 60f);
            broken.Yaw = 0f;
            broken.RoomUp = float.NaN;
            FigurePose nan3 = broken.Feed(1f / 60f);
            FigurePose zero = new FigureAnimator(3).Step(new FigureInput { Dt = 1f / 60f, Restart = true });
            Check(Finite(nan) && Finite(nan2) && Finite(nan3) && Finite(zero), "a place, a facing or a room that is not a number never reaches the pose");
            broken.RoomUp = 9f;
            for (int i = 0; i < 120; i++)
            {
                broken.Step(0f, 0f, 0f, 0f, 1f / 60f);
            }
            Check(Allowed(broken.Pose, still) && Math.Abs(broken.Pose.LeanPitch) < 0.5f, "and the figure is itself again afterwards");
            var huge = new FigureAnimator(4);
            huge.Step(new FigureInput { Qw = 1f, Dt = 1f / 60f, Restart = true, RoomUp = 9f, RoomDown = 9f });
            FigurePose far = huge.Step(new FigureInput { X = float.MaxValue, Y = float.MinValue, Qw = 1f, Dt = 1e-6f, RoomUp = 9f, RoomDown = 9f });
            Check(Allowed(far, still), "a place at the edge of what a number can hold still gives a pose within limits");

            // The envelope, measured on the model: whatever the figure does on top of the fit, it never sticks out of
            // the free room further than the still figure for that room, and never reaches further from the player.
            float[][] speeds =
            {
                new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 3f }, new[] { 0f, 0f, -3f }, new[] { 3f, 0f, 0f }, new[] { -3f, 0f, 0f },
                new[] { 0f, 3f, 0f }, new[] { 0f, -3f, 0f }, new[] { 2f, -2f, 2f }, new[] { -2f, 2f, -2f }
            };
            float[] roomsUp = { 0.2f, 0.32f, 0.6f, 1.0f, 9f };
            float[] roomsDown = { 0.2f, 0.32f, 0.7f, 1.2f, 9f };
            int looked = 0;
            float worstOut = 0f, worstReach = 0f;
            bool within = true;
            string worstAt = string.Empty;
            foreach (float roomUp in roomsUp)
            {
                foreach (float roomDown in roomsDown)
                {
                    FigureFit.Fit(roomUp, roomDown, out s, out t);
                    FigurePose fitted = FigureFit.Pose(s, t);
                    Extent stillExtent = Measure(d, rig, fitted);
                    float stillOut = stillExtent.SticksOut(roomUp, roomDown);
                    foreach (float[] v in speeds)
                    {
                        for (int variant = 0; variant < 4; variant++)
                        {
                            var a = new FigureDriver(5 + variant) { RoomUp = roomUp, RoomDown = roomDown, Tool = (variant & 1) != 0 };
                            float turnRate = (variant & 2) != 0 ? 1.5f : 0f;
                            a.Step(v[0], v[1], v[2], turnRate, 1f / 60f, true);
                            for (int i = 1; i <= 240; i++)
                            {
                                a.Step(v[0], v[1], v[2], turnRate, 1f / 60f);
                                if (i % 80 != 0)
                                {
                                    continue;
                                }
                                looked++;
                                within &= Allowed(a.Pose, fitted);
                                Extent e = Measure(d, rig, a.Pose);
                                float extra = e.SticksOut(roomUp, roomDown) - stillOut;
                                if (extra > worstOut)
                                {
                                    worstOut = extra;
                                    worstAt = "room " + roomUp + "/" + roomDown + " speed " + v[0] + "," + v[1] + "," + v[2] + " variant " + variant;
                                }
                                worstReach = Math.Max(worstReach, e.Reach - stillExtent.Reach);
                            }
                        }
                    }
                }
            }
            Check(looked == 5 * 5 * 9 * 4 * 3 && within, "animated poses stay within the figure's limits and never straighten the legs past the fit (" + looked + " poses)");
            Check(worstOut <= 0.005f, "animated, the figure never sticks out of the free room further than standing still would (worst " + worstOut + " m at " + worstAt + ")");
            Check(worstReach <= 0.005f, "animated, the figure never reaches further from the player than standing still does (worst " + worstReach + " m)");
        }
    }
}
