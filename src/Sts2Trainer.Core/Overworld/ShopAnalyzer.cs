using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core.Overworld;

public enum ShopItemKind
{
    CardRemoval,
    Relic,
    Card,
    Potion
}

public sealed record ShopItemCandidate(
    int Index,
    ShopItemKind Kind,
    string Id,
    string Title,
    int Cost,
    bool IsAffordable,
    CardSnapshot? Card = null,
    PotionSnapshot? Potion = null,
    string DescriptionText = "");

public sealed record ShopPurchaseDecision(
    int Index,
    ShopItemKind Kind,
    string Title,
    int Cost,
    int PriorityScore,
    string Reason);

/// <summary>
/// Pure-C# Shop decision evaluator for both coaching and headless Benchmark AutoSlay.
/// Prioritizes: removing Curses/Basic Strikes -> high-impact Relics -> high-synergy Draft cards -> Tier S/A Potions when slots open.
/// </summary>
public static class ShopAnalyzer
{
    public static ShopPurchaseDecision? PickNextPurchase(
        IReadOnlyList<ShopItemCandidate> items,
        IReadOnlyList<CardSnapshot> currentDeck,
        int gold,
        int actIndex,
        int playerHp,
        int playerMaxHp,
        int currentPotionCount,
        int maxPotionSlots,
        int postCombatHeal = 0,
        string? actBossId = null)
    {
        var affordable = items.Where(i => i.IsAffordable && i.Cost <= gold).ToList();
        if (affordable.Count == 0) return null;

        int curses = currentDeck.Count(c => c.Category == CardCategory.Curse);
        int basicStrikes = currentDeck.Count(c => c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase));
        int basicDefends = currentDeck.Count(c => c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase));
        double hpRatio = playerMaxHp > 0 ? (double)playerHp / playerMaxHp : 1.0;

        // Pre-rank all affordable shop cards using DraftSynergyRanker
        var cardScores = new Dictionary<int, int>();
        var shopCards = affordable.Where(i => i.Kind == ShopItemKind.Card && i.Card != null).ToList();
        if (shopCards.Count > 0)
        {
            DraftRecommendationSummary draftEval = DraftSynergyRanker.EvaluateAll(
                currentDeck,
                shopCards.Select(s => s.Card!).ToList(),
                actIndex,
                playerHp,
                playerMaxHp,
                postCombatHeal,
                actBossId: actBossId);

            var scoreById = draftEval.RankedOptions
                .Where(r => !r.IsSkip)
                .GroupBy(r => r.CardId)
                .ToDictionary(g => g.Key, g => g.First().Score);

            foreach (ShopItemCandidate sc in shopCards)
            {
                if (scoreById.TryGetValue(sc.Card!.Id, out int s))
                {
                    cardScores[sc.Index] = s;
                }
            }
        }

        ShopPurchaseDecision? best = null;
        foreach (ShopItemCandidate item in affordable)
        {
            int score = 0;
            string reason = "";

            switch (item.Kind)
            {
                case ShopItemKind.CardRemoval:
                    if (curses > 0 && item.Cost <= 125)
                    {
                        score = 92;
                        reason = "优先清除诅咒牌，显著提升手牌质量";
                    }
                    else if ((basicStrikes >= 3 || basicDefends >= 4) && item.Cost <= 100 && currentDeck.Count >= 11)
                    {
                        score = 76;
                        reason = "低价删基础牌精简次轮循环";
                    }
                    break;

                case ShopItemKind.Relic:
                    if (item.Cost <= gold)
                    {
                        int relicVal = RelicEvaluator.ScoreRelic(
                            item.Id,
                            item.Title,
                            item.DescriptionText,
                            currentDeck,
                            actIndex,
                            playerHp,
                            playerMaxHp,
                            postCombatHeal);

                        // Only buy relics that genuinely fit the deck (e.g. rejects Chemical X with 0 X-cost cards!)
                        if (relicVal >= 72)
                        {
                            score = relicVal - (item.Cost >= 230 ? 5 : 0);
                            reason = $"高契合永久遗物(评估{relicVal})，全流程复利";
                        }
                    }
                    break;

                case ShopItemKind.Card:
                    if (cardScores.TryGetValue(item.Index, out int draftScore) && draftScore >= 66)
                    {
                        // Only spend gold on genuinely strong synergy/core cards
                        score = draftScore + (item.Cost <= 60 ? 6 : 0);
                        reason = $"高协同核心卡(评分{draftScore})，值得用金币直购";
                    }
                    break;

                case ShopItemKind.Potion:
                    if (currentPotionCount < maxPotionSlots && item.Potion != null)
                    {
                        PotionTier tier = PotionValueEvaluator.ClassifyTier(item.Potion);
                        if (tier == PotionTier.S && item.Cost <= 110)
                        {
                            score = hpRatio < 0.60 ? 86 : 75;
                            reason = "S级决胜保命药水，性价比极高";
                        }
                        else if (tier == PotionTier.A && item.Cost <= 85 && (actIndex >= 1 || hpRatio < 0.65))
                        {
                            score = 70;
                            reason = "A级精英/Boss 战力药水";
                        }
                    }
                    break;
            }

            if (score >= 66 && (best == null || score > best.PriorityScore))
            {
                best = new ShopPurchaseDecision(item.Index, item.Kind, item.Title, item.Cost, score, reason);
            }
        }

        return best;
    }

    public static double ScoreCardForRemoval(CardSnapshot c)
    {
        if (c.Category == CardCategory.Curse) return 100.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return c.IsUpgraded ? 62.0 : 80.0;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return c.IsUpgraded ? 55.0 : 72.0;
        if (c.Category == CardCategory.Power) return 5.0;
        return 20.0;
    }
}
