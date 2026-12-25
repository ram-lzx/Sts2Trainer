using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Sts2Trainer.Core;
using Sts2Trainer.Settings;
using Sts2Trainer.State;

namespace Sts2Trainer.UI;

/// <summary>
/// Clean, high-signal Combat Tactical Coach UI.
/// Displays exact Power-aware defense, potion alerts, deck-control guidance (Headbutt/discard/exhaust/seek),
/// Lethal-first / Pareto turn plans with left-to-right multi-enemy labels, and optional streaming AI advice.
/// </summary>
public sealed class CombatHudOverlay : IDisposable
{
    private readonly DraggableResizablePanel _panel;
    private readonly Button _askAiButton;
    private readonly Label _defenseLine;
    private readonly Label _drawHintLine;
    private readonly Label _potionHintLine;
    private readonly Label _controlHintLine;
    private readonly VBoxContainer _plansBox;
    private readonly PanelContainer _aiCard;
    private readonly Label _aiBodyLabel;
    private readonly Label _replayLine;
    private readonly Label _toastLine;

    private CombatSolutionSummary? _lastSolution;
    private IReadOnlyList<ReplayAttemptRecord> _lastAttempts = Array.Empty<ReplayAttemptRecord>();

    public CanvasLayer RootNode => _panel.RootNode;
    public bool IsValid => _panel.IsValid;

    public CombatHudOverlay(Action onUndoClicked, Action onReplayClicked, Action onAskAiClicked)
    {
        var defaultLayout = new PanelLayoutState
        {
            X = 20f,
            Y = 110f,
            Width = 480f,
            Height = 320f,
            IsExpanded = false
        };

        _panel = new DraggableResizablePanel(
            layoutKey: "combat_hud",
            title: "战术复盘助手",
            canvasLayer: 95,
            defaultLayout: defaultLayout,
            accentBorderColor: new Color(0.76f, 0.64f, 0.38f, 0.90f));

        _askAiButton = _panel.AddTitleBarButton("问AI", () =>
        {
            if (!_panel.IsExpanded) _panel.ToggleExpanded();
            onAskAiClicked();
        });
        _panel.AddTitleBarButton("撤销一步", onUndoClicked);
        _panel.AddTitleBarButton("重演本战", onReplayClicked);
        _panel.AddTitleBarButton("设置", SettingsOverlay.Open);
        _panel.ExpandedChanged += _ => Render();

        _defenseLine = DraggableResizablePanel.CreateStyledLabel("等待战斗数据...", 15, Colors.White, bold: true);
        _drawHintLine = DraggableResizablePanel.CreateStyledLabel("", 13, new Color(0.55f, 0.88f, 1.0f), bold: false);
        _drawHintLine.Visible = false;

        _potionHintLine = DraggableResizablePanel.CreateStyledLabel("", 13, new Color(0.95f, 0.68f, 0.98f), bold: true);
        _potionHintLine.Visible = false;

        _controlHintLine = DraggableResizablePanel.CreateStyledLabel("", 12, new Color(0.98f, 0.88f, 0.56f), bold: false);
        _controlHintLine.Visible = false;

        _plansBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _plansBox.AddThemeConstantOverride("separation", 6);

        (_aiCard, _aiBodyLabel) = DraftCompareOverlay.CreateAiAdviceCard();

        _replayLine = DraggableResizablePanel.CreateStyledLabel("", 12, new Color(0.80f, 0.82f, 0.96f), bold: false);
        _replayLine.Visible = false;

        _toastLine = DraggableResizablePanel.CreateStyledLabel("", 12, new Color(1.0f, 0.78f, 0.45f), bold: false);
        _toastLine.Visible = false;

        _panel.ContentBox.AddChild(_defenseLine);
        _panel.ContentBox.AddChild(_potionHintLine);
        _panel.ContentBox.AddChild(_drawHintLine);
        _panel.ContentBox.AddChild(_controlHintLine);
        _panel.ContentBox.AddChild(_plansBox);
        _panel.ContentBox.AddChild(_aiCard);
        _panel.ContentBox.AddChild(_replayLine);
        _panel.ContentBox.AddChild(_toastLine);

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

    public void ToggleExpanded() => _panel.ToggleExpanded();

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

    public void UpdateSolution(CombatSolutionSummary solution, IReadOnlyList<ReplayAttemptRecord> attempts)
    {
        _lastSolution = solution;
        _lastAttempts = attempts;
        Render();
    }

    public void ShowStatusToast(string message)
    {
        if (!IsValid) return;
        _toastLine.Text = message;
        _toastLine.Visible = !string.IsNullOrWhiteSpace(message);
    }

    private void Render()
    {
        if (!IsValid || _lastSolution == null) return;

        DefenseOutcome d = _lastSolution.CurrentDefenseIfEndNow;
        string headerStatus = d.ExactHpLost > 0
            ? $"战术助手 · 预计掉血 -{d.ExactHpLost}"
            : "战术助手 · 当前安全";
        _panel.SetTitle(headerStatus);

        if (!_panel.IsExpanded) return;

        // 1. Exact defense line
        var extras = new List<string>();
        if (d.HandPenaltyDamage > 0) extras.Add($"含手牌惩罚{d.HandPenaltyDamage}");
        if (d.DisintegrationDamage > 0) extras.Add($"含瓦解{d.DisintegrationDamage}");
        if (d.DeathExplosionDamage > 0) extras.Add($"含亡语{d.DeathExplosionDamage}");
        if (d.PlatingBonus > 0) extras.Add($"覆甲+{d.PlatingBonus}");
        if (d.FrostBonus > 0) extras.Add($"冰球+{d.FrostBonus}");
        if (d.WuppyHpAbsorbed > 0) extras.Add($"瓦皮承伤{d.WuppyHpAbsorbed}");
        if (d.OstyHpAbsorbed > 0) extras.Add($"Osty承伤{d.OstyHpAbsorbed}");
        if (d.BuffersConsumed > 0) extras.Add($"缓冲抵{d.BuffersConsumed}次");
        string extraSuffix = extras.Count > 0 ? $" [{string.Join(" · ", extras)}]" : "";

        if (d.ExactHpLost > 0)
        {
            _defenseLine.Text = $"若立刻结束: 净掉血 -{d.ExactHpLost}  (来袭{d.TotalIncomingRaw} / 有效甲{d.EffectiveEndBlock}){extraSuffix}";
            _defenseLine.AddThemeColorOverride("font_color", new Color(1.0f, 0.48f, 0.45f));
        }
        else if (d.Overblock > 0 && (d.TotalIncomingRaw > 0 || d.DisintegrationDamage > 0))
        {
            _defenseLine.Text = $"若立刻结束: 安全 (溢出 +{d.Overblock} | 来袭{d.TotalIncomingRaw} / 有效甲{d.EffectiveEndBlock}){extraSuffix}";
            _defenseLine.AddThemeColorOverride("font_color", new Color(0.96f, 0.86f, 0.45f));
        }
        else
        {
            _defenseLine.Text = $"若立刻结束: 安全 (来袭{d.TotalIncomingRaw} / 有效甲{d.EffectiveEndBlock}){extraSuffix}";
            _defenseLine.AddThemeColorOverride("font_color", new Color(0.48f, 0.94f, 0.58f));
        }

        // 2. Potion alerts
        if (_lastSolution.SafePotionSuggestions.Count > 0)
        {
            _potionHintLine.Text = "药水提示: " + string.Join("\n", _lastSolution.SafePotionSuggestions);
            _potionHintLine.Visible = true;
        }
        else
        {
            _potionHintLine.Visible = false;
        }

        // 3. Playable draw reminder
        if (_lastSolution.HandHasPlayableDraw)
        {
            string drawList = string.Join("、", _lastSolution.PlayableDrawCardNames.Take(2));
            _drawHintLine.Text = $"手牌含过牌 ({drawList})：建议先抽牌看新信息，牌序将自动重算";
            _drawHintLine.Visible = true;
        }
        else
        {
            _drawHintLine.Visible = false;
        }

        // 4. Deck-control suggestions (Headbutt / Seek / Discard / Exhaust / Scry)
        if (_lastSolution.SafeControlSuggestions.Count > 0)
        {
            _controlHintLine.Text = string.Join("\n", _lastSolution.SafeControlSuggestions);
            _controlHintLine.Visible = true;
        }
        else
        {
            _controlHintLine.Visible = false;
        }

        // 5. Concise turn plans
        foreach (Node child in _plansBox.GetChildren())
        {
            child.QueueFree();
        }

        if (_lastSolution.RecommendedPlans.Count == 0)
        {
            _plansBox.AddChild(DraggableResizablePanel.CreateStyledLabel("当前无可用出牌序列", 13, new Color(0.70f, 0.70f, 0.70f)));
        }
        else
        {
            foreach (TurnPlanOption plan in _lastSolution.RecommendedPlans)
            {
                _plansBox.AddChild(BuildPlanCard(plan));
            }
        }

        // 6. Replay history comparison
        if (_lastAttempts.Count > 0)
        {
            string hist = string.Join("  |  ", _lastAttempts.TakeLast(3).Select(a => $"#{a.AttemptNumber} 掉{a.HpLost}"));
            _replayLine.Text = $"本战重演对比: {hist}";
            _replayLine.Visible = true;
        }
        else
        {
            _replayLine.Visible = false;
        }
    }

    private static PanelContainer BuildPlanCard(TurnPlanOption plan)
    {
        var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        Color border = plan.IsFullLethal
            ? new Color(0.98f, 0.78f, 0.25f, 0.95f)
            : plan.Tag.Contains("稳健")
                ? new Color(0.42f, 0.76f, 0.95f, 0.85f)
                : new Color(0.95f, 0.52f, 0.36f, 0.85f);

        card.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.14f, 0.135f, 0.17f, 0.88f),
            BorderColor = border,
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
            ContentMarginTop = 5,
            ContentMarginBottom = 5
        });

        var vbox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        vbox.AddThemeConstantOverride("separation", 3);
        card.AddChild(vbox);

        string killTxt = plan.EnemiesKilled > 0 ? $" · 击杀{plan.EnemiesKilled}" : "";
        string headerText = $"【{plan.Tag}】掉{plan.ExpectedHpLost} · 伤{plan.TotalDamageDealt}{killTxt} · 余{plan.RemainingEnergy}费";
        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(headerText, 13, border, bold: true));

        string stepsText = string.Join(" → ", plan.Steps.Select(s =>
            string.IsNullOrEmpty(s.TargetEnemyName) ? s.CardTitle : $"{s.CardTitle}({s.TargetEnemyName})"));
        vbox.AddChild(DraggableResizablePanel.CreateStyledLabel(stepsText, 13, new Color(0.93f, 0.93f, 0.95f), bold: false));

        return card;
    }

    public void Dispose()
    {
        ModSettingsStore.Instance.SettingsChanged -= OnSettingsChanged;
        _panel.Dispose();
    }
}
