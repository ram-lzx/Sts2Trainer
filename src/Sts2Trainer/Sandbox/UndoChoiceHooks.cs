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
    public static bool BeforeShouldSelectLocalCard(Player player, ref bool __result)
    {
        if (!UndoSandboxController.IsFastForwardingUndo)
        {
            return true;
        }

        try
        {
            PlayerChoiceSynchronizer pcs = RunManager.Instance.PlayerChoiceSynchronizer;
            var players = RunManager.Instance.DebugOnlyGetState();
            int slotIdx = players != null ? players.GetPlayerSlotIndex(player) : 0;
            if (slotIdx >= 0 && slotIdx < pcs.ChoiceIds.Count && pcs.ChoiceIds[slotIdx] > 0)
            {
                uint lastReserved = pcs.ChoiceIds[slotIdx] - 1;
                if (UndoSandboxController.HasFastForwardChoice(lastReserved))
                {
                    __result = false;
                    return false;
                }
                Log.Warn($"[Sts2Trainer] UndoChoiceHooks missing recorded choiceId={lastReserved}; falling back to local selection UI.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] UndoChoiceHooks check error: {ex.Message}");
        }

        // Safe fallback: let local player select rather than throwing in WaitForRemoteChoice and softlocking!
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
