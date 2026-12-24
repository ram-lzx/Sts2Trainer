using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core;

/// <summary>
/// Single-turn Beam Search solver with Lethal-first + Pareto trade-off (Defensive vs Aggressive).
/// Evaluates real engine-derived card stats, Vulnerability/Weak/Strength/Plating/Disintegration/Buffer/Intangible,
/// and surfaces up to 2 concise complementary plans when defense and DPS/scaling genuinely conflict.
/// </summary>
public static class TurnPlanSolver
{
    private const int BeamWidth = 48;
    private const int MaxDepth = 7;

    private sealed class EnemySimState
    {
        public int Index;
        public string Name = "";
        public int Hp;
        public int Block;
        public int Poison;
        public int Doom;
        public bool WasAlreadyVulnerable;
        public bool IsVulnerable;
        public bool WasAlreadyWeak;
        public bool IsWeak;
        public int AddedStrengthDown;
        public int Slippery;
        public int HardenedShell;
        public EnemyCombatSnapshot Source = null!;

        public EnemySimState Clone() => new()
        {
            Index = Index,
            Name = Name,
            Hp = Hp,
            Block = Block,
            Poison = Poison,
            Doom = Doom,
            WasAlreadyVulnerable = WasAlreadyVulnerable,
            IsVulnerable = IsVulnerable,
            WasAlreadyWeak = WasAlreadyWeak,
            IsWeak = IsWeak,
            AddedStrengthDown = AddedStrengthDown,
            Slippery = Slippery,
            HardenedShell = HardenedShell,
            Source = Source
        };

        public bool IsEffectivelyDead =>
            CombatDamageCalculator.IsEnemyLethalByEndOfRound(Hp, Block, Poison, Doom);
    }

    private sealed class SimNode
    {
        public ulong PlayedMask;
        public ulong UpgradedMask;
        public int Energy;
        public int Stars;
        public int Block;
        public int AddedPlating;
        public int AddedStrength;
        public int AddedDexterity;
        public int SelfHpLost;
        public int TotalDamageDealt;
        public double ScalingValue;
        // Intra-turn non-commutative trigger & doubler states
        public bool ActiveExhaustDraw;
        public int ActiveExhaustBlock;
        public int ActiveOnAttackBlock;
        public int ActiveOnCardPlayBlock;
        public int ActiveOnCardPlayDamage;
        public bool DoubleNextAttack;
        public bool DoubleNextSkill;
        public bool DoubleNextPower;
        public EnemySimState[] Enemies = Array.Empty<EnemySimState>();
        public List<PlannedCardAction> Steps = new();

        public int DeadCount => Enemies.Count(e => e.IsEffectivelyDead);
        public bool AllDead => Enemies.Length > 0 && Enemies.All(e => e.IsEffectivelyDead);

        public DefenseOutcome EvaluateDefense(CombatSnapshot root)
        {
            var addedWeak = new Dictionary<int, int>();
            var addedStrDown = new Dictionary<int, int>();
            var deadSet = new HashSet<int>();
            foreach (EnemySimState e in Enemies)
            {
                if (e.IsEffectivelyDead) deadSet.Add(e.Index);
                if (!e.WasAlreadyWeak && e.IsWeak) addedWeak[e.Index] = 1;
                if (e.AddedStrengthDown > 0) addedStrDown[e.Index] = e.AddedStrengthDown;
            }

            DefenseOutcome d = CombatDamageCalculator.SimulateEndOfTurnDefense(
                currentBlock: Block,
                playerPowers: root.PlayerPowers,
                enemies: root.Enemies,
                addedPlating: AddedPlating,
                addedEnemyWeak: addedWeak,
                addedEnemyStrengthDown: addedStrDown,
                deadEnemyIndices: deadSet);

            return d with { ExactHpLost = d.ExactHpLost + SelfHpLost };
        }
    }

    public static CombatSolutionSummary Solve(CombatSnapshot snapshot)
    {
        DefenseOutcome baselineDefense = CombatDamageCalculator.SimulateEndOfTurnDefense(
            snapshot.PlayerBlock,
            snapshot.PlayerPowers,
            snapshot.Enemies);

        // Identify playable draw cards in hand so player knows to draw first before locking plays.
        var drawNames = snapshot.Hand
            .Where(c => c.IsPlayable && c.Roles.HasFlag(CardRoles.Draw) && CanAfford(c, snapshot.Energy, snapshot.Stars))
            .Select(c => c.Title)
            .Distinct()
            .ToList();

        // Filter to playable cards in hand (limit to 12 to fit bitmask & keep latency < 2ms)
        List<CardSnapshot> playableHand = snapshot.Hand
            .Where(c => c.IsPlayable && !c.Dynamics.HasFlag(CardDynamics.Unplayable))
            .Take(12)
            .ToList();

        double estimatedRemainingTurns = EstimateRemainingTurns(snapshot);
        double futureDiscount = ComputeDiscountSum(Math.Max(0.0, estimatedRemainingTurns - 1.0), gamma: 0.85);

        if (playableHand.Count == 0 || snapshot.Enemies.Count == 0)
        {
            List<string> emptyPotions = EvaluatePotionSuggestions(snapshot, Array.Empty<TurnPlanOption>(), baselineDefense);
            List<string> emptyControls = EvaluateDeckControlSuggestions(snapshot, drawNames.Count > 0);
            return new CombatSolutionSummary(baselineDefense, drawNames.Count > 0, drawNames, Array.Empty<TurnPlanOption>(), emptyPotions, emptyControls, Math.Round(estimatedRemainingTurns, 1));
        }

        SimNode rootNode = CreateRootNode(snapshot);
        var allCandidates = new List<SimNode> { rootNode };
        var frontier = new List<SimNode> { rootNode };

        for (int depth = 0; depth < MaxDepth && frontier.Count > 0; depth++)
        {
            var nextMap = new Dictionary<string, SimNode>();

            foreach (SimNode node in frontier)
            {
                if (node.AllDead)
                {
                    continue;
                }

                for (int i = 0; i < playableHand.Count; i++)
                {
                    if ((node.PlayedMask & (1UL << i)) != 0)
                    {
                        continue;
                    }

                    CardSnapshot card = playableHand[i];
                    bool newlyUpgraded = !card.IsUpgraded && (node.UpgradedMask & (1UL << i)) != 0;
                    if (!CanAfford(card, node.Energy, node.Stars, newlyUpgraded))
                    {
                        continue;
                    }

                    // Determine valid targets: single enemy targets vs untargeted/AoE
                    if (card.RequiresEnemyTarget && !card.TargetAllEnemies)
                    {
                        foreach (EnemySimState enemy in node.Enemies)
                        {
                            if (enemy.IsEffectivelyDead) continue;
                            SimNode child = ApplyCard(node, card, i, enemy.Index, snapshot, playableHand, futureDiscount);
                            AddIfBest(nextMap, child, snapshot);
                        }
                    }
                    else
                    {
                        SimNode child = ApplyCard(node, card, i, targetEnemyIndex: -1, snapshot, playableHand, futureDiscount);
                        AddIfBest(nextMap, child, snapshot);
                    }
                }
            }

            if (nextMap.Count == 0)
            {
                break;
            }

            // Keep diverse beam: top half by defensive score + top half by aggressive score
            List<SimNode> expanded = nextMap.Values.ToList();
            allCandidates.AddRange(expanded);

            var topDef = expanded.OrderByDescending(n => ScoreDefensive(n, snapshot)).Take(BeamWidth / 2);
            var topAgg = expanded.OrderByDescending(n => ScoreAggressive(n, snapshot)).Take(BeamWidth / 2);
            frontier = topDef.Concat(topAgg).Distinct().ToList();
        }

        List<TurnPlanOption> plans = SelectParetoPlans(allCandidates, snapshot);
        List<string> potionTips = EvaluatePotionSuggestions(snapshot, plans, baselineDefense);
        List<string> controlTips = EvaluateDeckControlSuggestions(snapshot, drawNames.Count > 0);
        return new CombatSolutionSummary(baselineDefense, drawNames.Count > 0, drawNames, plans, potionTips, controlTips, Math.Round(estimatedRemainingTurns, 1));
    }

    /// <summary>
    /// Provides concrete card-selection guidance for deck/pile manipulation cards in hand:
    /// Headbutt / discard-pile top-decking or fetch, manual discard (Sly first!), manual exhaust,
    /// draw-pile tutoring (Seek), and Scry/Retain.
    /// </summary>
    public static List<string> EvaluateDeckControlSuggestions(CombatSnapshot snap, bool handHasPlayableDraw)
    {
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
                    var picks = snap.DiscardPile
                        .Where(c => c.Category is not (CardCategory.Status or CardCategory.Curse))
                        .GroupBy(c => c.Title)
                        .Select(g => g.First())
                        .OrderByDescending(c => ScoreControlKeepTarget(c, needDefenseNow: snap.Enemies.Any(e => e.TotalRawAttackDamage > snap.PlayerBlock)))
                        .Take(2)
                        .Select(c => c.Title)
                        .ToList();
                    if (picks.Count > 0)
                    {
                        string action = toHand ? "优先捞回" : (handHasPlayableDraw ? "优先置顶(配合过牌本回合上手)" : "优先置顶供下回合");
                        tips.Add($"控牌【{card.Title}】: {action} → {string.Join(" / ", picks)}");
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
                    .OrderByDescending(c => ScoreControlKeepTarget(c, needDef))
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

    private static double ScoreControlKeepTarget(CardSnapshot c, bool needDefenseNow)
    {
        double s = 10.0;
        if (c.Category == CardCategory.Power) s += 16.0;
        if (c.Roles.HasFlag(CardRoles.Draw) || c.Roles.HasFlag(CardRoles.EnergyOrStars)) s += 14.0;
        if (needDefenseNow && (c.Roles.HasFlag(CardRoles.Block) || c.Roles.HasFlag(CardRoles.Weak) || c.Roles.HasFlag(CardRoles.StrengthDown))) s += 18.0;
        if (c.Roles.HasFlag(CardRoles.Vulnerable) || c.Roles.HasFlag(CardRoles.BuffScaling)) s += 12.0;
        if (c.Roles.HasFlag(CardRoles.AoE)) s += 10.0;
        if (c.BaseDamage >= 12) s += 8.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) || c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) s -= 12.0;
        return s;
    }

    private static double ScoreDiscardPriority(CardSnapshot c)
    {
        if (c.Roles.HasFlag(CardRoles.Sly)) return 100.0; // Free trigger on discard!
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

    private static List<string> EvaluatePotionSuggestions(
        CombatSnapshot snap,
        IReadOnlyList<TurnPlanOption> plans,
        DefenseOutcome baselineDefense)
    {
        var activePotions = snap.SafePotions.Where(p => p.IsActiveUsable).ToList();
        if (activePotions.Count == 0) return new List<string>();

        int bestHpLost = plans.Count > 0 ? plans.Min(p => p.ExpectedHpLost) : baselineDefense.ExactHpLost;
        bool alreadyFullLethal = plans.Any(p => p.IsFullLethal);
        bool isHighStakes = snap.RoomTypeTag is "Boss" or "Elite";
        double hpRatio = snap.PlayerMaxHp > 0 ? (double)snap.PlayerHp / snap.PlayerMaxHp : 1.0;

        var tips = new List<string>();

        // 1. Lethal survival emergency
        if (bestHpLost >= snap.PlayerHp)
        {
            PotionSnapshot? saver = activePotions
                .OrderByDescending(p => (p.GrantsIntangibleOrBuffer ? 100 : 0) + p.Block + p.Heal + p.Weak * 10)
                .FirstOrDefault(p => p.GrantsIntangibleOrBuffer || p.Block > 0 || p.Heal > 0 || p.Weak > 0);
            if (saver != null)
            {
                tips.Add($"致命危机(预计掉{bestHpLost})：立刻交【{saver.Title}】保命！");
            }
            else
            {
                tips.Add($"致命危机(预计掉{bestHpLost})：评估交出【{activePotions[0].Title}】博生机！");
            }
            return tips;
        }

        // 2. Potion finishes lethal on remaining enemies
        if (!alreadyFullLethal && snap.Enemies.Count > 0)
        {
            int bestDmgDealt = plans.Count > 0 ? plans.Max(p => p.TotalDamageDealt) : 0;
            int totalEnemyHp = snap.Enemies.Sum(e => Math.Max(0, e.Hp) + Math.Max(0, e.Block));
            int remainingGap = totalEnemyHp - bestDmgDealt;
            if (remainingGap > 0)
            {
                PotionSnapshot? finisher = activePotions.FirstOrDefault(p =>
                    p.Damage > 0 && (p.IsAoE ? p.Damage * snap.Enemies.Count >= remainingGap : p.Damage >= remainingGap));
                if (finisher != null)
                {
                    tips.Add($"可补斩杀：交【{finisher.Title}】({finisher.Damage}伤) 可直接收掉剩余残血");
                }
            }
        }

        // 3. Heavy HP loss mitigation
        if (bestHpLost >= 10 || (hpRatio < 0.45 && bestHpLost >= 6))
        {
            PotionSnapshot? defPot = activePotions
                .OrderByDescending(p => (p.GrantsIntangibleOrBuffer ? 50 : 0) + p.Block + p.Weak * 8)
                .FirstOrDefault(p => p.GrantsIntangibleOrBuffer || p.Block > 0 || p.Weak > 0);
            if (defPot != null)
            {
                string detail = defPot.GrantsIntangibleOrBuffer ? "免伤" : defPot.Block > 0 ? $"+{defPot.Block}甲" : "挂虚弱";
                tips.Add($"本回合预计掉血 -{bestHpLost}：可用【{defPot.Title}】({detail}) 大幅减损");
            }
        }

        // 4. Elite / Boss early scaling or tempo potions (Round 1-2)
        if (isHighStakes && snap.RoundNumber <= 2 && tips.Count < 2)
        {
            PotionSnapshot? scalePot = activePotions.FirstOrDefault(p => p.Strength > 0 || p.Dexterity > 0 || p.Energy > 0 || p.Draw > 0);
            if (scalePot != null)
            {
                tips.Add($"{snap.RoomTypeTag} 战前排回合：建议早交【{scalePot.Title}】吃满整场收益");
            }
        }

        return tips.Take(2).ToList();
    }

    private static double ScoreInHandUpgradeTarget(CardSnapshot c, bool needDefenseNow)
    {
        double s = ScoreControlKeepTarget(c, needDefenseNow);
        if (c.UpgradeCostDelta < 0) s += 20.0;
        if (c.UpgradeBlockDelta > 0 && needDefenseNow) s += c.UpgradeBlockDelta * 3.0;
        if (c.UpgradeDamageDelta > 0) s += c.UpgradeDamageDelta * 1.5;
        return s;
    }

    public static double EstimateRemainingTurns(CombatSnapshot snap)
    {
        int totalEnemyHp = 0;
        foreach (EnemyCombatSnapshot e in snap.Enemies)
        {
            if (!CombatDamageCalculator.IsEnemyLethalByEndOfRound(e.Hp, e.Block, e.Poison, e.Doom))
            {
                totalEnemyHp += Math.Max(0, e.Hp) + Math.Max(0, e.Block);
            }
        }

        if (totalEnemyHp <= 0) return 1.0;

        double estDpt = 16.0 + Math.Max(0, snap.ActIndex) * 7.0
            + Math.Max(0, snap.PlayerPowers.Strength) * 3.0
            + Math.Max(0, snap.MaxEnergy - 3) * 5.0;

        double turns = totalEnemyHp / Math.Max(12.0, estDpt);
        if (string.Equals(snap.RoomTypeTag, "Boss", StringComparison.OrdinalIgnoreCase)) turns += 1.5;
        else if (string.Equals(snap.RoomTypeTag, "Elite", StringComparison.OrdinalIgnoreCase)) turns += 0.8;

        return Math.Clamp(turns, 1.0, 9.0);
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

    private static bool CanAfford(CardSnapshot card, int energy, int stars, bool newlyUpgraded = false)
    {
        int baseCost = card.Cost + (newlyUpgraded ? card.UpgradeCostDelta : 0);
        int eCost = card.CostsX ? 0 : Math.Max(0, baseCost);
        int sCost = Math.Max(0, card.StarCost);
        return energy >= eCost && stars >= sCost;
    }

    private static SimNode CreateRootNode(CombatSnapshot s)
    {
        return new SimNode
        {
            PlayedMask = 0,
            UpgradedMask = 0,
            Energy = s.Energy,
            Stars = s.Stars,
            Block = s.PlayerBlock,
            Enemies = s.Enemies.Select(e => new EnemySimState
            {
                Index = e.Index,
                Name = e.Name,
                Hp = e.Hp,
                Block = e.Block,
                Poison = e.Poison,
                Doom = e.Doom,
                WasAlreadyVulnerable = e.Vulnerable > 0,
                IsVulnerable = e.Vulnerable > 0,
                WasAlreadyWeak = e.Weak > 0,
                IsWeak = e.Weak > 0,
                AddedStrengthDown = 0,
                Slippery = e.SlipperyStacks,
                HardenedShell = e.HardenedShellRemaining,
                Source = e
            }).ToArray()
        };
    }

    private static SimNode ApplyCard(
        SimNode parent,
        CardSnapshot card,
        int handIdx,
        int targetEnemyIndex,
        CombatSnapshot root,
        IReadOnlyList<CardSnapshot> playableHand,
        double futureDiscount)
    {
        PlayerDefensePowers playerPowers = root.PlayerPowers;
        bool newlyUpgraded = !card.IsUpgraded && (parent.UpgradedMask & (1UL << handIdx)) != 0;
        int effectiveCost = Math.Max(0, card.Cost + (newlyUpgraded ? card.UpgradeCostDelta : 0));
        int spentEnergy = card.CostsX ? parent.Energy : effectiveCost;
        int xMultiplier = card.CostsX ? Math.Max(0, parent.Energy) : 1;

        // Check next-card doubler consumption (Double Tap / Burst / Amplify)
        int playCount = 1;
        bool nextDoubleAtk = parent.DoubleNextAttack;
        bool nextDoubleSkill = parent.DoubleNextSkill;
        bool nextDoublePower = parent.DoubleNextPower;

        if (card.Category == CardCategory.Attack && nextDoubleAtk)
        {
            playCount = 2;
            nextDoubleAtk = false;
        }
        else if (card.Category == CardCategory.Skill && nextDoubleSkill)
        {
            playCount = 2;
            nextDoubleSkill = false;
        }
        else if (card.Category == CardCategory.Power && nextDoublePower)
        {
            playCount = 2;
            nextDoublePower = false;
        }

        // Periodic Power HP loss happens on future turns, not immediately on the turn it's played
        int immediateSelfHpLoss = (card.Category == CardCategory.Power && card.PerTurnSelfHpLoss > 0)
            ? 0
            : Math.Max(0, card.SelfHpLoss);

        var child = new SimNode
        {
            PlayedMask = parent.PlayedMask | (1UL << handIdx),
            UpgradedMask = parent.UpgradedMask,
            Energy = Math.Max(0, parent.Energy - spentEnergy) + Math.Max(0, card.GainsEnergy) * playCount,
            Stars = Math.Max(0, parent.Stars - Math.Max(0, card.StarCost)) + Math.Max(0, card.GainsStars) * playCount,
            Block = parent.Block,
            AddedPlating = parent.AddedPlating + Math.Max(0, card.GainsPlating) * playCount,
            AddedStrength = parent.AddedStrength + card.GainsStrength * playCount,
            AddedDexterity = parent.AddedDexterity + card.GainsDexterity * playCount,
            SelfHpLost = parent.SelfHpLost + immediateSelfHpLoss * playCount,
            TotalDamageDealt = parent.TotalDamageDealt,
            ScalingValue = parent.ScalingValue,
            ActiveExhaustDraw = parent.ActiveExhaustDraw,
            ActiveExhaustBlock = parent.ActiveExhaustBlock,
            ActiveOnAttackBlock = parent.ActiveOnAttackBlock,
            ActiveOnCardPlayBlock = parent.ActiveOnCardPlayBlock,
            ActiveOnCardPlayDamage = parent.ActiveOnCardPlayDamage,
            DoubleNextAttack = nextDoubleAtk || card.DoublesNextAttack,
            DoubleNextSkill = nextDoubleSkill || card.DoublesNextSkill,
            DoubleNextPower = nextDoublePower || card.DoublesNextPower,
            Enemies = parent.Enemies.Select(e => e.Clone()).ToArray(),
            Steps = new List<PlannedCardAction>(parent.Steps)
        };

        // Block gain (incorporates newly upgraded delta + newly gained Dexterity this turn)
        if (card.EffectiveBlock > 0 && !playerPowers.NoBlock)
        {
            int blk = card.EffectiveBlock;
            if (newlyUpgraded)
            {
                blk += card.UpgradeBlockDelta > 0 ? card.UpgradeBlockDelta : 3;
            }
            if (parent.AddedDexterity != 0)
            {
                double frailMult = playerPowers.Frail > 0 ? 0.75 : 1.0;
                blk = Math.Max(0, blk + (int)Math.Floor(parent.AddedDexterity * frailMult));
            }
            child.Block += blk * xMultiplier * playCount;
        }

        // Apply active intra-turn trigger powers BEFORE activating this card's own triggers
        if (parent.ActiveOnCardPlayBlock > 0 && !playerPowers.NoBlock)
        {
            child.Block += parent.ActiveOnCardPlayBlock * playCount;
        }
        if (card.Category == CardCategory.Attack && parent.ActiveOnAttackBlock > 0 && !playerPowers.NoBlock)
        {
            child.Block += parent.ActiveOnAttackBlock * playCount;
        }
        if (card.Dynamics.HasFlag(CardDynamics.Exhaust))
        {
            if (parent.ActiveExhaustBlock > 0 && !playerPowers.NoBlock)
            {
                child.Block += parent.ActiveExhaustBlock;
            }
            if (parent.ActiveExhaustDraw)
            {
                child.ScalingValue += 3.5;
            }
        }
        if (parent.ActiveOnCardPlayDamage > 0)
        {
            foreach (EnemySimState enemy in child.Enemies)
            {
                if (enemy.IsEffectivelyDead) continue;
                int bonusDmg = parent.ActiveOnCardPlayDamage * playCount;
                int absorb = Math.Min(enemy.Block, bonusDmg);
                enemy.Block -= absorb;
                int hpDmg = Math.Min(enemy.Hp, bonusDmg - absorb);
                enemy.Hp -= hpDmg;
                child.TotalDamageDealt += hpDmg + absorb;
            }
        }

        // --- Non-commutative Hand Upgrade transitions (Armaments / Armaments+ / Apotheosis) ---
        if (card.UpgradesAllHand)
        {
            int upgradedCount = 0;
            for (int j = 0; j < playableHand.Count; j++)
            {
                if ((child.PlayedMask & (1UL << j)) != 0) continue;
                if (playableHand[j].IsUpgraded || (child.UpgradedMask & (1UL << j)) != 0) continue;
                if (playableHand[j].Category is CardCategory.Status or CardCategory.Curse) continue;

                child.UpgradedMask |= (1UL << j);
                upgradedCount++;
            }
            if (upgradedCount > 0)
            {
                child.ScalingValue += upgradedCount * Math.Max(2.5, futureDiscount * 1.45);
            }
        }
        else if (card.UpgradesOneHand)
        {
            bool needDef = root.Enemies.Any(e => e.TotalRawAttackDamage > child.Block + 4);
            int bestIdx = -1;
            double bestScore = double.NegativeInfinity;
            for (int j = 0; j < playableHand.Count; j++)
            {
                if ((child.PlayedMask & (1UL << j)) != 0) continue;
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
        if (card.TriggerOnExhaustBlock > 0) child.ActiveExhaustBlock += card.TriggerOnExhaustBlock * playCount;
        if (card.TriggerOnAttackBlock > 0) child.ActiveOnAttackBlock += card.TriggerOnAttackBlock * playCount;
        if (card.TriggerOnCardPlayBlock > 0) child.ActiveOnCardPlayBlock += card.TriggerOnCardPlayBlock * playCount;
        if (card.TriggerOnCardPlayDamage > 0) child.ActiveOnCardPlayDamage += card.TriggerOnCardPlayDamage * playCount;

        // --- Multi-turn DCF valuation for Powers & Scaling ---
        double effHorizon = Math.Max(0.8, futureDiscount);
        if (card.GainsStrength > 0) child.ScalingValue += card.GainsStrength * (2.6 + effHorizon * 1.15) * playCount;
        if (card.GainsDexterity > 0) child.ScalingValue += card.GainsDexterity * (2.6 + effHorizon * 1.15) * playCount;
        if (card.GainsPlating > 0) child.ScalingValue += card.GainsPlating * (1.8 + effHorizon * 0.9) * playCount;

        bool hasPeriodicDcf = card.PerTurnBlock > 0 || card.PerTurnDamage > 0 || card.PerTurnStrength > 0 ||
                              card.PerTurnDraw > 0 || card.PerTurnEnergy > 0;

        if (hasPeriodicDcf)
        {
            // Post-combat heal (e.g. Burning Blood +6 HP) offsets small per-turn self-HP costs when not at lethal risk
            double hpCostWeight = (root.PostCombatHeal >= 6 && root.PlayerHp > 24)
                ? 0.25
                : (root.PlayerMaxHp > 0 && (double)root.PlayerHp / root.PlayerMaxHp < 0.35 ? 1.65 : 1.0);

            double perTurnNet =
                card.PerTurnBlock * 1.35 +
                card.PerTurnDamage * 0.95 +
                card.PerTurnStrength * 3.8 +
                card.PerTurnDraw * 4.5 +
                card.PerTurnEnergy * 6.0 -
                card.PerTurnSelfHpLoss * 1.8 * hpCostWeight;

            if (perTurnNet > 0)
            {
                child.ScalingValue += perTurnNet * futureDiscount * playCount;
            }
        }
        else if (card.Category == CardCategory.Power && card.GainsStrength == 0 && card.GainsDexterity == 0 && card.GainsPlating == 0)
        {
            double triggerBonus = 0.0;
            if (card.TriggerOnExhaustDraw) triggerBonus += 4.5;
            if (card.TriggerOnExhaustBlock > 0) triggerBonus += card.TriggerOnExhaustBlock * 1.2;
            if (card.TriggerOnCardPlayBlock > 0) triggerBonus += card.TriggerOnCardPlayBlock * 3.2;
            if (card.TriggerOnCardPlayDamage > 0) triggerBonus += card.TriggerOnCardPlayDamage * 2.0;

            double basePowerPerTurn = triggerBonus > 0 ? triggerBonus : 3.2;
            child.ScalingValue += basePowerPerTurn * Math.Max(1.0, futureDiscount) * playCount;
        }

        if (card.GainsStars > 0) child.ScalingValue += card.GainsStars * 2.5 * playCount;
        if (card.Roles.HasFlag(CardRoles.Draw)) child.ScalingValue += Math.Max(1, card.DrawAmount) * 2.0 * playCount;

        string? targetName = null;
        IEnumerable<EnemySimState> affectedEnemies;
        if (card.TargetAllEnemies)
        {
            affectedEnemies = child.Enemies.Where(e => !e.IsEffectivelyDead);
        }
        else if (targetEnemyIndex >= 0)
        {
            EnemySimState? target = child.Enemies.FirstOrDefault(e => e.Index == targetEnemyIndex);
            targetName = target?.Name;
            affectedEnemies = target != null ? new[] { target } : Array.Empty<EnemySimState>();
        }
        else
        {
            affectedEnemies = Array.Empty<EnemySimState>();
        }

        bool playerWeak = playerPowers.Weak > 0;
        int effectiveBaseDmg = card.BaseDamage;
        if (newlyUpgraded && effectiveBaseDmg > 0)
        {
            effectiveBaseDmg += card.UpgradeDamageDelta > 0 ? card.UpgradeDamageDelta : 3;
        }

        foreach (EnemySimState enemy in affectedEnemies)
        {
            if (effectiveBaseDmg > 0)
            {
                int totalHits = Math.Max(1, card.Hits) * xMultiplier * playCount;
                int dealt = CombatDamageCalculator.SimulateAttackOnEnemy(
                    basePreviewDamage: effectiveBaseDmg,
                    hits: totalHits,
                    enemyWasAlreadyVulnerable: enemy.WasAlreadyVulnerable,
                    enemyIsNowVulnerable: enemy.IsVulnerable,
                    addedPlayerStrength: parent.AddedStrength,
                    playerIsWeak: playerWeak,
                    enemyHp: ref enemy.Hp,
                    enemyBlock: ref enemy.Block,
                    enemySlippery: ref enemy.Slippery,
                    enemyHardenedShellRemaining: ref enemy.HardenedShell);
                child.TotalDamageDealt += dealt;
            }

            if (card.AppliesVulnerable > 0 && !enemy.IsEffectivelyDead)
            {
                enemy.IsVulnerable = true;
                child.ScalingValue += 3.0 * playCount;
            }
            if (card.AppliesWeak > 0 && !enemy.IsEffectivelyDead)
            {
                enemy.IsWeak = true;
                child.ScalingValue += 2.5 * playCount;
            }
            if (card.AppliesStrengthDown > 0 && !enemy.IsEffectivelyDead)
            {
                enemy.AddedStrengthDown += card.AppliesStrengthDown * playCount;
            }
            if (card.AppliesPoison > 0 && !enemy.IsEffectivelyDead)
            {
                enemy.Poison += card.AppliesPoison * playCount;
                child.TotalDamageDealt += card.AppliesPoison * playCount;
                child.ScalingValue += card.AppliesPoison * 1.2 * playCount;
            }
            if (card.AppliesDoom > 0 && !enemy.IsEffectivelyDead)
            {
                enemy.Doom += card.AppliesDoom * playCount;
                child.ScalingValue += card.AppliesDoom * 0.9 * playCount;
            }
        }

        child.Steps.Add(new PlannedCardAction(card.Title, targetName));
        return child;
    }

    private static void AddIfBest(Dictionary<string, SimNode> map, SimNode candidate, CombatSnapshot root)
    {
        // Include UpgradedMask and active trigger/doubler states so non-commutative orders never collapse
        int flags = (candidate.ActiveExhaustDraw ? 1 : 0)
            | (candidate.DoubleNextAttack ? 2 : 0)
            | (candidate.DoubleNextSkill ? 4 : 0)
            | (candidate.DoubleNextPower ? 8 : 0)
            | (candidate.ActiveOnAttackBlock > 0 ? 16 : 0)
            | (candidate.ActiveOnCardPlayBlock > 0 ? 32 : 0)
            | (candidate.ActiveExhaustBlock > 0 ? 64 : 0);

        string sig = $"{candidate.PlayedMask}:{candidate.UpgradedMask}:{flags}:{candidate.Energy}:{candidate.Stars}:{candidate.Block}:{candidate.TotalDamageDealt}:{candidate.DeadCount}:{(int)candidate.ScalingValue}";
        if (!map.TryGetValue(sig, out SimNode? existing) || ScoreDefensive(candidate, root) > ScoreDefensive(existing, root))
        {
            map[sig] = candidate;
        }
    }

    private static double ScoreDefensive(SimNode node, CombatSnapshot root)
    {
        DefenseOutcome def = node.EvaluateDefense(root);
        bool lethalToSelf = def.ExactHpLost >= root.PlayerHp;
        double penalty = lethalToSelf ? -10000.0 : 0.0;
        double fullKillBonus = node.AllDead ? 5000.0 : 0.0;
        return penalty + fullKillBonus - def.ExactHpLost * 4.2 + node.DeadCount * 24.0 + node.TotalDamageDealt * 0.95 + node.ScalingValue * 1.1;
    }

    private static double ScoreAggressive(SimNode node, CombatSnapshot root)
    {
        DefenseOutcome def = node.EvaluateDefense(root);
        bool lethalToSelf = def.ExactHpLost >= root.PlayerHp;
        double penalty = lethalToSelf ? -10000.0 : 0.0;
        double fullKillBonus = node.AllDead ? 5000.0 : 0.0;
        // Aggressive still values survival, but weighs DPS/kills/scaling much higher for DPS-race fights.
        return penalty + fullKillBonus - def.ExactHpLost * 1.35 + node.DeadCount * 30.0 + node.TotalDamageDealt * 2.1 + node.ScalingValue * 2.0;
    }

    private static List<TurnPlanOption> SelectParetoPlans(List<SimNode> candidates, CombatSnapshot root)
    {
        var nonEmpty = candidates.Where(c => c.Steps.Count > 0).ToList();
        if (nonEmpty.Count == 0)
        {
            return new List<TurnPlanOption>();
        }

        // 1. Full lethal always takes absolute priority (pick lowest HP lost among full-clear plans).
        var fullLethals = nonEmpty.Where(n => n.AllDead).ToList();
        if (fullLethals.Count > 0)
        {
            SimNode bestLethal = fullLethals
                .OrderBy(n => n.EvaluateDefense(root).ExactHpLost)
                .ThenBy(n => n.Steps.Count)
                .First();
            return new List<TurnPlanOption> { ToOption("全清斩杀", bestLethal, root) };
        }

        // 2. Non-lethal: compute both Defensive-weighted and Aggressive-weighted winners.
        SimNode bestDef = nonEmpty.OrderByDescending(n => ScoreDefensive(n, root)).First();
        SimNode bestAgg = nonEmpty.OrderByDescending(n => ScoreAggressive(n, root)).First();

        DefenseOutcome defOut = bestDef.EvaluateDefense(root);
        DefenseOutcome aggOut = bestAgg.EvaluateDefense(root);

        bool meaningfullyDifferent =
            bestAgg.PlayedMask != bestDef.PlayedMask &&
            (aggOut.ExactHpLost - defOut.ExactHpLost >= 2) &&
            ((bestAgg.TotalDamageDealt + bestAgg.ScalingValue) - (bestDef.TotalDamageDealt + bestDef.ScalingValue) >= 6.0 || bestAgg.DeadCount > bestDef.DeadCount);

        if (!meaningfullyDifferent)
        {
            return new List<TurnPlanOption> { ToOption("最优推荐", bestDef, root) };
        }

        return new List<TurnPlanOption>
        {
            ToOption("稳健保血", bestDef, root),
            ToOption("竞速抢攻", bestAgg, root)
        };
    }

    private static TurnPlanOption ToOption(string tag, SimNode node, CombatSnapshot root)
    {
        DefenseOutcome def = node.EvaluateDefense(root);
        return new TurnPlanOption(
            Tag: tag,
            IsFullLethal: node.AllDead,
            ExpectedHpLost: def.ExactHpLost,
            TotalDamageDealt: node.TotalDamageDealt,
            EnemiesKilled: node.DeadCount,
            RemainingEnergy: node.Energy,
            ScalingValue: Math.Round(node.ScalingValue, 1),
            Steps: node.Steps);
    }
}
