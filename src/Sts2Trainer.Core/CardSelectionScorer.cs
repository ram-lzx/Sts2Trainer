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

    public static double ScoreForDiscardHand(CardSnapshot c, int energyNow, int incomingDamage)
    {
        // Sly cards trigger FOR FREE when discarded!
        if (c.Roles.HasFlag(CardRoles.Sly)) return 160.0;
        if (c.EndOfTurnSelfHpLoss > 0 || c.EndOfTurnLoseHpPerHandCard || c.EndOfTurnSelfDamage > 0) return 140.0;
        if (c.Category is CardCategory.Status or CardCategory.Curse) return 115.0;
        if (!c.CostsX && c.Cost > energyNow) return 85.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return 65.0;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase))
        {
            // Keep Defends on heavy-attack turns; mulligan them on 0-incoming turns
            return incomingDamage <= 0 ? 75.0 : 42.0;
        }
        return 25.0 - c.DrawAmount * 5.0;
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
