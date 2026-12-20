using System.Linq;
using System.Reflection;
using HarmonyLib;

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

        static bool Prepare() => TargetMethod() != null;

        static bool Prefix(object[] __args)
        {
            if (__args == null) return true;
            foreach (var arg in __args)
            {
                if (arg is string s && !string.IsNullOrEmpty(s))
                {
                    string lower = s.ToLowerInvariant();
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
