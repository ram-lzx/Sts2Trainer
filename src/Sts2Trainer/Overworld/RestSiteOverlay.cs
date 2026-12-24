using System;
using Godot;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.UI;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Draggable, resizable, native-font Rest Site (Campfire) advisor + streaming AI Coach overlay
/// (part of the 【局外】 module).
/// </summary>
public sealed class RestSiteOverlay : IDisposable
{
    private readonly DraggableResizablePanel _panel;
    private readonly Button _askAiButton;
    private readonly VBoxContainer _listBox;
    private readonly PanelContainer _aiCard;
    private readonly Label _aiBodyLabel;
    private RestSiteAnalysisSummary? _summary;

    public CanvasLayer RootNode => _panel.RootNode;
    public bool IsValid => _panel.IsValid;

    public RestSiteOverlay(Action onAskAiClicked)
    {
        var defaultLayout = new PanelLayoutState
        {
            X = 24f,
            Y = 100f,
            Width = 440f,
            Height = 340f,
            IsExpanded = true
        };

        _panel = new DraggableResizablePanel(
            layoutKey: "rest_site_hud",
            title: "局外 · 火堆决策",
            canvasLayer: 94,
            defaultLayout: defaultLayout,
            accentBorderColor: new Color(0.96f, 0.58f, 0.28f, 0.92f));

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
        if (!IsValid || !ModSettingsStore.Instance.EnableAiCoach) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            _aiCard.Visible = false;
            return;
        }

        _aiBodyLabel.Text = text;
        _aiCard.Visible = true;
    }

    public void UpdateAnalysis(RestSiteAnalysisSummary summary)
    {
        _summary = summary;
        Render();
    }

    private void Render()
    {
        if (!IsValid || _summary == null) return;

        _panel.SetTitle($"Act {_summary.ActNumber} 火堆决策 · HP {_summary.PlayerHp}/{_summary.PlayerMaxHp} ({_summary.HpRatio * 100:F0}%)");
        if (!_panel.IsExpanded) return;

        foreach (Node child in _listBox.GetChildren())
        {
            child.QueueFree();
        }

        foreach (RestSiteOptionEvaluation opt in _summary.RankedOptions)
        {
            _listBox.AddChild(BuildOptionCard(opt));
        }

        if (_summary.TopUpgradeSuggestions.Count > 0)
        {
            string upgText = "推荐优先升级: " + string.Join("  >  ", _summary.TopUpgradeSuggestions);
            _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel(upgText, 12, new Color(0.95f, 0.86f, 0.56f)));
        }
    }

    private static PanelContainer BuildOptionCard(RestSiteOptionEvaluation opt)
    {
        var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        Color border = opt.Rank == 1
            ? new Color(0.98f, 0.72f, 0.36f, 0.94f)
            : new Color(0.42f, 0.40f, 0.46f, 0.78f);

        card.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.14f, 0.125f, 0.15f, 0.88f),
            BorderColor = border,
            BorderWidthLeft = opt.Rank == 1 ? 3 : 1,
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

        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(
            $"#{opt.Rank}  [{opt.Score}]  {opt.Title}",
            14,
            opt.Rank == 1 ? new Color(1.0f, 0.84f, 0.48f) : new Color(0.94f, 0.92f, 0.88f),
            bold: true));
        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel($"→ {opt.OneLineReason}", 12, new Color(0.86f, 0.87f, 0.91f)));
        return card;
    }

    public void Dispose()
    {
        ModSettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
        _panel.Dispose();
    }
}
