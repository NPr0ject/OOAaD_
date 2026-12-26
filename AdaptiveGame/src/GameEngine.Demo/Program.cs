using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Demo;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;

if (args.Contains("--migration-replica"))
{
    return MigrationReplicaWorker.Run(args);
}

var dslFiles = GetDslFiles(args);
if (dslFiles.Count > 0)
{
    var compiler = new DslCompiler(ArenaPolicies.Bindings);
    var leagueFile = args.SingleOrDefault(arg => arg.StartsWith("--league=", StringComparison.Ordinal));
    var league = leagueFile is null ? null :
        new MatchLeague(new LeagueRules(File.ReadAllText(leagueFile["--league=".Length..])));
    var games = new List<(GameBuildResult Game, InMemoryGameEventSink Log)>();

    foreach (var dslFile in dslFiles)
    {
        var log = new InMemoryGameEventSink();
        var matchAdapters = AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly);
        GameBuildResult game;
        if (league is null)
        {
            var compiled = compiler.CompileFile(dslFile);
            game = new GameBuilder(compiled.Definition.Id, matchAdapters, log)
                .WithCompiledGame(compiled)
                .BuildAndStart();
        }
        else
        {
            game = league.StartMatch(compiler, File.ReadAllText(dslFile), matchAdapters, log);
        }
        games.Add((game, log));

        Console.WriteLine($"Loaded '{game.Definition.Id}' from {dslFile}");
        Console.WriteLine($"Scope: {game.Scope.Id}");
        Console.WriteLine($"Objects: {game.World.Objects.Count}; status={game.World.Status}");

        foreach (var item in game.World.Objects.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            var position = FormatOptionalProperty(item, "Position", " position=");
            Console.WriteLine($"- {item.Id} ({item.Type}){position}");
        }
    }

    Console.WriteLine($"Loaded games: {games.Count}; unique scopes: {games.Select(g => g.Game.Scope.Id).Distinct().Count()}");
    foreach (var request in args.Where(arg => arg.StartsWith("--move=", StringComparison.Ordinal))
                 .Select((arg, index) => (Id: arg["--move=".Length..], Key: $"move-{index + 1}")))
    {
        foreach (var (game, _) in games)
        {
            var item = game.World.Find(request.Id);
            if (item is null || !game.Definition.Capabilities.Any(c => c.Key == "Movement"))
            {
                Console.Error.WriteLine($"{game.Definition.Id}: expected object '{request.Id}' and Movement capability.");
                Environment.ExitCode = 1;
                return 0;
            }

            var accepted = game.Session.Enqueue("Movement",
                new Dictionary<string, object?> { ["objectId"] = item.Id }, request.Key);
            if (!accepted.Accepted)
            {
                throw new InvalidOperationException(accepted.Reason);
            }

            var tick = game.Session.Tick();
            item.Properties.TryGetValue("Position", out var position);
            var fuelText = FormatOptionalProperty(item, "Fuel", ", fuel=");
            Console.WriteLine($"{game.Definition.Id} {request.Key} {item.Id}: " +
                $"tick={game.World.Tick}, position={position}{fuelText}, " +
                $"result={tick.Error?.Message ?? (tick.CommandExecuted ? "ok" : "not executed")}");
        }
    }
    foreach (var (game, log) in games)
    {
        Console.WriteLine($"Events: {game.Definition.Id} ({game.Scope.Id})");
        foreach (var gameEvent in log.Events)
        {
            Console.WriteLine($"- {gameEvent.Type}: {gameEvent.Message}");
        }
    }

    return 0;
}

var adapters = AdapterFactoryBuilder.Create();
var events = new InMemoryGameEventSink();
var shipGame = new GameBuilder("starships", adapters, events)
    .WithTeam("red")
    .WithTeam("blue")
    .WithObjectType("ship", type => type
        .Property("Position", Vector2.Zero)
        .Property("Velocity", new Vector2(2, 0))
        .Property("Fuel", 10)
        .Property("MaxFuel", 10)
        .Property("Ammo", 2)
        .Property("MaxAmmo", 2)
        .Capability("Movement", (context, item, _) =>
            new MoveCommand(context.Adapters, item, context.Events)))
    .WithCapability("IntentMove", (context, item, _) =>
        new IntentMoveForwardCommand(item, context.Events, context))
    .WithInitialObject(
        "ship-1",
        "ship",
        new Dictionary<string, object?> { ["Team"] = "red" })
    .BuildAndStart();

var tankGame = new GameBuilder("tanks", adapters, events)
    .WithTeam("red")
    .WithTeam("blue")
    .WithObjectType("tank", type => type
        .Property("Position", new Vector2(5, 5))
        .Property("Velocity", new Vector2(0, 1))
        .Property("Fuel", 10)
        .Property("MaxFuel", 10)
        .Capability("Movement", (context, item, _) =>
            new MoveCommand(context.Adapters, item, context.Events)))
    .WithInitialObject(
        "tank-1",
        "tank",
        new Dictionary<string, object?> { ["Team"] = "blue" })
    .BuildAndStart();

var ship = shipGame.World.Find("ship-1")!;
var tank = tankGame.World.Find("tank-1")!;

Console.WriteLine($"Ship initialization macro: {shipGame.InitializationCommand.GetType().Name}");
Console.WriteLine($"Ship start: {ship.Properties["Position"]}");
Console.WriteLine($"Tank start: {tank.Properties["Position"]}");

using (GameScopes.Enter(shipGame.Scope))
{
    var command = GameIoC.Resolve<ICommand>("Movement", ship);
    command.Execute();
}

using (GameScopes.Enter(tankGame.Scope))
{
    var command = GameIoC.Resolve<ICommand>("Movement", tank);
    command.Execute();
}

Console.WriteLine($"Ship after Movement: {ship.Properties["Position"]}, fuel={ship.Properties["Fuel"]}");
Console.WriteLine($"Tank after Movement: {tank.Properties["Position"]}, fuel={tank.Properties["Fuel"]}");

var enqueue = shipGame.Session.Enqueue(
    "IntentMove",
    new Dictionary<string, object?> { ["objectId"] = ship });

shipGame.Session.Tick();

Console.WriteLine($"IntentMove accepted: {enqueue.Accepted}; ship tick={shipGame.World.Tick}");
Console.WriteLine($"Ship after IntentMove: {ship.Properties["Position"]}");
Console.WriteLine();
Console.WriteLine("Events:");
foreach (var gameEvent in events.Events)
{
    Console.WriteLine($"- {gameEvent.Type}: {gameEvent.Message}");
}

static string FormatOptionalProperty(IGameItem item, string property, string prefix) =>
    item.Properties.TryGetValue(property, out var value) ? $"{prefix}{value}" : string.Empty;

static IReadOnlyList<string> GetDslFiles(string[] args)
{
    var files = new List<string>();
    var index = args.Length > 0 &&
                string.Equals(args[0], "run", StringComparison.OrdinalIgnoreCase)
        ? 1
        : 0;

    while (index < args.Length)
    {
        var argument = args[index];

        if (index + 1 < args.Length &&
            string.Equals(argument, "--file", StringComparison.OrdinalIgnoreCase))
        {
            index++;
            files.Add(args[index]);
        }
        else if (!argument.StartsWith("--", StringComparison.Ordinal))
        {
            files.Add(argument);
        }

        index++;
    }

    return files;
}

return 0;
