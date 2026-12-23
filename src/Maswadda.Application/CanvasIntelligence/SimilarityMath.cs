using System.Numerics;

namespace Maswadda.Application.CanvasIntelligence;

/// <summary>A scored neighbour returned by <see cref="SimilarityMath.TopK"/>.</summary>
public readonly record struct ScoredIndex(int Index, double Score);

/// <summary>
/// Vector helpers shared by the organiser, the duplicate finder and auto-file: cosine similarity, L2 normalisation,
/// centroids and top-k search. Vectors of different lengths compare as 0.
/// </summary>
public static class SimilarityMath
{
    /// <summary>Cosine similarity in [-1, 1]; 0 for empty, zero or mismatched vectors.</summary>
    public static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length == 0 || a.Length != b.Length)
        {
            return 0;
        }

        double dot = 0, na = 0, nb = 0;
        int i = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            var vDot = Vector<float>.Zero;
            var vA = Vector<float>.Zero;
            var vB = Vector<float>.Zero;
            int width = Vector<float>.Count;
            for (; i <= a.Length - width; i += width)
            {
                var x = new Vector<float>(a[i..]);
                var y = new Vector<float>(b[i..]);
                vDot += x * y;
                vA += x * x;
                vB += y * y;
            }

            dot = Vector.Sum(vDot);
            na = Vector.Sum(vA);
            nb = Vector.Sum(vB);
        }

        for (; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        return na <= 0 || nb <= 0 ? 0 : Math.Clamp(dot / (Math.Sqrt(na) * Math.Sqrt(nb)), -1.0, 1.0);
    }

    /// <summary>A unit-length copy of <paramref name="vector"/> (zero vectors stay zero).</summary>
    public static float[] Normalize(ReadOnlySpan<float> vector)
    {
        double norm = 0;
        foreach (float v in vector)
        {
            norm += v * v;
        }

        var result = vector.ToArray();
        if (norm <= 0)
        {
            return result;
        }

        float inv = (float)(1.0 / Math.Sqrt(norm));
        for (int i = 0; i < result.Length; i++)
        {
            result[i] *= inv;
        }

        return result;
    }

    /// <summary>The normalised mean of <paramref name="vectors"/> (empty when there are none).</summary>
    public static float[] Centroid(IReadOnlyList<float[]> vectors)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        if (vectors.Count == 0)
        {
            return [];
        }

        int dims = vectors[0].Length;
        var sum = new float[dims];
        int used = 0;
        foreach (float[] v in vectors)
        {
            if (v.Length != dims)
            {
                continue;
            }

            float[] unit = Normalize(v);
            for (int i = 0; i < dims; i++)
            {
                sum[i] += unit[i];
            }

            used++;
        }

        return used == 0 ? [] : Normalize(sum);
    }

    /// <summary>The <paramref name="k"/> candidates most similar to <paramref name="query"/>, best first.</summary>
    public static IReadOnlyList<ScoredIndex> TopK(
        ReadOnlySpan<float> query,
        IReadOnlyList<float[]> candidates,
        int k,
        double minScore = double.NegativeInfinity,
        int? skipIndex = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (k <= 0 || candidates.Count == 0)
        {
            return [];
        }

        var scored = new List<ScoredIndex>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (i == skipIndex)
            {
                continue;
            }

            double score = Cosine(query, candidates[i]);
            if (score >= minScore)
            {
                scored.Add(new ScoredIndex(i, score));
            }
        }

        scored.Sort((x, y) => y.Score.CompareTo(x.Score) is var c && c != 0 ? c : x.Index.CompareTo(y.Index));
        return scored.Count > k ? scored.GetRange(0, k) : scored;
    }

    /// <summary>Full symmetric cosine matrix (diagonal 1).</summary>
    public static double[,] SimilarityMatrix(IReadOnlyList<float[]> vectors)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        int n = vectors.Count;
        float[][] units = [.. vectors.Select(v => Normalize(v))];
        var matrix = new double[n, n];
        for (int i = 0; i < n; i++)
        {
            matrix[i, i] = 1.0;
            for (int j = i + 1; j < n; j++)
            {
                double s = Cosine(units[i], units[j]);
                matrix[i, j] = s;
                matrix[j, i] = s;
            }
        }

        return matrix;
    }
}
