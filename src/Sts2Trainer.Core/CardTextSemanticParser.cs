using System;
using System.Text.RegularExpressions;

namespace Sts2Trainer.Core;

public sealed record ParsedTextSemantics(
    CardRoles ExtraRoles,
    CardDynamics ExtraDynamics,
    int EstimatedDraw,
    int EstimatedStrengthDown,
    int EstimatedVulnerable,
    int EstimatedWeak,
    int EstimatedPlating,
    bool IsAoE,
    // v3.4: Periodic DCF power mechanics & non-commutative intra-turn modifiers
    bool UpgradesAllHand = false,
    bool UpgradesOneHand = false,
    int PerTurnBlock = 0,
    int PerTurnSelfHpLoss = 0,
    int PerTurnDamage = 0,
    int PerTurnStrength = 0,
    int PerTurnDraw = 0,
    int PerTurnEnergy = 0,
    bool TriggerOnExhaustDraw = false,
    int TriggerOnExhaustBlock = 0,
    int TriggerOnAttackBlock = 0,
    int TriggerOnCardPlayBlock = 0,
    int TriggerOnCardPlayDamage = 0,
    bool DoublesNextAttack = false,
    bool DoublesNextSkill = false,
    bool DoublesNextPower = false);

/// <summary>
/// Parses stripped localization card text (Chinese + English) to catch mechanics that
/// DynamicVars alone miss (e.g. Piercing Wail AoE Strength-down, Stoke exhaust-hand-and-draw,
/// Crimson Mantle periodic block/HP trade, Armaments hand upgrades, trigger powers, and doublers).
/// </summary>
public static partial class CardTextSemanticParser
{
    [GeneratedRegex(@"\[[^\]]+\]")]
    private static partial Regex BbCodeRegex();

    [GeneratedRegex(@"(?:失去|降低)\s*(\d+)\s*点?力量|loses?\s*(\d+)\s*strength", RegexOptions.IgnoreCase)]
    private static partial Regex StrengthDownAmountRegex();

    [GeneratedRegex(@"(?:抽|抽取)\s*(\d+)\s*张|draw\s*(\d+)\s*card", RegexOptions.IgnoreCase)]
    private static partial Regex DrawAmountRegex();

    [GeneratedRegex(@"(\d+)\s*层?覆甲|(\d+)\s*plating", RegexOptions.IgnoreCase)]
    private static partial Regex PlatingAmountRegex();

    [GeneratedRegex(@"(?:获得|给予)\s*(\d+)\s*点?格挡|gain\s*(\d+)\s*block", RegexOptions.IgnoreCase)]
    private static partial Regex BlockAmountRegex();

    [GeneratedRegex(@"(?:失去|扣除)\s*(\d+)\s*点?生命|lose\s*(\d+)\s*hp", RegexOptions.IgnoreCase)]
    private static partial Regex HpLossAmountRegex();

    [GeneratedRegex(@"造成\s*(\d+)\s*点?伤害|deal\s*(\d+)\s*damage", RegexOptions.IgnoreCase)]
    private static partial Regex DamageAmountRegex();

    [GeneratedRegex(@"获得\s*(\d+)\s*点?力量|gain\s*(\d+)\s*strength", RegexOptions.IgnoreCase)]
    private static partial Regex StrengthGainAmountRegex();

    [GeneratedRegex(@"获得\s*(\d+)\s*点?能量|gain\s*(\d+)\s*energy", RegexOptions.IgnoreCase)]
    private static partial Regex EnergyGainAmountRegex();

    private static int ExtractNum(Match m)
    {
        if (!m.Success) return 0;
        for (int i = 1; i < m.Groups.Count; i++)
        {
            if (!string.IsNullOrEmpty(m.Groups[i].Value) && int.TryParse(m.Groups[i].Value, out int n))
            {
                return n;
            }
        }
        return 0;
    }

    public static string StripFormatting(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string noTags = BbCodeRegex().Replace(raw, " ");
        return Regex.Replace(noTags, @"\s+", " ").Trim();
    }

    public static ParsedTextSemantics Parse(string? rawDescription)
    {
        string text = StripFormatting(rawDescription);
        if (string.IsNullOrEmpty(text))
        {
            return new ParsedTextSemantics(CardRoles.None, CardDynamics.None, 0, 0, 0, 0, 0, false);
        }

        string lower = text.ToLowerInvariant();
        CardRoles roles = CardRoles.None;
        CardDynamics dynamics = CardDynamics.None;

        bool isAoE = text.Contains("所有敌人") || text.Contains("全体敌人") || lower.Contains("all enemies");
        if (isAoE)
        {
            roles |= CardRoles.AoE;
        }

        // Strength down (e.g., Piercing Wail / Malaise / Disarm)
        int strDown = ExtractNum(StrengthDownAmountRegex().Match(text));
        if (strDown > 0)
        {
            roles |= CardRoles.StrengthDown;
        }
        else if ((text.Contains("失去") && text.Contains("力量")) || (lower.Contains("lose") && lower.Contains("strength")))
        {
            roles |= CardRoles.StrengthDown;
            strDown = 2;
        }

        // Draw (including "消耗所有手牌，抽取等量牌" like Stoke)
        int draw = ExtractNum(DrawAmountRegex().Match(text));
        if (draw > 0)
        {
            roles |= CardRoles.Draw;
        }
        else if (text.Contains("抽取等量") || text.Contains("抽等量") || text.Contains("抽牌") || lower.Contains("draw a card") || lower.Contains("draw cards") || lower.Contains("draw that many"))
        {
            roles |= CardRoles.Draw;
            draw = 2;
        }

        // Vulnerable / Weak / Other debuffs
        int vuln = 0;
        if (text.Contains("易伤") || lower.Contains("vulnerable"))
        {
            roles |= CardRoles.Vulnerable;
            vuln = 1;
        }

        int weak = 0;
        if (text.Contains("虚弱") || lower.Contains("weak"))
        {
            roles |= CardRoles.Weak;
            weak = 1;
        }

        if (text.Contains("中毒") || text.Contains("厄运") || text.Contains("瓦解") || lower.Contains("poison") || lower.Contains("doom") || lower.Contains("disintegrat"))
        {
            roles |= CardRoles.OtherDebuff;
        }

        // Plating / Buffer / Intangible / Scaling Buffs
        int plating = ExtractNum(PlatingAmountRegex().Match(text));
        if (plating > 0)
        {
            roles |= CardRoles.Block | CardRoles.BuffScaling;
        }
        else if (text.Contains("覆甲") || lower.Contains("plating"))
        {
            roles |= CardRoles.Block | CardRoles.BuffScaling;
            plating = 2;
        }

        if (text.Contains("缓冲") || text.Contains("无实体") || lower.Contains("buffer") || lower.Contains("intangible"))
        {
            roles |= CardRoles.Block | CardRoles.BuffScaling;
        }

        if (text.Contains("获得") && (text.Contains("力量") || text.Contains("敏捷") || text.Contains("集中") || text.Contains("金属化")))
        {
            roles |= CardRoles.BuffScaling;
        }

        // Exhaust synergy (Dark Embrace, Feel No Pain, Stoke, Fiend Fire, etc.)
        if (text.Contains("每当你消耗") || text.Contains("消耗所有手牌") || text.Contains("消耗你的所有手牌") || text.Contains("消耗手牌") || text.Contains("消耗一张") || text.Contains("消耗 1 张") || lower.Contains("whenever you exhaust") || lower.Contains("exhaust your hand") || lower.Contains("exhaust a card"))
        {
            roles |= CardRoles.ExhaustSynergy;
        }

        // Discard / Sly synergy
        if (text.Contains("丢弃") || text.Contains("弃置") || lower.Contains("discard"))
        {
            roles |= CardRoles.DiscardSynergy;
        }

        if (text.Contains("狡诈") || lower.Contains("sly"))
        {
            roles |= CardRoles.Sly | CardRoles.DiscardSynergy;
        }

        // Energy / Stars / Forge / Osty
        if ((text.Contains("获得") && (text.Contains("能量") || text.Contains("星辰"))) || (lower.Contains("gain") && (lower.Contains("energy") || lower.Contains("star"))))
        {
            roles |= CardRoles.EnergyOrStars;
        }

        if (text.Contains("锻造") || text.Contains("君王之刃") || lower.Contains("forge") || lower.Contains("sovereign"))
        {
            roles |= CardRoles.ForgeOrStarsPayoff | CardRoles.BuffScaling;
        }

        if (text.Contains("奥斯蒂") || text.Contains("召唤") || lower.Contains("osty") || lower.Contains("summon"))
        {
            roles |= CardRoles.OstyOrSummon;
        }

        if (text.Contains("格挡") || lower.Contains("block"))
        {
            roles |= CardRoles.Block;
        }

        if (text.Contains("消耗") || lower.Contains("exhaust"))
        {
            dynamics |= CardDynamics.Exhaust;
        }

        // --- v3.4: Hand Upgrade detection (Armaments / Armaments+ / Apotheosis) ---
        bool upgradesAllHand =
            (text.Contains("升级") && (text.Contains("所有手牌") || text.Contains("手牌中的所有") || text.Contains("所有牌") || text.Contains("全部手牌") || text.Contains("本场战斗中的所有"))) ||
            lower.Contains("upgrade all cards in your hand") ||
            lower.Contains("upgrade all of your cards");

        bool upgradesOneHand = !upgradesAllHand && (
            (text.Contains("升级") && (text.Contains("手牌") || text.Contains("一张牌") || text.Contains("1张牌"))) ||
            lower.Contains("upgrade a card in your hand"));

        if (upgradesAllHand || upgradesOneHand)
        {
            roles |= CardRoles.BuffScaling;
        }

        // --- v3.4: Periodic / Per-turn Power effects (Crimson Mantle, Metallicize, Combust, Demon Form, Brutality, Berserk) ---
        int perTurnBlock = 0;
        int perTurnSelfHpLoss = 0;
        int perTurnDamage = 0;
        int perTurnStrength = 0;
        int perTurnDraw = 0;
        int perTurnEnergy = 0;

        bool isPeriodic =
            text.Contains("每回合开始") || text.Contains("每回合结束") || text.Contains("你的回合开始") || text.Contains("你的回合结束") ||
            text.Contains("每个回合") || lower.Contains("at the start of your turn") || lower.Contains("at the end of your turn") ||
            lower.Contains("each turn");

        if (isPeriodic)
        {
            roles |= CardRoles.BuffScaling;
            perTurnBlock = ExtractNum(BlockAmountRegex().Match(text));
            perTurnSelfHpLoss = ExtractNum(HpLossAmountRegex().Match(text));
            perTurnDamage = ExtractNum(DamageAmountRegex().Match(text));
            perTurnStrength = ExtractNum(StrengthGainAmountRegex().Match(text));
            perTurnDraw = ExtractNum(DrawAmountRegex().Match(text));
            if (perTurnDraw == 0 && (text.Contains("多抽1张") || text.Contains("多抽 1 张") || lower.Contains("draw 1 additional") || lower.Contains("draw a card")))
            {
                perTurnDraw = 1;
            }
            perTurnEnergy = ExtractNum(EnergyGainAmountRegex().Match(text));
            if (perTurnEnergy == 0 && (text.Contains("[E]") || text.Contains("额外能量") || lower.Contains("gain [e]")))
            {
                perTurnEnergy = 1;
            }
        }

        // --- v3.4: Intra-turn Trigger Powers (Dark Embrace, Feel No Pain, Rage, After Image, Thousand Cuts) ---
        bool triggerExhaustDraw =
            (text.Contains("每当你消耗") && text.Contains("抽")) ||
            (lower.Contains("whenever you exhaust") && lower.Contains("draw"));

        int triggerExhaustBlock = 0;
        if ((text.Contains("每当你消耗") && text.Contains("格挡")) ||
            (lower.Contains("whenever you exhaust") && lower.Contains("block")))
        {
            triggerExhaustBlock = Math.Max(3, ExtractNum(BlockAmountRegex().Match(text)));
        }

        int triggerAttackBlock = 0;
        if ((text.Contains("每当你打出") && text.Contains("攻击") && text.Contains("格挡")) ||
            (lower.Contains("whenever you play an attack") && lower.Contains("block")))
        {
            triggerAttackBlock = Math.Max(3, ExtractNum(BlockAmountRegex().Match(text)));
        }

        int triggerCardPlayBlock = 0;
        if (triggerAttackBlock == 0 &&
            ((text.Contains("每当你打出一张牌") && text.Contains("格挡")) ||
             (lower.Contains("whenever you play a card") && lower.Contains("block"))))
        {
            triggerCardPlayBlock = Math.Max(1, ExtractNum(BlockAmountRegex().Match(text)));
        }

        int triggerCardPlayDamage = 0;
        if ((text.Contains("每当你打出一张牌") && text.Contains("伤害")) ||
            (lower.Contains("whenever you play a card") && lower.Contains("damage")))
        {
            triggerCardPlayDamage = Math.Max(1, ExtractNum(DamageAmountRegex().Match(text)));
        }

        // --- v3.4: Next-card doublers (Double Tap, Burst, Amplify) ---
        bool doublesNextAttack =
            (text.Contains("下一张攻击") && (text.Contains("两次") || text.Contains("2次"))) ||
            (lower.Contains("next attack") && lower.Contains("twice"));
        bool doublesNextSkill =
            (text.Contains("下一张技能") && (text.Contains("两次") || text.Contains("2次"))) ||
            (lower.Contains("next skill") && lower.Contains("twice"));
        bool doublesNextPower =
            (text.Contains("下一张能力") && (text.Contains("两次") || text.Contains("2次"))) ||
            (lower.Contains("next power") && lower.Contains("twice"));

        return new ParsedTextSemantics(
            ExtraRoles: roles,
            ExtraDynamics: dynamics,
            EstimatedDraw: draw,
            EstimatedStrengthDown: strDown,
            EstimatedVulnerable: vuln,
            EstimatedWeak: weak,
            EstimatedPlating: plating,
            IsAoE: isAoE,
            UpgradesAllHand: upgradesAllHand,
            UpgradesOneHand: upgradesOneHand,
            PerTurnBlock: perTurnBlock,
            PerTurnSelfHpLoss: perTurnSelfHpLoss,
            PerTurnDamage: perTurnDamage,
            PerTurnStrength: perTurnStrength,
            PerTurnDraw: perTurnDraw,
            PerTurnEnergy: perTurnEnergy,
            TriggerOnExhaustDraw: triggerExhaustDraw,
            TriggerOnExhaustBlock: triggerExhaustBlock,
            TriggerOnAttackBlock: triggerAttackBlock,
            TriggerOnCardPlayBlock: triggerCardPlayBlock,
            TriggerOnCardPlayDamage: triggerCardPlayDamage,
            DoublesNextAttack: doublesNextAttack,
            DoublesNextSkill: doublesNextSkill,
            DoublesNextPower: doublesNextPower);
    }
}
