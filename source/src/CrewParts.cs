using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Finding things on an aircraft. With full physics the game takes every part off the aircraft and joins them with
    /// joints (AeroPart.CreateRB), so nothing on a part is under the aircraft any more. That is the case on the PC that
    /// flies it for a player, and on the host for an aircraft without a player near the host's camera. Parts that have
    /// broken off are left out, as they are when the parts are attached.
    /// </summary>
    internal static class CrewParts
    {
        public static IEnumerable<T> All<T>(Aircraft aircraft, bool inactive = true) where T : Component
        {
            IEnumerable<T> found = aircraft.GetComponentsInChildren<T>(inactive);
            if (aircraft.partLookup == null)
                return found;
            return found.Concat(Attached(aircraft).Where(p => p.transform.parent == null).SelectMany(p => p.GetComponentsInChildren<T>(inactive))).Distinct();
        }

        public static T? Find<T>(Aircraft aircraft, bool inactive = true) where T : Component => All<T>(aircraft, inactive).FirstOrDefault(c => c != null);

        /// <summary>The aircraft's own part of that name, not one of a weapon or aircraft it carries.</summary>
        public static UnitPart? Named(Aircraft aircraft, string name) =>
            aircraft.partLookup == null ? null : Attached(aircraft).FirstOrDefault(p => p.name == name);

        private static IEnumerable<UnitPart> Attached(Aircraft aircraft) =>
            aircraft.partLookup.Where(p => p != null && p.parentUnit == aircraft && !p.IsDetached());
    }
}
