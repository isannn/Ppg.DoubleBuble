using System.Security.Cryptography;

namespace DoubleBuble.Core.Scan;

/// <summary>Streaming SHA-256 — the file is never loaded into memory whole.</summary>
public static class Hasher
{
    public static async Task<byte[]> Sha256Async(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await SHA256.HashDataAsync(fs, ct);
    }
}
