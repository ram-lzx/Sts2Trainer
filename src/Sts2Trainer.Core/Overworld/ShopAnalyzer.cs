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

public sealed record ShopItemEvaluation(
    int Index,
    ShopItemKind Kind,
    string Id,
    string Title,
    int Cost,
    bool IsAffordable,
    int Score,
    string Reason);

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
    public static int GetBuyThreshold(int actIndex, int floor) => (actIndex >= 2 && floor >= 40) ? 52 : 66;

    public static int GetGoldReserve(bool hasSealOfGold, int actIndex) => hasSealOfGold ? (actIndex >= 2 ? 30 : 45) : 0;

    public static IReadOnlyList<ShopItemEvaluation> EvaluateAllCandidates(
        IReadOnlyList<ShopItemCandidate> items,
        IReadOnlyList<CardSnapshot> currentDeck,
        int gold,
        int actIndex,
        int playerHp,
        int playerMaxHp,
        int currentPotionCount,
        int maxPotionSlots,
        int postCombatHeal = 0,
        string? actBossId = null,
        int ascensionLevel = 0,
        bool hasSealOfGold = false,
        int floor = 0,
        int maxEnergy = 3,
        IReadOnlyList<string>? currentRelicIds = null)
    {
        if (items.Count == 0) return Array.Empty<ShopItemEvaluation>();

        double priceMult = ascensionLevel >= 6 ? 1.25 : 1.0; // A6 Inflation
        int reserve = GetGoldReserve(hasSealOfGold, actIndex);
        int spendableGold = Math.Max(0, gold - reserve);
        bool isAct3Clearance = actIndex >= 2 && floor >= 40;
        int removalMaxCost = (int)Math.Round((isAct3Clearance ? 200 : 125) * priceMult);
        int basicRemovalMaxCost = (int)Math.Round((isAct3Clearance ? 200 : 100) * priceMult);

        int curses = currentDeck.Count(c => c.Category == CardCategory.Curse);
        int basicStrikes = currentDeck.Count(c => c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase));
        int basicDefends = currentDeck.Count(c => c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase));
        double hpRatio = playerMaxHp > 0 ? (double)playerHp / playerMaxHp : 1.0;

        // Pre-rank all stocked shop cards using DraftSynergyRanker
        var cardScores = new Dictionary<int, int>();
        var shopCards = items.Where(i => i.Kind == ShopItemKind.Card && i.Card != null).ToList();
        if (shopCards.Count > 0)
        {
            DraftRecommendationSummary draftEval = DraftSynergyRanker.EvaluateAll(
                currentDeck,
                shopCards.Select(s => s.Card!).ToList(),
                actIndex,
                playerHp,
                playerMaxHp,
                postCombatHeal,
                actBossId: actBossId,
                ascensionLevel: ascensionLevel,
                currentRelicIds: currentRelicIds,
                floor: floor,
                gold: gold,
                maxEnergy: maxEnergy);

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

        int buyThreshold = GetBuyThreshold(actIndex, floor);
        var results = new List<ShopItemEvaluation>(items.Count);
        foreach (ShopItemCandidate item in items)
        {
            int score = 0;
            string reason = "";

            switch (item.Kind)
            {
                case ShopItemKind.CardRemoval:
                    if (curses > 0 && item.Cost <= removalMaxCost)
                    {
                        score = 92;
                        reason = isAct3Clearance ? "终局清仓：优先清除诅咒牌" : "优先清除诅咒牌，显著提升手牌质量";
                    }
                    else if ((basicStrikes >= 3 || basicDefends >= 4) && item.Cost <= basicRemovalMaxCost && currentDeck.Count >= 11)
                    {
                        score = 76;
                        reason = isAct3Clearance ? "终局清仓：删基础牌压缩决战循环" : "低价删基础牌精简次轮循环";
                    }
                    if (score > 0 && OverworldValueModel.Active is { } remMl && currentDeck.Count > 0)
                    {
                        CardSnapshot remTarget = currentDeck.OrderByDescending(ScoreCardForRemoval).First();
                        var baseState = new OverworldFeatureState(actIndex, floor, playerHp, playerMaxHp, gold, maxEnergy, currentDeck, currentRelicIds, actBossId);
                        int mlRemDelta = remMl.ComputeCardRemovalDeltaScore(baseState, remTarget, item.Cost);
                        if (mlRemDelta != 0)
                        {
                            score = Math.Clamp(score + mlRemDelta, 0, 100);
                            if (Math.Abs(mlRemDelta) >= 3)
                            {
                                reason += $" [ML {(mlRemDelta > 0 ? "+" : "")}{mlRemDelta}]";
                            }
                        }
                    }
                    break;

                case ShopItemKind.Relic:
                {
                    int relicVal = RelicEvaluator.ScoreRelic(
                        item.Id,
                        item.Title,
                        item.DescriptionText,
                        currentDeck,
                        actIndex,
                        playerHp,
                        playerMaxHp,
                        postCombatHeal,
                        maxEnergy,
                        currentRelicIds,
                        floor,
                        gold,
                        actBossId);

                    if (relicVal >= 72)
                    {
                        score = relicVal - (item.Cost >= (int)Math.Round(230 * priceMult) && !isAct3Clearance ? 5 : 0);
                        reason = $"高契合永久遗物(评估{relicVal})，全流程复利";
                    }
                    else
                    {
                        score = relicVal;
                        reason = $"低契合/一般遗物(评估{relicVal})";
                    }
                    break;
                }

                case ShopItemKind.Card:
                    if (cardScores.TryGetValue(item.Index, out int draftScore))
                    {
                        if (draftScore >= buyThreshold)
                        {
                            score = draftScore + (item.Cost <= (int)Math.Round(60 * priceMult) ? 6 : 0);
                            reason = $"高协同核心卡(评分{draftScore})，值得用金币直购";
                        }
                        else
                        {
                            score = draftScore;
                            reason = $"低于购买门槛(评分{draftScore})";
                        }
                    }
                    break;

                case ShopItemKind.Potion:
                    if (currentPotionCount < maxPotionSlots && item.Potion != null)
                    {
                        PotionTier tier = PotionValueEvaluator.ClassifyTier(item.Potion);
                        bool isUsefulBossPot =
                            item.Potion.Heal > 0 || item.Potion.Block > 0 || item.Potion.Plating > 0 ||
                            item.Potion.Buffer > 0 || item.Potion.GrantsIntangibleOrBuffer || item.Potion.Weak > 0 ||
                            item.Potion.StrengthDown > 0 || item.Potion.Strength > 0 || item.Potion.Ritual > 0 ||
                            item.Potion.Draw > 0 || item.Potion.Energy > 0 || item.Potion.Thorns > 0 ||
                            item.Potion.Damage > 0;
                        if (tier == PotionTier.S && item.Cost <= (int)Math.Round((isAct3Clearance ? 140 : 110) * priceMult))
                        {
                            score = hpRatio < 0.60 ? 86 : 75;
                            reason = "S级决胜保命药水，性价比极高";
                        }
                        else if (tier == PotionTier.A && item.Cost <= (int)Math.Round((isAct3Clearance ? 110 : 85) * priceMult) && (actIndex >= 1 || hpRatio < 0.65))
                        {
                            score = isAct3Clearance && isUsefulBossPot ? 70 : 70;
                            reason = "A级精英/Boss 战力药水";
                        }
                        else if (isAct3Clearance && isUsefulBossPot && tier == PotionTier.B && item.Cost <= (int)Math.Round(90 * priceMult))
                        {
                            score = 62;
                            reason = "终局清仓补齐B级Boss实战药水";
                        }
                    }
                    break;
            }

            bool affordable = item.IsAffordable && item.Cost <= spendableGold;
            if (affordable && score > 0)
            {
                score = Math.Min(99, score + Math.Clamp((int)Math.Round(score / Math.Max(40.0, item.Cost) * 2.0), 0, 3));
            }
            else if (reserve > 0 && item.Cost <= gold && item.Cost > spendableGold)
            {
                string reserveNote = $"需留{reserve}g给黄金印";
                reason = string.IsNullOrEmpty(reason) ? reserveNote : $"{reason}（{reserveNote}）";
            }

            results.Add(new ShopItemEvaluation(
                item.Index,
                item.Kind,
                item.Id,
                item.Title,
                item.Cost,
                affordable,
                score,
                reason));
        }

        return results;
    }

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
        string? actBossId = null,
        int ascensionLevel = 0,
        bool hasSealOfGold = false,
        int floor = 0,
        int maxEnergy = 3,
        IReadOnlyList<string>? currentRelicIds = null)
    {
        IReadOnlyList<ShopItemEvaluation> evals = EvaluateAllCandidates(
            items, currentDeck, gold, actIndex, playerHp, playerMaxHp,
            currentPotionCount, maxPotionSlots, postCombatHeal, actBossId, ascensionLevel,
            hasSealOfGold, floor, maxEnergy, currentRelicIds);

        int buyThreshold = GetBuyThreshold(actIndex, floor);
        int spendableGold = Math.Max(0, gold - GetGoldReserve(hasSealOfGold, actIndex));
        ShopItemEvaluation? best = null;
        foreach (ShopItemEvaluation e in evals)
        {
            if (e.IsAffordable && e.Cost <= spendableGold && e.Score >= buyThreshold && (best == null || e.Score > best.Score))
            {
                best = e;
            }
        }

        return best == null
            ? null
            : new ShopPurchaseDecision(best.Index, best.Kind, best.Title, best.Cost, best.Score, best.Reason);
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
