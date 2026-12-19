using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using osu.Framework.Logging;
using osu.Game.Rulesets.Replayer.Rendering;

namespace osu.Game.Rulesets.Replayer.Patches
{
    public static class FrameStabilityContainerPatch
    {
        public static IEnumerable<CodeInstruction> UpdateSubTreeTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var getMaxCatchupMethod = AccessTools.Method(typeof(FrameStabilityHelper), nameof(FrameStabilityHelper.GetMaxCatchupMilliseconds));
            bool found = false;

            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldc_R8 && instruction.operand is double val && Math.Abs(val - 10.0) < 1e-6)
                {
                    yield return new CodeInstruction(OpCodes.Call, getMaxCatchupMethod);
                    found = true;
                }
                else
                {
                    yield return instruction;
                }
            }

            if (!found)
            {
                Logger.Log("Replayer: FrameStabilityContainer Transpiler could not find ldc.r8 10.0 constant!",
                    LoggingTarget.Runtime, LogLevel.Important);
            }
        }
    }
}
