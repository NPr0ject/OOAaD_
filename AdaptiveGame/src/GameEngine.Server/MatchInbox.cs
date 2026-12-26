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
            if (Game.World.Status != GameStatus.Running || previous.Queue.Count != 0)
            {
                return RestartStatus.Conflict;
            }

            var snapshot = previous.Snapshot();
            try
            {
                Game = server.Restart(Game.Definition.Id, snapshot);
                // Номер последнего отказа может быть больше номера успешного шага.
                // Его нельзя повторно выдать новой команде после восстановления.
                if (previous.Queue.LastEnqueuedSequence > snapshot.Sequence)
                {
                    Game.Session.Queue.Restore([], previous.Queue.LastEnqueuedSequence,
                        snapshot.KnownIdempotencyKeys);
                }
                previous.Stop();
                return RestartStatus.Restarted;
            }
            finally
            {
                // События инициализации и останова не принадлежат следующему ходу.
                _events.Clear();
            }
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
        if (string.IsNullOrWhiteSpace(command.Key) || string.IsNullOrWhiteSpace(command.ObjectId)
            || string.IsNullOrWhiteSpace(command.IdempotencyKey))
        {
            return new MatchReceipt(EnqueueStatus.RejectedInvalid, null);
        }

        // Под Gate проверяем текущий мир до валидации DSL и резервирования ключа.
        if (!CanControl(accountId, command.ObjectId))
        {
            return null;
        }

        var arguments = command.Arguments is null
            ? new Dictionary<string, object?>(StringComparer.Ordinal)
            : new Dictionary<string, object?>(command.Arguments, StringComparer.Ordinal);
        var error = Game.ValidateArguments(command.ObjectId, command.Key, arguments);
        if (error is not null || !arguments.TryAdd("objectId", command.ObjectId))
        {
            return new MatchReceipt(EnqueueStatus.RejectedInvalid, null)
                { Error = error ?? "Reserved argument 'objectId'." };
        }
        var result = Game.Session.Enqueue(command.Key, arguments, command.IdempotencyKey);
        if (result.Envelope is { } envelope)
        {
            _history[envelope.Sequence] = new MatchOutcome(envelope.Sequence, "Accepted", Game.World.Tick, [], null);
        }
        return new MatchReceipt(result.Status, result.Envelope?.Sequence);
    }

    public MatchOutcome? Find(long sequence)
    {
        lock (Gate)
        {
            var outcome = _history.GetValueOrDefault(sequence);
            // Матч мог завершиться на предыдущей команде, пока эта ждала в очереди.
            return outcome is { Status: "Accepted" } && Game.World.Status != GameStatus.Running
                ? outcome with { Status = "NotExecuted", Tick = Game.World.Tick }
                : outcome;
        }
    }

    // Вызывается воркером под Gate сразу после Tick, до следующей команды.
    public void Record(TickResult result)
    {
        if (result.Envelope is not { } envelope)
        {
            return;
        }

        var status = result.Error switch
        {
            null => "Applied",
            CommandRejectedException => "Rejected",
            _ => "Failed"
        };
        var id = envelope.Arguments.GetValueOrDefault("objectId") as string;
        var item = id is null ? null : Game.World.Find(id);
        var properties = item?.Properties
            .Where(pair => pair.Value is string or bool or int or long or double or Vector2 or Angle)
            .ToFrozenDictionary();
        var events = _events.Events.Select(e => e.Type)
            .Where(type => type != "GameSoftStopped").ToList().AsReadOnly();
        _history[envelope.Sequence] = new MatchOutcome(envelope.Sequence, status, Game.World.Tick,
            events, properties);
        _events.Clear();
        _history.Remove(envelope.Sequence - Game.Session.Queue.MaxSize);
    }

    public void Close()
    {
        lock (Gate)
        {
            if (Game.World.Status == GameStatus.Running)
            {
                Game.Session.RequestSoftStop();
                _events.Clear();
            }
        }
    }
}
