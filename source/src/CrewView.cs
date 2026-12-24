using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Puts a crew member's camera in their own seat, or at their gun. The game's cockpit camera follows the aircraft's
    /// cockpitViewPoint, which nothing else uses, so moving it on this PC moves only this player's view.
    /// </summary>
    internal static class CrewView
    {
        private static Aircraft? aircraft;
        private static int seat;

        /// <summary>The turret the view is at, standing there or through its camera, Targeting, or -1 for a seat.</summary>
        private static int turret = -1;

        /// <summary>In place of a turret: the aircraft's targeting camera, for someone without one.</summary>
        public const int Targeting = -2;

        /// <summary>In metres from where the gun pivots. The game has no gunner's view of its own to go by.</summary>
        private const float BehindGun = 0.5f;
        private const float OverGun = 0.35f;

        private static readonly AccessTools.FieldRef<Turret, Transform> PivotOf = GameMembers.TurretPivot();

        // For an aircraft that Lens doesn't know: the targeting camera as the game sets it up in TargetCam. Past this angle the
        // game goes over to the one in the tail.
        private const float NearestView = 2f;
        private const float FrontReach = 135f;

        private static readonly AccessTools.FieldRef<TargetCam, Transform> FrontOf = AccessTools.FieldRefAccess<TargetCam, Transform>("camMountForward");

        /// <summary>Where the turret's camera looks out from, while the view goes through it.</summary>
        private static Transform? front;

        /// <summary>What that camera is like, or null for one of an aircraft that Lens doesn't know.</summary>
        private static Lens? lens;

        private static readonly RaycastHit[] Hits = new RaycastHit[64];

        /// <summary>Whether the view goes through one of the aircraft's cameras right now.</summary>
        public static bool AtTargetCamera => front != null && InSeat;

        /// <summary>How far the view turns to each side there, before the camera's own limits.</summary>
        public static float Reach => lens != null ? 179f : FrontReach;

        /// <summary>Whether the view goes through a camera whose part has broken off the aircraft or is gone.</summary>
        public static bool CameraLost => !(front is null) && !OnAircraft(front);

        private static bool OnAircraft(Transform? camera) =>
            camera != null && !(camera.GetComponentInParent<UnitPart>() is UnitPart part && part.IsDetached());

        /// <summary>Whether the view is at a turret right now, through its camera or standing there.</summary>
        public static bool AtTurret => InSeat && turret >= 0;

        /// <summary>The seat the view is in, or was before they went to a gun.</summary>
        public static int Seat => aircraft != null ? seat : Crew.CopilotSeat;

        /// <summary>Whether the view is at a camera while they sit in their seat.</summary>
        public static bool ThroughCamera(Aircraft of) => aircraft == of && turret != -1 && !CrewRules.IsManned(of, turret);

        /// <summary>The aircraft this player is crew on, whatever they look at.</summary>
        public static Aircraft? Crewed => aircraft;

        /// <summary>The aircraft they last looked out of a seat of, and when that ended.</summary>
        private static (Aircraft? Aircraft, float At) lastInside;

        public static bool JustLeft(Aircraft from) => lastInside.Aircraft == from && Time.unscaledTime - lastInside.At < 1f;

        private static CameraStateManager Camera => SceneSingleton<CameraStateManager>.i;

        public static bool InSeat => Camera != null && IsCrewView(Camera) && Camera.currentState == Camera.cockpitState;

        public static bool IsCrewView(CameraStateManager camera) => aircraft != null && camera.followingUnit == aircraft;

        /// <summary>
        /// While the game takes cameras off a unit that's lost or removed. One that's removed at once, as when its pilot
        /// disconnects, isn't marked as lost by then.
        /// </summary>
        internal static bool BeingLost;

        /// <summary>
        /// Whether the camera has to stay with the crewed aircraft instead of this unit, or of none at all. Not once
        /// the aircraft is gone or the player has one of their own. In a lost aircraft only the seat view stays: the host
        /// says when they're out.
        /// </summary>
        public static bool KeepsFrom(Unit? unit) =>
            aircraft != null && unit != aircraft && (InSeat || !(aircraft.disabled || BeingLost))
            && !(unit != null && GameManager.IsLocalAircraft(unit));

        public static void Sit(Aircraft target, int newSeat, int newTurret)
        {
            if (aircraft == target && seat == newSeat && turret == newTurret)
                return;

            bool boarding = aircraft != target;
            if (boarding)
            {
                Leave();
                aircraft = target;
                CrewBodies.GiveHeadBack();
                CrewBodies.Remember(target);
                CrewScreens.Try("open menus", CloseMenus);
                CrewScreens.Try("red screen", ClearHurt);
            }
            seat = newSeat;
            turret = newTurret;

            // A seat change made from the map or an outside camera waits until they look back inside.
            if (boarding || InSeat)
                Return();
        }

        private static readonly System.Reflection.MethodInfo HideSelection = AccessTools.Method(typeof(AircraftSelectionMenu), "HideSelection");

        /// <summary>The aircraft selection, the spectator's info bar, the camera menu and the Escape menu. The game closes the first when the player spawns, which crew don't. The map goes in Return.</summary>
        private static void CloseMenus()
        {
            foreach (AircraftSelectionMenu menu in Object.FindObjectsByType<AircraftSelectionMenu>(FindObjectsSortMode.None))
            {
                HideSelection.Invoke(menu, null);
                // Now rather than at the end of the frame: it changes the camera's near limit on its way out, which the seat view sets next.
                Object.DestroyImmediate(menu.gameObject);
            }
            foreach (UnitDebug info in Object.FindObjectsByType<UnitDebug>(FindObjectsSortMode.None))
                HideInfo(info);
            if (SceneSingleton<CameraControlUI>.i != null && SceneSingleton<CameraControlUI>.i.isOpen)
                SceneSingleton<CameraControlUI>.i.CloseMenu();
            // With the settings open, they go on with those and close both themselves.
            if (GameplayUI.GameIsPaused && !SceneSingleton<NuclearOption.UI.LeaderboardMenu>.i.SettingsMenuOpen)
            {
                // "Hide UI" in that menu leaves it open out of sight. The game too brings everything back before it closes it.
                if (GameplayUI.UIHidden)
                    SceneSingleton<GameplayUI>.i.SetUIHidden(false);
                SceneSingleton<NuclearOption.UI.LeaderboardMenu>.i.Close();
            }
        }

        /// <summary>
        /// The bar along the bottom with the name, position, speed, target and weapons of what the camera follows. The game
        /// shows it for any unit but the player's own aircraft, which for crew it doesn't know of. It stays up while the
        /// camera stays on the same unit, as when they watched the aircraft they now join.
        /// </summary>
        internal static void HideInfo(UnitDebug info)
        {
            info.enabled = false;
            info.gameObject.SetActive(false);
        }

        /// <summary>The red screen of a dying pilot, which the game takes away at the next spawn.</summary>
        internal static void ClearHurt()
        {
            SceneSingleton<GameplayUI>.i.hurt.color = Color.clear;
            SceneSingleton<GameplayUI>.i.hurt.gameObject.SetActive(false);
        }

        /// <summary>Back to the seat view, from the map or an outside camera.</summary>
        public static void Return()
        {
            if (aircraft == null || Camera == null)
                return;
            DroneView.Stop();
            SceneSingleton<DynamicMap>.i.Minimize();
            if (Camera.followingUnit != aircraft)
                Camera.SetFollowingUnit(aircraft);
            Camera.SwitchState(Camera.cockpitState);
        }

        /// <summary>This player is about to be the aircraft's pilot: their view goes to the seat they fly from and stays there.</summary>
        public static void BecomePilot(Aircraft target, int from)
        {
            Sit(target, from, -1);
            Return();
            aircraft = null;
            // From here on the game's own camera goes by this, attached to it.
            Transform view = target.cockpitViewPoint;
            TakeOffBody(target, target.pilots[from]);
            if (Camera.followingUnit != target || Camera.currentState != Camera.cockpitState)
                return;
            Camera.cameraPivot.SetParent(view);
            Camera.cameraPivot.localPosition = Vector3.zero;
            Camera.cameraPivot.localRotation = Quaternion.identity;
        }

        /// <summary>
        /// The view hangs on the front body's head. The game switches that body off when the one in it has ejected, and a
        /// camera attached to the view with it.
        /// </summary>
        private static void TakeOffBody(Aircraft target, Pilot pilot)
        {
            CrewBodies.LetGoOf(target.cockpitViewPoint);
            target.cockpitViewPoint.SetParent(pilot.transform.parent, true);
        }

        /// <summary>On every PC, once the aircraft has its new pilot: whoever looks inside from now on does so from that one's seat.</summary>
        public static void PilotChanged(Aircraft target)
        {
            // Remembered as it was first.
            CrewBodies.Remember(target);
            TakeOffBody(target, target.pilots[Crew.PilotSeat]);
            CrewBodies.BackInSeat(target, target.pilots[Crew.PilotSeat]);
            // Crew look out of their own seat.
            if (aircraft != target)
                ToPilotSeat(target);
        }

        private static void ToPilotSeat(Aircraft target) =>
            target.cockpitViewPoint.SetPositionAndRotation(
                target.pilots[Crew.PilotSeat].transform.TransformPoint(CrewBodies.Eye(target)), target.cockpit.transform.rotation);

        /// <summary>The aircraft has a new pilot. The view at a gun goes by whether the pilot is alive, so it has to look again.</summary>
        public static void Refresh(Aircraft target)
        {
            if (aircraft == target && InSeat)
                Return();
        }

        public static void Leave()
        {
            Aircraft? left = aircraft;
            if (left is null)
                return;
            if (left == null)
            {
                Removed();
                return;
            }
            bool wasInSeat = InSeat;
            StepOut();
            if (!wasInSeat)
                return;
            // The game takes every camera off a lost aircraft, because it's removed soon after.
            if (left.disabled)
                Camera.SetFollowingUnit(null);
            else
                Camera.SwitchState(Camera.orbitState);
        }

        /// <summary>The game has removed the aircraft with this player still in it.</summary>
        private static void Removed()
        {
            aircraft = null;
            if (Camera == null || Camera.currentState != Camera.cockpitState)
                return;
            Camera.SetFollowingUnit(null);
            // As the game does for a pilot without an aircraft.
            if (GameManager.GetLocalPlayer(out Player me))
                me.ShowMap(5f);
        }

        /// <summary>
        /// The game attaches the camera to the aircraft it looks out of, so the two would be removed together. A crew
        /// member's goes along on its own instead.
        /// </summary>
        /// <returns>Whether there is still something to look out of.</returns>
        internal static bool Hold(CameraStateManager camera)
        {
            if (aircraft is null || !ReferenceEquals(camera.followingUnit, aircraft))
                return true;
            // Not the aircraft itself: a launched capsule takes the seats with it.
            Transform view = aircraft.cockpitViewPoint;
            if (view == null)
            {
                CrewScreens.Try("removed aircraft", Removed);
                return false;
            }
            if (front != null)
                view.position = front.position;
            camera.cameraPivot.SetPositionAndRotation(view.position, view.rotation);
            return true;
        }

        /// <summary>In a lost aircraft the outside views attach the camera as well. The free one doesn't.</summary>
        internal static bool IsLost(CameraStateManager camera) => IsCrewView(camera) && aircraft!.disabled;

        /// <summary>The view is no longer this aircraft's, and whoever calls this says where it goes.</summary>
        public static void StepOut()
        {
            Aircraft? left = aircraft;
            if (InSeat)
                lastInside = (left, Time.unscaledTime);
            aircraft = null;
            if (left == null)
                return;
            CrewBodies.GiveHeadBack();
            TakeOffBody(left, left.pilots[Crew.PilotSeat]);
            ToPilotSeat(left);
        }

        /// <summary>
        /// Behind the gun and on its open side: above one that stands on its mount, below one that hangs from it.
        /// Facing the middle of where it can shoot.
        /// </summary>
        public static bool AtGun(Aircraft aircraft, int turret, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = default;
            Turret? gun = turret < 0 ? null : CrewRules.Turrets(aircraft).ElementAtOrDefault(turret).Turret;
            if (gun == null)
                return false;
            Transform pivot = PivotOf(gun);
            Vector3 up = aircraft.transform.up;
            if (!gun.HasFiringCone(out Vector3 facing, out _))
                facing = gun.transform.parent.forward;
            facing = Vector3.ProjectOnPlane(facing, up);
            // A gun that points straight down has no side of its own.
            if (facing.sqrMagnitude < 0.01f)
                facing = aircraft.transform.forward;
            facing.Normalize();
            float side = Vector3.Dot(pivot.position - gun.transform.position, up) < -0.01f ? -1f : 1f;
            position = pivot.position - facing * BehindGun + up * (side * OverGun);
            rotation = Quaternion.LookRotation(facing, up);
            return true;
        }

        private static void MoveViewToGun(Transform view)
        {
            if (turret == Targeting)
                view.rotation = aircraft!.transform.rotation;
            else if (AtGun(aircraft!, turret, out Vector3 position, out Quaternion rotation))
                view.SetPositionAndRotation(position, rotation);
            else
                return;
            if (CrewRules.IsManned(aircraft!, turret))
                return;
            front = CameraFor(aircraft!, view.forward, out lens);
            if (front != null)
                view.position = front.position;
        }

        /// <summary>Whether there is a camera for this turret, or for Targeting. A turret that a rearm is replacing right now counts as having it.</summary>
        public static bool HasCamera(Aircraft of, int turret) =>
            turret == Targeting ? OnAircraft(CameraFor(of, of.transform.forward, out _))
                : !AtGun(of, turret, out _, out Quaternion rotation) || OnAircraft(CameraFor(of, rotation * Vector3.forward, out _));

        private static Transform? CameraFor(Aircraft of, Vector3 facing, out Lens? through)
        {
            float right = Vector3.Dot(facing, of.transform.right);
            through = Lens.Of(of, Mathf.Abs(right) > Mathf.Abs(Vector3.Dot(facing, of.transform.forward)), right);
            if (through != null)
                return through.On(of);
            TargetCam? camera = of.targetCam != null ? of.targetCam : CrewParts.Find<TargetCam>(of);
            return camera == null ? null : FrontOf(camera);
        }

        /// <summary>
        /// After the game has turned the view, by mouse, stick, head tracking or padlock: no further than the camera can turn,
        /// and from its surface. Without the lean to the side that the game adds for a pilot's head.
        /// </summary>
        internal static void LookThroughLens(CameraStateManager camera, ref float pan, ref float tilt)
        {
            if (lens == null || !AtTargetCamera)
                return;
            Transform hull = aircraft!.transform;
            // A gun at the side has the middle of its view there.
            float ahead = Vector3.SignedAngle(hull.forward, aircraft.cockpitViewPoint.forward, hull.up);
            if (!lens.Limits.Allows(pan + ahead, tilt))
            {
                (pan, tilt) = lens.Limits.Nearest(pan + ahead, tilt);
                pan = Mathf.DeltaAngle(ahead, pan);
            }
            Transform eye = camera.transform;
            Vector3 look = eye.localEulerAngles;
            float lookPitch = Mathf.DeltaAngle(0f, look.x), lookYaw = look.y, lookRoll = Mathf.DeltaAngle(0f, look.z);
            // A head tracker can look past straight down or up. The same turn then reads as turned round and upside down,
            // and held at the camera's limit it showed the picture upside down. Read the other way: past straight down, the right way up.
            if (Mathf.Abs(lookRoll) > 90f)
            {
                lookPitch = Mathf.Sign(lookPitch) * 180f - lookPitch;
                lookYaw += 180f;
                lookRoll = Mathf.DeltaAngle(0f, lookRoll + 180f);
            }
            (float yaw, float pitch) = lens.Limits.Nearest(lookYaw + ahead, lookPitch);
            eye.localRotation = Quaternion.Euler(pitch, yaw - ahead, lookRoll);
            eye.localPosition = eye.localRotation * Vector3.forward * lens.Radius;
        }

        /// <summary>
        /// There's no cockpit around it, and a camera that's inside the nose leaves that out of the picture. The game sets
        /// both back whenever it starts a seat view.
        /// </summary>
        internal static void StartCamera(CameraStateManager camera)
        {
            if (front == null)
                return;
            nearBefore = camera.mainCamera.nearClipPlane;
            camera.mainCamera.nearClipPlane = lens?.Nearest ?? NearestView;
            camera.cockpitCamRender.enabled = false;
        }

        /// <summary>The game's other views set their own, except the free camera, which goes on with what it finds.</summary>
        internal static void StopCamera(CameraStateManager camera)
        {
            if (nearBefore > 0f)
                camera.mainCamera.nearClipPlane = nearBefore;
            nearBefore = 0f;
        }

        /// <summary>How near the seat view could see before the turret camera took over, or 0.</summary>
        private static float nearBefore;

        /// <summary>
        /// The way the gun has to point to hit what's in the middle of the view, which is somewhere else on the aircraft.
        /// With nothing there, it goes by the gun's range.
        /// </summary>
        public static Vector3 GunAim(Turret? gun, WeaponStation? station)
        {
            Transform eye = Camera.transform;
            if (gun == null || aircraft == null || station?.WeaponInfo == null)
                return eye.forward;
            float distance = station.WeaponInfo.targetRequirements.maxRange;
            int count = Physics.RaycastNonAlloc(eye.position, eye.forward, Hits, distance, PhysicsLayers.AllTangible, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (Hits[i].distance < distance && !IsOwn(Hits[i].collider))
                    distance = Hits[i].distance;
            }
            Vector3 way = eye.position + eye.forward * distance - PivotOf(gun).position;
            // Something right in front of the camera may be beside the gun or behind it.
            return Vector3.Angle(way, eye.forward) < 45f ? way.normalized : eye.forward;
        }

        private static bool IsOwn(Collider hit)
        {
            UnitPart part = hit.GetComponentInParent<UnitPart>();
            return (part != null ? part.parentUnit : hit.GetComponentInParent<Unit>()) == aircraft;
        }

        /// <summary>The seat's view is the pilot's view, carried over to the crew member's own seat.</summary>
        internal static Pilot? MoveViewToSeat(CameraStateManager camera)
        {
            front = null;
            lens = null;
            if (!IsCrewView(camera))
                return null;

            CrewBodies.GiveHeadBack();
            Transform view = aircraft!.cockpitViewPoint;
            // The view belongs to the front seat, whoever is the pilot by now.
            Transform pilotSeat = CrewTakeover.OriginalBody(aircraft, Crew.PilotSeat).transform;
            Transform crewSeat = aircraft.pilots[seat].transform;

            Vector3 position = crewSeat.TransformPoint(CrewBodies.Eye(aircraft));
            // The game has just pointed the view along the cockpit, so only the seat's own turn is added.
            Quaternion rotation = crewSeat.rotation * Quaternion.Inverse(pilotSeat.rotation) * view.rotation;
            // The game hangs it on the pilot's head, and every nod there would swing it around in a seat further away.
            TakeOffBody(aircraft, aircraft.pilots[seat]);
            view.SetPositionAndRotation(position, rotation);
            CrewScreens.Try("gun view", () => MoveViewToGun(view));
            // Standing at a gun, their old seat may be someone else's by now, so there it's the aircraft's own pilot.
            return aircraft.pilots[CrewRules.IsManned(aircraft, turret) ? Crew.PilotSeat : seat];
        }
    }

    /// <summary>
    /// Nothing a crew member clicks or presses may take their camera off the aircraft, as the game does for spectators.
    /// </summary>
    [HarmonyPatch(typeof(CameraStateManager))]
    internal static class StayAboard
    {
        [HarmonyPrefix, HarmonyPatch(nameof(CameraStateManager.SetFollowingUnit))]
        private static bool Follow(Unit unit) => !CrewView.KeepsFrom(unit) && !DroneView.KeepsFrom(unit);

        [HarmonyPrefix, HarmonyPatch("Cam_OnFollowingUnitDisabled")]
        private static void Losing() => CrewView.BeingLost = true;

        [HarmonyFinalizer, HarmonyPatch("Cam_OnFollowingUnitDisabled")]
        private static void Lost() => CrewView.BeingLost = false;

        /// <summary>The free camera and the aircraft menu's camera belong to no unit.</summary>
        [HarmonyPrefix, HarmonyPatch(nameof(CameraStateManager.SwitchState))]
        private static bool Switch(CameraStateManager __instance, ref CameraBaseState state)
        {
            if (DroneView.Blocks(__instance, state))
                return false;
            if (CrewView.IsLost(__instance) && state != __instance.cockpitState && state != __instance.selectionState)
            {
                state = __instance.freeState;
                return true;
            }
            return (state != __instance.freeState && state != __instance.selectionState)
                || !CrewView.IsCrewView(__instance)
                || !CrewView.KeepsFrom(null);
        }
    }

    /// <summary>The camera may follow the aircraft again later, from an outside view or a seat change.</summary>
    [HarmonyPatch(typeof(UnitDebug), "UnitDebug_OnFollowingUnitSet")]
    internal static class NoSpectatorInfo
    {
        private static void Postfix(UnitDebug __instance, Unit unit)
        {
            if (unit != null && unit == CrewView.Crewed)
                CrewScreens.Try("spectator info", () => CrewView.HideInfo(__instance));
        }
    }

    [HarmonyPatch(typeof(CameraCockpitState))]
    internal static class CrewSeatCamera
    {
        [HarmonyPostfix, HarmonyPatch(nameof(CameraCockpitState.EnterState))]
        private static void Enter(CameraStateManager cam, ref Pilot ___pilot)
        {
            // The game leaves the cockpit view when this pilot dies, so it has to be the crew member's own.
            Pilot? own = CrewView.MoveViewToSeat(cam);
            if (own == null)
                return;
            ___pilot = own;
            cam.cameraPivot.SetParent(null);
            CrewView.StartCamera(cam);
        }

        [HarmonyPrefix, HarmonyPatch(nameof(CameraCockpitState.LeaveState))]
        private static void Leave(CameraStateManager cam) => CrewView.StopCamera(cam);

        [HarmonyPrefix, HarmonyPatch(nameof(CameraCockpitState.UpdateState))]
        private static bool Update(CameraStateManager cam) => CrewView.Hold(cam);
    }

    /// <summary>Through a camera the view turns as far as that camera does.</summary>
    [HarmonyPatch(typeof(CameraCockpitState), nameof(CameraCockpitState.UpdateState))]
    internal static class CrewTargetCamera
    {
        /// <summary>The game's limits are for a pilot's neck.</summary>
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            foreach (CodeInstruction instruction in code)
            {
                yield return instruction;
                if (instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float limit && (Mathf.Abs(limit) == 65f || Mathf.Abs(limit) == 165f))
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CrewTargetCamera), nameof(Limit)));
            }
        }

        private static void Postfix(CameraStateManager cam, ref float ___panView, ref float ___tiltView) =>
            CrewView.LookThroughLens(cam, ref ___panView, ref ___tiltView);

        /// <summary>As far as the front camera reaches, or just short of all the way round, where the game's own smoothing would spin back.</summary>
        private static float Limit(float limit) =>
            !CrewView.AtTargetCamera ? limit : Mathf.Sign(limit) * (Mathf.Abs(limit) > 90f ? CrewView.Reach : 89f);
    }

    /// <summary>
    /// CrewNoRattle skips the game's physics step of the cockpit view for crew, and with it the stall buffet sound
    /// (AoAFeedback), which the game keeps on the cockpit of the last aircraft that step ran for. So for someone who flew
    /// as pilot and is crew later, that is an aircraft long gone. Leaving the cockpit view then wrote to the removed sound
    /// whenever the new mission's clock was behind the old one's, which stopped the game halfway out of the view: the
    /// cockpit stayed hidden and the seat change never finished. With the sound gone, this
    /// forgets the aircraft and the time it was last used, so the game takes its own path for "no aircraft".
    /// </summary>
    [HarmonyPatch(typeof(AoAFeedback), nameof(AoAFeedback.RunAoAFeedback))]
    internal static class CrewStallSound
    {
        private static readonly AccessTools.FieldRef<AudioSource> Source =
            AccessTools.StaticFieldRefAccess<AudioSource>(AccessTools.Field(typeof(AoAFeedback), "_source"));
        private static readonly AccessTools.FieldRef<Aircraft> Last =
            AccessTools.StaticFieldRefAccess<Aircraft>(AccessTools.Field(typeof(AoAFeedback), "_aircraft"));
        private static readonly AccessTools.FieldRef<float> LastUpdate =
            AccessTools.StaticFieldRefAccess<float>(AccessTools.Field(typeof(AoAFeedback), "lastUpdate"));

        private static void Prefix()
        {
            if (Source() != null)
                return;
            Last() = null!;
            // Never, so the game doesn't take it for used a moment ago.
            LastUpdate() = float.NegativeInfinity;
        }
    }

    /// <summary>
    /// The game shakes the cockpit by how hard the velocity changes each physics step. Another player's aircraft
    /// is moved by network updates, which probably reads as constant shaking. Shake the game adds itself
    /// (hits, gunfire) is kept.
    /// </summary>
    [HarmonyPatch(typeof(CameraCockpitState), nameof(CameraCockpitState.FixedUpdateState))]
    internal static class CrewNoRattle
    {
        private static bool Prefix(CameraStateManager cam, ref float ___lowFreqShake, ref float ___highFreqShake,
            ref Vector3 ___camRelativePos, ref Vector3 ___camRelativeVel)
        {
            if (!CrewView.IsCrewView(cam))
                return true;
            ___lowFreqShake = Mathf.Lerp(___lowFreqShake, 0f, 5f * Time.fixedDeltaTime);
            ___highFreqShake = Mathf.Lerp(___highFreqShake, 0f, 4f * Time.fixedDeltaTime);
            // The skipped code also pulls the head back to centre, so keep it there.
            ___camRelativePos = Vector3.zero;
            ___camRelativeVel = Vector3.zero;
            return false;
        }
    }
}
