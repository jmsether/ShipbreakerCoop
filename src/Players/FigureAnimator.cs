using System;

namespace ShipbreakerCoop
{
    /// <summary>What the animator is told each frame about one player.</summary>
    internal struct FigureInput
    {
        /// <summary>Where the player is in the world, metres.</summary>
        public float X, Y, Z;
        /// <summary>Which way the player faces: a rotation in the world.</summary>
        public float Qx, Qy, Qz, Qw;
        /// <summary>Free room above and below the player's point along the figure's up axis, metres (see FigureFit).</summary>
        public float RoomUp, RoomDown;
        /// <summary>A beam or a rope is coming out of the tool.</summary>
        public bool ToolActive;
        /// <summary>Seconds since the last step.</summary>
        public float Dt;
        /// <summary>The figure was not on screen until now: nothing carries over from before.</summary>
        public bool Restart;
    }

    // Brings one player's figure to life: one of these per player. Engine-free.
    //
    // The decision this owns: the pose for this frame. It starts from the still figure that FigureFit gives for the
    // room and adds movement on top: legs and free arm trail the way the player flies, the figure leans into its
    // travel and banks into turns, the tool arm hangs until a beam or rope is out, and everything drifts a little
    // while hovering. Speed and turning are worked out here, from where the player was a step ago.
    //
    // What movement may do, so that it never undoes the fit (the tests measure this on the model): legs only ever
    // bend further than the still figure's, never straighter; the lean turns the figure about the player's point
    // and is taken away as the room above or below runs out, over the same few frames the fit itself takes.
    //
    // Rail contract (every input is taken as it comes):
    //   Time    A step of no, negative or unknown time changes nothing. Long steps count as 0.1 s for easing.
    //   Place   A place or facing that is not a number, a first step or a Restart starts over: no speed, no
    //           turning, the figure fitted to its room at once. Otherwise the fit, and how far the figure may
    //           lean, are eased into, so a surface that comes or goes does not make the figure jump.
    //           A move faster than 25 m/s is not flying (the drawn place catching up after a gap in the reports):
    //           that step says nothing about speed or turning, so the limbs stay as they were.
    //   Jumps   Where the figure is drawn is the caller's; Jumped says when a report is too far off to glide to.
    //   Speed   Speed counts up to 2.5 m/s and turning up to 1.5 rad/s; beyond that nothing bends further.
    //   Output  Always finite, slide within FigureFit's limits, leans within MaxLean, joints within fixed limits.
    internal sealed class FigureAnimator
    {
        /// <summary>The furthest the figure leans, degrees.</summary>
        public const float MaxLean = 8f;

        private const float kFullSpeed = 2.5f;   // metres a second at which limbs and lean are at their fullest
        private const float kFullTurn = 1.5f;    // radians a second
        private const float kTeleport = 25f;     // metres a second: faster than this is not flying
        private const float kJump = 10f;         // metres between the figure and its player's report: further is not flying
        private const float kLongStep = 0.1f;
        private const float kSpeedEase = 0.25f;  // seconds for limbs to follow a change of speed
        private const float kTurnEase = 0.2f;
        private const float kFitEase = 0.1f;
        private const float kToolEase = 0.12f;
        private const float kLeanRoom = 0.25f;   // metres of spare room at which the lean is full
        private const float kSwayRate = 0.9f;    // radians a second: one drift of the legs takes seven seconds
        private const float kBreathRate = 0.6f;
        private const float kTwoPi = 6.2831855f;

        private bool mHasPlace;
        private float mX, mY, mZ;
        private float mQx, mQy, mQz, mQw = 1f;
        private float mRight, mUp, mForward; // speed in the player's own frame, eased
        private float mTurn;                 // turning to the right, eased
        private float mSlide = FigureFit.DefaultSlide, mTuck;
        private float mFree;                 // how much of its lean the room leaves the figure: none 0, all of it 1
        private float mTool;
        private float mSway, mBreath;
        private bool mPosed;
        private FigurePose mPose;

        /// <summary>seed: any number; players with different seeds do not drift in step.</summary>
        public FigureAnimator(int seed)
        {
            mSway = Wrap(seed * 1.7f);
            mBreath = Wrap(seed * 2.9f);
        }

        /// <summary>
        /// For whoever draws the figure gliding after the places reported: whether a player reported this far (metres)
        /// from where the figure is drawn has jumped there rather than flown. If so the figure is to be put there and
        /// the next step told to Restart. A distance that is not a number is a jump.
        /// </summary>
        public static bool Jumped(float dx, float dy, float dz)
        {
            return !(dx * dx + dy * dy + dz * dz <= kJump * kJump);
        }

        public FigurePose Step(FigureInput i)
        {
            bool timePassed = i.Dt > 0f && !float.IsInfinity(i.Dt);
            if (!timePassed && mPosed && !i.Restart)
            {
                return mPose;
            }
            float step = timePassed ? Math.Min(i.Dt, kLongStep) : 0f;

            bool placed = Finite(i.X) && Finite(i.Y) && Finite(i.Z);
            double length = Math.Sqrt((double)i.Qx * i.Qx + (double)i.Qy * i.Qy + (double)i.Qz * i.Qz + (double)i.Qw * i.Qw);
            bool facing = length > 1e-6 && !double.IsInfinity(length); // not a number fails both
            float qx = facing ? (float)(i.Qx / length) : 0f, qy = facing ? (float)(i.Qy / length) : 0f, qz = facing ? (float)(i.Qz / length) : 0f, qw = facing ? (float)(i.Qw / length) : 1f;
            float fitSlide, fitTuck;
            FigureFit.Fit(i.RoomUp, i.RoomDown, out fitSlide, out fitTuck);

            bool startOver = i.Restart || !mHasPlace || !placed || !facing || !timePassed;
            if (startOver)
            {
                mRight = mUp = mForward = mTurn = 0f;
                mSlide = fitSlide;
                mTuck = fitTuck;
                mTool = i.ToolActive ? 1f : 0f;
            }
            else
            {
                double dx = (double)i.X - mX, dy = (double)i.Y - mY, dz = (double)i.Z - mZ;
                if (Math.Sqrt(dx * dx + dy * dy + dz * dz) / i.Dt <= kTeleport) // faster tells nothing about flying
                {
                    float right, up, forward;
                    Unturn(qx, qy, qz, qw, (float)(dx / i.Dt), (float)(dy / i.Dt), (float)(dz / i.Dt), out right, out up, out forward);
                    // The turn since the last step, in the player's own frame: its part about the up axis.
                    float ty = mQw * qy - mQy * qw - mQz * qx + mQx * qz;
                    float tw = mQw * qw + mQx * qx + mQy * qy + mQz * qz;
                    float turn = Limit(2f * (tw < 0f ? -ty : ty) / i.Dt, 2f * kFullTurn);
                    float ease = Ease(step, kSpeedEase);
                    mRight += (Limit(right, 2f * kFullSpeed) - mRight) * ease;
                    mUp += (Limit(up, 2f * kFullSpeed) - mUp) * ease;
                    mForward += (Limit(forward, 2f * kFullSpeed) - mForward) * ease;
                    mTurn += (turn - mTurn) * Ease(step, kTurnEase);
                }
                mSlide += (fitSlide - mSlide) * Ease(step, kFitEase);
                mTuck += (fitTuck - mTuck) * Ease(step, kFitEase);
                mTool += ((i.ToolActive ? 1f : 0f) - mTool) * Ease(step, kToolEase);
            }
            // The lean, as far as there is spare room above and below for the figure, as it now stands, to tip in.
            float spare = Math.Min(FigureFit.Room(i.RoomUp) - (mSlide + FigureFit.Top), FigureFit.Room(i.RoomDown) + mSlide + FigureFit.Bottom(mTuck));
            float free = FigureFit.Unit(spare / kLeanRoom);
            mFree = startOver ? free : mFree + (free - mFree) * Ease(step, kFitEase);
            mHasPlace = placed && facing;
            if (mHasPlace)
            {
                mX = i.X;
                mY = i.Y;
                mZ = i.Z;
                mQx = qx;
                mQy = qy;
                mQz = qz;
                mQw = qw;
            }
            mSway = Wrap(mSway + step * kSwayRate);
            mBreath = Wrap(mBreath + step * kBreathRate);
            mPose = Compose();
            mPosed = true;
            return mPose;
        }

        private FigurePose Compose()
        {
            FigurePose p = FigureFit.Pose(mSlide, mTuck);
            float f = Limit(mForward / kFullSpeed, 1f), r = Limit(mRight / kFullSpeed, 1f), u = Limit(mUp / kFullSpeed, 1f), w = Limit(mTurn / kFullTurn, 1f);
            float ahead = Math.Max(0f, f), back = Math.Max(0f, -f), sink = Math.Max(0f, -u);

            // Legs: heels trail when flying forward, knees come up when backing or sinking, the outer leg trails in a
            // turn, the far leg lifts when flying sideways. All of it is added bend; rising has nothing to add.
            float knees = 28f * ahead + 12f * sink + 6f * Math.Abs(r);
            float hips = 20f * back + 12f * sink;
            p.KneeR = Math.Min(FigureFit.MaxKnee, p.KneeR + knees + 10f * Math.Max(0f, -w) + 3f * (1f + Sin(mSway)));
            p.KneeL = Math.Min(FigureFit.MaxKnee, p.KneeL + knees + 10f * Math.Max(0f, w) + 3f * (1f + Sin(mSway + 2.1f)));
            p.HipR = Math.Min(FigureFit.MaxHip, p.HipR + hips + 8f * Math.Max(0f, -r) + 2f * (1f + Sin(mBreath + 0.7f)));
            p.HipL = Math.Min(FigureFit.MaxHip, p.HipL + hips + 8f * Math.Max(0f, r) + 2f * (1f + Sin(mBreath + 3f)));

            // The free arm trails the travel; the tool arm hangs until something comes out of the tool.
            float hang = 1f - mTool;
            p.ShoulderL = Limit(-18f * f + 5f * Sin(mBreath + 1.3f), 30f);
            p.ElbowL = Limit(10f * ahead + 8f * Math.Abs(w) + 4f * Sin(mSway + 0.4f), 35f);
            p.ShoulderR = hang * (-12f - 6f * f) + 1.5f * Sin(mBreath);
            p.ElbowR = hang * -14f + 2f * Sin(mSway + 1f);

            p.LeanPitch = mFree * 7f * f;
            p.LeanRoll = mFree * Limit(6f * r + 3f * w, MaxLean);
            return p;
        }

        /// <summary>A world direction seen in the frame of a player facing q (q is of length 1).</summary>
        private static void Unturn(float qx, float qy, float qz, float qw, float x, float y, float z, out float right, out float up, out float forward)
        {
            // v + 2w (u x v) + 2 u x (u x v), with u = -(qx, qy, qz): the turn by q, undone.
            float ux = -qx, uy = -qy, uz = -qz;
            float cx = uy * z - uz * y, cy = uz * x - ux * z, cz = ux * y - uy * x;
            right = x + 2f * (qw * cx + uy * cz - uz * cy);
            up = y + 2f * (qw * cy + uz * cx - ux * cz);
            forward = z + 2f * (qw * cz + ux * cy - uy * cx);
        }

        private static bool Finite(float x)
        {
            return !float.IsNaN(x) && !float.IsInfinity(x);
        }

        /// <summary>Into -limit..limit; not a number is 0.</summary>
        private static float Limit(float x, float limit)
        {
            return x > -limit ? Math.Min(x, limit) : (x <= -limit ? -limit : 0f);
        }

        /// <summary>The share of the way to go in a step, for an easing time.</summary>
        private static float Ease(float step, float time)
        {
            return 1f - (float)Math.Exp(-step / time);
        }

        private static float Sin(float x)
        {
            return (float)Math.Sin(x);
        }

        private static float Wrap(float angle)
        {
            float a = angle % kTwoPi;
            return a < 0f ? a + kTwoPi : a;
        }
    }
}
