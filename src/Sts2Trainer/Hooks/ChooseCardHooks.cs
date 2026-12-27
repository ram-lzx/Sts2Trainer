using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;
using Sts2Trainer.Core;
using Sts2Trainer.Settings;
using Sts2Trainer.State;
using Sts2Trainer.UI;

namespace Sts2Trainer.Hooks;

/// <summary>
/// Hooks in-combat 3-choose-1 generated card modals (Discovery, Attack/Skill/Power Potion, etc.)
/// to display tactical immediate-value rankings using DraftCompareOverlay.
/// </summary>
[HarmonyPatch]
public static class ChooseCardHooks
{
    private static readonly FieldInfo? CardsField = AccessTools.Field(typeof(NChooseACardSelectionScreen), "_cards");
    private static readonly FieldInfo? CanSkipField = AccessTools.Field(typeof(NChooseACardSelectionScreen), "_canSkip");

    private static WeakReference<NChooseACardSelectionScreen>? _activeScreenRef;
    private static DraftCompareOverlay? _activeOverlay;
    private static IReadOnlyList<CardSnapshot> _offered = Array.Empty<CardSnapshot>();

    [HarmonyPatch(typeof(NChooseACardSelectionScreen), nameof(NChooseACardSelectionScreen._Ready))]
    [HarmonyPostfix]
    public static void AfterReady(NChooseACardSelectionScreen __instance)
    {
        try
        {
            if (Benchmark.BenchmarkConfig.IsEnabled || !ModSettingsStore.Instance.EnableCombat)
            {
                CloseOverlay();
                return;
            }

            if (CardsField?.GetValue(__instance) is not IReadOnlyList<CardModel> cards || cards.Count == 0)
            {
                return;
            }

            bool canSkip = CanSkipField?.GetValue(__instance) is bool csFlag && csFlag;
            CombatState? cs = CombatManager.Instance.IsInProgress ? CombatManager.Instance.DebugOnlyGetState() : null;
            Player? player = StateReader.GetLocalPlayer(cs);
            if (player == null) return;

            _activeScreenRef = new WeakReference<NChooseACardSelectionScreen>(__instance);
            _offered = cards
                .Where(c => c != null)
                .Select(c => StateReader.ToCardSnapshot(c, cs, player, inHand: cs != null))
                .ToList();
            if (_offered.Count == 0) return;

            DraftRecommendationSummary summary = BuildInCombatChoiceSummary(_offered, cs, player, canSkip);

            CloseOverlay();
            _activeOverlay = new DraftCompareOverlay(onAskAiClicked: () => { });
            __instance.AddChild(_activeOverlay.RootNode);
            _activeOverlay.SetRecommendation(summary, _offered[0].Id);

            if (InGameHighlighter.IsActive)
            {
                DraftOptionScore? top = summary.RankedOptions.FirstOrDefault();
                if (top != null)
                {
                    Callable.From(() =>
                    {
                        if (!GodotObject.IsInstanceValid(__instance) || !InGameHighlighter.IsActive) return;
                        InGameHighlighter.ClearHighlightsInSubtree(__instance);
                        if (top.IsSkip)
                        {
                            Control? skipBtn = AccessTools.Field(typeof(NChooseACardSelectionScreen), "_skipButton")?.GetValue(__instance) as Control;
                            if (skipBtn != null && GodotObject.IsInstanceValid(skipBtn))
                            {
                                InGameHighlighter.HighlightRecommended(skipBtn, "★ 推荐跳过");
                            }
                        }
                        else
                        {
                            NGridCardHolder? match = InGameHighlighter
                                .FindDescendantsOfType<NGridCardHolder>(__instance)
                                .FirstOrDefault(h => GodotObject.IsInstanceValid(h) && h.CardModel != null &&
                                    string.Equals(h.CardModel.Id.Entry, top.CardId, StringComparison.OrdinalIgnoreCase));
                            if (match != null)
                            {
                                InGameHighlighter.HighlightRecommended(match, "★ 推荐");
                            }
                        }
                    }).CallDeferred();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[Sts2Trainer] ChooseCardHooks.AfterReady error: {ex.Message}");
        }
    }

    [HarmonyPatch(typeof(NChooseACardSelectionScreen), "SelectHolder")]
    [HarmonyPostfix]
    public static void AfterSelectHolder()
    {
        CloseOverlay();
    }

    [HarmonyPatch(typeof(NChooseACardSelectionScreen), "OnSkipButtonReleased")]
    [HarmonyPostfix]
    public static void AfterSkip()
    {
        CloseOverlay();
    }

    [HarmonyPatch(typeof(NChooseACardSelectionScreen), nameof(NChooseACardSelectionScreen._ExitTree))]
    [HarmonyPrefix]
    public static void BeforeExitTree(NChooseACardSelectionScreen __instance)
    {
        if (_activeScreenRef != null && _activeScreenRef.TryGetTarget(out NChooseACardSelectionScreen? s) && s == __instance)
        {
            CloseOverlay();
        }
    }

    private static void CloseOverlay()
    {
        _activeOverlay?.Dispose();
        _activeOverlay = null;
        _activeScreenRef = null;
        _offered = Array.Empty<CardSnapshot>();
    }

    private static DraftRecommendationSummary BuildInCombatChoiceSummary(
        IReadOnlyList<CardSnapshot> offered,
        CombatState? cs,
        Player player,
        bool canSkip)
    {
        CombatSnapshot? snap = cs != null ? StateReader.TryReadCombat(cs) : null;
        int actIndex = player.RunState is RunState rs ? rs.CurrentActIndex : 0;
        int incomingRaw = snap != null ? snap.Enemies.Where(e => e.Hp > 0).Sum(e => e.TotalRawAttackDamage) : 0;
        int incomingAfterBlock = Math.Max(0, incomingRaw - (snap?.PlayerBlock ?? 0));
        int aliveEnemies = snap != null ? snap.Enemies.Count(e => e.Hp > 0) : 1;
        int totalEnemyHits = snap != null ? snap.Enemies.Where(e => e.Hp > 0).Sum(e => e.SafeHits.Sum(h => h.Repeats)) : 0;
        int curEnergy = snap?.Energy ?? 0;

        var items = new List<(string Id, string Title, bool IsSkip, int Score, string Tags, string Reason)>();

        foreach (CardSnapshot c in offered)
        {
            double score = 50.0;
            var notes = new List<string>();

            // Generated cards from Discovery / Potions are typically 0-cost this turn, so high-cost staples spike in value!
            if (c.Cost >= 2)
            {
                score += c.Cost * 7.0;
                notes.Add($"本回合免费打出原{c.Cost}费高模卡");
            }

            if (c.Category == CardCategory.Power)
            {
                score += (snap != null && snap.RoundNumber <= 2 ? 20.0 : 10.0);
                notes.Add(snap != null && snap.RoundNumber <= 2 ? "开局白嫖核心能力" : "白嫖持久能力增益");
            }

            if (c.EffectiveBlock > 0 && incomingAfterBlock > 0)
            {
                int saved = Math.Min(incomingAfterBlock, c.EffectiveBlock);
                score += saved * 1.4;
                notes.Add($"挡下{saved}点来袭伤害");
            }

            if (c.AppliesWeak > 0 && incomingAfterBlock > 0)
            {
                score += Math.Min(18.0, incomingRaw * 0.35 + 6.0);
                notes.Add("挂虚弱直降敌方本回合伤害");
            }

            if (c.AppliesStrengthDown > 0 && totalEnemyHits >= 2)
            {
                score += Math.Min(24.0, c.AppliesStrengthDown * totalEnemyHits * 1.6);
                notes.Add($"降力克制{totalEnemyHits}段攻击");
            }

            if (c.BaseDamage > 0)
            {
                int dmg = c.BaseDamage * Math.Max(1, c.Hits) * (c.TargetAllEnemies ? Math.Max(1, aliveEnemies) : 1);
                score += Math.Min(22.0, dmg * 0.85);
                if (c.TargetAllEnemies && aliveEnemies >= 2) notes.Add($"群体清场约{dmg}伤");
                else notes.Add($"即战力约{dmg}伤");
            }

            if (c.AppliesVulnerable > 0)
            {
                score += 8.0 + (curEnergy >= 1 ? 4.0 : 0.0);
                notes.Add("易伤放大后续输出");
            }

            if (c.DrawAmount > 0 && !(snap?.PlayerPowers.NoDraw ?? false))
            {
                score += c.DrawAmount * (curEnergy >= 1 ? 6.0 : 2.5);
                notes.Add($"即时过牌+{c.DrawAmount}");
            }

            if (c.GainsEnergy > 0)
            {
                score += c.GainsEnergy * 9.0;
                notes.Add($"白嫖+{c.GainsEnergy}能量");
            }

            if (c.GainsIntangible > 0 || c.GainsBuffer > 0)
            {
                score += incomingAfterBlock >= 12 ? 28.0 : 14.0;
                notes.Add("保命级免伤神卡");
            }

            if (c.SelfHpLoss > 0 && snap != null && snap.PlayerHp <= c.SelfHpLoss + incomingAfterBlock)
            {
                score -= 35.0;
                notes.Add("注意自损可能危及血线");
            }

            string reason = notes.Count > 0 ? string.Join("；", notes.Take(2)) : "局内临时补位";
            items.Add((c.Id, c.Title, false, (int)Math.Clamp(Math.Round(score), 10, 99), c.FormatShortRoleTags(), reason));
        }

        if (canSkip)
        {
            items.Add(("SKIP", "跳过不拿", true, 30, "不污染手牌", "仅在三张均无即时收益或会卡手时跳过"));
        }

        List<DraftOptionScore> ranked = items
            .OrderByDescending(x => x.Score)
            .Select((x, i) => new DraftOptionScore(i + 1, x.Id, x.Title, x.IsSkip, x.Score, x.Tags, x.Reason))
            .ToList();

        return new DraftRecommendationSummary(actIndex + 1, player.Deck.Cards.Count, player.Deck.Cards.Count, ranked);
    }
}
