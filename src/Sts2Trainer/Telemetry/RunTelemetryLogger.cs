using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;

namespace Sts2Trainer.Telemetry;

/// <summary>
/// Appends ML-ready structured JSONL run telemetry to %APPDATA%\Sts2Trainer\runs\
/// covering run_start, draft_decision (full context), action_step (per-card trace),
/// turn_summary, combat_end, and replay_triggered (grouped by combat_group_id).
/// </summary>
public sealed class RunTelemetryLogger
{
    public static RunTelemetryLogger Instance { get; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _sync = new();
    private readonly string _runsDir;
    private string? _currentRunFile;

    private RunTelemetryLogger()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _runsDir = Path.Combine(appData, "Sts2Trainer", "runs");
    }

    public string RunsDirectory => _runsDir;

    public void StartNewRun(string character, int ascension, string gameMode)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled)
        {
            return;
        }

        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(_runsDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                _currentRunFile = Path.Combine(_runsDir, $"run_{stamp}.jsonl");
                WriteEventUnlocked(new
                {
                    @event = "run_start",
                    timestamp = DateTimeOffset.Now.ToString("O"),
                    character,
                    ascension,
                    game_mode = gameMode
                });
            }
            catch (Exception ex)
            {
                Log.Warn($"[Sts2Trainer] Failed to initialize telemetry file: {ex.Message}");
            }
        }
    }

    public void LogDraftDecision(
        int actIndex,
        string actBossId,
        int floor,
        int hp,
        int maxHp,
        int gold,
        int deckSize,
        IReadOnlyList<string> deckIds,
        IReadOnlyList<string> relicIds,
        IReadOnlyList<string> potionIds,
        IReadOnlyList<string> offeredIds,
        IReadOnlyList<string> offeredTitles,
        string chosenId,
        string chosen,
        string chosenRoles,
        bool skipped)
    {
        WriteEvent(new
        {
            @event = "draft_decision",
            timestamp = DateTimeOffset.Now.ToString("O"),
            act_index = actIndex,
            act_boss_id = actBossId,
            floor,
            hp,
            max_hp = maxHp,
            gold,
            deck_size = deckSize,
            deck_ids = deckIds,
            relic_ids = relicIds,
            potion_ids = potionIds,
            offered_ids = offeredIds,
            offered = offeredTitles,
            chosen_id = chosenId,
            chosen,
            chosen_roles = chosenRoles,
            skipped
        });
    }

    public void LogActionStep(
        string combatGroupId,
        int attemptId,
        string encounter,
        int floor,
        int round,
        int stepIndex,
        string cardId,
        string cardTitle,
        string cardRoles,
        string? targetId,
        int playerHp,
        int playerBlock,
        int energyAfter,
        int starsAfter,
        IReadOnlyList<string> handIdsAfter,
        int drawCountAfter,
        int discardCountAfter,
        int incomingDamageAfter,
        IReadOnlyList<object> enemiesAliveAfter)
    {
        WriteEvent(new
        {
            @event = "action_step",
            timestamp = DateTimeOffset.Now.ToString("O"),
            combat_group_id = combatGroupId,
            attempt_id = attemptId,
            encounter,
            floor,
            round,
            step_index = stepIndex,
            card_id = cardId,
            card_title = cardTitle,
            card_roles = cardRoles,
            target_id = targetId,
            player_hp = playerHp,
            player_block = playerBlock,
            energy_after = energyAfter,
            stars_after = starsAfter,
            hand_ids_after = handIdsAfter,
            draw_count_after = drawCountAfter,
            discard_count_after = discardCountAfter,
            incoming_damage_after = incomingDamageAfter,
            enemies_alive_after = enemiesAliveAfter
        });
    }

    public void LogTurnSummary(
        string combatGroupId,
        int attemptId,
        string encounter,
        int floor,
        int round,
        int turn,
        IReadOnlyList<string> startingHand,
        IReadOnlyList<string> cardsPlayed,
        int energyWasted,
        int incomingDamage,
        int blockEnd,
        int overblock,
        int hpStart,
        int hpEnd,
        bool playBeforeDraw,
        bool usedDraw,
        bool usedStatusOrBuff)
    {
        WriteEvent(new
        {
            @event = "turn_summary",
            timestamp = DateTimeOffset.Now.ToString("O"),
            combat_group_id = combatGroupId,
            attempt_id = attemptId,
            encounter,
            floor,
            round,
            turn,
            starting_hand = startingHand,
            cards_played = cardsPlayed,
            energy_wasted = energyWasted,
            incoming_damage = incomingDamage,
            block_end = blockEnd,
            overblock,
            hp_start = hpStart,
            hp_end = hpEnd,
            hp_lost = Math.Max(0, hpStart - hpEnd),
            play_before_draw = playBeforeDraw,
            used_draw = usedDraw,
            used_status_or_buff = usedStatusOrBuff
        });
    }

    public void LogCombatEnd(
        string combatGroupId,
        int attemptId,
        string encounter,
        int floor,
        int rounds,
        int hpStart,
        int hpEnd,
        int cardsPlayedTotal,
        bool victory)
    {
        WriteEvent(new
        {
            @event = "combat_end",
            timestamp = DateTimeOffset.Now.ToString("O"),
            combat_group_id = combatGroupId,
            attempt_id = attemptId,
            encounter,
            floor,
            rounds,
            hp_start = hpStart,
            hp_end = hpEnd,
            hp_lost = Math.Max(0, hpStart - hpEnd),
            cards_played_total = cardsPlayedTotal,
            victory
        });
    }

    public void LogReplayTriggered(
        string combatGroupId,
        string encounter,
        int floor,
        int attemptNumber,
        int hpLostBeforeReload)
    {
        WriteEvent(new
        {
            @event = "replay_triggered",
            timestamp = DateTimeOffset.Now.ToString("O"),
            combat_group_id = combatGroupId,
            encounter,
            floor,
            attempt_number = attemptNumber,
            hp_lost_before_reload = hpLostBeforeReload
        });
    }

    private void WriteEvent(object payload)
    {
        lock (_sync)
        {
            try
            {
                if (_currentRunFile == null)
                {
                    Directory.CreateDirectory(_runsDir);
                    string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    _currentRunFile = Path.Combine(_runsDir, $"run_{stamp}.jsonl");
                }

                WriteEventUnlocked(payload);
            }
            catch (Exception ex)
            {
                Log.Warn($"[Sts2Trainer] Telemetry write failed: {ex.Message}");
            }
        }
    }

    private void WriteEventUnlocked(object payload)
    {
        if (_currentRunFile == null)
        {
            return;
        }

        string line = JsonSerializer.Serialize(payload, JsonOptions);
        File.AppendAllText(_currentRunFile, line + Environment.NewLine, Utf8NoBom);
    }
}
