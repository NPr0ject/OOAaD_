namespace GameEngine.Server;

/// <summary>Одна заявка на игрока. Номер фиксирует порядок входа в пределах процесса.</summary>
public sealed class MatchmakingQueue
{
    private readonly Dictionary<string, long> _tickets = new(StringComparer.Ordinal);
    private long _lastIssued;

    public long Join(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        lock (_tickets)
        {
            if (!_tickets.TryGetValue(accountId, out var ticket))
            {
                ticket = ++_lastIssued;
                _tickets.Add(accountId, ticket);
            }
            return ticket;
        }
    }

    public void Leave(string accountId)
    {
        lock (_tickets)
        {
            _tickets.Remove(accountId);
        }
    }
}
