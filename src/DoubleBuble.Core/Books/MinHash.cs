namespace DoubleBuble.Core.Books;

/// <summary>128×64-bit MinHash signature over word 5-shingles.
/// Estimated Jaccard = matching positions / SignatureLength.</summary>
public static class MinHash
{
    public const int SignatureLength = 128;
    public const int ShingleSize = 5;

    // odd multipliers for universal hashing h_i(x) = a_i*x + b_i
    private static readonly (long A, long B)[] HashParams = BuildParams();

    /// <summary>Signature of normalized text words; empty when too few words for one shingle.</summary>
    public static long[] Signature(IReadOnlyList<string> words)
    {
        if (words.Count < ShingleSize)
        {
            return [];
        }

        var sig = new long[SignatureLength];
        Array.Fill(sig, long.MaxValue);
        for (int i = 0; i + ShingleSize <= words.Count; i++)
        {
            ulong shingleHash = ShingleHash(words, i);
            for (int h = 0; h < SignatureLength; h++)
            {
                unchecked
                {
                    long v = (long)((ulong)HashParams[h].A * shingleHash + (ulong)HashParams[h].B);
                    if (v < sig[h])
                    {
                        sig[h] = v;
                    }
                }
            }
        }
        return sig;
    }

    /// <summary>Estimated Jaccard similarity in [0,1]; empty/unequal-length sigs → 0.</summary>
    public static double Jaccard(IReadOnlyList<long> a, IReadOnlyList<long> b)
    {
        if (a.Count == 0 || a.Count != b.Count)
        {
            return 0;
        }
        int matches = 0;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] == b[i])
            {
                matches++;
            }
        }
        return (double)matches / a.Count;
    }

    private static ulong ShingleHash(IReadOnlyList<string> words, int start)
    {
        // FNV-1a 64 over the shingle's UTF-16 chars
        unchecked
        {
            ulong hash = 14695981039346656037UL;
            for (int w = start; w < start + ShingleSize; w++)
            {
                foreach (char c in words[w])
                {
                    hash = (hash ^ c) * 1099511628211UL;
                }
                hash = (hash ^ 0x20) * 1099511628211UL;
            }
            return hash;
        }
    }

    private static (long A, long B)[] BuildParams()
    {
        var rng = new Random(0x5EED5EED);
        var p = new (long, long)[SignatureLength];
        for (int i = 0; i < p.Length; i++)
        {
            p[i] = (rng.NextInt64() | 1, rng.NextInt64());
        }
        return p;
    }
}
