using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.Core;
using Sts2Trainer.Core.Overworld;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.UI;

namespace Sts2Trainer.Overworld;

/// <summary>
/// Live Shop & FakeMerchant overlay + direct NMerchantSlot highlight badges.
/// Completely short-circuited in headless Benchmark mode and when EnableOverworld is false.
/// </summary>
[HarmonyPatch]
public static class ShopHooks
{
    private static ShopOverlay? _overlay;
    private static WeakReference<NMerchantInventory>? _activeInventoryRef;

    static ShopHooks()
    {
        ModSettingsStore.Instance.SettingsChanged += OnSettingsChanged;
    }

    private static void OnSettingsChanged(TrainerSettingsData s)
    {
        if (!s.EnableOverworld)
        {
            ClearAndHide();
        }
        else if (_activeInventoryRef != null && _activeInventoryRef.TryGetTarget(out NMerchantInventory? inv) &&
                 GodotObject.IsInstanceValid(inv) && inv.IsOpen)
        {
            RefreshInventory(inv);
        }
    }

    [HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Open))]
    [HarmonyPostfix]
    public static void AfterOpen(NMerchantInventory __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableOverworld) return;
        _activeInventoryRef = new WeakReference<NMerchantInventory>(__instance);
        ScheduleRefresh(__instance);
    }

    [HarmonyPatch(typeof(NMerchantInventory), "OnPurchaseCompleted")]
    [HarmonyPostfix]
    public static void AfterPurchaseCompleted(NMerchantInventory __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableOverworld) return;
        ScheduleRefresh(__instance);
    }

    [HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Close))]
    [HarmonyPostfix]
    public static void AfterClose(NMerchantInventory __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        ClearSlotHighlights(__instance);
        HideOverlay();
    }

    [HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeExitTree(NMerchantInventory __instance)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled) return;
        ClearSlotHighlights(__instance);
        if (_activeInventoryRef != null && _activeInventoryRef.TryGetTarget(out NMerchantInventory? cur) && cur == __instance)
        {
            HideOverlay();
            _activeInventoryRef = null;
        }
    }

    private static void ScheduleRefresh(NMerchantInventory inv)
    {
        try
        {
            Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(inv) || !inv.IsOpen) return;
                RefreshInventory(inv);
            }).CallDeferred();
        }
        catch { }
    }

    private static void RefreshInventory(NMerchantInventory inv)
    {
        if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableOverworld)
        {
            ClearAndHide();
            return;
        }

        try
        {
            ClearSlotHighlights(inv);
            Player? player = StateReader.GetLocalPlayer();
            RunState? rs = player?.RunState as RunState;
            if (player == null || rs == null) return;

            List<NMerchantSlot> stocked = inv.GetAllSlots()
                .Where(s => s != null && GodotObject.IsInstanceValid(s) && s.Entry != null && s.Entry.IsStocked)
                .ToList();

            var candidates = new List<ShopItemCandidate>(stocked.Count);
            for (int i = 0; i < stocked.Count; i++)
            {
                NMerchantSlot slot = stocked[i];
                MerchantEntry entry = slot.Entry;
                if (slot is NMerchantCardRemoval)
                {
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.CardRemoval, "CARD_REMOVAL", "删牌服务", entry.Cost, entry.EnoughGold));
                }
                else if (entry is MerchantRelicEntry re && re.Model != null)
                {
                    string title = SafeLoc(() => re.Model.Title.GetFormattedText(), re.Model.Id.Entry);
                    string desc = SafeLoc(() => re.Model.DynamicDescription.GetFormattedText(), "");
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.Relic, re.Model.Id.Entry, title, entry.Cost, entry.EnoughGold, DescriptionText: desc));
                }
                else if (entry is MerchantCardEntry ce && ce.CreationResult?.Card != null)
                {
                    CardSnapshot cs = StateReader.ToCardSnapshot(ce.CreationResult.Card, player: player);
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.Card, cs.Id, cs.Title, entry.Cost, entry.EnoughGold, Card: cs));
                }
                else if (entry is MerchantPotionEntry pe && pe.Model != null)
                {
                    PotionSnapshot ps = StateReader.ToPotionSnapshot(pe.Model, player.Creature.MaxHp);
                    candidates.Add(new ShopItemCandidate(i, ShopItemKind.Potion, ps.Id, ps.Title, entry.Cost, entry.EnoughGold, Potion: ps));
                }
            }

            IReadOnlyList<CardSnapshot> deck = StateReader.ReadPile(player.Deck);
            int postCombatHeal = StateReader.EstimatePostCombatHeal(StateReader.ReadRelics(player), player.Creature.CurrentHp, player.Creature.MaxHp);
            int maxPots = Math.Max(1, player.MaxPotionCount);
            bool hasSealOfGold = player.Relics.Any(r => r.Id.Entry.Equals("SEAL_OF_GOLD", StringComparison.OrdinalIgnoreCase));
            int actIndex = rs.CurrentActIndex;
            int floor = rs.TotalFloor;
            int threshold = ShopAnalyzer.GetBuyThreshold(actIndex, floor);
            int reserve = ShopAnalyzer.GetGoldReserve(hasSealOfGold, actIndex);
            bool isClearance = actIndex >= 2 && floor >= 40;

            IReadOnlyList<ShopItemEvaluation> evals = ShopAnalyzer.EvaluateAllCandidates(
                items: candidates,
                currentDeck: deck,
                gold: player.Gold,
                actIndex: actIndex,
                playerHp: player.Creature.CurrentHp,
                playerMaxHp: player.Creature.MaxHp,
                currentPotionCount: player.Potions.Count(),
                maxPotionSlots: maxPots,
                postCombatHeal: postCombatHeal,
                actBossId: StateReader.ReadBossId(rs),
                ascensionLevel: rs.AscensionLevel,
                hasSealOfGold: hasSealOfGold,
                floor: floor,
                maxEnergy: player.MaxEnergy,
                currentRelicIds: player.Relics.Select(r => r.Id.Entry).ToList());

            if (_overlay == null || !_overlay.IsValid)
            {
                _overlay = new ShopOverlay();
                inv.AddChild(_overlay.RootNode);
            }
            _overlay.ShowRecommendations(player.Gold, reserve, isClearance, threshold, evals);

            if (InGameHighlighter.IsActive)
            {
                var buyable = evals
                    .Where(e => e.IsAffordable && e.Score >= threshold && e.Index >= 0 && e.Index < stocked.Count)
                    .OrderByDescending(e => e.Score)
                    .ToList();

                for (int bi = 0; bi < buyable.Count; bi++)
                {
                    ShopItemEvaluation ev = buyable[bi];
                    NMerchantSlot slot = stocked[ev.Index];
                    if (bi == 0)
                    {
                        InGameHighlighter.HighlightControlBadge(
                            slot,
                            $"★ 首选 {ev.Score}",
                            new Color(0.95f, 0.76f, 0.22f, 0.96f),
                            new Color(1.0f, 0.92f, 0.56f, 0.98f),
                            new Color(0.08f, 0.06f, 0.02f, 1.0f),
                            addBorder: true,
                            topCenter: true);
                    }
                    else
                    {
                        InGameHighlighter.HighlightControlBadge(
                            slot,
                            $"推荐 {ev.Score}",
                            new Color(0.10f, 0.34f, 0.48f, 0.94f),
                            new Color(0.42f, 0.84f, 0.98f, 0.95f),
                            new Color(0.92f, 0.98f, 1.0f, 1.0f),
                            addBorder: false,
                            topCenter: true);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] ShopHooks.RefreshInventory error: {ex.Message}");
        }
    }

    private static void ClearSlotHighlights(NMerchantInventory inv)
    {
        if (!GodotObject.IsInstanceValid(inv)) return;
        try
        {
            foreach (NMerchantSlot slot in inv.GetAllSlots())
            {
                if (slot != null && GodotObject.IsInstanceValid(slot))
                {
                    InGameHighlighter.ClearDirectHighlights(slot);
                }
            }
        }
        catch { }
    }

    private static void HideOverlay()
    {
        _overlay?.Dispose();
        _overlay = null;
    }

    private static void ClearAndHide()
    {
        if (_activeInventoryRef != null && _activeInventoryRef.TryGetTarget(out NMerchantInventory? inv))
        {
            ClearSlotHighlights(inv);
        }
        HideOverlay();
    }

    private static string SafeLoc(Func<string> getter, string fallback)
    {
        try
        {
            string val = getter();
            return string.IsNullOrWhiteSpace(val) ? fallback : val;
        }
        catch
        {
            return fallback;
        }
    }
}
