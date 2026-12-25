using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>The host: what players ask for. The gate, and each request's own rules by what it is about.</summary>
    internal static partial class CrewHost
    {
        /// <summary>
        /// Every request from a player. Those made from outside a crew first; then the crew the sender is really in, the
        /// gate for what they may ask at all (Crew.MayAsk), and the request's own rules by what it is about.
        /// </summary>
        private static void OnRequest(INetworkPlayer sender, CrewRequest request)
        {
            if (!WithMod.Contains(sender) || !sender.TryGetPlayer(out Player player) || !Requests.Spend(player.NetId, Time.unscaledTime))
                return;
            if (FromOutside(sender, player, request))
                return;

            // Everything else acts on the crew the sender is really in, never on one they name.
            uint id = player.NetId;
            Crew? crew = CrewWith(id) ?? CrewFlownBy(player);
            if (crew == null || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                return;
            if (CrewExit.IsGoing(id))
                return;
            switch (crew.MayAsk(id, request.Action))
            {
                case Asked.No:
                    return;
                case Asked.CopilotSeatAdrift:
                    if (CrewTakeover.IsUnflown(aircraft) && crew.SitAsCopilot(id, SeatOffered(aircraft)))
                        CrewTakeover.TakeControls(aircraft, player);
                    return;
            }

            var from = new Sender(sender, player, crew, aircraft);
            switch (request.Action)
            {
                case CrewAction.Leave:
                case CrewAction.Eject:
                case CrewAction.Kick:
                case CrewAction.EjectStandIn:
                case CrewAction.Approve:
                case CrewAction.Deny:
                case CrewAction.Invite:
                case CrewAction.Next:
                case CrewAction.SelectTurret:
                case CrewAction.OpenWindow:
                case CrewAction.SetNumber:
                case CrewAction.SetLimit:
                    AboutSeats(from, request);
                    break;
                case CrewAction.Take:
                case CrewAction.Release:
                case CrewAction.AskControl:
                case CrewAction.DenyControl:
                case CrewAction.SetPermission:
                case CrewAction.MoveSpot:
                case CrewAction.ToggleRadar:
                case CrewAction.NextCountermeasure:
                    AboutSystems(from, request);
                    break;
                case CrewAction.RideDrone:
                case CrewAction.FlyDrone:
                case CrewAction.LeaveDrone:
                case CrewAction.DropDrone:
                case CrewAction.SetDrones:
                    AboutDrones(from, request);
                    break;
                case CrewAction.AiPilot:
                case CrewAction.TakePilotSeat:
                    AboutAiPilot(from, request);
                    break;
                case CrewAction.ReportModes:
                case CrewAction.ToggleGear:
                case CrewAction.ToggleFlightAssist:
                case CrewAction.ToggleHover:
                case CrewAction.ToggleEngine:
                    AboutFlying(from, request);
                    break;
            }
        }

        /// <summary>Who sent a request, and the crew and aircraft they are really in.</summary>
        private readonly struct Sender
        {
            public readonly INetworkPlayer Connection;
            public readonly Player Player;
            public readonly uint Id;
            public readonly Crew Crew;
            public readonly Aircraft Aircraft;
            public readonly bool IsPilot;

            public Sender(INetworkPlayer connection, Player player, Crew crew, Aircraft aircraft)
            {
                Connection = connection;
                Player = player;
                Id = player.NetId;
                Crew = crew;
                Aircraft = aircraft;
                IsPilot = crew.Pilot == Id;
            }

            /// <summary>The pilot, or whoever handed the aircraft to the AI, who still decides some things for it.</summary>
            public bool Leads => Crew.Leads(Id);
        }

        /// <summary>Requests that need no crew: joining one, answering an invite, and what a player tells the host about their PC.</summary>
        /// <returns>Whether it was one of these.</returns>
        private static bool FromOutside(INetworkPlayer sender, Player player, CrewRequest request)
        {
            switch (request.Action)
            {
                case CrewAction.Join:
                    Join(sender, player, request.Value);
                    return true;
                case CrewAction.ListAircraft:
                    ListAircraft(sender, player);
                    return true;
                case CrewAction.AcceptInvite:
                    AcceptInvite(sender, player, request.Value);
                    return true;
                case CrewAction.DeclineInvite:
                    if (Find(request.Value) is Crew from && from.Invited.Remove(player.NetId))
                    {
                        DeclinedAt[(player.NetId, from.Leader)] = Time.unscaledTime;
                        Notify(PlayerById(from.Leader)?.Owner, CrewNotice.InviteDeclined);
                        Broadcast(from);
                        ShareInvites();
                    }
                    return true;
                case CrewAction.SetCooldown:
                    Cooldowns[player.NetId] = Math.Min(request.Value, CrewKeys.MaxCooldown);
                    return true;
                case CrewAction.MouseAim:
                    if (request.Value != 0)
                        MouseAim.Add(player.NetId);
                    else
                        MouseAim.Remove(player.NetId);
                    if (CrewWith(player.NetId) is Crew theirs && !theirs.Adrift && CheckMouseAim(theirs))
                        Broadcast(theirs);
                    return true;
            }
            return false;
        }

        /// <summary>Who is aboard and where they sit: leaving, the pilot's answers and invites, moving seat, and the pilot's settings for the crew.</summary>
        private static void AboutSeats(in Sender from, CrewRequest request)
        {
            Crew crew = from.Crew;
            Aircraft aircraft = from.Aircraft;
            uint id = from.Id;
            switch (request.Action)
            {
                case CrewAction.Leave when crew.Pending.Contains(id):
                    TurnedDownAt[(id, crew.Pilot)] = Time.unscaledTime;
                    GetOut(crew, id);
                    break;

                case CrewAction.Leave when crew.IsCrew(id):
                case CrewAction.Eject when crew.IsCrew(id):
                    CrewExit.Leave(crew, aircraft, id, request.Action == CrewAction.Leave);
                    break;

                // Whoever handed it to the AI sees to the crew as the pilot did: removing someone, inviting, the seats'
                // numbers and the laser's spots. Not themselves.
                case CrewAction.Kick when from.Leads && crew.IsCrew(request.Value) && request.Value != id:
                    CrewExit.Kick(crew, aircraft, request.Value);
                    break;

                case CrewAction.EjectStandIn when from.Leads && CrewExit.CanEjectStandIn(crew, aircraft, (int)request.Value):
                    CrewExit.EjectStandIn(crew, aircraft, (int)request.Value);
                    break;

                case CrewAction.Approve when from.IsPilot:
                    Approve(crew, request.Value);
                    break;

                case CrewAction.Deny when from.IsPilot:
                    if (crew.Pending.Remove(request.Value))
                    {
                        TurnedDownAt[(request.Value, id)] = Time.unscaledTime;
                        Notify(PlayerById(request.Value)?.Owner, CrewNotice.Denied);
                        Broadcast(crew);
                    }
                    break;

                case CrewAction.Invite when from.Leads:
                    if (CanInvite(crew, aircraft).Contains(request.Value) && crew.Invite(request.Value))
                    {
                        Broadcast(crew);
                        ShareInvites();
                    }
                    break;

                case CrewAction.Next:
                    if (crew.MoveNext(id, SeatOffered(aircraft), TurretUsable(aircraft)))
                        Broadcast(crew);
                    else if (crew.IsCrew(id))
                    {
                        Notify(from.Connection, CrewNotice.NowhereToGo);
                        Plugin.Log.LogInfo($"{from.Player.GetPlayerName()} pressed next seat: nowhere to go.");
                    }
                    break;

                case CrewAction.SelectTurret when request.Value <= crew.Turrets.Length:
                    if (crew.SelectTurret(id, (int)request.Value - 1, TurretUsable(aircraft)))
                        Broadcast(crew);
                    else
                        Plugin.Log.LogInfo($"{from.Player.GetPlayerName()} can't have turret {request.Value} of {crew.Turrets.Length}.");
                    break;

                case CrewAction.OpenWindow when from.IsPilot:
                    Broadcast(crew);
                    break;

                case CrewAction.SetNumber when from.Leads:
                    if (crew.SetNumber((int)(request.Value >> 8), request.Value & 0xFF))
                        Broadcast(crew);
                    break;

                // Whoever handed it to the AI still decides how many can join.
                case CrewAction.SetLimit when from.Leads && request.Value <= crew.MaxCrew:
                    if (crew.SetLimit((int)request.Value))
                        Broadcast(crew);
                    break;
            }
        }

        /// <summary>
        /// Who runs which system or weapon: taking and giving back with the AI flying, asking and the pilot's answer with
        /// a player flying, and the two keys crew press for a system they run.
        /// </summary>
        private static void AboutSystems(in Sender from, CrewRequest request)
        {
            Crew crew = from.Crew;
            Aircraft aircraft = from.Aircraft;
            uint id = from.Id;
            CrewSystem system = request.System;
            // First for all three: WT Mouse Aim on either PC keeps the stick with the pilot.
            bool toCopilot = request.Action == CrewAction.Take || request.Action == CrewAction.AskControl
                || (request.Action == CrewAction.SetPermission && from.IsPilot && request.Value != Crew.PilotOnly);
            if (toCopilot && system == CrewSystem.FlightControl && MouseAimStops(crew))
            {
                Notify(from.Connection, CrewNotice.MouseAim);
                return;
            }
            switch (request.Action)
            {
                // The laser's spots are shared out by who uses them, as with a player pilot.
                case CrewAction.Take:
                    if (system != CrewSystem.LaserSpot && CrewRules.IsFitted(aircraft, system) && crew.Take(id, system))
                        Taken();
                    break;

                case CrewAction.Release:
                    if (crew.Release(id, system))
                        Taken();
                    break;

                // The pilot's yes to someone who asked for one is the same.
                case CrewAction.MoveSpot when from.Leads:
                case CrewAction.SetPermission when from.IsPilot && system == CrewSystem.LaserSpot:
                    bool moved = crew.MoveSpot(request.Value, CrewMates.KeepsLaser(crew, aircraft));
                    Broadcast(crew);
                    if (!moved && crew.LaserBusy.Length > 0)
                        Notify(from.Connection, CrewNotice.LaserInUse);
                    break;

                case CrewAction.SetPermission when from.IsPilot && CrewRules.IsFitted(aircraft, system):
                    if (crew.SetPermission(system, request.Value))
                        Broadcast(crew);
                    break;

                case CrewAction.AskControl when CrewRules.IsFitted(aircraft, system):
                    float wait = Wait(ControlDeniedAt, (id, crew.Pilot, system), crew.Pilot);
                    if (wait > 0f)
                        Notify(from.Connection, CrewNotice.AskedTooSoon, (ushort)Math.Ceiling(wait));
                    else if (crew.Ask(id, system))
                        Broadcast(crew);
                    break;

                case CrewAction.DenyControl when from.IsPilot:
                    if (crew.Asking.Remove((request.Value, system)))
                    {
                        ControlDeniedAt[(request.Value, id, system)] = Time.unscaledTime;
                        Notify(PlayerById(request.Value)?.Owner, CrewNotice.ControlDenied);
                        Broadcast(crew);
                    }
                    break;

                case CrewAction.ToggleRadar when crew.Controls(id, CrewSystem.Radar) && aircraft.radar != null:
                    SetRadar(aircraft, !aircraft.radar.activated);
                    break;

                case CrewAction.NextCountermeasure when crew.Controls(id, CrewSystem.Countermeasures):
                    if (aircraft.countermeasureManager.StationCount > 0)
                        CrewPilot.ForCrew(aircraft.countermeasureManager.NextCountermeasure);
                    break;
            }

            void Taken()
            {
                if (system == CrewSystem.FlightControl)
                    StickHeard[crew.AircraftId] = Time.unscaledTime;
                Broadcast(crew);
            }
        }

        /// <summary>The Hammerheads it carries or dropped: getting into one, flying one, coming back, dropping one, and the switch for it all.</summary>
        private static void AboutDrones(in Sender from, CrewRequest request)
        {
            Crew crew = from.Crew;
            Aircraft aircraft = from.Aircraft;
            uint id = from.Id;
            switch (request.Action)
            {
                case CrewAction.RideDrone:
                case CrewAction.FlyDrone:
                    if (request.Action == CrewAction.RideDrone
                        ? CrewDrones.Ride(crew, aircraft, id, request.Value)
                        : CrewDrones.Fly(crew, aircraft, id, request.Value))
                    {
                        Forget(id);
                        CrewDrones.Settle();
                        Broadcast(crew);
                    }
                    break;

                case CrewAction.LeaveDrone:
                    CrewDrones.PayLanding(PlayerById(id)?.Aircraft);
                    ReturnFromDrone(crew, id);
                    break;

                case CrewAction.DropDrone when crew.CanDropDrone(id):
                    if (!CrewDrones.Drop(aircraft, (int)request.Value))
                        Tell(id, CrewNotice.DropRefused);
                    break;

                case CrewAction.SetDrones when from.Leads && crew.DronesOff != (request.Value == 0):
                    crew.DronesOff = request.Value == 0;
                    if (crew.DronesOff)
                        crew.ReturnAll();
                    CrewDrones.Settle();
                    Broadcast(crew);
                    break;
            }
        }

        /// <summary>Handing the aircraft to the AI and taking the pilot seat back.</summary>
        private static void AboutAiPilot(in Sender from, CrewRequest request)
        {
            Crew crew = from.Crew;
            switch (request.Action)
            {
                case CrewAction.AiPilot when from.IsPilot:
                    uint[] waiting = crew.Pending.ToArray();
                    // Their window only has the button with AI crew on, so this isn't expected.
                    CrewNotice? refused = HasAiCrew(from.Connection) ? AiCrew.HandOver(crew, from.Aircraft, from.Player) : CrewNotice.AiCrewOff;
                    if (refused.HasValue)
                    {
                        Notify(from.Connection, refused.Value);
                        break;
                    }
                    foreach (uint asked in waiting)
                        Notify(PlayerById(asked)?.Owner, CrewNotice.NotPossible);
                    ShareInvites();
                    break;

                case CrewAction.TakePilotSeat:
                    if (!AiCrew.TakeBack(crew, from.Aircraft, from.Player))
                        Notify(from.Connection, CrewNotice.NotYourSeat);
                    break;
            }
        }

        /// <summary>The flight modes the pilot's PC reports, and the flight keys of a copilot who has the stick.</summary>
        private static void AboutFlying(in Sender from, CrewRequest request)
        {
            Crew crew = from.Crew;
            Aircraft aircraft = from.Aircraft;
            if (request.Action == CrewAction.ReportModes)
            {
                if (from.IsPilot && crew.Modes != (FlightModes)request.Value)
                {
                    crew.Modes = (FlightModes)request.Value;
                    Broadcast(crew);
                }
                return;
            }
            if (!crew.Controls(from.Id, CrewSystem.FlightControl))
                return;
            // The host flies it for the AI.
            if (AiFlies(crew, aircraft))
            {
                CrewFlight.Press(aircraft, request.Action);
                return;
            }
            INetworkPlayer? pilot = PlayerById(crew.Pilot)?.Owner;
            if (pilot == null)
                return;
            if (pilot.IsHost)
                CrewFlight.Press(aircraft, request.Action);
            else if (WithMod.Contains(pilot))
                pilot.Send(new CrewFlightKey { Action = request.Action });
        }

        /// <summary>WT Mouse Aim on the pilot's PC steers in place of the copilot, and on the copilot's it stops their stick being read.</summary>
        private static bool MouseAimStops(Crew crew) => MouseAim.Contains(crew.Pilot) || MouseAim.Contains(crew.Seats[Crew.CopilotSeat]);
    }
}
