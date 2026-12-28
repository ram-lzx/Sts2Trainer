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
    bool AllowAggressiveEarlyForge = false,
    int ShuffleShiftTargetRound = 1,
    int ShuffleShiftRankIndex = 1,
    bool HoldPotionsEarlyActive = false)
{
    public static readonly CombatTacticalProfile Standard = new("Standard");

    public static readonly CombatTacticalProfile BossRace = new(
        Name: "BossRace",
        DefHpWeightMult: 0.58,
        DmgWeightMult: 1.45,
        ScalingWeightMult: 1.35,
        BossPotionThresholdMult: 0.65);

    public static readonly CombatTacticalProfile ExtremeRace = new(
        Name: "ExtremeRace",
        DefHpWeightMult: 0.40,
        DmgWeightMult: 1.75,
        ScalingWeightMult: 1.50,
        BossPotionThresholdMult: 0.50);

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

    public static readonly CombatTacticalProfile RngShift_T1_2nd = new(
        Name: "RngShift_T1_2nd",
        ShuffleShiftEarlyMaxHpDiff: 8,
        ShuffleShiftTargetRound: 1,
        ShuffleShiftRankIndex: 1);

    public static readonly CombatTacticalProfile RngShift_T1_3rd = new(
        Name: "RngShift_T1_3rd",
        ShuffleShiftEarlyMaxHpDiff: 10,
        ShuffleShiftTargetRound: 1,
        ShuffleShiftRankIndex: 2);

    public static readonly CombatTacticalProfile RngShift_T2_2nd = new(
        Name: "RngShift_T2_2nd",
        ShuffleShiftEarlyMaxHpDiff: 8,
        ShuffleShiftTargetRound: 2,
        ShuffleShiftRankIndex: 1);

    public static readonly CombatTacticalProfile HoldPotionsEarly = new(
        Name: "HoldPotionsEarly",
        BossPotionThresholdMult: 1.65,
        GeneralPotionThresholdMult: 1.55,
        HoldPotionsEarlyActive: true);

    private static readonly CombatTacticalProfile HoldPotionsEarlyLate = new(
        Name: "HoldPotionsEarly_Late",
        DefHpWeightMult: 0.72,
        DmgWeightMult: 1.25,
        BossPotionThresholdMult: 0.60,
        GeneralPotionThresholdMult: 0.65);

    // Backward-compatible alias for existing tests
    public static readonly CombatTacticalProfile RngShuffleShift = RngShift_T1_2nd;

    public CombatTacticalProfile ResolveForRound(int roundNumber)
    {
        if (Name is "RngShift_T1_2nd" or "RngShift_T1_3rd" && roundNumber >= 2)
        {
            return BossRace;
        }
        if (Name == "RngShift_T2_2nd" && roundNumber >= 3)
        {
            return BossRace;
        }
        if (Name == "HoldPotionsEarly" && roundNumber >= 3)
        {
            return HoldPotionsEarlyLate;
        }
        return this;
    }
}
