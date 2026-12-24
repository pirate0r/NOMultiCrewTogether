using HarmonyLib;
using NuclearOption.PhysicalHUD;
using NuclearOption.UIStyleSystem;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Every weapon's HUD fades the flight path marker out near its crosshair or the nose. With the option on, this puts it
    /// back right after, on the normal and the 3D HUD, in any aircraft.
    /// </summary>
    internal static class FlightPathMarker
    {
        [HarmonyPatch(typeof(CombatHUD), "LateUpdate")]
        private static class Flat
        {
            private static void Postfix(CombatHUD __instance)
            {
                FlightHud hud = SceneSingleton<FlightHud>.i;
                if (OptionsPage.KeepFlightPath.Value && __instance.aircraft != null && hud != null && hud.velocityVector != null)
                    hud.velocityVector.color = ThemeManager.Active.ColorTheme.AllClear;
            }
        }

        [HarmonyPatch(typeof(CombatHUD), nameof(CombatHUD.UpdatePhysicalWeaponState))]
        private static class Physical
        {
            private static void Postfix(CombatHUD __instance)
            {
                PhysicalHUDCenter hud = SceneSingleton<PhysicalHUDCenter>.i;
                if (OptionsPage.KeepFlightPath.Value && __instance.aircraft != null && hud != null && hud.FlightPathRenderer != null)
                    hud.FlightPathRenderer.SetColor(ThemeManager.Active.ColorTheme.AllClear);
            }
        }
    }
}
