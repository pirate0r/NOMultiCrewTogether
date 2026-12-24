using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The copilot flying. The copilot's PC reads their stick with the game's own code, and the pilot's PC, which keeps
    /// simulating the aircraft, uses that instead of the pilot's.
    /// </summary>
    internal static class CrewFlight
    {
        private const float SendInterval = 0.05f;

        /// <summary>How long after the copilot last moved the nozzle or wing axis it still counts, in case a message is lost.</summary>
        private const float AxisHold = 0.5f;

        private static readonly AccessTools.FieldRef<PilotBaseState, Pilot> PilotOf = GameMembers.StatePilot();
        private static readonly AccessTools.FieldRef<PilotBaseState, ControlInputs> InputsOf = GameMembers.StateInputs();
        private static readonly AccessTools.FieldRef<PilotPlayerState, Rewired.Player> KeysOf =
            AccessTools.FieldRefAccess<PilotPlayerState, Rewired.Player>("player");
        private static readonly AccessTools.FieldRef<PilotPlayerState, float> StrengthOf = GameMembers.PilotStrength();
        private static readonly AccessTools.FieldRef<PilotPlayerState, float> LeverOf =
            AccessTools.FieldRefAccess<PilotPlayerState, float>("simulatedThrottle");
        private static readonly AccessTools.FieldRef<PilotPlayerState, bool> CollectiveOf =
            AccessTools.FieldRefAccess<PilotPlayerState, bool>("collective");
        private static readonly AccessTools.FieldRef<PilotPlayerState, bool> ThrottleTouched =
            AccessTools.FieldRefAccess<PilotPlayerState, bool>("hasUsedThrottle");
        private static readonly AccessTools.FieldRef<PilotPlayerState, Action<bool>> FirstThrottle =
            AccessTools.FieldRefAccess<PilotPlayerState, Action<bool>>("OnFirstThrottleUse");
        private static readonly Action<PilotPlayerState> ReadStick =
            AccessTools.MethodDelegate<Action<PilotPlayerState>>(AccessTools.Method(typeof(PilotPlayerState), "PlayerAxisControls"));
        private static readonly Action<PilotPlayerState> ReadThrottle =
            AccessTools.MethodDelegate<Action<PilotPlayerState>>(AccessTools.Method(typeof(PilotPlayerState), "PlayerThrottleAxis1Controls"));

        /// <summary>On the copilot's PC while they fly: the game's input code, with inputs of its own to write to.</summary>
        private static PilotPlayerState? own;
        private static Aircraft? ownAircraft;
        private static bool throttleUsed;
        private static float axisMovedAt;
        private static float nextSend;
        private static bool holdingAssist;
        private static byte sequence;

        /// <summary>On the pilot's PC: the copilot's latest stick.</summary>
        private static readonly HeardStick Heard = new HeardStick();
        private static bool wasFlown;

        /// <summary>The pilot's input code the copilot was replacing, so only that one is held when the pilot has it
        /// back.</summary>
        private static PilotPlayerState? flownState;
        private static float nextReport;

        public static void Stop()
        {
            EndFlying();
            Rest.Clear();
            Heard.Forget();
            wasFlown = false;
            flownState = null;
            nextReport = 0f;
        }

        // Copilot's PC

        /// <summary>Every frame, with the crew this player is in, or null.</summary>
        public static void Update(uint me, Crew? crew)
        {
            if (crew == null || !crew.Controls(me, CrewSystem.FlightControl) || GameManager.playerInput == null
                || !CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft) || !CrewRules.IsInUse(aircraft)
                || !CrewRules.SeatUsable(aircraft, Crew.CopilotSeat))
            {
                EndFlying();
                return;
            }
            if (own == null || ownAircraft != aircraft)
                StartFlying(aircraft);

            ControlInputs mine = InputsOf(own!);
            ControlInputs now = aircraft.GetInputs();
            // Until they move these, they stay where the aircraft has them.
            if (!throttleUsed)
            {
                mine.throttle = now.throttle;
                LeverOf(own!) = ToLever(now.throttle, CollectiveOf(own!));
            }
            if (Time.unscaledTime - axisMovedAt > AxisHold)
                mine.customAxis1 = now.customAxis1;
            float throttle = mine.throttle;
            float axis = mine.customAxis1;

            ReadStick(own!);
            if (GameManager.flightControlsEnabled)
            {
                // With hover on, the game reads it together with the stick.
                if (!aircraft.IsAutoHoverEnabled())
                    ReadThrottle(own!);
                mine.brake = GameManager.playerInput.GetButton("Brake") ? 1f : 0f;
                SendKeys();
            }
            throttleUsed |= Mathf.Abs(mine.throttle - throttle) > 0.0001f;
            if (mine.customAxis1 != axis)
                axisMovedAt = Time.unscaledTime;

            if (Time.unscaledTime < nextSend)
                return;
            nextSend = Time.unscaledTime + SendInterval;
            CrewClient.Send(new CrewStick
            {
                Sequence = ++sequence,
                Pitch = mine.pitch,
                Roll = mine.roll,
                Yaw = mine.yaw,
                Throttle = mine.throttle,
                Brake = mine.brake,
                Axis = mine.customAxis1,
                ThrottleUsed = throttleUsed,
                AxisMoved = Time.unscaledTime - axisMovedAt <= AxisHold,
            });
        }

        private static void StartFlying(Aircraft aircraft)
        {
            own = new PilotPlayerState();
            ownAircraft = aircraft;
            PilotOf(own) = aircraft.pilots[Crew.CopilotSeat];
            InputsOf(own) = new ControlInputs();
            KeysOf(own) = GameManager.playerInput;
            StrengthOf(own) = 1f;
            // The same test the game makes when a pilot gets in.
            CollectiveOf(own) = aircraft.GetAircraftParameters().takeoffDistance == 0f;
            ThrottleTouched(own) = true;
            Hold(own);
            throttleUsed = false;
            axisMovedAt = float.NegativeInfinity;
            holdingAssist = false;
            CentreMouseStick();
        }

        private static void EndFlying()
        {
            if (own == null)
                return;
            Rest.Remove(own);
            own = null;
            ownAircraft = null;
            CentreMouseStick();
        }

        /// <summary>New pilot: the game would set the throttle of an aircraft in the air to a value of its own.</summary>
        public static void KeepThrottle(PilotPlayerState state, float throttle)
        {
            LeverOf(state) = ToLever(throttle, CollectiveOf(state));
            Hold(state);
            ThrottleTouched(state) = true;
            CentreMouseStick();
        }

        /// <summary>The game starts the engine, the HUD and the screens the next time the pilot opens the throttle.</summary>
        public static void WaitForThrottle(PilotPlayerState state) => ThrottleTouched(state) = false;

        /// <summary>The flying keys that are a press and not an axis, with the game's own rules for a long press.</summary>
        private static void SendKeys()
        {
            if (CrewKeys.Typing)
                return;
            Rewired.Player keys = GameManager.playerInput;
            if (keys.GetButtonDown("Gear"))
                CrewClient.Send(CrewAction.ToggleGear);
            if (keys.GetButtonDown("Flight Assist"))
                holdingAssist = false;
            if (keys.GetButtonTimedPressDown("Flight Assist", PlayerSettings.pressDelay))
            {
                holdingAssist = true;
                CrewClient.Send(CrewAction.ToggleHover);
            }
            if (!holdingAssist && keys.GetButtonUp("Flight Assist"))
                CrewClient.Send(CrewAction.ToggleFlightAssist);
            if (keys.GetButtonDown("Toggle Engine"))
                CrewClient.Send(CrewAction.ToggleEngine);
        }

        /// <summary>Crew: the pilot's flight assist and hover, so the HUD shows them.</summary>
        public static void ShowModes(Aircraft aircraft, FlightModes modes)
        {
            bool assist = (modes & FlightModes.Assist) != 0;
            if (aircraft.flightAssist != assist)
                aircraft.SetFlightAssist(assist);
            bool hover = (modes & FlightModes.Hover) != 0;
            if (aircraft.IsAutoHoverEnabled() != hover)
                aircraft.GetControlsFilter().SetAutoHover(hover);
        }

        // Pilot's PC

        public static void Obey(CrewStick from) => Heard.Take(from, Time.unscaledTime, CrewTurrets.InputTimeout);

        /// <summary>Flight assist and hover as the aircraft has them on the PC that simulates it.</summary>
        public static FlightModes ModesOf(Aircraft aircraft) =>
            (aircraft.flightAssist ? FlightModes.Assist : FlightModes.None) | (aircraft.IsAutoHoverEnabled() ? FlightModes.Hover : FlightModes.None);

        /// <summary>Every frame while flying with a crew: tells the host when flight assist or hover changed.</summary>
        public static void ReportModes(Aircraft aircraft, Crew crew)
        {
            FlightModes modes = ModesOf(aircraft);
            if (modes == crew.Modes || Time.unscaledTime < nextReport)
                return;
            // Long enough for the host's answer to arrive.
            nextReport = Time.unscaledTime + 0.5f;
            CrewClient.Send(CrewAction.ReportModes, (uint)modes);
        }

        /// <summary>The copilot pressed a flying key. The same conditions as when the pilot does.</summary>
        public static void Press(Aircraft aircraft, CrewAction action)
        {
            PilotPlayerState pilot = aircraft.pilots[Crew.PilotSeat].playerState;
            // The AI has no player state to black out, or to start the cockpit up with.
            bool ai = aircraft.Player == null;
            if (!FlownByCrew(aircraft) || (!ai && BlackedOut(pilot)))
                return;
            CrewPilot.ForCrew(() =>
            {
                switch (action)
                {
                    case CrewAction.ToggleGear when aircraft.radarAlt > 0.2f:
                        if (aircraft.gearState == LandingGear.GearState.LockedExtended)
                            aircraft.SetGear(false);
                        else if (aircraft.gearState == LandingGear.GearState.LockedRetracted)
                            aircraft.SetGear(true);
                        break;
                    case CrewAction.ToggleFlightAssist:
                        aircraft.TogglePitchLimiter();
                        break;
                    case CrewAction.ToggleHover:
                        aircraft.GetControlsFilter().ToggleAutoHover();
                        break;
                    case CrewAction.ToggleEngine:
                        // The game's server call refuses the host for an aircraft no player owns, so the host does what it does.
                        if (ai)
                            aircraft.NetworkIgnition = !aircraft.Ignition;
                        else
                        {
                            aircraft.CmdToggleIgnition();
                            TouchThrottle(pilot, true);
                        }
                        break;
                }
            });
        }

        /// <summary>The first throttle or engine key starts the cockpit up, whoever it comes from.</summary>
        private static void TouchThrottle(PilotPlayerState state, bool engineKey)
        {
            if (ThrottleTouched(state))
                return;
            ThrottleTouched(state) = true;
            CrewPilot.ForCrew(() => FirstThrottle(state)?.Invoke(engineKey));
        }

        private static bool FlownByCrew(Aircraft aircraft) =>
            CrewPilot.Taken(aircraft, CrewSystem.FlightControl) && CrewRules.SeatUsable(aircraft, Crew.CopilotSeat);

        /// <summary>Whether this is the pilot's own input code, on an aircraft the copilot flies.</summary>
        private static bool Replaces(PilotPlayerState state, Pilot pilot) =>
            !ReferenceEquals(state, own) && pilot != null && FlownByCrew(pilot.aircraft);

        /// <summary>The game's own limit. The copilot pulls the same G as the pilot, so it stops them as well.</summary>
        private static bool BlackedOut(PilotPlayerState state) => StrengthOf(state) < 0.2f;

        /// <summary>The copilot's stick as it counts now on the pilot's PC. Blacked out, it doesn't.</summary>
        private static StickNow StickFor(PilotPlayerState state, Aircraft aircraft) =>
            Heard.Now(Time.unscaledTime, CrewTurrets.InputTimeout, CrewRules.CrewOf(aircraft), !BlackedOut(state));

        private static readonly FieldInfo? AutoHover = AccessTools.Field(typeof(ControlsFilter), "autoHover");

        /// <summary>
        /// The throttle at which the game's hover holds its height, 0.5 in the game. For whoever takes over with the hover
        /// on, a copilot from the AI or a new pilot: the aircraft's throttle is then the hover's own output.
        /// </summary>
        internal static float HoverHold(Aircraft aircraft)
        {
            object? hover = AutoHover?.GetValue(aircraft.GetControlsFilter());
            return hover != null && AccessTools.Field(hover.GetType(), "hoverBaseThrottle")?.GetValue(hover) is float hold ? hold : 0.5f;
        }

        /// <summary>Otherwise the mouse stick would still be where it was left when the controls come back.</summary>
        private static void CentreMouseStick()
        {
            if (PlayerSettings.virtualJoystickEnabled && SceneSingleton<FlightHud>.i != null)
                SceneSingleton<FlightHud>.i.SetVirtualJoystick(Vector3.zero);
        }

        /// <summary>The game keeps the throttle as a lever position, which depends on the player's settings.</summary>
        private static float ToLever(float throttle, bool collective)
        {
            if (collective && PlayerSettings.invertCollective)
                throttle = 1f - throttle;
            return PlayerSettings.throttleUseNegative ? 2f * throttle - 1f : throttle;
        }

        private static float FromLever(float lever, bool collective)
        {
            if (PlayerSettings.throttleUseNegative)
                lever = 0.5f * (lever + 1f);
            return Mathf.Clamp01(collective && PlayerSettings.invertCollective ? 1f - lever : lever);
        }

        /// <summary>
        /// At each change of who flies, the throttle stays where the aircraft has it, and the new flyer's lever only takes over
        /// once it has really moved from where it sat at that moment. The game's own code takes a lever's position on any
        /// change at all from one frame to the next (PilotPlayerState.PlayerThrottleAxis1Controls), so a lever at rest that
        /// jitters would snap the throttle to wherever it sits. Keys move the axis to its end, so they count at once.
        /// </summary>
        private static readonly Dictionary<PilotPlayerState, float> Rest = new Dictionary<PilotPlayerState, float>();

        /// <summary>How far the lever has to move from where it sat, on the game's -1 to 1 axis: 1% of its travel. This mod's number.</summary>
        private const float Moved = 0.02f;

        private static float RawThrottle(PilotPlayerState state) =>
            KeysOf(state) is Rewired.Player keys ? Mathf.Clamp(keys.GetAxisRaw("Throttle"), -1f, 1f) : 0f;

        private static void Hold(PilotPlayerState state)
        {
            Rest[state] = RawThrottle(state);
        }

        [HarmonyPatch(typeof(PilotPlayerState), "PlayerThrottleAxis1Controls")]
        private static class LeverAtRest
        {
            // First, so the lever is noted before another prefix can skip the game's code.
            [HarmonyPriority(Priority.First)]
            private static void Prefix(float ___simulatedThrottle, out float __state) => __state = ___simulatedThrottle;

            private static void Postfix(PilotPlayerState __instance, ref float ___simulatedThrottle, ControlInputs ___controlInputs, bool ___collective, float __state)
            {
                if (!Rest.TryGetValue(__instance, out float rest))
                    return;
                float now = RawThrottle(__instance);
                if (Mathf.Abs(now - rest) <= Moved)
                {
                    // Both, as the game's code ends by writing the lever into the aircraft's throttle.
                    ___simulatedThrottle = __state;
                    ___controlInputs.throttle = FromLever(__state, ___collective);
                    return;
                }
                Rest.Remove(__instance);
            }
        }

        [HarmonyPatch(typeof(PilotPlayerState))]
        private static class CopilotFlies
        {
            /// <summary>Runs every physics step. Without news from the copilot, or blacked out, the stick centres and the throttle stays.</summary>
            [HarmonyPrefix, HarmonyPatch("PlayerAxisControls")]
            private static bool Stick(PilotPlayerState __instance, Pilot ___pilot, ControlInputs ___controlInputs,
                bool ___collective, ref float ___simulatedThrottle)
            {
                if (ReferenceEquals(__instance, own))
                    return true;
                if (!Replaces(__instance, ___pilot) || ___pilot.aircraft.cockpit.IsDetached())
                {
                    // The pilot has it back: the throttle stays where the copilot left it until the pilot moves theirs.
                    if (wasFlown && ReferenceEquals(__instance, flownState))
                        Hold(__instance);
                    if (ReferenceEquals(__instance, flownState))
                        flownState = null;
                    wasFlown = false;
                    return true;
                }
                flownState = __instance;
                if (!wasFlown)
                {
                    wasFlown = true;
                    CentreMouseStick();
                }

                StickNow stick = StickFor(__instance, ___pilot.aircraft);
                __instance.pitchInput = ___controlInputs.pitch = stick.Pitch;
                __instance.rollInput = ___controlInputs.roll = stick.Roll;
                __instance.yawInput = ___controlInputs.yaw = stick.Yaw;
                if (stick.Throttle is float throttle)
                {
                    ___simulatedThrottle = ToLever(throttle, ___collective);
                    if (throttle > 0f)
                        TouchThrottle(__instance, false);
                }
                // Every step, because hover replaces it with its own.
                ___controlInputs.throttle = FromLever(___simulatedThrottle, ___collective);
                if (stick.Axis is float axis)
                    ___controlInputs.customAxis1 = axis;
                return false;
            }

            [HarmonyPrefix, HarmonyPatch("PlayerThrottleAxis1Controls")]
            private static bool Throttle(PilotPlayerState __instance, Pilot ___pilot) => !Replaces(__instance, ___pilot);

            /// <summary>The rest of this is the pilot's weapons and other keys, so only the brake is put right.</summary>
            [HarmonyPostfix, HarmonyPatch("PlayerControls")]
            private static void Brake(PilotPlayerState __instance, Pilot ___pilot, ControlInputs ___controlInputs)
            {
                if (Replaces(__instance, ___pilot))
                    ___controlInputs.brake = StickFor(__instance, ___pilot.aircraft).Brake;
            }
        }

        /// <summary>False for the pilot's own flying keys and menu entries while the copilot flies.</summary>
        private static bool PilotMay(Aircraft aircraft) =>
            aircraft == null || !GameManager.IsLocalAircraft(aircraft) || !FlownByCrew(aircraft);

        [HarmonyPatch(typeof(Aircraft))]
        private static class PilotFlyingKeys
        {
            [HarmonyPrefix, HarmonyPatch(nameof(Aircraft.SetGear), typeof(bool))]
            private static bool Gear(Aircraft __instance) => PilotMay(__instance);

            [HarmonyPrefix, HarmonyPatch(nameof(Aircraft.TogglePitchLimiter))]
            private static bool FlightAssist(Aircraft __instance) => PilotMay(__instance);

            [HarmonyPrefix, HarmonyPatch(nameof(Aircraft.CmdToggleIgnition))]
            private static bool Engine(Aircraft __instance) => PilotMay(__instance);
        }

        [HarmonyPatch(typeof(ControlsFilter), nameof(ControlsFilter.ToggleAutoHover))]
        private static class PilotHover
        {
            private static bool Prefix(Aircraft ___aircraft) => PilotMay(___aircraft);
        }

        /// <summary>
        /// On the PC that simulates the aircraft: whether the copilot has its stick right now, and whether they are moving
        /// the nozzle axis. For an AI's aircraft that is the host.
        /// </summary>
        internal static bool CopilotHasStick(Aircraft aircraft, out bool axisMoved)
        {
            axisMoved = false;
            if (aircraft == null)
                return false;
            if (aircraft.Player == null)
                return AiCrew.CopilotFlies(aircraft, out axisMoved);
            if (!GameManager.IsLocalAircraft(aircraft) || !FlownByCrew(aircraft))
                return false;
            Pilot body = aircraft.pilots[Crew.PilotSeat];
            axisMoved = body != null && StickFor(body.playerState, aircraft).Axis.HasValue;
            return true;
        }
    }

    /// <summary>
    /// Moving thrust (EW-25 Medusa, VT-7 Vagrant). The game picks the nozzle mode (forward, takeoff, hover, reverse) only on
    /// the PC whose player's aircraft it is, and goes to manual when that PC's own nozzle axis moves. With the copilot on
    /// the stick of an AI's aircraft that is nobody's, so no mode ever ran and the nozzles stayed where the AI left them.
    /// And on a pilot's PC it was the pilot's axis that counted, not the flying copilot's.
    /// While the copilot flies, the game's own code runs for them, with their axis.
    /// </summary>
    [HarmonyPatch(typeof(DuctedThrustSystem), "ChooseOperatingMode")]
    internal static class CrewNozzles
    {
        private const string NozzleAxis = "Custom Axis 1";

        private static bool copilot;
        private static bool axisMoved;

        private static void Prefix(Aircraft ___aircraft) => copilot = CrewFlight.CopilotHasStick(___aircraft, out axisMoved);

        private static void Finalizer() => copilot = false;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            MethodInfo local = AccessTools.Method(typeof(GameManager), nameof(GameManager.IsLocalAircraft), new[] { typeof(Aircraft) });
            var keys = new Dictionary<string, string>
            {
                ["GetAxisRaw"] = nameof(Axis),
                ["GetAxisRawPrev"] = nameof(AxisBefore),
                ["GetButton"] = nameof(Button),
            };
            int flown = 0, read = 0;
            foreach (CodeInstruction instruction in code)
            {
                if (instruction.Calls(local))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(CrewNozzles), nameof(Flown));
                    flown++;
                }
                else if (instruction.operand is MethodInfo called && typeof(Rewired.Player).IsAssignableFrom(called.DeclaringType)
                    && called.GetParameters().Length == 1 && called.GetParameters()[0].ParameterType == typeof(string)
                    && keys.TryGetValue(called.Name, out string mine))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(CrewNozzles), mine);
                    read++;
                }
                yield return instruction;
            }
            if (flown != 1 || read < 4)
                throw new InvalidOperationException($"the game's nozzle mode code has changed ({flown} and {read})");
        }

        private static bool Flown(Aircraft aircraft) => copilot || GameManager.IsLocalAircraft(aircraft);

        // The game takes the axis for moved when it is past halfway. The copilot's own PC has already worked out whether
        // they moved theirs, with the game's code.
        private static float Axis(Rewired.Player keys, string name) =>
            copilot && name == NozzleAxis ? (axisMoved ? 1f : 0f) : keys.GetAxisRaw(name);

        private static float AxisBefore(Rewired.Player keys, string name) =>
            copilot && name == NozzleAxis ? (axisMoved ? 1f : 0f) : keys.GetAxisRawPrev(name);

        /// <summary>The other way the game reads that axis, a key held with the throttle, is also already in what the copilot sent.</summary>
        private static bool Button(Rewired.Player keys, string name) => !copilot && keys.GetButton(name);
    }
}
