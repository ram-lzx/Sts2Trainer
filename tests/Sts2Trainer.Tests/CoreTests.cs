using System.Collections.Generic;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Xunit;

namespace Sts2Trainer.Tests;

public class CoreTests
{
    [Fact]
    public void DefenseCalculator_AccountsForPlatingDisintegrationBufferAndIntangible()
    {
        // Player has 6 Block, +4 Plating (effective block 10), 4 Disintegration (leaves 6 block),
        // 1 Buffer, and faces an enemy hitting 6x2.
        // Hit 1 (6) is fully blocked (0 block left). Hit 2 (6) is absorbed by Buffer -> ExactHpLost = 0!
        var powers = new PlayerDefensePowers(
            Plating: 4,
            FrostOrbBlock: 0,
            Disintegration: 4,
            Buffer: 1,
            Intangible: 0);

        var enemies = new List<EnemyCombatSnapshot>
        {
            new(0, "BYRD", "异鸟", Hp: 30, MaxHp: 30, Block: 0, AttackHits: new[] { new AttackHitGroup(6, 2) })
        };

        DefenseOutcome outcome = CombatDamageCalculator.SimulateEndOfTurnDefense(6, powers, enemies);
        Assert.Equal(10, outcome.EffectiveEndBlock);
        Assert.Equal(4, outcome.DisintegrationDamage);
        Assert.Equal(4, outcome.PlatingBonus);
        Assert.Equal(1, outcome.BuffersConsumed);
        Assert.Equal(0, outcome.ExactHpLost);

        // With Intangible and 0 block/buffer: Disintegration (4->1) + two hits (6->1, 6->1) = 3 HP lost.
        var intangiblePowers = new PlayerDefensePowers(Disintegration: 4, Intangible: 1);
        DefenseOutcome intangOut = CombatDamageCalculator.SimulateEndOfTurnDefense(0, intangiblePowers, enemies);
        Assert.Equal(3, intangOut.ExactHpLost);
    }

    [Fact]
    public void TurnPlanSolver_PrioritizesFullLethalWithVulnerableSequencing()
    {
        // Enemy has 22 HP. Hand has Bash (8 dmg + Vulnerable, 2 cost) + Strike (10 dmg, 1 cost).
        // Bash first -> 8 dmg + Vuln -> Strike deals floor(10 * 1.5) = 15 -> Total 23 >= 22 (LETHAL!).
        // Strike first -> 10 dmg -> Bash deals 8 -> Total 18 < 22 (NOT lethal!).
        var enemies = new List<EnemyCombatSnapshot>
        {
            new(0, "CULTIST", "邪教徒", Hp: 22, MaxHp: 50, Block: 0, AttackHits: new[] { new AttackHitGroup(16, 1) })
        };

        var hand = new List<CardSnapshot>
        {
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage,
                IsPlayable: true, RequiresEnemyTarget: true, BaseDamage: 10, Hits: 1),
            new("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable,
                IsPlayable: true, RequiresEnemyTarget: true, BaseDamage: 8, Hits: 1, AppliesVulnerable: 2),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block,
                IsPlayable: true, EffectiveBlock: 5)
        };

        var snap = new CombatSnapshot(
            "ENC", 0, 3, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), enemies,
            new List<CardSnapshot>(), hand, new List<CardSnapshot>(), new List<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Single(sol.RecommendedPlans);
        TurnPlanOption plan = sol.RecommendedPlans[0];
        Assert.True(plan.IsFullLethal);
        Assert.Equal("全清斩杀", plan.Tag);
        Assert.Equal(0, plan.ExpectedHpLost);
        Assert.Equal("痛击", plan.Steps[0].CardTitle);
        Assert.Equal("打击", plan.Steps[1].CardTitle);
    }

    [Fact]
    public void TurnPlanSolver_OffersParetoDefensiveAndAggressiveWhenTradeoffExists()
    {
        // Enemy has 100 HP attacking for 14. Player has 3 energy, 2 Defends (7 block each), 2 Heavy Strikes (14 dmg each).
        // Defensive route: 2 Defends + 1 Strike -> 0 HP lost, 14 dmg.
        // Aggressive route: 2 Strikes + 1 Defend -> 7 HP lost, 28 dmg.
        var enemies = new List<EnemyCombatSnapshot>
        {
            new(0, "NOB", "地精大块头", Hp: 100, MaxHp: 100, Block: 0, AttackHits: new[] { new AttackHitGroup(14, 1) })
        };

        var hand = new List<CardSnapshot>
        {
            new("DEF1", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, IsPlayable: true, EffectiveBlock: 7),
            new("DEF2", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, IsPlayable: true, EffectiveBlock: 7),
            new("ATK1", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, IsPlayable: true, RequiresEnemyTarget: true, BaseDamage: 14, Hits: 1),
            new("ATK2", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, IsPlayable: true, RequiresEnemyTarget: true, BaseDamage: 14, Hits: 1)
        };

        var snap = new CombatSnapshot(
            "NOB_ENC", 0, 6, 2, 2, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), enemies,
            new List<CardSnapshot>(), hand, new List<CardSnapshot>(), new List<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(2, sol.RecommendedPlans.Count);
        Assert.Equal("稳健保血", sol.RecommendedPlans[0].Tag);
        Assert.Equal(0, sol.RecommendedPlans[0].ExpectedHpLost);
        Assert.Equal("竞速抢攻", sol.RecommendedPlans[1].Tag);
        Assert.True(sol.RecommendedPlans[1].TotalDamageDealt > sol.RecommendedPlans[0].TotalDamageDealt);
    }

    [Fact]
    public void CardTextSemanticParser_DetectsPiercingWailAndStokeFromChineseText()
    {
        ParsedTextSemantics wail = CardTextSemanticParser.Parse("所有敌人本回合失去 6 点力量。消耗。");
        Assert.True(wail.ExtraRoles.HasFlag(CardRoles.StrengthDown));
        Assert.True(wail.ExtraRoles.HasFlag(CardRoles.AoE));
        Assert.True(wail.ExtraDynamics.HasFlag(CardDynamics.Exhaust));
        Assert.Equal(6, wail.EstimatedStrengthDown);

        ParsedTextSemantics stoke = CardTextSemanticParser.Parse("消耗你的所有手牌，抽取等量牌。消耗。");
        Assert.True(stoke.ExtraRoles.HasFlag(CardRoles.Draw));
        Assert.True(stoke.ExtraRoles.HasFlag(CardRoles.ExhaustSynergy));
        Assert.True(stoke.ExtraDynamics.HasFlag(CardDynamics.Exhaust));
    }

    [Fact]
    public void DraftSynergyRanker_RanksSynergyAndSkipProperly()
    {
        var deck = new List<CardSnapshot>();
        for (int i = 0; i < 5; i++) deck.Add(new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage));
        for (int i = 0; i < 5; i++) deck.Add(new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block));
        deck.Add(new("DARK_EMBRACE", "黑暗之拥", CardCategory.Power, 2, false, 0, false, CardRoles.BuffScaling | CardRoles.ExhaustSynergy));

        var offered = new List<CardSnapshot>
        {
            new("PIERCING_WAIL", "尖啸", CardCategory.Skill, 1, false, 0, false,
                Roles: CardRoles.AoE | CardRoles.StrengthDown, Dynamics: CardDynamics.Exhaust),
            new("PLAIN_STRIKE", "普通劈砍", CardCategory.Attack, 1, false, 0, false, Roles: CardRoles.FrontloadDamage)
        };

        DraftRecommendationSummary rec = DraftSynergyRanker.EvaluateAll(deck, offered, actIndex: 1, playerHp: 50, playerMaxHp: 80);
        Assert.Equal("PIERCING_WAIL", rec.RankedOptions[0].CardId);
        Assert.Contains("消耗", rec.RankedOptions[0].OneLineReason);
    }

    [Fact]
    public void TurnSequencingAnalyzer_NoFalsePositiveOnInflameBeforeBattleTrance()
    {
        // Standard correct play: Inflame (1-cost Power, 2 energy left) -> Battle Trance (0-cost Draw 3, 2 energy left) -> Strike
        var goodPlay = new List<PlayedCardEvent>
        {
            new("INFLAME", "燃烧", CardCategory.Power, CardRoles.BuffScaling, 1, EnergyAfterPlay: 2),
            new("BATTLE_TRANCE", "战斗专注", CardCategory.Skill, CardRoles.Draw, 0, EnergyAfterPlay: 2),
            new("STRIKE", "打击", CardCategory.Attack, CardRoles.FrontloadDamage, 1, EnergyAfterPlay: 1)
        };
        Assert.False(TurnSequencingAnalyzer.HasPlayBeforeDrawPattern(goodPlay));

        // Actual mistake: Strike (1) -> Defend (1) -> Pommel Strike (1, draw 1 with 0 energy left!)
        var badPlay = new List<PlayedCardEvent>
        {
            new("STRIKE", "打击", CardCategory.Attack, CardRoles.FrontloadDamage, 1, EnergyAfterPlay: 2),
            new("DEFEND", "防御", CardCategory.Skill, CardRoles.Block, 1, EnergyAfterPlay: 1),
            new("POMMEL", "剑柄打击", CardCategory.Attack, CardRoles.FrontloadDamage | CardRoles.Draw, 1, EnergyAfterPlay: 0)
        };
        Assert.True(TurnSequencingAnalyzer.HasPlayBeforeDrawPattern(badPlay));
    }

    [Fact]
    public void ReplayAttemptTracker_TracksSameEncounterAndResetsOnNewEncounter()
    {
        var tracker = new ReplayAttemptTracker();
        tracker.OnCombatEntered("SLIME_BOSS", floor: 16, startHp: 60);
        string group1 = tracker.CombatGroupId;
        Assert.False(string.IsNullOrWhiteSpace(group1));
        Assert.Equal(1, tracker.CurrentAttemptNumber);

        var a1 = tracker.RecordAttempt(endHp: 42, roundsPlayed: 4, cardsPlayed: 14, outcomeNote: "Replay");
        Assert.Equal(1, a1.AttemptNumber);
        Assert.Equal(18, a1.HpLost);

        tracker.OnCombatEntered("SLIME_BOSS", floor: 16, startHp: 60);
        Assert.Equal(group1, tracker.CombatGroupId);
        Assert.Equal(2, tracker.CurrentAttemptNumber);

        var a2 = tracker.RecordAttempt(endHp: 53, roundsPlayed: 4, cardsPlayed: 16, outcomeNote: "Replay");
        Assert.Equal(2, a2.AttemptNumber);
        Assert.Equal(7, a2.HpLost);

        tracker.OnCombatEntered("BYRDS", floor: 18, startHp: 53);
        Assert.NotEqual(group1, tracker.CombatGroupId);
        Assert.Equal(1, tracker.CurrentAttemptNumber);
        Assert.Empty(tracker.Attempts);
    }

    [Fact]
    public void RouteAnalyzer_AdaptsRecommendationBetweenHighHpAndLowHp()
    {
        // Two branches from start:
        // Col 1 -> Elite -> Elite -> Rest -> Boss
        // Col 4 -> Rest -> Shop -> Rest -> Boss
        var nodes = new List<MapNodeSnapshot>
        {
            new(1, 0, RouteNodeKind.Elite, new[] { (1, 1) }),
            new(1, 1, RouteNodeKind.Elite, new[] { (1, 2) }),
            new(1, 2, RouteNodeKind.RestSite, new[] { (2, 3) }),
            new(4, 0, RouteNodeKind.RestSite, new[] { (4, 1) }),
            new(4, 1, RouteNodeKind.Shop, new[] { (4, 2) }),
            new(4, 2, RouteNodeKind.RestSite, new[] { (2, 3) }),
            new(2, 3, RouteNodeKind.Boss, System.Array.Empty<(int, int)>())
        };
        var next = new[] { (1, 0), (4, 0) };

        // High HP (75/80) -> prefers Elite route (Col 1)
        RouteAnalysisSummary highHp = RouteAnalyzer.Analyze(nodes, next, actIndex: 0, currentRow: -1, playerHp: 75, playerMaxHp: 80, gold: 90);
        Assert.Equal(1, highHp.Branches[0].NextCol);

        // Low HP (22/80) -> switches to Rest/Safe route (Col 4)
        RouteAnalysisSummary lowHp = RouteAnalyzer.Analyze(nodes, next, actIndex: 0, currentRow: -1, playerHp: 22, playerMaxHp: 80, gold: 90);
        Assert.Equal(4, lowHp.Branches[0].NextCol);
    }

    [Fact]
    public void EventAnalyzer_RewardsRemovalAndFlagsLethalHpCost()
    {
        var options = new List<EventOptionSnapshot>
        {
            new(0, "献祭", "失去 30 点生命。获得一件遗物。", IsLocked: false, IsProceed: false),
            new(1, "净化", "移除牌组中的一张牌。", IsLocked: false, IsProceed: false),
            new(2, "离开", "离开此地。", IsLocked: false, IsProceed: false)
        };

        // Player only has 25 HP -> option 0 is lethal! Option 1 (remove) should rank #1 and option 0 flagged high risk at bottom.
        EventAnalysisSummary res = EventAnalyzer.Analyze("神秘祭坛", options, playerHp: 25, playerMaxHp: 80, gold: 100, deckSize: 16, actIndex: 1);
        Assert.Equal(3, res.RankedOptions.Count);
        Assert.Equal("净化", res.RankedOptions[0].Title);
        Assert.Equal("献祭", res.RankedOptions[2].Title);
        Assert.Equal("高风险", res.RankedOptions[2].RiskTag);
    }

    [Fact]
    public void TurnPlanSolver_RecommendsPotionsAndDeckControlTargets()
    {
        var enemies = new List<EnemyCombatSnapshot>
        {
            new(0, "GARDEN_EEL", "花园鳗[左1·20血]", Hp: 20, MaxHp: 20, Block: 0, AttackHits: new[] { new AttackHitGroup(18, 1) })
        };

        var hand = new List<CardSnapshot>
        {
            new("HEADBUTT", "头槌", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage,
                DescriptionText: "造成 9 点伤害。将弃牌堆中的一张牌放到抽牌堆顶部。", IsPlayable: true, RequiresEnemyTarget: true, BaseDamage: 9, Hits: 1),
            new("SURVIVOR", "生存者", CardCategory.Skill, 1, false, 0, false, CardRoles.Block | CardRoles.DiscardSynergy,
                DescriptionText: "获得 8 点格挡。丢弃一张牌。", IsPlayable: true, EffectiveBlock: 8),
            new("REFLEX_SLY", "狡诈飞刀", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Sly,
                DescriptionText: "狡诈。造成 8 点伤害。", IsPlayable: true, RequiresEnemyTarget: true, BaseDamage: 8, Hits: 1)
        };

        var discardPile = new List<CardSnapshot>
        {
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("DARK_EMBRACE", "黑暗之拥", CardCategory.Power, 2, false, 0, false, CardRoles.BuffScaling | CardRoles.ExhaustSynergy)
        };

        var potions = new List<PotionSnapshot>
        {
            new("FIRE_POTION", "火焰药水", "造成 20 点伤害。", IsActiveUsable: true, IsAutomatic: false, Damage: 20),
            new("BLOCK_POTION", "格挡药水", "获得 12 点格挡。", IsActiveUsable: true, IsAutomatic: false, Block: 12)
        };

        var snap = new CombatSnapshot(
            "EELS", 0, 5, 1, 1, 40, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), enemies,
            new List<CardSnapshot>(), hand, discardPile, new List<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: potions);

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Contains(sol.SafePotionSuggestions, s => s.Contains("火焰药水"));
        Assert.Contains(sol.SafeControlSuggestions, s => s.Contains("头槌") && s.Contains("黑暗之拥"));
        Assert.Contains(sol.SafeControlSuggestions, s => s.Contains("生存者") && s.Contains("触发狡诈"));
    }

    [Fact]
    public void RestSiteAnalyzer_PrefersHealAtLowHpAndSmithCoreCardAtHighHp()
    {
        var opts = new List<RestSiteOptionSnapshot>
        {
            new("HEAL", "休息", "回复生命。", IsEnabled: true),
            new("SMITH", "锻造", "升级一张牌。", IsEnabled: true)
        };

        var upgradable = new List<CardSnapshot>
        {
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("DARK_EMBRACE", "黑暗之拥", CardCategory.Power, 2, false, 0, false, CardRoles.BuffScaling | CardRoles.ExhaustSynergy)
        };

        RestSiteAnalysisSummary lowHp = RestSiteAnalyzer.Analyze(opts, upgradable, playerHp: 24, playerMaxHp: 80, actIndex: 0);
        Assert.Equal("HEAL", lowHp.RankedOptions[0].OptionId);

        RestSiteAnalysisSummary highHp = RestSiteAnalyzer.Analyze(opts, upgradable, playerHp: 72, playerMaxHp: 80, actIndex: 0);
        Assert.Equal("SMITH", highHp.RankedOptions[0].OptionId);
        Assert.Contains("黑暗之拥", highHp.TopUpgradeSuggestions[0]);
    }

    [Fact]
    public void TurnPlanSolver_PlaysCrimsonMantleOverStrikeInLongFight()
    {
        // Reproduces real playtest case: R2 vs 130 HP enemy (3x3=9 incoming), hand has Crimson Mantle+, Bash, Strike+
        ParsedTextSemantics mantleSem = CardTextSemanticParser.Parse("每回合开始时，失去1点生命，获得7点格挡。");
        Assert.Equal(7, mantleSem.PerTurnBlock);
        Assert.Equal(1, mantleSem.PerTurnSelfHpLoss);

        var hand = new List<CardSnapshot>
        {
            new("CRIMSON_MANTLE", "绯红披风+", CardCategory.Power, 1, false, 0, true,
                Roles: CardRoles.BuffScaling | CardRoles.Block,
                DescriptionText: "每回合开始时，失去1点生命，获得7点格挡。",
                PerTurnBlock: mantleSem.PerTurnBlock,
                PerTurnSelfHpLoss: mantleSem.PerTurnSelfHpLoss),
            new("BASH", "痛击", CardCategory.Attack, 2, false, 0, false,
                Roles: CardRoles.FrontloadDamage | CardRoles.Vulnerable,
                RequiresEnemyTarget: true, BaseDamage: 8, AppliesVulnerable: 2),
            new("STRIKE_IRONCLAD", "打击+", CardCategory.Attack, 1, false, 0, true,
                Roles: CardRoles.FrontloadDamage,
                RequiresEnemyTarget: true, BaseDamage: 9)
        };

        var enemy = new EnemyCombatSnapshot(0, "CORPSE_EEL", "骸鳗", Hp: 130, MaxHp: 140, Block: 0,
            AttackHits: new[] { new AttackHitGroup(3, 3) });

        var snap = new CombatSnapshot(
            EncounterId: "CORPSE_EEL", ActIndex: 0, Floor: 6, RoundNumber: 2, TurnNumber: 2,
            PlayerHp: 73, PlayerMaxHp: 100, PlayerBlock: 0, Energy: 3, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            PlayerPowers: new PlayerDefensePowers(),
            Enemies: new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(), Hand: hand, DiscardPile: Array.Empty<CardSnapshot>(), ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite",
            PostCombatHeal: 6);

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.True(sol.EstimatedRemainingTurns >= 5.0);
        Assert.NotEmpty(sol.RecommendedPlans);
        // Primary defensive/optimal recommendation MUST play Crimson Mantle+ instead of Strike+
        Assert.Contains(sol.RecommendedPlans[0].Steps, s => s.CardTitle == "绯红披风+");
    }

    [Fact]
    public void TurnPlanSolver_PlaysArmamentsPlusBeforeUnupgradedHandCards()
    {
        // Reproduces real playtest case: Shrug It Off (unupgraded, 8->11 block) + Armaments+ (5 block, upgrades all hand) vs 16 incoming
        ParsedTextSemantics armSem = CardTextSemanticParser.Parse("获得5点格挡。在本场战斗中升级所有手牌。");
        Assert.True(armSem.UpgradesAllHand);

        var hand = new List<CardSnapshot>
        {
            new("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false,
                Roles: CardRoles.Block | CardRoles.Draw, DrawAmount: 1, EffectiveBlock: 8, UpgradeBlockDelta: 3),
            new("FEEDING_FRENZY", "疯狂进食", CardCategory.Skill, 1, false, 0, false,
                Roles: CardRoles.BuffScaling, GainsStrength: 1),
            new("ARMAMENTS", "武装+", CardCategory.Skill, 1, false, 0, true,
                Roles: CardRoles.Block | CardRoles.BuffScaling, EffectiveBlock: 5, UpgradesAllHand: true),
            new("POMMEL_STRIKE", "剑柄打击+", CardCategory.Attack, 1, false, 0, true,
                Roles: CardRoles.FrontloadDamage | CardRoles.Draw, RequiresEnemyTarget: true, BaseDamage: 10, DrawAmount: 2)
        };

        var enemy = new EnemyCombatSnapshot(0, "SOUL_FYSH", "灵魂异鱼", Hp: 120, MaxHp: 120, Block: 0,
            AttackHits: new[] { new AttackHitGroup(16, 1) });

        var snap = new CombatSnapshot(
            EncounterId: "SOUL_FYSH", ActIndex: 0, Floor: 16, RoundNumber: 2, TurnNumber: 2,
            PlayerHp: 60, PlayerMaxHp: 80, PlayerBlock: 0, Energy: 3, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            PlayerPowers: new PlayerDefensePowers(),
            Enemies: new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(), Hand: hand, DiscardPile: Array.Empty<CardSnapshot>(), ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        TurnPlanOption best = sol.RecommendedPlans[0];
        int armIdx = best.Steps.ToList().FindIndex(s => s.CardTitle == "武装+");
        int shrugIdx = best.Steps.ToList().FindIndex(s => s.CardTitle == "耸肩无视");

        Assert.True(armIdx >= 0 && shrugIdx >= 0, "Both Armaments+ and Shrug It Off should be played");
        Assert.True(armIdx < shrugIdx, "Armaments+ MUST be played BEFORE unupgraded Shrug It Off");
        Assert.Equal(0, best.ExpectedHpLost); // 5 + (8+3) = 16 block -> 0 HP lost!
    }

    [Fact]
    public void DraftSynergyRanker_ValuesCrimsonMantleHighlyWithBurningBlood()
    {
        var deck = new List<CardSnapshot>
        {
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block),
            new("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable)
        };

        var offered = new List<CardSnapshot>
        {
            new("CRIMSON_MANTLE", "绯红披风", CardCategory.Power, 1, false, 0, false,
                Roles: CardRoles.BuffScaling | CardRoles.Block,
                PerTurnBlock: 7, PerTurnSelfHpLoss: 1),
            new("RAGE", "狂怒", CardCategory.Skill, 0, false, 0, false,
                Roles: CardRoles.Block, TriggerOnAttackBlock: 3),
            new("CLASH", "交锋", CardCategory.Attack, 0, false, 0, false,
                Roles: CardRoles.FrontloadDamage)
        };

        DraftRecommendationSummary res = DraftSynergyRanker.EvaluateAll(deck, offered, actIndex: 0, playerHp: 70, playerMaxHp: 80, postCombatHeal: 6);
        Assert.Equal("CRIMSON_MANTLE", res.RankedOptions[0].CardId);
        Assert.True(res.RankedOptions[0].Score >= 70);
    }

    [Fact]
    public void CombatAiSession_PreservesDossierPrefixAcrossRoundsAndRollsBackOnUndo()
    {
        var session = new CombatAiSession();
        var relics = new[] { new RelicSnapshot("BURNING_BLOOD", "燃烧之血", "战斗结束时回复6点生命。") };
        var enemyPower = new[] { new PowerInfoSnapshot("EEL_ARMOR", "渊甲", 70, false, "受到70点伤害后破碎。") };
        var enemy = new EnemyCombatSnapshot(0, "CORPSE_EEL", "骸鳗", 130, 140, 0,
            AttackHits: new[] { new AttackHitGroup(3, 3) }, AllPowers: enemyPower);
        var hand1 = new[]
        {
            new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable, DescriptionText: "造成8点伤害，给予2层易伤。")
        };

        var snapR1 = new CombatSnapshot(
            EncounterId: "CORPSE_EEL", ActIndex: 0, Floor: 6, RoundNumber: 1, TurnNumber: 1,
            PlayerHp: 75, PlayerMaxHp: 100, PlayerBlock: 0, Energy: 3, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            PlayerPowers: new PlayerDefensePowers(), Enemies: new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(), Hand: hand1, DiscardPile: Array.Empty<CardSnapshot>(), ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", EncounterTitle: "骸鳗", CharacterTitle: "铁甲战士", Relics: relics, PostCombatHeal: 6);

        CombatSolutionSummary sol1 = TurnPlanSolver.Solve(snapR1);
        var (msgsR1, userR1) = session.BuildMessages(snapR1, sol1, currentActionCount: 0);

        Assert.Equal(2, msgsR1.Count); // system + R1 user (with dossier)
        Assert.Contains("本战静态档案", userR1);
        Assert.Contains("燃烧之血", userR1);
        Assert.Contains("受到70点伤害后破碎", userR1);

        session.CommitTurn(1, 0, userR1, "痛击(骸鳗)\n先挂易伤\n[deepseek-chat · 0.8s]");

        // Round 2: prefix messages[0..2] MUST stay identical for KV-Cache, and R2 delta does NOT repeat static dossier or already-explained power desc
        var snapR2 = snapR1 with { RoundNumber = 2, TurnNumber = 2, PlayerHp = 73 };
        CombatSolutionSummary sol2 = TurnPlanSolver.Solve(snapR2);
        var (msgsR2, userR2) = session.BuildMessages(snapR2, sol2, currentActionCount: 2);

        Assert.Equal(4, msgsR2.Count); // system + R1 user + R1 assistant + R2 user
        Assert.Equal(userR1, msgsR2[1].Content);
        Assert.DoesNotContain("本战静态档案", userR2);
        Assert.DoesNotContain("受到70点伤害后破碎", userR2); // Already explained in R1!
        session.CommitTurn(2, 2, userR2, "痛击 -> 绯红披风+");
        Assert.Equal(2, session.TurnCount);

        // Undo back to actionCount=1 drops R2 turn cleanly
        session.RollbackToActionCount(1);
        Assert.Equal(1, session.TurnCount);
    }

    // ==================== v3.5.0 Adversarial Regression Suite ====================

    [Fact]
    public void P0_DoomDoesNotSkipEnemyAttack_PoisonIgnoresBlock_OstyAbsorbsDamage()
    {
        // 1. Poison ignores enemy Block and kills BEFORE enemy attacks -> 0 HP lost!
        var poisonedEnemy = new EnemyCombatSnapshot(
            0, "SHIELD_BUG", "盾虫", Hp: 10, MaxHp: 30, Block: 20, Poison: 10,
            AttackHits: new[] { new AttackHitGroup(15, 1) });
        DefenseOutcome poisonOut = CombatDamageCalculator.SimulateEndOfTurnDefense(
            0, new PlayerDefensePowers(), new[] { poisonedEnemy });
        Assert.True(CombatDamageCalculator.IsDeadBeforeAttack(10, 10));
        Assert.Equal(0, poisonOut.ExactHpLost);

        // 2. Doom executes AFTER enemy turn -> enemy STILL attacks for 15!
        var doomedEnemy = new EnemyCombatSnapshot(
            0, "DOOM_MOB", "厄运怪", Hp: 10, MaxHp: 30, Block: 0, Poison: 0, Doom: 15,
            AttackHits: new[] { new AttackHitGroup(15, 1) });
        Assert.False(CombatDamageCalculator.IsDeadBeforeAttack(10, 0));
        Assert.True(CombatDamageCalculator.IsDeadAfterEnemyTurn(10, 0, 15));
        DefenseOutcome doomOut = CombatDamageCalculator.SimulateEndOfTurnDefense(
            0, new PlayerDefensePowers(), new[] { doomedEnemy });
        Assert.Equal(15, doomOut.ExactHpLost);

        // Solver survival check: Player has 12 HP vs 15 dmg Doom-marked enemy -> MUST defend to survive!
        var hand = new List<CardSnapshot>
        {
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snap = new CombatSnapshot(
            "DOOM_TEST", 0, 5, 2, 2, PlayerHp: 12, PlayerMaxHp: 60, PlayerBlock: 0, Energy: 1, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { doomedEnemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal("防御", sol.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal(10, sol.RecommendedPlans[0].ExpectedHpLost); // 15 - 5 = 10 < 12 HP (survived!)

        // 3. Necrobinder Osty absorbs unblocked damage between Block and Player HP
        DefenseOutcome ostyOut = CombatDamageCalculator.SimulateEndOfTurnDefense(
            currentBlock: 5, new PlayerDefensePowers(), new[] { doomedEnemy }, ostyHp: 12);
        Assert.Equal(0, ostyOut.ExactHpLost);
        Assert.Equal(10, ostyOut.OstyHpAbsorbed);
    }

    [Fact]
    public void P0_CardTextSemanticParser_HandlesStartOfTurnPeriodicIconsAndEndsTurn()
    {
        ParsedTextSemantics mantle = CardTextSemanticParser.Parse("在你的回合开始时，失去1点生命，获得7点格挡。");
        Assert.True(mantle.IsStartOfTurnPeriodic);
        Assert.Equal(7, mantle.PerTurnBlock);
        Assert.Equal(1, mantle.PerTurnSelfHpLoss);

        ParsedTextSemantics icons = CardTextSemanticParser.Parse("在你的回合开始时，获得[img]res://energy_icon.png[/img]和[img]res://star_icon.png[/img]。");
        Assert.True(icons.IsStartOfTurnPeriodic);
        Assert.Equal(1, icons.PerTurnEnergy);
        Assert.Equal(1, icons.PerTurnStars);

        ParsedTextSemantics voidForm = CardTextSemanticParser.Parse("获得虚空形态。结束你的回合。");
        Assert.True(voidForm.EndsTurn);

        // Even if Crimson Mantle card snapshot carries raw EffectiveBlock=7 with IsStartOfTurnPeriodic=true,
        // TurnPlanSolver MUST NOT grant immediate +7 block on the turn it is played!
        var enemy = new EnemyCombatSnapshot(0, "MOB", "怪物", Hp: 50, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var hand = new List<CardSnapshot>
        {
            new("CRIMSON_MANTLE", "绯红披风", CardCategory.Power, 1, false, 0, false,
                Roles: CardRoles.BuffScaling | CardRoles.Block,
                EffectiveBlock: 7, PerTurnBlock: 7, PerTurnSelfHpLoss: 1, IsStartOfTurnPeriodic: true)
        };
        var snap = new CombatSnapshot(
            "MANTLE_ZERO_IMM", 0, 3, 1, 1, 70, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(11, sol.RecommendedPlans[0].ExpectedHpLost); // Full 10 enemy damage + 1 CrimsonMantle next-turn self-damage, NOT 3!
    }

    [Fact]
    public void P1_BowlbugImbalanced_PrioritizesFullBlockStunOverPartialDamage()
    {
        var bowlbug = new EnemyCombatSnapshot(
            0, "BOWLBUG_ROCK", "盛碗虫", Hp: 60, MaxHp: 60, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("IMBALANCED_POWER", "失衡", 1, true, "完全格挡其攻击后眩晕。") });

        var hand = new List<CardSnapshot>
        {
            new("DEF1", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new("DEF2", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 8)
        };

        var snap = new CombatSnapshot(
            "BOWLBUG_ENC", 0, 4, 1, 1, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { bowlbug },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(0, sol.RecommendedPlans[0].ExpectedHpLost);
        Assert.Equal(2, sol.RecommendedPlans[0].Steps.Count(s => s.CardTitle == "防御"));
    }

    [Fact]
    public void P1_AsleepEnemy_AvoidsChipWakeAndPrioritizesPowerSetup()
    {
        var sleeper = new EnemyCombatSnapshot(
            0, "LAGAVULIN", "乐嘉维林", Hp: 110, MaxHp: 110, Block: 8,
            AttackHits: Array.Empty<AttackHitGroup>(),
            AllPowers: new[] { new PowerInfoSnapshot("ASLEEP_POWER", "沉睡", 3, false, "受到生命伤害时惊醒。") });

        var hand = new List<CardSnapshot>
        {
            new("INFLAME", "燃烧", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, GainsStrength: 2),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 12)
        };

        var snap = new CombatSnapshot(
            "SLEEP_ENC", 0, 8, 1, 1, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { sleeper },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite");

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        TurnPlanOption best = sol.RecommendedPlans[0];
        Assert.Contains(best.Steps, s => s.CardTitle == "燃烧");
        Assert.DoesNotContain(best.Steps, s => s.CardTitle == "打击"); // Do NOT wake sleeper with chip damage!
    }

    [Fact]
    public void P1_ThornsEnemy_PlaysBlockBeforeAttack()
    {
        var toad = new EnemyCombatSnapshot(
            0, "THORNS_TOAD", "棘刺蟾蜍", Hp: 40, MaxHp: 40, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            AllPowers: new[] { new PowerInfoSnapshot("THORNS_POWER", "荆棘", 4, false, "每次受击反弹4伤。") });

        var hand = new List<CardSnapshot>
        {
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 9),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
        };

        var snap = new CombatSnapshot(
            "TOAD_ENC", 0, 5, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { toad },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        TurnPlanOption best = sol.RecommendedPlans[0];
        Assert.Equal(0, best.ExpectedHpLost);
        Assert.Equal("防御", best.Steps[0].CardTitle);
        Assert.Equal("打击", best.Steps[1].CardTitle);
    }

    [Fact]
    public void P1_ReattachDecimillipede_ForbidsSingleKillAndRewardsSimultaneousClear()
    {
        var reattachPower = new[] { new PowerInfoSnapshot("REATTACH_POWER", "重连", 1, false, "若其他体节存活，死亡后复活。") };

        // Case A: 3 segments at 15 HP each, hand has two 8-dmg attacks -> prefers knocking down 1 segment (control 2 turns + half HP revive), NOT full lethal!
        var segsA = new[]
        {
            new EnemyCombatSnapshot(0, "DECIMILLIPEDE", "千足虫[左1]", Hp: 15, MaxHp: 30, Block: 0, AllPowers: reattachPower),
            new EnemyCombatSnapshot(1, "DECIMILLIPEDE", "千足虫[左2]", Hp: 15, MaxHp: 30, Block: 0, AllPowers: reattachPower),
            new EnemyCombatSnapshot(2, "DECIMILLIPEDE", "千足虫[左3]", Hp: 15, MaxHp: 30, Block: 0, AllPowers: reattachPower)
        };
        var handA = new List<CardSnapshot>
        {
            new("ATK1", "重斩", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 8),
            new("ATK2", "重斩", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 8)
        };
        var snapA = new CombatSnapshot(
            "MILLI_A", 1, 20, 2, 2, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), segsA,
            Array.Empty<CardSnapshot>(), handA, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary solA = TurnPlanSolver.Solve(snapA);
        Assert.Equal(0, solA.RecommendedPlans[0].EnemiesKilled);
        Assert.False(solA.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(2, solA.RecommendedPlans[0].Steps.Count);
        Assert.Equal(solA.RecommendedPlans[0].Steps[0].TargetEnemyName, solA.RecommendedPlans[0].Steps[1].TargetEnemyName);

        // Case B: All 3 segments at 6 HP, hand has 8-dmg AoE -> Simultaneous clear IS full lethal!
        var segsB = new[]
        {
            new EnemyCombatSnapshot(0, "DECIMILLIPEDE", "千足虫[左1]", Hp: 6, MaxHp: 30, Block: 0, AllPowers: reattachPower),
            new EnemyCombatSnapshot(1, "DECIMILLIPEDE", "千足虫[左2]", Hp: 6, MaxHp: 30, Block: 0, AllPowers: reattachPower),
            new EnemyCombatSnapshot(2, "DECIMILLIPEDE", "千足虫[左3]", Hp: 6, MaxHp: 30, Block: 0, AllPowers: reattachPower)
        };
        var handB = new List<CardSnapshot>
        {
            new("CLEAVE", "顺劈斩", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage | CardRoles.AoE, TargetAllEnemies: true, BaseDamage: 8)
        };
        var snapB = new CombatSnapshot(
            "MILLI_B", 1, 20, 4, 4, 70, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), segsB,
            Array.Empty<CardSnapshot>(), handB, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary solB = TurnPlanSolver.Solve(snapB);
        Assert.True(solB.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("全清斩杀", solB.RecommendedPlans[0].Tag);
    }

    [Fact]
    public void P1_AdaptableNotFullLethal_AndSteamEruptionExplosionCountedInDefense()
    {
        // Case A: ADAPTABLE boss at 8 HP -> hitting 0 HP does NOT trigger AllDead / FullLethal!
        var adaptableBoss = new EnemyCombatSnapshot(
            0, "TEST_SUBJECT", "实验体#C177", Hp: 8, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("ADAPTABLE_POWER", "适应性", 1, false, "血量归零进入下一阶段。") });
        var handA = new List<CardSnapshot>
        {
            new("HEAVY", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10)
        };
        var snapA = new CombatSnapshot(
            "TEST_SUBJ", 1, 32, 3, 3, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { adaptableBoss },
            Array.Empty<CardSnapshot>(), handA, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        CombatSolutionSummary solA = TurnPlanSolver.Solve(snapA);
        Assert.False(solA.RecommendedPlans[0].IsFullLethal);
        Assert.NotEqual("全清斩杀", solA.RecommendedPlans[0].Tag);
        Assert.True(solA.EstimatedRemainingTurns >= 4.5);

        // Case B: STEAM_ERUPTION (25 death blast) vs 10 HP player -> MUST block before/with killing!
        var giant = new EnemyCombatSnapshot(
            0, "WATERFALL_GIANT", "瀑布巨兽", Hp: 8, MaxHp: 120, Block: 0,
            AttackHits: new[] { new AttackHitGroup(15, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("STEAM_ERUPTION_POWER", "蒸汽喷发", 25, false, "死亡时造成25点伤害。") });
        var handB = new List<CardSnapshot>
        {
            new("HEAVY", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10),
            new("IMPERVIOUS", "岿然不动", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 30)
        };
        var snapB = new CombatSnapshot(
            "GIANT_ENC", 0, 16, 5, 5, PlayerHp: 10, PlayerMaxHp: 80, PlayerBlock: 0, Energy: 2, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { giant },
            Array.Empty<CardSnapshot>(), handB, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        CombatSolutionSummary solB = TurnPlanSolver.Solve(snapB);
        Assert.True(solB.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(0, solB.RecommendedPlans[0].ExpectedHpLost);
        Assert.Contains(solB.RecommendedPlans[0].Steps, s => s.CardTitle == "岿然不动");
    }

    [Fact]
    public void P1_RelicSim_OrichalcumAndPenNibSequencing()
    {
        // Case A: Orichalcum (+6 Block if 0 Block) vs 6 incoming -> plays Strike (0 blk -> +6 Orichalcum -> 0 HP lost) instead of 5-blk Defend (-1 HP)!
        var enemyA = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 30, MaxHp: 30, Block: 0,
            AttackHits: new[] { new AttackHitGroup(6, 1) });
        var handA = new List<CardSnapshot>
        {
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snapA = new CombatSnapshot(
            "ORI_ENC", 0, 3, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemyA },
            Array.Empty<CardSnapshot>(), handA, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Relics: new[] { new RelicSnapshot("ORICHALCUM", "奥利哈钢", "回合结束无格挡时获得6甲。") });
        CombatSolutionSummary solA = TurnPlanSolver.Solve(snapA);
        Assert.Equal("打击", solA.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal(0, solA.RecommendedPlans[0].ExpectedHpLost);

        // Case B: Pen Nib Counter = 9 (Engine Hook.ModifyDamage ALREADY pre-multiplied ALL hand attacks by 2x!)
        // Strike base 6 -> engine shows 12; Heavy base 14 -> engine shows 28.
        // Solver MUST play Heavy first (28, NOT 56!) then un-scaled Strike (6, NOT 12!) = 34 total dmg!
        var enemyB = new EnemyCombatSnapshot(0, "DUMMY", "木桩", Hp: 60, MaxHp: 60, Block: 0);
        var handB9 = new List<CardSnapshot>
        {
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 12),
            new("HEAVY", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 28)
        };
        var snapB9 = new CombatSnapshot(
            "PEN9_ENC", 0, 5, 1, 1, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemyB },
            Array.Empty<CardSnapshot>(), handB9, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Relics: new[] { new RelicSnapshot("PEN_NIB", "钢笔尖", "第10张攻击双倍伤害。", Counter: 9) });
        CombatSolutionSummary solB9 = TurnPlanSolver.Solve(snapB9);
        Assert.Equal("重击", solB9.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal("打击", solB9.RecommendedPlans[0].Steps[1].CardTitle);
        Assert.Equal(34, solB9.RecommendedPlans[0].TotalDamageDealt);

        // Case C: Pen Nib Counter = 8 (Engine shows normal 1x: Strike=6, Heavy=14) -> Strike(6, counter->9) BEFORE Heavy(14->28) = 34 dmg!
        var handB8 = new List<CardSnapshot>
        {
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new("HEAVY", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 14)
        };
        var snapB8 = snapB9 with
        {
            Hand = handB8,
            Relics = new[] { new RelicSnapshot("PEN_NIB", "钢笔尖", "第10张攻击双倍伤害。", Counter: 8) }
        };
        CombatSolutionSummary solB8 = TurnPlanSolver.Solve(snapB8);
        Assert.Equal("打击", solB8.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal("重击", solB8.RecommendedPlans[0].Steps[1].CardTitle);
        Assert.Equal(34, solB8.RecommendedPlans[0].TotalDamageDealt);
    }

    [Fact]
    public void P1_ZeroCostDrawFirst_AndEndsTurnVoidFormLast()
    {
        var enemy = new EnemyCombatSnapshot(0, "MOB", "精英怪", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });

        // Case A: 0-cost Battle Trance MUST be played FIRST while energy is high (3 left > 0 left)
        var handDraw = new List<CardSnapshot>
        {
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new("BATTLE_TRANCE", "战斗专注", CardCategory.Skill, 0, false, 0, false, CardRoles.Draw, DrawAmount: 3)
        };
        var snapDraw = new CombatSnapshot(
            "DRAW_FIRST", 0, 5, 1, 1, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), handDraw, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary solDraw = TurnPlanSolver.Solve(snapDraw);
        Assert.Equal("战斗专注", solDraw.RecommendedPlans[0].Steps[0].CardTitle);

        // Case B: EndsTurn (VOID_FORM) MUST be played LAST after spending other energy
        var handVoid = new List<CardSnapshot>
        {
            new("VOID_FORM", "虚空形态", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, EndsTurn: true),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 10),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 8)
        };
        var snapVoid = new CombatSnapshot(
            "VOID_LAST", 1, 18, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), handVoid, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        CombatSolutionSummary solVoid = TurnPlanSolver.Solve(snapVoid);
        TurnPlanOption bestVoid = solVoid.RecommendedPlans[0];
        Assert.Equal(3, bestVoid.Steps.Count);
        Assert.Equal("虚空形态", bestVoid.Steps[^1].CardTitle);
    }

    [Fact]
    public void P1_SkittishFirstHitBlock_PlaysBigSingleHitBeforeMultiHit_AndHeadbuttUsesDrawLookahead()
    {
        // Case A: Skittish (+8 Block after first hit): Heavy(14) then Twin(4x2) deals 14 HP; Twin then Heavy deals only 10 HP!
        var eel = new EnemyCombatSnapshot(
            0, "GARDEN_EEL", "花园幽灵鳗", Hp: 50, MaxHp: 50, Block: 0,
            AllPowers: new[] { new PowerInfoSnapshot("SKITTISH_POWER", "胆怯", 8, false, "首次受击获得8甲。") });
        var hand = new List<CardSnapshot>
        {
            new("TWIN_STRIKE", "双刃斩", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 4, Hits: 2),
            new("HEAVY", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 14, Hits: 1)
        };
        var snap = new CombatSnapshot(
            "SKITTISH_ENC", 0, 4, 1, 1, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { eel },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal("重击", sol.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal("双刃斩", sol.RecommendedPlans[0].Steps[1].CardTitle);

        // Case B: Headbutt when enemy is NOT attacking this turn & no playable draw -> checks draw-pile block deficit!
        var drawPileAllAtk = new List<CardSnapshot>
        {
            new("STRIKE_1", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("STRIKE_2", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("STRIKE_3", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage),
            new("STRIKE_4", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage)
        };
        var discardPile = new List<CardSnapshot>
        {
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6),
            new("IRON_WALL", "铁壁", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 15)
        };
        var headbuttHand = new List<CardSnapshot>
        {
            new("HEADBUTT", "头槌", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage,
                DescriptionText: "造成 9 点伤害。将弃牌堆中的一张牌放到抽牌堆顶部。", RequiresEnemyTarget: true, BaseDamage: 9)
        };
        var snapHead = new CombatSnapshot(
            "HEADBUTT_LOOK", 0, 4, 2, 2, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { new EnemyCombatSnapshot(0, "M", "怪", 40, 40, 0) },
            drawPileAllAtk, headbuttHand, discardPile, Array.Empty<CardSnapshot>());
        List<string> tips = TurnPlanSolver.EvaluateDeckControlSuggestions(snapHead, handHasPlayableDraw: false);
        Assert.Contains(tips, t => t.Contains("缺防") && t.Contains("铁壁"));
    }

    [Fact]
    public void P1_PotionValueEvaluator_FourTierEvThresholdsAndWhiteBeastFullBelt()
    {
        var enemy = new EnemyCombatSnapshot(0, "MOB", "普通怪", Hp: 50, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) });
        var baseDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { enemy });

        // Case A: Monster fight, High HP (75/80), belt not full (1/3) -> DO NOT burn Tier-S Ghost in a Jar for 12 dmg!
        var ghost = new PotionSnapshot("GHOST_IN_A_JAR", "罐装幽灵", "获得1层无实体。", IsActiveUsable: true, IsAutomatic: false, GrantsIntangibleOrBuffer: true, Rarity: "Rare");
        var snapHighHp = new CombatSnapshot(
            "POT_A", 0, 4, 1, 1, 75, 80, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Monster", Potions: new[] { ghost }, MaxPotionSlots: 3);
        List<string> tipsA = PotionValueEvaluator.BuildSuggestions(snapHighHp, Array.Empty<TurnPlanOption>(), baseDef, 3.0);
        Assert.Empty(tipsA);

        // Case B: Full belt (3/3) + White Beast Statue -> aggressively drink Tier-B Block Potion to save 12 HP!
        var blockPot = new PotionSnapshot("BLOCK_POTION", "格挡药水", "获得12点格挡。", IsActiveUsable: true, IsAutomatic: false, Block: 12, Rarity: "Common");
        var fairy = new PotionSnapshot("FAIRY_IN_A_BOTTLE", "瓶中精灵", "致命伤时复活。", IsActiveUsable: false, IsAutomatic: true, Rarity: "Rare");
        var fruit = new PotionSnapshot("FRUIT_JUICE", "果味药水", "最大生命+5。", IsActiveUsable: true, IsAutomatic: false, Rarity: "Rare");
        var snapFullBelt = snapHighHp with
        {
            PlayerHp = 50,
            Potions = new[] { blockPot, fairy, fruit },
            Relics = new[] { new RelicSnapshot("WHITE_BEAST_STATUE", "白兽雕像", "战斗胜利必掉药水。") },
            MaxPotionSlots = 3
        };
        List<string> tipsB = PotionValueEvaluator.BuildSuggestions(snapFullBelt, Array.Empty<TurnPlanOption>(), baseDef, 3.0);
        Assert.Contains(tipsB, t => t.Contains("果味药水"));
        Assert.Contains(tipsB, t => t.Contains("格挡药水"));
        Assert.DoesNotContain(tipsB, t => t.Contains("瓶中精灵"));
    }

    [Fact]
    public void P2_CombatAiSession_V35WireFormatCompressesDossierAndSurfacesLiveContext()
    {
        var session = new CombatAiSession();
        var relics = new[]
        {
            new RelicSnapshot("PEN_NIB", "钢笔尖", "每第10张攻击双倍伤害。", Counter: 8),
            new RelicSnapshot("BURNING_BLOOD", "燃烧之血", "战后回复6血。")
        };
        var enemy = new EnemyCombatSnapshot(
            0, "THORNS_TOAD", "棘刺蟾蜍", Hp: 80, MaxHp: 80, Block: 0,
            AttackHits: new[] { new AttackHitGroup(14, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("THORNS_POWER", "荆棘", 3, false, "受击反弹3伤。") },
            IntentSummary: "14",
            RecentIntentHistory: new[] { "防", "14" });

        var deckDraw = new List<CardSnapshot>
        {
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, DescriptionText: "造成6点伤害。", BaseDamage: 6),
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, DescriptionText: "造成6点伤害。", BaseDamage: 6),
            new("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, DescriptionText: "获得5点格挡。", EffectiveBlock: 5),
            new("DARK_EMBRACE", "黑暗之拥", CardCategory.Power, 2, false, 0, false, CardRoles.BuffScaling, DescriptionText: "每当你消耗牌时抽1张牌。")
        };
        var handR1 = new List<CardSnapshot>
        {
            new("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, DescriptionText: "获得7点格挡，这是一段很长的基础防御描述文本不应该在R2重复出现。", EffectiveBlock: 7),
            new("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, DescriptionText: "获得7点格挡，这是一段很长的基础防御描述文本不应该在R2重复出现。", EffectiveBlock: 7),
            new("HEAVY_BLADE", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, DescriptionText: "造成14点伤害。", RequiresEnemyTarget: true, BaseDamage: 14),
            new("HEAVY_BLADE", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, DescriptionText: "造成14点伤害。", RequiresEnemyTarget: true, BaseDamage: 14)
        };
        var mapLook = new MapLookaheadSnapshot("心脏", StepsToNearestElite: 2, StepsToNearestRest: 1);
        var potions = new[]
        {
            new PotionSnapshot("BLOCK_POTION", "格挡药水", "获得12甲。", true, false, Block: 12),
            new PotionSnapshot("FIRE_POTION", "火焰药水", "造成20伤。", true, false, Damage: 20),
            new PotionSnapshot("ENERGY_POTION", "能量药水", "获得2费。", true, false, Energy: 2)
        };

        var snapR1 = new CombatSnapshot(
            "TOAD_V35", 0, 5, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            deckDraw, handR1, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: potions, EncounterTitle: "棘刺蟾蜍", CharacterTitle: "亡灵契约师",
            Relics: relics, PostCombatHeal: 6, MaxPotionSlots: 3, OstyHp: 18, OstyMaxHp: 20, MapLookahead: mapLook);

        CombatSolutionSummary sol1 = TurnPlanSolver.Solve(snapR1);
        var (_, userR1) = session.BuildMessages(snapR1, sol1, 0);

        // R1 static dossier assertions
        Assert.Contains("Boss:心脏", userR1);
        Assert.Contains("距精英2步", userR1);
        Assert.Contains("基础:", userR1);
        session.CommitTurn(1, 0, userR1, "先防后打");

        // R2: Pen Nib counter updated to 9 + newly generated Shiv card in hand
        var handR2 = handR1.Concat(new[]
        {
            new CardSnapshot("SHIV", "小刀", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, CardDynamics.Exhaust,
                DescriptionText: "造成4点伤害。消耗。", RequiresEnemyTarget: true, BaseDamage: 4)
        }).ToList();
        var snapR2 = snapR1 with
        {
            RoundNumber = 2,
            TurnNumber = 2,
            Hand = handR2,
            Relics = new[]
            {
                new RelicSnapshot("PEN_NIB", "钢笔尖", "每第10张攻击双倍伤害。", Counter: 9),
                new RelicSnapshot("BURNING_BLOOD", "燃烧之血", "战后回复6血。")
            }
        };
        CombatSolutionSummary sol2 = TurnPlanSolver.Solve(snapR2);
        var (_, userR2) = session.BuildMessages(snapR2, sol2, 2);

        Assert.Contains("⚠机制:", userR2);
        Assert.Contains("⚡遗物: 钢笔尖[9/10!下攻×2]", userR2);
        Assert.Contains("Osty 18/20", userR2);
        Assert.Contains("药水(3/3满)", userR2);
        Assert.Contains("史:防→14", userR2);
        Assert.Contains("抽牌预测:", userR2);
        Assert.Contains("未上手能力:黑暗之拥", userR2);
        Assert.Contains("小刀[新]", userR2);
        Assert.DoesNotContain("不应该在R2重复出现", userR2); // Archived basic card text NOT repeated!
    }

    // ==================== v3.5.0 Round-2 Adversarial Fix Suite ====================

    [Fact]
    public void R2_PenNib9_NoQuadrupleDouble_AndStrengthScalesCleanly()
    {
        // Pen Nib at 9: Engine shows Heavy = 20 (base 10 * 2), Strike = 12 (base 6 * 2).
        // Playing Inflame (+2 Str) -> Heavy -> Strike:
        // Heavy = (10 + 2) * 2 = 24; Strike = (6 + 2) * 1 = 8; Total = 32 (NOT 4x = 44 or residual 2x = 40!)
        var enemy = new EnemyCombatSnapshot(0, "TARGET", "靶子", Hp: 100, MaxHp: 100, Block: 0);
        var hand = new List<CardSnapshot>
        {
            new("INFLAME", "燃烧", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, GainsStrength: 2),
            new("HEAVY", "重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 20),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 12)
        };
        var snap = new CombatSnapshot(
            "PEN9_STR", 0, 5, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Relics: new[] { new RelicSnapshot("PEN_NIB", "钢笔尖", "第10张攻击双倍伤害。", Counter: 9) });

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        TurnPlanOption best = sol.RecommendedPlans[0];
        Assert.Equal("燃烧", best.Steps[0].CardTitle);
        Assert.Equal("重击", best.Steps[1].CardTitle);
        Assert.Equal("打击", best.Steps[2].CardTitle);
        Assert.Equal(32, best.TotalDamageDealt);
    }

    [Fact]
    public void R2_NeurosurgeImmediateEnergyPreserved_AndFriendshipPeriodicMatched()
    {
        // NEUROSURGE: immediate +3 energy BEFORE the start-of-turn periodic clause MUST NOT be swallowed into PerTurnEnergy!
        ParsedTextSemantics neuro = CardTextSemanticParser.Parse(
            "获得[img]energy_icon[/img][img]energy_icon[/img][img]energy_icon[/img]。在你的回合开始时，失去3点生命。");
        Assert.True(neuro.IsStartOfTurnPeriodic);
        Assert.Equal(0, neuro.PerTurnEnergy);
        Assert.Equal(3, neuro.PerTurnSelfHpLoss);

        // FRIENDSHIP: "在你的每个回合开始时" must match StartOfTurnPeriodic!
        ParsedTextSemantics friendship = CardTextSemanticParser.Parse("在你的每个回合开始时，获得4点格挡。");
        Assert.True(friendship.IsStartOfTurnPeriodic);
        Assert.Equal(4, friendship.PerTurnBlock);

        // BERSERK: energy icon AFTER start-of-turn clause IS periodic energy!
        ParsedTextSemantics berserk = CardTextSemanticParser.Parse("在你的回合开始时，获得[img]energy_icon[/img]。");
        Assert.True(berserk.IsStartOfTurnPeriodic);
        Assert.Equal(1, berserk.PerTurnEnergy);
    }

    [Fact]
    public void R2_FakeOrichalcum_DoesNotGrantZeroBlockBonus()
    {
        // Enemy hits for 6; player has FAKE_ORICHALCUM (奥利哈钢？？？) -> MUST NOT assume +6 block at 0 block!
        var enemy = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 30, MaxHp: 30, Block: 0,
            AttackHits: new[] { new AttackHitGroup(6, 1) });
        var hand = new List<CardSnapshot>
        {
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snap = new CombatSnapshot(
            "FAKE_ORI", 0, 3, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Relics: new[] { new RelicSnapshot("FAKE_ORICHALCUM", "奥利哈钢？？？", "啥都不干。") });

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(6, sol.CurrentDefenseIfEndNow.ExactHpLost); // No fake +6 block!
        Assert.Equal("防御", sol.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal(1, sol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void R2_WraithFormAndBuffer_SaveFromLethalDamage_AndNoPowerDoubleCount()
    {
        var heavyBoss = new EnemyCombatSnapshot(0, "BOSS", "终极Boss", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: new[] { new AttackHitGroup(40, 1) });

        // Case A: Wraith Form (GainsIntangible=2) saves 20 HP player from 40 lethal damage -> 1 HP lost!
        var handWraith = new List<CardSnapshot>
        {
            new("WRAITH_FORM", "幽魂形态", CardCategory.Power, 3, false, 0, false,
                Roles: CardRoles.Block | CardRoles.BuffScaling, GainsIntangible: 2),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
        };
        var snapWraith = new CombatSnapshot(
            "WF_SAVE", 2, 48, 2, 2, PlayerHp: 20, PlayerMaxHp: 70, PlayerBlock: 0, Energy: 3, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { heavyBoss },
            Array.Empty<CardSnapshot>(), handWraith, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        CombatSolutionSummary solW = TurnPlanSolver.Solve(snapWraith);
        Assert.Equal("幽魂形态", solW.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal(1, solW.RecommendedPlans[0].ExpectedHpLost);

        // Case B: Buffer (GainsBuffer=1) saves 20 HP player from 40 lethal damage -> 0 HP lost!
        var handBuf = new List<CardSnapshot>
        {
            new("BUFFER", "缓冲", CardCategory.Power, 2, false, 0, false,
                Roles: CardRoles.Block | CardRoles.BuffScaling, GainsBuffer: 1),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snapBuf = snapWraith with { EncounterId = "BUF_SAVE", Hand = handBuf };
        CombatSolutionSummary solB = TurnPlanSolver.Solve(snapBuf);
        Assert.Contains(solB.RecommendedPlans[0].Steps, s => s.CardTitle == "缓冲");
        Assert.Equal(0, solB.RecommendedPlans[0].ExpectedHpLost);

        // Case C: Long Boss fight (>6 turns), no Artifact, no Orbs -> Biased Cognition returns negative score (replaces fallback, NOT masked!)
        var biasedCard = new CardSnapshot("BIASED_COGNITION", "偏差认知", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling);
        DeckProfile emptyProfile = DeckLookaheadAnalyzer.ScanDeck(snapWraith);
        double? biasedVal = DeckLookaheadAnalyzer.EvaluatePowerDeckSynergy(biasedCard, emptyProfile, snapWraith, estimatedRemainingTurns: 7.0, futureDiscount: 4.0);
        Assert.True(biasedVal.HasValue && biasedVal.Value < 0.0);

        // Case D: Reaper Form scales with AttackCount (not Osty)
        var reaperCard = new CardSnapshot("REAPER_FORM", "死神形态", CardCategory.Power, 3, false, 0, false, CardRoles.BuffScaling);
        var atkHeavyProfile = new DeckProfile(15, AttackCount: 9, SkillCount: 5, PowerCount: 1, 0, 0, 0, 0, 0, 0, OstyOrSummonCount: 0, 0);
        double? reaperVal = DeckLookaheadAnalyzer.EvaluatePowerDeckSynergy(reaperCard, atkHeavyProfile, snapWraith, 5.0, 3.0);
        Assert.True(reaperVal.HasValue && reaperVal.Value > 30.0);
    }

    [Fact]
    public void R2_ShacklingPotionAndBeetleJuice_SaveLethalMultiHit_AndRealSts2IdsTiered()
    {
        // Verify real StS2 ID tiering
        Assert.Equal(PotionTier.S, PotionValueEvaluator.ClassifyTier(new PotionSnapshot("DUPLICATOR", "复制药水", "", true, false)));
        Assert.Equal(PotionTier.S, PotionValueEvaluator.ClassifyTier(new PotionSnapshot("SHACKLING_POTION", "镣铐药水", "", true, false, IsAoE: true, StrengthDown: 7)));
        Assert.Equal(PotionTier.S, PotionValueEvaluator.ClassifyTier(new PotionSnapshot("BEETLE_JUICE", "甲虫汁", "", true, false, DamageReductionPercent: 30)));
        Assert.Equal(PotionTier.A, PotionValueEvaluator.ClassifyTier(new PotionSnapshot("POTION_OF_CAPACITY", "容量药水", "", true, false)));
        Assert.Equal(PotionTier.A, PotionValueEvaluator.ClassifyTier(new PotionSnapshot("FYSH_OIL", "鱼油", "", true, false)));
        Assert.Equal(PotionTier.B, PotionValueEvaluator.ClassifyTier(new PotionSnapshot("EXPLOSIVE_AMPOULE", "爆炸安瓿", "", true, false, IsAoE: true, Damage: 10)));
        Assert.Equal(PotionTier.B, PotionValueEvaluator.ClassifyTier(new PotionSnapshot("VULNERABLE_POTION", "易伤药水", "", true, false, Vulnerable: 3)));

        // Case A: Lethal multi-hit 6x5 = 30 vs 20 HP player -> SHACKLING_POTION (-7 Str AoE saves all 30!) triggers emergency save!
        var multiBoss = new EnemyCombatSnapshot(0, "HEART", "腐化之心", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: new[] { new AttackHitGroup(6, 5) });
        var baseDefMulti = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { multiBoss });
        var shackling = new PotionSnapshot("SHACKLING_POTION", "镣铐药水", "所有敌人失去7点力量。", true, false, IsAoE: true, StrengthDown: 7, Rarity: "Rare");
        var snapShackle = new CombatSnapshot(
            "SHACKLE_SAVE", 2, 50, 2, 2, PlayerHp: 20, PlayerMaxHp: 80, PlayerBlock: 0, Energy: 0, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { multiBoss },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { shackling });
        List<string> shackleTips = PotionValueEvaluator.BuildSuggestions(snapShackle, Array.Empty<TurnPlanOption>(), baseDefMulti, 5.0);
        Assert.Contains(shackleTips, t => t.Contains("镣铐药水") && t.Contains("保命"));

        // Case B: Lethal 30 hit vs 22 HP player -> BEETLE_JUICE (-30% saves 9 -> 21 < 22!) triggers emergency save!
        var bigBoss = new EnemyCombatSnapshot(0, "GIANT", "巨兽", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: new[] { new AttackHitGroup(30, 1) });
        var baseDefBig = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { bigBoss });
        var beetle = new PotionSnapshot("BEETLE_JUICE", "甲虫汁", "目标伤害降低30%。", true, false, DamageReductionPercent: 30, Rarity: "Rare");
        var snapBeetle = snapShackle with { PlayerHp = 22, Enemies = new[] { bigBoss }, Potions = new[] { beetle } };
        List<string> beetleTips = PotionValueEvaluator.BuildSuggestions(snapBeetle, Array.Empty<TurnPlanOption>(), baseDefBig, 5.0);
        Assert.Contains(beetleTips, t => t.Contains("甲虫汁") && t.Contains("保命"));
    }

    [Fact]
    public void R2_ThornsRecoil_AbsorbedByOstyAndBufferBeforePlayerHp()
    {
        var toad = new EnemyCombatSnapshot(
            0, "THORNS_TOAD", "棘刺蟾蜍", Hp: 25, MaxHp: 25, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            AllPowers: new[] { new PowerInfoSnapshot("THORNS_POWER", "荆棘", 4, false, "受击反弹4伤。") });

        var hand = new List<CardSnapshot>
        {
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 8)
        };

        // With OstyHp = 10 and 0 Block/Buffer -> unpowered Thorns is NOT absorbed by Osty (DieForYouPower checks IsPoweredAttack),
        // so the solver refuses to eat 4 recoil on 5 HP and holds (empty plan, 0 HP lost).
        var snapOsty = new CombatSnapshot(
            "THORN_OSTY", 0, 5, 1, 1, PlayerHp: 5, PlayerMaxHp: 60, PlayerBlock: 0, Energy: 1, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { toad },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            OstyHp: 10, OstyMaxHp: 10);
        CombatSolutionSummary solOsty = TurnPlanSolver.Solve(snapOsty);
        Assert.Empty(solOsty.RecommendedPlans[0].Steps);
        Assert.Equal(0, solOsty.RecommendedPlans[0].ExpectedHpLost);

        // With Buffer = 1 and 0 Block/Osty -> 4 thorns recoil consumes Buffer, NOT player HP!
        var snapBuf = snapOsty with { EncounterId = "THORN_BUF", OstyHp = 0, OstyMaxHp = 0, PlayerPowers = new PlayerDefensePowers(Buffer: 1) };
        CombatSolutionSummary solBuf = TurnPlanSolver.Solve(snapBuf);
        Assert.Equal("打击", solBuf.RecommendedPlans[0].Steps[0].CardTitle);
        Assert.Equal(0, solBuf.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void R2_CombatAiSession_RetryUndoAndSlidingWindow_PreserveDescriptionsAndPlayerAlerts()
    {
        var session = new CombatAiSession();
        var shacklePot = new PotionSnapshot("SHACKLING_POTION", "镣铐药水", "所有敌人本回合失去7点力量。", true, false, IsAoE: true, StrengthDown: 7);
        var crabPower = new[] { new PowerInfoSnapshot("CRAB_RAGE_POWER", "蟹怒", 99, false, "队友死亡获得99格挡。") };
        var sandpitPlayerPower = new[] { new PowerInfoSnapshot("SANDPIT_POWER", "流沙坑", 3, true, "倒计时结束造成巨额伤害。") };
        var enemy = new EnemyCombatSnapshot(0, "KING_CRAB", "帝王蟹", 100, 100, 0, AllPowers: crabPower);
        var hand = new[] { new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6) };

        var snapR1 = new CombatSnapshot(
            "CRAB_WIN", 1, 20, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: new[] { shacklePot },
            Relics: new[] { new RelicSnapshot("POCKETWATCH", "怀表", "打<=3牌下轮+3抽。", Counter: 2) },
            AllPlayerPowers: sandpitPlayerPower);

        CombatSolutionSummary sol1 = TurnPlanSolver.Solve(snapR1);

        // 1. First query in R1 (NOT committed yet) -> includes potion desc, power desc, CRAB_RAGE, player SANDPIT, relic threshold
        var (_, userR1First) = session.BuildMessages(snapR1, sol1, currentActionCount: 0);
        Assert.Contains("所有敌人本回合失去7点力量", userR1First);
        Assert.Contains("队友死亡获得99格挡", userR1First);
        Assert.Contains("蟹怒", userR1First);
        Assert.Contains("流沙坑", userR1First);
        Assert.Contains("怀表[本轮2/3]", userR1First);

        // 2. Retry R1 BEFORE commit -> MUST STILL include potion & power descriptions (no dirty state leak!)
        var (_, userR1Retry) = session.BuildMessages(snapR1, sol1, currentActionCount: 0);
        Assert.Contains("所有敌人本回合失去7点力量", userR1Retry);
        Assert.Contains("队友死亡获得99格挡", userR1Retry);

        session.CommitTurn(1, 0, userR1Retry, "R1答复");

        // 3. R2 introduces a new potion ("甲虫汁") & new generated card ("小刀")
        var beetlePot = new PotionSnapshot("BEETLE_JUICE", "甲虫汁", "目标造成伤害降低30%。", true, false, DamageReductionPercent: 30);
        var shiv = new CardSnapshot("SHIV", "小刀", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, DescriptionText: "造成4点伤害。消耗。", BaseDamage: 4);
        var snapR2 = snapR1 with { RoundNumber = 2, TurnNumber = 2, Potions = new[] { shacklePot, beetlePot }, Hand = new[] { hand[0], shiv } };
        var (_, userR2) = session.BuildMessages(snapR2, TurnPlanSolver.Solve(snapR2), currentActionCount: 2);
        Assert.DoesNotContain("所有敌人本回合失去7点力量", userR2); // Already in R1!
        Assert.Contains("目标造成伤害降低30%", userR2);            // Newly seen in R2!
        Assert.Contains("小刀[新]", userR2);
        session.CommitTurn(2, 2, userR2, "R2答复");

        // 4. Undo back to actionCount=1 (rolls back R2) -> re-querying R2 MUST re-include "甲虫汁" desc & "小刀[新]"!
        session.RollbackToActionCount(1);
        var (_, userR2AfterUndo) = session.BuildMessages(snapR2, TurnPlanSolver.Solve(snapR2), currentActionCount: 1);
        Assert.Contains("目标造成伤害降低30%", userR2AfterUndo);
        Assert.Contains("小刀[新]", userR2AfterUndo);
        session.CommitTurn(2, 1, userR2AfterUndo, "R2重答");

        // 5. Advance through R3..R8 (evicting R2 from 6-turn sliding window), then R9 sees "甲虫汁" again -> MUST re-explain it while preserving R1 prefix!
        for (int r = 3; r <= 8; r++)
        {
            var snapMid = snapR1 with { RoundNumber = r, TurnNumber = r, Potions = new[] { shacklePot } };
            var (_, uMid) = session.BuildMessages(snapMid, TurnPlanSolver.Solve(snapMid), currentActionCount: r);
            session.CommitTurn(r, r, uMid, $"R{r}答复");
        }

        var snapR9 = snapR2 with { RoundNumber = 9, TurnNumber = 9 };
        var (msgsR9, userR9) = session.BuildMessages(snapR9, TurnPlanSolver.Solve(snapR9), currentActionCount: 9);
        Assert.Equal(userR1Retry, msgsR9[1].Content);         // Immutable R1 KV-Cache prefix preserved!
        Assert.Contains("目标造成伤害降低30%", userR9);       // R2 was evicted from sliding window -> re-explained!
        Assert.Contains("小刀[新]", userR9);                   // R2 card was evicted -> re-explained!
        Assert.DoesNotContain("所有敌人本回合失去7点力量", userR9); // R1 is still pinned -> NOT duplicated!
    }

    [Fact]
    public void V36_BeckonHandPenalty_CountsUnblockableHpLossAndPlaysBeckonToSaveHp()
    {
        // Reproduces real Soul Fysh screenshot: 17 Block, 0 incoming attack, 2/3 energy, 2x Beckon (-6 HP each if left in hand) + Bludgeon+/Relentless (2 cost, 20 dmg)
        var enemy = new EnemyCombatSnapshot(0, "SOUL_FYSH", "灵魂异鱼", Hp: 161, MaxHp: 211, Block: 0);
        var hand = new List<CardSnapshot>
        {
            new("BECKON", "呼唤", CardCategory.Status, 1, false, 0, false, EndOfTurnSelfHpLoss: 6),
            new("BECKON", "呼唤", CardCategory.Status, 1, false, 0, false, EndOfTurnSelfHpLoss: 6),
            new("UNRELENTING", "无情猛攻+", CardCategory.Attack, 2, false, 0, true, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 20)
        };

        var snap = new CombatSnapshot(
            "SOUL_FYSH", 0, 16, 3, 3, PlayerHp: 83, PlayerMaxHp: 94, PlayerBlock: 17, Energy: 2, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(12, sol.CurrentDefenseIfEndNow.ExactHpLost); // Unblockable 6+6 bypasses 17 Block!
        Assert.Equal(12, sol.CurrentDefenseIfEndNow.HandPenaltyDamage);
        Assert.NotEmpty(sol.RecommendedPlans);
        // Defensive/optimal plan MUST play both Beckons to save 12 HP -> 0 HP lost!
        TurnPlanOption best = sol.RecommendedPlans[0];
        Assert.Equal(0, best.ExpectedHpLost);
        Assert.Equal(2, best.Steps.Count(s => s.CardTitle == "呼唤"));
    }

    [Fact]
    public void V36_NormalityCapsPlaysAt3_AndEnthralledMustPlayFirst()
    {
        var enemy = new EnemyCombatSnapshot(0, "DUMMY", "靶子", Hp: 100, MaxHp: 100, Block: 0);

        // Normality in hand caps total cards played at 3
        var handNorm = new List<CardSnapshot>
        {
            new("NORMALITY", "凡庸", CardCategory.Curse, -1, false, 0, false, Dynamics: CardDynamics.Unplayable, IsPlayable: false, MaxCardsPerTurnWhileInHand: 3),
            new("ANGER", "愤怒", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new("ANGER", "愤怒", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new("ANGER", "愤怒", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new("ANGER", "愤怒", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snapNorm = new CombatSnapshot(
            "NORM", 0, 5, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), handNorm, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary solNorm = TurnPlanSolver.Solve(snapNorm);
        Assert.True(solNorm.RecommendedPlans[0].Steps.Count <= 3);

        // Enthralled MUST be played first before any other card
        var handEnth = new List<CardSnapshot>
        {
            new("ENTHRALLED", "执迷", CardCategory.Curse, 2, false, 0, false, MustPlayFirst: true),
            new("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snapEnth = new CombatSnapshot(
            "ENTH", 0, 5, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), handEnth, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary solEnth = TurnPlanSolver.Solve(snapEnth);
        Assert.Equal("执迷", solEnth.RecommendedPlans[0].Steps[0].CardTitle);
    }

    [Fact]
    public void V36_FreeAttackConsumesOnce_AndDemonFormDoesNotGrantImmediateStrength()
    {
        // Reproduces exact Toadpole screenshot: 3/3 energy, FreeAttackStacks=1, Demon Form(3), Bash(base 2, temp 0), Strike(base 1, temp 0) vs 24 HP Toadpole (Thorns 2, 3x3=9)
        var toadpole = new EnemyCombatSnapshot(0, "TOADPOLE", "蟾蜍蝌蚪", Hp: 24, MaxHp: 24, Block: 0,
            AttackHits: new[] { new AttackHitGroup(3, 3) },
            AllPowers: new[] { new PowerInfoSnapshot("THORNS_POWER", "荆棘", 2, false) });

        var hand = new List<CardSnapshot>
        {
            new("DEMON_FORM", "恶魔形态", CardCategory.Power, 3, false, 0, false,
                Roles: CardRoles.BuffScaling, GainsStrength: 3, PerTurnStrength: 3, IsStartOfTurnPeriodic: true, BaseCost: 3),
            new("BASH", "痛击", CardCategory.Attack, 0, false, 0, false,
                Roles: CardRoles.FrontloadDamage | CardRoles.Vulnerable, RequiresEnemyTarget: true, BaseDamage: 8, AppliesVulnerable: 2, BaseCost: 2),
            new("STRIKE", "打击", CardCategory.Attack, 0, false, 0, false,
                Roles: CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, BaseCost: 1),
            new("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false,
                Roles: CardRoles.Block, EffectiveBlock: 5, BaseCost: 1)
        };

        var snap = new CombatSnapshot(
            "TOADPOLES_WEAK", 0, 4, 2, 2, PlayerHp: 91, PlayerMaxHp: 94, PlayerBlock: 0, Energy: 3, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(FreeAttackStacks: 1), new[] { toadpole },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        // MUST NOT hallucinate a fake 24-damage full lethal with Demon Form -> Bash -> Strike!
        Assert.False(sol.RecommendedPlans[0].IsFullLethal);
        foreach (TurnPlanOption plan in sol.RecommendedPlans)
        {
            // Verify Demon Form(3) + Bash(free) + Strike(base 1) cannot all be played on 3 energy with only 1 FreeAttack!
            bool hasAllThree = plan.Steps.Any(s => s.CardTitle == "恶魔形态") &&
                               plan.Steps.Any(s => s.CardTitle == "痛击") &&
                               plan.Steps.Any(s => s.CardTitle == "打击");
            Assert.False(hasAllThree, "Illegal sequence: only 1 FreeAttack stack exists!");
        }
    }

    [Fact]
    public void V36_WuppyAbsorbsPoweredAttacksBeforePlayerBlock()
    {
        var enemy = new EnemyCombatSnapshot(0, "E", "敌", Hp: 40, MaxHp: 40, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 2) });

        // Wuppy has 15 HP, player has 5 Block:
        // Hit 1 (10): redirected to Wuppy (Wuppy 15 -> 5), Player Block untouched (5)!
        // Hit 2 (10): redirected to Wuppy (Wuppy 5 -> 0, 5 overkill spills into Player Block 5 -> 0!), Player HP lost = 0!
        DefenseOutcome d = CombatDamageCalculator.SimulateEndOfTurnDefense(
            currentBlock: 5,
            playerPowers: new PlayerDefensePowers(),
            enemies: new[] { enemy },
            wuppyHp: 15);

        Assert.Equal(0, d.ExactHpLost);
        Assert.Equal(15, d.WuppyHpAbsorbed);
        Assert.Equal(0, d.Overblock);
    }

    [Fact]
    public void V36_RestSiteAnalyzer_EvaluatesWuppyMendByPetHpNotPlayerFullHp()
    {
        var opts = new List<RestSiteOptionSnapshot>
        {
            new("HEAL", "休息", "回复30%最大生命。", IsEnabled: true),
            new("SMITH", "锻造", "升级一张牌。", IsEnabled: true),
            new("MEND", "回复", "回复瓦皮的生命。", IsEnabled: true)
        };
        var upgradable = new List<CardSnapshot>
        {
            new("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable)
        };
        var lookahead = new MapLookaheadSnapshot("灵魂异鱼", StepsToNearestElite: 2, StepsToNearestRest: 3);

        RestSiteAnalysisSummary res = RestSiteAnalyzer.Analyze(
            opts, upgradable, playerHp: 94, playerMaxHp: 94, actIndex: 0,
            bossSoon: false, petHp: 7, petMaxHp: 60, petName: "瓦皮", mapLookahead: lookahead);

        RestSiteOptionEvaluation mend = res.RankedOptions.First(o => o.OptionId == "MEND");
        RestSiteOptionEvaluation heal = res.RankedOptions.First(o => o.OptionId == "HEAL");
        Assert.Equal(32, heal.Score); // Full HP player shouldn't rest
        Assert.True(mend.Score >= 75, $"Expected MEND for 7/60 Wuppy to score >= 75, got {mend.Score}");
        Assert.Contains("7/60", mend.OneLineReason);
    }

    [Fact]
    public void V36_RouteAnalyzer_ReconstructsBalancedPathForMapHoverHighlight()
    {
        var nodes = new List<MapNodeSnapshot>
        {
            new(1, 0, RouteNodeKind.Monster, new[] { (1, 1), (2, 1) }),
            new(1, 1, RouteNodeKind.Elite, new[] { (1, 2) }),
            new(2, 1, RouteNodeKind.Unknown, new[] { (2, 2) }),
            new(1, 2, RouteNodeKind.RestSite, Array.Empty<(int, int)>()),
            new(2, 2, RouteNodeKind.Monster, Array.Empty<(int, int)>())
        };

        RouteAnalysisSummary summary = RouteAnalyzer.Analyze(
            nodes, new[] { (1, 0) }, actIndex: 0, currentRow: -1, playerHp: 75, playerMaxHp: 80, gold: 100);

        Assert.Single(summary.Branches);
        var path = summary.Branches[0].SafeBalancedPath;
        Assert.Equal(3, path.Count);
        Assert.Equal((1, 0), path[0]);
        Assert.Equal((1, 1), path[1]); // High HP picks Elite over Unknown
        Assert.Equal((1, 2), path[2]); // Then RestSite
    }

    [Fact]
    public void Bench_ShopAnalyzer_PrioritizesCurseRemovalAndSkipsJunkCards()
    {
        var deck = new List<CardSnapshot>
        {
            new("REGRET", "懊悔", CardCategory.Curse, -2, false, 0, false, CardRoles.None),
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6),
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6),
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6),
            new("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable, BaseDamage: 8)
        };

        var items = new List<ShopItemCandidate>
        {
            new(0, ShopItemKind.CardRemoval, "CARD_REMOVAL", "删牌服务", Cost: 75, IsAffordable: true),
            new(1, ShopItemKind.Relic, "BAG_OF_PREP", "准备背包", Cost: 150, IsAffordable: true),
            new(2, ShopItemKind.Relic, "FAKE_ANCHOR", "假锚", Cost: 50, IsAffordable: true)
        };

        ShopPurchaseDecision? pick = ShopAnalyzer.PickNextPurchase(
            items, deck, gold: 200, actIndex: 0, playerHp: 70, playerMaxHp: 80, currentPotionCount: 0, maxPotionSlots: 3);

        Assert.NotNull(pick);
        Assert.Equal(ShopItemKind.CardRemoval, pick!.Kind);
        Assert.Equal(0, pick.Index);
        Assert.True(ShopAnalyzer.ScoreCardForRemoval(deck[0]) > ShopAnalyzer.ScoreCardForRemoval(deck[1]));
    }

    [Fact]
    public void Bench_ShopAnalyzer_SkipsFakeRelicAndOverpricedLowSynergyItems()
    {
        var deck = new List<CardSnapshot>
        {
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6),
            new("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
        };

        var items = new List<ShopItemCandidate>
        {
            new(0, ShopItemKind.Relic, "FAKE_ORICHALCUM", "假山铜", Cost: 50, IsAffordable: true)
        };

        ShopPurchaseDecision? pick = ShopAnalyzer.PickNextPurchase(
            items, deck, gold: 200, actIndex: 0, playerHp: 75, playerMaxHp: 80, currentPotionCount: 0, maxPotionSlots: 3);

        Assert.Null(pick);
    }

    [Fact]
    public void V37_DraftSynergyRanker_RejectsHavocAndFightMeTrapSpiral()
    {
        var deck = Enumerable.Range(0, 5)
            .Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .Concat(Enumerable.Range(0, 4).Select(_ => new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)))
            .Append(new CardSnapshot("TRUE_GRIT", "坚毅", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 7, ExhaustsSelectedHandCards: 1))
            .ToList();

        var hav = new CardSnapshot("HAVOC", "破灭", CardCategory.Skill, 1, false, 0, false, CardRoles.None, CardDynamics.Exhaust, RandomAutoPlayTopDeckAndExhaust: true);
        var fightMe = new CardSnapshot("FIGHT_ME", "来打我啊", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.BuffScaling, BaseDamage: 5, Hits: 2, GainsStrength: 3, EnemyStrengthGain: 1);
        var ritual = new CardSnapshot("FORGOTTEN_RITUAL", "遗忘仪式", CardCategory.Skill, 1, false, 0, false, CardRoles.EnergyOrStars, GainsEnergy: 3, RequiresExhaustThisTurnForEnergy: true);

        DraftRecommendationSummary res = DraftSynergyRanker.EvaluateAll(
            deck, new[] { hav, fightMe, ritual }, actIndex: 0, playerHp: 75, playerMaxHp: 80, postCombatHeal: 6);

        Assert.True(res.RankedOptions[0].IsSkip, $"Expected SKIP to beat Havoc/FightMe/ForgottenRitual traps, got {res.RankedOptions[0].CardId} ({res.RankedOptions[0].Score})");
    }

    [Fact]
    public void V37_TurnPlanSolver_SequencesExhaustBeforeForgottenRitualAndReadsActiveFeelNoPain()
    {
        var enemy = new EnemyCombatSnapshot(0, "BOSS", "测试Boss", Hp: 120, MaxHp: 120, Block: 0,
            AttackHits: new[] { new AttackHitGroup(18, 1) });

        var exhaustSkill = new CardSnapshot("TREMBLE", "战栗", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Vulnerable, CardDynamics.Exhaust, RequiresEnemyTarget: true, AppliesVulnerable: 3);
        var ritual = new CardSnapshot("FORGOTTEN_RITUAL", "遗忘仪式", CardCategory.Skill, 1, false, 0, false,
            CardRoles.EnergyOrStars, GainsEnergy: 3, RequiresExhaustThisTurnForEnergy: true, ConditionAlreadyMet: false);
        var heavyHit = new CardSnapshot("BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);

        // Energy = 2: only way to afford 3-cost Bludgeon is Tremble (1E, exhausts!) -> Forgotten Ritual (1E -> +3E!) -> Bludgeon (3E)!
        // Plus active Feel No Pain (4) should grant +4 Block when Tremble exhausts!
        var snap = new CombatSnapshot(
            EncounterId: "TEST", ActIndex: 1, Floor: 25, RoundNumber: 2, TurnNumber: 2,
            PlayerHp: 60, PlayerMaxHp: 80, PlayerBlock: 0, Energy: 2, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            PlayerPowers: new PlayerDefensePowers(),
            Enemies: new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { ritual, heavyHit, exhaustSkill },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            AllPlayerPowers: new[] { new PowerInfoSnapshot("FEEL_NO_PAIN_POWER", "无痛", 4, false) });

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        TurnPlanOption top = sol.RecommendedPlans.First();

        Assert.Equal(3, top.Steps.Count);
        Assert.Equal("TREMBLE", top.Steps[0].CardId);
        Assert.Equal("FORGOTTEN_RITUAL", top.Steps[1].CardId);
        Assert.Equal("BLUDGEON", top.Steps[2].CardId);
        Assert.Equal(14, top.ExpectedHpLost); // 18 incoming - 4 Feel No Pain block = 14
    }

    [Fact]
    public void V37_ShopAnalyzer_RejectsChemicalXWithoutXCostCardsAndBuysWithWhirlwind()
    {
        var noXDeck = new List<CardSnapshot>
        {
            new("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6)
        };
        var chemX = new List<ShopItemCandidate>
        {
            new(0, ShopItemKind.Relic, "CHEMICAL_X", "化学物X", Cost: 180, IsAffordable: true, DescriptionText: "所有耗能为X的牌效果+2。")
        };

        Assert.Null(ShopAnalyzer.PickNextPurchase(chemX, noXDeck, gold: 250, actIndex: 1, playerHp: 70, playerMaxHp: 80, currentPotionCount: 0, maxPotionSlots: 3));

        var withWhirlwind = new List<CardSnapshot>(noXDeck)
        {
            new("WHIRLWIND", "旋风斩", CardCategory.Attack, -1, CostsX: true, 0, false, CardRoles.FrontloadDamage | CardRoles.AoE, BaseDamage: 8)
        };
        Assert.NotNull(ShopAnalyzer.PickNextPurchase(chemX, withWhirlwind, gold: 250, actIndex: 1, playerHp: 70, playerMaxHp: 80, currentPotionCount: 0, maxPotionSlots: 3));
    }

    [Fact]
    public void V37_RouteAnalyzer_DodgesEarlyEliteWithUnpreparedStarterDeck()
    {
        var starterDeck = Enumerable.Range(0, 5)
            .Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .Concat(Enumerable.Range(0, 4).Select(_ => new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)))
            .Append(new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable, BaseDamage: 8, AppliesVulnerable: 2))
            .ToList();

        var nodes = new List<MapNodeSnapshot>
        {
            new(1, 0, RouteNodeKind.Elite, Array.Empty<(int, int)>()),
            new(2, 0, RouteNodeKind.Monster, Array.Empty<(int, int)>())
        };

        RouteAnalysisSummary summary = RouteAnalyzer.Analyze(
            nodes, new[] { (1, 0), (2, 0) }, actIndex: 0, currentRow: -1,
            playerHp: 80, playerMaxHp: 80, gold: 99, currentDeck: starterDeck, relicCount: 1);

        Assert.Equal(RouteNodeKind.Monster, summary.Branches[0].NextKind);
    }

    [Fact]
    public void V38_HardToKillPower_CapsPerHitDamageAndPreventsFalseLethal()
    {
        var exo = new EnemyCombatSnapshot(
            0, "EXOSKELETON", "外骨骼虫", Hp: 22, MaxHp: 25, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) },
            HardToKillCap: 9);

        var hand = new List<CardSnapshot>
        {
            new("UNRELENTING", "无情猛攻+", CardCategory.Attack, 2, false, 0, true,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 22)
        };

        var snap = new CombatSnapshot(
            "EXOSKELETONS_NORMAL", 1, 20, 1, 1, 89, 94, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { exo },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        Assert.False(sol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(9, sol.RecommendedPlans[0].TotalDamageDealt);
    }

    [Fact]
    public void V38_HeadbuttChineseText_NotMisclassifiedAsDraw()
    {
        ParsedTextSemantics sem = CardTextSemanticParser.Parse("造成9点伤害。将你弃牌堆中的一张牌放到抽牌堆顶部。");
        Assert.Equal(0, sem.EstimatedDraw);
        Assert.False(sem.ExtraRoles.HasFlag(CardRoles.Draw));
    }

    [Fact]
    public void V38_SecondWind_MarksExhaustedNonAttacks_NeverPlaysCrimsonMantleAfter()
    {
        var enemy = new EnemyCombatSnapshot(0, "CULTIST", "邪教徒", Hp: 130, MaxHp: 162, Block: 0,
            AttackHits: new[] { new AttackHitGroup(14, 1) });

        var bloodWall = new CardSnapshot("BLOOD_WALL", "血墙", CardCategory.Skill, 2, false, 0, false,
            CardRoles.Block, EffectiveBlock: 16);
        var secondWind = new CardSnapshot("SECOND_WIND", "重振精神", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5, ExhaustsNonAttackHandCards: true);
        var boomerang = new CardSnapshot("SWORD_BOOMERANG", "飞剑回旋镖", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 3, Hits: 3);
        var crimsonMantle = new CardSnapshot("CRIMSON_MANTLE", "绯红披风+", CardCategory.Power, 1, false, 0, true,
            CardRoles.Block | CardRoles.BuffScaling, PerTurnBlock: 8, PerTurnSelfHpLoss: 1);

        var snap = new CombatSnapshot(
            "TEST_SW", 1, 24, 2, 2, 110, 110, 7, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(),
            new[] { bloodWall, secondWind, boomerang, crimsonMantle },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        foreach (TurnPlanOption plan in sol.RecommendedPlans)
        {
            int swIdx = plan.Steps.ToList().FindIndex(s => s.CardId == "SECOND_WIND");
            int cmIdx = plan.Steps.ToList().FindIndex(s => s.CardId == "CRIMSON_MANTLE");
            if (swIdx >= 0 && cmIdx >= 0)
            {
                Assert.True(cmIdx < swIdx, $"Impossible sequence: SECOND_WIND exhausted CRIMSON_MANTLE before it could be played! Steps: {string.Join(" -> ", plan.Steps.Select(s => s.CardTitle))}");
            }
        }
    }

    [Fact]
    public void V38_BattleTrance_PrioritizedOverDrumOfBattle_AndBlocksSubsequentDraw()
    {
        var enemy = new EnemyCombatSnapshot(0, "BOWLBUG", "盛碗虫", Hp: 60, MaxHp: 60, Block: 0,
            AttackHits: new[] { new AttackHitGroup(15, 1) });

        var drum = new CardSnapshot("DRUM_OF_BATTLE", "战鼓", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Draw, CardDynamics.Exhaust, DrawAmount: 2);
        var battleTrance = new CardSnapshot("BATTLE_TRANCE", "战斗专注", CardCategory.Skill, 0, false, 0, false,
            CardRoles.Draw, DrawAmount: 3, AppliesNoDraw: true);
        var shrug = new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block | CardRoles.Draw, EffectiveBlock: 8, DrawAmount: 1);
        var bash = new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.Vulnerable, RequiresEnemyTarget: true, BaseDamage: 8, AppliesVulnerable: 2);

        var snap = new CombatSnapshot(
            "BOWLBUGS", 0, 5, 1, 1, 98, 98, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Enumerable.Range(0, 10).Select(_ => new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6)).ToList(),
            Hand: new[] { drum, battleTrance, shrug, bash },
            DiscardPile: Array.Empty<CardSnapshot>(), ExhaustPile: Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        TurnPlanOption top = sol.RecommendedPlans[0];
        Assert.Equal("BATTLE_TRANCE", top.Steps[0].CardId);
    }

    [Fact]
    public void V38_LiquidBronze_MustUseVsEntomancerMultiHit_HoldsVsSingleHitWeak()
    {
        var liquidBronze = new PotionSnapshot("LIQUID_BRONZE", "荆棘药水", "获得3点荆棘。", true, false, Thorns: 3, Rarity: "Uncommon");

        var entomancer = new EnemyCombatSnapshot(0, "ENTOMANCER", "蜂群术士", Hp: 145, MaxHp: 145, Block: 0,
            AttackHits: new[] { new AttackHitGroup(3, 7) });
        var baseDefEnto = CombatDamageCalculator.SimulateEndOfTurnDefense(10, new PlayerDefensePowers(), new[] { entomancer });
        var snapEnto = new CombatSnapshot(
            "ENTOMANCER_ELITE", 1, 31, 1, 1, 95, 106, 10, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { entomancer },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: new[] { liquidBronze });
        IReadOnlyList<PotionDecision> entoEval = PotionValueEvaluator.EvaluateAll(snapEnto, Array.Empty<TurnPlanOption>(), baseDefEnto, 5.0);
        Assert.True(entoEval[0].ShouldUse, $"Expected Liquid Bronze to be used vs Entomancer 3x7, got EV={entoEval[0].EstimatedHpSavedEv} < {entoEval[0].Threshold}");
        Assert.Contains("反伤", entoEval[0].Reason);

        var weakMob = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 30, MaxHp: 30, Block: 0,
            AttackHits: new[] { new AttackHitGroup(6, 1) });
        var baseDefWeak = CombatDamageCalculator.SimulateEndOfTurnDefense(5, new PlayerDefensePowers(), new[] { weakMob });
        var snapWeak = snapEnto with { EncounterId = "SLIMES_WEAK", RoomTypeTag = "Monster", Enemies = new[] { weakMob } };
        IReadOnlyList<PotionDecision> weakEval = PotionValueEvaluator.EvaluateAll(snapWeak, Array.Empty<TurnPlanOption>(), baseDefWeak, 2.0);
        Assert.False(weakEval[0].ShouldUse, $"Expected Liquid Bronze to be held vs single-hit weak mob, got EV={weakEval[0].EstimatedHpSavedEv} >= {weakEval[0].Threshold}");
    }

    [Fact]
    public void V38_BattlewornDummy_GradesByThreeTurnDps_NotBlindRelic()
    {
        var opts = new List<EventOptionSnapshot>
        {
            new(0, "第1档", "与一个75点生命值的假人战斗。随机获取1瓶药水。", false, false),
            new(1, "第2档", "与一个150点生命值的假人战斗。随机升级2张牌。", false, false),
            new(2, "第3档", "与一个300点生命值的假人战斗。获取一件随机遗物。", false, false)
        };

        // Low-DPS defensive deck: cannot hit 300 in 3 turns -> should NOT pick Tier 3!
        var lowDpsDeck = Enumerable.Range(0, 10)
            .Select(_ => new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5))
            .Concat(Enumerable.Range(0, 5).Select(_ => new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6)))
            .ToList();
        EventAnalysisSummary lowRes = EventAnalyzer.Analyze("战痕累累的训练假人", opts, 110, 110, 200, lowDpsDeck.Count, 2, lowDpsDeck);
        Assert.NotEqual("第3档", lowRes.RankedOptions[0].Title);
        Assert.Contains("0战损", lowRes.RankedOptions[0].OneLineReason);

        // High-DPS burst deck: easily clears 300 in 3 turns -> picks Tier 3 (Relic)!
        var highDpsDeck = Enumerable.Range(0, 6)
            .Select(_ => new CardSnapshot("BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, true, CardRoles.FrontloadDamage, BaseDamage: 42))
            .Concat(Enumerable.Range(0, 3).Select(_ => new CardSnapshot("OFFERING", "祭品", CardCategory.Skill, 0, false, 0, false, CardRoles.EnergyOrStars | CardRoles.Draw, GainsEnergy: 2, DrawAmount: 3)))
            .Concat(new[] { new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, true, CardRoles.FrontloadDamage | CardRoles.Vulnerable, BaseDamage: 10, AppliesVulnerable: 3) })
            .ToList();
        EventAnalysisSummary highRes = EventAnalyzer.Analyze("战痕累累的训练假人", opts, 110, 110, 200, highDpsDeck.Count, 2, highDpsDeck);
        Assert.Equal("第3档", highRes.RankedOptions[0].Title);
        Assert.Equal("稳过·0战损", highRes.RankedOptions[0].RiskTag);
    }

    [Fact]
    public void V38_CrossClassGating_RejectsDeadMechanics_RewardsShivDarkEmbrace_AndConservativeKaleidoscope()
    {
        // Kaleidoscope rated conservatively (54) instead of generic relic default (72+)
        int kaleidoScore = RelicEvaluator.ScoreRelic("KALEIDOSCOPE", "万花筒", "获得2次跨职业选牌。", Array.Empty<CardSnapshot>(), 0, 80, 80);
        Assert.Equal(54, kaleidoScore);

        // Ironclad deck with no Melody/Osty rejects KI_REST & RIGHT_HAND_HAND
        var icDeck = Enumerable.Range(0, 5)
            .Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .Concat(Enumerable.Range(0, 4).Select(_ => new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)))
            .ToList();
        var kiRest = new CardSnapshot("KI_REST", "韵律休止", CardCategory.Skill, 1, false, 0, false, CardRoles.None, IsOffClass: true, RequiresMelody: true);
        var rightHand = new CardSnapshot("RIGHT_HAND_HAND", "右手之手", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 4, IsOffClass: true, RequiresOsty: true);
        DraftRecommendationSummary icEval = DraftSynergyRanker.EvaluateAll(icDeck, new[] { kiRest, rightHand }, 0, 80, 80);
        Assert.True(icEval.RankedOptions[0].IsSkip, $"Expected SKIP over dead cross-class cards, got {icEval.RankedOptions[0].CardId} ({icEval.RankedOptions[0].Score})");

        // Silent Shiv deck rates off-class DARK_EMBRACE very highly (cross-class breakout combo!)
        var shivDeck = new List<CardSnapshot>
        {
            new("BLADE_DANCE", "刀刃之舞", CardCategory.Skill, 1, false, 0, false, CardRoles.FrontloadDamage, DescriptionText: "将3张小刀加入手牌。"),
            new("CLOAK_AND_DAGGER", "斗篷与匕首", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, DescriptionText: "获得6格挡，加入1张小刀。"),
            new("DEFEND_SILENT", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
        };
        var darkEmbrace = new CardSnapshot("DARK_EMBRACE", "黑暗之拥", CardCategory.Power, 2, false, 0, false, CardRoles.ExhaustSynergy, TriggerOnExhaustDraw: true, IsOffClass: true);
        DraftRecommendationSummary shivEval = DraftSynergyRanker.EvaluateAll(shivDeck, new[] { darkEmbrace }, 0, 70, 70);
        Assert.Equal("DARK_EMBRACE", shivEval.RankedOptions[0].CardId);
        Assert.True(shivEval.RankedOptions[0].Score >= 70, $"Expected DARK_EMBRACE in Shiv deck >= 70, got {shivEval.RankedOptions[0].Score}");
    }

    [Fact]
    public void V39_IroncladDraftCalibration_BloodlettingFightMeThrashPrimalHowlPillageCrimsonPommelWhirlwind()
    {
        var baseAct1 = Enumerable.Range(0, 5)
            .Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .Concat(Enumerable.Range(0, 4).Select(_ => new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)))
            .Append(new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable, BaseDamage: 8, AppliesVulnerable: 2))
            .ToList();

        // 1. Bloodletting 1st copy scores well above SKIP in Act 1 healthy HP
        var bloodletting = new CardSnapshot("BLOODLETTING", "放血", CardCategory.Skill, 0, false, 0, false, CardRoles.EnergyOrStars, GainsEnergy: 2, SelfHpLoss: 3, Rarity: "Uncommon");
        DraftRecommendationSummary blRes = DraftSynergyRanker.EvaluateAll(baseAct1, new[] { bloodletting }, 0, 80, 80);
        Assert.Equal("BLOODLETTING", blRes.RankedOptions[0].CardId);

        // 2. Fight Me scores strongly positively with Sword Boomerang (multi-hit)
        var boomerangDeck = new List<CardSnapshot>(baseAct1)
        {
            new("SWORD_BOOMERANG", "飞剑回旋镖", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 3, Hits: 3)
        };
        var fightMe = new CardSnapshot("FIGHT_ME", "与我一战！", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.BuffScaling, BaseDamage: 5, Hits: 2, GainsStrength: 3, EnemyStrengthGain: 1);
        DraftRecommendationSummary fmRes = DraftSynergyRanker.EvaluateAll(boomerangDeck, new[] { fightMe }, 0, 80, 80);
        Assert.Equal("FIGHT_ME", fmRes.RankedOptions[0].CardId);
        Assert.True(fmRes.RankedOptions[0].Score >= 60, $"Expected FIGHT_ME with multi-hit >= 60, got {fmRes.RankedOptions[0].Score}");

        // 3. Thrash and Primal Force (with Starter Strikes) beat Aggression in Act 1 Boss reward
        var thrash = new CardSnapshot("THRASH", "痛殴", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 4, Hits: 2, Rarity: "Rare");
        var primal = new CardSnapshot("PRIMAL_FORCE", "原始力量", CardCategory.Skill, 0, false, 0, false, CardRoles.None, Rarity: "Rare");
        var aggression = new CardSnapshot("AGGRESSION", "好勇斗狠", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, Rarity: "Rare");
        DraftRecommendationSummary bossRes = DraftSynergyRanker.EvaluateAll(baseAct1, new[] { thrash, primal, aggression }, 0, 79, 80);
        int thrashScore = bossRes.RankedOptions.First(o => o.CardId == "THRASH").Score;
        int primalScore = bossRes.RankedOptions.First(o => o.CardId == "PRIMAL_FORCE").Score;
        int aggScore = bossRes.RankedOptions.First(o => o.CardId == "AGGRESSION").Score;
        Assert.True(thrashScore > aggScore, $"Expected THRASH ({thrashScore}) > AGGRESSION ({aggScore})");
        Assert.True(primalScore > aggScore, $"Expected PRIMAL_FORCE ({primalScore}) > AGGRESSION ({aggScore})");

        // 4. Howl From Beyond skipped without attack-exhaust enablers, picked WITH True Grit
        var howl = new CardSnapshot("HOWL_FROM_BEYOND", "彼岸咆哮", CardCategory.Attack, 3, false, 0, false, CardRoles.FrontloadDamage | CardRoles.AoE, BaseDamage: 18);
        var noExhaustAct2 = DraftSynergyRanker.EvaluateAll(baseAct1, new[] { howl }, 1, 80, 80);
        Assert.True(noExhaustAct2.RankedOptions[0].IsSkip, $"Expected SKIP over HOWL without attack exhaust, got {noExhaustAct2.RankedOptions[0].Score}");
        var withTrueGrit = new List<CardSnapshot>(baseAct1)
        {
            new("TRUE_GRIT", "坚毅", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 7, ExhaustsSelectedHandCards: 1)
        };
        var withExhaustAct2 = DraftSynergyRanker.EvaluateAll(withTrueGrit, new[] { howl }, 1, 80, 80);
        Assert.Equal("HOWL_FROM_BEYOND", withExhaustAct2.RankedOptions[0].CardId);

        // 5. Pillage drops below SKIP in low-attack-density Act 3 deck, scores well in high-attack-density deck
        var skillHeavyAct3 = Enumerable.Range(0, 14)
            .Select(_ => new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false, CardRoles.Block | CardRoles.Draw, EffectiveBlock: 8, DrawAmount: 1))
            .Concat(Enumerable.Range(0, 4).Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6)))
            .ToList();
        var pillage = new CardSnapshot("PILLAGE", "劫掠", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6);
        Assert.True(DraftSynergyRanker.EvaluateAll(skillHeavyAct3, new[] { pillage }, 2, 80, 80).RankedOptions[0].IsSkip);

        var attackHeavyAct1 = Enumerable.Range(0, 8)
            .Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .Concat(Enumerable.Range(0, 3).Select(_ => new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)))
            .ToList();
        Assert.Equal("PILLAGE", DraftSynergyRanker.EvaluateAll(attackHeavyAct1, new[] { pillage }, 0, 80, 80).RankedOptions[0].CardId);

        // 6. Crimson Mantle scores >= 75, and even higher with Rupture!
        var crimson = new CardSnapshot("CRIMSON_MANTLE", "绯红披风", CardCategory.Power, 1, false, 0, false,
            CardRoles.Block | CardRoles.BuffScaling, PerTurnBlock: 7, PerTurnSelfHpLoss: 1, IsStartOfTurnPeriodic: true);
        int cmBase = DraftSynergyRanker.EvaluateAll(baseAct1, new[] { crimson }, 2, 76, 80, postCombatHeal: 6).RankedOptions.First(o => o.CardId == "CRIMSON_MANTLE").Score;
        Assert.True(cmBase >= 75, $"Expected CRIMSON_MANTLE >= 75, got {cmBase}");
        var ruptureDeck = new List<CardSnapshot>(baseAct1)
        {
            new("RUPTURE", "撕裂", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling)
        };
        int cmRup = DraftSynergyRanker.EvaluateAll(ruptureDeck, new[] { crimson }, 2, 76, 80, postCombatHeal: 6).RankedOptions.First(o => o.CardId == "CRIMSON_MANTLE").Score;
        Assert.True(cmRup >= cmBase, $"Expected CRIMSON_MANTLE with Rupture ({cmRup}) >= base ({cmBase})");

        // 7. Unupgraded 3rd Pommel Strike in Act 3 is skipped; upgraded 1st copy scores high
        var pommelDeck = new List<CardSnapshot>(baseAct1)
        {
            new("POMMEL_STRIKE", "剑柄打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Draw, BaseDamage: 9, DrawAmount: 1),
            new("POMMEL_STRIKE", "剑柄打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Draw, BaseDamage: 9, DrawAmount: 1)
        };
        var pommelUnup = new CardSnapshot("POMMEL_STRIKE", "剑柄打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Draw, BaseDamage: 9, DrawAmount: 1);
        Assert.True(DraftSynergyRanker.EvaluateAll(pommelDeck, new[] { pommelUnup }, 2, 76, 80).RankedOptions[0].IsSkip);

        var pommelUp = new CardSnapshot("POMMEL_STRIKE", "剑柄打击+", CardCategory.Attack, 1, false, 0, true, CardRoles.FrontloadDamage | CardRoles.Draw, BaseDamage: 10, DrawAmount: 2);
        Assert.Equal("POMMEL_STRIKE", DraftSynergyRanker.EvaluateAll(baseAct1, new[] { pommelUp }, 0, 80, 80).RankedOptions[0].CardId);

        // 8. Whirlwind without Strength/Energy is modest
        var whirlwind = new CardSnapshot("WHIRLWIND", "旋风斩", CardCategory.Attack, -1, true, 0, false, CardRoles.FrontloadDamage | CardRoles.AoE, BaseDamage: 5);
        int wwScore = DraftSynergyRanker.EvaluateAll(baseAct1, new[] { whirlwind }, 2, 80, 80).RankedOptions.First(o => o.CardId == "WHIRLWIND").Score;
        Assert.True(wwScore < 60, $"Expected unboosted Act 3 WHIRLWIND < 60, got {wwScore}");
    }

    [Fact]
    public void V39_RelicTrader_EvaluatesNetRelicPairDifference_NeverTiesAt50()
    {
        var opts = new List<EventOptionSnapshot>
        {
            new(0, "拿上面那件", "", false, false,
                RelicId: "PRESERVED_INSECT", RawRelicDescription: "精英战敌人生命-25%", RelicTitle: "防腐昆虫",
                LostRelicId: "CHEMICAL_X", LostRelicTitle: "化学物X", LostRelicDescription: "X费牌效果+2"),
            new(1, "拿中间这件", "", false, false,
                RelicId: "CHEMICAL_X", RawRelicDescription: "X费牌效果+2", RelicTitle: "化学物X",
                LostRelicId: "DEAD_BRANCH", LostRelicTitle: "枯木树枝", LostRelicDescription: "消耗牌随机加入手牌"),
            new(2, "拿下面那件", "", false, false,
                RelicId: "PEN_NIB", RawRelicDescription: "每第10张攻击牌双倍伤害", RelicTitle: "钢笔尖",
                LostRelicId: "VAJRA", LostRelicTitle: "金刚杵", LostRelicDescription: "战斗开始获得1力量")
        };

        // Deck has NO X-cost cards -> trading Chemical X (18) for Preserved Insect (90) is HUGE net gain!
        var res = EventAnalyzer.Analyze("遗物交换商", opts, 80, 80, 200, 15, 1, Array.Empty<CardSnapshot>());
        Assert.Equal(0, res.RankedOptions[0].OptionIndex);
        Assert.True(res.RankedOptions[0].Score > res.RankedOptions[1].Score + 40);
        Assert.Contains("净赚", res.RankedOptions[0].OneLineReason);
        Assert.Contains("净亏", res.RankedOptions[2].OneLineReason);
    }

    [Fact]
    public void V40_PotionEvaluator_ModelsFortifierVulnerableCardGenChaosDuplicatorAndMemories()
    {
        var elite = new EnemyCombatSnapshot(0, "KNIGHT", "机甲骑士", Hp: 180, MaxHp: 180, Block: 0,
            AttackHits: new[] { new AttackHitGroup(28, 1) });
        var baseDefNoBlk = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { elite });
        var baseDefWithBlk = CombatDamageCalculator.SimulateEndOfTurnDefense(10, new PlayerDefensePowers(), new[] { elite });

        // 1. Fortifier: held at 0 block, drunk at 10 block vs 28 incoming (+20 block saves 18 HP)
        var fortifier = new PotionSnapshot("FORTIFIER", "固化药水", "当前格挡变为3倍。", true, false, Rarity: "Uncommon");
        var snapFort0 = new CombatSnapshot("ELITE", 1, 25, 1, 1, 60, 80, PlayerBlock: 0, Energy: 3, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { elite }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: new[] { fortifier });
        Assert.False(PotionValueEvaluator.EvaluateAll(snapFort0, Array.Empty<TurnPlanOption>(), baseDefNoBlk, 5.0)[0].ShouldUse);

        var snapFort10 = snapFort0 with { PlayerBlock = 10 };
        var fortRes = PotionValueEvaluator.EvaluateAll(snapFort10, Array.Empty<TurnPlanOption>(), baseDefWithBlk, 5.0)[0];
        Assert.True(fortRes.ShouldUse, $"Expected FORTIFIER at 10 blk to trigger, got EV={fortRes.EstimatedHpSavedEv} < {fortRes.Threshold}");

        // 2. Vulnerable Potion: drunk Turn 1 vs Elite without Vulnerable
        var vulnPot = new PotionSnapshot("VULNERABLE_POTION", "易伤药水", "给予3层易伤。", true, false, Vulnerable: 3, Rarity: "Common");
        var snapVuln = snapFort0 with { Potions = new[] { vulnPot } };
        Assert.True(PotionValueEvaluator.EvaluateAll(snapVuln, Array.Empty<TurnPlanOption>(), baseDefNoBlk, 5.0)[0].ShouldUse);

        // 3. Card-gen potions (Attack / Skill / Power / Colorless) trigger in Elite/Boss
        foreach (string pid in new[] { "ATTACK_POTION", "SKILL_POTION", "POWER_POTION", "COLORLESS_POTION" })
        {
            var genPot = new PotionSnapshot(pid, pid, "选1张本回合0费。", true, false, Rarity: "Common");
            var genSnap = snapFort0 with { Potions = new[] { genPot } };
            var d = PotionValueEvaluator.EvaluateAll(genSnap, Array.Empty<TurnPlanOption>(), baseDefNoBlk, 5.0)[0];
            Assert.True(d.ShouldUse, $"Expected {pid} to be used in Elite, got EV={d.EstimatedHpSavedEv} < {d.Threshold}");
        }

        // 4. Distilled Chaos, Duplicator (with Power in hand), and Liquid Memories (with Discard)
        var powerCard = new CardSnapshot("DEMON_FORM", "恶魔形态", CardCategory.Power, 3, false, 0, false, CardRoles.BuffScaling, IsPlayable: true);
        var drawCards = Enumerable.Range(0, 5)
            .Select(_ => new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .ToList();
        var richSnap = snapFort0 with
        {
            DrawPile = drawCards,
            Hand = new[] { powerCard },
            DiscardPile = new[] { powerCard },
            Potions = new[]
            {
                new PotionSnapshot("DISTILLED_CHAOS", "精炼混沌", "打出牌库顶3张。", true, false, Rarity: "Rare"),
                new PotionSnapshot("DUPLICATOR", "复制药水", "下张牌打两次。", true, false, Rarity: "Uncommon"),
                new PotionSnapshot("LIQUID_MEMORIES", "液态记忆", "捞弃牌堆1张0费。", true, false, Rarity: "Rare")
            }
        };
        var richEval = PotionValueEvaluator.EvaluateAll(richSnap, Array.Empty<TurnPlanOption>(), baseDefNoBlk, 5.0);
        Assert.All(richEval, d => Assert.True(d.ShouldUse, $"Expected {d.Potion.Id} to trigger in Elite, got EV={d.EstimatedHpSavedEv} < {d.Threshold}"));

        // 5. Reactive defensive potions (e.g. Shackling) MUST NOT be dumped on Turn 1 of Act 3 Boss at 0 incoming!
        var nonAttackingBoss = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 400, MaxHp: 400, Block: 0, AttackHits: Array.Empty<AttackHitGroup>());
        var baseDefZero = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { nonAttackingBoss });
        var shackling = new PotionSnapshot("SHACKLING_POTION", "镣铐药水", "所有敌人本回合失去7点力量。", true, false, IsAoE: true, StrengthDown: 7, Rarity: "Rare");
        var bossTurn1 = snapFort0 with { ActIndex = 2, RoomTypeTag = "Boss", RoundNumber = 1, Enemies = new[] { nonAttackingBoss }, Potions = new[] { shackling } };
        Assert.False(PotionValueEvaluator.EvaluateAll(bossTurn1, Array.Empty<TurnPlanOption>(), baseDefZero, 6.0)[0].ShouldUse);

        // 6. Fortifier NOT wasted on 6 chip HP (16 incoming vs 10 block -> saved = 6)
        var chipEnemy = new EnemyCombatSnapshot(0, "E", "敌", Hp: 100, MaxHp: 100, Block: 0, AttackHits: new[] { new AttackHitGroup(16, 1) });
        var baseDefChip = CombatDamageCalculator.SimulateEndOfTurnDefense(10, new PlayerDefensePowers(), new[] { chipEnemy });
        var chipSnap = snapFort10 with { Enemies = new[] { chipEnemy } };
        Assert.False(PotionValueEvaluator.EvaluateAll(chipSnap, Array.Empty<TurnPlanOption>(), baseDefChip, 4.0)[0].ShouldUse);

        // 7. Attack Potion NOT burned in Act 1 normal room with 0 HP lost
        var weakSnap = snapFort0 with { ActIndex = 0, RoomTypeTag = "Monster", Enemies = new[] { nonAttackingBoss }, Potions = new[] { new PotionSnapshot("ATTACK_POTION", "攻击药水", "", true, false, Rarity: "Common") } };
        Assert.False(PotionValueEvaluator.EvaluateAll(weakSnap, Array.Empty<TurnPlanOption>(), baseDefZero, 3.0)[0].ShouldUse);
    }

    [Fact]
    public void V41_ChainsOfBinding_AllowsAtMostOneBoundCardPerTurn_PicksHighestValueBound()
    {
        var enemy = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 200, MaxHp: 400, Block: 0,
            AttackHits: new[] { new AttackHitGroup(15, 1) });

        var boundStrike = new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, IsBound: true);
        var boundDefend = new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5, IsBound: true);
        var boundBludgeon = new CardSnapshot("BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32, IsBound: true);
        var freeAnger = new CardSnapshot("ANGER", "愤怒", CardCategory.Attack, 0, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, IsBound: false);

        var snap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 3, 3, PlayerHp: 70, PlayerMaxHp: 90, PlayerBlock: 0, Energy: 3, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), new[] { boundStrike, boundDefend, boundBludgeon, freeAnger },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            AllPlayerPowers: new[] { new PowerInfoSnapshot("CHAINS_OF_BINDING_POWER", "束缚锁链", 3, true) });

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        foreach (TurnPlanOption plan in sol.RecommendedPlans)
        {
            int boundPlayed = plan.Steps.Count(s => s.CardId is "STRIKE" or "DEFEND" or "BLUDGEON");
            Assert.True(boundPlayed <= 1, $"Illegal plan played {boundPlayed} Bound cards: {string.Join(" -> ", plan.Steps.Select(s => s.CardTitle))}");
        }
        Assert.Contains(sol.RecommendedPlans[0].Steps, s => s.CardId == "BLUDGEON");
    }

    [Fact]
    public void V41_QueenAndMinion_FocusesQueenAndRecognizesBossOnlyLethal()
    {
        // Case A: Queen (400 HP) + Amalgam (199 HP minion attacking 26) -> focus single-target attack on Queen!
        var queen = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 400, MaxHp: 400, Block: 0, IsMinion: false);
        var amalgam = new EnemyCombatSnapshot(1, "TORCH_HEAD_AMALGAM", "火炬头缝合怪", Hp: 199, MaxHp: 199, Block: 0,
            AttackHits: new[] { new AttackHitGroup(26, 1) }, IsMinion: true);
        var hand = new List<CardSnapshot>
        {
            new("BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32)
        };
        var snap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 1, 1, 80, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { queen, amalgam },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        CombatSolutionSummary solFocus = TurnPlanSolver.Solve(snap);
        Assert.Equal(0, solFocus.RecommendedPlans[0].Steps[0].TargetEnemyIndex); // Must hit Queen (0), not Amalgam (1)!

        // Case B: Queen at 20 HP while Amalgam is 199 HP -> killing Queen alone is Full Lethal!
        var lowQueen = queen with { Hp = 20 };
        var snapLethal = snap with { Enemies = new[] { lowQueen, amalgam } };
        CombatSolutionSummary solLethal = TurnPlanSolver.Solve(snapLethal);
        Assert.True(solLethal.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(0, solLethal.RecommendedPlans[0].Steps[0].TargetEnemyIndex);
    }

    [Fact]
    public void V42_BossTargetedDrafting_AdaptsAct1AndAct3CardScoresToSpecificBoss()
    {
        var baseDeck = Enumerable.Range(0, 5)
            .Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .Concat(Enumerable.Range(0, 4).Select(_ => new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)))
            .ToList();

        // Act 1: THE_KIN_BOSS boosts AoE strongly vs CEREMONIAL_BEAST_BOSS
        var thunderclap = new CardSnapshot("THUNDERCLAP", "闪电霹雳", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.AoE | CardRoles.Vulnerable, BaseDamage: 4, TargetAllEnemies: true, AppliesVulnerable: 1);
        int kinAoE = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { thunderclap }, 0, 80, 80, actBossId: "THE_KIN_BOSS").RankedOptions.First(o => o.CardId == "THUNDERCLAP").Score;
        int beastAoE = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { thunderclap }, 0, 80, 80, actBossId: "CEREMONIAL_BEAST_BOSS").RankedOptions.First(o => o.CardId == "THUNDERCLAP").Score;
        Assert.True(kinAoE > beastAoE, $"Expected THE_KIN AoE ({kinAoE}) > CEREMONIAL_BEAST ({beastAoE})");

        // Act 1: SOUL_FYSH_BOSS boosts Second Wind (Beckon cleanup)
        var secondWind = new CardSnapshot("SECOND_WIND", "重振精神", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5, ExhaustsNonAttackHandCards: true);
        int fyshSw = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { secondWind }, 0, 80, 80, actBossId: "SOUL_FYSH_BOSS").RankedOptions.First(o => o.CardId == "SECOND_WIND").Score;
        int kinSw = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { secondWind }, 0, 80, 80, actBossId: "THE_KIN_BOSS").RankedOptions.First(o => o.CardId == "SECOND_WIND").Score;
        Assert.True(fyshSw > kinSw, $"Expected SOUL_FYSH Second Wind ({fyshSw}) > THE_KIN ({kinSw})");

        // Act 1: LAGAVULIN_MATRIARCH_BOSS boosts setup Powers (Inflame)
        var inflame = new CardSnapshot("INFLAME", "燃烧", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, GainsStrength: 2);
        int lagInf = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { inflame }, 0, 80, 80, actBossId: "LAGAVULIN_MATRIARCH_BOSS").RankedOptions.First(o => o.CardId == "INFLAME").Score;
        int kinInf = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { inflame }, 0, 80, 80, actBossId: "THE_KIN_BOSS").RankedOptions.First(o => o.CardId == "INFLAME").Score;
        Assert.True(lagInf > kinInf, $"Expected LAGAVULIN Inflame ({lagInf}) > THE_KIN ({kinInf})");

        // Act 3: QUEEN_BOSS boosts non-Frail defense (Crimson Mantle) and penalizes 1-cost low-block filler (Iron Wave-tier skill)
        var ironBlock = new CardSnapshot("BLUR_FILLER", "低模防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 7);
        var flameBarrier = new CardSnapshot("FLAME_BARRIER", "火焰屏障", CardCategory.Skill, 2, false, 0, false, CardRoles.Block, EffectiveBlock: 12);
        int qBlk = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { ironBlock }, 2, 80, 80, actBossId: "QUEEN_BOSS").RankedOptions.First(o => o.CardId == "BLUR_FILLER").Score;
        int tBlk = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { ironBlock }, 2, 80, 80, actBossId: "TEST_SUBJECT_BOSS").RankedOptions.First(o => o.CardId == "BLUR_FILLER").Score;
        Assert.True(qBlk < tBlk, $"Expected QUEEN fragile 1-cost block ({qBlk}) < TEST_SUBJECT ({tBlk})");
        int qFb = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { flameBarrier }, 2, 80, 80, actBossId: "QUEEN_BOSS").RankedOptions.First(o => o.CardId == "FLAME_BARRIER").Score;
        Assert.True(qFb > qBlk + 20, $"Expected QUEEN Flame Barrier ({qFb}) >> fragile block ({qBlk})");

        // Act 3: AEONGLASS_BOSS boosts Second Wind (Wither cleanup)
        int aeonSw = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { secondWind }, 2, 80, 80, actBossId: "AEONGLASS_BOSS").RankedOptions.First(o => o.CardId == "SECOND_WIND").Score;
        int tsSw = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { secondWind }, 2, 80, 80, actBossId: "TEST_SUBJECT_BOSS").RankedOptions.First(o => o.CardId == "SECOND_WIND").Score;
        Assert.True(aeonSw > tsSw, $"Expected AEONGLASS Second Wind ({aeonSw}) > TEST_SUBJECT ({tsSw})");
    }

    [Fact]
    public void V43_HeartOfIron_UsedInQueenAndMechaKnight_HeldInTrivialMonster()
    {
        var heartOfIron = new PotionSnapshot("HEART_OF_IRON", "铁心药水", "获得7层覆甲。", true, false, Plating: 7, Rarity: "Rare");

        // Queen T1: 0 incoming damage, 99 Frail -> Plating ignores Frail, MUST be used!
        var queen = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 400, MaxHp: 400, Block: 0, IsMinion: false);
        var queenDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(Frail: 99), new[] { queen });
        var queenSnap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 1, 1, 65, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(Frail: 99), new[] { queen },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { heartOfIron });
        IReadOnlyList<PotionDecision> queenDec = PotionValueEvaluator.EvaluateAll(queenSnap, Array.Empty<TurnPlanOption>(), queenDef, 6.0);
        Assert.True(queenDec[0].ShouldUse, $"Expected Heart of Iron used in Queen T1, got EV={queenDec[0].EstimatedHpSavedEv} < {queenDec[0].Threshold}");

        // MechaKnight Elite T1: 25 incoming damage -> MUST be used!
        var mecha = new EnemyCombatSnapshot(0, "MECHA_KNIGHT", "机甲骑士", Hp: 300, MaxHp: 300, Block: 0,
            AttackHits: new[] { new AttackHitGroup(25, 1) });
        var mechaDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { mecha });
        var mechaSnap = queenSnap with { EncounterId = "MECHA_KNIGHT_ELITE", RoomTypeTag = "Elite", PlayerPowers = new PlayerDefensePowers(), Enemies = new[] { mecha } };
        IReadOnlyList<PotionDecision> mechaDec = PotionValueEvaluator.EvaluateAll(mechaSnap, Array.Empty<TurnPlanOption>(), mechaDef, 5.0);
        Assert.True(mechaDec[0].ShouldUse, $"Expected Heart of Iron used in MechaKnight T1, got EV={mechaDec[0].EstimatedHpSavedEv} < {mechaDec[0].Threshold}");

        // Trivial Act 1 Monster with 0 incoming damage -> MUST be held!
        var mob = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 25, MaxHp: 25, Block: 0);
        var mobDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { mob });
        var mobSnap = queenSnap with { EncounterId = "SLIME_WEAK", ActIndex = 0, RoomTypeTag = "Monster", PlayerPowers = new PlayerDefensePowers(), Enemies = new[] { mob } };
        IReadOnlyList<PotionDecision> mobDec = PotionValueEvaluator.EvaluateAll(mobSnap, Array.Empty<TurnPlanOption>(), mobDef, 2.0);
        Assert.False(mobDec[0].ShouldUse, $"Expected Heart of Iron held in trivial Monster, got EV={mobDec[0].EstimatedHpSavedEv} >= {mobDec[0].Threshold}");
    }

    [Fact]
    public void V43_NewlyModeledPotions_ClarityRegenRitualFyshOil_TriggerInBossAndElite()
    {
        var boss = new EnemyCombatSnapshot(0, "TEST_SUBJECT", "实验体", Hp: 300, MaxHp: 300, Block: 0,
            AttackHits: new[] { new AttackHitGroup(18, 1) });
        var baseDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { boss });
        var pots = new[]
        {
            new PotionSnapshot("CLARITY", "明晰提取物", "抽1张牌。接下来3回合每回合多抽1张。", true, false, Draw: 1, Clarity: 3, Rarity: "Uncommon"),
            new PotionSnapshot("REGEN_POTION", "再生药水", "获得5层再生。", true, false, Regen: 5, Rarity: "Rare"),
            new PotionSnapshot("MAZALETHS_GIFT", "马扎勒斯之礼", "获得1层仪式。", true, false, Ritual: 1, Rarity: "Rare"),
            new PotionSnapshot("FYSH_OIL", "鱼油", "获得1点力量和1点敏捷。", true, false, Strength: 1, Dexterity: 1, Rarity: "Uncommon"),
        };
        var bossSnap = new CombatSnapshot(
            "TEST_SUBJECT_BOSS", 2, 48, 1, 1, 55, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: pots);
        IReadOnlyList<PotionDecision> bossDec = PotionValueEvaluator.EvaluateAll(bossSnap, Array.Empty<TurnPlanOption>(), baseDef, 6.0);
        foreach (PotionDecision d in bossDec)
        {
            Assert.True(d.ShouldUse, $"Expected {d.Potion.Id} used in Act 3 Boss T1, got EV={d.EstimatedHpSavedEv} < {d.Threshold}");
        }

        // Elite check for Clarity and Fysh Oil
        var eliteSnap = bossSnap with { ActIndex = 1, RoomTypeTag = "Elite", Potions = new[] { pots[0], pots[3] } };
        IReadOnlyList<PotionDecision> eliteDec = PotionValueEvaluator.EvaluateAll(eliteSnap, Array.Empty<TurnPlanOption>(), baseDef, 4.5);
        foreach (PotionDecision d in eliteDec)
        {
            Assert.True(d.ShouldUse, $"Expected {d.Potion.Id} used in Act 2 Elite T1, got EV={d.EstimatedHpSavedEv} < {d.Threshold}");
        }
    }

    [Fact]
    public void V43_FiendFire_FirstCopyHigh_SecondAndThirdCopiesPenalized()
    {
        var baseDeck = Enumerable.Range(0, 5)
            .Select(_ => new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6))
            .Concat(Enumerable.Range(0, 4).Select(_ => new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)))
            .ToList();
        var fiendFire = new CardSnapshot("FIEND_FIRE", "恶魔之焰", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, BaseDamage: 7, ExhaustsAllOtherHandCards: true, Dynamics: CardDynamics.Exhaust, Rarity: "Rare");

        int firstScore = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { fiendFire }, 1, 80, 80).RankedOptions.First(o => o.CardId == "FIEND_FIRE").Score;
        var oneCopyDeck = new List<CardSnapshot>(baseDeck) { fiendFire };
        int secondScore = DraftSynergyRanker.EvaluateAll(oneCopyDeck, new[] { fiendFire }, 1, 80, 80).RankedOptions.First(o => o.CardId == "FIEND_FIRE").Score;
        var twoCopyDeck = new List<CardSnapshot>(oneCopyDeck) { fiendFire };
        int thirdScore = DraftSynergyRanker.EvaluateAll(twoCopyDeck, new[] { fiendFire }, 2, 80, 80).RankedOptions.First(o => o.CardId == "FIEND_FIRE").Score;

        Assert.True(firstScore >= 70, $"Expected 1st FIEND_FIRE >= 70, got {firstScore}");
        Assert.True(secondScore <= firstScore - 25, $"Expected 2nd FIEND_FIRE ({secondScore}) << 1st ({firstScore})");
        Assert.True(thirdScore < secondScore, $"Expected 3rd FIEND_FIRE ({thirdScore}) < 2nd ({secondScore})");
    }

    [Fact]
    public void V43_QueenAndAmalgam_AllowsKillingRunawayAmalgam_WhenQueenHighHp()
    {
        var queenHigh = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 300, MaxHp: 400, Block: 0, IsMinion: false);
        var weakAmalgam = new EnemyCombatSnapshot(1, "TORCH_HEAD_AMALGAM", "火炬头缝合怪", Hp: 199, MaxHp: 199, Block: 0,
            Strength: 0, AttackHits: new[] { new AttackHitGroup(15, 1) }, IsMinion: true);
        var runawayAmalgam = weakAmalgam with { Hp = 30, Strength = 5, AttackHits = new[] { new AttackHitGroup(20, 3) } };

        var hand = new List<CardSnapshot>
        {
            new("BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32)
        };

        // Strength 0 & healthy Amalgam -> hit Queen (0)
        var calmSnap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 2, 2, 70, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { queenHigh, weakAmalgam },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        Assert.Equal(0, TurnPlanSolver.Solve(calmSnap).RecommendedPlans[0].Steps[0].TargetEnemyIndex);

        // Runaway Amalgam (Str 5, 30 HP, hitting 60 dmg!) while Queen still 300 HP -> kill Amalgam (1)!
        var runawaySnap = calmSnap with { Enemies = new[] { queenHigh, runawayAmalgam } };
        CombatSolutionSummary runawaySol = TurnPlanSolver.Solve(runawaySnap);
        Assert.Equal(1, runawaySol.RecommendedPlans[0].Steps[0].TargetEnemyIndex);
    }

    [Fact]
    public void V44_SpeedPotion_HeldWithNoBlockOrZeroDamage_UsedWithPlayableBlocksVsHeavyHit()
    {
        var speed = new PotionSnapshot("SPEED_POTION", "速度药水", "获得5点敏捷。回合结束时失去5点敏捷。", true, false, Dexterity: 5, Rarity: "Common");
        var boss = new EnemyCombatSnapshot(0, "TEST_SUBJECT", "实验体", Hp: 250, MaxHp: 250, Block: 0);
        var zeroDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { boss });

        // T1 with 0 incoming damage -> MUST NOT dump Speed Potion!
        var snapZero = new CombatSnapshot(
            "TEST_SUBJECT_BOSS", 2, 48, 1, 1, 70, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            Array.Empty<CardSnapshot>(),
            new[] { new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5) },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { speed });
        Assert.False(PotionValueEvaluator.EvaluateAll(snapZero, Array.Empty<TurnPlanOption>(), zeroDef, 5.0)[0].ShouldUse);

        // Heavy incoming 30 with 0 block cards -> MUST NOT waste Speed Potion!
        var heavyBoss = boss with { AttackHits = new[] { new AttackHitGroup(30, 1) } };
        var heavyDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { heavyBoss });
        var snapNoBlock = snapZero with
        {
            Enemies = new[] { heavyBoss },
            Hand = new[] { new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6) }
        };
        Assert.False(PotionValueEvaluator.EvaluateAll(snapNoBlock, Array.Empty<TurnPlanOption>(), heavyDef, 5.0)[0].ShouldUse);

        // Heavy incoming 30 with 2 playable Block cards -> MUST use Speed Potion (+10 block)!
        var snapTwoBlocks = snapNoBlock with
        {
            Hand = new[]
            {
                new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
                new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
            }
        };
        Assert.True(PotionValueEvaluator.EvaluateAll(snapTwoBlocks, Array.Empty<TurnPlanOption>(), heavyDef, 5.0)[0].ShouldUse);
    }

    [Fact]
    public void V44_FlexPotion_HeldOnLowHits_UsedOnBossMultiHitOrLethal()
    {
        var flex = new PotionSnapshot("FLEX_POTION", "肌肉药水", "获得5点力量。回合结束时失去5点力量。", true, false, Strength: 5, Rarity: "Common");
        var mob = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 45, MaxHp: 45, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var baseDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { mob });

        // Normal fight T1 with only 1 single-hit attack -> MUST NOT dump Flex Potion!
        var snapOneHit = new CombatSnapshot(
            "SLIME", 0, 5, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { mob },
            Array.Empty<CardSnapshot>(),
            new[] { new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6, Hits: 1) },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Monster", Potions: new[] { flex });
        Assert.False(PotionValueEvaluator.EvaluateAll(snapOneHit, Array.Empty<TurnPlanOption>(), baseDef, 3.0)[0].ShouldUse);

        // Act 3 Boss with 5 affordable attack hits (Sword Boomerang + Twin Strike) -> MUST use Flex Potion!
        var boss = mob with { Id = "QUEEN", Name = "女王", Hp = 300, MaxHp = 400 };
        var snapBossBurst = snapOneHit with
        {
            EncounterId = "QUEEN_BOSS", ActIndex = 2, RoomTypeTag = "Boss", Enemies = new[] { boss },
            Hand = new[]
            {
                new CardSnapshot("SWORD_BOOMERANG", "飞剑回旋镖", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 3, Hits: 3),
                new CardSnapshot("TWIN_STRIKE", "双重打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 5, Hits: 2)
            }
        };
        Assert.True(PotionValueEvaluator.EvaluateAll(snapBossBurst, Array.Empty<TurnPlanOption>(), baseDef, 6.0)[0].ShouldUse);
    }

    [Fact]
    public void V44_GigantificationPotion_TriggersOnHighDamageAttackInBoss()
    {
        var gig = new PotionSnapshot("GIGANTIFICATION_POTION", "超巨化药水", "本回合打出的下一张攻击牌伤害变为三倍。", true, false, Rarity: "Rare");
        var boss = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 250, MaxHp: 400, Block: 0,
            AttackHits: new[] { new AttackHitGroup(18, 1) });
        var baseDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { boss });
        var snap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 2, 2, 70, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            Array.Empty<CardSnapshot>(),
            new[] { new CardSnapshot("BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 32, Hits: 1) },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { gig });
        Assert.True(PotionValueEvaluator.EvaluateAll(snap, Array.Empty<TurnPlanOption>(), baseDef, 5.0)[0].ShouldUse);
    }

    [Fact]
    public void V44_RestSiteAnalyzer_HealsAt55PctInAct3WithEliteAhead_SmithsAt75PctInAct1()
    {
        var opts = new[]
        {
            new RestSiteOptionSnapshot("HEAL", "休息", "回复30%最大生命值。", true),
            new RestSiteOptionSnapshot("SMITH", "锻造", "升级牌组中的一张牌。", true)
        };
        var upgradable = new[] { new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable, BaseDamage: 8, UpgradeDamageDelta: 2) };
        var eliteSoon = new MapLookaheadSnapshot("女王", StepsToNearestElite: 1);

        RestSiteAnalysisSummary act3Res = RestSiteAnalyzer.Analyze(opts, upgradable, 49, 90, actIndex: 2, bossSoon: false, mapLookahead: eliteSoon);
        Assert.Equal("HEAL", act3Res.RankedOptions[0].OptionId);

        RestSiteAnalysisSummary act1Res = RestSiteAnalyzer.Analyze(opts, upgradable, 60, 80, actIndex: 0, bossSoon: false);
        Assert.Equal("SMITH", act1Res.RankedOptions[0].OptionId);
    }

    [Fact]
    public void V44_ChainsOfBindingHighAmount_PrefersImpactBoundOverBoundPureDraw()
    {
        var queen = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 250, MaxHp: 400, Block: 0,
            AttackHits: new[] { new AttackHitGroup(15, 1) });
        var boundDraw = new CardSnapshot("MASTER_OF_STRATEGY", "战略大师", CardCategory.Skill, 0, false, 0, false,
            CardRoles.Draw, DrawAmount: 3, IsBound: true);
        var boundBludgeon = new CardSnapshot("BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32, IsBound: true);

        var snap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 2, 2, 60, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { queen },
            new[] { new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6) },
            new[] { boundDraw, boundBludgeon },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            AllPlayerPowers: new[] { new PowerInfoSnapshot("CHAINS_OF_BINDING_POWER", "束缚锁链", 10, true) });

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal("BLUDGEON", sol.RecommendedPlans[0].Steps[0].CardId);
    }

    [Fact]
    public void V45_Enthralled_UnlocksPlayableHandCards_PlaysEnthralledThenImpervious()
    {
        var queen = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 200, MaxHp: 400, Block: 0,
            AttackHits: new[] { new AttackHitGroup(30, 1) });
        var enthralled = new CardSnapshot("ENTHRALLED", "受惑", CardCategory.Curse, 2, false, 0, false,
            CardRoles.None, IsPlayable: true, MustPlayFirst: true);
        var impervious = new CardSnapshot("IMPERVIOUS", "岿然不动", CardCategory.Skill, 2, false, 0, false,
            CardRoles.Block, IsPlayable: false, EffectiveBlock: 30);
        var anger = new CardSnapshot("ANGER", "愤怒", CardCategory.Attack, 0, false, 0, false,
            CardRoles.FrontloadDamage, IsPlayable: false, RequiresEnemyTarget: true, BaseDamage: 6);

        var snap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 9, 9, 40, 90, 0, 4, 4, 0, 5,
            new PlayerDefensePowers(), new[] { queen },
            Array.Empty<CardSnapshot>(), new[] { enthralled, impervious, anger },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        Assert.Equal("ENTHRALLED", sol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Contains(sol.RecommendedPlans[0].Steps, s => s.CardId == "IMPERVIOUS");
    }

    [Fact]
    public void V45_OrobicAcid_TriggersInEliteAndBoss_LiquidBronzeHeldVsSingleHitMob()
    {
        var orobic = new PotionSnapshot("OROBIC_ACID", "欧洛巴斯之酸", "加入攻击/技能/能力各1张且本回合0费。", true, false, Rarity: "Rare");
        var bronze = new PotionSnapshot("LIQUID_BRONZE", "流动铜液", "获得3层荆棘。", true, false, Thorns: 3, Rarity: "Uncommon");

        var soulNexus = new EnemyCombatSnapshot(0, "SOUL_NEXUS", "灵魂枢纽", Hp: 234, MaxHp: 234, Block: 0,
            AttackHits: new[] { new AttackHitGroup(29, 1) });
        var baseDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { soulNexus });

        var eliteSnap = new CombatSnapshot(
            "SOUL_NEXUS_ELITE", 2, 42, 1, 1, 60, 90, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { soulNexus },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", MaxPotionSlots: 3,
            Potions: new[] { orobic, bronze, new PotionSnapshot("BLOCK_POTION", "格挡药水", "+12甲", true, false, Block: 12) });

        IReadOnlyList<PotionDecision> eliteDec = PotionValueEvaluator.EvaluateAll(eliteSnap, Array.Empty<TurnPlanOption>(), baseDef, 5.0);
        Assert.True(eliteDec.First(d => d.Potion.Id == "OROBIC_ACID").ShouldUse, "Expected OROBIC_ACID used in SoulNexus Elite");
        Assert.False(eliteDec.First(d => d.Potion.Id == "LIQUID_BRONZE").ShouldUse, "Expected LIQUID_BRONZE held vs 1-hit SoulNexus even when belt is full");

        var queenSnap = eliteSnap with { EncounterId = "QUEEN_BOSS", RoomTypeTag = "Boss", Potions = new[] { orobic } };
        Assert.True(PotionValueEvaluator.EvaluateAll(queenSnap, Array.Empty<TurnPlanOption>(), baseDef, 6.0)[0].ShouldUse);
    }

    [Fact]
    public void V45_RestSiteAnalyzer_HealsAt49Of76InAct3()
    {
        var opts = new[]
        {
            new RestSiteOptionSnapshot("HEAL", "休息", "回复30%最大生命值。", true),
            new RestSiteOptionSnapshot("SMITH", "锻造", "升级牌组中的一张牌。", true)
        };
        var upgradable = new[] { new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable, BaseDamage: 8, UpgradeDamageDelta: 2) };
        RestSiteAnalysisSummary res = RestSiteAnalyzer.Analyze(opts, upgradable, 49, 76, actIndex: 2, bossSoon: false);
        Assert.Equal("HEAL", res.RankedOptions[0].OptionId);
    }

    [Fact]
    public void V46_SpeedPotion_DoesNotMicroDumpForTinyChipDamage()
    {
        var speed = new PotionSnapshot("SPEED_POTION", "速度药水", "获得5点敏捷。回合结束时失去5点敏捷。", true, false, Dexterity: 5, Rarity: "Common");
        var hand = new[]
        {
            new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
        };

        // Act 3 Boss, tiny 4 HP chip damage -> MUST NOT burn Speed Potion!
        var chipBoss = new EnemyCombatSnapshot(0, "AEONGLASS", "永世沙漏", Hp: 200, MaxHp: 350, Block: 0,
            AttackHits: new[] { new AttackHitGroup(14, 1) });
        var chipDef = CombatDamageCalculator.SimulateEndOfTurnDefense(10, new PlayerDefensePowers(), new[] { chipBoss });
        var chipSnap = new CombatSnapshot(
            "AEONGLASS_BOSS", 2, 48, 3, 3, 70, 90, 10, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { chipBoss },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { speed });
        Assert.False(PotionValueEvaluator.EvaluateAll(chipSnap, Array.Empty<TurnPlanOption>(), chipDef, 4.0)[0].ShouldUse);

        // Same fight, heavy 12 HP hit -> MUST use Speed Potion!
        var heavyBoss = chipBoss with { AttackHits = new[] { new AttackHitGroup(22, 1) } };
        var heavyDef = CombatDamageCalculator.SimulateEndOfTurnDefense(10, new PlayerDefensePowers(), new[] { heavyBoss });
        var heavySnap = chipSnap with { Enemies = new[] { heavyBoss } };
        Assert.True(PotionValueEvaluator.EvaluateAll(heavySnap, Array.Empty<TurnPlanOption>(), heavyDef, 4.0)[0].ShouldUse);
    }

    [Fact]
    public void V47_P0_1_MultiEnemyReorderedIndex_TargetsExactOriginalEnemyIndex()
    {
        var enemies = new[]
        {
            new EnemyCombatSnapshot(Index: 2, Id: "LEFT", Name: "LeftAlive", Hp: 50, MaxHp: 50, Block: 0),
            new EnemyCombatSnapshot(Index: 0, Id: "RIGHT", Name: "RightAlive", Hp: 10, MaxHp: 50, Block: 0)
        };
        var hand = new[]
        {
            new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10)
        };
        var snap = new CombatSnapshot(
            "TEST_REORDER", 0, 10, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), enemies,
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        PlannedCardAction step = sol.RecommendedPlans[0].Steps[0];
        Assert.Equal("RightAlive", step.TargetEnemyName);
        Assert.Equal(0, step.TargetEnemyIndex);
    }

    [Fact]
    public void V47_P0_2_WuppyOverkillSpills_OstyIgnoresUnpowered_NoBlockAllowsOrichalcumAndFnp()
    {
        // 1. Wuppy 5 HP + Player Block 10 vs single 35 dmg -> Wuppy takes 5, 30 spills into Block(10) -> HP lost 20
        var boss = new EnemyCombatSnapshot(0, "B", "Boss", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(35, 1) });
        DefenseOutcome wuppyRes = CombatDamageCalculator.SimulateEndOfTurnDefense(
            10, new PlayerDefensePowers(), new[] { boss }, wuppyHp: 5);
        Assert.Equal(5, wuppyRes.WuppyHpAbsorbed);
        Assert.Equal(20, wuppyRes.ExactHpLost);

        // 2. Osty ignores unpowered damage (Disintegration 8, HandBurn 4, Thorns 3)
        DefenseOutcome disRes = CombatDamageCalculator.SimulateEndOfTurnDefense(
            0, new PlayerDefensePowers(Disintegration: 8), Array.Empty<EnemyCombatSnapshot>(), ostyHp: 30);
        Assert.Equal(0, disRes.OstyHpAbsorbed);
        Assert.Equal(8, disRes.ExactHpLost);

        DefenseOutcome burnRes = CombatDamageCalculator.SimulateEndOfTurnDefense(
            0, new PlayerDefensePowers(), Array.Empty<EnemyCombatSnapshot>(), ostyHp: 30, endOfTurnBlockableHandDamage: 4);
        Assert.Equal(0, burnRes.OstyHpAbsorbed);
        Assert.Equal(4, burnRes.ExactHpLost);

        var thorny = new EnemyCombatSnapshot(0, "T", "Thorn", Hp: 6, MaxHp: 50, Block: 0,
            AllPowers: new[] { new PowerInfoSnapshot("THORNS_POWER", "荆棘", 3, false) });
        var strike = new CardSnapshot("STRIKE", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var ostyThornSnap = new CombatSnapshot(
            "THORN_TEST", 0, 5, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { thorny },
            Array.Empty<CardSnapshot>(), new[] { strike }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            OstyHp: 30, OstyMaxHp: 30);
        CombatSolutionSummary thornSol = TurnPlanSolver.Solve(ostyThornSnap);
        Assert.Equal(3, thornSol.RecommendedPlans[0].ExpectedHpLost);

        // 3. NoBlock allows Orichalcum (6) and Feel No Pain (4) unpowered block
        var exhaustCard = new CardSnapshot("EXH_ATK", "消耗击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, Dynamics: CardDynamics.Exhaust, RequiresEnemyTarget: true, BaseDamage: 8);
        var noBlockSnap = new CombatSnapshot(
            "NOBLOCK_TEST", 0, 5, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(NoBlock: true),
            new[] { new EnemyCombatSnapshot(0, "E", "Enemy", Hp: 50, MaxHp: 50, Block: 0, AttackHits: new[] { new AttackHitGroup(10, 1) }) },
            Array.Empty<CardSnapshot>(), new[] { exhaustCard }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Relics: new[] { new RelicSnapshot("ORICHALCUM", "奥利哈钢", "") },
            AllPlayerPowers: new[] { new PowerInfoSnapshot("FEEL_NO_PAIN_POWER", "无惧疼痛", 4, false) });
        CombatSolutionSummary nbSol = TurnPlanSolver.Solve(noBlockSnap);
        // Orichalcum gives 6 block if doing nothing (10-6=4 lost), FNP gives 4 block if playing exhaustCard (10-4=6 lost)
        Assert.True(nbSol.CurrentDefenseIfEndNow.EffectiveEndBlock == 6);
        Assert.Equal(4, nbSol.CurrentDefenseIfEndNow.ExactHpLost);
    }

    [Fact]
    public void V47_P0_3_SemanticParser_NoFalseVulnerableOrBlock_AndDismantleFollowsUppercut()
    {
        ParsedTextSemantics dismantleSem = CardTextSemanticParser.Parse("造成8点伤害。如果敌人拥有易伤，再造成一次伤害。");
        Assert.Equal(0, dismantleSem.EstimatedVulnerable);
        Assert.False(dismantleSem.ExtraRoles.HasFlag(CardRoles.Vulnerable));

        ParsedTextSemantics bodySlamSem = CardTextSemanticParser.Parse("造成等同于你当前格挡值的伤害。");
        Assert.False(bodySlamSem.ExtraRoles.HasFlag(CardRoles.Block));

        var enemy = new EnemyCombatSnapshot(0, "SOUL", "灵魂枢纽", Hp: 100, MaxHp: 100, Block: 0);
        var hand = new[]
        {
            new CardSnapshot("DISMANTLE", "拆解", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 8, Hits: 2, ExtraHitRequiresVulnerable: true),
            new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false,
                CardRoles.FrontloadDamage | CardRoles.Vulnerable | CardRoles.Weak, RequiresEnemyTarget: true,
                BaseDamage: 13, AppliesVulnerable: 1, AppliesWeak: 1)
        };
        var snap = new CombatSnapshot(
            "SOUL_TEST", 2, 42, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal("UPPERCUT", sol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal("DISMANTLE", sol.RecommendedPlans[0].Steps[1].CardId);
    }

    [Fact]
    public void V47_P0_4_KaiserCrabSurroundedFacing_EndsFacingHeavyRocketClaw()
    {
        // Initially facing Right (+1): Crusher (Left, -1) previews 18 (12*1.5); Rocket (Right, +1) previews 31.
        var crusher = new EnemyCombatSnapshot(0, "CRUSHER", "巨钳", Hp: 120, MaxHp: 120, Block: 0,
            AttackHits: new[] { new AttackHitGroup(18, 1) }, BackAttackSide: -1);
        var rocket = new EnemyCombatSnapshot(1, "ROCKET", "火箭钳", Hp: 120, MaxHp: 120, Block: 0,
            AttackHits: new[] { new AttackHitGroup(31, 1) }, BackAttackSide: 1);
        var hand = new[]
        {
            new CardSnapshot("STRIKE_1", "打击1", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new CardSnapshot("STRIKE_2", "打击2", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snap = new CombatSnapshot(
            "KAISER_CRAB_BOSS", 1, 33, 4, 4, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(SurroundedFacing: 1), new[] { crusher, rocket },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        TurnPlanOption best = sol.RecommendedPlans[0];
        // Ending facing Rocket (+1) loses 18 + 31 = 49, whereas ending facing Crusher (-1) loses 12 + 46 = 58!
        Assert.Equal(1, best.Steps[^1].TargetEnemyIndex);
        Assert.Equal(49, best.ExpectedHpLost);
    }

    [Fact]
    public void V47_P0_5_SlothLimit_SmoggySkillLock_PaelsLegionPreMultipliedBlock()
    {
        var enemy = new EnemyCombatSnapshot(0, "E", "敌", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(20, 1) });

        // 1. Sloth limit 3 cards
        var fiveCards = Enumerable.Range(0, 5)
            .Select(i => new CardSnapshot($"S{i}", $"打击{i}", CardCategory.Attack, 0, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: i + 5))
            .ToArray();
        var slothSnap = new CombatSnapshot(
            "SLOTH_TEST", 2, 40, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(CardPlayLimitRemaining: 3), new[] { enemy },
            Array.Empty<CardSnapshot>(), fiveCards, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary slothSol = TurnPlanSolver.Solve(slothSnap);
        Assert.True(slothSol.RecommendedPlans[0].Steps.Count <= 3);

        // 2. Smoggy skill lockout: pick FlameBarrier(12) over Shrug(8) + Defend(5)
        var smoggyHand = new[]
        {
            new CardSnapshot("SHRUG", "耸肩", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 8),
            new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new CardSnapshot("FLAME_BARRIER", "火焰屏障", CardCategory.Skill, 2, false, 0, false, CardRoles.Block, EffectiveBlock: 12, GainsFlameBarrier: 4)
        };
        var smoggySnap = new CombatSnapshot(
            "SMOGGY_TEST", 2, 40, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(SmoggyActive: true), new[] { enemy with { AttackHits = new[] { new AttackHitGroup(16, 1) } } },
            Array.Empty<CardSnapshot>(), smoggyHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary smoggySol = TurnPlanSolver.Solve(smoggySnap);
        Assert.True(smoggySol.RecommendedPlans[0].Steps.Count(s => s.CardId is "SHRUG" or "DEFEND" or "FLAME_BARRIER") <= 1);
        Assert.Equal("FLAME_BARRIER", smoggySol.RecommendedPlans[0].Steps[0].CardId);

        // 3. PaelsLegion ready: previews are doubled (Defend=10, Shrug=16). Playing Shrug first gives 16+5=21 (0 HP lost)!
        var paelHand = new[]
        {
            new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 10),
            new CardSnapshot("SHRUG", "耸肩", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 16)
        };
        var paelSnap = new CombatSnapshot(
            "PAEL_TEST", 1, 20, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(PaelsLegionReady: true), new[] { enemy },
            Array.Empty<CardSnapshot>(), paelHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        CombatSolutionSummary paelSol = TurnPlanSolver.Solve(paelSnap);
        Assert.Equal("SHRUG", paelSol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal(0, paelSol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V47_P0_6_EnemyArtifactBlocksDebuffsInSolverAndPotions()
    {
        var knight = new EnemyCombatSnapshot(0, "MECHA_KNIGHT", "机甲骑士", Hp: 150, MaxHp: 150, Block: 0,
            AttackHits: new[] { new AttackHitGroup(30, 1) }, Artifact: 2);
        var hand = new[]
        {
            new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false,
                CardRoles.FrontloadDamage | CardRoles.Vulnerable | CardRoles.Weak, RequiresEnemyTarget: true,
                BaseDamage: 13, AppliesVulnerable: 1, AppliesWeak: 1),
            new CardSnapshot("DEFEND_1", "防御1", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
            new CardSnapshot("DEFEND_2", "防御2", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
        };
        var weakPot = new PotionSnapshot("WEAK_POTION", "虚弱药水", "给予3层虚弱。", true, false, Weak: 3, Rarity: "Common");
        var snap = new CombatSnapshot(
            "MECHA_KNIGHT_ELITE", 2, 45, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { knight },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: new[] { weakPot });

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        // Uppercut gets both Weak & Vuln blocked by Artifact(2); playing Uppercut+Defend takes 25 HP (NOT 17 HP!)
        TurnPlanOption best = sol.RecommendedPlans[0];
        if (best.Steps.Any(s => s.CardId == "UPPERCUT"))
        {
            Assert.Equal(25, best.ExpectedHpLost);
        }
        // WeakPotion must NOT be recommended against Artifact > 0 enemy
        var defNow = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { knight });
        Assert.False(PotionValueEvaluator.EvaluateAll(snap, sol.RecommendedPlans, defNow, 4.0)[0].ShouldUse);
    }

    [Fact]
    public void V47_P0_7_CardSelectionScorer_EnchantAndKnowledgeDemonCurse()
    {
        var strike = new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6);
        var twin = new CardSnapshot("TWIN_STRIKE", "双重打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 5, Hits: 2);
        Assert.True(CardSelectionScorer.ScoreForEnchantDeck(twin) > CardSelectionScorer.ScoreForEnchantDeck(strike) + 30);

        var dis = new CardSnapshot("DISINTEGRATION", "瓦解", CardCategory.Status, -1, false, 0, false, DescriptionText: "在你的回合结束时，受到8点伤害。");
        var sloth = new CardSnapshot("SLOTH", "怠惰", CardCategory.Status, -1, false, 0, false, DescriptionText: "每回合最多打出3张牌。");

        var heavyDeck = Enumerable.Repeat(
            new CardSnapshot("HEAVY", "重击", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 18), 8).ToList();
        Assert.True(CardSelectionScorer.ScoreKnowledgeDemonCurse(sloth, heavyDeck) >
                    CardSelectionScorer.ScoreKnowledgeDemonCurse(dis, heavyDeck));

        var spamDeck = Enumerable.Repeat(
            new CardSnapshot("ZERO", "零费", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 4), 8).ToList();
        Assert.True(CardSelectionScorer.ScoreKnowledgeDemonCurse(dis, spamDeck) >
                    CardSelectionScorer.ScoreKnowledgeDemonCurse(sloth, spamDeck));
    }

    [Fact]
    public void V47_P0_8_RelicEvaluator_PenalizesWhisperingEarringAndDrawHeavyFiddle()
    {
        var normalDeck = Enumerable.Range(0, 14)
            .Select(i => new CardSnapshot($"C{i}", $"牌{i}", CardCategory.Attack, 1, false, 0, false,
                i < 5 ? CardRoles.Draw : CardRoles.FrontloadDamage, DrawAmount: i < 5 ? 2 : 0, BaseDamage: 8))
            .ToList();
        var zeroDrawDeck = Enumerable.Range(0, 14)
            .Select(i => new CardSnapshot($"C{i}", $"牌{i}", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 8))
            .ToList();

        int earringScore = RelicEvaluator.ScoreRelic("WHISPERING_EARRING", "低语耳环", "每回合开始时获得[E]。第一回合自动打出。", normalDeck, 2, 70, 80);
        int stoneScore = RelicEvaluator.ScoreRelic("PHILOSOPHERS_STONE", "贤者之石", "每回合开始时获得[E]。所有敌人获得1点力量。", normalDeck, 2, 70, 80);
        Assert.True(earringScore < 60, $"Expected WHISPERING_EARRING < 60, got {earringScore}");
        Assert.True(earringScore < stoneScore);

        int fiddleDraw = RelicEvaluator.ScoreRelic("FIDDLE", "提琴", "每回合多抽2张牌。无法在回合内抽牌。", normalDeck, 1, 70, 80);
        int fiddleNoDraw = RelicEvaluator.ScoreRelic("FIDDLE", "提琴", "每回合多抽2张牌。无法在回合内抽牌。", zeroDrawDeck, 1, 70, 80);
        Assert.True(fiddleNoDraw - fiddleDraw >= 25, $"Expected Fiddle gap >= 25, got {fiddleNoDraw} vs {fiddleDraw}");
    }

    [Fact]
    public void V47_P0_9_PotionValueEvaluator_GamblersBrew_RadiantTincture_StableSerum_EntropicBrew()
    {
        var soulNexus = new EnemyCombatSnapshot(0, "SOUL_NEXUS", "灵魂枢纽", Hp: 180, MaxHp: 180, Block: 0,
            AttackHits: new[] { new AttackHitGroup(28, 1) });
        var badHand = new[]
        {
            new CardSnapshot("DAZED", "眩晕", CardCategory.Status, -1, false, 0, false, Dynamics: CardDynamics.Unplayable, IsPlayable: false),
            new CardSnapshot("BURN", "灼伤", CardCategory.Status, -1, false, 0, false, Dynamics: CardDynamics.Unplayable, IsPlayable: false),
            new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6)
        };
        var def28 = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { soulNexus });

        // 1. Gambler's Brew (full belt, 3 bad cards, 28 incoming)
        var brew = new PotionSnapshot("GAMBLERS_BREW", "赌徒特酿", "丢弃任意张牌并抽等量牌。", true, false, Rarity: "Uncommon");
        var brewSnap = new CombatSnapshot("SOUL_NEXUS_ELITE", 2, 42, 2, 2, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { soulNexus }, Array.Empty<CardSnapshot>(), badHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: new[] { brew, brew, brew }, MaxPotionSlots: 3);
        Assert.True(PotionValueEvaluator.EvaluateAll(brewSnap, Array.Empty<TurnPlanOption>(), def28, 4.0)[0].ShouldUse);

        // 2. Radiant Tincture
        var rad = new PotionSnapshot("RADIANT_TINCTURE", "明耀酊剂", "获得1能量和3层光辉。", true, false, Energy: 1, Radiance: 3, Rarity: "Uncommon");
        var radSnap = brewSnap with { RoundNumber = 1, TurnNumber = 1, Potions = new[] { rad } };
        Assert.True(PotionValueEvaluator.EvaluateAll(radSnap, Array.Empty<TurnPlanOption>(), def28, 4.0)[0].ShouldUse);

        // 3. Stable Serum with stranded high-value cards in Act 3 Boss
        var serum = new PotionSnapshot("STABLE_SERUM", "稳定血清", "保留你的手牌2回合。", true, false, Rarity: "Uncommon");
        var strandedHand = new[]
        {
            new CardSnapshot("IMPERVIOUS", "壁垒之躯", CardCategory.Skill, 2, false, 0, false, CardRoles.Block, EffectiveBlock: 30),
            new CardSnapshot("BARRICADE", "壁垒", CardCategory.Power, 3, false, 0, false, CardRoles.BuffScaling)
        };
        var serumSnap = brewSnap with { RoomTypeTag = "Boss", Hand = strandedHand, Potions = new[] { serum } };
        Assert.True(PotionValueEvaluator.EvaluateAll(serumSnap, Array.Empty<TurnPlanOption>(), def28, 5.0)[0].ShouldUse);

        // 4. Entropic Brew with open slots in Elite
        var ent = new PotionSnapshot("ENTROPIC_BREW", "混沌药水", "用随机药水填满空栏位。", true, false, Rarity: "Rare");
        var entSnap = brewSnap with { Potions = new[] { ent }, MaxPotionSlots = 3 };
        Assert.True(PotionValueEvaluator.EvaluateAll(entSnap, Array.Empty<TurnPlanOption>(), def28, 4.0)[0].ShouldUse);
    }

    [Fact]
    public void V47_P1_1_DynamicIntraTurnCards_BodySlam_Stomp_FiendFire_XCostMalaise()
    {
        // 1. Impervious(30) -> BodySlam+(0) = lethal on 30 HP enemy
        var e30 = new EnemyCombatSnapshot(0, "E", "敌", Hp: 30, MaxHp: 30, Block: 0);
        var bsHand = new[]
        {
            new CardSnapshot("IMPERVIOUS", "巩固", CardCategory.Skill, 2, false, 0, false, CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30),
            new CardSnapshot("BODY_SLAM", "全身撞击", CardCategory.Attack, 0, false, 0, true, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 0, DamageEqualsCurrentBlock: true)
        };
        var bsSol = TurnPlanSolver.Solve(new CombatSnapshot("BS", 1, 20, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { e30 }, Array.Empty<CardSnapshot>(), bsHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.True(bsSol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("IMPERVIOUS", bsSol.RecommendedPlans[0].Steps[0].CardId);

        // 2. Stomp(3 -> 1 after 2 Strikes) lets all 3 play on 3E
        var e100 = new EnemyCombatSnapshot(0, "E", "敌", Hp: 100, MaxHp: 100, Block: 0);
        var stompHand = new[]
        {
            new CardSnapshot("STRIKE_1", "打击1", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new CardSnapshot("STRIKE_2", "打击2", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new CardSnapshot("STOMP", "践踏", CardCategory.Attack, 3, false, 0, false, CardRoles.FrontloadDamage | CardRoles.AoE, TargetAllEnemies: true, BaseDamage: 12, CostReducedPerAttackPlayed: true)
        };
        var stompSol = TurnPlanSolver.Solve(new CombatSnapshot("STOMP", 1, 20, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { e100 }, Array.Empty<CardSnapshot>(), stompHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal(3, stompSol.RecommendedPlans[0].Steps.Count);
        Assert.Equal("STOMP", stompSol.RecommendedPlans[0].Steps[2].CardId);

        // 3. FiendFire before Strikes (2 hits of 10 = 20 > Strike 6 + 1 hit of 10 = 16)
        var ffHand = new[]
        {
            new CardSnapshot("STRIKE_1", "打击1", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new CardSnapshot("STRIKE_2", "打击2", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new CardSnapshot("FIEND_FIRE", "恶魔之焰", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage, Dynamics: CardDynamics.Exhaust,
                RequiresEnemyTarget: true, BaseDamage: 10, Hits: 2, ExhaustsAllOtherHandCards: true, HitsEqualRemainingHand: true)
        };
        var ffSol = TurnPlanSolver.Solve(new CombatSnapshot("FF", 1, 20, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { e100 }, new[] { ffHand[0] }, ffHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal("FIEND_FIRE", ffSol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal(20, ffSol.RecommendedPlans[0].TotalDamageDealt);

        // 4. X-cost Malaise on 3E reduces enemy Strength by 3 (30 -> 27, then Weak -> floor(27*0.75)=20!)
        var eAtk = new EnemyCombatSnapshot(0, "E", "敌", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(30, 1) });
        var malaise = new CardSnapshot("MALAISE", "萎靡", CardCategory.Skill, -1, true, 0, false,
            CardRoles.Weak | CardRoles.StrengthDown, Dynamics: CardDynamics.Exhaust, RequiresEnemyTarget: true,
            AppliesWeak: 1, AppliesStrengthDown: 1);
        var malSol = TurnPlanSolver.Solve(new CombatSnapshot("MAL", 1, 20, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { eAtk }, Array.Empty<CardSnapshot>(), new[] { malaise }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal(20, malSol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V47_P1_2_ColossusHalvesVulnerableEnemyDamage_AndFlameBarrierCountsReflect()
    {
        var vulnBoss = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 200, MaxHp: 200, Block: 0,
            Vulnerable: 2, AttackHits: new[] { new AttackHitGroup(30, 1) });
        var colHand = new[]
        {
            new CardSnapshot("COLOSSUS", "巨像", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 4, GrantsColossus: true),
            new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
        };
        var colSol = TurnPlanSolver.Solve(new CombatSnapshot("COL", 2, 48, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { vulnBoss }, Array.Empty<CardSnapshot>(), colHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss"));
        Assert.Equal("COLOSSUS", colSol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal(11, colSol.RecommendedPlans[0].ExpectedHpLost); // floor(30*0.5) - 4 = 11

        var bee = new EnemyCombatSnapshot(0, "ENTOMANCER", "蜂群术士", Hp: 150, MaxHp: 150, Block: 0,
            AttackHits: new[] { new AttackHitGroup(3, 7) });
        var fb = new CardSnapshot("FLAME_BARRIER", "火焰屏障", CardCategory.Skill, 2, false, 0, false,
            CardRoles.Block, EffectiveBlock: 12, GainsFlameBarrier: 4);
        var fbSol = TurnPlanSolver.Solve(new CombatSnapshot("FB", 2, 40, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { bee }, Array.Empty<CardSnapshot>(), new[] { fb }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.True(fbSol.RecommendedPlans[0].TotalDamageDealt >= 28);
    }

    [Fact]
    public void V47_P1_3_PersonalHivePenalizesMultiHit_AndRuptureSignatureNoCollision()
    {
        var hiveBoss = new EnemyCombatSnapshot(0, "ENTOMANCER", "蜂群术士", Hp: 120, MaxHp: 120, Block: 0,
            AllPowers: new[] { new PowerInfoSnapshot("PERSONAL_HIVE_POWER", "个人蜂巢", 2, false) });
        var hiveHand = new[]
        {
            new CardSnapshot("SINGLE", "单段重击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10, Hits: 1),
            new CardSnapshot("MULTI", "双段轻击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 5, Hits: 2)
        };
        var normalDraw = Enumerable.Repeat(new CardSnapshot("FILL", "填充", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 15).ToList();
        var hiveSol = TurnPlanSolver.Solve(new CombatSnapshot("HIVE", 2, 35, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { hiveBoss }, normalDraw, hiveHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal("SINGLE", hiveSol.RecommendedPlans[0].Steps[0].CardId);

        // Rupture -> Hemokinesis -> TwinStrike beats Hemokinesis -> Rupture -> TwinStrike (no signature collision!)
        var rupHand = new[]
        {
            new CardSnapshot("RUPTURE", "撕裂", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling),
            new CardSnapshot("HEMOKINESIS", "御血术", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 15, SelfHpLoss: 2),
            new CardSnapshot("TWIN_STRIKE", "双重打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 5, Hits: 2)
        };
        var dummy = new EnemyCombatSnapshot(0, "D", "木桩", Hp: 100, MaxHp: 100, Block: 0);
        var rupSol = TurnPlanSolver.Solve(new CombatSnapshot("RUP", 1, 20, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { dummy }, Array.Empty<CardSnapshot>(), rupHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal("RUPTURE", rupSol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal("HEMOKINESIS", rupSol.RecommendedPlans[0].Steps[1].CardId);
        Assert.Equal("TWIN_STRIKE", rupSol.RecommendedPlans[0].Steps[2].CardId);
    }

    [Fact]
    public void V47_P1_5_RanwidTheElder_AvoidsSacrificingGamblingChip()
    {
        var opts = new[]
        {
            new EventOptionSnapshot(0, "给他稳定血清", "交出一瓶药水换取遗物。", false, false, LostPotionId: "STABLE_SERUM", LostPotionTitle: "稳定血清"),
            new EventOptionSnapshot(1, "给他100金币", "失去100金币换取遗物。", false, false),
            new EventOptionSnapshot(2, "给他赌博筹码", "交出一个遗物换取两个遗物。", false, false, LostRelicId: "GAMBLING_CHIP", LostRelicTitle: "赌博筹码")
        };
        EventAnalysisSummary res = EventAnalyzer.Analyze("长者兰伟德", opts, 60, 80, 200, 18, actIndex: 1);
        Assert.Equal(2, res.RankedOptions[^1].OptionIndex); // Gambling Chip must rank dead last!
        Assert.True(res.RankedOptions[0].Score > res.RankedOptions[^1].Score + 10);
    }

    [Fact]
    public void V47_P2_2_RestSiteUpgrade_ScoresNonWhitelistCostReduction()
    {
        var costReduce = new CardSnapshot("CUSTOM_SKILL", "自定义技", CardCategory.Skill, 2, false, 0, false,
            CardRoles.Block, EffectiveBlock: 10, UpgradeCostDelta: -1);
        var dmgPlus2 = new CardSnapshot("CUSTOM_ATK", "自定义击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, BaseDamage: 8, UpgradeDamageDelta: 2);
        double sCost = RestSiteAnalyzer.ScoreCardForUpgrade(costReduce);
        double sDmg = RestSiteAnalyzer.ScoreCardForUpgrade(dmgPlus2);
        Assert.True(sCost - sDmg >= 20.0, $"Expected cost-reduction ({sCost}) - +2dmg ({sDmg}) >= 20");
    }

    [Fact]
    public void V48_RandomEnemy_SingleEnemyLethalAndMultiEnemyExpectedNoFalseKill()
    {
        var boomerang = new CardSnapshot("SWORD_BOOMERANG", "飞剑回旋镖", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, BaseDamage: 3, Hits: 3, TargetRandomEnemy: true);

        // 1. Single alive 9 HP enemy -> exact deterministic lethal!
        var single = new EnemyCombatSnapshot(0, "BEAST", "仪式兽", Hp: 9, MaxHp: 120, Block: 0);
        CombatSolutionSummary sol1 = TurnPlanSolver.Solve(new CombatSnapshot(
            "RNG_1", 0, 16, 6, 6, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { single },
            Array.Empty<CardSnapshot>(), new[] { boomerang }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Single(sol1.RecommendedPlans[0].Steps);
        Assert.True(sol1.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("SWORD_BOOMERANG", sol1.RecommendedPlans[0].Steps[0].CardId);

        // 2. Two alive 5 HP attacking enemies -> deals expected 9 damage, MUST NOT assume deterministic lethal!
        var e1 = new EnemyCombatSnapshot(0, "E1", "怪1", Hp: 5, MaxHp: 20, Block: 0, AttackHits: new[] { new AttackHitGroup(10, 1) });
        var e2 = new EnemyCombatSnapshot(1, "E2", "怪2", Hp: 5, MaxHp: 20, Block: 0, AttackHits: new[] { new AttackHitGroup(10, 1) });
        CombatSolutionSummary sol2 = TurnPlanSolver.Solve(new CombatSnapshot(
            "RNG_2", 0, 10, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { e1, e2 },
            Array.Empty<CardSnapshot>(), new[] { boomerang }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.False(sol2.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(20, sol2.RecommendedPlans[0].ExpectedHpLost);
        Assert.True(sol2.RecommendedPlans[0].TotalDamageDealt >= 8);
    }

    [Fact]
    public void V48_UnmovablePower_UnscalesPreMultipliedBlockAndStacksWithPaelsLegion()
    {
        var enemy = new EnemyCombatSnapshot(0, "E", "敌", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(21, 1) });

        // UnmovableRemaining=1: Hook pre-multiplied previews are Defend=10 (5*2), Shrug=16 (8*2)
        // Playing Shrug first gives 16 + 5 = 21 (0 HP lost)!
        var hand = new[]
        {
            new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 10),
            new CardSnapshot("SHRUG", "耸肩", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 16)
        };
        CombatSolutionSummary sol = TurnPlanSolver.Solve(new CombatSnapshot(
            "UNMOV_1", 2, 48, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(UnmovableRemaining: 1), new[] { enemy },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal("SHRUG", sol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal(0, sol.RecommendedPlans[0].ExpectedHpLost);

        // Stacking Unmovable(1) + PaelsLegionReady: Hook pre-multiplied 4x -> Shrug=32, Defend=20.
        // Playing Shrug first gives 8*4 + 5 = 37 (0 HP lost vs 37 dmg)!
        var stackHand = new[]
        {
            new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 20),
            new CardSnapshot("SHRUG", "耸肩", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 32)
        };
        var bigEnemy = enemy with { AttackHits = new[] { new AttackHitGroup(37, 1) } };
        CombatSolutionSummary solStack = TurnPlanSolver.Solve(new CombatSnapshot(
            "UNMOV_PAEL", 2, 48, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(UnmovableRemaining: 1, PaelsLegionReady: true), new[] { bigEnemy },
            Array.Empty<CardSnapshot>(), stackHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal("SHRUG", solStack.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal(0, solStack.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V48_PanicButton_OrdersLastInTurn_PenalizesCrossTurnNoBlock_AndDraftPenalty()
    {
        var panic = new CardSnapshot("PANIC_BUTTON", "应急按钮", CardCategory.Skill, 0, false, 0, false,
            CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30, AppliesSelfNoBlockTurns: 2);
        var defend = new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);

        // 1. Same-turn 35 incoming: must play Defend BEFORE PanicButton for 5+30=35 (0 HP lost)!
        var e35 = new EnemyCombatSnapshot(0, "E", "敌", Hp: 150, MaxHp: 150, Block: 0, AttackHits: new[] { new AttackHitGroup(35, 1) });
        var sol35 = TurnPlanSolver.Solve(new CombatSnapshot(
            "PB_35", 2, 48, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { e35 },
            Array.Empty<CardSnapshot>(), new[] { panic, defend }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), RoomTypeTag: "Boss"));
        Assert.Equal("DEFEND", sol35.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal("PANIC_BUTTON", sol35.RecommendedPlans[0].Steps[1].CardId);
        Assert.Equal(0, sol35.RecommendedPlans[0].ExpectedHpLost);

        // 2. Small 4 incoming: refuse to trigger 2-turn NoBlock for 4 HP!
        var e4 = e35 with { AttackHits = new[] { new AttackHitGroup(4, 1) } };
        var sol4 = TurnPlanSolver.Solve(new CombatSnapshot(
            "PB_4", 2, 48, 1, 1, 60, 80, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { e4 },
            Array.Empty<CardSnapshot>(), new[] { panic }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), RoomTypeTag: "Boss"));
        Assert.Empty(sol4.RecommendedPlans[0].Steps);

        // 3. Draft penalty vs identical 0-cost 30-block card without NoBlock downside
        var clean30 = panic with { Id = "CLEAN_30", Title = "干净30甲", AppliesSelfNoBlockTurns = 0 };
        var deck = Enumerable.Repeat(defend, 10).ToList();
        var draft = DraftSynergyRanker.EvaluateAll(deck, new[] { panic, clean30 }, actIndex: 1, 60, 80);
        int sPanic = draft.RankedOptions.First(o => o.CardId == "PANIC_BUTTON").Score;
        int sClean = draft.RankedOptions.First(o => o.CardId == "CLEAN_30").Score;
        Assert.True(sClean - sPanic >= 15, $"Expected Clean30 ({sClean}) - PanicButton ({sPanic}) >= 15");
    }

    [Fact]
    public void V48_GamblersBrewNoEmptyDump_FrailDefendDiscardable_BossT1NoShacklingDump_SpeedPotionRelaxed()
    {
        // 1. Frail-crippled Defend (3 blk) IS discardable (>= 55) even on incoming-damage turns
        var frailDef = new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 3);
        Assert.True(CardSelectionScorer.ScoreForDiscardHand(frailDef, energyNow: 3, incomingDamage: 20) >= 55.0);

        // 2. Act 3 Final Boss R2 with 0 bad cards -> Section L MUST NOT drink Gambler's Brew!
        var goodHand = new[]
        {
            new CardSnapshot("IMPERVIOUS", "巩固", CardCategory.Skill, 2, false, 0, false, CardRoles.Block, EffectiveBlock: 30),
            new CardSnapshot("SHRUG", "耸肩", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 8)
        };
        var queen = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 300, MaxHp: 400, Block: 0, AttackHits: new[] { new AttackHitGroup(7, 1) });
        var brew = new PotionSnapshot("GAMBLERS_BREW", "赌徒特酿", "丢弃任意张牌并抽等量牌。", true, false, Rarity: "Uncommon");
        var brewSnap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 2, 2, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { queen },
            Array.Empty<CardSnapshot>(), goodHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { brew }, IsFinalAct3Boss: true);
        var qDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { queen });
        Assert.False(PotionValueEvaluator.EvaluateAll(brewSnap, Array.Empty<TurnPlanOption>(), qDef, 5.0)[0].ShouldUse);

        // 3. Act 3 Boss R1 non-lethal 7 HP -> MUST NOT dump Shackling Potion (EV=7 < 12 guard)
        var shackling = new PotionSnapshot("SHACKLING_POTION", "镣铐药水", "所有敌人失去7力量。", true, false, IsAoE: true, StrengthDown: 7, Rarity: "Rare");
        var shackleSnap = brewSnap with { RoundNumber = 1, TurnNumber = 1, Potions = new[] { shackling } };
        Assert.False(PotionValueEvaluator.EvaluateAll(shackleSnap, Array.Empty<TurnPlanOption>(), qDef, 5.0)[0].ShouldUse);

        // 4. Boss heavy hit (bestHpLost=12) with Speed Potion saving exactly 4 HP (floor(6*0.75)=4) -> ShouldUse == true
        var speed = new PotionSnapshot("SPEED_POTION", "速度药水", "获得6点敏捷。回合结束失去6点敏捷。", true, false, Dexterity: 6, Rarity: "Common");
        var heavyQueen = queen with { AttackHits = new[] { new AttackHitGroup(12, 1) } };
        var speedHand = new[] { new CardSnapshot("DEFEND", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5) };
        var speedSnap = brewSnap with { PlayerPowers = new PlayerDefensePowers(Frail: 1), Enemies = new[] { heavyQueen }, Hand = speedHand, Potions = new[] { speed } };
        var sDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, speedSnap.PlayerPowers, new[] { heavyQueen });
        Assert.True(PotionValueEvaluator.EvaluateAll(speedSnap, Array.Empty<TurnPlanOption>(), sDef, 5.0)[0].ShouldUse);
    }

    [Fact]
    public void V48_ExhaustHand_ProtectsUppercutAndHemokinesisOverBasicCards()
    {
        var strike = new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6);
        var uppercut = new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.Weak | CardRoles.Vulnerable, BaseDamage: 13, AppliesWeak: 1, AppliesVulnerable: 1);
        var hemo = new CardSnapshot("HEMOKINESIS", "御血术", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, BaseDamage: 15, SelfHpLoss: 2);

        double sStrike = CardSelectionScorer.ScoreForExhaustHand(strike, energyNow: 0);
        double sUpper = CardSelectionScorer.ScoreForExhaustHand(uppercut, energyNow: 0);
        double sHemo = CardSelectionScorer.ScoreForExhaustHand(hemo, energyNow: 0);
        Assert.True(sStrike > sUpper + 50 && sStrike > sHemo + 50);
        Assert.True(sUpper < 0);
    }

    [Fact]
    public void V48_MagiKnightPriorityCaster_AndPersonalHiveAvoidsLowChip()
    {
        // 1. MagiKnight prioritized over equal-HP non-caster
        var magi = new EnemyCombatSnapshot(0, "MAGI_KNIGHT", "法术骑士", Hp: 82, MaxHp: 82, Block: 0);
        var flail = new EnemyCombatSnapshot(1, "FLAIL_KNIGHT", "链枷骑士", Hp: 82, MaxHp: 82, Block: 0);
        var atk = new CardSnapshot("BLUDGEON", "重锤", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);
        var kSol = TurnPlanSolver.Solve(new CombatSnapshot(
            "KNIGHTS_ELITE", 2, 38, 1, 1, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { flail, magi },
            Array.Empty<CardSnapshot>(), new[] { atk }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), RoomTypeTag: "Elite"));
        Assert.Equal(0, kSol.RecommendedPlans[0].Steps[0].TargetEnemyIndex);

        // 2. PersonalHive penalizes low-dmg multi-hit (<8/hit) heavily, while heavy >=16 single hit is exempt
        var hive = new EnemyCombatSnapshot(0, "ENTOMANCER", "蜂群术士", Hp: 150, MaxHp: 150, Block: 0,
            AllPowers: new[] { new PowerInfoSnapshot("PERSONAL_HIVE_POWER", "个人蜂巢", 2, false) });
        var chipMulti = new CardSnapshot("CHIP", "轻击3段", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, Hits: 3);
        var nukeSingle = new CardSnapshot("NUKE", "重击1段", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 18, Hits: 1);
        var hSol = TurnPlanSolver.Solve(new CombatSnapshot(
            "HIVE_TEST", 1, 28, 1, 1, 70, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { hive },
            Array.Empty<CardSnapshot>(), new[] { chipMulti, nukeSingle }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>()));
        Assert.Equal("NUKE", hSol.RecommendedPlans[0].Steps[0].CardId);
    }

    [Fact]
    public void V48_Ascension10_FirstAct3BossNoFireSale_AndA6ShopInflation()
    {
        var bossSnapA10First = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 3, 3, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 300, MaxHp: 400, Block: 0) },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", AscensionLevel: 10, IsFinalAct3Boss: false);
        var bossSnapA10Final = bossSnapA10First with { IsFinalAct3Boss = true };

        double tFirst = PotionValueEvaluator.ComputeUseThreshold(PotionTier.S, bossSnapA10First);
        double tFinal = PotionValueEvaluator.ComputeUseThreshold(PotionTier.S, bossSnapA10Final);
        Assert.True(tFirst > tFinal * 2.0, $"Expected first Act 3 Boss threshold ({tFirst}) > 2x final ({tFinal})");

        // Section L disabled on first Act 3 Boss of A10 DoubleBoss (test at Round 2, before Round 3+ damage-potion race EV kicks in)
        var def0 = new DefenseOutcome(0, 0, 0, 0, 0, 0, 0, 0);
        var rock = new PotionSnapshot("POTION_SHAPED_ROCK", "药水形状的石头", "造成15点伤害。", true, false, Damage: 15, Rarity: "Token");
        var bossR2First = bossSnapA10First with { RoundNumber = 2, TurnNumber = 2, Potions = new[] { rock } };
        var bossR2Final = bossSnapA10Final with { RoundNumber = 2, TurnNumber = 2, Potions = new[] { rock } };
        Assert.False(PotionValueEvaluator.EvaluateAll(bossR2First, Array.Empty<TurnPlanOption>(), def0, 4.0)[0].ShouldUse);
        Assert.True(PotionValueEvaluator.EvaluateAll(bossR2Final, Array.Empty<TurnPlanOption>(), def0, 4.0)[0].ShouldUse);

        // A6 Shop Inflation allows 120g basic removal and 150g curse removal
        var baseDeck = Enumerable.Repeat(new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, BaseDamage: 6), 5)
            .Concat(Enumerable.Repeat(new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, EffectiveBlock: 5), 5))
            .Concat(new[] { new CardSnapshot("SHAME", "羞愧", CardCategory.Curse, -1, false, 0, false) })
            .ToList();
        var items = new[]
        {
            new ShopItemCandidate(0, ShopItemKind.CardRemoval, "REMOVE", "删牌", Cost: 150, IsAffordable: true)
        };
        Assert.Null(ShopAnalyzer.PickNextPurchase(items, baseDeck, gold: 200, actIndex: 1, 70, 80, 0, 3, ascensionLevel: 0));
        Assert.NotNull(ShopAnalyzer.PickNextPurchase(items, baseDeck, gold: 200, actIndex: 1, 70, 80, 0, 3, ascensionLevel: 6));
    }

    [Fact]
    public void V49_TheGambit_FatalOnUnblockedAttack_AvoidedInSolverAndDraft_TriggersSavePotion()
    {
        // 1. HasTheGambit=true, 52 HP, enemy attacks 26, Block=0 -> ExpectedHpLost >= 52 (lethal) and defensive potion triggers!
        var knight = new EnemyCombatSnapshot(0, "FLAIL_KNIGHT", "连枷骑士", Hp: 100, MaxHp: 108, Block: 0,
            AttackHits: new[] { new AttackHitGroup(26, 1) });
        var blockPot = new PotionSnapshot("BLOCK_POTION", "格挡药水", "获得12点格挡。", true, false, Block: 12, Rarity: "Common");
        var gambitActiveSnap = new CombatSnapshot(
            "KNIGHTS_ELITE", 2, 42, 2, 2, 52, 79, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(HasTheGambit: true), new[] { knight },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: new[] { blockPot });
        CombatSolutionSummary gSol = TurnPlanSolver.Solve(gambitActiveSnap);
        Assert.True(gSol.CurrentDefenseIfEndNow.ExactHpLost >= 52,
            $"Expected lethal ExactHpLost (>=52) under TheGambitPower, got {gSol.CurrentDefenseIfEndNow.ExactHpLost}");
        var potDec = PotionValueEvaluator.EvaluateAll(gambitActiveSnap, gSol.RecommendedPlans, gSol.CurrentDefenseIfEndNow, 4.0);
        Assert.True(potDec[0].ShouldUse);

        // 2. Non-lethal fight without Gambit: hand has THE_GAMBIT(0 cost, 50 blk) + DEFEND(1 cost, 5 blk) x2 vs 10 dmg -> MUST refuse THE_GAMBIT!
        var hand = new[]
        {
            new CardSnapshot("THE_GAMBIT", "孤注一掷", CardCategory.Skill, 0, false, 0, false,
                CardRoles.Block, EffectiveBlock: 50),
            new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
                CardRoles.Block, EffectiveBlock: 5),
            new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
                CardRoles.Block, EffectiveBlock: 5)
        };
        var safeSnap = new CombatSnapshot(
            "GAMBIT_AVOID", 1, 20, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { knight with { AttackHits = new[] { new AttackHitGroup(10, 1) } } },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite");
        CombatSolutionSummary avoidSol = TurnPlanSolver.Solve(safeSnap);
        Assert.DoesNotContain(avoidSol.RecommendedPlans[0].Steps, s => s.CardId == "THE_GAMBIT");

        // 3. DraftSynergyRanker heavily penalizes THE_GAMBIT in a normal deck without Barricade/Intangible
        var baseDeck = Enumerable.Repeat(new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6), 5)
            .Concat(Enumerable.Repeat(new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 5))
            .ToList();
        var gambitOffer = new CardSnapshot("THE_GAMBIT", "孤注一掷", CardCategory.Skill, 0, false, 0, false, CardRoles.Block, EffectiveBlock: 50);
        var shrugOffer = new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false, CardRoles.Block | CardRoles.Draw, EffectiveBlock: 8, DrawAmount: 1);
        DraftRecommendationSummary draft = DraftSynergyRanker.EvaluateAll(baseDeck, new[] { gambitOffer, shrugOffer }, actIndex: 1, 65, 80);
        DraftOptionScore gOpt = draft.RankedOptions.First(o => o.CardId == "THE_GAMBIT");
        DraftOptionScore sOpt = draft.RankedOptions.First(o => o.CardId == "SHRUG_IT_OFF");
        Assert.True(gOpt.Score < 50, $"Expected THE_GAMBIT draft score < 50, got {gOpt.Score}");
        Assert.True(gOpt.Score < sOpt.Score, $"Expected THE_GAMBIT ({gOpt.Score}) < SHRUG_IT_OFF ({sOpt.Score})");
    }

    [Fact]
    public void V49_Aeonglass_WitheringPresenceCountdown_StopsBeforeGeneratingWither()
    {
        var aeon = new EnemyCombatSnapshot(0, "AEONGLASS", "永世沙漏", Hp: 200, MaxHp: 535, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) }, WitherCountdown: 1);

        // Alert surfaced for AI Coach
        IReadOnlyList<string> alerts = EnemyTacticsClassifier.SummarizeCombatAlerts(new[] { aeon });
        Assert.Contains(alerts, a => a.Contains("枯萎倒计时1牌"));

        // Player has 10 Block (full-blocking the 10 attack) and only a 0-cost 3-dmg chip card.
        // Playing it drops WitherCountdown 1 -> 0, spawning Wither (3 blockable dmg + -6.5 pollution penalty)!
        var chip = new CardSnapshot("ANGER_CHIP", "轻击", CardCategory.Attack, 0, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 3);
        var snap = new CombatSnapshot(
            "AEONGLASS_BOSS", 2, 48, 1, 1, 60, 80, 10, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { aeon },
            Array.Empty<CardSnapshot>(), new[] { chip }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        Assert.Empty(sol.RecommendedPlans[0].Steps);
        Assert.Equal(0, sol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V49_TestSubject_AdaptableBoss_FirePotionDoesNotClaimFullClearLethal()
    {
        var testSub = new EnemyCombatSnapshot(0, "TEST_SUBJECT", "实验体", Hp: 20, MaxHp: 111, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("ADAPTABLE_POWER", "适应", 1, false) });
        var firePot = new PotionSnapshot("FIRE_POTION", "火焰药水", "造成20点伤害。", true, false, Damage: 20, Rarity: "Common");
        var def = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { testSub });
        var snap = new CombatSnapshot(
            "TEST_SUBJECT_BOSS", 2, 48, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { testSub },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { firePot }, IsFinalAct3Boss: false);

        var decs = PotionValueEvaluator.EvaluateAll(snap, Array.Empty<TurnPlanOption>(), def, 5.0);
        Assert.False(decs[0].ShouldUse);
        Assert.DoesNotContain("直接全清斩杀", decs[0].Reason);
    }

    [Fact]
    public void V50_BloodPotion_LethalSaveAndDamagedHealTriggers()
    {
        var bloodPot = new PotionSnapshot("BLOOD_POTION", "鲜血药水", "回复20%最大生命值。", true, false, Heal: 16, Rarity: "Common");
        var boss = new EnemyCombatSnapshot(0, "AEONGLASS", "永世沙漏", Hp: 200, MaxHp: 535, Block: 0,
            AttackHits: new[] { new AttackHitGroup(40, 1) });

        // 1. Lethal save: 35/80 HP facing 40 dmg -> +16 heal brings HP to 51 > 40 -> MUST drink!
        var lethalDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { boss });
        var lethalSnap = new CombatSnapshot(
            "AEONGLASS_BOSS", 2, 48, 4, 4, 35, 80, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { bloodPot });
        var lethalDec = PotionValueEvaluator.EvaluateAll(lethalSnap, Array.Empty<TurnPlanOption>(), lethalDef, 4.0);
        Assert.True(lethalDec[0].ShouldUse);
        Assert.Contains("回血+16", lethalDec[0].Reason);

        // 2. Non-lethal damaged: 50/80 HP -> EV=16 >= Boss threshold -> drinks!
        var dmgSnap = lethalSnap with { PlayerHp = 50, Enemies = new[] { boss with { AttackHits = new[] { new AttackHitGroup(20, 1) } } } };
        var dmgDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), dmgSnap.Enemies);
        Assert.True(PotionValueEvaluator.EvaluateAll(dmgSnap, Array.Empty<TurnPlanOption>(), dmgDef, 4.0)[0].ShouldUse);

        // 3. Full HP (80/80): effectiveHeal == 0 -> must NOT falsely claim survival save!
        var fullSnap = lethalSnap with { PlayerHp = 80, Enemies = new[] { boss with { AttackHits = new[] { new AttackHitGroup(85, 1) } } } };
        var fullDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), fullSnap.Enemies);
        Assert.False(PotionValueEvaluator.EvaluateAll(fullSnap, Array.Empty<TurnPlanOption>(), fullDef, 4.0)[0].ShouldUse);
    }

    [Fact]
    public void V50_InfestedPrism_TaintedSkillsAndVulnerableAndArtifact()
    {
        var prism = new EnemyCombatSnapshot(0, "INFESTED_PRISM", "感染棱柱", Hp: 120, MaxHp: 171, Block: 0,
            AttackHits: new[] { new AttackHitGroup(6, 3) },
            AllPowers: new[] { new PowerInfoSnapshot("VITAL_SPARK_POWER", "污浊火花", 3, false) });

        // Case A: 6x3 multi-hit with Tainted(3): playing Defend(5 blk) adds +9 dmg (net +4 lost) -> MUST refuse!
        var taintedDef = new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5, TaintedAmount: 3);
        var taintedTrance = new CardSnapshot("BATTLE_TRANCE", "战斗专注", CardCategory.Skill, 0, false, 0, false,
            CardRoles.Draw, DrawAmount: 3, TaintedAmount: 3);
        var snapA = new CombatSnapshot(
            "INFESTED_PRISMS_ELITE", 1, 28, 3, 3, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { prism },
            Array.Empty<CardSnapshot>(), new[] { taintedDef, taintedTrance }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite");
        CombatSolutionSummary solA = TurnPlanSolver.Solve(snapA);
        Assert.Empty(solA.RecommendedPlans[0].Steps);
        Assert.Equal(18, solA.RecommendedPlans[0].ExpectedHpLost);

        // Case B: 25 dmg (pre-multiplied by player Vulnerable=1) with Tainted(6): playing 1 tainted Defend raises hit from 25 -> 34 (+9 vs 5 blk = net +4 lost)!
        var prismVuln = prism with
        {
            AttackHits = new[] { new AttackHitGroup(25, 1) },
            AllPowers = new[] { new PowerInfoSnapshot("VITAL_SPARK_POWER", "污浊火花", 6, false) }
        };
        var taintedDef6 = taintedDef with { TaintedAmount = 6 };
        var dTest = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            5, new PlayerDefensePowers(Vulnerable: 1), new[] { prismVuln }, addedPlayerTainted: 6);
        // approxBase = ceil(25 / 1.5) = 17; (17 + 6) * 1.5 = 34.5 -> floor = 34; 34 - 5 = 29
        Assert.Equal(29, dTest.Outcome.ExactHpLost);

        var snapB = new CombatSnapshot(
            "INFESTED_PRISMS_ELITE", 1, 28, 5, 5, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(Vulnerable: 1), new[] { prismVuln },
            Array.Empty<CardSnapshot>(), new[] { taintedDef6 }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite");
        CombatSolutionSummary solB = TurnPlanSolver.Solve(snapB);
        Assert.Empty(solB.RecommendedPlans[0].Steps);
        Assert.Equal(25, solB.RecommendedPlans[0].ExpectedHpLost);

        // Case C: Player Artifact=1 blocks the first TaintedPower debuff -> playing Defend(5 blk) saves 5 HP (18 -> 13)!
        var snapC = snapA with
        {
            PlayerPowers = new PlayerDefensePowers(Artifact: 1),
            Hand = new[] { taintedDef }
        };
        CombatSolutionSummary solC = TurnPlanSolver.Solve(snapC);
        Assert.Single(solC.RecommendedPlans[0].Steps);
        Assert.Equal(13, solC.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V50_Decimillipede_ReattachPrefersSingleKillControlOverSpreading()
    {
        var reattach = new[] { new PowerInfoSnapshot("REATTACH_POWER", "重连", 1, false) };
        var segs = new[]
        {
            new EnemyCombatSnapshot(0, "DECIMILLIPEDE_SEGMENT_FRONT", "千足虫[前]", Hp: 12, MaxHp: 48, Block: 0,
                AttackHits: new[] { new AttackHitGroup(10, 1) }, AllPowers: reattach),
            new EnemyCombatSnapshot(1, "DECIMILLIPEDE_SEGMENT_MIDDLE", "千足虫[中]", Hp: 45, MaxHp: 50, Block: 0,
                AttackHits: new[] { new AttackHitGroup(10, 1) }, AllPowers: reattach),
            new EnemyCombatSnapshot(2, "DECIMILLIPEDE_SEGMENT_BACK", "千足虫[后]", Hp: 45, MaxHp: 46, Block: 0,
                AttackHits: new[] { new AttackHitGroup(10, 1) }, AllPowers: reattach)
        };
        var atk = new CardSnapshot("HEAVY", "重击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 12);
        var snap = new CombatSnapshot(
            "DECIMILLIPEDE_ELITE", 1, 24, 3, 3, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), segs,
            Array.Empty<CardSnapshot>(), new[] { atk }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite");
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(0, sol.RecommendedPlans[0].Steps[0].TargetEnemyIndex);
        Assert.False(sol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(20, sol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V50_Entomancer_PersonalHiveConvexDrawSaturation()
    {
        var hive = new[] { new PowerInfoSnapshot("PERSONAL_HIVE_POWER", "个人蜂巢", 2, false) };
        var ento = new EnemyCombatSnapshot(0, "ENTOMANCER", "蜂群术士", Hp: 100, MaxHp: 165, Block: 0, AllPowers: hive);
        var smallDraw = Enumerable.Repeat(new CardSnapshot("FILL", "填充", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 6).ToList();
        var thunderclap = new CardSnapshot("THUNDERCLAP", "闪电霹雳", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.AoE | CardRoles.Vulnerable, TargetAllEnemies: true, BaseDamage: 4, AppliesVulnerable: 1);
        var dismantle = new CardSnapshot("DISMANTLE", "拆解", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, Hits: 2);

        // Non-lethal with only 6 cards in draw pile -> refuses low-efficiency multi-hit/chip attacks!
        var snap = new CombatSnapshot(
            "ENTOMANCER_ELITE", 1, 25, 4, 4, 50, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { ento },
            smallDraw, new[] { thunderclap, dismantle }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite");
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Empty(sol.RecommendedPlans[0].Steps);

        // Lethal kill (10 HP) -> penalty exempt, finishes immediately!
        var lethalSnap = snap with { Enemies = new[] { ento with { Hp = 10 } } };
        CombatSolutionSummary lethalSol = TurnPlanSolver.Solve(lethalSnap);
        Assert.True(lethalSol.RecommendedPlans[0].IsFullLethal);
    }

    [Fact]
    public void V50_RouteAnalyzer_Act2DensityNotSaturatedAndHighGoldPrefersShop()
    {
        // Typical 22-card Act 2 deck: 4 Strike, 4 Defend, 1 Curse, 13 mid-tier real cards, 8 relics, A10
        var deck = Enumerable.Repeat(new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6), 4)
            .Concat(Enumerable.Repeat(new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 4))
            .Concat(new[] { new CardSnapshot("ASCENDERS_BANE", "进阶之灾", CardCategory.Curse, -1, false, 0, false) })
            .Concat(Enumerable.Repeat(new CardSnapshot("TWIN_STRIKE", "双重打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 5, Hits: 2), 4))
            .Concat(Enumerable.Repeat(new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false, CardRoles.Block | CardRoles.Draw, EffectiveBlock: 8, DrawAmount: 1), 4))
            .Concat(new[]
            {
                new CardSnapshot("THUNDERCLAP", "闪电霹雳", CardCategory.Attack, 1, false, 0, false, CardRoles.AoE | CardRoles.FrontloadDamage, BaseDamage: 4),
                new CardSnapshot("INFLAME", "燃烧", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, GainsStrength: 2),
                new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Weak | CardRoles.Vulnerable, BaseDamage: 13, AppliesWeak: 1, AppliesVulnerable: 1),
                new CardSnapshot("SECOND_WIND", "重振精神", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
                new CardSnapshot("BATTLE_TRANCE", "战斗专注", CardCategory.Skill, 0, false, 0, false, CardRoles.Draw, DrawAmount: 3)
            })
            .ToList();

        double readiness = RouteAnalyzer.EstimateDeckEliteReadiness(deck, actNumber: 2, relicCount: 8, ascensionLevel: 10);
        Assert.True(readiness >= 0.60 && readiness <= 1.12,
            $"Expected non-saturated Act 2 readiness in [0.60, 1.12], got {readiness:F3}");

        // With 350 gold in Act 2, prefer Shop branch (E1R2S1) over bare 3-Elite (E3R2S0)
        var nodes = new List<MapNodeSnapshot>
        {
            // Branch 0: E -> E -> R -> E -> R
            new(0, 0, RouteNodeKind.Elite, new[] { (0, 1) }),
            new(0, 1, RouteNodeKind.Elite, new[] { (0, 2) }),
            new(0, 2, RouteNodeKind.RestSite, new[] { (0, 3) }),
            new(0, 3, RouteNodeKind.Elite, new[] { (0, 4) }),
            new(0, 4, RouteNodeKind.RestSite, new[] { (1, 5) }),
            // Branch 2: M -> S -> R -> E -> R
            new(2, 0, RouteNodeKind.Monster, new[] { (2, 1) }),
            new(2, 1, RouteNodeKind.Shop, new[] { (2, 2) }),
            new(2, 2, RouteNodeKind.RestSite, new[] { (2, 3) }),
            new(2, 3, RouteNodeKind.Elite, new[] { (2, 4) }),
            new(2, 4, RouteNodeKind.RestSite, new[] { (1, 5) }),
            new(1, 5, RouteNodeKind.Boss, Array.Empty<(int, int)>())
        };
        RouteAnalysisSummary route = RouteAnalyzer.Analyze(
            nodes, new[] { (0, 0), (2, 0) }, actIndex: 1, currentRow: -1,
            playerHp: 68, playerMaxHp: 85, gold: 350, currentDeck: deck, relicCount: 8, ascensionLevel: 10);
        Assert.Equal(2, route.Branches[0].NextCol);
    }

    [Fact]
    public void V51_Entomancer_AntiPacifistStall_PlaysHeavySingleHitsWhileRejectingMultiChip()
    {
        var hive = new[] { new PowerInfoSnapshot("PERSONAL_HIVE_POWER", "个人蜂巢", 3, false) };
        var ento = new EnemyCombatSnapshot(0, "ENTOMANCER", "蜂群术士", Hp: 120, MaxHp: 165, Block: 0, AllPowers: hive);
        Assert.True(EnemyTacticsClassifier.Classify(ento).Has(EnemyTraitFlags.FastScalingRace));

        var smallDraw = Enumerable.Repeat(new CardSnapshot("FILL", "填充", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 5).ToList();
        var bash = new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, true,
            CardRoles.FrontloadDamage | CardRoles.Vulnerable, RequiresEnemyTarget: true, BaseDamage: 10, Hits: 1, AppliesVulnerable: 3);
        var boomerang = new CardSnapshot("SWORD_BOOMERANG", "飞剑回旋镖", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, TargetRandomEnemy: true, BaseDamage: 3, Hits: 3);
        var thunderclap = new CardSnapshot("THUNDERCLAP", "闪电霹雳", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.AoE | CardRoles.Vulnerable, TargetAllEnemies: true, BaseDamage: 4, AppliesVulnerable: 1);

        var snap = new CombatSnapshot(
            "ENTOMANCER_ELITE", 1, 28, 5, 5, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { ento },
            smallDraw, new[] { bash, boomerang, thunderclap }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite");
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        Assert.Contains(sol.RecommendedPlans[0].Steps, s => s.CardId == "BASH");
        Assert.DoesNotContain(sol.RecommendedPlans[0].Steps, s => s.CardId == "SWORD_BOOMERANG");
        Assert.DoesNotContain(sol.RecommendedPlans[0].Steps, s => s.CardId == "THUNDERCLAP");
    }

    [Fact]
    public void V51_EtherealExhaust_FeelNoPainGrantsFreeEndOfTurnBlock()
    {
        var dazed1 = new CardSnapshot("DAZED", "眩晕", CardCategory.Status, -1, false, 0, false, Dynamics: CardDynamics.Ethereal | CardDynamics.Unplayable);
        var dazed2 = new CardSnapshot("DAZED", "眩晕", CardCategory.Status, -1, false, 0, false, Dynamics: CardDynamics.Ethereal | CardDynamics.Unplayable);
        var bane = new CardSnapshot("ASCENDERS_BANE", "进阶之灾", CardCategory.Curse, -1, false, 0, false, Dynamics: CardDynamics.Ethereal | CardDynamics.Unplayable);
        var enemy = new EnemyCombatSnapshot(0, "E", "敌", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(20, 1) });
        var fnp = new[] { new PowerInfoSnapshot("FEEL_NO_PAIN_POWER", "无惧疼痛", 4, false) };

        var snap = new CombatSnapshot(
            "ETH_TEST", 1, 25, 2, 2, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), new[] { dazed1, dazed2, bane }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            AllPlayerPowers: fnp);
        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(12, sol.CurrentDefenseIfEndNow.EffectiveEndBlock);
        Assert.Equal(8, sol.CurrentDefenseIfEndNow.ExactHpLost);

        // FiendFire exhausting all other hand cards must NOT double-count Ethereal cards at turn end!
        var fiendFire = new CardSnapshot("FIEND_FIRE", "恶魔之焰", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, Dynamics: CardDynamics.Exhaust, RequiresEnemyTarget: true,
            BaseDamage: 7, Hits: 3, HitsEqualRemainingHand: true, ExhaustsAllOtherHandCards: true);
        var ffSnap = snap with
        {
            DrawPile = new[]
            {
                new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
                    CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
            },
            Hand = new[] { fiendFire, dazed1, dazed2, bane }
        };
        CombatSolutionSummary ffSol = TurnPlanSolver.Solve(ffSnap);
        // Playing FiendFire exhausts 3 hand cards + itself = 4 cards -> 16 block (NOT 16 + 12 = 28!)
        Assert.Equal(4, ffSol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V51_FruitJuice_DrinksWhenDamagedOrLethalSave()
    {
        var fj = new PotionSnapshot("FRUIT_JUICE", "果汁", "最大生命值+5。", true, false, Rarity: "Rare");
        var enemy = new EnemyCombatSnapshot(0, "E", "敌", Hp: 50, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(13, 1) });

        // 1. Lethal save: 10/80 HP facing 13 dmg -> +5 MaxHP & +5 heal = 15 > 13 -> MUST drink!
        var lethalDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { enemy });
        var lethalSnap = new CombatSnapshot(
            "FJ_TEST", 1, 25, 2, 2, 10, 80, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Potions: new[] { fj }, MaxPotionSlots: 2);
        Assert.True(PotionValueEvaluator.EvaluateAll(lethalSnap, Array.Empty<TurnPlanOption>(), lethalDef, 3.0)[0].ShouldUse);

        // 2. Damaged & non-full belt (51/59, 1/2) -> drinks immediately!
        var dmgSnap = lethalSnap with { PlayerHp = 51, PlayerMaxHp = 59, Enemies = new[] { enemy with { AttackHits = Array.Empty<AttackHitGroup>() } } };
        var def0 = new DefenseOutcome(0, 0, 0, 0, 0, 0, 0, 0);
        Assert.True(PotionValueEvaluator.EvaluateAll(dmgSnap, Array.Empty<TurnPlanOption>(), def0, 3.0)[0].ShouldUse);

        // 3. Full HP & non-full belt (80/80, 1/2) -> holds!
        var fullSnap = dmgSnap with { PlayerHp = 80, PlayerMaxHp = 80 };
        Assert.False(PotionValueEvaluator.EvaluateAll(fullSnap, Array.Empty<TurnPlanOption>(), def0, 3.0)[0].ShouldUse);
    }

    [Fact]
    public void V52_QueenMinionFirePotionLethal_AndF48BossRaceEv()
    {
        var firePot = new PotionSnapshot("FIRE_POTION", "火焰药水", "造成20点伤害。", true, false, Damage: 20, Rarity: "Common");

        // 1. Queen at 18 HP + TorchHeadAmalgam (MINION_POWER) at 150 HP -> Fire Potion triggers full lethal!
        var queen = new EnemyCombatSnapshot(1, "QUEEN", "女王", Hp: 18, MaxHp: 419, Block: 0);
        var amalgam = new EnemyCombatSnapshot(0, "TORCH_HEAD_AMALGAM", "火炬头缝合怪", Hp: 150, MaxHp: 211, Block: 0,
            AttackHits: new[] { new AttackHitGroup(25, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("MINION_POWER", "随从", 1, false) });
        var qDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { amalgam, queen });
        var qSnap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 48, 6, 6, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { amalgam, queen },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss", Potions: new[] { firePot }, IsFinalAct3Boss: false);
        var qDec = PotionValueEvaluator.EvaluateAll(qSnap, Array.Empty<TurnPlanOption>(), qDef, 3.0);
        Assert.True(qDec[0].ShouldUse);
        Assert.Contains("全清斩杀", qDec[0].Reason);

        // 2. Act 3 Boss #1 (F48, IsFinalAct3Boss=false), Aeonglass 250 HP, Round 4 -> race EV triggers Fire Potion!
        var aeon = new EnemyCombatSnapshot(0, "AEONGLASS", "永世沙漏", Hp: 250, MaxHp: 535, Block: 0,
            AttackHits: new[] { new AttackHitGroup(26, 1) });
        var aDef = CombatDamageCalculator.SimulateEndOfTurnDefense(0, new PlayerDefensePowers(), new[] { aeon });
        var aSnap = qSnap with { EncounterId = "AEONGLASS_BOSS", RoundNumber = 4, TurnNumber = 4, Enemies = new[] { aeon } };
        var aDec = PotionValueEvaluator.EvaluateAll(aSnap, Array.Empty<TurnPlanOption>(), aDef, 4.0);
        Assert.True(aDec[0].ShouldUse);
        Assert.Contains("竞速", aDec[0].Reason);
    }

    [Fact]
    public void V52_EventAnalyzer_TabletOfTruth_RejectsRepeatedMaxHpLoss()
    {
        // Read #1: -3 MaxHP + Upgrade random card at 80 MaxHP -> should beat Leave (50)
        var r1Opts = new[]
        {
            new EventOptionSnapshot(0, "解读", "失去3点最大生命。升级一张牌。", false, false),
            new EventOptionSnapshot(1, "离开", "离开。", false, false)
        };
        var r1 = EventAnalyzer.Analyze("真相石碑", r1Opts, 80, 80, 100, 12, actIndex: 0);
        Assert.True(r1.RankedOptions.First(o => o.OptionIndex == 0).Score > 50);

        // Read #2: -6 MaxHP at 77 MaxHP -> must fall below Leave (50)
        var r2Opts = new[]
        {
            new EventOptionSnapshot(0, "继续解读", "失去6点最大生命。升级一张牌。", false, false),
            new EventOptionSnapshot(1, "放弃", "离开。", false, false)
        };
        var r2 = EventAnalyzer.Analyze("真相石碑", r2Opts, 77, 77, 100, 12, actIndex: 0);
        Assert.True(r2.RankedOptions.First(o => o.OptionIndex == 0).Score < 50,
            $"Expected Read #2 (-6 MaxHP) < 50, got {r2.RankedOptions.First(o => o.OptionIndex == 0).Score}");

        // Read #3: -12 MaxHP at 71 MaxHP -> heavily rejected
        var r3Opts = new[]
        {
            new EventOptionSnapshot(0, "继续解读", "失去12点最大生命。升级一张牌。", false, false),
            new EventOptionSnapshot(1, "放弃", "离开。", false, false)
        };
        var r3 = EventAnalyzer.Analyze("真相石碑", r3Opts, 71, 71, 100, 12, actIndex: 0);
        Assert.True(r3.RankedOptions.First(o => o.OptionIndex == 0).Score < 35);
    }

    [Fact]
    public void V52_DraftSynergyRanker_GatesNakedBodySlamAndWeakRupture_TightensAct1LateSkip()
    {
        // 17-card Act 1 deck with 5 real attacks, 0 Barricade/Entrench/high-block bursts, 1 self-HP trigger
        var deck = Enumerable.Repeat(new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6), 4)
            .Concat(Enumerable.Repeat(new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 4))
            .Concat(Enumerable.Repeat(new CardSnapshot("TWIN_STRIKE", "双重打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 5, Hits: 2), 4))
            .Concat(new[]
            {
                new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Weak | CardRoles.Vulnerable, BaseDamage: 13, AppliesWeak: 1, AppliesVulnerable: 1),
                new CardSnapshot("HEMOKINESIS", "御血术", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 15, SelfHpLoss: 2),
                new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false, CardRoles.Block | CardRoles.Draw, EffectiveBlock: 8, DrawAmount: 1),
                new CardSnapshot("BASH", "痛击", CardCategory.Attack, 2, false, 0, true, CardRoles.FrontloadDamage | CardRoles.Vulnerable, BaseDamage: 10, AppliesVulnerable: 3),
                new CardSnapshot("THUNDERCLAP", "闪电霹雳", CardCategory.Attack, 1, false, 0, false, CardRoles.AoE | CardRoles.FrontloadDamage, BaseDamage: 4)
            })
            .ToList();

        var bodySlam = new CardSnapshot("BODY_SLAM", "全身撞击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, DamageEqualsCurrentBlock: true);
        var rupture = new CardSnapshot("RUPTURE", "撕裂", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling);
        var anger = new CardSnapshot("ANGER", "愤怒", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6);
        var armaments = new CardSnapshot("ARMAMENTS", "武装", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5, UpgradesOneHand: true);
        var burningPact = new CardSnapshot("BURNING_PACT", "燃烧契约", CardCategory.Skill, 1, false, 0, false, CardRoles.Draw | CardRoles.ExhaustSynergy, DrawAmount: 2, ExhaustsSelectedHandCards: 1);

        var eval = DraftSynergyRanker.EvaluateAll(deck, new[] { bodySlam, rupture, anger, armaments, burningPact }, actIndex: 0, 70, 80);
        int skip = eval.RankedOptions.First(o => o.IsSkip).Score;
        int bs = eval.RankedOptions.First(o => o.CardId == "BODY_SLAM").Score;
        int rup = eval.RankedOptions.First(o => o.CardId == "RUPTURE").Score;
        int ang = eval.RankedOptions.First(o => o.CardId == "ANGER").Score;
        int arm = eval.RankedOptions.First(o => o.CardId == "ARMAMENTS").Score;
        int bp = eval.RankedOptions.First(o => o.CardId == "BURNING_PACT").Score;

        Assert.True(skip >= 58, $"Expected tightened Act 1 late skip >= 58, got {skip}");
        Assert.True(bs < skip, $"Expected naked BODY_SLAM ({bs}) < SKIP ({skip})");
        Assert.True(rup < skip, $"Expected weak RUPTURE ({rup}) < SKIP ({skip})");
        Assert.True(ang < skip && arm < skip, $"Expected ANGER ({ang}) and ARMAMENTS ({arm}) < SKIP ({skip})");
        Assert.True(bp > skip, $"Expected BURNING_PACT ({bp}) > SKIP ({skip})");
    }

    [Fact]
    public void V52_RelicEvaluator_BlessedAntlerAndSpikedGauntletsBeatSignetRingInAct3()
    {
        var deck = Enumerable.Repeat(new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6), 5)
            .Concat(Enumerable.Repeat(new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 5))
            .ToList();

        int antler = RelicEvaluator.ScoreRelic("BLESSED_ANTLER", "赐福鹿角", "每回合开始获得1点能量。第一回合洗入3张眩晕。", deck, actIndex: 2, 70, 80, currentMaxEnergy: 3);
        int gauntlets = RelicEvaluator.ScoreRelic("SPIKED_GAUNTLETS", "尖刺护手", "每回合开始获得1点能量。能力牌费用+1。", deck, actIndex: 2, 70, 80, currentMaxEnergy: 3);
        int ring = RelicEvaluator.ScoreRelic("SIGNET_RING", "印章戒指", "获得888金币。", deck, actIndex: 2, 70, 80, currentMaxEnergy: 3);
        int looming = RelicEvaluator.ScoreRelic("LOOMING_FRUIT", "逼近之果", "获得31最大生命。", deck, actIndex: 2, 70, 80, currentMaxEnergy: 3);

        // V54 recalibration from 212-run A10 holdout: downside energy relics are scored conservatively below LOOMING_FRUIT / SIGNET_RING
        Assert.Equal(64, antler);
        Assert.Equal(78, gauntlets);
        Assert.True(looming > antler && looming > gauntlets, $"Expected LOOMING_FRUIT ({looming}) > BLESSED_ANTLER ({antler}) & SPIKED_GAUNTLETS ({gauntlets})");
        Assert.True(ring > antler && ring > gauntlets, $"Expected SIGNET_RING ({ring}) > BLESSED_ANTLER ({antler}) & SPIKED_GAUNTLETS ({gauntlets})");

        // Through EventAnalyzer (Ancient choice) — no double-counting SignetRing gold or relic downsides
        var opts = new[]
        {
            new EventOptionSnapshot(0, "赐福鹿角", "获得1点能量。第一回合洗入3张眩晕。", false, false, RelicId: "BLESSED_ANTLER", RelicTitle: "赐福鹿角"),
            new EventOptionSnapshot(1, "尖刺护手", "获得1点能量。能力牌费用+1。", false, false, RelicId: "SPIKED_GAUNTLETS", RelicTitle: "尖刺护手"),
            new EventOptionSnapshot(2, "逼近之果", "获得31最大生命。", false, false, RelicId: "LOOMING_FRUIT", RelicTitle: "逼近之果")
        };
        var ev = EventAnalyzer.Analyze("先古赐福", opts, 70, 80, 100, 18, actIndex: 2, deck, currentMaxEnergy: 3);
        Assert.Equal(2, ev.RankedOptions[0].OptionIndex);
    }

    [Fact]
    public void V52_RouteAnalyzer_Act3TailPreservesHpOverElites()
    {
        var nodes = new List<MapNodeSnapshot>
        {
            new(0, 12, RouteNodeKind.Elite, new[] { (0, 13) }),
            new(0, 13, RouteNodeKind.Monster, new[] { (1, 14) }),
            new(2, 12, RouteNodeKind.RestSite, new[] { (2, 13) }),
            new(2, 13, RouteNodeKind.Shop, new[] { (1, 14) }),
            new(1, 14, RouteNodeKind.Boss, Array.Empty<(int, int)>())
        };
        var route = RouteAnalyzer.Analyze(
            nodes, new[] { (0, 12), (2, 12) }, actIndex: 2, currentRow: 11,
            playerHp: 60, playerMaxHp: 80, gold: 260, ascensionLevel: 10);
        Assert.Equal(2, route.Branches[0].NextCol);
    }

    [Fact]
    public void V52_CrimsonMantle_NextTurnUnblockableSelfDamage()
    {
        var enemy = new EnemyCombatSnapshot(0, "TEST_SUBJECT", "实验体", Hp: 150, MaxHp: 212, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });

        // 1. Block 20 fully blocks enemy 10 dmg, BUT CrimsonMantleSelfDamage=3 still deals 3 unblockable HP loss next turn
        //    and MUST NOT trigger TheGambitPower instant kill!
        var detail = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            20, new PlayerDefensePowers(HasTheGambit: true, CrimsonMantleSelfDamage: 3), new[] { enemy });
        Assert.Equal(3, detail.Outcome.ExactHpLost);
        Assert.Equal(0, detail.UnblockedAttackDamage);

        // 2. When enemy is killed this turn, CrimsonMantle next-turn self-damage does NOT trigger!
        var lethalDetail = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            0, new PlayerDefensePowers(CrimsonMantleSelfDamage: 3), new[] { enemy with { Hp = 0 } });
        Assert.Equal(0, lethalDetail.Outcome.ExactHpLost);
    }

    [Fact]
    public void V53_ExhaustHand_VetoesBurningLastDamageCardInCombat()
    {
        var pommelStrike = new CardSnapshot(
            "POMMEL_STRIKE", "剑柄打击+", CardCategory.Attack, 1, false, 0, true,
            CardRoles.FrontloadDamage | CardRoles.Draw, RequiresEnemyTarget: true, BaseDamage: 10, DrawAmount: 2);
        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var burningPact = new CardSnapshot(
            "BURNING_PACT", "燃烧契约+", CardCategory.Skill, 1, false, 0, true,
            CardRoles.Draw, DrawAmount: 3, ExhaustsSelectedHandCards: 1);

        // Hard veto when exhausting the sole remaining damage source while enemies are alive
        double lastAtkScore = CardSelectionScorer.ScoreForExhaustHand(
            pommelStrike, energyNow: 1, totalCombatDamageCards: 1, enemiesAlive: true);
        double defendScore = CardSelectionScorer.ScoreForExhaustHand(
            defend, energyNow: 1, totalCombatDamageCards: 1, enemiesAlive: true);
        Assert.True(lastAtkScore <= -900.0, $"Expected last damage card veto <= -900, got {lastAtkScore}");
        Assert.True(defendScore > lastAtkScore, $"Expected DEFEND ({defendScore}) > last attack ({lastAtkScore})");

        // Solver must NOT play BURNING_PACT+ when POMMEL_STRIKE+ is the only damage source in combat and enemy lives
        var enemy = new EnemyCombatSnapshot(0, "KAISER_CRAB", "帝皇蟹", Hp: 16, MaxHp: 219, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var snap = new CombatSnapshot(
            "KAISER_CRAB_BOSS", ActIndex: 1, Floor: 33, RoundNumber: 3, TurnNumber: 3,
            PlayerHp: 90, PlayerMaxHp: 97, PlayerBlock: 0, Energy: 1, MaxEnergy: 3, Stars: 0,
            BaseDrawPerTurn: 5, PlayerPowers: new PlayerDefensePowers(),
            Enemies: new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { burningPact, pommelStrike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        var sol = TurnPlanSolver.Solve(snap);
        var topPlan = sol.RecommendedPlans.FirstOrDefault();
        Assert.NotNull(topPlan);
        Assert.DoesNotContain(topPlan!.Steps, s => s.CardId == "BURNING_PACT");
    }

    [Fact]
    public void V53_MeatOnTheBone_GatesPostCombatHealAtHalfMaxHp()
    {
        var relics = new[]
        {
            new RelicSnapshot("BURNING_BLOOD", "燃烧之血", "战斗结束时回复6点生命。"),
            new RelicSnapshot("MEAT_ON_THE_BONE", "带骨肉", "若战斗结束时你的生命值低于或等于50%，回复12点生命。")
        };

        // threshold = (int)(85 * 0.50m) = 42
        Assert.Equal(6, CombatDamageCalculator.EstimatePostCombatHeal(relics, currentHp: 75, maxHp: 85));
        Assert.Equal(6, CombatDamageCalculator.EstimatePostCombatHeal(relics, currentHp: 43, maxHp: 85));
        Assert.Equal(18, CombatDamageCalculator.EstimatePostCombatHeal(relics, currentHp: 42, maxHp: 85));
        Assert.Equal(18, CombatDamageCalculator.EstimatePostCombatHeal(relics, currentHp: 10, maxHp: 85));

        // Exact post-combat win resolution
        Assert.Equal(6, CombatDamageCalculator.ResolveEffectivePostCombatHealOnWin(relics, currentHpAfterCombat: 81, playerMaxHp: 85, predictedPreHealHp: 75));
        Assert.Equal(18, CombatDamageCalculator.ResolveEffectivePostCombatHealOnWin(relics, currentHpAfterCombat: 52, playerMaxHp: 85, predictedPreHealHp: 34));
        // Ambiguous band: preHealNoMeat = 50 (>42), preHealWithMeat = 38 (<=42) -> tie-break via predictedPreHealHp
        Assert.Equal(18, CombatDamageCalculator.ResolveEffectivePostCombatHealOnWin(relics, currentHpAfterCombat: 56, playerMaxHp: 85, predictedPreHealHp: 38));
        Assert.Equal(6, CombatDamageCalculator.ResolveEffectivePostCombatHealOnWin(relics, currentHpAfterCombat: 56, playerMaxHp: 85, predictedPreHealHp: 50));
    }

    [Fact]
    public void V53_MeatOnTheBone_NoFakeFreeHealBufferAboveHalfHp()
    {
        var meatOnly = new[]
        {
            new RelicSnapshot("MEAT_ON_THE_BONE", "带骨肉", "若战斗结束时你的生命值低于或等于50%，回复12点生命。")
        };
        int healAboveHalf = CombatDamageCalculator.EstimatePostCombatHeal(meatOnly, currentHp: 75, maxHp: 85);
        Assert.Equal(0, healAboveHalf);

        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, true,
            CardRoles.Block, EffectiveBlock: 5);
        var enemy = new EnemyCombatSnapshot(0, "CULTIST", "邪教徒", Hp: 5, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(5, 1) });
        var snap = new CombatSnapshot(
            "CULTIST_NORMAL", ActIndex: 0, Floor: 5, RoundNumber: 3, TurnNumber: 3,
            PlayerHp: 75, PlayerMaxHp: 85, PlayerBlock: 0, Energy: 1, MaxEnergy: 3, Stars: 0,
            BaseDrawPerTurn: 5, PlayerPowers: new PlayerDefensePowers(),
            Enemies: new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { defend },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Monster",
            Relics: meatOnly,
            PostCombatHeal: healAboveHalf);

        var sol = TurnPlanSolver.Solve(snap);
        var topPlan = sol.RecommendedPlans.FirstOrDefault();
        Assert.NotNull(topPlan);
        Assert.Contains(topPlan!.Steps, s => s.CardId == "DEFEND_IRONCLAD");
        Assert.Equal(0, topPlan.ExpectedHpLost);
    }

    [Fact]
    public void V54_AncientRelics_DownsideRelicsRecalibrated_AndEventAnalyzerNoDoubleCount()
    {
        var baseDeck = Enumerable.Repeat(new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6), 5)
            .Concat(Enumerable.Repeat(new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 5))
            .ToList();
        var fnpDeck = baseDeck.Append(new CardSnapshot("FEEL_NO_PAIN", "无惧疼痛", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling)).ToList();
        var power2Deck = fnpDeck.Append(new CardSnapshot("INFLAME", "燃烧", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling)).ToList();
        var power3Deck = power2Deck.Append(new CardSnapshot("BARRICADE", "壁垒", CardCategory.Power, 3, false, 0, false, CardRoles.BuffScaling)).ToList();

        Assert.Equal(64, RelicEvaluator.ScoreRelic("BLESSED_ANTLER", "赐福鹿角", "每回合开始获得1点能量。第一回合洗入3张眩晕。", baseDeck, 1, 70, 80));
        Assert.Equal(76, RelicEvaluator.ScoreRelic("BLESSED_ANTLER", "赐福鹿角", "每回合开始获得1点能量。第一回合洗入3张眩晕。", fnpDeck, 1, 70, 80));

        Assert.Equal(78, RelicEvaluator.ScoreRelic("SPIKED_GAUNTLETS", "尖刺护手", "能力牌费用+1", baseDeck, 1, 70, 80));
        Assert.Equal(72, RelicEvaluator.ScoreRelic("SPIKED_GAUNTLETS", "尖刺护手", "能力牌费用+1", fnpDeck, 1, 70, 80));
        Assert.Equal(64, RelicEvaluator.ScoreRelic("SPIKED_GAUNTLETS", "尖刺护手", "能力牌费用+1", power2Deck, 1, 70, 80));
        Assert.Equal(52, RelicEvaluator.ScoreRelic("SPIKED_GAUNTLETS", "尖刺护手", "能力牌费用+1", power3Deck, 1, 70, 80));

        Assert.Equal(68, RelicEvaluator.ScoreRelic("PUMPKIN_CANDLE", "南瓜蜡烛", "前5场战斗+1能量", baseDeck, 1, 70, 80));
        Assert.Equal(72, RelicEvaluator.ScoreRelic("PAELS_TOOTH", "佩尔之牙", "移除5张可升级牌，每场战斗后升级1张返回", baseDeck, 1, 70, 80));

        int claws = RelicEvaluator.ScoreRelic("CLAWS", "利爪", "变化最多6张牌为爪击", baseDeck, 1, 70, 80);
        int looming = RelicEvaluator.ScoreRelic("LOOMING_FRUIT", "逼近之果", "最大生命+31", baseDeck, 1, 70, 80);
        int cookie = RelicEvaluator.ScoreRelic("YUMMY_COOKIE", "美味曲奇", "升级4张牌", baseDeck, 1, 70, 80);
        int hug = RelicEvaluator.ScoreRelic("BIIIG_HUG", "大大拥抱", "移除4张牌", baseDeck, 1, 70, 80);
        int paelsBlood = RelicEvaluator.ScoreRelic("PAELS_BLOOD", "佩尔之血", "每回合多抽1张牌", baseDeck, 1, 70, 80);
        int paelsClaw = RelicEvaluator.ScoreRelic("PAELS_CLAW", "佩尔之爪", "附魔黏糊", baseDeck, 1, 70, 80);

        Assert.True(claws > 78);
        Assert.True(looming > 64);
        Assert.True(cookie > 68 && hug > 68);
        Assert.True(paelsBlood > 72 && paelsClaw > 72);

        // EventAnalyzer must NOT double-count Pael's Tooth remove/upgrade text into 99
        var paelOpts = new[]
        {
            new EventOptionSnapshot(0, "佩尔之牙", "移除5张可升级牌，每场战斗后升级1张返回", false, false, RelicId: "PAELS_TOOTH", RelicTitle: "佩尔之牙"),
            new EventOptionSnapshot(1, "佩尔之血", "每回合多抽1张牌", false, false, RelicId: "PAELS_BLOOD", RelicTitle: "佩尔之血")
        };
        var paelEv = EventAnalyzer.Analyze("佩尔", paelOpts, 70, 80, 100, 18, actIndex: 1, baseDeck);
        Assert.Equal(1, paelEv.RankedOptions[0].OptionIndex);
        Assert.True(paelEv.RankedOptions.First(o => o.OptionIndex == 0).Score < 80,
            $"PAELS_TOOTH should not double-count remove/upgrade text, got {paelEv.RankedOptions.First(o => o.OptionIndex == 0).Score}");

        // RestSiteAnalyzer prioritizes KINDLE over SMITH when candle is extinguished before Boss
        var restOpts = new[]
        {
            new RestSiteOptionSnapshot("HEAL", "休息", "回复生命", true),
            new RestSiteOptionSnapshot("SMITH", "锻造", "升级卡牌", true),
            new RestSiteOptionSnapshot("KINDLE", "重燃", "重燃南瓜蜡烛+5场", true)
        };
        var upgradables = new[]
        {
            new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Vulnerable | CardRoles.Weak, BaseDamage: 13)
        };
        var restSummary = RestSiteAnalyzer.Analyze(restOpts, upgradables, 75, 80, actIndex: 2, bossSoon: true, pumpkinCandleCharges: 0);
        Assert.Equal("KINDLE", restSummary.RankedOptions[0].OptionId);
    }

    [Fact]
    public void V54_FiendFire_AvoidsBurningCoreHandInLongBossFight_AllowsLethalAndJunkHand()
    {
        var fiendFire = new CardSnapshot("FIEND_FIRE", "恶魔之焰", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, Dynamics: CardDynamics.Exhaust, RequiresEnemyTarget: true,
            BaseDamage: 7, Hits: 3, HitsEqualRemainingHand: true, ExhaustsAllOtherHandCards: true);
        var inflame = new CardSnapshot("INFLAME", "燃烧", CardCategory.Power, 1, false, 0, false,
            CardRoles.BuffScaling, GainsStrength: 2);
        var barricade = new CardSnapshot("BARRICADE", "壁垒", CardCategory.Power, 3, false, 0, false,
            CardRoles.BuffScaling);
        var shrug = new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block | CardRoles.Draw, EffectiveBlock: 8, DrawAmount: 1);
        var uppercut = new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.Weak | CardRoles.Vulnerable, RequiresEnemyTarget: true,
            BaseDamage: 13, AppliesWeak: 1, AppliesVulnerable: 1);
        var dazed = new CardSnapshot("DAZED", "眩晕", CardCategory.Status, -1, false, 0, false,
            Dynamics: CardDynamics.Ethereal | CardDynamics.Unplayable);
        var burn = new CardSnapshot("BURN", "灼伤", CardCategory.Status, -1, false, 0, false,
            Dynamics: CardDynamics.Unplayable, EndOfTurnSelfDamage: 2);
        var strike = new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var spareDraw = new[] { strike, strike };

        var testSubject = new EnemyCombatSnapshot(0, "TEST_SUBJECT_BOSS", "实验体", Hp: 212, MaxHp: 212, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("ADAPTABLE", "适应", 1, false) });

        // Case A: Long multi-phase Boss T1 with core Powers & cards -> must NOT blindly Fiend Fire
        var caseASnap = new CombatSnapshot("TEST_SUBJECT_BOSS", 2, 48, 1, 1, 80, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { testSubject }, spareDraw,
            new[] { fiendFire, inflame, barricade, shrug, uppercut },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), RoomTypeTag: "Boss");
        var caseASol = TurnPlanSolver.Solve(caseASnap);
        Assert.DoesNotContain(caseASol.RecommendedPlans[0].Steps, s => s.CardId == "FIEND_FIRE");

        // Case B: Junk hand on Boss T1 -> Fiend Fire clears junk and deals strong burst
        var caseBSnap = new CombatSnapshot("TEST_SUBJECT_BOSS", 2, 48, 1, 1, 80, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { testSubject }, spareDraw,
            new[] { fiendFire, dazed, dazed, burn, strike },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), RoomTypeTag: "Boss");
        var caseBSol = TurnPlanSolver.Solve(caseBSnap);
        Assert.Contains(caseBSol.RecommendedPlans[0].Steps, s => s.CardId == "FIEND_FIRE");

        // Case C: Full lethal on low-HP Boss -> Fiend Fire executes lethal even with core Powers in hand
        var lowBoss = testSubject with { Hp = 20, MaxHp = 212, AllPowers = Array.Empty<PowerInfoSnapshot>() };
        var caseCSnap = caseASnap with { Enemies = new[] { lowBoss }, Hand = new[] { fiendFire, inflame, barricade, uppercut } };
        var caseCSol = TurnPlanSolver.Solve(caseCSnap);
        Assert.True(caseCSol.RecommendedPlans[0].IsFullLethal);
        Assert.Contains(caseCSol.RecommendedPlans[0].Steps, s => s.CardId == "FIEND_FIRE");
    }

    [Fact]
    public void V54_ConstrictPower_DealsUnpoweredEndOfTurnDamage_ClearedOnApplierDeath()
    {
        var strangler = new EnemyCombatSnapshot(0, "SLITHERING_STRANGLER", "滑行绞杀者", Hp: 80, MaxHp: 80, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>());
        var powers = new PlayerDefensePowers(HasTheGambit: true, Constrict: 10, ConstrictApplierIndex: 0);

        // Applier alive: 10 unpowered constrict vs 4 block -> 6 HP lost, Osty does NOT absorb, TheGambit NOT triggered
        var aliveDetail = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            currentBlock: 4, powers, new[] { strangler }, ostyHp: 30);
        Assert.Equal(6, aliveDetail.Outcome.ExactHpLost);
        Assert.Equal(0, aliveDetail.Outcome.OstyHpAbsorbed);
        Assert.Equal(0, aliveDetail.UnblockedAttackDamage);

        // Applier killed this turn: Constrict removed immediately -> 0 HP lost
        var deadDetail = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            currentBlock: 0, powers, new[] { strangler },
            deadEnemyIndices: new HashSet<int> { 0 });
        Assert.Equal(0, deadDetail.Outcome.ExactHpLost);
    }

    [Fact]
    public void V55_Clairvoyant_ExactDrawLethal_AndZeroCheatDefaultUnaffected()
    {
        var shrug = new CardSnapshot(
            "SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block | CardRoles.Draw, DrawAmount: 1, EffectiveBlock: 8);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var bludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);
        var enemy = new EnemyCombatSnapshot(0, "CULTIST", "邪教徒", Hp: 25, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) });

        var baseSnap = new CombatSnapshot(
            "DRAW_LETHAL", 1, 10, 1, 1, 60, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: new[] { bludgeon },
            Hand: new[] { shrug, strike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: false,
            ClairvoyantDrawStream: new[] { bludgeon });

        // Zero-cheat default: must NOT peek into ClairvoyantDrawStream
        var blindSol = TurnPlanSolver.Solve(baseSnap);
        Assert.False(blindSol.RecommendedPlans[0].IsFullLethal);

        // Clairvoyant mode: draws BLUDGEON via SHRUG_IT_OFF and plays it for exact full lethal
        var clairSol = TurnPlanSolver.Solve(baseSnap with { ClairvoyantMode = true });
        var top = clairSol.RecommendedPlans[0];
        Assert.True(top.IsFullLethal);
        Assert.Equal("SHRUG_IT_OFF", top.Steps[0].CardId);
        Assert.Equal("BLUDGEON", top.Steps[1].CardId);
    }

    [Fact]
    public void V55_Clairvoyant_DarkEmbraceExhaustChainDrawsAndPlaysKeyCard()
    {
        var trueGritPlus = new CardSnapshot(
            "TRUE_GRIT", "坚韧+", CardCategory.Skill, 1, false, 0, true,
            CardRoles.Block, EffectiveBlock: 9, ExhaustsSelectedHandCards: 1);
        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var impervious = new CardSnapshot(
            "IMPERVIOUS", "岿然不动", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30);
        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "奴隶主", Hp: 60, MaxHp: 60, Block: 0,
            AttackHits: new[] { new AttackHitGroup(30, 1) },
            NextTurnAttackHits: Array.Empty<AttackHitGroup>(),
            HasNextTurnPrediction: true);

        var snap = new CombatSnapshot(
            "DE_CHAIN", 1, 12, 2, 2, 50, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(DarkEmbrace: 1),
            new[] { enemy },
            DrawPile: new[] { impervious },
            Hand: new[] { trueGritPlus, defend },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            AllPlayerPowers: new[] { new PowerInfoSnapshot("DARK_EMBRACE_POWER", "黑暗之拥", 1, false) },
            ClairvoyantMode: true,
            ClairvoyantDrawStream: new[] { impervious });

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.Equal(0, top.ExpectedHpLost);
        Assert.Equal("TRUE_GRIT", top.Steps[0].CardId);
        Assert.Equal("IMPERVIOUS", top.Steps[1].CardId);
    }

    [Fact]
    public void V55_Clairvoyant_RandomTargetExactLethalOnQueenWithMinion()
    {
        var queen = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 12, MaxHp: 419, Block: 0,
            AttackHits: new[] { new AttackHitGroup(20, 1) });
        var minion = new EnemyCombatSnapshot(1, "TORCH_HEAD_AMALGAM", "火把头缝合怪", Hp: 90, MaxHp: 90, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) },
            IsMinion: true,
            AllPowers: new[] { new PowerInfoSnapshot("MINION_POWER", "随从", 1, false) });
        var swordBoomerangPlus = new CardSnapshot(
            "SWORD_BOOMERANG", "剑刃风暴+", CardCategory.Attack, 1, false, 0, true,
            CardRoles.FrontloadDamage, BaseDamage: 3, Hits: 4, TargetRandomEnemy: true);

        var snap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 49, 5, 5, 40, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(),
            new[] { queen, minion },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { swordBoomerangPlus },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            ClairvoyantMode: false,
            ClairvoyantRandomTargetIndices: new[] { 0, 0, 0, 0 });

        // Standard mode must stay conservative and NOT assume all 4 hits land on Queen
        var blindSol = TurnPlanSolver.Solve(snap);
        Assert.False(blindSol.RecommendedPlans[0].IsFullLethal);

        // Clairvoyant mode knows all 4 random hits land on Queen (idx 0) -> kills Queen, ignores Minion -> full lethal!
        var clairSol = TurnPlanSolver.Solve(snap with { ClairvoyantMode = true });
        var top = clairSol.RecommendedPlans[0];
        Assert.True(top.IsFullLethal);
        Assert.Equal(0, top.ExpectedHpLost);
    }

    [Fact]
    public void V56_TwoTurnClairvoyant_HeadbuttRescuesNextTurnHeavyHit()
    {
        var headbutt = new CardSnapshot(
            "HEADBUTT", "头槌", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 9);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var impervious = new CardSnapshot(
            "IMPERVIOUS", "岿然不动", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30);
        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);

        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "监工", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            NextTurnAttackHits: new[] { new AttackHitGroup(40, 1) },
            HasNextTurnPrediction: true);

        var drawStream = new[] { defend, defend, defend, defend, strike };
        var snap = new CombatSnapshot(
            "HB_2T", 1, 15, 1, 1, 35, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: drawStream,
            Hand: new[] { headbutt, strike },
            DiscardPile: new[] { impervious, strike },
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantDrawStream: drawStream);

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.Contains(top.Steps, s => s.CardId == "HEADBUTT");
        Assert.Equal("IMPERVIOUS", top.PreferredHeadbuttCardId);
        Assert.True(top.ExpectedTwoTurnHpLost >= 0 && top.ExpectedTwoTurnHpLost < 35,
            $"Expected surviving 2 turns with Headbutt->Impervious, got 2T HP lost={top.ExpectedTwoTurnHpLost}");

        double impScore = CardSelectionScorer.ScoreForFetchFromCombatPile(impervious, top.PreferredHeadbuttCardId, 40);
        double strScore = CardSelectionScorer.ScoreForFetchFromCombatPile(strike, top.PreferredHeadbuttCardId, 40);
        Assert.True(impScore > strScore);
    }

    [Fact]
    public void V56_TwoTurnClairvoyant_SafeStallForNextTurnFeedMaxHp()
    {
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var feed = new CardSnapshot(
            "FEED", "狂宴", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, Dynamics: CardDynamics.Exhaust, RequiresEnemyTarget: true, BaseDamage: 10);

        var enemy = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 6, MaxHp: 40, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            NextTurnAttackHits: Array.Empty<AttackHitGroup>(),
            HasNextTurnPrediction: true);

        var snap = new CombatSnapshot(
            "FEED_STALL", 0, 8, 2, 2, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: new[] { feed },
            Hand: new[] { strike, defend },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: false,
            ClairvoyantDrawStream: new[] { feed });

        // Standard mode cannot see FEED next turn -> kills immediately with STRIKE
        var blindSol = TurnPlanSolver.Solve(snap);
        Assert.True(blindSol.RecommendedPlans[0].IsFullLethal);
        Assert.Contains(blindSol.RecommendedPlans[0].Steps, s => s.CardId == "STRIKE_IRONCLAD");

        // Clairvoyant 2-turn mode sees 0-damage stall -> FEED next turn -> holds back STRIKE!
        var clairSol = TurnPlanSolver.Solve(snap with { ClairvoyantMode = true });
        Assert.False(clairSol.RecommendedPlans[0].IsFullLethal);
        Assert.DoesNotContain(clairSol.RecommendedPlans[0].Steps, s => s.CardId == "STRIKE_IRONCLAD");
    }

    [Fact]
    public void V56_TwoTurnClairvoyant_BarricadeCarriesOverBlockToSurviveTurn2()
    {
        var barricade = new CardSnapshot(
            "BARRICADE", "壁垒", CardCategory.Power, 1, false, 0, false,
            CardRoles.BuffScaling);
        var impervious = new CardSnapshot(
            "IMPERVIOUS", "岿然不动", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30);
        var bludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);

        var enemy = new EnemyCombatSnapshot(0, "GIANT", "巨人", Hp: 120, MaxHp: 120, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            NextTurnAttackHits: new[] { new AttackHitGroup(35, 1) },
            HasNextTurnPrediction: true);
        var drawStream = new[] { strike, strike, strike, strike, strike };

        var snap = new CombatSnapshot(
            "BARRICADE_2T", 2, 40, 1, 1, 25, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: drawStream,
            Hand: new[] { barricade, impervious, bludgeon },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantDrawStream: drawStream);

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.Contains(top.Steps, s => s.CardId == "BARRICADE");
        Assert.Contains(top.Steps, s => s.CardId == "IMPERVIOUS");
        Assert.Equal(5, top.ExpectedTwoTurnHpLost);
    }

    [Fact]
    public void V56_PotionEvaluator_TwoTurnLethalCrisisTriggersEarlyPotion()
    {
        var shipBottle = new PotionSnapshot("SHIP_IN_A_BOTTLE", "瓶中船", "获得10点格挡，下回合再获得10点格挡。", true, false, Block: 10, BlockNextTurn: 10, Rarity: "Rare");
        var enemy = new EnemyCombatSnapshot(0, "BOSS", "终局Boss", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) },
            NextTurnAttackHits: new[] { new AttackHitGroup(30, 1) },
            HasNextTurnPrediction: true);
        var snap = new CombatSnapshot(
            "BOSS_2T_CRISIS", 2, 48, 2, 2, 30, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: Array.Empty<CardSnapshot>(),
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            Potions: new[] { shipBottle },
            ClairvoyantMode: true);

        var plans = new[]
        {
            new TurnPlanOption("最优推荐", IsFullLethal: false, ExpectedHpLost: 10, TotalDamageDealt: 15, EnemiesKilled: 0, RemainingEnergy: 0, ScalingValue: 0, Steps: Array.Empty<PlannedCardAction>(), ExpectedTwoTurnHpLost: 40)
        };
        var decisions = PotionValueEvaluator.EvaluateAll(snap, plans, new DefenseOutcome(10, 0, 10, 0, 0, 0, 0, 0), 5.0);
        Assert.Single(decisions);
        Assert.True(decisions[0].ShouldUse);
    }

    // -------------------------------------------------------------------------
    // v4.2.0 Regression Tests (A1 - A10)
    // -------------------------------------------------------------------------

    [Fact]
    public void V57_A1_AlreadyVulnerableEnemy_Applies15xMultiplier()
    {
        var vulnEnemy = new EnemyCombatSnapshot(0, "SLIME", "易伤史莱姆", Hp: 12, MaxHp: 40, Block: 0, Vulnerable: 2,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var boomerang = new CardSnapshot(
            "SWORD_BOOMERANG", "飞剑回旋镖", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, BaseDamage: 3, Hits: 3, TargetRandomEnemy: true);

        var snap = new CombatSnapshot(
            "A1_VULN", 0, 5, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { vulnEnemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { boomerang },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>());

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        // 3 * 1.5 = 4 (floored) * 3 hits = 12 dmg -> kills 12 HP enemy!
        Assert.True(top.IsFullLethal, $"Expected lethal on 12HP Vulnerable enemy with 3x3 boomerang, got dmg={top.TotalDamageDealt}");
        Assert.Equal(12, top.TotalDamageDealt);
    }

    [Fact]
    public void V57_A2_FlutterPower_HalvesDamageAndStunsOnBreak()
    {
        // Part 1: 30 HP with 5 Flutter -> two 15 dmg Giant Rocks only deal 7 + 7 = 14 (NOT lethal!)
        int hp = 30, blk = 0, slip = 0, shell = -1, flutter = 5;
        bool hit = false;
        int dealt = CombatDamageCalculator.SimulateAttackOnEnemyExtended(
            15, 2, false, false, 0, false, false, 0, 0,
            ref hp, ref blk, ref slip, ref shell, ref hit, ref flutter, out _, out bool broke);
        Assert.Equal(14, dealt);
        Assert.Equal(16, hp);
        Assert.Equal(3, flutter);
        Assert.False(broke);

        // Part 2: 6 hits of 10 dmg vs 5 Flutter -> first 5 hits deal 5 each (25 dmg, break Flutter -> stun), 6th hit deals full 10!
        int hp2 = 50, blk2 = 0, slip2 = 0, shell2 = -1, flutter2 = 5;
        bool hit2 = false;
        int dealt2 = CombatDamageCalculator.SimulateAttackOnEnemyExtended(
            10, 6, false, false, 0, false, false, 0, 0,
            ref hp2, ref blk2, ref slip2, ref shell2, ref hit2, ref flutter2, out _, out bool broke2);
        Assert.Equal(35, dealt2);
        Assert.Equal(0, flutter2);
        Assert.True(broke2);

        // Solver integration: breaking 2 Flutter on an attacking hopper stuns it -> 0 HP lost
        var hopper = new EnemyCombatSnapshot(0, "THIEVING_HOPPER", "偷窃草蜢", Hp: 40, MaxHp: 40, Block: 0,
            AttackHits: new[] { new AttackHitGroup(18, 1) }, FlutterStacks: 2);
        var twinStrike = new CardSnapshot(
            "TWIN_STRIKE", "双打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, Hits: 2);
        var snap = new CombatSnapshot(
            "A2_FLUTTER", 1, 20, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { hopper },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { twinStrike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>());
        var sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(0, sol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void V57_A3_SecondWind_ZeroNonAttacksInHand_GivesZeroBlock()
    {
        var secondWind = new CardSnapshot(
            "SECOND_WIND", "重振精神", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block | CardRoles.ExhaustSynergy, EffectiveBlock: 5, ExhaustsNonAttackHandCards: true);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var enemy = new EnemyCombatSnapshot(0, "CULTIST", "邪教徒", Hp: 50, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });

        var snap = new CombatSnapshot(
            "A3_SW", 0, 5, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { secondWind, strike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>());

        var sol = TurnPlanSolver.Solve(snap);
        // With 0 non-attack cards left, Second Wind produces 0 block -> solver must NOT waste energy playing it for fake +5 block
        Assert.DoesNotContain(sol.RecommendedPlans[0].Steps, s => s.CardId == "SECOND_WIND");
    }

    [Fact]
    public void V57_A4_Stoke_ReplacesJunkHand_DoesNotEndTurn_AndDraftsHigh()
    {
        var stoke = new CardSnapshot(
            "STOKE", "添柴", CardCategory.Skill, 1, false, 0, false,
            CardRoles.ExhaustSynergy, Dynamics: CardDynamics.Exhaust,
            ReplacesHandWithRandomCards: true, Rarity: "Rare");
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var wound = new CardSnapshot(
            "WOUND", "伤口", CardCategory.Status, -2, false, 0, false,
            Dynamics: CardDynamics.Unplayable, IsPlayable: false);
        var enemy = new EnemyCombatSnapshot(0, "BOSS", "测试Boss", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>());

        var snap = new CombatSnapshot(
            "A4_STOKE", 1, 20, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { stoke, strike, wound },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            AllPlayerPowers: new[] { new PowerInfoSnapshot("FEEL_NO_PAIN_POWER", "无惧疼痛", 4, false) });

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.Contains(top.Steps, s => s.CardId == "STOKE");
        Assert.True(top.ScalingValue > 0);
        Assert.True(top.RemainingEnergy >= 1); // Stoke must NOT set TurnEnded / burn away energy

        var deck = new[] { strike, strike, strike, strike, new CardSnapshot("FEEL_NO_PAIN", "无惧疼痛", CardCategory.Power, 1, false, 0, false, TriggerOnExhaustBlock: 3) };
        var draft = DraftSynergyRanker.EvaluateAll(deck, new[] { stoke }, 0, 70, 80);
        var stokeOpt = draft.RankedOptions.First(o => o.CardId == "STOKE");
        Assert.True(stokeOpt.Score >= 75, $"Expected Stoke drafted high with Feel No Pain, got {stokeOpt.Score}");
    }

    [Fact]
    public void V57_A5_PrimalForce_TransformsHandAttacksToGiantRock()
    {
        var primal = new CardSnapshot(
            "PRIMAL_FORCE", "原始力量", CardCategory.Skill, 0, false, 0, false,
            CardRoles.BuffScaling, TransformsHandAttacksToGiantRock: true);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var enemy = new EnemyCombatSnapshot(0, "CULTIST", "邪教徒", Hp: 50, MaxHp: 50, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>());

        var snap = new CombatSnapshot(
            "A5_PRIMAL", 0, 6, 1, 1, 70, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { strike, strike, primal },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>());

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.Equal("PRIMAL_FORCE", top.Steps[0].CardId);
        Assert.Equal(40, top.TotalDamageDealt); // 2 Giant Rocks = 20 + 20 = 40 dmg!
    }

    [Fact]
    public void V57_A6_ViciousPower_DrawsOnVulnerableApplication()
    {
        var vicious = new CardSnapshot(
            "VICIOUS", "凶恶", CardCategory.Power, 1, false, 0, false,
            CardRoles.BuffScaling | CardRoles.Draw);
        var bash = new CardSnapshot(
            "BASH", "痛击", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.Vulnerable, RequiresEnemyTarget: true, BaseDamage: 8, AppliesVulnerable: 2);
        var bludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 0, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);
        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "监工", Hp: 40, MaxHp: 40, Block: 0,
            AttackHits: new[] { new AttackHitGroup(15, 1) });

        var snap = new CombatSnapshot(
            "A6_VICIOUS", 1, 15, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: new[] { bludgeon },
            Hand: new[] { bash, vicious },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantDrawStream: new[] { bludgeon });

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        // Vicious (1E) -> Bash (2E, applies Vuln -> draws 0E Bludgeon) -> Bludgeon (32*1.5=48) = 56 dmg lethal!
        Assert.True(top.IsFullLethal);
        Assert.Equal("VICIOUS", top.Steps[0].CardId);
        Assert.Equal("BASH", top.Steps[1].CardId);
        Assert.Equal("BLUDGEON", top.Steps[2].CardId);
    }

    [Fact]
    public void V57_A7_Apotheosis_CampfirePriorityAndCombatOrder()
    {
        var apo = new CardSnapshot(
            "APOTHEOSIS", "神话", CardCategory.Skill, 2, false, 0, false,
            CardRoles.BuffScaling, Dynamics: CardDynamics.Exhaust | CardDynamics.Innate,
            UpgradeCostDelta: -1, UpgradesAllHand: true, BaseCost: 2);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, UpgradeDamageDelta: 3);
        var opts = new[]
        {
            new RestSiteOptionSnapshot("HEAL", "休息", "回复生命", true),
            new RestSiteOptionSnapshot("SMITH", "锻造", "升级一张牌", true)
        };

        // 1. Unupgraded Apotheosis boosts Smith to #1 (score >= 91) and ranks Apotheosis first for upgrade
        Assert.Equal(120.0, RestSiteAnalyzer.ScoreCardForUpgrade(apo));
        var restWithUnup = RestSiteAnalyzer.Analyze(opts, new[] { strike, apo }, playerHp: 45, playerMaxHp: 80, actIndex: 1, hasUpgradedApotheosis: false);
        Assert.Equal("SMITH", restWithUnup.RankedOptions[0].OptionId);
        Assert.True(restWithUnup.RankedOptions[0].Score >= 90);

        // 2. Upgraded Apotheosis+ sharply lowers Smith priority (-35 penalty: 82 -> 47, losing to Rest at 50/80 HP)
        var restWithUp = RestSiteAnalyzer.Analyze(opts, new[] { strike }, playerHp: 50, playerMaxHp: 80, actIndex: 1, hasUpgradedApotheosis: true);
        Assert.Equal("HEAL", restWithUp.RankedOptions[0].OptionId);
        Assert.True(restWithUp.RankedOptions.First(o => o.OptionId == "SMITH").Score <= 50);

        // 3. In combat, Apotheosis is played before unupgraded Strike
        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "监工", Hp: 80, MaxHp: 80, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>());
        var snap = new CombatSnapshot(
            "A7_APO", 1, 20, 1, 1, 70, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: new[] { strike, strike, strike, strike },
            Hand: new[] { strike, apo },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>());
        var sol = TurnPlanSolver.Solve(snap);
        Assert.Equal("APOTHEOSIS", sol.RecommendedPlans[0].Steps[0].CardId);
    }

    [Fact]
    public void V57_A8_Offering_PlayedOnNonLethalSafeTurn()
    {
        var offering = new CardSnapshot(
            "OFFERING", "祭品", CardCategory.Skill, 0, false, 0, false,
            CardRoles.Draw | CardRoles.EnergyOrStars, Dynamics: CardDynamics.Exhaust,
            DrawAmount: 3, GainsEnergy: 2, SelfHpLoss: 6);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var enemy = new EnemyCombatSnapshot(0, "GIANT", "巨人", Hp: 150, MaxHp: 150, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) });

        var snap = new CombatSnapshot(
            "A8_OFFERING", 1, 20, 1, 1, 70, 80, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: new[] { strike, strike, strike },
            Hand: new[] { offering, strike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: false);

        var sol = TurnPlanSolver.Solve(snap);
        Assert.Contains(sol.RecommendedPlans[0].Steps, s => s.CardId == "OFFERING");
    }

    [Fact]
    public void V57_A9_SelfHelpBook_DifferentiatesSharpNimbleSwiftByDeck()
    {
        var sharpOpt = new EventOptionSnapshot(0, "阅读封底", "给一张攻击牌附魔锋利2", false, false, TextKey: "SELF_HELP_BOOK.READ_THE_BACK");
        var nimbleOpt = new EventOptionSnapshot(1, "阅读一段", "给一张技能牌附魔灵巧2", false, false, TextKey: "SELF_HELP_BOOK.READ_PASSAGE");
        var swiftOpt = new EventOptionSnapshot(2, "通读全书", "给一张能力牌附魔迅速2", false, false, TextKey: "SELF_HELP_BOOK.READ_ENTIRE_BOOK");

        var multiHitDeck = new[]
        {
            new CardSnapshot("WHIRLWIND", "旋风斩", CardCategory.Attack, 0, true, 0, false, CardRoles.AoE, Hits: 2),
            new CardSnapshot("SWORD_BOOMERANG", "飞剑回旋镖", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, Hits: 3),
            new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 8)
        };
        var resMulti = EventAnalyzer.Analyze("自助指南", new[] { sharpOpt, nimbleOpt, swiftOpt }, 70, 80, 100, 10, 1, multiHitDeck);
        Assert.Equal(0, resMulti.RankedOptions[0].OptionIndex); // Sharp 2 wins for multi-hit deck; Swift 2 penalized at 0 powers
        Assert.True(resMulti.RankedOptions.First(o => o.OptionIndex == 2).Score < resMulti.RankedOptions[0].Score - 25);

        var powerDeck = new[]
        {
            new CardSnapshot("DEMON_FORM", "恶魔形态", CardCategory.Power, 3, false, 0, false, CardRoles.BuffScaling),
            new CardSnapshot("FEEL_NO_PAIN", "无惧疼痛", CardCategory.Power, 1, false, 0, false, CardRoles.ExhaustSynergy),
            new CardSnapshot("DARK_EMBRACE", "黑暗之拥", CardCategory.Power, 2, false, 0, false, CardRoles.ExhaustSynergy),
            new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6)
        };
        var resPower = EventAnalyzer.Analyze("自助指南", new[] { sharpOpt, nimbleOpt, swiftOpt }, 70, 80, 100, 10, 1, powerDeck);
        Assert.Equal(2, resPower.RankedOptions[0].OptionIndex); // Swift 2 wins for key-Power deck!
    }

    [Fact]
    public void V57_A10_ThievingHopper_SkipsReturnedGarbageCard_KeepsGoodCard()
    {
        var strike = new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6);
        var strikePlus = strike with { IsUpgraded = true, BaseDamage = 9 };
        var defend = new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5);
        var curse = new CardSnapshot("DOUBT", "疑虑", CardCategory.Curse, -2, false, 0, false);
        var goodAtk = new CardSnapshot("UPPERCUT", "上勾拳", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 13);
        var goodBlk = new CardSnapshot("SHRUG_IT_OFF", "耸肩无视", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 8);

        var deck = new[] { goodAtk, goodAtk, goodBlk, goodBlk, strike, defend };
        Assert.True(CardSelectionScorer.ShouldSkipReturnedStolenCard(curse, deck));
        Assert.True(CardSelectionScorer.ShouldSkipReturnedStolenCard(strike, deck));
        Assert.True(CardSelectionScorer.ShouldSkipReturnedStolenCard(defend, deck));
        Assert.False(CardSelectionScorer.ShouldSkipReturnedStolenCard(strikePlus, deck));
        Assert.False(CardSelectionScorer.ShouldSkipReturnedStolenCard(goodAtk, deck));
    }

    // -------------------------------------------------------------------------
    // v4.3.0 Regression Tests (V54_*: Dynamic Reshuffle, Tactical Profiles,
    // Boss 2T/3T Lookahead, TrueGrit/InfernalBlade/AttackPotion Clairvoyant, Boss Potions)
    // -------------------------------------------------------------------------

    private sealed class MockClairvoyantRng : IClairvoyantRng
    {
        private readonly int[] _seq;
        private int _pos;

        public MockClairvoyantRng(params int[] seq)
        {
            _seq = seq;
            _pos = 0;
        }

        private MockClairvoyantRng(int[] seq, int pos)
        {
            _seq = seq;
            _pos = pos;
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            int range = Math.Max(1, maxExclusive - minInclusive);
            int raw = _seq.Length > 0 ? _seq[_pos % _seq.Length] : 0;
            _pos++;
            int mod = Math.Abs(raw) % range;
            return minInclusive + mod;
        }

        public IClairvoyantRng Clone() => new MockClairvoyantRng(_seq, _pos);
    }

    [Fact]
    public void V54_Clairvoyant_DynamicReshuffle_IncludesTurn1PlayedAndDiscardedCards()
    {
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var bludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);

        // Mock RNG always swaps with index 0 -> StableShuffle puts sorted list in deterministic order
        var shuffleRng = new MockClairvoyantRng(0, 0, 0, 0);
        var listA = new List<CardSnapshot> { strike, bludgeon };
        TurnPlanSolver.StableShuffleSnapshots(listA, shuffleRng.Clone());
        Assert.Equal("STRIKE_IRONCLAD", listA[0].Id);
        Assert.Equal("BLUDGEON", listA[1].Id);

        // Draw pile is empty (ClairvoyantDrawPileCount = 0), DiscardPile is empty,
        // Turn 1 plays BLUDGEON (1E) vs 30 HP? No, 50 HP enemy so non-lethal -> BLUDGEON enters discard -> T2 reshuffles BLUDGEON into hand!
        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "监工", Hp: 50, MaxHp: 50, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            NextTurnAttackHits: new[] { new AttackHitGroup(15, 1) },
            HasNextTurnPrediction: true);

        var snap = new CombatSnapshot(
            "V54_RESHUFFLE", 1, 15, 1, 1, 50, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { bludgeon, strike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantDrawStream: Array.Empty<CardSnapshot>(),
            ClairvoyantDrawPileCount: 0,
            ClairvoyantShuffleRng: shuffleRng);

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.Equal("BLUDGEON", top.Steps[0].CardId);
        // Bludgeon dealt 32 on T1 -> reshuffled back into T2 hand -> deals remaining 18 on T2 (kills before enemy hits for 15!)
        Assert.Equal(0, top.ExpectedTwoTurnHpLost);
    }

    [Fact]
    public void V54_CombatTacticalProfile_BossRaceFavorsOffense_EarlyPotionTempoLowersThreshold()
    {
        var bludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);
        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var boss = new EnemyCombatSnapshot(0, "BOSS", "测试Boss", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: new[] { new AttackHitGroup(16, 1) });
        var snap = new CombatSnapshot(
            "V54_PROFILE", 1, 33, 1, 1, 75, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { bludgeon, defend, defend },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        var stdSol = TurnPlanSolver.Solve(snap, CombatTacticalProfile.Standard);
        var raceSol = TurnPlanSolver.Solve(snap, CombatTacticalProfile.BossRace);
        var turtleSol = TurnPlanSolver.Solve(snap, CombatTacticalProfile.DefensiveTurtle);

        Assert.Contains(raceSol.RecommendedPlans[0].Steps, s => s.CardId == "BLUDGEON");
        Assert.True(raceSol.RecommendedPlans[0].TotalDamageDealt >= stdSol.RecommendedPlans[0].TotalDamageDealt);
        Assert.True(turtleSol.RecommendedPlans[0].ExpectedHpLost <= raceSol.RecommendedPlans[0].ExpectedHpLost);

        // EarlyPotionTempo drastically lowers Boss potion threshold & RngShuffleShift resolves to BossRace on Round 3+
        var atkPot = new PotionSnapshot("ATTACK_POTION", "攻击药水", "获得1张0费攻击牌", true, false, Rarity: "Common");
        var snapPot = snap with { Potions = new[] { atkPot } };
        var stdDec = PotionValueEvaluator.EvaluateAll(snapPot, stdSol.RecommendedPlans, stdSol.CurrentDefenseIfEndNow, 6.0, CombatTacticalProfile.Standard)[0];
        var earlyDec = PotionValueEvaluator.EvaluateAll(snapPot, stdSol.RecommendedPlans, stdSol.CurrentDefenseIfEndNow, 6.0, CombatTacticalProfile.EarlyPotionTempo)[0];
        Assert.True(earlyDec.Threshold < stdDec.Threshold * 0.55);
        Assert.Equal("BossRace", CombatTacticalProfile.RngShuffleShift.ResolveForRound(3).Name);
    }

    [Fact]
    public void V54_BossLookahead_HighHpNotOverConservative_AndTurn3LethalWarningAvoidsDeath()
    {
        var barricade = new CardSnapshot(
            "BARRICADE", "壁垒", CardCategory.Power, 1, false, 0, false,
            CardRoles.BuffScaling);
        var impervious = new CardSnapshot(
            "IMPERVIOUS", "岿然不动", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30);
        var bludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);

        // High HP Boss 2T: Turn 1 faces 0 dmg with [Headbutt, Defend] or Turn 1 faces 10 dmg with [Bash (8+2Vuln), Defend, Defend];
        // Turn 2 draws [Bludgeon(32), HeavyBlade/Strike] vs 0 dmg.
        // Verify Boss safe-HP 2T chooses Bash to amplify T2 Bludgeon rather than turtling with 2x Defend!
        var bash = new CardSnapshot(
            "BASH", "痛击", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.Vulnerable, RequiresEnemyTarget: true, BaseDamage: 8, AppliesVulnerable: 2);
        var defendCard = new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5);
        var bossSafe = new EnemyCombatSnapshot(0, "BOSS", "测试Boss", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: new[] { new AttackHitGroup(5, 1) },
            NextTurnAttackHits: Array.Empty<AttackHitGroup>(),
            HasNextTurnPrediction: true);
        var t2Stream = new[] { bludgeon, strike, strike, strike, strike };
        var snapSafe = new CombatSnapshot(
            "V54_BOSS_SAFE", 2, 48, 1, 1, 80, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { bossSafe },
            DrawPile: t2Stream,
            Hand: new[] { bash, defendCard, defendCard },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            ClairvoyantMode: true,
            ClairvoyantDrawStream: t2Stream);
        var safeSol = TurnPlanSolver.Solve(snapSafe);
        Assert.Contains(safeSol.RecommendedPlans[0].Steps, s => s.CardId == "BASH");

        // Turn 3 lethal warning: Player has 40 HP; enemy deals 0 on T1, 30 on T2, 30 on T3 (conservative fallback).
        // Both lines survive T1+T2, but Bludgeon takes 0+30+30=60 (>=40, -2500 T3 lethal warning!),
        // while Barricade + Impervious carries 30 block into T2 and takes 0+0+30=30 (<40, survives T3!).
        var bossT3 = new EnemyCombatSnapshot(0, "BOSS", "核爆Boss", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            NextTurnAttackHits: new[] { new AttackHitGroup(30, 1) },
            HasNextTurnPrediction: true);
        var draw10 = Enumerable.Repeat(strike, 10).ToArray();
        var snapT3 = new CombatSnapshot(
            "V54_BOSS_T3", 2, 48, 1, 1, 40, 80, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { bossT3 },
            DrawPile: draw10,
            Hand: new[] { barricade, impervious, bludgeon },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            ClairvoyantMode: true,
            ClairvoyantDrawStream: draw10);
        var solT3 = TurnPlanSolver.Solve(snapT3);
        Assert.Contains(solT3.RecommendedPlans[0].Steps, s => s.CardId == "BARRICADE");
    }

    [Fact]
    public void V54_Clairvoyant_TrueGritUnupgraded_ExactExhaustPredictsStatusOrVetoesLastDamage()
    {
        var trueGrit = new CardSnapshot(
            "TRUE_GRIT", "毅力", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 7, ExhaustsSelectedHandCards: 1);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var burn = new CardSnapshot(
            "BURN", "灼伤", CardCategory.Status, -2, false, 0, false,
            Dynamics: CardDynamics.Unplayable, IsPlayable: false, EndOfTurnSelfDamage: 2);
        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "监工", Hp: 40, MaxHp: 40, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });

        // Remaining hand after TrueGrit = [strike (0), burn (1)]
        // Case 1: RNG picks index 1 (burn) -> exhausts burn, keeps strike -> TrueGrit IS played with no -250 penalty!
        var snapHitsBurn = new CombatSnapshot(
            "V54_TG_BURN", 0, 5, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { trueGrit, strike, burn },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantCardSelectRng: new MockClairvoyantRng(1));
        var solBurn = TurnPlanSolver.Solve(snapHitsBurn);
        Assert.Contains(solBurn.RecommendedPlans[0].Steps, s => s.CardId == "TRUE_GRIT");
        Assert.Equal(3, solBurn.RecommendedPlans[0].ExpectedHpLost); // 10 - 7 block = 3 (burn exhausted!)

        // Case 2: RNG picks index 0 (strike, sole damage card in combat) -> MUST still be vetoed (-1000)!
        var snapHitsStrike = snapHitsBurn with { ClairvoyantCardSelectRng = new MockClairvoyantRng(0) };
        var solStrike = TurnPlanSolver.Solve(snapHitsStrike);
        Assert.DoesNotContain(solStrike.RecommendedPlans[0].Steps, s => s.CardId == "TRUE_GRIT");
    }

    [Fact]
    public void V54_Clairvoyant_InfernalBladeAndAttackPotion_ExactGeneratedCardBoostsLethalAndEv()
    {
        var infernalBlade = new CardSnapshot(
            "INFERNAL_BLADE", "炼狱之刃", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Draw, Dynamics: CardDynamics.Exhaust);
        var freeBludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 0, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 32, BaseCost: 0);
        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "监工", Hp: 30, MaxHp: 30, Block: 0,
            AttackHits: new[] { new AttackHitGroup(18, 1) });

        var snap = new CombatSnapshot(
            "V54_IB", 1, 15, 1, 1, 60, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { infernalBlade },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantInfernalBladeCard: freeBludgeon);

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.True(top.IsFullLethal);
        Assert.Equal("INFERNAL_BLADE", top.Steps[0].CardId);
        Assert.Equal("BLUDGEON", top.Steps[1].CardId);

        // Attack Potion with clairvoyant preview containing 32-dmg Bludgeon kills 30 HP enemy -> huge EV!
        var atkPot = new PotionSnapshot("ATTACK_POTION", "攻击药水", "获得1张0费攻击牌", true, false, Rarity: "Common");
        var snapPot = snap with
        {
            Potions = new[] { atkPot },
            ClairvoyantInfernalBladeCard = null,
            ClairvoyantPotionGeneratedCards = new Dictionary<string, IReadOnlyList<CardSnapshot>>
            {
                ["ATTACK_POTION"] = new[] { freeBludgeon }
            }
        };
        var potDec = PotionValueEvaluator.EvaluateAll(snapPot, Array.Empty<TurnPlanOption>(), new DefenseOutcome(18, 0, 18, 0, 0, 0, 0, 0), 3.0)[0];
        Assert.True(potDec.ShouldUse);
        Assert.True(potDec.EstimatedHpSavedEv >= 25.0);
        Assert.Contains("重锤", potDec.Reason);
    }

    [Fact]
    public void V54_BossPotions_BlessingOfTheForge_Fortifier_AndAshwater_TriggerInBossFight()
    {
        var boss = new EnemyCombatSnapshot(0, "BOSS", "测试Boss", Hp: 300, MaxHp: 300, Block: 0,
            AttackHits: new[] { new AttackHitGroup(25, 1) });
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var wound = new CardSnapshot(
            "WOUND", "伤口", CardCategory.Status, -2, false, 0, false,
            Dynamics: CardDynamics.Unplayable, IsPlayable: false);
        var demonForm = new CardSnapshot(
            "DEMON_FORM", "恶魔形态", CardCategory.Power, 3, false, 0, false,
            CardRoles.BuffScaling, PerTurnStrength: 2);

        var forgePot = new PotionSnapshot("BLESSING_OF_THE_FORGE", "锻造祝福", "本回合升级所有手牌", true, false, Rarity: "Common");
        var fortPot = new PotionSnapshot("FORTIFIER", "加固药水", "使你的格挡翻三倍", true, false, Rarity: "Uncommon");
        var ashPot = new PotionSnapshot("ASHWATER", "灰水", "消耗任意数量手牌", true, false, Rarity: "Uncommon");

        var snap = new CombatSnapshot(
            "V54_BOSS_POTS", 2, 48, 4, 4, 40, 80, PlayerBlock: 5, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            DrawPile: new[] { strike, strike },
            Hand: new[] { wound, wound, demonForm, strike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            Potions: new[] { forgePot, fortPot, ashPot },
            AllPlayerPowers: new[] { new PowerInfoSnapshot("FEEL_NO_PAIN_POWER", "无惧疼痛", 3, false) });

        var decisions = PotionValueEvaluator.EvaluateAll(snap, Array.Empty<TurnPlanOption>(), new DefenseOutcome(20, 5, 25, 0, 0, 0, 0, 0), 6.0);
        var forge = decisions.First(d => d.Potion.Id == "BLESSING_OF_THE_FORGE");
        var fort = decisions.First(d => d.Potion.Id == "FORTIFIER");
        var ash = decisions.First(d => d.Potion.Id == "ASHWATER");

        // Blessing of the Forge: R4 Boss with 2 unupgraded playable cards (demonForm + strike) -> triggers!
        Assert.True(forge.ShouldUse, forge.Reason);
        Assert.True(forge.EstimatedHpSavedEv > 0);
        // Fortifier: 5 block -> +10 block saves 10 HP (>= 8 Boss threshold) -> triggers!
        Assert.True(fort.ShouldUse, fort.Reason);
        Assert.True(fort.EstimatedHpSavedEv >= 10);
        // Ashwater: 2 Wounds + 1 Strike + FeelNoPain(3) -> high EV -> triggers!
        Assert.True(ash.ShouldUse, ash.Reason);
        Assert.True(ash.EstimatedHpSavedEv >= 15);
    }

    [Fact]
    public void V55_EnthralledWithBoundCard_DoesNotDeadlockZeroActions()
    {
        var enthralled = new CardSnapshot(
            "ENTHRALLED", "执迷", CardCategory.Curse, 2, false, 0, false,
            CardRoles.None, IsPlayable: true, MustPlayFirst: true);
        var boundStrike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, IsPlayable: false, RequiresEnemyTarget: true, BaseDamage: 10, IsBound: true);
        var boundDefend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, IsPlayable: false, EffectiveBlock: 8, IsBound: true);
        var queen = new EnemyCombatSnapshot(0, "QUEEN", "女王", Hp: 200, MaxHp: 419, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) });

        var snap = new CombatSnapshot(
            "QUEEN_BOSS", 2, 49, 3, 3, 60, 80, 0, 5, 5, 0, 5,
            new PlayerDefensePowers(), new[] { queen },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { enthralled, boundStrike, boundDefend },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        var sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        var top = sol.RecommendedPlans[0];
        Assert.Equal("ENTHRALLED", top.Steps[0].CardId);
        // Must play at least 1 Bound card after Enthralled (and NOT 2 Bound cards in the same turn)
        Assert.Equal(2, top.Steps.Count);
        Assert.True(top.Steps[1].CardId is "STRIKE_IRONCLAD" or "DEFEND_IRONCLAD");
    }

    [Fact]
    public void V55_GamblingChip_StandardDiscardsBasicAndClairvoyantNeverSwapsIntoCurse()
    {
        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var impervious = new CardSnapshot(
            "IMPERVIOUS", "岿然不动", CardCategory.Skill, 2, false, 0, false,
            CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, BaseDamage: 6);
        var decay = new CardSnapshot(
            "DECAY", "腐朽", CardCategory.Curse, -2, false, 0, false,
            Dynamics: CardDynamics.Unplayable, IsPlayable: false, EndOfTurnSelfDamage: 2);

        // Standard mode: unupgraded Defend with stronger Block in hand or Act 2 thick deck scores >= 55 (no empty pick)
        double defScore = CardSelectionScorer.ScoreForDiscardHand(
            defend, energyNow: 3, incomingDamage: 20, hasStrongerBlockInHand: true, deckSize: 18, actIndex: 1, sameIdCountInHand: 1);
        Assert.True(defScore >= 55.0, $"Expected Defend discard score >= 55, got {defScore}");
        double zeroIncDef = CardSelectionScorer.ScoreForDiscardHand(defend, energyNow: 3, incomingDamage: 0);
        Assert.True(zeroIncDef >= 75.0);
        double dupStrike = CardSelectionScorer.ScoreForDiscardHand(strike, energyNow: 3, incomingDamage: 12, sameIdCountInHand: 2);
        Assert.Equal(68.0, dupStrike);

        // Clairvoyant mode: NEVER swap a playable Defend/Strike into an incoming Curse (Decay)!
        var hand = new[] { strike, defend };
        var upcomingCurse = new[] { decay, decay };
        var picksIntoCurse = CardSelectionScorer.ChooseClairvoyantMulliganIndices(hand, upcomingCurse, energyNow: 3, incomingDamage: 12, maxSelect: 2, minSelect: 0);
        Assert.Empty(picksIntoCurse);

        // Clairvoyant mode: DO swap a basic Strike into an incoming Impervious on a heavy-attack turn!
        var upcomingGood = new[] { impervious };
        var picksIntoGood = CardSelectionScorer.ChooseClairvoyantMulliganIndices(hand, upcomingGood, energyNow: 3, incomingDamage: 25, maxSelect: 2, minSelect: 0);
        Assert.Single(picksIntoGood);
    }

    [Fact]
    public void V55_EventAnalyzer_EtherealVsPermanentCurse_WarlordAndForgottenGrave()
    {
        var heavyAtk = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 3, false, 0, false,
            CardRoles.FrontloadDamage, BaseDamage: 32);
        var fnp = new CardSnapshot(
            "FEEL_NO_PAIN", "无惧疼痛", CardCategory.Power, 1, false, 0, false,
            CardRoles.ExhaustSynergy, TriggerOnExhaustBlock: 3);
        var deck = new[] { heavyAtk, heavyAtk, fnp };

        var warlordOpts = new[]
        {
            new EventOptionSnapshot(0, "取走强力武器", "获得强力武器（每次打出洗入2张晕眩）", false, false, TextKey: "SHRINE_OF_THE_WARLORD.options.TAKE_WEAPON"),
            new EventOptionSnapshot(1, "取走强悍之翼", "获得遗物【强悍之翼】，加入诅咒【笨拙】", false, false,
                RelicId: "MIGHTY_WINGS", RelicTitle: "强悍之翼", RawRelicDescription: "攻击造成30+伤时永久+2力量",
                TextKey: "SHRINE_OF_THE_WARLORD.options.TAKE_WINGS")
        };
        var warlordEval = EventAnalyzer.Analyze("战神祭坛", warlordOpts, 70, 80, 120, deck.Length, 1, deck);
        Assert.Equal(1, warlordEval.RankedOptions[0].OptionIndex);

        var graveOpts = new[]
        {
            new EventOptionSnapshot(0, "直面亡魂", "附魔一张牌，加入诅咒【腐朽】", false, false, TextKey: "GRAVE_OF_THE_FORGOTTEN.options.CONFRONT"),
            new EventOptionSnapshot(1, "接受馈赠", "获得遗物【遗忘之魂】", false, false,
                RelicId: "FORGOTTEN_SOUL", RelicTitle: "遗忘之魂", RawRelicDescription: "每当你消耗1张牌，随机造成1点伤害",
                TextKey: "GRAVE_OF_THE_FORGOTTEN.options.ACCEPT")
        };
        var graveEval = EventAnalyzer.Analyze("遗忘之墓", graveOpts, 70, 80, 120, deck.Length, 1, deck);
        Assert.Equal(1, graveEval.RankedOptions[0].OptionIndex);
    }

    [Fact]
    public void V55_MightyWeapon_PenalizesTwoDazedPollutionInLongFight()
    {
        var mightyWeapon = new CardSnapshot(
            "MIGHTY_WEAPON", "强力武器", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage | CardRoles.AoE, TargetAllEnemies: true, BaseDamage: 25);
        var bludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 25);
        var boss = new EnemyCombatSnapshot(0, "BOSS", "测试Boss", Hp: 260, MaxHp: 260, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var draw = Enumerable.Repeat(
            new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 6).ToList();

        var snap = new CombatSnapshot(
            "MW_TEST", 1, 22, 1, 1, 70, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            DrawPile: draw,
            Hand: new[] { mightyWeapon, bludgeon },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        var sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        // Same 1E 25 dmg -> must prefer clean BLUDGEON over MIGHTY_WEAPON that pollutes DrawPile with 2 Dazed!
        Assert.Equal("BLUDGEON", sol.RecommendedPlans[0].Steps[0].CardId);
    }

    [Fact]
    public void V55_CrystalSphereSolver_MaximizesGoodValueAndZeroCurseOverlap()
    {
        var isHidden = new bool[11, 11];
        for (int x = 0; x < 11; x++)
            for (int y = 0; y < 11; y++)
                isHidden[x, y] = true;

        var items = new List<CrystalSphereItemSnapshot>
        {
            new(CrystalSphereItemKind.Curse, 2, 2, 2, 2, IsGood: false),
            new(CrystalSphereItemKind.SmallGold, 0, 0, 1, 1, IsGood: true),
            new(CrystalSphereItemKind.Relic, 6, 6, 4, 4, IsGood: true)
        };
        // Relic has 1 cell left hidden at (6,6); reveal remaining 15 cells of Relic first
        for (int dx = 0; dx < 4; dx++)
            for (int dy = 0; dy < 4; dy++)
                if (!(dx == 0 && dy == 0)) isHidden[6 + dx, 6 + dy] = false;

        var move = CrystalSphereSolver.ChooseNextMove(11, 11, isHidden, items, divinationsLeft: 3);
        Assert.NotNull(move);
        // Must finish the Relic immediately with zero curse hit!
        Assert.True(Math.Abs(move!.X - 6) <= (move.UseBigTool ? 1 : 0));
        Assert.True(Math.Abs(move.Y - 6) <= (move.UseBigTool ? 1 : 0));

        // When a 1x1 good item is flanked on both sides by final hidden Curse cells, MUST use Small (1x1) and NOT finish either Curse!
        var tightHidden = new bool[11, 11];
        tightHidden[2, 2] = true; // left curse final hidden cell
        tightHidden[3, 2] = true; // good item sandwiched between curses
        tightHidden[4, 2] = true; // right curse final hidden cell
        var tightItems = new List<CrystalSphereItemSnapshot>
        {
            new(CrystalSphereItemKind.Curse, 1, 1, 2, 2, IsGood: false),
            new(CrystalSphereItemKind.RarePotion, 3, 2, 1, 1, IsGood: true),
            new(CrystalSphereItemKind.Curse, 4, 1, 2, 2, IsGood: false)
        };
        var tightMove = CrystalSphereSolver.ChooseNextMove(11, 11, tightHidden, tightItems, divinationsLeft: 1);
        Assert.NotNull(tightMove);
        Assert.False(tightMove!.UseBigTool);
        Assert.Equal(3, tightMove.X);
        Assert.Equal(2, tightMove.Y);
    }

    [Fact]
    public void V55_StokeClairvoyant_InsertsRealCardsAndContinuesTurn()
    {
        var stoke = new CardSnapshot(
            "STOKE", "添柴", CardCategory.Skill, 1, false, 0, false,
            CardRoles.ExhaustSynergy, Dynamics: CardDynamics.Exhaust, ReplacesHandWithRandomCards: true);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var freeBludgeon = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 0, false, 0, true,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 42);
        var enemy = new EnemyCombatSnapshot(0, "CULTIST", "邪教徒", Hp: 40, MaxHp: 40, Block: 0,
            AttackHits: new[] { new AttackHitGroup(15, 1) });

        var snap = new CombatSnapshot(
            "STOKE_CLAIR", 1, 16, 1, 1, 50, 80, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { stoke, strike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantStokeCards: new[] { freeBludgeon });

        var sol = TurnPlanSolver.Solve(snap);
        var top = sol.RecommendedPlans[0];
        Assert.True(top.IsFullLethal);
        Assert.Equal("STOKE", top.Steps[0].CardId);
        Assert.Equal("BLUDGEON", top.Steps[1].CardId);
    }

    [Fact]
    public void V55_ThreeTurnMonsterAiShift_PropagatesTurn3IntoNestedLookahead()
    {
        var barricade = new CardSnapshot(
            "BARRICADE", "壁垒", CardCategory.Power, 1, false, 0, false,
            CardRoles.BuffScaling);
        var impervious = new CardSnapshot(
            "IMPERVIOUS", "岿然不动", CardCategory.Skill, 2, false, 0, false,
            CardRoles.Block, Dynamics: CardDynamics.Exhaust, EffectiveBlock: 30);
        var defend = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var strike = new CardSnapshot(
            "STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);

        // Turn 1: 0 dmg, Turn 2: 0 dmg, Turn 3 (via TurnAfterNextAttackHits): 45 dmg lethal nuke!
        var boss = new EnemyCombatSnapshot(0, "AEONGLASS", "永世沙漏", Hp: 300, MaxHp: 300, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(),
            NextTurnAttackHits: Array.Empty<AttackHitGroup>(),
            HasNextTurnPrediction: true,
            TurnAfterNextAttackHits: new[] { new AttackHitGroup(45, 1) },
            HasTurnAfterNextPrediction: true);

        var stream = Enumerable.Repeat(strike, 12).ToList();
        var snap = new CombatSnapshot(
            "AEONGLASS_BOSS", 2, 48, 1, 1, 30, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            DrawPile: stream,
            Hand: new[] { barricade, impervious, defend, strike },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            ClairvoyantMode: true,
            ClairvoyantDrawStream: stream);

        var sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        var top = sol.RecommendedPlans[0];
        // Sees Turn-3 45 dmg lethal nuke -> carries Barricade + Impervious block from Turn 1 to survive!
        Assert.Contains(top.Steps, s => s.CardId == "BARRICADE");
        Assert.Contains(top.Steps, s => s.CardId == "IMPERVIOUS");
    }

    [Fact]
    public void V55_ShopAnalyzer_SealOfGoldReserveAndAct3Clearance()
    {
        var deck = Enumerable.Repeat(
            new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6), 6)
            .Concat(Enumerable.Repeat(
                new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 6))
            .ToList();

        // Seal of Gold reserves 45g in Act 1-2, 30g in Act 3
        Assert.Equal(45, ShopAnalyzer.GetGoldReserve(true, 1));
        Assert.Equal(30, ShopAnalyzer.GetGoldReserve(true, 2));
        Assert.Equal(52, ShopAnalyzer.GetBuyThreshold(2, 45));
        Assert.Equal(66, ShopAnalyzer.GetBuyThreshold(1, 22));

        var relicItem = new ShopItemCandidate(0, ShopItemKind.Relic, "ANCHOR", "船锚", Cost: 100, IsAffordable: true, DescriptionText: "每场战斗开始获得10点格挡");
        var evalSealBlocked = ShopAnalyzer.EvaluateAllCandidates(
            new[] { relicItem }, deck, gold: 120, actIndex: 1, playerHp: 70, playerMaxHp: 80,
            currentPotionCount: 0, maxPotionSlots: 3, hasSealOfGold: true, floor: 20);
        Assert.False(evalSealBlocked[0].IsAffordable);
        Assert.Contains("黄金印", evalSealBlocked[0].Reason);

        // Act 3 F45 clearance buys a B-tier Boss potion and allows higher removal cap (180g)
        var firePot = new ShopItemCandidate(1, ShopItemKind.Potion, "FIRE_POTION", "火焰药水", Cost: 65, IsAffordable: true,
            Potion: new PotionSnapshot("FIRE_POTION", "火焰药水", "造成20点伤害", true, false, Damage: 20, Rarity: "Common"));
        var removal = new ShopItemCandidate(2, ShopItemKind.CardRemoval, "CARD_REMOVAL", "删牌服务", Cost: 180, IsAffordable: true);
        var clearanceEvals = ShopAnalyzer.EvaluateAllCandidates(
            new[] { firePot, removal }, deck, gold: 300, actIndex: 2, playerHp: 70, playerMaxHp: 80,
            currentPotionCount: 0, maxPotionSlots: 3, floor: 45);
        Assert.True(clearanceEvals[0].Score >= 52, $"Expected clearance Fire Potion >= 52, got {clearanceEvals[0].Score}");
        Assert.True(clearanceEvals[1].Score >= 76, $"Expected clearance removal >= 76, got {clearanceEvals[1].Score}");
    }

    [Fact]
    public void V55_PotionEvaluator_SpeedPotionAndPotionShapedRockBossRace()
    {
        var speedPot = new PotionSnapshot("SPEED_POTION", "速度药水", "获得5点敏捷，回合结束失去5点", true, false, Dexterity: 5, Rarity: "Common");
        var rockPot = new PotionSnapshot("POTION_SHAPED_ROCK", "药水形状的石头", "造成15点伤害", true, false, Damage: 15, Rarity: "Common");
        var defend = new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5);
        var boss = new EnemyCombatSnapshot(0, "KAISER_CRAB", "帝皇蟹", Hp: 200, MaxHp: 200, Block: 0,
            AttackHits: new[] { new AttackHitGroup(18, 1) });

        var snap = new CombatSnapshot(
            "KAISER_CRAB_BOSS", 1, 33, 3, 3, 40, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss },
            DrawPile: new[] { defend },
            Hand: new[] { defend },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss",
            Potions: new[] { speedPot, rockPot });

        var decisions = PotionValueEvaluator.EvaluateAll(snap, Array.Empty<TurnPlanOption>(), new DefenseOutcome(18, 0, 18, 0, 0, 0, 0, 0), 5.0);
        var speedDec = decisions.First(d => d.Potion.Id == "SPEED_POTION");
        var rockDec = decisions.First(d => d.Potion.Id == "POTION_SHAPED_ROCK");
        Assert.True(speedDec.ShouldUse, speedDec.Reason);
        Assert.True(rockDec.ShouldUse, rockDec.Reason);
    }

    [Fact]
    public void V56_ExplorationSampler_GreedyWhenEpsZero()
    {
        var scores = new[] { 82, 76, 70 };
        var pick = ExplorationSampler.Sample(scores, eps: 0.0, temperature: 12.0, maxGapFromBest: 20, seedHash: 123);
        Assert.Equal(0, pick.SelectedIndex);
        Assert.False(pick.Explored);
        Assert.Equal(1.0, pick.Propensity, 6);
    }

    [Fact]
    public void V56_ExplorationSampler_RespectsGapGuardAndValidPropensity()
    {
        var scores = new[] { 90, 60, 50 };
        for (int s = 0; s < 20; s++)
        {
            var pick = ExplorationSampler.Sample(scores, eps: 0.4, temperature: 12.0, maxGapFromBest: 20, seedHash: s);
            Assert.Equal(0, pick.SelectedIndex);
            Assert.False(pick.Explored);
            Assert.Equal(1.0, pick.Propensity, 6);
        }
    }

    [Fact]
    public void V56_ExplorationSampler_SamplesAlternativeDeterministically()
    {
        var scores = new[] { 80, 78, 76 };
        var first = ExplorationSampler.Sample(scores, eps: 0.30, temperature: 12.0, maxGapFromBest: 20, seedHash: 4242);
        var repeat = ExplorationSampler.Sample(scores, eps: 0.30, temperature: 12.0, maxGapFromBest: 20, seedHash: 4242);
        Assert.Equal(first, repeat);

        int exploredCount = 0;
        for (int s = 1; s <= 200; s++)
        {
            var pick = ExplorationSampler.Sample(scores, eps: 0.30, temperature: 12.0, maxGapFromBest: 20, seedHash: s * 997);
            Assert.InRange(pick.SelectedIndex, 0, 2);
            Assert.True(pick.Propensity > 0.0 && pick.Propensity <= 1.0);
            if (pick.Explored) exploredCount++;
        }
        Assert.True(exploredCount > 10 && exploredCount < 90, $"Unexpected exploredCount={exploredCount}");
    }

    private static string BuildSyntheticValueModelJson(
        double blendLrWeight = 1.0,
        float wCardStrong = 0.45f,
        int nStrong = 300,
        float wCardRare = 0.45f,
        int nRare = 5,
        float wCardBad = -1.2f,
        int nBad = 200,
        float wRelicGood = 0.6f,
        int nRelic = 200,
        bool includeMlpFolds = false)
    {
        var names = new List<string>
        {
            "macro:act_norm", "macro:floor_norm", "macro:hp_ratio", "macro:max_hp_norm",
            "macro:gold_norm", "macro:deck_size", "macro:upgraded_count", "macro:upgrade_ratio",
            "macro:basic_strikes", "macro:basic_defends", "macro:curses", "macro:relic_count", "macro:max_energy",
            "syn:exhaust_fnp", "syn:exhaust_de", "syn:selfhp_rupture", "syn:multihit_str",
            "syn:highhp_healrelic", "syn:late_thin", "syn:energy_highcost", "syn:vuln_attacks",
            "card:BURNING_PACT", "card:RARE_TEST_CARD", "card:BAD_TEST_CARD", "card:STRIKE_IRONCLAD",
            "relic:ANCHOR", "boss:QUEEN_BOSS", "regime:explore_v45"
        };
        int d = names.Count;
        var mu = Enumerable.Repeat(0.0f, d).ToArray();
        var sd = Enumerable.Repeat(1.0f, d).ToArray();
        var w = new float[d];
        w[21] = wCardStrong;
        w[22] = wCardRare;
        w[23] = wCardBad;
        w[24] = -0.35f;
        w[25] = wRelicGood;
        w[27] = -0.2f;
        var counts = new int[d];
        Array.Fill(counts, 200);
        counts[21] = nStrong;
        counts[22] = nRare;
        counts[23] = nBad;
        counts[24] = 400;
        counts[25] = nRelic;

        var synSets = new Dictionary<string, string[]>
        {
            ["curse_ids"] = new[] { "ASCENDERS_BANE", "DECAY" },
            ["exhaust_enablers"] = new[] { "BURNING_PACT" },
            ["self_hp_cards"] = new[] { "OFFERING" },
            ["multihit_cards"] = new[] { "SWORD_BOOMERANG" },
            ["str_sources"] = new[] { "INFLAME" },
            ["heal_relics"] = new[] { "BURNING_BLOOD" },
            ["high_cost_cards"] = new[] { "BLUDGEON" },
            ["vuln_cards"] = new[] { "BASH" },
            ["real_attacks"] = new[] { "BASH", "BLUDGEON" }
        };

        var artifact = new OverworldValueArtifact
        {
            Version = "overworld_value_v1_step",
            Character = "IRONCLAD",
            Ascension = 10,
            NumRuns = 300,
            NumSteps = 3000,
            MacroCount = 13,
            SynergyCount = 8,
            ScaledCount = 21,
            LatestRegime = "explore_v45",
            BlendLrWeight = blendLrWeight,
            SynergySets = synSets,
            FeatureNames = names.ToArray(),
            FeatureRunCounts = counts,
            ScalerMean = mu,
            ScalerStd = sd,
            LinearWeights = w,
            LinearBias = 0.0f,
            MlpFolds = includeMlpFolds
                ? new List<MlpFoldArtifact>
                {
                    new()
                    {
                        ScalerMean = Enumerable.Repeat(0.0f, 21).ToArray(),
                        ScalerStd = Enumerable.Repeat(1.0f, 21).ToArray(),
                        W1 = Enumerable.Range(0, d).Select(i => new[] { i == 21 ? 1.0f : 0.0f, i == 2 ? 0.5f : 0.0f }).ToArray(),
                        B1 = new[] { 0.0f, 0.0f },
                        W2 = new[] { new[] { 1.0f }, new[] { -0.5f } },
                        B2 = new[] { 0.1f },
                        W3 = new[] { new[] { 0.8f } },
                        B3 = new[] { -0.1f },
                        WSkip = Enumerable.Range(0, d).Select(i => new[] { i == 21 ? 0.3f : 0.0f }).ToArray()
                    },
                    new()
                    {
                        ScalerMean = Enumerable.Repeat(0.0f, 21).ToArray(),
                        ScalerStd = Enumerable.Repeat(1.0f, 21).ToArray(),
                        W1 = Enumerable.Range(0, d).Select(_ => new[] { 0.0f, 0.0f }).ToArray(),
                        B1 = new[] { 0.0f, 0.0f },
                        W2 = new[] { new[] { 0.0f }, new[] { 0.0f } },
                        B2 = new[] { 0.0f },
                        W3 = new[] { new[] { 0.0f } },
                        B3 = new[] { 0.0f },
                        WSkip = Enumerable.Range(0, d).Select(_ => new[] { 0.0f }).ToArray()
                    }
                }
                : null
        };
        return System.Text.Json.JsonSerializer.Serialize(artifact);
    }

    [Fact]
    public void V57_OverworldValueModel_LinearAndResidualMlpForwardPrecision()
    {
        static double Sig(double z) => 1.0 / (1.0 + Math.Exp(-z));
        static double Silu(double x) => x * Sig(x);

        string json = BuildSyntheticValueModelJson(blendLrWeight: 0.5, wCardStrong: 0.6f, includeMlpFolds: true);
        var model = OverworldValueModel.LoadFromJson(json, "test_blend");
        Assert.NotNull(model);

        var deck = new[]
        {
            new CardSnapshot("BURNING_PACT", "燃烧契约", CardCategory.Skill, 1, false, 0, false, CardRoles.Draw | CardRoles.ExhaustSynergy, DrawAmount: 2, ExhaustsSelectedHandCards: 1)
        };
        var state = new OverworldFeatureState(
            ActIndex: 1, Floor: 20, PlayerHp: 60, PlayerMaxHp: 80, Gold: 100, MaxEnergy: 3,
            Deck: deck, RelicIds: new[] { "BURNING_BLOOD" }, ActBossId: "QUEEN_BOSS");

        // Analytical LR: x[21]=1 (w=0.6), x[27]=1 (w=-0.2) -> logit=0.4
        double expectedLr = Sig(0.4);
        // Analytical Fold 0 MLP: x[2]=0.75, x[21]=1.0
        double a1_0 = Silu(1.0);
        double a1_1 = Silu(0.75 * 0.5);
        double a2_0 = Silu(a1_0 * 1.0 + a1_1 * (-0.5) + 0.1);
        double logitMlp0 = a2_0 * 0.8 - 0.1 + 0.3;
        double expectedMlp = 0.5 * (Sig(logitMlp0) + Sig(0.0));
        double expected = 0.5 * expectedLr + 0.5 * expectedMlp;

        double actual = model!.PredictWinProb(state);
        Assert.Equal(expected, actual, 5);
    }

    [Fact]
    public void V57_OverworldValueModel_DisabledWhenEnvIsNone()
    {
        string? prev = Environment.GetEnvironmentVariable("STS2TRAINER_ML_MODEL");
        try
        {
            OverworldValueModel.SetOverrideForTesting(null);
            Environment.SetEnvironmentVariable("STS2TRAINER_ML_MODEL", "NONE");
            OverworldValueModel.ReloadFromEnvironment();
            Assert.Null(OverworldValueModel.Active);
            Assert.Equal("NONE", OverworldValueModel.ActiveModelTag);
        }
        finally
        {
            Environment.SetEnvironmentVariable("STS2TRAINER_ML_MODEL", prev);
            OverworldValueModel.ReloadFromEnvironment();
            OverworldValueModel.SetOverrideForTesting(null);
        }
    }

    [Fact]
    public void V57_OverworldValueModel_ClampingAndEmpiricalBayesShrinkage()
    {
        // High weight tests clamping; identical weight on n=300 vs n=5 tests shrinkage
        string json = BuildSyntheticValueModelJson(
            blendLrWeight: 1.0,
            wCardStrong: 0.45f, nStrong: 300,
            wCardRare: 0.45f, nRare: 5,
            wCardBad: -3.0f, nBad: 500,
            wRelicGood: 3.0f, nRelic: 500);
        var model = OverworldValueModel.LoadFromJson(json, "test_clamp");
        Assert.NotNull(model);

        try
        {
            OverworldValueModel.SetOverrideForTesting(model, alphaOverride: 160.0);
            var baseState = new OverworldFeatureState(
                ActIndex: 1, Floor: 20, PlayerHp: 60, PlayerMaxHp: 80, Gold: 150, MaxEnergy: 3,
                Deck: new[] { new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6) },
                RelicIds: new[] { "BURNING_BLOOD" }, ActBossId: "QUEEN_BOSS");

            var strong = new CardSnapshot("BURNING_PACT", "燃烧契约", CardCategory.Skill, 1, false, 0, false);
            var rare = new CardSnapshot("RARE_TEST_CARD", "稀有测试", CardCategory.Skill, 1, false, 0, false);
            var bad = new CardSnapshot("BAD_TEST_CARD", "负面测试", CardCategory.Skill, 1, false, 0, false);

            int dStrong = model!.ComputeDraftCardDeltaScore(baseState, strong);
            int dRare = model.ComputeDraftCardDeltaScore(baseState, rare);
            int dBad = model.ComputeDraftCardDeltaScore(baseState, bad);
            int dRelic = model.ComputeRelicDeltaScore(baseState, "ANCHOR");
            int dRem = model.ComputeCardRemovalDeltaScore(
                baseState with { Deck = new[] { bad } }, bad, goldCost: 75);

            Assert.True(dStrong > dRare && dRare >= 0, $"Expected shrinkage dStrong({dStrong}) > dRare({dRare}) >= 0");
            Assert.Equal(-22, dBad);
            Assert.Equal(22, dRelic);
            Assert.Equal(18, dRem);
        }
        finally
        {
            OverworldValueModel.SetOverrideForTesting(null);
        }
    }

    [Fact]
    public void V57_OverworldValueModel_IntegratesWithDraftRelicAndShopAnalyzers()
    {
        string json = BuildSyntheticValueModelJson(
            blendLrWeight: 1.0,
            wCardStrong: 0.7f, nStrong: 300,
            wRelicGood: 0.8f, nRelic: 300);
        var model = OverworldValueModel.LoadFromJson(json, "test_integ");
        Assert.NotNull(model);

        var deck = Enumerable.Repeat(
            new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6), 6)
            .Concat(Enumerable.Repeat(
                new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5), 5))
            .ToList();
        var burningPact = new CardSnapshot("BURNING_PACT", "燃烧契约", CardCategory.Skill, 1, false, 0, false, CardRoles.Draw | CardRoles.ExhaustSynergy, DrawAmount: 2, ExhaustsSelectedHandCards: 1);

        // Baseline without ML
        OverworldValueModel.SetOverrideForTesting(null);
        int baseDraft = DraftSynergyRanker.EvaluateAll(deck, new[] { burningPact }, 1, 60, 80, 6, "QUEEN_BOSS", 10, new[] { "BURNING_BLOOD" }, 20, 150, 3)
            .RankedOptions.First(o => !o.IsSkip).Score;
        int baseRelic = RelicEvaluator.ScoreRelic("ANCHOR", "船锚", "战斗开始获得10格挡", deck, 1, 60, 80, 6, 3, new[] { "BURNING_BLOOD" }, 20, 150, "QUEEN_BOSS");
        var shopItems = new[]
        {
            new ShopItemCandidate(0, ShopItemKind.Card, "BURNING_PACT", "燃烧契约", 70, true, Card: burningPact),
            new ShopItemCandidate(1, ShopItemKind.Relic, "ANCHOR", "船锚", 150, true, DescriptionText: "战斗开始获得10格挡"),
            new ShopItemCandidate(2, ShopItemKind.CardRemoval, "CARD_REMOVAL", "删牌服务", 75, true)
        };
        var baseShop = ShopAnalyzer.EvaluateAllCandidates(shopItems, deck, 200, 1, 60, 80, 0, 3, 6, "QUEEN_BOSS", 10, false, 20, 3, new[] { "BURNING_BLOOD" });

        try
        {
            OverworldValueModel.SetOverrideForTesting(model, alphaOverride: 160.0);
            var mlDraftRes = DraftSynergyRanker.EvaluateAll(deck, new[] { burningPact }, 1, 60, 80, 6, "QUEEN_BOSS", 10, new[] { "BURNING_BLOOD" }, 20, 150, 3)
                .RankedOptions.First(o => !o.IsSkip);
            int mlRelic = RelicEvaluator.ScoreRelic("ANCHOR", "船锚", "战斗开始获得10格挡", deck, 1, 60, 80, 6, 3, new[] { "BURNING_BLOOD" }, 20, 150, "QUEEN_BOSS");
            var mlShop = ShopAnalyzer.EvaluateAllCandidates(shopItems, deck, 200, 1, 60, 80, 0, 3, 6, "QUEEN_BOSS", 10, false, 20, 3, new[] { "BURNING_BLOOD" });

            Assert.True(mlDraftRes.Score > baseDraft, $"Expected ML draft {mlDraftRes.Score} > base {baseDraft}");
            Assert.Contains("[ML +", mlDraftRes.OneLineReason);
            Assert.True(mlRelic >= baseRelic, $"Expected ML relic {mlRelic} >= base {baseRelic}");
            Assert.True(mlShop[2].Score > baseShop[2].Score, $"Expected ML card removal {mlShop[2].Score} > base {baseShop[2].Score}");
            Assert.Contains("[ML +", mlShop[2].Reason);
        }
        finally
        {
            OverworldValueModel.SetOverrideForTesting(null);
        }
    }

    [Fact]
    public void V58_SlowPower_OrdersSkillsBeforeHeavyAttackAndComputesExactDamage()
    {
        var skill = new CardSnapshot(
            "DEFEND_IRONCLAD", "防御", CardCategory.Skill, 0, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var heavyAtk = new CardSnapshot(
            "BLUDGEON", "重锤", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 30);
        var slowEnemy = new EnemyCombatSnapshot(
            0, "GIANT_HEAD", "石化雕像", Hp: 39, MaxHp: 39, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) },
            HasSlow: true,
            SlowStacks: 0);
        var snap = new CombatSnapshot(
            "SLOW_TEST", 2, 42, 1, 1, 60, 80, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { slowEnemy },
            DrawPile: Array.Empty<CardSnapshot>(),
            Hand: new[] { heavyAtk, skill, skill, skill },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>());

        var sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        var best = sol.RecommendedPlans[0];
        Assert.True(best.IsFullLethal, $"Expected lethal with Slow ordering; got tag={best.Tag}, dmg={best.TotalDamageDealt}, steps={string.Join(",", best.Steps.Select(s => s.CardId))}");
        Assert.Equal("BLUDGEON", best.Steps[^1].CardId);
    }

    [Fact]
    public void V58_SlowPower_CombinesMultiplicativelyWithVulnerableAndResetsNextTurn()
    {
        int hp = 100, blk = 0, slip = 0, shell = -1, flutter = 0;
        bool hasBeenHit = false;
        int dealt = CombatDamageCalculator.SimulateAttackOnEnemyExtended(
            basePreviewDamage: 10,
            hits: 1,
            enemyWasAlreadyVulnerable: true,
            enemyIsNowVulnerable: true,
            addedPlayerStrength: 0,
            playerIsWeak: false,
            enemyIsIntangible: false,
            firstHitBlockAmount: 0,
            thornsDamage: 0,
            enemyHp: ref hp,
            enemyBlock: ref blk,
            enemySlippery: ref slip,
            enemyHardenedShellRemaining: ref shell,
            enemyHasBeenHit: ref hasBeenHit,
            enemyFlutterStacks: ref flutter,
            out _,
            out _,
            enemySlowStacks: 3);
        Assert.Equal(19, dealt); // floor(10 * 1.5 * 1.3) = 19

        // Verify next-turn snapshot resets SlowStacks to 0 while keeping HasSlow = true
        var skill = new CardSnapshot("DEFEND_IRONCLAD", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5);
        var atk = new CardSnapshot("STRIKE_IRONCLAD", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);
        var enemy = new EnemyCombatSnapshot(0, "GIANT_HEAD", "石化雕像", Hp: 80, MaxHp: 80, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) }, HasSlow: true, SlowStacks: 2);
        var root = new CombatSnapshot(
            "SLOW_RESET", 2, 42, 1, 1, 60, 80, 0, 2, 2, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            DrawPile: new[] { atk, atk, atk, atk, atk },
            Hand: new[] { skill, skill },
            DiscardPile: Array.Empty<CardSnapshot>(),
            ExhaustPile: Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantDrawStream: new[] { atk, atk, atk, atk, atk });
        var sol = TurnPlanSolver.Solve(root);
        Assert.NotEmpty(sol.RecommendedPlans);
        // On T2 with Slow reset to 0 and 2 energy, two 6-dmg strikes deal 12 (not 14+ from leftover Slow=2/4)
        var t2Enemy = new EnemyCombatSnapshot(0, "GIANT_HEAD", "石化雕像", Hp: 15, MaxHp: 80, Block: 0,
            AttackHits: Array.Empty<AttackHitGroup>(), HasSlow: true, SlowStacks: 0);
        var t2Snap = root with { Enemies = new[] { t2Enemy }, Hand = new[] { atk, atk }, RoundNumber = 2, TurnNumber = 2 };
        var t2Sol = TurnPlanSolver.Solve(t2Snap);
        Assert.False(t2Sol.RecommendedPlans[0].IsFullLethal); // 6 + 6.6(floor 6) = 12 < 15
    }

    // ==================== Silent (静默猎手) P0 Physics & Overworld Tests ====================

    [Fact]
    public void Silent_BladeDance_GeneratesShivsAndSolvesLethalWithAccuracyAndAfterimage()
    {
        // Enemy has 42 HP, hitting 10. Player has NoBlock + Accuracy(4) + Afterimage(1).
        // BladeDance generates 3 Shivs (each 4+4 = 8 dmg -> 24 dmg), plus Finisher hits 3 times (6*3 = 18 dmg) -> 42 LETHAL!
        // Also Afterimage is Unpowered so 5 cards played grant 5 Block even under NoBlock!
        var enemy = new EnemyCombatSnapshot(0, "GREMLIN_NOB", "大块头", Hp: 42, MaxHp: 60, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var powers = new PlayerDefensePowers(NoBlock: true, Accuracy: 4);
        var allPowers = new[] { new PowerInfoSnapshot("AFTERIMAGE_POWER", "余像", 1, false) };
        var hand = new[]
        {
            new CardSnapshot("BLADE_DANCE", "刀刃之舞", CardCategory.Skill, 1, false, 0, false,
                CardRoles.FrontloadDamage, CardDynamics.Exhaust, GeneratesShivs: 3),
            new CardSnapshot("FINISHER", "终结技", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6, Hits: 1,
                HitsEqualAttacksPlayedThisTurn: true)
        };
        var snap = new CombatSnapshot("SILENT_SHIV", 0, 4, 1, 1, 50, 70, 0, 2, 3, 0, 5,
            powers, new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            AllPlayerPowers: allPowers);

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        TurnPlanOption best = sol.RecommendedPlans[0];
        Assert.True(best.IsFullLethal, $"Expected lethal with BladeDance+Accuracy+Finisher; got dmg={best.TotalDamageDealt}, steps={string.Join(",", best.Steps.Select(s => s.CardId))}");
        Assert.Equal("BLADE_DANCE", best.Steps[0].CardId);
        Assert.Equal("FINISHER", best.Steps[^1].CardId);
        Assert.Equal(42, best.TotalDamageDealt);

        // Verify Afterimage grants unpowered block even under NoBlockPower
        var tankyEnemy = enemy with { Hp = 200, AttackHits = new[] { new AttackHitGroup(5, 1) } };
        var blkSnap = snap with { Enemies = new[] { tankyEnemy } };
        CombatSolutionSummary blkSol = TurnPlanSolver.Solve(blkSnap);
        Assert.Equal(0, blkSol.RecommendedPlans[0].ExpectedHpLost); // 5 card plays -> 5 Afterimage block >= 5 incoming!
    }

    [Fact]
    public void Silent_DiscardAndSly_TriggersTacticianReflexUntouchableAndToughBandages()
    {
        var enemy = new EnemyCombatSnapshot(0, "SLAVER", "奴隶贩子", Hp: 60, MaxHp: 60, Block: 0,
            AttackHits: new[] { new AttackHitGroup(20, 1) });
        var relics = new[] { new RelicSnapshot("TOUGH_BANDAGES", "结实绷带", "每弃置一张牌获得3点格挡。") };
        var hand = new[]
        {
            new CardSnapshot("SURVIVOR", "生存者", CardCategory.Skill, 1, false, 0, false,
                CardRoles.Block | CardRoles.DiscardSynergy, EffectiveBlock: 8, DiscardsSelectedHandCards: 1),
            new CardSnapshot("UNTOUCHABLE", "触不可及", CardCategory.Skill, 2, false, 0, false,
                CardRoles.Block | CardRoles.Sly | CardRoles.DiscardSynergy, EffectiveBlock: 6),
            new CardSnapshot("PREPARED", "早有准备", CardCategory.Skill, 0, false, 0, false,
                CardRoles.Draw | CardRoles.DiscardSynergy, DrawAmount: 1, DiscardsSelectedHandCards: 1),
            new CardSnapshot("TACTICIAN", "战术大师", CardCategory.Skill, 3, false, 0, false,
                CardRoles.EnergyOrStars | CardRoles.Sly | CardRoles.DiscardSynergy, GainsEnergy: 1),
            new CardSnapshot("REFLEX", "本能反应", CardCategory.Skill, 3, false, 0, false,
                CardRoles.Draw | CardRoles.Sly | CardRoles.DiscardSynergy, DrawAmount: 2)
        };
        var snap = new CombatSnapshot("SILENT_SLY", 0, 5, 1, 1, 50, 70, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Relics: relics);

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        TurnPlanOption best = sol.RecommendedPlans[0];
        // Survivor(8) + ToughBandages(3) + Untouchable(6) = 17 + ToughBandages(3) from Prepared = 20 -> 0 HP lost!
        Assert.Equal(0, best.ExpectedHpLost);
        Assert.Contains(best.Steps, s => s.CardId == "SURVIVOR");
        Assert.Contains(best.Steps, s => s.CardId == "PREPARED");
    }

    [Fact]
    public void Silent_WholeHandDiscard_NeverSchedulesGhostCardsAfterShadowStepOrCalculatedGamble()
    {
        var enemy = new EnemyCombatSnapshot(0, "SENTINEL", "哨卫", Hp: 100, MaxHp: 100, Block: 0,
            AttackHits: new[] { new AttackHitGroup(12, 1) });
        var hand = new[]
        {
            new CardSnapshot("SHADOW_STEP", "暗影步", CardCategory.Skill, 1, false, 0, false,
                CardRoles.DiscardSynergy | CardRoles.BuffScaling, DiscardsAllHand: true, GrantsDoubleDamageNextTurn: true),
            new CardSnapshot("CALCULATED_GAMBLE", "精密计算", CardCategory.Skill, 0, false, 0, false,
                CardRoles.DiscardSynergy | CardRoles.Draw, CardDynamics.Exhaust, DiscardsAllHand: true, DiscardsAllHandAndDrawsSame: true),
            new CardSnapshot("STRIKE_SILENT", "打击", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6),
            new CardSnapshot("DEFEND_SILENT", "防御", CardCategory.Skill, 1, false, 0, false,
                CardRoles.Block, EffectiveBlock: 5)
        };
        var snap = new CombatSnapshot("SILENT_GHOST", 1, 20, 1, 1, 60, 70, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        foreach (TurnPlanOption plan in sol.RecommendedPlans)
        {
            int ssIdx = plan.Steps.ToList().FindIndex(s => s.CardId == "SHADOW_STEP");
            if (ssIdx >= 0)
            {
                Assert.Equal(plan.Steps.Count - 1, ssIdx); // Nothing from discarded hand may be scheduled after ShadowStep!
            }
            int cgIdx = plan.Steps.ToList().FindIndex(s => s.CardId == "CALCULATED_GAMBLE");
            if (cgIdx >= 0)
            {
                Assert.Equal(plan.Steps.Count - 1, cgIdx); // Without Clairvoyant draws, nothing from discarded hand may follow CalculatedGamble!
            }
        }
    }

    [Fact]
    public void Silent_AccelerantAndSneckoSkull_MultiTriggerPoisonKillsBeforeEnemyAttack()
    {
        // Formula: k * P - k*(k-1)/2
        Assert.Equal(10, CombatDamageCalculator.ComputePoisonTurnDamage(10, accelerant: 0));
        Assert.Equal(19, CombatDamageCalculator.ComputePoisonTurnDamage(10, accelerant: 1)); // 10 + 9
        Assert.Equal(27, CombatDamageCalculator.ComputePoisonTurnDamage(10, accelerant: 2)); // 10 + 9 + 8
        Assert.Equal(6, CombatDamageCalculator.ComputePoisonTurnDamage(3, accelerant: 5));   // capped at k=3: 3+2+1
        Assert.Equal(3, CombatDamageCalculator.ComputePoisonTurnDamage(10, accelerant: 2, enemyIsIntangible: true)); // capped at 1 per trigger

        // Live solver check: Enemy HP 11, Poison 0, attacking for 25. DeadlyPoison(5) + SneckoSkull(+1) = 6 poison.
        // With Accelerant(1): 6 + 5 = 11 >= 11 -> kills BEFORE attacking (0 HP lost)!
        var enemy = new EnemyCombatSnapshot(0, "SNAKE", "蛇", Hp: 11, MaxHp: 50, Block: 20,
            AttackHits: new[] { new AttackHitGroup(25, 1) });
        var hand = new[]
        {
            new CardSnapshot("DEADLY_POISON", "致命毒药", CardCategory.Skill, 1, false, 0, false,
                CardRoles.OtherDebuff, RequiresEnemyTarget: true, AppliesPoison: 5)
        };
        var snap = new CombatSnapshot("SILENT_ACCEL", 1, 18, 1, 1, 30, 70, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(Accelerant: 1), new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            Relics: new[] { new RelicSnapshot("SNECKO_SKULL", "异蛇头骨", "每当施加中毒额外+1。") });

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.Single(sol.RecommendedPlans);
        Assert.True(sol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(0, sol.RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void Silent_Outbreak_ImmediateTriggerKillsAndBubbleBubbleSkipsUnpoisoned()
    {
        // Outbreak applies 9 poison AoE and immediately triggers poison (9 dmg). Enemy has 9 HP -> killed immediately!
        var enemy = new EnemyCombatSnapshot(0, "CULTIST", "邪教徒", Hp: 9, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(15, 1) });
        var hand = new[]
        {
            new CardSnapshot("OUTBREAK", "毒性爆发", CardCategory.Skill, 3, false, 0, false,
                CardRoles.AoE | CardRoles.OtherDebuff, TargetAllEnemies: true, AppliesPoison: 9, TriggersPoisonImmediately: true)
        };
        var snap = new CombatSnapshot("SILENT_OUTBREAK", 1, 18, 1, 1, 30, 70, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.True(sol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal(0, sol.RecommendedPlans[0].ExpectedHpLost);

        // BubbleBubble on unpoisoned enemy (0 poison) MUST NOT be played!
        var unpoisonedEnemy = new EnemyCombatSnapshot(0, "MOB", "小怪", Hp: 50, MaxHp: 50, Block: 0, Poison: 0);
        var bbHand = new[]
        {
            new CardSnapshot("BUBBLE_BUBBLE", "咕嘟冒泡", CardCategory.Skill, 1, false, 0, false,
                CardRoles.OtherDebuff, RequiresEnemyTarget: true, AppliesPoison: 9, RequiresTargetPoisoned: true)
        };
        var bbSnap = new CombatSnapshot("SILENT_BB", 1, 18, 1, 1, 50, 70, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { unpoisonedEnemy }, Array.Empty<CardSnapshot>(), bbHand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary bbSol = TurnPlanSolver.Solve(bbSnap);
        Assert.DoesNotContain(bbSol.RecommendedPlans[0].Steps, s => s.CardId == "BUBBLE_BUBBLE");
    }

    [Fact]
    public void Silent_Mirage_DynamicBlockIncreasesAfterPoisonApplied()
    {
        // Enemy has 0 poison, attacking for 8. Hand: DeadlyPoison(8) + Mirage (block = total enemy poison).
        // DeadlyPoison MUST be played BEFORE Mirage to get 8 block and take 0 HP lost!
        var enemy = new EnemyCombatSnapshot(0, "BRUTE", "蛮徒", Hp: 80, MaxHp: 80, Block: 0, Poison: 0,
            AttackHits: new[] { new AttackHitGroup(8, 1) });
        var hand = new[]
        {
            new CardSnapshot("MIRAGE", "蜃景", CardCategory.Skill, 1, false, 0, false,
                CardRoles.Block, CardDynamics.Exhaust, BlockEqualsTotalEnemyPoison: true),
            new CardSnapshot("DEADLY_POISON", "致命毒药", CardCategory.Skill, 1, false, 0, false,
                CardRoles.OtherDebuff, RequiresEnemyTarget: true, AppliesPoison: 8)
        };
        var snap = new CombatSnapshot("SILENT_MIRAGE", 1, 20, 1, 1, 50, 70, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        TurnPlanOption best = sol.RecommendedPlans[0];
        Assert.Equal(0, best.ExpectedHpLost);
        Assert.Equal("DEADLY_POISON", best.Steps[0].CardId);
        Assert.Equal("MIRAGE", best.Steps[1].CardId);
    }

    [Fact]
    public void Silent_Sidestep_DoesNotGrantImmediateEnergyAndCarriesToNextTurn()
    {
        // Sidestep costs 0, grants 0 immediate energy, +1 next turn energy.
        // With 0 energy now and a 1-cost Strike in hand, solver MUST NOT think Sidestep lets it play Strike!
        var enemy = new EnemyCombatSnapshot(0, "DUMMY", "木桩", Hp: 6, MaxHp: 6, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var hand = new[]
        {
            new CardSnapshot("SIDESTEP", "侧步", CardCategory.Skill, 0, false, 0, false,
                CardRoles.EnergyOrStars, GainsEnergy: 0, EnergyNextTurnAmount: 1),
            new CardSnapshot("STRIKE_SILENT", "打击", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6)
        };
        var snap = new CombatSnapshot("SILENT_SIDESTEP", 0, 5, 1, 1, 50, 70, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.False(sol.RecommendedPlans[0].IsFullLethal);
        Assert.DoesNotContain(sol.RecommendedPlans[0].Steps, s => s.CardId == "STRIKE_SILENT");
    }

    [Fact]
    public void Silent_ShadowmeldAndBulletTimeAndPounceAndBurstPlus()
    {
        // 1) Shadowmeld (1E, 2x block this turn) before Defend (5 -> 10) vs 10 incoming -> 0 HP lost!
        var enemy10 = new EnemyCombatSnapshot(0, "MOB", "怪", Hp: 80, MaxHp: 80, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var smSnap = new CombatSnapshot("SM", 1, 20, 1, 1, 50, 70, 0, 2, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy10 }, Array.Empty<CardSnapshot>(),
            new[]
            {
                new CardSnapshot("DEFEND_SILENT", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
                new CardSnapshot("SHADOWMELD", "融入暗影", CardCategory.Skill, 1, false, 0, false, CardRoles.Block | CardRoles.BuffScaling, AppliesShadowmeld: 1)
            },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        var smSol = TurnPlanSolver.Solve(smSnap);
        Assert.Equal(0, smSol.RecommendedPlans[0].ExpectedHpLost);
        Assert.Equal("SHADOWMELD", smSol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal("DEFEND_SILENT", smSol.RecommendedPlans[0].Steps[1].CardId);

        // 2) BulletTime sets hand free (3E BulletTime + two 2E 10-dmg attacks -> 20 lethal)
        var enemy20 = enemy10 with { Hp = 20 };
        var btSnap = smSnap with
        {
            Enemies = new[] { enemy20 },
            Energy = 3,
            Hand = new[]
            {
                new CardSnapshot("BULLET_TIME", "子弹时间", CardCategory.Skill, 3, false, 0, false, CardRoles.EnergyOrStars, SetsHandFreeThisTurn: true, AppliesNoDraw: true),
                new CardSnapshot("HEAVY_A", "重击A", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10),
                new CardSnapshot("HEAVY_B", "重击B", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10)
            }
        };
        var btSol = TurnPlanSolver.Solve(btSnap);
        Assert.True(btSol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("BULLET_TIME", btSol.RecommendedPlans[0].Steps[0].CardId);

        // 3) Pounce grants free next Skill (2E Pounce 14 dmg + 2E free LegSweep 11 block -> 0 HP lost)
        var pSnap = smSnap with
        {
            Enemies = new[] { enemy10 },
            Energy = 2,
            Hand = new[]
            {
                new CardSnapshot("POUNCE", "猛扑", CardCategory.Attack, 2, false, 0, false, CardRoles.FrontloadDamage | CardRoles.EnergyOrStars, RequiresEnemyTarget: true, BaseDamage: 14, GrantsFreeSkill: 1),
                new CardSnapshot("LEG_SWEEP", "扫腿", CardCategory.Skill, 2, false, 0, false, CardRoles.Block, EffectiveBlock: 11)
            }
        };
        var pSol = TurnPlanSolver.Solve(pSnap);
        Assert.Equal(0, pSol.RecommendedPlans[0].ExpectedHpLost);
        Assert.Equal("POUNCE", pSol.RecommendedPlans[0].Steps[0].CardId);

        // 4) Burst+ (2 charges) plays two subsequent Skills twice (5*2 + 5*2 = 20 block vs 20 incoming)
        var enemy20Hit = enemy10 with { AttackHits = new[] { new AttackHitGroup(20, 1) } };
        var bSnap = smSnap with
        {
            Enemies = new[] { enemy20Hit },
            Energy = 3,
            Hand = new[]
            {
                new CardSnapshot("BURST", "爆发+", CardCategory.Skill, 1, false, 0, true, CardRoles.BuffScaling, AppliesBurstStacks: 2),
                new CardSnapshot("DEF1", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5),
                new CardSnapshot("DEF2", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
            }
        };
        var bSol = TurnPlanSolver.Solve(bSnap);
        Assert.Equal(0, bSol.RecommendedPlans[0].ExpectedHpLost);
        Assert.Equal("BURST", bSol.RecommendedPlans[0].Steps[0].CardId);
    }

    [Fact]
    public void Silent_Expose_StripsBlockAndArtifactBeforeVulnerable()
    {
        // Enemy has 15 HP, 30 Block, 2 Artifact. Hand: Expose (0E, strip block+artifact, apply 2 Vuln) + Strike (10 dmg -> 15 with Vuln!).
        var enemy = new EnemyCombatSnapshot(0, "GUARDIAN", "守卫", Hp: 15, MaxHp: 80, Block: 30, Artifact: 2,
            AttackHits: new[] { new AttackHitGroup(12, 1) });
        var hand = new[]
        {
            new CardSnapshot("EXPOSE", "暴露", CardCategory.Skill, 0, false, 0, false,
                CardRoles.Vulnerable, CardDynamics.Exhaust, RequiresEnemyTarget: true, AppliesVulnerable: 2, StripsBlockAndArtifact: true),
            new CardSnapshot("STRIKE_SILENT", "打击", CardCategory.Attack, 1, false, 0, false,
                CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10)
        };
        var snap = new CombatSnapshot("SILENT_EXPOSE", 1, 20, 1, 1, 50, 70, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy }, Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);
        Assert.True(sol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("EXPOSE", sol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal("STRIKE_SILENT", sol.RecommendedPlans[0].Steps[1].CardId);
    }

    [Fact]
    public void Silent_EscapePlan_ClairvoyantSkillVsAttackDrawBlockAccuracy()
    {
        var enemy = new EnemyCombatSnapshot(0, "MOB", "怪", Hp: 80, MaxHp: 80, Block: 0,
            AttackHits: new[] { new AttackHitGroup(5, 1) });
        var esc = new CardSnapshot("ESCAPE_PLAN", "逃脱计划", CardCategory.Skill, 0, false, 0, false,
            CardRoles.Draw | CardRoles.Block, DrawAmount: 1, EffectiveBlock: 0, ConditionalSkillDrawBlock: 5);
        var drawSkill = new CardSnapshot("DEFEND_SILENT", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);
        var drawAtk = new CardSnapshot("STRIKE_SILENT", "打击", CardCategory.Attack, 1, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 6);

        // Clairvoyant sees Skill on top -> EscapePlan grants +5 block -> 0 HP lost
        var skillSnap = new CombatSnapshot("EP_S", 0, 5, 1, 1, 50, 70, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(), new[] { enemy }, new[] { drawSkill }, new[] { esc }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true, ClairvoyantDrawStream: new[] { drawSkill });
        Assert.Equal(0, TurnPlanSolver.Solve(skillSnap).RecommendedPlans[0].ExpectedHpLost);

        // Clairvoyant sees Attack on top -> EscapePlan grants 0 block -> 5 HP lost
        var atkSnap = skillSnap with { DrawPile = new[] { drawAtk }, ClairvoyantDrawStream = new[] { drawAtk } };
        Assert.Equal(5, TurnPlanSolver.Solve(atkSnap).RecommendedPlans[0].ExpectedHpLost);
    }

    [Fact]
    public void Silent_PinpointAndPreciseCutAndFlechettesAndTracking_DynamicSequencing()
    {
        // 1) Pinpoint (3E, 15 dmg, -1E per skill played): 2x Defend(0E) then Pinpoint (1E) kills 15 HP!
        var e15 = new EnemyCombatSnapshot(0, "MOB", "怪", Hp: 15, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) });
        var ppSnap = new CombatSnapshot("PP", 1, 20, 1, 1, 50, 70, 0, 1, 3, 0, 5,
            new PlayerDefensePowers(), new[] { e15 }, Array.Empty<CardSnapshot>(),
            new[]
            {
                new CardSnapshot("D1", "技1", CardCategory.Skill, 0, false, 0, false, CardRoles.Block, EffectiveBlock: 2),
                new CardSnapshot("D2", "技2", CardCategory.Skill, 0, false, 0, false, CardRoles.Block, EffectiveBlock: 2),
                new CardSnapshot("PINPOINT", "精准打击", CardCategory.Attack, 3, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 15, CostReducedPerSkillPlayed: true)
            },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());
        var ppSol = TurnPlanSolver.Solve(ppSnap);
        Assert.True(ppSol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("PINPOINT", ppSol.RecommendedPlans[0].Steps[^1].CardId);

        // 2) PreciseCut (0E, base 13, -2 per other card in hand): play other card first -> deals 13 not 11!
        var e13 = e15 with { Hp = 13 };
        var pcSnap = ppSnap with
        {
            Enemies = new[] { e13 },
            Energy = 1,
            Hand = new[]
            {
                new CardSnapshot("PRECISE_CUT", "精确切击", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 13, DamageDecreasesPerHandCard: 2),
                new CardSnapshot("D1", "技1", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5)
            }
        };
        var pcSol = TurnPlanSolver.Solve(pcSnap);
        Assert.True(pcSol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("PRECISE_CUT", pcSol.RecommendedPlans[0].Steps[^1].CardId);

        // 3) Flechettes (1E, 5 dmg per Skill remaining in hand): MUST be played BEFORE spending Skills!
        var flSnap = ppSnap with
        {
            Enemies = new[] { e15 },
            Energy = 2,
            Hand = new[]
            {
                new CardSnapshot("FLECHETTES", "飞镖", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 5, Hits: 1, HitsEqualHandSkills: true),
                new CardSnapshot("S1", "技1", CardCategory.Skill, 0, false, 0, false, CardRoles.Block, EffectiveBlock: 2),
                new CardSnapshot("S2", "技2", CardCategory.Skill, 0, false, 0, false, CardRoles.Block, EffectiveBlock: 2),
                new CardSnapshot("S3", "技3", CardCategory.Skill, 0, false, 0, false, CardRoles.Block, EffectiveBlock: 2)
            }
        };
        var flSol = TurnPlanSolver.Solve(flSnap);
        Assert.True(flSol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("FLECHETTES", flSol.RecommendedPlans[0].Steps[0].CardId);

        // 4) Tracking (+50% dmg vs Weak enemies): Neutralize (0E, 3 dmg + Weak) -> Strike (10 -> 15 dmg) = 18 lethal!
        var e18 = e15 with { Hp = 18 };
        var trSnap = ppSnap with
        {
            Enemies = new[] { e18 },
            Energy = 1,
            PlayerPowers = new PlayerDefensePowers(TrackingPercent: 50),
            Hand = new[]
            {
                new CardSnapshot("NEUTRALIZE", "中和", CardCategory.Attack, 0, false, 0, false, CardRoles.FrontloadDamage | CardRoles.Weak, RequiresEnemyTarget: true, BaseDamage: 3, AppliesWeak: 1),
                new CardSnapshot("STRIKE_SILENT", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 10)
            }
        };
        var trSol = TurnPlanSolver.Solve(trSnap);
        Assert.True(trSol.RecommendedPlans[0].IsFullLethal);
        Assert.Equal("NEUTRALIZE", trSol.RecommendedPlans[0].Steps[0].CardId);
        Assert.Equal("STRIKE_SILENT", trSol.RecommendedPlans[0].Steps[1].CardId);
    }

    [Fact]
    public void Silent_CardSelectionScorer_NightmareClonesBestCardNotCurse_AndHandTrickPicksHighCostSkill()
    {
        var curse = new CardSnapshot("DECAY", "腐朽", CardCategory.Curse, -1, false, 0, false);
        var strike = new CardSnapshot("STRIKE_SILENT", "打击", CardCategory.Attack, 1, false, 0, false, CardRoles.FrontloadDamage, BaseDamage: 6);
        var footwork = new CardSnapshot("FOOTWORK", "灵动步伐", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, GainsDexterity: 2);
        var defend = new CardSnapshot("DEFEND_SILENT", "防御", CardCategory.Skill, 1, false, 0, false, CardRoles.Block, EffectiveBlock: 5);
        var legSweep = new CardSnapshot("LEG_SWEEP", "扫腿", CardCategory.Skill, 2, false, 0, false, CardRoles.Block | CardRoles.Weak, EffectiveBlock: 11, AppliesWeak: 2);
        var slyCard = new CardSnapshot("TACTICIAN", "战术大师", CardCategory.Skill, 3, false, 0, false, CardRoles.Sly | CardRoles.EnergyOrStars);

        Assert.True(CardSelectionScorer.ScoreForNightmareClone(curse) < 0);
        Assert.True(CardSelectionScorer.ScoreForNightmareClone(strike) < 0);
        Assert.True(CardSelectionScorer.ScoreForNightmareClone(footwork) > CardSelectionScorer.ScoreForNightmareClone(strike));
        Assert.True(CardSelectionScorer.ScoreForNightmareClone(footwork) > CardSelectionScorer.ScoreForNightmareClone(curse));

        Assert.True(CardSelectionScorer.ScoreForApplySly(legSweep) > CardSelectionScorer.ScoreForApplySly(defend));
        Assert.True(CardSelectionScorer.ScoreForApplySly(slyCard) < 0);
        Assert.True(CardSelectionScorer.ScoreForApplySly(strike) < 0);
    }

    [Fact]
    public void Silent_PoisonAndCunningPotions_EvaluatedNonZero()
    {
        var enemy = new EnemyCombatSnapshot(0, "ELITE_MOB", "精英", Hp: 12, MaxHp: 80, Block: 15,
            AttackHits: new[] { new AttackHitGroup(18, 1) });
        var poisonPot = new PotionSnapshot("POISON_POTION", "毒药水", "施加6层中毒。", true, false, Poison: 6);
        var cunningPot = new PotionSnapshot("CUNNING_POTION", "诡计药水", "将3张已升级的小刀加入手牌。", true, false, GeneratesUpgradedShivs: 3);

        var snap = new CombatSnapshot("SILENT_POTS", 1, 22, 1, 1, 40, 70, 0, 0, 3, 0, 5,
            new PlayerDefensePowers(Accelerant: 1), new[] { enemy }, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Elite", Potions: new[] { poisonPot, cunningPot });

        var defOut = CombatDamageCalculator.SimulateEndOfTurnDefense(0, snap.PlayerPowers, snap.Enemies);
        var decisions = PotionValueEvaluator.EvaluateAll(snap, Array.Empty<TurnPlanOption>(), defOut, 4.0);
        var pDec = decisions.First(d => d.Potion.Id == "POISON_POTION");
        var cDec = decisions.First(d => d.Potion.Id == "CUNNING_POTION");

        Assert.True(pDec.EstimatedHpSavedEv > 0);
        Assert.True(pDec.ShouldUse); // 6 poison with Accelerant(1) = 11 -> wait, HP 12, with boss/elite dotEV > threshold
        Assert.True(cDec.EstimatedHpSavedEv > 0);
    }

    [Fact]
    public void OverworldValueModel_RejectsCrossCharacterModelMismatch()
    {
        string json = """
        {
          "version": "test",
          "character": "IRONCLAD",
          "ascension": 10,
          "num_runs": 100,
          "num_steps": 1000,
          "macro_count": 0,
          "synergy_count": 0,
          "scaled_count": 0,
          "blend_lr_weight": 1.0,
          "feature_names": ["card:FOOTWORK"],
          "feature_run_counts": [50],
          "scaler_mean": [0.0],
          "scaler_std": [1.0],
          "linear_weights": [1.5],
          "linear_bias": 0.0
        }
        """;
        var model = OverworldValueModel.LoadFromJson(json, "ironclad_test.json");
        Assert.NotNull(model);
        var card = new CardSnapshot("FOOTWORK", "灵动步伐", CardCategory.Power, 1, false, 0, false, CardRoles.BuffScaling, GainsDexterity: 2);
        var silentState = new OverworldFeatureState(0, 5, 60, 70, 100, 3, Array.Empty<CardSnapshot>(), CharacterId: "SILENT");
        var ironcladState = silentState with { CharacterId = "IRONCLAD" };

        Assert.Equal(0, model!.ComputeDraftCardDeltaScore(silentState, card));
        Assert.NotEqual(0, model.ComputeDraftCardDeltaScore(ironcladState, card));
    }

    [Fact]
    public void OverworldValueModel_SilentSchema_MatchesPythonSynergyFeatures()
    {
        // Build a silent_v1 JSON artifact with 13 macro + 8 silent_v1 synergy + 2 cards + 1 relic + 1 regime = 25 dims.
        var featNames = new[]
        {
            "macro:act_norm", "macro:floor_norm", "macro:hp_ratio", "macro:max_hp_norm",
            "macro:gold_norm", "macro:deck_size", "macro:upgraded_count", "macro:upgrade_ratio",
            "macro:basic_strikes", "macro:basic_defends", "macro:curses", "macro:relic_count", "macro:max_energy",
            "syn:shiv_scaler", "syn:poison_amp", "syn:discard_sly", "syn:weak_vuln_payoff",
            "syn:highhp_healrelic", "syn:late_thin", "syn:energy_draw_engine", "syn:dex_defense",
            "card:ACCURACY", "card:ACCELERANT", "relic:TOUGH_BANDAGES", "regime:explore_v45"
        };
        var runCounts = Enumerable.Repeat(40, featNames.Length).ToArray();
        var mean = new float[21];
        mean[3] = 0.1f; // base_max_hp norm offset
        mean[5] = 12.0f;
        var std = Enumerable.Repeat(1.0f, 21).ToArray();
        std[5] = 4.0f;
        var weights = new float[featNames.Length];
        weights[3] = 0.25f;  // max_hp_norm (uses base_max_hp = 70)
        weights[13] = 0.15f; // syn:shiv_scaler
        weights[14] = 0.12f; // syn:poison_amp
        weights[15] = 0.18f; // syn:discard_sly
        weights[16] = 0.08f; // syn:weak_vuln_payoff
        weights[17] = 0.10f; // syn:highhp_healrelic
        weights[18] = 0.05f; // syn:late_thin
        weights[19] = 0.09f; // syn:energy_draw_engine
        weights[20] = 0.06f; // syn:dex_defense
        weights[21] = 0.30f; // card:ACCURACY
        weights[22] = 0.20f; // card:ACCELERANT
        weights[23] = 0.40f; // relic:TOUGH_BANDAGES
        weights[24] = -0.10f; // regime:explore_v45

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            version = "overworld_value_v1_step",
            character = "SILENT",
            synergy_schema = "silent_v1",
            base_max_hp = 70,
            ascension = 10,
            num_runs = 60,
            num_steps = 800,
            macro_count = 13,
            synergy_count = 8,
            scaled_count = 21,
            latest_regime = "explore_v45",
            blend_lr_weight = 1.0,
            synergy_sets = new
            {
                curse_ids = new[] { "ASCENDERS_BANE" },
                heal_relics = new[] { "MEAT_ON_THE_BONE" },
                shiv_generators = new[] { "BLADE_DANCE", "CLOAK_AND_DAGGER", "NINJA_SCROLL" },
                shiv_scalers = new[] { "ACCURACY", "PHANTOM_BLADES", "SHURIKEN" },
                poison_sources = new[] { "DEADLY_POISON", "NOXIOUS_FUMES", "TWISTED_FUNNEL" },
                poison_amplifiers = new[] { "ACCELERANT", "OUTBREAK", "SNECKO_SKULL" },
                discard_enablers = new[] { "SURVIVOR", "ACROBATICS", "CALCULATED_GAMBLE" },
                discard_payoffs = new[] { "TACTICIAN", "REFLEX", "TOUGH_BANDAGES" },
                weak_vuln_sources = new[] { "NEUTRALIZE", "LEG_SWEEP", "PAPER_KRANE" },
                payoff_attacks = new[] { "PREDATOR", "DASH", "FINISHER" },
                draw_and_highcost_cards = new[] { "ACROBATICS", "PREDATOR", "LEG_SWEEP" },
                dex_sources = new[] { "FOOTWORK", "KUNAI" },
                block_skills = new[] { "DEFEND_SILENT", "LEG_SWEEP", "BACKFLIP" }
            },
            feature_names = featNames,
            feature_run_counts = runCounts,
            scaler_mean = mean,
            scaler_std = std,
            linear_weights = weights,
            linear_bias = -0.25f
        });

        var model = OverworldValueModel.LoadFromJson(json, "silent_test.json");
        Assert.NotNull(model);
        Assert.Equal("silent_v1", model!.Artifact.SynergySchema);
        Assert.Equal(70.0f, model.Artifact.BaseMaxHp);

        CardSnapshot Mk(string id, bool up = false) => new(id, id, CardCategory.Skill, 1, false, 0, up);
        var deck = new List<CardSnapshot>
        {
            Mk("STRIKE_SILENT"), Mk("DEFEND_SILENT"), Mk("NEUTRALIZE", up: true),
            Mk("SURVIVOR"), Mk("ASCENDERS_BANE"),
            Mk("BLADE_DANCE"), Mk("CLOAK_AND_DAGGER"),
            Mk("DEADLY_POISON"), Mk("NOXIOUS_FUMES"),
            Mk("ACROBATICS"), Mk("REFLEX"),
            Mk("LEG_SWEEP"), Mk("PREDATOR"), Mk("FOOTWORK")
        };
        var relics = new[] { "RING_OF_THE_SNAKE", "MEAT_ON_THE_BONE", "SHURIKEN", "SNECKO_SKULL", "PAPER_KRANE" };
        var silentState = new OverworldFeatureState(
            ActIndex: 1, Floor: 25, PlayerHp: 56, PlayerMaxHp: 85, Gold: 120, MaxEnergy: 4,
            Deck: deck, RelicIds: relics, CharacterId: "SILENT");

        double maxHpNorm = (85.0 - 70.0) / 30.0; // 0.5 (NOT Ironclad's 5/30)
        double floorNorm = 25.0 / 50.0;          // 0.5
        double hpRatio = 56.0 / 85.0;
        double dlen = deck.Count;                // 14
        double f13 = Math.Min(2, 6) * Math.Min(1, 4); // shiv_gen=2 * shiv_scl(SHURIKEN)=1 -> 2
        double f14 = Math.Min(2, 6) * Math.Min(1, 4); // poi_src=2 * poi_amp(SNECKO_SKULL)=1 -> 2
        double f15 = Math.Min(2, 6) * Math.Min(1, 4); // disc_enab=2 * disc_pay(REFLEX)=1 -> 2
        double f16 = Math.Min(3, 5) * Math.Min(1, 6); // wv_src(NEUT,LEG,KRANE)=3 * pay_atk(PRED)=1 -> 3
        double f17 = hpRatio * 1.0;                   // heal_relics(MEAT_ON_THE_BONE)=1
        double f18 = floorNorm * (15.0 / Math.Max(10.0, dlen));
        double f19 = Math.Max(0.0, 4.0 - 3.0) * Math.Min(3, 6); // draw_hc(ACRO,LEG,PRED)=3
        double f20 = Math.Min(1, 4) * Math.Min(2, 8); // dex_src(FOOTWORK)=1 * blk_skills(DEFEND,LEG)=2 -> 2

        double expectedLogit = -0.25
            + ((maxHpNorm - mean[3]) / std[3]) * weights[3]
            + f13 * weights[13] + f14 * weights[14] + f15 * weights[15] + f16 * weights[16]
            + f17 * weights[17] + f18 * weights[18] + f19 * weights[19] + f20 * weights[20]
            + weights[24];
        double expectedProb = 1.0 / (1.0 + Math.Exp(-expectedLogit));

        double actualProb = model.PredictWinProb(silentState);
        Assert.True(Math.Abs(actualProb - expectedProb) < 1e-5, $"Expected {expectedProb:F7}, got {actualProb:F7}");

        Assert.True(model.ComputeDraftCardDeltaScore(silentState, Mk("ACCURACY")) > 0);
        Assert.True(model.ComputeDraftCardDeltaScore(silentState, Mk("ACCELERANT")) > 0);
        Assert.True(model.ComputeRelicDeltaScore(silentState, "TOUGH_BANDAGES") > 0);

        var ironcladState = silentState with { CharacterId = "IRONCLAD" };
        Assert.Equal(0, model.ComputeDraftCardDeltaScore(ironcladState, Mk("ACCURACY")));
        Assert.Equal(0, model.ComputeRelicDeltaScore(ironcladState, "TOUGH_BANDAGES"));
    }

    [Fact]
    public void OverworldValueModel_IroncladSchema_BackwardCompatibleAndRejectsSilent()
    {
        var featNames = new[]
        {
            "macro:act_norm", "macro:floor_norm", "macro:hp_ratio", "macro:max_hp_norm",
            "macro:gold_norm", "macro:deck_size", "macro:upgraded_count", "macro:upgrade_ratio",
            "macro:basic_strikes", "macro:basic_defends", "macro:curses", "macro:relic_count", "macro:max_energy",
            "syn:exhaust_fnp", "syn:exhaust_de", "syn:selfhp_rupture", "syn:multihit_str",
            "syn:highhp_healrelic", "syn:late_thin", "syn:energy_highcost", "syn:vuln_attacks",
            "card:BURNING_PACT", "regime:sl_v44"
        };
        var runCounts = Enumerable.Repeat(80, featNames.Length).ToArray();
        var mean = new float[21];
        var std = Enumerable.Repeat(1.0f, 21).ToArray();
        var weights = new float[featNames.Length];
        weights[3] = 0.50f;  // max_hp_norm using base_max_hp = 80
        weights[13] = 0.40f; // syn:exhaust_fnp
        weights[21] = 0.25f; // card:BURNING_PACT

        string legacyJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            version = "overworld_value_v1_step",
            character = "IRONCLAD",
            ascension = 10,
            num_runs = 200,
            num_steps = 4000,
            macro_count = 13,
            synergy_count = 8,
            scaled_count = 21,
            latest_regime = "sl_v44",
            blend_lr_weight = 1.0,
            synergy_sets = new
            {
                curse_ids = new[] { "ASCENDERS_BANE" },
                exhaust_enablers = new[] { "BURNING_PACT", "TRUE_GRIT" },
                self_hp_cards = new[] { "OFFERING" },
                multihit_cards = new[] { "TWIN_STRIKE" },
                str_sources = new[] { "INFLAME" },
                heal_relics = new[] { "BURNING_BLOOD" },
                high_cost_cards = new[] { "BLUDGEON" },
                vuln_cards = new[] { "BASH" },
                real_attacks = new[] { "BASH" }
            },
            feature_names = featNames,
            feature_run_counts = runCounts,
            scaler_mean = mean,
            scaler_std = std,
            linear_weights = weights,
            linear_bias = 0.0f
        });

        var model = OverworldValueModel.LoadFromJson(legacyJson, "legacy_ironclad.json");
        Assert.NotNull(model);
        Assert.Equal("ironclad_v1", model!.Artifact.SynergySchema);
        Assert.Equal(80.0f, model.Artifact.BaseMaxHp);

        CardSnapshot Mk(string id) => new(id, id, CardCategory.Skill, 1, false, 0, false);
        var state = new OverworldFeatureState(
            ActIndex: 0, Floor: 10, PlayerHp: 80, PlayerMaxHp: 110, Gold: 100, MaxEnergy: 3,
            Deck: new[] { Mk("FEEL_NO_PAIN"), Mk("TRUE_GRIT") },
            RelicIds: new[] { "BURNING_BLOOD" },
            CharacterId: "IRONCLAD");

        double expectedLogit = ((110.0 - 80.0) / 30.0) * 0.50 + 1.0 * 0.40;
        double expectedProb = 1.0 / (1.0 + Math.Exp(-expectedLogit));
        Assert.True(Math.Abs(model.PredictWinProb(state) - expectedProb) < 1e-5);
        Assert.True(model.ComputeDraftCardDeltaScore(state, Mk("BURNING_PACT")) > 0);
        Assert.Equal(0, model.ComputeDraftCardDeltaScore(state with { CharacterId = "SILENT" }, Mk("BURNING_PACT")));
    }

    [Fact]
    public void Silent_BossDiesToPoison_CancelsMinionAttackAndClearsHandStatusPenalties()
    {
        var boss = new EnemyCombatSnapshot(0, "QUEEN_BOSS", "女王", Hp: 10, MaxHp: 400, Block: 0,
            Poison: 10, IsMinion: false,
            AllPowers: new[] { new PowerInfoSnapshot("POISON_POWER", "中毒", 10, true) });
        var minion = new EnemyCombatSnapshot(1, "TORCH_HEAD_AMALGAM", "火炬头聚合体", Hp: 150, MaxHp: 200, Block: 0,
            IsMinion: true, AttackHits: new[] { new AttackHitGroup(20, 1) },
            AllPowers: new[] { new PowerInfoSnapshot("MINION_POWER", "爪牙", 1, false) });
        var toxic = new CardSnapshot("TOXIC", "毒素", CardCategory.Status, 1, false, 0, false,
            Dynamics: CardDynamics.Unplayable);
        var wither = new CardSnapshot("WITHER", "凋萎", CardCategory.Status, -1, false, 0, false,
            Dynamics: CardDynamics.Unplayable);

        var defend = new CardSnapshot("DEFEND_SILENT", "防御", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block, EffectiveBlock: 5);

        var snap = new CombatSnapshot("SILENT_POISON_BOSS_MINION", 2, 49, 3, 1, 40, 70, 0, 3, 3, 0, 5,
            new PlayerDefensePowers(), new[] { boss, minion },
            Array.Empty<CardSnapshot>(),
            new[] { toxic, wither, defend },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            RoomTypeTag: "Boss");

        var sol = TurnPlanSolver.Solve(snap);
        Assert.Equal(0, sol.CurrentDefenseIfEndNow.ExactHpLost);
        Assert.True(sol.RecommendedPlans.Count == 0 || sol.RecommendedPlans[0].ExpectedHpLost == 0);
    }

    [Fact]
    public void Silent_RegenPower_HealsBeforeEnemyAttackAndComputesExactNetHpLost()
    {
        var powers = new PlayerDefensePowers(Regen: 5);
        var noAtkEnemy = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 50, MaxHp: 50, Block: 0);
        var atkEnemy = new EnemyCombatSnapshot(0, "SLIME", "史莱姆", Hp: 50, MaxHp: 50, Block: 0,
            AttackHits: new[] { new AttackHitGroup(8, 1) });

        var dHealOnly = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            0, powers, new[] { noAtkEnemy }, playerHp: 60, playerMaxHp: 70);
        Assert.Equal(-5, dHealOnly.Outcome.ExactHpLost);

        var dHealAndHit = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            0, powers, new[] { atkEnemy }, playerHp: 60, playerMaxHp: 70);
        Assert.Equal(3, dHealAndHit.Outcome.ExactHpLost);
        Assert.Equal(8, dHealAndHit.UnblockedAttackDamage);

        var dFullHp = CombatDamageCalculator.SimulateEndOfTurnDefenseDetailed(
            0, powers, new[] { atkEnemy }, playerHp: 70, playerMaxHp: 70);
        Assert.Equal(8, dFullHp.Outcome.ExactHpLost);
    }

    [Fact]
    public void Silent_KnifeTrap_AppliesPhantomBladesOnlyToFirstReplayedShiv()
    {
        var enemy = new EnemyCombatSnapshot(0, "DUMMY", "木桩", Hp: 50, MaxHp: 50, Block: 0);
        var knifeTrap = new CardSnapshot("KNIFE_TRAP", "飞刀陷阱", CardCategory.Skill, 2, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, ExhaustPileShivsCount: 3);

        var snap = new CombatSnapshot("SILENT_KNIFE_TRAP", 1, 10, 2, 1, 60, 70, 0, 2, 2, 0, 5,
            new PlayerDefensePowers(PhantomBlades: 8, PhantomBladesUsedThisTurn: false),
            new[] { enemy }, Array.Empty<CardSnapshot>(), new[] { knifeTrap },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>());

        var sol = TurnPlanSolver.Solve(snap);
        var best = sol.RecommendedPlans[0];
        Assert.Equal(20, best.TotalDamageDealt); // (4 + 8) + 4 + 4 = 20, NOT (4 + 8) * 3 = 36
        Assert.False(best.IsFullLethal);
    }

    [Fact]
    public void Silent_DiscardToDiscardPile_RecycledIntoTurn2Reshuffle()
    {
        var enemy = new EnemyCombatSnapshot(0, "DUMMY", "木桩", Hp: 30, MaxHp: 30, Block: 0,
            AttackHits: new[] { new AttackHitGroup(10, 1) },
            NextTurnAttackHits: new[] { new AttackHitGroup(15, 1) },
            HasNextTurnPrediction: true);
        var survivor = new CardSnapshot("SURVIVOR", "生存者", CardCategory.Skill, 1, false, 0, false,
            CardRoles.Block | CardRoles.DiscardSynergy, EffectiveBlock: 8, DiscardsSelectedHandCards: 1);
        var bigAtk = new CardSnapshot("STRIKE_SILENT", "重击", CardCategory.Attack, 2, false, 0, false,
            CardRoles.FrontloadDamage, RequiresEnemyTarget: true, BaseDamage: 30);
        var rng = new FixedClairvoyantRng();

        var snap = new CombatSnapshot("SILENT_DISCARD_RECYCLE", 1, 10, 1, 1, 60, 70, 0, 1, 2, 0, 5,
            new PlayerDefensePowers(), new[] { enemy },
            Array.Empty<CardSnapshot>(),
            new[] { survivor, bigAtk },
            Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            ClairvoyantMode: true,
            ClairvoyantDrawPileCount: 0,
            ClairvoyantShuffleRng: rng);

        var sol = TurnPlanSolver.Solve(snap);
        Assert.NotEmpty(sol.RecommendedPlans);
        var best = sol.RecommendedPlans[0];
        Assert.NotEmpty(best.Steps);
        Assert.Equal("SURVIVOR", best.Steps[0].CardId);
        Assert.Equal(2, best.ExpectedHpLost);
        Assert.Equal(2, best.ExpectedTwoTurnHpLost);
    }

    private sealed class FixedClairvoyantRng : IClairvoyantRng
    {
        public int NextInt(int min, int maxExclusive) => min;
        public void ForkForShuffle() { }
        public IClairvoyantRng Clone() => new FixedClairvoyantRng();
    }
}
