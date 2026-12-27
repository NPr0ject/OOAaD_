using System.Diagnostics;
using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Demo;
using GameEngine.Runtime;
using GameEngine.Serialization;

namespace GameEngine.Tests;

/// <summary>
/// Горячая миграция между двумя серверными процессами: ведущий процесс
/// стримит снимок и дельты реплике в дочернем процессе, затем выполняется
/// переключение владельца. Проверяются: успех, повтор сообщений, разрыв потока
/// дельт до переключения и инвариант «принятая команда не выполняется дважды
/// и не пропадает». Состояние переносится сериализацией, а не по памяти.
/// </summary>
public sealed class HotMigrationProcessTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static GameBuilder Primary(string gameId, InMemoryGameEventSink events) =>
        new GameBuilder(gameId, AdapterFactoryBuilder.Create(), events)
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
            .WithInitialObject("a", "Unit", new Dictionary<string, object?> { ["Done"] = 0 });

    /// <summary>Строка протокола реплики: {"kind":...,"status":...,"sequence":...}.</summary>
    private static IReadOnlyDictionary<string, object?> Send(
        Process replica, string kind, string? payload)
    {
        var request = new Dictionary<string, object?> { ["kind"] = kind };
        if (payload is not null)
        {
            request["payload"] = payload;
        }

        replica.StandardInput.WriteLine(JsonSerializer.Serialize(request));
        replica.StandardInput.Flush();

        var response = replica.StandardOutput.ReadLine();
        Assert.False(response is null, "реплика закрыла поток вывода");
        using var document = JsonDocument.Parse(response);
        var root = document.RootElement;
        return new Dictionary<string, object?>
        {
            ["kind"] = root.GetProperty("kind").GetString(),
            ["status"] = root.GetProperty("status").GetString(),
            ["sequence"] = root.TryGetProperty("sequence", out var sequence) ? sequence.GetInt64() : -1L,
            ["done"] = root.TryGetProperty("done", out var done) ? done.GetInt32() : -1,
            ["tick"] = root.TryGetProperty("tick", out var tick) ? tick.GetInt32() : -1
        };
    }

    private static string SnapshotPayload(GameSnapshot snapshot) =>
        GameSnapshotSerializer.ToJson(snapshot);

    private static string DeltaPayload(GameSnapshotDelta delta) =>
        JsonSerializer.Serialize(delta, SnapshotJson.Options);

    [Fact]
    public async Task Owner_switch_between_processes_is_exactly_once_and_gap_recoverable()
    {
        const string gameId = "hot-migration-process";
        var replicaStart = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"\"{typeof(MigrationReplicaWorker).Assembly.Location}\" --migration-replica --game={gameId}",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };

        using var replica = Process.Start(replicaStart)
            ?? throw new InvalidOperationException("Не удалось запустить процесс-реплику.");
        try
        {
            var events = new InMemoryGameEventSink();
            var source = Primary(gameId, events).Build();
            source.Session.Start();

            // 1. Полный снимок: база реплики sequence=0.
            var baseSnapshot = GameSnapshotFactory.Capture(source.Session);
            var baseResponse = Send(replica, "snapshot", SnapshotPayload(baseSnapshot));
            Assert.Equal("ok", baseResponse["status"]);
            Assert.Equal(0L, baseResponse["sequence"]);

            GameSnapshot previous = baseSnapshot;
            long appliedSequences = 0;

            void ExecuteAndStream(string key)
            {
                source.Session.Enqueue("Act", new Dictionary<string, object?> { ["objectId"] = "a" }, key);
                Assert.True(source.Session.Tick().CommandExecuted);
                var current = GameSnapshotFactory.Capture(source.Session);
                var response = Send(replica, "delta", DeltaPayload(GameSnapshotDeltaFactory.Create(previous, current)));
                Assert.Equal("applied", response["status"]);
                previous = current;
                appliedSequences = current.Sequence;
            }

            ExecuteAndStream("k1");

            // 2. Повтор сообщений: та же дельта и снимок текущего состояния
            //    обрабатываются репликой без изменений состояния.
            var duplicate = Send(replica, "delta", DeltaPayload(GameSnapshotDeltaFactory.Create(baseSnapshot, previous)));
            Assert.Equal("duplicate", duplicate["status"]);
            var sameSnapshot = Send(replica, "snapshot", SnapshotPayload(previous));
            Assert.Equal("ok", sameSnapshot["status"]);
            Assert.Equal(previous.Sequence, sameSnapshot["sequence"]);

            // 3. Разрыв потока дельт до переключения: реплика требует снимок,
            //    после его отправки синхронизация восстанавливается.
            source.Session.Enqueue("Act", new Dictionary<string, object?> { ["objectId"] = "a" }, "k2");
            Assert.True(source.Session.Tick().CommandExecuted);
            var heldSnapshot = GameSnapshotFactory.Capture(source.Session);
            var heldDelta = GameSnapshotDeltaFactory.Create(previous, heldSnapshot);

            source.Session.Enqueue("Act", new Dictionary<string, object?> { ["objectId"] = "a" }, "k3");
            Assert.True(source.Session.Tick().CommandExecuted);
            var latestSnapshot = GameSnapshotFactory.Capture(source.Session);

            var gap = Send(replica, "delta", DeltaPayload(GameSnapshotDeltaFactory.Create(heldSnapshot, latestSnapshot)));
            Assert.Equal("gap", gap["status"]);
            Assert.Equal(previous.Sequence, gap["sequence"]);

            var recovery = Send(replica, "snapshot", SnapshotPayload(latestSnapshot));
            Assert.Equal("ok", recovery["status"]);
            Assert.Equal(latestSnapshot.Sequence, recovery["sequence"]);
            previous = latestSnapshot;
            appliedSequences = latestSnapshot.Sequence;

            // 4. Переключение владельца: одна команда остаётся в очереди
            //    неразобранной и должна исполниться ровно один раз у нового
            //    владельца; ведущий больше не принимает команды.
            source.Session.Enqueue("Act", new Dictionary<string, object?> { ["objectId"] = "a" }, "k4");
            var finalSnapshot = GameSnapshotFactory.Capture(source.Session);
            source.Session.Stop();
            Assert.Equal(
                EnqueueStatus.RejectedNotRunning,
                source.Session.Enqueue("Act", new Dictionary<string, object?> { ["objectId"] = "a" }, "k5").Status);

            var handover = Send(replica, "handover", SnapshotPayload(finalSnapshot));
            Assert.Equal("done", handover["status"]);
            Assert.Equal(finalSnapshot.Sequence, handover["sequence"]);

            // Ни одна принятая команда не потеряна и не исполнена дважды:
            // k1..k3 исполнил ведущий (Done=3 в снимке), k4 — реплика, всего 4.
            Assert.Equal(4, handover["done"]);
            Assert.Equal(4, handover["tick"]);
            Assert.Equal(3, Assert.IsType<int>(latestSnapshot.Objects.Single().Properties["Done"]));

            replica.StandardInput.Close();
            await replica.WaitForExitAsync(new CancellationTokenSource(Timeout).Token);
            Assert.Equal(0, replica.ExitCode);
        }
        finally
        {
            if (!replica.HasExited)
            {
                replica.Kill(entireProcessTree: true);
            }

            var stderr = replica.StandardError.ReadToEnd();
            Assert.True(string.IsNullOrEmpty(stderr), $"реплика сообщила об ошибке: {stderr}");
        }
    }
}
