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

public interface IMatchEndpoint
{
    MatchReceipt? Submit(string matchId, MatchCommand command);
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

    public string StartLobbyMatch(LobbyPair pair, string rulesHash,
        Func<string, IGameEventSink, GameBuilder> create, Action<GameBuildResult> beforeStart)
    {
        lock (_lifecycle)
        {
            if (_closing != 0 || pair.RulesHash != rulesHash || pair.First == pair.Second)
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
            var inbox = new MatchInbox(events => create(id, events), pair, beforeStart);
            if (inbox.Game.Definition.Id != id || !_matches.TryAdd(id, inbox))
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

    public bool CanAccess(string matchId, string accountId)
    {
        lock (_lifecycle)
        {
            return _matches.TryGetValue(matchId, out var inbox) &&
                (inbox.Players is not { } pair || pair.First == accountId || pair.Second == accountId);
        }
    }

    public MatchReceipt? Submit(string matchId, MatchCommand command)
    {
        if (!_server.Inboxes.TryGetValue(matchId, out var inbox))
        {
            return null;
        }

        lock (inbox.Gate)
        {
            return Volatile.Read(ref _closing) != 0
                ? new MatchReceipt(EnqueueStatus.RejectedNotRunning, null)
                : inbox.Submit(command);
        }
    }

    public MatchOutcome? Find(string matchId, long sequence) =>
        _server.Inboxes.GetValueOrDefault(matchId)?.Find(sequence);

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
