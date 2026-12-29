using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Sts2Trainer.Core;

/// <summary>
/// Pure C# deterministic scorers for deck enchantment, hand discard mulligans,
/// and Knowledge Demon's negative Curse-of-Knowledge choice prompts.
/// </summary>
public static partial class CardSelectionScorer
{
    private static readonly HashSet<string> KnowledgeDemonCurseIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "DISINTEGRATION",
        "MIND_ROT",
        "SLOTH",
        "WASTE_AWAY"
    };

    [GeneratedRegex(@"(\d+)")]
    private static partial Regex FirstNumberRegex();

    public static bool ShouldSkipReturnedStolenCard(CardSnapshot stolen, IReadOnlyList<CardSnapshot> currentDeck)
    {
        if (stolen.Category == CardCategory.Curse) return true;
        if (stolen.IsUpgraded) return false;

        if (stolen.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase))
        {
            int nonBasicAtks = currentDeck.Count(c =>
                c.Category == CardCategory.Attack &&
                !c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase));
            return nonBasicAtks >= 2 || currentDeck.Count >= 13;
        }

        if (stolen.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase))
        {
            int nonBasicBlocks = currentDeck.Count(c =>
                (c.Category == CardCategory.Skill || c.Category == CardCategory.Power) &&
                !c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase) &&
                (c.EffectiveBlock > 0 || c.Roles.HasFlag(CardRoles.Block)));
            return nonBasicBlocks >= 2 || currentDeck.Count >= 13;
        }

        return false;
    }

    public static double ScoreForEnchantDeck(CardSnapshot c)
    {
        if (c.Category is CardCategory.Status or CardCategory.Curse) return -100.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
            c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase))
        {
            return 5.0;
        }
        return 40.0 + c.BaseDamage * Math.Max(1, c.Hits) * 1.2 + c.EffectiveBlock * 1.2 + (c.DrawAmount * 8.0);
    }

    public static double ScoreForDiscardHand(
        CardSnapshot c,
        int energyNow,
        int incomingDamage,
        bool hasStrongerBlockInHand = false,
        int deckSize = 0,
        int actIndex = 0,
        int sameIdCountInHand = 1)
    {
        // Sly cards trigger FOR FREE when discarded!
        if (c.Roles.HasFlag(CardRoles.Sly)) return 160.0;
        if (c.EndOfTurnSelfHpLoss > 0 || c.EndOfTurnLoseHpPerHandCard || c.EndOfTurnSelfDamage > 0) return 140.0;
        if (c.Category is CardCategory.Status or CardCategory.Curse) return 115.0;
        if (!c.CostsX && c.Cost > energyNow) return 85.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return sameIdCountInHand >= 2 ? 68.0 : 65.0;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase))
        {
            if (incomingDamage <= 0) return 78.0;
            if (!c.IsUpgraded && (c.EffectiveBlock <= 4 || hasStrongerBlockInHand || incomingDamage <= 10 || (actIndex >= 1 && deckSize >= 16)))
            {
                return 60.0;
            }
            return c.EffectiveBlock <= 4 ? 60.0 : 44.0;
        }
        return 25.0 - c.DrawAmount * 5.0;
    }

    public static double ScoreCardTurnUtility(CardSnapshot c, int energyNow, int incomingDamage)
    {
        if (c.EndOfTurnSelfHpLoss > 0 || c.EndOfTurnLoseHpPerHandCard || c.EndOfTurnSelfDamage > 0 || c.MaxCardsPerTurnWhileInHand > 0)
        {
            return -50.0;
        }
        if (c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable))
        {
            return -35.0;
        }

        bool affordable = c.CostsX || c.Cost <= energyNow;
        double util = affordable ? 4.0 : -18.0;
        if (c.Category == CardCategory.Power) util += affordable ? 30.0 : 2.0;
        util += c.DrawAmount * 8.0;
        if (!c.RequiresExhaustThisTurnForEnergy) util += c.GainsEnergy * 10.0 - c.SelfHpLoss * 1.2;
        util += c.EffectiveBlock * (incomingDamage > 0 ? 1.85 : 0.45);
        util += c.BaseDamage * Math.Max(1, c.Hits) * 1.15;
        util += (c.AppliesWeak + c.AppliesVulnerable) * 6.0 + c.AppliesStrengthDown * 4.5;
        util += (c.GainsStrength + c.GainsDexterity) * 7.0;
        if (c.GainsIntangible > 0 || c.GainsBuffer > 0) util += 26.0;
        if (c.Cost == 0 && !c.CostsX) util += 4.0;
        return util;
    }

    /// <summary>
    /// Clairvoyant mulligan selector for Gambling Chip / Gambler's Brew:
    /// greedily compares worst hand cards against the exact upcoming draw stream,
    /// discarding ONLY while net utility improves and NEVER swapping playable cards into Curses/Status.
    /// </summary>
    public static IReadOnlyList<int> ChooseClairvoyantMulliganIndices(
        IReadOnlyList<CardSnapshot> hand,
        IReadOnlyList<CardSnapshot> upcomingDraw,
        int energyNow,
        int incomingDamage,
        int maxSelect,
        int minSelect = 0)
    {
        if (hand.Count == 0 || maxSelect <= 0) return Array.Empty<int>();

        int cap = Math.Min(maxSelect, hand.Count);
        var orderedHandIndices = Enumerable.Range(0, hand.Count)
            .OrderBy(i =>
            {
                CardSnapshot c = hand[i];
                if (c.Roles.HasFlag(CardRoles.Sly)) return -1000.0;
                if (c.EndOfTurnSelfHpLoss > 0 || c.EndOfTurnLoseHpPerHandCard || c.EndOfTurnSelfDamage > 0) return -500.0;
                if (c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable)) return -400.0;
                return ScoreCardTurnUtility(c, energyNow, incomingDamage);
            })
            .ToList();

        var selected = new List<int>(cap);
        for (int k = 0; k < orderedHandIndices.Count && selected.Count < cap; k++)
        {
            int idx = orderedHandIndices[k];
            if (selected.Count < minSelect)
            {
                selected.Add(idx);
                continue;
            }

            if (k >= upcomingDraw.Count) break;
            CardSnapshot outCard = hand[idx];
            CardSnapshot inCard = upcomingDraw[k];
            double outUtil = ScoreCardTurnUtility(outCard, energyNow, incomingDamage);
            double inUtil = ScoreCardTurnUtility(inCard, energyNow, incomingDamage);

            if (outCard.Roles.HasFlag(CardRoles.Sly))
            {
                if (inUtil > -45.0)
                {
                    selected.Add(idx);
                }
                continue;
            }

            bool outIsGood = outCard.Category is not (CardCategory.Status or CardCategory.Curse) &&
                             !outCard.Dynamics.HasFlag(CardDynamics.Unplayable) &&
                             outUtil > 0.0;
            bool inIsHarmfulOrJunk = inCard.Category is CardCategory.Status or CardCategory.Curse ||
                                     inCard.Dynamics.HasFlag(CardDynamics.Unplayable) ||
                                     inUtil < 0.0;
            if (outIsGood && inIsHarmfulOrJunk)
            {
                continue;
            }

            if (inUtil > outUtil + 2.0)
            {
                selected.Add(idx);
            }
        }

        return selected;
    }

    public static bool IsCombatDamageSource(CardSnapshot c)
    {
        if (c.Category is CardCategory.Status or CardCategory.Curse) return false;
        if (c.Dynamics.HasFlag(CardDynamics.Unplayable)) return false;
        return c.Category == CardCategory.Attack ||
               c.BaseDamage > 0 ||
               c.AppliesPoison > 0 ||
               c.PerTurnDamage > 0 ||
               c.TriggerOnCardPlayDamage > 0 ||
               c.GainsFlameBarrier > 0 ||
               c.GeneratesShivs > 0;
    }

    public static double ScoreForExhaustHand(
        CardSnapshot c,
        int energyNow,
        int totalCombatDamageCards = -1,
        bool enemiesAlive = true)
    {
        // Highest priority to burn: end-of-turn damaging Status/Curses (Beckon, Regret, Burn, Toxic, Doubt, Normality)
        if (c.EndOfTurnSelfHpLoss > 0 || c.EndOfTurnLoseHpPerHandCard || c.MaxCardsPerTurnWhileInHand > 0) return 150.0;
        if (c.EndOfTurnSelfDamage > 0 || c.EndOfTurnDebuffPenalty > 0) return 135.0;
        if (c.Category is CardCategory.Status or CardCategory.Curse) return 120.0;
        if (c.Dynamics.HasFlag(CardDynamics.Unplayable)) return 105.0;

        double lowDamageProtection = 0.0;
        if (enemiesAlive && totalCombatDamageCards >= 0 && IsCombatDamageSource(c))
        {
            if (totalCombatDamageCards <= 1) return -1000.0;
            if (totalCombatDamageCards == 2) lowDamageProtection = -28.0;
        }

        bool unaffordable = !c.CostsX && c.Cost > energyNow;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return (c.IsUpgraded ? 62.0 : 78.0) + (unaffordable ? 10.0 : 0.0) + lowDamageProtection;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return (c.IsUpgraded ? 56.0 : 72.0) + (unaffordable ? 10.0 : 0.0);
        if (c.RandomAutoPlayTopDeckAndExhaust) return 68.0; // Happy to burn Havoc as fodder!

        // Exhausting a non-basic card permanently removes it for the ENTIRE combat; price long-term value honestly
        double score = 22.0 + (unaffordable ? 3.0 : 0.0) + lowDamageProtection;
        if (c.Category == CardCategory.Power) score -= 25.0;
        if (c.AppliesWeak > 0 || c.AppliesVulnerable > 0 || c.AppliesStrengthDown > 0) score -= 20.0;
        if (c.BaseDamage * Math.Max(1, c.Hits) >= 12) score -= 14.0;
        if (c.GainsStrength > 0 || c.PerTurnStrength > 0 || c.PerTurnBlock > 0 || c.PerTurnDraw > 0 || c.PerTurnEnergy > 0) score -= 25.0;
        if (c.EffectiveBlock >= 8) score -= 10.0;
        if (c.DrawAmount > 0) score -= c.DrawAmount * 6.0;
        return score;
    }

    public static double ScoreForFetchFromCombatPile(
        CardSnapshot c,
        string? preferredCardId = null,
        int nextTurnIncomingDamage = 0)
    {
        if (c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable)) return -100.0;
        if (!string.IsNullOrEmpty(preferredCardId) &&
            c.Id.Equals(preferredCardId, StringComparison.OrdinalIgnoreCase))
        {
            return 250.0 + (c.IsUpgraded ? 5.0 : 0.0);
        }
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
            c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return 5.0;
        if (c.RandomAutoPlayTopDeckAndExhaust || c.RequiresOnlyCardInHand) return 8.0;

        double val = 30.0;
        if (c.Category == CardCategory.Power) val += 26.0;
        if (c.DrawAmount > 0) val += 14.0 + c.DrawAmount * 5.0;
        if (c.GainsEnergy > 0 && !c.RequiresExhaustThisTurnForEnergy) val += c.GainsEnergy * 10.0 - c.SelfHpLoss * 1.8;
        val += c.BaseDamage * Math.Max(1, c.Hits) * 1.15;
        val += c.EffectiveBlock * (nextTurnIncomingDamage >= 20 ? 2.25 : 1.25);
        val += (c.AppliesVulnerable + c.AppliesWeak) * 6.0 + c.AppliesStrengthDown * 4.0;
        if (c.Cost == 0 && !c.CostsX) val += 8.0;
        return val;
    }

    public static double ScoreForApplySly(CardSnapshot c)
    {
        if (c.Category != CardCategory.Skill) return -200.0;
        if (c.Roles.HasFlag(CardRoles.Sly)) return -150.0;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase))
        {
            return 5.0 + (c.IsUpgraded ? 3.0 : 0.0);
        }

        string id = c.Id.ToUpperInvariant();
        double s = 25.0 + (c.CostsX ? -15.0 : Math.Max(0, c.Cost) * 24.0);
        s += id switch
        {
            "OUTBREAK" => 24.0,
            "NIGHTMARE" => 22.0,
            "BULLET_TIME" => 20.0,
            "LEG_SWEEP" or "BOUNCING_FLASK" => 18.0,
            "HAZE" or "UP_MY_SLEEVE" => 16.0,
            "BLUR" or "MIRAGE" or "SHADOWMELD" or "BURST" => 14.0,
            "PIERCING_WAIL" => 12.0,
            "BACKFLIP" or "CLOAK_AND_DAGGER" or "BLADE_DANCE" => 10.0,
            _ => 0.0
        };
        s += c.EffectiveBlock * 1.1 + c.DrawAmount * 6.0 + c.AppliesPoison * 2.5 +
             c.GeneratesShivs * 4.0 + (c.AppliesWeak + c.AppliesVulnerable) * 5.0 +
             (c.IsUpgraded ? 4.0 : 0.0);
        return s;
    }

    public static double ScoreForNightmareClone(CardSnapshot c, int maxEnergy = 3)
    {
        if (c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable))
        {
            return -200.0;
        }
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
            c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase))
        {
            return c.IsUpgraded ? -30.0 : -40.0;
        }

        string id = c.Id.ToUpperInvariant();
        if (id == "NIGHTMARE") return -20.0;

        double s = 30.0;
        s += id switch
        {
            "WRAITH_FORM" => 95.0,
            "CATALYST" or "ACCELERANT" => 82.0,
            "FOOTWORK" or "AFTERIMAGE" or "AFTER_IMAGE" => 78.0,
            "ADRENALINE" => 76.0,
            "ALCHEMIZE" => 72.0,
            "SHADOWMELD" or "BURST" or "MALAISE" => 68.0,
            "BLADE_DANCE" or "CLOAK_AND_DAGGER" or "LEG_SWEEP" or "PIERCING_WAIL" or "BACKFLIP" => 60.0,
            "ACROBATICS" or "CALCULATED_GAMBLE" or "DEADLY_POISON" or "NOXIOUS_FUMES" or "BLUR" => 52.0,
            _ => 0.0
        };

        if (c.Category == CardCategory.Power) s += 22.0;
        s += c.BaseDamage * Math.Max(1, c.Hits) * 1.1;
        s += c.EffectiveBlock * 1.2;
        s += c.DrawAmount * 7.0;
        s += c.GainsEnergy * 10.0;
        s += c.GeneratesShivs * 7.5;
        s += c.AppliesPoison * 3.5;
        s += (c.AppliesWeak + c.AppliesVulnerable) * 5.0;
        s += c.AppliesStrengthDown * 4.0;
        s += (c.GainsStrength + c.GainsDexterity) * 8.0;
        s += (c.GainsIntangible + c.GainsBuffer) * 28.0;
        if (c.IsUpgraded) s += 6.0;

        if (!c.CostsX)
        {
            if (c.Cost == 0) s += 24.0;
            else if (c.Cost == 1) s += 14.0;
            else if (c.Cost == 2) s += maxEnergy >= 4 ? 4.0 : -8.0;
            else if (c.Cost >= 3) s -= 20.0;
        }
        return s;
    }

    public static bool IsKnowledgeDemonCurseSet(IReadOnlyList<CardSnapshot> options)
    {
        if (options.Count < 2) return false;
        return options.All(c => KnowledgeDemonCurseIds.Contains(c.Id));
    }

    /// <summary>
    /// Higher score = LESS harmful (preferred choice) among Knowledge Demon's negative debuff cards.
    /// </summary>
    public static double ScoreKnowledgeDemonCurse(
        CardSnapshot curse,
        IReadOnlyList<CardSnapshot> deck,
        int maxEnergy = 3,
        bool hasBarricadeOrBuffer = false)
    {
        var realDeck = deck.Where(c => c.Category is not (CardCategory.Status or CardCategory.Curse)).ToList();
        double avgCost = realDeck.Count > 0
            ? realDeck.Average(c => c.CostsX ? 1.5 : Math.Max(0, c.Cost))
            : 1.2;
        int zeroCostCount = realDeck.Count(c => !c.CostsX && c.Cost == 0);
        int drawCount = realDeck.Count(c => c.DrawAmount > 0 && c.Category != CardCategory.Power);
        double blockRatio = realDeck.Count > 0
            ? (double)realDeck.Count(c => c.EffectiveBlock > 0 || c.Roles.HasFlag(CardRoles.Block)) / realDeck.Count
            : 0.25;

        string id = curse.Id.ToUpperInvariant();
        if (id == "SLOTH")
        {
            if (zeroCostCount >= 3 || avgCost <= 1.15 || maxEnergy >= 4) return 20.0;
            if (avgCost >= 1.45 && zeroCostCount <= 2) return 72.0;
            return 46.0;
        }

        if (id == "DISINTEGRATION")
        {
            int dmg = 7;
            Match m = FirstNumberRegex().Match(CardTextSemanticParser.StripFormatting(curse.DescriptionText));
            if (m.Success && int.TryParse(m.Groups[1].Value, out int parsed) && parsed > 0)
            {
                dmg = parsed;
            }
            return 64.0 - dmg * 4.5 + (hasBarricadeOrBuffer ? 20.0 : 0.0) + (blockRatio >= 0.30 ? 12.0 : 0.0);
        }

        if (id == "MIND_ROT")
        {
            return drawCount >= 3 ? 60.0 : (drawCount >= 2 ? 48.0 : 30.0);
        }

        if (id == "WASTE_AWAY")
        {
            return 50.0;
        }

        return 35.0;
    }
}
