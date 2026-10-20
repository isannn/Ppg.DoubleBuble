using System.Diagnostics;
using System.Text.Json;
using DoubleBuble.Core.Phash;

namespace DoubleBuble.Core.Video;

/// <summary>
/// Video fingerprint via ffprobe + ffmpeg: container metadata and
/// 4 frame pHashes at 10/40/70/90 % of the timeline.
/// </summary>
public static class VideoProbe
{
    /// <summary>Timeline slots (fractions of duration) for frame sampling.</summary>
    public static readonly double[] Slots = [0.10, 0.40, 0.70, 0.90];

    /// <summary>Verify both tools are reachable; throws ToolMissingException.</summary>
    public static async Task CheckToolsAsync(string ffprobePath, string ffmpegPath, CancellationToken ct = default)
    {
        await CheckToolAsync(ffprobePath, ct);
        await CheckToolAsync(ffmpegPath, ct);
    }

    private static async Task CheckToolAsync(string tool, CancellationToken ct)
    {
        try
        {
            using Process process = StartTool(tool, "-version");
            await process.WaitForExitAsync(ct);
        }
        catch (Exception)
        {
            throw new ToolMissingException(tool);
        }
    }

    /// <summary>Full fingerprint; null on unprobing/undecodable input.</summary>
    public static async Task<VideoPrint?> ProbeAsync(string path, string ffprobePath, string ffmpegPath,
        CancellationToken ct = default)
    {
        ProbeMeta? meta = await ProbeMetaAsync(path, ffprobePath, ct);
        if (meta is null)
        {
            return null;
        }

        long[]? hashes = await ExtractFrameHashesAsync(path, ffmpegPath, meta, ct);
        if (hashes is null)
        {
            return null;
        }

        return new VideoPrint(path, meta.DurationSeconds, meta.Width, meta.Height, meta.Codec, hashes);
    }

    // ---------- ffprobe ----------

    internal sealed record ProbeMeta(
        double DurationSeconds, int Width, int Height, string? Codec, long? FrameCount);

    internal static async Task<ProbeMeta?> ProbeMetaAsync(string path, string ffprobePath, CancellationToken ct)
    {
        try
        {
            using Process process = StartTool(ffprobePath,
                $"-v quiet -print_format json -show_format -show_streams \"{path}\"");
            string json = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return ParseProbeJson(json);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Parse ffprobe json — unit-testable without subprocess.</summary>
    internal static ProbeMeta? ParseProbeJson(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("format", out JsonElement format)
                || !format.TryGetProperty("duration", out JsonElement durationProp)
                || !double.TryParse(durationProp.GetString(),
                    System.Globalization.CultureInfo.InvariantCulture, out double duration))
            {
                return null;
            }

            JsonElement? videoStream = root.GetProperty("streams").EnumerateArray()
                .FirstOrDefault(stream =>
                    stream.TryGetProperty("codec_type", out JsonElement type)
                    && type.GetString() == "video");

            if (videoStream is null)
            {
                return null;
            }

            int width = videoStream.Value.TryGetProperty("width", out JsonElement w) ? w.GetInt32() : 0;
            int height = videoStream.Value.TryGetProperty("height", out JsonElement h) ? h.GetInt32() : 0;
            string? codec = videoStream.Value.TryGetProperty("codec_name", out JsonElement c)
                ? c.GetString()
                : null;
            long? frames = videoStream.Value.TryGetProperty("nb_frames", out JsonElement n)
                && long.TryParse(n.GetString(), out long count) && count > 0
                    ? count
                    : null;
            return new ProbeMeta(duration, width, height, codec, frames);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---------- ffmpeg frames ----------

    private static async Task<long[]?> ExtractFrameHashesAsync(string path, string ffmpegPath,
        ProbeMeta meta, CancellationToken ct)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"doublebuble-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string[] frameFiles = meta.FrameCount is long total
                ? await ExtractViaSelectAsync(path, ffmpegPath, tempDir, total, ct)
                : await ExtractViaSeekAsync(path, ffmpegPath, tempDir, meta.DurationSeconds, ct);

            if (frameFiles.Length != Slots.Length)
            {
                return null;
            }

            long[] hashes = new long[Slots.Length];
            for (int i = 0; i < frameFiles.Length; i++)
            {
                PhashResult result = PHashService.Compute(frameFiles[i]);
                if (result.Hash is not long hash)
                {
                    return null;
                }
                hashes[i] = hash;
            }
            return hashes;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* best effort */ }
        }
    }

    /// <summary>One ffmpeg call: select-filter picks exact slot frames.</summary>
    private static async Task<string[]> ExtractViaSelectAsync(string path, string ffmpegPath,
        string tempDir, long totalFrames, CancellationToken ct)
    {
        long[] indices = Slots
            .Select(slot => Math.Clamp((long)(slot * totalFrames), 0, totalFrames - 1))
            .ToArray();
        string filter = string.Join("+", indices.Select(i => $"eq(n\\,{i})"));
        string args = $"-i \"{path}\" -vf \"select='{filter}'\" -vsync vfr -frames:v {Slots.Length}"
            + $" \"{Path.Combine(tempDir, "v_%d.png")}\" -y";
        await RunToolAsync(ffmpegPath, args, ct);
        return Directory.GetFiles(tempDir, "v_*.png").OrderBy(f => f, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Fallback: one -ss seek per slot when frame count is unknown.</summary>
    private static async Task<string[]> ExtractViaSeekAsync(string path, string ffmpegPath,
        string tempDir, double durationSeconds, CancellationToken ct)
    {
        for (int i = 0; i < Slots.Length; i++)
        {
            double at = Math.Clamp(Slots[i] * durationSeconds, 0, Math.Max(0, durationSeconds - 0.05));
            string args = $"-ss {at:F3} -i \"{path}\" -frames:v 1"
                + $" \"{Path.Combine(tempDir, $"v_{i + 1}.png")}\" -y";
            await RunToolAsync(ffmpegPath, args, ct);
        }
        return Directory.GetFiles(tempDir, "v_*.png").OrderBy(f => f, StringComparer.Ordinal).ToArray();
    }

    // ---------- process plumbing ----------

    private static Process StartTool(string tool, string args)
    {
        return Process.Start(new ProcessStartInfo
        {
            FileName = tool,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
    }

    private static async Task<int> RunToolAsync(string tool, string args, CancellationToken ct)
    {
        using Process process = StartTool(tool, args);
        await process.StandardError.ReadToEndAsync(ct); // drain — ffmpeg logs on stderr
        await process.WaitForExitAsync(ct);
        return process.ExitCode;
    }
}
