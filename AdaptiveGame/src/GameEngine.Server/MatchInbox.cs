using System.Collections.Frozen;
using GameEngine.Abstractions;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Serialization;

namespace GameEngine.Server;

/// <summary>Приём и тик одного матча разделяют блокировку, чтобы откат очереди
/// не затёр параллельно принятое сообщение. У других матчей свои блокировки.</summary>
internal sealed class MatchInbox
{
    private readonly LobbyControlPolicy _control;
    private readonly InMemoryGameEventSink _events = new();
    private readonly Func<IGameEventSink, GameBuilder> _create;
    private readonly Dictionary<long, MatchOutcome> _history = new();
    private readonly List<MatchEventView> _eventLog = new();
    private TimeSpan? _autoTickInterval;
    private int _nextEventIndex;
    private int _migrating;
    private int _migratingTarget = -1;

    public MatchInbox(Func<IGameEventSink, GameBuilder> create, LobbyPair? players = null,
        Action<GameBuildResult>? beforeStart = null, LobbyControlPolicy? control = null)
    {
        _control = control ?? SameTeam;
        _create = create;
        Players = players;
        Game = Build();
        beforeStart?.Invoke(Game);
        Game.Session.Start();
        _events.Clear();
    }

    public object Gate { get; } = new();
    public LobbyPair? Players { get; }
    public GameBuildResult Game { get; private set; }

    public GameBuildResult Build() => _create(_events)
        .WithAtomicSteps()
        .WithExceptionHandler(new ExceptionHandler { DefaultStrategy = new LogAndDropStrategy() })
        .Build();

    public RestartStatus Restart(GameServer server)
    {
        lock (Gate)
        {
            var previous = Game.Session;
            RestartStatus? restarted = null;
            _ = Game.World.Status == GameStatus.Running && previous.Queue.Count == 0 &&
                Flow.Once(() => restarted = RestartCore(server, previous));
            return restarted ?? RestartStatus.Conflict;
        }
    }

    private RestartStatus RestartCore(GameServer server, GameSession previous)
    {
        var snapshot = previous.Snapshot();
        try
        {
            Game = server.Restart(Game.Definition.Id, snapshot);
            // Номер последнего отказа может быть больше номера успешного шага.
            // Его нельзя повторно выдать новой команде после восстановления.
            _ = previous.Queue.LastEnqueuedSequence <= snapshot.Sequence ||
                RestoreOutgoing(previous, snapshot);
            previous.Stop();
            _ = _autoTickInterval is { } interval && Game.World.Status == GameStatus.Running &&
                Flow.Once(() => Game.Session.EnableAutoTick(interval));
            return RestartStatus.Restarted;
        }
        finally
        {
            // События инициализации и останова не принадлежат следующему ходу.
            _events.Clear();
        }
    }

    private bool RestoreOutgoing(GameSession previous, GameSnapshot snapshot)
    {
        Game.Session.Queue.Restore([], previous.Queue.LastEnqueuedSequence, snapshot.KnownIdempotencyKeys);
        return true;
    }

    /// <summary>Восстановление из внешнего снимка (админ-dump/restore): в отличие
    /// от <see cref="Restart(GameServer)"/> не требует тихого матча — снимок уже
    /// зафиксирован; порядок очереди и идемпотентность переносятся как при рестарте.</summary>
    public RestartStatus RestartFrom(GameServer server, GameSnapshot snapshot)
    {
        lock (Gate)
        {
            var previous = Game;
            Game = server.Restart(previous.Definition.Id, snapshot);
            var previousSession = previous.Session;
            _ = previousSession.Queue.LastEnqueuedSequence <= snapshot.Sequence ||
                RestoreOutgoing(previousSession, snapshot);
            previousSession.Stop();
            _events.Clear();
            _ = _autoTickInterval is { } interval && Game.World.Status == GameStatus.Running &&
                Flow.Once(() => Game.Session.EnableAutoTick(interval));
            return RestartStatus.Restarted;
        }
    }

    /// <summary>Сбрасывает матч в исходное состояние (новая сессия с тем же описанием).</summary>
    public RestartStatus Reset(GameServer server)
    {
        lock (Gate)
        {
            var previous = Game;
            previous.Session.DisableAutoTick();
            previous.Session.Stop();
            Game = Build();
            Game.Session.Start();
            _events.Clear();
            _history.Clear();
            _eventLog.Clear();
            _nextEventIndex = 0;
            _migrating = 0;
            _migratingTarget = -1;
            _autoTickInterval = null;
            server.Detach(previous.Definition.Id);
            server.Attach(Game);
            return RestartStatus.Restarted;
        }
    }

    public bool CanAccess(string? accountId) =>
        Players is not { } pair || pair.First == accountId || pair.Second == accountId;

    public bool IsMigrating => Volatile.Read(ref _migrating) != 0;

    public int MigratingTarget => Volatile.Read(ref _migratingTarget);

    /// <summary>Начинает заморозку матча перед переносом; false — уже мигрирует.</summary>
    public bool TryBeginMigration(int targetWorkerId)
    {
        lock (Gate)
        {
            var begun = false;
            _ = IsMigrating || Flow.Once(() =>
            {
                Volatile.Write(ref _migratingTarget, targetWorkerId);
                Volatile.Write(ref _migrating, 1);
                begun = true;
            });
            return begun;
        }
    }

    public void AbortMigration()
    {
        lock (Gate)
        {
            Volatile.Write(ref _migrating, 0);
            Volatile.Write(ref _migratingTarget, -1);
        }
    }

    public void CompleteMigration()
    {
        lock (Gate)
        {
            Volatile.Write(ref _migrating, 0);
            Volatile.Write(ref _migratingTarget, -1);
            _events.Publish(new GameEvent(
                "GameMigrated",
                $"Match '{Game.Definition.Id}' moved to another worker.",
                new Dictionary<string, object?> { ["gameId"] = Game.Definition.Id }));
        }
    }

    private static bool SameTeam(string team, IGameItem item) =>
        item.Properties.GetValueOrDefault("Team") is string objectTeam && team == objectTeam;

    private bool CanControl(string? accountId, string objectId) =>
        Players is null ||
        (accountId is not null && CanAccess(accountId) &&
         Game.World.PlayerTeams.TryGetValue(accountId, out var team) &&
         Game.World.Find(objectId) is { } item && _control(team, item));

    public MatchReceipt? Submit(MatchCommand command, string? accountId)
    {
        var migrating = MigratingReceipts[Volatile.Read(ref _migrating) != 0];
        return migrating ?? SubmitCore(command, accountId);
    }

    private static readonly IReadOnlyDictionary<bool, MatchReceipt?> MigratingReceipts =
        new Dictionary<bool, MatchReceipt?>
        {
            [true] = new MatchReceipt(EnqueueStatus.RejectedMigrating, null),
            [false] = null,
        };

    private MatchReceipt? SubmitCore(MatchCommand command, string? accountId)
    {
        // Под Gate проверяем текущий мир до валидации DSL и резервирования ключа.
        var invalid = string.IsNullOrWhiteSpace(command.Key) ||
            string.IsNullOrWhiteSpace(command.ObjectId) ||
            string.IsNullOrWhiteSpace(command.IdempotencyKey);
        var allowed = CanControl(accountId, command.ObjectId);
        return SubmissionGuards[(invalid, allowed)](this, command, accountId);
    }

    private static readonly IReadOnlyDictionary<(bool Invalid, bool Allowed),
        Func<MatchInbox, MatchCommand, string?, MatchReceipt?>> SubmissionGuards =
        new Dictionary<(bool Invalid, bool Allowed),
            Func<MatchInbox, MatchCommand, string?, MatchReceipt?>>
        {
            [(true, true)] = (_, _, _) => InvalidCommandReceipt,
            [(true, false)] = (_, _, _) => InvalidCommandReceipt,
            [(false, false)] = (_, _, _) => null,
            [(false, true)] = (inbox, command, accountId) => inbox.SubmitValidated(command, accountId),
        };

    private static readonly MatchReceipt InvalidCommandReceipt =
        new(EnqueueStatus.RejectedInvalid, null);

    private MatchReceipt? SubmitValidated(MatchCommand command, string? accountId)
    {
        // Копия аргументов: валидация DSL не должна видеть чужой словарь.
        var arguments = command.Arguments?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        var error = Game.ValidateArguments(command.ObjectId, command.Key, arguments);
        // Валидация DSL и резервирование objectId не проходят вместе.
        MatchReceipt? rejected = null;
        _ = (error is not null || !arguments.TryAdd("objectId", command.ObjectId)) &&
            Flow.Once(() => rejected = Reject(error ?? "Reserved argument 'objectId'."));
        return rejected ?? EnqueueAndRecord(command, arguments);
    }

    private static MatchReceipt Reject(string error) =>
        new(EnqueueStatus.RejectedInvalid, null) { Error = error };

    private MatchReceipt? EnqueueAndRecord(MatchCommand command, Dictionary<string, object?> arguments)
    {
        var result = Game.Session.Enqueue(command.Key, arguments, command.IdempotencyKey);
        // Принятая команда запоминается как исход ожидания.
        _ = result.Envelope is not { } envelope || RememberAccepted(envelope);
        return new MatchReceipt(result.Status, result.Envelope?.Sequence);
    }

    private bool RememberAccepted(CommandEnvelope envelope)
    {
        _history[envelope.Sequence] =
            new MatchOutcome(envelope.Sequence, "Accepted", Game.World.Tick, [], null);
        return true;
    }

    public MatchOutcome? Find(long sequence)
    {
        lock (Gate)
        {
            var outcome = _history.GetValueOrDefault(sequence);
            // Матч мог завершиться на предыдущей команде, пока эта ждала в очереди.
            _ = outcome is { Status: "Accepted" } && Game.World.Status != GameStatus.Running &&
                Flow.Once(() => outcome = outcome with
                    { Status = "NotExecuted", Tick = Game.World.Tick });
            return outcome;
        }
    }

    /// <summary>Снимок состояния матча для HTTP/админ-API.</summary>
    public MatchStateView Describe(int placement)
    {
        lock (Gate)
        {
            return new MatchStateView(
                Game.Definition.Id,
                Game.World.Status.ToString(),
                Game.World.Tick,
                Game.World.Sequence,
                Game.Session.Queue.Count,
                Game.Session.IsAutoTickEnabled,
                Convert.ToInt32(_autoTickInterval?.TotalMilliseconds ?? 0),
                Game.World.WinnerTeam,
                placement,
                Game.World.Objects
                    .OrderBy(item => item.Id, StringComparer.Ordinal)
                    .Select(item => new MatchObjectView(
                        item.Id,
                        item.Type,
                        Game.World.IsDestroyed(item.Id),
                        new Dictionary<string, object?>(item.Properties, StringComparer.OrdinalIgnoreCase),
                        Game.CommandsFor(item.Type)))
                    .ToArray());
        }
    }

    /// <summary>Сводка по матчу без списка объектов.</summary>
    public MatchSummaryView Summary(int placement)
    {
        var state = Describe(placement);
        return new MatchSummaryView(
            state.Id,
            state.Status,
            state.Tick,
            state.Sequence,
            state.QueueCount,
            state.AutoTick,
            state.WinnerTeam,
            state.Placement);
    }

    /// <summary>Лента событий матча после индекса; хранится ограниченный хвост.</summary>
    public MatchEventFeedView Events(int after)
    {
        lock (Gate)
        {
            return new MatchEventFeedView(
                _eventLog.Count,
                _eventLog.Where(item => item.Index > after).TakeLast(100).ToArray());
        }
    }

    /// <summary>Включает автотик матча; возвращает false, если матч не Running.</summary>
    public bool EnableAutoTick(TimeSpan interval)
    {
        Require.That(interval > TimeSpan.Zero,
            () => new ArgumentOutOfRangeException(nameof(interval), "Auto tick interval must be positive."));
        lock (Gate)
        {
            var enabled = false;
            _ = Game.World.Status == GameStatus.Running && Flow.Once(() =>
            {
                Game.Session.DisableAutoTick();
                Game.Session.EnableAutoTick(interval);
                _autoTickInterval = interval;
                enabled = true;
            });
            return enabled;
        }
    }

    /// <summary>Останавливает автотик матча.</summary>
    public void DisableAutoTick()
    {
        lock (Gate)
        {
            Game.Session.DisableAutoTick();
            _autoTickInterval = null;
        }
    }

    // Вызывается воркером под Gate сразу после Tick, до следующей команды.
    public void Record(TickResult result)
    {
        _ = result.Envelope is not { } envelope || RecordOutcome(envelope, result);
    }

    private bool RecordOutcome(CommandEnvelope envelope, TickResult result)
    {
        var status = result.Error switch
        {
            null => "Applied",
            CommandRejectedException => "Rejected",
            _ => "Failed"
        };
        var id = envelope.Arguments.GetValueOrDefault("objectId") as string;
        IGameItem? item = null;
        _ = id is { } objectId && Flow.Once(() => item = Game.World.Find(objectId));
        var properties = item?.Properties
            .Where(pair => pair.Value is string or bool or int or long or double or Vector2 or Angle)
            .ToFrozenDictionary();
        var events = _events.CopyEvents();
        foreach (var gameEvent in events)
        {
            _eventLog.Add(new MatchEventView(
                _nextEventIndex++,
                gameEvent.Type,
                gameEvent.Message,
                EventData(gameEvent.Data)));
        }

        while (_eventLog.Count > 500)
        {
            _eventLog.RemoveAt(0);
        }

        var eventNames = events.Select(e => e.Type)
            .Where(type => type != "GameSoftStopped").ToList().AsReadOnly();
        _history[envelope.Sequence] = new MatchOutcome(envelope.Sequence, status, Game.World.Tick,
            eventNames, properties);
        _events.Clear();
        _history.Remove(envelope.Sequence - Game.Session.Queue.MaxSize);
        return true;
    }

    /// <summary>Значения события: примитивы остаются, прочее приводится к строке.</summary>
    private static IReadOnlyDictionary<string, object?> EventData(IReadOnlyDictionary<string, object?>? data) =>
        EventValueSources[data is not null](data)
            .ToDictionary(
                pair => pair.Key,
                pair => JsonSafeValues[pair.Value is null or string or int or long or double or bool](pair.Value),
                StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<bool, Func<IReadOnlyDictionary<string, object?>?, IEnumerable<KeyValuePair<string, object?>>>>
        EventValueSources = new Dictionary<bool, Func<IReadOnlyDictionary<string, object?>?, IEnumerable<KeyValuePair<string, object?>>>>
        {
            [true] = data => data!,
            [false] = _ => Array.Empty<KeyValuePair<string, object?>>(),
        };

    private static readonly IReadOnlyDictionary<bool, Func<object?, object?>> JsonSafeValues =
        new Dictionary<bool, Func<object?, object?>>
        {
            [true] = value => value,
            [false] = value => value?.ToString(),
        };

    public void Close()
    {
        lock (Gate)
        {
            // Останов запрашивается только для живого матча.
            _ = Game.World.Status != GameStatus.Running || RequestStopAndClear();
        }
    }

    private bool RequestStopAndClear()
    {
        Game.Session.RequestSoftStop();
        _events.Clear();
        return true;
    }
}
