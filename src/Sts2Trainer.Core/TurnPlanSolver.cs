using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core;

/// <summary>
/// Single-turn Beam Search solver (v3.5.0) with:
/// - Exact Poison vs Doom death timing (Poison kills before attack ignoring Block; Doom kills after enemy turn)
/// - 9-archetype EnemyTacticsClassifier mechanics (Sleep, Thorns, FullBlockStun, BreakBlockStun, Skittish/CurlUp,
///   PainfulStabs, Enrage/Curious, Reattach, MultiPhase Adaptable, DeathExplosion, Enemy Intangible)
/// - Relic counter simulation (Orichalcum, Pen Nib, Nunchaku, Shuriken, Kunai, Ornamental Fan, Pocketwatch, Art of War, Velvet Choker)
/// - Osty damage absorption layer & PostCombatHeal buffer & dynamic combat-state weights
/// - Draw-card info value coupled with remaining energy + DeckLookaheadAnalyzer Power synergy & Headbutt lookahead
/// - 4-tier PotionValueEvaluator EV model & collision-free dual-frontier Beam Search (Depth 10, Width 48)
/// </summary>
public static class TurnPlanSolver
{
    private const int BeamWidth = 48;
    private const int MaxDepth = 10;

    private struct RelicSimState
    {
        public bool HasOrichalcum;
        public bool HasPenNib;
        public int PenNibCounter; // 0..9 (9 means next attack is 2x!)
        public bool HasNunchaku;
        public int NunchakuCounter; // 0..9 (9 means next attack gives +1 energy!)
        public bool HasShuriken;
        public bool HasKunai;
        public bool HasOrnamentalFan;
        public bool HasLetterOpener;
        public bool HasPocketwatch;
        public bool HasArtOfWar;
        public bool HasVelvetChoker;
        public int AttacksPlayedThisTurn;
        public int SkillsPlayedThisTurn;
        public int CardsPlayedThisTurn;

        public static RelicSimState FromSnapshot(CombatSnapshot snap)
        {
            var r = new RelicSimState();
            foreach (RelicSnapshot relic in snap.SafeRelics)
            {
                string id = relic.Id.ToUpperInvariant();
                if (id.StartsWith("FAKE_", StringComparison.Ordinal)) continue;

                if (id == "ORICHALCUM") r.HasOrichalcum = true;
                else if (id == "PEN_NIB" || id.Contains("PEN_NIB"))
                {
                    r.HasPenNib = true;
                    r.PenNibCounter = relic.Counter >= 0 ? Math.Clamp(relic.Counter, 0, 9) : 0;
                }
                else if (id == "NUNCHAKU" || id.Contains("NUNCHAKU"))
                {
                    r.HasNunchaku = true;
                    r.NunchakuCounter = relic.Counter >= 0 ? Math.Clamp(relic.Counter, 0, 9) : 0;
                }
                else if (id == "SHURIKEN") r.HasShuriken = true;
                else if (id == "KUNAI") r.HasKunai = true;
                else if (id == "ORNAMENTAL_FAN") r.HasOrnamentalFan = true;
                else if (id == "LETTER_OPENER") r.HasLetterOpener = true;
                else if (id == "POCKETWATCH") r.HasPocketwatch = true;
                else if (id == "ART_OF_WAR") r.HasArtOfWar = true;
                else if (id == "VELVET_CHOKER") r.HasVelvetChoker = true;
            }
            return r;
        }
    }

    private sealed class SolverContext
    {
        public CombatSnapshot Snapshot = null!;
        public IReadOnlyList<CardSnapshot> PlayableHand = Array.Empty<CardSnapshot>();
        public IReadOnlyList<CardSnapshot> UnplayableHand = Array.Empty<CardSnapshot>();
        public DeckProfile DeckProfile = null!;
        public DrawPileLookahead DrawLookahead = null!;
        public EnemyTacticsProfile[] EnemyProfiles = Array.Empty<EnemyTacticsProfile>();
        public double EstimatedRemainingTurns;
        public double FutureDiscount;
        public double RacePressure;
        public int FreeHealBuffer;
        public double DefHpWeight;
        public double AggHpWeight;
        public bool HasMultiReattach;
        public bool RootPenNibReady;
        public bool RootPaelsLegionReady;
        public bool RootUnmovableReady;
        public bool HasChemicalX;
        public int SandpitStacks;
        public int EstimatedWitherDamage;
        public int NonHandDamageCards;
        public bool PlayerHasPassiveDamagePower;
        public bool ClairvoyantMode;
        public int ClairvoyantStreamStart;
        public int ClairvoyantStreamCount;
        public int InfernalBladeCardIndex = -1;
        public int StokeCardsStartIndex = -1;
        public int StokeCardsCount;
        public CombatTacticalProfile Profile = CombatTacticalProfile.Standard;
        public IReadOnlyList<int> ClairvoyantRandomTargetIndices = Array.Empty<int>();
    }

    private sealed class EnemySimState
    {
        public int Index;
        public string Name = "";
        public int InitialHp;
        public int InitialBlock;
        public int Hp;
        public int Block;
        public int Poison;
        public int Doom;
        public bool WasAlreadyVulnerable;
        public bool IsVulnerable;
        public bool WasAlreadyWeak;
        public bool IsWeak;
        public int AddedVulnerable;
        public int AddedWeak;
        public int AddedStrengthDown;
        public int AddedStrengthUp;
        public int Slippery;
        public int HardenedShell;
        public int HardToKillCap;
        public int Artifact;
        public int BackAttackSide;
        public bool HasDebilitate;
        public bool IsMinion;
        public bool HasBeenHit;
        public int FlutterStacks;
        public bool StunnedByFlutter;
        public bool StunnedByBreakBlock;
        public bool StunnedByHpThreshold;
        public EnemyCombatSnapshot Source = null!;
        public EnemyTacticsProfile Profile = null!;

        public EnemySimState Clone() => new()
        {
            Index = Index,
            Name = Name,
            InitialHp = InitialHp,
            InitialBlock = InitialBlock,
            Hp = Hp,
            Block = Block,
            Poison = Poison,
            Doom = Doom,
            WasAlreadyVulnerable = WasAlreadyVulnerable,
            IsVulnerable = IsVulnerable,
            WasAlreadyWeak = WasAlreadyWeak,
            IsWeak = IsWeak,
            AddedVulnerable = AddedVulnerable,
            AddedWeak = AddedWeak,
            AddedStrengthDown = AddedStrengthDown,
            AddedStrengthUp = AddedStrengthUp,
            Slippery = Slippery,
            HardenedShell = HardenedShell,
            HardToKillCap = HardToKillCap,
            Artifact = Artifact,
            BackAttackSide = BackAttackSide,
            HasDebilitate = HasDebilitate,
            IsMinion = IsMinion,
            HasBeenHit = HasBeenHit,
            FlutterStacks = FlutterStacks,
            StunnedByFlutter = StunnedByFlutter,
            StunnedByBreakBlock = StunnedByBreakBlock,
            StunnedByHpThreshold = StunnedByHpThreshold,
            Source = Source,
            Profile = Profile
        };

        /// <summary>
        /// Enemy dies BEFORE its own attack resolves (direct HP <= 0 or Poison >= HP).
        /// Poison ignores Block; Doom does NOT kill before enemy attacks!
        /// </summary>
        public bool IsDeadBeforeAttack =>
            CombatDamageCalculator.IsDeadBeforeAttack(Hp, Poison);

        /// <summary>
        /// Enemy is dead by the end of enemy turn (direct kill, Poison, or Doom).
        /// Note: ADAPTABLE multi-phase bosses are NOT truly dead when hitting 0 HP!
        /// </summary>
        public bool IsTrulyDeadByEndOfTurn =>
            !Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable) &&
            CombatDamageCalculator.IsDeadAfterEnemyTurn(Hp, Poison, Doom);

        /// <summary>
        /// For targeting/skipping enemy's own attack (an Adaptable boss hitting 0 HP pauses for phase transition).
        /// </summary>
        public bool SkipsEnemyAttack =>
            IsDeadBeforeAttack || StunnedByFlutter || StunnedByBreakBlock || StunnedByHpThreshold;
    }

    private sealed class SimNode
    {
        public ulong PlayedMask;
        public ulong UpgradedMask;
        public ulong InHandMask;
        public int DrawCursor;
        public int ActiveDarkEmbrace;
        public int ActiveViciousDraw;
        public bool PrimalForceActive;
        public bool PrimalForceUpgraded;
        public int RandomTargetCursor;
        public int CardSelectCursor;
        public ulong ExhaustedUnplayableMask;
        public bool TurnEnded;
        public int Energy;
        public int Stars;
        public int RemainingFreeAttacks;
        public int RemainingFreeCards;
        public bool CannotDrawMore;
        public bool PlayedBoundCardThisTurn;
        public bool PlayedSkillThisTurn;
        public bool PaelsLegionConsumed;
        public int RemainingUnmovableCharges;
        public bool AppliedNoBlockThisTurn;
        public bool HasTheGambit;
        public bool PlayedTheGambitThisTurn;
        public int AddedPlayerTainted;
        public int AddedCrimsonMantleSelfDamage;
        public int RemainingArtifact;
        public int AddedDazedToDraw;
        public int WitherCountdown;
        public int GeneratedWitherInHandCount;
        public bool AddedColossus;
        public int AddedFlameBarrier;
        public int EchoFormRemaining;
        public int CurrentFacing;
        public int Block;
        public int AddedPlating;
        public int AddedStrength;
        public int AddedDexterity;
        public int AddedIntangible;
        public int RemainingBuffer;
        public bool AddedRetainsBlock;
        public int AddedMaxEnergyPerTurn;
        public int FeedMaxHpGained;
        public int RemainingOstyHp;
        public int OstyDamageTakenInTurn;
        public int SelfHpLost;
        public int TotalDamageDealt;
        public double ScalingValue;
        public double TacticalBonus;
        // Intra-turn non-commutative trigger & doubler states
        public bool ActiveExhaustDraw;
        public int ActiveExhaustBlock;
        public int ActiveOnAttackBlock;
        public int ActiveOnCardPlayBlock;
        public int ActiveOnCardPlayDamage;
        public int ActiveRuptureStacks;
        public bool CardExhaustedInSim;
        public bool ExhaustedAllHandInSim;
        public bool ExhaustedNonAttacksInSim;
        public int ExhaustedSelectedCardsInSim;
        public int HandAttackCostReduction;
        public int BloodEnergyGained;
        public bool DoubleNextAttack;
        public bool DoubleNextSkill;
        public bool DoubleNextPower;
        public RelicSimState Relics;
        public EnemySimState[] Enemies = Array.Empty<EnemySimState>();
        public List<PlannedCardAction> Steps = new();

        // Cached detailed defense evaluation (lazily computed once per node)
        private DetailedDefenseOutcome? _cachedDetailedDefense;

        public int EffectiveKilledCount
        {
            get
            {
                bool allReattachDead = true;
                int reattachTotal = 0;
                foreach (EnemySimState e in Enemies)
                {
                    if (e.Profile.Has(EnemyTraitFlags.Reattach))
                    {
                        reattachTotal++;
                        if (!e.IsTrulyDeadByEndOfTurn) allReattachDead = false;
                    }
                }

                int killed = 0;
                foreach (EnemySimState e in Enemies)
                {
                    if (!e.IsTrulyDeadByEndOfTurn) continue;
                    if (reattachTotal >= 2 && e.Profile.Has(EnemyTraitFlags.Reattach) && !allReattachDead)
                    {
                        continue; // Partial kill on Reattach does NOT count as a real kill!
                    }
                    killed++;
                }
                return killed;
            }
        }

        public bool AllTrulyDead
        {
            get
            {
                if (Enemies.Length == 0) return false;
                bool hasNonMinion = Enemies.Any(e => !e.IsMinion);
                return hasNonMinion
                    ? Enemies.Where(e => !e.IsMinion).All(e => e.IsTrulyDeadByEndOfTurn)
                    : Enemies.All(e => e.IsTrulyDeadByEndOfTurn);
            }
        }

        public bool AllDeadBeforeAttack
        {
            get
            {
                if (Enemies.Length == 0) return false;
                bool hasNonMinion = Enemies.Any(e => !e.IsMinion);
                return hasNonMinion
                    ? Enemies.Where(e => !e.IsMinion).All(e => !e.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable) && e.IsDeadBeforeAttack)
                    : Enemies.All(e => !e.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable) && e.IsDeadBeforeAttack);
            }
        }

        public DetailedDefenseOutcome EvaluateDefenseDetailed(SolverContext ctx)
        {
            if (_cachedDetailedDefense != null) return _cachedDetailedDefense;

            CombatSnapshot root = ctx.Snapshot;
            var addedWeak = new Dictionary<int, int>();
            var addedStrDown = new Dictionary<int, int>();
            var addedStrUp = new Dictionary<int, int>();
            var poisonOverrides = new Dictionary<int, int>();
            var deadBeforeAttackSet = new HashSet<int>();
            var stunnedSet = new HashSet<int>();
            var newlyVulnSet = new HashSet<int>();
            int extraExplosionDmg = 0;

            foreach (EnemySimState e in Enemies)
            {
                poisonOverrides[e.Index] = e.Poison;
                if (e.IsDeadBeforeAttack)
                {
                    deadBeforeAttackSet.Add(e.Index);
                    if (e.Profile.Has(EnemyTraitFlags.DeathExplosion))
                    {
                        extraExplosionDmg += e.Profile.DeathExplosionDamage;
                    }
                }
                else if (e.StunnedByFlutter || e.StunnedByBreakBlock || e.StunnedByHpThreshold)
                {
                    stunnedSet.Add(e.Index);
                }

                if (!e.WasAlreadyWeak && e.IsWeak) addedWeak[e.Index] = 1;
                if (!e.WasAlreadyVulnerable && e.IsVulnerable) newlyVulnSet.Add(e.Index);
                if (e.AddedStrengthDown > 0) addedStrDown[e.Index] = e.AddedStrengthDown;
                if (e.AddedStrengthUp > 0) addedStrUp[e.Index] = e.AddedStrengthUp;
            }

            // If all non-minion bosses/enemies are directly killed (HP <= 0), remaining MinionPower enemies flee/die immediately.
            bool allNonMinionsDirectlyKilled = Enemies.Any(e => !e.IsMinion) &&
                Enemies.Where(e => !e.IsMinion).All(e => !e.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable) && e.Hp <= 0);
            if (allNonMinionsDirectlyKilled)
            {
                foreach (EnemySimState e in Enemies)
                {
                    if (e.IsMinion) deadBeforeAttackSet.Add(e.Index);
                }
            }

            // Ethereal cards in hand auto-exhaust at player turn end BEFORE Orichalcum & enemy attacks,
            // triggering FeelNoPainPower (ValueProp.Unpowered, unaffected by NoBlockPower).
            int endBlock = Block;
            if (!AllDeadBeforeAttack && ActiveExhaustBlock > 0)
            {
                int unplayedEthereal = CountUnplayedEtherealCards(
                    ctx, PlayedMask, InHandMask, ExhaustedAllHandInSim, ExhaustedNonAttacksInSim, ExhaustedSelectedCardsInSim, ExhaustedUnplayableMask);
                if (unplayedEthereal > 0)
                {
                    endBlock += unplayedEthereal * ActiveExhaustBlock;
                }
            }
            // Orichalcum is ValueProp.Unpowered, so it triggers at end of turn even under NoBlockPower!
            if (Relics.HasOrichalcum && endBlock == 0)
            {
                endBlock += 6;
            }

            PlayerDefensePowers effectivePlayerPowers = root.PlayerPowers with
            {
                Intangible = root.PlayerPowers.Intangible + AddedIntangible,
                Buffer = Math.Max(0, RemainingBuffer),
                HasTheGambit = HasTheGambit,
                CrimsonMantleSelfDamage = AllTrulyDead ? 0 : root.PlayerPowers.CrimsonMantleSelfDamage
            };

            // End-of-turn Status/Curse cards still in hand only trigger if combat doesn't end before player turn ends
            int handBlockable = 0;
            int handUnblockable = 0;
            if (!AllDeadBeforeAttack)
            {
                ComputeUnplayedHandPenalties(ctx, PlayedMask, InHandMask, out handBlockable, out handUnblockable, out _, ExhaustedUnplayableMask);
                if (GeneratedWitherInHandCount > 0)
                {
                    handBlockable += GeneratedWitherInHandCount * ctx.EstimatedWitherDamage;
                }
            }

            DetailedDefenseOutcome d = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
                currentBlock: endBlock,
                playerPowers: effectivePlayerPowers,
                enemies: root.Enemies,
                addedPlating: AddedPlating,
                addedEnemyWeak: addedWeak,
                addedEnemyStrengthDown: addedStrDown,
                deadEnemyIndices: deadBeforeAttackSet,
                ostyHp: Math.Max(0, RemainingOstyHp),
                enemyPoisonOverrides: poisonOverrides,
                stunnedEnemyIndices: stunnedSet,
                addedEnemyStrength: addedStrUp,
                extraExplosionDamage: extraExplosionDmg,
                wuppyHp: Math.Max(0, root.WuppyHp),
                endOfTurnBlockableHandDamage: handBlockable,
                endOfTurnUnblockableHandHpLoss: handUnblockable,
                effectiveFacingOverride: CurrentFacing != 0 ? CurrentFacing : null,
                newlyVulnerableEnemyIndices: newlyVulnSet,
                addedColossus: AddedColossus,
                addedPlayerTainted: AddedPlayerTainted,
                addedCrimsonMantleSelfDamage: AllTrulyDead ? 0 : AddedCrimsonMantleSelfDamage);

            // Include immediate self-HP loss (e.g. Thorns unblocked recoil or Bloodletting) & intra-turn Osty absorption
            if (SelfHpLost > 0 || OstyDamageTakenInTurn > 0)
            {
                d = d with
                {
                    Outcome = d.Outcome with
                    {
                        ExactHpLost = d.Outcome.ExactHpLost + SelfHpLost,
                        OstyHpAbsorbed = d.Outcome.OstyHpAbsorbed + OstyDamageTakenInTurn
                    }
                };
            }

            // TheGambitPower kills the player instantly on ANY unblocked powered attack HP damage!
            if (HasTheGambit && d.UnblockedAttackDamage > 0)
            {
                d = d with
                {
                    Outcome = d.Outcome with
                    {
                        ExactHpLost = Math.Max(d.Outcome.ExactHpLost, ctx.Snapshot.PlayerHp)
                    }
                };
            }

            _cachedDetailedDefense = d;
            return d;
        }

        public DefenseOutcome EvaluateDefense(SolverContext ctx) => EvaluateDefenseDetailed(ctx).Outcome;
    }

    public static CombatSolutionSummary Solve(CombatSnapshot snapshot, CombatTacticalProfile? profile = null)
        => SolveInternalWithNode(snapshot, isNestedRollout: false, profile: profile).Summary;

    private static CombatSolutionSummary SolveInternal(
        CombatSnapshot snapshot,
        bool isNestedRollout,
        CombatTacticalProfile? profile = null,
        int? customMaxDepth = null,
        int? customBeamWidth = null)
        => SolveInternalWithNode(snapshot, isNestedRollout, profile, customMaxDepth, customBeamWidth).Summary;

    private static (CombatSolutionSummary Summary, SimNode? BestDefNode, SolverContext Ctx) SolveInternalWithNode(
        CombatSnapshot snapshot,
        bool isNestedRollout,
        CombatTacticalProfile? profile = null,
        int? customMaxDepth = null,
        int? customBeamWidth = null)
    {
        CombatTacticalProfile effProfile = (profile ?? CombatTacticalProfile.Standard).ResolveForRound(snapshot.RoundNumber);
        EnemyTacticsProfile[] enemyProfiles = snapshot.Enemies
            .Select(EnemyTacticsClassifier.Classify)
            .ToArray();

        RelicSimState rootRelics = RelicSimState.FromSnapshot(snapshot);
        int rootExhaustBlock = snapshot.SafePlayerPowers
            .Where(p => EnemyTacticsClassifier.NormalizePowerId(p.Id).Contains("FEEL_NO_PAIN"))
            .Sum(p => Math.Max(0, p.Amount));
        int baselineEtherealBlock = rootExhaustBlock > 0
            ? snapshot.Hand.Count(c => c.Dynamics.HasFlag(CardDynamics.Ethereal)) * rootExhaustBlock
            : 0;
        int baselineStartBlock = snapshot.PlayerBlock + baselineEtherealBlock;
        if (baselineStartBlock == 0 && rootRelics.HasOrichalcum)
        {
            baselineStartBlock += 6;
        }

        // Enthralled ("受惑"): while it sits in hand, Enthralled.ShouldPlay() marks every other card
        // IsPlayable=false until Enthralled is played first. Include normal Attack/Skill/Power cards
        // in playableHand so the solver sees the full turn unlocked by playing Enthralled first
        // (FindForcedMustPlayIndex still enforces playing Enthralled before anything else).
        bool hasPlayableMustPlayFirst = snapshot.Hand.Any(c =>
            c.MustPlayFirst && c.IsPlayable && !c.Dynamics.HasFlag(CardDynamics.Unplayable));

        List<CardSnapshot> playableHand = snapshot.Hand
            .Where(c => !c.Dynamics.HasFlag(CardDynamics.Unplayable) &&
                        (c.IsPlayable ||
                         (hasPlayableMustPlayFirst && !c.MustPlayFirst &&
                          c.Category is CardCategory.Attack or CardCategory.Skill or CardCategory.Power)))
            .Take(12)
            .ToList();
        var playableSet = new HashSet<CardSnapshot>(playableHand, ReferenceEqualityComparer.Instance);
        List<CardSnapshot> unplayableHand = snapshot.Hand
            .Where(c => !playableSet.Contains(c))
            .ToList();

        int baseHandBlockable = 0;
        int baseHandUnblockable = 0;
        ComputeHandPenaltiesForAll(snapshot.Hand, out baseHandBlockable, out baseHandUnblockable);

        DetailedDefenseOutcome baselineDetailed = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            baselineStartBlock,
            snapshot.PlayerPowers,
            snapshot.Enemies,
            ostyHp: snapshot.OstyHp,
            wuppyHp: snapshot.WuppyHp,
            endOfTurnBlockableHandDamage: baseHandBlockable,
            endOfTurnUnblockableHandHpLoss: baseHandUnblockable);
        DefenseOutcome baselineDefense = baselineDetailed.Outcome;
        if (snapshot.PlayerPowers.HasTheGambit && baselineDetailed.UnblockedAttackDamage > 0)
        {
            baselineDefense = baselineDefense with
            {
                ExactHpLost = Math.Max(baselineDefense.ExactHpLost, snapshot.PlayerHp)
            };
        }

        var drawNames = snapshot.Hand
            .Where(c => c.IsPlayable && c.Roles.HasFlag(CardRoles.Draw) &&
                        CanAfford(c, snapshot.Energy, snapshot.Stars, false,
                            snapshot.PlayerPowers.FreeAttackStacks, snapshot.PlayerPowers.FreeCardStacks))
            .Select(c => c.Title)
            .Distinct()
            .ToList();

        double estimatedRemainingTurns = EstimateRemainingTurns(snapshot, enemyProfiles);
        double futureDiscount = ComputeDiscountSum(Math.Max(0.0, estimatedRemainingTurns - 1.0), gamma: 0.85);
        DeckProfile deckProfile = DeckLookaheadAnalyzer.ScanDeck(snapshot);
        DrawPileLookahead drawLookahead = DeckLookaheadAnalyzer.AnalyzeDrawPile(snapshot);
        double racePressure = EnemyTacticsClassifier.ComputeRacePressure(snapshot.Enemies, snapshot.SafePlayerPowers);

        double hpRatio = snapshot.PlayerMaxHp > 0 ? (double)snapshot.PlayerHp / snapshot.PlayerMaxHp : 1.0;
        // PostCombatHeal (e.g. Burning Blood +6) triggers ONCE per combat, NOT every turn!
        // Only discount recoverable chip damage when the fight is nearly over (<= 2.2 turns) and NOT a Boss fight.
        int freeHealBuffer = (snapshot.PostCombatHeal > 0 &&
                              snapshot.RoomTypeTag != "Boss" &&
                              estimatedRemainingTurns <= 2.2 &&
                              hpRatio >= 0.55 &&
                              snapshot.PlayerHp > 24)
            ? Math.Min(snapshot.PostCombatHeal, 6)
            : 0;

        // Dynamic combat-state defense weights + t+1 draw-pile block-drought lookahead
        double hpUrgency = hpRatio < 0.30 ? 1.60 : hpRatio < 0.50 ? 1.28 : hpRatio > 0.80 ? 0.92 : 1.0;
        double nextTurnDroughtMult = (drawLookahead.NextTurnBlockDeficit && estimatedRemainingTurns >= 2.0) ? 1.16 : 1.0;
        double raceDiscount = Math.Max(0.74, 1.0 - racePressure * 0.24);
        bool mildBossStandardShift = snapshot.RoomTypeTag == "Boss" && effProfile.Name == "Standard" && hpRatio >= 0.55;
        double defHpWeight = 4.35 * hpUrgency * nextTurnDroughtMult * raceDiscount * effProfile.DefHpWeightMult * (mildBossStandardShift ? 0.90 : 1.0);
        double aggHpWeight = 1.45 * (hpRatio < 0.35 ? 1.35 : 1.0) * raceDiscount;
        if (mildBossStandardShift)
        {
            effProfile = effProfile with { DmgWeightMult = 1.12, ScalingWeightMult = 1.10 };
        }

        int reattachCount = enemyProfiles.Count(p => p.Has(EnemyTraitFlags.Reattach));
        int sandpitStacks = 0;
        foreach (PowerInfoSnapshot p in snapshot.SafePlayerPowers)
        {
            if (p.Id.ToUpperInvariant().Contains("SANDPIT")) sandpitStacks = Math.Max(sandpitStacks, p.Amount);
        }
        foreach (EnemyCombatSnapshot e in snapshot.Enemies)
        {
            foreach (PowerInfoSnapshot p in e.SafePowers)
            {
                if (p.Id.ToUpperInvariant().Contains("SANDPIT")) sandpitStacks = Math.Max(sandpitStacks, p.Amount);
            }
        }

        int maxWitherDmg = 0;
        foreach (CardSnapshot c in snapshot.Hand.Concat(snapshot.DrawPile).Concat(snapshot.DiscardPile))
        {
            if (c.Id.Equals("WITHER", StringComparison.OrdinalIgnoreCase) && c.EndOfTurnSelfDamage > maxWitherDmg)
            {
                maxWitherDmg = c.EndOfTurnSelfDamage;
            }
        }
        int estimatedWitherDmg = maxWitherDmg > 0
            ? maxWitherDmg
            : 3 + Math.Min(4, Math.Max(0, snapshot.RoundNumber - 1) / 3);

        int initialPlayableCount = playableHand.Count;
        bool clairvoyantMode = snapshot.ClairvoyantMode;
        IReadOnlyList<CardSnapshot> expandedCards = playableHand;
        int clairvoyantStreamCount = 0;
        int infernalBladeCardIndex = -1;
        int stokeCardsStartIndex = -1;
        int stokeCardsCount = 0;
        bool hasStokeClairvoyant = clairvoyantMode &&
                                   snapshot.ClairvoyantStokeCards is { Count: > 0 } &&
                                   playableHand.Any(c => c.ReplacesHandWithRandomCards);
        if (clairvoyantMode && (snapshot.SafeClairvoyantDrawStream.Count > 0 || snapshot.ClairvoyantInfernalBladeCard != null || hasStokeClairvoyant))
        {
            int streamCap = isNestedRollout ? 8 : 18;
            int maxAdd = Math.Max(0, Math.Min(streamCap, Math.Min(snapshot.SafeClairvoyantDrawStream.Count, 54 - initialPlayableCount)));
            var combined = new List<CardSnapshot>(initialPlayableCount + maxAdd + 10);
            combined.AddRange(playableHand);
            for (int k = 0; k < maxAdd; k++)
            {
                combined.Add(snapshot.SafeClairvoyantDrawStream[k]);
            }
            clairvoyantStreamCount = maxAdd;
            if (snapshot.ClairvoyantInfernalBladeCard != null && combined.Count < 60 &&
                playableHand.Any(c => c.Id.Equals("INFERNAL_BLADE", StringComparison.OrdinalIgnoreCase)))
            {
                infernalBladeCardIndex = combined.Count;
                combined.Add(snapshot.ClairvoyantInfernalBladeCard);
            }
            if (hasStokeClairvoyant && snapshot.ClairvoyantStokeCards != null && combined.Count < 64)
            {
                stokeCardsStartIndex = combined.Count;
                int maxStokeAdd = Math.Min(snapshot.ClairvoyantStokeCards.Count, 64 - combined.Count);
                for (int sk = 0; sk < maxStokeAdd; sk++)
                {
                    combined.Add(snapshot.ClairvoyantStokeCards[sk]);
                }
                stokeCardsCount = maxStokeAdd;
            }
            expandedCards = combined;
        }

        var ctx = new SolverContext
        {
            Snapshot = snapshot,
            PlayableHand = expandedCards,
            UnplayableHand = unplayableHand,
            DeckProfile = deckProfile,
            DrawLookahead = drawLookahead,
            EnemyProfiles = enemyProfiles,
            EstimatedRemainingTurns = estimatedRemainingTurns,
            FutureDiscount = futureDiscount,
            RacePressure = racePressure,
            FreeHealBuffer = freeHealBuffer,
            DefHpWeight = defHpWeight,
            AggHpWeight = aggHpWeight,
            HasMultiReattach = reattachCount >= 2,
            RootPenNibReady = rootRelics.HasPenNib && rootRelics.PenNibCounter >= 9,
            RootPaelsLegionReady = snapshot.PlayerPowers.PaelsLegionReady,
            RootUnmovableReady = snapshot.PlayerPowers.UnmovableRemaining > 0,
            HasChemicalX = snapshot.SafeRelics.Any(r =>
                !r.Id.StartsWith("FAKE_", StringComparison.OrdinalIgnoreCase) &&
                r.Id.Contains("CHEMICAL_X", StringComparison.OrdinalIgnoreCase)),
            SandpitStacks = sandpitStacks,
            EstimatedWitherDamage = estimatedWitherDmg,
            NonHandDamageCards = snapshot.DrawPile.Concat(snapshot.DiscardPile).Count(CardSelectionScorer.IsCombatDamageSource),
            PlayerHasPassiveDamagePower = snapshot.SafeOrbs.Count > 0 || snapshot.SafePlayerPowers.Any(p =>
            {
                string u = p.Id.ToUpperInvariant();
                return u.Contains("COMBUST") || u.Contains("THORNS") || u.Contains("NOXIOUS_FUMES") ||
                       u.Contains("JUGGERNAUT") || u.Contains("THOUSAND_CUTS") || u.Contains("OMEGA") ||
                       u.Contains("CALTROPS");
            }),
            ClairvoyantMode = clairvoyantMode,
            ClairvoyantStreamStart = initialPlayableCount,
            ClairvoyantStreamCount = clairvoyantStreamCount,
            InfernalBladeCardIndex = infernalBladeCardIndex,
            StokeCardsStartIndex = stokeCardsStartIndex,
            StokeCardsCount = stokeCardsCount,
            Profile = effProfile,
            ClairvoyantRandomTargetIndices = clairvoyantMode
                ? snapshot.SafeClairvoyantRandomTargetIndices
                : Array.Empty<int>()
        };

        if (initialPlayableCount == 0 || snapshot.Enemies.Count == 0)
        {
            if (isNestedRollout)
            {
                var emptyNested = new CombatSolutionSummary(baselineDefense, false, Array.Empty<string>(), Array.Empty<TurnPlanOption>(), Array.Empty<string>(), Array.Empty<string>(), Math.Round(estimatedRemainingTurns, 1));
                return (emptyNested, CreateRootNode(snapshot, enemyProfiles, 0), ctx);
            }
            List<string> emptyPotions = PotionValueEvaluator.BuildSuggestions(snapshot, Array.Empty<TurnPlanOption>(), baselineDefense, estimatedRemainingTurns, effProfile);
            List<string> emptyControls = EvaluateDeckControlSuggestions(snapshot, drawNames.Count > 0, drawLookahead);
            var emptySum = new CombatSolutionSummary(baselineDefense, drawNames.Count > 0, drawNames, Array.Empty<TurnPlanOption>(), emptyPotions, emptyControls, Math.Round(estimatedRemainingTurns, 1));
            return (emptySum, CreateRootNode(snapshot, enemyProfiles, initialPlayableCount), ctx);
        }

        SimNode rootNode = CreateRootNode(snapshot, enemyProfiles, initialPlayableCount);
        var allCandidates = new List<SimNode> { rootNode };
        var frontier = new List<SimNode> { rootNode };
        int maxDepth = customMaxDepth ?? (isNestedRollout ? 7 : (ctx.ClairvoyantMode ? 14 : MaxDepth));
        int beamWidth = customBeamWidth ?? (isNestedRollout ? 10 : (ctx.ClairvoyantMode ? 36 : BeamWidth));

        for (int depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
        {
            var nextDefMap = new Dictionary<string, SimNode>();
            var nextAggMap = new Dictionary<string, SimNode>();

            foreach (SimNode node in frontier)
            {
                // Only prune expansion when all enemies are ALREADY dead before attacking (direct kill / Poison)
                // AND there is no unblocked death-explosion damage remaining to block.
                // If an enemy will only die to Doom AFTER attacking, we MUST keep expanding to play Block / direct lethal!
                bool lethalAndSafe = node.AllDeadBeforeAttack &&
                                     !(node.Enemies.Any(e => e.IsDeadBeforeAttack && e.Profile.Has(EnemyTraitFlags.DeathExplosion)) &&
                                       node.EvaluateDefense(ctx).ExactHpLost > 0);
                if (lethalAndSafe || node.TurnEnded)
                {
                    continue;
                }

                // Velvet Choker hard cap: 6 cards per turn
                if (node.Relics.HasVelvetChoker && node.Relics.CardsPlayedThisTurn >= 6)
                {
                    continue;
                }

                // SlothPower / RingingPower player-level card play cap for this turn
                if (snapshot.PlayerPowers.CardPlayLimitRemaining >= 0 &&
                    node.Relics.CardsPlayedThisTurn >= snapshot.PlayerPowers.CardPlayLimitRemaining)
                {
                    continue;
                }

                // Normality / Sloth in-hand card play limit (e.g. max 3 cards per turn while Normality is in hand)
                int inHandCardCap = GetActiveInHandCardCap(ctx, node.PlayedMask, node.InHandMask, node.ExhaustedUnplayableMask);
                if (inHandCardCap > 0 && node.Relics.CardsPlayedThisTurn >= inHandCardCap)
                {
                    continue;
                }

                // Enthralled: if an unplayed MustPlayFirst card exists in hand, only that card may be played next
                int forcedIdx = FindForcedMustPlayIndex(ctx, node.PlayedMask, node.InHandMask);

                for (int i = 0; i < expandedCards.Count; i++)
                {
                    if ((node.InHandMask & (1UL << i)) == 0 || (node.PlayedMask & (1UL << i)) != 0)
                    {
                        continue;
                    }
                    if (forcedIdx >= 0 && i != forcedIdx)
                    {
                        continue;
                    }

                    CardSnapshot card = expandedCards[i];
                    if (card.Dynamics.HasFlag(CardDynamics.Unplayable) ||
                        (i >= ctx.ClairvoyantStreamStart && !card.IsPlayable))
                    {
                        continue;
                    }
                    // ChainsOfBinding (Queen): at most ONE Bound-afflicted card may be played per turn!
                    if (card.IsBound && node.PlayedBoundCardThisTurn)
                    {
                        continue;
                    }
                    // SmoggyPower: after playing 1 Skill card, all remaining Skill cards become Smog (unplayable) this turn
                    if (snapshot.PlayerPowers.SmoggyActive && card.Category == CardCategory.Skill && node.PlayedSkillThisTurn)
                    {
                        continue;
                    }
                    // HARD SELF-SUICIDE GUARD: Self-HP loss (Offering / Hemokinesis / Bloodletting / Brand) resolves BEFORE
                    // the card's attack/draw resolves — playing it when SelfHpLost >= PlayerHp is instant self-death!
                    int cardImmediateSelfHp = (card.Category == CardCategory.Power && card.PerTurnSelfHpLoss > 0)
                        ? 0
                        : Math.Max(0, card.SelfHpLoss);
                    if (cardImmediateSelfHp > 0 && node.SelfHpLost + cardImmediateSelfHp >= snapshot.PlayerHp)
                    {
                        continue;
                    }
                    if (card.GalvanizedDamage > 0 && node.RemainingBuffer <= 0)
                    {
                        int unblockedGalv = Math.Max(0, card.GalvanizedDamage - node.Block);
                        if (node.SelfHpLost + unblockedGalv >= snapshot.PlayerHp)
                        {
                            continue;
                        }
                    }

                    bool newlyUpgraded = !card.IsUpgraded && (node.UpgradedMask & (1UL << i)) != 0;
                    bool transformedToGiantRock = node.PrimalForceActive &&
                                                  card.Category == CardCategory.Attack &&
                                                  !card.Id.Equals("GIANT_ROCK", StringComparison.OrdinalIgnoreCase);
                    if (!CanAfford(card, node.Energy, node.Stars, newlyUpgraded, node.RemainingFreeAttacks, node.RemainingFreeCards, node.HandAttackCostReduction, node.Relics.AttacksPlayedThisTurn, transformedToGiantRock))
                    {
                        continue;
                    }

                    if (transformedToGiantRock || (card.RequiresEnemyTarget && !card.TargetAllEnemies))
                    {
                        foreach (EnemySimState enemy in node.Enemies)
                        {
                            if (enemy.Hp <= 0) continue;
                            // Skip enemies already dead before attack unless they have Adaptable? If Hp <= 0 already skipped.
                            if (enemy.IsDeadBeforeAttack) continue;
                            SimNode child = ApplyCard(node, card, i, enemy.Index, ctx, expandedCards);
                            AddIfBest(nextDefMap, nextAggMap, child, ctx);
                        }
                    }
                    else
                    {
                        SimNode child = ApplyCard(node, card, i, targetEnemyIndex: -1, ctx, expandedCards);
                        AddIfBest(nextDefMap, nextAggMap, child, ctx);
                    }
                }
            }

            if (nextDefMap.Count == 0 && nextAggMap.Count == 0)
            {
                break;
            }

            var topDef = nextDefMap.Values
                .OrderByDescending(n => ScoreDefensive(n, ctx))
                .Take(beamWidth / 2)
                .ToList();
            var topAgg = nextAggMap.Values
                .OrderByDescending(n => ScoreAggressive(n, ctx))
                .Take(beamWidth / 2)
                .ToList();

            var merged = new List<SimNode>(topDef.Count + topAgg.Count);
            var seen = new HashSet<SimNode>(ReferenceEqualityComparer.Instance);
            foreach (SimNode n in topDef) if (seen.Add(n)) merged.Add(n);
            foreach (SimNode n in topAgg) if (seen.Add(n)) merged.Add(n);

            allCandidates.AddRange(merged);
            frontier = merged;
        }

        SimNode bestDefForNested = allCandidates.OrderByDescending(n => ScoreDefensive(n, ctx)).First();
        List<TurnPlanOption> plans = (!isNestedRollout && ctx.ClairvoyantMode)
            ? SelectTwoTurnClairvoyantPlans(allCandidates, ctx)
            : SelectParetoPlans(allCandidates, ctx);
        if (isNestedRollout)
        {
            var nestedSum = new CombatSolutionSummary(baselineDefense, false, Array.Empty<string>(), plans, Array.Empty<string>(), Array.Empty<string>(), Math.Round(estimatedRemainingTurns, 1));
            return (nestedSum, bestDefForNested, ctx);
        }
        List<string> potionTips = PotionValueEvaluator.BuildSuggestions(snapshot, plans, baselineDefense, estimatedRemainingTurns, effProfile);
        List<string> controlTips = EvaluateDeckControlSuggestions(snapshot, drawNames.Count > 0, drawLookahead);
        var fullSum = new CombatSolutionSummary(baselineDefense, drawNames.Count > 0, drawNames, plans, potionTips, controlTips, Math.Round(estimatedRemainingTurns, 1));
        return (fullSum, bestDefForNested, ctx);
    }

    public static List<string> EvaluateDeckControlSuggestions(
        CombatSnapshot snap,
        bool handHasPlayableDraw,
        DrawPileLookahead? lookahead = null)
    {
        lookahead ??= DeckLookaheadAnalyzer.AnalyzeDrawPile(snap);
        var tips = new List<string>();
        var playable = snap.Hand.Where(c => c.IsPlayable && CanAfford(c, snap.Energy, snap.Stars)).ToList();

        foreach (CardSnapshot card in playable)
        {
            if (tips.Count >= 3) break;
            string desc = card.DescriptionText;
            string lower = desc.ToLowerInvariant();

            // 1. Discard-pile top-deck / fetch (e.g. Headbutt, Hologram, Rebound)
            bool touchesDiscard = desc.Contains("弃牌堆") || lower.Contains("discard pile");
            if (touchesDiscard && (desc.Contains("牌堆顶") || desc.Contains("放入手牌") || desc.Contains("回到手牌") || lower.Contains("top of your draw") || lower.Contains("into your hand")))
            {
                if (snap.DiscardPile.Count == 0)
                {
                    tips.Add($"控牌【{card.Title}】: 弃牌堆为空，建议先打出想置顶的关键牌再用");
                }
                else
                {
                    bool toHand = desc.Contains("手牌") || lower.Contains("hand");
                    // Fix: When top-decking for NEXT turn (no immediate draw), evaluate draw-pile defense/offense deficit
                    // instead of blindly using THIS turn's incoming damage!
                    bool needDef = (toHand || handHasPlayableDraw)
                        ? snap.Enemies.Any(e => e.TotalRawAttackDamage > snap.PlayerBlock)
                        : lookahead.NextTurnBlockDeficit;
                    bool needAtk = !toHand && !handHasPlayableDraw && lookahead.NextTurnAttackDeficit;

                    var picks = snap.DiscardPile
                        .Where(c => c.Category is not (CardCategory.Status or CardCategory.Curse))
                        .GroupBy(c => c.Title)
                        .Select(g => g.First())
                        .OrderByDescending(c => ScoreControlKeepTarget(c, needDef, needAtk))
                        .Take(2)
                        .Select(c => c.Title)
                        .ToList();
                    if (picks.Count > 0)
                    {
                        string reason = toHand
                            ? "优先捞回"
                            : handHasPlayableDraw
                                ? "优先置顶(配合过牌本回合上手)"
                                : lookahead.NextTurnBlockDeficit
                                    ? "抽牌堆缺防，优先置顶供下回合"
                                    : "优先置顶供下回合";
                        tips.Add($"控牌【{card.Title}】: {reason} → {string.Join(" / ", picks)}");
                    }
                }
                continue;
            }

            // 2. Draw-pile tutor / search (e.g. Seek, Secret Technique)
            bool tutorsDraw = (desc.Contains("抽牌堆") && (desc.Contains("选择") || desc.Contains("放入手牌"))) ||
                              (lower.Contains("draw pile") && lower.Contains("into your hand"));
            if (tutorsDraw && snap.DrawPile.Count > 0)
            {
                bool needDef = snap.Enemies.Any(e => e.TotalRawAttackDamage > snap.PlayerBlock + 5);
                var picks = snap.DrawPile
                    .Where(c => c.Category is not (CardCategory.Status or CardCategory.Curse))
                    .GroupBy(c => c.Title)
                    .Select(g => g.First())
                    .OrderByDescending(c => ScoreControlKeepTarget(c, needDef, needAttack: false))
                    .Take(2)
                    .Select(c => c.Title)
                    .ToList();
                if (picks.Count > 0)
                {
                    tips.Add($"控牌【{card.Title}】: 检索优先找 → {string.Join(" / ", picks)}");
                }
                continue;
            }

            // 3. Manual discard from hand (e.g. Acrobatics, Survivor, Prepared)
            bool manualDiscard = (desc.Contains("丢弃") || desc.Contains("弃置") || lower.Contains("discard")) &&
                                 !desc.Contains("弃牌堆") && !desc.Contains("所有手牌") && !lower.Contains("discard pile");
            if (manualDiscard && snap.Hand.Count > 1)
            {
                var others = snap.Hand.Where(c => !ReferenceEquals(c, card)).ToList();
                var targets = others
                    .OrderByDescending(ScoreDiscardPriority)
                    .Take(2)
                    .Select(c => c.Roles.HasFlag(CardRoles.Sly) ? $"{c.Title}(触发狡诈!)" : c.Title)
                    .Distinct()
                    .ToList();
                if (targets.Count > 0)
                {
                    tips.Add($"控牌【{card.Title}】: 优先丢弃 → {string.Join(" / ", targets)}");
                }
                continue;
            }

            // 4. Manual exhaust from hand (e.g. Burning Pact, True Grit+, Recycle)
            bool manualExhaust = (desc.Contains("消耗一张") || desc.Contains("消耗 1 张") || desc.Contains("选择一张手牌消耗") || lower.Contains("exhaust a card")) &&
                                 !desc.Contains("所有手牌");
            if (manualExhaust && snap.Hand.Count > 1)
            {
                var others = snap.Hand.Where(c => !ReferenceEquals(c, card)).ToList();
                var targets = others
                    .OrderByDescending(ScoreExhaustPriority)
                    .Take(2)
                    .Select(c => c.Category is CardCategory.Status or CardCategory.Curse ? $"{c.Title}(清垃圾)" : c.Title)
                    .Distinct()
                    .ToList();
                if (targets.Count > 0)
                {
                    tips.Add($"控牌【{card.Title}】: 优先消耗瘦身 → {string.Join(" / ", targets)}");
                }
                continue;
            }

            // 5. Single-card hand upgrade (e.g. unupgraded Armaments)
            if (card.UpgradesOneHand && snap.Hand.Count > 1)
            {
                bool needDef = snap.Enemies.Any(e => e.TotalRawAttackDamage > snap.PlayerBlock + 4);
                var candidates = snap.Hand
                    .Where(c => !ReferenceEquals(c, card) && !c.IsUpgraded && c.Category is not (CardCategory.Status or CardCategory.Curse))
                    .OrderByDescending(c => ScoreInHandUpgradeTarget(c, needDef))
                    .Take(2)
                    .Select(c => c.Title)
                    .Distinct()
                    .ToList();
                if (candidates.Count > 0)
                {
                    tips.Add($"控牌【{card.Title}】: 优先升级 → {string.Join(" / ", candidates)}");
                }
                continue;
            }

            // 6. Scry / Foresee
            if (desc.Contains("预见") || lower.Contains("scry"))
            {
                tips.Add($"控牌【{card.Title}】: 预见优先弃掉状态/诅咒与低效基础打击防御，保留核心引擎与保命牌");
            }
        }

        return tips;
    }

    private static double ScoreControlKeepTarget(CardSnapshot c, bool needDefense, bool needAttack = false)
    {
        double s = 10.0;
        if (c.Category == CardCategory.Power) s += 16.0;
        if (c.Roles.HasFlag(CardRoles.Draw) || c.Roles.HasFlag(CardRoles.EnergyOrStars)) s += 14.0;
        if (needDefense && (c.Roles.HasFlag(CardRoles.Block) || c.EffectiveBlock > 0 || c.Roles.HasFlag(CardRoles.Weak) || c.Roles.HasFlag(CardRoles.StrengthDown))) s += 18.0;
        if (needAttack && (c.Category == CardCategory.Attack || c.BaseDamage >= 10)) s += 14.0;
        if (c.Roles.HasFlag(CardRoles.Vulnerable) || c.Roles.HasFlag(CardRoles.BuffScaling)) s += 12.0;
        if (c.Roles.HasFlag(CardRoles.AoE)) s += 10.0;
        if (c.BaseDamage >= 12) s += 8.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) || c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) s -= 12.0;
        return s;
    }

    private static double ScoreDiscardPriority(CardSnapshot c)
    {
        if (c.Roles.HasFlag(CardRoles.Sly)) return 100.0;
        if (c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable)) return 85.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return 45.0;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return 40.0;
        return 10.0;
    }

    private static double ScoreExhaustPriority(CardSnapshot c)
    {
        if (c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable)) return 95.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return 60.0;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return 55.0;
        return 10.0;
    }

    private static double ScoreInHandUpgradeTarget(CardSnapshot c, bool needDefenseNow)
    {
        double s = ScoreControlKeepTarget(c, needDefenseNow);
        if (c.UpgradeCostDelta < 0) s += 20.0;
        if (c.UpgradeBlockDelta > 0 && needDefenseNow) s += c.UpgradeBlockDelta * 3.0;
        if (c.UpgradeDamageDelta > 0) s += c.UpgradeDamageDelta * 1.5;
        return s;
    }

    public static double EstimateRemainingTurns(CombatSnapshot snap, EnemyTacticsProfile[]? profiles = null)
    {
        int totalEnemyHp = 0;
        bool hasAdaptable = false;
        for (int i = 0; i < snap.Enemies.Count; i++)
        {
            EnemyCombatSnapshot e = snap.Enemies[i];
            EnemyTacticsProfile prof = profiles != null && i < profiles.Length
                ? profiles[i]
                : EnemyTacticsClassifier.Classify(e);

            if (prof.Has(EnemyTraitFlags.MultiPhaseAdaptable))
            {
                hasAdaptable = true;
                totalEnemyHp += Math.Max(0, e.Hp) + Math.Max(0, e.Block) + Math.Max(60, e.MaxHp);
                continue;
            }

            if (!CombatDamageCalculator.IsDeadAfterEnemyTurn(e.Hp, e.Poison, e.Doom))
            {
                totalEnemyHp += Math.Max(0, e.Hp) + Math.Max(0, e.Block);
            }
        }

        if (totalEnemyHp <= 0 && !hasAdaptable) return 1.0;

        double estDpt = 16.0 + Math.Max(0, snap.ActIndex) * 7.0
            + Math.Max(0, snap.PlayerPowers.Strength) * 3.0
            + Math.Max(0, snap.MaxEnergy - 3) * 5.0;

        double turns = totalEnemyHp / Math.Max(12.0, estDpt);
        if (string.Equals(snap.RoomTypeTag, "Boss", StringComparison.OrdinalIgnoreCase)) turns += 1.5;
        else if (string.Equals(snap.RoomTypeTag, "Elite", StringComparison.OrdinalIgnoreCase)) turns += 0.8;
        if (hasAdaptable) turns = Math.Max(turns, 4.5);

        return Math.Clamp(turns, 1.0, 10.0);
    }

    public static double ComputeDiscountSum(double turns, double gamma = 0.85)
    {
        if (turns <= 0.0) return 0.0;
        int full = (int)Math.Floor(turns);
        double frac = turns - full;
        double sum = 0.0;
        double factor = 1.0;
        for (int i = 0; i < full; i++)
        {
            sum += factor;
            factor *= gamma;
        }
        sum += frac * factor;
        return sum;
    }

    private static void ComputeHandPenaltiesForAll(
        IReadOnlyList<CardSnapshot> hand,
        out int blockableDamage,
        out int unblockableHpLoss)
    {
        blockableDamage = 0;
        unblockableHpLoss = 0;
        int regretCount = 0;
        foreach (CardSnapshot c in hand)
        {
            if (c.EndOfTurnSelfDamage > 0) blockableDamage += c.EndOfTurnSelfDamage;
            if (c.EndOfTurnSelfHpLoss > 0) unblockableHpLoss += c.EndOfTurnSelfHpLoss;
            if (c.EndOfTurnLoseHpPerHandCard) regretCount++;
        }
        if (regretCount > 0)
        {
            unblockableHpLoss += regretCount * hand.Count;
        }
    }

    private static void ComputeUnplayedHandPenalties(
        SolverContext ctx,
        ulong playedMask,
        ulong inHandMask,
        out int blockableDamage,
        out int unblockableHpLoss,
        out int debuffPenalty,
        ulong exhaustedUnplayableMask = 0UL)
    {
        blockableDamage = 0;
        unblockableHpLoss = 0;
        debuffPenalty = 0;
        int remainingHandCount = 0;
        int regretCount = 0;

        for (int i = 0; i < ctx.PlayableHand.Count; i++)
        {
            if ((inHandMask & (1UL << i)) == 0 || (playedMask & (1UL << i)) != 0) continue;
            remainingHandCount++;
            CardSnapshot c = ctx.PlayableHand[i];
            if (c.EndOfTurnSelfDamage > 0) blockableDamage += c.EndOfTurnSelfDamage;
            if (c.EndOfTurnSelfHpLoss > 0) unblockableHpLoss += c.EndOfTurnSelfHpLoss;
            if (c.EndOfTurnDebuffPenalty > 0) debuffPenalty += c.EndOfTurnDebuffPenalty;
            if (c.EndOfTurnLoseHpPerHandCard) regretCount++;
        }

        for (int u = 0; u < ctx.UnplayableHand.Count; u++)
        {
            if ((exhaustedUnplayableMask & (1UL << u)) != 0) continue;
            CardSnapshot c = ctx.UnplayableHand[u];
            remainingHandCount++;
            if (c.EndOfTurnSelfDamage > 0) blockableDamage += c.EndOfTurnSelfDamage;
            if (c.EndOfTurnSelfHpLoss > 0) unblockableHpLoss += c.EndOfTurnSelfHpLoss;
            if (c.EndOfTurnDebuffPenalty > 0) debuffPenalty += c.EndOfTurnDebuffPenalty;
            if (c.EndOfTurnLoseHpPerHandCard) regretCount++;
        }

        if (regretCount > 0)
        {
            unblockableHpLoss += regretCount * remainingHandCount;
        }
    }

    private static int CountUnplayedEtherealCards(
        SolverContext ctx,
        ulong playedMask,
        ulong inHandMask,
        bool exhaustedAllHand,
        bool exhaustedNonAttacks,
        int exhaustedSelectedCards,
        ulong exhaustedUnplayableMask = 0UL)
    {
        if (exhaustedAllHand) return 0;

        int count = 0;
        for (int i = 0; i < ctx.PlayableHand.Count; i++)
        {
            if ((inHandMask & (1UL << i)) == 0 || (playedMask & (1UL << i)) != 0) continue;
            CardSnapshot c = ctx.PlayableHand[i];
            if (!c.Dynamics.HasFlag(CardDynamics.Ethereal)) continue;
            if (exhaustedNonAttacks && c.Category != CardCategory.Attack) continue;
            count++;
        }

        for (int u = 0; u < ctx.UnplayableHand.Count; u++)
        {
            if ((exhaustedUnplayableMask & (1UL << u)) != 0) continue;
            CardSnapshot c = ctx.UnplayableHand[u];
            if (!c.Dynamics.HasFlag(CardDynamics.Ethereal)) continue;
            if (exhaustedNonAttacks && c.Category != CardCategory.Attack) continue;
            count++;
        }

        if (exhaustedSelectedCards > 0)
        {
            count -= Math.Min(count, exhaustedSelectedCards);
        }

        return Math.Max(0, count);
    }

    private static int GetActiveInHandCardCap(
        SolverContext ctx,
        ulong playedMask,
        ulong inHandMask,
        ulong exhaustedUnplayableMask = 0UL)
    {
        int cap = 0;
        for (int i = 0; i < ctx.PlayableHand.Count; i++)
        {
            if ((inHandMask & (1UL << i)) == 0 || (playedMask & (1UL << i)) != 0) continue;
            int c = ctx.PlayableHand[i].MaxCardsPerTurnWhileInHand;
            if (c > 0 && (cap == 0 || c < cap)) cap = c;
        }
        for (int u = 0; u < ctx.UnplayableHand.Count; u++)
        {
            if ((exhaustedUnplayableMask & (1UL << u)) != 0) continue;
            int c = ctx.UnplayableHand[u].MaxCardsPerTurnWhileInHand;
            if (c > 0 && (cap == 0 || c < cap)) cap = c;
        }
        return cap;
    }

    private static int FindForcedMustPlayIndex(SolverContext ctx, ulong playedMask, ulong inHandMask)
    {
        for (int i = 0; i < ctx.PlayableHand.Count; i++)
        {
            if ((inHandMask & (1UL << i)) == 0 || (playedMask & (1UL << i)) != 0) continue;
            CardSnapshot c = ctx.PlayableHand[i];
            if (c.MustPlayFirst && c.IsPlayable && !c.Dynamics.HasFlag(CardDynamics.Unplayable)) return i;
        }
        return -1;
    }

    private static int DrawClairvoyantCards(SimNode child, int count, SolverContext ctx, bool ignoreChildCannotDrawMore = false)
    {
        if (!ctx.ClairvoyantMode || count <= 0 || (!ignoreChildCannotDrawMore && child.CannotDrawMore))
        {
            return 0;
        }

        int inHandActive = System.Numerics.BitOperations.PopCount(child.InHandMask & ~child.PlayedMask);
        int initUnplayableRem = 0;
        if (!child.ExhaustedAllHandInSim)
        {
            for (int u = 0; u < ctx.UnplayableHand.Count; u++)
            {
                if ((child.ExhaustedUnplayableMask & (1UL << u)) != 0) continue;
                if (child.ExhaustedNonAttacksInSim && ctx.UnplayableHand[u].Category != CardCategory.Attack) continue;
                initUnplayableRem++;
            }
        }
        int handCount = Math.Max(0, inHandActive + initUnplayableRem - child.ExhaustedSelectedCardsInSim);

        int drawn = 0;
        for (int d = 0; d < count; d++)
        {
            if (handCount >= 10 || child.DrawCursor >= ctx.ClairvoyantStreamCount) break;
            int poolIdx = ctx.ClairvoyantStreamStart + child.DrawCursor;
            child.InHandMask |= (1UL << poolIdx);
            child.DrawCursor++;
            handCount++;
            drawn++;
        }
        return drawn;
    }

    private static int ResolveEffectiveEnergyCost(
        CardSnapshot card,
        bool newlyUpgraded,
        int remainingFreeAttacks,
        int remainingFreeCards,
        int handAttackCostReduction,
        out bool consumesFreeAttack,
        out bool consumesFreeCard,
        int attacksPlayedThisTurn = 0,
        bool transformedToGiantRock = false)
    {
        consumesFreeAttack = false;
        consumesFreeCard = false;

        if (!transformedToGiantRock && card.CostsX) return 0;

        if (card.Category == CardCategory.Attack && remainingFreeAttacks > 0)
        {
            consumesFreeAttack = true;
            return 0;
        }

        if (remainingFreeCards > 0)
        {
            consumesFreeCard = true;
            return 0;
        }

        int normalCost = transformedToGiantRock ? 1 : (card.BaseCost >= 0 ? card.BaseCost : card.Cost);
        int atkDiscount = card.Category == CardCategory.Attack ? Math.Max(0, handAttackCostReduction) : 0;
        int stompDiscount = (!transformedToGiantRock && card.CostReducedPerAttackPlayed) ? Math.Max(0, attacksPlayedThisTurn) : 0;
        return Math.Max(0, normalCost + (!transformedToGiantRock && newlyUpgraded ? card.UpgradeCostDelta : 0) - atkDiscount - stompDiscount);
    }

    private static bool CanAfford(
        CardSnapshot card,
        int energy,
        int stars,
        bool newlyUpgraded = false,
        int remainingFreeAttacks = 0,
        int remainingFreeCards = 0,
        int handAttackCostReduction = 0,
        int attacksPlayedThisTurn = 0,
        bool transformedToGiantRock = false)
    {
        int eCost = ResolveEffectiveEnergyCost(
            card, newlyUpgraded, remainingFreeAttacks, remainingFreeCards, handAttackCostReduction, out _, out _, attacksPlayedThisTurn, transformedToGiantRock);
        int sCost = transformedToGiantRock ? 0 : Math.Max(0, card.StarCost);
        return energy >= eCost && stars >= sCost;
    }

    private static SimNode CreateRootNode(CombatSnapshot s, EnemyTacticsProfile[] enemyProfiles, int initialHandCount)
    {
        var simEnemies = new EnemySimState[s.Enemies.Count];
        for (int i = 0; i < s.Enemies.Count; i++)
        {
            EnemyCombatSnapshot e = s.Enemies[i];
            simEnemies[i] = new EnemySimState
            {
                Index = e.Index,
                Name = e.Name,
                InitialHp = e.Hp,
                InitialBlock = e.Block,
                Hp = e.Hp,
                Block = e.Block,
                Poison = e.Poison,
                Doom = e.Doom,
                WasAlreadyVulnerable = e.Vulnerable > 0,
                IsVulnerable = e.Vulnerable > 0,
                WasAlreadyWeak = e.Weak > 0,
                IsWeak = e.Weak > 0,
                AddedStrengthDown = 0,
                AddedStrengthUp = 0,
                Slippery = e.SlipperyStacks,
                HardenedShell = e.HardenedShellRemaining,
                HardToKillCap = e.HardToKillCap,
                Artifact = e.Artifact,
                BackAttackSide = e.BackAttackSide,
                HasDebilitate = e.HasDebilitate,
                IsMinion = e.IsMinion || e.SafePowers.Any(p => p.Id.Contains("MINION", StringComparison.OrdinalIgnoreCase)),
                HasBeenHit = false,
                FlutterStacks = Math.Max(0, e.FlutterStacks),
                StunnedByFlutter = false,
                StunnedByBreakBlock = false,
                StunnedByHpThreshold = false,
                Source = e,
                Profile = enemyProfiles[i]
            };
        }

        int rootDarkEmbrace = Math.Max(
            Math.Max(0, s.PlayerPowers.DarkEmbrace),
            s.SafePlayerPowers.Where(p => EnemyTacticsClassifier.NormalizePowerId(p.Id).Contains("DARK_EMBRACE")).Sum(p => Math.Max(0, p.Amount)));
        int rootViciousDraw = Math.Max(
            Math.Max(0, s.PlayerPowers.ViciousDraw),
            s.SafePlayerPowers.Where(p => EnemyTacticsClassifier.NormalizePowerId(p.Id).Contains("VICIOUS")).Sum(p => Math.Max(0, p.Amount)));
        bool rootExhaustDraw = rootDarkEmbrace > 0;
        int rootExhaustBlock = 0;
        int rootOnAttackBlock = 0;
        int rootOnCardPlayBlock = 0;
        int rootOnCardPlayDamage = 0;
        int rootRupture = 0;

        foreach (PowerInfoSnapshot p in s.SafePlayerPowers)
        {
            if (p.Amount <= 0) continue;
            string pid = EnemyTacticsClassifier.NormalizePowerId(p.Id);
            if (pid.Contains("FEEL_NO_PAIN")) rootExhaustBlock += p.Amount;
            else if (pid == "RAGE") rootOnAttackBlock += p.Amount;
            else if (pid.Contains("AFTER_IMAGE")) rootOnCardPlayBlock += p.Amount;
            else if (pid.Contains("THOUSAND_CUTS")) rootOnCardPlayDamage += p.Amount;
            else if (pid.Contains("RUPTURE")) rootRupture += p.Amount;
        }

        return new SimNode
        {
            PlayedMask = 0,
            UpgradedMask = 0,
            InHandMask = initialHandCount >= 64 ? ulong.MaxValue : ((1UL << initialHandCount) - 1UL),
            DrawCursor = 0,
            ActiveDarkEmbrace = rootDarkEmbrace,
            ActiveViciousDraw = rootViciousDraw,
            PrimalForceActive = false,
            PrimalForceUpgraded = false,
            RandomTargetCursor = 0,
            TurnEnded = false,
            Energy = s.Energy,
            Stars = s.Stars,
            RemainingFreeAttacks = Math.Max(0, s.PlayerPowers.FreeAttackStacks),
            RemainingFreeCards = Math.Max(0, s.PlayerPowers.FreeCardStacks),
            CannotDrawMore = s.PlayerPowers.NoDraw,
            PlayedBoundCardThisTurn = false,
            PlayedSkillThisTurn = false,
            PaelsLegionConsumed = false,
            RemainingUnmovableCharges = Math.Max(0, s.PlayerPowers.UnmovableRemaining),
            AppliedNoBlockThisTurn = false,
            HasTheGambit = s.PlayerPowers.HasTheGambit,
            PlayedTheGambitThisTurn = false,
            AddedPlayerTainted = 0,
            AddedCrimsonMantleSelfDamage = 0,
            RemainingArtifact = Math.Max(
                Math.Max(0, s.PlayerPowers.Artifact),
                s.SafePlayerPowers.Where(p => EnemyTacticsClassifier.NormalizePowerId(p.Id) == "ARTIFACT").Sum(p => Math.Max(0, p.Amount))),
            AddedDazedToDraw = 0,
            WitherCountdown = s.Enemies.Where(e => e.Hp > 0 && e.WitherCountdown > 0).Select(e => e.WitherCountdown).DefaultIfEmpty(0).Min(),
            GeneratedWitherInHandCount = 0,
            AddedColossus = false,
            AddedFlameBarrier = 0,
            EchoFormRemaining = Math.Max(0, s.PlayerPowers.EchoFormRemaining),
            CurrentFacing = s.PlayerPowers.SurroundedFacing,
            Block = s.PlayerBlock,
            AddedIntangible = 0,
            RemainingBuffer = Math.Max(0, s.PlayerPowers.Buffer),
            RemainingOstyHp = Math.Max(0, s.OstyHp),
            OstyDamageTakenInTurn = 0,
            ActiveExhaustDraw = rootExhaustDraw,
            ActiveExhaustBlock = rootExhaustBlock,
            ActiveOnAttackBlock = rootOnAttackBlock,
            ActiveOnCardPlayBlock = rootOnCardPlayBlock,
            ActiveOnCardPlayDamage = rootOnCardPlayDamage,
            ActiveRuptureStacks = rootRupture,
            Relics = RelicSimState.FromSnapshot(s),
            Enemies = simEnemies
        };
    }

    private static SimNode ApplyCard(
        SimNode parent,
        CardSnapshot card,
        int handIdx,
        int targetEnemyIndex,
        SolverContext ctx,
        IReadOnlyList<CardSnapshot> playableHand)
    {
        CombatSnapshot root = ctx.Snapshot;
        PlayerDefensePowers playerPowers = root.PlayerPowers;
        double futureDiscount = ctx.FutureDiscount;

        bool transformedToGiantRock = parent.PrimalForceActive &&
                                      card.Category == CardCategory.Attack &&
                                      !card.Id.Equals("GIANT_ROCK", StringComparison.OrdinalIgnoreCase);
        if (transformedToGiantRock)
        {
            bool rockUp = parent.PrimalForceUpgraded;
            double weakMult = playerPowers.Weak > 0 ? 0.75 : 1.0;
            int rockDmg = Math.Max(0, (int)Math.Floor(((rockUp ? 24 : 20) + root.PlayerPowers.Strength) * weakMult));
            card = new CardSnapshot(
                Id: "GIANT_ROCK",
                Title: rockUp ? "巨石+" : "巨石",
                Category: CardCategory.Attack,
                Cost: 1,
                CostsX: false,
                StarCost: 0,
                IsUpgraded: rockUp,
                Roles: CardRoles.FrontloadDamage,
                IsPlayable: true,
                TargetAllEnemies: false,
                RequiresEnemyTarget: true,
                BaseDamage: rockDmg,
                Hits: 1,
                BaseCost: 1);
        }

        bool newlyUpgraded = !transformedToGiantRock && !card.IsUpgraded && (parent.UpgradedMask & (1UL << handIdx)) != 0;
        int effectiveCost = ResolveEffectiveEnergyCost(
            card,
            newlyUpgraded,
            parent.RemainingFreeAttacks,
            parent.RemainingFreeCards,
            parent.HandAttackCostReduction,
            out bool consumesFreeAttack,
            out bool consumesFreeCard,
            parent.Relics.AttacksPlayedThisTurn,
            transformedToGiantRock);
        int spentEnergy = (!transformedToGiantRock && card.CostsX) ? parent.Energy : effectiveCost;
        int xMultiplier = (!transformedToGiantRock && card.CostsX) ? Math.Max(0, parent.Energy) + (ctx.HasChemicalX ? 2 : 0) : 1;

        // Check replay / Echo Form / next-card doubler consumption (Double Tap / Burst / Amplify)
        int playCount = 1 + Math.Max(0, card.ExtraReplayCount);
        int nextEchoFormRemaining = parent.EchoFormRemaining;
        if (nextEchoFormRemaining > 0)
        {
            playCount += 1;
            nextEchoFormRemaining--;
        }
        bool nextDoubleAtk = parent.DoubleNextAttack;
        bool nextDoubleSkill = parent.DoubleNextSkill;
        bool nextDoublePower = parent.DoubleNextPower;

        if (card.Category == CardCategory.Attack && nextDoubleAtk)
        {
            playCount += 1;
            nextDoubleAtk = false;
        }
        else if (card.Category == CardCategory.Skill && nextDoubleSkill)
        {
            playCount += 1;
            nextDoubleSkill = false;
        }
        else if (card.Category == CardCategory.Power && nextDoublePower)
        {
            playCount += 1;
            nextDoublePower = false;
        }

        // Relic state transition for this card play (supports playCount == 2 for Double Tap / Burst / Amplify)
        RelicSimState nextRelics = parent.Relics;
        int relicBonusEnergy = 0;
        int relicBonusStr = 0;
        int relicBonusDex = 0;
        int relicBonusBlock = 0;
        int letterOpenerTriggers = 0;
        double[] penNibMultPlays = new double[Math.Max(2, playCount)];
        for (int idxP = 0; idxP < penNibMultPlays.Length; idxP++) penNibMultPlays[idxP] = 1.0;

        for (int p = 0; p < playCount; p++)
        {
            nextRelics.CardsPlayedThisTurn++;
            if (card.Category == CardCategory.Attack)
            {
                nextRelics.AttacksPlayedThisTurn++;
                if (nextRelics.HasPenNib)
                {
                    if (nextRelics.PenNibCounter >= 9)
                    {
                        penNibMultPlays[p] = 2.0;
                        nextRelics.PenNibCounter = 0;
                    }
                    else
                    {
                        nextRelics.PenNibCounter++;
                    }
                }
                if (nextRelics.HasNunchaku)
                {
                    nextRelics.NunchakuCounter++;
                    if (nextRelics.NunchakuCounter >= 10)
                    {
                        nextRelics.NunchakuCounter = 0;
                        relicBonusEnergy += 1;
                    }
                }
                if (nextRelics.AttacksPlayedThisTurn % 3 == 0)
                {
                    if (nextRelics.HasShuriken) relicBonusStr += 1;
                    if (nextRelics.HasKunai) relicBonusDex += 1;
                    if (nextRelics.HasOrnamentalFan) relicBonusBlock += 4;
                }
            }
            else if (card.Category == CardCategory.Skill)
            {
                nextRelics.SkillsPlayedThisTurn++;
                if (nextRelics.HasLetterOpener && nextRelics.SkillsPlayedThisTurn % 3 == 0)
                {
                    letterOpenerTriggers++;
                }
            }
        }

        // Periodic Power HP loss happens on future turns, not immediately on the turn it's played
        int immediateSelfHpLoss = (card.Category == CardCategory.Power && card.PerTurnSelfHpLoss > 0)
            ? 0
            : Math.Max(0, card.SelfHpLoss);

        // Periodic start-of-turn Power stats (e.g. Demon Form +3 Str, Crimson Mantle +7 Block)
        // MUST NOT be treated as immediate this-turn gains!
        int immediateCardBlock = (card.Category == CardCategory.Power && card.IsStartOfTurnPeriodic && card.PerTurnBlock > 0)
            ? 0
            : card.EffectiveBlock;
        if (card.DoublesBlockIfExhaustedThisTurn && (card.ConditionAlreadyMet || parent.CardExhaustedInSim))
        {
            immediateCardBlock *= 2;
        }

        int immediateGainsStr = (card.Category == CardCategory.Power && card.IsStartOfTurnPeriodic && card.PerTurnStrength > 0)
            ? Math.Max(0, card.GainsStrength - card.PerTurnStrength)
            : card.GainsStrength;
        if (immediateSelfHpLoss > 0 && parent.ActiveRuptureStacks > 0)
        {
            immediateGainsStr += parent.ActiveRuptureStacks;
        }

        int immediateGainsEnergy = Math.Max(0, card.GainsEnergy);
        bool wastedConditionalEnergyCard = false;
        if (card.RequiresExhaustThisTurnForEnergy && !(card.ConditionAlreadyMet || parent.CardExhaustedInSim))
        {
            immediateGainsEnergy = 0;
            wastedConditionalEnergyCard = true;
        }

        // Count how many cards this play exhausts (self + selected/bulk hand exhaust)
        int unplayedRemainingInHand = ctx.UnplayableHand.Count;
        int unplayedNonAttacksInHand = ctx.UnplayableHand.Count(c => c.Category != CardCategory.Attack);
        for (int j = 0; j < playableHand.Count; j++)
        {
            if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0 || (parent.PlayedMask & (1UL << j)) != 0) continue;
            unplayedRemainingInHand++;
            if (playableHand[j].Category != CardCategory.Attack) unplayedNonAttacksInHand++;
        }

        // Restlessness ("心神不宁"): ONLY draws & gains energy when it is the ONLY card remaining in hand!
        bool wastedOnlyCardInHand = false;
        int effectiveDrawAmount = parent.CannotDrawMore ? 0 : card.DrawAmount;
        if (card.RequiresOnlyCardInHand && unplayedRemainingInHand > 0)
        {
            immediateGainsEnergy = 0;
            effectiveDrawAmount = 0;
            wastedOnlyCardInHand = true;
        }
        // ChainsOfBinding (Queen): playing a Bound card locks out all further Bound plays this turn,
        // and any newly drawn cards auto-afflicted by Bound become unplayable!
        if (card.IsBound && effectiveDrawAmount > 0)
        {
            int chainsAmt = root.SafePlayerPowers
                .Where(p => EnemyTacticsClassifier.NormalizePowerId(p.Id).Contains("CHAINS_OF_BINDING"))
                .Sum(p => Math.Max(0, p.Amount));
            if (chainsAmt > 0)
            {
                int remainingAutoBinds = Math.Max(0, chainsAmt - root.Hand.Count);
                effectiveDrawAmount = Math.Max(0, effectiveDrawAmount - remainingAutoBinds);
            }
        }

        int cardsExhaustedByPlay = (card.Dynamics.HasFlag(CardDynamics.Exhaust) ? 1 : 0)
            + (card.RandomAutoPlayTopDeckAndExhaust ? 1 : 0)
            + (card.ExhaustsAllOtherHandCards ? unplayedRemainingInHand : 0)
            + (card.ReplacesHandWithRandomCards ? unplayedRemainingInHand : 0)
            + (card.ExhaustsNonAttackHandCards ? unplayedNonAttacksInHand : 0)
            + (card.ExhaustsSelectedHandCards > 0 ? Math.Min(card.ExhaustsSelectedHandCards, unplayedRemainingInHand) : 0);

        // Compute next PlayedMask including cards exhausted by Second Wind / Fiend Fire / Stoke
        // so the solver NEVER schedules an exhausted Power/Skill (e.g. Crimson Mantle+) AFTER Second Wind!
        ulong nextPlayedMask = parent.PlayedMask | (1UL << handIdx);
        if (card.ExhaustsAllOtherHandCards || card.ReplacesHandWithRandomCards)
        {
            for (int j = 0; j < playableHand.Count; j++)
            {
                if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0 || (parent.PlayedMask & (1UL << j)) != 0) continue;
                nextPlayedMask |= (1UL << j);
            }
        }
        else if (card.ExhaustsNonAttackHandCards)
        {
            for (int j = 0; j < playableHand.Count; j++)
            {
                if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0 || (parent.PlayedMask & (1UL << j)) != 0) continue;
                if (playableHand[j].Category != CardCategory.Attack)
                {
                    nextPlayedMask |= (1UL << j);
                }
            }
        }

        if (card.ExhaustsNonAttackHandCards)
        {
            // Second Wind gives its base block PER exhausted non-attack card in hand (0 when none!)
            immediateCardBlock = immediateCardBlock * unplayedNonAttacksInHand;
        }

        var child = new SimNode
        {
            PlayedMask = nextPlayedMask,
            UpgradedMask = parent.UpgradedMask,
            InHandMask = parent.InHandMask,
            DrawCursor = parent.DrawCursor,
            ActiveDarkEmbrace = parent.ActiveDarkEmbrace,
            ActiveViciousDraw = parent.ActiveViciousDraw,
            PrimalForceActive = parent.PrimalForceActive,
            PrimalForceUpgraded = parent.PrimalForceUpgraded,
            RandomTargetCursor = parent.RandomTargetCursor,
            CardSelectCursor = parent.CardSelectCursor,
            ExhaustedUnplayableMask = parent.ExhaustedUnplayableMask,
            TurnEnded = card.EndsTurn || (card.ExhaustsAllOtherHandCards && !(ctx.ClairvoyantMode && parent.ActiveDarkEmbrace > 0 && !parent.CannotDrawMore && unplayedRemainingInHand > 0)),
            Energy = Math.Max(0, parent.Energy - spentEnergy) + immediateGainsEnergy * playCount + relicBonusEnergy,
            Stars = Math.Max(0, parent.Stars - Math.Max(0, card.StarCost)) + Math.Max(0, card.GainsStars) * playCount,
            RemainingFreeAttacks = Math.Max(0, parent.RemainingFreeAttacks - (consumesFreeAttack ? 1 : 0)),
            RemainingFreeCards = Math.Max(0, parent.RemainingFreeCards - (consumesFreeCard ? 1 : 0)),
            CannotDrawMore = parent.CannotDrawMore || card.AppliesNoDraw,
            PlayedBoundCardThisTurn = parent.PlayedBoundCardThisTurn || card.IsBound,
            PlayedSkillThisTurn = parent.PlayedSkillThisTurn || card.Category == CardCategory.Skill,
            PaelsLegionConsumed = parent.PaelsLegionConsumed,
            RemainingUnmovableCharges = parent.RemainingUnmovableCharges,
            AppliedNoBlockThisTurn = parent.AppliedNoBlockThisTurn,
            HasTheGambit = parent.HasTheGambit,
            PlayedTheGambitThisTurn = parent.PlayedTheGambitThisTurn,
            AddedPlayerTainted = parent.AddedPlayerTainted,
            AddedCrimsonMantleSelfDamage = parent.AddedCrimsonMantleSelfDamage,
            RemainingArtifact = parent.RemainingArtifact,
            AddedDazedToDraw = parent.AddedDazedToDraw,
            WitherCountdown = parent.WitherCountdown,
            GeneratedWitherInHandCount = parent.GeneratedWitherInHandCount,
            AddedColossus = parent.AddedColossus || card.GrantsColossus,
            AddedFlameBarrier = parent.AddedFlameBarrier + Math.Max(0, card.GainsFlameBarrier) * playCount,
            EchoFormRemaining = nextEchoFormRemaining,
            CurrentFacing = parent.CurrentFacing,
            Block = parent.Block,
            AddedPlating = parent.AddedPlating + Math.Max(0, card.GainsPlating) * playCount,
            AddedStrength = parent.AddedStrength + immediateGainsStr * playCount + relicBonusStr,
            AddedDexterity = parent.AddedDexterity + card.GainsDexterity * playCount + relicBonusDex,
            AddedIntangible = parent.AddedIntangible + Math.Max(0, card.GainsIntangible) * playCount,
            RemainingBuffer = parent.RemainingBuffer + Math.Max(0, card.GainsBuffer) * playCount,
            AddedRetainsBlock = parent.AddedRetainsBlock || card.Id.Equals("BARRICADE", StringComparison.OrdinalIgnoreCase) || card.Id.Equals("BLUR", StringComparison.OrdinalIgnoreCase),
            AddedMaxEnergyPerTurn = parent.AddedMaxEnergyPerTurn + (card.Id.Equals("PYRE", StringComparison.OrdinalIgnoreCase)
                ? (card.IsUpgraded ? 2 : 1) * playCount
                : (card.Category == CardCategory.Power ? Math.Max(0, card.PerTurnEnergy) * playCount : 0)),
            FeedMaxHpGained = parent.FeedMaxHpGained,
            RemainingOstyHp = parent.RemainingOstyHp,
            OstyDamageTakenInTurn = parent.OstyDamageTakenInTurn,
            SelfHpLost = parent.SelfHpLost + immediateSelfHpLoss * playCount,
            TotalDamageDealt = parent.TotalDamageDealt,
            ScalingValue = parent.ScalingValue,
            TacticalBonus = parent.TacticalBonus,
            ActiveExhaustDraw = parent.ActiveExhaustDraw,
            ActiveExhaustBlock = parent.ActiveExhaustBlock,
            ActiveOnAttackBlock = parent.ActiveOnAttackBlock,
            ActiveOnCardPlayBlock = parent.ActiveOnCardPlayBlock,
            ActiveOnCardPlayDamage = parent.ActiveOnCardPlayDamage,
            ActiveRuptureStacks = parent.ActiveRuptureStacks + (card.Id.Equals("RUPTURE", StringComparison.OrdinalIgnoreCase) ? (card.IsUpgraded ? 2 : 1) : 0),
            CardExhaustedInSim = parent.CardExhaustedInSim || cardsExhaustedByPlay > 0,
            ExhaustedAllHandInSim = parent.ExhaustedAllHandInSim || card.ExhaustsAllOtherHandCards || card.ReplacesHandWithRandomCards,
            ExhaustedNonAttacksInSim = parent.ExhaustedNonAttacksInSim || card.ExhaustsNonAttackHandCards,
            ExhaustedSelectedCardsInSim = parent.ExhaustedSelectedCardsInSim + card.ExhaustsSelectedHandCards * playCount,
            HandAttackCostReduction = parent.HandAttackCostReduction + card.ReducesHandAttackCostBy * playCount,
            BloodEnergyGained = parent.BloodEnergyGained + ((immediateSelfHpLoss > 0 && immediateGainsEnergy > 0) ? immediateGainsEnergy * playCount : 0),
            DoubleNextAttack = nextDoubleAtk || card.DoublesNextAttack,
            DoubleNextSkill = nextDoubleSkill || card.DoublesNextSkill,
            DoubleNextPower = nextDoublePower || card.DoublesNextPower,
            Relics = nextRelics,
            Enemies = parent.Enemies.Select(e => e.Clone()).ToArray(),
            Steps = new List<PlannedCardAction>(parent.Steps)
        };

        if (relicBonusStr > 0) child.ScalingValue += relicBonusStr * (2.6 + futureDiscount * 1.15);
        if (relicBonusDex > 0) child.ScalingValue += relicBonusDex * (2.6 + futureDiscount * 1.15);
        // OrnamentalFan is ValueProp.Unpowered, so it grants Block even under NoBlockPower
        if (relicBonusBlock > 0) child.Block += relicBonusBlock;

        bool effectiveNoBlock = playerPowers.NoBlock || parent.AppliedNoBlockThisTurn;

        // Block gain (incorporates PaelsLegion + UnmovablePower un-scaling & independent 2x charges, upgrade delta, and Dexterity)
        if (immediateCardBlock > 0 && !effectiveNoBlock)
        {
            int blk = immediateCardBlock;
            int preMult = (ctx.RootPaelsLegionReady ? 2 : 1) * (ctx.RootUnmovableReady ? 2 : 1);
            if (preMult > 1)
            {
                blk = (int)Math.Floor((double)blk / preMult);
            }
            if (newlyUpgraded)
            {
                blk += card.UpgradeBlockDelta > 0 ? card.UpgradeBlockDelta : 3;
            }
            if (parent.AddedDexterity != 0)
            {
                double frailMult = playerPowers.Frail > 0 ? 0.75 : 1.0;
                blk = Math.Max(0, blk + (int)Math.Floor(parent.AddedDexterity * frailMult));
            }
            for (int p = 0; p < playCount; p++)
            {
                int mult = 1;
                if (ctx.RootPaelsLegionReady && !child.PaelsLegionConsumed)
                {
                    mult *= 2;
                    child.PaelsLegionConsumed = true;
                }
                if (child.RemainingUnmovableCharges > 0)
                {
                    mult *= 2;
                    child.RemainingUnmovableCharges--;
                }
                child.Block += blk * xMultiplier * mult;
            }
        }

        // Apply active intra-turn trigger powers BEFORE activating this card's own triggers
        if (parent.ActiveOnCardPlayBlock > 0 && !effectiveNoBlock)
        {
            child.Block += parent.ActiveOnCardPlayBlock * playCount;
        }
        if (card.Category == CardCategory.Attack && parent.ActiveOnAttackBlock > 0 && !effectiveNoBlock)
        {
            child.Block += parent.ActiveOnAttackBlock * playCount;
        }

        // Unmovable Power card grants +1 double-block charge immediately for subsequent cards this turn
        if (card.GainsUnmovable > 0)
        {
            child.RemainingUnmovableCharges += card.GainsUnmovable * playCount;
        }

        // PanicButton applies NoBlockPower(2) AFTER granting its own Block (blocked if player has Artifact)
        if (card.AppliesSelfNoBlockTurns > 0)
        {
            if (child.RemainingArtifact > 0)
            {
                child.RemainingArtifact--;
            }
            else
            {
                child.AppliedNoBlockThisTurn = true;
            }
        }

        // TheGambit applies TheGambitPower (Debuff; blocked if player has Artifact)
        if (card.Id.Equals("THE_GAMBIT", StringComparison.OrdinalIgnoreCase))
        {
            if (child.RemainingArtifact > 0)
            {
                child.RemainingArtifact--;
            }
            else
            {
                child.HasTheGambit = true;
                child.PlayedTheGambitThisTurn = true;
            }
        }

        // CrimsonMantle adds +1 unblockable start-of-turn SelfDamage per stack
        if (card.Id.Equals("CRIMSON_MANTLE", StringComparison.OrdinalIgnoreCase))
        {
            child.AddedCrimsonMantleSelfDamage += playCount;
            if ((parent.AddedCrimsonMantleSelfDamage + root.PlayerPowers.CrimsonMantleSelfDamage) >= 1 &&
                ctx.EstimatedRemainingTurns >= 4.0)
            {
                child.TacticalBonus -= futureDiscount * 1.8 * playCount;
            }
        }

        // VitalSpark / Tainted affliction: playing a Tainted card applies TaintedPower(Amount) Debuff (blocked by Artifact)
        if (card.TaintedAmount > 0 && child.Enemies.Any(e => !e.IsDeadBeforeAttack))
        {
            for (int p = 0; p < playCount; p++)
            {
                if (child.RemainingArtifact > 0)
                {
                    child.RemainingArtifact--;
                }
                else
                {
                    child.AddedPlayerTainted += card.TaintedAmount;
                }
            }
        }
        if (cardsExhaustedByPlay > 0)
        {
            // FeelNoPainPower is ValueProp.Unpowered, so it grants Block even under NoBlockPower
            if (parent.ActiveExhaustBlock > 0)
            {
                child.Block += parent.ActiveExhaustBlock * cardsExhaustedByPlay;
            }
            if (parent.ActiveExhaustDraw)
            {
                child.ScalingValue += 3.5 * Math.Min(3, cardsExhaustedByPlay);
            }
        }

        // GalvanizedPower affliction: playing a Galvanized Power deals unpowered blockable damage (NO Osty)
        if (card.GalvanizedDamage > 0)
        {
            int galvRem = playerIntangibleForGalv(playerPowers.Intangible + child.AddedIntangible, card.GalvanizedDamage);
            for (int p = 0; p < playCount; p++)
            {
                int rem = galvRem;
                if (child.Block >= rem)
                {
                    child.Block -= rem;
                    continue;
                }
                rem -= child.Block;
                child.Block = 0;
                if (rem > 0)
                {
                    if (child.RemainingBuffer > 0) child.RemainingBuffer--;
                    else child.SelfHpLost += rem;
                }
            }
        }

        if (wastedConditionalEnergyCard || wastedOnlyCardInHand)
        {
            // Never waste Forgotten Ritual without prior exhaust, or Restlessness while other cards remain in hand (it has Retain!)
            child.TacticalBonus -= 34.0;
        }

        // Price random top-deck burn risk (HAVOC): avoid blindly torching unplayed Powers or core cards in long/Boss fights!
        if (card.RandomAutoPlayTopDeckAndExhaust)
        {
            double havocRisk = 11.0;
            if (ctx.DrawLookahead.UnplayedPowersInDraw.Count > 0) havocRisk += 8.0;
            if (root.RoomTypeTag == "Boss" && ctx.EstimatedRemainingTurns >= 3.5) havocRisk += 6.0;
            if (parent.ActiveExhaustBlock > 0) havocRisk -= 5.0;
            if (parent.ActiveExhaustDraw) havocRisk -= 4.0;
            child.TacticalBonus -= Math.Max(2.0, havocRisk);
        }
        if (parent.ActiveOnCardPlayDamage > 0)
        {
            ApplyNonAttackAoEDamage(child, parent.ActiveOnCardPlayDamage * playCount);
        }
        if (letterOpenerTriggers > 0)
        {
            ApplyNonAttackAoEDamage(child, 5 * letterOpenerTriggers);
        }

        // Enemy reactive powers: Enrage (on Skill) & Curious (on Power)
        // Note: Stunned-but-alive enemies STILL gain permanent Strength from Enrage/Curious!
        if (card.Category == CardCategory.Skill)
        {
            foreach (EnemySimState e in child.Enemies)
            {
                if (e.IsDeadBeforeAttack) continue;
                if (e.Profile.Has(EnemyTraitFlags.EnrageOnSkill))
                {
                    e.AddedStrengthUp += e.Profile.EnrageAmount * playCount;
                    child.TacticalBonus -= e.Profile.EnrageAmount * 3.5 * playCount;
                }
            }
        }
        else if (card.Category == CardCategory.Power)
        {
            foreach (EnemySimState e in child.Enemies)
            {
                if (e.IsDeadBeforeAttack) continue;
                if (e.Profile.Has(EnemyTraitFlags.CuriousOnPower))
                {
                    e.AddedStrengthUp += e.Profile.CuriousAmount * playCount;
                    child.TacticalBonus -= e.Profile.CuriousAmount * 3.0 * playCount;
                }
            }
        }

        // PrimalForce transforms all transformable Attack cards in hand into GiantRock (1E, 20/24 dmg)
        if (card.TransformsHandAttacksToGiantRock)
        {
            child.PrimalForceActive = true;
            child.PrimalForceUpgraded = child.PrimalForceUpgraded || card.IsUpgraded || newlyUpgraded;
            bool hasUpgradeableAttackInHand = false;
            for (int j = 0; j < playableHand.Count; j++)
            {
                if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0 || (parent.PlayedMask & (1UL << j)) != 0) continue;
                CardSnapshot other = playableHand[j];
                if (other.Category == CardCategory.Attack && other.BaseDamage < (child.PrimalForceUpgraded ? 24 : 20))
                {
                    hasUpgradeableAttackInHand = true;
                    break;
                }
            }
            if (hasUpgradeableAttackInHand)
            {
                child.TacticalBonus += 1.5;
            }
        }

        // Stoke replaces all other hand cards with random Ironclad cards (all upgraded if Stoke+) without ending the turn
        if (card.ReplacesHandWithRandomCards && unplayedRemainingInHand > 0)
        {
            if (ctx.ClairvoyantMode && ctx.StokeCardsStartIndex >= 0 && ctx.StokeCardsCount > 0)
            {
                child.ExhaustedUnplayableMask = ctx.UnplayableHand.Count >= 64
                    ? ulong.MaxValue
                    : (ctx.UnplayableHand.Count > 0 ? ((1UL << ctx.UnplayableHand.Count) - 1UL) : 0UL);
                int maxInsert = Math.Min(10, Math.Min(unplayedRemainingInHand, ctx.StokeCardsCount));
                for (int sk = 0; sk < maxInsert; sk++)
                {
                    int poolIdx = ctx.StokeCardsStartIndex + sk;
                    if (poolIdx >= 64) break;
                    child.InHandMask |= (1UL << poolIdx);
                    child.PlayedMask &= ~(1UL << poolIdx);
                }
                child.TurnEnded = false;
            }
            else
            {
                bool stokeUp = card.IsUpgraded || newlyUpgraded;
                double replaceValue = 0.0;
                static double ScoreStokeReplacedCard(CardSnapshot replaced, bool upgradedOutput)
                {
                    double val;
                    if (replaced.Category is CardCategory.Status or CardCategory.Curse) val = 7.5;
                    else if (replaced.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
                             replaced.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) val = 5.2;
                    else val = 1.8;
                    return val + (upgradedOutput ? 2.8 : 0.0);
                }

                foreach (CardSnapshot uc in ctx.UnplayableHand)
                {
                    replaceValue += ScoreStokeReplacedCard(uc, stokeUp);
                }
                for (int j = 0; j < playableHand.Count; j++)
                {
                    if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0 || (parent.PlayedMask & (1UL << j)) != 0) continue;
                    replaceValue += ScoreStokeReplacedCard(playableHand[j], stokeUp);
                }

                double energyFactor = child.Energy >= 2 ? 1.25 : (child.Energy == 1 ? 1.0 : 0.55);
                child.ScalingValue += replaceValue * energyFactor;
            }
        }

        // MightyWeapon (Shrine of the Warlord): shuffles 2 Dazed into DrawPile every time it is played
        if (card.Id.Equals("MIGHTY_WEAPON", StringComparison.OrdinalIgnoreCase) && !child.AllTrulyDead)
        {
            double mwDrawUrg = Math.Clamp(10.0 / Math.Max(4, ctx.Snapshot.DrawPile.Count), 0.85, 1.50);
            double mwDazedPen = 2.0 * 3.5 * mwDrawUrg * (parent.ActiveExhaustBlock > 0 ? 0.5 : 1.0);
            child.AddedDazedToDraw += 2;
            child.TacticalBonus -= mwDazedPen;
        }

        // Non-commutative Hand Upgrade transitions (Armaments / Armaments+ / Apotheosis)
        if (card.UpgradesAllHand)
        {
            int upgradedCount = 0;
            for (int j = 0; j < playableHand.Count; j++)
            {
                if ((child.InHandMask & (1UL << j)) == 0 || (child.PlayedMask & (1UL << j)) != 0) continue;
                if (playableHand[j].IsUpgraded || (child.UpgradedMask & (1UL << j)) != 0) continue;
                if (playableHand[j].Category is CardCategory.Status or CardCategory.Curse) continue;

                child.UpgradedMask |= (1UL << j);
                upgradedCount++;
            }
            if (upgradedCount > 0)
            {
                child.ScalingValue += upgradedCount * Math.Max(2.5, futureDiscount * 1.45);
            }
            if (card.Id.Equals("APOTHEOSIS", StringComparison.OrdinalIgnoreCase))
            {
                int deckUnupgradedCount = 0;
                foreach (CardSnapshot dc in root.DrawPile.Concat(root.DiscardPile))
                {
                    if (!dc.IsUpgraded && dc.Category is not (CardCategory.Status or CardCategory.Curse))
                    {
                        deckUnupgradedCount++;
                    }
                }
                if (deckUnupgradedCount > 0)
                {
                    child.ScalingValue += Math.Min(18, deckUnupgradedCount) * Math.Max(2.2, futureDiscount * 1.45);
                }
            }
        }
        else if (card.UpgradesOneHand)
        {
            bool needDef = root.Enemies.Any(e => e.TotalRawAttackDamage > child.Block + 4);
            int bestIdx = -1;
            double bestScore = double.NegativeInfinity;
            for (int j = 0; j < playableHand.Count; j++)
            {
                if ((child.InHandMask & (1UL << j)) == 0 || (child.PlayedMask & (1UL << j)) != 0) continue;
                if (playableHand[j].IsUpgraded || (child.UpgradedMask & (1UL << j)) != 0) continue;
                if (playableHand[j].Category is CardCategory.Status or CardCategory.Curse) continue;

                double sc = ScoreInHandUpgradeTarget(playableHand[j], needDef);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestIdx = j;
                }
            }
            if (bestIdx >= 0)
            {
                child.UpgradedMask |= (1UL << bestIdx);
                child.ScalingValue += Math.Max(2.5, futureDiscount * 1.35);
            }
        }

        // Activate this card's own intra-turn triggers for subsequent plays
        if (card.TriggerOnExhaustDraw) child.ActiveExhaustDraw = true;
        if (card.Id.Equals("DARK_EMBRACE", StringComparison.OrdinalIgnoreCase)) child.ActiveDarkEmbrace += playCount;
        if (card.Id.Equals("VICIOUS", StringComparison.OrdinalIgnoreCase)) child.ActiveViciousDraw += ((card.IsUpgraded || newlyUpgraded) ? 2 : 1) * playCount;
        if (card.TriggerOnExhaustBlock > 0) child.ActiveExhaustBlock += card.TriggerOnExhaustBlock * playCount;
        if (card.TriggerOnAttackBlock > 0) child.ActiveOnAttackBlock += card.TriggerOnAttackBlock * playCount;
        if (card.TriggerOnCardPlayBlock > 0) child.ActiveOnCardPlayBlock += card.TriggerOnCardPlayBlock * playCount;
        if (card.TriggerOnCardPlayDamage > 0) child.ActiveOnCardPlayDamage += card.TriggerOnCardPlayDamage * playCount;

        // Multi-turn DCF valuation for Powers & Scaling
        double effHorizon = Math.Max(0.8, futureDiscount);
        if (immediateGainsStr > 0) child.ScalingValue += immediateGainsStr * (2.6 + effHorizon * 1.15) * playCount;
        if (card.GainsDexterity > 0) child.ScalingValue += card.GainsDexterity * (2.6 + effHorizon * 1.15) * playCount;
        if (card.GainsPlating > 0) child.ScalingValue += card.GainsPlating * (1.8 + effHorizon * 0.9) * playCount;

        // Frantic Escape (Insatiable Sandpit countdown survival)
        if (card.AdvancesSandpit && ctx.SandpitStacks > 0)
        {
            child.TacticalBonus += ctx.SandpitStacks <= 2 ? 48.0 : 22.0;
        }

        // Data-driven iconic Power synergy REPLACES generic fallback valuation (prevents double-counting
        // and prevents long-fight negative scores on Biased Cog / Wraith Form from being masked by generic floor!)
        double? dedicatedPowerVal = card.Category == CardCategory.Power
            ? DeckLookaheadAnalyzer.EvaluatePowerDeckSynergy(
                card, ctx.DeckProfile, root, ctx.EstimatedRemainingTurns, futureDiscount)
            : null;

        if (dedicatedPowerVal.HasValue)
        {
            child.ScalingValue += dedicatedPowerVal.Value * playCount;
        }
        else
        {
            bool hasPeriodicDcf = card.PerTurnBlock > 0 || card.PerTurnDamage > 0 || card.PerTurnStrength > 0 ||
                                  card.PerTurnDraw > 0 || card.PerTurnEnergy > 0 || card.PerTurnStars > 0;

            if (hasPeriodicDcf)
            {
                double hpCostWeight = (root.PostCombatHeal >= 6 && root.PlayerHp > 24)
                    ? 0.25
                    : (root.PlayerMaxHp > 0 && (double)root.PlayerHp / root.PlayerMaxHp < 0.35 ? 1.65 : 1.0);

                double perTurnNet =
                    card.PerTurnBlock * 1.35 +
                    card.PerTurnDamage * 0.95 +
                    card.PerTurnStrength * 3.8 +
                    card.PerTurnDraw * 4.5 +
                    card.PerTurnEnergy * 6.0 +
                    card.PerTurnStars * 3.2 -
                    card.PerTurnSelfHpLoss * 1.8 * hpCostWeight;

                if (perTurnNet > 0)
                {
                    child.ScalingValue += perTurnNet * futureDiscount * playCount;
                }
            }
            else if (card.Category == CardCategory.Power &&
                     card.GainsStrength == 0 && card.GainsDexterity == 0 && card.GainsPlating == 0 &&
                     card.GainsIntangible == 0 && card.GainsBuffer == 0)
            {
                double triggerBonus = 0.0;
                if (card.TriggerOnExhaustDraw) triggerBonus += 4.5;
                if (card.TriggerOnExhaustBlock > 0) triggerBonus += card.TriggerOnExhaustBlock * 1.2;
                if (card.TriggerOnCardPlayBlock > 0) triggerBonus += card.TriggerOnCardPlayBlock * 3.2;
                if (card.TriggerOnCardPlayDamage > 0) triggerBonus += card.TriggerOnCardPlayDamage * 2.0;

                double basePowerPerTurn = triggerBonus > 0 ? triggerBonus : 3.2;
                if (card.Id.Equals("VICIOUS", StringComparison.OrdinalIgnoreCase))
                {
                    int vulnCardCount = root.Hand.Concat(root.DrawPile).Concat(root.DiscardPile)
                        .Count(c => c.AppliesVulnerable > 0);
                    basePowerPerTurn = Math.Max(basePowerPerTurn, Math.Max(1, vulnCardCount) * 3.2);
                }
                child.ScalingValue += basePowerPerTurn * Math.Max(1.0, futureDiscount) * playCount;
            }
        }

        // Remaining Intangible/Buffer carry-over value beyond this turn's direct defense
        if (card.GainsBuffer > 0 && !dedicatedPowerVal.HasValue)
        {
            child.ScalingValue += card.GainsBuffer * 3.5 * playCount;
        }
        if (card.GainsIntangible > 1 && !dedicatedPowerVal.HasValue)
        {
            child.ScalingValue += (card.GainsIntangible - 1) * 6.0 * playCount;
        }

        if (card.GainsStars > 0) child.ScalingValue += card.GainsStars * 2.5 * playCount;

        // Draw card handling:
        // - Clairvoyant mode: draw real cards from ClairvoyantDrawStream into InHandMask (no blind constant bonus).
        // - Standard zero-cheat mode: keep exact existing infoVal heuristic.
        if (card.Roles.HasFlag(CardRoles.Draw) && !card.EndsTurn && effectiveDrawAmount > 0 && !parent.CannotDrawMore)
        {
            int drawAmt = Math.Max(1, effectiveDrawAmount);
            if (ctx.ClairvoyantMode)
            {
                int totalReqDraw = drawAmt * playCount;
                int drawn = DrawClairvoyantCards(child, totalReqDraw, ctx, ignoreChildCannotDrawMore: true);
                if (drawn > 0)
                {
                    child.ScalingValue += 0.25 * drawn;
                }
                int undrawn = Math.Max(0, totalReqDraw - drawn);
                if (undrawn > 0 && child.DrawCursor >= ctx.ClairvoyantStreamCount && child.Energy > 0)
                {
                    double remInfo = undrawn * (0.4 + Math.Min(3, child.Energy) * 0.6);
                    child.ScalingValue += remInfo;
                }
            }
            else
            {
                double infoVal = child.Energy == 0
                    ? drawAmt * (0.6 + ctx.DrawLookahead.ZeroCostRatio * 2.5)
                    : drawAmt * (1.2 + Math.Min(4, child.Energy) * 2.4 + ctx.DrawLookahead.ZeroCostRatio * 3.0);

                bool isPaidPureDraw = spentEnergy > 0 && card.BaseDamage == 0 && immediateCardBlock == 0 && card.Category != CardCategory.Power;
                if (isPaidPureDraw && parent.Energy <= 3)
                {
                    bool hasPlayableZeroCostDraw = false;
                    for (int j = 0; j < playableHand.Count; j++)
                    {
                        if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0 || (parent.PlayedMask & (1UL << j)) != 0) continue;
                        CardSnapshot other = playableHand[j];
                        if (!other.CostsX && other.Cost == 0 && other.DrawAmount >= 2 && !other.EndsTurn && !other.RequiresOnlyCardInHand)
                        {
                            hasPlayableZeroCostDraw = true;
                            break;
                        }
                    }
                    if (hasPlayableZeroCostDraw)
                    {
                        infoVal *= 0.22;
                    }
                }

                child.ScalingValue += infoVal * playCount;

                // Offering burst-tempo valuation on safe non-lethal turns (prevents static -6 * DefHpWeight from vetoing it)
                bool isOfferingLike = card.Id.Equals("OFFERING", StringComparison.OrdinalIgnoreCase) ||
                                      (immediateSelfHpLoss > 0 && immediateGainsEnergy >= 2 && effectiveDrawAmount >= 3);
                if (isOfferingLike && parent.SelfHpLost + immediateSelfHpLoss < root.PlayerHp)
                {
                    int hpAfter = root.PlayerHp - (parent.SelfHpLost + immediateSelfHpLoss);
                    double hpSafety = hpAfter > 20 ? 1.0 : (hpAfter >= 12 ? 0.65 : 0.25);
                    if (root.RoundNumber <= 2 || root.Enemies.Any(e => e.TotalRawAttackDamage > 0))
                    {
                        child.ScalingValue += 18.0 * hpSafety;
                    }
                }
            }
        }

        // Dark Embrace real exhaust-draw chain (Clairvoyant mode only)
        if (ctx.ClairvoyantMode && cardsExhaustedByPlay > 0 && parent.ActiveDarkEmbrace > 0 && !child.CannotDrawMore)
        {
            int deDrawn = DrawClairvoyantCards(child, parent.ActiveDarkEmbrace * cardsExhaustedByPlay, ctx);
            if (deDrawn > 0)
            {
                child.ScalingValue += 0.25 * deDrawn;
            }
        }

        // Resolve target enemies
        string? targetName = null;
        bool isMultiRandomEnemy = false;
        List<EnemySimState> affectedEnemies;
        if (card.TargetAllEnemies)
        {
            affectedEnemies = child.Enemies.Where(e => !e.IsDeadBeforeAttack).ToList();
        }
        else if (card.TargetRandomEnemy)
        {
            var aliveRand = child.Enemies.Where(e => !e.IsDeadBeforeAttack && e.Hp > 0).ToList();
            if (aliveRand.Count == 1)
            {
                affectedEnemies = aliveRand;
                targetName = aliveRand[0].Name;
            }
            else if (aliveRand.Count >= 2)
            {
                isMultiRandomEnemy = true;
                affectedEnemies = aliveRand;
            }
            else
            {
                affectedEnemies = new List<EnemySimState>();
            }
        }
        else if (targetEnemyIndex >= 0)
        {
            EnemySimState? target = child.Enemies.FirstOrDefault(e => e.Index == targetEnemyIndex);
            targetName = target?.Name;
            // SurroundedPower: playing a single-target card against a BackAttack enemy turns the player to face it
            if (target != null && target.BackAttackSide != 0 && child.CurrentFacing != 0)
            {
                child.CurrentFacing = target.BackAttackSide;
            }
            affectedEnemies = target != null ? new List<EnemySimState> { target } : new List<EnemySimState>();
        }
        else
        {
            affectedEnemies = new List<EnemySimState>();
        }

        bool playerWeak = playerPowers.Weak > 0;
        bool playerIntangible = (playerPowers.Intangible + child.AddedIntangible) > 0;
        double baseVulnMult = playerPowers.VulnerableDamageMult > 0 ? playerPowers.VulnerableDamageMult : 1.5;

        // If Pen Nib was ALREADY at 9 when the turn started, Hook.ModifyDamage pre-multiplied ALL Attack BaseDamage by 2.
        // Un-scale by 0.5 before adding new Strength, then re-apply 2.0 ONLY on the play that actually consumes Pen Nib!
        double attackBasePreScale = (!transformedToGiantRock && card.Category == CardCategory.Attack && ctx.RootPenNibReady) ? 0.5 : 1.0;

        int effectiveBaseDmg = card.BaseDamage;
        if (card.DamageEqualsCurrentBlock)
        {
            // BodySlam dynamically deals damage equal to current Block (+ player's Strength, Weak-scaled)
            double weakMult = playerWeak ? 0.75 : 1.0;
            effectiveBaseDmg = Math.Max(0, (int)Math.Floor((child.Block + root.PlayerPowers.Strength) * weakMult));
            attackBasePreScale = 1.0;
        }
        else if (newlyUpgraded && effectiveBaseDmg > 0)
        {
            int upDelta = card.UpgradeDamageDelta > 0 ? card.UpgradeDamageDelta : 3;
            effectiveBaseDmg += (int)Math.Round(upDelta / attackBasePreScale);
        }

        int multiRandTotalHits = Math.Max(1, card.Hits) * xMultiplier * playCount;
        if (card.TargetRandomEnemy && ctx.ClairvoyantMode && ctx.ClairvoyantRandomTargetIndices.Count > 0)
        {
            for (int hitIdx = 0; hitIdx < multiRandTotalHits; hitIdx++)
            {
                var aliveNow = child.Enemies.Where(e => !e.IsDeadBeforeAttack && e.Hp > 0).ToList();
                if (aliveNow.Count == 0) break;

                EnemySimState hitEnemy;
                if (aliveNow.Count == 1)
                {
                    hitEnemy = aliveNow[0];
                    child.RandomTargetCursor++;
                }
                else
                {
                    int predictedOrigIdx = child.RandomTargetCursor < ctx.ClairvoyantRandomTargetIndices.Count
                        ? ctx.ClairvoyantRandomTargetIndices[child.RandomTargetCursor]
                        : -1;
                    child.RandomTargetCursor++;
                    hitEnemy = aliveNow.FirstOrDefault(e => e.Index == predictedOrigIdx)
                        ?? aliveNow[Math.Abs(predictedOrigIdx) % aliveNow.Count];
                }

                double enemyVulnMult = hitEnemy.HasDebilitate ? (baseVulnMult + (baseVulnMult - 1.0)) : baseVulnMult;
                if (effectiveBaseDmg > 0)
                {
                    int hpBefore = hitEnemy.Hp;
                    int blkBefore = hitEnemy.Block;
                    int dealt = CombatDamageCalculator.SimulateAttackOnEnemyExtended(
                        basePreviewDamage: effectiveBaseDmg,
                        hits: 1,
                        enemyWasAlreadyVulnerable: hitEnemy.WasAlreadyVulnerable,
                        enemyIsNowVulnerable: hitEnemy.IsVulnerable,
                        addedPlayerStrength: parent.AddedStrength,
                        playerIsWeak: playerWeak,
                        enemyIsIntangible: hitEnemy.Profile.Has(EnemyTraitFlags.EnemyIntangible),
                        firstHitBlockAmount: hitEnemy.Profile.Has(EnemyTraitFlags.FirstHitBlock) ? hitEnemy.Profile.FirstHitBlockAmount : 0,
                        thornsDamage: hitEnemy.Profile.Has(EnemyTraitFlags.Thorns) ? hitEnemy.Profile.ThornsDamage : 0,
                        enemyHp: ref hitEnemy.Hp,
                        enemyBlock: ref hitEnemy.Block,
                        enemySlippery: ref hitEnemy.Slippery,
                        enemyHardenedShellRemaining: ref hitEnemy.HardenedShell,
                        enemyHasBeenHit: ref hitEnemy.HasBeenHit,
                        enemyFlutterStacks: ref hitEnemy.FlutterStacks,
                        totalThornsHitsTriggered: out int thornsHits,
                        stunnedByFlutterBreak: out bool flutterBroken,
                        damageMultiplier: penNibMultPlays[0],
                        baseDamagePreScale: attackBasePreScale,
                        enemyHardToKillCap: hitEnemy.HardToKillCap,
                        vulnerableMultiplier: enemyVulnMult);

                    if (flutterBroken && !hitEnemy.StunnedByFlutter && hitEnemy.Hp > 0)
                    {
                        hitEnemy.StunnedByFlutter = true;
                        child.TacticalBonus += 26.0;
                    }

                    int totalEffect = dealt + Math.Max(0, blkBefore - hitEnemy.Block);
                    child.TotalDamageDealt += totalEffect;

                    if (hitEnemy.Profile.Has(EnemyTraitFlags.DazedOnHit) && !hitEnemy.IsDeadBeforeAttack)
                    {
                        int dazedAdded = Math.Max(1, hitEnemy.Profile.PersonalHiveAmount);
                        child.AddedDazedToDraw += dazedAdded;
                        child.TacticalBonus -= (parent.ActiveExhaustBlock > 0 ? 1.75 : 3.5) * dazedAdded;
                    }

                    if (thornsHits > 0 && hitEnemy.Profile.ThornsDamage > 0)
                    {
                        int perThorn = playerIntangible ? 1 : hitEnemy.Profile.ThornsDamage;
                        for (int t = 0; t < thornsHits; t++)
                        {
                            int rem = perThorn;
                            if (child.Block >= rem) { child.Block -= rem; continue; }
                            rem -= child.Block;
                            child.Block = 0;
                            if (rem > 0)
                            {
                                if (child.RemainingBuffer > 0) child.RemainingBuffer--;
                                else child.SelfHpLost += rem;
                            }
                        }
                    }

                    if (hitEnemy.Profile.Has(EnemyTraitFlags.BreakBlockStuns) &&
                        hitEnemy.InitialBlock > 0 && hitEnemy.Block == 0 && !hitEnemy.StunnedByBreakBlock && hitEnemy.Hp > 0)
                    {
                        hitEnemy.StunnedByBreakBlock = true;
                        child.TacticalBonus += 26.0;
                    }
                    if (hitEnemy.Profile.Has(EnemyTraitFlags.HpThresholdStun) &&
                        hitEnemy.InitialHp > hitEnemy.Profile.PlowThreshold &&
                        hitEnemy.Hp > 0 && hitEnemy.Hp <= hitEnemy.Profile.PlowThreshold &&
                        !hitEnemy.StunnedByHpThreshold)
                    {
                        hitEnemy.StunnedByHpThreshold = true;
                        child.TacticalBonus += 24.0;
                    }
                    if (hitEnemy.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable) && hpBefore > 0 && hitEnemy.Hp <= 0)
                    {
                        child.TacticalBonus += 28.0;
                    }
                }

                if (card.AppliesPoison > 0 && !hitEnemy.IsDeadBeforeAttack && TryApplyDebuff(hitEnemy, child))
                {
                    hitEnemy.Poison += card.AppliesPoison;
                    child.TotalDamageDealt += card.AppliesPoison;
                    child.ScalingValue += card.AppliesPoison * 1.2;
                }
            }
            affectedEnemies = new List<EnemySimState>();
        }

        int viciousTriggers = 0;
        int multiRandCount = affectedEnemies.Count;
        for (int affectedIdx = 0; affectedIdx < multiRandCount; affectedIdx++)
        {
            EnemySimState enemy = affectedEnemies[affectedIdx];
            double enemyVulnMult = enemy.HasDebilitate ? (baseVulnMult + (baseVulnMult - 1.0)) : baseVulnMult;

            if (effectiveBaseDmg > 0)
            {
                int hpBefore = enemy.Hp;
                int blkBefore = enemy.Block;
                int totalThornsHits = 0;
                int totalDealtHp = 0;
                int totalHitsAttempted = 0;

                if (isMultiRandomEnemy)
                {
                    int hitsForEnemy = multiRandTotalHits / multiRandCount + (affectedIdx < multiRandTotalHits % multiRandCount ? 1 : 0);
                    if (hitsForEnemy > 0)
                    {
                        totalHitsAttempted = hitsForEnemy;
                        int simHp = enemy.Hp;
                        int simBlk = enemy.Block;
                        int simSlip = enemy.Slippery;
                        int simShell = enemy.HardenedShell;
                        bool simHit = enemy.HasBeenHit;
                        int simFlutter = enemy.FlutterStacks;
                        int dealt = CombatDamageCalculator.SimulateAttackOnEnemyExtended(
                            basePreviewDamage: effectiveBaseDmg,
                            hits: hitsForEnemy,
                            enemyWasAlreadyVulnerable: enemy.WasAlreadyVulnerable,
                            enemyIsNowVulnerable: enemy.IsVulnerable,
                            addedPlayerStrength: parent.AddedStrength,
                            playerIsWeak: playerWeak,
                            enemyIsIntangible: enemy.Profile.Has(EnemyTraitFlags.EnemyIntangible),
                            firstHitBlockAmount: enemy.Profile.Has(EnemyTraitFlags.FirstHitBlock) ? enemy.Profile.FirstHitBlockAmount : 0,
                            thornsDamage: enemy.Profile.Has(EnemyTraitFlags.Thorns) ? enemy.Profile.ThornsDamage : 0,
                            enemyHp: ref simHp,
                            enemyBlock: ref simBlk,
                            enemySlippery: ref simSlip,
                            enemyHardenedShellRemaining: ref simShell,
                            enemyHasBeenHit: ref simHit,
                            enemyFlutterStacks: ref simFlutter,
                            totalThornsHitsTriggered: out totalThornsHits,
                            stunnedByFlutterBreak: out bool flutterBroken,
                            damageMultiplier: penNibMultPlays[0],
                            baseDamagePreScale: attackBasePreScale,
                            enemyHardToKillCap: enemy.HardToKillCap,
                            vulnerableMultiplier: enemyVulnMult);
                        // Clamp HP >= 1 on multi-enemy random hits so Beam Search never assumes a deterministic kill!
                        enemy.Hp = Math.Max(1, simHp);
                        enemy.Block = simBlk;
                        enemy.Slippery = simSlip;
                        enemy.HardenedShell = simShell;
                        enemy.HasBeenHit = simHit;
                        enemy.FlutterStacks = simFlutter;
                        if (flutterBroken && !enemy.StunnedByFlutter && enemy.Hp > 0)
                        {
                            enemy.StunnedByFlutter = true;
                            child.TacticalBonus += 13.0;
                        }
                        totalDealtHp = dealt;
                    }
                }
                else
                {
                    for (int p = 0; p < playCount && enemy.Hp > 0; p++)
                    {
                        int rawCardHits = card.HitsEqualRemainingHand
                            ? Math.Max(0, unplayedRemainingInHand)
                            : Math.Max(1, card.Hits);
                        if (card.ExtraHitRequiresVulnerable && !enemy.IsVulnerable)
                        {
                            rawCardHits = 1;
                        }
                        else if (card.ExtraHitRequiresSelfHpLoss && !(card.ConditionAlreadyMet || parent.SelfHpLost > 0))
                        {
                            rawCardHits = 1;
                        }

                        int hitsThisPlay = rawCardHits * xMultiplier;
                        if (hitsThisPlay <= 0) continue;
                        totalHitsAttempted += hitsThisPlay;

                        double multThisPlay = p < penNibMultPlays.Length ? penNibMultPlays[p] : 1.0;
                        int dealt = CombatDamageCalculator.SimulateAttackOnEnemyExtended(
                            basePreviewDamage: effectiveBaseDmg,
                            hits: hitsThisPlay,
                            enemyWasAlreadyVulnerable: enemy.WasAlreadyVulnerable,
                            enemyIsNowVulnerable: enemy.IsVulnerable,
                            addedPlayerStrength: parent.AddedStrength,
                            playerIsWeak: playerWeak,
                            enemyIsIntangible: enemy.Profile.Has(EnemyTraitFlags.EnemyIntangible),
                            firstHitBlockAmount: enemy.Profile.Has(EnemyTraitFlags.FirstHitBlock) ? enemy.Profile.FirstHitBlockAmount : 0,
                            thornsDamage: enemy.Profile.Has(EnemyTraitFlags.Thorns) ? enemy.Profile.ThornsDamage : 0,
                            enemyHp: ref enemy.Hp,
                            enemyBlock: ref enemy.Block,
                            enemySlippery: ref enemy.Slippery,
                            enemyHardenedShellRemaining: ref enemy.HardenedShell,
                            enemyHasBeenHit: ref enemy.HasBeenHit,
                            enemyFlutterStacks: ref enemy.FlutterStacks,
                            totalThornsHitsTriggered: out int thornsHits,
                            stunnedByFlutterBreak: out bool flutterBroken,
                            damageMultiplier: multThisPlay,
                            baseDamagePreScale: attackBasePreScale,
                            enemyHardToKillCap: enemy.HardToKillCap,
                            vulnerableMultiplier: enemyVulnMult);

                        if (flutterBroken && !enemy.StunnedByFlutter && enemy.Hp > 0)
                        {
                            enemy.StunnedByFlutter = true;
                            child.TacticalBonus += 26.0;
                        }

                        totalDealtHp += dealt;
                        totalThornsHits += thornsHits;
                    }
                }

                int totalEffect = totalDealtHp + Math.Max(0, blkBefore - enemy.Block);
                child.TotalDamageDealt += totalEffect;

                // PersonalHivePower (Entomancer): encourage heavy single hits & suppress multi-hit chips,
                // without ever driving solid single-hit attacks negative (prevents pacifist stall).
                if (enemy.Profile.Has(EnemyTraitFlags.DazedOnHit) && !enemy.IsDeadBeforeAttack && totalHitsAttempted > 0)
                {
                    int dazedAdded = Math.Max(1, enemy.Profile.PersonalHiveAmount) * totalHitsAttempted;
                    int drawCount = Math.Max(3, ctx.Snapshot.DrawPile.Count);
                    int existingJunk = ctx.Snapshot.DrawPile.Count(c => c.Category is CardCategory.Status or CardCategory.Curse);
                    int effectiveCleanDraw = Math.Max(4, drawCount - Math.Min(drawCount - 3, existingJunk));
                    double drawUrgency = Math.Clamp(10.0 / effectiveCleanDraw, 0.85, 1.50);

                    bool isLowEffOrMultiChip = (totalHitsAttempted >= 2 && (totalEffect / (double)totalHitsAttempted) < 10.0)
                                               || totalEffect < 7;
                    double lowEffMult = isLowEffOrMultiChip ? 1.45 : 1.0;

                    double hivePen = 0.0;
                    for (int k = 1; k <= dazedAdded; k++)
                    {
                        int cumDazed = child.AddedDazedToDraw + k;
                        double marginal = 3.5 * drawUrgency + (cumDazed >= 4 ? 1.8 * (cumDazed - 3) : 0.0);
                        hivePen += marginal * lowEffMult;
                    }

                    // FeelNoPain turns end-of-turn Ethereal Dazed into free Block
                    if (parent.ActiveExhaustBlock > 0)
                    {
                        hivePen *= 0.5;
                    }

                    // Hard cap for solid single-hit attacks (>= 8 dmg): guarantee positive net value!
                    if (totalHitsAttempted == 1 && totalEffect >= 8)
                    {
                        hivePen = Math.Min(hivePen, totalEffect * 0.45);
                    }

                    child.AddedDazedToDraw += dazedAdded;
                    child.TacticalBonus -= hivePen;
                }

                // Thorns recoil is ValueProp.Unpowered: Block -> Buffer -> SelfHpLost (Osty does NOT absorb Thorns!)
                if (totalThornsHits > 0 && enemy.Profile.ThornsDamage > 0)
                {
                    int perThorn = playerIntangible ? 1 : enemy.Profile.ThornsDamage;
                    for (int t = 0; t < totalThornsHits; t++)
                    {
                        int rem = perThorn;
                        if (child.Block >= rem)
                        {
                            child.Block -= rem;
                            continue;
                        }
                        rem -= child.Block;
                        child.Block = 0;

                        if (rem > 0)
                        {
                            if (child.RemainingBuffer > 0)
                            {
                                child.RemainingBuffer--;
                            }
                            else
                            {
                                child.SelfHpLost += rem;
                            }
                        }
                    }
                }

                // Burrowed (BreakBlockStuns): breaking enemy's initial block stuns it immediately!
                if (enemy.Profile.Has(EnemyTraitFlags.BreakBlockStuns) &&
                    enemy.InitialBlock > 0 && enemy.Block == 0 && !enemy.StunnedByBreakBlock && enemy.Hp > 0)
                {
                    enemy.StunnedByBreakBlock = true;
                    child.TacticalBonus += 26.0;
                }

                // Plow (HpThresholdStun): dropping enemy below threshold stuns it
                if (enemy.Profile.Has(EnemyTraitFlags.HpThresholdStun) &&
                    enemy.InitialHp > enemy.Profile.PlowThreshold &&
                    enemy.Hp > 0 && enemy.Hp <= enemy.Profile.PlowThreshold &&
                    !enemy.StunnedByHpThreshold)
                {
                    enemy.StunnedByHpThreshold = true;
                    child.TacticalBonus += 24.0;
                }

                // MultiPhaseAdaptable (Test Subject): pushing to 0 HP still has progress value, just not +5000 AllDead
                if (enemy.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable) && hpBefore > 0 && enemy.Hp <= 0)
                {
                    child.TacticalBonus += 28.0;
                }

                // Feed permanent MaxHP fatal bonus (non-minion, non-Adaptable, non-partial-Reattach)
                if (card.Id.Equals("FEED", StringComparison.OrdinalIgnoreCase) &&
                    hpBefore > 0 && enemy.Hp <= 0 &&
                    !enemy.IsMinion &&
                    !enemy.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable))
                {
                    bool partialReattach = enemy.Profile.Has(EnemyTraitFlags.Reattach) &&
                        child.Enemies.Any(o => o != enemy && o.Profile.Has(EnemyTraitFlags.Reattach) && !o.IsTrulyDeadByEndOfTurn);
                    if (!partialReattach)
                    {
                        child.FeedMaxHpGained += card.IsUpgraded ? 4 : 3;
                        child.TacticalBonus += card.IsUpgraded ? 52.0 : 45.0;
                    }
                }
            }

            // Apply debuffs in exact sts2.dll order, gated by ArtifactPower!
            // Malaise applies StrengthDown -> Weak; Uppercut/most cards apply Weak -> Vulnerable -> StrengthDown -> Poison -> Doom.
            int debuffMult = card.CostsX ? xMultiplier * playCount : playCount;
            if (debuffMult > 0 && !enemy.IsDeadBeforeAttack)
            {
                bool isMalaiseOrder = card.Id.Equals("MALAISE", StringComparison.OrdinalIgnoreCase);
                if (isMalaiseOrder)
                {
                    if (card.AppliesStrengthDown > 0 && TryApplyDebuff(enemy, child))
                    {
                        enemy.AddedStrengthDown += card.AppliesStrengthDown * debuffMult;
                    }
                    if (card.AppliesWeak > 0 && TryApplyDebuff(enemy, child))
                    {
                        enemy.IsWeak = true;
                        enemy.AddedWeak += card.AppliesWeak * debuffMult;
                        child.ScalingValue += 2.5 * playCount;
                    }
                }
                else
                {
                    if (card.AppliesWeak > 0 && TryApplyDebuff(enemy, child))
                    {
                        enemy.IsWeak = true;
                        enemy.AddedWeak += card.AppliesWeak * debuffMult;
                        child.ScalingValue += 2.5 * playCount;
                    }
                    if (card.AppliesVulnerable > 0 && TryApplyDebuff(enemy, child))
                    {
                        enemy.IsVulnerable = true;
                        enemy.AddedVulnerable += card.AppliesVulnerable * debuffMult;
                        viciousTriggers++;
                        child.ScalingValue += 3.0 * playCount;
                    }
                    if (card.AppliesStrengthDown > 0 && TryApplyDebuff(enemy, child))
                    {
                        enemy.AddedStrengthDown += card.AppliesStrengthDown * debuffMult;
                    }
                }

                if (card.EnemyStrengthGain > 0)
                {
                    enemy.AddedStrengthUp += card.EnemyStrengthGain * playCount;
                    if (!enemy.IsTrulyDeadByEndOfTurn)
                    {
                        int enemyMultiHits = Math.Max(1, enemy.Source.SafeHits.Sum(h => Math.Max(1, h.Repeats)));
                        double futureRisk = card.EnemyStrengthGain * 7.5 * enemyMultiHits * Math.Min(3.0, Math.Max(1.0, ctx.EstimatedRemainingTurns - 1.0));
                        child.TacticalBonus -= futureRisk * playCount;
                    }
                }
                if (card.AppliesPoison > 0 && TryApplyDebuff(enemy, child))
                {
                    int poisonGain = isMultiRandomEnemy
                        ? Math.Max(0, card.AppliesPoison * (multiRandTotalHits / multiRandCount + (affectedIdx < multiRandTotalHits % multiRandCount ? 1 : 0)))
                        : card.AppliesPoison * debuffMult;
                    if (isMultiRandomEnemy)
                    {
                        // Clamp poison on multi-enemy random flask so solver doesn't assume a deterministic Poison kill
                        int maxSafePoison = Math.Max(enemy.Poison, enemy.Hp - 1);
                        enemy.Poison = Math.Min(enemy.Poison + poisonGain, maxSafePoison);
                    }
                    else
                    {
                        enemy.Poison += poisonGain;
                    }
                    child.TotalDamageDealt += poisonGain;
                    child.ScalingValue += poisonGain * 1.2;
                }
                if (card.AppliesDoom > 0 && TryApplyDebuff(enemy, child))
                {
                    enemy.Doom += card.AppliesDoom * debuffMult;
                    child.ScalingValue += card.AppliesDoom * 0.9 * debuffMult;
                }
            }
        }

        // ViciousPower: draws Amount cards for each non-Artifact Vulnerable application
        if (viciousTriggers > 0 && parent.ActiveViciousDraw > 0 && !child.CannotDrawMore)
        {
            int vDraw = parent.ActiveViciousDraw * viciousTriggers;
            if (ctx.ClairvoyantMode)
            {
                int drawn = DrawClairvoyantCards(child, vDraw, ctx);
                if (drawn > 0) child.ScalingValue += 0.25 * drawn;
            }
            else
            {
                child.ScalingValue += vDraw * (1.2 + Math.Min(4, child.Energy) * 2.2 + ctx.DrawLookahead.ZeroCostRatio * 2.8);
            }
        }

        // SurroundedPower.AfterDeath: if only one side of BackAttack enemies remains alive, auto-face it!
        if (child.CurrentFacing != 0)
        {
            var aliveBack = child.Enemies.Where(e => !e.IsDeadBeforeAttack).ToList();
            if (aliveBack.Count > 0)
            {
                if (aliveBack.All(e => e.BackAttackSide == -1)) child.CurrentFacing = -1;
                else if (aliveBack.All(e => e.BackAttackSide == 1)) child.CurrentFacing = 1;
            }
        }

        // WitheringPresencePower (Aeonglass): after every 6 cards played, add Wither directly to Hand & reset to 6
        if (child.WitherCountdown > 0 && child.Enemies.Any(e => !e.IsDeadBeforeAttack && e.Source.WitherCountdown > 0))
        {
            for (int p = 0; p < playCount; p++)
            {
                child.WitherCountdown--;
                if (child.WitherCountdown <= 0)
                {
                    child.GeneratedWitherInHandCount++;
                    child.WitherCountdown = 6;
                }
            }
        }

        // Unupgraded TrueGrit exact random exhaust via cloned CombatCardSelection RNG (Clairvoyant mode)
        bool trueGritExactHit = false;
        if (!card.IsUpgraded &&
            card.Id.Equals("TRUE_GRIT", StringComparison.OrdinalIgnoreCase) &&
            ctx.ClairvoyantMode &&
            root.ClairvoyantCardSelectRng != null)
        {
            var remCandidates = new List<(bool IsPlayablePool, int Idx)>();
            var usedP = new HashSet<int>();
            var usedU = new HashSet<int>();

            foreach (CardSnapshot origCard in root.Hand)
            {
                int matchedP = -1;
                for (int j = 0; j < ctx.ClairvoyantStreamStart && j < playableHand.Count; j++)
                {
                    if (!usedP.Contains(j) && ReferenceEquals(playableHand[j], origCard))
                    {
                        matchedP = j;
                        break;
                    }
                }
                if (matchedP >= 0)
                {
                    usedP.Add(matchedP);
                    if (matchedP != handIdx && (child.InHandMask & (1UL << matchedP)) != 0 && (child.PlayedMask & (1UL << matchedP)) == 0)
                    {
                        remCandidates.Add((true, matchedP));
                    }
                    continue;
                }

                for (int u = 0; u < ctx.UnplayableHand.Count; u++)
                {
                    if (!usedU.Contains(u) && ReferenceEquals(ctx.UnplayableHand[u], origCard))
                    {
                        usedU.Add(u);
                        if ((child.ExhaustedUnplayableMask & (1UL << u)) == 0)
                        {
                            remCandidates.Add((false, u));
                        }
                        break;
                    }
                }
            }

            // Append any cards drawn later in the turn (or generated by Infernal Blade) that remain in hand
            for (int j = ctx.ClairvoyantStreamStart; j < playableHand.Count; j++)
            {
                if (j != handIdx && (child.InHandMask & (1UL << j)) != 0 && (child.PlayedMask & (1UL << j)) == 0)
                {
                    remCandidates.Add((true, j));
                }
            }

            if (remCandidates.Count > 0)
            {
                IClairvoyantRng selRng = root.ClairvoyantCardSelectRng.Clone();
                for (int skip = 0; skip < parent.CardSelectCursor; skip++)
                {
                    selRng.NextInt(0, Math.Max(1, remCandidates.Count));
                }
                int pickPos = selRng.NextInt(0, remCandidates.Count);
                child.CardSelectCursor++;
                var (isPlayablePool, hitIdx) = remCandidates[pickPos];
                if (isPlayablePool)
                {
                    child.PlayedMask |= (1UL << hitIdx);
                }
                else
                {
                    child.ExhaustedUnplayableMask |= (1UL << hitIdx);
                }
                // Exact card was removed from hand masks, so do not double-subtract in DrawClairvoyantCards
                child.ExhaustedSelectedCardsInSim = Math.Max(0, child.ExhaustedSelectedCardsInSim - playCount);
                trueGritExactHit = true;
            }
        }

        // InfernalBlade exact 0-cost generated Attack card (Clairvoyant mode)
        if (card.Id.Equals("INFERNAL_BLADE", StringComparison.OrdinalIgnoreCase) &&
            ctx.ClairvoyantMode &&
            ctx.InfernalBladeCardIndex >= 0 &&
            (child.InHandMask & (1UL << ctx.InfernalBladeCardIndex)) == 0)
        {
            int curHandCount = System.Numerics.BitOperations.PopCount(child.InHandMask & ~child.PlayedMask) +
                               ctx.UnplayableHand.Count - System.Numerics.BitOperations.PopCount(child.ExhaustedUnplayableMask);
            if (curHandCount < 10)
            {
                child.InHandMask |= (1UL << ctx.InfernalBladeCardIndex);
                child.ScalingValue += 0.5;
            }
        }

        // Prevent Burning Pact / True Grit / Fiend Fire / Stoke from exhausting the sole remaining damage source
        // across the combat deck while enemies are still alive (prevents infinite-loop softlocks).
        if (!child.AllTrulyDead && !ctx.PlayerHasPassiveDamagePower &&
            (card.ExhaustsSelectedHandCards > 0 || card.ExhaustsAllOtherHandCards))
        {
            int alreadyPlayedNonExhaustDamage = 0;
            int otherHandDamage = 0;
            int otherHandNonDamage = 0;
            ulong checkPlayedMask = trueGritExactHit ? child.PlayedMask : parent.PlayedMask;
            ulong checkExUnpMask = trueGritExactHit ? child.ExhaustedUnplayableMask : parent.ExhaustedUnplayableMask;

            for (int u = 0; u < ctx.UnplayableHand.Count; u++)
            {
                if ((checkExUnpMask & (1UL << u)) != 0) continue;
                if (CardSelectionScorer.IsCombatDamageSource(ctx.UnplayableHand[u])) otherHandDamage++;
                else otherHandNonDamage++;
            }

            for (int j = 0; j < playableHand.Count; j++)
            {
                if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0) continue;
                CardSnapshot hc = playableHand[j];
                bool isDmg = CardSelectionScorer.IsCombatDamageSource(hc);
                if ((checkPlayedMask & (1UL << j)) != 0)
                {
                    if ((parent.PlayedMask & (1UL << j)) != 0 &&
                        isDmg &&
                        !hc.Dynamics.HasFlag(CardDynamics.Exhaust) &&
                        (!parent.ExhaustedNonAttacksInSim || hc.Category == CardCategory.Attack))
                    {
                        alreadyPlayedNonExhaustDamage++;
                    }
                }
                else
                {
                    if (isDmg) otherHandDamage++;
                    else otherHandNonDamage++;
                }
            }

            int safeDamageOutsideRemainingHand = ctx.NonHandDamageCards + alreadyPlayedNonExhaustDamage +
                (CardSelectionScorer.IsCombatDamageSource(card) && !card.Dynamics.HasFlag(CardDynamics.Exhaust) ? 1 : 0);

            if (card.ExhaustsAllOtherHandCards)
            {
                if (safeDamageOutsideRemainingHand == 0)
                {
                    child.TacticalBonus -= 1000.0;
                }
            }
            else if (trueGritExactHit)
            {
                if (safeDamageOutsideRemainingHand + otherHandDamage <= 0)
                {
                    child.TacticalBonus -= 1000.0;
                }
            }
            else if (card.ExhaustsSelectedHandCards > 0)
            {
                int forcedDamageExhaust = Math.Min(otherHandDamage, Math.Max(0, card.ExhaustsSelectedHandCards - otherHandNonDamage));
                int remainingDamageAfterPlay = safeDamageOutsideRemainingHand + otherHandDamage - forcedDamageExhaust;
                if (forcedDamageExhaust > 0 && remainingDamageAfterPlay <= 0)
                {
                    child.TacticalBonus -= 1000.0;
                }
                else if (!card.IsUpgraded &&
                         card.Id.Equals("TRUE_GRIT", StringComparison.OrdinalIgnoreCase) &&
                         safeDamageOutsideRemainingHand == 0 &&
                         otherHandDamage == 1 &&
                         otherHandNonDamage >= 1)
                {
                    child.TacticalBonus -= 250.0;
                }
            }
        }

        // Long / multi-phase fight guard: avoid Fiend Fire / Stoke permanently burning core Powers & non-basic cards
        // on non-lethal turns against high-HP or multi-phase enemies (exempts lethal clears, short fights, and junk hands).
        if (card.ExhaustsAllOtherHandCards && !child.AllTrulyDead)
        {
            bool hasNonMinionAlive = child.Enemies.Any(e =>
                !e.IsDeadBeforeAttack &&
                !e.Source.SafePowers.Any(p => p.Id.Contains("MINION", StringComparison.OrdinalIgnoreCase)));
            int remainingNonMinionHp = child.Enemies
                .Where(e => !e.IsDeadBeforeAttack &&
                            (!hasNonMinionAlive || !e.Source.SafePowers.Any(p => p.Id.Contains("MINION", StringComparison.OrdinalIgnoreCase))))
                .Sum(e => Math.Max(0, e.Hp) + Math.Max(0, e.Block));
            bool hasMultiPhaseAlive = child.Enemies.Any(e =>
                !e.IsDeadBeforeAttack && e.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable));

            if (remainingNonMinionHp >= 140 || hasMultiPhaseAlive)
            {
                double earlyBossMult = (ctx.Snapshot.RoomTypeTag == "Boss" && ctx.Snapshot.RoundNumber <= 2) ? 1.4 : 1.0;
                double burnPenalty = 0.0;

                static double ScoreBurnedCardPenalty(CardSnapshot burned, double mult)
                {
                    if (burned.Category is CardCategory.Status or CardCategory.Curse) return 0.0;
                    if (burned.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
                        burned.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return 0.0;
                    if (burned.Category == CardCategory.Power) return 15.0 * mult;
                    if (burned.Category is CardCategory.Attack or CardCategory.Skill) return 6.0 * mult;
                    return 0.0;
                }

                foreach (CardSnapshot uc in ctx.UnplayableHand)
                {
                    burnPenalty += ScoreBurnedCardPenalty(uc, earlyBossMult);
                }

                for (int j = 0; j < playableHand.Count; j++)
                {
                    if (j == handIdx || (parent.InHandMask & (1UL << j)) == 0 || (parent.PlayedMask & (1UL << j)) != 0) continue;
                    burnPenalty += ScoreBurnedCardPenalty(playableHand[j], earlyBossMult);
                }

                child.TacticalBonus -= burnPenalty;
            }
        }

        int origEnemyIndex = targetEnemyIndex >= 0 ? targetEnemyIndex : -1;
        child.Steps.Add(new PlannedCardAction(card.Title, targetName, card.Id, origEnemyIndex, card.IsUpgraded));
        return child;
    }

    private static int playerIntangibleForGalv(int intangibleStacks, int dmg)
        => intangibleStacks > 0 ? Math.Min(1, dmg) : dmg;

    private static bool TryApplyDebuff(EnemySimState e, SimNode child)
    {
        if (e.Artifact > 0)
        {
            e.Artifact--;
            child.TacticalBonus += 2.0; // Small credit for stripping Artifact
            return false;
        }
        return true;
    }

    private static int ComputeAddedFlameBarrierDamage(SimNode node)
    {
        if (node.AddedFlameBarrier <= 0) return 0;
        int total = 0;
        foreach (EnemySimState e in node.Enemies)
        {
            if (e.SkipsEnemyAttack || e.Hp <= 0) continue;
            int hits = e.Source.SafeHits.Sum(h => Math.Max(0, h.Repeats));
            if (hits <= 0) continue;
            int perHit = e.Profile.Has(EnemyTraitFlags.EnemyIntangible)
                ? Math.Min(1, node.AddedFlameBarrier)
                : node.AddedFlameBarrier;
            total += Math.Min(e.Hp + e.Block, perHit * hits);
        }
        return total;
    }

    private static void ApplyNonAttackAoEDamage(SimNode child, int dmg)
    {
        if (dmg <= 0) return;
        foreach (EnemySimState enemy in child.Enemies)
        {
            if (enemy.IsDeadBeforeAttack) continue;
            int eff = enemy.Profile.Has(EnemyTraitFlags.EnemyIntangible) ? Math.Min(1, dmg) : dmg;
            int absorb = Math.Min(enemy.Block, eff);
            enemy.Block -= absorb;
            int hpDmg = Math.Min(enemy.Hp, eff - absorb);
            enemy.Hp -= hpDmg;
            child.TotalDamageDealt += hpDmg + absorb;
        }
    }

    private static string BuildNodeSignature(SimNode node)
    {
        int flags = (node.ActiveExhaustDraw ? 1 : 0)
            | (node.DoubleNextAttack ? 2 : 0)
            | (node.DoubleNextSkill ? 4 : 0)
            | (node.DoubleNextPower ? 8 : 0)
            | (node.ActiveOnAttackBlock > 0 ? 16 : 0)
            | (node.ActiveOnCardPlayBlock > 0 ? 32 : 0)
            | (node.ActiveExhaustBlock > 0 ? 64 : 0)
            | (node.TurnEnded ? 128 : 0)
            | (node.PlayedSkillThisTurn ? 256 : 0)
            | (node.PaelsLegionConsumed ? 512 : 0)
            | (node.AddedColossus ? 1024 : 0)
            | (node.AppliedNoBlockThisTurn ? 2048 : 0)
            | (node.HasTheGambit ? 4096 : 0)
            | (node.PlayedTheGambitThisTurn ? 8192 : 0)
            | (node.ExhaustedAllHandInSim ? (1 << 14) : 0)
            | (node.ExhaustedNonAttacksInSim ? (1 << 15) : 0)
            | (node.AddedRetainsBlock ? (1 << 16) : 0)
            | (node.PrimalForceActive ? (1 << 17) : 0)
            | (node.PrimalForceUpgraded ? (1 << 18) : 0);

        // Compact collision-free per-enemy state hash (Hp/Block/Vuln/Weak/Poison/Doom/HasBeenHit/Str/Stunned/Slippery/Shell/Artifact)
        int enemyHash = 17;
        foreach (EnemySimState e in node.Enemies)
        {
            unchecked
            {
                enemyHash = enemyHash * 31 + e.Hp;
                enemyHash = enemyHash * 31 + e.Block;
                enemyHash = enemyHash * 31 + e.Poison;
                enemyHash = enemyHash * 31 + e.Doom;
                enemyHash = enemyHash * 31 + e.AddedStrengthUp * 7 + e.AddedStrengthDown;
                enemyHash = enemyHash * 31 + e.Slippery;
                enemyHash = enemyHash * 31 + e.HardenedShell;
                enemyHash = enemyHash * 31 + e.Artifact;
                enemyHash = enemyHash * 31 + e.FlutterStacks;
                int eb = (e.IsVulnerable ? 1 : 0)
                    | (e.IsWeak ? 2 : 0)
                    | (e.HasBeenHit ? 4 : 0)
                    | (e.StunnedByBreakBlock ? 8 : 0)
                    | (e.StunnedByHpThreshold ? 16 : 0)
                    | (e.StunnedByFlutter ? 32 : 0);
                enemyHash = enemyHash * 31 + eb;
            }
        }

        int relicSig = node.Relics.PenNibCounter
            | (node.Relics.NunchakuCounter << 4)
            | (Math.Min(15, node.Relics.AttacksPlayedThisTurn) << 8)
            | (Math.Min(15, node.Relics.CardsPlayedThisTurn) << 12)
            | (Math.Min(15, node.Relics.SkillsPlayedThisTurn) << 16);

        int defLayerSig = node.RemainingOstyHp
            | (Math.Min(15, node.RemainingBuffer) << 10)
            | (Math.Min(15, node.AddedIntangible) << 14)
            | (Math.Min(7, node.RemainingFreeAttacks) << 18)
            | (Math.Min(7, node.RemainingFreeCards) << 21)
            | (node.CannotDrawMore ? (1 << 24) : 0)
            | (node.PlayedBoundCardThisTurn ? (1 << 25) : 0);

        return $"{node.PlayedMask}:{node.UpgradedMask}:{node.InHandMask}:{node.DrawCursor}:{node.ActiveDarkEmbrace}:{node.ActiveViciousDraw}:{node.RandomTargetCursor}:{node.CardSelectCursor}:{node.ExhaustedUnplayableMask}:{flags}:{node.Energy}:{node.Stars}:{node.Block}:{node.SelfHpLost}:{defLayerSig}:{relicSig}:{node.AddedStrength}:{node.AddedDexterity}:{node.AddedPlating}:{node.ActiveRuptureStacks}:{node.AddedMaxEnergyPerTurn}:{node.FeedMaxHpGained}:{node.HandAttackCostReduction}:{node.AddedFlameBarrier}:{node.CurrentFacing}:{node.EchoFormRemaining}:{node.RemainingUnmovableCharges}:{node.AddedPlayerTainted}:{node.AddedCrimsonMantleSelfDamage}:{node.RemainingArtifact}:{node.AddedDazedToDraw}:{node.ExhaustedSelectedCardsInSim}:{node.WitherCountdown}:{node.GeneratedWitherInHandCount}:{enemyHash}";
    }

    private static void AddIfBest(
        Dictionary<string, SimNode> defMap,
        Dictionary<string, SimNode> aggMap,
        SimNode candidate,
        SolverContext ctx)
    {
        string sig = BuildNodeSignature(candidate);
        if (!defMap.TryGetValue(sig, out SimNode? existingDef) || ScoreDefensive(candidate, ctx) > ScoreDefensive(existingDef, ctx))
        {
            defMap[sig] = candidate;
        }
        if (!aggMap.TryGetValue(sig, out SimNode? existingAgg) || ScoreAggressive(candidate, ctx) > ScoreAggressive(existingAgg, ctx))
        {
            aggMap[sig] = candidate;
        }
    }

    private static double ComputeTacticalAdjustments(SimNode node, DetailedDefenseOutcome detail, SolverContext ctx)
    {
        double bonus = node.TacticalBonus;

        // 1. FullBlockStuns (Bowlbug Rock IMBALANCED): huge stun bonus when full-blocking its attack!
        foreach (EnemySimState e in node.Enemies)
        {
            if (e.Profile.Has(EnemyTraitFlags.FullBlockStuns) &&
                !e.SkipsEnemyAttack &&
                detail.FullBlockedEnemyIndices.Contains(e.Index))
            {
                bonus += 32.0;
            }

            // 2. PainfulStabs: penalize every unblocked hit that shuffles Wounds/Dazes
            if (e.Profile.Has(EnemyTraitFlags.PainfulStabs) &&
                detail.UnblockedHitsByEnemy.TryGetValue(e.Index, out int hits) && hits > 0)
            {
                bonus -= hits * 7.5;
            }

            // 3. WakeOnHpDamage (Asleep Lagavulin/Beetle): heavily penalize chip damage that wakes sleeper without killing
            if (e.Profile.Has(EnemyTraitFlags.WakeOnHpDamage) &&
                e.Source.TotalRawAttackDamage == 0 &&
                !e.IsTrulyDeadByEndOfTurn)
            {
                int hpChipped = e.InitialHp - e.Hp;
                if (hpChipped > 0)
                {
                    // Only allow waking if dealing massive burst (>= 38% max HP or >= 32 dmg); otherwise heavy penalty!
                    bool massiveBurst = hpChipped >= 32 || (e.InitialHp > 0 && hpChipped >= e.InitialHp * 0.38);
                    if (!massiveBurst)
                    {
                        bonus -= 42.0 + hpChipped * 0.5;
                    }
                }
            }
        }

        // 4. Multi-enemy focus-fire convexity vs Reattach balanced-HP inversion
        if (node.Enemies.Length >= 2)
        {
            if (ctx.HasMultiReattach)
            {
                var reattachList = node.Enemies.Where(e => e.Profile.Has(EnemyTraitFlags.Reattach)).ToList();
                int deadReattach = reattachList.Count(e => e.IsTrulyDeadByEndOfTurn);
                bool allReattachDead = deadReattach == reattachList.Count;

                if (deadReattach > 0 && !allReattachDead)
                {
                    // Knocking down a Reattach segment skips its attack for 2 turns & halves its HP on revive!
                    double knockBonus = reattachList.Count <= 2 ? 22.0 : 14.0;
                    bonus += knockBonus * deadReattach;
                }
                if (!allReattachDead)
                {
                    double focusPotential = 0.0;
                    foreach (EnemySimState e in reattachList)
                    {
                        if (e.InitialHp <= 0) continue;
                        double ratio = Math.Clamp((double)(e.InitialHp - Math.Max(0, e.Hp)) / e.InitialHp, 0.0, 1.0);
                        focusPotential += ratio * ratio;
                    }
                    bonus += focusPotential * 6.5;
                }
            }
            else
            {
                // Check CrabRagePower (Kaiser Crab claws: killing one claw gives the survivor +6 Strength & +99 Block!)
                var crabRageClaws = node.Enemies
                    .Where(e => e.Source.SafePowers.Any(p => p.Id.Contains("CRAB_RAGE", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (crabRageClaws.Count >= 2)
                {
                    int deadClaws = crabRageClaws.Count(e => e.IsTrulyDeadByEndOfTurn);
                    var survivingClaw = crabRageClaws.FirstOrDefault(e => !e.IsTrulyDeadByEndOfTurn);
                    if (deadClaws == 1 && survivingClaw != null && survivingClaw.Hp > 45)
                    {
                        // Penalize triggering +6 Str / +99 Block CrabRage while the other claw still has high HP!
                        bonus -= 45.0;
                    }
                    else if (deadClaws == 0)
                    {
                        double avgHp = crabRageClaws.Average(e => (double)e.Hp);
                        double spread = crabRageClaws.Average(e => Math.Abs(e.Hp - avgHp));
                        bonus -= spread * 0.30;
                    }
                }
                else
                {
                    // Boss + High-HP Minion (e.g. Queen 400 HP + TorchHeadAmalgam 199 HP):
                    // Killing the Boss ends combat immediately, whereas wasting turns killing a tanky Minion enrages Queen!
                    // Exception: if a tanky Minion scales out of control (Str >= 4 or Hp <= 70) while the Boss still has > 160 HP,
                    // lift the minion damage penalty so the solver can answer the runaway threat.
                    EnemySimState? primaryBoss = node.Enemies.FirstOrDefault(e => !e.IsMinion && !e.IsTrulyDeadByEndOfTurn && e.Source.MaxHp >= 200);
                    bool hasTankMinion = node.Enemies.Any(e => e.IsMinion && e.Source.MaxHp >= 100);
                    if (primaryBoss != null && hasTankMinion)
                    {
                        bool bossHighHp = primaryBoss.Hp + primaryBoss.Block > 160;
                        bool anyRunawayMinion = bossHighHp && node.Enemies.Any(e =>
                            e.IsMinion && e.Source.MaxHp >= 100 && !e.IsTrulyDeadByEndOfTurn &&
                            (e.Source.Strength >= 4 || e.Source.Hp <= 70));

                        foreach (EnemySimState e in node.Enemies)
                        {
                            int dmgDealtToE = Math.Max(0, e.InitialHp - Math.Max(0, e.Hp)) + Math.Max(0, e.InitialBlock - e.Block);
                            if (dmgDealtToE <= 0) continue;
                            if (!e.IsMinion && e.Source.MaxHp >= 200)
                            {
                                bonus += dmgDealtToE * (anyRunawayMinion ? 0.10 : 0.45);
                            }
                            else if (e.IsMinion && e.Source.MaxHp >= 100 && !e.IsTrulyDeadByEndOfTurn)
                            {
                                bool isRunawayThreat = bossHighHp && (e.Source.Strength >= 4 || e.Source.Hp <= 70);
                                if (!isRunawayThreat)
                                {
                                    bonus -= dmgDealtToE * 0.65;
                                }
                            }
                        }
                    }
                    else
                    {
                        // Standard multi-enemy: convex focus-fire potential sum((dmgRatio)^2) encourages killing one fast
                        double focusPotential = 0.0;
                        foreach (EnemySimState e in node.Enemies)
                        {
                            if (e.InitialHp <= 0) continue;
                            double ratio = Math.Clamp((double)(e.InitialHp - Math.Max(0, e.Hp)) / e.InitialHp, 0.0, 1.0);
                            focusPotential += ratio * ratio;
                        }
                        bonus += focusPotential * 6.5;
                    }
                }
            }
        }

        // 5. End-of-turn Relic bonuses (Pocketwatch, Art of War) when fight isn't ending this turn
        if (!node.AllTrulyDead)
        {
            if (node.Relics.HasPocketwatch && node.Relics.CardsPlayedThisTurn <= 3)
            {
                bonus += 11.0;
            }
            if (node.Relics.HasArtOfWar && node.Relics.AttacksPlayedThisTurn == 0)
            {
                bonus += 7.5;
            }
        }

        // 6. Self-HP Blood-Energy waste guard: NEVER pay HP for Offering/Bloodletting and leave that energy unspent!
        if (!node.AllTrulyDead && node.BloodEnergyGained > 0 && node.Energy > 0)
        {
            int wastedBloodEnergy = Math.Min(node.Energy, node.BloodEnergyGained);
            bonus -= wastedBloodEnergy * 12.0;
        }

        // 7. Unplayed end-of-turn Status/Curse non-HP debuff penalties (Doubt / Shame / Debt)
        if (!node.AllDeadBeforeAttack)
        {
            ComputeUnplayedHandPenalties(ctx, node.PlayedMask, node.InHandMask, out _, out _, out int debuffPen, node.ExhaustedUnplayableMask);
            bonus -= debuffPen;
        }

        // 8. PanicButton cross-turn NoBlock(2) penalty when fight continues and player lacks Barricade / Artifact
        if (node.AppliedNoBlockThisTurn && !node.AllTrulyDead &&
            !ctx.Snapshot.PlayerPowers.RetainsBlock &&
            ctx.Snapshot.PlayerPowers.Artifact <= 0 &&
            ctx.EstimatedRemainingTurns >= 2.0)
        {
            bonus -= 18.0;
        }

        // 8.5 TheGambit cross-turn instant-death risk penalty when fight isn't ending this turn
        if (node.PlayedTheGambitThisTurn && !node.AllTrulyDead)
        {
            bonus -= 45.0;
        }

        // 8.6 Aeonglass WitheringPresencePower deck-pollution penalty per Wither generated into hand
        if (!node.AllTrulyDead && node.GeneratedWitherInHandCount > 0)
        {
            bonus -= 6.5 * node.GeneratedWitherInHandCount;
        }

        // 9. PriorityCaster focus-fire bonus (e.g. MagiKnight Dampen + 35/40 bomb)
        foreach (EnemySimState e in node.Enemies)
        {
            if (!e.Profile.Has(EnemyTraitFlags.PriorityCaster)) continue;
            if (e.IsTrulyDeadByEndOfTurn)
            {
                bonus += 35.0;
            }
            else
            {
                int dmgDealt = Math.Max(0, e.InitialHp - Math.Max(0, e.Hp)) + Math.Max(0, e.InitialBlock - e.Block);
                bonus += dmgDealt * 0.50;
            }
        }

        return bonus;
    }

    private static double ComputeBufferedHpPenalty(int exactHpLost, double hpWeight, SolverContext ctx)
    {
        if (exactHpLost <= 0) return 0.0;
        if (ctx.FreeHealBuffer <= 0) return exactHpLost * hpWeight;

        int buffered = Math.Min(exactHpLost, ctx.FreeHealBuffer);
        int unbuffered = exactHpLost - buffered;
        // Buffered HP loss still costs a tiny fraction so 0 HP lost beats 2 HP lost when equal,
        // but allows high-value long-term Power plays to accept minor recoverable chip damage.
        return buffered * (hpWeight * 0.35) + unbuffered * hpWeight;
    }

    private static double ScoreDefensive(SimNode node, SolverContext ctx)
    {
        DetailedDefenseOutcome detail = node.EvaluateDefenseDetailed(ctx);
        DefenseOutcome def = detail.Outcome;
        bool lethalToSelf = def.ExactHpLost >= ctx.Snapshot.PlayerHp;
        double penalty = lethalToSelf ? -10000.0 : 0.0;
        double fullKillBonus = node.AllTrulyDead ? 5000.0 : 0.0;
        double hpPen = ComputeBufferedHpPenalty(def.ExactHpLost, ctx.DefHpWeight, ctx)
                     + def.OstyHpAbsorbed * (ctx.DefHpWeight * 0.25)
                     + def.WuppyHpAbsorbed * (ctx.DefHpWeight * 0.30);
        double tactical = ComputeTacticalAdjustments(node, detail, ctx);
        int effDmg = node.TotalDamageDealt + ComputeAddedFlameBarrierDamage(node);

        return penalty + fullKillBonus - hpPen + node.EffectiveKilledCount * 24.0
             + effDmg * (0.95 * ctx.Profile.DmgWeightMult)
             + node.ScalingValue * (1.15 * ctx.Profile.ScalingWeightMult) + tactical;
    }

    private static double ScoreAggressive(SimNode node, SolverContext ctx)
    {
        DetailedDefenseOutcome detail = node.EvaluateDefenseDetailed(ctx);
        DefenseOutcome def = detail.Outcome;
        bool lethalToSelf = def.ExactHpLost >= ctx.Snapshot.PlayerHp;
        double penalty = lethalToSelf ? -10000.0 : 0.0;
        double fullKillBonus = node.AllTrulyDead ? 5000.0 : 0.0;
        double hpPen = ComputeBufferedHpPenalty(def.ExactHpLost, ctx.AggHpWeight, ctx)
                     + def.OstyHpAbsorbed * (ctx.AggHpWeight * 0.25)
                     + def.WuppyHpAbsorbed * (ctx.AggHpWeight * 0.30);
        double tactical = ComputeTacticalAdjustments(node, detail, ctx);
        int effDmg = node.TotalDamageDealt + ComputeAddedFlameBarrierDamage(node);

        return penalty + fullKillBonus - hpPen + node.EffectiveKilledCount * 30.0
             + effDmg * (2.1 * ctx.Profile.DmgWeightMult)
             + node.ScalingValue * (2.0 * ctx.Profile.ScalingWeightMult) + tactical;
    }

    private static List<TurnPlanOption> SelectParetoPlans(List<SimNode> candidates, SolverContext ctx)
    {
        var nonEmpty = candidates.Where(c => c.Steps.Count > 0).ToList();
        if (nonEmpty.Count == 0)
        {
            return new List<TurnPlanOption>();
        }

        // 1. True full lethal always takes absolute priority, PROVIDED it does not kill the player (e.g. Thorns/Self-HP/Explosion)!
        var safeLethals = nonEmpty
            .Where(n => n.AllTrulyDead && n.EvaluateDefense(ctx).ExactHpLost < ctx.Snapshot.PlayerHp)
            .ToList();
        if (safeLethals.Count > 0)
        {
            SimNode bestLethal = safeLethals
                .OrderBy(n => n.EvaluateDefense(ctx).ExactHpLost)
                .ThenByDescending(n => n.FeedMaxHpGained)
                .ThenBy(n => n.Steps.Count)
                .First();
            return new List<TurnPlanOption> { ToOption("全清斩杀", bestLethal, ctx) };
        }

        // 2. Non-lethal: check whether doing nothing (e.g., Orichalcum 0-block +6 vs single 5-block Defend, or Asleep sleeper!)
        // actually beats playing harmful/wasteful cards.
        SimNode root = candidates[0];
        SimNode bestDef = candidates.OrderByDescending(n => ScoreDefensive(n, ctx)).First();
        SimNode bestAgg = candidates.OrderByDescending(n => ScoreAggressive(n, ctx)).First();

        // If playing nothing is strictly best (e.g. Orichalcum 0-block or only Attacks vs Asleep), allow returning it if nonEmpty is worse
        if (bestDef.Steps.Count == 0 && bestAgg.Steps.Count == 0)
        {
            return new List<TurnPlanOption> { ToOption("最优推荐(留空过)", root, ctx) };
        }
        if (bestDef.Steps.Count == 0)
        {
            // Keep root as defensive option if it genuinely saves HP (like Orichalcum)
            DefenseOutcome rootDef = root.EvaluateDefense(ctx);
            DefenseOutcome aggDef = bestAgg.EvaluateDefense(ctx);
            if (aggDef.ExactHpLost - rootDef.ExactHpLost >= 1)
            {
                return new List<TurnPlanOption>
                {
                    ToOption("稳健保血(直接结束)", root, ctx),
                    ToOption("竞速抢攻", bestAgg, ctx)
                };
            }
            bestDef = nonEmpty.OrderByDescending(n => ScoreDefensive(n, ctx)).First();
        }
        if (bestAgg.Steps.Count == 0)
        {
            bestAgg = nonEmpty.OrderByDescending(n => ScoreAggressive(n, ctx)).First();
        }

        DefenseOutcome defOut = bestDef.EvaluateDefense(ctx);
        DefenseOutcome aggOut = bestAgg.EvaluateDefense(ctx);

        bool meaningfullyDifferent =
            bestAgg.PlayedMask != bestDef.PlayedMask &&
            (aggOut.ExactHpLost - defOut.ExactHpLost >= 2) &&
            ((bestAgg.TotalDamageDealt + bestAgg.ScalingValue) - (bestDef.TotalDamageDealt + bestDef.ScalingValue) >= 6.0 ||
             bestAgg.EffectiveKilledCount > bestDef.EffectiveKilledCount);

        if (!meaningfullyDifferent)
        {
            return new List<TurnPlanOption> { ToOption("最优推荐", bestDef, ctx) };
        }

        if (ctx.Snapshot.RoundNumber <= 2 && aggOut.ExactHpLost < ctx.Snapshot.PlayerHp)
        {
            int hpDiff = aggOut.ExactHpLost - defOut.ExactHpLost;
            if ((ctx.Profile.ShuffleShiftEarlyMaxHpDiff > 0 &&
                 ctx.Snapshot.RoundNumber == ctx.Profile.ShuffleShiftTargetRound &&
                 hpDiff <= ctx.Profile.ShuffleShiftEarlyMaxHpDiff) ||
                (ctx.Profile.PreferAggEarlyMaxHpDiff > 0 && hpDiff <= ctx.Profile.PreferAggEarlyMaxHpDiff))
            {
                return new List<TurnPlanOption>
                {
                    ToOption("竞速抢攻", bestAgg, ctx),
                    ToOption("稳健保血", bestDef, ctx)
                };
            }
        }

        return new List<TurnPlanOption>
        {
            ToOption("稳健保血", bestDef, ctx),
            ToOption("竞速抢攻", bestAgg, ctx)
        };
    }

    private static List<TurnPlanOption> SelectTwoTurnClairvoyantPlans(List<SimNode> candidates, SolverContext ctx)
    {
        CombatSnapshot root = ctx.Snapshot;
        var nonEmpty = candidates.Where(c => c.Steps.Count > 0).ToList();
        if (nonEmpty.Count == 0)
        {
            return new List<TurnPlanOption>();
        }

        var safeLethals = nonEmpty
            .Where(n => n.AllTrulyDead && n.EvaluateDefense(ctx).ExactHpLost < root.PlayerHp)
            .ToList();
        bool hasValidFeedTarget = root.Enemies.Any(e =>
            e.Hp > 0 && !e.IsMinion && !EnemyTacticsClassifier.Classify(e).Has(EnemyTraitFlags.MultiPhaseAdaptable));
        bool feedInNextDraw = hasValidFeedTarget &&
            root.SafeClairvoyantDrawStream.Take(Math.Max(6, root.BaseDrawPerTurn + 2))
                .Any(c => c.Id.Equals("FEED", StringComparison.OrdinalIgnoreCase));

        SimNode? bestSafeLethal = safeLethals.Count > 0
            ? safeLethals
                .OrderBy(n => n.EvaluateDefense(ctx).ExactHpLost)
                .ThenByDescending(n => n.FeedMaxHpGained)
                .ThenBy(n => n.Steps.Count)
                .First()
            : null;

        // Fast-path short-circuit when Turn-1 full lethal already succeeds safely and no Turn-2 FEED upgrade is waiting
        if (bestSafeLethal != null &&
            bestSafeLethal.EvaluateDefense(ctx).ExactHpLost <= ctx.FreeHealBuffer &&
            (!feedInNextDraw || bestSafeLethal.FeedMaxHpGained > 0))
        {
            int lHp = bestSafeLethal.EvaluateDefense(ctx).ExactHpLost;
            return new List<TurnPlanOption> { ToOption("全清斩杀", bestSafeLethal, ctx, lHp, null) };
        }

        // Gather Top-K (<= 8) diverse Turn-1 candidates
        var selected = new List<SimNode>();
        var seenSigs = new HashSet<string>();
        void TryAdd(SimNode? n)
        {
            if (n == null || selected.Count >= 8) return;
            string sig = BuildNodeSignature(n);
            if (seenSigs.Add(sig)) selected.Add(n);
        }

        if (bestSafeLethal != null) TryAdd(bestSafeLethal);

        foreach (SimNode n in candidates.OrderByDescending(n => ScoreDefensive(n, ctx)).Take(3))
            TryAdd(n);
        foreach (SimNode n in candidates.OrderByDescending(n => ScoreAggressive(n, ctx)).Take(3))
            TryAdd(n);

        TryAdd(candidates
            .Where(n => !n.AllTrulyDead && (root.PlayerPowers.RetainsBlock || n.AddedRetainsBlock) && n.Block > 0)
            .OrderByDescending(n => n.Block)
            .ThenByDescending(n => n.ScalingValue)
            .FirstOrDefault());

        TryAdd(candidates
            .Where(n => !n.AllTrulyDead && (n.ScalingValue > 0 || n.AddedRetainsBlock || n.AddedMaxEnergyPerTurn > 0))
            .OrderByDescending(n => n.ScalingValue + (n.AddedRetainsBlock ? 25.0 : 0.0) + n.AddedMaxEnergyPerTurn * 15.0)
            .FirstOrDefault());

        TryAdd(candidates
            .Where(n => !n.AllTrulyDead && n.Steps.Any(s => s.CardId.Equals("HEADBUTT", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(n => ScoreDefensive(n, ctx))
            .FirstOrDefault());

        if (feedInNextDraw && bestSafeLethal != null)
        {
            TryAdd(candidates
                .Where(n => !n.AllTrulyDead && n.Enemies.Any(e => !e.IsMinion && !e.IsTrulyDeadByEndOfTurn && !e.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable)))
                .OrderBy(n => n.EvaluateDefense(ctx).ExactHpLost)
                .ThenByDescending(n => n.Block)
                .FirstOrDefault());
        }

        if (selected.Count == 0)
        {
            return SelectParetoPlans(candidates, ctx);
        }

        var evaluated = new List<(SimNode Node, double JointDef, double JointAgg, int TwoTurnHp, int T1Hp, string? HeadbuttId, SimNode? T2BestNode, SolverContext? T2Ctx)>(selected.Count);
        foreach (SimNode n1 in selected)
        {
            var eval = EvaluateTwoTurnCandidate(n1, ctx);
            evaluated.Add((n1, eval.JointDef, eval.JointAgg, eval.TwoTurnHp, eval.T1Hp, eval.PreferredHeadbuttCardId, eval.T2BestNode, eval.T2Ctx));
        }

        // Boss-only lightweight 3-turn lookahead on top 3 non-lethal 2-turn candidates (Round <= 6)
        if (root.RoomTypeTag == "Boss" && root.RoundNumber <= 6)
        {
            var topIndices = evaluated
                .Select((entry, idx) => (entry, idx))
                .Where(x => !x.entry.Node.AllTrulyDead &&
                            x.entry.TwoTurnHp < root.PlayerHp &&
                            x.entry.T2BestNode != null &&
                            x.entry.T2Ctx != null &&
                            !x.entry.T2BestNode.AllTrulyDead)
                .OrderByDescending(x => x.entry.JointDef)
                .Take(3)
                .Select(x => x.idx)
                .ToList();

            foreach (int idx in topIndices)
            {
                var entry = evaluated[idx];
                try
                {
                    DetailedDefenseOutcome t2Detail = entry.T2BestNode!.EvaluateDefenseDetailed(entry.T2Ctx!);
                    CombatSnapshot t3Snap = BuildNextTurnSnapshot(entry.T2BestNode, entry.T2Ctx!, t2Detail, headbuttTopCard: null);
                    if (t3Snap.Enemies.Count == 0) continue;

                    var (t3Sol, _, _) = SolveInternalWithNode(t3Snap, isNestedRollout: true, profile: ctx.Profile, customMaxDepth: 5, customBeamWidth: 6);
                    TurnPlanOption? t3Opt = t3Sol.RecommendedPlans.FirstOrDefault();
                    int t3Hp = t3Opt?.ExpectedHpLost ?? t3Sol.CurrentDefenseIfEndNow.ExactHpLost;
                    bool t3Lethal = t3Opt?.IsFullLethal ?? false;
                    int threeTurnHp = entry.TwoTurnHp + t3Hp;

                    double adj = 0.0;
                    if (threeTurnHp >= root.PlayerHp)
                    {
                        adj = -2500.0;
                    }
                    else if (t3Lethal)
                    {
                        adj = 180.0;
                    }
                    else
                    {
                        double t3Marginal = -ComputeBufferedHpPenalty(t3Hp, ctx.DefHpWeight, ctx)
                                            + (t3Opt?.EnemiesKilled ?? 0) * 20.0
                                            + (t3Opt?.TotalDamageDealt ?? 0) * 0.95 * ctx.Profile.DmgWeightMult
                                            + (t3Opt?.ScalingValue ?? 0.0) * 1.0 * ctx.Profile.ScalingWeightMult;
                        adj = 0.35 * t3Marginal;
                    }
                    evaluated[idx] = entry with { JointDef = entry.JointDef + adj, JointAgg = entry.JointAgg + adj * 0.8 };
                }
                catch { }
            }
        }

        var bestDefEntry = evaluated.OrderByDescending(x => x.JointDef).First();
        var bestAggEntry = evaluated.OrderByDescending(x => x.JointAgg).First();

        // If winning Turn-1 plan is a clean safe lethal, emit single Lethal option
        if (bestDefEntry.Node.AllTrulyDead && bestDefEntry.TwoTurnHp < root.PlayerHp)
        {
            return new List<TurnPlanOption>
            {
                ToOption("全清斩杀", bestDefEntry.Node, ctx, bestDefEntry.TwoTurnHp, bestDefEntry.HeadbuttId)
            };
        }

        if (bestDefEntry.Node.Steps.Count == 0 && bestAggEntry.Node.Steps.Count == 0)
        {
            return new List<TurnPlanOption>
            {
                ToOption("最优推荐(留空过)", bestDefEntry.Node, ctx, bestDefEntry.TwoTurnHp, bestDefEntry.HeadbuttId)
            };
        }

        if (bestDefEntry.Node.Steps.Count == 0)
        {
            DefenseOutcome rootDef = bestDefEntry.Node.EvaluateDefense(ctx);
            DefenseOutcome aggDef = bestAggEntry.Node.EvaluateDefense(ctx);
            if (aggDef.ExactHpLost - rootDef.ExactHpLost >= 1 || bestAggEntry.TwoTurnHp - bestDefEntry.TwoTurnHp >= 2)
            {
                return new List<TurnPlanOption>
                {
                    ToOption("稳健保血(直接结束)", bestDefEntry.Node, ctx, bestDefEntry.TwoTurnHp, bestDefEntry.HeadbuttId),
                    ToOption("竞速抢攻", bestAggEntry.Node, ctx, bestAggEntry.TwoTurnHp, bestAggEntry.HeadbuttId)
                };
            }
            bestDefEntry = bestAggEntry;
        }

        bool meaningfullyDifferent =
            bestAggEntry.Node.PlayedMask != bestDefEntry.Node.PlayedMask &&
            (bestAggEntry.TwoTurnHp - bestDefEntry.TwoTurnHp >= 2) &&
            ((bestAggEntry.Node.TotalDamageDealt + bestAggEntry.Node.ScalingValue) -
             (bestDefEntry.Node.TotalDamageDealt + bestDefEntry.Node.ScalingValue) >= 6.0 ||
             bestAggEntry.Node.EffectiveKilledCount > bestDefEntry.Node.EffectiveKilledCount);

        if (root.RoundNumber <= 2)
        {
            if (ctx.Profile.ShuffleShiftEarlyMaxHpDiff > 0 &&
                root.RoundNumber == ctx.Profile.ShuffleShiftTargetRound)
            {
                var shiftAlts = evaluated
                    .Where(x => x.Node.PlayedMask != bestDefEntry.Node.PlayedMask &&
                                x.Node.Steps.Count > 0 &&
                                x.TwoTurnHp < root.PlayerHp &&
                                x.TwoTurnHp - bestDefEntry.TwoTurnHp <= ctx.Profile.ShuffleShiftEarlyMaxHpDiff)
                    .OrderByDescending(x => x.JointAgg)
                    .ToList();
                int pickOffset = Math.Max(0, ctx.Profile.ShuffleShiftRankIndex - 1);
                if (shiftAlts.Count > 0)
                {
                    var alt = shiftAlts[Math.Min(pickOffset, shiftAlts.Count - 1)];
                    return new List<TurnPlanOption>
                    {
                        ToOption("洗牌扰动", alt.Node, ctx, alt.TwoTurnHp, alt.HeadbuttId),
                        ToOption("稳健保血", bestDefEntry.Node, ctx, bestDefEntry.TwoTurnHp, bestDefEntry.HeadbuttId)
                    };
                }
            }
            else if (ctx.Profile.PreferAggEarlyMaxHpDiff > 0 &&
                     bestAggEntry.Node.PlayedMask != bestDefEntry.Node.PlayedMask &&
                     bestAggEntry.TwoTurnHp < root.PlayerHp &&
                     bestAggEntry.TwoTurnHp - bestDefEntry.TwoTurnHp <= ctx.Profile.PreferAggEarlyMaxHpDiff)
            {
                return new List<TurnPlanOption>
                {
                    ToOption("竞速抢攻", bestAggEntry.Node, ctx, bestAggEntry.TwoTurnHp, bestAggEntry.HeadbuttId),
                    ToOption("稳健保血", bestDefEntry.Node, ctx, bestDefEntry.TwoTurnHp, bestDefEntry.HeadbuttId)
                };
            }
        }

        if (!meaningfullyDifferent)
        {
            return new List<TurnPlanOption>
            {
                ToOption("最优推荐", bestDefEntry.Node, ctx, bestDefEntry.TwoTurnHp, bestDefEntry.HeadbuttId)
            };
        }

        return new List<TurnPlanOption>
        {
            ToOption("稳健保血", bestDefEntry.Node, ctx, bestDefEntry.TwoTurnHp, bestDefEntry.HeadbuttId),
            ToOption("竞速抢攻", bestAggEntry.Node, ctx, bestAggEntry.TwoTurnHp, bestAggEntry.HeadbuttId)
        };
    }

    private static (double JointDef, double JointAgg, int TwoTurnHp, int T1Hp, string? PreferredHeadbuttCardId, SimNode? T2BestNode, SolverContext? T2Ctx) EvaluateTwoTurnCandidate(
        SimNode n1,
        SolverContext ctx)
    {
        CombatSnapshot root = ctx.Snapshot;
        if (n1.AllTrulyDead)
        {
            int lHp = n1.EvaluateDefense(ctx).ExactHpLost;
            return (ScoreDefensive(n1, ctx), ScoreAggressive(n1, ctx), lHp, lHp, null, null, null);
        }

        DetailedDefenseOutcome t1Detail = n1.EvaluateDefenseDetailed(ctx);
        int t1Hp = t1Detail.Outcome.ExactHpLost;
        if (t1Hp >= root.PlayerHp)
        {
            return (-10000.0, -10000.0, t1Hp, t1Hp, null, null, null);
        }

        bool playedHeadbutt = n1.Steps.Any(s => s.CardId.Equals("HEADBUTT", StringComparison.OrdinalIgnoreCase));
        var headbuttCandidates = new List<CardSnapshot?>();
        if (playedHeadbutt)
        {
            var discardPool = new List<CardSnapshot>(root.DiscardPile);
            // Include non-exhaust, non-Power cards played before HEADBUTT in Turn 1 (they enter discard pile)
            foreach (PlannedCardAction step in n1.Steps)
            {
                if (step.CardId.Equals("HEADBUTT", StringComparison.OrdinalIgnoreCase)) break;
                CardSnapshot? playedCard = ctx.PlayableHand.FirstOrDefault(c =>
                    c.Id.Equals(step.CardId, StringComparison.OrdinalIgnoreCase) && c.IsUpgraded == step.IsUpgraded);
                if (playedCard != null &&
                    playedCard.Category != CardCategory.Power &&
                    !playedCard.Dynamics.HasFlag(CardDynamics.Exhaust))
                {
                    discardPool.Add(playedCard);
                }
            }

            var usableDiscard = discardPool
                .Where(c => c.Category is not (CardCategory.Status or CardCategory.Curse) &&
                            !c.Dynamics.HasFlag(CardDynamics.Unplayable))
                .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(c => c.IsUpgraded).First())
                .ToList();

            var topPicks = new List<CardSnapshot>();
            var addedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddCand(CardSnapshot? c)
            {
                if (c != null && topPicks.Count < 3 && addedIds.Add(c.Id)) topPicks.Add(c);
            }

            AddCand(usableDiscard.OrderByDescending(c => c.EffectiveBlock).FirstOrDefault(c => c.EffectiveBlock > 0));
            AddCand(usableDiscard.OrderByDescending(c => c.Id.Equals("FEED", StringComparison.OrdinalIgnoreCase) ? 1000 : c.BaseDamage * Math.Max(1, c.Hits)).FirstOrDefault(c => c.BaseDamage > 0));
            AddCand(usableDiscard.OrderByDescending(c => c.DrawAmount * 10 + (c.Category == CardCategory.Power ? 20 : 0) + (c.AppliesWeak + c.AppliesVulnerable) * 8).FirstOrDefault());

            foreach (CardSnapshot c in topPicks) headbuttCandidates.Add(c);
        }

        if (headbuttCandidates.Count == 0)
        {
            headbuttCandidates.Add(null);
        }

        double bestJointDef = double.NegativeInfinity;
        double bestJointAgg = double.NegativeInfinity;
        int bestTwoTurnHp = t1Hp;
        string? bestHeadbuttId = null;
        SimNode? bestT2Node = null;
        SolverContext? bestT2Ctx = null;

        double t1DefScore = ScoreDefensive(n1, ctx);
        double t1AggScore = ScoreAggressive(n1, ctx);

        foreach (CardSnapshot? hbCard in headbuttCandidates)
        {
            CombatSnapshot t2Snap = BuildNextTurnSnapshot(n1, ctx, t1Detail, hbCard);
            double jDef, jAgg;
            int twoTurnHp;
            SimNode? t2BestNode = null;
            SolverContext? t2Ctx = null;

            if (t2Snap.Enemies.Count == 0)
            {
                twoTurnHp = t1Hp;
                jDef = t1DefScore;
                jAgg = t1AggScore;
            }
            else
            {
                var (t2Sol, nestedNode, nestedCtx) = SolveInternalWithNode(t2Snap, isNestedRollout: true, profile: ctx.Profile);
                t2BestNode = nestedNode;
                t2Ctx = nestedCtx;
                TurnPlanOption? t2Opt = t2Sol.RecommendedPlans.FirstOrDefault();
                int t2Hp = t2Opt?.ExpectedHpLost ?? t2Sol.CurrentDefenseIfEndNow.ExactHpLost;
                bool t2Lethal = t2Opt?.IsFullLethal ?? false;
                int t2Dmg = t2Opt?.TotalDamageDealt ?? 0;
                int t2Kills = t2Opt?.EnemiesKilled ?? 0;
                double t2Scaling = t2Opt?.ScalingValue ?? 0.0;

                twoTurnHp = t1Hp + t2Hp;
                if (twoTurnHp >= root.PlayerHp)
                {
                    jDef = -8500.0 - twoTurnHp * 10.0;
                    jAgg = -8500.0 - twoTurnHp * 10.0;
                }
                else if (t2Lethal)
                {
                    double t2FeedBonus = 0.0;
                    if (t2Opt != null)
                    {
                        var feedStep = t2Opt.Steps.FirstOrDefault(s => s.CardId.Equals("FEED", StringComparison.OrdinalIgnoreCase));
                        bool validFeedEnemy = t2Snap.Enemies.Any(e =>
                            !e.IsMinion && !EnemyTacticsClassifier.Classify(e).Has(EnemyTraitFlags.MultiPhaseAdaptable));
                        if (feedStep != null && validFeedEnemy)
                        {
                            t2FeedBonus = feedStep.IsUpgraded ? 52.0 : 45.0;
                        }
                    }
                    double twoTurnLethalBase = (t2FeedBonus > 0 && twoTurnHp <= Math.Max(6, ctx.FreeHealBuffer))
                        ? (5040.0 + t2FeedBonus)
                        : 4960.0;
                    jDef = twoTurnLethalBase - ComputeBufferedHpPenalty(twoTurnHp, ctx.DefHpWeight, ctx) + n1.FeedMaxHpGained * 12.0;
                    jAgg = twoTurnLethalBase - ComputeBufferedHpPenalty(twoTurnHp, ctx.AggHpWeight, ctx) + n1.FeedMaxHpGained * 12.0;
                }
                else
                {
                    // Fix over-conservatism in Boss fights when post-2T HP remains safe (>= max(28, 35% MaxHP))
                    bool bossSafeHp = root.RoomTypeTag == "Boss" &&
                                      (root.PlayerHp - twoTurnHp) >= Math.Max(28, (int)(root.PlayerMaxHp * 0.35));
                    double t2HpMult = bossSafeHp ? 0.60 : 1.0;
                    double t2DmgWeight = (bossSafeHp ? 1.25 : 0.85) * ctx.Profile.DmgWeightMult;
                    double t2ScaleWeight = (bossSafeHp ? 1.35 : 0.90) * ctx.Profile.ScalingWeightMult;

                    double t2DefMarginal = -ComputeBufferedHpPenalty(t2Hp, ctx.DefHpWeight * t2HpMult, ctx)
                                           + t2Kills * 20.0 + t2Dmg * t2DmgWeight + t2Scaling * t2ScaleWeight;
                    double t2AggMarginal = -ComputeBufferedHpPenalty(t2Hp, ctx.AggHpWeight * t2HpMult, ctx)
                                           + t2Kills * 24.0 + t2Dmg * (1.65 * ctx.Profile.DmgWeightMult) + t2Scaling * (1.40 * ctx.Profile.ScalingWeightMult);
                    jDef = t1DefScore + 0.72 * t2DefMarginal;
                    jAgg = t1AggScore + 0.72 * t2AggMarginal;
                }
            }

            if (jDef > bestJointDef)
            {
                bestJointDef = jDef;
                bestJointAgg = jAgg;
                bestTwoTurnHp = twoTurnHp;
                bestHeadbuttId = hbCard?.Id;
                bestT2Node = t2BestNode;
                bestT2Ctx = t2Ctx;
            }
        }

        return (bestJointDef, bestJointAgg, bestTwoTurnHp, t1Hp, bestHeadbuttId, bestT2Node, bestT2Ctx);
    }

    /// <summary>
    /// Deterministic snapshot equivalent of sts2.dll's ListExtensions.StableShuffle + CardModel.CompareTo.
    /// </summary>
    public static void StableShuffleSnapshots(List<CardSnapshot> list, IClairvoyantRng rng)
    {
        if (list.Count <= 1) return;
        list.Sort((a, b) =>
        {
            int cmp = StringComparer.Ordinal.Compare(a.Id, b.Id);
            if (cmp != 0) return cmp;
            cmp = a.IsUpgraded.CompareTo(b.IsUpgraded);
            if (cmp != 0) return cmp;
            cmp = a.Cost.CompareTo(b.Cost);
            if (cmp != 0) return cmp;
            cmp = a.BaseDamage.CompareTo(b.BaseDamage);
            if (cmp != 0) return cmp;
            return a.EffectiveBlock.CompareTo(b.EffectiveBlock);
        });
        IClairvoyantRng sub = rng.ForkForShuffle();
        for (int n = list.Count - 1; n >= 1; n--)
        {
            int k = sub.NextInt(0, n + 1);
            (list[k], list[n]) = (list[n], list[k]);
        }
    }

    private static CombatSnapshot BuildNextTurnSnapshot(
        SimNode n1,
        SolverContext ctx,
        DetailedDefenseOutcome t1Detail,
        CardSnapshot? headbuttTopCard)
    {
        CombatSnapshot root = ctx.Snapshot;
        int nextHp = Math.Max(1, root.PlayerHp - t1Detail.Outcome.ExactHpLost);
        bool retainsBlock = root.PlayerPowers.RetainsBlock || n1.AddedRetainsBlock;
        int nextBlock = retainsBlock ? Math.Max(0, t1Detail.Outcome.Overblock) : 0;
        int nextEnergy = Math.Max(0, root.MaxEnergy + n1.AddedMaxEnergyPerTurn);

        int nextPlating = Math.Max(0, root.PlayerPowers.Plating + n1.AddedPlating - (t1Detail.UnblockedAttackDamage > 0 ? 1 : 0));
        int nextVuln = root.PlayerPowers.Vulnerable >= 90 ? root.PlayerPowers.Vulnerable : Math.Max(0, root.PlayerPowers.Vulnerable - 1);
        int nextWeak = root.PlayerPowers.Weak >= 90 ? root.PlayerPowers.Weak : Math.Max(0, root.PlayerPowers.Weak - 1);
        int nextFrail = root.PlayerPowers.Frail >= 90 ? root.PlayerPowers.Frail : Math.Max(0, root.PlayerPowers.Frail - 1);
        bool nextNoBlock = n1.AppliedNoBlockThisTurn;

        bool minionKilledThisTurn = n1.Enemies.Any(e => e.IsMinion && e.IsTrulyDeadByEndOfTurn);
        bool constrictApplierDead = root.PlayerPowers.ConstrictApplierIndex >= 0 &&
            n1.Enemies.Any(e => e.Index == root.PlayerPowers.ConstrictApplierIndex && e.IsDeadBeforeAttack);

        PlayerDefensePowers nextPowers = root.PlayerPowers with
        {
            Plating = nextPlating,
            Buffer = Math.Max(0, n1.RemainingBuffer),
            Intangible = Math.Max(0, root.PlayerPowers.Intangible + n1.AddedIntangible - 1),
            Strength = root.PlayerPowers.Strength + n1.AddedStrength,
            Dexterity = root.PlayerPowers.Dexterity + n1.AddedDexterity,
            Weak = nextWeak,
            Frail = nextFrail,
            Vulnerable = nextVuln,
            NoBlock = nextNoBlock,
            RetainsBlock = retainsBlock,
            FreeAttackStacks = Math.Max(0, n1.RemainingFreeAttacks),
            FreeCardStacks = Math.Max(0, n1.RemainingFreeCards),
            NoDraw = false,
            CardPlayLimitRemaining = -1,
            SmoggyActive = false,
            PaelsLegionReady = false,
            HasColossus = n1.AddedColossus,
            FlameBarrier = 0,
            Artifact = Math.Max(0, n1.RemainingArtifact),
            HasTheGambit = n1.HasTheGambit,
            CrimsonMantleSelfDamage = root.PlayerPowers.CrimsonMantleSelfDamage + n1.AddedCrimsonMantleSelfDamage,
            Constrict = constrictApplierDead ? 0 : root.PlayerPowers.Constrict,
            ConstrictApplierIndex = constrictApplierDead ? -1 : root.PlayerPowers.ConstrictApplierIndex,
            DarkEmbrace = n1.ActiveDarkEmbrace,
            ViciousDraw = n1.ActiveViciousDraw
        };

        var nextAllPowers = new List<PowerInfoSnapshot>();
        if (n1.ActiveDarkEmbrace > 0) nextAllPowers.Add(new PowerInfoSnapshot("DARK_EMBRACE_POWER", "黑暗之拥", n1.ActiveDarkEmbrace, false));
        if (n1.ActiveViciousDraw > 0) nextAllPowers.Add(new PowerInfoSnapshot("VICIOUS_POWER", "凶恶", n1.ActiveViciousDraw, false));
        if (n1.ActiveExhaustBlock > 0) nextAllPowers.Add(new PowerInfoSnapshot("FEEL_NO_PAIN_POWER", "无惧疼痛", n1.ActiveExhaustBlock, false));
        if (n1.ActiveRuptureStacks > 0) nextAllPowers.Add(new PowerInfoSnapshot("RUPTURE_POWER", "撕裂", n1.ActiveRuptureStacks, false));
        if (n1.ActiveOnCardPlayDamage > 0) nextAllPowers.Add(new PowerInfoSnapshot("THOUSAND_CUTS_POWER", "千刀万剐", n1.ActiveOnCardPlayDamage, false));
        if (n1.ActiveOnCardPlayBlock > 0) nextAllPowers.Add(new PowerInfoSnapshot("AFTER_IMAGE_POWER", "余像", n1.ActiveOnCardPlayBlock, false));

        // Build Turn-2 Hand & DrawStream (+ Pocketwatch bonus, + optional Headbutt top card)
        // With dynamic secondary reshuffle when ClairvoyantDrawPileCount >= 0 && ClairvoyantShuffleRng != null!
        int drawCount = Math.Max(1, root.BaseDrawPerTurn) + (n1.Relics.HasPocketwatch && n1.Relics.CardsPlayedThisTurn <= 3 ? 3 : 0);
        IReadOnlyList<CardSnapshot> fullStream = root.SafeClairvoyantDrawStream;
        int cursor = Math.Clamp(n1.DrawCursor, 0, fullStream.Count);

        CardSnapshot AdjustCardForNextTurn(CardSnapshot c)
        {
            int dmg = c.BaseDamage > 0 ? Math.Max(0, c.BaseDamage + n1.AddedStrength) : c.BaseDamage;
            int blk = c.EffectiveBlock > 0 ? Math.Max(0, c.EffectiveBlock + n1.AddedDexterity) : c.EffectiveBlock;
            if (nextNoBlock && blk > 0) blk = 0;
            bool playable = !c.Dynamics.HasFlag(CardDynamics.Unplayable);
            return c with { BaseDamage = dmg, EffectiveBlock = blk, IsPlayable = playable };
        }

        var nextHand = new List<CardSnapshot>(drawCount);
        var remainingStream = new List<CardSnapshot>();
        var nextDiscard = new List<CardSnapshot>();
        int nextDrawPileCount = -1;
        IClairvoyantRng? nextShuffleRng = null;

        if (root.ClairvoyantDrawPileCount >= 0 && root.ClairvoyantShuffleRng != null)
        {
            nextShuffleRng = root.ClairvoyantShuffleRng.Clone();

            // Collect cards played in Turn 1 (non-Exhaust, non-Power) and unplayed non-Retain/non-Ethereal hand cards
            var t1Discarded = new List<CardSnapshot>();
            bool allHandExhausted = n1.ExhaustedAllHandInSim;
            bool nonAtkExhausted = n1.ExhaustedNonAttacksInSim;

            if (!allHandExhausted)
            {
                for (int j = 0; j < ctx.PlayableHand.Count; j++)
                {
                    if ((n1.InHandMask & (1UL << j)) == 0) continue;
                    CardSnapshot hc = ctx.PlayableHand[j];
                    bool playedOrExhausted = (n1.PlayedMask & (1UL << j)) != 0;
                    if (playedOrExhausted)
                    {
                        bool wasStepPlayed = n1.Steps.Any(s =>
                            s.CardId.Equals(hc.Id, StringComparison.OrdinalIgnoreCase) && s.IsUpgraded == hc.IsUpgraded);
                        if (wasStepPlayed &&
                            hc.Category != CardCategory.Power &&
                            !hc.Dynamics.HasFlag(CardDynamics.Exhaust) &&
                            (!nonAtkExhausted || hc.Category == CardCategory.Attack))
                        {
                            t1Discarded.Add(hc);
                        }
                    }
                    else
                    {
                        if (!hc.Dynamics.HasFlag(CardDynamics.Retain) &&
                            !hc.Dynamics.HasFlag(CardDynamics.Ethereal))
                        {
                            t1Discarded.Add(hc);
                        }
                    }
                }

                for (int u = 0; u < ctx.UnplayableHand.Count; u++)
                {
                    if ((n1.ExhaustedUnplayableMask & (1UL << u)) != 0) continue;
                    CardSnapshot uc = ctx.UnplayableHand[u];
                    if (nonAtkExhausted && uc.Category != CardCategory.Attack) continue;
                    if (!uc.Dynamics.HasFlag(CardDynamics.Retain) &&
                        !uc.Dynamics.HasFlag(CardDynamics.Ethereal))
                    {
                        t1Discarded.Add(uc);
                    }
                }
            }

            if (headbuttTopCard != null)
            {
                nextHand.Add(AdjustCardForNextTurn(headbuttTopCard));
            }

            const int MaxFutureStream = 14;
            if (n1.DrawCursor <= root.ClairvoyantDrawPileCount)
            {
                // Case A: Turn 1 did NOT exhaust the draw pile / did NOT shuffle
                int remUnshuffled = Math.Max(0, root.ClairvoyantDrawPileCount - n1.DrawCursor);
                var drawQueue = new List<CardSnapshot>(remUnshuffled);
                for (int k = n1.DrawCursor; k < root.ClairvoyantDrawPileCount && k < fullStream.Count; k++)
                {
                    drawQueue.Add(fullStream[k]);
                }

                var liveDiscard = new List<CardSnapshot>(root.DiscardPile.Count + t1Discarded.Count);
                liveDiscard.AddRange(root.DiscardPile);
                liveDiscard.AddRange(t1Discarded);
                if (headbuttTopCard != null)
                {
                    int rmIdx = liveDiscard.FindIndex(c =>
                        c.Id.Equals(headbuttTopCard.Id, StringComparison.OrdinalIgnoreCase) &&
                        c.IsUpgraded == headbuttTopCard.IsUpgraded);
                    if (rmIdx < 0)
                    {
                        rmIdx = liveDiscard.FindIndex(c => c.Id.Equals(headbuttTopCard.Id, StringComparison.OrdinalIgnoreCase));
                    }
                    if (rmIdx >= 0) liveDiscard.RemoveAt(rmIdx);
                }

                int qIdx = 0;
                while (nextHand.Count < drawCount)
                {
                    if (qIdx >= drawQueue.Count)
                    {
                        if (liveDiscard.Count == 0) break;
                        StableShuffleSnapshots(liveDiscard, nextShuffleRng);
                        drawQueue = liveDiscard;
                        liveDiscard = new List<CardSnapshot>();
                        qIdx = 0;
                    }
                    nextHand.Add(AdjustCardForNextTurn(drawQueue[qIdx++]));
                }

                nextDrawPileCount = Math.Max(0, drawQueue.Count - qIdx);
                while (qIdx < drawQueue.Count && remainingStream.Count < MaxFutureStream)
                {
                    remainingStream.Add(AdjustCardForNextTurn(drawQueue[qIdx++]));
                }
                if (remainingStream.Count < MaxFutureStream && liveDiscard.Count > 0)
                {
                    IClairvoyantRng previewRng = nextShuffleRng.Clone();
                    var previewDiscard = new List<CardSnapshot>(liveDiscard);
                    StableShuffleSnapshots(previewDiscard, previewRng);
                    foreach (CardSnapshot pc in previewDiscard)
                    {
                        if (remainingStream.Count >= MaxFutureStream) break;
                        remainingStream.Add(AdjustCardForNextTurn(pc));
                    }
                }
                nextDiscard = liveDiscard;
            }
            else
            {
                // Case B: Turn 1 ALREADY triggered one shuffle (DrawCursor > ClairvoyantDrawPileCount)
                nextShuffleRng.ForkForShuffle();
                var remShuffled = new List<CardSnapshot>();
                for (int k = cursor; k < fullStream.Count; k++)
                {
                    remShuffled.Add(fullStream[k]);
                }

                var secondDiscard = new List<CardSnapshot>(t1Discarded);
                if (headbuttTopCard != null)
                {
                    int rmIdx = secondDiscard.FindIndex(c =>
                        c.Id.Equals(headbuttTopCard.Id, StringComparison.OrdinalIgnoreCase) &&
                        c.IsUpgraded == headbuttTopCard.IsUpgraded);
                    if (rmIdx < 0)
                    {
                        rmIdx = secondDiscard.FindIndex(c => c.Id.Equals(headbuttTopCard.Id, StringComparison.OrdinalIgnoreCase));
                    }
                    if (rmIdx >= 0) secondDiscard.RemoveAt(rmIdx);
                }

                int qIdx = 0;
                while (nextHand.Count < drawCount)
                {
                    if (qIdx >= remShuffled.Count)
                    {
                        if (secondDiscard.Count == 0) break;
                        StableShuffleSnapshots(secondDiscard, nextShuffleRng);
                        remShuffled = secondDiscard;
                        secondDiscard = new List<CardSnapshot>();
                        qIdx = 0;
                    }
                    nextHand.Add(AdjustCardForNextTurn(remShuffled[qIdx++]));
                }

                nextDrawPileCount = Math.Max(0, remShuffled.Count - qIdx);
                while (qIdx < remShuffled.Count && remainingStream.Count < MaxFutureStream)
                {
                    remainingStream.Add(AdjustCardForNextTurn(remShuffled[qIdx++]));
                }
                if (remainingStream.Count < MaxFutureStream && secondDiscard.Count > 0)
                {
                    IClairvoyantRng previewRng = nextShuffleRng.Clone();
                    var previewDiscard = new List<CardSnapshot>(secondDiscard);
                    StableShuffleSnapshots(previewDiscard, previewRng);
                    foreach (CardSnapshot pc in previewDiscard)
                    {
                        if (remainingStream.Count >= MaxFutureStream) break;
                        remainingStream.Add(AdjustCardForNextTurn(pc));
                    }
                }
                nextDiscard = secondDiscard;
            }
        }
        else
        {
            if (headbuttTopCard != null)
            {
                nextHand.Add(AdjustCardForNextTurn(headbuttTopCard));
            }
            while (nextHand.Count < drawCount && cursor < fullStream.Count)
            {
                nextHand.Add(AdjustCardForNextTurn(fullStream[cursor]));
                cursor++;
            }
            while (cursor < fullStream.Count)
            {
                remainingStream.Add(AdjustCardForNextTurn(fullStream[cursor]));
                cursor++;
            }
            nextDiscard = root.DiscardPile.ToList();
        }

        var remainingTargets = root.SafeClairvoyantRandomTargetIndices.Skip(n1.RandomTargetCursor).ToList();

        var nextEnemies = new List<EnemyCombatSnapshot>(n1.Enemies.Length);
        foreach (EnemySimState e in n1.Enemies)
        {
            if (e.IsTrulyDeadByEndOfTurn) continue;

            IReadOnlyList<AttackHitGroup> nextHits;
            int eNextHp;
            int eNextPoison = Math.Max(0, e.Poison - 1);
            int eNextStr = e.Source.Strength + e.AddedStrengthUp - e.AddedStrengthDown;

            if (e.Profile.Has(EnemyTraitFlags.MultiPhaseAdaptable) && e.Hp <= 0)
            {
                nextHits = Array.Empty<AttackHitGroup>();
                eNextHp = Math.Max(150, e.Source.MaxHp);
                eNextPoison = 0;
            }
            else if (e.Profile.Has(EnemyTraitFlags.Reattach) && e.IsDeadBeforeAttack)
            {
                nextHits = Array.Empty<AttackHitGroup>();
                eNextHp = Math.Max(1, e.Source.MaxHp / 2);
                eNextPoison = 0;
            }
            else if (e.Source.Id.Equals("QUEEN", StringComparison.OrdinalIgnoreCase) && minionKilledThisTurn)
            {
                nextHits = Array.Empty<AttackHitGroup>();
                eNextHp = Math.Max(1, e.Hp - Math.Max(0, e.Poison));
            }
            else
            {
                nextHits = e.Source.HasNextTurnPrediction ? e.Source.SafeNextTurnHits : e.Source.SafeHits;
                eNextHp = Math.Max(1, e.Hp - Math.Max(0, e.Poison));
            }

            nextEnemies.Add(e.Source with
            {
                Hp = eNextHp,
                Block = Math.Max(0, e.Source.Plating),
                Poison = eNextPoison,
                Weak = e.IsWeak ? Math.Max(0, e.Source.Weak + e.AddedWeak - 1) : 0,
                Vulnerable = e.IsVulnerable ? Math.Max(0, e.Source.Vulnerable + e.AddedVulnerable - 1) : 0,
                Strength = eNextStr,
                Artifact = e.Artifact,
                SlipperyStacks = e.Slippery,
                HardenedShellRemaining = e.HardenedShell,
                WitherCountdown = n1.WitherCountdown,
                FlutterStacks = e.StunnedByFlutter ? 0 : e.FlutterStacks,
                AttackHits = nextHits,
                HasNextTurnPrediction = e.Source.HasTurnAfterNextPrediction,
                NextTurnAttackHits = e.Source.HasTurnAfterNextPrediction ? e.Source.TurnAfterNextAttackHits : null,
                TurnAfterNextAttackHits = null,
                HasTurnAfterNextPrediction = false
            });
        }

        return root with
        {
            RoundNumber = root.RoundNumber + 1,
            TurnNumber = root.TurnNumber + 1,
            PlayerHp = nextHp,
            PlayerBlock = nextBlock,
            Energy = nextEnergy,
            PlayerPowers = nextPowers,
            AllPlayerPowers = nextAllPowers,
            Enemies = nextEnemies,
            Hand = nextHand,
            DrawPile = remainingStream,
            DiscardPile = nextDiscard,
            ClairvoyantMode = true,
            ClairvoyantDrawStream = remainingStream,
            ClairvoyantRandomTargetIndices = remainingTargets,
            ClairvoyantDrawPileCount = nextDrawPileCount,
            ClairvoyantShuffleRng = nextShuffleRng,
            ClairvoyantCardSelectRng = root.ClairvoyantCardSelectRng?.Clone(),
            PostCombatHeal = root.PostCombatHeal
        };
    }

    private static TurnPlanOption ToOption(
        string tag,
        SimNode node,
        SolverContext ctx,
        int expectedTwoTurnHpLost = -1,
        string? preferredHeadbuttCardId = null)
    {
        DefenseOutcome def = node.EvaluateDefense(ctx);
        return new TurnPlanOption(
            Tag: tag,
            IsFullLethal: node.AllTrulyDead,
            ExpectedHpLost: def.ExactHpLost,
            TotalDamageDealt: node.TotalDamageDealt + ComputeAddedFlameBarrierDamage(node),
            EnemiesKilled: node.EffectiveKilledCount,
            RemainingEnergy: node.Energy,
            ScalingValue: Math.Round(node.ScalingValue, 1),
            Steps: node.Steps,
            ExpectedTwoTurnHpLost: expectedTwoTurnHpLost,
            PreferredHeadbuttCardId: preferredHeadbuttCardId);
    }
}
