using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Sts2Trainer.Core.Overworld;

public sealed record EventOptionSnapshot(
    int Index,
    string Title,
    string Description,
    bool IsLocked,
    bool IsProceed,
    string? RelicId = null,
    string? RawRelicDescription = null,
    string? RelicTitle = null,
    string? LostRelicId = null,
    string? LostRelicTitle = null,
    string? LostRelicDescription = null,
    string? LostPotionId = null,
    string? LostPotionTitle = null,
    string TextKey = "",
    string ClairvoyantPreview = "");

public sealed record EventOptionEvaluation(
    int Rank,
    int OptionIndex,
    string Title,
    int Score,
    string RiskTag,
    string OneLineReason,
    string ClairvoyantPreview = "");

public sealed record EventAnalysisSummary(
    string EventTitle,
    int PlayerHp,
    int PlayerMaxHp,
    int Gold,
    int DeckSize,
    IReadOnlyList<EventOptionEvaluation> RankedOptions);

/// <summary>
/// Parses event option titles and descriptions (Chinese & English) and scores each choice
/// against the player's current HP ratio, Gold, Deck size, and Act progression.
/// </summary>
public static partial class EventAnalyzer
{
    [GeneratedRegex(@"(?:失去|降低|减少)\s*(\d+)\s*点?(?:最大生命|生命上限)|最大生命(?:值)?\s*[-−]\s*(\d+)|lose\s*(\d+)\s*max\s*hp", RegexOptions.IgnoreCase)]
    private static partial Regex MaxHpCostRegex();

    [GeneratedRegex(@"(?:失去|受到)\s*(\d+)\s*点?(?:生命(?!上限)|伤害)|lose\s*(\d+)\s*hp(?!\s*max)|take\s*(\d+)\s*damage", RegexOptions.IgnoreCase)]
    private static partial Regex HpCostRegex();

    [GeneratedRegex(@"(?:回复|恢复)\s*(\d+)\s*点?生命|heal\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex HealRegex();

    [GeneratedRegex(@"(?:获得|得到)\s*(\d+)\s*金币|gain\s*(\d+)\s*gold", RegexOptions.IgnoreCase)]
    private static partial Regex GoldGainRegex();

    [GeneratedRegex(@"(?:失去|花费|给予|给他|支付)\s*(\d+)\s*金币|(?:lose|spend|give|pay)\s*(\d+)\s*gold", RegexOptions.IgnoreCase)]
    private static partial Regex GoldCostRegex();

    [GeneratedRegex(@"(?:失去|受到)\s*(\d+)\s*%\s*(?:的)?(?:最大)?生命|lose\s*(\d+)\s*%\s*(?:of\s+your\s+)?(?:max\s+)?hp", RegexOptions.IgnoreCase)]
    private static partial Regex HpPctCostRegex();

    [GeneratedRegex(@"(?:回复|恢复)\s*(\d+)\s*%\s*(?:的)?(?:最大)?生命|heal\s*(\d+)\s*%\s*(?:of\s+your\s+)?(?:max\s+)?hp", RegexOptions.IgnoreCase)]
    private static partial Regex HealPctRegex();

    public static EventAnalysisSummary Analyze(
        string eventTitle,
        IReadOnlyList<EventOptionSnapshot> options,
        int playerHp,
        int playerMaxHp,
        int gold,
        int deckSize,
        int actIndex,
        IReadOnlyList<CardSnapshot>? currentDeck = null,
        int postCombatHeal = 0,
        int currentMaxEnergy = 3,
        IReadOnlyList<string>? currentRelicIds = null,
        int floor = 0,
        string? actBossId = null)
    {
        double hpRatio = playerMaxHp > 0 ? Math.Clamp((double)playerHp / playerMaxHp, 0.0, 1.0) : 1.0;
        IReadOnlyList<CardSnapshot> safeDeck = currentDeck ?? Array.Empty<CardSnapshot>();
        bool isBattlewornDummy = IsBattlewornDummyEvent(eventTitle, options);
        int estimatedDummy3TurnDps = isBattlewornDummy ? EstimateThreeTurnDummyDps(safeDeck, actIndex) : 0;
        var results = new List<(EventOptionSnapshot Opt, double Score, string RiskTag, string Reason)>();

        foreach (EventOptionSnapshot opt in options)
        {
            if (opt.IsLocked || opt.IsProceed)
            {
                continue;
            }

            string cleanTitle = CardTextSemanticParser.StripFormatting(opt.Title);
            string cleanDesc = CardTextSemanticParser.StripFormatting(opt.Description);
            string full = $"{cleanTitle} {cleanDesc}";
            string lower = full.ToLowerInvariant();

            // Dedicated Battleworn Training Dummy handler: 0 HP loss, strict 3-turn DPS check (no reward if timed out!)
            if (isBattlewornDummy)
            {
                double dummyScore;
                string dummyRisk;
                string dummyReason;
                if (full.Contains("300") || full.Contains("第3档") || lower.Contains("setting 3"))
                {
                    if (estimatedDummy3TurnDps >= 285)
                    {
                        dummyScore = 84.0; dummyRisk = "稳过·0战损";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，可打穿300血稳拿遗物";
                    }
                    else if (estimatedDummy3TurnDps >= 230)
                    {
                        dummyScore = 58.0; dummyRisk = "可能超时";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，冲300血有超时空手风险";
                    }
                    else
                    {
                        dummyScore = 24.0; dummyRisk = "输出不足";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，难打穿300血(超时无奖励)";
                    }
                }
                else if (full.Contains("150") || full.Contains("第2档") || lower.Contains("setting 2"))
                {
                    if (estimatedDummy3TurnDps >= 145)
                    {
                        dummyScore = 78.0; dummyRisk = "稳过·0战损";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，稳过150血随机升2张牌";
                    }
                    else if (estimatedDummy3TurnDps >= 115)
                    {
                        dummyScore = 56.0; dummyRisk = "可能超时";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，冲150血需牌序顺利";
                    }
                    else
                    {
                        dummyScore = 30.0; dummyRisk = "输出不足";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，难打穿150血(超时无奖励)";
                    }
                }
                else
                {
                    if (estimatedDummy3TurnDps >= 70)
                    {
                        dummyScore = 64.0; dummyRisk = "稳过·0战损";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，保底稳拿1瓶药水";
                    }
                    else
                    {
                        dummyScore = 48.0; dummyRisk = "保底";
                        dummyReason = $"0战损木桩：3回合预估输出约{estimatedDummy3TurnDps}伤，最低档容错最高";
                    }
                }

                results.Add((opt, dummyScore, dummyRisk, dummyReason));
                continue;
            }

            double score = 50.0;
            var positives = new List<(double W, string Text)>();
            var negatives = new List<(double W, string Text)>();
            bool highRisk = false;

            // 0. Direct Relic Evaluation (Ancient Blessings like Neow / Tezcatara / Pael / Nonupeipe & Relic Events!)
            bool evaluatedExplicitRelic = false;
            if (!string.IsNullOrWhiteSpace(opt.RelicId) && !string.IsNullOrWhiteSpace(opt.LostRelicId))
            {
                string gainName = !string.IsNullOrWhiteSpace(opt.RelicTitle) ? opt.RelicTitle! : opt.RelicId!;
                string lostName = !string.IsNullOrWhiteSpace(opt.LostRelicTitle) ? opt.LostRelicTitle! : opt.LostRelicId!;
                int gainScore = RelicEvaluator.ScoreRelic(
                    opt.RelicId!, gainName, opt.RawRelicDescription ?? opt.Description,
                    safeDeck, actIndex, playerHp, playerMaxHp, postCombatHeal, currentMaxEnergy,
                    currentRelicIds, floor, gold, actBossId);
                int loseScore = RelicEvaluator.ScoreRelic(
                    opt.LostRelicId!, lostName, opt.LostRelicDescription ?? string.Empty,
                    safeDeck, actIndex, playerHp, playerMaxHp, postCombatHeal, currentMaxEnergy,
                    currentRelicIds, floor, gold, actBossId);
                int net = gainScore - loseScore;
                score = 50.0 + net * 0.90;
                evaluatedExplicitRelic = true;
                if (net >= 0)
                {
                    positives.Add((Math.Max(5.0, net), $"交出【{lostName}({loseScore})】换【{gainName}({gainScore})】(净赚+{net})"));
                }
                else
                {
                    negatives.Add((Math.Abs(net), $"交出【{lostName}({loseScore})】换【{gainName}({gainScore})】(净亏{net})"));
                }
            }
            else if (!string.IsNullOrWhiteSpace(opt.RelicId))
            {
                int relicScore = RelicEvaluator.ScoreRelic(
                    opt.RelicId,
                    cleanTitle,
                    opt.RawRelicDescription ?? opt.Description,
                    safeDeck,
                    actIndex,
                    playerHp,
                    playerMaxHp,
                    postCombatHeal,
                    currentMaxEnergy,
                    currentRelicIds,
                    floor,
                    gold,
                    actBossId);
                // Center around 50 baseline so a 92-score Energy relic becomes ~86 while an 18-score brick becomes ~24
                double delta = (relicScore - 50) * 0.85;
                score += delta;
                evaluatedExplicitRelic = true;
                string cleanRelicDesc = CardTextSemanticParser.StripFormatting(opt.RawRelicDescription ?? "");
                string shortEffect = cleanRelicDesc.Length > 34 ? cleanRelicDesc[..34] + "…" : cleanRelicDesc;
                if (delta >= 0)
                {
                    positives.Add((Math.Max(5.0, delta), $"赐福遗物评分{relicScore}{(string.IsNullOrEmpty(shortEffect) ? "" : $": {shortEffect}")}"));
                }
                else
                {
                    negatives.Add((Math.Abs(delta), $"遗物与当前牌组不契合(评分{relicScore})"));
                }
            }
            else if (!string.IsNullOrWhiteSpace(opt.LostRelicId))
            {
                string lostName = !string.IsNullOrWhiteSpace(opt.LostRelicTitle) ? opt.LostRelicTitle! : opt.LostRelicId!;
                int loseScore = RelicEvaluator.ScoreRelic(
                    opt.LostRelicId!, lostName, opt.LostRelicDescription ?? string.Empty,
                    safeDeck, actIndex, playerHp, playerMaxHp, postCombatHeal, currentMaxEnergy,
                    currentRelicIds, floor, gold, actBossId);
                int net = 72 - loseScore;
                score = 50.0 + net * 0.90;
                evaluatedExplicitRelic = true;
                if (net >= 0)
                {
                    positives.Add((Math.Max(5.0, net), $"交出低分遗物【{lostName}({loseScore})】换新遗物(净+{net})"));
                }
                else
                {
                    negatives.Add((Math.Abs(net), $"需交出高分遗物【{lostName}({loseScore})】(净亏{net})"));
                }
            }

            // 1. Positive rewards (skip when explicit relic was already scored by RelicEvaluator to prevent double-counting, e.g. Pael's Tooth!)
            if (!evaluatedExplicitRelic)
            {
                if (full.Contains("移除") || lower.Contains("remove a card") || lower.Contains("remove "))
                {
                    double b = deckSize >= 15 ? 19.0 : 14.0;
                    score += b;
                    positives.Add((b, "删牌精简牌库(高保值)"));
                }

                if (full.Contains("升级") || lower.Contains("upgrade"))
                {
                    double b = full.Contains("所有") || lower.Contains("all ") ? 24.0 : (actIndex == 0 ? 16.0 : 13.0);
                    score += b;
                    positives.Add((b, "升级卡牌稳定提战力"));
                }

                if (full.Contains("遗物") || lower.Contains("relic"))
                {
                    double b = full.Contains("稀有") || lower.Contains("rare") ? 22.0 : 18.0;
                    score += b;
                    positives.Add((b, "获取遗物长期收益高"));
                }

                if (full.Contains("附魔") || lower.Contains("enchant"))
                {
                    string keyUpper = (opt.TextKey ?? string.Empty).ToUpperInvariant();
                    bool isSharpEnchant = keyUpper.Contains("READ_THE_BACK") || full.Contains("锋利") || lower.Contains("sharp");
                    bool isNimbleEnchant = keyUpper.Contains("READ_PASSAGE") || full.Contains("灵巧") || lower.Contains("nimble");
                    bool isSwiftEnchant = keyUpper.Contains("READ_ENTIRE_BOOK") || full.Contains("迅速") || lower.Contains("swift");

                    if (isSharpEnchant)
                    {
                        int multiHitAtks = safeDeck.Count(c =>
                            c.Category == CardCategory.Attack &&
                            (c.Hits >= 2 || c.Id.ToUpperInvariant() is "WHIRLWIND" or "SWORD_BOOMERANG" or "TWIN_STRIKE" or "PUMMEL" or "DISMANTLE" or "SPITE"));
                        int goodAtks = safeDeck.Count(c =>
                            c.Category == CardCategory.Attack &&
                            !c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase));
                        double b = multiHitAtks > 0
                            ? Math.Min(30.0, 21.0 + multiHitAtks * 4.5)
                            : (goodAtks >= 2 ? 15.0 : 9.0);
                        score += b;
                        positives.Add((b, multiHitAtks > 0
                            ? $"锋利2附魔攻击牌(牌组有{multiHitAtks}张多段攻击高倍受益)"
                            : $"锋利2附魔攻击牌(优质攻击{goodAtks}张)"));
                    }
                    else if (isSwiftEnchant)
                    {
                        int powerCount = safeDeck.Count(c => c.Category == CardCategory.Power);
                        int keyPowers = safeDeck.Count(c =>
                            c.Category == CardCategory.Power &&
                            c.Id.ToUpperInvariant() is "DEMON_FORM" or "FEEL_NO_PAIN" or "DARK_EMBRACE" or "BARRICADE" or "CRIMSON_MANTLE" or "CORRUPTION" or "PYRE" or "INFLAME" or "VICIOUS");
                        if (powerCount == 0)
                        {
                            score -= 15.0;
                            negatives.Add((15.0, "迅速2附魔需要能力牌，当前牌组0张能力牌"));
                        }
                        else
                        {
                            double b = keyPowers > 0 ? Math.Min(29.0, 19.0 + keyPowers * 4.0) : 16.0;
                            score += b;
                            positives.Add((b, keyPowers > 0
                                ? $"迅速2附魔能力牌(核心能力{keyPowers}张，打出多抽2)"
                                : $"迅速2附魔能力牌(能力{powerCount}张，打出多抽2)"));
                        }
                    }
                    else if (isNimbleEnchant)
                    {
                        int goodBlockSkills = safeDeck.Count(c =>
                            c.Category == CardCategory.Skill &&
                            !c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase) &&
                            c.EffectiveBlock > 0 && !c.CostsX && c.Cost <= 1);
                        double b = goodBlockSkills >= 2
                            ? Math.Min(23.0, 15.0 + goodBlockSkills * 2.5)
                            : (goodBlockSkills == 1 ? 14.0 : 8.0);
                        score += b;
                        positives.Add((b, $"灵巧2附魔技能牌(低费优质防牌{goodBlockSkills}张)"));
                    }
                    else
                    {
                        score += 15.0;
                        positives.Add((15.0, "卡牌附魔提升单卡上限"));
                    }
                }

                if (full.Contains("变化") || full.Contains("转化") || lower.Contains("transform"))
                {
                    score += 11.0;
                    positives.Add((11.0, "转化基础牌有高上限"));
                }

                if (full.Contains("复制") || lower.Contains("duplicate"))
                {
                    score += 13.0;
                    positives.Add((13.0, "复制核心卡放大体系"));
                }

                if (full.Contains("最大生命") && (full.Contains("获得") || full.Contains("提高") || lower.Contains("gain") || lower.Contains("max hp")))
                {
                    score += 10.0;
                    positives.Add((10.0, "提高最大生命上限"));
                }
            }

            Match healMatch = HealRegex().Match(full);
            Match healPctMatch = HealPctRegex().Match(full);
            if (healMatch.Success || healPctMatch.Success || full.Contains("回满") || lower.Contains("heal to full"))
            {
                double b = hpRatio < 0.50 ? 23.0 : (hpRatio < 0.75 ? 11.0 : 1.5);
                score += b;
                positives.Add((b, hpRatio < 0.55 ? "当前血线偏低，回血收益极高" : "血量健康，回血收益有限"));
            }

            if (!evaluatedExplicitRelic)
            {
                Match goldGain = GoldGainRegex().Match(full);
                if (goldGain.Success)
                {
                    int g = ParseFirstGroup(goldGain);
                    double b = Math.Min(18.0, g / 12.0);
                    score += b;
                    positives.Add((b, $"获得 {g} 金币"));
                }
            }

            // 2. Costs & Risks
            // 2a. Permanent MaxHP loss (far harsher than current HP loss — e.g. Tablet of Truth -3/-6/-12!)
            Match maxHpCost = MaxHpCostRegex().Match(full);
            string hpSearchText = full;
            if (maxHpCost.Success)
            {
                int maxHpLoss = ParseFirstGroup(maxHpCost);
                hpSearchText = full.Remove(maxHpCost.Index, maxHpCost.Length);
                if (maxHpLoss > 0)
                {
                    if (maxHpLoss >= playerMaxHp)
                    {
                        score -= 85.0;
                        highRisk = true;
                        negatives.Add((85.0, $"永久失去 {maxHpLoss} 最大生命致死！"));
                    }
                    else
                    {
                        double maxPct = playerMaxHp > 0 ? (double)maxHpLoss / playerMaxHp : 0.15;
                        double maxPen = maxPct * 145.0;
                        if (maxHpLoss >= 6) maxPen += 7.0;
                        if (maxHpLoss >= 8 || playerMaxHp - maxHpLoss < 70) maxPen += 12.0;
                        score -= maxPen;
                        if (maxHpLoss >= 6 || playerMaxHp - maxHpLoss < 70) highRisk = true;
                        negatives.Add((maxPen, $"永久失去 {maxHpLoss} 最大生命(极高长期代价)"));
                    }
                }
            }

            int explicitHpCost = 0;
            Match hpCost = HpCostRegex().Match(hpSearchText);
            Match hpPctCost = HpPctCostRegex().Match(hpSearchText);
            if (hpCost.Success)
            {
                explicitHpCost = ParseFirstGroup(hpCost);
            }
            else if (hpPctCost.Success && playerMaxHp > 0)
            {
                int pctVal = ParseFirstGroup(hpPctCost);
                explicitHpCost = (int)Math.Ceiling(playerMaxHp * (pctVal / 100.0));
            }

            if (explicitHpCost > 0)
            {
                int dmg = explicitHpCost;
                if (dmg >= playerHp)
                {
                    score -= 70.0;
                    highRisk = true;
                    negatives.Add((70.0, $"扣血 {dmg} 直接致死！"));
                }
                else
                {
                    double pct = playerMaxHp > 0 ? (double)dmg / playerMaxHp : 0.2;
                    double penalty = hpRatio < 0.45 ? pct * 90.0 : pct * 44.0;
                    score -= penalty;
                    if (hpRatio < 0.45 || pct >= 0.25) highRisk = true;
                    negatives.Add((penalty, $"付出 {dmg} 血代价"));
                }
            }

            if ((full.Contains("诅咒") || lower.Contains("curse")) &&
                !full.Contains("移除") && !lower.Contains("remove"))
            {
                bool hasExhaustSynergy = safeDeck.Any(c =>
                {
                    string cid = c.Id.ToUpperInvariant();
                    return cid is "FEEL_NO_PAIN" or "DARK_EMBRACE";
                });
                bool isEtherealCurse = full.Contains("笨拙") || lower.Contains("clumsy") ||
                                       full.Contains("进阶之灾") || lower.Contains("ascender");
                bool isSevereCurse = full.Contains("凡庸") || lower.Contains("normality") ||
                                     full.Contains("疼痛") || lower.Contains("pain") ||
                                     full.Contains("悔恨") || lower.Contains("regret");
                bool isHarmfulPermCurse = full.Contains("腐朽") || lower.Contains("decay") ||
                                          full.Contains("疑虑") || lower.Contains("doubt") ||
                                          full.Contains("执迷") || lower.Contains("enthralled") ||
                                          full.Contains("羞耻") || lower.Contains("shame") ||
                                          full.Contains("受伤") || lower.Contains("injury");

                double penalty;
                string curseMsg;
                if (isEtherealCurse)
                {
                    penalty = hasExhaustSynergy ? 2.0 : 8.0;
                    curseMsg = hasExhaustSynergy ? "虚无诅咒自动消耗(触发无痛/黑拥)" : "虚无诅咒会自动消耗(代价较小)";
                }
                else if (isSevereCurse)
                {
                    penalty = 36.0;
                    highRisk = true;
                    curseMsg = "塞入重度永久诅咒严重污染卡组";
                }
                else if (isHarmfulPermCurse)
                {
                    penalty = 32.0;
                    highRisk = true;
                    curseMsg = "塞入永久负面诅咒持续损血/污染抽牌";
                }
                else
                {
                    int existingCurses = safeDeck.Count(c => c.Category == CardCategory.Curse);
                    penalty = existingCurses >= 1 ? 28.0 : 24.0;
                    highRisk = true;
                    curseMsg = "塞入诅咒污染抽牌";
                }
                score -= penalty;
                negatives.Add((penalty, curseMsg));
            }

            // Shrine of the Warlord: MightyWeapon shuffles 2 Dazed into DrawPile every time it's played
            string optKeyUp = (opt.TextKey ?? string.Empty).ToUpperInvariant();
            bool isMightyWeaponOpt = optKeyUp.Contains("TAKE_WEAPON") || full.Contains("强力武器") || lower.Contains("mighty weapon");
            if (isMightyWeaponOpt)
            {
                bool hasDazedMitigation = safeDeck.Any(c => c.Id.ToUpperInvariant() is "FEEL_NO_PAIN" or "EVOLVE" or "DARK_EMBRACE");
                double dazedPen = hasDazedMitigation ? 9.0 : 16.0;
                score -= dazedPen;
                negatives.Add((dazedPen, "每次打出往抽牌堆塞2张晕眩严重污染循环"));
            }

            // Grave of the Forgotten: ACCEPT grants zero-cost ForgottenSoul relic without Decay curse
            if (optKeyUp.Contains("GRAVE_OF_THE_FORGOTTEN") && optKeyUp.Contains("ACCEPT") && !evaluatedExplicitRelic)
            {
                int exhaustCnt = safeDeck.Count(c => c.Dynamics.HasFlag(CardDynamics.Exhaust) || c.ExhaustsSelectedHandCards > 0 || c.ExhaustsAllOtherHandCards);
                double fsBonus = exhaustCnt >= 2 ? 10.0 : 4.0;
                score += fsBonus;
                positives.Add((fsBonus, "零诅咒代价获得【遗忘之魂】遗物"));
            }

            // TinkerTime Clairvoyant rider preview bonus
            if (!string.IsNullOrWhiteSpace(opt.ClairvoyantPreview))
            {
                string pv = opt.ClairvoyantPreview;
                double riderBonus = 0.0;
                if (pv.Contains("三段") || pv.Contains("Violence")) riderBonus += 10.0;
                if (pv.Contains("虚弱易伤") || pv.Contains("Sapping")) riderBonus += 8.0;
                if (pv.Contains("+2费") || pv.Contains("Energized")) riderBonus += 10.0;
                if (pv.Contains("抽3") || pv.Contains("Wisdom")) riderBonus += 9.0;
                if (pv.Contains("+2力敏") || pv.Contains("Expertise")) riderBonus += 9.0;
                if (pv.Contains("减1费") || pv.Contains("Curious")) riderBonus += 7.0;
                if (riderBonus > 0)
                {
                    score += riderBonus;
                    positives.Add((riderBonus, pv));
                }
            }

            Match goldCost = GoldCostRegex().Match(full);
            if (goldCost.Success)
            {
                int spent = ParseFirstGroup(goldCost);
                double penalty = Math.Min(12.0, spent / 20.0);
                score -= penalty;
                negatives.Add((penalty, $"花费 {spent} 金币"));
            }

            if (!string.IsNullOrWhiteSpace(opt.LostPotionId))
            {
                var lostTier = PotionValueEvaluator.ClassifyTier(
                    new PotionSnapshot(opt.LostPotionId!, opt.LostPotionTitle ?? opt.LostPotionId!, "", true, false));
                double potPen = lostTier switch
                {
                    PotionTier.S => 11.0,
                    PotionTier.A => 7.0,
                    PotionTier.B => 4.0,
                    _ => 2.0
                };
                score -= potPen;
                negatives.Add((potPen, $"交出【{opt.LostPotionTitle ?? opt.LostPotionId}】({lostTier}级药水)"));
            }

            if (full.Contains("离开") || full.Contains("无视") || lower.Contains("leave") || lower.Contains("ignore"))
            {
                positives.Add((1.0, "零风险直接离开"));
            }

            string riskTag = highRisk
                ? "高风险"
                : negatives.Count > 0
                    ? "有代价"
                    : "稳健";

            var reasonParts = new List<string>();
            if (positives.Count > 0)
            {
                reasonParts.Add(positives.OrderByDescending(x => x.W).First().Text);
            }
            if (negatives.Count > 0)
            {
                reasonParts.Add(negatives.OrderByDescending(x => x.W).First().Text);
            }

            string reason = reasonParts.Count > 0
                ? string.Join("，但", reasonParts)
                : "效果特殊，结合当前牌组按需选择";

            results.Add((opt, Math.Clamp(score, 5.0, 99.0), riskTag, reason));
        }

        List<EventOptionEvaluation> ranked = results
            .OrderByDescending(x => x.Score)
            .Select((x, idx) => new EventOptionEvaluation(
                Rank: idx + 1,
                OptionIndex: x.Opt.Index,
                Title: CardTextSemanticParser.StripFormatting(x.Opt.Title),
                Score: (int)Math.Round(x.Score),
                RiskTag: x.RiskTag,
                OneLineReason: x.Reason,
                ClairvoyantPreview: x.Opt.ClairvoyantPreview))
            .ToList();

        return new EventAnalysisSummary(
            EventTitle: CardTextSemanticParser.StripFormatting(eventTitle),
            PlayerHp: playerHp,
            PlayerMaxHp: playerMaxHp,
            Gold: gold,
            DeckSize: deckSize,
            RankedOptions: ranked);
    }

    public static bool IsBattlewornDummyEvent(string eventTitle, IReadOnlyList<EventOptionSnapshot>? options = null)
    {
        if (!string.IsNullOrWhiteSpace(eventTitle) &&
            (eventTitle.Contains("训练假人", StringComparison.Ordinal) ||
             eventTitle.Contains("Battleworn Dummy", StringComparison.OrdinalIgnoreCase) ||
             eventTitle.Contains("BATTLEWORN_DUMMY", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (options != null && options.Count >= 3)
        {
            bool has75 = options.Any(o => o.Description.Contains("75", StringComparison.Ordinal));
            bool has150 = options.Any(o => o.Description.Contains("150", StringComparison.Ordinal));
            bool has300 = options.Any(o => o.Description.Contains("300", StringComparison.Ordinal));
            if (has75 && has150 && has300) return true;
        }
        return false;
    }

    /// <summary>
    /// Estimates realistic 3-turn single-target burst damage against a non-attacking training dummy.
    /// Accounts for deck size dilution, energy budget, draw cards, vulnerable uptime, and strength/power scaling.
    /// </summary>
    public static int EstimateThreeTurnDummyDps(IReadOnlyList<CardSnapshot> deck, int actIndex)
    {
        if (deck.Count == 0) return 50;

        int drawCards = deck.Count(c => c.Roles.HasFlag(CardRoles.Draw) && c.DrawAmount > 0);
        int vulnCards = deck.Count(c => c.Roles.HasFlag(CardRoles.Vulnerable) && c.AppliesVulnerable > 0);
        int strGain = deck.Sum(c => Math.Max(0, c.GainsStrength) + Math.Max(0, c.PerTurnStrength) * 2);
        double estDraws = Math.Min(deck.Count, 15.0 + Math.Min(5.0, drawCards * 1.4));
        double drawFraction = deck.Count > 0 ? Math.Clamp(estDraws / deck.Count, 0.25, 1.0) : 1.0;
        double bonusEnergyFromCards = deck
            .Where(c => c.GainsEnergy > 0 && !c.RequiresExhaustThisTurnForEnergy)
            .Sum(c => Math.Max(0, c.GainsEnergy - Math.Max(0, c.Cost)) * drawFraction);
        double estEnergyPerTurn = 3.0 + (actIndex >= 1 ? 0.5 : 0.0) + Math.Min(3.0, bonusEnergyFromCards * 0.55);
        double totalEnergy = estEnergyPerTurn * 3.0;

        double totalRawAtkDmg = 0.0;
        double totalAtkCost = 0.0;
        double avgStrBonusPerHit = Math.Min(8.0, strGain * drawFraction * 0.65);

        foreach (CardSnapshot c in deck)
        {
            if (c.Category == CardCategory.Attack)
            {
                int hits = Math.Max(1, c.Hits);
                int cost = c.CostsX ? 2 : Math.Max(0, c.Cost);
                int dmg = c.BaseDamage > 0 ? c.BaseDamage : 6;
                totalRawAtkDmg += (dmg + avgStrBonusPerHit) * hits * (c.CostsX ? 1.5 : 1.0);
                totalAtkCost += Math.Max(0.25, cost);
            }
            else if (c.PerTurnDamage > 0)
            {
                totalRawAtkDmg += c.PerTurnDamage * 2.0;
            }
        }

        double dpe = totalAtkCost > 0.1 ? totalRawAtkDmg / totalAtkCost : 6.0;
        // Player doesn't need to block against Dummy (0 damage!) -> ~95% of 3-turn energy goes to offense
        double offensiveEnergy = Math.Min(totalEnergy * 0.95, totalAtkCost * Math.Max(1.0, estDraws / Math.Max(1.0, deck.Count)) * 1.15);
        double vulnMult = 1.0 + Math.Min(0.45, vulnCards * drawFraction * 0.35);
        double burstEst = offensiveEnergy * dpe * vulnMult;

        return (int)Math.Clamp(Math.Round(burstEst), 20, 999);
    }

    private static int ParseFirstGroup(Match m)
    {
        for (int i = 1; i < m.Groups.Count; i++)
        {
            if (m.Groups[i].Success && int.TryParse(m.Groups[i].Value, out int val))
            {
                return val;
            }
        }
        return 0;
    }
}
