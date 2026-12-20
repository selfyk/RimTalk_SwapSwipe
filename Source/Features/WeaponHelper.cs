using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimTalkSwapSwipe
{
    public static class WeaponHelper
    {
        // Picks and equips either a specifically named weapon or the best skill-matched weapon on the map
        public static void ExecuteEquipWeapon(Pawn pawn, string preferredKeyword = null)
        {
            if (pawn.Dead || pawn.Downed || !pawn.Spawned || pawn.WorkTagIsDisabled(WorkTags.Violent))
                return;

            bool IsValidWeapon(Thing t) =>
                !t.IsForbidden(pawn)
                && pawn.CanReserve(t)
                && t.def.IsWeapon
                && !t.def.IsStuff
                && !t.def.IsIngestible
                && t.def != ThingDefOf.WoodLog;

            Thing weapon = null;

            // 1. Try matching a specific weapon name first (e.g., "knife", "rifle", "revolver")
            if (!string.IsNullOrEmpty(preferredKeyword))
            {
                weapon = GenClosest.ClosestThingReachable(
                    pawn.Position,
                    pawn.Map,
                    ThingRequest.ForGroup(ThingRequestGroup.Weapon),
                    PathEndMode.OnCell,
                    TraverseParms.For(pawn),
                    9999f,
                    t => IsValidWeapon(t) && t.LabelShort.IndexOf(preferredKeyword, StringComparison.OrdinalIgnoreCase) >= 0
                );
            }

            // 2. Smart choice: prefer Ranged/Melee based on skill & Brawler trait
            if (weapon == null)
            {
                int shootSkill = pawn.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0;
                int meleeSkill = pawn.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0;
                bool isBrawler = pawn.story?.traits?.HasTrait(TraitDefOf.Brawler) == true;
                bool preferMelee = isBrawler || (meleeSkill > shootSkill);

                var allWeapons = pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon)
                    .Where(t => IsValidWeapon(t) && pawn.CanReach(t, PathEndMode.OnCell, Danger.Deadly))
                    .ToList();

                weapon = allWeapons
                    .Where(t => preferMelee ? t.def.IsMeleeWeapon : t.def.IsRangedWeapon)
                    .OrderByDescending(t => t.MarketValue)
                    .FirstOrDefault()
                    ?? allWeapons.OrderByDescending(t => t.MarketValue).FirstOrDefault();

                // Anti-downgrade: skip if pawn already holds a strictly better weapon
                ThingWithComps held = pawn.equipment?.Primary;
                if (weapon != null && held != null && weapon.MarketValue <= held.MarketValue)
                {
                    string keepMsg = $"{pawn.LabelShort} kept {held.LabelShort} (already better than available weapons).";
                    Messages.Message(keepMsg, pawn, MessageTypeDefOf.NeutralEvent, false);
                    Log.Message($"[RimTalk Swap & Swipe] {keepMsg}");
                    return;
                }
            }

            if (weapon != null)
            {
                ThingWithComps current = pawn.equipment?.Primary;
                bool isSwitching = current != null;

                if (current == weapon) return;

                Job job = JobMaker.MakeJob(JobDefOf.Equip, weapon);
                bool started = pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc, false);

                if (started)
                {
                    string actionMsg = isSwitching
                        ? $"{pawn.LabelShort} is switching from {current.LabelShort} to {weapon.LabelShort}."
                        : $"{pawn.LabelShort} is going to equip {weapon.LabelShort}.";

                    Messages.Message(actionMsg, pawn, MessageTypeDefOf.NeutralEvent, false);
                    Log.Message($"[RimTalk Swap & Swipe] {actionMsg}");
                }
                else
                {
                    string failMsg = $"{pawn.LabelShort} couldn't take the equip job for {weapon.LabelShort}.";
                    Messages.Message(failMsg, pawn, MessageTypeDefOf.RejectInput, false);
                    Log.Warning($"[RimTalk Swap & Swipe] {failMsg}");
                }
            }
            else
            {
                string noneMsg = $"{pawn.LabelShort} could not find any reachable weapon.";
                Messages.Message(noneMsg, pawn, MessageTypeDefOf.RejectInput, false);
                Log.Warning($"[RimTalk Swap & Swipe] {noneMsg}");
            }
        }

        private const float SwapRange = 4.5f;
        private const int SwapTimeoutTicks = 2500;
        private const int SwapDiscussTicks = 120; // ~2s quick pause so urgent weapon swaps stay snappy

        public class PendingSwap
        {
            public Pawn A;
            public Pawn B;
            public int StartMoveTick;
            public int ExpireTick;
            public bool HasStartedMoving;
            public int DiscussUntilTick = -1; // Set once they meet face-to-face
        }

        public static readonly List<PendingSwap> PendingSwaps = new List<PendingSwap>();

        // Queues a 1v1 weapon swap with a brief discussion delay if far apart
        public static void SwapWeapons(Pawn a, Pawn b)
        {
            if (CurrentReorgPhase != ReorgPhase.None || Find.TickManager.TicksGame < ReorgCooldownUntilTick) return;
            if (a == null || b == null || a.Dead || b.Dead || a.Downed || b.Downed || !a.Spawned || !b.Spawned)
                return;

            ThingWithComps wA = a.equipment?.Primary;
            ThingWithComps wB = b.equipment?.Primary;

            if (wA == null && wB == null)
            {
                Messages.Message($"{a.LabelShort} and {b.LabelShort} have no weapons to swap.", a, MessageTypeDefOf.RejectInput, false);
                return;
            }

            if (a.Position.DistanceTo(b.Position) > SwapRange)
            {
                int now = Find.TickManager.TicksGame;
                PendingSwaps.RemoveAll(s => s.A == a && s.B == b);
                PendingSwaps.Add(new PendingSwap
                {
                    A = a,
                    B = b,
                    StartMoveTick = now,
                    ExpireTick = now + SwapTimeoutTicks,
                    HasStartedMoving = false
                });

                string walkMsg = $"{a.LabelShort} is heading over to swap weapons with {b.LabelShort}.";

				Messages.Message(walkMsg, a, MessageTypeDefOf.NeutralEvent, false);
                Log.Message($"[RimTalk Swap & Swipe] {walkMsg}");
                return;
            }

            CompleteSwap(a, b);
        }

        // Directly exchanges primary weapons between two pawns
        public static void CompleteSwap(Pawn a, Pawn b)
        {
            if (a == null || b == null || a.Dead || b.Dead || a.Downed || b.Downed)
                return;

            ThingWithComps wA = a.equipment?.Primary;
            ThingWithComps wB = b.equipment?.Primary;

            if (wA == null && wB == null) return;

            if (wA != null) a.equipment.Remove(wA);
            if (wB != null) b.equipment.Remove(wB);

            if (wB != null && !a.WorkTagIsDisabled(WorkTags.Violent)) a.equipment.AddEquipment(wB);
            if (wA != null && !b.WorkTagIsDisabled(WorkTags.Violent)) b.equipment.AddEquipment(wA);

            string nameA = wA != null ? wA.LabelShort : "bare hands";
            string nameB = wB != null ? wB.LabelShort : "bare hands";
            string labelA = a.equipment?.Primary?.LabelShort ?? "weapon";
            string labelB = b.equipment?.Primary?.LabelShort ?? "weapon";
            string msg = $"{a.LabelShort} swapped weapons with {b.LabelShort} ({labelB} <-> {labelA}).";
            Messages.Message(msg, a, MessageTypeDefOf.NeutralEvent, false);

            // Instant personality-aware reply (zero API delay)
            string replyLine = GetPersonalitySwapReply(b, labelB);
            ShowInstantBubble(b, a, replyLine);

            Log.Message($"[RimTalk Swap & Swipe] {msg}");
        }
		
        private static string GetPersonalitySwapReply(Pawn p, string newWeapon)
        {
            if (p.story?.traits?.HasTrait(TraitDefOf.Brawler) == true)
                return Rand.Bool ? $"Nice, this {newWeapon} feels right in my hands." : $"Good trade. Time to get up close with this {newWeapon}.";
            if (p.story?.traits?.HasTrait(TraitDefOf.Kind) == true)
                return Rand.Bool ? $"Thanks a lot! I'll take good care of this {newWeapon}." : $"Appreciate it! Stay safe out there.";
            if (p.story?.traits?.HasTrait(TraitDefOf.Abrasive) == true)
                return Rand.Bool ? $"Took you long enough. Hand over that {newWeapon}." : $"Fine, whatever. Better than what I had.";

            string[] neutral = {
                $"Thanks! This {newWeapon} works for me.",
                $"Nice trade, feels balanced.",
                $"Appreciate it—I'll put this {newWeapon} to good use.",
                $"Fair swap. Let's get back to work."
            };
            return neutral[Rand.Range(0, neutral.Length)];
        }

        private static string GetPersonalityPickLine(Pawn p, string weaponLabel, int shoot, int melee, bool preferMelee)
        {
            bool isBrawler = p.story?.traits?.HasTrait(TraitDefOf.Brawler) == true;
            bool isKind = p.story?.traits?.HasTrait(TraitDefOf.Kind) == true;
            bool isAbrasive = p.story?.traits?.HasTrait(TraitDefOf.Abrasive) == true;

            if (isBrawler)
                return Rand.Bool
                    ? $"I'm claiming the {weaponLabel}. Up close and personal is my style."
                    : $"Give me that {weaponLabel}—I'm built for melee (Melee {melee}).";

            if (isAbrasive)
            {
                if (preferMelee)
                    return melee >= 6
                        ? $"Hands off the {weaponLabel}, I'm the best blade here."
                        : $"I'm taking the {weaponLabel}. Better than missing every shot.";
                else
                    return shoot >= 6
                        ? $"The {weaponLabel} is mine—I actually hit what I aim at (Shooting {shoot})."
                        : $"Whatever, I'll take the {weaponLabel}. Just stay out of my line of fire.";
            }

            if (isKind)
            {
                if (preferMelee)
                    return melee >= 6
                        ? $"I'm comfortable up close, so I'll take the {weaponLabel} if everyone's okay with it."
                        : $"I'll try my best with the {weaponLabel} up close—everyone happy with theirs?";
                return shoot >= 6
                    ? $"I've got a steady hand, so I can cover you all with the {weaponLabel}."
                    : $"I'll hang back with the {weaponLabel} and do what I can to help.";
            }

            // Neutral trait, skill-aware
            if (preferMelee)
                return melee >= 6
                    ? $"I'm confident in melee, so the {weaponLabel} suits me best."
                    : $"I'm better up close than shooting—I'll go with the {weaponLabel}.";

            return shoot >= 6
                ? $"I've got a steady aim, so I'll take the {weaponLabel}."
                : $"I'll keep my distance and grab the {weaponLabel}.";
        }

        // --- Group weapon reorganization state ---
        public enum ReorgPhase { None, Gathering, Discussing }
        internal const int ReorgGatherTicks = 420;
        internal const int ReorgDelayTicks = 1200;
        internal const int ReorgTurnGapTicks = 210;
        internal const int ReorgFinalBufferTicks = 240;
        public static Map PendingReorgMap = null;
        public static ReorgPhase CurrentReorgPhase = ReorgPhase.None;
        public static IntVec3 ReorgGatherSpot = IntVec3.Invalid;
        public static int PendingReorgTick = -1;
        public static int NextAnnounceTick = -1;
        public static int ReorgCooldownUntilTick = -1;

        public class ReorgDecision
        {
            public Pawn Pawn;
            public Thing Weapon;
            public string Speech;       // Prompt / fallback line
            public string StoredSpeech; // Real AI reply cached before playback
        }
        public static readonly List<ReorgDecision> PendingDecisions = new List<ReorgDecision>();
        public static bool IsBufferingAI = false;

        // Cancels any active or stuck reorganization so a new command can cleanly override it
        public static void CancelActiveReorg()
        {
            PendingReorgMap = null;
            CurrentReorgPhase = ReorgPhase.None;
            ReorgGatherSpot = IntVec3.Invalid;
            PendingReorgTick = -1;
            NextAnnounceTick = -1;
            ReorgCooldownUntilTick = -1;
            PendingDecisions.Clear();
            IsBufferingAI = false;
            TalkAnimState.CurrentSpeaker = null;
            TalkAnimState.AnimateUntilTick = -1;
        }

        // Gathers all combat-capable colonists into an open circle before dropping weapons
        public static void ReorganizeColonyWeapons(Map map)
        {
            if (map == null) return;
            if (CurrentReorgPhase != ReorgPhase.None)
            {
                CancelActiveReorg(); // Override old reorg cleanly
            }

            var colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent))
                .ToList();

            if (colonists.Count == 0) return;

            IntVec3 center = new IntVec3(
                (int)colonists.Average(p => p.Position.x),
                colonists[0].Position.y,
                (int)colonists.Average(p => p.Position.z)
            );
            ReorgGatherSpot = CellFinder.StandableCellNear(center, map, 12f, c =>
            {
                if (!c.Walkable(map) || c.Fogged(map)) return false;
                Room r = c.GetRoom(map);
                return r != null && (r.PsychologicallyOutdoors || r.CellCount >= 25);
            });
            if (!ReorgGatherSpot.IsValid)
                ReorgGatherSpot = CellFinder.StandableCellNear(center, map, 6f);
            if (!ReorgGatherSpot.IsValid)
                ReorgGatherSpot = colonists[0].Position;

            int count = colonists.Count;
            float radius = Mathf.Clamp(count * 0.45f, 1.4f, 2.2f);
            for (int i = 0; i < count; i++)
            {
                Pawn p = colonists[i];
                float angle = (float)(i * 2.0 * Math.PI / count);
                IntVec3 offset = new IntVec3(
                    Mathf.RoundToInt(Mathf.Cos(angle) * radius),
                    0,
                    Mathf.RoundToInt(Mathf.Sin(angle) * radius)
                );
                IntVec3 spot = CellFinder.StandableCellNear(ReorgGatherSpot + offset, map, 1f,
                    c => c.Walkable(map) && c.GetRoom(map) == ReorgGatherSpot.GetRoom(map));
                if (!spot.IsValid) spot = ReorgGatherSpot;

                p.jobs.StopAll();
                Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, spot);
                gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                gotoJob.playerForced = true;
                p.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);

                Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                waitJob.expiryInterval = ReorgGatherTicks + ReorgDelayTicks + 600;
                waitJob.checkOverrideOnExpire = false;
                waitJob.playerForced = true;
                p.jobs.jobQueue.EnqueueLast(waitJob, JobTag.Misc);
            }

            PendingReorgMap = map;
            CurrentReorgPhase = ReorgPhase.Gathering;
            PendingReorgTick = Find.TickManager.TicksGame + ReorgGatherTicks;

            Messages.Message("Colonists are gathering to drop and discuss weapons...", MessageTypeDefOf.NeutralEvent, false);
            Log.Message("[RimTalk Swap & Swipe] Scheduled gather phase before dropping weapons.");
        }

        // Assigns preferred weapons by combat skill and prepares roll-call + agreement lines
        public static void PrepareReorgDiscussion(Map map)
        {
            PendingDecisions.Clear();
            if (map == null) return;

            var colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent) && p.equipment?.Primary == null)
                .ToList();

            var available = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon)
                .Where(t => t.def.IsWeapon && !t.def.IsStuff && !t.def.IsIngestible && t.def != ThingDefOf.WoodLog)
                .OrderByDescending(t => t.MarketValue)
                .ToList();

            var orderedPawns = colonists
                .OrderByDescending(p =>
                {
                    int shoot = p.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0;
                    int melee = p.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0;
                    bool brawler = p.story?.traits?.HasTrait(TraitDefOf.Brawler) == true;
                    return brawler ? melee + 100 : Math.Max(shoot, melee);
                })
                .ToList();

            var assigned = new HashSet<Thing>();
            foreach (Pawn p in orderedPawns)
            {
                int shoot = p.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0;
                int melee = p.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0;
                bool brawler = p.story?.traits?.HasTrait(TraitDefOf.Brawler) == true;
                bool preferMelee = brawler || (melee > shoot);

                Thing pick = available.FirstOrDefault(w => !assigned.Contains(w) && p.CanReach(w, PathEndMode.OnCell, Danger.Deadly) && (preferMelee ? w.def.IsMeleeWeapon : w.def.IsRangedWeapon))
                    ?? available.FirstOrDefault(w => !assigned.Contains(w) && p.CanReach(w, PathEndMode.OnCell, Danger.Deadly));

                if (pick != null) assigned.Add(pick);

                string pickText = pick != null ? pick.LabelShort : "nothing for now";
                string speech = $"{p.LabelShort}: {GetPersonalityPickLine(p, pickText, shoot, melee, preferMelee)}";

                PendingDecisions.Add(new ReorgDecision { Pawn = p, Weapon = pick, Speech = speech });
			}

            // Leader confirmation + group agreements
            if (orderedPawns.Count >= 2)
            {
                Pawn leader = orderedPawns
                    .OrderByDescending(p => p.skills?.GetSkill(SkillDefOf.Social)?.Level ?? 0)
                    .First();

                PendingDecisions.Add(new ReorgDecision
                {
                    Pawn = leader,
                    Weapon = null,
                    Speech = $"{leader.LabelShort}: Everyone good with this loadout? Agree?"
                });

                string[] agreements = { "Aye!", "Yes, sounds good.", "Agreed.", "Works for me." };
                int idx = 0;
                foreach (Pawn other in orderedPawns.Where(p => p != leader))
                {
                    string reply = agreements[idx % agreements.Length];
                    idx++;
                    PendingDecisions.Add(new ReorgDecision
                    {
                        Pawn = other,
                        Weapon = null,
                        Speech = $"{other.LabelShort}: {reply}"
                    });
                }
            }
        }

        // Sends an Urgent talk request to RimTalk via reflection
        public static void TriggerRimTalkSpeech(Pawn speaker, Pawn listener, string prompt)
        {
            try
            {
                Type talkServiceType = AccessTools.TypeByName("RimTalk.Service.TalkService");
                Type talkRequestType = AccessTools.TypeByName("RimTalk.Data.TalkRequest");
                Type talkTypeEnum = AccessTools.TypeByName("RimTalk.Source.Data.TalkType")
                    ?? AccessTools.TypeByName("RimTalk.Data.TalkType");

                if (talkServiceType == null || talkRequestType == null)
                {
                    Log.Warning("[RimTalk Swap & Swipe] TalkService or TalkRequest type not found.");
                    return;
                }

                object talkTypeVal = talkTypeEnum != null
                    ? Enum.Parse(talkTypeEnum, "Urgent")
                    : null;

                object request = Activator.CreateInstance(
                    talkRequestType,
                    prompt,
                    speaker,
                    listener,
                    talkTypeVal
                );

                var monoField = AccessTools.Field(talkRequestType, "IsMonologue");
                monoField?.SetValue(request, false);

                MethodInfo genMethod = AccessTools.Method(talkServiceType, "GenerateTalk", new[] { talkRequestType });
                genMethod?.Invoke(null, new[] { request });
            }
            catch (Exception ex)
            {
                Log.Warning($"[RimTalk Swap & Swipe] TriggerRimTalkSpeech failed: {ex.Message}");
            }
        }

        // Displays a line in RimTalk's native bubble + chat log (or mote for quick agreements)
        public static void ShowInstantBubble(Pawn speaker, Pawn listener, string text)
        {
            try
            {
                string clean = text;
                string prefix = speaker.LabelShort + ": ";
                if (clean.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    clean = clean.Substring(prefix.Length);

                Type talkServiceType = AccessTools.TypeByName("RimTalk.Service.TalkService");
                Type talkRespType = AccessTools.TypeByName("RimTalk.Data.TalkResponse")
                    ?? AccessTools.TypeByName("RimTalk.Source.Data.TalkResponse");

                if (talkServiceType != null && talkRespType != null)
                {
                    Type talkTypeEnum = AccessTools.TypeByName("RimTalk.Source.Data.TalkType")
                        ?? AccessTools.TypeByName("RimTalk.Data.TalkType");
                    object talkTypeVal = talkTypeEnum != null
                        ? Enum.Parse(talkTypeEnum, "Urgent")
                        : null;

                    object resp = Activator.CreateInstance(talkRespType, talkTypeVal, speaker.LabelShort, clean);

                    if (listener != null)
                        AccessTools.Property(talkRespType, "TargetPawn")?.SetValue(resp, listener);

                    bool isAgreement = clean.EndsWith("Agree?", StringComparison.OrdinalIgnoreCase)
                        || clean.StartsWith("Aye", StringComparison.OrdinalIgnoreCase)
                        || clean.StartsWith("Yes, sounds good", StringComparison.OrdinalIgnoreCase)
                        || clean.StartsWith("Agreed", StringComparison.OrdinalIgnoreCase)
                        || clean.StartsWith("Works for me", StringComparison.OrdinalIgnoreCase);

                    if (isAgreement)
                    {
                        MoteMaker.ThrowText(speaker.DrawPos + new Vector3(0f, 0f, 0.8f), speaker.Map, clean, Color.white, 3.5f);
                        Log.Message($"[RimTalk Swap & Swipe] Mote agreement for {speaker.LabelShort}: {clean}");
                        return;
                    }

                    MethodInfo createMethod = AccessTools.Method(talkServiceType, "CreateInteraction", new[] { typeof(Pawn), talkRespType });
                    if (createMethod != null)
                    {
                        createMethod.Invoke(null, new object[] { speaker, resp });

                        bool loggedToRimTalk = false;
                        try
                        {
                            var listType = typeof(List<>).MakeGenericType(talkRespType);
                            var respList = Activator.CreateInstance(listType);
                            listType.GetMethod("Add")?.Invoke(respList, new[] { resp });

                            Type talkReqType = AccessTools.TypeByName("RimTalk.Data.TalkRequest");
                            object dummyReq = talkReqType != null
                                ? Activator.CreateInstance(talkReqType, clean, speaker, listener, talkTypeVal)
                                : null;

                            MethodInfo histMethod = AccessTools.Method(talkServiceType, "AddResponsesToHistory");
                            if (histMethod != null && dummyReq != null)
                            {
                                histMethod.Invoke(null, new object[] { respList, clean, dummyReq });
                                loggedToRimTalk = true;
                            }
                        }
                        catch (Exception histEx)
                        {
                            Log.Warning($"[RimTalk Swap & Swipe] History log skipped: {histEx.InnerException?.Message ?? histEx.Message}");
                        }

                        if (!loggedToRimTalk)
                        {
                            MoteMaker.ThrowText(speaker.DrawPos + new Vector3(0f, 0f, 0.8f), speaker.Map, clean, Color.white, 3.5f);
                        }

                        Log.Message($"[RimTalk Swap & Swipe] Native RimTalk bubble + log for {speaker.LabelShort}: {clean}");
                        return;
                    }
                }

                var entry = new PlayLogEntry_Interaction(
                    InteractionDefOf.Chitchat, speaker, listener ?? speaker, null);
                Find.PlayLog?.Add(entry);
                Log.Message($"[RimTalk Swap & Swipe] {speaker.LabelShort}: {clean}");
            }
            catch (Exception ex)
            {
                Log.Warning($"[RimTalk Swap & Swipe] ShowInstantBubble failed: {ex.Message}");
            }
        }

        // Unforbids and dispatches equip jobs for every colonist after discussion finishes
        public static void CompleteReorganize(Map map)
        {
            if (map == null) return;

            var colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent) && p.equipment?.Primary == null)
                .ToList();

            if (colonists.Count == 0) return;

            var available = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon)
                .Where(t => t.def.IsWeapon && !t.def.IsStuff && !t.def.IsIngestible && t.def != ThingDefOf.WoodLog)
                .OrderByDescending(t => t.MarketValue)
                .ToList();

            var orderedPawns = colonists
                .OrderByDescending(p =>
                {
                    int shoot = p.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0;
                    int melee = p.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0;
                    bool brawler = p.story?.traits?.HasTrait(TraitDefOf.Brawler) == true;
                    return brawler ? melee + 100 : Math.Max(shoot, melee);
                })
                .ToList();

            var assigned = new HashSet<Thing>();
            foreach (Pawn p in orderedPawns)
            {
                int shoot = p.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0;
                int melee = p.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0;
                bool preferMelee = (p.story?.traits?.HasTrait(TraitDefOf.Brawler) == true) || (melee > shoot);

                Thing pick = available.FirstOrDefault(w => !assigned.Contains(w) && p.CanReach(w, PathEndMode.OnCell, Danger.Deadly) && (preferMelee ? w.def.IsMeleeWeapon : w.def.IsRangedWeapon))
                    ?? available.FirstOrDefault(w => !assigned.Contains(w) && p.CanReach(w, PathEndMode.OnCell, Danger.Deadly));

                if (pick != null)
                {
                    assigned.Add(pick);
                    pick.SetForbidden(false, false);
                    p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Equip, pick), JobTag.Misc, false);
                }
            }

            Messages.Message($"Colonists finished deciding and are equipping their weapons ({orderedPawns.Count}).", MessageTypeDefOf.NeutralEvent, false);
            Log.Message($"[RimTalk Swap & Swipe] Completed delayed reorganization for {orderedPawns.Count} colonists.");
        }
    }
}
