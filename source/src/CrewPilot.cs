using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The side that flies the aircraft, which is the pilot's PC. Carries out what crew do, and ignores the pilot's own
    /// input for anything that's in crew hands. The host's PC and the crew member's own use the same for guns, see CrewGuns,
    /// and missiles and bombs are launched by the host, see CrewLaunches.
    /// </summary>
    internal static class CrewPilot
    {
        private sealed class Jamming
        {
            public uint Player;
            public uint Target;
            public float Until;
        }

        private static readonly Dictionary<uint, Jamming> Jammers = new Dictionary<uint, Jamming>();

        /// <summary>A weapon station in crew hands, and who pulled its trigger last.</summary>
        private sealed class CrewWeapon
        {
            public uint Player;
            public GunTrigger Trigger = new GunTrigger(CrewTurrets.InputTimeout);
            /// <summary>Who the host last told the others is firing it, or 0.</summary>
            public uint Told;
            /// <summary>How far a salvo has got in the target list, and when its next one goes. -1 without one.</summary>
            public int Salvo = -1;
            public float NextAt;
        }

        private static readonly Dictionary<(uint Aircraft, byte Station), CrewWeapon> Weapons = new Dictionary<(uint, byte), CrewWeapon>();

        /// <summary>The last order used from each crew member, and when it came in.</summary>
        private static readonly Dictionary<uint, (byte Sequence, byte Station, byte Shots, float At)> Heard = new Dictionary<uint, (byte, byte, byte, float)>();

        /// <summary>Guns someone else in this player's crew is firing right now, from the host.</summary>
        private static readonly Dictionary<(uint Aircraft, byte Station), uint> Busy = new Dictionary<(uint, byte), uint>();

        public static void Clear()
        {
            Heard.Clear();
            Jammers.Clear();
            Weapons.Clear();
            Busy.Clear();
        }

        /// <summary>True while the mod itself is acting for a crew member, so it isn't taken for the pilot's input.</summary>
        private static readonly Mark forCrew = new Mark();

        public static void ForCrew(Action action)
        {
            using (forCrew.Begin())
                action();
        }

        /// <summary>Whether crew run this system, so the pilot's own input for it is ignored.</summary>
        public static bool Taken(Aircraft aircraft, CrewSystem system) =>
            !forCrew.On && aircraft != null && CrewRules.CrewOf(aircraft)?.CrewControls(system) == true;

        /// <summary>Whether crew hold this station's jammers and this isn't their own shot.</summary>
        public static bool JammerTaken(WeaponStation station) =>
            CrewRules.IsJammer(station) && station.OwnerUnit is Aircraft aircraft && Taken(aircraft, CrewSystem.Jamming);

        /// <summary>Whether crew hold this weapon and this isn't their own shot.</summary>
        public static bool WeaponTaken(WeaponStation station) =>
            station.OwnerUnit is Aircraft aircraft && Taken(aircraft, Crew.Weapon(station.Number));

        /// <summary>The crew member whose shots this station fires, or 0 for the pilot.</summary>
        public static uint ShooterOf(Aircraft aircraft, WeaponStation station) =>
            Weapons.TryGetValue((aircraft.persistentID.Id, station.Number), out CrewWeapon weapon)
            && CrewRules.CrewOf(aircraft)?.Controls(weapon.Player, Crew.Weapon(station.Number)) == true ? weapon.Player : 0;

        /// <summary>Takes in a crew member's input, on the PC that flies the aircraft and on the host.</summary>
        public static void Obey(Aircraft aircraft, CrewOrder order)
        {
            // On the way from the host they can change places again.
            bool known = Heard.TryGetValue(order.Player, out (byte Sequence, byte Station, byte Shots, float At) last);
            float since = Time.unscaledTime - last.At;
            if (known && Sequence.IsOld(order.Sequence, last.Sequence, since, CrewTurrets.InputTimeout))
                return;
            Heard[order.Player] = (order.Sequence, order.Station, order.Shots, Time.unscaledTime);

            CrewTurrets.Target(order.Player, order.Target);
            CrewTurrets.Steer(order.Player, order.Aim, (order.Triggers & CrewTriggers.Turret) != 0);

            // This player's own trigger is known already, without the detour.
            if (!GameManager.GetLocalPlayer(out Player me) || me.NetId != order.Player)
                Press(aircraft, order.Player, order.Triggers, order.Station,
                    known && since < CrewTurrets.InputTimeout ? GunTrigger.NewShots(order.Station, order.Shots, last.Station, last.Shots) : 0);

            uint id = aircraft.persistentID.Id;
            bool jams = Jammers.TryGetValue(id, out Jamming jamming);
            // One target at a time: whoever started jamming keeps it until they let go.
            if (jams && jamming.Player != order.Player && Time.unscaledTime <= jamming.Until)
                return;
            if ((order.Triggers & CrewTriggers.Jammer) != 0)
            {
                if (!jams)
                    jamming = Jammers[id] = new Jamming();
                jamming.Player = order.Player;
                jamming.Target = order.Target;
                jamming.Until = Time.unscaledTime + CrewTurrets.InputTimeout;
            }
            else if (jams && jamming.Player == order.Player)
            {
                Jammers.Remove(id);
            }
        }

        /// <summary>Every frame while crew: this player's trigger, which fires their gun here without waiting for anyone.</summary>
        public static void OwnTrigger(Aircraft aircraft, uint me, CrewTriggers triggers, byte station)
        {
            if (Busy.TryGetValue((aircraft.persistentID.Id, station), out uint other) && other != me)
                triggers &= ~CrewTriggers.Weapon;
            Press(aircraft, me, triggers, station, 0);
        }

        /// <summary>Shots as in GunTrigger.Press.</summary>
        private static void Press(Aircraft aircraft, uint player, CrewTriggers triggers, byte station, int shots)
        {
            // A shot of the gun they just left isn't the turret's.
            CrewTurrets.Press(player, (triggers & CrewTriggers.Turret) != 0, CrewTurrets.StationOf(player)?.Number == station ? shots : 0);

            uint id = aircraft.persistentID.Id;
            float now = Time.unscaledTime;
            bool fires = (triggers & CrewTriggers.Weapon) != 0;
            foreach (KeyValuePair<(uint Aircraft, byte Station), CrewWeapon> entry in Weapons)
            {
                if (entry.Key.Aircraft == id && entry.Value.Player == player && entry.Key.Station != station)
                    entry.Value.Trigger.Press(false, 0, now);
            }
            bool known = Weapons.TryGetValue((id, station), out CrewWeapon weapon);
            if (!fires && shots == 0)
            {
                if (known && weapon.Player == player)
                    weapon.Trigger.Press(false, 0, now);
                return;
            }
            if (station >= aircraft.weaponStations.Count || !CrewRules.CanHandOver(aircraft.weaponStations[station]) || IsBusy(aircraft, station, player))
                return;
            if (!known)
                weapon = Weapons[(id, station)] = new CrewWeapon();
            if (weapon.Player != player)
            {
                weapon.Player = player;
                weapon.Trigger = new GunTrigger(CrewTurrets.InputTimeout);
                CrewGuns.CountMagazines(aircraft, aircraft.weaponStations[station]);
            }
            weapon.Trigger.Press(fires, shots, now);
        }

        /// <summary>Whether someone else is firing this gun. They keep it until they let go.</summary>
        public static bool IsBusy(Aircraft aircraft, byte station, uint player) =>
            station < aircraft.weaponStations.Count && CrewGuns.IsGun(aircraft.weaponStations[station])
            && Weapons.TryGetValue((aircraft.persistentID.Id, station), out CrewWeapon weapon) && weapon.Player != player
            && weapon.Trigger.IsHeld(Time.unscaledTime) && ShooterOf(aircraft, aircraft.weaponStations[station]) != 0;

        public static void SetBusy(CrewBusy busy)
        {
            if (busy.Player == 0)
                Busy.Remove((busy.Aircraft, busy.Station));
            else
            {
                Busy[(busy.Aircraft, busy.Station)] = busy.Player;
                // Their last shots still arrive here after the news that they stopped. The host goes by the triggers themselves.
                if (!CrewHost.Running && Weapons.TryGetValue((busy.Aircraft, busy.Station), out CrewWeapon weapon) && weapon.Player != busy.Player)
                {
                    weapon.Player = busy.Player;
                    weapon.Trigger = new GunTrigger(CrewTurrets.InputTimeout);
                }
            }
        }

        /// <summary>This player is on another crew, or none. The host only tells a crew when one of its guns is let go of.</summary>
        public static void ForgetBusy() => Busy.Clear();

        /// <summary>The crew member this gun was handed to and who fired it last. Null for any other gun.</summary>
        public static CrewGuns.Held? HolderOf(Aircraft aircraft, Gun gun)
        {
            foreach (KeyValuePair<(uint Aircraft, byte Station), CrewWeapon> entry in Weapons)
            {
                if (entry.Key.Aircraft != aircraft.persistentID.Id || entry.Key.Station >= aircraft.weaponStations.Count)
                    continue;
                WeaponStation station = aircraft.weaponStations[entry.Key.Station];
                if (!station.Weapons.Contains(gun) || ShooterOf(aircraft, station) == 0)
                    continue;
                // What's seen here may also be someone else's, who the host says is firing it.
                uint player = Busy.TryGetValue(entry.Key, out uint other) ? other : entry.Value.Player;
                return new CrewGuns.Held(player, station, null, entry.Value.Trigger);
            }
            return null;
        }

        /// <summary>Whether this PC fires the station from a crew member's trigger, so shots the pilot's PC reports are the same ones.</summary>
        public static bool FiresHere(WeaponStation station)
        {
            if (!(station.OwnerUnit is Aircraft aircraft))
                return false;
            uint player = ShooterOf(aircraft, station);
            return player != 0 && CrewGuns.FiresHere(aircraft, station, player)
                && !(Busy.TryGetValue((aircraft.persistentID.Id, station.Number), out uint other) && other != player);
        }

        public static void Update()
        {
            CrewTurrets.Fire();
            Jam();
            FireWeapons();
            LeaveTakenStation();
        }

        private static void FireWeapons()
        {
            foreach (KeyValuePair<(uint Aircraft, byte Station), CrewWeapon> entry in Weapons)
            {
                CrewWeapon weapon = entry.Value;
                if (!CrewRules.TryGetAircraft(entry.Key.Aircraft, out Aircraft aircraft) || entry.Key.Station >= aircraft.weaponStations.Count)
                    continue;
                WeaponStation station = aircraft.weaponStations[entry.Key.Station];
                if (aircraft.IsServer)
                    TellBusy(aircraft, entry.Key.Station, weapon);
                bool fire = CrewGuns.WantsFire(new CrewGuns.Held(weapon.Player, station, null, weapon.Trigger));
                bool here = CrewGuns.FiresHandedHere(aircraft, station, weapon.Player);
                if ((!fire && weapon.Salvo < 0) || !here)
                    continue;
                bool theirs = !aircraft.disabled && !aircraft.cockpit.IsDetached() && CrewRules.CanHandOver(station)
                    && CrewRules.CrewOf(aircraft)?.Controls(weapon.Player, Crew.Weapon(entry.Key.Station)) == true;
                if (weapon.Salvo >= 0)
                    GoOn(aircraft, station, weapon, theirs);
                else if (theirs)
                    Pull(aircraft, station, weapon);
            }
        }

        private static void TellBusy(Aircraft aircraft, byte station, CrewWeapon weapon)
        {
            uint firing = CrewGuns.IsGun(aircraft.weaponStations[station]) && weapon.Trigger.IsHeld(Time.unscaledTime) ? weapon.Player : 0;
            if (firing == weapon.Told)
                return;
            weapon.Told = firing;
            CrewHost.TellBusy(aircraft.persistentID.Id, station, firing);
        }

        /// <summary>What the game's WeaponManager.Fire does for the pilot, with the crew member's weapon and targets.</summary>
        private static void Pull(Aircraft aircraft, WeaponStation station, CrewWeapon weapon)
        {
            if (station.SafetyIsOn(aircraft) || !station.Ready() || station.SalvoInProgress)
                return;
            List<Unit> targets = CrewMates.TargetsOf(weapon.Player, aircraft);
            if (station.WeaponInfo.gun || station.WeaponInfo.fireInterval == 0f)
            {
                foreach (Weapon gun in station.Weapons)
                    gun.SetTarget(targets.FirstOrDefault());
                ForCrew(() => station.Fire(aircraft, targets.FirstOrDefault()));
            }
            else if (targets.Count > 1)
            {
                station.SalvoInProgress = true;
                weapon.Salvo = 0;
                weapon.NextAt = 0f;
                GoOn(aircraft, station, weapon, true);
            }
            else
            {
                CrewLaunches.Launch(aircraft, station, targets.FirstOrDefault(), aircraft.GlobalPosition() + aircraft.transform.forward * 50000f);
            }
        }

        /// <summary>
        /// One at each target, with the game's time between them. By the list as it is now, like the game, so dropping the
        /// targets stops it.
        /// </summary>
        private static void GoOn(Aircraft aircraft, WeaponStation station, CrewWeapon weapon, bool theirs)
        {
            if (theirs && Time.time < weapon.NextAt)
                return;
            List<Unit> targets = CrewMates.TargetsOf(weapon.Player, aircraft);
            if (!theirs || weapon.Salvo >= targets.Count)
            {
                weapon.Salvo = -1;
                station.SalvoInProgress = false;
                return;
            }
            weapon.NextAt = Time.time + station.WeaponInfo.fireInterval * 1.1f;
            CrewLaunches.Launch(aircraft, station, targets[weapon.Salvo++], default);
        }

        private static void Jam()
        {
            if (Jammers.Count == 0)
                return;
            foreach (KeyValuePair<uint, Jamming> entry in Jammers.ToArray())
            {
                Jamming jamming = entry.Value;
                if (Time.unscaledTime > jamming.Until
                    || !CrewRules.TryGetAircraft(entry.Key, out Aircraft aircraft)
                    || aircraft.disabled
                    || CrewRules.CrewOf(aircraft)?.Controls(jamming.Player, CrewSystem.Jamming) != true)
                {
                    Jammers.Remove(entry.Key);
                    continue;
                }
                CrewRules.TryGetUnit(jamming.Target, out Unit target);
                foreach (WeaponStation station in aircraft.weaponStations.Where(CrewRules.IsJammer))
                {
                    // Set here and on the host rather than with the game's message, which would also replace the
                    // pilot's target list on every other PC.
                    foreach (Weapon weapon in station.Weapons)
                        weapon.SetTarget(target);
                    if (aircraft.LocalSim && station.Ready())
                        ForCrew(() => station.Fire(aircraft, target));
                }
            }
        }

        /// <summary>Whether there is nothing left in the station for the pilot.</summary>
        public static bool StationTaken(Aircraft aircraft, WeaponStation? station) =>
            station != null && (CrewTurrets.AllHeld(station) || (CrewRules.IsJammer(station) && Taken(aircraft, CrewSystem.Jamming)) || WeaponTaken(station));

        private static bool MustLeaveStation(Aircraft aircraft) =>
            StationTaken(aircraft, aircraft.weaponManager.currentWeaponStation)
            && aircraft.weaponStations.Any(station => !StationTaken(aircraft, station));

        private static void LeaveTakenStation()
        {
            if (GameManager.GetLocalAircraft(out Aircraft aircraft) && !aircraft.disabled && aircraft.weaponManager != null
                && MustLeaveStation(aircraft))
                aircraft.weaponManager.NextWeaponStation();
        }

        /// <summary>Switching weapons passes over stations crew have. With none left for the pilot, it stays put.</summary>
        [HarmonyPatch(typeof(WeaponManager))]
        private static class SkipTakenStations
        {
            [HarmonyPostfix, HarmonyPatch(nameof(WeaponManager.NextWeaponStation))]
            private static void Next(WeaponManager __instance, Aircraft ___aircraft)
            {
                if (MustLeaveStation(___aircraft))
                    __instance.NextWeaponStation();
            }

            [HarmonyPostfix, HarmonyPatch(nameof(WeaponManager.PreviousWeaponStation))]
            private static void Previous(WeaponManager __instance, Aircraft ___aircraft)
            {
                if (MustLeaveStation(___aircraft))
                    __instance.PreviousWeaponStation();
            }
        }

        /// <summary>For when crew have every weapon, so the pilot still has one of theirs selected.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.Fire))]
        private static class PilotTrigger
        {
            private static bool Prefix(WeaponManager __instance) =>
                __instance.currentWeaponStation == null || !WeaponTaken(__instance.currentWeaponStation);
        }

        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.Countermeasures))]
        private static class PilotCountermeasures
        {
            private static bool Prefix(Aircraft __instance) => !Taken(__instance, CrewSystem.Countermeasures);
        }

        [HarmonyPatch(typeof(CountermeasureManager), nameof(CountermeasureManager.NextCountermeasure))]
        private static class PilotNextCountermeasure
        {
            private static bool Prefix(Aircraft ___aircraft) => !Taken(___aircraft, CrewSystem.Countermeasures);
        }

        /// <summary>
        /// The game's AI picks the countermeasure for each missile that comes at it, or none when nothing fits. Where crew
        /// run the countermeasures the pick is theirs and stays as they left it. The AI still gets its answer,
        /// which is what it chooses its evasion by, and its own release of the trigger is already stopped above.
        /// </summary>
        [HarmonyPatch(typeof(CountermeasureManager), nameof(CountermeasureManager.ChooseCountermeasure))]
        private static class PilotChoosesCountermeasure
        {
            private static void Prefix(CountermeasureManager __instance, Aircraft ___aircraft, out (bool Taken, byte? Picked) __state) =>
                __state = (Taken(___aircraft, CrewSystem.Countermeasures), __instance.activeIndex);

            private static void Postfix(CountermeasureManager __instance, (bool Taken, byte? Picked) __state)
            {
                if (__state.Taken)
                    __instance.activeIndex = __state.Picked;
            }
        }

        /// <summary>Stops it on the pilot's PC. For crew, the host switches the radar itself.</summary>
        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.CmdToggleRadar))]
        private static class PilotRadar
        {
            private static bool Prefix(Aircraft __instance) => !Taken(__instance, CrewSystem.Radar);
        }
    }
}
