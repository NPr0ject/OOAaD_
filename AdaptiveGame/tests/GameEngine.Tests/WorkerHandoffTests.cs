using System.Collections.Concurrent;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Server;

namespace GameEngine.Tests;

/// <summary>
/// Передача матча между воркерами внутри работающего сервера: порядок очереди
/// сохраняется, каждая принятая команда выполняется ровно один раз, у матча в
/// любой момент один исполнитель.
/// </summary>
public sealed class WorkerHandoffTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Матч-калькулятор: capability "Act" пишет маркер исполнения и
    /// счётчик Done на объект, запоминая имя потока-исполнителя.</summary>
    private static GameBuilder Build(string id, IGameEventSink events,
        ConcurrentQueue<string> threads, ConcurrentQueue<int> doneAfterTick) =>
        new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
            .WithTeam("Red")
            .WithObjectType("Unit", type => type
                .Capability("Act", (context, item, _) => new DelegateCommand(() =>
                {
                    threads.Enqueue(Thread.CurrentThread.Name ?? "?");
                    var done = item is IMutableGameItem mutable ? mutable.GetProperty("Done") as int? ?? 0 : 0;
                    if (item is IMutableGameItem writer)
                    {
                        writer.SetProperty("Done", done + 1);
                    }

                    doneAfterTick.Enqueue(done + 1);
                })))
            .WithInitialObject("a", "Unit", new Dictionary<string, object?> { ["Done"] = 0 });

    private static MatchCommand Act(string idempotencyKey) => new("Act", "a", idempotencyKey);

    private static void Drain(MatchLifecycle matches, string id, int count)
    {
        Assert.True(SpinWait.SpinUntil(() =>
        {
            return Enumerable.Range(1, count).All(sequence =>
                matches.Find(id, sequence)?.Status is "Applied" or "Rejected" or "Failed");
        }, Timeout), $"не все команды из {count} завершились");
    }

    [Fact]
    public void Handoff_moves_match_between_workers_and_keeps_queue_order()
    {
        var threads = new ConcurrentQueue<string>();
        var done = new ConcurrentQueue<int>();
        const string id = "handoff-order";
        using var matches = new MatchLifecycle([events => Build(id, events, threads, done)], workers: 2);

        var initial = matches.PlacementOf(id);
        Assert.Equal(HandoffStatus.SameWorker, matches.Handoff(id, initial));
        Assert.Equal(HandoffStatus.UnknownWorker, matches.Handoff(id, 7));

        // Две команды принимаются до переноса и должны исполниться по порядку
        // после него — очередь матча при переносе не пересобирается.
        Assert.Equal(1L, matches.Submit(id, Act("one"))!.Sequence);
        Assert.Equal(2L, matches.Submit(id, Act("two"))!.Sequence);
        var other = initial == 1 ? 0 : 1;
        Assert.Equal(HandoffStatus.Moved, matches.Handoff(id, other));
        Assert.Equal(other, matches.PlacementOf(id));

        // Команда после переноса исполняется только новым владельцем:
        // прежний воркер пропускает игру по проверке закрепления.
        Assert.Equal(3L, matches.Submit(id, Act("three"))!.Sequence);
        Drain(matches, id, 3);

        Assert.Equal([1, 2, 3], done.ToArray());
        Assert.Equal(3, threads.Count);
        var outcome = matches.Find(id, 3)!;
        Assert.Equal("Applied", outcome.Status);
        Assert.Equal(3, Assert.IsType<int>(outcome.Properties!["Done"]));
        // Хоть одна команда исполнена новым владельцем (приём после переноса).
        Assert.Contains(threads, thread => thread == $"game-worker-{other}");
        Assert.All(threads, thread => Assert.StartsWith("game-worker-", thread));
    }

    [Fact]
    public async Task Handoff_during_command_storm_executes_every_accepted_command_once()
    {
        var threads = new ConcurrentQueue<string>();
        var done = new ConcurrentQueue<int>();
        const string id = "handoff-storm";
        using var matches = new MatchLifecycle([events => Build(id, events, threads, done)], workers: 2);

        const int total = 60;
        using var stop = new CancellationTokenSource();
        var accepted = new ConcurrentBag<long>();

        var storm = Task.Run(() =>
        {
            var index = 0;
            while (!stop.IsCancellationRequested && index < total)
            {
                if (matches.Submit(id, Act($"k{index}"))?.Sequence is { } sequence)
                {
                    accepted.Add(sequence);
                }

                index++;
            }
        }, stop.Token);

        // Переносим матч туда-обратно, пока идёт приём и исполнение команд.
        while (!storm.IsCompleted)
        {
            var target = matches.PlacementOf(id) == 1 ? 0 : 1;
            if (matches.Handoff(id, target) == HandoffStatus.Moved)
            {
                SpinWait.SpinUntil(() => matches.PlacementOf(id) == target, Timeout);
            }

            if (storm.IsCompleted)
            {
                break;
            }
        }

        Assert.Same(storm, await Task.WhenAny(storm, Task.Delay(Timeout)));
        stop.Cancel();
        Assert.Equal(total, accepted.Distinct().Count());
        Drain(matches, id, (int)accepted.Max());

        // Ни одна принятая команда не потеряна и не исполнена дважды:
        // маркеров исполнения ровно столько, сколько команд принято и применено.
        var applied = accepted.Count(sequence => matches.Find(id, sequence)!.Status == "Applied");
        Assert.Equal(applied, threads.Count);
        Assert.Equal(applied, done.Last());
        Assert.All(threads, thread => Assert.StartsWith("game-worker-", thread));
    }

    [Fact]
    public void Handoff_reports_unknown_match_idle_target_and_closed_server()
    {
        var threads = new ConcurrentQueue<string>();
        var done = new ConcurrentQueue<int>();
        const string id = "handoff-basics";
        using var matches = new MatchLifecycle([events => Build(id, events, threads, done)], workers: 3);

        Assert.Equal(HandoffStatus.NotFound, matches.Handoff("no-such-match", 1));
        var initial = matches.PlacementOf(id);
        Assert.Equal(HandoffStatus.SameWorker, matches.Handoff(id, initial));
        var other = initial == 2 ? 1 : 2;
        Assert.Equal(HandoffStatus.Moved, matches.Handoff(id, other));
        Assert.Equal(HandoffStatus.SameWorker, matches.Handoff(id, other));
        Assert.Equal(other, matches.PlacementOf(id));
        var third = other == 2 ? 1 : 2;
        Assert.Equal(HandoffStatus.Moved, matches.Handoff(id, third));

        matches.Dispose();
        Assert.Equal(HandoffStatus.NotRunning, matches.Handoff(id, 0));
    }
}
