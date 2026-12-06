using System;

namespace ShipbreakerCoop
{
    /// <summary>
    /// How the figure is held. The player's point is the middle of their collision ball; up, right and forward are
    /// that player's own.
    /// </summary>
    internal struct FigurePose
    {
        /// <summary>Metres the figure's origin (its eyes) sits above the player's point.</summary>
        public float Slide;
        /// <summary>Degrees the whole figure is tipped about the player's point: head forward is positive.</summary>
        public float LeanPitch;
        /// <summary>Degrees the whole figure is tipped about the player's point: head to the right is positive.</summary>
        public float LeanRoll;
        /// <summary>Flexion in degrees from a straight leg.</summary>
        public float HipR, KneeR, HipL, KneeL;
        /// <summary>Degrees added to the arm as modelled: a hand swinging forward or up is positive.</summary>
        public float ShoulderR, ElbowR, ShoulderL, ElbowL;
    }

    // Fits the figure into the free room above and below the player. Engine-free.
    //
    // The decision this owns: the player is a ball of 0.32 m, the figure is 1.8 m tall, so the figure sticks out of
    // the ball and, next to a floor or a ceiling, through it. Given how much room there is along the figure's up
    // axis, this says how far to tuck the legs and where to slide the figure along that axis so that it sticks
    // through as little as it can: legs first, then the slide; when even the tucked figure does not fit between
    // two surfaces, what is left over is shared between them. Forward and sideways are not looked at.
    //
    // Rail contract: room is metres from the player's point to the nearest surface, any float: not a number and
    // negative count as none, anything beyond OpenRoom as open. Slide and tuck are continuous in both rooms (no
    // jumps) and always within MinSlide..MaxSlide and 0..1. Open room on both sides gives the resting figure:
    // DefaultSlide, tuck 0. The numbers about the figure (Top, BottomRelaxed, BottomTucked) are measured on the
    // model; the tests hold them against it.
    internal static class FigureFit
    {
        /// <summary>The top of the helmet, metres above the figure's origin.</summary>
        public const float Top = 0.205f;
        /// <summary>The lowest point (the right boot's sole) below the figure's origin with the legs relaxed, and fully tucked.</summary>
        public const float BottomRelaxed = -1.545f;
        public const float BottomTucked = -1.195f;
        /// <summary>Where the figure rests: the player's point is at its chest, which keeps every part as near to the ball as it gets.</summary>
        public const float DefaultSlide = 0.45f;
        /// <summary>
        /// At MinSlide the figure's eyes are on the player's point, where they were before there was a fit. At MaxSlide a
        /// tucked figure standing on a floor goes 0.1 m through it; sliding further would take the figure, and the hand
        /// its beams start from, too far from where the player really is.
        /// </summary>
        public const float MinSlide = 0f;
        public const float MaxSlide = 0.78f;
        public const float OpenRoom = 2f;
        public const float MaxHip = 125f;
        public const float MaxKnee = 150f;

        private const float kRelaxedHip = 60f, kRelaxedKnee = 90f, kTuckedHip = 110f, kTuckedKnee = 140f;
        private const float kLeftHip = 6f, kLeftKnee = 8f; // the left leg is bent a little more, as the model's was

        /// <summary>Room as the rule takes it: none for a bad reading, capped at OpenRoom.</summary>
        public static float Room(float metres)
        {
            return metres > 0f ? Math.Min(metres, OpenRoom) : 0f;
        }

        /// <summary>The figure's lowest point below its origin for a tuck of 0..1.</summary>
        public static float Bottom(float tuck)
        {
            return BottomRelaxed + (BottomTucked - BottomRelaxed) * Unit(tuck);
        }

        public static void Fit(float roomUp, float roomDown, out float slide, out float tuck)
        {
            float up = Room(roomUp), down = Room(roomDown);
            float highest = up - Top;                                    // the highest slide that clears what is above
            float prefer = Clamp(Math.Min(DefaultSlide, highest), MinSlide, MaxSlide);
            tuck = Unit((-down - BottomRelaxed - prefer) / (BottomTucked - BottomRelaxed));
            float lowest = -down - Bottom(tuck);                         // the lowest slide that clears what is below
            float wanted = lowest <= highest ? Math.Max(Math.Min(DefaultSlide, highest), lowest) : (lowest + highest) / 2f;
            slide = Clamp(wanted, MinSlide, MaxSlide);
        }

        /// <summary>The still figure for a slide and a tuck: upright, arms as modelled.</summary>
        public static FigurePose Pose(float slide, float tuck)
        {
            float t = Unit(tuck);
            float hip = kRelaxedHip + (kTuckedHip - kRelaxedHip) * t, knee = kRelaxedKnee + (kTuckedKnee - kRelaxedKnee) * t;
            return new FigurePose
            {
                Slide = float.IsNaN(slide) ? DefaultSlide : slide,
                HipR = hip,
                KneeR = knee,
                HipL = Math.Min(MaxHip, hip + kLeftHip),
                KneeL = Math.Min(MaxKnee, knee + kLeftKnee)
            };
        }

        /// <summary>Into 0..1; not a number is 0.</summary>
        public static float Unit(float x)
        {
            return x > 0f ? Math.Min(x, 1f) : 0f;
        }

        private static float Clamp(float x, float low, float high)
        {
            return x > low ? Math.Min(x, high) : low;
        }
    }
}
