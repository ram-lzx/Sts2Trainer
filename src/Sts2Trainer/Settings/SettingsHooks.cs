using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Screens.ModdingScreen;
using Sts2Trainer.UI;

namespace Sts2Trainer.Settings;

/// <summary>
/// Adds a native-styled "Sts2Trainer 模块设置" button inside the game's built-in Settings -> Modding screen.
/// </summary>
[HarmonyPatch(typeof(NModdingScreen), nameof(NModdingScreen._Ready))]
public static class SettingsHooks
{
    [HarmonyPostfix]
    public static void AfterModdingScreenReady(NModdingScreen __instance)
    {
        try
        {
            if (__instance.GetNodeOrNull<Button>("Sts2TrainerSettingsBtn") != null)
            {
                return;
            }

            Button btn = DraggableResizablePanel.CreateStyledButton("Sts2Trainer 模块设置 (F10)", 16);
            btn.Name = "Sts2TrainerSettingsBtn";
            btn.SetAnchorsPreset(Control.LayoutPreset.TopRight);
            btn.OffsetLeft = -260f;
            btn.OffsetTop = 24f;
            btn.OffsetRight = -24f;
            btn.OffsetBottom = 62f;
            btn.Connect(BaseButton.SignalName.Pressed, Callable.From(SettingsOverlay.Open));
            __instance.AddChild(btn);
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] SettingsHooks error: {ex.Message}");
        }
    }
}
