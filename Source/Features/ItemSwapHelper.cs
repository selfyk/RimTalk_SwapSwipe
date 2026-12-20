using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimTalkSwapSwipe
{
    public static class ItemSwapHelper
    {
        private const float SwapRange = 2.0f;
        private const int SwapTimeoutTicks = 2500; // ~40s at 1x speed

        public class PendingItemSwap
        {
            public Pawn A;
            public Pawn B;
            public string ItemKeywordA; // Optional item filter from pawn A's inventory
            public string ItemKeywordB; // Optional item filter from pawn B's inventory
            public int DiscussUntilTick = -1;
            public int DiscussStep;
            public int ExpireTick;
            public int StartMoveTick;
            public bool HasStartedMoving;
        }

        public static readonly List<PendingItemSwap> PendingItemSwaps = new List<PendingItemSwap>();

        // Queues an instant inventory swap; walks closer first if pawns are too far apart.
        // Returns true only when a swap was accepted (queued or completed), so the caller can start the cooldown.
        public static bool RequestSwapItems(Pawn a, Pawn b, string keywordA = null, string keywordB = null)
        {
            // Reject invalid or unavailable pawns
            if (a == null || b == null || a.Dead || b.Dead || a.Downed || b.Downed || !a.Spawned || !b.Spawned)
                return false;

            // Sleeping pawns cannot walk over or trade, so refuse up front instead of queuing a dead swap
            if (a.InBed() || b.InBed())
            {
                Pawn sleeper = a.InBed() ? a : b;
                Messages.Message($"{sleeper.LabelShort} is asleep and can't swap right now.", sleeper, MessageTypeDefOf.RejectInput, false);
                return false;
            }

            Thing itemA = FindInventoryItem(a, keywordA);
            Thing itemB = FindInventoryItem(b, keywordB);

            // Neither pawn has anything to trade
            if (itemA == null && itemB == null)
            {
                Messages.Message($"{a.LabelShort} and {b.LabelShort} have no items to swap.", a, MessageTypeDefOf.RejectInput, false);
                return false;
            }

            // Too far apart: queue the swap and let the tick watcher walk the pawn over
            if (a.Position.DistanceTo(b.Position) > SwapRange)
            {
                int now = Find.TickManager.TicksGame;
                PendingItemSwaps.RemoveAll(s => s.A == a && s.B == b);
                PendingItemSwaps.Add(new PendingItemSwap
                {
                    A = a,
                    B = b,
                    ItemKeywordA = keywordA,
                    ItemKeywordB = keywordB,
                    StartMoveTick = now + 90,
                    ExpireTick = now + SwapTimeoutTicks,
                    HasStartedMoving = false
                });

                string msg = $"{a.LabelShort} is walking over to swap items with {b.LabelShort}.";
                Messages.Message(msg, a, MessageTypeDefOf.NeutralEvent, false);
                Log.Message($"[RimTalk Swap & Swipe] {msg}");
                return true;
            }

            // Already close enough: swap right away
            CompleteItemSwap(a, b, keywordA, keywordB);
            return true;
        }
		
        // Transfers items directly between inventory containers (no discussion, no dropping)
        public static void CompleteItemSwap(Pawn a, Pawn b, string keywordA = null, string keywordB = null)
        {
            if (a == null || b == null || a.Dead || b.Dead || a.Downed || b.Downed)
                return;

            var invA = a.inventory?.innerContainer;
            var invB = b.inventory?.innerContainer;
            if (invA == null || invB == null) return;

            Thing itemA = FindInventoryItem(a, keywordA);
            Thing itemB = FindInventoryItem(b, keywordB);

			if (itemA != null && itemB == null)
			{
				a.inventory.innerContainer.TryTransferToContainer(itemA, b.inventory.innerContainer, itemA.stackCount);
				Messages.Message($"{a.LabelShort} gave {itemA.LabelShort} to {b.LabelShort} (target had no items to trade).", a, MessageTypeDefOf.NeutralEvent, false);
				return;
			}

            string nameA = itemA != null ? itemA.LabelShort : "nothing";
            string nameB = itemB != null ? itemB.LabelShort : "nothing";

            if (itemA != null) invA.TryTransferToContainer(itemA, invB, itemA.stackCount, true);
            if (itemB != null) invB.TryTransferToContainer(itemB, invA, itemB.stackCount, true);

            string msg = $"{a.LabelShort} swapped items with {b.LabelShort} ({nameA} <-> {nameB}).";
            Messages.Message(msg, a, MessageTypeDefOf.NeutralEvent, false);
            Log.Message($"[RimTalk Swap & Swipe] {msg}");
        }

        // Matches a keyword in the pawn's inventory, or falls back to the first available item
        private static Thing FindInventoryItem(Pawn pawn, string keyword)
        {
            var container = pawn.inventory?.innerContainer;
            if (container == null || container.Count == 0) return null;

            if (!string.IsNullOrEmpty(keyword))
            {
                return container.FirstOrDefault(t =>
                    t.LabelShort.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            return container.FirstOrDefault();
        }
    }
}
