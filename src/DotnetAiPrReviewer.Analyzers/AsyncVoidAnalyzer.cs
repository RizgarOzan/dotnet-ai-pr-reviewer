using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AsyncVoidAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.AsyncVoid);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeMethod, SyntaxKind.MethodDeclaration);
        context.RegisterSyntaxNodeAction(AnalyzeLocalFunction, SyntaxKind.LocalFunctionStatement);
        context.RegisterSyntaxNodeAction(AnalyzeLambda, SyntaxKind.SimpleLambdaExpression, SyntaxKind.ParenthesizedLambdaExpression);
    }

    private static void AnalyzeMethod(SyntaxNodeAnalysisContext context)
    {
        var method = (MethodDeclarationSyntax)context.Node;
        if (!method.Modifiers.Any(SyntaxKind.AsyncKeyword))
            return;

        if (method.ReturnType is not PredefinedTypeSyntax predefined ||
            !predefined.Keyword.IsKind(SyntaxKind.VoidKeyword))
            return;

        if (IsEventHandlerPattern(method.ParameterList.Parameters, context.SemanticModel))
            return;

        var diagnostic = Diagnostic.Create(
            RuleCatalog.AsyncVoid,
            method.Identifier.GetLocation(),
            method.Identifier.Text);
        context.ReportDiagnostic(diagnostic);
    }

    private static void AnalyzeLocalFunction(SyntaxNodeAnalysisContext context)
    {
        var localFn = (LocalFunctionStatementSyntax)context.Node;
        if (!localFn.Modifiers.Any(SyntaxKind.AsyncKeyword))
            return;

        if (localFn.ReturnType is not PredefinedTypeSyntax predefined ||
            !predefined.Keyword.IsKind(SyntaxKind.VoidKeyword))
            return;

        if (IsEventHandlerPattern(localFn.ParameterList.Parameters, context.SemanticModel))
            return;

        var diagnostic = Diagnostic.Create(
            RuleCatalog.AsyncVoid,
            localFn.Identifier.GetLocation(),
            localFn.Identifier.Text);
        context.ReportDiagnostic(diagnostic);
    }

    private static void AnalyzeLambda(SyntaxNodeAnalysisContext context)
    {
        var lambda = (LambdaExpressionSyntax)context.Node;
        if (!lambda.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword))
            return;

        var symbol = context.SemanticModel.GetSymbolInfo(lambda, context.CancellationToken).Symbol as IMethodSymbol;
        if (symbol is null || !symbol.ReturnsVoid)
            return;

        var convertedType = context.SemanticModel.GetTypeInfo(lambda, context.CancellationToken).ConvertedType as INamedTypeSymbol;
        if (convertedType is not null && IsEventHandlerDelegate(convertedType))
            return;

        if (symbol.Parameters.Length == 2 && IsEventArgsType(symbol.Parameters[1].Type))
            return;

        var diagnostic = Diagnostic.Create(
            RuleCatalog.AsyncVoid,
            lambda.AsyncKeyword.GetLocation(),
            "<lambda>");
        context.ReportDiagnostic(diagnostic);
    }

    private static bool IsEventHandlerPattern(SeparatedSyntaxList<ParameterSyntax> parameters, SemanticModel semanticModel)
    {
        if (parameters.Count != 2)
            return false;

        var secondParamType = parameters[1].Type;
        if (secondParamType is null)
            return false;

        var typeName = secondParamType.ToString();
        if (typeName.EndsWith("EventArgs", StringComparison.Ordinal))
            return true;

        var typeSymbol = semanticModel.GetTypeInfo(secondParamType).Type;
        return typeSymbol is not null && IsEventArgsType(typeSymbol);
    }

    private static bool IsEventArgsType(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Name == "EventArgs" &&
                (current.ContainingNamespace?.ToDisplayString() == "System" || current.Name.EndsWith("EventArgs", StringComparison.Ordinal)))
            {
                return true;
            }
        }
        return type.Name.EndsWith("EventArgs", StringComparison.Ordinal);
    }

    private static bool IsEventHandlerDelegate(INamedTypeSymbol delegateType)
    {
        if (delegateType.Name.EndsWith("EventHandler", StringComparison.Ordinal))
            return true;

        var invoke = delegateType.DelegateInvokeMethod;
        return invoke is not null && invoke.Parameters.Length == 2 && IsEventArgsType(invoke.Parameters[1].Type);
    }
}
