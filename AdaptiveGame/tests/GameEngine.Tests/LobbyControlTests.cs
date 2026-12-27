using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Server;

namespace GameEngine.Tests;

public sealed class LobbyControlTests
{
    [Fact]
    public void Profile_can_share_an_object_but_cannot_admit_an_outsider_or_unassigned_player()
    {
        static GameBuilder Create(string id, IGameEventSink events) =>
            new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
                .WithTeam("red")
                .WithObjectType("unit", type => type
                    .Property("Position", Vector2.Zero)
                    .Property("Velocity", new Vector2(1, 0))
                    .Capability("Movement", (context, item, _) =>
                        new MoveCommand(context.Adapters, item, context.Events)))
                .WithInitialObject("shared", "unit", new Dictionary<string, object?>());

        static void Assign(GameBuildResult game)
        {
            game.World.AssignPlayer("a", "red");
            game.World.AssignPlayer("outsider", "red");
        }

        using var server = new MatchLifecycle([events => Create("demo", events)]);
        var pair = new LobbyPair(1, server.GetProfileRulesHash("demo"), "a", "b");
        var strict = server.StartLobbyMatch(pair, "demo", Create, Assign);
        var shared = server.StartLobbyMatch(pair with { Id = 2 }, "demo", Create, Assign,
            (team, item) => team == "red" && item.Id == "shared");
        var move = new MatchCommand("Movement", "shared", "once");
        Assert.Null(server.Submit(strict, move, "a"));
        Assert.Null(server.Submit(shared, move));
        Assert.Null(server.Submit(shared, move, "outsider"));
        Assert.Null(server.Submit(shared, move, "b"));
        Assert.Null(server.Submit(shared, move with { ObjectId = "missing" }, "a"));
        var receipt = Assert.IsType<MatchReceipt>(server.Submit(shared, move, "a"));
        Assert.Equal(EnqueueStatus.Accepted, receipt.Status);
        Assert.Equal(1L, receipt.Sequence);
    }
}
