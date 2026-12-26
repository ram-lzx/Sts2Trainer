using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Trainer.Core.Overworld;

public enum RouteNodeKind
{
    Unknown,
    Shop,
    Treasure,
    RestSite,
    Monster,
    Elite,
    Boss,
    Ancient,
    Other
}

public sealed record MapNodeSnapshot(
    int Col,
    int Row,
    RouteNodeKind Kind,
    IReadOnlyList<(int Col, int Row)> Children)
{
    public string Key => $"{Col},{Row}";
}

public sealed record RouteBranchRecommendation(
    int Rank,
    int NextCol,
    int NextRow,
    RouteNodeKind NextKind,
    int MaxElites,
    int MaxRests,
    int MaxShops,
    int MaxUnknowns,
    int BalancedElites,
    int BalancedRests,
    int BalancedShops,
    int BalancedMonsters,
    int Score,
    string Tag,
    string OneLineReason,
    IReadOnlyList<(int Col, int Row)>? BalancedPath = null)
{
    public IReadOnlyList<(int Col, int Row)> SafeBalancedPath => BalancedPath ?? Array.Empty<(int Col, int Row)>();
}

public sealed record RouteAnalysisSummary(
    int ActNumber,
    int CurrentRow,
    double HpRatio,
    int Gold,
    string SuggestedStyle,
    IReadOnlyList<RouteBranchRecommendation> Branches,
    double EliteReadiness = 1.0);

/// <summary>
/// Evaluates all reachable next map choices using exact DAG dynamic programming over the ActMap.
/// Adapts scoring dynamically to player HP ratio, Gold (shop readiness), and Act pacing.
/// </summary>
public static class RouteAnalyzer
{
    private readonly record struct PathProfile(
        double Score,
        int Elites,
        int Rests,
        int Shops,
        int Unknowns,
        int Monsters);

    public static RouteAnalysisSummary Analyze(
        IReadOnlyList<MapNodeSnapshot> allNodes,
        IReadOnlyList<(int Col, int Row)> nextCandidates,
        int actIndex,
        int currentRow,
        int playerHp,
        int playerMaxHp,
        int gold,
        IReadOnlyList<CardSnapshot>? currentDeck = null,
        int relicCount = 0,
        int ascensionLevel = 0)
    {
        double ascFactor = Math.Clamp(ascensionLevel / 10.0, 0.0, 1.0);
        double dangerHp = 0.48 + 0.08 * ascFactor; // 0.48 at A0 -> 0.56 at A10
        int actNumber = Math.Max(1, actIndex + 1);
        double hpRatio = playerMaxHp > 0 ? Math.Clamp((double)playerHp / playerMaxHp, 0.0, 1.0) : 1.0;
        double eliteReadiness = currentDeck != null && currentDeck.Count > 0
            ? EstimateDeckEliteReadiness(currentDeck, actNumber, relicCount, ascensionLevel)
            : 1.0;

        string style = hpRatio < dangerHp
            ? "残血避险（优先篝火/避开密集精英）"
            : eliteReadiness < 0.78
                ? "战力未成型（先走小怪/篝火/商店补牌，暂避强精英）"
                : gold >= 220
                    ? "高金发育（优先经过商店 + 合理打精英）"
                    : hpRatio >= 0.72
                        ? "高血强牌贪发育（优先多精英 + 篝火升级）"
                        : "稳健推进（平衡精英、篝火与事件）";

        if (nextCandidates.Count == 0 || allNodes.Count == 0)
        {
            return new RouteAnalysisSummary(actNumber, currentRow, hpRatio, gold, style, Array.Empty<RouteBranchRecommendation>());
        }

        var nodeByKey = allNodes.ToDictionary(n => n.Key, n => n);

        // Per-node contextual value weights gated by HP ratio, Act pacing, AND normalized Deck Elite Readiness!
        double wElite;
        if (hpRatio < dangerHp || eliteReadiness < 0.65)
        {
            wElite = -10.0;
        }
        else if (actNumber == 1)
        {
            wElite = eliteReadiness < 0.82
                ? (hpRatio >= 0.78 ? 3.5 : -4.0)
                : (hpRatio >= 0.68 ? 13.0 + Math.Min(6.0, (eliteReadiness - 0.82) * 12.0) : 7.5);
        }
        else if (actNumber == 2)
        {
            double act2SafeHp = 0.65 + 0.06 * ascFactor;
            if (eliteReadiness < 0.88 || hpRatio < act2SafeHp)
            {
                wElite = hpRatio >= act2SafeHp - 0.05 && eliteReadiness >= 0.75 ? 4.5 : -3.5;
            }
            else
            {
                wElite = 10.5 + Math.Min(4.5, (eliteReadiness - 0.88) * 10.0);
            }
        }
        else
        {
            double act3SafeHp = 0.68 + 0.06 * ascFactor;
            if (eliteReadiness < 0.92 || hpRatio < act3SafeHp)
            {
                wElite = hpRatio >= act3SafeHp - 0.06 && eliteReadiness >= 0.80 ? 3.0 : -5.5;
            }
            else
            {
                wElite = 8.5 + Math.Min(4.0, (eliteReadiness - 0.92) * 10.0);
            }
        }

        double wRest = hpRatio < 0.52 ? 19.0 : (actNumber >= 3 ? 14.5 : 12.5);
        double wShop = gold >= 380 ? 20.0 : (gold >= 260 ? 17.5 : (gold >= 200 ? 14.0 : (gold >= 140 ? 8.5 : 2.0)));

        // Act 3 tail preservation: strongly favor Rest & Shop to enter F48 double Boss at >= 80 HP with gold spent
        bool isAct3Tail = actNumber >= 3 && (currentRow >= 9 || ascensionLevel >= 10);
        if (isAct3Tail)
        {
            if (hpRatio >= 0.85 && eliteReadiness >= 1.15)
            {
                wElite = 6.5 + Math.Min(3.5, (eliteReadiness - 1.15) * 10.0);
            }
            else
            {
                wElite = hpRatio >= 0.78 && eliteReadiness >= 1.0 ? 1.0 : -9.0;
            }
            wRest = hpRatio < 0.82 ? 20.0 : 15.5;
            if (gold >= 200) wShop = Math.Max(wShop, 19.0);
            else if (gold >= 130) wShop = Math.Max(wShop, 14.0);
        }
        double wUnknown = actNumber >= 2 ? 7.5 : (eliteReadiness < 0.75 ? 4.5 : 6.0);
        double wMonster = actNumber == 1 ? (eliteReadiness < 0.85 ? 8.5 : 6.5) : 4.2;
        double wTreasure = 10.0;
        double wAncient = 13.0;

        var bestMemo = new Dictionary<string, PathProfile>();
        var bestNextKey = new Dictionary<string, string>();
        var maxEliteMemo = new Dictionary<string, int>();
        var maxRestMemo = new Dictionary<string, int>();
        var maxShopMemo = new Dictionary<string, int>();
        var maxUnknownMemo = new Dictionary<string, int>();

        PathProfile SolveBest(string key)
        {
            if (bestMemo.TryGetValue(key, out PathProfile cached)) return cached;
            if (!nodeByKey.TryGetValue(key, out MapNodeSnapshot? node))
            {
                return new PathProfile(0, 0, 0, 0, 0, 0);
            }

            double selfScore = node.Kind switch
            {
                RouteNodeKind.Elite => wElite,
                RouteNodeKind.RestSite => wRest,
                RouteNodeKind.Shop => wShop,
                RouteNodeKind.Unknown => wUnknown,
                RouteNodeKind.Monster => wMonster,
                RouteNodeKind.Treasure => wTreasure,
                RouteNodeKind.Ancient => wAncient,
                _ => 0.0
            };

            int e = node.Kind == RouteNodeKind.Elite ? 1 : 0;
            int r = node.Kind == RouteNodeKind.RestSite ? 1 : 0;
            int s = node.Kind == RouteNodeKind.Shop ? 1 : 0;
            int u = node.Kind == RouteNodeKind.Unknown ? 1 : 0;
            int m = node.Kind == RouteNodeKind.Monster ? 1 : 0;

            PathProfile bestChild = new(0, 0, 0, 0, 0, 0);
            string? chosenChildKey = null;
            bool hasChild = false;
            foreach ((int cc, int cr) in node.Children)
            {
                string ck = $"{cc},{cr}";
                if (!nodeByKey.TryGetValue(ck, out MapNodeSnapshot? childNode)) continue;
                PathProfile cp = SolveBest(ck);
                // Penalize back-to-back consecutive Elites (stricter in Act 2/3) & 3rd+ Elites in Act 2/3
                double consecutiveElitePen = 0.0;
                if (node.Kind == RouteNodeKind.Elite && childNode.Kind == RouteNodeKind.Elite)
                {
                    if (actNumber == 1)
                    {
                        if (hpRatio < 0.85 || eliteReadiness < 1.15) consecutiveElitePen = 8.5;
                    }
                    else
                    {
                        if (hpRatio < 0.90 || eliteReadiness < 1.25) consecutiveElitePen = 10.0;
                    }
                }
                double extraElitePen = (actNumber >= 2 && node.Kind == RouteNodeKind.Elite && cp.Elites >= 2) ? 7.0 : 0.0;
                double effectiveChildScore = cp.Score - consecutiveElitePen - extraElitePen;
                if (!hasChild || effectiveChildScore > bestChild.Score)
                {
                    bestChild = cp with { Score = effectiveChildScore };
                    chosenChildKey = ck;
                    hasChild = true;
                }
            }

            if (chosenChildKey != null)
            {
                bestNextKey[key] = chosenChildKey;
            }

            PathProfile res = new(
                Score: selfScore + bestChild.Score,
                Elites: e + bestChild.Elites,
                Rests: r + bestChild.Rests,
                Shops: s + bestChild.Shops,
                Unknowns: u + bestChild.Unknowns,
                Monsters: m + bestChild.Monsters);
            bestMemo[key] = res;
            return res;
        }

        int SolveMaxKind(string key, RouteNodeKind target, Dictionary<string, int> memo)
        {
            if (memo.TryGetValue(key, out int cached)) return cached;
            if (!nodeByKey.TryGetValue(key, out MapNodeSnapshot? node)) return 0;

            int self = node.Kind == target ? 1 : 0;
            int best = 0;
            foreach ((int cc, int cr) in node.Children)
            {
                string ck = $"{cc},{cr}";
                if (!nodeByKey.ContainsKey(ck)) continue;
                int v = SolveMaxKind(ck, target, memo);
                if (v > best) best = v;
            }

            int total = self + best;
            memo[key] = total;
            return total;
        }

        IReadOnlyList<(int Col, int Row)> ReconstructBalancedPath(string startKey)
        {
            var path = new List<(int Col, int Row)>();
            var visited = new HashSet<string>();
            string? cur = startKey;
            while (cur != null && visited.Add(cur) && nodeByKey.TryGetValue(cur, out MapNodeSnapshot? n))
            {
                path.Add((n.Col, n.Row));
                cur = bestNextKey.TryGetValue(cur, out string? nxt) ? nxt : null;
            }
            return path;
        }

        var scored = new List<(MapNodeSnapshot Node, PathProfile Best, int MaxE, int MaxR, int MaxS, int MaxU, IReadOnlyList<(int Col, int Row)> Path)>();
        foreach ((int col, int row) in nextCandidates.Distinct())
        {
            string k = $"{col},{row}";
            if (!nodeByKey.TryGetValue(k, out MapNodeSnapshot? node)) continue;
            PathProfile best = SolveBest(k);
            scored.Add((
                node,
                best,
                SolveMaxKind(k, RouteNodeKind.Elite, maxEliteMemo),
                SolveMaxKind(k, RouteNodeKind.RestSite, maxRestMemo),
                SolveMaxKind(k, RouteNodeKind.Shop, maxShopMemo),
                SolveMaxKind(k, RouteNodeKind.Unknown, maxUnknownMemo),
                ReconstructBalancedPath(k)));
        }

        var ranked = scored
            .OrderByDescending(x => x.Best.Score)
            .Select((x, idx) =>
            {
                string tag = x.Best.Elites >= 3 && hpRatio >= 0.6
                    ? "高收益精英线"
                    : x.Best.Rests >= 3 && hpRatio < 0.55
                        ? "稳健回血线"
                        : x.Best.Shops >= 2 && gold >= 180
                            ? "商店消费线"
                            : "综合发育线";

                string reason = BuildBranchReason(x.Node.Kind, x.Best, x.MaxE, x.MaxR, hpRatio, gold);
                return new RouteBranchRecommendation(
                    Rank: idx + 1,
                    NextCol: x.Node.Col,
                    NextRow: x.Node.Row,
                    NextKind: x.Node.Kind,
                    MaxElites: x.MaxE,
                    MaxRests: x.MaxR,
                    MaxShops: x.MaxS,
                    MaxUnknowns: x.MaxU,
                    BalancedElites: x.Best.Elites,
                    BalancedRests: x.Best.Rests,
                    BalancedShops: x.Best.Shops,
                    BalancedMonsters: x.Best.Monsters,
                    Score: (int)Math.Round(x.Best.Score),
                    Tag: tag,
                    OneLineReason: reason,
                    BalancedPath: x.Path);
            })
            .ToList();

        return new RouteAnalysisSummary(actNumber, currentRow, hpRatio, gold, style, ranked, Math.Round(eliteReadiness, 3));
    }

    public static string KindToChinese(RouteNodeKind kind) => kind switch
    {
        RouteNodeKind.Elite => "精英",
        RouteNodeKind.RestSite => "篝火",
        RouteNodeKind.Shop => "商店",
        RouteNodeKind.Unknown => "问号",
        RouteNodeKind.Monster => "小怪",
        RouteNodeKind.Treasure => "宝箱",
        RouteNodeKind.Boss => "Boss",
        RouteNodeKind.Ancient => "先古",
        _ => "节点"
    };

    private static string BuildBranchReason(
        RouteNodeKind nextKind,
        PathProfile best,
        int maxE,
        int maxR,
        double hpRatio,
        int gold)
    {
        var parts = new List<string>
        {
            $"推荐线含 {best.Elites}精英·{best.Rests}篝火·{best.Shops}商店"
        };

        if (maxE > best.Elites && hpRatio >= 0.7)
        {
            parts.Add($"上限可贪到 {maxE} 精英");
        }
        else if (hpRatio < 0.48 && nextKind == RouteNodeKind.Elite)
        {
            parts.Add("当前血线偏低，直面精英风险高");
        }
        else if (gold >= 220 && best.Shops >= 1)
        {
            parts.Add("方便及时把高金币转为战力");
        }
        else if (maxR >= 3 && hpRatio < 0.55)
        {
            parts.Add($"后续最多 {maxR} 个篝火可稳血");
        }

        return string.Join("；", parts);
    }

    /// <summary>
    /// Quantifies whether the player's actual deck + relics are strong enough to farm Elites in the current Act
    /// without suffering catastrophic HP loss (e.g. 47 HP loss to Act 1 Elite with un-synergistic cards).
    /// Returns ~0.45 for starter 10-card deck in Act 1; >= 0.85 once real frontload/AoE/defense/scaling meet Act bar.
    /// </summary>
    public static double EstimateDeckEliteReadiness(IReadOnlyList<CardSnapshot> deck, int actNumber, int relicCount, int ascensionLevel = 0)
    {
        double cardQualitySum = 0.0;
        int realAttacks = 0;
        int realBlocks = 0;
        int aoeCards = 0;
        int scalingPowers = 0;

        foreach (CardSnapshot c in deck)
        {
            if (c.Category == CardCategory.Curse)
            {
                cardQualitySum -= 3.5;
                continue;
            }

            string id = c.Id.ToUpperInvariant();
            bool isBasicStrike = id.StartsWith("STRIKE_", StringComparison.Ordinal);
            bool isBasicDefend = id.StartsWith("DEFEND_", StringComparison.Ordinal);
            if (isBasicStrike || isBasicDefend)
            {
                if (c.IsUpgraded) cardQualitySum += 1.2;
                continue;
            }

            if (c.RandomAutoPlayTopDeckAndExhaust || id is "FIGHT_ME" or "THE_GAMBIT")
            {
                cardQualitySum -= 2.0;
                continue;
            }

            int hits = Math.Max(1, c.Hits) * (c.CostsX ? 2 : 1);
            int dmg = c.BaseDamage * hits;

            if (dmg >= 8 || c.Roles.HasFlag(CardRoles.FrontloadDamage))
            {
                realAttacks++;
                cardQualitySum += 2.2 + Math.Min(2.8, dmg / 8.0);
            }
            if (c.Roles.HasFlag(CardRoles.AoE))
            {
                aoeCards++;
                cardQualitySum += 2.2;
            }
            if (c.EffectiveBlock >= 7 || c.AppliesWeak > 0 || c.AppliesStrengthDown > 0 || c.GainsIntangible > 0)
            {
                realBlocks++;
                cardQualitySum += 2.0 + Math.Min(2.5, c.EffectiveBlock / 7.0);
            }
            if (c.DrawAmount > 0)
            {
                cardQualitySum += 1.8 + c.DrawAmount * 0.6;
            }
            if (c.Category == CardCategory.Power || c.PerTurnBlock > 0 || c.PerTurnStrength > 0 || c.GainsStrength >= 2)
            {
                scalingPowers++;
                cardQualitySum += 3.2;
            }
            if (c.IsUpgraded)
            {
                cardQualitySum += 1.2;
            }
        }

        double avgDensity = cardQualitySum / Math.Max(12.0, deck.Count);
        double densityBar = actNumber switch
        {
            1 => 1.65,
            2 => 3.40,
            _ => 4.35
        };
        densityBar *= (1.0 + 0.15 * Math.Clamp(ascensionLevel / 10.0, 0.0, 1.0));

        double relicBonus = 0.10 * Math.Sqrt(Math.Max(0, relicCount - 1));
        double structAdj = 0.0;
        if (actNumber == 1)
        {
            structAdj += realAttacks < 2 ? -0.35 : (realAttacks >= 3 ? 0.15 : 0.0);
        }
        else if (actNumber == 2)
        {
            structAdj += aoeCards == 0 && realAttacks < 5 ? -0.22 : (aoeCards >= 1 ? 0.08 : 0.0);
            structAdj += realBlocks < 2 ? -0.24 : (realBlocks >= 3 ? 0.08 : 0.0);
        }
        else
        {
            structAdj += scalingPowers == 0 ? -0.28 : (scalingPowers >= 2 ? 0.12 : 0.0);
            structAdj += realBlocks < 3 ? -0.15 : 0.06;
        }

        return Math.Clamp(avgDensity / densityBar + relicBonus + structAdj, 0.35, 1.45);
    }
}
