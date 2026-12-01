namespace GameEngine.Abstractions;

/// <summary>
/// Каноническая реализация мира. Помимо агрегата <see cref="IGameWorld"/>
/// реализует порт полного восстановления <see cref="IRestorableWorldState"/>:
/// транзакционный откат в Runtime работает через порт, а не через проверку
/// конкретного типа (находка №9).
/// </summary>
public sealed class GameWorld : IGameWorld, IRestorableWorldState
{
    private readonly Dictionary<string, IGameItem> _objects = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _playerTeams = new(StringComparer.Ordinal);
    private readonly HashSet<string> _destroyed = new(StringComparer.Ordinal);

    public GameWorld(GameRandom? random = null)
    {
        Random = random ?? new GameRandom();
    }

    public GameStatus Status { get; set; } = GameStatus.Created;

    public MatchmakingStatus MatchmakingStatus { get; set; } = MatchmakingStatus.Idle;

    public string? Mode { get; set; }

    public string? WinnerTeam { get; set; }

    public int Tick { get; set; }

    public long Sequence { get; set; }

    public GameRandom Random { get; }

    public IReadOnlyCollection<IGameItem> Objects => _objects.Values;

    public IReadOnlyCollection<string> Destroyed => _destroyed;

    public IReadOnlyDictionary<string, string> PlayerTeams => _playerTeams;

    public void AssignPlayer(string playerId, string team)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(team);
        _playerTeams[playerId] = team;
    }

    public IGameItem? Find(string id) =>
        _objects.TryGetValue(id, out var item) ? item : null;

    public void Add(IGameItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_objects.TryAdd(item.Id, item))
        {
            throw new InvalidOperationException($"Game item '{item.Id}' already exists.");
        }
    }

    public bool Remove(string id)
    {
        _destroyed.Remove(id);
        return _objects.Remove(id);
    }

    public IEnumerable<IGameItem> FindByType(string type) =>
        _objects.Values.Where(item =>
            string.Equals(item.Type, type, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<IGameItem> Alive() =>
        _objects.Values.Where(item => !_destroyed.Contains(item.Id));

    public void MarkDestroyed(string id)
    {
        if (!_objects.ContainsKey(id))
        {
            throw new KeyNotFoundException($"Game item '{id}' does not exist.");
        }

        _destroyed.Add(id);
    }

    public bool UnmarkDestroyed(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _destroyed.Remove(id);
    }

    public bool IsDestroyed(string id) => _destroyed.Contains(id);

    /// <summary>
    /// Полностью заменяет состояние мира. Используется snapshot/migration,
    /// а не игровыми командами.
    /// </summary>
    public void RestoreState(
        GameStatus status,
        MatchmakingStatus matchmakingStatus,
        string? mode,
        string? winnerTeam,
        int tick,
        long sequence,
        IEnumerable<IGameItem> objects,
        IEnumerable<string> destroyed,
        IEnumerable<KeyValuePair<string, string>> playerTeams,
        ulong? randomState = null)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(destroyed);
        ArgumentNullException.ThrowIfNull(playerTeams);

        _objects.Clear();
        _destroyed.Clear();
        _playerTeams.Clear();

        if (randomState.HasValue)
        {
            Random.RestoreState(randomState.Value);
        }

        Status = status;
        MatchmakingStatus = matchmakingStatus;
        Mode = mode;
        WinnerTeam = winnerTeam;
        Tick = tick;
        Sequence = sequence;

        foreach (var item in objects)
        {
            if (!_objects.TryAdd(item.Id, item))
            {
                throw new InvalidOperationException(
                    $"Snapshot contains duplicate object id '{item.Id}'.");
            }
        }

        foreach (var id in destroyed)
        {
            if (!_objects.ContainsKey(id))
            {
                throw new InvalidOperationException(
                    $"Snapshot marks unknown object '{id}' as destroyed.");
            }

            _destroyed.Add(id);
        }

        foreach (var pair in playerTeams)
        {
            _playerTeams[pair.Key] = pair.Value;
        }
    }
}
