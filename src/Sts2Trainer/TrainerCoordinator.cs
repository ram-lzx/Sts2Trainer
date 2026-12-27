using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.AI;
using Sts2Trainer.Core;
using Sts2Trainer.Sandbox;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.Telemetry;
using Sts2Trainer.UI;

namespace Sts2Trainer;

/// <summary>
/// Central lifecycle coordinator wiring RunManager, CombatManager & CombatHistory
/// to the Tactical Turn Solver HUD, ML Telemetry Logger, Catalog Exporter, and Replay Sandbox.
/// </summary>
public sealed class TrainerCoordinator
{
    public static TrainerCoordinator Instance { get; } = new();

    private readonly ReplaySandboxController _sandbox = new();
    private readonly UndoSandboxController _undo = new();
    private readonly CombatAiSession _combatAiSession = new();
    private CombatHudOverlay? _combatHud;
    private CombatState? _activeCombatState;
    private PlayerCombatState? _subscribedPcs;
    private int _lastAutoAiTurnNumber = -1;
    private CancellationTokenSource? _combatAiCts;

    private int _combatStartHp;
    private string _currentEncounter = "unknown";
    private int _currentFloor;
    private bool _combatWonFlag;
    private int _loggedCardPlayCursor;
    private int _combatStepCounter;
    private readonly Dictionary<int, List<string>> _enemyIntentHistory = new();
    private int _lastRecordedIntentRound = -1;

    public TurnPlanOption? LastPrimaryPlan { get; private set; }
    public string? LastPreferredHeadbuttCardId { get; private set; }

    private PendingTurnRecord? _pendingTurn;

    private sealed class PendingTurnRecord
    {
        public string CombatGroupId { get; init; } = string.Empty;
        public int AttemptId { get; init; }
        public int Round { get; init; }
        public int Turn { get; init; }
        public int HpStart { get; init; }
        public int CardPlayStartIndex { get; init; }
        public List<string> StartingHand { get; init; } = new();
        public List<PlayedCardEvent> PlayedEvents { get; } = new();
        public List<string> CardsPlayed { get; set; } = new();
        public int EnergyWasted { get; set; }
        public int IncomingDamage { get; set; }
        public int BlockEnd { get; set; }
        public int Overblock { get; set; }
        public bool PlayBeforeDraw { get; set; }
        public bool UsedDraw { get; set; }
        public bool UsedStatusOrBuff { get; set; }
        public bool PlayerPhaseClosed { get; set; }
    }

    private TrainerCoordinator() { }

    public void Initialize()
    {
        RunManager.Instance.RunStarted += OnRunStarted;
        CombatManager.Instance.CombatBegan += OnCombatBegan;
        CombatManager.Instance.StateTracker.CombatStateChanged += OnCombatStateChanged;
        CombatManager.Instance.History.Changed += OnCombatHistoryChanged;
        CombatManager.Instance.TurnStarted += OnTurnStarted;
        CombatManager.Instance.AboutToSwitchToEnemyTurn += OnAboutToSwitchToEnemyTurn;
        CombatManager.Instance.CombatWon += OnCombatWon;
        CombatManager.Instance.CombatEnded += OnCombatEnded;
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;

        Log.Info("[Sts2Trainer] Coordinator subscribed to RunManager, CombatManager, CombatHistory & Settings events.");
    }

    private void OnSettingsChanged(TrainerSettingsData settings)
    {
        if (!settings.EnableCombat)
        {
            DetachCombatHud();
        }
        else if (_activeCombatState != null && CombatManager.Instance.IsInProgress)
        {
            AttachCombatHud();
            RefreshHud(_activeCombatState);
        }
        if (!settings.EnableInGameHighlights)
        {
            InGameHighlighter.ClearHandHighlights(NCombatRoom.Instance?.Ui?.Hand);
        }
    }

    private void OnRunStarted(RunState runState)
    {
        try
        {
            GameCatalogExporter.EnsureExportedOnce();

            // Do NOT wipe attempt history or fork a new JSONL file during an in-flight Replay or Undo reload!
            if (_sandbox.IsReloadingReplay || _undo.IsUndoing)
            {
                Log.Info("[Sts2Trainer] Preserving telemetry file and replay history across combat replay/undo.");
                return;
            }

            _sandbox.Tracker.Clear();
            _undo.ClearHistory();
            _combatAiSession.Reset();
            Player? player = StateReader.GetLocalPlayer();
            string charName = player?.Character.Id.Entry ?? "Unknown";
            RunTelemetryLogger.Instance.StartNewRun(charName, runState.AscensionLevel, runState.GameMode.ToString());
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnRunStarted error: {ex.Message}");
        }
    }

    private void OnCombatBegan(CombatState combatState)
    {
        try
        {
            GameCatalogExporter.EnsureExportedOnce();
            _activeCombatState = combatState;
            _combatWonFlag = false;
            _pendingTurn = null;
            _loggedCardPlayCursor = CombatManager.Instance.History.CardPlaysFinished.Count();
            _combatStepCounter = 0;
            _lastAutoAiTurnNumber = -1;
            _enemyIntentHistory.Clear();
            _lastRecordedIntentRound = -1;
            SubscribePlayerPhase(combatState);

            if (!_undo.IsUndoing)
            {
                _undo.AttachToCurrentRun(clearHistory: true);
                _combatAiSession.Reset();
            }

            CombatSnapshot? snap = StateReader.TryReadCombat(combatState);
            if (snap != null)
            {
                _combatStartHp = snap.PlayerHp;
                _currentEncounter = snap.EncounterId;
                _currentFloor = snap.Floor;
                _sandbox.Tracker.OnCombatEntered(snap.EncounterId, snap.Floor, snap.PlayerHp);
            }

            AttachCombatHud();
            RefreshHud(combatState);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnCombatBegan error: {ex.Message}");
        }
    }

    private void OnCombatHistoryChanged()
    {
        try
        {
            if (_undo.IsUndoing || _activeCombatState == null || !CombatManager.Instance.IsInProgress)
            {
                return;
            }

            List<CardPlayFinishedEntry> finished = CombatManager.Instance.History.CardPlaysFinished.ToList();
            if (finished.Count < _loggedCardPlayCursor)
            {
                _loggedCardPlayCursor = 0;
            }

            if (finished.Count <= _loggedCardPlayCursor)
            {
                return;
            }

            CombatSnapshot? snap = StateReader.TryReadCombat(_activeCombatState);
            if (snap == null)
            {
                _loggedCardPlayCursor = finished.Count;
                return;
            }

            DefenseOutcome def = CombatDamageCalculator.SimulateEndOfTurnDefense(
                snap.PlayerBlock, snap.PlayerPowers, snap.Enemies, ostyHp: snap.OstyHp);
            List<string> handIdsAfter = snap.Hand.Select(c => c.Id).ToList();
            var enemiesAliveAfter = new List<object>();
            foreach (Creature enemy in _activeCombatState.Enemies)
            {
                if (!enemy.IsAlive || enemy.Monster == null) continue;
                enemiesAliveAfter.Add(new
                {
                    id = enemy.Monster.Id.Entry,
                    hp = enemy.CurrentHp,
                    max_hp = enemy.MaxHp,
                    block = enemy.Block
                });
            }

            for (int i = _loggedCardPlayCursor; i < finished.Count; i++)
            {
                CardPlayFinishedEntry entry = finished[i];
                CardSnapshot cardSnap = StateReader.ToCardSnapshot(entry.CardPlay.Card);
                string? targetId = entry.CardPlay.Target?.Monster?.Id.Entry;

                _pendingTurn?.PlayedEvents.Add(new PlayedCardEvent(
                    cardSnap.Id, cardSnap.Title, cardSnap.Category, cardSnap.Roles, cardSnap.Cost, snap.Energy));

                _combatStepCounter++;
                RunTelemetryLogger.Instance.LogActionStep(
                    combatGroupId: _sandbox.Tracker.CombatGroupId,
                    attemptId: _sandbox.Tracker.CurrentAttemptNumber,
                    encounter: snap.EncounterId,
                    floor: snap.Floor,
                    round: snap.RoundNumber,
                    stepIndex: _combatStepCounter,
                    cardId: cardSnap.Id,
                    cardTitle: cardSnap.Title,
                    cardRoles: cardSnap.FormatShortRoleTags(),
                    targetId: targetId,
                    playerHp: snap.PlayerHp,
                    playerBlock: snap.PlayerBlock,
                    energyAfter: snap.Energy,
                    starsAfter: snap.Stars,
                    handIdsAfter: handIdsAfter,
                    drawCountAfter: snap.DrawPile.Count,
                    discardCountAfter: snap.DiscardPile.Count,
                    incomingDamageAfter: def.TotalIncomingRaw + def.DisintegrationDamage,
                    enemiesAliveAfter: enemiesAliveAfter);
            }

            _loggedCardPlayCursor = finished.Count;
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnCombatHistoryChanged error: {ex.Message}");
        }
    }

    private void OnTurnStarted(CombatState combatState)
    {
        try
        {
            if (_undo.IsUndoing || combatState.CurrentSide != CombatSide.Player)
            {
                return;
            }

            CombatSnapshot? snap = StateReader.TryReadCombat(combatState);
            if (snap == null) return;

            FlushPendingTurn(snap.PlayerHp);
            CancelCombatAi();
            _combatHud?.SetAiAdvice(null);

            _pendingTurn = new PendingTurnRecord
            {
                CombatGroupId = _sandbox.Tracker.CombatGroupId,
                AttemptId = _sandbox.Tracker.CurrentAttemptNumber,
                Round = snap.RoundNumber,
                Turn = snap.TurnNumber,
                HpStart = snap.PlayerHp,
                CardPlayStartIndex = CombatManager.Instance.History.CardPlaysFinished.Count(),
                StartingHand = snap.Hand.Select(c => c.Title).ToList()
            };

            RefreshHud(combatState);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnTurnStarted error: {ex.Message}");
        }
    }

    private void OnAboutToSwitchToEnemyTurn(CombatState combatState)
    {
        try
        {
            if (_pendingTurn == null) return;
            CombatSnapshot? snap = StateReader.TryReadCombat(combatState);
            if (snap == null) return;

            DefenseOutcome def = CombatDamageCalculator.SimulateEndOfTurnDefense(
                snap.PlayerBlock, snap.PlayerPowers, snap.Enemies, ostyHp: snap.OstyHp);

            // Ensure any cards played right before turn end are captured
            if (_pendingTurn.PlayedEvents.Count == 0)
            {
                int startIndex = _pendingTurn.CardPlayStartIndex;
                foreach (CardPlayFinishedEntry entry in CombatManager.Instance.History.CardPlaysFinished.Skip(startIndex))
                {
                    CardSnapshot cs = StateReader.ToCardSnapshot(entry.CardPlay.Card);
                    _pendingTurn.PlayedEvents.Add(new PlayedCardEvent(cs.Id, cs.Title, cs.Category, cs.Roles, cs.Cost, snap.Energy));
                }
            }

            _pendingTurn.CardsPlayed = _pendingTurn.PlayedEvents.Select(e => e.Title).ToList();
            _pendingTurn.EnergyWasted = Math.Max(0, snap.Energy);
            _pendingTurn.IncomingDamage = def.TotalIncomingRaw + def.DisintegrationDamage;
            _pendingTurn.BlockEnd = def.EffectiveEndBlock;
            _pendingTurn.Overblock = def.Overblock;
            _pendingTurn.PlayBeforeDraw = TurnSequencingAnalyzer.HasPlayBeforeDrawPattern(_pendingTurn.PlayedEvents);
            _pendingTurn.UsedDraw = _pendingTurn.PlayedEvents.Any(e => e.Roles.HasFlag(CardRoles.Draw));
            _pendingTurn.UsedStatusOrBuff = _pendingTurn.PlayedEvents.Any(e =>
                e.Roles.HasFlag(CardRoles.Weak) ||
                e.Roles.HasFlag(CardRoles.Vulnerable) ||
                e.Roles.HasFlag(CardRoles.StrengthDown) ||
                e.Roles.HasFlag(CardRoles.OtherDebuff) ||
                e.Roles.HasFlag(CardRoles.BuffScaling));
            _pendingTurn.PlayerPhaseClosed = true;
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnAboutToSwitchToEnemyTurn error: {ex.Message}");
        }
    }

    private void OnCombatStateChanged(CombatState combatState)
    {
        try
        {
            _activeCombatState = combatState;
            if (Benchmark.BenchmarkConfig.IsEnabled) return;
            if (_undo.IsUndoing) return;
            RefreshHud(combatState);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnCombatStateChanged error: {ex.Message}");
        }
    }

    private void OnCombatWon(CombatRoom room) => _combatWonFlag = true;

    private void OnCombatEnded(CombatRoom room)
    {
        try
        {
            if (_sandbox.IsReloadingReplay || _undo.IsUndoing)
            {
                UnsubscribePlayerPhase();
                DetachCombatHud();
                _activeCombatState = null;
                return;
            }

            CombatState? state = room?.CombatState ?? _activeCombatState;
            CombatSnapshot? snap = StateReader.TryReadCombat(state);
            int endHp = snap?.PlayerHp ?? _combatStartHp;
            int rounds = snap?.RoundNumber ?? (_pendingTurn?.Round ?? 1);

            if (_pendingTurn != null && !_pendingTurn.PlayerPhaseClosed && state != null)
            {
                OnAboutToSwitchToEnemyTurn(state);
            }
            FlushPendingTurn(endHp);

            int totalPlayed = CombatManager.Instance.History.CardPlaysFinished.Count();
            RunTelemetryLogger.Instance.LogCombatEnd(
                combatGroupId: _sandbox.Tracker.CombatGroupId,
                attemptId: _sandbox.Tracker.CurrentAttemptNumber,
                encounter: _currentEncounter,
                floor: _currentFloor,
                rounds: rounds,
                hpStart: _combatStartHp,
                hpEnd: endHp,
                cardsPlayedTotal: totalPlayed,
                victory: _combatWonFlag);

            UnsubscribePlayerPhase();
            _undo.Detach();
            _undo.ClearHistory();
            _combatAiSession.Reset();
            _enemyIntentHistory.Clear();
            _lastRecordedIntentRound = -1;
            DetachCombatHud();
            _activeCombatState = null;
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnCombatEnded error: {ex.Message}");
        }
    }

    private void FlushPendingTurn(int currentPlayerHp)
    {
        if (_pendingTurn == null) return;

        RunTelemetryLogger.Instance.LogTurnSummary(
            combatGroupId: _pendingTurn.CombatGroupId,
            attemptId: _pendingTurn.AttemptId,
            encounter: _currentEncounter,
            floor: _currentFloor,
            round: _pendingTurn.Round,
            turn: _pendingTurn.Turn,
            startingHand: _pendingTurn.StartingHand,
            cardsPlayed: _pendingTurn.CardsPlayed,
            energyWasted: _pendingTurn.EnergyWasted,
            incomingDamage: _pendingTurn.IncomingDamage,
            blockEnd: _pendingTurn.BlockEnd,
            overblock: _pendingTurn.Overblock,
            hpStart: _pendingTurn.HpStart,
            hpEnd: currentPlayerHp,
            playBeforeDraw: _pendingTurn.PlayBeforeDraw,
            usedDraw: _pendingTurn.UsedDraw,
            usedStatusOrBuff: _pendingTurn.UsedStatusOrBuff);

        _pendingTurn = null;
    }

    private void AttachCombatHud()
    {
        DetachCombatHud();

        if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableCombat)
        {
            return;
        }

        Node? parent = (Node?)NCombatRoom.Instance ?? NGame.Instance;
        if (parent == null || !GodotObject.IsInstanceValid(parent)) return;

        _combatHud = new CombatHudOverlay(
            onUndoClicked: HandleUndoHotkey,
            onReplayClicked: HandleReplayHotkey,
            onAskAiClicked: () => HandleAskCombatAi(bypassCache: true));
        parent.AddChild(_combatHud.RootNode);
    }

    private void SubscribePlayerPhase(CombatState combatState)
    {
        UnsubscribePlayerPhase();
        Player? me = StateReader.GetLocalPlayer(combatState);
        if (me?.PlayerCombatState != null)
        {
            _subscribedPcs = me.PlayerCombatState;
            _subscribedPcs.PlayerTurnPhaseChanged += OnPlayerTurnPhaseChanged;
        }
    }

    private void UnsubscribePlayerPhase()
    {
        if (_subscribedPcs != null)
        {
            _subscribedPcs.PlayerTurnPhaseChanged -= OnPlayerTurnPhaseChanged;
            _subscribedPcs = null;
        }
    }

    private void OnPlayerTurnPhaseChanged()
    {
        try
        {
            if (Benchmark.BenchmarkConfig.IsEnabled) return;
            if (_undo.IsUndoing) return;
            if (_subscribedPcs == null || _activeCombatState == null) return;
            if (_subscribedPcs.Phase != PlayerTurnPhase.Play) return;

            int turnNum = _subscribedPcs.TurnNumber;
            if (turnNum == _lastAutoAiTurnNumber) return;
            _lastAutoAiTurnNumber = turnNum;

            // Refresh local HUD now that opening hand draw + auto-pre-play effects are 100% done.
            RefreshHud(_activeCombatState);

            if (ModSettingsStore.Instance.EnableCombat &&
                ModSettingsStore.Instance.EnableAiCoach &&
                ModSettingsStore.Instance.AutoQueryCombatTurnStart)
            {
                HandleAskCombatAi(bypassCache: false);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] OnPlayerTurnPhaseChanged error: {ex.Message}");
        }
    }

    private void DetachCombatHud()
    {
        CancelCombatAi();
        LastPrimaryPlan = null;
        LastPreferredHeadbuttCardId = null;
        InGameHighlighter.ClearHandHighlights(NCombatRoom.Instance?.Ui?.Hand);
        if (_combatHud == null) return;
        _combatHud.Dispose();
        _combatHud = null;
    }

    private CombatSnapshot? ReadCombatWithHistory(CombatState combatState)
    {
        CombatSnapshot? snap = StateReader.TryReadCombat(combatState, SnapshotEnemyIntentHistory());
        if (snap == null) return null;

        if (snap.RoundNumber != _lastRecordedIntentRound && snap.Enemies.Count > 0)
        {
            _lastRecordedIntentRound = snap.RoundNumber;
            foreach (EnemyCombatSnapshot e in snap.Enemies)
            {
                if (string.IsNullOrWhiteSpace(e.IntentSummary)) continue;
                if (!_enemyIntentHistory.TryGetValue(e.Index, out List<string>? hist))
                {
                    hist = new List<string>();
                    _enemyIntentHistory[e.Index] = hist;
                }
                hist.Add(e.IntentSummary);
                if (hist.Count > 4) hist.RemoveAt(0);
            }
            snap = StateReader.TryReadCombat(combatState, SnapshotEnemyIntentHistory());
        }

        return snap;
    }

    private IReadOnlyDictionary<int, IReadOnlyList<string>> SnapshotEnemyIntentHistory()
    {
        var copy = new Dictionary<int, IReadOnlyList<string>>(_enemyIntentHistory.Count);
        foreach (var kv in _enemyIntentHistory)
        {
            copy[kv.Key] = kv.Value.ToArray();
        }
        return copy;
    }

    private void HandleAskCombatAi(bool bypassCache)
    {
        if (_activeCombatState == null || _combatHud == null || !_combatHud.IsValid) return;

        CombatSnapshot? snap = ReadCombatWithHistory(_activeCombatState);
        if (snap == null) return;

        CombatSolutionSummary localSol = TurnPlanSolver.Solve(snap);
        int actionCount = _undo.RecordedStepCount;
        var (messages, currentUserTurnMsg) = _combatAiSession.BuildMessages(snap, localSol, actionCount);

        string handSig = string.Join(",", snap.Hand.Select(c => c.Id));
        string cacheKey = $"combat_mt|{snap.EncounterId}|R{snap.RoundNumber}|A{actionCount}|E{snap.Energy}|B{snap.PlayerBlock}|{handSig}";

        CancelCombatAi();
        _combatAiCts = new CancellationTokenSource();
        CombatHudOverlay hudRef = _combatHud;
        int capturedRound = snap.RoundNumber;

        AiCoachClient.Instance.RequestMultiTurnStreamingAdvice(
            messages,
            cacheKey,
            _combatAiCts.Token,
            onUiUpdate: text => { if (hudRef.IsValid) hudRef.SetAiAdvice(text); },
            onCompleted: finalText => _combatAiSession.CommitTurn(capturedRound, actionCount, currentUserTurnMsg, finalText),
            bypassCache: bypassCache);
    }

    private void CancelCombatAi()
    {
        _combatAiCts?.Cancel();
        _combatAiCts?.Dispose();
        _combatAiCts = null;
    }

    private void RefreshHud(CombatState combatState)
    {
        if (!ModSettingsStore.Instance.EnableCombat || _combatHud == null || !_combatHud.IsValid) return;

        CombatSnapshot? snap = ReadCombatWithHistory(combatState);
        if (snap == null) return;

        CombatSolutionSummary solution = TurnPlanSolver.Solve(snap);
        TurnPlanOption? primary = solution.RecommendedPlans.FirstOrDefault();
        LastPrimaryPlan = primary;
        if (!string.IsNullOrEmpty(primary?.PreferredHeadbuttCardId))
        {
            LastPreferredHeadbuttCardId = primary.PreferredHeadbuttCardId;
        }
        _combatHud.UpdateSolution(solution, _sandbox.Tracker.Attempts);
        InGameHighlighter.ApplyHandPlanHighlights(NCombatRoom.Instance?.Ui?.Hand, primary);
    }

    public void HandleToggleHudHotkey()
    {
        if (_combatHud == null || !_combatHud.IsValid) return;
        _combatHud.ToggleExpanded();
        if (_activeCombatState != null) RefreshHud(_activeCombatState);
    }

    public void HandleUndoHotkey()
    {
        if (_activeCombatState == null || !CombatManager.Instance.IsInProgress) return;
        if (_sandbox.IsReloadingReplay || _undo.IsUndoing) return;
        TaskHelper.RunSafely(RunUndoAsync());
    }

    private async System.Threading.Tasks.Task RunUndoAsync()
    {
        CancelCombatAi();
        var (ok, remainingSteps, msg) = await _undo.TryUndoLastActionAsync();
        if (ok)
        {
            _combatAiSession.RollbackToActionCount(remainingSteps);
            _lastAutoAiTurnNumber = -1;
            CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
            if (cs != null)
            {
                _activeCombatState = cs;
                SubscribePlayerPhase(cs);
                RefreshHud(cs);
            }
        }
        if (_combatHud != null && _combatHud.IsValid)
        {
            _combatHud.ShowStatusToast(msg);
        }
    }

    public void HandleReplayHotkey()
    {
        if (_activeCombatState == null || !CombatManager.Instance.IsInProgress) return;
        if (_sandbox.IsReloadingReplay || _undo.IsUndoing) return;
        int totalPlayed = CombatManager.Instance.History.CardPlaysFinished.Count();
        TaskHelper.RunSafely(RunReplayAsync(_activeCombatState, totalPlayed));
    }

    private async System.Threading.Tasks.Task RunReplayAsync(CombatState? state, int totalPlayed)
    {
        string status = await _sandbox.TryReloadCurrentCombatAsync(state, totalPlayed);
        if (_combatHud != null && _combatHud.IsValid)
        {
            _combatHud.ShowStatusToast(status);
        }
    }
}
