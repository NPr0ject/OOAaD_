using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
            var bannedTypes = new Func<SyntaxTree, ImmutableHashSet<string>>(
                tree => cache.GetOrAdd(tree, t => ResolveBannedTypes(startContext.Options, t)));

            startContext.RegisterSyntaxNodeAction(
                nodeContext => Analyze(nodeContext, bannedTypes(nodeContext.Node.SyntaxTree)),
                SyntaxKind.IsExpression,
                SyntaxKind.AsExpression,
                SyntaxKind.CastExpression,
                SyntaxKind.TypeOfExpression,
                SyntaxKind.DeclarationPattern,
                SyntaxKind.TypePattern,
                SyntaxKind.ConstantPattern,
                SyntaxKind.RecursivePattern);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context, ImmutableHashSet<string> bannedTypes)
    {
        var namespaceName = AnalyzerGate.GetEnclosingNamespace(context.ContainingSymbol, context.Node);
        if (!AnalyzerGate.IsCoreEngineNamespace(namespaceName))
        {
            return;
        }

        SyntaxToken identifier = default(SyntaxToken);
        var found = GetCheckedTypes(context.Node)
            .Any(type => TryFindBannedIdentifier(type, bannedTypes, out identifier));

        if (!found)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            identifier.GetLocation(),
            identifier.ValueText));
    }

    /// <summary>Узлы, имена типов внутри которых проверяет правило.</summary>
    private static IEnumerable<SyntaxNode> GetCheckedTypes(SyntaxNode node)
    {
        if (node is BinaryExpressionSyntax binary &&
            (binary.IsKind(SyntaxKind.IsExpression) || binary.IsKind(SyntaxKind.AsExpression)))
        {
            return binary.Right is null ? Array.Empty<SyntaxNode>() : new SyntaxNode[] { binary.Right };
        }

        if (node is CastExpressionSyntax cast)
        {
            return new SyntaxNode[] { cast.Type };
        }

        if (node is TypeOfExpressionSyntax typeOf)
        {
            return new SyntaxNode[] { typeOf.Type };
        }

        if (node is DeclarationPatternSyntax declaration)
        {
            return new SyntaxNode[] { declaration.Type };
        }

        if (node is TypePatternSyntax typePattern)
        {
            return new SyntaxNode[] { typePattern.Type };
        }

        // `x is not Ship` и `case Ship:` могут разбираться как constant pattern.
        if (node is ConstantPatternSyntax constant)
        {
            return new SyntaxNode[] { constant.Expression };
        }

        if (node is RecursivePatternSyntax recursive && recursive.Type is not null)
        {
            return new SyntaxNode[] { recursive.Type };
        }

        return Array.Empty<SyntaxNode>();
    }

    private static bool TryFindBannedIdentifier(
        SyntaxNode node,
        ImmutableHashSet<string> bannedTypes,
        out SyntaxToken identifier)
    {
        foreach (var name in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (bannedTypes.Contains(name.Identifier.ValueText))
            {
                identifier = name.Identifier;
                return true;
            }
        }

        identifier = default(SyntaxToken);
        return false;
    }

    private static ImmutableHashSet<string> ResolveBannedTypes(AnalyzerOptions options, SyntaxTree tree)
    {
        var provider = options?.AnalyzerConfigOptionsProvider;
        if (provider is not null &&
            provider.GetOptions(tree).TryGetValue(BannedTypesOptionKey, out var raw) &&
            !string.IsNullOrWhiteSpace(raw))
        {
            var custom = raw
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length != 0);

            return ImmutableHashSet.CreateRange(custom);
        }

        return ImmutableHashSet.CreateRange(DefaultBannedGameTypes);
    }
}
