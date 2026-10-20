namespace DoubleBuble.Core.Keep;

/// <summary>Deterministic keeper scoring — pure, zero I/O.
/// Lexicographic over configured criteria in priority order; the winner
/// of each criterion collects a reason string for UI transparency.
/// First member of the returned list is the keeper.</summary>
public static class KeeperService
{
    public const int MaxReasons = 3;

    /// <summary>Rank members best-first; null/empty rules = keep incoming order.</summary>
    public static IReadOnlyList<KeeperScored<T>> Rank<T>(
        IReadOnlyList<T> members, Func<T, KeeperInput> map, KeeperRules? rules)
    {
        if (members.Count == 0)
        {
            return [];
        }
        if (rules is null || rules.IsEmpty)
        {
            return members.Select((m, i) => new KeeperScored<T>(m, i == 0,
                Array.Empty<string>())).ToList();
        }

        var inputs = members.Select(map).ToList();
        var order = Enumerable.Range(0, members.Count).ToList();
        order.Sort((a, b) => Compare(inputs[a], inputs[b], rules));

        var reasons = new List<string>[members.Count];
        for (int i = 0; i < reasons.Length; i++)
        {
            reasons[i] = [];
        }
        int keeper = order[0];
        foreach (int other in order.Skip(1))
        {
            CollectReasons(inputs[keeper], inputs[other], rules, reasons[keeper]);
        }

        return order.Select((idx, i) => new KeeperScored<T>(
            members[idx], i == 0,
            reasons[idx].Distinct().Take(MaxReasons).ToList())).ToList();
    }

    /// <summary>Re-rank a legacy-ordered member list when rules are active;
    /// collects keeper reasons into the shared report-level map.</summary>
    public static List<T> Apply<T>(List<T> legacyOrdered, Func<T, KeeperInput> map,
        KeeperRules? rules, Dictionary<string, List<string>>? reasons)
    {
        if (rules is null || rules.IsEmpty || legacyOrdered.Count < 2)
        {
            return legacyOrdered;
        }
        IReadOnlyList<KeeperScored<T>> ranked = Rank(legacyOrdered, map, rules);
        foreach (KeeperScored<T> scored in ranked.Where(r => r.Reasons.Count > 0))
        {
            if (reasons is not null)
            {
                reasons[map(scored.Member).Path] = scored.Reasons.ToList();
            }
        }
        return ranked.Select(r => r.Member).ToList();
    }

    /// <summary>Lexicographic compare over the configured criteria.</summary>
    private static int Compare(KeeperInput a, KeeperInput b, KeeperRules rules)
    {
        int c;
        if ((c = RootRank(a, rules) - RootRank(b, rules)) != 0)
        {
            return c;
        }
        if ((c = ExtRank(a, rules) - ExtRank(b, rules)) != 0)
        {
            return c;
        }
        if (rules.Prefer is string prefer && (c = DateCompare(a, b, prefer)) != 0)
        {
            return c;
        }
        if (rules.PreferResolution is string res && (c = PixelsCompare(a, b, res)) != 0)
        {
            return c;
        }
        if (rules.PreferSize is string size && (c = SizeCompare(a, b, size)) != 0)
        {
            return c;
        }
        return string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
    }

    private static void CollectReasons(KeeperInput keeper, KeeperInput loser,
        KeeperRules rules, List<string> into)
    {
        if (RootRank(keeper, rules) < RootRank(loser, rules))
        {
            into.Add("preferred root");
        }
        if (ExtRank(keeper, rules) < ExtRank(loser, rules))
        {
            into.Add("preferred ext");
        }
        if (rules.Prefer is string prefer && DateCompare(keeper, loser, prefer) != 0)
        {
            into.Add(prefer == "newest" ? "newer" : "older");
        }
        if (rules.PreferResolution is string res && PixelsCompare(keeper, loser, res) != 0)
        {
            into.Add(res == "highest" ? "higher resolution" : "lower resolution");
        }
        if (rules.PreferSize is string size && SizeCompare(keeper, loser, size) != 0)
        {
            into.Add(size == "largest" ? "larger" : "smaller");
        }
    }

    /// <summary>Earlier preferRoots prefix = lower rank; not-listed = after all.</summary>
    private static int RootRank(KeeperInput m, KeeperRules rules)
    {
        for (int i = 0; i < rules.PreferRoots.Count; i++)
        {
            if (m.Path.StartsWith(rules.PreferRoots[i], StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return rules.PreferRoots.Count;
    }

    private static int ExtRank(KeeperInput m, KeeperRules rules)
    {
        if (rules.PreferExts.Count == 0)
        {
            return 0;
        }
        int idx = rules.PreferExts.ToList().FindIndex(ext =>
            string.Equals(ext, m.Ext, StringComparison.OrdinalIgnoreCase));
        return idx < 0 ? rules.PreferExts.Count : idx;
    }

    private static int DateCompare(KeeperInput a, KeeperInput b, string prefer)
    {
        int c = a.DateTicks.CompareTo(b.DateTicks);
        return prefer == "newest" ? -c : c;
    }

    private static int PixelsCompare(KeeperInput a, KeeperInput b, string prefer)
    {
        if (a.Pixels is null || b.Pixels is null)
        {
            return 0;
        }
        int c = a.Pixels.Value.CompareTo(b.Pixels.Value);
        return prefer == "highest" ? -c : c;
    }

    private static int SizeCompare(KeeperInput a, KeeperInput b, string prefer)
    {
        int c = a.SizeBytes.CompareTo(b.SizeBytes);
        return prefer == "largest" ? -c : c;
    }
}
