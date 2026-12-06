using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EmptyCatchBlockAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.EmptyCatchBlock);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeCatchClause, SyntaxKind.CatchClause);
    }

    private static void AnalyzeCatchClause(SyntaxNodeAnalysisContext context)
    {
        var catchClause = (CatchClauseSyntax)context.Node;
        if (catchClause.Block.Statements.Count > 0)
            return;

        // C# exception-filter idiom: catch (Exception ex) when (Log(ex)) { }
        if (catchClause.Filter is not null)
            return;

        // If developer left an explicit explanatory comment inside the catch block, respect it
        if (HasCommentInsideBlock(catchClause.Block))
            return;

        var catchTarget = catchClause.Declaration is null
            ? "bare catch"
            : $"catch ({catchClause.Declaration.Type})";

        context.ReportDiagnostic(Diagnostic.Create(
            RuleCatalog.EmptyCatchBlock,
            catchClause.CatchKeyword.GetLocation(),
            catchTarget));
    }

    private static bool HasCommentInsideBlock(BlockSyntax block)
    {
        var openBraceTrivia = block.OpenBraceToken.TrailingTrivia;
        var closeBraceTrivia = block.CloseBraceToken.LeadingTrivia;

        return ContainsComment(openBraceTrivia) || ContainsComment(closeBraceTrivia);
    }

    private static bool ContainsComment(SyntaxTriviaList triviaList)
    {
        foreach (var trivia in triviaList)
        {
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
                trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                return true;
            }
        }
        return false;
    }
}
