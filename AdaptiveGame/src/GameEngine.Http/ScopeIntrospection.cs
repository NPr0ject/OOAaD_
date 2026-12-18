using GameEngine.Abstractions;
using GameEngine.IoC;

namespace GameEngine.Http;

/// <summary>Одна регистрация в scope (для дашборда).</summary>
public sealed record ScopeRegistrationView(string Key);

/// <summary>Узел дерева scope: id, родитель, признак root, регистрации.</summary>
public sealed record ScopeView(
    string Id,
    string? ParentId,
    bool IsRoot,
    int Depth,
    IReadOnlyList<ScopeRegistrationView> Registrations);

/// <summary>
/// Скоупы, видимые снаружи: дерево root → game scope с registrations,
/// thread → scope карта многопоточного исполнения и текущий scope потока,
/// обслужившего последний HTTP-запрос.
/// </summary>
public sealed record ScopesState(
    IReadOnlyList<ScopeView> Scopes,
    IReadOnlyDictionary<int, string> ThreadScopeMap,
    string CurrentThreadScopeId);

public static class ScopeIntrospection
{
    /// <summary>
    /// Дерево scope от root до game scope данной сессии + карта потоков.
    /// Регистрации показываются списком ключей (без фабрик — фабрики не
    /// сериализуются по NFR-08).
    /// </summary>
    public static ScopesState Describe(IScope gameScope)
    {
        ArgumentNullException.ThrowIfNull(gameScope);

        var chain = new List<(IScope Scope, IReadOnlyList<ScopeRegistrationView> Registrations)>();
        var current = gameScope;
        while (current is not null)
        {
            chain.Add((current, current.RegistrationKeys
                .OrderBy(key => key, StringComparer.Ordinal)
                .Select(key => new ScopeRegistrationView(key))
                .ToArray()));

            current = current.Parent;
        }

        chain.Reverse();

        var views = chain
            .Select((entry, depth) => new ScopeView(
                entry.Scope.Id,
                entry.Scope.Parent?.Id,
                entry.Scope.IsRoot,
                depth,
                entry.Registrations))
            .ToArray();

        var map = GameScopes.ThreadScopeMap;
        return new ScopesState(
            views,
            map,
            map.TryGetValue(Environment.CurrentManagedThreadId, out var currentScopeId)
                ? currentScopeId
                : GameScopes.Root.Id);
    }
}
