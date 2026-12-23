using Idrak.Abstraction.Data;
using Idrak.Vision;
using Idrak.Vision.Abstractions;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Pure-.NET perspective rectification for photographed sticky notes, receipts and whiteboards (L2.05): finds the
/// page's four corners with Idrak's <see cref="ConnectedComponents"/> over an Otsu-thresholded
/// <see cref="ForegroundImage"/>, then maps that quadrilateral onto an upright rectangle with a homography.
/// Idrak's own warp (<c>ImageWarp</c>) is internal and affine-only, so the projective sampling lives here.
/// </summary>
public static class PerspectiveRectifier
{
    /// <summary>
    /// The page's corners (top-left, top-right, bottom-right, bottom-left) in pixel coordinates, or null when no
    /// single page region covers at least <paramref name="minAreaShare"/> of the frame or the page already fills it.
    /// </summary>
    public static (double X, double Y)[]? FindPageQuad(ImageData image, double minAreaShare = 0.2)
    {
        ArgumentNullException.ThrowIfNull(image);
        int w = image.Width;
        int h = image.Height;
        if (w < 16 || h < 16)
        {
            return null;
        }

        float[] luma = ToLuma(image);
        float threshold = OtsuThreshold(luma);

        // Try a bright page on a darker background first, then a darker page on a bright background.
        (double X, double Y)[]? quad = FindQuad(luma, w, h, threshold, minAreaShare);
        if (quad is not null)
        {
            return quad;
        }

        float[] inverted = new float[luma.Length];
        for (int i = 0; i < luma.Length; i++)
        {
            inverted[i] = 1f - luma[i];
        }

        return FindQuad(inverted, w, h, 1f - threshold, minAreaShare);
    }

    /// <summary>
    /// Maps <paramref name="quad"/> (top-left, top-right, bottom-right, bottom-left) of <paramref name="image"/> onto an
    /// upright rectangle sized by the quad's longer opposite edges, sampled bilinearly (outside pixels become white).
    /// </summary>
    public static ImageData Rectify(ImageData image, IReadOnlyList<(double X, double Y)> quad)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(quad);
        if (quad.Count != 4)
        {
            throw new ArgumentException("A page quad has exactly four corners.", nameof(quad));
        }

        int outW = Math.Clamp((int)Math.Round(Math.Max(Distance(quad[0], quad[1]), Distance(quad[3], quad[2]))), 16, 4096);
        int outH = Math.Clamp((int)Math.Round(Math.Max(Distance(quad[0], quad[3]), Distance(quad[1], quad[2]))), 16, 4096);

        // Homography from the output rectangle to the source quad: each output pixel looks up where it came from.
        (double X, double Y)[] rect = [(0, 0), (outW, 0), (outW, outH), (0, outH)];
        double[] map = Homography(rect, quad);

        int w = image.Width;
        int h = image.Height;
        int c = image.Channels;
        int plane = w * h;
        int outPlane = outW * outH;
        float[] src = image.Pixels;
        float[] dst = new float[c * outPlane];

        for (int v = 0; v < outH; v++)
        {
            for (int u = 0; u < outW; u++)
            {
                double px = u + 0.5;
                double py = v + 0.5;
                double den = map[6] * px + map[7] * py + 1.0;
                double sx = (map[0] * px + map[1] * py + map[2]) / den - 0.5;
                double sy = (map[3] * px + map[4] * py + map[5]) / den - 0.5;

                int ix = (int)Math.Floor(sx);
                int iy = (int)Math.Floor(sy);
                float fx = (float)(sx - ix);
                float fy = (float)(sy - iy);
                int at = v * outW + u;
                for (int k = 0; k < c; k++)
                {
                    int offset = k * plane;
                    float v00 = Sample(src, offset, w, h, ix, iy);
                    float v01 = Sample(src, offset, w, h, ix + 1, iy);
                    float v10 = Sample(src, offset, w, h, ix, iy + 1);
                    float v11 = Sample(src, offset, w, h, ix + 1, iy + 1);
                    dst[k * outPlane + at] =
                        v00 * (1 - fx) * (1 - fy) + v01 * fx * (1 - fy) + v10 * (1 - fx) * fy + v11 * fx * fy;
                }
            }
        }

        return new ImageData(dst, c, outH, outW);
    }

    private static (double X, double Y)[]? FindQuad(float[] values, int w, int h, float threshold, double minAreaShare)
    {
        int plane = w * h;
        var foreground = new ForegroundImage(values, w, h, threshold);
        RegionMap map = ConnectedComponents.Find(foreground, Connectivity.Four, minArea: Math.Max(16, plane / 50));
        if (map.Regions.Count == 0)
        {
            return null;
        }

        Region page = map.Regions.MaxBy(r => r.Area)!;
        if (page.Area < plane * minAreaShare)
        {
            return null;
        }

        // A region spanning the whole frame is the background (or a page that already fills it): nothing to rectify.
        if (page.Box.X == 0 && page.Box.Y == 0 && page.Box.Right >= w && page.Box.Bottom >= h)
        {
            return null;
        }

        // Corners as the extreme points along the diagonals.
        ReadOnlySpan<int> labels = map.Labels;
        (double X, double Y) tl = default, tr = default, br = default, bl = default;
        int minSum = int.MaxValue, maxSum = int.MinValue, minDiff = int.MaxValue, maxDiff = int.MinValue;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                if (labels[row + x] != page.Label)
                {
                    continue;
                }

                int sum = x + y;
                int diff = x - y;
                if (sum < minSum) { minSum = sum; tl = (x, y); }
                if (sum > maxSum) { maxSum = sum; br = (x + 1, y + 1); }
                if (diff > maxDiff) { maxDiff = diff; tr = (x + 1, y); }
                if (diff < minDiff) { minDiff = diff; bl = (x, y + 1); }
            }
        }

        (double X, double Y)[] quad = [tl, tr, br, bl];
        return QuadArea(quad) >= plane * minAreaShare ? quad : null;
    }

    private static float Sample(float[] src, int offset, int w, int h, int x, int y) =>
        (uint)x < (uint)w && (uint)y < (uint)h ? src[offset + y * w + x] : 1f;

    private static float[] ToLuma(ImageData image)
    {
        int plane = image.Width * image.Height;
        float[] px = image.Pixels;
        float[] luma = new float[plane];
        if (image.Channels >= 3)
        {
            for (int i = 0; i < plane; i++)
            {
                luma[i] = 0.2126f * px[i] + 0.7152f * px[plane + i] + 0.0722f * px[2 * plane + i];
            }
        }
        else
        {
            Array.Copy(px, luma, plane);
        }

        return luma;
    }

    private static float OtsuThreshold(float[] values)
    {
        const int Bins = 256;
        int[] histogram = new int[Bins];
        foreach (float v in values)
        {
            histogram[Math.Clamp((int)(v * (Bins - 1) + 0.5f), 0, Bins - 1)]++;
        }

        double total = values.Length;
        double sumAll = 0;
        for (int i = 0; i < Bins; i++)
        {
            sumAll += i * (double)histogram[i];
        }

        double sumBelow = 0;
        double weightBelow = 0;
        double bestVariance = -1;
        int bestBin = Bins / 2;
        for (int i = 0; i < Bins; i++)
        {
            weightBelow += histogram[i];
            if (weightBelow == 0)
            {
                continue;
            }

            double weightAbove = total - weightBelow;
            if (weightAbove == 0)
            {
                break;
            }

            sumBelow += i * (double)histogram[i];
            double meanBelow = sumBelow / weightBelow;
            double meanAbove = (sumAll - sumBelow) / weightAbove;
            double variance = weightBelow * weightAbove * (meanBelow - meanAbove) * (meanBelow - meanAbove);
            if (variance > bestVariance)
            {
                bestVariance = variance;
                bestBin = i;
            }
        }

        return (bestBin + 0.5f) / (Bins - 1);
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double QuadArea(IReadOnlyList<(double X, double Y)> q)
    {
        double area = 0;
        for (int i = 0; i < q.Count; i++)
        {
            (double X, double Y) a = q[i];
            (double X, double Y) b = q[(i + 1) % q.Count];
            area += a.X * b.Y - b.X * a.Y;
        }

        return Math.Abs(area) * 0.5;
    }

    /// <summary>The 3x3 homography (h33 = 1, row-major, 8 values) taking each <paramref name="from"/> corner to its <paramref name="to"/> corner.</summary>
    private static double[] Homography(IReadOnlyList<(double X, double Y)> from, IReadOnlyList<(double X, double Y)> to)
    {
        double[,] a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            (double x, double y) = from[i];
            (double u, double v) = to[i];
            int r = i * 2;
            a[r, 0] = x; a[r, 1] = y; a[r, 2] = 1; a[r, 6] = -u * x; a[r, 7] = -u * y; a[r, 8] = u;
            a[r + 1, 3] = x; a[r + 1, 4] = y; a[r + 1, 5] = 1; a[r + 1, 6] = -v * x; a[r + 1, 7] = -v * y; a[r + 1, 8] = v;
        }

        // Gaussian elimination with partial pivoting on the augmented 8x9 system.
        for (int col = 0; col < 8; col++)
        {
            int pivot = col;
            for (int r = col + 1; r < 8; r++)
            {
                if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col]))
                {
                    pivot = r;
                }
            }

            if (Math.Abs(a[pivot, col]) < 1e-12)
            {
                throw new ArgumentException("The page corners are degenerate (three of them are on one line).");
            }

            if (pivot != col)
            {
                for (int k = 0; k < 9; k++)
                {
                    (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
                }
            }

            for (int r = 0; r < 8; r++)
            {
                if (r == col)
                {
                    continue;
                }

                double factor = a[r, col] / a[col, col];
                for (int k = col; k < 9; k++)
                {
                    a[r, k] -= factor * a[col, k];
                }
            }
        }

        double[] h = new double[8];
        for (int i = 0; i < 8; i++)
        {
            h[i] = a[i, 8] / a[i, i];
        }

        return h;
    }
}
