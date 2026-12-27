using System.Collections.Concurrent;
using GameEngine.Abstractions;
using GameEngine.Runtime;
using GameEngine.Serialization;

namespace GameEngine.Server;

public sealed record MatchCommand(string Key, string ObjectId, string IdempotencyKey)
{
    public IReadOnlyDictionary<string, object?>? Arguments { get; init; }
}
public sealed record MatchReceipt(EnqueueStatus Status, long? Sequence)
{
    public string? Error { get; init; }
}
public enum RestartStatus { Restarted, NotFound, Conflict }
public sealed record MatchOutcome(long Sequence, string Status, int Tick,
    IReadOnlyList<string> Events, IReadOnlyDictionary<string, object?>? Properties);

public delegate bool LobbyControlPolicy(string team, IGameItem item);

public interface IMatchEndpoint
{
    MatchReceipt? Submit(string matchId, MatchCommand command, string? accountId = null);
    MatchOutcome? Find(string matchId, long sequence);
    RestartStatus Restart(string matchId);
}

/// <summary>Один владелец демонстрационных матчей и матчей лобби.</summary>
public sealed class MatchLifecycle : IMatchEndpoint, IDisposable
{
    private readonly GameServer _server;
    private readonly ConcurrentDictionary<string, MatchInbox> _matches = new(StringComparer.Ordinal);
    private readonly object _lifecycle = new();
    private int _closing;

    public MatchLifecycle(IEnumerable<Func<IGameEventSink, GameBuilder>> factories, int workers = 2)
    {
        foreach (var create in factories)
        {
            var inbox = new MatchInbox(create);
            Require.That(_matches.TryAdd(inbox.Game.Definition.Id, inbox),
                () => new ArgumentException("Duplicate match ID.", nameof(factories)));
        }
        Require.That(!_matches.IsEmpty,
            () => new ArgumentException("At least one match is required.", nameof(factories)));

        _server = new GameServer(new HashGameRouter(workers)) { Inboxes = _matches };
        _server.UseRestartFactory((_, _, id) => _matches[id].Build());
        foreach (var inbox in _matches.Values)
        {
            _server.Attach(inbox.Game);
        }
        _server.Start();
    }

    public string GetProfileRulesHash(string profileId)
    {
        lock (_lifecycle)
        {
            return RequireProfile(profileId).Hash;
        }
    }

    public string StartLobbyMatch(LobbyPair pair, string profileId,
        Func<string, IGameEventSink, GameBuilder> create, Action<GameBuildResult> beforeStart,
        LobbyControlPolicy? control = null)
    {
        lock (_lifecycle)
        {
            var profile = RequireProfile(profileId);
            Require.That(_closing == 0 && pair.RulesHash == profile.Hash && pair.First != pair.Second,
                () => new InvalidOperationException("Lobby cannot start with this profile."));
            var id = $"lobby-{pair.Id}";
            while (_matches.TryGetValue(id, out var existing) && existing.Players is null)
            {
                // Имя файла демонстрации может совпасть с номером лобби.
                id = "_" + id;
            }

            // Повторный запуск того же лобби возвращает существующий ID:
            // новая регистрация не выполняется, TryAdd на занятый ID упал бы.
            if (_matches.TryGetValue(id, out var claimed))
            {
                Require.That(claimed.Players == pair,
                    () => new InvalidOperationException("Match ID in use."));
                return id;
            }
            var inbox = new MatchInbox(events => create(id, events), pair, game =>
            {
                Require.That(game.Definition.Id == id && MatchesProfile(game.Definition, profile),
                    () => new InvalidOperationException("Prepared match does not match the lobby profile."));
                beforeStart(game);
            }, control);
            Require.That(_matches.TryAdd(id, inbox),
                () => new InvalidOperationException("Invalid match ID."));
            try
            {
                _server.Attach(inbox.Game);
                return id;
            }
            catch
            {
                _server.Detach(id);
                _matches.TryRemove(id, out _);
                throw;
            }
        }
    }

    private GameDefinition RequireProfile(string profileId)
    {
        GameDefinition? profile = null;
        _ = _matches.TryGetValue(profileId, out var inbox) && inbox.Players is null &&
            Flow.Once(() => profile = inbox.Game.Definition);
        return profile ?? throw new InvalidOperationException("Unknown lobby profile.");
    }

    private static bool MatchesProfile(GameDefinition candidate, GameDefinition profile)
    {
        // The match has its own ID, but the definition must retain the selected rules.
        var comparable = new GameDefinition(profile.Id, candidate.Teams, candidate.ObjectTypes,
            candidate.Capabilities, candidate.InitialObjects, candidate.BehaviorFingerprint);
        var capabilities = candidate.Capabilities.ToDictionary(capability => capability.Key, StringComparer.Ordinal);
        return comparable.Hash == profile.Hash && candidate.Teams.SequenceEqual(profile.Teams) &&
            profile.Capabilities.All(expected =>
                capabilities.TryGetValue(expected.Key, out var actual) &&
                (expected.ParameterNames is null) == (actual.ParameterNames is null) &&
                (expected.ParameterNames is null ||
                 expected.ParameterNames.SequenceEqual(actual.ParameterNames!, StringComparer.Ordinal)));
    }

    public bool CanAccess(string matchId, string accountId)
    {
        lock (_lifecycle)
        {
            return _matches.TryGetValue(matchId, out var inbox) &&
                inbox.CanAccess(accountId);
        }
    }

    public MatchReceipt? Submit(string matchId, MatchCommand command, string? accountId = null)
    {
        var inbox = _server.Inboxes.GetValueOrDefault(matchId);
        MatchReceipt? receipt = null;
        _ = inbox is not null && Flow.Once(() => receipt = SubmitHeld(inbox, command, accountId));
        return receipt;
    }

    // Закрытие сервера проверяется уже под замком матча: команда либо
    // успевает встать в очередь, либо получает отказ. Открытый матч отвечает
    // как есть, включая null (нет права управления — 404 на HTTP-слое).
    private MatchReceipt? SubmitHeld(MatchInbox inbox, MatchCommand command, string? accountId)
    {
        lock (inbox.Gate)
        {
            return Volatile.Read(ref _closing) != 0
                ? new MatchReceipt(EnqueueStatus.RejectedNotRunning, null)
                : inbox.Submit(command, accountId);
        }
    }

    public MatchOutcome? Find(string matchId, long sequence) =>
        _server.Inboxes.GetValueOrDefault(matchId)?.Find(sequence);

    /// <summary>
    /// Передача матча другому воркеру внутри работающего сервера: порядок
    /// очереди сохраняется, у матча в любой момент один исполнитель.
    /// </summary>
    public HandoffStatus Handoff(string matchId, int workerId)
    {
        lock (_lifecycle)
        {
            HandoffStatus? status = null;
            _ = _closing == 0 && Flow.Once(() => status = _server.Handoff(matchId, workerId));
            return status ?? HandoffStatus.NotRunning;
        }
    }

    /// <summary>Номер воркера, за которым закреплён матч; -1, если матч снят.</summary>
    public int PlacementOf(string matchId) => _server.PlacementOf(matchId);

    /// <summary>Состояние игрового сервера: readiness и админ-эндпоинты.</summary>
    public ServerState ServerState => _server.State;

    /// <summary>Идентификаторы прикреплённых матчей: обход для админ-dump.</summary>
    public IReadOnlyCollection<string> MatchIds => _server.GameIds;

    /// <summary>Снимок матча для админ-dump: null, если матча нет. Читается под
    /// замком матча, как и при рестарте, поэтому тик не пересекается со снимком.</summary>
    public GameSnapshot? Capture(string matchId)
    {
        lock (_lifecycle)
        {
            var inbox = _server.Inboxes.GetValueOrDefault(matchId);
            return inbox is null ? null : CaptureHeld(inbox);
        }
    }

    private static GameSnapshot CaptureHeld(MatchInbox inbox)
    {
        lock (inbox.Gate)
        {
            return inbox.Game.Session.Snapshot();
        }
    }

    /// <summary>Восстановление матча из внешнего снимка (админ-dump/restore):
    /// текущая сессия останавливается, порядок очереди и идемпотентность сохраняются.</summary>
    public RestartStatus RestartFrom(string matchId, GameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_lifecycle)
        {
            RestartStatus? status = null;
            _ = _closing != 0 || Flow.Once(() =>
                status = _server.Inboxes.GetValueOrDefault(matchId)?.RestartFrom(_server, snapshot)
                    ?? RestartStatus.NotFound);
            return status ?? RestartStatus.Conflict;
        }
    }

    public RestartStatus Restart(string matchId)
    {
        // SoftStop не должен обходить реестр между Detach и Attach.
        lock (_lifecycle)
        {
            RestartStatus? status = null;
            _ = _closing != 0 || Flow.Once(() =>
                status = _server.Inboxes.GetValueOrDefault(matchId)?.Restart(_server)
                    ?? RestartStatus.NotFound);
            return status ?? RestartStatus.Conflict;
        }
    }

    public void Dispose()
    {
        lock (_lifecycle)
        {
            // Повторный Dispose не повторяет мягкий stop.
            _ = Interlocked.Exchange(ref _closing, 1) != 0 || Flow.Once(_server.SoftStop);
        }
    }
}
