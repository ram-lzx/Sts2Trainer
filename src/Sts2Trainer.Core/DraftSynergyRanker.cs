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
        int postCombatHeal = 0)
    {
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
        int hasBarricadeOrUnmovable = currentDeck.Count(c =>
            c.Id.Contains("BARRICADE", StringComparison.OrdinalIgnoreCase) ||
            c.Id.Contains("UNMOVABLE", StringComparison.OrdinalIgnoreCase));
        int hasRupture = currentDeck.Count(c => c.Id.Contains("RUPTURE", StringComparison.OrdinalIgnoreCase));
        int selfHpLossCards = currentDeck.Count(c => c.SelfHpLoss > 0 || c.PerTurnSelfHpLoss > 0);
        int trueBossScalingCount = currentDeck.Count(IsTrueBossScalingEngine);

        int discardPayoffs = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.DiscardSynergy) || c.Roles.HasFlag(CardRoles.Sly));
        int forgeStarAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.ForgeOrStarsPayoff) || c.StarCost > 0);
        int ostyAnchors = currentDeck.Count(c => c.Roles.HasFlag(CardRoles.OstyOrSummon));
        int highCostCount = currentDeck.Count(c => !c.CostsX && c.Cost >= 2);
        double avgCost = ComputeAvgCost(currentDeck);
        double hpRatio = playerMaxHp > 0 ? (double)playerHp / playerMaxHp : 1.0;
        bool lowHp = hpRatio < 0.55;

        // Disciplined Skip baseline: permissive in Act 1 thin decks, rises steeply past 19 cycle-2 cards to prevent deck bloat!
        double skipScore = cycle2Size <= 13
            ? 43.0
            : cycle2Size <= 19
                ? 46.0 + (cycle2Size - 13) * 2.2   // 19 -> 59.2
                : 59.2 + (cycle2Size - 19) * 2.75; // 23 -> 70.2, 26 -> 78.5

        if (actNumber >= 3) skipScore += 4.0;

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
                card, id, actNumber, realFrontloadCount, realBlockCount, drawCount,
                trueExhaustPayoffs, exhaustEnablers, trueStrengthSources,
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
                double pBonus = 18.0 + Math.Min(10.0, exhaustEnablers * 2.2);
                score += pBonus;
                reasons.Add((pBonus, "消耗体系核心发动机，支撑后期攻防循环"));
            }
            else if (trueExhaustPayoffs > 0 &&
                     (card.Dynamics.HasFlag(CardDynamics.Exhaust) ||
                      card.ExhaustsSelectedHandCards > 0 ||
                      card.ExhaustsAllOtherHandCards ||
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

            // -----------------------------------------------------------------
            // 7. Act Pacing & Late-Game Boss Win-Condition Audit
            // -----------------------------------------------------------------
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
            if (!card.CostsX && card.Cost >= 2 && energyCount == 0 && avgCost >= 1.30 && card.Category != CardCategory.Power)
            {
                score -= 5.5;
            }

            int clamped = (int)Math.Clamp(Math.Round(score), 10, 99);
            string topReason = reasons.Count > 0
                ? string.Join("；", reasons.OrderByDescending(r => r.Weight).Select(r => r.Text).Distinct().Take(2))
                : "常规过渡单卡，按牌组厚度权衡跳过";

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
        return id is "INFLAME" or "DEMON_FORM" or "SPOT_WEAKNESS" or "LIMIT_BREAK" or "DOMINATE" or "RUPTURE" or "HELLRAISER" or "AGGRESSION" ||
               c.PerTurnStrength > 0 ||
               (c.GainsStrength >= 2 && c.EnemyStrengthGain == 0 && id != "SETUP_STRIKE");
    }

    private static bool IsTrueBossScalingEngine(CardSnapshot c)
    {
        string id = c.Id.ToUpperInvariant();
        if (IsTrueExhaustPayoff(c) || IsTrueStrengthSource(c)) return true;
        if (id is "BARRICADE" or "CRIMSON_MANTLE" or "STONE_ARMOR" or "JUGGERNAUT" or "UNMOVABLE" or "TANK" or
                  "CRUELTY" or "ONE_TWO_PUNCH" or "PYRE" or "FIEND_FIRE" or "BODY_SLAM" or "ECHO_FORM" or
                  "DEFRAGMENT" or "CAPACITOR" or "LOOP" or "BIASED_COGNITION" or
                  "FOOTWORK" or "NOXIOUS_FUMES" or "ACCELERANT" or "WELL_LAID_PLANS" or "WRAITH_FORM" or "CATALYST" or
                  "FURNACE" or "REAPER_FORM")
        {
            return true;
        }
        return c.Category == CardCategory.Power &&
               (c.PerTurnBlock >= 4 || c.PerTurnStrength >= 1 || c.PerTurnEnergy >= 1 || c.PerTurnDraw >= 1 || c.GainsPlating >= 3);
    }

    private static bool IsFreelyStackableCard(string idUpper) =>
        idUpper is "SHRUG_IT_OFF" or "OFFERING" or "POMMEL_STRIKE" or "FEEL_NO_PAIN" or "DEFRAGMENT" or "FOOTWORK" or "ADRENALINE" or "ACROBATICS" or "COOLHEADED";

    private static bool IsUniqueEngineOrClogCard(string idUpper, CardSnapshot c) =>
        idUpper is "BARRICADE" or "CORRUPTION" or "DEMON_FORM" or "BATTLE_TRANCE" or "HAVOC" or "RUPTURE" or
                  "BLOODLETTING" or "BRAND" or "ARMAMENTS" or "HEADBUTT" or "THUNDERCLAP" or "TREMBLE" or
                  "WHIRLWIND" or "FORGOTTEN_RITUAL" or "PACTS_END" ||
        c.RandomAutoPlayTopDeckAndExhaust;

    private static double ScoreIconicCardAndPenalizeTraps(
        CardSnapshot card,
        string id,
        int actNumber,
        int realFrontloadCount,
        int realBlockCount,
        int drawCount,
        int trueExhaustPayoffs,
        int exhaustEnablers,
        int trueStrengthSources,
        int hasBarricadeOrUnmovable,
        int hasRupture,
        int selfHpLossCards,
        bool lowHp,
        int postCombatHeal,
        out string? note)
    {
        note = null;

        // --- Explicit Traps & High-Conditionality Penalties ---
        if (card.RandomAutoPlayTopDeckAndExhaust || id == "HAVOC")
        {
            if (trueExhaustPayoffs < 2)
            {
                note = "无成型腐化/无痛/黑拥双核时盲烧牌库顶风险极高";
                return -26.0;
            }
            return -4.0;
        }

        if (card.EnemyStrengthGain > 0 || id == "FIGHT_ME")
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
                return -18.0;
            }
            note = $"配合已有 {selfHpLossCards} 张自损牌持续叠力量";
            return 10.0 + Math.Min(10.0, selfHpLossCards * 4.0);
        }

        if (id == "BLOODLETTING")
        {
            if (drawCount <= 1 && hasRupture == 0)
            {
                note = "缺过牌与撕裂时亏卡位且白掉3血";
                return -16.0;
            }
            if (lowHp && hasRupture == 0) return -14.0;
            return hasRupture > 0 ? 8.0 : -4.0;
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
            if (hasBarricadeOrUnmovable > 0 || realBlockCount >= 5)
            {
                note = "高防/壁垒体系核心0费转化终结技";
                return 18.0;
            }
            return actNumber == 1 ? -8.0 : 0.0;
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
            return 18.0;
        }

        if (id == "FIEND_FIRE")
        {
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
            note = "灵活X费全屏清杂与力量倍率收割核心";
            return (actNumber <= 2 ? 15.0 : 10.0) + (trueStrengthSources > 0 ? 6.0 : 0.0);
        }

        if (id is "BATTLE_TRANCE" or "SHRUG_IT_OFF" or "POMMEL_STRIKE" or "UPPERCUT" or "FLAME_BARRIER" or "HEMOKINESIS")
        {
            note = "全期高费效比扎实中坚卡";
            return 9.0;
        }

        if (id is "INFLAME" or "STONE_ARMOR" or "CRUELTY" or "TANK" or "UNMOVABLE" or "AGGRESSION" or "JUGGERNAUT")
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
            note = "批量清理状态/技能牌并转化高额格挡";
            return 12.0 + (trueExhaustPayoffs > 0 ? 8.0 : 0.0);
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
