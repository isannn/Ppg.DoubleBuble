using System.Collections.Concurrent;
using DoubleBuble.Core.Preview;

namespace DoubleBuble.Web.Services;

/// <summary>Bounded in-memory LRU for rendered preview bytes so ‹/›
/// switching inside a group is instant. Singleton — shared across circuits;
/// keyed by normalized path.</summary>
public sealed class PreviewCache
{
    public const int Capacity = 64;

    private readonly ConcurrentDictionary<string, PreviewResult> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _order = new();
    private readonly object _gate = new();

    public bool TryGet(string path, out PreviewResult result)
    {
        return _map.TryGetValue(path, out result!);
    }

    public void Put(string path, PreviewResult result)
    {
        lock (_gate)
        {
            if (_map.TryAdd(path, result))
            {
                _order.Enqueue(path);
            }
            while (_map.Count > Capacity && _order.TryDequeue(out string? old))
            {
                _map.TryRemove(old, out _);
            }
        }
    }
}
