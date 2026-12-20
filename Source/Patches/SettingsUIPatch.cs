using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimTalkSwapSwipe
{
    // Replaces RimTalk-ExpandActions' settings window to inject our toggle right above drop_weapon
    [HarmonyPatch]
    public static class SettingsUIPatch
    {
        private static Vector2 scrollPosition = Vector2.zero;

        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.RimTalkExpandActionsMod:DoSettingsWindowContents");
        }

        // Helper to draw a bool checkbox bound via reflection to ExpandActions' settings object
        static void DrawBoolField(Rect rect, string label, object settings, string fieldName)
        {
            FieldInfo field = AccessTools.Field(settings.GetType(), fieldName);
            if (field == null) return;
            bool val = (bool)field.GetValue(settings);
            Widgets.CheckboxLabeled(rect, label, ref val);
            field.SetValue(settings, val);
        }

        static bool Prefix(Rect inRect)
        {
            try
            {
                Type modType = AccessTools.TypeByName("RimTalkExpandActions.RimTalkExpandActionsMod");
                object settings = AccessTools.Property(modType, "Settings")?.GetValue(null, null);
                if (settings == null) return true; // Fall back to original UI if settings missing

                float row = 26f;
                float gap = 8f;
                float sectionGap = 18f;
                float width = inRect.width - 20f;
                float totalHeight = 816f;

                Widgets.BeginScrollView(inRect, ref scrollPosition, new Rect(0f, 0f, width, totalHeight));
                float y = 0f;

                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(0f, y, width, 30f), "General & Feedback");
                Text.Font = GameFont.Small;
                y += 30f + gap;
                Widgets.DrawLineHorizontal(0f, y, width);
                y += gap;

                DrawBoolField(new Rect(0f, y, width, row), "Show floating text and notification messages when an action is carried out", settings, "showActionMessages");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Enable detailed debug logging", settings, "enableDetailedLogging");
                y += row + sectionGap;

                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(0f, y, width, 30f), "Action Switches (which actions the AI is allowed to trigger)");
                Text.Font = GameFont.Small;
                y += 30f + gap;
                Widgets.DrawLineHorizontal(0f, y, width);
                y += gap;

                DrawBoolField(new Rect(0f, y, width, row), "Allow recruiting", settings, "enableRecruit");
                y += row;

                // Custom toggle: refreshes RimTalk prompt injection immediately when changed
                bool prevEquip = EquipWeaponSettings.enableEquipWeapon;
                Widgets.CheckboxLabeled(new Rect(0f, y, width, row), "Allow equipping / switching items", ref EquipWeaponSettings.enableEquipWeapon);
                if (prevEquip != EquipWeaponSettings.enableEquipWeapon)
                {
                    AccessTools.Method("RimTalkExpandActions.Memory.AI.SmartPreInjector:RefreshInjection")?.Invoke(null, null);
                }
                y += row;

                DrawBoolField(new Rect(0f, y, width, row), "Allow dropping weapon / surrendering", settings, "enableDropWeapon");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Allow romance / break-up (in this build: only from the debug panel, with a target chosen)", settings, "enableRomance");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Allow combat / work inspirations", settings, "enableInspiration");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Allow forced rest", settings, "enableRest");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Allow giving items", settings, "enableGift");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Allow social dining (eating together)", settings, "enableSocialDining");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Allow social relaxation", settings, "enableSocialRelax");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Allow everyday work (chop wood / mine / clean / firefight / haul / repair / cook / harvest / tend / research)", settings, "enableWork");
                y += row;
                DrawBoolField(new Rect(0f, y, width, row), "Talking-head animation (a pawn's head bobs slightly while they speak)", settings, "enableTalkingHeadAnimation");
                y += row + gap;

                if (Widgets.ButtonText(new Rect(0f, y, 200f, 26f), "Sync protocol to RimTalk"))
                {
                    var m = AccessTools.Method("RimTalkExpandActions.Memory.AI.SmartPreInjector:RefreshInjection");
                    m?.Invoke(null, null);
                    Log.Message(m != null
                        ? "[RimTalk Swap & Swipe] Sync protocol invoked."
                        : "[RimTalk Swap & Swipe] RefreshInjection method not found!");
                }
                if (Find.WindowStack != null && Widgets.ButtonText(new Rect(210f, y, 220f, 26f), "⚡ Open action debug panel"))
                {
                    Type debugType = AccessTools.TypeByName("RimTalkExpandActions.UI.Window_ActionDebug");
                    if (debugType != null) Find.WindowStack.Add((Window)Activator.CreateInstance(debugType));
                }
                y += 26f + sectionGap;

                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(0f, y, width, 30f), "Job Triggers (jobs that start a conversation)");
                Text.Font = GameFont.Small;
                y += 30f + gap;
                Widgets.DrawLineHorizontal(0f, y, width);
                y += gap;

                var jobList = AccessTools.Field(settings.GetType(), "enabledJobTriggers")?.GetValue(settings) as System.Collections.IList;
                int jobCount = jobList?.Count ?? 0;
                Widgets.Label(new Rect(0f, y, width, row), $"Watched jobs: {jobCount}  (when a pawn starts one of these jobs, the AI generates a line about it)");
                y += row + gap;

                if (Find.WindowStack != null)
                {
                    if (Widgets.ButtonText(new Rect(0f, y, 240f, 32f), "Select job triggers..."))
                    {
                        Type jobWinType = AccessTools.TypeByName("RimTalkExpandActions.UI.Window_JobTriggerSettings");
                        if (jobWinType != null) Find.WindowStack.Add((Window)Activator.CreateInstance(jobWinType));
                    }
                }
                else
                {
                    Widgets.Label(new Rect(0f, y, width, row), "(Tip: load a save first, then open the job trigger window)");
                }
                y += 32f + gap;

                if (jobList != null && jobList.Count > 0)
                {
                    if (Widgets.ButtonText(new Rect(0f, y, 160f, 26f), "Clear job triggers"))
                    {
                        jobList.Clear();
                    }
                    y += 26f + gap;
                }
                y += sectionGap;

                Widgets.DrawLineHorizontal(0f, y, width);
                y += gap + 4f;
                if (Widgets.ButtonText(new Rect(0f, y, 160f, 30f), "Reset to defaults"))
                {
                    AccessTools.Method(settings.GetType(), "ResetToDefault")?.Invoke(settings, null);
                    EquipWeaponSettings.enableEquipWeapon = true;
                }

                Widgets.EndScrollView();
                return false;
            }
            catch (Exception ex)
            {
                Log.Error($"[RimTalk Swap & Swipe] Settings UI override failed: {ex.Message}");
                return true;
            }
        }
    }
}
