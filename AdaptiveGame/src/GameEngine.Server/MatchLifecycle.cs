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

/// <summary>Один владелец фиксированного набора матчей. Сессии наружу не выдаются.</summary>
public sealed class MatchLifecycle : IMatchEndpoint, IDisposable
{
    private readonly GameServer _server;
    private readonly object _lifecycle = new();
    private int _closing;

    public MatchLifecycle(IEnumerable<Func<IGameEventSink, GameBuilder>> factories, int workers = 2)
    {
        var matches = factories.Select(create => new MatchInbox(create))
            .ToDictionary(inbox => inbox.Game.Definition.Id, StringComparer.Ordinal);
        if (matches.Count == 0)
        {
            throw new ArgumentException("At least one match is required.", nameof(factories));
        }

        _server = new GameServer(new HashGameRouter(workers)) { Inboxes = matches };
        _server.UseRestartFactory((_, _, id) => matches[id].Build());
        foreach (var inbox in matches.Values)
        {
            _server.Attach(inbox.Game);
        }
        _server.Start();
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
