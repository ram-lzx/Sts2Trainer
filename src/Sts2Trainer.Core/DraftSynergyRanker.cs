using System;
using System.Collections.Generic;
using System.Linq;
using Sts2Trainer.Core.Overworld;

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
/// High-precision draft evaluator (v3.7):
/// 1. Quantitative DPE / BPE action-economy baseline (replaces purely boolean tag matching).
/// 2. Strict separation of Archetype PAYOFF engines (Feel No Pain, Dark Embrace, Corruption, Barricade, Rupture, Accelerant, Furnace)
///    from FODDER/CONSUMERS (Havoc, Brand, Forgotten Ritual) — eliminates fake-synergy death spirals.
/// 3. Act 2/3 Boss Win-Condition scaling audit + diminishing returns on duplicate situational cards + disciplined Skip curve.
/// </summary>
public static class DraftSynergyRanker
{
    public static DraftRecommendationSummary EvaluateAll(
        IReadOnlyList<CardSnapshot> currentDeck,
        IReadOnlyList<CardSnapshot> offeredCards,
        int actIndex,
        int playerHp,
        int playerMaxHp,
        int postCombatHeal = 0,
        string? actBossId = null,
        int ascensionLevel = 0,
        IReadOnlyList<string>? currentRelicIds = null,
        int floor = 0,
        int gold = 0,
        int maxEnergy = 3)
    {
        OverworldValueModel? activeMl = OverworldValueModel.Active;
        OverworldFeatureState? mlBaseState = (activeMl != null && currentDeck.Count > 0)
            ? new OverworldFeatureState(actIndex, floor, playerHp, playerMaxHp, gold, maxEnergy, currentDeck, currentRelicIds, actBossId)
            : null;
        double ascFactor = Math.Clamp(ascensionLevel / 10.0, 0.0, 1.0);
        int actNumber = Math.Max(1, actIndex + 1);
        int deckSize = currentDeck.Count;
        int cycle2Size = currentDeck.Count(c => !c.LeavesCycleAfterFirstPlay);

        // Distinguish real non-basic attacks/blocks from starter Strikes/Defends!
        int realFrontloadCount = currentDeck.Count(c =>
            c.Roles.HasFlag(CardRoles.FrontloadDamage) &&
            !c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase));
        int realBlockCount = currentDeck.Count(c =>
            (c.Roles.HasFlag(CardRoles.Block) || c.Roles.HasFlag(CardRoles.Weak) || c.Roles.HasFlag(CardRoles.StrengthDown)) &&
            !c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase));

        int aoeCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.AoE));
        int drawCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.Draw) && c.DrawAmount > 0);
        int energyCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.EnergyOrStars) && !c.RequiresExhaustThisTurnForEnergy);
        int vulnCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.Vulnerable));
        int weakOrStrDownCount = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.Weak) || c.Roles.HasFlag(CardRoles.StrengthDown));

        // TRUE Archetype Payoffs vs Fodder/Enablers
        int trueExhaustPayoffs = currentDeck.Count(IsTrueExhaustPayoff);
        int exhaustEnablers = currentDeck.Count(c =>
            c.Dynamics.HasFlag(CardDynamics.Exhaust) ||
            c.ExhaustsSelectedHandCards > 0 ||
            c.ExhaustsAllOtherHandCards ||
            c.ExhaustsNonAttackHandCards);
        int trueStrengthSources = currentDeck.Count(IsTrueStrengthSource);
        int deckPowerCount = currentDeck.Count(c => c.Category == CardCategory.Power);
        int hasBarricadeOrUnmovable = currentDeck.Count(c =>
            c.Id.Contains("BARRICADE", StringComparison.OrdinalIgnoreCase));
        int hasRupture = currentDeck.Count(c => c.Id.Contains("RUPTURE", StringComparison.OrdinalIgnoreCase));
        int selfHpLossCards = currentDeck.Count(c => c.SelfHpLoss > 0 || c.PerTurnSelfHpLoss > 0);
        int trueBossScalingCount = currentDeck.Count(IsTrueBossScalingEngine);

        int discardPayoffs = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.DiscardSynergy) || c.Roles.HasFlag(CardRoles.Sly));
        int forgeStarAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.ForgeOrStarsPayoff) || c.StarCost > 0);
        int ostyAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.OstyOrSummon));
        int melodyAnchors = currentDeck.Count(c => c.RequiresMelody);
        int orbAnchors = currentDeck.Count(c =>
            c.DescriptionText.Contains("生成", StringComparison.Ordinal) && c.DescriptionText.Contains("充能球", StringComparison.Ordinal) ||
            c.DescriptionText.Contains("Channel", StringComparison.OrdinalIgnoreCase));
        int shivOrTokenAnchors = currentDeck.Count(c =>
            c.Id.Contains("SHIV", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("BLADE_DANCE", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("CLOAK_AND_DAGGER", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("UP_MY_SLEEVE", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("HIDDEN_DAGGERS", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("BLADE_OF_INK", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("FAN_OF_KNIVES", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("STORM_OF_STEEL", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("LEADING_STRIKE", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("INFINITE_BLADES", StringComparison.OrdinalIgnoreCase) ||
            c.GeneratesShivs > 0 ||
            c.DescriptionText.Contains("小刀", StringComparison.Ordinal) ||
            c.DescriptionText.Contains("Shiv", StringComparison.OrdinalIgnoreCase));
        int shivScalerCount = currentDeck.Count(c =>
        {
            string cu = c.Id.ToUpperInvariant();
            return cu is "ACCURACY" or "FAN_OF_KNIVES" or "PHANTOM_BLADES";
        });
        int discardEnablerCount = currentDeck.Count(c =>
            c.DiscardsSelectedHandCards > 0 ||
            c.DiscardsAllHand ||
            c.Id.ToUpperInvariant() is "SURVIVOR" or "ACROBATICS" or "PREPARED" or "DAGGER_THROW" or "CALCULATED_GAMBLE" or "HIDDEN_DAGGERS" or "TOOLS_OF_THE_TRADE" or "STORM_OF_STEEL");
        int zeroCostAttacksOrSkills = currentDeck.Count(c =>
            !c.CostsX && c.Cost == 0 && c.Category is CardCategory.Attack or CardCategory.Skill);
        int highCostCount = currentDeck.Count(c => !c.CostsX && c.Cost >= 2);
        double avgCost = ComputeAvgCost(currentDeck);
        double hpRatio = playerMaxHp > 0 ? (double)playerHp / playerMaxHp : 1.0;
        bool lowHp = hpRatio < 0.55;

        // Disciplined Skip baseline: permissive in Act 1 thin decks, rises past 14 cards in Act 1 & 20+ in Act 2+!
        double skipScore = cycle2Size <= 13
            ? 43.0
            : cycle2Size <= 19
                ? 46.0 + (cycle2Size - 13) * 2.2   // 19 -> 59.2
                : 59.2 + (cycle2Size - 19) * 2.75; // 23 -> 70.2, 26 -> 78.5

        if (deckSize >= 14 && realFrontloadCount >= 4)
        {
            if (actNumber == 1)
            {
                skipScore = Math.Max(skipScore, 52.0 + Math.Max(0, deckSize - 14) * 3.0);
            }
            else
            {
                skipScore = Math.Max(skipScore, 64.0 + Math.Min(12.0, Math.Max(0, deckSize - 20) * 2.5));
            }
        }
        else if (actNumber >= 3)
        {
            skipScore += 4.0;
        }
        // Guard against starving on offense/scaling (e.g. STS2BENCH4 skipped 7 times and died to Kaiser Crab)
        if (actNumber == 1 && realFrontloadCount <= 2) skipScore -= 5.0;
        else if (actNumber == 2 && trueBossScalingCount == 0 && realFrontloadCount <= 4) skipScore -= 5.0;

        string skipReason = cycle2Size >= 20
            ? $"次轮循环已达 {cycle2Size} 张，非核心引擎/高效过牌一律跳过防稀释"
            : "仅在三张均无数值优势与体系价值时跳过";

        var rawItems = new List<(string Id, string Title, bool IsSkip, double Score, string Tags, string Reason)>();

        foreach (CardSnapshot card in offeredCards)
        {
            string id = card.Id.ToUpperInvariant();
            int existingCopies = currentDeck.Count(c => string.Equals(c.Id, card.Id, StringComparison.OrdinalIgnoreCase));

            double score = 44.0;
            var reasons = new List<(double Weight, string Text)>();

            // -----------------------------------------------------------------
            // 1. Quantitative Card Numerical Efficiency (DPE / BPE vs Strike/Defend)
            // -----------------------------------------------------------------
            int estHits = Math.Max(1, card.Hits) * (card.CostsX ? 2 : 1);
            if (card.ExtraHitRequiresVulnerable && vulnCount == 0) estHits = 1;
            if (card.ExtraHitRequiresSelfHpLoss && selfHpLossCards == 0) estHits = 1;

            int rawTotalDmg = card.BaseDamage * estHits;
            if (card.GeneratesShivs > 0)
            {
                int perShiv = (card.GeneratesUpgradedShivs ? 6 : 4) + (shivScalerCount > 0 ? 2 : 0);
                rawTotalDmg += card.GeneratesShivs * perShiv;
            }
            if (card.AppliesPoison > 0)
            {
                int pHits = card.TargetRandomEnemy && card.Hits > 1 ? card.Hits : 1;
                double pMult = card.TargetAllEnemies ? 3.2 : 2.3;
                rawTotalDmg += (int)Math.Round(card.AppliesPoison * pHits * pMult);
            }
            int rawBlock = card.EffectiveBlock;
            int normCost = card.CostsX ? 2 : Math.Max(0, card.Cost);

            if (rawTotalDmg > 0)
            {
                double strikeBaseline = normCost == 0 ? 4.5 : normCost * 6.5;
                double dmgSurplus = rawTotalDmg - strikeBaseline;
                double dmgScore = Math.Clamp(dmgSurplus * 1.15, -4.0, 15.0);
                if (card.Roles.HasFlag(CardRoles.AoE)) dmgScore += 4.5;
                score += dmgScore;
                if (dmgScore >= 6.0)
                {
                    reasons.Add((dmgScore, $"高费效比直伤({normCost}费{rawTotalDmg}伤{(card.Roles.HasFlag(CardRoles.AoE) ? "·群体" : "")})"));
                }
            }

            if (rawBlock > 0)
            {
                double defendBaseline = normCost == 0 ? 3.5 : normCost * 5.5;
                double blkSurplus = rawBlock - defendBaseline;
                double blkScore = Math.Clamp(blkSurplus * 1.25, -3.0, 16.0);
                score += blkScore;
                if (blkScore >= 5.5)
                {
                    reasons.Add((blkScore, $"高模扎实格挡({normCost}费{rawBlock}甲)"));
                }
            }

            // PanicButton cross-turn NoBlock(2) penalty
            if (card.AppliesSelfNoBlockTurns > 0)
            {
                bool hasPowerBlockSupport = hasBarricadeOrUnmovable > 0 ||
                    currentDeck.Count(c => c.PerTurnBlock >= 4 || c.TriggerOnExhaustBlock >= 3 || c.GainsPlating >= 3) >= 2;
                double nbPen = hasPowerBlockSupport ? 8.0 : 18.0;
                score -= nbPen;
                reasons.Add((nbPen, $"{card.AppliesSelfNoBlockTurns}回合无法从卡牌产甲的断防代价"));
            }

            // Anti-bloat power density cap (prevent stacking 6+ slow setup Powers in Act 2-3)
            if (card.Category == CardCategory.Power && deckPowerCount >= 5 &&
                !IsTrueExhaustPayoff(card) &&
                id is not ("BARRICADE" or "CORRUPTION" or "DEMON_FORM" or "ECHO_FORM" or "WRAITH_FORM"))
            {
                double pPen = Math.Min(20.0, (deckPowerCount - 4) * 5.0);
                score -= pPen;
                reasons.Add((pPen, $"牌组能力已达{deckPowerCount}张，再抓易拖慢首轮启动"));
            }

            // High-deck Brand discipline (prevent burning core cards in thick decks)
            if (id == "BRAND" && deckSize >= 22)
            {
                score -= 8.0;
            }

            // Unified Ascension scaling (smoothly boosts Act 1 frontload and Act 2-3 solid block/mitigation)
            if (ascFactor > 0.0)
            {
                if (actNumber == 1 && (rawTotalDmg >= 9 || card.Roles.HasFlag(CardRoles.AoE)))
                {
                    score += 3.0 * ascFactor;
                }
                else if (actNumber >= 2 && (rawBlock >= 8 || card.AppliesWeak > 0 || card.AppliesStrengthDown > 0 ||
                                            card.GainsPlating >= 3 || card.PerTurnBlock >= 5))
                {
                    score += 3.5 * ascFactor;
                }
            }

            // Immediate self-HP cost pricing on non-Power cards
            if (card.SelfHpLoss > 0 && card.Category != CardCategory.Power)
            {
                double hpPen = card.SelfHpLoss * (lowHp ? 2.4 : (postCombatHeal >= 6 ? 0.95 : 1.55));
                if (hasRupture > 0 && card.SelfHpLoss <= 3)
                {
                    score += 7.0;
                    reasons.Add((7.0, "主动自损触发【撕裂】叠力量"));
                }
                else
                {
                    score -= hpPen;
                }
            }

            // -----------------------------------------------------------------
            // 2. Iconic S-Tier / Boss-Winning Engine Recognition & Trap Penalties
            // -----------------------------------------------------------------
            double engineBonus = ScoreIconicCardAndPenalizeTraps(
                card, id, actNumber, existingCopies, currentDeck, deckSize, realFrontloadCount, realBlockCount, drawCount, energyCount,
                trueExhaustPayoffs, exhaustEnablers, trueStrengthSources, weakOrStrDownCount,
                hasBarricadeOrUnmovable, hasRupture, selfHpLossCards, lowHp, postCombatHeal,
                out string? engineNote);
            if (Math.Abs(engineBonus) >= 0.5)
            {
                score += engineBonus;
                if (!string.IsNullOrEmpty(engineNote))
                {
                    reasons.Add((Math.Abs(engineBonus), engineNote));
                }
            }

            // -----------------------------------------------------------------
            // 3. True Enabler <-> Payoff Synergies (NO fake self-referential loops!)
            // -----------------------------------------------------------------
            if (IsTrueExhaustPayoff(card))
            {
                double pBonus;
                if (id == "FEEL_NO_PAIN" && exhaustEnablers == 0)
                {
                    pBonus = actNumber == 1 ? 8.0 : (deckSize >= 20 ? -6.0 : 4.0);
                    if (pBonus < 0)
                    {
                        reasons.Add((Math.Abs(pBonus), "厚牌库且0消耗源时裸抓无惧疼痛偏拖沓"));
                    }
                }
                else
                {
                    pBonus = 18.0 + Math.Min(10.0, exhaustEnablers * 2.2);
                    reasons.Add((pBonus, "消耗体系核心发动机，支撑后期攻防循环"));
                }
                score += pBonus;
            }
            else if (trueExhaustPayoffs > 0 &&
                     (card.Dynamics.HasFlag(CardDynamics.Exhaust) ||
                      card.ExhaustsSelectedHandCards > 0 ||
                      card.ExhaustsAllOtherHandCards ||
                      card.ReplacesHandWithRandomCards ||
                      card.ExhaustsNonAttackHandCards ||
                      card.DoublesBlockIfExhaustedThisTurn ||
                      card.RequiresExhaustThisTurnForEnergy))
            {
                double fBonus = Math.Min(15.0, 8.0 + trueExhaustPayoffs * 4.0);
                score += fBonus;
                reasons.Add((fBonus, $"触发已有 {trueExhaustPayoffs} 张消耗核心(无痛/黑拥/腐化)收益"));
            }

            // Multi-hit attacks scale multiplicatively ONLY when deck already has Strength sources!
            if (card.Hits >= 2 && trueStrengthSources > 0 && card.Category == CardCategory.Attack)
            {
                double hitScale = Math.Min(13.0, (card.Hits - 1) * 3.5 * Math.Min(2, trueStrengthSources));
                score += hitScale;
                reasons.Add((hitScale, $"多段({card.Hits}段)高倍率吃满牌组力量成长"));
            }

            if (discardPayoffs > 0 && (card.Roles.HasFlag(CardRoles.Sly) || card.Roles.HasFlag(CardRoles.DiscardSynergy)))
            {
                double bonus = card.Roles.HasFlag(CardRoles.Sly) ? 16.0 : 11.0;
                score += bonus;
                reasons.Add((bonus, card.Roles.HasFlag(CardRoles.Sly) ? "狡诈弃置白嫖触发" : "契合弃牌运转体系"));
            }

            // Sly high-cost gating: require reliable discard enablers to avoid bricking
            bool highCostSlyWithEnablers = !card.CostsX && card.Cost >= 2 && card.Roles.HasFlag(CardRoles.Sly) && discardEnablerCount >= 2;
            if (!card.CostsX && card.Cost >= 2 && card.Roles.HasFlag(CardRoles.Sly))
            {
                if (discardEnablerCount <= 1)
                {
                    score -= 12.0;
                    reasons.Add((12.0, "高费奇巧牌缺乏可靠弃牌器易卡手"));
                }
                else
                {
                    double enabBonus = 8.0 + Math.Min(6.0, (discardEnablerCount - 2) * 3.0);
                    score += enabBonus;
                    reasons.Add((enabBonus, $"弃牌器充足({discardEnablerCount}张)，奇巧可稳定白嫖"));
                }
            }

            if (forgeStarAnchors > 0 && (card.Roles.HasFlag(CardRoles.ForgeOrStarsPayoff) || card.GainsStars > 0))
            {
                score += 12.0;
                reasons.Add((12.0, "强化星辰/锻造核心链路"));
            }

            if (ostyAnchors >= 2 && card.Roles.HasFlag(CardRoles.OstyOrSummon))
            {
                score += 12.0;
                reasons.Add((12.0, "强化召唤/Osty体系联动"));
            }

            // 3.5 Cross-Class Exclusive-Mechanic Gating & Breakout Combo Synergy (Kaleidoscope / Prismatic)
            bool hasDeadCrossClassMechanic =
                (card.RequiresOsty && ostyAnchors == 0) ||
                (card.RequiresMelody && melodyAnchors == 0) ||
                (card.RequiresOrbs && orbAnchors == 0) ||
                (card.RequiresStarsOnly && forgeStarAnchors == 0);

            if (hasDeadCrossClassMechanic)
            {
                score -= 38.0;
                reasons.Add((38.0, "跨职业依赖前置机制(奥斯蒂/旋律/充能球/星辰)，当前牌组无法触发"));
            }
            else if (card.IsOffClass)
            {
                bool breakoutCombo =
                    (shivOrTokenAnchors > 0 && id is "DARK_EMBRACE" or "FEEL_NO_PAIN" or "ARMAMENTS" or "CORRUPTION" or "AFTER_IMAGE" or "THOUSAND_CUTS" or "ACCURACY" or "FINISHER") ||
                    (exhaustEnablers >= 2 && id is "DARK_EMBRACE" or "FEEL_NO_PAIN" or "AFTER_IMAGE" or "CORRUPTION") ||
                    (zeroCostAttacksOrSkills >= 3 && id is "AFTER_IMAGE" or "THOUSAND_CUTS" or "FINISHER" or "DARK_EMBRACE") ||
                    (card.Roles.HasFlag(CardRoles.Draw) && card.DrawAmount >= 2 && card.Cost <= 1) ||
                    (card.Roles.HasFlag(CardRoles.StrengthDown) && card.AppliesStrengthDown >= 2) ||
                    id is "ARMORY" or "OFFERING" or "ADRENALINE" or "WRAITH_FORM" or "ECHO_FORM";

                if (breakoutCombo)
                {
                    score += 10.0;
                    reasons.Add((10.0, "跨职业强协同(精准放大当前体系上限)"));
                }
                else if (reasons.Count == 0)
                {
                    score -= 9.0;
                    reasons.Add((9.0, "跨职业散牌与当前体系无明显联动"));
                }
            }

            // -----------------------------------------------------------------
            // 4. Action Economy (Real Draw & Unconditional Net Energy)
            // -----------------------------------------------------------------
            if (card.Roles.HasFlag(CardRoles.Draw) && card.DrawAmount > 0)
            {
                double drawBonus = (drawCount <= 2 ? 14.0 : 8.5) + Math.Min(7.0, (card.DrawAmount - 1) * 3.2);
                score += drawBonus;
                reasons.Add((drawBonus, drawCount <= 2 ? $"补足关键过牌(+{card.DrawAmount})防鬼抽" : $"优质过牌(+{card.DrawAmount})加速核心周转"));
            }

            int netImmediateEnergy = card.RequiresExhaustThisTurnForEnergy ? 0 : (card.GainsEnergy - Math.Max(0, card.Cost));
            if (netImmediateEnergy > 0 || card.GainsStars > 0 || card.PerTurnEnergy > 0)
            {
                double eBonus = (avgCost >= 1.25 || highCostCount >= 3 || drawCount >= 3) ? 14.0 : (energyCount == 0 ? 10.0 : 6.0);
                if (netImmediateEnergy >= 2) eBonus += 4.0;
                score += eBonus;
                reasons.Add((eBonus, "提供宝贵费用资源，支撑高费/过牌展开"));
            }

            // -----------------------------------------------------------------
            // 5. Multipliers & Defensive Tech (Weak / StrengthDown / Vulnerable)
            // -----------------------------------------------------------------
            if (card.Roles.HasFlag(CardRoles.StrengthDown) && card.AppliesStrengthDown > 0)
            {
                double sdBonus = (card.Roles.HasFlag(CardRoles.AoE) ? 15.0 : 12.0) + Math.Min(6.0, card.AppliesStrengthDown * 0.6);
                if (actNumber >= 2) sdBonus += 3.0;
                score += sdBonus;
                reasons.Add((sdBonus, "高价值降力减伤，克制多段精英与Boss"));
            }

            if (card.Roles.HasFlag(CardRoles.Weak) && card.AppliesWeak > 0)
            {
                double wkBonus = (weakOrStrDownCount == 0 ? 14.0 : 7.5) + (card.AppliesWeak >= 2 ? 3.5 : 0.0);
                if (actNumber >= 2) wkBonus += 3.0;
                score += wkBonus;
                reasons.Add((wkBonus, weakOrStrDownCount == 0 ? "补齐虚弱(-25%敌伤)关键减伤乘区" : "提升虚弱不断档覆盖率"));
            }

            if (card.Roles.HasFlag(CardRoles.Vulnerable) && card.AppliesVulnerable > 0)
            {
                double vBonus = (vulnCount <= 1 ? 10.0 : 4.0) + (card.AppliesVulnerable >= 2 ? 3.0 : 0.0);
                if (actNumber == 1) vBonus += 3.0;
                score += vBonus;
                reasons.Add((vBonus, "提供易伤(+50%增伤)爆发窗口"));
            }

            // -----------------------------------------------------------------
            // 6. Periodic DCF Powers (Crimson Mantle, Demon Form, Metallicize, Pyre)
            // -----------------------------------------------------------------
            double periodicNet =
                card.PerTurnBlock * 1.45 +
                card.PerTurnDamage * 0.95 +
                card.PerTurnStrength * 4.2 +
                card.PerTurnDraw * 5.0 +
                card.PerTurnEnergy * 6.5 -
                card.PerTurnSelfHpLoss * (postCombatHeal >= 6 ? 0.35 : 1.45);

            if (card.Category == CardCategory.Power && periodicNet >= 3.5)
            {
                double costAdj = card.Cost <= 1 ? 1.15 : (card.Cost == 2 ? 0.95 : 0.82);
                double dcfBonus = Math.Min(28.0, periodicNet * 2.35 * costAdj);
                score += dcfBonus;
                reasons.Add((dcfBonus, card.PerTurnBlock >= 5 && card.PerTurnSelfHpLoss > 0
                    ? $"每回合{card.PerTurnSelfHpLoss}血换{card.PerTurnBlock}甲，持久防线极赚"
                    : "高复利跨回合持续成长能力，Boss战核心"));
            }

            if (card.PerTurnSelfHpLoss > 0 && hasRupture > 0)
            {
                score += 14.0;
                reasons.Add((14.0, "每回合自损稳定触发【撕裂】持续叠力量"));
            }

            // -----------------------------------------------------------------
            // 7. Act Pacing & Late-Game Boss Win-Condition Audit
            // -----------------------------------------------------------------
            if (!string.IsNullOrWhiteSpace(actBossId))
            {
                double bossAdj = ScoreBossMatchup(card, id, actBossId.ToUpperInvariant(), actNumber, aoeCount, out string? bossNote);
                if (Math.Abs(bossAdj) >= 0.5)
                {
                    score += bossAdj;
                    if (!string.IsNullOrEmpty(bossNote))
                    {
                        reasons.Add((Math.Abs(bossAdj), bossNote));
                    }
                }
            }

            if (actNumber == 1)
            {
                if (card.Roles.HasFlag(CardRoles.FrontloadDamage) && realFrontloadCount <= 3 && rawTotalDmg >= 8)
                {
                    score += 11.0;
                    reasons.Add((11.0, "Act 1 优先补扎实直伤抢死精英"));
                }
                if (card.Roles.HasFlag(CardRoles.AoE) && aoeCount == 0 && rawTotalDmg >= 7)
                {
                    score += 10.0;
                    reasons.Add((10.0, "补齐首张群体清杂(AoE)"));
                }
                if (card.Category == CardCategory.Power && card.Cost >= 2 && realFrontloadCount <= 1 && card.PerTurnBlock < 4)
                {
                    score -= 6.0;
                }
            }
            else if (actNumber == 2)
            {
                if (card.Roles.HasFlag(CardRoles.AoE) && aoeCount == 0 && rawTotalDmg >= 8)
                {
                    score += 15.0;
                    reasons.Add((15.0, "补齐 Act 2 多怪房刚需 AoE"));
                }
                if (IsTrueBossScalingEngine(card) && trueBossScalingCount <= 1)
                {
                    score += 14.0;
                    reasons.Add((14.0, "补齐中后期打穿高血 Boss 的核心成长"));
                }
                if (card.Roles.HasFlag(CardRoles.Block) && (realBlockCount <= 3 || lowHp) && rawBlock >= 8)
                {
                    score += 9.0;
                    reasons.Add((9.0, "加固 Act 2 高压防线"));
                }
                // Stop drafting mediocre Act 1 flat attacks once frontload AND at least 1 scaling source are solved
                if (card.Category == CardCategory.Attack && realFrontloadCount >= 6 && trueBossScalingCount >= 1 &&
                    card.DrawAmount == 0 && !card.Roles.HasFlag(CardRoles.Weak) && !card.Roles.HasFlag(CardRoles.StrengthDown) &&
                    !IsTrueBossScalingEngine(card) && rawTotalDmg <= 13)
                {
                    score -= 10.0;
                    reasons.Add((10.0, "Act 2 直伤已够，避免抓平庸攻击稀释防御与核心"));
                }
            }
            else // Act 3+
            {
                if (IsTrueBossScalingEngine(card) && trueBossScalingCount <= 2)
                {
                    score += 17.0;
                    reasons.Add((17.0, "Act 3 决战 Boss 刚需核心成长上限"));
                }
                if (card.Roles.HasFlag(CardRoles.Block) && rawBlock >= 11)
                {
                    score += lowHp ? 12.0 : 7.0;
                }
                // Strictly reject Act 1 filler attacks in Act 3!
                if (card.Category == CardCategory.Attack &&
                    card.DrawAmount == 0 && !card.Roles.HasFlag(CardRoles.Weak) && !card.Roles.HasFlag(CardRoles.StrengthDown) &&
                    !IsTrueBossScalingEngine(card) && rawTotalDmg <= 16)
                {
                    score -= 17.0;
                    reasons.Add((17.0, "Act 3 严禁塞过渡平庸攻击污染关键牌上手"));
                }
            }

            // -----------------------------------------------------------------
            // 8. Duplicate Diminishing Returns & Cycle Dynamics
            // -----------------------------------------------------------------
            if (existingCopies > 0 && !IsFreelyStackableCard(id))
            {
                double dupPen = IsUniqueEngineOrClogCard(id, card)
                    ? 18.0 * existingCopies
                    : 10.0 * existingCopies;
                if (deckSize >= 20 && id is "PYRE" or "HEADBUTT" or "TREMBLE")
                {
                    dupPen += 8.0 * existingCopies;
                }
                score -= dupPen;
                reasons.Add((dupPen, $"牌组已有 {existingCopies} 张同名牌，重复抓取边际递减"));
            }

            if (card.LeavesCycleAfterFirstPlay && !card.RandomAutoPlayTopDeckAndExhaust)
            {
                score += 3.5;
            }
            if (card.Dynamics.HasFlag(CardDynamics.Retain))
            {
                score += 4.5;
            }
            if (card.IsUpgraded)
            {
                score += 5.5;
                reasons.Add((5.5, "自带升级省下火堆锻造位"));
            }
            if (!card.CostsX && card.Cost >= 2 && energyCount == 0 && avgCost >= 1.30 && card.Category != CardCategory.Power && !highCostSlyWithEnablers)
            {
                score -= 5.5;
            }

            int mlDelta = (activeMl != null && mlBaseState != null)
                ? activeMl.ComputeDraftCardDeltaScore(mlBaseState, card)
                : 0;
            int clamped = mlDelta != 0
                ? (int)Math.Clamp(Math.Round(score + mlDelta), 0, 100)
                : (int)Math.Clamp(Math.Round(score), 10, 99);
            string topReason = reasons.Count > 0
                ? string.Join("；", reasons.OrderByDescending(r => r.Weight).Select(r => r.Text).Distinct().Take(2))
                : "常规过渡单卡，按牌组厚度权衡跳过";
            if (Math.Abs(mlDelta) >= 3)
            {
                topReason += $" [ML {(mlDelta > 0 ? "+" : "")}{mlDelta}]";
            }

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

    private static bool IsTrueExhaustPayoff(CardSnapshot c)
    {
        string id = c.Id.ToUpperInvariant();
        return id is "FEEL_NO_PAIN" or "DARK_EMBRACE" or "CORRUPTION" ||
               (c.Category == CardCategory.Power && c.Roles.HasFlag(CardRoles.ExhaustSynergy));
    }

    private static bool IsTrueStrengthSource(CardSnapshot c)
    {
        string id = c.Id.ToUpperInvariant();
        return id is "INFLAME" or "DEMON_FORM" or "SPOT_WEAKNESS" or "LIMIT_BREAK" or "DOMINATE" or "RUPTURE" or "HELLRAISER" or "FIGHT_ME" ||
               c.PerTurnStrength > 0 ||
               (c.GainsStrength >= 2 && c.EnemyStrengthGain == 0 && id != "SETUP_STRIKE");
    }

    private static bool IsTrueBossScalingEngine(CardSnapshot c)
    {
        string id = c.Id.ToUpperInvariant();
        if (IsTrueExhaustPayoff(c) || IsTrueStrengthSource(c)) return true;
        if (id is "BARRICADE" or "CRIMSON_MANTLE" or "STONE_ARMOR" or "JUGGERNAUT" or "UNMOVABLE" or "TANK" or
                  "CRUELTY" or "ONE_TWO_PUNCH" or "PYRE" or "FIEND_FIRE" or "THRASH" or "ECHO_FORM" or
                  "DEFRAGMENT" or "CAPACITOR" or "LOOP" or "BIASED_COGNITION" or
                  "FOOTWORK" or "NOXIOUS_FUMES" or "ACCELERANT" or "WELL_LAID_PLANS" or "WRAITH_FORM" or "CATALYST" or
                  "AFTERIMAGE" or "AFTER_IMAGE" or "ACCURACY" or "PHANTOM_BLADES" or "ENVENOM" or "FAN_OF_KNIVES" or "SERPENT_FORM" or "TRACKING" or
                  "FURNACE" or "REAPER_FORM")
        {
            return true;
        }
        return c.Category == CardCategory.Power &&
               (c.PerTurnBlock >= 4 || c.PerTurnStrength >= 1 || c.PerTurnEnergy >= 1 || c.PerTurnDraw >= 1 || c.GainsPlating >= 3);
    }

    private static bool IsFreelyStackableCard(string idUpper) =>
        idUpper is "SHRUG_IT_OFF" or "OFFERING" or "FEEL_NO_PAIN" or "DEFRAGMENT" or "FOOTWORK" or "ADRENALINE" or "ACROBATICS" or "COOLHEADED";

    private static bool IsUniqueEngineOrClogCard(string idUpper, CardSnapshot c) =>
        idUpper is "BARRICADE" or "CORRUPTION" or "DEMON_FORM" or "BATTLE_TRANCE" or "HAVOC" or "RUPTURE" or
                  "BLOODLETTING" or "BRAND" or "ARMAMENTS" or "HEADBUTT" or "THUNDERCLAP" or "TREMBLE" or
                  "WHIRLWIND" or "FORGOTTEN_RITUAL" or "PACTS_END" or "FIEND_FIRE" or "SECOND_WIND" or
                  "SWORD_BOOMERANG" or "BREAKTHROUGH" ||
        c.RandomAutoPlayTopDeckAndExhaust;

    private static double ScoreIconicCardAndPenalizeTraps(
        CardSnapshot card,
        string id,
        int actNumber,
        int existingCopies,
        IReadOnlyList<CardSnapshot> currentDeck,
        int deckSize,
        int realFrontloadCount,
        int realBlockCount,
        int drawCount,
        int energyCount,
        int trueExhaustPayoffs,
        int exhaustEnablers,
        int trueStrengthSources,
        int weakOrStrDownCount,
        int hasBarricadeOrUnmovable,
        int hasRupture,
        int selfHpLossCards,
        bool lowHp,
        int postCombatHeal,
        out string? note)
    {
        note = null;
        int attackCount = currentDeck.Count(c => c.Category == CardCategory.Attack);
        int basicStrikes = currentDeck.Count(c => c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase));
        int multiHitAttacks = currentDeck.Count(c =>
            c.Category == CardCategory.Attack &&
            (c.Hits >= 2 ||
             c.Id.Equals("WHIRLWIND", StringComparison.OrdinalIgnoreCase) ||
             c.Id.Equals("FIEND_FIRE", StringComparison.OrdinalIgnoreCase) ||
             c.Id.Equals("THRASH", StringComparison.OrdinalIgnoreCase)));
        int attackExhaustEnablers = currentDeck.Count(c =>
            c.ExhaustsSelectedHandCards > 0 ||
            c.ExhaustsAllOtherHandCards ||
            c.Id.Equals("THRASH", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Equals("BURNING_PACT", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Equals("TRUE_GRIT", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Equals("BRAND", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Equals("PURITY", StringComparison.OrdinalIgnoreCase));
        double attackRatio = deckSize > 0 ? (double)attackCount / deckSize : 0.4;

        // --- Explicit Traps & High-Conditionality Penalties ---
        if (id == "THE_GAMBIT")
        {
            bool hasIntangibleEngine = currentDeck.Any(c => c.GainsIntangible > 0);
            if (hasBarricadeOrUnmovable > 0 || hasIntangibleEngine)
            {
                note = "孤注一掷受未格挡攻击即暴毙，仅壁垒/无实体防御体系可谨慎考虑";
                return -18.0;
            }
            note = "孤注一掷受任意1点未格挡攻击即暴毙，高危陷阱卡";
            return -45.0;
        }

        if (card.RandomAutoPlayTopDeckAndExhaust || id == "HAVOC")
        {
            if (trueExhaustPayoffs < 2)
            {
                note = "无成型腐化/无痛/黑拥双核时盲烧牌库顶风险极高";
                return -26.0;
            }
            return -4.0;
        }

        if (id == "FIGHT_ME")
        {
            if (multiHitAttacks >= 1 || trueStrengthSources >= 1)
            {
                note = "自带多段高倍率吃满+3力量成长，配合多段牌收益远超敌方+1力";
                return 12.0 + Math.Min(6.0, multiHitAttacks * 3.0);
            }
            if (weakOrStrDownCount >= 1)
            {
                note = "2费两段+3力量成长，有虚弱控制可稳吃敌方+1力";
                return 4.0;
            }
            note = "缺多段与虚弱控制时敌方+1力量有战损风险";
            return -18.0;
        }

        if (card.EnemyStrengthGain > 0)
        {
            note = $"给敌方永久 +{Math.Max(1, card.EnemyStrengthGain)} 力量，在多段精英/Boss战极易暴毙";
            return -20.0;
        }

        if (card.RequiresOnlyCardInHand || id == "RESTLESSNESS")
        {
            // Only triggers when it is the LAST remaining card in hand! Clunky in non-0-cost midrange/heavy decks.
            note = "需打空全部其余手牌才能触发，有高费卡或状态牌时易空卡";
            return -14.0;
        }

        if (card.RequiresExhaustThisTurnForEnergy || id == "FORGOTTEN_RITUAL")
        {
            if (exhaustEnablers < 4 || trueExhaustPayoffs == 0)
            {
                note = "缺乏高频消耗源时极易卡手空放";
                return -22.0;
            }
            return 4.0;
        }

        if (id == "PACTS_END")
        {
            if (exhaustEnablers < 4)
            {
                note = "消耗堆不足3张时0伤害卡手";
                return -24.0;
            }
            return 6.0;
        }

        if (id == "MIDNIGHT" || (!card.CostsX && card.Cost >= 5))
        {
            note = "超高原始费用易严重卡手";
            return -22.0;
        }

        if (id == "RUPTURE")
        {
            if (selfHpLossCards == 0)
            {
                note = "当前无自损牌触发器，抓入即白板";
                return -22.0;
            }
            if (selfHpLossCards < 2)
            {
                note = $"可靠自损触发源仅{selfHpLossCards}张(<2)，裸抓撕裂易成白板";
                return -16.0;
            }
            note = $"配合已有 {selfHpLossCards} 张自损牌持续叠力量";
            return 10.0 + Math.Min(10.0, (selfHpLossCards - 1) * 4.5);
        }

        if (id == "BLOODLETTING")
        {
            if (hasRupture > 0)
            {
                note = "0费产费+触发【撕裂】叠力量";
                return 14.0;
            }
            if (existingCopies == 0 && (!lowHp || postCombatHeal >= 6))
            {
                note = "蓝卡0费+2能，提前占位保障中后期费用运转";
                return 8.0;
            }
            if (lowHp && postCombatHeal == 0)
            {
                note = "残血无续航时自损3血偏险";
                return -8.0;
            }
            return 0.0;
        }

        if (id == "THRASH")
        {
            note = "1费两段永久吸收手牌攻击伤害，顶级成长输出终端";
            return 20.0 + (trueExhaustPayoffs > 0 ? 6.0 : 0.0) + (attackCount >= 5 ? 4.0 : 0.0);
        }

        if (id == "PRIMAL_FORCE")
        {
            if (basicStrikes >= 3)
            {
                note = "0费将手牌打击批量转化为1费20伤巨石，前中期质变输出";
                return 18.0;
            }
            if (basicStrikes >= 1 || attackCount >= 5)
            {
                note = "0费将手牌攻击转化为1费20伤巨石，显著提升单卡质量";
                return 12.0;
            }
            return 4.0;
        }

        if (id == "AGGRESSION")
        {
            int upgradableNonBasics = currentDeck.Count(c =>
                c.Category == CardCategory.Attack &&
                !c.IsUpgraded &&
                !c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase));
            note = "回合初从弃牌堆回手并升级攻击牌，中规中矩续航工具";
            return upgradableNonBasics >= 4 ? 7.0 : 4.0;
        }

        if (id == "HOWL_FROM_BEYOND")
        {
            if (attackExhaustEnablers == 0)
            {
                note = "3费过于笨重，无定向烧攻击牌手段时极易卡手";
                return -26.0;
            }
            note = "配合烧牌手段送入消耗堆后每回合免费群伤";
            return 10.0 + Math.Min(6.0, attackExhaustEnablers * 3.0);
        }

        if (id == "PILLAGE")
        {
            if (attackRatio < 0.35)
            {
                note = $"当前牌库攻击浓度仅{attackRatio:P0}，劫掠期望抽牌不足1.5张收益偏低";
                return -12.0;
            }
            if (attackRatio < 0.45)
            {
                note = $"攻击浓度{attackRatio:P0}中等，劫掠过牌稳定性一般";
                return -4.0;
            }
            note = $"高攻击浓度({attackRatio:P0})，劫掠可连续爆抽多张攻击牌";
            return 6.0;
        }

        if (id == "CRIMSON_MANTLE")
        {
            if (card.PerTurnBlock == 0)
            {
                note = "每回合1血换7~10甲，顶级持续防线与撕裂联动神卡";
                return 20.0 + (hasRupture > 0 ? 10.0 : 0.0);
            }
            if (postCombatHeal >= 6 || hasRupture > 0)
            {
                note = "配合战后回血/撕裂体系，绯红披风收益极高";
                return 6.0;
            }
            return 0.0;
        }

        if (id == "POMMEL_STRIKE")
        {
            if (card.IsUpgraded)
            {
                if (existingCopies <= 1)
                {
                    note = "已升级剑柄打击(抽2)高效润滑循环";
                    return 7.0;
                }
                note = "已有较多剑柄打击，继续抓取边际递减";
                return -4.0;
            }
            if (actNumber == 1 && existingCopies == 0)
            {
                note = "Act 1 首张优质直伤兼过牌";
                return 5.0;
            }
            if (actNumber == 1 && existingCopies == 1)
            {
                return 0.0;
            }
            note = "未升级剑柄打击仅抽1，中后期再抓易污染牌库";
            return -8.0;
        }

        if (id == "BRAND")
        {
            if (trueExhaustPayoffs == 0 && hasRupture == 0 && drawCount <= 1)
            {
                note = "无消耗/撕裂过牌支撑时亏手牌慢热";
                return -10.0;
            }
            return 5.0;
        }

        if (id == "BODY_SLAM")
        {
            bool hasEntrench = currentDeck.Any(c => c.Id.Equals("ENTRENCH", StringComparison.OrdinalIgnoreCase));
            int highBlockBurstCards = currentDeck.Count(c =>
                c.Id.Equals("IMPERVIOUS", StringComparison.OrdinalIgnoreCase) ||
                c.Id.Equals("SECOND_WIND", StringComparison.OrdinalIgnoreCase) ||
                c.Id.Equals("FEEL_NO_PAIN", StringComparison.OrdinalIgnoreCase) ||
                c.Id.Equals("ENTRENCH", StringComparison.OrdinalIgnoreCase));
            if (hasBarricadeOrUnmovable > 0 || hasEntrench || highBlockBurstCards >= 2)
            {
                note = "高防/壁垒体系核心0费转化终结技";
                return 18.0;
            }
            note = "无壁垒/高甲爆发引擎时裸抓全身撞击易卡手拖垮DPS";
            return -22.0;
        }

        if (id == "EVIL_EYE")
        {
            return trueExhaustPayoffs > 0 || exhaustEnablers >= 3 ? 6.0 : -6.0;
        }

        // --- Premium Unconditional S/A-Tier Staples ---
        if (id == "OFFERING")
        {
            if (lowHp && postCombatHeal == 0) return 6.0;
            note = "0费+2能+抽3顶级爆发润滑神卡";
            return 22.0;
        }

        if (id == "IMPERVIOUS")
        {
            note = "2费30甲单卡稳吃Boss重击，自带消耗不占次轮";
            return existingCopies == 0 ? 20.0 : 18.0;
        }

        if (id == "BURNING_PACT")
        {
            if (existingCopies == 0)
            {
                note = "过牌+精准消耗废牌/诅咒/眩晕，铁甲高胜率润滑核心";
                return 16.0;
            }
            if (existingCopies == 1)
            {
                note = "第二张烧牌过牌，强化循环与防污染";
                return 7.0;
            }
            return 0.0;
        }

        if (id == "TRUE_GRIT" && actNumber <= 2 && existingCopies == 0)
        {
            note = "前中期优质滤牌兼格挡工具";
            return 10.0;
        }

        if (id == "BLUDGEON" && existingCopies == 0)
        {
            note = "高额单段重击，破蜂巢与前中期斩杀利器";
            return 11.0;
        }

        if (id == "STOKE")
        {
            if (existingCopies >= 1)
            {
                note = "已有添柴，第二张仍可换牌滤杂";
                return 8.0;
            }
            note = "铁甲顶级金卡：整手消耗换新牌，契合消耗引擎与滤牌爆发";
            return 28.0 + (trueExhaustPayoffs > 0 ? 10.0 : 0.0);
        }

        if (id == "FIEND_FIRE")
        {
            if (existingCopies >= 1)
            {
                note = "已有恶魔之焰，多张连烧易把牌库烧空导致长战无牌可打";
                return -4.0;
            }
            note = "顶级爆发斩杀+全手牌精简消耗神卡";
            return 18.0 + (trueExhaustPayoffs > 0 ? 8.0 : 0.0);
        }

        if (id == "FEED")
        {
            note = "永久成长最大生命上限，全流程滚雪球神卡";
            return actNumber <= 2 ? 20.0 : 9.0;
        }

        if (id == "WHIRLWIND")
        {
            if (trueStrengthSources >= 2 || energyCount >= 2)
            {
                note = "高力量/产费支撑下旋风斩可作收割清杂";
                return 6.0;
            }
            note = "缺少高力量/产费支撑时旋风斩数值偏弱";
            return -4.0;
        }

        if (id == "BATTLE_TRANCE")
        {
            note = "0费抽3顶级润滑循环核心";
            return existingCopies == 0 ? 14.0 : 6.0;
        }

        if (id is "SHRUG_IT_OFF" or "UPPERCUT" or "FLAME_BARRIER" or "HEMOKINESIS")
        {
            note = "全期高费效比扎实中坚卡";
            return 9.0;
        }

        if (id is "INFLAME" or "STONE_ARMOR" or "CRUELTY" or "TANK" or "UNMOVABLE" or "JUGGERNAUT")
        {
            note = "稳定跨回合攻防强化能力";
            return 11.0;
        }

        if (id == "BARRICADE")
        {
            if (realBlockCount >= 4)
            {
                note = "高密度格挡体系质变终局核心";
                return 18.0;
            }
            return actNumber == 1 ? -8.0 : 5.0;
        }

        if (id is "SECOND_WIND")
        {
            if (existingCopies >= 1)
            {
                note = "已有重振精神，多张易互相烧牌卡手";
                return 0.0;
            }
            note = "批量清理状态/技能牌并转化高额格挡";
            return 12.0 + (trueExhaustPayoffs > 0 ? 8.0 : 0.0);
        }

        // --- Silent (猎手) Lightweight Traps, Gating & Staples ---
        if (id == "GRAND_FINALE")
        {
            if (drawCount <= 3 && deckSize > 16)
            {
                note = "缺少极致控牌/过牌压缩时华丽收场极易成死卡";
                return -22.0;
            }
            note = "过牌/薄牌支持下可作爆发终结技";
            return 4.0;
        }

        int poisonCardsInDeck = currentDeck.Count(c =>
            c.AppliesPoison > 0 ||
            c.Id.ToUpperInvariant() is "DEADLY_POISON" or "BOUNCING_FLASK" or "NOXIOUS_FUMES" or "HAZE" or "OUTBREAK" or "SNAKEBITE" or "ENVENOM");
        if (id is "BUBBLE_BUBBLE" or "MIRAGE" or "ACCELERANT")
        {
            if (poisonCardsInDeck == 0)
            {
                note = "牌组0毒源时裸抓中毒联动卡易成白板";
                return -18.0;
            }
            note = $"配合已有 {poisonCardsInDeck} 张毒源放大毒体系收益";
            return Math.Min(16.0, 6.0 + poisonCardsInDeck * 3.5);
        }

        int shivSourcesInDeck = currentDeck.Count(c =>
            c.GeneratesShivs > 0 ||
            c.Id.ToUpperInvariant() is "BLADE_DANCE" or "CLOAK_AND_DAGGER" or "UP_MY_SLEEVE" or "HIDDEN_DAGGERS" or "BLADE_OF_INK" or "FAN_OF_KNIVES" or "STORM_OF_STEEL" or "LEADING_STRIKE" or "INFINITE_BLADES");
        if (id is "KNIFE_TRAP" or "ACCURACY" or "PHANTOM_BLADES")
        {
            if (shivSourcesInDeck == 0)
            {
                note = "牌组无小刀源时裸抓小刀收益卡价值偏低";
                return -16.0;
            }
            note = $"配合已有 {shivSourcesInDeck} 张小刀源放大输出上限";
            return Math.Min(16.0, 6.0 + shivSourcesInDeck * 3.5);
        }

        if (id is "WRAITH_FORM" or "AFTERIMAGE" or "AFTER_IMAGE" or "ADRENALINE")
        {
            note = "静默猎手顶级泛用核心";
            return existingCopies == 0 ? 18.0 : 12.0;
        }
        if (id is "FOOTWORK" or "WELL_LAID_PLANS" or "MALAISE" or "PIERCING_WAIL" or "SHADOWMELD")
        {
            note = "静默猎手高胜率防御/控制中坚";
            return existingCopies == 0 ? 13.0 : 7.0;
        }
        if (id is "ACROBATICS" or "BACKFLIP" or "CALCULATED_GAMBLE" or "NOXIOUS_FUMES")
        {
            note = "静默猎手优质循环/持续输出组件";
            return existingCopies <= 1 ? 10.0 : 4.0;
        }

        return 0.0;
    }

    private static double ScoreBossMatchup(
        CardSnapshot card,
        string id,
        string bossIdUpper,
        int actNumber,
        int aoeCount,
        out string? note)
    {
        note = null;
        int totalDmg = card.BaseDamage * Math.Max(1, card.Hits);
        bool isStatusCleanup =
            card.ExhaustsNonAttackHandCards ||
            card.ExhaustsSelectedHandCards > 0 ||
            card.ExhaustsAllOtherHandCards ||
            id is "EVOLVE" or "FIRE_BREATHING" or "FEEL_NO_PAIN" or "DARK_EMBRACE";
        bool isMitigation = card.AppliesWeak > 0 || card.AppliesStrengthDown > 0;
        bool isScaling = IsTrueBossScalingEngine(card);

        // --- Act 1 Overgrowth ---
        if (bossIdUpper.Contains("VANTOM"))
        {
            if (isStatusCleanup)
            {
                note = "针对墨影幻灵：消化/利用塞入的伤口";
                return 9.0;
            }
            if (card.Category == CardCategory.Attack && card.Hits >= 2)
            {
                note = "针对墨影幻灵：多段快速破滑腻";
                return 8.0;
            }
            if (isMitigation)
            {
                note = "针对墨影幻灵：虚弱/降力压制双段重击";
                return 6.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("CEREMONIAL_BEAST"))
        {
            if (card.AppliesVulnerable > 0 || totalDmg >= 12)
            {
                note = "针对仪式巨兽：高爆发快速触发犁冲眩晕";
                return 7.0;
            }
            if (card.EffectiveBlock >= 10 || card.AppliesWeak > 0)
            {
                note = "针对仪式巨兽：扎实格挡/虚弱扛重击";
                return 7.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("THE_KIN"))
        {
            if (card.Roles.HasFlag(CardRoles.AoE))
            {
                note = "针对宗族多怪Boss：群伤大幅降低战损";
                return aoeCount <= 1 ? 14.0 : 6.0;
            }
            return 0.0;
        }

        // --- Act 1 Underdocks ---
        if (bossIdUpper.Contains("WATERFALL_GIANT"))
        {
            if (card.EffectiveBlock >= 12 || card.GainsBuffer > 0 || card.GainsIntangible > 0 || card.ExhaustsNonAttackHandCards)
            {
                note = "针对瀑布巨人：高单回合防线扛亡语蒸汽爆炸";
                return 9.0;
            }
            if (isScaling || totalDmg >= 14)
            {
                note = "针对瀑布巨人：爆发压缩蒸汽增压回合";
                return 7.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("SOUL_FYSH"))
        {
            if (isStatusCleanup)
            {
                note = "针对灵魂异鱼：清理呼唤状态牌免受-6扣血";
                return 11.0;
            }
            if ((card.Category == CardCategory.Attack && card.Hits >= 2) || card.AppliesPoison > 0 || isScaling)
            {
                note = "针对灵魂异鱼：穿透无实体/长战成长";
                return 7.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("LAGAVULIN"))
        {
            if (card.Category == CardCategory.Power || isScaling)
            {
                note = "针对乐嘉母体：利用沉睡3回合展开成长能力";
                return 11.0;
            }
            if (isMitigation || card.AppliesVulnerable > 0)
            {
                note = "针对乐嘉母体：易伤/减伤应对觉醒后减益与多段";
                return 6.0;
            }
            return 0.0;
        }

        // --- Act 2 Hive ---
        if (bossIdUpper.Contains("INSATIABLE"))
        {
            if (isScaling || card.AppliesVulnerable > 0 || totalDmg >= 14)
            {
                note = "针对无厌沙虫：补足流沙坑竞速输出";
                return 8.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("KAISER_CRAB"))
        {
            if (card.Roles.HasFlag(CardRoles.AoE) || isMitigation || isScaling)
            {
                note = "针对帝皇蟹：双钳压制与减伤";
                return 7.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("KNOWLEDGE_DEMON"))
        {
            if (isScaling || isStatusCleanup || (card.Roles.HasFlag(CardRoles.Draw) && card.DrawAmount >= 2))
            {
                note = "针对知识恶魔：长线成长与过牌清理";
                return 7.0;
            }
            return 0.0;
        }

        // --- Act 3 Glory ---
        if (bossIdUpper.Contains("QUEEN"))
        {
            bool isNonFrailDefOrMultiCounter =
                card.AppliesStrengthDown > 0 ||
                card.GainsIntangible > 0 ||
                card.GainsBuffer > 0 ||
                card.GainsPlating >= 3 ||
                card.PerTurnBlock >= 5 ||
                id is "FLAME_BARRIER" or "FEEL_NO_PAIN" or "BARRICADE" or "IMPERVIOUS";
            if (isNonFrailDefOrMultiCounter)
            {
                note = "针对女王：能力产甲/降力/免伤不受99脆弱削弱且克制多段";
                return 13.0;
            }
            if (isScaling || (card.Cost >= 2 && (totalDmg >= 18 || card.EffectiveBlock >= 15)))
            {
                note = "针对女王：高单卡价值契合束缚锁链每回合限打1张";
                return 9.0;
            }
            if (card.Category == CardCategory.Skill && !card.CostsX && card.Cost == 1 &&
                card.EffectiveBlock > 0 && card.EffectiveBlock <= 9 &&
                card.DrawAmount == 0 && card.AppliesWeak == 0 && card.AppliesStrengthDown == 0 &&
                !card.ExhaustsNonAttackHandCards)
            {
                note = "针对女王：永久99脆弱下低模1费纯防牌严重缩水";
                return -8.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("TEST_SUBJECT"))
        {
            if (isScaling || card.PerTurnBlock >= 4 || card.PerTurnStrength >= 1 || id is "FEED" or "REAPER")
            {
                note = "针对实验体三阶段持久战：刚需永久成长/续航上限";
                return 13.0;
            }
            return 0.0;
        }

        if (bossIdUpper.Contains("AEONGLASS"))
        {
            if (isStatusCleanup)
            {
                note = "针对永世沙漏：消耗清理枯萎状态牌";
                return 10.0;
            }
            if (isScaling || totalDmg >= 18)
            {
                note = "针对永世沙漏512高血：刚需爆发与长线成长";
                return 10.0;
            }
            if (card.BaseDamage == 0 && card.EffectiveBlock == 0 && card.DrawAmount == 0 &&
                (card.AppliesVulnerable == 1 || card.AppliesWeak == 1))
            {
                note = "永世沙漏自带3层人工制品，单层纯负面易被吃掉";
                return -6.0;
            }
            return 0.0;
        }

        return 0.0;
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
