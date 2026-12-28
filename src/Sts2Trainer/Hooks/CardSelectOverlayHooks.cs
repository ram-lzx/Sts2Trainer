using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rewards;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.UI;

namespace Sts2Trainer.Hooks;

/// <summary>
/// Live in-game card selection hint overlay + ★ recommendation highlights for:
/// 1. NPlayerHand selection mode (Burning Pact / Brand / True Grit / Armaments / Gambling Chip / Gamblers Brew)
/// 2. NCardGridSelectionScreen (Deck upgrade/remove/transform/enchant, Simple select, Combat pile / Headbutt)
/// 3. NRewardsScreen SpecialCardReward skip warning for returned stolen garbage cards (Thieving Hopper).
/// Strictly disabled in headless Benchmark mode.
/// </summary>
[HarmonyPatch]
public static class CardSelectOverlayHooks
{
    private static readonly FieldInfo? GridField = AccessTools.Field(typeof(NCardGridSelectionScreen), "_grid");
    private static readonly FieldInfo? CardsField = AccessTools.Field(typeof(NCardGridSelectionScreen), "_cards");
    private static readonly FieldInfo? DeckPrefsField = AccessTools.Field(typeof(NDeckCardSelectScreen), "_prefs");
    private static readonly FieldInfo? SimplePrefsField = AccessTools.Field(typeof(NSimpleCardSelectScreen), "_prefs");
    private static readonly FieldInfo? PilePrefsField = AccessTools.Field(typeof(NCombatPileCardSelectScreen), "_prefs");
    private static readonly FieldInfo? SpecialCardField = AccessTools.Field(typeof(SpecialCardReward), "_card");

    private static CardSelectHintOverlay? _handSelectOverlay;
    private static CardSelectHintOverlay? _gridSelectOverlay;
    private static WeakReference<NPlayerHand>? _subscribedHandRef;
    private static WeakReference<NCardGridSelectionScreen>? _activeGridScreenRef;
    private static CardSelectorPrefs _activeHandPrefs;
    private static Func<CardModel, bool>? _activeHandFilter;
    private static AbstractModel? _activeHandSource;
    private static NPlayerHand.Mode _activeHandMode;

    static CardSelectOverlayHooks()
    {
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;
    }

    private static void OnSettingsChanged(TrainerSettingsData settings)
    {
        if (!settings.EnableInGameHighlights)
        {
            if (_subscribedHandRef != null && _subscribedHandRef.TryGetTarget(out NPlayerHand? h) && GodotObject.IsInstanceValid(h))
            {
                InGameHighlighter.ClearHandHighlights(h);
            }
            if (_activeGridScreenRef != null && _activeGridScreenRef.TryGetTarget(out NCardGridSelectionScreen? g) && GodotObject.IsInstanceValid(g))
            {
                InGameHighlighter.ClearHighlightsInSubtree(g);
            }
        }
        if (!settings.EnableCombat && _handSelectOverlay != null)
        {
            CloseHandOverlay();
        }
    }

    // -------------------------------------------------------------------------
    // 1. NPlayerHand SelectCards + Layout refresh for ①②③ combat badges
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NPlayerHand), nameof(NPlayerHand.SelectCards))]
    [HarmonyPrefix]
    public static void BeforeHandSelectCards(
        NPlayerHand __instance,
        CardSelectorPrefs prefs,
        Func<CardModel, bool>? filter,
        AbstractModel? source,
        NPlayerHand.Mode mode)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        _activeHandPrefs = prefs;
        _activeHandFilter = filter;
        _activeHandSource = source;
        _activeHandMode = mode;
        EnsureHandModeSubscription(__instance);
        InGameHighlighter.ClearHandHighlights(__instance);
    }

    [HarmonyPatch(typeof(NPlayerHand), nameof(NPlayerHand.SelectCards))]
    [HarmonyPostfix]
    public static void AfterHandSelectCards(NPlayerHand __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        try
        {
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(__instance)) return;
                RefreshHandSelectionHints(__instance);
            }).CallDeferred();
        }
        catch { }
    }

    [HarmonyPatch(typeof(NPlayerHand), "RefreshLayout")]
    [HarmonyPostfix]
    public static void AfterHandRefreshLayout(NPlayerHand __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled || !GodotObject.IsInstanceValid(__instance)) return;
        try
        {
            if (__instance.CurrentMode == NPlayerHand.Mode.Play)
            {
                if (InGameHighlighter.IsActive && ModSettingsStore.Instance.EnableCombat)
                {
                    InGameHighlighter.ApplyHandPlanHighlights(__instance, TrainerCoordinator.Instance.LastPrimaryPlan);
                }
            }
        }
        catch { }
    }

    [HarmonyPatch(typeof(NPlayerHand), nameof(NPlayerHand._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeHandExitTree(NPlayerHand __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        CloseHandOverlay();
        _subscribedHandRef = null;
    }

    private static void EnsureHandModeSubscription(NPlayerHand hand)
    {
        if (_subscribedHandRef != null && _subscribedHandRef.TryGetTarget(out NPlayerHand? prev) && prev == hand)
        {
            return;
        }
        _subscribedHandRef = new WeakReference<NPlayerHand>(hand);
        try
        {
            hand.ModeChanged += () => OnHandModeChanged(hand);
        }
        catch { }
    }

    private static void OnHandModeChanged(NPlayerHand hand)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled || !GodotObject.IsInstanceValid(hand)) return;
        try
        {
            if (hand.CurrentMode == NPlayerHand.Mode.Play || hand.CurrentMode == NPlayerHand.Mode.None)
            {
                CloseHandOverlay();
                InGameHighlighter.ClearHandHighlights(hand);
                if (hand.CurrentMode == NPlayerHand.Mode.Play && InGameHighlighter.IsActive && ModSettingsStore.Instance.EnableCombat)
                {
                    InGameHighlighter.ApplyHandPlanHighlights(hand, TrainerCoordinator.Instance.LastPrimaryPlan);
                }
            }
            else
            {
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(hand)) RefreshHandSelectionHints(hand);
                }).CallDeferred();
            }
        }
        catch { }
    }

    private static void RefreshHandSelectionHints(NPlayerHand hand)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableCombat) return;
        if (hand.CurrentMode != NPlayerHand.Mode.SimpleSelect && hand.CurrentMode != NPlayerHand.Mode.UpgradeSelect)
        {
            CloseHandOverlay();
            return;
        }

        CombatState? cs = CombatManager.Instance.IsInProgress ? CombatManager.Instance.DebugOnlyGetState() : null;
        Player? player = StateReader.GetLocalPlayer(cs);
        if (player?.PlayerCombatState == null) return;

        IReadOnlyList<NHandCardHolder> holders = hand.ActiveHolders
            .Where(h => h != null && GodotObject.IsInstanceValid(h) && h.CardModel != null)
            .Where(h => _activeHandFilter == null || _activeHandFilter(h.CardModel!))
            .ToList();
        if (holders.Count == 0) return;

        CombatSnapshot? snap = cs != null ? StateReader.TryReadCombat(cs) : null;
        int energyNow = snap?.Energy ?? player.PlayerCombatState.Energy;
        int incoming = snap != null ? snap.Enemies.Where(e => e.Hp > 0).Sum(e => e.TotalRawAttackDamage) : 0;
        bool enemiesAlive = snap?.Enemies.Any(e => e.Hp > 0) ?? true;
        int totalDamageCards = player.PlayerCombatState.Hand.Cards
            .Concat(player.PlayerCombatState.DrawPile.Cards)
            .Concat(player.PlayerCombatState.DiscardPile.Cards)
            .Count(c => CardSelectionScorer.IsCombatDamageSource(StateReader.ToCardSnapshot(c, cs, player)));

        string sourceId = (_activeHandSource?.Id.Entry ?? string.Empty).ToUpperInvariant();
        string promptText = SafePromptText(_activeHandPrefs);
        string intent = ClassifyHandSelectIntent(sourceId, promptText, _activeHandMode);

        var handSnaps = holders.Select(h => StateReader.ToCardSnapshot(h.CardModel!, cs, player, inHand: true)).ToList();
        var scored = new List<(NHandCardHolder Holder, CardSnapshot Snap, double Score, string Reason)>();
        bool isLiveClairvoyantMulligan = intent == "discard" &&
            ModSettingsStore.Instance.EnableClairvoyantLookahead && cs != null &&
            (sourceId.Contains("GAMBLING_CHIP") || sourceId.Contains("GAMBLERS_BREW"));

        HashSet<int>? clairvoyantPickSet = null;
        string mulliganHintSuffix = "";
        if (isLiveClairvoyantMulligan)
        {
            var upcoming = StateReader.BuildClairvoyantDrawStream(player, cs, maxCards: holders.Count);
            var picks = CardSelectionScorer.ChooseClairvoyantMulliganIndices(
                handSnaps, upcoming, energyNow, incoming, Math.Min(_activeHandPrefs.MaxSelect, holders.Count), _activeHandPrefs.MinSelect);
            clairvoyantPickSet = new HashSet<int>(picks);
            mulliganHintSuffix = picks.Count > 0
                ? $" [辉眼换牌: 推荐弃{picks.Count}张]"
                : " [辉眼换牌: 建议全留]";
        }

        for (int hi = 0; hi < holders.Count; hi++)
        {
            NHandCardHolder holder = holders[hi];
            CardModel model = holder.CardModel!;
            CardSnapshot cardSnap = intent == "upgrade"
                ? StateReader.ToCardSnapshot(model, cs, player, inHand: true, computeUpgradeDelta: true)
                : handSnaps[hi];
            var (sc, reason) = ScoreCardForIntent(intent, cardSnap, energyNow, incoming, totalDamageCards, enemiesAlive, player, cs, null, handSnaps);
            if (clairvoyantPickSet != null)
            {
                if (clairvoyantPickSet.Contains(hi))
                {
                    sc += 100.0;
                    reason = "辉眼推荐弃置(后牌更优)";
                }
                else
                {
                    sc -= 50.0;
                    reason = "辉眼建议保留";
                }
            }
            scored.Add((holder, cardSnap, sc, reason));
        }

        var ordered = scored.OrderByDescending(x => x.Score).ToList();
        var items = ordered
            .Take(4)
            .Select((x, idx) => new CardSelectHintItem(idx + 1, x.Snap.Title, (int)Math.Round(x.Score), x.Reason))
            .ToList();

        CloseHandOverlay();
        _handSelectOverlay = new CardSelectHintOverlay();
        Node? parent = (Node?)NCombatRoom.Instance ?? hand;
        parent.AddChild(_handSelectOverlay.RootNode);
        _handSelectOverlay.UpdateHints(FormatIntentLabel(intent) + mulliganHintSuffix, items);

        if (InGameHighlighter.IsActive)
        {
            InGameHighlighter.ClearHandHighlights(hand);
            if (clairvoyantPickSet != null)
            {
                int rankIdx = 0;
                foreach (int pi in clairvoyantPickSet.OrderByDescending(i => scored[i].Score))
                {
                    rankIdx++;
                    InGameHighlighter.HighlightRecommended(holders[pi], $"★ 弃#{rankIdx}");
                }
            }
            else
            {
                int highlightCount = Math.Max(1, Math.Min(_activeHandPrefs.MinSelect, ordered.Count));
                for (int i = 0; i < highlightCount; i++)
                {
                    InGameHighlighter.HighlightRecommended(ordered[i].Holder, i == 0 ? "★ 推荐" : $"★ #{i + 1}");
                }
            }
        }
    }

    private static void CloseHandOverlay()
    {
        _handSelectOverlay?.Dispose();
        _handSelectOverlay = null;
    }

    // -------------------------------------------------------------------------
    // 2. NCardGridSelectionScreen (Deck / Simple / CombatPile)
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NCardGridSelectionScreen), nameof(NCardGridSelectionScreen.AfterOverlayOpened))]
    [HarmonyPostfix]
    public static void AfterGridOverlayOpened(NCardGridSelectionScreen __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        try
        {
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(__instance)) return;
                RefreshGridSelectionHints(__instance);
            }).CallDeferred();
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] CardSelectOverlayHooks.AfterGridOverlayOpened error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NCardGridSelectionScreen), nameof(NCardGridSelectionScreen._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeGridExitTree(NCardGridSelectionScreen __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        if (_activeGridScreenRef != null && _activeGridScreenRef.TryGetTarget(out NCardGridSelectionScreen? s) && s == __instance)
        {
            CloseGridOverlay(__instance);
        }
    }

    private static void RefreshGridSelectionHints(NCardGridSelectionScreen screen)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        bool isCombatPile = screen is NCombatPileCardSelectScreen;
        if (isCombatPile && !ModSettingsStore.Instance.EnableCombat) return;
        if (!isCombatPile && !ModSettingsStore.Instance.EnableOverworld && !ModSettingsStore.Instance.EnableDraft) return;

        if (CardsField?.GetValue(screen) is not IReadOnlyList<CardModel> cards || cards.Count == 0)
        {
            return;
        }

        CombatState? cs = CombatManager.Instance.IsInProgress ? CombatManager.Instance.DebugOnlyGetState() : null;
        Player? player = StateReader.GetLocalPlayer(cs);
        if (player == null) return;

        CardSelectorPrefs prefs = default;
        if (screen is NDeckCardSelectScreen && DeckPrefsField?.GetValue(screen) is CardSelectorPrefs dp) prefs = dp;
        else if (screen is NSimpleCardSelectScreen && SimplePrefsField?.GetValue(screen) is CardSelectorPrefs sp) prefs = sp;
        else if (screen is NCombatPileCardSelectScreen && PilePrefsField?.GetValue(screen) is CardSelectorPrefs pp) prefs = pp;

        string promptText = SafePromptText(prefs);
        string intent = ClassifyGridSelectIntent(screen, cards, promptText);
        int incoming = 0;
        if (cs != null)
        {
            CombatSnapshot? snap = StateReader.TryReadCombat(cs);
            if (snap != null) incoming = snap.Enemies.Where(e => e.Hp > 0).Sum(e => e.TotalRawAttackDamage);
        }
        string? preferredHeadbutt = isCombatPile ? TrainerCoordinator.Instance.LastPreferredHeadbuttCardId : null;

        var scored = new List<(CardModel Model, CardSnapshot Snap, double Score, string Reason)>();
        foreach (CardModel m in cards)
        {
            if (m == null) continue;
            CardSnapshot cardSnap = StateReader.ToCardSnapshot(m, cs, player, computeUpgradeDelta: intent == "upgrade");
            var (sc, reason) = ScoreCardForIntent(intent, cardSnap, cs != null ? (player.PlayerCombatState?.Energy ?? 0) : 3, incoming, -1, true, player, cs, preferredHeadbutt);
            scored.Add((m, cardSnap, sc, reason));
        }
        if (scored.Count == 0) return;

        var ordered = scored.OrderByDescending(x => x.Score).ToList();
        var items = ordered
            .Take(4)
            .Select((x, idx) => new CardSelectHintItem(idx + 1, x.Snap.Title, (int)Math.Round(x.Score), x.Reason))
            .ToList();

        CloseGridOverlay(screen);
        _activeGridScreenRef = new WeakReference<NCardGridSelectionScreen>(screen);
        _gridSelectOverlay = new CardSelectHintOverlay();
        screen.AddChild(_gridSelectOverlay.RootNode);
        _gridSelectOverlay.UpdateHints(FormatIntentLabel(intent), items);

        if (InGameHighlighter.IsActive && GridField?.GetValue(screen) is NCardGrid grid && GodotObject.IsInstanceValid(grid))
        {
            InGameHighlighter.ClearHighlightsInSubtree(grid);
            CardModel topModel = ordered[0].Model;
            NGridCardHolder? holder = grid.CurrentlyDisplayedCardHolders
                .FirstOrDefault(h => h != null && GodotObject.IsInstanceValid(h) &&
                    (ReferenceEquals(h.CardModel, topModel) ||
                     (h.CardModel != null && string.Equals(h.CardModel.Id.Entry, topModel.Id.Entry, StringComparison.OrdinalIgnoreCase) &&
                      h.CardModel.IsUpgraded == topModel.IsUpgraded)));
            if (holder != null)
            {
                InGameHighlighter.HighlightRecommended(holder, "★ 推荐");
            }
        }
    }

    private static void CloseGridOverlay(Node? screen)
    {
        if (screen != null && GodotObject.IsInstanceValid(screen))
        {
            InGameHighlighter.ClearHighlightsInSubtree(screen);
        }
        _gridSelectOverlay?.Dispose();
        _gridSelectOverlay = null;
        _activeGridScreenRef = null;
    }

    // -------------------------------------------------------------------------
    // 3. NRewardsScreen SpecialCardReward skip warning for Thieving Hopper
    // -------------------------------------------------------------------------

    [HarmonyPatch(typeof(NRewardsScreen), nameof(NRewardsScreen.AfterOverlayOpened))]
    [HarmonyPostfix]
    public static void AfterRewardsOverlayOpened(NRewardsScreen __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled || !InGameHighlighter.IsActive) return;
        try
        {
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(__instance) || !InGameHighlighter.IsActive) return;
                Player? player = StateReader.GetLocalPlayer();
                if (player == null) return;
                IReadOnlyList<CardSnapshot> deckSnap = StateReader.ReadPile(player.Deck, player: player);
                foreach (NRewardButton btn in InGameHighlighter.FindDescendantsOfType<NRewardButton>(__instance))
                {
                    if (!GodotObject.IsInstanceValid(btn) || btn.Reward is not SpecialCardReward scr) continue;
                    if (SpecialCardField?.GetValue(scr) is not CardModel cardModel) continue;
                    CardSnapshot stolenSnap = StateReader.ToCardSnapshot(cardModel, player: player);
                    if (CardSelectionScorer.ShouldSkipReturnedStolenCard(stolenSnap, deckSnap))
                    {
                        InGameHighlighter.HighlightWarning(btn, "⚠ 建议跳过(免费删牌)");
                    }
                }
            }).CallDeferred();
        }
        catch { }
    }

    // -------------------------------------------------------------------------
    // Intent classification & scoring
    // -------------------------------------------------------------------------

    private static string ClassifyHandSelectIntent(string sourceId, string prompt, NPlayerHand.Mode mode)
    {
        if (mode == NPlayerHand.Mode.UpgradeSelect || sourceId.Contains("ARMAMENTS")) return "upgrade";
        if (sourceId.Contains("BURNING_PACT") || sourceId.Contains("TRUE_GRIT") || sourceId.Contains("BRAND") ||
            prompt.Contains("消耗") || prompt.Contains("exhaust", StringComparison.OrdinalIgnoreCase)) return "exhaust";
        if (sourceId.Contains("GAMBL") || prompt.Contains("丢弃") || prompt.Contains("弃置") ||
            prompt.Contains("discard", StringComparison.OrdinalIgnoreCase)) return "discard";
        return "exhaust";
    }

    private static string ClassifyGridSelectIntent(NCardGridSelectionScreen screen, IReadOnlyList<CardModel> cards, string prompt)
    {
        if (screen is NCombatPileCardSelectScreen) return "fetch";

        var snaps = cards.Where(c => c != null).Select(c => StateReader.ToCardSnapshot(c)).ToList();
        if (CardSelectionScorer.IsKnowledgeDemonCurseSet(snaps)) return "knowledge_curse";

        string lower = prompt.ToLowerInvariant();
        if (prompt.Contains("升级") || lower.Contains("upgrade")) return "upgrade";
        if (prompt.Contains("移除") || prompt.Contains("删除") || lower.Contains("remove")) return "remove";
        if (prompt.Contains("附魔") || lower.Contains("enchant")) return "enchant";
        if (prompt.Contains("变化") || prompt.Contains("转化") || lower.Contains("transform")) return "transform";
        if (prompt.Contains("复制") || lower.Contains("duplicate")) return "duplicate";
        return "upgrade";
    }

    private static string FormatIntentLabel(string intent) => intent switch
    {
        "upgrade" => "优先升级",
        "exhaust" => "优先消耗",
        "discard" => "优先弃置",
        "fetch" => "优先捞回/置顶",
        "remove" => "优先移除",
        "enchant" => "优先附魔",
        "transform" => "优先转化",
        "duplicate" => "优先复制",
        "knowledge_curse" => "伤害最低诅咒",
        _ => "推荐选择"
    };

    private static (double Score, string Reason) ScoreCardForIntent(
        string intent,
        CardSnapshot c,
        int energyNow,
        int incomingDamage,
        int totalCombatDamageCards,
        bool enemiesAlive,
        Player player,
        CombatState? cs,
        string? preferredHeadbuttId,
        IReadOnlyList<CardSnapshot>? handSnaps = null)
    {
        switch (intent)
        {
            case "exhaust":
            {
                double sc = CardSelectionScorer.ScoreForExhaustHand(c, energyNow, totalCombatDamageCards, enemiesAlive);
                string r = sc <= -500 ? "唯一伤害来源，严禁消耗！"
                    : (c.Category is CardCategory.Status or CardCategory.Curse ? "清理状态/诅咒垃圾牌"
                    : (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) || c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase) ? "精简基础牌" : "消耗代价评估"));
                return (sc, r);
            }
            case "discard":
            {
                bool hasStrongerBlock = handSnaps != null && handSnaps.Any(o =>
                    !ReferenceEquals(o, c) &&
                    o.EffectiveBlock > c.EffectiveBlock &&
                    o.EffectiveBlock >= 7);
                int sameIdCount = handSnaps != null
                    ? handSnaps.Count(o => o.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase))
                    : 1;
                int deckSz = player.Deck.Cards.Count;
                int actIdx = (player.RunState as MegaCrit.Sts2.Core.Runs.RunState)?.CurrentActIndex ?? 0;
                double sc = CardSelectionScorer.ScoreForDiscardHand(c, energyNow, incomingDamage, hasStrongerBlock, deckSz, actIdx, sameIdCount);
                string r = c.Roles.HasFlag(CardRoles.Sly) ? "触发狡诈白嫖"
                    : (c.Category is CardCategory.Status or CardCategory.Curse ? "丢弃废牌" : "置换低效牌");
                return (sc, r);
            }
            case "upgrade":
            {
                double sc = RestSiteAnalyzer.ScoreCardForUpgrade(c);
                string r = c.Id.Equals("APOTHEOSIS", StringComparison.OrdinalIgnoreCase) ? "2→1费固有全牌升级质变"
                    : (c.UpgradeCostDelta < 0 ? "减费质变" : (c.Category == CardCategory.Power ? "核心能力强化" : "稳定提升强度"));
                return (sc, r);
            }
            case "enchant":
            {
                double sc = CardSelectionScorer.ScoreForEnchantDeck(c);
                return (sc, sc >= 50 ? "高频核心卡吃满附魔" : "基础牌附魔收益低");
            }
            case "remove":
            case "transform":
            {
                double sc = ScoreForRemoveOrTransform(c);
                string r = c.Category == CardCategory.Curse ? "优先清除诅咒"
                    : (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase) ? "精简基础打击"
                    : (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase) ? "精简基础防御" : "保留核心牌"));
                return (sc, r);
            }
            case "duplicate":
            {
                double sc = RestSiteAnalyzer.ScoreCardForUpgrade(c) + (c.IsUpgraded ? 16.0 : 0.0) + (c.Rarity == "Rare" ? 12.0 : 0.0);
                return (sc, "复制牌组最高上限核心");
            }
            case "fetch":
            {
                double sc = CardSelectionScorer.ScoreForFetchFromCombatPile(c, preferredHeadbuttId, incomingDamage);
                bool isHbMatch = !string.IsNullOrEmpty(preferredHeadbuttId) && c.Id.Equals(preferredHeadbuttId, StringComparison.OrdinalIgnoreCase);
                return (sc, isHbMatch ? "2回合辉眼钦定最优置顶" : "优先捞回高价值牌");
            }
            case "knowledge_curse":
            {
                IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck, cs, player);
                bool hasBar = deck.Any(d => d.Id.Equals("BARRICADE", StringComparison.OrdinalIgnoreCase));
                double sc = CardSelectionScorer.ScoreKnowledgeDemonCurse(c, deck, player.PlayerCombatState?.MaxEnergy ?? 3, hasBar);
                return (sc, "对当前牌组伤害最低");
            }
            default:
                return (50.0, "");
        }
    }

    private static double ScoreForRemoveOrTransform(CardSnapshot c)
    {
        if (c.Category == CardCategory.Curse) return 150.0;
        if (c.Category == CardCategory.Status) return 130.0;
        if (c.Id.StartsWith("STRIKE_", StringComparison.OrdinalIgnoreCase)) return c.IsUpgraded ? 76.0 : 95.0;
        if (c.Id.StartsWith("DEFEND_", StringComparison.OrdinalIgnoreCase)) return c.IsUpgraded ? 68.0 : 88.0;
        if (c.Rarity == "Rare" || c.Category == CardCategory.Power) return 5.0;
        return 30.0;
    }

    private static string SafePromptText(CardSelectorPrefs prefs)
    {
        try { return prefs.Prompt?.GetFormattedText() ?? string.Empty; }
        catch { return string.Empty; }
    }
}
