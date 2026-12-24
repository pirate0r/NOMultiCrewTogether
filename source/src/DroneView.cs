using System.Collections.Generic;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The view out of a Hammerhead that's still loaded, through the drop, until it appears as an aircraft and the game's own
    /// cockpit view takes over. What hangs in the bay is only a model, so this looks from where its cockpit will be.
    /// </summary>
    internal sealed class DroneView : CameraBaseState
    {
        private static readonly DroneView State = new DroneView();

        private static Aircraft? home;
        private static MountedUnit? mount;

        private Vector3 eye;
        private Quaternion facing;
        private Vector3 place;
        private Quaternion turn;
        private Vector3 speed;
        /// <summary>
        /// The real aircraft the view is in once it has appeared, and how the view was turned from its cockpit then, eased
        /// away. The place is the aircraft's own view point from the first frame: easing a gap in place took the view
        /// through the Hammerhead's body.
        /// </summary>
        private Aircraft? inside;
        private Quaternion turnedFrom;
        private float easedFrom;
        /// <summary>
        /// The aircraft of this kind that were there the last frame the bay's model showed, so the one it becomes can be
        /// told apart.
        /// </summary>
        private readonly HashSet<Aircraft> there = new HashSet<Aircraft>();
        /// <summary>Where the bay's view point would be by now, falling as the aircraft does; never from an aircraft not yet known as ours.</summary>
        private Vector3 fell;
        private Vector3 fellSpeed;

        // On a joining PC the nose would be gone for a few frames and the view would fall back towards the bay before the
        // real one appears, and on the host it would step back when the HUD comes on. So: until the real aircraft is there, a copy of the bay's model goes on from where the bay let go of it, moving away
        // from the aircraft that dropped it as the game sends it (the rail's speed, then gravity); once it's there, any
        // difference and any jump of it is eased away the game's way (Ease), with a copy of its body drawn where the view
        // is, so the camera never leaves the body it shows.
        private static readonly AccessTools.FieldRef<MountedUnit, Vector3> RailVector = AccessTools.FieldRefAccess<MountedUnit, Vector3>("railVector");
        private static readonly AccessTools.FieldRef<MountedUnit, float> RailSpeed = AccessTools.FieldRefAccess<MountedUnit, float>("railSpeed");
        /// <summary>The bay's model in the dropping aircraft's own space, the last frame it showed, and how fast the rail sent it.</summary>
        private Vector3 bayAt;
        private Quaternion bayTurn = Quaternion.identity;
        private Vector3 bayGoes;
        private bool released;
        private float releasedAt;
        private int waited;
        /// <summary>Where the view is from the real aircraft's view point, eased away, and where that was last frame.</summary>
        private Vector3 offset;
        private Vector3 lastEye;
        /// <summary>Checks left for the jump when it becomes this player's: the two frames after the host says so.</summary>
        private int watchJump;
        /// <summary>A copy of the bay's model, or of the real aircraft's body while the view is off it, and the real one's hidden parts.</summary>
        private GameObject? ghost;
        private bool ghostOfBay;
        private readonly List<Renderer> hidden = new List<Renderer>();
        /// <summary>Below this the view and the body are taken as one; the size of a mark on the screen, not a rule of the game.</summary>
        private const float Together = 0.01f;
        private float pan;
        private float tilt;
        private float nearBefore;

        private static CameraStateManager Camera => SceneSingleton<CameraStateManager>.i;

        public static bool On => home != null && Camera != null && Camera.currentState == State;

        public static void Start(Aircraft aircraft, int index)
        {
            List<MountedUnit> mounts = CrewDrones.MountsOf(aircraft);
            if (index >= mounts.Count || mounts[index] == null || (On && mount == mounts[index]))
                return;
            home = null;
            SceneSingleton<DynamicMap>.i.Minimize();
            if (Camera.followingUnit != aircraft)
                Camera.SetFollowingUnit(aircraft);
            home = aircraft;
            mount = mounts[index];
            Camera.SwitchState(State);
        }

        public static void Stop()
        {
            DroneBoot.Stop();
            bool on = On;
            home = null;
            mount = null;
            if (on)
                Camera.SwitchState(Camera.followingUnit != null ? (CameraBaseState)Camera.orbitState : Camera.freeState);
        }

        /// <summary>As in a seat, nothing they click may take the camera away, except their own aircraft appearing.</summary>
        public static bool KeepsFrom(Unit? unit) =>
            On && unit != home && !home!.disabled && !CrewView.BeingLost && !(unit != null && GameManager.IsLocalAircraft(unit));

        public static bool Blocks(CameraStateManager camera, CameraBaseState next) =>
            On && next != State && camera.followingUnit == home && !home!.disabled && !CrewView.BeingLost;

        public override void EnterState(CameraStateManager cam)
        {
            Aircraft prefab = mount!.definition.unitPrefab.GetComponent<Aircraft>();
            Transform root = prefab.transform;
            // The game puts the aircraft this much higher than the cargo it replaces.
            eye = Quaternion.Inverse(root.rotation) * (prefab.cockpitViewPoint.position - root.position) + Vector3.up * mount.definition.spawnOffset.y;
            facing = Quaternion.Inverse(root.rotation) * prefab.cockpit.transform.rotation;
            pan = 0f;
            tilt = 0f;
            speed = Vector3.zero;
            place = Vector3.zero;
            inside = null;
            released = false;
            waited = 0;
            offset = Vector3.zero;
            Clean();
            Remember();

            cam.cameraPivot.SetParent(null);
            cam.transform.SetParent(cam.cameraPivot);
            cam.transform.localPosition = Vector3.zero;
            cam.transform.localRotation = Quaternion.identity;
            cam.cockpitCamRender.enabled = false;
            nearBefore = cam.mainCamera.nearClipPlane;
            cam.mainCamera.nearClipPlane = 0.2f;
            cam.SetDesiredFoV(PlayerSettings.defaultFoV, PlayerSettings.defaultFoV);
            CameraStateManager.cameraMode = CameraMode.orbit;
            FlightHud.EnableCanvas(false);
            Follow(cam);
        }

        public override void LeaveState(CameraStateManager cam)
        {
            // As the eject view does: the camera this hands over to keeps whatever it finds.
            // Only what it took, as CrewView.StopCamera: a near distance of 0 would break the picture.
            if (nearBefore > 0f)
                cam.mainCamera.nearClipPlane = nearBefore;
            nearBefore = 0f;
            cam.cameraVelocity = Vector3.zero;
            Clean();
        }

        public override void UpdateState(CameraStateManager cam)
        {
            if (GameManager.flightControlsEnabled && !CrewWindow.CursorInUse() && !RadialMenuMain.IsInUse())
            {
                float by = 120f * PlayerSettings.viewSensitivity * Time.unscaledDeltaTime;
                pan = Mathf.Clamp(pan + GameManager.playerInput.GetAxis("Pan View") * by, -165f, 165f);
                tilt = Mathf.Clamp(tilt + GameManager.playerInput.GetAxis("Tilt View") * by * (PlayerSettings.viewInvertPitch ? -1f : 1f), -65f, 65f);
                EjectView.Center(ref pan, ref tilt);
            }
            Follow(cam);
        }

        private void Follow(CameraStateManager cam)
        {
            if (mount != null && mount.gameObject.activeInHierarchy)
            {
                Transform at = mount.transform;
                Vector3 now = at.position + at.rotation * eye;
                // The game now and then moves the whole world to keep the camera near its origin.
                if (Time.deltaTime > 0f && place != Vector3.zero && (now - place).sqrMagnitude < 2500f)
                    speed = (now - place) / Time.deltaTime;
                place = now;
                turn = at.rotation * facing;
                fell = place;
                fellSpeed = speed;
                if (home != null)
                {
                    Transform from = home.transform;
                    bayAt = from.InverseTransformPoint(at.position);
                    bayTurn = Quaternion.Inverse(from.rotation) * at.rotation;
                    // The speed the game gives it on top of the aircraft's own (MountedUnit.RailLaunch).
                    bayGoes = from.InverseTransformVector(at.TransformVector(RailVector(mount)) * RailSpeed(mount));
                }
                released = false;
                // The bay's model is back, after a rearm: no copy of it.
                Clean();
                Remember();
            }
            else
            {
                if (!released)
                {
                    released = true;
                    releasedAt = Time.time;
                    waited = 0;
                }
                Falling(out Vector3 bay, out Quaternion bayRotation);
                Aircraft? drone = Dropped() ?? Appeared();
                if (drone == null || drone.cockpitViewPoint == null)
                {
                    // Out of the bay, and the aircraft itself is still on its way from the host.
                    waited++;
                    if (inside == null)
                        Show(mount != null ? mount.transform : null, true, bay, bayRotation);
                    else
                        Clean(); // Destroyed in the fall: its wreck shows at once.
                    place = fell;
                    turn = bayRotation * facing;
                    speed = fellSpeed;
                }
                else
                    Into(drone);
            }
            cam.cameraPivot.SetPositionAndRotation(place, turn);
            EjectView.Look(cam, pan, tilt, 0f);
            cam.cameraVelocity = speed;
        }

        /// <summary>
        /// The game's own way, for a pilot who bailed out, from where this PC had them to where the network has them: a
        /// step of the remaining way each frame, the larger the longer it's been, all of it after 12 seconds.
        /// </summary>
        public static Vector3 Ease(Vector3 left, float since)
        {
            float t = (Time.time - since) / 12f;
            return t >= 1f ? Vector3.zero : Vector3.Lerp(left, Vector3.zero, t);
        }

        /// <summary>Lists the aircraft of the bay's kind that are there now.</summary>
        private void Remember()
        {
            there.Clear();
            foreach (Aircraft other in UnitRegistry.allAircraft)
            {
                if (other != null && mount != null && other.definition == mount.definition)
                    there.Add(other);
            }
        }

        /// <summary>
        /// Where the bay's model would be by now: going on from the aircraft that dropped it as that one is shown on this
        /// PC, at the rail's speed, falling from it. Without that aircraft, on from its last speed.
        /// </summary>
        private void Falling(out Vector3 bay, out Quaternion rotation)
        {
            float t = Time.time - releasedAt;
            Vector3 before = fell;
            if (home != null && !home.disabled)
            {
                Transform from = home.transform;
                bay = from.TransformPoint(bayAt) + from.TransformVector(bayGoes) * t + 0.5f * t * t * Physics.gravity;
                rotation = from.rotation * bayTurn;
                fell = bay + rotation * eye;
                if (Time.deltaTime > 0f && (fell - before).sqrMagnitude < 2500f)
                    fellSpeed = (fell - before) / Time.deltaTime;
            }
            else
            {
                fell += fellSpeed * Time.deltaTime;
                fellSpeed += Physics.gravity * Time.deltaTime;
                rotation = turn * Quaternion.Inverse(facing);
                bay = fell - rotation * eye;
            }
        }

        /// <summary>The view in the real aircraft, at its view point and whatever is left to ease away.</summary>
        private void Into(Aircraft drone)
        {
            Vector3 view = drone.cockpitViewPoint.position;
            Quaternion cockpit = drone.cockpit.transform.rotation;
            if (drone != inside)
            {
                offset = fell - view;
                turnedFrom = Quaternion.Inverse(cockpit) * turn;
                easedFrom = Time.time;
                inside = drone;
                lastEye = view;
                watchJump = 0;
                Clean();
            }
            else
            {
                // On the host it moved once as it became this player's; only then is a jump looked
                // for, as a frame's flight off from its speed would turn up every frame on a joining PC.
                Vector3 jump = view - (lastEye + drone.rb.linearVelocity * Time.deltaTime);
                if (watchJump > 0)
                {
                    watchJump--;
                    if (jump.sqrMagnitude < 2500f && jump.sqrMagnitude > Together * Together)
                    {
                        // An ease under way goes on as it is; one that has ended starts again.
                        if (offset.sqrMagnitude <= Together * Together)
                            easedFrom = Time.time;
                        offset -= jump;
                    }
                }
            }
            lastEye = view;
            // The AI has it while it falls clear. They look out of it until it's theirs, with its screens already on.
            if (CrewScreens.Boarded != drone && drone == Dropped())
            {
                CrewScreens.Try("drone screens", () => CrewScreens.Board(drone));
                FlightHud.EnableCanvas(true);
                watchJump = 2;
            }
            offset = Ease(offset, easedFrom);
            if (offset.sqrMagnitude > Together * Together)
                Show(drone.transform, false, drone.transform.position + offset, drone.transform.rotation);
            else
                Clean();
            turnedFrom = Quaternion.Slerp(turnedFrom, Quaternion.identity, Mathf.Clamp01((Time.time - easedFrom) / 12f));
            place = view + offset;
            turn = cockpit * turnedFrom;
            speed = drone.rb.linearVelocity;
        }

        /// <summary>
        /// Draws a copy of a body at a place: the bay's model while the real aircraft is on its way, or the real one's body
        /// with the real one hidden while the view is off it.
        /// </summary>
        private void Show(Transform? body, bool ofBay, Vector3 at, Quaternion rotation)
        {
            if (body == null)
                return;
            if (ghost != null && ghostOfBay != ofBay)
                Clean();
            if (ghost == null)
            {
                ghost = Copy(body);
                ghostOfBay = ofBay;
                if (!ofBay)
                {
                    foreach (Renderer part in body.GetComponentsInChildren<Renderer>())
                    {
                        if (part.enabled && (part is MeshRenderer || part is SkinnedMeshRenderer))
                        {
                            part.enabled = false;
                            hidden.Add(part);
                        }
                    }
                }
            }
            ghost.transform.SetPositionAndRotation(at, rotation);
        }

        /// <summary>Takes the copy away and shows the real body again.</summary>
        private void Clean()
        {
            if (ghost != null)
                Object.Destroy(ghost);
            ghost = null;
            foreach (Renderer part in hidden)
            {
                if (part != null)
                    part.enabled = true;
            }
            hidden.Clear();
        }

        /// <summary>A copy of what a body draws, as it is now, nearest detail only, with nothing that acts.</summary>
        private static GameObject Copy(Transform body)
        {
            var copy = new GameObject("NOMultiCrewTogether drop body");
            var farther = new HashSet<Renderer>();
            foreach (LODGroup group in body.GetComponentsInChildren<LODGroup>(true))
            {
                LOD[] lods = group.GetLODs();
                for (int i = 1; i < lods.Length; i++)
                {
                    foreach (Renderer far in lods[i].renderers)
                    {
                        if (far != null)
                            farther.Add(far);
                    }
                }
            }
            Quaternion back = Quaternion.Inverse(body.rotation);
            foreach (MeshRenderer part in body.GetComponentsInChildren<MeshRenderer>(true))
            {
                MeshFilter? shape = part.GetComponent<MeshFilter>();
                if (!part.enabled || !part.gameObject.activeSelf || farther.Contains(part) || shape == null || shape.sharedMesh == null)
                    continue;
                var piece = new GameObject(part.name);
                piece.layer = part.gameObject.layer;
                piece.transform.SetParent(copy.transform, false);
                piece.transform.localPosition = back * (part.transform.position - body.position);
                piece.transform.localRotation = back * part.transform.rotation;
                piece.transform.localScale = part.transform.lossyScale;
                piece.AddComponent<MeshFilter>().sharedMesh = shape.sharedMesh;
                MeshRenderer drawn = piece.AddComponent<MeshRenderer>();
                drawn.sharedMaterials = part.sharedMaterials;
                drawn.shadowCastingMode = part.shadowCastingMode;
                drawn.receiveShadows = part.receiveShadows;
            }
            return copy;
        }

        /// <summary>
        /// The aircraft the one in the bay became, before the host has said whose it is: of the same kind, not there the
        /// last frame the bay showed, nobody's, and the nearest to where the bay would be by now if two dropped at once.
        /// </summary>
        private Aircraft? Appeared()
        {
            if (mount == null)
                return null;
            Aircraft? nearest = null;
            float best = float.MaxValue;
            foreach (Aircraft other in UnitRegistry.allAircraft)
            {
                if (other == null || other.disabled || other.definition != mount.definition || there.Contains(other) || other.Player != null)
                    continue;
                float distance = other.cockpitViewPoint == null ? float.MaxValue : (other.cockpitViewPoint.position - fell).sqrMagnitude;
                if (nearest == null || distance < best)
                {
                    nearest = other;
                    best = distance;
                }
            }
            return nearest;
        }

        private static Aircraft? Dropped() =>
            CrewClient.Crew is Crew crew && GameManager.GetLocalPlayer(out Player me) && CrewRules.TryGetAircraft(crew.DroneOf(me.NetId), out Aircraft drone)
                && !drone.disabled ? drone : null;

        public override void FixedUpdateState(CameraStateManager cam)
        {
        }

        /// <summary>There's no outside view of something in a bay.</summary>
        public override void ChangeState(CameraStateManager cam)
        {
        }
    }
}
