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
    NotRunning = 4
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
    // Замки единственного исполнителя для игр без inbox: Handoff и TickGame
    // держат один и тот же замок, поэтому тик и перенос не пересекаются.
    private readonly ConcurrentDictionary<string, object> _executors = new(StringComparer.Ordinal);
    private Func<GameServer, GameBuildResult, string, GameBuildResult>? _restartFactory;
    private ServerState _state = ServerState.Starting;
    private readonly object _stateSync = new();
    internal IReadOnlyDictionary<string, MatchInbox> Inboxes { get; init; } =
        new Dictionary<string, MatchInbox>();

    public GameServer(IGameRouter router)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        if (router.WorkerCount > 0)
        {
            foreach (var workerId in Enumerable.Range(0, router.WorkerCount))
            {
                _workers[workerId] = new WorkerLoop(workerId, this);
            }
        }
    }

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

    /// <summary>
    /// Проверяет допустимость операции в текущем состоянии по таблице переходов
    /// и переводит сервер в целевое состояние под блокировкой.
    /// </summary>
    private void TransitionOrThrow(ServerOperation operation)
    {
        lock (_stateSync)
        {
            if (!ServerStateMachine.CanTransition(operation, _state))
            {
                throw new InvalidOperationException($"Cannot {operation.ToString().ToLowerInvariant()} server in state {_state}.");
            }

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
        var workerId = _router.Route(game.Definition.Id);
        _games[game.Definition.Id] = game;
        _placements[game.Definition.Id] = workerId;
        MetricsRegistry.Register(game.Session.Metrics);

        if (State == ServerState.Running)
        {
            _workers[workerId].Dispatch(game.Definition.Id);
        }
    }

    /// <summary>Игра удаляется из реестра (после остановки/снятия).</summary>
    public bool Detach(string gameId)
    {
        if (!_games.TryRemove(gameId, out var removed))
        {
            return false;
        }

        var cleaned = MetricsRegistry.Unregister(removed.Session.Metrics.SessionId) | _placements.TryRemove(gameId, out _);
        // Замок из _executors есть только у игр без inbox; TryRemove безопасен.
        _executors.TryRemove(gameId, out _);
        return cleaned;
    }

    /// <summary>
    /// Замок единственного исполнителя игры: у матчей с inbox это уже их Gate,
    /// у остальных игр — собственный замок из <see cref="_executors"/>.
    /// </summary>
    internal object ExecutorGate(string gameId) =>
        Inboxes.TryGetValue(gameId, out var inbox) ? inbox.Gate : _executors.GetOrAdd(gameId, static _ => new object());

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
        if (!_workers.ContainsKey(targetWorkerId))
        {
            return HandoffStatus.UnknownWorker;
        }

        if (State != ServerState.Running)
        {
            return HandoffStatus.NotRunning;
        }

        if (!_placements.TryGetValue(gameId, out var source))
        {
            return HandoffStatus.NotFound;
        }

        if (source == targetWorkerId)
        {
            return HandoffStatus.SameWorker;
        }

        var target = _workers[targetWorkerId];
        lock (ExecutorGate(gameId))
        {
            // Повторная проверка под замком: игра могла быть снята или
            // уже перенесена, пока ждали завершения тика.
            if (!_placements.TryGetValue(gameId, out var current))
            {
                return HandoffStatus.NotFound;
            }

            if (current == targetWorkerId)
            {
                return HandoffStatus.SameWorker;
            }

            _placements[gameId] = targetWorkerId;
        }

        target.Dispatch(gameId);
        return HandoffStatus.Moved;
    }

    public GameMetricsRegistry MetricsRegistry { get; } = new();

    public GameBuildResult? Find(string gameId) =>
        _games.TryGetValue(gameId, out var game) ? game : null;

    /// <summary>Мягкий stop: воркеры дорабатывают назначенные игры до опустошения очередей.</summary>
    public void SoftStop()
    {
        TransitionOrThrow(ServerOperation.SoftStop);

        foreach (var game in _games.Values)
        {
            if (Inboxes.TryGetValue(game.Definition.Id, out var inbox))
            {
                inbox.Close();
            }
            else if (game.World.Status == GameStatus.Running)
            {
                game.Session.RequestSoftStop();
            }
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
        lock (_stateSync)
        {
            if (_state == ServerState.Stopped)
            {
                return;
            }

            _state = ServerState.Stopped;
        }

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
        foreach (var game in _games.Values)
        {
            if (game.World.Status == status)
            {
                operation(game.Session);
            }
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
        if (!replacement.Session.IsInitialized)
        {
            replacement.Session.Start();
        }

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

    /// <summary>Один тик игры на текущем потоке с явной установкой scope.</summary>
    internal TickResult TickGame(GameBuildResult game)
    {
        lock (ExecutorGate(game.Definition.Id))
        {
            using (GameEngine.IoC.GameScopes.Enter(game.Scope))
            {
                if (Inboxes.TryGetValue(game.Definition.Id, out var inbox))
                {
                    // Список игр воркер получил до блокировки. За это время
                    // Restart мог уже заменить сессию под тем же ID.
                    if (!ReferenceEquals(game, inbox.Game))
                    {
                        return new TickResult(CommandExecuted: false);
                    }

                    var result = game.Session.Tick();
                    inbox.Record(result);
                    return result;
                }

                return game.Session.Tick();
            }
        }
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
                if (_thread is not null && _thread.IsAlive)
                {
                    _wake.Set();
                    return;
                }

                _stopReason = WorkerStopReason.None;
                _wake.Set();
                _thread = new Thread(Loop)
                {
                    IsBackground = true,
                    Name = $"game-worker-{id}"
                };
                _thread.Start();
            }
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
                if (_stopReason == WorkerStopReason.None)
                {
                    _stopReason = WorkerStopReason.Soft;
                }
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

        public void Join()
        {
            var thread = _thread;
            if (thread is not null && thread.IsAlive)
            {
                thread.Join(TimeSpan.FromSeconds(30));
            }
        }

        public WorkerSnapshot Snapshot()
        {
            var dispatched = Interlocked.Read(ref _dispatchedGamesLong);
            return new WorkerSnapshot(
                id,
                IsBusy: _currentGameId is not null,
                (int)dispatched,
                Interlocked.Read(ref _completedCycles),
                _currentGameId);
        }

        private void Loop()
        {
            while (true)
            {
                WorkerStopReason reason;
                lock (_sync)
                {
                    reason = _stopReason;
                }

                if (reason == WorkerStopReason.Immediate)
                {
                    return;
                }

                // Один проход: все игры этого воркера, по одному тику каждая.
                var games = owner.GamesOfWorker(id);
                var executedAny = false;
                foreach (var game in games)
                {
                    if (owner.State == ServerState.Stopped)
                    {
                        return;
                    }

                    // Игра могла быть передана другому воркеру после того, как
                    // список был снят: её тикает новый владелец, не мы.
                    if (owner.PlacementOf(game.Definition.Id) != id)
                    {
                        continue;
                    }

                    if (game.World.Status != GameStatus.Running)
                    {
                        continue;
                    }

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

                lock (_sync)
                {
                    if (_stopReason == WorkerStopReason.Immediate)
                    {
                        return;
                    }

                    // Мягкий stop: выходим, когда ни одна игра воркера не Running —
                    // сессия сама завершает soft stop на тике с пустой очередью.
                    if (_stopReason == WorkerStopReason.Soft && owner.AllGamesQuiet(id))
                    {
                        return;
                    }
                }

                if (!executedAny)
                {
                    _wake.Wait(TimeSpan.FromMilliseconds(15));
                    _wake.Reset();
                }
            }
        }
    }
}
