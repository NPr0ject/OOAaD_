using System.Collections.Concurrent;
using App;
using App.Scopes;
using GameEngine.Abstractions;

namespace GameEngine.IoC;

/// <summary>
/// Тонкий фасад над IoC преподавателя. Свой контейнер не реализуется:
/// регистрации живут в scope-адаптерах <see cref="Scope"/>, а
/// <see cref="App.Ioc"/> остаётся диспетчером thread-local scope.
/// </summary>
public static class GameIoC
{
    private static readonly object InitializationLock = new();
    private static readonly ReaderWriterLockSlim ScopeLock =
        new(LockRecursionPolicy.SupportsRecursion);

    /// <summary>Словарь регистраций → scope: контейнер хранит «сырой» словарь.</summary>
    private static readonly ConcurrentDictionary<object, IScope> ScopesByRaw =
        new(ReferenceEqualityComparer.Instance);

    private static Scope? _root;
    private static object? _internalRoot;

    /// <summary>
    /// Признак «на этом потоке выполняется Resolve». Нужен, чтобы регистрация
    /// из тела фабрики давала понятную ошибку, а не <c>LockRecursionException</c>.
    /// </summary>
    [ThreadStatic]
    private static int _resolveDepth;

    internal static IDisposable ReadScopeLock()
    {
        ScopeLock.EnterReadLock();
        return new ScopeLockReleaser(ScopeLock, write: false);
    }

    internal static IDisposable WriteScopeLock()
    {
        ScopeLock.EnterWriteLock();
        return new ScopeLockReleaser(ScopeLock, write: true);
    }

    public static IScope Root
    {
        get
        {
            Initialize();
            return _root!;
        }
    }

    internal static object InternalRoot
    {
        get
        {
            Initialize();
            return _internalRoot!;
        }
    }

    public static void Initialize()
    {
        if (_root is not null)
        {
            return;
        }

        lock (InitializationLock)
        {
            if (_root is not null)
            {
                return;
            }

            using (WriteScopeLock())
            {
                // Инфраструктура scopes: IoC.Register, IoC.Scope.Current и т.д.
                new InitCommand().Execute();

                // Забираем root, созданный преподавательским InitCommand, и
                // переносим его регистрации в наш Scope-адаптер.
                var internalRoot = (IDictionary<string, Func<object[], object>>)
                    App.Ioc.Resolve<object>("IoC.Scope.Current");
                _internalRoot = internalRoot;

                var root = new Scope("root", parent: null, isRoot: true);
                foreach (var registration in internalRoot)
                {
                    root.Registrations[registration.Key] = registration.Value;
                }

                GameScopes.CurrentSetCore(root);
                _root = root;
            }
        }
    }

    public static T Resolve<T>(string key, params object[] args)
    {
        Initialize();
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var arguments = args ?? Array.Empty<object>();

        Func<object[], object>? factory;
        bool scopeChainIsKnown;

        // Под локом — только поиск регистрации. Вызов фабрики — вне лока,
        // иначе фабрика, обратившаяся к контейнеру, упрётся в рекурсию лока.
        using (ReadScopeLock())
        {
            EnsureThreadScope();
            (factory, scopeChainIsKnown) = FindRegistration(key);
        }

        if (factory is not null)
        {
            return InvokeFactory<T>(factory, arguments);
        }

        if (scopeChainIsKnown)
        {
            throw new InvalidOperationException(
                $"IoC dependency '{key}' is not registered in the current scope " +
                "or its parents.");
        }

        // Совместимость: текущий scope установлен в контейнер напрямую и движку
        // неизвестен — делегируем в App.Ioc. ScopeLock здесь не удерживается:
        // он защищает словарь регистраций корневого scope, а не потоковое
        // состояние чужого контейнера, и его удержание превращало законный
        // вызов контейнера в LockRecursionException, если фабрика обращалась к
        // GameIoC.Register (write-lock под read-lock). Вместо лока на время
        // разрешения выставляется _resolveDepth: регистрация из тела фабрики
        // даёт понятную InvalidOperationException на любом пути.
        return InvokeForeignContainer<T>(key, arguments);
    }

    /// <summary>
    /// Делегирование в контейнер преподавателя, когда текущий scope движку
    /// неизвестен. ScopeLock не удерживается (см. <see cref="Resolve{T}"/>), но
    /// на время вызова действует признак «идёт разрешение зависимости», поэтому
    /// <see cref="Register"/> и <see cref="RegisterInScope"/> из тела фабрики
    /// сообщают о запрете регистрации во время разрешения, а не о рекурсии лока.
    /// </summary>
    private static T InvokeForeignContainer<T>(string key, object[] args)
    {
        _resolveDepth++;
        try
        {
            return App.Ioc.Resolve<T>(key, args);
        }
        finally
        {
            _resolveDepth--;
        }
    }

    public static object Resolve(string key, params object[] args) =>
        Resolve<object>(key, args);

    internal static void RememberScope(IScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        if (scope is IRawScope rawScope && rawScope.Raw is not null)
        {
            ScopesByRaw[rawScope.Raw] = scope;
        }
    }

    internal static bool TryGetRegisteredScope(object raw, out IScope scope) =>
        ScopesByRaw.TryGetValue(raw, out scope!);

    private static void EnsureThreadScope()
    {
        if (_internalRoot is null || _root is null)
        {
            return;
        }

        var raw = App.Ioc.Resolve<object>("IoC.Scope.Current");
        if (ReferenceEquals(raw, _internalRoot))
        {
            GameScopes.CurrentSetCore(_root);
        }
    }

    /// <summary>
    /// Ищет фабрику по цепочке scope, начиная с текущего. Возвращает флаг,
    /// известна ли цепочка целиком: если нет, вызывающий обязан делегировать
    /// в контейнер, а не объявлять зависимость отсутствующей.
    /// </summary>
    private static (Func<object[], object>? Factory, bool ScopeChainIsKnown)
        FindRegistration(string key)
    {
        var raw = App.Ioc.Resolve<object>("IoC.Scope.Current");

        if (!ScopesByRaw.TryGetValue(raw, out var scope))
        {
            if (raw is not IScope directScope)
            {
                return (null, false);
            }

            scope = directScope;
        }

        var current = scope;

        while (current is not null)
        {
            if (current is not IRawScope rawScope ||
                rawScope.Raw is not IDictionary<string, Func<object[], object>> registrations)
            {
                return (null, false);
            }

            if (registrations.TryGetValue(key, out var factory))
            {
                return (factory, true);
            }

            current = current.Parent;
        }

        return (null, true);
    }

    private static T InvokeFactory<T>(Func<object[], object> factory, object[] args)
    {
        _resolveDepth++;
        try
        {
            return (T)factory(args);
        }
        finally
        {
            _resolveDepth--;
        }
    }

    private static void EnsureNoActiveResolve(string key)
    {
        if (_resolveDepth > 0)
        {
            throw new InvalidOperationException(
                $"IoC dependency '{key}' cannot be registered while a dependency is " +
                "being resolved on this thread: registration from inside a factory is " +
                "forbidden. Register the dependency before resolving it.");
        }
    }

    public static void Register(string key, Func<object[], object> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        EnsureNoActiveResolve(key);
        Initialize();

        using (WriteScopeLock())
        {
            EnsureThreadScope();
            var command = App.Ioc.Resolve<App.ICommand>("IoC.Register", key, factory);
            command.Execute();
        }
    }

    public static void RegisterInScope(IScope scope, string key, Func<object[], object> factory)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        EnsureNoActiveResolve(key);

        var rawScope = scope as IRawScope
            ?? throw new ArgumentException(
                $"Scope must implement {nameof(IRawScope)} to expose the container " +
                $"registration dictionary, got '{scope.GetType().FullName}'.",
                nameof(scope));

        if (rawScope.Raw is not IDictionary<string, Func<object[], object>>)
        {
            throw new ArgumentException(
                $"Scope '{scope.GetType().FullName}' returned " +
                $"'{rawScope.Raw?.GetType().FullName ?? "null"}' as {nameof(IRawScope.Raw)}; " +
                $"expected {nameof(IDictionary<string, Func<object[], object>>)}.",
                nameof(scope));
        }

        var previous = GameScopes.Current;
        using (WriteScopeLock())
        {
            GameScopes.CurrentSetCore(scope);
            try
            {
                var command = App.Ioc.Resolve<App.ICommand>("IoC.Register", key, factory);
                command.Execute();
            }
            finally
            {
                GameScopes.CurrentSetCore(previous);
            }
        }
    }

    private sealed class ScopeLockReleaser(ReaderWriterLockSlim scopeLock, bool write) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (write)
            {
                scopeLock.ExitWriteLock();
            }
            else
            {
                scopeLock.ExitReadLock();
            }
        }
    }
}
