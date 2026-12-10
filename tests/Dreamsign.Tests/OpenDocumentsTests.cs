using System.Text.Json.Nodes;
using Dreamsign.Contracts;
using Xunit;

namespace Dreamsign.Tests;

public sealed class OpenDocumentsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "Dreamsign.Tests", Guid.NewGuid().ToString("N"));

    public OpenDocumentsTests() => Directory.CreateDirectory(directory);

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }

    private static readonly OpenDocument[] Session =
    [
        new("ExampleProject", @"C:\Projects\ExampleProject.rvt", true, false),
        new("Door", @"C:\Families\Door.rfa", false, true),
        new("Copy", @"C:\A\Copy.rvt", false, false),
        new("Copy", @"C:\B\Copy.rvt", false, false)
    ];

    private static OpenDocument ByTitle(string title) => OpenDocuments.ByTitle(Session, d => d.Title, d => d.Path, title);

    [Fact]
    public void ByTitleReturnsTheSingleDocumentWithThatExactTitle()
        => Assert.Equal(@"C:\Families\Door.rfa", ByTitle("Door").Path);

    [Fact]
    public void ByTitleRejectsAMissingTitleAndListsTheOpenDocuments()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ByTitle("door"));

        Assert.Contains("No open document titled 'door'", error.Message, StringComparison.Ordinal);
        Assert.Contains("ExampleProject", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ByTitleRejectsAnAmbiguousTitleAndListsTheirPaths()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ByTitle("Copy"));

        Assert.Contains("2 open documents are titled 'Copy'", error.Message, StringComparison.Ordinal);
        Assert.Contains(@"C:\A\Copy.rvt", error.Message, StringComparison.Ordinal);
        Assert.Contains(@"C:\B\Copy.rvt", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\Projects\ExampleProject.rvt", @"c:\projects\..\Projects\EXAMPLEPROJECT.rvt", true)]
    [InlineData(@"C:\Projects\ExampleProject.rvt", @"C:\Other\ExampleProject.rvt", false)]
    [InlineData("", @"C:\Projects\ExampleProject.rvt", false)]
    [InlineData(null, @"C:\Projects\ExampleProject.rvt", false)]
    [InlineData(@"relative\ExampleProject.rvt", @"relative\ExampleProject.rvt", false)]
    public void SamePathComparesFullPathsIgnoringCase(string? left, string? right, bool expected)
        => Assert.Equal(expected, OpenDocuments.SamePath(left, right));

    [Theory]
    [InlineData("Model.rvt")]
    [InlineData("Family.RFA")]
    public void OpenPathAcceptsAnExistingProjectOrFamilyFile(string name)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "x");

        Assert.Equal(Path.GetFullPath(path), OpenDocuments.ValidateOpenPath(path));
    }

    [Theory]
    [InlineData("relative.rvt")]
    [InlineData("")]
    [InlineData(null)]
    public void OpenPathRejectsARelativeOrEmptyPath(string? path)
        => Assert.Throws<ArgumentException>(() => OpenDocuments.ValidateOpenPath(path!));

    [Theory]
    [InlineData("Template.rte")]
    [InlineData("Template.rft")]
    [InlineData("Model.txt")]
    public void OpenPathRejectsOtherExtensions(string name)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "x");

        Assert.Throws<ArgumentException>(() => OpenDocuments.ValidateOpenPath(path));
    }

    [Fact]
    public void OpenPathRejectsAMissingFile()
        => Assert.Throws<FileNotFoundException>(() => OpenDocuments.ValidateOpenPath(Path.Combine(directory, "missing.rvt")));

    [Fact]
    public void AddToListsTitlePathActiveAndFamily()
    {
        var result = new JsonObject();

        OpenDocuments.AddTo(result, Session.Take(2));

        var documents = result["documents"]!.AsArray();
        Assert.Equal(2, documents.Count);
        Assert.Equal("ExampleProject", documents[0]!["title"]!.GetValue<string>());
        Assert.Equal(@"C:\Projects\ExampleProject.rvt", documents[0]!["path"]!.GetValue<string>());
        Assert.True(documents[0]!["active"]!.GetValue<bool>());
        Assert.False(documents[0]!["is_family"]!.GetValue<bool>());
        Assert.True(documents[1]!["is_family"]!.GetValue<bool>());
        Assert.False(result["documents_truncated"]!.GetValue<bool>());
    }

    [Fact]
    public void AddToIsBoundedAndReportsTruncation()
    {
        var many = Enumerable.Range(0, OpenDocuments.Max + 5).Select(i => new OpenDocument("D" + i, @"C:\D" + i + ".rvt", i == 0, false));
        var result = new JsonObject();

        OpenDocuments.AddTo(result, many);

        Assert.Equal(OpenDocuments.Max, result["documents"]!.AsArray().Count);
        Assert.True(result["documents_truncated"]!.GetValue<bool>());
    }
}
