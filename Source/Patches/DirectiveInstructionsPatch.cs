using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimTalkSwapSwipe
{
    // Stops RimTalk from asking the AI to write "directives" (player orders) into pawn memory.
    // Swap and reorg commands were being saved this way, even when the action was refused.
    [HarmonyPatch]
    public static class DirectiveInstructionPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalk.Data.Constant:GetJsonInstruction",
                new Type[] { typeof(bool), typeof(bool), typeof(bool) });
        }

        static bool Prepare()
        {
            var target = TargetMethod();
            Log.Message(target == null
                ? "[RimTalk Swap & Swipe] DirectiveInstructionPatch: GetJsonInstruction NOT found"
                : "[RimTalk Swap & Swipe] DirectiveInstructionPatch: attached");
            return target != null;
        }

        static void Postfix(ref string __result)
        {
            if (string.IsNullOrEmpty(__result)) return;

            // Cut everything from the directives clause onward. The clause always starts with this text.
            const string marker = "\nOptional keys (Include only if rules or orders changed)";
            int at = __result.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0)
                __result = __result.Substring(0, at);
        }
    }
}