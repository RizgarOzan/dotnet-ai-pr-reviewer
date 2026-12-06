using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SqlInjectionRiskAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> SqlCommandTypes = new(StringComparer.Ordinal)
    {
        "SqlCommand", "NpgsqlCommand", "MySqlCommand", "SqliteCommand", "OracleCommand", "OleDbCommand", "OdbcCommand"
    };

    private static readonly HashSet<string> RawSqlMethods = new(StringComparer.Ordinal)
    {
        "FromSqlRaw", "ExecuteSqlRaw", "ExecuteSqlRawAsync"
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.SqlInjectionRisk);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeAssignment, SyntaxKind.SimpleAssignmentExpression);
        context.RegisterSyntaxNodeAction(AnalyzeInvocation, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeObjectCreation, SyntaxKind.ObjectCreationExpression);
    }

    private static void AnalyzeAssignment(SyntaxNodeAnalysisContext context)
    {
        var assignment = (AssignmentExpressionSyntax)context.Node;
        if (assignment.Left is not MemberAccessExpressionSyntax ma ||
            ma.Name.Identifier.Text != "CommandText")
        {
            return;
        }

        if (IsDynamicStringExpression(assignment.Right, context.SemanticModel, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                RuleCatalog.SqlInjectionRisk,
                assignment.Right.GetLocation(),
                "CommandText"));
        }
    }

    private static void AnalyzeInvocation(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        var methodName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            IdentifierNameSyntax id => id.Identifier.Text,
            _ => null
        };

        if (methodName is null || !RawSqlMethods.Contains(methodName))
            return;

        if (invocation.ArgumentList.Arguments.Count == 0)
            return;

        var firstArg = invocation.ArgumentList.Arguments[0].Expression;
        if (IsDynamicStringExpression(firstArg, context.SemanticModel, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                RuleCatalog.SqlInjectionRisk,
                firstArg.GetLocation(),
                methodName));
        }
    }

    private static void AnalyzeObjectCreation(SyntaxNodeAnalysisContext context)
    {
        var creation = (ObjectCreationExpressionSyntax)context.Node;
        var typeName = creation.Type switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            QualifiedNameSyntax q => q.Right.Identifier.Text,
            _ => creation.Type.ToString()
        };

        if (!SqlCommandTypes.Contains(typeName))
            return;

        if (creation.ArgumentList is null || creation.ArgumentList.Arguments.Count == 0)
            return;

        var firstArg = creation.ArgumentList.Arguments[0].Expression;
        if (IsDynamicStringExpression(firstArg, context.SemanticModel, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                RuleCatalog.SqlInjectionRisk,
                firstArg.GetLocation(),
                typeName));
        }
    }

    private static bool IsDynamicStringExpression(ExpressionSyntax expr, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        // Constant expressions are safe at compile time
        var constVal = semanticModel.GetConstantValue(expr, cancellationToken);
        if (constVal.HasValue)
            return false;

        if (expr is InterpolatedStringExpressionSyntax interpolated)
        {
            return interpolated.Contents.OfType<InterpolationSyntax>().Any(interp =>
                !semanticModel.GetConstantValue(interp.Expression, cancellationToken).HasValue);
        }

        if (expr is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.AddExpression))
        {
            return ContainsNonConstantOperand(binary, semanticModel, cancellationToken);
        }

        if (expr is InvocationExpressionSyntax inv &&
            inv.Expression is MemberAccessExpressionSyntax ma &&
            ma.Name.Identifier.Text == "Format" &&
            ma.Expression.ToString() is "string" or "String" or "System.String")
        {
            return true;
        }

        return false;
    }

    private static bool ContainsNonConstantOperand(BinaryExpressionSyntax binary, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        var leftNonConst = binary.Left is BinaryExpressionSyntax leftBin && leftBin.IsKind(SyntaxKind.AddExpression)
            ? ContainsNonConstantOperand(leftBin, semanticModel, cancellationToken)
            : !semanticModel.GetConstantValue(binary.Left, cancellationToken).HasValue;

        var rightNonConst = binary.Right is BinaryExpressionSyntax rightBin && rightBin.IsKind(SyntaxKind.AddExpression)
            ? ContainsNonConstantOperand(rightBin, semanticModel, cancellationToken)
            : !semanticModel.GetConstantValue(binary.Right, cancellationToken).HasValue;

        return leftNonConst || rightNonConst;
    }
}
