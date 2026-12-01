using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GameEngine.Analyzers;

/// <summary>
/// GE0002: проекты ядра (Abstractions, Commands, Runtime, Adapters, IoC) не должны
/// ссылаться на GameEngine.Dsl. Правило срабатывает на <c>using GameEngine.Dsl...</c>
/// внутри этих namespace'ов; полноценная проверка ссылок на проект — в arch-тестах.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DslReferenceAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "GE0002";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Ссылка на GameEngine.Dsl из ядра движка",
        "Namespace '{0}' не должен ссылаться на GameEngine.Dsl: вынесите интеграцию с DSL в отдельный hosting-проект (DIP, NFR-01)",
        "GameEngine.SOLID",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Abstractions, Commands, Runtime, Adapters и IoC не должны зависеть от проекта GameEngine.Dsl. Интеграция DSL с Runtime живёт в отдельном hosting/integration-проекте.",
        helpLinkUri: HelpLinks.Ge0002);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeUsingDirective, SyntaxKind.UsingDirective);
    }

    private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
    {
        var directive = (UsingDirectiveSyntax)context.Node;
        var target = AnalyzerGate.StripGlobalAlias(directive.Name?.ToString());
        if (!AnalyzerGate.IsDslNamespace(target))
        {
            return;
        }

        var namespaceName = AnalyzerGate.GetEnclosingNamespace(context.ContainingSymbol, directive);
        if (!AnalyzerGate.StartsWithAny(namespaceName, AnalyzerGate.NoDslReferenceNamespacePrefixes) ||
            AnalyzerGate.IsTestNamespace(namespaceName))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, directive.GetLocation(), namespaceName));
    }
}
