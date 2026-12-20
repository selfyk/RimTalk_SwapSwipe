using System;
using System.Linq;
using System.Reflection;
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
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.Memory.AI.ActionExecutor:Execute");
        }

        static bool Prefix(string intentName, Pawn speaker, Pawn listener)
        {
            if (string.Equals(intentName, "reorganize_weapons", StringComparison.OrdinalIgnoreCase) && speaker?.Map != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                WeaponHelper.CancelActiveReorg(); // Override any stuck/old reorg immediately
                WeaponHelper.ReorganizeColonyWeapons(speaker.Map);
                return false;
            }

            if (string.Equals(intentName, "drop_weapon", StringComparison.OrdinalIgnoreCase)
                && WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None)
            {
                return false; // Block individual drops during group gathering
            }

            if (string.Equals(intentName, "equip_weapon", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                if (WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None
                    || Find.TickManager.TicksGame < WeaponHelper.ReorgCooldownUntilTick)
                    return false;

                if (WeaponHelper.PendingSwaps.Exists(s => s.A == speaker))
                    return false;

                WeaponHelper.ExecuteEquipWeapon(speaker);
                return false;
            }

            if (string.Equals(intentName, "swap_item", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                Pawn target = listener ?? speaker.Map?.mapPawns.FreeColonistsSpawned
                    .Where(p => p != speaker && !p.Dead && !p.Downed)
                    .OrderBy(p => p.Position.DistanceTo(speaker.Position))
                    .FirstOrDefault();
                if (target != null) ItemSwapHelper.RequestSwapItems(speaker, target);
                return false;
            }

            if (string.Equals(intentName, "swap_apparel", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                Pawn target = listener ?? speaker.Map?.mapPawns.FreeColonistsSpawned
                    .Where(p => p != speaker && !p.Dead && !p.Downed)
                    .OrderBy(p => p.Position.DistanceTo(speaker.Position))
                    .FirstOrDefault();
                if (target != null) ApparelSwapHelper.RequestSwapApparel(speaker, target, force: true);
                return false;
            }

            if (string.Equals(intentName, "reorganize_apparel", StringComparison.OrdinalIgnoreCase) && speaker?.Map != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                WeaponHelper.CancelActiveReorg(); // Override any ongoing weapon reorg
                ApparelSwapHelper.ReorganizeColonyApparel(speaker.Map);
                return false;
            }

            return true;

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

        static void Postfix(Pawn pawn, string __result)
        {
            if (!EquipWeaponSettings.enableEquipWeapon) return;
            if (pawn == null || string.IsNullOrEmpty(__result)) return;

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

            if (Find.TickManager.TicksGame < WeaponHelper.ReorgCooldownUntilTick)
                return;

            string text = __result.ToLowerInvariant();

            // 1a. Check if dialogue mentions apparel first so it won't be hijacked by weapon reorg
            bool mentionsWeapon = text.Contains("weapon") || text.Contains("gun") || text.Contains("rifle")
                || text.Contains("revolver") || text.Contains("knife") || text.Contains("sword") || text.Contains("blade");
            bool mentionsApparel = text.Contains("outfit") || text.Contains("armor") || text.Contains("apparel")
                || text.Contains("clothes") || text.Contains("clothing") || text.Contains("jacket") || text.Contains("parka")
                || text.Contains("shirt") || text.Contains("pants") || text.Contains("helmet") || text.Contains("hat")
                || text.Contains("vest") || text.Contains("duster") || text.Contains("coat")
                || (text.Contains("gear") && !mentionsWeapon);

            // 1b. Check command-only colony-wide apparel reorganization
            bool wantsGroupApparel = mentionsApparel && (text.Contains("everyone") || text.Contains("all of you")
                || text.Contains("gather") || text.Contains("compare") || text.Contains("sort out") || text.Contains("reorganize"));
            if (wantsGroupApparel && pawn.Map != null)
            {
                ApparelSwapHelper.ReorganizeColonyApparel(pawn.Map);
                return;
            }

            // 1c. Check group weapon reorganization triggers (command-only, skip if about apparel)
            bool wantsGroupDrop = !mentionsApparel && (text.Contains("everyone") || text.Contains("all of you") || text.Contains("sort them out")
                || text.Contains("get our gear") || text.Contains("gather") || text.Contains("one spot") || text.Contains("circle")
                || text.Contains("drop your weapons") || text.Contains("drop all") || text.Contains("reorganize")
                || text.Contains("sets it down") || text.Contains("drop my rifle")
                || text.Contains("drop my revolver") || text.Contains("see what fits")
                || text.Contains("places weapon") || text.Contains("beside the others")
                || text.Contains("meet up") || text.Contains("head over") || text.Contains("see what we got")
                || text.Contains("reorganize our weapons"));

            if (wantsGroupDrop && pawn.Map != null)
            {
                WeaponHelper.PendingSwaps.Clear();
                WeaponHelper.ReorganizeColonyWeapons(pawn.Map);
                return;
            }

            if (WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None
                || Find.TickManager.TicksGame < WeaponHelper.ReorgCooldownUntilTick)
                return;

            bool hasOtherAction = __result.IndexOf("<action>", StringComparison.OrdinalIgnoreCase) >= 0
                && __result.IndexOf("equip_weapon", StringComparison.OrdinalIgnoreCase) < 0;
            if (hasOtherAction) return;

            // 1d. Check fallback 1v1 apparel & item swaps
            bool wantsSwapVerb = text.Contains("swap") || text.Contains("switch") || text.Contains("trade");
            if (mentionsApparel && wantsSwapVerb && pawn.Map != null)
			{
                Pawn targetPawn = pawn.Map.mapPawns.FreeColonistsSpawned.FirstOrDefault(
                    p => p != pawn && text.Contains(p.LabelShort.ToLowerInvariant()));
                if (targetPawn != null)
                {
                    ApparelSwapHelper.RequestSwapApparel(pawn, targetPawn);
                    return;
                }
            }

            // 1d. Check fallback instant inventory item swap
            bool mentionsItem = text.Contains("inventory") || text.Contains("carrying") || text.Contains("item");
            if (mentionsItem && wantsSwapVerb && pawn.Map != null)
            {
                Pawn targetPawn = pawn.Map.mapPawns.FreeColonistsSpawned.FirstOrDefault(
                    p => p != pawn && text.Contains(p.LabelShort.ToLowerInvariant()));
                if (targetPawn != null)
                {
                    ItemSwapHelper.RequestSwapItems(pawn, targetPawn);
                    return;
                }
            }

            // 2. Check 1v1 weapon swap triggers
            bool wantsTrade = (text.Contains("switch") || text.Contains("swap") || text.Contains("trade")
                || ((text.Contains("take") || text.Contains("grab") || text.Contains("borrow") || text.Contains("use")) && text.Contains("'s")))
                && !wantsGroupDrop;
            if (wantsTrade && pawn.Map != null
                && WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.None
                && Find.TickManager.TicksGame >= WeaponHelper.ReorgCooldownUntilTick)
            {
                Pawn targetPawn = pawn.Map.mapPawns.FreeColonistsSpawned.FirstOrDefault(
                    p => p != pawn && text.Contains(p.LabelShort.ToLowerInvariant())
                );

                // Fallback: pick nearest alive colonist when dialogue says nearest/closest/someone
                if (targetPawn == null && (text.Contains("nearest") || text.Contains("closest") || text.Contains("someone")))
                {
                    targetPawn = pawn.Map.mapPawns.FreeColonistsSpawned
                        .Where(p => p != pawn && !p.Dead && !p.Downed)
                        .OrderBy(p => p.Position.DistanceTo(pawn.Position))
                        .FirstOrDefault();
                }

                if (targetPawn != null)
                {
                    WeaponHelper.SwapWeapons(pawn, targetPawn);
                    return;
                }
            }

            if (__result.IndexOf("<action>", StringComparison.OrdinalIgnoreCase) >= 0) return;

            // 3. Check casual weapon drop triggers (skip if part of a group reorganization)
            bool wantsDrop = !wantsGroupDrop && !text.Contains("see who's got")
                && (text.Contains("drop my") || text.Contains("drop mine") || text.Contains("drop our")
                || (text.Contains("put my") && text.Contains("down"))
                || text.Contains("drop your weapon"));
            if (wantsDrop && pawn.equipment?.Primary != null)

            {
                pawn.equipment.TryDropEquipment(pawn.equipment.Primary, out _, pawn.Position, false);
                Messages.Message($"{pawn.LabelShort} dropped their weapon.", pawn, MessageTypeDefOf.NeutralEvent, false);
                Log.Message($"[RimTalk Swap & Swipe] Fallback drop triggered for {pawn.LabelShort}.");
                return;
            }

            // Skip give/hand-over dialogue so RimTalk handles it normally
            string[] giveKeywords = { "give", "hand ", "hands ", "handing", "have it", "for you" };
            if (Array.Exists(giveKeywords, g => text.Contains(g))) return;

            // 4. Check ground weapon equip triggers
            string[] verbs = { "grab", "get", "equip", "arm myself", "pick up", "fetch", "switch", "swap" };
            string[] genericWeapons = { "weapon", "gun", "melee", "firearm" };
            string[] specificWeapons = { "knife", "rifle", "revolver", "pistol", "shotgun", "bow", "sword", "club", "spear", "mace", "gladius", "autopistol" };

            bool hasVerb = Array.Exists(verbs, v => text.Contains(v));
            string matchedWeapon = Array.Find(specificWeapons, w => text.Contains(w));
            bool hasGeneric = Array.Exists(genericWeapons, g => text.Contains(g));

            if (WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None) return;

            if (hasVerb && (matchedWeapon != null || hasGeneric))
            {
                Log.Message($"[RimTalk Swap & Swipe] Auto-triggered for {pawn.LabelShort} (target: {matchedWeapon ?? "nearest"})!");
                if (text.Contains("grab my ") || text.Contains("drop the ")) return;
                WeaponHelper.ExecuteEquipWeapon(pawn, matchedWeapon);
            }
        }
    }

    // Injects our custom action definitions into the AI system prompt
    [HarmonyPatch]
    public static class BuildProtocolTextPatch
    {
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.Memory.AI.SmartPreInjector:BuildProtocolText");
        }

        static void Postfix(ref string __result)
        {
            if (string.IsNullOrEmpty(__result) || !EquipWeaponSettings.enableEquipWeapon)
                return;

            if (__result.IndexOf("equip_weapon", StringComparison.OrdinalIgnoreCase) >= 0)
                return;

            string anchor = "drop_weapon = drops the weapon they are holding;";
            string injection = "swap_item = ONLY for carried inventory items like meals/medicine/wood (NEVER for clothes/armor/vest/shirt/pants); swap_apparel = MANDATORY for worn clothes, armor, vest, shirt, pants, or outfits (swaps directly without undressing); reorganize_apparel = MANDATORY when the player tells everyone/all colonists to gather and compare/sort out outfits, armor, or seasonal clothes (swaps directly without dropping); equip_weapon = picks up and equips the best reachable weapon based on skills (or a specific named weapon); when taking or swapping another colonist's weapon, always ask them briefly first in dialogue before taking it; reorganize_weapons = MANDATORY when the player tells everyone/all colonists to gather, drop weapons together, discuss who gets what, or reassign weapons (do NOT use drop_weapon for group reorganization). During weapon reorganization, speak naturally in-character based on your personality, traits, and combat experience (no raw stat numbers), briefly state what weapon you want, and confirm agreement before equipping; " + anchor;

            if (__result != null && !__result.Contains("swap_apparel"))
            {
                __result += " " + injection;
                Messages.Message("RimTalk Swap & Swipe: Protocol synced to RimTalk!", MessageTypeDefOf.PositiveEvent, false);
            }
        }
    }

    // Central tick watcher (runs twice per second) for reorg phases and all pending swaps
    [HarmonyPatch(typeof(TickManager), nameof(TickManager.DoSingleTick))]
    public static class PendingSwapTickPatch
    {
        static void Postfix()
        {
            int now = Find.TickManager.TicksGame;
            if (now % 30 != 0) return;

            // --- Group apparel reorganization timer ---
            if (ApparelSwapHelper.PendingApparelReorgMap != null && now >= ApparelSwapHelper.ApparelReorgExecuteTick)
            {
                Map appMap = ApparelSwapHelper.PendingApparelReorgMap;
                ApparelSwapHelper.PendingApparelReorgMap = null;
                ApparelSwapHelper.ApparelReorgExecuteTick = -1;
                ApparelSwapHelper.CompleteReorganizeApparel(appMap);
                ApparelSwapHelper.ApparelGatherSpot = IntVec3.Invalid;
            }

            // --- Group weapon reorganization state machine ---
            if (WeaponHelper.PendingReorgMap != null && now >= WeaponHelper.PendingReorgTick)
            {
                Map map = WeaponHelper.PendingReorgMap;

                if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Gathering)
                {
                    var colonists = map.mapPawns.FreeColonistsSpawned
                        .Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent))
                        .ToList();

                    foreach (Pawn p in colonists)
                    {
                        ThingWithComps held = p.equipment?.Primary;
                        IntVec3 dropCell = CellFinder.StandableCellNear(WeaponHelper.ReorgGatherSpot, map, 1.5f);
                        if (!dropCell.IsValid) dropCell = WeaponHelper.ReorgGatherSpot;
                        if (held != null && p.equipment.TryDropEquipment(held, out ThingWithComps dropped, dropCell, false))
                        {
                            dropped?.SetForbidden(true, false);
                        }
                        // Immediately face the dropped weapon pile instead of turning their backs
                        p.rotationTracker.FaceCell(WeaponHelper.ReorgGatherSpot);
                    }

                    WeaponHelper.PrepareReorgDiscussion(map);
                    WeaponHelper.IsBufferingAI = true;
                    WeaponHelper.CurrentReorgPhase = WeaponHelper.ReorgPhase.Discussing;

                    foreach (var d in WeaponHelper.PendingDecisions)
                    {
                        if (d.Pawn == null || !d.Pawn.Spawned || d.Weapon == null) continue;
                        Pawn listener = map.mapPawns.FreeColonistsSpawned
                            .FirstOrDefault(p => p != d.Pawn && !p.Dead && !p.Downed);
                        string aiPrompt = $"[WEAPON MEETING ONLY - NO SWAP/TRADE/OFF-TOPIC] State ONLY your {d.Weapon.LabelShort} pick in 1 short sentence, no <action> tags: {d.Speech}";
                        WeaponHelper.TriggerRimTalkSpeech(d.Pawn, listener, aiPrompt);
                    }

                    WeaponHelper.NextAnnounceTick = now + 360;
                    WeaponHelper.PendingReorgTick = now + 360 + (WeaponHelper.PendingDecisions.Count * WeaponHelper.ReorgTurnGapTicks) + WeaponHelper.ReorgFinalBufferTicks;
                    Messages.Message("Weapons dropped. Colonists are thinking of what to say...", MessageTypeDefOf.NeutralEvent, false);
                }
                else
                {
                    if (WeaponHelper.PendingDecisions.Count > 0)
                    {
                        WeaponHelper.PendingReorgTick = now + WeaponHelper.ReorgTurnGapTicks;
                    }
                    else
                    {
                        WeaponHelper.PendingReorgMap = null;
                        WeaponHelper.CurrentReorgPhase = WeaponHelper.ReorgPhase.None;
                        WeaponHelper.ReorgGatherSpot = IntVec3.Invalid;
                        WeaponHelper.PendingReorgTick = -1;
                        WeaponHelper.ReorgCooldownUntilTick = now + 900;
                        WeaponHelper.PendingSwaps.Clear();
                        TalkAnimState.CurrentSpeaker = null;
                        TalkAnimState.AnimateUntilTick = -1;
                        WeaponHelper.CompleteReorganize(map);
                    }
                }
            }

            // Play back buffered discussion lines turn-by-turn
            if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Discussing
                && WeaponHelper.PendingDecisions.Count > 0
                && now >= WeaponHelper.NextAnnounceTick)
            {
                var decision = WeaponHelper.PendingDecisions[0];
                WeaponHelper.PendingDecisions.RemoveAt(0);
                WeaponHelper.NextAnnounceTick = now + WeaponHelper.ReorgTurnGapTicks;
                WeaponHelper.PendingReorgTick = now + WeaponHelper.ReorgFinalBufferTicks;

                if (decision.Pawn != null && decision.Pawn.Spawned)
                {
                    decision.Pawn.rotationTracker.FaceCell(WeaponHelper.ReorgGatherSpot);

                    Pawn listener = decision.Pawn.Map.mapPawns.FreeColonistsSpawned
                        .FirstOrDefault(p => p != decision.Pawn && !p.Dead && !p.Downed);

                    WeaponHelper.IsBufferingAI = false;
                    string weaponNote = decision.Weapon != null ? $" [{decision.Weapon.LabelShort}]" : "";
                    string finalLine = !string.IsNullOrEmpty(decision.Speech)
                        ? decision.Speech
                        : decision.StoredSpeech;
                    if (decision.Weapon != null && !finalLine.Contains(decision.Weapon.LabelShort))
                        finalLine = $"{finalLine}{weaponNote}";

                    TalkAnimState.CurrentSpeaker = decision.Pawn;
                    TalkAnimState.AnimateUntilTick = now + WeaponHelper.ReorgTurnGapTicks;

                    WeaponHelper.ShowInstantBubble(decision.Pawn, listener, finalLine);
                }
            }

            // --- Pending 1v1 weapon swaps ---
            for (int i = WeaponHelper.PendingSwaps.Count - 1; i >= 0; i--)
            {
                var swap = WeaponHelper.PendingSwaps[i];

                if (swap.A == null || swap.B == null || swap.A.Dead || swap.B.Dead ||
                    swap.A.Downed || swap.B.Downed || !swap.A.Spawned || !swap.B.Spawned ||
                    swap.A.Map != swap.B.Map || now > swap.ExpireTick)
                {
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

                if (swap.A.Position.DistanceTo(swap.B.Position) <= 2.2f)
                {
                    swap.A.rotationTracker.FaceTarget(swap.B);
                    swap.B.rotationTracker.FaceTarget(swap.A);

                    // Cancel sleep/rest before starting face-to-face discussion
                    if (swap.DiscussUntilTick < 0)
                    {
                        swap.DiscussUntilTick = now + 75; // ~1.25s snappy pause
                        // Ask receiver to respond before swapping
                        WeaponHelper.TriggerRimTalkSpeech(swap.B, swap.A,
                            $"[WEAPON SWAP REPLY] {swap.A.LabelShort} wants to swap weapons with you. Agree briefly in 1 short sentence, no <action> tags.");
							
                        foreach (Pawn p in new[] { swap.A, swap.B })
                        {
                            Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                            waitJob.expiryInterval = 150;
                            p.jobs.TryTakeOrderedJob(waitJob, JobTag.Misc, false);
                        }
                        continue;
                    }

                    if (now < swap.DiscussUntilTick) continue;

                    WeaponHelper.CompleteSwap(swap.A, swap.B);
                    WeaponHelper.PendingSwaps.RemoveAt(i);
                }
            }

            // --- Pending instant inventory item swaps ---
            for (int i = ItemSwapHelper.PendingItemSwaps.Count - 1; i >= 0; i--)
            {
                var itemSwap = ItemSwapHelper.PendingItemSwaps[i];
                if (itemSwap.A == null || itemSwap.B == null || itemSwap.A.Dead || itemSwap.B.Dead ||
                    itemSwap.A.Downed || itemSwap.B.Downed || !itemSwap.A.Spawned || !itemSwap.B.Spawned ||
                    itemSwap.A.Map != itemSwap.B.Map || now > itemSwap.ExpireTick)
                {
                    ItemSwapHelper.PendingItemSwaps.RemoveAt(i);
                    continue;
                }

                if (!itemSwap.HasStartedMoving)
                {
                    itemSwap.HasStartedMoving = true;
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, itemSwap.B);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                    itemSwap.A.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);
                }

                if (itemSwap.A.Position.DistanceTo(itemSwap.B.Position) <= 2.2f)
                {
                    itemSwap.A.rotationTracker.FaceTarget(itemSwap.B);
                    itemSwap.B.rotationTracker.FaceTarget(itemSwap.A);
                    ItemSwapHelper.CompleteItemSwap(itemSwap.A, itemSwap.B, itemSwap.ItemKeywordA, itemSwap.ItemKeywordB);
                    ItemSwapHelper.PendingItemSwaps.RemoveAt(i);
                }
            }

            // --- Pending apparel swaps (with brief discussion delay) ---
            for (int i = ApparelSwapHelper.PendingApparelSwaps.Count - 1; i >= 0; i--)
            {
                var appSwap = ApparelSwapHelper.PendingApparelSwaps[i];
                if (appSwap.A == null || appSwap.B == null || appSwap.A.Dead || appSwap.B.Dead ||
                    appSwap.A.Downed || appSwap.B.Downed || !appSwap.A.Spawned || !appSwap.B.Spawned ||
                    appSwap.A.Map != appSwap.B.Map || now > appSwap.ExpireTick)
                {
                    ApparelSwapHelper.PendingApparelSwaps.RemoveAt(i);
                    continue;
                }

                if (!appSwap.HasStartedMoving)
                {
                    if (now < appSwap.StartMoveTick) continue;

                    appSwap.HasStartedMoving = true;
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, appSwap.B);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                    appSwap.A.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);
                }

                if (appSwap.A.Position.DistanceTo(appSwap.B.Position) <= 4.5f)
                {
                    ApparelSwapHelper.CompleteApparelSwap(appSwap.A, appSwap.B, appSwap.ApparelA, appSwap.ApparelB);
                    ApparelSwapHelper.PendingApparelSwaps.RemoveAt(i);
                }
            }
        }
    }

    // Overrides bio/job status text while a pawn is gathering or swapping weapons
    [HarmonyPatch(typeof(JobDriver), nameof(JobDriver.GetReport))]
    public static class SwapJobReportPatch
    {
        static void Postfix(JobDriver __instance, ref string __result)
        {
            Pawn pawn = __instance?.pawn;
            if (pawn == null) return;

            if (ApparelSwapHelper.PendingApparelReorgMap != null
                && pawn.Map == ApparelSwapHelper.PendingApparelReorgMap
                && pawn.IsColonist && !pawn.Dead && !pawn.Downed)
            {
                __result = "Gathering to reorganize apparel.";
                return;
            }

            if (WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None
                && pawn.Map == WeaponHelper.PendingReorgMap
                && pawn.IsColonist && !pawn.Dead && !pawn.Downed
                && !pawn.WorkTagIsDisabled(WorkTags.Violent))
            {
                __result = WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Gathering
                    ? "Gathering to reorganize weapons."
                    : "Discussing weapon choices.";
                return;
            }

            var wSwap = WeaponHelper.PendingSwaps.FirstOrDefault(s => s.A == pawn);
            if (wSwap?.B != null)
            {
                __result = $"Swapping weapons with {wSwap.B.LabelShort}.";
                return;
            }

            var iSwap = ItemSwapHelper.PendingItemSwaps.FirstOrDefault(s => s.A == pawn);
            if (iSwap?.B != null)
            {
                __result = $"Swapping items with {iSwap.B.LabelShort}.";
                return;
            }

            var aSwap = ApparelSwapHelper.PendingApparelSwaps.FirstOrDefault(s => s.A == pawn);
            if (aSwap?.B != null)
            {
                __result = $"Swapping apparel with {aSwap.B.LabelShort}.";
            }
        }
    }

    // Keeps dropped colonist weapons un-forbidden (no red X) while the pawn is alive
    [HarmonyPatch(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.TryDropEquipment))]
    public static class DropWeaponUnforbidPatch
    {
        static void Prefix(Pawn_EquipmentTracker __instance, ref bool forbid)
        {
            Pawn pawn = __instance?.pawn;
            if (pawn != null && !pawn.Dead && pawn.IsColonist)
            {
                forbid = false;
            }
        }
    }

    // Tracks which colonist is currently speaking during group discussions
    public static class TalkAnimState
    {
        public static Pawn CurrentSpeaker = null;
        public static int AnimateUntilTick = -1;
    }

    // Adds a subtle talking bounce/sway to the active speaker's DrawPos
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.DrawPos), MethodType.Getter)]
    public static class TalkBounceDrawPatch
    {
        static void Postfix(Pawn __instance, ref Vector3 __result)
        {
            if (TalkAnimState.CurrentSpeaker != __instance) return;
            if (Find.TickManager.TicksGame > TalkAnimState.AnimateUntilTick) return;

            float t = Time.realtimeSinceStartup * 10f;
            float bobY = Mathf.Abs(Mathf.Sin(t)) * 0.08f;
            float swayX = Mathf.Sin(t * 0.5f) * 0.03f;
            __result.z += bobY;
            __result.x += swayX;
        }
    }

    // Dev helper: auto-loads Simulation-01 (or latest save) once on main menu startup
    [HarmonyPatch(typeof(Root_Entry), nameof(Root_Entry.Update))]
    public static class AutoLoadSavePatch
    {
        private static bool hasAutoLoaded = false;

        static void Postfix()
        {
            if (hasAutoLoaded) return;
            hasAutoLoaded = true;

            string target = "Simulation-01";
            if (!SaveGameFilesUtility.SavedGameNamedExists(target))
            {
                var latest = GenFilePaths.AllSavedGameFiles.FirstOrDefault();
                if (latest == null) return;
                target = System.IO.Path.GetFileNameWithoutExtension(latest.Name);
            }

            LongEventHandler.QueueLongEvent(() =>
            {
                GameDataSaveLoader.LoadGame(target);
            }, "LoadingLongEvent", false, null);
            Log.Message($"[RimTalk Swap & Swipe] Auto-loading {target}...");
        }
    }
}
