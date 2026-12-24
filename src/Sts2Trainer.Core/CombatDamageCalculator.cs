using System;
using System.Collections.Generic;

namespace Sts2Trainer.Core;

/// <summary>
/// Rigorous Power-aware damage & defense simulator matching Slay the Spire 2's end-of-turn sequence:
/// 1) Player end-of-turn block gains (Plating + Frost Orbs)
/// 2) Player end-of-turn Disintegration (unpowered, blockable, respects Intangible & Buffer)
/// 3) Surviving enemies' multi-hit attacks (adjusted for newly applied Weak / StrengthDown,
///    resolved per-hit against Block, Intangible, and Buffer).
/// </summary>
public static class CombatDamageCalculator
{
    public static DefenseOutcome SimulateEndOfTurnDefense(
        int currentBlock,
        PlayerDefensePowers playerPowers,
        IReadOnlyList<EnemyCombatSnapshot> enemies,
        int addedPlating = 0,
        IReadOnlyDictionary<int, int>? addedEnemyWeak = null,
        IReadOnlyDictionary<int, int>? addedEnemyStrengthDown = null,
        IReadOnlySet<int>? deadEnemyIndices = null)
    {
        int platingBonus = Math.Max(0, playerPowers.Plating + addedPlating);
        int frostBonus = Math.Max(0, playerPowers.FrostOrbBlock);
        int effectiveStartBlock = Math.Max(0, currentBlock) + platingBonus + frostBonus;
        int remainingBlock = effectiveStartBlock;
        int remainingBuffer = Math.Max(0, playerPowers.Buffer);
        bool intangible = playerPowers.Intangible > 0;
        int hpLost = 0;
        int buffersUsed = 0;

        // 1. DisintegrationPower triggers at player turn end (blockable, after Plating/Frost).
        int disintegration = Math.Max(0, playerPowers.Disintegration);
        if (disintegration > 0)
        {
            ApplySingleHitToPlayer(disintegration, intangible, ref remainingBlock, ref remainingBuffer, ref hpLost, ref buffersUsed);
        }

        // 2. Enemy attacks (each surviving enemy's attack hits sequentially).
        int totalEnemyRaw = 0;
        foreach (EnemyCombatSnapshot enemy in enemies)
        {
            if (enemy.Hp <= 0 || (deadEnemyIndices != null && deadEnemyIndices.Contains(enemy.Index)))
            {
                continue;
            }

            // If enemy dies from Poison or Doom before attacking?
            // Note: In StS2, Poison ticks at start of enemy turn (kills before attack); Doom kills at end of enemy turn.
            if (enemy.Poison >= enemy.Hp + enemy.Block)
            {
                continue;
            }

            int extraStrDown = addedEnemyStrengthDown != null && addedEnemyStrengthDown.TryGetValue(enemy.Index, out int sd) ? sd : 0;
            bool hadWeak = enemy.Weak > 0;
            bool nowWeak = hadWeak || (addedEnemyWeak != null && addedEnemyWeak.TryGetValue(enemy.Index, out int wk) && wk > 0);

            foreach (AttackHitGroup hitGroup in enemy.SafeHits)
            {
                if (hitGroup.Repeats <= 0 || hitGroup.SingleDamage <= 0)
                {
                    continue;
                }

                // Engine's SingleDamage already includes existing Weak & Vulnerable.
                // Apply deltas only for newly inflicted StrengthDown and newly applied Weak (if enemy wasn't already Weak).
                int perHit = hitGroup.SingleDamage;
                if (extraStrDown > 0)
                {
                    // Reverse Weak factor approximately if already weak, subtract strDown, re-apply.
                    if (hadWeak)
                    {
                        int approxBase = (int)Math.Ceiling(perHit / 0.75);
                        perHit = Math.Max(0, (int)Math.Floor(Math.Max(0, approxBase - extraStrDown) * 0.75));
                    }
                    else
                    {
                        perHit = Math.Max(0, perHit - extraStrDown);
                    }
                }

                if (!hadWeak && nowWeak)
                {
                    perHit = (int)Math.Floor(perHit * 0.75);
                }

                totalEnemyRaw += perHit * hitGroup.Repeats;
                for (int r = 0; r < hitGroup.Repeats; r++)
                {
                    ApplySingleHitToPlayer(perHit, intangible, ref remainingBlock, ref remainingBuffer, ref hpLost, ref buffersUsed);
                }
            }
        }

        return new DefenseOutcome(
            ExactHpLost: hpLost,
            EffectiveEndBlock: effectiveStartBlock,
            TotalIncomingRaw: totalEnemyRaw,
            DisintegrationDamage: disintegration,
            PlatingBonus: platingBonus,
            FrostBonus: frostBonus,
            BuffersConsumed: buffersUsed,
            Overblock: remainingBlock);
    }

    private static void ApplySingleHitToPlayer(
        int hitDamage,
        bool intangible,
        ref int remainingBlock,
        ref int remainingBuffer,
        ref int hpLost,
        ref int buffersUsed)
    {
        if (hitDamage <= 0)
        {
            return;
        }

        int capped = intangible ? Math.Min(1, hitDamage) : hitDamage;
        if (remainingBlock >= capped)
        {
            remainingBlock -= capped;
            return;
        }

        int unblocked = capped - remainingBlock;
        remainingBlock = 0;

        if (unblocked > 0)
        {
            if (remainingBuffer > 0)
            {
                remainingBuffer--;
                buffersUsed++;
            }
            else
            {
                hpLost += unblocked;
            }
        }
    }

    /// <summary>
    /// Computes exact HP+Block damage a card hit sequence deals to one enemy, accounting for
    /// added Strength, newly applied Vulnerable (1.5x), Slippery (caps hit at 1), and HardenedShell cap.
    /// </summary>
    public static int SimulateAttackOnEnemy(
        int basePreviewDamage,
        int hits,
        bool enemyWasAlreadyVulnerable,
        bool enemyIsNowVulnerable,
        int addedPlayerStrength,
        bool playerIsWeak,
        ref int enemyHp,
        ref int enemyBlock,
        ref int enemySlippery,
        ref int enemyHardenedShellRemaining)
    {
        if (enemyHp <= 0 || hits <= 0)
        {
            return 0;
        }

        int perHit = basePreviewDamage;
        if (addedPlayerStrength != 0)
        {
            double mult = (enemyWasAlreadyVulnerable ? 1.5 : 1.0) * (playerIsWeak ? 0.75 : 1.0);
            perHit = Math.Max(0, perHit + (int)Math.Floor(addedPlayerStrength * mult));
        }

        if (!enemyWasAlreadyVulnerable && enemyIsNowVulnerable)
        {
            perHit = (int)Math.Floor(perHit * 1.5);
        }

        int totalHpRemoved = 0;
        for (int i = 0; i < hits && enemyHp > 0; i++)
        {
            int d = Math.Max(0, perHit);
            if (d == 0) continue;

            if (enemyBlock >= d)
            {
                enemyBlock -= d;
                continue;
            }

            int unblocked = d - enemyBlock;
            enemyBlock = 0;

            if (enemySlippery > 0 && unblocked >= 1)
            {
                unblocked = 1;
                enemySlippery--;
            }

            if (enemyHardenedShellRemaining >= 0)
            {
                unblocked = Math.Min(unblocked, enemyHardenedShellRemaining);
                enemyHardenedShellRemaining = Math.Max(0, enemyHardenedShellRemaining - unblocked);
            }

            int actual = Math.Min(enemyHp, unblocked);
            enemyHp -= actual;
            totalHpRemoved += actual;
        }

        return totalHpRemoved;
    }

    public static bool IsEnemyLethalByEndOfRound(int hp, int block, int poison, int doom)
    {
        if (hp <= 0) return true;
        // Poison deals damage at start of enemy turn (bypasses block in StS, wait: in StS poison bypasses block!)
        int hpAfterPoison = hp - Math.Max(0, poison);
        if (hpAfterPoison <= 0) return true;
        // Doom executes if hp <= doom at end of enemy turn
        if (doom > 0 && hpAfterPoison <= doom) return true;
        return false;
    }
}
