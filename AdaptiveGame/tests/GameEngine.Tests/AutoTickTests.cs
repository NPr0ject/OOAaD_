using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Runtime;
using GameEngine.Serialization;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Авто-тик: периодический источник ставит команду тика в игровую очередь,
/// воркер исполняет её как обычную команду, дубликаты гасятся идемпотентностью
/// очереди (фиксированный ключ идемпотентности).
/// </summary>
public sealed class AutoTickTests
{
    private const string Dsl = """
        game "autotick"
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

    private static GameBuildResult Build()
    {
        var compiled = new DslCompiler().Compile(Dsl);
        return new GameBuilder(
                compiled.Definition.Id,
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .BuildAndStart();
    }

    [Fact]
    public void AutoTick_advances_ticks_without_external_commands()
    {
        var game = Build();
        using var worker = new TickWorker(game);
        worker.Start();

        game.Session.EnableAutoTick(TimeSpan.FromMilliseconds(25));
        Assert.True(game.Session.IsAutoTickEnabled);

        // Тики растут сами: воркер исполняет маркер-команды, поставленные
        // периодическим источником, внешние команды не нужны.
        Assert.True(
            SpinWait.SpinUntil(() => game.World.Tick >= 4, TimeSpan.FromSeconds(2)),
            $"Auto tick did not advance the game: Tick={game.World.Tick}.");

        game.Session.DisableAutoTick();
        Assert.False(game.Session.IsAutoTickEnabled);

        // Воркер добирает последний тик, затем тик замирает: остановленный
        // таймер больше не ставит команды в очередь.
        SpinWait.SpinUntil(() => game.Session.Queue.Count == 0, TimeSpan.FromSeconds(2));
        Thread.Sleep(50);
        var frozen = game.World.Tick;
        Assert.False(
            SpinWait.SpinUntil(() => game.World.Tick != frozen, TimeSpan.FromMilliseconds(300)),
            $"Tick changed after DisableAutoTick: {frozen} -> {game.World.Tick}.");
    }

    [Fact]
    public void AutoTick_does_not_pile_up_duplicates()
    {
        var game = Build();
        using var worker = new TickWorker(game);
        worker.Start();

        game.Session.EnableAutoTick(TimeSpan.FromMilliseconds(10));

        // Периодичность без нагромождения: каждый следующий тик принимается
        // только после исполнения предыдущего — очередь гасит дубликаты по
        // фиксированному ключу идемпотентности.
        Assert.True(
            SpinWait.SpinUntil(() => game.World.Tick >= 10, TimeSpan.FromSeconds(2)),
            $"Auto tick stopped advancing: Tick={game.World.Tick}.");
        Assert.InRange(game.Session.Queue.Count, 0, 1);

        // Stop обязан остановить периодический источник: после остановки
        // сессии авто-тик не продолжает ставить команды.
        game.Session.Stop();
        Assert.False(game.Session.IsAutoTickEnabled);
        SpinWait.SpinUntil(() => game.Session.Queue.Count == 0, TimeSpan.FromSeconds(2));
        Thread.Sleep(50);
        var frozen = game.World.Tick;
        Assert.False(
            SpinWait.SpinUntil(() => game.World.Tick != frozen, TimeSpan.FromMilliseconds(300)),
            $"Tick changed after Stop: {frozen} -> {game.World.Tick}.");
    }

    [Fact]
    public void AutoTick_stops_on_pause()
    {
        var game = Build();
        using var worker = new TickWorker(game);
        worker.Start();

        game.Session.EnableAutoTick(TimeSpan.FromMilliseconds(20));
        Assert.True(
            SpinWait.SpinUntil(() => game.World.Tick >= 3, TimeSpan.FromSeconds(2)),
            $"Auto tick did not advance the game: Tick={game.World.Tick}.");

        game.Session.Pause();

        // Даем завершиться тику, который воркер мог извлечь непосредственно
        // перед паузой, и фиксируем отметку.
        Thread.Sleep(50);
        var frozen = game.World.Tick;

        // На паузе Enqueue отклоняется, поэтому тик замирает; после Resume тик
        // продолжится со следующего срабатывания таймера — ожидаемое поведение.
        Assert.False(
            SpinWait.SpinUntil(() => game.World.Tick != frozen, TimeSpan.FromMilliseconds(300)),
            $"Tick changed while paused: {frozen} -> {game.World.Tick}.");

        game.Session.Resume();
        Assert.True(
            SpinWait.SpinUntil(() => game.World.Tick > frozen, TimeSpan.FromSeconds(2)),
            $"Tick did not continue after resume: Tick={game.World.Tick}.");

        game.Session.DisableAutoTick();
    }

    [Fact]
    public void Snapshot_excludes_the_pending_auto_tick_marker()
    {
        var game = Build();

        // Маркер ждёт в очереди (воркер не запущен), как в гонке «снимок между
        // срабатыванием таймера и исполнением тика». Маркер — шум живого
        // таймера: в снимок не попадает ни он, ни его ключ идемпотентности,
        // поэтому холодная миграция не отвергает снимок, а после восстановления
        // дедуп не блокирует включение нового авто-тика.
        game.Session.Enqueue(
            GameSession.AutoTickCommandKey,
            new Dictionary<string, object?>(),
            GameSession.AutoTickIdempotencyKey);

        var snapshot = GameSnapshotFactory.Capture(game.Session);

        Assert.DoesNotContain(snapshot.PendingCommands,
            command => command.CommandKey == GameSession.AutoTickCommandKey);
        Assert.DoesNotContain(snapshot.KnownIdempotencyKeys,
            key => key == GameSession.AutoTickIdempotencyKey);
    }

    /// <summary>
    /// Воркер-поток, исполняющий тики как эталонный сервер: извлекает команды
    /// из очереди и исполняет их, свободные тики ничего не делают.
    /// </summary>
    private sealed class TickWorker : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly GameBuildResult _game;
        private readonly Thread _thread;

        public TickWorker(GameBuildResult game)
        {
            _game = game;
            _thread = new Thread(Run) { IsBackground = true };
        }

        public void Start() => _thread.Start();

        private void Run()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                _game.Session.Tick();
                Thread.Sleep(1);
            }
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _thread.Join(TimeSpan.FromSeconds(2));
            _cancellation.Dispose();
        }
    }
}
