using System;
using System.Linq;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// How far a camera on the aircraft turns. In degrees from straight ahead, right and down counting up, as the game
    /// counts them. No game types, so it can be tested without the game.
    /// </summary>
    internal sealed class LensLimits
    {
        private const float Step = 15f;

        private readonly float facing;
        private readonly float side;
        private readonly float bottom;

        /// <summary>The highest it looks, for every 15 degrees from 180 left to 180 right.</summary>
        private readonly float[] top;

        private LensLimits(float facing, float side, float bottom, float[] top)
        {
            this.facing = facing;
            this.side = side;
            this.bottom = bottom;
            this.top = top;
        }

        /// <summary>The same to both sides, so the list goes from straight ahead to straight back, or as far as the camera turns.</summary>
        public static LensLimits Ahead(float side, float bottom, params float[] top)
        {
            float[] half = Enumerable.Range(0, 13).Select(i => top[Math.Min(i, top.Length - 1)]).ToArray();
            return new LensLimits(0f, side, bottom, half.Skip(1).Reverse().Concat(half).ToArray());
        }

        /// <summary>On the right side of the aircraft, with the whole list from 180 left to 180 right.</summary>
        public static LensLimits Right(float bottom, params float[] top) => new LensLimits(90f, 180f, bottom, top);

        /// <summary>The same camera on the other side.</summary>
        public LensLimits Mirrored() => new LensLimits(-facing, side, bottom, Enumerable.Reverse(top).ToArray());

        private float TopAt(float yaw)
        {
            float at = (Math.Max(-180f, Math.Min(180f, yaw)) + 180f) / Step;
            int i = Math.Min((int)at, top.Length - 2);
            return top[i] + (top[i + 1] - top[i]) * (at - i);
        }

        private static float Turn(float angle)
        {
            angle %= 360f;
            return angle > 180f ? angle - 360f : angle < -180f ? angle + 360f : angle;
        }

        public bool Allows(float yaw, float pitch) =>
            Math.Abs(Turn(yaw - facing)) <= side && pitch <= bottom && pitch >= TopAt(Turn(yaw));

        /// <summary>
        /// The same way if the camera can look there. Otherwise the nearer of turning less far and looking less high, so
        /// panning stops at the edge without tilting the view.
        /// </summary>
        public (float Yaw, float Pitch) Nearest(float yaw, float pitch)
        {
            yaw = Turn(yaw);
            pitch = Math.Min(pitch, bottom);
            if (Allows(yaw, pitch))
                return (yaw, pitch);

            float off = Turn(yaw - facing);
            float within = Math.Max(-side, Math.Min(side, off));
            float lowered = Math.Max(pitch, TopAt(Turn(facing + within)));
            // The first whole degree that's inside, then closer to the edge.
            float inside = Math.Abs(within);
            while (inside > 0f && !Allows(facing + Math.Sign(off) * inside, pitch))
                inside = Math.Max(0f, inside - 1f);
            bool canTurn = Allows(facing + Math.Sign(off) * inside, pitch);
            if (canTurn && inside < Math.Abs(within))
            {
                float outside = Math.Min(Math.Abs(within), inside + 1f);
                for (int i = 0; i < 8; i++)
                {
                    float middle = (inside + outside) / 2f;
                    if (Allows(facing + Math.Sign(off) * middle, pitch))
                        inside = middle;
                    else
                        outside = middle;
                }
            }
            // A degree sideways is less of a turn the further down or up it looks.
            float turned = (Math.Abs(off) - inside) * (float)Math.Cos(pitch * Math.PI / 180.0);
            return canTurn && turned <= lowered - pitch || lowered <= pitch
                ? (Turn(facing + Math.Sign(off) * inside), pitch)
                : (Turn(facing + within), lowered);
        }
    }
}
