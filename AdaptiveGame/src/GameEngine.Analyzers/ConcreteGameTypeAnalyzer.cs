using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GameEngine.Analyzers;

/// <summary>
/// GE0001: ядро движка не должно проверять конкретный игровой тип
/// (<c>x is Ship</c>, <c>x as Ship</c>, <c>(Ship)x</c>, <c>typeof(Ship)</c>,
/// <c>x.GetType() == typeof(Ship)</c>). Нарушение NFR-01 и NFR-04.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ConcreteGameTypeAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "GE0001";

    /// <summary>Ключ .editorconfig для переопределения списка запрещённых имён типов.</summary>
    public const string BannedTypesOptionKey = "gameengine_banned_game_types";

    internal static readonly ImmutableArray<string> DefaultBannedGameTypes = ImmutableArray.Create(
        "Ship",
        "Starship",
        "Tank",
        "Knight",
        "Meteor",
        "FuelTruck",
        "Projectile",
        "ChessPiece");

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Конкретный игровой тип в ядре движка",
        "Ядро движка не должно проверять конкретный игровой тип '{0}': используйте порт или интерфейс из GameEngine.Abstractions (NFR-01, NFR-04)",
        "GameEngine.SOLID",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Запрещает is/as/приведение/typeof/сравнение GetType() с конкретными игровыми типами (Ship, Starship, Tank, Knight, Meteor, FuelTruck, Projectile, ChessPiece) в ядре движка. Конкретная игра описывается DSL и policy-библиотекой, а не кодом ядра.",
        helpLinkUri: HelpLinks.Ge0001);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startContext =>
        {
            var cache = new ConcurrentDictionary<SyntaxTree, ImmutableHashSet<string>>();
            void Register<T>(Func<T, SyntaxNode?> select, params SyntaxKind[] kinds) where T : SyntaxNode
            {
                startContext.RegisterSyntaxNodeAction(context =>
                {
                    var checkedType = select((T)context.Node);
                    _ = checkedType is not null
                        && AnalyzerGate.IsCoreEngineNamespace(AnalyzerGate.GetEnclosingNamespace(
                            context.ContainingSymbol, context.Node))
                        && AnalyzerGate.Once(() =>
                        {
                            var banned = cache.GetOrAdd(
                                context.Node.SyntaxTree,
                                tree => ResolveBannedTypes(startContext.Options, tree));
                            Analyze(context, checkedType!, banned);
                        });
                }, kinds);
            }

            Register<BinaryExpressionSyntax>(node => node.Right, SyntaxKind.IsExpression, SyntaxKind.AsExpression);
            Register<CastExpressionSyntax>(node => node.Type, SyntaxKind.CastExpression);
            Register<TypeOfExpressionSyntax>(node => node.Type, SyntaxKind.TypeOfExpression);
            Register<DeclarationPatternSyntax>(node => node.Type, SyntaxKind.DeclarationPattern);
            Register<TypePatternSyntax>(node => node.Type, SyntaxKind.TypePattern);
            Register<RecursivePatternSyntax>(node => node.Type, SyntaxKind.RecursivePattern);
            // "x is not Ship" and "case Ship:" can be constant patterns.
            Register<ConstantPatternSyntax>(node => node.Expression, SyntaxKind.ConstantPattern);
        });
    }

    private static void Analyze(
        SyntaxNodeAnalysisContext context, SyntaxNode checkedType, ImmutableHashSet<string> banned)
    {
        // Первый запрещённый тип — единственная диагностика на узел (Take(1)).
        foreach (var name in checkedType.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                     .Where(candidate => banned.Contains(candidate.Identifier.ValueText))
                     .Take(1))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule, name.Identifier.GetLocation(), name.Identifier.ValueText));
        }
    }

    private static ImmutableHashSet<string> ResolveBannedTypes(AnalyzerOptions options, SyntaxTree tree)
    {
        var provider = options?.AnalyzerConfigOptionsProvider;
        return provider is not null &&
               provider.GetOptions(tree).TryGetValue(BannedTypesOptionKey, out var raw) &&
               !string.IsNullOrWhiteSpace(raw)
            ? ImmutableHashSet.CreateRange(raw
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length != 0))
            : ImmutableHashSet.CreateRange(DefaultBannedGameTypes);
    }
}
