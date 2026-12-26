namespace GameEngine.Abstractions;

/// <summary>
/// Стратегия чтения свойства адаптера. Read-only стратегия реализует только
/// этот контракт и не обязана уметь писать (ISP).
/// </summary>
public interface IReadPropertyStrategy
{
    /// <summary>
    /// Сообщает, есть ли у стратегии парная операция записи. По умолчанию
    /// <c>true</c>: полная стратегия реализует и <see cref="IWritePropertyStrategy"/>,
    /// а read-only стратегия переопределяет значение на <c>false</c>.
    /// </summary>
    bool CanWrite => true;

    object? Read(IGameItem item, PropertyKey key);
}

/// <summary>Стратегия записи свойства адаптера.</summary>
public interface IWritePropertyStrategy
{
    void Write(IGameItem item, PropertyKey key, object? value);
}

/// <summary>
/// Полная стратегия чтения и записи. Агрегат-наследник сохранён для
/// совместимости: существующие стратегии и <see cref="PropertyStrategyAttribute"/>
/// продолжают работать без изменений.
/// </summary>
public interface IPropertyStrategy : IReadPropertyStrategy, IWritePropertyStrategy;

/// <summary>
/// Удобная база для read-only стратегий: реализует только чтение, поэтому
/// запись через адаптер отклоняется понятной ошибкой доступа.
/// </summary>
public abstract class ReadOnlyPropertyStrategy : IReadPropertyStrategy
{
    public bool CanWrite => false;

    public abstract object? Read(IGameItem item, PropertyKey key);
}
