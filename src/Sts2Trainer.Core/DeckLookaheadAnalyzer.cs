using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core;

/// <summary>
/// 8-dimensional static deck composition profile scanned across all combat piles
/// (Hand + Draw + Discard + Exhaust) to power data-driven Power synergy valuation.
/// </summary>
public sealed record DeckProfile(
    int TotalCards,
    int AttackCount,
    int SkillCount,
    int PowerCount,
    int ExhaustCardCount,
    int ZeroCostCount,
    int PoisonCount,
    int OrbOrFocusCount,
    int DiscardOrSlyCount,
    int ForgeOrStarCount,
    int OstyOrSummonCount,
    int ArtifactOrSustainCount)
{
    public double AttackRatio => TotalCards > 0 ? (double)AttackCount / TotalCards : 0.0;
    public double SkillRatio => TotalCards > 0 ? (double)SkillCount / TotalCards : 0.0;
    public double ZeroCostRatio => TotalCards > 0 ? (double)ZeroCostCount / TotalCards : 0.0;
}

/// <summary>
/// Draw-pile lookahead analysis for next-turn defense/offense deficit estimation,
/// draw-card info-value weighting, Headbutt top-deck guidance, and AI Coach wire format.
/// </summary>
public sealed record DrawPileLookahead(
    int DrawPileCount,
    int TurnsUntilShuffle,
    int BlockCardCount,
    int AttackCardCount,
    int ZeroCostCount,
    double BlockRatio,
    double AttackRatio,
    double ZeroCostRatio,
    bool NextTurnBlockDeficit,
    bool NextTurnAttackDeficit,
    IReadOnlyList<string> UnplayedPowersInDraw)
{
    public string FormatBriefSummary()
    {
        if (DrawPileCount <= 0)
        {
            return "抽牌堆空(下回合洗牌)";
        }

        string powers = UnplayedPowersInDraw.Count > 0
            ? $" 未上手能力:{string.Join("、", UnplayedPowersInDraw.Take(3))}"
            : "";
        string zero = ZeroCostCount > 0 ? $" 0费{ZeroCostCount}张" : "";
        return $"抽{DrawPileCount}张(约{TurnsUntilShuffle}轮洗牌) 防{BlockCardCount}/攻{AttackCardCount}{zero}{powers}";
    }
}

public static class DeckLookaheadAnalyzer
{
    public static DeckProfile ScanDeck(CombatSnapshot snap)
    {
        var all = new List<CardSnapshot>(
            snap.Hand.Count + snap.DrawPile.Count + snap.DiscardPile.Count + snap.ExhaustPile.Count);
        all.AddRange(snap.Hand);
        all.AddRange(snap.DrawPile);
        all.AddRange(snap.DiscardPile);
        all.AddRange(snap.ExhaustPile);

        int atk = 0, skl = 0, pwr = 0, exh = 0, zero = 0;
        int poison = 0, orb = 0, disc = 0, forge = 0, osty = 0, artOrSus = 0;

        foreach (CardSnapshot c in all)
        {
            if (c.Category == CardCategory.Attack) atk++;
            else if (c.Category == CardCategory.Skill) skl++;
            else if (c.Category == CardCategory.Power) pwr++;

            if (c.Dynamics.HasFlag(CardDynamics.Exhaust) || c.Roles.HasFlag(CardRoles.ExhaustSynergy))
            {
                exh++;
            }
            if (!c.CostsX && c.Cost == 0 && c.Category is not (CardCategory.Status or CardCategory.Curse))
            {
                zero++;
            }
            if (c.AppliesPoison > 0 || c.Id.Contains("POISON", StringComparison.OrdinalIgnoreCase) ||
                c.DescriptionText.Contains("中毒") || c.DescriptionText.Contains("Poison", StringComparison.OrdinalIgnoreCase))
            {
                poison++;
            }
            if (c.DescriptionText.Contains("充能球") || c.DescriptionText.Contains("集中") ||
                c.DescriptionText.Contains("生成") && (c.DescriptionText.Contains("冰") || c.DescriptionText.Contains("电") || c.DescriptionText.Contains("黑")) ||
                c.DescriptionText.Contains("Orb", StringComparison.OrdinalIgnoreCase) ||
                c.DescriptionText.Contains("Focus", StringComparison.OrdinalIgnoreCase))
            {
                orb++;
            }
            if (c.Roles.HasFlag(CardRoles.DiscardSynergy) || c.Roles.HasFlag(CardRoles.Sly))
            {
                disc++;
            }
            if (c.Roles.HasFlag(CardRoles.ForgeOrStarsPayoff) || c.StarCost > 0 || c.GainsStars > 0)
            {
                forge++;
            }
            if (c.Roles.HasFlag(CardRoles.OstyOrSummon))
            {
                osty++;
            }
            if (c.Roles.HasFlag(CardRoles.Sustain) ||
                c.DescriptionText.Contains("人工制品") || c.DescriptionText.Contains("Artifact", StringComparison.OrdinalIgnoreCase))
            {
                artOrSus++;
            }
        }

        return new DeckProfile(
            TotalCards: all.Count,
            AttackCount: atk,
            SkillCount: skl,
            PowerCount: pwr,
            ExhaustCardCount: exh,
            ZeroCostCount: zero,
            PoisonCount: poison,
            OrbOrFocusCount: orb,
            DiscardOrSlyCount: disc,
            ForgeOrStarCount: forge,
            OstyOrSummonCount: osty,
            ArtifactOrSustainCount: artOrSus);
    }

    public static DrawPileLookahead AnalyzeDrawPile(CombatSnapshot snap)
    {
        int count = snap.DrawPile.Count;
        int baseDraw = Math.Max(3, snap.BaseDrawPerTurn);
        int turnsUntilShuffle = count <= 0 ? 0 : (int)Math.Ceiling((double)count / baseDraw);

        int blk = 0, atk = 0, zero = 0;
        var unplayedPowers = new List<string>();

        foreach (CardSnapshot c in snap.DrawPile)
        {
            if (c.Roles.HasFlag(CardRoles.Block) || c.EffectiveBlock > 0 || c.Roles.HasFlag(CardRoles.Weak) || c.Roles.HasFlag(CardRoles.StrengthDown))
            {
                blk++;
            }
            if (c.Category == CardCategory.Attack || c.Roles.HasFlag(CardRoles.FrontloadDamage))
            {
                atk++;
            }
            if (!c.CostsX && c.Cost == 0 && c.Category is not (CardCategory.Status or CardCategory.Curse))
            {
                zero++;
            }
            if (c.Category == CardCategory.Power && !unplayedPowers.Contains(c.Title))
            {
                unplayedPowers.Add(c.Title);
            }
        }

        double blkRatio = count > 0 ? (double)blk / count : 0.35;
        double atkRatio = count > 0 ? (double)atk / count : 0.35;
        double zeroRatio = count > 0 ? (double)zero / count : 0.0;

        bool nextDeficitBlock = count > 0 && blkRatio < 0.28;
        bool nextDeficitAttack = count > 0 && atkRatio < 0.28;

        return new DrawPileLookahead(
            DrawPileCount: count,
            TurnsUntilShuffle: turnsUntilShuffle,
            BlockCardCount: blk,
            AttackCardCount: atk,
            ZeroCostCount: zero,
            BlockRatio: blkRatio,
            AttackRatio: atkRatio,
            ZeroCostRatio: zeroRatio,
            NextTurnBlockDeficit: nextDeficitBlock,
            NextTurnAttackDeficit: nextDeficitAttack,
            UnplayedPowersInDraw: unplayedPowers);
    }

    /// <summary>
    /// Data-driven synergy and downside evaluation for iconic StS2 core engine Powers across all 5 characters.
    /// Returns a concrete valuation that REPLACES (rather than stacks on top of) generic fallback Power value,
    /// or null when the Power should fall through to generic DCF / trigger valuation.
    /// </summary>
    public static double? EvaluatePowerDeckSynergy(
        CardSnapshot card,
        DeckProfile profile,
        CombatSnapshot snap,
        double estimatedRemainingTurns,
        double futureDiscount)
    {
        if (card.Category != CardCategory.Power) return null;

        string id = card.Id.ToUpperInvariant();
        bool hasArtifact = snap.SafePlayerPowers.Any(p =>
            EnemyTacticsClassifier.NormalizePowerId(p.Id) == "ARTIFACT" && p.Amount > 0);
        double horizon = Math.Max(0.8, futureDiscount);

        // 1. Corruption (Ironclad): scales with Skill count; dangerous in ultra-long Boss fights with few skills
        if (id.Contains("CORRUPTION"))
        {
            double val = Math.Min(18.0, profile.SkillCount * 2.1) * Math.Min(2.2, horizon);
            if (estimatedRemainingTurns >= 6.5 && profile.SkillCount <= 5)
            {
                val -= 14.0;
            }
            return val;
        }

        // 2. Dark Embrace / Feel No Pain: scales directly with Exhaust card density
        if (id.Contains("DARK_EMBRACE"))
        {
            return profile.ExhaustCardCount >= 2
                ? Math.Min(16.0, profile.ExhaustCardCount * 2.4) * horizon
                : -2.0;
        }
        if (id.Contains("FEEL_NO_PAIN"))
        {
            return profile.ExhaustCardCount >= 2
                ? Math.Min(14.0, profile.ExhaustCardCount * 2.0) * horizon
                : -2.0;
        }

        // 3. Echo Form (Defect): huge value in multi-turn fights
        if (id.Contains("ECHO_FORM"))
        {
            return estimatedRemainingTurns >= 3.0 ? 8.5 * horizon : 2.0;
        }

        // 4. Biased Cognition (Defect): explosive short-term burst, severe Focus decay in long Boss fight without Artifact
        if (id.Contains("BIASED_COGNITION"))
        {
            bool hasOrbs = snap.SafeOrbs.Count > 0 || profile.OrbOrFocusCount >= 2;
            if (!hasOrbs) return -6.0;
            if (hasArtifact || estimatedRemainingTurns <= 3.5)
            {
                return 16.0 + Math.Max(0, snap.SafeOrbs.Count) * 3.0;
            }
            return estimatedRemainingTurns >= 5.5 ? -14.0 : 4.0;
        }

        // 5. Wraith Form (Silent): massive short-term survival, severe Dexterity drain if played prematurely in long fights
        if (id.Contains("WRAITH_FORM"))
        {
            int incoming = snap.Enemies.Sum(e => e.TotalRawAttackDamage);
            if (hasArtifact || estimatedRemainingTurns <= 3.5 || incoming >= snap.PlayerHp * 0.45)
            {
                return 18.0;
            }
            return estimatedRemainingTurns >= 5.5 ? -16.0 : 5.0;
        }

        // 6. Neurosurge (Necrobinder): immediate +3 energy burst with per-turn Doom/HP downside in long fights
        if (id.Contains("NEUROSURGE"))
        {
            if (hasArtifact || estimatedRemainingTurns <= 3.0)
            {
                return 10.0;
            }
            double hpRatio = snap.PlayerMaxHp > 0 ? (double)snap.PlayerHp / snap.PlayerMaxHp : 1.0;
            return (estimatedRemainingTurns >= 5.0 && hpRatio < 0.55) ? -12.0 : 2.0;
        }

        // 7. Accelerant (Silent poison engine)
        if (id.Contains("ACCELERANT"))
        {
            return profile.PoisonCount >= 2 ? Math.Min(15.0, profile.PoisonCount * 3.0) * horizon : -3.0;
        }

        // 8. Well-Laid Plans (Silent retain engine)
        if (id.Contains("WELL_LAID_PLANS"))
        {
            return estimatedRemainingTurns >= 3.0 ? 5.5 * horizon : 1.5;
        }

        // 9. Furnace (Regent forge/stars engine)
        if (id.Contains("FURNACE"))
        {
            return (4.0 + Math.Min(10.0, profile.ForgeOrStarCount * 1.8)) * horizon;
        }

        // 10. Reaper Form (Necrobinder: applies Doom on Attack damage -> scales with AttackCount!)
        if (id.Contains("REAPER_FORM"))
        {
            return (4.0 + Math.Min(12.0, profile.AttackCount * 1.6)) * horizon;
        }

        return null;
    }
}
