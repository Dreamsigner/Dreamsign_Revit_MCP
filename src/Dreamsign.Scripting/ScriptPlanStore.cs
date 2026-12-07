namespace Dreamsign.Scripting;

public readonly record struct ScriptPlanContext(string DocumentToken, long Revision, long ViewId);

public sealed record ScriptPlan(string Id, DateTimeOffset ExpiresUtc, ScriptChanges Changes);

/// <summary>Short-lived plans owned by the Revit thread of one bridge instance.</summary>
public sealed class ScriptPlanStore(TimeProvider? timeProvider = null)
{
    private const int Capacity = 8;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    public ScriptPlan Create(string sourceHash, ScriptPlanContext context, ScriptChanges changes)
    {
        var now = time.GetTimestamp();
        foreach (var (id, entry) in entries)
            if (Expired(entry, now))
                entries.Remove(id);
        if (entries.Count >= Capacity)
            entries.Remove(entries.MinBy(pair => pair.Value.Created).Key);

        var plan = new ScriptPlan(Guid.NewGuid().ToString("N"), time.GetUtcNow() + Lifetime, changes.Copy());
        entries.Add(plan.Id, new Entry(now, sourceHash, context, plan));
        return plan with
        {
            Changes = plan.Changes.Copy()
        };
    }

    public string? Consume(string id, string sourceHash, ScriptPlanContext context, out ScriptPlan? plan)
    {
        plan = null;
        if (!entries.TryGetValue(id, out var entry))
            return "PLAN_NOT_FOUND";
        if (Expired(entry, time.GetTimestamp()))
        {
            entries.Remove(id);
            return "PLAN_EXPIRED";
        }
        if (entry.Context != context)
            return "PLAN_STALE";
        if (!string.Equals(entry.SourceHash, sourceHash, StringComparison.Ordinal))
            return "SCRIPT_CHANGED";

        entries.Remove(id);
        plan = entry.Plan;
        return null;
    }

    private bool Expired(Entry entry, long now) => time.GetElapsedTime(entry.Created, now) >= Lifetime;

    private sealed record Entry(long Created, string SourceHash, ScriptPlanContext Context, ScriptPlan Plan);
}
