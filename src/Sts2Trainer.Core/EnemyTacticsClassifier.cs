using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core;

/// <summary>
/// Generalizable tactical trait flags automatically derived from EnemyCombatSnapshot.AllPowers.
/// Covers 9 major monster mechanic archetypes across Slay the Spire 2 without hardcoding individual encounter names.
/// </summary>
[Flags]
public enum EnemyTraitFlags
{
    None = 0,
    WakeOnHpDamage = 1 << 0,       // ASLEEP / SLUMBER / HIBERNATE (Lagavulin-style sleepers)
    FullBlockStuns = 1 << 1,       // IMBALANCED (Bowlbug Rock: full block stuns)
    BreakBlockStuns = 1 << 2,      // BURROWED (Tunnel worm: breaking block stuns)
    HpThresholdStun = 1 << 3,      // PLOW (HP threshold stun)
    FirstHitBlock = 1 << 4,        // SKITTISH / CURL_UP (gains block after first hit)
    Thorns = 1 << 5,               // THORNS / SHARP_HIDE (reflects damage per hit)
    PainfulStabs = 1 << 6,         // PAINFUL_STABS (unblocked hits shuffle wounds/dazes)
    EnrageOnSkill = 1 << 7,        // ENRAGE (gains Strength on Skill play)
    CuriousOnPower = 1 << 8,       // CURIOUS (gains Strength on Power play)
    FastScalingRace = 1 << 9,      // TERRITORIAL / RITUAL / SANDPIT / RAVENOUS / DEMON_FORM
    Reattach = 1 << 10,            // REATTACH (Decimillipede: must kill all segments together)
    MultiPhaseAdaptable = 1 << 11, // ADAPTABLE (Test Subject #C177: fake death / phase transition)
    DeathExplosion = 1 << 12,      // STEAM_ERUPTION / EXPLOSIVE (on-death blast damage)
    EnemyIntangible = 1 << 13,     // INTANGIBLE (caps every incoming hit to 1)
    CrabRage = 1 << 14,            // CRAB_RAGE (King Crab: killing companion enrages +99 Block)
    DazedOnHit = 1 << 15,          // PERSONAL_HIVE (Entomancer: every hit taken shuffles Dazed into draw pile)
    PriorityCaster = 1 << 16       // MAGI_KNIGHT (Dampen deck downgrade + 35/40 bomb)
}

public sealed record EnemyTacticsProfile(
    EnemyTraitFlags Traits,
    int ThornsDamage = 0,
    int FirstHitBlockAmount = 0,
    int EnrageAmount = 0,
    int CuriousAmount = 0,
    int DeathExplosionDamage = 0,
    int PlowThreshold = 0,
    int ScalingIntensity = 0,
    IReadOnlyList<string>? Alerts = null,
    int PersonalHiveAmount = 0)
{
    public IReadOnlyList<string> SafeAlerts => Alerts ?? Array.Empty<string>();
    public bool Has(EnemyTraitFlags flag) => (Traits & flag) != 0;
}

public static class EnemyTacticsClassifier
{
    public static string NormalizePowerId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return string.Empty;
        string upper = id.Trim().ToUpperInvariant();
        if (upper.EndsWith("_POWER", StringComparison.Ordinal))
        {
            upper = upper.Substring(0, upper.Length - 6);
        }
        return upper;
    }

    public static EnemyTacticsProfile Classify(EnemyCombatSnapshot enemy)
    {
        EnemyTraitFlags traits = EnemyTraitFlags.None;
        int thornsDamage = 0;
        int firstHitBlock = 0;
        int enrageAmt = 0;
        int curiousAmt = 0;
        int deathExplosionDmg = 0;
        int plowThreshold = 0;
        int scalingIntensity = 0;
        int personalHiveAmt = 0;
        var alerts = new List<string>();

        foreach (PowerInfoSnapshot p in enemy.SafePowers)
        {
            string norm = NormalizePowerId(p.Id);
            int amt = Math.Max(0, p.Amount);

            // 1. Sleep / Hibernation (wake on HP damage)
            if (norm is "ASLEEP" or "SLUMBER" or "HIBERNATE" || norm.Contains("ASLEEP") || norm.Contains("SLUMBER") || norm.Contains("HIBERNAT"))
            {
                traits |= EnemyTraitFlags.WakeOnHpDamage;
                alerts.Add($"{enemy.Name}沉睡中(勿轻蹭打醒，优先开能力/叠Buff)");
                continue;
            }

            // 2. Full-block stun (Bowlbug Rock IMBALANCED)
            if (norm == "IMBALANCED" || norm.Contains("IMBALANCED"))
            {
                traits |= EnemyTraitFlags.FullBlockStuns;
                alerts.Add($"{enemy.Name}失衡(全额格挡本回合攻击即可眩晕)");
                continue;
            }

            // 3. Break-block stun (BURROWED)
            if (norm == "BURROWED" || norm.Contains("BURROWED"))
            {
                traits |= EnemyTraitFlags.BreakBlockStuns;
                if (enemy.Block > 0)
                {
                    alerts.Add($"{enemy.Name}潜地(破除{enemy.Block}甲立即眩晕)");
                }
                continue;
            }

            // 4. HP threshold stun (PLOW)
            if (norm == "PLOW" || norm.Contains("PLOW"))
            {
                traits |= EnemyTraitFlags.HpThresholdStun;
                plowThreshold = Math.Max(plowThreshold, amt > 0 ? amt : Math.Max(1, enemy.MaxHp / 2));
                alerts.Add($"{enemy.Name}犁冲(压血至触发线可眩晕)");
                continue;
            }

            // 5. First-hit block (SKITTISH / CURL_UP)
            if (norm is "SKITTISH" or "CURL_UP" || norm.Contains("SKITTISH") || norm.Contains("CURL_UP"))
            {
                traits |= EnemyTraitFlags.FirstHitBlock;
                int gain = amt > 0 ? amt : 7;
                firstHitBlock = Math.Max(firstHitBlock, gain);
                alerts.Add($"{enemy.Name}首击产{gain}甲(先大单段再小伤)");
                continue;
            }

            // 6. Thorns / Sharp Hide
            if (norm is "THORNS" or "SHARP_HIDE" || norm.Contains("THORNS") || norm.Contains("SHARP_HIDE"))
            {
                traits |= EnemyTraitFlags.Thorns;
                int reflect = amt > 0 ? amt : 3;
                thornsDamage = Math.Max(thornsDamage, reflect);
                alerts.Add($"{enemy.Name}荆棘{reflect}(先叠甲再攻/避低伤多段)");
                continue;
            }

            // 7. Painful Stabs
            if (norm == "PAINFUL_STABS" || norm.Contains("PAINFUL_STABS"))
            {
                traits |= EnemyTraitFlags.PainfulStabs;
                alerts.Add($"{enemy.Name}痛刺(漏血塞伤口，务必满防)");
                continue;
            }

            // 8. Enrage (Skill -> Strength)
            if (norm == "ENRAGE" || norm.Contains("ENRAGE"))
            {
                traits |= EnemyTraitFlags.EnrageOnSkill;
                int e = amt > 0 ? amt : 2;
                enrageAmt = Math.Max(enrageAmt, e);
                alerts.Add($"{enemy.Name}激怒(打技能+{e}力，尽量少打技能速杀)");
                continue;
            }

            // 9. Curious (Power -> Strength)
            if (norm == "CURIOUS" || norm.Contains("CURIOUS"))
            {
                traits |= EnemyTraitFlags.CuriousOnPower;
                int c = amt > 0 ? amt : 1;
                curiousAmt = Math.Max(curiousAmt, c);
                alerts.Add($"{enemy.Name}好奇(打能力+{c}力，审慎开能力)");
                continue;
            }

            // 10. Fast Scaling Race
            if (norm is "TERRITORIAL" or "RITUAL" or "SANDPIT" or "RAVENOUS" or "DEMON_FORM" ||
                norm.Contains("TERRITORIAL") || norm.Contains("RITUAL") || norm.Contains("SANDPIT") || norm.Contains("RAVENOUS"))
            {
                traits |= EnemyTraitFlags.FastScalingRace;
                scalingIntensity += Math.Max(2, amt);
                alerts.Add($"{enemy.Name}高速成长({p.Title}{amt}，竞速优先)");
                continue;
            }

            // 11. Reattach (Decimillipede)
            if (norm == "REATTACH" || norm.Contains("REATTACH"))
            {
                traits |= EnemyTraitFlags.Reattach;
                alerts.Add($"{enemy.Name}重连(单杀可控2回合并半血复活，优先速杀减伤并在复活窗内全收)");
                continue;
            }

            // 12. Multi-Phase Adaptable (Test Subject #C177)
            if (norm == "ADAPTABLE" || norm.Contains("ADAPTABLE"))
            {
                traits |= EnemyTraitFlags.MultiPhaseAdaptable;
                alerts.Add($"{enemy.Name}多阶段假死(归零转阶段非斩杀)");
                continue;
            }

            // 13. Death Explosion (STEAM_ERUPTION / EXPLOSIVE)
            if ((norm == "STEAM_ERUPTION" || norm.Contains("STEAM_ERUPTION") ||
                 norm == "EXPLOSIVE" || (norm.Contains("EXPLOSIVE") && !norm.Contains("ARROW"))))
            {
                traits |= EnemyTraitFlags.DeathExplosion;
                int blast = amt > 0 ? amt : 30;
                deathExplosionDmg = Math.Max(deathExplosionDmg, blast);
                alerts.Add($"{enemy.Name}亡语爆炸{blast}伤(斩杀前留够护甲)");
                continue;
            }

            // 14. Enemy Intangible
            if (norm == "INTANGIBLE" || norm.Contains("INTANGIBLE"))
            {
                traits |= EnemyTraitFlags.EnemyIntangible;
                alerts.Add($"{enemy.Name}无实体(单段锁1伤，优先多段/毒/上Buff)");
                continue;
            }

            // 15. Crab Rage (King Crab: killing partner grants +99 Block & Rage)
            if (norm == "CRAB_RAGE" || norm.Contains("CRAB_RAGE"))
            {
                traits |= EnemyTraitFlags.CrabRage;
                alerts.Add($"{enemy.Name}蟹怒(队友死后暴怒+99甲，先压主怪或控击杀时机)");
                continue;
            }

            // 16. Personal Hive (Entomancer: every attack hit shuffles Dazed into player draw pile; also scales Str + Hive every 3 turns)
            if (norm == "PERSONAL_HIVE" || norm.Contains("PERSONAL_HIVE"))
            {
                traits |= EnemyTraitFlags.DazedOnHit | EnemyTraitFlags.FastScalingRace;
                int hive = amt > 0 ? amt : 1;
                personalHiveAmt = Math.Max(personalHiveAmt, hive);
                scalingIntensity += 2;
                alerts.Add($"{enemy.Name}个人蜂巢(每受1段攻击往抽牌堆塞{hive}张眩晕，避低伤多段)");
                continue;
            }

            // 17. Vital Spark (Infested Prism: Skills gain Tainted, adding TaintedPower dmg per enemy hit!)
            if (norm == "VITAL_SPARK" || norm.Contains("VITAL_SPARK"))
            {
                int spark = amt > 0 ? amt : 3;
                alerts.Add($"{enemy.Name}污浊火花(每打技能敌人每段攻击+{spark}伤，多段或易伤时慎打低甲技能)");
                continue;
            }
        }

        if (enemy.Id.Contains("TURRET_OPERATOR", StringComparison.OrdinalIgnoreCase))
        {
            traits |= EnemyTraitFlags.FastScalingRace;
            scalingIntensity += 2;
            alerts.Add($"{enemy.Name}高频5段+装弹叠力(优先速杀或虚弱/降力)");
        }
        if (enemy.Id.Contains("MAGI_KNIGHT", StringComparison.OrdinalIgnoreCase))
        {
            traits |= EnemyTraitFlags.PriorityCaster;
            alerts.Add($"{enemy.Name}法术骑士(降级全牌库+高伤炸弹，最高优集火击杀)");
        }
        if (enemy.Id.Contains("AEONGLASS", StringComparison.OrdinalIgnoreCase) || enemy.WitherCountdown > 0)
        {
            traits |= EnemyTraitFlags.FastScalingRace;
            scalingIntensity += 3;
            if (enemy.WitherCountdown > 0)
            {
                alerts.Add($"{enemy.Name}枯萎倒计时{enemy.WitherCountdown}牌");
            }
        }
        if (enemy.HasSlow)
        {
            alerts.Add($"{enemy.Name}缓慢(+10%/牌,当前+{enemy.SlowStacks * 10}%,重击放后)");
        }

        return new EnemyTacticsProfile(
            Traits: traits,
            ThornsDamage: thornsDamage,
            FirstHitBlockAmount: firstHitBlock,
            EnrageAmount: enrageAmt,
            CuriousAmount: curiousAmt,
            DeathExplosionDamage: deathExplosionDmg,
            PlowThreshold: plowThreshold,
            ScalingIntensity: scalingIntensity,
            Alerts: alerts,
            PersonalHiveAmount: personalHiveAmt);
    }

    /// <summary>
    /// Computes aggregate scaling race pressure (0.0 .. 1.2) from alive enemies AND player-side race debuffs (e.g. SANDPIT).
    /// Higher race pressure shifts solver weights toward DPS/scaling over passive over-blocking.
    /// </summary>
    public static double ComputeRacePressure(
        IReadOnlyList<EnemyCombatSnapshot> enemies,
        IReadOnlyList<PowerInfoSnapshot>? playerPowers = null)
    {
        double pressure = 0.0;
        foreach (EnemyCombatSnapshot enemy in enemies)
        {
            if (enemy.Hp <= 0) continue;
            EnemyTacticsProfile prof = Classify(enemy);
            if (prof.Has(EnemyTraitFlags.FastScalingRace))
            {
                pressure += 0.35 + Math.Min(0.45, prof.ScalingIntensity * 0.08);
            }
            if (prof.Has(EnemyTraitFlags.EnrageOnSkill))
            {
                pressure += 0.30;
            }
            if (enemy.Strength >= 4)
            {
                pressure += 0.20;
            }
        }

        if (playerPowers != null)
        {
            foreach (PowerInfoSnapshot p in playerPowers)
            {
                string norm = NormalizePowerId(p.Id);
                if (norm == "SANDPIT" || norm.Contains("SANDPIT"))
                {
                    pressure += 0.45;
                }
                else if (norm == "CHAINS_OF_BINDING" || norm.Contains("CHAINS_OF_BINDING"))
                {
                    pressure += 0.25;
                }
                else if (norm == "VULNERABLE" && p.Amount >= 50)
                {
                    pressure += 0.25;
                }
            }
        }

        return Math.Min(1.2, pressure);
    }

    /// <summary>
    /// Deduplicated, token-efficient tactical alerts for the external AI Coach "⚠机制" line.
    /// Also checks player-side race/countdown debuffs (e.g. SANDPIT).
    /// </summary>
    public static IReadOnlyList<string> SummarizeCombatAlerts(
        IReadOnlyList<EnemyCombatSnapshot> enemies,
        IReadOnlyList<PowerInfoSnapshot>? playerPowers = null)
    {
        var alerts = new List<string>();
        bool hasReattach = false;

        foreach (EnemyCombatSnapshot enemy in enemies)
        {
            if (enemy.Hp <= 0) continue;
            EnemyTacticsProfile prof = Classify(enemy);

            // Collapse multiple Reattach segments into a single concise alert
            if (prof.Has(EnemyTraitFlags.Reattach))
            {
                if (!hasReattach)
                {
                    hasReattach = true;
                    alerts.Add("重连(单杀可控2回合并半血复活，优先速杀减伤并在复活窗内全收)");
                }
            }

            foreach (string a in prof.SafeAlerts)
            {
                if (a.Contains("重连(")) continue;
                if (!alerts.Contains(a))
                {
                    alerts.Add(a);
                }
            }
        }

        if (playerPowers != null)
        {
            foreach (PowerInfoSnapshot p in playerPowers)
            {
                string norm = NormalizePowerId(p.Id);
                if (norm == "SANDPIT" || norm.Contains("SANDPIT"))
                {
                    string alert = $"我方受流沙坑({p.Amount}，倒计时必杀竞速优先)";
                    if (!alerts.Contains(alert)) alerts.Add(alert);
                }
                else if (norm == "CHAINS_OF_BINDING" || norm.Contains("CHAINS_OF_BINDING"))
                {
                    const string alert = "我方受束缚锁链(每回合最多打1张束缚牌，精选最高价值束缚牌)";
                    if (!alerts.Contains(alert)) alerts.Add(alert);
                }
            }
        }

        return alerts;
    }
}
