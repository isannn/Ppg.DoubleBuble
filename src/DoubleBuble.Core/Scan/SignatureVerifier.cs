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
        ["pdf"] = head => StartsWithAscii(head, "%PDF-"),
        ["png"] = head => StartsWith(head, [0x89, 0x50, 0x4E, 0x47]),
        ["jpg"] = IsJpeg,
        ["jpeg"] = IsJpeg,
        ["gif"] = head => StartsWithAscii(head, "GIF8"),
        ["webp"] = head => StartsWithAscii(head, "RIFF") && AtAscii(head, 8, "WEBP"),
        ["tiff"] = IsTiff,
        ["tif"] = IsTiff,
        ["bmp"] = head => StartsWithAscii(head, "BM"),
        ["heic"] = IsHeic,
        ["heif"] = IsHeic,
        ["mp4"] = IsFtyp,
        ["m4v"] = IsFtyp,
        ["mov"] = IsFtyp,
        ["3gp"] = IsFtyp,
        ["mkv"] = IsEbml,
        ["webm"] = IsEbml,
        ["avi"] = head => StartsWithAscii(head, "RIFF") && AtAscii(head, 8, "AVI "),
        ["wmv"] = head => StartsWith(head, [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11]),
        ["flv"] = head => StartsWithAscii(head, "FLV"),
        ["mpg"] = IsMpeg,
        ["mpeg"] = IsMpeg,
        ["ts"] = head => head.Length > 0 && head[0] == 0x47,
        ["djvu"] = IsDjvu,
        ["djv"] = IsDjvu,
        ["epub"] = IsEpub,
        ["cbr"] = head => StartsWithAscii(head, "Rar!"),
        ["cbz"] = head => StartsWithAscii(head, "PK\x03\x04"),
        ["fb2"] = IsFb2,
        ["mobi"] = IsMobi,
        ["azw"] = IsMobi,
        ["azw3"] = IsMobi,
        ["cr2"] = head => StartsWith(head, [0x49, 0x49, 0x2A, 0x00]) && AtAscii(head, 8, "CR\x02"),
    };

    /// <summary>null — no signature defined (check skipped); true/false — matches/mismatch.</summary>
    public static bool? Verify(string path, string ext)
    {
        if (!Checks.TryGetValue(ext.TrimStart('.'), out Func<byte[], bool>? check))
        {
            return null;
        }

        byte[] head = ReadHead(path, HeadSize);
        return check(head);
    }

    private static byte[] ReadHead(string path, int count)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buf = new byte[Math.Min(count, fs.Length)];
        fs.ReadExactly(buf);
        return buf;
    }

    private static bool StartsWithAscii(byte[] head, string text) =>
        head.Length >= text.Length && Encoding.ASCII.GetString(head, 0, text.Length) == text;

    private static bool StartsWith(byte[] head, byte[] signature) =>
        head.Length >= signature.Length && head.AsSpan(0, signature.Length).SequenceEqual(signature);

    private static bool AtAscii(byte[] head, int offset, string text) =>
        head.Length >= offset + text.Length && Encoding.ASCII.GetString(head, offset, text.Length) == text;

    private static bool IsJpeg(byte[] head) =>
        head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF;

    private static bool IsTiff(byte[] head) =>
        head.Length >= 4
        && ((head[0] == 0x49 && head[1] == 0x49 && head[2] == 0x2A)
            || (head[0] == 0x4D && head[1] == 0x4D && head[2] == 0x00 && head[3] == 0x2A));

    private static bool IsFtyp(byte[] head) => AtAscii(head, 4, "ftyp");

    private static bool IsHeic(byte[] head)
    {
        if (!IsFtyp(head))
        {
            return false;
        }

        string brand = head.Length >= 12 ? Encoding.ASCII.GetString(head, 8, 4) : string.Empty;
        return brand.StartsWith("heic") || brand.StartsWith("heix") || brand.StartsWith("mif1")
            || brand.StartsWith("msf1") || brand.StartsWith("hevc");
    }

    private static bool IsEbml(byte[] head) => StartsWith(head, [0x1A, 0x45, 0xDF, 0xA3]);

    private static bool IsMpeg(byte[] head) =>
        head.Length >= 3 && head[0] == 0x00 && head[1] == 0x00 && head[2] == 0x01;

    private static bool IsDjvu(byte[] head) =>
        StartsWithAscii(head, "AT&TFORM")
        && (AtAscii(head, 12, "DJVU") || AtAscii(head, 12, "DJVM") || AtAscii(head, 12, "DJVI") || AtAscii(head, 12, "THUM"));

    /// <summary>epub = zip whose first entry "mimetype" contains application/epub+zip.</summary>
    private static bool IsEpub(byte[] head)
    {
        if (!StartsWithAscii(head, "PK\x03\x04") || head.Length < 30)
        {
            return false;
        }

        int nameLen = head[26] | head[27] << 8;
        int extraLen = head[28] | head[29] << 8;
        if (nameLen != 8 || !AtAscii(head, 30, "mimetype"))
        {
            return false;
        }

        int offset = 30 + nameLen + extraLen;
        return AtAscii(head, offset, "application/epub+zip");
    }

    private static bool IsFb2(byte[] head)
    {
        string text = Encoding.UTF8.GetString(head).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return text.StartsWith("<?xml") || text.StartsWith("<FictionBook");
    }

    private static bool IsMobi(byte[] head) => AtAscii(head, 60, "BOOKMOBI");
}
