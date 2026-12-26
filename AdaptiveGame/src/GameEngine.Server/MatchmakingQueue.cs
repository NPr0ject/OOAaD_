namespace GameEngine.Server;

public sealed record LobbyPair(long Id, string RulesHash, string First, string Second, string? Mode = null);
public sealed record LobbyInvitation(long LobbyId, bool Accepted, bool Ready)
{
    public string? MatchId { get; init; }
    public string? Mode { get; init; }
}

public sealed class LobbyStartException(Exception cause) : Exception("Match could not be started.", cause);

/// <summary>Одна заявка на игрока. Номер фиксирует порядок входа в пределах процесса.</summary>
public sealed class MatchmakingQueue(string? defaultRulesHash = null, Func<LobbyPair, string>? start = null,
    string? defaultMode = null, IPlayerRatingReader? ratings = null,
    IRatingWindowPolicy? ratingWindow = null, TimeProvider? timeProvider = null)
{
    private sealed record Ticket(long Number, string AccountId, string? RulesHash, string? Mode,
        int Rating, DateTimeOffset JoinedAt)
    {
        public LobbyPair? Lobby { get; set; }
        public bool Accepted { get; set; }
    }

    private readonly Dictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LobbyInvitation> _ready = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly IRatingWindowPolicy _window = ratingWindow ?? new ExpandingRatingWindowPolicy();
    private long _lastIssued;
    private long _lastLobby;

    public long Join(string accountId)
    {
        lock (_tickets)
        {
            var number = Join(accountId, defaultRulesHash, defaultMode);
            if (defaultRulesHash is not null)
            {
                TryPair(defaultRulesHash, defaultMode);
            }
            return number;
        }
    }

    public LobbyInvitation? Invitation(string accountId)
    {
        lock (_tickets)
        {
            if (_ready.TryGetValue(accountId, out var ready))
            {
                return ready;
            }
            if (!_tickets.TryGetValue(accountId, out var ticket))
            {
                return null;
            }
            if (ticket.Lobby is null && ticket.RulesHash is { } rulesHash)
            {
                PairWaiting(rulesHash, ticket.Mode, ticket);
            }
            return ticket.Lobby is { } lobby
                ? new LobbyInvitation(lobby.Id, ticket.Accepted, false) { Mode = lobby.Mode }
                : null;
        }
    }

    /// <summary>Версию передаёт сервер. Заявки без версии пока не участвуют в подборе.</summary>
    public long Join(string accountId, string? rulesHash) => Join(accountId, rulesHash, null);

    public long? TryJoinMode(string accountId, string mode, string rulesHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        ArgumentException.ThrowIfNullOrWhiteSpace(rulesHash);
        lock (_tickets)
        {
            var number = JoinCore(accountId, rulesHash, mode);
            if (number is null)
            {
                return null;
            }
            TryPair(rulesHash, mode);
            return number;
        }
    }

    private long Join(string accountId, string? rulesHash, string? mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        if (rulesHash is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rulesHash);
        }
        lock (_tickets)
        {
            return JoinCore(accountId, rulesHash, mode)
                ?? throw new InvalidOperationException("Leave the queue before changing rules.");
        }
    }

    // Caller holds the queue lock.
    private long? JoinCore(string accountId, string? rulesHash, string? mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        if (_tickets.TryGetValue(accountId, out var ticket))
        {
            return ticket.Mode == mode && (rulesHash is null || ticket.RulesHash == rulesHash)
                ? ticket.Number
                : null;
        }

        var rating = ratings?.GetRating(accountId) ?? 1000;
        ticket = new Ticket(++_lastIssued, accountId, rulesHash, mode, rating, _clock.GetUtcNow());
        _tickets.Add(accountId, ticket);
        _ready.Remove(accountId);
        return ticket.Number;
    }

    public LobbyPair? TryPair(string rulesHash, string? mode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rulesHash);
        lock (_tickets)
        {
            return PairWaiting(rulesHash, mode);
        }
    }

    // Под блокировкой очереди. При опросе сначала резервируем более ранние пары.
    private LobbyPair? PairWaiting(string rulesHash, string? mode, Ticket? requested = null)
    {
        var now = _clock.GetUtcNow();
        var waiting = _tickets.Values
            .Where(t => t.Lobby is null && t.Mode == mode && t.RulesHash == rulesHash)
            .OrderBy(t => t.Number)
            .Select(t => (Ticket: t, Window: _window.MaxDifference(now - t.JoinedAt)))
            .ToArray();

        foreach (var (first, firstWindow) in waiting)
        {
            if (first.Lobby is not null)
            {
                continue;
            }
            foreach (var (second, secondWindow) in waiting)
            {
                if (second.Number <= first.Number || second.Lobby is not null ||
                    Math.Abs((long)first.Rating - second.Rating) > Math.Min(firstWindow, secondWindow))
                {
                    continue;
                }
                var lobby = new LobbyPair(++_lastLobby, rulesHash, first.AccountId, second.AccountId, mode);
                first.Lobby = second.Lobby = lobby;
                if (requested is null || requested.Lobby is not null)
                {
                    return lobby;
                }
                break;
            }
        }
        return null;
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
            // Локальный запуск сериализован с повтором согласия и выходом.
            // До успешной регистрации матча обе заявки остаются зарезервированы.
            LobbyInvitation ready;
            try
            {
                ready = new LobbyInvitation(lobby.Id, true, true) { Mode = lobby.Mode, MatchId = start?.Invoke(lobby) };
            }
            catch (Exception error)
            {
                ticket.Accepted = false;
                throw new LobbyStartException(error);
            }
            _tickets.Remove(lobby.First);
            _tickets.Remove(lobby.Second);
            _ready[lobby.First] = _ready[lobby.Second] = ready;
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
                if (lobby.Mode is not null || defaultRulesHash == lobby.RulesHash)
                {
                    TryPair(lobby.RulesHash, lobby.Mode);
                }
            }
        }
    }
}
