using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// A camera that's modelled on an aircraft: a globe, where the view turns around the middle and looks from the surface,
    /// or a window, where it stays in one spot just outside the glass.
    /// </summary>
    internal sealed class Lens
    {
        /// <summary>The part it's on, and breaks off with.</summary>
        public readonly string Part;
        /// <summary>From that part, in metres: the middle of the globe, or the window.</summary>
        public readonly Vector3 Place;
        /// <summary>Of the globe, or 0 for a window.</summary>
        public readonly float Radius;
        public readonly LensLimits Limits;
        /// <summary>How near it sees, in metres. The hull beside it is closer than in a seat, and would be cut open.</summary>
        public readonly float Nearest;

        private Lens(string part, Vector3 place, float radius, LensLimits limits, float nearest = SeatNearest)
        {
            Nearest = nearest;
            Part = part;
            Place = place;
            Radius = radius;
            Limits = limits;
        }

        private Lens Mirrored() => new Lens(Part, Vector3.Scale(Place, new Vector3(-1f, 1f, 1f)), Radius, Limits.Mirrored(), Nearest);

        /// <summary>The game's own for the view from a seat.</summary>
        private const float SeatNearest = 0.2f;
        private const float WindowNearest = 0.1f;

        /// <summary>To each side and down. For a camera behind a window.</summary>
        private const float WindowTurn = 45f;

        private static Lens Window(string part, float right, float up, float forward, params float[] top) =>
            new Lens(part, new Vector3(right, up, forward), 0f, LensLimits.Ahead(WindowTurn, WindowTurn, top), WindowNearest);

        /// <summary>One on each side of the nose.</summary>
        private static readonly Lens TarantulaRight = new Lens("floor_FF", new Vector3(1.723f, 0.349f, 1.684f), 0.254f,
            LensLimits.Right(89f, 33f, 61f, 71f, 75f, 77f, 78f, 78f, 77f, 75f, 71f, 58f, 24f, -55f,
                -60f, -60f, -60f, -60f, -60f, -60f, -60f, -60f, -60f, -60f, 33f, 61f), 0.05f);
        private static readonly Lens TarantulaLeft = TarantulaRight.Mirrored();

        /// <summary>
        /// Places and limits are measured in the game's models, the windows' 10 cm out from the glass. A globe turns as far as its surface is clear of the
        /// hull, and a window looks up until the hull is in the way. The Mercator, Alkyon and Darkreach have one on each
        /// side underneath, this is the right one.
        /// </summary>
        private static readonly Dictionary<string, Lens> Known = new Dictionary<string, Lens>
        {
            ["AttackHelo1"] = new Lens("nose", new Vector3(0f, -0.049f, 0.023f), 0.367f,
                LensLimits.Ahead(180f, 89f, -14f, -14f, -14f, -14f, -15f, -13f, 0f, 29f, 51f, 61f, 66f)),
            ["COIN"] = new Lens("nose", new Vector3(0f, -0.089f, 0.134f), 0.303f,
                LensLimits.Ahead(180f, 89f, -4f, -6f, -8f, -8f, -8f, -8f, -4f, 17f, 53f, 59f)),
            ["EW1"] = new Lens("nose", new Vector3(0f, -0.024f, 0.36f), 0.237f, LensLimits.Ahead(45f, 71f, -30f, -30f, -30f, -18f)),
            ["trainer"] = Window("nose", 0f, -0.206f, 0.731f, -45f, -44f, -41f, -37f),
            ["VTOLTrainer1"] = Window("cockpit_F", 0f, -0.996f, 0.497f, -7f, -12f, -17f, -21f),
            ["UtilityHelo1"] = Window("cockpit", 0f, -0.817f, 0.976f, -33f, -32f, -31f, -30f),
            ["CargoJet1"] = Window("cockpitFloor", 0.295f, -1.117f, -1.074f, -12f, -12f, -12f, -13f),
            ["FastBomber1"] = Window("nose", 0.546f, -0.583f, -0.089f, -5f),
            ["Darkreach"] = Window("nose", 0.78f, -0.899f, -1.164f, -8f),
        };

        /// <summary>
        /// Null for an aircraft this doesn't know, such as one from another mod. The Tarantula's side guns look through the
        /// globe on their side, everyone else in it through the right one.
        /// </summary>
        /// <param name="right">How far the gun faces right, less than 0 for left.</param>
        public static Lens? Of(Aircraft aircraft, bool sideways, float right) =>
            aircraft.definition.jsonKey == "QuadVTOL1" ? (sideways && right < 0f ? TarantulaLeft : TarantulaRight)
                : Known.TryGetValue(aircraft.definition.jsonKey, out Lens lens) ? lens : null;

        /// <summary>Its place on an aircraft, or null when that part is gone.</summary>
        public Transform? On(Aircraft aircraft)
        {
            UnitPart? found = CrewParts.Named(aircraft, Part);
            if (found == null)
                return null;
            Transform part = found.transform;
            string name = "NOMultiCrewTogether camera" + (Place.x < 0f ? " left" : "");
            Transform spot = part.Find(name);
            if (spot == null)
            {
                spot = new GameObject(name).transform;
                spot.SetParent(part, false);
                spot.localPosition = Place;
            }
            return spot;
        }
    }
}
