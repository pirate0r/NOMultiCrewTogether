using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using UnityEngine;
using Object = UnityEngine.Object;

namespace NOMultiCrewTogether
{
    /// <summary>Crew screens: whose target list the aircraft has, the crew member's own while their HUD and screens are drawn and the pilot's for everything else.</summary>
    internal static partial class CrewScreens
    {
        /// <summary>The crew member's own targets, newest first.</summary>
        public static IEnumerable<uint> Targets() =>
            crewTargets.Where(unit => unit != null && !unit.disabled).Select(unit => unit.persistentID.Id);

        public static void SendTargets()
        {
            if (aircraft == null || !GameManager.GetLocalPlayer(out Player me))
                return;
            uint[] units = Targets().ToArray();
            CrewTurrets.Target(me.NetId, units.FirstOrDefault());
            CrewClient.Send(new CrewTargets { Station = (byte)(station == null ? 0 : station.Number + 1), Units = units });
        }

        /// <summary>The pilot's own targets, newest first, also while the aircraft has this crew member's in their place.</summary>
        public static List<Unit> PilotTargets(Aircraft of) =>
            IsCrewed(of) && TargetListOf(of.weaponManager) == crewTargets ? pilotTargets : TargetListOf(of.weaponManager);

        public static void ShowContacts(uint[] units)
        {
            TargetDetector? scanner = aircraft != null ? CrewRules.Scanner(aircraft) : null;
            if (scanner == null)
                return;
            scanner.detectedTargets.Clear();
            foreach (uint id in units)
            {
                if (CrewRules.TryGetUnit(id, out Unit unit))
                    scanner.detectedTargets.Add(unit);
            }
            // Turrets listen as well, but choosing their targets is the host's job.
            foreach (Delegate handler in (OnScan.GetValue(scanner) as Action)?.GetInvocationList() ?? Array.Empty<Delegate>())
            {
                if (!(handler.Target is Turret))
                    ((Action)handler)();
            }
        }

        /// <summary>Puts the pilot's list back while the game deals with the pilot's targets. False if it already is.</summary>
        private static bool UsePilotTargets(Aircraft of)
        {
            if (!IsCrewed(of) || TargetListOf(of.weaponManager) != crewTargets)
                return false;
            TargetListOf(of.weaponManager) = pilotTargets;
            return true;
        }

        private static void UseCrewTargets(Aircraft of, bool swapped)
        {
            if (swapped && IsCrewed(of))
                TargetListOf(of.weaponManager) = crewTargets;
        }

        [HarmonyPatch]
        private static class PilotTargetsArrive
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(WeaponManager), nameof(WeaponManager.SetTargetList));
                yield return AccessTools.Method(typeof(WeaponManager), nameof(WeaponManager.SetActiveStation));
            }

            private static void Prefix(Aircraft ___aircraft, out bool __state) => __state = UsePilotTargets(___aircraft);

            private static void Finalizer(Aircraft ___aircraft, bool __state) => UseCrewTargets(___aircraft, __state);
        }

        /// <summary>
        /// The same while the game's AI pilot thinks. On the host it writes its targets straight into the aircraft's list
        /// (ClearTargetList, AddTargetList and the list itself for bombing), which is the crew member's while they are
        /// aboard. Its target then showed as the crew member's lock, came back after they cleared it, and its own clear
        /// wiped what they had picked.
        /// </summary>
        [HarmonyPatch]
        private static class AiPilotTargets
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Pilot), "Update");
                // The game's Pilot has no FixedUpdate: its AI's physics step runs from here (currentState.FixedUpdateState).
                yield return AccessTools.Method(typeof(Pilot), nameof(Pilot.Pilot_OnAeroInputsApplied));
                // The AI changes target from the pilot's timed checks, which the game runs on their own, outside the two
                // above.
                foreach (string check in new[] { "SlowCheck_1s", "SlowCheck_2s", "SlowCheck_5s", "SlowCheck_10s" })
                    yield return AccessTools.Method(typeof(Pilot), check);
            }

            private static void Prefix(Pilot __instance, out bool __state) =>
                __state = __instance.currentState != null && !(__instance.currentState is PilotPlayerState) && UsePilotTargets(__instance.aircraft);

            private static void Finalizer(Pilot __instance, bool __state) => UseCrewTargets(__instance.aircraft, __state);
        }

        /// <summary>
        /// Holding the select button only picks what the selected weapon can hurt. Crew without one pick for the pilot,
        /// so the pilot's weapon counts.
        /// </summary>
        [HarmonyPatch(typeof(CombatHUD), "TargetSelect")]
        private static class SelectForPilot
        {
            private static void Prefix(CombatHUD __instance, ref WeaponStation? ___currentWeaponStation, out bool __state)
            {
                __state = ___currentWeaponStation == null && IsCrewed(__instance.aircraft);
                if (__state)
                    ___currentWeaponStation = __instance.aircraft.weaponManager.currentWeaponStation;
            }

            private static void Finalizer(ref WeaponStation? ___currentWeaponStation, bool __state)
            {
                if (__state)
                    ___currentWeaponStation = null;
            }
        }

        /// <summary>The game would send a crew member's picks as the aircraft's own targets.</summary>
        [HarmonyPatch(typeof(WeaponManager), nameof(WeaponManager.TargetListChanged))]
        private static class CrewTargetsChanged
        {
            private static bool Prefix(WeaponManager __instance, Aircraft ___aircraft)
            {
                if (!IsCrewed(___aircraft) || TargetListOf(__instance) != crewTargets)
                    return true;
                SendTargets();
                return false;
            }
        }
    }
}
