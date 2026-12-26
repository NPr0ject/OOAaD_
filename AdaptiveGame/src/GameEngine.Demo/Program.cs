using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Runtime;

var events = new InMemoryGameEventSink();
var adapters = AdapterFactoryBuilder.Create();

var dslFiles = GetDslFiles(args);
if (dslFiles.Count > 0)
{
    var compiler = new DslCompiler();
    var games = new List<GameBuildResult>();

    foreach (var dslFile in dslFiles)
    {
        var compiled = compiler.CompileFile(dslFile);
        var game = new GameBuilder(compiled.Definition.Id, adapters, events)
            .WithCompiledGame(compiled)
            .BuildAndStart();
        games.Add(game);

        Console.WriteLine($"Loaded '{compiled.Definition.Id}' from {dslFile}");
        Console.WriteLine($"Scope: {game.Scope.Id}");
        Console.WriteLine($"Objects: {game.World.Objects.Count}; status={game.World.Status}");

        foreach (var item in game.World.Objects.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            var position = item.Properties.TryGetValue("Position", out var value)
                ? $" position={value}"
                : string.Empty;
            Console.WriteLine($"- {item.Id} ({item.Type}){position}");
        }
    }

    Console.WriteLine($"Loaded games: {games.Count}; unique scopes: {games.Select(g => g.Scope.Id).Distinct().Count()}");
    Console.WriteLine("Events:");
    foreach (var gameEvent in events.Events)
    {
        Console.WriteLine($"- {gameEvent.Type}: {gameEvent.Message}");
    }

    return;
}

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

        if (string.Equals(argument, "--file", StringComparison.OrdinalIgnoreCase))
        {
            if (index + 1 < args.Length)
            {
                files.Add(args[index + 1]);
                index++;
            }
        }
        else if (!argument.StartsWith("--", StringComparison.Ordinal))
        {
            files.Add(argument);
        }

        index++;
    }

    return files;
}
