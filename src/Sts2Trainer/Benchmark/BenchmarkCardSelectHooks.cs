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
    CloneForNightmare,
    ApplySlyToHandSkill,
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
    public static string? PendingPreferredHeadbuttCardId { get; set; }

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

    [HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromDeckForEnchantment),
        new[] { typeof(IReadOnlyList<CardModel>), typeof(EnchantmentModel), typeof(int), typeof(CardSelectorPrefs) })]
    [HarmonyPrefix]
    public static void BeforeDeckEnchant() => SetIntent(CardSelectIntent.EnchantDeck);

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
        string srcUpper = src.ToUpperInvariant();
        if (srcUpper == "NIGHTMARE")
        {
            SetIntent(CardSelectIntent.CloneForNightmare, src);
            return;
        }
        if (srcUpper == "HAND_TRICK")
        {
            SetIntent(CardSelectIntent.ApplySlyToHandSkill, src);
            return;
        }
        CardSelectIntent fallback = srcUpper is "WARCRY" or "SETUP"
            ? CardSelectIntent.FetchFromCombatPile
            : (srcUpper.Contains("GAMBLING_CHIP") || srcUpper.Contains("GAMBLERS_BREW") || srcUpper.Contains("PREPARED"))
                ? CardSelectIntent.DiscardHand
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

        bool isUpgradeDeck = intent == CardSelectIntent.UpgradeDeck;
        var snaps = list
            .Select(c => StateReader.ToCardSnapshot(c, cs, player, inHand: cs != null, computeUpgradeDelta: isUpgradeDeck))
            .ToList();

        bool isKnowledgeDemonChoice = intent == CardSelectIntent.ChooseGeneratedCard &&
            (list.All(c => c is MegaCrit.Sts2.Core.Models.Monsters.KnowledgeDemon.IChoosable) ||
             CardSelectionScorer.IsKnowledgeDemonCurseSet(snaps));

        IReadOnlyList<CardSnapshot> playerDeckForKd = isKnowledgeDemonChoice && player != null
            ? StateReader.ReadPile(player.Deck)
            : Array.Empty<CardSnapshot>();
        int kdMaxEnergy = player?.PlayerCombatState?.MaxEnergy ?? 3;
        bool kdHasBarricadeOrBuffer = player != null &&
            (player.Creature.HasPower<MegaCrit.Sts2.Core.Models.Powers.BarricadePower>() ||
             player.Creature.HasPower<MegaCrit.Sts2.Core.Models.Powers.BufferPower>());
        int incomingDamageNow = cs != null && player != null
            ? StateReader.TryReadCombat(cs)?.Enemies.Sum(e => e.TotalRawAttackDamage) ?? 0
            : 0;
        int nextTurnIncomingNow = 0;
        string? preferredFetchId = null;
        if (intent == CardSelectIntent.FetchFromCombatPile)
        {
            preferredFetchId = PendingPreferredHeadbuttCardId;
            PendingPreferredHeadbuttCardId = null;
            if (cs != null && player != null)
            {
                nextTurnIncomingNow = StateReader.TryReadCombat(cs)?.Enemies
                    .Sum(e => e.SafeNextTurnHits.Sum(h => h.Total)) ?? 0;
            }
        }

        bool enemiesAliveNow = cs == null || cs.Enemies.Any(e => e.IsAlive);
        int totalCombatDamageCards = -1;
        if (intent == CardSelectIntent.ExhaustHand && cs != null && player?.PlayerCombatState != null)
        {
            var pcs = player.PlayerCombatState;
            totalCombatDamageCards =
                StateReader.ReadPile(pcs.Hand, cs, player, inHand: true).Count(CardSelectionScorer.IsCombatDamageSource) +
                StateReader.ReadPile(pcs.DrawPile).Count(CardSelectionScorer.IsCombatDamageSource) +
                StateReader.ReadPile(pcs.DiscardPile).Count(CardSelectionScorer.IsCombatDamageSource);
        }

        List<(CardModel Card, CardSnapshot Snap, double Score)> scored = list
            .Select((c, idx) =>
            {
                CardSnapshot snap = snaps[idx];
                double sc = isKnowledgeDemonChoice
                    ? CardSelectionScorer.ScoreKnowledgeDemonCurse(snap, playerDeckForKd, kdMaxEnergy, kdHasBarricadeOrBuffer)
                    : ScoreForIntent(snap, intent, cs, player, incomingDamageNow, totalCombatDamageCards, enemiesAliveNow, preferredFetchId, nextTurnIncomingNow, snaps);
                return (Card: c, Snap: snap, Score: sc);
            })
            .OrderByDescending(x => x.Score)
            .ToList();

        List<CardModel> chosen;
        bool isClairvoyantMulligan = intent == CardSelectIntent.DiscardHand &&
            BenchmarkConfig.ClairvoyantMode && cs != null && player?.PlayerCombatState != null &&
            minSelect < targetCount &&
            (sourceId.Contains("GAMBLING_CHIP", StringComparison.OrdinalIgnoreCase) ||
             sourceId.Contains("GAMBLERS_BREW", StringComparison.OrdinalIgnoreCase));
        if (isClairvoyantMulligan)
        {
            var upcoming = StateReader.BuildClairvoyantDrawStream(player!, cs, maxCards: list.Count);
            var pickIndices = CardSelectionScorer.ChooseClairvoyantMulliganIndices(
                snaps, upcoming, player!.PlayerCombatState!.Energy, incomingDamageNow, targetCount, minSelect);
            chosen = pickIndices
                .Where(i => i >= 0 && i < list.Count)
                .Select(i => list[i])
                .ToList();
        }
        else if (intent == CardSelectIntent.ExhaustHand && minSelect < targetCount)
        {
            // Optional multi-exhaust (e.g. Purity / Ashwater): take required minSelect, plus garbage cards (>= 55)
            // while NEVER exhausting the sole remaining combat damage source!
            chosen = new List<CardModel>(targetCount);
            int remDmg = totalCombatDamageCards;
            for (int idx = 0; idx < scored.Count && chosen.Count < targetCount; idx++)
            {
                var x = scored[idx];
                bool isDmg = CardSelectionScorer.IsCombatDamageSource(x.Snap);
                if (idx < minSelect)
                {
                    chosen.Add(x.Card);
                    if (isDmg && remDmg > 0) remDmg--;
                    continue;
                }
                if (x.Score < 55.0) continue;
                if (enemiesAliveNow && totalCombatDamageCards >= 0 && isDmg && remDmg <= 1) continue;
                chosen.Add(x.Card);
                if (isDmg && remDmg > 0) remDmg--;
            }
        }
        else if (intent == CardSelectIntent.DiscardHand && minSelect < targetCount)
        {
            // Optional multi-discard (e.g. Gambling Chip / Gambler's Brew): mulligan bad/unaffordable/status/basic cards (>= 55)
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

        string intentLabel = isKnowledgeDemonChoice ? "KnowledgeDemonCurse" : intent.ToString();
        BenchmarkAuditLogger.Record("card_select", new
        {
            intent = intentLabel,
            source = sourceId,
            min = minSelect,
            max = maxSelect,
            candidates = scored.Select(x => new
            {
                id = x.Card.Id.Entry,
                cost = x.Snap.Cost,
                score = Math.Round(x.Score, 1)
            }).ToArray(),
            picked = chosen.Select(c => c.Id.Entry).ToArray()
        });

        string pickedNames = string.Join(",", chosen.Select(c => c.Id.Entry));
        AutoSlayLog.Info($"[Bench.Select] intent={intentLabel} src={sourceId} picked=[{pickedNames}]");
        __result = Task.FromResult<IEnumerable<CardModel>>(chosen);
        return false;
    }

    private static double ScoreForIntent(
        CardSnapshot c,
        CardSelectIntent intent,
        CombatState? cs,
        Player? player,
        int incomingDamageNow = 0,
        int totalCombatDamageCards = -1,
        bool enemiesAliveNow = true,
        string? preferredFetchId = null,
        int nextTurnIncomingNow = 0,
        IReadOnlyList<CardSnapshot>? handSnaps = null)
    {
        switch (intent)
        {
            case CardSelectIntent.UpgradeDeck:
                return RestSiteAnalyzer.ScoreCardForUpgrade(c);

            case CardSelectIntent.RemoveOrTransformDeck:
                return ShopAnalyzer.ScoreCardForRemoval(c);

            case CardSelectIntent.EnchantDeck:
                return CardSelectionScorer.ScoreForEnchantDeck(c);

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
                int energyNow = player?.PlayerCombatState?.Energy ?? 0;
                return CardSelectionScorer.ScoreForExhaustHand(c, energyNow, totalCombatDamageCards, enemiesAliveNow);
            }

            case CardSelectIntent.DiscardHand:
            {
                bool hasStrongerBlock = handSnaps != null && handSnaps.Any(o =>
                    !ReferenceEquals(o, c) &&
                    o.EffectiveBlock > c.EffectiveBlock &&
                    o.EffectiveBlock >= 7);
                int sameIdCount = handSnaps != null
                    ? handSnaps.Count(o => o.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase))
                    : 1;
                int deckSz = player?.Deck.Cards.Count ?? 0;
                int actIdx = (player?.RunState as RunState)?.CurrentActIndex ?? 0;
                int energyNow = player?.PlayerCombatState?.Energy ?? 0;
                return CardSelectionScorer.ScoreForDiscardHand(
                    c,
                    energyNow,
                    incomingDamageNow,
                    hasStrongerBlockInHand: hasStrongerBlock,
                    deckSize: deckSz,
                    actIndex: actIdx,
                    sameIdCountInHand: sameIdCount);
            }

            case CardSelectIntent.FetchFromCombatPile:
                return CardSelectionScorer.ScoreForFetchFromCombatPile(c, preferredFetchId, nextTurnIncomingNow);

            case CardSelectIntent.CloneForNightmare:
                return CardSelectionScorer.ScoreForNightmareClone(c, player?.PlayerCombatState?.MaxEnergy ?? 3);

            case CardSelectIntent.ApplySlyToHandSkill:
                return CardSelectionScorer.ScoreForApplySly(c);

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
                        player.Creature.CurrentHp, player.Creature.MaxHp, heal,
                        ascensionLevel: rs?.AscensionLevel ?? 0);
                    var opt = summary.RankedOptions.FirstOrDefault(o => !o.IsSkip);
                    if (opt != null) return opt.Score + (c.Cost == 0 ? 5.0 : 0.0);
                }
                return 45.0 + c.BaseDamage * Math.Max(1, c.Hits) + c.EffectiveBlock + c.DrawAmount * 8.0;
            }
        }
    }
}
