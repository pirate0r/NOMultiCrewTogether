using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>The host: getting aboard. Joining, the AI's aircraft, invites and the pilot's yes.</summary>
    internal static partial class CrewHost
    {
        private static void Join(INetworkPlayer sender, Player player, uint aircraftId)
        {
            if (CrewRules.TryGetAircraft(aircraftId, out Aircraft flown) && flown.Player == null && CrewWith(player.NetId) == null)
            {
                BoardAi(sender, player, flown);
                return;
            }
            if (!CrewRules.TryGetAircraft(aircraftId, out Aircraft aircraft)
                || !CrewRules.CanCrewOnceAtAirfield(player, aircraft)
                || CrewWith(player.NetId) != null)
            {
                Notify(sender, CrewNotice.NotPossible);
                return;
            }
            if (!CrewRules.AtAirfield(aircraft))
            {
                Notify(sender, CrewNotice.NotAtAirfield);
                return;
            }
            if (!WithMod.Contains(aircraft.Player.Owner))
            {
                Notify(sender, !(aircraft.Player.Owner is INetworkPlayer owner) || !OtherVersion.TryGetValue(owner, out byte theirs) ? CrewNotice.PilotHasNoMod
                    : theirs < CrewSerializers.Protocol ? CrewNotice.PilotOlder : CrewNotice.PilotNewer);
                return;
            }

            Crew crew = CrewOf(aircraft);
            if (crew.Invited.Contains(player.NetId))
            {
                AcceptInvite(sender, player, aircraftId);
                return;
            }
            float wait = Wait(TurnedDownAt, player.NetId, crew.Pilot);
            if (wait > 0f)
            {
                Notify(sender, CrewNotice.AskedTooSoon, (ushort)Math.Ceiling(wait));
                return;
            }

            if (!crew.Request(player.NetId))
            {
                Notify(sender, CrewNotice.Full);
            }
            else
            {
                Notify(sender, CrewNotice.Asked);
                Broadcast(crew);
            }
        }

        /// <summary>
        /// With AI crew on, into an aircraft the AI flies, with nobody to ask. On the ground at a base, as
        /// joining any aircraft is.
        /// </summary>
        private static void BoardAi(INetworkPlayer sender, Player player, Aircraft aircraft)
        {
            if (!HasAiCrew(sender))
            {
                Notify(sender, CrewNotice.AiCrewOff);
                return;
            }
            if (!AiCrew.Joinable(player, aircraft))
            {
                Notify(sender, CrewNotice.NotPossible);
                return;
            }
            if (!AiCrew.RightPlace(aircraft))
            {
                Notify(sender, CrewNotice.NotAtAirfield);
                return;
            }
            Crew crew = CrewOf(aircraft);
            if (crew.FlownBy == Flown.NobodyYet && !crew.CrewMembers.Any())
            {
                crew.AiPilot = true;
                // Everyone got out, and with them went the crew that knew who handed it over.
                crew.AiOwner = AiCrew.OwnerOf(crew.AircraftId);
            }
            if (!crew.AiPilot)
            {
                Notify(sender, CrewNotice.NotPossible);
                return;
            }
            if (!crew.Board(player.NetId, SeatJoinable(aircraft), TurretUsable(aircraft)))
            {
                if (!crew.CrewMembers.Any())
                    Dissolve(crew);
                Notify(sender, CrewNotice.Full);
                return;
            }
            Plugin.Log.LogInfo($"{player.GetPlayerName()} joins the AI's {aircraft.unitName}.");
            Broadcast(crew);
            // They may have been invited, and that's answered now.
            ShareInvites();
        }

        private static void ListAircraft(INetworkPlayer sender, Player player)
        {
            (uint Id, uint Seats)[] open = UnitRegistry.allAircraft
                .Where(a => a != null && CanAsk(player.NetId, a)
                    && ((CrewRules.AtAirfield(a) && CrewRules.CanCrewOnceAtAirfield(player, a) && WithMod.Contains(a.Player.Owner))
                        || (HasAiCrew(sender) && AiCrew.Joinable(player, a) && AiCrew.RightPlace(a))))
                .Select(a => (a.persistentID.Id, (uint)FreeSeats(a)))
                .Where(a => a.Item2 > 0)
                .ToArray();
            sender.Send(new CrewJoinable { Aircraft = open.Select(a => a.Id).ToArray(), FreeSeats = open.Select(a => a.Seats).ToArray() });
        }

        /// <summary>Not turned down just now, not waiting for this pilot already, and not invited, which has its own row.</summary>
        private static bool CanAsk(uint player, Aircraft aircraft) =>
            Wait(TurnedDownAt, player, CrewRules.PilotOf(aircraft)) <= 0f
            && !(Find(aircraft.persistentID.Id) is Crew crew && (crew.Has(player) || crew.Invited.Contains(player)));

        private static int FreeSeats(Aircraft aircraft)
        {
            Func<int, bool> usable = SeatJoinable(aircraft);
            return Find(aircraft.persistentID.Id) is Crew crew && crew.Pilot == CrewRules.PilotOf(aircraft)
                ? crew.FreeSeats(usable)
                : Enumerable.Range(Crew.CopilotSeat, aircraft.pilots.Length - 1).Count(usable);
        }

        /// <summary>The pilot said yes by inviting, so this only checks that it's still possible.</summary>
        private static void AcceptInvite(INetworkPlayer sender, Player player, uint aircraftId)
        {
            uint id = player.NetId;
            Crew? elsewhere = CrewWith(id);
            if (!(Find(aircraftId) is Crew crew) || !crew.Invited.Contains(id)
                || !CrewRules.TryGetAircraft(aircraftId, out Aircraft aircraft)
                || !CouldJoin(crew, aircraft, player) || !CrewRules.AtAirfield(aircraft)
                || (elsewhere != null && elsewhere.IsCrew(id)))
            {
                Notify(sender, CrewNotice.InviteGone);
                return;
            }
            // They may be waiting for another pilot's answer.
            if (elsewhere != null && elsewhere.Remove(id))
                Broadcast(elsewhere);
            Approve(crew, id);
            ShareInvites();
        }

        /// <summary>
        /// Whether a player could be in this crew, but for the airfield: as for asking a pilot, and with the AI flying as
        /// for boarding its aircraft, which takes AI crew switched on at their PC.
        /// </summary>
        private static bool CouldJoin(Crew crew, Aircraft aircraft, Player player) =>
            crew.FlownBy == Flown.Ai ? HasAiCrew(player.Owner) && AiCrew.Joinable(player, aircraft) : CrewRules.CanCrewOnceAtAirfield(player, aircraft);

        /// <summary>Same side, with the mod, not flying or crewing, and not turned down whoever invites just now.</summary>
        private static uint[] CanInvite(Crew crew, Aircraft aircraft)
        {
            if (crew.IsFull || !CrewRules.AtAirfield(aircraft))
                return Array.Empty<uint>();
            return UnitRegistry.playerLookup.Values
                .Where(p => p != null && WithMod.Contains(p.Owner) && CouldJoin(crew, aircraft, p))
                .Select(p => p.NetId)
                .Where(id => !crew.Has(id) && !crew.Invited.Contains(id) && !Crews.Values.Any(c => c.IsCrew(id))
                    && Wait(DeclinedAt, id, crew.Leader) <= 0f)
                .OrderBy(id => id)
                .ToArray();
        }

        /// <summary>Tells players about invites that came or went.</summary>
        private static void ShareInvites()
        {
            foreach (INetworkPlayer to in WithMod)
            {
                if (!to.TryGetPlayer(out Player player))
                    continue;
                uint[] invites = Crews.Values.Where(c => c.Invited.Contains(player.NetId)).Select(c => c.AircraftId).ToArray();
                if (invites.SequenceEqual(InvitesSent.TryGetValue(to, out uint[] before) ? before : Array.Empty<uint>()))
                    continue;
                InvitesSent[to] = invites;
                to.Send(new CrewInvites { Aircraft = invites });
            }
        }

        private static void Approve(Crew crew, uint player)
        {
            // If it has just left the airfield, the next check tells everyone waiting.
            if ((!crew.Pending.Contains(player) && !crew.Invited.Contains(player))
                || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft)
                || !CrewRules.AtAirfield(aircraft))
                return;

            if (!crew.Approve(player, SeatJoinable(aircraft), TurretUsable(aircraft)))
            {
                crew.Remove(player);
                crew.Invited.Remove(player);
                Notify(PlayerById(player)?.Owner, CrewNotice.Full);
            }
            else if (crew.IsFull)
            {
                DropWaiting(crew, CrewNotice.Full);
            }
            Broadcast(crew);
        }
    }
}
