using System.Collections.Immutable;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace GameEngine.Analyzers.Tests;

public sealed class StaticGameIoCUsageAnalyzerTests
{
    private static async Task<ImmutableArray<Diagnostic>> RunOnlyGe0004Async(string source)
        => AnalyzerTestHost.Only(
            await AnalyzerTestHost.GetAnalyzerDiagnosticsAsync(new StaticGameIoCUsageAnalyzer(), source),
            StaticGameIoCUsageAnalyzer.DiagnosticId);

    [Fact]
    public async Task Resolve_call_in_command_is_reported()
    {
        const string source = """
            namespace GameEngine.IoC
            {
                public static class GameIoC
                {
                    public static T Resolve<T>(string key) => default!;
                }
            }

            namespace GameEngine.Commands
            {
                using GameEngine.IoC;

                public sealed class SpawnShipCommand
                {
                    public object ResolveIt() => GameIoC.Resolve<object>("Movement");
                }
            }
            """;

        var diagnostic = Assert.Single(await RunOnlyGe0004Async(source));
        Assert.Contains("GameIoC", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Root_access_in_command_is_reported()
    {
        const string source = """
            namespace GameEngine.IoC
            {
                public static class GameIoC
                {
                    public static object Root => new object();
                }
            }

            namespace GameEngine.Commands
            {
                using GameEngine.IoC;

                public sealed class TickCommand
                {
                    public object ReadRoot() => GameIoC.Root;
                }
            }
            """;

        Assert.Single(await RunOnlyGe0004Async(source));
    }

    [Fact]
    public async Task Using_static_game_ioc_in_command_is_reported()
    {
        const string source = """
            namespace GameEngine.IoC
            {
                public static class GameIoC
                {
                    public static T Resolve<T>(string key) => default!;
                }
            }

            namespace GameEngine.Commands
            {
                using static GameEngine.IoC.GameIoC;

                public sealed class RejectActionCommand
                {
                    public object ResolveIt() => Resolve<object>("Movement");
                }
            }
            """;

        Assert.Single(await RunOnlyGe0004Async(source));
    }

    [Fact]
    public async Task Unresolved_game_ioc_call_in_command_is_reported()
    {
        // Ссылки на GameEngine.IoC нет: анализатор опирается на синтаксис.
        const string source = """
            namespace GameEngine.Commands;

            public sealed class NotifyCommand
            {
                public object ResolveIt() => GameIoC.Resolve<object>("Movement");
            }
            """;

        Assert.Single(await RunOnlyGe0004Async(source));
    }

    [Fact]
    public async Task Resolve_call_in_runtime_is_not_reported()
    {
        const string source = """
            namespace GameEngine.IoC
            {
                public static class GameIoC
                {
                    public static T Resolve<T>(string key) => default!;
                }
            }

            namespace GameEngine.Runtime
            {
                using GameEngine.IoC;

                public sealed class GameSession
                {
                    public object ResolveIt() => GameIoC.Resolve<object>("Movement");
                }
            }
            """;

        Assert.Empty(await RunOnlyGe0004Async(source));
    }

    [Fact]
    public async Task Command_resolving_through_context_is_not_reported()
    {
        const string source = """
            namespace GameEngine.Abstractions
            {
                public interface ICommandResolver
                {
                    object Resolve(string key);
                }

                public sealed class GameCommandContext
                {
                    public GameCommandContext(ICommandResolver resolver) => Resolver = resolver;

                    public ICommandResolver Resolver { get; }
                }
            }

            namespace GameEngine.Commands
            {
                using GameEngine.Abstractions;

                public sealed class IntentMoveForwardCommand
                {
                    private readonly ICommandResolver _resolver;

                    public IntentMoveForwardCommand(GameCommandContext context) => _resolver = context.Resolver;

                    public object ResolveIt() => _resolver.Resolve("Movement");
                }
            }
            """;

        Assert.Empty(await RunOnlyGe0004Async(source));
    }
}
