using System;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using Verse;

namespace RimTalkSwapSwipe.Patches
{
    public static class DialogueCleanPatch
    {
		private static readonly Regex ActionTagRegex = new Regex(
			@"<action\b[^>]*>.*?<\\?/action>|<action\b[^>]*\\?/>|<action\b[^>]*>[^<]*$|<\\?/?action\b[^>]*>",
			RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline
		);
		
        public static string CleanText(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            string cleaned = ActionTagRegex.Replace(input, string.Empty);
            cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
            return cleaned;
        }

        public static void Apply(Harmony harmony)
        {
            if (harmony == null)
                return;

            // 1. Bubble / Interaction Log (runs last)
            TryPatchPlayLog(harmony);

            // 2. Chat Log / TalkHistory (keeps it in sync with bubbles)
            TryPatchTalkHistory(harmony);
        }

        private static void TryPatchPlayLog(Harmony harmony)
        {
            string[] candidates =
            {
                "RimTalk.PlayLogEntry_RimTalkInteraction",
                "RimTalk.Log.PlayLogEntry_RimTalkInteraction",
                "RimTalk.Interaction.PlayLogEntry_RimTalkInteraction"
            };

            Type targetType = null;
            foreach (string name in candidates)
            {
                targetType = AccessTools.TypeByName(name);
                if (targetType != null)
                    break;
            }

            if (targetType == null)
                return;

            MethodInfo method = AccessTools.Method(targetType, "ToGameStringFromPOV_Worker");
            if (method == null)
                return;

            var postfix = new HarmonyMethod(typeof(DialogueCleanPatch), nameof(ToGameStringFromPOV_Worker_Postfix))
            {
                priority = Priority.Last
            };
			
            harmony.Patch(method, postfix: postfix);
            Log.Message("[RimTalk: Swap & Swipe] Hooked PlayLogEntry bubble cleaner (Priority.Last).");
        }

        private static void TryPatchTalkHistory(Harmony harmony)
        {
            Type targetType = AccessTools.TypeByName("RimTalk.Data.TalkHistory");
            if (targetType == null)
                return;

            MethodInfo method = AccessTools.Method(targetType, "AddMessageHistory");
            if (method == null)
                return;

            var prefix = new HarmonyMethod(typeof(DialogueCleanPatch), nameof(AddMessageHistory_Prefix))
            {
                priority = Priority.Last
            };
			
            harmony.Patch(method, prefix: prefix);
            Log.Message("[RimTalk: Swap & Swipe] Hooked TalkHistory log cleaner (Priority.Last).");
        }

        private static void ToGameStringFromPOV_Worker_Postfix(ref string __result)
        {
            try
            {
                if (!string.IsNullOrEmpty(__result))
                {
                    __result = CleanText(__result);
                }
            }
            catch
            {
                // Fail-safe so bubble rendering never breaks
            }
        }

        private static void AddMessageHistory_Prefix(ref string response)
        {
            try
            {
                if (!string.IsNullOrEmpty(response))
                {
                    string cleaned = CleanText(response);
                    if (cleaned != response)
                    {
                        Verse.Log.Message($"[SwapSwipe] Cleaned TalkHistory: '{response}' -> '{cleaned}'");
                    }
                    response = cleaned;
                }
            }
            catch
            {
                // Fail-safe so chat history never breaks
            }
        }
    }
}