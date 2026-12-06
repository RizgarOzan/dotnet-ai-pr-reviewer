using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HttpClientInstantiationAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.HttpClientInstantiation);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(
            AnalyzeObjectCreation,
            SyntaxKind.ObjectCreationExpression,
            SyntaxKind.ImplicitObjectCreationExpression);
    }

    private static void AnalyzeObjectCreation(SyntaxNodeAnalysisContext context)
    {
        var node = context.Node;
        if (!IsHttpClientCreation(node, context.SemanticModel, context.CancellationToken))
            return;

        // Allow intentional static singleton initialization (e.g., static readonly HttpClient s_client = new HttpClient(...);)
        if (IsAssignedToStaticMember(node))
            return;

        var insideUsing = IsInsideUsing(node);
        var detail = insideUsing
            ? "inside a 'using' block/declaration"
            : "as a per-call/instance object";

        context.ReportDiagnostic(Diagnostic.Create(
            RuleCatalog.HttpClientInstantiation,
            node.GetLocation(),
            detail));
    }

    private static bool IsHttpClientCreation(SyntaxNode node, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        var typeInfo = semanticModel.GetTypeInfo(node, cancellationToken);
        var type = typeInfo.Type ?? typeInfo.ConvertedType;

        if (type is not null && type.TypeKind != TypeKind.Error)
        {
            return type.Name == "HttpClient" &&
                   type.ContainingNamespace?.ToDisplayString() == "System.Net.Http";
        }

        if (node is ObjectCreationExpressionSyntax creation)
        {
            var typeText = creation.Type.ToString();
            return typeText is "HttpClient" or "System.Net.Http.HttpClient" or "global::System.Net.Http.HttpClient";
        }

        return false;
    }

    private static bool IsAssignedToStaticMember(SyntaxNode node)
    {
        var current = node.Parent;
        while (current is not null)
        {
            if (current is FieldDeclarationSyntax field)
                return field.Modifiers.Any(SyntaxKind.StaticKeyword);

            if (current is PropertyDeclarationSyntax prop)
                return prop.Modifiers.Any(SyntaxKind.StaticKeyword);

            if (current is AssignmentExpressionSyntax assignment)
            {
                // If inside a static constructor assigning to a static field
                if (assignment.Ancestors().OfType<ConstructorDeclarationSyntax>()
                    .FirstOrDefault()?.Modifiers.Any(SyntaxKind.StaticKeyword) == true)
                {
                    return true;
                }
            }

            if (current is MethodDeclarationSyntax or LocalFunctionStatementSyntax or LambdaExpressionSyntax)
                return false;

            current = current.Parent;
        }
        return false;
    }

    private static bool IsInsideUsing(SyntaxNode node)
    {
        if (node.Parent is UsingStatementSyntax)
            return true;

        var localDecl = node.Ancestors().OfType<LocalDeclarationStatementSyntax>().FirstOrDefault();
        if (localDecl is not null && localDecl.UsingKeyword.IsKind(SyntaxKind.UsingKeyword))
            return true;

        var varDecl = node.Ancestors().OfType<VariableDeclarationSyntax>().FirstOrDefault();
        if (varDecl?.Parent is UsingStatementSyntax)
            return true;

        return false;
    }
}
