using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using Sts2Trainer.Settings;

namespace Sts2Trainer.Hooks;

/// <summary>
/// Optional convenience hotkeys:
/// - F7: singleplayer undo 1 step (when 【局内】 enabled)
/// - F8: toggle combat HUD (when 【局内】 enabled)
/// - F9: singleplayer combat replay (when 【局内】 enabled)
/// - F10: toggle Sts2Trainer module settings window anywhere
/// Primary interaction is via clickable buttons on HUDs and the Settings -> Modding screen.
/// </summary>
[HarmonyPatch(typeof(NGame), nameof(NGame._Input))]
public static class InputHooks
{
    [HarmonyPostfix]
    public static void AfterGameInput(InputEvent inputEvent)
    {
        try
        {
            if (inputEvent is not InputEventKey keyEvent || !keyEvent.Pressed || keyEvent.Echo)
            {
                return;
            }

            if (keyEvent.Keycode == Key.F10)
            {
                SettingsOverlay.Toggle();
            }
            else if (keyEvent.Keycode == Key.F7 && ModSettingsStore.Instance.EnableCombat)
            {
                TrainerCoordinator.Instance.HandleUndoHotkey();
            }
            else if (keyEvent.Keycode == Key.F8 && ModSettingsStore.Instance.EnableCombat)
            {
                TrainerCoordinator.Instance.HandleToggleHudHotkey();
            }
            else if (keyEvent.Keycode == Key.F9 && ModSettingsStore.Instance.EnableCombat)
            {
                TrainerCoordinator.Instance.HandleReplayHotkey();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] InputHooks error: {ex.Message}");
        }
    }
}
