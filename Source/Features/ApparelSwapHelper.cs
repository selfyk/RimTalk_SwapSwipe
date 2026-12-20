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
        private const float SwapRange = 4.5f;
        private const int SwapDiscussTicks = 300; // ~5s brief discussion before walking over
        private const int SwapTimeoutTicks = 2500;

        public class PendingApparelSwap
        {
            public Pawn A;
            public Pawn B;
            public Apparel ApparelA;
            public Apparel ApparelB;
            public int StartMoveTick;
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
                score -= 60f;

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

            float bestGain = 0f;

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
            bool sameLayer = a.def.apparel.layers.Intersect(b.def.apparel.layers).Any();
            bool sameGroup = a.def.apparel.bodyPartGroups.Intersect(b.def.apparel.bodyPartGroups).Any();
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
            Messages.Message($"{a.LabelShort} swapped apparel with {b.LabelShort} ({appA.LabelShort} <-> {appB.LabelShort}).", a, MessageTypeDefOf.NeutralEvent, false);

            // Instant personality-aware reply (zero API delay)
            string replyLine = GetPersonalityApparelReply(b, appA.LabelShort);
            WeaponHelper.ShowInstantBubble(b, a, replyLine);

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
                StartMoveTick = now + SwapDiscussTicks,
                ExpireTick = now + SwapTimeoutTicks + SwapDiscussTicks,
                HasStartedMoving = false
            });

            // Briefly pause both pawns so they stop working while discussing/swapping
            foreach (Pawn p in new[] { a, b })
            {
                Job waitJob = JobMaker.MakeJob(JobDefOf.Wait_MaintainPosture);
                waitJob.expiryInterval = SwapDiscussTicks + 60;
                p.jobs.TryTakeOrderedJob(waitJob, JobTag.Misc, false);
            }

            // Trigger brief in-character bubble before walking over to swap
            string line = $"Hey {b.LabelShort}, your {appB.LabelShort} suits my role better. Want to trade for my {appA.LabelShort}?";
            WeaponHelper.ShowInstantBubble(a, b, line);

            string msg = $"{a.LabelShort} wants to swap {appA.LabelShort} with {b.LabelShort}'s {appB.LabelShort} (discussing first...).";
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
		
        private static string GetPersonalityApparelReply(Pawn p, string newItem)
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

        // Autonomous upgrade: finds a clean, strictly better apparel item on the map/storage to replace tainted or weak gear
        public static void EquipBetterApparelFromMap(Pawn pawn)
        {
            if (pawn == null || pawn.Dead || pawn.Downed || !pawn.Spawned || pawn.apparel == null)
                return;

            var groundApparel = pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.Apparel)
                .OfType<Apparel>()
                .Where(a => !a.IsForbidden(pawn)
                    && !a.WornByCorpse
                    && pawn.CanReserve(a)
                    && pawn.CanReach(a, PathEndMode.OnCell, Danger.Deadly))
                .ToList();

            if (groundApparel.Count == 0) return;

            Apparel bestPick = null;
            float bestGain = 10f; // Minimum score gain threshold to prevent pointless wardrobe churning

            foreach (Apparel candidate in groundApparel)
            {
                float candidateScore = ScoreApparel(pawn, candidate);

                // Find currently worn apparel occupying the same slot/layer (if any)
                Apparel current = pawn.apparel.WornApparel.FirstOrDefault(w => SharesSameSlot(w, candidate));
                if (current != null && pawn.apparel.IsLocked(current)) continue;

                float currentScore = current != null ? ScoreApparel(pawn, current) : 0f;
                float gain = candidateScore - currentScore;

                if (gain > bestGain)
                {
                    bestGain = gain;
                    bestPick = candidate;
                }
            }

            if (bestPick == null) return;

            Job wearJob = JobMaker.MakeJob(JobDefOf.Wear, bestPick);
            if (pawn.jobs.TryTakeOrderedJob(wearJob, JobTag.Misc, false))
            {
                string msg = $"{pawn.LabelShort} is going to wear {bestPick.LabelShort} (better/cleaner gear).";
                Messages.Message(msg, pawn, MessageTypeDefOf.NeutralEvent, false);
                Log.Message($"[RimTalk Swap & Swipe] {msg}");
            }
        }

        // State for apparel gathering & discussion
        public static Map PendingApparelReorgMap = null;
        public static IntVec3 ApparelGatherSpot = IntVec3.Invalid;
        public static int ApparelReorgExecuteTick = -1;

        // Command-only colony-wide apparel reorganization: gathers colonists in a circle first
        public static void ReorganizeColonyApparel(Map map)
        {
            if (map == null) return;

            var colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Dead && !p.Downed && p.apparel != null)
                .ToList();

            if (colonists.Count < 2)
            {
                Messages.Message("Not enough colonists to reorganize apparel.", MessageTypeDefOf.RejectInput, false);
                return;
            }

            // Pick a central open cell to gather
            IntVec3 center = colonists[0].Position;
            ApparelGatherSpot = CellFinder.StandableCellNear(center, map, 4f);
            if (!ApparelGatherSpot.IsValid) ApparelGatherSpot = center;

            // Send everyone to stand in a small circle around the spot
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn p = colonists[i];
                if (p.CurJobDef == JobDefOf.LayDown) p.jobs.EndCurrentJob(JobCondition.InterruptForced);

                float angle = (i / (float)colonists.Count) * Mathf.PI * 2f;
                IntVec3 offset = new IntVec3(Mathf.RoundToInt(Mathf.Cos(angle) * 2f), 0, Mathf.RoundToInt(Mathf.Sin(angle) * 2f));
                IntVec3 targetCell = CellFinder.StandableCellNear(ApparelGatherSpot + offset, map, 2f);
                if (!targetCell.IsValid) targetCell = ApparelGatherSpot;

                Job gotoJob = JobMaker.MakeJob(JobDefOf.Goto, targetCell);
                gotoJob.locomotionUrgency = LocomotionUrgency.Jog;
                p.jobs.TryTakeOrderedJob(gotoJob, JobTag.Misc, false);
            }

            PendingApparelReorgMap = map;
            ApparelReorgExecuteTick = Find.TickManager.TicksGame + 240; // ~4s to walk & gather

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

            int swapCount = 0;
            for (int i = 0; i < colonists.Count; i++)
            {
                for (int j = i + 1; j < colonists.Count; j++)
                {
                    Pawn a = colonists[i];
                    Pawn b = colonists[j];
                    a.rotationTracker.FaceCell(ApparelGatherSpot);
                    b.rotationTracker.FaceCell(ApparelGatherSpot);

                    if (FindBestSwapPair(a, b, out Apparel appA, out Apparel appB))
                    {
                        string line = $"Hey {b.LabelShort}, let's trade my {appA.LabelShort} for your {appB.LabelShort}—better fit for our roles.";
                        WeaponHelper.ShowInstantBubble(a, b, line);
                        CompleteApparelSwap(a, b, appA, appB);
                        swapCount++;
                    }
                }
            }

            string summary = swapCount > 0
                ? $"Colonists reorganized apparel ({swapCount} swap(s) completed without undressing)."
                : "Colonists checked their outfits—current apparel already fits best.";
            Messages.Message(summary, MessageTypeDefOf.NeutralEvent, false);
            Log.Message($"[RimTalk Swap & Swipe] {summary}");
        }
    }
}
