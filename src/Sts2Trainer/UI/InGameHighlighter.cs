using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using Sts2Trainer.Core;
using Sts2Trainer.Settings;

namespace Sts2Trainer.UI;

/// <summary>
/// Non-intrusive native Godot visual highlight badges and borders for combat hand cards (①②③)
/// and choice screen recommendations (★ 推荐). Completely short-circuited in headless Benchmark mode.
/// </summary>
public static class InGameHighlighter
{
    public const string BadgeNodeName = "Sts2Trainer_HlBadge";
    public const string BorderNodeName = "Sts2Trainer_HlBorder";

    private static readonly string[] StepGlyphs = { "①", "②", "③", "④", "⑤", "⑥", "⑦", "⑧", "⑨", "⑩" };

    public static bool IsActive =>
        !Benchmark.BenchmarkConfig.IsEnabled && ModSettingsStore.Instance.EnableInGameHighlights;

    public static void ApplyHandPlanHighlights(NPlayerHand? hand, TurnPlanOption? plan)
    {
        if (hand == null || !GodotObject.IsInstanceValid(hand)) return;

        ClearHandHighlights(hand);

        if (!IsActive || !ModSettingsStore.Instance.EnableCombat) return;
        if (plan == null || plan.Steps.Count == 0) return;

        try
        {
            if (hand.CurrentMode != NPlayerHand.Mode.Play) return;

            IReadOnlyList<NHandCardHolder> holders = hand.ActiveHolders;
            if (holders == null || holders.Count == 0) return;

            var unmatched = holders
                .Where(h => h != null && GodotObject.IsInstanceValid(h) && h.CardModel != null)
                .ToList();
            var matchedSteps = new Dictionary<NHandCardHolder, List<int>>();

            for (int stepIdx = 0; stepIdx < plan.Steps.Count; stepIdx++)
            {
                PlannedCardAction step = plan.Steps[stepIdx];
                if (string.IsNullOrEmpty(step.CardId)) continue;

                NHandCardHolder? match = unmatched.FirstOrDefault(h =>
                {
                    CardModel? cm = h.CardModel;
                    return cm != null &&
                           string.Equals(cm.Id.Entry, step.CardId, StringComparison.OrdinalIgnoreCase) &&
                           cm.IsUpgraded == step.IsUpgraded;
                }) ?? unmatched.FirstOrDefault(h =>
                {
                    CardModel? cm = h.CardModel;
                    return cm != null &&
                           string.Equals(cm.Id.Entry, step.CardId, StringComparison.OrdinalIgnoreCase);
                });

                if (match == null) continue;
                unmatched.Remove(match);

                if (!matchedSteps.TryGetValue(match, out List<int>? list))
                {
                    list = new List<int>();
                    matchedSteps[match] = list;
                }
                list.Add(stepIdx + 1);
            }

            foreach (var kv in matchedSteps)
            {
                NHandCardHolder holder = kv.Key;
                List<int> nums = kv.Value;
                bool isFirst = nums[0] == 1;
                string badgeText = string.Join("", nums.Select(FormatStepNumber));

                Color bg = isFirst
                    ? new Color(0.95f, 0.76f, 0.22f, 0.96f)
                    : new Color(0.10f, 0.30f, 0.44f, 0.94f);
                Color border = isFirst
                    ? new Color(1.0f, 0.92f, 0.56f, 0.98f)
                    : new Color(0.42f, 0.84f, 0.98f, 0.95f);
                Color textCol = isFirst
                    ? new Color(0.08f, 0.06f, 0.02f, 1.0f)
                    : new Color(0.92f, 0.98f, 1.0f, 1.0f);

                HighlightControlBadge(holder, badgeText, bg, border, textCol, addBorder: isFirst, topCenter: true);
            }
        }
        catch { }
    }

    public static void ClearHandHighlights(NPlayerHand? hand)
    {
        if (hand == null || !GodotObject.IsInstanceValid(hand)) return;
        try
        {
            foreach (NHandCardHolder holder in hand.ActiveHolders)
            {
                if (holder != null && GodotObject.IsInstanceValid(holder))
                {
                    ClearDirectHighlights(holder);
                }
            }
        }
        catch { }
    }

    public static void HighlightControlBadge(
        Control? target,
        string text,
        Color bgColor,
        Color borderColor,
        Color textColor,
        bool addBorder = true,
        bool topCenter = false)
    {
        if (!IsActive || target == null || !GodotObject.IsInstanceValid(target)) return;

        try
        {
            ClearDirectHighlights(target);

            if (addBorder)
            {
                var borderPanel = new Panel
                {
                    Name = BorderNodeName,
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    ZIndex = 58
                };
                borderPanel.SetAnchorsPreset(Control.LayoutPreset.FullRect);
                borderPanel.OffsetLeft = -3f;
                borderPanel.OffsetTop = -3f;
                borderPanel.OffsetRight = 3f;
                borderPanel.OffsetBottom = 3f;
                borderPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
                {
                    BgColor = new Color(0f, 0f, 0f, 0f),
                    BorderColor = borderColor,
                    BorderWidthLeft = 3,
                    BorderWidthRight = 3,
                    BorderWidthTop = 3,
                    BorderWidthBottom = 3,
                    CornerRadiusTopLeft = 8,
                    CornerRadiusTopRight = 8,
                    CornerRadiusBottomLeft = 8,
                    CornerRadiusBottomRight = 8
                });
                target.AddChild(borderPanel);
            }

            var badge = new PanelContainer
            {
                Name = BadgeNodeName,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                ZIndex = 60
            };
            badge.AddThemeStyleboxOverride("panel", new StyleBoxFlat
            {
                BgColor = bgColor,
                BorderColor = borderColor,
                BorderWidthLeft = 2,
                BorderWidthRight = 2,
                BorderWidthTop = 2,
                BorderWidthBottom = 2,
                CornerRadiusTopLeft = 10,
                CornerRadiusTopRight = 10,
                CornerRadiusBottomLeft = 10,
                CornerRadiusBottomRight = 10,
                ContentMarginLeft = 8,
                ContentMarginRight = 8,
                ContentMarginTop = 2,
                ContentMarginBottom = 2,
                ShadowColor = new Color(0f, 0f, 0f, 0.55f),
                ShadowSize = 4
            });

            Label lbl = DraggableResizablePanel.CreateStyledLabel(text, topCenter ? 15 : 13, textColor, bold: true);
            lbl.MouseFilter = Control.MouseFilterEnum.Ignore;
            lbl.AutowrapMode = TextServer.AutowrapMode.Off;
            badge.AddChild(lbl);

            target.AddChild(badge);
            if (topCenter)
            {
                badge.AnchorLeft = 0.5f;
                badge.AnchorRight = 0.5f;
                badge.AnchorTop = 0.0f;
                badge.AnchorBottom = 0.0f;
                badge.OffsetLeft = -22f;
                badge.OffsetRight = 22f;
                badge.OffsetTop = -26f;
                badge.OffsetBottom = 2f;
            }
            else
            {
                badge.AnchorLeft = 0.0f;
                badge.AnchorRight = 0.0f;
                badge.AnchorTop = 0.0f;
                badge.AnchorBottom = 0.0f;
                badge.OffsetLeft = 4f;
                badge.OffsetTop = -24f;
                badge.GrowHorizontal = Control.GrowDirection.End;
                badge.GrowVertical = Control.GrowDirection.End;
            }
        }
        catch { }
    }

    public static void HighlightRecommended(Control? target, string text = "★ 推荐")
    {
        HighlightControlBadge(
            target,
            text,
            bgColor: new Color(0.96f, 0.78f, 0.22f, 0.96f),
            borderColor: new Color(1.0f, 0.94f, 0.62f, 1.0f),
            textColor: new Color(0.08f, 0.06f, 0.02f, 1.0f),
            addBorder: true,
            topCenter: false);
    }

    public static void HighlightWarning(Control? target, string text)
    {
        HighlightControlBadge(
            target,
            text,
            bgColor: new Color(0.84f, 0.36f, 0.12f, 0.95f),
            borderColor: new Color(1.0f, 0.72f, 0.38f, 0.98f),
            textColor: new Color(1.0f, 0.96f, 0.90f, 1.0f),
            addBorder: true,
            topCenter: false);
    }

    public static void ClearDirectHighlights(Node? target)
    {
        if (target == null || !GodotObject.IsInstanceValid(target)) return;
        try
        {
            foreach (Node child in target.GetChildren().ToList())
            {
                if (child != null && GodotObject.IsInstanceValid(child) &&
                    (child.Name == BadgeNodeName || child.Name == BorderNodeName))
                {
                    target.RemoveChild(child);
                    child.QueueFree();
                }
            }
        }
        catch { }
    }

    public static void ClearHighlightsInSubtree(Node? root)
    {
        if (root == null || !GodotObject.IsInstanceValid(root)) return;
        try
        {
            foreach (Node child in root.GetChildren().ToList())
            {
                if (child == null || !GodotObject.IsInstanceValid(child)) continue;
                if (child.Name == BadgeNodeName || child.Name == BorderNodeName)
                {
                    root.RemoveChild(child);
                    child.QueueFree();
                }
                else
                {
                    ClearHighlightsInSubtree(child);
                }
            }
        }
        catch { }
    }

    public static List<T> FindDescendantsOfType<T>(Node? root) where T : Node
    {
        var result = new List<T>();
        if (root == null || !GodotObject.IsInstanceValid(root)) return result;
        CollectDescendants(root, result);
        return result;
    }

    private static void CollectDescendants<T>(Node node, List<T> acc) where T : Node
    {
        try
        {
            foreach (Node child in node.GetChildren())
            {
                if (child == null || !GodotObject.IsInstanceValid(child)) continue;
                if (child is T typed) acc.Add(typed);
                CollectDescendants(child, acc);
            }
        }
        catch { }
    }

    private static string FormatStepNumber(int n)
        => n >= 1 && n <= StepGlyphs.Length ? StepGlyphs[n - 1] : $"({n})";
}
