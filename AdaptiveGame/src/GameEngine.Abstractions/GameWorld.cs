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
        AddCore(item, id => $"Game item '{id}' already exists.");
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
        MarkDestroyedCore(id, missing => new KeyNotFoundException($"Game item '{missing}' does not exist."));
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

        // randomState == null → RNG не трогаем; восстановление собственного
        // текущего состояния — безопасный no-op (State всегда ненулевой).
        Random.RestoreState(randomState ?? Random.State);

        Status = status;
        MatchmakingStatus = matchmakingStatus;
        Mode = mode;
        WinnerTeam = winnerTeam;
        Tick = tick;
        Sequence = sequence;

        foreach (var item in objects)
        {
            AddCore(item, id => $"Snapshot contains duplicate object id '{id}'.");
        }

        foreach (var id in destroyed)
        {
            MarkDestroyedCore(id, missing =>
                new InvalidOperationException($"Snapshot marks unknown object '{missing}' as destroyed."));
        }

        foreach (var pair in playerTeams)
        {
            _playerTeams[pair.Key] = pair.Value;
        }
    }

    private void AddCore(IGameItem item, Func<string, string> error)
    {
        if (!_objects.TryAdd(item.Id, item))
        {
            throw new InvalidOperationException(error(item.Id));
        }
    }

    private void MarkDestroyedCore(string id, Func<string, Exception> error)
    {
        if (!_objects.ContainsKey(id))
        {
            throw error(id);
        }

        _destroyed.Add(id);
    }
}
