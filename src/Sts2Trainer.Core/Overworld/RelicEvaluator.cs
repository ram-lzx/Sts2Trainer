using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core.Overworld;

/// <summary>
/// Context-aware Relic evaluator for Shop purchases, Boss/Ancient blessings, and Choose-A-Relic events.
/// Evaluates permanent value, deck-specific synergy requirements (e.g. Chemical X requires X-cost cards),
/// and downside risk (e.g. Velvet Choker in spam decks, Coffee Dripper at low HP/no sustain).
/// </summary>
public static class RelicEvaluator
{
    public static int ScoreRelic(
        string relicId,
        string title,
        string rawOrCleanDescription,
        IReadOnlyList<CardSnapshot> deck,
        int actIndex,
        int playerHp,
        int playerMaxHp,
        int postCombatHeal = 0,
        int currentMaxEnergy = 3,
        IReadOnlyList<string>? currentRelicIds = null,
        int floor = 0,
        int gold = 0,
        string? actBossId = null)
    {
        string id = (relicId ?? string.Empty).ToUpperInvariant();
        if (id.StartsWith("FAKE_", StringComparison.Ordinal))
        {
            return 0;
        }

        int Finalize(double baseScore)
        {
            OverworldValueModel? activeMl = OverworldValueModel.Active;
            if (activeMl != null)
            {
                var baseState = new OverworldFeatureState(actIndex, floor, playerHp, playerMaxHp, gold, currentMaxEnergy, deck, currentRelicIds, actBossId);
                int mlDelta = activeMl.ComputeRelicDeltaScore(baseState, id);
                if (mlDelta != 0)
                {
                    return (int)Math.Clamp(Math.Round(baseScore + mlDelta), 0, 100);
                }
            }
            return (int)Math.Clamp(Math.Round(baseScore), 0, 99);
        }

        string desc = CardTextSemanticParser.StripFormatting(rawOrCleanDescription);
        string lower = desc.ToLowerInvariant();
        double hpRatio = playerMaxHp > 0 ? (double)playerHp / playerMaxHp : 1.0;

        int xCostCards = deck.Count(c => c.CostsX);
        int zeroCostCards = deck.Count(c => !c.CostsX && c.Cost == 0 && c.Category is not (CardCategory.Status or CardCategory.Curse));
        int highCostCards = deck.Count(c => !c.CostsX && c.Cost >= 2);
        int basicCards = deck.Count(c =>
            c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
            c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase));
        int attacks = deck.Count(c => c.Category == CardCategory.Attack);
        int skills = deck.Count(c => c.Category == CardCategory.Skill);
        int exhaustCards = deck.Count(c => c.Dynamics.HasFlag(CardDynamics.Exhaust) || c.ExhaustsSelectedHandCards > 0 || c.ExhaustsAllOtherHandCards);
        int curses = deck.Count(c => c.Category == CardCategory.Curse);

        // 1. Strict anti-brick & trap synergy checks (never waste gold on a dead or suicidal relic!)
        if (id.Contains("BRIMSTONE") || (desc.Contains("所有敌人") && desc.Contains("也获得") && desc.Contains("力量")))
        {
            // Brimstone gives ALL ENEMIES +1 Strength EVERY TURN (fatal against multi-hit Bosses like Queen / Amalgam unless deck has hyper-burst)
            int multiHitBursts = deck.Count(c => c.CostsX || c.Hits >= 3 || c.ExhaustsAllOtherHandCards);
            return Finalize((multiHitBursts >= 2 && zeroCostCards >= 2) ? 76 : 32);
        }

        if (id.Contains("CHEMICAL_X") || desc.Contains("耗能为X") || lower.Contains("x-cost") || lower.Contains("cost x"))
        {
            if (xCostCards == 0) return Finalize(18);
            return Finalize(xCostCards >= 2 ? 93 : 84);
        }

        if (id.Contains("CHARONS_ASHES") || (desc.Contains("每当你消耗") && desc.Contains("伤害")))
        {
            return Finalize(exhaustCards >= 3 ? 89 : (exhaustCards >= 1 ? 77 : 58));
        }

        // Silent-specific relic context scoring
        int discardSources = deck.Count(c =>
            c.DiscardsSelectedHandCards > 0 || c.DiscardsAllHand || c.Roles.HasFlag(CardRoles.DiscardSynergy) ||
            c.Id.ToUpperInvariant() is "SURVIVOR" or "ACROBATICS" or "PREPARED" or "DAGGER_THROW" or "CALCULATED_GAMBLE" or "HIDDEN_DAGGERS" or "TOOLS_OF_THE_TRADE" or "STORM_OF_STEEL");
        int poisonSources = deck.Count(c =>
            c.AppliesPoison > 0 ||
            c.Id.ToUpperInvariant() is "DEADLY_POISON" or "BOUNCING_FLASK" or "NOXIOUS_FUMES" or "HAZE" or "OUTBREAK" or "SNAKEBITE" or "ENVENOM");
        int shivSources = deck.Count(c =>
            c.GeneratesShivs > 0 ||
            c.Id.ToUpperInvariant() is "BLADE_DANCE" or "CLOAK_AND_DAGGER" or "UP_MY_SLEEVE" or "HIDDEN_DAGGERS" or "BLADE_OF_INK" or "FAN_OF_KNIVES" or "STORM_OF_STEEL" or "LEADING_STRIKE" or "INFINITE_BLADES");

        if (id.Contains("TOUGH_BANDAGES"))
        {
            return Finalize(Math.Clamp(84 + discardSources * 2, 84, 94));
        }
        if (id.Contains("TINGSHA"))
        {
            return Finalize(Math.Clamp(78 + discardSources * 2, 78, 88));
        }
        if (id.Contains("SNECKO_SKULL"))
        {
            return Finalize(Math.Clamp(76 + poisonSources * 3, 76, 90));
        }
        if (id.Contains("TWISTED_FUNNEL"))
        {
            return Finalize(poisonSources >= 2 ? 88 : 82);
        }
        if (id.Contains("HELICAL_DART"))
        {
            return Finalize(Math.Clamp(76 + shivSources * 3, 76, 88));
        }
        if (id.Contains("NINJA_SCROLL"))
        {
            return Finalize(shivSources >= 1 ? 86 : 82);
        }

        if (id.Contains("DEAD_BRANCH"))
        {
            return Finalize(exhaustCards >= 2 ? 98 : 88);
        }

        if (id.Contains("SNECKO_EYE") || desc.Contains("混乱"))
        {
            if (zeroCostCards >= 4 && highCostCards <= 2) return Finalize(42);
            return Finalize(highCostCards >= 4 ? 93 : 78);
        }

        if (id.Contains("RUNIC_PYRAMID") || (desc.Contains("不再丢弃") && desc.Contains("手牌")))
        {
            return Finalize(95);
        }

        if (id.Contains("PANDORAS_BOX") || (desc.Contains("变化所有") && desc.Contains("打击")))
        {
            return Finalize(basicCards >= 6 ? 92 : (basicCards >= 4 ? 82 : 62));
        }

        if (id.Contains("ASTROLABE") || (desc.Contains("变化") && desc.Contains("3张") && desc.Contains("升级")))
        {
            return Finalize(basicCards >= 3 ? 88 : 74);
        }

        if (id.Contains("KALEIDOSCOPE") || title.Contains("万花筒"))
        {
            // High variance Ancient blessing: adds 2 off-class cards; can hit crazy cross-class payoffs (e.g. Dark Embrace in Shiv)
            // but risks diluting early Act 1 synergy with dead mechanics. Rate conservatively below reliable stats/relics.
            return Finalize(54);
        }

        // High-risk Vakuu / Ancient energy & draw relics with severe structural downsides
        if (id.Contains("WHISPERING_EARRING") || title.Contains("低语耳环"))
        {
            // Auto-plays up to 13 hand cards randomly on Turn 1 (targeting leftmost enemy, burning all T1 energy).
            bool lowSideEffectDeck = deck.Count > 0 && deck.Count <= 12 &&
                !deck.Any(c => c.SelfHpLoss > 0 || c.RandomAutoPlayTopDeckAndExhaust || c.ExhaustsAllOtherHandCards);
            return Finalize(lowSideEffectDeck ? 54 : 48);
        }

        if (id.Contains("FIDDLE") || title.Contains("提琴"))
        {
            // +2 draw at start of turn, BUT blocks ALL in-turn card draw (NoDraw).
            int drawCards = deck.Count(c => c.DrawAmount > 0 && c.Category != CardCategory.Power);
            return Finalize(drawCards <= 1 ? 82
                : drawCards == 2 ? 70
                : drawCards == 3 ? 58
                : Math.Max(36, 82 - drawCards * 9));
        }

        if (id.Contains("BLOOD_SOAKED_ROSE") || title.Contains("血染玫瑰"))
        {
            // +1 Energy per turn, BUT adds forced-first-play curse Enthralled.
            return Finalize(exhaustCards >= 2 ? 74 : 68);
        }

        // Ancient relics recalibrated against 212-run A10 blind holdout + sts2.dll mechanics
        if (id.Contains("BLESSED_ANTLER") || title.Contains("赐福鹿角"))
        {
            // +1 MaxEnergy per turn; BeforeHandDraw shuffles 3 Dazed into DrawPile on Turn 1.
            bool hasDazedEngine = deck.Any(c =>
            {
                string cid = c.Id.ToUpperInvariant();
                return cid is "FEEL_NO_PAIN" or "DARK_EMBRACE" or "EVOLVE" or "MEDKIT";
            });
            return Finalize(hasDazedEngine ? 76 : 64);
        }

        if (id.Contains("SPIKED_GAUNTLETS") || title.Contains("尖刺护手"))
        {
            // +1 MaxEnergy per turn; all Power cards cost +1 energy.
            int powerCount = deck.Count(c => c.Category == CardCategory.Power);
            return Finalize(powerCount == 0 ? 78
                : powerCount == 1 ? 72
                : powerCount == 2 ? 64
                : 52);
        }

        if (id.Contains("PUMPKIN_CANDLE") || title.Contains("南瓜蜡烛"))
        {
            // +1 MaxEnergy for 5 combats only (extinguishes unless rekindled at campfires, costing Smith/Rest).
            return Finalize(68);
        }

        if (id.Contains("PAELS_TOOTH") || title.Contains("佩尔之牙"))
        {
            // Removes 5 upgradable cards for 1..5 combats before returning them upgraded.
            return Finalize(72);
        }

        if (id.Contains("PAELS_BLOOD") || title.Contains("佩尔之血"))
        {
            // Permanent +1 card draw every turn.
            return Finalize(90);
        }

        if (id.Contains("PAELS_CLAW") || title.Contains("佩尔之爪"))
        {
            // Goopy enchantment across eligible deck cards.
            return Finalize(82);
        }

        if (id.Contains("CLAWS") || title.Contains("利爪"))
        {
            // Transforms up to 6 chosen cards into Maul.
            return Finalize(basicCards >= 3 ? 88 : 80);
        }

        if (id.Contains("LOOMING_FRUIT") || title.Contains("逼近之果"))
        {
            // Permanent +31 MaxHP.
            return Finalize(playerMaxHp <= 85 ? 90 : 87);
        }

        if (id.Contains("YUMMY_COOKIE") || title.Contains("美味曲奇"))
        {
            // Immediately upgrades 4 chosen cards.
            return Finalize(87);
        }

        if (id.Contains("BIIIG_HUG") || title.Contains("大大拥抱"))
        {
            // Immediately removes 4 chosen cards (adds 1 Soot per shuffle).
            return Finalize((basicCards + curses) >= 3 ? 84 : 76);
        }

        if (id.Contains("SIGNET_RING") || title.Contains("印章戒指"))
        {
            // +888 Gold; less impactful in Act 3 than permanent +1 MaxEnergy
            return Finalize(actIndex >= 2 ? 80 : 86);
        }

        if (id.Contains("SEAL_OF_GOLD") || title.Contains("黄金印"))
        {
            // +1 Energy per turn while Gold >= 3 (costs 3 Gold/turn; needs shop reserve floor)
            return Finalize(84);
        }

        if (id.Contains("PAELS_FLESH") || title.Contains("佩尔之肉"))
        {
            // No extra energy on Turns 1-2; +1 Energy only from Turn 3 onward.
            return Finalize(74);
        }

        if (id.Contains("FORGOTTEN_SOUL") || title.Contains("遗忘之魂"))
        {
            // Deals 1 damage to a random enemy on every Exhaust (zero downside).
            return Finalize(exhaustCards >= 2 ? 80 : 70);
        }

        if (id.Contains("MIGHTY_WINGS") || title.Contains("强悍之翼"))
        {
            // Permanent +2 Strength whenever an attack deals >= 30 damage.
            bool hasBigHitSynergy = deck.Any(c =>
                c.Category == CardCategory.Attack &&
                (c.BaseDamage * Math.Max(1, c.Hits) >= 18 || c.CostsX || c.Id.ToUpperInvariant() is "BLUDGEON" or "FIEND_FIRE" or "BODY_SLAM" or "UPPERCUT"));
            return Finalize(hasBigHitSynergy ? 86 : 78);
        }

        double score = 72.0;

        // 2. Per-turn Energy Boss/Ancient Relics (+1 [E] every turn)
        bool grantsPerTurnEnergy =
            (rawOrCleanDescription != null && (rawOrCleanDescription.Contains("energy_icon") || rawOrCleanDescription.Contains("[E]")) &&
             (desc.Contains("回合开始") || desc.Contains("每个回合") || desc.Contains("每回合") || lower.Contains("start of each turn") || lower.Contains("each turn"))) ||
            (desc.Contains("回合开始") && desc.Contains("获得") && desc.Contains("能量"));

        if (grantsPerTurnEnergy)
        {
            score = currentMaxEnergy <= 3 ? 93.0 : 86.0;

            // Price specific Boss/Ancient downsides honestly
            if (id.Contains("BUSTED_CROWN") || desc.Contains("卡牌奖励") && (desc.Contains("少") || desc.Contains("减少")))
            {
                score -= actIndex == 0 ? 28.0 : 12.0; // Terrible end of Act 1 before deck is built
            }
            if (id.Contains("VELVET_CHOKER") || (desc.Contains("不能打出超过") && desc.Contains("6")))
            {
                if (zeroCostCards >= 3) score -= 32.0;
                else score -= 8.0;
            }
            if (id.Contains("COFFEE_DRIPPER") || desc.Contains("无法在休息处休息") || lower.Contains("cannot rest"))
            {
                if (hpRatio < 0.50 && postCombatHeal < 6) score -= 28.0;
                else if (postCombatHeal >= 6) score -= 4.0;
                else score -= 12.0;
            }
            if (id.Contains("FUSION_HAMMER") || desc.Contains("无法在休息处锻造") || lower.Contains("cannot smith"))
            {
                score -= actIndex == 0 ? 14.0 : 6.0;
            }
            if (id.Contains("SOZU") || desc.Contains("无法获得药水") || lower.Contains("no longer obtain potions"))
            {
                score -= 11.0;
            }
            if (id.Contains("ECTOPLASM") || desc.Contains("无法获得金币") || lower.Contains("no longer gain gold"))
            {
                score -= 14.0;
            }
            if (id.Contains("PHILOSOPHERS_STONE") || (desc.Contains("所有敌人") && desc.Contains("力量")))
            {
                score -= 7.0;
            }
            if (id.Contains("CURSED_KEY") || (desc.Contains("宝箱") && desc.Contains("诅咒")))
            {
                score -= 6.0;
            }
            if (id.Contains("RUNIC_DOME") || desc.Contains("无法看到敌人的意图"))
            {
                score -= 35.0; // Extremely bad for exact-intent solver!
            }
        }
        else
        {
            // 3. High-impact Combat / Scaling / Sustain / Draw Relics
            if (id.Contains("PRESERVED_INSECT") || id.Contains("BAG_OF_PREPARATION") || id.Contains("GAMBLING_CHIP") ||
                id.Contains("ANCHOR") || id.Contains("HORN_CLEAT") || id.Contains("CAPTAINS_WHEEL") ||
                id.Contains("PAPER_PHROG") || id.Contains("PAPER_KRANE") || id.Contains("TOXIC_EGG") ||
                id.Contains("MOLTEN_EGG") || id.Contains("FROZEN_EGG") || id.Contains("INCENSE_BURNER") ||
                id.Contains("FOSSILIZED_HELIX") || id.Contains("TORII") || id.Contains("TUNGSTEN_ROD") ||
                id.Contains("MEAT_ON_THE_BONE") || id.Contains("ICE_CREAM") || id.Contains("POCKETWATCH") ||
                id.Contains("MUMMIFIED_HAND"))
            {
                score = 90.0;
            }
            else if (id.Contains("SHURIKEN") || id.Contains("KUNAI") || id.Contains("ORNAMENTAL_FAN"))
            {
                score = attacks >= 5 ? 88.0 : 75.0;
            }
            else if (id.Contains("LETTER_OPENER"))
            {
                score = skills >= 5 ? 83.0 : 68.0;
            }
            else if (id.Contains("ORICHALCUM") || id.Contains("THREAD_AND_NEEDLE") || id.Contains("ODDLY_SMOOTH_STONE") ||
                     id.Contains("VAJRA") || id.Contains("LANTERN") || id.Contains("HAPPY_FLOWER") ||
                     id.Contains("PEN_NIB") || id.Contains("NUNCHAKU") || id.Contains("RED_MASK") ||
                     id.Contains("BAG_OF_MARBLES") || id.Contains("BLOOD_VIAL") || id.Contains("ETERNAL_FEATHER") ||
                     id.Contains("ROYAL_PILLOW") || id.Contains("PANTAGRAPH") || id.Contains("WUPPY"))
            {
                score = 84.0;
            }
            else
            {
                // Semantic fallback on relic description
                if (desc.Contains("抽") && desc.Contains("牌")) score += 8.0;
                if (desc.Contains("格挡") || desc.Contains("覆甲") || desc.Contains("缓冲") || desc.Contains("无实体")) score += 7.0;
                if (desc.Contains("力量") || desc.Contains("敏捷") || desc.Contains("易伤") || desc.Contains("虚弱")) score += 7.0;
                if (desc.Contains("回复") || desc.Contains("恢复") || desc.Contains("最大生命"))
                {
                    score += hpRatio < 0.60 ? 9.0 : 4.0;
                }
                if (desc.Contains("升级")) score += 7.0;
                if (desc.Contains("移除") || (desc.Contains("变化") && basicCards >= 3)) score += 8.0;
                if (desc.Contains("诅咒") && !desc.Contains("移除") && !desc.Contains("免疫"))
                {
                    score -= curses > 0 ? 18.0 : 14.0;
                }
            }
        }

        return Finalize(score);
    }
}
