using System;
using System.IO;
using System.Text;
using System.Text.Json;
using MegaCrit.Sts2.Core.Logging;

namespace Sts2Trainer.Settings;

public sealed class TrainerSettingsData
{
    /// <summary>1. 局内模块：局内牌序求解、精确攻防结算、重演本战</summary>
    public bool EnableCombat { get; set; } = true;

    /// <summary>2. 抓牌模块：选牌界面协同排序与推荐</summary>
    public bool EnableDraft { get; set; } = true;

    /// <summary>3. 局外模块（合并 3+4）：地图路线分析 + 事件决策建议</summary>
    public bool EnableOverworld { get; set; } = true;

    /// <summary>4. 可选辉眼模式（默认关闭/零作弊）：无副作用克隆 RNG 预读抽牌序与随机目标</summary>
    public bool EnableClairvoyantLookahead { get; set; } = false;

    /// <summary>5. 界面高亮：手牌出牌序号 ①②③ 与选牌/事件/火堆 ★ 推荐角标</summary>
    public bool EnableInGameHighlights { get; set; } = true;

    // --- AI Coach settings (disabled by default for public Workshop users so offline play never errors) ---
    public bool EnableAiCoach { get; set; } = false;

    /// <summary>Whether Draft, Event, and RestSite overlays automatically trigger async AI streaming when AI Coach is enabled.</summary>
    public bool AutoQueryDraftAndEvent { get; set; } = true;

    /// <summary>Whether Combat HUD automatically queries AI once per turn after opening hand is drawn.</summary>
    public bool AutoQueryCombatTurnStart { get; set; } = true;

    public string AiBaseUrl { get; set; } = "https://api.deepseek.com/v1";

    public string AiModel { get; set; } = "deepseek-chat";

    public string AiApiKey { get; set; } = "";

    public int AiTimeoutSeconds { get; set; } = 25;

    public TrainerSettingsData Clone() => new()
    {
        EnableCombat = EnableCombat,
        EnableDraft = EnableDraft,
        EnableOverworld = EnableOverworld,
        EnableClairvoyantLookahead = EnableClairvoyantLookahead,
        EnableInGameHighlights = EnableInGameHighlights,
        EnableAiCoach = EnableAiCoach,
        AutoQueryDraftAndEvent = AutoQueryDraftAndEvent,
        AutoQueryCombatTurnStart = AutoQueryCombatTurnStart,
        AiBaseUrl = AiBaseUrl,
        AiModel = AiModel,
        AiApiKey = AiApiKey,
        AiTimeoutSeconds = AiTimeoutSeconds
    };
}

/// <summary>
/// Persists per-module enable flags and AI coach config to %APPDATA%\Sts2Trainer\settings.json
/// and broadcasts live change notifications so UI panels hide/show immediately.
/// </summary>
public sealed class ModSettingsStore
{
    public static ModSettingsStore Instance { get; } = new();

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private readonly object _sync = new();
    private readonly string _path;
    private TrainerSettingsData? _data;

    public event Action<TrainerSettingsData>? SettingsChanged;

    private ModSettingsStore()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _path = Path.Combine(appData, "Sts2Trainer", "settings.json");
    }

    public string SettingsPath => _path;

    public TrainerSettingsData Current
    {
        get
        {
            lock (_sync)
            {
                EnsureLoadedUnlocked();
                return _data!.Clone();
            }
        }
    }

    public bool EnableCombat => Current.EnableCombat;
    public bool EnableDraft => Current.EnableDraft;
    public bool EnableOverworld => Current.EnableOverworld;
    public bool EnableClairvoyantLookahead => Current.EnableClairvoyantLookahead;
    public bool EnableInGameHighlights => Current.EnableInGameHighlights;
    public bool EnableAiCoach => Current.EnableAiCoach;
    public bool AutoQueryDraftAndEvent => Current.AutoQueryDraftAndEvent;
    public bool AutoQueryCombatTurnStart => Current.AutoQueryCombatTurnStart;

    public void Update(Action<TrainerSettingsData> mutator)
    {
        TrainerSettingsData snapshot;
        lock (_sync)
        {
            EnsureLoadedUnlocked();
            mutator(_data!);
            SaveUnlocked();
            snapshot = _data!.Clone();
        }

        SettingsChanged?.Invoke(snapshot);
    }

    private void EnsureLoadedUnlocked()
    {
        if (_data != null) return;
        _data = new TrainerSettingsData();
        try
        {
            if (!File.Exists(_path)) return;
            string json = File.ReadAllText(_path, Encoding.UTF8);
            TrainerSettingsData? parsed = JsonSerializer.Deserialize<TrainerSettingsData>(json);
            if (parsed != null)
            {
                _data = parsed;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] Failed to load settings.json: {ex.Message}");
        }
    }

    private void SaveUnlocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_path, json, Utf8NoBom);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] Failed to save settings.json: {ex.Message}");
        }
    }
}
