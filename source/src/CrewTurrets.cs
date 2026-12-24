using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Turrets that crew hold. Every PC with the mod keeps them in the game's manual mode, so they follow the gunner
    /// and don't pick their own targets. Who fires them and where hits count is in CrewGuns. Turrets nobody holds are left to the pilot and the game.
    /// </summary>
    internal static class CrewTurrets
    {
        /// <summary>Without news from a gunner for this long, their trigger counts as released.</summary>
        public const float InputTimeout = 0.5f;

        /// <summary>
        /// How long after the trigger is let go a shot from the pilot's PC can still arrive: the trip there and back,
        /// and the time the game keeps a gun's firing state on.
        /// </summary>
        private const float ShotDelay = 1f;

        private sealed class Gunner
        {
            public readonly uint Player;
            public readonly Aircraft Aircraft;
            public readonly TurretMount Mount;
            public Vector3 Aim;
            public readonly GunTrigger Trigger = new GunTrigger(InputTimeout);
            public float LastHeld = float.NegativeInfinity;
            /// <summary>Null until this PC has been told.</summary>
            public uint? Target;

            public Gunner(uint player, Aircraft aircraft, TurretMount mount)
            {
                Player = player;
                Aircraft = aircraft;
                Mount = mount;
            }

            public CrewGuns.Held Gun => new CrewGuns.Held(Player, Mount.Station, Mount.Turret, Trigger);

            public bool MayBeShooting => Time.unscaledTime - LastHeld < ShotDelay;
        }

        /// <summary>Who holds each turret, by aircraft id.</summary>
        private static readonly Dictionary<uint, uint[]> Holders = new Dictionary<uint, uint[]>();
        private static Dictionary<Turret, Gunner> crewed = new Dictionary<Turret, Gunner>();
        private static Gunner? shooting;

        /// <summary>Who holds each turret of an aircraft. Returns false when nothing changed.</summary>
        public static bool Set(uint aircraftId, uint[] holders)
        {
            bool any = holders.Any(p => p != 0);
            if (Holders.TryGetValue(aircraftId, out uint[] before) ? before.SequenceEqual(holders) : !any)
                return false;
            if (any)
                Holders[aircraftId] = holders.ToArray();
            else
                Holders.Remove(aircraftId);
            Refresh();
            return true;
        }

        public static void ClearAll()
        {
            Holders.Clear();
            Refresh();
        }

        /// <summary>Matches holders to the turrets that exist now. Rearming replaces the turrets, so this repeats.</summary>
        public static void Refresh()
        {
            if (Holders.Count == 0 && crewed.Count == 0)
                return;

            Dictionary<Turret, Gunner> before = crewed;
            var now = new Dictionary<Turret, Gunner>();
            foreach (KeyValuePair<uint, uint[]> entry in Holders)
            {
                if (!CrewRules.TryGetAircraft(entry.Key, out Aircraft aircraft))
                    continue;
                List<TurretMount> mounts = CrewRules.Turrets(aircraft);
                for (int i = 0; i < mounts.Count && i < entry.Value.Length; i++)
                {
                    Turret turret = mounts[i].Turret;
                    uint player = entry.Value[i];
                    if (player == 0 || turret == null)
                        continue;
                    now[turret] = before.TryGetValue(turret, out Gunner gunner) && gunner.Player == player
                        ? gunner
                        // A new gun after a rearm, or another one they went to: what they have locked is the same.
                        : new Gunner(player, aircraft, mounts[i]) { Target = before.Values.FirstOrDefault(g => g.Player == player && g.Aircraft == aircraft)?.Target };
                }
            }

            // Swapped first, because the calls below go through the patches that look here.
            crewed = now;
            foreach (KeyValuePair<Turret, Gunner> taken in now)
            {
                if (before.TryGetValue(taken.Key, out Gunner same) && same == taken.Value)
                    continue;
                Aim(taken.Key, taken.Value, new PersistentID { Id = taken.Value.Target ?? 0 });
                taken.Key.SetManual(true);
                CrewGuns.CountMagazines(taken.Value.Aircraft, taken.Value.Mount.Station);
            }
            foreach (KeyValuePair<Turret, Gunner> left in before)
            {
                if (left.Key == null || now.ContainsKey(left.Key) || left.Value.Aircraft == null)
                    continue;
                Aim(left.Key, left.Value, PersistentID.None);
                left.Key.SetManual(left.Value.Aircraft.Player != null
                    && left.Value.Aircraft.weaponManager.currentWeaponStation == left.Value.Mount.Station);
            }
        }

        /// <summary>Sets what a turret tracks here and, from the host, for everyone in the match like the game does.</summary>
        private static void Aim(Turret turret, Gunner gunner, PersistentID target)
        {
            byte station = gunner.Mount.Station.Number;
            if (station >= gunner.Aircraft.weaponStations.Count || gunner.Aircraft.weaponStations[station] != gunner.Mount.Station)
                return;
            turret.SetTarget(target, station);
            if (gunner.Aircraft.IsServer)
                gunner.Aircraft.SetStationTurretTarget(station, gunner.Mount.Index, target);
            AimWeapons(gunner.Mount.Station, turret, target);
        }

        /// <summary>The guns need the target as well: lasers aim at it and some shells go off near it.</summary>
        private static void AimWeapons(WeaponStation station, Turret turret, PersistentID target)
        {
            UnitRegistry.TryGetUnit(target, out Unit unit);
            foreach (Weapon weapon in station.Weapons)
            {
                if (weapon != null && TurretOf(station, weapon) == turret)
                    weapon.SetTarget(unit);
            }
        }

        private static Gunner? GunnerOf(uint player) => crewed.Values.FirstOrDefault(g => g.Player == player);

        public static Turret? GunOf(uint player) => GunnerOf(player)?.Mount.Turret;

        /// <summary>
        /// Whether the part this player's gun is on has broken off. The turret lives on with it. One that isn't there at all
        /// was replaced by a rearm, and the new one is found within moments.
        /// </summary>
        public static bool BrokenOff(uint player)
        {
            if (!(GunnerOf(player) is Gunner gunner) || gunner.Mount.Turret == null)
                return false;
            List<Weapon> guns = gunner.Mount.Station.Weapons
                .Where(weapon => weapon != null && TurretOf(gunner.Mount.Station, weapon) == gunner.Mount.Turret).ToList();
            return guns.Count > 0 && guns.All(weapon => !weapon.IsAttached());
        }

        /// <summary>The station this player's turret belongs to, or null.</summary>
        public static WeaponStation? StationOf(uint player) => GunnerOf(player)?.Mount.Station;

        /// <summary>Where the gunner looks and whether their trigger is held.</summary>
        public static void Steer(uint player, Vector3 aim, bool firing)
        {
            Gunner? gunner = GunnerOf(player);
            if (gunner == null)
                return;
            if (firing)
                gunner.LastHeld = Time.unscaledTime;
            if (aim != Vector3.zero && gunner.Mount.Turret != null)
            {
                gunner.Aim = aim;
                gunner.Mount.Turret.SetVector(aim);
            }
        }

        /// <summary>News of a gunner's trigger, for a PC that fires for them. See GunTrigger.Press.</summary>
        public static void Press(uint player, bool fires, int shots) => GunnerOf(player)?.Trigger.Press(fires, shots, Time.unscaledTime);

        /// <summary>The unit the gunner's turret tracks, or 0 to follow where they look.</summary>
        public static void Target(uint player, uint unit)
        {
            Gunner? gunner = GunnerOf(player);
            if (gunner == null || gunner.Target == unit || gunner.Mount.Turret == null)
                return;
            gunner.Target = unit;
            Aim(gunner.Mount.Turret, gunner, new PersistentID { Id = unit });
        }

        /// <summary>Fires for gunners where this PC does that. Every frame, like the pilot's own trigger.</summary>
        public static void Fire()
        {
            foreach (Gunner gunner in crewed.Values)
            {
                Aircraft aircraft = gunner.Aircraft;
                WeaponStation station = gunner.Mount.Station;
                if (aircraft == null || gunner.Mount.Turret == null || !CrewGuns.FiresHere(aircraft, station, gunner.Player)
                    || !CrewGuns.WantsFire(gunner.Gun) || aircraft.disabled || aircraft.cockpit.IsDetached()
                    || station.SalvoInProgress || !station.Ready())
                    continue;
                CrewRules.TryGetUnit(gunner.Target ?? 0, out Unit target);
                shooting = gunner;
                try
                {
                    station.Fire(aircraft, target);
                }
                finally
                {
                    shooting = null;
                }
            }
        }

        /// <summary>Whether crew hold every turret of the station, so there's nothing in it for the pilot.</summary>
        public static bool AllHeld(WeaponStation station) =>
            crewed.Count > 0 && station.HasTurret() && station.Turrets.All(t => t != null && crewed.ContainsKey(t));

        private static bool HasCrewed(WeaponStation station) =>
            crewed.Count > 0 && station.HasTurret() && station.Turrets.Any(t => t != null && crewed.ContainsKey(t));

        public static Turret? TurretOf(WeaponStation station, Weapon weapon)
        {
            if (station.Turrets.Count == 1)
                return station.Turrets[0];
            Turret parent = weapon.GetComponentInParent<Turret>();
            return parent != null ? parent : station.Turrets.FirstOrDefault(t => t != null && t.GetWeapon() == weapon);
        }

        /// <summary>The gunner of the turret this gun is on. Null for any other gun.</summary>
        public static CrewGuns.Held? HolderOf(Aircraft aircraft, Gun gun)
        {
            foreach (KeyValuePair<Turret, Gunner> entry in crewed)
            {
                WeaponStation station = entry.Value.Mount.Station;
                if (entry.Value.Aircraft == aircraft && station.Weapons.Contains(gun) && TurretOf(station, gun) == entry.Key)
                    return entry.Value.Gun;
            }
            return null;
        }

        /// <summary>
        /// The weapons a shot may use, or null for all of them. The game fires a station's guns together, so a station
        /// with a gunner is split: the gunner's shot uses their turret, anyone else's uses what no gunner holds.
        /// </summary>
        private static List<Weapon>? WeaponsForShot(WeaponStation station)
        {
            if (!HasCrewed(station))
                return null;
            return station.Weapons.Where(weapon =>
            {
                Turret? turret = TurretOf(station, weapon);
                return shooting != null
                    ? turret == shooting.Mount.Turret
                    : turret == null || !crewed.ContainsKey(turret);
            }).ToList();
        }

        /// <summary>
        /// The same for shots made on another PC. All the game says is that the station fires, so this goes by which
        /// gunners held their trigger, plus free turrets that are firing by themselves. Guns that this PC fires from their
        /// trigger have done so already. Guess is true when nobody is known to shoot, and then all of them do.
        /// </summary>
        private static List<Weapon>? WeaponsForRemoteShot(WeaponStation station, out bool guess)
        {
            guess = false;
            if (!HasCrewed(station))
                return CrewPilot.FiresHere(station) ? new List<Weapon>() : null;
            bool FiresHere(Turret? turret) => turret != null && crewed.TryGetValue(turret, out Gunner g) && g.Aircraft != null
                && CrewGuns.FiresHere(g.Aircraft, station, g.Player);
            List<Weapon> reported = station.Weapons.Where(weapon => !FiresHere(TurretOf(station, weapon))).ToList();
            bool anyGunner = station.Turrets.Any(t => t != null && crewed.TryGetValue(t, out Gunner g) && g.MayBeShooting);
            List<Weapon> firing = reported.Where(weapon =>
            {
                Turret? turret = TurretOf(station, weapon);
                if (turret != null && crewed.TryGetValue(turret, out Gunner gunner))
                    return gunner.MayBeShooting;
                // Without a gunner it must be the pilot, with everything gunners don't hold.
                return !anyGunner || (turret != null && turret.GetTarget() != null && turret.IsOnTarget());
            }).ToList();
            guess = firing.Count == 0 && !anyGunner;
            return guess ? reported : firing;
        }

        /// <summary>The host keeps track of who fires, for who gets paid for a kill.</summary>
        private static void NoteShot(WeaponStation station, List<Weapon>? used)
        {
            if (!(station.OwnerUnit is Aircraft aircraft) || !aircraft.IsServer)
                return;
            bool split = HasCrewed(station);
            foreach (Weapon weapon in used ?? station.Weapons)
            {
                if (weapon == null)
                    continue;
                Turret? turret = split ? TurretOf(station, weapon) : null;
                CrewScore.Shot(aircraft, weapon.info, turret != null && crewed.TryGetValue(turret, out Gunner gunner) ? gunner.Player
                    : CrewScore.ShooterOf(aircraft, station));
            }
        }

        [HarmonyPatch(typeof(Turret), nameof(Turret.SetManual))]
        private static class StayManual
        {
            private static void Prefix(Turret __instance, ref bool enabled) => enabled |= crewed.ContainsKey(__instance);
        }

        /// <summary>The game points manual turrets where the pilot looks, and sends the pilot's aim to everyone.</summary>
        [HarmonyPatch(typeof(Turret), nameof(Turret.SetVector))]
        private static class FollowGunner
        {
            private static void Prefix(Turret __instance, ref Vector3 vector)
            {
                if (crewed.TryGetValue(__instance, out Gunner gunner) && gunner.Aim != Vector3.zero)
                    vector = gunner.Aim;
            }
        }

        /// <summary>
        /// The game sends one aim for the whole station. The gunner's reaches everyone through the mod, so
        /// when the pilot still has a turret in it, the game's message is for that one.
        /// </summary>
        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SetTurretVector))]
        private static class SendPilotsAim
        {
            private static void Prefix(Aircraft __instance, byte weaponStationIndex, ref Vector3 direction)
            {
                WeaponStation station = __instance.weaponStations[weaponStationIndex];
                if (HasCrewed(station) && !AllHeld(station))
                    direction = SceneSingleton<CameraStateManager>.i.transform.forward;
            }
        }

        /// <summary>The pilot's target list goes to a whole station at once, including turrets a gunner holds.</summary>
        [HarmonyPatch(typeof(Turret), nameof(Turret.SetTarget))]
        private static class KeepGunnersTarget
        {
            private static void Prefix(Turret __instance, ref PersistentID id)
            {
                if (crewed.TryGetValue(__instance, out Gunner gunner) && gunner.Target.HasValue)
                    id = new PersistentID { Id = gunner.Target.Value };
            }
        }

        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.SetStationTargets))]
        private static class KeepGunsTarget
        {
            private static void Postfix(WeaponStation __instance)
            {
                if (!HasCrewed(__instance))
                    return;
                foreach (Turret turret in __instance.Turrets)
                {
                    if (turret != null && crewed.TryGetValue(turret, out Gunner gunner))
                        AimWeapons(__instance, turret, new PersistentID { Id = gunner.Target ?? 0 });
                }
            }
        }

        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.Fire))]
        private static class SplitShot
        {
            private static bool Prefix(WeaponStation __instance, out (List<Weapon>? Weapons, int FullAmmo) __state)
            {
                __state = default;
                if (CrewPilot.JammerTaken(__instance) || CrewPilot.WeaponTaken(__instance))
                    return false;
                List<Weapon>? allowed = WeaponsForShot(__instance);
                if (allowed != null && allowed.Count == 0)
                    return false;
                NoteShot(__instance, allowed);
                if (allowed == null)
                    return true;
                __state = (__instance.Weapons, __instance.FullAmmo);
                __instance.Weapons = allowed;
                // The game compares what's left in these guns with this to ask for a rearm.
                __instance.FullAmmo = allowed.Sum(weapon => weapon.GetFullAmmo());
                return true;
            }

            private static void Finalizer(WeaponStation __instance, (List<Weapon>? Weapons, int FullAmmo) __state)
            {
                if (__state.Weapons == null)
                    return;
                __instance.Weapons = __state.Weapons;
                __instance.FullAmmo = __state.FullAmmo;
            }
        }

        [HarmonyPatch]
        private static class SplitRemoteShot
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(WeaponStation), nameof(WeaponStation.RemoteFireAuto));
                yield return AccessTools.Method(typeof(WeaponStation), nameof(WeaponStation.RemoteFireSingle));
            }

            private static bool Prefix(WeaponStation __instance, out List<Weapon>? __state)
            {
                __state = null;
                List<Weapon>? allowed = WeaponsForRemoteShot(__instance, out bool guess);
                if (!guess)
                    NoteShot(__instance, allowed);
                if (allowed == null)
                    return true;
                // With nothing to fire the game would still ask for ammunition.
                if (allowed.Count == 0)
                    return false;
                __state = __instance.Weapons;
                __instance.Weapons = allowed;
                return true;
            }

            private static void Finalizer(WeaponStation __instance, List<Weapon>? __state)
            {
                if (__state != null)
                    __instance.Weapons = __state;
            }
        }
    }
}
