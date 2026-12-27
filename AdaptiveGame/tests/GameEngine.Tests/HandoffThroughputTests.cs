using System.Collections.Concurrent;
using System.Diagnostics;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Server;
using Xunit;
using Xunit.Abstractions;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Сделать эксперимент с проверкой пропускной способности, при
/// переносе игры на другой поток»: сервер на двух воркерах, тестовый поток
/// непрерывно ставит в очередь дешёвую команду, воркер её исполняет. Замер
/// исполненных команд до и после Handoff игры другому воркеру.
/// </summary>
public sealed class HandoffThroughputTests
{
    private static readonly IReadOnlyDictionary<string, object?> ActArguments =
        new Dictionary<string, object?> { ["objectId"] = "a" };

    private static readonly TimeSpan PhaseWindow = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private const double MinCommandsPerSecond = 100;

    private readonly ITestOutputHelper _output;

    public HandoffThroughputTests(ITestOutputHelper output) => _output = output;

    /// <summary>Дешёвая команда: счётчик исполнений и имя потока-исполнителя.</summary>
    private static GameBuildResult BuildGame(
        string id,
        InMemoryGameEventSink events,
        ConcurrentDictionary<string, byte> executorThreads) =>
        new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
            .WithTeam("red")
            .WithObjectType("Unit", type => type
                .Capability("Act", (_, item, _) => new DelegateCommand(() =>
                {
                    executorThreads.TryAdd(Thread.CurrentThread.Name ?? "?", 0);
                    if (item is IMutableGameItem writer)
                    {
                        var done = writer.GetProperty("Done") as int? ?? 0;
                        writer.SetProperty("Done", done + 1);
                    }
                })))
            .WithInitialObject("a", "Unit", new Dictionary<string, object?> { ["Done"] = 0 })
            .BuildAndStart();

    /// <summary>Замер: исполненные команды за окно, приведённые к командам/сек.</summary>
    private static double ExecutedPerSecond(GameBuildResult game, TimeSpan window)
    {
        var before = game.Session.Metrics.CommandsExecuted;
        var stopwatch = Stopwatch.StartNew();
        Thread.Sleep(window);
        stopwatch.Stop();
        var executed = game.Session.Metrics.CommandsExecuted - before;
        return executed / stopwatch.Elapsed.TotalSeconds;
    }

    [Fact]
    public async Task Throughput_survives_handoff_to_another_worker()
    {
        var executorThreads = new ConcurrentDictionary<string, byte>();
        const string id = "throughput-handoff";
        var events = new InMemoryGameEventSink();
        var game = BuildGame(id, events, executorThreads);
        var server = new GameServer(new HashGameRouter(2));
        server.UseRestartFactory((_, rebuilt, _) => rebuilt);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            server.Start();
            server.Attach(game);

            using var stop = new CancellationTokenSource();
            // Непрерывный поток команд из тестового потока: воркер никогда не
            // остаётся без работы, замер отражает пропускную способность тика.
            var pump = Task.Run(() =>
            {
                var index = 0;
                while (!stop.IsCancellationRequested)
                {
                    if (!game.Session.Enqueue("Act", ActArguments, $"tp-{index}").Accepted)
                    {
                        // Очередь переполнена или игра не Running: короткая пауза
                        // перед повторной попыткой, воркер успевает разгрузить.
                        Thread.SpinWait(32);
                    }

                    index++;
                }
            }, stop.Token);

            // Фаза 1: игра работает на исходном воркере.
            Assert.True(
                SpinWait.SpinUntil(() => game.World.Tick >= 1, Timeout),
                "воркер не исполнил ни одной команды до замера");
            var first = ExecutedPerSecond(game, PhaseWindow);

            // Handoff: игра переезжает на другой воркер.
            var initial = server.PlacementOf(id);
            var target = initial == 1 ? 0 : 1;
            Assert.Equal(HandoffStatus.Moved, server.Handoff(id, target));
            Assert.True(
                SpinWait.SpinUntil(() => server.PlacementOf(id) == target, Timeout),
                $"PlacementOf не стал {target} после Handoff");

            // Фаза 2: тот же замер уже на новом воркере.
            var second = ExecutedPerSecond(game, PhaseWindow);
            stop.Cancel();
            Assert.Same(pump, await Task.WhenAny(pump, Task.Delay(Timeout)));

            _output.WriteLine(
                $"phase1 (worker {initial}): {first:F0} cmd/s, " +
                $"phase2 (worker {target}): {second:F0} cmd/s, " +
                $"executed={game.Session.Metrics.CommandsExecuted}, " +
                $"total={stopwatch.ElapsedMilliseconds} ms");

            Assert.True(
                first > MinCommandsPerSecond,
                $"фаза 1 до Handoff: {first:F0} cmd/s — ниже порога {MinCommandsPerSecond}");
            Assert.True(
                second > MinCommandsPerSecond,
                $"фаза 2 после Handoff: {second:F0} cmd/s — ниже порога {MinCommandsPerSecond}");
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                $"тест занял {stopwatch.ElapsedMilliseconds} мс — больше 5 с");

            // После переноса команды исполняет новый владелец игры; строгих
            // соотношений между фазами нет — порог только «щедрый минимум».
            Assert.Contains($"game-worker-{target}", executorThreads.Keys);
            Assert.All(executorThreads.Keys, thread => Assert.StartsWith("game-worker-", thread));
        }
        finally
        {
            server.StopNow();
        }
    }
}
