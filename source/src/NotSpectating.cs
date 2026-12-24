using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The game takes a player without an aircraft of their own for someone who has to pick one. Crew have one: the one
    /// they're in. The HUD tells the game so, but only once the engine runs and while there is a pilot.
    /// </summary>
    internal static class NotSpectating
    {
        private static bool IsAboard =>
            CrewClient.Crew is Crew crew && GameManager.GetLocalPlayer(out Player me) && crew.IsCrew(me.NetId)
            && CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aircraft) && !aircraft.disabled;

        private static void OpenMap(DynamicMap map)
        {
            if (!IsAboard)
                map.Maximize();
        }

        /// <summary>The map the game opens by itself: after the pause menu, and some seconds after losing an aircraft.</summary>
        [HarmonyPatch]
        private static class MapByItself
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(GameplayUI), nameof(GameplayUI.ResumeGame));
                yield return AccessTools.Method(LaterMap(), "MoveNext");
            }

            /// <summary>ShowMap waits in a function of its own, which the compiler turns into a type.</summary>
            private static Type LaterMap() =>
                typeof(Player).GetNestedTypes(AccessTools.all).SelectMany(t => t.GetMethods(AccessTools.allDeclared))
                    .Concat(typeof(Player).GetMethods(AccessTools.allDeclared))
                    .Where(m => m.Name.StartsWith("<ShowMap>"))
                    .Select(m => m.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType).First(t => t != null)!;

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
            {
                MethodInfo open = AccessTools.Method(typeof(DynamicMap), nameof(DynamicMap.Maximize));
                bool found = false;
                foreach (CodeInstruction instruction in code)
                {
                    if (instruction.Calls(open))
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = AccessTools.Method(typeof(NotSpectating), nameof(OpenMap));
                        found = true;
                    }
                    yield return instruction;
                }
                if (!found)
                {
                    Plugin.Log.LogError($"Nothing to change in {original.DeclaringType?.Name}.{original.Name}. The game has probably been updated.");
                    SelfCheck.Fail();
                }
            }
        }

        /// <summary>No "Select Aircraft" on the map, as for a pilot.</summary>
        [HarmonyPatch]
        private static class NoNewAircraft
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(GameplayUI), nameof(GameplayUI.ShowSelectAirbase));
                yield return AccessTools.Method(typeof(GameplayUI), nameof(GameplayUI.SelectAirbase));
            }

            private static void Postfix(Button ___selectAircraftButton)
            {
                if (IsAboard)
                    ___selectAircraftButton.gameObject.SetActive(false);
            }
        }
    }
}
