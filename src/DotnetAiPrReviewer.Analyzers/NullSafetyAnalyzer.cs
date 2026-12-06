using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NullSafetyAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> FallibleLookupMethods = new(StringComparer.Ordinal)
    {
        "FirstOrDefault", "SingleOrDefault", "LastOrDefault", "ElementAtOrDefault",
        "Find", "GetService", "GetEnvironmentVariable", "ReadLine"
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.NullSafetyHazard);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeMemberAccess, SyntaxKind.SimpleMemberAccessExpression);
        context.RegisterSyntaxNodeAction(AnalyzeSuppressNullable, SyntaxKind.SuppressNullableWarningExpression);
    }

    private static void AnalyzeMemberAccess(SyntaxNodeAnalysisContext context)
    {
        var memberAccess = (MemberAccessExpressionSyntax)context.Node;
        if (memberAccess.Name.Identifier.Text != "Value")
            return;

        var receiverType = context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
        if (receiverType is not INamedTypeSymbol named ||
            named.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
        {
            return;
        }

        var exprText = memberAccess.Expression.ToString();
        if (IsGuardedForNullOrHasValue(memberAccess, exprText))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            RuleCatalog.NullSafetyHazard,
            memberAccess.GetLocation(),
            $"Unchecked access to '{exprText}.Value' on Nullable<{named.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}>. Check '.HasValue' or use pattern matching before accessing '.Value'."));
    }

    private static void AnalyzeSuppressNullable(SyntaxNodeAnalysisContext context)
    {
        var suppress = (PostfixUnaryExpressionSyntax)context.Node;
        var operand = suppress.Operand;

        while (operand is ParenthesizedExpressionSyntax paren)
            operand = paren.Expression;

        // Pattern 1: (expr as SomeType)!
        if (operand is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.AsExpression))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                RuleCatalog.NullSafetyHazard,
                suppress.GetLocation(),
                $"Null-forgiving operator '!' used on an 'as' cast ('{suppress}'). Use a pattern check or explicit cast if non-null is guaranteed."));
            return;
        }

        // Pattern 2: collection.FirstOrDefault()! / Find()! / GetService()!
        if (operand is InvocationExpressionSyntax inv)
        {
            var methodName = inv.Expression switch
            {
                MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
                IdentifierNameSyntax id => id.Identifier.Text,
                _ => null
            };

            if (methodName is not null && FallibleLookupMethods.Contains(methodName))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    RuleCatalog.NullSafetyHazard,
                    suppress.GetLocation(),
                    $"Null-forgiving operator '!' suppresses nullability on '{methodName}(...)' which returns null when absent. Handle null or use the non-default overload."));
            }
        }
    }

    private static bool IsGuardedForNullOrHasValue(SyntaxNode node, string exprText)
    {
        // Check short-circuit && / || in the same expression
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.LogicalAndExpression))
            {
                if (bin.Right.Span.Contains(node.Span) && ContainsPositiveNullGuard(bin.Left, exprText))
                    return true;
            }

            if (ancestor is BinaryExpressionSyntax orBin && orBin.IsKind(SyntaxKind.LogicalOrExpression))
            {
                if (orBin.Right.Span.Contains(node.Span) && ContainsNegativeNullGuard(orBin.Left, exprText))
                    return true;
            }

            if (ancestor is ConditionalExpressionSyntax cond)
            {
                if (cond.WhenTrue.Span.Contains(node.Span) && ContainsPositiveNullGuard(cond.Condition, exprText))
                    return true;
                if (cond.WhenFalse.Span.Contains(node.Span) && ContainsNegativeNullGuard(cond.Condition, exprText))
                    return true;
            }

            if (ancestor is IfStatementSyntax ifStmt)
            {
                if (ifStmt.Statement.Span.Contains(node.Span) && ContainsPositiveNullGuard(ifStmt.Condition, exprText))
                    return true;
                if (ifStmt.Else is not null && ifStmt.Else.Span.Contains(node.Span) && ContainsNegativeNullGuard(ifStmt.Condition, exprText))
                    return true;
            }

            if (ancestor is WhileStatementSyntax whileStmt && whileStmt.Statement.Span.Contains(node.Span))
            {
                if (ContainsPositiveNullGuard(whileStmt.Condition, exprText))
                    return true;
            }

            // Early return guard or null-coalescing assignment in the same block:
            // if (!x.HasValue) return/throw/continue/break;  OR  x ??= ...;
            if (ancestor is BlockSyntax block)
            {
                foreach (var stmt in block.Statements)
                {
                    if (stmt.SpanStart >= node.SpanStart)
                        break;

                    if (stmt is IfStatementSyntax guardIf &&
                        ContainsNegativeNullGuard(guardIf.Condition, exprText) &&
                        ExitsControlFlow(guardIf.Statement))
                    {
                        return true;
                    }

                    if (stmt is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assign } &&
                        assign.IsKind(SyntaxKind.CoalesceAssignmentExpression) &&
                        NormalizeWhitespace(assign.Left.ToString()) == NormalizeWhitespace(exprText))
                    {
                        return true;
                    }
                }
            }

            if (ancestor is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or LambdaExpressionSyntax)
                break;
        }

        return false;
    }

    private static bool ContainsPositiveNullGuard(ExpressionSyntax condition, string exprText)
    {
        var text = NormalizeWhitespace(condition.ToString());
        var normExpr = NormalizeWhitespace(exprText);
        if ((text.Contains($"{normExpr}.HasValue", StringComparison.Ordinal) && !text.Contains($"!{normExpr}.HasValue", StringComparison.Ordinal)) ||
            text.Contains($"{normExpr}!=null", StringComparison.Ordinal) ||
            text.Contains($"null!={normExpr}", StringComparison.Ordinal) ||
            text.Contains($"{normExpr} is not null", StringComparison.Ordinal) ||
            text.Contains($"{normExpr} is {{", StringComparison.Ordinal))
        {
            return true;
        }

        // Pattern matching against a non-null type: e.g., if (maxDelay is TimeSpan maxDelayValue)
        foreach (var isPattern in condition.DescendantNodesAndSelf().OfType<IsPatternExpressionSyntax>())
        {
            if (NormalizeWhitespace(isPattern.Expression.ToString()) == normExpr &&
                isPattern.Pattern is DeclarationPatternSyntax or TypePatternSyntax or RecursivePatternSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsNegativeNullGuard(ExpressionSyntax condition, string exprText)
    {
        var text = NormalizeWhitespace(condition.ToString());
        var normExpr = NormalizeWhitespace(exprText);
        return text.Contains($"!{normExpr}.HasValue", StringComparison.Ordinal) ||
               text.Contains($"{normExpr}.HasValue==false", StringComparison.Ordinal) ||
               text.Contains($"{normExpr}==null", StringComparison.Ordinal) ||
               text.Contains($"null=={normExpr}", StringComparison.Ordinal) ||
               text.Contains($"{normExpr} is null", StringComparison.Ordinal);
    }

    private static bool ExitsControlFlow(StatementSyntax statement) => statement switch
    {
        ReturnStatementSyntax or ThrowStatementSyntax or ContinueStatementSyntax or BreakStatementSyntax => true,
        BlockSyntax block => block.Statements.Count > 0 && ExitsControlFlow(block.Statements.Last()),
        _ => false
    };

    private static string NormalizeWhitespace(string input)
    {
        // Keep single spaces around keywords like "is not null" while collapsing around operators
        return string.Join(" ", input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Replace(" == ", "==")
            .Replace(" != ", "!=")
            .Replace(" . ", ".");
    }
}
