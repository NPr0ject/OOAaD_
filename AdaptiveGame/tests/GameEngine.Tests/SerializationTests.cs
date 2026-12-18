using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Runtime;
using GameEngine.Serialization;
using Xunit;

namespace GameEngine.Tests;

public sealed class SerializationTests
{
    private const string ShipDsl = """
        game "Starships"
        team Team1
        object Starship {
            team: Team1
            property Position: Vector2 = (0, 0)
            property Fuel: Number = 100
        }
        command MoveForward(ship: Starship, delta: Vector2) {
            ship.Position = ship.Position + delta
        }
        command SpendFuel(ship: Starship, amount: Number) {
            ship.Fuel = ship.Fuel - amount
        }
        command Movement(ship: Starship, delta: Vector2) {
            check ship.Fuel > 0
            MoveForward(ship, delta)
            SpendFuel(ship, 1)
        }
        capability "Movement" = Movement
        """;

    private const string UpgradedShipDsl = """
        game "Starships"
        team Team1
        object Starship {
            team: Team1
            property Position: Vector2 = (0, 0)
            property Fuel: Number = 100
            property Shield: Number = 5
        }
        command MoveForward(ship: Starship, delta: Vector2) {
            ship.Position = ship.Position + delta
        }
        command SpendFuel(ship: Starship, amount: Number) {
            ship.Fuel = ship.Fuel - amount
        }
        command Movement(ship: Starship, delta: Vector2) {
            check ship.Fuel > 0
            MoveForward(ship, delta)
            SpendFuel(ship, 1)
        }
        capability "Movement" = Movement
        """;

    [Fact]
    public void Snapshot_roundtrip_preserves_state_and_queue()
    {
        var source = BuildGame(ShipDsl);
        var ship = source.Session.World.Find("ship-1")!;

        using (GameScopes.Enter(source.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", ship, new Vector2(2, 0)).Execute();
        }

        var enqueue = source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            });
        Assert.True(enqueue.Accepted);

        var snapshot = GameSnapshotFactory.Capture(source.Session);
        var json = GameSnapshotSerializer.ToJson(snapshot);
        var loaded = GameSnapshotSerializer.FromJson(json);

        Assert.Equal(1, loaded.FormatVersion);
        Assert.Equal("ship-1", loaded.Objects[0].Id);
        Assert.IsType<Vector2>(loaded.Objects[0].Properties["Position"]);
        Assert.Single(loaded.PendingCommands);

        var target = BuildGame(ShipDsl);
        GameMigrator.Cold(loaded, target);

        var restoredShip = target.Session.World.Find("ship-1")!;
        Assert.Equal(new Vector2(2, 0), restoredShip.Properties["Position"]);
        Assert.Equal(99d, restoredShip.Properties["Fuel"]);
        Assert.Equal(1, target.Session.Queue.Count);

        target.Session.Tick();

        Assert.Equal(new Vector2(3, 0), restoredShip.Properties["Position"]);
        Assert.Equal(98d, restoredShip.Properties["Fuel"]);
    }

    [Fact]
    public void Snapshot_scope_registrations_are_descriptors_without_delegates()
    {
        var game = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(game.Session);
        var registrations = snapshot.Scopes
            .SelectMany(scope => scope.Registrations)
            .ToArray();

        Assert.Contains(registrations, registration => registration.Key == "Movement");
        Assert.All(
            registrations,
            registration => Assert.Equal(registration.Key, registration.Target));

        // Находка №20: Kind различает служебные регистрации root scope и capability
        // игры, а не помечает всё подряд как "capability".
        var rootScope = Assert.Single(snapshot.Scopes.Where(scope => scope.IsRoot));
        Assert.NotEmpty(rootScope.Registrations);
        Assert.All(
            rootScope.Registrations,
            registration => Assert.Equal(ScopeRegistrationKind.Root, registration.Kind));

        var gameRegistrations = snapshot.Scopes
            .Where(scope => !scope.IsRoot)
            .SelectMany(scope => scope.Registrations)
            .ToArray();

        Assert.NotEmpty(gameRegistrations);
        Assert.All(
            gameRegistrations,
            registration => Assert.Equal(
                ScopeRegistrationKind.Capability,
                registration.Kind));
        Assert.Contains(
            gameRegistrations,
            registration => string.Equals(
                registration.Key,
                "Movement",
                StringComparison.Ordinal));
    }

    [Fact]
    public void Delta_can_reconstruct_target_snapshot()
    {
        var game = BuildGame(ShipDsl);
        var ship = game.Session.World.Find("ship-1")!;
        var before = GameSnapshotFactory.Capture(game.Session);

        using (GameScopes.Enter(game.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", ship, new Vector2(4, 0)).Execute();
        }

        var after = GameSnapshotFactory.Capture(game.Session);
        var delta = GameSnapshotDeltaFactory.Create(before, after);
        var reconstructed = GameSnapshotDeltaFactory.Apply(delta, before);

        Assert.Single(delta.ChangedObjects);
        Assert.Equal(new Vector2(4, 0), reconstructed.Objects[0].Properties["Position"]);
        Assert.Equal(after.Tick, reconstructed.Tick);
        Assert.Equal(after.Sequence, reconstructed.Sequence);
    }

    [Fact]
    public void Restore_rejects_unknown_snapshot_format_version()
    {
        var game = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(game.Session) with
        {
            FormatVersion = GameSnapshotFactory.CurrentFormatVersion + 1
        };

        var target = BuildGame(ShipDsl);
        Assert.Throws<NotSupportedException>(
            () => SnapshotRestorer.Restore(snapshot, target.Session));
    }

    [Fact]
    public void Cold_migration_continues_a_paused_game_with_pending_commands()
    {
        var source = BuildGame(ShipDsl);
        source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            },
            "cold-move-1");
        source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(2, 0)
            },
            "cold-move-2");
        Assert.True(source.Session.Tick().CommandExecuted);

        source.Session.Pause();
        var snapshot = GameSnapshotFactory.Capture(source.Session);
        var transferred = GameSnapshotSerializer.FromJson(
            GameSnapshotSerializer.ToJson(snapshot));

        var target = BuildGame(ShipDsl, start: false);
        GameMigrator.Cold(transferred, target);

        Assert.Equal(GameStatus.Paused, target.World.Status);
        Assert.Equal(1, target.World.Tick);
        Assert.Equal(1, target.Session.Queue.Count);

        target.Session.Resume();
        Assert.True(target.Session.Tick().CommandExecuted);

        Assert.Equal(2, target.World.Tick);
        Assert.Equal(
            new Vector2(3, 0),
            target.World.Find("ship-1")!.Properties["Position"]);
    }

    [Fact]
    public void Restored_snapshot_replays_remaining_commands_to_same_final_tick()
    {
        var source = BuildGame(ShipDsl);
        for (var index = 0; index < 3; index++)
        {
            var accepted = source.Session.Enqueue(
                "Movement",
                new Dictionary<string, object?>
                {
                    ["objectId"] = "ship-1",
                    ["delta"] = new Vector2(1, index)
                },
                $"replay-{index}");
            Assert.True(accepted.Accepted);
        }

        Assert.True(source.Session.Tick().CommandExecuted);

        var snapshot = GameSnapshotSerializer.FromJson(
            GameSnapshotSerializer.ToJson(
                GameSnapshotFactory.Capture(source.Session)));
        var target = BuildGame(ShipDsl, start: false);
        GameMigrator.Cold(snapshot, target);

        source.Session.Run();
        target.Session.Run();

        Assert.Equal(source.World.Tick, target.World.Tick);
        Assert.Equal(source.World.Sequence, target.World.Sequence);
        Assert.Equal(
            source.World.Find("ship-1")!.Properties["Position"],
            target.World.Find("ship-1")!.Properties["Position"]);
        Assert.Equal(0, target.Session.Queue.Count);
    }

    [Fact]
    public void Cold_migration_marks_target_initialized_without_reinitializing()
    {
        var source = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(source.Session);
        var target = BuildGame(ShipDsl, start: false);

        GameMigrator.Cold(snapshot, target);

        Assert.Throws<InvalidOperationException>(() => target.Session.Start());
        Assert.Single(target.World.Objects);
    }

    [Fact]
    public void Cold_migration_rejects_definition_hash_mismatch_by_default()
    {
        var oldGame = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(oldGame.Session);
        var newGame = BuildGame(UpgradedShipDsl);

        Assert.Throws<NotSupportedException>(
            () => GameMigrator.Cold(snapshot, newGame));
    }

    [Fact]
    public void Cold_migration_can_allow_explicit_additive_property()
    {
        var oldGame = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(oldGame.Session);

        var newGame = BuildGame(UpgradedShipDsl);
        GameMigrator.ColdAdditive(snapshot, newGame);

        var ship = newGame.Session.World.Find("ship-1")!;
        Assert.Equal(5d, ship.Properties["Shield"]);
    }

    [Fact]
    public void Hot_migration_applies_snapshot_to_running_session_with_same_definition()
    {
        var source = BuildGame(ShipDsl);
        var ship = source.Session.World.Find("ship-1")!;

        using (GameScopes.Enter(source.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", ship, new Vector2(3, 0)).Execute();
        }

        var snapshot = GameSnapshotFactory.Capture(source.Session);
        var target = BuildGame(ShipDsl);

        GameMigrator.Hot(snapshot, target.Session);

        var restoredShip = target.Session.World.Find("ship-1")!;
        Assert.Equal(new Vector2(3, 0), restoredShip.Properties["Position"]);
        Assert.Equal(99d, restoredShip.Properties["Fuel"]);
    }

    [Fact]
    public void Hot_migration_rejects_definition_hash_mismatch()
    {
        var oldGame = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(oldGame.Session);
        var newGame = BuildGame(UpgradedShipDsl);

        Assert.Throws<NotSupportedException>(
            () => GameMigrator.Hot(snapshot, newGame.Session));
    }

    [Fact]
    public void Snapshot_restores_rng_state_and_continues_sequence()
    {
        var source = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(source.Session);
        var expected = source.Session.World.Random.NextInt(0, 10_000);

        var loaded = GameSnapshotSerializer.FromJson(GameSnapshotSerializer.ToJson(snapshot));
        Assert.NotNull(loaded.Rng);
        Assert.Equal(GameRandom.AlgorithmName, loaded.Rng!.Algorithm);

        var target = BuildGame(ShipDsl);
        GameMigrator.Cold(loaded, target);

        Assert.Equal(expected, target.Session.World.Random.NextInt(0, 10_000));
    }

    [Fact]
    public void Snapshot_json_contains_descriptors_but_no_live_delegates()
    {
        var game = BuildGame(ShipDsl);
        var snapshot = GameSnapshotFactory.Capture(game.Session);
        var json = GameSnapshotSerializer.ToJson(snapshot);

        Assert.Contains("\"currentScopeId\"", json);
        Assert.Contains("\"scopes\"", json);
        Assert.Contains("\"registrations\"", json);
        Assert.DoesNotContain("System.Func", json);
        Assert.DoesNotContain("PropertyInfo", json);
        Assert.DoesNotContain("IServiceProvider", json);
    }

    [Fact]
    public void Restored_queue_continues_sequence_after_world_sequence()
    {
        var source = BuildGame(ShipDsl);
        source.Session.World.Sequence = 42;
        var snapshot = GameSnapshotFactory.Capture(source.Session);

        var target = BuildGame(ShipDsl);
        GameMigrator.Cold(snapshot, target);

        var enqueue = target.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            },
            "after-migration");

        Assert.True(enqueue.Accepted);
        Assert.True(enqueue.Envelope!.Sequence > snapshot.Sequence);
        Assert.Equal(43, enqueue.Envelope.Sequence);
    }

    [Fact]
    public void Queued_object_reference_is_serialized_as_id_and_resolved_after_restore()
    {
        var source = BuildGame(ShipDsl);
        var ship = source.Session.World.Find("ship-1")!;
        var enqueue = source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = ship,
                ["delta"] = new Vector2(1, 0)
            });
        Assert.True(enqueue.Accepted);

        var snapshot = GameSnapshotFactory.Capture(source.Session);
        var loaded = GameSnapshotSerializer.FromJson(GameSnapshotSerializer.ToJson(snapshot));

        var target = BuildGame(ShipDsl);
        GameMigrator.Cold(loaded, target);
        target.Session.Tick();

        var restoredShip = target.Session.World.Find("ship-1")!;
        Assert.Equal(new Vector2(1, 0), restoredShip.Properties["Position"]);
        Assert.Equal(99d, restoredShip.Properties["Fuel"]);
    }

    [Fact]
    public void Snapshot_preserves_idempotency_history_across_restart()
    {
        var source = BuildGame(ShipDsl);
        var enqueue = source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            },
            "client-request-1");
        Assert.True(enqueue.Accepted);
        source.Session.Tick();

        var snapshot = GameSnapshotFactory.Capture(source.Session);
        var target = BuildGame(ShipDsl);
        GameMigrator.Cold(snapshot, target);

        var duplicate = target.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            },
            "client-request-1");

        Assert.False(duplicate.Accepted);
        Assert.Equal(EnqueueStatus.RejectedDuplicate, duplicate.Status);
    }

    [Fact]
    public void Delta_reconstructs_target_snapshot_from_base()
    {
        var source = BuildGame(ShipDsl);
        var before = GameSnapshotFactory.Capture(source.Session);

        var enqueue = source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(2, 1)
            });
        Assert.True(enqueue.Accepted);
        source.Session.Tick();

        var after = GameSnapshotFactory.Capture(source.Session);
        var delta = GameSnapshotDeltaFactory.Create(before, after);
        var reconstructed = GameSnapshotDeltaFactory.Apply(delta, before);

        Assert.Equal(after.Sequence, reconstructed.Sequence);
        Assert.Equal(after.Tick, reconstructed.Tick);
        Assert.Equal(
            new Vector2(2, 1),
            reconstructed.Objects.Single(item => item.Id == "ship-1").Properties["Position"]);
        Assert.Empty(reconstructed.PendingCommands);
        Assert.Equal(99d, reconstructed.Objects.Single(item => item.Id == "ship-1").Properties["Fuel"]);
    }

    [Fact]
    public void Hot_replica_applies_delta_and_ignores_duplicate()
    {
        var source = BuildGame(ShipDsl);
        var target = BuildGame(ShipDsl);
        var replica = new HotMigrationReplica(target.Session);

        var before = GameSnapshotFactory.Capture(source.Session);
        source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            });
        source.Session.Tick();
        var after = GameSnapshotFactory.Capture(source.Session);

        var delta = GameSnapshotDeltaFactory.Create(before, after);
        Assert.Equal(DeltaApplyStatus.Applied, replica.ApplyDelta(delta));

        var targetShip = target.World.Find("ship-1")!;
        Assert.Equal(new Vector2(1, 0), targetShip.Properties["Position"]);
        Assert.Equal(1, replica.LastSequence);

        Assert.Equal(DeltaApplyStatus.Duplicate, replica.ApplyDelta(delta));
        Assert.Equal(new Vector2(1, 0), targetShip.Properties["Position"]);
    }

    [Fact]
    public void Hot_cutover_stops_old_leader_and_replica_accepts_commands()
    {
        var source = BuildGame(ShipDsl);
        var baseSnapshot = GameSnapshotFactory.Capture(source.Session);

        source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            },
            "hot-leader-1");
        Assert.True(source.Session.Tick().CommandExecuted);

        var target = BuildGame(ShipDsl);
        var replica = new HotMigrationReplica(target.Session);
        var delta = GameSnapshotDeltaFactory.Create(
            baseSnapshot,
            GameSnapshotFactory.Capture(source.Session));

        Assert.Equal(DeltaApplyStatus.Applied, replica.ApplyDelta(delta));

        source.Session.Stop();
        Assert.Equal(GameStatus.Stopped, source.World.Status);
        Assert.Equal(
            EnqueueStatus.RejectedNotRunning,
            source.Session.Enqueue(
                "Movement",
                new Dictionary<string, object?> { ["objectId"] = "ship-1" },
                "hot-leader-2").Status);

        var accepted = target.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            },
            "hot-replica-1");
        Assert.True(accepted.Accepted);
        Assert.True(target.Session.Tick().CommandExecuted);

        Assert.Equal(2, target.World.Tick);
        Assert.Equal(
            new Vector2(2, 0),
            target.World.Find("ship-1")!.Properties["Position"]);
    }

    [Fact]
    public void Hot_replica_detects_gap_and_requires_full_snapshot()
    {
        var source = BuildGame(ShipDsl);
        var baseSnapshot = GameSnapshotFactory.Capture(source.Session);

        source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 0)
            });
        source.Session.Tick();
        var middle = GameSnapshotFactory.Capture(source.Session);

        source.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(1, 1)
            });
        source.Session.Tick();
        var end = GameSnapshotFactory.Capture(source.Session);

        var target = BuildGame(ShipDsl);
        var replica = new HotMigrationReplica(target.Session);
        var secondDelta = GameSnapshotDeltaFactory.Create(middle, end);

        Assert.Throws<HotMigrationGapException>(() => replica.ApplyDelta(secondDelta));
        Assert.Equal(0, replica.LastSequence);

        var firstDelta = GameSnapshotDeltaFactory.Create(baseSnapshot, middle);
        Assert.Equal(DeltaApplyStatus.Applied, replica.ApplyDelta(firstDelta));
        Assert.Equal(DeltaApplyStatus.Applied, replica.ApplyDelta(secondDelta));

        Assert.Equal(
            new Vector2(2, 1),
            target.World.Find("ship-1")!.Properties["Position"]);
        Assert.Equal(2, replica.LastSequence);
    }

    [Fact]
    public void Host_pause_snapshot_stop_restore_and_resume_round_trip()
    {
        var game = BuildGame(ShipDsl);
        var host = new GameHost(game);

        game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(2, 0)
            });
        game.Session.Tick();

        host.Pause();
        host.Snapshot();
        host.Stop();

        Assert.NotNull(host.LastSnapshot);
        Assert.Equal(GameStatus.Stopped, host.Session.World.Status);

        host.StartFromLastSnapshot(() => BuildGame(ShipDsl, start: false));

        Assert.Equal(GameStatus.Paused, host.Session.World.Status);
        Assert.Equal(
            new Vector2(2, 0),
            host.Session.World.Find("ship-1")!.Properties["Position"]);

        host.Resume();
        Assert.Equal(GameStatus.Running, host.Session.World.Status);
    }

    [Fact]
    public void Host_start_new_uses_explicit_new_game_mode()
    {
        var first = BuildGame(ShipDsl);
        first.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(5, 0)
            });
        first.Session.Tick();
        var host = new GameHost(first);
        host.Stop();

        host.StartNew(() => BuildGame(ShipDsl, start: false));

        Assert.Equal(GameStatus.Running, host.Session.World.Status);
        Assert.Equal(
            new Vector2(0, 0),
            host.Session.World.Find("ship-1")!.Properties["Position"]);
    }

    private static GameBuildResult BuildGame(string dsl, bool start = true)
    {
        var compiled = new DslCompiler().Compile(dsl);
        var builder = new GameBuilder(
                "starships",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .WithInitialObject("ship-1", "Starship");

        return start ? builder.BuildAndStart() : builder.Build();
    }
}
