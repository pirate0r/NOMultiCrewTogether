using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Aircraft without ejection seats: the door someone bails out through comes off, on every PC with the mod. The game only
    /// takes them all off at once, when everyone goes; that stays as it is. The game doesn't say which door is whose, so it's
    /// the one nearest their seat. One that's gone already stays gone, and nothing else comes off.
    /// </summary>
    internal static class CrewDoors
    {
        private static readonly AccessTools.FieldRef<Aircraft, Canopy[]> Doors = GameMembers.Canopies();
        private static readonly AccessTools.FieldRef<Canopy, bool> Gone = AccessTools.FieldRefAccess<Canopy, bool>("firing");

        /// <summary>Host: someone in this seat bails out.</summary>
        public static void Open(Aircraft aircraft, int seat)
        {
            if (aircraft == null || CrewExit.How(aircraft) != Exit.Door || seat < 0 || seat >= aircraft.pilots.Length)
                return;
            Canopy[] doors = Doors(aircraft) ?? new Canopy[0];
            Vector3 at = CrewTakeover.OriginalBody(aircraft, seat).transform.position;
            int nearest = Enumerable.Range(0, doors.Length).Where(i => doors[i] != null)
                .OrderBy(i => (doors[i].transform.position - at).sqrMagnitude).DefaultIfEmpty(-1).First();
            if (nearest < 0 || nearest > byte.MaxValue || Gone(doors[nearest]))
                return;
            var door = new CrewDoor { AircraftId = aircraft.persistentID.Id, Door = (byte)nearest };
            Apply(door);
            CrewHost.Tell(door);
        }

        public static void Apply(CrewDoor door)
        {
            if (!CrewRules.TryGetAircraft(door.AircraftId, out Aircraft aircraft) || aircraft == null)
                return;
            Canopy[] doors = Doors(aircraft) ?? new Canopy[0];
            if (door.Door < doors.Length && doors[door.Door] != null && !Gone(doors[door.Door]))
                doors[door.Door].Eject();
        }
    }
}
