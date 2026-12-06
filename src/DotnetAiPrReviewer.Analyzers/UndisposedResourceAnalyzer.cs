using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UndisposedResourceAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> WellKnownDisposableTypeNames = new(StringComparer.Ordinal)
    {
        "FileStream", "StreamReader", "StreamWriter", "BinaryReader", "BinaryWriter",
        "BufferedStream", "CryptoStream", "GZipStream", "DeflateStream", "BrotliStream",
        "SqlConnection", "SqlCommand", "SqlDataReader", "SqlTransaction",
        "NpgsqlConnection", "NpgsqlCommand", "MySqlConnection", "SqliteConnection",
        "DbConnection", "DbCommand", "DbDataReader",
        "HttpRequestMessage", "HttpResponseMessage", "HttpClientHandler", "SocketsHttpHandler",
        "CancellationTokenSource", "SemaphoreSlim", "ManualResetEventSlim", "ManualResetEvent",
        "AutoResetEvent", "Mutex", "ReaderWriterLockSlim", "Timer",
        "Socket", "TcpClient", "TcpListener", "UdpClient", "NetworkStream",
        "ZipArchive", "JsonDocument", "Process", "SHA256", "SHA512", "Aes", "RSA", "X509Certificate2"
    };

    private static readonly HashSet<string> SafeToSkipDisposableTypes = new(StringComparer.Ordinal)
    {
        "System.Threading.Tasks.Task",
        "System.Threading.Tasks.Task<TResult>",
        "System.IO.MemoryStream",
        "System.IO.StringReader",
        "System.IO.StringWriter"
    };

    private static readonly HashSet<string> KnownDisposableFactoryMethods = new(StringComparer.Ordinal)
    {
        "OpenRead", "OpenWrite", "OpenText", "CreateText", "CreateCommand",
        "ExecuteReader", "ExecuteReaderAsync", "CreateLinkedTokenSource",
        "GetStreamAsync", "ReadAsStreamAsync"
    };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RuleCatalog.UndisposedResource);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeLocalDeclaration, SyntaxKind.LocalDeclarationStatement);
    }

    private static void AnalyzeLocalDeclaration(SyntaxNodeAnalysisContext context)
    {
        var localDecl = (LocalDeclarationStatementSyntax)context.Node;

        // Already managed via 'using var ...' or 'await using var ...'
        if (localDecl.UsingKeyword.IsKind(SyntaxKind.UsingKeyword))
            return;

        // Managed via 'using (var x = ...)'
        if (localDecl.Parent is UsingStatementSyntax)
            return;

        var enclosingScope = FindEnclosingExecutableBody(localDecl);
        if (enclosingScope is null)
            return;

        foreach (var variable in localDecl.Declaration.Variables)
        {
            if (variable.Initializer is null)
                continue;

            var initExpr = UnwrapExpression(variable.Initializer.Value);
            if (!CreatesOwnedDisposable(initExpr, context.SemanticModel, context.CancellationToken, out var typeDisplayName))
                continue;

            // Avoid double-reporting HttpClient (DPR002 handles HttpClient specifically)
            if (typeDisplayName is "HttpClient" or "System.Net.Http.HttpClient")
                continue;

            var varName = variable.Identifier.Text;
            if (IsDisposedOrOwnershipTransferred(varName, localDecl, enclosingScope))
                continue;

            context.ReportDiagnostic(Diagnostic.Create(
                RuleCatalog.UndisposedResource,
                variable.Identifier.GetLocation(),
                varName,
                typeDisplayName));
        }
    }

    private static ExpressionSyntax UnwrapExpression(ExpressionSyntax expr)
    {
        while (expr is AwaitExpressionSyntax awaitExpr)
            expr = awaitExpr.Expression;
        return expr;
    }

    private static bool CreatesOwnedDisposable(
        ExpressionSyntax expression,
        SemanticModel semanticModel,
        CancellationToken cancellationToken,
        out string typeDisplayName)
    {
        typeDisplayName = string.Empty;

        var isCreation = expression is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax;
        var isFactoryCall = expression is InvocationExpressionSyntax inv && IsKnownFactoryCall(inv);

        if (!isCreation && !isFactoryCall)
            return false;

        var typeInfo = semanticModel.GetTypeInfo(expression, cancellationToken);
        var type = typeInfo.Type ?? typeInfo.ConvertedType;

        if (type is not null && type.TypeKind != TypeKind.Error)
        {
            var fullName = type.OriginalDefinition.ToDisplayString();
            if (SafeToSkipDisposableTypes.Contains(fullName) ||
                fullName.StartsWith("System.Threading.Tasks.Task", StringComparison.Ordinal))
            {
                return false;
            }

            if (ImplementsDisposable(type))
            {
                typeDisplayName = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                return true;
            }

            return false;
        }

        // Syntax fallback when external NuGet references are absent
        if (expression is ObjectCreationExpressionSyntax creation)
        {
            var simpleName = ExtractSimpleTypeName(creation.Type);
            if (WellKnownDisposableTypeNames.Contains(simpleName))
            {
                typeDisplayName = simpleName;
                return true;
            }
        }

        return false;
    }

    private static bool IsKnownFactoryCall(InvocationExpressionSyntax invocation)
    {
        var methodName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            IdentifierNameSyntax id => id.Identifier.Text,
            _ => null
        };

        if (methodName is null)
            return false;

        if (KnownDisposableFactoryMethods.Contains(methodName))
            return true;

        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            var receiver = memberAccess.Expression.ToString();
            if ((receiver is "File" or "System.IO.File") && methodName is "Open" or "Create")
                return true;
            if ((receiver is "JsonDocument" or "System.Text.Json.JsonDocument") && methodName is "Parse" or "ParseAsync")
                return true;
            if ((receiver is "SHA256" or "SHA512" or "Aes" or "RSA") && methodName == "Create")
                return true;
        }

        return false;
    }

    private static bool ImplementsDisposable(ITypeSymbol type)
    {
        if (IsDisposableInterface(type))
            return true;

        foreach (var iface in type.AllInterfaces)
        {
            if (IsDisposableInterface(iface))
                return true;
        }

        return false;
    }

    private static bool IsDisposableInterface(ITypeSymbol symbol)
    {
        var ns = symbol.ContainingNamespace?.ToDisplayString();
        return ns == "System" && symbol.Name is "IDisposable" or "IAsyncDisposable";
    }

    private static string ExtractSimpleTypeName(TypeSyntax typeSyntax) => typeSyntax switch
    {
        IdentifierNameSyntax id => id.Identifier.Text,
        QualifiedNameSyntax q => q.Right.Identifier.Text,
        GenericNameSyntax g => g.Identifier.Text,
        _ => typeSyntax.ToString()
    };

    private static SyntaxNode? FindEnclosingExecutableBody(SyntaxNode node)
    {
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or
                AccessorDeclarationSyntax or AnonymousFunctionExpressionSyntax or GlobalStatementSyntax)
            {
                return ancestor;
            }
        }
        return node.Ancestors().OfType<BlockSyntax>().LastOrDefault();
    }

    private static bool IsDisposedOrOwnershipTransferred(string varName, LocalDeclarationStatementSyntax declaration, SyntaxNode scope)
    {
        var declSpanEnd = declaration.Span.End;

        foreach (var node in scope.DescendantNodes())
        {
            if (node.SpanStart < declSpanEnd)
                continue;

            switch (node)
            {
                // using (x) { ... }
                case UsingStatementSyntax usingStmt when usingStmt.Expression is IdentifierNameSyntax id && id.Identifier.Text == varName:
                    return true;

                // x.Dispose(), x.DisposeAsync(), x.Close()
                case InvocationExpressionSyntax inv when IsDisposeInvocationOn(inv, varName):
                    return true;

                // x?.Dispose() or x?.DisposeAsync()
                case ConditionalAccessExpressionSyntax cond when cond.Expression is IdentifierNameSyntax id &&
                    id.Identifier.Text == varName &&
                    cond.WhenNotNull.ToString().Contains("Dispose", StringComparison.Ordinal):
                    return true;

                // return x; or yield return x;
                case ReturnStatementSyntax ret when ReferencesIdentifierDirectly(ret.Expression, varName):
                    return true;
                case YieldStatementSyntax yieldStmt when ReferencesIdentifierDirectly(yieldStmt.Expression, varName):
                    return true;

                // _field = x; or Prop = x; or arr[i] = x;
                case AssignmentExpressionSyntax assign when ReferencesIdentifierDirectly(assign.Right, varName):
                    return true;

                // Ownership transfer to wrapper constructor (e.g., new StreamReader(stream)) or collection/method
                case ArgumentSyntax arg when ReferencesIdentifierDirectly(arg.Expression, varName):
                    if (arg.Parent?.Parent is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax)
                        return true;
                    if (arg.Parent?.Parent is InvocationExpressionSyntax call && IsOwnershipTransferCall(call))
                        return true;
                    break;

                // Object initializer: new Result { Stream = x }
                case InitializerExpressionSyntax init when init.Expressions.Any(e => ReferencesIdentifierDirectly(e, varName)):
                    return true;

                // Tuple return: return (x, other);
                case TupleExpressionSyntax tuple when tuple.Arguments.Any(a => ReferencesIdentifierDirectly(a.Expression, varName)):
                    if (tuple.Ancestors().Any(a => a is ReturnStatementSyntax or ArrowExpressionClauseSyntax))
                        return true;
                    break;
            }
        }

        return false;
    }

    private static bool IsDisposeInvocationOn(InvocationExpressionSyntax inv, string varName)
    {
        if (inv.Expression is MemberAccessExpressionSyntax ma &&
            ma.Expression is IdentifierNameSyntax id &&
            id.Identifier.Text == varName)
        {
            var name = ma.Name.Identifier.Text;
            return name is "Dispose" or "DisposeAsync" or "Close";
        }
        return false;
    }

    private static bool IsOwnershipTransferCall(InvocationExpressionSyntax call)
    {
        var methodName = call.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            IdentifierNameSyntax id => id.Identifier.Text,
            _ => string.Empty
        };

        return methodName is "Add" or "AddRange" or "Enqueue" or "Push" or "Register" or
               "RegisterForDispose" or "RegisterForDisposeAsync" or "TryAdd" or "Set" or
               "FromResult" or "Dispose" or "DisposeAsync";
    }

    private static bool ReferencesIdentifierDirectly(ExpressionSyntax? expr, string varName)
    {
        if (expr is null)
            return false;

        return expr switch
        {
            IdentifierNameSyntax id => id.Identifier.Text == varName,
            CastExpressionSyntax cast => ReferencesIdentifierDirectly(cast.Expression, varName),
            ParenthesizedExpressionSyntax paren => ReferencesIdentifierDirectly(paren.Expression, varName),
            ConditionalExpressionSyntax cond => ReferencesIdentifierDirectly(cond.WhenTrue, varName) || ReferencesIdentifierDirectly(cond.WhenFalse, varName),
            BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.CoalesceExpression) =>
                ReferencesIdentifierDirectly(bin.Left, varName) || ReferencesIdentifierDirectly(bin.Right, varName),
            _ => false
        };
    }
}
