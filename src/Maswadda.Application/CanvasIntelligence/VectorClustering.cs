namespace Maswadda.Application.CanvasIntelligence;

/// <summary>Cluster assignment of each input vector (cluster 0 is the largest), plus the quality of the cut.</summary>
public sealed record ClusteringResult(IReadOnlyList<int> Assignments, int ClusterCount, double Silhouette);

/// <summary>
/// Average-linkage agglomerative clustering on cosine similarity with an automatic number of clusters: the dendrogram
/// is cut at the k (2..√n+2, at most 20) with the best silhouette score. Very small sets (2–3 vectors) are linked by a
/// similarity threshold instead. Deterministic for a given input order.
/// </summary>
public static class VectorClustering
{
    /// <summary>Clusters <paramref name="vectors"/>.</summary>
    /// <param name="vectors">One vector per item (same length).</param>
    /// <param name="linkThreshold">For 2–3 items: link two items when their cosine is at least this.</param>
    /// <param name="fixedClusterCount">Force a cluster count instead of choosing one.</param>
    public static ClusteringResult Cluster(IReadOnlyList<float[]> vectors, double linkThreshold = 0.5, int? fixedClusterCount = null)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        int n = vectors.Count;
        if (n == 0)
        {
            return new ClusteringResult([], 0, 0);
        }

        if (n == 1)
        {
            return new ClusteringResult([0], 1, 0);
        }

        double[,] sim = SimilarityMath.SimilarityMatrix(vectors);
        IReadOnlyList<(int A, int B)> merges = BuildDendrogram(sim, n);

        if (fixedClusterCount is { } fixedK)
        {
            int k = Math.Clamp(fixedK, 1, n);
            int[] forced = CutAt(merges, n, k);
            return Finish(forced, Silhouette(sim, forced));
        }

        if (n <= 3)
        {
            return Finish(LinkByThreshold(sim, n, linkThreshold), 0);
        }

        int maxK = Math.Min(Math.Min(20, n - 1), (int)Math.Round(Math.Sqrt(n)) + 2);
        int[] best = new int[n];
        double bestScore = double.NegativeInfinity;
        for (int k = 2; k <= maxK; k++)
        {
            int[] cut = CutAt(merges, n, k);
            double score = Silhouette(sim, cut);
            if (score > bestScore + 1e-9)
            {
                bestScore = score;
                best = cut;
            }
        }

        // No structure at all (every cut is worse than random): keep everything together.
        return bestScore <= 0 ? Finish(new int[n], 0) : Finish(best, bestScore);
    }

    /// <summary>Mean silhouette (cosine distance) of an assignment; singletons score 0.</summary>
    public static double Silhouette(double[,] sim, IReadOnlyList<int> assignments)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(assignments);
        int n = assignments.Count;
        int clusters = assignments.Count == 0 ? 0 : assignments.Max() + 1;
        if (clusters < 2)
        {
            return 0;
        }

        var sizes = new int[clusters];
        foreach (int c in assignments)
        {
            sizes[c]++;
        }

        double total = 0;
        var sums = new double[clusters];
        for (int i = 0; i < n; i++)
        {
            Array.Clear(sums);
            for (int j = 0; j < n; j++)
            {
                if (i != j)
                {
                    sums[assignments[j]] += 1.0 - sim[i, j];
                }
            }

            int own = assignments[i];
            if (sizes[own] <= 1)
            {
                continue;
            }

            double a = sums[own] / (sizes[own] - 1);
            double b = double.PositiveInfinity;
            for (int c = 0; c < clusters; c++)
            {
                if (c != own && sizes[c] > 0)
                {
                    b = Math.Min(b, sums[c] / sizes[c]);
                }
            }

            double denominator = Math.Max(a, b);
            total += denominator <= 0 || double.IsInfinity(b) ? 0 : (b - a) / denominator;
        }

        return total / n;
    }

    /// <summary>The merge order of average-linkage clustering (pairs of cluster representatives, n−1 merges).</summary>
    private static List<(int A, int B)> BuildDendrogram(double[,] sim, int n)
    {
        var linkage = (double[,])sim.Clone();
        var size = new int[n];
        var alive = new bool[n];
        Array.Fill(size, 1);
        Array.Fill(alive, true);
        var merges = new List<(int, int)>(n - 1);

        for (int step = 0; step < n - 1; step++)
        {
            int bestA = -1, bestB = -1;
            double best = double.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                if (!alive[i])
                {
                    continue;
                }

                for (int j = i + 1; j < n; j++)
                {
                    if (alive[j] && linkage[i, j] > best)
                    {
                        best = linkage[i, j];
                        bestA = i;
                        bestB = j;
                    }
                }
            }

            merges.Add((bestA, bestB));
            int total = size[bestA] + size[bestB];
            for (int k = 0; k < n; k++)
            {
                if (alive[k] && k != bestA && k != bestB)
                {
                    double merged = ((size[bestA] * linkage[bestA, k]) + (size[bestB] * linkage[bestB, k])) / total;
                    linkage[bestA, k] = merged;
                    linkage[k, bestA] = merged;
                }
            }

            size[bestA] = total;
            alive[bestB] = false;
        }

        return merges;
    }

    /// <summary>Replays the first n−k merges to get k clusters.</summary>
    private static int[] CutAt(IReadOnlyList<(int A, int B)> merges, int n, int k)
    {
        var parent = new int[n];
        for (int i = 0; i < n; i++)
        {
            parent[i] = i;
        }

        for (int m = 0; m < n - k && m < merges.Count; m++)
        {
            Union(parent, merges[m].A, merges[m].B);
        }

        return Labels(parent);
    }

    private static int[] LinkByThreshold(double[,] sim, int n, double threshold)
    {
        var parent = new int[n];
        for (int i = 0; i < n; i++)
        {
            parent[i] = i;
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                if (sim[i, j] >= threshold)
                {
                    Union(parent, i, j);
                }
            }
        }

        return Labels(parent);
    }

    private static int Find(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }

        return x;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int ra = Find(parent, a), rb = Find(parent, b);
        if (ra != rb)
        {
            parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }
    }

    private static int[] Labels(int[] parent)
    {
        var map = new Dictionary<int, int>();
        var labels = new int[parent.Length];
        for (int i = 0; i < parent.Length; i++)
        {
            int root = Find(parent, i);
            if (!map.TryGetValue(root, out int label))
            {
                label = map.Count;
                map[root] = label;
            }

            labels[i] = label;
        }

        return labels;
    }

    /// <summary>Renumbers clusters by size (largest first, ties by first member) so output is stable.</summary>
    private static ClusteringResult Finish(int[] raw, double silhouette)
    {
        var order = raw
            .Select((c, index) => (c, index))
            .GroupBy(t => t.c)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(t => t.index))
            .Select((g, rank) => (g.Key, rank))
            .ToDictionary(t => t.Key, t => t.rank);
        int[] labels = [.. raw.Select(c => order[c])];
        return new ClusteringResult(labels, order.Count, silhouette);
    }
}
