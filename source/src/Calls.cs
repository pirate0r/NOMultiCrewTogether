using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace NOMultiCrewTogether
{
    internal static class Calls
    {
        /// <summary>Has a method of the game call ours instead of one of its own.</summary>
        public static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code, MethodInfo theirs, MethodInfo ours, string where)
        {
            List<CodeInstruction> result = code.ToList();
            int swapped = 0;
            foreach (CodeInstruction instruction in result.Where(i => i.Calls(theirs)))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = ours;
                swapped++;
            }
            if (swapped == 0)
            {
                Plugin.Log.LogError($"{theirs.Name} isn't in {where}. The game has probably been updated.");
                SelfCheck.Fail();
            }
            return result;
        }
    }
}
