using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.IoC;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class BuilderAndCommandTests
{
    private static GameBuildResult BuildShipGame(InMemoryGameEventSink? events = null)
    {
        events ??= new InMemoryGameEventSink();
        var adapters = AdapterFactoryBuilder.Create(typeof(BuilderAndCommandTests).Assembly);

        return new GameBuilder("test-game", adapters, events)
            .WithTeam("red")
            .WithTeam("blue")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", new Vector2(2, 0))
                .Property("Angle", new Angle(0, 1))
                .Property("AngularVelocity", new Angle(1, 4))
                .Property("Fuel", 10)
                .Property("MaxFuel", 10)
                .Property("Ammo", 2)
                .Property("MaxAmmo", 2)
                .Property("Health", 1)
                .Capability("Movement", (context, item, _) =>
                    new MoveCommand(context.Adapters, item, context.Events)))
            .WithInitialObject(
                "ship-1",
                "ship",
                new Dictionary<string, object?> { ["Team"] = "red" })
            .BuildAndStart();
    }

    [Fact]
    public void Builder_creates_macro_and_starts_game()
    {
        var events = new InMemoryGameEventSink();
        var result = BuildShipGame(events);

        Assert.IsType<InitializeGameCommand>(result.InitializationCommand);
        Assert.Equal(GameStatus.Running, result.World.Status);
        Assert.NotNull(result.World.Find("ship-1"));
        Assert.Contains(events.Events, e => e.Type == "GameStarted");
        Assert.Contains(events.Events, e => e.Type == "ShowStart");
    }

    [Fact]
    public void Movement_capability_resolves_to_macro_move()
    {
        var result = BuildShipGame();
        var ship = result.World.Find("ship-1")!;

        using (GameScopes.Enter(result.Scope))
        {
            var command = GameIoC.Resolve<ICommand>("Movement", ship);
            command.Execute();
        }

        Assert.Equal(new Vector2(2, 0), ship.Properties["Position"]);
        Assert.Equal(9, ship.Properties["Fuel"]);
    }

    [Fact]
    public void Shoot_macro_spawns_projectile_and_spends_ammo()
    {
        var events = new InMemoryGameEventSink();
        var result = BuildShipGame(events);
        var ship = result.World.Find("ship-1")!;

        var projectile = new GameItem(
            "rocket-1",
            "rocket",
            new Dictionary<string, object?> { ["Position"] = Vector2.Zero });

        // Игровая лексика («снаряд», событие ProjectileSpawned) живёт в
        // policy-библиотеке SpaceArena, а не в ядре.
        var shoot = new ShootProjectileCommand(
            result.Session.Adapters,
            ship,
            result.World,
            () => projectile,
            events);

        shoot.Execute();

        Assert.NotNull(result.World.Find("rocket-1"));
        Assert.Equal(1, ship.Properties["Ammo"]);
        Assert.Contains(events.Events, e => e.Type == "ProjectileSpawned");
    }

    /// <summary>
    /// Обобщённая команда ядра не знает игровой лексики: по умолчанию публикуется
    /// нейтральное событие, а имя события и текст — параметры, которые
    /// переопределяет policy-библиотека.
    /// </summary>
    [Fact]
    public void Generic_shoot_command_uses_neutral_defaults_and_accepts_event_parameters()
    {
        var events = new InMemoryGameEventSink();
        var result = BuildShipGame(events);
        var ship = result.World.Find("ship-1")!;
        var spawned = new GameItem(
            "object-1",
            "object",
            new Dictionary<string, object?> { ["Position"] = Vector2.Zero });

        new ShootCommand(
            result.Session.Adapters,
            ship,
            result.World,
            () => spawned,
            events).Execute();

        Assert.NotNull(result.World.Find("object-1"));
        Assert.Equal(1, ship.Properties["Ammo"]);
        Assert.False(events.Contains("ProjectileSpawned"));

        var published = Assert.Single(events.Events.Where(
            e => string.Equals(e.Type, ShootCommand.DefaultEventType, StringComparison.Ordinal)));
        Assert.Equal("Object 'object-1' was spawned.", published.Message);

        var customEvents = new InMemoryGameEventSink();
        var custom = new GameItem("object-2", "object");

        new ShootCommand(
            result.Session.Adapters,
            ship,
            result.World,
            () => custom,
            customEvents,
            ammoCost: 1,
            eventType: "ObjectCustomSpawned",
            messageFactory: item => $"Custom object '{item.Id}' appeared.").Execute();

        Assert.NotNull(result.World.Find("object-2"));
        Assert.Equal(0, ship.Properties["Ammo"]);
        var customPublished = Assert.Single(customEvents.Events.Where(
            e => string.Equals(e.Type, "ObjectCustomSpawned", StringComparison.Ordinal)));
        Assert.Equal("Custom object 'object-2' appeared.", customPublished.Message);
    }

    [Fact]
    public void Intent_command_resolves_capability_from_current_scope()
    {
        var adapters = AdapterFactoryBuilder.Create(typeof(BuilderAndCommandTests).Assembly);
        var events = new InMemoryGameEventSink();
        var result = new GameBuilder("intent-game", adapters, events)
            .WithTeam("red")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", new Vector2(1, 0))
                .Property("Fuel", 5)
                .Property("MaxFuel", 5)
                .Capability("Movement", (context, item, _) =>
                    new MoveCommand(context.Adapters, item, context.Events)))
            .WithCapability("IntentMove", (context, item, _) =>
                new IntentMoveForwardCommand(item, context.Events, context))
            .WithInitialObject(
                "ship-1",
                "ship",
                new Dictionary<string, object?> { ["Team"] = "red" })
            .BuildAndStart();

        var ship = result.World.Find("ship-1")!;
        var enqueue = result.Session.Enqueue(
            "IntentMove",
            new Dictionary<string, object?> { ["objectId"] = ship });

        Assert.True(enqueue.Accepted);
        result.Session.Tick();

        Assert.Equal(new Vector2(1, 0), ship.Properties["Position"]);
        Assert.Equal(4, ship.Properties["Fuel"]);
    }

    [Fact]
    public void Queue_rejects_duplicate_and_full()
    {
        var queue = new CommandQueue(maxSize: 1);

        var first = queue.Enqueue(
            "scope",
            "Move",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" },
            "key-1");

        var duplicate = queue.Enqueue(
            "scope",
            "Move",
            new Dictionary<string, object?> { ["objectId"] = "ship-2" },
            "key-1");

        var full = queue.Enqueue(
            "scope",
            "Move",
            new Dictionary<string, object?> { ["objectId"] = "ship-3" },
            "key-2");

        Assert.True(first.Accepted);
        Assert.Equal(EnqueueStatus.RejectedDuplicate, duplicate.Status);
        Assert.Equal(EnqueueStatus.RejectedQueueFull, full.Status);
    }

    [Fact]
    public void Destroy_ship_triggers_win_condition()
    {
        var events = new InMemoryGameEventSink();
        var adapters = AdapterFactoryBuilder.Create();
        var result = new GameBuilder("win-game", adapters, events)
            .WithTeam("red")
            .WithTeam("blue")
            .WithObjectType("ship", type => type.Property("Health", 1))
            .WithInitialObject("red-1", "ship", new Dictionary<string, object?> { ["Team"] = "red" })
            .WithInitialObject("blue-1", "ship", new Dictionary<string, object?> { ["Team"] = "blue" })
            .BuildAndStart();

        var red = result.World.Find("red-1")!;
        new DestroyShipCommand(result.World, red, events).Execute();

        Assert.Equal(GameStatus.Finished, result.World.Status);
        Assert.Equal("blue", result.World.WinnerTeam);
        Assert.Contains(events.Events, e => e.Type == "GameFinished");
    }

    [Fact]
    public void Matchmaking_commands_update_world()
    {
        var events = new InMemoryGameEventSink();
        var world = new GameWorld();

        new SelectModeCommand(world, events, "team-deathmatch").Execute();
        new StartMatchmakingCommand(world, events).Execute();
        new DistributeTeamsCommand(world, events, new[] { "p1", "p2" }, new[] { "red", "blue" }).Execute();
        new StartLobbyCommand(world, events).Execute();

        Assert.Equal("team-deathmatch", world.Mode);
        Assert.Equal(MatchmakingStatus.Found, world.MatchmakingStatus);
        Assert.Equal("red", world.PlayerTeams["p1"]);
        Assert.Equal("blue", world.PlayerTeams["p2"]);
        Assert.Equal(GameStatus.Lobby, world.Status);
    }

    [Fact]
    public void Refill_fuel_and_turn_commands_work()
    {
        var events = new InMemoryGameEventSink();
        var result = BuildShipGame(events);
        var ship = result.World.Find("ship-1")!;

        ((GameItem)ship).SetProperty("Fuel", 1);
        new RefillFuelCommand(result.Session.Adapters, ship, events).Execute();
        new TurnCommand(result.Session.Adapters, ship, events).Execute();

        Assert.Equal(10, ship.Properties["Fuel"]);
        Assert.Equal(new Angle(1, 4), (Angle)ship.Properties["Angle"]!);
    }

    [Fact]
    public void Knight_movement_is_defined_by_capability_not_core()
    {
        var events = new InMemoryGameEventSink();
        var adapters = AdapterFactoryBuilder.Create();
        var result = new GameBuilder("chess", adapters, events)
            .WithTeam("white")
            .WithObjectType("knight", type => type
                .Property("Position", new Vector2(1, 0))
                .Property("HasMoved", false)
                .Capability("Movement", (_, item, args) =>
                    new KnightMoveCommand(item, (Vector2)args[1]!)))
            .WithInitialObject(
                "knight-1",
                "knight",
                new Dictionary<string, object?> { ["Team"] = "white" })
            .BuildAndStart();

        var knight = result.World.Find("knight-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            var command = GameIoC.Resolve<ICommand>(
                "Movement",
                knight,
                new Vector2(3, 1));
            command.Execute();
        }

        Assert.Equal(new Vector2(3, 1), knight.Properties["Position"]);
        Assert.Equal(true, knight.Properties["HasMoved"]);
    }

    [Fact]
    public void Session_publishes_action_rejected_for_macro_rejection()
    {
        var events = new InMemoryGameEventSink();
        var result = new GameBuilder(
                "reject-game",
                AdapterFactoryBuilder.Create(),
                events)
            .WithTeam("red")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", Vector2.UnitX)
                .Property("Fuel", 0)
                .Property("MaxFuel", 10)
                .Capability("Movement", (context, item, _) =>
                    new MoveCommand(context.Adapters, item, context.Events)))
            .WithInitialObject(
                "ship-1",
                "ship",
                new Dictionary<string, object?> { ["Team"] = "red" })
            .BuildAndStart();

        result.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });
        var tick = result.Session.Tick();

        Assert.IsType<CommandRejectedException>(tick.Error);
        Assert.Contains(events.Events, e => e.Type == "ActionRejected");
        Assert.DoesNotContain(events.Events, e => e.Type == "CommandFailed");
        Assert.Equal(
            Vector2.Zero,
            result.World.Find("ship-1")!.Properties["Position"]);
    }

    [Fact]
    public void GameBuilder_accepts_fake_adapters_and_event_sink()
    {
        var adapters = new RecordingAdapterFactory(AdapterFactoryBuilder.Create());
        var events = new RecordingEventSink();

        var result = new GameBuilder("dip-game", adapters, events)
            .WithTeam("red")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", Vector2.UnitX))
            .WithInitialObject(
                "ship-1",
                "ship",
                new Dictionary<string, object?> { ["Team"] = "red" })
            .BuildAndStart();

        var ship = result.World.Find("ship-1")!;

        // Composition root принимает порты снаружи и не создаёт реализации внутри.
        Assert.Same(adapters, result.Session.Adapters);
        Assert.Same(events, result.Session.Events);

        var adapter = result.Session.Adapters.Create<ITestMoving>(ship);

        Assert.Equal(1, adapters.Created);
        Assert.Equal(Vector2.UnitX, adapter.Velocity);
        Assert.Contains(events.Events, e => e.Type == "GameStarted");
        Assert.Contains(events.Events, e => e.Type == "ShowStart");
    }

    [Fact]
    public void Enqueue_returns_idempotency_key_and_duplicate_does_not_change_state_twice()
    {
        var result = BuildShipGame();
        var ship = result.World.Find("ship-1")!;
        var arguments = new Dictionary<string, object?> { ["objectId"] = ship };

        var first = result.Session.Enqueue("Movement", arguments, "client-key-1");

        Assert.True(first.Accepted);
        Assert.Equal("client-key-1", first.Envelope!.IdempotencyKey);

        Assert.True(result.Session.Tick().CommandExecuted);
        Assert.Equal(new Vector2(2, 0), ship.Properties["Position"]);
        Assert.Equal(9, ship.Properties["Fuel"]);

        var repeat = result.Session.Enqueue("Movement", arguments, "client-key-1");

        Assert.Equal(EnqueueStatus.RejectedDuplicate, repeat.Status);
        Assert.Null(repeat.Envelope);
        Assert.Equal(0, result.Session.Queue.Count);
        Assert.False(result.Session.Tick().CommandExecuted);
        Assert.Equal(new Vector2(2, 0), ship.Properties["Position"]);
        Assert.Equal(9, ship.Properties["Fuel"]);

        // Ключ, посчитанный ядром, тоже возвращается клиенту в результате.
        var automatic = result.Session.Enqueue("Movement", arguments);

        Assert.True(automatic.Accepted);
        Assert.False(string.IsNullOrWhiteSpace(automatic.Envelope!.IdempotencyKey));
    }

    private sealed class KnightMoveCommand : ICommand
    {
        private readonly IGameItem _item;
        private readonly Vector2 _target;

        public KnightMoveCommand(IGameItem item, Vector2 target)
        {
            _item = item;
            _target = target;
        }

        public void Execute()
        {
            var position = (Vector2)_item.Properties["Position"]!;
            var dx = _target.X - position.X;
            var dy = _target.Y - position.Y;

            if (Math.Abs(dx) != 2 || Math.Abs(dy) != 1)
            {
                throw new CommandRejectedException(
                    $"Knight cannot move from {position} to {_target}.");
            }

            ((GameItem)_item).SetProperty("Position", _target);
            ((GameItem)_item).SetProperty("HasMoved", true);
        }
    }
}
