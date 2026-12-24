using System;
using System.Collections.Generic;

namespace Sts2Trainer.Core;

public sealed record ReplayAttemptRecord(
    int AttemptNumber,
    int StartHp,
    int EndHp,
    int RoundsPlayed,
    int CardsPlayed,
    string OutcomeNote)
{
    public int HpLost => StartHp - EndHp;
}

/// <summary>
/// Tracks multiple practice attempts for the same combat encounter across F9 reloads,
/// assigning a stable CombatGroupId so ML pipelines can pair counterfactual attempts cleanly.
/// </summary>
public sealed class ReplayAttemptTracker
{
    private readonly List<ReplayAttemptRecord> _attempts = new();

    public string? ActiveCombatKey { get; private set; }
    public string CombatGroupId { get; private set; } = string.Empty;
    public int CurrentAttemptNumber => _attempts.Count + 1;
    public int CurrentAttemptStartHp { get; private set; }
    public IReadOnlyList<ReplayAttemptRecord> Attempts => _attempts;

    public void OnCombatEntered(string encounterId, int floor, int startHp)
    {
        string key = $"{floor}:{encounterId}";
        if (ActiveCombatKey != key)
        {
            ActiveCombatKey = key;
            CombatGroupId = Guid.NewGuid().ToString("N")[..12];
            _attempts.Clear();
        }

        CurrentAttemptStartHp = startHp;
    }

    public ReplayAttemptRecord RecordAttempt(int endHp, int roundsPlayed, int cardsPlayed, string outcomeNote)
    {
        var record = new ReplayAttemptRecord(
            AttemptNumber: _attempts.Count + 1,
            StartHp: CurrentAttemptStartHp,
            EndHp: endHp,
            RoundsPlayed: roundsPlayed,
            CardsPlayed: cardsPlayed,
            OutcomeNote: outcomeNote);
        _attempts.Add(record);
        return record;
    }

    public void Clear()
    {
        ActiveCombatKey = null;
        CombatGroupId = string.Empty;
        CurrentAttemptStartHp = 0;
        _attempts.Clear();
    }
}
