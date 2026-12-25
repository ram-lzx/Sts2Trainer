using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Sts2Trainer.Core;

public sealed record AiChatMessage(string Role, string Content);

/// <summary>
/// Per-combat multi-turn LLM conversation state manager (v3.5.0 Wire Format).
/// - Immutable Round-1 Static Dossier (KV-Cache prefix): compresses Strikes/Defends into 1 line,
///   sorts Powers > non-basic cards to prevent truncation, includes full relic effects & map lookahead.
/// - Ultra-dense R2+ Turn Delta (~180-240 tokens): eliminates repeated 70-char hand descriptions for
///   archived cards, surfaces "⚠机制" alerts (including player-side SANDPIT), "⚡遗物" live counters
///   with threshold tags, Osty/Orbs/Stars, potion first-seen descriptions & EV slots, enemy intent history,
///   draw-pile lookahead, and Pareto dual-frontier anti-anchoring references.
/// - Window-scoped explanation tracking: computes known cards/powers/potions strictly from the immutable
///   R1 Dossier + currently retained sliding-window turns, so Retry / Undo / Sliding-Window eviction
///   NEVER lose descriptions while preserving 100% immutable Prefix KV-Cache!
/// </summary>
public sealed class CombatAiSession
{
    public const string CombatSystemPrompt =
        "你是《杀戮尖塔2》高进阶顶尖实战教练。回答必须极简、直奔结论、严禁客套。" +
        "硬性准则：1) 严格遵循⚠机制警示(沉睡勿轻蹭/荆棘先叠甲/失衡全防眩晕/破甲眩晕/重连禁单杀需同回合全收/假死非斩杀/亡语留甲/无实体锁1伤/回合结束牌排最后)；" +
        "2) 结合静态档案遗物(如战后回血缓冲)与预计剩余回合做跨回合净值折现，长战前排优先评估核心能力牌；" +
        "3) 严格遵守非交换牌序(先0费过牌/先武装升级/先触发能力/先易伤/钢笔尖对齐大伤)；" +
        "4) 药水遵循EV阈值(满栏/白兽积极交，高血普通战省高阶药)；" +
        "5) 本地双前沿仅供参考，须独立复核长战与机制，群怪写清[左N]，控牌写清选哪张。";

    private sealed class TurnIntroductions
    {
        public HashSet<string> Cards { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Powers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Potions { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class TurnEntry
    {
        public int RoundNumber;
        public int ActionCount;
        public string UserMessage = string.Empty;
        public string AssistantReply = string.Empty;
        public TurnIntroductions Introductions = new();
    }

    private readonly List<TurnEntry> _turns = new();
    private readonly HashSet<string> _dossierCardTitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, TurnIntroductions> _pendingIntrosByRound = new();
    private string? _staticDossier;
    private string _sessionEncounterId = string.Empty;
    private const int MaxRetainedHistoryTurns = 6;

    public int TurnCount => _turns.Count;
    public bool HasDossier => !string.IsNullOrEmpty(_staticDossier);

    public void Reset()
    {
        _turns.Clear();
        _dossierCardTitles.Clear();
        _pendingIntrosByRound.Clear();
        _staticDossier = null;
        _sessionEncounterId = string.Empty;
    }

    public void RollbackToActionCount(int remainingActionCount)
    {
        for (int i = _turns.Count - 1; i >= 0; i--)
        {
            if (_turns[i].ActionCount > remainingActionCount)
            {
                _turns.RemoveAt(i);
            }
        }
        _pendingIntrosByRound.Clear();
    }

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

        var priorTurns = _turns
            .Where(t => !string.IsNullOrWhiteSpace(t.AssistantReply) && t.RoundNumber < snap.RoundNumber)
            .ToList();

        // Determine exact turns included in the active prompt window (R1 pinned + sliding window tail)
        var includedPriorTurns = new List<TurnEntry>();
        if (priorTurns.Count > 0)
        {
            includedPriorTurns.Add(priorTurns[0]);
            int startIdx = Math.Max(1, priorTurns.Count - MaxRetainedHistoryTurns);
            for (int i = startIdx; i < priorTurns.Count; i++)
            {
                includedPriorTurns.Add(priorTurns[i]);
            }
        }

        // Dynamically aggregate what is ALREADY explained inside the visible context window!
        // Retried, undone, or sliding-window-evicted turns are excluded automatically.
        var knownCards = new HashSet<string>(_dossierCardTitles, StringComparer.OrdinalIgnoreCase);
        var knownPowers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var knownPotions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (TurnEntry t in includedPriorTurns)
        {
            foreach (string c in t.Introductions.Cards) knownCards.Add(c);
            foreach (string p in t.Introductions.Powers) knownPowers.Add(p);
            foreach (string pot in t.Introductions.Potions) knownPotions.Add(pot);
        }

        var currentTurnIntros = new TurnIntroductions();
        string deltaText = BuildTurnDelta(snap, localSol, knownCards, knownPowers, knownPotions, currentTurnIntros);
        _pendingIntrosByRound[snap.RoundNumber] = currentTurnIntros;

        string currentUserContent = (isFirstMessage || includedPriorTurns.Count == 0)
            ? $"{_staticDossier}\n{deltaText}"
            : deltaText;

        var messages = new List<AiChatMessage>
        {
            new("system", CombatSystemPrompt)
        };

        foreach (TurnEntry t in includedPriorTurns)
        {
            messages.Add(new("user", t.UserMessage));
            messages.Add(new("assistant", t.AssistantReply));
        }

        messages.Add(new("user", currentUserContent));
        return (messages, currentUserContent);
    }

    public void CommitTurn(int roundNumber, int actionCount, string userMessage, string assistantReply)
    {
        if (string.IsNullOrWhiteSpace(assistantReply)) return;

        string cleanedReply = assistantReply.Trim();
        int footerIdx = cleanedReply.LastIndexOf("\n[", StringComparison.Ordinal);
        if (footerIdx > 0 && cleanedReply.EndsWith("s]", StringComparison.Ordinal))
        {
            cleanedReply = cleanedReply.Substring(0, footerIdx).Trim();
        }

        TurnIntroductions intros = _pendingIntrosByRound.TryGetValue(roundNumber, out TurnIntroductions? pending)
            ? pending
            : new TurnIntroductions();

        int existingIdx = _turns.FindIndex(t => t.RoundNumber == roundNumber);
        var entry = new TurnEntry
        {
            RoundNumber = roundNumber,
            ActionCount = actionCount,
            UserMessage = userMessage,
            AssistantReply = cleanedReply,
            Introductions = intros
        };

        if (existingIdx >= 0) _turns[existingIdx] = entry;
        else _turns.Add(entry);
    }

    private static bool IsBasicStrikeOrDefend(CardSnapshot c)
    {
        string id = c.Id.ToUpperInvariant();
        return id.StartsWith("STRIKE_", StringComparison.Ordinal) ||
               id.StartsWith("DEFEND_", StringComparison.Ordinal) ||
               id == "STRIKE" || id == "DEFEND";
    }

    private string BuildStaticCombatDossier(CombatSnapshot snap)
    {
        _dossierCardTitles.Clear();
        var sb = new StringBuilder();
        string encName = string.IsNullOrWhiteSpace(snap.EncounterTitle) ? snap.EncounterId : snap.EncounterTitle;
        string charName = string.IsNullOrWhiteSpace(snap.CharacterTitle) ? "玩家" : snap.CharacterTitle;

        string mapNote = "";
        if (snap.MapLookahead != null)
        {
            var mParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(snap.MapLookahead.ActBossName))
                mParts.Add($"Boss:{snap.MapLookahead.ActBossName}");
            if (snap.MapLookahead.StepsToNearestElite > 0)
                mParts.Add($"距精英{snap.MapLookahead.StepsToNearestElite}步");
            if (snap.MapLookahead.StepsToNearestRest > 0)
                mParts.Add($"距篝火{snap.MapLookahead.StepsToNearestRest}步");
            if (mParts.Count > 0) mapNote = " | " + string.Join(" ", mParts);
        }

        sb.AppendLine($"【本战静态档案】{charName} | Act{snap.ActIndex + 1} F{snap.Floor} | {snap.RoomTypeTag}:{encName}{mapNote}");

        if (snap.SafeRelics.Count > 0)
        {
            var relicParts = new List<string>();
            foreach (RelicSnapshot r in snap.SafeRelics.Take(18))
            {
                string desc = string.IsNullOrWhiteSpace(r.DescriptionText) ? "" : $"({Truncate(r.DescriptionText, 55)})";
                relicParts.Add($"{r.Title}{desc}");
            }
            sb.AppendLine($"遗物({snap.SafeRelics.Count}): {string.Join("；", relicParts)}");
        }
        else
        {
            sb.AppendLine("遗物: 无");
        }

        var allCards = snap.Hand.Concat(snap.DrawPile).Concat(snap.DiscardPile).Concat(snap.ExhaustPile).ToList();
        var basics = allCards.Where(IsBasicStrikeOrDefend).GroupBy(c => c.Title).ToList();
        var coreGroups = allCards
            .Where(c => !IsBasicStrikeOrDefend(c))
            .GroupBy(c => c.Title)
            .OrderByDescending(g => g.First().Category == CardCategory.Power ? 3 :
                                    g.First().Category is CardCategory.Attack or CardCategory.Skill ? 2 : 1)
            .ThenByDescending(g => g.Count())
            .ToList();

        sb.AppendLine($"牌组({allCards.Count}张):");
        if (basics.Count > 0)
        {
            foreach (var bg in basics) _dossierCardTitles.Add(bg.Key);
            string basicLine = string.Join("、", basics.Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key));
            sb.AppendLine($"- 基础: {basicLine}");
        }

        foreach (var g in coreGroups.Take(24))
        {
            CardSnapshot c = g.First();
            _dossierCardTitles.Add(c.Title);
            string qty = g.Count() > 1 ? $"×{g.Count()}" : "";
            string cost = c.CostsX ? "X费" : $"{c.Cost}费";
            string star = c.StarCost > 0 ? $"/{c.StarCost}星" : "";
            string desc = string.IsNullOrWhiteSpace(c.DescriptionText) ? c.FormatShortRoleTags() : Truncate(c.DescriptionText, 54);
            sb.AppendLine($"- {c.Title}{qty}({cost}{star}): {desc}");
        }

        return sb.ToString().TrimEnd();
    }

    private static string BuildTurnDelta(
        CombatSnapshot snap,
        CombatSolutionSummary localSol,
        HashSet<string> knownCards,
        HashSet<string> knownPowers,
        HashSet<string> knownPotions,
        TurnIntroductions turnIntros)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"【R{snap.RoundNumber}】(约余{localSol.EstimatedRemainingTurns:F1}轮)");

        // 1. Player status line (omit zero-value clutter; surface Osty / Orbs / Stars)
        var statusParts = new List<string>
        {
            $"HP {snap.PlayerHp}/{snap.PlayerMaxHp}",
            $"费{snap.Energy}/{snap.MaxEnergy}"
        };
        if (snap.PlayerBlock > 0) statusParts.Add($"甲{snap.PlayerBlock}");
        if (snap.Stars > 0) statusParts.Add($"星{snap.Stars}");
        if (snap.WuppyHp > 0) statusParts.Add($"瓦皮 {snap.WuppyHp}/{(snap.WuppyMaxHp > 0 ? snap.WuppyMaxHp : snap.WuppyHp)}");
        if (snap.OstyHp > 0) statusParts.Add($"Osty {snap.OstyHp}/{(snap.OstyMaxHp > 0 ? snap.OstyMaxHp : snap.OstyHp)}");
        if (snap.OrbCapacity > 0 || snap.SafeOrbs.Count > 0)
        {
            string orbsText = snap.SafeOrbs.Count > 0
                ? string.Join(",", snap.SafeOrbs.Select(o => $"{o.Title}{o.PassiveVal}/{o.EvokeVal}"))
                : "空";
            statusParts.Add($"球[{orbsText}]({snap.SafeOrbs.Count}/{Math.Max(snap.OrbCapacity, snap.SafeOrbs.Count)})");
        }
        sb.AppendLine("我方: " + string.Join(" | ", statusParts));

        string playerPowerStr = FormatNonZeroPlayerPowers(snap, knownPowers, turnIntros);
        if (!string.IsNullOrEmpty(playerPowerStr))
        {
            sb.AppendLine("我方状态: " + playerPowerStr);
        }

        // 2. "⚠机制" tactical alerts line (enemies + player-side SANDPIT)
        IReadOnlyList<string> mechAlerts = EnemyTacticsClassifier.SummarizeCombatAlerts(snap.Enemies, snap.SafePlayerPowers);
        if (mechAlerts.Count > 0)
        {
            sb.AppendLine("⚠机制: " + string.Join("；", mechAlerts.Take(4)));
        }

        // 3. "⚡遗物" live counters & threshold semantics line
        List<string> liveRelicTags = FormatLiveRelicTags(snap.SafeRelics);
        if (liveRelicTags.Count > 0)
        {
            sb.AppendLine("⚡遗物: " + string.Join(" ", liveRelicTags));
        }

        // 4. Potions with belt capacity, first-seen brief description (<=30 chars), & EV guidance
        int maxSlots = Math.Max(1, snap.MaxPotionSlots);
        bool beltFull = snap.SafePotions.Count >= maxSlots;
        if (snap.SafePotions.Count > 0)
        {
            string slotTag = beltFull ? $"{snap.SafePotions.Count}/{maxSlots}满" : $"{snap.SafePotions.Count}/{maxSlots}";
            var potItems = new List<string>(snap.SafePotions.Count);
            foreach (PotionSnapshot p in snap.SafePotions)
            {
                string autoTag = p.IsAutomatic ? "[自动]" : "";
                string potKey = string.IsNullOrWhiteSpace(p.Id) ? p.Title : p.Id;
                bool needsDesc = !string.IsNullOrWhiteSpace(p.DescriptionText) &&
                                 !knownPotions.Contains(potKey) &&
                                 turnIntros.Potions.Add(potKey);
                if (needsDesc)
                {
                    knownPotions.Add(potKey);
                    potItems.Add($"{p.Title}{autoTag}({Truncate(p.DescriptionText, 30)})");
                }
                else
                {
                    potItems.Add($"{p.Title}{autoTag}");
                }
            }
            string evNote = localSol.SafePotionSuggestions.Count > 0
                ? $" → {string.Join("；", localSol.SafePotionSuggestions)}"
                : " → 建议留存";
            sb.AppendLine($"药水({slotTag}): {string.Join("、", potItems)}{evNote}");
        }

        // 5. Enemies (omit zero-value debuffs, include recent intent history)
        sb.AppendLine("敌方(左→右):");
        foreach (EnemyCombatSnapshot e in snap.Enemies)
        {
            string atk = e.SafeHits.Count > 0
                ? string.Join("+", e.SafeHits.Select(h => h.Repeats > 1 ? $"{h.SingleDamage}×{h.Repeats}" : $"{h.SingleDamage}"))
                : (!string.IsNullOrWhiteSpace(e.IntentSummary) ? e.IntentSummary : "非攻击");

            var parts = new List<string> { $"HP {e.Hp}/{e.MaxHp}" };
            if (e.Block > 0) parts.Add($"甲{e.Block}");
            parts.Add($"意:{atk}");

            if (e.SafeIntentHistory.Count > 0)
            {
                parts.Add($"史:{string.Join("→", e.SafeIntentHistory.TakeLast(3))}");
            }

            string ePowers = FormatEnemyPowersCompact(e, knownPowers, turnIntros);
            if (!string.IsNullOrEmpty(ePowers))
            {
                parts.Add(ePowers);
            }

            sb.AppendLine($"- {e.Name}: {string.Join(" | ", parts)}");
        }

        // 6. Hand (compact live engine stats for archived cards; brief description ONLY for newly generated/unexplained cards!)
        sb.AppendLine("手牌:");
        foreach (CardSnapshot c in snap.Hand)
        {
            sb.AppendLine("- " + FormatCompactHandCard(c, knownCards, turnIntros));
        }

        // 7. Draw-pile lookahead summary; expand pile details ONLY when hand has relevant pile-control cards
        DrawPileLookahead lookahead = DeckLookaheadAnalyzer.AnalyzeDrawPile(snap);
        sb.AppendLine($"抽牌预测: {lookahead.FormatBriefSummary()}");

        bool hasDiscardControl = snap.Hand.Any(c =>
            c.IsPlayable && (c.DescriptionText.Contains("弃牌堆") || c.DescriptionText.Contains("discard pile", StringComparison.OrdinalIgnoreCase)));
        bool hasDrawTutor = snap.Hand.Any(c =>
            c.IsPlayable && ((c.DescriptionText.Contains("抽牌堆") && (c.DescriptionText.Contains("选择") || c.DescriptionText.Contains("放入手牌"))) ||
                             c.DescriptionText.Contains("预见") || c.DescriptionText.Contains("scry", StringComparison.OrdinalIgnoreCase)));

        if (hasDiscardControl && snap.DiscardPile.Count > 0)
        {
            var discSummary = snap.DiscardPile.GroupBy(c => c.Title).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);
            sb.AppendLine($"弃牌堆({snap.DiscardPile.Count}): {string.Join("、", discSummary.Take(14))}");
        }
        if (hasDrawTutor && snap.DrawPile.Count > 0)
        {
            var drawSummary = snap.DrawPile.GroupBy(c => c.Title).Select(g => g.Count() > 1 ? $"{g.Key}×{g.Count()}" : g.Key);
            sb.AppendLine($"抽牌堆明细({snap.DrawPile.Count}): {string.Join("、", drawSummary.Take(14))}");
        }

        // 8. Objective defense check + Anti-anchoring Pareto Dual-Frontier references
        DefenseOutcome def = localSol.CurrentDefenseIfEndNow;
        string ostyNote = def.OstyHpAbsorbed > 0 ? $"/Osty承伤{def.OstyHpAbsorbed}" : "";
        string explNote = def.DeathExplosionDamage > 0 ? $"/含亡语{def.DeathExplosionDamage}" : "";
        sb.AppendLine($"防守核对: 立刻结束掉-{def.ExactHpLost} (来袭{def.TotalIncomingRaw}/有效甲{def.EffectiveEndBlock}{ostyNote}{explNote})");

        if (localSol.RecommendedPlans.Count > 0)
        {
            sb.AppendLine("本地求解参考(请独立复核机制与长战，勿盲从):");
            foreach (TurnPlanOption p in localSol.RecommendedPlans.Take(2))
            {
                string steps = p.Steps.Count > 0
                    ? string.Join("->", p.Steps.Select(s => string.IsNullOrEmpty(s.TargetEnemyName) ? s.CardTitle : $"{s.CardTitle}({s.TargetEnemyName})"))
                    : "直接结束";
                sb.AppendLine($"- [{p.Tag}] 掉{p.ExpectedHpLost} 伤{p.TotalDamageDealt} 余{p.RemainingEnergy}费: {steps}");
            }
        }

        sb.AppendLine("请输出本回合决策(<=130字)：1)牌序与目标([左N]/控牌选哪张) 2)药水交留(无药省略) 3)1句核心算账。");
        return sb.ToString().TrimEnd();
    }

    private static List<string> FormatLiveRelicTags(IReadOnlyList<RelicSnapshot> relics)
    {
        var tags = new List<string>();
        foreach (RelicSnapshot r in relics)
        {
            string id = r.Id.ToUpperInvariant();
            if (id.StartsWith("FAKE_", StringComparison.Ordinal))
            {
                continue;
            }

            if (id == "PEN_NIB" || id.Contains("PEN_NIB"))
            {
                int c = Math.Max(0, r.Counter);
                tags.Add(c >= 9 ? $"{r.Title}[9/10!下攻×2]" : $"{r.Title}[{c}/10]");
            }
            else if (id == "NUNCHAKU" || id.Contains("NUNCHAKU"))
            {
                int c = Math.Max(0, r.Counter);
                tags.Add(c >= 9 ? $"{r.Title}[9/10!下攻+1费]" : $"{r.Title}[{c}/10]");
            }
            else if (id == "POCKETWATCH")
            {
                tags.Add(r.Counter >= 0 ? $"{r.Title}[本轮{r.Counter}/3]" : $"{r.Title}[<=3牌+3抽]");
            }
            else if (id == "ORICHALCUM")
            {
                tags.Add($"{r.Title}[0甲+6]");
            }
            else if (id == "ART_OF_WAR")
            {
                tags.Add($"{r.Title}[0攻下轮+1费]");
            }
            else if (id == "VELVET_CHOKER")
            {
                tags.Add(r.Counter >= 0 ? $"{r.Title}[{r.Counter}/6]" : $"{r.Title}[限6牌]");
            }
            else if (id is "SHURIKEN" or "KUNAI" or "ORNAMENTAL_FAN" or "LETTER_OPENER")
            {
                if (r.Counter >= 0) tags.Add($"{r.Title}[{r.Counter}/3]");
            }
            else if (r.Counter >= 0)
            {
                tags.Add($"{r.Title}[{r.Counter}]");
            }
        }
        return tags;
    }

    private static string FormatCompactHandCard(
        CardSnapshot c,
        HashSet<string> knownCards,
        TurnIntroductions turnIntros)
    {
        string cost = c.CostsX ? "X费" : $"{c.Cost}费";
        string star = c.StarCost > 0 ? $"/{c.StarCost}星" : "";
        string unplayable = c.IsPlayable ? "" : "[不可打]";

        var stats = new List<string>();
        if (c.BaseDamage > 0) stats.Add(c.Hits > 1 ? $"{c.BaseDamage}×{c.Hits}伤" : $"{c.BaseDamage}伤");
        if (c.TargetAllEnemies && (c.BaseDamage > 0 || c.AppliesWeak > 0 || c.AppliesVulnerable > 0 || c.AppliesStrengthDown > 0)) stats.Add("全体");
        if (c.EffectiveBlock > 0 && !(c.Category == CardCategory.Power && c.IsStartOfTurnPeriodic)) stats.Add($"{c.EffectiveBlock}甲");
        if (c.DrawAmount > 0) stats.Add($"抽{c.DrawAmount}");
        if (c.AppliesVulnerable > 0) stats.Add($"易伤{c.AppliesVulnerable}");
        if (c.AppliesWeak > 0) stats.Add($"虚弱{c.AppliesWeak}");
        if (c.AppliesStrengthDown > 0) stats.Add($"降力{c.AppliesStrengthDown}");
        if (c.AppliesPoison > 0) stats.Add($"毒{c.AppliesPoison}");
        if (c.AppliesDoom > 0) stats.Add($"厄运{c.AppliesDoom}");
        if (c.GainsStrength > 0) stats.Add($"+{c.GainsStrength}力");
        if (c.GainsDexterity > 0) stats.Add($"+{c.GainsDexterity}敏");
        if (c.GainsIntangible > 0) stats.Add($"无实体{c.GainsIntangible}");
        if (c.GainsBuffer > 0) stats.Add($"缓冲{c.GainsBuffer}");
        if (c.GainsEnergy > 0) stats.Add($"+{c.GainsEnergy}费");
        if (c.GainsStars > 0) stats.Add($"+{c.GainsStars}星");
        if (c.UpgradesAllHand) stats.Add("升全手");
        else if (c.UpgradesOneHand) stats.Add("升1手");
        if (c.PerTurnBlock > 0) stats.Add($"每轮+{c.PerTurnBlock}甲");
        if (c.PerTurnSelfHpLoss > 0) stats.Add($"每轮-{c.PerTurnSelfHpLoss}血");
        if (c.EndsTurn) stats.Add("结束回合");
        if (c.Dynamics.HasFlag(CardDynamics.Exhaust)) stats.Add("消耗");
        if (c.Dynamics.HasFlag(CardDynamics.Retain)) stats.Add("保留");

        bool isKnown = knownCards.Contains(c.Title);
        string statStr = stats.Count > 0 ? $"|{string.Join(" ", stats)}" : "";

        if (isKnown)
        {
            return $"{c.Title}({cost}{star}{statStr}){unplayable}";
        }

        knownCards.Add(c.Title);
        turnIntros.Cards.Add(c.Title);
        string desc = string.IsNullOrWhiteSpace(c.DescriptionText) ? c.FormatShortRoleTags() : Truncate(c.DescriptionText, 50);
        return $"{c.Title}[新]({cost}{star}{statStr}){unplayable}: {desc}";
    }

    private static string FormatNonZeroPlayerPowers(
        CombatSnapshot snap,
        HashSet<string> knownPowers,
        TurnIntroductions turnIntros)
    {
        if (snap.SafePlayerPowers.Count > 0)
        {
            return FormatPowersList(snap.SafePlayerPowers, knownPowers, turnIntros);
        }

        var parts = new List<string>();
        PlayerDefensePowers p = snap.PlayerPowers;
        if (p.Strength != 0) parts.Add($"力量{p.Strength}");
        if (p.Dexterity != 0) parts.Add($"敏捷{p.Dexterity}");
        if (p.Plating > 0) parts.Add($"覆甲{p.Plating}");
        if (p.Disintegration > 0) parts.Add($"瓦解{p.Disintegration}");
        if (p.Buffer > 0) parts.Add($"缓冲{p.Buffer}");
        if (p.Intangible > 0) parts.Add($"无实体{p.Intangible}");
        if (p.Weak > 0) parts.Add($"虚弱{p.Weak}");
        if (p.Frail > 0) parts.Add($"脆弱{p.Frail}");
        if (p.RetainsBlock) parts.Add("留甲");
        return string.Join("、", parts);
    }

    private static string FormatEnemyPowersCompact(
        EnemyCombatSnapshot e,
        HashSet<string> knownPowers,
        TurnIntroductions turnIntros)
    {
        if (e.SafePowers.Count > 0)
        {
            return FormatPowersList(e.SafePowers, knownPowers, turnIntros);
        }

        var parts = new List<string>();
        if (e.Strength != 0) parts.Add($"力{e.Strength}");
        if (e.Vulnerable > 0) parts.Add($"易伤{e.Vulnerable}");
        if (e.Weak > 0) parts.Add($"虚弱{e.Weak}");
        if (e.Poison > 0) parts.Add($"毒{e.Poison}");
        if (e.Doom > 0) parts.Add($"厄运{e.Doom}");
        if (e.Plating > 0) parts.Add($"覆甲{e.Plating}");
        if (e.SlipperyStacks > 0) parts.Add($"滑溜{e.SlipperyStacks}");
        if (e.HardenedShellRemaining >= 0) parts.Add($"硬壳余{e.HardenedShellRemaining}");
        return string.Join("、", parts);
    }

    private static string FormatPowersList(
        IReadOnlyList<PowerInfoSnapshot> powers,
        HashSet<string> knownPowers,
        TurnIntroductions turnIntros)
    {
        var items = new List<string>(powers.Count);
        foreach (PowerInfoSnapshot p in powers)
        {
            string norm = EnemyTacticsClassifier.NormalizePowerId(p.Id);
            bool isBasic = norm is "STRENGTH" or "DEXTERITY" or "VULNERABLE" or "WEAK" or "FRAIL" or "POISON" or "DOOM" or "PLATING" or "BUFFER" or "INTANGIBLE";
            if (!isBasic && !string.IsNullOrWhiteSpace(p.DescriptionText) && !knownPowers.Contains(norm))
            {
                knownPowers.Add(norm);
                turnIntros.Powers.Add(norm);
                items.Add($"{p.Title}({p.Amount}:{Truncate(p.DescriptionText, 50)})");
            }
            else
            {
                items.Add(p.Amount != 0 ? $"{p.Title}({p.Amount})" : p.Title);
            }
        }
        return string.Join("、", items);
    }

    private static string Truncate(string s, int maxLen) =>
        string.IsNullOrEmpty(s) || s.Length <= maxLen ? s : s.Substring(0, maxLen) + "...";
}
