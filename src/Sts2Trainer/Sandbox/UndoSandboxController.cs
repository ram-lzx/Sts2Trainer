using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using Sts2Trainer.State;

namespace Sts2Trainer.Sandbox;

/// <summary>
/// Deterministic single-step (and multi-step) Undo controller for singleplayer combat.
/// Records every player-driven combat action (PlayCard / UsePotion / DiscardPotion / EndTurn)
/// and every secondary PlayerChoice (Headbutt / Armaments / Discard / Exhaust / Discovery / Scry)
/// since the start of the current combat. On Undo, reloads the start-of-combat SerializableRun
/// behind a brief FadeOut and fast-replays steps [0 .. N-1] via the engine's deterministic action queue.
/// </summary>
public sealed class UndoSandboxController
{
    public sealed record RecordedStep(
        INetAction NetAction,
        int ChoiceCountBeforeStep,
        string Label);

    private readonly List<RecordedStep> _steps = new();
    private readonly List<(uint ChoiceId, NetPlayerChoiceResult Result)> _choices = new();
    private Dictionary<uint, NetPlayerChoiceResult> _fastForwardChoices = new();

    private ActionQueueSet? _subscribedQueue;
    private PlayerChoiceSynchronizer? _subscribedChoices;

    /// <summary>
    /// True during the entire reload + fast-forward undo window (guards TrainerCoordinator from wiping session/telemetry).
    /// </summary>
    public bool IsUndoing { get; private set; }

    /// <summary>
    /// True while replaying steps [0..N-1]; consumed by UndoChoiceHooks to auto-resolve secondary card selection prompts.
    /// </summary>
    public static bool IsFastForwardingUndo { get; private set; }

    private static UndoSandboxController? _activeInstance;

    public int RecordedStepCount => _steps.Count;

    public UndoSandboxController()
    {
        _activeInstance = this;
    }

    public static bool HasFastForwardChoice(uint choiceId)
    {
        return _activeInstance != null && _activeInstance._fastForwardChoices.ContainsKey(choiceId);
    }

    public static bool TryConsumeFastForwardChoice(uint choiceId, out NetPlayerChoiceResult result)
    {
        if (_activeInstance != null && _activeInstance._fastForwardChoices.TryGetValue(choiceId, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Attaches event listeners to the active RunManager's ActionQueueSet and PlayerChoiceSynchronizer.
    /// Safe to call repeatedly across reloads.
    /// </summary>
    public void AttachToCurrentRun(bool clearHistory)
    {
        Detach();

        if (clearHistory && !IsUndoing)
        {
            _steps.Clear();
            _choices.Clear();
        }

        try
        {
            ActionQueueSet? q = RunManager.Instance.ActionQueueSet;
            if (q != null)
            {
                _subscribedQueue = q;
                _subscribedQueue.ActionEnqueued += OnActionEnqueued;
            }

            PlayerChoiceSynchronizer? pcs = RunManager.Instance.PlayerChoiceSynchronizer;
            if (pcs != null)
            {
                _subscribedChoices = pcs;
                _subscribedChoices.PlayerChoiceReceived += OnPlayerChoiceReceived;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] UndoSandboxController.AttachToCurrentRun error: {ex.Message}");
        }
    }

    public void Detach()
    {
        if (_subscribedQueue != null)
        {
            _subscribedQueue.ActionEnqueued -= OnActionEnqueued;
            _subscribedQueue = null;
        }
        if (_subscribedChoices != null)
        {
            _subscribedChoices.PlayerChoiceReceived -= OnPlayerChoiceReceived;
            _subscribedChoices = null;
        }
    }

    public void ClearHistory()
    {
        if (IsUndoing) return;
        _steps.Clear();
        _choices.Clear();
    }

    private void OnActionEnqueued(GameAction action)
    {
        if (IsUndoing || IsFastForwardingUndo) return;
        if (!CombatManager.Instance.IsInProgress) return;
        if (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer) return;

        // Only record player-initiated combat actions; hook/enemy actions regenerate deterministically.
        if (action is not (PlayCardAction or UsePotionAction or DiscardPotionGameAction or EndPlayerTurnAction))
        {
            return;
        }

        try
        {
            if (!action.RecordableToReplay) return;
            INetAction net = action.ToNetAction();
            string label = action switch
            {
                PlayCardAction => "出牌",
                UsePotionAction => "用药水",
                DiscardPotionGameAction => "弃药水",
                EndPlayerTurnAction => "结束回合",
                _ => "操作"
            };
            _steps.Add(new RecordedStep(net, _choices.Count, label));
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] Undo record action failed: {ex.Message}");
        }
    }

    private void OnPlayerChoiceReceived(Player player, uint choiceId, NetPlayerChoiceResult result)
    {
        if (IsUndoing || IsFastForwardingUndo) return;
        if (!CombatManager.Instance.IsInProgress) return;
        int existingIdx = _choices.FindIndex(x => x.ChoiceId == choiceId);
        if (existingIdx >= 0)
        {
            _choices[existingIdx] = (choiceId, result);
        }
        else
        {
            _choices.Add((choiceId, result));
        }
    }

    /// <summary>
    /// Deterministically undoes the last player action by reloading the start-of-combat save
    /// and fast-forwarding actions [0 .. N-1]. Supports repeated consecutive undos.
    /// </summary>
    public async Task<(bool Succeeded, int RemainingSteps, string Message)> TryUndoLastActionAsync()
    {
        if (IsUndoing)
        {
            return (false, _steps.Count, "正在撤销上一步，请稍候...");
        }

        if (!CombatManager.Instance.IsInProgress)
        {
            return (false, 0, "当前不在战斗中，无法撤销");
        }

        if (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer)
        {
            return (false, _steps.Count, "联机模式下已禁用撤销一步");
        }

        if (!SaveManager.Instance.HasRunSave)
        {
            return (false, _steps.Count, "未找到当前局存档，无法撤销");
        }

        if (_steps.Count == 0)
        {
            return (false, 0, "已在第1回合开局，无可撤销步骤");
        }

        try
        {
            if (RunManager.Instance.ActionExecutor.IsRunning)
            {
                return (false, _steps.Count, "请等待当前出牌动画结算后再撤销");
            }
            if (NOverlayStack.Instance != null && NOverlayStack.Instance.ScreenCount > 0)
            {
                return (false, _steps.Count, "请先关闭当前选牌弹窗后再撤销");
            }
        }
        catch { }

        ReadSaveResult<SerializableRun> saveResult = SaveManager.Instance.LoadRunSave();
        SerializableRun? serializableRun = saveResult.SaveData;
        if (serializableRun == null)
        {
            return (false, _steps.Count, "读取存档为空，取消撤销");
        }

        RecordedStep dropped = _steps[_steps.Count - 1];
        List<RecordedStep> targetSteps = _steps.Take(_steps.Count - 1).ToList();
        // PlayerChoiceSynchronizer choiceIds are monotonically increasing across the ENTIRE run (never reset per combat!).
        // Slice chronologically by recorded choice count instead of comparing choiceId values against count!
        List<(uint ChoiceId, NetPlayerChoiceResult Result)> targetChoiceList = _choices
            .Take(Math.Min(Math.Max(0, dropped.ChoiceCountBeforeStep), _choices.Count))
            .ToList();
        var targetChoices = targetChoiceList.ToDictionary(x => x.ChoiceId, x => x.Result);

        IsUndoing = true;
        IsFastForwardingUndo = true;
        _fastForwardChoices = targetChoices;

        Log.Info($"[Sts2Trainer] Undo 1 step: dropping '{dropped.Label}', fast-forwarding {targetSteps.Count} prior step(s) with {targetChoices.Count} choice(s).");

        try
        {
            if (NGame.Instance != null)
            {
                await NGame.Instance.Transition.FadeOut();
            }

            Detach();
            RunManager.Instance.CleanUp(graceful: true);
            RunState runState = RunState.FromSerializable(serializableRun);
            await RunManager.Instance.SetUpSavedSingleplayer(runState, serializableRun);

            if (NGame.Instance != null)
            {
                NGame.Instance.ReactionContainer.InitializeNetworking(new NetSingleplayerGameService());
                await NGame.Instance.LoadRun(runState, serializableRun.PreFinishedRoom);
            }

            // Wait for combat and opening Turn 1 draw to reach PlayerTurnPhase.Play
            bool ready = await WaitForPlayerPlayPhaseAsync(timeoutMs: 10000);
            if (!ready)
            {
                Log.Warn("[Sts2Trainer] Undo fast-forward timed out waiting for Turn 1 Play phase.");
                return (false, 0, "撤销重载超时，已停留在开局");
            }

            // Replay steps [0 .. N-1] at accelerated TimeScale while hidden behind FadeOut
            if (targetSteps.Count > 0)
            {
                Engine.TimeScale = 4.0;
                int replayed = 0;

                foreach (RecordedStep step in targetSteps)
                {
                    if (!CombatManager.Instance.IsInProgress) break;

                    bool phaseOk = await WaitForActionSlotAsync(timeoutMs: 8000);
                    if (!phaseOk || !CombatManager.Instance.IsInProgress) break;

                    CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
                    Player? me = StateReader.GetLocalPlayer(cs);
                    if (cs == null || me == null) break;

                    int prevRound = cs.RoundNumber;
                    GameAction ga = step.NetAction.ToGameAction(me);
                    RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(ga);
                    replayed++;

                    // Allow queue pickup then wait until the action and any chained triggers settle
                    await Task.Delay(35);
                    bool idle = await WaitForQueueIdleAsync(timeoutMs: 8000);
                    if (!idle)
                    {
                        Log.Warn($"[Sts2Trainer] Undo fast-forward WaitForQueueIdle timed out on step {replayed}/{targetSteps.Count} ({step.Label}).");
                        return (false, replayed, $"撤销快进在第 {replayed} 步超时，已停留在当前局面");
                    }

                    if (step.NetAction is NetEndPlayerTurnAction)
                    {
                        await WaitForNextRoundPlayPhaseAsync(prevRound, timeoutMs: 10000);
                    }
                }

                Log.Info($"[Sts2Trainer] Undo fast-forward replayed {replayed}/{targetSteps.Count} step(s).");
            }

            // Preserve the truncated step/choice stack so consecutive Undos work immediately
            _steps.Clear();
            _steps.AddRange(targetSteps);
            _choices.Clear();
            _choices.AddRange(targetChoiceList);

            AttachToCurrentRun(clearHistory: false);

            return (true, targetSteps.Count, $"已撤销上一步({dropped.Label}) · 当前剩余 {targetSteps.Count} 步");
        }
        catch (Exception ex)
        {
            Log.Error($"[Sts2Trainer] Undo failed: {ex}");
            return (false, _steps.Count, $"撤销异常: {ex.Message}");
        }
        finally
        {
            Engine.TimeScale = 1.0;
            IsFastForwardingUndo = false;
            _fastForwardChoices = new Dictionary<uint, NetPlayerChoiceResult>();

            try
            {
                if (NGame.Instance != null)
                {
                    await NGame.Instance.Transition.FadeIn();
                }
            }
            catch { }

            IsUndoing = false;
        }
    }

    private static async Task<bool> WaitForPlayerPlayPhaseAsync(int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (CombatManager.Instance.IsInProgress)
            {
                CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
                Player? me = StateReader.GetLocalPlayer(cs);
                if (me?.PlayerCombatState != null &&
                    me.PlayerCombatState.Phase == PlayerTurnPhase.Play &&
                    !RunManager.Instance.ActionExecutor.IsRunning &&
                    RunManager.Instance.ActionQueueSet.IsEmpty)
                {
                    return true;
                }
            }
            await Task.Delay(25);
        }
        return false;
    }

    private static async Task<bool> WaitForActionSlotAsync(int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (!CombatManager.Instance.IsInProgress) return false;
            CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
            Player? me = StateReader.GetLocalPlayer(cs);
            if (me?.PlayerCombatState?.Phase == PlayerTurnPhase.Play &&
                !CombatManager.Instance.PlayerActionsDisabled &&
                !RunManager.Instance.ActionExecutor.IsRunning &&
                RunManager.Instance.ActionQueueSet.IsEmpty)
            {
                return true;
            }
            await Task.Delay(20);
        }
        return false;
    }

    private static async Task<bool> WaitForQueueIdleAsync(int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (!CombatManager.Instance.IsInProgress) return true;
            if (!RunManager.Instance.ActionExecutor.IsRunning && RunManager.Instance.ActionQueueSet.IsEmpty)
            {
                return true;
            }
            await Task.Delay(20);
        }
        return false;
    }

    private static async Task WaitForNextRoundPlayPhaseAsync(int previousRound, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (!CombatManager.Instance.IsInProgress) return;
            CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
            Player? me = StateReader.GetLocalPlayer(cs);
            if (cs != null && cs.RoundNumber > previousRound &&
                me?.PlayerCombatState?.Phase == PlayerTurnPhase.Play &&
                !RunManager.Instance.ActionExecutor.IsRunning &&
                RunManager.Instance.ActionQueueSet.IsEmpty)
            {
                return;
            }
            await Task.Delay(25);
        }
    }
}
