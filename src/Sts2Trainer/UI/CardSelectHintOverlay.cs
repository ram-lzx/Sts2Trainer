using System;
using System.Collections.Generic;
using Godot;
using Sts2Trainer.State;

namespace Sts2Trainer.UI;

public sealed record CardSelectHintItem(int Rank, string Title, int Score, string Reason);

/// <summary>
/// Compact draggable overlay showing deterministic Top-3 card selection recommendations
/// during in-hand (Burning Pact / True Grit / Armaments) and grid (Deck / Discard / Simple) selections.
/// </summary>
public sealed class CardSelectHintOverlay : IDisposable
{
    private readonly DraggableResizablePanel _panel;

    public CanvasLayer RootNode => _panel.RootNode;
    public bool IsValid => _panel.IsValid;

    public CardSelectHintOverlay()
    {
        _panel = new DraggableResizablePanel(
            layoutKey: "CardSelectHint",
            title: "选牌推荐",
            canvasLayer: 96,
            defaultLayout: new PanelLayoutState
            {
                X = 1480f,
                Y = 120f,
                Width = 360f,
                Height = 250f,
                IsExpanded = true
            },
            accentBorderColor: new Color(0.95f, 0.78f, 0.28f, 0.92f));
    }

    public void UpdateHints(string headerTitle, IReadOnlyList<CardSelectHintItem> items)
    {
        if (!IsValid) return;
        _panel.SetTitle($"选牌推荐 · {headerTitle}");
        foreach (Node child in _panel.ContentBox.GetChildren())
        {
            _panel.ContentBox.RemoveChild(child);
            child.QueueFree();
        }

        if (items.Count == 0)
        {
            _panel.ContentBox.AddChild(DraggableResizablePanel.CreateStyledLabel("无可评分候选牌", 13, new Color(0.75f, 0.78f, 0.84f)));
            return;
        }

        for (int i = 0; i < Math.Min(4, items.Count); i++)
        {
            CardSelectHintItem item = items[i];
            bool isTop = i == 0;

            var rowPanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
            rowPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = isTop ? new Color(0.20f, 0.17f, 0.08f, 0.92f) : new Color(0.12f, 0.13f, 0.17f, 0.86f),
                BorderColor = isTop ? new Color(0.96f, 0.78f, 0.26f, 0.90f) : new Color(0.32f, 0.36f, 0.44f, 0.65f),
                BorderWidthLeft = isTop ? 3 : 1,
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
            vbox.AddThemeConstantOverride("separation", 2);
            rowPanel.AddChild(vbox);

            string prefix = isTop ? "★ #1" : $"#{item.Rank}";
            Color titleColor = isTop ? new Color(1.0f, 0.88f, 0.45f) : new Color(0.88f, 0.92f, 0.98f);
            vbox.AddChild(DraggableResizablePanel.CreateStyledLabel($"{prefix}  {item.Title}  [{item.Score}分]", 13, titleColor, bold: isTop));

            if (!string.IsNullOrWhiteSpace(item.Reason))
            {
                vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(item.Reason, 11, new Color(0.76f, 0.82f, 0.88f)));
            }

            _panel.ContentBox.AddChild(rowPanel);
        }
    }

    public void Dispose()
    {
        _panel.Dispose();
    }
}
