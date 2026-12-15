namespace CineFind.Core.Search;

/// Pure vector math for TasteMatch. No I/O, so it is unit-testable on the laptop.
public static class TasteVector
{
    /// Mean of the L2-normalised seed vectors, re-normalised to unit length.
    /// Normalising first stops a seed with a larger norm from dominating the mean.
    /// Returns null when there is nothing to average or the seeds cancel out.
    public static float[]? Centroid(IReadOnlyList<float[]> seeds)
    {
        if (seeds.Count == 0) return null;

        var sum = new double[seeds[0].Length];
        foreach (var s in seeds)
        {
            var n = Norm(s);
            if (n == 0) continue;
            for (int i = 0; i < sum.Length; i++) sum[i] += s[i] / n;
        }

        var norm = Math.Sqrt(sum.Sum(x => x * x));
        if (norm < 1e-6) return null;

        var result = new float[sum.Length];
        for (int i = 0; i < sum.Length; i++) result[i] = (float)(sum[i] / norm);
        return result;
    }

    public static double Cosine(float[] a, float[] b)
    {
        double dot = 0;
        for (int i = 0; i < a.Length; i++) dot += a[i] * b[i];
        var d = Norm(a) * Norm(b);
        return d == 0 ? 0 : dot / d;
    }

    private static double Norm(float[] v)
    {
        double s = 0;
        foreach (var x in v) s += x * x;
        return Math.Sqrt(s);
    }
}
