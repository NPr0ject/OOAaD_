using System.Text;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Server;
using Xunit;

namespace GameEngine.Tests;

/// <summary>Устойчивый хэш маршрутизации и корректность пула после масштабирования.</summary>
public sealed class RouterStabilityTests
{
    private static GameBuildResult BuildGame(string id)
    {
        var events = new InMemoryGameEventSink();
        return new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
            .WithTeam("red").WithTeam("blue")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", new Vector2(1, 0))
                .Property("Fuel", 100)
                .Property("MaxFuel", 100)
                .Capability("Movement", (context, item, _) =>
                    new MoveCommand(context.Adapters, item, context.Events)))
            .WithInitialObject("ship-1", "ship", new Dictionary<string, object?> { ["Team"] = "red" })
            .BuildAndStart();
    }

    [Fact]
    public void Router_uses_stable_fnv1a_and_can_be_resized()
    {
        var router = new HashGameRouter(4);
        var expected = (int)(Fnv("alpha") % 4);

        Assert.Equal(expected, router.Route("alpha"));
        Assert.Equal(expected, new HashGameRouter(4).Route("alpha"));

        router.Resize(3);
        Assert.Equal(3, router.WorkerCount);
        Assert.InRange(router.Route("alpha"), 0, 2);
        router.Assign("alpha", 2);
        Assert.Equal(2, router.Route("alpha"));
        router.Remove("alpha");
        Assert.Equal((int)(Fnv("alpha") % 3), router.Route("alpha"));
    }

    [Fact]
    public void Attach_after_grow_uses_new_workers_and_after_shrink_never_throws()
    {
        var server = new GameServer(new HashGameRouter(1));
        server.Start();
        Assert.Equal(3, server.ScaleWorkers(3));

        var routed = Enumerable.Range(0, 12)
            .Select(index => $"grown-{index}")
            .Select(id =>
            {
                server.Attach(BuildGame(id));
                return server.PlacementOf(id);
            })
            .ToArray();
        Assert.Contains(routed, placement => placement != 0);
        Assert.All(routed, placement => Assert.InRange(placement, 0, 2));

        Assert.Equal(1, server.ScaleWorkers(1));
        foreach (var index in Enumerable.Range(0, 12))
        {
            var id = $"shrunk-{index}";
            server.Attach(BuildGame(id));
            Assert.Equal(0, server.PlacementOf(id));
        }

        server.StopNow();
    }

    [Fact]
    public void Handoff_updates_router_route()
    {
        var router = new HashGameRouter(2);
        var server = new GameServer(router);
        server.Start();
        server.Attach(BuildGame("handoff-router"));
        var initial = server.PlacementOf("handoff-router");
        var target = (initial + 1) % 2;

        Assert.Equal(HandoffStatus.Moved, server.Handoff("handoff-router", target));
        Assert.Equal(target, router.Route("handoff-router"));
        Assert.Equal(target, server.PlacementOf("handoff-router"));
        server.StopNow();
    }

    private static ulong Fnv(string value)
    {
        unchecked
        {
            var hash = 14695981039346656037UL;
            foreach (var octet in Encoding.UTF8.GetBytes(value))
            {
                hash ^= octet;
                hash *= 1099511628211UL;
            }

            return hash;
        }
    }
}
