using System;
using System.Collections.Generic;

namespace Sts2Trainer.Core;

public enum CardCategory
{
    Attack,
    Skill,
    Power,
    Status,
    Curse,
    Other
}

/// <summary>
/// Semantic combat jobs extracted from BOTH DynamicVars/Keywords/TargetType AND card description text.
/// </summary>
[Flags]
public enum CardRoles
{
    None = 0,
    FrontloadDamage = 1 << 0,
    AoE = 1 << 1,
    Block = 1 << 2,
    Weak = 1 << 3,
    Vulnerable = 1 << 4,
    StrengthDown = 1 << 5,
    OtherDebuff = 1 << 6,
    BuffScaling = 1 << 7,
    Draw = 1 << 8,
    EnergyOrStars = 1 << 9,
    Sustain = 1 << 10,
    Sly = 1 << 11,
    DiscardSynergy = 1 << 12,
    ExhaustSynergy = 1 << 13,
    ForgeOrStarsPayoff = 1 << 14,
    OstyOrSummon = 1 << 15
}

[Flags]
public enum CardDynamics
{
    None = 0,
    Exhaust = 1 << 0,
    Innate = 1 << 1,
    Retain = 1 << 2,
    Ethereal = 1 << 3,
    Unplayable = 1 << 4,
    Enchanted = 1 << 5
}

public sealed record PlayerDefensePowers(
    int Plating = 0,
    int FrostOrbBlock = 0,
    int Disintegration = 0,
    int Buffer = 0,
    int Intangible = 0,
    int Strength = 0,
    int Dexterity = 0,
    int Weak = 0,
    int Frail = 0,
    bool NoBlock = false,
    bool RetainsBlock = false,
    int FreeAttackStacks = 0,
    int FreeCardStacks = 0,
    bool NoDraw = false,
    int SurroundedFacing = 0,
    int CardPlayLimitRemaining = -1,
    bool SmoggyActive = false,
    bool PaelsLegionReady = false,
    bool HasColossus = false,
    double VulnerableDamageMult = 1.5,
    double EnemyWeakDamageMult = 0.75,
    int EchoFormRemaining = 0,
    int FlameBarrier = 0,
    int UnmovableRemaining = 0,
    int Artifact = 0,
    bool HasTheGambit = false,
    int Vulnerable = 0,
    int CrimsonMantleSelfDamage = 0,
    int Constrict = 0,
    int ConstrictApplierIndex = -1,
    int DarkEmbrace = 0,
    int ViciousDraw = 0,
    int Accelerant = 0,
    int Accuracy = 0,
    int PhantomBlades = 0,
    bool PhantomBladesUsedThisTurn = false,
    bool HasFanOfKnives = false,
    int Envenom = 0,
    int CorrosiveWave = 0,
    int ShadowmeldStacks = 0,
    int BurstStacks = 0,
    int FreeSkillStacks = 0,
    int TrackingPercent = 0,
    int Speedster = 0,
    int SerpentForm = 0,
    bool HasWellLaidPlans = false,
    int RetainHandTurns = 0,
    int BlockNextTurn = 0,
    int EnergyNextTurn = 0,
    int DrawNextTurn = 0,
    int DoubleDamageTurns = 0,
    int TempDexterity = 0,
    int PriorAttacksThisTurn = 0,
    int Regen = 0);

public sealed record AttackHitGroup(int SingleDamage, int Repeats)
{
    public int Total => Math.Max(0, SingleDamage) * Math.Max(0, Repeats);
}

public sealed record RelicSnapshot(
    string Id,
    string Title,
    string DescriptionText,
    int Counter = -1);

public sealed record PowerInfoSnapshot(
    string Id,
    string Title,
    int Amount,
    bool IsDebuff,
    string DescriptionText = "");

public sealed record OrbSnapshot(
    string Id,
    string Title,
    int PassiveVal = 0,
    int EvokeVal = 0);

public sealed record MapLookaheadSnapshot(
    string ActBossName,
    int StepsToNearestElite = -1,
    int StepsToNearestRest = -1,
    int StepsToNearestShop = -1,
    bool ImmediateNextCanBeElite = false,
    bool ImmediateNextCanBeRest = false);

public sealed record EnemyCombatSnapshot(
    int Index,
    string Id,
    string Name,
    int Hp,
    int MaxHp,
    int Block,
    int Poison = 0,
    int Doom = 0,
    int Vulnerable = 0,
    int Weak = 0,
    int Plating = 0,
    int HardenedShellRemaining = -1,
    int SlipperyStacks = 0,
    int Strength = 0,
    IReadOnlyList<AttackHitGroup>? AttackHits = null,
    IReadOnlyList<PowerInfoSnapshot>? AllPowers = null,
    string IntentSummary = "",
    IReadOnlyList<string>? RecentIntentHistory = null,
    int HardToKillCap = -1,
    bool IsMinion = false,
    int Artifact = 0,
    int BackAttackSide = 0,
    bool HasDebilitate = false,
    int WitherCountdown = 0,
    IReadOnlyList<AttackHitGroup>? NextTurnAttackHits = null,
    string NextTurnIntentSummary = "",
    bool HasNextTurnPrediction = false,
    int FlutterStacks = 0,
    IReadOnlyList<AttackHitGroup>? TurnAfterNextAttackHits = null,
    bool HasTurnAfterNextPrediction = false,
    bool HasSlow = false,
    int SlowStacks = 0)
{
    public IReadOnlyList<AttackHitGroup> SafeHits => AttackHits ?? Array.Empty<AttackHitGroup>();
    public IReadOnlyList<AttackHitGroup> SafeNextTurnHits => NextTurnAttackHits ?? Array.Empty<AttackHitGroup>();
    public IReadOnlyList<AttackHitGroup> SafeTurnAfterNextHits => TurnAfterNextAttackHits ?? Array.Empty<AttackHitGroup>();
    public IReadOnlyList<PowerInfoSnapshot> SafePowers => AllPowers ?? Array.Empty<PowerInfoSnapshot>();
    public IReadOnlyList<string> SafeIntentHistory => RecentIntentHistory ?? Array.Empty<string>();

    public int TotalRawAttackDamage
    {
        get
        {
            int sum = 0;
            foreach (AttackHitGroup h in SafeHits) sum += h.Total;
            return sum;
        }
    }
}

public sealed record CardSnapshot(
    string Id,
    string Title,
    CardCategory Category,
    int Cost,
    bool CostsX,
    int StarCost,
    bool IsUpgraded,
    CardRoles Roles = CardRoles.None,
    CardDynamics Dynamics = CardDynamics.None,
    int DrawAmount = 0,
    string DescriptionText = "",
    // Concrete combat simulation stats (populated for hand cards; defaults to 0 outside combat)
    bool IsPlayable = true,
    bool TargetAllEnemies = false,
    bool RequiresEnemyTarget = false,
    int BaseDamage = 0,
    int Hits = 1,
    int EffectiveBlock = 0,
    int AppliesVulnerable = 0,
    int AppliesWeak = 0,
    int AppliesStrengthDown = 0,
    int AppliesPoison = 0,
    int AppliesDoom = 0,
    int GainsStrength = 0,
    int GainsDexterity = 0,
    int GainsPlating = 0,
    int GainsEnergy = 0,
    int GainsStars = 0,
    int SelfHpLoss = 0,
    // v3.4: Engine-derived upgrade deltas & non-commutative / periodic DCF mechanics
    int UpgradeDamageDelta = 0,
    int UpgradeBlockDelta = 0,
    int UpgradeCostDelta = 0,
    bool UpgradesAllHand = false,
    bool UpgradesOneHand = false,
    int PerTurnBlock = 0,
    int PerTurnSelfHpLoss = 0,
    int PerTurnDamage = 0,
    int PerTurnStrength = 0,
    int PerTurnDraw = 0,
    int PerTurnEnergy = 0,
    bool TriggerOnExhaustDraw = false,
    int TriggerOnExhaustBlock = 0,
    int TriggerOnAttackBlock = 0,
    int TriggerOnCardPlayBlock = 0,
    int TriggerOnCardPlayDamage = 0,
    bool DoublesNextAttack = false,
    bool DoublesNextSkill = false,
    bool DoublesNextPower = false,
    // v3.5: Periodic timing precision, per-turn stars, turn-ending mechanics (e.g. Void Form), immediate Intangible/Buffer
    bool IsStartOfTurnPeriodic = false,
    int PerTurnStars = 0,
    bool EndsTurn = false,
    int GainsIntangible = 0,
    int GainsBuffer = 0,
    // v3.6: True base cost (excluding temporary FreeAttack/FreeCard buffs) & Status/Curse end-of-turn mechanics
    int BaseCost = -1,
    int EndOfTurnSelfHpLoss = 0,
    int EndOfTurnSelfDamage = 0,
    bool EndOfTurnLoseHpPerHandCard = false,
    bool MustPlayFirst = false,
    int MaxCardsPerTurnWhileInHand = 0,
    bool AdvancesSandpit = false,
    int EndOfTurnDebuffPenalty = 0,
    // v3.7: Exact StS2 conditional, polarity, hand-cost & exhaust/random-play mechanics
    string Rarity = "Common",
    int EnemyStrengthGain = 0,
    bool RequiresExhaustThisTurnForEnergy = false,
    bool DoublesBlockIfExhaustedThisTurn = false,
    bool ExtraHitRequiresVulnerable = false,
    bool ExtraHitRequiresSelfHpLoss = false,
    int ReducesHandAttackCostBy = 0,
    bool ExhaustsAllOtherHandCards = false,
    bool ExhaustsNonAttackHandCards = false,
    int ExhaustsSelectedHandCards = 0,
    bool RandomAutoPlayTopDeckAndExhaust = false,
    bool ConditionAlreadyMet = false,
    bool RequiresOnlyCardInHand = false,
    // v3.8: NoDraw enforcement & cross-class mechanic gating
    bool AppliesNoDraw = false,
    bool IsOffClass = false,
    bool RequiresOsty = false,
    bool RequiresMelody = false,
    bool RequiresOrbs = false,
    bool RequiresStarsOnly = false,
    bool IsBound = false,
    int GalvanizedDamage = 0,
    bool DamageEqualsCurrentBlock = false,
    bool CostReducedPerAttackPlayed = false,
    bool HitsEqualRemainingHand = false,
    bool GrantsColossus = false,
    int GainsFlameBarrier = 0,
    int ExtraReplayCount = 0,
    int GeneratesShivs = 0,
    int UpgradeDrawDelta = 0,
    int UpgradePowerDelta = 0,
    bool TargetRandomEnemy = false,
    int GainsUnmovable = 0,
    int AppliesSelfNoBlockTurns = 0,
    int TaintedAmount = 0,
    bool ReplacesHandWithRandomCards = false,
    bool TransformsHandAttacksToGiantRock = false,
    bool IsShivCard = false,
    bool GeneratesUpgradedShivs = false,
    bool GeneratesInkyShivs = false,
    int DiscardsSelectedHandCards = 0,
    bool DiscardsAllHand = false,
    bool DiscardsAllHandAndDrawsSame = false,
    bool DiscardsAllHandForShivs = false,
    bool RequiresTargetPoisoned = false,
    bool TriggersPoisonImmediately = false,
    bool BlockEqualsTotalEnemyPoison = false,
    int ConditionalSkillDrawBlock = 0,
    bool SetsHandFreeThisTurn = false,
    int GrantsFreeSkill = 0,
    int AppliesShadowmeld = 0,
    int AppliesBurstStacks = 0,
    bool CostReducedPerSkillPlayed = false,
    bool HitsEqualAttacksPlayedThisTurn = false,
    bool HitsEqualHandSkills = false,
    int DamageDecreasesPerHandCard = 0,
    bool StripsBlockAndArtifact = false,
    bool IsTempDexterity = false,
    int AppliesStrangle = 0,
    bool RepeatsOnKill = false,
    bool IsGrandFinale = false,
    int BlockNextTurnAmount = 0,
    int EnergyNextTurnAmount = 0,
    int DrawNextTurnAmount = 0,
    bool GrantsDoubleDamageNextTurn = false,
    bool GrantsRetainHand = false,
    bool GrantsWellLaidPlans = false,
    int AppliesAccelerant = 0,
    int AppliesAccuracy = 0,
    int AppliesPhantomBlades = 0,
    bool GrantsFanOfKnives = false,
    int AppliesEnvenom = 0,
    int AppliesCorrosiveWave = 0,
    int AppliesTrackingPercent = 0,
    int AppliesSpeedster = 0,
    int AppliesSerpentForm = 0,
    int ExhaustPileShivsCount = 0)
{
    public bool LeavesCycleAfterFirstPlay =>
        Category == CardCategory.Power || Dynamics.HasFlag(CardDynamics.Exhaust);

    public string FormatShortRoleTags()
    {
        var tags = new List<string>();
        if (Roles.HasFlag(CardRoles.AoE)) tags.Add("群体");
        else if (Roles.HasFlag(CardRoles.FrontloadDamage)) tags.Add("直伤");
        if (Roles.HasFlag(CardRoles.Block)) tags.Add("格挡");
        if (Roles.HasFlag(CardRoles.StrengthDown)) tags.Add("降攻");
        if (Roles.HasFlag(CardRoles.Weak)) tags.Add("虚弱");
        if (Roles.HasFlag(CardRoles.Vulnerable)) tags.Add("易伤");
        if (Roles.HasFlag(CardRoles.OtherDebuff)) tags.Add("负面");
        if (Roles.HasFlag(CardRoles.BuffScaling)) tags.Add("增益/成长");
        if (Roles.HasFlag(CardRoles.Draw)) tags.Add(DrawAmount > 0 ? $"过牌+{DrawAmount}" : "过牌");
        if (Roles.HasFlag(CardRoles.EnergyOrStars)) tags.Add("产费/星");
        if (Roles.HasFlag(CardRoles.Sly)) tags.Add("狡诈");
        if (Roles.HasFlag(CardRoles.DiscardSynergy)) tags.Add("弃牌联动");
        if (Roles.HasFlag(CardRoles.ExhaustSynergy)) tags.Add("消耗联动");
        if (Roles.HasFlag(CardRoles.ForgeOrStarsPayoff)) tags.Add("锻造/星核");
        if (Roles.HasFlag(CardRoles.OstyOrSummon)) tags.Add("召唤/Osty");
        if (Roles.HasFlag(CardRoles.Sustain)) tags.Add("续航");
        if (Dynamics.HasFlag(CardDynamics.Exhaust)) tags.Add("消耗");
        if (Dynamics.HasFlag(CardDynamics.Innate)) tags.Add("固有");
        if (Dynamics.HasFlag(CardDynamics.Retain)) tags.Add("保留");
        if (Dynamics.HasFlag(CardDynamics.Enchanted)) tags.Add("附魔");
        return tags.Count == 0 ? "常规" : string.Join("·", tags);
    }
}

public sealed record PotionSnapshot(
    string Id,
    string Title,
    string DescriptionText,
    bool IsActiveUsable,
    bool IsAutomatic,
    bool IsAoE = false,
    int Damage = 0,
    int Block = 0,
    int Heal = 0,
    int Draw = 0,
    int Energy = 0,
    int Strength = 0,
    int Dexterity = 0,
    int Vulnerable = 0,
    int Weak = 0,
    bool GrantsIntangibleOrBuffer = false,
    string Rarity = "Common",
    int StrengthDown = 0,
    int DamageReductionPercent = 0,
    int Thorns = 0,
    int Plating = 0,
    int Regen = 0,
    int Ritual = 0,
    int Clarity = 0,
    int Buffer = 0,
    int BlockNextTurn = 0,
    int Radiance = 0,
    int Poison = 0,
    int GeneratesUpgradedShivs = 0);

public interface IClairvoyantRng
{
    int NextInt(int minInclusive, int maxExclusive);
    IClairvoyantRng ForkForShuffle() => this;
    IClairvoyantRng Clone();
}

public sealed record CombatSnapshot(
    string EncounterId,
    int ActIndex,
    int Floor,
    int RoundNumber,
    int TurnNumber,
    int PlayerHp,
    int PlayerMaxHp,
    int PlayerBlock,
    int Energy,
    int MaxEnergy,
    int Stars,
    int BaseDrawPerTurn,
    PlayerDefensePowers PlayerPowers,
    IReadOnlyList<EnemyCombatSnapshot> Enemies,
    IReadOnlyList<CardSnapshot> DrawPile,
    IReadOnlyList<CardSnapshot> Hand,
    IReadOnlyList<CardSnapshot> DiscardPile,
    IReadOnlyList<CardSnapshot> ExhaustPile,
    string RoomTypeTag = "Monster",
    IReadOnlyList<PotionSnapshot>? Potions = null,
    string EncounterTitle = "",
    string CharacterTitle = "",
    IReadOnlyList<RelicSnapshot>? Relics = null,
    IReadOnlyList<PowerInfoSnapshot>? AllPlayerPowers = null,
    int PostCombatHeal = 0,
    int MaxPotionSlots = 3,
    int OstyHp = 0,
    int OstyMaxHp = 0,
    IReadOnlyList<OrbSnapshot>? Orbs = null,
    int OrbCapacity = 0,
    MapLookaheadSnapshot? MapLookahead = null,
    int WuppyHp = 0,
    int WuppyMaxHp = 0,
    int AscensionLevel = 0,
    bool IsFinalAct3Boss = true,
    bool ClairvoyantMode = false,
    IReadOnlyList<CardSnapshot>? ClairvoyantDrawStream = null,
    IReadOnlyList<int>? ClairvoyantRandomTargetIndices = null,
    int ClairvoyantDrawPileCount = -1,
    IClairvoyantRng? ClairvoyantShuffleRng = null,
    IClairvoyantRng? ClairvoyantCardSelectRng = null,
    IReadOnlyDictionary<string, IReadOnlyList<CardSnapshot>>? ClairvoyantPotionGeneratedCards = null,
    CardSnapshot? ClairvoyantInfernalBladeCard = null,
    IReadOnlyList<CardSnapshot>? ClairvoyantStokeCards = null)
{
    public IReadOnlyList<PotionSnapshot> SafePotions => Potions ?? Array.Empty<PotionSnapshot>();
    public IReadOnlyList<RelicSnapshot> SafeRelics => Relics ?? Array.Empty<RelicSnapshot>();
    public IReadOnlyList<PowerInfoSnapshot> SafePlayerPowers => AllPlayerPowers ?? Array.Empty<PowerInfoSnapshot>();
    public IReadOnlyList<OrbSnapshot> SafeOrbs => Orbs ?? Array.Empty<OrbSnapshot>();
    public IReadOnlyList<CardSnapshot> SafeClairvoyantDrawStream => ClairvoyantDrawStream ?? Array.Empty<CardSnapshot>();
    public IReadOnlyList<int> SafeClairvoyantRandomTargetIndices => ClairvoyantRandomTargetIndices ?? Array.Empty<int>();
}

public sealed record DefenseOutcome(
    int ExactHpLost,
    int EffectiveEndBlock,
    int TotalIncomingRaw,
    int DisintegrationDamage,
    int PlatingBonus,
    int FrostBonus,
    int BuffersConsumed,
    int Overblock,
    int OstyHpAbsorbed = 0,
    int DeathExplosionDamage = 0,
    int WuppyHpAbsorbed = 0,
    int HandPenaltyDamage = 0);

public sealed record PlannedCardAction(
    string CardTitle,
    string? TargetEnemyName,
    string CardId = "",
    int TargetEnemyIndex = -1,
    bool IsUpgraded = false);

public sealed record TurnPlanOption(
    string Tag,
    bool IsFullLethal,
    int ExpectedHpLost,
    int TotalDamageDealt,
    int EnemiesKilled,
    int RemainingEnergy,
    double ScalingValue,
    IReadOnlyList<PlannedCardAction> Steps,
    int ExpectedTwoTurnHpLost = -1,
    string? PreferredHeadbuttCardId = null);

public sealed record CombatSolutionSummary(
    DefenseOutcome CurrentDefenseIfEndNow,
    bool HandHasPlayableDraw,
    IReadOnlyList<string> PlayableDrawCardNames,
    IReadOnlyList<TurnPlanOption> RecommendedPlans,
    IReadOnlyList<string>? PotionSuggestions = null,
    IReadOnlyList<string>? ControlSuggestions = null,
    double EstimatedRemainingTurns = 3.0)
{
    public IReadOnlyList<string> SafePotionSuggestions => PotionSuggestions ?? Array.Empty<string>();
    public IReadOnlyList<string> SafeControlSuggestions => ControlSuggestions ?? Array.Empty<string>();
}
