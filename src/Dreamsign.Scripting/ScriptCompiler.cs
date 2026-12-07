using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.CodeAnalysis.Scripting.Hosting;

namespace Dreamsign.Scripting;

/// <summary>
/// Compiles C# scripts with Roslyn, inserts cooperative deadline checks, applies the accident guardrail
/// and keeps a small cache keyed by source hash and globals type. One compilation runs at a time.
/// </summary>
public sealed class ScriptCompiler
{
    private const int CacheCapacity = 32;
    private const int MaxDiagnostics = 20;
    private static readonly string[] DefaultImports = ["System", "System.Linq", "System.Collections.Generic"];
    private readonly string[] referencePaths;
    private readonly string[] imports;
    private readonly HashSet<string> denied;
    private readonly bool rejectAwait;
    private readonly object gate = new();
    private readonly Dictionary<string, CompiledScript> cache = new(StringComparer.Ordinal);
    private readonly Queue<string> order = new();
    // Held from the start of a compilation until its work really ends, even after the caller timed out.
    private readonly SemaphoreSlim compileSlot = new(1, 1);
    // Resolves script dependencies to the instances already loaded, even when the host runs in an isolated load context.
    private readonly InteractiveAssemblyLoader loader = new();
    private readonly HashSet<Assembly> registered = [];

    /// <param name="referencePaths">Assemblies scripts may reference, in addition to the runtime defaults.</param>
    /// <param name="imports">Namespaces imported in addition to System, System.Linq and System.Collections.Generic.</param>
    /// <param name="deniedSymbols">Fully qualified members (Type.Member) or types that scripts may not use; a guardrail, not a sandbox.</param>
    /// <param name="rejectAwait">Reject <c>await</c>, for hosts that must run scripts synchronously on one thread.</param>
    public ScriptCompiler(IEnumerable<string> referencePaths, IEnumerable<string> imports, IEnumerable<string>? deniedSymbols = null, bool rejectAwait = false)
    {
        this.referencePaths = (referencePaths ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        this.imports = DefaultImports.Concat(imports ?? []).Distinct(StringComparer.Ordinal).ToArray();
        denied = new HashSet<string>(deniedSymbols ?? [], StringComparer.Ordinal);
        this.rejectAwait = rejectAwait;
    }

    public static string Hash(string source)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source ?? "")));

    /// <summary>
    /// Returns a runnable script, or throws <see cref="ScriptCompileException"/> on errors and <see cref="TimeoutException"/>
    /// past the budget or while a previous compilation is still running.
    /// </summary>
    public CompiledScript Compile(string source, Type globalsType, TimeSpan budget, bool requireStandalone = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(globalsType);
        var key = (requireStandalone ? "standalone:" : "") + Hash(source + "\n" + globalsType.FullName);
        if (TryCached(key, out var cached))
            return cached;
        if (budget <= TimeSpan.Zero)
            throw new TimeoutException("Script compilation budget exhausted");
        var watch = Stopwatch.StartNew();
        if (!compileSlot.Wait(budget))
            throw new TimeoutException("A previous script compilation is still running; retry shortly");
        var handedOver = false;
        try
        {
            if (TryCached(key, out cached))
                return cached;
            var remaining = budget - watch.Elapsed;
            handedOver = true; // From here the work task owns the slot and releases it when it ends.
            var compiled = Start(source, globalsType, remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining, requireStandalone);
            lock (gate)
            {
                cache[key] = compiled;
                order.Enqueue(key);
                while (order.Count > CacheCapacity)
                    cache.Remove(order.Dequeue());
            }
            return compiled;
        }
        finally
        {
            if (!handedOver)
                compileSlot.Release();
        }
    }

    private bool TryCached(string key, out CompiledScript compiled)
    {
        lock (gate)
            return cache.TryGetValue(key, out compiled!);
    }

    private CompiledScript Start(string source, Type globalsType, TimeSpan budget, bool requireStandalone)
    {
        var cancellation = new CancellationTokenSource();
        var work = Task.Run(() =>
        {
            try
            {
                return Build(source, globalsType, cancellation.Token, requireStandalone);
            }
            finally
            {
                cancellation.Dispose();
                compileSlot.Release();
            }
        });
        try
        {
            if (!work.Wait(budget))
            {
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The work ended between the wait and the cancellation.
                }
                throw new TimeoutException("Script compilation exceeded " + budget.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s");
            }
            return new CompiledScript(Hash(source), work.Result);
        }
        catch (AggregateException e) when (e.InnerException is ScriptCompileException compile)
        {
            throw compile;
        }
        catch (AggregateException e) when (e.InnerException is OperationCanceledException)
        {
            throw new TimeoutException("Script compilation exceeded its budget", e.InnerException);
        }
    }

    private ScriptRunner<object> Build(string source, Type globalsType, CancellationToken token, bool requireStandalone)
    {
        // Syntax errors are reported against the original text, before instrumentation.
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest, kind: SourceCodeKind.Script), cancellationToken: token);
        var syntaxErrors = tree.GetDiagnostics(token).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (syntaxErrors.Length > 0)
            throw new ScriptCompileException(Format(syntaxErrors));
        var root = tree.GetRoot(token);
        if (requireStandalone)
        {
            var directive = root.DescendantTrivia().FirstOrDefault(t =>
                t.IsKind(SyntaxKind.LoadDirectiveTrivia) || t.IsKind(SyntaxKind.ReferenceDirectiveTrivia));
            if (directive.RawKind != 0)
            {
                var position = directive.GetLocation().GetLineSpan().StartLinePosition;
                throw new ScriptCompileException(
                    [$"({position.Line + 1},{position.Character + 1}): DS0003 #load and #r are unavailable in write scripts; the plan validates one script source"]);
            }
        }
        var options = ScriptOptions.Default
            .AddReferences(typeof(object).Assembly, typeof(Enumerable).Assembly, typeof(List<>).Assembly, typeof(ScriptOutput).Assembly, globalsType.Assembly)
            .AddReferences(referencePaths)
            .WithImports(imports)
            .WithLanguageVersion(LanguageVersion.Latest);
        RegisterLoadedDependencies(globalsType);
        var script = CSharpScript.Create<object>(DeadlineRewriter.Instrument(root), options, globalsType, loader);
        var errors = script.Compile(token).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length > 0)
            throw new ScriptCompileException(Format(errors));
        var blocked = ScriptGuardrail.Find(script.GetCompilation(), denied, rejectAwait, token);
        if (blocked.Count > 0)
            throw new ScriptCompileException(blocked.Take(MaxDiagnostics).ToList());
        return script.CreateDelegate(token);
    }

    private void RegisterLoadedDependencies(Type globalsType)
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location)
            && referencePaths.Contains(a.Location, StringComparer.OrdinalIgnoreCase));
        lock (gate)
            foreach (var assembly in loaded.Append(typeof(ScriptOutput).Assembly).Append(globalsType.Assembly))
                if (registered.Add(assembly))
                    loader.RegisterDependency(assembly);
    }

    private static List<string> Format(IEnumerable<Diagnostic> errors)
        => errors.OrderBy(d => d.Location.SourceSpan.Start).Take(MaxDiagnostics).Select(d =>
        {
            var position = d.Location.GetLineSpan().StartLinePosition;
            return string.Create(CultureInfo.InvariantCulture, $"({position.Line + 1},{position.Character + 1}): {d.Id} {d.GetMessage(CultureInfo.InvariantCulture)}");
        }).ToList();
}

/// <summary>A compiled script ready to run against a globals object.</summary>
public sealed class CompiledScript
{
    private readonly ScriptRunner<object> runner;

    internal CompiledScript(string hash, ScriptRunner<object> runner)
    {
        Hash = hash;
        this.runner = runner;
    }

    public string Hash
    {
        get;
    }

    public Task<object?> RunAsync(object globals, CancellationToken ct) => RunCoreAsync(globals, ct);

    private async Task<object?> RunCoreAsync(object globals, CancellationToken ct) => await runner(globals, ct);
}

public sealed class ScriptCompileException(IReadOnlyList<string> diagnostics)
    : Exception("Script compilation failed: " + string.Join("; ", diagnostics.Take(3)))
{
    public IReadOnlyList<string> Diagnostics
    {
        get;
    } = diagnostics;
}
