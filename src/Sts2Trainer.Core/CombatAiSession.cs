using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Sts2Trainer.Core;

public sealed record AiChatMessage(string Role, string Content);

/// <summary>
/// Per-combat multi-turn LLM conversation state manager.
/// Keeps an immutable Round-1 Static Combat Dossier (full deck + full relic descriptions + initial enemy profiles)
/// so provider Prefix KV-Cache hits across turns, appends concise per-turn deltas, deduplicates same-turn re-queries,
/// caps ultra-long Boss fights with a sliding window, and supports clean rollback on Undo/Replay.
/// </summary>
public sealed class CombatAiSession
{
    public const string CombatSystemPrompt =
        "你是《杀戮尖塔2》高进阶顶尖实战教练。回答必须极简、直奔结论、严禁客套。" +
        "决策准则：1) 结合本战静态档案中的完整牌组、遗物效果(如战后回血可抵扣微量自伤)和敌人特殊能力做跨回合净值核算；" +
        "2) 若预计还需3回合以上，前排回合优先评估持久能力牌(如每回合换甲/成长)的跨回合总收益，绝不盲从单回合纯伤；" +
        "3) 注意非交换牌序(先武装升级手牌/先开触发能力/先过牌/先易伤)；" +
        "4) 群怪标明[左N]，控牌写清选哪张，药水写清交还是留。";

    private sealed class TurnEntry
    {
        public int RoundNumber;
        public int ActionCount;
        public string UserMessage = string.Empty;
        public string AssistantReply = string.Empty;
    }

    private readonly List<TurnEntry> _turns = new();
    private readonly HashSet<string> _explainedPowerIds = new(StringComparer.OrdinalIgnoreCase);
    private string? _staticDossier;
    private string _sessionEncounterId = string.Empty;
    private const int MaxRetainedHistoryTurns = 6;

    public int TurnCount => _turns.Count;
    public bool HasDossier => !string.IsNullOrEmpty(_staticDossier);

    public void Reset()
    {
        _turns.Clear();
        _explainedPowerIds.Clear();
        _staticDossier = null;
        _sessionEncounterId = string.Empty;
    }

    /// <summary>
    /// Drops any AI turns recorded after the target action count / round (called on Undo 1 Step).
    /// </summary>
    public void RollbackToActionCount(int remainingActionCount)
    {
        for (int i = _turns.Count - 1; i >= 0; i--)
        {
            if (_turns[i].ActionCount > remainingActionCount)
            {
                _turns.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Builds the full OpenAI messages array for the current turn, preserving an append-only prefix
    /// for automatic KV-Cache hits across rounds.
    /// </summary>
    public (IReadOnlyList<AiChatMessage> Messages, string CurrentUserTurnMessage) BuildMessages(
        CombatSnapshot snap,
        CombatSolutionSummary localSol,
        int currentActionCount)
    {
        if (!string.Equals(_sessionEncounterId, snap.EncounterId, StringComparison.OrdinalIgnoreCase))
        {
            Reset();
            _sessionEncounterId = snap.EncounterId;
        }

        bool isFirstMessage = _staticDossier == null;
        if (isFirstMessage)
        {
            _staticDossier = BuildStaticCombatDossier(snap);
        }

        string deltaText = BuildTurnDelta(snap, localSol);
        string currentUserContent = isFirstMessage
            ? $"{_staticDossier}\n{deltaText}"
            : deltaText;

        var messages = new List<AiChatMessage>
        {
            new("system", CombatSystemPrompt)
        };

        // Exclude any earlier entry from the EXACT same round so re-asking mid-turn doesn't pollute history
        var priorTurns = _turns
            .Where(t => !string.IsNullOrWhiteSpace(t.AssistantReply) && t.RoundNumber < snap.RoundNumber)
            .ToList();

        if (priorTurns.Count > 0)
        {
            // Always keep Turn #0 (which carries the Static Dossier in its user content) pinned for KV cache & full deck memory
            messages.Add(new("user", priorTurns[0].UserMessage));
            messages.Add(new("assistant", priorTurns[0].AssistantReply));

            // Keep most recent turns within sliding window for long Boss fights
            int startIdx = Math.Max(1, priorTurns.Count - MaxRetainedHistoryTurns);
            for (int i = startIdx; i < priorTurns.Count; i++)
            {
                messages.Add(new("user", priorTurns[i].UserMessage));
                messages.Add(new("assistant", priorTurns[i].AssistantReply));
            }
        }
        else if (!isFirstMessage && !string.IsNullOrEmpty(_staticDossier))
        {
            // First round was never completed (e.g. cancelled or user clicked Ask AI again in R1); prepend dossier
            currentUserContent = $"{_staticDossier}\n{deltaText}";
        }

        messages.Add(new("user", currentUserContent));
        return (messages, currentUserContent);
    }

    /// <summary>
    /// Commits a completed assistant reply to the session history (replacing any prior entry for the same round).
    /// </summary>
    public void CommitTurn(int roundNumber, int actionCount, string userMessage, string assistantReply)
    {
        if (string.IsNullOrWhiteSpace(assistantReply)) return;

        // Strip trailing "[model · 0.9s]" timing footer before storing in conversation history
        string cleanedReply = assistantReply.Trim();
        int footerIdx = cleanedReply.LastIndexOf("\n[", StringComparison.Ordinal);
        if (footerIdx > 0 && cleanedReply.EndsWith("s]", StringComparison.Ordinal))
        {
            cleanedReply = cleanedReply.Substring(0, footerIdx).Trim();
        }

        int existingIdx = _turns.FindIndex(t => t.RoundNumber == roundNumber);
        var entry = new TurnEntry
        {
            RoundNumber = roundNumber,
            ActionCount = actionCount,
            UserMessage = userMessage,
            AssistantReply = cleanedReply
        };

        if (existingIdx >= 0)
        {
            _turns[existingIdx] = entry;
        }
        else
        {
            _turns.Add(entry);
        }
    }

    private string BuildStaticCombatDossier(CombatSnapshot snap)
    {
        var sb = new StringBuilder();
        string encName = string.IsNullOrWhiteSpace(snap.EncounterTitle) ? snap.EncounterId : snap.EncounterTitle;
        string charName = string.IsNullOrWhiteSpace(snap.CharacterTitle) ? "玩家" : snap.CharacterTitle;
        sb.AppendLine($"【本战静态档案】角色:{charName} | Act {snap.ActIndex + 1} F{snap.Floor} | {snap.RoomTypeTag}战:{encName}");

        if (snap.SafeRelics.Count > 0)
        {
            sb.AppendLine($"我方遗物({snap.SafeRelics.Count}):");
            foreach (RelicSnapshot r in snap.SafeRelics.Take(16))
            {
                string ctr = r.Counter >= 0 ? $"[计数:{r.Counter}]" : "";
                string desc = string.IsNullOrWhiteSpace(r.DescriptionText) ? "" : $": {Truncate(r.DescriptionText, 65)}";
                sb.AppendLine($"- {r.Title}{ctr}{desc}");
            }
        }
        else
        {
            sb.AppendLine("我方遗物: 无");
        }

        // Full combat deck (Hand + Draw + Discard + Exhaust), grouped by card title with descriptions
        var allCards = snap.Hand.Concat(snap.DrawPile).Concat(snap.DiscardPile).Concat(snap.ExhaustPile).ToList();
        var grouped = allCards.GroupBy(c => c.Title).ToList();
        sb.AppendLine($"本战完整牌组({allCards.Count}张):");
        foreach (var g in grouped.Take(28))
        {
            CardSnapshot c = g.First();
            string qty = g.Count() > 1 ? $"×{g.Count()}" : "";
            string cost = c.CostsX ? "X费" : $"{c.Cost}费";
            string star = c.StarCost > 0 ? $"/{c.StarCost}星" : "";
            string desc = string.IsNullOrWhiteSpace(c.DescriptionText) ? c.FormatShortRoleTags() : Truncate(c.DescriptionText, 60);
            sb.AppendLine($"- {c.Title}{qty}({cost}{star}): {desc}");
        }

        return sb.ToString().TrimEnd();
    }

    private string BuildTurnDelta(CombatSnapshot snap, CombatSolutionSummary localSol)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"【第 {snap.RoundNumber} 回合战况】(预计本战还需约 {localSol.EstimatedRemainingTurns:F1} 回合)");
        sb.AppendLine($"我方: HP {snap.PlayerHp}/{snap.PlayerMaxHp} | 当前格挡 {snap.PlayerBlock} | 能量 {snap.Energy}/{snap.MaxEnergy} | 星辰 {snap.Stars}");

        // Full player powers (including custom StS2 powers like Crimson Mantle!)
        if (snap.SafePlayerPowers.Count > 0)
        {
            sb.AppendLine("我方生效状态: " + FormatPowersList(snap.SafePlayerPowers));
        }
        else
        {
            sb.AppendLine($"我方生效状态: 力量{snap.PlayerPowers.Strength} 敏捷{snap.PlayerPowers.Dexterity} 覆甲{snap.PlayerPowers.Plating}");
        }

        if (snap.SafePotions.Count > 0)
        {
            var potItems = snap.SafePotions.Select(p =>
                $"{p.Title}{(p.IsAutomatic ? "[自动]" : "[可喝]")}({Truncate(p.DescriptionText, 45)})");
            sb.AppendLine("持有药水: " + string.Join("；", potItems));
        }
        else
        {
            sb.AppendLine("持有药水: 无");
        }

        sb.AppendLine("存活敌人(屏幕从左到右):");
        foreach (EnemyCombatSnapshot e in snap.Enemies)
        {
            string atk = e.SafeHits.Count > 0
                ? string.Join("+", e.SafeHits.Select(h => h.Repeats > 1 ? $"{h.SingleDamage}×{h.Repeats}" : $"{h.SingleDamage}"))
                : "非攻击意图";
            string powers = e.SafePowers.Count > 0
                ? " | 状态: " + FormatPowersList(e.SafePowers)
                : $" | 易伤{e.Vulnerable} 虚弱{e.Weak} 毒{e.Poison} 厄运{e.Doom}";
            sb.AppendLine($"- {e.Name}: HP {e.Hp}/{e.MaxHp} 甲{e.Block} | 意图:{atk}{powers}");
        }

        sb.AppendLine("当前手牌:");
        foreach (CardSnapshot c in snap.Hand)
        {
            string cost = c.CostsX ? "X费" : $"{c.Cost}费";
            string star = c.StarCost > 0 ? $"/{c.StarCost}星" : "";
            string playable = c.IsPlayable ? "" : "[不可打]";
            sb.AppendLine($"- {c.Title}({cost}{star}){playable}: {Truncate(c.DescriptionText, 70)}");
        }

        if (snap.DrawPile.Count > 0)
        {
            var drawSummary = snap.DrawPile.GroupBy(c => c.Title).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);
            sb.AppendLine($"抽牌堆({snap.DrawPile.Count}): {string.Join("、", drawSummary.Take(16))}");
        }
        if (snap.DiscardPile.Count > 0)
        {
            var discSummary = snap.DiscardPile.GroupBy(c => c.Title).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);
            sb.AppendLine($"弃牌堆({snap.DiscardPile.Count}): {string.Join("、", discSummary.Take(16))}");
        }
        if (snap.ExhaustPile.Count > 0)
        {
            var exhSummary = snap.ExhaustPile.GroupBy(c => c.Title).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);
            sb.AppendLine($"消耗堆({snap.ExhaustPile.Count}): {string.Join("、", exhSummary.Take(10))}");
        }

        // Objective local reference ONLY (anti-anchoring: explicitly remind model to independently weigh multi-turn powers)
        DefenseOutcome def = localSol.CurrentDefenseIfEndNow;
        sb.AppendLine($"客观数值核对: 若立刻结束净掉血 -{def.ExactHpLost} (来袭{def.TotalIncomingRaw}/有效甲{def.EffectiveEndBlock})");
        if (localSol.RecommendedPlans.Count > 0)
        {
            TurnPlanOption p0 = localSol.RecommendedPlans[0];
            string steps = string.Join("->", p0.Steps.Select(s => string.IsNullOrEmpty(s.TargetEnemyName) ? s.CardTitle : $"{s.CardTitle}({s.TargetEnemyName})"));
            sb.AppendLine($"本地启发式参考(请独立复核跨回合能力与长战收益，勿盲从): [{p0.Tag}] 掉{p0.ExpectedHpLost} 伤{p0.TotalDamageDealt}: {steps}");
        }

        sb.AppendLine("请输出本回合决策(<=140字)：");
        sb.AppendLine("第一行：推荐牌序与目标(群怪写[左N]，控牌写清选哪张)");
        sb.AppendLine("第二行：药水决策(无药水则省略)");
        sb.AppendLine("第三行：1句关键算账或跨回合考量，禁止客套。");
        return sb.ToString().TrimEnd();
    }

    private string FormatPowersList(IReadOnlyList<PowerInfoSnapshot> powers)
    {
        var items = new List<string>(powers.Count);
        foreach (PowerInfoSnapshot p in powers)
        {
            bool isBasic = p.Id is "STRENGTH" or "DEXTERITY" or "VULNERABLE" or "WEAK" or "FRAIL" or "POISON" or "PLATING" or "BUFFER" or "INTANGIBLE";
            if (!isBasic && !string.IsNullOrWhiteSpace(p.DescriptionText) && _explainedPowerIds.Add(p.Id))
            {
                items.Add($"{p.Title}({p.Amount}: {Truncate(p.DescriptionText, 55)})");
            }
            else
            {
                items.Add($"{p.Title}({p.Amount})");
            }
        }
        return string.Join("、", items);
    }

    private static string Truncate(string s, int maxLen) =>
        string.IsNullOrEmpty(s) || s.Length <= maxLen ? s : s.Substring(0, maxLen) + "...";
}
