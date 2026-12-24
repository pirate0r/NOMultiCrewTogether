using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using NuclearOption.NetworkTransforms;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The copilot becomes the pilot when the pilot is killed, ejects or disconnects. The game ties an aircraft to the PC
    /// that flies it, so the host hands it over: ownership on the network, the simulation and the game's link between
    /// player and aircraft. On PCs with the mod the two pilot bodies also change places in the aircraft's list, because
    /// the game takes the first one for the pilot everywhere. When the pilot ejects with crew aboard but no copilot, the
    /// host simulates the aircraft, with nobody at the controls, until someone takes the copilot seat.
    /// </summary>
    internal static class CrewTakeover
    {
        /// <summary>As long as the game waits between the canopy and the first seat.</summary>
        public const float CanopyTime = 0.25f;

        /// <summary>
        /// Physics steps before a change is applied. An ejected pilot looks up their own body one step after they appear,
        /// and an aircraft that was just handed over needs one to be put back where it was flying.
        /// </summary>
        public const int SettleSteps = 3;

        /// <summary>A seat is out of the aircraft in about 10 physics steps. One that gets stuck may not hold up the handover.</summary>
        private const int RailSteps = 50;

        /// <summary>The latest pilot of each aircraft that was taken over, and how many times that happened.</summary>
        private static readonly Dictionary<uint, CrewNewPilot> Latest = new Dictionary<uint, CrewNewPilot>();

        /// <summary>How many of those this PC has carried out. Odd means the first two bodies have changed places.</summary>
        private static readonly Dictionary<uint, int> Applied = new Dictionary<uint, int>();
        /// <summary>Aircraft whose new pilot this PC hadn't heard of yet, as when it has only just joined the match.</summary>
        private static readonly HashSet<uint> Unlinked = new HashSet<uint>();

        /// <summary>Waiting for the aircraft to settle before applying one.</summary>
        private static readonly HashSet<uint> Settling = new HashSet<uint>();

        /// <summary>Host: aircraft whose pilot is on the way out, so nothing starts twice.</summary>
        private static readonly HashSet<uint> Leaving = new HashSet<uint>();

        /// <summary>Host: the aircraft whose pilot is being killed right now, which the game would give up on.</summary>
        private static Aircraft? saving;

        private static readonly AccessTools.FieldRef<Aircraft, bool> Ejected = GameMembers.Ejected();
        private static readonly AccessTools.FieldRef<Aircraft, bool> SimChosen = AccessTools.FieldRefAccess<Aircraft, bool>("initializedLocalSim");
        private static readonly AccessTools.FieldRef<Aircraft, Canopy[]> CanopiesOf = GameMembers.Canopies();
        private static readonly AccessTools.FieldRef<Aircraft, List<AeroPart>> AeroPartsOf = AccessTools.FieldRefAccess<Aircraft, List<AeroPart>>("partsWithAero");
        private static readonly AccessTools.FieldRef<Aircraft, List<ControlSurface>> SurfacesOf = AccessTools.FieldRefAccess<Aircraft, List<ControlSurface>>("controlSurfaces");
        private static readonly AccessTools.FieldRef<EjectionSeat, UnitPart> SeatPart = AccessTools.FieldRefAccess<EjectionSeat, UnitPart>("cockpitPart");
        private static readonly AccessTools.FieldRef<EjectionSeat, Rigidbody> SeatRail = AccessTools.FieldRefAccess<EjectionSeat, Rigidbody>("cockpitRB");
        private static readonly AccessTools.FieldRef<FuelTank, UnitPart> PartOf = AccessTools.FieldRefAccess<FuelTank, UnitPart>("part");
        private static readonly AccessTools.FieldRef<AircraftNetworkTransform, Mirage.ExponentialMovingAverage> ClockOffset =
            AccessTools.FieldRefAccess<AircraftNetworkTransform, Mirage.ExponentialMovingAverage>("clientAuthOffset");
        private static readonly AccessTools.FieldRef<AircraftNetworkTransform, Mirage.ExponentialMovingAverage> RoundTrip =
            AccessTools.FieldRefAccess<AircraftNetworkTransform, Mirage.ExponentialMovingAverage>("clientRttEMA");
        private static readonly AccessTools.FieldRef<AircraftNetworkTransform, double> LastReceived =
            AccessTools.FieldRefAccess<AircraftNetworkTransform, double>("lastReceivedClientTime");
        private static readonly FieldInfo PositionQueue = AccessTools.Field(typeof(AircraftNetworkTransform), "_clientAuthQueue");
        private static readonly MethodInfo StartSending = AccessTools.Method(typeof(AircraftNetworkTransform), "OnStartClient");
        private static readonly MethodInfo StartAero = AccessTools.Method(typeof(AeroPart), "AeroPart_OnInitialize");
        private static readonly MethodInfo StartSurface = AccessTools.Method(typeof(ControlSurface), "ControlSurface_OnInitialize");
        private static readonly AccessTools.FieldRef<Aircraft, Unit> LoadOf = AccessTools.FieldRefAccess<Aircraft, Unit>("slungUnit");
        private static readonly AccessTools.FieldRef<SlingloadHook, ConfigurableJoint> RopeOf =
            AccessTools.FieldRefAccess<SlingloadHook, ConfigurableJoint>("joint");
        private static readonly MethodInfo HookUp = AccessTools.Method(typeof(Aircraft), "ApplySlingLoadAttachment");
        private static readonly FieldInfo Checker = AccessTools.Field(typeof(Aircraft), "partChecker");
        private static readonly MethodInfo EjectEveryone = AccessTools.Method(typeof(Aircraft), "EjectionSequence");
        private static readonly MethodInfo EjectAfterDeath = AccessTools.Method(typeof(Pilot), "CommandEjection");

        public static void Clear()
        {
            Latest.Clear();
            Applied.Clear();
            Unlinked.Clear();
            Settling.Clear();
            Leaving.Clear();
            saving = null;
        }

        /// <summary>
        /// The body that sat in a seat when the aircraft spawned. Its place and the seat's name stay the same, whoever
        /// is the pilot by now.
        /// </summary>
        public static Pilot OriginalBody(Aircraft aircraft, int seat) => aircraft.pilots[OriginalPlace(aircraft, seat)];

        /// <summary>From a place in the aircraft's list to the one when it spawned, and just as well the other way round.</summary>
        public static int OriginalPlace(Aircraft aircraft, int seat) =>
            seat <= Crew.CopilotSeat && Swapped(aircraft) ? Crew.CopilotSeat - seat : seat;

        private static int AppliedTo(uint aircraftId) => Applied.TryGetValue(aircraftId, out int count) ? count : 0;

        private static bool Swapped(Aircraft aircraft) => AppliedTo(aircraft.persistentID.Id) % 2 == 1;

        /// <summary>Still in the air and whole, with crew aboard and nobody at the controls.</summary>
        public static bool IsUnflown(Aircraft aircraft) =>
            !aircraft.disabled && Latest.TryGetValue(aircraft.persistentID.Id, out CrewNewPilot change) && change.Pilot == 0 && change.Why != PilotLost.Drone;

        // Host

        /// <summary>For a player who has just connected.</summary>
        public static void TellAll(INetworkPlayer to)
        {
            foreach (CrewNewPilot change in Latest.Values)
                to.Send(change);
        }

        /// <summary>With a capsule or under a rotor, ejecting is the end of the flight for everyone. So is getting out on the ground, or with no pilot left.</summary>
        private static bool OnlyPilotLeaves(Aircraft aircraft) =>
            (aircraft.Player != null || AiCrew.FliesForCrew(aircraft)) && CrewExit.How(aircraft) != Exit.Together && !aircraft.IsLanded();

        public static void LoseCanopy(Aircraft aircraft)
        {
            CrewHost.Tell(new CrewNewPilot { AircraftId = aircraft.persistentID.Id, Why = PilotLost.Ejecting });
            CrewScreens.Try("canopy", () => EjectCanopies(aircraft));
        }

        /// <summary>Someone took the copilot seat of an aircraft nobody flies.</summary>
        public static void TakeControls(Aircraft aircraft, Player next) => HandOver(aircraft, next, PilotLost.Ejected);

        /// <summary>The pilot hands their aircraft to the AI and stays aboard. The crew list has them in the copilot seat already.</summary>
        public static void HandToAi(Aircraft aircraft) => HandOver(aircraft, null, PilotLost.Ai);

        /// <summary>The player who handed it to the AI takes the pilot seat back from the copilot seat, as a copilot takes over.</summary>
        public static void TakeBackFromAi(Aircraft aircraft, Player next) => HandOver(aircraft, next, PilotLost.Ai);

        /// <summary>A dropped aircraft goes to a crew member, or back to the AI with null.</summary>
        public static void HandDrone(Aircraft drone, Player? next) => HandOver(drone, next, PilotLost.Drone);

        private static void Begin(Aircraft aircraft, PilotLost why)
        {
            if (Leaving.Add(aircraft.persistentID.Id))
                Plugin.Instance.StartCoroutine(Run(aircraft, why));
        }

        private static IEnumerator Run(Aircraft aircraft, PilotLost why)
        {
            uint id = aircraft.persistentID.Id;
            Player before = aircraft.Player;
            var step = new WaitForFixedUpdate();
            if (why == PilotLost.Ejected)
            {
                if (CrewExit.How(aircraft) == Exit.Seat)
                {
                    LoseCanopy(aircraft);
                    yield return new WaitForSeconds(CanopyTime);
                }
                if (StillTheirs(aircraft, before) && !CrewHost.HasCrew(aircraft))
                {
                    // The crew was lost in the meantime, so it goes the game's way after all.
                    Leaving.Remove(id);
                    Ejected(aircraft) = true;
                    EjectEveryone.Invoke(aircraft, null);
                    yield break;
                }
                if (StillTheirs(aircraft, before) && !aircraft.pilots[Crew.PilotSeat].dead)
                {
                    CrewScreens.Try("door", () => CrewDoors.Open(aircraft, Crew.PilotSeat));
                    CrewScreens.Try("ejection", () => aircraft.SpawnEjectingPilot(new PilotIndex(Crew.PilotSeat)));
                }
            }
            for (int i = 0; i < SettleSteps; i++)
                yield return step;
            // The seat goes along with the aircraft until it's out, and a handover puts the aircraft somewhere else for a moment.
            for (int i = 0; i < RailSteps && why == PilotLost.Ejected && IsOnRail(before); i++)
                yield return step;

            Leaving.Remove(id);
            if (!StillTheirs(aircraft, before))
                yield break;
            Player? next = CrewHost.Successor(aircraft);
            if (next != null || (why == PilotLost.Ejected && CrewHost.HasCrew(aircraft)))
            {
                HandOver(aircraft, next, why);
                yield break;
            }
            Plugin.Log.LogInfo($"Nobody left to take over {aircraft.unitName}.");
            GiveUp(aircraft, why);
        }

        private static bool IsOnRail(Player who) =>
            who != null && who.PilotDismounted is PilotDismounted outside && outside != null && outside.IsOnEjectionRail;

        /// <summary>What the game does with an aircraft that lost its pilot.</summary>
        private static void GiveUp(Aircraft aircraft, PilotLost why)
        {
            aircraft.DisableUnit();
            if (why == PilotLost.Killed)
                EjectAfterDeath.Invoke(aircraft.pilots[Crew.PilotSeat], null);
        }

        private static bool StillTheirs(Aircraft aircraft, Player before) =>
            aircraft != null && !aircraft.disabled && ReferenceEquals(aircraft.Player, before);

        /// <param name="next">Null when there's only crew left who could still take the copilot seat.</param>
        private static void HandOver(Aircraft aircraft, Player? next, PilotLost why)
        {
            // They may be flying something this one dropped, and can only have one.
            if (next != null && why != PilotLost.Drone && CrewHost.Find(aircraft.persistentID.Id)?.Return(next.NetId) == true)
                CrewDrones.Settle();
            bool done = false;
            CrewScreens.Try("takeover", () =>
            {
                Transfer(aircraft, next, why);
                done = true;
            });
            // Otherwise it would stay in the match with nobody in it.
            if (!done && !aircraft.disabled)
                CrewScreens.Try("giving up the aircraft", () => GiveUp(aircraft, why));
        }

        private static void Transfer(Aircraft aircraft, Player? next, PilotLost why)
        {
            uint id = aircraft.persistentID.Id;
            Handing handing = HandOverRule.Of(why, next == null ? 0 : next.NetId);
            Plugin.Log.LogInfo($"{(next == null ? "Nobody" : next.GetPlayerName().ToString())} takes over {aircraft.unitName}, pilot {why}.");
            // The AI flying for a crew lets go first: its pilot is lost, or the player who handed it over takes the seat back.
            // Afterwards the aircraft has its new pilot and no longer counts as the AI's.
            if (!HandOverRule.IsDrone(handing) && AiCrew.FliesForCrew(aircraft))
                CrewScreens.Try("AI", () => AiCrew.StopAi(aircraft));
            GiveAuthority(aircraft, next);

            var change = new CrewNewPilot { AircraftId = id, Pilot = next == null ? 0 : next.NetId, Count = (byte)(AppliedTo(id) + HandOverRule.Steps(handing)), Why = why };
            Latest[id] = change;
            CrewHost.Tell(change);
            // Even if something in it fails here, the crew has to match who owns the aircraft now.
            CrewScreens.Try("takeover on this PC", () => Apply(aircraft, change));
            // The crew list follows.
            switch (handing)
            {
                case Handing.ToAi:
                    CrewHost.HandedToAi(aircraft);
                    break;
                case Handing.ToCrew:
                    CrewHost.PilotReplaced(aircraft, next!);
                    break;
                case Handing.ToNobody:
                    // Nobody aboard after all, so there's nothing to keep it flying for.
                    if (!CrewHost.LosePilot(aircraft))
                        aircraft.DisableUnit();
                    break;
            }
        }

        /// <summary>Host: the aircraft is the new pilot's in the game's own terms, or nobody's.</summary>
        private static void GiveAuthority(Aircraft aircraft, Player? next)
        {
            NetworkIdentity identity = aircraft.Identity;
            // The new pilot's PC only reports changes, so a trigger the old pilot held would stay held for everyone else.
            aircraft.ClearWeaponStates();
            if (identity.Owner != null)
                identity.RemoveClientAuthority();
            // Before the new owner is told, because that message carries it.
            aircraft.NetworkplayerRef = next == null ? default : next.PlayerRef;
            if (next != null)
                identity.AssignClientAuthority(next.Owner);
            ForgetOldClock(aircraft);
        }

        /// <summary>
        /// The host checks the owner's positions against that PC's clock. The new owner's clock is another one, and
        /// rejected positions count against the player.
        /// </summary>
        private static void ForgetOldClock(Aircraft aircraft)
        {
            AircraftNetworkTransform sync = aircraft.GetComponent<AircraftNetworkTransform>();
            // What the game does at spawn: new checks that start here.
            sync.Setup(sync.SendBatcher);
            ClockOffset(sync).Reset();
            RoundTrip(sync).Reset();
            LastReceived(sync) = 0.0;
            AccessTools.Method(PositionQueue.FieldType, "Clear").Invoke(PositionQueue.GetValue(sync), null);
        }

        // Every PC with the mod

        public static void OnNewPilot(CrewNewPilot change)
        {
            bool known = CrewRules.TryGetAircraft(change.AircraftId, out Aircraft aircraft);
            if (change.Why == PilotLost.Ejecting)
            {
                if (known)
                    CrewScreens.Try("canopy", () => EjectCanopies(aircraft));
                return;
            }
            Latest[change.AircraftId] = change;
            if (known)
                Settle(aircraft);
        }

        /// <summary>For aircraft that appear after the message about them, as when joining a running match.</summary>
        public static void Refresh()
        {
            foreach (uint id in Latest.Keys.ToArray())
            {
                if (AppliedTo(id) != Latest[id].Count && CrewRules.TryGetAircraft(id, out Aircraft aircraft))
                    Settle(aircraft);
            }
            foreach (uint id in Unlinked.ToArray())
            {
                // The game tells every PC who the pilot is. What's missing is the rest that goes by it.
                if (CrewRules.TryGetAircraft(id, out Aircraft aircraft) && !aircraft.disabled && aircraft.Player is Player pilot
                    && pilot != null && pilot.NetId == Latest[id].Pilot)
                {
                    Unlinked.Remove(id);
                    CrewScreens.Try("late pilot", () => Link(aircraft, pilot));
                    CrewScreens.Try("seat view", () => CrewView.Refresh(aircraft));
                }
            }
        }

        private static void Link(Aircraft aircraft, Player pilot)
        {
            aircraft.pilots[Crew.PilotSeat].player = pilot;
            if (pilot.Aircraft != aircraft)
                pilot.SetAircraft(aircraft);
            aircraft.SetUnitName();
        }

        private static void Settle(Aircraft aircraft)
        {
            // The host applies its own at once.
            if (!aircraft.IsServer && Settling.Add(aircraft.persistentID.Id))
                Plugin.Instance.StartCoroutine(Latest.TryGetValue(aircraft.persistentID.Id, out CrewNewPilot change) && change.Why == PilotLost.Drone
                    ? ApplyDrone(aircraft, aircraft.persistentID.Id) : ApplySettled(aircraft, aircraft.persistentID.Id));
        }

        /// <summary>
        /// Nobody leaves a seat for a drone, and the host stopped flying it when it sent this. So it's applied as soon as
        /// this PC has the authority over it, which may come just before or after this message.
        /// </summary>
        private static IEnumerator ApplyDrone(Aircraft aircraft, uint id)
        {
            var step = new WaitForFixedUpdate();
            // Only the new pilot's PC gets the authority.
            while (aircraft != null && !aircraft.disabled && Settling.Contains(id) && Latest.TryGetValue(id, out CrewNewPilot waiting)
                && GameManager.GetLocalPlayer(out Player me) && waiting.Pilot == me.NetId && !aircraft.Identity.HasAuthority)
                yield return step;
            if (!Settling.Remove(id))
                yield break;
            if (aircraft != null && Latest.TryGetValue(id, out CrewNewPilot change) && AppliedTo(id) != change.Count)
                CrewScreens.Try("takeover", () => Apply(aircraft, change));
            CrewClient.UseHeldState();
        }

        private static IEnumerator ApplySettled(Aircraft aircraft, uint id)
        {
            var step = new WaitForFixedUpdate();
            for (int i = 0; i < SettleSteps; i++)
                yield return step;
            // The game places aircraft once a frame, and moves the body in the step after.
            yield return null;
            yield return step;
            // Not there any more when the match has ended in the meantime.
            if (!Settling.Remove(id))
                yield break;
            if (aircraft != null && Latest.TryGetValue(id, out CrewNewPilot change) && AppliedTo(id) != change.Count)
                CrewScreens.Try("takeover", () => Apply(aircraft, change));
            CrewClient.UseHeldState();
        }

        /// <summary>The host's crew list for a new pilot only makes sense once the aircraft has them as its pilot.</summary>
        public static bool IsSettling => Settling.Count > 0;

        /// <summary>
        /// Every PC: puts the host's word about a new pilot into effect here. The same steps for every kind of hand-over,
        /// in this order: whoever flew it here lets go, the new pilot's PC gets its screens and view, the players and
        /// bodies are put right, and then either nobody is at the controls (NobodyFlies) or the new pilot is (Link, and
        /// TakeOn on their own PC).
        /// </summary>
        private static void Apply(Aircraft aircraft, CrewNewPilot change)
        {
            uint id = aircraft.persistentID.Id;
            Handing handing = HandOverRule.Of(change.Why, change.Pilot);
            Player? next = UnitRegistry.playerLookup.Values.FirstOrDefault(p => p != null && p.NetId == change.Pilot);
            bool swap = (change.Count - AppliedTo(id)) % 2 != 0;
            bool isMe = next != null && next.IsLocalPlayer;
            bool wasMe = !isMe && GameManager.IsLocalAircraft(aircraft);
            bool drone = HandOverRule.IsDrone(handing);
            // The pilot stays aboard as crew when handing the aircraft to the AI.
            bool toAi = handing == Handing.ToAi;
            // The host keeps simulating an aircraft it takes over itself, or that nobody flies. Stopping and starting it again
            // in one frame puts parts back on it before the game has finished taking them off, and it falls apart.
            bool keep = aircraft.LocalSim && (isMe || (next == null && change.Pilot == 0 && aircraft.IsServer));

            if (drone && aircraft.IsServer && next != null)
                CrewScreens.Try("AI", () => CrewDrones.StopAi(aircraft));
            if (wasMe)
                CrewScreens.Try("leaving as pilot", () => LetGo(aircraft, drone, keep, toAi));
            // The host, when nobody was flying it.
            else if (aircraft.LocalSim && !keep)
                CrewScreens.Try("simulation", () => StopSimulating(aircraft));
            if (isMe)
            {
                // Without a pilot the crew have no screens, and the pilot's are made from them.
                CrewScreens.Try("screens", () => CrewScreens.Board(aircraft));
                CrewScreens.Try("pilot's view", () => CrewView.BecomePilot(aircraft, drone ? Crew.PilotSeat : Crew.CopilotSeat));
            }

            foreach (Player old in UnitRegistry.playerLookup.Values.Where(p => p != null && p != next && p.Aircraft == aircraft).ToArray())
            {
                old.RemoveAircraft(aircraft);
                GameMembers.ForgetUnit(old);
            }
            Applied[id] = change.Count;
            Unlinked.Remove(id);
            if (swap)
                SwapBodies(aircraft);
            if (!drone)
                CrewScreens.Try("view point", () => CrewView.PilotChanged(aircraft));
            Ejected(aircraft) = false;
            if (next == null)
            {
                // A pilot this PC doesn't know yet, or nobody.
                if (change.Pilot != 0)
                    Unlinked.Add(id);
                else
                    NobodyFlies(aircraft, handing, keep);
                return;
            }

            // The game's own message about this may still be on its way.
            aircraft.playerRef = next.PlayerRef;
            Link(aircraft, next);
            if (isMe)
                TakeOn(aircraft, next, change.Why, keep);
            else
                CrewScreens.Try("seat view", () => CrewView.Refresh(aircraft));
        }

        /// <summary>The copilot's body becomes the pilot's, and the other way round: the new pilot flies from where they sit.</summary>
        private static void SwapBodies(Aircraft aircraft)
        {
            Pilot[] bodies = aircraft.pilots;
            (bodies[Crew.PilotSeat], bodies[Crew.CopilotSeat]) = (bodies[Crew.CopilotSeat], bodies[Crew.PilotSeat]);
            bodies[Crew.PilotSeat].AssignPilotNumber(new PilotIndex(Crew.PilotSeat));
            bodies[Crew.CopilotSeat].AssignPilotNumber(new PilotIndex(Crew.CopilotSeat));
            bodies[Crew.CopilotSeat].player = null;
        }

        /// <summary>
        /// No player is its pilot now. The host simulates it from here, and starts the AI for one that was handed to it:
        /// the dropped aircraft's own, or the AI crew's for a pilot's aircraft. With nobody taking over it just flies on.
        /// </summary>
        private static void NobodyFlies(Aircraft aircraft, Handing handing, bool keep)
        {
            aircraft.playerRef = default;
            aircraft.pilots[Crew.PilotSeat].player = null;
            aircraft.SetUnitName();
            if (aircraft.IsServer && !keep)
                CrewScreens.Try("simulation", () => Simulate(aircraft));
            if (aircraft.IsServer && HandOverRule.IsDrone(handing))
                CrewScreens.Try("AI", () => CrewDrones.StartAi(aircraft));
            if (aircraft.IsServer && handing == Handing.ToAi)
                CrewScreens.Try("AI", () => AiCrew.StartAi(aircraft));
            CrewScreens.Try("seat view", () => CrewView.Refresh(aircraft));
        }

        private static void EjectCanopies(Aircraft aircraft)
        {
            foreach (Canopy canopy in CanopiesOf(aircraft).Where(c => c != null))
                canopy.Eject();
        }

        /// <summary>The old pilot's PC, when they were killed or ejected. What the game does when their aircraft is lost.</summary>
        /// <param name="staysAboard">They handed it to the AI, and the host's word about the crew puts them in the copilot seat.</param>
        private static void LetGo(Aircraft aircraft, bool drone, bool keep, bool staysAboard)
        {
            Player me = aircraft.pilots[Crew.PilotSeat].player;
            if (!keep)
                StopSimulating(aircraft);
            aircraft.pilots[Crew.PilotSeat].SwitchState(null);
            CrewFlight.Stop();
            CrewScreens.LeaveAsPilot(aircraft);
            if (drone)
                CrewDrones.HandedBack(aircraft);
            if (staysAboard)
                return;
            // Back to their seat, as soon as the host's word about the crew is used.
            if (drone && me != null && CrewClient.Crew?.IsCrew(me.NetId) == true)
                return;
            if (drone)
                SceneSingleton<CameraStateManager>.i.SetFollowingUnit(null);
            if (me != null)
                me.ShowMap(5f);
        }

        /// <summary>
        /// That merges the cockpit's physics body into the aircraft's. A seat still on its way out goes by the old one, and
        /// without it stops halfway and stays in the aircraft, with the pilot and their view.
        /// </summary>
        private static void KeepSeatsGoing(Aircraft aircraft)
        {
            foreach (EjectionSeat seat in UnityEngine.Object.FindObjectsByType<EjectionSeat>(FindObjectsSortMode.None))
            {
                if (seat.IsOnEjectionRail && SeatPart(seat) != null && SeatPart(seat).parentUnit == aircraft)
                    SeatRail(seat) = SeatPart(seat).rb;
            }
        }

        private static void StopSimulating(Aircraft aircraft)
        {
            // The game does this on other PCs when they lose the aircraft, but not on the host.
            if (aircraft.LocalSim)
            {
                aircraft.SetLocalSim(false);
                CrewScreens.Try("ejection seats", () => KeepSeatsGoing(aircraft));
            }
            CrewScreens.Try("sling load", () => HookUpAgain(aircraft));
            foreach (FuelTank tank in aircraft.GetFuelTanks().Where(t => t != null))
                tank.enabled = false;
        }

        /// <summary>The new pilot's PC: simulates the aircraft from here on, and everything in it is the pilot's.</summary>
        private static void TakeOn(Aircraft aircraft, Player me, PilotLost why, bool keep)
        {
            // With the hover on, the aircraft's throttle is the hover's own output: its hold-height setting instead.
            float throttle = aircraft.IsAutoHoverEnabled() ? CrewFlight.HoverHold(aircraft) : aircraft.GetInputs().throttle;
            CrewFlight.Stop();
            if (!keep)
                CrewScreens.Try("simulation", () => Simulate(aircraft));
            // A player's aircraft always has full physics (Aircraft.SetLocalSim); the game only changes it for ones without a player.
            else if (aircraft.simplePhysics)
                Plugin.Instance.StartCoroutine(FullPhysics(aircraft));
            me.AttachToAircraft(aircraft);
            Pilot body = aircraft.pilots[Crew.PilotSeat];
            body.SwitchState(body.playerState);
            CrewFlight.KeepThrottle(body.playerState, throttle);
            CrewScreens.Try("pilot's screens", () => CrewScreens.BecomePilot(aircraft));
            CrewClient.Show(why switch
            {
                PilotLost.Killed => "The pilot was killed. You're the pilot now.",
                PilotLost.Ejected => "The pilot ejected. You're the pilot now.",
                PilotLost.Drone => $"You're flying the {aircraft.definition.unitName}.",
                PilotLost.Ai => "You're the pilot again.",
                _ => "The pilot disconnected. You're the pilot now.",
            });
        }

        /// <summary>
        /// The game can switch an aircraft to being simulated here, but it starts these parts only when one spawns. Looked
        /// up first, because a simulated aircraft's parts aren't attached to each other any more.
        /// </summary>
        private static void Simulate(Aircraft aircraft)
        {
            ControlSurface[] surfaces = aircraft.GetComponentsInChildren<ControlSurface>(true);
            LandingGear[] gear = aircraft.GetComponentsInChildren<LandingGear>(true);
            AircraftNetworkTransform sync = aircraft.GetComponent<AircraftNetworkTransform>();

            foreach (FuelTank tank in aircraft.GetFuelTanks().Where(t => t != null))
            {
                // Other PCs keep count of the fuel, but not of what it weighs.
                float burnt = tank.GetCapacity() * aircraft.fuelLevel - tank.GetLevel();
                if (burnt > 0f && PartOf(tank) != null && !PartOf(tank).IsDetached())
                    PartOf(tank).ModifyMass(-burnt);
                tank.enabled = true;
            }

            // Otherwise the game logs an error for the switch, and then does it anyway.
            SimChosen(aircraft) = false;
            aircraft.SetLocalSim(true);

            foreach (AeroPart part in AeroPartsOf(aircraft).Where(p => p != null && !p.IsDetached()).ToArray())
                StartAero.Invoke(part, null);
            // They're still on the list if this PC simulated it before, and would count twice.
            SurfacesOf(aircraft).Clear();
            foreach (ControlSurface surface in surfaces)
                StartSurface.Invoke(surface, null);
            foreach (LandingGear leg in gear)
                leg.enabled = aircraft.gearState != LandingGear.GearState.LockedRetracted;
            CrewScreens.Try("sling load", () => HookUpAgain(aircraft));
            // In a list, because an aircraft on its own also counts as a yes or no, which is another way to call this.
            Checker.SetValue(aircraft, Activator.CreateInstance(Checker.FieldType, new object[] { aircraft }));
            // Only acts on a PC that owns the aircraft and isn't the host, which is when it's needed.
            StartSending.Invoke(sync, null);
        }

        /// <summary>What Aircraft.SetPhysicsMode does: waits for a physics step first.</summary>
        private static IEnumerator FullPhysics(Aircraft aircraft)
        {
            yield return new WaitForFixedUpdate();
            if (aircraft != null && aircraft.simplePhysics)
                aircraft.SetComplexPhysics();
        }

        /// <summary>A load's rope has a joint only on the PC that simulates the aircraft, made when it's hooked up.</summary>
        private static void HookUpAgain(Aircraft aircraft)
        {
            Unit load = LoadOf(aircraft);
            SlingloadHook hook = aircraft.weaponStations.SelectMany(s => s.Weapons).OfType<SlingloadHook>().FirstOrDefault();
            if (load == null || hook == null)
                return;
            if (RopeOf(hook) != null)
                UnityEngine.Object.Destroy(RopeOf(hook));
            SlingloadHook.DeployState state = hook.deployState;
            hook.deployState = SlingloadHook.DeployState.Retracted;
            HookUp.Invoke(aircraft, new object[] { load, state });
        }

        /// <summary>The game gives the aircraft up when its pilot dies. With a copilot to take over, it doesn't.</summary>
        [HarmonyPatch(typeof(Pilot), nameof(Pilot.ApplyDamage))]
        private static class PilotKilled
        {
            private static void Prefix(Pilot __instance, out bool __state)
            {
                Aircraft aircraft = __instance.aircraft;
                __state = !__instance.dead && !__instance.ejected && aircraft != null && aircraft.IsServer
                    && aircraft.pilots.Length > 1 && aircraft.pilots[Crew.PilotSeat] == __instance
                    && CrewHost.Successor(aircraft) != null;
                if (__state)
                    saving = aircraft;
            }

            private static void Finalizer(Pilot __instance, bool __state)
            {
                if (!__state)
                    return;
                saving = null;
                // Started rather than done here, so the other PCs hear of the death first.
                if (__instance.dead)
                    Begin(__instance.aircraft, PilotLost.Killed);
            }
        }

        [HarmonyPatch(typeof(Unit), nameof(Unit.DisableUnit))]
        private static class KeepAircraft
        {
            private static bool Prefix(Unit __instance) => saving is null || __instance != saving;
        }

        [HarmonyPatch(typeof(Pilot), "CommandEjection")]
        private static class NoEjectionAfterDeath
        {
            private static bool Prefix(Pilot __instance) => saving is null || __instance.aircraft != saving;
        }

        [HarmonyPatch(typeof(Aircraft), "EjectionSequence")]
        private static class PilotEjects
        {
            private static bool Prefix(Aircraft __instance)
            {
                if (!__instance.IsServer)
                    return true;
                if (!Leaving.Contains(__instance.persistentID.Id))
                {
                    // With a copilot they fly on. With other crew it flies on too, as long as someone is aboard.
                    bool goesOn = OnlyPilotLeaves(__instance) && (CrewHost.Successor(__instance) != null
                        || (!__instance.pilots[Crew.PilotSeat].dead && CrewHost.HasCrew(__instance)));
                    if (!goesOn)
                    {
                        CrewExit.EveryoneLeaves(__instance);
                        return true;
                    }
                    Begin(__instance, PilotLost.Ejected);
                }
                // It flies on, and the next pilot can eject as well.
                Ejected(__instance) = false;
                return false;
            }
        }

        /// <summary>The game removes the aircraft of a player who disconnects, so it must not be theirs by then.</summary>
        [HarmonyPatch(typeof(NetworkManagerNuclearOption), "OnServerDisconnect")]
        private static class PilotDisconnects
        {
            private static void Prefix(INetworkPlayer networkPlayer)
            {
                CrewScreens.Try("takeover after a disconnect", () =>
                {
                    if (networkPlayer.TryGetPlayer(out Player flyer) && CrewDrones.GiveBack(flyer.Aircraft))
                        return;
                    if (!networkPlayer.TryGetPlayer(out Player player) || !(player.Aircraft is Aircraft aircraft) || aircraft == null
                        || aircraft.Player != player)
                        return;
                    if (CrewRules.OnGround(aircraft) && CrewHost.HasCrew(aircraft))
                    {
                        // The game's own ejection, for everyone. Without a pilot it doesn't come back here as a takeover.
                        HandOver(aircraft, null, PilotLost.Disconnected);
                        aircraft.StartEjectionSequence();
                    }
                    else if (CrewHost.Successor(aircraft) is Player next)
                        HandOver(aircraft, next, PilotLost.Disconnected);
                });
            }
        }
    }

    /// <summary>
    /// On the ground the game opens the canopies for an ejection instead of jettisoning them (Aircraft.RpcJettisonCanopy).
    /// With this mod an aircraft flies on after its canopy went, when the pilot ejected in the air and the copilot took
    /// over. The canopy is destroyed by then, the game's Canopy.OpenHinges fails on it, and the ejection stops halfway
    /// with nobody out and the eject key dead. A canopy that's gone is left alone.
    /// </summary>
    [HarmonyPatch(typeof(Canopy))]
    internal static class GoneCanopy
    {
        [HarmonyPrefix, HarmonyPatch(nameof(Canopy.OpenHinges))]
        private static bool Open(Canopy __instance) => __instance != null;

        [HarmonyPrefix, HarmonyPatch(nameof(Canopy.CloseHinges))]
        private static bool Close(Canopy __instance) => __instance != null;
    }
}
