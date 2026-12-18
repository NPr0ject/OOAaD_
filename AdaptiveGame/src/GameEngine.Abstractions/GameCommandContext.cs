namespace GameEngine.Abstractions;

/// <summary>
/// Контекст, который Builder передаёт фабрикам команд. Зависит только от узких
/// контрактов мира: хранилища объектов, набора уничтоженных объектов и RNG
/// (ISP). Полный агрегат <see cref="IGameWorld"/> здесь не нужен.
/// </summary>
public sealed class GameCommandContext : ICommandResolver
{
    public GameCommandContext(
        IGameObjectStore objectStore,
        IDestroyedObjectSet destroyedObjects,
        IRandomState randomState,
        IScope scope,
        IAdapterFactory adapters,
        IGameEventSink events)
    {
        ObjectStore = objectStore ?? throw new ArgumentNullException(nameof(objectStore));
        DestroyedObjects = destroyedObjects
            ?? throw new ArgumentNullException(nameof(destroyedObjects));
        RandomState = randomState ?? throw new ArgumentNullException(nameof(randomState));
        Scope = scope ?? throw new ArgumentNullException(nameof(scope));
        Adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        Events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public IGameObjectStore ObjectStore { get; }

    public IDestroyedObjectSet DestroyedObjects { get; }

    public IRandomState RandomState { get; }

    public IScope Scope { get; }

    public IAdapterFactory Adapters { get; }

    public IGameEventSink Events { get; }

    public ICommand Resolve(string key, params object[] args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Scope.Resolve(key, args) as ICommand
            ?? throw new InvalidOperationException(
                $"Dependency '{key}' did not resolve to {nameof(ICommand)}.");
    }

    public IGameItem RequireItem(object? value)
    {
        return value switch
        {
            IGameItem item => item,
            string id => ObjectStore.Find(id)
                ?? throw new KeyNotFoundException($"Game item '{id}' was not found."),
            _ => throw new ArgumentException(
                $"Expected IGameItem or item id, got '{value?.GetType().FullName ?? "null"}'.",
                nameof(value))
        };
    }
}
