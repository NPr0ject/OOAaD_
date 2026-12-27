using System.Collections.Immutable;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace GameEngine.Analyzers.Tests;

public sealed class DslReferenceAnalyzerTests
{
    private static async Task<ImmutableArray<Diagnostic>> RunOnlyGe0002Async(string source)
        => AnalyzerTestHost.Only(
            await AnalyzerTestHost.GetAnalyzerDiagnosticsAsync(new DslReferenceAnalyzer(), source),
            DslReferenceAnalyzer.DiagnosticId);

    [Fact]
    public async Task Using_inside_block_namespace_is_reported()
    {
        const string source = """
            namespace GameEngine.Runtime
            {
                using GameEngine.Dsl;

                public sealed class Session
                {
                }
            }
            """;

        var diagnostic = Assert.Single(await RunOnlyGe0002Async(source));
        Assert.Contains("GameEngine.Runtime", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Using_above_file_scoped_namespace_is_reported()
    {
        const string source = """
            using GameEngine.Dsl.Ast;

            namespace GameEngine.Adapters;

            public sealed class AdapterFactoryBuilder
            {
            }
            """;

        Assert.Single(await RunOnlyGe0002Async(source));
    }

    [Fact]
    public async Task Using_static_of_dsl_type_in_ioc_is_reported()
    {
        const string source = """
            namespace GameEngine.IoC;

            using static GameEngine.Dsl.DslKeywords;

            public static class GameScopes
            {
            }
            """;

        Assert.Single(await RunOnlyGe0002Async(source));
    }

    [Fact]
    public async Task Using_in_commands_is_reported()
    {
        const string source = """
            namespace GameEngine.Commands;

            using GameEngine.Dsl.Compilation;

            public sealed class StartGameCommand
            {
            }
            """;

        Assert.Single(await RunOnlyGe0002Async(source));
    }

    [Fact]
    public async Task Using_in_demo_namespace_is_not_reported()
    {
        const string source = """
            namespace GameEngine.Demo;

            using GameEngine.Dsl;

            public static class Program
            {
            }
            """;

        Assert.Empty(await RunOnlyGe0002Async(source));
    }

    [Fact]
    public async Task Using_in_dsl_project_itself_is_not_reported()
    {
        const string source = """
            namespace GameEngine.Dsl;

            using GameEngine.Dsl.Ast;

            public static class DslCompiler
            {
            }
            """;

        Assert.Empty(await RunOnlyGe0002Async(source));
    }

    [Fact]
    public async Task Non_dsl_usings_are_not_reported()
    {
        const string source = """
            namespace GameEngine.Runtime;

            using System;
            using System.Linq;
            using GameEngine.Abstractions;

            public sealed class GameSession
            {
            }
            """;

        Assert.Empty(await RunOnlyGe0002Async(source));
    }
}
