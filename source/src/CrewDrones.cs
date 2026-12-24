using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Crew fly the aircraft theirs carries, the Mercator's Hammerheads. Someone who sits in one before it drops owns it from
    /// the moment it appears, so the game sets it up as their own aircraft. One the AI already flies is handed over like an
    /// aircraft with a new pilot, and back again the same way.
    /// </summary>
    internal static partial class CrewDrones
    {
        /// <summary>How long one may take from the release until it flies. In seconds.</summary>
        private const float LaunchTime = 5f;

        private sealed class Launched
        {
            public Aircraft Drone = null!;
            /// <summary>The aircraft it was dropped from.</summary>
            public uint Home;
            /// <summary>Whether the player in it has had it in the air.</summary>
            public bool Flown;
            /// <summary>What its AI was doing when a player took it.</summary>
            public PilotBaseState? Ai;
        }

        /// <summary>Host: every one that was dropped and still flies.</summary>
        private static readonly Dictionary<uint, Launched> InFlight = new Dictionary<uint, Launched>();

        /// <summary>Host: when one with a player in it was released.</summary>
        private static readonly Dictionary<MountedUnit, float> ReleasedAt = new Dictionary<MountedUnit, float>();

        /// <summary>Host: the one that turns from cargo into an aircraft right now.</summary>
        private static (MountedUnit? Mount, int Frame) leaving;

        /// <summary>This PC: the one this player flies, or 0.</summary>
        private static uint mine;

        /// <summary>This PC: the last one this player lost. The game still takes them for its pilot when it hits the ground.</summary>
        private static uint lost;

        /// <summary>The game is settling what happens to a local aircraft that was lost.</summary>
        private static readonly Mark losing = new Mark();

        private static readonly AccessTools.FieldRef<Weapon, Hardpoint> HardpointOf = AccessTools.FieldRefAccess<Weapon, Hardpoint>("hardpoint");
        private static readonly AccessTools.FieldRef<BayDoor, float> HingeAngle = AccessTools.FieldRefAccess<BayDoor, float>("hingeAngle");
        private static readonly MethodInfo StartingAi = GameMembers.StartingAi();

        public static void Clear()
        {
            InFlight.Clear();
            ReleasedAt.Clear();
            leaving = default;
            mine = 0;
            lost = 0;
        }

        /// <summary>Every aircraft this one carries or carried, in the order its stations have them, which is the same on all PCs.</summary>
        public static List<MountedUnit> MountsOf(Aircraft aircraft) =>
            aircraft.weaponStations.SelectMany(s => s.Weapons).OfType<MountedUnit>().Where(m => m.definition is AircraftDefinition).ToList();

        private static bool IsLoaded(MountedUnit mount) => mount != null && mount.gameObject.activeSelf && mount.GetAmmoLoaded() > 0;

        // Host

        /// <summary>One a player may fly while they're on another aircraft's crew.</summary>
        public static bool IsDrone(Aircraft aircraft) => aircraft != null && InFlight.ContainsKey(aircraft.persistentID.Id);

        /// <summary>Brings the crew's list up to date with what's still loaded and what still flies.</summary>
        /// <returns>Whether that changed anything.</returns>
        public static bool Check(Crew crew, Aircraft aircraft)
        {
            foreach (Launched launched in InFlight.Values.Where(l => l.Home == crew.AircraftId && Flies(l) && l.Drone.Player != null))
                launched.Flown |= !CrewRules.OnGround(launched.Drone);
            bool changed = false;
            if (aircraft.disabled || crew.DronesOff)
                changed |= crew.ReturnAll();
            List<MountedUnit> mounts = MountsOf(aircraft);
            var loaded = new uint[mounts.Count];
            for (int i = 0; i < loaded.Length; i++)
            {
                uint rider = mounts.Count == crew.Loaded.Length && crew.Loaded[i] != Crew.Gone ? crew.Loaded[i] : 0;
                if (IsLoaded(mounts[i]))
                    ReleasedAt.Remove(mounts[i]);
                else if (rider == 0 || mounts[i] == null)
                    rider = Crew.Gone;
                else if (!ReleasedAt.TryGetValue(mounts[i], out float at))
                    ReleasedAt[mounts[i]] = Time.time;
                else if (Time.time - at > LaunchTime)
                    rider = Crew.Gone;
                loaded[i] = rider;
            }
            changed |= crew.SetDrones(loaded, InFlight.Where(d => d.Value.Home == crew.AircraftId && Flies(d.Value)).Select(d => d.Key).ToArray());
            return changed;
        }

        private static bool Flies(Launched launched) => launched.Drone != null && !launched.Drone.disabled;

        /// <summary>Moves every one to whoever should fly it now: the crew member who has it, as long as their aircraft is whole, or the AI.</summary>
        private static readonly Mark settling = new Mark();

        public static void Settle()
        {
            if (settling.On)
                return;
            using (settling.Begin())
                SettleAll();
        }

        private static void SettleAll()
        {
            foreach (uint id in InFlight.Keys.ToArray())
            {
                Launched launched = InFlight[id];
                if (!Flies(launched))
                {
                    InFlight.Remove(id);
                    // Their next aircraft would otherwise make the game eject them from this one.
                    foreach (Player lost in UnitRegistry.playerLookup.Values.Where(p => p != null && p.UnitID?.Id == id).ToArray())
                        Unlink(lost);
                    continue;
                }
                bool home = CrewRules.TryGetAircraft(launched.Home, out Aircraft carrier) && !carrier.disabled;
                Player? wanted = home && CrewHost.Find(launched.Home) is Crew crew ? CrewHost.PlayerById(crew.DronePilot(id)) : null;
                Player? now = launched.Drone.Player;
                if (wanted == now || (now == null && Locked(launched.Drone)))
                    continue;
                launched.Flown = false;
                if (wanted != null && wanted.Aircraft != null)
                    Unlink(wanted);
                CrewTakeover.HandDrone(launched.Drone, wanted);
            }
        }

        /// <summary>
        /// The game pays the sortie bonus to a player who gets out at a base, with these conditions. Whoever flew one of these
        /// doesn't get out of it, so it's paid when they choose to leave it, if it was them who landed it.
        /// </summary>
        public static void PayLanding(Aircraft? drone)
        {
            if (drone != null && InFlight.TryGetValue(drone.persistentID.Id, out Launched launched) && launched.Flown && Flies(launched)
                && drone.speed < 2f && drone.NetworkHQ != null && drone.NetworkHQ.AnyNearAirbase(drone.transform.position, out _)
                && !WaterManager.IsUnderWater(drone.transform.position))
                drone.SuccessfulSortie();
        }

        private static void Unlink(Player player)
        {
            player.RemoveAircraft(player.Aircraft);
            GameMembers.ForgetUnit(player);
        }

        /// <summary>A crew member wants to sit in one that's still loaded.</summary>
        public static bool Ride(Crew crew, Aircraft aircraft, uint player, uint index)
        {
            List<MountedUnit> mounts = MountsOf(aircraft);
            return index < mounts.Count && IsLoaded(mounts[(int)index]) && !aircraft.disabled && crew.Ride(player, (int)index);
        }

        private static readonly AccessTools.FieldRef<WeaponStation, int> NextWeapon = AccessTools.FieldRefAccess<WeaponStation, int>("weaponIndex");

        private static WeaponStation? StationOf(Aircraft aircraft, MountedUnit mount) =>
            aircraft.weaponStations.FirstOrDefault(station => station.Weapons.Contains(mount));

        /// <summary>The game's own safety for that bay: gear down, or on the ground (WeaponStation.SafetyIsOn).</summary>
        public static bool SafetyOn(Aircraft aircraft, int index)
        {
            List<MountedUnit> mounts = MountsOf(aircraft);
            return index < 0 || index >= mounts.Count || !(StationOf(aircraft, mounts[index]) is WeaponStation station) || station.SafetyIsOn(aircraft);
        }

        /// <summary>
        /// Host, with the AI flying: a crew member drops the one they picked, whoever sits in it. The station launches its
        /// weapons in turn, so its turn is moved to that bay first, then the game's own launch does the rest, as the pilot's
        /// fire button would (WeaponManager.Fire, WeaponStation.LaunchMount).
        /// </summary>
        public static bool Drop(Aircraft aircraft, int index)
        {
            List<MountedUnit> mounts = MountsOf(aircraft);
            // As the pilot's button: the station's safety, its readiness, and no salvo under way.
            if (index < 0 || index >= mounts.Count || !IsLoaded(mounts[index]) || aircraft.disabled
                || !(StationOf(aircraft, mounts[index]) is WeaponStation station) || station.SafetyIsOn(aircraft) || !station.Ready() || station.SalvoInProgress)
                return false;
            int weapon = station.Weapons.IndexOf(mounts[index]);
            NextWeapon(station) = weapon;
            // The game's launch message names only the station, so the other PCs are told which bay first.
            CrewHost.Tell(new CrewBay { AircraftId = aircraft.persistentID.Id, Station = station.Number, Weapon = (byte)weapon });
            using (dropping.Begin())
                station.LaunchMount(aircraft, null, aircraft.GlobalPosition() + aircraft.transform.forward * 50000f);
            Plugin.Log.LogInfo($"Crew drop {DroneName(aircraft, index)} from {aircraft.unitName}, flown by the AI.");
            return true;
        }

        private static string DroneName(Aircraft aircraft, int index) => CrewHud.DroneName(aircraft, index);

        /// <summary>Our own drop is under way, which the AI's refusal lets through.</summary>
        private static readonly Mark dropping = new Mark();

        /// <summary>Every other PC: the bay the host is about to drop.</summary>
        public static void NextBay(CrewBay bay)
        {
            if (CrewRules.TryGetAircraft(bay.AircraftId, out Aircraft aircraft) && aircraft != null && bay.Station < aircraft.weaponStations.Count
                && bay.Weapon < aircraft.weaponStations[bay.Station].Weapons.Count)
                NextWeapon(aircraft.weaponStations[bay.Station]) = bay.Weapon;
        }

        private static bool CarriesAircraft(WeaponStation station) =>
            station.Weapons.Any(weapon => weapon is MountedUnit mount && mount.definition is AircraftDefinition);

        /// <summary>
        /// A station launches its weapons in turn and never looks back. Once a bay has been dropped out of turn, the turn
        /// passes over bays already gone and, after each launch, goes back to the first one still loaded, so none is left
        /// stranded. In the game's own order this changes nothing. And with the AI flying, it never launches
        /// a bay with a crew member in it, a salvo included.
        /// </summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.LaunchMount))]
        private static class BayTurn
        {
            private static bool Prefix(WeaponStation __instance, Unit owner)
            {
                if (!CarriesAircraft(__instance))
                    return true;
                if (!dropping.On && owner is Aircraft carrier && CrewHost.Running && !AiCrew.MayLaunch(carrier, __instance))
                    return false;
                List<Weapon> weapons = __instance.Weapons;
                int next = NextWeapon(__instance);
                while (next < weapons.Count && weapons[next] is MountedUnit mount && mount.definition is AircraftDefinition && !IsLoaded(mount))
                    next++;
                NextWeapon(__instance) = next;
                return true;
            }

            private static void Postfix(WeaponStation __instance)
            {
                if (!CarriesAircraft(__instance))
                    return;
                List<Weapon> weapons = __instance.Weapons;
                int first = weapons.FindIndex(weapon => weapon is MountedUnit mount && IsLoaded(mount));
                if (first >= 0)
                    NextWeapon(__instance) = first;
            }
        }

        /// <summary>The rider's PC: the fire button that dropped it doesn't also fire the new aircraft's guns while it's held.</summary>
        private static bool fireHeld;

        public static void HoldFire() => fireHeld = true;

        /// <summary>Every frame: let go of the button and it fires again as usual.</summary>
        public static void FireReleased()
        {
            if (fireHeld && (GameManager.playerInput == null || !GameManager.playerInput.GetButton("Fire")))
                fireHeld = false;
        }

        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
        private static class DropButtonHeld
        {
            private static bool Prefix(Aircraft ___aircraft)
            {
                // Only this player's own aircraft: on the host the AI fires the carrier through the same call.
                if (!fireHeld || !GameManager.GetLocalAircraft(out Aircraft own) || !ReferenceEquals(own, ___aircraft))
                    return true;
                if (GameManager.playerInput != null && GameManager.playerInput.GetButton("Fire"))
                    return false;
                fireHeld = false;
                return true;
            }
        }

        /// <summary>A crew member wants one the AI flies.</summary>
        public static bool Fly(Crew crew, Aircraft aircraft, uint player, uint drone) =>
            InFlight.TryGetValue(drone, out Launched launched) && launched.Home == crew.AircraftId && Flies(launched) && !aircraft.disabled
            && crew.FlyDrone(player, drone);

        /// <summary>Back to the AI, also when the player who flew it is about to be gone.</summary>
        /// <returns>False when no player flies it, or it isn't one of these.</returns>
        public static bool GiveBack(Aircraft drone)
        {
            if (drone == null || drone.Player == null || !InFlight.TryGetValue(drone.persistentID.Id, out Launched launched))
                return false;
            if (CrewHost.Find(launched.Home) is Crew crew)
                CrewHost.ReturnFromDrone(crew, drone.Player.NetId);
            // Their crew may have let go of them already.
            Settle();
            return true;
        }

        public static void StopAi(Aircraft drone)
        {
            Pilot body = drone.pilots[Crew.PilotSeat];
            if (InFlight.TryGetValue(drone.persistentID.Id, out Launched launched) && body.currentState != null && body.currentState != body.playerState)
                launched.Ai = body.currentState;
            body.SwitchState(null);
            drone.GetControlsFilter().GetFlyByWire().SetControlsLocked(false);
        }

        private static readonly AccessTools.FieldRef<ControlsFilter.FlyByWire, float> LockFactor = AccessTools.FieldRefAccess<ControlsFilter.FlyByWire, float>("lockFactor");

        /// <summary>The game locks the controls of one it just dropped while it falls clear, then lets its AI fly.</summary>
        private static bool Locked(Aircraft drone) => LockFactor(drone.GetControlsFilter().GetFlyByWire()) == 0f;

        /// <summary>The host: the player gets it in the same call the game unlocks it in, before its AI has moved the stick.</summary>
        [HarmonyPatch(typeof(ControlsFilter.FlyByWire), nameof(ControlsFilter.FlyByWire.SetControlsLocked))]
        private static class Unlocked
        {
            private static void Postfix(ControlsFilter.FlyByWire __instance, bool locked)
            {
                // The mod unlocks it too, when it stops the AI for a player.
                if (locked || InFlight.Count == 0 || settling.On)
                    return;
                if (InFlight.Values.Any(l => Flies(l) && l.Drone.IsServer && l.Drone.Player == null
                    && ReferenceEquals(l.Drone.GetControlsFilter().GetFlyByWire(), __instance)))
                    CrewScreens.Try("drone unlocked", Settle);
            }
        }

        /// <summary>The player's PC: the one this player will fly once the game unlocks it, which the game must not strip of what only its pilot has.</summary>
        public static bool Awaited(Aircraft aircraft) =>
            aircraft != null && CrewClient.Crew is Crew crew && GameManager.GetLocalPlayer(out Player me)
            && crew.DroneOf(me.NetId) == aircraft.persistentID.Id;

        /// <summary>
        /// A Hammerhead goes back to the very state its AI was in when a player took it, not to where the game's own rule
        /// would start an AI now, in the air or on the ground.
        /// </summary>
        public static void StartAi(Aircraft drone)
        {
            Pilot body = drone.pilots[Crew.PilotSeat];
            // The game's own start also starts its timers, which would then run twice.
            if (InFlight.TryGetValue(drone.persistentID.Id, out Launched launched) && launched.Ai != null)
                body.SwitchState(launched.Ai);
            else
                StartingAi.Invoke(body, null);
        }

        /// <summary>
        /// What a player fired before giving it back is still theirs. From the AI's first shot on, what it does is nobody's.
        /// </summary>
        [HarmonyPatch(typeof(Pilot), nameof(Pilot.Fire))]
        private static class AiFires
        {
            private static void Prefix(Pilot __instance)
            {
                Aircraft drone = __instance.aircraft;
                if (InFlight.Count > 0 && drone != null && drone.Player == null && IsDrone(drone)
                    && UnitRegistry.TryGetPersistentUnit(drone.persistentID, out PersistentUnit known))
                    known.player = null;
            }
        }

        [HarmonyPatch(typeof(MountedUnit), "RemoveFromHardpoint")]
        private static class Leaves
        {
            private static void Postfix(MountedUnit __instance) => leaving = (__instance, Time.frameCount);
        }

        /// <summary>
        /// The game drops them for the AI, and the host runs them, where the aircraft that dropped it is as well. One with a
        /// crew member in it goes to them only when the game unlocks its controls, clear of that aircraft: two PCs each see
        /// the other's aircraft a moment late, which so close together made it jump into the bay.
        /// </summary>
        [HarmonyPatch(typeof(Spawner), nameof(Spawner.SpawnAircraft))]
        private static class Appears
        {
            private static void Prefix(Player player, GameObject prefab, out (Aircraft? Home, int Index, uint Rider) __state)
            {
                __state = default;
                MountedUnit? mount = leaving.Mount;
                bool thisOne = mount != null && leaving.Frame == Time.frameCount && player == null && mount.definition.unitPrefab == prefab;
                leaving = default;
                if (!thisOne || !(mount!.GetUnit() is Aircraft home))
                    return;
                int index = MountsOf(home).IndexOf(mount);
                uint rider = CrewHost.Find(home.persistentID.Id)?.RiderOf(index) ?? 0;
                __state = (home, index, CrewHost.PlayerById(rider) != null ? rider : 0);
            }

            private static void Postfix(Aircraft __result, (Aircraft? Home, int Index, uint Rider) __state)
            {
                if (__state.Home is null || __result == null)
                    return;
                CrewScreens.Try("drone", () =>
                {
                    uint id = __result.persistentID.Id;
                    uint home = __state.Home.persistentID.Id;
                    InFlight[id] = new Launched { Drone = __result, Home = home };
                    if (CrewHost.Find(home) is Crew crew)
                    {
                        crew.Launch(__state.Index, id, __state.Rider);
                        CrewHost.Share(crew);
                    }
                });
            }
        }
    }
}
