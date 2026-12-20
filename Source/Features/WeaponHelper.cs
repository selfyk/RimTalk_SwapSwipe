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
        // Picks and equips either a specifically named weapon or the best skill-matched weapon on the map.
        // Now supports an optional targetPawn to initiate a 1v1 swap.
        public static void ExecuteEquipWeapon(Pawn pawn, string preferredKeyword = null, Pawn targetPawn = null)
        {
            if (pawn.Dead || pawn.Downed || !pawn.Spawned || pawn.WorkTagIsDisabled(WorkTags.Violent))
                return;

            // If a specific pawn is mentioned, trigger a swap instead of searching the map
            if (targetPawn != null && targetPawn != pawn)
            {
                SwapWeapons(pawn, targetPawn);
                return;
            }

            bool IsValidWeapon(Thing t) =>
                !t.IsForbidden(pawn)
                && pawn.CanReserve(t)
                && t.def.IsWeapon
                && !t.def.IsStuff
                && !t.def.IsIngestible
                && t.def != ThingDefOf.WoodLog;

            Thing weapon = null;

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

                ThingWithComps held = pawn.equipment?.Primary;
                if (weapon != null && held != null && weapon.MarketValue <= held.MarketValue)
                {
                    string keepMsg = $"{pawn.LabelShort} kept {held.LabelShort} (already better than available weapons).";
                    Messages.Message(keepMsg, pawn, MessageTypeDefOf.NeutralEvent, false);
                    return;
                }
            }

            if (weapon != null)
            {
                ThingWithComps current = pawn.equipment?.Primary;
                if (current == weapon) return;

                Job job = JobMaker.MakeJob(JobDefOf.Equip, weapon);
                if (pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc, false))
                {
                    string actionMsg = current != null
                        ? $"{pawn.LabelShort} is switching from {current.LabelShort} to {weapon.LabelShort}."
                        : $"{pawn.LabelShort} is going to equip {weapon.LabelShort}.";
                    Messages.Message(actionMsg, pawn, MessageTypeDefOf.NeutralEvent, false);
                }
            }
        }

        private const float SwapRange = 4.5f;
        private const int SwapTimeoutTicks = 3500;

        public class PendingSwap
        {
            public Pawn A;
            public Pawn B;
            public int StartMoveTick;
            public int ExpireTick;
            public bool HasStartedMoving;
            public int DiscussUntilTick = -1;
            public int DiscussStep;
        }

        public static readonly List<PendingSwap> PendingSwaps = new List<PendingSwap>();

        public static bool SwapWeapons(Pawn a, Pawn b)
        {
            if (CurrentReorgPhase != ReorgPhase.None || Find.TickManager.TicksGame < ReorgCooldownUntilTick) return false;            
			if (a == null || b == null || a.Dead || b.Dead || a.Downed || b.Downed || !a.Spawned || !b.Spawned)
                return false;

            ThingWithComps wA = a.equipment?.Primary;
            ThingWithComps wB = b.equipment?.Primary;

            if (wA == null && wB == null) return false;
			
            int now = Find.TickManager.TicksGame;
            PendingSwaps.RemoveAll(s => (s.A == a && s.B == b) || (s.A == b && s.B == a));
            PendingSwaps.Add(new PendingSwap
            {
                A = a,
                B = b,
                StartMoveTick = now + 60,
                ExpireTick = now + SwapTimeoutTicks,
                HasStartedMoving = false
            });

            string msg = $"{a.LabelShort} wants to swap weapons with {b.LabelShort}.";
            Messages.Message(msg, a, MessageTypeDefOf.NeutralEvent, false);
            Log.Message($"[RimTalk Swap & Swipe] {msg}");
            return true;
        }

        public static void CompleteSwap(Pawn a, Pawn b)
        {
            if (a == null || b == null) return;
            ThingWithComps wA = a.equipment?.Primary;
            ThingWithComps wB = b.equipment?.Primary;

            if (wA != null) a.equipment.Remove(wA);
            if (wB != null) b.equipment.Remove(wB);

            if (wA != null) b.equipment.AddEquipment(wA);
            if (wB != null) a.equipment.AddEquipment(wB);

            string msg = $"{a.LabelShort} and {b.LabelShort} swapped weapons.";
            Messages.Message(msg, MessageTypeDefOf.NeutralEvent, false);

            string replyLine = GetSwapReply(b, wA?.LabelShort ?? "nothing");
            ShowInstantBubble(b, a, replyLine);
        }

        private static string GetSwapReply(Pawn b, string newItem)
        {
            string[] lines = { "Thanks, this works.", "Appreciate it.", "Fair trade.", "Good swap." };
            return lines[Rand.Range(0, lines.Length)];
        }

        public enum ReorgPhase { None, Gathering, Discussing }
        public static ReorgPhase CurrentReorgPhase = ReorgPhase.None;
        public static Map PendingReorgMap = null;
        public static IntVec3 ReorgGatherSpot = IntVec3.Invalid;
        public static int ReorgMinGatherTick = -1;
        public static int ReorgDropDelayTick = -1;
        public static int PendingReorgTick = -1;
        public static int NextAnnounceTick = -1;
        public static int ReorgCooldownUntilTick = -1;

        public class ReorgDecision
        {
            public Pawn Pawn;
            public Thing Weapon;
            public string Speech;
            public string StoredSpeech;
            public bool Announced;
        }
        public static readonly List<ReorgDecision> PendingDecisions = new List<ReorgDecision>();
        public static bool IsBufferingAI = false;

        public static void CancelActiveReorg()
        {
            PendingReorgMap = null;
            CurrentReorgPhase = ReorgPhase.None;
            ReorgGatherSpot = IntVec3.Invalid;
            ReorgMinGatherTick = -1;
            ReorgDropDelayTick = -1;
            PendingReorgTick = -1;
            NextAnnounceTick = -1;
            PendingDecisions.Clear();
            IsBufferingAI = false;
        }

        /// <summary>
        /// Finds an open, wall-free gathering cell reachable by all participating colonists.
        /// </summary>
        public static IntVec3 FindOpenGatherSpot(Map map, List<Pawn> colonists)
        {
            IntVec3 center = new IntVec3(
                (int)colonists.Average(p => p.Position.x),
                colonists[0].Position.y,
                (int)colonists.Average(p => p.Position.z)
            );

            bool IsOpenCell(IntVec3 c)
            {
                if (!c.Walkable(map)) return false;
                Room room = c.GetRoom(map);
                if (room == null || room.CellCount <= 25) return false;

                int openNeighbors = 0;
                for (int dx = -2; dx <= 2; dx += 2)
                {
                    for (int dz = -2; dz <= 2; dz += 2)
                    {
                        if (dx == 0 && dz == 0) continue;
                        IntVec3 n = c + new IntVec3(dx, 0, dz);
                        if (n.InBounds(map) && n.Walkable(map) && n.GetRoom(map) == room)
                            openNeighbors++;
                    }
                }
                if (openNeighbors < 6) return false;

                return colonists.All(p => p.CanReach(c, PathEndMode.OnCell, Danger.Deadly));
            }

            IntVec3 spot = CellFinder.StandableCellNear(center, map, 14f, IsOpenCell);
            if (!spot.IsValid)
                spot = CellFinder.StandableCellNear(center, map, 14f, c => c.Walkable(map) && (c.GetRoom(map)?.CellCount ?? 0) > 20);
            return spot.IsValid ? spot : center;
        }

        public static void ReorganizeColonyWeapons(Map map)
        {
            if (map == null) return;
            if (CurrentReorgPhase != ReorgPhase.None) return;

            var colonists = map.mapPawns.FreeColonistsSpawned
                .Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent))
                .ToList();

            if (colonists.Count == 0) return;

            ReorgGatherSpot = FindOpenGatherSpot(map, colonists);
            Room gatherRoom = ReorgGatherSpot.GetRoom(map);

            float radius = Mathf.Clamp(colonists.Count * 0.45f, 1.4f, 2.2f);
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn p = colonists[i];
                float angle = (i / (float)colonists.Count) * Mathf.PI * 2f;
                IntVec3 targetCell = CellFinder.StandableCellNear(
                    ReorgGatherSpot + new IntVec3(Mathf.RoundToInt(Mathf.Cos(angle) * radius), 0, Mathf.RoundToInt(Mathf.Sin(angle) * radius)),
                    map, 2f, c => c.Walkable(map) && (gatherRoom == null || c.GetRoom(map) == gatherRoom));
                if (!targetCell.IsValid) targetCell = ReorgGatherSpot;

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

            PendingReorgMap = map;
            CurrentReorgPhase = ReorgPhase.Gathering;
            int now = Find.TickManager.TicksGame;
            ReorgMinGatherTick = now + 120;
            PendingReorgTick = now + 1800;
            Messages.Message("Colonists are gathering to drop and reorganize weapons...", MessageTypeDefOf.NeutralEvent, false);
        }

        public static void PrepareReorgDiscussion(Map map)
        {
            PendingDecisions.Clear();
            var colonists = map.mapPawns.FreeColonistsSpawned.Where(p => !p.Dead && !p.Downed && !p.WorkTagIsDisabled(WorkTags.Violent) && p.equipment?.Primary == null).ToList();
            var available = map.listerThings.ThingsInGroup(ThingRequestGroup.Weapon).Where(t => t.def.IsWeapon && !t.def.IsStuff && !t.def.IsIngestible && t.def != ThingDefOf.WoodLog).OrderByDescending(t => t.MarketValue).ToList();
            var assigned = new HashSet<Thing>();
            foreach (Pawn p in colonists.OrderByDescending(p => Math.Max(p.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0, p.skills?.GetSkill(SkillDefOf.Melee)?.Level ?? 0)))
            {
                Thing pick = available.FirstOrDefault(w => !assigned.Contains(w) && p.CanReach(w, PathEndMode.OnCell, Danger.Deadly));
                if (pick != null) assigned.Add(pick);
                PendingDecisions.Add(new ReorgDecision { Pawn = p, Weapon = pick });
            }
        }
		
        public static void CompleteReorganize(Map map)
        {
            foreach (var d in PendingDecisions)
            {
                if (d.Pawn == null || d.Pawn.Dead || d.Pawn.Downed || !d.Pawn.Spawned)
                    continue;
                if (d.Weapon == null || d.Weapon.Destroyed || !d.Weapon.Spawned)
                    continue;

                if (d.Weapon.IsForbidden(d.Pawn))
                    d.Weapon.SetForbidden(false, false);

                if (d.Pawn.CanReserveAndReach(d.Weapon, PathEndMode.OnCell, Danger.Deadly))
                {
                    d.Pawn.jobs.StopAll();
                    Job job = JobMaker.MakeJob(JobDefOf.Equip, d.Weapon);
                    job.playerForced = true;
                    d.Pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc, false);
                }
            }
            Messages.Message("Weapon reorganization complete.", MessageTypeDefOf.PositiveEvent, false);
            ReorgCooldownUntilTick = Find.TickManager.TicksGame + 1200;
        }

        public static void TriggerRimTalkSpeech(Pawn speaker, Pawn listener, string prompt)
        {
            var talkService = AccessTools.TypeByName("RimTalk.Service.TalkService");
            if (talkService == null) return;
            var talkMethod = AccessTools.Method(talkService, "Talk", new Type[] { typeof(Pawn), typeof(Pawn), typeof(string) });
            talkMethod?.Invoke(null, new object[] { speaker, listener, prompt });
        }

        public static void ShowInstantBubble(Pawn speaker, Pawn listener, string text)
        {
            var bubbleType = AccessTools.TypeByName("RimTalk.UI.TalkBubble");
            if (bubbleType == null) return;
            var showMethod = AccessTools.Method(bubbleType, "Show", new Type[] { typeof(Pawn), typeof(Pawn), typeof(string) });
            showMethod?.Invoke(null, new object[] { speaker, listener, text });
        }
    }
}
