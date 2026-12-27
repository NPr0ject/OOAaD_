using System.Reflection;

namespace GameEngine.Abstractions;

/// <summary>Читает свойства игрового объекта по ключу контракта (узкий порт чтения).</summary>
public interface IGameItemPropertyReader
{
    object? Read(IGameItem item, PropertyKey key);

    bool TryRead(IGameItem item, PropertyKey key, out object? value);
}

/// <summary>Пишет свойства игрового объекта по ключу контракта (узкий порт записи).</summary>
public interface IGameItemPropertyWriter
{
    void Write(IGameItem item, PropertyKey key, object? value);

    bool TryWrite(IGameItem item, PropertyKey key, object? value);
}

/// <summary>
/// Читает и пишет свойства игрового объекта по стратегиям. Агрегат двух узких
/// портов: диспетчер свойств адаптера зависит от чтения и записи раздельно (ISP).
/// </summary>
public interface IGameItemPropertyAccessor : IGameItemPropertyReader, IGameItemPropertyWriter
{
}

/// <summary>Обработчик метода адаптера, если метод не делегируется CLR-объекту.</summary>
public interface IAdapterMethodHandler
{
    object? Invoke(IGameItem item, MethodInfo method, object?[] args);
}

/// <summary>Создаёт адаптеры, реализующие интерфейс поверх <see cref="IGameItem"/>.</summary>
public interface IAdapterFactory
{
    T Create<T>(IGameItem item) where T : class;
}
