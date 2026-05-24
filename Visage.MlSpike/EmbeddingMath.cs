namespace Visage.MlSpike;

public static class EmbeddingMath
{
    /// <summary>
    /// Cosine similarity between two float vectors. Returns value in [-1, 1].
    /// </summary>
    public static float CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length != b.Length)
            throw new ArgumentException("Vectors must be the same length.");

        float dot = 0f, magA = 0f, magB = 0f;
        for (int i = 0; i < a.Length; i++)
        {
            dot  += a[i] * b[i];
            magA += a[i] * a[i];
            magB += b[i] * b[i];
        }

        float denom = MathF.Sqrt(magA) * MathF.Sqrt(magB);
        return denom < 1e-10f ? 0f : dot / denom;
    }

    /// <summary>
    /// L2-normalises a vector in place. Useful before cosine similarity.
    /// </summary>
    public static void L2Normalize(float[] v)
    {
        float mag = MathF.Sqrt(v.Sum(x => x * x));
        if (mag < 1e-10f) return;
        for (int i = 0; i < v.Length; i++)
            v[i] /= mag;
    }
}
