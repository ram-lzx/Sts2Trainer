using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.AI;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Hooks NEventRoom lifecycle & EventModel.StateChanged to display Event decision analysis + streaming AI advice
/// when the 【局外】 module is enabled.
/// </summary>
[HarmonyPatch]
public static class EventDecisionHooks
{
    private static WeakReference<NEventRoom>? _activeRoomRef;
    private static EventModel? _activeEvent;
    private static EventOverlay? _overlay;
    private static List<EventOptionSnapshot> _lastOptions = new();
    private static string _lastEventTitle = string.Empty;
    private static CancellationTokenSource? _aiCts;

    static EventDecisionHooks()
    {
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;
    }

    private static void OnSettingsChanged(TrainerSettingsData settings)
    {
        if (!settings.EnableOverworld)
        {
            HideOverlay();
        }
        else if (_activeRoomRef != null && _activeRoomRef.TryGetTarget(out NEventRoom? room) &&
                 GodotObject.IsInstanceValid(room) && _activeEvent != null)
        {
            ShowOrRefresh(room, _activeEvent);
        }
    }

    [HarmonyPatch(typeof(NEventRoom), nameof(NEventRoom.Create))]
    [HarmonyPostfix]
    public static void AfterCreate(EventModel eventModel, NEventRoom? __result)
    {
        try
        {
            UnsubscribeEvent();
            _activeEvent = eventModel;
            if (__result != null)
            {
                _activeRoomRef = new WeakReference<NEventRoom>(__result);
            }
            if (_activeEvent != null)
            {
                _activeEvent.StateChanged += OnEventStateChanged;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] EventDecisionHooks.AfterCreate error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NEventRoom), nameof(NEventRoom._Ready))]
    [HarmonyPostfix]
    public static void AfterReady(NEventRoom __instance)
    {
        try
        {
            _activeRoomRef = new WeakReference<NEventRoom>(__instance);
            if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableOverworld || _activeEvent == null)
            {
                HideOverlay();
                return;
            }

            ShowOrRefresh(__instance, _activeEvent);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] EventDecisionHooks.AfterReady error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NEventRoom), nameof(NEventRoom._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeExitTree()
    {
        UnsubscribeEvent();
        HideOverlay();
        _activeRoomRef = null;
    }

    private static void OnEventStateChanged(EventModel model)
    {
        try
        {
            if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableOverworld)
            {
                HideOverlay();
                return;
            }

            if (_activeRoomRef != null && _activeRoomRef.TryGetTarget(out NEventRoom? room) && GodotObject.IsInstanceValid(room))
            {
                ShowOrRefresh(room, model);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] EventDecisionHooks.OnEventStateChanged error: {ex.Message}");
        }
    }

    private static void ShowOrRefresh(NEventRoom room, EventModel model)
    {
        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null) return;

        var options = new List<EventOptionSnapshot>();
        IReadOnlyList<EventOption> rawOptions = model.CurrentOptions;
        for (int i = 0; i < rawOptions.Count; i++)
        {
            EventOption opt = rawOptions[i];
            string title = SafeLoc(() => opt.Title.GetFormattedText(), $"选项 {i + 1}");
            string desc = SafeLoc(() => opt.Description.GetFormattedText(), string.Empty);
            string? relicId = opt.Relic?.Id.Entry;
            string? rawRelicDesc = opt.Relic != null
                ? SafeLoc(() => opt.Relic.DynamicDescription.GetFormattedText(), string.Empty)
                : null;
            options.Add(new EventOptionSnapshot(i, title, desc, opt.IsLocked, opt.IsProceed, relicId, rawRelicDesc));
        }

        string evTitle = SafeLoc(() => model.Title.GetFormattedText(), model.Id.Entry);
        _lastOptions = options;
        _lastEventTitle = evTitle;

        IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
        int postCombatHeal = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player));

        EventAnalysisSummary summary = EventAnalyzer.Analyze(
            eventTitle: evTitle,
            options: options,
            playerHp: player.Creature.CurrentHp,
            playerMaxHp: player.Creature.MaxHp,
            gold: player.Gold,
            deckSize: player.Deck.Cards.Count,
            actIndex: rs.CurrentActIndex,
            currentDeck: deck,
            postCombatHeal: postCombatHeal);

        if (summary.RankedOptions.Count == 0)
        {
            HideOverlay();
            return;
        }

        if (_overlay == null || !_overlay.IsValid)
        {
            _overlay = new EventOverlay(onAskAiClicked: () => TriggerEventAi(bypassCache: true));
            room.AddChild(_overlay.RootNode);
        }

        _overlay.UpdateAnalysis(summary);
        _overlay.SetAiAdvice(null);

        if (ModSettingsStore.Instance.EnableAiCoach && ModSettingsStore.Instance.AutoQueryDraftAndEvent)
        {
            TriggerEventAi(bypassCache: false);
        }
    }

    private static void TriggerEventAi(bool bypassCache)
    {
        if (_overlay == null || !_overlay.IsValid || _lastOptions.Count == 0) return;

        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null) return;

        CancelAi();
        _aiCts = new CancellationTokenSource();

        IReadOnlyList<RelicSnapshot> relics = StateReader.ReadRelics(player);

        string prompt = AiCoachClient.BuildEventPrompt(
            StateReader.ReadCharacterDisplayName(player),
            rs.CurrentActIndex + 1,
            rs.TotalFloor,
            player.Creature.CurrentHp,
            player.Creature.MaxHp,
            player.Gold,
            player.Deck.Cards.Count,
            relics,
            _lastEventTitle,
            _lastOptions);

        string optSig = string.Join("|", _lastOptions.Where(o => !o.IsLocked && !o.IsProceed).Select(o => o.Title));
        string cacheKey = $"event|F{rs.TotalFloor}|{_lastEventTitle}|{optSig}";
        EventOverlay overlayRef = _overlay;

        AiCoachClient.Instance.RequestStreamingAdvice(
            cacheKey,
            prompt,
            _aiCts.Token,
            text => { if (overlayRef.IsValid) overlayRef.SetAiAdvice(text); },
            bypassCache: bypassCache);
    }

    private static void UnsubscribeEvent()
    {
        if (_activeEvent != null)
        {
            _activeEvent.StateChanged -= OnEventStateChanged;
            _activeEvent = null;
        }
    }

    private static void CancelAi()
    {
        _aiCts?.Cancel();
        _aiCts?.Dispose();
        _aiCts = null;
    }

    private static void HideOverlay()
    {
        CancelAi();
        _overlay?.Dispose();
        _overlay = null;
    }

    private static string SafeLoc(Func<string> getter, string fallback)
    {
        try
        {
            string val = getter();
            return string.IsNullOrWhiteSpace(val) ? fallback : val;
        }
        catch
        {
            return fallback;
        }
    }
}
