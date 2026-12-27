using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Demo;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;

// Точка входа: реплика миграции — отдельный сценарий, прочее — демонстрация движка.
return DemoEntry.Runners[args.Contains("--migration-replica")](args);

/// <summary>Демонстрационные сценарии: прогон DSL-матчей и встроенный showcase.</summary>
internal static class DemoEntry
{
    /// <summary>Точка входа: --migration-replica запускает реплику миграции.</summary>
    internal static readonly IReadOnlyDictionary<bool, Func<string[], int>> Runners =
        new Dictionary<bool, Func<string[], int>>
        {
            [true] = args => MigrationReplicaWorker.Run(args),
            [false] = RunDemo,
        };

    /// <summary>Режимы демо: есть DSL-файлы — прогон матчей, иначе — встроенный showcase.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string[], IReadOnlyList<string>, int>> DemoModes =
        new Dictionary<bool, Func<string[], IReadOnlyList<string>, int>>
        {
            [true] = RunDslGames,
            [false] = (_, _) => RunShowcase(),
        };

    private static int RunDemo(string[] args)
    {
        var dslFiles = GetDslFiles(args);
        return DemoModes[dslFiles.Count > 0](args, dslFiles);
    }

    private static int RunDslGames(string[] args, IReadOnlyList<string> dslFiles)
    {
        var compiler = new DslCompiler(ArenaPolicies.Bindings);
        var leagueFile = args.SingleOrDefault(arg => arg.StartsWith("--league=", StringComparison.Ordinal));
        // Лига создаётся только когда передан --league=<файл> (FirstOrDefault по одному элементу).
        var league = new[] { leagueFile }.Where(file => file is not null)
            .Select(file => new MatchLeague(new LeagueRules(File.ReadAllText(file!["--league=".Length..]))))
            .FirstOrDefault();
        var games = new List<(GameBuildResult Game, InMemoryGameEventSink Log)>();

        foreach (var dslFile in dslFiles)
        {
            var log = new InMemoryGameEventSink();
            var matchAdapters = AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly);
            var game = league?.StartMatch(compiler, File.ReadAllText(dslFile), matchAdapters, log) ??
                BuildGame(compiler, dslFile, matchAdapters, log);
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

        // Прогон команд: первая пара (запрос, матч) без найденного объекта или
        // без capability Movement завершает прогон с кодом 1.
        var moves = args.Where(arg => arg.StartsWith("--move=", StringComparison.Ordinal))
            .Select((arg, index) => (Id: arg["--move=".Length..], Key: $"move-{index + 1}"))
            .SelectMany(_ => games, (request, entry) => (Request: request, Game: entry.Game));
        foreach (var (request, game) in moves.TakeWhile(pair => IsMovable(pair.Game, pair.Request)))
        {
            MoveCommand(game, request.Id, request.Key);
        }

        var rejected = moves.FirstOrDefault(pair => !IsMovable(pair.Game, pair.Request));
        return Finals[rejected.Game is not null](games, rejected.Game!, rejected.Request.Id);
    }

    private static bool IsMovable(GameBuildResult game, (string Id, string Key) request) =>
        game.World.Find(request.Id) is not null &&
        game.Definition.Capabilities.Any(capability => capability.Key == "Movement");

    private static void MoveCommand(GameBuildResult game, string objectId, string key)
    {
        var item = game.World.Find(objectId)!;
        var accepted = game.Session.Enqueue("Movement",
            new Dictionary<string, object?> { ["objectId"] = item.Id }, key);
        Require.That(accepted.Accepted, () => new InvalidOperationException(accepted.Reason));

        var tick = game.Session.Tick();
        item.Properties.TryGetValue("Position", out var position);
        var fuelText = FormatOptionalProperty(item, "Fuel", ", fuel=");
        Console.WriteLine($"{game.Definition.Id} {key} {item.Id}: " +
            $"tick={game.World.Tick}, position={position}{fuelText}, " +
            $"result={tick.Error?.Message ?? DemoTables.TickResults[tick.CommandExecuted]}");
    }

    /// <summary>Завершение прогона: отклонённая команда — ошибка в stderr и код 1 без печати
    /// событий; успешный прогон — печать событий по каждому матчу.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<List<(GameBuildResult Game, InMemoryGameEventSink Log)>,
        GameBuildResult, string, int>> Finals =
        new Dictionary<bool, Func<List<(GameBuildResult Game, InMemoryGameEventSink Log)>,
            GameBuildResult, string, int>>
        {
            [true] = (games, game, id) =>
            {
                Console.Error.WriteLine($"{game.Definition.Id}: expected object '{id}' and Movement capability.");
                Environment.ExitCode = 1;
                return 0;
            },
            [false] = (games, _, _) => PrintEvents(games),
        };

    private static int PrintEvents(List<(GameBuildResult Game, InMemoryGameEventSink Log)> games)
    {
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

    private static int RunShowcase()
    {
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

        return 0;
    }

    private static string FormatOptionalProperty(IGameItem item, string property, string prefix)
    {
        var found = item.Properties.TryGetValue(property, out var value);
        return OptionalTexts[found](prefix, value);
    }

    /// <summary>Необязательное свойство: есть — «префикс + значение», нет — пустая строка.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, object?, string>> OptionalTexts =
        new Dictionary<bool, Func<string, object?, string>>
        {
            [true] = (prefix, value) => $"{prefix}{value}",
            [false] = (_, _) => string.Empty,
        };

    private static GameBuildResult BuildGame(
        DslCompiler compiler, string dslFile, IAdapterFactory matchAdapters, InMemoryGameEventSink log)
    {
        var compiled = compiler.CompileFile(dslFile);
        return new GameBuilder(compiled.Definition.Id, matchAdapters, log)
            .WithCompiledGame(compiled)
            .BuildAndStart();
    }

    private static IReadOnlyList<string> GetDslFiles(string[] args)
    {
        var files = new List<string>();
        var index = DemoTables.RunOffsets[args.Length > 0 &&
                    string.Equals(args[0], "run", StringComparison.OrdinalIgnoreCase)];

        while (index < args.Length)
        {
            var argument = args[index];
            index = ArgumentReaders[string.Equals(argument, "--file", StringComparison.OrdinalIgnoreCase) &&
                                    index + 1 < args.Length](argument, args, index, files);
        }

        return files;
    }

    /// <summary>Разбор аргумента: --file с путём добавляет путь и пропускает флаг,
    /// прочее — голый аргумент.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, string[], int, List<string>, int>> ArgumentReaders =
        new Dictionary<bool, Func<string, string[], int, List<string>, int>>
        {
            [true] = (_, args, index, files) =>
            {
                files.Add(args[index + 1]);
                return index + 2;
            },
            [false] = ReadBareArgument,
        };

    private static int ReadBareArgument(string argument, string[] flags, int index, List<string> files)
    {
        _ = BareArguments[argument.StartsWith("--", StringComparison.Ordinal)](argument, files);
        return index + 1;
    }

    /// <summary>Голый аргумент: флаг (начинается с --) игнорируется, прочее — путь к DSL.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, List<string>, int>> BareArguments =
        new Dictionary<bool, Func<string, List<string>, int>>
        {
            [true] = (_, _) => 0,
            [false] = (argument, files) =>
            {
                files.Add(argument);
                return 0;
            },
        };
}

/// <summary>Итог тика без ошибки — по факту исполнения команды.</summary>
internal static class DemoTables
{
    internal static readonly IReadOnlyDictionary<bool, string> TickResults = new Dictionary<bool, string>
    {
        [true] = "ok",
        [false] = "not executed",
    };

    /// <summary>Смещение аргументов: подкоманда run пропускается.</summary>
    internal static readonly IReadOnlyDictionary<bool, int> RunOffsets = new Dictionary<bool, int>
    {
        [false] = 0,
        [true] = 1,
    };
}
