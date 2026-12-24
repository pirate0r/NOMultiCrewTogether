using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Writes the game's own seat data to the BepInEx log once its unit list has loaded.
    /// Read-only: changes nothing in the game.
    /// </summary>
    [HarmonyPatch(typeof(Encyclopedia), "AfterLoad", new Type[0])]
    internal static class SeatLog
    {
        private static void Postfix(Encyclopedia __instance)
        {
            // An exception here would break the game's own loading, so it is logged instead.
            try
            {
                foreach (AircraftDefinition definition in __instance.aircraft)
                {
                    if (definition == null || definition.unitPrefab == null)
                        continue;

                    Aircraft aircraft = definition.unitPrefab.GetComponent<Aircraft>();
                    if (aircraft == null || aircraft.pilots == null)
                        continue;

                    Plugin.Log.LogInfo($"Seats: {aircraft.pilots.Length}  {definition.unitName} [{definition.jsonKey}]");
                    if (aircraft.pilots.Length > 1)
                        LogCrewLayout(aircraft);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Seat log failed: {e}");
            }
        }

        /// <summary>What the host finds on an aircraft that gets a crew, or that was fitted with other turrets.</summary>
        public static void LogTurrets(Aircraft aircraft) => CrewScreens.Try("turret log", () =>
        {
            string[] turrets = CrewRules.TurretKinds(aircraft)
                .Select((kind, i) => $"{CrewRules.TurretName(aircraft, i)} ({kind}{(CrewRules.TurretUsable(aircraft, i) ? "" : ", broken")})").ToArray();
            string[] fitted = aircraft.weaponManager.hardpointSets.Where(set => set.mount.WeaponMount != null)
                .Select(set => $"{set.name}: {set.mount.WeaponMount.mountName}{(set.mount.WeaponMount.turret ? " (turret)" : "")}").ToArray();
            string[] bays = aircraft.weaponStations.Where(station => station.Weapons.Count > 0 && station.Weapons.All(weapon => weapon is MountedUnit mount && mount.definition is AircraftDefinition))
                .Select(station => $"station {station.Number} {station.WeaponInfo?.weaponName}: {station.Weapons.Count}, fire interval {station.WeaponInfo?.fireInterval:0.##}").ToArray();
            Plugin.Log.LogInfo($"{aircraft.definition.unitName} turrets: {(turrets.Length == 0 ? "none" : string.Join(", ", turrets))}. Fitted: {string.Join(", ", fitted)}"
                + (bays.Length > 0 ? $". Aircraft in bays: {string.Join(", ", bays)}" : ""));
        });

        private static void LogCrewLayout(Aircraft aircraft)
        {
            Transform root = aircraft.transform;
            bool capsule = aircraft.GetComponentInChildren<EscapeCapsule>(true) != null;
            Plugin.Log.LogInfo($"    escape capsule: {capsule}");

            for (int i = 0; i < aircraft.pilots.Length; i++)
            {
                Pilot pilot = aircraft.pilots[i];
                if (pilot == null)
                {
                    Plugin.Log.LogInfo($"    seat {i}: empty entry");
                    continue;
                }

                Vector3 position = root.InverseTransformPoint(pilot.transform.position);
                bool model = pilot.GetComponentInChildren<SkinnedMeshRenderer>(true) != null;
                Plugin.Log.LogInfo($"    seat {i}: {pilot.name} at {position:F2}, ejection seat {pilot.HasEjectionSeat()}, model {model}");
            }

            if (aircraft.weaponManager == null || aircraft.weaponManager.hardpointSets == null)
                return;

            foreach (HardpointSet set in aircraft.weaponManager.hardpointSets)
            {
                int builtIn = set.hardpoints.Sum(h => h.BuiltInTurrets?.Length ?? 0);
                string[] turretMounts = set.weaponOptions.Where(w => w != null && w.turret).Select(w => w.mountName).ToArray();
                if (builtIn > 0 || turretMounts.Length > 0)
                    Plugin.Log.LogInfo($"    turrets on '{set.name}': {builtIn} built in, options: {string.Join(", ", turretMounts)}");
            }
        }
    }
}
