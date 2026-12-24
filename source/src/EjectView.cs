using System;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;
using UnityEngine.Rendering;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The player's own view after getting out of any aircraft, in flight or on the ground, where the game looks at them from outside. Only for someone
    /// who looked out of their seat when they left. The game's Switch View key goes to the outside view as ever.
    /// </summary>
    internal sealed class EjectView : CameraBaseState
    {
        private static readonly EjectView State = new EjectView();

        /// <summary>A mod that does the same for every aircraft. It works on whichever camera is on, so this one leaves it to it.</summary>
        private const string OtherMod = "com.nicho.nuclearoption.ejectfirstperson";

        private static PilotDismounted? left;
        private static bool ownView;

        /// <summary>The aircraft this player has just left, which the host's crew list may still have them on, or 0.</summary>
        private static uint leftAircraft;

        /// <summary>As in the seat they left, so the view goes out with them instead of jumping: the eyes from the head bone, and where they looked.</summary>
        private static Vector3 eyes;
        /// <summary>How far their own body was out of the view's way in the seat, and is after leaving it.</summary>
        private static Vector3 outOfView;
        private static float startPan;
        private static float startTilt;
        private static float raised;
        /// <summary>When the seat fired, in the game's physics time.</summary>
        private static float firedAt;

        private static readonly AccessTools.FieldRef<CameraCockpitState, float> PanOf = AccessTools.FieldRefAccess<CameraCockpitState, float>("panView");
        private static readonly AccessTools.FieldRef<CameraCockpitState, float> TiltOf = AccessTools.FieldRefAccess<CameraCockpitState, float>("tiltView");
        private static readonly AccessTools.FieldRef<CameraCockpitState, float> RaisedOf = AccessTools.FieldRefAccess<CameraCockpitState, float>("viewOffset");
        private static readonly AccessTools.FieldRef<PilotDismounted, EjectionSeat> SeatOf = AccessTools.FieldRefAccess<PilotDismounted, EjectionSeat>("ejectionSeat");
        private static readonly AccessTools.FieldRef<PilotDismounted, PilotDismounted.EjectType> EjectTypeOf = AccessTools.FieldRefAccess<PilotDismounted, PilotDismounted.EjectType>("ejectType");
        private static readonly AccessTools.FieldRef<EjectionSeat, float> DurationOf = AccessTools.FieldRefAccess<EjectionSeat, float>("duration");

        private PilotDismounted? body;
        private Transform? head;
        private Transform? model;
        private Vector3 modelPlace;
        private (Transform Bone, Vector3 Size)[] heads = Array.Empty<(Transform, Vector3)>();
        private Renderer[] hidden = Array.Empty<Renderer>();
        private float nearBefore;
        private float pan;
        private float tilt;

        // It looks down until the seat's motor stops. If the aircraft is in view then, it turns toward it once. Then it
        // lets go.
        private Aircraft? leftOne;
        private enum Stage { Released, Down, Nudge }
        private Stage stage;
        /// <summary>The turn of what carries the camera, against the body: as shown now, and where it eases to. Their own look goes on top.</summary>
        private Quaternion turn;
        private Quaternion turnTo;
        private float motorStops;

        // The seat's jolt: the game's cockpit camera inertia, as its cockpit
        // view does it (CameraCockpitState): a spring that pushes the eye against the acceleration, with its constants, its
        // 15 cm and the player's Cockpit Camera Inertia setting. It only moves the eye, never turns it.
        private Vector3 velocityPrev;
        private Vector3 camRelativePos;
        private Vector3 camRelativeVel;
        private float antiSlump;

        public static bool HasLeft(uint aircraftId) => aircraftId != 0 && aircraftId == leftAircraft;

        /// <summary>The host's crew list has caught up.</summary>
        public static void Forget() => leftAircraft = 0;

        /// <summary>The game does this for the pilot only, in the middle of setting the body up. This waits until that's done.</summary>
        public static void Update()
        {
            if (left is null)
                return;
            PilotDismounted outside = left;
            left = null;
            if (outside == null)
                return;
            CrewScreens.Try("view after leaving", () =>
            {
                CameraStateManager camera = SceneSingleton<CameraStateManager>.i;
                CrewView.StepOut();
                CrewScreens.Leave();
                if (camera.followingUnit != outside)
                    camera.SetFollowingUnit(outside);
                if (ownView && !OtherModIsOn())
                    camera.SwitchState(State);
            });
        }

        private static bool OtherModIsOn() =>
            Chainloader.PluginInfos.TryGetValue(OtherMod, out PluginInfo mod) && mod.Instance != null
            && (!mod.Instance.Config.TryGetEntry("General", "Enabled", out ConfigEntry<bool> on) || on.Value);

        [HarmonyPatch(typeof(Player), nameof(Player.SetPilotDismounted))]
        private static class Outside
        {
            private static void Postfix(Player __instance, PilotDismounted pilotDismounted)
            {
                if (!__instance.IsLocalPlayer || pilotDismounted == null
                    || !CrewRules.TryGetAircraft(pilotDismounted.parentUnit.Id, out Aircraft aircraft))
                    return;
                CameraStateManager camera = SceneSingleton<CameraStateManager>.i;
                bool inside = camera.followingUnit == aircraft && camera.currentState == camera.cockpitState;
                bool crewed = CrewView.IsCrewView(camera) || CrewView.JustLeft(aircraft);
                // A capsule lands long after it left, and by then they may be doing something else.
                if (!inside && !crewed && camera.followingUnit != aircraft)
                    return;
                left = pilotDismounted;
                // The game fires the seat right after this, in the same call.
                firedAt = Time.fixedTime;
                ownView = ViewRules.StaysFirstPerson(OptionsPage.EjectInside.Value, inside || CrewView.JustLeft(aircraft));
                CrewScreens.Try("eyes", () =>
                {
                    eyes = CrewBodies.EyeFromHead(aircraft);
                    outOfView = CrewBodies.OutOfView(aircraft);
                    startPan = PanOf(camera.cockpitState);
                    startTilt = TiltOf(camera.cockpitState);
                    raised = RaisedOf(camera.cockpitState);
                });
                // The host has told a pilot already.
                if (CrewView.Crewed == aircraft)
                    leftAircraft = aircraft.persistentID.Id;
            }
        }

        public override void EnterState(CameraStateManager cam)
        {
            body = cam.followingUnit as PilotDismounted;
            pan = startPan;
            tilt = startTilt;
            leftOne = body != null && CrewRules.TryGetAircraft(body.parentUnit.Id, out Aircraft from) ? from : null;
            turn = Quaternion.identity;
            if (body != null && EjectTypeOf(body) == PilotDismounted.EjectType.EjectionSeat && SeatOf(body) != null)
            {
                float duration = DurationOf(SeatOf(body));
                stage = Stage.Down;
                turnTo = Quaternion.Euler(90f, 0f, 0f);
                motorStops = firedAt + duration;
            }
            else
            {
                stage = Stage.Released;
                turnTo = Quaternion.identity;
            }
            SkinnedMeshRenderer[] skins = body == null
                ? Array.Empty<SkinnedMeshRenderer>()
                : body.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.GetComponentInParent<Parachute>() == null).ToArray();
            head = skins.SelectMany(s => s.bones).FirstOrDefault(b => b != null && b.name.EndsWith("head", StringComparison.OrdinalIgnoreCase));
            if (body != null && head == null)
                Plugin.Log.LogInfo("The ejected pilot has no head bone, bones: " + string.Join(", ", skins.SelectMany(s => s.bones).Where(b => b != null).Select(b => b.name)));
            // As in the seat: their own body without its head, unless they turned that off.
            bool show = ViewRules.ShowBody(true, true, true, false, head != null, OptionsPage.OwnBody.Value, OptionsPage.CrewBody.Value);
            heads = !show ? Array.Empty<(Transform, Vector3)>()
                : skins.SelectMany(s => s.bones).Where(b => b != null && b.name.EndsWith("head", StringComparison.OrdinalIgnoreCase)).Distinct()
                    .Select(b => (b, b.localScale)).ToArray();
            model = show && body != null && head != null ? CrewBodies.ModelRoot(body.transform, head) : null;
            if (model != null)
            {
                modelPlace = model.localPosition;
                model.localPosition -= outOfView;
            }
            hidden = show ? Array.Empty<Renderer>() : skins.Where(s => s.shadowCastingMode == ShadowCastingMode.On).ToArray<Renderer>();
            foreach (Renderer skin in hidden)
                skin.shadowCastingMode = ShadowCastingMode.ShadowsOnly;

            // Not attached to the body, because that can be removed from under it.
            cam.cameraPivot.SetParent(null);
            cam.transform.SetParent(cam.cameraPivot);
            cam.transform.localPosition = Vector3.zero;
            cam.transform.localRotation = Quaternion.identity;
            cam.cockpitCamRender.enabled = false;
            nearBefore = cam.mainCamera.nearClipPlane;
            cam.mainCamera.nearClipPlane = 0.1f;
            cam.SetDesiredFoV(PlayerSettings.defaultFoV, PlayerSettings.defaultFoV);
            CameraStateManager.cameraMode = CameraMode.orbit;
            FlightHud.EnableCanvas(false);
            velocityPrev = Vector3.zero;
            camRelativePos = Vector3.zero;
            camRelativeVel = Vector3.zero;
            antiSlump = 0f;
            Follow(cam);
        }

        public override void LeaveState(CameraStateManager cam)
        {
            foreach (Renderer skin in hidden.Where(r => r != null))
                skin.shadowCastingMode = ShadowCastingMode.On;
            hidden = Array.Empty<Renderer>();
            foreach ((Transform bone, Vector3 size) in heads)
            {
                if (bone != null)
                    bone.localScale = size;
            }
            heads = Array.Empty<(Transform, Vector3)>();
            if (model != null)
                model.localPosition = modelPlace;
            model = null;
            body = null;
            head = null;
            leftOne = null;
            stage = Stage.Released;
            cam.mainCamera.nearClipPlane = nearBefore;
            cam.cameraVelocity = Vector3.zero;
            cam.SetDesiredFoV(PlayerSettings.defaultExternalFoV, PlayerSettings.defaultExternalFoV);
        }

        public override void UpdateState(CameraStateManager cam)
        {
            if (body == null)
            {
                cam.SwitchState(cam.freeState);
                return;
            }
            if (GameManager.flightControlsEnabled && !CrewWindow.CursorInUse() && !RadialMenuMain.IsInUse())
            {
                float speed = 120f * PlayerSettings.viewSensitivity * Time.unscaledDeltaTime;
                pan = Mathf.Clamp(pan + GameManager.playerInput.GetAxis("Pan View") * speed, -165f, 165f);
                tilt = Mathf.Clamp(tilt + GameManager.playerInput.GetAxis("Tilt View") * speed * (PlayerSettings.viewInvertPitch ? -1f : 1f), -65f, 65f);
                Center(ref pan, ref tilt);
            }
            camRelativePos += camRelativeVel * Mathf.Min(Time.deltaTime, 0.01666667f);
            if (camRelativePos.magnitude > 0.15f)
            {
                camRelativeVel = Vector3.zero;
                camRelativePos = Vector3.ClampMagnitude(camRelativePos, 0.15f);
            }
            Follow(cam);
            if (stage == Stage.Down && Time.fixedTime >= motorStops)
            {
                if (leftOne != null && InView(cam, leftOne.transform.position))
                {
                    // Once, to where the aircraft is now. It isn't followed.
                    Transform at = body.transform;
                    turnTo = Quaternion.Inverse(at.rotation) * Quaternion.FromToRotation(cam.transform.forward, leftOne.transform.position - cam.transform.position) * at.rotation * turn;
                    stage = Stage.Nudge;
                }
                else
                {
                    stage = Stage.Released;
                    turnTo = Quaternion.identity;
                }
            }
            // The eased turn never arrives exactly, so within one degree counts as done.
            else if (stage == Stage.Nudge && Quaternion.Angle(turn, turnTo) < 1f)
            {
                stage = Stage.Released;
                turnTo = Quaternion.identity;
            }
        }

        private static bool InView(CameraStateManager cam, Vector3 place)
        {
            Vector3 seen = cam.mainCamera.WorldToViewportPoint(place);
            return seen.z > 0f && seen.x >= 0f && seen.x <= 1f && seen.y >= 0f && seen.y <= 1f;
        }

        private void Follow(CameraStateManager cam)
        {
            if (body == null)
                return;
            // Every frame, after the body's animation, which may set it again.
            foreach ((Transform bone, _) in heads)
            {
                if (bone != null)
                    bone.localScale = CrewBodies.Tiny;
            }
            Transform at = body.transform;
            Vector3 neck = head != null ? head.position : at.position + at.up * 0.6f;
            Vector3 eye = neck + at.rotation * (model != null ? eyes + outOfView : eyes);
            float step = Mathf.Min(2f * Time.unscaledDeltaTime / Mathf.Max(PlayerSettings.viewSmoothing, 0.01f), 1f);
            turn = Quaternion.Slerp(turn, turnTo, step);
            cam.cameraPivot.SetPositionAndRotation(eye + camRelativePos * PlayerSettings.cockpitCamInertia, at.rotation * turn);
            Look(cam, pan, tilt, raised);
            if (body.rb != null)
                cam.cameraVelocity = body.rb.linearVelocity;
        }

        /// <summary>The game's key to look straight ahead again.</summary>
        public static void Center(ref float pan, ref float tilt)
        {
            if (!GameManager.playerInput.GetButtonDown("Center"))
                return;
            pan = 0f;
            tilt = 0f;
            if (PlayerSettings.useTrackIR && PlayerSettings.headTrackerType != HeadTrackerType.None)
                HeadTrackerManager.Recenter();
        }

        /// <summary>
        /// A turn as pitch, side and roll, the right way up. Past straight down or up the same turn also reads as turned round
        /// and upside down, which is how Unity gives it.
        /// </summary>
        public static (float Pitch, float Yaw, float Roll) Upright(Vector3 euler)
        {
            float pitch = Mathf.DeltaAngle(0f, euler.x), yaw = Mathf.DeltaAngle(0f, euler.y), roll = Mathf.DeltaAngle(0f, euler.z);
            if (Mathf.Abs(roll) > 90f)
            {
                pitch = Mathf.Sign(pitch) * 180f - pitch;
                yaw = Mathf.DeltaAngle(0f, yaw + 180f);
                roll = Mathf.DeltaAngle(0f, roll + 180f);
            }
            return (pitch, yaw, roll);
        }

        private static bool Tracked => PlayerSettings.useTrackIR && PlayerSettings.headTrackerType != HeadTrackerType.None;

        /// <summary>What the game does with the head in the cockpit, head tracker included.</summary>
        public static void Look(CameraStateManager cam, float pan, float tilt, float raised)
        {
            Quaternion look = Quaternion.Euler(tilt, pan, 0f);
            bool tracked = Tracked;
            Vector3 moved = raised * (Vector3.up + 0.5f * Vector3.forward);
            if (tracked)
                (moved, look) = HeadTrackerManager.GetOffset(Vector3.zero, look);
            float side = Mathf.DeltaAngle(0f, tracked ? look.eulerAngles.y : pan);
            moved.x += Mathf.Lerp(0f, 0.2f, Mathf.Abs(side * 0.015f) - 0.5f) * Mathf.Sign(side);
            cam.transform.localPosition = new Vector3(Mathf.Clamp(moved.x, -0.25f, 0.25f), Mathf.Clamp(moved.y, -0.15f, 0.15f), Mathf.Clamp(moved.z, -0.1f, 0.45f));
            cam.transform.localRotation = look;
        }

        /// <summary>The game's cockpit camera inertia, fed by the body. A body the game holds still has no speed of its own to go by.</summary>
        public override void FixedUpdateState(CameraStateManager cam)
        {
            if (body == null || body.rb == null || !(Time.deltaTime > 0f))
                return;
            Vector3 pointVelocity = body.rb.isKinematic ? Vector3.zero : body.rb.GetPointVelocity(cam.transform.position);
            Vector3 accel = velocityPrev == Vector3.zero || pointVelocity == Vector3.zero ? Vector3.zero : (pointVelocity - velocityPrev) / Time.deltaTime;
            Vector3 vector = -500f * camRelativePos.magnitude * camRelativePos.normalized;
            float num = Vector3.Dot(cam.transform.up, -camRelativePos);
            antiSlump += num * 1000f * Time.deltaTime;
            vector += cam.transform.up * antiSlump;
            camRelativeVel += (-Vector3.ClampMagnitude(accel, 500f) + vector) * Time.deltaTime;
            camRelativeVel -= Vector3.ClampMagnitude(camRelativeVel * 20f * Time.deltaTime, camRelativeVel.magnitude);
            velocityPrev = pointVelocity;
        }

        public override void ChangeState(CameraStateManager cam) => cam.SwitchState(body != null ? (CameraBaseState)cam.orbitState : cam.freeState);
    }
}
