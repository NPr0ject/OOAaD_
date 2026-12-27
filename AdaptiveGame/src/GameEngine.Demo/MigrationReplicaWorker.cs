using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Serialization;

namespace GameEngine.Demo;

/// <summary>
/// Реплика горячей миграции в отдельном процессе. Читает JSON-строки из stdin
/// и отвечает JSON-строками в stdout, поэтому состояние переносится через
/// сериализацию, а не по памяти: приёмочный сценарий «горячая миграция»
/// проверяет переключение владельца матча между двумя серверными процессами.
///
/// Протокол запросов (по одной строке):
///   {"kind":"snapshot","payload":"<GameSnapshot JSON>"} — полный снимок;
///   {"kind":"delta","payload":"<GameSnapshotDelta JSON>"} — дельта;
///   {"kind":"handover","payload":"<GameSnapshot JSON>"} — финальный снимок:
///     реплика становится владельцем, разгоняет очередь и печатает итог.
/// Ответы: {"kind":..., "status":"ok|duplicate|gap|done", "sequence":N,
/// "done":D, "tick":T}.
/// </summary>
public static class MigrationReplicaWorker
{
    public static int Run(IReadOnlyList<string> args)
    {
        var gameId = args
            .Where(arg => arg.StartsWith("--game=", StringComparison.Ordinal))
            .Select(arg => arg["--game=".Length..])
            .FirstOrDefault();
        return ReplicaRunners[IsGameId(gameId)](gameId ?? string.Empty);
    }

    private static bool IsGameId(string? gameId) => !string.IsNullOrWhiteSpace(gameId);

    private static int RunReplica(string gameId)
    {
        var game = BuildReplicaGame(gameId);
        var replica = new HotMigrationReplica(game.Session);

        // Пустые строки протокола пропускаются (Where — без if-сторожа в теле).
        foreach (var line in ReadLines().Where(line => line.Length > 0))
        {
            using var request = JsonDocument.Parse(line);
            var root = request.RootElement;
            var kind = root.GetProperty("kind").GetString();
            var payload = PayloadReaders[root.TryGetProperty("payload", out var raw)](raw);
            var response = ProtocolRequests[payload is null](replica, game, kind, payload);
            Console.WriteLine(JsonSerializer.Serialize(response));
        }

        return 0;
    }

    /// <summary>Запуск реплики только при валидном --game=<id>, иначе usage и код 2.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, int>> ReplicaRunners =
        new Dictionary<bool, Func<string, int>>
        {
            [true] = RunReplica,
            [false] = _ =>
            {
                Console.Error.WriteLine("Usage: GameEngine.Demo --migration-replica --game=<id>");
                return 2;
            },
        };

    private static IEnumerable<string> ReadLines()
    {
        while (Console.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>Чтение payload: отсутствие свойства — null.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<JsonElement, string?>> PayloadReaders =
        new Dictionary<bool, Func<JsonElement, string?>>
        {
            [true] = value => value.GetString(),
            [false] = _ => null,
        };

    /// <summary>Обработчики запросов по kind: snapshot / delta / handover; неизвестный kind — ошибка.</summary>
    private static readonly IReadOnlyDictionary<string, Func<HotMigrationReplica, GameBuildResult, string?, string,
        IReadOnlyDictionary<string, object?>>> ProtocolHandlers =
        new Dictionary<string, Func<HotMigrationReplica, GameBuildResult, string?, string,
            IReadOnlyDictionary<string, object?>>>
        {
            ["snapshot"] = (replica, _, _, payload) => ApplySnapshot(replica, payload),
            ["delta"] = (replica, _, _, payload) => ApplyDelta(replica, payload),
            ["handover"] = (replica, game, _, payload) => Handover(replica, game, payload),
        };

    private static IReadOnlyDictionary<string, object?> UnknownRequest(
        HotMigrationReplica _, GameBuildResult __, string? kind, string ___) => Error(kind!);

    /// <summary>Ответ протокола: отсутствие payload — ошибка для любого kind,
    /// включая неизвестный.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<HotMigrationReplica, GameBuildResult, string?, string?,
        IReadOnlyDictionary<string, object?>>> ProtocolRequests =
        new Dictionary<bool, Func<HotMigrationReplica, GameBuildResult, string?, string?,
            IReadOnlyDictionary<string, object?>>>
        {
            [true] = (_, _, kind, _) => Error(kind!),
            [false] = (replica, game, kind, payload) =>
                ProtocolHandlers.GetValueOrDefault(kind ?? string.Empty, UnknownRequest)(replica, game, kind, payload!),
        };

    /// <summary>Игра-реплика: та же структура определения, что у ведущего
    /// матча приёмочного сценария (team Red, тип Unit, capability Act),
    /// поэтому snapshot проходит проверку совместимости по хэшу.</summary>
    private static GameBuildResult BuildReplicaGame(string gameId)
    {
        var events = new InMemoryGameEventSink();
        var game = new GameBuilder(gameId, AdapterFactoryBuilder.Create(), events)
            .WithTeam("Red")
            .WithObjectType("Unit", type => type
                .Capability("Act", (context, item, _) => new DelegateCommand(() =>
                {
                    // Не-изменяемый объект просто не получает инкремент (?. без ветвления).
                    var mutable = item as IMutableGameItem;
                    mutable?.SetProperty("Done", Convert.ToInt32(mutable.GetProperty("Done")) + 1);
                })))
            .WithInitialObject("a", "Unit", new Dictionary<string, object?> { ["Done"] = 0 })
            .Build();
        game.Session.Start();
        return game;
    }

    private static IReadOnlyDictionary<string, object?> ApplySnapshot(
        HotMigrationReplica replica, string payload)
    {
        try
        {
            replica.ApplySnapshot(GameSnapshotSerializer.FromJson(payload));
            return new Dictionary<string, object?>
            {
                ["kind"] = "snapshot",
                ["status"] = "ok",
                ["sequence"] = replica.LastSequence
            };
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure.Message);
            return Error("snapshot");
        }
    }

    private static IReadOnlyDictionary<string, object?> ApplyDelta(
        HotMigrationReplica replica, string payload)
    {
        var delta = JsonSerializer.Deserialize<GameSnapshotDelta>(payload, SnapshotJson.Options);
        return DeltaOutcomes[delta is not null](replica, delta!);
    }

    private static IReadOnlyDictionary<string, object?> ApplyDeltaCore(
        HotMigrationReplica replica, GameSnapshotDelta delta)
    {
        try
        {
            var status = replica.ApplyDelta(delta);
            return new Dictionary<string, object?>
            {
                ["kind"] = "delta",
                ["status"] = DeltaStatuses[status == DeltaApplyStatus.Applied],
                ["sequence"] = replica.LastSequence
            };
        }
        catch (HotMigrationGapException)
        {
            return new Dictionary<string, object?>
            {
                ["kind"] = "delta",
                ["status"] = "gap",
                ["sequence"] = replica.LastSequence
            };
        }
    }

    /// <summary>Переключение владельца: реплика принимает финальный снимок
    /// (в нём очередь неразобранных команд и история idempotency-ключей),
    /// разгоняет очередь и печатает суммарное состояние.</summary>
    private static IReadOnlyDictionary<string, object?> Handover(
        HotMigrationReplica replica, GameBuildResult game, string payload)
    {
        try
        {
            replica.ApplySnapshot(GameSnapshotSerializer.FromJson(payload));
            var session = game.Session;
            while (session.Queue.Count > 0)
            {
                session.Tick();
            }

            var done = (game.World.Find("a") as IMutableGameItem)?.GetProperty("Done") as int? ?? 0;
            return new Dictionary<string, object?>
            {
                ["kind"] = "handover",
                ["status"] = "done",
                ["sequence"] = replica.LastSequence,
                ["done"] = done,
                ["tick"] = game.World.Tick
            };
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure.Message);
            return Error("handover");
        }
    }

    private static IReadOnlyDictionary<string, object?> Error(string kind) =>
        new Dictionary<string, object?> { ["kind"] = kind, ["status"] = "error" };

    /// <summary>Ответ на дельту без отсутствия payload: null-дельта — ошибка протокола.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<HotMigrationReplica, GameSnapshotDelta,
        IReadOnlyDictionary<string, object?>>> DeltaOutcomes =
        new Dictionary<bool, Func<HotMigrationReplica, GameSnapshotDelta, IReadOnlyDictionary<string, object?>>>
        {
            [false] = (_, _) => Error("delta"),
            [true] = ApplyDeltaCore,
        };

    /// <summary>Статус применения дельты в тексте ответа.</summary>
    private static readonly IReadOnlyDictionary<bool, string> DeltaStatuses = new Dictionary<bool, string>
    {
        [true] = "applied",
        [false] = "duplicate",
    };
}
