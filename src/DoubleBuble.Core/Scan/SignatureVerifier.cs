using System.Text;

namespace DoubleBuble.Core.Scan;

/// <summary>
/// Verifies a file by magic bytes: does the content match the extension.
/// Returns null for types without a reliable signature (raw, generic zip containers, etc.).
/// </summary>
public static class SignatureVerifier
{
    private const int HeadSize = 512;

    // ext → check against the file header
    private static readonly Dictionary<string, Func<byte[], bool>> Checks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pdf"] = h => StartsWith(h, "%PDF-"),
        ["png"] = h => StartsWith(h, [0x89, 0x50, 0x4E, 0x47]),
        ["jpg"] = IsJpeg, ["jpeg"] = IsJpeg,
        ["gif"] = h => StartsWith(h, "GIF8"),
        ["webp"] = h => StartsWith(h, "RIFF") && At(h, 8, "WEBP"),
        ["tiff"] = IsTiff, ["tif"] = IsTiff,
        ["bmp"] = h => StartsWith(h, "BM"),
        ["heic"] = IsHeic, ["heif"] = IsHeic,
        ["mp4"] = IsFtyp, ["m4v"] = IsFtyp, ["mov"] = IsFtyp, ["3gp"] = IsFtyp,
        ["mkv"] = IsEbml, ["webm"] = IsEbml,
        ["avi"] = h => StartsWith(h, "RIFF") && At(h, 8, "AVI "),
        ["wmv"] = h => StartsWith(h, [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11]),
        ["flv"] = h => StartsWith(h, "FLV"),
        ["mpg"] = IsMpeg, ["mpeg"] = IsMpeg,
        ["ts"] = h => h.Length > 0 && h[0] == 0x47,
        ["djvu"] = IsDjvu, ["djv"] = IsDjvu,
        ["epub"] = IsEpub,
        ["cbr"] = h => StartsWith(h, "Rar!"),
        ["cbz"] = h => StartsWith(h, "PK\x03\x04"),
        ["fb2"] = IsFb2,
        ["mobi"] = IsMobi, ["azw"] = IsMobi, ["azw3"] = IsMobi,
        ["cr2"] = h => StartsWith(h, [0x49, 0x49, 0x2A, 0x00]) && At(h, 8, "CR\x02"),
    };

    /// <summary>null — no signature defined (check skipped); true/false — matches/mismatch.</summary>
    public static bool? Verify(string path, string ext)
    {
        if (!Checks.TryGetValue(ext.TrimStart('.'), out var check))
            return null;
        var head = ReadHead(path, HeadSize);
        return check(head);
    }

    private static byte[] ReadHead(string path, int n)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buf = new byte[Math.Min(n, fs.Length)];
        fs.ReadExactly(buf);
        return buf;
    }

    private static bool StartsWith(byte[] h, string s) =>
        h.Length >= s.Length && Encoding.ASCII.GetString(h, 0, s.Length) == s;

    private static bool StartsWith(byte[] h, byte[] sig) =>
        h.Length >= sig.Length && h.AsSpan(0, sig.Length).SequenceEqual(sig);

    private static bool At(byte[] h, int off, string s) =>
        h.Length >= off + s.Length && Encoding.ASCII.GetString(h, off, s.Length) == s;

    private static bool IsJpeg(byte[] h) => h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF;

    private static bool IsTiff(byte[] h) =>
        h.Length >= 4 && ((h[0] == 0x49 && h[1] == 0x49 && h[2] == 0x2A) || (h[0] == 0x4D && h[1] == 0x4D && h[2] == 0x00 && h[3] == 0x2A));

    private static bool IsFtyp(byte[] h) => At(h, 4, "ftyp");

    private static bool IsHeic(byte[] h)
    {
        if (!IsFtyp(h)) return false;
        var brand = h.Length >= 12 ? Encoding.ASCII.GetString(h, 8, 4) : "";
        return brand.StartsWith("heic") || brand.StartsWith("heix") || brand.StartsWith("mif1") || brand.StartsWith("msf1") || brand.StartsWith("hevc");
    }

    private static bool IsEbml(byte[] h) => StartsWith(h, [0x1A, 0x45, 0xDF, 0xA3]);

    private static bool IsMpeg(byte[] h) =>
        h.Length >= 3 && h[0] == 0x00 && h[1] == 0x00 && h[2] == 0x01;

    private static bool IsDjvu(byte[] h) =>
        StartsWith(h, "AT&TFORM") && (At(h, 12, "DJVU") || At(h, 12, "DJVM") || At(h, 12, "DJVI") || At(h, 12, "THUM"));

    /// <summary>epub = zip whose first entry "mimetype" contains application/epub+zip.</summary>
    private static bool IsEpub(byte[] h)
    {
        if (!StartsWith(h, "PK\x03\x04") || h.Length < 30) return false;
        int nameLen = h[26] | h[27] << 8, extraLen = h[28] | h[29] << 8;
        if (nameLen != 8 || !At(h, 30, "mimetype")) return false;
        int off = 30 + nameLen + extraLen;
        return At(h, off, "application/epub+zip");
    }

    private static bool IsFb2(byte[] h)
    {
        var s = Encoding.UTF8.GetString(h).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return s.StartsWith("<?xml") || s.StartsWith("<FictionBook");
    }

    private static bool IsMobi(byte[] h) => At(h, 60, "BOOKMOBI");
}
