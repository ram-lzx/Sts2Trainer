using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core;

public sealed record DraftOptionScore(
    int Rank,
    string CardId,
    string Title,
    bool IsSkip,
    int Score,
    string ShortTags,
    string OneLineReason);

public sealed record DraftRecommendationSummary(
    int ActNumber,
    int DeckSize,
    int Cycle2Size,
    IReadOnlyList<DraftOptionScore> RankedOptions);

/// <summary>
/// Context-aware draft synergy ranker (including Skip baseline).
/// Evaluates Enabler<->Payoff synergies, Act pacing gaps, two-cycle deck bloat,
/// and produces a concise 1-line reason per option (no text walls).
/// </summary>
public static class DraftSynergyRanker
{
    public static DraftRecommendationSummary EvaluateAll(
        IReadOnlyList<CardSnapshot> currentDeck,
        IReadOnlyList<CardSnapshot> offeredCards,
        int actIndex,
        int playerHp,
        int playerMaxHp,
        int postCombatHeal = 0)
    {
        int actNumber = Math.Max(1, actIndex + 1);
        int deckSize = currentDeck.Count;
        int cycle2Size = currentDeck.Count(c => !c.LeavesCycleAfterFirstPlay);

        // Deck profile counts for synergy & gap detection
        int frontloadCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.FrontloadDamage));
        int aoeCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.AoE));
        int blockCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.Block) || c.Roles.HasFlag(CardRoles.StrengthDown) || c.Roles.HasFlag(CardRoles.Weak));
        int drawCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.Draw));
        int energyCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.EnergyOrStars));
        int vulnCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.Vulnerable));
        int weakOrStrDownCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.Weak) || c.Roles.HasFlag(CardRoles.StrengthDown));
        int scalingCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.BuffScaling));

        // Synergy anchors present in current deck
        int exhaustAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.ExhaustSynergy));
        int exhaustCards = currentDeck.Count(c => c.Dynamics.HasFlag(CardDynamics.Exhaust));
        int discardAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.DiscardSynergy) || c.Roles.HasFlag(CardRoles.Sly));
        int forgeStarAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.ForgeOrStarsPayoff) || c.StarCost > 0);
        int ostyAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.OstyOrSummon));
        int highCostCount = currentDeck.Count(c => !c.CostsX && c.Cost >= 2);
        double avgCost = ComputeAvgCost(currentDeck);
        bool lowHp = playerMaxHp > 0 && (double)playerHp / playerMaxHp < 0.55;

        // Dynamic Skip baseline: low in thin starter decks, climbs steadily as 2nd-cycle size bloats.
        double skipScore = 44.0 + Math.Max(0, cycle2Size - 14) * 1.45;
        string skipReason = cycle2Size >= 22
            ? $"次轮牌库已厚({cycle2Size}张)，无明确协同/过牌建议跳过"
            : "仅在三张均不补短板且无联动时跳过";

        var rawItems = new List<(string Id, string Title, bool IsSkip, double Score, string Tags, string Reason)>();

        foreach (CardSnapshot card in offeredCards)
        {
            double score = 46.0;
            var reasons = new List<(double Weight, string Text)>();

            // 1. Enabler <-> Payoff Synergies (highest priority signals)
            if (exhaustAnchors > 0 && (card.Dynamics.HasFlag(CardDynamics.Exhaust) || card.Roles.HasFlag(CardRoles.ExhaustSynergy)))
            {
                double bonus = 14.0 + Math.Min(8.0, exhaustAnchors * 3.0);
                score += bonus;
                reasons.Add((bonus, "触发卡组消耗体系联动"));
            }
            else if (exhaustCards >= 3 && card.Roles.HasFlag(CardRoles.ExhaustSynergy))
            {
                score += 16.0;
                reasons.Add((16.0, $"与现有 {exhaustCards} 张消耗牌强协同"));
            }

            if (discardAnchors > 0 && (card.Roles.HasFlag(CardRoles.Sly) || card.Roles.HasFlag(CardRoles.DiscardSynergy)))
            {
                double bonus = card.Roles.HasFlag(CardRoles.Sly) ? 16.0 : 12.0;
                score += bonus;
                reasons.Add((bonus, card.Roles.HasFlag(CardRoles.Sly) ? "狡诈免费触发，强契合弃牌运转" : "契合现有弃牌/狡诈体系"));
            }

            if (forgeStarAnchors > 0 && (card.Roles.HasFlag(CardRoles.ForgeOrStarsPayoff) || card.Roles.HasFlag(CardRoles.EnergyOrStars)))
            {
                score += 12.0;
                reasons.Add((12.0, "强化星辰/锻造核心链路"));
            }

            if (ostyAnchors >= 2 && card.Roles.HasFlag(CardRoles.OstyOrSummon))
            {
                score += 12.0;
                reasons.Add((12.0, "强化 Osty/召唤体系联动"));
            }

            // 2. Action economy (Draw & Energy/Stars scale with deck size & cost curve)
            if (card.Roles.HasFlag(CardRoles.Draw))
            {
                double drawBonus = (drawCount <= 2 ? 15.0 : 9.0) + Math.Min(4.0, Math.Max(0, card.DrawAmount - 1) * 2.5);
                score += drawBonus;
                reasons.Add((drawBonus, drawCount <= 1 ? "当前极缺过牌，大幅防鬼抽" : "自带过牌润滑，不拖慢运转"));
            }

            if (card.Roles.HasFlag(CardRoles.EnergyOrStars))
            {
                double eBonus = (avgCost >= 1.25 || highCostCount >= 3) ? 16.0 : (energyCount == 0 ? 12.0 : 8.0);
                score += eBonus;
                reasons.Add((eBonus, highCostCount >= 3 ? "牌组偏高费，产费/星收益极高" : "提供额外行动资源"));
            }

            // 3. Status multipliers & high-value defensive tech (StrengthDown / Weak / Vulnerable)
            if (card.Roles.HasFlag(CardRoles.StrengthDown))
            {
                double sdBonus = card.Roles.HasFlag(CardRoles.AoE) ? 16.0 : 12.0;
                if (lowHp) sdBonus += 4.0;
                score += sdBonus;
                reasons.Add((sdBonus, card.Roles.HasFlag(CardRoles.AoE) ? "群体降攻极强防多段/群怪" : "降攻减伤应对高伤回合"));
            }

            if (card.Roles.HasFlag(CardRoles.Weak))
            {
                double wkBonus = weakOrStrDownCount == 0 ? 13.0 : 7.0;
                if (actNumber >= 2) wkBonus += 3.0;
                score += wkBonus;
                reasons.Add((wkBonus, weakOrStrDownCount == 0 ? "补足虚弱(-25%敌伤)减伤乘区" : "稳定补强虚弱覆盖"));
            }

            if (card.Roles.HasFlag(CardRoles.Vulnerable))
            {
                double vBonus = vulnCount == 0 ? 13.0 : 6.0;
                if (actNumber == 1) vBonus += 4.0;
                score += vBonus;
                reasons.Add((vBonus, vulnCount == 0 ? "补易伤(+50%增伤乘区)加速斩杀" : "增强易伤爆发覆盖"));
            }

            // 3.5 Periodic DCF Powers (e.g. Crimson Mantle 1 HP -> 7/10 Block/turn, Demon Form, Metallicize)
            double periodicNet =
                card.PerTurnBlock * 1.35 +
                card.PerTurnDamage * 0.95 +
                card.PerTurnStrength * 3.8 +
                card.PerTurnDraw * 4.5 +
                card.PerTurnEnergy * 6.0 -
                card.PerTurnSelfHpLoss * (postCombatHeal >= 6 ? 0.35 : 1.5);

            if (card.Category == CardCategory.Power && periodicNet >= 3.5)
            {
                double costAdj = card.Cost <= 1 ? 1.15 : (card.Cost == 2 ? 0.92 : 0.78);
                double dcfBonus = Math.Min(28.0, periodicNet * 2.4 * costAdj);
                score += dcfBonus;
                if (card.PerTurnBlock >= 5 && card.PerTurnSelfHpLoss > 0)
                {
                    string sustainNote = postCombatHeal >= 6
                        ? $"每回合{card.PerTurnSelfHpLoss}血换{card.PerTurnBlock}甲，战后回血完美抵扣近乎白嫖"
                        : $"每回合{card.PerTurnSelfHpLoss}血换{card.PerTurnBlock}甲，高性价比持久防线";
                    reasons.Add((dcfBonus, sustainNote));
                }
                else
                {
                    reasons.Add((dcfBonus, "高收益跨回合持续产出能力牌，长战价值极高"));
                }
            }

            // 4. Act-specific pacing jobs
            if (actNumber == 1)
            {
                if (card.Roles.HasFlag(CardRoles.FrontloadDamage) && frontloadCount <= 7)
                {
                    score += 11.0;
                    reasons.Add((11.0, "Act 1 急需前期直伤过精英"));
                }
                if (card.Roles.HasFlag(CardRoles.AoE) && aoeCount == 0)
                {
                    score += 9.0;
                    reasons.Add((9.0, "提前补群体清杂(AoE)"));
                }
                if (card.Category == CardCategory.Power && !card.Roles.HasFlag(CardRoles.FrontloadDamage) && card.PerTurnBlock < 4 && frontloadCount <= 6)
                {
                    score -= 6.0;
                    reasons.Add((5.0, "Act 1 缺直伤时慢速启动易吃战损"));
                }
            }
            else if (actNumber == 2)
            {
                if (card.Roles.HasFlag(CardRoles.AoE) && aoeCount == 0)
                {
                    score += 16.0;
                    reasons.Add((16.0, "补齐 Act 2 急缺群体清杂(AoE)"));
                }
                if (card.Roles.HasFlag(CardRoles.Block) && (blockCount <= 6 || lowHp))
                {
                    score += 10.0;
                    reasons.Add((10.0, "加固 Act 2 中期防线"));
                }
                if (card.Roles.HasFlag(CardRoles.BuffScaling) && scalingCount <= 1)
                {
                    score += 10.0;
                    reasons.Add((10.0, "开始补足中后期成长(Scaling)"));
                }
            }
            else
            {
                if (card.Roles.HasFlag(CardRoles.BuffScaling) && scalingCount <= 2)
                {
                    score += 14.0;
                    reasons.Add((14.0, $"Act {actNumber} 高血量/Boss 刚需成长"));
                }
                if (card.Roles.HasFlag(CardRoles.Block) && lowHp)
                {
                    score += 10.0;
                    reasons.Add((10.0, "低血线急需高防保命"));
                }
            }

            // 5. Deck dynamics adjustments (pseudo-bloat vs true bloat)
            if (card.LeavesCycleAfterFirstPlay)
            {
                score += 4.5; // Does not dilute 2nd cycle
            }
            else if (cycle2Size >= 20 && !card.Roles.HasFlag(CardRoles.Draw) && reasons.Count == 0)
            {
                score -= 9.0;
                reasons.Add((9.0, "纯占位膨胀牌，拖慢次轮核心上手"));
            }

            if (card.Dynamics.HasFlag(CardDynamics.Retain))
            {
                score += 4.5;
                reasons.Add((4.5, "保留机制降低鬼抽方差"));
            }

            if (card.IsUpgraded)
            {
                score += 4.0;
            }

            if (!card.CostsX && card.Cost >= 2 && energyCount == 0 && avgCost >= 1.2)
            {
                score -= 5.0;
                reasons.Add((5.0, "牌组缺产费，2+费卡易卡手"));
            }

            int clamped = (int)Math.Clamp(Math.Round(score), 10, 99);
            string topReason = reasons.Count > 0
                ? string.Join("；", reasons.OrderByDescending(r => r.Weight).Select(r => r.Text).Distinct().Take(2))
                : "常规功能过渡牌，按当前路线权衡";

            rawItems.Add((card.Id, card.Title, false, clamped, card.FormatShortRoleTags(), topReason));
        }

        rawItems.Add(("SKIP", "跳过不拿", true, (int)Math.Clamp(Math.Round(skipScore), 10, 95), "精简牌库", skipReason));

        List<DraftOptionScore> ranked = rawItems
            .OrderByDescending(x => x.Score)
            .Select((x, idx) => new DraftOptionScore(
                Rank: idx + 1,
                CardId: x.Id,
                Title: x.Title,
                IsSkip: x.IsSkip,
                Score: (int)x.Score,
                ShortTags: x.Tags,
                OneLineReason: x.Reason))
            .ToList();

        return new DraftRecommendationSummary(actNumber, deckSize, cycle2Size, ranked);
    }

    private static double ComputeAvgCost(IReadOnlyList<CardSnapshot> cards)
    {
        int sum = 0;
        int count = 0;
        foreach (CardSnapshot c in cards)
        {
            if (c.CostsX || c.Cost < 0 || c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable))
            {
                continue;
            }
            sum += c.Cost;
            count++;
        }
        return count == 0 ? 0.0 : (double)sum / count;
    }
}
