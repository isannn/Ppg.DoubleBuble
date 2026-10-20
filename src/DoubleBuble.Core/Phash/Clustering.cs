namespace DoubleBuble.Core.Phash;

/// <summary>
/// Union-find over item indices: pairs within threshold merge
/// transitively; tracks the max edge distance per component.
/// </summary>
public sealed class Clustering
{
    private readonly int[] _parent;
    private readonly int[] _maxDist;

    public Clustering(int count)
    {
        _parent = new int[count];
        _maxDist = new int[count];
        for (int i = 0; i < count; i++)
        {
            _parent[i] = i;
        }
    }

    /// <summary>Merge the components of a and b, recording edge distance.</summary>
    public void Union(int a, int b, int distance)
    {
        int ra = Find(a);
        int rb = Find(b);
        if (ra == rb)
        {
            _maxDist[ra] = Math.Max(_maxDist[ra], distance);
            return;
        }
        _parent[rb] = ra;
        _maxDist[ra] = Math.Max(Math.Max(_maxDist[ra], _maxDist[rb]), distance);
    }

    public int Find(int i)
    {
        while (_parent[i] != i)
        {
            _parent[i] = _parent[_parent[i]];
            i = _parent[i];
        }
        return i;
    }

    /// <summary>Max recorded edge distance inside i's component.</summary>
    public int MaxDistance(int i)
    {
        return _maxDist[Find(i)];
    }

    /// <summary>Item indices grouped by component root (all components incl. singletons).</summary>
    public IEnumerable<IGrouping<int, int>> Components(int count)
    {
        return Enumerable.Range(0, count).GroupBy(Find);
    }
}
