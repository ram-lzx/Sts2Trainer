using System;
using System.Collections.Generic;

namespace Sts2Trainer.Core.Overworld;

public enum CrystalSphereItemKind
{
    Relic,
    RareCard,
    UncommonCard,
    CommonCard,
    RarePotion,
    CommonPotion,
    BigGold,
    SmallGold,
    Curse
}

public sealed record CrystalSphereItemSnapshot(
    CrystalSphereItemKind Kind,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsGood);

public sealed record CrystalSphereMove(
    bool UseBigTool,
    int X,
    int Y,
    double Score,
    string Reason);

/// <summary>
/// Pure-C# exact Clairvoyant solver for the 11x11 Crystal Sphere minigame.
/// Strictly avoids Curse cells while maximizing completed high-value rewards within remaining divinations.
/// </summary>
public static class CrystalSphereSolver
{
    public static double GetItemValue(CrystalSphereItemKind kind) => kind switch
    {
        CrystalSphereItemKind.Relic => 100.0,
        CrystalSphereItemKind.RareCard => 58.0,
        CrystalSphereItemKind.RarePotion => 52.0,
        CrystalSphereItemKind.UncommonCard => 38.0,
        CrystalSphereItemKind.CommonPotion => 34.0,
        CrystalSphereItemKind.BigGold => 24.0,
        CrystalSphereItemKind.CommonCard => 22.0,
        CrystalSphereItemKind.SmallGold => 12.0,
        CrystalSphereItemKind.Curse => -200.0,
        _ => 0.0
    };

    public static string GetShortLabel(CrystalSphereItemKind kind) => kind switch
    {
        CrystalSphereItemKind.Relic => "遗",
        CrystalSphereItemKind.RareCard => "金卡",
        CrystalSphereItemKind.UncommonCard => "蓝卡",
        CrystalSphereItemKind.CommonCard => "白卡",
        CrystalSphereItemKind.RarePotion => "稀药",
        CrystalSphereItemKind.CommonPotion => "药",
        CrystalSphereItemKind.BigGold => "大金",
        CrystalSphereItemKind.SmallGold => "金",
        CrystalSphereItemKind.Curse => "诅",
        _ => "?"
    };

    public static CrystalSphereMove? ChooseNextMove(
        int width,
        int height,
        bool[,] isHidden,
        IReadOnlyList<CrystalSphereItemSnapshot> items,
        int divinationsLeft)
    {
        if (width <= 0 || height <= 0 || divinationsLeft <= 0) return null;

        var itemGrid = new int[width, height];
        for (int gx = 0; gx < width; gx++)
        {
            for (int gy = 0; gy < height; gy++)
            {
                itemGrid[gx, gy] = -1;
            }
        }

        var remHidden = new int[items.Count];
        var curseCells = new bool[width, height];
        for (int idx = 0; idx < items.Count; idx++)
        {
            CrystalSphereItemSnapshot it = items[idx];
            int hiddenCount = 0;
            for (int dx = 0; dx < it.Width; dx++)
            {
                for (int dy = 0; dy < it.Height; dy++)
                {
                    int cx = it.X + dx;
                    int cy = it.Y + dy;
                    if (cx < 0 || cx >= width || cy < 0 || cy >= height) continue;
                    itemGrid[cx, cy] = idx;
                    if (!it.IsGood) curseCells[cx, cy] = true;
                    if (isHidden[cx, cy]) hiddenCount++;
                }
            }
            remHidden[idx] = hiddenCount;
        }

        CrystalSphereMove? best = null;
        var hitCounts = new int[items.Count];
        var touchedIndices = new List<int>(8);

        for (int tool = 0; tool < 2; tool++)
        {
            bool useBig = tool == 0;
            int radius = useBig ? 1 : 0;

            for (int x = 0; x < width; x++)
            {
                for (int y = 0; y < height; y++)
                {
                    int hiddenCleared = 0;
                    int curseHits = 0;
                    touchedIndices.Clear();

                    int minX = Math.Max(0, x - radius);
                    int maxX = Math.Min(width - 1, x + radius);
                    int minY = Math.Max(0, y - radius);
                    int maxY = Math.Min(height - 1, y + radius);

                    for (int cx = minX; cx <= maxX; cx++)
                    {
                        for (int cy = minY; cy <= maxY; cy++)
                        {
                            if (!isHidden[cx, cy]) continue;
                            hiddenCleared++;
                            if (curseCells[cx, cy]) curseHits++;
                            int itemIdx = itemGrid[cx, cy];
                            if (itemIdx >= 0)
                            {
                                if (hitCounts[itemIdx] == 0) touchedIndices.Add(itemIdx);
                                hitCounts[itemIdx]++;
                            }
                        }
                    }

                    if (hiddenCleared == 0)
                    {
                        foreach (int ti in touchedIndices) hitCounts[ti] = 0;
                        continue;
                    }

                    // Strict safety: never finish revealing a Curse!
                    bool finishesCurse = false;
                    foreach (int ti in touchedIndices)
                    {
                        if (!items[ti].IsGood && remHidden[ti] > 0 && remHidden[ti] - hitCounts[ti] <= 0)
                        {
                            finishesCurse = true;
                            break;
                        }
                    }

                    if (finishesCurse)
                    {
                        foreach (int ti in touchedIndices) hitCounts[ti] = 0;
                        continue;
                    }

                    double score = curseHits > 0 ? -5000.0 * curseHits : 0.0;
                    int completedCount = 0;
                    CrystalSphereItemKind topCompletedKind = CrystalSphereItemKind.SmallGold;
                    double topCompletedVal = -1.0;
                    CrystalSphereItemKind topProgressKind = CrystalSphereItemKind.SmallGold;
                    double topProgressVal = -1.0;

                    foreach (int ti in touchedIndices)
                    {
                        CrystalSphereItemSnapshot it = items[ti];
                        int cleared = hitCounts[ti];
                        hitCounts[ti] = 0;

                        if (!it.IsGood || remHidden[ti] <= 0) continue;

                        double val = GetItemValue(it.Kind);
                        int remBefore = remHidden[ti];
                        int remAfter = remBefore - cleared;

                        if (remAfter == 0)
                        {
                            completedCount++;
                            score += val * 2.5;
                            if (val > topCompletedVal)
                            {
                                topCompletedVal = val;
                                topCompletedKind = it.Kind;
                            }
                        }
                        else
                        {
                            int minClicksAfter = (remAfter + 8) / 9;
                            if (divinationsLeft - 1 >= minClicksAfter)
                            {
                                score += val * (cleared / (double)remBefore) * (1.2 + 0.8 / remAfter);
                                if (val > topProgressVal)
                                {
                                    topProgressVal = val;
                                    topProgressKind = it.Kind;
                                }
                            }
                            else
                            {
                                score += 0.01 * cleared;
                            }
                        }
                    }

                    if (curseHits == 0)
                    {
                        score += useBig ? 0.5 + hiddenCleared * 0.05 : 0.0;
                    }

                    if (best == null || score > best.Score)
                    {
                        string toolTag = useBig ? "大占卜(3×3)" : "小占卜(1×1)";
                        string reason = completedCount > 0
                            ? $"{toolTag} 直接揭开【{GetShortLabel(topCompletedKind)}】{(completedCount > 1 ? $"等{completedCount}件" : "")}"
                            : topProgressVal > 0
                                ? $"{toolTag} 推进【{GetShortLabel(topProgressKind)}】{(curseHits == 0 ? "(零诅咒风险)" : "(⚠碰诅咒边缘)")}"
                                : $"{toolTag} 安全开雾";
                        best = new CrystalSphereMove(useBig, x, y, score, reason);
                    }
                }
            }
        }

        return best;
    }
}
