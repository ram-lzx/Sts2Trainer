using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;

namespace Sts2Trainer.AI;

/// <summary>
/// Pure-C# OpenAI-compatible async SSE streaming client for real-time coaching advice.
/// Never blocks the Godot main thread; marshals UI updates safely via Callable.From(...).CallDeferred().
/// Includes an in-memory cache keyed by prompt hash and clean CancellationToken cancellation.
/// </summary>
public sealed class AiCoachClient
{
    public static AiCoachClient Instance { get; } = new();

    private static readonly System.Net.Http.HttpClient SharedHttp = new()
    {
        Timeout = Timeout.InfiniteTimeSpan // Per-request timeout controlled via CancellationTokenSource
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private readonly object _cacheLock = new();
    private readonly Dictionary<string, string> _responseCache = new();
    private readonly Queue<string> _cacheOrder = new();
    private const int MaxCacheEntries = 64;

    private AiCoachClient() { }

    /// <summary>
    /// Extracts delta or full message text from one OpenAI-compatible JSON payload (SSE or non-streaming).
    /// Pure helper exposed for unit testing.
    /// </summary>
    public static string? ExtractTextFromOpenAiChunk(string jsonPayload)
    {
        if (string.IsNullOrWhiteSpace(jsonPayload)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonPayload);
            if (!doc.RootElement.TryGetProperty("choices", out JsonElement choices) || choices.GetArrayLength() == 0)
            {
                return null;
            }

            JsonElement first = choices[0];
            if (first.TryGetProperty("delta", out JsonElement delta) &&
                delta.TryGetProperty("content", out JsonElement deltaContent) &&
                deltaContent.ValueKind == JsonValueKind.String)
            {
                return deltaContent.GetString();
            }

            if (first.TryGetProperty("message", out JsonElement msg) &&
                msg.TryGetProperty("content", out JsonElement msgContent) &&
                msgContent.ValueKind == JsonValueKind.String)
            {
                return msgContent.GetString();
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static string FormatRelicsForPrompt(IReadOnlyList<RelicSnapshot> relics, int limit = 14)
    {
        if (relics.Count == 0) return "无";
        var items = new List<string>();
        foreach (RelicSnapshot r in relics.Take(limit))
        {
            string desc = string.IsNullOrWhiteSpace(r.DescriptionText) ? "" : $"({Truncate(r.DescriptionText, 48)})";
            items.Add($"{r.Title}{desc}");
        }
        return string.Join("；", items);
    }

    public static string BuildDraftPrompt(
        string character,
        int actNumber,
        int floor,
        string bossName,
        int hp,
        int maxHp,
        int gold,
        IReadOnlyList<CardSnapshot> deck,
        IReadOnlyList<RelicSnapshot> relics,
        IReadOnlyList<CardSnapshot> offered)
    {
        var deckGrouped = deck
            .GroupBy(c => c.Title)
            .Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);

        var sb = new StringBuilder();
        sb.AppendLine($"角色:{character} | Act {actNumber} F{floor} | 当层Boss:{bossName} | HP:{hp}/{maxHp} | 金币:{gold}");
        sb.AppendLine($"遗物({relics.Count}): {FormatRelicsForPrompt(relics, 14)}");
        sb.AppendLine($"当前牌组({deck.Count}张): {string.Join("、", deckGrouped)}");
        sb.AppendLine("候选抓牌:");
        for (int i = 0; i < offered.Count; i++)
        {
            CardSnapshot c = offered[i];
            string cost = c.CostsX ? "X费" : $"{c.Cost}费";
            string star = c.StarCost > 0 ? $"/{c.StarCost}星" : "";
            sb.AppendLine($"{i + 1}. {c.Title} ({cost}{star}) — {c.DescriptionText}");
        }
        sb.AppendLine("注意：请先核算持续能力牌的每回合净收益(如每回合1血换7甲配合战后回血遗物几乎白嫖)，切勿仅因“失去生命”就低估高性价比换甲/成长能力。");
        sb.AppendLine("请严格按以下极简格式回答(总字数<=130字)：");
        sb.AppendLine("第一行：推荐: <首选卡名或跳过> > <次选> > ...");
        sb.AppendLine("第二行起：最多2条极简实战理由，指出净值算账及与现有牌组/遗物/Boss的真实协同，禁止客套。");
        return sb.ToString();
    }

    public static string BuildEventPrompt(
        string character,
        int actNumber,
        int floor,
        int hp,
        int maxHp,
        int gold,
        int deckSize,
        IReadOnlyList<RelicSnapshot> relics,
        string eventTitle,
        IReadOnlyList<EventOptionSnapshot> options)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"角色:{character} | Act {actNumber} F{floor} | HP:{hp}/{maxHp} | 金币:{gold} | 牌库:{deckSize}张");
        sb.AppendLine($"遗物: {FormatRelicsForPrompt(relics, 12)}");
        sb.AppendLine($"事件: {eventTitle}");
        sb.AppendLine("可选选项:");
        foreach (EventOptionSnapshot o in options)
        {
            if (o.IsLocked || o.IsProceed) continue;
            sb.AppendLine($"- {CardTextSemanticParser.StripFormatting(o.Title)}: {CardTextSemanticParser.StripFormatting(o.Description)}");
        }
        sb.AppendLine("请严格按以下极简格式回答(总字数<=110字)：");
        sb.AppendLine("第一行：推荐: <最优选标题>");
        sb.AppendLine("第二行起：1~2句风险收益对比理由，禁止客套。");
        return sb.ToString();
    }

    public static string BuildRoutePrompt(
        string character,
        int actNumber,
        string bossName,
        int hp,
        int maxHp,
        int gold,
        int deckSize,
        IReadOnlyList<RelicSnapshot> relics,
        RouteAnalysisSummary localRoute)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"角色:{character} | Act {actNumber} | Boss:{bossName} | HP:{hp}/{maxHp} | 金币:{gold} | 牌库:{deckSize}张");
        sb.AppendLine($"遗物: {FormatRelicsForPrompt(relics, 12)}");
        sb.AppendLine("地图可选分支(已由程序精确计算后续资源):");
        foreach (RouteBranchRecommendation b in localRoute.Branches)
        {
            sb.AppendLine($"- 第{b.NextCol + 1}列[{RouteAnalyzer.KindToChinese(b.NextKind)}]: 均衡线 {b.BalancedElites}精英/{b.BalancedRests}篝火/{b.BalancedShops}商店，极限最多{b.MaxElites}精英/{b.MaxRests}篝火");
        }
        sb.AppendLine("请严格按以下极简格式回答(总字数<=110字)：");
        sb.AppendLine("第一行：推荐路线: 第X列[节点]");
        sb.AppendLine("第二行起：1~2句战略理由(结合血量、金币与发育节奏)，禁止客套。");
        return sb.ToString();
    }

    public static string BuildRestSitePrompt(
        string character,
        int actNumber,
        int floor,
        string bossName,
        int hp,
        int maxHp,
        int gold,
        IReadOnlyList<RelicSnapshot> relics,
        IReadOnlyList<RestSiteOptionSnapshot> options,
        IReadOnlyList<CardSnapshot> upgradableCards)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"角色:{character} | Act {actNumber} F{floor} | 当层Boss:{bossName} | HP:{hp}/{maxHp} | 金币:{gold}");
        sb.AppendLine($"遗物: {FormatRelicsForPrompt(relics, 12)}");
        sb.AppendLine("火堆可选操作:");
        foreach (RestSiteOptionSnapshot o in options)
        {
            if (!o.IsEnabled) continue;
            sb.AppendLine($"- {CardTextSemanticParser.StripFormatting(o.Title)}: {CardTextSemanticParser.StripFormatting(o.Description)}");
        }
        if (upgradableCards.Count > 0)
        {
            var uniqueUpgrades = upgradableCards.GroupBy(c => c.Id).Select(g => g.First()).Take(16);
            sb.AppendLine("当前可升级卡牌:");
            foreach (CardSnapshot c in uniqueUpgrades)
            {
                string cost = c.CostsX ? "X费" : $"{c.Cost}费";
                sb.AppendLine($"- {c.Title}({cost}): {c.DescriptionText}");
            }
        }
        sb.AppendLine("请严格按以下极简格式回答(总字数<=110字)：");
        sb.AppendLine("第一行：推荐: <休息回血 / 升级[具体牌名] / 挖掘等>");
        sb.AppendLine("第二行起：1~2句理由(结合血线与牌组升级质变点)，禁止客套。");
        return sb.ToString();
    }

    public static string BuildCombatPrompt(CombatSnapshot snap, CombatSolutionSummary localSol)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"战斗:{snap.EncounterId} ({snap.RoomTypeTag}) R{snap.RoundNumber} | HP:{snap.PlayerHp}/{snap.PlayerMaxHp} 护甲:{snap.PlayerBlock} 能量:{snap.Energy}/{snap.MaxEnergy} 星:{snap.Stars}");
        sb.AppendLine($"我方状态: 力量{snap.PlayerPowers.Strength} 敏捷{snap.PlayerPowers.Dexterity} 覆甲{snap.PlayerPowers.Plating} 瓦解{snap.PlayerPowers.Disintegration} 缓冲{snap.PlayerPowers.Buffer} 无实体{snap.PlayerPowers.Intangible}");
        if (snap.SafePotions.Count > 0)
        {
            sb.AppendLine("持有药水:");
            foreach (PotionSnapshot p in snap.SafePotions)
            {
                string tag = p.IsAutomatic ? "[自动触发]" : "[可主动喝]";
                sb.AppendLine($"- {p.Title}{tag}: {p.DescriptionText}");
            }
        }
        else
        {
            sb.AppendLine("持有药水: 无");
        }
        sb.AppendLine("存活敌人(已按从左到右编号):");
        foreach (EnemyCombatSnapshot e in snap.Enemies)
        {
            string atk = e.SafeHits.Count > 0
                ? string.Join("+", e.SafeHits.Select(h => h.Repeats > 1 ? $"{h.SingleDamage}x{h.Repeats}" : $"{h.SingleDamage}"))
                : "非攻击";
            sb.AppendLine($"- {e.Name}: HP {e.Hp}/{e.MaxHp} 甲{e.Block} 意图:{atk} (易伤{e.Vulnerable} 虚弱{e.Weak} 毒{e.Poison} 厄运{e.Doom})");
        }
        sb.AppendLine("当前手牌:");
        foreach (CardSnapshot c in snap.Hand)
        {
            string cost = c.CostsX ? "X费" : $"{c.Cost}费";
            sb.AppendLine($"- {c.Title}({cost}): {c.DescriptionText}");
        }
        // Include Discard/Draw pile context when hand has pile-control cards (Headbutt/Seek/Discard/Exhaust/Scry)
        if (localSol.SafeControlSuggestions.Count > 0 || snap.DiscardPile.Count > 0)
        {
            if (snap.DiscardPile.Count > 0)
            {
                var discSummary = snap.DiscardPile.GroupBy(c => c.Title).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);
                sb.AppendLine($"弃牌堆({snap.DiscardPile.Count}): {string.Join("、", discSummary.Take(12))}");
            }
            if (snap.DrawPile.Count > 0)
            {
                var drawSummary = snap.DrawPile.GroupBy(c => c.Title).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);
                sb.AppendLine($"抽牌堆({snap.DrawPile.Count}): {string.Join("、", drawSummary.Take(12))}");
            }
        }
        if (localSol.RecommendedPlans.Count > 0)
        {
            sb.AppendLine("本地精确数值求解参考:");
            foreach (TurnPlanOption p in localSol.RecommendedPlans)
            {
                string steps = string.Join("->", p.Steps.Select(s => string.IsNullOrEmpty(s.TargetEnemyName) ? s.CardTitle : $"{s.CardTitle}({s.TargetEnemyName})"));
                sb.AppendLine($"- [{p.Tag}] 掉{p.ExpectedHpLost} 伤{p.TotalDamageDealt}: {steps}");
            }
        }
        sb.AppendLine("请给出本回合极简战术、控牌与药水决策(<=130字)：");
        sb.AppendLine("第一行：牌序与具体目标(群怪写清如[左2]，头槌/弃牌/烧牌/检索写清选哪张牌)");
        sb.AppendLine("第二行：药水决策(写清该交哪瓶还是留着，无药水则省略)");
        sb.AppendLine("第三行：1句核心战术考量，禁止客套。");
        return sb.ToString();
    }

    public async Task<string> TestConnectionAsync(CancellationToken ct)
    {
        TrainerSettingsData cfg = ModSettingsStore.Instance.Current;
        if (string.IsNullOrWhiteSpace(cfg.AiBaseUrl) || string.IsNullOrWhiteSpace(cfg.AiModel))
        {
            return "请先填写接口地址和模型名";
        }

        string endpoint = BuildEndpoint(cfg.AiBaseUrl);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(cfg.AiTimeoutSeconds, 5, 60)));

        var start = DateTime.UtcNow;
        var reqBody = new
        {
            model = cfg.AiModel.Trim(),
            stream = false,
            max_tokens = 16,
            temperature = 0.0,
            messages = new object[]
            {
                new { role = "user", content = "回复OK" }
            }
        };

        try
        {
            using var req = CreateRequest(endpoint, cfg.AiApiKey, reqBody);
            using HttpResponseMessage resp = await SharedHttp.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            int ms = (int)(DateTime.UtcNow - start).TotalMilliseconds;

            if (!resp.IsSuccessStatusCode)
            {
                return $"连接失败 HTTP {(int)resp.StatusCode} ({ms}ms): {Truncate(body, 90)}";
            }

            string? reply = ExtractTextFromOpenAiChunk(body);
            return $"连接成功 ({ms}ms) · 模型响应: {Truncate(reply ?? "OK", 30)}";
        }
        catch (Exception ex)
        {
            return $"连接异常: {ex.Message}";
        }
    }

    /// <summary>
    /// Streams an AI coaching response on a background thread and invokes <paramref name="onUiUpdate"/>
    /// safely on Godot's main thread via CallDeferred.
    /// </summary>
    public void RequestStreamingAdvice(
        string cacheKey,
        string userPrompt,
        CancellationToken ct,
        Action<string> onUiUpdate,
        bool bypassCache = false)
    {
        var messages = new List<AiChatMessage>
        {
            new("system", "你是《杀戮尖塔2》高进阶顶尖实战教练。回答必须极端精炼、直奔结论、紧扣当前牌组/遗物效果/血量/Boss协同，先算清跨回合净值再下判断，绝不使用客套话或冗余Markdown标题。"),
            new("user", userPrompt)
        };
        RequestMultiTurnStreamingAdvice(messages, cacheKey, ct, onUiUpdate, onCompleted: null, bypassCache: bypassCache);
    }

    /// <summary>
    /// Streams a multi-turn AI coaching response (e.g. per-combat long context session) on a background thread
    /// and marshals UI updates safely onto Godot's main thread.
    /// </summary>
    public void RequestMultiTurnStreamingAdvice(
        IReadOnlyList<AiChatMessage> messages,
        string cacheKey,
        CancellationToken ct,
        Action<string> onUiUpdate,
        Action<string>? onCompleted = null,
        bool bypassCache = false)
    {
        TrainerSettingsData cfg = ModSettingsStore.Instance.Current;
        if (!cfg.EnableAiCoach)
        {
            DispatchToMainThread(() => onUiUpdate("AI 教练默认关闭。点【设置】(或按 F10) 勾选启用并填入你的 OpenAI/DeepSeek 接口即可使用。"));
            return;
        }

        if (string.IsNullOrWhiteSpace(cfg.AiBaseUrl) || string.IsNullOrWhiteSpace(cfg.AiModel))
        {
            DispatchToMainThread(() => onUiUpdate("未配置 AI 接口地址或模型，请点右上角【设置】填写"));
            return;
        }

        string fullKey = $"{cfg.AiModel}|{cacheKey}";
        if (!bypassCache && TryGetCached(fullKey, out string cached))
        {
            DispatchToMainThread(() =>
            {
                onUiUpdate(cached);
                onCompleted?.Invoke(cached);
            });
            return;
        }

        DispatchToMainThread(() => onUiUpdate($"AI ({cfg.AiModel}) 思考中..."));

        _ = Task.Run(async () =>
        {
            await StreamInternalAsync(cfg, fullKey, messages, ct, onUiUpdate, onCompleted).ConfigureAwait(false);
        }, ct);
    }

    private async Task StreamInternalAsync(
        TrainerSettingsData cfg,
        string fullCacheKey,
        IReadOnlyList<AiChatMessage> chatMessages,
        CancellationToken externalCt,
        Action<string> onUiUpdate,
        Action<string>? onCompleted)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        linkedCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(cfg.AiTimeoutSeconds, 5, 60)));

        string endpoint = BuildEndpoint(cfg.AiBaseUrl);
        var reqBody = new
        {
            model = cfg.AiModel.Trim(),
            stream = true,
            max_tokens = 340,
            temperature = 0.2,
            messages = chatMessages.Select(m => new { role = m.Role, content = m.Content }).ToArray()
        };

        var startedAt = DateTime.UtcNow;
        var accumulated = new StringBuilder();
        DateTime lastUiPush = DateTime.MinValue;

        try
        {
            using var req = CreateRequest(endpoint, cfg.AiApiKey, reqBody);
            using HttpResponseMessage resp = await SharedHttp
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token)
                .ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                string errText = await resp.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
                DispatchToMainThread(() => onUiUpdate($"AI 请求失败 HTTP {(int)resp.StatusCode}: {Truncate(errText, 100)}"));
                return;
            }

            string? mediaType = resp.Content.Headers.ContentType?.MediaType;
            bool isSse = mediaType != null && mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase);

            await using Stream stream = await resp.Content.ReadAsStreamAsync(linkedCts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            if (!isSse)
            {
                string raw = await reader.ReadToEndAsync(linkedCts.Token).ConfigureAwait(false);
                string? text = ExtractTextFromOpenAiChunk(raw);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    accumulated.Append(text.Trim());
                }
                else
                {
                    // Some proxies send SSE lines without text/event-stream header; try line-by-line fallback
                    ParseSseLines(raw, accumulated);
                }
            }
            else
            {
                while (!linkedCts.Token.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(linkedCts.Token).ConfigureAwait(false);
                    if (line == null) break;
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

                    string data = line.Substring(5).Trim();
                    if (data == "[DONE]") break;

                    string? delta = ExtractTextFromOpenAiChunk(data);
                    if (!string.IsNullOrEmpty(delta))
                    {
                        accumulated.Append(delta);
                        DateTime now = DateTime.UtcNow;
                        if ((now - lastUiPush).TotalMilliseconds >= 80)
                        {
                            lastUiPush = now;
                            string snapText = accumulated.ToString();
                            DispatchToMainThread(() => onUiUpdate(snapText));
                        }
                    }
                }
            }

            if (externalCt.IsCancellationRequested) return;

            string finalText = accumulated.ToString().Trim();
            if (string.IsNullOrEmpty(finalText))
            {
                DispatchToMainThread(() => onUiUpdate("AI 返回内容为空，请检查模型配置"));
                return;
            }

            int elapsedMs = (int)(DateTime.UtcNow - startedAt).TotalMilliseconds;
            string formatted = $"{finalText}\n[{cfg.AiModel} · {elapsedMs / 1000.0:F1}s]";
            PutCache(fullCacheKey, formatted);
            DispatchToMainThread(() =>
            {
                onUiUpdate(formatted);
                onCompleted?.Invoke(formatted);
            });
        }
        catch (OperationCanceledException)
        {
            if (!externalCt.IsCancellationRequested)
            {
                DispatchToMainThread(() => onUiUpdate($"AI 响应超时 (>{cfg.AiTimeoutSeconds}s)"));
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] AI request failed: {ex.Message}");
            DispatchToMainThread(() => onUiUpdate($"AI 连接失败: {Truncate(ex.Message, 90)}"));
        }
    }

    private static void ParseSseLines(string raw, StringBuilder accumulated)
    {
        foreach (string line in raw.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("data:", StringComparison.Ordinal)) continue;
            string data = trimmed.Substring(5).Trim();
            if (data == "[DONE]") break;
            string? delta = ExtractTextFromOpenAiChunk(data);
            if (!string.IsNullOrEmpty(delta)) accumulated.Append(delta);
        }
    }

    private static HttpRequestMessage CreateRequest(string endpoint, string? apiKey, object payload)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        string resolvedKey = !string.IsNullOrWhiteSpace(apiKey)
            ? apiKey.Trim()
            : (System.Environment.GetEnvironmentVariable("OPENAI_API_KEY")
               ?? System.Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")
               ?? "local-proxy");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", resolvedKey);
        req.Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json");
        return req;
    }

    private static string BuildEndpoint(string baseUrl)
    {
        string trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return trimmed + "/chat/completions";
    }

    private bool TryGetCached(string key, out string value)
    {
        lock (_cacheLock)
        {
            return _responseCache.TryGetValue(key, out value!);
        }
    }

    private void PutCache(string key, string value)
    {
        lock (_cacheLock)
        {
            if (!_responseCache.ContainsKey(key))
            {
                _cacheOrder.Enqueue(key);
                while (_cacheOrder.Count > MaxCacheEntries)
                {
                    string oldest = _cacheOrder.Dequeue();
                    _responseCache.Remove(oldest);
                }
            }
            _responseCache[key] = value;
        }
    }

    private static void DispatchToMainThread(Action action)
    {
        try
        {
            Callable.From(action).CallDeferred();
        }
        catch
        {
            // Ignore if Godot scene tree is shutting down
        }
    }

    private static string Truncate(string s, int maxLen) =>
        s.Length <= maxLen ? s : s.Substring(0, maxLen) + "...";
}
