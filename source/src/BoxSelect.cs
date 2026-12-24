using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Holding the select button locks everything near the middle of the view, and letting go of it then locks one more. This
    /// leaves out what others in the crew have locked. A tap still locks anything.
    /// </summary>
    [HarmonyPatch(typeof(CombatHUD), "TargetSelect")]
    internal static class BoxSelect
    {
        private static HashSet<Unit>? taken;

        private static void Prefix(bool paint)
        {
            bool held = paint || GameManager.playerInput.GetButtonTimedPressUp("Select", PlayerSettings.pressDelay);
            taken = held && OptionsPage.SkipCrewTargets.Value ? LockedByOthers() : null;
        }

        private static void Finalizer() => taken = null;

        /// <summary>The game asks this about everything it could lock, going by the player's own filters.</summary>
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) =>
            Calls.Swap(code, AccessTools.Method(typeof(TargetListSelector), nameof(TargetListSelector.CheckExclusions)),
                AccessTools.Method(typeof(BoxSelect), nameof(Excluded)), "CombatHUD.TargetSelect");

        private static bool Excluded(TargetListSelector filters, Unit unit) => filters.CheckExclusions(unit) || taken?.Contains(unit) == true;

        private static HashSet<Unit>? LockedByOthers() =>
            CrewClient.Crew is Crew crew && GameManager.GetLocalPlayer(out Player me)
                ? new HashSet<Unit>(crew.Members.Where(id => id != 0 && id != me.NetId).SelectMany(CrewMates.UnitsOf))
                : null;
    }
}
