using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Sts2Trainer.Core.Overworld;

public sealed record EventOptionSnapshot(
    int Index,
    string Title,
    string Description,
    bool IsLocked,
    bool IsProceed,
    string? RelicId = null,
    string? RawRelicDescription = null);

public sealed record EventOptionEvaluation(
    int Rank,
    int OptionIndex,
    string Title,
    int Score,
    string RiskTag,
    string OneLineReason);

public sealed record EventAnalysisSummary(
    string EventTitle,
    int PlayerHp,
    int PlayerMaxHp,
    int Gold,
    int DeckSize,
    IReadOnlyList<EventOptionEvaluation> RankedOptions);

/// <summary>
/// Parses event option titles and descriptions (Chinese & English) and scores each choice
/// against the player's current HP ratio, Gold, Deck size, and Act progression.
/// </summary>
public static partial class EventAnalyzer
{
    [GeneratedRegex(@"(?:失去|受到)\s*(\d+)\s*点?(?:生命|伤害|最大生命)|lose\s*(\d+)\s*(?:hp|max hp)|take\s*(\d+)\s*damage", RegexOptions.IgnoreCase)]
    private static partial Regex HpCostRegex();

    [GeneratedRegex(@"(?:回复|恢复)\s*(\d+)\s*点?生命|heal\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex HealRegex();

    [GeneratedRegex(@"(?:获得|得到)\s*(\d+)\s*金币|gain\s*(\d+)\s*gold", RegexOptions.IgnoreCase)]
    private static partial Regex GoldGainRegex();

    [GeneratedRegex(@"(?:失去|花费)\s*(\d+)\s*金币|lose\s*(\d+)\s*gold", RegexOptions.IgnoreCase)]
    private static partial Regex GoldCostRegex();

    [GeneratedRegex(@"(?:失去|受到)\s*(\d+)\s*%\s*(?:的)?(?:最大)?生命|lose\s*(\d+)\s*%\s*(?:of\s+your\s+)?(?:max\s+)?hp", RegexOptions.IgnoreCase)]
    private static partial Regex HpPctCostRegex();

    [GeneratedRegex(@"(?:回复|恢复)\s*(\d+)\s*%\s*(?:的)?(?:最大)?生命|heal\s*(\d+)\s*%\s*(?:of\s+your\s+)?(?:max\s+)?hp", RegexOptions.IgnoreCase)]
    private static partial Regex HealPctRegex();

    public static EventAnalysisSummary Analyze(
        string eventTitle,
        IReadOnlyList<EventOptionSnapshot> options,
        int playerHp,
        int playerMaxHp,
        int gold,
        int deckSize,
        int actIndex,
        IReadOnlyList<CardSnapshot>? currentDeck = null,
        int postCombatHeal = 0)
    {
        double hpRatio = playerMaxHp > 0 ? Math.Clamp((double)playerHp / playerMaxHp, 0.0, 1.0) : 1.0;
        IReadOnlyList<CardSnapshot> safeDeck = currentDeck ?? Array.Empty<CardSnapshot>();
        var results = new List<(EventOptionSnapshot Opt, double Score, string RiskTag, string Reason)>();

        foreach (EventOptionSnapshot opt in options)
        {
            if (opt.IsLocked || opt.IsProceed)
            {
                continue;
            }

            string cleanTitle = CardTextSemanticParser.StripFormatting(opt.Title);
            string cleanDesc = CardTextSemanticParser.StripFormatting(opt.Description);
            string full = $"{cleanTitle} {cleanDesc}";
            string lower = full.ToLowerInvariant();

            double score = 50.0;
            var positives = new List<(double W, string Text)>();
            var negatives = new List<(double W, string Text)>();
            bool highRisk = false;

            // 0. Direct Relic Evaluation (Ancient Blessings like Neow / Tezcatara / Pael / Nonupeipe & Relic Events!)
            bool evaluatedExplicitRelic = false;
            if (!string.IsNullOrWhiteSpace(opt.RelicId))
            {
                int relicScore = RelicEvaluator.ScoreRelic(
                    opt.RelicId,
                    cleanTitle,
                    opt.RawRelicDescription ?? opt.Description,
                    safeDeck,
                    actIndex,
                    playerHp,
                    playerMaxHp,
                    postCombatHeal);
                // Center around 50 baseline so a 92-score Energy relic becomes ~86 while an 18-score brick becomes ~24
                double delta = (relicScore - 50) * 0.85;
                score += delta;
                evaluatedExplicitRelic = true;
                string cleanRelicDesc = CardTextSemanticParser.StripFormatting(opt.RawRelicDescription ?? "");
                string shortEffect = cleanRelicDesc.Length > 34 ? cleanRelicDesc[..34] + "…" : cleanRelicDesc;
                if (delta >= 0)
                {
                    positives.Add((Math.Max(5.0, delta), $"赐福遗物评分{relicScore}{(string.IsNullOrEmpty(shortEffect) ? "" : $": {shortEffect}")}"));
                }
                else
                {
                    negatives.Add((Math.Abs(delta), $"遗物与当前牌组不契合(评分{relicScore})"));
                }
            }

            // 1. Positive rewards
            if (full.Contains("移除") || lower.Contains("remove a card") || lower.Contains("remove "))
            {
                double b = deckSize >= 15 ? 19.0 : 14.0;
                score += b;
                positives.Add((b, "删牌精简牌库(高保值)"));
            }

            if (full.Contains("升级") || lower.Contains("upgrade"))
            {
                double b = full.Contains("所有") || lower.Contains("all ") ? 24.0 : (actIndex == 0 ? 16.0 : 13.0);
                score += b;
                positives.Add((b, "升级卡牌稳定提战力"));
            }

            if (!evaluatedExplicitRelic && (full.Contains("遗物") || lower.Contains("relic")))
            {
                double b = full.Contains("稀有") || lower.Contains("rare") ? 22.0 : 18.0;
                score += b;
                positives.Add((b, "获取遗物长期收益高"));
            }

            if (full.Contains("附魔") || lower.Contains("enchant"))
            {
                score += 15.0;
                positives.Add((15.0, "卡牌附魔提升单卡上限"));
            }

            if (full.Contains("变化") || full.Contains("转化") || lower.Contains("transform"))
            {
                score += 11.0;
                positives.Add((11.0, "转化基础牌有高上限"));
            }

            if (full.Contains("复制") || lower.Contains("duplicate"))
            {
                score += 13.0;
                positives.Add((13.0, "复制核心卡放大体系"));
            }

            if (full.Contains("最大生命") && (full.Contains("获得") || full.Contains("提高") || lower.Contains("gain") || lower.Contains("max hp")))
            {
                score += 10.0;
                positives.Add((10.0, "提高最大生命上限"));
            }

            Match healMatch = HealRegex().Match(full);
            Match healPctMatch = HealPctRegex().Match(full);
            if (healMatch.Success || healPctMatch.Success || full.Contains("回满") || lower.Contains("heal to full"))
            {
                double b = hpRatio < 0.50 ? 23.0 : (hpRatio < 0.75 ? 11.0 : 1.5);
                score += b;
                positives.Add((b, hpRatio < 0.55 ? "当前血线偏低，回血收益极高" : "血量健康，回血收益有限"));
            }

            Match goldGain = GoldGainRegex().Match(full);
            if (goldGain.Success)
            {
                int g = ParseFirstGroup(goldGain);
                double b = Math.Min(18.0, g / 12.0);
                score += b;
                positives.Add((b, $"获得 {g} 金币"));
            }

            // 2. Costs & Risks
            int explicitHpCost = 0;
            Match hpCost = HpCostRegex().Match(full);
            Match hpPctCost = HpPctCostRegex().Match(full);
            if (hpCost.Success)
            {
                explicitHpCost = ParseFirstGroup(hpCost);
            }
            else if (hpPctCost.Success && playerMaxHp > 0)
            {
                int pctVal = ParseFirstGroup(hpPctCost);
                explicitHpCost = (int)Math.Ceiling(playerMaxHp * (pctVal / 100.0));
            }

            if (explicitHpCost > 0)
            {
                int dmg = explicitHpCost;
                if (dmg >= playerHp)
                {
                    score -= 70.0;
                    highRisk = true;
                    negatives.Add((70.0, $"扣血 {dmg} 直接致死！"));
                }
                else
                {
                    double pct = playerMaxHp > 0 ? (double)dmg / playerMaxHp : 0.2;
                    double penalty = hpRatio < 0.45 ? pct * 90.0 : pct * 44.0;
                    score -= penalty;
                    if (hpRatio < 0.45 || pct >= 0.25) highRisk = true;
                    negatives.Add((penalty, $"付出 {dmg} 血代价"));
                }
            }

            if (full.Contains("诅咒") || lower.Contains("curse"))
            {
                double penalty = 18.0;
                score -= penalty;
                highRisk = true;
                negatives.Add((penalty, "塞入诅咒污染抽牌"));
            }

            Match goldCost = GoldCostRegex().Match(full);
            if (goldCost.Success)
            {
                int spent = ParseFirstGroup(goldCost);
                double penalty = Math.Min(12.0, spent / 20.0);
                score -= penalty;
                negatives.Add((penalty, $"花费 {spent} 金币"));
            }

            if (full.Contains("离开") || full.Contains("无视") || lower.Contains("leave") || lower.Contains("ignore"))
            {
                positives.Add((1.0, "零风险直接离开"));
            }

            string riskTag = highRisk
                ? "高风险"
                : negatives.Count > 0
                    ? "有代价"
                    : "稳健";

            var reasonParts = new List<string>();
            if (positives.Count > 0)
            {
                reasonParts.Add(positives.OrderByDescending(x => x.W).First().Text);
            }
            if (negatives.Count > 0)
            {
                reasonParts.Add(negatives.OrderByDescending(x => x.W).First().Text);
            }

            string reason = reasonParts.Count > 0
                ? string.Join("，但", reasonParts)
                : "效果特殊，结合当前牌组按需选择";

            results.Add((opt, Math.Clamp(score, 5.0, 99.0), riskTag, reason));
        }

        List<EventOptionEvaluation> ranked = results
            .OrderByDescending(x => x.Score)
            .Select((x, idx) => new EventOptionEvaluation(
                Rank: idx + 1,
                OptionIndex: x.Opt.Index,
                Title: CardTextSemanticParser.StripFormatting(x.Opt.Title),
                Score: (int)Math.Round(x.Score),
                RiskTag: x.RiskTag,
                OneLineReason: x.Reason))
            .ToList();

        return new EventAnalysisSummary(
            EventTitle: CardTextSemanticParser.StripFormatting(eventTitle),
            PlayerHp: playerHp,
            PlayerMaxHp: playerMaxHp,
            Gold: gold,
            DeckSize: deckSize,
            RankedOptions: ranked);
    }

    private static int ParseFirstGroup(Match m)
    {
        for (int i = 1; i < m.Groups.Count; i++)
        {
            if (m.Groups[i].Success && int.TryParse(m.Groups[i].Value, out int val))
            {
                return val;
            }
        }
        return 0;
    }
}
