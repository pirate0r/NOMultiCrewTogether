using System;
using System.Linq;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>What the crew window shows to a player without an aircraft: invites, and aircraft they could ask to join.</summary>
    internal static class JoinList
    {
        private const float RefreshSeconds = 1f;

        /// <summary>The host's last answer, or null before the first one.</summary>
        private static CrewJoinable? joinable;
        private static float nextRefresh;

        public static void Show(CrewJoinable answer) => joinable = answer;

        public static void Opened()
        {
            joinable = null;
            nextRefresh = 0f;
        }

        /// <summary>Every frame while it's open. Only the host knows who has the mod and which seats are free.</summary>
        public static void Refresh()
        {
            if (Time.unscaledTime < nextRefresh)
                return;
            nextRefresh = Time.unscaledTime + RefreshSeconds;
            CrewClient.Send(CrewAction.ListAircraft);
        }

        public static void Contents()
        {
            foreach (uint id in CrewClient.Invites)
            {
                if (!(CrewHud.InviteText(id) is string invite))
                    continue;
                GUILayout.BeginHorizontal();
                GUILayout.Label(invite);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Accept", GUILayout.Width(58f)))
                    CrewClient.Send(CrewAction.AcceptInvite, id);
                if (GUILayout.Button("Decline", GUILayout.Width(58f)))
                    CrewClient.Send(CrewAction.DeclineInvite, id);
                GUILayout.EndHorizontal();
            }

            if (CrewClient.Waiting)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Waiting for the pilot to answer");
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Cancel", GUILayout.Width(58f)))
                    CrewClient.Send(CrewAction.Leave);
                GUILayout.EndHorizontal();
            }

            GUILayout.Label("Aircraft you can ask to join", CrewLook.Heading);
            bool any = false;
            uint[] ids = joinable?.Aircraft ?? Array.Empty<uint>();
            uint[] seats = joinable?.FreeSeats ?? Array.Empty<uint>();
            for (int i = 0; i < Math.Min(ids.Length, seats.Length); i++)
            {
                if (!CrewRules.TryGetAircraft(ids[i], out Aircraft aircraft))
                    continue;
                bool ai = aircraft.Player == null;
                any = true;
                GUILayout.BeginHorizontal();
                GUILayout.Label(ai ? "AI" : CrewHud.NameOf(aircraft.Player!.NetId), GUILayout.Width(92f));
                GUILayout.Label(aircraft.definition.unitName, GUILayout.Width(92f));
                GUILayout.Label(Airfield(aircraft), GUILayout.Width(80f));
                GUILayout.Label($"{seats[i]} free");
                GUILayout.FlexibleSpace();
                if (!CrewClient.Waiting && GUILayout.Button(ai ? "Join" : "Ask to join", GUILayout.Width(74f)))
                    CrewClient.Send(CrewAction.Join, ids[i]);
                GUILayout.EndHorizontal();
            }
            if (joinable.HasValue && !any)
                GUILayout.Label("No aircraft to join right now.");
        }

        private static string Airfield(Aircraft aircraft) =>
            aircraft.NetworkHQ != null && aircraft.NetworkHQ.AnyNearAirbase(aircraft.transform.position, out Airbase airbase)
                ? airbase.SavedAirbase.DisplayName
                : "";
    }
}
