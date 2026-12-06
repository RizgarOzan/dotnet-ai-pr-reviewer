using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StringConcatInLoopAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.StringConcatInLoop);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeAssignment, SyntaxKind.AddAssignmentExpression);
    }

    private static void AnalyzeAssignment(SyntaxNodeAnalysisContext context)
    {
        var assignment = (AssignmentExpressionSyntax)context.Node;

        var enclosingLoop = FindEnclosingLoop(assignment);
        if (enclosingLoop is null)
            return;

        var lhsType = context.SemanticModel.GetTypeInfo(assignment.Left, context.CancellationToken).Type;
        if (lhsType is null || lhsType.SpecialType != SpecialType.System_String)
            return;

        // Only flag if the variable is declared outside the loop (accumulating across iterations)
        var symbol = context.SemanticModel.GetSymbolInfo(assignment.Left, context.CancellationToken).Symbol;
        if (symbol is ILocalSymbol local)
        {
            var declSyntax = local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(context.CancellationToken);
            if (declSyntax is not null && enclosingLoop.Span.Contains(declSyntax.Span))
                return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            RuleCatalog.StringConcatInLoop,
            assignment.GetLocation(),
            assignment.Left.ToString()));
    }

    private static SyntaxNode? FindEnclosingLoop(SyntaxNode node)
    {
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
                return ancestor;

            // Stop at lambda / local function / method boundaries
            if (ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax)
                return null;
        }
        return null;
    }
}
