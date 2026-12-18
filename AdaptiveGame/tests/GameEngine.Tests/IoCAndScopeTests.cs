using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.IoC;
using Xunit;

namespace GameEngine.Tests;

public sealed class CommandMarker : ICommand
{
    private readonly string _name;

    public CommandMarker(string name) => _name = name;

    public string Name => _name;

    public void Execute()
    {
    }
}

public sealed class ThrowingCommand : ICommand
{
    public void Execute() => throw new InvalidOperationException("boom");
}

/// <summary>Прикладная ошибка из тела фабрики: подменять её нельзя.</summary>
public sealed class FactoryFailureException : Exception
{
    public FactoryFailureException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Независимая реализация <see cref="IScope"/>: не наследует ни
/// <c>Dictionary</c>, ни <see cref="Scope"/>. Доказывает, что движку достаточно
/// контрактов <see cref="IScope"/> и <see cref="IRawScope"/>.
/// </summary>
public sealed class ForeignScope : IScope, IRawScope
{
    private readonly Dictionary<string, Func<object[], object>> _registrations;

    public ForeignScope(
        string id,
        IDictionary<string, Func<object[], object>> registrations,
        IScope? parent = null)
    {
        Id = id;
        Parent = parent;
        _registrations = new Dictionary<string, Func<object[], object>>(
            registrations,
            StringComparer.Ordinal);
    }

    public string Id { get; }

    public IScope? Parent { get; }

    public bool IsRoot => Parent is null;

    public IReadOnlyCollection<string> RegistrationKeys => _registrations.Keys.ToArray();

    public object Raw => _registrations;

    public object Resolve(string key, params object[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (_registrations.TryGetValue(key, out var factory))
        {
            return factory(args);
        }

        return Parent?.Resolve(key, args)
            ?? throw new InvalidOperationException(
                $"Dependency '{key}' is not registered in foreign scope '{Id}'.");
    }

    public void Register(string key, Func<object[], object> factory) =>
        GameIoC.RegisterInScope(this, key, factory);
}

public sealed class ScopeProbeCommand : ICommand
{
    private readonly IScope _expected;

    public ScopeProbeCommand(IScope expected) => _expected = expected;

    public void Execute()
    {
        if (!ReferenceEquals(GameScopes.Current, _expected))
        {
            throw new InvalidOperationException(
                $"Expected scope '{_expected.Id}', got '{GameScopes.Current.Id}'.");
        }
    }
}

public sealed class IoCAndScopeTests
{
    [Fact]
    public void Resolve_falls_back_to_parent_scope_and_child_can_override()
    {
        var parent = GameScopes.New(GameScopes.Root);
        var child = GameScopes.New(parent);
        var key = $"movement-{Guid.NewGuid():N}";

        GameIoC.RegisterInScope(parent, key, _ => new CommandMarker("parent"));

        using (GameScopes.Enter(child))
        {
            Assert.Equal(
                "parent",
                Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(key)).Name);

            GameIoC.RegisterInScope(child, key, _ => new CommandMarker("child"));
            Assert.Equal(
                "child",
                Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(key)).Name);
        }

        using (GameScopes.Enter(parent))
        {
            Assert.Equal(
                "parent",
                Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(key)).Name);
        }
    }

    [Fact]
    public void Missing_key_and_type_mismatch_raise_clear_errors()
    {
        var key = $"missing-{Guid.NewGuid():N}";
        var missing = Assert.Throws<InvalidOperationException>(
            () => GameIoC.Resolve<ICommand>(key));
        Assert.Contains(key, missing.Message);

        var mismatchKey = $"mismatch-{Guid.NewGuid():N}";
        GameIoC.Register(mismatchKey, _ => new CommandMarker("wrong-type"));
        Assert.Throws<InvalidCastException>(
            () => GameIoC.Resolve<string>(mismatchKey));
    }

    [Fact]
    public void Nested_scopes_restore_each_previous_scope()
    {
        var outer = GameScopes.New(GameScopes.Root);
        var middle = GameScopes.New(outer);
        var inner = GameScopes.New(middle);

        using (GameScopes.Enter(outer))
        {
            Assert.Same(outer, GameScopes.Current);

            using (GameScopes.Enter(middle))
            {
                Assert.Same(middle, GameScopes.Current);

                using (GameScopes.Enter(inner))
                {
                    Assert.Same(inner, GameScopes.Current);
                }

                Assert.Same(middle, GameScopes.Current);
            }

            Assert.Same(outer, GameScopes.Current);
        }
    }

    [Fact]
    public void Current_scope_is_thread_local()
    {
        var mainScope = GameScopes.New(GameScopes.Root);
        var threadScopeId = string.Empty;

        using (GameScopes.Enter(mainScope))
        {
            var thread = new Thread(() =>
            {
                threadScopeId = GameScopes.Current.Id;
            });
            thread.Start();
            thread.Join();

            Assert.NotEqual(mainScope.Id, threadScopeId);
            Assert.Same(mainScope, GameScopes.Current);
            Assert.Equal(
                mainScope.Id,
                GameScopes.ThreadScopeMap[Environment.CurrentManagedThreadId]);
        }
    }

    [Fact]
    public void InSeparateScopeCommand_restores_scope_and_supports_nesting()
    {
        var outer = GameScopes.New(GameScopes.Root);
        var middle = GameScopes.New(outer);
        var inner = GameScopes.New(middle);

        using (GameScopes.Enter(outer))
        {
            var command = new InSeparateScopeCommand(
                middle,
                new InSeparateScopeCommand(
                    inner,
                    new ScopeProbeCommand(inner)));

            command.Execute();

            Assert.Same(outer, GameScopes.Current);
        }
    }

    [Fact]
    public async Task Root_scope_supports_concurrent_register_and_resolve()
    {
        var tasks = Enumerable.Range(0, 32)
            .Select(index => Task.Run(() =>
            {
                var key = $"root-concurrent-{Guid.NewGuid():N}-{index}";
                GameIoC.Register(key, _ => new CommandMarker(key));
                return Assert.IsType<CommandMarker>(
                    GameIoC.Resolve<ICommand>(key)).Name;
            }))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(32, results.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Root_registration_is_visible_from_another_thread_without_manual_scope_setup()
    {
        GameScopes.CurrentSet(GameScopes.Root);
        var key = $"root-cross-thread-{Guid.NewGuid():N}";
        GameIoC.Register(key, _ => new CommandMarker(key));

        var resolved = await Task.Run(
            () => Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(key)).Name);

        Assert.Equal(key, resolved);
    }

    [Fact]
    public void Same_key_resolves_to_different_commands_in_different_scopes()
    {
        var root = GameScopes.Root;
        var scopeA = GameScopes.New(root);
        var scopeB = GameScopes.New(root);

        scopeA.Register("Movement", _ => new CommandMarker("ship"));
        scopeB.Register("Movement", _ => new CommandMarker("tank"));

        using (GameScopes.Enter(scopeA))
        {
            var command = GameIoC.Resolve<ICommand>("Movement");
            Assert.Equal("ship", Assert.IsType<CommandMarker>(command).Name);
        }

        using (GameScopes.Enter(scopeB))
        {
            var command = GameIoC.Resolve<ICommand>("Movement");
            Assert.Equal("tank", Assert.IsType<CommandMarker>(command).Name);
        }
    }

    [Fact]
    public void InSeparateScopeCommand_restores_scope_after_exception()
    {
        var scopeA = GameScopes.New(GameScopes.Root);
        var scopeB = GameScopes.New(GameScopes.Root);

        using (GameScopes.Enter(scopeA))
        {
            var command = new InSeparateScopeCommand(scopeB, new ThrowingCommand());
            Assert.Throws<InvalidOperationException>(() => command.Execute());
            Assert.Same(scopeA, GameScopes.Current);
        }
    }

    [Fact]
    public void Factory_failure_is_not_masked_as_missing_dependency()
    {
        var key = $"factory-failure-{Guid.NewGuid():N}";
        GameIoC.Register(key, _ => throw new FactoryFailureException("factory boom"));

        var exception = Assert.Throws<FactoryFailureException>(
            () => GameIoC.Resolve<ICommand>(key));

        Assert.Equal("factory boom", exception.Message);
    }

    [Fact]
    public void Factory_key_not_found_exception_is_not_masked()
    {
        var key = $"factory-key-not-found-{Guid.NewGuid():N}";
        GameIoC.Register(key, _ => throw new KeyNotFoundException("inner lookup failed"));

        var exception = Assert.Throws<KeyNotFoundException>(
            () => GameIoC.Resolve<ICommand>(key));

        Assert.Equal("inner lookup failed", exception.Message);
    }

    [Fact]
    public void Foreign_scope_is_registered_and_resolved_without_downcast()
    {
        var parent = GameScopes.New(GameScopes.Root);
        var seed = Assert.IsAssignableFrom<IDictionary<string, Func<object[], object>>>(
            ((IRawScope)parent).Raw);
        var foreign = new ForeignScope($"foreign-{Guid.NewGuid():N}", seed, parent);
        var key = $"foreign-{Guid.NewGuid():N}";

        GameIoC.RegisterInScope(foreign, key, _ => new CommandMarker("foreign"));
        GameScopes.CurrentSet(foreign);

        try
        {
            Assert.Same(foreign, GameScopes.Current);
            Assert.Equal(
                "foreign",
                Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(key)).Name);
            Assert.Equal(
                "foreign",
                Assert.IsType<CommandMarker>(foreign.Resolve(key)).Name);
        }
        finally
        {
            GameScopes.Reset();
        }
    }

    [Fact]
    public void Register_from_factory_inside_resolve_raises_clear_error()
    {
        var key = $"outer-{Guid.NewGuid():N}";
        var nestedKey = $"nested-{Guid.NewGuid():N}";

        GameIoC.Register(key, _ =>
        {
            GameIoC.Register(nestedKey, _ => new CommandMarker("nested"));
            return new CommandMarker("outer");
        });

        var exception = Assert.Throws<InvalidOperationException>(
            () => GameIoC.Resolve<ICommand>(key));

        Assert.Contains("cannot be registered", exception.Message, StringComparison.Ordinal);
        Assert.Contains("factory", exception.Message, StringComparison.Ordinal);
        Assert.IsNotType<LockRecursionException>(exception);
    }

    /// <summary>
    /// Находка №6 (docs/solid-review.md): на пути совместимости
    /// <see cref="GameIoC.Resolve{T}"/> текущий scope поставлен в контейнер
    /// напрямую через <c>App.Ioc</c>, минуя <see cref="GameScopes"/>, поэтому
    /// движок делегирует разрешение в контейнер. Фабрика при этом не должна
    /// вызываться под <c>ScopeLock</c>: иначе регистрация из неё даёт
    /// <see cref="LockRecursionException"/>. Проверяются обе стороны контракта:
    /// обычное разрешение через контейнер работает, а регистрация из тела
    /// фабрики даёт понятную <see cref="InvalidOperationException"/>.
    /// </summary>
    [Fact]
    public void Compatibility_path_resolves_without_lock_recursion_when_factory_registers()
    {
        var parent = Assert.IsAssignableFrom<IDictionary<string, Func<object[], object>>>(
            ((IRawScope)GameScopes.Root).Raw);

        // Свежий «сырой» словарь scope от самого контейнера: движок про него не
        // знает (Scope-адаптер не создаётся, RememberScope не вызывается).
        var scopeDictionary = Assert.IsAssignableFrom<IDictionary<string, Func<object[], object>>>(
            App.Ioc.Resolve<object>("IoC.Scope.Create", parent));

        var plainKey = $"compat-plain-{Guid.NewGuid():N}";
        var resolvingKey = $"compat-resolving-{Guid.NewGuid():N}";
        var nestedKey = $"compat-nested-{Guid.NewGuid():N}";

        // Так регистрируется внешний код, который не знает про GameIoC.
        scopeDictionary[plainKey] = _ => new CommandMarker("plain");
        scopeDictionary[resolvingKey] = _ =>
        {
            GameIoC.Register(nestedKey, _ => new CommandMarker("nested"));
            return new CommandMarker("resolving");
        };

        App.Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scopeDictionary).Execute();

        try
        {
            Assert.Equal(
                "plain",
                Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(plainKey)).Name);

            var exception = Assert.Throws<InvalidOperationException>(
                () => GameIoC.Resolve<ICommand>(resolvingKey));

            Assert.IsNotType<LockRecursionException>(exception);
            Assert.Contains("cannot be registered", exception.Message, StringComparison.Ordinal);
            Assert.Contains("factory", exception.Message, StringComparison.Ordinal);

            // Ошибка не сломала путь совместимости: разрешение по-прежнему
            // работает, счётчик _resolveDepth сброшен в finally.
            Assert.Equal(
                "plain",
                Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(plainKey)).Name);
        }
        finally
        {
            GameScopes.Reset();
        }

        GameScopes.CurrentSet(GameScopes.Root);
        var afterKey = $"compat-after-{Guid.NewGuid():N}";
        GameIoC.Register(afterKey, _ => new CommandMarker("after"));
        Assert.Equal(
            "after",
            Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(afterKey)).Name);
    }

    [Fact]
    public void Register_after_resolve_still_works()
    {
        var firstKey = $"first-{Guid.NewGuid():N}";
        var secondKey = $"second-{Guid.NewGuid():N}";

        GameIoC.Register(firstKey, _ => new CommandMarker("first"));
        Assert.Equal(
            "first",
            Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(firstKey)).Name);

        GameIoC.Register(secondKey, _ => new CommandMarker("second"));
        Assert.Equal(
            "second",
            Assert.IsType<CommandMarker>(GameIoC.Resolve<ICommand>(secondKey)).Name);
    }
}
