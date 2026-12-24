using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using NuclearOption.MissionEditorScripts;
using Rewired;
using UnityEngine;

namespace NOMultiCrewTogether
{
    internal static class CrewKeys
    {
        public static ConfigEntry<KeyCode> Ask = null!;
        public static ConfigEntry<KeyCode> Leave = null!;
        public static ConfigEntry<KeyCode> NextSeat = null!;
        public static ConfigEntry<KeyCode> Accept = null!;
        public static ConfigEntry<KeyCode> Deny = null!;
        public static ConfigEntry<KeyCode> Window = null!;
        public static ConfigEntry<KeyCode> TurretView = null!;

        /// <summary>Every key, with what the player calls it.</summary>
        public static (ConfigEntry<KeyCode> Key, string Does)[] All { get; private set; } = Array.Empty<(ConfigEntry<KeyCode>, string)>();

        /// <summary>All but the window's, so there's always a way back to the page that changes them.</summary>
        public static IEnumerable<(ConfigEntry<KeyCode> Key, string Does)> Changeable => All.Where(entry => entry.Key != Window);

        public const int DefaultCooldown = 60;
        public const int MaxCooldown = 600;

        /// <summary>Seconds. Set by the pilot in the crew window.</summary>
        public static ConfigEntry<int> Cooldown = null!;

        private static bool clashesChecked;

        /// <summary>True while a text box such as chat has the keyboard.</summary>
        public static bool Typing => InputFieldChecker.InsideInputField;

        public static void Bind(ConfigFile config)
        {
            // Named differently from before 0.22.5, so the keys saved by older versions don't stay.
            Ask = config.Bind("Keys", "AskToJoin", KeyCode.None, "Ask to crew the aircraft you're watching, or cancel asking. Also in the crew window. None: no key.");
            Leave = config.Bind("Keys", "LeaveAircraft", KeyCode.None, "Tap twice: leave the crew on the ground, or go back to your seat from a drone. Never ejects. Also in the crew window. None: no key.");
            NextSeat = config.Bind("Keys", "NextSeat", KeyCode.F6, "Crew: go to the next free seat or door gun, or back to your seat view. Pilot: take the controls back from the copilot.");
            Accept = config.Bind("Keys", "Accept", KeyCode.Home, "Pilot: let the player who is asking join, or hand crew the system or weapon they ask for. Others: accept an invite.");
            Deny = config.Bind("Keys", "Deny", KeyCode.End, "Pilot: turn down whoever is asking. Others: decline an invite.");
            Window = config.Bind("Keys", "Window", KeyCode.F5, "Open or close the crew window, which is also where the other keys can be changed.");
            TurretView = config.Bind("Keys", "TurretCamera", KeyCode.K, "Crew: switch between your seat and the aircraft's targeting camera, which is also the turret's. A box shows the locked target.");
            All = new[]
            {
                (Ask, "Ask to join, or cancel asking"),
                (Leave, "Leave on the ground (tap twice)"),
                (NextSeat, "Next seat or door gun. Pilot: take the controls back"),
                (TurretView, "Turret or targeting camera on or off"),
                (Accept, "Accept"),
                (Deny, "Deny"),
                (Window, "Crew window"),
            };
            Cooldown = config.Bind("Crew", "CooldownSeconds", DefaultCooldown, new ConfigDescription(
                "Pilot: how long before someone can ask you again after a no or a cancel, or be invited again after declining.",
                new AcceptableValueRange<int>(0, MaxCooldown)));
        }

        public static bool Pressed(ConfigEntry<KeyCode> key) => key.Value != KeyCode.None && Input.GetKeyDown(key.Value);

        private static readonly TapOrHold LeaveTaps = new TapOrHold();

        /// <summary>The leave key tapped twice, as fast as the game's own double press. Every frame, so taps aren't missed.</summary>
        public static bool LeaveTwice()
        {
            if (Leave.Value == KeyCode.None || !ReInput.isReady)
                return false;
            float doubleTap = ReInput.mapping.GetInputBehavior(0, 0).buttonDoublePressSpeed;
            // Holding does nothing: only a double tap leaves.
            return LeaveTaps.Update(Input.GetKeyDown(Leave.Value), Input.GetKey(Leave.Value), Time.unscaledTime, float.PositiveInfinity, doubleTap) == Press.DoubleTap;
        }

        /// <summary>How the HUD names a key: one not set points at the crew window instead.</summary>
        public static string Label(ConfigEntry<KeyCode> key) =>
            key.Value == KeyCode.None ? $"{Window.Value} window" : key == Leave ? $"{key.Value} twice" : key.Value.ToString();

        /// <summary>Logs the keys the game uses, and any of ours among them. The game's bindings are only known once it runs.</summary>
        public static void LogClashesOnce()
        {
            if (clashesChecked || !ReInput.isReady || GameManager.playerInput == null)
                return;
            clashesChecked = true;

            Plugin.Log.LogInfo("Keys the game uses: " + string.Join(", ", GameKeys().Select(m => m.keyCode).Distinct().OrderBy(k => k)));
            foreach ((ConfigEntry<KeyCode> key, _) in All)
            {
                string[] actions = GameUses(key.Value);
                string use = key.Value == KeyCode.None ? "not set" : actions.Length == 0 ? "free" : "the game also uses it for " + string.Join(", ", actions);
                Plugin.Log.LogInfo($"Key {key.Definition.Key} = {key.Value}: {use}");
            }
        }

        private static IEnumerable<ActionElementMap> GameKeys() =>
            GameManager.playerInput == null ? Enumerable.Empty<ActionElementMap>()
                : GameManager.playerInput.controllers.maps.GetAllMaps(ControllerType.Keyboard).SelectMany(map => map.AllMaps);

        /// <summary>The game's own actions on a key or mouse button. It numbers joystick buttons its own way, so those can't be compared.</summary>
        public static string[] GameUses(KeyCode key)
        {
            if (key == KeyCode.None || !ReInput.isReady || GameManager.playerInput == null)
                return Array.Empty<string>();
            IEnumerable<ActionElementMap> uses = key >= KeyCode.Mouse0 && key <= KeyCode.Mouse6
                ? GameManager.playerInput.controllers.maps.GetAllMaps(ControllerType.Mouse).SelectMany(map => map.ButtonMaps)
                    .Where(m => m.elementIndex == key - KeyCode.Mouse0)
                : GameKeys().Where(m => m.keyCode == key);
            return uses.Select(m => ReInput.mapping.GetAction(m.actionId)?.name ?? "?").Distinct().ToArray();
        }
    }
}
