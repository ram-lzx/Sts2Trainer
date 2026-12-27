using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.AI;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Hooks NRestSiteRoom._Ready / _ExitTree to show Rest Site (Campfire) recommendations + streaming AI Coach
/// when the 【局外】 module is enabled.
/// </summary>
[HarmonyPatch]
public static class RestSiteHooks
{
    private static WeakReference<NRestSiteRoom>? _activeRoomRef;
    private static RestSiteOverlay? _overlay;
    private static List<RestSiteOptionSnapshot> _lastOptions = new();
    private static List<CardSnapshot> _lastUpgradable = new();
    private static CancellationTokenSource? _aiCts;

    static RestSiteHooks()
    {
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;
    }

    private static void OnSettingsChanged(TrainerSettingsData settings)
    {
        if (!settings.EnableOverworld)
        {
            HideOverlay();
        }
        else if (_activeRoomRef != null && _activeRoomRef.TryGetTarget(out NRestSiteRoom? room) && GodotObject.IsInstanceValid(room))
        {
            ShowOrRefresh(room);
        }
    }

    [HarmonyPatch(typeof(NRestSiteRoom), nameof(NRestSiteRoom._Ready))]
    [HarmonyPostfix]
    public static void AfterReady(NRestSiteRoom __instance)
    {
        try
        {
            _activeRoomRef = new WeakReference<NRestSiteRoom>(__instance);
            if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableOverworld)
            {
                HideOverlay();
                return;
            }

            ShowOrRefresh(__instance);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] RestSiteHooks.AfterReady error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NRestSiteRoom), nameof(NRestSiteRoom._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeExitTree()
    {
        HideOverlay();
        _activeRoomRef = null;
    }

    private static void ShowOrRefresh(NRestSiteRoom room)
    {
        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null) return;

        var options = new List<RestSiteOptionSnapshot>();
        try
        {
            foreach (RestSiteOption opt in room.Options)
            {
                string title = SafeLoc(() => opt.Title.GetFormattedText(), opt.OptionId);
                string desc = SafeLoc(() => opt.Description.GetFormattedText(), string.Empty);
                options.Add(new RestSiteOptionSnapshot(opt.OptionId, title, desc, opt.IsEnabled));
            }
        }
        catch { }

        List<CardSnapshot> upgradable = player.Deck.Cards
            .Where(c => c.IsUpgradable)
            .Select(c => StateReader.ToCardSnapshot(c, computeUpgradeDelta: true))
            .ToList();

        _lastOptions = options;
        _lastUpgradable = upgradable;

        bool bossSoon = rs.CurrentMapPoint != null && rs.CurrentMapPoint.coord.row >= 12;
        MapLookaheadSnapshot? mapLookahead = StateReader.ReadMapLookahead(rs);
        bool hasWuppy = StateReader.TryReadWuppyRelicHp(player, out int wuppyHp, out int wuppyMaxHp, out string wuppyTitle);
        int pumpkinCandleCharges = player.Relics
            .OfType<MegaCrit.Sts2.Core.Models.Relics.PumpkinCandle>()
            .FirstOrDefault()?.KindleCount ?? -1;
        bool hasUpgradedApotheosis = player.Deck.Cards.Any(c =>
            c.Id.Entry.Equals("APOTHEOSIS", StringComparison.OrdinalIgnoreCase) && c.IsUpgraded);

        RestSiteAnalysisSummary summary = RestSiteAnalyzer.Analyze(
            options: options,
            upgradableCards: upgradable,
            playerHp: player.Creature.CurrentHp,
            playerMaxHp: player.Creature.MaxHp,
            actIndex: rs.CurrentActIndex,
            bossSoon: bossSoon,
            petHp: hasWuppy ? wuppyHp : -1,
            petMaxHp: hasWuppy ? wuppyMaxHp : 0,
            petName: wuppyTitle,
            mapLookahead: mapLookahead,
            ascensionLevel: rs.AscensionLevel,
            pumpkinCandleCharges: pumpkinCandleCharges,
            hasUpgradedApotheosis: hasUpgradedApotheosis);

        if (_overlay == null || !_overlay.IsValid)
        {
            _overlay = new RestSiteOverlay(onAskAiClicked: () => TriggerRestSiteAi(bypassCache: true));
            room.AddChild(_overlay.RootNode);
        }

        _overlay.UpdateAnalysis(summary);
        _overlay.SetAiAdvice(null);
        ApplyRestSiteHighlight(room, summary);

        if (ModSettingsStore.Instance.EnableAiCoach && ModSettingsStore.Instance.AutoQueryDraftAndEvent)
        {
            TriggerRestSiteAi(bypassCache: false);
        }
    }

    private static void TriggerRestSiteAi(bool bypassCache)
    {
        if (_overlay == null || !_overlay.IsValid || _lastOptions.Count == 0) return;

        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null) return;

        CancelAi();
        _aiCts = new CancellationTokenSource();

        string bossName = StateReader.ReadBossDisplayName(rs);
        IReadOnlyList<RelicSnapshot> relics = StateReader.ReadRelics(player);
        MapLookaheadSnapshot? mapLookahead = StateReader.ReadMapLookahead(rs);
        string petSummary = StateReader.TryReadWuppyRelicHp(player, out int wHp, out int wMax, out string wTitle)
            ? $"{wTitle} {wHp}/{wMax}"
            : string.Empty;

        string prompt = AiCoachClient.BuildRestSitePrompt(
            StateReader.ReadCharacterDisplayName(player),
            rs.CurrentActIndex + 1,
            rs.TotalFloor,
            bossName,
            player.Creature.CurrentHp,
            player.Creature.MaxHp,
            player.Gold,
            relics,
            _lastOptions,
            _lastUpgradable,
            mapLookahead,
            petSummary);

        string cacheKey = $"rest|F{rs.TotalFloor}|HP{player.Creature.CurrentHp}|U{_lastUpgradable.Count}";
        RestSiteOverlay overlayRef = _overlay;

        AiCoachClient.Instance.RequestStreamingAdvice(
            cacheKey,
            prompt,
            _aiCts.Token,
            text => { if (overlayRef.IsValid) overlayRef.SetAiAdvice(text); },
            bypassCache: bypassCache);
    }

    private static void ApplyRestSiteHighlight(NRestSiteRoom room, RestSiteAnalysisSummary summary)
    {
        if (!GodotObject.IsInstanceValid(room)) return;
        UI.InGameHighlighter.ClearHighlightsInSubtree(room);
        if (!UI.InGameHighlighter.IsActive) return;

        RestSiteOptionEvaluation? top = summary.RankedOptions.FirstOrDefault();
        if (top == null) return;

        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(room) || !UI.InGameHighlighter.IsActive) return;
            UI.InGameHighlighter.ClearHighlightsInSubtree(room);
            var match = UI.InGameHighlighter
                .FindDescendantsOfType<MegaCrit.Sts2.Core.Nodes.RestSite.NRestSiteButton>(room)
                .FirstOrDefault(b => GodotObject.IsInstanceValid(b) && b.Option != null &&
                    string.Equals(b.Option.OptionId, top.OptionId, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                UI.InGameHighlighter.HighlightRecommended(match, "★ 推荐");
            }
        }).CallDeferred();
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
