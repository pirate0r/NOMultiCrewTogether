using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Whoever only works targets and weapons doesn't need the HUD's flying parts. So from the third seat on, without flight control, the flying parts of both the 3D
    /// HUD and the older one go off. Everything else stays: targets, reticles, weapons, warnings, countermeasures, compass,
    /// clocks, systems and damage.
    /// </summary>
    internal static class RearSeatHud
    {
        /// <summary>The flying parts of the 3D HUD.</summary>
        private static readonly HashSet<Type> Physical = new HashSet<Type>
        {
            typeof(PhysicalAltitudeGauge), typeof(PhysicalAoADisplay), typeof(PhysicalAoAIndexer), typeof(PhysicalClimbrateGauge),
            typeof(PhysicalCustomAxis1Gauge), typeof(PhysicalFuelGauge), typeof(PhysicalGIndicator), typeof(PhysicalGearIndicator),
            typeof(PhysicalHoverIndicator), typeof(PhysicalMachIndicator), typeof(PhysicalNozzleGauge), typeof(PhysicalRPMGauge),
            typeof(PhysicalReverseThrustGauge), typeof(PhysicalSpeedGauge), typeof(PhysicalThrottleGauge), typeof(PhysicalWingAngleGauge),
            typeof(PhysicalAutopilotIndicator),
        };

        /// <summary>The same in the older HUD, which the game shows where the 3D one doesn't have a part.</summary>
        private static readonly HashSet<Type> Older = new HashSet<Type>
        {
            typeof(Altitude), typeof(AoABracket), typeof(AoADisplay), typeof(AoAIndexer), typeof(ArtificialHorizon),
            typeof(AutopilotIndicator), typeof(BasicFlightInstruments), typeof(Climbrate), typeof(CustomAxis1Gauge), typeof(FuelGauge),
            typeof(GIndicators), typeof(GearIndicator), typeof(HoverIndicator), typeof(MachIndicator), typeof(NozzleGauge),
            typeof(PropGauge), typeof(RPMGauge), typeof(ReverseThrustGauge), typeof(SpeedGauge), typeof(ThrottleGauge),
            typeof(WingAngleGauge),
        };

        private static readonly AccessTools.FieldRef<HUDAppManager, HUDApp[]> OlderApps = AccessTools.FieldRefAccess<HUDAppManager, HUDApp[]>("apps");

        private static readonly List<GameObject> hidden = new List<GameObject>();
        private static MeshRenderer? ladder;
        private static bool applied;

        /// <summary>From the third seat on, unless they have the flying.</summary>
        public static bool Wanted()
        {
            if (!OptionsPage.FewerRearHud.Value || !CrewScreens.On || !(CrewClient.Crew is Crew crew) || !GameManager.GetLocalPlayer(out Player me))
                return false;
            return crew.SeatOf(me.NetId) > Crew.CopilotSeat && crew.Pilot != me.NetId && !crew.Controls(me.NetId, CrewSystem.FlightControl);
        }

        /// <summary>A few times a second, and after the crew HUD is built: seat, flying and the option can change at any time.</summary>
        public static void Refresh()
        {
            bool wanted = Wanted();
            if (wanted == applied && (!wanted || StillHidden()))
                return;
            if (wanted)
                Hide();
            else
                Show();
        }

        private static bool StillHidden() => hidden.All(part => part == null || !part.activeSelf) && SceneSingleton<PhysicalHUDAppManager>.i is var apps
            && (apps == null || apps.Apps == null || apps.Apps.All(app => app == null || !Physical.Contains(app.GetType()) || !app.gameObject.activeSelf));

        private static void Hide()
        {
            applied = true;
            PhysicalHUDAppManager apps = SceneSingleton<PhysicalHUDAppManager>.i;
            if (apps != null && apps.Apps != null)
            {
                foreach (PhysicalHUDApp app in apps.Apps)
                {
                    if (app != null && Physical.Contains(app.GetType()) && app.gameObject.activeSelf)
                    {
                        app.gameObject.SetActive(false);
                        hidden.Add(app.gameObject);
                    }
                }
            }
            PhysicalHUDCenter? center = SceneSingleton<PhysicalHUDRoot>.i?.HUDCenterController;
            if (center != null && center.PitchLadderRenderer != null && center.PitchLadderRenderer.enabled)
            {
                ladder = center.PitchLadderRenderer;
                ladder.enabled = false;
            }
            HideOlder(SceneSingleton<HUDAppManager>.i);
        }

        private static void Show()
        {
            applied = false;
            foreach (GameObject part in hidden.Where(part => part != null))
                part.SetActive(true);
            hidden.Clear();
            if (ladder != null)
                ladder.enabled = true;
            ladder = null;
            // The game's own check of which older parts show, now that the 3D ones are back.
            if (SceneSingleton<HUDAppManager>.i != null)
                SceneSingleton<HUDAppManager>.i.EvaluateGranularFallback();
        }

        private static void HideOlder(HUDAppManager? manager)
        {
            if (manager == null || OlderApps(manager) is not HUDApp[] apps)
                return;
            foreach (HUDApp app in apps)
            {
                if (app != null && Older.Contains(app.GetType()) && app.gameObject.activeSelf)
                    app.gameObject.SetActive(false);
            }
        }

        /// <summary>The game turns an older part on wherever the 3D HUD doesn't run one, which it now doesn't.</summary>
        [HarmonyPatch(typeof(HUDAppManager), nameof(HUDAppManager.EvaluateGranularFallback))]
        private static class KeepOlderOff
        {
            private static void Postfix(HUDAppManager __instance)
            {
                if (applied)
                    HideOlder(__instance);
            }
        }

        /// <summary>They fly now, with the screens they had: the whole HUD back before the game's next check.</summary>
        public static void Restore()
        {
            if (applied)
                Show();
        }

        /// <summary>A new crew HUD, or none: whatever was hidden belonged to the one before.</summary>
        public static void Forget()
        {
            hidden.Clear();
            // The pitch ladder belongs to the scene's 3D HUD, which stays for the next aircraft.
            if (ladder != null)
                ladder.enabled = true;
            ladder = null;
            bool was = applied;
            applied = false;
            if (was && SceneSingleton<HUDAppManager>.i != null)
                SceneSingleton<HUDAppManager>.i.EvaluateGranularFallback();
        }
    }
}
