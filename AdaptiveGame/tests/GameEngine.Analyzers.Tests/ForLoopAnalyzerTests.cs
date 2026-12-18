using System.Collections.Immutable;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace GameEngine.Analyzers.Tests;

public sealed class ForLoopAnalyzerTests
{
    private static async Task<ImmutableArray<Diagnostic>> RunOnlyGe0003Async(string source)
        => AnalyzerTestHost.Only(
            await AnalyzerTestHost.GetAnalyzerDiagnosticsAsync(new ForLoopAnalyzer(), source),
            ForLoopAnalyzer.DiagnosticId);

    [Fact]
    public async Task For_loop_in_runtime_is_reported()
    {
        const string source = """
            namespace GameEngine.Runtime;

            public sealed class CommandQueueDrain
            {
                public int Drain(int[] values)
                {
                    var total = 0;
                    for (var index = 0; index < values.Length; index++)
                    {
                        total += values[index];
                    }

                    return total;
                }
            }
            """;

        var diagnostic = Assert.Single(await RunOnlyGe0003Async(source));
        Assert.Contains("for", diagnostic.GetMessage());
    }

    [Fact]
    public async Task For_loop_in_nested_local_function_is_reported()
    {
        const string source = """
            namespace GameEngine.Adapters;

            public static class GameItemAdapterProxy
            {
                public static int Count(int[] values)
                {
                    var total = 0;

                    void Accumulate()
                    {
                        for (var index = 0; index < values.Length; index++)
                        {
                            total += values[index];
                        }
                    }

                    Accumulate();
                    return total;
                }
            }
            """;

        Assert.Single(await RunOnlyGe0003Async(source));
    }

    [Fact]
    public async Task Foreach_is_allowed()
    {
        const string source = """
            namespace GameEngine.Runtime;

            public sealed class RuleEngine
            {
                public int Sum(int[] values)
                {
                    var total = 0;
                    foreach (var value in values)
                    {
                        total += value;
                    }

                    return total;
                }
            }
            """;

        Assert.Empty(await RunOnlyGe0003Async(source));
    }

    [Fact]
    public async Task While_is_allowed()
    {
        const string source = """
            namespace GameEngine.IoC;

            public static class GameScopes
            {
                public static int Spin(bool stop)
                {
                    var counter = 0;
                    while (!stop)
                    {
                        stop = true;
                        counter++;
                    }

                    return counter;
                }
            }
            """;

        Assert.Empty(await RunOnlyGe0003Async(source));
    }

    [Fact]
    public async Task For_loop_in_tests_namespace_is_not_reported()
    {
        const string source = """
            namespace GameEngine.Tests.Runtime;

            public sealed class RuleEngineTests
            {
                public int Sum(int[] values)
                {
                    var total = 0;
                    for (var index = 0; index < values.Length; index++)
                    {
                        total += values[index];
                    }

                    return total;
                }
            }
            """;

        Assert.Empty(await RunOnlyGe0003Async(source));
    }

    [Fact]
    public async Task For_loop_in_demo_namespace_is_reported()
    {
        const string source = """
            namespace GameEngine.Demo;

            public static class Program
            {
                public static int Sum(int[] values)
                {
                    var total = 0;
                    for (var index = 0; index < values.Length; index++)
                    {
                        total += values[index];
                    }

                    return total;
                }
            }
            """;

        // GameEngine.Demo входит в GameEngine.*, поэтому правило здесь срабатывает:
        // исключаются только тесты. Тест фиксирует фактическую область действия.
        Assert.Single(await RunOnlyGe0003Async(source));
    }
}
