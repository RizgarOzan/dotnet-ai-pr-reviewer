using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SyncOverAsyncAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.SyncOverAsync);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeMemberAccess, SyntaxKind.SimpleMemberAccessExpression);
    }

    private static void AnalyzeMemberAccess(SyntaxNodeAnalysisContext context)
    {
        var memberAccess = (MemberAccessExpressionSyntax)context.Node;
        var memberName = memberAccess.Name.Identifier.Text;

        if (memberName == "Result")
        {
            var receiverType = context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
            if (!IsTaskLikeType(receiverType))
                return;

            // Skip intentional fast-path when guarded by IsCompleted / IsCompletedSuccessfully
            if (IsGuardedByTaskCompletionCheck(memberAccess))
                return;

            context.ReportDiagnostic(Diagnostic.Create(
                RuleCatalog.SyncOverAsync,
                memberAccess.Name.GetLocation(),
                ".Result"));
        }
        else if (memberName == "Wait" && memberAccess.Parent is InvocationExpressionSyntax)
        {
            var receiverType = context.SemanticModel.GetTypeInfo(memberAccess.Expression, context.CancellationToken).Type;
            if (!IsTaskLikeType(receiverType))
                return;

            context.ReportDiagnostic(Diagnostic.Create(
                RuleCatalog.SyncOverAsync,
                memberAccess.Name.GetLocation(),
                ".Wait()"));
        }
        else if (memberName == "GetResult" &&
                 memberAccess.Parent is InvocationExpressionSyntax &&
                 memberAccess.Expression is InvocationExpressionSyntax getAwaiterCall &&
                 getAwaiterCall.Expression is MemberAccessExpressionSyntax getAwaiterAccess &&
                 getAwaiterAccess.Name.Identifier.Text == "GetAwaiter")
        {
            var receiverType = context.SemanticModel.GetTypeInfo(getAwaiterAccess.Expression, context.CancellationToken).Type;
            if (IsTaskLikeType(receiverType) || IsConfiguredTaskAwaitable(receiverType))
            {
                if (IsGuardedByTaskCompletionCheck(memberAccess))
                    return;

                context.ReportDiagnostic(Diagnostic.Create(
                    RuleCatalog.SyncOverAsync,
                    memberAccess.Name.GetLocation(),
                    ".GetAwaiter().GetResult()"));
            }
        }
    }

    private static bool IsTaskLikeType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
            return false;

        var ns = type.ContainingNamespace?.ToDisplayString();
        return ns == "System.Threading.Tasks" && type.Name is "Task" or "ValueTask";
    }

    private static bool IsConfiguredTaskAwaitable(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
            return false;

        var ns = type.ContainingNamespace?.ToDisplayString();
        return ns == "System.Runtime.CompilerServices" &&
               type.Name is "ConfiguredTaskAwaitable" or "ConfiguredValueTaskAwaitable";
    }

    private static bool IsGuardedByTaskCompletionCheck(SyntaxNode node)
    {
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is IfStatementSyntax ifStmt && ifStmt.Statement.Span.Contains(node.Span))
            {
                var condText = ifStmt.Condition.ToString();
                if (condText.Contains("IsCompleted", StringComparison.Ordinal))
                    return true;
            }

            if (ancestor is ConditionalExpressionSyntax cond && cond.WhenTrue.Span.Contains(node.Span))
            {
                var condText = cond.Condition.ToString();
                if (condText.Contains("IsCompleted", StringComparison.Ordinal))
                    return true;
            }

            if (ancestor is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or LambdaExpressionSyntax)
                break;
        }
        return false;
    }
}
