using System.Collections.Concurrent;
using GameEngine.Abstractions;
using GameEngine.Runtime;
using GameEngine.Serialization;namespace GameEngine.Server;

/// <summary>Статусы сервера: соответствует операциям FR-17 + soft stop.</summary>
public enum ServerState
{
    Starting = 0,
    Running = 1,
    Pausing = 2,
    Paused = 3,
    SoftStopping = 4,
    Stopped = 5,
    Failed = 6
}

/// <summary>Причина остановки воркера.</summary>
internal enum WorkerStopReason
{
    None = 0,
    Graceful = 1,
    Soft = 2,
    Immediate = 3
}

/// <summary>Итог передачи игры другому воркеру внутри работающего сервера.</summary>
public enum HandoffStatus
{
    /// <summary>Игра закреплена за новым воркером, очередь сохранена.</summary>
    Moved = 0,
    /// <summary>Игра не прикреплена к серверу.</summary>
    NotFound = 1,
    /// <summary>Воркер с таким номером не существует.</summary>
    UnknownWorker = 2,
    /// <summary>Игра уже закреплена за этим воркером.</summary>
    SameWorker = 3,
    /// <summary>Сервер не в состоянии Running: перенос запрещён.</summary>
    NotRunning = 4,
    /// <summary>Матч уже находится в процессе миграции.</summary>
    Migrating = 5
}

/// <summary>Операции жизненного цикла сервера.</summary>
internal enum ServerOperation
{
    Start = 0,
    SoftStop = 1,
    Pause = 2,
    Resume = 3
}

/// <summary>
/// Один булев шаг для цепочек вместо if-сторожей: выполняет действие и всегда
/// сообщает об успехе, чтобы условие осталось единственной ветвью.
/// </summary>
internal static class Flow
{
    internal static bool Once(Action action)
    {
        action();
        return true;
    }
}

/// <summary>
/// Таблица переходов состояний сервера: вместо россыпи if-проверок в каждом
/// методе — единая карта «операция → допустимые исходные состояния → цель».
/// Добавление нового состояния означает изменение одной таблицы, а не пяти методов.
/// </summary>
internal static class ServerStateMachine
{
    public static readonly IReadOnlyDictionary<ServerOperation, ServerState[]> AllowedFrom =
        new Dictionary<ServerOperation, ServerState[]>
        {
            [ServerOperation.Start] = [ServerState.Starting, ServerState.Stopped, ServerState.Paused],
            [ServerOperation.SoftStop] = [ServerState.Running, ServerState.Pausing],
            [ServerOperation.Pause] = [ServerState.Running],
            [ServerOperation.Resume] = [ServerState.Paused],
        };

    public static readonly IReadOnlyDictionary<ServerOperation, ServerState> TargetState =
        new Dictionary<ServerOperation, ServerState>
        {
            [ServerOperation.Start] = ServerState.Running,
            [ServerOperation.SoftStop] = ServerState.SoftStopping,
            [ServerOperation.Pause] = ServerState.Pausing,
            [ServerOperation.Resume] = ServerState.Running,
        };

    public static bool CanTransition(ServerOperation operation, ServerState current) =>
        AllowedFrom[operation].Contains(current);
}

/// <summary>
/// Многопоточный сервер игр: N воркеров-потоков, каждый обслуживает назначенные
/// ему игры-акторы. Игра всегда исполняется на одном потоке (thread-local scope
/// ставится явно перед каждым тиком), очереди команд остаются потокобезопасными,
/// поэтому игры не мешают друг другу и не блокируют HTTP-потоки.
/// </summary>
public sealed class GameServer
{
    private readonly IGameRouter _router;
    private readonly ConcurrentDictionary<string, GameBuildResult> _games = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _placements = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<int, WorkerLoop> _workers = new();
    private readonly ConcurrentDictionary<int, WorkerCommandQueue> _queues = new();
    private readonly WorkerQueueOptions _queueOptions;
    // Замки единственного исполнителя для игр без inbox: Handoff и TickGame
    // держат один и тот же замок, поэтому тик и перенос не пересекаются.
    private readonly ConcurrentDictionary<string, object> _executors = new(StringComparer.Ordinal);
    private Func<GameServer, GameBuildResult, string, GameBuildResult>? _restartFactory;
    private readonly IGameScheduler _scheduler;
    // Курсор кругового перезакрепления игр при уменьшении пула воркеров.
    private long _rebalanceCursor;
    private ServerState _state = ServerState.Starting;
    private readonly object _stateSync = new();
    internal IReadOnlyDictionary<string, MatchInbox> Inboxes { get; init; } =
        new Dictionary<string, MatchInbox>();

    public GameServer(IGameRouter router, IGameScheduler? scheduler = null, WorkerQueueOptions? queueOptions = null)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _scheduler = scheduler ?? new RoundRobinScheduler();
        _queueOptions = queueOptions ?? new WorkerQueueOptions();
        foreach (var workerId in Enumerable.Range(0, router.WorkerCount))
        {
            _workers[workerId] = new WorkerLoop(workerId, this);
            _queues[workerId] = new WorkerCommandQueue(_queueOptions);
        }
    }

    /// <summary>Планировщик порядка обхода игр воркером (конспект: «планировщик —
    /// определяет, какой игре отдать предпочтение»).</summary>
    internal IGameScheduler Scheduler => _scheduler;

    /// <summary>
    /// Фабрика пересоздания игры при restart: получает снапшот остановленной
    /// игры и обязана вернуть <b>новый</b> <see cref="GameBuildResult"/> (не
    /// запущенный). По умолчанию игра восстанавливается как есть.
    /// </summary>
    public void UseRestartFactory(Func<GameServer, GameBuildResult, string, GameBuildResult> factory)
    {
        _restartFactory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public ServerState State
    {
        get
        {
            lock (_stateSync)
            {
                return _state;
            }
        }
    }

    public IGameRouter Router => _router;

    /// <summary>Текущее число воркеров пула.</summary>
    public int WorkerCount => _workers.Count;

    /// <summary>Есть ли в пуле воркер с указанным номером.</summary>
    public bool HasWorker(int workerId) => _workers.ContainsKey(workerId);

    /// <summary>Снимок очереди воркера (глубина, ёмкость, счётчики, пик).</summary>
    public WorkerQueueSnapshot QueueSnapshot(int workerId)
    {
        var queue = _queues.GetValueOrDefault(workerId);
        return queue?.Snapshot()
            ?? new WorkerQueueSnapshot(0, _queueOptions.Capacity, 0, 0, 0, 0);
    }

    /// <summary>
    /// Резервирует слот в очереди воркера, обслуживающего игру. Переполненная
    /// очередь воркера отклоняет запрос до изменения состояния матча.
    /// </summary>
    public bool TryReserveCommandSlot(string gameId, out WorkerQueueTicket ticket, Action? barrier = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var workerId = _placements.GetValueOrDefault(gameId, -1);
        WorkerQueueTicket? reserved = null;
        try
        {
            reserved = _queues.GetValueOrDefault(workerId)?.Reserve(gameId, barrier);
        }
        catch (WorkerQueueFullException)
        {
            reserved = null;
        }

        ticket = reserved!;
        return reserved is not null;
    }

    /// <summary>Помещает зарезервированную команду в очередь воркера и будит его.</summary>
    public void CommitCommandSlot(string gameId, WorkerQueueTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ticket.Commit();
        var workerId = _placements.GetValueOrDefault(gameId, -1);
        _ = _workers.GetValueOrDefault(workerId) is { } worker &&
            Flow.Once(() => worker.Dispatch(gameId));
    }

    /// <summary>Ставит барьер миграции в очередь старого воркера игры.</summary>
    public bool TryEnqueueBarrier(string gameId, Action barrier)
    {
        ArgumentNullException.ThrowIfNull(barrier);
        var reserved = TryReserveCommandSlot(gameId, out var ticket, barrier);
        _ = reserved && Flow.Once(ticket.Commit);
        _ = reserved && Flow.Once(() => CommitDispatch(gameId));
        return reserved;
    }

    private void CommitDispatch(string gameId)
    {
        var workerId = _placements.GetValueOrDefault(gameId, -1);
        _ = _workers.GetValueOrDefault(workerId) is { } worker &&
            Flow.Once(() => worker.Dispatch(gameId));
    }

    internal bool TryTakeWork(int workerId, out WorkerWorkItem item)
    {
        var queue = _queues.GetValueOrDefault(workerId);
        item = null!;
        return queue is not null && queue.TryTake(out item);
    }

    /// <summary>Обрабатывает единицу работы: локальный тик/барьер или пропуск после переноса.</summary>
    internal bool HandleWork(int workerId, WorkerWorkItem work)
    {
        var placement = PlacementOf(work.GameId);
        return WorkHandlers[placement == workerId](this, workerId, work);
    }

    private static readonly IReadOnlyDictionary<bool, Func<GameServer, int, WorkerWorkItem, bool>> WorkHandlers =
        new Dictionary<bool, Func<GameServer, int, WorkerWorkItem, bool>>
        {
            [true] = (server, _, work) => server.HandleLocalWork(work),
            [false] = (_, _, work) =>
            {
                work.Ticket.Complete();
                return false;
            },
        };

    private bool HandleLocalWork(WorkerWorkItem work)
    {
        var executed = false;
        try
        {
            _ = work.Barrier is not null && Flow.Once(work.Barrier!);
            _ = work.Barrier is not null || Flow.Once(() => executed = TickWork(work.GameId));
        }
        finally
        {
            work.Ticket.Complete();
        }

        return executed;
    }

    private bool TickWork(string gameId)
    {
        var executed = false;
        var game = Find(gameId);
        _ = game is null || Flow.Once(() => executed = TickGame(game!).CommandExecuted);
        return executed;
    }

    /// <summary>
    /// Проверяет допустимость операции в текущем состоянии по таблице переходов
    /// и переводит сервер в целевое состояние под блокировкой.
    /// </summary>
    private void TransitionOrThrow(ServerOperation operation)
    {
        lock (_stateSync)
        {
            Require.That(ServerStateMachine.CanTransition(operation, _state),
                () => new InvalidOperationException(
                    $"Cannot {operation.ToString().ToLowerInvariant()} server in state {_state}."));
            _state = ServerStateMachine.TargetState[operation];
        }
    }

    public IReadOnlyCollection<string> GameIds => _games.Keys.ToArray();

    public int GameCount => _games.Count;

    /// <summary>Запускает воркеры и переводит сервер в Running.</summary>
    public void Start()
    {
        TransitionOrThrow(ServerOperation.Start);

        foreach (var worker in _workers.Values)
        {
            worker.EnsureStarted();
        }
    }

    /// <summary>Регистрирует игру и направляет её на воркер по маршруту.</summary>
    public void Attach(GameBuildResult game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var workerId = Math.Abs(_router.Route(game.Definition.Id)) % _workers.Count;
        _games[game.Definition.Id] = game;
        _placements[game.Definition.Id] = workerId;
        (_router as IMutableGameRouter)?.Assign(game.Definition.Id, workerId);
        MetricsRegistry.Register(game.Session.Metrics);

        // Работающий сервер сразу будит воркера игры.
        _ = State == ServerState.Running &&
            Flow.Once(() => _workers[workerId].Dispatch(game.Definition.Id));
    }

    /// <summary>Игра удаляется из реестра (после остановки/снятия).</summary>
    public bool Detach(string gameId)
    {
        var removed = _games.TryRemove(gameId, out var game);
        // Замок из _executors есть только у игр без inbox; TryRemove безопасен.
        _ = removed && _executors.TryRemove(gameId, out _);
        _ = removed && Flow.Once(() => (_router as IMutableGameRouter)?.Remove(gameId));
        return removed && (MetricsRegistry.Unregister(game!.Session.Metrics.SessionId)
            | _placements.TryRemove(gameId, out _));
    }

    /// <summary>
    /// Замок единственного исполнителя игры: у матчей с inbox это уже их Gate,
    /// у остальных игр — собственный замок из <see cref="_executors"/>.
    /// </summary>
    internal object ExecutorGate(string gameId) =>
        Inboxes.GetValueOrDefault(gameId)?.Gate ?? _executors.GetOrAdd(gameId, static _ => new object());

    /// <summary>Номер воркера, за которым закреплена игра; -1, если игра снята.</summary>
    public int PlacementOf(string gameId) => _placements.GetValueOrDefault(gameId, -1);

    /// <summary>
    /// Передача игры другому воркеру внутри работающего сервера: закрепляем её
    /// за целью под замком исполнителя (тик и перенос не пересекаются) и будим
    /// целевого воркера. Очередь команд не трогается — порядок сохраняется;
    /// источник пропускает игру по проверке закрепления, поэтому у игры в любой
    /// момент остаётся один исполнитель.
    /// </summary>
    public HandoffStatus Handoff(string gameId, int targetWorkerId)
    {
        var target = _workers.GetValueOrDefault(targetWorkerId);
        var source = _placements.GetValueOrDefault(gameId, -1);
        return HandoffWorkerRefusals[target is not null]
            ?? HandoffRunningRefusals[State == ServerState.Running]
            ?? HandoffPlacementRefusals[source >= 0]
            ?? HandoffSameRefusals[source == targetWorkerId]
            ?? Relocate(gameId, targetWorkerId, target!);
    }

    private static readonly IReadOnlyDictionary<bool, HandoffStatus?> HandoffWorkerRefusals =
        new Dictionary<bool, HandoffStatus?>
        {
            [true] = null,
            [false] = HandoffStatus.UnknownWorker,
        };

    private static readonly IReadOnlyDictionary<bool, HandoffStatus?> HandoffRunningRefusals =
        new Dictionary<bool, HandoffStatus?>
        {
            [true] = null,
            [false] = HandoffStatus.NotRunning,
        };

    private static readonly IReadOnlyDictionary<bool, HandoffStatus?> HandoffPlacementRefusals =
        new Dictionary<bool, HandoffStatus?>
        {
            [true] = null,
            [false] = HandoffStatus.NotFound,
        };

    private static readonly IReadOnlyDictionary<bool, HandoffStatus?> HandoffSameRefusals =
        new Dictionary<bool, HandoffStatus?>
        {
            [true] = HandoffStatus.SameWorker,
            [false] = null,
        };

    private HandoffStatus Relocate(string gameId, int targetWorkerId, WorkerLoop target)
    {
        HandoffStatus? refusal;
        lock (ExecutorGate(gameId))
        {
            // Повторная проверка под замком: игра могла быть снята или
            // уже перенесена, пока ждали завершения тика.
            var current = _placements.GetValueOrDefault(gameId, -1);
            refusal = HandoffPlacementRefusals[current >= 0]
                ?? HandoffSameRefusals[current == targetWorkerId];
            _ = refusal is not null || Flow.Once(() =>
            {
                _placements[gameId] = targetWorkerId;
                (_router as IMutableGameRouter)?.Assign(gameId, targetWorkerId);
            });
        }

        _ = refusal is not null || Flow.Once(() => target.Dispatch(gameId));
        return refusal ?? HandoffStatus.Moved;
    }

    public GameMetricsRegistry MetricsRegistry { get; } = new();

    public GameBuildResult? Find(string gameId) => _games.GetValueOrDefault(gameId);

    /// <summary>Мягкий stop: воркеры дорабатывают назначенные игры до опустошения очередей.</summary>
    public void SoftStop()
    {
        TransitionOrThrow(ServerOperation.SoftStop);

        foreach (var game in _games.Values)
        {
            // Матч закрывается через inbox; игры без inbox получают мягкий stop.
            var inbox = Inboxes.GetValueOrDefault(game.Definition.Id);
            _ = inbox is not null || game.World.Status != GameStatus.Running ||
                Flow.Once(game.Session.RequestSoftStop);
            inbox?.Close();
        }

        foreach (var worker in _workers.Values)
        {
            worker.RequestSoftStop();
        }

        foreach (var worker in _workers.Values)
        {
            worker.Join();
        }

        lock (_stateSync)
        {
            _state = ServerState.Stopped;
        }
    }

    /// <summary>Жёсткий stop: воркеры прерываются сразу, игры остаются как есть.</summary>
    public void StopNow()
    {
        bool wasStopped;
        lock (_stateSync)
        {
            wasStopped = _state == ServerState.Stopped;
            _state = ServerState.Stopped;
        }

        // Повторный StopNow воркеры не трогает: они уже остановлены.
        _ = wasStopped || Flow.Once(StopWorkers);
    }

    private void StopWorkers()
    {
        foreach (var worker in _workers.Values)
        {
            worker.RequestImmediateStop();
        }

        foreach (var worker in _workers.Values)
        {
            worker.Join();
        }
    }

    /// <summary>
    /// Пауза: воркеры прекращают брать новые команды, состояние игр сохраняется.
    /// Возобновление — <see cref="Resume"/>.
    /// </summary>
    public void Pause()
    {
        TransitionOrThrow(ServerOperation.Pause);

        // Сначала игры уходят в Paused: воркер видит не-Running игры и
        // завершается на следующем проходе, поэтому Join не ждёт таймаута.
        ApplyToGames(GameStatus.Running, static session => session.Pause());

        foreach (var worker in _workers.Values)
        {
            worker.RequestPause();
        }

        foreach (var worker in _workers.Values)
        {
            worker.Join();
        }

        lock (_stateSync)
        {
            _state = ServerState.Paused;
        }
    }

    public void Resume()
    {
        TransitionOrThrow(ServerOperation.Resume);

        ApplyToGames(GameStatus.Paused, static session => session.Resume());

        foreach (var worker in _workers.Values)
        {
            worker.EnsureStarted();
        }
    }

    private void ApplyToGames(GameStatus status, Action<GameSession> operation)
    {
        foreach (var game in _games.Values.Where(game => game.World.Status == status))
        {
            operation(game.Session);
        }
    }

    /// <summary>
    /// Перезапуск игры: остановленная/снятая в snapshot игра пересоздаётся через
    /// restart-factory (или как есть), восстанавливается из snapshot и снова
    /// прикрепляется к серверу.
    /// </summary>
    public GameBuildResult Restart(string gameId, GameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var previous = Find(gameId)
            ?? throw new KeyNotFoundException($"Game '{gameId}' is not attached to the server.");

        var replacement = _restartFactory?.Invoke(this, previous, gameId)
            ?? throw new InvalidOperationException(
                $"Restart factory is not configured; use {nameof(UseRestartFactory)} before restarting.");

        GameMigrator.Cold(snapshot, replacement);
        // Неинициализированная после Cold сессия стартует как новая.
        _ = replacement.Session.IsInitialized || Flow.Once(replacement.Session.Start);

        Detach(gameId);
        Attach(replacement);
        return replacement;
    }

    /// <summary>Снимки воркеров для наблюдаемости/дашборда.</summary>
    public IReadOnlyList<WorkerSnapshot> WorkerSnapshots() =>
        _workers.Values
            .OrderBy(worker => worker.Id)
            .Select(worker => worker.Snapshot())
            .ToArray();

    /// <summary>
    /// Масштабирование пула воркеров (конспект: «нужно увеличивать или
    /// уменьшать количество потоков»). При росте создаются недостающие воркеры;
    /// при уменьшении игры удаляемых воркеров перезакрепляются round-robin за
    /// выжившими безопасно — под замком исполнителя, с повторной проверкой
    /// закрепления (игру могли уже перенести или снять). Возвращает фактическое
    /// число воркеров.
    /// </summary>
    public int ScaleWorkers(int targetWorkerCount)
    {
        Require.That(targetWorkerCount > 0,
            () => new ArgumentOutOfRangeException(nameof(targetWorkerCount), "Target worker count must be positive."));

        (_router as IMutableGameRouter)?.Resize(targetWorkerCount);
        foreach (var workerId in Enumerable.Range(0, targetWorkerCount).Where(id => !_workers.ContainsKey(id)))
        {
            var worker = new WorkerLoop(workerId, this);
            _workers[workerId] = worker;
            _queues[workerId] = new WorkerCommandQueue(_queueOptions);
            _ = State == ServerState.Running && Flow.Once(worker.EnsureStarted);
        }

        // Игры, закреплённые за воркерами вне целевого пула (снимок: под замком
        // исполнителя закрепление перепроверяется для каждой игры).
        var doomedGames = _placements
            .Where(pair => pair.Value >= targetWorkerCount)
            .Select(pair => pair.Key)
            .ToArray();
        var survivors = _workers.Keys.Where(id => id < targetWorkerCount).ToArray();

        foreach (var gameId in doomedGames)
        {
            var movedTo = -1;
            lock (ExecutorGate(gameId))
            {
                // Повторная проверка под замком: игру могли уже перенести или
                // снять, пока ждали завершения тика прежнего владельца.
                _ = _placements.GetValueOrDefault(gameId, -1) < targetWorkerCount ||
                    Flow.Once(() => movedTo = _placements[gameId] = NextSurvivor(survivors));
            }

            _ = State == ServerState.Running && movedTo >= 0 &&
                Flow.Once(() => _workers[movedTo].Dispatch(gameId));
        }

        foreach (var workerId in _workers.Keys.Where(id => id >= targetWorkerCount).ToArray())
        {
            _ = _workers.TryRemove(workerId, out var worker) && worker is not null &&
                Flow.Once(worker.Shutdown);
            _ = _queues.TryRemove(workerId, out var queue) && queue is not null &&
                Flow.Once(queue.Abandon);
        }

        foreach (var pair in _placements)
        {
            (_router as IMutableGameRouter)?.Assign(pair.Key, pair.Value);
        }

        return _workers.Count;
    }

    /// <summary>Очередной выживший воркер для кругового перезакрепления.</summary>
    private int NextSurvivor(IReadOnlyList<int> survivors) =>
        (int)(Interlocked.Increment(ref _rebalanceCursor) % survivors.Count);

    /// <summary>
    /// Резервный исполнитель (конспект): перегруженные игры — с длиной очереди
    /// команд больше <paramref name="queueLimit"/> — переносятся на наименее
    /// загруженного воркера (минимум закреплённых игр, при равенстве — меньший
    /// id). Возвращает число реально перемещённых игр.
    /// </summary>
    public int RelocateOverloaded(int queueLimit)
    {
        Require.That(queueLimit >= 0,
            () => new ArgumentOutOfRangeException(nameof(queueLimit), "Queue limit must be non-negative."));

        var moved = 0;
        foreach (var gameId in _games.Values
            .Where(game => game.Session.Queue.Count > queueLimit)
            .Select(game => game.Definition.Id)
            .ToArray())
        {
            var target = _workers.Keys
                .OrderBy(id => _placements.Count(pair => pair.Value == id))
                .ThenBy(id => id)
                .First();
            var source = _placements.GetValueOrDefault(gameId, -1);
            _ = source == target ||
                Flow.Once(() => moved += Convert.ToInt32(Handoff(gameId, target) == HandoffStatus.Moved));
        }

        return moved;
    }

    /// <summary>Один ручной тик прикреплённой игры (HTTP/админ-операция).</summary>
    public TickResult Tick(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var game = Find(gameId)
            ?? throw new KeyNotFoundException($"Game '{gameId}' is not attached to the server.");
        return TickGame(game);
    }

    /// <summary>Один тик игры на текущем потоке с явной установкой scope.</summary>
    internal TickResult TickGame(GameBuildResult game)
    {
        lock (ExecutorGate(game.Definition.Id))
        {
            using (GameEngine.IoC.GameScopes.Enter(game.Scope))
            {
                var inbox = Inboxes.GetValueOrDefault(game.Definition.Id);
                // Список игр воркер получил до блокировки. За это время
                // Restart мог уже заменить сессию под тем же ID.
                TickResult? replaced = null;
                _ = inbox is not null && !ReferenceEquals(game, inbox.Game) &&
                    Flow.Once(() => replaced = new TickResult(CommandExecuted: false));
                return replaced ?? TickHeld(game, inbox);
            }
        }
    }

    private static TickResult TickHeld(GameBuildResult game, MatchInbox? inbox)
    {
        var result = game.Session.Tick();
        inbox?.Record(result);
        return result;
    }

    /// <summary>Игры, закреплённые за воркером (акторы этого потока).</summary>
    internal IReadOnlyList<GameBuildResult> GamesOfWorker(int workerId) =>
        _placements
            .Where(pair => pair.Value == workerId)
            .Select(pair => Find(pair.Key))
            .Where(game => game is not null)
            .Select(game => game!)
            .ToArray();

    /// <summary>
    /// Все игры воркера завершили обработку: нет ни Running (для мягкого stop),
    /// ни очередей с командами. Вызывается воркером.
    /// </summary>
    internal bool AllGamesQuiet(int workerId)
    {
        var games = GamesOfWorker(workerId);
        return games.Count == 0 ||
            games.All(game => game.World.Status != GameStatus.Running);
    }

    /// <summary>Есть ли у игр воркера работа в очередях (для мягкого stop).</summary>
    internal bool QueueHasWork(int workerId) =>
        GamesOfWorker(workerId).Any(game => game.Session.Queue.Count > 0);

    private sealed class WorkerLoop(int id, GameServer owner)
    {
        private readonly object _sync = new();
        private readonly ManualResetEventSlim _wake = new(false);
        private Thread? _thread;
        private long _completedCycles;
        private long _dispatchedGamesLong;
        private string? _currentGameId;
        private WorkerStopReason _stopReason = WorkerStopReason.None;

        public int Id => id;

        public void EnsureStarted()
        {
            lock (_sync)
            {
                _wake.Set();
                // Повторный вызов не создаёт второй поток.
                _ = _thread?.IsAlive == true || RestartThread();
            }
        }

        private bool RestartThread()
        {
            _stopReason = WorkerStopReason.None;
            _thread = new Thread(Loop)
            {
                IsBackground = true,
                Name = $"game-worker-{id}"
            };
            _thread.Start();
            return true;
        }

        /// <summary>Пробуждает воркер: он тикает назначенные ему игры.</summary>
        public void Dispatch(string gameId)
        {
            Interlocked.Increment(ref _dispatchedGamesLong);
            _wake.Set();
        }

        public void RequestSoftStop()
        {
            lock (_sync)
            {
                // Повторный мягкий stop не понижает уже выставленную причину.
                _ = _stopReason == WorkerStopReason.None &&
                    Flow.Once(() => _stopReason = WorkerStopReason.Soft);
            }

            _wake.Set();
        }

        public void RequestImmediateStop()
        {
            lock (_sync)
            {
                _stopReason = WorkerStopReason.Immediate;
            }

            _wake.Set();
        }

        public void RequestPause() => RequestSoftStop();

        /// <summary>
        /// Остановка воркера при уменьшении пула: немедленный запрос остановки и
        /// ожидание завершения текущего тика (замок исполнителя уже отпущен).
        /// </summary>
        public void Shutdown()
        {
            RequestImmediateStop();
            Join();
        }

        public void Join()
        {
            var thread = _thread;
            // Живой поток ждём с таймаутом; незапущенный или завершённый уже свободен.
            _ = thread is not { IsAlive: true } || AwaitExit(thread);
        }

        private static bool AwaitExit(Thread thread)
        {
            thread.Join(TimeSpan.FromSeconds(30));
            return true;
        }

        public WorkerSnapshot Snapshot()
        {
            var dispatched = Interlocked.Read(ref _dispatchedGamesLong);
            var queue = owner.QueueSnapshot(id);
            return new WorkerSnapshot(
                id,
                IsBusy: _currentGameId is not null,
                (int)dispatched,
                Interlocked.Read(ref _completedCycles),
                _currentGameId)
            {
                QueueDepth = queue.Depth,
                QueueCapacity = queue.Capacity,
                QueueEnqueued = queue.Enqueued,
                QueueRejected = queue.Rejected,
                QueuePeakDepth = queue.PeakDepth,
            };
        }

        private void Loop()
        {
            while (!ShouldExit(out var executedAny))
            {
                // Нет выполненных команд — ждём пробуждения или таймаута.
                _ = executedAny || SleepIdle();
            }
        }

        private bool ShouldExit(out bool executedAny)
        {
            WorkerStopReason reason;
            lock (_sync)
            {
                reason = _stopReason;
            }

            // Немедленный stop, рабочий такт или проверка тихого выхода —
            // единая булева цепочка вместо россыпи if-сторожей.
            executedAny = false;
            return reason == WorkerStopReason.Immediate ||
                ProcessPending(out executedAny) ||
                StopRequested();
        }

        /// <summary>
        /// Обрабатывает очередь воркера до опустошения; если очередь пуста,
        /// делает резервный обход закреплённых игр (для команд, поставленных
        /// в игровую очередь напрямую).
        /// </summary>
        private bool ProcessPending(out bool executedAny)
        {
            executedAny = false;
            var queued = false;
            while (owner.TryTakeWork(id, out var work))
            {
                queued = true;
                executedAny |= owner.HandleWork(id, work);
            }

            var fallbackExecuted = false;
            var stopped = false;
            _ = queued || Flow.Once(() => stopped = TickOwnedGames(out fallbackExecuted));
            executedAny |= fallbackExecuted;
            return stopped;
        }

        /// <summary>Один проход: все игры этого воркера, по одному тику каждая.
        /// Возвращает true, когда воркер должен завершиться.</summary>
        private bool TickOwnedGames(out bool executedAny)
        {
            executedAny = false;
            // Игра могла быть передана другому воркеру после того, как
            // список был снят: её тикает новый владелец, не мы. Порядок обхода
            // задаёт планировщик (round-robin: ни одна игра не голодает).
            var games = owner.Scheduler.Order(id, owner.GamesOfWorker(id)).Where(game =>
                owner.PlacementOf(game.Definition.Id) == id &&
                game.World.Status == GameStatus.Running).ToList();
            var processed = 0;
            foreach (var game in games.TakeWhile(_ => owner.State != ServerState.Stopped))
            {
                processed++;
                _currentGameId = game.Definition.Id;
                try
                {
                    var result = owner.TickGame(game);
                    Interlocked.Increment(ref _completedCycles);
                    executedAny |= result.CommandExecuted;
                }
                finally
                {
                    _currentGameId = null;
                }
            }

            return processed < games.Count;
        }

        // Мягкий stop: выходим, когда ни одна игра воркера не Running —
        // сессия сама завершает soft stop на тике с пустой очередью.
        private bool StopRequested()
        {
            lock (_sync)
            {
                return _stopReason is WorkerStopReason.Immediate ||
                    (_stopReason == WorkerStopReason.Soft && owner.AllGamesQuiet(id));
            }
        }

        private bool SleepIdle()
        {
            _wake.Wait(TimeSpan.FromMilliseconds(15));
            _wake.Reset();
            return true;
        }
    }
}
