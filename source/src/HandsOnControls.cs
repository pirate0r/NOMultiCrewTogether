using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NuclearOption.NetworkTransforms;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Seated bodies hold the stick and throttle in front of them. Each frame, after the game has posed them, the arms are bent
    /// so the palm sits on the grip of the game's own stick and throttle models. No animation files: two-bone IK on the
    /// body's own upper arm, forearm and hand. A hand with nothing in reach, or whose control is hidden, keeps the game's
    /// seated pose. Once a hand has hold it keeps it, and the shoulder comes forward when the control goes past arm's length.
    /// A control two seats can reach is held only from the seat that flies. The game only moves the sticks in your own
    /// aircraft; in others this moves them the same way, from the controls the game sends, eased between its updates.
    /// Where on each control the palm goes, and the wrist's turn, come from a table per control model and hand
    /// (set by eye); a model not in it gets a guess: a hand's length down from the top of a stick, the middle of a throttle.
    /// </summary>
    internal static class HandsOnControls
    {
        /// <summary>Where the palm goes, in the control's own space, and the wrist's turn on top of pointing at it.</summary>
        internal struct GripSetting
        {
            public Vector3 Grip;
            public Vector3 Wrist;
            /// <summary>On a throttle: the wrist at half and at full, if set. In between it blends; unset is the same as Wrist.</summary>
            public Vector3? WristHalf, WristFull;

            /// <summary>The wrist with the throttle at 0 to 1: Wrist at zero, WristHalf at half, WristFull at full.</summary>
            public Vector3 WristAt(float throttle)
            {
                Vector3 half = WristHalf ?? Wrist, full = WristFull ?? half;
                throttle = Mathf.Clamp01(throttle);
                return throttle <= 0.5f ? Vector3.Lerp(Wrist, half, throttle * 2f) : Vector3.Lerp(half, full, (throttle - 0.5f) * 2f);
            }
        }

        /// <summary>
        /// The grips for every plane, set by eye, per control model and hand. A control and hand not here takes
        /// the other hand's, mirrored, or the guess.
        /// </summary>
        internal static readonly Dictionary<string, GripSetting> BuiltIn = new Dictionary<string, GripSetting>
        {
            ["attackhelo1_joystick|R"] = new GripSetting { Grip = new Vector3(-0.0191f, 0.2283f, -0.0246f), Wrist = new Vector3(0f, 0f, 0f) },
            ["attackhelo1_throttle|L"] = new GripSetting { Grip = new Vector3(0.5217f, 1.0707f, 0.1291f), Wrist = new Vector3(0f, -72f, 0f) },
            ["cargoJet1_joystick|L"] = new GripSetting { Grip = new Vector3(-0.0016f, 0.6074f, -0.1677f), Wrist = new Vector3(0f, 0f, 0f) },
            ["cargoJet1_throttle|R"] = new GripSetting { Grip = new Vector3(0.0027f, 0.2002f, -0.1858f), Wrist = new Vector3(16.3636f, 75.2727f, 13f), WristHalf = new Vector3(16.3636f, 75.2727f, 7f), WristFull = new Vector3(16.3636f, 75.2727f, -7f) },
            ["CAS1_joystick|R"] = new GripSetting { Grip = new Vector3(-0.0048f, 0.1148f, -0.022f), Wrist = new Vector3(0f, 0f, 0f) },
            ["CAS1_throttle|L"] = new GripSetting { Grip = new Vector3(0.056f, 1.8365f, 0.2851f), Wrist = new Vector3(16.3637f, -65.4544f, -6.5454f) },
            ["COIN_joystick|R"] = new GripSetting { Grip = new Vector3(0f, 0.3229f, -0.0219f), Wrist = new Vector3(0f, 0f, 0f) },
            ["COIN_throttle|L"] = new GripSetting { Grip = new Vector3(0.0685f, 0.0808f, -0.0014f), Wrist = new Vector3(0f, -72f, 0f) },
            ["EW1_joystick|L"] = new GripSetting { Grip = new Vector3(-0.0071f, 0.6074f, -0.165f), Wrist = new Vector3(0f, 0f, 0f) },
            ["EW1_throttle|R"] = new GripSetting { Grip = new Vector3(0f, 0.1008f, -0.2347f), Wrist = new Vector3(0f, 75.2727f, 0f) },
            ["fastBomber1_joystick|L"] = new GripSetting { Grip = new Vector3(-0.0126f, 0.4676f, -0.1678f), Wrist = new Vector3(0f, -13.0909f, 0f) },
            ["fastBomber1_throttle|R"] = new GripSetting { Grip = new Vector3(0f, 0.209f, -0.2106f), Wrist = new Vector3(0f, 75.2727f, 0f) },
            ["fighter1_joystick|R"] = new GripSetting { Grip = new Vector3(-0.0364f, 0.1221f, -0.0266f), Wrist = new Vector3(0f, 0f, -16.3636f) },
            ["fighter1_throttle|L"] = new GripSetting { Grip = new Vector3(0.0541f, 1.0522f, -0.078f), Wrist = new Vector3(0f, -72f, 0f) },
            ["Multirole1_joystick|R"] = new GripSetting { Grip = new Vector3(-0.0536f, 0.0913f, -0.013f), Wrist = new Vector3(0f, 0f, 0f) },
            ["Multirole1_throttle|L"] = new GripSetting { Grip = new Vector3(0.0771f, 0.3502f, -0.059f), Wrist = new Vector3(0f, -72f, 0f) },
            ["quadVTOL1_joystick|R"] = new GripSetting { Grip = new Vector3(-0.0021f, 0.7102f, -0.0543f), Wrist = new Vector3(13.0909f, 0f, 0f) },
            ["quadVTOL1_throttle|L"] = new GripSetting { Grip = new Vector3(0.0674f, 1.8933f, -0.2212f), Wrist = new Vector3(19.6364f, -68.7272f, -22.9091f) },
            ["sfb_joystick|L"] = new GripSetting { Grip = new Vector3(0.0041f, 0.6809f, -0.1759f), Wrist = new Vector3(13.0909f, 6.5455f, 0f) },
            ["sfb_throttle|R"] = new GripSetting { Grip = new Vector3(-0.0027f, 0.2134f, -0.222f), Wrist = new Vector3(0f, 75.2727f, 0f) },
            ["smallFighter1_joystick|R"] = new GripSetting { Grip = new Vector3(0.0143f, 0.0712f, -0.0302f), Wrist = new Vector3(16.3636f, -16.3636f, -26.1818f) },
            ["smallFighter1_throttle|L"] = new GripSetting { Grip = new Vector3(-0.3724f, 2.6078f, -0.2485f), Wrist = new Vector3(19.6364f, -72f, -26.1818f) },
            ["trainer_joystick|R"] = new GripSetting { Grip = new Vector3(-0.0088f, 0.1211f, -0.0048f), Wrist = new Vector3(0f, 0f, 0f) },
            ["trainer_throttle|L"] = new GripSetting { Grip = new Vector3(0.0487f, 1.0889f, 0.0428f), Wrist = new Vector3(0f, -72f, 0f) },
            ["utilityHelo1_collective|L"] = new GripSetting { Grip = new Vector3(0.0159f, 0.3043f, 0.5166f), Wrist = new Vector3(0f, -19.6364f, 0f) },
            ["utilityHelo1_joystick|R"] = new GripSetting { Grip = new Vector3(0.0015f, 0.7538f, -0.1901f), Wrist = new Vector3(13.0909f, 0f, 0f) },
            ["VTOLTrainer1_joystick|R"] = new GripSetting { Grip = new Vector3(-0.0041f, 0.157f, -0.0867f), Wrist = new Vector3(0f, 0f, 0f) },
            ["VTOLTrainer1_throttle|L"] = new GripSetting { Grip = new Vector3(0.044f, 1.5792f, -0.0075f), Wrist = new Vector3(0f, -78.5455f, 0f) },
        };

        /// <summary>This hand's, else the other hand's mirrored, from the built-in table.</summary>
        private static GripSetting? Lookup(Control control, Arm arm)
        {
            string other = $"{control.Model}|{(arm.Side == "L" ? "R" : "L")}";
            if (BuiltIn.TryGetValue(Key(control, arm), out GripSetting set))
                return set;
            if (BuiltIn.TryGetValue(other, out GripSetting mirrored))
                return new GripSetting
                {
                    Grip = new Vector3(-mirrored.Grip.x, mirrored.Grip.y, mirrored.Grip.z),
                    Wrist = Mirror(mirrored.Wrist),
                    WristHalf = mirrored.WristHalf is Vector3 half ? Mirror(half) : (Vector3?)null,
                    WristFull = mirrored.WristFull is Vector3 full ? Mirror(full) : (Vector3?)null,
                };
            return null;
        }

        private static readonly AccessTools.FieldRef<Pilot, SkinnedMeshRenderer> ModelOf = GameMembers.PilotModel();
        private static readonly FieldInfo Sticks = GameMembers.CockpitSticks();
        private static readonly FieldInfo Levers = AccessTools.Field(typeof(Cockpit), "throttles");

        /// <summary>A stick or throttle as the game's Cockpit lists it, with what moves it.</summary>
        internal sealed class Control
        {
            public Transform Part = null!;
            public string Model = "";
            /// <summary>The aircraft's prefab name, such as COIN.</summary>
            public string Aircraft = "";
            public float Range;
            public bool Stick, Rotation, Motion;
            /// <summary>In the control's own space: the far end of its longest side, and the middle of its box.</summary>
            public Vector3 Tip, Middle;
            /// <summary>Where it sits with the controls at rest, in its parent: the game moves sticks and throttles from there.</summary>
            public Vector3 RestPosition;
            public Quaternion RestRotation = Quaternion.identity;
            public Renderer[] Looks = Array.Empty<Renderer>();
        }

        internal sealed class Arm
        {
            public string Side = "";
            public Transform Upper = null!, Fore = null!, Hand = null!;
            /// <summary>The bone at the end of the hand, when the skeleton has one. Without it the wrist goes onto the grip.</summary>
            public Transform? End;
            public Control? Holding;
        }

        internal sealed class Seat
        {
            public int Index;
            public Pilot Body = null!;
            public SkinnedMeshRenderer Model = null!;
            public Arm? Left, Right;
        }

        private sealed class Known
        {
            public Cockpit Cockpit = null!;
            public List<Control> Controls = new List<Control>();
            public List<Seat> Seats = new List<Seat>();
            // The controls as shown, and where they're going, for an aircraft whose cockpit the game doesn't run here.
            public float Pitch, Roll, Throttle, FromPitch, FromRoll, FromThrottle, ToPitch, ToRoll, ToThrottle, Since;
            public float Interval;
        }

        private static readonly Dictionary<Aircraft, Known?> known = new Dictionary<Aircraft, Known?>();
        private static readonly Dictionary<Transform, (Vector3 Position, Quaternion Rotation)> moved = new Dictionary<Transform, (Vector3, Quaternion)>();
        private static readonly HashSet<string> told = new HashSet<string>();

        private static void TellOnce(string what)
        {
            if (told.Add(what))
                Plugin.Log.LogInfo(what);
        }

        internal static string Key(Control control, Arm arm) => $"{control.Model}|{arm.Side}";

        /// <summary>Every stick and throttle learned so far, in aircraft with a body that has both arms.</summary>
        internal static IEnumerable<Control> Seen()
        {
            foreach (Known? info in known.Values)
            {
                if (info == null || !info.Seats.Any(s => s.Left != null && s.Right != null))
                    continue;
                foreach (Control control in info.Controls)
                    yield return control;
            }
        }

        /// <summary>
        /// First thing each frame, before the game's animation: the arms back as the game had them. Where it poses them again
        /// this changes nothing; where it doesn't, a shoulder or wrist turn would otherwise add up frame after frame.
        /// </summary>
        public static void LetGo()
        {
            foreach (KeyValuePair<Transform, (Vector3 Position, Quaternion Rotation)> bone in moved)
            {
                if (bone.Key != null)
                    bone.Key.SetLocalPositionAndRotation(bone.Value.Position, bone.Value.Rotation);
            }
            moved.Clear();
        }

        private static void Keep(Transform bone)
        {
            if (!moved.ContainsKey(bone))
                moved[bone] = (bone.localPosition, bone.localRotation);
        }

        /// <summary>From Plugin.LateUpdate: after the game's animation and its own stick movement this frame.</summary>
        public static void LateUpdate()
        {
            foreach (Aircraft gone in known.Keys.Where(a => a == null).ToArray())
                known.Remove(gone);
            foreach (Aircraft aircraft in UnitRegistry.allAircraft)
            {
                if (aircraft == null || aircraft.disabled || aircraft.pilots == null)
                    continue;
                if (!known.TryGetValue(aircraft, out Known? info))
                    known[aircraft] = info = Learn(aircraft);
                if (info == null || info.Cockpit == null || !info.Seats.Any(s => s.Model != null && s.Model.isVisible))
                    continue;
                if (!info.Cockpit.enabled)
                    Move(aircraft, info);
                Hold(aircraft, info);
            }
        }

        private static Known? Learn(Aircraft aircraft)
        {
            if (!(CrewParts.Find<Cockpit>(aircraft) is Cockpit cockpit) || cockpit == null)
                return null;
            if (Sticks == null || Levers == null)
                TellOnce("Hands on the stick and throttle: the game's cockpit no longer lists them the same way, so hands stay as the game poses them.");
            var info = new Known { Cockpit = cockpit };
            foreach (object stick in Sticks?.GetValue(cockpit) as Array ?? Array.Empty<object>())
                Add(info, stick, true);
            foreach (object lever in Levers?.GetValue(cockpit) as Array ?? Array.Empty<object>())
                Add(info, lever, false);
            string prefab = aircraft.name.Replace("(Clone)", "").Trim();
            foreach (Control control in info.Controls)
                control.Aircraft = prefab;
            if (info.Controls.Count == 0)
            {
                TellOnce($"Hands on the stick and throttle: no stick or throttle found in the {aircraft.unitName}'s cockpit.");
                return null;
            }
            for (int index = 0; index < aircraft.pilots.Length; index++)
            {
                Pilot body = aircraft.pilots[index];
                if (body == null || !(ModelOf(body) is SkinnedMeshRenderer model) || model == null)
                    continue;
                var seat = new Seat { Index = index, Body = body, Model = model, Left = ArmOf(model, "L"), Right = ArmOf(model, "R") };
                if (seat.Left == null || seat.Right == null)
                    TellOnce($"Hands on the stick and throttle: a body in the {aircraft.unitName} has no upperarm, forearm and hand bones on both sides, so it keeps the game's pose. Bones: "
                        + string.Join(", ", model.bones.Where(b => b != null).Select(b => b.name)));
                info.Seats.Add(seat);
            }
            AircraftNetworkTransform? sync = aircraft.GetComponent<AircraftNetworkTransform>();
            info.Interval = sync != null ? sync.SyncInterval * Mathf.Max(1, sync.SendInputsInterval) : 0.2f;
            return info;
        }

        private static void Add(Known info, object control, bool stick)
        {
            Type type = control.GetType();
            var part = AccessTools.Field(type, "transform")?.GetValue(control) as Transform;
            if (part == null)
                return;
            var added = new Control
            {
                Part = part,
                Model = ModelName(part),
                Range = AccessTools.Field(type, "range")?.GetValue(control) is float range ? range : 0f,
                Stick = stick,
                Rotation = !stick && AccessTools.Field(type, "rotation")?.GetValue(control) is bool rotation && rotation,
                Motion = !stick && AccessTools.Field(type, "motion")?.GetValue(control) is bool motion && motion,
                Looks = part.GetComponentsInChildren<Renderer>(true),
            };
            // Cockpit's Joystick and Throttle set these outright: a stick's angles and a turning throttle's from zero, a
            // sliding throttle's place from zero. Whatever they don't set stays as the model has it.
            bool turns = stick || added.Rotation;
            added.RestRotation = turns ? Quaternion.identity : part.localRotation;
            added.RestPosition = added.Motion ? Vector3.zero : part.localPosition;
            Shape(added);
            info.Controls.Add(added);
        }

        private static string ModelName(Transform part)
        {
            Mesh? mesh = part.GetComponentsInChildren<MeshFilter>(true).Select(m => m.sharedMesh).FirstOrDefault(m => m != null);
            return (mesh != null ? mesh.name : part.name).Replace(" Instance", "");
        }

        /// <summary>The box of the model in its own space: its middle, and the end of its longest side farther from the pivot.</summary>
        private static void Shape(Control control)
        {
            Transform part = control.Part;
            Bounds? all = null;
            foreach (MeshFilter mesh in part.GetComponentsInChildren<MeshFilter>(true).Where(m => m.sharedMesh != null))
            {
                foreach (Vector3 corner in Corners(mesh.sharedMesh.bounds))
                {
                    Vector3 local = part.InverseTransformPoint(mesh.transform.TransformPoint(corner));
                    if (all is Bounds sofar)
                    {
                        sofar.Encapsulate(local);
                        all = sofar;
                    }
                    else
                        all = new Bounds(local, Vector3.zero);
                }
            }
            if (!(all is Bounds box))
                return;
            Vector3 size = box.size;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            Vector3 tip = box.center;
            tip[axis] = Mathf.Abs(box.max[axis]) >= Mathf.Abs(box.min[axis]) ? box.max[axis] : box.min[axis];
            control.Tip = tip;
            control.Middle = box.center;
        }

        private static IEnumerable<Vector3> Corners(Bounds b)
        {
            for (int i = 0; i < 8; i++)
                yield return new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
        }

        private static Arm? ArmOf(SkinnedMeshRenderer model, string side)
        {
            Transform? Bone(string name) => model.bones.FirstOrDefault(b => b != null && b.name.Equals($"{name}_{side}", StringComparison.OrdinalIgnoreCase));
            Transform? upper = Bone("upperarm"), fore = Bone("forearm"), hand = Bone("hand");
            return upper != null && fore != null && hand != null
                ? new Arm { Side = side, Upper = upper, Fore = fore, Hand = hand, End = hand.Cast<Transform>().FirstOrDefault() }
                : null;
        }

        /// <summary>What Cockpit.Update does in your own aircraft, from the controls the game sends, eased between them.</summary>
        private static void Move(Aircraft aircraft, Known info)
        {
            ControlInputs inputs = aircraft.GetInputs();
            if (inputs == null)
                return;
            if (inputs.pitch != info.ToPitch || inputs.roll != info.ToRoll || inputs.throttle != info.ToThrottle)
            {
                (info.FromPitch, info.FromRoll, info.FromThrottle) = (info.Pitch, info.Roll, info.Throttle);
                (info.ToPitch, info.ToRoll, info.ToThrottle) = (inputs.pitch, inputs.roll, inputs.throttle);
                info.Since = Time.time;
            }
            float t = info.Interval > 0f ? Mathf.Clamp01((Time.time - info.Since) / info.Interval) : 1f;
            info.Pitch = Mathf.Lerp(info.FromPitch, info.ToPitch, t);
            info.Roll = Mathf.Lerp(info.FromRoll, info.ToRoll, t);
            info.Throttle = Mathf.Lerp(info.FromThrottle, info.ToThrottle, t);
            foreach (Control control in info.Controls)
            {
                if (control.Stick)
                    control.Part.localEulerAngles = new Vector3(info.Pitch * control.Range, 0f, -info.Roll * control.Range);
                else
                {
                    if (control.Rotation)
                        control.Part.localEulerAngles = new Vector3(info.Throttle * control.Range, 0f, 0f);
                    if (control.Motion)
                        control.Part.localPosition = new Vector3(0f, 0f, info.Throttle * control.Range);
                }
            }
        }

        /// <summary>The seat whose player has the flight controls, else the pilot's.</summary>
        private static int FlyingSeat(Aircraft aircraft)
        {
            Crew? crew = CrewRules.CrewOf(aircraft);
            if (crew != null)
                for (int seat = Crew.PilotSeat + 1; seat < crew.Seats.Length; seat++)
                    if (crew.Seats[seat] != 0 && crew.Controls(crew.Seats[seat], CrewSystem.FlightControl))
                        return seat;
            return Crew.PilotSeat;
        }

        private static bool Usable(Seat seat) =>
            seat.Body != null && seat.Model != null && seat.Model.isVisible && !seat.Body.dead && !seat.Body.ejected
            && seat.Left != null && seat.Right != null;

        private static bool Shown(Control control) =>
            control.Part != null && control.Part.gameObject.activeInHierarchy
            // WT Mouse Aim's hidden stick (OtherMods) has its renderers off.
            && control.Looks.Any(r => r != null && r.enabled);

        private static void Hold(Aircraft aircraft, Known info)
        {
            int flying = FlyingSeat(aircraft);
            // After a takeover the first two bodies have changed places in the aircraft's list, and a seat is its place
            // there.
            foreach (Seat seat in info.Seats)
                seat.Index = Array.IndexOf(aircraft.pilots, seat.Body);
            // Who would take what: the throttle to the hand on its side, the stick to the other one.
            var wants = new List<(Seat Seat, Arm Arm, Control Control)>();
            foreach (Seat seat in info.Seats)
            {
                if (!Usable(seat))
                {
                    if (seat.Left != null)
                        seat.Left.Holding = null;
                    if (seat.Right != null)
                        seat.Right.Holding = null;
                    continue;
                }
                Arm left = seat.Left!, right = seat.Right!;
                foreach (Arm arm in new[] { left, right })
                    if (arm.Holding != null && !Shown(arm.Holding))
                        arm.Holding = null;
                Arm? leverHand = left.Holding is Control l && !l.Stick ? left : right.Holding is Control r && !r.Stick ? right : null;
                bool flies = seat.Index == flying;
                Control? lever = leverHand?.Holding ?? Nearest(info, seat, false, flies);
                if (lever != null && leverHand == null)
                {
                    leverHand = SideOf(lever, left, right);
                    // A hand on the stick keeps it.
                    if (leverHand.Holding is Control onStick && onStick.Stick)
                        leverHand = leverHand == left ? right : left;
                }
                if (lever != null)
                    wants.Add((seat, leverHand!, lever));
                // A stick already held stays with that hand, even with no throttle in reach.
                Arm? stickHolder = new[] { left, right }.FirstOrDefault(a => a != leverHand && a.Holding is Control c && c.Stick);
                // With no throttle to hold, the stick still goes to the hand away from the nearest throttle, so a hand doesn't
                // swap when a shared lever goes to the other seat.
                Arm? sideHand = leverHand ?? (Nearest(info, seat, false, flies, float.MaxValue) is Control far ? SideOf(far, left, right) : null);
                Arm? stickHand = stickHolder ?? (sideHand == left ? right : sideHand == right ? left : null);
                Control? stick = stickHolder?.Holding ?? Nearest(info, seat, true, flies);
                if (stick != null)
                {
                    Vector3 grip = stick.Part.TransformPoint(stick.Tip);
                    stickHand ??= (grip - right.Upper.position).sqrMagnitude <= (grip - left.Upper.position).sqrMagnitude ? right : left;
                    // As far as Nearest found it: the shoulder comes forward the rest (UH-90, Alkyon, Mercator sticks).
                    if (stickHand.Holding == stick || (grip - stickHand.Upper.position).magnitude <= Length(stickHand) * FirstGrab)
                        wants.Add((seat, stickHand, stick));
                }
            }
            // A control two seats want: whoever flies keeps it, else the lowest seat.
            var holds = new List<(Seat Seat, Arm Arm, Control Control)>();
            foreach (var group in wants.GroupBy(w => w.Control))
                holds.Add(group.Count() == 1 ? group.First()
                    : group.Any(w => w.Seat.Index == flying) ? group.First(w => w.Seat.Index == flying)
                    : group.OrderBy(w => w.Seat.Index).First());
            foreach (Seat seat in info.Seats.Where(s => s.Left != null && s.Right != null))
                foreach (Arm arm in new[] { seat.Left!, seat.Right! })
                    arm.Holding = holds.FirstOrDefault(h => h.Arm == arm).Control;
            foreach (var hold in holds)
                Reach(hold.Seat, hold.Arm, hold.Control, info.Cockpit.enabled ? (float?)null : info.Throttle);
        }

        /// <summary>The nearest one that's shown and that either hand can reach.</summary>
        /// <summary>
        /// How far a hand reaches for a control it isn't holding yet, in arm lengths. The shoulder comes forward for the rest,
        /// as it does for a control already held. The farthest throttles a seat has are the Ibis collective and the
        /// Darkreach's, 0.85 to 0.87 m from the shoulder by the game files against an arm of 0.62 m, so 1.4 arms; 1.5 takes
        /// them in with a little over.
        /// </summary>
        private const float FirstGrab = 1.5f;

        private static Arm SideOf(Control lever, Arm left, Arm right)
        {
            Vector3 grip = lever.Part.TransformPoint(lever.Middle);
            return (grip - left.Upper.position).sqrMagnitude <= (grip - right.Upper.position).sqrMagnitude ? left : right;
        }

        private static Control? Nearest(Known info, Seat seat, bool stick, bool flies, float reach = FirstGrab)
        {
            Control? best = null;
            float bestDistance = float.MaxValue;
            foreach (Control control in info.Controls)
            {
                if (control.Stick != stick || !Shown(control))
                    continue;
                Vector3 grip = control.Part.TransformPoint(stick ? control.Tip : control.Middle);
                // The longer reach is for whoever flies, and for a control nearer this seat than any other taken seat, so a
                // seat doesn't stretch across for the next one's, and one with no controls of its own takes none.
                // An empty seat blocks nobody. Finding the throttle's side reaches any distance.
                float mine = Math.Min((grip - seat.Left!.Upper.position).magnitude, (grip - seat.Right!.Upper.position).magnitude);
                bool nearest = info.Seats.All(other => other == seat || !Usable(other)
                    || Math.Min((grip - other.Left!.Upper.position).magnitude, (grip - other.Right!.Upper.position).magnitude) >= mine);
                float stretch = flies || nearest || reach == float.MaxValue ? reach : Math.Min(reach, 1f);
                foreach (Arm arm in new[] { seat.Left!, seat.Right! })
                {
                    float distance = (grip - arm.Upper.position).magnitude;
                    if (distance <= Length(arm) * stretch && distance < bestDistance)
                    {
                        best = control;
                        bestDistance = distance;
                    }
                }
            }
            return best;
        }

        internal static float HandLength(Arm arm) => arm.End != null ? (arm.End.position - arm.Hand.position).magnitude : 0f;

        private static float Length(Arm arm) =>
            (arm.Fore.position - arm.Upper.position).magnitude + (arm.Hand.position - arm.Fore.position).magnitude + HandLength(arm);

        /// <summary>The table's value for this control and hand, the other hand's mirrored, or the guess.</summary>
        internal static GripSetting SettingFor(Control control, Arm arm)
        {
            if (Lookup(control, arm) is GripSetting found)
                return found;
            return new GripSetting { Grip = Guess(control, arm) };
        }

        private static Vector3 Mirror(Vector3 wrist) => new Vector3(wrist.x, -wrist.y, -wrist.z);

        /// <summary>A stick: a hand's length down from its top, toward its middle. A throttle: the middle of it.</summary>
        internal static Vector3 Guess(Control control, Arm arm)
        {
            if (!control.Stick)
                return control.Middle;
            Vector3 down = control.Middle - control.Tip;
            float hand = control.Part.InverseTransformVector(Vector3.up * HandLength(arm)).magnitude;
            return down.magnitude <= hand ? control.Middle : control.Tip + down.normalized * hand;
        }

        /// <summary>Where the throttle is, 0 to 1, as the game moves the levers from.</summary>
        internal static float ThrottleOf(Seat seat) =>
            seat.Body != null && seat.Body.aircraft != null && seat.Body.aircraft.GetInputs() is ControlInputs inputs ? Mathf.Clamp01(inputs.throttle) : 0f;

        /// <summary>Of the wrist's twist, how much the forearm turns too. The skeleton has one forearm bone, so it's shared.</summary>
        private const float ForearmShare = 0.5f;

        /// <summary>
        /// Two-bone IK: the palm (halfway along the hand) on the grip. The elbow bends down and out from the body. Past arm's
        /// length the shoulder comes forward the rest of the way. The hand is set as it would be with the control at rest,
        /// then turns with the control, so it stays on the stick's face as the stick tilts. The forearm takes half the
        /// wrist's twist; the hand ends where the setting puts it either way.
        /// </summary>
        /// <param name="eased">Where Move put the levers, for an aircraft whose cockpit the game doesn't run here.</param>
        private static void Reach(Seat seat, Arm arm, Control control, float? eased)
        {
            GripSetting setting = SettingFor(control, arm);
            Vector3 grip = control.Part.TransformPoint(setting.Grip);
            float upper = (arm.Fore.position - arm.Upper.position).magnitude;
            float fore = (arm.Hand.position - arm.Fore.position).magnitude;
            float palm = HandLength(arm) * 0.5f;
            if (upper <= 0f || fore <= 0f)
                return;

            // Only a stick turns the hand with it. A throttle lever swings up to 54
            // degrees (Medusa), and a hand turned that far comes off the arm, so on a throttle it points along the arm.
            Transform? holder = control.Stick ? control.Part.parent : null;
            Quaternion turned = holder != null ? control.Part.rotation * Quaternion.Inverse(holder.rotation * control.RestRotation) : Quaternion.identity;
            Vector3 gripAtRest = holder != null
                ? holder.TransformPoint(control.RestPosition + control.RestRotation * Vector3.Scale(control.Part.localScale, setting.Grip))
                : grip;
            Vector3 atRest = gripAtRest - arm.Upper.position;
            if (atRest.sqrMagnitude <= 0f)
                return;
            Vector3 handWay = turned * atRest.normalized;
            Keep(arm.Upper);
            Keep(arm.Fore);
            Keep(arm.Hand);
            Vector3 wrist = grip - handWay * palm;
            float missing = (wrist - arm.Upper.position).magnitude - (upper + fore);
            if (missing > 0f)
                arm.Upper.position += (wrist - arm.Upper.position).normalized * missing;
            Vector3 shoulder = arm.Upper.position;
            Vector3 toWrist = wrist - shoulder;
            float reach = Mathf.Clamp(toWrist.magnitude, Mathf.Abs(upper - fore) + 0.001f, upper + fore - 0.001f);
            Vector3 along = toWrist.normalized;
            wrist = shoulder + along * reach;

            Transform body = seat.Body.transform;
            Vector3 outward = arm.Side == "L" ? -body.right : body.right;
            Vector3 bend = Vector3.ProjectOnPlane(-body.up + outward, along);
            if (bend.sqrMagnitude < 1e-6f)
                bend = Vector3.ProjectOnPlane(-body.up, along);
            bend.Normalize();
            float cos = Mathf.Clamp((upper * upper + reach * reach - fore * fore) / (2f * upper * reach), -1f, 1f);
            Vector3 elbow = shoulder + along * (upper * cos) + bend * (upper * Mathf.Sqrt(1f - cos * cos));

            arm.Upper.rotation = Quaternion.FromToRotation(arm.Fore.position - shoulder, elbow - shoulder) * arm.Upper.rotation;
            arm.Fore.rotation = Quaternion.FromToRotation(arm.Hand.position - arm.Fore.position, wrist - arm.Fore.position) * arm.Fore.rotation;
            if (arm.End != null)
                arm.Hand.rotation = turned * Quaternion.FromToRotation(arm.End.position - arm.Hand.position, atRest) * arm.Hand.rotation;
            Vector3 twistAxis = arm.Hand.TransformDirection(Vector3.up);
            Vector3 turn = control.Stick ? setting.Wrist : setting.WristAt(eased is float moved ? Mathf.Clamp01(moved) : ThrottleOf(seat));
            arm.Hand.localRotation *= Quaternion.Euler(turn);
            // The forearm turns part of the twist about its own length, so the wrist stays put, and the hand is turned back by as
            // much, so it stays as set. The same way round as the hand's twist.
            Vector3 forearm = (arm.Hand.position - arm.Fore.position).normalized;
            float way = Vector3.Dot(twistAxis, forearm) < 0f ? -1f : 1f;
            Quaternion share = Quaternion.AngleAxis(turn.y * ForearmShare * way, forearm);
            Quaternion hand = arm.Hand.rotation;
            arm.Fore.rotation = share * arm.Fore.rotation;
            arm.Hand.rotation = hand;
        }
    }
}
