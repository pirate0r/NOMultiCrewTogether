using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The game's HUD and screens show the weapon the aircraft's pilot has selected. For crew they show the one this crew
    /// member shoots with. The aircraft itself keeps the pilot's.
    /// </summary>
    internal static class CrewWeaponDisplay
    {
        private static readonly FieldInfo Selected = AccessTools.Field(typeof(WeaponManager), nameof(WeaponManager.currentWeaponStation));
        private static readonly FieldInfo Changed = AccessTools.Field(typeof(WeaponManager), "OnStationChanged");

        private static readonly FieldInfo CountermeasureChanged =
            AccessTools.Field(typeof(CountermeasureManager), nameof(CountermeasureManager.OnNextCountermeasure));
        private static byte? shownCountermeasure;

        /// <summary>The station the game is telling the displays about.</summary>
        private static WeaponStation? updating;

        /// <summary>Some displays only look again when the game says the weapon changed.</summary>
        public static void Refresh(WeaponManager weapons, Func<object?, bool> isOurs)
        {
            foreach (Delegate handler in (Changed.GetValue(weapons) as Action)?.GetInvocationList() ?? Array.Empty<Delegate>())
            {
                if (isOurs(handler.Target))
                    ((Action)handler)();
            }
        }

        /// <summary>
        /// Every frame. The game only tells the weapon panel about another countermeasure on the PC where the key was pressed,
        /// so its boxes for flares and jammer would stay as they were for the rest of the crew.
        /// </summary>
        public static void FollowCountermeasure(Crew? crew)
        {
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            if (crew == null || hud == null || hud.aircraft == null || hud.aircraft.persistentID.Id != crew.AircraftId)
            {
                shownCountermeasure = null;
                return;
            }
            CountermeasureManager manager = hud.aircraft.countermeasureManager;
            if (manager.activeIndex == shownCountermeasure || !manager.TryGetActiveCountermeasure(out _))
                return;
            shownCountermeasure = manager.activeIndex;
            (CountermeasureChanged.GetValue(manager) as Action)?.Invoke();
        }

        [HarmonyPatch]
        private static class ShowTheirs
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(WeaponIndicator), nameof(WeaponIndicator.Refresh));
                yield return AccessTools.Method(typeof(WeaponCMStatus), "RefreshStation");
                yield return AccessTools.Method(typeof(WeaponCMStatus), "RefreshAmmo");
                yield return AccessTools.Method(typeof(WeaponCMStatus), "RefreshColors");
                yield return AccessTools.Method(AccessTools.Method(typeof(WeaponCMStatus), "FlashStation")
                    .GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType, "MoveNext");
                yield return AccessTools.Method(typeof(PhysicalWeaponIndicator), nameof(PhysicalWeaponIndicator.Refresh));
                yield return AccessTools.Method(typeof(PhysicalWeaponIndicator), "TryGetVisibleStation");
                yield return AccessTools.Method(typeof(TargetScreenUI), "UpdateTargetInfo");
                yield return AccessTools.Method(AccessTools.Inner(typeof(TargetScreenUI), "GunCCIPDisplay"), "Update");
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
            {
                List<CodeInstruction> result = code.ToList();
                List<CodeInstruction> reads = result.Where(i => i.LoadsField(Selected)).ToList();
                foreach (CodeInstruction read in reads)
                {
                    read.opcode = OpCodes.Call;
                    read.operand = AccessTools.Method(typeof(CrewScreens), nameof(CrewScreens.ShownStation));
                }
                if (reads.Count == 0)
                {
                    Plugin.Log.LogError($"Nothing to change in {original.DeclaringType?.Name}.{original.Name}. The game has probably been updated.");
                    SelfCheck.Fail();
                }
                return result;
            }
        }

        /// <summary>The dot on the target picture. The game only looks at the station's first turret.</summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.GetTurretRelativeAim))]
        private static class OwnGunsDot
        {
            private static bool Prefix(WeaponStation __instance, ref Vector2 __result)
            {
                if (!CrewScreens.IsOwnStation(__instance) || !GameManager.GetLocalPlayer(out Player me)
                    || !(CrewTurrets.GunOf(me.NetId) is Turret gun) || gun == null)
                    return true;
                __result = gun.GetTurretAimError();
                return false;
            }
        }

        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.Updated))]
        private static class WhichStation
        {
            private static void Prefix(WeaponStation __instance) => updating = __instance;

            private static void Finalizer() => updating = null;
        }

        /// <summary>This display can't show "no weapon", which a pilot never has, and blinks for any gun on the aircraft.</summary>
        [HarmonyPatch(typeof(WeaponCMStatus))]
        private static class Panel
        {
            [HarmonyPrefix, HarmonyPatch("OnStationChanged")]
            private static bool StationChanged(Aircraft ___aircraft, CancellationTokenSource ___stationCts, TextMeshProUGUI ___weaponName,
                TextMeshProUGUI ___weaponAmmo, Image ___weaponImage, Transform ___cargoTransform)
            {
                if (!CrewScreens.Shows(___aircraft.weaponManager) || CrewScreens.ShownStation(___aircraft.weaponManager) != null)
                    return true;
                ___stationCts?.Cancel();
                ___weaponName.text = "";
                ___weaponAmmo.text = "";
                ___weaponImage.gameObject.SetActive(false);
                ___cargoTransform.gameObject.SetActive(false);
                return false;
            }

            [HarmonyPrefix, HarmonyPatch("OnStationFired")]
            private static bool StationFired(Aircraft ___aircraft) =>
                !CrewScreens.Shows(___aircraft.weaponManager)
                || (updating != null && updating == CrewScreens.ShownStation(___aircraft.weaponManager));
        }
    }
}
