namespace GameEngine.Abstractions;

/// <summary>Контейнер регистраций с parent lookup.</summary>
public interface IScope
{
    string Id { get; }

    IScope? Parent { get; }

    bool IsRoot { get; }

    /// <summary>
    /// Ключи регистраций без доступа к делегатам. Нужны snapshot-инфраструктуре,
    /// чтобы не зависеть от того, что scope является словарём.
    /// </summary>
    IReadOnlyCollection<string> RegistrationKeys { get; }

    object Resolve(string key, params object[] args);

    void Register(string key, Func<object[], object> factory);
}

/// <summary>
/// Доступ к «сырому» scope контейнера (словарю регистраций) без приведения к
/// конкретному классу. Нужен адаптеру IoC, чтобы непрозрачные для движка
/// реализации <see cref="IScope"/> работали так же, как собственная.
/// </summary>
public interface IRawScope
{
    /// <summary>
    /// Словарь регистраций контейнера:
    /// <see cref="IDictionary{TKey, TValue}"/> с ключами-строками.
    /// </summary>
    object Raw { get; }
}
