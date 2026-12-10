using System.Text.Json.Nodes;
using Dreamsign.Scripting;
using Xunit;

namespace Dreamsign.Tests;

public sealed class TestGlobals
{
    public ScriptOutput Out { get; init; } = new(8000);
    public int Answer => 42;
}

public sealed class ScriptingTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    private static ScriptCompiler Compiler() => new([typeof(ScriptOutput).Assembly.Location], []);

    [Fact]
    public async Task CompiledScriptReadsGlobalsAndReturnsValue()
    {
        var globals = new TestGlobals();
        var compiled = Compiler().Compile("Out.Row(Answer); return Answer + 1;", typeof(TestGlobals), Budget);

        var value = await compiled.RunAsync(globals, CancellationToken.None);

        Assert.Equal("[[42]]", globals.Out.Lines.ToJsonString());
        Assert.Equal(43, value);
        Assert.Equal(ScriptCompiler.Hash("Out.Row(Answer); return Answer + 1;"), compiled.Hash);
    }

    [Fact]
    public async Task WriteScriptsCanDeclareACallbackClass()
    {
        // Same shape as the IDuplicateTypeNamesHandler of the skill's copy example.
        const string source = """
            class Reverse : IComparer<int>
            {
                public int Compare(int x, int y) => y.CompareTo(x);
            }
            var values = new List<int> { 1, 3, 2 };
            values.Sort(new Reverse());
            return values[0];
            """;
        var compiled = new ScriptCompiler([typeof(ScriptOutput).Assembly.Location], ["System.Collections.Generic"])
            .Compile(source, typeof(TestGlobals), Budget, requireStandalone: true);

        Assert.Equal(3, await compiled.RunAsync(new TestGlobals(), CancellationToken.None));
    }

    [Fact]
    public void CompileErrorReportsLineNumbers()
    {
        var error = Assert.Throws<ScriptCompileException>(() => Compiler().Compile("int x = ;", typeof(TestGlobals), Budget));

        Assert.NotEmpty(error.Diagnostics);
        Assert.StartsWith("(1,", error.Diagnostics[0]);
        Assert.Contains("CS", error.Diagnostics[0]);
        Assert.True(error.Diagnostics.Count <= 20);
    }

    [Fact]
    public void SameSourceIsCompiledOnce()
    {
        var compiler = Compiler();

        var first = compiler.Compile("return 1;", typeof(TestGlobals), Budget);
        var second = compiler.Compile("return 1;", typeof(TestGlobals), Budget);

        Assert.Same(first, second);
    }

    [Theory]
    [InlineData("#load \"other.csx\"")]
    [InlineData("#r \"Other.dll\"")]
    public void WriteScriptsRejectExternalCompileTimeDependencies(string directive)
    {
        var compiler = Compiler();
        var error = Assert.Throws<ScriptCompileException>(() =>
            compiler.Compile(directive + "\nreturn 1;", typeof(TestGlobals), Budget, requireStandalone: true));
        Assert.Contains("DS0003", Assert.Single(error.Diagnostics));
    }

    [Fact]
    public void OutputStopsAtCapAndFlagsTruncation()
    {
        var output = new ScriptOutput(256);

        for (var i = 0; i < 100; i++)
            output.Row("abcdefghij");

        Assert.True(output.Length <= 256);
        Assert.True(output.Lines.ToJsonString().Length <= 256);
        Assert.True(output.Truncated);
        Assert.NotEmpty(output.Lines);
    }

    [Fact]
    public void OutputHelpersProduceCompactValues()
    {
        var output = new ScriptOutput(8000);

        output.Text("hello");
        output.Count("walls", 3);
        output.Table([[1, "a"], [2, null]], "id", "name");

        Assert.Equal("""["hello",{"walls":3},{"columns":["id","name"],"rows":[[1,"a"],[2,null]]}]""", output.Lines.ToJsonString());
        Assert.False(output.Truncated);
    }

    [Fact]
    public void ResultSerializesReturnValueWithinCap()
    {
        var output = new ScriptOutput(256);
        for (var i = 0; i < 100; i++)
            output.Text("0123456789");

        var result = ScriptResult.Success(output, new string('x', 10000), 5);

        Assert.True(result.ToJsonString().Length <= 256 + 200);
        Assert.True(result["success"]!.GetValue<bool>());
        Assert.True(result["truncated"]!.GetValue<bool>());
        Assert.Equal(5, result["elapsed_ms"]!.GetValue<long>());
    }

    [Fact]
    public void ResultIncludesSerializedReturnValue()
    {
        var result = ScriptResult.Success(new ScriptOutput(8000), new
        {
            count = 2
        }, 1);

        Assert.Equal(2, result["return"]!["count"]!.GetValue<int>());
        Assert.False(result["truncated"]!.GetValue<bool>());
    }

    [Fact]
    public void FailureCarriesCodeAndDiagnostics()
    {
        var result = ScriptResult.Failure("COMPILE_ERROR", "Compilation failed", ["(1,9): CS1525 Invalid expression term ';'"]);

        Assert.False(result["success"]!.GetValue<bool>());
        Assert.Equal("COMPILE_ERROR", result["code"]!.GetValue<string>());
        Assert.Single(result["diagnostics"]!.AsArray());
    }

    [Fact]
    public void DocumentStatusesAreListedWithTheirPathAndStatus()
    {
        var result = new JsonObject();

        ScriptResult.AddDocumentStatuses(result, [("B", @"C:\B.rvt", "committed"), ("A", @"C:\A.rvt", "rolled_back")]);

        var first = result["documents"]!.AsArray()[0]!;
        Assert.Equal(["document", "path", "status"], first.AsObject().Select(p => p.Key));
        Assert.Equal("committed", first["status"]!.GetValue<string>());
        Assert.Null(result["documents_total"]);
        Assert.Null(result["outcome_unknown"]);
    }

    [Fact]
    public void AnUnknownDocumentStatusMarksTheOutcomeUnknown()
    {
        var result = new JsonObject();

        ScriptResult.AddDocumentStatuses(result, [("B", "", "committed"), ("A", "", "unknown")]);

        Assert.True(result["outcome_unknown"]!.GetValue<bool>());
    }

    [Fact]
    public void LongDocumentStatusListsAreCappedAndGiveTheirTotal()
    {
        var result = new JsonObject();
        var statuses = Enumerable.Range(0, 25).Select(i => ("D" + i, "", "committed")).ToArray();

        ScriptResult.AddDocumentStatuses(result, statuses);

        Assert.Equal(20, result["documents"]!.AsArray().Count);
        Assert.Equal(25, result["documents_total"]!.GetValue<int>());
    }

    [Fact]
    public void CompileOverBudgetThrowsTimeout()
        => Assert.Throws<TimeoutException>(() => Compiler().Compile("return 2 + 2;", typeof(TestGlobals), TimeSpan.Zero));

    [Fact]
    public void HashIsLowercaseSha256Hex()
        => Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", ScriptCompiler.Hash("abc"));

    [Theory]
    [InlineData("while (true) { }")]
    [InlineData("for (;;) ;")]
    [InlineData("do { } while (true);")]
    [InlineData("long n = 0; foreach (var i in Enumerable.Range(0, int.MaxValue)) n += i; return n;")]
    [InlineData("return Enumerable.Range(0, int.MaxValue).Where(i => { return i < 0; }).Any();")]
    public async Task UnboundedLoopsStopAtTheDeadline(string source)
    {
        var compiled = Compiler().Compile(source, typeof(TestGlobals), Budget);

        using (ScriptDeadline.Start(TimeSpan.FromSeconds(1)))
            await Assert.ThrowsAsync<ScriptTimeoutException>(() => compiled.RunAsync(new TestGlobals(), CancellationToken.None));
    }

    [Fact]
    public async Task BoundedScriptsAreUnaffectedByDeadlineChecks()
    {
        var compiled = Compiler().Compile("int Down(int n) { return n == 0 ? 0 : Down(n - 1); } var s = Down(10); for (var i = 0; i < 10; i++) s += i; return s;", typeof(TestGlobals), Budget);

        Assert.Equal(45, await compiled.RunAsync(new TestGlobals(), CancellationToken.None));
        using (ScriptDeadline.Start(TimeSpan.FromSeconds(30)))
            Assert.Equal(45, await compiled.RunAsync(new TestGlobals(), CancellationToken.None));
        ScriptDeadline.Check();
    }

    [Fact]
    public void DeadlineInstrumentationKeepsLineNumbers()
    {
        var error = Assert.Throws<ScriptCompileException>(() => Compiler().Compile("var x = 1;\nwhile (x > 0) { x = ; }", typeof(TestGlobals), Budget));

        Assert.StartsWith("(2,", error.Diagnostics[0]);
    }

    [Fact]
    public void DeniedMembersAndTypesAreRejectedAtCompileTime()
    {
        var compiler = new ScriptCompiler([typeof(ScriptOutput).Assembly.Location], [], ["Dreamsign.Tests.Fakes.Dangerous.Boom", "System.Diagnostics.Process"]);

        var member = Assert.Throws<ScriptCompileException>(() => compiler.Compile("return Dreamsign.Tests.Fakes.Dangerous.Boom();", typeof(TestGlobals), Budget));
        var type = Assert.Throws<ScriptCompileException>(() => compiler.Compile("System.Diagnostics.Process p = null; return p;", typeof(TestGlobals), Budget));
        var allowed = compiler.Compile("return Dreamsign.Tests.Fakes.Dangerous.Fine();", typeof(TestGlobals), Budget);

        Assert.Contains(member.Diagnostics, d => d.StartsWith("(1,", StringComparison.Ordinal) && d.Contains("DS0001") && d.Contains("Dangerous.Boom"));
        Assert.Contains(type.Diagnostics, d => d.Contains("DS0001") && d.Contains("System.Diagnostics.Process"));
        Assert.NotNull(allowed);
    }

    [Theory]
    [InlineData("System.Threading.Thread.Sleep(10);", "System.Threading.Thread.Sleep")]
    [InlineData("System.Windows.MessageBox.Show(\"x\");", "System.Windows.MessageBox")]
    [InlineData("System.Diagnostics.Process.Start(\"notepad\");", "System.Diagnostics.Process")]
    public void BlockingAndInteractiveApisAreDenied(string source, string symbol)
    {
        var compiler = new ScriptCompiler([typeof(ScriptOutput).Assembly.Location, typeof(System.Windows.MessageBox).Assembly.Location], [], ScriptPolicy.DeniedSymbols);

        var error = Assert.Throws<ScriptCompileException>(() => compiler.Compile(source, typeof(TestGlobals), Budget));

        Assert.Contains(error.Diagnostics, d => d.Contains("DS0001") && d.Contains(symbol));
        Assert.NotNull(compiler.Compile("System.Threading.Thread.CurrentThread.ToString();", typeof(TestGlobals), Budget));
    }

    [Theory]
    [InlineData("Autodesk.Revit.ApplicationServices.Application.OpenDocumentFile")]
    [InlineData("Autodesk.Revit.DB.Document.Close")]
    [InlineData("Autodesk.Revit.DB.Document.Save")]
    [InlineData("Autodesk.Revit.DB.Document.SaveAs")]
    [InlineData("Autodesk.Revit.UI.UIApplication.OpenAndActivateDocument")]
    public void OpeningClosingAndSavingDocumentsStayDenied(string symbol)
        => Assert.Contains(symbol, ScriptPolicy.DeniedSymbols);

    [Fact]
    public void ReadingTheOpenDocumentsOfTheSessionIsAllowed()
        => Assert.DoesNotContain(ScriptPolicy.DeniedSymbols, s => s.StartsWith("Autodesk.Revit.ApplicationServices.Application.Documents", StringComparison.Ordinal));

    [Fact]
    public void AwaitCanBeRejected()
    {
        var compiler = new ScriptCompiler([typeof(ScriptOutput).Assembly.Location], [], rejectAwait: true);

        var error = Assert.Throws<ScriptCompileException>(() => compiler.Compile("await System.Threading.Tasks.Task.Delay(1); return 1;", typeof(TestGlobals), Budget));

        Assert.Contains(error.Diagnostics, d => d.Contains("DS0002"));
    }

    [Fact]
    public void TimedOutCompilationBlocksTheNextUntilItEnds()
    {
        var compiler = Compiler();

        Assert.Throws<TimeoutException>(() => compiler.Compile("return \"first\";", typeof(TestGlobals), TimeSpan.FromTicks(1)));
        var second = compiler.Compile("return \"second\";", typeof(TestGlobals), Budget);

        Assert.NotNull(second);
    }

    [Fact]
    public async Task ConcurrentCompilationsAreSerializedAndSucceed()
    {
        var compiler = Compiler();

        var scripts = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() => compiler.Compile($"return {i};", typeof(TestGlobals), Budget))));

        Assert.Equal(4, scripts.Distinct().Count());
    }

    [Fact]
    public void SelfContainingListDoesNotOverflow()
    {
        var list = new List<object>();
        list.Add(list);

        var node = ScriptOutput.ToNode(list)!.AsArray();

        Assert.Equal(System.Text.Json.JsonValueKind.String, node[0]!.GetValueKind());
    }

    [Fact]
    public void DeepNestingIsCutAtMaximumDepth()
    {
        object value = 1;
        for (var i = 0; i < 20; i++)
            value = new List<object> { value };

        var node = ScriptOutput.ToNode(value);
        var depth = 0;
        while (node is JsonArray array)
        {
            depth++;
            node = array[0];
        }

        Assert.True(depth <= 8, "depth " + depth);
        Assert.Equal(System.Text.Json.JsonValueKind.String, node!.GetValueKind());
    }

    [Fact]
    public void AutodeskObjectsBecomeTextWhereverTheyAreNested()
    {
        var element = new Autodesk.Fake.FakeElement();

        Assert.Equal("\"FakeElement#7\"", ScriptOutput.ToNode(element)!.ToJsonString());
        Assert.Equal("""{"el":"FakeElement#7"}""", ScriptOutput.ToNode(new
        {
            el = element
        })!.ToJsonString());
        Assert.Equal("""{"e":"FakeElement#7"}""", ScriptOutput.ToNode(new Dictionary<string, object> { ["e"] = element })!.ToJsonString());
        Assert.Equal("""{"Name":"holder","Element":"FakeElement#7","Boxed":"FakeElement#7"}""", ScriptOutput.ToNode(new Dreamsign.Tests.Fakes.Holder())!.ToJsonString());
        Assert.Equal("""["FakeElement#7"]""", ScriptOutput.ToNode(new List<object> { element })!.ToJsonString());
    }
}
