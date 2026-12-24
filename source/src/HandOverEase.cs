using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.NetworkTransforms;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// A PC that flew an aircraft itself and now shows another PC's flying of it sees that a moment late, as the game shows
    /// every other player's aircraft. Switched at once, the aircraft jumps back by that much. Instead it eases there, as the
    /// game does for a pilot who bailed out. Until the game has the other PC's positions to show, it flies on as it was.
    /// Only for the Hammerheads crew fly.
    /// </summary>
    internal static class HandOverEase
    {
        private sealed class Easing
        {
            /// <summary>The newest position the game had when this PC stopped, from before, or null before the first look.</summary>
            public double? Before;
            public bool Moving;
            public Vector3 Offset;
            public float Since;
        }

        private static readonly Dictionary<Aircraft, Easing> Easings = new Dictionary<Aircraft, Easing>();

        public static void Clear() => Easings.Clear();

        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SetLocalSim))]
        private static class Stops
        {
            private static void Prefix(Aircraft __instance, bool localSim)
            {
                if (__instance.LocalSim && !localSim && IsDrone(__instance))
                    Easings[__instance] = new Easing();
                else if (localSim)
                    Easings.Remove(__instance);
            }
        }

        private static bool IsDrone(Aircraft aircraft) =>
            CrewDrones.IsDrone(aircraft) || (CrewClient.Crew is Crew crew && crew.Drones.Any(d => d.Unit == aircraft.persistentID.Id));

        /// <summary>The game shows the first new position only once its time comes. Until then, it flies on here.</summary>
        [HarmonyPatch(typeof(AircraftNetworkTransform), nameof(AircraftNetworkTransform.VisualUpdate))]
        private static class Waits
        {
            private static bool Prefix(AircraftNetworkTransform __instance, ref VisualUpdateTime visualTime)
            {
                Aircraft aircraft = __instance.Aircraft;
                if (aircraft == null || aircraft.LocalSim || !Easings.TryGetValue(aircraft, out Easing easing) || easing.Moving)
                    return true;
                var buffer = __instance.SnapshotBuffer;
                if (easing.Before == null)
                    easing.Before = buffer.Count > 0 ? buffer.Get(buffer.Count - 1).Timestamp : double.MinValue;
                double shown = visualTime.interpolationTime - __instance.SyncInterval * 2.5f;
                for (int i = 0; i < buffer.Count; i++)
                {
                    if (buffer.Get(i).Timestamp > easing.Before.Value)
                        return shown > buffer.Get(i).Timestamp;
                }
                return false;
            }
        }

        [HarmonyPatch(typeof(AircraftNetworkTransform), "ApplySnapshot")]
        private static class Eases
        {
            private static bool Prefix(AircraftNetworkTransform __instance, ref NetworkTransformBase.ViewSnapshot snapshot)
            {
                Aircraft aircraft = __instance.Aircraft;
                if (aircraft == null || !Easings.TryGetValue(aircraft, out Easing easing))
                    return true;
                if (!easing.Moving)
                {
                    easing.Moving = true;
                    easing.Offset = aircraft.rb.position - snapshot.Position;
                    easing.Since = Time.time;
                }
                easing.Offset = DroneView.Ease(easing.Offset, easing.Since);
                if (easing.Offset == Vector3.zero)
                    Easings.Remove(aircraft);
                snapshot.Position += easing.Offset;
                return true;
            }
        }
    }
}
