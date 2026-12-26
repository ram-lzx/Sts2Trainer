using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.AutoSlay;
using MegaCrit.Sts2.Core.AutoSlay.Helpers;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.Core;
using Sts2Trainer.State;

namespace Sts2Trainer.Benchmark;

/// <summary>
/// Zero-cheat tactical combat driver for headless seeded benchmarking.
/// Replaces AutoSlayer's built-in cheat buffs (Plating 999 / Regen 999 / Strength 200 / Insta-Kill)
/// with live step-by-step decisions from Sts2Trainer.Core's TurnPlanSolver + PotionValueEvaluator.
/// </summary>
public static class BenchmarkCombatDriver
{
    public static async Task RunRealCombatAsync(CancellationToken ct)
    {
        AutoSlayLog.Action("[Bench] Waiting for real combat to start (ZERO CHEATS)");
        await WaitHelper.Until(() => CombatManager.Instance.IsInProgress, ct, AutoSlayConfig.nodeWaitTimeout, "Combat not started");

        RunState? runState = RunManager.Instance.DebugOnlyGetState();
        Player? player = runState != null ? LocalContext.GetMe(runState) : StateReader.GetLocalPlayer();
        if (player == null)
        {
            throw new InvalidOperationException("BenchmarkCombatDriver: local player is null");
        }

        CombatState? initialState = CombatManager.Instance.DebugOnlyGetState();
        CombatSnapshot? initialSnap = StateReader.TryReadCombat(initialState);
        int combatStartHp = player.Creature.CurrentHp;

        BenchmarkConfig.CombatsEntered++;
        if (initialSnap != null)
        {
            BenchmarkConfig.LastEncounterId = initialSnap.EncounterId;
            BenchmarkConfig.LastEncounterTitle = initialSnap.EncounterTitle;
            BenchmarkConfig.LastRoomType = initialSnap.RoomTypeTag;
            BenchmarkConfig.LastActIndex = initialSnap.ActIndex;
            BenchmarkConfig.LastFloor = initialSnap.Floor;
        }
        else if (runState != null)
        {
            BenchmarkConfig.LastActIndex = runState.CurrentActIndex;
            BenchmarkConfig.LastFloor = runState.TotalFloor;
        }

        var enemyIntentHistory = new Dictionary<int, List<string>>();
        int lastRecordedRound = -1;
        int turnCount = 0;
        int lastPlayedTurnNumber = 0;

        while (CombatManager.Instance.IsInProgress && !player.Creature.IsDead && turnCount < BenchmarkConfig.MaxTurnsPerCombat)
        {
            ct.ThrowIfCancellationRequested();
            turnCount++;

            Watchdog.Current?.Reset($"[Bench] Waiting for playable turn after {lastPlayedTurnNumber}");
            await WaitHelper.Until(
                () => IsPlayableTurnAfter(player, lastPlayedTurnNumber) || !CombatManager.Instance.IsInProgress || player.Creature.IsDead,
                ct,
                TimeSpan.FromSeconds(28),
                () => $"No playable turn after turn {lastPlayedTurnNumber}");

            if (!CombatManager.Instance.IsInProgress || player.Creature.IsDead)
            {
                break;
            }

            PlayerCombatState? pcs = player.PlayerCombatState;
            if (pcs == null) break;

            int playingTurnNumber = lastPlayedTurnNumber = pcs.TurnNumber;
            Watchdog.Current?.Reset($"[Bench] Combat turn {playingTurnNumber}");

            var triedPotionsThisTurn = new HashSet<PotionModel>();
            var failedCardAttempts = new Dictionary<CardModel, int>();
            int actionsThisTurn = 0;
            string lastEndReason = "";

            while (actionsThisTurn < 45)
            {
                ct.ThrowIfCancellationRequested();
                pcs = player.PlayerCombatState;
                if (!CombatManager.Instance.IsInProgress ||
                    player.Creature.IsDead ||
                    pcs == null ||
                    pcs.Phase != PlayerTurnPhase.Play ||
                    pcs.TurnNumber != playingTurnNumber)
                {
                    break;
                }

                if (actionsThisTurn > 0 && actionsThisTurn % 10 == 0)
                {
                    Watchdog.Current?.Reset($"[Bench] Turn {playingTurnNumber}, action {actionsThisTurn}");
                }

                CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
                if (cs == null) break;

                CombatSnapshot? snap = ReadSnapshotWithHistory(cs, enemyIntentHistory, ref lastRecordedRound);
                if (snap == null) break;

                CombatSolutionSummary sol = TurnPlanSolver.Solve(snap);

                // 1. Check quantitative 4-tier PotionValueEvaluator
                IReadOnlyList<PotionDecision> potionDecisions = PotionValueEvaluator.EvaluateAll(
                    snap,
                    sol.RecommendedPlans,
                    sol.CurrentDefenseIfEndNow,
                    sol.EstimatedRemainingTurns);

                PotionDecision? usePotion = potionDecisions
                    .Where(d => d.ShouldUse)
                    .OrderByDescending(d => d.EstimatedHpSavedEv - d.Threshold)
                    .FirstOrDefault();

                if (usePotion != null)
                {
                    PotionModel? livePotion = player.Potions.FirstOrDefault(p =>
                        !triedPotionsThisTurn.Contains(p) &&
                        string.Equals(p.Id.Entry, usePotion.Potion.Id, StringComparison.OrdinalIgnoreCase));

                    if (livePotion != null)
                    {
                        triedPotionsThisTurn.Add(livePotion);
                        Creature? potionTarget = ResolvePotionTarget(livePotion, cs, snap, sol);
                        if (potionTarget != null || !livePotion.TargetType.IsSingleTarget())
                        {
                            AutoSlayLog.Info($"[Bench] Using potion {livePotion.Id.Entry} ({usePotion.Reason})");
                            livePotion.EnqueueManualUse(potionTarget);
                            BenchmarkConfig.PotionsUsed++;
                            actionsThisTurn++;
                            await Task.Delay(60, ct);
                            continue;
                        }
                    }
                }

                // 2. Pick top recommended plan (#1 = Lethal or Defensive-Optimal; falls back to #2 if #1 is empty hold)
                TurnPlanOption? chosenPlan = sol.RecommendedPlans.FirstOrDefault();
                if (chosenPlan == null || chosenPlan.Steps.Count == 0)
                {
                    lastEndReason = $"emptyPlan(count={sol.RecommendedPlans.Count},tag={chosenPlan?.Tag ?? "null"})";
                    break;
                }

                CardPile handPile = PileType.Hand.GetPile(player);
                CardModel? cardToPlay = null;
                PlannedCardAction? matchedStep = null;

                foreach (PlannedCardAction step in chosenPlan.Steps)
                {
                    CardModel? candidate = MatchPlayableCard(handPile.Cards, step, failedCardAttempts);
                    if (candidate != null)
                    {
                        cardToPlay = candidate;
                        matchedStep = step;
                        break;
                    }
                }

                if (cardToPlay == null || matchedStep == null)
                {
                    // Solver's recommended step couldn't be matched to a currently playable card; stop to avoid infinite loops.
                    lastEndReason = $"unmatchedPlan({string.Join("->", chosenPlan.Steps.Select(s => s.CardId))})";
                    break;
                }

                Creature? target = ResolveCardTarget(cardToPlay, matchedStep, cs);
                if (cardToPlay.TargetType == TargetType.AnyEnemy && target == null)
                {
                    lastEndReason = $"noEnemyTarget({cardToPlay.Id.Entry})";
                    failedCardAttempts[cardToPlay] = failedCardAttempts.GetValueOrDefault(cardToPlay) + 1;
                    break;
                }

                try
                {
                    AutoSlayLog.Info($"[Bench] T{playingTurnNumber} Play {cardToPlay.Id.Entry}{(target != null ? " -> " + target.Monster?.Id.Entry : "")}");
                    await CardCmd.AutoPlay(new BlockingPlayerChoiceContext(), cardToPlay, target);
                    BenchmarkConfig.CardsPlayedTotal++;
                    actionsThisTurn++;
                }
                catch (Exception ex)
                {
                    Log.Warn($"[Sts2Trainer.Bench] AutoPlay failed for {cardToPlay.Id.Entry}: {ex.Message}");
                    failedCardAttempts[cardToPlay] = failedCardAttempts.GetValueOrDefault(cardToPlay) + 1;
                }

                await Task.Delay(25, ct);
            }

            if (!CombatManager.Instance.IsInProgress || player.Creature.IsDead)
            {
                break;
            }

            pcs = player.PlayerCombatState;
            if (pcs != null && pcs.Phase == PlayerTurnPhase.Play && pcs.TurnNumber == playingTurnNumber)
            {
                if (actionsThisTurn == 0)
                {
                    try
                    {
                        var csDiag = CombatManager.Instance.DebugOnlyGetState();
                        var handDesc = PileType.Hand.GetPile(player).Cards
                            .Select(c =>
                            {
                                bool playable = csDiag == null || StateReader.ToCardSnapshot(c, csDiag, player, inHand: true).IsPlayable;
                                return c.Id.Entry + (playable ? "" : "[X]");
                            });
                        AutoSlayLog.Info($"[Bench] T{playingTurnNumber} EndTurn 0-actions (E={pcs.Energy}, reason={lastEndReason}, hand={string.Join(",", handDesc)})");
                    }
                    catch { }
                }
                PlayerCmd.EndTurn(player, canBackOut: false);
            }
        }

        Watchdog.Current?.Reset("[Bench] Waiting for combat to finish");
        await WaitHelper.Until(
            () => !CombatManager.Instance.IsInProgress || player.Creature.IsDead,
            ct,
            TimeSpan.FromSeconds(28),
            () => $"Combat did not end after {turnCount} turns");

        int endHp = Math.Max(0, player.Creature.CurrentHp);
        int hpLost = Math.Max(0, combatStartHp - endHp);
        BenchmarkConfig.TotalCombatHpLost += hpLost;

        string encDisplay = !string.IsNullOrWhiteSpace(BenchmarkConfig.LastEncounterTitle) &&
                            BenchmarkConfig.LastEncounterTitle != BenchmarkConfig.LastEncounterId
            ? $"{BenchmarkConfig.LastEncounterTitle}/{BenchmarkConfig.LastEncounterId}"
            : BenchmarkConfig.LastEncounterId;

        if (!player.Creature.IsDead && !(runState?.IsGameOver ?? false))
        {
            BenchmarkConfig.CombatsWon++;
            string unusedPotInfo = "";
            if (hpLost >= 15)
            {
                try
                {
                    var pots = player.Potions
                        .Where(p => p != null)
                        .Select(p => { try { return p.Title.GetFormattedText(); } catch { return p.Id.Entry; } })
                        .ToList();
                    if (pots.Count > 0) unusedPotInfo = $" | 未用药水:[{string.Join(",", pots)}]";
                }
                catch { }
            }
            AutoSlayLog.Action($"[Bench] Combat WON ({encDisplay}, HP {combatStartHp}->{endHp}, -{hpLost}){unusedPotInfo}");
        }
        else
        {
            AutoSlayLog.Action($"[Bench] Player DIED in {encDisplay} (Act {BenchmarkConfig.LastActIndex + 1}, Floor {BenchmarkConfig.LastFloor})");
            BenchmarkConfig.WriteRunResult(runState, victory: false, outcome: "defeat");
        }
    }

    private static bool IsPlayableTurnAfter(Player player, int lastPlayedTurnNumber)
    {
        PlayerCombatState? pcs = player.PlayerCombatState;
        return pcs != null && pcs.Phase == PlayerTurnPhase.Play && pcs.TurnNumber > lastPlayedTurnNumber;
    }

    private static CombatSnapshot? ReadSnapshotWithHistory(
        CombatState cs,
        Dictionary<int, List<string>> history,
        ref int lastRecordedRound)
    {
        IReadOnlyDictionary<int, IReadOnlyList<string>> CopyHistory() =>
            history.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value.ToArray());

        CombatSnapshot? snap = StateReader.TryReadCombat(cs, CopyHistory());
        if (snap == null) return null;

        if (snap.RoundNumber != lastRecordedRound && snap.Enemies.Count > 0)
        {
            lastRecordedRound = snap.RoundNumber;
            foreach (EnemyCombatSnapshot e in snap.Enemies)
            {
                if (string.IsNullOrWhiteSpace(e.IntentSummary)) continue;
                if (!history.TryGetValue(e.Index, out List<string>? list))
                {
                    list = new List<string>();
                    history[e.Index] = list;
                }
                list.Add(e.IntentSummary);
                if (list.Count > 4) list.RemoveAt(0);
            }
            snap = StateReader.TryReadCombat(cs, CopyHistory());
        }

        return snap;
    }

    private static CardModel? MatchPlayableCard(
        IReadOnlyList<CardModel> handCards,
        PlannedCardAction step,
        Dictionary<CardModel, int> failedAttempts)
    {
        bool CanTry(CardModel c)
        {
            if (failedAttempts.GetValueOrDefault(c) >= 2) return false;
            try { return c.CanPlay(out _, out _); }
            catch { return false; }
        }

        // Priority 1: exact CardId + IsUpgraded
        if (!string.IsNullOrEmpty(step.CardId))
        {
            CardModel? exact = handCards.FirstOrDefault(c =>
                string.Equals(c.Id.Entry, step.CardId, StringComparison.OrdinalIgnoreCase) &&
                c.IsUpgraded == step.IsUpgraded &&
                CanTry(c));
            if (exact != null) return exact;

            // Priority 2: exact CardId regardless of upgrade
            CardModel? byId = handCards.FirstOrDefault(c =>
                string.Equals(c.Id.Entry, step.CardId, StringComparison.OrdinalIgnoreCase) &&
                CanTry(c));
            if (byId != null) return byId;
        }

        // Priority 3: title match fallback
        return handCards.FirstOrDefault(c =>
            string.Equals(c.Title, step.CardTitle, StringComparison.OrdinalIgnoreCase) &&
            CanTry(c));
    }

    private static Creature? ResolveCardTarget(CardModel card, PlannedCardAction step, CombatState cs)
    {
        if (card.TargetType != TargetType.AnyEnemy)
        {
            return null;
        }

        List<Creature> hittable = cs.HittableEnemies.Where(e => e.IsAlive).ToList();
        if (hittable.Count == 0) return null;

        if (step.TargetEnemyIndex >= 0 && step.TargetEnemyIndex < cs.Enemies.Count)
        {
            Creature exact = cs.Enemies[step.TargetEnemyIndex];
            if (exact.IsAlive && hittable.Contains(exact))
            {
                return exact;
            }
        }

        // Fallback: lowest HP hittable enemy
        return hittable.OrderBy(e => e.CurrentHp).First();
    }

    private static Creature? ResolvePotionTarget(PotionModel potion, CombatState cs, CombatSnapshot snap, CombatSolutionSummary sol)
    {
        switch (potion.TargetType)
        {
            case TargetType.AnyEnemy:
            {
                List<Creature> hittable = cs.HittableEnemies.Where(e => e.IsAlive).ToList();
                if (hittable.Count == 0) return null;

                // For vulnerable potions, target highest-HP alive enemy without Artifact that isn't already Vulnerable!
                if (potion.Id.Entry.Contains("VULNERABLE", StringComparison.OrdinalIgnoreCase) ||
                    potion.Id.Entry.Contains("FEAR", StringComparison.OrdinalIgnoreCase))
                {
                    EnemyCombatSnapshot? unvulnTarget = snap.Enemies
                        .Where(e => e.Hp > 0 && e.Artifact == 0 && e.Vulnerable == 0)
                        .OrderByDescending(e => e.Hp + e.Block)
                        .FirstOrDefault()
                        ?? snap.Enemies.Where(e => e.Hp > 0 && e.Vulnerable == 0).OrderByDescending(e => e.Hp + e.Block).FirstOrDefault()
                        ?? snap.Enemies.Where(e => e.Hp > 0).OrderByDescending(e => e.Hp + e.Block).FirstOrDefault();
                    if (unvulnTarget != null && unvulnTarget.Index >= 0 && unvulnTarget.Index < cs.Enemies.Count)
                    {
                        Creature c = cs.Enemies[unvulnTarget.Index];
                        if (c.IsAlive && hittable.Contains(c)) return c;
                    }
                }

                // For debuff/weak/damage-reduction potions, prefer highest attacking threat without Artifact!
                bool isDefensiveDebuff = potion.Id.Entry.Contains("WEAK", StringComparison.OrdinalIgnoreCase) ||
                                         potion.Id.Entry.Contains("BEETLE", StringComparison.OrdinalIgnoreCase) ||
                                         potion.Id.Entry.Contains("SHACKL", StringComparison.OrdinalIgnoreCase);
                if (isDefensiveDebuff)
                {
                    EnemyCombatSnapshot? topThreat = snap.Enemies
                        .Where(e => e.Hp > 0 && e.Artifact == 0)
                        .OrderByDescending(e => e.TotalRawAttackDamage)
                        .ThenByDescending(e => e.Hp)
                        .FirstOrDefault()
                        ?? snap.Enemies
                        .OrderByDescending(e => e.TotalRawAttackDamage)
                        .ThenByDescending(e => e.Hp)
                        .FirstOrDefault();
                    if (topThreat != null && topThreat.Index >= 0 && topThreat.Index < cs.Enemies.Count)
                    {
                        Creature c = cs.Enemies[topThreat.Index];
                        if (c.IsAlive && hittable.Contains(c)) return c;
                    }
                }

                // Otherwise match solver's primary attack target or lowest-HP enemy
                int plannedIdx = sol.RecommendedPlans.FirstOrDefault()?.Steps
                    .FirstOrDefault(s => s.TargetEnemyIndex >= 0)?.TargetEnemyIndex ?? -1;
                if (plannedIdx >= 0 && plannedIdx < cs.Enemies.Count && hittable.Contains(cs.Enemies[plannedIdx]))
                {
                    return cs.Enemies[plannedIdx];
                }
                return hittable.OrderBy(e => e.CurrentHp).First();
            }

            case TargetType.AnyAlly:
            case TargetType.AnyPlayer:
            case TargetType.Self:
                return cs.PlayerCreatures.FirstOrDefault(c => c.IsAlive);

            default:
                return null;
        }
    }
}
