using System.Text.Json.Nodes;
using Dreamsign.Contracts;
using Xunit;

namespace Dreamsign.Tests;

public class ContractTests
{
    [Theory]
    [InlineData("apply_plan", "{\"plan_id\":\"p\"}")]
    [InlineData("run_workflow", "{\"workflow\":\"remove_tags\",\"category\":\"DoorTags\"}")]
    [InlineData("create_elements", "{\"document_token\":\"t\",\"spec\":[]}")]
    [InlineData("query_elements", "{\"filter\":{\"limit\":10001}}")]
    [InlineData("query_elements", "{\"filter\":{\"fields\":[\"password\"]}}")]
    [InlineData("query_elements", "{\"filter\":{\"predicates\":[{\"field\":\"height_m\",\"op\":\"exec\",\"value\":1}]}}")]
    [InlineData("modify_elements", "{\"document_token\":\"t\",\"ids\":[1],\"changes\":{}}")]
    public void UnsafeArgumentsAreRejected(string name, string json)
        => Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(JsonNode.Parse(json), ToolCatalog.Get(name).Schema));

    [Fact]
    public void TypedFilterAndWindowModificationAreAccepted()
    {
        SchemaValidator.Validate(JsonNode.Parse("""{"filter":{"active_view":true,"family":"Window","box_min_m":[0,0,0],"box_max_m":[10,10,10],"predicates":[{"field":"height_m","op":"gt","value":2}]}}"""), ToolCatalog.Get("query_elements").Schema);
        SchemaValidator.Validate(JsonNode.Parse("""{"document_token":"t","ids":[1],"changes":{"sill_m":0.8}}"""), ToolCatalog.Get("modify_elements").Schema);
    }

    [Fact]
    public void RunScriptIsAvailableToCodeMode()
    {
        Assert.Contains("run_script", ToolCatalog.Commands);
        Assert.Contains("run_script", ToolCatalog.CodeModeOperations);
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
