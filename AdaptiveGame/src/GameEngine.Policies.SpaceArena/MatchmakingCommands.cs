using GameEngine.Abstractions;

namespace GameEngine.Policies.SpaceArena;

public sealed class SelectModeCommand : ICommand
{
    private readonly IGameWorld _world;
    private readonly IGameEventSink _events;
    private readonly string _mode;

    public SelectModeCommand(IGameWorld world, IGameEventSink events, string mode)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        _mode = mode;
    }

    public void Execute()
    {
        _world.Mode = _mode;
        _events.Publish(new GameEvent(
            "ModeSelected",
            $"Mode '{_mode}' selected.",
            new Dictionary<string, object?> { ["mode"] = _mode }));
    }
}

public sealed class StartMatchmakingCommand : ICommand
{
    private readonly IGameWorld _world;
    private readonly IGameEventSink _events;

    public StartMatchmakingCommand(IGameWorld world, IGameEventSink events)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        _world.MatchmakingStatus = MatchmakingStatus.Searching;
        _events.Publish(new GameEvent("MatchmakingStarted", "Matchmaking started."));
    }
}

public sealed class DistributeTeamsCommand : ICommand
{
    private readonly IGameWorld _world;
    private readonly IGameEventSink _events;
    private readonly IReadOnlyList<string> _players;
    private readonly IReadOnlyList<string> _teams;

    public DistributeTeamsCommand(
        IGameWorld world,
        IGameEventSink events,
        IReadOnlyList<string> players,
        IReadOnlyList<string> teams)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _players = players ?? throw new ArgumentNullException(nameof(players));
        _teams = teams ?? throw new ArgumentNullException(nameof(teams));

        if (_teams.Count == 0)
        {
            throw new ArgumentException("At least one team is required.", nameof(teams));
        }
    }

    public void Execute()
    {
        foreach (var (player, team) in _players.Select(
                     (player, index) => (player, team: _teams[index % _teams.Count])))
        {
            _world.AssignPlayer(player, team);
        }

        _world.MatchmakingStatus = MatchmakingStatus.Found;
        _events.Publish(new GameEvent(
            "TeamsFormed",
            "Players were distributed into teams.",
            new Dictionary<string, object?>
            {
                ["players"] = _players,
                ["teams"] = _teams
            }));
    }
}

public sealed class StartLobbyCommand : ICommand
{
    private readonly IGameWorld _world;
    private readonly IGameEventSink _events;

    public StartLobbyCommand(IGameWorld world, IGameEventSink events)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        _world.Status = GameStatus.Lobby;
        _events.Publish(new GameEvent("LobbyStarted", "Lobby started."));
    }
}
