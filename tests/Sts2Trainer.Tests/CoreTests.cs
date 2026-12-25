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
        Assert.Equal(10, sol.RecommendedPlans[0].ExpectedHpLost); // Full 10 damage taken this turn, NOT 3!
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

        // Case A: 3 segments at 15 HP each, hand has two 8-dmg attacks -> MUST NOT kill 1 segment alone!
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
        Assert.Equal(2, solA.RecommendedPlans[0].Steps.Count);
        Assert.NotEqual(solA.RecommendedPlans[0].Steps[0].TargetEnemyName, solA.RecommendedPlans[0].Steps[1].TargetEnemyName);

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

        // With OstyHp = 10 and 0 Block -> 4 thorns recoil hits Osty, NOT player HP!
        var snapOsty = new CombatSnapshot(
            "THORN_OSTY", 0, 5, 1, 1, PlayerHp: 5, PlayerMaxHp: 60, PlayerBlock: 0, Energy: 1, MaxEnergy: 3, Stars: 0, BaseDrawPerTurn: 5,
            new PlayerDefensePowers(), new[] { toad },
            Array.Empty<CardSnapshot>(), hand, Array.Empty<CardSnapshot>(), Array.Empty<CardSnapshot>(),
            OstyHp: 10, OstyMaxHp: 10);
        CombatSolutionSummary solOsty = TurnPlanSolver.Solve(snapOsty);
        Assert.Equal("打击", solOsty.RecommendedPlans[0].Steps[0].CardTitle);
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
        // Hit 2 (10): redirected to Wuppy (Wuppy 5 -> 0, overkill does not spill), Player HP lost = 0!
        DefenseOutcome d = CombatDamageCalculator.SimulateEndOfTurnDefense(
            currentBlock: 5,
            playerPowers: new PlayerDefensePowers(),
            enemies: new[] { enemy },
            wuppyHp: 15);

        Assert.Equal(0, d.ExactHpLost);
        Assert.Equal(15, d.WuppyHpAbsorbed);
        Assert.Equal(5, d.Overblock);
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
}
