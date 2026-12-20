using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimTalkSwapSwipe
{
    // Entry point: registers all Harmony patches when RimWorld finishes loading defs
    [StaticConstructorOnStartup]
    public static class Bootstrap
    {
        static Bootstrap()
        {
            var harmony = new Harmony("moshb.rimtalk.swapswipe");
            harmony.PatchAll();
			Patches.DialogueCleanPatch.Apply(harmony);
            Log.Message("[RimTalk Swap & Swipe] Patch active!");
        }
    }

    // Shared toggle for all weapon, item, and apparel swap features
    public static class EquipWeaponSettings
    {
        public static bool enableEquipWeapon = true;
    }

    // Separates our equip_weapon intent from ExpandActions' default enableWork check
    [HarmonyPatch]
    public static class IsActionEnabledPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.RimTalkExpandActionsSettings:IsActionEnabled");
        }

        static bool Prefix(string intentTag, ref bool __result)
        {
            if (string.Equals(intentTag, "equip_weapon", StringComparison.OrdinalIgnoreCase))
            {
                __result = EquipWeaponSettings.enableEquipWeapon;
                return false;
            }
            return true;
        }
    }

    // Persists our toggle inside RimTalk-ExpandActions' save/settings file
    [HarmonyPatch]
    public static class ExposeDataPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.RimTalkExpandActionsSettings:ExposeData");
        }

        static void Postfix()
        {
            Scribe_Values.Look(ref EquipWeaponSettings.enableEquipWeapon, "enableEquipWeapon", true, false);
        }
    }
}
