using GameEngine.Server;

namespace GameEngine.Tests;

public sealed class MatchmakingQueueTests
{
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
