using Xunit;
using System.Text.RegularExpressions;

namespace Dreamsign.Tests;

public sealed class DocumentationTests
{
    [Fact]
    public void LocalMarkdownLinksResolveToExistingFiles()
    {
        var root = ArchitectureTests.RepositoryRoot();
        var documents = Directory.EnumerateFiles(root, "*.md")
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories));
        var missing = new List<string>();

        foreach (var document in documents)
        {
            var markdown = File.ReadAllText(document);
            foreach (Match link in Regex.Matches(markdown, @"\[[^\]]*\]\(([^\s)]+)\)", RegexOptions.None, TimeSpan.FromSeconds(2)))
            {
                var target = link.Groups[1].Value;
                if (target.StartsWith('#') || Uri.TryCreate(target, UriKind.Absolute, out _))
                    continue;

                var relative = Uri.UnescapeDataString(target.Split('#')[0]);
                var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(document)!, relative));
                if (!File.Exists(path) && !Directory.Exists(path))
                    missing.Add(Path.GetRelativePath(root, document) + " -> " + target);
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void SkillDocumentsEveryScriptFailureCode()
    {
        var root = ArchitectureTests.RepositoryRoot();
        var host = File.ReadAllText(Path.Combine(root, "src", "Dreamsign.Revit", "ScriptHost.cs"));
        var skill = File.ReadAllText(Path.Combine(root, "skills", "dreamsign-revit-code-mode", "SKILL.md"));
        var codes = Regex.Matches(host, @"Failure\(""([A-Z_]+)""", RegexOptions.None, TimeSpan.FromSeconds(2))
            .Select(match => match.Groups[1].Value).Distinct().ToArray();

        Assert.Contains("PARTIAL_APPLY", codes);
        Assert.Contains("OPENED_DOCUMENT_CHANGED", codes);
        var undocumented = codes.Where(code => !skill.Contains('`' + code + '`', StringComparison.Ordinal)).ToArray();
        Assert.Empty(undocumented);
    }
}
