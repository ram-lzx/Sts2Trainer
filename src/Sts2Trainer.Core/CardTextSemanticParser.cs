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
    bool DoublesNextPower = false,
    // v3.5: Periodic timing precision, per-turn stars, turn-ending mechanics, immediate Intangible/Buffer
    bool IsStartOfTurnPeriodic = false,
    int PerTurnStars = 0,
    bool EndsTurn = false,
    int EstimatedIntangible = 0,
    int EstimatedBuffer = 0);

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

    [GeneratedRegex(@"(?:给予|施加)(?:所有敌人|全体敌人|目标|敌人)?\s*(\d+)?\s*层?易伤|apply\s*(\d+)?\s*vulnerable", RegexOptions.IgnoreCase)]
    private static partial Regex ApplyVulnerableRegex();

    [GeneratedRegex(@"(?:给予|施加)(?:所有敌人|全体敌人|目标|敌人)?\s*(\d+)?\s*层?虚弱|apply\s*(\d+)?\s*weak", RegexOptions.IgnoreCase)]
    private static partial Regex ApplyWeakRegex();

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

    [GeneratedRegex(@"获得\s*(\d+)\s*(?:点|颗|个)?星辰|gain\s*(\d+)\s*stars?", RegexOptions.IgnoreCase)]
    private static partial Regex StarsGainAmountRegex();

    [GeneratedRegex(@"在你的回合开始|每回合开始|每个回合开始|你的回合开始|at the start of your turn", RegexOptions.IgnoreCase)]
    private static partial Regex StartOfTurnPeriodicRegex();

    [GeneratedRegex(@"在你的回合开始|每回合开始|每个回合开始|你的回合开始|在你的回合结束|每回合结束|每个回合结束|你的回合结束|每个回合|at the start of your turn|at the end of your turn|each turn", RegexOptions.IgnoreCase)]
    private static partial Regex PeriodicClauseStartRegex();

    [GeneratedRegex(@"结束你的回合|end your turn", RegexOptions.IgnoreCase)]
    private static partial Regex EndsTurnRegex();

    [GeneratedRegex(@"energy_icon|\[e\]", RegexOptions.IgnoreCase)]
    private static partial Regex EnergyIconRegex();

    [GeneratedRegex(@"star_icon", RegexOptions.IgnoreCase)]
    private static partial Regex StarIconRegex();

    [GeneratedRegex(@"获得\s*(\d+)\s*层?无实体|gain\s*(\d+)\s*intangible", RegexOptions.IgnoreCase)]
    private static partial Regex IntangibleAmountRegex();

    [GeneratedRegex(@"获得\s*(\d+)\s*层?缓冲|gain\s*(\d+)\s*buffer", RegexOptions.IgnoreCase)]
    private static partial Regex BufferAmountRegex();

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

    private static string StripPileNounsForDrawCheck(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return Regex.Replace(
            text,
            @"抽牌堆|弃牌堆|消耗堆|手牌堆|draw\s+pile|discard\s+pile|exhaust\s+pile",
            " ",
            RegexOptions.IgnoreCase);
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
        string rawSafe = rawDescription ?? string.Empty;
        int rawEnergyIcons = EnergyIconRegex().Matches(rawSafe).Count;
        int rawStarIcons = StarIconRegex().Matches(rawSafe).Count;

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
        // Exclude self-targeted temporary Strength buffs ("获得...力量。回合结束时失去...力量")
        bool isSelfTempStrength =
            (text.Contains("获得") && text.Contains("力量") && text.Contains("回合结束时") && text.Contains("失去")) ||
            (lower.Contains("gain") && lower.Contains("strength") && lower.Contains("end of your turn") && lower.Contains("lose"));
        int strDown = isSelfTempStrength ? 0 : ExtractNum(StrengthDownAmountRegex().Match(text));
        if (strDown > 0)
        {
            roles |= CardRoles.StrengthDown;
        }
        else if (!isSelfTempStrength &&
                 ((text.Contains("失去") && text.Contains("力量")) || (lower.Contains("lose") && lower.Contains("strength"))))
        {
            roles |= CardRoles.StrengthDown;
            strDown = 2;
        }

        // Draw (including "消耗所有手牌，抽取等量牌" like Stoke)
        // Strip pile nouns ("抽牌堆"/"弃牌堆"/"消耗堆"/"draw pile") so cards like Headbutt are NEVER misclassified as Draw!
        string drawProbe = StripPileNounsForDrawCheck(text);
        string drawProbeLower = drawProbe.ToLowerInvariant();
        int draw = ExtractNum(DrawAmountRegex().Match(drawProbe));
        if (draw > 0)
        {
            roles |= CardRoles.Draw;
        }
        else if (drawProbe.Contains("抽取等量") || drawProbe.Contains("抽等量") || drawProbe.Contains("抽牌") || drawProbeLower.Contains("draw a card") || drawProbeLower.Contains("draw cards") || drawProbeLower.Contains("draw that many"))
        {
            roles |= CardRoles.Draw;
            draw = 2;
        }

        // Vulnerable / Weak / Other debuffs — require explicit application verb so conditional checks
        // (e.g. Dismantle "如果敌人拥有易伤" / Bully / Colossus) NEVER false-positive!
        int vuln = 0;
        Match vulnMatch = ApplyVulnerableRegex().Match(text);
        if (vulnMatch.Success)
        {
            roles |= CardRoles.Vulnerable;
            vuln = Math.Max(1, ExtractNum(vulnMatch));
        }

        int weak = 0;
        Match weakMatch = ApplyWeakRegex().Match(text);
        if (weakMatch.Success)
        {
            roles |= CardRoles.Weak;
            weak = Math.Max(1, ExtractNum(weakMatch));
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

        int estimatedIntangible = ExtractNum(IntangibleAmountRegex().Match(text));
        if (estimatedIntangible == 0 && (text.Contains("无实体") || lower.Contains("intangible")))
        {
            estimatedIntangible = 1;
        }

        int estimatedBuffer = ExtractNum(BufferAmountRegex().Match(text));
        if (estimatedBuffer == 0 && (text.Contains("缓冲") || lower.Contains("buffer")))
        {
            estimatedBuffer = 1;
        }

        if (estimatedIntangible > 0 || estimatedBuffer > 0)
        {
            roles |= CardRoles.Block | CardRoles.BuffScaling;
        }

        if (text.Contains("获得") && (text.Contains("力量") || text.Contains("敏捷") || text.Contains("集中") || text.Contains("金属化")))
        {
            roles |= CardRoles.BuffScaling;
        }

        // Exhaust synergy PAYOFFS & mass-exhaust engines ONLY (Dark Embrace, Feel No Pain, Fiend Fire, Second Wind, Stoke, Charon's Ashes).
        // Do NOT tag single-card exhaust consumers ("消耗一张牌" / "有牌被消耗" / "并将其消耗") as ExhaustSynergy anchors!
        if (text.Contains("每当你消耗") || text.Contains("消耗所有手牌") || text.Contains("消耗你的所有手牌") ||
            text.Contains("消耗所有非攻击") || text.Contains("手牌中的所有非攻击") ||
            lower.Contains("whenever you exhaust") || lower.Contains("exhaust your hand") ||
            lower.Contains("exhaust all non-attack"))
        {
            roles |= CardRoles.ExhaustSynergy;
        }

        // Discard / Sly synergy
        if (text.Contains("丢弃") || text.Contains("弃置") || lower.Contains("discard"))
        {
            roles |= CardRoles.DiscardSynergy;
        }

        if (text.Contains("奇巧") || text.Contains("狡诈") || lower.Contains("sly"))
        {
            roles |= CardRoles.Sly | CardRoles.DiscardSynergy;
        }

        // Energy / Stars / Forge / Osty
        if (rawEnergyIcons > 0 || rawStarIcons > 0 ||
            (text.Contains("获得") && (text.Contains("能量") || text.Contains("星辰"))) ||
            (lower.Contains("gain") && (lower.Contains("energy") || lower.Contains("star"))))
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

        if (BlockAmountRegex().IsMatch(text) || text.Contains("获得格挡") || lower.Contains("gain block"))
        {
            roles |= CardRoles.Block;
        }

        // Match standalone Exhaust keyword clause only (e.g. "消耗。" / "Exhaust."), NOT "消耗一张牌" or "若本回合有牌被消耗"!
        if (Regex.IsMatch(text, @"(?:^|[。\.！!\n]\s*)消耗(?:[。\.！!]|\s*$)") ||
            Regex.IsMatch(lower, @"(?:^|[\.!\n]\s*)exhaust(?:[\.!]|\s*$)"))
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

        // --- v3.4 / v3.5: Periodic / Per-turn Power effects (Crimson Mantle, Metallicize, Combust, Demon Form, Brutality, Berserk) ---
        int perTurnBlock = 0;
        int perTurnSelfHpLoss = 0;
        int perTurnDamage = 0;
        int perTurnStrength = 0;
        int perTurnDraw = 0;
        int perTurnEnergy = 0;
        int perTurnStars = 0;

        bool isStartOfTurnPeriodic = StartOfTurnPeriodicRegex().IsMatch(text);
        bool endsTurn = EndsTurnRegex().IsMatch(text);

        // Extract periodic effects ONLY from the substring starting at the periodic trigger clause!
        // Prevents immediate pre-clause effects (e.g. NEUROSURGE "获得3能量。在你的回合开始时，失去3生命")
        // from being falsely swallowed into PerTurnEnergy / PerTurnBlock!
        Match periodicMatch = PeriodicClauseStartRegex().Match(text);
        if (periodicMatch.Success)
        {
            roles |= CardRoles.BuffScaling;
            string periodicTail = text.Substring(periodicMatch.Index);
            string periodicTailLower = periodicTail.ToLowerInvariant();

            Match rawPeriodicMatch = PeriodicClauseStartRegex().Match(rawSafe);
            string rawPeriodicTail = rawPeriodicMatch.Success ? rawSafe.Substring(rawPeriodicMatch.Index) : string.Empty;
            int periodicEnergyIcons = EnergyIconRegex().Matches(rawPeriodicTail).Count;
            int periodicStarIcons = StarIconRegex().Matches(rawPeriodicTail).Count;

            perTurnBlock = ExtractNum(BlockAmountRegex().Match(periodicTail));
            perTurnSelfHpLoss = ExtractNum(HpLossAmountRegex().Match(periodicTail));
            perTurnDamage = ExtractNum(DamageAmountRegex().Match(periodicTail));
            perTurnStrength = ExtractNum(StrengthGainAmountRegex().Match(periodicTail));
            string periodicDrawProbe = StripPileNounsForDrawCheck(periodicTail);
            string periodicDrawProbeLower = periodicDrawProbe.ToLowerInvariant();
            perTurnDraw = ExtractNum(DrawAmountRegex().Match(periodicDrawProbe));
            if (perTurnDraw == 0 && (periodicDrawProbe.Contains("多抽1张") || periodicDrawProbe.Contains("多抽 1 张") || periodicDrawProbeLower.Contains("draw 1 additional") || periodicDrawProbeLower.Contains("draw a card")))
            {
                perTurnDraw = 1;
            }
            perTurnEnergy = ExtractNum(EnergyGainAmountRegex().Match(periodicTail));
            if (perTurnEnergy == 0 && periodicEnergyIcons > 0)
            {
                perTurnEnergy = periodicEnergyIcons;
            }
            else if (perTurnEnergy == 0 && (periodicTail.Contains("[E]") || periodicTail.Contains("额外能量") || periodicTailLower.Contains("gain [e]")))
            {
                perTurnEnergy = 1;
            }

            perTurnStars = ExtractNum(StarsGainAmountRegex().Match(periodicTail));
            if (perTurnStars == 0 && periodicStarIcons > 0)
            {
                perTurnStars = periodicStarIcons;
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
            ((text.Contains("每当你打出一张牌") || text.Contains("你每打出一张牌")) && text.Contains("格挡") ||
             (lower.Contains("whenever you play a card") && lower.Contains("block"))))
        {
            triggerCardPlayBlock = Math.Max(1, ExtractNum(BlockAmountRegex().Match(text)));
        }

        int triggerCardPlayDamage = 0;
        if (((text.Contains("每当你打出一张牌") || text.Contains("你每打出一张牌")) && text.Contains("伤害")) ||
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
            DoublesNextPower: doublesNextPower,
            IsStartOfTurnPeriodic: isStartOfTurnPeriodic,
            PerTurnStars: perTurnStars,
            EndsTurn: endsTurn,
            EstimatedIntangible: estimatedIntangible,
            EstimatedBuffer: estimatedBuffer);
    }
}
