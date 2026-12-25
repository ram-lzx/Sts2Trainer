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
    IReadOnlyList<RouteBranchRecommendation> Branches);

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
        int gold)
    {
        int actNumber = Math.Max(1, actIndex + 1);
        double hpRatio = playerMaxHp > 0 ? Math.Clamp((double)playerHp / playerMaxHp, 0.0, 1.0) : 1.0;

        string style = hpRatio < 0.45
            ? "残血避险（优先篝火/避开密集精英）"
            : gold >= 220
                ? "高金发育（优先经过商店 + 合理打精英）"
                : hpRatio >= 0.72
                    ? "高血贪发育（优先多精英 + 篝火升级）"
                    : "稳健推进（平衡精英、篝火与事件）";

        if (nextCandidates.Count == 0 || allNodes.Count == 0)
        {
            return new RouteAnalysisSummary(actNumber, currentRow, hpRatio, gold, style, Array.Empty<RouteBranchRecommendation>());
        }

        var nodeByKey = allNodes.ToDictionary(n => n.Key, n => n);

        // Per-node contextual value weights based on current HP, Gold, and Act
        double wElite = hpRatio >= 0.68 ? 16.0 : (hpRatio >= 0.48 ? 9.0 : -8.0);
        double wRest = hpRatio < 0.50 ? 18.0 : 12.0; // Rests are great for both healing and smithing
        double wShop = gold >= 220 ? 13.0 : (gold >= 130 ? 7.5 : 2.5);
        double wUnknown = actNumber >= 2 ? 7.0 : 6.0;
        double wMonster = actNumber == 1 ? 6.5 : 4.0; // Act 1 needs early card rewards
        double wTreasure = 9.0;
        double wAncient = 12.0;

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
                if (!nodeByKey.ContainsKey(ck)) continue;
                PathProfile cp = SolveBest(ck);
                if (!hasChild || cp.Score > bestChild.Score)
                {
                    bestChild = cp;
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

        return new RouteAnalysisSummary(actNumber, currentRow, hpRatio, gold, style, ranked);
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
}
