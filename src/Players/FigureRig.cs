using System;

namespace ShipbreakerCoop
{
    // The figure's joints: which bone is which, and how a pose turns each of them. Engine-free.
    //
    // The decision this owns: a pose speaks of hips, knees, shoulders and elbows; the model has nine bones that
    // each turn about their own left-right axis. This is the one place that says which way and how far, so the
    // game's renderer and the tests bend the same model the same way.
    //
    // Rail contract: a model without exactly these bones (an older model, or one made differently) is stiff: every
    // angle is 0 and it is drawn as it was modelled. Angles that are not numbers count as 0.
    internal sealed class FigureRig
    {
        // The order tools/avatar/make_avatar.py writes the bones in.
        public const int Body = 0, ThighR = 1, ShinR = 2, ThighL = 3, ShinL = 4, UpperArmR = 5, ForeArmR = 6, UpperArmL = 7, ForeArmL = 8;
        public const int BoneCount = 9;

        private static readonly int[] kParents = { -1, Body, ThighR, Body, ThighL, Body, UpperArmR, Body, UpperArmL };

        /// <summary>The model has the figure's bones and can be posed.</summary>
        public bool Jointed { get; }

        /// <summary>The pose that leaves every point where the model has it.</summary>
        public FigurePose Modelled { get; }

        public FigureRig(AvatarData d)
        {
            bool jointed = d != null && d.BoneCount == BoneCount && d.BoneParent != null && d.BoneParent.Length == BoneCount
                && d.BoneHead != null && d.BoneHead.Length == BoneCount * 3 && d.BoneTail != null && d.BoneTail.Length == BoneCount * 3;
            for (int i = 0; jointed && i < BoneCount; i++)
            {
                jointed = d.BoneParent[i] == kParents[i];
            }
            Jointed = jointed;
            var m = new FigurePose();
            if (jointed)
            {
                m.HipR = ForwardOfDown(d, ThighR);
                m.KneeR = m.HipR - ForwardOfDown(d, ShinR);
                m.HipL = ForwardOfDown(d, ThighL);
                m.KneeL = m.HipL - ForwardOfDown(d, ShinL);
            }
            Modelled = m;
        }

        /// <summary>
        /// Degrees to turn each bone about its own left-right axis, relative to the bone it hangs on, the way Unity's
        /// Quaternion.Euler(angle, 0, 0) turns: positive takes what hangs below the joint backwards.
        /// </summary>
        public void Angles(FigurePose pose, float[] degrees)
        {
            int n = Math.Min(degrees.Length, BoneCount);
            for (int i = 0; i < n; i++)
            {
                degrees[i] = 0f;
            }
            if (!Jointed || n < BoneCount)
            {
                return;
            }
            degrees[ThighR] = -Turn(pose.HipR - Modelled.HipR);
            degrees[ShinR] = Turn(pose.KneeR - Modelled.KneeR);
            degrees[ThighL] = -Turn(pose.HipL - Modelled.HipL);
            degrees[ShinL] = Turn(pose.KneeL - Modelled.KneeL);
            degrees[UpperArmR] = -Turn(pose.ShoulderR);
            degrees[ForeArmR] = -Turn(pose.ElbowR);
            degrees[UpperArmL] = -Turn(pose.ShoulderL);
            degrees[ForeArmL] = -Turn(pose.ElbowL);
        }

        private static float ForwardOfDown(AvatarData d, int bone)
        {
            float up = d.BoneTail[bone * 3 + 1] - d.BoneHead[bone * 3 + 1], forward = d.BoneTail[bone * 3 + 2] - d.BoneHead[bone * 3 + 2];
            return (float)(Math.Atan2(forward, -up) * 180.0 / Math.PI);
        }

        private static float Turn(float degrees)
        {
            return degrees > -180f ? Math.Min(degrees, 180f) : (degrees <= -180f ? -180f : 0f);
        }
    }
}
