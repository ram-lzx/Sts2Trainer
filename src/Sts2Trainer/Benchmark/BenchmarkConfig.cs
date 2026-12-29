using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.State;

namespace Sts2Trainer.Benchmark;

/// <summary>
/// Environment-variable-gated configuration and telemetry recorder for headless seeded benchmarking.
/// Strictly dormant (IsEnabled == false) during all normal gameplay and Steam Workshop usage.
/// </summary>
public static class BenchmarkConfig
{
    public static string? Seed { get; } = Environment.GetEnvironmentVariable("STS2TRAINER_BENCH_SEED")?.Trim();
    public static string CharacterId { get; } = ReadEnvOrDefault("STS2TRAINER_BENCH_CHAR", "IRONCLAD").ToUpperInvariant();
    public static int AscensionLevel { get; } = ReadNonNegIntEnvOrDefault("STS2TRAINER_BENCH_ASCENSION", 0);
    public static ulong WorkerPlayerId { get; } = ReadUlongEnvOrDefault("STS2TRAINER_BENCH_WORKER_UID", 0UL);
    public static bool UnlockNeow { get; } = ReadEnvOrDefault("STS2TRAINER_BENCH_NO_NEOW", "0") != "1";
    public static bool ClairvoyantMode { get; } = ReadEnvOrDefault("STS2TRAINER_BENCH_CLAIRVOYANT", "0") == "1";
    public static bool CombatSlEnabled { get; } = ReadBoolEnvOrDefault("STS2TRAINER_BENCH_COMBAT_SL", ClairvoyantMode);
    public static double ExploreEps { get; } = Math.Clamp(ReadNonNegFloatEnvOrDefault("STS2TRAINER_BENCH_EXPLORE_EPS", 0.0f), 0.0f, 0.5f);
    public static double ExploreTemp { get; } = Math.Max(1.0f, ReadFloatEnvOrDefault("STS2TRAINER_BENCH_EXPLORE_TEMP", 12.0f));
    public static string? OutputPath { get; } = Environment.GetEnvironmentVariable("STS2TRAINER_BENCH_OUT")?.Trim();
    public static string? LogFile { get; } = Environment.GetEnvironmentVariable("STS2TRAINER_BENCH_LOG")?.Trim();
    public static int MaxTurnsPerCombat { get; } = ReadIntEnvOrDefault("STS2TRAINER_BENCH_MAX_TURNS", 60);
    public static float TimeScale { get; } = ReadFloatEnvOrDefault("STS2TRAINER_BENCH_TIMESCALE", 4.0f);

    public static bool IsEnabled => !string.IsNullOrWhiteSpace(Seed);

    public static bool AutoSlayLaunched;
    public static DateTime StartTimeUtc = DateTime.UtcNow;

    public static int CombatsEntered;
    public static int CombatsWon;
    public static int TotalCombatHpLost;
    public static int PotionsUsed;
    public static int CardsPlayedTotal;
    public static string LastEncounterId = "none";
    public static string LastEncounterTitle = "none";
    public static string LastRoomType = "none";
    public static int LastActIndex;
    public static int LastFloor;
    public static int PredErrorTurnCount;
    public static int SlRetriesTotal;
    public static int SlCombatsSaved;
    public static int ExploreDecisionsCount;
    public static int ExploreStepsTotal;
    public static readonly List<string> ActBosses = new();

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static int _resultWrittenFlag;
    public static bool ResultWritten => Volatile.Read(ref _resultWrittenFlag) != 0;

    public static void ResetRunStats()
    {
        StartTimeUtc = DateTime.UtcNow;
        CombatsEntered = 0;
        CombatsWon = 0;
        TotalCombatHpLost = 0;
        PotionsUsed = 0;
        CardsPlayedTotal = 0;
        LastEncounterId = "none";
        LastEncounterTitle = "none";
        LastRoomType = "none";
        LastActIndex = 0;
        LastFloor = 0;
        PredErrorTurnCount = 0;
        SlRetriesTotal = 0;
        SlCombatsSaved = 0;
        ExploreDecisionsCount = 0;
        ExploreStepsTotal = 0;
        ActBosses.Clear();
        Interlocked.Exchange(ref _resultWrittenFlag, 0);
        BenchmarkAuditLogger.Reset();
    }

    public static void WriteRunResult(RunState? rs, bool victory, string outcome, string? errorNote = null)
    {
        if (!IsEnabled) return;
        if (Interlocked.Exchange(ref _resultWrittenFlag, 1) != 0) return;

        try
        {
            BenchmarkAuditLogger.FlushPendingRest("");

            Player? player = StateReader.GetLocalPlayer() ?? rs?.Players[0];
            int actReached = rs != null ? rs.CurrentActIndex + 1 : LastActIndex + 1;
            int floorReached = rs != null ? rs.TotalFloor : LastFloor;
            int finalHp = player?.Creature.CurrentHp ?? 0;
            int maxHp = player?.Creature.MaxHp ?? 0;
            int gold = player?.Gold ?? 0;
            int deckSize = player?.Deck.Cards.Count ?? 0;
            int relicsCount = player?.Relics.Count ?? 0;
            string actualChar = player?.Character.Id.Entry ?? CharacterId;
            int actualAscension = rs?.AscensionLevel ?? AscensionLevel;
            double durationSec = Math.Round((DateTime.UtcNow - StartTimeUtc).TotalSeconds, 2);

            string[] finalDeck = player?.Deck.Cards
                .Select(c => c.Id.Entry + (c.IsUpgraded ? "+" : ""))
                .ToArray() ?? Array.Empty<string>();
            string[] relics = player?.Relics
                .Select(r => r.Id.Entry)
                .ToArray() ?? Array.Empty<string>();
            string[] actBosses = BenchmarkAuditLogger.SnapshotActBosses();

            var killerRemainingHp = new Dictionary<string, string>();
            if (!victory)
            {
                CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
                if (cs != null)
                {
                    for (int i = 0; i < cs.Enemies.Count; i++)
                    {
                        var enemy = cs.Enemies[i];
                        if (enemy.IsAlive)
                        {
                            string id = enemy.Monster?.Id.Entry ?? "UNKNOWN";
                            killerRemainingHp[$"{id}#{i}"] = $"{enemy.CurrentHp}/{enemy.MaxHp}";
                        }
                    }
                }
            }

            string[] unusedPotionsAtEnd = player?.Potions
                .Where(p => p != null)
                .Select(p => p.Id.Entry)
                .ToArray() ?? Array.Empty<string>();
            int predErrorTurns = PredErrorTurnCount;

            var payload = new
            {
                seed = Seed,
                character = actualChar,
                ascension = actualAscension,
                victory,
                outcome,
                act_reached = actReached,
                floor_reached = floorReached,
                combats_entered = CombatsEntered,
                combats_won = CombatsWon,
                total_hp_lost = TotalCombatHpLost,
                potions_used = PotionsUsed,
                cards_played = CardsPlayedTotal,
                final_hp = finalHp,
                max_hp = maxHp,
                gold,
                deck_size = deckSize,
                relics_count = relicsCount,
                killer_encounter_id = victory ? "" : LastEncounterId,
                killer_encounter_title = victory ? "" : LastEncounterTitle,
                killer_room_type = victory ? "" : LastRoomType,
                duration_sec = durationSec,
                error = errorNote ?? "",
                final_deck = finalDeck,
                relics,
                act_bosses = actBosses,
                killer_remaining_hp = killerRemainingHp,
                unused_potions_at_end = unusedPotionsAtEnd,
                pred_error_turns = predErrorTurns,
                sl_retries_total = SlRetriesTotal,
                sl_combats_saved = SlCombatsSaved,
                explore_eps = Math.Round(ExploreEps, 3),
                explore_decisions = ExploreDecisionsCount,
                ml_model = OverworldValueModel.ActiveModelTag,
                ml_alpha = Math.Round(OverworldValueModel.Alpha, 1)
            };

            string line = JsonSerializer.Serialize(payload, JsonOpts);
            Log.Info($"[Sts2Trainer.Bench] RESULT {line}");

            if (!string.IsNullOrWhiteSpace(OutputPath))
            {
                string? dir = Path.GetDirectoryName(OutputPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.AppendAllText(OutputPath, line + Environment.NewLine, Utf8NoBom);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[Sts2Trainer.Bench] Failed writing run result: {ex}");
        }
    }

    private static string ReadEnvOrDefault(string key, string fallback)
    {
        string? val = Environment.GetEnvironmentVariable(key)?.Trim();
        return string.IsNullOrWhiteSpace(val) ? fallback : val;
    }

    private static int ReadIntEnvOrDefault(string key, int fallback)
    {
        string? val = Environment.GetEnvironmentVariable(key)?.Trim();
        return int.TryParse(val, out int parsed) && parsed > 0 ? parsed : fallback;
    }

    private static int ReadNonNegIntEnvOrDefault(string key, int fallback)
    {
        string? val = Environment.GetEnvironmentVariable(key)?.Trim();
        return int.TryParse(val, out int parsed) && parsed >= 0 ? parsed : fallback;
    }

    private static ulong ReadUlongEnvOrDefault(string key, ulong fallback)
    {
        string? val = Environment.GetEnvironmentVariable(key)?.Trim();
        return ulong.TryParse(val, out ulong parsed) ? parsed : fallback;
    }

    public static ExplorationPick SampleOverworldExploration(
        IReadOnlyList<int> sortedDescendingScores,
        string tag,
        int maxGapFromBest = 22,
        int maxTopK = 3)
    {
        if (ExploreEps <= 0.0 || sortedDescendingScores.Count <= 1)
        {
            return new ExplorationPick(0, false, 1.0);
        }

        int step = ExploreStepsTotal++;
        int seedHash = StringComparer.Ordinal.GetHashCode($"{Seed}|{LastActIndex}|{LastFloor}|{tag}|{step}");
        ExplorationPick pick = ExplorationSampler.Sample(
            sortedDescendingScores,
            ExploreEps,
            ExploreTemp,
            maxGapFromBest,
            seedHash,
            maxTopK);
        if (pick.Explored)
        {
            ExploreDecisionsCount++;
        }
        return pick;
    }

    private static float ReadFloatEnvOrDefault(string key, float fallback)
    {
        string? val = Environment.GetEnvironmentVariable(key)?.Trim();
        return float.TryParse(val, out float parsed) && parsed > 0.1f ? parsed : fallback;
    }

    private static float ReadNonNegFloatEnvOrDefault(string key, float fallback)
    {
        string? val = Environment.GetEnvironmentVariable(key)?.Trim();
        return float.TryParse(val, out float parsed) && parsed >= 0.0f ? parsed : fallback;
    }

    private static bool ReadBoolEnvOrDefault(string key, bool fallback)
    {
        string? val = Environment.GetEnvironmentVariable(key)?.Trim();
        if (string.IsNullOrWhiteSpace(val)) return fallback;
        return val != "0" && !string.Equals(val, "false", StringComparison.OrdinalIgnoreCase);
    }
}
