using System;
using Godot;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.UI;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Draggable, resizable, native-font event decision advisor + streaming AI Coach overlay.
/// </summary>
public sealed class EventOverlay : IDisposable
{
    private readonly DraggableResizablePanel _panel;
    private readonly Button _askAiButton;
    private readonly VBoxContainer _listBox;
    private readonly PanelContainer _aiCard;
    private readonly Label _aiBodyLabel;
    private EventAnalysisSummary? _summary;

    public CanvasLayer RootNode => _panel.RootNode;
    public bool IsValid => _panel.IsValid;

    public EventOverlay(Action onAskAiClicked)
    {
        var defaultLayout = new PanelLayoutState
        {
            X = 24f,
            Y = 100f,
            Width = 440f,
            Height = 350f,
            IsExpanded = true
        };

        _panel = new DraggableResizablePanel(
            layoutKey: "event_hud",
            title: "局外 · 事件决策",
            canvasLayer: 94,
            defaultLayout: defaultLayout,
            accentBorderColor: new Color(0.70f, 0.56f, 0.90f, 0.92f));

        _askAiButton = _panel.AddTitleBarButton("问AI", onAskAiClicked);
        _panel.AddTitleBarButton("设置", SettingsOverlay.Open);
        _panel.ExpandedChanged += _ => Render();

        _listBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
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

    public void UpdateAnalysis(EventAnalysisSummary summary)
    {
        _summary = summary;
        Render();
    }

    private void Render()
    {
        if (!IsValid || _summary == null) return;

        _panel.SetTitle($"事件决策 · {_summary.EventTitle}");
        if (!_panel.IsExpanded) return;

        foreach (Node child in _listBox.GetChildren())
        {
            child.QueueFree();
        }

        _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel(
            $"当前状态: HP {_summary.PlayerHp}/{_summary.PlayerMaxHp} · {_summary.Gold}金 · 牌库{_summary.DeckSize}张",
            12,
            new Color(0.76f, 0.76f, 0.80f)));

        if (_summary.RankedOptions.Count == 0)
        {
            _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel("当前阶段无可选分支（点击继续即可）", 12, new Color(0.72f, 0.72f, 0.76f)));
            return;
        }

        foreach (EventOptionEvaluation opt in _summary.RankedOptions)
        {
            _listBox.AddChild(BuildOptionCard(opt));
        }
    }

    private static PanelContainer BuildOptionCard(EventOptionEvaluation opt)
    {
        var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        Color border = opt.RiskTag == "高风险"
            ? new Color(0.96f, 0.44f, 0.42f, 0.90f)
            : opt.Rank == 1
                ? new Color(0.55f, 0.94f, 0.65f, 0.92f)
                : new Color(0.42f, 0.40f, 0.50f, 0.78f);

        card.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.13f, 0.125f, 0.17f, 0.88f),
            BorderColor = border,
            BorderWidthLeft = opt.Rank == 1 || opt.RiskTag == "高风险" ? 3 : 1,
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
        });

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 2);
        card.AddChild(vbox);

        Color titleColor = opt.RiskTag == "高风险"
            ? new Color(1.0f, 0.62f, 0.58f)
            : opt.Rank == 1
                ? new Color(0.65f, 0.98f, 0.72f)
                : new Color(0.94f, 0.92f, 0.88f);

        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(
            $"#{opt.Rank}  [{opt.Score}]  {opt.Title}  ({opt.RiskTag})",
            14,
            titleColor,
            bold: true));
        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel($"→ {opt.OneLineReason}", 12, new Color(0.85f, 0.87f, 0.92f)));
        if (!string.IsNullOrWhiteSpace(opt.ClairvoyantPreview))
        {
            vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(opt.ClairvoyantPreview, 12, new Color(0.45f, 0.94f, 1.0f)));
        }
        return card;
    }

    public void Dispose()
    {
        ModSettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
        _panel.Dispose();
    }
}
