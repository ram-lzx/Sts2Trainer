using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core;

public sealed record DetailedDefenseOutcome(
    DefenseOutcome Outcome,
    IReadOnlySet<int> FullBlockedEnemyIndices,
    IReadOnlyDictionary<int, int> UnblockedHitsByEnemy,
    int UnblockedAttackDamage = 0);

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
    public static int ComputePoisonTurnDamage(int poison, int accelerant = 0, bool enemyIsIntangible = false)
    {
        if (poison <= 0) return 0;
        int triggers = Math.Min(poison, 1 + Math.Max(0, accelerant));
        if (enemyIsIntangible) return triggers;
        return triggers * poison - triggers * (triggers - 1) / 2;
    }

    /// <summary>
    /// True ONLY if the enemy is already dead or will die to Poison at the START of enemy turn
    /// BEFORE attacking. In StS / StS2, Poison bypasses enemy Block!
    /// Doom does NOT kill before attacking (it executes at end of enemy turn).
    /// </summary>
    public static bool IsDeadBeforeAttack(int hp, int poison, int accelerant = 0, bool enemyIsIntangible = false)
    {
        if (hp <= 0) return true;
        return hp - ComputePoisonTurnDamage(poison, accelerant, enemyIsIntangible) <= 0;
    }

    /// <summary>
    /// True if the enemy will be dead by the END of the enemy turn (direct kill, Poison, or Doom execution).
    /// </summary>
    public static bool IsDeadAfterEnemyTurn(int hp, int poison, int doom, int accelerant = 0, bool enemyIsIntangible = false)
    {
        if (IsDeadBeforeAttack(hp, poison, accelerant, enemyIsIntangible)) return true;
        int hpAfterPoison = hp - ComputePoisonTurnDamage(poison, accelerant, enemyIsIntangible);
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
        int endOfTurnUnblockableHandHpLoss = 0,
        int? effectiveFacingOverride = null,
        IReadOnlySet<int>? newlyVulnerableEnemyIndices = null,
        bool addedColossus = false,
        int addedPlayerTainted = 0,
        int addedCrimsonMantleSelfDamage = 0)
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
            endOfTurnUnblockableHandHpLoss,
            effectiveFacingOverride,
            newlyVulnerableEnemyIndices,
            addedColossus,
            addedPlayerTainted,
            addedCrimsonMantleSelfDamage).Outcome;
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
        int endOfTurnUnblockableHandHpLoss = 0,
        int? effectiveFacingOverride = null,
        IReadOnlySet<int>? newlyVulnerableEnemyIndices = null,
        bool addedColossus = false,
        int addedPlayerTainted = 0,
        int addedCrimsonMantleSelfDamage = 0,
        int playerHp = -1,
        int playerMaxHp = -1,
        bool combatAlreadyEndedDirectly = false)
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

        // 0.5 RegenPower.BeforeSideTurnEndEarly: heals Amount (capped by MaxHp) at player turn end BEFORE enemy attacks
        // if combat hasn't already ended directly.
        static bool IsMinionSnapshot(EnemyCombatSnapshot e) =>
            e.IsMinion || e.SafePowers.Any(p => p.Id.Contains("MINION", StringComparison.OrdinalIgnoreCase));
        bool anyNonMinion = enemies.Any(e => !IsMinionSnapshot(e));
        bool allNonMinionsDirectlyDead = enemies.Count == 0 || (anyNonMinion
            ? enemies.Where(e => !IsMinionSnapshot(e)).All(e => e.Hp <= 0)
            : enemies.All(e => e.Hp <= 0));
        if (playerPowers.Regen > 0 && playerHp >= 0 && playerMaxHp > 0 && !combatAlreadyEndedDirectly && !allNonMinionsDirectlyDead)
        {
            int regenHeal = Math.Min(playerPowers.Regen, Math.Max(0, playerMaxHp - playerHp));
            hpLost -= regenHeal;
        }

        // 1. DisintegrationPower triggers at player turn end (unpowered, blockable, after Plating/Frost; Osty does NOT absorb).
        int disintegration = Math.Max(0, playerPowers.Disintegration);
        if (disintegration > 0)
        {
            ApplySingleHitToPlayer(
                disintegration, intangible, isPoweredAttack: false,
                ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                ref remainingBuffer, ref hpLost, ref buffersUsed,
                out _);
        }

        // 1.2 ConstrictPower triggers at player turn end (ValueProp.Unpowered: blockable, Buffer, Intangible; no Osty, no TheGambit).
        // Removed immediately when Applier dies (AfterDeath).
        int constrict = Math.Max(0, playerPowers.Constrict);
        if (constrict > 0)
        {
            bool anyEnemyAlive = enemies.Any(e => e.Hp > 0 && (deadEnemyIndices == null || !deadEnemyIndices.Contains(e.Index)));
            bool applierDead = playerPowers.ConstrictApplierIndex >= 0 &&
                ((deadEnemyIndices != null && deadEnemyIndices.Contains(playerPowers.ConstrictApplierIndex)) ||
                 enemies.Any(e => e.Index == playerPowers.ConstrictApplierIndex && e.Hp <= 0));
            if (anyEnemyAlive && !applierDead)
            {
                ApplySingleHitToPlayer(
                    constrict, intangible, isPoweredAttack: false,
                    ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                    ref remainingBuffer, ref hpLost, ref buffersUsed,
                    out _);
            }
        }

        // 1.5 End-of-turn Status/Curse cards still in hand:
        // - Blockable damage (Toxic 5, Burn 2/4, Infection 3, Wither 3, Decay 2) hits Block -> Buffer -> HP (unpowered, no Osty)
        // - Unblockable HP loss (Beckon 6, Bad Luck 13, Regret N) bypasses Block directly to HP!
        int handBlockable = Math.Max(0, endOfTurnBlockableHandDamage);
        int handUnblockable = Math.Max(0, endOfTurnUnblockableHandHpLoss);
        if (handBlockable > 0)
        {
            ApplySingleHitToPlayer(
                handBlockable, intangible, isPoweredAttack: false,
                ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                ref remainingBuffer, ref hpLost, ref buffersUsed,
                out _);
        }
        if (handUnblockable > 0)
        {
            hpLost += handUnblockable;
        }
        int totalHandPenalty = handBlockable + handUnblockable;

        // 2. Death explosion damage (e.g., Steam Eruption / Explosive killed this turn; unpowered, no Osty).
        int explosionDmg = Math.Max(0, extraExplosionDamage);
        if (explosionDmg > 0)
        {
            ApplySingleHitToPlayer(
                explosionDmg, intangible, isPoweredAttack: false,
                ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                ref remainingBuffer, ref hpLost, ref buffersUsed,
                out _);
        }

        // 3. Surviving, non-stunned enemies' attacks (sequential per enemy & per hit).
        bool allNonMinionsDeadBeforeAttack = anyNonMinion && enemies
            .Where(e => !IsMinionSnapshot(e))
            .All(e =>
            {
                if (EnemyTacticsClassifier.Classify(e).Has(EnemyTraitFlags.MultiPhaseAdaptable))
                    return false;
                if (e.Hp <= 0 || (deadEnemyIndices != null && deadEnemyIndices.Contains(e.Index)))
                    return true;
                int effP = enemyPoisonOverrides != null && enemyPoisonOverrides.TryGetValue(e.Index, out int ep) ? ep : e.Poison;
                bool eInt = e.SafePowers.Any(p => EnemyTacticsClassifier.NormalizePowerId(p.Id) == "INTANGIBLE");
                return IsDeadBeforeAttack(e.Hp, effP, playerPowers.Accelerant, eInt);
            });
        int totalEnemyRaw = 0;
        int unblockedAttackDamage = 0;
        foreach (EnemyCombatSnapshot enemy in enemies)
        {
            if (enemy.Hp <= 0 || (deadEnemyIndices != null && deadEnemyIndices.Contains(enemy.Index)))
            {
                continue;
            }
            if (allNonMinionsDeadBeforeAttack && IsMinionSnapshot(enemy))
            {
                continue;
            }

            int effPoison = enemyPoisonOverrides != null && enemyPoisonOverrides.TryGetValue(enemy.Index, out int po)
                ? po
                : enemy.Poison;
            bool enemyIntangible = enemy.SafePowers.Any(p =>
                EnemyTacticsClassifier.NormalizePowerId(p.Id) == "INTANGIBLE");

            // Poison kills BEFORE enemy attacks and bypasses enemy Block.
            // Doom executes AFTER enemy attacks and therefore does NOT skip the enemy's attack!
            if (IsDeadBeforeAttack(enemy.Hp, effPoison, playerPowers.Accelerant, enemyIntangible))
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

            double baseWeakMult = playerPowers.EnemyWeakDamageMult > 0 ? playerPowers.EnemyWeakDamageMult : 0.75;
            double effWeakMult = enemy.HasDebilitate ? Math.Max(0.1, baseWeakMult - (1.0 - baseWeakMult)) : baseWeakMult;

            int initFacing = playerPowers.SurroundedFacing;
            int effFacing = effectiveFacingOverride ?? initFacing;
            bool wasBackAttack = initFacing != 0 && enemy.BackAttackSide != 0 && enemy.BackAttackSide == -initFacing;
            bool isBackAttack = effFacing != 0 && enemy.BackAttackSide != 0 && enemy.BackAttackSide == -effFacing;

            bool hadVuln = enemy.Vulnerable > 0;
            bool nowVuln = hadVuln || (newlyVulnerableEnemyIndices != null && newlyVulnerableEnemyIndices.Contains(enemy.Index));
            bool hadColossusOnEnemy = playerPowers.HasColossus && hadVuln;
            bool nowColossusOnEnemy = (playerPowers.HasColossus || addedColossus) && nowVuln;

            double playerVulnMult = playerPowers.Vulnerable > 0 ? 1.5 : 1.0;
            double initMult = (hadWeak ? effWeakMult : 1.0) * (wasBackAttack ? 1.5 : 1.0) * (hadColossusOnEnemy ? 0.5 : 1.0) * playerVulnMult;
            double finalMult = (nowWeak ? effWeakMult : 1.0) * (isBackAttack ? 1.5 : 1.0) * (nowColossusOnEnemy ? 0.5 : 1.0) * playerVulnMult;
            int totalAddDelta = netStrDelta + Math.Max(0, addedPlayerTainted);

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
                if (totalAddDelta != 0 || Math.Abs(finalMult - initMult) > 0.001)
                {
                    double approxBase = initMult > 0.01 ? Math.Ceiling(perHit / initMult) : perHit;
                    perHit = Math.Max(0, (int)Math.Floor(Math.Max(0.0, approxBase + totalAddDelta) * finalMult));
                }

                totalEnemyRaw += perHit * hitGroup.Repeats;
                for (int r = 0; r < hitGroup.Repeats; r++)
                {
                    // WuppysLoyaltyPower / CreatureCmd.GetDamageResults redirects powered enemy attacks
                    // to Wuppy BEFORE player Block; overkill spills through to player Block -> Osty -> Buffer -> HP!
                    int hitToPlayer = perHit;
                    if (remainingWuppyHp > 0)
                    {
                        int absorbedByWuppy = Math.Min(remainingWuppyHp, perHit);
                        remainingWuppyHp -= absorbedByWuppy;
                        wuppyAbsorbed += absorbedByWuppy;
                        hitToPlayer = perHit - absorbedByWuppy;
                        if (hitToPlayer <= 0) continue;
                    }

                    int hpBeforeHit = hpLost;
                    ApplySingleHitToPlayer(
                        hitToPlayer, intangible, isPoweredAttack: true,
                        ref remainingBlock, ref remainingOstyHp, ref ostyAbsorbed,
                        ref remainingBuffer, ref hpLost, ref buffersUsed,
                        out bool piercedBlock);

                    int attackHpDmg = hpLost - hpBeforeHit;
                    if (attackHpDmg > 0)
                    {
                        unblockedAttackDamage += attackHpDmg;
                    }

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

        // 4. CrimsonMantlePower triggers at the START of the next player turn (Unblockable | Unpowered).
        // Placed AFTER step 3 so it NEVER increments unblockedAttackDamage or triggers TheGambitPower!
        int totalCrimsonSelfDmg = Math.Max(0, playerPowers.CrimsonMantleSelfDamage + addedCrimsonMantleSelfDamage);
        if (totalCrimsonSelfDmg > 0)
        {
            bool hasNonMinionAlive = false;
            foreach (EnemyCombatSnapshot e in enemies)
            {
                bool isMinion = e.IsMinion || e.SafePowers.Any(p => p.Id.Contains("MINION", StringComparison.OrdinalIgnoreCase));
                if (!isMinion && e.Hp > 0) { hasNonMinionAlive = true; break; }
            }
            bool combatContinues = false;
            foreach (EnemyCombatSnapshot e in enemies)
            {
                bool isMinion = e.IsMinion || e.SafePowers.Any(p => p.Id.Contains("MINION", StringComparison.OrdinalIgnoreCase));
                if (hasNonMinionAlive && isMinion) continue;
                if (e.Hp <= 0 || (deadEnemyIndices != null && deadEnemyIndices.Contains(e.Index))) continue;
                int effPoison = enemyPoisonOverrides != null && enemyPoisonOverrides.TryGetValue(e.Index, out int ep) ? ep : e.Poison;
                bool eIntangible = e.SafePowers.Any(p =>
                    EnemyTacticsClassifier.NormalizePowerId(p.Id) == "INTANGIBLE");
                if (!IsDeadAfterEnemyTurn(e.Hp, effPoison, e.Doom, playerPowers.Accelerant, eIntangible))
                {
                    combatContinues = true;
                    break;
                }
            }
            if (combatContinues)
            {
                hpLost += totalCrimsonSelfDmg;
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

        return new DetailedDefenseOutcome(outcome, fullBlockedEnemies, unblockedHitsByEnemy, unblockedAttackDamage);
    }

    private static void ApplySingleHitToPlayer(
        int hitDamage,
        bool intangible,
        bool isPoweredAttack,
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

        // Necrobinder's Osty (DieForYouPower.ModifyUnblockedDamageTarget) ONLY absorbs powered enemy attacks!
        if (isPoweredAttack && unblocked > 0 && remainingOstyHp > 0)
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
        int enemyHardToKillCap = -1,
        double vulnerableMultiplier = 1.5,
        int enemySlowStacks = 0,
        double trackingMultiplier = 1.0)
    {
        int ignoredFlutter = 0;
        return SimulateAttackOnEnemyExtended(
            basePreviewDamage,
            hits,
            enemyWasAlreadyVulnerable,
            enemyIsNowVulnerable,
            addedPlayerStrength,
            playerIsWeak,
            enemyIsIntangible,
            firstHitBlockAmount,
            thornsDamage,
            ref enemyHp,
            ref enemyBlock,
            ref enemySlippery,
            ref enemyHardenedShellRemaining,
            ref enemyHasBeenHit,
            ref ignoredFlutter,
            out totalThornsHitsTriggered,
            out _,
            damageMultiplier: damageMultiplier,
            baseDamagePreScale: baseDamagePreScale,
            enemyHardToKillCap: enemyHardToKillCap,
            vulnerableMultiplier: vulnerableMultiplier,
            enemySlowStacks: enemySlowStacks,
            trackingMultiplier: trackingMultiplier);
    }

    /// <summary>
    /// Full attack simulation including FlutterPower (50% powered-attack damage reduction, decremented per unblocked hit,
    /// stuns enemy and drops reduction on subsequent hits once depleted).
    /// Note: StateReader passes target = null to Hook.ModifyDamage, so basePreviewDamage NEVER includes target Vulnerable;
    /// enemyIsNowVulnerable ALWAYS multiplies by vulnerableMultiplier regardless of enemyWasAlreadyVulnerable.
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
        ref int enemyFlutterStacks,
        out int totalThornsHitsTriggered,
        out bool stunnedByFlutterBreak,
        double damageMultiplier = 1.0,
        double baseDamagePreScale = 1.0,
        int enemyHardToKillCap = -1,
        double vulnerableMultiplier = 1.5,
        int enemySlowStacks = 0,
        double trackingMultiplier = 1.0)
    {
        _ = enemyWasAlreadyVulnerable;
        totalThornsHitsTriggered = 0;
        stunnedByFlutterBreak = false;
        if (enemyHp <= 0 || hits <= 0)
        {
            return 0;
        }

        double rawPerHit = basePreviewDamage * baseDamagePreScale;
        if (addedPlayerStrength != 0)
        {
            double strScale = playerIsWeak ? 0.75 : 1.0;
            rawPerHit += addedPlayerStrength * strScale;
        }
        decimal mult = 1m;
        if (enemyIsNowVulnerable)
        {
            mult *= (decimal)vulnerableMultiplier;
        }
        if (enemySlowStacks > 0)
        {
            mult *= 1m + 0.1m * enemySlowStacks;
        }
        if (Math.Abs(trackingMultiplier - 1.0) > 0.001)
        {
            mult *= (decimal)trackingMultiplier;
        }
        if (Math.Abs(damageMultiplier - 1.0) > 0.001)
        {
            mult *= (decimal)damageMultiplier;
        }
        int perHit = Math.Max(0, (int)Math.Floor((decimal)rawPerHit * mult));

        int totalHpRemoved = 0;
        for (int i = 0; i < hits && enemyHp > 0; i++)
        {
            int d = Math.Max(0, perHit);
            if (d == 0) continue;

            if (enemyFlutterStacks > 0)
            {
                d = (int)Math.Floor(d * 0.5);
            }

            if (enemyIsIntangible)
            {
                d = Math.Min(1, d);
            }

            if (thornsDamage > 0)
            {
                totalThornsHitsTriggered++;
            }

            int unblocked;
            int actual = 0;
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

                actual = Math.Min(enemyHp, unblocked);
                enemyHp -= actual;
                totalHpRemoved += actual;
            }

            // FlutterPower decrements on every powered attack hit with UnblockedDamage > 0; reaching 0 stuns!
            if (actual > 0 && enemyFlutterStacks > 0)
            {
                enemyFlutterStacks--;
                if (enemyFlutterStacks == 0 && enemyHp > 0)
                {
                    stunnedByFlutterBreak = true;
                }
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

    /// <summary>
    /// Computes expected end-of-combat relic healing.
    /// Verified against sts2.dll MeatOnTheBone.WillHealOnCombatFinished():
    /// threshold = (int)((decimal)maxHp * 0.50m); heals 12 iff currentHp &lt;= threshold, before BurningBlood.
    /// </summary>
    public static int EstimatePostCombatHeal(
        IReadOnlyList<RelicSnapshot> relics,
        int currentHp = -1,
        int maxHp = -1,
        bool includeConditionalRelics = true)
    {
        int heal = 0;
        foreach (RelicSnapshot r in relics)
        {
            string id = r.Id.ToUpperInvariant();
            if (id.StartsWith("FAKE_", StringComparison.Ordinal)) continue;
            if (id == "BURNING_BLOOD" || id.Contains("BURNING_BLOOD")) { heal += 6; continue; }
            if (id == "BLACK_BLOOD" || id.Contains("BLACK_BLOOD")) { heal += 12; continue; }
            if (id.Contains("MEAT_ON_THE_BONE"))
            {
                if (includeConditionalRelics)
                {
                    if (currentHp >= 0 && maxHp > 0)
                    {
                        int threshold = (int)((decimal)maxHp * 0.50m);
                        if (currentHp <= threshold) heal += 12;
                    }
                    else
                    {
                        heal += 6;
                    }
                }
                continue;
            }
            string d = r.DescriptionText;
            if (d.Contains("战斗结束") && (d.Contains("回复") || d.Contains("恢复")) &&
                !d.Contains("50%") && !d.Contains("低于") && !d.Contains("below", StringComparison.OrdinalIgnoreCase))
            {
                var m = System.Text.RegularExpressions.Regex.Match(d, @"(?:回复|恢复)\s*(\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int v)) heal += v;
            }
        }
        return heal;
    }

    /// <summary>
    /// Resolves exact post-combat healing actually applied on victory for audit error accounting,
    /// handling MeatOnTheBone's 50% MaxHP threshold cleanly even when only post-heal HP is observed.
    /// </summary>
    public static int ResolveEffectivePostCombatHealOnWin(
        IReadOnlyList<RelicSnapshot> relics,
        int currentHpAfterCombat,
        int playerMaxHp,
        int predictedPreHealHp)
    {
        int unconditional = EstimatePostCombatHeal(relics, includeConditionalRelics: false);
        bool hasMeat = relics.Any(r =>
        {
            string id = r.Id.ToUpperInvariant();
            return !id.StartsWith("FAKE_", StringComparison.Ordinal) && id.Contains("MEAT_ON_THE_BONE");
        });
        if (!hasMeat || playerMaxHp <= 0) return unconditional;

        int threshold = (int)((decimal)playerMaxHp * 0.50m);
        int preHealNoMeat = currentHpAfterCombat - unconditional;
        int preHealWithMeat = currentHpAfterCombat - unconditional - 12;
        if (preHealWithMeat > threshold) return unconditional;
        if (preHealNoMeat <= threshold) return unconditional + 12;
        return predictedPreHealHp <= threshold ? unconditional + 12 : unconditional;
    }
}
