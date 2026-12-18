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
        context.RegisterSyntaxNodeAction(AnalyzeUsingDirective, SyntaxKind.UsingDirective);
        context.RegisterSyntaxNodeAction(AnalyzeMemberAccess, SyntaxKind.SimpleMemberAccessExpression);
        context.RegisterSyntaxNodeAction(AnalyzeIdentifierName, SyntaxKind.IdentifierName);
    }

    private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
    {
        var directive = (UsingDirectiveSyntax)context.Node;
        if (!directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) || !InCommands(context, directive))
        {
            return;
        }

        var target = AnalyzerGate.StripGlobalAlias(directive.Name?.ToString());
        var symbol = directive.Name is null ? null : context.SemanticModel.GetSymbolInfo(directive.Name).Symbol;
        var isGameIoC = symbol is INamedTypeSymbol namedType
            ? IsGameIoSymbol(namedType)
            : string.Equals(target, GameIoCTypeName, StringComparison.Ordinal);

        if (isGameIoC)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, directive.GetLocation()));
        }
    }

    private static void AnalyzeMemberAccess(SyntaxNodeAnalysisContext context)
    {
        var memberAccess = (MemberAccessExpressionSyntax)context.Node;
        if (!InCommands(context, memberAccess))
        {
            return;
        }

        var symbol = context.SemanticModel.GetSymbolInfo(memberAccess).Symbol;
        if (symbol?.ContainingType is INamedTypeSymbol containingType && IsGameIoSymbol(containingType))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, memberAccess.GetLocation()));
            return;
        }

        // Код может не компилироваться (нет ссылки на GameEngine.IoC): сверяемся по тексту.
        if (IsUnresolved(symbol) && LooksLikeGameIoCReceiver(memberAccess.Expression))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, memberAccess.GetLocation()));
        }
    }

    private static void AnalyzeIdentifierName(SyntaxNodeAnalysisContext context)
    {
        var identifierName = (IdentifierNameSyntax)context.Node;
        if (identifierName.Parent is MemberAccessExpressionSyntax || identifierName.Parent is QualifiedNameSyntax)
        {
            return;
        }

        if (!InCommands(context, identifierName))
        {
            return;
        }

        if (context.SemanticModel.GetSymbolInfo(identifierName).Symbol is INamedTypeSymbol namedType &&
            IsGameIoSymbol(namedType))
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, identifierName.GetLocation()));
        }
    }

    private static bool InCommands(SyntaxNodeAnalysisContext context, SyntaxNode node)
        => AnalyzerGate.IsCommandsNamespace(
            AnalyzerGate.GetEnclosingNamespace(context.ContainingSymbol, node));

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
