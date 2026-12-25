using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace Sts2Trainer;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    private const string HarmonyId = "com.lzx.sts2trainer";
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            var harmony = new Harmony(HarmonyId);
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            TrainerCoordinator.Instance.Initialize();
            Log.Info("[Sts2Trainer] v3.5.1 Initialized (9-Class Monster Tactics, 4-Tier Potion EV, Relic & Draw-Pile Lookahead, Osty/Orb Combat Sim, Wire-Format Multi-Turn AI, Deterministic Undo [F7], Always-Reachable Settings [ESC/F6/F10]).");
        }
        catch (Exception ex)
        {
            Log.Error($"[Sts2Trainer] Initialization failed: {ex}");
        }
    }
}
