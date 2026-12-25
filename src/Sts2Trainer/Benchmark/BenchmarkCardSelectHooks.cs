using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.AutoSlay;
using MegaCrit.Sts2.Core.AutoSlay.Helpers;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.State;

namespace Sts2Trainer.Benchmark;

public enum CardSelectIntent
{
    Unknown,
    UpgradeDeck,
    RemoveOrTransformDeck,
    EnchantDeck,
    UpgradeHand,
    ExhaustHand,
    DiscardHand,
    FetchFromCombatPile,
    ChooseGeneratedCard
}

/// <summary>
/// Eliminates the 100%-random AutoSlayCardSelector.GetSelectedCards shuffle across ALL in-combat and out-of-combat
/// card selections (Campfire Smith, Shop Removal, Event Transform/Enchant, Headbutt, Armaments, Burning Pact, Brand, True Grit, Potions).
/// </summary>
[HarmonyPatch]
public static class BenchmarkCardSelectHooks
{
    private static CardSelectIntent _pendingIntent = CardSelectIntent.Unknown;
    private static string _pendingSourceId = string.Empty;

    private static void SetIntent(CardSelectIntent intent, string sourceId = "")
    {
        if (!BenchmarkConfig.IsEnabled) return;
        _pendingIntent = intent;
        _pendingSourceId = sourceId;
    }

    private static CardSelectIntent ClassifyPrefs(CardSelectorPrefs prefs, CardSelectIntent fallback)
    {
        string key = string.Empty;
        try { key = prefs.Prompt.LocEntryKey ?? string.Empty; } catch { }
        string text = string.Empty;
        try { text = prefs.Prompt.GetFormattedText() ?? string.Empty; } catch { }
        string combined = $"{key} {text}".ToUpperInvariant();

        if (combined.Contains("UPGRADE") || combined.Contains("升级")) return CardSelectIntent.UpgradeDeck;
        if (combined.Contains("REMOVE") || combined.Contains("TRANSFORM") || combined.Contains("ABSORB") ||
            combined.Contains("移除") || combined.Contains("变化") || combined.Contains("转化"))
            return CardSelectIntent.RemoveOrTransformDeck;
        if (combined.Contains("ENCHANT") || combined.Contains("附魔")) return CardSelectIntent.EnchantDeck;
        if (combined.Contains("EXHAUST") || combined.Contains("消耗")) return CardSelectIntent.ExhaustHand;
        if (combined.Contains("DISCARD") || combined.Contains("丢弃") || combined.Contains("弃置")) return CardSelectIntent.DiscardHand;

        return fallback;
    }

    // --- CardSelectCmd Intent Tagging Prefixes ---

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromDeckForUpgrade))]
    [HarmonyPrefix]
    public static void BeforeDeckUpgrade() => SetIntent(CardSelectIntent.UpgradeDeck);

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromDeckForTransformation))]
    [HarmonyPrefix]
    public static void BeforeDeckTransform() => SetIntent(CardSelectIntent.RemoveOrTransformDeck);

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromDeckGeneric))]
    [HarmonyPrefix]
    public static void BeforeDeckGeneric(CardSelectorPrefs prefs) =>
        SetIntent(ClassifyPrefs(prefs, CardSelectIntent.RemoveOrTransformDeck));

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromSimpleGrid))]
    [HarmonyPrefix]
    public static void BeforeSimpleGrid(CardSelectorPrefs prefs) =>
        SetIntent(ClassifyPrefs(prefs, CombatManager.Instance.IsInProgress ? CardSelectIntent.FetchFromCombatPile : CardSelectIntent.RemoveOrTransformDeck));

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromHandForUpgrade))]
    [HarmonyPrefix]
    public static void BeforeHandUpgrade(AbstractModel source) =>
        SetIntent(CardSelectIntent.UpgradeHand, source?.Id.Entry ?? "");

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromHandForDiscard))]
    [HarmonyPrefix]
    public static void BeforeHandDiscard(AbstractModel source) =>
        SetIntent(CardSelectIntent.DiscardHand, source?.Id.Entry ?? "");

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromHand))]
    [HarmonyPrefix]
    public static void BeforeFromHand(CardSelectorPrefs prefs, AbstractModel source)
    {
        string src = source?.Id.Entry ?? "";
        CardSelectIntent fallback = src.ToUpperInvariant() is "WARCRY" or "SETUP"
            ? CardSelectIntent.FetchFromCombatPile
            : CardSelectIntent.ExhaustHand;
        SetIntent(ClassifyPrefs(prefs, fallback), src);
    }

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromCombatPile),
        new[] { typeof(PlayerChoiceContext), typeof(CardPile), typeof(Player), typeof(CardSelectorPrefs), typeof(Func<CardModel, bool>) })]
    [HarmonyPrefix]
    public static void BeforeFromCombatPile5(CardPile pile, CardSelectorPrefs prefs) =>
        SetIntent(ClassifyPrefs(prefs, CardSelectIntent.FetchFromCombatPile), pile?.Type.ToString() ?? "");

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromCombatPile),
        new[] { typeof(PlayerChoiceContext), typeof(CardPile), typeof(Player), typeof(CardSelectorPrefs) })]
    [HarmonyPrefix]
    public static void BeforeFromCombatPile4(CardPile pile, CardSelectorPrefs prefs) =>
        SetIntent(ClassifyPrefs(prefs, CardSelectIntent.FetchFromCombatPile), pile?.Type.ToString() ?? "");

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromChooseACardScreen))]
    [HarmonyPrefix]
    public static void BeforeChooseACardScreen() =>
        SetIntent(CardSelectIntent.ChooseGeneratedCard);

    // --- Deterministic High-IQ Replacement for AutoSlayCardSelector.GetSelectedCards ---

    [HarmonyPatch(typeof(AutoSlayCardSelector), nameof(AutoSlayCardSelector.GetSelectedCards))]
    [HarmonyPrefix]
    public static bool BeforeGetSelectedCards(
        IEnumerable<CardModel> options,
        int minSelect,
        int maxSelect,
        ref Task<IEnumerable<CardModel>> __result)
    {
        if (!BenchmarkConfig.IsEnabled) return true;

        CardSelectIntent intent = _pendingIntent;
        string sourceId = _pendingSourceId;
        _pendingIntent = CardSelectIntent.Unknown;
        _pendingSourceId = string.Empty;

        List<CardModel> list = options.ToList();
        if (list.Count == 0)
        {
            __result = Task.FromResult<IEnumerable<CardModel>>(Array.Empty<CardModel>());
            return false;
        }

        // Fallback inference if called via an overload we didn't tag
        if (intent == CardSelectIntent.Unknown)
        {
            intent = CombatManager.Instance.IsInProgress
                ? CardSelectIntent.FetchFromCombatPile
                : (list.All(c => c.IsUpgradable) ? CardSelectIntent.UpgradeDeck : CardSelectIntent.RemoveOrTransformDeck);
        }

        CombatState? cs = CombatManager.Instance.IsInProgress ? CombatManager.Instance.DebugOnlyGetState() : null;
        Player? player = StateReader.GetLocalPlayer(cs);

        // Determine how many cards to pick:
        // For mandatory or strictly beneficial prompts (Upgrade, Fetch, ChooseGenerated), pick maxSelect (or 1 for ChooseGenerated unless skip desired).
        // For ExhaustHand (e.g. Purity optional up to N), only exhaust cards with positive exhaust score when minSelect == 0!
        int targetCount = Math.Min(maxSelect, list.Count);
        if (targetCount < minSelect) targetCount = Math.Min(minSelect, list.Count);

        List<(CardModel Card, CardSnapshot Snap, double Score)> scored = list
            .Select(c =>
            {
                CardSnapshot snap = StateReader.ToCardSnapshot(c, cs, player, inHand: cs != null);
                double sc = ScoreForIntent(snap, intent, cs, player);
                return (Card: c, Snap: snap, Score: sc);
            })
            .OrderByDescending(x => x.Score)
            .ToList();

        List<CardModel> chosen;
        if (intent == CardSelectIntent.ExhaustHand && minSelect < targetCount)
        {
            // Optional multi-exhaust (e.g. Purity): take required minSelect, plus any extra garbage cards (Status/Curse/Basic Strike) scoring >= 55
            chosen = scored
                .Where((x, idx) => idx < minSelect || x.Score >= 55.0)
                .Take(targetCount)
                .Select(x => x.Card)
                .ToList();
        }
        else if (intent == CardSelectIntent.RemoveOrTransformDeck && minSelect < targetCount)
        {
            // Optional multi-removal/transform: only remove/transform cards actually worth removing (score >= 45) beyond minSelect
            chosen = scored
                .Where((x, idx) => idx < minSelect || x.Score >= 45.0)
                .Take(targetCount)
                .Select(x => x.Card)
                .ToList();
        }
        else
        {
            chosen = scored.Take(targetCount).Select(x => x.Card).ToList();
        }

        string pickedNames = string.Join(",", chosen.Select(c => c.Id.Entry));
        AutoSlayLog.Info($"[Bench.Select] intent={intent} src={sourceId} picked=[{pickedNames}]");
        __result = Task.FromResult<IEnumerable<CardModel>>(chosen);
        return false;
    }

    private static double ScoreForIntent(CardSnapshot c, CardSelectIntent intent, CombatState? cs, Player? player)
    {
        switch (intent)
        {
            case CardSelectIntent.UpgradeDeck:
                return RestSiteAnalyzer.ScoreCardForUpgrade(c);

            case CardSelectIntent.RemoveOrTransformDeck:
                return ShopAnalyzer.ScoreCardForRemoval(c);

            case CardSelectIntent.EnchantDeck:
                if (c.Category is CardCategory.Status or CardCategory.Curse) return -100.0;
                if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
                    c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return 5.0;
                return 40.0 + c.BaseDamage * Math.Max(1, c.Hits) * 1.2 + c.EffectiveBlock * 1.2 + (c.DrawAmount * 8.0);

            case CardSelectIntent.UpgradeHand:
            {
                if (c.IsUpgraded || c.Category is CardCategory.Status or CardCategory.Curse) return -100.0;
                double costSaved = c.UpgradeCostDelta < 0 ? (-c.UpgradeCostDelta) * 14.0 : 0.0;
                bool incomingThreat = cs != null && cs.Enemies.Any(e => e.IsAlive);
                double blkWeight = incomingThreat ? 2.2 : 1.2;
                return costSaved + c.UpgradeDamageDelta * Math.Max(1, c.Hits) * 1.8 + c.UpgradeBlockDelta * blkWeight +
                       RestSiteAnalyzer.ScoreCardForUpgrade(c) * 0.35;
            }

            case CardSelectIntent.ExhaustHand:
            {
                // Highest priority to burn: end-of-turn damaging Status/Curses (Beckon, Regret, Burn, Toxic, Doubt, Normality)
                if (c.EndOfTurnSelfHpLoss > 0 || c.EndOfTurnLoseHpPerHandCard || c.MaxCardsPerTurnWhileInHand > 0) return 150.0;
                if (c.EndOfTurnSelfDamage > 0 || c.EndOfTurnDebuffPenalty > 0) return 135.0;
                if (c.Category is CardCategory.Status or CardCategory.Curse) return 120.0;
                if (c.Dynamics.HasFlag(CardDynamics.Unplayable)) return 105.0;
                // Unaffordable cards this turn or basic Strikes/Defends
                int energyNow = player?.PlayerCombatState?.Energy ?? 0;
                bool unaffordable = !c.CostsX && c.Cost > energyNow;
                if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return (c.IsUpgraded ? 62.0 : 78.0) + (unaffordable ? 10.0 : 0.0);
                if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return (c.IsUpgraded ? 56.0 : 72.0) + (unaffordable ? 10.0 : 0.0);
                if (c.RandomAutoPlayTopDeckAndExhaust) return 68.0; // Happy to burn Havoc as fodder!
                if (c.Category == CardCategory.Power) return 5.0;
                return (unaffordable ? 35.0 : 18.0) - c.DrawAmount * 6.0;
            }

            case CardSelectIntent.DiscardHand:
            {
                // Sly cards trigger FOR FREE when discarded!
                if (c.Roles.HasFlag(CardRoles.Sly)) return 160.0;
                if (c.EndOfTurnSelfHpLoss > 0 || c.EndOfTurnLoseHpPerHandCard || c.EndOfTurnSelfDamage > 0) return 140.0;
                if (c.Category is CardCategory.Status or CardCategory.Curse) return 115.0;
                int energyNow = player?.PlayerCombatState?.Energy ?? 0;
                if (!c.CostsX && c.Cost > energyNow) return 85.0;
                if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return 65.0;
                if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return 60.0;
                return 25.0 - c.DrawAmount * 5.0;
            }

            case CardSelectIntent.FetchFromCombatPile:
            {
                // e.g. Headbutt (put discard card on top of draw pile) or Hologram / Secret Technique
                if (c.Category is CardCategory.Status or CardCategory.Curse || c.Dynamics.HasFlag(CardDynamics.Unplayable)) return -100.0;
                if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ||
                    c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return 5.0;
                if (c.RandomAutoPlayTopDeckAndExhaust || c.RequiresOnlyCardInHand) return 8.0;

                double val = 30.0;
                if (c.Category == CardCategory.Power) val += 26.0;
                if (c.DrawAmount > 0) val += 14.0 + c.DrawAmount * 5.0;
                if (c.GainsEnergy > 0 && !c.RequiresExhaustThisTurnForEnergy) val += c.GainsEnergy * 10.0 - c.SelfHpLoss * 1.8;
                val += c.BaseDamage * Math.Max(1, c.Hits) * 1.15;
                val += c.EffectiveBlock * 1.25;
                val += (c.AppliesVulnerable + c.AppliesWeak) * 6.0 + c.AppliesStrengthDown * 4.0;
                if (c.Cost == 0 && !c.CostsX) val += 8.0;
                return val;
            }

            case CardSelectIntent.ChooseGeneratedCard:
            default:
            {
                if (player != null)
                {
                    RunState? rs = player.RunState as RunState;
                    IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
                    int heal = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player));
                    var summary = DraftSynergyRanker.EvaluateAll(
                        deck, new[] { c }, rs?.CurrentActIndex ?? 0,
                        player.Creature.CurrentHp, player.Creature.MaxHp, heal);
                    var opt = summary.RankedOptions.FirstOrDefault(o => !o.IsSkip);
                    if (opt != null) return opt.Score + (c.Cost == 0 ? 5.0 : 0.0);
                }
                return 45.0 + c.BaseDamage * Math.Max(1, c.Hits) + c.EffectiveBlock + c.DrawAmount * 8.0;
            }
        }
    }
}
