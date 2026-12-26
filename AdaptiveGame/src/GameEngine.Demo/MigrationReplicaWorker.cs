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
        if (string.IsNullOrWhiteSpace(gameId))
        {
            Console.Error.WriteLine("Usage: GameEngine.Demo --migration-replica --game=<id>");
            return 2;
        }

        var game = BuildReplicaGame(gameId);
        var replica = new HotMigrationReplica(game.Session);

        string? line;
        while ((line = Console.ReadLine()) is not null)
        {
            if (line.Length == 0)
            {
                continue;
            }

            using var request = JsonDocument.Parse(line);
            var root = request.RootElement;
            var kind = root.GetProperty("kind").GetString();
            var payload = root.TryGetProperty("payload", out var raw) ? raw.GetString() : null;
            var response = kind switch
            {
                "snapshot" => ApplySnapshot(replica, payload),
                "delta" => ApplyDelta(replica, payload),
                "handover" => Handover(replica, game, payload),
                _ => new Dictionary<string, object?> { ["kind"] = kind, ["status"] = "error" }
            };
            Console.WriteLine(JsonSerializer.Serialize(response));
        }

        return 0;
    }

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
                    if (item is IMutableGameItem mutable)
                    {
                        var done = Convert.ToInt32(mutable.GetProperty("Done"));
                        mutable.SetProperty("Done", done + 1);
                    }
                })))
            .WithInitialObject("a", "Unit", new Dictionary<string, object?> { ["Done"] = 0 })
            .Build();
        game.Session.Start();
        return game;
    }

    private static IReadOnlyDictionary<string, object?> ApplySnapshot(
        HotMigrationReplica replica, string? payload)
    {
        if (payload is null)
        {
            return Error("snapshot");
        }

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
        HotMigrationReplica replica, string? payload)
    {
        if (payload is null)
        {
            return Error("delta");
        }

        var delta = JsonSerializer.Deserialize<GameSnapshotDelta>(payload, SnapshotJson.Options);
        if (delta is null)
        {
            return Error("delta");
        }

        try
        {
            var status = replica.ApplyDelta(delta);
            return new Dictionary<string, object?>
            {
                ["kind"] = "delta",
                ["status"] = status == DeltaApplyStatus.Applied ? "applied" : "duplicate",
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
        HotMigrationReplica replica, GameBuildResult game, string? payload)
    {
        if (payload is null)
        {
            return Error("handover");
        }

        try
        {
            replica.ApplySnapshot(GameSnapshotSerializer.FromJson(payload));
            var session = game.Session;
            while (session.Queue.Count > 0)
            {
                session.Tick();
            }

            var done = game.World.Find("a") is IMutableGameItem item
                ? item.GetProperty("Done") as int? ?? 0
                : 0;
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
}
