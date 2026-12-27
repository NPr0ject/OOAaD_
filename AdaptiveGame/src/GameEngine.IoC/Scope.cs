using App.Scopes;
using GameEngine.Abstractions;

namespace GameEngine.IoC;

/// <summary>
/// Scope преподавательского IoC. Регистрации хранятся в собственном словаре
/// (композиция вместо наследования <see cref="Dictionary{TKey, TValue}"/>),
/// поэтому scope — обычный <see cref="IScope"/>, а не словарь с открытым
/// индексатором. Parent lookup эмулирует <see cref="DependencyResolver"/>: он
/// идёт по цепочке словарей через регистрацию <c>IoC.Scope.Parent</c>.
/// </summary>
public sealed class Scope : IScope, IRawScope
{
    private readonly Dictionary<string, Func<object[], object>> _registrations;

    internal Scope(string id, IScope? parent, bool isRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        Id = id;
        Parent = parent;
        IsRoot = isRoot;
        _registrations = new Dictionary<string, Func<object[], object>>(StringComparer.Ordinal);
    }

    public string Id { get; }

    public IScope? Parent { get; }

    public bool IsRoot { get; }

    public IReadOnlyCollection<string> RegistrationKeys => _registrations.Keys.ToArray();

    public object Raw => _registrations;

    /// <summary>Регистрации scope: копирование при создании и parent lookup.</summary>
    internal Dictionary<string, Func<object[], object>> Registrations => _registrations;

    public object Resolve(string key, params object[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        Require.That(RegistrationExists(key), () => new InvalidOperationException(
            $"Dependency '{key}' is not registered in scope '{Id}' or its parents."));

        // Явная проверка наличия ключа выше нужна, чтобы отсутствие регистрации
        // не подменяло прикладное исключение из тела фабрики: контейнер сообщает
        // об отсутствии ключа обычным Exception без собственного типа.
        return new DependencyResolver(_registrations).Resolve(key, args);
    }

    public void Register(string key, Func<object[], object> factory) =>
        GameIoC.RegisterInScope(this, key, factory);

    private bool RegistrationExists(string key)
    {
        // Подъём по цепочке: ключ существует, если он найден хотя бы в одном
        // «сыром» словаре регистраций; scope без словаря просто пропускается.
        var current = (IScope?)this;
        var exists = false;
        while (current is not null && !exists)
        {
            var registrations = (current as IRawScope)?.Raw
                as IDictionary<string, Func<object[], object>>;
            exists = registrations is not null && registrations.ContainsKey(key);
            current = current.Parent;
        }

        return exists;
    }
}
