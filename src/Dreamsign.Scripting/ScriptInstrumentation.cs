using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Dreamsign.Scripting;

/// <summary>
/// Inserts <see cref="ScriptDeadline.Check"/> as the first statement of every loop body, method,
/// local function and lambda block. Inserted code carries no line breaks, so diagnostic lines do not move.
/// </summary>
internal sealed class DeadlineRewriter : CSharpSyntaxRewriter
{
    private static readonly StatementSyntax CheckStatement = SyntaxFactory.ParseStatement("global::Dreamsign.Scripting.ScriptDeadline.Check();");

    public static string Instrument(SyntaxNode root) => new DeadlineRewriter().Visit(root)!.ToFullString();

    public override SyntaxNode? VisitWhileStatement(WhileStatementSyntax node)
    {
        var visited = (WhileStatementSyntax)base.VisitWhileStatement(node)!;
        return visited.WithStatement(Guard(visited.Statement));
    }

    public override SyntaxNode? VisitDoStatement(DoStatementSyntax node)
    {
        var visited = (DoStatementSyntax)base.VisitDoStatement(node)!;
        return visited.WithStatement(Guard(visited.Statement));
    }

    public override SyntaxNode? VisitForStatement(ForStatementSyntax node)
    {
        var visited = (ForStatementSyntax)base.VisitForStatement(node)!;
        return visited.WithStatement(Guard(visited.Statement));
    }

    public override SyntaxNode? VisitForEachStatement(ForEachStatementSyntax node)
    {
        var visited = (ForEachStatementSyntax)base.VisitForEachStatement(node)!;
        return visited.WithStatement(Guard(visited.Statement));
    }

    public override SyntaxNode? VisitForEachVariableStatement(ForEachVariableStatementSyntax node)
    {
        var visited = (ForEachVariableStatementSyntax)base.VisitForEachVariableStatement(node)!;
        return visited.WithStatement(Guard(visited.Statement));
    }

    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        var visited = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
        return visited.Body is null ? visited : visited.WithBody(Prepend(visited.Body));
    }

    public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
    {
        var visited = (LocalFunctionStatementSyntax)base.VisitLocalFunctionStatement(node)!;
        return visited.Body is null ? visited : visited.WithBody(Prepend(visited.Body));
    }

    public override SyntaxNode? VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node)
    {
        var visited = (ParenthesizedLambdaExpressionSyntax)base.VisitParenthesizedLambdaExpression(node)!;
        return visited.Block is null ? visited : visited.WithBlock(Prepend(visited.Block));
    }

    public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node)
    {
        var visited = (SimpleLambdaExpressionSyntax)base.VisitSimpleLambdaExpression(node)!;
        return visited.Block is null ? visited : visited.WithBlock(Prepend(visited.Block));
    }

    public override SyntaxNode? VisitAnonymousMethodExpression(AnonymousMethodExpressionSyntax node)
    {
        var visited = (AnonymousMethodExpressionSyntax)base.VisitAnonymousMethodExpression(node)!;
        return visited.WithBlock(Prepend(visited.Block));
    }

    private static BlockSyntax Prepend(BlockSyntax block) => block.WithStatements(block.Statements.Insert(0, CheckStatement));

    private static StatementSyntax Guard(StatementSyntax body)
    {
        if (body is BlockSyntax block)
            return Prepend(block);
        // Keep the statement's trailing line break after the closing brace so later lines stay in place.
        var close = SyntaxFactory.Token(SyntaxKind.CloseBraceToken).WithTrailingTrivia(body.GetTrailingTrivia());
        return SyntaxFactory.Block(SyntaxFactory.Token(SyntaxKind.OpenBraceToken), SyntaxFactory.List([CheckStatement, body.WithoutTrailingTrivia()]), close);
    }
}

/// <summary>
/// Accident guardrail, not a security sandbox: rejects named APIs (members, or every member of a named type)
/// and, optionally, <c>await</c>. Reflection or dynamic code can still reach anything.
/// </summary>
internal static class ScriptGuardrail
{
    private const string Suffix = " is blocked in Code Mode scripts (accident guardrail, not a security sandbox)";

    public static List<string> Find(Compilation compilation, IReadOnlySet<string> denied, bool rejectAwait, CancellationToken token)
    {
        var findings = new List<string>();
        var tree = compilation.SyntaxTrees.Last();
        var model = compilation.GetSemanticModel(tree);
        foreach (var node in tree.GetRoot(token).DescendantNodes())
        {
            if (rejectAwait && IsAwait(node))
                Add(findings, node, "DS0002 'await'" + Suffix + "; scripts run synchronously on the Revit thread");
            if (denied.Count == 0 || node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax))
                continue;
            var info = model.GetSymbolInfo(node, token);
            var name = DeniedName(info.Symbol ?? info.CandidateSymbols.FirstOrDefault(), denied);
            if (name is not null)
                Add(findings, node, "DS0001 '" + name + "'" + Suffix);
        }
        return findings;
    }

    private static bool IsAwait(SyntaxNode node) => node switch
    {
        AwaitExpressionSyntax => true,
        CommonForEachStatementSyntax loop => loop.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword),
        UsingStatementSyntax use => use.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword),
        LocalDeclarationStatementSyntax local => local.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword),
        _ => false
    };

    private static string? DeniedName(ISymbol? symbol, IReadOnlySet<string> denied)
    {
        if (symbol is IMethodSymbol { ReducedFrom: not null } reduced)
            symbol = reduced.ReducedFrom;
        if (symbol is null)
            return null;
        if (symbol is ITypeSymbol type)
            return denied.Contains(Full(type)) ? Full(type) : null;
        if (symbol.ContainingType is null)
            return null;
        var owner = Full(symbol.ContainingType);
        var member = owner + "." + symbol.Name;
        return denied.Contains(member) ? member : denied.Contains(owner) ? owner : null;
    }

    private static string Full(ITypeSymbol type)
        => type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted).WithGenericsOptions(SymbolDisplayGenericsOptions.None));

    private static void Add(List<string> findings, SyntaxNode node, string message)
    {
        var position = node.GetLocation().GetLineSpan().StartLinePosition;
        var text = string.Create(CultureInfo.InvariantCulture, $"({position.Line + 1},{position.Character + 1}): {message}");
        if (!findings.Contains(text))
            findings.Add(text);
    }
}
