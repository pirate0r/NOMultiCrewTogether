using HarmonyLib;
using NuclearOption.PhysicalHUD;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The pilot's flight instruments ahead of the nose: pitch ladder, compass, waterline, flight path marker and the mouse
    /// stick. Off for crew in a seat behind the copilot's, and for anyone at a turret or looking through one of the
    /// aircraft's cameras, where it covers the screens or shows up in the picture. The weapon sights on the same HUD stay.
    /// </summary>
    internal static class ForwardHud
    {
        private static readonly AccessTools.FieldRef<PhysicalHUDCenter, MeshRenderer> StickOf =
            AccessTools.FieldRefAccess<PhysicalHUDCenter, MeshRenderer>("virtualJoystickPos");
        private static readonly AccessTools.FieldRef<PhysicalHUDCenter, MeshRenderer> StickLineOf =
            AccessTools.FieldRefAccess<PhysicalHUDCenter, MeshRenderer>("virtualJoystickVector");

        /// <summary>Whether this switched them off, so it only puts back what it took.</summary>
        private static bool flatOff;
        private static bool solidOff;

        private static bool Unwanted =>
            CrewView.InSeat && (CrewView.Seat > Crew.CopilotSeat || CrewView.AtTurret || CrewView.AtTargetCamera);

        /// <summary>
        /// Every frame, for the flat HUD. The game has one switch for exactly these parts, which it uses when the 3D HUD
        /// takes over from the flat one.
        /// </summary>
        public static void LateUpdate()
        {
            FlightHud flat = SceneSingleton<FlightHud>.i;
            if (flat == null)
            {
                flatOff = false;
                return;
            }
            if (Unwanted)
            {
                if (flat.LegacyHUDVisible)
                {
                    flat.SetLegacyHUDVisible(false);
                    flatOff = true;
                }
            }
            else if (flatOff)
            {
                flatOff = false;
                // Not when the 3D HUD has been switched on in the meantime: then the game has them off itself.
                HUDModeManager mode = SceneSingleton<HUDModeManager>.i;
                if (mode == null || !mode.IsPhysical3D)
                    flat.SetLegacyHUDVisible(true);
            }
        }

        /// <summary>The 3D HUD's instruments are drawn by these, and the game switches some of them back on as it places them.</summary>
        [HarmonyPatch(typeof(PhysicalHUDCenter), nameof(PhysicalHUDCenter.UpdateFlightInstruments))]
        private static class Solid
        {
            private static void Postfix(PhysicalHUDCenter __instance)
            {
                bool hide = Unwanted;
                if (!hide && !solidOff)
                    return;
                solidOff = hide;
                foreach (MeshRenderer part in new[] { __instance.PitchLadderRenderer,
                    __instance.WaterlineRenderer, __instance.FlightPathRenderer, StickOf(__instance), StickLineOf(__instance) })
                {
                    if (part != null)
                        part.enabled = !hide;
                }
                // The heading tape and its mark stay for the seats behind, and go only at a turret or camera, which look
                // elsewhere.
                bool hideCompass = hide && (CrewView.AtTurret || CrewView.AtTargetCamera);
                foreach (MeshRenderer part in new[] { __instance.CompassTapeRenderer, __instance.CompassInRenderer })
                {
                    if (part != null)
                        part.enabled = !hideCompass;
                }
            }
        }
    }
}
