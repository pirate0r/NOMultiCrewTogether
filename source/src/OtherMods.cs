using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Mods that can't do all they do together with this one. This one steps back and says why; theirs is never changed or
    /// switched off. Only looks at
    /// whether they're there and reads their settings.
    /// </summary>
    internal static class OtherMods
    {
        private const string BotePlugin = "com.minec.bote";
        private const string MouseAimPlugin = "com.no.wtmouseaim";
        private const string AutopilotPlugin = "com.qwerty1423.NOAutopilot";

        /// <summary>Meteez's calls itself only Multicrew, and there's just an old copy to go by, so its name counts too.</summary>
        private const string MeteezPlugin = "com.meteez.multicrew";
        private const string MeteezName = "Multicrew";
        private const string SimpleWsoPlugin = "com.bongus.simplewso";

        private static readonly FieldInfo Sticks = GameMembers.CockpitSticks();

        /// <summary>What was already said by itself. The rest is in the crew window.</summary>
        private static readonly HashSet<string> said = new HashSet<string>();
        private static bool mouseAimTold;
        private static float tellAgainAt;
        private const float TellAgain = 2f;
        private static bool settingMissing;
        private static (uint Aircraft, bool Pilot, bool Copilot) stoppedBy;

        private static Aircraft? stickless;
        private static readonly List<Renderer> hidden = new List<Renderer>();

        private static BaseUnityPlugin? Find(string id) =>
            Chainloader.PluginInfos.TryGetValue(id, out PluginInfo mod) && mod.Instance != null ? mod.Instance : null;

        /// <summary>BOTE only lets the targeting camera run for the player who flies the aircraft, so crew with BOTE do without its picture.</summary>
        public static bool Bote => Find(BotePlugin) != null;

        /// <summary>
        /// WT Mouse Aim steers whatever its player has the stick of. On the pilot's PC that's in place of the copilot, and on
        /// the copilot's it stops the game from reading their stick.
        /// </summary>
        private static bool MouseAim
        {
            get
            {
                if (!(Find(MouseAimPlugin) is BaseUnityPlugin mod))
                    return false;
                if (Setting(mod, "General", "Enabled") is bool on)
                    return on;
                // A version this doesn't know. Taken for off, because nobody could do what the message would ask of them.
                if (!settingMissing)
                    Plugin.Log.LogWarning("WT Mouse Aim's on/off setting wasn't found, so it's taken for off. The copilot may not be able to fly next to it.");
                settingMissing = true;
                return false;
            }
        }

        private static string MouseAimKey => Find(MouseAimPlugin) is BaseUnityPlugin mod
            && Setting(mod, "General", "ToggleKey") is KeyCode key && key != KeyCode.None ? $" with {key}" : "";

        /// <summary>A setting of another mod as it is now, or null if there's none of that name.</summary>
        private static object? Setting(BaseUnityPlugin mod, string section, string name)
        {
            var at = new ConfigDefinition(section, name);
            return mod.Config.ContainsKey(at) ? mod.Config[at].BoxedValue : null;
        }

        /// <summary>A new connection: the host doesn't know yet, and takes it for off.</summary>
        public static void Start() => mouseAimTold = false;

        /// <summary>
        /// Every frame once the host has the mod. The host drops requests from someone who sends too many, so it's told again
        /// while what it says about this player's crew isn't right.
        /// </summary>
        public static void TellHost()
        {
            bool on = MouseAim;
            if (on == mouseAimTold && (Time.unscaledTime < tellAgainAt || !HostIsWrong(on)))
                return;
            mouseAimTold = on;
            tellAgainAt = Time.unscaledTime + TellAgain;
            CrewClient.Send(CrewAction.MouseAim, on ? 1u : 0u);
        }

        private static bool HostIsWrong(bool on)
        {
            // The host only goes into it for the two in front, once there is a copilot.
            if (!(CrewClient.Crew is Crew crew) || crew.Adrift || crew.Seats[Crew.CopilotSeat] == 0 || !GameManager.GetLocalPlayer(out Player me))
                return false;
            return me.NetId == crew.Pilot ? crew.PilotMouseAim != on : me.NetId == crew.Seats[Crew.CopilotSeat] && crew.CopilotMouseAim != on;
        }

        /// <summary>Every frame.</summary>
        public static void Update()
        {
            CrewScreens.FinishTargetCamera();
            Crew? crew = CrewClient.Crew;
            uint me = GameManager.GetLocalPlayer(out Player player) ? player.NetId : 0;
            bool stopped = crew != null && !crew.Adrift && crew.CopilotCantFly;
            bool copilot = crew != null && me != 0 && crew.SeatOf(me) == Crew.CopilotSeat && !crew.IsAway(me);
            HideStick(stopped && copilot ? CrewScreens.Boarded : null);

            // One at a time, nothing that's still being read is replaced, and none is used up while it can't be seen.
            if (CrewClient.Notice.Length > 0 || !CrewHud.CanShow)
                return;
            (uint, bool, bool) now = stopped ? (crew!.AircraftId, crew.PilotMouseAim, crew.CopilotMouseAim) : default;
            if (now != stoppedBy)
            {
                stoppedBy = now;
                if (stopped && MouseAimText(crew!, me) is string why && why.Length > 0)
                {
                    CrewClient.Show(why);
                    return;
                }
            }
            string others = OtherCrewText();
            if (others.Length > 0 && !said.Contains(others) && me != 0 && (crew != null || CrewClient.Flying(player) != null))
                SayOnce(others);
            else if (crew != null && CrewScreens.WithoutTargetCamera)
                SayOnce(BoteText);
            else if (crew?.Pending.Count > 0 || crew?.Asking.Count > 0 || CrewClient.Invites.Length > 0)
                SayOnce(AutopilotText());
        }

        private static void SayOnce(string text)
        {
            if (text.Length > 0 && said.Add(text))
                CrewClient.Show(text);
        }

        /// <summary>For the crew window: everything that's limited for this player right now.</summary>
        public static IEnumerable<string> Notes()
        {
            yield return OtherCrewText();
            Crew? crew = CrewClient.Crew;
            if (crew != null && crew.CopilotCantFly && !crew.Adrift && GameManager.GetLocalPlayer(out Player me))
                yield return MouseAimText(crew, me.NetId);
            if (CrewScreens.WithoutTargetCamera)
                yield return BoteText;
            yield return AutopilotText();
        }

        /// <summary>
        /// Another mod on this PC that puts players in crew seats. Nothing is switched off for it on either side: which of them to
        /// use is for the player to choose.
        /// </summary>
        private static string OtherCrewText() => otherCrew ??= FindOtherCrew();

        /// <summary>Looked up once: every mod is loaded before the first frame.</summary>
        private static string? otherCrew;

        private static string FindOtherCrew()
        {
            var names = new List<string>();
            if (Find(MeteezPlugin) != null || Chainloader.PluginInfos.Values.Any(mod => mod.Metadata.Name == MeteezName && mod.Instance != null))
                names.Add("Meteez's Multicrew");
            if (Find(SimpleWsoPlugin) != null)
                names.Add("SimpleWSO");
            return names.Count == 0 ? ""
                : $"{Plugin.Name} isn't compatible with {string.Join(" or ", names)}. Only use one crew mod at a time.";
        }

        private const string BoteText = "BOTE's targeting camera isn't compatible with NOMultiCrewTogether, so your target picture is off.";

        /// <summary>Why the copilot can't fly, for the two it's about.</summary>
        public static string MouseAimText(Crew crew, uint me)
        {
            if (me != 0 && me == crew.Pilot)
                return crew.PilotMouseAim
                    ? $"WT Mouse Aim is on for you{(crew.CopilotMouseAim ? " and the copilot" : "")}, so the copilot can't fly. {(crew.CopilotMouseAim ? "You both have to turn it off" : "Turn it off")}{MouseAimKey} to hand over the controls."
                    : "WT Mouse Aim is on for the copilot, so they can't fly until they turn it off.";
            if (me == 0 || crew.SeatOf(me) != Crew.CopilotSeat)
                return "";
            return crew.CopilotMouseAim
                ? $"WT Mouse Aim is on for you{(crew.PilotMouseAim ? " and the pilot" : "")}, so you can't take the controls. {(crew.PilotMouseAim ? "You both have to turn it off" : "Turn it off")}{MouseAimKey} to fly."
                : "WT Mouse Aim is on for the pilot, so you can't take the controls until they turn it off.";
        }

        /// <summary>Which of the keys for yes and no NOAutopilot uses too, as both are set now. Nothing if there are none.</summary>
        private static string AutopilotText()
        {
            if (!(Find(AutopilotPlugin) is BaseUnityPlugin mod))
                return "";
            HashSet<KeyCode> theirs = new HashSet<KeyCode>(mod.Config.Select(entry => entry.Value.BoxedValue).OfType<KeyboardShortcut>()
                .Where(shortcut => !shortcut.Modifiers.Any()).Select(shortcut => shortcut.MainKey));
            KeyCode[] both = new[] { CrewKeys.Accept.Value, CrewKeys.Deny.Value }.Where(key => key != KeyCode.None && theirs.Contains(key)).Distinct().ToArray();
            return both.Length == 0 ? ""
                : $"NOAutopilot also uses {string.Join(" and ", both)}. Change the key{(both.Length > 1 ? "s" : "")}, or accept and deny in the {CrewKeys.Window.Value} window.";
        }

        /// <summary>The copilot's flight stick, on their own PC only, while they can't be given the controls. Null puts it back.</summary>
        private static void HideStick(Aircraft? of)
        {
            if (of == stickless)
                return;
            foreach (Renderer part in hidden.Where(r => r != null))
                part.enabled = true;
            hidden.Clear();
            stickless = of;
            if (of == null || of.pilots.Length <= Crew.CopilotSeat || !(CrewParts.Find<Cockpit>(of) is Cockpit cockpit) || cockpit == null)
                return;
            Vector3 pilot = of.pilots[Crew.PilotSeat].transform.position, copilot = of.pilots[Crew.CopilotSeat].transform.position;
            foreach (object stick in Sticks?.GetValue(cockpit) as Array ?? Array.Empty<object>())
            {
                var at = AccessTools.Field(stick.GetType(), "transform")?.GetValue(stick) as Transform;
                // The game doesn't say whose it is.
                if (at == null || (at.position - copilot).sqrMagnitude >= (at.position - pilot).sqrMagnitude)
                    continue;
                hidden.AddRange(at.GetComponentsInChildren<Renderer>().Where(r => r.enabled));
            }
            foreach (Renderer part in hidden)
                part.enabled = false;
        }
    }
}
