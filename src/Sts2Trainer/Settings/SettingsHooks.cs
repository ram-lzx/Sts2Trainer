using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Screens.ModdingScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.PauseMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using Sts2Trainer.UI;

namespace Sts2Trainer.Settings;

/// <summary>
/// Mounts a prominent, always-reachable "Sts2Trainer 模块设置" button on:
/// - In-run Pause Menu (NPauseMenu, ESC / gear icon)
/// - Game Settings Screen (NSettingsScreen, both main menu & in-run)
/// - Modding Screen (NModdingScreen)
/// so turning off all 3 overlay modules can NEVER lock the player out of re-opening settings.
/// </summary>
[HarmonyPatch]
public static class SettingsHooks
{
    private const string ButtonName = "Sts2TrainerSettingsBtn";

    [HarmonyPatch(typeof(NModdingScreen), nameof(NModdingScreen._Ready))]
    [HarmonyPostfix]
    public static void AfterModdingScreenReady(NModdingScreen __instance)
    {
        AttachSettingsButton(__instance, topOffset: 24f);
    }

    [HarmonyPatch(typeof(NSettingsScreen), nameof(NSettingsScreen._Ready))]
    [HarmonyPostfix]
    public static void AfterSettingsScreenReady(NSettingsScreen __instance)
    {
        AttachSettingsButton(__instance, topOffset: 24f);
    }

    [HarmonyPatch(typeof(NPauseMenu), nameof(NPauseMenu._Ready))]
    [HarmonyPostfix]
    public static void AfterPauseMenuReady(NPauseMenu __instance)
    {
        AttachSettingsButton(__instance, topOffset: 76f);
    }

    private static void AttachSettingsButton(Control host, float topOffset)
    {
        try
        {
            if (host == null || !GodotObject.IsInstanceValid(host)) return;
            if (host.GetNodeOrNull<Button>(ButtonName) != null) return;

            Button btn = DraggableResizablePanel.CreateStyledButton("Sts2Trainer 模块设置 (F10)", 15);
            btn.Name = ButtonName;
            btn.ZIndex = 100;
            btn.SetAnchorsPreset(Control.LayoutPreset.TopRight);
            btn.OffsetLeft = -270f;
            btn.OffsetTop = topOffset;
            btn.OffsetRight = -24f;
            btn.OffsetBottom = topOffset + 40f;
            btn.Connect(BaseButton.SignalName.Pressed, Callable.From(SettingsOverlay.Open));
            host.AddChild(btn);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] SettingsHooks error on {host?.GetType().Name}: {ex.Message}");
        }
    }
}
