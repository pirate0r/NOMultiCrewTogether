using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;

namespace NOMultiCrewTogether
{
    /// <summary>One turret on an aircraft. Turrets with the same gun share a weapon station.</summary>
    internal readonly struct TurretMount
    {
        public readonly WeaponStation Station;
        public readonly byte Index;
        public readonly Turret Turret;

        public TurretMount(WeaponStation station, byte index, Turret turret)
        {
            Station = station;
            Index = index;
            Turret = turret;
        }
    }

    /// <summary>Who may crew what. Used by the host to decide and by players to know when to show the prompt.</summary>
    internal static class CrewRules
    {
        /// <summary>In metres. The game calls an aircraft airborne above this, in Aircraft.CheckRadarAlt.</summary>
        private const float OnGroundHeight = 0.2f;

        public static bool TryGetAircraft(uint id, out Aircraft aircraft)
        {
            aircraft = null!;
            if (id != 0 && UnitRegistry.TryGetUnit(new PersistentID { Id = id }, out Unit unit) && unit is Aircraft found && found != null)
                aircraft = found;
            return aircraft != null;
        }

        public static bool HasCrewSeats(Aircraft aircraft) => aircraft.pilots != null && aircraft.pilots.Length > 1;

        public static bool IsInUse(Aircraft aircraft) => !aircraft.disabled && !aircraft.HasEjected();

        /// <summary>The pilot's player id, or 0 when no player is flying it.</summary>
        public static uint PilotOf(Aircraft aircraft) => aircraft.Player != null ? aircraft.Player.NetId : 0;

        /// <summary>
        /// Wheels on the ground, for the mod's own rules: joining, and getting out without ejecting. Not the game's
        /// Aircraft.IsLanded, which is under 5 m and slower than 2.5 m/s and so also a low hover: that one is asked only
        /// where the mod follows a decision the game makes by it (who its ejection takes, the capsule, the boot screen).
        /// </summary>
        public static bool OnGround(Aircraft aircraft) => aircraft.radarAlt <= OnGroundHeight;

        /// <summary>On the ground, taxiing included, inside one of their side's bases.</summary>
        public static bool AtAirfield(Aircraft aircraft) =>
            OnGround(aircraft)
            && aircraft.NetworkHQ != null
            && aircraft.NetworkHQ.AnyNearAirbase(aircraft.transform.position, out _);

        /// <summary>Same side, and not flying something else.</summary>
        public static bool CanBeCrew(Player player, Aircraft aircraft) =>
            player.HQ != null
            && player.HQ == aircraft.NetworkHQ
            && (player.Aircraft == null || player.Aircraft.disabled);

        /// <summary>
        /// A player has to be flying it, not the AI. Everything but the airfield rule, so a player can be
        /// told when that's the only thing missing.
        /// </summary>
        public static bool CanCrewOnceAtAirfield(Player player, Aircraft aircraft) =>
            HasCrewSeats(aircraft) && IsInUse(aircraft) && aircraft.Player != null && aircraft.Player != player && CanBeCrew(player, aircraft);

        public static bool SeatUsable(Aircraft aircraft, int seat)
        {
            Pilot occupant = aircraft.pilots[seat];
            return occupant != null && !occupant.dead && !occupant.ejected;
        }

        /// <summary>
        /// Whether someone can move into it. The aircraft can switch a seat off, as the AH-16N Little Owl does with its
        /// observer's while soldiers ride there. Whoever is in it already stays.
        /// </summary>
        public static bool SeatOffered(Aircraft aircraft, int seat) => SeatUsable(aircraft, seat) && SwitchedOn(aircraft.pilots[seat]);

        private static bool SwitchedOn(Pilot seat) => seat.gameObject.activeSelf;

        /// <summary>
        /// Whether someone can join into it at an airfield. A dead crew member makes room there: whoever takes the seat gets a
        /// fresh body, see CrewBodies.Set. An ejected one took the seat along. Not one the aircraft has switched off.
        /// </summary>
        public static bool SeatJoinable(Aircraft aircraft, int seat)
        {
            Pilot occupant = aircraft.pilots[seat];
            return occupant != null && !occupant.ejected && SwitchedOn(occupant);
        }

        /// <summary>The game's own name for the seat, such as "WSO", "Loadmaster" or "RearSeater1".</summary>
        public static string SeatName(Aircraft aircraft, int seat) =>
            CrewTakeover.OriginalBody(aircraft, seat) is Pilot body && body != null ? body.name : "";

        /// <summary>
        /// The seats that can be handed systems and weapons: every one but the pilot's.
        /// Flying the aircraft stays with the copilot seat (Crew.CanRun).
        /// </summary>
        public static bool[] SystemSeats(Aircraft aircraft) =>
            Enumerable.Range(0, aircraft.pilots.Length).Select(seat => seat > Crew.PilotSeat).ToArray();

        /// <summary>Every turret, in the order the game's own turret messages number them, so all PCs agree.</summary>
        public static List<TurretMount> Turrets(Aircraft aircraft)
        {
            var mounts = new List<TurretMount>();
            foreach (WeaponStation station in aircraft.weaponStations)
            {
                for (int i = 0; station.HasTurret() && i < station.Turrets.Count; i++)
                    mounts.Add(new TurretMount(station, (byte)i, station.Turrets[i]));
            }
            return mounts;
        }

        /// <summary>
        /// How each turret is worked: part of the aircraft, fitted to a hardpoint, or one to stand at. One that's gone
        /// is what it was before, so losing it doesn't look like other turrets were fitted.
        /// </summary>
        public static TurretKind[] TurretKinds(Aircraft aircraft, TurretKind[]? before = null)
        {
            var builtIn = new HashSet<Turret>(aircraft.weaponManager.hardpointSets.SelectMany(set => set.hardpoints)
                .SelectMany(hardpoint => hardpoint.BuiltInTurrets ?? Array.Empty<Turret>()));
            return Turrets(aircraft).Select((mount, i) => mount.Turret == null && i < before?.Length ? before[i] : IsManned(aircraft, mount.Turret) ? TurretKind.Manned
                : mount.Turret != null && builtIn.Contains(mount.Turret) ? TurretKind.BuiltIn : TurretKind.Fitted).ToArray();
        }

        private static readonly AccessTools.FieldRef<Turret, bool> TurretDisabled = AccessTools.FieldRefAccess<Turret, bool>("disabled");

        public static bool TurretUsable(Aircraft aircraft, int index)
        {
            List<TurretMount> mounts = Turrets(aircraft);
            return index < mounts.Count && mounts[index].Turret != null && !TurretDisabled(mounts[index].Turret);
        }

        /// <summary>The gun's name, with a side when there's more than one of it.</summary>
        public static string TurretName(Aircraft aircraft, int index)
        {
            List<TurretMount> mounts = Turrets(aircraft);
            if (index >= mounts.Count)
                return $"Turret {index + 1}";
            TurretMount mount = mounts[index];
            string name = mount.Station.WeaponInfo != null ? mount.Station.WeaponInfo.weaponName : $"Turret {index + 1}";
            if (mount.Station.Turrets.Count < 2 || mount.Turret == null)
                return name;
            float side = aircraft.transform.InverseTransformPoint(mount.Turret.transform.position).x;
            return $"{name}, {(side < 0f ? "left" : "right")}";
        }

        /// <summary>A gun someone stands behind, as opposed to one worked through a screen. Only the Ibis has them, on "Door guns".</summary>
        public static bool IsManned(Aircraft aircraft, int index) =>
            index >= 0 && IsManned(aircraft, Turrets(aircraft).ElementAtOrDefault(index).Turret);

        private static bool IsManned(Aircraft aircraft, Turret? gun)
        {
            return gun != null && aircraft.weaponManager.hardpointSets.Any(set => set.name.IndexOf("door", StringComparison.OrdinalIgnoreCase) >= 0
                && set.hardpoints.Any(hardpoint => hardpoint.transform != null && gun.transform.IsChildOf(hardpoint.transform)));
        }

        /// <summary>
        /// What each weapon station holds, for handing it to crew, or nothing for what can't be: turrets and jammers have
        /// their own way, and troops, hooks and take-off boosters aren't weapons. Cargo was left out too until 2026-12-24.
        /// The game keeps all cargo in one station and gives it the next hold's weapon after a drop, so cargo has one name
        /// here, and whoever was handed it keeps it.
        /// </summary>
        public static string[] WeaponNames(Aircraft aircraft) => aircraft.weaponStations.Select(station => !CanHandOver(station) ? "" : IsCargo(station) ? "cargo" : station.WeaponInfo.name).ToArray();

        /// <summary>See Crew.Fitted.</summary>
        public static string[] FittedNames(Aircraft aircraft) => Enumerable.Range(0, Crew.SystemCount).Select(i => (CrewSystem)i)
            .Select(system => IsFitted(aircraft, system) ? system.ToString() : "").Concat(WeaponNames(aircraft)).ToArray();

        public static bool CanHandOver(WeaponStation station) =>
            station.WeaponInfo is WeaponInfo info && info != null && !station.HasTurret() && !IsJammer(station)
            && (IsCargo(station) || (!station.Cargo && !info.cargo && !info.troops && !info.sling && !info.jato && !info.mountedUnit));

        /// <summary>Vehicles and containers that leave by the ramp.</summary>
        public static bool IsCargo(WeaponStation station) =>
            station.Cargo && station.Weapons.Count > 0 && station.Weapons.All(weapon => weapon is UnitCargo);

        /// <summary>The weapon stations with something laser-guided in them.</summary>
        public static uint[] Guided(Aircraft aircraft) =>
            Enumerable.Range(0, aircraft.weaponStations.Count).Where(i => IsGuided(aircraft.weaponStations[i])).Select(i => (uint)i).ToArray();

        public static bool IsGuided(WeaponStation? station) => station?.WeaponInfo is WeaponInfo info && info != null && info.laserGuided;

        /// <summary>How many targets the aircraft's laser can light up, 0 without one or when it's shot off.</summary>
        public static int LaserSpots(Aircraft aircraft) => aircraft.GetLaserDesignator() is LaserDesignator laser && laser != null ? laser.GetMaxTargets() : 0;

        /// <summary>Whether the aircraft has this system or weapon and the pilot can hand it over.</summary>
        public static bool IsFitted(Aircraft aircraft, CrewSystem system)
        {
            int station = Crew.StationOf(system);
            return system == CrewSystem.LaserSpot ? LaserSpots(aircraft) > 0
                : station >= 0 ? station < aircraft.weaponStations.Count && CanHandOver(aircraft.weaponStations[station])
                : system == CrewSystem.Countermeasures ? aircraft.countermeasureManager.StationCount > 0
                : system == CrewSystem.Radar ? aircraft.radar != null
                : system != CrewSystem.Jamming || aircraft.weaponStations.Any(IsJammer);
        }

        /// <summary>Everything on this aircraft the pilot can hand over, systems first.</summary>
        public static IEnumerable<CrewSystem> Fitted(Aircraft aircraft) =>
            Enumerable.Range(0, Crew.SystemCount + aircraft.weaponStations.Count).Select(i => (CrewSystem)i).Where(system => IsFitted(aircraft, system));

        public static bool IsJammer(WeaponStation station) => station.Weapons.Count > 0 && station.Weapons[0] is JammingPod;

        /// <summary>What the cockpit screen shows contacts from: the radar, or the optical scanner without one.</summary>
        public static TargetDetector? Scanner(Aircraft aircraft) =>
            aircraft.radar != null ? aircraft.radar : CrewParts.Find<TargetDetector>(aircraft, inactive: false);

        public static bool TryGetUnit(uint id, out Unit unit)
        {
            unit = null!;
            return id != 0 && UnitRegistry.TryGetUnit(new PersistentID { Id = id }, out unit) && unit != null && !unit.disabled;
        }

        /// <summary>Whether the aircraft's side knows of the unit, which is what the game lets its pilot pick from.</summary>
        public static bool KnownTo(Aircraft aircraft, Unit unit) =>
            aircraft.NetworkHQ != null
            && (unit.NetworkHQ == aircraft.NetworkHQ || aircraft.NetworkHQ.GetTrackingData(unit.persistentID) != null);

        /// <summary>The crew of an aircraft, as far as this PC knows: every crew on the host, otherwise only our own.</summary>
        public static Crew? CrewOf(Aircraft aircraft)
        {
            uint id = aircraft.persistentID.Id;
            return CrewHost.Find(id) ?? (CrewClient.Crew?.AircraftId == id ? CrewClient.Crew : null);
        }
    }
}
