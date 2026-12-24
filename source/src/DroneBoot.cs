using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using NuclearOption.UIStyleSystem;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The game's boot sequence, for a Hammerhead with a player in it, which has no cockpit screen to run one on. It's the
    /// sequence of the aircraft with the shortest boot, shown over the player's view from the moment the drop is fired,
    /// timed to end as the game's 4 seconds of falling do.
    /// </summary>
    internal static class DroneBoot
    {
        /// <summary>How long the game keeps the controls of one it dropped locked, in MountedUnit.RailLaunch.</summary>
        private const float GameFallTime = 4f;

        private static readonly AccessTools.FieldRef<MountedUnit, float> RailSpeed = AccessTools.FieldRefAccess<MountedUnit, float>("railSpeed");
        private static readonly AccessTools.FieldRef<MountedUnit, float> RailLength = AccessTools.FieldRefAccess<MountedUnit, float>("railLength");
        private static readonly AccessTools.FieldRef<MountedUnit, float> RailDelay = AccessTools.FieldRefAccess<MountedUnit, float>("railDelay");
        private static readonly AccessTools.FieldRef<Cockpit, GameObject> ScreenPrefab = GameMembers.ScreenPrefab();
        private static readonly MethodInfo Show = GameMembers.BootSequence();

        private static GameObject? shown;

        [HarmonyPatch(typeof(MountedUnit), nameof(MountedUnit.Fire))]
        private static class Fired
        {
            private static void Postfix(MountedUnit __instance) => CrewScreens.Try("drone boot", () => Start(__instance));
        }

        private static void Start(MountedUnit mount)
        {
            if (!(mount.definition is AircraftDefinition) || !(mount.GetUnit() is Aircraft home) || !DroneView.On
                || !(CrewClient.Crew is Crew crew) || crew.AircraftId != home.persistentID.Id || !GameManager.GetLocalPlayer(out Player me)
                || crew.MountOf(me.NetId) != CrewDrones.MountsOf(home).IndexOf(mount))
                return;
            BootHandler? source = Shortest();
            if (source == null)
                return;
            float slide = RailDelay(mount) + (RailSpeed(mount) > 0f ? RailLength(mount) / RailSpeed(mount) : 0f);
            float until = slide + GameFallTime;
            Plugin.Log.LogInfo($"Drone boot: {source.bootSequenceTime:F1} s, slide {slide:F2} s and fall {GameFallTime:F0} s.");
            if (source.bootSequenceTime > until)
                Plugin.Log.LogWarning("Drone boot: longer than the drop, and the drop isn't held for it.");
            Plugin.Instance.StartCoroutine(Run(source, mount, home, me, Mathf.Max(0f, until - source.bootSequenceTime)));
        }

        /// <summary>The boot of the aircraft whose boot is shortest. They all run the same sequence, for their own time.</summary>
        private static BootHandler? Shortest() =>
            Encyclopedia.i.aircraft.Where(d => d != null && d.unitPrefab != null)
                .Select(d => d.unitPrefab.GetComponentInChildren<Cockpit>(true))
                .Where(c => c != null && ScreenPrefab(c) != null)
                .Select(c => ScreenPrefab(c).GetComponentInChildren<BootHandler>(true))
                .Where(b => b != null)
                .OrderBy(b => b.bootSequenceTime).FirstOrDefault();

        private static IEnumerator Run(BootHandler source, MountedUnit mount, Aircraft home, Player me, float wait)
        {
            if (wait > 0f)
                yield return new WaitForSeconds(wait);
            Stop();
            // They may have left the drone view in the meantime.
            if (!DroneView.On)
                yield break;
            var canvas = new GameObject("NOMultiCrewTogether drone boot", typeof(RectTransform), typeof(Canvas));
            Object.DontDestroyOnLoad(canvas);
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            shown = canvas;
            AudioSource sound = canvas.AddComponent<AudioSource>();
            sound.spatialBlend = 0f;
            // Where the game's other interface sounds go, so its volume settings count.
            sound.outputAudioMixerGroup = SoundManager.i.InterfaceMixer;

            var size = ((RectTransform)source.transform).rect.size;
            GameObject copy = Object.Instantiate(source.gameObject, canvas.transform, false);
            var rect = (RectTransform)copy.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            if (size.x > 0f && size.y > 0f)
            {
                rect.sizeDelta = size;
                rect.localScale = Vector3.one * Mathf.Min(Screen.width / size.x, Screen.height / size.y);
            }
            BootHandler boot = copy.GetComponent<BootHandler>();
            Prepare(boot, mount, home, me, sound);
            Show.Invoke(boot, new object[] { boot.destroyCancellationToken });
            // The game turns it off when the sequence is over.
            Canvas overlay = canvas.GetComponent<Canvas>();
            while (boot != null && boot.enabled && shown == canvas)
            {
                // Not over the map or the menu.
                overlay.enabled = !DynamicMap.mapMaximized && !GameplayUI.GameIsPaused;
                yield return null;
            }
            if (shown == canvas)
                Stop();
        }

        /// <summary>What BootHandler.Start and ProcessBootSequence do, for an aircraft that's still cargo: its checks come from its prefab.</summary>
        private static void Prepare(BootHandler boot, MountedUnit mount, Aircraft home, Player me, AudioSource sound)
        {
            Traverse fields = Traverse.Create(boot);
            BootSequence sequence = fields.Field("bootSequence").GetValue<BootSequence>();
            // Everything but its own text stays on the cockpit screen it came from.
            fields.Field("bootObjects").SetValue(new List<GameObject>());
            fields.Field("bootSequenceAudioSource").SetValue(sound);
            fields.Field("aircraft").SetValue(home);

            Aircraft drone = mount.definition.unitPrefab.GetComponent<Aircraft>();
            bool radarJammer = false;
            CrewScreens.Try("drone boot jammer", () => radarJammer = drone.countermeasureManager != null && drone.countermeasureManager.TryGetRadarJammer(out _));
            string ok = "<b><color=#" + ColorUtility.ToHtmlStringRGB(ThemeManager.Active.ColorTheme.AllClear) + ">OK</color></b>";
            string nok = "<b><color=#" + ColorUtility.ToHtmlStringRGB(ThemeManager.Active.ColorTheme.Warning) + ">NOK</color></b>";
            string line = "<b>" + new string('\u2014', 100) + "</b>";
            string name = me.GetDisplayName(PlayerNameContext.ChatOrLeaderboard) ?? "Pilot";
            string map = NetworkSceneSingleton<LevelInfo>.i?.LoadedMapSettings?.MapDetails?.MapName.ToUpper().Replace(" ", "_") ?? "UNKNOWN";
            string faction = home.NetworkHQ != null ? home.NetworkHQ.faction.factionName.ToUpper() : "";

            var lines = new List<BootSequence.BootSequenceElement>(sequence.sequence.Count);
            int hudStart = -1;
            float total = 0f;
            var text = new StringBuilder();
            foreach (BootSequence.BootSequenceElement item in sequence.sequence)
            {
                if (hudStart < 0 && item.text.Contains("{hud_start}"))
                    hudStart = lines.Count;
                text.Clear().Append(item.text).Replace("{hud_start}", string.Empty).Replace("OK", ok).Replace("{new_line}", line)
                    .Replace("{player_name}", name).Replace("{map_name}", map).Replace("{faction}", faction)
                    .Replace("{hardpoint_status}", drone.weaponStations.Count > 0 ? ok : nok)
                    .Replace("{jammer_status}", radarJammer ? ok : nok)
                    .Replace("{radar_status}", drone.radar != null ? ok : nok)
                    .Replace("{designator_status}", drone.GetLaserDesignator() != null ? ok : nok);
                lines.Add(new BootSequence.BootSequenceElement { type = item.type, duration = item.duration, text = text.ToString() });
                total += item.duration;
            }
            fields.Field("processedBootSequence").SetValue(lines);
            fields.Field("hudStartElement").SetValue(hudStart);
            fields.Field("hudStarted").SetValue(false);
            fields.Field("bootSequenceRatio").SetValue(total > 0f ? boot.bootSequenceTime / total : 1f);
            string title = sequence.bootTitleText.Replace("{platform_name}", mount.definition.unitName.ToUpper().Replace(" ", "_").Replace("-", "_"));
            fields.Field("processedBootTitle").SetValue(title);

            var video = fields.Field("bootVideoPlayer").GetValue<UnityEngine.Video.VideoPlayer>();
            fields.Field("bootVideoImage").GetValue<RawImage>().color = ThemeManager.Active.ColorTheme.AllClear;
            video.playbackSpeed = (float)video.length / Mathf.Min(boot.bootVideoTime, boot.bootSequenceTime);
            var titleText = fields.Field("bootTitle").GetValue<TMPro.TextMeshProUGUI>();
            titleText.text = title;
            titleText.gameObject.SetActive(true);
            fields.Field("bootTitleBar").GetValue<Image>().gameObject.SetActive(true);
            fields.Field("bootText").GetValue<TMPro.TextMeshProUGUI>().gameObject.SetActive(true);

            // As the game's start does: the 3D HUD is hidden until the sequence brings it in.
            if (SceneSingleton<HUDModeManager>.i.IsPhysical3D && SceneSingleton<PhysicalHUDRoot>.i.LoadingScreen != null)
            {
                SceneSingleton<PhysicalHUDAppManager>.i.SetVisorDockingAllowed(allowed: false);
                SceneSingleton<PhysicalHMDCenter>.i.gameObject.SetActive(false);
                SceneSingleton<PhysicalHUDCenter>.i.gameObject.SetActive(false);
                fields.Field("hudHidden").SetValue(true);
            }
            BootHandler.IsBooting = true;
        }

        /// <summary>Also when the player leaves it or loses it. The game's own clean-up brings the HUD back.</summary>
        public static void Stop()
        {
            if (shown != null)
                Object.Destroy(shown);
            shown = null;
        }
    }
}
