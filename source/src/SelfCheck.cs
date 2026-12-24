using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Puts each of the mod's hooks into the game on its own, so one the game no longer has doesn't stop the rest, and keeps
    /// a list of the parts that didn't go in, for the crew window.
    /// </summary>
    internal static class SelfCheck
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            [nameof(BackScreens)] = "Medusa back screens",
            [nameof(TerrainMap)] = "terrain on the cockpit map",
            [nameof(BoxSelect)] = "box target selection",
            [nameof(ClickShield)] = "clicks on the crew window",
            [nameof(CrewBodies)] = "crew bodies in seats",
            [nameof(CrewDrones)] = "Hammerhead drops",
            [nameof(CrewExit)] = "crew getting out",
            [nameof(CrewDoors)] = "doors on bail-out",
            [nameof(HandsOnControls)] = "hands on the stick and throttle",
            [nameof(CrewFlight)] = "copilot flying",
            [nameof(CrewGuns)] = "crew guns",
            [nameof(CrewLaunches)] = "crew missiles and bombs",
            [nameof(CrewMates)] = "crew locks and weapons",
            [nameof(CrewNetworkHooks)] = "crew networking",
            [nameof(CrewPilot)] = "systems in crew hands",
            [nameof(CrewPower)] = "crew screens power-up",
            [nameof(CrewScore)] = "gunner kill credit",
            [nameof(CrewScreens)] = "crew HUD and screens",
            [nameof(CrewTakeover)] = "taking over as pilot",
            [nameof(CrewTurrets)] = "crew turrets",
            [nameof(CrewView)] = "crew seat views",
            ["StayAboard"] = "crew seat views",
            ["NoSpectatorInfo"] = "crew seat views",
            ["CrewSeatCamera"] = "crew seat views",
            ["CrewTargetCamera"] = "crew seat views",
            ["CrewNozzles"] = "copilot flying",
            [nameof(GoneCanopy)] = "ejecting after a takeover",
            ["CrewNoRattle"] = "crew seat views",
            ["CrewStallSound"] = "crew seat views",
            [nameof(CrewWeaponDisplay)] = "crew weapon display",
            [nameof(CrewWheel)] = "crew hold menus",
            [nameof(CrewWindow)] = "crew window",
            [nameof(DroneBoot)] = "drone boot screen",
            [nameof(EjectView)] = "view after ejecting",
            [nameof(FlightPathMarker)] = "flight path marker",
            [nameof(ForwardHud)] = "flight instruments off for crew",
            [nameof(HandOverEase)] = "drone hand-over",
            [nameof(NotSpectating)] = "crew not taken for spectators",
            [nameof(OtherMods)] = "stepping back for other mods",
            [nameof(SeatLog)] = "seat list in the log",
            [nameof(TargetOffers)] = "handing targets over",
        };

        private static readonly List<string> broken = new List<string>();
        private static Type? patching;

        /// <summary>Parts that won't work, by name. Empty when everything went in.</summary>
        public static IReadOnlyList<string> Broken => broken;

        /// <summary>What Harmony's PatchAll does, one class at a time.</summary>
        public static void PatchAll(Harmony harmony, Assembly assembly)
        {
            int done = 0;
            foreach (Type type in AccessTools.GetTypesFromAssembly(assembly))
            {
                patching = type;
                try
                {
                    if (harmony.CreateClassProcessor(type).Patch()?.Count > 0)
                        done++;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"{type.FullName} didn't go into the game: {e.GetBaseException().Message}");
                    Fail(type);
                }
            }
            patching = null;
            // The mod's handles on the game's private fields and methods are made the first time each class is used, which
            // would otherwise be in play.
            foreach (Type type in AccessTools.GetTypesFromAssembly(assembly).Where(t => !t.IsGenericTypeDefinition))
            {
                try
                {
                    RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"{type.FullName} can't find what it needs in the game: {e.GetBaseException().Message}");
                    Fail(type);
                }
            }
            if (broken.Count == 0)
                Plugin.Log.LogInfo($"Self check: all {done} hooks are in.");
            else
                Plugin.Log.LogError($"Self check: these won't work: {string.Join(", ", broken)}.");
        }

        /// <summary>
        /// For a part that finds the game isn't as it expects. Without a type, the one being hooked in, or else the first of the
        /// mod's own that called this: another mod can have the game's code changed again later.
        /// </summary>
        public static void Fail(Type? part = null)
        {
            Type? type = part ?? patching ?? new StackTrace().GetFrames()?.Select(f => f.GetMethod()?.DeclaringType)
                .FirstOrDefault(t => t != null && t.Assembly == typeof(SelfCheck).Assembly && t != typeof(SelfCheck) && t != typeof(Calls));
            while (type?.DeclaringType != null)
                type = type.DeclaringType;
            string name = type == null ? "unknown part" : Names.TryGetValue(type.Name, out string plain) ? plain : type.Name;
            if (!broken.Contains(name))
                broken.Add(name);
        }
    }
}
