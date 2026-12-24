using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Hammerheads, on the PC of the player who flies one.</summary>
    internal static partial class CrewDrones
    {
        /// <summary>The host says this player flies it.</summary>
        public static void Flying(uint drone) => mine = drone;

        /// <summary>It was handed back, so there's nothing left to clean up.</summary>
        public static void HandedBack(Aircraft drone)
        {
            if (mine == drone.persistentID.Id)
                mine = 0;
        }

        /// <summary>The host says this player flies none any more. One that was shot down still has their screens.</summary>
        public static void Over()
        {
            uint id = mine;
            mine = 0;
            if (id == 0)
                return;
            lost = id;
            CrewView.ClearHurt();
            if (!CrewRules.TryGetAircraft(id, out Aircraft wreck) || !GameManager.GetLocalPlayer(out Player me))
                return;
            Pilot body = wreck.pilots[Crew.PilotSeat];
            if (body.currentState == body.playerState)
                body.SwitchState(null);
            CrewScreens.LeaveAsPilot(wreck);
            if (me.Aircraft == wreck)
                Unlink(me);
        }

        /// <summary>This player flies it from a seat they can go back to.</summary>
        private static bool IsMine(Aircraft? aircraft) =>
            mine != 0 && aircraft != null && aircraft.persistentID.Id == mine && GameManager.GetLocalPlayer(out Player me) && CrewClient.Crew?.IsCrew(me.NetId) == true;

        /// <summary>Nobody sits in it, so ejecting gives it back to the AI.</summary>
        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.StartEjectionSequence))]
        private static class NobodyInside
        {
            private static bool Prefix(Aircraft __instance)
            {
                // Just destroyed, and they're about to be back in their seat.
                if (__instance.disabled)
                    return !IsMine(__instance);
                if (__instance.IsServer)
                {
                    if (__instance.Player != null)
                        CrewScreens.Try("landing", () => PayLanding(__instance));
                    return !GiveBack(__instance);
                }
                if (!IsMine(__instance))
                    return true;
                CrewClient.Send(CrewAction.LeaveDrone);
                return false;
            }
        }

        /// <summary>Losing one isn't dying: the player goes back to their seat, not to the map.</summary>
        [HarmonyPatch(typeof(Player), nameof(Player.ShowMap))]
        private static class NoMap
        {
            private static bool Prefix(Player __instance) => !IsMine(__instance.Aircraft);
        }

        /// <summary>In a mission without respawns the game ends it for a player who loses their aircraft.</summary>
        [HarmonyPatch(typeof(Pilot), nameof(Pilot.ApplyDamage))]
        private static class NotDead
        {
            private static void Prefix(Pilot __instance, out Mark.Scope __state) =>
                __state = losing.Begin(IsMine(__instance.aircraft) || (lost != 0 && __instance.aircraft != null && __instance.aircraft.persistentID.Id == lost));

            private static void Finalizer(Mark.Scope __state) => __state.Dispose();
        }

        [HarmonyPatch(typeof(GameManager), nameof(GameManager.FinishGame))]
        private static class NotOver
        {
            private static bool Prefix(GameResolution resolution) => !losing.On || resolution != GameResolution.Defeat;
        }

        [HarmonyPatch(typeof(MusicManager), nameof(MusicManager.CrossFadeMusic))]
        private static class NoDeathMusic
        {
            private static bool Prefix() => !losing.On;
        }
    }
}
