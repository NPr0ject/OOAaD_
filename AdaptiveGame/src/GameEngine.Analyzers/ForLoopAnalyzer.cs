using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GameEngine.Analyzers;

/// <summary>
/// GE0003: в коде GameEngine.* запрещена инструкция <c>for</c>.
/// Разрешены <c>foreach</c>, <c>while</c>, LINQ. Тестовые проекты исключены.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ForLoopAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "GE0003";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Цикл for в коде движка",
        "Цикл 'for' не используется в коде GameEngine.*: примените LINQ или foreach",
        "GameEngine.SOLID",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Правило предмета: итерации по коллекциям выражаются LINQ или foreach; классический for с индексом запрещён в коде движка (тесты исключены).",
        helpLinkUri: HelpLinks.Ge0003);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeForStatement, SyntaxKind.ForStatement);
    }

    private static void AnalyzeForStatement(SyntaxNodeAnalysisContext context)
    {
        var forStatement = (ForStatementSyntax)context.Node;
        var namespaceName = AnalyzerGate.GetEnclosingNamespace(context.ContainingSymbol, forStatement);
        _ = AnalyzerGate.IsEngineNamespace(namespaceName)
            && AnalyzerGate.Once(() => context.ReportDiagnostic(
                Diagnostic.Create(Rule, forStatement.ForKeyword.GetLocation())));
    }
}
