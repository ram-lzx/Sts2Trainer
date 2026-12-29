using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core;

public enum PotionTier
{
    C = 0, // V0 = 6
    B = 1, // V0 = 13
    A = 2, // V0 = 20
    S = 3  // V0 = 28
}

public sealed record PotionDecision(
    PotionSnapshot Potion,
    PotionTier Tier,
    double EstimatedHpSavedEv,
    double Threshold,
    bool ShouldUse,
    string Reason);

public static class PotionValueEvaluator
{
    public static double GetBaseValue(PotionTier tier) => tier switch
    {
        PotionTier.S => 28.0,
        PotionTier.A => 20.0,
        PotionTier.B => 13.0,
        _ => 6.0
    };

    public static PotionTier ClassifyTier(PotionSnapshot potion)
    {
        string id = potion.Id.ToUpperInvariant();

        // Tier S (V0 = 28): Run-saving / Boss-breaking high-leverage StS2 potions
        if (potion.GrantsIntangibleOrBuffer ||
            id.Contains("GHOST_IN_A_JAR") ||
            id.Contains("FAIRY_IN_A_BOTTLE") ||
            id.Contains("ENTROPIC_BREW") ||
            id.Contains("DUPLICATOR") ||
            id.Contains("DUPLICATION") ||
            id.Contains("DUP_POTION") ||
            id.Contains("HEART_OF_IRON") ||
            id.Contains("AMBROSIA") ||
            id.Contains("LIQUID_MEMORIES") ||
            id.Contains("SNECKO_OIL") ||
            id.Contains("FRUIT_JUICE") ||
            id.Contains("BEETLE_JUICE") ||
            id.Contains("SHACKLING_POTION") ||
            id.Contains("LUCKY_TONIC") ||
            id.Contains("GAMBLERS_BREW") ||
            id.Contains("SOLDIERS_STEW") ||
            id.Contains("MAZALETHS_GIFT") ||
            id.Contains("COSMIC_CONCOCTION") ||
            id.Contains("OROBIC_ACID"))
        {
            return PotionTier.S;
        }

        // Tier A (V0 = 20): Permanent combat scaling or high-leverage creation
        if (id.Contains("CULTIST") ||
            id.Contains("STRENGTH_POTION") ||
            id.Contains("DEXTERITY_POTION") ||
            id.Contains("FOCUS_POTION") ||
            id.Contains("ANCIENT_POTION") ||
            id.Contains("POTION_OF_CAPACITY") ||
            id.Contains("CAPACITY_POTION") ||
            id.Contains("POWER_POTION") ||
            id.Contains("LIQUID_BRONZE") ||
            id.Contains("DISTILLED_CHAOS") ||
            id.Contains("REGEN_POTION") ||
            id.Contains("FYSH_OIL") ||
            id.Contains("SHIP_IN_A_BOTTLE") ||
            id.Contains("BONE_BREW") ||
            id.Contains("TOUCH_OF_INSANITY") ||
            id.Contains("ESSENCE_OF_DARKNESS") ||
            id.Contains("BOTTLED_POTENTIAL") ||
            potion.Strength >= 2 ||
            potion.Dexterity >= 2)
        {
            return PotionTier.A;
        }

        // Tier B (V0 = 13): Solid tactical frontload / block / tempo
        if (id.Contains("FIRE_POTION") ||
            id.Contains("EXPLOSIVE_AMPOULE") ||
            id.Contains("EXPLOSIVE_POTION") ||
            id.Contains("BLOCK_POTION") ||
            id.Contains("VULNERABLE_POTION") ||
            id.Contains("FEAR_POTION") ||
            id.Contains("WEAK_POTION") ||
            id.Contains("ENERGY_POTION") ||
            id.Contains("SWIFT_POTION") ||
            id.Contains("POISON_POTION") ||
            id.Contains("CUNNING_POTION") ||
            id.Contains("BLOOD_POTION") ||
            id.Contains("SPEED_POTION") ||
            id.Contains("FLEX_POTION") ||
            id.Contains("ATTACK_POTION") ||
            id.Contains("SKILL_POTION") ||
            potion.Damage >= 10 ||
            potion.Block >= 10 ||
            potion.Energy >= 2 ||
            potion.Draw >= 3 ||
            potion.Heal >= 8)
        {
            return PotionTier.B;
        }

        if (string.Equals(potion.Rarity, "Rare", StringComparison.OrdinalIgnoreCase))
        {
            return PotionTier.A;
        }
        if (string.Equals(potion.Rarity, "Uncommon", StringComparison.OrdinalIgnoreCase))
        {
            return PotionTier.B;
        }

        return PotionTier.C;
    }

    public static double ComputeUseThreshold(PotionTier tier, CombatSnapshot snap)
    {
        double v0 = GetBaseValue(tier);

        double mRoom = snap.RoomTypeTag switch
        {
            // Act 3 Boss is the FINAL fight ONLY when IsFinalAct3Boss (NOT A10 DoubleBoss #1!)
            "Boss" => (snap.ActIndex >= 2 && snap.IsFinalAct3Boss) ? 0.14 : 0.36,
            "Elite" => 0.68,
            _ => 1.15
        };

        int maxSlots = Math.Max(1, snap.MaxPotionSlots);
        bool beltFull = snap.SafePotions.Count >= maxSlots;
        double mSlot = beltFull ? (tier == PotionTier.S ? 0.78 : (tier == PotionTier.A ? 0.65 : 0.55)) : 1.0;

        double hpRatio = snap.PlayerMaxHp > 0 ? (double)snap.PlayerHp / snap.PlayerMaxHp : 1.0;
        double mHp = hpRatio < 0.30 ? 0.55
            : hpRatio < 0.50 ? 0.78
            : hpRatio > 0.75 ? 1.15
            : 1.0;

        double mAct = snap.ActIndex switch
        {
            0 => 0.90,
            1 => 1.00,
            _ => 0.80
        };

        double mRelic = 1.0;
        foreach (RelicSnapshot r in snap.SafeRelics)
        {
            string rid = r.Id.ToUpperInvariant();
            if (rid.StartsWith("FAKE_", StringComparison.Ordinal)) continue;
            if (rid == "WHITE_BEAST_STATUE" || rid.Contains("WHITE_BEAST_STATUE")) mRelic *= 0.65;
            if (rid == "SOZU") mRelic *= 1.85;
        }

        return v0 * mRoom * mSlot * mHp * mAct * mRelic;
    }

    private static int EstimateStrengthDownHpSaved(CombatSnapshot snap, PotionSnapshot p, int barkMult, int bestHpLost)
    {
        int strDown = p.StrengthDown * barkMult;
        if (strDown <= 0 || bestHpLost <= 0) return 0;

        int rawReduced = 0;
        if (p.IsAoE || p.Id.Contains("SHACKLING", StringComparison.OrdinalIgnoreCase))
        {
            foreach (EnemyCombatSnapshot e in snap.Enemies)
            {
                if (e.Hp <= 0 || CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison) || e.Artifact > 0) continue;
                foreach (AttackHitGroup h in e.SafeHits)
                {
                    if (h.Repeats > 0 && h.SingleDamage > 0)
                    {
                        rawReduced += Math.Min(h.SingleDamage, strDown) * h.Repeats;
                    }
                }
            }
        }
        else
        {
            int bestSingleEnemyReduced = 0;
            foreach (EnemyCombatSnapshot e in snap.Enemies)
            {
                if (e.Hp <= 0 || CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison) || e.Artifact > 0) continue;
                int red = 0;
                foreach (AttackHitGroup h in e.SafeHits)
                {
                    if (h.Repeats > 0 && h.SingleDamage > 0)
                    {
                        red += Math.Min(h.SingleDamage, strDown) * h.Repeats;
                    }
                }
                if (red > bestSingleEnemyReduced) bestSingleEnemyReduced = red;
            }
            rawReduced = bestSingleEnemyReduced;
        }

        return Math.Min(bestHpLost, rawReduced);
    }

    private static int EstimateDamageReductionHpSaved(CombatSnapshot snap, PotionSnapshot p, int barkMult, int bestHpLost)
    {
        int pct = Math.Min(90, p.DamageReductionPercent * barkMult);
        if (pct <= 0 || bestHpLost <= 0) return 0;

        if (p.IsAoE)
        {
            int totalRaw = snap.Enemies.Sum(e => e.Hp > 0 && e.Artifact == 0 ? e.TotalRawAttackDamage : 0);
            return Math.Min(bestHpLost, (int)Math.Floor(totalRaw * (pct / 100.0)));
        }

        // Single-target damage reduction (e.g. Beetle Juice -30% on highest attacking enemy without Artifact)
        int maxEnemyRaw = snap.Enemies
            .Where(e => e.Hp > 0 && e.Artifact == 0 && !CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison))
            .Select(e => e.TotalRawAttackDamage)
            .DefaultIfEmpty(0)
            .Max();
        return Math.Min(bestHpLost, (int)Math.Floor(maxEnemyRaw * (pct / 100.0)));
    }

    public static IReadOnlyList<PotionDecision> EvaluateAll(
        CombatSnapshot snap,
        IReadOnlyList<TurnPlanOption> plans,
        DefenseOutcome baselineDefense,
        double estimatedRemainingTurns,
        CombatTacticalProfile? profile = null)
    {
        CombatTacticalProfile effProfile = (profile ?? CombatTacticalProfile.Standard).ResolveForRound(snap.RoundNumber);
        var results = new List<PotionDecision>();
        var activePotions = snap.SafePotions
            .Where(p => p.IsActiveUsable && !p.IsAutomatic && !p.Id.Contains("FAIRY", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (activePotions.Count == 0)
        {
            return results;
        }

        bool hasSacredBark = snap.SafeRelics.Any(r =>
            !r.Id.StartsWith("FAKE_", StringComparison.OrdinalIgnoreCase) &&
            r.Id.Contains("SACRED_BARK", StringComparison.OrdinalIgnoreCase));
        bool hasOrnithopter = snap.SafeRelics.Any(r =>
            !r.Id.StartsWith("FAKE_", StringComparison.OrdinalIgnoreCase) &&
            r.Id.Contains("TOY_ORNITHOPTER", StringComparison.OrdinalIgnoreCase));
        bool hasSneckoSkull = snap.SafeRelics.Any(r =>
            !r.Id.StartsWith("FAKE_", StringComparison.OrdinalIgnoreCase) &&
            r.Id.Contains("SNECKO_SKULL", StringComparison.OrdinalIgnoreCase));
        int barkMult = hasSacredBark ? 2 : 1;
        double orniBonus = hasOrnithopter ? 5.0 : 0.0;

        int maxSlots = Math.Max(1, snap.MaxPotionSlots);
        bool beltFull = snap.SafePotions.Count >= maxSlots;

        int bestHpLost = plans.Count > 0 ? plans.Min(p => p.ExpectedHpLost) : baselineDefense.ExactHpLost;
        bool alreadyFullLethal = plans.Any(p => p.IsFullLethal);
        int bestTwoTurnHpLost = snap.ClairvoyantMode
            ? plans.Where(p => p.ExpectedTwoTurnHpLost >= 0).Select(p => p.ExpectedTwoTurnHpLost).DefaultIfEmpty(-1).Min()
            : -1;
        bool twoTurnLethalCrisis = snap.ClairvoyantMode && !alreadyFullLethal &&
                                   bestTwoTurnHpLost >= snap.PlayerHp && bestHpLost < snap.PlayerHp;
        int bestDmgDealt = plans.Count > 0 ? plans.Max(p => p.TotalDamageDealt) : 0;
        bool hasNonMinionAlive = snap.Enemies.Any(e => e.Hp > 0 && !IsMinionEnemy(e));
        var primaryEnemies = hasNonMinionAlive
            ? snap.Enemies.Where(e => e.Hp > 0 && !IsMinionEnemy(e)).ToList()
            : snap.Enemies.Where(e => e.Hp > 0).ToList();
        int totalEnemyHp = primaryEnemies.Sum(e => Math.Max(0, e.Hp) + Math.Max(0, e.Block));
        int remainingEnemyHpGap = Math.Max(0, totalEnemyHp - bestDmgDealt);
        bool hasAdaptableEnemy = primaryEnemies.Any(e =>
            e.Hp > 0 && EnemyTacticsClassifier.Classify(e).Has(EnemyTraitFlags.MultiPhaseAdaptable));
        int netVulnerableHpLoss = Math.Max(0, bestHpLost - Math.Min(bestHpLost, snap.PostCombatHeal / 2));
        int incomingHitsThisTurn = snap.Enemies
            .Where(e => e.Hp > 0)
            .Sum(e => e.SafeHits.Sum(h => h.Repeats));

        foreach (PotionSnapshot p in activePotions)
        {
            PotionTier tier = ClassifyTier(p);
            double threshold = ComputeUseThreshold(tier, snap);
            string id = p.Id.ToUpperInvariant();
            bool isDefPotion = p.GrantsIntangibleOrBuffer || p.StrengthDown > 0 || p.DamageReductionPercent > 0 ||
                               p.Block > 0 || p.Weak > 0 || p.Heal > 0 || id.Contains("FORTIFIER") ||
                               id.Contains("SHACKLING") || id.Contains("BEETLE_JUICE") || id.Contains("GHOST_IN_A_JAR") ||
                               id.Contains("BLOCK_POTION") || id.Contains("WEAK_POTION") || id.Contains("SPEED_POTION") ||
                               id.Contains("LUCKY_TONIC") || id.Contains("PLATING") || id.Contains("HEART_OF_IRON") ||
                               id.Contains("REGEN_POTION");
            if (snap.RoomTypeTag == "Boss") threshold *= effProfile.BossPotionThresholdMult;
            if (isDefPotion) threshold *= effProfile.DefensivePotionThresholdMult;
            threshold *= effProfile.GeneralPotionThresholdMult;

            // Special Case 1: Fruit Juice — drink on lethal save, full belt, or any missing HP (+5 Max HP & +5 Heal!)
            if (id.Contains("FRUIT_JUICE"))
            {
                int maxHpGain = 5 * barkMult;
                if (bestHpLost >= snap.PlayerHp && snap.PlayerHp + maxHpGain > bestHpLost)
                {
                    results.Add(new PotionDecision(p, tier, 999.0, threshold, true,
                        $"致命危机(预计掉{bestHpLost})：立刻喝【{p.Title}】(上限与血量+{maxHpGain})保命！"));
                }
                else if (beltFull || snap.PlayerHp < snap.PlayerMaxHp)
                {
                    string why = beltFull ? "满药水栏立刻喝" : "未满血立刻喝";
                    results.Add(new PotionDecision(p, tier, 100.0, threshold, true,
                        $"{why}【{p.Title}】永久+{maxHpGain}上限并腾药水格"));
                }
                else
                {
                    results.Add(new PotionDecision(p, tier, 0.0, threshold, false, "满血且非满栏暂留"));
                }
                continue;
            }

            // Special Case 1.5: Foul Potion deals 12 UNBLOCKABLE/UNPOWERED DAMAGE TO EVERYONE INCLUDING THE PLAYER,
            // and can be thrown at the Shop Merchant for +100 Gold outside combat!
            if (id.Contains("FOUL_POTION"))
            {
                int foulDmg = Math.Max(12, p.Damage);
                bool killsSelf = snap.PlayerHp <= bestHpLost + foulDmg + 4;
                bool cleanFinisher = !hasAdaptableEnemy && !killsSelf && !alreadyFullLethal &&
                                     remainingEnemyHpGap > 0 && remainingEnemyHpGap <= foulDmg &&
                                     snap.PlayerHp > bestHpLost + foulDmg + 12;
                if (!cleanFinisher)
                {
                    results.Add(new PotionDecision(p, tier, 0.0, threshold, false, "污浊药水会自伤12点，留到商店砸商人换100金或安全斩杀更赚"));
                    continue;
                }
            }

            int savedByStrDown = EstimateStrengthDownHpSaved(snap, p, barkMult, bestHpLost);
            int savedByDmgRed = EstimateDamageReductionHpSaved(snap, p, barkMult, bestHpLost);
            bool isFortifier = id.Contains("FORTIFIER");
            int fortifierAddedBlk = isFortifier ? snap.PlayerBlock * 2 * barkMult : 0;
            bool isTempStrength = id.Contains("FLEX_POTION");
            bool isTempDex = id.Contains("SPEED_POTION");

            // Estimate affordable block-granting plays in hand (used by SPEED_POTION)
            int affordableBlockPlays = 0;
            if (isTempDex && p.Dexterity > 0)
            {
                int budget = Math.Max(0, snap.Energy);
                foreach (CardSnapshot c in snap.Hand
                    .Where(c => c.IsPlayable && c.EffectiveBlock > 0 &&
                                (c.Category == CardCategory.Skill || c.Category == CardCategory.Attack))
                    .OrderBy(c => Math.Max(0, c.Cost)))
                {
                    int cCost = Math.Max(0, c.Cost);
                    if (c.CostsX)
                    {
                        if (budget > 0) { affordableBlockPlays++; budget = 0; }
                        continue;
                    }
                    if (cCost <= budget)
                    {
                        affordableBlockPlays++;
                        budget -= cCost;
                    }
                }
            }
            int tempDexExtraBlk = isTempDex && affordableBlockPlays > 0
                ? (int)Math.Floor(affordableBlockPlays * p.Dexterity * barkMult * (snap.PlayerPowers.Frail > 0 ? 0.75 : 1.0))
                : 0;
            bool hasUnshieldedAttackingEnemy = snap.Enemies.Any(e =>
                e.Hp > 0 && !CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison) &&
                e.TotalRawAttackDamage > 0 && e.Artifact == 0);
            int badHandCards = snap.Hand.Count(c =>
                c.Category is CardCategory.Status or CardCategory.Curse ||
                c.Dynamics.HasFlag(CardDynamics.Unplayable) ||
                !c.IsPlayable ||
                (!c.CostsX && c.Cost > snap.Energy) ||
                (bestHpLost >= 10 && c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) ||
                (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase) && c.EffectiveBlock <= 4));

            // Special Case 2: Lethal survival emergency (includes SHACKLING_POTION, BEETLE_JUICE, FORTIFIER, SPEED_POTION, GAMBLERS_BREW & SKILL_POTION!)
            if (bestHpLost >= snap.PlayerHp)
            {
                int effectiveHeal = p.Heal > 0
                    ? Math.Min(Math.Max(0, snap.PlayerMaxHp - snap.PlayerHp), p.Heal * barkMult)
                    : 0;
                bool genCardCanSave = false;
                if (snap.ClairvoyantMode &&
                    snap.ClairvoyantPotionGeneratedCards != null &&
                    snap.ClairvoyantPotionGeneratedCards.TryGetValue(id, out IReadOnlyList<CardSnapshot>? emergencyGen) &&
                    emergencyGen.Count > 0)
                {
                    genCardCanSave = emergencyGen.Any(gc =>
                        gc.GainsIntangible > 0 || gc.GainsBuffer > 0 ||
                        (gc.EffectiveBlock > 0 && gc.EffectiveBlock + snap.PlayerHp > bestHpLost) ||
                        gc.AppliesStrengthDown > 0 ||
                        (gc.AppliesWeak > 0 && hasUnshieldedAttackingEnemy) ||
                        (!hasAdaptableEnemy && gc.BaseDamage * Math.Max(1, gc.Hits) >= remainingEnemyHpGap && remainingEnemyHpGap > 0));
                }

                bool canSave = p.GrantsIntangibleOrBuffer ||
                               (p.Block * barkMult + snap.PlayerHp > bestHpLost) ||
                               (isFortifier && fortifierAddedBlk > 0 && fortifierAddedBlk + snap.PlayerHp > bestHpLost) ||
                               (isTempDex && tempDexExtraBlk > 0 && tempDexExtraBlk + snap.PlayerHp > bestHpLost) ||
                               (effectiveHeal > 0 && effectiveHeal + snap.PlayerHp > bestHpLost) ||
                               (savedByStrDown > 0 && bestHpLost - savedByStrDown < snap.PlayerHp) ||
                               (savedByDmgRed > 0 && bestHpLost - savedByDmgRed < snap.PlayerHp) ||
                               (p.Weak > 0 && hasUnshieldedAttackingEnemy) ||
                               (p.Poison > 0 && snap.Enemies.Any(e => e.Hp > 0 && e.Artifact == 0 && e.TotalRawAttackDamage > 0 &&
                                   !CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison, snap.PlayerPowers.Accelerant) &&
                                   CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison + p.Poison * barkMult + (hasSneckoSkull ? 1 : 0), snap.PlayerPowers.Accelerant) &&
                                   bestHpLost - Math.Min(bestHpLost, e.TotalRawAttackDamage) < snap.PlayerHp)) ||
                               (id.Contains("GAMBLERS_BREW") && badHandCards >= 1) ||
                               genCardCanSave ||
                               (!snap.ClairvoyantMode && id.Contains("SKILL_POTION"));
                if (canSave)
                {
                    string saveDetail = savedByStrDown > 0 ? $"降力省{savedByStrDown}血"
                        : savedByDmgRed > 0 ? $"减伤省{savedByDmgRed}血"
                        : p.GrantsIntangibleOrBuffer ? "无实体免伤"
                        : isFortifier && fortifierAddedBlk > 0 ? $"三倍护甲+{fortifierAddedBlk}甲"
                        : isTempDex && tempDexExtraBlk > 0 ? $"临时敏捷+{tempDexExtraBlk}甲"
                        : effectiveHeal > 0 ? $"回血+{effectiveHeal}"
                        : p.Block > 0 ? $"+{p.Block * barkMult}甲"
                        : id.Contains("GAMBLERS_BREW") ? "赌徒特酿换牌找防"
                        : id.Contains("SKILL_POTION") ? "0费技能找保命牌"
                        : "保命";
                    results.Add(new PotionDecision(p, tier, 999.0, threshold, true,
                        $"致命危机(预计掉{bestHpLost})：立刻交【{p.Title}】({saveDetail})保命！"));
                    continue;
                }
            }

            // Compute quantitative HP-saved EV
            double ev = orniBonus;
            string reasonTag = "";

            // A) Intangible / Buffer mitigation EV
            bool isBufferPotion = p.Buffer > 0 || id.Contains("LUCKY_TONIC");
            if (isBufferPotion)
            {
                int bufStacks = Math.Max(1, p.Buffer) * barkMult;
                if (bestHpLost > 0)
                {
                    int maxSingleHit = snap.Enemies
                        .Where(e => e.Hp > 0 && !CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison))
                        .SelectMany(e => e.SafeHits)
                        .Select(h => h.SingleDamage)
                        .DefaultIfEmpty(bestHpLost)
                        .Max();
                    int mitigated = bufStacks >= 2
                        ? bestHpLost
                        : Math.Min(bestHpLost, Math.Max(maxSingleHit, bestHpLost));
                    double bufEv = mitigated;
                    if (snap.RoomTypeTag == "Monster" && bestHpLost <= snap.PostCombatHeal + 4)
                    {
                        bufEv = Math.Max(0, bestHpLost - snap.PostCombatHeal);
                    }
                    if (bufEv > ev - orniBonus)
                    {
                        ev = bufEv + orniBonus;
                        reasonTag = $"缓冲{bufStacks}层抵挡重击约省{mitigated}血";
                    }
                }
                else if (!alreadyFullLethal && snap.RoundNumber <= 2 &&
                         (snap.RoomTypeTag == "Boss" || (snap.RoomTypeTag == "Elite" && snap.ActIndex >= 2)))
                {
                    // Buffer persists across turns until consumed, so proactive use in Boss / Act 3 Elite never wastes it
                    double proactiveBufEv = (snap.RoomTypeTag == "Boss" ? 18.0 : 14.0) * Math.Min(2, bufStacks);
                    if (proactiveBufEv > ev - orniBonus)
                    {
                        ev = proactiveBufEv + orniBonus;
                        reasonTag = $"预挂{bufStacks}层缓冲跨回合防重击";
                    }
                }
            }
            else if (p.GrantsIntangibleOrBuffer && bestHpLost > 0)
            {
                int totalHits = Math.Max(1, snap.Enemies.Sum(e => e.SafeHits.Sum(h => h.Repeats)));
                int mitigated = Math.Max(0, bestHpLost - totalHits);
                double intangEv = mitigated;
                if (snap.RoomTypeTag == "Monster" && bestHpLost <= snap.PostCombatHeal + 4)
                {
                    intangEv = Math.Max(0, bestHpLost - snap.PostCombatHeal);
                }
                if (intangEv > ev - orniBonus)
                {
                    ev = intangEv + orniBonus;
                    reasonTag = $"免伤约省{mitigated}血";
                }
            }

            // B) StrengthDown (e.g. Shackling Potion) & DamageReduction (e.g. Beetle Juice) EV
            if (savedByStrDown > 0 && savedByStrDown + orniBonus > ev)
            {
                ev = savedByStrDown + orniBonus;
                reasonTag = $"降力-{p.StrengthDown * barkMult}省{savedByStrDown}血";
            }

            if (savedByDmgRed > 0)
            {
                // Beetle Juice lasts 4 turns; include multi-turn defensive horizon bonus
                double multiTurnBonus = estimatedRemainingTurns >= 3.0 ? Math.Min(12.0, (estimatedRemainingTurns - 1.0) * 3.5) : 0.0;
                double redEv = savedByDmgRed + multiTurnBonus + orniBonus;
                if (redEv > ev)
                {
                    ev = redEv;
                    reasonTag = $"减伤{p.DamageReductionPercent * barkMult}%省{savedByDmgRed}血+续防";
                }
            }

            // C) Block / BlockNextTurn (Ship in a Bottle) / Heal / Weak defense EV
            if (p.Block > 0 && bestHpLost > 0)
            {
                int saved = Math.Min(bestHpLost, p.Block * barkMult);
                double nextTurnBonus = (p.BlockNextTurn > 0 && !alreadyFullLethal && estimatedRemainingTurns >= 2.0)
                    ? p.BlockNextTurn * barkMult * 0.72
                    : 0.0;
                double blkEv = saved + nextTurnBonus + orniBonus;
                if (blkEv > ev)
                {
                    ev = blkEv;
                    reasonTag = nextTurnBonus > 0
                        ? $"+{p.Block * barkMult}甲(省{saved}血)+次轮{p.BlockNextTurn * barkMult}甲"
                        : $"+{p.Block * barkMult}甲省{saved}血";
                }
            }
            else if (p.BlockNextTurn > 0 && !alreadyFullLethal && estimatedRemainingTurns >= 2.0 &&
                     snap.RoomTypeTag is "Boss" or "Elite" && bestHpLost >= 4)
            {
                double nextTurnEv = Math.Min(bestHpLost, p.Block * barkMult) + p.BlockNextTurn * barkMult * 0.72 + orniBonus;
                if (nextTurnEv > ev)
                {
                    ev = nextTurnEv;
                    reasonTag = $"当轮+{p.Block * barkMult}甲+次轮{p.BlockNextTurn * barkMult}甲";
                }
            }

            if (p.Heal > 0)
            {
                int missingHp = Math.Max(0, snap.PlayerMaxHp - snap.PlayerHp);
                int healed = Math.Min(missingHp, p.Heal * barkMult);
                double healEv = healed + orniBonus;
                if (healEv > ev)
                {
                    ev = healEv;
                    reasonTag = $"回复{healed}血";
                }
            }

            if (p.Weak > 0 && bestHpLost > 0 && hasUnshieldedAttackingEnemy)
            {
                int incoming = snap.Enemies
                    .Where(e => e.Hp > 0 && e.Artifact == 0 && !CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison))
                    .Sum(e => e.TotalRawAttackDamage);
                int saved = Math.Min(bestHpLost, (int)Math.Floor(incoming * 0.25)) + (estimatedRemainingTurns >= 3.0 ? 4 : 0);
                double wkEv = saved + orniBonus;
                if (wkEv > ev)
                {
                    ev = wkEv;
                    reasonTag = $"挂虚弱约省{saved}血";
                }
            }

            // D) Finisher damage potion EV
            if (!alreadyFullLethal && p.Damage > 0 && snap.Enemies.Count > 0)
            {
                int potDmg = p.Damage * barkMult;
                int totalPotDmg = p.IsAoE ? potDmg * snap.Enemies.Count : potDmg;
                if (!hasAdaptableEnemy && remainingEnemyHpGap > 0 && totalPotDmg >= remainingEnemyHpGap)
                {
                    double lethalEv = bestHpLost + Math.Min(18.0, Math.Max(6.0, estimatedRemainingTurns * 5.0)) + orniBonus;
                    if (lethalEv > ev)
                    {
                        ev = lethalEv;
                        reasonTag = $"补{potDmg}伤直接全清斩杀";
                    }
                }
                else
                {
                    EnemyCombatSnapshot? killable = snap.Enemies
                        .Where(e => e.Hp > 0 && e.Hp + e.Block <= potDmg && e.TotalRawAttackDamage > 0)
                        .OrderByDescending(e => e.TotalRawAttackDamage)
                        .FirstOrDefault();
                    if (killable != null)
                    {
                        bool isAdaptable = EnemyTacticsClassifier.Classify(killable).Has(EnemyTraitFlags.MultiPhaseAdaptable);
                        if (!isAdaptable)
                        {
                            double killEv = Math.Min(bestHpLost, killable.TotalRawAttackDamage) + 6.0 + orniBonus;
                            if (killEv > ev)
                            {
                                ev = killEv;
                                reasonTag = $"直接收掉{killable.Name}免受其攻击";
                            }
                        }
                        else if (bestHpLost >= 15 && killable.TotalRawAttackDamage >= 15)
                        {
                            double phaseEv = Math.Min(bestHpLost, killable.TotalRawAttackDamage) + orniBonus;
                            if (phaseEv > ev)
                            {
                                ev = phaseEv;
                                reasonTag = $"打进{killable.Name}转阶段免受重击";
                            }
                        }
                    }
                }

                // Act 2/3 Boss race EV (F48 Boss #1, F49 Boss #2, and Act 2 Boss for POTION_SHAPED_ROCK): don't hoard damage potions to death!
                bool isPotShapedRock = id.Contains("POTION_SHAPED_ROCK");
                if (snap.RoomTypeTag == "Boss" &&
                    (snap.ActIndex >= 2 || (snap.ActIndex == 1 && isPotShapedRock)) &&
                    !id.Contains("FOUL_POTION"))
                {
                    bool isHighHpRaceBoss = snap.EncounterId.Contains("AEONGLASS", StringComparison.OrdinalIgnoreCase) ||
                                            snap.EncounterId.Contains("QUEEN", StringComparison.OrdinalIgnoreCase) ||
                                            snap.EncounterId.Contains("TEST_SUBJECT", StringComparison.OrdinalIgnoreCase) ||
                                            totalEnemyHp >= 150 ||
                                            isPotShapedRock;
                    bool bossRaceTrigger = bestHpLost >= snap.PlayerHp ||
                                           snap.PlayerHp <= snap.PlayerMaxHp * 0.55 ||
                                           snap.RoundNumber >= 3;
                    if (isHighHpRaceBoss && bossRaceTrigger)
                    {
                        double raceMultTotal = isPotShapedRock ? 0.35 : 0.28;
                        double raceMultSingle = isPotShapedRock ? 0.50 : 0.45;
                        double raceEv = Math.Max(totalPotDmg * raceMultTotal, potDmg * raceMultSingle) + orniBonus;
                        if (bestHpLost >= snap.PlayerHp && totalEnemyHp > 0 && totalPotDmg >= totalEnemyHp * 0.35)
                        {
                            raceEv = Math.Max(raceEv, 24.0 + orniBonus);
                        }
                        if (raceEv > ev)
                        {
                            ev = raceEv;
                            reasonTag = $"Boss竞速补{potDmg}伤压缩回合";
                        }
                    }
                }
            }

            // D.5) Poison Potion EV (accounts for SneckoSkull +1, Accelerant multi-trigger, skips Artifact!)
            if (!alreadyFullLethal && p.Poison > 0 && snap.Enemies.Count > 0)
            {
                int poisonAdded = p.Poison * barkMult + (hasSneckoSkull ? 1 : 0);
                int accel = Math.Max(0, snap.PlayerPowers.Accelerant);
                var validPoisonTargets = snap.Enemies
                    .Where(e => e.Hp > 0 && e.Artifact == 0 && !CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison, accel))
                    .ToList();
                if (validPoisonTargets.Count > 0)
                {
                    EnemyCombatSnapshot? lethalPoisonKill = validPoisonTargets
                        .Where(e => CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison + poisonAdded, accel) && e.TotalRawAttackDamage > 0)
                        .OrderByDescending(e => e.TotalRawAttackDamage)
                        .FirstOrDefault();
                    if (lethalPoisonKill != null)
                    {
                        double killEv = Math.Min(bestHpLost, lethalPoisonKill.TotalRawAttackDamage) + 6.0 + orniBonus;
                        if (killEv > ev)
                        {
                            ev = killEv;
                            reasonTag = $"毒药+{poisonAdded}直接毒死{lethalPoisonKill.Name}免伤";
                        }
                    }

                    double horizonTurns = Math.Min(5.0, Math.Max(1.0, estimatedRemainingTurns));
                    double dotEv = poisonAdded * horizonTurns * 0.65 * (1.0 + 0.45 * accel) + orniBonus;
                    if (snap.RoomTypeTag is "Boss" or "Elite" || bestHpLost >= 10 || beltFull)
                    {
                        if (dotEv > ev)
                        {
                            ev = dotEv;
                            reasonTag = $"毒药+{poisonAdded}层(触媒{accel})长战总毒伤EV";
                        }
                    }
                }
            }

            // D.6) Cunning Potion EV (creates upgraded 6-dmg Shivs in hand, respects hand cap & Accuracy/Strength/FanOfKnives)
            if (!alreadyFullLethal && p.GeneratesUpgradedShivs > 0 && snap.Enemies.Count > 0)
            {
                int handRoom = Math.Max(0, 10 - snap.Hand.Count);
                int shivsCreated = Math.Min(handRoom, p.GeneratesUpgradedShivs * barkMult);
                if (shivsCreated > 0)
                {
                    int perShivBase = 6 + Math.Max(0, snap.PlayerPowers.Accuracy) + snap.PlayerPowers.Strength;
                    int phantomBonus = !snap.PlayerPowers.PhantomBladesUsedThisTurn ? Math.Max(0, snap.PlayerPowers.PhantomBlades) : 0;
                    int aliveEnemiesCount = Math.Max(1, snap.Enemies.Count(e => e.Hp > 0));
                    int singleTargetTotal = shivsCreated * perShivBase + phantomBonus;
                    int totalShivDmg = snap.PlayerPowers.HasFanOfKnives ? singleTargetTotal * aliveEnemiesCount : singleTargetTotal;

                    if (!hasAdaptableEnemy && remainingEnemyHpGap > 0 && totalShivDmg >= remainingEnemyHpGap)
                    {
                        double lethalEv = bestHpLost + Math.Min(18.0, Math.Max(8.0, estimatedRemainingTurns * 5.0)) + orniBonus;
                        if (lethalEv > ev)
                        {
                            ev = lethalEv;
                            reasonTag = $"诡计药水造{shivsCreated}把小刀+({totalShivDmg}伤)直接斩杀";
                        }
                    }
                    else if (snap.RoomTypeTag is "Boss" or "Elite" || bestHpLost >= 10 || beltFull)
                    {
                        double burstEv = totalShivDmg * (snap.RoomTypeTag == "Boss" ? 0.65 : 0.55) + orniBonus;
                        if (burstEv > ev)
                        {
                            ev = burstEv;
                            reasonTag = $"诡计药水造{shivsCreated}把小刀+爆发{totalShivDmg}伤";
                        }
                    }
                }
            }

            // E) Scaling / Tempo potions in multi-turn / high-stakes fights
            // E.0) Thorns Potion (Liquid Bronze) — huge counter against high multi-hit enemies (e.g. Entomancer 3x7)!
            if (p.Thorns > 0 && !alreadyFullLethal && snap.Enemies.Count > 0)
            {
                int thornsStacks = p.Thorns * barkMult;
                int immediateThornsDmg = thornsStacks * incomingHitsThisTurn;
                double thornsEv;
                string thornsReason;
                if (incomingHitsThisTurn >= 4)
                {
                    thornsEv = immediateThornsDmg * 1.45 +
                               thornsStacks * Math.Min(3.5, Math.Max(1.0, estimatedRemainingTurns - 1.0)) * (incomingHitsThisTurn * 0.55) +
                               8.0 + orniBonus;
                    thornsReason = $"反伤{thornsStacks}×{incomingHitsThisTurn}段={immediateThornsDmg}伤(克制高频多段)";
                }
                else if (incomingHitsThisTurn >= 2)
                {
                    thornsEv = immediateThornsDmg * 1.15 +
                               thornsStacks * Math.Min(4.0, estimatedRemainingTurns) * 1.8 + orniBonus;
                    thornsReason = $"反伤{thornsStacks}×{incomingHitsThisTurn}段={immediateThornsDmg}伤+持续反伤";
                }
                else
                {
                    thornsEv = thornsStacks * Math.Min(2.0, estimatedRemainingTurns) * 0.70 + orniBonus;
                    thornsReason = $"反伤{thornsStacks}(敌方段数少)";
                }

                if (thornsEv > ev)
                {
                    ev = thornsEv;
                    reasonTag = thornsReason;
                }
            }

            // E.1) Plating Potion (Heart of Iron) — Frail-immune end-of-turn Block every turn!
            int effPlating = p.Plating > 0 ? p.Plating : (id.Contains("HEART_OF_IRON") ? 7 : 0);
            if (effPlating > 0 && !alreadyFullLethal && snap.RoundNumber <= 3)
            {
                int plating = effPlating * barkMult;
                double effectiveTurns = Math.Min(6.0, Math.Max(1.5, estimatedRemainingTurns));
                double frailMult = snap.PlayerPowers.Frail > 0 ? 1.25 : 1.0;
                double platingEv = 0.0;
                if (snap.RoomTypeTag == "Boss")
                {
                    platingEv = plating * effectiveTurns * 0.85 * frailMult +
                                (bestHpLost > 0 ? Math.Min(bestHpLost, plating) * 0.45 : 0.0) + orniBonus;
                }
                else if (snap.RoomTypeTag == "Elite")
                {
                    platingEv = plating * Math.Min(4.5, effectiveTurns) * 0.75 * frailMult +
                                (bestHpLost > 0 ? Math.Min(bestHpLost, plating) * 0.45 : 0.0) + orniBonus;
                }
                else if (netVulnerableHpLoss >= 12 || bestHpLost >= 18)
                {
                    platingEv = Math.Min(bestHpLost, plating) +
                                plating * Math.Min(3.0, Math.Max(0.0, effectiveTurns - 1.0)) * 0.55 + orniBonus;
                }

                if (platingEv > ev)
                {
                    ev = platingEv;
                    reasonTag = snap.PlayerPowers.Frail > 0
                        ? $"覆甲+{plating}(无视脆弱吃满长战)"
                        : $"覆甲+{plating}持续每回合防战损";
                }
            }

            // E.2) Regen Potion — cumulative decaying heal (r + (r-1) + ... over remaining turns)
            int effRegen = p.Regen > 0 ? p.Regen : (id.Contains("REGEN_POTION") ? 5 : 0);
            if (effRegen > 0 && !alreadyFullLethal)
            {
                int r = effRegen * barkMult;
                int ticks = Math.Min(r, (int)Math.Ceiling(Math.Max(1.0, estimatedRemainingTurns)));
                int rawHeal = ticks * (2 * r - ticks + 1) / 2;
                int missingHp = Math.Max(0, snap.PlayerMaxHp - snap.PlayerHp);
                int effectiveHeal = Math.Min(rawHeal, missingHp + Math.Min(bestHpLost, 15) + (snap.RoomTypeTag is "Boss" or "Elite" ? 10 : 0));
                if (snap.RoomTypeTag == "Monster" && snap.PlayerHp + snap.PostCombatHeal >= snap.PlayerMaxHp - 4)
                {
                    effectiveHeal = Math.Max(0, effectiveHeal - snap.PostCombatHeal);
                }
                if (effectiveHeal >= 8)
                {
                    double regenEv = effectiveHeal * 1.05 + orniBonus;
                    if (regenEv > ev)
                    {
                        ev = regenEv;
                        reasonTag = $"再生{r}预计回复约{effectiveHeal}血";
                    }
                }
            }

            // E.3) Ritual Potion (Mazaleth's Gift) — permanent +Ritual Strength every turn
            int effRitual = p.Ritual > 0 ? p.Ritual : (id.Contains("MAZALETHS_GIFT") ? 1 : 0);
            if (effRitual > 0 && !alreadyFullLethal && snap.RoundNumber <= 2)
            {
                double t = Math.Min(6.0, Math.Max(1.0, estimatedRemainingTurns));
                double avgStr = effRitual * barkMult * (t * (t - 1.0) / 2.0);
                double ritualEv = avgStr * 2.2 + orniBonus;
                if (ritualEv > ev)
                {
                    ev = ritualEv;
                    reasonTag = $"仪式+{effRitual * barkMult}每回合持续叠力量";
                }
            }

            // E.4) Clarity Potion — immediate Draw + 1 extra draw per turn for Clarity turns
            int effClarity = p.Clarity > 0 ? p.Clarity : (id.Contains("CLARITY") ? 3 : 0);
            if (effClarity > 0 && !alreadyFullLethal && snap.RoundNumber <= 3 &&
                (snap.RoomTypeTag is "Boss" or "Elite" || netVulnerableHpLoss >= 10))
            {
                int immediateDraw = Math.Max(1, p.Draw);
                double futureExtraDraws = Math.Min(effClarity, Math.Max(1.0, estimatedRemainingTurns - 1.0));
                double clarityEv = (immediateDraw * 4.0 + futureExtraDraws * 4.2) * barkMult +
                                   (snap.RoomTypeTag == "Boss" ? 4.0 : 0.0) + orniBonus;
                if (clarityEv > ev)
                {
                    ev = clarityEv;
                    reasonTag = $"明晰抽{immediateDraw}+后续{effClarity}回合每轮多抽1";
                }
            }

            // E.5) Blessing of the Forge — upgrade entire hand in Boss/Elite (relaxed to R<=5 & >=2 cards on Boss)
            if (!alreadyFullLethal && id.Contains("BLESSING_OF_THE_FORGE") && snap.RoomTypeTag is "Boss" or "Elite")
            {
                bool roundOk = snap.RoomTypeTag == "Boss" ? snap.RoundNumber <= 5 : snap.RoundNumber <= 3;
                int unupgradedCount = snap.Hand.Count(c =>
                    !c.IsUpgraded && c.IsPlayable &&
                    c.Category is CardCategory.Attack or CardCategory.Skill or CardCategory.Power);
                int minForgeCards = (snap.RoomTypeTag == "Boss" || effProfile.AllowAggressiveEarlyForge) ? 2 : 3;
                if (roundOk && unupgradedCount >= minForgeCards)
                {
                    int coreUnupgraded = snap.Hand.Count(c =>
                        !c.IsUpgraded && c.IsPlayable &&
                        (c.Category == CardCategory.Power || c.BaseDamage >= 10 || c.EffectiveBlock >= 8 || c.UpgradeCostDelta < 0));
                    double forgeEv = unupgradedCount * 4.2 + coreUnupgraded * 2.5 + (snap.RoomTypeTag == "Boss" ? 5.0 : 0.0) + orniBonus;
                    if (forgeEv > ev)
                    {
                        ev = forgeEv;
                        reasonTag = $"当轮升级手牌{unupgradedCount}张(含{coreUnupgraded}张核心)抢节奏";
                    }
                }
            }

            // E.6) Powdered Demise — high DoT/turn in multi-turn Boss/Elite fights
            if (!alreadyFullLethal && id.Contains("POWDERED_DEMISE") &&
                snap.RoundNumber <= 3 && snap.RoomTypeTag is "Boss" or "Elite")
            {
                double demiseEv = 9.0 * barkMult * Math.Min(4.5, estimatedRemainingTurns) * 0.65 + orniBonus;
                if (demiseEv > ev)
                {
                    ev = demiseEv;
                    reasonTag = $"施加消亡持续每回合造成{9 * barkMult}伤";
                }
            }

            // E.7) Cosmic Concoction — 3 upgraded colorless cards to hand
            if (!alreadyFullLethal && id.Contains("COSMIC_CONCOCTION") &&
                (snap.RoomTypeTag is "Boss" or "Elite" || netVulnerableHpLoss >= 12))
            {
                double cosmicEv = (snap.RoomTypeTag == "Boss" ? 22.0 : 17.0) + orniBonus;
                if (cosmicEv > ev)
                {
                    ev = cosmicEv;
                    reasonTag = "生成3张已升级无色牌打开上限";
                }
            }

            // E.7b) Orobic Acid — 1 Attack + 1 Skill + 1 Power all costing 0 this turn!
            if (!alreadyFullLethal && id.Contains("OROBIC_ACID"))
            {
                if (snap.RoomTypeTag == "Boss" && 30.0 + orniBonus > ev)
                {
                    ev = 30.0 + orniBonus;
                    reasonTag = "白嫖0费攻/技/能各1张打穿Boss";
                }
                else if (snap.RoomTypeTag == "Elite" && 24.0 + orniBonus > ev)
                {
                    ev = 24.0 + orniBonus;
                    reasonTag = "白嫖0费攻/技/能各1张强破精英";
                }
                else if (netVulnerableHpLoss >= 14 && 18.0 + orniBonus > ev)
                {
                    ev = 18.0 + orniBonus;
                    reasonTag = "白嫖0费攻/技/能各1张化解高压";
                }
            }

            // E.7c) Soldiers Stew — +1 Replay to all Strike cards in combat
            if (!alreadyFullLethal && id.Contains("SOLDIERS_STEW") &&
                snap.RoundNumber <= 2 && snap.RoomTypeTag is "Boss" or "Elite")
            {
                int strikeCount = snap.Hand.Concat(snap.DrawPile).Concat(snap.DiscardPile)
                    .Count(c => c.Id.Contains("STRIKE", StringComparison.OrdinalIgnoreCase));
                if (strikeCount >= 2)
                {
                    double stewEv = Math.Min(30.0, strikeCount * 4.5 * Math.Min(4.0, estimatedRemainingTurns) * 0.45) +
                                    (snap.RoomTypeTag == "Boss" ? 4.0 : 0.0) + orniBonus;
                    if (stewEv > ev)
                    {
                        ev = stewEv;
                        reasonTag = $"全体{strikeCount}张打击牌本场重放+1";
                    }
                }
            }

            // E.8) Temporary 1-turn Buff Potions (SPEED_POTION, FLEX_POTION) & GIGANTIFICATION_POTION
            // NEVER treat 1-turn temporary Strength/Dexterity as multi-turn permanent scaling!
            bool speedDrawCanFindBlock = isTempDex && p.Dexterity > 0 &&
                snap.RoomTypeTag is "Boss" or "Elite" && bestHpLost >= 10 &&
                snap.Hand.Any(c => c.IsPlayable && c.DrawAmount > 0 && !snap.PlayerPowers.NoDraw && (c.CostsX || c.Cost <= snap.Energy)) &&
                snap.DrawPile.Any(c => c.EffectiveBlock > 0 || c.Roles.HasFlag(CardRoles.Block));
            if (isTempDex && p.Dexterity > 0 && bestHpLost > 0 && (affordableBlockPlays > 0 || speedDrawCanFindBlock))
            {
                int effectiveTempDexBlk = affordableBlockPlays > 0
                    ? tempDexExtraBlk
                    : Math.Max(tempDexExtraBlk, p.Dexterity * barkMult);
                int rawSaved = Math.Min(bestHpLost, effectiveTempDexBlk);
                int minSpeedSave = (snap.RoomTypeTag is "Boss" or "Elite" && bestHpLost >= 10) ? 4 : 6;
                if (rawSaved >= minSpeedSave)
                {
                    int effSaved = snap.RoomTypeTag == "Monster"
                        ? Math.Max(0, rawSaved - Math.Min(rawSaved, snap.PostCombatHeal / 2))
                        : rawSaved;
                    double speedBossBonus = (snap.RoomTypeTag is "Boss" or "Elite" && bestHpLost >= 10) ? 2.5 : 0.0;
                    double speedEv = effSaved + speedBossBonus + orniBonus;
                    if (effSaved > 0 && speedEv > ev)
                    {
                        ev = speedEv;
                        reasonTag = affordableBlockPlays > 0
                            ? $"当轮+{p.Dexterity * barkMult}临时敏×{affordableBlockPlays}防牌约省{rawSaved}血"
                            : $"当轮+{p.Dexterity * barkMult}临时敏(过牌找防)约省{rawSaved}血";
                    }
                }
            }

            if (isTempStrength && p.Strength > 0 && !alreadyFullLethal)
            {
                int affordableAttackHits = 0;
                int budget = Math.Max(0, snap.Energy);
                foreach (CardSnapshot c in snap.Hand
                    .Where(c => c.IsPlayable && c.Category == CardCategory.Attack && c.BaseDamage > 0)
                    .OrderByDescending(c => Math.Max(1, c.Hits) / Math.Max(0.5, Math.Max(0, c.Cost))))
                {
                    int cCost = Math.Max(0, c.Cost);
                    if (c.CostsX)
                    {
                        if (budget > 0) { affordableAttackHits += Math.Max(1, budget); budget = 0; }
                        continue;
                    }
                    if (cCost <= budget)
                    {
                        affordableAttackHits += Math.Max(1, c.Hits);
                        budget -= cCost;
                    }
                }
                if (affordableAttackHits > 0)
                {
                    int extraDmg = affordableAttackHits * p.Strength * barkMult;
                    if (!hasAdaptableEnemy && remainingEnemyHpGap > 0 && extraDmg >= remainingEnemyHpGap)
                    {
                        double lethalEv = bestHpLost + Math.Min(18.0, Math.Max(6.0, estimatedRemainingTurns * 5.0)) + orniBonus;
                        if (lethalEv > ev)
                        {
                            ev = lethalEv;
                            reasonTag = $"当轮+{p.Strength * barkMult}临时力×{affordableAttackHits}段直接斩杀";
                        }
                    }
                    else if (affordableAttackHits >= 2 && (snap.RoomTypeTag is "Boss" or "Elite" || netVulnerableHpLoss >= 10))
                    {
                        double flexEv = extraDmg * 0.45 + orniBonus;
                        if (flexEv > ev)
                        {
                            ev = flexEv;
                            reasonTag = $"当轮+{p.Strength * barkMult}临时力×{affordableAttackHits}段爆发+{extraDmg}伤";
                        }
                    }
                }
            }

            if (!alreadyFullLethal && id.Contains("GIGANTIFICATION"))
            {
                int maxPlayableAttackDmg = snap.Hand
                    .Where(c => c.IsPlayable && c.Category == CardCategory.Attack && c.Cost <= snap.Energy && c.BaseDamage > 0)
                    .Select(c => c.BaseDamage * Math.Max(1, c.Hits))
                    .DefaultIfEmpty(0)
                    .Max();
                if (maxPlayableAttackDmg > 0)
                {
                    int bonusDmg = maxPlayableAttackDmg * 2 * barkMult;
                    if (!hasAdaptableEnemy && remainingEnemyHpGap > 0 && bonusDmg >= remainingEnemyHpGap)
                    {
                        double lethalEv = bestHpLost + Math.Min(20.0, Math.Max(8.0, estimatedRemainingTurns * 5.0)) + orniBonus;
                        if (lethalEv > ev)
                        {
                            ev = lethalEv;
                            reasonTag = $"超巨化三倍重击+{bonusDmg}伤直接斩杀";
                        }
                    }
                    else if (maxPlayableAttackDmg >= 12 && (snap.RoomTypeTag is "Boss" or "Elite" || netVulnerableHpLoss >= 10))
                    {
                        double gigEv = bonusDmg * 0.50 + orniBonus;
                        if (gigEv > ev)
                        {
                            ev = gigEv;
                            reasonTag = $"超巨化三倍爆发+{bonusDmg}伤";
                        }
                    }
                }
            }

            if (snap.RoundNumber <= 2 && !alreadyFullLethal)
            {
                int permStr = isTempStrength ? 0 : p.Strength;
                int permDex = isTempDex ? 0 : p.Dexterity;

                // Combined Str+Dex (e.g. Fysh Oil) — sum instead of taking max!
                if (permStr > 0 && permDex > 0)
                {
                    double combinedStatEv =
                        permStr * barkMult * Math.Min(5.0, estimatedRemainingTurns) * 2.1 +
                        permDex * barkMult * Math.Min(5.0, estimatedRemainingTurns) * 2.3;
                    if (combinedStatEv + orniBonus > ev)
                    {
                        ev = combinedStatEv + orniBonus;
                        reasonTag = $"+{permStr * barkMult}力+{permDex * barkMult}敏吃满长战";
                    }
                }
                else
                {
                    if (permStr > 0)
                    {
                        double scaleEv = permStr * barkMult * Math.Min(5.0, estimatedRemainingTurns) * 2.1;
                        if (scaleEv + orniBonus > ev)
                        {
                            ev = scaleEv + orniBonus;
                            reasonTag = $"+{permStr * barkMult}力吃满长战";
                        }
                    }
                    if (permDex > 0)
                    {
                        double scaleEv = permDex * barkMult * Math.Min(5.0, estimatedRemainingTurns) * 2.3;
                        if (scaleEv + orniBonus > ev)
                        {
                            ev = scaleEv + orniBonus;
                            reasonTag = $"+{permDex * barkMult}敏吃满长战";
                        }
                    }
                }

                // Combined Energy+Draw (e.g. Cure All) — sum instead of taking max!
                if (p.Energy > 0 && p.Draw > 0 && (netVulnerableHpLoss >= 8 || snap.RoomTypeTag is "Elite" or "Boss"))
                {
                    double comboTempoEv = p.Energy * barkMult * 5.5 + p.Draw * barkMult * 3.8 +
                                          (netVulnerableHpLoss >= 8 ? 4.0 : 0.0);
                    if (comboTempoEv + orniBonus > ev)
                    {
                        ev = comboTempoEv + orniBonus;
                        reasonTag = $"+{p.Energy * barkMult}费+抽{p.Draw * barkMult}强抢节奏";
                    }
                }
                else
                {
                    if (p.Energy > 0 && (netVulnerableHpLoss >= 8 || snap.RoomTypeTag is "Elite" or "Boss"))
                    {
                        double scaleEv = p.Energy * barkMult * 5.5 + (netVulnerableHpLoss >= 8 ? 4.0 : 0.0);
                        if (scaleEv + orniBonus > ev)
                        {
                            ev = scaleEv + orniBonus;
                            reasonTag = $"+{p.Energy * barkMult}费抢节奏";
                        }
                    }
                    if (p.Draw > 0 && (netVulnerableHpLoss >= 8 || snap.RoomTypeTag is "Elite" or "Boss"))
                    {
                        double scaleEv = p.Draw * barkMult * 3.8 + (netVulnerableHpLoss >= 8 ? 3.0 : 0.0);
                        if (scaleEv + orniBonus > ev)
                        {
                            ev = scaleEv + orniBonus;
                            reasonTag = $"抽{p.Draw * barkMult}找解牌";
                        }
                    }
                }
            }

            // F) Fortifier (三倍当前格挡 = +2 * PlayerBlock * barkMult) — lowered threshold on Boss / low HP / EarlyPotionTempo
            if (isFortifier && fortifierAddedBlk > 0 && bestHpLost > 0)
            {
                int rawSaved = Math.Min(bestHpLost, fortifierAddedBlk);
                int effectiveSaved = snap.RoomTypeTag == "Monster"
                    ? Math.Max(0, rawSaved - Math.Min(rawSaved, snap.PostCombatHeal))
                    : rawSaved;
                double hpRatioNow = snap.PlayerMaxHp > 0 ? (double)snap.PlayerHp / snap.PlayerMaxHp : 1.0;
                int minFortSave = snap.RoomTypeTag == "Boss"
                    ? ((hpRatioNow < 0.45 || effProfile.FortifierMinSavedBoss <= 6) ? 6 : effProfile.FortifierMinSavedBoss)
                    : 12;
                if (effectiveSaved >= minFortSave || (snap.PlayerPowers.RetainsBlock && fortifierAddedBlk >= 20))
                {
                    double fortEv = effectiveSaved + (snap.PlayerPowers.RetainsBlock ? fortifierAddedBlk * 0.45 : 0.0) + orniBonus;
                    if (fortEv > ev)
                    {
                        ev = fortEv;
                        reasonTag = $"三倍护甲+{fortifierAddedBlk}甲省{rawSaved}血";
                    }
                }
            }

            // G) Vulnerable Potion / Fear Potion — reserve for Elites/Bosses or heavy damage turns, skip Artifact!
            if (!alreadyFullLethal && p.Vulnerable > 0 &&
                (snap.RoomTypeTag is "Boss" or "Elite" || netVulnerableHpLoss >= 10) &&
                snap.Enemies.Any(e => e.Hp > 0 && e.Vulnerable == 0 && e.Artifact == 0))
            {
                double vulnTurns = Math.Min(p.Vulnerable * barkMult, Math.Max(1.0, estimatedRemainingTurns));
                double perTurnAmp = snap.RoomTypeTag == "Boss" ? 4.5 : (snap.RoomTypeTag == "Elite" ? 3.2 : 1.5);
                double vulnEv = Math.Min(12.0, Math.Max(0, bestDmgDealt) * 0.30) + vulnTurns * perTurnAmp + orniBonus;
                if (vulnEv > ev)
                {
                    ev = vulnEv;
                    reasonTag = $"挂{p.Vulnerable * barkMult}层易伤放大后续爆发";
                }
            }

            // H) Card-Generation Potions (Attack / Skill / Power / Colorless — 0-cost this turn!)
            if (!alreadyFullLethal)
            {
                bool isBoss = snap.RoomTypeTag == "Boss";
                bool isElite = snap.RoomTypeTag == "Elite";
                string? genKey = id.Contains("POWER_POTION") ? "POWER_POTION"
                    : id.Contains("SKILL_POTION") ? "SKILL_POTION"
                    : id.Contains("ATTACK_POTION") ? "ATTACK_POTION"
                    : id.Contains("COLORLESS_POTION") ? "COLORLESS_POTION"
                    : null;

                if (genKey != null &&
                    snap.ClairvoyantMode &&
                    snap.ClairvoyantPotionGeneratedCards != null &&
                    snap.ClairvoyantPotionGeneratedCards.TryGetValue(genKey, out IReadOnlyList<CardSnapshot>? genCards) &&
                    genCards.Count > 0)
                {
                    CardSnapshot? bestGenCard = null;
                    double bestGenCardEv = -1.0;
                    foreach (CardSnapshot gc in genCards)
                    {
                        double cEv = EvaluateClairvoyantGeneratedCardEv(
                            gc, snap, bestHpLost, remainingEnemyHpGap, hasAdaptableEnemy, estimatedRemainingTurns);
                        if (cEv > bestGenCardEv)
                        {
                            bestGenCardEv = cEv;
                            bestGenCard = gc;
                        }
                    }
                    if (bestGenCard != null && bestGenCardEv + orniBonus > ev)
                    {
                        ev = bestGenCardEv + orniBonus;
                        reasonTag = $"辉眼预读0费【{bestGenCard.Title}】(EV {bestGenCardEv:F0})";
                    }
                }
                else if (id.Contains("POWER_POTION") && snap.RoundNumber <= 3 && estimatedRemainingTurns >= 2.5)
                {
                    if (isBoss)
                    {
                        double genEv = 14.0 + Math.Min(5.0, estimatedRemainingTurns) * 3.0 * barkMult + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费能力牌吃满Boss长战"; }
                    }
                    else if (isElite && (snap.ActIndex >= 1 || netVulnerableHpLoss >= 8))
                    {
                        double genEv = 10.0 + Math.Min(4.0, estimatedRemainingTurns) * 2.5 * barkMult + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费能力牌吃满精英战"; }
                    }
                }
                else if (id.Contains("SKILL_POTION"))
                {
                    if (isBoss)
                    {
                        double genEv = 14.0 + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费技能牌找防/过牌"; }
                    }
                    else if (isElite && (netVulnerableHpLoss >= 6 || snap.ActIndex >= 2 || beltFull))
                    {
                        double genEv = (bestHpLost > 0 ? Math.Min(14.0, bestHpLost * 0.55 + 5.0) : 9.0) + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费技能牌找防/过牌"; }
                    }
                    else if (netVulnerableHpLoss >= 10)
                    {
                        double genEv = netVulnerableHpLoss * 0.65 + 4.0 + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费技能牌减战损"; }
                    }
                }
                else if (id.Contains("ATTACK_POTION"))
                {
                    if (isBoss)
                    {
                        double genEv = 13.0 + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费攻击牌提速抢伤害"; }
                    }
                    else if (isElite && (netVulnerableHpLoss >= 6 || snap.ActIndex >= 2 || beltFull))
                    {
                        double genEv = (bestHpLost > 0 ? Math.Min(14.0, bestHpLost * 0.55 + 5.0) : 9.0) + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费攻击牌提速抢伤害"; }
                    }
                    else if (netVulnerableHpLoss >= 10)
                    {
                        double genEv = netVulnerableHpLoss * 0.65 + 4.0 + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费攻击牌提速抢斩"; }
                    }
                }
                else if (id.Contains("COLORLESS_POTION"))
                {
                    if (isBoss)
                    {
                        double genEv = 15.0 + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费无色高上限牌"; }
                    }
                    else if (isElite && (netVulnerableHpLoss >= 6 || snap.ActIndex >= 2 || beltFull))
                    {
                        double genEv = (bestHpLost > 0 ? Math.Min(14.0, bestHpLost * 0.55 + 5.0) : 9.0) + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费无色高上限牌"; }
                    }
                    else if (netVulnerableHpLoss >= 10)
                    {
                        double genEv = netVulnerableHpLoss * 0.65 + 4.0 + orniBonus;
                        if (genEv > ev) { ev = genEv; reasonTag = "白嫖0费无色牌救急"; }
                    }
                }
            }

            bool highLeverageEligible = snap.RoomTypeTag == "Boss" ||
                                        (snap.RoomTypeTag == "Elite" && (netVulnerableHpLoss >= 8 || snap.ActIndex >= 2)) ||
                                        (snap.RoomTypeTag == "Monster" && netVulnerableHpLoss >= 16);

            // I) Distilled Chaos (auto-play top 3 cards from draw pile)
            if (!alreadyFullLethal && highLeverageEligible && id.Contains("DISTILLED_CHAOS") &&
                (snap.DrawPile.Count + snap.DiscardPile.Count) >= 3)
            {
                double chaosEv = (snap.RoomTypeTag == "Boss" ? 22.0 : 18.0) +
                                 (snap.RoundNumber <= 2 ? 4.0 : 0.0) + orniBonus;
                if (chaosEv > ev)
                {
                    ev = chaosEv;
                    reasonTag = "免费自动打出牌库顶3张抢爆发节奏";
                }
            }

            // J) Duplicator / Duplication (play next high-value card twice)
            if (!alreadyFullLethal && highLeverageEligible &&
                (id.Contains("DUPLICATOR") || id.Contains("DUPLICATION") || id.Contains("DUP_POTION")))
            {
                bool hasHighValuePlayable = snap.Hand.Any(c =>
                    c.IsPlayable && !c.CostsX && c.Cost <= snap.Energy &&
                    (c.Category == CardCategory.Power || c.Cost >= 2 || c.BaseDamage >= 12 || c.EffectiveBlock >= 12 ||
                     c.Id.Equals("OFFERING", StringComparison.OrdinalIgnoreCase)));
                if (hasHighValuePlayable)
                {
                    bool hasPowerInHand = snap.Hand.Any(c => c.IsPlayable && !c.CostsX && c.Cost <= snap.Energy && c.Category == CardCategory.Power);
                    double dupEv = 18.0 + (hasPowerInHand ? 10.0 : 5.0) + (snap.RoomTypeTag == "Boss" ? 6.0 : 0.0) + orniBonus;
                    if (dupEv > ev)
                    {
                        ev = dupEv;
                        reasonTag = "双倍打出手中高价值核心牌";
                    }
                }
            }

            // K) Liquid Memories (fetch 1 card from Discard at 0-cost)
            if (!alreadyFullLethal && highLeverageEligible && id.Contains("LIQUID_MEMORIES") && snap.DiscardPile.Count > 0)
            {
                bool hasHighImpact = snap.DiscardPile.Any(c =>
                    c.Cost >= 2 || c.Category == CardCategory.Power || c.EffectiveBlock >= 10 || c.BaseDamage >= 14 || c.DrawAmount >= 2);
                double memEv = (hasHighImpact ? 20.0 : 12.0) + (bestHpLost >= 10 ? 5.0 : 0.0) + orniBonus;
                if (memEv > ev)
                {
                    ev = memEv;
                    reasonTag = "0费捞回弃牌堆核心牌续节奏";
                }
            }

            // K.1) Gambler's Brew — mulligan dead/status/unaffordable/basic-strike hand cards on heavy turns
            if (!alreadyFullLethal && id.Contains("GAMBLERS_BREW") && badHandCards >= 2 &&
                (bestHpLost >= 14 || (snap.RoomTypeTag is "Boss" or "Elite" && bestHpLost >= 8) || (beltFull && bestHpLost >= 6)))
            {
                double brewEv = Math.Min(Math.Max(bestHpLost, 14), badHandCards * 6.5) + (beltFull ? 6.0 : 0.0) + orniBonus;
                if (brewEv > ev)
                {
                    ev = brewEv;
                    reasonTag = $"换掉{badHandCards}张废牌重抽找解";
                }
            }

            // K.2) Entropic Brew — fill all open slots (including the slot it vacates) in high-leverage fights
            if (id.Contains("ENTROPIC_BREW"))
            {
                int openSlots = Math.Max(0, maxSlots - snap.SafePotions.Count) + 1;
                if (openSlots >= 2 && (snap.RoomTypeTag is "Boss" or "Elite" || bestHpLost >= 15))
                {
                    double entEv = openSlots * 14.0 + orniBonus;
                    if (entEv > ev)
                    {
                        ev = entEv;
                        reasonTag = $"混沌填满{openSlots}格药水栏打开上限";
                    }
                }
            }

            // K.3) Snecko Oil — draw 5 & randomize costs when hand is bricked or high-cost deck faces Boss
            if (!alreadyFullLethal && id.Contains("SNECKO_OIL"))
            {
                int playableNormal = snap.Hand.Count(c =>
                    c.IsPlayable && c.Category is not (CardCategory.Status or CardCategory.Curse) &&
                    (c.CostsX || c.Cost <= snap.Energy));
                int highCostDeck = snap.Hand.Concat(snap.DrawPile).Concat(snap.DiscardPile)
                    .Count(c => !c.CostsX && c.Cost >= 2);
                if ((playableNormal <= 2 && bestHpLost >= 12) ||
                    (snap.RoomTypeTag == "Boss" && snap.RoundNumber <= 2 && highCostDeck >= 4) ||
                    (snap.RoomTypeTag == "Elite" && bestHpLost >= 14))
                {
                    double sneckoEv = 22.0 + (bestHpLost >= 15 ? 8.0 : 0.0) + orniBonus;
                    if (sneckoEv > ev)
                    {
                        ev = sneckoEv;
                        reasonTag = "异蛇之油抽5洗费打破卡手/降高费";
                    }
                }
            }

            // K.4) Radiant Tincture — immediate Energy + RadiancePower per-turn Energy
            int effRadiance = p.Radiance > 0 ? p.Radiance : (id.Contains("RADIANT_TINCTURE") ? 3 : 0);
            if (effRadiance > 0 && !alreadyFullLethal && snap.RoundNumber <= 3)
            {
                double radTurns = Math.Min(effRadiance, Math.Max(1.0, estimatedRemainingTurns - 1.0));
                double radEv = (Math.Max(1, p.Energy) + radTurns) * barkMult * 5.2 + orniBonus;
                if (radEv > ev)
                {
                    ev = radEv;
                    reasonTag = $"立即+{Math.Max(1, p.Energy) * barkMult}费+后续{effRadiance}轮光辉产费";
                }
            }

            // K.5) Stable Serum — retain hand for 2 turns when high-value cards are stranded by Energy
            if (!alreadyFullLethal && id.Contains("STABLE_SERUM") && snap.RoomTypeTag is "Boss" or "Elite")
            {
                var highValHand = snap.Hand
                    .Where(c => c.Category is not (CardCategory.Status or CardCategory.Curse) &&
                                (c.Cost >= 2 || c.Category == CardCategory.Power || c.EffectiveBlock >= 10 || c.BaseDamage >= 12))
                    .OrderBy(c => c.CostsX ? Math.Max(1, snap.Energy) : Math.Max(0, c.Cost))
                    .ToList();
                int budgetLeft = Math.Max(0, snap.Energy);
                int strandedHighVal = 0;
                foreach (CardSnapshot hc in highValHand)
                {
                    int cCost = hc.CostsX ? 1 : Math.Max(0, hc.Cost);
                    if (cCost <= budgetLeft) budgetLeft -= cCost;
                    else strandedHighVal++;
                }
                if (strandedHighVal >= 1 || (snap.Hand.Count >= 4 && snap.Energy == 0))
                {
                    double serumEv = (strandedHighVal >= 2 ? 19.0 : 14.0) + (snap.RoomTypeTag == "Boss" ? 4.0 : 0.0) + orniBonus;
                    if (serumEv > ev)
                    {
                        ev = serumEv;
                        reasonTag = $"保留{Math.Max(1, strandedHighVal)}张高价值滞留牌下轮打出";
                    }
                }
            }

            // K.6) Ashwater — exhaust junk/status/curse/basic cards from hand, synergistic with Feel No Pain / Dark Embrace
            if (!alreadyFullLethal && id.Contains("ASHWATER"))
            {
                int totalCombatDmgCards = snap.Hand.Concat(snap.DrawPile).Concat(snap.DiscardPile)
                    .Count(CardSelectionScorer.IsCombatDamageSource);
                bool allowBasicBurn = snap.RoomTypeTag is "Boss" or "Elite" || bestHpLost >= 10;
                int burnableJunk = 0;
                int remDmgBudget = totalCombatDmgCards;
                foreach (CardSnapshot hc in snap.Hand)
                {
                    if (hc.Category is CardCategory.Status or CardCategory.Curse || hc.Dynamics.HasFlag(CardDynamics.Unplayable))
                    {
                        burnableJunk++;
                    }
                    else if (allowBasicBurn && !hc.IsUpgraded)
                    {
                        if (hc.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase))
                        {
                            burnableJunk++;
                        }
                        else if (hc.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) && remDmgBudget > 1)
                        {
                            burnableJunk++;
                            remDmgBudget--;
                        }
                    }
                }

                int fnpAmt = snap.SafePlayerPowers
                    .Where(pw => EnemyTacticsClassifier.NormalizePowerId(pw.Id).Contains("FEEL_NO_PAIN"))
                    .Sum(pw => Math.Max(0, pw.Amount));
                int deAmt = Math.Max(
                    Math.Max(0, snap.PlayerPowers.DarkEmbrace),
                    snap.SafePlayerPowers.Where(pw => EnemyTacticsClassifier.NormalizePowerId(pw.Id).Contains("DARK_EMBRACE")).Sum(pw => Math.Max(0, pw.Amount)));

                if (burnableJunk >= 2 || (burnableJunk >= 1 && (fnpAmt > 0 || deAmt > 0)))
                {
                    double fnpBonus = fnpAmt > 0 ? Math.Min(bestHpLost > 0 ? bestHpLost + 4 : 12, burnableJunk * fnpAmt * 1.1) : 0.0;
                    double deBonus = deAmt > 0 ? burnableJunk * deAmt * 3.5 : 0.0;
                    double ashEv = burnableJunk * 5.2 + fnpBonus + deBonus + orniBonus;
                    if (ashEv > ev)
                    {
                        ev = ashEv;
                        reasonTag = $"灰水烧{burnableJunk}张废/基础牌{(fnpAmt > 0 ? "+无痛叠甲" : "")}{(deAmt > 0 ? "+黑拥抽牌" : "")}";
                    }
                }
            }

            // L) Act 3 Final Boss Anti-Hoarding Floor — STRICTLY non-reactive potions & final boss ONLY!
            // NEVER dump GAMBLERS_BREW with 0 bad cards or dump on A10 DoubleBoss #1!
            bool cannotUseNow = (isFortifier && snap.PlayerBlock <= 0) ||
                                (id.Contains("LIQUID_MEMORIES") && snap.DiscardPile.Count == 0) ||
                                (id.Contains("GAMBLERS_BREW") && badHandCards == 0);
            bool isReactiveDefensive =
                p.GrantsIntangibleOrBuffer || p.StrengthDown > 0 || p.DamageReductionPercent > 0 ||
                p.Block > 0 || p.Weak > 0 || p.Heal > 0 || isFortifier ||
                id.Contains("SHACKLING") || id.Contains("BEETLE_JUICE") || id.Contains("GHOST_IN_A_JAR") ||
                id.Contains("BLOCK_POTION") || id.Contains("WEAK_POTION") || id.Contains("SPEED_POTION") ||
                id.Contains("LUCKY_TONIC") || id.Contains("FOUL_POTION");
            if (!alreadyFullLethal && !cannotUseNow && !isReactiveDefensive &&
                snap.RoomTypeTag == "Boss" && snap.ActIndex >= 2 && snap.IsFinalAct3Boss &&
                snap.RoundNumber >= 2 && snap.RoundNumber <= 5 && ev <= orniBonus + 0.5)
            {
                ev = Math.Max(ev, threshold + 1.0);
                reasonTag = "Act 3 终局Boss战不再囤药";
            }

            // L2 Layer 2: 2-turn Clairvoyant lethal crisis — trigger defensive carryover or tempo/race potions BEFORE Turn 2 kills us!
            if (twoTurnLethalCrisis && !cannotUseNow)
            {
                bool isDefensiveCarryover =
                    p.BlockNextTurn > 0 || p.Plating > 0 || p.Regen > 0 || p.Heal > 0 ||
                    p.GrantsIntangibleOrBuffer ||
                    (p.Block > 0 && (snap.PlayerPowers.RetainsBlock || bestHpLost > 0));
                bool isTempoOrRace =
                    p.Energy > 0 || p.Draw > 0 || p.Strength > 0 || p.Dexterity > 0 ||
                    p.Vulnerable > 0 || p.Damage > 0 ||
                    id.Contains("DUPLICATION") || id.Contains("LIQUID_MEMORIES");
                if (isDefensiveCarryover)
                {
                    ev = Math.Max(ev, threshold + 18.0);
                    reasonTag = $"2回合必死危机(2T预计掉{bestTwoTurnHpLost})：提前交防/续航药保命";
                }
                else if (isTempoOrRace)
                {
                    ev = Math.Max(ev, Math.Max(ev + 14.0, threshold + 6.0));
                    reasonTag = $"2回合必死危机(2T预计掉{bestTwoTurnHpLost})：交节奏/输出药抢杀或改防线";
                }
            }

            // Guard Tier-S reactive defensive potions on Act 3 Boss Round 1-2 against cheap chip-damage dumps (e.g. Shackling for 7 HP)
            bool isBossOpeningChipGuard =
                snap.RoomTypeTag == "Boss" && snap.ActIndex >= 2 && snap.RoundNumber <= 2 &&
                bestHpLost < snap.PlayerHp &&
                (id.Contains("SHACKLING") || id.Contains("GHOST_IN_A_JAR") || id.Contains("BEETLE_JUICE"));
            double effectiveThreshold = isBossOpeningChipGuard ? Math.Max(threshold, 12.0) : threshold;
            if (isTempDex && snap.RoomTypeTag is "Boss" or "Elite" && bestHpLost >= 15)
            {
                effectiveThreshold *= 0.85;
            }
            if (effProfile.HoldPotionsEarlyActive && snap.RoundNumber <= 2 && bestHpLost < snap.PlayerHp && !twoTurnLethalCrisis)
            {
                effectiveThreshold = Math.Max(effectiveThreshold, GetBaseValue(tier) * effProfile.BossPotionThresholdMult);
            }

            bool shouldUse = ev >= effectiveThreshold && ev > orniBonus + 0.5;
            string reason = shouldUse
                ? $"建议交【{p.Title}】({reasonTag} | EV {ev:F0}>=阈值{effectiveThreshold:F0})"
                : $"保留【{p.Title}】(EV {ev:F0}<阈值{effectiveThreshold:F0})";

            results.Add(new PotionDecision(p, tier, Math.Round(ev, 1), Math.Round(effectiveThreshold, 1), shouldUse, reason));
        }

        return results
            .OrderByDescending(r => r.ShouldUse)
            .ThenByDescending(r => r.EstimatedHpSavedEv >= 100.0)
            .ThenBy(r => r.Tier)
            .ThenByDescending(r => r.EstimatedHpSavedEv - r.Threshold)
            .ToList();
    }

    private static double EvaluateClairvoyantGeneratedCardEv(
        CardSnapshot c,
        CombatSnapshot snap,
        int bestHpLost,
        int remainingEnemyHpGap,
        bool hasAdaptableEnemy,
        double estimatedRemainingTurns)
    {
        int aliveEnemies = Math.Max(1, snap.Enemies.Count(e => e.Hp > 0));
        int cDmg = c.BaseDamage > 0
            ? c.BaseDamage * Math.Max(1, c.Hits) * (c.TargetAllEnemies ? aliveEnemies : 1)
            : 0;
        if (!hasAdaptableEnemy && cDmg > 0 && remainingEnemyHpGap > 0 && cDmg >= remainingEnemyHpGap)
        {
            return bestHpLost + Math.Min(22.0, Math.Max(10.0, estimatedRemainingTurns * 5.0));
        }

        string cid = c.Id.ToUpperInvariant();
        double val = 2.0;
        if (c.EffectiveBlock > 0) val += Math.Min(Math.Max(bestHpLost, 10), c.EffectiveBlock) * 0.95;
        if (cDmg > 0) val += cDmg * 0.65;
        if (c.GainsIntangible > 0 || c.GainsBuffer > 0) val += Math.Max(16.0, bestHpLost * 0.85);
        if (cid is "OFFERING" or "IMPERVIOUS") val += 18.0;
        if (cid is "BARRICADE" or "DEMON_FORM" or "CORRUPTION" or "DARK_EMBRACE" or "FEEL_NO_PAIN" or "CRIMSON_MANTLE" or "PYRE" or "INFLAME" or "VICIOUS")
        {
            val += 18.0 + Math.Min(12.0, estimatedRemainingTurns * 2.5);
        }
        else if (c.Category == CardCategory.Power)
        {
            val += 8.0 + Math.Min(10.0, estimatedRemainingTurns * 2.0);
        }
        if (c.DrawAmount > 0 && !snap.PlayerPowers.NoDraw) val += c.DrawAmount * 3.5;
        if (c.GainsEnergy > 0) val += c.GainsEnergy * 5.0;
        if (c.AppliesWeak > 0 && bestHpLost > 0) val += Math.Min(bestHpLost, 10) * 0.7;
        if (c.AppliesStrengthDown > 0 && bestHpLost > 0) val += Math.Min(bestHpLost, c.AppliesStrengthDown * 3);
        if (c.AppliesVulnerable > 0 && snap.Enemies.Any(e => e.Hp > 0 && e.Artifact == 0 && e.Vulnerable == 0)) val += 6.0;
        return val;
    }

    private static bool IsMinionEnemy(EnemyCombatSnapshot e) =>
        e.IsMinion || e.SafePowers.Any(p => p.Id.Contains("MINION", StringComparison.OrdinalIgnoreCase));

    public static List<string> BuildSuggestions(
        CombatSnapshot snap,
        IReadOnlyList<TurnPlanOption> plans,
        DefenseOutcome baselineDefense,
        double estimatedRemainingTurns,
        CombatTacticalProfile? profile = null)
    {
        IReadOnlyList<PotionDecision> decisions = EvaluateAll(snap, plans, baselineDefense, estimatedRemainingTurns, profile);
        return decisions
            .Where(d => d.ShouldUse)
            .Take(2)
            .Select(d => d.Reason)
            .ToList();
    }
}
