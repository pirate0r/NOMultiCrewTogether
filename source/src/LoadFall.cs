using System;
using System.Collections.Generic;
using System.Numerics;

namespace NOMultiCrewTogether
{
    /// <summary>The parachutes on a dropped load, as the game's CargoDeploymentSystem and Parachute have them. All the same, so one stands for each.</summary>
    internal sealed class LoadChutes
    {
        public int Count;
        /// <summary>
        /// How many times the load has all of them. The game gives a container one lot as it's made (Container.InitializeUnit)
        /// and another for the drop (RpcAirdrop), so it sinks half as fast as a vehicle.
        /// </summary>
        public int Sets = 1;
        /// <summary>From the drop until they come out, in seconds.</summary>
        public float Delay;
        public float CanopyMass, Spring, Slack, OpenRate;
        /// <summary>Of one, fully open.</summary>
        public float MaxDrag;
        /// <summary>How much of MaxDrag there is when it's this far open, 0 to 1.</summary>
        public Func<float, float> Drag = open => open;
    }

    /// <summary>
    /// Where a dropped load comes down: the game's own steps for the load and its parachutes, at its own step length. The
    /// parachutes push each other apart evenly, which moves the load nowhere, so they're followed as one. The wind is
    /// without its gusts, because those can't be known ahead. Apart from the game, so it can be tested.
    /// </summary>
    internal static class LoadFall
    {
        public const float Gravity = 9.81f;
        /// <summary>In seconds: a fall is followed this long, then there is no landing point. A container under its parachutes comes about 3000 m down in that time.</summary>
        private const float LongestFall = 600f;

        /// <param name="step">The game's fixed time step.</param>
        /// <param name="density">Of the air, by height.</param>
        /// <param name="ground">Where the line from the first to the second point meets the ground, or null.</param>
        /// <param name="checkEvery">How long a line is given to ground, in seconds.</param>
        /// <param name="drag">Of the load itself in the air, for the square of its speed. Only containers have any.</param>
        /// <returns>Null when it doesn't come down.</returns>
        public static (Vector3 Place, float Time)? Land(Vector3 place, Vector3 velocity, float mass, LoadChutes? chutes, Vector3 wind, float step,
            Func<float, float> density, Func<Vector3, Vector3, Vector3?> ground, float drag = 0f, float checkEvery = 0.5f)
        {
            // From where it started, and the parachute from the load: small numbers, as adding small steps to a place far out
            // on the map would round them off.
            Vector3 start = place, fallen = Vector3.Zero, line = Vector3.Zero;
            Vector3 canopyVelocity = velocity, last = place;
            float open = 0f, time = 0f, checkedAt = 0f;
            int steps = 0;
            bool deployed = false;
            // Both are looked up in the game's curves, which takes most of the time, so not on every step.
            float air = 0f, chuteDrag = 0f, lookedUp = -1f;
            while (time < LongestFall)
            {
                Vector3 through = velocity - wind;
                Vector3 force = -through * (through.Length() * drag);
                // They come out between two steps, and pull from the next one.
                if (chutes != null && chutes.Count > 0 && time > chutes.Delay + step * 0.5f)
                {
                    if (!deployed)
                    {
                        deployed = true;
                        canopyVelocity = velocity;
                        line = Unit(velocity) * -2f;
                    }
                    float length = line.Length();
                    Vector3 along = length > 1e-5f ? line / length : Vector3.Zero;
                    float tension = Math.Max(length - chutes.Slack, 0f) * chutes.Spring;
                    Vector3 past = canopyVelocity - wind;
                    float speed = past.Length();
                    if (steps % 6 == 0 || lookedUp < 0f)
                        air = density(place.Y);
                    if (open != lookedUp)
                        chuteDrag = chutes.Drag(lookedUp = open);
                    Vector3 pull = -Vector3.UnitY * (chutes.CanopyMass * Gravity) - along * tension
                        - past * (chutes.MaxDrag * chuteDrag * air);
                    open = Math.Min(open + Math.Min(speed * 0.03f, chutes.OpenRate) * step, 1f);
                    force += along * (Math.Min(tension, mass * 200f) * chutes.Count * chutes.Sets);
                    canopyVelocity += pull / chutes.CanopyMass * step;
                    line += canopyVelocity * step;
                    // The game also moves the picture of the parachute 1 m/s down and to the side it leans, and with it the parachute.
                    // Several lean away from each other, so only a lone one is moved sideways.
                    line -= Vector3.UnitY * step;
                    if (chutes.Count == 1)
                        line += Flat(line + Unit(wind)) * step;
                }
                velocity += (force / mass - Vector3.UnitY * Gravity) * step;
                line -= velocity * step;
                fallen += velocity * step;
                place = start + fallen;
                time = ++steps * step;
                if (time - checkedAt < checkEvery)
                    continue;
                if (ground(last, place) is Vector3 hit)
                {
                    float whole = Vector3.Distance(last, place);
                    return (hit, checkedAt + (whole > 0f ? Vector3.Distance(last, hit) / whole : 0f) * (time - checkedAt));
                }
                last = place;
                checkedAt = time;
            }
            return null;
        }

        /// <summary>
        /// How fast something rises, from all of its values: the slope of the line that fits them best. Noise in one of them
        /// counts for little, where the first and the last alone would pass it on in full.
        /// </summary>
        public static float Slope(IReadOnlyCollection<(float At, float Value)> values)
        {
            float at = 0f, value = 0f, both = 0f, spread = 0f;
            foreach ((float x, float y) in values)
            {
                at += x / values.Count;
                value += y / values.Count;
            }
            foreach ((float x, float y) in values)
            {
                both += (x - at) * (y - value);
                spread += (x - at) * (x - at);
            }
            return spread > 0f ? both / spread : 0f;
        }

        /// <summary>To the right seen from above, by an angle in radians.</summary>
        public static Vector3 Turn(Vector3 of, float by)
        {
            float sin = (float)Math.Sin(by), cos = (float)Math.Cos(by);
            return new Vector3(of.X * cos + of.Z * sin, of.Y, of.Z * cos - of.X * sin);
        }

        private static Vector3 Unit(Vector3 of) => of.LengthSquared() > 1e-10f ? Vector3.Normalize(of) : Vector3.Zero;

        private static Vector3 Flat(Vector3 of) => Unit(new Vector3(of.X, 0f, of.Z));
    }
}
