using System;
using System.Linq;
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
        static MethodBase TargetMethod()
        {
            return AccessTools.Method("RimTalkExpandActions.Memory.AI.ActionExecutor:Execute");
        }

        static bool Prefix(string intentName, Pawn speaker, Pawn listener)
        {
            if (string.Equals(intentName, "reorganize_weapons", StringComparison.OrdinalIgnoreCase) && speaker?.Map != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                WeaponHelper.CancelActiveReorg();
                WeaponHelper.ReorganizeColonyWeapons(speaker.Map);
                return false;
            }

            if (string.Equals(intentName, "drop_weapon", StringComparison.OrdinalIgnoreCase)
                && (WeaponHelper.CurrentReorgPhase != WeaponHelper.ReorgPhase.None
                    || WeaponHelper.PendingSwaps.Exists(s => s.A == speaker || s.B == speaker)))
            {
                return false; // Block individual drops during group gathering or 1v1 swap
            }

            if (string.Equals(intentName, "swap_weapon", StringComparison.OrdinalIgnoreCase) && speaker != null)
            {
                if (!EquipWeaponSettings.enableEquipWeapon) return false;
                Pawn target = listener ?? speaker.Map?.mapPawns.FreeColonistsSpawned
                    .Where(p => p != speaker && !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent))
                    .OrderBy(p => p.Position.DistanceTo(speaker.Position))
                    .FirstOrDefault();
                if (target != null) WeaponHelper.SwapWeapons(speaker, target);
                return false;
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

            if (Find.TickManager.TicksGame < WeaponHelper.ReorgCooldownUntilTick 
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

            bool wantsSwapVerb = text.Contains("swap") || text.Contains("switch") || text.Contains("trade") || text.Contains("exchange");
            
            // Check for specific colonist names (prioritizes 1v1)
            Pawn namedTarget = pawn.Map?.mapPawns.FreeColonistsSpawned.FirstOrDefault(
                p => p != pawn && text.Contains(p.LabelShort.ToLowerInvariant()));

            // 1b. Apparel Reorg (only if NO named target)
            if (mentionsApparel && namedTarget == null && (text.Contains("everyone") || text.Contains("all of you") || text.Contains("gather") || text.Contains("reorganize")))
            {
                if (ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.None)
                {
                    ApparelSwapHelper.ReorganizeColonyApparel(pawn.Map);
                }
                return;
            }

            // 1c. Weapon Reorg (only if NO named target)
            if (mentionsWeapon && namedTarget == null && (text.Contains("everyone") || text.Contains("all of you") || text.Contains("gather") || text.Contains("reorganize")))
            {
                if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.None)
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
                && __result.IndexOf("equip_weapon", StringComparison.OrdinalIgnoreCase) < 0;
            if (hasOtherAction) return;

            // 1d. 1v1 Apparel Swap
            if (mentionsApparel && wantsSwapVerb && namedTarget != null)
            {
                ApparelSwapHelper.RequestSwapApparel(pawn, namedTarget, force: true);
                return;
            }

            // 1e. 1v1 Item Swap
            if (mentionsItem && wantsSwapVerb && namedTarget != null)
            {
                ItemSwapHelper.RequestSwapItems(pawn, namedTarget);
                return;
            }

            // 2. 1v1 Weapon Swap
            bool wantsWeaponTrade = (mentionsWeapon && (wantsSwapVerb || text.Contains("take") || text.Contains("grab") || text.Contains("use")));
            if (wantsWeaponTrade && namedTarget != null)
            {
                WeaponHelper.ExecuteEquipWeapon(pawn, null, namedTarget);
                return;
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
            string injection = "swap_item = ONLY for inventory items; swap_apparel = swaps worn clothes/armor directly without undressing; reorganize_apparel = telling EVERYONE to gather and compare outfits; swap_weapon = swaps held weapons directly between two colonists; equip_weapon = picks up best reachable weapon; reorganize_weapons = telling EVERYONE to gather and drop weapons for redistribution; " + anchor;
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

            // --- Apparel Reorg ---
            if (ApparelSwapHelper.PendingApparelReorgMap != null)
            {
                Map map = ApparelSwapHelper.PendingApparelReorgMap;
                if (ApparelSwapHelper.CurrentApparelReorgPhase == ApparelSwapHelper.ApparelReorgPhase.Gathering)
                {
                    var participants = map.mapPawns.FreeColonistsSpawned
                        .Where(p => !p.Dead && !p.Downed && p.apparel != null)
                        .ToList();

                    bool allArrived = participants.Count > 0 && participants.All(p => p.Position.DistanceTo(ApparelSwapHelper.ApparelGatherSpot) < 5f);

                    foreach (Pawn p in participants)
                    {
                        if (p.Position.DistanceTo(ApparelSwapHelper.ApparelGatherSpot) < 4f)
                        {
                            p.rotationTracker.FaceCell(ApparelSwapHelper.ApparelGatherSpot);
                        }
                    }

                    if ((allArrived && now >= ApparelSwapHelper.ApparelReorgMinGatherTick) || now >= ApparelSwapHelper.ApparelReorgNextTick)
                    {
                        ApparelSwapHelper.CompleteReorganizeApparel(map);
                        ApparelSwapHelper.CancelApparelReorg();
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
                        p.rotationTracker.FaceCell(WeaponHelper.ReorgGatherSpot);
                        if (p.CurJobDef != JobDefOf.Wait_MaintainPosture && p.CurJobDef != JobDefOf.Goto)
                        {
                            Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                            waitJob.expiryInterval = 200;
                            p.jobs.TryTakeOrderedJob(waitJob, JobTag.Misc, false);
                        }
                    }
                }

                bool allArrived = participants.Count > 0 && participants.All(p => p.Position.DistanceTo(WeaponHelper.ReorgGatherSpot) < 5f);
                bool readyToAdvance = WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Gathering
                    ? ((allArrived && now >= WeaponHelper.ReorgMinGatherTick) || now >= WeaponHelper.PendingReorgTick)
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
                            WeaponHelper.TriggerRimTalkSpeech(d.Pawn, null, $"[WEAPON MEETING] I'll take the {d.Weapon.LabelShort}.");
                        }
                        WeaponHelper.NextAnnounceTick = now + 120;
                        WeaponHelper.PendingReorgTick = now + 120 + (WeaponHelper.PendingDecisions.Count * 180);
                    }
                    else if (WeaponHelper.CurrentReorgPhase == WeaponHelper.ReorgPhase.Discussing)
                    {
                        if (!WeaponHelper.PendingDecisions.Any(d => !d.Announced))
                        {
                            WeaponHelper.CompleteReorganize(map);
                            WeaponHelper.CancelActiveReorg();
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

                    if (swap.DiscussUntilTick < 0)
                    {
                        swap.DiscussUntilTick = now + 60;
                        string[] agrees = { "Sure.", "Okay.", "Deal.", "Let's trade." };
                        MoteMaker.ThrowText(swap.B.DrawPos, swap.B.Map, agrees[Rand.Range(0, agrees.Length)], Color.white);
                        TalkAnimState.CurrentSpeaker = swap.B;
                        TalkAnimState.AnimateUntilTick = now + 60;
                        continue;
                    }

                    if (now < swap.DiscussUntilTick) continue;

                    WeaponHelper.CompleteSwap(swap.A, swap.B);
                    WeaponHelper.PendingSwaps.RemoveAt(i);
                }
            }

            // --- Pending 1v1 Apparel Swaps ---
            for (int i = ApparelSwapHelper.PendingApparelSwaps.Count - 1; i >= 0; i--)
            {
                var swap = ApparelSwapHelper.PendingApparelSwaps[i];
                if (swap.A == null || swap.B == null || swap.A.Dead || swap.B.Dead || !swap.A.Spawned || !swap.B.Spawned || now > swap.ExpireTick)
                {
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

                if (swap.A.Position.DistanceTo(swap.B.Position) <= 2.2f)
                {
                    swap.A.rotationTracker.FaceTarget(swap.B);
                    swap.B.rotationTracker.FaceTarget(swap.A);

                    if (swap.DiscussUntilTick < 0)
                    {
                        swap.DiscussUntilTick = now + 60;
                        string reply = ApparelSwapHelper.GetPersonalityApparelReply(swap.B, swap.ApparelA.LabelShort);
                        WeaponHelper.ShowInstantBubble(swap.B, swap.A, reply);
                        TalkAnimState.CurrentSpeaker = swap.B;
                        TalkAnimState.AnimateUntilTick = now + 60;
                        continue;
                    }

                    if (now < swap.DiscussUntilTick) continue;

                    ApparelSwapHelper.CompleteApparelSwap(swap.A, swap.B, swap.ApparelA, swap.ApparelB);
                    ApparelSwapHelper.PendingApparelSwaps.RemoveAt(i);
                }
            }

            // --- Pending 1v1 Item Swaps ---
            for (int i = ItemSwapHelper.PendingItemSwaps.Count - 1; i >= 0; i--)
            {
                var swap = ItemSwapHelper.PendingItemSwaps[i];
                if (swap.A == null || swap.B == null || swap.A.Dead || swap.B.Dead || !swap.A.Spawned || !swap.B.Spawned || now > swap.ExpireTick)
                {
                    ItemSwapHelper.PendingItemSwaps.RemoveAt(i);
                    continue;
                }

                if (!swap.HasStartedMoving)
                {
                    swap.HasStartedMoving = true;
                    Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, swap.B);
                    gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                    swap.A.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);
                }

                if (swap.A.Position.DistanceTo(swap.B.Position) <= 4.5f)
                {
                    ItemSwapHelper.CompleteItemSwap(swap.A, swap.B, swap.ItemKeywordA, swap.ItemKeywordB);
                    ItemSwapHelper.PendingItemSwaps.RemoveAt(i);
                }
            }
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
