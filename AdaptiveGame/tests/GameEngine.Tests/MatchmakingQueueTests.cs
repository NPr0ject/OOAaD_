using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Runtime;
using GameEngine.Server;

namespace GameEngine.Tests;

public sealed class MatchmakingQueueTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Ratings(Dictionary<string, int> values) : IPlayerRatingReader
    {
        public int? GetRating(string accountId) => values.TryGetValue(accountId, out var value) ? value : null;
    }

    [Fact]
    public void Polling_pairs_only_after_both_windows_expand_and_rejoining_keeps_the_ticket()
    {
        var clock = new Clock();
        var values = new Dictionary<string, int> { ["b"] = 1150 };
        var queue = new MatchmakingQueue(ratings: new Ratings(values), timeProvider: clock);
        queue.TryJoinMode("a", "m", "v1");
        clock.Now = clock.Now.AddSeconds(30);
        var number = queue.TryJoinMode("b", "m", "v1");
        Assert.Null(queue.Invitation("a"));
        values["b"] = 2000;
        clock.Now = clock.Now.AddSeconds(29);
        Assert.Equal(number, queue.TryJoinMode("b", "m", "v1"));
        Assert.Null(queue.Invitation("b"));
        clock.Now = clock.Now.AddSeconds(1);
        var invitation = Assert.IsType<LobbyInvitation>(queue.Invitation("a"));
        Assert.Equal(invitation, queue.Invitation("b"));
        queue.Leave("b");
        queue.TryJoinMode("b", "m", "v1");
        Assert.Null(queue.Invitation("b"));
    }

    [Fact]
    public void Oldest_compatible_pair_wins_even_with_an_incompatible_head_and_a_closer_newcomer()
    {
        var ratings = new Ratings(new() { ["head"] = 1800, ["c"] = 1100, ["d"] = 1001 });
        var queue = new MatchmakingQueue(ratings: ratings, timeProvider: new Clock());
        foreach (var id in new[] { "head", "b", "c", "d" })
        {
            queue.Join(id, "v1");
        }
        var pair = Assert.IsType<LobbyPair>(queue.TryPair("v1"));
        Assert.Equal(("b", "c"), (pair.First, pair.Second));
        Assert.Null(queue.TryPair("v1"));
        queue.Join("e", "v1");
        var next = Assert.IsType<LobbyPair>(queue.TryPair("v1"));
        Assert.Equal(("d", "e"), (next.First, next.Second));
    }

    private sealed class ExactRating : IRatingWindowPolicy
    {
        public long MaxDifference(TimeSpan waited) => 0;
    }

    [Fact]
    public void Default_mode_honors_injected_policy()
    {
        var queue = new MatchmakingQueue("v1", ratings: new Ratings(new() { ["b"] = 1001 }),
            ratingWindow: new ExactRating());
        queue.Join("a");
        queue.Join("b");
        Assert.Null(queue.Invitation("a"));
        queue.Join("c");
        Assert.NotNull(queue.Invitation("a"));
        Assert.Equal(queue.Invitation("a"), queue.Invitation("c"));
    }

    [Fact]
    public void Same_hash_does_not_mix_modes_and_leave_repairs_the_non_default_pair()
    {
        var queue = new MatchmakingQueue();
        queue.TryJoinMode("a", "first", "shared");
        queue.TryJoinMode("b", "second", "shared");
        queue.TryJoinMode("c", "second", "other");
        Assert.Null(queue.Invitation("b"));
        queue.TryJoinMode("d", "second", "shared");
        queue.TryJoinMode("e", "second", "shared");
        var old = queue.Invitation("b")!;
        Assert.Equal(old, queue.Invitation("d"));
        Assert.Null(queue.TryJoinMode("b", "first", "shared"));
        queue.Leave("d");
        var next = queue.Invitation("b")!;
        Assert.NotEqual(old.LobbyId, next.LobbyId);
        Assert.Equal(next, queue.Invitation("e"));
        Assert.Null(queue.Invitation("a"));
        Assert.Null(queue.Invitation("c"));
    }

    [Fact]
    public void Start_checks_profile_and_keeps_demo_separate_even_when_names_collide()
    {
        static GameBuilder Create(string id, IGameEventSink events) =>
            new GameBuilder(id, AdapterFactoryBuilder.Create(), events).WithTeam("Red");
        const string profileId = "lobby-1";
        using var server = new MatchLifecycle([events => Create(profileId, events)]);
        var pair = new LobbyPair(1, server.GetProfileRulesHash(profileId), "a", "b");
        var starts = 0;
        void Initialize(GameBuildResult game) => starts++;
        Assert.Throws<InvalidOperationException>(() =>
            server.StartLobbyMatch(pair with { RulesHash = "other" }, profileId, Create, Initialize));
        Assert.Throws<InvalidOperationException>(() =>
            server.StartLobbyMatch(pair, profileId, Create, _ => throw new InvalidOperationException("failed setup")));
        var id = server.StartLobbyMatch(pair, profileId, Create, Initialize);
        Assert.NotEqual("lobby-1", id);
        Assert.Equal(id, server.StartLobbyMatch(pair, profileId, Create, Initialize));
        Assert.Equal(1, starts);
        Assert.True(server.CanAccess("lobby-1", "other"));
        Assert.False(server.CanAccess(id, "other"));
        Assert.True(server.CanAccess(id, "a"));
        Assert.True(server.CanAccess(id, "b"));
    }

    [Fact]
    public void Mismatched_factory_is_rejected_before_publication_and_the_lobby_can_retry()
    {
        static GameBuilder Create(string id, IGameEventSink events, string version) =>
            new GameBuilder(id, AdapterFactoryBuilder.Create(), events).WithTeam("Red").WithBehaviorFingerprint(version);
        const string profileId = "selected";
        using var server = new MatchLifecycle([events => Create(profileId, events, "v1")]);
        var starts = 0;
        var version = "v2";
        var queue = new MatchmakingQueue(server.GetProfileRulesHash(profileId), pair =>
            server.StartLobbyMatch(pair, profileId, (id, events) => Create(id, events, version), _ => starts++));
        queue.Join("a");
        queue.Join("b");
        var lobby = queue.Invitation("a")!.LobbyId;
        Assert.Null(queue.Accept("a", lobby));
        var error = Assert.Throws<LobbyStartException>(() => queue.Accept("b", lobby));
        Assert.Contains("does not match", Assert.IsType<InvalidOperationException>(error.InnerException).Message);
        Assert.Equal(new LobbyInvitation(lobby, true, false), queue.Invitation("a"));
        Assert.False(server.CanAccess($"lobby-{lobby}", "a"));
        Assert.Equal(0, starts);

        version = "v1";
        Assert.NotNull(queue.Accept("b", lobby));
        Assert.Null(queue.Accept("b", lobby));
        var matchId = Assert.IsType<string>(queue.Invitation("a")!.MatchId);
        Assert.True(server.CanAccess(matchId, "a"));
        Assert.Equal(1, starts);
    }

    [Fact]
    public void Failed_start_preserves_the_pair_for_retry_without_repeating_a_successful_start()
    {
        var attempts = 0;
        var queue = new MatchmakingQueue("v1", pair =>
        {
            Assert.Equal("v1", pair.RulesHash);
            if (++attempts == 1)
            {
                throw new InvalidOperationException("start failed");
            }
            return "started";
        });
        queue.Join("a");
        queue.Join("b");
        var id = queue.Invitation("a")!.LobbyId;
        Assert.Null(queue.Accept("a", id));
        Assert.Throws<LobbyStartException>(() => queue.Accept("b", id));
        Assert.Equal(new LobbyInvitation(id, true, false), queue.Invitation("a"));
        Assert.Equal(new LobbyInvitation(id, false, false), queue.Invitation("b"));
        Assert.NotNull(queue.Accept("b", id));
        Assert.Null(queue.Accept("b", id));
        Assert.Equal("started", queue.Invitation("a")!.MatchId);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void Pairing_keeps_fifo_within_the_same_rules_and_reserves_both_tickets()
    {
        var queue = new MatchmakingQueue();
        queue.Join("legacy");
        queue.Join("a", "v1");
        queue.Join("b", "v2");
        Assert.Null(queue.TryPair("v1"));
        Assert.Throws<InvalidOperationException>(() => queue.Join("a", "v2"));
        queue.Join("c", "v1");
        queue.Join("d", "v1");
        var pair = Assert.IsType<LobbyPair>(queue.TryPair("v1"));
        Assert.Equal(("a", "c"), (pair.First, pair.Second));
        Assert.Null(queue.TryPair("v1"));
        Assert.Null(queue.TryPair("v2"));
        Assert.Null(queue.Accept("b", pair.Id));
        Assert.Null(queue.Accept("a", pair.Id));
        Assert.Null(queue.Accept("a", pair.Id));
        Assert.Equal(pair, queue.Accept("c", pair.Id));
        Assert.Null(queue.Accept("c", pair.Id));
    }

    [Fact]
    public void Leaving_cancels_the_invitation_and_resets_the_other_players_consent()
    {
        var queue = new MatchmakingQueue();
        var first = queue.Join("a", "v1");
        queue.Join("b", "v1");
        queue.Join("c", "v1");
        var old = queue.TryPair("v1")!;
        Assert.Null(queue.Accept("a", old.Id));
        queue.Leave("b");
        Assert.Equal(first, queue.Join("a", "v1"));
        var next = queue.TryPair("v1")!;
        Assert.NotEqual(old.Id, next.Id);
        Assert.Null(queue.Accept("c", next.Id));
        Assert.Null(queue.Accept("a", old.Id));
        Assert.Equal(next, queue.Accept("a", next.Id));
    }

    [Fact]
    public async Task Concurrent_consent_returns_one_ready_pair()
    {
        var queue = new MatchmakingQueue();
        queue.Join("a", "v1");
        queue.Join("b", "v1");
        var pair = queue.TryPair("v1")!;
        var results = await Task.WhenAll(new[] { "a", "b", "a", "b" }
            .Select(id => Task.Run(() => queue.Accept(id, pair.Id))));
        Assert.Equal(pair, Assert.Single(results.OfType<LobbyPair>()));
        Assert.Null(queue.TryPair("v1"));
    }
}
