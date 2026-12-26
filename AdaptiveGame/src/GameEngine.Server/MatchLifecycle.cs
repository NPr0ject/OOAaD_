using System.Collections.Concurrent;
using GameEngine.Abstractions;
using GameEngine.Runtime;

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
            if (!_matches.TryAdd(inbox.Game.Definition.Id, inbox))
            {
                throw new ArgumentException("Duplicate match ID.", nameof(factories));
            }
        }
        if (_matches.IsEmpty)
        {
            throw new ArgumentException("At least one match is required.", nameof(factories));
        }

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
            if (_closing != 0 || pair.RulesHash != profile.Hash || pair.First == pair.Second)
            {
                throw new InvalidOperationException("Lobby cannot start with this profile.");
            }
            var id = $"lobby-{pair.Id}";
            while (_matches.TryGetValue(id, out var existing))
            {
                if (existing.Players is not null)
                {
                    return existing.Players == pair ? id : throw new InvalidOperationException("Match ID in use.");
                }
                // Имя файла демонстрации может совпасть с номером лобби.
                id = "_" + id;
            }
            var inbox = new MatchInbox(events => create(id, events), pair, game =>
            {
                if (game.Definition.Id != id || !MatchesProfile(game.Definition, profile))
                {
                    throw new InvalidOperationException("Prepared match does not match the lobby profile.");
                }

                beforeStart(game);
            }, control);
            if (!_matches.TryAdd(id, inbox))
            {
                throw new InvalidOperationException("Invalid match ID.");
            }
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

    private GameDefinition RequireProfile(string profileId) =>
        _matches.TryGetValue(profileId, out var inbox) && inbox.Players is null
            ? inbox.Game.Definition
            : throw new InvalidOperationException("Unknown lobby profile.");

    private static bool MatchesProfile(GameDefinition candidate, GameDefinition profile)
    {
        // The match has its own ID, but the definition must retain the selected rules.
        var comparable = new GameDefinition(profile.Id, candidate.Teams, candidate.ObjectTypes,
            candidate.Capabilities, candidate.InitialObjects, candidate.BehaviorFingerprint);
        var capabilities = candidate.Capabilities.ToDictionary(capability => capability.Key, StringComparer.Ordinal);
        return comparable.Hash == profile.Hash && candidate.Teams.SequenceEqual(profile.Teams) &&
            profile.Capabilities.All(expected =>
                capabilities.TryGetValue(expected.Key, out var actual) &&
                (expected.ParameterNames is { } names
                    ? actual.ParameterNames is { } actualNames && names.SequenceEqual(actualNames, StringComparer.Ordinal)
                    : actual.ParameterNames is null));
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
        if (!_server.Inboxes.TryGetValue(matchId, out var inbox))
        {
            return null;
        }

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
            return _closing != 0
                ? HandoffStatus.NotRunning
                : _server.Handoff(matchId, workerId);
        }
    }

    /// <summary>Номер воркера, за которым закреплён матч; -1, если матч снят.</summary>
    public int PlacementOf(string matchId) => _server.PlacementOf(matchId);

    public RestartStatus Restart(string matchId)
    {
        // SoftStop не должен обходить реестр между Detach и Attach.
        lock (_lifecycle)
        {
            return _closing != 0
                ? RestartStatus.Conflict
                : _server.Inboxes.GetValueOrDefault(matchId)?.Restart(_server) ?? RestartStatus.NotFound;
        }
    }

    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (Interlocked.Exchange(ref _closing, 1) == 0)
            {
                _server.SoftStop();
            }
        }
    }
}
