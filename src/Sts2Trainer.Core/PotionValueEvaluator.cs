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
            // Act 3 Boss is the FINAL fight of a standard StS2 run — zero reason to hoard potions past death/victory!
            "Boss" => snap.ActIndex >= 2 ? 0.14 : 0.36,
            "Elite" => 0.68,
            _ => 1.15
        };

        int maxSlots = Math.Max(1, snap.MaxPotionSlots);
        bool beltFull = snap.SafePotions.Count >= maxSlots;
        double mSlot = beltFull ? 0.55 : 1.0;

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
                if (e.Hp <= 0 || CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison)) continue;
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
                if (e.Hp <= 0 || CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison)) continue;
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
            int totalRaw = snap.Enemies.Sum(e => e.Hp > 0 ? e.TotalRawAttackDamage : 0);
            return Math.Min(bestHpLost, (int)Math.Floor(totalRaw * (pct / 100.0)));
        }

        // Single-target damage reduction (e.g. Beetle Juice -30% on highest attacking enemy)
        int maxEnemyRaw = snap.Enemies
            .Where(e => e.Hp > 0 && !CombatDamageCalculator.IsDeadBeforeAttack(e.Hp, e.Poison))
            .Select(e => e.TotalRawAttackDamage)
            .DefaultIfEmpty(0)
            .Max();
        return Math.Min(bestHpLost, (int)Math.Floor(maxEnemyRaw * (pct / 100.0)));
    }

    public static IReadOnlyList<PotionDecision> EvaluateAll(
        CombatSnapshot snap,
        IReadOnlyList<TurnPlanOption> plans,
        DefenseOutcome baselineDefense,
        double estimatedRemainingTurns)
    {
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
        int barkMult = hasSacredBark ? 2 : 1;
        double orniBonus = hasOrnithopter ? 5.0 : 0.0;

        int maxSlots = Math.Max(1, snap.MaxPotionSlots);
        bool beltFull = snap.SafePotions.Count >= maxSlots;

        int bestHpLost = plans.Count > 0 ? plans.Min(p => p.ExpectedHpLost) : baselineDefense.ExactHpLost;
        bool alreadyFullLethal = plans.Any(p => p.IsFullLethal);
        int bestDmgDealt = plans.Count > 0 ? plans.Max(p => p.TotalDamageDealt) : 0;
        int totalEnemyHp = snap.Enemies.Sum(e => Math.Max(0, e.Hp) + Math.Max(0, e.Block));
        int remainingEnemyHpGap = Math.Max(0, totalEnemyHp - bestDmgDealt);
        int netVulnerableHpLoss = Math.Max(0, bestHpLost - Math.Min(bestHpLost, snap.PostCombatHeal / 2));

        foreach (PotionSnapshot p in activePotions)
        {
            PotionTier tier = ClassifyTier(p);
            double threshold = ComputeUseThreshold(tier, snap);
            string id = p.Id.ToUpperInvariant();

            // Special Case 1: Fruit Juice when belt is full -> drink immediately to free slot & gain Max HP
            if (id.Contains("FRUIT_JUICE"))
            {
                if (beltFull)
                {
                    results.Add(new PotionDecision(p, tier, 100.0, threshold, true, $"满药水栏立刻喝【{p.Title}】永久涨上限腾格位"));
                }
                else
                {
                    results.Add(new PotionDecision(p, tier, 0.0, threshold, false, "非满栏可留"));
                }
                continue;
            }

            // Special Case 1.5: Foul Potion deals 12 UNBLOCKABLE/UNPOWERED DAMAGE TO EVERYONE INCLUDING THE PLAYER,
            // and can be thrown at the Shop Merchant for +100 Gold outside combat!
            if (id.Contains("FOUL_POTION"))
            {
                int foulDmg = Math.Max(12, p.Damage);
                bool killsSelf = snap.PlayerHp <= bestHpLost + foulDmg + 4;
                if (killsSelf || (snap.ActIndex < 2 && !alreadyFullLethal))
                {
                    results.Add(new PotionDecision(p, tier, 0.0, threshold, false, "污浊药水会自伤12点，留到商店砸商人换100金更赚"));
                    continue;
                }
            }

            int savedByStrDown = EstimateStrengthDownHpSaved(snap, p, barkMult, bestHpLost);
            int savedByDmgRed = EstimateDamageReductionHpSaved(snap, p, barkMult, bestHpLost);

            // Special Case 2: Lethal survival emergency (includes SHACKLING_POTION & BEETLE_JUICE!)
            if (bestHpLost >= snap.PlayerHp)
            {
                bool canSave = p.GrantsIntangibleOrBuffer ||
                               (p.Block * barkMult + snap.PlayerHp > bestHpLost) ||
                               (p.Heal * barkMult + snap.PlayerHp > bestHpLost) ||
                               (savedByStrDown > 0 && bestHpLost - savedByStrDown < snap.PlayerHp) ||
                               (savedByDmgRed > 0 && bestHpLost - savedByDmgRed < snap.PlayerHp) ||
                               p.Weak > 0;
                if (canSave)
                {
                    string saveDetail = savedByStrDown > 0 ? $"降力省{savedByStrDown}血"
                        : savedByDmgRed > 0 ? $"减伤省{savedByDmgRed}血"
                        : p.GrantsIntangibleOrBuffer ? "无实体免伤"
                        : p.Block > 0 ? $"+{p.Block * barkMult}甲"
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
            if (p.GrantsIntangibleOrBuffer && bestHpLost > 0)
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

            // C) Block / Heal / Weak defense EV
            if (p.Block > 0 && bestHpLost > 0)
            {
                int saved = Math.Min(bestHpLost, p.Block * barkMult);
                double blkEv = saved + orniBonus;
                if (blkEv > ev)
                {
                    ev = blkEv;
                    reasonTag = $"+{p.Block * barkMult}甲省{saved}血";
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

            if (p.Weak > 0 && bestHpLost > 0)
            {
                int incoming = Math.Max(bestHpLost, baselineDefense.TotalIncomingRaw);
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
                if (remainingEnemyHpGap > 0 && totalPotDmg >= remainingEnemyHpGap)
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
                        double killEv = Math.Min(bestHpLost, killable.TotalRawAttackDamage) + 6.0 + orniBonus;
                        if (killEv > ev)
                        {
                            ev = killEv;
                            reasonTag = $"直接收掉{killable.Name}免受其攻击";
                        }
                    }
                }
            }

            // E) Scaling / Tempo potions in multi-turn / high-stakes fights
            if (snap.RoundNumber <= 2 && !alreadyFullLethal)
            {
                if (p.Strength > 0)
                {
                    double scaleEv = p.Strength * barkMult * Math.Min(5.0, estimatedRemainingTurns) * 2.1;
                    if (scaleEv + orniBonus > ev)
                    {
                        ev = scaleEv + orniBonus;
                        reasonTag = $"+{p.Strength * barkMult}力吃满长战";
                    }
                }
                if (p.Dexterity > 0)
                {
                    double scaleEv = p.Dexterity * barkMult * Math.Min(5.0, estimatedRemainingTurns) * 2.3;
                    if (scaleEv + orniBonus > ev)
                    {
                        ev = scaleEv + orniBonus;
                        reasonTag = $"+{p.Dexterity * barkMult}敏吃满长战";
                    }
                }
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

            bool shouldUse = ev >= threshold && ev > orniBonus + 0.5;
            string reason = shouldUse
                ? $"建议交【{p.Title}】({reasonTag} | EV {ev:F0}>=阈值{threshold:F0})"
                : $"保留【{p.Title}】(EV {ev:F0}<阈值{threshold:F0})";

            results.Add(new PotionDecision(p, tier, Math.Round(ev, 1), Math.Round(threshold, 1), shouldUse, reason));
        }

        return results
            .OrderByDescending(r => r.ShouldUse)
            .ThenByDescending(r => r.EstimatedHpSavedEv >= 100.0)
            .ThenBy(r => r.Tier)
            .ThenByDescending(r => r.EstimatedHpSavedEv - r.Threshold)
            .ToList();
    }

    public static List<string> BuildSuggestions(
        CombatSnapshot snap,
        IReadOnlyList<TurnPlanOption> plans,
        DefenseOutcome baselineDefense,
        double estimatedRemainingTurns)
    {
        IReadOnlyList<PotionDecision> decisions = EvaluateAll(snap, plans, baselineDefense, estimatedRemainingTurns);
        return decisions
            .Where(d => d.ShouldUse)
            .Take(2)
            .Select(d => d.Reason)
            .ToList();
    }
}
