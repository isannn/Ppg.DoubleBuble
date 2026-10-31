namespace DoubleBuble.Core.Actions;

public enum ActionKind { Quarantine, Hardlink, Undo, Delete }

public enum ItemStatus { Pending, Moved, Linked, Restored, Skipped, Failed, Refused, Deleted }

public enum OpStatus { Running, Done, Partial, Failed, Undone }

/// <summary>One planned/applied file action.</summary>
public sealed record ActionItem(
    string Source,
    string? Target,
    ItemStatus Status = ItemStatus.Pending,
    string? Error = null)
{
    public long? Id { get; init; }
}

/// <summary>Plan = what Apply would do; Apply = executed plan.</summary>
public sealed record ActionPlan(
    ActionKind Kind,
    IReadOnlyList<ActionItem> Items)
{
    public int OkCount => Items.Count(i => i.Status == ItemStatus.Pending);
    public int RefusedCount => Items.Count(i => i.Status == ItemStatus.Refused);
}

/// <summary>Journal row for `ops` and web /ops page.</summary>
public sealed record OpSummary(
    long Id, string Kind, string Status,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt,
    IReadOnlyList<ActionItem> Items);
