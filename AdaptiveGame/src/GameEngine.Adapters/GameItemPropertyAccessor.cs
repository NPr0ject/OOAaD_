using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>
/// Читает/пишет свойства по стратегиям, затем fallback на auto.
/// Чтение резолвится как <see cref="IReadPropertyStrategy"/>, запись — как
/// <see cref="IWritePropertyStrategy"/>: read-only стратегия не обязана уметь
/// писать и регистрируется только в реестре чтения (ISP).
/// </summary>
public sealed class GameItemPropertyAccessor : IGameItemPropertyAccessor
{
    private readonly PropertyStrategyRegistry _registry;
    private readonly IReadPropertyStrategy _autoReader;
    private readonly IWritePropertyStrategy _autoWriter;

    public GameItemPropertyAccessor(PropertyStrategyRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));

        var auto = new AutoPropertyStrategy();
        _autoReader = auto;
        _autoWriter = auto;
    }

    public object? Read(IGameItem item, PropertyKey key) =>
        Readers[_registry.TryResolveReader(key, out var strategy)](strategy, _autoReader, item, key);

    private static readonly IReadOnlyDictionary<bool,
        Func<IReadPropertyStrategy?, IReadPropertyStrategy, IGameItem, PropertyKey, object?>> Readers =
        new Dictionary<bool, Func<IReadPropertyStrategy?, IReadPropertyStrategy, IGameItem, PropertyKey, object?>>
        {
            [true] = (strategy, _, item, key) => strategy!.Read(item, key),
            [false] = (_, auto, item, key) => auto.Read(item, key),
        };

    public void Write(IGameItem item, PropertyKey key, object? value)
    {
        // Записавшая стратегия есть — она и пишет; иначе запись уходит в auto
        // или отклоняется (read-only стратегия запрещает запись).
        _ = TryWrite(item, key, value) || Flow.Once(() => WriteAuto(item, key, value));
    }

    private void WriteAuto(IGameItem item, PropertyKey key, object? value)
    {
        Require.That(!_registry.TryResolveReader(key, out var reader), () => new NotSupportedException(
            $"Property '{key}' is read-only: strategy '{reader!.GetType().FullName}' " +
            "implements only IReadPropertyStrategy. Register an IWritePropertyStrategy " +
            "for this key to allow writes."));

        _autoWriter.Write(item, key, value);
    }

    public bool TryRead(IGameItem item, PropertyKey key, out object? value)
    {
        var resolved = _registry.TryResolveReader(key, out var strategy);
        value = strategy?.Read(item, key);
        return resolved;
    }

    public bool TryWrite(IGameItem item, PropertyKey key, object? value)
    {
        var resolved = _registry.TryResolveWriter(key, out var strategy);
        strategy?.Write(item, key, value);
        return resolved;
    }
}
