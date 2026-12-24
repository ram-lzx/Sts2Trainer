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
}
