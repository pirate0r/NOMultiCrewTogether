using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Runs on the host. Holds every crew, checks every request, and tells only that crew about changes.</summary>
    internal static partial class CrewHost
    {
        private static readonly Dictionary<uint, Crew> Crews = new Dictionary<uint, Crew>();
        private static readonly HashSet<INetworkPlayer> WithMod = new HashSet<INetworkPlayer>();

        /// <summary>Players whose version doesn't work with this one, and its protocol. They count as not having the mod.</summary>
        private static readonly Dictionary<INetworkPlayer, byte> OtherVersion = new Dictionary<INetworkPlayer, byte>();

        /// <summary>Those of them who said they have AI crew switched on.</summary>
        private static readonly HashSet<INetworkPlayer> WithAiCrew = new HashSet<INetworkPlayer>();

        /// <summary>
        /// Whether that player can use AI crew: the host has it switched on, and so do they. The host's own player shares
        /// the host's copy.
        /// </summary>
        private static bool HasAiCrew(INetworkPlayer? player) =>
            AiCrew.Installed && player != null && (player.IsHost || WithAiCrew.Contains(player));

        /// <summary>Players who have WT Mouse Aim on.</summary>
        private static readonly HashSet<uint> MouseAim = new HashSet<uint>();

        /// <summary>How long each pilot makes people wait, in seconds. They send it as soon as they fly something.</summary>
        private static readonly Dictionary<uint, uint> Cooldowns = new Dictionary<uint, uint>();

        /// <summary>When a player last got a no from a pilot or cancelled, and when they last declined that pilot's invite.</summary>
        private static readonly Dictionary<(uint Player, uint Pilot), float> TurnedDownAt = new Dictionary<(uint, uint), float>();
        private static readonly Dictionary<(uint Player, uint Pilot, CrewSystem System), float> ControlDeniedAt = new Dictionary<(uint, uint, CrewSystem), float>();
        private static readonly Dictionary<(uint Player, uint Pilot), float> DeclinedAt = new Dictionary<(uint, uint), float>();

        /// <summary>
        /// How long a copilot's PC may be silent before the pilot gets the controls back. A PC that works always sends
        /// the stick, moved or not, so flying hands-off doesn't count.
        /// </summary>
        private const float CopilotSilence = 5f;

        /// <summary>When each aircraft's copilot last sent the stick, or got the controls.</summary>
        private static readonly Dictionary<uint, float> StickHeard = new Dictionary<uint, float>();

        /// <summary>What each player and pilot was last told about invites, so only changes are sent.</summary>
        private static readonly Dictionary<INetworkPlayer, uint[]> InvitesSent = new Dictionary<INetworkPlayer, uint[]>();
        private static readonly Dictionary<uint, uint[]> CanInviteSent = new Dictionary<uint, uint[]>();

        /// <summary>What each crew member was last holding and where they looked, and their target list.</summary>
        private static readonly Dictionary<uint, (byte Sequence, byte Shots, CrewTriggers Triggers, Vector3 Aim, float Heard)> Inputs = new Dictionary<uint, (byte, byte, CrewTriggers, Vector3, float)>();
        private static readonly Dictionary<uint, uint[]> Targets = new Dictionary<uint, uint[]>();

        /// <summary>The weapon station each crew member uses, counted from 1.</summary>
        private static readonly Dictionary<uint, byte> Selected = new Dictionary<uint, byte>();

        /// <summary>The most targets the game sends for one aircraft.</summary>
        private const int MaxTargets = 128;

        /// <summary>How often others are shown where a gunner aims. The game sends its own turrets' aim this often.</summary>
        private const float ViewInterval = 0.2f;

        /// <summary>When each gunner's turret is shown to others next, and whether it fired since the last time.</summary>
        private static readonly Dictionary<uint, (float At, bool Fired)> NextView = new Dictionary<uint, (float, bool)>();

        /// <summary>Aircraft whose countermeasures crew run right now, so the trigger is let go when that changes.</summary>
        private static readonly HashSet<uint> CountermeasuresByCrew = new HashSet<uint>();

        /// <summary>The scanner each crew gets its contacts from.</summary>
        private static readonly Dictionary<uint, (TargetDetector Scanner, Action OnScan)> Scanners = new Dictionary<uint, (TargetDetector, Action)>();

        private static readonly Action<Aircraft, bool> SetRadar =
            AccessTools.MethodDelegate<Action<Aircraft, bool>>(AccessTools.Method(typeof(Aircraft), "RpcToggleRadar"));

        /// <summary>The same limit the game puts on the pilot's radar key.</summary>
        private static readonly RequestBudget Requests = new RequestBudget(10f, 30f);

        /// <summary>Input and the stick each come 20 times a second, and input again when a trigger or target changes.</summary>
        private static readonly RequestBudget InputBudget = new RequestBudget(60f, 90f);

        /// <summary>The same limit the game puts on the pilot's hits.</summary>
        private static readonly RequestBudget Hits = new RequestBudget(20f, 400f);

        private static NetworkServer? server;

        public static bool Running => server != null && server.Active;

        public static IEnumerable<Crew> All => Crews.Values;

        public static Crew? Find(uint aircraftId) => Crews.TryGetValue(aircraftId, out Crew crew) ? crew : null;

        /// <summary>
        /// Host: the game's AI flies this aircraft for its crew right now, on this PC. The crew says it is the AI's, and no
        /// player is in the aircraft: while a hand-over is still under way the old pilot is, and it isn't the AI's yet.
        /// The one test for it, also behind AiCrew.FliesForCrew.
        /// </summary>
        public static bool AiFlies(Crew? crew, Aircraft aircraft) => crew != null && crew.FlownBy == Flown.Ai && aircraft.Player == null;

        public static void Start(NetworkServer networkServer)
        {
            Stop();
            AiCrew.Apply();
            server = networkServer;
            server.MessageHandler.RegisterHandler<CrewHello>(OnHello, false);
            server.MessageHandler.RegisterHandler<CrewRequest>(OnRequest, false);
            server.MessageHandler.RegisterHandler<CrewInput>(OnInput, false);
            server.MessageHandler.RegisterHandler<CrewTargets>(OnTargets, false);
            server.MessageHandler.RegisterHandler<CrewStick>(OnStick, false);
            server.MessageHandler.RegisterHandler<CrewOffer>(OnOffer, false);
            server.MessageHandler.RegisterHandler<CrewHit>(OnHit, false);
            server.MessageHandler.RegisterHandler<CrewHand>(OnHand, false);
            server.MessageHandler.RegisterHandler<CrewAiOrders>((_, __) => { }, false);
        }

        private static void Stop()
        {
            server = null;
            Crews.Clear();
            WithMod.Clear();
            OtherVersion.Clear();
            WithAiCrew.Clear();
            MouseAim.Clear();
            Cooldowns.Clear();
            TurnedDownAt.Clear();
            ControlDeniedAt.Clear();
            StickHeard.Clear();
            DeclinedAt.Clear();
            InvitesSent.Clear();
            CanInviteSent.Clear();
            VanillaView.Clear();
            Requests.Clear();
            InputBudget.Clear();
            Hits.Clear();
            CrewGuns.Clear();
            Inputs.Clear();
            Targets.Clear();
            Selected.Clear();
            NextView.Clear();
            CountermeasuresByCrew.Clear();
            foreach (uint id in Scanners.Keys.ToArray())
                StopScans(id);
            CrewTurrets.ClearAll();
            CrewPilot.Clear();
            CrewTakeover.Clear();
            CrewExit.Clear();
            CrewDrones.Clear();
            CrewBodies.Clear();
            CrewScore.Clear();
            AiCrew.Clear();
        }

        public static void Greet(INetworkPlayer player)
        {
            // The host's own player is in this process, so it has the mod by definition.
            if (player.IsHost)
                WithMod.Add(player);
            else
                player.Send(new CrewHello { Protocol = CrewSerializers.Protocol });
        }

        private static CrewHostOptions Options => new CrewHostOptions { AiCrew = AiCrew.Installed };

        private static void OnHello(INetworkPlayer sender, CrewHello hello)
        {
            if (hello.Protocol == CrewSerializers.Protocol)
            {
                WithMod.Add(sender);
                if (hello.AiCrew)
                    WithAiCrew.Add(sender);
                else
                    WithAiCrew.Remove(sender);
                if (!sender.IsHost)
                    sender.Send(Options);
                foreach (Crew crew in Crews.Values.Where(c => c.Turrets.Any(p => p != 0)))
                    sender.Send(Gunners(crew.AircraftId, crew.Turrets));
                // The host's own player shares the host's copy.
                if (!sender.IsHost)
                {
                    CrewTakeover.TellAll(sender);
                    foreach (CrewSeating seating in CrewBodies.All)
                        sender.Send(seating);
                }
            }
            else
            {
                OtherVersion[sender] = hello.Protocol;
                Plugin.Log.LogWarning($"{sender} has a different NOMultiCrewTogether version ({hello.Protocol}, ours is {CrewSerializers.Protocol}).");
            }
        }

        /// <summary>Notes who has it on, and gives the controls back to the pilot while the copilot can't fly.</summary>
        /// <returns>Whether anything changed.</returns>
        private static bool CheckMouseAim(Crew crew)
        {
            uint copilot = crew.Seats[Crew.CopilotSeat];
            // Without a copilot there's nobody it would matter to.
            bool pilotHas = copilot != 0 && MouseAim.Contains(crew.Pilot), copilotHas = copilot != 0 && MouseAim.Contains(copilot);
            bool changed = crew.PilotMouseAim != pilotHas || crew.CopilotMouseAim != copilotHas;
            crew.PilotMouseAim = pilotHas;
            crew.CopilotMouseAim = copilotHas;
            if (!crew.CopilotCantFly)
                return changed;
            changed |= crew.SetPermission(CrewSystem.FlightControl, Crew.PilotOnly);
            return crew.Asking.RemoveAll(ask => ask.System == CrewSystem.FlightControl) > 0 || changed;
        }

        private static void OnHand(INetworkPlayer sender, CrewHand hand)
        {
            if (!WithMod.Contains(sender) || !sender.TryGetPlayer(out Player player) || !Requests.Spend(player.NetId, Time.unscaledTime)
                || !(CrewWith(player.NetId) is Crew crew) || crew.Adrift || crew.Pilot != player.NetId
                || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                return;
            bool changed = false;
            for (int i = 0; i < Math.Min(hand.Systems.Length, hand.To.Length) && i < byte.MaxValue; i++)
            {
                var system = (CrewSystem)Math.Min(hand.Systems[i], byte.MaxValue);
                if (system != CrewSystem.FlightControl && system != CrewSystem.LaserSpot && CrewRules.IsFitted(aircraft, system))
                    changed |= crew.SetPermission(system, hand.To[i]);
            }
            if (changed)
                Broadcast(crew);
        }

        /// <summary>Seconds left of the pilot's cooldown, by what it's set to now.</summary>
        private static float Wait(Dictionary<(uint Player, uint Pilot), float> since, uint player, uint pilot) =>
            Wait(since, (player, pilot), pilot);

        private static float Wait<T>(Dictionary<T, float> since, T who, uint pilot) =>
            since.TryGetValue(who, out float at)
                ? at + (Cooldowns.TryGetValue(pilot, out uint seconds) ? seconds : CrewKeys.DefaultCooldown) - Time.unscaledTime
                : 0f;

        private static void DropWaiting(Crew crew, CrewNotice why)
        {
            foreach (uint id in crew.Pending)
                Notify(PlayerById(id)?.Owner, why);
            crew.Pending.Clear();
        }

        private static void Dissolve(Crew crew)
        {
            Crews.Remove(crew.AircraftId);
            LetGo(crew);
            if (crew.AiPilot && CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft flown))
                CrewScreens.Try("AI", () => AiCrew.Dissolved(flown));
            foreach (uint id in crew.Members.Concat(crew.Pending))
                Send(PlayerById(id)?.Owner, default);
            // It was only still flying for them.
            if (crew.Adrift && CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft) && CrewTakeover.IsUnflown(aircraft))
                aircraft.DisableUnit();
        }

        /// <summary>Takes everything the crew ran out of their hands.</summary>
        private static void LetGo(Crew crew)
        {
            CanInviteSent.Remove(crew.AircraftId);
            ShareGunners(crew.AircraftId, Array.Empty<uint>());
            StopScans(crew.AircraftId);
            if (CountermeasuresByCrew.Remove(crew.AircraftId) && CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                HoldCountermeasures(aircraft, false);
            foreach (uint id in crew.CrewMembers)
                Forget(id);
        }

        /// <summary>Whether anyone but the pilot is aboard.</summary>
        public static bool HasCrew(Aircraft aircraft) => Find(aircraft.persistentID.Id)?.CrewMembers.Any() == true;

        /// <summary>Nobody flies the aircraft, but whoever is still in it stays in it until they leave or it's gone.</summary>
        /// <returns>Whether there is anyone.</returns>
        public static bool LosePilot(Aircraft aircraft)
        {
            if (!(Find(aircraft.persistentID.Id) is Crew crew))
                return false;
            if (crew.Adrift)
            {
                Broadcast(crew);
                return true;
            }
            if (!crew.CrewMembers.Any())
            {
                Dissolve(crew);
                return false;
            }
            LetGo(crew);
            DropWaiting(crew, CrewNotice.NotPossible);
            uint pilot = crew.Pilot;
            crew.LosePilot();
            Send(PlayerById(pilot)?.Owner, default);
            Broadcast(crew);
            return true;
        }

        /// <summary>Takes someone off the crew, and tells them why if they should know.</summary>
        public static void GetOut(Crew crew, uint id, CrewNotice? notice = null)
        {
            if (!crew.Remove(id))
                return;
            Forget(id);
            INetworkPlayer? player = PlayerById(id)?.Owner;
            Send(player, default);
            if (notice.HasValue)
                Notify(player, notice.Value);
            if (!Crews.ContainsValue(crew))
                return;
            if ((crew.Adrift || crew.AiPilot) && !crew.CrewMembers.Any())
                Dissolve(crew);
            else
                Broadcast(crew);
        }

        /// <summary>The pilot handed the aircraft to the AI, and sits in the copilot seat now.</summary>
        public static void HandedToAi(Aircraft aircraft)
        {
            if (!(Find(aircraft.persistentID.Id) is Crew crew))
                return;
            StickHeard.Remove(crew.AircraftId);
            Forget(crew.AiOwner);
            Broadcast(crew);
        }

        /// <summary>The aircraft changes hands first, so the player's PC isn't shown the seat too early.</summary>
        public static void ReturnFromDrone(Crew crew, uint id)
        {
            if (!crew.Return(id))
                return;
            CrewDrones.Settle();
            Broadcast(crew);
        }

        public static void Share(Crew crew) => Broadcast(crew);

        public static void Tell(uint player, CrewNotice notice) => Notify(PlayerById(player)?.Owner, notice);

        /// <summary>Anyone whose body is dead or has left. Someone on their way out is seen to by that.</summary>
        private static void CheckBodies(Crew crew, Aircraft aircraft)
        {
            foreach (uint id in crew.CrewMembers.Where(id => !CrewExit.IsGoing(id)).ToArray())
            {
                if (!(CrewBodies.BodyOf(aircraft, id) is Pilot body))
                    continue;
                if (body == null || body.ejected)
                    GetOut(crew, id);
                else if (body.dead)
                    GetOut(crew, id, CrewNotice.Killed);
            }
        }

        /// <summary>
        /// Drops anyone who no longer belongs: crew who left, changed side or took their own aircraft,
        /// and whole crews whose aircraft or pilot is gone.
        /// </summary>
        public static void Tick()
        {
            if (server is null)
                return;
            if (server == null || !server.Active)
            {
                Stop();
                return;
            }
            WithMod.RemoveWhere(p => !p.IsConnected);
            foreach (INetworkPlayer gone in OtherVersion.Keys.Where(p => !p.IsConnected).ToArray())
                OtherVersion.Remove(gone);
            foreach (INetworkPlayer gone in InvitesSent.Keys.Where(p => !p.IsConnected).ToArray())
                InvitesSent.Remove(gone);

            foreach (Crew crew in Crews.Values.ToArray())
            {
                bool there = CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft);
                if (there)
                    CheckBodies(crew, aircraft);
                if (there && !crew.Adrift && !CrewRules.IsInUse(aircraft))
                    LosePilot(aircraft);
                if (!Crews.ContainsValue(crew))
                    continue;
                if (!there && crew.Adrift && !CrewExit.IsInCapsule(crew.AircraftId))
                {
                    // The game has removed it with them still aboard.
                    foreach (uint id in crew.CrewMembers.Where(id => !CrewExit.IsGoing(id)).ToArray())
                        GetOut(crew, id, CrewNotice.Killed);
                    if (!Crews.ContainsValue(crew))
                        continue;
                }
                if (!there || (!crew.Adrift && CrewRules.PilotOf(aircraft) != crew.Pilot))
                {
                    Dissolve(crew);
                    continue;
                }

                bool changed = CrewDrones.Check(crew, aircraft);
                if (changed)
                    CrewDrones.Settle();
                foreach (uint id in crew.CrewMembers.Concat(crew.Pending).ToArray())
                {
                    Player? player = PlayerById(id);
                    if (player != null && StillBelongs(crew, player, aircraft))
                        continue;
                    changed |= crew.Remove(id);
                    Forget(id);
                    Send(player?.Owner, default);
                }
                if (crew.Adrift)
                {
                    if (!crew.CrewMembers.Any())
                        Dissolve(crew);
                    else if (changed)
                        Broadcast(crew);
                    continue;
                }
                if (crew.AiPilot && !crew.CrewMembers.Any())
                {
                    Dissolve(crew);
                    continue;
                }
                if (crew.Pending.Count > 0 && !CrewRules.AtAirfield(aircraft))
                {
                    DropWaiting(crew, CrewNotice.NotAtAirfield);
                    changed = true;
                }
                bool open = !crew.IsFull && CrewRules.AtAirfield(aircraft);
                changed |= crew.Invited.RemoveAll(id => !open || !(PlayerById(id) is Player invited)
                    || !CrewRules.CanBeCrew(invited, aircraft) || Crews.Values.Any(c => c.IsCrew(id))) > 0;
                TurretKind[] turrets = CrewRules.TurretKinds(aircraft, crew.Kinds);
                if (!turrets.SequenceEqual(crew.Kinds))
                {
                    crew.ResetTurrets(turrets, SeatUsable(aircraft), TurretUsable(aircraft));
                    SeatLog.LogTurrets(aircraft);
                    changed = true;
                }
                // A dead copilot or a frozen PC can't fly, and the pilot shouldn't have to notice that first.
                if (!crew.CrewControls(CrewSystem.FlightControl))
                    StickHeard.Remove(crew.AircraftId);
                else if (!StickHeard.ContainsKey(crew.AircraftId))
                    StickHeard[crew.AircraftId] = Time.unscaledTime;
                if (crew.CrewControls(CrewSystem.FlightControl) && (!CrewRules.SeatUsable(aircraft, Crew.CopilotSeat)
                    || Time.unscaledTime - StickHeard[crew.AircraftId] > CopilotSilence))
                    changed |= crew.SetPermission(CrewSystem.FlightControl, Crew.PilotOnly);
                changed |= CheckMouseAim(crew);
                if (crew.AiPilot)
                    changed |= AiCrew.Tick(crew, aircraft);
                changed |= crew.SetWeapons(CrewRules.WeaponNames(aircraft));
                string[] fitted = CrewRules.FittedNames(aircraft);
                changed |= !fitted.SequenceEqual(crew.Fitted);
                crew.Fitted = fitted;
                changed |= ShareLaser(crew, aircraft);
                if (changed)
                    Broadcast(crew);
                // With nobody leading, nobody invites, and there is no one to tell.
                else if (crew.Leader != 0 && !CanInvite(crew, aircraft).SequenceEqual(CanInviteSent.TryGetValue(crew.AircraftId, out uint[] before) ? before : Array.Empty<uint>()))
                    SendState(crew, crew.Leader);

                if (aircraft.countermeasureTrigger && CountermeasuresByCrew.Contains(crew.AircraftId) && !AnyoneHoldsCountermeasures(crew))
                    HoldCountermeasures(aircraft, false);
                SendScans(crew, aircraft);
            }
            // Also for aircraft whose crew is gone.
            CrewDrones.Settle();
            ShareInvites();
            VanillaView.Tick(WithMod);
        }

        private static bool TryGetCrew(INetworkPlayer sender, out uint id, out Crew crew, out Aircraft aircraft)
        {
            id = 0;
            crew = null!;
            aircraft = null!;
            if (!WithMod.Contains(sender) || !sender.TryGetPlayer(out Player player))
                return false;
            id = player.NetId;
            if (!InputBudget.Spend(id, Time.unscaledTime))
                return false;
            crew = CrewWith(id)!;
            return crew != null && crew.IsCrew(id)
                && CrewRules.TryGetAircraft(crew.AircraftId, out aircraft) && CrewRules.IsInUse(aircraft)
                && CrewRules.PilotOf(aircraft) == crew.Pilot;
        }

        private static uint FirstTarget(uint player) =>
            Targets.TryGetValue(player, out uint[] units) ? units.FirstOrDefault(unit => CrewRules.TryGetUnit(unit, out _)) : 0;

        private static void Forget(uint player)
        {
            Inputs.Remove(player);
            Targets.Remove(player);
            Selected.Remove(player);
            NextView.Remove(player);
        }

        private static bool AnyoneHoldsCountermeasures(Crew crew) => crew.CrewMembers.Any(id =>
            crew.Controls(id, CrewSystem.Countermeasures)
            && Inputs.TryGetValue(id, out (byte Sequence, byte Shots, CrewTriggers Triggers, Vector3 Aim, float Heard) input)
            && (input.Triggers & CrewTriggers.Countermeasures) != 0
            && Time.unscaledTime - input.Heard < CrewTurrets.InputTimeout);

        private static void HoldCountermeasures(Aircraft aircraft, bool hold)
        {
            CountermeasureManager manager = aircraft.countermeasureManager;
            if (manager.activeIndex.HasValue && manager.activeIndex.Value < manager.StationCount)
                CrewPilot.ForCrew(() => aircraft.Countermeasures(hold, manager.activeIndex));
        }

        /// <summary>The host scans for every aircraft, so it passes on what it finds. Its own player already has it.</summary>
        private static void SendScans(Crew crew, Aircraft aircraft)
        {
            TargetDetector? scanner = crew.CrewMembers.Any() ? CrewRules.Scanner(aircraft) : null;
            if (Scanners.TryGetValue(crew.AircraftId, out (TargetDetector Scanner, Action OnScan) current) && current.Scanner == scanner)
                return;
            StopScans(crew.AircraftId);
            if (scanner == null)
                return;

            Action onScan = () =>
            {
                var contacts = new CrewContacts
                {
                    Units = scanner.detectedTargets.Where(unit => unit != null).Select(unit => unit.persistentID.Id).ToArray(),
                };
                foreach (uint id in crew.CrewMembers)
                {
                    INetworkPlayer? to = PlayerById(id)?.Owner;
                    if (to != null && !to.IsHost && WithMod.Contains(to))
                        to.Send(contacts);
                }
            };
            scanner.onScan += onScan;
            Scanners[crew.AircraftId] = (scanner, onScan);
        }

        private static void StopScans(uint aircraftId)
        {
            if (!Scanners.TryGetValue(aircraftId, out (TargetDetector Scanner, Action OnScan) current))
                return;
            Scanners.Remove(aircraftId);
            current.Scanner.onScan -= current.OnScan;
        }

        /// <summary>Flying one their aircraft dropped isn't taking an aircraft of their own.</summary>
        private static bool StillBelongs(Crew crew, Player player, Aircraft aircraft) => CrewRules.CanBeCrew(player, aircraft)
            || (crew.IsAway(player.NetId) && CrewDrones.IsDrone(player.Aircraft) && player.HQ == aircraft.NetworkHQ);

        /// <summary>The copilot who could fly on if the pilot were lost now, or null. Also while they fly a Hammerhead, which goes back to the AI.</summary>
        public static Player? Successor(Aircraft aircraft)
        {
            if (server == null || aircraft.disabled || aircraft.cockpit.IsDetached()
                || !(Find(aircraft.persistentID.Id) is Crew crew) || crew.FlownBy == Flown.Nobody || crew.FlownBy == Flown.NobodyYet || crew.Pilot != CrewRules.PilotOf(aircraft)
                || !CrewRules.SeatUsable(aircraft, Crew.CopilotSeat))
                return null;
            Player? next = PlayerById(crew.Successor);
            return next != null && next.Owner != null && next.Owner.IsConnected && WithMod.Contains(next.Owner) && StillBelongs(crew, next, aircraft)
                ? next
                : null;
        }

        public static void Tell(CrewBay bay)
        {
            foreach (INetworkPlayer to in WithMod.Where(p => !p.IsHost))
                to.Send(bay);
        }

        public static void Tell(CrewDoor door)
        {
            foreach (INetworkPlayer to in WithMod.Where(p => !p.IsHost))
                to.Send(door);
        }

        public static void Tell(CrewNewPilot change)
        {
            foreach (INetworkPlayer to in WithMod.Where(p => !p.IsHost))
                to.Send(change);
        }

        /// <summary>The aircraft belongs to the copilot now, so the crew list follows.</summary>
        public static void PilotReplaced(Aircraft aircraft, Player next)
        {
            if (!(Find(aircraft.persistentID.Id) is Crew crew))
                return;
            StickHeard.Remove(crew.AircraftId);
            uint old = crew.Pilot;
            if (crew.Successor != next.NetId || !crew.TakeOver())
            {
                Dissolve(crew);
                return;
            }
            Forget(next.NetId);
            Send(PlayerById(old)?.Owner, default);
            Broadcast(crew);
        }

        private static Crew CrewOf(Aircraft aircraft)
        {
            uint id = aircraft.persistentID.Id;
            uint pilot = CrewRules.PilotOf(aircraft);
            if (Crews.TryGetValue(id, out Crew crew))
            {
                if (crew.Pilot == pilot)
                    return crew;
                Dissolve(crew);
            }
            SeatLog.LogTurrets(aircraft);
            var made = new Crew(id, CrewRules.SystemSeats(aircraft), CrewRules.TurretKinds(aircraft), pilot);
            made.SetWeapons(CrewRules.WeaponNames(aircraft));
            made.Fitted = CrewRules.FittedNames(aircraft);
            return Crews[id] = made;
        }

        private static Crew? CrewWith(uint player) =>
            Crews.Values.FirstOrDefault(c => c.Has(player));

        private static Crew? CrewFlownBy(Player player)
        {
            Aircraft aircraft = player.Aircraft;
            return aircraft != null && CrewRules.HasCrewSeats(aircraft) && CrewRules.IsInUse(aircraft) && aircraft.Player == player
                ? CrewOf(aircraft)
                : null;
        }

        private static Func<int, bool> SeatUsable(Aircraft aircraft) => seat => CrewRules.SeatUsable(aircraft, seat);

        private static Func<int, bool> SeatOffered(Aircraft aircraft) => seat => CrewRules.SeatOffered(aircraft, seat);

        private static Func<int, bool> SeatJoinable(Aircraft aircraft) => seat => CrewRules.SeatJoinable(aircraft, seat);

        private static Func<int, bool> TurretUsable(Aircraft aircraft) => turret => CrewRules.TurretUsable(aircraft, turret);

        public static Player? PlayerById(uint id) =>
            UnitRegistry.playerLookup.Values.FirstOrDefault(p => p != null && p.NetId == id);

        /// <summary>Who is in which body, for when they leave or it's killed, and for everyone with the mod to see.</summary>
        private static void AssignBodies(Crew crew)
        {
            if (!CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                return;
            uint[] InOtherOrder(uint[] ids) => ids.Select((_, seat) => ids[CrewTakeover.OriginalPlace(aircraft, seat)]).ToArray();

            uint[] before = InOtherOrder(CrewBodies.Players(crew.AircraftId) ?? new uint[crew.Seats.Length]);
            uint[] bodies = crew.Bodies(before, SeatUsable(aircraft));
            uint[] guns = bodies.Select(id => crew.TurretOf(id) is int turret && turret >= 0 && CrewRules.IsManned(aircraft, turret) ? (uint)turret + 1 : 0).ToArray();
            var seating = new CrewSeating { AircraftId = crew.AircraftId, Players = InOtherOrder(bodies), Guns = InOtherOrder(guns) };
            if (!CrewBodies.Set(seating))
                return;
            foreach (INetworkPlayer to in WithMod.Where(p => !p.IsHost))
                to.Send(seating);
        }

        /// <summary>
        /// After any change to a crew: what follows from the change is settled first, then everyone in it is told. With
        /// nobody flying there is nothing left to settle, everyone keeps the body they have, and only those aboard are told.
        /// </summary>
        private static void Broadcast(Crew crew)
        {
            bool adrift = crew.Adrift;
            if (!adrift)
                Settle(crew);
            foreach (uint id in (adrift ? crew.CrewMembers : crew.Members).ToArray())
                SendState(crew, id);
        }

        /// <summary>
        /// What follows from a crew as it now is, before anyone is told: the laser's spots, the AI pilot, WT
        /// Mouse Aim, the bodies in the seats, who is at which turret and what it aims at, and a countermeasure trigger
        /// nobody can let go of any more. Sends nothing about the crew itself.
        ///
        /// The regular check (Tick) makes two of these checks itself before it gets here, the laser and Mouse Aim: it has
        /// to know whether they changed anything to decide whether to tell the crew at all. Here they run again and find
        /// nothing left to do. It also has the AI pilot looked at (AiCrew.Tick), as here: who has the stick, and then the
        /// flight modes as the aircraft has them, so the crew is never told old ones.
        /// </summary>
        private static void Settle(Crew crew)
        {
            if (CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft shared))
            {
                ShareLaser(crew, shared);
                if (crew.AiPilot)
                    CrewScreens.Try("AI", () => AiCrew.Tick(crew, shared));
            }
            CheckMouseAim(crew);
            AssignBodies(crew);
            ShareGunners(crew.AircraftId, crew.Turrets);
            foreach (uint id in crew.Turrets.Where(p => p != 0))
                CrewTurrets.Target(id, FirstTarget(id));

            // Whoever had the trigger may no longer be able to let go of it.
            bool byCrew = crew.CrewControls(CrewSystem.Countermeasures);
            if (byCrew != CountermeasuresByCrew.Contains(crew.AircraftId) && CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
            {
                HoldCountermeasures(aircraft, false);
                if (byCrew)
                    CountermeasuresByCrew.Add(crew.AircraftId);
                else
                    CountermeasuresByCrew.Remove(crew.AircraftId);
            }
        }

        private static bool ShareLaser(Crew crew, Aircraft aircraft) =>
            crew.ShareLaser(CrewRules.LaserSpots(aircraft), CrewRules.Guided(aircraft), CrewMates.KeepsLaser(crew, aircraft), id => LaserUse(crew, aircraft, id));

        /// <summary>What the laser's idle spots are lent by.</summary>
        private static (int Locked, bool Guided) LaserUse(Crew crew, Aircraft aircraft, uint id)
        {
            bool pilot = id == crew.Pilot;
            int station = pilot ? aircraft.weaponManager.currentWeaponStation?.Number ?? -1 : Selected.TryGetValue(id, out byte selected) ? selected - 1 : -1;
            bool guided = station >= 0 && crew.Guided.Contains((uint)station)
                && (pilot ? !crew.CrewControls(Crew.Weapon(station)) : crew.Controls(id, Crew.Weapon(station)));
            return (CrewMates.LockedOnHost(crew, aircraft, id), guided);
        }

        private static void SendState(Crew crew, uint to)
        {
            // Only the pilot answers requests, and only whoever leads the crew invites people, so only they are told about those.
            bool isPilot = to == crew.Pilot, leads = crew.Leads(to);
            uint[] canInvite = leads && CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft)
                ? CanInvite(crew, aircraft)
                : Array.Empty<uint>();
            if (leads)
                CanInviteSent[crew.AircraftId] = canInvite;
            uint[] withSpots = crew.Laser.Players;
            Send(PlayerById(to)?.Owner, new CrewState
            {
                AircraftId = crew.AircraftId,
                Limit = (byte)crew.Limit,
                // Copies, because the host's own player gets this in the same process.
                Seats = crew.Seats.ToArray(),
                Turrets = crew.Turrets.ToArray(),
                Kinds = crew.Kinds.ToArray(),
                Permissions = crew.Permissions.ToArray(),
                Numbers = crew.Numbers.ToArray(),
                Guided = crew.Guided,
                LaserBusy = crew.LaserBusy,
                LaserTotal = (byte)crew.Laser.Total,
                LaserPlayers = withSpots,
                LaserCounts = withSpots.Select(id => (uint)crew.Laser.Of(id)).ToArray(),
                LaserBorrowed = withSpots.Select(id => (uint)crew.Laser.Borrowed(id)).ToArray(),
                LaserLent = withSpots.Select(id => (uint)crew.Laser.Lent(id)).ToArray(),
                Pending = isPilot ? crew.Pending.ToArray() : Array.Empty<uint>(),
                Invited = leads ? crew.Invited.ToArray() : Array.Empty<uint>(),
                CanInvite = canInvite,
                Asking = crew.Asking.Select(ask => ask.Player).ToArray(),
                AskingFor = crew.Asking.Select(ask => (uint)ask.System).ToArray(),
                Modes = crew.Modes,
                Adrift = crew.Adrift,
                AiPilot = crew.AiPilot,
                AiOwner = crew.AiOwner,
                PilotMouseAim = crew.PilotMouseAim,
                CopilotMouseAim = crew.CopilotMouseAim,
                EveryoneOut = crew.EveryoneOut,
                Loaded = crew.Loaded.ToArray(),
                Drones = crew.Drones.Select(d => d.Unit).ToArray(),
                DronePilots = crew.Drones.Select(d => d.Pilot).ToArray(),
                DronesOff = crew.DronesOff,
                Fitted = isPilot ? crew.Fitted : Array.Empty<string>(),
            });
        }

        private static void Send(INetworkPlayer? to, CrewState state)
        {
            if (to != null && WithMod.Contains(to))
                to.Send(state);
        }

        private static void Notify(INetworkPlayer? to, CrewNotice notice, ushort seconds = 0)
        {
            if (to != null && WithMod.Contains(to))
                to.Send(new CrewNotify { Notice = notice, Seconds = seconds });
        }
    }
}
