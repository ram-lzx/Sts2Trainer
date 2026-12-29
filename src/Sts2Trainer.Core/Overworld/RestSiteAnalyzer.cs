using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core.Overworld;

public sealed record RestSiteOptionSnapshot(
    string OptionId,
    string Title,
    string Description,
    bool IsEnabled);

public sealed record RestSiteOptionEvaluation(
    int Rank,
    string OptionId,
    string Title,
    int Score,
    string OneLineReason);

public sealed record RestSiteAnalysisSummary(
    int ActNumber,
    int PlayerHp,
    int PlayerMaxHp,
    double HpRatio,
    IReadOnlyList<RestSiteOptionEvaluation> RankedOptions,
    IReadOnlyList<string> TopUpgradeSuggestions);

/// <summary>
/// Evaluates Rest Site (Campfire) decisions: Rest vs Smith vs Relic options (Dig/Lift/Clone/etc.),
/// plus prioritizes the highest-impact upgradable cards in the player's deck.
/// </summary>
public static class RestSiteAnalyzer
{
    public static RestSiteAnalysisSummary Analyze(
        IReadOnlyList<RestSiteOptionSnapshot> options,
        IReadOnlyList<CardSnapshot> upgradableCards,
        int playerHp,
        int playerMaxHp,
        int actIndex,
        bool bossSoon = false,
        int petHp = -1,
        int petMaxHp = 0,
        string petName = "瓦皮",
        MapLookaheadSnapshot? mapLookahead = null,
        int ascensionLevel = 0,
        int pumpkinCandleCharges = -1,
        bool hasUpgradedApotheosis = false)
    {
        double ascFactor = Math.Clamp(ascensionLevel / 10.0, 0.0, 1.0);
        int actNumber = Math.Max(1, actIndex + 1);
        double hpRatio = playerMaxHp > 0 ? Math.Clamp((double)playerHp / playerMaxHp, 0.0, 1.0) : 1.0;
        bool hasUnupgradedApotheosis = upgradableCards.Any(c =>
            c.Id.Equals("APOTHEOSIS", StringComparison.OrdinalIgnoreCase));

        // Rank upgradable cards by practical impact (Engine / Debuff / AoE / Scaling > basic Strike/Defend)
        List<string> topUpgrades = upgradableCards
            .GroupBy(c => c.Id)
            .Select(g => g.First())
            .OrderByDescending(ScoreCardForUpgrade)
            .Take(3)
            .Select(c => $"{c.Title} ({c.FormatShortRoleTags()})")
            .ToList();

        var scored = new List<(RestSiteOptionSnapshot Opt, double Score, string Reason)>();
        bool eliteAhead = actNumber >= 3
            ? mapLookahead?.StepsToNearestElite is >= 1 and <= 3
            : mapLookahead?.StepsToNearestElite is >= 1 and <= 2;
        foreach (RestSiteOptionSnapshot opt in options)
        {
            if (!opt.IsEnabled) continue;

            string id = opt.OptionId.ToUpperInvariant();
            string cleanTitle = CardTextSemanticParser.StripFormatting(opt.Title);
            string cleanDesc = CardTextSemanticParser.StripFormatting(opt.Description);
            string full = $"{id} {cleanTitle} {cleanDesc}".ToLowerInvariant();

            double score = 50.0;
            string reason;

            if (id.Contains("MEND") || (petMaxHp > 0 && id != "HEAL" && cleanTitle.Contains("回复") && !cleanTitle.Contains("休息")))
            {
                // Pet / Companion heal (e.g. Wuppy 7/60): evaluate by pet missing HP + upcoming Elite/Boss, NOT player's HP!
                if (petMaxHp > 0 && petHp >= 0)
                {
                    int missingPetHp = Math.Max(0, petMaxHp - petHp);
                    double petRatio = (double)petHp / petMaxHp;
                    bool anotherRestSoon = mapLookahead?.StepsToNearestRest is >= 1 and <= 3;

                    if (missingPetHp <= 8)
                    {
                        score = 26.0;
                        reason = $"{petName} 血量健康({petHp}/{petMaxHp})，无需回复";
                    }
                    else if (petHp == 0 || petRatio < 0.28)
                    {
                        // If player is healthy and another campfire is right after the elite, Smith is competitive; otherwise Mend is very strong!
                        score = (eliteAhead || bossSoon) ? (hpRatio >= 0.85 && anotherRestSoon ? 79.0 : 87.0) : 74.0;
                        string timing = eliteAhead && anotherRestSoon
                            ? $"前方有精英且后接火堆：现在回满({petHp}/{petMaxHp}→+{missingPetHp}替身血)可大幅降精英战损，或留到精英后火堆满血进Boss"
                            : $"{petName} 仅剩 {petHp}/{petMaxHp}，回复净赚 +{missingPetHp} 点格挡前替身血池，显著降低战损";
                        reason = timing;
                    }
                    else
                    {
                        score = (eliteAhead || bossSoon) ? 68.0 : 54.0;
                        reason = $"{petName} 当前 {petHp}/{petMaxHp}(缺{missingPetHp}血)，可按前方精英/Boss压力权衡";
                    }
                }
                else
                {
                    score = 62.0;
                    reason = string.IsNullOrWhiteSpace(cleanDesc) ? "回复队友/宠物生命，按其当前残血程度权衡" : cleanDesc;
                }
            }
            else if (id.Contains("HEAL") || full.Contains("休息") || full.Contains("rest"))
            {
                double lowHpLine = 0.42 + 0.08 * ascFactor;
                double bossHpLine = (actNumber >= 3 ? 0.74 : 0.62) + 0.08 * ascFactor;
                double act3SafeRatio = 0.68 + 0.08 * ascFactor;
                int act3SafeHp = (int)Math.Round(56 + 10 * ascFactor);
                double eliteHpLine = (actNumber >= 3 ? 0.70 : 0.56) + 0.08 * ascFactor;
                bool criticalSurvival =
                    hpRatio < lowHpLine ||
                    (bossSoon && hpRatio < bossHpLine) ||
                    (actNumber >= 3 && (hpRatio < act3SafeRatio || (playerHp < act3SafeHp && playerMaxHp - playerHp >= 18))) ||
                    (eliteAhead && hpRatio < eliteHpLine);
                if (criticalSurvival)
                {
                    score = 86.0;
                    string ctx = bossSoon ? "Boss临近" : (eliteAhead ? "前方精英" : $"Act {actNumber} 高压");
                    reason = $"血线告急({hpRatio * 100:F0}%·{ctx})，优先回血保命防暴毙";
                }
                else if (hpRatio < 0.66 + 0.06 * ascFactor)
                {
                    score = 68.0;
                    reason = $"血量偏低({hpRatio * 100:F0}%)，若前方有精英/Boss 建议稳血";
                }
                else
                {
                    score = 32.0;
                    reason = $"血量健康({hpRatio * 100:F0}%)，回血收益低，优先敲牌或特殊选项";
                }
            }
            else if (id.Contains("SMITH") || full.Contains("锻造") || full.Contains("升级") || full.Contains("smith"))
            {
                if (upgradableCards.Count == 0)
                {
                    score = 15.0;
                    reason = "当前牌组无可升级卡牌";
                }
                else
                {
                    double smithSafeHp = actNumber >= 3 ? 0.68 + 0.08 * ascFactor : 0.55 + 0.07 * ascFactor;
                    score = hpRatio >= smithSafeHp
                        ? (actNumber >= 3 && (eliteAhead || bossSoon) && hpRatio < smithSafeHp + 0.02 ? 78.0 : 82.0)
                        : 56.0;
                    string top = topUpgrades.Count > 0 ? $"建议优先升级【{topUpgrades[0]}】" : "稳定提升核心卡强度";
                    if (hasUnupgradedApotheosis)
                    {
                        if (hpRatio >= 0.45)
                        {
                            score = Math.Max(score, 91.0);
                            top = "优先升级【神话】(2→1费固有质变)";
                        }
                        else
                        {
                            top = "【神话】升级收益极高，但当前血线偏低先保命";
                        }
                    }
                    else if (hasUpgradedApotheosis)
                    {
                        score = Math.Max(22.0, score - 35.0);
                        top = "牌组已有【神话+】开局全牌升级，敲牌边际收益极低";
                    }
                    reason = top;
                }
            }
            else if (id.Contains("LIFT") || full.Contains("举重") || full.Contains("力量"))
            {
                score = hpRatio >= 0.50 ? 78.0 : 52.0;
                reason = "永久 +1 力量全卡组受益，通常优于普通升级";
            }
            else if (id.Contains("DIG") || full.Contains("挖掘") || full.Contains("遗物"))
            {
                score = hpRatio >= 0.55 ? 76.0 : 48.0;
                reason = "免费获取遗物长期上限高（血线健康时优选）";
            }
            else if (id.Contains("CLONE") || full.Contains("复制"))
            {
                score = hpRatio >= 0.55 ? 80.0 : 50.0;
                reason = "复制附魔/核心卡可产生质变";
            }
            else if (id.Contains("KINDLE") || full.Contains("点燃") || full.Contains("重燃"))
            {
                double safeHp = actNumber >= 3 ? 0.68 + 0.08 * ascFactor : 0.55 + 0.07 * ascFactor;
                if (hpRatio < safeHp)
                {
                    score = 48.0;
                    reason = $"血线偏低({hpRatio * 100:F0}%)，优先回血后再考虑续燃南瓜蜡烛";
                }
                else if (pumpkinCandleCharges == 0 && (bossSoon || actNumber >= 2))
                {
                    score = 84.0;
                    reason = "南瓜蜡烛已熄灭，续燃恢复 +1 能量收益高于常规升级";
                }
                else if (pumpkinCandleCharges == 1 && bossSoon && actNumber >= 2)
                {
                    score = 83.0;
                    reason = "南瓜蜡烛仅剩 1 场且临近 Boss，提前续燃确保 Boss 全程 +1 能量";
                }
                else if (pumpkinCandleCharges >= 3)
                {
                    score = 45.0;
                    reason = $"南瓜蜡烛剩余 {pumpkinCandleCharges} 场，无需过早浪费火堆";
                }
                else
                {
                    score = (bossSoon && actNumber >= 2) ? 74.0 : 62.0;
                    reason = pumpkinCandleCharges >= 0
                        ? $"南瓜蜡烛剩余 {pumpkinCandleCharges} 场，按后续精英/Boss 节奏权衡续燃"
                        : "续燃南瓜蜡烛延长 5 场 +1 能量";
                }
            }
            else
            {
                score = 62.0;
                reason = string.IsNullOrWhiteSpace(cleanDesc) ? "特殊火堆选项，结合当前构筑权衡" : cleanDesc;
            }

            scored.Add((opt, score, reason));
        }

        List<RestSiteOptionEvaluation> ranked = scored
            .OrderByDescending(x => x.Score)
            .Select((x, idx) => new RestSiteOptionEvaluation(
                Rank: idx + 1,
                OptionId: x.Opt.OptionId,
                Title: CardTextSemanticParser.StripFormatting(x.Opt.Title),
                Score: (int)Math.Round(x.Score),
                OneLineReason: x.Reason))
            .ToList();

        return new RestSiteAnalysisSummary(actNumber, playerHp, playerMaxHp, hpRatio, ranked, topUpgrades);
    }

    public static double ScoreCardForUpgrade(CardSnapshot c)
    {
        if (c.IsUpgraded || c.Category is CardCategory.Status or CardCategory.Curse) return -100.0;

        string id = c.Id.ToUpperInvariant();
        if (id == "APOTHEOSIS") return 120.0;
        bool isBasicStrikeOrDefend = id.StartsWith("STRIKE_", StringComparison.Ordinal) ||
                                     id.StartsWith("DEFEND_", StringComparison.Ordinal);
        if (isBasicStrikeOrDefend) return -15.0;
        if (c.RandomAutoPlayTopDeckAndExhaust || id == "HAVOC") return -10.0;

        double s = 15.0;

        // Qualitative game-changing upgrades (cost reduction, AOE scaling, multi-turn debuff, targeted exhaust, +draw)
        if (c.UpgradeCostDelta < 0) s += (-c.UpgradeCostDelta) * 22.0;
        if (id is "UPPERCUT" or "WHIRLWIND" or "ARMAMENTS" or "POMMEL_STRIKE" or "DARK_EMBRACE" or "CORRUPTION" or "BARRICADE" or "TRUE_GRIT" or "BODY_SLAM" or "APOTHEOSIS" or
                  "NEUTRALIZE" or "MALAISE" or "WRAITH_FORM" or "AFTERIMAGE" or "AFTER_IMAGE" or "FOOTWORK" or "WELL_LAID_PLANS" or "NIGHTMARE" or "BULLET_TIME" or "SHADOWMELD" or "TRACKING")
        {
            s += 22.0;
        }
        else if (id is "BASH" or "FEEL_NO_PAIN" or "DEMON_FORM" or "INFLAME" or "OFFERING" or "CRIMSON_MANTLE" or "FLAME_BARRIER" or "SHRUG_IT_OFF" or "HEMOKINESIS" or "FIEND_FIRE" or "BATTLE_TRANCE" or "BURNING_PACT" or "DISMANTLE" or
                       "NOXIOUS_FUMES" or "ACCELERANT" or "BLADE_DANCE" or "TOOLS_OF_THE_TRADE" or "ACCURACY" or "PHANTOM_BLADES" or "BURST" or "PIERCING_WAIL" or "CLOAK_AND_DAGGER" or "PREPARED" or "ACROBATICS")
        {
            s += 14.0;
        }

        s += c.UpgradeDamageDelta * Math.Max(1, c.Hits) * 1.6;
        s += c.UpgradeBlockDelta * 1.6;
        s += c.UpgradeDrawDelta * 14.0;
        s += c.UpgradePowerDelta * 6.0;

        if (c.Category == CardCategory.Power) s += 14.0;
        if (c.Roles.HasFlag(CardRoles.Draw) && c.DrawAmount > 0) s += 11.0;
        if (c.Roles.HasFlag(CardRoles.EnergyOrStars) && !c.RequiresExhaustThisTurnForEnergy) s += 12.0;
        if (c.Roles.HasFlag(CardRoles.Vulnerable) || c.Roles.HasFlag(CardRoles.Weak) || c.Roles.HasFlag(CardRoles.StrengthDown)) s += 10.0;
        if (c.Roles.HasFlag(CardRoles.AoE)) s += 9.0;
        if (c.Roles.HasFlag(CardRoles.BuffScaling)) s += 7.0;
        if (c.Cost >= 2) s += 3.0;
        return s;
    }
}
