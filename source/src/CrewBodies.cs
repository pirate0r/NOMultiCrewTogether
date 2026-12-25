using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Jobs;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Runs on every PC. Who is in which of an aircraft's bodies, by the place the body had when the aircraft spawned, and
    /// what that looks like: empty seats stay empty unless this player's options fill them with the game's own crew, and so
    /// does that of a gunner at a door gun, because the game's model of the gun has a gunner in it. Only for aircraft a
    /// player flies, the AI keeps its crew.
    /// </summary>
    internal static class CrewBodies
    {
        private static readonly Dictionary<uint, CrewSeating> Seated = new Dictionary<uint, CrewSeating>();

        /// <summary>An aircraft as it was before any body or view in it was moved.</summary>
        private sealed class Original
        {
            /// <summary>The pilot's view, as seen from the front body.</summary>
            public Vector3 Eye;
            /// <summary>The same from the head bone, which differs per aircraft.</summary>
            public Vector3 EyeFromHead;
            public (Vector3 Position, Quaternion Rotation)[] Places = Array.Empty<(Vector3, Quaternion)>();
            /// <summary>The gun each body is at now, counted from 1, or 0 in its seat.</summary>
            public uint[] Guns = Array.Empty<uint>();
            /// <summary>The chair under each body. The game has it move along with the body.</summary>
            public (Transform Chair, Vector3 Position, Quaternion Rotation)[][] Chairs = Array.Empty<(Transform, Vector3, Quaternion)[]>();
        }

        private static readonly Dictionary<Aircraft, Original> Originals = new Dictionary<Aircraft, Original>();

        /// <summary>The head of the body this player looks out of, and the size it had.</summary>
        private static (Transform? Bone, Vector3 Size) ownHead;

        /// <summary>The pilot's view while it's off the head. The game hangs it on there, so it would shrink into the neck along with it.</summary>
        private static Transform? viewOffHead;

        /// <summary>Not 0, which leaves the neck without a direction to face.</summary>
        public static readonly Vector3 Tiny = Vector3.one * 0.001f;

        /// <summary>The own body's model while it's out of the view's way, and where it was.</summary>
        private static (Transform? Model, Vector3 Place) ownModel;

        private static bool noHeadLogged;

        public static void Clear()
        {
            GiveHeadBack();
            Seated.Clear();
            Originals.Clear();
        }

        public static IEnumerable<CrewSeating> All => Seated.Values;

        private static readonly AccessTools.FieldRef<Pilot, SkinnedMeshRenderer> ModelOf = GameMembers.PilotModel();

        public static bool Knows(uint aircraftId) => Seated.ContainsKey(aircraftId);

        /// <summary>Who was in each body last, or null.</summary>
        public static uint[]? Players(uint aircraftId) => Seated.TryGetValue(aircraftId, out CrewSeating seating) ? seating.Players : null;

        /// <summary>The body a player is in, or null.</summary>
        public static Pilot? BodyOf(Aircraft aircraft, uint player)
        {
            int place = player == 0 || !(Players(aircraft.persistentID.Id) is uint[] players) ? -1 : Array.IndexOf(players, player);
            return place >= 0 && place < aircraft.pilots.Length ? CrewTakeover.OriginalBody(aircraft, place) : null;
        }

        /// <summary>The player in a body, or 0.</summary>
        public static uint PlayerIn(Aircraft aircraft, Pilot body)
        {
            uint[]? players = Players(aircraft.persistentID.Id);
            for (int place = 0; players != null && place < players.Length && place < aircraft.pilots.Length; place++)
            {
                if (ReferenceEquals(CrewTakeover.OriginalBody(aircraft, place), body))
                    return players[place];
            }
            return 0;
        }

        /// <returns>Whether that changed anything.</returns>
        public static bool Set(CrewSeating seating)
        {
            if (Seated.TryGetValue(seating.AircraftId, out CrewSeating before)
                && before.Players.SequenceEqual(seating.Players) && before.Guns.SequenceEqual(seating.Guns))
                return false;
            Seated[seating.AircraftId] = seating;
            if (CrewRules.TryGetAircraft(seating.AircraftId, out Aircraft aircraft))
            {
                for (int place = 0; place < seating.Players.Length && place < aircraft.pilots.Length; place++)
                {
                    // Nobody moves into a dead body but someone who has just joined.
                    if (seating.Players[place] != 0 && seating.Players[place] != (before.Players?.ElementAtOrDefault(place) ?? 0)
                        && CrewTakeover.OriginalBody(aircraft, place) is Pilot body && body != null && body.dead && !body.ejected)
                        CrewScreens.Try("fresh body", () => Freshen(aircraft, body));
                }
                CrewScreens.Try("bodies", () => Show(aircraft, IsInside(aircraft)));
            }
            return true;
        }

        private static readonly AccessTools.FieldRef<Pilot, float> HitPointsOf = GameMembers.PilotHitPoints();
        private static readonly AccessTools.FieldRef<Pilot, Animator> AnimatorOf = AccessTools.FieldRefAccess<Pilot, Animator>("animator");

        /// <summary>As it was when the aircraft spawned. The game itself never brings one back.</summary>
        private static void Freshen(Aircraft aircraft, Pilot body)
        {
            body.dead = false;
            HitPointsOf(body) = 100f;
            // Or the first step would count everything since the death as one jolt.
            body.velocityPrev = Vector3.zero;
            body.accel = Vector3.zero;
            // The PC that moves the aircraft stopped checking this one for g and water.
            JobManager.Remove(body);
            JobManager.Add(body);
            Animator animator = AnimatorOf(body);
            if (animator != null)
            {
                animator.Rebind();
                // The game takes this from 1 to 0 on a death. The pilot is alive, so theirs is as it should be.
                Animator alive = AnimatorOf(aircraft.pilots[Crew.PilotSeat]);
                if (alive != null && alive.layerCount > 1 && animator.layerCount > 1)
                    animator.SetLayerWeight(1, alive.GetLayerWeight(1));
            }
            Plugin.Log.LogInfo($"{aircraft.unitName}: a dead crew member's seat has someone new in it.");
        }

        private static int? bodyLayer;
        private static readonly Dictionary<SkinnedMeshRenderer, int> relayered = new Dictionary<SkinnedMeshRenderer, int>();

        /// <summary>The layer the game puts its pilot bodies on: the one most of its aircraft use.</summary>
        private static int BodyLayer() => bodyLayer ??= Encyclopedia.i == null ? -1 : Encyclopedia.i.aircraft
            .Select(d => d?.unitPrefab == null ? null : d.unitPrefab.GetComponent<Aircraft>())
            .Where(a => a != null && a.pilots != null).SelectMany(a => a!.pilots)
            .Where(p => p != null && ModelOf(p) != null).GroupBy(p => ModelOf(p).gameObject.layer)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).DefaultIfEmpty(-1).First();

        /// <summary>
        /// The A-19 Brawler's body is on another layer than every other aircraft's, which the cockpit view doesn't draw, so
        /// the body the mod shows wasn't there from inside. While
        /// looked at from inside it goes on the others' layer, and back after.
        /// </summary>
        private static void SeenFromInside(SkinnedMeshRenderer model, bool inside)
        {
            GameObject part = model.gameObject;
            if (inside && model.enabled)
            {
                int layer = BodyLayer();
                if (layer >= 0 && part.layer != layer && !relayered.ContainsKey(model))
                {
                    relayered[model] = part.layer;
                    part.layer = layer;
                }
            }
            else if (relayered.TryGetValue(model, out int was))
            {
                part.layer = was;
                relayered.Remove(model);
            }
        }

        private static bool HasBodies(Aircraft aircraft) =>
            aircraft.pilots != null && aircraft.pilots.Length > 0 && aircraft.cockpitViewPoint != null
            && (aircraft.Player != null || Knows(aircraft.persistentID.Id));

        /// <summary>Now and then, for aircraft that appeared or got a pilot since.</summary>
        public static void Refresh()
        {
            foreach (Aircraft gone in Originals.Keys.Where(a => a == null).ToArray())
                Originals.Remove(gone);
            foreach (Aircraft aircraft in UnitRegistry.allAircraft)
            {
                if (aircraft != null && HasBodies(aircraft))
                    CrewScreens.Try("bodies", () => Show(aircraft, IsInside(aircraft)));
            }
        }

        /// <summary>Right away, after something other than the crew list changed who is shown.</summary>
        public static void ShowAgain(Aircraft aircraft)
        {
            if (aircraft != null && HasBodies(aircraft))
                CrewScreens.Try("bodies", () => Show(aircraft, IsInside(aircraft)));
        }

        private static bool IsInside(Aircraft aircraft)
        {
            CameraStateManager camera = SceneSingleton<CameraStateManager>.i;
            return camera != null && camera.followingUnit == aircraft && camera.currentState == camera.cockpitState;
        }

        private static Original OriginalOf(Aircraft aircraft)
        {
            if (Originals.TryGetValue(aircraft, out Original original))
                return original;
            Pilot pilot = CrewTakeover.OriginalBody(aircraft, Crew.PilotSeat);
            Transform front = pilot.transform;
            Vector3 eye = front.InverseTransformPoint(aircraft.cockpitViewPoint.position);
            Transform? head = ModelOf(pilot) == null ? null : HeadOf(ModelOf(pilot));
            return Originals[aircraft] = new Original
            {
                Eye = eye,
                EyeFromHead = head == null ? UsualEye : eye - front.InverseTransformPoint(head.position),
                Places = Enumerable.Range(0, aircraft.pilots.Length).Select(place => CrewTakeover.OriginalBody(aircraft, place).transform)
                    .Select(body => (body.localPosition, body.localRotation)).ToArray(),
                Guns = new uint[aircraft.pilots.Length],
                Chairs = Enumerable.Range(0, aircraft.pilots.Length).Select(place => CrewTakeover.OriginalBody(aircraft, place).transform.Cast<Transform>()
                    .Where(part => part.GetComponent<MeshFilter>() != null).Select(part => (part, part.localPosition, part.localRotation)).ToArray()).ToArray(),
            };
        }

        /// <summary>What it is in most of the game's aircraft, in metres.</summary>
        private static readonly Vector3 UsualEye = new Vector3(0f, 0.1f, 0.07f);

        /// <summary>Where the view from the seats is, from the body in one.</summary>
        public static Vector3 Eye(Aircraft aircraft) => OriginalOf(aircraft).Eye;

        /// <summary>
        /// How far your own body goes down and back. In some aircraft the game has the view right in the neck or behind it,
        /// and the camera then cuts through the chest. This puts the body where it is from the view in the others.
        /// </summary>
        public static Vector3 OutOfView(Aircraft aircraft)
        {
            Vector3 eye = OriginalOf(aircraft).EyeFromHead;
            return new Vector3(0f, Mathf.Max(0f, UsualEye.y - eye.y), Mathf.Max(0f, UsualEye.z - eye.z));
        }

        /// <summary>The part of a body that has the model and its bones in it, without the chair.</summary>
        public static Transform? ModelRoot(Transform body, Transform head)
        {
            Transform? part = head;
            while (part != null && part.parent != body)
                part = part.parent;
            return part;
        }

        /// <summary>The view is moved off the body for good, so it doesn't go back on the head.</summary>
        public static void LetGoOf(Transform view)
        {
            if (viewOffHead == view)
                viewOffHead = null;
        }

        /// <summary>Where the view from the seats is, from the head bone.</summary>
        public static Vector3 EyeFromHead(Aircraft aircraft) => OriginalOf(aircraft).EyeFromHead;

        /// <summary>Before a view is moved, so the aircraft is remembered the way it was.</summary>
        public static void Remember(Aircraft aircraft) => OriginalOf(aircraft);

        private static void Show(Aircraft aircraft, bool inside)
        {
            Original original = OriginalOf(aircraft);
            bool known = Seated.TryGetValue(aircraft.persistentID.Id, out CrewSeating seating);
            // Whoever looks from inside is in the head of the body they look out of, so they see that one without it.
            // Spectators look out of the pilot's.
            // Through a turret's camera they see themselves from outside, like everyone else.
            Pilot? mine = !inside ? null
                : CrewView.IsCrewView(SceneSingleton<CameraStateManager>.i) && GameManager.GetLocalPlayer(out Player me)
                    // The host's word about who sits where may not be in yet.
                    ? BodyOf(aircraft, me.NetId) ?? aircraft.pilots[CrewView.Seat]
                    : aircraft.pilots[Crew.PilotSeat];
            Pilot? own = CrewView.ThroughCamera(aircraft) ? null : mine;
            for (int place = 0; place < original.Places.Length; place++)
            {
                Pilot body = CrewTakeover.OriginalBody(aircraft, place);
                if (body == null || body.ejected)
                    continue;
                bool taken = OptionsPage.FillSeats.Value || body.dead || (known && place < seating.Players.Length
                    ? seating.Players[place] != 0
                    : ReferenceEquals(body, aircraft.pilots[Crew.PilotSeat])) || IsAi(aircraft, body);
                uint gun = known && place < seating.Guns.Length ? seating.Guns[place] : 0;
                if (gun != original.Guns[place])
                {
                    original.Guns[place] = gun;
                    Place(aircraft, body.transform, original, place, gun);
                }
                // Not through the game's method: the mod "visible_copilots" changes that to show every body.
                SkinnedMeshRenderer model = ModelOf(body);
                if (model == null)
                    continue;
                bool isOwn = ReferenceEquals(body, own);
                Transform? head = HeadOf(model);
                if (isOwn && head != null)
                    TakeHeadOff(head, aircraft.cockpitViewPoint, ModelRoot(body.transform, head), OutOfView(aircraft));
                else if (head != null && head == ownHead.Bone)
                    GiveHeadBack();
                model.enabled = gun == 0 && ViewRules.ShowBody(taken, inside, ReferenceEquals(body, mine), CrewView.ThroughCamera(aircraft), head != null,
                    OptionsPage.OwnBody.Value, OptionsPage.CrewBody.Value);
                SeenFromInside(model, inside);
            }
        }

        /// <summary>
        /// With AI crew on: the AI in the pilot seat while it flies, and an AI in the copilot seat while a
        /// player flies without a copilot, who takes over when they press "AI pilot".
        /// </summary>
        private static bool IsAi(Aircraft aircraft, Pilot body) =>
            AiCrew.On && aircraft.pilots.Length > Crew.CopilotSeat
            && (aircraft.Player == null
                ? ReferenceEquals(body, aircraft.pilots[Crew.PilotSeat]) && AiCrew.IsAiFlown(aircraft)
                : ReferenceEquals(body, aircraft.pilots[Crew.CopilotSeat]));

        private static Transform? HeadOf(SkinnedMeshRenderer model)
        {
            Transform? head = model.bones.FirstOrDefault(b => b != null && b.name.EndsWith("head", StringComparison.OrdinalIgnoreCase));
            if (head == null && !noHeadLogged)
            {
                noHeadLogged = true;
                Plugin.Log.LogInfo("This body has no head bone, so your own stays hidden. Bones: "
                    + string.Join(", ", model.bones.Where(b => b != null).Select(b => b.name)));
            }
            return head;
        }

        private static void TakeHeadOff(Transform head, Transform view, Transform? model, Vector3 outOfView)
        {
            if (ownHead.Bone == head)
                return;
            GiveHeadBack();
            ownHead = (head, head.localScale);
            if (view.IsChildOf(head))
            {
                viewOffHead = view;
                view.SetParent(head.parent, true);
            }
            if (model != null)
            {
                // The view may hang on the body, and it stays where the game has it.
                (Vector3 position, Quaternion rotation) = (view.position, view.rotation);
                ownModel = (model, model.localPosition);
                model.localPosition -= outOfView;
                view.SetPositionAndRotation(position, rotation);
            }
            KeepHeadOff();
        }

        /// <summary>Also before the pilot's view is remembered or moved, so it's always from the head.</summary>
        public static void GiveHeadBack()
        {
            if (ownHead.Bone != null)
            {
                ownHead.Bone.localScale = ownHead.Size;
                (Vector3 position, Quaternion rotation) = viewOffHead != null ? (viewOffHead.position, viewOffHead.rotation) : default;
                if (ownModel.Model != null)
                    ownModel.Model.localPosition = ownModel.Place;
                if (viewOffHead != null)
                {
                    viewOffHead.SetParent(ownHead.Bone, true);
                    viewOffHead.SetPositionAndRotation(position, rotation);
                }
            }
            viewOffHead = null;
            ownModel = default;
            ownHead = default;
        }

        /// <summary>After the body's animation, which may set it again every frame.</summary>
        public static void KeepHeadOff()
        {
            if (ownHead.Bone != null)
                ownHead.Bone.localScale = Tiny;
        }

        /// <summary>A gunner who becomes the pilot, before the host's word about who sits where is in.</summary>
        public static void BackInSeat(Aircraft aircraft, Pilot body)
        {
            Original original = OriginalOf(aircraft);
            int place = CrewTakeover.OriginalPlace(aircraft, Array.IndexOf(aircraft.pilots, body));
            original.Guns[place] = 0;
            Place(aircraft, body.transform, original, place, 0);
        }

        private static void Place(Aircraft aircraft, Transform body, Original original, int place, uint gun)
        {
            (body.localPosition, body.localRotation) = original.Places[place];
            foreach ((Transform chair, Vector3 position, Quaternion rotation) in original.Chairs[place].Where(c => c.Chair != null))
                chair.SetLocalPositionAndRotation(position, rotation);
            // Where the gunner's own view is, so that's where they bail out from. Their chair stays where it's bolted down.
            if (gun > 0 && CrewView.AtGun(aircraft, (int)gun - 1, out Vector3 eye, out Quaternion facing))
            {
                (Transform Chair, Vector3 Position, Quaternion Rotation)[] chairs = original.Chairs[place].Where(c => c.Chair != null)
                    .Select(c => (c.Chair, c.Chair.position, c.Chair.rotation)).ToArray();
                body.rotation = facing;
                body.position += eye - body.TransformPoint(original.Eye);
                foreach ((Transform chair, Vector3 position, Quaternion rotation) in chairs)
                    chair.SetPositionAndRotation(position, rotation);
            }
        }

        /// <summary>The game hides every body when the view goes inside, and shows every one when it leaves.</summary>
        [HarmonyPatch(typeof(CameraCockpitState))]
        private static class InAndOut
        {
            /// <summary>Last, because a crew member's view is moved to their seat before their head comes off.</summary>
            [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyPatch(nameof(CameraCockpitState.EnterState))]
            private static void Enter(Aircraft ___aircraft) => Again(___aircraft, true);

            [HarmonyPostfix, HarmonyPatch(nameof(CameraCockpitState.LeaveState))]
            private static void Leave(Aircraft ___aircraft) => Again(___aircraft, false);

            private static void Again(Aircraft aircraft, bool inside)
            {
                if (aircraft != null && HasBodies(aircraft))
                    CrewScreens.Try("bodies", () => Show(aircraft, inside));
            }
        }
    }
}
