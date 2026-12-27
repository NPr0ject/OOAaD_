using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Analyzers;

/// <summary>
/// Общие проверки области действия правил:
/// какой namespace считается «ядром движка», а какой — тестами.
/// </summary>
internal static class AnalyzerGate
{
    /// <summary>Namespace'ы ядра, где запрещены конкретные игровые типы (GE0001).</summary>
    internal static readonly string[] CoreNamespacePrefixes =
    {
        "GameEngine.Abstractions",
        "GameEngine.Commands",
        "GameEngine.Runtime",
        "GameEngine.Adapters",
        "GameEngine.IoC",
        "GameEngine.Dsl",
        "GameEngine.Serialization",
    };

    /// <summary>Проекты, которым запрещено ссылаться на GameEngine.Dsl (GE0002).</summary>
    internal static readonly string[] NoDslReferenceNamespacePrefixes =
    {
        "GameEngine.Abstractions",
        "GameEngine.Commands",
        "GameEngine.Runtime",
        "GameEngine.Adapters",
        "GameEngine.IoC",
    };

    private const string EngineRootNamespace = "GameEngine";
    private const string CommandsRootNamespace = "GameEngine.Commands";
    private const string DslRootNamespace = "GameEngine.Dsl";

    /// <summary>Полное имя namespace, в котором находится узел.</summary>
    internal static string GetEnclosingNamespace(ISymbol? containingSymbol, SyntaxNode node)
    {
        // Для using-директив внутри namespace ContainingSymbol — сам символ namespace.
        var ns = containingSymbol as INamespaceSymbol ?? containingSymbol?.ContainingNamespace;
        if (ns is { IsGlobalNamespace: false } engineNamespace)
        {
            return engineNamespace.ToDisplayString();
        }

        return node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } declaration
            ? GetFullNamespaceName(declaration)
            : GetFileNamespace(node.SyntaxTree);
    }

    // using-директивы обычно стоят выше file-scoped namespace: если в файле
    // ровно одно объявление namespace, считаем его namespace'ом всего файла.
    private static string GetFileNamespace(SyntaxTree tree) =>
        tree.GetRoot() is CompilationUnitSyntax root &&
        root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().ToList() is { Count: 1 } declarations
            ? GetFullNamespaceName(declarations[0])
            : string.Empty;

    /// <summary>Namespace начинается с одного из префиксов (по границе сегмента).</summary>
    internal static bool StartsWithAny(string ns, string[] prefixes)
    {
        return prefixes.Any(prefix =>
            string.Equals(ns, prefix, StringComparison.Ordinal) ||
            ns.StartsWith(prefix + ".", StringComparison.Ordinal));
    }

    /// <summary>Тестовый код исключён из всех правил.</summary>
    internal static bool IsTestNamespace(string ns)
    {
        return ns.Split('.').Any(segment =>
            segment.EndsWith("Tests", StringComparison.Ordinal) ||
            segment.EndsWith("Test", StringComparison.Ordinal));
    }

    /// <summary>Код ядра движка по списку проектов из задания (GE0001/GE0002).</summary>
    internal static bool IsCoreEngineNamespace(string ns)
        => StartsWithAny(ns, CoreNamespacePrefixes) && !IsTestNamespace(ns);

    /// <summary>Любой код GameEngine.*, кроме тестов (GE0003).</summary>
    internal static bool IsEngineNamespace(string ns)
        => StartsWithAny(ns, new[] { EngineRootNamespace }) && !IsTestNamespace(ns);

    /// <summary>Код проекта GameEngine.Commands (GE0004).</summary>
    internal static bool IsCommandsNamespace(string ns)
        => StartsWithAny(ns, new[] { CommandsRootNamespace }) && !IsTestNamespace(ns);

    /// <summary>Имя GameEngine.Dsl или вложенного в него namespace.</summary>
    internal static bool IsDslNamespace(string name)
        => string.Equals(name, DslRootNamespace, StringComparison.Ordinal) ||
           name.StartsWith(DslRootNamespace + ".", StringComparison.Ordinal);

    /// <summary>Убирает префикс global:: у имени в using-директиве.</summary>
    internal static string StripGlobalAlias(string? name)
    {
        const string globalPrefix = "global::";
        name ??= string.Empty;
        return name.StartsWith(globalPrefix, StringComparison.Ordinal)
            ? name.Substring(globalPrefix.Length)
            : name;
    }

    /// <summary>
    /// Действие внутри булевой цепочки: <c>_ = cond && Once(action)</c> — правый
    /// операнд <c>&amp;&amp;</c> вычисляется только когда условие выполнено, поэтому
    /// момент исполнения действия совпадает со сторожевым if.
    /// </summary>
    internal static bool Once(Action action)
    {
        action();
        return true;
    }

    private static string GetFullNamespaceName(BaseNamespaceDeclarationSyntax declaration)
    {
        var parts = new List<string>();
        SyntaxNode? current = declaration;
        while (current is BaseNamespaceDeclarationSyntax ns)
        {
            parts.Insert(0, ns.Name.ToString());
            current = ns.Parent;
        }

        return string.Join(".", parts);
    }
}
