namespace DoubleBuble.Web.Services;

/// <summary>Per-circuit file selection: paths checked for a future action
/// pass (FR-009). Lives in the Blazor circuit — dies on reconnect.</summary>
public sealed class SelectionState
{
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _paths.Count;
    public event Action? Changed;

    public bool Contains(string path) => _paths.Contains(path);

    public bool Toggle(string path)
    {
        bool added = _paths.Add(path);
        if (!added)
        {
            _paths.Remove(path);
        }
        Changed?.Invoke();
        return added;
    }

    public void Set(string path, bool selected)
    {
        bool changed = selected ? _paths.Add(path) : _paths.Remove(path);
        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Select all members except the first (per group sort — the "keep" candidate).</summary>
    public int SelectAllButFirst(IReadOnlyList<string> orderedPaths)
    {
        int added = 0;
        foreach (string path in orderedPaths.Skip(1))
        {
            if (_paths.Add(path))
            {
                added++;
            }
        }
        if (added > 0)
        {
            Changed?.Invoke();
        }
        return added;
    }

    public IReadOnlyList<string> Snapshot() => _paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

    public void Clear()
    {
        if (_paths.Count > 0)
        {
            _paths.Clear();
            Changed?.Invoke();
        }
    }
}
