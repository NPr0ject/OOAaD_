using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GameEngine.Analyzers;

/// <summary>
/// GE0004: команды не должны обращаться к статическому <c>GameEngine.IoC.GameIoC</c>.
/// Зависимости приходят через GameCommandContext (ICommandResolver/IScope) — DIP.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StaticGameIoCUsageAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "GE0004";

    internal const string GameIoCTypeName = "GameEngine.IoC.GameIoC";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Статический GameIoC в командах",
        "Команда не должна обращаться к статическому GameEngine.IoC.GameIoC: получите ICommandResolver или IScope через GameCommandContext (DIP, NFR-03)",
        "GameEngine.SOLID",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Код в namespace GameEngine.Commands.* резолвит зависимости через контекст команды, а не через статический сервис-локатор GameIoC. Это нарушение DIP.",
        helpLinkUri: HelpLinks.Ge0004);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        void Register<T>(SyntaxKind kind, Func<T, bool> candidate, Func<SemanticModel, T, bool> usesIoC)
            where T : SyntaxNode
        {
            context.RegisterSyntaxNodeAction(analysis =>
            {
                var node = (T)analysis.Node;
                if (candidate(node) &&
                    AnalyzerGate.IsCommandsNamespace(AnalyzerGate.GetEnclosingNamespace(analysis.ContainingSymbol, node)) &&
                    usesIoC(analysis.SemanticModel, node))
                {
                    analysis.ReportDiagnostic(Diagnostic.Create(Rule, node.GetLocation()));
                }
            }, kind);
        }

        Register<UsingDirectiveSyntax>(SyntaxKind.UsingDirective,
            directive => directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword), ImportsGameIoC);
        Register<MemberAccessExpressionSyntax>(SyntaxKind.SimpleMemberAccessExpression,
            _ => true, AccessesGameIoC);
        Register<IdentifierNameSyntax>(SyntaxKind.IdentifierName,
            name => name.Parent is not (MemberAccessExpressionSyntax or QualifiedNameSyntax),
            (model, name) => model.GetSymbolInfo(name).Symbol is INamedTypeSymbol type && IsGameIoSymbol(type));
    }

    private static bool ImportsGameIoC(SemanticModel model, UsingDirectiveSyntax directive)
    {
        if (directive.Name is not { } name)
        {
            return false;
        }

        return model.GetSymbolInfo(name).Symbol is INamedTypeSymbol type
            ? IsGameIoSymbol(type)
            : string.Equals(AnalyzerGate.StripGlobalAlias(name.ToString()), GameIoCTypeName, StringComparison.Ordinal);
    }

    private static bool AccessesGameIoC(SemanticModel model, MemberAccessExpressionSyntax access)
    {
        var symbol = model.GetSymbolInfo(access).Symbol;
        // Код без ссылки на GameEngine.IoC проверяем по тексту.
        return (symbol?.ContainingType is INamedTypeSymbol type && IsGameIoSymbol(type)) ||
               (IsUnresolved(symbol) && LooksLikeGameIoCReceiver(access.Expression));
    }

    private static bool IsGameIoSymbol(INamedTypeSymbol type)
        => string.Equals(type.ToDisplayString(), GameIoCTypeName, StringComparison.Ordinal);

    private static bool IsUnresolved(ISymbol? symbol)
        => symbol is null ||
           symbol.Kind == SymbolKind.ErrorType ||
           symbol.ContainingType is IErrorTypeSymbol;

    private static bool LooksLikeGameIoCReceiver(ExpressionSyntax expression)
    {
        var text = expression.ToString();
        return string.Equals(text, "GameIoC", StringComparison.Ordinal) ||
               text.EndsWith(".GameIoC", StringComparison.Ordinal);
    }
}
