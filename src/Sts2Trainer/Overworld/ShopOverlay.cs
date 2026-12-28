using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.State;
using Sts2Trainer.UI;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Draggable, resizable live Shop recommendation overlay styled consistently with EventOverlay/RestSiteOverlay.
/// </summary>
public sealed class ShopOverlay : IDisposable
{
    private readonly DraggableResizablePanel _panel;
    private readonly VBoxContainer _listBox;

    public CanvasLayer RootNode => _panel.RootNode;
    public bool IsValid => _panel.IsValid;

    public ShopOverlay()
    {
        var defaultLayout = new PanelLayoutState
        {
            X = 24f,
            Y = 96f,
            Width = 390f,
            Height = 360f,
            IsExpanded = true
        };

        _panel = new DraggableResizablePanel(
            layoutKey: "shop_hud",
            title: "局外 · 商店推荐",
            canvasLayer: 94,
            defaultLayout: defaultLayout,
            accentBorderColor: new Color(0.95f, 0.78f, 0.28f, 0.92f));

        _panel.AddTitleBarButton("设置", Settings.SettingsOverlay.Open);
        _listBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _listBox.AddThemeConstantOverride("separation", 5);
        _panel.ContentBox.AddChild(_listBox);
    }

    public void ShowRecommendations(
        int gold,
        int reserveGold,
        bool isAct3Clearance,
        int buyThreshold,
        IReadOnlyList<ShopItemEvaluation> evals)
    {
        if (!IsValid) return;
        _panel.SetTitle(isAct3Clearance ? "商店推荐 · 三层清仓" : "局外 · 商店推荐");
        if (!_panel.IsExpanded) return;

        foreach (Node child in _listBox.GetChildren())
        {
            child.QueueFree();
        }

        string status = $"金币 {gold}g · 购买门槛 {buyThreshold}";
        if (reserveGold > 0) status += $" · 黄金印留金 ≥{reserveGold}g";
        _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel(status, 12, new Color(0.92f, 0.86f, 0.68f)));

        if (isAct3Clearance)
        {
            _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel(
                "三层尾段清仓模式 (门槛52)：放宽药水与删牌上限",
                12,
                new Color(0.45f, 0.94f, 1.0f)));
        }

        var ordered = evals
            .OrderByDescending(e => e.IsAffordable && e.Score >= buyThreshold)
            .ThenByDescending(e => e.Score)
            .Take(8)
            .ToList();

        if (ordered.Count == 0)
        {
            _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel("货架已清空", 12, new Color(0.75f, 0.75f, 0.80f)));
            return;
        }

        int rank = 0;
        foreach (ShopItemEvaluation item in ordered)
        {
            rank++;
            bool recommended = item.IsAffordable && item.Score >= buyThreshold;
            string verdict = recommended ? "推荐购" : (!item.IsAffordable ? "买不起" : "跳过");
            Color border = recommended
                ? (rank == 1 ? new Color(0.98f, 0.80f, 0.25f, 0.95f) : new Color(0.42f, 0.88f, 0.98f, 0.88f))
                : new Color(0.40f, 0.40f, 0.46f, 0.70f);
            Color titleColor = recommended
                ? (rank == 1 ? new Color(1.0f, 0.90f, 0.45f) : new Color(0.68f, 0.95f, 1.0f))
                : new Color(0.76f, 0.76f, 0.80f);

            var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            card.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = new Color(0.12f, 0.13f, 0.17f, 0.88f),
                BorderColor = border,
                BorderWidthLeft = recommended ? 3 : 1,
                BorderWidthRight = 1,
                BorderWidthTop = 1,
                BorderWidthBottom = 1,
                CornerRadiusTopLeft = 5,
                CornerRadiusTopRight = 5,
                CornerRadiusBottomLeft = 5,
                CornerRadiusBottomRight = 5,
                ContentMarginLeft = 8,
                ContentMarginRight = 8,
                ContentMarginTop = 4,
                ContentMarginBottom = 4
            });

            var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            vbox.AddThemeConstantOverride("separation", 1);
            card.AddChild(vbox);

            string kindTag = item.Kind switch
            {
                ShopItemKind.CardRemoval => "删牌",
                ShopItemKind.Relic => "遗物",
                ShopItemKind.Potion => "药水",
                _ => "卡牌"
            };
            vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(
                $"[{item.Score}] {kindTag}·{item.Title} ({item.Cost}g) · {verdict}",
                13,
                titleColor,
                bold: recommended));
            if (!string.IsNullOrWhiteSpace(item.Reason))
            {
                vbox.AddChild(DraggableResizablePanel.CreateStyledLabel($"→ {item.Reason}", 11, new Color(0.84f, 0.86f, 0.90f)));
            }
            _listBox.AddChild(card);
        }
    }

    public void Dispose()
    {
        _panel.Dispose();
    }
}
