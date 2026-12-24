using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The cargo bay of the Mercator, the Ibis and the Tarantula seen from its upper left, looking back over the loads at the
    /// ramp, for whoever has the cargo and looks through the floor camera, with a list of what's loaded under it.
    /// It draws the scene a second time, so only while it shows.
    /// </summary>
    internal static class BayCamera
    {
        // The Mercator's spot, of the hold, in metres: past its front end, below its height and left of its middle, and how far
        // down and to the right it looks from straight back. Read from the Mercator's
        // mesh: the front wall is 0.5 m past the end of the hold, so no load reaches the camera, and the front 5 m have a roof
        // 0.75 m lower than the rest, which is 0.4 m above it.
        // The wall on the left is 0.6 m away.
        private const float PastFront = 0.33f, BelowTop = 1.175f, Left = 2.6f, Down = 15f, Across = 20f;
        // The spots in the other two, in the aircraft's own space: metres right, up and forward from its middle, and how far to
        // the right and down it looks from straight back, in degrees. Measured from each model.
        // Ibis: upper left of the cabin behind the door gun position, 1.5 m above the floor and 2.4 m ahead of the front load point.
        // Tarantula: upper left front corner of the hold, 0.4 m behind the front wall and under the lower front ceiling, almost
        // 5 m ahead of the front load point.
        private static readonly Dictionary<string, (Vector3 Place, float Across, float Down)> Spots = new Dictionary<string, (Vector3 Place, float Across, float Down)>
        {
            ["UtilityHelo1"] = (new Vector3(-0.8f, -0.55f, 2.4f), 15f, 15f),
            ["QuadVTOL1"] = (new Vector3(-1.5f, -1.5f, 9f), 12f, 14f),
        };
        private const float FieldOfView = 60f;
        // The picture, in parts of the screen's height.
        private const float Height = 0.28f, Wide = 16f / 9f;

        private static readonly AccessTools.FieldRef<UnitCargo, List<CarriedUnit>> LoadsOf = AccessTools.FieldRefAccess<UnitCargo, List<CarriedUnit>>("carriedUnits");

        private static Camera? eye;
        private static RenderTexture? picture;
        private static UnitCargo? at;
        private static float wantedAt = float.NegativeInfinity;

        /// <summary>Of an aircraft whose bay is modelled inside: the Mercator, the Ibis and the Tarantula. The others haven't been looked at.</summary>
        private static bool HasInside(Aircraft aircraft) => aircraft.definition.jsonKey == "CargoJet1" || Spots.ContainsKey(aircraft.definition.jsonKey);

        /// <summary>Draws the picture of that hold and the list, with their bottom left corner there.</summary>
        public static void Draw(Aircraft aircraft, WeaponStation station, UnitCargo cargo, float x, float bottom, float line, System.Action<float, float, string, bool> text)
        {
            // The next to go first: the game drops the rearmost of the first hold that still has any.
            List<string> loads = station.Weapons.OfType<UnitCargo>().Where(hold => hold != null && hold.IsAttached())
                .SelectMany(hold => LoadsOf(hold).Where(load => load != null).OrderBy(load => load.transform.localPosition.z))
                .Select(load => load.GetDefinition().unitName).ToList();
            float height = Screen.height * Height, width = height * Wide;
            // Many small ones: as many as leave the picture on the screen.
            int most = Mathf.Max(2, Mathf.FloorToInt((bottom - height - line * 1.4f) / line));
            if (loads.Count > most)
            {
                int more = loads.Count - most + 1;
                loads.RemoveRange(most - 1, more);
                loads.Add($"and {more} more");
            }
            float top = bottom - loads.Count * line;
            for (int i = 0; i < loads.Count; i++)
                text(x, top + i * line, (i == 0 ? "> " : "   ") + loads[i], i == 0);

            if (!HasInside(aircraft))
                return;
            wantedAt = Time.unscaledTime;
            if (!Look(aircraft, cargo, Mathf.RoundToInt(width), Mathf.RoundToInt(height)))
                return;
            var area = new Rect(x, top - height - line * 0.4f, width, height);
            GUI.color = Color.white;
            // Without blending, because what a camera leaves in the picture's alpha means nothing here.
            GUI.DrawTexture(area, picture, ScaleMode.StretchToFill, false);
            GUI.color = NuclearOption.UIStyleSystem.ThemeManager.Active.ColorTheme.AllClear;
            HudLines.Frame(area);
        }

        /// <returns>Whether there's a picture already. The first comes a frame after it's asked for.</returns>
        private static bool Look(Aircraft aircraft, UnitCargo cargo, int width, int height)
        {
            bool drawn = eye != null && at == cargo && picture != null && picture.width == width && picture.height == height;
            if (drawn)
                return true;
            Stop();
            Camera view = SceneSingleton<CameraStateManager>.i.mainCamera;
            picture = new RenderTexture(width, height, 24) { name = "NOMultiCrewTogether cargo bay" };
            var holder = new GameObject("NOMultiCrewTogether bay camera");
            holder.transform.SetParent(cargo.transform, false);
            eye = holder.AddComponent<Camera>();
            eye.CopyFrom(view);
            // After CopyFrom, which takes the place as well.
            if (Spots.TryGetValue(aircraft.definition.jsonKey, out var spot))
            {
                holder.transform.position = aircraft.transform.TransformPoint(spot.Place);
                holder.transform.rotation = aircraft.transform.rotation * Quaternion.Euler(spot.Down, 180f - spot.Across, 0f);
            }
            else
            {
                Vector3 hold = cargo.CargoLimits.dimensions;
                holder.transform.localPosition = new Vector3(-Left, hold.y - BelowTop, hold.z * 0.5f + PastFront);
                holder.transform.localRotation = Quaternion.Euler(Down, 180f - Across, 0f);
            }
            eye.cullingMask &= ~(PhysicsLayers.UIMask.value | PhysicsLayers.HUDMask.value);
            eye.targetTexture = picture;
            eye.rect = new Rect(0f, 0f, 1f, 1f);
            eye.fieldOfView = FieldOfView;
            eye.nearClipPlane = 0.1f;
            eye.depth = view.depth - 1f;
            at = cargo;
            return false;
        }

        /// <summary>Every frame. It goes when it's no longer drawn.</summary>
        public static void Update()
        {
            if (picture != null && Time.unscaledTime - wantedAt > 0.5f)
                Stop();
        }

        private static void Stop()
        {
            if (eye != null)
                Object.Destroy(eye.gameObject);
            if (picture != null)
            {
                picture.Release();
                Object.Destroy(picture);
            }
            eye = null;
            picture = null;
            at = null;
        }
    }
}
