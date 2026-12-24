using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Rewired;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The crew window's page for changing keys. Clicking a key waits for the next one pressed. Until that one is let go
    /// of, the game's own keys and buttons do nothing, so choosing G doesn't also drop the gear.
    /// </summary>
    internal static class KeyPage
    {
        /// <summary>How long after the new key is let go of the game gets its keys back, so it doesn't see that one go down.</summary>
        private const float AfterRelease = 0.1f;

        /// <summary>Every key once, with the buttons of each joystick apart rather than those of any joystick.</summary>
        private static readonly KeyCode[] Choices = ((KeyCode[])Enum.GetValues(typeof(KeyCode))).Distinct()
            .Where(key => key != KeyCode.None && (key < KeyCode.JoystickButton0 || key >= KeyCode.Joystick1Button0)).ToArray();

        private const float WaitTime = 10f;

        private static ConfigEntry<KeyCode>? waitingFor;
        private static float waitUntil;
        private static KeyCode pressed;
        private static float giveBackAt;
        private static int endedFrame = -1;
        private static readonly List<ActionElementMap> Silenced = new List<ActionElementMap>();
        private static Dictionary<ConfigEntry<KeyCode>, string> warnings = new Dictionary<ConfigEntry<KeyCode>, string>();

        /// <summary>The key pressed now is for this page, not for what it does.</summary>
        public static bool Busy => waitingFor != null || endedFrame == Time.frameCount;

        /// <summary>What the game does with keys of the number row, by this player's own bindings.</summary>
        private static string numberUses = "";

        public static void Opened()
        {
            warnings = CrewKeys.Changeable.ToDictionary(entry => entry.Key, entry => Warning(entry.Key));
            numberUses = string.Join(", ", Enumerable.Range(0, Crew.NumberCount).Select(digit => (Digit: digit, Uses: CrewKeys.GameUses(KeyCode.Alpha0 + digit)))
                .Where(key => key.Uses.Length > 0).Select(key => $"{key.Digit} for {string.Join(" and ", key.Uses)}"));
        }

        public static void Cancel() => End(KeyCode.None);

        /// <summary>Every frame, before anything else looks at the keys.</summary>
        public static void Update()
        {
            if (waitingFor != null)
                Listen(waitingFor);
            else if (Silenced.Count > 0)
            {
                if (pressed != KeyCode.None && Input.GetKey(pressed))
                    giveBackAt = Time.unscaledTime + AfterRelease;
                else if (Time.unscaledTime >= giveBackAt)
                    GiveBack();
            }
        }

        private static void Listen(ConfigEntry<KeyCode> entry)
        {
            KeyCode key = Choices.FirstOrDefault(Input.GetKeyDown);
            if (key == KeyCode.None)
            {
                // Otherwise the game's keys would stay off for good if the page went out of sight some way.
                if (Time.unscaledTime >= waitUntil)
                    Cancel();
                return;
            }
            End(key);
            if (key == KeyCode.Mouse0 || key == KeyCode.Escape)
                return;
            // Saves the file as well.
            entry.Value = key;
            Opened();
        }

        private static void End(KeyCode key)
        {
            if (waitingFor == null)
                return;
            waitingFor = null;
            pressed = key;
            giveBackAt = Time.unscaledTime + AfterRelease;
            endedFrame = Time.frameCount;
        }

        /// <summary>Only what does something at a press. What flies the aircraft stays on, also from the keyboard.</summary>
        private static void Silence()
        {
            if (Silenced.Count > 0 || GameManager.playerInput == null)
                return;
            Silenced.AddRange(GameManager.playerInput.controllers.maps.GetAllMaps().SelectMany(map => map.AllMaps)
                .Where(map => map.enabled && map.elementType == ControllerElementType.Button
                    && ReInput.mapping.GetAction(map.actionId)?.type != InputActionType.Axis));
            foreach (ActionElementMap map in Silenced)
                map.enabled = false;
        }

        private static void GiveBack()
        {
            foreach (ActionElementMap map in Silenced)
                map.enabled = true;
            Silenced.Clear();
        }

        /// <summary>What else the key does. Only a warning: it can make sense for crew, who can't use every key of the game.</summary>
        private static string Warning(ConfigEntry<KeyCode> entry)
        {
            if (entry.Value == KeyCode.None)
                return "";
            List<string> uses = CrewKeys.All.Where(other => other.Key != entry && other.Key.Value == entry.Value).Select(other => other.Does).ToList();
            uses.AddRange(CrewKeys.GameUses(entry.Value).Select(action => $"{action} (the game's own)"));
            return uses.Count > 0 ? "Also used for: " + string.Join(", ", uses)
                : entry.Value.ToString().StartsWith("Joystick") ? "Can't tell whether the game uses this button too." : "";
        }

        public static void Contents()
        {
            GUILayout.Label("Click a key to change it. Only yours, each player sets their own.", CrewLook.Heading);
            foreach ((ConfigEntry<KeyCode> key, string does) in CrewKeys.Changeable)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(does);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(waitingFor == key ? "Press a key..." : key.Value == KeyCode.None ? "Not set" : key.Value.ToString(), GUILayout.Width(110f)) && !Busy)
                {
                    waitingFor = key;
                    waitUntil = Time.unscaledTime + WaitTime;
                    Silence();
                }
                if (key.Value != KeyCode.None && waitingFor != key && GUILayout.Button("Clear", GUILayout.Width(50f)) && !Busy)
                {
                    // Saves the file as well.
                    key.Value = KeyCode.None;
                    Opened();
                }
                GUILayout.EndHorizontal();
                if (warnings.TryGetValue(key, out string warning) && warning.Length > 0)
                {
                    Color before = GUI.contentColor;
                    GUI.contentColor = CrewLook.Orange;
                    GUILayout.Label(warning, CrewLook.Small);
                    GUI.contentColor = before;
                }
            }
            GUILayout.Label("Handing over targets", CrewLook.Heading);
            GUILayout.Label("Double tap someone's number on the number row to send your last target. Hold it to send all of them.");
            if (numberUses.Length > 0)
                GUILayout.Label($"The game also uses {numberUses}.", CrewLook.Note);
            GUILayout.Label("When you're sent some: target select takes one, target cancel refuses one. Hold for all of them.");
            GUILayout.Space(4f);
            GUILayout.Label(waitingFor != null ? "Esc, a left click or waiting 10 seconds cancels." : $"{CrewKeys.Window.Value} always opens this window.", CrewLook.Small);
        }
    }
}
