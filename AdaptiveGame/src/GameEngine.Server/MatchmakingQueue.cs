namespace GameEngine.Server;

public sealed record LobbyPair(long Id, string RulesHash, string First, string Second);
public sealed record LobbyInvitation(long LobbyId, bool Accepted, bool Ready);

/// <summary>Одна заявка на игрока. Номер фиксирует порядок входа в пределах процесса.</summary>
public sealed class MatchmakingQueue(string? defaultRulesHash = null)
{
    private sealed record Ticket(long Number, string AccountId, string? RulesHash)
    {
        public LobbyPair? Lobby { get; set; }
        public bool Accepted { get; set; }
    }

    private readonly Dictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _ready = new(StringComparer.Ordinal);
    private long _lastIssued;
    private long _lastLobby;

    public long Join(string accountId)
    {
        lock (_tickets)
        {
            var number = Join(accountId, defaultRulesHash);
            if (defaultRulesHash is not null)
            {
                TryPair(defaultRulesHash);
            }
            return number;
        }
    }

    public LobbyInvitation? Invitation(string accountId)
    {
        lock (_tickets)
        {
            if (_ready.TryGetValue(accountId, out var id))
            {
                return new LobbyInvitation(id, true, true);
            }
            return _tickets.TryGetValue(accountId, out var ticket) && ticket.Lobby is { } lobby
                ? new LobbyInvitation(lobby.Id, ticket.Accepted, false)
                : null;
        }
    }

    /// <summary>Версию передаёт сервер. Заявки без версии пока не участвуют в подборе.</summary>
    public long Join(string accountId, string? rulesHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        if (rulesHash is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rulesHash);
        }
        lock (_tickets)
        {
            if (!_tickets.TryGetValue(accountId, out var ticket))
            {
                ticket = new Ticket(++_lastIssued, accountId, rulesHash);
                _tickets.Add(accountId, ticket);
                _ready.Remove(accountId);
            }
            else if (rulesHash is not null && ticket.RulesHash != rulesHash)
            {
                throw new InvalidOperationException("Leave the queue before changing rules.");
            }
            return ticket.Number;
        }
    }

    public LobbyPair? TryPair(string rulesHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rulesHash);
        lock (_tickets)
        {
            var pair = _tickets.Values
                .Where(t => t.Lobby is null && t.RulesHash == rulesHash)
                .OrderBy(t => t.Number).Take(2).ToArray();
            if (pair.Length < 2)
            {
                return null;
            }
            var lobby = new LobbyPair(++_lastLobby, rulesHash, pair[0].AccountId, pair[1].AccountId);
            pair[0].Lobby = pair[1].Lobby = lobby;
            return lobby;
        }
    }

    /// <summary>Только второе различное согласие возвращает готовую пару и снимает обе заявки.</summary>
    public LobbyPair? Accept(string accountId, long lobbyId)
    {
        lock (_tickets)
        {
            if (!_tickets.TryGetValue(accountId, out var ticket) ||
                ticket.Lobby is not { } lobby || lobby.Id != lobbyId)
            {
                return null;
            }
            ticket.Accepted = true;
            if (!_tickets[lobby.First].Accepted || !_tickets[lobby.Second].Accepted)
            {
                return null;
            }
            _tickets.Remove(lobby.First);
            _tickets.Remove(lobby.Second);
            _ready[lobby.First] = _ready[lobby.Second] = lobby.Id;
            return lobby;
        }
    }

    public void Leave(string accountId)
    {
        lock (_tickets)
        {
            if (_tickets.Remove(accountId, out var ticket) && ticket.Lobby is { } lobby)
            {
                var other = _tickets[lobby.First == accountId ? lobby.Second : lobby.First];
                other.Lobby = null;
                other.Accepted = false;
                if (defaultRulesHash == lobby.RulesHash)
                {
                    TryPair(lobby.RulesHash);
                }
            }
        }
    }
}
