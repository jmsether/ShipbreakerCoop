using UnityEngine;

namespace ShipbreakerCoop
{
    // A player's figure as game objects that can be posed: the astronaut or the simple figure.
    //
    // The decision this owns: how a FigurePose becomes transforms. The figure hangs on the player's object as
    //   Root (leans) -> Slide (moves along the player's up) -> the body bone -> thighs, shins, arms
    // Root sits on the player's point, so the lean turns the figure about the middle of the player's ball and the
    // slide never moves that pivot. Each bone sits on its joint and turns about its own left-right axis by the
    // angle FigureRig gives, which is how the tests bend the same model.
    //
    // Rail contract:
    //   Joints  None (the simple figure): slide and lean only, the muzzle rides the slide. Any set of bones
    //           AvatarData lets through gets a transform each, so the mesh can be skinned to them, and the muzzle
    //           rides the bone the model names. Only a model with the figure's nine bones is bent
    //           (FigureRig.Jointed); any other is stiff.
    //   Pose    Slide is held within FigureFit's limits and the leans within FigureAnimator.MaxLean; a slide that
    //           is not a number is the resting one, a lean that is not a number is none. Joint angles are bounded
    //           by FigureRig.
    internal sealed class AvatarBody
    {
        private readonly Transform mSlide;
        private readonly Transform[] mBones;
        private readonly FigureRig mRig;
        private readonly float[] mAngles = new float[FigureRig.BoneCount];

        /// <summary>The whole figure: destroy this to take it away.</summary>
        public GameObject Root { get; }

        /// <summary>What a figure without joints hangs on.</summary>
        public Transform Slide => mSlide;

        /// <summary>One transform per bone of the model, in the model's order; none for a figure without joints.</summary>
        public Transform[] Bones => mBones;

        /// <summary>Where tool beams and ropes start.</summary>
        public Transform Muzzle { get; }

        /// <summary>muzzle: in the figure's own space, as modelled. joints: the model's, or null for a figure without any.</summary>
        public AvatarBody(string name, Transform parent, Vector3 muzzle, AvatarData joints)
        {
            Root = new GameObject(name);
            Root.transform.SetParent(parent, false);
            mSlide = Child("Slide", Root.transform, Vector3.zero);
            mRig = new FigureRig(joints);
            mBones = new Transform[joints != null ? joints.BoneCount : 0];
            for (int i = 0; i < mBones.Length; i++)
            {
                int p = joints.BoneParent[i];
                bool hangs = p >= 0 && p < i; // a bone hangs on an earlier one; anything else hangs on the slide
                mBones[i] = Child("Bone" + i, hangs ? mBones[p] : mSlide, hangs ? Head(joints, i) - Head(joints, p) : Head(joints, i));
            }
            bool rides = joints != null && joints.MuzzleBone >= 0 && joints.MuzzleBone < mBones.Length;
            Muzzle = Child("Muzzle", rides ? mBones[joints.MuzzleBone] : mSlide, rides ? muzzle - Head(joints, joints.MuzzleBone) : muzzle);
            Apply(FigureFit.Pose(FigureFit.DefaultSlide, 0f));
        }

        public void Apply(FigurePose pose)
        {
            Root.transform.localRotation = Quaternion.Euler(Lean(pose.LeanPitch), 0f, -Lean(pose.LeanRoll));
            mSlide.localPosition = new Vector3(0f, float.IsNaN(pose.Slide) ? FigureFit.DefaultSlide : Mathf.Clamp(pose.Slide, FigureFit.MinSlide, FigureFit.MaxSlide), 0f);
            if (!mRig.Jointed)
            {
                return;
            }
            mRig.Angles(pose, mAngles);
            for (int i = 0; i < FigureRig.BoneCount; i++)
            {
                mBones[i].localRotation = Quaternion.Euler(mAngles[i], 0f, 0f);
            }
        }

        private static float Lean(float degrees)
        {
            return float.IsNaN(degrees) ? 0f : Mathf.Clamp(degrees, -FigureAnimator.MaxLean, FigureAnimator.MaxLean);
        }

        private static Vector3 Head(AvatarData d, int bone)
        {
            return new Vector3(d.BoneHead[bone * 3], d.BoneHead[bone * 3 + 1], d.BoneHead[bone * 3 + 2]);
        }

        private static Transform Child(string name, Transform parent, Vector3 at)
        {
            Transform t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = at;
            return t;
        }
    }
}
