using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.AI;
using Sts2Trainer.Core;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.Telemetry;
using Sts2Trainer.UI;

namespace Sts2Trainer.Hooks;

[HarmonyPatch]
public static class DraftHooks
{
    private static WeakReference<NCardRewardSelectionScreen>? _activeScreenRef;
    private static DraftCompareOverlay? _activeOverlay;
    private static IReadOnlyList<CardSnapshot> _currentOfferedCards = Array.Empty<CardSnapshot>();
    private static string? _lastFocusedCardId;
    private static bool _decisionLoggedForCurrentScreen;
    private static CancellationTokenSource? _aiCts;

    static DraftHooks()
    {
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;
    }

    private static void OnSettingsChanged(TrainerSettingsData settings)
    {
        if (!settings.EnableDraft)
        {
            CancelAi();
            _activeOverlay?.Dispose();
            _activeOverlay = null;
        }
        else if (_activeScreenRef != null && _activeScreenRef.TryGetTarget(out NCardRewardSelectionScreen? screen) &&
                 GodotObject.IsInstanceValid(screen) && _currentOfferedCards.Count > 0)
        {
            AttachOverlayAndRefresh(screen);
        }
        if (!settings.EnableInGameHighlights && _activeScreenRef != null &&
            _activeScreenRef.TryGetTarget(out NCardRewardSelectionScreen? s) && GodotObject.IsInstanceValid(s))
        {
            InGameHighlighter.ClearHighlightsInSubtree(s);
        }
    }

    [HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.RefreshOptions))]
    [HarmonyPostfix]
    public static void AfterRefreshOptions(
        NCardRewardSelectionScreen __instance,
        IReadOnlyList<CardCreationResult> options,
        IReadOnlyList<CardRewardAlternative> extraOptions)
    {
        try
        {
            _activeScreenRef = new WeakReference<NCardRewardSelectionScreen>(__instance);
            _decisionLoggedForCurrentScreen = false;
            Player? localPlayer = StateReader.GetLocalPlayer();
            _currentOfferedCards = options.Select(o => StateReader.ToCardSnapshot(o.Card, player: localPlayer)).ToList();
            _lastFocusedCardId = _currentOfferedCards.FirstOrDefault()?.Id;

            if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableDraft)
            {
                CancelAi();
                _activeOverlay?.Dispose();
                _activeOverlay = null;
                return;
            }

            AttachOverlayAndRefresh(__instance);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] DraftHooks.AfterRefreshOptions error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NCardHolder), "OnFocus")]
    [HarmonyPostfix]
    public static void AfterCardHolderFocused(NCardHolder __instance)
    {
        try
        {
            if (_activeScreenRef == null || !_activeScreenRef.TryGetTarget(out NCardRewardSelectionScreen? screen) || !GodotObject.IsInstanceValid(screen))
            {
                return;
            }

            if (!IsDescendantOf(__instance, screen) || _activeOverlay == null || !_activeOverlay.IsValid)
            {
                return;
            }

            CardModel? model = __instance.CardModel;
            if (model != null)
            {
                _lastFocusedCardId = model.Id.Entry;
                _activeOverlay.SetFocusedCard(_lastFocusedCardId);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] DraftHooks.AfterCardHolderFocused error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NCardRewardSelectionScreen), "SelectCard")]
    [HarmonyPostfix]
    public static void AfterSelectCard(NCardHolder cardHolder)
    {
        try
        {
            if (_decisionLoggedForCurrentScreen || cardHolder?.CardModel == null) return;
            _decisionLoggedForCurrentScreen = true;
            CardSnapshot picked = StateReader.ToCardSnapshot(cardHolder.CardModel);
            LogDraftDecision(picked.Id, picked.Title, picked.FormatShortRoleTags(), skipped: false);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] DraftHooks.AfterSelectCard error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NCardRewardSelectionScreen), "OnAlternateRewardSelected")]
    [HarmonyPostfix]
    public static void AfterAlternateRewardSelected(int index)
    {
        try
        {
            if (_decisionLoggedForCurrentScreen) return;
            _decisionLoggedForCurrentScreen = true;
            LogDraftDecision($"ALT_OR_SKIP_{index}", $"ALT_OR_SKIP_{index}", "替代/跳过", skipped: true);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] DraftHooks.AfterAlternateRewardSelected error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeExitTree()
    {
        try
        {
            CancelAi();
            if (!_decisionLoggedForCurrentScreen && _currentOfferedCards.Count > 0)
            {
                Player? player = StateReader.GetLocalPlayer();
                RunState? rs = player?.RunState as RunState;
                if (player != null && rs != null && rs.TotalFloor > 0 && player.Deck.Cards.Count > 0 && !rs.IsGameOver)
                {
                    _decisionLoggedForCurrentScreen = true;
                    LogDraftDecision("SKIP", "SKIP", "跳过", skipped: true);
                }
            }

            _activeOverlay?.Dispose();
            _activeOverlay = null;
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] DraftHooks.BeforeExitTree error: {ex.Message}");
        }
    }

    private static void AttachOverlayAndRefresh(NCardRewardSelectionScreen screen)
    {
        CancelAi();
        _activeOverlay?.Dispose();
        _activeOverlay = new DraftCompareOverlay(onAskAiClicked: () => TriggerDraftAi(bypassCache: true));
        screen.AddChild(_activeOverlay.RootNode);
        RefreshRecommendation(_lastFocusedCardId ?? _currentOfferedCards.FirstOrDefault()?.Id);

        if (ModSettingsStore.Instance.EnableAiCoach && ModSettingsStore.Instance.AutoQueryDraftAndEvent)
        {
            TriggerDraftAi(bypassCache: false);
        }
    }

    private static void TriggerDraftAi(bool bypassCache)
    {
        if (_activeOverlay == null || !_activeOverlay.IsValid || _currentOfferedCards.Count == 0) return;

        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null) return;

        CancelAi();
        _aiCts = new CancellationTokenSource();

        string charName = StateReader.ReadCharacterDisplayName(player);
        int actNum = rs.CurrentActIndex + 1;
        string bossName = StateReader.ReadBossDisplayName(rs);

        IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
        IReadOnlyList<RelicSnapshot> relics = StateReader.ReadRelics(player);

        string prompt = AiCoachClient.BuildDraftPrompt(
            charName, actNum, rs.TotalFloor, bossName,
            player.Creature.CurrentHp, player.Creature.MaxHp, player.Gold,
            deck, relics, _currentOfferedCards);

        string cacheKey = $"draft|F{rs.TotalFloor}|{string.Join(",", _currentOfferedCards.Select(c => c.Id))}|D{deck.Count}";
        DraftCompareOverlay overlayRef = _activeOverlay;

        AiCoachClient.Instance.RequestStreamingAdvice(
            cacheKey,
            prompt,
            _aiCts.Token,
            text => { if (overlayRef.IsValid) overlayRef.SetAiAdvice(text); },
            bypassCache: bypassCache);
    }

    private static void RefreshRecommendation(string? focusedCardId)
    {
        if (_activeOverlay == null || !_activeOverlay.IsValid) return;

        Player? player = StateReader.GetLocalPlayer();
        if (player == null) return;

        RunState? rs = player.RunState as RunState;
        int actIndex = rs?.CurrentActIndex ?? 0;
        string actBossId = StateReader.ReadBossId(rs);
        IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
        int postCombatHeal = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player));
        DraftRecommendationSummary summary = DraftSynergyRanker.EvaluateAll(
            currentDeck: deck,
            offeredCards: _currentOfferedCards,
            actIndex: actIndex,
            playerHp: player.Creature.CurrentHp,
            playerMaxHp: player.Creature.MaxHp,
            postCombatHeal: postCombatHeal,
            actBossId: actBossId,
            ascensionLevel: rs?.AscensionLevel ?? 0,
            currentRelicIds: player.Relics.Select(r => r.Id.Entry).ToList(),
            floor: rs?.TotalFloor ?? 0,
            gold: player.Gold,
            maxEnergy: player.MaxEnergy);

        _activeOverlay.SetRecommendation(summary, focusedCardId);
        ApplyDraftHighlights(summary);
    }

    private static void ApplyDraftHighlights(DraftRecommendationSummary summary)
    {
        if (_activeScreenRef == null || !_activeScreenRef.TryGetTarget(out NCardRewardSelectionScreen? screen) ||
            !GodotObject.IsInstanceValid(screen))
        {
            return;
        }
        InGameHighlighter.ClearHighlightsInSubtree(screen);
        if (!InGameHighlighter.IsActive) return;

        DraftOptionScore? top = summary.RankedOptions.FirstOrDefault();
        if (top == null) return;

        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(screen) || !InGameHighlighter.IsActive) return;
            InGameHighlighter.ClearHighlightsInSubtree(screen);
            if (top.IsSkip)
            {
                NCardRewardAlternativeButton? skipBtn = InGameHighlighter
                    .FindDescendantsOfType<NCardRewardAlternativeButton>(screen)
                    .FirstOrDefault(b => GodotObject.IsInstanceValid(b));
                if (skipBtn != null)
                {
                    InGameHighlighter.HighlightRecommended(skipBtn, "★ 推荐跳过");
                }
            }
            else
            {
                NGridCardHolder? match = InGameHighlighter
                    .FindDescendantsOfType<NGridCardHolder>(screen)
                    .FirstOrDefault(h => GodotObject.IsInstanceValid(h) && h.CardModel != null &&
                        string.Equals(h.CardModel.Id.Entry, top.CardId, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    InGameHighlighter.HighlightRecommended(match, "★ 推荐");
                }
            }
        }).CallDeferred();
    }

    private static void LogDraftDecision(string chosenId, string chosen, string chosenRoles, bool skipped)
    {
        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null || rs.TotalFloor <= 0 || player.Deck.Cards.Count == 0) return;

        int floor = rs.TotalFloor;
        int actIndex = rs.CurrentActIndex;
        string actBossId = "unknown_boss";
        try { actBossId = rs.Act?.BossEncounter?.Id.Entry ?? "unknown_boss"; } catch { }

        List<string> deckIds = player.Deck.Cards.Select(c => c.Id.Entry).ToList();
        List<string> relicIds = player.Relics.Select(r => r.Id.Entry).ToList();
        List<string> potionIds = player.Potions.Select(p => p.Id.Entry).ToList();

        RunTelemetryLogger.Instance.LogDraftDecision(
            actIndex: actIndex,
            actBossId: actBossId,
            floor: floor,
            hp: player.Creature.CurrentHp,
            maxHp: player.Creature.MaxHp,
            gold: player.Gold,
            deckSize: deckIds.Count,
            deckIds: deckIds,
            relicIds: relicIds,
            potionIds: potionIds,
            offeredIds: _currentOfferedCards.Select(c => c.Id).ToList(),
            offeredTitles: _currentOfferedCards.Select(c => $"{c.Title}[{c.FormatShortRoleTags()}]").ToList(),
            chosenId: chosenId,
            chosen: chosen,
            chosenRoles: chosenRoles,
            skipped: skipped);
    }

    private static void CancelAi()
    {
        _aiCts?.Cancel();
        _aiCts?.Dispose();
        _aiCts = null;
    }

    private static bool IsDescendantOf(Node node, Node ancestor)
    {
        Node? cur = node.GetParent();
        while (cur != null)
        {
            if (cur == ancestor) return true;
            cur = cur.GetParent();
        }
        return false;
    }
}
