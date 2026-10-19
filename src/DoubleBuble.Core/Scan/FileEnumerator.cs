using System.Text.RegularExpressions;
using DoubleBuble.Core.Config;

namespace DoubleBuble.Core.Scan;

/// <summary>Рекурсивный обход корней с исключениями; ошибки доступа — в выдачу как Err.</summary>
public sealed class FileEnumerator
{
    public sealed record Item(string? Path, string Root, string? Error);

    private readonly IReadOnlyList<Regex> _exclusions;

    public FileEnumerator(AppConfig cfg) =>
        _exclusions = cfg.Exclusions.Select(Wildcard).ToList();

    private static Regex Wildcard(string p) => new(
        "^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private bool Excluded(string pathOrName) =>
        _exclusions.Any(rx => rx.IsMatch(pathOrName) || rx.IsMatch(Path.GetFileName(pathOrName)));

    /// <summary>Ленивая выдача файлов и ошибок обхода (Item.Path null = ошибка на Error пути).</summary>
    public IEnumerable<Item> Enumerate(string root, CancellationToken ct = default)
    {
        var dirs = new Stack<string>();
        dirs.Push(root);
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint, // junction/symlink — не ходим, защита от петель
        };

        while (dirs.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = dirs.Pop();
            List<string> files; List<string> subdirs;
            string? enumError = null;
            try
            {
                files = Directory.EnumerateFiles(dir, "*", opts).ToList();
                subdirs = Directory.EnumerateDirectories(dir, "*", opts).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files = []; subdirs = [];
                enumError = $"{dir}: {ex.Message}";
            }
            if (enumError is not null)
            {
                yield return new Item(null, root, enumError);
                continue;
            }
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!Excluded(f)) yield return new Item(f, root, null);
            }
            foreach (var d in subdirs)
                if (!Excluded(d)) dirs.Push(d);
        }
    }
}
