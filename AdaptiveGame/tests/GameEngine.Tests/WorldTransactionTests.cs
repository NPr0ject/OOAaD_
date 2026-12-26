using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Находки №7 и №12 (docs/solid-review.md): транзакционный декоратор
/// «команда + правила» и opt-in транзакционный режим сессии. Поведение по
/// умолчанию («ошибка правила не откатывает команду») остаётся неизменным и
/// зафиксировано тестом-якорем в <see cref="RuleEngineTests"/>.
/// </summary>
public sealed class WorldTransactionTests
{
    private const string Dsl = """
        game "transaction"
        team Team1
        object Ship {
            team: Team1
            property Position: Vector2 = (0, 0)
        }
        object Rock {
            team: Team1
            property Position: Vector2 = (5, 5)
        }
        command Movement(ship: Ship, delta: Vector2 = (1, 0)) {
            ship.Position = ship.Position + delta
        }
        command SpawnRock(rock: Rock) {
            spawn "rock-2": Rock
        }
        command DestroyRock(rock: Rock) {
            destroy rock
        }
        initial "ship-1": Ship
        initial "rock-1": Rock
        capability "Movement" = Movement
        capability "SpawnRock" = SpawnRock
        capability "DestroyRock" = DestroyRock
        """;

    private static GameBuildResult Build(bool transactional, params IGameRule[] rules)
    {
        var compiled = new DslCompiler().Compile(Dsl);
        var builder = new GameBuilder(
                "transaction",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled);

        foreach (var rule in rules)
        {
            builder.WithRule(rule);
        }

        if (transactional)
        {
            builder.WithTransactionalRules();
        }

        return builder.BuildAndStart();
    }

    private static IReadOnlyDictionary<string, object?> MoveArguments(string objectId) =>
        new Dictionary<string, object?> { ["objectId"] = objectId };

    private static DelegateGameRule BoomRule() =>
        new("boom", _ => throw new InvalidOperationException("rule failed"));

    [Fact]
    public void Transactional_session_rolls_back_world_queue_and_sequence_on_rule_failure()
    {
        var game = Build(transactional: true, BoomRule());
        Assert.True(game.Session.IsTransactionalRules);

        Assert.True(game.Session
            .Enqueue("Movement", MoveArguments("ship-1"), "command-1").Accepted);
        Assert.True(game.Session
            .Enqueue("Movement", MoveArguments("ship-1"), "command-2").Accepted);
        Assert.Equal(2, game.Session.Queue.Count);

        var result = game.Session.Tick();

        Assert.IsType<GameRuleException>(result.Error);
        Assert.Equal(0, game.World.Tick);
        Assert.Equal(0, game.World.Sequence);
        Assert.Equal(
            new Vector2(0, 0),
            game.World.Find("ship-1")!.Properties["Position"]);

        // Очередь откатана к состоянию до тика: извлечённая команда не вернулась
        // (транзакция откатила и её эффект), а вторая команда осталась на месте.
        Assert.Equal(1, game.Session.Queue.Count);
        Assert.Equal(2, game.Session.Queue.LastEnqueuedSequence);
        Assert.Contains("command-1", game.Session.Queue.KnownIdempotencyKeys);
        Assert.True(((InMemoryGameEventSink)game.Session.Events).Contains("RuleFailed"));
    }

    [Fact]
    public void Default_session_is_not_transactional_and_keeps_command_applied()
    {
        var game = Build(transactional: false, BoomRule());
        Assert.False(game.Session.IsTransactionalRules);

        Assert.True(game.Session.Enqueue("Movement", MoveArguments("ship-1")).Accepted);
        var result = game.Session.Tick();

        Assert.IsType<GameRuleException>(result.Error);
        Assert.Equal(0, game.World.Tick);
        Assert.Equal(1, game.World.Sequence);
        Assert.Equal(
            new Vector2(1, 0),
            game.World.Find("ship-1")!.Properties["Position"]);
        Assert.True(((InMemoryGameEventSink)game.Session.Events).Contains("RuleFailed"));
    }

    [Fact]
    public void Transaction_rolls_back_created_and_destroyed_objects()
    {
        var game = Build(transactional: true, BoomRule());

        Assert.True(game.Session.Enqueue("SpawnRock", MoveArguments("rock-1")).Accepted);
        Assert.IsType<GameRuleException>(game.Session.Tick().Error);
        Assert.Null(game.World.Find("rock-2"));

        Assert.True(game.Session.Enqueue("DestroyRock", MoveArguments("rock-1")).Accepted);
        Assert.IsType<GameRuleException>(game.Session.Tick().Error);
        Assert.False(game.World.IsDestroyed("rock-1"));
    }

    [Fact]
    public void Transaction_restores_rng_state()
    {
        var game = Build(
            transactional: true,
            new DelegateGameRule("consume", context =>
            {
                context.RandomState.Random.NextUInt64();
                throw new InvalidOperationException("rule failed");
            }));

        var before = game.World.Random.State;

        Assert.True(game.Session.Enqueue("Movement", MoveArguments("ship-1")).Accepted);
        Assert.IsType<GameRuleException>(game.Session.Tick().Error);

        Assert.Equal(before, game.World.Random.State);
    }

    [Fact]
    public void Transactional_session_applies_successful_command_and_rules_once()
    {
        var observed = new List<int>();
        var game = Build(
            transactional: true,
            new DelegateGameRule("observe", context => observed.Add(context.State.Tick)));

        Assert.True(game.Session.Enqueue("Movement", MoveArguments("ship-1")).Accepted);
        var result = game.Session.Tick();

        Assert.Null(result.Error);
        Assert.Single(observed);
        Assert.Equal(new Vector2(1, 0), game.World.Find("ship-1")!.Properties["Position"]);
        Assert.Equal(1, game.World.Tick);
        Assert.Equal(1, game.World.Sequence);
        Assert.Equal(1, game.Session.Metrics.CommandsExecuted);
    }

    [Fact]
    public void Transactional_rollback_keeps_metrics_and_published_events()
    {
        var game = Build(
            transactional: true,
            new DelegateGameRule("publish-then-fail", context =>
            {
                context.Events.Publish(new GameEvent("RuleObserved", "rule saw the tick"));
                throw new InvalidOperationException("rule failed");
            }));

        Assert.True(game.Session.Enqueue("Movement", MoveArguments("ship-1")).Accepted);
        Assert.IsType<GameRuleException>(game.Session.Tick().Error);

        // Границы транзакции: счётчики метрик и опубликованные события не откатываются.
        // Учёт команды взаимоисключающий (находка №10): ошибка правила даёт
        // CommandsFailed, а не CommandsExecuted + CommandsFailed.
        Assert.Equal(1, game.Session.Metrics.CommandsFailed);
        Assert.Equal(0, game.Session.Metrics.CommandsExecuted);
        Assert.Equal(0, game.Session.Metrics.Ticks);
        Assert.True(((InMemoryGameEventSink)game.Session.Events).Contains("RuleObserved"));
        Assert.True(((InMemoryGameEventSink)game.Session.Events).Contains("RuleFailed"));
    }

    [Fact]
    public void Transaction_restores_world_and_queue_through_narrow_ports()
    {
        var world = new PortOnlyWorld();
        world.Add(new GameItem(
            "ship-1",
            "Ship",
            new Dictionary<string, object?> { ["Position"] = new Vector2(0, 0) }));
        var queue = new CommandQueue(maxSize: 4);
        Assert.True(queue
            .Enqueue("scope", "Movement", MoveArguments("ship-1"), "known-1").Accepted);

        var transaction = new WorldTransactionCommand(
            world,
            new FailingMutatingCommand(world, queue),
            queue);

        var exception = Assert.Throws<InvalidOperationException>(() => transaction.Execute());

        // Исходное исключение уходит наружу без обёртки.
        Assert.Equal("command failed", exception.Message);
        Assert.Null(world.Find("spawned-1"));
        Assert.Equal(
            new Vector2(0, 0),
            world.Find("ship-1")!.Properties["Position"]);
        Assert.Equal(0, world.Sequence);
        Assert.False(world.IsDestroyed("ship-1"));

        // Очередь вернулась к снимку: pending-команда, окно ключей и sequence.
        Assert.Equal(1, queue.Count);
        Assert.Equal(1, queue.LastEnqueuedSequence);
        Assert.Equal(new[] { "known-1" }, queue.KnownIdempotencyKeys);
    }

    /// <summary>
    /// Находка №7 (docs/reviewer-report.md §4.3): снимок копирует значения
    /// свойств глубоко, поэтому мутация изменяемого значения на месте
    /// (<c>List&lt;string&gt;</c> в property bag) откатывается вместе с командой.
    /// </summary>
    [Fact]
    public void Transaction_rolls_back_in_place_mutation_of_list_property()
    {
        var world = new GameWorld();
        world.Add(new GameItem(
            "ship-1",
            "Ship",
            new Dictionary<string, object?> { ["Tags"] = new List<string> { "a" } }));

        var transaction = new WorldTransactionCommand(
            world,
            new InPlaceMutationCommand(
                world,
                "ship-1",
                item => ((List<string>)item.Properties["Tags"]!).Add("b")));

        var exception = Assert.Throws<InvalidOperationException>(() => transaction.Execute());

        Assert.Equal("command failed", exception.Message);
        Assert.Equal(
            new[] { "a" },
            Assert.IsType<List<string>>(world.Find("ship-1")!.Properties["Tags"]));
    }

    /// <summary>
    /// Вложенная коллекция (список внутри словаря) копируется рекурсивно:
    /// откатываются и мутация списка, и новая запись словаря.
    /// </summary>
    [Fact]
    public void Transaction_rolls_back_nested_collection_inside_dictionary_property()
    {
        var world = new GameWorld();
        world.Add(new GameItem(
            "ship-1",
            "Ship",
            new Dictionary<string, object?>
            {
                ["Loadout"] = new Dictionary<string, object?>
                {
                    ["weapons"] = new List<string> { "laser" }
                }
            }));

        var transaction = new WorldTransactionCommand(
            world,
            new InPlaceMutationCommand(
                world,
                "ship-1",
                item =>
                {
                    var loadout = (Dictionary<string, object?>)item.Properties["Loadout"]!;
                    ((List<string>)loadout["weapons"]!).Add("cannon");
                    loadout["armor"] = "plated";
                }));

        Assert.Throws<InvalidOperationException>(() => transaction.Execute());

        var restored = Assert.IsType<Dictionary<string, object?>>(
            world.Find("ship-1")!.Properties["Loadout"]);

        Assert.Equal(new[] { "laser" }, Assert.IsType<List<string>>(restored["weapons"]));
        Assert.False(restored.ContainsKey("armor"));
    }

    /// <summary>
    /// Двойной откат (две транзакции подряд над одним миром) не накапливает
    /// повреждений: снимок второго отката берётся с уже восстановленного
    /// состояния, а восстановление пишет копии, а не ссылки на снимок.
    /// </summary>
    [Fact]
    public void Double_rollback_does_not_accumulate_damage()
    {
        var world = new GameWorld();
        world.Add(new GameItem(
            "ship-1",
            "Ship",
            new Dictionary<string, object?> { ["Tags"] = new List<string> { "a" } }));

        var transaction = new WorldTransactionCommand(
            world,
            new InPlaceMutationCommand(
                world,
                "ship-1",
                item => ((List<string>)item.Properties["Tags"]!).Add("b")));

        Assert.Throws<InvalidOperationException>(() => transaction.Execute());
        Assert.Throws<InvalidOperationException>(() => transaction.Execute());

        Assert.Equal(
            new[] { "a" },
            Assert.IsType<List<string>>(world.Find("ship-1")!.Properties["Tags"]));
    }

    /// <summary>
    /// Тот же откат значения на месте, но для чужого <see cref="IGameWorld"/>:
    /// доказывает, что глубокое копирование работает и на пути узких портов
    /// (там свойство перезаписывается через <see cref="IMutableGameItem"/>).
    /// </summary>
    [Fact]
    public void Transaction_rolls_back_in_place_mutation_through_narrow_ports()
    {
        var world = new PortOnlyWorld();
        world.Add(new GameItem(
            "ship-1",
            "Ship",
            new Dictionary<string, object?> { ["Tags"] = new List<string> { "a" } }));

        var transaction = new WorldTransactionCommand(
            world,
            new InPlaceMutationCommand(
                world,
                "ship-1",
                item => ((List<string>)item.Properties["Tags"]!).Add("b")));

        Assert.Throws<InvalidOperationException>(() => transaction.Execute());

        Assert.Equal(
            new[] { "a" },
            Assert.IsType<List<string>>(world.Find("ship-1")!.Properties["Tags"]));
    }

    /// <summary>
    /// Граница снимка, задокументированная в <see cref="StateSnapshotCopier"/>:
    /// контейнеры копируются (тип и компаратор ключей сохраняются), а
    /// произвольный пользовательский ссылочный объект — нет.
    /// </summary>
    [Fact]
    public void State_snapshot_copier_copies_containers_and_marks_reference_only_values()
    {
        var tags = new List<string> { "a" };
        var copiedTags = Assert.IsType<List<string>>(StateSnapshotCopier.Copy(tags));
        copiedTags.Add("b");

        Assert.Equal(new[] { "a" }, tags);

        var typed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Alpha"] = "one"
        };
        var copiedTyped = Assert.IsType<Dictionary<string, string>>(StateSnapshotCopier.Copy(typed));
        copiedTyped["Beta"] = "two";

        Assert.False(typed.ContainsKey("Beta"));
        Assert.Equal("one", copiedTyped["ALPHA"]);

        var nested = new Dictionary<string, object?>
        {
            ["weapons"] = new List<string> { "laser" }
        };
        var copiedNested = Assert.IsType<Dictionary<string, object?>>(StateSnapshotCopier.Copy(nested));
        ((List<string>)copiedNested["weapons"]!).Add("cannon");

        Assert.Equal(new[] { "laser" }, Assert.IsType<List<string>>(nested["weapons"]));

        var copiedArray = Assert.IsType<string[]>(StateSnapshotCopier.Copy(new[] { "a" }));

        Assert.Equal(new[] { "a" }, copiedArray);
        Assert.True(StateSnapshotCopier.IsDeeplyCopied(tags));
        Assert.True(StateSnapshotCopier.IsDeeplyCopied(typed));
        Assert.True(StateSnapshotCopier.IsDeeplyCopied(nested));
        Assert.True(StateSnapshotCopier.IsDeeplyCopied(copiedArray));
        Assert.True(StateSnapshotCopier.IsDeeplyCopied("text"));
        Assert.True(StateSnapshotCopier.IsDeeplyCopied(new Vector2(1, 2)));
        Assert.False(StateSnapshotCopier.IsDeeplyCopied(new object()));
    }

    /// <summary>Команда, которая мутирует значение свойства на месте и падает.</summary>
    private sealed class InPlaceMutationCommand(
        IGameWorld world,
        string itemId,
        Action<IGameItem> mutate) : ICommand
    {
        public void Execute()
        {
            mutate(world.Find(itemId)!);
            throw new InvalidOperationException("command failed");
        }
    }

    /// <summary>Команда, которая меняет мир, наполняет очередь и падает.</summary>
    private sealed class FailingMutatingCommand : ICommand
    {
        private readonly IGameWorld _world;
        private readonly CommandQueue? _queue;

        public FailingMutatingCommand(IGameWorld world, CommandQueue? queue = null)
        {
            _world = world;
            _queue = queue;
        }

        public void Execute()
        {
            IGameState state = _world;
            state.Sequence = 7;
            ((IMutableGameItem)_world.Find("ship-1")!).SetProperty("Position", new Vector2(9, 9));
            _world.Add(new GameItem("spawned-1", "Ship"));
            _world.MarkDestroyed("ship-1");
            _queue?.Enqueue(
                "scope",
                "Movement",
                MoveArguments("ship-1"),
                "rolled-back");
            throw new InvalidOperationException("command failed");
        }
    }

    /// <summary>
    /// Находка №9 (docs/reviewer-report.md §4.9): откат идёт через порт
    /// <see cref="IRestorableWorldState"/>, а не через проверку конкретного типа,
    /// поэтому чужой мир получает полный откат без downcast.
    /// </summary>
    [Fact]
    public void Transaction_restores_foreign_world_through_restore_port()
    {
        var world = new RestorablePortWorld();
        world.Add(new GameItem(
            "ship-1",
            "Ship",
            new Dictionary<string, object?> { ["Position"] = new Vector2(0, 0) }));

        var transaction = new WorldTransactionCommand(
            world,
            new FailingMutatingCommand(world));

        Assert.Throws<InvalidOperationException>(() => transaction.Execute());

        Assert.Equal(1, world.RestoreCalls);
        Assert.Null(world.Find("spawned-1"));
        Assert.Equal(
            new Vector2(0, 0),
            world.Find("ship-1")!.Properties["Position"]);
        Assert.Equal(0, world.Sequence);
        Assert.False(world.IsDestroyed("ship-1"));
    }

    /// <summary>
    /// Мир, который не является <see cref="GameWorld"/>: доказывает, что откат
    /// работает через узкие порты (IGameState, IGameObjectStore,
    /// IDestroyedObjectSet, IMatchmakingState, IRandomState).
    /// </summary>
    private class PortOnlyWorld : IGameWorld
    {
        private readonly GameWorld _inner = new();

        /// <summary>Внутреннее состояние: доступно наследнику-реализации порта.</summary>
        protected GameWorld Inner => _inner;

        public GameStatus Status
        {
            get => _inner.Status;
            set => _inner.Status = value;
        }

        public string? WinnerTeam
        {
            get => _inner.WinnerTeam;
            set => _inner.WinnerTeam = value;
        }

        public int Tick
        {
            get => _inner.Tick;
            set => _inner.Tick = value;
        }

        public long Sequence
        {
            get => _inner.Sequence;
            set => _inner.Sequence = value;
        }

        public MatchmakingStatus MatchmakingStatus
        {
            get => _inner.MatchmakingStatus;
            set => _inner.MatchmakingStatus = value;
        }

        public string? Mode
        {
            get => _inner.Mode;
            set => _inner.Mode = value;
        }

        public IReadOnlyDictionary<string, string> PlayerTeams => _inner.PlayerTeams;

        public GameRandom Random => _inner.Random;

        public IReadOnlyCollection<IGameItem> Objects => _inner.Objects;

        public IReadOnlyCollection<string> Destroyed => _inner.Destroyed;

        public IGameItem? Find(string id) => _inner.Find(id);

        public void Add(IGameItem item) => _inner.Add(item);

        public bool Remove(string id) => _inner.Remove(id);

        public IEnumerable<IGameItem> FindByType(string type) => _inner.FindByType(type);

        public IEnumerable<IGameItem> Alive() => _inner.Alive();

        public void MarkDestroyed(string id) => _inner.MarkDestroyed(id);

        public bool UnmarkDestroyed(string id) => _inner.UnmarkDestroyed(id);

        public bool IsDestroyed(string id) => _inner.IsDestroyed(id);

        public void AssignPlayer(string playerId, string team) => _inner.AssignPlayer(playerId, team);
    }

    /// <summary>
    /// Чужой мир (не <see cref="GameWorld"/>), который сам реализует порт полного
    /// отката <see cref="IRestorableWorldState"/>: доказывает, что Runtime не
    /// проверяет конкретный тип мира, а работает через порт (находка №9).
    /// </summary>
    private sealed class RestorablePortWorld : PortOnlyWorld, IRestorableWorldState
    {
        public int RestoreCalls { get; private set; }

        public void RestoreState(
            GameStatus status,
            MatchmakingStatus matchmakingStatus,
            string? mode,
            string? winnerTeam,
            int tick,
            long sequence,
            IEnumerable<IGameItem> objects,
            IEnumerable<string> destroyed,
            IEnumerable<KeyValuePair<string, string>> playerTeams,
            ulong? randomState = null)
        {
            RestoreCalls++;
            Inner.RestoreState(
                status,
                matchmakingStatus,
                mode,
                winnerTeam,
                tick,
                sequence,
                objects,
                destroyed,
                playerTeams,
                randomState);
        }
    }
}
