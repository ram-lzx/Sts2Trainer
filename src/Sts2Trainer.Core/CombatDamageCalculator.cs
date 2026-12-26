using System;
using System.Collections.Generic;

namespace Sts2Trainer.Core;

public sealed record DetailedDefenseOutcome(
    DefenseOutcome Outcome,
    IReadOnlySet<int> FullBlockedEnemyIndices,
    IReadOnlyDictionary<int, int> UnblockedHitsByEnemy);

/// <summary>
/// Rigorous Power-aware damage & defense simulator matching Slay the Spire 2's end-of-turn sequence:
/// 1) Player end-of-turn block gains (Plating + Frost Orbs)
/// 2) Player end-of-turn Disintegration (unpowered, blockable, respects Intangible, Osty & Buffer)
/// 3) On-death explosion damage triggered during player turn (e.g. Steam Eruption / Explosive)
/// 4) Surviving, non-stunned enemies' multi-hit attacks (Poison kills before attack ignoring Block;
///    Doom executes AFTER enemy turn so it does NOT skip enemy attacks! Resolved per-hit against
///    Block -> Osty HP -> Buffer -> Player HP, respecting Intangible).
/// </summary>
public static class CombatDamageCalculator
{
    /// <summary>
    /// True ONLY if the enemy is already dead or will die to Poison at the START of enemy turn
    /// BEFORE attacking. In StS / StS2, Poison bypasses enemy Block!
    /// Doom does NOT kill before attacking (it executes at end of enemy turn).
    /// </summary>
    public static bool IsDeadBeforeAttack(int hp, int poison)
    {
        if (hp <= 0) return true;
        return hp - Math.Max(0, poison) <= 0;
    }

    /// <summary>
    /// True if the enemy will be dead by the END of the enemy turn (direct kill, Poison, or Doom execution).
    /// </summary>
    public static bool IsDeadAfterEnemyTurn(int hp, int poison, int doom)
    {
        if (IsDeadBeforeAttack(hp, poison)) return true;
        int hpAfterPoison = hp - Math.Max(0, poison);
        return doom > 0 && hpAfterPoison <= doom;
    }

    /// <summary>
    /// Backward-compatible alias for end-of-round lethality check (Poison bypasses Block, Doom checks after Poison).
    /// </summary>
    public static bool IsEnemyLethalByEndOfRound(int hp, int block, int poison, int doom)
        => IsDeadAfterEnemyTurn(hp, poison, doom);

    public static DefenseOutcome SimulateEndOfTurnDefense(
        int currentBlock,
        PlayerDefensePowers playerPowers,
        IReadOnlyList<EnemyCombatSnapshot> enemies,
        int addedPlating = 0,
        IReadOnlyDictionary<int, int>? addedEnemyWeak = null,
        IReadOnlyDictionary<int, int>? addedEnemyStrengthDown = null,
        IReadOnlySet<int>? deadEnemyIndices = null,
        int ostyHp = 0,
        IReadOnlyDictionary<int, int>? enemyPoisonOverrides = null,
        IReadOnlySet<int>? stunnedEnemyIndices = null,
        IReadOnlyDictionary<int, int>? addedEnemyStrength = null,
        int extraExplosionDamage = 0,
        int wuppyHp = 0,
        int endOfTurnBlockableHandDamage = 0,
        int endOfTurnUnblockableHandHpLoss = 0)
    {
        return SimulateEndOfTurnDefenseDetailed(
            currentBlock,
            playerPowers,
            enemies,
            addedPlating,
            addedEnemyWeak,
            addedEnemyStrengthDown,
            deadEnemyIndices,
            ostyHp,
            enemyPoisonOverrides,
            stunnedEnemyIndices,
            addedEnemyStrength,
            extraExplosionDamage,
            wuppyHp,
            endOfTurnBlockableHandDamage,
            endOfTurnUnblockableHandHpLoss).Outcome;
    }

    public static DetailedDefenseOutcome SimulateEndOfTurnDefenseDetailed(
        int currentBlock,
        PlayerDefensePowers playerPowers,
        IReadOnlyList<EnemyCombatSnapshot> enemies,
        int addedPlating = 0,
        IReadOnlyDictionary<int, int>? addedEnemyWeak = null,
        IReadOnlyDictionary<int, int>? addedEnemyStrengthDown = null,
        IReadOnlySet<int>? deadEnemyIndices = null,
        int ostyHp = 0,
        IReadOnlyDictionary<int, int>? enemyPoisonOverrides = null,
        IReadOnlySet<int>? stunnedEnemyIndices = null,
        IReadOnlyDictionary<int, int>? addedEnemyStrength = null,
        int extraExplosionDamage = 0,
        int wuppyHp = 0,
        int endOfTurnBlockableHandDamage = 0,
        int endOfTurnUnblockableHandHpLoss = 0)
    {
        int platingBonus = Math.Max(0, playerPowers.Plating + addedPlating);
        int frostBonus = Math.Max(0, playerPowers.FrostOrbBlock);
        int effectiveStartBlock = Math.Max(0, currentBlock) + platingBonus + frostBonus;
        int remainingBlock = effectiveStartBlock;
        int remainingWuppyHp = Math.Max(0, wuppyHp);
        int wuppyAbsorbed = 0;
        int remainingOstyHp = Math.Max(0, ostyHp);
        int ostyAbsorbed = 0;
        int remainingBuffer = Math.Max(0, playerPowers.Buffer);
        bool intangible = playerPowers.Intangible > 0;
        int hpLost = 0;
        int buffersUsed = 0;

        var fullBlockedEnemies = new HashSet<int>();
        var unblockedHitsByEnemy = new Dictionary<int, int>();

        // 1. DisintegrationPower triggers at player turn end (blockable, after Plating/Frost).
        int disintegration = Math.Max(0, playerPowers.Disintegration);
        if (disintegration > 0)
        {
            ApplySingleHitToPlayer(
                disintegration, intangible,
                ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                ref remainingBuffer, ref hpLost, ref buffersUsed,
                out _);
        }

        // 1.5 End-of-turn Status/Curse cards still in hand:
        // - Blockable damage (Toxic 5, Burn 2/4, Infection 3, Wither 3, Decay 2) hits Block -> Osty -> Buffer -> HP
        // - Unblockable HP loss (Beckon 6, Bad Luck 13, Regret N) bypasses Block directly to HP!
        int handBlockable = Math.Max(0, endOfTurnBlockableHandDamage);
        int handUnblockable = Math.Max(0, endOfTurnUnblockableHandHpLoss);
        if (handBlockable > 0)
        {
            ApplySingleHitToPlayer(
                handBlockable, intangible,
                ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                ref remainingBuffer, ref hpLost, ref buffersUsed,
                out _);
        }
        if (handUnblockable > 0)
        {
            hpLost += handUnblockable;
        }
        int totalHandPenalty = handBlockable + handUnblockable;

        // 2. Death explosion damage (e.g., Steam Eruption / Explosive killed this turn).
        int explosionDmg = Math.Max(0, extraExplosionDamage);
        if (explosionDmg > 0)
        {
            ApplySingleHitToPlayer(
                explosionDmg, intangible,
                ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                ref remainingBuffer, ref hpLost, ref buffersUsed,
                out _);
        }

        // 3. Surviving, non-stunned enemies' attacks (sequential per enemy & per hit).
        int totalEnemyRaw = 0;
        foreach (EnemyCombatSnapshot enemy in enemies)
        {
            if (enemy.Hp <= 0 || (deadEnemyIndices != null && deadEnemyIndices.Contains(enemy.Index)))
            {
                continue;
            }

            int effPoison = enemyPoisonOverrides != null && enemyPoisonOverrides.TryGetValue(enemy.Index, out int po)
                ? po
                : enemy.Poison;

            // Poison kills BEFORE enemy attacks and bypasses enemy Block.
            // Doom executes AFTER enemy attacks and therefore does NOT skip the enemy's attack!
            if (IsDeadBeforeAttack(enemy.Hp, effPoison))
            {
                continue;
            }

            if (stunnedEnemyIndices != null && stunnedEnemyIndices.Contains(enemy.Index))
            {
                continue;
            }

            int extraStrDown = addedEnemyStrengthDown != null && addedEnemyStrengthDown.TryGetValue(enemy.Index, out int sd) ? sd : 0;
            int extraStrUp = addedEnemyStrength != null && addedEnemyStrength.TryGetValue(enemy.Index, out int su) ? su : 0;
            int netStrDelta = extraStrUp - extraStrDown;

            bool hadWeak = enemy.Weak > 0;
            bool nowWeak = hadWeak || (addedEnemyWeak != null && addedEnemyWeak.TryGetValue(enemy.Index, out int wk) && wk > 0);

            bool enemyAttacked = false;
            bool anyUnblockedOnThisEnemy = false;
            int unblockedHitsCount = 0;

            foreach (AttackHitGroup hitGroup in enemy.SafeHits)
            {
                if (hitGroup.Repeats <= 0 || hitGroup.SingleDamage <= 0)
                {
                    continue;
                }

                enemyAttacked = true;
                int perHit = hitGroup.SingleDamage;
                if (netStrDelta != 0)
                {
                    if (hadWeak)
                    {
                        int approxBase = (int)Math.Ceiling(perHit / 0.75);
                        perHit = Math.Max(0, (int)Math.Floor(Math.Max(0, approxBase + netStrDelta) * 0.75));
                    }
                    else
                    {
                        perHit = Math.Max(0, perHit + netStrDelta);
                    }
                }

                if (!hadWeak && nowWeak)
                {
                    perHit = (int)Math.Floor(perHit * 0.75);
                }

                totalEnemyRaw += perHit * hitGroup.Repeats;
                for (int r = 0; r < hitGroup.Repeats; r++)
                {
                    // WuppysLoyaltyPower.ModifyPreBlockDamageTarget redirects powered enemy attacks
                    // to Wuppy BEFORE player Block!
                    if (remainingWuppyHp > 0)
                    {
                        int absorbedByWuppy = Math.Min(remainingWuppyHp, perHit);
                        remainingWuppyHp -= absorbedByWuppy;
                        wuppyAbsorbed += absorbedByWuppy;
                        // Wuppy takes the entire redirected hit (overkill does not spill to player)
                        continue;
                    }

                    ApplySingleHitToPlayer(
                        perHit, intangible,
                        ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                        ref remainingBuffer, ref hpLost, ref buffersUsed,
                        out bool piercedBlock);

                    if (piercedBlock)
                    {
                        anyUnblockedOnThisEnemy = true;
                        unblockedHitsCount++;
                    }
                }
            }

            if (enemyAttacked)
            {
                if (!anyUnblockedOnThisEnemy)
                {
                    fullBlockedEnemies.Add(enemy.Index);
                }
                else
                {
                    unblockedHitsByEnemy[enemy.Index] = unblockedHitsCount;
                }
            }
        }

        var outcome = new DefenseOutcome(
            ExactHpLost: hpLost,
            EffectiveEndBlock: effectiveStartBlock,
            TotalIncomingRaw: totalEnemyRaw,
            DisintegrationDamage: disintegration,
            PlatingBonus: platingBonus,
            FrostBonus: frostBonus,
            BuffersConsumed: buffersUsed,
            Overblock: remainingBlock,
            OstyHpAbsorbed: ostyAbsorbed,
            DeathExplosionDamage: explosionDmg,
            WuppyHpAbsorbed: wuppyAbsorbed,
            HandPenaltyDamage: totalHandPenalty);

        return new DetailedDefenseOutcome(outcome, fullBlockedEnemies, unblockedHitsByEnemy);
    }

    private static void ApplySingleHitToPlayer(
        int hitDamage,
        bool intangible,
        ref int remainingBlock,
        ref int remainingOstyHp,
        ref int ostyAbsorbed,
        ref int remainingBuffer,
        ref int hpLost,
        ref int buffersUsed,
        out bool piercedBlock)
    {
        piercedBlock = false;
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
        piercedBlock = unblocked > 0;

        // Necrobinder's Osty absorbs unblocked damage before Player HP / Buffer!
        if (unblocked > 0 && remainingOstyHp > 0)
        {
            int absorbed = Math.Min(remainingOstyHp, unblocked);
            remainingOstyHp -= absorbed;
            ostyAbsorbed += absorbed;
            unblocked -= absorbed;
        }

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
    /// Backward-compatible attack simulation overload.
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
        ref int enemyHardenedShellRemaining,
        int enemyHardToKillCap = -1)
    {
        bool ignoredHit = false;
        int ignoredThorns = 0;
        return SimulateAttackOnEnemyExtended(
            basePreviewDamage,
            hits,
            enemyWasAlreadyVulnerable,
            enemyIsNowVulnerable,
            addedPlayerStrength,
            playerIsWeak,
            enemyIsIntangible: false,
            firstHitBlockAmount: 0,
            thornsDamage: 0,
            ref enemyHp,
            ref enemyBlock,
            ref enemySlippery,
            ref enemyHardenedShellRemaining,
            ref ignoredHit,
            out ignoredThorns,
            enemyHardToKillCap: enemyHardToKillCap);
    }

    /// <summary>
    /// Extended attack simulation supporting Enemy Intangible (hit cap 1), First-Hit Block (Skittish/CurlUp),
    /// and per-hit Thorns reflection counting.
    /// </summary>
    public static int SimulateAttackOnEnemyExtended(
        int basePreviewDamage,
        int hits,
        bool enemyWasAlreadyVulnerable,
        bool enemyIsNowVulnerable,
        int addedPlayerStrength,
        bool playerIsWeak,
        bool enemyIsIntangible,
        int firstHitBlockAmount,
        int thornsDamage,
        ref int enemyHp,
        ref int enemyBlock,
        ref int enemySlippery,
        ref int enemyHardenedShellRemaining,
        ref bool enemyHasBeenHit,
        out int totalThornsHitsTriggered,
        double damageMultiplier = 1.0,
        double baseDamagePreScale = 1.0,
        int enemyHardToKillCap = -1)
    {
        totalThornsHitsTriggered = 0;
        if (enemyHp <= 0 || hits <= 0)
        {
            return 0;
        }

        int perHit = basePreviewDamage;
        if (Math.Abs(baseDamagePreScale - 1.0) > 0.001)
        {
            perHit = (int)Math.Floor(perHit * baseDamagePreScale);
        }

        if (addedPlayerStrength != 0)
        {
            double mult = (enemyWasAlreadyVulnerable ? 1.5 : 1.0) * (playerIsWeak ? 0.75 : 1.0);
            perHit = Math.Max(0, perHit + (int)Math.Floor(addedPlayerStrength * mult));
        }

        if (!enemyWasAlreadyVulnerable && enemyIsNowVulnerable)
        {
            perHit = (int)Math.Floor(perHit * 1.5);
        }

        if (Math.Abs(damageMultiplier - 1.0) > 0.001)
        {
            perHit = (int)Math.Floor(perHit * damageMultiplier);
        }

        int totalHpRemoved = 0;
        for (int i = 0; i < hits && enemyHp > 0; i++)
        {
            int d = Math.Max(0, perHit);
            if (d == 0) continue;

            if (enemyIsIntangible)
            {
                d = Math.Min(1, d);
            }

            if (thornsDamage > 0)
            {
                totalThornsHitsTriggered++;
            }

            int unblocked;
            if (enemyBlock >= d)
            {
                enemyBlock -= d;
                unblocked = 0;
            }
            else
            {
                unblocked = d - enemyBlock;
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

                // HardToKillPower caps HP lost per individual hit (e.g. Exoskeleton = 9).
                if (enemyHardToKillCap >= 0)
                {
                    unblocked = Math.Min(unblocked, enemyHardToKillCap);
                }

                int actual = Math.Min(enemyHp, unblocked);
                enemyHp -= actual;
                totalHpRemoved += actual;
            }

            // Skittish / Curl Up triggers after the first attack hit resolves!
            if (!enemyHasBeenHit)
            {
                enemyHasBeenHit = true;
                if (firstHitBlockAmount > 0 && enemyHp > 0)
                {
                    enemyBlock += firstHitBlockAmount;
                }
            }
        }

        return totalHpRemoved;
    }
}
