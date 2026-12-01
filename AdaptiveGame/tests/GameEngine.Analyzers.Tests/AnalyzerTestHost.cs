using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GameEngine.Analyzers.Tests;

/// <summary>
/// Запускает анализатор на исходнике в памяти: компиляция создаётся вручную,
/// без пакетов Microsoft.CodeAnalysis.Analyzer.Testing.
/// </summary>
internal static class AnalyzerTestHost
{
    private static readonly ImmutableArray<MetadataReference> References = CreateReferences();

    public static Task<ImmutableArray<Diagnostic>> GetAnalyzerDiagnosticsAsync(
        DiagnosticAnalyzer analyzer,
        string source)
        => GetAnalyzerDiagnosticsAsync(ImmutableArray.Create(analyzer), source, "TestSource.cs");

    public static async Task<ImmutableArray<Diagnostic>> GetAnalyzerDiagnosticsAsync(
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        string source,
        string path)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp12);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions, path: path);
        var compilation = CSharpCompilation.Create(
            "GameEngine.Runtime",
            new[] { syntaxTree },
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var diagnostics = await compilation
            .WithAnalyzers(analyzers)
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);

        return diagnostics;
    }

    /// <summary>Оставляет только диагностики указанного правила.</summary>
    public static ImmutableArray<Diagnostic> Only(ImmutableArray<Diagnostic> diagnostics, string diagnosticId)
        => diagnostics.Where(diagnostic => diagnostic.Id == diagnosticId).ToImmutableArray();

    private static ImmutableArray<MetadataReference> CreateReferences()
    {
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string trustedAssemblies &&
            trustedAssemblies.Length != 0)
        {
            return trustedAssemblies
                .Split(Path.PathSeparator)
                .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
                .ToImmutableArray();
        }

        return ImmutableArray.Create<MetadataReference>(
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location));
    }
}
