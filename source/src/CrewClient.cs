using System;
using System.Collections.Generic;
using System.Linq;
using Mirage;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Runs for every player. Keeps the host's latest word on this player's crew and sends what they do.</summary>
    internal static class CrewClient
    {
        private static NetworkClient? client;
        private static string notice = "";
        private static float noticeUntil;

        /// <summary>The crew this player flies with, including as pilot. Null when there is none.</summary>
        public static Crew? Crew { get; private set; }

        /// <summary>True once the host has shown it runs the same version of the mod.</summary>
        public static bool HostHasMod { get; private set; }

        /// <summary>The protocol of a host whose version doesn't work with this one, or null if none has said hello.</summary>
        private static byte? hostOther;

        public static bool Waiting { get; private set; }

        /// <summary>Aircraft this player is invited to, oldest first.</summary>
        public static uint[] Invites { get; private set; } = Array.Empty<uint>();

        /// <summary>Pilot: players who can be invited right now.</summary>
        public static uint[] CanInvite { get; private set; } = Array.Empty<uint>();

        /// <summary>
        /// Pilot: until when the controls just taken back stay theirs, whatever the host still says. It ends by itself in
        /// case the host never got the message.
        /// </summary>
        private static float takingBackUntil;
        private const float TakeBackWait = 3f;

        /// <summary>The cooldown the host last heard from this player, or -1.</summary>
        private static int cooldownSent = -1;

        /// <summary>What the host said while an aircraft was being handed over, for when that's done.</summary>
        private static CrewState? heldState;

        public static string Notice => Time.unscaledTime < noticeUntil ? notice : "";

        public static void Start(NetworkClient networkClient)
        {
            client = networkClient;
            Forget();
            // The host's own side has started already, and cleared this itself.
            if (!networkClient.IsHost)
            {
                CrewTakeover.Clear();
                CrewBodies.Clear();
            }
            OtherMods.Start();
            HostHasMod = networkClient.IsHost;
            AiCrew.Apply();
            // Only the host can send to this handler, and it only greets after accepting us.
            networkClient.MessageHandler.RegisterHandler<CrewHello>(OnHello, true);
            networkClient.MessageHandler.RegisterHandler<CrewState>(OnState, true);
            networkClient.MessageHandler.RegisterHandler<CrewHostOptions>(AiCrew.Hear, true);
            networkClient.MessageHandler.RegisterHandler<CrewNotify>(OnNotify, true);
            networkClient.MessageHandler.RegisterHandler<CrewJoinable>(OnJoinable, true);
            networkClient.MessageHandler.RegisterHandler<CrewInvites>(OnInvites, true);
            networkClient.MessageHandler.RegisterHandler<CrewGunners>(OnGunners, true);
            networkClient.MessageHandler.RegisterHandler<CrewTurretView>(OnTurretView, true);
            networkClient.MessageHandler.RegisterHandler<CrewOrder>(OnOrder, true);
            networkClient.MessageHandler.RegisterHandler<CrewContacts>(OnContacts, true);
            networkClient.MessageHandler.RegisterHandler<CrewStick>(OnStick, true);
            networkClient.MessageHandler.RegisterHandler<CrewFlightKey>(OnFlightKey, true);
            networkClient.MessageHandler.RegisterHandler<CrewNewPilot>(OnNewPilot, true);
            networkClient.MessageHandler.RegisterHandler<CrewDoor>(OnDoor, true);
            networkClient.MessageHandler.RegisterHandler<CrewBay>(OnBay, true);
            networkClient.MessageHandler.RegisterHandler<CrewSeating>(OnSeating, true);
            networkClient.MessageHandler.RegisterHandler<CrewTargets>(OnMate, true);
            networkClient.MessageHandler.RegisterHandler<CrewOffer>(OnOffer, true);
            networkClient.MessageHandler.RegisterHandler<CrewBusy>(OnBusy, true);
            networkClient.MessageHandler.RegisterHandler<CrewAiOrders>((_, __) => { }, true);
            networkClient.MessageHandler.RegisterHandler<CrewLaunch>(OnLaunch, true);
        }

        /// <summary>
        /// What this PC knows of the mission as a client, which a new mission must not inherit. One list for starting and
        /// for stopping, so neither can miss a part. What the views and screens hold of the game is taken down in Stop.
        /// </summary>
        private static void Forget()
        {
            Crew = null;
            CrewMates.Clear();
            TargetOffers.Clear();
            Waiting = false;
            Invites = Array.Empty<uint>();
            CanInvite = Array.Empty<uint>();
            takingBackUntil = 0f;
            heldState = null;
            cooldownSent = -1;
            hostOther = null;
            EjectView.Forget();
            Blackout.End();
        }

        private static void Stop()
        {
            client = null;
            Forget();
            if (!CrewHost.Running)
                CrewPilot.Clear();
            HostHasMod = false;
            AiCrew.Forget();
            CrewWindow.Close();
            CrewFlight.Stop();
            DroneView.Stop();
            CrewDrones.Clear();
            HandOverEase.Clear();
            CrewView.Leave();
            CrewScreens.Leave();
            CrewTurrets.ClearAll();
            CrewTakeover.Clear();
            CrewBodies.Clear();
        }

        private static void OnHello(INetworkPlayer host, CrewHello hello)
        {
            HostHasMod = hello.Protocol == CrewSerializers.Protocol;
            hostOther = HostHasMod ? (byte?)null : hello.Protocol;
            // Answer even when versions differ, so the host can log who is out of date.
            host.Send(new CrewHello { Protocol = CrewSerializers.Protocol, AiCrew = AiCrew.Installed });
            if (!HostHasMod)
                Plugin.Log.LogWarning($"The host has a different NOMultiCrewTogether version ({hello.Protocol}, ours is {CrewSerializers.Protocol}). Multicrew is off.");
        }

        private static void OnNewPilot(INetworkPlayer _, CrewNewPilot change) => CrewTakeover.OnNewPilot(change);

        private static void OnBay(INetworkPlayer _, CrewBay bay) => CrewScreens.Try("bay", () => CrewDrones.NextBay(bay));

        private static void OnDoor(INetworkPlayer _, CrewDoor door) => CrewScreens.Try("door", () => CrewDoors.Apply(door));

        /// <summary>Not sent to the host's own player, like the gunners.</summary>
        private static void OnSeating(INetworkPlayer _, CrewSeating seating) => CrewBodies.Set(seating);

        private static void OnState(INetworkPlayer _, CrewState state)
        {
            if (CrewTakeover.IsSettling)
                heldState = state;
            else
                Use(state);
        }

        public static void UseHeldState()
        {
            if (heldState is CrewState state && !CrewTakeover.IsSettling)
            {
                heldState = null;
                Use(state);
            }
        }

        private static void Use(CrewState state)
        {
            Waiting = false;
            Crew? before = Crew;
            if (state.AircraftId == 0)
                Blackout.End();
            if (state.AircraftId != before?.AircraftId)
                CrewPilot.ForgetBusy();
            // They left already, and the host is about to say so.
            bool hasLeft = EjectView.HasLeft(state.AircraftId);
            if (!hasLeft)
                EjectView.Forget();
            Aircraft aircraft = null!;
            bool found = !hasLeft && CrewRules.TryGetAircraft(state.AircraftId, out aircraft);
            Crew = found
                ? new Crew(state.AircraftId, CrewRules.SystemSeats(aircraft), state.Seats, state.Turrets, state.Permissions, state.Numbers,
                    state.Limit, state.Pending, state.Invited, state.Asking.Zip(state.AskingFor, (player, system) => (player, (CrewSystem)system))) { Modes = state.Modes, Adrift = state.Adrift, AiPilot = state.AiPilot, AiOwner = state.AiOwner, EveryoneOut = state.EveryoneOut }
                : null;
            Crew?.SetDrones(state.Loaded, state.Drones, state.DronePilots);
            if (Crew != null)
            {
                Crew.DronesOff = state.DronesOff;
                Crew.PilotMouseAim = state.PilotMouseAim;
                Crew.CopilotMouseAim = state.CopilotMouseAim;
                Crew.Fitted = state.Fitted ?? Array.Empty<string>();
                Crew.Kinds = state.Kinds;
                Crew.Guided = state.Guided;
                Crew.LaserBusy = state.LaserBusy;
                Crew.Laser.Set(state.LaserTotal, state.LaserPlayers, state.LaserCounts, state.LaserBorrowed, state.LaserLent);
            }
            if (Crew?.AircraftId != before?.AircraftId || Crew?.Adrift == true)
            {
                CrewMates.Clear();
                TargetOffers.Clear();
            }
            CanInvite = state.CanInvite ?? Array.Empty<uint>();
            KeepControls(before);
            if (Crew != null)
                CrewScreens.Try("drop", () => CrewDrones.LetPass(aircraft, Crew!, before));
            if (Crew != null && GameManager.GetLocalPlayer(out Player pilot) && Crew.Pilot == pilot.NetId)
            {
                // The old pilot may have cut off their air before they took over, and nobody dies of that as the pilot.
                Blackout.End();
                CrewScreens.Try("hand-over", () => HandOver.Seated(before, Crew!, aircraft));
            }

            if (Crew != null && GameManager.GetLocalPlayer(out Player me) && Crew.IsCrew(me.NetId))
            {
                if (Crew.IsAway(me.NetId))
                {
                    GoToDrone(aircraft, me.NetId);
                    return;
                }
                DroneView.Stop();
                CrewScreens.Try("drone", CrewDrones.Over);
                if (Crew.Adrift)
                    CrewScreens.Leave();
                else
                    CrewScreens.Board(aircraft);
                TurretView.Check(Crew, me.NetId);
                CrewScreens.Try("seat view", () => PlaceView(aircraft, me.NetId));
                if (aircraft.disabled && before?.AircraftId == Crew.AircraftId && before.IsAway(me.NetId))
                    Show("Your aircraft was destroyed and the link is lost. Eject!");
                if (Crew.Adrift)
                    return;
                // A turret just taken doesn't know them yet.
                CrewScreens.Try("targets", CrewScreens.SendTargets);
                // The host's own player aboard an AI's aircraft has the real ones, which this copy would set back.
                if (!aircraft.LocalSim)
                    CrewScreens.Try("flight modes", () => CrewFlight.ShowModes(aircraft, state.Modes));
            }
            else
            {
                DroneView.Stop();
                CrewView.Leave();
                CrewScreens.Leave();
            }
        }

        /// <summary>In their seat, or at their turret when they stand there, or at the camera when that's on.</summary>
        private static void PlaceView(Aircraft aircraft, uint me)
        {
            int seat = Crew!.SeatOf(me);
            int at = seat < 0 ? Crew.TurretOf(me) : TurretView.On ? TurretView.CameraOf(Crew, me) : -1;
            CrewView.Sit(aircraft, seat > Crew.PilotSeat ? seat : CrewView.Seat, seat < 0 || CrewView.HasCamera(aircraft, at) ? at : -1);
        }

        /// <summary>In or flying one of the aircraft theirs carries. The seat's view and screens go, and the game puts up the other's.</summary>
        private static void GoToDrone(Aircraft from, uint me)
        {
            // Its screens were started while it fell, to be ready when it's theirs.
            if (!(CrewScreens.Boarded is Aircraft boarded && boarded != null && boarded.persistentID.Id == Crew!.DroneOf(me)))
                CrewScreens.Leave();
            CrewView.StepOut();
            int mount = Crew!.MountOf(me);
            if (mount >= 0)
                CrewScreens.Try("drone view", () => DroneView.Start(from, mount));
            else
                CrewDrones.Flying(Crew.DroneOf(me));
        }

        /// <summary>Pilot: holds on to controls just taken back, and tells them when the copilot let go of them.</summary>
        private static void KeepControls(Crew? before)
        {
            if (Crew == null || before == null || Crew.AircraftId != before.AircraftId)
            {
                takingBackUntil = 0f;
                return;
            }
            if (!Crew.CrewControls(CrewSystem.FlightControl))
            {
                takingBackUntil = 0f;
                if (before.CrewControls(CrewSystem.FlightControl) && GameManager.GetLocalPlayer(out Player me)
                    && me.NetId == Crew.Pilot && before.Pilot == Crew.Pilot)
                    Show("You have the controls.");
            }
            // The host sent this before it heard about it.
            else if (Time.unscaledTime < takingBackUntil)
            {
                Crew.SetPermission(CrewSystem.FlightControl, Crew.PilotOnly);
            }
        }

        private static void OnJoinable(INetworkPlayer _, CrewJoinable answer) => JoinList.Show(answer);

        private static void OnMate(INetworkPlayer _, CrewTargets targets) => CrewMates.Set(targets);

        private static void OnOffer(INetworkPlayer _, CrewOffer offer)
        {
            if (Crew != null)
                TargetOffers.Receive(offer);
        }

        private static void OnInvites(INetworkPlayer _, CrewInvites invites) => Invites = invites.Aircraft;

        /// <summary>Not sent to the host's own player, who shares the host's turrets.</summary>
        private static void OnGunners(INetworkPlayer _, CrewGunners gunners) => CrewTurrets.Set(gunners.AircraftId, gunners.Turrets);

        private static void OnOrder(INetworkPlayer _, CrewOrder order)
        {
            if (Crew != null && Crew.IsCrew(order.Player) && GameManager.GetLocalAircraft(out Aircraft flying)
                && flying.persistentID.Id == Crew.AircraftId)
                CrewPilot.Obey(flying, order);
        }

        private static void OnBusy(INetworkPlayer _, CrewBusy busy) => CrewPilot.SetBusy(busy);

        private static void OnLaunch(INetworkPlayer _, CrewLaunch launch) => CrewScreens.Try("launch", () => CrewLaunches.Follow(launch));

        private static void OnStick(INetworkPlayer _, CrewStick stick) => CrewFlight.Obey(stick);

        private static void OnFlightKey(INetworkPlayer _, CrewFlightKey key)
        {
            if (Crew != null && GameManager.GetLocalAircraft(out Aircraft flying) && flying.persistentID.Id == Crew.AircraftId)
                CrewScreens.Try("flying key", () => CrewFlight.Press(flying, key.Action));
        }

        private static void OnTurretView(INetworkPlayer _, CrewTurretView view) => CrewTurrets.Steer(view.Player, view.Aim, view.Fired);

        private static void OnContacts(INetworkPlayer _, CrewContacts contacts) => CrewScreens.ShowContacts(contacts.Units);

        private static void OnNotify(INetworkPlayer _, CrewNotify message)
        {
            // Those two aren't about asking to join, so someone who is waiting still is.
            if (message.Notice != CrewNotice.InviteDeclined && message.Notice != CrewNotice.InviteGone)
                Waiting = message.Notice == CrewNotice.Asked;
            switch (message.Notice)
            {
                case CrewNotice.Full: Show("That crew is full."); break;
                case CrewNotice.Denied: Show("The pilot said no."); break;
                case CrewNotice.NotPossible: Show("You can't join that aircraft."); break;
                case CrewNotice.NotAtAirfield: Show("Crew can only join on the ground at an airfield."); break;
                case CrewNotice.AskedTooSoon: Show($"Wait {message.Seconds} s before asking that pilot again."); break;
                case CrewNotice.InviteDeclined: Show("Your invite was declined."); break;
                case CrewNotice.InviteGone: Show("That invite isn't open any more."); break;
                case CrewNotice.ControlDenied: Show("The pilot said no."); break;
                case CrewNotice.Removed: Show("The pilot took you off the crew."); break;
                case CrewNotice.AirCut:
                    Show("The pilot cut off your air.");
                    Blackout.Start();
                    break;
                case CrewNotice.Killed:
                    Show("You were killed.");
                    // As the game does for a pilot who was killed.
                    if (GameManager.GetLocalPlayer(out Player me))
                        me.ShowMap(5f);
                    break;
                case CrewNotice.LaserInUse:
                    Show($"Laser in use by {string.Join(", ", (Crew?.LaserBusy ?? Array.Empty<uint>()).Select(CrewHud.NameOf))}, a missile follows it.");
                    break;
                case CrewNotice.NowhereToGo: Show(WhyNoNextPlace()); break;
                case CrewNotice.PilotHasNoMod: Show($"That pilot doesn't seem to have {Plugin.Name}."); break;
                // Whoever reads these has a version that works with the host's, so theirs is one that would do.
                case CrewNotice.PilotOlder: Show($"That pilot has an old version of {Plugin.Name}. They need {Plugin.Version}, like you."); break;
                case CrewNotice.PilotNewer: Show($"That pilot has a newer version of {Plugin.Name} than you and the host. You all need the same one."); break;
                case CrewNotice.MouseAim:
                    if (Crew != null && GameManager.GetLocalPlayer(out Player asker))
                        Show(OtherMods.MouseAimText(Crew, asker.NetId));
                    break;
                case CrewNotice.AiCrewOff: Show("AI crew is switched off, on the host's PC or on yours."); break;
                case CrewNotice.AiNoWeapon: Show("The AI has no weapon for that target."); break;
                case CrewNotice.DropRefused: Show("It didn't drop: the bay is still busy, or it has gone already."); break;
                case CrewNotice.AiAttacks: Show("The AI will attack it."); break;
            }
        }

        private static string WhyNoNextPlace()
        {
            if (!(Crew is Crew crew) || !GameManager.GetLocalPlayer(out Player me) || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft))
                return "Nowhere to go.";
            string Why(uint holder, string gone) => holder != 0 ? $"taken by {CrewHud.NameOf(holder)}" : gone;
            IEnumerable<string> seats = Enumerable.Range(NOMultiCrewTogether.Crew.CopilotSeat, crew.MaxCrew).Where(seat => crew.Seats[seat] != me.NetId)
                .Select(seat => $"{CrewHud.SeatName(aircraft, seat)} seat {Why(crew.Seats[seat], "lost")}.");
            IEnumerable<string> guns = Enumerable.Range(0, Math.Min(crew.Turrets.Length, crew.Kinds.Length))
                .Where(gun => crew.Kinds[gun] == TurretKind.Manned && crew.Turrets[gun] != me.NetId)
                .Select(gun => $"{CrewRules.TurretName(aircraft, gun)} {Why(crew.Turrets[gun], "destroyed")}.");
            string why = string.Join(" ", seats.Concat(guns));
            return why.Length == 0 ? "This aircraft has no other crew seat." : why;
        }

        /// <summary>
        /// With the AI flying, the crew window's Drop button on a
        /// loaded one, from a seat or from inside one.
        /// </summary>
        public static void Drop(Aircraft carrier, int mount)
        {
            if (CrewDrones.SafetyOn(carrier, mount))
            {
                Show("The bay won't open: gear down or on the ground.");
                return;
            }
            // A click with the fire button doesn't go on to fire the aircraft it becomes.
            CrewDrones.HoldFire();
            Send(CrewAction.DropDrone, (uint)mount);
        }

        public static void Show(string text)
        {
            notice = text;
            noticeUntil = Time.unscaledTime + 5f;
        }

        public static void Send(CrewAction action, uint value = 0, CrewSystem system = default) =>
            client?.Send(new CrewRequest { Action = action, Value = value, System = system });

        public static void Send(CrewInput input, bool mustArrive) => client?.Send(input, mustArrive ? Channel.Reliable : Channel.Unreliable);

        public static void Send(CrewHand hand) => client?.Send(hand);

        public static void Send(CrewHit hit) => client?.Send(hit);

        public static void Send(CrewStick stick) => client?.Send(stick, Channel.Unreliable);

        public static void Send(CrewTargets targets) => client?.Send(targets);

        public static void Send(CrewOffer offer) => client?.Send(offer);

        /// <summary>The aircraft being watched, if this player could crew it once it's at an airfield.</summary>
        public static Aircraft? Watching(Player me)
        {
            CameraStateManager camera = SceneSingleton<CameraStateManager>.i;
            return camera != null && camera.followingUnit is Aircraft aircraft && aircraft != null
                && !me.AircraftSpawnPending && (CrewRules.CanCrewOnceAtAirfield(me, aircraft) || AiCrew.Joinable(me, aircraft))
                ? aircraft
                : null;
        }

        /// <summary>The multi-seat aircraft this player is flying, if any.</summary>
        public static Aircraft? Flying(Player me) =>
            me.Aircraft != null && CrewRules.IsInUse(me.Aircraft) && CrewRules.HasCrewSeats(me.Aircraft) ? me.Aircraft : null;

        /// <summary>Neither flying nor crewing anything, so the list of aircraft is of use.</summary>
        private static bool CanList(Player me) => Crew == null && (me.Aircraft == null || me.Aircraft.disabled);

        /// <summary>What the crew window shows this player right now.</summary>
        private static WindowKind WindowNow(Player me, Aircraft? flying)
        {
            if (flying != null)
                return WindowKind.Pilot;
            if (Crew != null && Crew.IsCrew(me.NetId))
                return Crew.Adrift ? WindowKind.Plain : WindowKind.Crew;
            return CanList(me) ? WindowKind.List : WindowKind.Plain;
        }

        /// <summary>For the window when it has no crew to show.</summary>
        public static string WhyNoCrew()
        {
            if (client == null || !GameManager.GetLocalPlayer(out Player me))
                return "Crews show here once you're in a match.";
            if (!HostHasMod)
                return hostOther == null ? $"The host doesn't seem to have {Plugin.Name}, so there are no crews here."
                    : hostOther < CrewSerializers.Protocol
                        ? $"The host has an old version of {Plugin.Name}, so there are no crews here. They need {Plugin.Version}, like you."
                        : $"Your {Plugin.Name} {Plugin.Version} is older than the host's, so you can't crew here. Update it to the host's version.";
            return me.Aircraft != null && !me.Aircraft.disabled && !CrewRules.HasCrewSeats(me.Aircraft)
                ? "This aircraft has one seat."
                : "There's no crew to show right now.";
        }

        private static void WindowKey(WindowKind now)
        {
            CrewWindow.Update(now);
            if (!CrewKeys.Typing && !KeyPage.Busy && CrewKeys.Pressed(CrewKeys.Window))
                CrewWindow.Toggle(now);
        }

        /// <summary>Pilot: the copilot's stick stops counting on this PC at once, without waiting for the host.</summary>
        internal static void TakeControls()
        {
            takingBackUntil = Time.unscaledTime + TakeBackWait;
            Crew?.SetPermission(CrewSystem.FlightControl, Crew.PilotOnly);
            Send(CrewAction.SetPermission, Crew.PilotOnly, CrewSystem.FlightControl);
        }

        public static void Update()
        {
            if (client is object && (client == null || !client.Active))
                Stop();
            if (client == null || !HostHasMod || !GameManager.GetLocalPlayer(out Player me))
            {
                WindowKey(WindowKind.Plain);
                return;
            }

            CrewScreens.Try("other mods", OtherMods.TellHost);
            CrewDrones.FireReleased();
            Aircraft? flying = Flying(me);
            WindowKey(WindowNow(me, flying));
            // Once it's settled, not for every step the slider passes.
            if (flying != null && cooldownSent != CrewKeys.Cooldown.Value && !Input.GetMouseButton(0))
            {
                cooldownSent = CrewKeys.Cooldown.Value;
                Send(CrewAction.SetCooldown, (uint)cooldownSent);
            }
            bool away = Crew?.IsAway(me.NetId) == true;
            if (flying == null && Crew != null && !Crew.Adrift && !away)
                CrewScreens.Update(me.NetId, Crew);
            CrewScreens.Try("flying", () => CrewFlight.Update(me.NetId, flying == null && Crew?.Adrift != true && !away ? Crew : null));
            if (flying != null && Crew != null)
                CrewScreens.Try("flight modes", () => CrewFlight.ReportModes(flying, Crew!));
            CrewScreens.Try("target offers", TargetOffers.Check);
            CrewScreens.Try("countermeasure", () => CrewWeaponDisplay.FollowCountermeasure(Crew));
            if (CrewKeys.Typing || KeyPage.Busy)
                return;
            if (Crew != null && !Crew.Adrift)
                CrewScreens.Try("hand-off", () => TargetOffers.NumberKeys(me.NetId, Crew!));

            // Every frame, so its taps are counted whoever this is.
            bool leave = CrewKeys.LeaveTwice();
            if (flying == null && Crew != null && !away && TurretView.Lost(me.NetId) && CrewView.Crewed is Aircraft broken && broken != null)
                CrewScreens.Try("lost turret", () => PlaceView(broken, me.NetId));
            // What each key does is in KeyUses, which the HUD's hints come from too.
            KeyUses.Run(me, leave);
        }

        /// <summary>The next seat key, for crew: the next free seat or door gun, or back to their seat view.</summary>
        public static void NextSeat()
        {
            if (CrewView.InSeat)
                Send(CrewAction.Next);
            else
                CrewView.Return();
        }

        internal const string NotWhileFlying = "Targeting camera not available while you're flying.";
        internal const string NoCamera = "This aircraft has no working targeting camera.";

        /// <summary>The turret camera key, for crew.</summary>
        public static void SwitchTurretView(Player me)
        {
            if (Crew == null)
                return;
            if (!TurretView.On && CrewView.Crewed is Aircraft from && from != null && !CrewView.HasCamera(from, TurretView.CameraOf(Crew, me.NetId)))
            {
                Show(NoCamera);
                return;
            }
            TurretView.Toggle();
            if (CrewView.Crewed is Aircraft aboard && aboard != null)
                CrewScreens.Try("turret camera", () => PlaceView(aboard, me.NetId));
        }
    }
}
