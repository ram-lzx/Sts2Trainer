using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.AI;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Hooks NMapScreen.Open / Close to show Route Analysis + on-demand "问AI" strategy advice when 【局外】 is enabled.
/// </summary>
[HarmonyPatch]
public static class MapRouteHooks
{
    private static WeakReference<NMapScreen>? _activeMapRef;
    private static RouteOverlay? _overlay;
    private static RouteAnalysisSummary? _lastSummary;
    private static CancellationTokenSource? _aiCts;

    static MapRouteHooks()
    {
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;
    }

    private static void OnSettingsChanged(TrainerSettingsData settings)
    {
        if (!settings.EnableOverworld)
        {
            HideOverlay();
        }
        else if (_activeMapRef != null && _activeMapRef.TryGetTarget(out NMapScreen? screen) &&
                 GodotObject.IsInstanceValid(screen) && screen.IsOpen)
        {
            ShowOrRefresh(screen);
        }
    }

    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
    [HarmonyPostfix]
    public static void AfterMapOpen(NMapScreen __instance)
    {
        try
        {
            _activeMapRef = new WeakReference<NMapScreen>(__instance);
            if (!ModSettingsStore.Instance.EnableOverworld)
            {
                HideOverlay();
                return;
            }

            ShowOrRefresh(__instance);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] MapRouteHooks.AfterMapOpen error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Close))]
    [HarmonyPostfix]
    public static void AfterMapClose()
    {
        HideOverlay();
    }

    private static void ShowOrRefresh(NMapScreen screen)
    {
        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null || rs.Map is NullActMap) return;

        List<MapNodeSnapshot> nodes = new();
        foreach (MapPoint pt in rs.Map.GetAllMapPoints())
        {
            var children = pt.Children.Select(c => (c.coord.col, c.coord.row)).ToList();
            nodes.Add(new MapNodeSnapshot(pt.coord.col, pt.coord.row, MapKind(pt.PointType), children));
        }

        List<(int Col, int Row)> nextCandidates;
        int currentRow;
        if (rs.CurrentMapPoint != null)
        {
            currentRow = rs.CurrentMapPoint.coord.row;
            nextCandidates = rs.CurrentMapPoint.Children
                .Select(c => (c.coord.col, c.coord.row))
                .OrderBy(c => c.col)
                .ToList();
        }
        else
        {
            currentRow = -1;
            nextCandidates = rs.Map.startMapPoints
                .Select(p => (p.coord.col, p.coord.row))
                .OrderBy(c => c.col)
                .ToList();
        }

        RouteAnalysisSummary summary = RouteAnalyzer.Analyze(
            allNodes: nodes,
            nextCandidates: nextCandidates,
            actIndex: rs.CurrentActIndex,
            currentRow: currentRow,
            playerHp: player.Creature.CurrentHp,
            playerMaxHp: player.Creature.MaxHp,
            gold: player.Gold);
        _lastSummary = summary;

        if (_overlay == null || !_overlay.IsValid)
        {
            _overlay = new RouteOverlay(onAskAiClicked: TriggerRouteAi);
            screen.AddChild(_overlay.RootNode);
        }

        _overlay.UpdateAnalysis(summary);
    }

    private static void TriggerRouteAi()
    {
        if (_overlay == null || !_overlay.IsValid || _lastSummary == null || _lastSummary.Branches.Count == 0) return;

        Player? player = StateReader.GetLocalPlayer();
        RunState? rs = player?.RunState as RunState;
        if (player == null || rs == null) return;

        CancelAi();
        _aiCts = new CancellationTokenSource();

        string bossName = StateReader.ReadBossDisplayName(rs);
        IReadOnlyList<RelicSnapshot> relics = StateReader.ReadRelics(player);

        string prompt = AiCoachClient.BuildRoutePrompt(
            StateReader.ReadCharacterDisplayName(player),
            rs.CurrentActIndex + 1,
            bossName,
            player.Creature.CurrentHp,
            player.Creature.MaxHp,
            player.Gold,
            player.Deck.Cards.Count,
            relics,
            _lastSummary);

        string cacheKey = $"route|A{rs.CurrentActIndex}|R{_lastSummary.CurrentRow}|HP{player.Creature.CurrentHp}|G{player.Gold}";
        RouteOverlay overlayRef = _overlay;

        AiCoachClient.Instance.RequestStreamingAdvice(
            cacheKey,
            prompt,
            _aiCts.Token,
            text => { if (overlayRef.IsValid) overlayRef.SetAiAdvice(text); },
            bypassCache: false);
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

    private static RouteNodeKind MapKind(MapPointType type) => type switch
    {
        MapPointType.Unknown => RouteNodeKind.Unknown,
        MapPointType.Shop => RouteNodeKind.Shop,
        MapPointType.Treasure => RouteNodeKind.Treasure,
        MapPointType.RestSite => RouteNodeKind.RestSite,
        MapPointType.Monster => RouteNodeKind.Monster,
        MapPointType.Elite => RouteNodeKind.Elite,
        MapPointType.Boss => RouteNodeKind.Boss,
        MapPointType.Ancient => RouteNodeKind.Ancient,
        _ => RouteNodeKind.Other
    };
}
