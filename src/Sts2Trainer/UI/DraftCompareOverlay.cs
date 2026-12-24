using System;
using Godot;
using Sts2Trainer.Core;
using Sts2Trainer.Settings;
using Sts2Trainer.State;

namespace Sts2Trainer.UI;

/// <summary>
/// Draggable, resizable, native-font Draft Synergy Ranker + streaming AI Coach overlay.
/// </summary>
public sealed class DraftCompareOverlay : IDisposable
{
    private readonly DraggableResizablePanel _panel;
    private readonly Button _askAiButton;
    private readonly VBoxContainer _listBox;
    private readonly PanelContainer _aiCard;
    private readonly Label _aiBodyLabel;
    private DraftRecommendationSummary? _summary;
    private string? _focusedCardId;

    public CanvasLayer RootNode => _panel.RootNode;
    public bool IsValid => _panel.IsValid;

    public DraftCompareOverlay(Action onAskAiClicked)
    {
        var defaultLayout = new PanelLayoutState
        {
            X = 24f,
            Y = 96f,
            Width = 440f,
            Height = 360f,
            IsExpanded = true
        };

        _panel = new DraggableResizablePanel(
            layoutKey: "draft_hud",
            title: "抓卡协同推荐",
            canvasLayer: 96,
            defaultLayout: defaultLayout,
            accentBorderColor: new Color(0.88f, 0.72f, 0.35f, 0.92f));

        _askAiButton = _panel.AddTitleBarButton("问AI", onAskAiClicked);
        _panel.AddTitleBarButton("设置", SettingsOverlay.Open);
        _panel.ExpandedChanged += _ => Render();

        _listBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _listBox.AddThemeConstantOverride("separation", 6);
        _panel.ContentBox.AddChild(_listBox);

        (_aiCard, _aiBodyLabel) = CreateAiAdviceCard();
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

    public static (PanelContainer Card, Label Body) CreateAiAdviceCard()
    {
        var card = new PanelContainer
        {
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        card.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.10f, 0.14f, 0.20f, 0.92f),
            BorderColor = new Color(0.38f, 0.76f, 0.98f, 0.90f),
            BorderWidthLeft = 3,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 5,
            CornerRadiusTopRight = 5,
            CornerRadiusBottomLeft = 5,
            CornerRadiusBottomRight = 5,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 6,
            ContentMarginBottom = 6
        });

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 3);
        card.AddChild(vbox);

        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel("AI 教练点评", 13, new Color(0.55f, 0.88f, 1.0f), bold: true));
        Label body = DraggableResizablePanel.CreateStyledLabel("", 12, new Color(0.92f, 0.95f, 0.98f));
        vbox.AddChild(body);
        return (card, body);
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

    public void SetRecommendation(DraftRecommendationSummary summary, string? focusedCardId = null)
    {
        _summary = summary;
        _focusedCardId = focusedCardId;
        Render();
    }

    public void SetFocusedCard(string? cardId)
    {
        _focusedCardId = cardId;
        Render();
    }

    private void Render()
    {
        if (!IsValid || _summary == null) return;

        DraftOptionScore? top = _summary.RankedOptions.Count > 0 ? _summary.RankedOptions[0] : null;
        _panel.SetTitle(top != null
            ? $"Act {_summary.ActNumber} 抓卡推荐 · 首选: {top.Title}"
            : $"Act {_summary.ActNumber} 抓卡推荐");

        if (!_panel.IsExpanded) return;

        foreach (Node child in _listBox.GetChildren())
        {
            child.QueueFree();
        }

        _listBox.AddChild(DraggableResizablePanel.CreateStyledLabel(
            $"当前牌库 {_summary.DeckSize} 张 (次轮有效 {_summary.Cycle2Size} 张)",
            12,
            new Color(0.75f, 0.74f, 0.70f)));

        foreach (DraftOptionScore opt in _summary.RankedOptions)
        {
            bool isFocused = !opt.IsSkip && !string.IsNullOrEmpty(_focusedCardId) &&
                             string.Equals(opt.CardId, _focusedCardId, StringComparison.OrdinalIgnoreCase);
            _listBox.AddChild(BuildOptionRow(opt, isFocused));
        }
    }

    private static PanelContainer BuildOptionRow(DraftOptionScore opt, bool isFocused)
    {
        var row = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        Color border = isFocused
            ? new Color(1.0f, 0.86f, 0.32f, 1.0f)
            : opt.Rank == 1
                ? new Color(0.48f, 0.92f, 0.60f, 0.88f)
                : new Color(0.38f, 0.38f, 0.44f, 0.75f);

        row.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = isFocused
                ? new Color(0.22f, 0.20f, 0.16f, 0.94f)
                : new Color(0.13f, 0.13f, 0.16f, 0.85f),
            BorderColor = border,
            BorderWidthLeft = opt.Rank == 1 || isFocused ? 3 : 1,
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

        var box = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 2);
        row.AddChild(box);

        Color titleColor = opt.Rank == 1
            ? new Color(0.62f, 0.98f, 0.68f)
            : opt.IsSkip
                ? new Color(0.80f, 0.78f, 0.75f)
                : new Color(0.95f, 0.92f, 0.85f);

        string header = $"#{opt.Rank}  [{opt.Score}]  {opt.Title}  ({opt.ShortTags})";
        box.AddChild(DraggableResizablePanel.CreateStyledLabel(header, 14, titleColor, bold: true));
        box.AddChild(DraggableResizablePanel.CreateStyledLabel($"→ {opt.OneLineReason}", 12, new Color(0.85f, 0.87f, 0.91f)));

        return row;
    }

    public void Dispose()
    {
        ModSettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
        _panel.Dispose();
    }
}
