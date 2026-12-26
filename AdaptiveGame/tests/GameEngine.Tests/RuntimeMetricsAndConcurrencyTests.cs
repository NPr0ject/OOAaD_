using System.Globalization;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class RuntimeMetricsAndConcurrencyTests
{
    private const string Dsl = """
        game "parallel"
        team Team1
        object Ship {
            team: Team1
            property Position: Vector2 = (0, 0)
        }
        command Movement(ship: Ship, delta: Vector2 = (1, 0)) {
            ship.Position = ship.Position + delta
        }
        initial "ship-1": Ship
        capability "Movement" = Movement
        """;

    private static GameBuildResult Build(
        string gameId,
        IAdapterFactory adapters,
        GameMetricsRegistry? metrics = null)
    {
        var compiled = new DslCompiler().Compile(Dsl);
        var builder = new GameBuilder(
                gameId,
                adapters,
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled);

        if (metrics is not null)
        {
            builder.WithMetricsRegistry(metrics);
        }

        return builder.BuildAndStart();
    }

    /// <summary>
    /// Находка №10 (docs/reviewer-report.md §4.10): <c>TicksPerSecond</c> не
    /// проверялся ни одним тестом. После N тиков за измеримое время значение
    /// конечно и положительно, а <c>Ticks</c> совпадает с числом тиков.
    /// </summary>
    [Fact]
    public void Metrics_report_ticks_and_measurable_ticks_per_second()
    {
        const int tickCount = 8;
        var registry = new GameMetricsRegistry();
        var game = Build(
            "ticks-per-second",
            AdapterFactoryBuilder.Create(typeof(RuntimeMetricsAndConcurrencyTests).Assembly),
            registry);

        foreach (var index in Enumerable.Range(0, tickCount))
        {
            Assert.True(game.Session.Enqueue(
                "Movement",
                new Dictionary<string, object?> { ["objectId"] = "ship-1" },
                $"tps-{index}").Accepted);
            Assert.True(game.Session.Tick().CommandExecuted);
        }

        // Окно измерения открывается первым тиком: без паузы elapsed может быть
        // нулевым, поэтому TicksPerSecond проверяется после измеримого времени.
        Thread.Sleep(20);

        var snapshot = game.Session.Metrics.Capture();
        var registered = registry.Find(game.Session.Metrics.SessionId);

        Assert.Equal(tickCount, snapshot.Ticks);
        Assert.Equal(tickCount, game.World.Tick);
        Assert.Equal(tickCount, game.World.Sequence);
        Assert.True(double.IsFinite(snapshot.TicksPerSecond));
        Assert.True(
            snapshot.TicksPerSecond > 0,
            $"TicksPerSecond={snapshot.TicksPerSecond} после {tickCount} тиков " +
            "и паузы в 20 мс — значение обязано быть положительным.");
        Assert.NotNull(registered);
        Assert.Equal(tickCount, registered!.Ticks);
        Assert.True(registered.TicksPerSecond > 0);
    }

    [Fact]
    public void Metrics_track_queue_ticks_scope_and_active_games()
    {
        var registry = new GameMetricsRegistry();
        var game = Build(
            "metrics",
            AdapterFactoryBuilder.Create(typeof(RuntimeMetricsAndConcurrencyTests).Assembly),
            registry);
        var other = Build(
            "metrics-other",
            AdapterFactoryBuilder.Create(typeof(RuntimeMetricsAndConcurrencyTests).Assembly),
            registry);

        Assert.Equal(2, registry.ActiveGames);

        var enqueue = game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });
        Assert.True(enqueue.Accepted);
        Assert.Equal(1, game.Session.Metrics.CommandsEnqueued);
        Assert.Equal(1, game.Session.Metrics.QueueCount);

        Assert.True(game.Session.Tick().CommandExecuted);

        var snapshot = registry.Find(game.Session.Metrics.SessionId);
        Assert.NotNull(snapshot);
        Assert.Equal(GameStatus.Running, snapshot!.Status);
        Assert.Equal(game.Scope.Id, snapshot.ScopeId);
        Assert.Equal(1, snapshot.CommandsEnqueued);
        Assert.Equal(1, snapshot.CommandsExecuted);
        Assert.Equal(1, snapshot.Ticks);
        Assert.Equal(0, snapshot.QueueCount);
        Assert.NotNull(snapshot.LastActivityUtc);

        game.Session.Stop();

        // Находка №17: остановленная сессия снимается с учёта реестра — её нет
        // ни в Snapshot(), ни в Find(), а активной остаётся только вторая игра.
        Assert.Equal(1, registry.ActiveGames);
        Assert.Equal(
            other.Session.Metrics.SessionId,
            Assert.Single(registry.Snapshot()).SessionId);
        Assert.Null(registry.Find(game.Session.Metrics.SessionId));
        Assert.False(registry.Unregister(game.Session.Metrics.SessionId));
        Assert.Equal(GameStatus.Stopped, game.Session.Metrics.Status);

        // Состояние самой игры сохраняется: снимок по-прежнему снимается.
        Assert.Equal(GameStatus.Stopped, game.World.Status);
        Assert.Equal(1, game.World.Tick);
    }

    [Fact]
    public async Task Parallel_games_keep_their_own_scope_and_state()
    {
        const int gameCount = 6;
        const int moveCount = 25;
        var adapters = AdapterFactoryBuilder.Create(
            typeof(RuntimeMetricsAndConcurrencyTests).Assembly);

        var tasks = Enumerable.Range(0, gameCount)
            .Select(index => Task.Run(() =>
            {
                var game = Build($"parallel-{index}", adapters);

                for (var move = 0; move < moveCount; move++)
                {
                    var enqueue = game.Session.Enqueue(
                        "Movement",
                        new Dictionary<string, object?>
                        {
                            ["objectId"] = "ship-1",
                            ["delta"] = new Vector2(1, 0)
                        },
                        $"{game.Definition.Id}-{move}");
                    Assert.True(enqueue.Accepted);

                    var tick = game.Session.Tick();
                    Assert.True(tick.CommandExecuted);
                }

                return new
                {
                    game.Definition.Id,
                    ScopeId = game.Scope.Id,
                    Position = (Vector2)game.World.Find("ship-1")!.Properties["Position"]!
                };
            }))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        Assert.Equal(gameCount, results.Select(result => result.ScopeId).Distinct().Count());

        foreach (var result in results)
        {
            Assert.Equal(new Vector2(moveCount, 0), result.Position);
        }
    }

    [Fact]
    public void Idempotency_key_ignores_dictionary_key_order_including_nested()
    {
        var queue = new CommandQueue(maxSize: 8);
        var scopeId = $"canonical-{Guid.NewGuid():N}";

        var first = new Dictionary<string, object?>
        {
            ["alpha"] = 1,
            ["beta"] = new Dictionary<string, object?>
            {
                ["nested-1"] = "x",
                ["nested-2"] = true
            }
        };

        var second = new Dictionary<string, object?>
        {
            ["beta"] = new Dictionary<string, object?>
            {
                ["nested-2"] = true,
                ["nested-1"] = "x"
            },
            ["alpha"] = 1
        };

        var accepted = queue.Enqueue(scopeId, "Move", first);
        var duplicate = queue.Enqueue(scopeId, "Move", second);

        Assert.True(accepted.Accepted);
        Assert.Equal(EnqueueStatus.RejectedDuplicate, duplicate.Status);
        Assert.Equal(accepted.Envelope!.IdempotencyKey, queue.Snapshot()[0].IdempotencyKey);
    }

    /// <summary>
    /// Вложенные типизированные словари (Dictionary&lt;string,string&gt; и
    /// Dictionary&lt;string,double&gt;) канонизуются как словари, а не как
    /// последовательность KeyValuePair: порядок вставки ключей не влияет на ключ
    /// идемпотентности, поэтому повторная логически та же команда отклоняется.
    /// </summary>
    [Fact]
    public void Idempotency_key_deduplicates_typed_dictionaries_with_any_key_order()
    {
        var queue = new CommandQueue(maxSize: 8);
        var scopeId = $"canonical-typed-{Guid.NewGuid():N}";

        var first = queue.Enqueue(scopeId, "Move", TypedArguments(reversed: false));
        var reordered = queue.Enqueue(scopeId, "Move", TypedArguments(reversed: true));

        Assert.True(first.Accepted);
        Assert.Equal(EnqueueStatus.RejectedDuplicate, reordered.Status);
        Assert.Null(reordered.Envelope);
    }

    /// <summary>
    /// Ключ идемпотентности не зависит от <see cref="CultureInfo.CurrentCulture"/>:
    /// дробные значения в словаре форматируются инвариантно.
    /// </summary>
    [Fact]
    public void Idempotency_key_does_not_depend_on_current_culture()
    {
        var german = EnqueueWithCulture("de-DE", TypedArguments(reversed: false));
        var english = EnqueueWithCulture("en-US", TypedArguments(reversed: false));
        var englishReordered = EnqueueWithCulture("en-US", TypedArguments(reversed: true));

        Assert.True(german.Accepted);
        Assert.True(english.Accepted);
        Assert.True(englishReordered.Accepted);
        Assert.Equal(german.Envelope!.IdempotencyKey, english.Envelope!.IdempotencyKey);
        Assert.Equal(english.Envelope!.IdempotencyKey, englishReordered.Envelope!.IdempotencyKey);
    }

    private static Dictionary<string, object?> TypedArguments(bool reversed)
    {
        var payload = new Dictionary<string, string>
        {
            ["alpha"] = "one",
            ["beta"] = "two"
        };
        var metrics = new Dictionary<string, double>
        {
            ["x"] = 0.25,
            ["y"] = 1.5
        };

        var arguments = new Dictionary<string, object?>();

        if (reversed)
        {
            arguments["metrics"] = metrics;
            arguments["payload"] = payload;
        }
        else
        {
            arguments["payload"] = payload;
            arguments["metrics"] = metrics;
        }

        return arguments;
    }

    private static EnqueueResult EnqueueWithCulture(
        string cultureName,
        IReadOnlyDictionary<string, object?> arguments)
    {
        var culture = new CultureInfo(cultureName);
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            // Новый CommandQueue на каждый вызов и одинаковый scopeId: ключ
            // зависит только от аргументов, культуры и порядка ключей.
            return new CommandQueue(maxSize: 8).Enqueue(
                "canonical-culture",
                "Move",
                arguments);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    [Fact]
    public void Idempotency_key_preserves_canonical_numeric_spelling()
    {
        var queue = new CommandQueue(maxSize: 1);
        queue.Enqueue("scope", "Move", new Dictionary<string, object?>
        {
            ["z"] = Array.Empty<int>(),
            ["a"] = new object[] { 1, 1d, -0f, 2.5m, double.NaN, float.NaN,
                double.NegativeInfinity, float.PositiveInfinity, 1e30 }
        });

        const string input = """scope|Move|{"a":[1,1.0,-0.0f,2.5m,NaN,NaNf,-Infinity,Infinityf,1E+30],"z":[]}""";
        var expected = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        Assert.Equal(Convert.ToHexString(expected), Assert.Single(queue.Snapshot()).IdempotencyKey);
    }

    [Fact]
    public void Idempotency_key_keeps_list_order_and_value_types_apart()
    {
        var queue = new CommandQueue(maxSize: 8);
        const string scopeId = "canonical-invariants";

        var forward = queue.Enqueue(
            scopeId,
            "Move",
            new Dictionary<string, object?> { ["path"] = new object?[] { 1, 2 } });
        var backward = queue.Enqueue(
            scopeId,
            "Move",
            new Dictionary<string, object?> { ["path"] = new object?[] { 2, 1 } });
        var nan = queue.Enqueue(
            scopeId,
            "Move",
            new Dictionary<string, object?> { ["value"] = double.NaN });
        var nanAgain = queue.Enqueue(
            scopeId,
            "Move",
            new Dictionary<string, object?> { ["value"] = double.NaN });
        var integer = queue.Enqueue(
            scopeId,
            "Move",
            new Dictionary<string, object?> { ["amount"] = 1 });
        var floating = queue.Enqueue(
            scopeId,
            "Move",
            new Dictionary<string, object?> { ["amount"] = 1.0 });

        Assert.True(forward.Accepted);
        Assert.True(backward.Accepted);
        Assert.NotEqual(forward.Envelope!.IdempotencyKey, backward.Envelope!.IdempotencyKey);
        Assert.True(nan.Accepted);
        Assert.Equal(EnqueueStatus.RejectedDuplicate, nanAgain.Status);
        Assert.True(integer.Accepted);
        Assert.True(floating.Accepted);
        Assert.NotEqual(integer.Envelope!.IdempotencyKey, floating.Envelope!.IdempotencyKey);
    }

    [Fact]
    public void Dedup_window_evicts_oldest_key_and_accepts_that_command_again()
    {
        const int maxSize = 2;
        var queue = new CommandQueue(maxSize);
        var original = new Dictionary<string, object?> { ["objectId"] = "ship-old" };

        var first = queue.Enqueue("scope", "Move", original);
        Assert.True(first.Accepted);
        Assert.True(queue.TryDequeue(out _));

        // Окно дедупликации вмещает MaxSize * 4 ключей, поэтому девятая
        // регистрация вытесняет ключ самой первой команды.
        foreach (var index in Enumerable.Range(0, maxSize * 4))
        {
            var result = queue.Enqueue(
                "scope",
                "Move",
                new Dictionary<string, object?> { ["objectId"] = $"ship-{index}" });
            Assert.True(result.Accepted);
            Assert.True(queue.TryDequeue(out _));
        }

        Assert.DoesNotContain(first.Envelope!.IdempotencyKey, queue.KnownIdempotencyKeys);
        Assert.True(queue.Enqueue("scope", "Move", original).Accepted);
    }

    [Fact]
    public async Task Concurrent_enqueue_yields_unique_monotonic_sequences()
    {
        const int workers = 8;
        const int perWorker = 50;
        var queue = new CommandQueue(maxSize: workers * perWorker);

        var tasks = Enumerable.Range(0, workers)
            .Select(worker => Task.Run(() =>
            {
                var accepted = new List<CommandEnvelope>();

                foreach (var index in Enumerable.Range(0, perWorker))
                {
                    var result = queue.Enqueue(
                        "scope",
                        "Move",
                        new Dictionary<string, object?>
                        {
                            ["objectId"] = $"ship-{worker}-{index}"
                        },
                        $"key-{worker}-{index}");

                    if (result.Accepted)
                    {
                        accepted.Add(result.Envelope!);
                    }
                }

                return accepted;
            }))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        var envelopes = results.SelectMany(accepted => accepted).ToArray();

        Assert.Equal(workers * perWorker, envelopes.Length);

        // Порядок между потоками произвольный, но Sequence уникальны и монотонны.
        Assert.Equal(envelopes.Length, envelopes.Select(e => e.Sequence).Distinct().Count());

        var ordered = envelopes
            .Select(envelope => envelope.Sequence)
            .OrderBy(sequence => sequence)
            .ToArray();

        Assert.Equal(
            Enumerable.Range(1, envelopes.Length).Select(index => (long)index),
            ordered);
        Assert.Equal(queue.LastEnqueuedSequence, ordered[^1]);

        // Исполнение (FIFO-выдача) идёт строго по возрастанию Sequence.
        var dequeued = new List<long>();
        while (queue.TryDequeue(out var envelope))
        {
            dequeued.Add(envelope.Sequence);
        }

        Assert.Equal(ordered, dequeued);
    }
}
