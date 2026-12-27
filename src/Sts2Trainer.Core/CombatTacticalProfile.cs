namespace Sts2Trainer.Core;

/// <summary>
/// Tactical scoring & potion-pacing profile shared by TurnPlanSolver and PotionValueEvaluator.
/// Default is <see cref="Standard"/> (zero behavior change during normal play).
/// </summary>
public sealed record CombatTacticalProfile(
    string Name,
    double DefHpWeightMult = 1.0,
    double DmgWeightMult = 1.0,
    double ScalingWeightMult = 1.0,
    double BossPotionThresholdMult = 1.0,
    double DefensivePotionThresholdMult = 1.0,
    double GeneralPotionThresholdMult = 1.0,
    int PreferAggEarlyMaxHpDiff = -1,
    int ShuffleShiftEarlyMaxHpDiff = -1,
    int FortifierMinSavedBoss = 8,
    bool AllowAggressiveEarlyForge = false)
{
    public static readonly CombatTacticalProfile Standard = new("Standard");

    public static readonly CombatTacticalProfile BossRace = new(
        Name: "BossRace",
        DefHpWeightMult: 0.58,
        DmgWeightMult: 1.45,
        ScalingWeightMult: 1.35,
        BossPotionThresholdMult: 0.65);

    public static readonly CombatTacticalProfile EarlyPotionTempo = new(
        Name: "EarlyPotionTempo",
        BossPotionThresholdMult: 0.45,
        GeneralPotionThresholdMult: 0.45,
        PreferAggEarlyMaxHpDiff: 6,
        FortifierMinSavedBoss: 6,
        AllowAggressiveEarlyForge: true);

    public static readonly CombatTacticalProfile DefensiveTurtle = new(
        Name: "DefensiveTurtle",
        DefHpWeightMult: 1.55,
        DefensivePotionThresholdMult: 0.70);

    public static readonly CombatTacticalProfile RngShuffleShift = new(
        Name: "RngShuffleShift",
        ShuffleShiftEarlyMaxHpDiff: 8);

    public CombatTacticalProfile ResolveForRound(int roundNumber)
    {
        if (Name == "RngShuffleShift" && roundNumber >= 3)
        {
            return BossRace;
        }
        return this;
    }
}
