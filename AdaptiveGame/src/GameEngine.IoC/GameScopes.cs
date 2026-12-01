using System.Collections.Concurrent;
using App;
using GameEngine.Abstractions;

namespace GameEngine.IoC;

/// <summary>Текущий scope, создание дочерних scope и безопасный вход в scope.</summary>
public static class GameScopes
{
    private static readonly ConcurrentDictionary<int, string> ThreadScopes = new();

    public static IScope Root => GameIoC.Root;

    /// <summary>Диагностическая карта thread id → scope id.</summary>
    public static IReadOnlyDictionary<int, string> ThreadScopeMap =>
        ThreadScopes.ToDictionary(pair => pair.Key, pair => pair.Value);

    public static IScope Current
    {
        get
        {
            var raw = GameIoC.Resolve<object>("IoC.Scope.Current");

            if (GameIoC.TryGetRegisteredScope(raw, out var registered))
            {
                return registered;
            }

            if (raw is IScope legacyScope)
            {
                return legacyScope;
            }

            // ThreadLocal преподавателя пуст на новом потоке и возвращает его
            // внутренний root. Для этого потока явно ставим наш Scope-адаптер.
            if (ReferenceEquals(raw, GameIoC.InternalRoot))
            {
                var root = GameIoC.Root;
                CurrentSetCore(root);
                return root;
            }

            throw new InvalidOperationException(
                $"Current IoC scope has unexpected type '{raw.GetType().FullName}'. " +
                "Use GameScopes.CurrentSet/New to create scopes.");
        }
    }

    public static void CurrentSet(IScope scope)
    {
        using (GameIoC.ReadScopeLock())
        {
            CurrentSetCore(scope);
        }
    }

    internal static void CurrentSetCore(IScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (scope is not IRawScope rawScope)
        {
            throw new ArgumentException(
                $"Scope must implement {nameof(IRawScope)} to expose the container " +
                $"registration dictionary, got '{scope.GetType().FullName}'.",
                nameof(scope));
        }

        var command = App.Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", rawScope.Raw);
        command.Execute();
        GameIoC.RememberScope(scope);
        ThreadScopes[Environment.CurrentManagedThreadId] = scope.Id;
    }

    public static IScope New(IScope? parent = null)
    {
        var parentScope = parent ?? Current;

        if (parentScope is not IRawScope parentRaw)
        {
            throw new ArgumentException(
                $"Parent scope must implement {nameof(IRawScope)} to expose the container " +
                $"registration dictionary, got '{parentScope.GetType().FullName}'.",
                nameof(parent));
        }

        // Родителем в контейнере обязан быть «сырой» словарь регистраций:
        // DependencyResolver приводит значение IoC.Scope.Parent к IDictionary.
        var raw = GameIoC.Resolve<object>("IoC.Scope.Create", parentRaw.Raw);
        var dictionary = raw as IDictionary<string, Func<object[], object>>
            ?? throw new InvalidOperationException("IoC.Scope.Create returned a non-dictionary scope.");

        var scope = new Scope($"game-{Guid.NewGuid():N}", parentScope, isRoot: false);
        foreach (var registration in dictionary)
        {
            scope.Registrations[registration.Key] = registration.Value;
        }

        return scope;
    }

    public static IDisposable Enter(IScope scope)
    {
        var previous = Current;
        CurrentSet(scope);
        return new ScopeGuard(previous);
    }

    public static void Reset() => CurrentSet(Root);

    private sealed class ScopeGuard(IScope previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CurrentSet(previous);
        }
    }
}
