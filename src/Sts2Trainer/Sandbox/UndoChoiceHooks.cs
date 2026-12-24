using System;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2Trainer.Sandbox;

/// <summary>
/// Harmony hooks enabling seamless, popup-free auto-resolution of recorded PlayerChoices
/// (Headbutt / Armaments / Discard / Exhaust / Scry / Discovery) during Undo fast-forward replay.
/// Zero overhead outside Undo fast-forward (single boolean check).
/// </summary>
[HarmonyPatch]
public static class UndoChoiceHooks
{
    [HarmonyPatch(typeof(CardSelectCmd), "ShouldSelectLocalCard")]
    [HarmonyPrefix]
    public static bool BeforeShouldSelectLocalCard(ref bool __result)
    {
        if (UndoSandboxController.IsFastForwardingUndo)
        {
            __result = false;
            return false;
        }
        return true;
    }

    [HarmonyPatch(typeof(PlayerChoiceSynchronizer), nameof(PlayerChoiceSynchronizer.WaitForRemoteChoice))]
    [HarmonyPrefix]
    public static bool BeforeWaitForRemoteChoice(
        Player player,
        uint choiceId,
        IPlayerCollection ____players,
        ref Task<PlayerChoiceResult> __result)
    {
        if (!UndoSandboxController.IsFastForwardingUndo)
        {
            return true;
        }

        if (UndoSandboxController.TryConsumeFastForwardChoice(choiceId, out NetPlayerChoiceResult recorded))
        {
            try
            {
                PlayerChoiceResult resolved = PlayerChoiceResult.FromNetData(player, ____players, recorded);
                __result = Task.FromResult(resolved);
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn($"[Sts2Trainer] UndoChoiceHooks failed to materialize choiceId={choiceId}: {ex.Message}");
            }
        }

        return true;
    }
}
