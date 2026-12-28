using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereItems;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.UI;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Live Clairvoyant overlay for the Crystal Sphere minigame.
/// Strictly disabled in headless Benchmark mode and when EnableClairvoyantLookahead is false.
/// </summary>
[HarmonyPatch]
public static class CrystalSphereClairvoyantHooks
{
    public const string OverlayNodeName = "Sts2Trainer_CsOverlay";

    private static readonly FieldInfo? EntityField = AccessTools.Field(typeof(NCrystalSphereScreen), "_entity");
    private static readonly FieldInfo? CellContainerField = AccessTools.Field(typeof(NCrystalSphereScreen), "_cellContainer");
    private static readonly FieldInfo? BigBtnField = AccessTools.Field(typeof(NCrystalSphereScreen), "_bigDivinationButton");
    private static readonly FieldInfo? SmallBtnField = AccessTools.Field(typeof(NCrystalSphereScreen), "_smallDivinationButton");
    private static readonly FieldInfo? CardRarityField = AccessTools.Field(typeof(CrystalSphereCardReward), "_rarity");
    private static readonly FieldInfo? PotionRarityField = AccessTools.Field(typeof(CrystalSpherePotion), "_rarity");
    private static readonly FieldInfo? GoldIsBigField = AccessTools.Field(typeof(CrystalSphereGold), "_isBig");

    private static bool IsLiveClairvoyantActive =>
        !Benchmark.BenchmarkConfig.IsEnabled && ModSettingsStore.Instance.EnableClairvoyantLookahead;

    public static CrystalSphereMinigame? GetMinigame(NCrystalSphereScreen screen) =>
        EntityField?.GetValue(screen) as CrystalSphereMinigame;

    public static (int Width, int Height, bool[,] IsHidden, List<CrystalSphereItemSnapshot> Items) ReadGridState(CrystalSphereMinigame mg)
    {
        int w = mg.GridSize.X;
        int h = mg.GridSize.Y;
        var isHidden = new bool[w, h];
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++)
            {
                isHidden[x, y] = mg.cells[x, y].IsHidden;
            }
        }

        var items = new List<CrystalSphereItemSnapshot>(mg.Items.Count);
        foreach (CrystalSphereItem it in mg.Items)
        {
            CrystalSphereItemKind kind = ClassifyItem(it);
            items.Add(new CrystalSphereItemSnapshot(
                Kind: kind,
                X: it.Position.X,
                Y: it.Position.Y,
                Width: it.Size.X,
                Height: it.Size.Y,
                IsGood: it.IsGood));
        }

        return (w, h, isHidden, items);
    }

    private static CrystalSphereItemKind ClassifyItem(CrystalSphereItem it)
    {
        if (!it.IsGood || it is CrystalSphereCurse) return CrystalSphereItemKind.Curse;
        if (it is CrystalSphereRelic) return CrystalSphereItemKind.Relic;
        if (it is CrystalSphereCardReward cr)
        {
            if (CardRarityField?.GetValue(cr) is CardRarity r)
            {
                return r switch
                {
                    CardRarity.Rare => CrystalSphereItemKind.RareCard,
                    CardRarity.Uncommon => CrystalSphereItemKind.UncommonCard,
                    _ => CrystalSphereItemKind.CommonCard
                };
            }
            return CrystalSphereItemKind.CommonCard;
        }
        if (it is CrystalSpherePotion cp)
        {
            if (PotionRarityField?.GetValue(cp) is PotionRarity pr && pr == PotionRarity.Rare)
            {
                return CrystalSphereItemKind.RarePotion;
            }
            return CrystalSphereItemKind.CommonPotion;
        }
        if (it is CrystalSphereGold cg)
        {
            if (GoldIsBigField?.GetValue(cg) is bool isBig && isBig)
            {
                return CrystalSphereItemKind.BigGold;
            }
            return CrystalSphereItemKind.SmallGold;
        }
        return CrystalSphereItemKind.SmallGold;
    }

    [HarmonyPatch(typeof(NCrystalSphereScreen), nameof(NCrystalSphereScreen.AfterOverlayOpened))]
    [HarmonyPostfix]
    public static void AfterOpened(NCrystalSphereScreen __instance)
    {
        ScheduleRefresh(__instance);
    }

    [HarmonyPatch(typeof(NCrystalSphereScreen), "OnCellReleased")]
    [HarmonyPostfix]
    public static void AfterCellReleased(NCrystalSphereScreen __instance)
    {
        ScheduleRefresh(__instance);
    }

    [HarmonyPatch(typeof(NCrystalSphereScreen), "SetBigDivination")]
    [HarmonyPostfix]
    public static void AfterSetBig(NCrystalSphereScreen __instance)
    {
        ScheduleRefresh(__instance);
    }

    [HarmonyPatch(typeof(NCrystalSphereScreen), "SetSmallDivination")]
    [HarmonyPostfix]
    public static void AfterSetSmall(NCrystalSphereScreen __instance)
    {
        ScheduleRefresh(__instance);
    }

    [HarmonyPatch(typeof(NCrystalSphereScreen), nameof(NCrystalSphereScreen._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeExitTree(NCrystalSphereScreen __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        ClearScreenOverlays(__instance);
    }

    private static void ScheduleRefresh(NCrystalSphereScreen screen)
    {
        if (!IsLiveClairvoyantActive || !GodotObject.IsInstanceValid(screen)) return;
        try
        {
            Callable.From(() =>
            {
                if (!IsLiveClairvoyantActive || !GodotObject.IsInstanceValid(screen)) return;
                RefreshOverlay(screen);
            }).CallDeferred();
        }
        catch { }
    }

    private static void ClearScreenOverlays(NCrystalSphereScreen screen)
    {
        try
        {
            if (CellContainerField?.GetValue(screen) is Control container && GodotObject.IsInstanceValid(container))
            {
                foreach (NCrystalSphereCell cell in InGameHighlighter.FindDescendantsOfType<NCrystalSphereCell>(container))
                {
                    if (!GodotObject.IsInstanceValid(cell)) continue;
                    Node? old = cell.GetNodeOrNull(OverlayNodeName);
                    old?.QueueFree();
                }
            }
            if (BigBtnField?.GetValue(screen) is Control bigBtn && GodotObject.IsInstanceValid(bigBtn))
            {
                InGameHighlighter.ClearDirectHighlights(bigBtn);
            }
            if (SmallBtnField?.GetValue(screen) is Control smallBtn && GodotObject.IsInstanceValid(smallBtn))
            {
                InGameHighlighter.ClearDirectHighlights(smallBtn);
            }
        }
        catch { }
    }

    private static void RefreshOverlay(NCrystalSphereScreen screen)
    {
        try
        {
            ClearScreenOverlays(screen);
            CrystalSphereMinigame? mg = GetMinigame(screen);
            if (mg == null || mg.DivinationCount <= 0) return;

            var (w, h, isHidden, items) = ReadGridState(mg);
            if (CellContainerField?.GetValue(screen) is not Control container || !GodotObject.IsInstanceValid(container))
            {
                return;
            }

            // Build lookup of item kind per cell
            var cellKind = new CrystalSphereItemKind?[w, h];
            foreach (CrystalSphereItemSnapshot it in items)
            {
                for (int dx = 0; dx < it.Width; dx++)
                {
                    for (int dy = 0; dy < it.Height; dy++)
                    {
                        int cx = it.X + dx;
                        int cy = it.Y + dy;
                        if (cx >= 0 && cx < w && cy >= 0 && cy < h)
                        {
                            cellKind[cx, cy] = it.Kind;
                        }
                    }
                }
            }

            CrystalSphereMove? move = CrystalSphereSolver.ChooseNextMove(w, h, isHidden, items, mg.DivinationCount);
            List<NCrystalSphereCell> cells = InGameHighlighter.FindDescendantsOfType<NCrystalSphereCell>(container);
            foreach (NCrystalSphereCell cell in cells)
            {
                if (!GodotObject.IsInstanceValid(cell) || cell.Entity == null) continue;
                int x = cell.Entity.X;
                int y = cell.Entity.Y;
                if (x < 0 || x >= w || y < 0 || y >= h) continue;

                CrystalSphereItemKind? kind = cellKind[x, y];
                bool isTarget = move != null && move.X == x && move.Y == y;

                if (!cell.Entity.IsHidden && !isTarget) continue;
                if (kind == null && !isTarget) continue;

                var overlay = new Control
                {
                    Name = OverlayNodeName,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                overlay.SetAnchorsPreset(Control.LayoutPreset.FullRect);

                if (cell.Entity.IsHidden && kind.HasValue)
                {
                    bool isCurse = kind.Value == CrystalSphereItemKind.Curse;
                    Color tint = isCurse
                        ? new Color(0.92f, 0.22f, 0.22f, 0.42f)
                        : kind.Value == CrystalSphereItemKind.Relic
                            ? new Color(0.98f, 0.78f, 0.22f, 0.40f)
                            : new Color(0.24f, 0.85f, 0.50f, 0.34f);
                    var rect = new ColorRect
                    {
                        Color = tint,
                        MouseFilter = Control.MouseFilterEnum.Ignore
                    };
                    rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                    overlay.AddChild(rect);

                    var lbl = new Label
                    {
                        Text = CrystalSphereSolver.GetShortLabel(kind.Value),
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    lbl.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                    lbl.AddThemeFontSizeOverride("font_size", 11);
                    lbl.AddThemeColorOverride("font_color", Colors.White);
                    lbl.AddThemeColorOverride("font_outline_color", Colors.Black);
                    lbl.AddThemeConstantOverride("outline_size", 2);
                    overlay.AddChild(lbl);
                }

                if (isTarget && move != null)
                {
                    var border = new Panel
                    {
                        MouseFilter = Control.MouseFilterEnum.Ignore
                    };
                    border.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                    border.AddThemeStyleboxOverride("panel", new StyleBoxFlat
                    {
                        BgColor = new Color(0.15f, 0.90f, 1.0f, 0.16f),
                        BorderColor = new Color(0.20f, 0.95f, 1.0f, 0.98f),
                        BorderWidthLeft = 3,
                        BorderWidthRight = 3,
                        BorderWidthTop = 3,
                        BorderWidthBottom = 3
                    });
                    overlay.AddChild(border);

                    var badge = new Label
                    {
                        Text = move.UseBigTool ? "★大" : "★小",
                        MouseFilter = Control.MouseFilterEnum.Ignore,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    badge.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                    badge.AddThemeFontSizeOverride("font_size", 12);
                    badge.AddThemeColorOverride("font_color", new Color(1.0f, 0.95f, 0.45f));
                    badge.AddThemeColorOverride("font_outline_color", Colors.Black);
                    badge.AddThemeConstantOverride("outline_size", 3);
                    overlay.AddChild(badge);
                }

                cell.AddChild(overlay);
            }

            if (move != null)
            {
                Control? recBtn = move.UseBigTool
                    ? BigBtnField?.GetValue(screen) as Control
                    : SmallBtnField?.GetValue(screen) as Control;
                if (recBtn != null && GodotObject.IsInstanceValid(recBtn))
                {
                    InGameHighlighter.HighlightRecommended(recBtn, move.UseBigTool ? "★ 选大" : "★ 选小");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] CrystalSphereClairvoyantHooks refresh error: {ex.Message}");
        }
    }
}
