using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>How people get out of an aircraft in flight.</summary>
    internal enum Exit
    {
        /// <summary>A capsule, or ejection seats under a rotor: everyone goes at once, and anyone can start it.</summary>
        Together,
        /// <summary>Ejection seats: each for themselves.</summary>
        Seat,
        /// <summary>No ejection seats: each for themselves, out of the door with a parachute.</summary>
        Door,
    }

    /// <summary>Runs on the host. Gets crew out of the aircraft: on their own, with everyone, or because the pilot wants it.</summary>
    internal static class CrewExit
    {
        /// <summary>How long someone lasts after the pilot cut off their air, in seconds.</summary>
        public const float AirTime = 8f;

        /// <summary>From leaving the seat to the rotor, in seconds.</summary>
        private const float TimeToRotor = 0.3f;

        /// <summary>For their PC to let go of a dropped aircraft and show the seat, in seconds.</summary>
        private const float TimeBack = 0.5f;

        /// <summary>Players on their way out, so nothing starts twice.</summary>
        private static readonly HashSet<uint> Going = new HashSet<uint>();

        /// <summary>Bodies without a player on their way out, so nothing starts twice.</summary>
        private static readonly HashSet<Pilot> StandInsGoing = new HashSet<Pilot>();

        /// <summary>Aircraft whose capsule was launched. It outlasts the aircraft, with everyone in it.</summary>
        private static readonly HashSet<uint> Capsules = new HashSet<uint>();

        /// <summary>The body being shot out right now, when its seat has to fire whatever the speed.</summary>
        private static readonly Mark<PilotDismounted?> intoRotor = new Mark<PilotDismounted?>();

        private static readonly MethodInfo Kill = AccessTools.Method(typeof(PilotDismounted), "KillPilot");
        private static readonly AccessTools.FieldRef<Pilot, DamageableIndex> IndexOf = AccessTools.FieldRefAccess<Pilot, DamageableIndex>("index");
        private static readonly AccessTools.FieldRef<EscapeCapsule, Pilot[]> CapsulePilots = AccessTools.FieldRefAccess<EscapeCapsule, Pilot[]>("pilots");
        private static readonly AccessTools.FieldRef<EscapeCapsule, Aircraft> CapsuleAircraft = AccessTools.FieldRefAccess<EscapeCapsule, Aircraft>("aircraft");
        private static readonly AccessTools.FieldRef<EscapeCapsule, Player> CapsulePlayer = AccessTools.FieldRefAccess<EscapeCapsule, Player>("player");

        public static void Clear()
        {
            Going.Clear();
            StandInsGoing.Clear();
            Capsules.Clear();
        }

        public static bool IsGoing(uint player) => Going.Contains(player);

        public static bool IsInCapsule(uint aircraftId) => Capsules.Contains(aircraftId);

        public static bool HasCapsule(Aircraft aircraft) => aircraft.cockpit != null && aircraft.cockpit.GetComponent<EscapeCapsule>() != null;

        public static Exit How(Aircraft aircraft)
        {
            if (HasCapsule(aircraft))
                return Exit.Together;
            // The front body, whoever is the pilot by now: the game may only fill in the type there.
            Pilot front = CrewTakeover.OriginalBody(aircraft, Crew.PilotSeat);
            if (!front.HasEjectionSeat())
                return Exit.Door;
            return front.pilotType == Pilot.PilotType.Helo || front.pilotType == Pilot.PilotType.Tiltwing ? Exit.Together : Exit.Seat;
        }

        /// <summary>A crew member wants out. Once everyone is on the way out, they can still stop watching from their seat.</summary>
        public static void Leave(Crew crew, Aircraft aircraft, uint id, bool onlyWithoutEjecting)
        {
            if (CrewRules.OnGround(aircraft))
                CrewHost.GetOut(crew, id);
            else if (onlyWithoutEjecting)
            {
                if (CanLeave(crew, aircraft))
                    CrewHost.GetOut(crew, id);
            }
            else if (How(aircraft) != Exit.Together)
                Start(crew, id, GoAlone(crew, aircraft, id));
            else if (!crew.EveryoneOut)
                aircraft.StartEjectionSequence();
        }

        /// <summary>
        /// Whether the leave key does anything: on the ground, and when the game has already sent everyone out and they
        /// only still watch. Anywhere else the game's eject key is the way out.
        /// </summary>
        public static bool CanLeave(Crew crew, Aircraft aircraft) =>
            CrewRules.OnGround(aircraft) || crew.EveryoneOut;

        /// <summary>The pilot wants them out.</summary>
        public static void Kick(Crew crew, Aircraft aircraft, uint id)
        {
            if (CrewRules.OnGround(aircraft))
                CrewHost.GetOut(crew, id, CrewNotice.Removed);
            else if (HasCapsule(aircraft))
                Start(crew, id, CutAir(crew, aircraft, id));
            else if (How(aircraft) == Exit.Together)
                Start(crew, id, IntoRotor(crew, aircraft, id));
            else
            {
                CrewHost.Tell(id, CrewNotice.Removed);
                Start(crew, id, GoAlone(crew, aircraft, id));
            }
        }

        /// <summary>
        /// Whether the body in a seat without a player can be sent out on its own: in the air, and where people leave one
        /// at a time.
        /// </summary>
        public static bool CanEjectStandIn(Crew crew, Aircraft aircraft, int seat) =>
            seat > Crew.PilotSeat && seat < crew.Seats.Length && crew.Seats[seat] == 0 && !crew.EveryoneOut
            && CrewRules.SeatOffered(aircraft, seat) && CrewBodies.PlayerIn(aircraft, aircraft.pilots[seat]) == 0
            && How(aircraft) != Exit.Together && !CrewRules.OnGround(aircraft);

        /// <summary>The pilot wants the body in a seat without a player out. The game's own ejection, after the canopy or door.</summary>
        public static void EjectStandIn(Crew crew, Aircraft aircraft, int seat)
        {
            if (StandInsGoing.Add(aircraft.pilots[seat]))
                Plugin.Instance.StartCoroutine(StandInGoes(crew, aircraft, seat, aircraft.pilots[seat]));
        }

        private static IEnumerator StandInGoes(Crew crew, Aircraft aircraft, int seat, Pilot body)
        {
            if (How(aircraft) == Exit.Seat)
            {
                CrewTakeover.LoseCanopy(aircraft);
                yield return new WaitForSeconds(CrewTakeover.CanopyTime);
            }
            StandInsGoing.Remove(body);
            // Someone may have moved into the seat meanwhile, or taken the pilot's.
            if (aircraft == null || aircraft.disabled || !ReferenceEquals(aircraft.pilots[seat], body) || !CanEjectStandIn(crew, aircraft, seat))
                yield break;
            CrewScreens.Try("door", () => CrewDoors.Open(aircraft, seat));
            CrewScreens.Try("ejection", () => aircraft.SpawnEjectingPilot(new PilotIndex(seat)));
        }

        private static void Start(Crew crew, uint id, IEnumerator way)
        {
            if (Going.Add(id))
                Plugin.Instance.StartCoroutine(crew.IsAway(id) ? BackFirst(crew, id, way) : way);
        }

        /// <summary>Someone flying a dropped aircraft has to be back in their seat before they can leave it.</summary>
        private static IEnumerator BackFirst(Crew crew, uint id, IEnumerator way)
        {
            CrewHost.ReturnFromDrone(crew, id);
            yield return new WaitForSeconds(TimeBack);
            yield return way;
        }

        private static IEnumerator GoAlone(Crew crew, Aircraft aircraft, uint id)
        {
            if (How(aircraft) == Exit.Seat)
            {
                CrewTakeover.LoseCanopy(aircraft);
                yield return new WaitForSeconds(CrewTakeover.CanopyTime);
            }
            if (aircraft != null)
            {
                CrewScreens.Try("door", () => CrewDoors.Open(aircraft, crew.SeatOf(id)));
                CrewScreens.Try("ejection", () => SendOut(aircraft, id, false));
            }
            yield return Settle(crew, aircraft, id);
        }

        private static IEnumerator IntoRotor(Crew crew, Aircraft aircraft, uint id)
        {
            PilotDismounted? body = null;
            CrewTakeover.LoseCanopy(aircraft);
            yield return new WaitForSeconds(CrewTakeover.CanopyTime);
            if (aircraft != null)
                CrewScreens.Try("ejection", () => body = SendOut(aircraft, id, true));
            yield return new WaitForSeconds(TimeToRotor);
            if (body != null)
                CrewScreens.Try("rotor", () => Kill.Invoke(body, null));
            yield return Settle(crew, aircraft, id, body != null ? CrewNotice.Killed : (CrewNotice?)null);
        }

        private static IEnumerator CutAir(Crew crew, Aircraft aircraft, uint id)
        {
            CrewHost.Tell(id, CrewNotice.AirCut);
            yield return new WaitForSeconds(AirTime);
            Going.Remove(id);
            // Dead crew are taken off the crew by the next check, as after a hit.
            if (aircraft != null && crew.IsCrew(id) && CrewBodies.BodyOf(aircraft, id) is Pilot body && body != null)
                KillBody(aircraft, body);
        }

        public static void KillBody(Aircraft aircraft, Pilot body) => aircraft.Damage(IndexOf(body), new DamageInfo(0f, 0f, 0f, 1000f));

        /// <summary>The body outside looks up the one inside one step after it appears, so the crew list waits for that.</summary>
        private static IEnumerator Settle(Crew crew, Aircraft? aircraft, uint id, CrewNotice? notice = null)
        {
            var step = new WaitForFixedUpdate();
            for (int i = 0; i < CrewTakeover.SettleSteps; i++)
                yield return step;
            Going.Remove(id);
            // Someone whose body didn't get out is still aboard.
            if (aircraft == null || !(CrewBodies.BodyOf(aircraft, id) is Pilot body) || body.ejected)
                CrewHost.GetOut(crew, id, notice);
        }

        private static PilotDismounted? SendOut(Aircraft aircraft, uint id, bool rotor) =>
            CrewHost.PlayerById(id) is Player who && CrewBodies.BodyOf(aircraft, id) is Pilot body && !body.dead && !body.ejected
                ? Spawn(aircraft, body, who, rotor)
                : null;

        /// <summary>What the game does for a body that leaves the aircraft, but with the player who is in it.</summary>
        private static PilotDismounted Spawn(Aircraft aircraft, Pilot body, Player who, bool rotor = false)
        {
            GameObject made = UnityEngine.Object.Instantiate(GameAssets.i.pilotDismounted, body.transform.position, body.transform.rotation);
            PilotDismounted outside = made.GetComponent<PilotDismounted>();
            outside.NetworkparentUnit = aircraft.persistentID;
            outside.NetworkunitPart = body.GetUnitPart().id;
            outside.NetworkHQ = who.HQ;
            outside.NetworkpilotNumber = new PilotIndex(Array.IndexOf(aircraft.pilots, body));
            outside.Networkplayer = who;
            outside.NetworkpilotRank = who.PlayerRank;
            body.ejected = true;
            using (intoRotor.Begin(rotor ? outside : null))
                NetworkManagerNuclearOption.i.ServerObjectManager.Spawn(made, who.Owner);
            return outside;
        }

        /// <summary>The game is about to give the aircraft up. The crew stay in their seats until they leave or it's gone.</summary>
        public static void EveryoneLeaves(Aircraft aircraft)
        {
            CrewScreens.Try("crew without a pilot", () =>
            {
                if (CrewHost.Find(aircraft.persistentID.Id) is Crew crew)
                {
                    crew.EveryoneOut = true;
                    if (crew.ReturnAll())
                        CrewDrones.Settle();
                }
                // The game's own rule for when it launches one.
                if (HasCapsule(aircraft) && !aircraft.IsLanded())
                    Capsules.Add(aircraft.persistentID.Id);
                CrewHost.LosePilot(aircraft);
            });
        }

        /// <summary>
        /// The game sends a body out of every seat. Not a second time, and a crew member's body gets the player who is in
        /// it. An empty seat's stays the game's.
        /// </summary>
        /// <returns>Whether the game should do it its own way.</returns>
        private static bool GameSendsOut(Aircraft aircraft, Pilot body)
        {
            if (body.ejected)
                return false;
            if (!(CrewHost.PlayerById(CrewBodies.PlayerIn(aircraft, body)) is Player who) || who.HQ == null)
                return true;
            Spawn(aircraft, body, who);
            return false;
        }

        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SpawnEjectingPilot))]
        private static class FromAircraft
        {
            private static bool Prefix(Aircraft __instance, PilotIndex pilotNumber)
            {
                Pilot body = __instance.pilots[pilotNumber.Index];
                return pilotNumber.IsPrimary ? !body.ejected : GameSendsOut(__instance, body);
            }
        }

        /// <summary>A capsule has its own list of bodies, which doesn't follow when the copilot takes over.</summary>
        [HarmonyPatch(typeof(EscapeCapsule), nameof(EscapeCapsule.SpawnDisembarkingPilot))]
        private static class FromCapsule
        {
            private static bool Prefix(EscapeCapsule __instance, PilotIndex pilotNumber)
            {
                Aircraft aircraft = CapsuleAircraft(__instance);
                Pilot body = CapsulePilots(__instance)[pilotNumber.Index];
                Player pilot = CapsulePlayer(__instance);
                if (ReferenceEquals(body, aircraft.pilots[Crew.PilotSeat]))
                {
                    if (pilotNumber.IsPrimary || pilot == null || body.ejected)
                        return !body.ejected;
                    Spawn(aircraft, body, pilot);
                    return false;
                }
                // The game gives the first body in its list the pilot's player, who may sit in another by now.
                return GameSendsOut(aircraft, body) && !pilotNumber.IsPrimary;
            }
        }

        /// <summary>Below 10 m/s the game puts people next to the aircraft instead of firing the seat, also from a hover.</summary>
        [HarmonyPatch(typeof(PilotDismounted), "OnStartServer")]
        private static class FireAnyway
        {
            private static void Postfix(PilotDismounted __instance)
            {
                if (intoRotor.Value is object && ReferenceEquals(__instance, intoRotor.Value))
                    __instance.NetworkejectType = PilotDismounted.EjectType.EjectionSeat;
            }
        }
    }
}
