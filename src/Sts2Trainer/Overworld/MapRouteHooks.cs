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
    private static Control? _highlightLayer;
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
            if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableOverworld)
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

        IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
        RouteAnalysisSummary summary = RouteAnalyzer.Analyze(
            allNodes: nodes,
            nextCandidates: nextCandidates,
            actIndex: rs.CurrentActIndex,
            currentRow: currentRow,
            playerHp: player.Creature.CurrentHp,
            playerMaxHp: player.Creature.MaxHp,
            gold: player.Gold,
            currentDeck: deck,
            relicCount: player.Relics.Count,
            ascensionLevel: rs.AscensionLevel);
        _lastSummary = summary;

        if (_overlay == null || !_overlay.IsValid)
        {
            _overlay = new RouteOverlay(
                onAskAiClicked: TriggerRouteAi,
                onBranchHovered: HighlightBranchOnMap,
                onBranchUnhovered: ClearMapHighlight);
            screen.AddChild(_overlay.RootNode);
        }

        ClearMapHighlight();
        _overlay.UpdateAnalysis(summary);
    }

    private static void HighlightBranchOnMap(RouteBranchRecommendation branch)
    {
        try
        {
            ClearMapHighlight();
            if (_activeMapRef == null || !_activeMapRef.TryGetTarget(out NMapScreen? screen) || !GodotObject.IsInstanceValid(screen))
            {
                return;
            }

            Control? theMap = screen.GetNodeOrNull<Control>("TheMap");
            Control? pointsContainer = screen.GetNodeOrNull<Control>("TheMap/Points");
            if (theMap == null || pointsContainer == null || !GodotObject.IsInstanceValid(theMap) || !GodotObject.IsInstanceValid(pointsContainer))
            {
                return;
            }

            // Build lookup of every NMapPoint center in TheMap local coordinates
            var coordCenters = new Dictionary<(int Col, int Row), Vector2>();
            foreach (Node child in pointsContainer.GetChildren())
            {
                if (child is NMapPoint mp && mp.Point != null)
                {
                    Vector2 center = pointsContainer.Position + mp.Position + mp.Size * 0.5f;
                    coordCenters[(mp.Point.coord.col, mp.Point.coord.row)] = center;
                }
            }

            var pathCoords = new List<(int Col, int Row)>();
            Player? player = StateReader.GetLocalPlayer();
            if (player?.RunState is RunState rs && rs.CurrentMapPoint != null)
            {
                pathCoords.Add((rs.CurrentMapPoint.coord.col, rs.CurrentMapPoint.coord.row));
            }

            if (branch.SafeBalancedPath.Count > 0)
            {
                foreach ((int c, int r) in branch.SafeBalancedPath)
                {
                    pathCoords.Add((c, r));
                }
            }
            else
            {
                pathCoords.Add((branch.NextCol, branch.NextRow));
            }

            var pts = new List<Vector2>();
            foreach (var coord in pathCoords)
            {
                if (coordCenters.TryGetValue(coord, out Vector2 pos))
                {
                    pts.Add(pos);
                }
            }

            if (pts.Count == 0) return;

            var layer = new Control
            {
                Name = "Sts2TrainerRouteHighlight",
                MouseFilter = Control.MouseFilterEnum.Ignore,
                ZIndex = 65
            };
            theMap.AddChild(layer);
            _highlightLayer = layer;

            Color mainColor = branch.Rank == 1
                ? new Color(1.0f, 0.86f, 0.28f, 0.96f)
                : new Color(0.38f, 0.92f, 1.0f, 0.94f);
            Color glowColor = new Color(mainColor.R, mainColor.G, mainColor.B, 0.30f);

            if (pts.Count >= 2)
            {
                var glowLine = new Line2D
                {
                    Width = 13f,
                    DefaultColor = glowColor,
                    JointMode = Line2D.LineJointMode.Round,
                    BeginCapMode = Line2D.LineCapMode.Round,
                    EndCapMode = Line2D.LineCapMode.Round
                };
                var coreLine = new Line2D
                {
                    Width = 5f,
                    DefaultColor = mainColor,
                    JointMode = Line2D.LineJointMode.Round,
                    BeginCapMode = Line2D.LineCapMode.Round,
                    EndCapMode = Line2D.LineCapMode.Round
                };
                foreach (Vector2 p in pts)
                {
                    glowLine.AddPoint(p);
                    coreLine.AddPoint(p);
                }
                layer.AddChild(glowLine);
                layer.AddChild(coreLine);
            }

            // Highlight rings around every node on the recommended path (extra prominent on immediate next node!)
            (int Col, int Row) nextTarget = (branch.NextCol, branch.NextRow);
            foreach (var coord in branch.SafeBalancedPath.Count > 0 ? branch.SafeBalancedPath : new[] { nextTarget })
            {
                if (!coordCenters.TryGetValue(coord, out Vector2 center)) continue;
                bool isNext = coord == nextTarget;
                float diameter = isNext ? 62f : 44f;
                int borderW = isNext ? 4 : 2;
                Color ringColor = isNext ? new Color(1.0f, 0.90f, 0.30f, 1.0f) : mainColor;

                var ring = new Panel
                {
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    Position = center - new Vector2(diameter * 0.5f, diameter * 0.5f),
                    Size = new Vector2(diameter, diameter)
                };
                ring.AddThemeStyleboxOverride("panel", new StyleBoxFlat
                {
                    BgColor = new Color(ringColor.R, ringColor.G, ringColor.B, isNext ? 0.22f : 0.10f),
                    BorderColor = ringColor,
                    BorderWidthLeft = borderW,
                    BorderWidthRight = borderW,
                    BorderWidthTop = borderW,
                    BorderWidthBottom = borderW,
                    CornerRadiusTopLeft = (int)(diameter * 0.5f),
                    CornerRadiusTopRight = (int)(diameter * 0.5f),
                    CornerRadiusBottomLeft = (int)(diameter * 0.5f),
                    CornerRadiusBottomRight = (int)(diameter * 0.5f)
                });
                layer.AddChild(ring);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] MapRouteHooks.HighlightBranchOnMap error: {ex.Message}");
        }
    }

    private static void ClearMapHighlight()
    {
        if (_highlightLayer != null && GodotObject.IsInstanceValid(_highlightLayer))
        {
            _highlightLayer.QueueFree();
        }
        _highlightLayer = null;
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
        ClearMapHighlight();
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
