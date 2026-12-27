using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class DslTests
{
    [Fact]
    public void Parser_preserves_all_top_level_declarations()
    {
        const string source = """
            game "Sample"
            team Red
            interface IPoint { property X: Number }
            object Point implements IPoint { team: Red property X: Number = 0 }
            command Shift(p: Point) { p.X = p.X + 1 }
            capability "Step" = Shift
            initial "p1": Point
            """;

        var game = new DslParser(new DslLexer(source).Tokenize()).Parse();

        Assert.Equal("Sample", game.Name);
        Assert.Equal("Red", Assert.Single(game.Teams));
        Assert.Equal("IPoint", Assert.Single(game.Interfaces).Name);
        Assert.Equal("Point", Assert.Single(game.Objects).Name);
        Assert.Equal("Shift", Assert.Single(game.Commands).Name);
        Assert.Equal("Step", Assert.Single(game.Capabilities).Key);
        Assert.Equal("p1", Assert.Single(game.InitialObjects).Id);
    }

    [Fact]
    public void Ship_dsl_compiles_and_moves_with_fuel_check()
    {
        const string source = """
            game "Starships"

            team Team1
            team Team2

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

            command Movement(ship: Starship, delta: Vector2 = (1, 0)) {
                check ship.Fuel > 0
                MoveForward(ship, delta)
                SpendFuel(ship, 1)
            }

            capability "Movement" = Movement
            """;

        var compiled = new DslCompiler().Compile(source);
        var events = new InMemoryGameEventSink();
        var result = new GameBuilder(
                "starships",
                AdapterFactoryBuilder.Create(),
                events)
            .WithCompiledGame(compiled)
            .WithInitialObject("ship-1", "Starship")
            .BuildAndStart();

        var ship = result.World.Find("ship-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            GameIoC.Resolve<ICommand>(
                "Movement",
                ship,
                new Vector2(2, 1)).Execute();
        }

        Assert.Equal(new Vector2(2, 1), ship.Properties["Position"]);
        Assert.Equal(99d, ship.Properties["Fuel"]);
        Assert.Equal("Team1", ship.Properties["Team"]);
    }

    [Fact]
    public void Dsl_capability_can_be_resolved_with_only_the_object_using_default_parameter()
    {
        const string source = """
            game "Starships"
            team Team1
            object Starship {
                team: Team1
                property Position: Vector2 = (0, 0)
                property Fuel: Number = 100
            }
            command Movement(ship: Starship, delta: Vector2 = (1, 0)) {
                check ship.Fuel > 0
                ship.Position = ship.Position + delta
                ship.Fuel = ship.Fuel - 1
            }
            capability "Movement" = Movement
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "starships",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .WithInitialObject("ship-1", "Starship")
            .BuildAndStart();

        var ship = result.World.Find("ship-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", ship).Execute();
        }

        Assert.Equal(new Vector2(1, 0), ship.Properties["Position"]);
        Assert.Equal(99d, ship.Properties["Fuel"]);
    }

    [Fact]
    public void Tank_dsl_uses_its_own_movement_formula()
    {
        const string source = """
            game "Tanks"

            team Red
            team Blue

            object Tank {
                team: Red
                property Position: Vector2 = (4, 4)
                property TrackSpeed: Number = 2
                property Direction: Vector2 = (1, 0)
            }

            command TrackMove(tank: Tank, cells: Vector2) {
                tank.Position = tank.Position + tank.Direction * cells.x
            }

            command Movement(tank: Tank, cells: Vector2) {
                check tank.TrackSpeed > 0
                TrackMove(tank, cells)
            }

            capability "Movement" = Movement
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "tanks",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .WithInitialObject("tank-1", "Tank")
            .BuildAndStart();

        var tank = result.World.Find("tank-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            GameIoC.Resolve<ICommand>(
                "Movement",
                tank,
                new Vector2(2, 0)).Execute();
        }

        Assert.Equal(new Vector2(6, 4), tank.Properties["Position"]);
    }

    [Fact]
    public void Knight_dsl_validates_chess_rule_without_engine_changes()
    {
        const string source = """
            game "Chess"

            team White
            team Black

            object Knight {
                team: White
                property Position: Vector2 = (1, 0)
                property HasMoved: Boolean = false
            }

            command KnightMove(piece: Knight, target: Vector2) {
                check target.x == piece.Position.x + 2
                check target.y == piece.Position.y + 1
                piece.Position = target
                piece.HasMoved = true
            }

            capability "Movement" = KnightMove
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "chess",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .WithInitialObject("knight-1", "Knight")
            .BuildAndStart();

        var knight = result.World.Find("knight-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            GameIoC.Resolve<ICommand>(
                "Movement",
                knight,
                new Vector2(3, 1)).Execute();
        }

        Assert.Equal(new Vector2(3, 1), knight.Properties["Position"]);
        Assert.Equal(true, knight.Properties["HasMoved"]);
    }

    [Fact]
    public void Knight_dsl_rejects_illegal_move()
    {
        const string source = """
            game "Chess"

            team White

            object Knight {
                team: White
                property Position: Vector2 = (1, 0)
            }

            command KnightMove(piece: Knight, target: Vector2) {
                check target.x == piece.Position.x + 2
                check target.y == piece.Position.y + 1
                piece.Position = target
            }

            capability "Movement" = KnightMove
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "chess",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .WithInitialObject("knight-1", "Knight")
            .BuildAndStart();

        var knight = result.World.Find("knight-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            var command = GameIoC.Resolve<ICommand>(
                "Movement",
                knight,
                new Vector2(2, 2));

            Assert.Throws<CommandRejectedException>(() => command.Execute());
        }
    }

    [Fact]
    public void Dsl_check_failure_rolls_back_object_properties()
    {
        const string source = """
            game "Rollback"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
                property Fuel: Number = 100
            }
            command Movement(ship: Ship) {
                ship.Position = (9, 9)
                ship.Fuel = 1
                check ship.Fuel < 0
            }
            capability "Movement" = Movement
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "rollback",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .WithInitialObject("ship-1", "Ship")
            .BuildAndStart();

        var ship = result.World.Find("ship-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            var command = GameIoC.Resolve<ICommand>("Movement", ship);
            Assert.Throws<CommandRejectedException>(() => command.Execute());
        }

        Assert.Equal(new Vector2(0, 0), ship.Properties["Position"]);
        Assert.Equal(100d, ship.Properties["Fuel"]);
    }

    [Fact]
    public void Dsl_initial_declaration_creates_objects_without_manual_builder_call()
    {
        const string source = """
            game "Initial"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (2, 3)
            }
            command Move(ship: Ship) {
                ship.Position = ship.Position + (1, 0)
            }
            initial "ship-1": Ship
            capability "Movement" = Move
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "initial",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .BuildAndStart();

        var ship = result.World.Find("ship-1");
        Assert.NotNull(ship);
        Assert.Equal(new Vector2(2, 3), ship!.Properties["Position"]);
    }

    [Fact]
    public void Dsl_compiles_from_game_file()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"gameengine-{Guid.NewGuid():N}.game");
        var source = """
            game "FileGame"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
            }
            initial "ship-1": Ship
            capability "Movement" = Move
            command Move(ship: Ship) {
                ship.Position = ship.Position + (1, 0)
            }
            """;

        File.WriteAllText(path, source);
        try
        {
            var compiled = new DslCompiler().CompileFile(path);
            Assert.Equal("FileGame", compiled.Definition.Id);
            Assert.Single(compiled.Definition.InitialObjects);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Two_game_files_load_in_one_process_and_run_in_different_scopes()
    {
        var shipPath = Path.Combine(Path.GetTempPath(), $"ship-{Guid.NewGuid():N}.game");
        var tankPath = Path.Combine(Path.GetTempPath(), $"tank-{Guid.NewGuid():N}.game");
        var shipSource = """
            game "FileShips"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
            }
            command Movement(ship: Ship, delta: Vector2 = (2, 0)) {
                ship.Position = ship.Position + delta
            }
            initial "ship-1": Ship
            capability "Movement" = Movement
            """;
        var tankSource = """
            game "FileTanks"
            team Team1
            object Tank {
                team: Team1
                property Position: Vector2 = (4, 4)
            }
            command Movement(tank: Tank, delta: Vector2 = (1, 1)) {
                tank.Position = tank.Position + delta
            }
            initial "tank-1": Tank
            capability "Movement" = Movement
            """;

        File.WriteAllText(shipPath, shipSource);
        File.WriteAllText(tankPath, tankSource);

        try
        {
            var compiler = new DslCompiler();
            var adapters = AdapterFactoryBuilder.Create();
            var events = new InMemoryGameEventSink();

            var ships = new GameBuilder("FileShips", adapters, events)
                .WithCompiledGame(compiler.CompileFile(shipPath))
                .BuildAndStart();
            var tanks = new GameBuilder("FileTanks", adapters, events)
                .WithCompiledGame(compiler.CompileFile(tankPath))
                .BuildAndStart();

            Assert.NotEqual(ships.Scope.Id, tanks.Scope.Id);

            using (GameScopes.Enter(ships.Scope))
            {
                GameIoC.Resolve<ICommand>(
                    "Movement",
                    ships.World.Find("ship-1")!).Execute();
            }

            using (GameScopes.Enter(tanks.Scope))
            {
                GameIoC.Resolve<ICommand>(
                    "Movement",
                    tanks.World.Find("tank-1")!).Execute();
            }

            Assert.Equal(
                new Vector2(2, 0),
                ships.World.Find("ship-1")!.Properties["Position"]);
            Assert.Equal(
                new Vector2(5, 5),
                tanks.World.Find("tank-1")!.Properties["Position"]);
        }
        finally
        {
            File.Delete(shipPath);
            File.Delete(tankPath);
        }
    }

    [Fact]
    public void Dsl_local_variables_can_hold_vectors()
    {
        const string source = """
            game "Locals"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
            }
            command Movement(ship: Ship) {
                let step = (3, 2)
                ship.Position = ship.Position + step
            }
            initial "ship-1": Ship
            capability "Movement" = Movement
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "locals",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .BuildAndStart();

        var ship = result.World.Find("ship-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", ship).Execute();
        }

        Assert.Equal(new Vector2(3, 2), ship.Properties["Position"]);
    }

    [Fact]
    public void Parser_reports_line_and_column_for_malformed_game_file()
    {
        const string source = """
            game "Broken"
            team Red
            object Ship {
                team: Red
                property Position: Vector2 = (0, 0)
            """;

        var exception = Assert.Throws<DslParseException>(
            () => new DslCompiler().Compile(source));

        Assert.True(exception.Line > 0);
        Assert.True(exception.Column > 0);
        Assert.Contains($"{exception.Line}:{exception.Column}", exception.Message);
    }

    [Fact]
    public void Definition_hash_changes_when_dsl_command_body_changes()
    {
        const string first = """
            game "Hash"
            team Red
            object Ship {
                team: Red
                property Fuel: Number = 10
            }
            command Spend(ship: Ship) {
                ship.Fuel = ship.Fuel - 1
            }
            initial "ship-1": Ship
            capability "Spend" = Spend
            """;
        var second = first.Replace(
            "ship.Fuel - 1",
            "ship.Fuel - 2",
            StringComparison.Ordinal);

        var firstHash = new DslCompiler().Compile(first).Definition.Hash;
        var secondHash = new DslCompiler().Compile(second).Definition.Hash;

        Assert.NotEqual(firstHash, secondHash);
    }

    [Fact]
    public void Definition_hash_changes_when_property_default_changes()
    {
        static GameDefinition Build(int fuel) =>
            new GameBuilder(
                    "hash",
                    AdapterFactoryBuilder.Create(),
                    new InMemoryGameEventSink())
                .WithTeam("Red")
                .WithObjectType("Ship", type => type
                    .Property("Fuel", fuel)
                    .Capability("Spend", (_, _, _) => new NoopCommand()))
                .Build()
                .Definition;

        Assert.NotEqual(Build(10).Hash, Build(11).Hash);
    }

    [Fact]
    public void Dsl_supports_dotted_types_spawn_destroy_return_and_rollback()
    {
        const string source = """
            game "Spawn"

            team Red

            object Game.Player {
                team: Red
                property Position: Vector2 = (0, 0)
            }

            object Game.Enemy {
                team: Red
                property Position: Vector2 = (5, 5)
                property Active: Boolean = true
            }

            command SpawnEnemy(player: Game.Player) {
                spawn "enemy-2": Game.Enemy
                return
                player.Position = (9, 9)
            }

            command DestroyEnemy(player: Game.Player) {
                destroy "enemy-2"
            }

            command SpawnThenFail(player: Game.Player) {
                spawn "enemy-3": Game.Enemy
                check player.Position.x == 100
            }

            command DestroyThenFail(player: Game.Player) {
                destroy "enemy-2"
                check player.Position.x == 100
            }

            initial "player-1": Game.Player
            capability "SpawnEnemy" = SpawnEnemy
            capability "DestroyEnemy" = DestroyEnemy
            capability "SpawnThenFail" = SpawnThenFail
            capability "DestroyThenFail" = DestroyThenFail
            """;

        var compiled = new DslCompiler().Compile(source);
        var result = new GameBuilder(
                "spawn",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .BuildAndStart();

        var player = result.World.Find("player-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            GameIoC.Resolve<ICommand>("SpawnEnemy", player).Execute();

            var enemy = result.World.Find("enemy-2");
            Assert.NotNull(enemy);
            Assert.Equal("Game.Enemy", enemy.Type);
            Assert.Equal(new Vector2(5, 5), enemy.Properties["Position"]);
            Assert.Equal(true, enemy.Properties["Active"]);
            Assert.Equal(new Vector2(0, 0), player.Properties["Position"]);

            Assert.Throws<CommandRejectedException>(
                () => GameIoC.Resolve<ICommand>("SpawnThenFail", player).Execute());
            Assert.Null(result.World.Find("enemy-3"));
            Assert.False(result.World.IsDestroyed("enemy-2"));

            Assert.Throws<CommandRejectedException>(
                () => GameIoC.Resolve<ICommand>("DestroyThenFail", player).Execute());
            Assert.False(result.World.IsDestroyed("enemy-2"));

            GameIoC.Resolve<ICommand>("DestroyEnemy", player).Execute();
            Assert.True(result.World.IsDestroyed("enemy-2"));
        }
    }

    [Fact]
    public void Spawn_with_unknown_type_is_rejected_by_validator()
    {
        const string source = """
            game "Broken"
            team Red
            object Ship {
                team: Red
                property Position: Vector2 = (0, 0)
            }
            command Spawn(ship: Ship) {
                spawn "enemy-1": MissingType
            }
            capability "Spawn" = Spawn
            """;

        var exception = Assert.Throws<DslValidationException>(
            () => new DslCompiler().Compile(source));

        Assert.Contains("MissingType", exception.Message);
    }

    private sealed class NoopCommand : ICommand
    {
        public void Execute()
        {
        }
    }

    [Fact]
    public void Three_movement_semantics_in_one_process()
    {
        const string shipSource = """
            game "RunShips"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
            }
            command Movement(ship: Ship, delta: Vector2) {
                ship.Position = ship.Position + delta
            }
            initial "ship-1": Ship
            capability "Movement" = Movement
            """;

        const string tankSource = """
            game "RunTanks"
            team Team1
            object Tank {
                team: Team1
                property Position: Vector2 = (4, 4)
                property Direction: Vector2 = (1, 0)
            }
            command Movement(tank: Tank, cells: Vector2) {
                tank.Position = tank.Position + tank.Direction * cells.x
            }
            initial "tank-1": Tank
            capability "Movement" = Movement
            """;

        const string knightSource = """
            game "RunChess"
            team Team1
            object Knight {
                team: Team1
                property Position: Vector2 = (1, 0)
                property HasMoved: Boolean = false
            }
            command Movement(piece: Knight, target: Vector2) {
                check target.x == piece.Position.x + 2
                check target.y == piece.Position.y + 1
                piece.Position = target
                piece.HasMoved = true
            }
            initial "knight-1": Knight
            capability "Movement" = Movement
            """;

        var compiler = new DslCompiler();
        var adapters = AdapterFactoryBuilder.Create();
        var events = new InMemoryGameEventSink();

        var ships = new GameBuilder("RunShips", adapters, events)
            .WithCompiledGame(compiler.Compile(shipSource))
            .BuildAndStart();
        var tanks = new GameBuilder("RunTanks", adapters, events)
            .WithCompiledGame(compiler.Compile(tankSource))
            .BuildAndStart();
        var chess = new GameBuilder("RunChess", adapters, events)
            .WithCompiledGame(compiler.Compile(knightSource))
            .BuildAndStart();

        var ship = ships.World.Find("ship-1")!;
        var tank = tanks.World.Find("tank-1")!;
        var knight = chess.World.Find("knight-1")!;

        using (GameScopes.Enter(ships.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", ship, new Vector2(2, 1)).Execute();
        }

        using (GameScopes.Enter(tanks.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", tank, new Vector2(2, 0)).Execute();
        }

        using (GameScopes.Enter(chess.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", knight, new Vector2(3, 1)).Execute();
        }

        // Вектор: смещение как есть. Клетки: Direction * cells.x. «Г»: проверка формы хода.
        Assert.Equal(new Vector2(2, 1), ship.Properties["Position"]);
        Assert.Equal(new Vector2(6, 4), tank.Properties["Position"]);
        Assert.Equal(new Vector2(3, 1), knight.Properties["Position"]);
        Assert.Equal(true, knight.Properties["HasMoved"]);

        Assert.Equal(
            3,
            new[] { ships.Scope.Id, tanks.Scope.Id, chess.Scope.Id }
                .Distinct(StringComparer.Ordinal)
                .Count());
    }

    [Fact]
    public void Teleport_capability_moves_object_instantly()
    {
        static GameBuildResult BuildTeleport(string source) =>
            new GameBuilder(
                    "teleport",
                    AdapterFactoryBuilder.Create(),
                    new InMemoryGameEventSink())
                .WithCompiledGame(new DslCompiler().Compile(source))
                .BuildAndStart();

        static string Source(string teleportVector) => $$"""
            game "Teleport"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
                property TeleportVector: Vector2 = {{teleportVector}}
                property Fuel: Number = 50
            }
            command Teleport(ship: Ship) {
                ship.Position = ship.Position + ship.TeleportVector
                ship.Fuel = ship.Fuel - 5
            }
            initial "ship-1": Ship
            capability "Teleport" = Teleport
            """;

        var first = BuildTeleport(Source("(7, 9)"));
        var firstShip = first.World.Find("ship-1")!;
        using (GameScopes.Enter(first.Scope))
        {
            GameIoC.Resolve<ICommand>("Teleport", firstShip).Execute();
        }

        // Скачок выполняется одной командой; вектор задан файлом игры, а не ядром.
        Assert.Equal(new Vector2(7, 9), firstShip.Properties["Position"]);
        Assert.Equal(45d, firstShip.Properties["Fuel"]);

        var second = BuildTeleport(Source("(3, 4)"));
        var secondShip = second.World.Find("ship-1")!;
        using (GameScopes.Enter(second.Scope))
        {
            GameIoC.Resolve<ICommand>("Teleport", secondShip).Execute();
        }

        Assert.Equal(new Vector2(3, 4), secondShip.Properties["Position"]);
    }

    [Fact]
    public void Zone_boundary_is_enforced_by_dsl_check_not_by_command_branch()
    {
        const string source = """
            game "Zone"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
                property ZoneSize: Number = 5
            }
            command Move(ship: Ship, delta: Vector2) {
                check ship.Position.x + delta.x <= ship.ZoneSize
                check ship.Position.y + delta.y <= ship.ZoneSize
                ship.Position = ship.Position + delta
            }
            initial "ship-1": Ship
            capability "Movement" = Move
            """;

        var result = new GameBuilder(
                "zone",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(new DslCompiler().Compile(source))
            .BuildAndStart();

        var ship = result.World.Find("ship-1")!;
        using (GameScopes.Enter(result.Scope))
        {
            GameIoC.Resolve<ICommand>("Movement", ship, new Vector2(5, 0)).Execute();
            Assert.Equal(new Vector2(5, 0), ship.Properties["Position"]);

            var outside = GameIoC.Resolve<ICommand>(
                "Movement",
                ship,
                new Vector2(1, 0));
            Assert.Throws<CommandRejectedException>(() => outside.Execute());
        }

        Assert.Equal(new Vector2(5, 0), ship.Properties["Position"]);
    }

    [Fact]
    public void Unknown_capability_command_is_rejected_by_validator()
    {
        const string source = """
            game "Broken"
            team Red
            object Ship { team: Red property Position: Vector2 = (0, 0) }
            capability "Movement" = MissingCommand
            """;

        var exception = Assert.Throws<DslValidationException>(
            () => new DslCompiler().Compile(source));

        Assert.Contains("MissingCommand", exception.Message);
    }

    /// <summary>
    /// Порядок ключей словаря аргументов не значим: DSL-capability Movement
    /// связывает их по объявленным именам параметров (ship, delta), поэтому
    /// команда из очереди даёт одинаковый результат в любом порядке ключей.
    /// </summary>
    [Fact]
    public void Enqueue_binds_dsl_arguments_by_declared_parameter_order()
    {
        const string source = """
            game "OrderShips"
            team Team1
            object Starship {
                team: Team1
                property Position: Vector2 = (0, 0)
                property Fuel: Number = 100
            }
            command Movement(ship: Starship, delta: Vector2 = (1, 0)) {
                check ship.Fuel > 0
                ship.Position = ship.Position + delta
                ship.Fuel = ship.Fuel - 1
            }
            capability "Movement" = Movement
            """;

        static GameBuildResult BuildOrderGame(string dslSource) =>
            new GameBuilder(
                    "order-ships",
                    AdapterFactoryBuilder.Create(),
                    new InMemoryGameEventSink())
                .WithCompiledGame(new DslCompiler().Compile(dslSource))
                .WithInitialObject("ship-1", "Starship")
                .BuildAndStart();

        var forward = BuildOrderGame(source);
        Assert.True(forward.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["delta"] = new Vector2(2, 1)
            }).Accepted);
        Assert.True(forward.Session.Tick().CommandExecuted);

        var backward = BuildOrderGame(source);
        Assert.True(backward.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["delta"] = new Vector2(2, 1),
                ["objectId"] = "ship-1"
            }).Accepted);
        Assert.True(backward.Session.Tick().CommandExecuted);

        var forwardShip = forward.World.Find("ship-1")!;
        var backwardShip = backward.World.Find("ship-1")!;

        Assert.Equal(new Vector2(2, 1), forwardShip.Properties["Position"]);
        Assert.Equal(forwardShip.Properties["Position"], backwardShip.Properties["Position"]);
        Assert.Equal(forwardShip.Properties["Fuel"], backwardShip.Properties["Fuel"]);
    }

    /// <summary>
    /// Необязательный параметр можно не передавать: delta берёт значение по
    /// умолчанию (1, 0), а amount = 3 остаётся на своём месте и не съезжает в
    /// слот delta.
    /// </summary>
    [Fact]
    public void Missing_optional_dsl_parameter_keeps_later_arguments_in_place()
    {
        const string source = """
            game "Defaults"
            team Team1
            object Ship {
                team: Team1
                property Position: Vector2 = (0, 0)
                property Fuel: Number = 10
            }
            command Move(ship: Ship, delta: Vector2 = (1, 0), amount: Number = 1) {
                ship.Position = ship.Position + delta
                ship.Fuel = ship.Fuel - amount
            }
            capability "Movement" = Move
            """;

        var result = new GameBuilder(
                "defaults",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(new DslCompiler().Compile(source))
            .WithInitialObject("ship-1", "Ship")
            .BuildAndStart();

        var enqueued = result.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?>
            {
                ["objectId"] = "ship-1",
                ["amount"] = 3
            });

        Assert.True(enqueued.Accepted);
        Assert.True(result.Session.Tick().CommandExecuted);

        var ship = result.World.Find("ship-1")!;
        Assert.Equal(new Vector2(1, 0), ship.Properties["Position"]);
        Assert.Equal(7d, ship.Properties["Fuel"]);
    }
}
