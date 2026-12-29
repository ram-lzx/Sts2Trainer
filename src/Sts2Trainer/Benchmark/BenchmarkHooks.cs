using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.AutoSlay;
using MegaCrit.Sts2.Core.AutoSlay.Handlers.Rooms;
using MegaCrit.Sts2.Core.AutoSlay.Handlers.Screens;
using MegaCrit.Sts2.Core.AutoSlay.Helpers;
using MegaCrit.Sts2.Core.AutoSlay.Navigation;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Events.Custom;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using Sts2Trainer.Overworld;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.State;

namespace Sts2Trainer.Benchmark;

/// <summary>
/// Harmony takeover of Mega Crit's built-in AutoSlayer for headless seeded benchmarking.
/// EVERY patch early-exits immediately when !BenchmarkConfig.IsEnabled (zero impact on normal gameplay).
/// </summary>
[HarmonyPatch]
public static class BenchmarkHooks
{
    private static readonly FieldInfo? ShopDrainField = AccessTools.Field(typeof(ShopRoomHandler), "_drainOverlayScreensUntil");
    private static readonly MethodInfo? AutoSlayerQuitMethod = AccessTools.Method(typeof(AutoSlayer), "QuitGame");
    private static readonly HashSet<ulong> AttemptedRewardButtonIds = new();

    // -------------------------------------------------------------------------
    // 1. Headless Bootstrapping & Multi-Worker Save Isolation (--workers N)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(PlatformUtil), nameof(PlatformUtil.GetLocalPlayerId))]
    [HarmonyPostfix]
    public static void AfterGetLocalPlayerId(ref ulong __result)
    {
        if (BenchmarkConfig.IsEnabled && BenchmarkConfig.WorkerPlayerId > 0)
        {
            __result = BenchmarkConfig.WorkerPlayerId;
        }
    }

    [HarmonyPatch(typeof(NGame), nameof(NGame.IsReleaseGame))]
    [HarmonyPrefix]
    public static bool BeforeIsReleaseGame(ref bool __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(NGame), "CheckShowModdedSaveFilePopup")]
    [HarmonyPrefix]
    public static bool BeforeCheckShowModdedSaveFilePopup()
    {
        return !BenchmarkConfig.IsEnabled;
    }

    [HarmonyPatch(typeof(NGame), "LaunchMainMenu")]
    [HarmonyPrefix]
    public static void BeforeLaunchMainMenu(ref bool skipLogo)
    {
        if (BenchmarkConfig.IsEnabled)
        {
            skipLogo = true;
        }
    }

    [HarmonyPatch(typeof(AutoSlayer), nameof(AutoSlayer.Start))]
    [HarmonyPrefix]
    public static bool BeforeAutoSlayerStart()
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        if (AutoSlayer.IsActive || BenchmarkConfig.AutoSlayLaunched)
        {
            Log.Info("[Sts2Trainer.Bench] Skipping duplicate AutoSlayer.Start call.");
            return false;
        }
        BenchmarkConfig.AutoSlayLaunched = true;
        BenchmarkConfig.ResetRunStats();
        ApplyInstantSpeed();
        try
        {
            string savePath = SaveManager.Instance.IsProfileInitialized
                ? SaveManager.Instance.GetProfileScopedPath("saves")
                : UserDataPathProvider.GetAccountScopedBasePath(null);
            Log.Info($"[Sts2Trainer.Bench] WorkerPlayerId={BenchmarkConfig.WorkerPlayerId}, LocalPlayerId={PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform)}, SavePath={savePath}");
        }
        catch { }
        return true;
    }

    [HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
    [HarmonyPostfix]
    public static void AfterMainMenuReady()
    {
        if (!BenchmarkConfig.IsEnabled || BenchmarkConfig.AutoSlayLaunched || AutoSlayer.IsActive)
        {
            return;
        }

        Log.Info($"[Sts2Trainer.Bench] Launching AutoSlayer from NMainMenu: seed={BenchmarkConfig.Seed}, char={BenchmarkConfig.CharacterId}");
        var slayer = new AutoSlayer();
        slayer.Start(BenchmarkConfig.Seed!, null, BenchmarkConfig.LogFile, showPopups: false);
    }

    internal static void ApplyInstantSpeed()
    {
        try
        {
            if (SaveManager.Instance?.PrefsSave != null)
            {
                SaveManager.Instance.PrefsSave.FastMode = FastModeType.Instant;
            }
            Engine.TimeScale = BenchmarkConfig.TimeScale;
        }
        catch { }
    }

    // -------------------------------------------------------------------------
    // 2. Deterministic Character & Ascension Selection + Neow Blessing Unlock
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(AutoSlayUnlocks), nameof(AutoSlayUnlocks.Apply))]
    [HarmonyPostfix]
    public static void AfterAutoSlayUnlocksApply(ProgressState progress)
    {
        if (!BenchmarkConfig.IsEnabled) return;
        try
        {
            if (BenchmarkConfig.UnlockNeow)
            {
                progress.ObtainEpochOverride(EpochModel.GetId<NeowEpoch>(), EpochState.Revealed);
            }
            // Unlock full Silent content epochs so core cards and relics are present in benchmark pools
            progress.ObtainEpochOverride(EpochModel.GetId<Silent2Epoch>(), EpochState.Revealed);
            progress.ObtainEpochOverride(EpochModel.GetId<Silent3Epoch>(), EpochState.Revealed);
            progress.ObtainEpochOverride(EpochModel.GetId<Silent5Epoch>(), EpochState.Revealed);
            progress.ObtainEpochOverride(EpochModel.GetId<Silent6Epoch>(), EpochState.Revealed);
            progress.ObtainEpochOverride(EpochModel.GetId<Silent7Epoch>(), EpochState.Revealed);
            if (BenchmarkConfig.AscensionLevel > 0)
            {
                // StartRunLobby.IsAscensionEpochRevealed disables Ascension on fresh profiles unless <Char>4Epoch is revealed!
                progress.ObtainEpochOverride(EpochModel.GetId<Ironclad4Epoch>(), EpochState.Revealed);
                progress.ObtainEpochOverride(EpochModel.GetId<Silent4Epoch>(), EpochState.Revealed);
                progress.ObtainEpochOverride(EpochModel.GetId<Regent4Epoch>(), EpochState.Revealed);
                progress.ObtainEpochOverride(EpochModel.GetId<Defect4Epoch>(), EpochState.Revealed);
                progress.ObtainEpochOverride(EpochModel.GetId<Necrobinder4Epoch>(), EpochState.Revealed);
                progress.ObtainEpochOverride(EpochModel.GetId<Fool4Epoch>(), EpochState.Revealed);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer.Bench] NeowEpoch unlock note: {ex.Message}");
        }
    }

    // Unlock true seed-based Boss variety in headless benchmark (prevents BossDiscoveryOrder from forcing Vantom->Insatiable->Queen on every fresh worker!).
    [HarmonyPatch(typeof(ActModel), nameof(ActModel.ApplyDiscoveryOrderModifications))]
    [HarmonyPrefix]
    public static bool BeforeApplyDiscoveryOrderModifications() => !BenchmarkConfig.IsEnabled;

    [HarmonyPatch("MegaCrit.Sts2.Core.AutoSlay.Launchers.ModeScreen", "SelectRandomCharacterAsync")]
    [HarmonyPrefix]
    public static bool BeforeSelectRandomCharacter(Control screen, Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = SelectConfiguredCharacterAsync(screen, ct);
        return false;
    }

    private static async Task SelectConfiguredCharacterAsync(Control screen, CancellationToken ct)
    {
        ApplyInstantSpeed();
        Node container = screen.GetNode("CharSelectButtons/ButtonContainer");
        List<NCharacterSelectButton> all = UiHelper.FindAll<NCharacterSelectButton>(container);
        foreach (NCharacterSelectButton b in all)
        {
            b.UnlockIfPossible();
        }

        List<NCharacterSelectButton> unlocked = all.Where(b => !b.IsLocked && b.Visible).ToList();
        string targetChar = BenchmarkConfig.CharacterId;
        NCharacterSelectButton? chosen = unlocked.FirstOrDefault(b =>
            string.Equals(b.Character.Id.Entry, targetChar, StringComparison.OrdinalIgnoreCase) ||
            b.Character.Id.Entry.Contains(targetChar, StringComparison.OrdinalIgnoreCase));

        chosen ??= unlocked.First();

        // Ensure target Ascension is unlocked on CharacterStats BEFORE selecting character & setting NAscensionPanel
        int targetAsc = BenchmarkConfig.AscensionLevel;
        if (targetAsc > 0)
        {
            try
            {
                var stats = SaveManager.Instance.Progress.GetOrCreateCharacterStats(chosen.Character.Id);
                if (stats.MaxAscension < targetAsc)
                {
                    stats.MaxAscension = Math.Max(15, targetAsc);
                }
                stats.PreferredAscension = targetAsc;
            }
            catch (Exception ex)
            {
                Log.Warn($"[Sts2Trainer.Bench] Failed raising CharacterStats.MaxAscension: {ex.Message}");
            }
        }

        AutoSlayLog.Action($"[Bench] Selecting configured character: {chosen.Character.Id} (requested={targetChar}, ascension={targetAsc})");
        chosen.Select();
        await Task.Delay(50, ct);

        NAscensionPanel? ascPanel = screen.GetNodeOrNull<NAscensionPanel>("%AscensionPanel");
        if (ascPanel != null)
        {
            ascPanel.SetMaxAscension(Math.Max(15, targetAsc));
            ascPanel.SetAscensionLevel(targetAsc);
            await Task.Delay(30, ct);
        }
    }

    // -------------------------------------------------------------------------
    // 3. Zero-Cheat Combat Takeover (Normal/Elite/Boss + Event Combats)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(CombatRoomHandler), nameof(CombatRoomHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeCombatRoomHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        ApplyInstantSpeed();
        __result = HandleRealCombatRoomAsync(ct);
        return false;
    }

    private static async Task HandleRealCombatRoomAsync(CancellationToken ct)
    {
        bool won = false;

        void OnCombatWon(CombatRoom _)
        {
            won = true;
        }

        CombatManager.Instance.CombatWon += OnCombatWon;
        try
        {
            await BenchmarkCombatDriver.RunRealCombatAsync(ct);

            // Capture post-combat room AFTER potential S/L reload, and NEVER short-circuit on !IsInProgress
            // because CombatManager flips IsInProgress=false before firing the CombatWon event!
            RunState? postCombatRs = RunManager.Instance.DebugOnlyGetState();
            AbstractRoom? postCombatRoom = postCombatRs?.CurrentRoom;
            await WaitHelper.Until(() =>
            {
                RunState? curRs = RunManager.Instance.DebugOnlyGetState();
                Player? curPlayer = curRs != null ? LocalContext.GetMe(curRs) : null;
                return won ||
                       curRs == null ||
                       curRs.IsGameOver ||
                       (curPlayer?.Creature.IsDead ?? false) ||
                       (postCombatRoom != null && curRs.CurrentRoom != postCombatRoom);
            },
            ct,
            TimeSpan.FromSeconds(10),
            "Combat ended but neither won nor left the room");

            RunState? liveRs = RunManager.Instance.DebugOnlyGetState();
            Player? livePlayer = liveRs != null ? LocalContext.GetMe(liveRs) : null;
            if (!won && (livePlayer?.Creature.IsAlive ?? false) && !(liveRs?.IsGameOver ?? false))
            {
                throw new InvalidOperationException("Combat ended without a win: the run left the room mid-fight");
            }
        }
        finally
        {
            CombatManager.Instance.CombatWon -= OnCombatWon;
        }
    }

    [HarmonyPatch(typeof(CombatRoomHandler), "PlayCombatAsync")]
    [HarmonyPrefix]
    public static bool BeforeCombatRoomPlayCombat(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        ApplyInstantSpeed();
        __result = BenchmarkCombatDriver.RunRealCombatAsync(ct);
        return false;
    }

    [HarmonyPatch(typeof(AutoSlayer), "PlayRunAsync")]
    [HarmonyPrefix]
    public static bool BeforeAutoSlayerPlayRun(AutoSlayer __instance, string seed, AutoSlayMode mode, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled || !BenchmarkConfig.CombatSlEnabled) return true;
        __result = PlayRunWithFreshRunStateAsync(__instance, seed, mode, ct);
        return false;
    }

    private static async Task PlayRunWithFreshRunStateAsync(AutoSlayer slayer, string seed, AutoSlayMode mode, CancellationToken ct)
    {
        var showPopupsField = AccessTools.Field(typeof(AutoSlayer), "_showPopups");
        var seedField = AccessTools.Field(typeof(AutoSlayer), "_seed");
        var randomField = AccessTools.Field(typeof(AutoSlayer), "_random");
        var cardSelectorScopeField = AccessTools.Field(typeof(AutoSlayer), "_cardSelectorScope");
        var watchdogScopeField = AccessTools.Field(typeof(AutoSlayer), "_watchdogScope");
        var screenInvariantsField = AccessTools.Field(typeof(AutoSlayer), "_screenInvariants");

        var playMainMenuMethod = AccessTools.Method(typeof(AutoSlayer), "PlayMainMenuAsync");
        var logRunStartedMethod = AccessTools.Method(typeof(AutoSlayer), "LogRunStartedAndCheckMode");
        var handleRoomMethod = AccessTools.Method(typeof(AutoSlayer), "HandleRoomAsync");
        var waitForRewardsMethod = AccessTools.Method(typeof(AutoSlayer), "WaitForRewardsScreenAsync");
        var drainOverlaysMethod = AccessTools.Method(typeof(AutoSlayer), "DrainOverlayScreensAsync");
        var clickRestProceedMethod = AccessTools.Method(typeof(AutoSlayer), "ClickRestSiteProceedIfNeeded");
        var clickEventProceedMethod = AccessTools.Method(typeof(AutoSlayer), "ClickEventProceedIfNeeded");
        var waitForGameOverMethod = AccessTools.Method(typeof(AutoSlayer), "WaitForGameOverScreenAsync");
        var waitForMainMenuMethod = AccessTools.Method(typeof(AutoSlayer), "WaitForMainMenuAsync");
        var logRunSummaryMethod = AccessTools.Method(typeof(AutoSlayer), "LogRunSummary");
        var abandonRunMethod = AccessTools.Method(typeof(AutoSlayer), "AbandonRunAsync");

        await WaitHelper.Until(() => NGame.Instance != null, ct, AutoSlayConfig.gameInitTimeout, "Game instance not initialized");
        seedField?.SetValue(slayer, seed);
        NGame.Instance!.DebugSeedOverride = seed;
        ApplyInstantSpeed();
        SaveManager.Instance.SetFtuesEnabled(enabled: false);
        bool showPopups = showPopupsField?.GetValue(slayer) is bool sp && sp;
        AutoSlayUnlocks.Apply(SaveManager.Instance.Progress, mode, showPopups);

        var random = new Rng(MegaCrit.Sts2.Core.Helpers.StringHelper.GetDeterministicHashCode(seed));
        randomField?.SetValue(slayer, random);
        cardSelectorScopeField?.SetValue(slayer, MegaCrit.Sts2.Core.CardSelection.CardSelectorStack.SetTestSelector(new AutoSlayCardSelector(random)));
        watchdogScopeField?.SetValue(slayer, Watchdog.Use(new Watchdog(AutoSlayLog.Info, AutoSlayLog.Error)));
        screenInvariantsField?.SetValue(slayer, ScreenInvariantMonitor.Install(AutoSlayLog.Error));

        Watchdog.Current?.Reset("Playing main menu");
        await (Task)playMainMenuMethod.Invoke(slayer, new object[] { MegaCrit.Sts2.Core.AutoSlay.Launchers.RunLaunchers.For(mode), ct })!;
        await WaitHelper.Until(() => RunManager.Instance.DebugOnlyGetState() != null, ct, AutoSlayConfig.runStateTimeout, "Run state not initialized");

        RunState runState = RunManager.Instance.DebugOnlyGetState()!;
        logRunStartedMethod.Invoke(null, new object[] { runState, mode });
        IRoomNavigator navigator = RoomNavigators.For(mode);
        MemoryProfiler.SetBaseline();
        await WaitHelper.Until(() => runState.CurrentRoom != null && runState.CurrentRoom.RoomType != RoomType.Unassigned, ct, AutoSlayConfig.nodeWaitTimeout, "Room type not assigned");

        int checkedActIndex = -1;
        while (true)
        {
            runState = RunManager.Instance.DebugOnlyGetState() ?? runState;
            if (runState.TotalFloor >= 60) break;

            ct.ThrowIfCancellationRequested();
            (screenInvariantsField?.GetValue(slayer) as ScreenInvariantMonitor)?.ThrowIfViolated();
            if (runState.CurrentActIndex != checkedActIndex)
            {
                checkedActIndex = runState.CurrentActIndex;
                await ActEntryCheck.RunAsync(runState, mode, ct);
            }

            RoomType roomType = runState.CurrentRoom!.RoomType;
            RunPosition position = RunPosition.Of(runState);
            bool isFirstBossInDoubleBossMode = roomType == RoomType.Boss &&
                                               runState.Map.SecondBossMapPoint != null &&
                                               runState.CurrentMapCoord == runState.Map.BossMapPoint.coord;
            Watchdog.Current?.Reset($"Entering {roomType} room (Act {runState.CurrentActIndex + 1}, Floor {runState.ActFloor})");
            AutoSlayLog.EnterRoom(roomType, runState.CurrentActIndex, runState.ActFloor);
            string roomLabel = $"{roomType}:Act{runState.CurrentActIndex + 1}:F{runState.ActFloor}";
            MemoryProfiler.LogSnapshot("pre-room:" + roomLabel);

            await (Task)handleRoomMethod.Invoke(slayer, new object[] { roomType, ct })!;

            // Refresh RunState immediately after room handling so S/L reloads point to the new live RunState!
            runState = RunManager.Instance.DebugOnlyGetState() ?? runState;
            position = RunPosition.Of(runState);

            if ((uint)(roomType - 1) > 2u)
            {
                await Task.Delay(500, ct);
            }
            else
            {
                await (Task)waitForRewardsMethod.Invoke(slayer, new object[] { runState, position, ct })!;
            }
            await (Task)drainOverlaysMethod.Invoke(slayer, new object[] { ct, false })!;
            runState = RunManager.Instance.DebugOnlyGetState() ?? runState;

            if (roomType == RoomType.RestSite)
            {
                await (Task)clickRestProceedMethod.Invoke(slayer, new object[] { runState, position, ct })!;
            }
            if (roomType == RoomType.Event)
            {
                await (Task)clickEventProceedMethod.Invoke(slayer, new object[] { runState, position, ct })!;
            }
            MemoryProfiler.LogSnapshot("post-room:" + roomLabel);
            runState = RunManager.Instance.DebugOnlyGetState() ?? runState;

            if (roomType == RoomType.Boss && !isFirstBossInDoubleBossMode)
            {
                Watchdog.Current?.Reset("Waiting for act transition after boss");
                RoomType postBossRoomType = RoomType.Boss;
                await WaitHelper.Until(() =>
                {
                    RunState? live = RunManager.Instance.DebugOnlyGetState();
                    AbstractRoom? currentRoom = live?.CurrentRoom;
                    if (currentRoom == null) return false;
                    postBossRoomType = currentRoom.RoomType;
                    return postBossRoomType != RoomType.Boss;
                }, ct, TimeSpan.FromSeconds(10), "Act transition did not start after boss");

                runState = RunManager.Instance.DebugOnlyGetState() ?? runState;
                AutoSlayLog.Info($"Post-boss transition: room type is now {postBossRoomType}");
                bool isLastAct = position.ActIndex >= runState.Acts.Count - 1;
                if (postBossRoomType == RoomType.Event && isLastAct)
                {
                    Watchdog.Current?.Reset($"Entering {postBossRoomType} room (Act {runState.CurrentActIndex + 1}, Floor {runState.ActFloor})");
                    AutoSlayLog.EnterRoom(postBossRoomType, runState.CurrentActIndex, runState.ActFloor);
                    await (Task)handleRoomMethod.Invoke(slayer, new object[] { postBossRoomType, ct })!;
                    await (Task)waitForGameOverMethod.Invoke(slayer, new object[] { ct })!;
                    await (Task)drainOverlaysMethod.Invoke(slayer, new object[] { ct, false })!;
                    Watchdog.Current?.Reset("Waiting for main menu after victory");
                    await (Task)waitForMainMenuMethod.Invoke(slayer, new object[] { ct })!;
                    AutoSlayLog.Action("Victory! Run completed and returned to main menu");
                    logRunSummaryMethod.Invoke(null, new object[] { runState, "victory" });
                    return;
                }
                await navigator.WaitForNextActAsync(runState, ct);
                runState = RunManager.Instance.DebugOnlyGetState() ?? runState;
                MemoryProfiler.LogSnapshot($"act-transition:Act{runState.CurrentActIndex + 1}");
            }

            Watchdog.Current?.Reset("Moving to the next room");
            runState = RunManager.Instance.DebugOnlyGetState() ?? runState;
            await navigator.AdvanceAsync(runState, position, random, ct);
        }

        AutoSlayLog.Action("Run completed (max floor reached). Abandoning");
        logRunSummaryMethod.Invoke(null, new object[] { runState, "max floor reached" });
        await (Task)abandonRunMethod.Invoke(slayer, new object[] { ct })!;
    }

    [HarmonyPatch(typeof(EventRoomHandler), "HandleEventCombat")]
    [HarmonyPrefix]
    public static bool BeforeEventRoomCombat(CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        ApplyInstantSpeed();
        __result = BenchmarkCombatDriver.RunRealCombatAsync(ct);
        return false;
    }

    // -------------------------------------------------------------------------
    // 4. Clean Death & Victory Capture (prevents WaitForRewardsScreen timeout on death!)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(AutoSlayer), "WaitForRewardsScreenAsync")]
    [HarmonyPrefix]
    public static bool BeforeWaitForRewardsScreen(RunState runState, RunPosition position, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = WaitForRewardsOrDeathAsync(runState, position, ct);
        return false;
    }

    private static async Task WaitForRewardsOrDeathAsync(RunState runState, RunPosition position, CancellationToken ct)
    {
        runState = RunManager.Instance.DebugOnlyGetState() ?? runState;
        Player? player = LocalContext.GetMe(runState) ?? runState.Players.FirstOrDefault();

        await WaitHelper.Until(() =>
            !BenchmarkCombatDriver.IsSlReloading &&
            (NOverlayStack.Instance?.Peek() is NRewardsScreen ||
             NOverlayStack.Instance?.Peek() is NGameOverScreen ||
             RunPosition.HasLeft(RunManager.Instance.DebugOnlyGetState() ?? runState, position) ||
             (LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState() ?? runState)?.Creature.IsDead ?? false) ||
             (RunManager.Instance.DebugOnlyGetState() ?? runState).IsGameOver),
            ct,
            TimeSpan.FromSeconds(10),
            "Neither rewards screen nor game over appeared after combat");

        runState = RunManager.Instance.DebugOnlyGetState() ?? runState;
        player = LocalContext.GetMe(runState) ?? runState.Players.FirstOrDefault();
        bool died = !BenchmarkCombatDriver.IsSlReloading &&
                    ((player?.Creature.IsDead ?? false) ||
                     runState.IsGameOver ||
                     NOverlayStack.Instance?.Peek() is NGameOverScreen);

        if (died)
        {
            BenchmarkConfig.WriteRunResult(runState, victory: false, outcome: "defeat");
            AutoSlayLog.Action("[Bench] Defeat confirmed, exiting cleanly with code 0");
            await Task.Delay(100, ct);
            AutoSlayerQuitMethod?.Invoke(null, new object[] { 0 });
            // Wait briefly until process quits so AutoSlayer does not advance past this line
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    [HarmonyPatch(typeof(AutoSlayer), "LogRunSummary")]
    [HarmonyPrefix]
    public static void BeforeLogRunSummary(RunState runState, string outcome)
    {
        if (!BenchmarkConfig.IsEnabled) return;
        bool victory = string.Equals(outcome, "victory", StringComparison.OrdinalIgnoreCase);
        BenchmarkConfig.WriteRunResult(runState, victory: victory, outcome: outcome);
    }

    [HarmonyPatch(typeof(AutoSlayer), "QuitGame")]
    [HarmonyPrefix]
    public static void BeforeQuitGame(ref int exitCode)
    {
        if (!BenchmarkConfig.IsEnabled) return;
        if (!BenchmarkConfig.ResultWritten)
        {
            RunState? rs = RunManager.Instance.DebugOnlyGetState();
            Player? player = rs != null ? (LocalContext.GetMe(rs) ?? rs.Players.FirstOrDefault()) : null;
            bool died = (player?.Creature.IsDead ?? false) || (rs?.IsGameOver ?? false);
            string outcome = died ? "defeat" : (exitCode == 0 ? "completed" : "error");
            BenchmarkConfig.WriteRunResult(rs, victory: false, outcome: outcome, errorNote: exitCode != 0 ? $"exitCode={exitCode}" : null);
            if (died)
            {
                exitCode = 0;
            }
        }
    }

    // -------------------------------------------------------------------------
    // 5. Rewards & Card Reward Selection (DraftSynergyRanker, including SKIP!)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(RewardsScreenHandler), nameof(RewardsScreenHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeRewardsScreenHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartRewardsScreenAsync(ct);
        return false;
    }

    private static async Task HandleSmartRewardsScreenAsync(CancellationToken ct)
    {
        AutoSlayLog.EnterScreen("NRewardsScreen");
        NRewardsScreen screen = AutoSlayer.GetCurrentScreen<NRewardsScreen>();

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            RunState? rs = RunManager.Instance.DebugOnlyGetState();
            bool hasPotionSlots = (rs != null ? LocalContext.GetMe(rs) : null)?.HasOpenPotionSlots ?? false;

            NRewardButton? nextBtn = UiHelper.FindAll<NRewardButton>(screen).FirstOrDefault(b =>
            {
                if (!b.IsEnabled || AttemptedRewardButtonIds.Contains(b.GetInstanceId())) return false;
                if (b.Reward is PotionReward && !hasPotionSlots) return false;
                if (b.Reward is SpecialCardReward scr)
                {
                    try
                    {
                        var cardModel = AccessTools.Field(typeof(SpecialCardReward), "_card")?.GetValue(scr) as CardModel;
                        Player? me = rs != null ? LocalContext.GetMe(rs) : null;
                        if (cardModel != null && me != null)
                        {
                            CardSnapshot stolenSnap = StateReader.ToCardSnapshot(cardModel, player: me);
                            IReadOnlyList<CardSnapshot> deckSnap = StateReader.ReadPile(me.Deck, player: me);
                            if (CardSelectionScorer.ShouldSkipReturnedStolenCard(stolenSnap, deckSnap))
                            {
                                AttemptedRewardButtonIds.Add(b.GetInstanceId());
                                AutoSlayLog.Action($"[Bench.Reward] Skipped returning stolen junk card {cardModel.Id.Entry} (free remove)");
                                return false;
                            }
                        }
                    }
                    catch { }
                }
                return true;
            });

            if (nextBtn == null)
            {
                break;
            }

            AttemptedRewardButtonIds.Add(nextBtn.GetInstanceId());
            AutoSlayLog.Action("[Bench] Clicking reward button: " + (nextBtn.Reward?.GetType().Name ?? "unknown"));
            await UiHelper.Click(nextBtn);
            await Task.Delay(120, ct);

            IOverlayScreen? topOverlay = NOverlayStack.Instance?.Peek();
            if (topOverlay != null && topOverlay != screen)
            {
                BenchmarkAuditLogger.CheckAndRecordRelicDelta(StateReader.GetLocalPlayer(), "rewards");
                AutoSlayLog.ExitScreen("NRewardsScreen");
                return;
            }
        }

        // Record any potions left behind due to full potion belt
        try
        {
            RunState? rsAfter = RunManager.Instance.DebugOnlyGetState();
            Player? pAfter = rsAfter != null ? LocalContext.GetMe(rsAfter) : StateReader.GetLocalPlayer();
            bool hasPotionSlotsAfter = pAfter?.HasOpenPotionSlots ?? false;
            if (!hasPotionSlotsAfter && pAfter != null)
            {
                string[] curPots = pAfter.Potions.Where(p => p != null).Select(p => p.Id.Entry).ToArray();
                foreach (NRewardButton btn in UiHelper.FindAll<NRewardButton>(screen))
                {
                    if (btn.IsEnabled && btn.Reward is PotionReward pr)
                    {
                        string potId = pr.Potion?.Id.Entry ?? "UNKNOWN";
                        BenchmarkAuditLogger.Record("potion_missed", new
                        {
                            id = potId,
                            current_potions = curPots
                        });
                    }
                }
            }
            BenchmarkAuditLogger.CheckAndRecordRelicDelta(pAfter, "rewards");
        }
        catch { }

        NProceedButton? proceedBtn = UiHelper.FindFirst<NProceedButton>(screen);
        if (proceedBtn != null)
        {
            AutoSlayLog.Action("[Bench] Clicking rewards proceed");
            await UiHelper.Click(proceedBtn);
            await WaitHelper.Until(() =>
                !GodotObject.IsInstanceValid(screen) ||
                NOverlayStack.Instance?.Peek() != screen ||
                (NMapScreen.Instance?.IsOpen ?? false),
                ct, TimeSpan.FromSeconds(10), "Rewards screen did not close after proceed");
        }

        AutoSlayLog.ExitScreen("NRewardsScreen");
    }

    [HarmonyPatch(typeof(CardRewardScreenHandler), nameof(CardRewardScreenHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeCardRewardHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartCardRewardAsync(ct);
        return false;
    }

    private static async Task HandleSmartCardRewardAsync(CancellationToken ct)
    {
        AutoSlayLog.EnterScreen("NCardRewardSelectionScreen");
        NCardRewardSelectionScreen screen = AutoSlayer.GetCurrentScreen<NCardRewardSelectionScreen>();
        await Task.Delay(250, ct);

        List<NCardHolder> holders = UiHelper.FindAll<NCardHolder>(screen)
            .Where(h => h.CardModel != null)
            .ToList();
        if (holders.Count == 0)
        {
            AutoSlayLog.Warn("[Bench] No card holders found in card reward screen");
            return;
        }

        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        List<CardSnapshot> offered = holders.Select(h => StateReader.ToCardSnapshot(h.CardModel!, player: player)).ToList();

        NCardHolder? chosenHolder = null;
        bool wantSkip = false;
        bool draftExplored = false;
        double draftPropensity = 1.0;
        DraftRecommendationSummary? lastEval = null;

        if (player != null)
        {
            int actIndex = rs?.CurrentActIndex ?? 0;
            IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
            int postCombatHeal = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player));
            lastEval = DraftSynergyRanker.EvaluateAll(
                currentDeck: deck,
                offeredCards: offered,
                actIndex: actIndex,
                playerHp: player.Creature.CurrentHp,
                playerMaxHp: player.Creature.MaxHp,
                postCombatHeal: postCombatHeal,
                actBossId: StateReader.ReadBossId(rs),
                ascensionLevel: rs?.AscensionLevel ?? 0,
                currentRelicIds: player.Relics.Select(r => r.Id.Entry).ToList(),
                floor: rs?.TotalFloor ?? 0,
                gold: player.Gold,
                maxEnergy: player.MaxEnergy);

            ExplorationPick draftPick = new(0, false, 1.0);
            if (lastEval.RankedOptions.Count > 1 && BenchmarkConfig.ExploreEps > 0.0)
            {
                draftPick = BenchmarkConfig.SampleOverworldExploration(
                    lastEval.RankedOptions.Select(r => r.Score).ToList(),
                    "draft",
                    maxGapFromBest: 20,
                    maxTopK: 3);
            }
            var top = lastEval.RankedOptions.ElementAtOrDefault(draftPick.SelectedIndex) ?? lastEval.RankedOptions.FirstOrDefault();
            if (top != null && top.IsSkip)
            {
                wantSkip = true;
            }
            else if (top != null)
            {
                chosenHolder = holders.FirstOrDefault(h =>
                    string.Equals(h.CardModel!.Id.Entry, top.CardId, StringComparison.OrdinalIgnoreCase));
            }
            draftExplored = draftPick.Explored;
            draftPropensity = draftPick.Propensity;
        }

        string offersLog = lastEval != null
            ? string.Join(" | ", lastEval.RankedOptions.Select(r => r.IsSkip ? $"跳过={r.Score}" : $"{r.Title}({r.CardId})={r.Score}"))
            : string.Join(" | ", offered.Select(c => $"{c.Title}({c.Id})"));

        int draftSkipScore = lastEval?.RankedOptions.FirstOrDefault(r => r.IsSkip)?.Score ?? 0;
        var draftOffersAudit = lastEval != null
            ? lastEval.RankedOptions
                .Where(r => !r.IsSkip)
                .Select(r =>
                {
                    CardSnapshot? snapMatch = offered.FirstOrDefault(o =>
                        string.Equals(o.Id, r.CardId, StringComparison.OrdinalIgnoreCase));
                    return (object)new
                    {
                        id = r.CardId,
                        up = snapMatch?.IsUpgraded ?? false,
                        score = r.Score,
                        reason = r.OneLineReason
                    };
                })
                .ToArray()
            : offered.Select(o => (object)new
            {
                id = o.Id,
                up = o.IsUpgraded,
                score = 0,
                reason = ""
            }).ToArray();
        string draftBossId = StateReader.ReadBossId(rs) ?? "";

        if (wantSkip)
        {
            List<NCardRewardAlternativeButton> altBtns = UiHelper.FindAll<NCardRewardAlternativeButton>(screen);
            NCardRewardAlternativeButton? skipBtn = altBtns.LastOrDefault(b => b.Visible && b.IsEnabled);
            if (skipBtn != null)
            {
                BenchmarkAuditLogger.Record("draft", new
                {
                    boss_id = draftBossId,
                    hp = player?.Creature.CurrentHp ?? 0,
                    max_hp = player?.Creature.MaxHp ?? 0,
                    deck_size = lastEval?.DeckSize ?? 0,
                    cycle2_size = lastEval?.Cycle2Size ?? 0,
                    skip_score = draftSkipScore,
                    offers = draftOffersAudit,
                    chosen = "SKIP",
                    explored = draftExplored,
                    propensity = Math.Round(draftPropensity, 4)
                });
                AutoSlayLog.Action($"[Bench] DraftOffers: [{offersLog}] -> 跳过(SKIP){(draftExplored ? " [EXPLORE]" : "")}");
                await UiHelper.Click(skipBtn);
                await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(), ct, TimeSpan.FromSeconds(10), "Card reward screen did not close after skip");
                AutoSlayLog.ExitScreen("NCardRewardSelectionScreen");
                return;
            }
            // No skip button available on this screen; fall back to highest-scored non-skip card
            if (lastEval != null)
            {
                var bestCard = lastEval.RankedOptions.FirstOrDefault(r => !r.IsSkip);
                if (bestCard != null)
                {
                    chosenHolder = holders.FirstOrDefault(h =>
                        string.Equals(h.CardModel!.Id.Entry, bestCard.CardId, StringComparison.OrdinalIgnoreCase));
                }
            }
        }

        chosenHolder ??= holders[0];
        string chosenIdWithUp = chosenHolder.CardModel != null
            ? chosenHolder.CardModel.Id.Entry + (chosenHolder.CardModel.IsUpgraded ? "+" : "")
            : "?";
        BenchmarkAuditLogger.Record("draft", new
        {
            boss_id = draftBossId,
            hp = player?.Creature.CurrentHp ?? 0,
            max_hp = player?.Creature.MaxHp ?? 0,
            deck_size = lastEval?.DeckSize ?? 0,
            cycle2_size = lastEval?.Cycle2Size ?? 0,
            skip_score = draftSkipScore,
            offers = draftOffersAudit,
            chosen = chosenIdWithUp,
            explored = draftExplored,
            propensity = Math.Round(draftPropensity, 4)
        });
        string chosenTitle = SafeLoc(() => chosenHolder.CardModel!.Title, chosenHolder.CardModel?.Id.Entry ?? "?");
        AutoSlayLog.Action($"[Bench] DraftOffers: [{offersLog}] -> 抓:{chosenTitle}({chosenHolder.CardModel?.Id.Entry}){(draftExplored ? " [EXPLORE]" : "")}");
        chosenHolder.EmitSignal(NCardHolder.SignalName.Pressed, chosenHolder);
        await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(), ct, TimeSpan.FromSeconds(10), "Card reward screen did not close after selection");
        AutoSlayLog.ExitScreen("NCardRewardSelectionScreen");
    }

    // -------------------------------------------------------------------------
    // 6. Map Route Selection (RouteAnalyzer)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(MapScreenHandler), "SelectNextRoom")]
    [HarmonyPrefix]
    public static bool BeforeSelectNextRoom(NMapScreen mapScreen, ref NMapPoint? __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        ApplyInstantSpeed();

        try
        {
            List<NMapPoint> allPoints = UiHelper.FindAll<NMapPoint>(mapScreen);
            List<NMapPoint> travelable = allPoints.Where(mp => mp.IsEnabled && mp.Point != null).ToList();
            if (travelable.Count == 0)
            {
                __result = null;
                return false;
            }
            if (travelable.Count == 1)
            {
                __result = travelable[0];
                return false;
            }

            RunState? rs = RunManager.Instance.DebugOnlyGetState();
            Player? player = StateReader.GetLocalPlayer();
            BenchmarkAuditLogger.FlushPendingRest("");
            BenchmarkAuditLogger.InitRelicsIfNeeded(player);
            BenchmarkAuditLogger.CheckAndRecordRelicDelta(player, "map_route");
            if (rs == null || player == null || rs.Map is NullActMap)
            {
                __result = travelable[0];
                return false;
            }

            int currentRow = rs.VisitedMapCoords.Count == 0 ? -1 : rs.VisitedMapCoords[^1].row;
            var nodes = new List<MapNodeSnapshot>();
            foreach (MapPoint pt in rs.Map.GetAllMapPoints())
            {
                var children = pt.Children.Select(c => (c.coord.col, c.coord.row)).ToList();
                nodes.Add(new MapNodeSnapshot(pt.coord.col, pt.coord.row, MapKind(pt.PointType), children));
            }

            var nextCoords = travelable
                .Select(p => (p.Point.coord.col, p.Point.coord.row))
                .Distinct()
                .OrderBy(c => c.col)
                .ToList();

            IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
            RouteAnalysisSummary summary = RouteAnalyzer.Analyze(
                allNodes: nodes,
                nextCandidates: nextCoords,
                actIndex: rs.CurrentActIndex,
                currentRow: currentRow,
                playerHp: player.Creature.CurrentHp,
                playerMaxHp: player.Creature.MaxHp,
                gold: player.Gold,
                currentDeck: deck,
                relicCount: player.Relics.Count,
                ascensionLevel: rs.AscensionLevel);

            RouteBranchRecommendation? best = summary.Branches.FirstOrDefault();
            if (best != null)
            {
                NMapPoint? targetUi = travelable.FirstOrDefault(mp =>
                    mp.Point.coord.col == best.NextCol && mp.Point.coord.row == best.NextRow);
                if (targetUi != null)
                {
                    BenchmarkAuditLogger.Record("route", new
                    {
                        hp = player.Creature.CurrentHp,
                        max_hp = player.Creature.MaxHp,
                        gold = player.Gold,
                        elite_readiness = summary.EliteReadiness,
                        branches = summary.Branches.Select(b => new
                        {
                            col = b.NextCol,
                            row = b.NextRow,
                            kind = b.NextKind.ToString(),
                            score = b.Score,
                            bal_e = b.BalancedElites,
                            bal_r = b.BalancedRests,
                            bal_s = b.BalancedShops
                        }).ToArray(),
                        chosen = $"{best.NextCol},{best.NextRow}:{best.NextKind}"
                    });
                    AutoSlayLog.Info($"[Bench] RouteAnalyzer chose ({best.NextCol},{best.NextRow}) [{best.NextKind}] score={best.Score}");
                    __result = targetUi;
                    return false;
                }
            }

            __result = travelable[0];
            return false;
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer.Bench] SelectNextRoom fallback: {ex.Message}");
        }

        return true;
    }

    // -------------------------------------------------------------------------
    // 7. Rest Site Selection (RestSiteAnalyzer + Wuppy + MapLookahead)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(RestSiteRoomHandler), nameof(RestSiteRoomHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeRestSiteHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartRestSiteAsync(ct);
        return false;
    }

    private static async Task HandleSmartRestSiteAsync(CancellationToken ct)
    {
        AutoSlayLog.Action("[Bench] Waiting for rest site room");
        Node root = ((SceneTree)Engine.GetMainLoop()).Root;
        NRestSiteRoom room = await WaitHelper.ForNode<NRestSiteRoom>(root, "/root/Game/RootSceneContainer/Run/RoomContainer/RestSiteRoom", ct);
        List<NRestSiteButton> buttons = UiHelper.FindAll<NRestSiteButton>(room)
            .Where(b => b.Option.IsEnabled)
            .ToList();
        if (buttons.Count == 0)
        {
            AutoSlayLog.Warn("[Bench] No clickable rest site buttons found");
            return;
        }

        NRestSiteButton chosen = buttons[0];
        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        bool bossSoon = false;
        object[] restOptionsAudit = Array.Empty<object>();
        if (player != null && rs != null)
        {
            var optSnaps = buttons.Select(b => new RestSiteOptionSnapshot(
                b.Option.OptionId,
                SafeLoc(() => b.Option.Title.GetFormattedText(), b.Option.OptionId),
                SafeLoc(() => b.Option.Description.GetFormattedText(), ""),
                b.Option.IsEnabled)).ToList();

            var upgradable = player.Deck.Cards
                .Where(c => c.IsUpgradable)
                .Select(c => StateReader.ToCardSnapshot(c, computeUpgradeDelta: true))
                .ToList();

            bossSoon = rs.CurrentMapPoint != null && rs.CurrentMapPoint.coord.row >= 12;
            MapLookaheadSnapshot? mapLookahead = StateReader.ReadMapLookahead(rs);
            bool hasWuppy = StateReader.TryReadWuppyRelicHp(player, out int wuppyHp, out int wuppyMaxHp, out string wuppyTitle);
            int pumpkinCandleCharges = player.Relics
                .OfType<MegaCrit.Sts2.Core.Models.Relics.PumpkinCandle>()
                .FirstOrDefault()?.KindleCount ?? -1;
            bool hasUpgradedApotheosis = player.Deck.Cards.Any(c =>
                c.Id.Entry.Equals("APOTHEOSIS", StringComparison.OrdinalIgnoreCase) && c.IsUpgraded);

            RestSiteAnalysisSummary summary = RestSiteAnalyzer.Analyze(
                options: optSnaps,
                upgradableCards: upgradable,
                playerHp: player.Creature.CurrentHp,
                playerMaxHp: player.Creature.MaxHp,
                actIndex: rs.CurrentActIndex,
                bossSoon: bossSoon,
                petHp: hasWuppy ? wuppyHp : -1,
                petMaxHp: hasWuppy ? wuppyMaxHp : 0,
                petName: wuppyTitle,
                mapLookahead: mapLookahead,
                ascensionLevel: rs.AscensionLevel,
                pumpkinCandleCharges: pumpkinCandleCharges,
                hasUpgradedApotheosis: hasUpgradedApotheosis);

            restOptionsAudit = summary.RankedOptions
                .Select(o => (object)new { id = o.OptionId, score = o.Score })
                .ToArray();

            RestSiteOptionEvaluation? top = summary.RankedOptions.FirstOrDefault();
            if (top != null)
            {
                NRestSiteButton? match = buttons.FirstOrDefault(b =>
                    string.Equals(b.Option.OptionId, top.OptionId, StringComparison.OrdinalIgnoreCase));
                if (match != null) chosen = match;
            }
        }

        AutoSlayLog.Action($"[Bench] RestSiteAnalyzer selected {chosen.Option.OptionId}");
        await UiHelper.Click(chosen);

        NProceedButton proceedButton = room.ProceedButton;
        await WaitHelper.Until(() =>
            proceedButton.IsEnabled || (NOverlayStack.Instance != null && NOverlayStack.Instance.ScreenCount > 0),
            ct, TimeSpan.FromSeconds(10), "Rest site option did not respond");

        if (NOverlayStack.Instance != null && NOverlayStack.Instance.ScreenCount > 0)
        {
            if (string.Equals(chosen.Option.OptionId, "SMITH", StringComparison.OrdinalIgnoreCase))
            {
                BenchmarkAuditLogger.SetPendingRest(
                    player?.Creature.CurrentHp ?? 0,
                    player?.Creature.MaxHp ?? 0,
                    bossSoon,
                    restOptionsAudit,
                    chosen.Option.OptionId);
            }
            else
            {
                BenchmarkAuditLogger.Record("rest", new
                {
                    hp = player?.Creature.CurrentHp ?? 0,
                    max_hp = player?.Creature.MaxHp ?? 0,
                    boss_soon = bossSoon,
                    options = restOptionsAudit,
                    chosen = chosen.Option.OptionId,
                    upgraded_card = ""
                });
            }
            return;
        }

        BenchmarkAuditLogger.Record("rest", new
        {
            hp = player?.Creature.CurrentHp ?? 0,
            max_hp = player?.Creature.MaxHp ?? 0,
            boss_soon = bossSoon,
            options = restOptionsAudit,
            chosen = chosen.Option.OptionId,
            upgraded_card = ""
        });
        BenchmarkAuditLogger.CheckAndRecordRelicDelta(StateReader.GetLocalPlayer(), "rest_site");

        await UiHelper.Click(proceedButton);
    }

    // -------------------------------------------------------------------------
    // 8. Deck Upgrade & Deck Card Removal/Transform (ScoreCardForUpgrade / ScoreCardForRemoval)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(DeckUpgradeScreenHandler), nameof(DeckUpgradeScreenHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeDeckUpgradeHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartDeckUpgradeAsync(ct);
        return false;
    }

    private static async Task HandleSmartDeckUpgradeAsync(CancellationToken ct)
    {
        AutoSlayLog.EnterScreen("NDeckUpgradeSelectScreen");
        NDeckUpgradeSelectScreen screen = AutoSlayer.GetCurrentScreen<NDeckUpgradeSelectScreen>();
        List<NGridCardHolder> cards = UiHelper.FindAll<NGridCardHolder>(screen)
            .OrderByDescending(h => h.CardModel != null ? RestSiteAnalyzer.ScoreCardForUpgrade(StateReader.ToCardSnapshot(h.CardModel, computeUpgradeDelta: true)) : -1)
            .ToList();
        if (cards.Count == 0) return;

        int maxSelections = Math.Min(cards.Count, 5);
        var upgradedIds = new List<string>();
        for (int i = 0; i < maxSelections; i++)
        {
            if (!GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree()) break;
            Control? singlePrev = screen.GetNodeOrNull<Control>("%UpgradeSinglePreviewContainer");
            Control? multiPrev = screen.GetNodeOrNull<Control>("%UpgradeMultiPreviewContainer");
            if ((singlePrev != null && singlePrev.Visible) || (multiPrev != null && multiPrev.Visible)) break;

            NGridCardHolder best = cards[0];
            if (best.CardModel != null) upgradedIds.Add(best.CardModel.Id.Entry);
            string upTitle = SafeLoc(() => best.CardModel!.Title, best.CardModel?.Id.Entry ?? "?");
            AutoSlayLog.Action($"[Bench] Upgrading top card: {upTitle}({best.CardModel?.Id.Entry})");
            best.EmitSignal(NCardHolder.SignalName.Pressed, best);
            cards.RemoveAt(0);
            await Task.Delay(150, ct);
        }

        Control? visiblePreview = null;
        await WaitHelper.Until(() =>
        {
            Control? p1 = screen.GetNodeOrNull<Control>("%UpgradeSinglePreviewContainer");
            Control? p2 = screen.GetNodeOrNull<Control>("%UpgradeMultiPreviewContainer");
            if (p1 != null && p1.Visible) { visiblePreview = p1; return true; }
            if (p2 != null && p2.Visible) { visiblePreview = p2; return true; }
            return !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree();
        }, ct, TimeSpan.FromSeconds(5), "Upgrade preview did not appear");

        if (!GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree())
        {
            BenchmarkAuditLogger.FlushPendingRest(string.Join(",", upgradedIds));
            AutoSlayLog.ExitScreen("NDeckUpgradeSelectScreen");
            return;
        }

        NConfirmButton? confirmButton = visiblePreview?.GetNodeOrNull<NConfirmButton>("Confirm");
        if (confirmButton != null)
        {
            await WaitHelper.Until(() => confirmButton.IsEnabled, ct, TimeSpan.FromSeconds(5), "Upgrade confirm button did not become enabled");
            await UiHelper.Click(confirmButton);
            await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(), ct, TimeSpan.FromSeconds(10), "Upgrade screen did not close");
        }
        BenchmarkAuditLogger.FlushPendingRest(string.Join(",", upgradedIds));
        AutoSlayLog.ExitScreen("NDeckUpgradeSelectScreen");
    }

    [HarmonyPatch(typeof(DeckCardSelectScreenHandler), nameof(DeckCardSelectScreenHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeDeckCardSelectHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartDeckCardSelectAsync(ct);
        return false;
    }

    private static async Task HandleSmartDeckCardSelectAsync(CancellationToken ct)
    {
        AutoSlayLog.EnterScreen("NDeckCardSelectScreen");
        NDeckCardSelectScreen screen = AutoSlayer.GetCurrentScreen<NDeckCardSelectScreen>();
        List<NGridCardHolder> cards = new();
        await WaitHelper.Until(() =>
        {
            cards = UiHelper.FindAll<NGridCardHolder>(screen);
            return cards.Count > 0;
        }, ct, TimeSpan.FromSeconds(5), "No cards found in card select screen");

        await Task.Delay(150, ct);
        // Prioritize Curses -> Basic Strikes -> Basic Defends for removal/transform screens
        List<NGridCardHolder> sorted = cards
            .OrderByDescending(h => h.CardModel != null ? ShopAnalyzer.ScoreCardForRemoval(StateReader.ToCardSnapshot(h.CardModel)) : 0.0)
            .ToList();

        int maxSelections = Math.Min(sorted.Count, 5);
        var selected = new HashSet<NGridCardHolder>();
        Control? previewContainer;
        NConfirmButton? mainConfirm;

        for (int i = 0; i < maxSelections; i++)
        {
            previewContainer = screen.GetNodeOrNull<Control>("%PreviewContainer");
            mainConfirm = screen.GetNodeOrNull<NConfirmButton>("%Confirm");
            if ((previewContainer?.Visible ?? false) || (mainConfirm != null && mainConfirm.IsEnabled)) break;

            NGridCardHolder? next = sorted.FirstOrDefault(c => !selected.Contains(c));
            if (next == null) break;

            selected.Add(next);
            AutoSlayLog.Action($"[Bench] Selecting deck card for removal/transform: {next.CardModel?.Id.Entry}");
            next.EmitSignal(NCardHolder.SignalName.Pressed, next);
            await Task.Delay(150, ct);
        }

        previewContainer = screen.GetNodeOrNull<Control>("%PreviewContainer");
        mainConfirm = screen.GetNodeOrNull<NConfirmButton>("%Confirm");
        if ((previewContainer == null || !previewContainer.Visible) && mainConfirm != null && mainConfirm.IsEnabled)
        {
            await UiHelper.Click(mainConfirm);
            await Task.Delay(150, ct);
        }

        await WaitHelper.Until(() =>
        {
            previewContainer = screen.GetNodeOrNull<Control>("%PreviewContainer");
            return previewContainer?.Visible ?? false;
        }, ct, TimeSpan.FromSeconds(5), "Preview container did not appear");

        await Task.Delay(200, ct);
        NConfirmButton? confirmButton = previewContainer?.GetNodeOrNull<NConfirmButton>("%PreviewConfirm")
            ?? UiHelper.FindAll<NConfirmButton>(screen).FirstOrDefault(b => b.IsEnabled);

        if (confirmButton != null)
        {
            await WaitHelper.Until(() => confirmButton.IsEnabled, ct, TimeSpan.FromSeconds(5), "Card select confirm button not enabled");
            await UiHelper.Click(confirmButton);
            await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(), ct, TimeSpan.FromSeconds(10), "Card select screen did not close");
        }
        AutoSlayLog.ExitScreen("NDeckCardSelectScreen");
    }

    [HarmonyPatch(typeof(DeckTransformScreenHandler), nameof(DeckTransformScreenHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeDeckTransformHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartDeckTransformAsync(ct);
        return false;
    }

    private static async Task HandleSmartDeckTransformAsync(CancellationToken ct)
    {
        AutoSlayLog.EnterScreen("NDeckTransformSelectScreen");
        NDeckTransformSelectScreen screen = AutoSlayer.GetCurrentScreen<NDeckTransformSelectScreen>();
        NCardGrid? grid = UiHelper.FindFirst<NCardGrid>(screen);
        if (grid == null) return;

        Control? previewContainer = screen.GetNodeOrNull<Control>("%PreviewContainer");
        NConfirmButton? mainConfirmButton = screen.GetNodeOrNull<NConfirmButton>("Confirm");
        var selectedCards = new HashSet<NGridCardHolder>();

        for (int i = 0; i < 10; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (previewContainer?.Visible ?? false) break;
            if (mainConfirmButton != null && mainConfirmButton.IsEnabled)
            {
                await UiHelper.Click(mainConfirmButton);
                await Task.Delay(150, ct);
                await WaitHelper.Until(() => previewContainer?.Visible ?? false, ct, TimeSpan.FromSeconds(5), "Transform preview did not appear");
                break;
            }

            List<NGridCardHolder> avail = UiHelper.FindAll<NGridCardHolder>(screen)
                .Where(c => !selectedCards.Contains(c))
                .OrderByDescending(c => c.CardModel != null ? ShopAnalyzer.ScoreCardForRemoval(StateReader.ToCardSnapshot(c.CardModel)) : 0.0)
                .ToList();
            if (avail.Count == 0) break;

            NGridCardHolder next = avail[0];
            selectedCards.Add(next);
            AutoSlayLog.Action($"[Bench] Transforming weakest card: {next.CardModel?.Id.Entry}");
            grid.EmitSignal(NCardGrid.SignalName.HolderPressed, next);
            await Task.Delay(150, ct);
        }

        await WaitHelper.Until(() => previewContainer?.Visible ?? false, ct, TimeSpan.FromSeconds(5), "Transform preview did not appear");
        await Task.Delay(200, ct);
        NConfirmButton? previewConfirmButton = previewContainer?.GetNodeOrNull<NConfirmButton>("Confirm");
        if (previewConfirmButton != null)
        {
            await WaitHelper.Until(() => previewConfirmButton.IsEnabled, ct, TimeSpan.FromSeconds(5), "Transform confirm not enabled");
            await UiHelper.Click(previewConfirmButton);
            await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(), ct, TimeSpan.FromSeconds(10), "Transform screen did not close");
        }
        AutoSlayLog.ExitScreen("NDeckTransformSelectScreen");
    }

    // -------------------------------------------------------------------------
    // 9. Event Room Selection (EventAnalyzer + Zero-Cheat Event Combat)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(EventRoomHandler), nameof(EventRoomHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeEventRoomHandle(EventRoomHandler __instance, Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartEventRoomAsync(__instance, random, ct);
        return false;
    }

    private static async Task HandleSmartEventRoomAsync(EventRoomHandler handler, Rng random, CancellationToken ct)
    {
        const string roomPath = "/root/Game/RootSceneContainer/Run/RoomContainer/EventRoom";
        Node root = ((SceneTree)Engine.GetMainLoop()).Root;
        Node eventRoom = await WaitHelper.ForNode<Node>(root, roomPath, ct);
        BenchmarkAuditLogger.InitRelicsIfNeeded(StateReader.GetLocalPlayer());

        // Handle Ancient dialogue / FakeMerchant via original helper via reflection or direct check
        NAncientEventLayout? ancientLayout = UiHelper.FindFirst<NAncientEventLayout>(eventRoom);
        if (ancientLayout != null)
        {
            MethodInfo? ancientMethod = AccessTools.Method(typeof(EventRoomHandler), "HandleAncientEventDialogue");
            if (ancientMethod != null)
            {
                await (Task)ancientMethod.Invoke(handler, new object[] { ancientLayout, ct })!;
            }
        }
        else if (UiHelper.FindFirst<NFakeMerchant>(eventRoom) is NFakeMerchant fakeMerchant)
        {
            try
            {
                if (!fakeMerchant.Inventory.IsOpen && fakeMerchant.MerchantButton != null && fakeMerchant.MerchantButton.IsEnabled)
                {
                    await UiHelper.Click(fakeMerchant.MerchantButton);
                    await WaitHelper.Until(() => fakeMerchant.Inventory.IsOpen, ct, TimeSpan.FromSeconds(5), "FakeMerchant inventory did not open");
                    await Task.Delay(150, ct);
                }

                if (fakeMerchant.Inventory.IsOpen && fakeMerchant.Inventory.Inventory != null)
                {
                    for (int attempt = 0; attempt < 8; attempt++)
                    {
                        ct.ThrowIfCancellationRequested();
                        Player? p = StateReader.GetLocalPlayer();
                        RunState? rsFm = p?.RunState as RunState;
                        if (p == null || rsFm == null) break;

                        List<NMerchantSlot> stocked = fakeMerchant.Inventory.GetAllSlots()
                            .Where(s => s.Entry != null && s.Entry.IsStocked)
                            .ToList();
                        if (stocked.Count == 0) break;

                        var cands = new List<ShopItemCandidate>(stocked.Count);
                        for (int i = 0; i < stocked.Count; i++)
                        {
                            MerchantEntry entry = stocked[i].Entry;
                            if (entry is MerchantRelicEntry re && re.Model != null)
                            {
                                string rTitle = SafeLoc(() => re.Model.Title.GetFormattedText(), re.Model.Id.Entry);
                                string rDesc = SafeLoc(() => re.Model.DynamicDescription.GetFormattedText(), "");
                                cands.Add(new ShopItemCandidate(i, ShopItemKind.Relic, re.Model.Id.Entry, rTitle, entry.Cost, entry.EnoughGold, DescriptionText: rDesc));
                            }
                        }
                        if (cands.Count == 0) break;

                        IReadOnlyList<CardSnapshot> deckFm = StateReader.ReadPile(p.Deck);
                        int healFm = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(p), p.Creature.CurrentHp, p.Creature.MaxHp);
                        bool hasSealFm = p.Relics.Any(r => r.Id.Entry.Equals("SEAL_OF_GOLD", StringComparison.OrdinalIgnoreCase));
                        int thFm = ShopAnalyzer.GetBuyThreshold(rsFm.CurrentActIndex, rsFm.TotalFloor);
                        var evalsFm = ShopAnalyzer.EvaluateAllCandidates(
                            cands, deckFm, p.Gold, rsFm.CurrentActIndex, p.Creature.CurrentHp, p.Creature.MaxHp,
                            p.Potions.Count(), Math.Max(1, p.MaxPotionCount), healFm, StateReader.ReadBossId(rsFm), rsFm.AscensionLevel,
                            hasSealOfGold: hasSealFm, floor: rsFm.TotalFloor, maxEnergy: p.MaxEnergy,
                            currentRelicIds: p.Relics.Select(r => r.Id.Entry).ToList());
                        var bestFm = evalsFm.Where(e => e.IsAffordable && e.Score >= thFm).OrderByDescending(e => e.Score).FirstOrDefault();
                        if (bestFm == null || bestFm.Index < 0 || bestFm.Index >= stocked.Count) break;

                        AutoSlayLog.Action($"[Bench] FakeMerchant buying {bestFm.Kind}: {bestFm.Title} ({bestFm.Cost}g) - {bestFm.Reason}");
                        await stocked[bestFm.Index].Entry.OnTryPurchaseUnsynchronized(fakeMerchant.Inventory.Inventory);
                        await Task.Delay(150, ct);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[Sts2Trainer.Bench] FakeMerchant shop eval skipped: {ex.Message}");
            }
            finally
            {
                if (fakeMerchant.Inventory.IsOpen)
                {
                    fakeMerchant.Inventory.Close();
                    await Task.Delay(200, ct);
                }
            }

            NProceedButton? proceedBtn = null;
            await WaitHelper.Until(() =>
            {
                proceedBtn = UiHelper.FindFirst<NProceedButton>(fakeMerchant);
                return proceedBtn != null && proceedBtn.IsEnabled && proceedBtn.Visible;
            }, ct, TimeSpan.FromSeconds(10), "FakeMerchant proceed button not available");
            if (proceedBtn != null) await UiHelper.Click(proceedBtn);
            return;
        }
        else
        {
            await WaitHelper.Until(() => UiHelper.FindAll<NEventOptionButton>(eventRoom).Count > 0, ct, TimeSpan.FromSeconds(30), "Event options not loaded");
        }

        int iterations = 0;
        while (iterations < 30)
        {
            ct.ThrowIfCancellationRequested();
            RunState? rs = RunManager.Instance.DebugOnlyGetState();
            Player? player = rs != null ? (LocalContext.GetMe(rs) ?? rs.Players.FirstOrDefault()) : null;
            if ((player?.Creature.IsDead ?? false) || (rs?.IsGameOver ?? false))
            {
                BenchmarkConfig.WriteRunResult(rs, victory: false, outcome: "defeat");
                AutoSlayerQuitMethod?.Invoke(null, new object[] { 0 });
                return;
            }

            if (!GodotObject.IsInstanceValid(eventRoom) || !eventRoom.IsInsideTree())
            {
                if (rs != null && rs.CurrentRoomCount > 1 && rs.BaseRoom?.RoomType == RoomType.Event)
                {
                    await BenchmarkCombatDriver.RunRealCombatAsync(ct);
                    if ((player?.Creature.IsDead ?? false) || rs.IsGameOver)
                    {
                        BenchmarkConfig.WriteRunResult(rs, victory: false, outcome: "defeat");
                        AutoSlayerQuitMethod?.Invoke(null, new object[] { 0 });
                        return;
                    }
                    Node? resumed = root.GetNodeOrNull(roomPath);
                    if (resumed == null) break;
                    eventRoom = resumed;
                    await Task.Delay(300, ct);
                    if (!UiHelper.FindAll<NEventOptionButton>(eventRoom).Any(o => !o.Option.IsLocked)) break;
                    iterations++;
                    continue;
                }
                break;
            }

            List<NEventOptionButton> buttons = UiHelper.FindAll<NEventOptionButton>(eventRoom)
                .Where(o => !o.Option.IsLocked)
                .ToList();
            if (buttons.Count == 0) break;

            // Never click an option that explicitly kills the player if any non-lethal option exists
            List<NEventOptionButton> safeButtons = buttons
                .Where(o => o.Option.WillKillPlayer == null || o.Event.Owner == null || !o.Option.WillKillPlayer(o.Event.Owner))
                .ToList();
            if (safeButtons.Count > 0) buttons = safeButtons;

            NEventOptionButton choice = PickBestEventOption(buttons, player, rs, iterations);
            string evCn = SafeLoc(() => choice.Event.Title.GetFormattedText(), choice.Event.Id.Entry);
            AutoSlayLog.Action($"[Bench] EventAnalyzer chose {evCn}({choice.Event.Id.Entry}): {SafeLoc(() => choice.Option.Title.GetFormattedText(), "opt")}");

            var previousButtons = new HashSet<NEventOptionButton>(UiHelper.FindAll<NEventOptionButton>(eventRoom).Where(o => !o.Option.IsLocked));
            await UiHelper.Click(choice);

            if (choice.Option.IsProceed)
            {
                BenchmarkAuditLogger.CheckAndRecordRelicDelta(StateReader.GetLocalPlayer(), $"event:{choice.Event.Id.Entry}");
                if (player != null && !player.Creature.IsDead &&
                    string.Equals(choice.Event?.Id.Entry, "THE_ARCHITECT", StringComparison.OrdinalIgnoreCase))
                {
                    BenchmarkConfig.WriteRunResult(rs, victory: true, outcome: "victory");
                }
                await WaitHelper.Until(() => !GodotObject.IsInstanceValid(eventRoom) || !eventRoom.IsInsideTree() || (NMapScreen.Instance?.IsOpen ?? false), ct, TimeSpan.FromSeconds(5), "Event room did not close after proceed");
                break;
            }

            await WaitHelper.Until(() =>
            {
                if (NOverlayStack.Instance != null && NOverlayStack.Instance.ScreenCount > 0) return true;
                if (NMapScreen.Instance != null && NMapScreen.Instance.IsOpen) return true;
                if (!GodotObject.IsInstanceValid(eventRoom) || !eventRoom.IsInsideTree()) return true;
                if (CombatManager.Instance.IsInProgress) return true;
                var cur = UiHelper.FindAll<NEventOptionButton>(eventRoom).Where(o => !o.Option.IsLocked).ToList();
                return cur.Count == 0 || !previousButtons.SetEquals(cur);
            }, ct, TimeSpan.FromSeconds(5), "Event options did not change after choice");

            BenchmarkAuditLogger.CheckAndRecordRelicDelta(StateReader.GetLocalPlayer(), $"event:{choice.Event.Id.Entry}");
            if (NOverlayStack.Instance != null && NOverlayStack.Instance.ScreenCount > 0) break;

            if (CombatManager.Instance.IsInProgress)
            {
                await BenchmarkCombatDriver.RunRealCombatAsync(ct);
                if ((player?.Creature.IsDead ?? false) || (rs?.IsGameOver ?? false))
                {
                    BenchmarkConfig.WriteRunResult(rs, victory: false, outcome: "defeat");
                    AutoSlayerQuitMethod?.Invoke(null, new object[] { 0 });
                    return;
                }
                if (!GodotObject.IsInstanceValid(eventRoom) || !eventRoom.IsInsideTree()) break;
                await WaitHelper.Until(() =>
                    !GodotObject.IsInstanceValid(eventRoom) || !eventRoom.IsInsideTree() ||
                    (NMapScreen.Instance?.IsOpen ?? false) ||
                    (NOverlayStack.Instance != null && NOverlayStack.Instance.ScreenCount > 0) ||
                    UiHelper.FindAll<NEventOptionButton>(eventRoom).Any(o => !o.Option.IsLocked),
                    ct, TimeSpan.FromSeconds(10), "Event did not resume after combat");
                if (!GodotObject.IsInstanceValid(eventRoom) || !eventRoom.IsInsideTree()) break;
            }

            iterations++;
        }
    }

    private static NEventOptionButton PickBestEventOption(List<NEventOptionButton> buttons, Player? player, RunState? rs, int iteration)
    {
        // Guard against repeatable options causing loops: if we've iterated >= 4 times and a Proceed option exists, leave!
        NEventOptionButton? proceed = buttons.FirstOrDefault(b => b.Option.IsProceed);
        if (proceed != null && (buttons.Count == 1 || iteration >= 4))
        {
            return proceed;
        }

        if (player == null || rs == null) return buttons[0];

        var snapshots = new List<EventOptionSnapshot>(buttons.Count);
        for (int i = 0; i < buttons.Count; i++)
        {
            snapshots.Add(StateReader.ToEventOptionSnapshot(buttons[i].Event, buttons[i].Option, i));
        }

        IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
        int postCombatHeal = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player));
        string evTitle = SafeLoc(() => buttons[0].Event.Title.GetFormattedText(), buttons[0].Event.Id.Entry);
        EventAnalysisSummary analysis = EventAnalyzer.Analyze(
            eventTitle: evTitle,
            options: snapshots,
            playerHp: player.Creature.CurrentHp,
            playerMaxHp: player.Creature.MaxHp,
            gold: player.Gold,
            deckSize: player.Deck.Cards.Count,
            actIndex: rs.CurrentActIndex,
            currentDeck: deck,
            postCombatHeal: postCombatHeal,
            currentMaxEnergy: player.MaxEnergy,
            currentRelicIds: player.Relics.Select(r => r.Id.Entry).ToList(),
            floor: rs.TotalFloor,
            actBossId: StateReader.ReadBossId(rs));

        string eventOptionsLog = string.Join(" | ", analysis.RankedOptions.Select(o =>
        {
            EventOptionSnapshot? snap = (o.OptionIndex >= 0 && o.OptionIndex < snapshots.Count) ? snapshots[o.OptionIndex] : null;
            if (snap != null && !string.IsNullOrWhiteSpace(snap.LostRelicTitle) && !string.IsNullOrWhiteSpace(snap.RelicTitle))
            {
                return $"{o.Title}:交出[{snap.LostRelicTitle}]换[{snap.RelicTitle}]={o.Score}({o.RiskTag})";
            }
            return $"{o.Title}={o.Score}({o.RiskTag})";
        }));
        AutoSlayLog.Info($"[Bench] EventOffers [{evTitle}]: {eventOptionsLog}");

        var eligibleOptions = analysis.RankedOptions
            .Where(o => o.OptionIndex >= 0 && o.OptionIndex < buttons.Count && (proceed == null || o.Score >= 38))
            .ToList();
        ExplorationPick eventPick = new(0, false, 1.0);
        if (eligibleOptions.Count > 1 && BenchmarkConfig.ExploreEps > 0.0)
        {
            eventPick = BenchmarkConfig.SampleOverworldExploration(
                eligibleOptions.Select(o => o.Score).ToList(),
                $"event:{buttons[0].Event.Id.Entry}:{iteration}",
                maxGapFromBest: 22,
                maxTopK: 3);
        }

        NEventOptionButton selectedBtn = proceed ?? buttons[0];
        if (eligibleOptions.Count > 0)
        {
            EventOptionEvaluation pickedOpt = eligibleOptions[Math.Clamp(eventPick.SelectedIndex, 0, eligibleOptions.Count - 1)];
            selectedBtn = buttons[pickedOpt.OptionIndex];
        }

        BenchmarkAuditLogger.Record("event", new
        {
            event_id = buttons[0].Event.Id.Entry,
            hp = player.Creature.CurrentHp,
            max_hp = player.Creature.MaxHp,
            gold = player.Gold,
            options = analysis.RankedOptions.Select(o =>
            {
                EventOptionSnapshot? s = (o.OptionIndex >= 0 && o.OptionIndex < snapshots.Count) ? snapshots[o.OptionIndex] : null;
                return new
                {
                    title = o.Title,
                    score = o.Score,
                    lost_relic = s?.LostRelicId ?? "",
                    gain_relic = s?.RelicId ?? ""
                };
            }).ToArray(),
            chosen = SafeLoc(() => selectedBtn.Option.Title.GetFormattedText(), "opt"),
            explored = eventPick.Explored,
            propensity = Math.Round(eventPick.Propensity, 4)
        });

        return selectedBtn;
    }

    // -------------------------------------------------------------------------
    // 10. Shop Room Selection (ShopAnalyzer — including Card Removal!)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(ShopRoomHandler), nameof(ShopRoomHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeShopRoomHandle(ShopRoomHandler __instance, Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartShopRoomAsync(__instance, ct);
        return false;
    }

    private static async Task HandleSmartShopRoomAsync(ShopRoomHandler handler, CancellationToken ct)
    {
        await WaitHelper.Until(() => NMerchantRoom.Instance?.Visible ?? false, ct, null, "Merchant room not found");
        NMerchantRoom room = NMerchantRoom.Instance!;

        // StS2 mechanic: Throwing FoulPotion(s) at the Merchant BEFORE opening inventory awards +100 Gold per potion!
        Player? prePlayer = StateReader.GetLocalPlayer();
        int goldBefore = prePlayer?.Gold ?? 0;
        BenchmarkAuditLogger.InitRelicsIfNeeded(prePlayer);
        if (prePlayer != null)
        {
            List<PotionModel> foulPotions = prePlayer.Potions
                .Where(p => p.Id.Entry.Contains("FOUL_POTION", StringComparison.OrdinalIgnoreCase) && p.PassesCustomUsabilityCheck)
                .ToList();
            foreach (PotionModel fp in foulPotions)
            {
                AutoSlayLog.Action("[Bench] Throwing FOUL_POTION at Merchant for +100 Gold!");
                fp.EnqueueManualUse(null);
                BenchmarkConfig.PotionsUsed++;
                await Task.Delay(250, ct);
            }
        }

        room.OpenInventory();
        await Task.Delay(250, ct);

        var drainFn = ShopDrainField?.GetValue(handler) as Func<Task, CancellationToken, Task>;
        var shelfLedger = new Dictionary<NMerchantSlot, (string Kind, string Id, int Cost, int Score, bool Affordable, bool Bought)>();
        int shopExploredBuys = 0;

        for (int attempts = 0; attempts < 12; attempts++)
        {
            ct.ThrowIfCancellationRequested();
            Player? player = StateReader.GetLocalPlayer();
            RunState? rs = player?.RunState as RunState;
            if (player == null || rs == null) break;

            List<NMerchantSlot> allStocked = room.Inventory.GetAllSlots()
                .Where(s => s.Entry != null && s.Entry.IsStocked)
                .ToList();
            if (allStocked.Count == 0) break;

            var candidates = new List<ShopItemCandidate>(allStocked.Count);
            for (int i = 0; i < allStocked.Count; i++)
            {
                NMerchantSlot slot = allStocked[i];
                MerchantEntry entry = slot.Entry;
                if (slot is NMerchantCardRemoval)
                {
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.CardRemoval, "CARD_REMOVAL", "删牌服务", entry.Cost, entry.EnoughGold));
                }
                else if (entry is MerchantRelicEntry re && re.Model != null)
                {
                    string title = SafeLoc(() => re.Model.Title.GetFormattedText(), re.Model.Id.Entry);
                    string rawRelicDesc = SafeLoc(() => re.Model.DynamicDescription.GetFormattedText(), "");
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.Relic, re.Model.Id.Entry, title, entry.Cost, entry.EnoughGold, DescriptionText: rawRelicDesc));
                }
                else if (entry is MerchantCardEntry ce && ce.CreationResult?.Card != null)
                {
                    CardSnapshot cs = StateReader.ToCardSnapshot(ce.CreationResult.Card, player: player);
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.Card, cs.Id, cs.Title, entry.Cost, entry.EnoughGold, Card: cs));
                }
                else if (entry is MerchantPotionEntry pe && pe.Model != null)
                {
                    PotionSnapshot ps = StateReader.ToPotionSnapshot(pe.Model, player.Creature.MaxHp);
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.Potion, ps.Id, ps.Title, entry.Cost, entry.EnoughGold, Potion: ps));
                }
            }

            IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
            int postCombatHeal = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player));
            int maxPots = Math.Max(1, player.MaxPotionCount);
            bool hasSealOfGold = player.Relics.Any(r => r.Id.Entry.Equals("SEAL_OF_GOLD", StringComparison.OrdinalIgnoreCase));
            int buyThreshold = ShopAnalyzer.GetBuyThreshold(rs.CurrentActIndex, rs.TotalFloor);

            IReadOnlyList<ShopItemEvaluation> evals = ShopAnalyzer.EvaluateAllCandidates(
                items: candidates,
                currentDeck: deck,
                gold: player.Gold,
                actIndex: rs.CurrentActIndex,
                playerHp: player.Creature.CurrentHp,
                playerMaxHp: player.Creature.MaxHp,
                currentPotionCount: player.Potions.Count(),
                maxPotionSlots: maxPots,
                postCombatHeal: postCombatHeal,
                actBossId: StateReader.ReadBossId(rs),
                ascensionLevel: rs.AscensionLevel,
                hasSealOfGold: hasSealOfGold,
                floor: rs.TotalFloor,
                maxEnergy: player.MaxEnergy,
                currentRelicIds: player.Relics.Select(r => r.Id.Entry).ToList());

            foreach (ShopItemEvaluation ev in evals)
            {
                if (ev.Index >= 0 && ev.Index < allStocked.Count)
                {
                    NMerchantSlot slotRef = allStocked[ev.Index];
                    bool alreadyBought = shelfLedger.TryGetValue(slotRef, out var prev) && prev.Bought;
                    shelfLedger[slotRef] = (ev.Kind.ToString(), ev.Id, ev.Cost, ev.Score, ev.IsAffordable, alreadyBought);
                }
            }

            var shopAffordable = evals
                .Where(e => e.IsAffordable && e.Cost <= player.Gold && e.Score >= buyThreshold - (BenchmarkConfig.ExploreEps > 0.0 ? 10 : 0))
                .OrderByDescending(e => e.Score)
                .ToList();

            ShopItemEvaluation? bestEval = null;
            if (shopAffordable.Count > 0 && shopAffordable[0].Score >= buyThreshold)
            {
                ExplorationPick shopPick = new(0, false, 1.0);
                if (shopAffordable.Count > 1 && BenchmarkConfig.ExploreEps > 0.0)
                {
                    shopPick = BenchmarkConfig.SampleOverworldExploration(
                        shopAffordable.Select(e => e.Score).ToList(),
                        $"shop:{shopExploredBuys}:{player.Gold}",
                        maxGapFromBest: 18,
                        maxTopK: 3);
                }
                if (shopPick.Explored)
                {
                    shopExploredBuys++;
                }
                bestEval = shopAffordable[Math.Clamp(shopPick.SelectedIndex, 0, shopAffordable.Count - 1)];
            }

            if (bestEval == null || bestEval.Index < 0 || bestEval.Index >= allStocked.Count)
            {
                AutoSlayLog.Action("[Bench] ShopAnalyzer finished buying (saving remaining gold)");
                break;
            }

            NMerchantSlot buySlot = allStocked[bestEval.Index];
            if (shelfLedger.TryGetValue(buySlot, out var curLedger))
            {
                shelfLedger[buySlot] = curLedger with { Bought = true };
            }
            AutoSlayLog.Action($"[Bench] ShopAnalyzer buying {bestEval.Kind}: {bestEval.Title} ({bestEval.Cost}g) - {bestEval.Reason}");
            Task purchaseTask = buySlot.Entry.OnTryPurchaseUnsynchronized(room.Inventory.Inventory);
            if (drainFn != null)
            {
                await drainFn(purchaseTask, ct);
            }
            else
            {
                await purchaseTask;
            }
            await Task.Delay(150, ct);
        }

        int goldAfter = StateReader.GetLocalPlayer()?.Gold ?? goldBefore;
        BenchmarkAuditLogger.Record("shop", new
        {
            gold_before = goldBefore,
            gold_after = goldAfter,
            explored_buys = shopExploredBuys,
            items = shelfLedger.Values.Select(v => new
            {
                kind = v.Kind,
                id = v.Id,
                cost = v.Cost,
                score = v.Score,
                affordable = v.Affordable,
                bought = v.Bought
            }).ToArray()
        });
        BenchmarkAuditLogger.CheckAndRecordRelicDelta(StateReader.GetLocalPlayer(), "shop");

        NBackButton? backBtn = UiHelper.FindFirst<NBackButton>(room);
        if (backBtn != null)
        {
            await UiHelper.Click(backBtn);
            await Task.Delay(150, ct);
        }

        await UiHelper.Click(room.ProceedButton);
    }

    // -------------------------------------------------------------------------
    // 11. Crystal Sphere Clairvoyant Takeover (Module B1)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(CrystalSphereScreenHandler), nameof(CrystalSphereScreenHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeCrystalSphereHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled || !BenchmarkConfig.ClairvoyantMode) return true;
        __result = HandleClairvoyantCrystalSphereAsync(ct);
        return false;
    }

    private static async Task HandleClairvoyantCrystalSphereAsync(CancellationToken ct)
    {
        AutoSlayLog.EnterScreen("NCrystalSphereScreen");
        NCrystalSphereScreen screen = AutoSlayer.GetCurrentScreen<NCrystalSphereScreen>();
        await Task.Delay(350, ct);

        var mg = CrystalSphereClairvoyantHooks.GetMinigame(screen);
        int safety = 0;
        while (mg != null && mg.DivinationCount > 0 && safety < 24 && GodotObject.IsInstanceValid(screen) && screen.IsVisibleInTree())
        {
            ct.ThrowIfCancellationRequested();
            if (NOverlayStack.Instance?.Peek() is { } top && top != screen) break;

            var (w, h, isHidden, items) = CrystalSphereClairvoyantHooks.ReadGridState(mg);
            CrystalSphereMove? move = CrystalSphereSolver.ChooseNextMove(w, h, isHidden, items, mg.DivinationCount);
            if (move == null) break;

            string btnPath = move.UseBigTool ? "%BigDivinationButton" : "%SmallDivinationButton";
            NClickableControl? toolBtn = screen.GetNodeOrNull<NClickableControl>(btnPath);
            if (toolBtn != null && GodotObject.IsInstanceValid(toolBtn))
            {
                await UiHelper.Click(toolBtn);
                await Task.Delay(60, ct);
            }

            Control? cellContainer = screen.GetNodeOrNull<Control>("%Cells");
            NCrystalSphereCell? targetCell = cellContainer == null
                ? null
                : UiHelper.FindAll<NCrystalSphereCell>(cellContainer)
                    .FirstOrDefault(c => c.Entity != null && c.Entity.X == move.X && c.Entity.Y == move.Y);
            if (targetCell == null) break;

            int beforeCount = mg.DivinationCount;
            AutoSlayLog.Info($"[Bench.CS] {move.Reason} at ({move.X},{move.Y}) rem={beforeCount}");
            targetCell.EmitSignal(NClickableControl.SignalName.Released, targetCell);
            await WaitHelper.Until(
                () => mg.DivinationCount < beforeCount || !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(),
                ct, TimeSpan.FromSeconds(5), "Crystal sphere divination count did not decrement");
            await Task.Delay(120, ct);
            safety++;
        }

        NProceedButton? proceedButton = null;
        await WaitHelper.Until(() =>
        {
            proceedButton = screen.GetNodeOrNull<NProceedButton>("%ProceedButton");
            if (proceedButton != null && proceedButton.IsEnabled) return true;
            if (!GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree()) return true;
            IOverlayScreen? peek = NOverlayStack.Instance?.Peek();
            return peek != null && peek != screen;
        }, ct, TimeSpan.FromSeconds(15), "Crystal Sphere: neither proceed nor rewards appeared");

        if (NOverlayStack.Instance?.Peek() is { } topOverlay && topOverlay != screen)
        {
            AutoSlayLog.ExitScreen("NCrystalSphereScreen");
            return;
        }
        if (GodotObject.IsInstanceValid(screen) && screen.IsVisibleInTree() && proceedButton != null && proceedButton.IsEnabled)
        {
            await UiHelper.Click(proceedButton);
            await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree() || (NMapScreen.Instance?.IsVisibleInTree() ?? false),
                ct, TimeSpan.FromSeconds(10), "Crystal Sphere did not close after proceed");
            if (GodotObject.IsInstanceValid(screen) && screen.IsVisibleInTree() && (NMapScreen.Instance?.IsVisibleInTree() ?? false))
            {
                NOverlayStack.Instance?.Remove(screen);
            }
        }
        AutoSlayLog.ExitScreen("NCrystalSphereScreen");
    }

    // -------------------------------------------------------------------------
    // 12. Choose-A-Relic Screen Selection (RelicEvaluator, never random-skipping!)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(ChooseARelicScreenHandler), nameof(ChooseARelicScreenHandler.HandleAsync))]
    [HarmonyPrefix]
    public static bool BeforeChooseARelicHandle(Rng random, CancellationToken ct, ref Task __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;
        __result = HandleSmartChooseARelicAsync(ct);
        return false;
    }

    private static async Task HandleSmartChooseARelicAsync(CancellationToken ct)
    {
        AutoSlayLog.EnterScreen("NChooseARelicSelection");
        NChooseARelicSelection screen = AutoSlayer.GetCurrentScreen<NChooseARelicSelection>();
        await Task.Delay(150, ct);

        List<NRelicBasicHolder> holders = UiHelper.FindAll<NRelicBasicHolder>(screen)
            .Where(h => h.Relic?.Model != null)
            .ToList();

        if (holders.Count == 0)
        {
            List<NClickableControl> fallback = UiHelper.FindAll<NClickableControl>(screen);
            if (fallback.Count > 0) await UiHelper.Click(fallback[0]);
            AutoSlayLog.ExitScreen("NChooseARelicSelection");
            return;
        }

        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        IReadOnlyList<CardSnapshot> deck = player != null ? StateReader.ReadPile(player.Deck) : Array.Empty<CardSnapshot>();
        int heal = player != null ? StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player)) : 0;

        var ranked = holders
            .Select(h =>
            {
                RelicModel rm = h.Relic.Model;
                string rawDesc = SafeLoc(() => rm.DynamicDescription.GetFormattedText(), "");
                string title = SafeLoc(() => rm.Title.GetFormattedText(), rm.Id.Entry);
                int score = RelicEvaluator.ScoreRelic(
                    rm.Id.Entry, title, rawDesc, deck,
                    rs?.CurrentActIndex ?? 0,
                    player?.Creature.CurrentHp ?? 80,
                    player?.Creature.MaxHp ?? 80,
                    heal,
                    player?.MaxEnergy ?? 3,
                    player?.Relics.Select(r => r.Id.Entry).ToList(),
                    rs?.TotalFloor ?? 0,
                    player?.Gold ?? 0,
                    StateReader.ReadBossId(rs));
                return (Holder: h, Model: rm, Score: score);
            })
            .OrderByDescending(x => x.Score)
            .ToList();

        ExplorationPick relicPick = new(0, false, 1.0);
        if (ranked.Count > 1 && BenchmarkConfig.ExploreEps > 0.0)
        {
            relicPick = BenchmarkConfig.SampleOverworldExploration(
                ranked.Select(x => x.Score).ToList(),
                "choose_relic",
                maxGapFromBest: 22,
                maxTopK: 3);
        }
        var best = ranked[Math.Clamp(relicPick.SelectedIndex, 0, ranked.Count - 1)];

        BenchmarkAuditLogger.Record("choose_relic", new
        {
            options = ranked.Select(x => new { id = x.Model.Id.Entry, score = x.Score }).ToArray(),
            chosen = best.Model.Id.Entry,
            explored = relicPick.Explored,
            propensity = Math.Round(relicPick.Propensity, 4)
        });
        AutoSlayLog.Action($"[Bench] RelicEvaluator picked {best.Model.Id.Entry} (score={best.Score}){(relicPick.Explored ? " [EXPLORE]" : "")}");
        await UiHelper.Click(best.Holder);
        await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(), ct, TimeSpan.FromSeconds(10), "ChooseARelic screen did not close");
        BenchmarkAuditLogger.CheckAndRecordRelicDelta(StateReader.GetLocalPlayer(), "choose_relic");
        AutoSlayLog.ExitScreen("NChooseARelicSelection");
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static RouteNodeKind MapKind(MapPointType type) => type switch
    {
        MapPointType.Unknown => RouteNodeKind.Unknown,
        MapPointType.Shop => RouteNodeKind.Shop,
        MapPointType.Treasure => RouteNodeKind.Treasure,
        MapPointType.RestSite => RouteNodeKind.RestSite,
        MapPointType.Monster => RouteNodeKind.Monster,
        MapPointType.Elite => RouteNodeKind.Elite,
        MapPointType.Boss => RouteNodeKind.Boss,
        MapPointType.Ancient => RouteNodeKind.Ancient,
        _ => RouteNodeKind.Other
    };

    private static string SafeLoc(Func<string> getter, string fallback)
    {
        try
        {
            string val = getter();
            return string.IsNullOrWhiteSpace(val) ? fallback : val;
        }
        catch
        {
            return fallback;
        }
    }
}
