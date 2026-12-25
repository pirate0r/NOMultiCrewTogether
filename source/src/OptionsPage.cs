using BepInEx.Configuration;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>The crew window's page for what this player wants to see. None of it changes anything on other PCs.</summary>
    internal static class OptionsPage
    {
        public static ConfigEntry<bool> OwnBody = null!;
        public static ConfigEntry<bool> CrewBody = null!;
        public static ConfigEntry<bool> FillSeats = null!;
        public static ConfigEntry<bool> EjectInside = null!;
        public static ConfigEntry<bool> KeepFlightPath = null!;
        public static ConfigEntry<bool> FewerRearHud = null!;
        public static ConfigEntry<bool> SkipCrewTargets = null!;
        public static ConfigEntry<HandOverBy> HandingOver = null!;
        public static ConfigEntry<float> Opacity = null!;
        public static ConfigEntry<float> WindowX = null!;
        public static ConfigEntry<float> WindowY = null!;
        public static ConfigEntry<bool> WindowUnderList = null!;

        public static ConfigEntry<bool> CrewList = null!;
        public static ConfigEntry<float> ListOpacity = null!;
        public static ConfigEntry<float> ListX = null!;
        public static ConfigEntry<float> ListY = null!;

        public static void Bind(ConfigFile config)
        {
            OwnBody = config.Bind("View", "ShowOwnBody", true, "Show your own body when you look from inside an aircraft.");
            CrewBody = config.Bind("View", "ShowCrewBodies", true, "Show the others' bodies when you look from inside an aircraft with crew seats.");
            FillSeats = config.Bind("View", "CrewInEmptySeats", false, "Show the game's own crew in seats without a player, in aircraft that players fly. They only sit there, and a player who joins takes their place.");
            EjectInside = config.Bind("View", "FirstPersonEject", true, "Stay in first person after getting out of an aircraft. Off: the game's outside view.");
            KeepFlightPath = config.Bind("View", "KeepFlightPathMarker", false, "Keep the flight path marker on the HUD when it gets near the middle. Off: it fades out there, as the game does. Works in every aircraft.");
            FewerRearHud = config.Bind("View", "FewerHudPartsInRearSeats", true, "From the third seat on, without the flying: the HUD's flying parts (pitch ladder, speed, altitude, climb, angle of attack, Mach, G, throttle, fuel, nozzles, hover, gear, autopilot) are left out. Targets, weapons, warnings, countermeasures, compass, clocks and systems stay. Off: the whole HUD in every seat.");
            SkipCrewTargets = config.Bind("Targets", "BoxSelectSkipsCrewTargets", true, "Holding target select leaves out what others in your crew have locked. Locking one target still works on anything.");
            HandingOver = config.Bind("Crew", "HandingOver", HandOverBy.Remember, "Pilot. Remember: whoever takes a seat gets what you last gave that seat in that aircraft, except flying. Buttons: hand everything over or take it back with one click in the crew window.");
            var whole = new AcceptableValueRange<float>(0f, 1f);
            Opacity = config.Bind("Window", "Opacity", 0.8f, new ConfigDescription("How much the crew window covers what's behind it, from 0 to 1. Text and buttons stay solid.", whole));
            WindowX = config.Bind("Window", "X", 1f, new ConfigDescription("Where the crew window is across the screen. 0 is docked to the left edge, 1 to the right.", whole));
            WindowY = config.Bind("Window", "Y", 0f, new ConfigDescription("Where the crew window is down the screen. 0 is docked to the top edge, 1 to the bottom.", whole));
            WindowUnderList = config.Bind("Window", "UnderList", true, "The crew window sits on the right, just under the crew list, and moves down as the list grows. Moving the window turns this off.");
            CrewList = config.Bind("List", "Show", true, "Show who's aboard on the screen while you have company. Off: only requests, messages and keys.");
            ListOpacity = config.Bind("List", "Opacity", 0.8f, new ConfigDescription("How much the crew list covers what's behind it, from 0 to 1. Its text stays solid.", whole));
            ListX = config.Bind("List", "X", 1f, new ConfigDescription("Where the crew list is across the screen. 0 is docked to the left edge, 1 to the right.", whole));
            ListY = config.Bind("List", "Y", 0f, new ConfigDescription("Where the crew list is down the screen. 0 is docked to the top edge, 1 to the bottom.", whole));
            // The crew list goes to the upper right and the crew window under it. Once, so the new places show without moving anything.
            ConfigEntry<int> layout = config.Bind("Window", "Layout", 1, "Which default layout the windows were last put in. Leave it.");
            if (layout.Value < 2)
            {
                ListX.Value = 1f;
                ListY.Value = 0f;
                WindowX.Value = 1f;
                WindowY.Value = 0f;
                WindowUnderList.Value = true;
                layout.Value = 2;
            }
            OwnBody.SettingChanged += (_, _) => CrewBodies.Refresh();
            CrewBody.SettingChanged += (_, _) => CrewBodies.Refresh();
            FillSeats.SettingChanged += (_, _) => CrewBodies.Refresh();
        }

        public static void Contents()
        {
            GUILayout.Label("Only for what you see yourself", CrewLook.Heading);
            Switch("Your own body, from inside", OwnBody);
            Switch("Crew bodies, from inside", CrewBody);
            Switch("Crew in empty seats", FillSeats);
            Switch("First person after ejecting or getting out", EjectInside);
            Switch("Flight path marker always visible", KeepFlightPath);
            Switch("Fewer HUD parts in rear seats", FewerRearHud);

            GUILayout.Label("Targets", CrewLook.Heading);
            Switch("Box-select skips what your crew has locked", SkipCrewTargets);

            GUILayout.Label("This window", CrewLook.Heading);
            See("Opacity", Opacity);

            GUILayout.Label("On screen", CrewLook.Heading);
            Switch("Crew list", CrewList);
            See("Crew list opacity", ListOpacity);
            GUILayout.Label("Drag the list while this window is open. It docks to the screen's edges.", CrewLook.Small);

            GUILayout.Label("When you fly", CrewLook.Heading);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Handing over to crew");
            GUILayout.FlexibleSpace();
            if (CrewWindow.Choice("Remember per aircraft", HandingOver.Value == HandOverBy.Remember))
                HandingOver.Value = HandOverBy.Remember;
            if (CrewWindow.Choice("Buttons", HandingOver.Value == HandOverBy.Buttons))
                HandingOver.Value = HandOverBy.Buttons;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Wait before asking again");
            GUILayout.FlexibleSpace();
            int cooldown = InSteps(GUILayout.HorizontalSlider(CrewKeys.Cooldown.Value, 0f, CrewKeys.MaxCooldown, GUILayout.Width(120f)));
            // In steps on both sides, so a value typed into the config stays until the slider is moved.
            if (cooldown != InSteps(CrewKeys.Cooldown.Value))
                CrewKeys.Cooldown.Value = cooldown;
            GUILayout.Label(CrewKeys.Cooldown.Value == 0 ? "off" : $"{CrewKeys.Cooldown.Value / 60}:{CrewKeys.Cooldown.Value % 60:00}", GUILayout.Width(34f));
            GUILayout.EndHorizontal();
        }

        private static void See(string text, ConfigEntry<float> option)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(text);
            GUILayout.FlexibleSpace();
            float opacity = InPercent(GUILayout.HorizontalSlider(option.Value, 0f, 1f, GUILayout.Width(120f)));
            if (opacity != InPercent(option.Value))
                option.Value = opacity;
            GUILayout.Label($"{option.Value * 100f:0}%", GUILayout.Width(34f));
            GUILayout.EndHorizontal();
        }

        /// <summary>The slider moves the opacity by 5 percent at a time.</summary>
        private static float InPercent(float part) => Mathf.RoundToInt(part * 20f) / 20f;

        /// <summary>The slider moves the cooldown by 10 seconds at a time.</summary>
        private static int InSteps(float seconds) => Mathf.RoundToInt(seconds / 10f) * 10;

        private const float SwitchWidth = 58f;

        private static void Switch(string text, ConfigEntry<bool> option)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(text);
            GUILayout.FlexibleSpace();
            // One width for every On and Off, whatever room the text leaves. The width of the crew window's other buttons.
            if (GUILayout.Toggle(option.Value, "On", GUI.skin.button, GUILayout.Width(SwitchWidth)) && !option.Value)
                option.Value = true;
            if (GUILayout.Toggle(!option.Value, "Off", GUI.skin.button, GUILayout.Width(SwitchWidth)) && option.Value)
                option.Value = false;
            GUILayout.EndHorizontal();
        }
    }
}
