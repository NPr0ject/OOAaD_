using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Serialization;
using GameEngine.Server;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Масштабирование пула воркеров («нужно увеличивать или уменьшать количество
/// потоков»), резервный исполнитель для перегруженных игр и планировщик
/// round-robin из лекционного конспекта.
/// </summary>
public sealed class WorkerScaleTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static GameBuildResult BuildGame(string id, InMemoryGameEventSink events)
    {
        var game = new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
            .WithTeam("red")
            .WithTeam("blue")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", new Vector2(1, 0))
                .Property("Fuel", 100)
                .Property("MaxFuel", 100)
                .Capability("Movement", (context, item, _) =>
                    new MoveCommand(context.Adapters, item, context.Events)))
            .WithInitialObject(
                "ship-1",
                "ship",
                new Dictionary<string, object?> { ["Team"] = "red" })
            .BuildAndStart();

        return game;
    }

    [Fact]
    public void ScaleWorkers_grows_pool()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(1));
        server.Start();

        var game = BuildGame("grow-game", events);
        server.Attach(game);

        Assert.Equal(3, server.ScaleWorkers(3));
        Assert.Equal(new[] { 0, 1, 2 }, server.WorkerSnapshots().Select(s => s.WorkerId).ToArray());

        // После роста пула игры продолжают исполняться воркерами.
        game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "g1");
        Assert.True(SpinUntil(() => game.World.Tick >= 1, Timeout));

        server.StopNow();
        Assert.Equal(ServerState.Stopped, server.State);
    }

    [Fact]
    public void ScaleWorkers_shrinks_and_moves_games()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(2));
        server.Start();

        var games = new List<GameBuildResult>();
        var index = 0;
        while (games.Select(game => server.PlacementOf(game.Definition.Id)).Distinct().Count() < 2)
        {
            var game = BuildGame($"shrink-{index}", events);
            server.Attach(game);
            games.Add(game);
            index++;
        }

        // Пауза удерживает команду в очереди: воркер не тикает игру, пока
        // идёт уменьшение пула. Приём команд — в коротком окне Running.
        var probe = games[0];
        probe.Session.Pause();
        _ = EnqueueWhileRunning(probe, 3);
        Assert.True(probe.Session.Queue.Count > 1);

        Assert.Equal(1, server.ScaleWorkers(1));
        Assert.All(games, game => Assert.Equal(0, server.PlacementOf(game.Definition.Id)));
        Assert.Equal(new[] { 0 }, server.WorkerSnapshots().Select(s => s.WorkerId).ToArray());

        // Заявки из очереди исполняются новым (единственным) владельцем:
        // на паузе тик не растёт, поэтому сравнение с ним честное.
        var tickAfterShrink = probe.World.Tick;
        probe.Session.Resume();
        Assert.True(SpinUntil(() => probe.World.Tick > tickAfterShrink, Timeout));

        server.StopNow();
        Assert.Equal(ServerState.Stopped, server.State);
    }

    [Fact]
    public void RelocateOverloaded_moves_only_overloaded()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(2));
        server.Start();

        var loaded = BuildGame("reloc-loaded", events);
        server.Attach(loaded);
        var source = server.PlacementOf(loaded.Definition.Id);

        // Вторая игра закрепляется за тем же воркером: тогда наименее
        // загруженный воркер — гарантированно другой.
        var suffix = 0;
        while (server.Router.Route($"reloc-idle-{suffix}") != source)
        {
            suffix++;
        }

        var idle = BuildGame($"reloc-idle-{suffix}", events);
        server.Attach(idle);
        Assert.Equal(source, server.PlacementOf(idle.Definition.Id));

        // Пауза удерживает очередь: команды не расходуются воркером. Приём
        // команд — в коротком окне Running, затем игра снова ставится на паузу.
        loaded.Session.Pause();
        _ = EnqueueWhileRunning(loaded, 3);
        Assert.True(loaded.Session.Queue.Count > 1);

        var expected = source == 0 ? 1 : 0;
        Assert.Equal(1, server.RelocateOverloaded(1));
        Assert.Equal(expected, server.PlacementOf(loaded.Definition.Id));
        Assert.Equal(source, server.PlacementOf(idle.Definition.Id));

        // Перенесённая игра продолжает исполняться новым владельцем: на паузе
        // тик не растёт, поэтому сравнение с ним честное.
        var tickAfterMove = loaded.World.Tick;
        loaded.Session.Resume();
        Assert.True(SpinUntil(() => loaded.World.Tick > tickAfterMove, Timeout));

        server.StopNow();
        Assert.Equal(ServerState.Stopped, server.State);
    }

    [Fact]
    public void RelocateOverloaded_rejects_negative_limit()
    {
        var server = new GameServer(new HashGameRouter(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.RelocateOverloaded(-1));
        server.StopNow();
    }

    [Fact]
    public void ScaleWorkers_rejects_non_positive_target()
    {
        var server = new GameServer(new HashGameRouter(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.ScaleWorkers(0));
        server.StopNow();
    }

    [Fact]
    public void RoundRobinScheduler_rotates()
    {
        var events = new InMemoryGameEventSink();
        IReadOnlyList<GameBuildResult> games = new[]
        {
            BuildGame("rr-a", events),
            BuildGame("rr-b", events),
            BuildGame("rr-c", events),
        };
        var scheduler = new RoundRobinScheduler();

        var first = scheduler.Order(0, games);
        var second = scheduler.Order(0, games);
        var third = scheduler.Order(0, games);

        // Порядок сдвигается на каждом вызове и полный обход восстанавливается.
        Assert.Equal(new[] { games[1], games[2], games[0] }, first);
        Assert.Equal(new[] { games[2], games[0], games[1] }, second);
        Assert.Equal(games.ToArray(), third);

        // Счётчик сдвига у каждого воркера свой.
        Assert.Equal(new[] { games[1], games[2], games[0] }, scheduler.Order(1, games));
    }

    /// <summary>
    /// Ставит несколько команд в очередь за одно короткое окно Running: игра
    /// на паузе воркером не тикается, поэтому очередь сохраняется до возобновления.
    /// Возвращает тик игры на момент постановки.
    /// </summary>
    private static int EnqueueWhileRunning(GameBuildResult game, int count)
    {
        game.Session.Resume();
        var tick = game.World.Tick;
        foreach (var index in Enumerable.Range(1, count))
        {
            game.Session.Enqueue(
                "Movement",
                new Dictionary<string, object?> { ["objectId"] = "ship-1" },
                $"q{index}");
        }

        game.Session.Pause();
        return tick;
    }

    private static bool SpinUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return condition();
    }
}
