using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The aircraft's power, for a crew member's HUD and screens. They're off until the pilot starts the engine, and then
    /// start with the game's own sequence, as the pilot's do at the same moment.
    /// </summary>
    internal static class CrewPower
    {
        private static readonly AccessTools.FieldRef<TacScreen, RenderTexture> PictureOf = AccessTools.FieldRefAccess<TacScreen, RenderTexture>("renderTexture");
        private static readonly MethodInfo Sequence = GameMembers.BootSequence();
        private static readonly MethodInfo Title = AccessTools.Method(typeof(BootHandler), "ProcessBootTitle");
        private static readonly MethodInfo Lines = AccessTools.Method(typeof(BootHandler), "ProcessBootSequence");

        /// <summary>The screen otherwise still has the last picture of an earlier flight on it.</summary>
        public static void Blank(GameObject? screenPrefab)
        {
            FlightHud.EnableCanvas(false);
            TacScreen? screen = screenPrefab == null ? null : screenPrefab.GetComponent<TacScreen>();
            RenderTexture? picture = screen == null ? null : PictureOf(screen);
            if (picture == null)
                return;
            RenderTexture before = RenderTexture.active;
            RenderTexture.active = picture;
            GL.Clear(true, true, Color.black);
            RenderTexture.active = before;
        }

        /// <summary>What the game does for the pilot from the first throttle on, without the part that starts the engine.</summary>
        public static void Boot(Aircraft aircraft, IEnumerable<GameObject> screens)
        {
            BootHandler? boot = screens.Select(s => s == null ? null : s.GetComponentInChildren<BootHandler>(true)).FirstOrDefault(b => b != null);
            // In any other case the pilot's are on at once as well.
            if (boot == null || !aircraft.IsLanded() || !CrewView.InSeat || !TacScreenAudioSource.TryGetLocalAudioSource(out AudioSource sound))
                return;
            Traverse parts = Traverse.Create(boot);
            parts.Field("aircraft").SetValue(aircraft);
            parts.Field("bootSequenceAudioSource").SetValue(sound);
            foreach (GameObject part in parts.Field("bootObjects").GetValue<List<GameObject>>())
                part.GetComponent<CanvasGroup>().alpha = 0f;
            Title.Invoke(boot, null);
            Lines.Invoke(boot, null);
            var title = parts.Field("bootTitle").GetValue<TMPro.TextMeshProUGUI>();
            title.text = parts.Field("processedBootTitle").GetValue<string>();
            title.gameObject.SetActive(true);
            parts.Field("bootText").GetValue<Component>().gameObject.SetActive(true);
            parts.Field("bootTitleBar").GetValue<Component>().gameObject.SetActive(true);
            if (SceneSingleton<HUDModeManager>.i.IsPhysical3D && SceneSingleton<PhysicalHUDRoot>.i.LoadingScreen != null)
            {
                SceneSingleton<PhysicalHUDAppManager>.i.SetVisorDockingAllowed(false);
                SceneSingleton<PhysicalHMDCenter>.i.gameObject.SetActive(false);
                SceneSingleton<PhysicalHUDCenter>.i.gameObject.SetActive(false);
                // The game puts them back on when the screen goes before it's done.
                parts.Field("hudHidden").SetValue(true);
            }
            BootHandler.IsBooting = true;
            Sequence.Invoke(boot, new object[] { boot.destroyCancellationToken });
        }

        // The 3D HUD's start-up animation runs on the start-up screen's lifetime, and handing over
        // takes the old pilot's screens away. The game then stops the animation where it is: its loading screen stays up,
        // the other overlays stay off, and the pitch ladder, compass and screen stay shrunk. The game only puts them back
        // at the animation's end, so that's done here instead, as the end does it. Only for a start-up that began on one
        // of the screens going and hasn't ended: the animation switches the overlays off as it begins and on as it ends.
        private static int startups;
        private static Vector3[]? sizesBefore;
        private static BootHandler? starting;
        private static BootHandler? startedBy;
        private static bool animating;

        [HarmonyPatch(typeof(BootHandler), "TryStartHUD")]
        private static class StartupFrom
        {
            private static void Prefix(BootHandler __instance) => starting = __instance;

            private static void Finalizer() => starting = null;
        }

        [HarmonyPatch(typeof(PhysicalLoadingScreen), nameof(PhysicalLoadingScreen.PlayStartupAnimation))]
        private static class StartupSizes
        {
            private static void Prefix(PhysicalLoadingScreen __instance)
            {
                startups++;
                startedBy = starting;
                PhysicalHUDCenter? center = SceneSingleton<PhysicalHUDRoot>.i?.HUDCenterController;
                sizesBefore = center == null ? null : new[]
                {
                    center.PitchLadderRenderer.transform.localScale, center.CompassTapeRenderer.transform.localScale,
                    center.CompassInRenderer.transform.localScale, __instance.transform.localScale,
                };
            }
        }

        /// <summary>The game calls this only as the start-up animation begins (off) and ends (on).</summary>
        [HarmonyPatch(typeof(PhysicalHUDRoot), nameof(PhysicalHUDRoot.SetOverlaysActive))]
        private static class StartupRuns
        {
            private static void Postfix(bool active)
            {
                animating = !active;
                if (!active)
                    return;
                startedBy = null;
                // A crew member's start-up has just ended with the 3D HUD running.
                if (CrewScreens.On)
                    CheckOlderHudNow();
            }
        }

        /// <summary>Screens are about to go. If one of them is in the middle of the 3D HUD's start-up, it's finished once that has stopped.</summary>
        public static void Going(IEnumerable<GameObject> screens)
        {
            BootHandler? from = startedBy;
            if (animating && from != null && sizesBefore != null && screens.Any(s => s != null && from.transform.IsChildOf(s.transform)))
                Plugin.Instance.StartCoroutine(FinishStartup(startups));
        }

        private static IEnumerator FinishStartup(int startup)
        {
            // The animation notices it was stopped on its next step, which may still move something.
            yield return null;
            yield return null;
            PhysicalHUDRoot? root = SceneSingleton<PhysicalHUDRoot>.i;
            PhysicalLoadingScreen? loading = root == null ? null : root.LoadingScreen;
            // Another start-up has begun since, or this one ended after all.
            if (startup != startups || !animating || root == null || loading == null || sizesBefore == null)
                yield break;
            Vector3[] sizes = sizesBefore;
            CrewScreens.Try("start-up end", () =>
            {
                foreach (object entry in Traverse.Create(loading).Field("animApps").GetValue<IList>())
                {
                    Traverse parts = Traverse.Create(entry);
                    PhysicalHUDApp app = parts.Field("App").GetValue<PhysicalHUDApp>();
                    if (app == null)
                        continue;
                    app.transform.localPosition = parts.Field("LocalPos").GetValue<Vector3>();
                    app.transform.localScale = parts.Field("LocalScale").GetValue<Vector3>();
                }
                PhysicalHUDCenter center = root.HUDCenterController;
                center.PitchLadderRenderer.transform.localScale = sizes[0];
                center.CompassTapeRenderer.transform.localScale = sizes[1];
                center.CompassInRenderer.transform.localScale = sizes[2];
                loading.transform.localScale = sizes[3];
                Traverse.Create(loading).Property("IsPlaying").SetValue(false);
                if (SceneSingleton<PhysicalHUDAppManager>.i != null)
                    SceneSingleton<PhysicalHUDAppManager>.i.SetVisorDockingAllowed(true);
                root.SetOverlaysActive(true);
                loading.gameObject.SetActive(false);
                CheckOlderHudNow();
            });
        }

        /// <summary>
        /// Which parts of the older HUD go off is decided by whether the 3D HUD has them running, and the game checks that only
        /// as a HUD is built and when the HUD mode changes. A crew member's HUD is built while the old pilot's start-up may still
        /// be going and their own is about to: the game's own check again a little after it's built, and as a start-up ends
        /// (the overlays coming back on, above).
        /// </summary>
        public static IEnumerator CheckOlderHud()
        {
            yield return null;
            yield return null;
            if (CrewScreens.On)
                CheckOlderHudNow();
        }

        private static void CheckOlderHudNow()
        {
            if (SceneSingleton<HUDAppManager>.i != null)
                SceneSingleton<HUDAppManager>.i.EvaluateGranularFallback();
        }

        /// <summary>The game's own start is for the pilot: it switches the engine off and waits for their throttle.</summary>
        [HarmonyPatch(typeof(BootHandler), "Start")]
        private static class NotForCrew
        {
            private static bool Prefix() => !CrewScreens.On;

            /// <summary>
            /// The game takes for granted that the engine is on here. For a copilot who became the pilot before it was ever
            /// started, switching it would start it, and their throttle already counts as used.
            /// </summary>
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
                code.MethodReplacer(AccessTools.Method(typeof(Aircraft), nameof(Aircraft.CmdToggleIgnition)), AccessTools.Method(typeof(NotForCrew), nameof(SwitchOff)));

            private static void SwitchOff(Aircraft aircraft)
            {
                if (aircraft.Ignition)
                    aircraft.CmdToggleIgnition();
                else if (aircraft.TryGetPilotPlayerState(out PilotPlayerState state))
                    CrewFlight.WaitForThrottle(state);
            }
        }

        /// <summary>
        /// The game switches its older HUD off part by part, for each part the 3D HUD has running. It checks that once, and
        /// for crew that's during the start-up, with the 3D HUD hidden. So both would stay on.
        /// </summary>
        [HarmonyPatch(typeof(PhysicalHUDAppManager), nameof(PhysicalHUDAppManager.HasActiveAppFor))]
        private static class OneHud
        {
            private static void Postfix(PhysicalHUDAppManager __instance, Type legacyType, Dictionary<Type, PhysicalHUDApp> ___appLookup, ref bool __result)
            {
                if (__result || !CrewScreens.On || !BootHandler.IsBooting || legacyType == null
                    || !___appLookup.TryGetValue(legacyType, out PhysicalHUDApp app) || app == null || !app.enabled)
                    return;
                Transform part = app.transform;
                while (part != null && part != __instance.transform && part.gameObject.activeSelf)
                    part = part.parent;
                __result = part == __instance.transform;
            }
        }

        /// <summary>The seat view and the map switch the HUD on whenever they come up.</summary>
        [HarmonyPatch(typeof(FlightHud), nameof(FlightHud.EnableCanvas))]
        private static class NoHud
        {
            private static void Prefix(ref bool enable) => enable &= !CrewScreens.Dark;
        }

        [HarmonyPatch(typeof(PhysicalHUDRoot), "LateUpdate")]
        private static class NoHud3D
        {
            private static bool Prefix(Camera ___hudOverlayCamera, PhysicalHUDMarkerManager ___markerManager)
            {
                if (!CrewScreens.Dark)
                    return true;
                if (___hudOverlayCamera != null)
                    ___hudOverlayCamera.enabled = false;
                if (___markerManager != null)
                    ___markerManager.enabled = false;
                return false;
            }
        }
    }
}
