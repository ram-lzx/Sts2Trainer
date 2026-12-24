using System;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using Sts2Trainer.Core;
using Sts2Trainer.State;
using Sts2Trainer.Telemetry;

namespace Sts2Trainer.Sandbox;

/// <summary>
/// Safe singleplayer combat replay controller (triggered via HUD button or optional F9).
/// Follows the game's official Transition.FadeOut -> CleanUp(graceful: true) -> SetUpSavedSingleplayer -> LoadRun -> FadeIn flow
/// while guarding Tracker & Telemetry against being wiped by the internal RunStarted event during reload.
/// </summary>
public sealed class ReplaySandboxController
{
    public ReplayAttemptTracker Tracker { get; } = new();

    private bool _isReloading;

    /// <summary>
    /// True while a replay reload is in flight so TrainerCoordinator does not reset the run log or attempt history.
    /// </summary>
    public bool IsReloadingReplay => _isReloading;

    public async Task<string> TryReloadCurrentCombatAsync(CombatState? currentCombat, int cardsPlayedSoFar)
    {
        if (_isReloading)
        {
            return "重演加载中，请稍候...";
        }

        if (!CombatManager.Instance.IsInProgress || currentCombat == null)
        {
            return "当前不在战斗中，无法重演";
        }

        if (!RunManager.Instance.IsSingleplayerOrFakeMultiplayer)
        {
            return "联机模式下已禁用战斗重演";
        }

        if (!SaveManager.Instance.HasRunSave)
        {
            return "未找到当前局存档，无法重演";
        }

        CombatSnapshot? snap = StateReader.TryReadCombat(currentCombat);
        if (snap == null)
        {
            return "读取战斗状态失败，取消重演";
        }

        _isReloading = true;
        try
        {
            ReplayAttemptRecord record = Tracker.RecordAttempt(
                endHp: snap.PlayerHp,
                roundsPlayed: snap.RoundNumber,
                cardsPlayed: cardsPlayedSoFar,
                outcomeNote: "Replay");

            RunTelemetryLogger.Instance.LogReplayTriggered(
                Tracker.CombatGroupId,
                snap.EncounterId,
                snap.Floor,
                record.AttemptNumber,
                record.HpLost);

            ReadSaveResult<SerializableRun> saveResult = SaveManager.Instance.LoadRunSave();
            SerializableRun? serializableRun = saveResult.SaveData;
            if (serializableRun == null)
            {
                Log.Warn("[Sts2Trainer] Replay aborted: SaveData is null.");
                return "存档读取为空，重演取消";
            }

            Log.Info($"[Sts2Trainer] Replay #{record.AttemptNumber} triggered for {snap.EncounterId} (HP lost before reload: {record.HpLost}).");

            if (NGame.Instance != null)
            {
                await NGame.Instance.Transition.FadeOut();
            }

            RunManager.Instance.CleanUp(graceful: true);
            RunState runState = RunState.FromSerializable(serializableRun);
            await RunManager.Instance.SetUpSavedSingleplayer(runState, serializableRun);

            if (NGame.Instance != null)
            {
                NGame.Instance.ReactionContainer.InitializeNetworking(new NetSingleplayerGameService());
                await NGame.Instance.LoadRun(runState, serializableRun.PreFinishedRoom);
                await NGame.Instance.Transition.FadeIn();
            }

            return $"已重演本战 (记录 #{record.AttemptNumber})";
        }
        catch (Exception ex)
        {
            Log.Error($"[Sts2Trainer] Replay failed: {ex}");
            return $"重演失败: {ex.Message}";
        }
        finally
        {
            _isReloading = false;
        }
    }
}
