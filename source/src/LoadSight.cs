using System.Collections.Generic;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.UIStyleSystem;
using UnityEngine;
using Numeric = System.Numerics.Vector3;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// For a crew member with the cargo: a cross on the ground in the targeting camera, about where the next load with
    /// parachutes comes down if it's dropped now, and five small ones where that will be in the next five seconds.
    /// </summary>
    internal static class LoadSight
    {
        /// <summary>The game's bomb sight works out its own this often.</summary>
        private const float Interval = 0.1f;

        /// <summary>CarriedUnit.Deploy: a load dropped below this is driven off the ramp, without parachutes.</summary>
        private const float DropHeight = 5f;
        /// <summary>CarriedUnit.Deploy: how far past the end of the hold a load rolls before it's let go.</summary>
        private const float PastTheEnd = 5f;

        private static readonly AccessTools.FieldRef<GroundVehicle, GameObject> VehicleChutes = AccessTools.FieldRefAccess<GroundVehicle, GameObject>("parachuteSystem");
        private static readonly AccessTools.FieldRef<Container, GameObject> ContainerChutes = AccessTools.FieldRefAccess<Container, GameObject>("parachuteSystem");
        private static readonly AccessTools.FieldRef<CargoDeploymentSystem, List<Parachute>> ChutesOf = AccessTools.FieldRefAccess<CargoDeploymentSystem, List<Parachute>>("listParachutes");
        private static readonly AccessTools.FieldRef<CargoDeploymentSystem, float> DelayOf = AccessTools.FieldRefAccess<CargoDeploymentSystem, float>("chuteDelay");
        private static readonly AccessTools.FieldRef<CargoDeploymentSystem, float> RateOf = AccessTools.FieldRefAccess<CargoDeploymentSystem, float>("relativeDescentRate");
        private static readonly AccessTools.FieldRef<Parachute, float> CanopyMassOf = AccessTools.FieldRefAccess<Parachute, float>("canopyMass");
        private static readonly AccessTools.FieldRef<Parachute, float> SpringOf = AccessTools.FieldRefAccess<Parachute, float>("lineSpring");
        private static readonly AccessTools.FieldRef<Parachute, float> SlackOf = AccessTools.FieldRefAccess<Parachute, float>("lineSlackLength");
        private static readonly AccessTools.FieldRef<Parachute, float> OpenRateOf = AccessTools.FieldRefAccess<Parachute, float>("openRate");
        private static readonly AccessTools.FieldRef<Parachute, AnimationCurve> DragOf = AccessTools.FieldRefAccess<Parachute, AnimationCurve>("chuteDrag");
        private static readonly AccessTools.FieldRef<Weapon, Hardpoint> HardpointOf = AccessTools.FieldRefAccess<Weapon, Hardpoint>("hardpoint");
        private static readonly AccessTools.FieldRef<Container, float> AirDragOf = AccessTools.FieldRefAccess<Container, float>("airDragCoef");

        /// <summary>What a load weighs, hangs from and has against the air, read from its prefab once.</summary>
        private static readonly Dictionary<UnitDefinition, (float Mass, LoadChutes? Chutes, float Drag)> Known = new Dictionary<UnitDefinition, (float Mass, LoadChutes? Chutes, float Drag)>();

        private static float checkedAt = float.NegativeInfinity;
        private static Aircraft? checkedFor;
        private static UnitDefinition? checkedLoad;
        /// <summary>From the aircraft, so it moves along between two checks.</summary>
        private static Vector3? landing;
        /// <summary>How much the ground there rises per metre east and north.</summary>
        private static Vector2 slope;

        /// <summary>What's shown of those: they step ten times a second, and a bump in the flight moves the landing about five times as far.</summary>
        private static Vector3? shown;
        private static Vector2 shownSlope;
        private static Vector3 shownMoves;
        private static Vector2 shownSlopeMoves;
        private static Aircraft? shownFor;
        private static UnitDefinition? shownLoad;
        /// <summary>In seconds: about how far the shown one is behind.</summary>
        private const float SmoothTime = 0.35f;

        /// <summary>
        /// How high each small cross is shown, above the sea, and how fast that moves: the ground under it changes with every
        /// bump while it runs over it as fast as the aircraft flies. So it's smoothed.
        /// </summary>
        private static readonly float[] SmallHeight = new float[5], SmallMoves = new float[5];
        /// <summary>The frame each was last worked out in, as one that wasn't there in the last frame starts on the ground.</summary>
        private static readonly int[] SmallFrame = new int[5];

        /// <summary>
        /// In parts of the screen's height: the circle's radius, the arms and the post of the main cross, and the arms and the
        /// post of the small ones. Sizes on the screen, the same from any height.
        /// The parts themselves are a choice to look at, not from the game.
        /// The small ones are a quarter of the main one: at half they read as the same size next to its circle.
        /// </summary>
        private const float CircleRadius = 0.02f, Arm = 0.04f, Post = 0.04f, SmallArm = 0.01f, SmallPost = 0.01f;
        /// <summary>In metres: the ground's slope is measured this far to each side.</summary>
        private const float SlopeOver = 10f;
        private const int Sides = 48;
        private static readonly Vector2?[] Corner = new Vector2?[Sides];

        /// <summary>Which way the aircraft flew at the last checks, in radians and counted on past a full turn, for how fast it turns.</summary>
        private static readonly Queue<(float At, float Heading)> Headings = new Queue<(float At, float Heading)>();
        private static float lastHeading;
        /// <summary>In seconds: the turn is measured over this long.</summary>
        private const float TurnOver = 1f;
        /// <summary>To the right, in radians per second.</summary>
        private static float turning;

        private static GUIStyle? style;

        /// <summary>
        /// In seconds: how long the ramp has to be closed after the last load before the bay picture goes.
        /// </summary>
        private const float ClosedFor = 5f;
        /// <summary>The hold the last next load was in, and the aircraft and station it belongs to.</summary>
        private static UnitCargo? lastHold;
        private static Aircraft? lastFor;
        private static WeaponStation? lastStation;
        /// <summary>Since when that hold's ramp has been closed, or null while it isn't.</summary>
        private static float? closedSince;

        /// <summary>The cargo station this player has selected as crew, loaded or empty, and the aircraft it's in.</summary>
        private static bool Mine(out Aircraft aircraft, out WeaponStation station)
        {
            aircraft = null!;
            station = null!;
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            if (!(CrewClient.Crew is Crew crew) || crew.Adrift || !GameManager.GetLocalPlayer(out Player me) || crew.SeatOf(me.NetId) <= Crew.PilotSeat
                || crew.IsAway(me.NetId) || hud == null || hud.aircraft == null || hud.aircraft.disabled)
                return false;
            aircraft = hud.aircraft;
            if (!(CrewScreens.ShownStation(aircraft.weaponManager) is WeaponStation shown) || !CrewScreens.IsOwnStation(shown) || !CrewRules.IsCargo(shown))
                return false;
            station = shown;
            return true;
        }

        /// <summary>Forgets the last hold once its ramp has been closed for long enough.</summary>
        private static void WatchRamp()
        {
            if (lastHold == null)
                return;
            if (!RampShut(lastHold))
                closedSince = null;
            else if (closedSince is float since)
            {
                if (Time.timeSinceLevelLoad - since >= ClosedFor)
                    lastHold = null;
            }
            else
                closedSince = Time.timeSinceLevelLoad;
        }

        public static void Draw()
        {
            if (Event.current.type != EventType.Repaint || GameplayUI.UIHidden || BootHandler.IsBooting || CrewScreens.Dark)
                return;
            WatchRamp();
            if (!Mine(out Aircraft aircraft, out WeaponStation station))
            {
                landing = shown = null;
                return;
            }
            UnitCargo? next = station.GetNextCargo();
            if (next != null)
            {
                (lastHold, lastFor, lastStation) = (next, aircraft, station);
                closedSince = null;
            }
            // Without a next load, the hold the last one was in.
            UnitCargo? hold = next != null ? next : aircraft == lastFor && station == lastStation ? lastHold : null;
            if (hold == null || (next != null && next.shownDefinition == null))
            {
                landing = shown = null;
                return;
            }
            if (next != null)
            {
                Check(aircraft, next);
                Smooth(aircraft, next.shownDefinition);
            }
            else
                landing = shown = null;
            GlobalPosition? place = shown is Vector3 from ? aircraft.GlobalPosition() + from : (GlobalPosition?)null;
            style ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperLeft, wordWrap = false, richText = false };
            style.fontSize = Mathf.Max(12, Screen.height / 60);
            Color before = GUI.color;
            if (!DynamicMap.mapMaximized && TurretView.On && CrewView.AtTargetCamera && !RadialMenuMain.IsInUse())
                DrawInView(aircraft, hold, station, place);
            GUI.color = before;
        }

        private static void Smooth(Aircraft aircraft, UnitDefinition load)
        {
            if (!(landing is Vector3 to))
            {
                shown = null;
                return;
            }
            // Another load comes down elsewhere, so it doesn't slide over from the last one's place.
            if (!(shown is Vector3 now) || aircraft != shownFor || load != shownLoad)
            {
                (shown, shownSlope) = (to, slope);
                (shownMoves, shownSlopeMoves) = (Vector3.zero, Vector2.zero);
                (shownFor, shownLoad) = (aircraft, load);
                return;
            }
            if (Time.deltaTime <= 0f)
                return;
            shown = Vector3.SmoothDamp(now, to, ref shownMoves, SmoothTime);
            shownSlope = Vector2.SmoothDamp(shownSlope, slope, ref shownSlopeMoves, SmoothTime);
        }

        private static Vector3 Turned(Vector3 of, float by) => FromNumeric(LoadFall.Turn(ToNumeric(of), by));

        /// <summary>How fast the way it flies turns, from the last second. 0 until that's known.</summary>
        private static float Turning(Aircraft aircraft)
        {
            float now = Time.timeSinceLevelLoad;
            Vector3 flying = aircraft.rb.linearVelocity;
            flying.y = 0f;
            if (aircraft != checkedFor || flying.magnitude < 10f || (Headings.Count > 0 && (now < checkedAt || now - checkedAt > TurnOver)))
                Headings.Clear();
            if (flying.magnitude < 10f)
                return 0f;
            float heading = Mathf.Atan2(flying.x, flying.z);
            if (Headings.Count > 0)
                heading = lastHeading + Mathf.DeltaAngle(lastHeading * Mathf.Rad2Deg, heading * Mathf.Rad2Deg) * Mathf.Deg2Rad;
            lastHeading = heading;
            Headings.Enqueue((now, heading));
            while (now - Headings.Peek().At > TurnOver + Interval * 0.5f)
                Headings.Dequeue();
            return now - Headings.Peek().At < TurnOver * 0.5f ? 0f : LoadFall.Slope(Headings);
        }

        /// <summary>From the height of the ground on four sides. Something steep, such as a wall, counts as 45 degrees.</summary>
        private static Vector2 SlopeAt(Vector3 middle)
        {
            float Rise(Vector3 side) => Mathf.Clamp((Height(middle + side * SlopeOver) - Height(middle - side * SlopeOver)) / (2f * SlopeOver), -1f, 1f);
            return new Vector2(Rise(Vector3.right), Rise(Vector3.forward));
        }

        /// <summary>Of the ground or the sea there, or its own height when there's no ground within 50 m above or below.</summary>
        private static float Height(Vector3 at) => Height(at, at.y + 50f, at.y - 50f);

        /// <summary>Of the ground or the sea there, looked for from the one height down to the other, or its own height when there's none.</summary>
        private static float Height(Vector3 at, float from, float to)
        {
            float sea = Sea;
            return Mathf.Max(Physics.Raycast(new Vector3(at.x, from, at.z), Vector3.down, out RaycastHit hit, from - Mathf.Max(to, sea), PhysicsLayers.RadarAltSources) ? hit.point.y : at.y, sea);
        }

        private static float Sea => new GlobalPosition(0f, 0f, 0f).ToLocalPosition().y;

        private static void Check(Aircraft aircraft, UnitCargo cargo)
        {
            UnitDefinition load = cargo.shownDefinition;
            if (aircraft == checkedFor && load == checkedLoad && Time.timeSinceLevelLoad >= checkedAt && Time.timeSinceLevelLoad - checkedAt < Interval)
                return;
            turning = aircraft.rb == null ? 0f : Turning(aircraft);
            checkedAt = Time.timeSinceLevelLoad;
            checkedFor = aircraft;
            checkedLoad = load;
            landing = null;
            if (aircraft.radarAlt <= DropHeight || aircraft.rb == null)
                return;
            (float mass, LoadChutes? chutes, float drag) = Of(load);
            if (chutes == null)
                return;

            // CarriedUnit.Deploy: from the back of the hold, faster and faster, until it's past the end.
            float rolls = PastTheEnd + load.length * 0.5f;
            float rollTime = Mathf.Sqrt(2f * rolls / LoadFall.Gravity);
            Transform hold = cargo.transform;
            Vector3 flying = aircraft.rb.linearVelocity;
            Vector3 leaves = hold.TransformPoint(new Vector3(0f, 0f, -(cargo.CargoLimits.dimensions.z * 0.5f + PastTheEnd))) + flying * rollTime;
            Vector3 velocity = flying - hold.forward * (LoadFall.Gravity * rollTime);
            // Container.InitializeUnit leaves its parachutes out with something this close below.
            if (load.unitPrefab.TryGetComponent(out Container _))
                chutes.Sets = Physics.Linecast(leaves, leaves - Vector3.up * 10f, PhysicsLayers.StaticsMask) ? 1 : 2;
            (Numeric Place, float Time)? lands = LoadFall.Land(ToNumeric(leaves.ToGlobalPosition().AsVector3()), ToNumeric(velocity), mass, chutes,
                ToNumeric(NetworkSceneSingleton<LevelInfo>.i.GetWind()), Time.fixedDeltaTime, LevelInfo.GetAirDensity, Ground, drag);
            if (!lands.HasValue)
                return;
            Vector3 down = FromNumeric(lands.Value.Place);
            slope = SlopeAt(new GlobalPosition(down).ToLocalPosition());
            landing = new GlobalPosition(down) - aircraft.GlobalPosition();
        }

        private static Numeric? Ground(Numeric from, Numeric to)
        {
            Vector3 a = new GlobalPosition(FromNumeric(from)).ToLocalPosition(), b = new GlobalPosition(FromNumeric(to)).ToLocalPosition();
            // What the game measures a height above the ground from.
            if (Physics.Linecast(a, b, out RaycastHit hit, PhysicsLayers.RadarAltSources))
                return ToNumeric(hit.point.ToGlobalPosition().AsVector3());
            return to.Y <= 0f && from.Y > to.Y ? from + (to - from) * Mathf.Clamp01(from.Y / (from.Y - to.Y)) : (Numeric?)null;
        }

        private static (float Mass, LoadChutes? Chutes, float Drag) Of(UnitDefinition load)
        {
            if (Known.TryGetValue(load, out (float Mass, LoadChutes? Chutes, float Drag) known))
                return known;
            GameObject prefab = load.unitPrefab;
            float mass = prefab.TryGetComponent(out Rigidbody body) ? body.mass : load.mass;
            GameObject? system = prefab.TryGetComponent(out GroundVehicle vehicle) ? VehicleChutes(vehicle)
                : prefab.TryGetComponent(out Container container) ? ContainerChutes(container) : null;
            // Container.FixedUpdate: by its height, which is the collider's.
            float drag = prefab.TryGetComponent(out Container box) && prefab.TryGetComponent(out BoxCollider collider) ? AirDragOf(box) * collider.size.y * collider.size.y : 0f;
            LoadChutes? chutes = null;
            if (system != null && system.TryGetComponent(out CargoDeploymentSystem deployment) && ChutesOf(deployment).Count > 0)
            {
                List<Parachute> all = ChutesOf(deployment);
                Parachute one = all[0];
                chutes = new LoadChutes
                {
                    Count = all.Count,
                    Delay = DelayOf(deployment),
                    CanopyMass = CanopyMassOf(one),
                    Spring = SpringOf(one),
                    Slack = SlackOf(one),
                    OpenRate = OpenRateOf(one),
                    MaxDrag = load.mass / (RateOf(deployment) * all.Count),
                    Drag = DragOf(one).Evaluate,
                };
            }
            Plugin.Log.LogInfo($"Load {load.unitName}: {mass:0} kg, {(chutes == null ? "no parachutes" : $"{chutes.Count} parachutes")}.");
            return Known[load] = (mass, chutes, drag);
        }

        private static void DrawInView(Aircraft aircraft, UnitCargo hold, WeaponStation station, GlobalPosition? place)
        {
            Color green = ThemeManager.Active.ColorTheme.AllClear;
            float line = style!.fontSize * 1.25f;
            if (place is GlobalPosition lands)
            {
                GUI.color = green;
                Vector3 flying = aircraft.rb.linearVelocity;
                flying.y = 0f;
                Vector3 ahead = flying;
                if (flying.magnitude < 1f)
                {
                    ahead = aircraft.transform.forward;
                    ahead.y = 0f;
                }
                ahead.Normalize();
                for (int second = 1; second <= 5; second++)
                    DrawSmall(lands, flying, ahead, second, aircraft.transform.position.y);
                if (OnScreen(lands, out Vector2 at))
                {
                    float right = Mathf.Max(at.x, DrawCross(lands, ahead, Arm, Post, shownSlope), DrawCircle(lands));
                    Text(right + Screen.height * 0.0076f, at.y - line, hold.shownDefinition.unitName, green);
                }
            }

            float x = Screen.width * 0.025f, bottom = AboveMap(Screen.height * 0.965f);
            Text(x, bottom - line, $"ramp {(RampOpen(hold) ? "open" : "closed, fire opens it")}", green);
            BayCamera.Draw(aircraft, station, hold, x, bottom - line * 1.4f, line, (left, top, name, next) => Text(left, top, name, next ? green : Color.white));
        }

        /// <summary>
        /// Where the load would come down if it's dropped that many seconds from now, with the aircraft going on as it turns now.
        /// </summary>
        /// <param name="from">The aircraft's height: the ground under it is looked for from there down to the sea.</param>
        private static void DrawSmall(GlobalPosition lands, Vector3 flying, Vector3 ahead, int seconds, float from)
        {
            // Along an arc, whose chord points halfway through the turn and is a little shorter than the way flown.
            float half = turning * seconds * 0.5f;
            Vector3 way = Turned(flying, half) * (seconds * (Mathf.Abs(half) < 1e-4f ? 1f : Mathf.Sin(half) / half));
            Vector3 middle = (lands + way).ToLocalPosition();
            // Above the sea, which stays where it is when the game moves its world.
            float sea = Sea, ground = Height(middle, Mathf.Max(from, middle.y + 50f), sea) - sea;
            int i = seconds - 1;
            if (SmallFrame[i] != Time.frameCount - 1)
                (SmallHeight[i], SmallMoves[i]) = (ground, 0f);
            else if (Time.deltaTime > 0f)
                SmallHeight[i] = Mathf.SmoothDamp(SmallHeight[i], ground, ref SmallMoves[i], SmoothTime);
            SmallFrame[i] = Time.frameCount;
            middle.y = sea + SmallHeight[i];
            GlobalPosition place = middle.ToGlobalPosition();
            if (OnScreen(place, out _))
                DrawCross(place, Turned(ahead, turning * seconds), SmallArm, SmallPost, Vector2.zero);
        }

        /// <summary>How many metres cover the screen's height, as far from the camera as that place is.</summary>
        private static float MetresAt(GlobalPosition place)
        {
            Camera view = SceneSingleton<CameraStateManager>.i.mainCamera;
            return 2f * Vector3.Distance(view.transform.position, place.ToLocalPosition()) * Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad);
        }

        /// <summary>
        /// Two arms through the middle, along that way and across it, tilted as the ground is, and a post straight up, sized in
        /// parts of the screen's height.
        /// </summary>
        /// <returns>How far to the right on the screen it comes.</returns>
        private static float DrawCross(GlobalPosition middle, Vector3 along, float arm, float post, Vector2 tilt)
        {
            float metres = MetresAt(middle);
            Vector3 Reach(Vector3 way) => (way + Vector3.up * (tilt.x * way.x + tilt.y * way.z)) * (arm * metres);
            Vector3 ahead = Reach(along), across = Reach(new Vector3(along.z, 0f, -along.x));
            return Mathf.Max(DrawLine(middle - ahead, middle + ahead), DrawLine(middle - across, middle + across), DrawLine(middle, middle + Vector3.up * (post * metres)));
        }

        /// <summary>Only when both ends are on the screen.</summary>
        /// <returns>How far to the right on the screen it comes.</returns>
        private static float DrawLine(GlobalPosition from, GlobalPosition to)
        {
            if (!OnScreen(from, out Vector2 a) || !OnScreen(to, out Vector2 b))
                return float.NegativeInfinity;
            HudLines.Line(a, b);
            return Mathf.Max(a.x, b.x);
        }

        /// <summary>
        /// Lying on the ground, tilted as the ground is.
        /// </summary>
        /// <returns>How far to the right on the screen it comes.</returns>
        private static float DrawCircle(GlobalPosition middle)
        {
            float most = float.NegativeInfinity, radius = CircleRadius * MetresAt(middle);
            for (int i = 0; i < Sides; i++)
            {
                float turn = i * 2f * Mathf.PI / Sides, east = Mathf.Cos(turn) * radius, north = Mathf.Sin(turn) * radius;
                Corner[i] = OnScreen(middle + new Vector3(east, shownSlope.x * east + shownSlope.y * north, north), out Vector2 at) ? at : (Vector2?)null;
                if (Corner[i] is Vector2 there)
                    most = Mathf.Max(most, there.x);
            }
            for (int i = 0; i < Sides; i++)
                if (Corner[i] is Vector2 from && Corner[(i + 1) % Sides] is Vector2 to)
                    HudLines.Line(from, to);
            return most;
        }

        /// <summary>That height on the screen, or just above the game's small map when that's there, in the bottom left corner.</summary>
        private static float AboveMap(float bottom)
        {
            DynamicMap map = SceneSingleton<DynamicMap>.i;
            if (map == null || map.mapBackground == null || !(MapCanvas(map) is Canvas canvas))
                return bottom;
            map.mapBackground.rectTransform.GetWorldCorners(Corners);
            Vector2 low = OnCanvas(canvas, Corners[0]), high = low;
            foreach (Vector3 corner in Corners)
            {
                Vector2 at = OnCanvas(canvas, corner);
                low = Vector2.Min(low, at);
                high = Vector2.Max(high, at);
            }
            bool inTheWay = low.x < Screen.width * 0.3f && high.x > 0f && low.y < Screen.height * 0.3f && high.y > 0f && high.y < Screen.height * 0.6f;
            return inTheWay ? Mathf.Min(bottom, Screen.height - high.y - Screen.height * 0.01f) : bottom;
        }

        private static readonly Vector3[] Corners = new Vector3[4];

        /// <summary>What the map is drawn on, or null while it isn't.</summary>
        private static Canvas? MapCanvas(DynamicMap map)
        {
            Canvas canvas = map.mapBackground.GetComponentInParent<Canvas>();
            return canvas != null && canvas.isActiveAndEnabled ? canvas : null;
        }

        private static Vector2 OnCanvas(Canvas canvas, Vector3 point) =>
            RectTransformUtility.WorldToScreenPoint(canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.rootCanvas.worldCamera, point);

        /// <summary>As UnitCargo has it.</summary>
        private static bool RampOpen(UnitCargo cargo)
        {
            Hardpoint point = HardpointOf(cargo);
            return point == null || point.bayDoors.Length == 0 || point.bayDoors[0] == null || point.bayDoors[0].IsOpen();
        }

        /// <summary>The game switches a door off once it has closed all the way, and on when it opens.</summary>
        private static bool RampShut(UnitCargo cargo)
        {
            Hardpoint point = HardpointOf(cargo);
            return point == null || point.bayDoors.Length == 0 || point.bayDoors[0] == null || !point.bayDoors[0].enabled;
        }

        private static bool OnScreen(GlobalPosition place, out Vector2 at)
        {
            Vector3 point = SceneSingleton<CameraStateManager>.i.mainCamera.WorldToScreenPoint(place.ToLocalPosition());
            at = new Vector2(point.x, Screen.height - point.y);
            return point.z > 0f && point.x > 0f && point.x < Screen.width && point.y > 0f && point.y < Screen.height;
        }

        private static void Text(float x, float y, string text, Color colour)
        {
            if (text.Length == 0)
                return;
            var content = new GUIContent(text);
            var area = new Rect(new Vector2(x, y), style!.CalcSize(content));
            GUI.color = Color.white;
            style.normal.textColor = Color.black;
            style.Draw(new Rect(area.position + Vector2.one, area.size), content, false, false, false, false);
            style.normal.textColor = colour;
            style.Draw(area, content, false, false, false, false);
        }

        private static Numeric ToNumeric(Vector3 of) => new Numeric(of.x, of.y, of.z);

        private static Vector3 FromNumeric(Numeric of) => new Vector3(of.X, of.Y, of.Z);
    }
}
