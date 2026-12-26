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

        if (!RegistrationExists(key))
        {
            throw new InvalidOperationException(
                $"Dependency '{key}' is not registered in scope '{Id}' or its parents.");
        }

        // Явная проверка наличия ключа выше нужна, чтобы отсутствие регистрации
        // не подменяло прикладное исключение из тела фабрики: контейнер сообщает
        // об отсутствии ключа обычным Exception без собственного типа.
        return new DependencyResolver(_registrations).Resolve(key, args);
    }

    public void Register(string key, Func<object[], object> factory) =>
        GameIoC.RegisterInScope(this, key, factory);

    private bool RegistrationExists(string key)
    {
        var current = (IScope?)this;

        while (current is not null)
        {
            if (current is IRawScope rawScope &&
                rawScope.Raw is IDictionary<string, Func<object[], object>> registrations &&
                registrations.ContainsKey(key))
            {
                return true;
            }

            current = current.Parent;
        }

        return false;
    }
}
