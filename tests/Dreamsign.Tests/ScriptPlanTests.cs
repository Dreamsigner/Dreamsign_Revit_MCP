using Dreamsign.Scripting;
using Xunit;

namespace Dreamsign.Tests;

public class ScriptPlanTests
{
    private static readonly ScriptPlanContext Target = new("document-token", 3, 41);

    [Fact]
    public void ApplyRequiresTheOriginalScriptAndContextAndConsumesThePlan()
    {
        var store = new ScriptPlanStore();
        var changes = new ScriptChanges();
        changes.Record([], [45], []);
        var preview = store.Create("original", Target, changes);

        Assert.Equal("SCRIPT_CHANGED", store.Consume(preview.Id, "edited", Target, out _));
        Assert.Equal("PLAN_STALE", store.Consume(preview.Id, "original", Target with
        {
            DocumentToken = "another"
        }, out _));
        Assert.Equal("PLAN_STALE", store.Consume(preview.Id, "original", Target with
        {
            Revision = 4
        }, out _));
        Assert.Equal("PLAN_STALE", store.Consume(preview.Id, "original", Target with
        {
            ViewId = 42
        }, out _));

        Assert.Null(store.Consume(preview.Id, "original", Target, out var plan));
        Assert.True(changes.Matches(Assert.IsType<ScriptPlan>(plan).Changes));
        Assert.Equal("PLAN_NOT_FOUND", store.Consume(preview.Id, "original", Target, out _));
    }

    [Fact]
    public void PlansExpireAfterFiveMinutes()
    {
        var clock = new PlanClock();
        var store = new ScriptPlanStore(clock);
        var preview = store.Create("script", Target, new ScriptChanges());
        clock.Timestamp = TimeSpan.FromMinutes(5).Ticks;

        Assert.Equal("PLAN_EXPIRED", store.Consume(preview.Id, "script", Target, out _));
    }

    [Fact]
    public void PlanStoreEvictsTheOldestPreviewWhenFull()
    {
        var clock = new PlanClock();
        var store = new ScriptPlanStore(clock);
        var first = store.Create("script", Target, new ScriptChanges());
        for (var i = 1; i <= 7; i++)
        {
            clock.Timestamp++;
            store.Create("script", Target, new ScriptChanges());
        }
        clock.Timestamp++;
        var last = store.Create("script", Target, new ScriptChanges());

        Assert.Equal("PLAN_NOT_FOUND", store.Consume(first.Id, "script", Target, out _));
        Assert.Null(store.Consume(last.Id, "script", Target, out _));
    }

    [Fact]
    public void EffectsCompareCountsForNewElementsAndExactSetsForExistingElements()
    {
        var preview = new ScriptChanges();
        preview.Record([100, 101], [8], []);
        preview.Record([], [100, 8, 9], [101, 9]);

        var apply = new ScriptChanges();
        apply.Record([540], [8], [9]);
        Assert.True(preview.Matches(apply));
        Assert.Equal(1, preview.Created);
        Assert.Equal(1, preview.Modified);
        Assert.Equal(1, preview.Deleted);

        var otherTarget = new ScriptChanges();
        otherTarget.Record([540], [18], [19]);
        Assert.False(preview.Matches(otherTarget));
    }

    [Fact]
    public void PlanKeepsAnIndependentSnapshotOfThePreviewEffects()
    {
        var store = new ScriptPlanStore();
        var changes = new ScriptChanges();
        changes.Record([100], [8], []);
        var preview = store.Create("script", Target, changes);
        changes.Record([200], [], []);
        preview.Changes.Record([], [9], []);

        Assert.Null(store.Consume(preview.Id, "script", Target, out var plan));
        var saved = Assert.IsType<ScriptPlan>(plan).Changes.Summary();
        Assert.Equal(100, saved["created_ids"]!.AsArray().Single()!.GetValue<long>());
        Assert.Equal(8, saved["modified_ids"]!.AsArray().Single()!.GetValue<long>());
    }

    [Fact]
    public void ApplyEffectsMustUseTheSameTemplateContentsAsThePreview()
    {
        var store = new ScriptPlanStore();
        var changes = new ScriptChanges();
        changes.Record([100], [], []);
        changes.RecordInput("first-template");
        var preview = store.Create("script", Target, changes);
        changes.RecordInput("second-template");
        preview.Changes.RecordInput("different-template");

        Assert.Null(store.Consume(preview.Id, "script", Target, out var plan));
        var apply = new ScriptChanges();
        apply.Record([200], [], []);
        apply.RecordInput("first-template");
        var saved = Assert.IsType<ScriptPlan>(plan).Changes;
        Assert.True(saved.Matches(apply));
        apply.RecordInput("second-template");
        Assert.False(saved.Matches(apply));
    }

    private sealed class PlanClock : TimeProvider
    {
        public long Timestamp
        {
            get; set;
        }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Timestamp;
    }
}
