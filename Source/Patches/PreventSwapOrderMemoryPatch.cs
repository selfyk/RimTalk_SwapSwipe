using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimTalkSwapSwipe
{
    [HarmonyPatch]
    public static class PreventSwapOrderMemoryPatch
    {
        private static readonly string[] SwapOrderKeywords =
        {
            "swap_item", "swap item", "give item",
            "swap_apparel", "swap apparel", "swap clothes", "swap outfit",
            "swap_weapon", "swap weapon",
            "reorganize_weapons", "reorganize_apparel", "reorg weapon", "reorg apparel", "reorg clothes", "reorg outfit"
        };

        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("RimTalkOrders.Pending");
            return type == null ? null : AccessTools.GetDeclaredMethods(type)?.FirstOrDefault(m => m.Name == "Add");
        }

        static bool Prepare()
        {
            var target = TargetMethod();
            Log.Message(target == null
                ? "[RimTalk Swap & Swipe] PreventSwapOrderMemoryPatch: RimTalkOrders.Pending.Add NOT found"
                : $"[RimTalk Swap & Swipe] PreventSwapOrderMemoryPatch: attached to {target}");
            return target != null;
        }
		
        static bool Prefix(object[] __args)
        {
            if (__args == null) return true;

            // Temporary diagnostic: shows every argument RimTalk passes to Pending.Add
            Log.Message("[RimTalk Swap & Swipe] Pending.Add args: " +
                string.Join(" | ", __args.Select(a => a == null ? "null" : a.GetType().Name + ":" + a)));
            foreach (var arg in __args)
            {
                if (arg is string s && !string.IsNullOrEmpty(s))
                {
                    string lower = s.ToLowerInvariant();

                    // Any swap command, however it is worded, must not become a standing order
                    if (SwapIntent.ClassifyCommand(lower) != SwapIntent.Kind.None)
                        return false;

                    // Preset phrases like "swap with nearby person" are swap commands too
                    if (SwapIntent.IsVagueTargetRequest(lower))
                        return false;
                    if (SwapOrderKeywords.Any(k => lower.Contains(k)))
                    {
                        return false;
                    }
                }
            }
            return true;
        }
    }
}
