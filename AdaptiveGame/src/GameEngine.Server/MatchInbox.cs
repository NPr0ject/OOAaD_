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
            return RestartStatus.Restarted;
        }
    }

    public bool CanAccess(string? accountId) =>
        Players is not { } pair || pair.First == accountId || pair.Second == accountId;

    private static bool SameTeam(string team, IGameItem item) =>
        item.Properties.GetValueOrDefault("Team") is string objectTeam && team == objectTeam;

    private bool CanControl(string? accountId, string objectId) =>
        Players is null ||
        (accountId is not null && CanAccess(accountId) &&
         Game.World.PlayerTeams.TryGetValue(accountId, out var team) &&
         Game.World.Find(objectId) is { } item && _control(team, item));

    public MatchReceipt? Submit(MatchCommand command, string? accountId)
    {
        // Под Gate проверяем текущий мир до валидации DSL и резервирования ключа.
        switch ((command, accountId))
        {
            case { } when string.IsNullOrWhiteSpace(command.Key) ||
                string.IsNullOrWhiteSpace(command.ObjectId) ||
                string.IsNullOrWhiteSpace(command.IdempotencyKey):
                return new MatchReceipt(EnqueueStatus.RejectedInvalid, null);

            case { } when !CanControl(accountId, command.ObjectId):
                return null;
        }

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
        var events = _events.Events.Select(e => e.Type)
            .Where(type => type != "GameSoftStopped").ToList().AsReadOnly();
        _history[envelope.Sequence] = new MatchOutcome(envelope.Sequence, status, Game.World.Tick,
            events, properties);
        _events.Clear();
        _history.Remove(envelope.Sequence - Game.Session.Queue.MaxSize);
        return true;
    }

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
