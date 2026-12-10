using System.Text.Json.Nodes;
using Dreamsign.Contracts;
using Xunit;

namespace Dreamsign.Tests;

public class ContractTests
{
    [Fact]
    public void CatalogExposesOnlyTheCodeModeOperations()
        => Assert.Equal(["get_active_document", "run_script"], ToolCatalog.Operations.Order(StringComparer.Ordinal));

    [Fact]
    public void GetActiveDocumentAcceptsNoArguments()
    {
        var schema = ToolCatalog.Get("get_active_document").Schema;
        SchemaValidator.Validate(new JsonObject(), schema);
        Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["document_token"] = "t" }, schema));
    }

    [Fact]
    public void RunScriptSchemaRejectsUnknownModeAndOversizedOutput()
    {
        var schema = ToolCatalog.Get("run_script").Schema;
        SchemaValidator.Validate(new JsonObject { ["source"] = "1", ["mode"] = "read" }, schema);
        Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["source"] = "1", ["mode"] = "apply" }, schema));
        Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["source"] = "1", ["mode"] = "read", ["max_output"] = 100001 }, schema));
        Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(new JsonObject { ["source"] = "", ["mode"] = "read" }, schema));
    }

    [Fact]
    public void UnknownToolsFailClosed()
    {
        Assert.Throws<ArgumentException>(() => ToolCatalog.Get("execute_arbitrary_code"));
    }
}
