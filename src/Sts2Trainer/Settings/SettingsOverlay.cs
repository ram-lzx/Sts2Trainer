using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Nodes;
using Sts2Trainer.AI;
using Sts2Trainer.UI;

namespace Sts2Trainer.Settings;

/// <summary>
/// Native-font settings window for toggling the 3 modules (局内 / 抓牌 / 局外)
/// and configuring the OpenAI-compatible AI Coach endpoint, model, API key, and auto-query toggle.
/// </summary>
public sealed class SettingsOverlay : IDisposable
{
    private static SettingsOverlay? _instance;

    private readonly CanvasLayer _layer;
    private readonly LineEdit _baseUrlInput;
    private readonly LineEdit _modelInput;
    private readonly LineEdit _apiKeyInput;
    private readonly Label _statusLabel;
    private CancellationTokenSource? _testCts;

    public bool IsValid => GodotObject.IsInstanceValid(_layer);

    public static void Toggle()
    {
        if (_instance != null && _instance.IsValid)
        {
            _instance.Dispose();
            _instance = null;
            return;
        }

        Open();
    }

    public static void Open()
    {
        if (_instance != null && _instance.IsValid)
        {
            return;
        }

        Node? parent = NGame.Instance;
        if (parent == null || !GodotObject.IsInstanceValid(parent))
        {
            return;
        }

        _instance = new SettingsOverlay();
        parent.AddChild(_instance._layer);
    }

    private SettingsOverlay()
    {
        _layer = new CanvasLayer
        {
            Name = "Sts2TrainerSettingsOverlay",
            Layer = 110
        };

        var root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(root);

        var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        root.AddChild(center);

        var panel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(540f, 520f),
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.085f, 0.08f, 0.105f, 0.96f),
            BorderColor = new Color(0.88f, 0.74f, 0.40f, 0.95f),
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 9,
            CornerRadiusTopRight = 9,
            CornerRadiusBottomLeft = 9,
            CornerRadiusBottomRight = 9,
            ShadowColor = new Color(0f, 0f, 0f, 0.65f),
            ShadowSize = 10,
            ContentMarginLeft = 18,
            ContentMarginRight = 18,
            ContentMarginTop = 14,
            ContentMarginBottom = 14
        });
        center.AddChild(panel);

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        panel.AddChild(scroll);

        var vbox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        vbox.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(vbox);

        // Header
        var headerRow = new HBoxContainer();
        vbox.AddChild(headerRow);

        var title = DraggableResizablePanel.CreateStyledLabel("Sts2Trainer 模块与 AI 设置", 18, new Color(0.98f, 0.86f, 0.52f), bold: true);
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        headerRow.AddChild(title);

        var closeBtn = DraggableResizablePanel.CreateStyledButton("关闭 (F10)", 13);
        closeBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(() =>
        {
            Dispose();
            if (_instance == this) _instance = null;
        }));
        headerRow.AddChild(closeBtn);

        TrainerSettingsData current = ModSettingsStore.Instance.Current;

        // Section 1: 3 Module Toggles
        CreateModuleToggle(
            "【局内】牌序求解与精确攻防",
            "斩杀优先 + 稳健/竞速帕累托牌序、覆甲/瓦解/缓冲结算、重演本战",
            current.EnableCombat,
            enabled => ModSettingsStore.Instance.Update(s => s.EnableCombat = enabled),
            vbox);

        CreateModuleToggle(
            "【抓牌】选牌协同与推荐排序",
            "双源语义解析 + 协同排序（可叠加 AI 教练实时流式点评）",
            current.EnableDraft,
            enabled => ModSettingsStore.Instance.Update(s => s.EnableDraft = enabled),
            vbox);

        CreateModuleToggle(
            "【局外】路线分析 + 事件 + 火堆决策",
            "地图分支规划、事件风险评估、火堆回血/升级决策（可叠加 AI 点评）",
            current.EnableOverworld,
            enabled => ModSettingsStore.Instance.Update(s => s.EnableOverworld = enabled),
            vbox);

        CreateModuleToggle(
            "【可选】辉眼模式（局内预读抽牌序与随机目标）",
            "默认关闭（零作弊）；开启后无副作用克隆 RNG 预演本回合真抽牌链、黑暗之拥连锁与随机目标命中",
            current.EnableClairvoyantLookahead,
            enabled => ModSettingsStore.Instance.Update(s => s.EnableClairvoyantLookahead = enabled),
            vbox);

        CreateModuleToggle(
            "【界面】游戏内推荐高亮（手牌①②③ / 选牌与选项★角标）",
            "在手牌、抓牌、事件、火堆与选牌网格上直接显示非遮挡角标（无头基准模式下自动禁用）",
            current.EnableInGameHighlights,
            enabled => ModSettingsStore.Instance.Update(s => s.EnableInGameHighlights = enabled),
            vbox);

        // Section 2: AI Coach Settings
        var aiPanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        aiPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.11f, 0.13f, 0.18f, 0.92f),
            BorderColor = new Color(0.42f, 0.68f, 0.92f, 0.82f),
            BorderWidthLeft = 2,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8
        });
        vbox.AddChild(aiPanel);

        var aiBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        aiBox.AddThemeConstantOverride("separation", 6);
        aiPanel.AddChild(aiBox);

        aiBox.AddChild(DraggableResizablePanel.CreateStyledLabel("AI 教练接入配置（OpenAI 兼容接口 / 本地代理）", 14, new Color(0.62f, 0.88f, 1.0f), bold: true));

        var toggleRow = new HBoxContainer();
        toggleRow.AddThemeConstantOverride("separation", 12);
        aiBox.AddChild(toggleRow);

        var enableAiToggle = CreateCompactCheck("启用 AI 教练", current.EnableAiCoach, v => ModSettingsStore.Instance.Update(s => s.EnableAiCoach = v));
        var autoToggle = CreateCompactCheck("选牌/事件/火堆自动问AI", current.AutoQueryDraftAndEvent, v => ModSettingsStore.Instance.Update(s => s.AutoQueryDraftAndEvent = v));
        toggleRow.AddChild(enableAiToggle);
        toggleRow.AddChild(autoToggle);

        var combatAutoToggle = CreateCompactCheck("局内每回合抽完牌自动问一次 AI", current.AutoQueryCombatTurnStart, v => ModSettingsStore.Instance.Update(s => s.AutoQueryCombatTurnStart = v));
        aiBox.AddChild(combatAutoToggle);

        _baseUrlInput = CreateLabeledInput(aiBox, "接口地址:", current.AiBaseUrl, "https://api.deepseek.com/v1");
        _modelInput = CreateLabeledInput(aiBox, "模型名称:", current.AiModel, "deepseek-chat");
        _apiKeyInput = CreateLabeledInput(aiBox, "API Key:", current.AiApiKey, "本地代理可留空，否则填 sk-...", secret: true);

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 8);
        aiBox.AddChild(actionRow);

        var saveBtn = DraggableResizablePanel.CreateStyledButton("保存 AI 配置", 13);
        saveBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(SaveAiFields));
        actionRow.AddChild(saveBtn);

        var testBtn = DraggableResizablePanel.CreateStyledButton("测试连通与延迟", 13);
        testBtn.Connect(BaseButton.SignalName.Pressed, Callable.From(RunConnectionTest));
        actionRow.AddChild(testBtn);

        _statusLabel = DraggableResizablePanel.CreateStyledLabel("", 12, new Color(0.75f, 0.92f, 0.78f));
        _statusLabel.Visible = false;
        aiBox.AddChild(_statusLabel);
    }

    private void SaveAiFields()
    {
        string url = _baseUrlInput.Text.Trim();
        string model = _modelInput.Text.Trim();
        string key = _apiKeyInput.Text.Trim();
        ModSettingsStore.Instance.Update(s =>
        {
            s.AiBaseUrl = url;
            s.AiModel = model;
            s.AiApiKey = key;
        });
        SetStatus("已保存 AI 配置到 settings.json", new Color(0.62f, 0.95f, 0.68f));
    }

    private void RunConnectionTest()
    {
        SaveAiFields();
        _testCts?.Cancel();
        _testCts = new CancellationTokenSource();
        CancellationToken ct = _testCts.Token;

        SetStatus("正在测试连接与响应延迟...", new Color(0.70f, 0.88f, 1.0f));
        _ = Task.Run(async () =>
        {
            string res = await AiCoachClient.Instance.TestConnectionAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            Callable.From(() =>
            {
                if (!IsValid) return;
                Color c = res.StartsWith("连接成功")
                    ? new Color(0.55f, 0.96f, 0.62f)
                    : new Color(1.0f, 0.55f, 0.50f);
                SetStatus(res, c);
            }).CallDeferred();
        }, ct);
    }

    private void SetStatus(string text, Color color)
    {
        if (!IsValid) return;
        _statusLabel.Text = text;
        _statusLabel.AddThemeColorOverride("font_color", color);
        _statusLabel.Visible = true;
    }

    private static CheckButton CreateCompactCheck(string label, bool initial, Action<bool> onChanged)
    {
        var chk = new CheckButton
        {
            Text = label,
            ButtonPressed = initial,
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        try { chk.ApplyLocaleFontSubstitution(FontType.Regular, "font"); } catch { }
        chk.AddThemeFontSizeOverride("font_size", 13);
        chk.AddThemeColorOverride("font_color", new Color(0.92f, 0.94f, 0.98f));
        chk.Connect(BaseButton.SignalName.Toggled, Callable.From<bool>(onChanged));
        return chk;
    }

    private static LineEdit CreateLabeledInput(VBoxContainer parent, string labelText, string initial, string placeholder, bool secret = false)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        parent.AddChild(row);

        var lbl = DraggableResizablePanel.CreateStyledLabel(labelText, 13, new Color(0.84f, 0.87f, 0.92f));
        lbl.CustomMinimumSize = new Vector2(76f, 0f);
        row.AddChild(lbl);

        var edit = new LineEdit
        {
            Text = initial,
            PlaceholderText = placeholder,
            Secret = secret,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        try { edit.ApplyLocaleFontSubstitution(FontType.Regular, "font"); } catch { }
        edit.AddThemeFontSizeOverride("font_size", 13);
        row.AddChild(edit);
        return edit;
    }

    private static void CreateModuleToggle(
        string title,
        string desc,
        bool initialValue,
        Action<bool> onToggled,
        VBoxContainer parent)
    {
        var rowPanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        rowPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.13f, 0.13f, 0.165f, 0.90f),
            BorderColor = new Color(0.35f, 0.35f, 0.42f, 0.75f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 5,
            ContentMarginBottom = 5
        });
        parent.AddChild(rowPanel);

        var rowBox = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        rowBox.AddThemeConstantOverride("separation", 2);
        rowPanel.AddChild(rowBox);

        var toggle = new CheckButton
        {
            Text = title,
            ButtonPressed = initialValue,
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        try { toggle.ApplyLocaleFontSubstitution(FontType.Bold, "font"); } catch { }
        toggle.AddThemeFontSizeOverride("font_size", 14);
        toggle.AddThemeColorOverride("font_color", new Color(0.95f, 0.93f, 0.86f));
        toggle.Connect(BaseButton.SignalName.Toggled, Callable.From<bool>(onToggled));
        rowBox.AddChild(toggle);

        rowBox.AddChild(DraggableResizablePanel.CreateStyledLabel(desc, 11, new Color(0.72f, 0.75f, 0.80f)));
    }

    public void Dispose()
    {
        _testCts?.Cancel();
        _testCts?.Dispose();
        if (GodotObject.IsInstanceValid(_layer))
        {
            _layer.QueueFree();
        }
    }
}
