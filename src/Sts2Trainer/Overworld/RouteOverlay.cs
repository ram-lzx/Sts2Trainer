using System;
using Godot;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.UI;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Draggable, resizable, native-font map route analysis + on-demand streaming AI Coach overlay.
/// </summary>
public sealed class RouteOverlay : IDisposable
{
    private readonly DraggableResizablePanel _panel;
    private readonly Button _askAiButton;
    private readonly VBoxContainer _listBox;
    private readonly PanelContainer _aiCard;
    private readonly Label _aiBodyLabel;
    private readonly Action<RouteBranchRecommendation>? _onBranchHovered;
    private readonly Action? _onBranchUnhovered;
    private RouteAnalysisSummary? _summary;

    public CanvasLayer RootNode => _panel.RootNode;
    public bool IsValid => _panel.IsValid;

    public RouteOverlay(
        Action onAskAiClicked,
        Action<RouteBranchRecommendation>? onBranchHovered = null,
        Action? onBranchUnhovered = null)
    {
        _onBranchHovered = onBranchHovered;
        _onBranchUnhovered = onBranchUnhovered;
        var defaultLayout = new PanelLayoutState
        {
            X = 24f,
            Y = 100f,
            Width = 440f,
            Height = 340f,
            IsExpanded = true
        };

        _panel = new DraggableResizablePanel(
            layoutKey: "route_hud",
            title: "局外 · 路线分析",
            canvasLayer: 94,
            defaultLayout: defaultLayout,
            accentBorderColor: new Color(0.45f, 0.78f, 0.72f, 0.90f));

        _askAiButton = _panel.AddTitleBarButton("问AI", onAskAiClicked);
        _panel.AddTitleBarButton("设置", SettingsOverlay.Open);
        _panel.ExpandedChanged += _ => Render();

        _listBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        _listBox.AddThemeConstantOverride("separation", 6);
        _panel.ContentBox.AddChild(_listBox);

        (_aiCard, _aiBodyLabel) = DraftCompareOverlay.CreateAiAdviceCard();
        _panel.ContentBox.AddChild(_aiCard);

        SyncAiVisibility(ModSettingsStore.Instance.EnableAiCoach);
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;
    }

    private void OnSettingsChanged(TrainerSettingsData s) => SyncAiVisibility(s.EnableAiCoach);

    private void SyncAiVisibility(bool aiEnabled)
    {
        if (!IsValid) return;
        _askAiButton.Visible = aiEnabled;
        if (!aiEnabled) _aiCard.Visible = false;
    }

    public void SetAiAdvice(string? text)
    {
        if (!IsValid) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            _aiCard.Visible = false;
            return;
        }

        _aiBodyLabel.Text = text;
        _aiCard.Visible = true;
    }

    public void UpdateAnalysis(RouteAnalysisSummary summary)
    {
        _summary = summary;
        Render();
    }

    private void Render()
    {
        if (!IsValid || _summary == null) return;

        _panel.SetTitle($"Act {_summary.ActNumber} 路线分析 · 血量 {_summary.HpRatio * 100:F0}% / {_summary.Gold}金");
        if (!_panel.IsExpanded) return;

        foreach (Node child in _listBox.GetChildren())
        {
            child.QueueFree();
        }

        _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel(
            $"建议策略: {_summary.SuggestedStyle}",
            13,
            new Color(0.65f, 0.94f, 0.88f),
            bold: true));

        _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel(
            "鼠标悬停下方分支卡片，可在地图上直接标出对应整条路线",
            11,
            new Color(0.74f, 0.78f, 0.82f),
            bold: false));

        if (_summary.Branches.Count == 0)
        {
            _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel("当前无可选分支路线（即将面对 Boss 或已结束）", 12, new Color(0.75f, 0.75f, 0.78f)));
            return;
        }

        foreach (RouteBranchRecommendation b in _summary.Branches)
        {
            _listBox.AddChild(BuildBranchCard(b));
        }
    }

    private PanelContainer BuildBranchCard(RouteBranchRecommendation b)
    {
        var card = new PanelContainer
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        Color border = b.Rank == 1
            ? new Color(0.48f, 0.94f, 0.64f, 0.92f)
            : new Color(0.38f, 0.42f, 0.48f, 0.78f);

        var normalStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.13f, 0.14f, 0.17f, 0.88f),
            BorderColor = border,
            BorderWidthLeft = b.Rank == 1 ? 3 : 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
            CornerRadiusBottomLeft = 5,
            CornerRadiusBottomRight = 5,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 5,
            ContentMarginBottom = 5
        };

        var hoverStyle = (StyleBoxFlat)normalStyle.Duplicate();
        hoverStyle.BgColor = new Color(0.20f, 0.22f, 0.26f, 0.96f);
        hoverStyle.BorderColor = new Color(1.0f, 0.86f, 0.34f, 1.0f);
        hoverStyle.BorderWidthLeft = 4;
        hoverStyle.BorderWidthRight = 2;
        hoverStyle.BorderWidthTop = 2;
        hoverStyle.BorderWidthBottom = 2;

        card.AddThemeStyleboxOverride("panel", normalStyle);

        card.Connect(Control.SignalName.MouseEntered, Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(card))
            {
                card.AddThemeStyleboxOverride("panel", hoverStyle);
            }
            _onBranchHovered?.Invoke(b);
        }));
        card.Connect(Control.SignalName.MouseExited, Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(card))
            {
                card.AddThemeStyleboxOverride("panel", normalStyle);
            }
            _onBranchUnhovered?.Invoke();
        }));

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 2);
        card.AddChild(vbox);

        string nextName = RouteAnalyzer.KindToChinese(b.NextKind);
        string header = $"#{b.Rank}  走第 {b.NextCol + 1} 列【{nextName}】 · {b.Tag}";
        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(
            header,
            14,
            b.Rank == 1 ? new Color(0.62f, 0.98f, 0.70f) : new Color(0.94f, 0.92f, 0.86f),
            bold: true));

        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel($"→ {b.OneLineReason}", 12, new Color(0.84f, 0.87f, 0.92f)));
        return card;
    }

    public void Dispose()
    {
        ModSettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
        _panel.Dispose();
    }
}
