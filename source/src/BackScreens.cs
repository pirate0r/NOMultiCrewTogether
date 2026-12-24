using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The Medusa's back seats each have a big screen with a small one above it and a smaller one below on the outside, which
    /// in the game only glow. They get the front screens' pictures, which the game draws together on one texture: the radar
    /// on the big one, the status on the one above, and the small flight instrument on the one below (the
    /// selected weapon is in the status picture). On this player's own or crewed Medusa only, where the game or the mod runs those screens. Each PC has one
    /// picture, so everyone sees their own targets on them, as on the front screens.
    /// The glow itself: about four times as bright as the one in front, which makes the crew's own
    /// screens hard to read. They're part of the rear cockpit's interior and borrow the material of a navigation light. This
    /// gives every Medusa one copy of it as bright as the front screen, and leaves the real lights alone.
    /// </summary>
    internal static partial class BackScreens
    {
        private const string Medusa = "EW1";
        private const string Interior = "cockpit_R_int";
        private const string Borrowed = "navlight_R";

        private static Material? dimmed;
        private static Color colour;

        private const string Front = "targetScreen";
        private const string Made = "NOMultiCrewTogether back screen";

        /// <summary>The left seat's screens, from the aircraft's middle in metres, as seen from the seat: lower left, lower right, upper right, upper left.</summary>
        private static readonly Vector3[] Bottom =
            { new Vector3(-0.7644f, 0.8424f, 6.7273f), new Vector3(-0.1995f, 0.8424f, 6.7273f), new Vector3(-0.1995f, 1.2116f, 6.7895f), new Vector3(-0.7644f, 1.2116f, 6.7895f) };
        private static readonly Vector3[] Top =
            { new Vector3(-0.5541f, 1.2571f, 6.8134f), new Vector3(-0.2181f, 1.2571f, 6.8134f), new Vector3(-0.2181f, 1.4474f, 6.7124f), new Vector3(-0.5541f, 1.4474f, 6.7124f) };

        private static readonly Vector3[] Low =
            { new Vector3(-0.7523f, 0.6317f, 6.7121f), new Vector3(-0.4978f, 0.6317f, 6.7121f), new Vector3(-0.4978f, 0.7718f, 6.7121f), new Vector3(-0.7523f, 0.7718f, 6.7121f) };

        /// <summary>Where the front screens' pictures are on their texture: left, bottom, right, top.</summary>
        private static readonly Vector4 Radar = new Vector4(0.0003f, 0.2542f, 0.5596f, 0.9998f);
        private static readonly Vector4 Status = new Vector4(0.5555f, 0.2542f, 0.9992f, 0.9998f);
        /// <summary>Heading, airspeed, horizon, climb rate and radar altitude, between the front seats.</summary>
        private static readonly Vector4 Flight = new Vector4(0.4348f, 0.0005f, 0.5843f, 0.2516f);

        /// <summary>The pictures keep their shape: the front ones are 0.292 by 0.184 m and 0.219 by 0.177 m. The rest of the screen is black.</summary>
        private const float RadarShape = 0.292f / 0.184f;
        private const float StatusShape = 0.219f / 0.177f;
        /// <summary>The front one is 0.1315 by 0.0936 m.</summary>
        private const float FlightShape = 0.1315f / 0.0936f;

        private static Aircraft? showing;
        private static readonly List<Renderer> pictures = new List<Renderer>();
        private static Renderer? front;

        /// <summary>
        /// A try-out: the big back screens show a map in place of the radar picture while this is on. The game draws its map
        /// flat over the monitor, which a screen in the cockpit can't show, so this draws its own a few times a second:
        /// the game's map picture with the aircraft in the middle and north up, the icons the game's map has, where it
        /// has them, and the place the AI pilot was sent. The width shown, the size of the marks and how often it's drawn
        /// are this mod's numbers.
        /// </summary>
        public static bool ShowMap;

        private const float ChartAcross = 50000f;
        private const float ChartEvery = 0.2f;
        private const int ChartWidth = 768, ChartHeight = 512;
        private const float IconSize = 18f, PointSize = 12f;

        private static readonly List<Renderer> radars = new List<Renderer>();
        private static readonly List<Renderer> maps = new List<Renderer>();
        private static RenderTexture? chart;
        private static Material? chartMaterial;
        private static float chartDrawn;

        /// <summary>
        /// The map takes the mouse while the crew window is open, which is when the mouse is free. The
        /// wheel changes the width shown, a drag with the left button moves it away from the aircraft, and a right-click
        /// sends the AI pilot there as on the big map. The narrowest width and the step of the wheel are this mod's numbers.
        /// </summary>
        private const float ChartNarrowest = 5000f;
        private const float WheelStep = 0.8f;
        private static float across = ChartAcross;
        private static Vector2 moved;
        private static float span;
        private static Vector2 held;
        private static bool holding;

        /// <summary>Whether the map has been moved off the aircraft or zoomed.</summary>
        public static bool MapMoved => moved != Vector2.zero || across != ChartAcross;

        public static void CentreMap()
        {
            moved = Vector2.zero;
            across = ChartAcross;
            chartDrawn = 0f;
        }

        public static bool IsMedusa(Aircraft aircraft) => aircraft != null && aircraft.definition != null && aircraft.definition.jsonKey == Medusa;

        /// <summary>The rear cockpit whose glow is off while the pictures cover it, and where the glow is among its materials.</summary>
        private static Renderer? unlit;
        private static int glow;

        /// <summary>Every frame, for the screens' power and the game's broken-camera picture.</summary>
        public static void Update()
        {
            Aircraft? aboard = CrewView.Crewed;
            if (aboard == null && GameManager.GetLocalAircraft(out Aircraft own))
                aboard = own;
            if (aboard != null && (aboard.definition == null || aboard.definition.jsonKey != Medusa || aboard.disabled))
                aboard = null;
            if (aboard != showing)
            {
                foreach (Renderer picture in pictures.Where(p => p != null))
                    picture.transform.parent.gameObject.SetActive(false);
                pictures.Clear();
                radars.Clear();
                maps.Clear();
                cornersOf.Clear();
                front = null;
                Glow(true);
                showing = aboard;
                if (aboard != null)
                    CrewScreens.Try("back screens", () => Show(aboard));
            }
            if (showing == null)
                return;
            bool on = front != null && !(front.GetComponentInParent<UnitPart>() is UnitPart part && part.IsDetached());
            foreach (Renderer picture in pictures)
            {
                if (picture == null)
                    continue;
                picture.enabled = on;
                if (on && picture.sharedMaterial != front!.sharedMaterial)
                    picture.sharedMaterial = front.sharedMaterial;
            }
            bool map = on && ShowMap && Chart();
            foreach (Renderer radar in radars.Where(r => r != null))
                radar.enabled = on && !map;
            foreach (Renderer shown in maps.Where(m => m != null))
            {
                shown.enabled = map;
                if (map && shown.sharedMaterial != chartMaterial)
                    shown.sharedMaterial = chartMaterial;
            }
            mapOn = map;
            if (map)
                CrewScreens.Try("back screen map mouse", Mouse);
            else
                holding = false;
            if (map && Time.unscaledTime - chartDrawn >= ChartEvery)
            {
                chartDrawn = Time.unscaledTime;
                CrewScreens.Try("back screen map", () => DrawChart(showing));
            }
        }

        private static void Show(Aircraft aircraft)
        {
            // Not under the aircraft where this PC simulates it: the pilot's own, and the host's for one the AI flies.
            Renderer[] all = CrewParts.All<Renderer>(aircraft).ToArray();
            front = all.FirstOrDefault(r => r.name == Front);
            Renderer? interior = all.FirstOrDefault(r => r.name == Interior);
            // Where the rear cockpit is on the aircraft when nothing bends: the parts of a simulated one move a little.
            Aircraft? model = aircraft.definition.unitPrefab == null ? null : aircraft.definition.unitPrefab.GetComponent<Aircraft>();
            Transform? rest = model == null ? null : model.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name == Interior)?.transform;
            if (front == null || interior == null || rest == null)
            {
                front = null;
                return;
            }
            Material black = interior.sharedMaterials[0];
            Transform part = interior.transform;
            // The plates sit just in front of the glow, which showed past their edges as a green line. Every glowing
            // screen has a plate.
            unlit = interior;
            glow = Array.FindIndex(interior.sharedMaterials, m => m != null && m == dimmed);
            Glow(false);
            Vector3 ahead = rest.InverseTransformDirection(model!.transform.forward);
            Vector3[] At(Vector3[] corners) => corners.Select(c => rest.InverseTransformPoint(model.transform.TransformPoint(c))).ToArray();
            foreach (float side in new[] { 1f, -1f })
            {
                Vector3[] big = At(Mirror(Bottom, side));
                Renderer radar = Screen(part, black, big, ahead, Radar, RadarShape, "bottom " + side);
                pictures.Add(radar);
                radars.Add(radar);
                maps.Add(Whole(radar.transform.parent, big, ahead));
                pictures.Add(Screen(part, black, At(Mirror(Top, side)), ahead, Status, StatusShape, "top " + side));
                pictures.Add(Screen(part, black, At(Mirror(Low, side)), ahead, Flight, FlightShape, "low " + side));
            }
        }

        /// <summary>On this one aircraft only: the prefab and every other Medusa keep the glow.</summary>
        private static void Glow(bool on)
        {
            if (unlit != null && glow > 0 && dimmed != null)
            {
                Material[] materials = unlit.sharedMaterials;
                if (glow < materials.Length)
                {
                    materials[glow] = on ? dimmed : materials[0];
                    unlit.sharedMaterials = materials;
                }
            }
            if (on)
                unlit = null;
        }

        private static Vector3[] Mirror(Vector3[] corners, float side) =>
            side > 0f ? corners : new[] { corners[1], corners[0], corners[3], corners[2] }.Select(c => new Vector3(-c.x, c.y, c.z)).ToArray();

        /// <summary>A black plate over the glow, and the picture on it, both just in front of the screen.</summary>
        /// <param name="local">The corners, from the rear cockpit's interior.</param>
        /// <param name="ahead">The aircraft's nose from there.</param>
        private static Renderer Screen(Transform part, Material black, Vector3[] local, Vector3 ahead, Vector4 area, float shape, string label)
        {
            string name = Made + " " + label;
            Transform? made = part.Find(name);
            if (made != null)
            {
                made.gameObject.SetActive(true);
                return made.GetChild(0).GetComponent<Renderer>();
            }
            Vector3 across = local[1] - local[0], up = local[3] - local[0];
            Vector3 toSeat = Vector3.Cross(up, across).normalized;
            if (Vector3.Dot(toSeat, ahead) > 0f)
                toSeat = -toSeat;

            var plate = new GameObject(name);
            plate.transform.SetParent(part, false);
            Quad(plate, local.Select(c => c + toSeat * 0.002f).ToArray(), new Vector4(0f, 0f, 1f, 1f), black);

            // Narrower or lower than the screen, in the middle of it.
            float width = across.magnitude, height = up.magnitude;
            float x = Mathf.Max(0f, (1f - height * shape / width) / 2f), y = Mathf.Max(0f, (1f - width / shape / height) / 2f);
            Vector3 Point(float u, float v) => local[0] + across * u + up * v + toSeat * 0.004f;
            var picture = new GameObject("picture");
            picture.transform.SetParent(plate.transform, false);
            Quad(picture, new[] { Point(x, y), Point(1f - x, y), Point(1f - x, 1f - y), Point(x, 1f - y) }, area, null);
            return picture.GetComponent<Renderer>();
        }

        /// <summary>The map's picture over the whole of a screen's plate, a little in front of the radar's.</summary>
        private static Renderer Whole(Transform plate, Vector3[] local, Vector3 ahead)
        {
            Transform? made = plate.Find("map");
            if (made != null)
                return made.GetComponent<Renderer>();
            Vector3 toSeat = Vector3.Cross(local[3] - local[0], local[1] - local[0]).normalized;
            if (Vector3.Dot(toSeat, ahead) > 0f)
                toSeat = -toSeat;
            var map = new GameObject("map");
            map.transform.SetParent(plate, false);
            Quad(map, local.Select(c => c + toSeat * 0.005f).ToArray(), new Vector4(0f, 0f, 1f, 1f), null);
            Renderer renderer = map.GetComponent<Renderer>();
            renderer.enabled = false;
            return renderer;
        }

        /// <summary>The front screen's own material with this mod's picture in place of the game's, so it glows the same.</summary>
        private static bool Chart()
        {
            if (front == null || front.sharedMaterial == null)
                return false;
            if (chart == null)
                chart = new RenderTexture(ChartWidth, ChartHeight, 0) { name = Made + " map" };
            if (!chart.IsCreated())
                chart.Create();
            if (chartMaterial == null)
            {
                chartMaterial = new Material(front.sharedMaterial);
                chartMaterial.SetTexture("_EmissionMap", chart);
            }
            return true;
        }

        private static bool mapOn;
        private static int pointerFrame = -1;
        private static bool pointerOn;
        private static Vector2 pointerAt;
        private static readonly Dictionary<Renderer, Vector3[]> cornersOf = new Dictionary<Renderer, Vector3[]>();

        /// <summary>Whether a back screen shows the map now.</summary>
        public static bool MapShown => mapOn && showing != null;

        private static void Quad(GameObject made, Vector3[] corners, Vector4 area, Material? material)
        {
            var mesh = new Mesh
            {
                vertices = corners,
                uv = new[] { new Vector2(area.x, area.y), new Vector2(area.z, area.y), new Vector2(area.z, area.w), new Vector2(area.x, area.w) },
                // Facing the seat: clockwise from there.
                triangles = new[] { 0, 3, 2, 0, 2, 1 },
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            // The cockpit's own camera draws the interior over everything else, so they have to be drawn by that one too.
            made.layer = made.transform.parent.gameObject.layer;
            made.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = made.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (material != null)
                renderer.sharedMaterial = material;
        }

        [HarmonyPatch(typeof(Encyclopedia), "AfterLoad", new Type[0])]
        private static class Replace
        {
            private static void Postfix(Encyclopedia __instance)
            {
                CrewScreens.Try("back screens", () =>
                {
                    Aircraft? medusa = __instance.aircraft.FirstOrDefault(a => a != null && a.jsonKey == Medusa)?.unitPrefab?.GetComponent<Aircraft>();
                    Renderer? interior = medusa == null ? null : medusa.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name == Interior);
                    Material[] materials = interior == null ? Array.Empty<Material>() : interior.sharedMaterials;
                    int screens = Array.FindIndex(materials, m => m != null && (m == dimmed || m.name == Borrowed));
                    if (screens < 0)
                    {
                        Plugin.Log.LogWarning("The Medusa's back screens weren't found, so they keep their brightness. The game has probably been updated.");
                        SelfCheck.Fail(typeof(BackScreens));
                        return;
                    }
                    // The game loads its list again now and then.
                    if (materials[screens] == dimmed)
                        return;
                    dimmed = new Material(materials[screens]);
                    colour = dimmed.GetColor("_EmissionColor");
                    materials[screens] = dimmed;
                    interior!.sharedMaterials = materials;
                    Refresh();
                });
            }
        }

        /// <summary>Now and then: the game's front screen is half as bright at night.</summary>
        public static void Refresh()
        {
            if (dimmed == null || colour.maxColorComponent <= 0f)
                return;
            LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
            bool night = level != null && (level.timeOfDay < 6f || level.timeOfDay > 18f);
            dimmed.SetColor("_EmissionColor", colour * ((night ? 1f : 2f) / colour.maxColorComponent));
        }
    }
}
