using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Reflection;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimTalkSwapSwipe
{
    // Intercepts AI <action> intents before ExpandActions' default executor runs
    [HarmonyPatch]
    public static class ExecutePatch
    {
        public static Pawn LastSpeaker;
        public static int LastTick = -1;

        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.Memory.AI.ActionExecutor:Execute");
        }

        // Pawns whose swap directives must be cleaned because a swap was refused before it could queue.
        // A refused swap never reaches ClearActivePlayerOrders, so the order would otherwise stay in memory.
        internal static readonly List<(Pawn pawn, int untilTick)> DirectiveCleanupQueue = new List<(Pawn, int)>();

        internal static void QueueDirectiveCleanup(Pawn pawn)
        {
            if (pawn == null) return;
            DirectiveCleanupQueue.Add((pawn, Find.TickManager.TicksGame + 180));
        }

        // Called from the tick watcher. Keeps removing swap directives for queued pawns until their window ends.
        internal static void RunDirectiveCleanupQueue(int now)
        {
            for (int i = DirectiveCleanupQueue.Count - 1; i >= 0; i--)
            {
                var (pawn, untilTick) = DirectiveCleanupQueue[i];
                RemoveSwapDirectives(pawn);
                if (now >= untilTick) DirectiveCleanupQueue.RemoveAt(i);
            }
        }

        // Item transfers from RimTalk Expand Actions. They bypass our swap branches, so they need the same guards.
        static bool IsItemTransferIntent(string intent) =>
            string.Equals(intent, "give_item", StringComparison.OrdinalIgnoreCase)
            || string.Equals(intent, "gift_item", StringComparison.OrdinalIgnoreCase);

        static bool Prefix(string intentName, Pawn speaker, Pawn listener)
        {
            bool anyReorgActive = WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None
                || ApparelSwapHelper.CurrentApparelReorgPhase != ApparelSwapHelper.ApparelReorgPhase.None;

            // Gifts and item transfers must follow the same rules as swaps
            if (IsItemTransferIntent(intentName) && speaker != null)
            {
                if (!CanPawnSwapNow(speaker, out string giverReason))
                {
                    Messages.Message(giverReason + ".", speaker, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                // No nearest-colonist fallback for gifts either
                if (listener == null)
                {
                    Messages.Message($"{speaker.LabelShort} has no named partner for this transfer.", speaker, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (!CanPawnSwapNow(listener, out string receiverReason))
                {
                    Messages.Message(receiverReason + ".", listener, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
            }

            if (string.Equals(intentName, "reorganize_weapons", StringComparison.OrdinalIgnoreCase) && speaker?.Map != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                LastSpeaker = speaker; LastTick = Find.TickManager.TicksGame;
                if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.None
                    && Find.TickManager.TicksGame >= WeaponHelper.ReorgCooldownUntilTick)
                {
                    WeaponHelper.ReorganizeColonyWeapons(speaker.Map);
                }
                return false;
            }

            if (string.Equals(intentName, "reorganize_apparel", StringComparison.OrdinalIgnoreCase) && speaker?.Map != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                LastSpeaker = speaker; LastTick = Find.TickManager.TicksGame;
                if (ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.None
                    && Find.TickManager.TicksGame >= ApparelSwapHelper.ApparelReorgCooldownUntilTick)
                {
                    ApparelSwapHelper.ReorganizeColonyApparel(speaker.Map);
                }
                return false;
            }

            if (string.Equals(intentName, "drop_weapon", StringComparison.OrdinalIgnoreCase)
                && (anyReorgActive || WeaponHelper.PendingSwaps.Exists(s => s.A == speaker || s.B == speaker)))
            {
                return false; // Block individual drops during group gathering or 1v1 swap
            }

            if (anyReorgActive && (
                string.Equals(intentName, "swap_weapon", StringComparison.OrdinalIgnoreCase)
                || string.Equals(intentName, "equip_weapon", StringComparison.OrdinalIgnoreCase)
                || string.Equals(intentName, "swap_item", StringComparison.OrdinalIgnoreCase)
                || string.Equals(intentName, "swap_apparel", StringComparison.OrdinalIgnoreCase)))
            {
                return false; // Do not let 1v1 swaps interrupt an active group reorganization
            }

            if (string.Equals(intentName, "swap_weapon", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                LastSpeaker = speaker; LastTick = Find.TickManager.TicksGame;
                // Only a pawn the player actually named counts. Never fall back to the nearest colonist.
                Pawn target = listener ?? GetRecentNamedTarget(speaker);
                if (!CanPawnSwapNow(speaker, out string speakerReason))
                {
                    Messages.Message(speakerReason + ".", speaker, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (target == null)
                {
                    Messages.Message($"{speaker.LabelShort} has no named partner for this swap.", speaker, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (!CanPawnSwapNow(target, out string partnerReason))
                {
                    Messages.Message(partnerReason + ".", target, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (CanTriggerPairSwap(speaker, target) && WeaponHelper.SwapWeapons(speaker, target))
                    MarkPairTriggered(speaker, target);
                return false;
            }

            if (string.Equals(intentName, "equip_weapon", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                if (Find.TickManager.TicksGame < WeaponHelper.ReorgCooldownUntilTick)
                    return false;

                if (WeaponHelper.PendingSwaps.Exists(s => s.A == speaker))
                    return false;

                LastSpeaker = speaker; LastTick = Find.TickManager.TicksGame;
                WeaponHelper.ExecuteEquipWeapon(speaker);
                return false;
            }

            if (string.Equals(intentName, "swap_item", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                LastSpeaker = speaker; LastTick = Find.TickManager.TicksGame;
                Pawn target = listener ?? GetRecentNamedTarget(speaker);
				if (target == null)
				{
					Messages.Message($"{speaker.LabelShort} has no named partner for this swap.", speaker, MessageTypeDefOf.RejectInput, false);
					return false;
				}
                if (!CanPawnSwapNow(speaker, out string speakerReason))
                {
                    Messages.Message(speakerReason + ".", speaker, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (!CanPawnSwapNow(target, out string partnerReason))
                {
                    Messages.Message(partnerReason + ".", target, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (target != null && CanTriggerPairSwap(speaker, target) && ItemSwapHelper.RequestSwapItems(speaker, target)) MarkPairTriggered(speaker, target);
				return false;
            }

            if (string.Equals(intentName, "swap_apparel", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                LastSpeaker = speaker; LastTick = Find.TickManager.TicksGame;
				Pawn target = listener ?? GetRecentNamedTarget(speaker);
				if (target == null)
				{
					Messages.Message($"{speaker.LabelShort} has no named partner for this swap.", speaker, MessageTypeDefOf.RejectInput, false);
					return false;
				}
                if (!CanPawnSwapNow(speaker, out string speakerReason))
                {
                    Messages.Message(speakerReason + ".", speaker, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (!CanPawnSwapNow(target, out string partnerReason))
                {
                    Messages.Message(partnerReason + ".", target, MessageTypeDefOf.RejectInput, false);
                    return false;
                }
                if (target != null && CanTriggerPairSwap(speaker, target) && ApparelSwapHelper.RequestSwapApparel(speaker, target, force: true)) MarkPairTriggered(speaker, target);
				return false;
            }

            return true;
        }

        private static readonly Dictionary<(int, int), int> _lastSwapTriggerTick = new Dictionary<(int, int), int>();

        // Pawn named by the most recent player swap command, and the tick it was named at.
        // Used when an AI <action> tag arrives without a listener, so the name the player gave is honored.
        internal static Pawn RecentNamedTarget;
        internal static int RecentNamedTick = -1;

        // Called by PlayerCommandPatch when a swap command resolves to a target pawn
        internal static void RecordNamedTarget(Pawn target, string commandText)
        {
            if (target == null || string.IsNullOrEmpty(commandText)) return;
			RecentNamedTarget = target;
            RecentNamedTick = Find.TickManager.TicksGame;
        }

        // Returns the named target once, and only within 10 seconds of the command that named it.
        // The name is consumed on use, so a later AI line cannot reuse an old partner.
        internal static Pawn GetRecentNamedTarget(Pawn speaker)
        {
            Pawn named = RecentNamedTarget;
            if (named == null || speaker == null || named == speaker) return null;

            if (Find.TickManager.TicksGame - RecentNamedTick > 600)
            {
                ClearNamedTarget();
                return null;
            }

            RecentNamedTarget = null; // consume
            if (named.Dead || named.Downed || !named.Spawned) return null;
            return named;
        }

        // Forget any remembered partner. Called when a new command names nobody.
        internal static void ClearNamedTarget()
        {
            RecentNamedTarget = null;
            RecentNamedTick = -1;
        }
		
        // Shared check for any swap: a sleeping, downed, dead, or off-map pawn cannot trade.
        // Wrapper: any refusal also queues directive cleanup for that pawn
        internal static bool CanPawnSwapNow(Pawn pawn, out string reason)
        {
            bool ok = CanPawnSwapNowCore(pawn, out reason);
            if (!ok && pawn != null) QueueDirectiveCleanup(pawn);
            return ok;
        }

        internal static bool CanPawnSwapNowCore(Pawn pawn, out string reason)
        {
            reason = null;
            if (pawn == null)
            {
                reason = "No colonist to swap with";
                return false;
            }
            if (pawn.Dead || !pawn.Spawned)
            {
                reason = $"{pawn.LabelShort} is not on the map";
                return false;
            }
            if (pawn.Downed)
            {
                reason = $"{pawn.LabelShort} is downed and can't swap right now";
                return false;
            }
			if (pawn.InBed() || pawn.CurJobDef == JobDefOf.LayDown || !pawn.Awake())
			{
				reason = $"{pawn.LabelShort} is asleep and can't swap right now";
				return false;
			}
            return true;
        }
		
		// True only when a player swap command was issued recently AND the AI reply is a plain
        // commitment (not a question, not a refusal). Stops FallbackReplyPatch from swapping on chatter.
        internal static bool IsFallbackSwapAllowed(string replyLower)
        {
            if (RecentNamedTarget == null || Find.TickManager.TicksGame - RecentNamedTick > 1200) return false;
            if (replyLower.Contains("?")) return false;

            string[] refusals = { "not sure", "don't", "do not", "not a good", "can't", "cannot", "won't", "rather not", "not going" };
            return !refusals.Any(r => replyLower.Contains(r));
        }

        // Picks one apparel slot from a player command, or null to swap the whole outfit.
        // Supports English and Indonesian words. Returned key is matched against apparel labels.
        internal static string ExtractApparelSlotKeyword(string commandLower)
        {
            var slots = new (string key, string[] words)[]
            {
                ("shirt",  new[] { "shirt", "baju", "kemeja", "kaos" }),
                ("pants",  new[] { "pants", "celana" }),
                ("jacket", new[] { "jacket", "jaket", "parka", "duster", "coat" }),
                ("helmet", new[] { "helmet", "helm", "topi" }),
                ("vest",   new[] { "vest", "rompi" }),
            };

            foreach (var slot in slots)
                foreach (var word in slot.words)
                    if (Regex.IsMatch(commandLower, $@"\b{word}\b")) return slot.key;

            return null;
        }
		
        // Returns true while this pawn pair is inside its swap cooldown. Does not start a cooldown.
        internal static bool IsPairOnCooldown(Pawn a, Pawn b)
        {
            if (a == null || b == null) return true;
            int id1 = Math.Min(a.thingIDNumber, b.thingIDNumber);
            int id2 = Math.Max(a.thingIDNumber, b.thingIDNumber);
            int now = Find.TickManager.TicksGame;
            return _lastSwapTriggerTick.TryGetValue((id1, id2), out int lastTick) && now - lastTick < 1800;
        }

        // Starts the 30-second cooldown. Call only after a swap request was accepted.
        internal static void MarkPairTriggered(Pawn a, Pawn b)
        {
            if (a == null || b == null) return;
            int id1 = Math.Min(a.thingIDNumber, b.thingIDNumber);
            int id2 = Math.Max(a.thingIDNumber, b.thingIDNumber);
            _lastSwapTriggerTick[(id1, id2)] = Find.TickManager.TicksGame;
        }

        // Kept under the old name so existing checks still compile. Read-only: never starts a cooldown.
        internal static bool CanTriggerPairSwap(Pawn a, Pawn b) => !IsPairOnCooldown(a, b);
		
        internal static void ClearActivePlayerOrders(Pawn pawn, params string[] keywords)
        {
            if (pawn == null) return;
            try
            {
                var pendingType = AccessTools.TypeByName("RimTalkOrders.Pending");
                if (pendingType == null)
                {
                    Log.Warning("[RimTalk Swap & Swipe] RimTalkOrders.Pending type not found; orders cannot be cleared");
                }
                else
                {
                    var clearMethod = AccessTools.Method(pendingType, "ClearFor", new[] { typeof(Pawn) });
                    if (clearMethod == null)
                        Log.Warning("[RimTalk Swap & Swipe] RimTalkOrders.Pending.ClearFor(Pawn) not found");
                    else
                        clearMethod.Invoke(null, new object[] { pawn });
                }
				
                // Directives are the real player orders in this RimTalk build
                RemoveSwapDirectives(pawn);

                if (pawn.AllComps == null || keywords == null || keywords.Length == 0) return;
                foreach (var comp in pawn.AllComps)
                {
                    if (comp == null) continue;
                    string typeName = comp.GetType().FullName ?? "";
                    if (typeName.IndexOf("Memory", StringComparison.OrdinalIgnoreCase) < 0
                        && typeName.IndexOf("Order", StringComparison.OrdinalIgnoreCase) < 0
                        && typeName.IndexOf("Directive", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var fields = comp.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    foreach (var f in fields)
                    {
                        if (f.Name.IndexOf("Order", StringComparison.OrdinalIgnoreCase) < 0
                            && f.Name.IndexOf("Directive", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (f.GetValue(comp) is System.Collections.IList list)
                        {
                            for (int i = list.Count - 1; i >= 0; i--)
                            {
                                string entry = list[i]?.ToString() ?? "";
                                if (keywords.Any(k => entry.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    list.RemoveAt(i);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Log instead of silently swallowing, so order cleanup failures show up in Player.log
                Log.Warning($"[RimTalk Swap & Swipe] ClearActivePlayerOrders failed for {pawn.LabelShort}: {ex.GetType().Name}: {ex.Message}");
            }
        }
		
        // Reads a bool property or field by name, from either a property or a field
        static bool ReadBool(object obj, string name)
        {
            var prop = obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null && prop.PropertyType == typeof(bool)) return (bool)prop.GetValue(obj);

            var field = obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null && field.FieldType == typeof(bool)) return (bool)field.GetValue(obj);

            return false;
        }

        // Collects every string property and field of an object into one lowercase text,
        // so we can read a directive's content without knowing its field name
        static string ReadAllText(object obj)
        {
            var parts = new List<string>();
            foreach (var p in obj.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0)
                    parts.Add(p.GetValue(obj) as string);
            }
            foreach (var f in obj.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (f.FieldType == typeof(string))
                    parts.Add(f.GetValue(obj) as string);
            }
            return string.Join(" ", parts.Where(s => !string.IsNullOrEmpty(s))).ToLowerInvariant();
        }

        // Removes directive entries (player orders) whose text is a swap or reorg command.
        // Returns how many were removed, so the count can be logged.
        internal static int RemoveSwapDirectives(Pawn pawn)
        {
            int removed = 0;
            if (pawn?.AllComps == null) return 0;

            foreach (var comp in pawn.AllComps)
            {
                if (comp == null) continue;
                if (comp.GetType().FullName?.IndexOf("Memory", StringComparison.OrdinalIgnoreCase) < 0) continue;

                foreach (var f in comp.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!(f.GetValue(comp) is System.Collections.IList list)) continue;
                    // Temporary diagnostic: shows every list we scan on memory components
                    Log.Message($"[RimTalk Swap & Swipe] scan {comp.GetType().Name}.{f.Name} count={list.Count}");

                    for (int i = list.Count - 1; i >= 0; i--)
                    {
                        object entry = list[i];
                        if (entry == null) continue;

                        try
                        {
                            if (!ReadBool(entry, "IsDirective")) continue;

                            string text = ReadAllText(entry);
                            bool isSwapOrReorg = SwapIntent.ClassifyCommand(text) != SwapIntent.Kind.None
                                || text.Contains("reorg");
                            if (!isSwapOrReorg) continue;

                            list.RemoveAt(i);
                            removed++;
                        }
                        catch (Exception ex)
                        {
                            Log.Warning($"[RimTalk Swap & Swipe] RemoveSwapDirectives skipped an entry: {ex.GetType().Name}: {ex.Message}");
                        }
                    }
                }
            }

            if (removed > 0)
                Log.Message($"[RimTalk Swap & Swipe] Removed {removed} swap/reorg directive(s) for {pawn.LabelShort}");
            return removed;
        }
		
    }

    // Fallback keyword watcher in case the AI roleplays an action without emitting an <action> tag
    [HarmonyPatch]
    public static class FallbackReplyPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalk.Service.TalkService:GetTalk", new Type[] { typeof(Pawn) })
                ?? AccessTools.Method("RimTalk.Service.TalkService:GetTalk");
        }

        // True when the reply commits to a swap but the speaker, or a colonist the reply names, cannot trade right now
        static bool ShouldSuppressSwapPromise(Pawn speaker, string reply)
        {
            string lower = reply.ToLowerInvariant();
            if (SwapIntent.ClassifyCommand(lower) == SwapIntent.Kind.None) return false;

            if (!ExecutePatch.CanPawnSwapNow(speaker, out _)) return true;

            return speaker.Map != null && speaker.Map.mapPawns.FreeColonistsSpawned.Any(p =>
                p != speaker && lower.Contains(p.LabelShort.ToLowerInvariant()) && !ExecutePatch.CanPawnSwapNow(p, out _));
        }
		
        // Removes negated or alternative targets such as "NOT swap_item" or "or reorganize_apparel",
        // so a sentence that says what NOT to do cannot trigger that action.
        internal static string StripNegations(string text) =>
            Regex.Replace(text, @"\b(not|or|never|don't|do not)\s+(swap_\w+|reorganize_\w+|reorg\s+\w+)", " ", RegexOptions.IgnoreCase);

        static void Postfix(Pawn pawn, ref string __result)
        {
            if (!EquipWeaponSettings.enableEquipWeapon) return;
            if (pawn == null || string.IsNullOrEmpty(__result)) return;

            // Stop the AI from promising a swap that cannot happen right now
            if (ShouldSuppressSwapPromise(pawn, __result))
            {
                string refusal = ExecutePatch.CanPawnSwapNow(pawn, out _)
                    ? "Not right now, they can't swap."
                    : "(groggily) Not right now, I can't do that.";
                __result = refusal;
                return;
            }
			
            // Avoid double-triggering right after ExecutePatch handled an <action> for this pawn
            if (ExecutePatch.LastSpeaker == pawn && Find.TickManager.TicksGame - ExecutePatch.LastTick <= 5)
                return;

            // Buffer AI-generated lines during weapon reorganization for smooth playback
            if (WeaponHelper.IsBufferingAI || WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Discussing)
            {
                var slot = WeaponHelper.PendingDecisions.FirstOrDefault(
                    d => d.Pawn == pawn && string.IsNullOrEmpty(d.StoredSpeech));
                if (slot != null)
                {
                    slot.StoredSpeech = __result;
                    Log.Message($"[RimTalk Swap & Swipe] Buffered AI line for {pawn.LabelShort}: {__result}");
                }
                return;
            }

            if ((Find.TickManager.TicksGame < WeaponHelper.ReorgCooldownUntilTick
                    || Find.TickManager.TicksGame < ApparelSwapHelper.ApparelReorgCooldownUntilTick)
                && WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.None
                && ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.None)
                return;

            string text = __result.ToLowerInvariant();

            // 1a. Categorize keywords strictly
            bool mentionsWeapon = text.Contains("weapon") || text.Contains("gun") || text.Contains("rifle")
                || text.Contains("revolver") || text.Contains("knife") || text.Contains("sword") || text.Contains("blade")
                || text.Contains("firearm") || text.Contains("pistol") || text.Contains("shotgun");
            
            bool mentionsApparel = text.Contains("outfit") || text.Contains("armor") || text.Contains("apparel")
                || text.Contains("clothes") || text.Contains("clothing") || text.Contains("jacket") || text.Contains("parka")
                || text.Contains("shirt") || text.Contains("pants") || text.Contains("helmet") || text.Contains("hat")
                || text.Contains("vest") || text.Contains("duster") || text.Contains("coat")
                || (text.Contains("gear") && !mentionsWeapon);

            bool mentionsItem = (text.Contains("item") || text.Contains("medicine") || text.Contains("meal") || text.Contains("ration") || text.Contains("wood") || text.Contains("inventory"))
                && !mentionsWeapon && !mentionsApparel;

            bool wantsSwapVerb = text.Contains("swap") || text.Contains("switch") || text.Contains("trade") || text.Contains("exchange")
                || text.Contains("give") || text.Contains("hand") || text.Contains("pass") || text.Contains("lend") || text.Contains("share");
            
            // Check for specific colonist names (prioritizes 1v1)
            Pawn namedTarget = pawn.Map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(
                p => p != pawn && text.Contains(p.LabelShort.ToLowerInvariant()));

            // 1b. Apparel Reorg
            bool explicitApparelReorg = text.Contains("reorganize") || text.Contains("reorg");
            if (mentionsApparel && (explicitApparelReorg || namedTarget == null) && (explicitApparelReorg || text.Contains("everyone") || text.Contains("all of you") || text.Contains("gather") || text.Contains("compare") || text.Contains("check our")))
            {
                if (ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.None
                    && Find.TickManager.TicksGame >= ApparelSwapHelper.ApparelReorgCooldownUntilTick)
                {
                    ApparelSwapHelper.ReorganizeColonyApparel(pawn.Map);
                }
                return;
            }

            // 1c. Weapon Reorg
            bool explicitWeaponReorg = text.Contains("reorganize") || text.Contains("reorg");
            if (mentionsWeapon && (explicitWeaponReorg || namedTarget == null) && (explicitWeaponReorg || text.Contains("everyone") || text.Contains("all of you") || text.Contains("gather")))
            {
                if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.None
                    && Find.TickManager.TicksGame >= WeaponHelper.ReorgCooldownUntilTick)
                {
                    WeaponHelper.PendingSwaps.Clear();
                    WeaponHelper.ReorganizeColonyWeapons(pawn.Map);
                }
                return;
            }

            if (WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None 
                || ApparelSwapHelper.CurrentApparelReorgPhase != ApparelSwapHelper.ApparelReorgPhase.None)
                return;

            bool hasOtherAction = __result.IndexOf("<action>", StringComparison.OrdinalIgnoreCase) >= 0
                && __result.IndexOf("equip_weapon", StringComparison.OrdinalIgnoreCase) < 0
                && __result.IndexOf("swap_item", StringComparison.OrdinalIgnoreCase) < 0;
            // Always strip raw <action>...</action> tags from the displayed reply
            __result = Regex.Replace(__result, @"<action>.*?</action>", "", RegexOptions.IgnoreCase).Trim();
            if (hasOtherAction) return;

            // 1d. 1v1 Apparel Swap (only filter to a single slot if explicitly requested)
            if (mentionsApparel && wantsSwapVerb && namedTarget != null && ExecutePatch.IsFallbackSwapAllowed(text))
            {
                if (!ExecutePatch.CanTriggerPairSwap(pawn, namedTarget)) return;
                string[] specificSlots = { "pants", "shirt", "t-shirt", "jacket", "parka", "helmet", "hat", "vest", "duster", "coat", "armor" };
                bool explicitSingle = text.Contains("only ") || text.Contains("just ") || text.Contains("give ") || text.Contains("hand over ");
                string apparelKeyword = explicitSingle ? specificSlots.FirstOrDefault(k => text.Contains(k)) : null;
                if (ApparelSwapHelper.RequestSwapApparel(pawn, namedTarget, force: true, keyword: apparelKeyword)) ExecutePatch.MarkPairTriggered(pawn, namedTarget);
				return;
            }

            // 1e. 1v1 Item Swap
            if (mentionsItem && wantsSwapVerb && namedTarget != null && ExecutePatch.IsFallbackSwapAllowed(text))
            {
                if (!ExecutePatch.CanTriggerPairSwap(pawn, namedTarget)) return;
                if (ItemSwapHelper.RequestSwapItems(pawn, namedTarget)) ExecutePatch.MarkPairTriggered(pawn, namedTarget);
				return;
            }

            // 2. 1v1 Weapon Swap
            bool wantsWeaponTrade = (mentionsWeapon && (wantsSwapVerb || text.Contains("take") || text.Contains("grab") || text.Contains("use")));
            if (wantsWeaponTrade && ExecutePatch.IsFallbackSwapAllowed(text))
            {
                // Never fall back to the nearest colonist; only the named one counts
                Pawn weaponTarget = namedTarget;
                if (weaponTarget != null)
                {
                    if (!ExecutePatch.CanTriggerPairSwap(pawn, weaponTarget)) return;
                    if (WeaponHelper.SwapWeapons(pawn, weaponTarget)) ExecutePatch.MarkPairTriggered(pawn, weaponTarget);
                    return;
                }
            }

            // 3. Generic upgrade trigger
            bool hasVerb = Array.Exists(new[] { "grab", "take", "equip", "get", "need", "pick up" }, v => text.Contains(v));
            if (hasVerb && (mentionsWeapon || text.Contains("something better")))
            {
                if (text.Contains("grab my ") || text.Contains("drop the ")) return;
                WeaponHelper.ExecuteEquipWeapon(pawn);
            }
        }
    }

    [HarmonyPatch]
    public static class PlayerCommandPatch
    {
        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("RimTalk.Service.CustomDialogueService");
            if (type == null) return null;

            // Real signature in this RimTalk build has 5 parameters (see stack trace in Player log)
            return AccessTools.Method(type, "ExecuteDialogue", new Type[] { typeof(Pawn), typeof(Pawn), typeof(string), typeof(bool), typeof(string) })
                ?? AccessTools.Method(type, "ExecuteDialogue", new Type[] { typeof(Pawn), typeof(Pawn), typeof(string), typeof(bool) })
                ?? AccessTools.Method(type, "ExecuteDialogue", new Type[] { typeof(Pawn), typeof(string) })
                ?? AccessTools.GetDeclaredMethods(type)?.FirstOrDefault(m => m.Name == "ExecuteDialogue");
        }

        static bool Prepare()
        {
            // Log which overload we attach to, so we can confirm it in Player.log
            var target = TargetMethod();
            Log.Message(target == null
                ? "[RimTalk Swap & Swipe] PlayerCommandPatch: ExecuteDialogue NOT found"
                : $"[RimTalk Swap & Swipe] PlayerCommandPatch: attached to {target}");
            return target != null;
        }

        static void Postfix(Pawn initiator, Pawn recipient, string message)
        {
            if (!EquipWeaponSettings.enableEquipWeapon || string.IsNullOrEmpty(message)) return;
            Map map = initiator?.Map ?? Find.CurrentMap;
            if (map == null) return;
			
            string text = FallbackReplyPatch.StripNegations(message.ToLowerInvariant());
			
            // Questions are not commands, unless they contain an explicit action token like reorganize_apparel
            if (text.Contains("?") && !text.Contains("_")) return;

            // Reorganize commands
            if (text.Contains("reorganize_weapons") || text.Contains("reorg weapon") || (text.Contains("reorganize") && text.Contains("weapon")))
            {
                if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.None
                    && Find.TickManager.TicksGame >= WeaponHelper.ReorgCooldownUntilTick)
                {
                    WeaponHelper.ReorganizeColonyWeapons(map);
                }
                return;
            }

            if (text.Contains("reorganize_apparel") || text.Contains("reorg apparel") || text.Contains("reorg clothes") || text.Contains("reorg outfit")
                || (text.Contains("reorganize") && SwapIntent.ContainsWord(text, SwapIntent.ApparelWords)))
            {
                if (ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.None
                    && Find.TickManager.TicksGame >= ApparelSwapHelper.ApparelReorgCooldownUntilTick)
                {
                    ApparelSwapHelper.ReorganizeColonyApparel(map);
                }
                return;
            }

            // Swap commands
            SwapIntent.Kind kind = SwapIntent.ClassifyCommand(text);
            if (kind == SwapIntent.Kind.None) return;

            // The actor is the colonist the player is talking to. Initiator is the player's own avatar, so it is only a fallback.
            Pawn actor = (recipient != null && recipient != initiator && recipient.IsColonist) ? recipient : initiator;
            if (actor == null) return;
			
            // Naming the actor themself is a different mistake from naming nobody
            if (actor.LabelShort != null && text.Contains(actor.LabelShort.ToLowerInvariant()))
            {
                // Only a self-reference if no other colonist is named in the same message
                bool namesOther = map.mapPawns.FreeColonistsSpawned.Any(
                    p => p != actor && text.Contains(p.LabelShort.ToLowerInvariant()));
                if (!namesOther)
                {
                    ExecutePatch.ClearNamedTarget();
                    Messages.Message($"{actor.LabelShort} can't swap with themselves. Name another colonist.", actor, MessageTypeDefOf.RejectInput, false);
                    return;
                }
            }

            // A named colonist always wins. A vague request ("nearby person", "closest colonist")
            // means whoever is closest to the actor. Nothing is guessed when neither applies.
            bool vague = SwapIntent.IsVagueTargetRequest(text);
            Pawn named = map.mapPawns.AllPawnsSpawned
                .FirstOrDefault(p => p != actor && p.RaceProps.Humanlike && !p.Dead
                    && text.Contains(p.LabelShort.ToLowerInvariant()))
                ?? (vague
                    ? map.mapPawns.FreeColonistsSpawned
                        .Where(p => p != actor && !p.Dead && !p.Downed)
                        .OrderBy(p => p.Position.DistanceTo(actor.Position))
                        .FirstOrDefault()
                    : null);
					
            if (named == null)
            {
                // Drop any partner remembered from an earlier command
                ExecutePatch.ClearNamedTarget();
                Messages.Message("There's no colonist with that name.", MessageTypeDefOf.RejectInput, false);
                return;
            }
			
            if (vague)
            {
                Messages.Message($"Closest colonist to {actor.LabelShort}: {named.LabelShort}.", actor, MessageTypeDefOf.NeutralEvent, false);
            }
			
            if (!named.IsColonist)
            {
                // Non-colonist humans: future stealing mechanic will hook in here
                Messages.Message($"{named.LabelShort} is not a colonist, so they can't swap with you.", named, MessageTypeDefOf.RejectInput, false);
                return;
            }
			
            if (named.Downed)
            {
                ExecutePatch.ClearNamedTarget();
                Messages.Message($"{named.LabelShort} is downed and can't swap right now.", named, MessageTypeDefOf.RejectInput, false);
                return;
            }

            Pawn target = named;
            // Both the actor and the partner must be able to trade right now
            if (!ExecutePatch.CanPawnSwapNow(actor, out string actorReason))
            {
                Messages.Message(actorReason + ".", actor, MessageTypeDefOf.RejectInput, false);
                return;
            }
            if (!ExecutePatch.CanPawnSwapNow(target, out string targetReason))
            {
                Messages.Message(targetReason + ".", target, MessageTypeDefOf.RejectInput, false);
                return;
            }

            ExecutePatch.RecordNamedTarget(target, text);

            switch (kind)
            {
                case SwapIntent.Kind.Item:
                    if (ExecutePatch.CanTriggerPairSwap(actor, target) && ItemSwapHelper.RequestSwapItems(actor, target))
                        ExecutePatch.MarkPairTriggered(actor, target);
                    break;

                case SwapIntent.Kind.Apparel:
                    if (ExecutePatch.CanTriggerPairSwap(actor, target)
                        && ApparelSwapHelper.RequestSwapApparel(actor, target, force: true, keyword: ExecutePatch.ExtractApparelSlotKeyword(text)))
                        ExecutePatch.MarkPairTriggered(actor, target);
                    break;

                case SwapIntent.Kind.Weapon:
                    if (!target.WorkTagIsDisabled(WorkTags.Violent)
                        && ExecutePatch.CanTriggerPairSwap(actor, target)
                        && WeaponHelper.SwapWeapons(actor, target))
                        ExecutePatch.MarkPairTriggered(actor, target);
                    break;
            }
        }
    }
	
    [HarmonyPatch]
    public static class BuildProtocolTextPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.Memory.AI.SmartPreInjector:BuildProtocolText");
        }

        static void Postfix(ref string __result)
        {
            if (string.IsNullOrEmpty(__result) || !EquipWeaponSettings.enableEquipWeapon) return;
            if (__result.Contains("swap_apparel")) return;

            string anchor = "drop_weapon = drops the weapon they are holding;";
            string injection = "swap_item = ONLY for inventory items; swap_apparel = swaps worn clothes/armor directly without undressing; reorganize_apparel = telling EVERYONE to gather and compare outfits; swap_weapon = swaps held weapons directly between two colonists; equip_weapon = picks up best reachable weapon; reorganize_weapons = telling EVERYONE to gather and drop weapons for redistribution (NEVER use drop_weapon for reorganize_weapons or swap_weapon); RULE: If you or the target colonist are asleep, in bed, or downed, DO NOT promise or emit any swap action tag—politely refuse in character instead; " + anchor;
            __result += " " + injection;

        }
    }

    [HarmonyPatch(typeof(TickManager), nameof(TickManager.DoSingleTick))]
    public static class PendingSwapTickPatch
    {
        static void Postfix()
        {
            int now = Find.TickManager.TicksGame;
            if (now % 30 != 0) return;

            // Remove refused-swap directives that RimTalk may have just added
            ExecutePatch.RunDirectiveCleanupQueue(now);

            // --- Apparel Reorg ---
            if (ApparelSwapHelper.PendingApparelReorgMap != null)
            {
                Map map = ApparelSwapHelper.PendingApparelReorgMap;
                var participants = map.mapPawns.FreeColonistsSpawned
                    .Where(p => !p.Dead && !p.Downed && p.apparel != null)
                    .ToList();

                // Keep everyone standing in the circle and facing the center
                foreach (Pawn p in participants)
                {
                    if (p.Position.DistanceTo(ApparelSwapHelper.ApparelGatherSpot) < 4.5f)
                    {
                        if (p.CurJobDef != JobDefOf.Wait_MaintainPosture && p.CurJobDef != JobDefOf.Goto)
                        {
                            Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                            waitJob.expiryInterval = 200;
                            p.jobs.TryTakeOrderedJob(waitJob, JobTag.Misc, false);
                        }
                        if (p.CurJobDef != JobDefOf.Goto)
                        {
                            FaceSpot(p, ApparelSwapHelper.ApparelGatherSpot);
                        }
                    }
                }

                if (ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.Gathering)
                {
                    bool allArrived = participants.Count > 0 && participants.All(p =>
                        p.Position.DistanceTo(ApparelSwapHelper.ApparelGatherSpot) <= 3.5f
                        && p.CurJobDef != JobDefOf.Goto);

                    if ((allArrived && now >= ApparelSwapHelper.ApparelReorgMinGatherTick) || now >= ApparelSwapHelper.ApparelReorgNextTick)
                    {
                        ApparelSwapHelper.CurrentApparelReorgPhase = ApparelSwapHelper.ApparelReorgPhase.Discussing;
                        ApparelSwapHelper.ApparelDiscussStep = 0;
                        ApparelSwapHelper.ApparelReorgNextTick = now + 30;
                        Messages.Message("Colonists are comparing outfits...", MessageTypeDefOf.NeutralEvent, false);
                    }
                }
                else if (ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.Discussing)
                {
                    if (now >= ApparelSwapHelper.ApparelReorgNextTick)
                    {
                        if (ApparelSwapHelper.ApparelDiscussStep < participants.Count)
                        {
                            Pawn speaker = participants[ApparelSwapHelper.ApparelDiscussStep];
                            string[] lines = { "Comparing outfits...", "Checking my gear...", "How's my armor?", "Anyone want to trade?" };
                            MoteMaker.ThrowText(speaker.DrawPos, speaker.Map, lines[ApparelSwapHelper.ApparelDiscussStep % lines.Length], Color.white);
                            TalkAnimState.CurrentSpeaker = speaker;
                            TalkAnimState.AnimateUntilTick = now + 50;
                            ApparelSwapHelper.ApparelDiscussStep++;
                            ApparelSwapHelper.ApparelReorgNextTick = now + 60;
                        }
                        else
                        {
                            ApparelSwapHelper.CompleteReorganizeApparel(map);
                            ApparelSwapHelper.CancelApparelReorg();
                            ApparelSwapHelper.ApparelReorgCooldownUntilTick = now + 600;
                            foreach (var p in map.mapPawns.FreeColonistsSpawned)
                            {
                                ExecutePatch.ClearActivePlayerOrders(p, "reorganize_apparel", "reorg apparel", "reorg clothes", "reorg outfit", "swap_apparel");
                            }
                        }
                    }
                }
            }

            // --- Weapon Reorg ---
            if (WeaponHelper.PendingReorgMap != null)
            {
                Map map = WeaponHelper.PendingReorgMap;
                var participants = map.mapPawns.FreeColonistsSpawned
                    .Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent))
                    .ToList();
                
                // Re-assert Wait and Face for everyone participating once they reach the circle
                foreach (Pawn p in participants)
                {
                    if (p.Position.DistanceTo(WeaponHelper.ReorgGatherSpot) < 3.2f)
                    {
                        FaceSpot(p, WeaponHelper.ReorgGatherSpot);
                        if (p.CurJobDef != JobDefOf.Wait_MaintainPosture && p.CurJobDef != JobDefOf.Goto)
                        {
                            Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                            waitJob.expiryInterval = 200;
                            p.jobs.TryTakeOrderedJob(waitJob, JobTag.Misc, false);
                        }
                    }
                }

                bool allArrived = participants.Count > 0 && participants.All(p =>
                    p.Position.DistanceTo(WeaponHelper.ReorgGatherSpot) <= 3.5f
                    && p.CurJobDef != JobDefOf.Goto);

                if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Gathering)
                {
                    if ((allArrived && now >= WeaponHelper.ReorgMinGatherTick) || now >= WeaponHelper.PendingReorgTick)
                    {
                        if (WeaponHelper.ReorgDropDelayTick < 0)
                        {
                            WeaponHelper.ReorgDropDelayTick = now + 60; // Brief pause so everyone stops together before dropping
                        }
                    }
                }

                bool readyToAdvance = WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Gathering
                    ? (WeaponHelper.ReorgDropDelayTick > 0 && now >= WeaponHelper.ReorgDropDelayTick)
                    : (now >= WeaponHelper.PendingReorgTick);

                if (readyToAdvance)
                {
                    if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Gathering)
                    {
                        foreach (Pawn p in map.mapPawns.FreeColonistsSpawned.Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent)))
                        {
                            ThingWithComps held = p.equipment?.Primary;
                            if (held != null) p.equipment.TryDropEquipment(held, out _, WeaponHelper.ReorgGatherSpot, false);
                        }
                        WeaponHelper.PrepareReorgDiscussion(map);
                        WeaponHelper.IsBufferingAI = true;
                        WeaponHelper.CurrentReorgPhase = WeaponHelper.ReorgPhase.Discussing;
                        
                        foreach (var d in WeaponHelper.PendingDecisions)
                        {
                            if (d.Pawn == null || d.Weapon == null) continue;
                            var shoot = d.Pawn.skills?.GetSkill(SkillDefOf.Shooting);
                            var melee = d.Pawn.skills?.GetSkill(SkillDefOf.Melee);
                            string skillInfo = $"Shooting {shoot?.Level ?? 0} ({shoot?.passion}), Melee {melee?.Level ?? 0} ({melee?.passion})";
                            WeaponHelper.TriggerRimTalkSpeech(d.Pawn, null, $"[WEAPON MEETING] My skills: {skillInfo}. I'll take the {d.Weapon.LabelShort}.");
                        }
                        WeaponHelper.NextAnnounceTick = now + 120;
                        WeaponHelper.PendingReorgTick = now + 120 + (WeaponHelper.PendingDecisions.Count * 180);
                    }
                    else if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Discussing)
                    {
                        if (!WeaponHelper.PendingDecisions.Any(d => !d.Announced))
                        {
                            Pawn lead = WeaponHelper.PendingDecisions.FirstOrDefault(d => d.Pawn != null && d.Pawn.Spawned)?.Pawn;
                            if (lead != null)
                            {
                                string[] agreeLines =
                                {
                                    "Everyone good with that? Let's gear up!",
                                    "Agreed? Grab your weapons!",
                                    "Sound fair? Let's get armed.",
                                    "All set on this? Time to equip."
                                };
                                WeaponHelper.ShowInstantBubble(lead, null, agreeLines[Rand.Range(0, agreeLines.Length)]);
                            }
                            WeaponHelper.CompleteReorganize(map);
                            WeaponHelper.CancelActiveReorg();
                            WeaponHelper.ReorgCooldownUntilTick = now + 600;
                            foreach (var p in map.mapPawns.FreeColonistsSpawned)
                            {
                                ExecutePatch.ClearActivePlayerOrders(p, "reorganize_weapons", "reorg weapon", "swap_weapon");
                            }
                        }
                        else
                        {
                            WeaponHelper.PendingReorgTick = now + 180;
                        }
                    }
                }

                // Announce discussion lines
                if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Discussing && now >= WeaponHelper.NextAnnounceTick)
                {
                    var dec = WeaponHelper.PendingDecisions.FirstOrDefault(d => !d.Announced);
                    if (dec != null)
                    {
                        dec.Announced = true;
                        WeaponHelper.NextAnnounceTick = now + 180;
                        if (dec.Pawn != null && dec.Pawn.Spawned)
                        {
                            string line = !string.IsNullOrEmpty(dec.StoredSpeech) ? dec.StoredSpeech : $"I'll grab the {dec.Weapon?.LabelShort}.";
                            WeaponHelper.ShowInstantBubble(dec.Pawn, null, line);
                            TalkAnimState.CurrentSpeaker = dec.Pawn;
                            TalkAnimState.AnimateUntilTick = now + 150;
                        }
                    }
                }
            }

            // --- Pending 1v1 Weapon Swaps ---
            for (int i = WeaponHelper.PendingSwaps.Count - 1; i >= 0; i--)
            {
                var swap = WeaponHelper.PendingSwaps[i];
                if (swap.A == null || swap.B == null || swap.A.Dead || swap.B.Dead || !swap.A.Spawned || !swap.B.Spawned || now > swap.ExpireTick)
                {
                    // Release player orders for both pawns, even though the swap never completed
                    ExecutePatch.ClearActivePlayerOrders(swap.A, "swap_weapon", "swap weapon");
                    ExecutePatch.ClearActivePlayerOrders(swap.B, "swap_weapon", "swap weapon");
                    WeaponHelper.PendingSwaps.RemoveAt(i);
                    continue;
                }
				
                if (!swap.HasStartedMoving)
                {
                    if (now < swap.StartMoveTick) continue;
                    swap.HasStartedMoving = true;
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, swap.B);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                    swap.A.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);
                }

                if (swap.A.Position.DistanceTo(swap.B.Position) <= 2.0f)
                {
                    HoldAndFacePair(swap.A, swap.B, 120);
                    string[] prompts = { "Let's swap weapons.", "Trade weapons?", "Switch weapons?" };
                    string[] agrees = { "Sure.", "Okay.", "Deal.", "Let's trade." };
                    if (!RunBackToBackDialog(swap.A, swap.B, ref swap.DiscussStep, ref swap.DiscussUntilTick, now, prompts, agrees))
                        continue;

                    WeaponHelper.CompleteSwap(swap.A, swap.B);
                    ExecutePatch.ClearActivePlayerOrders(swap.A, "swap_weapon", "swap weapon");
                    ExecutePatch.ClearActivePlayerOrders(swap.B, "swap_weapon", "swap weapon");
                    WeaponHelper.PendingSwaps.RemoveAt(i);
                }
            }

            // --- Pending 1v1 Apparel Swaps ---
            for (int i = ApparelSwapHelper.PendingApparelSwaps.Count - 1; i >= 0; i--)
            {
                var swap = ApparelSwapHelper.PendingApparelSwaps[i];
                if (swap.A == null || swap.B == null || swap.A.Dead || swap.B.Dead || !swap.A.Spawned || !swap.B.Spawned || now > swap.ExpireTick)
                {
                    // Release player orders for both pawns, even though the swap never completed
                    ExecutePatch.ClearActivePlayerOrders(swap.A, "swap_apparel", "swap apparel", "swap clothes", "swap outfit");
                    ExecutePatch.ClearActivePlayerOrders(swap.B, "swap_apparel", "swap apparel", "swap clothes", "swap outfit");
                    ApparelSwapHelper.PendingApparelSwaps.RemoveAt(i);
                    continue;
                }

                if (!swap.HasStartedMoving)
                {
                    if (now < swap.StartMoveTick) continue;
                    swap.HasStartedMoving = true;
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, swap.B);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                    swap.A.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);
                }

                if (swap.A.Position.DistanceTo(swap.B.Position) <= 2.0f)
                {
                    HoldAndFacePair(swap.A, swap.B, 120);
                    string[] prompts = { "Let's swap clothes.", "Trade outfits?", "Want to switch clothes?", "Swap clothes with me?" };
                    string[] agrees = { "Okay.", "Sure.", "Deal.", "Sounds good." };
                    if (!RunBackToBackDialog(swap.A, swap.B, ref swap.DiscussStep, ref swap.DiscussUntilTick, now, prompts, agrees))
                        continue;

                    ApparelSwapHelper.CompleteApparelSwap(swap.A, swap.B, swap.ApparelAList, swap.ApparelBList);
                    ExecutePatch.ClearActivePlayerOrders(swap.A, "swap_apparel", "swap apparel");
                    ExecutePatch.ClearActivePlayerOrders(swap.B, "swap_apparel", "swap apparel");
                    ApparelSwapHelper.PendingApparelSwaps.RemoveAt(i);
                }
            }

            // --- Pending 1v1 Item Swaps ---
            for (int i = ItemSwapHelper.PendingItemSwaps.Count - 1; i >= 0; i--)
            {
                var swap = ItemSwapHelper.PendingItemSwaps[i];
                if (swap.A == null || swap.B == null || swap.A.Dead || swap.B.Dead || !swap.A.Spawned || !swap.B.Spawned || now > swap.ExpireTick
                    || !ExecutePatch.CanPawnSwapNow(swap.A, out _) || !ExecutePatch.CanPawnSwapNow(swap.B, out _))
				{
                    // Tell the player the swap was dropped, instead of failing silently
                    Messages.Message("An item swap was cancelled because it could not be completed.", MessageTypeDefOf.RejectInput, false);
                    // Release player orders for both pawns, even though the swap never completed
                    ExecutePatch.ClearActivePlayerOrders(swap.A, "swap_item", "swap item", "give item");
					ExecutePatch.ClearActivePlayerOrders(swap.B, "swap_item", "swap item", "give item");
                    ItemSwapHelper.PendingItemSwaps.RemoveAt(i);
                    continue;
                }

                if (!swap.HasStartedMoving)
                {
                    if (now < swap.StartMoveTick) continue;
                    swap.HasStartedMoving = true;
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, swap.B);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                    swap.A.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);
                }

                if (swap.A.Position.DistanceTo(swap.B.Position) <= 2.0f)
                {
                    HoldAndFacePair(swap.A, swap.B, 120);
                    string[] prompts = { "Let's trade items.", "Swap items?", "Want to trade?" };
                    string[] agrees = { "Okay.", "Sure.", "Deal." };
                    if (!RunBackToBackDialog(swap.A, swap.B, ref swap.DiscussStep, ref swap.DiscussUntilTick, now, prompts, agrees))
                        continue;

                    ItemSwapHelper.CompleteItemSwap(swap.A, swap.B, swap.ItemKeywordA, swap.ItemKeywordB);
                    ExecutePatch.ClearActivePlayerOrders(swap.A, "swap_item", "swap item", "give item");
                    ExecutePatch.ClearActivePlayerOrders(swap.B, "swap_item", "swap item", "give item");
                    ItemSwapHelper.PendingItemSwaps.RemoveAt(i);
                }
            }
        }

        private static bool RunBackToBackDialog(Pawn a, Pawn b, ref int step, ref int untilTick, int now, string[] prompts, string[] replies)
        {
            if (step == 0)
            {
                step = 1;
                untilTick = now + 50;
                MoteMaker.ThrowText(a.DrawPos, a.Map, prompts[Rand.Range(0, prompts.Length)], Color.white);
                TalkAnimState.CurrentSpeaker = a;
                TalkAnimState.AnimateUntilTick = now + 45;
                return false;
            }
            if (now < untilTick) return false;

            if (step == 1)
            {
                step = 2;
                untilTick = now + 50;
                MoteMaker.ThrowText(b.DrawPos, b.Map, replies[Rand.Range(0, replies.Length)], Color.white);
                TalkAnimState.CurrentSpeaker = b;
                TalkAnimState.AnimateUntilTick = now + 45;
                return false;
            }
            return true;
        }

        private static void HoldAndFacePair(Pawn a, Pawn b, int waitTicks)
        {
            if (a.CurJobDef != JobDefOf.Wait_MaintainPosture)
            {
                Job waitA = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                waitA.expiryInterval = waitTicks;
                a.jobs.TryTakeOrderedJob(waitA, JobTag.Misc, false);
            }
            if (b.CurJobDef != JobDefOf.Wait_MaintainPosture)
            {
                Job waitB = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                waitB.expiryInterval = waitTicks;
                b.jobs.TryTakeOrderedJob(waitB, JobTag.Misc, false);
            }
            a.rotationTracker.FaceTarget(b);
            b.rotationTracker.FaceTarget(a);
        }
		
        private static void FaceSpot(Pawn p, IntVec3 spot)
        {
            if (p?.rotationTracker == null || !spot.IsValid) return;
            p.rotationTracker.FaceCell(spot);
        }

    }

    [HarmonyPatch(typeof(JobDriver), nameof(JobDriver.GetReport))]
    public static class SwapJobReportPatch
    {
        static void Postfix(JobDriver __instance, ref string __result)
        {
            Pawn pawn = __instance?.pawn;
            if (pawn == null) return;
            if (WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None) __result = "Reorganizing weapons.";
            if (ApparelSwapHelper.CurrentApparelReorgPhase != ApparelSwapHelper.ApparelReorgPhase.None) __result = "Reorganizing apparel.";
        }
    }

    [HarmonyPatch(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.TryDropEquipment))]
    public static class DropWeaponUnforbidPatch
    {
        static void Prefix(Pawn_EquipmentTracker __instance, ref bool forbid)
        {
            if (__instance?.pawn?.IsColonist == true) forbid = false;
        }
    }

    public static class TalkAnimState
    {
        public static Pawn CurrentSpeaker = null;
        public static int AnimateUntilTick = -1;
    }

    [HarmonyPatch(typeof(Pawn), nameof(Pawn.DrawPos), MethodType.Getter)]
    public static class TalkBounceDrawPatch
    {
        static void Postfix(Pawn __instance, ref Vector3 __result)
        {
            if (TalkAnimState.CurrentSpeaker != __instance || Find.TickManager.TicksGame > TalkAnimState.AnimateUntilTick) return;
            __result.z += Mathf.Abs(Mathf.Sin(Time.realtimeSinceStartup * 10f)) * 0.08f;
        }
    }
}
