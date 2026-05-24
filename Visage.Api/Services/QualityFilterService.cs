using System.Buffers;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Visage.Api.Services;

/// <summary>
/// Spec §8.3 — pure C# quality filters. No model needed.
///
/// Implemented filters:
///   1. Blur detection  — Laplacian variance on grayscale. Score &lt; threshold → IsBlurry = true.
///   2. Near-duplicate  — Perceptual hash (pHash 64-bit DCT). Hamming distance &lt; 8 → IsDuplicate = true.
///      Keeps the sharpest photo of a duplicate set.
///
/// Blink/eyes-closed detection requires face landmark output (from a face detector),
/// which is not available in v1 (no SCRFD yet). The flag is reserved but not set here.
/// </summary>
public class QualityFilterService
{
    /// <summary>
    /// Laplacian variance below this value = blurry (spec default 80).
    /// Tunable in settings in a future version.
    /// </summary>
    public double BlurThreshold { get; set; } = 80.0;

    /// <summary>
    /// Hamming distance ≤ this value = near-duplicate (spec: &lt; 8).
    /// </summary>
    public int DuplicateHammingThreshold { get; set; } = 8;

    // ── Public API ──────────────────────────────────────────────────────────

    /// <summary>
    /// Returns the Laplacian variance (blur score) for the image.
    /// Higher = sharper. Call this per photo; compare to BlurThreshold.
    /// </summary>
    public double ComputeBlurScore(string imagePath)
    {
        using var img = Image.Load<L8>(imagePath); // grayscale
        img.Mutate(x => x.Resize(new ResizeOptions
        {
            Size = new Size(512, 512),
            Mode = ResizeMode.Max,
        }));

        return LaplacianVariance(img);
    }

    /// <summary>
    /// Returns a 64-bit perceptual hash for the image.
    /// Two images with Hamming(hash1, hash2) &lt;= 8 are near-duplicates.
    /// </summary>
    public ulong ComputePerceptualHash(string imagePath)
    {
        using var img = Image.Load<L8>(imagePath);
        return DctHash(img);
    }

    /// <summary>
    /// Given a list of (photoId, blurScore, pHash) for all photos in a project,
    /// marks duplicates: keeps the sharpest photo in each duplicate cluster,
    /// flags the rest as duplicates.
    /// Returns set of photoIds that are duplicates (should be flagged IsDuplicate=true).
    /// </summary>
    public HashSet<int> FindDuplicates(IReadOnlyList<PhotoQuality> photos)
    {
        var duplicates = new HashSet<int>();
        var processed  = new HashSet<int>(); // already assigned to a duplicate group

        for (int i = 0; i < photos.Count; i++)
        {
            if (processed.Contains(photos[i].PhotoId)) continue;

            // Find all photos within hamming distance of photos[i]
            var group = new List<PhotoQuality> { photos[i] };

            for (int j = i + 1; j < photos.Count; j++)
            {
                if (processed.Contains(photos[j].PhotoId)) continue;
                if (HammingDistance(photos[i].PHash, photos[j].PHash) <= DuplicateHammingThreshold)
                {
                    group.Add(photos[j]);
                    processed.Add(photos[j].PhotoId);
                }
            }

            if (group.Count > 1)
            {
                processed.Add(photos[i].PhotoId);
                // Keep the sharpest; mark the rest as duplicates
                var sharpest = group.OrderByDescending(p => p.BlurScore).First();
                foreach (var p in group)
                {
                    if (p.PhotoId != sharpest.PhotoId)
                        duplicates.Add(p.PhotoId);
                }
            }
        }

        return duplicates;
    }

    // ── Laplacian variance ──────────────────────────────────────────────────

    /// <summary>
    /// Discrete Laplacian convolution on a grayscale image.
    /// Kernel: [0,1,0 / 1,-4,1 / 0,1,0]
    /// Variance of the result = sharpness measure.
    /// </summary>
    private static double LaplacianVariance(Image<L8> img)
    {
        int w = img.Width, h = img.Height;
        if (w < 3 || h < 3) return 0;

        double sum = 0, sumSq = 0;
        long count = 0;

        // Iterate interior pixels only (skip 1-pixel border)
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 1; y < h - 1; y++)
            {
                var rowAbove  = accessor.GetRowSpan(y - 1);
                var rowCenter = accessor.GetRowSpan(y);
                var rowBelow  = accessor.GetRowSpan(y + 1);

                for (int x = 1; x < w - 1; x++)
                {
                    double lap = (double)rowAbove[x].PackedValue
                               + rowBelow[x].PackedValue
                               + rowCenter[x - 1].PackedValue
                               + rowCenter[x + 1].PackedValue
                               - 4.0 * rowCenter[x].PackedValue;

                    sum   += lap;
                    sumSq += lap * lap;
                    count++;
                }
            }
        });

        if (count == 0) return 0;
        double mean     = sum / count;
        double variance = sumSq / count - mean * mean;
        return variance;
    }

    // ── Perceptual hash (pHash / DCT hash) ─────────────────────────────────

    private const int HashSize = 32; // reduce to 32×32, take 8×8 DCT → 64-bit

    // Cosine table: s_cosTable[k, n] = cos((2n+1)*k*π / (2*HashSize))
    // Built once at startup; eliminates HashSize^4 Math.Cos calls per photo.
    private static readonly double[,] s_cosTable = BuildCosTable();

    private static double[,] BuildCosTable()
    {
        var t = new double[HashSize, HashSize];
        for (int k = 0; k < HashSize; k++)
            for (int n = 0; n < HashSize; n++)
                t[k, n] = Math.Cos((2 * n + 1) * k * Math.PI / (2 * HashSize));
        return t;
    }

    /// <summary>
    /// DCT-based perceptual hash (64-bit).
    ///   1. Reduce image to 32×32 grayscale
    ///   2. Separable 2D DCT — O(n³) instead of naive O(n⁴)
    ///   3. Take top-left 8×8 AC coefficients (skip DC at [0,0])
    ///   4. Median-threshold → 64 bits
    /// Temp buffers are rented from ArrayPool to minimise GC pressure.
    /// </summary>
    private static ulong DctHash(Image<L8> original)
    {
        using var small = original.Clone(ctx =>
            ctx.Resize(new Size(HashSize, HashSize)));

        // Rent scratch buffers — returned in finally so exceptions can't leak them.
        double[] pixBuf = ArrayPool<double>.Shared.Rent(HashSize * HashSize);
        double[] rowBuf = ArrayPool<double>.Shared.Rent(HashSize * HashSize);
        double[] acBuf  = ArrayPool<double>.Shared.Rent(64);
        try
        {
            small.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < HashSize; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < HashSize; x++)
                        pixBuf[y * HashSize + x] = row[x].PackedValue;
                }
            });

            // Separable 2D DCT-II:
            // Step 1 — row-wise unnormalised 1D DCT:
            //   rowBuf[y * N + u] = Σ_x pix[y*N+x] * cosTable[u, x]
            for (int y = 0; y < HashSize; y++)
                for (int u = 0; u < HashSize; u++)
                {
                    double s = 0;
                    for (int x = 0; x < HashSize; x++)
                        s += pixBuf[y * HashSize + x] * s_cosTable[u, x];
                    rowBuf[y * HashSize + u] = s;
                }

            // Step 2 — column-wise with normalisation; only compute the 8×8
            // top-left AC block that the hash actually needs.
            const int N    = 8;
            double   scale = 2.0 / HashSize; // = sqrt(2/N)^2
            int      acIdx = 0;

            for (int u = 0; u < N; u++)
            {
                double cu = u == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
                for (int v = 0; v < N; v++)
                {
                    if (u == 0 && v == 0) continue; // skip DC
                    double cv = v == 0 ? 1.0 / Math.Sqrt(2) : 1.0;
                    double s  = 0;
                    for (int y = 0; y < HashSize; y++)
                        s += rowBuf[y * HashSize + u] * s_cosTable[v, y];
                    acBuf[acIdx++] = cu * cv * scale * s;
                }
            }

            // acIdx == 63  (= N*N - 1)
            double median = MedianOf(acBuf, acIdx);
            ulong  hash   = 0;
            for (int i = 0; i < acIdx; i++)
                if (acBuf[i] > median) hash |= 1UL << i;

            return hash;
        }
        finally
        {
            ArrayPool<double>.Shared.Return(pixBuf);
            ArrayPool<double>.Shared.Return(rowBuf);
            ArrayPool<double>.Shared.Return(acBuf);
        }
    }

    // Stack-allocates the sort copy — 63 doubles = 504 bytes, well within stack budget.
    private static double MedianOf(double[] buf, int count)
    {
        Span<double> sorted = stackalloc double[63];
        buf.AsSpan(0, count).CopyTo(sorted);
        MemoryExtensions.Sort(sorted);
        return count % 2 == 0
            ? (sorted[count / 2 - 1] + sorted[count / 2]) / 2.0
            : sorted[count / 2];
    }

    // ── Hamming distance ────────────────────────────────────────────────────

    /// <summary>Bit-count difference between two 64-bit hashes (popcount of XOR).</summary>
    public static int HammingDistance(ulong a, ulong b)
    {
        ulong xor = a ^ b;
        // Brian Kernighan popcount
        int count = 0;
        while (xor != 0) { xor &= xor - 1; count++; }
        return count;
    }
}

/// <summary>Lightweight DTO used by FindDuplicates.</summary>
public record PhotoQuality(int PhotoId, double BlurScore, ulong PHash);
