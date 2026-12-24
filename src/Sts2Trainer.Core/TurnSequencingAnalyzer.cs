using System.Collections.Generic;

namespace Sts2Trainer.Core;

public sealed record PlayedCardEvent(
    string CardId,
    string Title,
    CardCategory Category,
    CardRoles Roles,
    int Cost,
    int EnergyAfterPlay);

/// <summary>
/// Evaluates turn-level sequencing quality without false positives on standard openers
/// (such as playing a low-cost Power like Inflame before 0-cost Battle Trance while still having energy).
/// </summary>
public static class TurnSequencingAnalyzer
{
    /// <summary>
    /// Flags a genuine "play-before-draw" information-loss pattern ONLY when:
    /// 1) A non-draw Attack/Skill card that spent energy (cost > 0) was played BEFORE a Draw card, AND
    /// 2) After playing that Draw card, the player ended up with 0 energy left (making newly drawn costed cards unplayable).
    /// </summary>
    public static bool HasPlayBeforeDrawPattern(IReadOnlyList<PlayedCardEvent> playedCards)
    {
        bool spentEnergyOnNonDrawAction = false;
        foreach (PlayedCardEvent ev in playedCards)
        {
            bool isDraw = ev.Roles.HasFlag(CardRoles.Draw);
            if (!isDraw)
            {
                // Playing a Power setup card or 0-cost free card before drawing is often intentional and optimal.
                if (ev.Category != CardCategory.Power && ev.Cost > 0)
                {
                    spentEnergyOnNonDrawAction = true;
                }
            }
            else if (spentEnergyOnNonDrawAction && ev.EnergyAfterPlay <= 0)
            {
                return true;
            }
        }

        return false;
    }
}
