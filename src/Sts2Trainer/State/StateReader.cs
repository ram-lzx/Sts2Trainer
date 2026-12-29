using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;

namespace Sts2Trainer.State;

public static class StateReader
{
    private static Dictionary<Type, PowerType>? _powerTypeLookup;

    private static PowerType ResolvePowerType(Type powerModelType)
    {
        if (_powerTypeLookup == null)
        {
            var dict = new Dictionary<Type, PowerType>();
            try
            {
                foreach (PowerModel power in ModelDb.AllPowers)
                {
                    dict[power.GetType()] = power.Type;
                }
            }
            catch
            {
                // Keep empty map fallback
            }

            _powerTypeLookup = dict;
        }

        return _powerTypeLookup.TryGetValue(powerModelType, out PowerType pt) ? pt : PowerType.None;
    }

    public static CardCategory MapCategory(CardType type) => type switch
    {
        CardType.Attack => CardCategory.Attack,
        CardType.Skill => CardCategory.Skill,
        CardType.Power => CardCategory.Power,
        CardType.Status => CardCategory.Status,
        CardType.Curse => CardCategory.Curse,
        _ => CardCategory.Other
    };

    public static CardSnapshot ToCardSnapshot(CardModel card, CombatState? combatState = null, Player? player = null, bool inHand = false, bool computeUpgradeDelta = false, bool computeCombatStats = false)
    {
        int cost = 0;
        int baseCost = -1;
        bool costsX = false;
        try
        {
            costsX = card.EnergyCost.CostsX;
            cost = costsX ? -1 : card.EnergyCost.GetWithModifiers(CostModifiers.All);
            baseCost = costsX ? -1 : card.EnergyCost.GetWithModifiers(CostModifiers.Local);
        }
        catch
        {
            cost = card.EnergyCost.Canonical;
            baseCost = cost;
        }

        int starCost = 0;
        try
        {
            starCost = Math.Max(0, card.GetStarCostWithModifiers());
        }
        catch
        {
            starCost = Math.Max(0, card.CanonicalStarCost);
        }

        string title;
        try
        {
            title = string.IsNullOrWhiteSpace(card.Title) ? card.Id.Entry : card.Title;
        }
        catch
        {
            title = card.Id.Entry;
        }

        string rawDesc = string.Empty;
        try
        {
            rawDesc = card.GetDescriptionForPile(inHand ? PileType.Hand : PileType.None);
        }
        catch
        {
            try { rawDesc = card.Description.GetFormattedText(); } catch { rawDesc = string.Empty; }
        }

        string cleanDesc = CardTextSemanticParser.StripFormatting(rawDesc);
        ParsedTextSemantics textSem = CardTextSemanticParser.Parse(rawDesc);

        CardRoles roles = textSem.ExtraRoles;
        CardDynamics dynamics = ExtractDynamics(card) | textSem.ExtraDynamics;
        int drawAmount = textSem.EstimatedDraw;
        int baseDamage = 0;
        int hits = 1;
        int baseBlock = 0;
        int appliesVuln = textSem.EstimatedVulnerable;
        int appliesWeak = textSem.EstimatedWeak;
        int appliesStrDown = textSem.EstimatedStrengthDown;
        int appliesPoison = 0;
        int appliesDoom = 0;
        int gainsStr = 0;
        int gainsDex = 0;
        int gainsPlating = textSem.EstimatedPlating;
        int gainsIntangible = textSem.EstimatedIntangible;
        int gainsBuffer = textSem.EstimatedBuffer;
        int perTurnBlock = textSem.PerTurnBlock;
        int perTurnSelfHpLoss = textSem.PerTurnSelfHpLoss;
        bool isStartOfTurnPeriodic = textSem.IsStartOfTurnPeriodic;
        int gainsEnergy = 0;
        int gainsStars = 0;
        int selfHpLoss = 0;

        if (card.Type == CardType.Power)
        {
            roles |= CardRoles.BuffScaling;
        }

        try
        {
            if (card.IsSlyThisTurn || card.Keywords.Contains(CardKeyword.Sly))
            {
                roles |= CardRoles.Sly | CardRoles.DiscardSynergy;
            }
        }
        catch { }

        bool isShivCard = false;
        try { isShivCard = card.Tags.Contains(CardTag.Shiv); } catch { }

        bool isAllEnemies = card.TargetType == TargetType.AllEnemies || textSem.IsAoE;
        bool requiresEnemyTarget = card.TargetType == TargetType.AnyEnemy;
        string cardIdUpper = card.Id.Entry.ToUpperInvariant();
        string rarityStr = "Common";
        try { rarityStr = card.Rarity.ToString(); } catch { }

        int enemyStrengthGain = 0;
        int calcBaseFallback = 0;
        int calcExtraFallback = 0;
        int generatesShivs = 0;
        int energyNextTurnAmount = 0;
        bool isShivGenerator = cardIdUpper is "BLADE_DANCE" or "CLOAK_AND_DAGGER" or "INFINITE_BLADES" or
                                              "UP_MY_SLEEVE" or "LEADING_STRIKE" or "BLADE_OF_INK" or "FAN_OF_KNIVES" ||
                               cleanDesc.Contains("小刀") ||
                               cleanDesc.Contains("Shiv", StringComparison.OrdinalIgnoreCase);

        try
        {
            Creature? sampleEnemy = combatState?.HittableEnemies.FirstOrDefault(e => e.IsAlive)
                                    ?? combatState?.Enemies.FirstOrDefault(e => e.IsAlive);

            foreach (DynamicVar dv in card.DynamicVars.Values)
            {
                int val = (int)Math.Floor(dv.BaseValue);
                switch (dv)
                {
                    case CalculationBaseVar:
                        calcBaseFallback = Math.Max(calcBaseFallback, val);
                        break;

                    case ExtraDamageVar:
                    case CalculationExtraVar:
                        calcExtraFallback = Math.Max(calcExtraFallback, val);
                        break;

                    case CalculatedDamageVar calcDmg:
                        roles |= CardRoles.FrontloadDamage;
                        if (isAllEnemies) roles |= CardRoles.AoE;
                        if (combatState != null && player != null)
                        {
                            try
                            {
                                int liveCalc = (int)Math.Floor(calcDmg.Calculate(sampleEnemy));
                                baseDamage = Math.Max(baseDamage, liveCalc);
                            }
                            catch { baseDamage = Math.Max(baseDamage, val); }
                        }
                        else
                        {
                            baseDamage = Math.Max(baseDamage, val);
                        }
                        break;

                    case DamageVar:
                    case OstyDamageVar:
                        roles |= CardRoles.FrontloadDamage;
                        if (isAllEnemies) roles |= CardRoles.AoE;
                        baseDamage = Math.Max(baseDamage, val);
                        break;

                    case CalculatedHitCountVar calcHits:
                        if (combatState != null && player != null)
                        {
                            try
                            {
                                int liveHits = (int)Math.Floor(calcHits.Calculate(sampleEnemy));
                                if (liveHits > 1) hits = Math.Max(hits, liveHits);
                            }
                            catch { }
                        }
                        else if (cardIdUpper == "FIEND_FIRE")
                        {
                            hits = Math.Max(hits, 4); // Realistic average hand size (5 cards - Fiend Fire = 4 hits)
                        }
                        break;

                    case HitCountVar:
                    case RepeatVar:
                        if (val > 1) hits = Math.Max(hits, val);
                        break;

                    case CalculatedBlockVar calcBlk:
                        roles |= CardRoles.Block;
                        if (combatState != null && player != null)
                        {
                            try
                            {
                                int liveBlk = (int)Math.Floor(calcBlk.Calculate(player.Creature));
                                baseBlock = Math.Max(baseBlock, liveBlk);
                            }
                            catch { baseBlock = Math.Max(baseBlock, val); }
                        }
                        else
                        {
                            baseBlock = Math.Max(baseBlock, val);
                        }
                        break;

                    case BlockVar:
                        roles |= CardRoles.Block;
                        baseBlock = Math.Max(baseBlock, val);
                        break;

                    case CardsVar:
                        // CardsVar on Powers (e.g. VICIOUS), condition counters (PACTS_END), or Shiv generators (BLADE_DANCE) is NOT draw!
                        if (val > 0 && card.Type != CardType.Power)
                        {
                            if (isShivGenerator)
                            {
                                generatesShivs = Math.Max(generatesShivs, val);
                                roles |= CardRoles.FrontloadDamage;
                            }
                            else if (cardIdUpper != "PACTS_END" &&
                                     !cleanDesc.Contains("加入手牌") &&
                                     !cleanDesc.Contains("into your hand", StringComparison.OrdinalIgnoreCase) &&
                                     (cleanDesc.Contains("抽") || cleanDesc.Contains("draw", StringComparison.OrdinalIgnoreCase)))
                            {
                                roles |= CardRoles.Draw;
                                drawAmount = Math.Max(drawAmount, val);
                            }
                        }
                        break;

                    case EnergyVar:
                        if (val > 0)
                        {
                            // Exclude non-immediate / conditional / threshold EnergyVars:
                            // EXPECT_A_FIGHT (cost reduction), DRUM_OF_BATTLE (on exhaust), PYRE (per-turn Power),
                            // KI_REST (conditional on Melody), RIGHT_HAND_HAND (threshold "耗能>=2").
                            bool isNextTurnEnergy =
                                cardIdUpper == "SIDESTEP" ||
                                cleanDesc.Contains("下回合") ||
                                cleanDesc.Contains("next turn", StringComparison.OrdinalIgnoreCase);
                            if (isNextTurnEnergy)
                            {
                                roles |= CardRoles.EnergyOrStars;
                                energyNextTurnAmount = Math.Max(energyNextTurnAmount, val);
                                break;
                            }
                            bool energyIsGain =
                                (cleanDesc.Contains("获得") && (rawDesc.Contains("energy_icon", StringComparison.OrdinalIgnoreCase) || cleanDesc.Contains("能量") || cleanDesc.Contains("[E]"))) ||
                                (cleanDesc.Contains("gain", StringComparison.OrdinalIgnoreCase) && (cleanDesc.Contains("energy", StringComparison.OrdinalIgnoreCase) || cleanDesc.Contains("[e]", StringComparison.OrdinalIgnoreCase)));
                            bool isThresholdOrConditional =
                                cardIdUpper is "EXPECT_A_FIGHT" or "DRUM_OF_BATTLE" or "PYRE" or "KI_REST" or "RIGHT_HAND_HAND" ||
                                cleanDesc.Contains("消耗时") || cleanDesc.Contains("被消耗时") ||
                                cleanDesc.Contains("耗能为") || cleanDesc.Contains("成本为");
                            if (!isThresholdOrConditional && energyIsGain)
                            {
                                roles |= CardRoles.EnergyOrStars;
                                gainsEnergy = Math.Max(gainsEnergy, val);
                            }
                        }
                        break;

                    case StarsVar:
                        if (val > 0)
                        {
                            roles |= CardRoles.EnergyOrStars;
                            gainsStars = Math.Max(gainsStars, val);
                        }
                        break;

                    case ForgeVar:
                        roles |= CardRoles.ForgeOrStarsPayoff | CardRoles.BuffScaling;
                        break;

                    case SummonVar:
                        roles |= CardRoles.OstyOrSummon | CardRoles.BuffScaling;
                        break;

                    case HealVar:
                        roles |= CardRoles.Sustain;
                        break;

                    case HpLossVar:
                        if (val > 0) selfHpLoss = Math.Max(selfHpLoss, val);
                        break;

                    case PowerVar<VulnerablePower>:
                        roles |= CardRoles.Vulnerable;
                        appliesVuln = Math.Max(appliesVuln, val);
                        break;

                    case PowerVar<WeakPower>:
                        roles |= CardRoles.Weak;
                        appliesWeak = Math.Max(appliesWeak, val);
                        break;

                    case PowerVar<PoisonPower>:
                        roles |= CardRoles.OtherDebuff;
                        appliesPoison = Math.Max(appliesPoison, val);
                        break;

                    case PowerVar<DoomPower>:
                        roles |= CardRoles.OtherDebuff;
                        appliesDoom = Math.Max(appliesDoom, val);
                        break;

                    case PowerVar<StrengthPower>:
                        // Fix polarity: cards like FIGHT_ME & SETUP_STRIKE target AnyEnemy for attack damage
                        // while granting positive Strength to SELF! Only treat as StrengthDown when val < 0 or
                        // text explicitly states the enemy loses Strength without self-gain.
                        if (val < 0 || (card.TargetType is TargetType.AnyEnemy or TargetType.AllEnemies &&
                                        textSem.EstimatedStrengthDown > 0 && !cleanDesc.Contains("获得")))
                        {
                            roles |= CardRoles.StrengthDown;
                            appliesStrDown = Math.Max(appliesStrDown, Math.Abs(val));
                        }
                        else if (val > 0 && cardIdUpper != "RUPTURE")
                        {
                            roles |= CardRoles.BuffScaling;
                            gainsStr = Math.Max(gainsStr, val);
                        }
                        break;

                    case PowerVar<DexterityPower>:
                        if (val > 0)
                        {
                            roles |= CardRoles.BuffScaling;
                            gainsDex = Math.Max(gainsDex, val);
                        }
                        break;

                    case PowerVar<PlatingPower>:
                        if (val > 0)
                        {
                            roles |= CardRoles.Block | CardRoles.BuffScaling;
                            gainsPlating = Math.Max(gainsPlating, val);
                        }
                        break;

                    case PowerVar<IntangiblePower>:
                        if (val > 0)
                        {
                            roles |= CardRoles.Block | CardRoles.BuffScaling;
                            gainsIntangible = Math.Max(gainsIntangible, val);
                        }
                        break;

                    case PowerVar<BufferPower>:
                        if (val > 0)
                        {
                            roles |= CardRoles.Block | CardRoles.BuffScaling;
                            gainsBuffer = Math.Max(gainsBuffer, val);
                        }
                        break;

                    case PowerVar<CrimsonMantlePower>:
                        roles |= CardRoles.Block | CardRoles.BuffScaling;
                        perTurnBlock = Math.Max(perTurnBlock, val > 0 ? val : (card.IsUpgraded ? 10 : 7));
                        perTurnSelfHpLoss = Math.Max(perTurnSelfHpLoss, 1);
                        isStartOfTurnPeriodic = true;
                        break;

                    default:
                        if (string.Equals(dv.Name, "EnemyStrength", StringComparison.OrdinalIgnoreCase) && val > 0)
                        {
                            enemyStrengthGain = Math.Max(enemyStrengthGain, val);
                        }
                        else if (string.Equals(dv.Name, "StrengthLoss", StringComparison.OrdinalIgnoreCase) && val > 0)
                        {
                            roles |= CardRoles.StrengthDown;
                            appliesStrDown = Math.Max(appliesStrDown, val);
                        }
                        else if (cardIdUpper == "UPPERCUT" && string.Equals(dv.Name, "Power", StringComparison.OrdinalIgnoreCase) && val > 0)
                        {
                            roles |= CardRoles.Vulnerable | CardRoles.Weak;
                            appliesVuln = Math.Max(appliesVuln, val);
                            appliesWeak = Math.Max(appliesWeak, val);
                        }
                        else
                        {
                            Type dvType = dv.GetType();
                            if (dvType.IsGenericType && dvType.GetGenericTypeDefinition() == typeof(PowerVar<>))
                            {
                                Type powerTypeArg = dvType.GetGenericArguments()[0];
                                PowerType pType = ResolvePowerType(powerTypeArg);
                                if (pType == PowerType.Debuff) roles |= CardRoles.OtherDebuff;
                                else if (pType == PowerType.Buff) roles |= CardRoles.BuffScaling;
                            }
                        }
                        break;
                }
            }
        }
        catch { }

        // Out-of-combat base damage estimation for CalculatedDamageVar cards (Draft / Shop)
        if (combatState == null && baseDamage == 0 && calcBaseFallback > 0)
        {
            baseDamage = calcBaseFallback + (cardIdUpper == "PERFECTED_STRIKE" ? calcExtraFallback * 5 : calcExtraFallback);
        }

        // Silent card exact mechanic extraction (verified via ilspycmd against sts2.dll)
        bool generatesUpgradedShivs = false;
        bool generatesInkyShivs = false;
        int discardsSelectedHandCards = 0;
        bool discardsAllHand = false;
        bool discardsAllHandAndDrawsSame = false;
        bool discardsAllHandForShivs = false;
        bool requiresTargetPoisoned = false;
        bool triggersPoisonImmediately = false;
        bool blockEqualsTotalEnemyPoison = false;
        int conditionalSkillDrawBlock = 0;
        bool setsHandFreeThisTurn = false;
        int grantsFreeSkill = 0;
        int appliesShadowmeld = 0;
        int appliesBurstStacks = 0;
        bool costReducedPerSkillPlayed = false;
        bool hitsEqualAttacksPlayedThisTurn = false;
        bool hitsEqualHandSkills = false;
        int damageDecreasesPerHandCard = 0;
        bool stripsBlockAndArtifact = false;
        bool isTempDexterity = false;
        int appliesStrangle = 0;
        bool repeatsOnKill = false;
        bool isGrandFinale = false;
        int blockNextTurnAmount = 0;
        int drawNextTurnAmount = 0;
        bool grantsDoubleDamageNextTurn = false;
        bool grantsRetainHand = false;
        bool grantsWellLaidPlans = false;
        int appliesAccelerant = 0;
        int appliesAccuracy = 0;
        int appliesPhantomBlades = 0;
        bool grantsFanOfKnives = false;
        int appliesEnvenom = 0;
        int appliesCorrosiveWave = 0;
        int appliesTrackingPercent = 0;
        int appliesSpeedster = 0;
        int appliesSerpentForm = 0;
        int exhaustPileShivsCount = 0;

        static int ReadNamedVar(CardModel cm, string key, int fallback)
        {
            try
            {
                int v = cm.DynamicVars[key].IntValue;
                return v > 0 ? v : fallback;
            }
            catch { return fallback; }
        }

        switch (cardIdUpper)
        {
            case "FAN_OF_KNIVES":
                grantsFanOfKnives = true;
                generatesShivs = ReadNamedVar(card, "Shivs", card.IsUpgraded ? 5 : 4);
                roles |= CardRoles.FrontloadDamage | CardRoles.AoE;
                break;
            case "HIDDEN_DAGGERS":
                discardsSelectedHandCards = ReadNamedVar(card, "Cards", 2);
                generatesShivs = ReadNamedVar(card, "Shivs", 2);
                generatesUpgradedShivs = card.IsUpgraded;
                drawAmount = 0;
                roles &= ~CardRoles.Draw;
                roles |= CardRoles.DiscardSynergy | CardRoles.FrontloadDamage;
                break;
            case "BLADE_OF_INK":
                generatesShivs = ReadNamedVar(card, "Cards", card.IsUpgraded ? 3 : 2);
                generatesInkyShivs = true;
                roles |= CardRoles.FrontloadDamage | CardRoles.Weak;
                break;
            case "UP_MY_SLEEVE":
                generatesShivs = Math.Max(generatesShivs, ReadNamedVar(card, "Cards", card.IsUpgraded ? 4 : 3));
                roles |= CardRoles.FrontloadDamage;
                break;
            case "LEADING_STRIKE":
                generatesShivs = Math.Max(generatesShivs, ReadNamedVar(card, "Shivs", 2));
                roles |= CardRoles.FrontloadDamage;
                break;
            case "STORM_OF_STEEL":
                discardsAllHand = true;
                discardsAllHandForShivs = true;
                generatesUpgradedShivs = card.IsUpgraded;
                roles |= CardRoles.DiscardSynergy | CardRoles.FrontloadDamage;
                break;
            case "KNIFE_TRAP":
                try
                {
                    exhaustPileShivsCount = player?.PlayerCombatState?.ExhaustPile.Cards.Count(c => c.Tags.Contains(CardTag.Shiv)) ?? 0;
                }
                catch { exhaustPileShivsCount = 0; }
                roles |= CardRoles.FrontloadDamage;
                break;
            case "SURVIVOR":
                discardsSelectedHandCards = 1;
                roles |= CardRoles.DiscardSynergy;
                break;
            case "ACROBATICS":
                discardsSelectedHandCards = 1;
                roles |= CardRoles.DiscardSynergy;
                break;
            case "DAGGER_THROW":
                discardsSelectedHandCards = 1;
                drawAmount = Math.Max(drawAmount, 1);
                roles |= CardRoles.Draw | CardRoles.DiscardSynergy;
                break;
            case "PREPARED":
                discardsSelectedHandCards = Math.Max(1, drawAmount > 0 ? drawAmount : (card.IsUpgraded ? 2 : 1));
                roles |= CardRoles.DiscardSynergy;
                break;
            case "CALCULATED_GAMBLE":
                discardsAllHand = true;
                discardsAllHandAndDrawsSame = true;
                roles |= CardRoles.DiscardSynergy | CardRoles.Draw;
                break;
            case "SHADOW_STEP":
                discardsAllHand = true;
                grantsDoubleDamageNextTurn = true;
                drawAmount = 0;
                roles &= ~CardRoles.Draw;
                roles |= CardRoles.DiscardSynergy | CardRoles.BuffScaling;
                break;
            case "MALAISE":
                appliesStrDown = 1;
                appliesWeak = 1;
                roles |= CardRoles.StrengthDown | CardRoles.Weak;
                break;
            case "EXPOSE":
                stripsBlockAndArtifact = true;
                appliesVuln = Math.Max(appliesVuln, ReadNamedVar(card, "Power", card.IsUpgraded ? 3 : 2));
                roles |= CardRoles.Vulnerable;
                break;
            case "ESCAPE_PLAN":
                drawAmount = Math.Max(drawAmount, 1);
                roles |= CardRoles.Draw;
                break;
            case "BUBBLE_BUBBLE":
                requiresTargetPoisoned = true;
                break;
            case "OUTBREAK":
                triggersPoisonImmediately = true;
                break;
            case "MIRAGE":
                blockEqualsTotalEnemyPoison = true;
                break;
            case "BULLET_TIME":
                setsHandFreeThisTurn = true;
                roles |= CardRoles.EnergyOrStars;
                break;
            case "POUNCE":
                grantsFreeSkill = 1;
                roles |= CardRoles.EnergyOrStars;
                break;
            case "SHADOWMELD":
                appliesShadowmeld = ReadNamedVar(card, "Power", 1);
                roles |= CardRoles.Block | CardRoles.BuffScaling;
                break;
            case "BURST":
                appliesBurstStacks = ReadNamedVar(card, "Skills", card.IsUpgraded ? 2 : 1);
                roles |= CardRoles.BuffScaling;
                break;
            case "PINPOINT":
                costReducedPerSkillPlayed = true;
                break;
            case "FINISHER":
                hitsEqualAttacksPlayedThisTurn = true;
                break;
            case "FLECHETTES":
                hitsEqualHandSkills = true;
                break;
            case "PRECISE_CUT":
                baseDamage = calcBaseFallback > 0 ? calcBaseFallback : (card.IsUpgraded ? 16 : 13);
                damageDecreasesPerHandCard = calcExtraFallback > 0 ? calcExtraFallback : 2;
                break;
            case "ANTICIPATE":
                isTempDexterity = true;
                break;
            case "STRANGLE":
                appliesStrangle = ReadNamedVar(card, "StranglePower", card.IsUpgraded ? 3 : 2);
                roles |= CardRoles.OtherDebuff;
                break;
            case "ECHOING_SLASH":
                repeatsOnKill = true;
                break;
            case "GRAND_FINALE":
                isGrandFinale = true;
                break;
            case "PREDATOR":
                drawNextTurnAmount = 2;
                roles |= CardRoles.Draw;
                break;
            case "EXPERTISE":
                grantsRetainHand = true;
                roles |= CardRoles.BuffScaling;
                break;
            case "WELL_LAID_PLANS":
                grantsWellLaidPlans = true;
                roles |= CardRoles.BuffScaling;
                break;
            case "ACCELERANT":
                appliesAccelerant = ReadNamedVar(card, "Accelerant", card.IsUpgraded ? 2 : 1);
                break;
            case "ACCURACY":
                appliesAccuracy = ReadNamedVar(card, "AccuracyPower", card.IsUpgraded ? 6 : 4);
                break;
            case "PHANTOM_BLADES":
                appliesPhantomBlades = ReadNamedVar(card, "PhantomBladesPower", card.IsUpgraded ? 11 : 8);
                break;
            case "ENVENOM":
                appliesEnvenom = ReadNamedVar(card, "EnvenomPower", card.IsUpgraded ? 2 : 1);
                break;
            case "CORROSIVE_WAVE":
                appliesCorrosiveWave = ReadNamedVar(card, "CorrosiveWave", card.IsUpgraded ? 3 : 2);
                break;
            case "TRACKING":
                appliesTrackingPercent = 50;
                break;
            case "SPEEDSTER":
                appliesSpeedster = ReadNamedVar(card, "SpeedsterPower", 3);
                break;
            case "SERPENT_FORM":
                appliesSerpentForm = ReadNamedVar(card, "SerpentFormPower", card.IsUpgraded ? 6 : 4);
                break;
            case "SIDESTEP":
                gainsEnergy = 0;
                energyNextTurnAmount = Math.Max(energyNextTurnAmount, card.IsUpgraded ? 2 : 1);
                roles |= CardRoles.EnergyOrStars;
                break;
        }

        // Clean up false text-regex role flags on special cards
        if (cardIdUpper == "PACTS_END" || card.Type == CardType.Power)
        {
            drawAmount = 0;
            roles &= ~CardRoles.Draw;
        }
        if (cardIdUpper == "FIGHT_ME")
        {
            appliesStrDown = 0;
            roles &= ~CardRoles.StrengthDown;
        }
        if (cardIdUpper == "PYRE")
        {
            gainsEnergy = 0;
        }
        if (cardIdUpper == "DRUM_OF_BATTLE")
        {
            gainsEnergy = 0;
            roles &= ~CardRoles.EnergyOrStars;
        }

        bool conditionAlreadyMet = false;
        if (combatState != null)
        {
            try { conditionAlreadyMet = card.ShouldGlowGold; } catch { conditionAlreadyMet = false; }
        }

        bool reqExhaustForEnergy = cardIdUpper == "FORGOTTEN_RITUAL";
        bool doublesBlkOnExhaust = cardIdUpper == "EVIL_EYE";
        bool extraHitReqVuln = cardIdUpper == "DISMANTLE";
        bool extraHitReqHpLoss = cardIdUpper == "SPITE";
        int reducesHandAtkCost = cardIdUpper == "EXPECT_A_FIGHT" ? 1 : 0;
        bool exhaustsAllHand = cardIdUpper == "FIEND_FIRE";
        bool replacesHandWithRandom = cardIdUpper == "STOKE";
        bool transformsHandAttacksToGiantRock = cardIdUpper == "PRIMAL_FORCE";
        bool upgradesAllHand = textSem.UpgradesAllHand || cardIdUpper == "APOTHEOSIS";
        bool exhaustsNonAtkHand = cardIdUpper == "SECOND_WIND";
        int exhaustsSelectedHand = cardIdUpper is "BURNING_PACT" or "BRAND" ? 1
            : (cardIdUpper == "TRUE_GRIT" ? 1 : 0);
        bool randomTopDeckExhaust = cardIdUpper == "HAVOC";
        bool reqOnlyCardInHand = cardIdUpper == "RESTLESSNESS";

        // Enforce live conditional semantics in combat
        if (combatState != null)
        {
            if (cardIdUpper == "PACTS_END" && !conditionAlreadyMet)
            {
                baseDamage = 0;
            }
            if (reqExhaustForEnergy && !conditionAlreadyMet)
            {
                // TurnPlanSolver will unlock +3 Energy dynamically if an earlier step in the turn exhausts a card!
                // Keep GainsEnergy = 3 on the snapshot, gated by RequiresExhaustThisTurnForEnergy & ConditionAlreadyMet.
            }
            if (extraHitReqHpLoss && !conditionAlreadyMet)
            {
                // TurnPlanSolver will add the bonus hit only if SelfHpLost > 0 earlier in the turn or ConditionAlreadyMet!
            }
        }

        if (card.Type == CardType.Attack && !roles.HasFlag(CardRoles.FrontloadDamage))
        {
            roles |= CardRoles.FrontloadDamage;
            if (isAllEnemies) roles |= CardRoles.AoE;
        }

        // If Power card has periodic self-HP loss (e.g. Crimson Mantle), that HP loss occurs on future turns, not immediately.
        if (card.Type == CardType.Power && textSem.PerTurnSelfHpLoss > 0)
        {
            selfHpLoss = 0;
        }

        // v3.5/v3.6 P0 Fix: Start-of-turn periodic Powers (e.g. Crimson Mantle +7 Block, Demon Form +3 Strength)
        // MUST NOT count periodic block/strength/dexterity/energy/stars as immediate this-turn gains,
        // while preserving genuine immediate gains BEFORE the periodic clause (e.g. NEUROSURGE immediate +3 energy)!
        int perTurnEnergy = cardIdUpper == "PYRE" ? Math.Max(1, textSem.PerTurnEnergy) : textSem.PerTurnEnergy;
        int perTurnStars = textSem.PerTurnStars;
        if (card.Type == CardType.Power && textSem.IsStartOfTurnPeriodic)
        {
            if (textSem.PerTurnBlock > 0)
            {
                baseBlock = 0;
            }
            if (textSem.PerTurnStrength > 0 && gainsStr > 0)
            {
                gainsStr = Math.Max(0, gainsStr - textSem.PerTurnStrength);
            }
            if (textSem.PerTurnEnergy > 0 && gainsEnergy > 0)
            {
                gainsEnergy = Math.Max(0, gainsEnergy - textSem.PerTurnEnergy);
            }
            if (textSem.PerTurnStars > 0 && gainsStars > 0)
            {
                gainsStars = Math.Max(0, gainsStars - textSem.PerTurnStars);
            }
        }

        // v3.6: Extract end-of-turn in-hand Status/Curse penalties and play constraints across all 37 StS2 Status/Curse cards
        ExtractStatusCurseEndOfTurnMechanics(
            card, cleanDesc,
            out int eotSelfHpLoss,
            out int eotSelfDamage,
            out bool eotRegretPerHandCard,
            out bool mustPlayFirst,
            out int maxCardsCapWhileInHand,
            out bool advancesSandpit,
            out int eotDebuffPenalty);

        // Playable Status cards whose HP loss triggers only if LEFT IN HAND at end of turn (e.g. BECKON -6 HP)
        // MUST NOT treat that penalty as immediate on-play selfHpLoss!
        if (eotSelfHpLoss > 0 && (card.Type is CardType.Status or CardType.Curse))
        {
            selfHpLoss = 0;
        }

        // Compute engine-accurate upgrade deltas for hand cards (Armaments) AND campfire/upgrade screens!
        int upgradeDmgDelta = 0;
        int upgradeBlkDelta = 0;
        int upgradeCostDelta = 0;
        int upgradeDrawDelta = 0;
        int upgradePowerDelta = 0;
        if ((inHand || computeUpgradeDelta) && !card.IsUpgraded && card.IsUpgradable)
        {
            try
            {
                CardModel clone = card.CreateClone();
                clone.UpgradeInternal(silent: true);

                if (!costsX && !clone.EnergyCost.CostsX)
                {
                    upgradeCostDelta = clone.EnergyCost.Canonical - card.EnergyCost.Canonical;
                }

                int upDmg = 0;
                int upBlk = 0;
                int upDraw = 0;
                int origMaxPower = 0;
                int upMaxPower = 0;
                foreach (DynamicVar dv in card.DynamicVars.Values)
                {
                    Type dvType = dv.GetType();
                    if (dvType.IsGenericType && dvType.GetGenericTypeDefinition() == typeof(PowerVar<>))
                    {
                        origMaxPower = Math.Max(origMaxPower, (int)Math.Floor(dv.BaseValue));
                    }
                }
                foreach (DynamicVar dv in clone.DynamicVars.Values)
                {
                    int v = (int)Math.Floor(dv.BaseValue);
                    if (dv is DamageVar or CalculatedDamageVar or OstyDamageVar) upDmg = Math.Max(upDmg, v);
                    else if (dv is BlockVar or CalculatedBlockVar) upBlk = Math.Max(upBlk, v);
                    else if (dv is CardsVar) upDraw = Math.Max(upDraw, v);
                    else
                    {
                        Type dvType = dv.GetType();
                        if (dvType.IsGenericType && dvType.GetGenericTypeDefinition() == typeof(PowerVar<>))
                        {
                            upMaxPower = Math.Max(upMaxPower, v);
                        }
                    }
                }

                if (baseDamage > 0 && upDmg > baseDamage) upgradeDmgDelta = upDmg - baseDamage;
                if (baseBlock > 0 && upBlk > baseBlock) upgradeBlkDelta = upBlk - baseBlock;
                if (drawAmount > 0 && !isShivGenerator && upDraw > drawAmount) upgradeDrawDelta = upDraw - drawAmount;
                if (upMaxPower > origMaxPower) upgradePowerDelta = upMaxPower - origMaxPower;
            }
            catch { }
        }

        // Compute engine-accurate player-side modified damage & block when inside live combat.
        int effectiveDamage = baseDamage;
        int effectiveBlock = baseBlock;
        bool isPlayable = !dynamics.HasFlag(CardDynamics.Unplayable);

        if ((inHand || computeCombatStats) && combatState != null && player != null)
        {
            if (inHand)
            {
                try
                {
                    isPlayable = card.CanPlay();
                }
                catch
                {
                    isPlayable = !dynamics.HasFlag(CardDynamics.Unplayable);
                }
            }

            if (baseDamage > 0)
            {
                try
                {
                    // Pass target=null so Hook applies player Strength/Weak/Vigor/Relics WITHOUT baking target Vulnerable
                    // (target Vulnerable is applied per-enemy dynamically during Beam Search sequencing).
                    decimal mod = Hook.ModifyDamage(
                        player.RunState,
                        combatState,
                        null,
                        player.Creature,
                        baseDamage,
                        ValueProp.Move,
                        card,
                        null,
                        ModifyDamageHookType.All,
                        CardPreviewMode.Normal,
                        out _);
                    effectiveDamage = Math.Max(0, (int)Math.Floor(mod));
                }
                catch
                {
                    effectiveDamage = baseDamage;
                }
            }

            if (baseBlock > 0)
            {
                try
                {
                    decimal modBlk = Hook.ModifyBlock(
                        combatState,
                        player.Creature,
                        baseBlock,
                        ValueProp.Move,
                        card,
                        null,
                        out _);
                    effectiveBlock = Math.Max(0, (int)Math.Floor(modBlk));
                }
                catch
                {
                    effectiveBlock = baseBlock;
                }
            }
        }

        // v3.8: NoDraw enforcement & cross-class exclusive-mechanic metadata
        if (cardIdUpper == "ESCAPE_PLAN")
        {
            conditionalSkillDrawBlock = effectiveBlock;
            effectiveBlock = 0;
        }
        else if (cardIdUpper == "DODGE_AND_ROLL")
        {
            blockNextTurnAmount = effectiveBlock;
        }

        bool appliesNoDraw =
            cardIdUpper is "BATTLE_TRANCE" or "BULLET_TIME" ||
            cleanDesc.Contains("不能再抽") ||
            cleanDesc.Contains("无法再抽") ||
            cleanDesc.Contains("cannot draw", StringComparison.OrdinalIgnoreCase);

        bool isOffClass = false;
        bool requiresOsty = false;
        bool requiresMelody = false;
        bool requiresOrbs = false;
        bool requiresStarsOnly = false;
        bool isBound = false;
        int galvanizedDamage = 0;
        int taintedAmount = 0;
        int extraReplayCount = 0;
        try
        {
            isBound = card.Affliction is MegaCrit.Sts2.Core.Models.Afflictions.Bound;
            if (card.Affliction is MegaCrit.Sts2.Core.Models.Afflictions.Galvanized galv)
            {
                galvanizedDamage = Math.Max(0, galv.Amount);
            }
            if (card.Affliction is MegaCrit.Sts2.Core.Models.Afflictions.Tainted tainted)
            {
                taintedAmount = Math.Max(0, tainted.Amount);
                if (taintedAmount == 0 && combatState != null)
                {
                    taintedAmount = combatState.Enemies
                        .Where(e => e.IsAlive)
                        .Sum(e => SafePowerAmount<VitalSparkPower>(e));
                }
            }
        }
        catch { }
        try
        {
            extraReplayCount = Math.Max(0, card.GetEnchantedReplayCount());
        }
        catch { }
        bool targetRandomEnemy = card.TargetType == TargetType.RandomEnemy;
        int gainsUnmovable = cardIdUpper == "UNMOVABLE" ? 1 : 0;
        int appliesSelfNoBlockTurns = 0;
        if (cardIdUpper == "PANIC_BUTTON")
        {
            try { appliesSelfNoBlockTurns = card.DynamicVars["Turns"].IntValue; }
            catch { appliesSelfNoBlockTurns = 2; }
        }
        bool damageEqualsCurrentBlock = cardIdUpper == "BODY_SLAM";
        bool costReducedPerAttackPlayed = cardIdUpper == "STOMP";
        bool hitsEqualRemainingHand = cardIdUpper == "FIEND_FIRE";
        bool grantsColossus = cardIdUpper == "COLOSSUS";
        int gainsFlameBarrier = 0;
        if (cardIdUpper == "FLAME_BARRIER")
        {
            try { gainsFlameBarrier = card.DynamicVars["DamageBack"].IntValue; }
            catch { gainsFlameBarrier = card.IsUpgraded ? 6 : 4; }
        }
        try
        {
            Player? effPlayer = player;
            if (effPlayer == null)
            {
                try { effPlayer = card.Owner; } catch { }
            }
            CardPoolModel? cardPool = card.Pool;
            CardPoolModel? playerPool = effPlayer?.Character?.CardPool;
            if (cardPool != null && playerPool != null && cardPool != playerPool)
            {
                isOffClass = ModelDb.AllCharacters.Any(ch => ch.CardPool == cardPool && ch.CardPool != playerPool);
            }

            IReadOnlyCollection<CardTag> tags = card.Tags.ToList();
            requiresOsty =
                tags.Contains(CardTag.OstyAttack) ||
                ((cleanDesc.Contains("奥斯蒂") || cleanDesc.Contains("Osty", StringComparison.OrdinalIgnoreCase)) &&
                 !cleanDesc.Contains("召唤") && !cleanDesc.Contains("Summon", StringComparison.OrdinalIgnoreCase));
            requiresMelody =
                tags.Contains(CardTag.Ki) ||
                cleanDesc.Contains("旋律") ||
                cleanDesc.Contains("Melody", StringComparison.OrdinalIgnoreCase);
            requiresOrbs =
                (cleanDesc.Contains("激发") || cleanDesc.Contains("充能球") || cleanDesc.Contains("Evoke", StringComparison.OrdinalIgnoreCase)) &&
                !(cleanDesc.Contains("生成") || cleanDesc.Contains("Channel", StringComparison.OrdinalIgnoreCase));
            requiresStarsOnly = starCost > 0 && gainsStars == 0 && isOffClass;
        }
        catch { }

        return new CardSnapshot(
            Id: card.Id.Entry,
            Title: title,
            Category: MapCategory(card.Type),
            Cost: cost,
            CostsX: costsX,
            StarCost: starCost,
            IsUpgraded: card.IsUpgraded,
            Roles: roles,
            Dynamics: dynamics,
            DrawAmount: drawAmount,
            DescriptionText: cleanDesc,
            IsPlayable: isPlayable,
            TargetAllEnemies: isAllEnemies,
            RequiresEnemyTarget: requiresEnemyTarget,
            BaseDamage: effectiveDamage,
            Hits: hits,
            EffectiveBlock: effectiveBlock,
            AppliesVulnerable: appliesVuln,
            AppliesWeak: appliesWeak,
            AppliesStrengthDown: appliesStrDown,
            AppliesPoison: appliesPoison,
            AppliesDoom: appliesDoom,
            GainsStrength: gainsStr,
            GainsDexterity: gainsDex,
            GainsPlating: gainsPlating,
            GainsEnergy: gainsEnergy,
            GainsStars: gainsStars,
            SelfHpLoss: selfHpLoss,
            UpgradeDamageDelta: upgradeDmgDelta,
            UpgradeBlockDelta: upgradeBlkDelta,
            UpgradeCostDelta: upgradeCostDelta,
            UpgradesAllHand: upgradesAllHand,
            UpgradesOneHand: textSem.UpgradesOneHand,
            PerTurnBlock: perTurnBlock,
            PerTurnSelfHpLoss: perTurnSelfHpLoss,
            PerTurnDamage: textSem.PerTurnDamage,
            PerTurnStrength: textSem.PerTurnStrength,
            PerTurnDraw: textSem.PerTurnDraw,
            PerTurnEnergy: perTurnEnergy,
            TriggerOnExhaustDraw: textSem.TriggerOnExhaustDraw,
            TriggerOnExhaustBlock: textSem.TriggerOnExhaustBlock,
            TriggerOnAttackBlock: textSem.TriggerOnAttackBlock,
            TriggerOnCardPlayBlock: textSem.TriggerOnCardPlayBlock,
            TriggerOnCardPlayDamage: textSem.TriggerOnCardPlayDamage,
            DoublesNextAttack: textSem.DoublesNextAttack,
            DoublesNextSkill: textSem.DoublesNextSkill,
            DoublesNextPower: textSem.DoublesNextPower,
            IsStartOfTurnPeriodic: isStartOfTurnPeriodic,
            PerTurnStars: perTurnStars,
            EndsTurn: textSem.EndsTurn,
            GainsIntangible: gainsIntangible,
            GainsBuffer: gainsBuffer,
            BaseCost: baseCost,
            EndOfTurnSelfHpLoss: eotSelfHpLoss,
            EndOfTurnSelfDamage: eotSelfDamage,
            EndOfTurnLoseHpPerHandCard: eotRegretPerHandCard,
            MustPlayFirst: mustPlayFirst,
            MaxCardsPerTurnWhileInHand: maxCardsCapWhileInHand,
            AdvancesSandpit: advancesSandpit,
            EndOfTurnDebuffPenalty: eotDebuffPenalty,
            Rarity: rarityStr,
            EnemyStrengthGain: enemyStrengthGain,
            RequiresExhaustThisTurnForEnergy: reqExhaustForEnergy,
            DoublesBlockIfExhaustedThisTurn: doublesBlkOnExhaust,
            ExtraHitRequiresVulnerable: extraHitReqVuln,
            ExtraHitRequiresSelfHpLoss: extraHitReqHpLoss,
            ReducesHandAttackCostBy: reducesHandAtkCost,
            ExhaustsAllOtherHandCards: exhaustsAllHand,
            ExhaustsNonAttackHandCards: exhaustsNonAtkHand,
            ExhaustsSelectedHandCards: exhaustsSelectedHand,
            RandomAutoPlayTopDeckAndExhaust: randomTopDeckExhaust,
            ConditionAlreadyMet: conditionAlreadyMet,
            RequiresOnlyCardInHand: reqOnlyCardInHand,
            AppliesNoDraw: appliesNoDraw,
            IsOffClass: isOffClass,
            RequiresOsty: requiresOsty,
            RequiresMelody: requiresMelody,
            RequiresOrbs: requiresOrbs,
            RequiresStarsOnly: requiresStarsOnly,
            IsBound: isBound,
            GalvanizedDamage: galvanizedDamage,
            DamageEqualsCurrentBlock: damageEqualsCurrentBlock,
            CostReducedPerAttackPlayed: costReducedPerAttackPlayed,
            HitsEqualRemainingHand: hitsEqualRemainingHand,
            GrantsColossus: grantsColossus,
            GainsFlameBarrier: gainsFlameBarrier,
            ExtraReplayCount: extraReplayCount,
            GeneratesShivs: generatesShivs,
            UpgradeDrawDelta: upgradeDrawDelta,
            UpgradePowerDelta: upgradePowerDelta,
            TargetRandomEnemy: targetRandomEnemy,
            GainsUnmovable: gainsUnmovable,
            AppliesSelfNoBlockTurns: appliesSelfNoBlockTurns,
            TaintedAmount: taintedAmount,
            ReplacesHandWithRandomCards: replacesHandWithRandom,
            TransformsHandAttacksToGiantRock: transformsHandAttacksToGiantRock,
            IsShivCard: isShivCard,
            GeneratesUpgradedShivs: generatesUpgradedShivs,
            GeneratesInkyShivs: generatesInkyShivs,
            DiscardsSelectedHandCards: discardsSelectedHandCards,
            DiscardsAllHand: discardsAllHand,
            DiscardsAllHandAndDrawsSame: discardsAllHandAndDrawsSame,
            DiscardsAllHandForShivs: discardsAllHandForShivs,
            RequiresTargetPoisoned: requiresTargetPoisoned,
            TriggersPoisonImmediately: triggersPoisonImmediately,
            BlockEqualsTotalEnemyPoison: blockEqualsTotalEnemyPoison,
            ConditionalSkillDrawBlock: conditionalSkillDrawBlock,
            SetsHandFreeThisTurn: setsHandFreeThisTurn,
            GrantsFreeSkill: grantsFreeSkill,
            AppliesShadowmeld: appliesShadowmeld,
            AppliesBurstStacks: appliesBurstStacks,
            CostReducedPerSkillPlayed: costReducedPerSkillPlayed,
            HitsEqualAttacksPlayedThisTurn: hitsEqualAttacksPlayedThisTurn,
            HitsEqualHandSkills: hitsEqualHandSkills,
            DamageDecreasesPerHandCard: damageDecreasesPerHandCard,
            StripsBlockAndArtifact: stripsBlockAndArtifact,
            IsTempDexterity: isTempDexterity,
            AppliesStrangle: appliesStrangle,
            RepeatsOnKill: repeatsOnKill,
            IsGrandFinale: isGrandFinale,
            BlockNextTurnAmount: blockNextTurnAmount,
            EnergyNextTurnAmount: energyNextTurnAmount,
            DrawNextTurnAmount: drawNextTurnAmount,
            GrantsDoubleDamageNextTurn: grantsDoubleDamageNextTurn,
            GrantsRetainHand: grantsRetainHand,
            GrantsWellLaidPlans: grantsWellLaidPlans,
            AppliesAccelerant: appliesAccelerant,
            AppliesAccuracy: appliesAccuracy,
            AppliesPhantomBlades: appliesPhantomBlades,
            GrantsFanOfKnives: grantsFanOfKnives,
            AppliesEnvenom: appliesEnvenom,
            AppliesCorrosiveWave: appliesCorrosiveWave,
            AppliesTrackingPercent: appliesTrackingPercent,
            AppliesSpeedster: appliesSpeedster,
            AppliesSerpentForm: appliesSerpentForm,
            ExhaustPileShivsCount: exhaustPileShivsCount);
    }

    private static void ExtractStatusCurseEndOfTurnMechanics(
        CardModel card,
        string cleanDesc,
        out int eotSelfHpLoss,
        out int eotSelfDamage,
        out bool eotRegretPerHandCard,
        out bool mustPlayFirst,
        out int maxCardsCapWhileInHand,
        out bool advancesSandpit,
        out int eotDebuffPenalty)
    {
        eotSelfHpLoss = 0;
        eotSelfDamage = 0;
        eotRegretPerHandCard = false;
        mustPlayFirst = false;
        maxCardsCapWhileInHand = 0;
        advancesSandpit = false;
        eotDebuffPenalty = 0;

        if (card.Type is not (CardType.Status or CardType.Curse))
        {
            return;
        }

        string id = card.Id.Entry.ToUpperInvariant();
        if (id == "BECKON")
        {
            eotSelfHpLoss = ExtractCardNumberOrDefault(card, cleanDesc, 6);
        }
        else if (id == "BAD_LUCK")
        {
            eotSelfHpLoss = ExtractCardNumberOrDefault(card, cleanDesc, 13);
        }
        else if (id == "REGRET")
        {
            eotRegretPerHandCard = true;
        }
        else if (id == "TOXIC")
        {
            eotSelfDamage = ExtractCardNumberOrDefault(card, cleanDesc, 5);
        }
        else if (id == "BURN")
        {
            eotSelfDamage = ExtractCardNumberOrDefault(card, cleanDesc, card.IsUpgraded ? 4 : 2);
        }
        else if (id is "INFECTION" or "WITHER")
        {
            eotSelfDamage = ExtractCardNumberOrDefault(card, cleanDesc, 3);
        }
        else if (id == "DECAY")
        {
            eotSelfDamage = ExtractCardNumberOrDefault(card, cleanDesc, 2);
        }
        else if (id == "NORMALITY")
        {
            maxCardsCapWhileInHand = 3;
        }
        else if (id == "ENTHRALLED")
        {
            mustPlayFirst = true;
        }
        else if (id == "FRANTIC_ESCAPE")
        {
            advancesSandpit = true;
        }
        else if (id is "DOUBT" or "SHAME")
        {
            eotDebuffPenalty = 6;
        }
        else if (id == "DEBT")
        {
            eotDebuffPenalty = 4;
        }
        else if (cleanDesc.Contains("回合结束时") || cleanDesc.ToLowerInvariant().Contains("end of your turn"))
        {
            var hpLossMatch = System.Text.RegularExpressions.Regex.Match(cleanDesc, @"失去\s*(\d+)\s*点?生命|lose\s*(\d+)\s*hp", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (hpLossMatch.Success)
            {
                string valStr = !string.IsNullOrEmpty(hpLossMatch.Groups[1].Value) ? hpLossMatch.Groups[1].Value : hpLossMatch.Groups[2].Value;
                int.TryParse(valStr, out eotSelfHpLoss);
            }
            else
            {
                var dmgMatch = System.Text.RegularExpressions.Regex.Match(cleanDesc, @"受到\s*(\d+)\s*点?伤害|take\s*(\d+)\s*damage", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (dmgMatch.Success)
                {
                    string valStr = !string.IsNullOrEmpty(dmgMatch.Groups[1].Value) ? dmgMatch.Groups[1].Value : dmgMatch.Groups[2].Value;
                    int.TryParse(valStr, out eotSelfDamage);
                }
            }
        }
    }

    private static int ExtractCardNumberOrDefault(CardModel card, string cleanDesc, int fallback)
    {
        try
        {
            foreach (DynamicVar dv in card.DynamicVars.Values)
            {
                if (dv is HpLossVar or DamageVar)
                {
                    int v = (int)Math.Floor(dv.BaseValue);
                    if (v > 0) return v;
                }
            }
        }
        catch { }

        var m = System.Text.RegularExpressions.Regex.Match(cleanDesc, @"(?:失去|受到|lose|take)\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int parsed) && parsed > 0)
        {
            return parsed;
        }

        return fallback;
    }

    private static CardDynamics ExtractDynamics(CardModel card)
    {
        CardDynamics dynamics = CardDynamics.None;
        try
        {
            IReadOnlySet<CardKeyword> kws = card.Keywords;
            if (kws.Contains(CardKeyword.Exhaust)) dynamics |= CardDynamics.Exhaust;
            if (kws.Contains(CardKeyword.Innate)) dynamics |= CardDynamics.Innate;
            if (kws.Contains(CardKeyword.Retain)) dynamics |= CardDynamics.Retain;
            if (kws.Contains(CardKeyword.Ethereal)) dynamics |= CardDynamics.Ethereal;
            if (kws.Contains(CardKeyword.Unplayable)) dynamics |= CardDynamics.Unplayable;
        }
        catch { }

        try
        {
            if (card.Enchantment != null) dynamics |= CardDynamics.Enchanted;
        }
        catch { }

        return dynamics;
    }

    public static IReadOnlyList<CardSnapshot> ReadPile(CardPile? pile, CombatState? combatState = null, Player? player = null, bool inHand = false)
    {
        if (pile == null || pile.Cards.Count == 0)
        {
            return Array.Empty<CardSnapshot>();
        }

        var list = new List<CardSnapshot>(pile.Cards.Count);
        foreach (CardModel card in pile.Cards)
        {
            list.Add(ToCardSnapshot(card, combatState, player, inHand));
        }

        return list;
    }

    public static Player? GetLocalPlayer(CombatState? combatState = null)
    {
        if (combatState != null)
        {
            Player? me = LocalContext.GetMe(combatState);
            if (me != null) return me;
        }

        IRunState? runState = combatState?.RunState ?? RunManager.Instance.DebugOnlyGetState();
        if (runState != null)
        {
            return LocalContext.GetMe(runState) ?? runState.Players.FirstOrDefault();
        }

        return null;
    }

    public static CombatSnapshot? TryReadCombat(
        CombatState? combatState,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? enemyIntentHistory = null)
    {
        if (combatState == null) return null;

        Player? player = GetLocalPlayer(combatState);
        PlayerCombatState? pcs = player?.PlayerCombatState;
        if (player == null || pcs == null) return null;

        Creature playerCreature = player.Creature;
        PlayerDefensePowers playerPowers = ReadPlayerPowers(playerCreature, pcs, combatState);
        IReadOnlyList<Creature> allyTargets = combatState.Allies;

        var aliveRaw = new List<(int OrigIdx, Creature Creature, string BaseName, float ScreenX)>();
        int idx = 0;
        foreach (Creature enemy in combatState.Enemies)
        {
            if (enemy.IsAlive && enemy.Monster != null)
            {
                string baseName;
                try { baseName = enemy.Name; } catch { baseName = enemy.Monster.Id.Entry; }

                float screenX = idx * 100f;
                try
                {
                    NCreature? node = NCombatRoom.Instance?.GetCreatureNode(enemy);
                    if (node != null && Godot.GodotObject.IsInstanceValid(node))
                    {
                        screenX = node.GlobalPosition.X;
                    }
                }
                catch { }

                aliveRaw.Add((idx, enemy, baseName, screenX));
            }
            idx++;
        }

        RunState? rs = combatState.RunState as RunState;
        int ascensionLevel = rs?.AscensionLevel ?? 0;
        bool clairvoyantMode = Benchmark.BenchmarkConfig.IsEnabled
            ? Benchmark.BenchmarkConfig.ClairvoyantMode
            : Settings.ModSettingsStore.Instance.EnableClairvoyantLookahead;

        var nextTurnPredictions = new Dictionary<int, (IReadOnlyList<AttackHitGroup> Hits, string Summary, IReadOnlyList<AttackHitGroup>? TurnAfterNextHits, bool HasTurnAfterNext)>();
        if (clairvoyantMode && player.RunState?.Rng?.MonsterAi != null)
        {
            try
            {
                var clonedMonsterAi = new MegaCrit.Sts2.Core.Random.Rng(player.RunState.Rng.MonsterAi.ToSerializable());
                bool queenBuffingTeammates = combatState.Enemies.Any(e =>
                    e.IsAlive && e.Monster != null &&
                    e.Monster.Id.Entry.Equals("QUEEN", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Monster.NextMove?.Id, "BURN_BRIGHT_FOR_ME_MOVE", StringComparison.OrdinalIgnoreCase));

                for (int ei = 0; ei < combatState.Enemies.Count; ei++)
                {
                    Creature e = combatState.Enemies[ei];
                    if (!e.IsAlive || e.Monster?.MoveStateMachine == null || e.Monster.NextMove == null)
                    {
                        continue;
                    }

                    try
                    {
                        MonsterMoveStateMachine machine = e.Monster.MoveStateMachine;
                        MonsterState cur = e.Monster.NextMove;
                        MoveState? predictedMove = null;
                        for (int guard = 0; guard < 16; guard++)
                        {
                            string nextId = cur.GetNextState(e, clonedMonsterAi);
                            if (string.IsNullOrEmpty(nextId) || !machine.States.TryGetValue(nextId, out MonsterState? nextState))
                            {
                                break;
                            }
                            cur = nextState;
                            if (cur.IsMove && cur is MoveState ms)
                            {
                                predictedMove = ms;
                                break;
                            }
                        }

                        if (predictedMove != null)
                        {
                            int nextStrDelta = 0;
                            string mId = e.Monster.Id.Entry.ToUpperInvariant();
                            string curMoveId = (e.Monster.NextMove.Id ?? string.Empty).ToUpperInvariant();
                            if (mId == "AEONGLASS" && curMoveId == "INCREASING_INTENSITY_MOVE")
                            {
                                int addStr = Math.Max(0, (combatState.RoundNumber - 1) / 3);
                                try
                                {
                                    var field = e.Monster.GetType().GetField("_additionalStrength",
                                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                                    if (field?.GetValue(e.Monster) is int reflectedAddStr)
                                    {
                                        addStr = Math.Max(0, reflectedAddStr);
                                    }
                                }
                                catch { }
                                nextStrDelta += (ascensionLevel >= 9 ? 4 : 3) + addStr;
                            }
                            else if (mId == "QUEEN" && curMoveId == "ENRAGE_MOVE")
                            {
                                nextStrDelta += 2;
                            }
                            else if (queenBuffingTeammates && mId != "QUEEN")
                            {
                                nextStrDelta += 1;
                            }

                            var nextHits = new List<AttackHitGroup>();
                            var nextTags = new List<string>();
                            if (predictedMove.Intents != null)
                            {
                                foreach (AbstractIntent intent in predictedMove.Intents)
                                {
                                    if (intent is AttackIntent attackIntent)
                                    {
                                        int single = 0;
                                        int repeats = Math.Max(1, attackIntent.Repeats);
                                        try { single = attackIntent.GetSingleDamage(allyTargets, e); } catch { single = 0; }
                                        int adjSingle = Math.Max(0, single + nextStrDelta);
                                        nextHits.Add(new AttackHitGroup(adjSingle, repeats));
                                        nextTags.Add(repeats > 1 ? $"{adjSingle}×{repeats}" : $"{adjSingle}");
                                    }
                                    else
                                    {
                                        string tag = SummarizeNonAttackIntent(intent);
                                        if (!string.IsNullOrEmpty(tag) && !nextTags.Contains(tag))
                                        {
                                            nextTags.Add(tag);
                                        }
                                    }
                                }
                            }

                            // True 3-Turn Monster AI: advance the same cloned MonsterAi RNG 1 more move step for T+2
                            IReadOnlyList<AttackHitGroup>? t2Hits = null;
                            bool hasT2 = false;
                            try
                            {
                                MonsterState cur2 = predictedMove;
                                MoveState? predictedMove2 = null;
                                for (int guard2 = 0; guard2 < 16; guard2++)
                                {
                                    string nextId2 = cur2.GetNextState(e, clonedMonsterAi);
                                    if (string.IsNullOrEmpty(nextId2) || !machine.States.TryGetValue(nextId2, out MonsterState? nextState2))
                                    {
                                        break;
                                    }
                                    cur2 = nextState2;
                                    if (cur2.IsMove && cur2 is MoveState ms2)
                                    {
                                        predictedMove2 = ms2;
                                        break;
                                    }
                                }
                                if (predictedMove2 != null)
                                {
                                    var t2List = new List<AttackHitGroup>();
                                    if (predictedMove2.Intents != null)
                                    {
                                        foreach (AbstractIntent intent2 in predictedMove2.Intents)
                                        {
                                            if (intent2 is AttackIntent ai2)
                                            {
                                                int single2 = 0;
                                                int repeats2 = Math.Max(1, ai2.Repeats);
                                                try { single2 = ai2.GetSingleDamage(allyTargets, e); } catch { single2 = 0; }
                                                t2List.Add(new AttackHitGroup(Math.Max(0, single2 + nextStrDelta), repeats2));
                                            }
                                        }
                                    }
                                    t2Hits = t2List;
                                    hasT2 = true;
                                }
                            }
                            catch { }

                            string nextSummary = nextTags.Count > 0 ? string.Join("+", nextTags) : "未知";
                            nextTurnPredictions[ei] = (nextHits, nextSummary, t2Hits, hasT2);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // Sort left-to-right by screen X so multi-enemy labels like "花园鳗[左2·19血]" match visual order!
        var orderedAlive = aliveRaw.OrderBy(e => e.ScreenX).ThenBy(e => e.OrigIdx).ToList();
        var nameTotals = orderedAlive
            .GroupBy(e => e.BaseName)
            .ToDictionary(g => g.Key, g => g.Count());
        var nameCursor = new Dictionary<string, int>();

        var enemies = new List<EnemyCombatSnapshot>(orderedAlive.Count);
        foreach (var item in orderedAlive)
        {
            Creature enemy = item.Creature;
            string displayName = item.BaseName;
            if (nameTotals[item.BaseName] > 1)
            {
                int pos = nameCursor.GetValueOrDefault(item.BaseName, 0) + 1;
                nameCursor[item.BaseName] = pos;
                displayName = $"{item.BaseName}[左{pos}·{enemy.CurrentHp}血]";
            }

            var hitGroups = new List<AttackHitGroup>();
            var intentTags = new List<string>();
            IReadOnlyList<AbstractIntent>? intents = enemy.Monster!.NextMove?.Intents;
            if (intents != null)
            {
                foreach (AbstractIntent intent in intents)
                {
                    if (intent is AttackIntent attackIntent)
                    {
                        int single = 0;
                        int repeats = Math.Max(1, attackIntent.Repeats);
                        try { single = attackIntent.GetSingleDamage(allyTargets, enemy); } catch { single = 0; }
                        hitGroups.Add(new AttackHitGroup(single, repeats));
                        intentTags.Add(repeats > 1 ? $"{single}×{repeats}" : $"{single}");
                    }
                    else
                    {
                        string tag = SummarizeNonAttackIntent(intent);
                        if (!string.IsNullOrEmpty(tag) && !intentTags.Contains(tag))
                        {
                            intentTags.Add(tag);
                        }
                    }
                }
            }

            string intentSummary = intentTags.Count > 0 ? string.Join("+", intentTags) : "未知";
            IReadOnlyList<string>? hist = null;
            if (enemyIntentHistory != null && enemyIntentHistory.TryGetValue(item.OrigIdx, out IReadOnlyList<string>? h))
            {
                hist = h;
            }

            int hardenedRemaining = -1;
            HardenedShellPower? shell = enemy.Powers.OfType<HardenedShellPower>().FirstOrDefault();
            if (shell != null)
            {
                hardenedRemaining = Math.Max(0, shell.DisplayAmount);
            }

            int hardToKillCap = -1;
            HardToKillPower? htk = enemy.Powers.OfType<HardToKillPower>().FirstOrDefault();
            if (htk != null)
            {
                hardToKillCap = Math.Max(0, htk.Amount);
            }

            WitheringPresencePower? witherPow = enemy.Powers.OfType<WitheringPresencePower>().FirstOrDefault();
            int witherCountdown = witherPow != null ? Math.Max(0, witherPow.DisplayAmount) : 0;

            SlowPower? slowPow = enemy.Powers.OfType<SlowPower>().FirstOrDefault();
            bool hasSlow = slowPow != null;
            int slowStacks = slowPow != null ? Math.Max(0, slowPow.DisplayAmount / 10) : 0;

            bool hasNextTurnPred = nextTurnPredictions.TryGetValue(item.OrigIdx, out var nextPred);
            enemies.Add(new EnemyCombatSnapshot(
                Index: item.OrigIdx,
                Id: enemy.Monster.Id.Entry,
                Name: displayName,
                Hp: enemy.CurrentHp,
                MaxHp: enemy.MaxHp,
                Block: enemy.Block,
                Poison: SafePowerAmount<PoisonPower>(enemy),
                Doom: SafePowerAmount<DoomPower>(enemy),
                Vulnerable: SafePowerAmount<VulnerablePower>(enemy),
                Weak: SafePowerAmount<WeakPower>(enemy),
                Plating: SafePowerAmount<PlatingPower>(enemy),
                HardenedShellRemaining: hardenedRemaining,
                SlipperyStacks: SafePowerAmount<SlipperyPower>(enemy),
                Strength: SafePowerAmount<StrengthPower>(enemy),
                AttackHits: hitGroups,
                AllPowers: ReadAllPowers(enemy),
                IntentSummary: intentSummary,
                RecentIntentHistory: hist,
                HardToKillCap: hardToKillCap,
                IsMinion: enemy.HasPower<MinionPower>(),
                Artifact: SafePowerAmount<ArtifactPower>(enemy),
                BackAttackSide: enemy.HasPower<BackAttackLeftPower>() ? -1 : (enemy.HasPower<BackAttackRightPower>() ? 1 : 0),
                HasDebilitate: enemy.HasPower<DebilitatePower>(),
                WitherCountdown: witherCountdown,
                NextTurnAttackHits: hasNextTurnPred ? nextPred.Hits : null,
                NextTurnIntentSummary: hasNextTurnPred ? nextPred.Summary : "",
                HasNextTurnPrediction: hasNextTurnPred,
                FlutterStacks: SafePowerAmount<FlutterPower>(enemy),
                TurnAfterNextAttackHits: hasNextTurnPred ? nextPred.TurnAfterNextHits : null,
                HasTurnAfterNextPrediction: hasNextTurnPred && nextPred.HasTurnAfterNext,
                HasSlow: hasSlow,
                SlowStacks: slowStacks));
        }

        int floor = rs?.TotalFloor ?? 0;
        int actIndex = rs?.CurrentActIndex ?? 0;
        string encounterId = combatState.Encounter?.Id.Entry ?? "unknown_encounter";
        string encounterTitle = encounterId;
        try
        {
            string loc = combatState.Encounter?.Title.GetFormattedText() ?? "";
            if (!string.IsNullOrWhiteSpace(loc)) encounterTitle = loc;
        }
        catch { }

        string charTitle = player.Character.Id.Entry;
        try
        {
            string locChar = player.Character.Title.GetFormattedText();
            if (!string.IsNullOrWhiteSpace(locChar)) charTitle = locChar;
        }
        catch { }

        string roomTypeTag = combatState.Encounter?.RoomType switch
        {
            RoomType.Boss => "Boss",
            RoomType.Elite => "Elite",
            _ => "Monster"
        };

        IReadOnlyList<RelicSnapshot> relics = ReadRelics(player);
        int postCombatHeal = EstimatePostCombatHeal(relics, playerCreature.CurrentHp, playerCreature.MaxHp);
        int maxPotionSlots = 3;
        try { maxPotionSlots = Math.Max(1, player.MaxPotionCount); } catch { maxPotionSlots = 3; }

        int ostyHp = 0;
        int ostyMaxHp = 0;
        try
        {
            if (player.IsOstyAlive && player.Osty != null)
            {
                ostyHp = Math.Max(0, player.Osty.CurrentHp);
                ostyMaxHp = Math.Max(ostyHp, player.Osty.MaxHp);
            }
        }
        catch { }

        // Read Wuppy companion pet HP (absorbs enemy powered attacks BEFORE player Block!)
        int wuppyHp = 0;
        int wuppyMaxHp = 0;
        try
        {
            foreach (Creature ally in combatState.Allies)
            {
                if (ally.IsAlive && !ally.IsPlayer && ally.HasPower<WuppysLoyaltyPower>())
                {
                    wuppyHp = Math.Max(0, ally.CurrentHp);
                    wuppyMaxHp = Math.Max(wuppyHp, ally.MaxHp);
                    break;
                }
            }
        }
        catch { }

        IReadOnlyList<OrbSnapshot> orbs = ReadOrbs(pcs, out int orbCapacity);
        MapLookaheadSnapshot? mapLookahead = ReadMapLookahead(rs);
        bool isFinalAct3Boss = true;
        try
        {
            if (roomTypeTag == "Boss" && actIndex >= 2 && rs?.Act != null && rs.Act.HasSecondBoss)
            {
                if (rs.Act.SecondBossEncounter != null && combatState.Encounter != null &&
                    combatState.Encounter.Id != rs.Act.SecondBossEncounter.Id)
                {
                    isFinalAct3Boss = false;
                }
            }
        }
        catch { }

        IReadOnlyList<CardSnapshot>? clairvoyantDrawStream = null;
        IReadOnlyList<int>? clairvoyantRandomTargets = null;
        int clairvoyantDrawPileCount = -1;
        IClairvoyantRng? clairvoyantShuffleRng = null;
        IClairvoyantRng? clairvoyantCardSelectRng = null;
        Dictionary<string, IReadOnlyList<CardSnapshot>>? clairvoyantPotionGeneratedCards = null;
        CardSnapshot? clairvoyantInfernalBladeCard = null;
        IReadOnlyList<CardSnapshot>? clairvoyantStokeCards = null;
        if (clairvoyantMode)
        {
            const int MaxDrawStream = 18;
            clairvoyantDrawPileCount = pcs.DrawPile.Cards.Count;
            if (player.RunState?.Rng?.Shuffle != null)
            {
                clairvoyantShuffleRng = new Sts2ClairvoyantRng(
                    new MegaCrit.Sts2.Core.Random.Rng(player.RunState.Rng.Shuffle.ToSerializable()));
            }
            if (player.RunState?.Rng?.CombatCardSelection != null)
            {
                clairvoyantCardSelectRng = new Sts2ClairvoyantRng(
                    new MegaCrit.Sts2.Core.Random.Rng(player.RunState.Rng.CombatCardSelection.ToSerializable()));
            }

            clairvoyantDrawStream = BuildClairvoyantDrawStream(player, combatState, MaxDrawStream);

            try
            {
                var aliveOrigIndices = new List<int>();
                for (int ei = 0; ei < combatState.Enemies.Count; ei++)
                {
                    if (combatState.Enemies[ei].IsAlive) aliveOrigIndices.Add(ei);
                }
                if (aliveOrigIndices.Count >= 1 && player.RunState?.Rng?.CombatTargets != null)
                {
                    var clonedTargets = new MegaCrit.Sts2.Core.Random.Rng(player.RunState.Rng.CombatTargets.ToSerializable());
                    var predicted = new List<int>(16);
                    for (int k = 0; k < 16; k++)
                    {
                        int pickPos = clonedTargets.NextInt(0, aliveOrigIndices.Count);
                        predicted.Add(aliveOrigIndices[pickPos]);
                    }
                    clairvoyantRandomTargets = predicted;
                }
            }
            catch { }

            // Zero-side-effect preview for Attack/Skill/Power/Colorless Potions and InfernalBlade
            // NEVER calls CardFactory.GetDistinctForCombat or CombatState.CreateCard (which mutates CombatState via AddCard).
            if (player.RunState?.Rng?.CombatCardGeneration != null)
            {
                try
                {
                    var genRngState = player.RunState.Rng.CombatCardGeneration.ToSerializable();
                    var constraint = player.RunState.CardMultiplayerConstraint;
                    var unlockState = player.UnlockState;

                    List<CardSnapshot> PreviewDistinctCards(IEnumerable<CardModel> rawPool, int count, bool applyPlayerAtkMods)
                    {
                        var clonedGen = new MegaCrit.Sts2.Core.Random.Rng(genRngState);
                        var filtered = MegaCrit.Sts2.Core.Factories.CardFactory.FilterForCombat(
                            rawPool.Where(c => c.IsAllowedInRun(player.RunState)));
                        var picked = filtered.TakeRandom(count, clonedGen).ToList();
                        var res = new List<CardSnapshot>(picked.Count);
                        double weakMult = playerPowers.Weak > 0 ? 0.75 : 1.0;
                        foreach (CardModel cm in picked)
                        {
                            CardSnapshot s = ToCardSnapshot(cm, combatState: null, player: player, inHand: false, computeCombatStats: false);
                            int adjDmg = (applyPlayerAtkMods && s.BaseDamage > 0 && !s.DamageEqualsCurrentBlock)
                                ? Math.Max(0, (int)Math.Floor((s.BaseDamage + playerPowers.Strength) * weakMult))
                                : s.BaseDamage;
                            res.Add(s with
                            {
                                Cost = s.CostsX ? s.Cost : 0,
                                BaseCost = s.CostsX ? s.BaseCost : 0,
                                IsPlayable = !s.Dynamics.HasFlag(CardDynamics.Unplayable),
                                BaseDamage = adjDmg
                            });
                        }
                        return res;
                    }

                    var heldPotionIds = new HashSet<string>(
                        player.Potions.Where(p => p != null).Select(p => p.Id.Entry.ToUpperInvariant()),
                        StringComparer.OrdinalIgnoreCase);

                    if (heldPotionIds.Any(id => id is "ATTACK_POTION" or "SKILL_POTION" or "POWER_POTION" or "COLORLESS_POTION"))
                    {
                        clairvoyantPotionGeneratedCards = new Dictionary<string, IReadOnlyList<CardSnapshot>>(StringComparer.OrdinalIgnoreCase);
                        IEnumerable<CardModel> charPool = player.Character.CardPool.GetUnlockedCards(unlockState, constraint);
                        if (heldPotionIds.Contains("ATTACK_POTION"))
                        {
                            clairvoyantPotionGeneratedCards["ATTACK_POTION"] = PreviewDistinctCards(charPool.Where(c => c.Type == CardType.Attack), 3, applyPlayerAtkMods: true);
                        }
                        if (heldPotionIds.Contains("SKILL_POTION"))
                        {
                            clairvoyantPotionGeneratedCards["SKILL_POTION"] = PreviewDistinctCards(charPool.Where(c => c.Type == CardType.Skill), 3, applyPlayerAtkMods: false);
                        }
                        if (heldPotionIds.Contains("POWER_POTION"))
                        {
                            clairvoyantPotionGeneratedCards["POWER_POTION"] = PreviewDistinctCards(charPool.Where(c => c.Type == CardType.Power), 3, applyPlayerAtkMods: false);
                        }
                        if (heldPotionIds.Contains("COLORLESS_POTION"))
                        {
                            IEnumerable<CardModel> colorlessPool = ModelDb.CardPool<MegaCrit.Sts2.Core.Models.CardPools.ColorlessCardPool>()
                                .GetUnlockedCards(unlockState, constraint);
                            clairvoyantPotionGeneratedCards["COLORLESS_POTION"] = PreviewDistinctCards(colorlessPool, 3, applyPlayerAtkMods: true);
                        }
                    }

                    bool handHasInfernalBlade = pcs.Hand.Cards.Any(c =>
                        c.Id.Entry.Equals("INFERNAL_BLADE", StringComparison.OrdinalIgnoreCase));
                    if (handHasInfernalBlade)
                    {
                        IEnumerable<CardModel> atkPool = player.Character.CardPool
                            .GetUnlockedCards(unlockState, constraint)
                            .Where(c => c.Type == CardType.Attack);
                        clairvoyantInfernalBladeCard = PreviewDistinctCards(atkPool, 1, applyPlayerAtkMods: true).FirstOrDefault();
                    }

                    CardModel? stokeCard = pcs.Hand.Cards.FirstOrDefault(c =>
                        c.Id.Entry.Equals("STOKE", StringComparison.OrdinalIgnoreCase));
                    if (stokeCard != null)
                    {
                        int maxK = Math.Min(9, Math.Max(0, pcs.Hand.Cards.Count - 1));
                        if (maxK > 0)
                        {
                            var stokeRng = new MegaCrit.Sts2.Core.Random.Rng(genRngState);
                            var options = MegaCrit.Sts2.Core.Factories.CardFactory.FilterForCombat(
                                player.Character.CardPool.GetUnlockedCards(unlockState, constraint)
                                    .Where(c => c.IsAllowedInRun(player.RunState))).ToList();
                            if (options.Count > 0)
                            {
                                var stokeList = new List<CardSnapshot>(maxK);
                                double weakMult = playerPowers.Weak > 0 ? 0.75 : 1.0;
                                bool stokeUp = stokeCard.IsUpgraded;
                                for (int sk = 0; sk < maxK; sk++)
                                {
                                    CardModel? canonical = stokeRng.NextItem(options);
                                    if (canonical == null) continue;
                                    CardSnapshot s = ToCardSnapshot(canonical, combatState: null, player: player, inHand: false, computeCombatStats: false);
                                    int adjDmg = (s.BaseDamage > 0 && !s.DamageEqualsCurrentBlock)
                                        ? Math.Max(0, (int)Math.Floor((s.BaseDamage + (stokeUp ? s.UpgradeDamageDelta : 0) + playerPowers.Strength) * weakMult))
                                        : s.BaseDamage;
                                    int adjBlk = (s.EffectiveBlock > 0)
                                        ? Math.Max(0, (int)Math.Floor((s.EffectiveBlock + (stokeUp ? s.UpgradeBlockDelta : 0) + playerPowers.Dexterity) * (playerPowers.Frail > 0 ? 0.75 : 1.0)))
                                        : s.EffectiveBlock;
                                    int adjCost = s.CostsX ? s.Cost : Math.Max(0, (s.BaseCost >= 0 ? s.BaseCost : s.Cost) + (stokeUp ? s.UpgradeCostDelta : 0));
                                    stokeList.Add(s with
                                    {
                                        IsUpgraded = s.IsUpgraded || stokeUp,
                                        Cost = adjCost,
                                        BaseCost = adjCost,
                                        BaseDamage = adjDmg,
                                        EffectiveBlock = adjBlk,
                                        IsPlayable = !s.Dynamics.HasFlag(CardDynamics.Unplayable)
                                    });
                                }
                                clairvoyantStokeCards = stokeList;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        return new CombatSnapshot(
            EncounterId: encounterId,
            ActIndex: actIndex,
            Floor: floor,
            RoundNumber: combatState.RoundNumber,
            TurnNumber: pcs.TurnNumber,
            PlayerHp: playerCreature.CurrentHp,
            PlayerMaxHp: playerCreature.MaxHp,
            PlayerBlock: playerCreature.Block,
            Energy: pcs.Energy,
            MaxEnergy: pcs.MaxEnergy,
            Stars: pcs.Stars,
            BaseDrawPerTurn: CombatManager.baseHandDrawCount,
            PlayerPowers: playerPowers,
            Enemies: enemies,
            DrawPile: ReadPile(pcs.DrawPile),
            Hand: ReadPile(pcs.Hand, combatState, player, inHand: true),
            DiscardPile: ReadPile(pcs.DiscardPile),
            ExhaustPile: ReadPile(pcs.ExhaustPile),
            RoomTypeTag: roomTypeTag,
            Potions: ReadPotions(player),
            EncounterTitle: encounterTitle,
            CharacterTitle: charTitle,
            Relics: relics,
            AllPlayerPowers: ReadAllPowers(playerCreature),
            PostCombatHeal: postCombatHeal,
            MaxPotionSlots: maxPotionSlots,
            OstyHp: ostyHp,
            OstyMaxHp: ostyMaxHp,
            Orbs: orbs,
            OrbCapacity: orbCapacity,
            MapLookahead: mapLookahead,
            WuppyHp: wuppyHp,
            WuppyMaxHp: wuppyMaxHp,
            AscensionLevel: ascensionLevel,
            IsFinalAct3Boss: isFinalAct3Boss,
            ClairvoyantMode: clairvoyantMode,
            ClairvoyantDrawStream: clairvoyantDrawStream,
            ClairvoyantRandomTargetIndices: clairvoyantRandomTargets,
            ClairvoyantDrawPileCount: clairvoyantDrawPileCount,
            ClairvoyantShuffleRng: clairvoyantShuffleRng,
            ClairvoyantCardSelectRng: clairvoyantCardSelectRng,
            ClairvoyantPotionGeneratedCards: clairvoyantPotionGeneratedCards,
            ClairvoyantInfernalBladeCard: clairvoyantInfernalBladeCard,
            ClairvoyantStokeCards: clairvoyantStokeCards);
    }

    public static IReadOnlyList<CardSnapshot> BuildClairvoyantDrawStream(Player player, CombatState? combatState, int maxCards = 18)
    {
        var pcs = player.PlayerCombatState;
        if (pcs == null || maxCards <= 0) return Array.Empty<CardSnapshot>();

        var streamModels = new List<CardModel>(maxCards);
        try
        {
            foreach (CardModel cm in pcs.DrawPile.Cards)
            {
                if (streamModels.Count >= maxCards) break;
                streamModels.Add(cm);
            }
            if (streamModels.Count < maxCards && pcs.DiscardPile.Cards.Count > 0 && player.RunState?.Rng?.Shuffle != null)
            {
                var clonedShuffle = new MegaCrit.Sts2.Core.Random.Rng(player.RunState.Rng.Shuffle.ToSerializable());
                var discardCopy = pcs.DiscardPile.Cards.ToList();
                discardCopy.StableShuffle(clonedShuffle);
                foreach (CardModel cm in discardCopy)
                {
                    if (streamModels.Count >= maxCards) break;
                    streamModels.Add(cm);
                }
            }
            return streamModels
                .Select(cm => ToCardSnapshot(cm, combatState, player, inHand: false, computeCombatStats: true))
                .ToList();
        }
        catch
        {
            return Array.Empty<CardSnapshot>();
        }
    }

    private sealed class Sts2ClairvoyantRng : IClairvoyantRng
    {
        private readonly MegaCrit.Sts2.Core.Random.Rng _rng;

        public Sts2ClairvoyantRng(MegaCrit.Sts2.Core.Random.Rng rng)
        {
            _rng = rng;
        }

        public int NextInt(int minInclusive, int maxExclusive) => _rng.NextInt(minInclusive, maxExclusive);

        public IClairvoyantRng ForkForShuffle() =>
            new Sts2ClairvoyantRng(new MegaCrit.Sts2.Core.Random.Rng(_rng.NextUnsignedLong()));

        public IClairvoyantRng Clone() =>
            new Sts2ClairvoyantRng(new MegaCrit.Sts2.Core.Random.Rng(_rng.ToSerializable()));
    }

    private static string SummarizeNonAttackIntent(AbstractIntent intent) => intent switch
    {
        DefendIntent => "防",
        BuffIntent => "增",
        DebuffIntent => "减",
        CardDebuffIntent => "塞牌",
        StatusIntent => "塞牌",
        SleepIntent => "眠",
        StunIntent => "晕",
        SummonIntent => "召",
        HealIntent => "回血",
        EscapeIntent => "逃跑",
        DeathBlowIntent => "必杀",
        _ => ""
    };

    public static IReadOnlyList<OrbSnapshot> ReadOrbs(PlayerCombatState pcs, out int capacity)
    {
        capacity = 0;
        var list = new List<OrbSnapshot>();
        try
        {
            capacity = Math.Max(0, pcs.OrbQueue.Capacity);
            foreach (OrbModel orb in pcs.OrbQueue.Orbs)
            {
                string title;
                try { title = orb.Title.GetFormattedText(); } catch { title = orb.Id.Entry; }
                int passive = 0, evoke = 0;
                try { passive = (int)Math.Floor(orb.PassiveVal); } catch { }
                try { evoke = (int)Math.Floor(orb.EvokeVal); } catch { }
                list.Add(new OrbSnapshot(orb.Id.Entry, title, passive, evoke));
            }
        }
        catch { }
        return list;
    }

    public static MapLookaheadSnapshot? ReadMapLookahead(RunState? rs)
    {
        if (rs == null) return null;
        string bossName = ReadBossDisplayName(rs);
        int nearestElite = -1;
        int nearestRest = -1;
        int nearestShop = -1;
        bool immediateElite = false;
        bool immediateRest = false;

        try
        {
            MapPoint? cur = rs.CurrentMapPoint;
            if (cur != null && cur.Children.Count > 0)
            {
                var visited = new HashSet<MapPoint>();
                var queue = new Queue<(MapPoint Pt, int Depth)>();
                foreach (MapPoint child in cur.Children)
                {
                    if (visited.Add(child))
                    {
                        queue.Enqueue((child, 1));
                    }
                }

                while (queue.Count > 0)
                {
                    var (pt, depth) = queue.Dequeue();
                    if (depth > 3) continue;

                    if (pt.PointType == MapPointType.Elite)
                    {
                        if (nearestElite < 0 || depth < nearestElite) nearestElite = depth;
                        if (depth == 1) immediateElite = true;
                    }
                    else if (pt.PointType == MapPointType.RestSite)
                    {
                        if (nearestRest < 0 || depth < nearestRest) nearestRest = depth;
                        if (depth == 1) immediateRest = true;
                    }
                    else if (pt.PointType == MapPointType.Shop)
                    {
                        if (nearestShop < 0 || depth < nearestShop) nearestShop = depth;
                    }

                    if (depth < 3)
                    {
                        foreach (MapPoint next in pt.Children)
                        {
                            if (visited.Add(next))
                            {
                                queue.Enqueue((next, depth + 1));
                            }
                        }
                    }
                }
            }
        }
        catch { }

        return new MapLookaheadSnapshot(
            ActBossName: bossName,
            StepsToNearestElite: nearestElite,
            StepsToNearestRest: nearestRest,
            StepsToNearestShop: nearestShop,
            ImmediateNextCanBeElite: immediateElite,
            ImmediateNextCanBeRest: immediateRest);
    }

    public static string ReadBossId(RunState? rs)
    {
        if (rs == null) return string.Empty;
        try
        {
            return rs.Act?.BossEncounter?.Id.Entry ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string ReadBossDisplayName(RunState? rs)
    {
        if (rs == null) return "未知Boss";
        try
        {
            EncounterModel? boss = rs.Act?.BossEncounter;
            if (boss == null) return "未知Boss";
            string title = boss.Title.GetFormattedText();
            return string.IsNullOrWhiteSpace(title) ? boss.Id.Entry : title;
        }
        catch
        {
            try { return rs.Act?.BossEncounter?.Id.Entry ?? "未知Boss"; } catch { return "未知Boss"; }
        }
    }

    public static string ReadCharacterDisplayName(Player? player)
    {
        if (player == null) return "未知角色";
        try
        {
            string t = player.Character.Title.GetFormattedText();
            return string.IsNullOrWhiteSpace(t) ? player.Character.Id.Entry : t;
        }
        catch
        {
            return player.Character.Id.Entry;
        }
    }

    public static IReadOnlyList<RelicSnapshot> ReadRelics(Player? player)
    {
        if (player == null) return Array.Empty<RelicSnapshot>();
        var list = new List<RelicSnapshot>();
        try
        {
            foreach (RelicModel r in player.Relics)
            {
                string title;
                try { title = r.Title.GetFormattedText(); } catch { title = r.Id.Entry; }
                string desc = string.Empty;
                try { desc = CardTextSemanticParser.StripFormatting(r.DynamicDescription.GetFormattedText()); } catch { }
                int counter = -1;
                try { if (r.ShowCounter) counter = r.DisplayAmount; } catch { }
                list.Add(new RelicSnapshot(r.Id.Entry, title, desc, counter));
            }
        }
        catch { }
        return list;
    }

    public static int EstimatePostCombatHeal(IReadOnlyList<RelicSnapshot> relics, int currentHp = -1, int maxHp = -1)
        => CombatDamageCalculator.EstimatePostCombatHeal(relics, currentHp, maxHp);

    public static IReadOnlyList<PowerInfoSnapshot> ReadAllPowers(Creature creature)
    {
        var list = new List<PowerInfoSnapshot>();
        try
        {
            foreach (PowerModel p in creature.Powers)
            {
                string title;
                try { title = p.Title.GetFormattedText(); } catch { title = p.Id.Entry; }
                string desc = string.Empty;
                if (!Benchmark.BenchmarkConfig.IsEnabled)
                {
                    try
                    {
                        desc = CardTextSemanticParser.StripFormatting(p.GetDumbHoverTip().Description);
                    }
                    catch { }
                }

                list.Add(new PowerInfoSnapshot(
                    Id: p.Id.Entry,
                    Title: title,
                    Amount: p.DisplayAmount,
                    IsDebuff: p.TypeForCurrentAmount == PowerType.Debuff,
                    DescriptionText: desc));
            }
        }
        catch { }
        return list;
    }

    public static IReadOnlyList<PotionSnapshot> ReadPotions(Player player)
    {
        var list = new List<PotionSnapshot>();
        try
        {
            int maxHp = player.Creature.MaxHp;
            foreach (PotionModel p in player.Potions)
            {
                list.Add(ToPotionSnapshot(p, maxHp));
            }
        }
        catch { }

        return list;
    }

    public static PotionSnapshot ToPotionSnapshot(PotionModel p, int playerMaxHp = 0)
    {
        int effectiveMaxHp = playerMaxHp > 0 ? playerMaxHp : 80;
        if (playerMaxHp <= 0)
        {
            try
            {
                if (p.Owner?.Creature?.MaxHp > 0) effectiveMaxHp = p.Owner.Creature.MaxHp;
            }
            catch { }
        }
        string title;
        try { title = p.Title.GetFormattedText(); } catch { title = p.Id.Entry; }
        string desc;
        try { desc = CardTextSemanticParser.StripFormatting(p.DynamicDescription.GetFormattedText()); } catch { desc = string.Empty; }

        int dmg = 0, blk = 0, heal = 0, draw = 0, energy = 0, str = 0, dex = 0, vuln = 0, weak = 0;
        int strDown = 0, dmgRedPct = 0, thorns = 0;
        int plating = 0, regen = 0, ritual = 0, clarity = 0, buffer = 0, blockNextTurn = 0, radiance = 0;
        int poison = 0, generatesUpgradedShivs = 0;
        bool isAoE = p.TargetType == TargetType.AllEnemies || desc.Contains("所有敌人") || desc.ToLowerInvariant().Contains("all enemies");
        bool intangOrBuf = desc.Contains("无实体") || desc.Contains("缓冲") || desc.ToLowerInvariant().Contains("intangible") || desc.ToLowerInvariant().Contains("buffer");
        // Fix FLEX_POTION polarity bug: Self-targeted temporary buff potions say "回合结束时失去5点力量",
        // which MUST NOT be treated as enemy StrengthDown!
        bool isEnemyStrengthDebuff = p.TargetType is TargetType.AllEnemies or TargetType.AnyEnemy ||
                                     p.Id.Entry.Contains("SHACKLING", StringComparison.OrdinalIgnoreCase);

        try
        {
            foreach (DynamicVar dv in p.DynamicVars.Values)
            {
                int v = (int)Math.Floor(dv.BaseValue);
                switch (dv)
                {
                    case DamageVar: dmg = Math.Max(dmg, v); break;
                    case BlockVar: blk = Math.Max(blk, v); break;
                    case HealVar: heal = Math.Max(heal, v); break;
                    case CardsVar: draw = Math.Max(draw, v); break;
                    case EnergyVar: energy = Math.Max(energy, v); break;
                    case PowerVar<StrengthPower>:
                        if (isEnemyStrengthDebuff || v < 0)
                            strDown = Math.Max(strDown, Math.Abs(v));
                        else
                            str = Math.Max(str, v);
                        break;
                    case PowerVar<DexterityPower>: dex = Math.Max(dex, v); break;
                    case PowerVar<VulnerablePower>: vuln = Math.Max(vuln, v); break;
                    case PowerVar<WeakPower>: weak = Math.Max(weak, v); break;
                    case PowerVar<PoisonPower>: poison = Math.Max(poison, v); break;
                    case PowerVar<ThornsPower>: thorns = Math.Max(thorns, v); break;
                    case PowerVar<PlatingPower>: plating = Math.Max(plating, v); break;
                    case PowerVar<RadiancePower>: radiance = Math.Max(radiance, v); break;
                    case PowerVar<BufferPower>:
                        buffer = Math.Max(buffer, v);
                        intangOrBuf = true;
                        break;
                    case PowerVar<IntangiblePower>:
                        intangOrBuf = true;
                        break;
                    default:
                        if (string.Equals(dv.Name, "HealPercent", StringComparison.OrdinalIgnoreCase) && dv.BaseValue > 0)
                        {
                            int pctHeal = Math.Max(1, (int)Math.Floor(effectiveMaxHp * (double)dv.BaseValue / 100.0));
                            heal = Math.Max(heal, pctHeal);
                        }
                        else if (string.Equals(dv.Name, "DamageDecrease", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            dmgRedPct = Math.Max(dmgRedPct, v);
                        }
                        else if (string.Equals(dv.Name, "PlatingPower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            plating = Math.Max(plating, v);
                        }
                        else if (string.Equals(dv.Name, "RegenPower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            regen = Math.Max(regen, v);
                        }
                        else if (string.Equals(dv.Name, "RitualPower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            ritual = Math.Max(ritual, v);
                        }
                        else if (string.Equals(dv.Name, "ClarityPower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            clarity = Math.Max(clarity, v);
                        }
                        else if (string.Equals(dv.Name, "RadiancePower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            radiance = Math.Max(radiance, v);
                        }
                        else if (string.Equals(dv.Name, "BufferPower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            buffer = Math.Max(buffer, v);
                            intangOrBuf = true;
                        }
                        else if (string.Equals(dv.Name, "IntangiblePower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            intangOrBuf = true;
                        }
                        else if (string.Equals(dv.Name, "PoisonPower", StringComparison.OrdinalIgnoreCase) && v > 0)
                        {
                            poison = Math.Max(poison, v);
                        }
                        break;
                }
            }
        }
        catch { }

        string idUpper = p.Id.Entry.ToUpperInvariant();
        if (strDown == 0 && isEnemyStrengthDebuff)
        {
            int parsedDown = CardTextSemanticParser.Parse(desc).EstimatedStrengthDown;
            if (parsedDown > 0) strDown = parsedDown;
        }
        if (heal == 0 && idUpper == "BLOOD_POTION")
        {
            heal = Math.Max(1, (int)Math.Floor(effectiveMaxHp * 0.20));
        }
        if (dmgRedPct == 0 && idUpper.Contains("BEETLE_JUICE"))
        {
            dmgRedPct = 30;
        }
        if (thorns == 0 && (desc.Contains("荆棘") || desc.Contains("thorns", StringComparison.OrdinalIgnoreCase)))
        {
            var m = System.Text.RegularExpressions.Regex.Match(desc, @"(\d+)\s*点?\s*(?:荆棘|thorns)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            thorns = m.Success && int.TryParse(m.Groups[1].Value, out int tv) ? tv : 3;
        }
        if (plating == 0 && idUpper.Contains("HEART_OF_IRON"))
        {
            plating = 7;
        }
        if (regen == 0 && idUpper.Contains("REGEN_POTION"))
        {
            regen = 5;
        }
        if (ritual == 0 && idUpper.Contains("MAZALETHS_GIFT"))
        {
            ritual = 1;
        }
        if (clarity == 0 && idUpper.Contains("CLARITY"))
        {
            clarity = 3;
            if (draw == 0) draw = 1;
        }
        if (buffer == 0 && idUpper.Contains("LUCKY_TONIC"))
        {
            buffer = 1;
            intangOrBuf = true;
        }
        if (idUpper.Contains("SHIP_IN_A_BOTTLE"))
        {
            blockNextTurn = blk > 0 ? blk : 10;
        }
        if (radiance == 0 && idUpper.Contains("RADIANT_TINCTURE"))
        {
            radiance = 3;
        }
        if (idUpper == "CUNNING_POTION")
        {
            generatesUpgradedShivs = Math.Max(3, draw);
            draw = 0;
        }

        bool activeUsable = p.Usage is PotionUsage.CombatOnly or PotionUsage.AnyTime;
        bool isAuto = p.Usage == PotionUsage.Automatic;

        return new PotionSnapshot(
            Id: p.Id.Entry,
            Title: title,
            DescriptionText: desc,
            IsActiveUsable: activeUsable,
            IsAutomatic: isAuto,
            IsAoE: isAoE,
            Damage: dmg,
            Block: blk,
            Heal: heal,
            Draw: draw,
            Energy: energy,
            Strength: str,
            Dexterity: dex,
            Vulnerable: vuln,
            Weak: weak,
            GrantsIntangibleOrBuffer: intangOrBuf,
            Rarity: p.Rarity.ToString(),
            StrengthDown: strDown,
            DamageReductionPercent: dmgRedPct,
            Thorns: thorns,
            Plating: plating,
            Regen: regen,
            Ritual: ritual,
            Clarity: clarity,
            Buffer: buffer,
            BlockNextTurn: blockNextTurn,
            Radiance: radiance,
            Poison: poison,
            GeneratesUpgradedShivs: generatesUpgradedShivs);
    }

    private static PlayerDefensePowers ReadPlayerPowers(Creature c, PlayerCombatState pcs, CombatState combatState)
    {
        int frostBlock = 0;
        try
        {
            foreach (OrbModel orb in pcs.OrbQueue.Orbs)
            {
                if (orb is FrostOrb frost)
                {
                    frostBlock += Math.Max(0, (int)Math.Floor(frost.PassiveVal));
                }
            }
        }
        catch { }

        int freeCardStacks = 0;
        try
        {
            foreach (PowerModel p in c.Powers)
            {
                string pid = p.Id.Entry.ToUpperInvariant();
                if (pid.Contains("VOID_FORM"))
                {
                    freeCardStacks = Math.Max(freeCardStacks, Math.Max(0, p.DisplayAmount));
                }
            }
        }
        catch { }

        bool hasFiddle = false;
        bool paelsLegionReady = false;
        bool hasPaperPhrog = false;
        bool hasPaperKrane = false;
        try
        {
            if (c.Player != null)
            {
                hasFiddle = c.Player.Relics.Any(r => r is MegaCrit.Sts2.Core.Models.Relics.Fiddle);
                paelsLegionReady = c.Player.Relics.OfType<MegaCrit.Sts2.Core.Models.Relics.PaelsLegion>()
                    .Any(r => !r.IsCanonical && r.DisplayAmount <= 0);
                hasPaperPhrog = c.Player.Relics.Any(r => r is MegaCrit.Sts2.Core.Models.Relics.PaperPhrog);
                hasPaperKrane = c.Player.Relics.Any(r => r is MegaCrit.Sts2.Core.Models.Relics.PaperKrane);
            }
        }
        catch { }

        int surroundedFacing = 0;
        try
        {
            if (c.GetPower<SurroundedPower>() is SurroundedPower sur)
            {
                surroundedFacing = sur.Facing == SurroundedPower.Direction.Left ? -1 : 1;
            }
        }
        catch { }

        int cardPlayLimitRemaining = -1;
        try
        {
            if (c.GetPower<SlothPower>() is SlothPower sloth)
            {
                int rem = Math.Max(0, sloth.Amount - sloth.DisplayAmount);
                cardPlayLimitRemaining = cardPlayLimitRemaining < 0 ? rem : Math.Min(cardPlayLimitRemaining, rem);
            }
            if (c.HasPower<RingingPower>())
            {
                int played = CombatManager.Instance.History.CardPlaysStarted
                    .Count(e => e.Actor == c && e.HappenedThisTurn(combatState));
                int rem = Math.Max(0, 1 - played);
                cardPlayLimitRemaining = cardPlayLimitRemaining < 0 ? rem : Math.Min(cardPlayLimitRemaining, rem);
            }
        }
        catch { }

        int echoFormRemaining = 0;
        try
        {
            if (c.GetPower<EchoFormPower>() is EchoFormPower echo)
            {
                int started = CombatManager.Instance.History.CardPlaysStarted
                    .Count(e => e.Actor == c && e.CardPlay.IsFirstInSeries && e.HappenedThisTurn(combatState));
                echoFormRemaining = Math.Max(0, echo.Amount - started);
            }
        }
        catch { }

        double vulnMult = 1.5 + (hasPaperPhrog ? 0.25 : 0.0) + SafePowerAmount<CrueltyPower>(c) / 100.0;
        double enemyWeakMult = 0.75 - (hasPaperKrane ? 0.15 : 0.0);

        int unmovableRemaining = 0;
        try
        {
            if (c.GetPower<UnmovablePower>() is UnmovablePower unmov && unmov.Amount > 0)
            {
                int used = CombatManager.Instance.History.Entries.OfType<BlockGainedEntry>()
                    .Where(e => e.HappenedThisTurn(combatState) && e.CardPlay != null &&
                                e.CardPlay.Player.Creature == c && e.Props.IsCardOrMonsterMove())
                    .DistinctBy(e => e.CardPlay)
                    .Count();
                unmovableRemaining = Math.Max(0, unmov.Amount - used);
            }
        }
        catch { }

        int crimsonMantleSelfDmg = 0;
        try
        {
            if (c.GetPower<CrimsonMantlePower>() is CrimsonMantlePower cm)
            {
                crimsonMantleSelfDmg = Math.Max(1, cm.DynamicVars["SelfDamage"].IntValue);
            }
        }
        catch
        {
            if (c.HasPower<CrimsonMantlePower>()) crimsonMantleSelfDmg = 1;
        }

        int constrict = 0;
        int constrictApplierIndex = -1;
        try
        {
            if (c.GetPower<ConstrictPower>() is ConstrictPower cp && cp.Amount > 0)
            {
                constrict = cp.Amount;
                if (cp.Applier != null)
                {
                    for (int ei = 0; ei < combatState.Enemies.Count; ei++)
                    {
                        if (combatState.Enemies[ei] == cp.Applier)
                        {
                            constrictApplierIndex = ei;
                            break;
                        }
                    }
                }
            }
        }
        catch { }

        bool phantomBladesUsedThisTurn = false;
        int priorAttacksThisTurn = 0;
        try
        {
            phantomBladesUsedThisTurn = CombatManager.Instance.History.CardPlaysFinished.Any(e =>
                e.HappenedThisTurn(combatState) &&
                e.CardPlay.Card.Tags.Contains(CardTag.Shiv) &&
                e.CardPlay.Player == c.Player);
            priorAttacksThisTurn = CombatManager.Instance.History.CardPlaysFinished.Count(e =>
                e.HappenedThisTurn(combatState) &&
                e.CardPlay.Card.Type == CardType.Attack &&
                e.CardPlay.Player == c.Player);
        }
        catch { }

        int tempDexterity = 0;
        try
        {
            tempDexterity = c.Powers
                .OfType<TemporaryDexterityPower>()
                .Where(p => p.Type == PowerType.Buff)
                .Sum(p => Math.Max(0, p.Amount));
        }
        catch { }

        return new PlayerDefensePowers(
            Plating: SafePowerAmount<PlatingPower>(c),
            FrostOrbBlock: frostBlock,
            Disintegration: SafePowerAmount<DisintegrationPower>(c),
            Buffer: SafePowerAmount<BufferPower>(c),
            Intangible: SafePowerAmount<IntangiblePower>(c),
            Strength: SafePowerAmount<StrengthPower>(c),
            Dexterity: SafePowerAmount<DexterityPower>(c),
            Weak: SafePowerAmount<WeakPower>(c),
            Frail: SafePowerAmount<FrailPower>(c),
            NoBlock: c.HasPower<NoBlockPower>(),
            RetainsBlock: c.HasPower<BarricadePower>() || c.HasPower<BlurPower>(),
            FreeAttackStacks: SafePowerAmount<FreeAttackPower>(c),
            FreeCardStacks: freeCardStacks,
            NoDraw: c.HasPower<NoDrawPower>() || hasFiddle,
            SurroundedFacing: surroundedFacing,
            CardPlayLimitRemaining: cardPlayLimitRemaining,
            SmoggyActive: c.HasPower<SmoggyPower>(),
            PaelsLegionReady: paelsLegionReady,
            HasColossus: c.HasPower<ColossusPower>(),
            VulnerableDamageMult: vulnMult,
            EnemyWeakDamageMult: enemyWeakMult,
            EchoFormRemaining: echoFormRemaining,
            FlameBarrier: SafePowerAmount<FlameBarrierPower>(c),
            UnmovableRemaining: unmovableRemaining,
            Artifact: SafePowerAmount<ArtifactPower>(c),
            HasTheGambit: c.HasPower<TheGambitPower>(),
            Vulnerable: SafePowerAmount<VulnerablePower>(c),
            CrimsonMantleSelfDamage: crimsonMantleSelfDmg,
            Constrict: constrict,
            ConstrictApplierIndex: constrictApplierIndex,
            DarkEmbrace: SafePowerAmount<DarkEmbracePower>(c),
            ViciousDraw: SafePowerAmount<ViciousPower>(c),
            Accelerant: SafePowerAmount<AccelerantPower>(c),
            Accuracy: SafePowerAmount<AccuracyPower>(c),
            PhantomBlades: SafePowerAmount<PhantomBladesPower>(c),
            PhantomBladesUsedThisTurn: phantomBladesUsedThisTurn,
            HasFanOfKnives: c.HasPower<FanOfKnivesPower>(),
            Envenom: SafePowerAmount<EnvenomPower>(c),
            CorrosiveWave: SafePowerAmount<CorrosiveWavePower>(c),
            ShadowmeldStacks: SafePowerAmount<ShadowmeldPower>(c),
            BurstStacks: SafePowerAmount<BurstPower>(c),
            FreeSkillStacks: SafePowerAmount<FreeSkillPower>(c),
            TrackingPercent: SafePowerAmount<TrackingPower>(c),
            Speedster: SafePowerAmount<SpeedsterPower>(c),
            SerpentForm: SafePowerAmount<SerpentFormPower>(c),
            HasWellLaidPlans: c.HasPower<WellLaidPlansPower>(),
            RetainHandTurns: SafePowerAmount<RetainHandPower>(c),
            BlockNextTurn: SafePowerAmount<BlockNextTurnPower>(c),
            EnergyNextTurn: SafePowerAmount<EnergyNextTurnPower>(c),
            DrawNextTurn: SafePowerAmount<DrawCardsNextTurnPower>(c),
            DoubleDamageTurns: SafePowerAmount<DoubleDamagePower>(c),
            TempDexterity: tempDexterity,
            PriorAttacksThisTurn: priorAttacksThisTurn,
            Regen: SafePowerAmount<RegenPower>(c));
    }

    public static bool TryReadWuppyRelicHp(Player? player, out int currentHp, out int maxHp, out string title)
    {
        currentHp = 0;
        maxHp = 0;
        title = "瓦皮";
        if (player == null) return false;
        try
        {
            foreach (RelicModel r in player.Relics)
            {
                if (r is MegaCrit.Sts2.Core.Models.Relics.Wuppy wuppy)
                {
                    currentHp = Math.Max(0, wuppy.CurrentHp);
                    maxHp = Math.Max(1, wuppy.MaxHp);
                    try { title = wuppy.Title.GetFormattedText(); } catch { title = "瓦皮"; }
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Converts a live EventOption into an EventOptionSnapshot, extracting BOTH offered and sacrificed relics
    /// when inside RelicTrader (遗物交换商) so EventAnalyzer can evaluate net trade value.
    /// </summary>
    public static EventOptionSnapshot ToEventOptionSnapshot(EventModel eventModel, EventOption opt, int index)
    {
        string title = SafeFormat(() => opt.Title.GetFormattedText(), $"选项 {index + 1}");
        string desc = SafeFormat(() => opt.Description.GetFormattedText(), string.Empty);
        string? relicId = opt.Relic?.Id.Entry;
        string? relicTitle = opt.Relic != null ? SafeFormat(() => opt.Relic.Title.GetFormattedText(), opt.Relic.Id.Entry) : null;
        string? rawRelicDesc = opt.Relic != null ? SafeFormat(() => opt.Relic.DynamicDescription.GetFormattedText(), string.Empty) : null;
        string? lostRelicId = null;
        string? lostRelicTitle = null;
        string? lostRelicDesc = null;
        string? lostPotionId = null;
        string? lostPotionTitle = null;
        string clairvoyantPreview = string.Empty;
        bool clairvoyantActive = Benchmark.BenchmarkConfig.IsEnabled
            ? Benchmark.BenchmarkConfig.ClairvoyantMode
            : ModSettingsStore.Instance.EnableClairvoyantLookahead;

        try
        {
            if (clairvoyantActive && eventModel is MegaCrit.Sts2.Core.Models.Events.TinkerTime && !opt.IsProceed && !opt.IsLocked && eventModel.Rng != null)
            {
                string keyUp = (opt.TextKey ?? string.Empty).ToUpperInvariant();
                MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect[]? riderPool = null;
                if (keyUp.Contains("CHOOSE_CARD_TYPE.OPTIONS.ATTACK"))
                {
                    riderPool = new[]
                    {
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Sapping,
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Violence,
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Choking
                    };
                }
                else if (keyUp.Contains("CHOOSE_CARD_TYPE.OPTIONS.SKILL"))
                {
                    riderPool = new[]
                    {
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Energized,
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Wisdom,
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Chaos
                    };
                }
                else if (keyUp.Contains("CHOOSE_CARD_TYPE.OPTIONS.POWER"))
                {
                    riderPool = new[]
                    {
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Expertise,
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Curious,
                        MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Improvement
                    };
                }

                if (riderPool != null)
                {
                    var clonedRng = new MegaCrit.Sts2.Core.Random.Rng(eventModel.Rng.ToSerializable());
                    var picked = riderPool.TakeRandom(2, clonedRng)
                        .Select(r => r switch
                        {
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Sapping => "虚弱易伤",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Violence => "三段",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Choking => "窒息",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Energized => "+2费",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Wisdom => "抽3",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Chaos => "混沌",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Expertise => "+2力敏",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Curious => "减1费",
                            MegaCrit.Sts2.Core.Models.Events.TinkerTime.RiderEffect.Improvement => "升级",
                            _ => r.ToString()
                        });
                    clairvoyantPreview = $"[辉眼: 词条可选 {string.Join(" / ", picked)}]";
                }
            }

            if (eventModel is MegaCrit.Sts2.Core.Models.Events.RelicTrader trader && !opt.IsProceed && !opt.IsLocked)
            {
                int tradeIdx = index;
                string keyUpper = (opt.TextKey ?? string.Empty).ToUpperInvariant();
                if (keyUpper.Contains("TOP")) tradeIdx = 0;
                else if (keyUpper.Contains("MIDDLE")) tradeIdx = 1;
                else if (keyUpper.Contains("BOTTOM")) tradeIdx = 2;

                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var ownedList = typeof(MegaCrit.Sts2.Core.Models.Events.RelicTrader).GetField("_ownedRelics", flags)?.GetValue(trader) as IReadOnlyList<RelicModel>
                                ?? typeof(MegaCrit.Sts2.Core.Models.Events.RelicTrader).GetProperty("OwnedRelics", flags)?.GetValue(trader) as IReadOnlyList<RelicModel>;
                var newList = typeof(MegaCrit.Sts2.Core.Models.Events.RelicTrader).GetField("_newRelics", flags)?.GetValue(trader) as IReadOnlyList<RelicModel>
                              ?? typeof(MegaCrit.Sts2.Core.Models.Events.RelicTrader).GetProperty("NewRelics", flags)?.GetValue(trader) as IReadOnlyList<RelicModel>;

                if (ownedList != null && newList != null && tradeIdx >= 0 && tradeIdx < ownedList.Count && tradeIdx < newList.Count)
                {
                    RelicModel owned = ownedList[tradeIdx];
                    RelicModel gained = newList[tradeIdx];
                    lostRelicId = owned.Id.Entry;
                    lostRelicTitle = SafeFormat(() => owned.Title.GetFormattedText(), owned.Id.Entry);
                    lostRelicDesc = SafeFormat(() => owned.DynamicDescription.GetFormattedText(), string.Empty);
                    relicId = gained.Id.Entry;
                    relicTitle = SafeFormat(() => gained.Title.GetFormattedText(), gained.Id.Entry);
                    rawRelicDesc = SafeFormat(() => gained.DynamicDescription.GetFormattedText(), string.Empty);
                }
            }
            else if (eventModel is MegaCrit.Sts2.Core.Models.Events.RanwidTheElder ranwid && !opt.IsProceed && !opt.IsLocked && ranwid.Owner != null)
            {
                string keyUpper = (opt.TextKey ?? string.Empty).ToUpperInvariant();
                if (keyUpper.Contains("RELIC") && !keyUpper.Contains("LOCKED"))
                {
                    string targetRelicName = (ranwid.DynamicVars["Relic"] as StringVar)?.StringValue ?? string.Empty;
                    RelicModel? match = ranwid.Owner.Relics.FirstOrDefault(r =>
                    {
                        string rt = SafeFormat(() => r.Title.GetFormattedText(), r.Id.Entry);
                        return (!string.IsNullOrEmpty(targetRelicName) && string.Equals(rt, targetRelicName, StringComparison.OrdinalIgnoreCase)) ||
                               (!string.IsNullOrEmpty(rt) && title.Contains(rt, StringComparison.OrdinalIgnoreCase));
                    });
                    if (match != null)
                    {
                        lostRelicId = match.Id.Entry;
                        lostRelicTitle = SafeFormat(() => match.Title.GetFormattedText(), match.Id.Entry);
                        lostRelicDesc = SafeFormat(() => match.DynamicDescription.GetFormattedText(), string.Empty);
                    }
                }
                else if (keyUpper.Contains("POTION") && !keyUpper.Contains("LOCKED"))
                {
                    string targetPotName = (ranwid.DynamicVars["Potion"] as StringVar)?.StringValue ?? string.Empty;
                    PotionModel? match = ranwid.Owner.Potions.FirstOrDefault(p =>
                    {
                        string pt = SafeFormat(() => p.Title.GetFormattedText(), p.Id.Entry);
                        return (!string.IsNullOrEmpty(targetPotName) && string.Equals(pt, targetPotName, StringComparison.OrdinalIgnoreCase)) ||
                               (!string.IsNullOrEmpty(pt) && title.Contains(pt, StringComparison.OrdinalIgnoreCase));
                    });
                    if (match != null)
                    {
                        lostPotionId = match.Id.Entry;
                        lostPotionTitle = SafeFormat(() => match.Title.GetFormattedText(), match.Id.Entry);
                    }
                }
            }
        }
        catch { }

        return new EventOptionSnapshot(
            Index: index,
            Title: title,
            Description: desc,
            IsLocked: opt.IsLocked,
            IsProceed: opt.IsProceed,
            RelicId: relicId,
            RawRelicDescription: rawRelicDesc,
            RelicTitle: relicTitle,
            LostRelicId: lostRelicId,
            LostRelicTitle: lostRelicTitle,
            LostRelicDescription: lostRelicDesc,
            LostPotionId: lostPotionId,
            LostPotionTitle: lostPotionTitle,
            TextKey: opt.TextKey ?? string.Empty,
            ClairvoyantPreview: clairvoyantPreview);
    }

    private static string SafeFormat(Func<string> getter, string fallback)
    {
        try
        {
            string s = getter();
            return string.IsNullOrWhiteSpace(s) ? fallback : s;
        }
        catch
        {
            return fallback;
        }
    }

    private static int SafePowerAmount<T>(Creature c) where T : PowerModel
    {
        try
        {
            return c.GetPowerAmount<T>();
        }
        catch
        {
            return 0;
        }
    }
}
