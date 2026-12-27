using GameEngine.Abstractions;
using GameEngine.Commands;
using GameEngine.IoC;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Макрокоманды / формирование макрокоманды»: состав макрокоманды
/// задаётся конфигурацией в scope ({имя}.Config), а не кодом.
/// </summary>
public sealed class SpecMacroCommandTests
{
    [Fact]
    public void Macro_composition_comes_from_scope_config()
    {
        var scope = GameScopes.New();
        var log = new List<string>();

        scope.Register("Commands.A", _ => new DelegateCommand(() => log.Add("a")));
        scope.Register("Commands.B", _ => new DelegateCommand(() => log.Add("b")));
        scope.Register("Demo.Config", _ => new[] { "Commands.A", "Commands.B", "Commands.A" });

        new SpecMacroCommand(scope, "Demo").Execute();

        Assert.Equal(new[] { "a", "b", "a" }, log);
    }

    [Fact]
    public void Config_change_changes_composition_without_code_change()
    {
        var scope = GameScopes.New();
        var log = new List<string>();

        scope.Register("Commands.A", _ => new DelegateCommand(() => log.Add("a")));
        scope.Register("Commands.B", _ => new DelegateCommand(() => log.Add("b")));
        scope.Register("Demo.Config", _ => new[] { "Commands.B" });

        new SpecMacroCommand(scope, "Demo").Execute();

        Assert.Equal(new[] { "b" }, log);
    }

    [Fact]
    public void Arguments_are_forwarded_to_each_step()
    {
        var scope = GameScopes.New();
        var seen = new List<object[]>();

        scope.Register("Commands.Echo", args => new DelegateCommand(() => seen.Add(args)));
        scope.Register("Echo.Config", _ => new[] { "Commands.Echo" });

        var args = new object[] { "x", 42 };
        new SpecMacroCommand(scope, "Echo", args).Execute();

        Assert.Single(seen);
        Assert.Same(args, seen[0]);
    }

    [Fact]
    public void Missing_config_fails_with_clear_message()
    {
        var scope = GameScopes.New();

        var error = Assert.Throws<InvalidOperationException>(() =>
            new SpecMacroCommand(scope, "Missing").Execute());

        Assert.Contains("Missing.Config", error.Message);
    }

    [Fact]
    public void Step_that_is_not_a_command_fails_with_name()
    {
        var scope = GameScopes.New();
        scope.Register("Demo.Config", _ => new[] { "Commands.Bad" });
        scope.Register("Commands.Bad", _ => "not a command");

        var error = Assert.Throws<InvalidOperationException>(() =>
            new SpecMacroCommand(scope, "Demo").Execute());

        Assert.Contains("Commands.Bad", error.Message);
    }
}
