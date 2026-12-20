# RimTalk: Swap & Swipe — Developer Map (Source/)

Quick file overview for easier navigation and debugging:

- Bootstrap.cs
  Harmony initialization (`moshb.rimtalk.swapswipe`), settings toggles, and Scribe save/load hooks.

- Patches/CorePatches.cs
  All primary Harmony patches:
  • ExecutePatch            -> Captures AI <action> intents (equip_weapon, reorganize_weapons, swap_item, etc.)
  • FallbackReplyPatch      -> Fallback keyword triggers from AI dialogue text
  • BuildProtocolTextPatch  -> Injects action rules into the RimTalk AI prompt
  • PendingSwapTickPatch    -> Tick watcher for movement, discussion timers, and swap execution
  • SwapJobReportPatch      -> Custom bio/job status text while swapping or gathering
  • DropWeaponUnforbidPatch -> Prevents dropped colonist weapons from being marked forbidden (red X)
  • TalkBounceDrawPatch     -> Subtle talking-head bounce animation during discussions
  • AutoLoadSavePatch       -> Auto-loads test save on main menu startup

- Patches/SettingsUIPatch.cs
  Custom checkbox UI injected into the RimTalk-ExpandActions settings window.

- Features/WeaponHelper.cs
  Weapon logistics: skill-aware loadout scoring, anti-downgrade, 1v1 swaps, and circle reorganization.

- Features/ItemSwapHelper.cs
  Instant inventory item swaps (direct container transfer, no discussion or dropping).

- Features/ApparelSwapHelper.cs (Coming Next!)
  Smart apparel scoring (protection first, seasonal cold/heat bonus), discussion flow, and direct swaps without undressing.

- Build Command:
  dotnet build -p:MSBuildEnableWorkloadResolver=false
