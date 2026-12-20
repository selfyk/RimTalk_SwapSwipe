RimTalk: Swap & Swipe
=====================

An extension for RimTalk and RimTalk - Expand Actions (English build) by MoshB.
Package ID: moshb.rimtalk.swapswipe

Adds skill-aware weapon equipping, group weapon reorganization meetings, fallback dialogue triggers,
and guardrails against stray swaps—with a unified foundation for future food, trade, and swipe/stealing
logistics.

Needs: Harmony, RimTalk, RimTalk - Expand Actions (English).

Recommended load order:
  Harmony -> RimTalk -> RimTalk - Expand Memory -> RimTalk - Expand Actions (English) -> RimTalk: Swap & Swipe
  (Load after Combat Extended if using CE.)


WHAT THIS MOD ADDS & HOOKS
--------------------------

  equip_weapon      picks up and equips the best reachable weapon based on Shooting/Melee skills,
                    Brawler traits, and market value (or a requested weapon keyword). Includes
                    anti-downgrade checks and skips WoodLog / stuff / ingestibles.

  reorganize_weapons
                    gathers eligible colonists around an open spot with playerForced posture waits,
                    drops primaries without red-X clutter, runs loadout roll calls, delivers
                    single-shot overhead agreement motes, and equips assignments after discussion.

  Fallback triggers intercepts GetTalk replies when the AI omits <action> tags, handling casual
                    drops, nearby weapon swaps, and group reorganization prompts.


Protocol injection:
  Appends equip_weapon and reorganize_weapons guidance into SmartPreInjector:BuildProtocolText so
  the AI has explicit rules for group reorganizations vs. individual swaps.
  

HOW THE MEETING & GUARDRAILS WORK
---------------------------------
  * Group priority: Group reorganization keywords and reorganize_weapons clear pending swaps and
    block conflicting single-pawn swap/drop/equip hijacks during active meetings.

  * Cooldowns: ReorgCooldownUntilTick (~15 seconds after completion) prevents immediate re-triggers
    or post-meeting swap loops.

  * Buffering & agreements: During the Discussing phase, AI replies are buffered into PendingDecisions
    and scripted agreement lines (e.g., "Agree?", "Aye!", "Yes, sounds good.") render as single-shot
    overhead motes rather than fighting RimTalk's synthetic bubble history.

  * Drop safety: DropWeaponUnforbidPatch keeps dropped colonist weapons un-forbidden so pawns can
    reclaim them cleanly.


SETTINGS & INTEGRATION

----------------------

  Mod Settings > RimTalk-ExpandActions:
    * Redraws the settings window to add "Allow equipping / switching items" right above the
      weapon-drop toggle.
    * Saved via Scribe (currently backed by EquipWeaponSettings.enableEquipWeapon / "enableEquipWeapon"
      for backward compatibility with existing configs).
    * Toggling it calls SmartPreInjector:RefreshInjection.


PLANNED EXPANSION & HANDOFF NOTES (FOR NEXT PROMPT)

---------------------------------------------------

  * Shared ItemDomain pipeline: Generalize WeaponHelper / transfer queues so Weapon, Food, Meds,
    and Any item domains share one Intent -> Gather -> Transfer/Swap -> Bubble flow.
	
  * Food & ration logistics: Grabbing/fetching meals and handing off food to pawns, with checks
    against CurrentJob and NeedsFood so it does not fight vanilla Ingest or Haul jobs.

  * Colonist-to-colonist trading: Multi-item swaps and trades between pawns using proximity
    checks, per-domain cooldowns, and separate group-reorg vs. item-transfer fallback keywords.

  * Stealing / swiping: Dedicated swipe/steal intent with faction/relation checks, cooldowns, and
    RimTalk callout hooks so normal equip/give fallbacks never trigger accidental thefts.

  * Armor & armory actions: Optional rearm_loadout (apparel/armor checks), stash_weapons
    (armory rack/stockpile rally), pass_sidearm (emergency hand-offs), and inspect_gear banter.

  * Refactor & settings split: Dedicated EquipItem / SwapSwipe naming pass (keeping Scribe
    backward compatibility for "enableEquipWeapon") plus per-domain toggles in SettingsUIPatch.


GOOD TO KNOW
------------

  * Internal naming vs. UI: Current builds keep EquipWeapon identifiers and the "enableEquipWeapon"
    Scribe key intact to avoid resetting existing settings; a full EquipItem / domain refactor is
    planned as a separate step.

  * Dev auto-load: AutoLoadSavePatch queues Simulation-01 (or the latest save) on Root_Entry.Update
    if present; remove or gate it before wider public distribution if unwanted.


FILES
-----

  About\About.xml
  
  Source\EquipWeaponPatch.cs (compiled into your mod assembly)

  README.txt (this file)