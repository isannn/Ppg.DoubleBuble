using System.Globalization;
using System.Numerics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace DoubleBuble.Core.Phash;

/// <summary>
/// 64-bit perceptual hash (DCT variant): decode → 32×32 grayscale →
/// 2D DCT → top-left 8×8 low frequencies → 1 bit per coefficient vs
/// median. Robust to resize and recompression.
/// </summary>
public static class PHashService
{
    public const int SampleSize = 32;
    public const int LowFreq = 8;

    // cos((2x+1) * u * pi / 64) for u < 8, x < 32 — precomputed once.
    private static readonly float[,] CosTable = BuildCosTable();

    /// <summary>Hamming distance between two 64-bit hashes.</summary>
    public static int Hamming(long a, long b)
    {
        return BitOperations.PopCount(unchecked((ulong)(a ^ b)));
    }

    /// <summary>
    /// Decode + hash + EXIF in one pass. Returns Hash = null on
    /// decode failure (corrupt/unsupported file) — caller logs it.
    /// </summary>
    public static PhashResult Compute(string path)
    {
        try
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(path);
            DateTimeOffset? exifDate = ReadExifDate(image);
            string? camera = ReadExifCamera(image);
            using Image<Rgba32> small = PrepareSample(image);
            return new PhashResult(DctHash(small), exifDate, camera);
        }
        catch (Exception)
        {
            return new PhashResult(null, null, null);
        }
    }

    private static Image<Rgba32> PrepareSample(Image<Rgba32> image)
    {
        // Animated formats: hash the first frame only.
        Image<Rgba32> source = image.Frames.Count > 1
            ? image.Frames.CloneFrame(0)
            : image.Clone();
        source.Mutate(ctx => ctx.Resize(SampleSize, SampleSize).Grayscale());
        return source;
    }

    private static long DctHash(Image<Rgba32> gray)
    {
        double[] coeffs = new double[LowFreq * LowFreq];
        for (int u = 0; u < LowFreq; u++)
        {
            for (int v = 0; v < LowFreq; v++)
            {
                double sum = 0;
                for (int x = 0; x < SampleSize; x++)
                {
                    double cx = CosTable[u, x];
                    for (int y = 0; y < SampleSize; y++)
                    {
                        sum += gray[x, y].R * cx * CosTable[v, y];
                    }
                }
                coeffs[u * LowFreq + v] = sum;
            }
        }

        // Median of the 63 non-DC coefficients (DC skews the scale).
        double[] sorted = coeffs.Skip(1).OrderBy(c => c).ToArray();
        double median = sorted[sorted.Length / 2];

        long hash = 0;
        for (int i = 0; i < coeffs.Length; i++)
        {
            hash = (hash << 1) | (coeffs[i] > median ? 1L : 0L);
        }
        return hash;
    }

    private static DateTimeOffset? ReadExifDate(Image<Rgba32> image)
    {
        if (image.Metadata.ExifProfile?.TryGetValue(ExifTag.DateTimeOriginal, out IExifValue<string>? tag) == true
            && DateTime.TryParseExact(tag.Value, "yyyy:MM:dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            return new DateTimeOffset(parsed, TimeZoneInfo.Local.GetUtcOffset(parsed));
        }
        return null;
    }

    private static string? ReadExifCamera(Image<Rgba32> image)
    {
        return image.Metadata.ExifProfile?.TryGetValue(ExifTag.Model, out IExifValue<string>? tag) == true
            ? tag.Value?.Trim()
            : null;
    }

    private static float[,] BuildCosTable()
    {
        var table = new float[LowFreq, SampleSize];
        for (int u = 0; u < LowFreq; u++)
        {
            for (int x = 0; x < SampleSize; x++)
            {
                table[u, x] = (float)Math.Cos((2 * x + 1) * u * Math.PI / (2.0 * SampleSize));
            }
        }
        return table;
    }
}
