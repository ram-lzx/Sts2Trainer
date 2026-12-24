using System;
using Godot;
using MegaCrit.Sts2.Core.Localization.Fonts;
using Sts2Trainer.State;

namespace Sts2Trainer.UI;

/// <summary>
/// Reusable, native-font, mouse-draggable, corner-resizable, collapsible floating window
/// built purely from native Godot Controls and Callable signal hooks (zero Godot Source Generator dependency).
/// Remembers position, size, and collapse state across sessions via UiLayoutStore.
/// </summary>
public sealed class DraggableResizablePanel : IDisposable
{
    private const float CollapsedHeight = 38f;
    private const float MinWidth = 300f;
    private const float MinHeight = 140f;
    private const float MaxWidth = 960f;
    private const float MaxHeight = 760f;

    private readonly string _layoutKey;
    private readonly CanvasLayer _layer;
    private readonly PanelContainer _window;
    private readonly HBoxContainer _titleBar;
    private readonly Label _titleLabel;
    private readonly Button _toggleButton;
    private readonly Control _bodyWrapper;
    private readonly VBoxContainer _contentBox;
    private readonly Control _resizeGrip;

    private bool _isExpanded;
    private Vector2 _expandedSize;
    private bool _isDragging;
    private Vector2 _dragOffset;
    private bool _isResizing;
    private Vector2 _resizeStartMouse;
    private Vector2 _resizeStartSize;

    public CanvasLayer RootNode => _layer;
    public VBoxContainer ContentBox => _contentBox;
    public HBoxContainer TitleBar => _titleBar;
    public bool IsExpanded => _isExpanded;
    public bool IsValid => GodotObject.IsInstanceValid(_layer) && GodotObject.IsInstanceValid(_window);

    public event Action<bool>? ExpandedChanged;

    public DraggableResizablePanel(
        string layoutKey,
        string title,
        int canvasLayer,
        PanelLayoutState defaultLayout,
        Color accentBorderColor)
    {
        _layoutKey = layoutKey;
        PanelLayoutState layout = UiLayoutStore.Instance.GetOrDefault(layoutKey, defaultLayout);
        _isExpanded = layout.IsExpanded;
        _expandedSize = new Vector2(
            Math.Clamp(layout.Width, MinWidth, MaxWidth),
            Math.Clamp(layout.Height, MinHeight, MaxHeight));

        _layer = new CanvasLayer
        {
            Name = $"Sts2Trainer_{layoutKey}",
            Layer = canvasLayer
        };

        var root = new Control
        {
            Name = "OverlayRoot",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _layer.AddChild(root);

        _window = new PanelContainer
        {
            Name = "FloatingWindow",
            MouseFilter = Control.MouseFilterEnum.Stop,
            Position = new Vector2(Math.Max(8f, layout.X), Math.Max(8f, layout.Y)),
            CustomMinimumSize = new Vector2(MinWidth, CollapsedHeight)
        };

        var panelStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.09f, 0.085f, 0.105f, 0.92f),
            BorderColor = accentBorderColor,
            BorderWidthLeft = 2,
            BorderWidthRight = 2,
            BorderWidthTop = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 7,
            CornerRadiusTopRight = 7,
            CornerRadiusBottomLeft = 7,
            CornerRadiusBottomRight = 7,
            ShadowColor = new Color(0f, 0f, 0f, 0.50f),
            ShadowSize = 6,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 6,
            ContentMarginBottom = 6
        };
        _window.AddThemeStyleboxOverride("panel", panelStyle);
        root.AddChild(_window);

        var outerVBox = new VBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        outerVBox.AddThemeConstantOverride("separation", 6);
        _window.AddChild(outerVBox);

        // Title bar (drag handle + action buttons)
        _titleBar = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.Move
        };
        _titleBar.AddThemeConstantOverride("separation", 6);
        _titleBar.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(OnTitleBarGuiInput));
        outerVBox.AddChild(_titleBar);

        _titleLabel = CreateStyledLabel(title, 15, new Color(0.96f, 0.86f, 0.60f), bold: true);
        _titleLabel.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _titleLabel.MouseFilter = Control.MouseFilterEnum.Ignore;
        _titleBar.AddChild(_titleLabel);

        _toggleButton = CreateStyledButton("", 13);
        _toggleButton.Connect(BaseButton.SignalName.Pressed, Callable.From(ToggleExpanded));
        _titleBar.AddChild(_toggleButton);

        // Expandable body (ScrollContainer + bottom-right resize grip)
        _bodyWrapper = new VBoxContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        ((VBoxContainer)_bodyWrapper).AddThemeConstantOverride("separation", 4);
        outerVBox.AddChild(_bodyWrapper);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        _bodyWrapper.AddChild(scroll);

        _contentBox = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        _contentBox.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(_contentBox);

        // Bottom resize bar
        var footerRow = new HBoxContainer
        {
            MouseFilter = Control.MouseFilterEnum.Pass
        };
        _bodyWrapper.AddChild(footerRow);

        var hint = CreateStyledLabel("拖动标题移动 · 拖动右下角缩放", 11, new Color(0.62f, 0.60f, 0.56f), bold: false);
        hint.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        hint.MouseFilter = Control.MouseFilterEnum.Ignore;
        footerRow.AddChild(hint);

        var gripLabel = CreateStyledLabel("◢", 13, new Color(0.85f, 0.75f, 0.48f), bold: true);
        gripLabel.MouseFilter = Control.MouseFilterEnum.Stop;
        gripLabel.MouseDefaultCursorShape = Control.CursorShape.Fdiagsize;
        gripLabel.CustomMinimumSize = new Vector2(22f, 18f);
        gripLabel.HorizontalAlignment = HorizontalAlignment.Right;
        gripLabel.Connect(Control.SignalName.GuiInput, Callable.From<InputEvent>(OnResizeGripGuiInput));
        footerRow.AddChild(gripLabel);
        _resizeGrip = gripLabel;

        ApplyWindowGeometry();
    }

    public Button AddTitleBarButton(string text, Action onClick)
    {
        Button btn = CreateStyledButton(text, 13);
        btn.Connect(BaseButton.SignalName.Pressed, Callable.From(onClick));
        // Insert right before the collapse toggle button
        _titleBar.AddChild(btn);
        _titleBar.MoveChild(btn, Math.Max(0, _titleBar.GetChildCount() - 2));
        return btn;
    }

    public void SetTitle(string title)
    {
        if (IsValid)
        {
            _titleLabel.Text = title;
        }
    }

    public void ToggleExpanded()
    {
        if (!IsValid) return;
        _isExpanded = !_isExpanded;
        ApplyWindowGeometry();
        PersistLayout();
        ExpandedChanged?.Invoke(_isExpanded);
    }

    public static Label CreateStyledLabel(string text, int fontSize, Color color, bool bold = false)
    {
        var label = new Label
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        ApplyGameFont(label, bold ? FontType.Bold : FontType.Regular, "font");
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    public static Button CreateStyledButton(string text, int fontSize)
    {
        var btn = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand
        };
        ApplyGameFont(btn, FontType.Bold, "font");
        btn.AddThemeFontSizeOverride("font_size", fontSize);
        btn.AddThemeColorOverride("font_color", new Color(0.95f, 0.90f, 0.78f));

        var normal = new StyleBoxFlat
        {
            BgColor = new Color(0.18f, 0.17f, 0.22f, 0.95f),
            BorderColor = new Color(0.68f, 0.58f, 0.36f, 0.85f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 8,
            ContentMarginRight = 8,
            ContentMarginTop = 2,
            ContentMarginBottom = 2
        };
        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = new Color(0.28f, 0.25f, 0.32f, 1.0f);
        hover.BorderColor = new Color(0.95f, 0.82f, 0.45f, 1.0f);

        btn.AddThemeStyleboxOverride("normal", normal);
        btn.AddThemeStyleboxOverride("hover", hover);
        btn.AddThemeStyleboxOverride("pressed", hover);
        return btn;
    }

    private static void ApplyGameFont(Control control, FontType type, StringName themeFontName)
    {
        try
        {
            control.ApplyLocaleFontSubstitution(type, themeFontName);
        }
        catch
        {
            // Fallback to default font if localization manager isn't ready
        }
    }

    private void OnTitleBarGuiInput(InputEvent ev)
    {
        if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                _isDragging = true;
                _dragOffset = _window.GetGlobalMousePosition() - _window.Position;
            }
            else if (_isDragging)
            {
                _isDragging = false;
                ClampPositionToViewport();
                PersistLayout();
            }
        }
        else if (ev is InputEventMouseMotion && _isDragging)
        {
            _window.Position = _window.GetGlobalMousePosition() - _dragOffset;
            ClampPositionToViewport();
        }
    }

    private void OnResizeGripGuiInput(InputEvent ev)
    {
        if (!_isExpanded) return;

        if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                _isResizing = true;
                _resizeStartMouse = _window.GetGlobalMousePosition();
                _resizeStartSize = _expandedSize;
            }
            else if (_isResizing)
            {
                _isResizing = false;
                PersistLayout();
            }
        }
        else if (ev is InputEventMouseMotion && _isResizing)
        {
            Vector2 delta = _window.GetGlobalMousePosition() - _resizeStartMouse;
            _expandedSize = new Vector2(
                Math.Clamp(_resizeStartSize.X + delta.X, MinWidth, MaxWidth),
                Math.Clamp(_resizeStartSize.Y + delta.Y, MinHeight, MaxHeight));
            ApplyWindowGeometry();
        }
    }

    private void ApplyWindowGeometry()
    {
        if (!IsValid) return;

        _bodyWrapper.Visible = _isExpanded;
        _toggleButton.Text = _isExpanded ? "收起" : "展开";

        if (_isExpanded)
        {
            _window.CustomMinimumSize = _expandedSize;
            _window.Size = _expandedSize;
        }
        else
        {
            float collapsedW = Math.Clamp(_expandedSize.X, MinWidth, 420f);
            _window.CustomMinimumSize = new Vector2(collapsedW, CollapsedHeight);
            _window.Size = new Vector2(collapsedW, CollapsedHeight);
        }

        ClampPositionToViewport();
    }

    private void ClampPositionToViewport()
    {
        Viewport? vp = _window.GetViewport();
        if (vp == null) return;
        Vector2 vpSize = vp.GetVisibleRect().Size;
        if (vpSize.X <= 0 || vpSize.Y <= 0) return;

        float maxX = Math.Max(8f, vpSize.X - _window.Size.X - 8f);
        float maxY = Math.Max(8f, vpSize.Y - _window.Size.Y - 8f);
        _window.Position = new Vector2(
            Math.Clamp(_window.Position.X, 8f, maxX),
            Math.Clamp(_window.Position.Y, 8f, maxY));
    }

    private void PersistLayout()
    {
        if (!IsValid) return;
        UiLayoutStore.Instance.Save(_layoutKey, new PanelLayoutState
        {
            X = _window.Position.X,
            Y = _window.Position.Y,
            Width = _expandedSize.X,
            Height = _expandedSize.Y,
            IsExpanded = _isExpanded
        });
    }

    public void Dispose()
    {
        if (GodotObject.IsInstanceValid(_layer))
        {
            _layer.QueueFree();
        }
    }
}
