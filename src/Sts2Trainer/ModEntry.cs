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
            Log.Info("[Sts2Trainer] v3.6.0 Initialized (Live Map Hover Route Highlight, Full Status/Curse End-of-Turn Sim, Counted FreeAttack, Periodic Stat Fix, Wuppy Combat+Campfire, Compact 2-Row HUD).");
        }
        catch (Exception ex)
        {
            Log.Error($"[Sts2Trainer] Initialization failed: {ex}");
        }
    }
}
