using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class DslCallValidationTests
{
    private const string Source = """
        game "Sample"
        team Red
        object Unit { team: Red property X: Number = 0 }
        command Inner(u: Unit) { if true { u.X = 1 } else { Missing(u) } }
        command Outer(u: Unit) { Inner(u) }
        capability "Movement" = Outer
        initial "red": Unit
        """;

    [Fact]
    public async Task Nested_unknown_call_reports_source_target_and_path_in_both_file_apis()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, Source);
            var compiler = new DslCompiler();
            var error = Assert.Throws<DslValidationException>(() => compiler.CompileFile(path));
            var asyncError = await Assert.ThrowsAsync<DslValidationException>(() => compiler.CompileFileAsync(path));

            Assert.Equal(error.Message, asyncError.Message);
            Assert.Equal(4, error.Line);
            Assert.Contains(path, error.Message);
            Assert.Contains("Unit", error.Message);
            Assert.Contains("Outer -> Inner -> Missing", error.Message);
            Assert.Contains("Unknown command", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Inner", "Outer -> Inner -> Inner")]
    [InlineData("Outer", "Outer -> Inner -> Outer")]
    public void Recursion_is_rejected_even_inside_an_unselected_branch(string target, string chain)
    {
        var source = Source.Replace("Missing", target);
        var error = Assert.Throws<DslValidationException>(() => new DslCompiler().Compile(source));
        Assert.Equal(4, error.Line);
        Assert.Contains(chain, error.Message);
        Assert.Contains("cycle", error.Message);
    }

    [Theory]
    [InlineData("object Other {}")]
    [InlineData("interface Other {}")]
    public void Nested_command_cannot_target_an_incompatible_parameter(string declaration)
    {
        var source = Source + $"\n{declaration}\ncommand Missing(x: Other) {{ return }}";
        var error = Assert.Throws<DslValidationException>(() => new DslCompiler().Compile(source));
        Assert.Contains("Outer -> Inner -> Missing", error.Message);
        Assert.Contains("Expected 'Other', got 'Unit'", error.Message);
    }

    [Theory]
    [InlineData("Wrong(u) let u = \"other\"")]
    [InlineData("Wrong(u) u = \"other\"")]
    [InlineData("if true { Wrong(u) } else { let u = \"other\" }")]
    [InlineData("if true { let u = \"other\" } else { Wrong(u) }")]
    [InlineData("if true { Wrong(u) u = \"other\" }")]
    public void Later_or_sibling_reassignment_does_not_hide_an_incompatible_call(string body)
    {
        var error = Assert.Throws<DslValidationException>(() => CompileWithReassignment(body));
        Assert.Equal(5, error.Line);
        Assert.Contains("Entry -> Wrong", error.Message);
        Assert.Contains("Expected 'Other', got 'Unit'", error.Message);
    }

    [Theory]
    [InlineData("let u = \"other\" Wrong(u)")]
    [InlineData("u = \"other\" Wrong(u)")]
    [InlineData("if true { let u = \"other\" Wrong(u) }")]
    [InlineData("if true { u = \"other\" } Wrong(u)")]
    [InlineData("if false { return } else { u = \"other\" } Wrong(u)")]
    public void Possible_earlier_reassignment_prevents_using_the_original_parameter_type(string body)
    {
        CompileWithReassignment(body);
    }

    private static void CompileWithReassignment(string body) => new DslCompiler().Compile($$"""
        game "Reassignment"
        object Unit {}
        object Other {}
        command Wrong(u: Other) { return }
        command Entry(u: Unit) { {{body}} }
        capability "Movement" = Entry
        initial "unit": Unit
        initial "other": Other
        """);

    [Fact]
    public void Shared_private_helper_is_valid_and_failed_compile_does_not_change_live_match()
    {
        var source = """
            game "Valid"
            team Red
            interface Mobile { property X: Number }
            object Unit implements Mobile { team: Red property X: Number = 0 }
            command Step(u: Mobile) { u.X = u.X + 1 }
            command Left(u: Unit) { Step(u) }
            command Right(u: Unit) { Step(u) }
            command Both(u: Unit) { Left(u) Right(u) }
            capability "Movement" = Both
            initial "red": Unit
            """;
        var compiler = new DslCompiler();
        var match = new GameBuilder("valid", AdapterFactoryBuilder.Create(), new InMemoryGameEventSink())
            .WithCompiledGame(compiler.Compile(source)).BuildAndStart();
        using var scope = GameScopes.Enter(match.Scope);
        Assert.Throws<DslValidationException>(() => compiler.Compile(Source));
        Assert.Same(match.Scope, GameScopes.Current);
        Assert.True(match.Session.Enqueue("Movement",
            new Dictionary<string, object?> { ["objectId"] = "red" }, "one").Accepted);
        Assert.Null(match.Session.Tick().Error);
        Assert.Equal(2d, match.World.Find("red")!.Properties["X"]);
    }
}
