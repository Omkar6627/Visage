using Visage.MlSpike;

namespace Visage.Api.Services;

/// <summary>
/// Minimal placeholder clusterer — groups embeddings by cosine similarity using a
/// simple greedy "nearest existing centroid, else new cluster" pass.
///
/// Spec Section 16 leaves the final HDBSCAN choice open (Accord.NET vs ~300-line C# port).
/// This is enough to wire Phase 2 end-to-end; swap in real HDBSCAN in a later phase.
/// </summary>
public class ClusteringService
{
    /// <summary>
    /// Minimum cosine similarity to an existing cluster centroid before we merge into it.
    /// Real CLIP embeddings of photos from the same scene score ~0.73–0.94; 0.72 groups
    /// them reliably without merging genuinely different scenes (which score ~0.50–0.70).
    /// </summary>
    public const float DefaultThreshold = 0.72f;

    public IReadOnlyList<int> AssignClusters(
        IReadOnlyList<float[]> embeddings,
        float threshold = DefaultThreshold)
    {
        var assignments = new int[embeddings.Count];
        var centroids   = new List<float[]>();

        for (int i = 0; i < embeddings.Count; i++)
        {
            int best = -1;
            float bestSim = threshold;

            for (int c = 0; c < centroids.Count; c++)
            {
                float sim = EmbeddingMath.CosineSimilarity(embeddings[i], centroids[c]);
                if (sim > bestSim)
                {
                    bestSim = sim;
                    best    = c;
                }
            }

            if (best >= 0)
            {
                assignments[i] = best;
                // Do a running-average centroid update
                UpdateCentroid(centroids[best], embeddings[i]);
            }
            else
            {
                assignments[i] = centroids.Count;
                centroids.Add((float[])embeddings[i].Clone());
            }
        }

        return assignments;
    }

    private static void UpdateCentroid(float[] centroid, float[] sample)
    {
        for (int i = 0; i < centroid.Length; i++)
            centroid[i] = (centroid[i] + sample[i]) * 0.5f;
        // Re-normalise so the centroid stays on the unit hypersphere.
        // Without this, the magnitude drifts and cosine similarity calculations
        // become increasingly inaccurate as more photos join the cluster.
        EmbeddingMath.L2Normalize(centroid);
    }
}
