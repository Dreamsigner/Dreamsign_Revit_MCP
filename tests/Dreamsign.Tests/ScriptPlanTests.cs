using Dreamsign.Scripting;
using Xunit;

namespace Dreamsign.Tests;

public class ScriptPlanTests
{
    private static readonly ScriptPlanContext Target = new("document-token", 3, 41);
    private static readonly Dictionary<string, long> NoDocuments = [];
    private static readonly Dictionary<string, long> NoRevisions = [];

    [Fact]
    public void ApplyRequiresTheOriginalScriptAndContextAndConsumesThePlan()
    {
        var store = new ScriptPlanStore();
        var changes = ActiveChanges([], [45]);
        var preview = store.Create("original", Target, changes, NoDocuments);

        Assert.Equal("SCRIPT_CHANGED", store.Consume(preview.Id, "edited", Target, NoRevisions, out _));
        Assert.Equal("PLAN_STALE", store.Consume(preview.Id, "original", Target with
        {
            DocumentToken = "another"
        }, NoRevisions, out _));
        Assert.Equal("PLAN_STALE", store.Consume(preview.Id, "original", Target with
        {
            Revision = 4
        }, NoRevisions, out _));
        Assert.Equal("PLAN_STALE", store.Consume(preview.Id, "original", Target with
        {
            ViewId = 42
        }, NoRevisions, out _));

        Assert.Null(store.Consume(preview.Id, "original", Target, NoRevisions, out var plan));
        Assert.True(changes.Matches(Assert.IsType<ScriptPlan>(plan).Changes));
        Assert.Equal("PLAN_NOT_FOUND", store.Consume(preview.Id, "original", Target, NoRevisions, out _));
    }

    [Fact]
    public void PlanIsStaleWhenAnOpenDocumentChangedClosedOrWasOpened()
    {
        var store = new ScriptPlanStore();
        var session = new Dictionary<string, long> { ["document-token"] = 3, ["other-token"] = 7 };

        Assert.Equal("PLAN_STALE", Consume(store, session, new()
        {
            ["document-token"] = 3,
            ["other-token"] = 8
        }));
        Assert.Equal("PLAN_STALE", Consume(store, session, new()
        {
            ["document-token"] = 3
        }));
        Assert.Equal("PLAN_STALE", Consume(store, session, new()
        {
            ["document-token"] = 3,
            ["other-token"] = 7,
            ["new-token"] = 0
        }));
        Assert.Null(Consume(store, session, new()
        {
            ["document-token"] = 3,
            ["other-token"] = 7
        }));
    }

    [Fact]
    public void PlanKeepsItsOwnCopyOfTheOpenDocuments()
    {
        var store = new ScriptPlanStore();
        var session = new Dictionary<string, long> { ["other-token"] = 7 };
        var preview = store.Create("script", Target, new ScriptChangeSet(), session);
        session["other-token"] = 8;
        session["new-token"] = 0;

        Assert.Null(store.Consume(preview.Id, "script", Target, new Dictionary<string, long> { ["other-token"] = 7 }, out _));
    }

    [Fact]
    public void PlansExpireAfterFiveMinutes()
    {
        var clock = new PlanClock();
        var store = new ScriptPlanStore(clock);
        var preview = store.Create("script", Target, new ScriptChangeSet(), NoDocuments);
        clock.Timestamp = TimeSpan.FromMinutes(5).Ticks;

        Assert.Equal("PLAN_EXPIRED", store.Consume(preview.Id, "script", Target, NoRevisions, out _));
    }

    [Fact]
    public void PlanStoreEvictsTheOldestPreviewWhenFull()
    {
        var clock = new PlanClock();
        var store = new ScriptPlanStore(clock);
        var first = store.Create("script", Target, new ScriptChangeSet(), NoDocuments);
        for (var i = 1; i <= 7; i++)
        {
            clock.Timestamp++;
            store.Create("script", Target, new ScriptChangeSet(), NoDocuments);
        }
        clock.Timestamp++;
        var last = store.Create("script", Target, new ScriptChangeSet(), NoDocuments);

        Assert.Equal("PLAN_NOT_FOUND", store.Consume(first.Id, "script", Target, NoRevisions, out _));
        Assert.Null(store.Consume(last.Id, "script", Target, NoRevisions, out _));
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
        var changes = ActiveChanges([100], [8]);
        var preview = store.Create("script", Target, changes, NoDocuments);
        changes.For("a", "A", "", true).Record([200], [], []);
        changes.For("b", "B", "", false).Record([300], [], []);
        preview.Changes.For("a", "A", "", true).Record([], [9], []);

        Assert.Null(store.Consume(preview.Id, "script", Target, NoRevisions, out var plan));
        var saved = Assert.Single(Assert.IsType<ScriptPlan>(plan).Changes.Summary())!;
        Assert.Equal(100, saved["created_ids"]!.AsArray().Single()!.GetValue<long>());
        Assert.Equal(8, saved["modified_ids"]!.AsArray().Single()!.GetValue<long>());
    }

    [Fact]
    public void ApplyEffectsMustUseTheSameTemplateContentsAsThePreview()
    {
        var store = new ScriptPlanStore();
        var changes = ActiveChanges([100], []);
        changes.For("a", "A", "", true).RecordInput("first-template");
        var preview = store.Create("script", Target, changes, NoDocuments);
        changes.For("a", "A", "", true).RecordInput("second-template");
        preview.Changes.For("a", "A", "", true).RecordInput("different-template");

        Assert.Null(store.Consume(preview.Id, "script", Target, NoRevisions, out var plan));
        var apply = ActiveChanges([200], []);
        apply.For("a", "A", "", true).RecordInput("first-template");
        var saved = Assert.IsType<ScriptPlan>(plan).Changes;
        Assert.True(saved.Matches(apply));
        apply.For("a", "A", "", true).RecordInput("second-template");
        Assert.False(saved.Matches(apply));
    }

    private static ScriptChangeSet ActiveChanges(long[] created, long[] modified)
    {
        var set = new ScriptChangeSet();
        set.For("a", "A", "", true).Record(created, modified, []);
        return set;
    }

    private static string? Consume(ScriptPlanStore store, Dictionary<string, long> atPreview, Dictionary<string, long> atApply)
        => store.Consume(store.Create("script", Target, new ScriptChangeSet(), atPreview).Id, "script", Target, atApply, out _);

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
