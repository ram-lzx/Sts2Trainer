using System;
using System.Collections.Generic;

namespace Sts2Trainer.Core.Overworld;

public readonly record struct ExplorationPick(int SelectedIndex, bool Explored, double Propensity);

/// <summary>
/// Controlled Softmax-mixture exploration sampler for off-policy overworld data collection.
/// Preserves exact behavioral propensity p(a | s) for downstream IPS / Doubly-Robust ML training.
/// </summary>
public static class ExplorationSampler
{
    public static ExplorationPick Sample(
        IReadOnlyList<int> sortedDescendingScores,
        double eps,
        double temperature,
        int maxGapFromBest,
        int seedHash,
        int maxTopK = 3)
    {
        if (sortedDescendingScores.Count <= 1 || eps <= 0.0)
        {
            return new ExplorationPick(0, false, 1.0);
        }

        double clampedEps = Math.Clamp(eps, 0.0, 0.5);
        int topScore = sortedDescendingScores[0];
        int limit = Math.Min(Math.Max(1, maxTopK), sortedDescendingScores.Count);

        int eligibleCount = 1;
        while (eligibleCount < limit && topScore - sortedDescendingScores[eligibleCount] <= maxGapFromBest)
        {
            eligibleCount++;
        }

        if (eligibleCount <= 1)
        {
            return new ExplorationPick(0, false, 1.0);
        }

        double temp = Math.Max(1.0, temperature);
        var expWeights = new double[eligibleCount];
        double expSum = 0.0;
        for (int i = 0; i < eligibleCount; i++)
        {
            double w = Math.Exp((sortedDescendingScores[i] - topScore) / temp);
            expWeights[i] = w;
            expSum += w;
        }

        var probs = new double[eligibleCount];
        for (int i = 0; i < eligibleCount; i++)
        {
            double q = expWeights[i] / expSum;
            probs[i] = i == 0
                ? (1.0 - clampedEps) + clampedEps * q
                : clampedEps * q;
        }

        double u = new Random(seedHash).NextDouble();
        double cdf = 0.0;
        for (int i = 0; i < eligibleCount; i++)
        {
            cdf += probs[i];
            if (u < cdf || i == eligibleCount - 1)
            {
                return new ExplorationPick(i, i != 0, probs[i]);
            }
        }

        return new ExplorationPick(0, false, probs[0]);
    }
}
