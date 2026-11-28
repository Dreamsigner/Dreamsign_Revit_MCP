using Xunit;
using System.Xml.Linq;

namespace Dreamsign.Tests;

public sealed class ArchitectureTests
{
    [Theory]
    [InlineData("Dreamsign.Contracts", "")]
    [InlineData("Dreamsign.Scripting", "")]
    [InlineData("Dreamsign.Server", "Dreamsign.Contracts")]
    [InlineData("Dreamsign.Desktop", "Dreamsign.Contracts")]
    [InlineData("Dreamsign.Revit", "Dreamsign.Contracts,Dreamsign.Desktop,Dreamsign.Scripting")]
    public void ProjectReferencesRespectComponentBoundaries(string project, string allowed)
    {
        var root = RepositoryRoot();
        var file = Path.Combine(root, "src", project, project + ".csproj");
        var references = XDocument.Load(file).Descendants("ProjectReference")
            .Select(element => Path.GetFileNameWithoutExtension(element.Attribute("Include")!.Value))
            .Order(StringComparer.Ordinal).ToArray();
        var expected = allowed.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, references);
    }

    [Theory]
    [InlineData("Dreamsign.Server")]
    [InlineData("Dreamsign.Contracts")]
    public void ServerAndContractsDoNotReferenceRoslyn(string project)
    {
        var file = Path.Combine(RepositoryRoot(), "src", project, project + ".csproj");
        var packages = XDocument.Load(file).Descendants("PackageReference")
            .Select(element => element.Attribute("Include")!.Value);

        Assert.DoesNotContain(packages, name => name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase));
    }

    internal static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Dreamsign.Revit.MCP.sln")))
                return directory.FullName;

        throw new DirectoryNotFoundException("Cannot find the repository root.");
    }
}
