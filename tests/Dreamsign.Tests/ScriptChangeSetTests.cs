using System.Text.Json.Nodes;
using Dreamsign.Scripting;
using Xunit;

namespace Dreamsign.Tests;

public class ScriptChangeSetTests
{
    [Fact]
    public void ChangesAreRecordedPerDocument()
    {
        var set = new ScriptChangeSet();
        set.For("a", "Project A", @"C:\A.rvt", active: true).Record([1], [], []);
        set.For("b", "Project B", @"C:\B.rvt", active: false).Record([], [2], [3]);
        set.For("a", "Project A", @"C:\A.rvt", active: true).Record([4], [], []);

        Assert.Equal(2, set.For("a", "Project A", @"C:\A.rvt", true).Created);
        Assert.Equal(1, set.For("b", "Project B", @"C:\B.rvt", false).Deleted);
        Assert.Equal(["a", "b"], set.Touched);
    }

    [Fact]
    public void DocumentsWithoutNetChangesAreNotTouchedNorReported()
    {
        var set = new ScriptChangeSet();
        set.For("a", "Project A", @"C:\A.rvt", true).Record([7], [], []);
        set.For("a", "Project A", @"C:\A.rvt", true).Record([], [], [7]);
        set.For("b", "Project B", @"C:\B.rvt", false).Record([10], [], []);

        Assert.Equal(["b"], set.Touched);
        Assert.False(set.Touches("a"));
        Assert.Single(set.Summary());
    }

    [Fact]
    public void SummaryListsOneObjectPerTouchedDocumentWithTheActiveOneFirst()
    {
        var set = new ScriptChangeSet();
        set.For("b", "Project B", @"C:\B.rvt", false).Record([100, 101], [], []);
        set.For("a", "Project A", @"C:\A.rvt", true).Record([], [8], [9]);

        var summary = set.Summary();

        Assert.Equal(2, summary.Count);
        var active = summary[0]!.AsObject();
        Assert.Equal(["document", "path", "active", "created", "modified", "deleted", "created_ids", "modified_ids", "deleted_ids"],
            active.Select(p => p.Key));
        Assert.Equal("Project A", active["document"]!.GetValue<string>());
        Assert.True(active["active"]!.GetValue<bool>());
        Assert.Equal(8, active["modified_ids"]!.AsArray().Single()!.GetValue<long>());
        var other = summary[1]!.AsObject();
        Assert.Equal(@"C:\B.rvt", other["path"]!.GetValue<string>());
        Assert.False(other["active"]!.GetValue<bool>());
        Assert.Equal(2, other["created"]!.GetValue<int>());
    }

    [Fact]
    public void MatchingRequiresTheSameTouchedDocumentsAndTheSameEffectsInEach()
    {
        var preview = CopyFromAToB(created: [100], modified: [8]);

        Assert.True(preview.Matches(CopyFromAToB(created: [540], modified: [8])));
        Assert.False(preview.Matches(CopyFromAToB(created: [540, 541], modified: [8])));
        Assert.False(preview.Matches(CopyFromAToB(created: [540], modified: [9])));

        var onlyB = new ScriptChangeSet();
        onlyB.For("b", "Project B", "", false).Record([540], [], []);
        Assert.False(preview.Matches(onlyB));

        var extra = CopyFromAToB(created: [540], modified: [8]);
        extra.For("c", "Project C", "", false).Record([], [1], []);
        Assert.False(preview.Matches(extra));
    }

    [Fact]
    public void MatchingUsesTheDocumentKeyNotItsTitle()
    {
        var preview = new ScriptChangeSet();
        preview.For("b", "Project B", "", false).Record([1], [], []);
        var apply = new ScriptChangeSet();
        apply.For("another-token", "Project B", "", false).Record([2], [], []);

        Assert.False(preview.Matches(apply));
    }

    [Fact]
    public void RecordedInputsTouchTheirDocumentAndMustMatch()
    {
        var preview = new ScriptChangeSet();
        preview.For("a", "Project A", "", true).RecordInput("template");
        var apply = new ScriptChangeSet();

        Assert.Equal(["a"], preview.Touched);
        Assert.False(preview.Matches(apply));
        apply.For("a", "Project A", "", true).RecordInput("template");
        Assert.True(preview.Matches(apply));
    }

    private static ScriptChangeSet CopyFromAToB(long[] created, long[] modified)
    {
        var set = new ScriptChangeSet();
        set.For("a", "Project A", "", true).Record([], modified, []);
        set.For("b", "Project B", "", false).Record(created, [], []);
        return set;
    }
}
