namespace GameEngine.Abstractions;

/// <summary>Игровой объект с идентификатором, типом и набором свойств.</summary>
public interface IGameItem
{
    string Id { get; }

    string Type { get; }

    IReadOnlyDictionary<string, object?> Properties { get; }
}

/// <summary>
/// Расширение объекта, которое умеет менять property bag. Отдельный порт нужен,
/// чтобы адаптеры и DSL не зависели от конкретного <see cref="GameItem"/>.
/// </summary>
public interface IMutableGameItem : IGameItem
{
    object? GetProperty(string propertyName);

    void SetProperty(string propertyName, object? value);

    bool HasProperty(string propertyName);
}
