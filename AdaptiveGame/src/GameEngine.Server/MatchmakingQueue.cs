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
            // Новая заявка сразу участвует в подборе.
            _ = defaultRulesHash is not null && TryPair(defaultRulesHash, defaultMode) is not null;
            return number;
        }
    }

    public LobbyInvitation? Invitation(string accountId)
    {
        lock (_tickets)
        {
            // Готовое приглашение или отсутствие заявки возвращаются сразу,
            // иначе заявка могла дождаться пары, пока её не опрашивали.
            LobbyInvitation? found = _ready.GetValueOrDefault(accountId);
            _ = found is not null || !_tickets.TryGetValue(accountId, out var ticket) ||
                Flow.Once(() => found = PollTicket(ticket!));
            return found;
        }
    }

    /// <summary>Опрашивает заявку: возвращает приглашение, если её пара уже собрана.</summary>
    private LobbyInvitation? PollTicket(Ticket ticket)
    {
        _ = ticket.Lobby is not null || ticket.RulesHash is not { } rulesHash ||
            PairWaiting(rulesHash, ticket.Mode, ticket) is not null;
        LobbyInvitation? invitation = null;
        _ = ticket.Lobby is { } lobby &&
            Flow.Once(() => invitation = new LobbyInvitation(lobby.Id, ticket.Accepted, false)
                { Mode = lobby.Mode });
        return invitation;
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
            // Пара собирается только при успешной заявке.
            _ = number is not null && TryPair(rulesHash, mode) is not null;
            return number;
        }
    }

    private long Join(string accountId, string? rulesHash, string? mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        // Ненулевой hash проверяется как обычная строка.
        _ = rulesHash is null || ValidateRulesHash(rulesHash);
        lock (_tickets)
        {
            return JoinCore(accountId, rulesHash, mode)
                ?? throw new InvalidOperationException("Leave the queue before changing rules.");
        }
    }

    private static bool ValidateRulesHash(string rulesHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rulesHash);
        return true;
    }

    // Caller holds the queue lock.
    private long? JoinCore(string accountId, string? rulesHash, string? mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        var existing = _tickets.GetValueOrDefault(accountId);
        long? repeated = null;
        _ = existing is { } current && current.Mode == mode &&
            (rulesHash is null || current.RulesHash == rulesHash) &&
            Flow.Once(() => repeated = current.Number);
        Ticket? created = null;
        _ = existing is null && Flow.Once(() => created = NewTicket(accountId, rulesHash, mode));
        // Повторная заявка с той же конфигурацией возвращает её номер,
        // с другой — не проходит (null); новая заявка регистрируется.
        return repeated ?? created?.Number;
    }

    private Ticket NewTicket(string accountId, string? rulesHash, string? mode)
    {
        var rating = ratings?.GetRating(accountId) ?? 1000;
        var ticket = new Ticket(++_lastIssued, accountId, rulesHash, mode, rating, _clock.GetUtcNow());
        _tickets.Add(accountId, ticket);
        _ready.Remove(accountId);
        return ticket;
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

        // Перебор останавливается на паре, которую можно вернуть запрошенной
        // заявке (или на первой собранной, если запроса нет).
        LobbyPair? reserved = null;
        foreach (var (first, firstWindow) in waiting.Where(open => open.Ticket.Lobby is null)
            .TakeWhile(_ => reserved is null || requested is not null && requested.Lobby is null))
        {
            reserved = TryReserve(waiting, first, firstWindow, rulesHash, mode);
            _ = reserved is null || requested is null || requested.Lobby is not null ||
                Flow.Once(() => reserved = null);
        }

        return reserved;
    }

    // Подбирает партнёра заявке и резервирует пару; без партнёра — null.
    private LobbyPair? TryReserve((Ticket Ticket, long Window)[] waiting,
        Ticket first, long firstWindow, string rulesHash, string? mode)
    {
        var (second, secondWindow) = waiting.FirstOrDefault(candidate =>
            candidate.Ticket.Number > first.Number && candidate.Ticket.Lobby is null &&
            Math.Abs((long)first.Rating - candidate.Ticket.Rating) <= Math.Min(firstWindow, candidate.Window));
        LobbyPair? reserved = null;
        _ = second is { } partner &&
            Flow.Once(() => reserved = ReservePair(first, partner, rulesHash, mode));
        return reserved;
    }

    // Пара резервируется сразу: обе заявки выходят из отбора.
    private LobbyPair ReservePair(Ticket first, Ticket second, string rulesHash, string? mode)
    {
        var lobby = new LobbyPair(++_lastLobby, rulesHash, first.AccountId, second.AccountId, mode);
        first.Lobby = second.Lobby = lobby;
        return lobby;
    }

    /// <summary>Только второе различное согласие возвращает готовую пару и снимает обе заявки.</summary>
    public LobbyPair? Accept(string accountId, long lobbyId)
    {
        lock (_tickets)
        {
            LobbyPair? accepted = null;
            _ = _tickets.TryGetValue(accountId, out var ticket) && ticket.Lobby is { } lobby &&
                lobby.Id == lobbyId &&
                Flow.Once(() => accepted = AcceptHeld(ticket, lobby));
            return accepted;
        }
    }

    private LobbyPair? AcceptHeld(Ticket ticket, LobbyPair lobby)
    {
        ticket.Accepted = true;
        // Локальный запуск сериализован с повтором согласия и выходом.
        // До успешной регистрации матча обе заявки остаются зарезервированы.
        LobbyPair? confirmed = null;
        _ = _tickets[lobby.First].Accepted && _tickets[lobby.Second].Accepted &&
            Flow.Once(() => confirmed = ConfirmAccept(ticket, lobby));
        return confirmed;
    }

    private LobbyPair ConfirmAccept(Ticket ticket, LobbyPair lobby)
    {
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

    public void Leave(string accountId)
    {
        lock (_tickets)
        {
            _ = _tickets.Remove(accountId, out var ticket) && ticket.Lobby is { } lobby &&
                ReleasePartner(lobby, accountId);
        }
    }

    // Партнёр возвращается в очередь без согласия; подбор запускается заново,
    // если пара могла собраться без ушедшего.
    private bool ReleasePartner(LobbyPair lobby, string accountId)
    {
        var otherId = lobby.First;
        _ = lobby.First == accountId && Flow.Once(() => otherId = lobby.Second);
        var other = _tickets[otherId];
        other.Lobby = null;
        other.Accepted = false;
        var rePair = lobby.Mode is not null || defaultRulesHash == lobby.RulesHash;
        _ = !rePair || TryPair(lobby.RulesHash, lobby.Mode) is not null;
        return true;
    }
}
