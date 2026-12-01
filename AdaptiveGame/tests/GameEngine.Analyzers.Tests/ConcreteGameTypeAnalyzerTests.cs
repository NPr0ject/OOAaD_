using System.Collections.Immutable;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace GameEngine.Analyzers.Tests;

public sealed class ConcreteGameTypeAnalyzerTests
{
    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source)
        => AnalyzerTestHost.GetAnalyzerDiagnosticsAsync(new ConcreteGameTypeAnalyzer(), source);

    private static async Task<ImmutableArray<Diagnostic>> RunOnlyGe0001Async(string source)
        => AnalyzerTestHost.Only(await RunAsync(source), ConcreteGameTypeAnalyzer.DiagnosticId);

    [Fact]
    public async Task Is_expression_with_concrete_game_type_is_reported()
    {
        const string source = """
            namespace GameEngine.Runtime;

            public sealed class Ship
            {
            }

            public sealed class Rule
            {
                public bool Check(object value) => value is Ship;
            }
            """;

        var diagnostic = Assert.Single(await RunOnlyGe0001Async(source));
        Assert.Contains("Ship", diagnostic.GetMessage());
    }

    [Fact]
    public async Task As_cast_and_typeof_are_reported()
    {
        const string source = """
            namespace GameEngine.Adapters;

            public sealed class Tank
            {
            }

            public static class Checks
            {
                public static Tank? Convert(object value) => value as Tank;

                public static Tank Cast(object value) => (Tank)value;

                public static bool IsKnown() => typeof(Tank) == typeof(object);
            }
            """;

        var diagnostics = await RunOnlyGe0001Async(source);

        Assert.Equal(3, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Contains("Tank", diagnostic.GetMessage()));
    }

    [Fact]
    public async Task Get_type_comparison_is_reported()
    {
        const string source = """
            namespace GameEngine.Serialization;

            public sealed class Meteor
            {
            }

            public static class Checks
            {
                public static bool IsMeteor(object value) => value.GetType() == typeof(Meteor);
            }
            """;

        Assert.Single(await RunOnlyGe0001Async(source));
    }

    [Fact]
    public async Task Declaration_pattern_and_not_pattern_are_reported()
    {
        const string source = """
            namespace GameEngine.Commands;

            public sealed class Knight
            {
            }

            public static class Checks
            {
                public static bool IsKnight(object value) => value is Knight knight && knight is not null;

                public static bool IsNotKnight(object value) => value is not Knight;
            }
            """;

        var diagnostics = await RunOnlyGe0001Async(source);

        Assert.Equal(2, diagnostics.Length);
    }

    [Fact]
    public async Task All_default_banned_types_are_detected()
    {
        const string source = """
            namespace GameEngine.Runtime;

            public sealed class Ship { }
            public sealed class Starship { }
            public sealed class Tank { }
            public sealed class Knight { }
            public sealed class Meteor { }
            public sealed class FuelTruck { }
            public sealed class Projectile { }
            public sealed class ChessPiece { }

            public static class Checks
            {
                public static bool A(object value) => value is Ship;
                public static bool B(object value) => value is Starship;
                public static bool C(object value) => value is Tank;
                public static bool D(object value) => value is Knight;
                public static bool E(object value) => value is Meteor;
                public static bool F(object value) => value is FuelTruck;
                public static bool G(object value) => value is Projectile;
                public static bool H(object value) => value is ChessPiece;
            }
            """;

        Assert.Equal(8, (await RunOnlyGe0001Async(source)).Length);
    }

    [Fact]
    public async Task Interface_check_is_not_reported()
    {
        const string source = """
            namespace GameEngine.Abstractions;

            public interface IMovingObject
            {
                int Position { get; }
            }

            public interface IPort
            {
            }

            public static class Checks
            {
                public static bool IsMovingObject(object value) => value is IMovingObject;

                public static IMovingObject? Convert(object value) => value as IMovingObject;

                public static bool IsWrongType(object value) => value.GetType() == typeof(IPort);
            }
            """;

        Assert.Empty(await RunOnlyGe0001Async(source));
    }

    [Fact]
    public async Task Policy_library_namespace_is_not_reported()
    {
        const string source = """
            namespace GameEngine.Policies.SpaceArena;

            public sealed class Ship
            {
            }

            public static class Checks
            {
                public static bool IsShip(object value) => value is Ship;
            }
            """;

        Assert.Empty(await RunOnlyGe0001Async(source));
    }

    [Fact]
    public async Task Test_namespace_is_not_reported()
    {
        const string source = """
            namespace GameEngine.Tests.SpaceArena;

            public sealed class Ship
            {
            }

            public static class Checks
            {
                public static bool IsShip(object value) => value is Ship;
            }
            """;

        Assert.Empty(await RunOnlyGe0001Async(source));
    }
}
