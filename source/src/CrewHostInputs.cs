using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>The host: what crew send all the time. Triggers and aim, hits, targets, offers and the copilot's stick.</summary>
    internal static partial class CrewHost
    {
        private static void OnInput(INetworkPlayer sender, CrewInput input)
        {
            if (!TryGetCrew(sender, out uint id, out Crew crew, out Aircraft aircraft))
                return;
            // These can arrive out of order, and a late one would pull a trigger again that has been let go of.
            if (Inputs.TryGetValue(id, out (byte Sequence, byte Shots, CrewTriggers Triggers, Vector3 Aim, float Heard) last)
                && Sequence.IsOld(input.Sequence, last.Sequence, Time.unscaledTime - last.Heard, CrewTurrets.InputTimeout))
                return;
            bool mustArrive = input.Triggers != last.Triggers || input.Shots != last.Shots;
            Inputs[id] = (input.Sequence, input.Shots, input.Triggers, input.Aim, Time.unscaledTime);

            if (crew.Controls(id, CrewSystem.Countermeasures))
            {
                // The same height the game asks of the pilot.
                bool hold = AnyoneHoldsCountermeasures(crew) && aircraft.radarAlt > 0.2f;
                if (hold != aircraft.countermeasureTrigger)
                    HoldCountermeasures(aircraft, hold);
            }

            CrewTriggers allowed = CrewTriggers.None;
            if (crew.TurretOf(id) >= 0)
                allowed |= CrewTriggers.Turret;
            if (crew.Controls(id, CrewSystem.Jamming))
                allowed |= CrewTriggers.Jammer;
            if (crew.Controls(id, Crew.Weapon(input.Station)) && !CrewPilot.IsBusy(aircraft, input.Station, id))
                allowed |= CrewTriggers.Weapon;
            if (allowed == CrewTriggers.None)
                return;

            var order = new CrewOrder
            {
                Player = id,
                Sequence = input.Sequence,
                Triggers = input.Triggers & allowed,
                Station = input.Station,
                Shots = input.Shots,
                Aim = input.Aim,
                Target = FirstTarget(id),
            };
            // The host follows it too: it checks hits against its own copy of the gun and does the jamming.
            CrewPilot.Obey(aircraft, order);
            // With the AI flying, the host is the PC that flies it.
            INetworkPlayer? pilot = aircraft.Player?.Owner;
            if (pilot != null && !pilot.IsHost && WithMod.Contains(pilot))
                pilot.Send(order, mustArrive ? Channel.Reliable : Channel.Unreliable);
            if (crew.TurretOf(id) >= 0)
                ShowTurret(sender, pilot, order, crew, aircraft);
        }

        /// <summary>No questions about the crew here: the shots the host wrote down show what was theirs, also when it isn't any more.</summary>
        private static void OnHit(INetworkPlayer sender, CrewHit hit)
        {
            if (WithMod.Contains(sender) && sender.TryGetPlayer(out Player player) && Hits.Spend(player.NetId, Time.unscaledTime))
                CrewGuns.Claim(player.NetId, hit);
        }

        /// <summary>
        /// Tells those who could fire the same gun that someone started. That they stopped goes to the whole crew, because the
        /// gun may have been taken from someone in between.
        /// </summary>
        public static void TellBusy(uint aircraftId, byte station, uint player)
        {
            if (!(Find(aircraftId) is Crew crew))
                return;
            foreach (uint id in crew.CrewMembers.Where(id => id != player && (player == 0 || crew.Controls(id, Crew.Weapon(station)))))
            {
                INetworkPlayer? to = PlayerById(id)?.Owner;
                if (to != null && WithMod.Contains(to))
                    to.Send(new CrewBusy { Aircraft = aircraftId, Station = station, Player = player });
            }
        }

        /// <summary>Lets everyone else see the turret turn, and which gun a shot comes from.</summary>
        private static void ShowTurret(INetworkPlayer gunner, INetworkPlayer? pilot, CrewOrder order, Crew crew, Aircraft aircraft)
        {
            NextView.TryGetValue(order.Player, out (float At, bool Fired) next);
            next.Fired |= (order.Triggers & CrewTriggers.Turret) != 0;
            if (Time.unscaledTime < next.At)
            {
                NextView[order.Player] = next;
                return;
            }
            NextView[order.Player] = (Time.unscaledTime + ViewInterval, false);
            var view = new CrewTurretView { Player = order.Player, Fired = next.Fired, Aim = order.Aim };
            foreach (INetworkPlayer to in WithMod.Where(p => p != gunner && p != pilot && !p.IsHost))
                to.Send(view, Channel.Unreliable);

            // A turret on a target already reaches players without the mod. Of those aimed by eye, the first is shown.
            if (order.Aim == Vector3.zero || order.Player != crew.Turrets.FirstOrDefault(AimsByEye))
                return;
            List<TurretMount> mounts = CrewRules.Turrets(aircraft);
            int own = crew.TurretOf(order.Player);
            if (own >= mounts.Count)
                return;
            WeaponStation station = mounts[own].Station;
            VanillaView.Show(aircraft, station, order.Aim,
                Enumerable.Range(0, Math.Min(mounts.Count, crew.Turrets.Length))
                    .Where(i => mounts[i].Station == station && crew.Turrets[i] != 0)
                    .Select(i => (mounts[i].Index, FirstTarget(crew.Turrets[i]))),
                WithMod);
        }

        private static bool AimsByEye(uint player) =>
            FirstTarget(player) == 0
            && Inputs.TryGetValue(player, out (byte Sequence, byte Shots, CrewTriggers Triggers, Vector3 Aim, float Heard) input)
            && input.Aim != Vector3.zero
            && Time.unscaledTime - input.Heard < CrewTurrets.InputTimeout;

        private static CrewGunners Gunners(uint aircraftId, uint[] turrets) =>
            new CrewGunners { AircraftId = aircraftId, Turrets = turrets };

        /// <summary>Sets who holds the turrets, here and for everyone with the mod.</summary>
        private static void ShareGunners(uint aircraftId, uint[] turrets)
        {
            if (!CrewTurrets.Set(aircraftId, turrets))
                return;
            foreach (INetworkPlayer to in WithMod.Where(p => !p.IsHost))
                to.Send(Gunners(aircraftId, turrets));
        }

        private static void OnTargets(INetworkPlayer sender, CrewTargets targets)
        {
            if (!TryGetCrew(sender, out uint id, out Crew crew, out _))
                return;
            targets.Units = targets.Units.Take(MaxTargets).ToArray();
            Targets[id] = targets.Units;
            Selected[id] = targets.Station;
            CrewTurrets.Target(id, FirstTarget(id));
            targets.Player = id;
            foreach (INetworkPlayer to in OthersAboard(crew, id))
                to.Send(targets);
        }

        private static IEnumerable<INetworkPlayer> OthersAboard(Crew crew, uint me) =>
            crew.Members.Where(id => id != me).Select(id => PlayerById(id)?.Owner!).Where(to => to != null && WithMod.Contains(to));

        /// <summary>Crew's own targets, newest first. Empty for a player who isn't crew.</summary>
        public static uint[]? TargetsOf(uint player) => Targets.TryGetValue(player, out uint[] units) ? units : null;

        /// <summary>One of the crew hands targets to another. The other one's PC asks them.</summary>
        private static void OnOffer(INetworkPlayer sender, CrewOffer offer)
        {
            if (!WithMod.Contains(sender) || !sender.TryGetPlayer(out Player player) || !Requests.Spend(player.NetId, Time.unscaledTime)
                || !(CrewWith(player.NetId) is Crew crew) || crew.Adrift || offer.Player == player.NetId
                || !crew.Members.Contains(player.NetId) || (!crew.Members.Contains(offer.Player) && !(crew.AiPilot && offer.Player == 0))
                || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                return;
            uint[] units = offer.Units.Distinct()
                .Where(id => id != crew.AircraftId && CrewRules.TryGetUnit(id, out Unit unit) && CrewRules.KnownTo(aircraft, unit))
                .Take(MaxTargets).ToArray();
            // To the AI, which goes for the first it has a weapon for.
            if (offer.Player == 0)
            {
                bool taken = units.Any(id => CrewRules.TryGetUnit(id, out Unit unit) && AiCrew.Order(crew, aircraft, player.NetId, unit));
                Notify(sender, taken ? CrewNotice.AiAttacks : CrewNotice.AiNoWeapon);
                return;
            }
            INetworkPlayer? to = PlayerById(offer.Player)?.Owner;
            if (units.Length > 0 && to != null && WithMod.Contains(to))
                to.Send(new CrewOffer { Player = player.NetId, Units = units });
        }

        /// <summary>The pilot's PC keeps flying the aircraft, so that's the only one the stick goes to.</summary>
        private static void OnStick(INetworkPlayer sender, CrewStick stick)
        {
            if (!TryGetCrew(sender, out uint id, out Crew crew, out Aircraft aircraft) || !crew.Controls(id, CrewSystem.FlightControl))
                return;
            StickHeard[crew.AircraftId] = Time.unscaledTime;
            stick.Player = id;
            if (aircraft.Player == null)
            {
                AiCrew.Obey(aircraft, stick);
                return;
            }
            INetworkPlayer pilot = aircraft.Player.Owner;
            if (pilot.IsHost)
                CrewFlight.Obey(stick);
            else if (WithMod.Contains(pilot))
                pilot.Send(stick, Channel.Unreliable);
        }
    }
}
