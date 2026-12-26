using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2Trainer.Benchmark;

/// <summary>
/// Thread-safe structured JSONL audit telemetry writer for headless seeded benchmarks.
/// Strictly gated behind BenchmarkConfig.IsEnabled == true (zero runtime/file overhead in normal play).
/// </summary>
public static class BenchmarkAuditLogger
{
    private sealed record PendingRestAudit(
        int Hp,
        int MaxHp,
        bool BossSoon,
        object[] Options,
        string Chosen);

    private static readonly object WriteLock = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static Stopwatch _stopwatch = Stopwatch.StartNew();
    private static List<string>? _lastRelics;
    private static PendingRestAudit? _pendingRest;

    public static string? ResolveAuditPath()
    {
        if (!BenchmarkConfig.IsEnabled) return null;

        string? envPath = Environment.GetEnvironmentVariable("STS2TRAINER_BENCH_AUDIT")?.Trim();
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return envPath;
        }

        if (!string.IsNullOrWhiteSpace(BenchmarkConfig.OutputPath))
        {
            string dir = Path.GetDirectoryName(BenchmarkConfig.OutputPath) ?? ".";
            string fileName = $"seed_{BenchmarkConfig.Seed}_{BenchmarkConfig.CharacterId}_A{BenchmarkConfig.AscensionLevel}_audit.jsonl";
            return Path.Combine(dir, fileName);
        }

        return null;
    }

    public static void Reset()
    {
        if (!BenchmarkConfig.IsEnabled) return;

        try
        {
            string? path = ResolveAuditPath();
            lock (WriteLock)
            {
                _stopwatch = Stopwatch.StartNew();
                _lastRelics = null;
                _pendingRest = null;

                if (!string.IsNullOrWhiteSpace(path))
                {
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    File.WriteAllText(path, string.Empty, Utf8NoBom);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer.Bench.Audit] Reset failed: {ex.Message}");
        }
    }

    public static void Record(string kind, object data)
    {
        if (!BenchmarkConfig.IsEnabled) return;

        try
        {
            string? path = ResolveAuditPath();
            if (string.IsNullOrWhiteSpace(path)) return;

            RunState? rs = RunManager.Instance.DebugOnlyGetState();
            int act = rs != null ? rs.CurrentActIndex + 1 : BenchmarkConfig.LastActIndex + 1;
            int floor = rs != null ? rs.TotalFloor : BenchmarkConfig.LastFloor;

            long tsMs;
            string line;
            lock (WriteLock)
            {
                tsMs = _stopwatch.ElapsedMilliseconds;
                var envelope = new
                {
                    ts_ms = tsMs,
                    act,
                    floor,
                    kind,
                    data
                };
                line = JsonSerializer.Serialize(envelope, JsonOpts);

                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.AppendAllText(path, line + "\n", Utf8NoBom);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer.Bench.Audit] Failed recording {kind}: {ex.Message}");
        }
    }

    public static void InitRelicsIfNeeded(Player? player)
    {
        if (!BenchmarkConfig.IsEnabled || player == null) return;

        try
        {
            var current = player.Relics.Select(r => r.Id.Entry).ToList();
            lock (WriteLock)
            {
                _lastRelics ??= current;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer.Bench.Audit] InitRelicsIfNeeded failed: {ex.Message}");
        }
    }

    public static void CheckAndRecordRelicDelta(Player? player, string context)
    {
        if (!BenchmarkConfig.IsEnabled || player == null) return;

        try
        {
            var current = player.Relics.Select(r => r.Id.Entry).ToList();
            List<string> gained;
            List<string> lost;

            lock (WriteLock)
            {
                if (_lastRelics == null)
                {
                    _lastRelics = current;
                    return;
                }

                var oldCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (string id in _lastRelics)
                {
                    oldCounts[id] = oldCounts.GetValueOrDefault(id) + 1;
                }

                var newCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (string id in current)
                {
                    newCounts[id] = newCounts.GetValueOrDefault(id) + 1;
                }

                gained = new List<string>();
                foreach ((string id, int count) in newCounts)
                {
                    int prev = oldCounts.GetValueOrDefault(id);
                    for (int i = prev; i < count; i++) gained.Add(id);
                }

                lost = new List<string>();
                foreach ((string id, int count) in oldCounts)
                {
                    int now = newCounts.GetValueOrDefault(id);
                    for (int i = now; i < count; i++) lost.Add(id);
                }

                _lastRelics = current;
            }

            if (gained.Count > 0 || lost.Count > 0)
            {
                Record("relic_delta", new
                {
                    gained = gained.ToArray(),
                    lost = lost.ToArray(),
                    context
                });
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer.Bench.Audit] CheckAndRecordRelicDelta failed ({context}): {ex.Message}");
        }
    }

    public static void RecordActBoss(string? bossId)
    {
        if (!BenchmarkConfig.IsEnabled || string.IsNullOrWhiteSpace(bossId)) return;

        lock (WriteLock)
        {
            if (!BenchmarkConfig.ActBosses.Contains(bossId, StringComparer.OrdinalIgnoreCase))
            {
                BenchmarkConfig.ActBosses.Add(bossId);
            }
        }
    }

    public static string[] SnapshotActBosses()
    {
        lock (WriteLock)
        {
            return BenchmarkConfig.ActBosses.ToArray();
        }
    }

    public static void SetPendingRest(int hp, int maxHp, bool bossSoon, object[] options, string chosen)
    {
        if (!BenchmarkConfig.IsEnabled) return;

        PendingRestAudit? previous;
        lock (WriteLock)
        {
            previous = _pendingRest;
            _pendingRest = new PendingRestAudit(hp, maxHp, bossSoon, options, chosen);
        }

        if (previous != null)
        {
            Record("rest", new
            {
                hp = previous.Hp,
                max_hp = previous.MaxHp,
                boss_soon = previous.BossSoon,
                options = previous.Options,
                chosen = previous.Chosen,
                upgraded_card = ""
            });
        }
    }

    public static void FlushPendingRest(string upgradedCard)
    {
        if (!BenchmarkConfig.IsEnabled) return;

        PendingRestAudit? pending;
        lock (WriteLock)
        {
            pending = _pendingRest;
            _pendingRest = null;
        }

        if (pending != null)
        {
            Record("rest", new
            {
                hp = pending.Hp,
                max_hp = pending.MaxHp,
                boss_soon = pending.BossSoon,
                options = pending.Options,
                chosen = pending.Chosen,
                upgraded_card = upgradedCard
            });
        }
    }
}
