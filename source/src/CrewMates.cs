using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// What everyone aboard has locked and which weapon they use. The game tells every PC the pilot's, also for someone
    /// flying a Hammerhead. The rest of the crew send theirs.
    /// </summary>
    internal static class CrewMates
    {
        private static readonly Dictionary<uint, CrewTargets> Mates = new Dictionary<uint, CrewTargets>();

        private static readonly AccessTools.FieldRef<LaserDesignator, List<Unit>> LaserTargets =
            AccessTools.FieldRefAccess<LaserDesignator, List<Unit>>("targetList");

        private static readonly AccessTools.FieldRef<Missile, MissileSeeker> Seeker = AccessTools.FieldRefAccess<Missile, MissileSeeker>("seeker");
        private static readonly AccessTools.FieldRef<MissileSeeker, Unit> SeekerTarget = AccessTools.FieldRefAccess<MissileSeeker, Unit>("targetUnit");

        /// <summary>Aircraft whose laser follows a list of ours instead of the pilot's.</summary>
        private static readonly HashSet<Aircraft> Guided = new HashSet<Aircraft>();

        public static void Clear() => Mates.Clear();

        public static void Set(CrewTargets targets) => Mates[targets.Player] = targets;

        /// <summary>A crew member's targets, newest first.</summary>
        public static List<Unit> UnitsOf(uint player)
        {
            if (!(CrewClient.Crew is Crew crew) || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                return new List<Unit>();
            IEnumerable<Unit> units;
            if (GameManager.GetLocalPlayer(out Player me) && me.NetId == player)
                units = OwnUnits();
            else if (crew.IsAway(player))
                units = CrewRules.TryGetAircraft(crew.DroneOf(player), out Aircraft drone) ? drone.weaponManager.GetTargetList() : new List<Unit>();
            else if (player == crew.Pilot)
                units = CrewScreens.PilotTargets(aircraft);
            else
                units = Mates.TryGetValue(player, out CrewTargets theirs) ? Find(theirs.Units) : Enumerable.Empty<Unit>();
            return units.Where(unit => unit != null && !unit.disabled).ToList();
        }

        /// <summary>This player's own, in whatever they look out of.</summary>
        public static IEnumerable<Unit> OwnUnits()
        {
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            return hud != null && hud.aircraft != null && hud.GetTargetList() is List<Unit> own ? own : Enumerable.Empty<Unit>();
        }

        private static IEnumerable<Unit> Find(uint[] ids)
        {
            foreach (uint id in ids)
            {
                if (CrewRules.TryGetUnit(id, out Unit unit))
                    yield return unit;
            }
        }

        /// <summary>The weapon a crew member has selected, or null.</summary>
        public static WeaponStation? StationOf(uint player, Crew crew, Aircraft aircraft)
        {
            if (crew.IsAway(player))
                return CrewRules.TryGetAircraft(crew.DroneOf(player), out Aircraft drone) ? drone.weaponManager.currentWeaponStation : null;
            if (player == crew.Pilot)
                return aircraft.weaponManager.currentWeaponStation;
            if (GameManager.GetLocalPlayer(out Player me) && me.NetId == player)
                return CrewScreens.ShownStation(aircraft.weaponManager);
            return Mates.TryGetValue(player, out CrewTargets theirs) && theirs.Station > 0 && theirs.Station <= aircraft.weaponStations.Count
                ? aircraft.weaponStations[theirs.Station - 1] : null;
        }

        /// <summary>
        /// Every frame. The game only lasers the pilot's targets, so a crew member's laser-guided weapon would have nothing to
        /// follow. Each PC works out by itself what's lasered, and the host's is what weapons go by.
        /// </summary>
        public static void Lase()
        {
            if (!CrewHost.Running && CrewClient.Crew == null && Guided.Count == 0)
                return;
            Aircraft[] before = Guided.ToArray();
            Guided.Clear();
            if (CrewHost.Running)
            {
                foreach (Crew crew in CrewHost.All)
                    Lase(crew, HostTargets);
            }
            else if (CrewClient.Crew is Crew own)
                Lase(own, UnitsOf);
            // Also for someone who has just left the crew, whose PC goes on working out that laser.
            foreach (Aircraft aircraft in before)
            {
                if (aircraft != null && !Guided.Contains(aircraft))
                    FollowPilot(aircraft);
            }
        }

        /// <summary>
        /// The same on a PC that fires for them, which may be the host's without its player being in the crew. So the host goes
        /// by what everyone sent it, also when it simulates the aircraft, as it does for the AI.
        /// </summary>
        public static List<Unit> TargetsOf(uint player, Aircraft aircraft) =>
            !aircraft.IsServer || (GameManager.GetLocalPlayer(out Player me) && me.NetId == player)
                ? UnitsOf(player)
                : HostTargets(player).Where(unit => unit != null && !unit.disabled).ToList();

        private static IEnumerable<Unit> HostTargets(uint player) => Find(CrewHost.TargetsOf(player) ?? new uint[0]);

        /// <summary>Host only. How many targets someone in this crew has locked.</summary>
        public static int LockedOnHost(Crew crew, Aircraft aircraft, uint player) =>
            (player == crew.Pilot ? CrewScreens.PilotTargets(aircraft) : HostTargets(player)).Count(unit => unit != null && !unit.disabled);

        /// <summary>The laser took hold of the old pilot's list when the aircraft appeared, and never looks for another.</summary>
        public static void FollowPilot(Aircraft aircraft)
        {
            LaserDesignator laser = aircraft.GetLaserDesignator();
            if (laser != null)
                LaserTargets(laser) = CrewScreens.PilotTargets(aircraft);
        }

        private static void Lase(Crew crew, System.Func<uint, IEnumerable<Unit>> targets)
        {
            // The game sees to it by itself while the pilot has every spot.
            if (crew.Adrift || crew.Laser.Counts.All(spots => spots.Key == crew.Pilot) || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                return;
            LaserDesignator laser = aircraft.GetLaserDesignator();
            if (laser == null)
                return;
            Guided.Add(aircraft);
            LaserTargets(laser) = Lit(crew, aircraft, crew.Laser.Counts, targets);
        }

        /// <summary>The targets that get a spot: as many of each person's as they have spots, newest first like the game.</summary>
        private static List<Unit> Lit(Crew crew, Aircraft aircraft, IReadOnlyDictionary<uint, int> spots, System.Func<uint, IEnumerable<Unit>> targets) =>
            crew.Members.Where(spots.ContainsKey)
                .SelectMany(id => (id == crew.Pilot ? CrewScreens.PilotTargets(aircraft) : targets(id)).Take(spots[id]))
                .Where(unit => unit != null).Distinct().ToList();

        /// <summary>
        /// Host only. Whether the missiles on their way keep the laser they follow if the spots were shared another way.
        /// Works for as long as nothing else has changed.
        /// </summary>
        public static System.Func<IReadOnlyDictionary<uint, int>, bool> KeepsLaser(Crew crew, Aircraft aircraft)
        {
            // Looked up once, and only when someone asks.
            List<Unit>? needed = null;
            return spots =>
            {
                needed ??= Lit(crew, aircraft, crew.Laser.Counts, HostTargets).Intersect(Followed(aircraft)).ToList();
                return needed.Count == 0 || !needed.Except(Lit(crew, aircraft, spots, HostTargets)).Any();
            };
        }

        /// <summary>
        /// The cockpit's laser light. Green when the player's own targets are lasered, or as many of them as they have spots for,
        /// not when somebody else's are.
        /// </summary>
        [HarmonyPatch(typeof(LaserDesignator), nameof(LaserDesignator.IsLasingTargetList))]
        private static class LightForOwnTargets
        {
            private static void Postfix(LaserDesignator __instance, Aircraft ___aircraft, ref bool __result)
            {
                if (!(CrewClient.Crew is Crew crew) || crew.Laser.Total == 0 || ___aircraft == null || crew.AircraftId != ___aircraft.persistentID.Id
                    || !crew.CrewMembers.Any() || !GameManager.GetLocalPlayer(out Player me) || !crew.Members.Contains(me.NetId))
                    return;
                List<Unit> own = OwnUnits().ToList();
                __result = own.Count(__instance.IsLased) >= System.Math.Min(own.Count, System.Math.Max(1, crew.Laser.Of(me.NetId)));
            }
        }

        /// <summary>What this aircraft's laser-guided missiles in the air are after.</summary>
        private static IEnumerable<Unit> Followed(Aircraft aircraft) =>
            UnitRegistry.allUnits.OfType<Missile>()
                .Where(missile => missile != null && !missile.disabled && missile.owner == aircraft && Seeker(missile) is LaserSeeker)
                .Select(missile => SeekerTarget(Seeker(missile))).Where(unit => unit != null && !unit.disabled);
    }
}
