using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimTalkSwapSwipe
{
    public static class ApparelSwapHelper
    {
        private const float SwapRange = 2.2f; // Closer for apparel
        private const int SwapDiscussTicks = 300; 
        private const int SwapTimeoutTicks = 3500;

        public class PendingApparelSwap
        {
            public Pawn A;
            public Pawn B;
            public Apparel ApparelA;
            public Apparel ApparelB;
            public int StartMoveTick;
            public int DiscussUntilTick = -1;
            public int ExpireTick;
            public bool HasStartedMoving;
        }

        public static readonly List<PendingApparelSwap> PendingApparelSwaps = new List<PendingApparelSwap>();

        // Scores an apparel item: protection is always top priority, season adds a secondary bonus.
        public static float ScoreApparel(Pawn pawn, Apparel apparel)
        {
            if (pawn == null || apparel == null) return 0f;

            int shoot = pawn.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0;
            int melee = pawn.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0;
            bool isBrawler = pawn.story?.traits?.HasTrait(TraitDefOf.Brawler) == true;
            bool preferMelee = isBrawler || (melee > shoot);

            float sharp = apparel.GetStatValue(StatDefOf.ArmorRating_Sharp);
            float blunt = apparel.GetStatValue(StatDefOf.ArmorRating_Blunt);
            float armorScore = (sharp * 100f) + (blunt * 80f);

            // Melee/Brawler pawns value raw protection much more heavily
            float protectionWeight = preferMelee ? 1.5f : 1.0f;
            float score = armorScore * protectionWeight;

            // Secondary seasonal bonus (kept smaller than armor so protective gear always wins)
            if (pawn.Map != null)
            {
                Season season = GenLocalDate.Season(pawn.Map);
                if (season == Season.Winter || season == Season.PermanentWinter)
                {
                    float coldIns = Math.Abs(apparel.GetStatValue(StatDefOf.Insulation_Cold));
                    score += coldIns * 1.2f;
                }
                else if (season == Season.Summer || season == Season.PermanentSummer)
                {
                    float heatIns = apparel.GetStatValue(StatDefOf.Insulation_Heat);
                    score += heatIns * 1.2f;
                }
            }

            // Heavily penalize tainted apparel (worn by corpse) unless we only want raw armor
            if (apparel.WornByCorpse)
                score -= 150f; // Increased penalty

            // Slight penalty for tattered/low-durability clothing (< 50% HP)
            if (apparel.def.useHitPoints && apparel.MaxHitPoints > 0)
            {
                float hpRatio = (float)apparel.HitPoints / apparel.MaxHitPoints;
                if (hpRatio < 0.5f)
                    score *= (0.6f + 0.4f * hpRatio);
            }

            return score;
        }

        // Finds the best mutually compatible apparel pair to swap between two colonists
        public static bool FindBestSwapPair(Pawn a, Pawn b, out Apparel bestA, out Apparel bestB)
        {
            bestA = null;
            bestB = null;
            if (a?.apparel == null || b?.apparel == null) return false;

            float bestGain = 2f; // Minimum gain

            foreach (Apparel itemA in a.apparel.WornApparel)
            {
                if (a.apparel.IsLocked(itemA)) continue;

                foreach (Apparel itemB in b.apparel.WornApparel)
                {
                    if (b.apparel.IsLocked(itemB)) continue;

                    // Must occupy the same layer and cover overlapping body parts to avoid slot conflicts
                    if (!SharesSameSlot(itemA, itemB)) continue;

                    float currentTotal = ScoreApparel(a, itemA) + ScoreApparel(b, itemB);
                    float swappedTotal = ScoreApparel(a, itemB) + ScoreApparel(b, itemA);
                    float gain = swappedTotal - currentTotal;

                    if (gain > bestGain)
                    {
                        bestGain = gain;
                        bestA = itemA;
                        bestB = itemB;
                    }
                }
            }

            return bestA != null && bestB != null;
        }

        private static bool SharesSameSlot(Apparel a, Apparel b)
        {
            if (a.def?.apparel == null || b.def?.apparel == null) return false;
            
            // Check if they share ANY layers AND ANY body part groups
            bool sameLayer = a.def.apparel.layers.Any(l => b.def.apparel.layers.Contains(l));
            bool sameGroup = a.def.apparel.bodyPartGroups.Any(g => b.def.apparel.bodyPartGroups.Contains(g));
            
            return sameLayer && sameGroup;
        }

        public static void RequestSwapApparel(Pawn a, Pawn b, bool force = false)
        {
            if (a == null || b == null || a == b || a.apparel == null || b.apparel == null)
                return;

            Apparel appA = null;
            Apparel appB = null;

            bool foundBest = FindBestSwapPair(a, b, out appA, out appB);

            // Force swap: bypass score check and pick any matching unlocked slot pair
            if (!foundBest && force)
            {
                foreach (Apparel wa in a.apparel.WornApparel)
                {
                    if (a.apparel.IsLocked(wa)) continue;
                    Apparel wb = b.apparel.WornApparel.FirstOrDefault(w => !b.apparel.IsLocked(w) && SharesSameSlot(wa, w));
                    if (wb != null)
                    {
                        appA = wa;
                        appB = wb;
                        break;
                    }
                }
            }

            if (appA == null || appB == null)
            {
                return;
            }

            int now = Find.TickManager.TicksGame;
            PendingApparelSwaps.RemoveAll(s => s.A == a && s.B == b);
            PendingApparelSwaps.Add(new PendingApparelSwap
            {
                A = a,
                B = b,
                ApparelA = appA,
                ApparelB = appB,
                StartMoveTick = now + 60,
                ExpireTick = now + SwapTimeoutTicks,
                HasStartedMoving = false
            });

            string msg = $"{a.LabelShort} wants to swap {appA.LabelShort} with {b.LabelShort}'s {appB.LabelShort}.";
            Messages.Message(msg, a, MessageTypeDefOf.NeutralEvent, false);
            Log.Message($"[RimTalk Swap & Swipe] {msg}");
        }

        // Direct wear swap: transfers apparel directly without dropping to the floor or undressing
        public static void CompleteApparelSwap(Pawn a, Pawn b, Apparel appA, Apparel appB)
        {
            if (a?.apparel == null || b?.apparel == null || appA == null || appB == null)
                return;
            if (!a.apparel.WornApparel.Contains(appA) || !b.apparel.WornApparel.Contains(appB))
                return;

            a.apparel.Remove(appA);
            b.apparel.Remove(appB);

            a.apparel.Wear(appB, dropReplacedApparel: false, locked: false);
            b.apparel.Wear(appA, dropReplacedApparel: false, locked: false);

            string msg = $"{a.LabelShort} swapped apparel with {b.LabelShort} ({appA.LabelShort} <-> {appB.LabelShort}).";
            Messages.Message(msg, a, MessageTypeDefOf.NeutralEvent, false);
            Log.Message($"[RimTalk Swap & Swipe] {msg}");
        }
		
        public static string GetPersonalityApparelReply(Pawn p, string newItem)
        {
            if (p.story?.traits?.HasTrait(TraitDefOf.Kind) == true)
                return Rand.Bool ? $"Thanks! This {newItem} feels really comfy." : $"Appreciate the trade—hope mine fits you well too!";
            if (p.story?.traits?.HasTrait(TraitDefOf.Abrasive) == true)
                return Rand.Bool ? $"Fine, I'll take the {newItem}. Better than freezing." : $"Whatever. Just don't rip mine.";
            if (p.story?.traits?.HasTrait(TraitDefOf.Brawler) == true)
                return Rand.Bool ? $"Nice, this {newItem} won't slow me down in a fight." : $"Solid gear. Ready to scrap.";

            string[] neutral = {
                $"Thanks! This {newItem} fits great.",
                $"Good swap, much better for this weather.",
                $"Appreciate it—feels way better now.",
                $"Fair trade. Let's get back to work."
            };
            return neutral[Rand.Range(0, neutral.Length)];
        }

        // State for apparel gathering & discussion
        public enum ApparelReorgPhase { None, Gathering, Discussing }
        public static ApparelReorgPhase CurrentApparelReorgPhase = ApparelReorgPhase.None;
        public static Map PendingApparelReorgMap = null;
        public static IntVec3 ApparelGatherSpot = IntVec3.Invalid;
        public static int ApparelReorgMinGatherTick = -1;
        public static int ApparelReorgNextTick = -1;
        public static int ApparelReorgCooldownUntilTick = -1;

        public static void CancelApparelReorg()
        {
            CurrentApparelReorgPhase = ApparelReorgPhase.None;
            PendingApparelReorgMap = null;
            ApparelGatherSpot = IntVec3.Invalid;
            ApparelReorgMinGatherTick = -1;
            ApparelReorgNextTick = -1;
        }

        // Command-only colony-wide apparel reorganization: gathers colonists in a circle first
        public static void ReorganizeColonyApparel(Map map)
        {
            if (map == null) return;
            if (CurrentApparelReorgPhase != ApparelReorgPhase.None) CancelApparelReorg();

            var colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Dead && !p.Downed && p.apparel != null)
                .ToList();

            if (colonists.Count < 2)
            {
                Messages.Message("Not enough colonists to reorganize apparel.", MessageTypeDefOf.RejectInput, false);
                return;
            }

            // Pick a central open cell to gather
            IntVec3 center = new IntVec3(
                (int)colonists.Average(p => p.Position.x),
                colonists[0].Position.y,
                (int)colonists.Average(p => p.Position.z)
            );
            ApparelGatherSpot = CellFinder.StandableCellNear(center, map, 10f, c => c.Walkable(map) && (c.GetRoom(map)?.CellCount ?? 0) > 20);
            if (!ApparelGatherSpot.IsValid) ApparelGatherSpot = center;

            float radius = Mathf.Clamp(colonists.Count * 0.45f, 1.4f, 2.2f);
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn p = colonists[i];
                float angle = (i / (float)colonists.Count) * Mathf.PI * 2f;
                IntVec3 offset = new IntVec3(Mathf.RoundToInt(Mathf.Cos(angle) * radius), 0, Mathf.RoundToInt(Mathf.Sin(angle) * radius));
                IntVec3 targetCell = CellFinder.StandableCellNear(ApparelGatherSpot + offset, map, 1f);
                if (!targetCell.IsValid) targetCell = ApparelGatherSpot;

                p.jobs.StopAll();
                Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, targetCell);
                gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                gotoJob.playerForced = true;
                p.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);

                Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                waitJob.expiryInterval = 2000;
                waitJob.playerForced = true;
                p.jobs.jobQueue.EnqueueLast(waitJob, JobTag.Misc);
            }

            PendingApparelReorgMap = map;
            CurrentApparelReorgPhase = ApparelReorgPhase.Gathering;
            int now = Find.TickManager.TicksGame;
            ApparelReorgMinGatherTick = now + 120;
            ApparelReorgNextTick = now + 1800;

            Messages.Message("Colonists are gathering to compare and reorganize apparel...", MessageTypeDefOf.NeutralEvent, false);
            Log.Message("[RimTalk Swap & Swipe] Started apparel reorganization gathering.");
        }

        // Runs after colonists gather: evaluates pairs and swaps directly without undressing
        public static void CompleteReorganizeApparel(Map map)
        {
            if (map == null) return;

            var colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Dead && !p.Downed && p.apparel != null)
                .ToList();

            int totalSwaps = 0;
            // Iterate multiple times to find best overall distribution
            bool changed = true;
            int passes = 0;
            while (changed && passes < 3)
            {
                changed = false;
                passes++;
                for (int i = 0; i < colonists.Count; i++)
                {
                    for (int j = i + 1; j < colonists.Count; j++)
                    {
                        Pawn a = colonists[i];
                        Pawn b = colonists[j];
                        if (FindBestSwapPair(a, b, out Apparel appA, out Apparel appB))
                        {
                            CompleteApparelSwap(a, b, appA, appB);
                            changed = true;
                            totalSwaps++;
                        }
                    }
                }
            }

            string summary = totalSwaps > 0
                ? $"Colonists reorganized apparel ({totalSwaps} swap(s) completed directly)."
                : "Colonists checked their outfits—current apparel already fits best.";
            Messages.Message(summary, MessageTypeDefOf.NeutralEvent, false);
            Log.Message($"[RimTalk Swap & Swipe] {summary}");
            
            ApparelReorgCooldownUntilTick = Find.TickManager.TicksGame + 1200;
        }
    }
}
