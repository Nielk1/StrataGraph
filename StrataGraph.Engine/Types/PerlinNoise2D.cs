namespace StrataGraph.Engine.Types;

/// <summary>
/// Classic (gradient) 2D Perlin noise over a seeded permutation table, with fractal
/// Brownian-motion octave stacking. This is the generator behind the Perlin source node;
/// it is pure and UI-free so a test (or the CLI) can exercise it directly.
/// </summary>
/// <remarks>
/// The permutation table is seeded, so a given (seed, scale, octaves, persistence, lacunarity)
/// always yields the same field — reproducible terrain. Output is normalized to roughly [0,1]
/// (the raw sum of octaves is rescaled by its theoretical maximum amplitude) so callers get a
/// predictable height range without knowing the octave count.
/// </remarks>
public sealed class PerlinNoise2D
{
    private readonly int[] _permutation = new int[512];

    /// <param name="seed">Seeds the permutation table; the same seed yields the same noise.</param>
    public PerlinNoise2D(int seed)
    {
        // A deterministic shuffle (Fisher–Yates) driven by the seed, so the field is reproducible.
        var p = new int[256];
        for (int i = 0; i < 256; i++) p[i] = i;
        var random = new Random(seed);
        for (int i = 255; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (p[i], p[j]) = (p[j], p[i]);
        }
        // Duplicate so gradient lookups never need a modulo/wrap at runtime.
        for (int i = 0; i < 512; i++) _permutation[i] = p[i & 255];
    }

    /// <summary>
    /// Generates a <paramref name="width"/>×<paramref name="height"/> fractal Perlin field, values
    /// normalized to about [0,1]. <paramref name="scale"/> is the size (in cells) of one noise
    /// period — larger means broader features; <paramref name="octaves"/> controls detail,
    /// <paramref name="persistence"/> the per-octave amplitude falloff, and
    /// <paramref name="lacunarity"/> the per-octave frequency multiplier.
    /// </summary>
    public float[,] Generate(int width, int height, float scale, int octaves, float persistence, float lacunarity)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (octaves <= 0) throw new ArgumentOutOfRangeException(nameof(octaves));
        if (scale <= 0f) throw new ArgumentOutOfRangeException(nameof(scale));
        if (persistence <= 0f) throw new ArgumentOutOfRangeException(nameof(persistence));
        if (lacunarity <= 0f) throw new ArgumentOutOfRangeException(nameof(lacunarity));

        var result = new float[height, width];

        // Classic fractal Brownian motion: one noise sample per output cell, accumulated over the
        // octaves. Per octave the frequency grows (× lacunarity) and the amplitude shrinks
        // (× persistence). The normalizer is the sum of the octave amplitudes, so the raw sum is
        // divided back down to roughly [-1,1] regardless of the octave count, then mapped to [0,1].
        double normalizer = 0.0;
        for (int o = 0; o < octaves; o++)
        {
            normalizer += Math.Pow(persistence, o);
        }
        if (normalizer <= 0.0) normalizer = 1.0;

        double baseFreq = 1.0 / scale;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double sum = 0.0;
                double amp = 1.0;
                double freq = baseFreq;
                for (int o = 0; o < octaves; o++)
                {
                    sum += amp * Noise(x * freq, y * freq);
                    amp *= persistence;
                    freq *= lacunarity;
                }
                // Noise() returns roughly [-1,1]; map to [0,1] and clamp to enforce the contract.
                float value = (float)((sum / normalizer) * 0.5 + 0.5);
                result[y, x] = value < 0f ? 0f : (value > 1f ? 1f : value);
            }
        }
        return result;
    }

    // The eight unit gradient vectors of 2D Perlin noise, selected by hashing the lattice cell.
    private static readonly (double dx, double dy)[] Gradients =
    {
        (1, 0), (-1, 0), (0, 1), (0, -1),
        (1, 1), (-1, 1), (1, -1), (-1, -1),
    };

    /// <summary>One sample of 2D Perlin noise at <c>(x, y)</c>, in roughly [-1,1].</summary>
    private double Noise(double x, double y)
    {
        int x0 = Floor(x), y0 = Floor(y);
        double dx = x - x0, dy = y - y0;
        // Quintic fade (Perlin's improved 6t^5-15t^4+10t^3) for smoother second derivatives.
        double ux = Fade(dx), uy = Fade(dy);

        double v00 = Grad(_permutation[_permutation[x0 & 255] + (y0 & 255)], dx, dy);
        double v10 = Grad(_permutation[_permutation[(x0 + 1) & 255] + (y0 & 255)], dx - 1, dy);
        double v01 = Grad(_permutation[_permutation[x0 & 255] + ((y0 + 1) & 255)], dx, dy - 1);
        double v11 = Grad(_permutation[_permutation[(x0 + 1) & 255] + ((y0 + 1) & 255)], dx - 1, dy - 1);

        double lx0 = Lerp(v00, v10, ux);
        double lx1 = Lerp(v01, v11, ux);
        return Lerp(lx0, lx1, uy);
    }

    private static int Floor(double value) => value >= 0 ? (int)value : (int)value - 1;
    private static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);
    private static double Lerp(double a, double b, double t) => a + t * (b - a);

    private static double Grad(int hash, double x, double y)
    {
        var (dx, dy) = Gradients[hash & 7];
        return dx * x + dy * y;
    }
}