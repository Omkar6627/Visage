using Visage.MlSpike;

namespace Visage.MlSpike.Tests;

/// <summary>
/// ML spike tests using actual test assets from TestAssets/.
///
/// Images:
///   WIN_20260422_20_05_54_Pro.jpg — 6 shots of 1–3 people taken 28 seconds apart.
///   WIN_20260422_20_05_57_Pro.jpg   All taken in the same room. CLIP should see them
///   WIN_20260422_20_06_00_Pro.jpg   as very similar (same scene > 0.72).
///   WIN_20260422_20_06_07_Pro.jpg
///   WIN_20260422_20_06_13_Pro.jpg
///   WIN_20260422_20_06_22_Pro.jpg
///
/// Models:
///   clip_visual.onnx  — CLIP ViT-B/32 visual encoder (512-dim)
///   arcface_r50.onnx  — ArcFace ResNet-50 face identity encoder (512-dim)
/// </summary>
public class EmbeddingServiceTests
{
    private static readonly string AssetsDir =
        Path.Combine(AppContext.BaseDirectory, "TestAssets");

    private static string Asset(string name) => Path.Combine(AssetsDir, name);

    // ── CLIP tests ──────────────────────────────────────────────────────────

    [Fact]
    public void ClipEmbedding_ReturnsDim512()
    {
        using var svc = new EmbeddingService(Asset("clip_visual.onnx"));
        var emb = svc.GetEmbedding(Asset("WIN_20260422_20_05_54_Pro.jpg"));
        Assert.Equal(512, emb.Length);
    }

    [Fact]
    public void ClipEmbedding_SameSession_ScoresAboveClusteringThreshold()
    {
        // All 6 photos were taken in the same room within 28 seconds — CLIP scene
        // similarity should comfortably exceed the clustering threshold of 0.72.
        using var svc = new EmbeddingService(Asset("clip_visual.onnx"));

        var files = new[]
        {
            "WIN_20260422_20_05_54_Pro.jpg",
            "WIN_20260422_20_05_57_Pro.jpg",
            "WIN_20260422_20_06_00_Pro.jpg",
            "WIN_20260422_20_06_07_Pro.jpg",
            "WIN_20260422_20_06_13_Pro.jpg",
            "WIN_20260422_20_06_22_Pro.jpg",
        };

        var embs = files.Select(f =>
        {
            var v = svc.GetEmbedding(Asset(f));
            EmbeddingMath.L2Normalize(v);
            return v;
        }).ToArray();

        // Every pair from the same session must score above 0.72
        for (int i = 0; i < embs.Length; i++)
        for (int j = i + 1; j < embs.Length; j++)
        {
            float sim = EmbeddingMath.CosineSimilarity(embs[i], embs[j]);
            Assert.True(sim > 0.72f,
                $"Pair ({files[i]}, {files[j]}): expected sim > 0.72, got {sim:F4}");
        }
    }

    [Fact]
    public void ClipEmbedding_AllSameSession_AllPairsAboveThreshold()
    {
        // If every pair exceeds the clustering threshold (0.72), the greedy clusterer
        // will put all 6 same-session photos into a single cluster.
        using var svc = new EmbeddingService(Asset("clip_visual.onnx"));

        var files = new[]
        {
            "WIN_20260422_20_05_54_Pro.jpg",
            "WIN_20260422_20_05_57_Pro.jpg",
            "WIN_20260422_20_06_00_Pro.jpg",
            "WIN_20260422_20_06_07_Pro.jpg",
            "WIN_20260422_20_06_13_Pro.jpg",
            "WIN_20260422_20_06_22_Pro.jpg",
        };

        var embs = files.Select(f =>
        {
            var v = svc.GetEmbedding(Asset(f));
            EmbeddingMath.L2Normalize(v);
            return v;
        }).ToArray();

        var below = new List<string>();
        for (int i = 0; i < embs.Length; i++)
        for (int j = i + 1; j < embs.Length; j++)
        {
            float sim = EmbeddingMath.CosineSimilarity(embs[i], embs[j]);
            if (sim <= 0.72f)
                below.Add($"({Path.GetFileNameWithoutExtension(files[i])}, " +
                          $"{Path.GetFileNameWithoutExtension(files[j])}): {sim:F4}");
        }

        Assert.True(below.Count == 0,
            $"Pairs below clustering threshold 0.72:\n" + string.Join("\n", below));
    }

    // ── ArcFace tests ───────────────────────────────────────────────────────

    [Fact]
    public void ArcFaceEmbedding_ReturnsDim512()
    {
        // Runs ArcFace on a full photo (no face detection crop).
        // This validates model loading and tensor shape — not identity accuracy.
        using var svc = new FaceEmbeddingService(Asset("arcface_r50.onnx"));
        var emb = svc.GetEmbedding(Asset("WIN_20260422_20_05_54_Pro.jpg"));
        Assert.Equal(512, emb.Length);
    }
}

/// <summary>
/// Pure-math tests — no models or images needed. Always run.
/// </summary>
public class EmbeddingMathTests
{
    [Fact]
    public void CosineSimilarity_IdenticalVectors_Returns1()
    {
        var v = new float[] { 1f, 2f, 3f, 4f };
        float sim = EmbeddingMath.CosineSimilarity(v, v);
        Assert.Equal(1f, sim, precision: 5);
    }

    [Fact]
    public void CosineSimilarity_OppositeVectors_ReturnsNeg1()
    {
        var a = new float[] { 1f, 0f, 0f };
        var b = new float[] { -1f, 0f, 0f };
        float sim = EmbeddingMath.CosineSimilarity(a, b);
        Assert.Equal(-1f, sim, precision: 5);
    }

    [Fact]
    public void CosineSimilarity_OrthogonalVectors_Returns0()
    {
        var a = new float[] { 1f, 0f, 0f };
        var b = new float[] { 0f, 1f, 0f };
        float sim = EmbeddingMath.CosineSimilarity(a, b);
        Assert.Equal(0f, sim, precision: 5);
    }

    [Fact]
    public void L2Normalize_ProducesUnitVector()
    {
        var v = new float[] { 3f, 4f };
        EmbeddingMath.L2Normalize(v);
        float mag = MathF.Sqrt(v[0] * v[0] + v[1] * v[1]);
        Assert.Equal(1f, mag, precision: 5);
    }
}
