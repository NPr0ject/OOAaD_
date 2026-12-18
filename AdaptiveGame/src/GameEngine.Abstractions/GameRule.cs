namespace GameEngine.Abstractions;

/// <summary>
/// Контекст применения правил после выполнения команды и до увеличения tick.
/// Правило получает узкие виды мира (<see cref="IGameState"/>,
/// <see cref="IGameObjectStore"/>, <see cref="IDestroyedObjectSet"/>,
/// <see cref="IMatchmakingState"/>, <see cref="IRandomState"/>), поэтому зависит
/// только от той части состояния, которая ему действительно нужна (ISP).
/// </summary>
public sealed class GameRuleContext
{
    public GameRuleContext(
        IGameWorld world,
        IScope scope,
        IAdapterFactory adapters,
        IGameEventSink events,
        CommandEnvelope? command)
    {
        ArgumentNullException.ThrowIfNull(world);

        State = world;
        Objects = world;
        Destroyed = world;
        Matchmaking = world;
        RandomState = world;
        Scope = scope ?? throw new ArgumentNullException(nameof(scope));
        Adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        Events = events ?? throw new ArgumentNullException(nameof(events));
        Command = command;
    }

    public IGameState State { get; }

    public IGameObjectStore Objects { get; }

    public IDestroyedObjectSet Destroyed { get; }

    public IMatchmakingState Matchmaking { get; }

    public IRandomState RandomState { get; }

    public IScope Scope { get; }

    public IAdapterFactory Adapters { get; }

    public IGameEventSink Events { get; }

    public CommandEnvelope? Command { get; }

    public IGameItem RequireItem(object? value)
    {
        return value switch
        {
            IGameItem item => item,
            string id => Objects.Find(id)
                ?? throw new KeyNotFoundException($"Game item '{id}' was not found."),
            _ => throw new ArgumentException(
                $"Expected IGameItem or item id, got '{value?.GetType().FullName ?? "null"}'.",
                nameof(value))
        };
    }
}

/// <summary>Правило мира, применяемое после каждой команды.</summary>
public interface IGameRule
{
    string Name { get; }

    void Apply(GameRuleContext context);
}

/// <summary>Правило из делегата — удобно для policy-библиотек и тестов.</summary>
public sealed class DelegateGameRule : IGameRule
{
    private readonly Action<GameRuleContext> _apply;

    public DelegateGameRule(string name, Action<GameRuleContext> apply)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        Name = name;
    }

    public string Name { get; }

    public void Apply(GameRuleContext context) => _apply(context);
}
