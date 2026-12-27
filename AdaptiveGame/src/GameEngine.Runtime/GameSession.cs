using System.Runtime.ExceptionServices;
using GameEngine.Abstractions;
using GameEngine.Commands;
using GameEngine.IoC;

namespace GameEngine.Runtime;

public sealed record TickResult(
    bool CommandExecuted,
    CommandEnvelope? Envelope = null,
    Exception? Error = null);

/// <summary>Исполнение одной игры в отдельном scope.</summary>
public sealed class GameSession
{
    private readonly ICommand _initializationCommand;
    private readonly CommandQueue _queue;
    private readonly GameMetricsRegistry? _metricsRegistry;
    private readonly RuleEngine _ruleEngine;
    private readonly IExceptionHandler? _exceptionHandler;
    private bool _initialized;
    private bool _softStopRequested;
    private Timer? _autoTickTimer;

    // Стратегия реакции на решение обработчика исключений: вместо цепочки if
    // по значениям ExceptionHandlingAction — словарь action → обработчик.
    private static readonly IReadOnlyDictionary<ExceptionHandlingAction, Func<GameSession, CommandEnvelope, Exception, TickResult?>> FailureActions =
        new Dictionary<ExceptionHandlingAction, Func<GameSession, CommandEnvelope, Exception, TickResult?>>
        {
            // «Записать в журнал и продолжить»: сбой фиксируется, исполнение
            // игры не прерывается.
            [ExceptionHandlingAction.LogAndDrop] = (session, envelope, exception) => session.LogAndDrop(envelope, exception),

            // Retry отрабатывает catch-фильтром: сюда решение не доходит.
            [ExceptionHandlingAction.Retry] = (_, _, _) => null,

            // Escalate: проброс исходного исключения с сохранением стека.
            [ExceptionHandlingAction.Escalate] = (_, _, exception) => Rethrow(exception),
        };

    /// <summary>Проброс без обёртки: стек исходного исключения сохраняется.</summary>
    private static TickResult? Rethrow(Exception exception)
    {
        ExceptionDispatchInfo.Capture(exception).Throw();
        return null;
    }

    // Решение обработчика вычисляется один раз на каждое (исключение, попытку):
    // catch-фильтр Retry и catch-блок читают один кеш, поэтому Decide вызывается
    // однократно.
    private Exception? _decidedException;
    private int _decidedAttempt = -1;
    private ExceptionHandlingAction _decidedAction;

    private bool TryDecide(
        Exception exception,
        string commandKey,
        int attempt,
        out ExceptionHandlingAction decision)
    {
        // Кеш переопределяется только для новой пары (исключение, попытка).
        Decisions[_decidedException == exception && _decidedAttempt == attempt](
            this, exception, commandKey, attempt);

        decision = _decidedAction;
        return true;
    }

    /// <summary>
    /// Решение обработчика вычисляется один раз на каждое (исключение, попытку):
    /// catch-фильтр Retry и catch-блок читают один кеш, поэтому Decide
    /// вызывается однократно.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession, Exception, string, int>> Decisions =
        new Dictionary<bool, Action<GameSession, Exception, string, int>>
        {
            // Кеш актуален: та же пара (исключение, попытка) — Decide не вызывается второй раз.
            [true] = (_, _, _, _) => { },

            // Новая пара: решение перезапрашивается у обработчика, escalate — по умолчанию.
            [false] = (session, exception, commandKey, attempt) =>
            {
                session._decidedException = exception;
                session._decidedAttempt = attempt;
                session._decidedAction = session._exceptionHandler?.Decide(
                    new FailedCommandView(commandKey), exception, attempt)
                    ?? ExceptionHandlingAction.Escalate;
            },
        };

    /// <summary>Мягкий stop завершается на опустевшей очереди.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession>> SoftStopDrain =
        new Dictionary<bool, Action<GameSession>>
        {
            [true] = session => session.CompleteSoftStop(),
            [false] = _ => { },
        };

    /// <summary>Исполненная команда учитывается как принятая в очередь.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession>> EnqueueAccounting =
        new Dictionary<bool, Action<GameSession>>
        {
            [true] = session => session.Metrics.OnCommandEnqueued(),
            [false] = session => session.Metrics.OnCommandRejected(),
        };

    /// <summary>При атомарном шаге команда выполняется внутри буфера событий.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Func<ICommand>, ICommand>> StepStrategies =
        new Dictionary<bool, Func<Func<ICommand>, ICommand>>
        {
            // Прямой шаг (буфера нет): команда резолвится и выполняется немедленно.
            [true] = resolve => resolve(),
            // Отложенный шаг: резолв вызывается уже внутри выполняемой команды,
            // то есть внутри WorldTransactionCommand — фабрика участвует в откате.
            [false] = resolve => new DelegateCommand(() => resolve().Execute()),
        };

    /// <summary>
    /// Транзакционный шаг оборачивает «команда + правила» в декоратор, прямой
    /// шаг выполняет команду как есть.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Func<GameSession, ICommand, CommandEnvelope, Action>> RuleSteps =
        new Dictionary<bool, Func<GameSession, ICommand, CommandEnvelope, Action>>
        {
            [true] = (session, command, envelope) => () => new WorldTransactionCommand(
                session.World,
                command,
                session.Queue,
                session.CreateRuleContext(envelope, session.StepEvents ?? session.Events),
                session.Rules.Rules).Execute(),
            [false] = (_, command, _) => command.Execute,
        };

    /// <summary>Правила применяются после шага только вне транзакционного режима.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<GameSession, CommandEnvelope, TickResult?>> PostStepRules =
        new Dictionary<bool, Func<GameSession, CommandEnvelope, TickResult?>>
        {
            // null — правила уже применены декоратором внутри шага.
            [true] = (_, _) => null,
            [false] = (session, envelope) => session.ApplyRules(envelope),
        };

    /// <summary>Финальный статус мира — только учёт, без публикации событий.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession>> StopPaths =
        new Dictionary<bool, Action<GameSession>>
        {
            [true] = session =>
            {
                var state = (IGameState)session.World;
                session.Metrics.SetStatus(state.Status);
                session._metricsRegistry?.Unregister(session.Metrics.SessionId);
            },
            [false] = session =>
            {
                session.World.Status = GameStatus.Stopped;
                session.Metrics.SetStatus(session.World.Status);
                session.Metrics.SetQueueCount(session.Queue.Count);
                session._metricsRegistry?.Unregister(session.Metrics.SessionId);
                session.Events.Publish(new GameEvent(
                    "GameStopped",
                    $"Game '{session.Definition.Id}' stopped; snapshot can restore it later."));
            },
        };

    public GameSession(
        GameDefinition definition,
        IGameWorld world,
        IScope scope,
        IAdapterFactory adapters,
        IGameEventSink events,
        ICommand initializationCommand,
        int maxQueueSize = 1024,
        GameMetricsRegistry? metricsRegistry = null,
        IEnumerable<IGameRule>? rules = null,
        bool transactionalRules = false,
        IExceptionHandler? exceptionHandler = null)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        World = world ?? throw new ArgumentNullException(nameof(world));
        Scope = scope ?? throw new ArgumentNullException(nameof(scope));
        Adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        Events = events ?? throw new ArgumentNullException(nameof(events));
        _initializationCommand = initializationCommand
            ?? throw new ArgumentNullException(nameof(initializationCommand));
        _queue = new CommandQueue(maxQueueSize);
        _metricsRegistry = metricsRegistry;
        _ruleEngine = new RuleEngine(rules);
        _exceptionHandler = exceptionHandler;
        IsTransactionalRules = transactionalRules;
        Metrics = new GameMetrics(
            definition.Id,
            Guid.NewGuid().ToString("N"),
            scope.Id,
            world.Status);
        _metricsRegistry?.Register(Metrics);
    }

    public GameDefinition Definition { get; }

    public IGameWorld World { get; }

    public IScope Scope { get; }

    public IAdapterFactory Adapters { get; }

    public IGameEventSink Events { get; }

    internal StepEventSink? StepEvents { get; init; }

    public GameMetrics Metrics { get; }

    public bool IsInitialized => _initialized;

    /// <summary>
    /// Запрошен мягкий stop: команды продолжают приниматься, пока очередь не
    /// опустеет; после этого игра переходит в <see cref="GameStatus.Stopped"/>.
    /// Полный <see cref="GameStatus.Stopped"/> отклоняет команды сразу.
    /// </summary>
    public bool IsSoftStopRequested => _softStopRequested;

    /// <summary>
    /// Включает транзакционный режим (находки №7/№12): <see cref="Tick"/> оборачивает
    /// «команда + правила» в <see cref="WorldTransactionCommand"/>, поэтому ошибка
    /// правила возвращает мир и очередь к состоянию до тика. По умолчанию режим
    /// выключен, и сохраняется задокументированный контракт: команда остаётся
    /// применённой, tick не увеличивается, публикуется <c>RuleFailed</c>.
    /// Включается через <see cref="GameBuilder.WithTransactionalRules"/>.
    /// </summary>
    public bool IsTransactionalRules { get; }

    public RuleEngine Rules => _ruleEngine;

    public CommandQueue Queue => _queue;

    public void Start()
    {
        switch (true)
        {
            case var _ when _initialized && World.Status == GameStatus.Paused:
                Resume();
                return;

            case var _ when _initialized:
                throw new InvalidOperationException(
                    $"Game session is already initialized (status={World.Status}). " +
                    "Use Resume for a paused game or restore a snapshot explicitly.");

            case var _ when World.Status is not (GameStatus.Created or GameStatus.Lobby):
                throw new InvalidOperationException(
                    $"Cannot start a session with status {World.Status}.");
        }

        new InSeparateScopeCommand(Scope, _initializationCommand).Execute();
        _initialized = true;
        Metrics.SetStatus(World.Status);
    }

    public void Pause()
    {
        EnsureStatus(GameStatus.Running, "pause");
        World.Status = GameStatus.Paused;
        Metrics.SetStatus(World.Status);
        Events.Publish(new GameEvent(
            "GamePaused",
            $"Game '{Definition.Id}' paused."));
    }

    public void Resume()
    {
        EnsureStatus(GameStatus.Paused, "resume");
        World.Status = GameStatus.Running;
        Metrics.SetStatus(World.Status);
        Events.Publish(new GameEvent(
            "GameResumed",
            $"Game '{Definition.Id}' resumed."));
    }

    /// <summary>
    /// Останавливает игру. Остановленная сессия больше не является активной игрой,
    /// поэтому она снимается с учёта в <see cref="GameMetricsRegistry"/>: её нет
    /// ни в <see cref="GameMetricsRegistry.Snapshot"/>, ни в
    /// <see cref="GameMetricsRegistry.Find"/> (находка №17 в docs/solid-review.md).
    /// Состояние мира и очередь при этом сохраняются: снимок по-прежнему можно
    /// снять и восстановить.
    /// </summary>
    public void Stop()
    {
        // Остановленная сессия не тикает: периодический источник останавливается
        // вместе с игрой.
        DisableAutoTick();
        StopPaths[((IGameState)World).IsFinished](this);
    }

    /// <summary>
    /// Мягкий stop: новые команды принимаются до опустошения очереди. Когда
    /// очередь пуста, игра переводится в <see cref="GameStatus.Stopped"/>,
    /// публикуется <c>GameSoftStopped</c>; snapshot можно снять как обычно.
    /// </summary>
    public void RequestSoftStop()
    {
        Require.That(
            World.Status == GameStatus.Running,
            () => new InvalidOperationException(
                $"Cannot soft-stop game '{Definition.Id}' with status {World.Status}; " +
                $"expected {GameStatus.Running}."));

        _softStopRequested = true;
        Events.Publish(new GameEvent(
            "SoftStopRequested",
            $"Game '{Definition.Id}' will stop after the queue is drained.",
            new Dictionary<string, object?> { ["gameId"] = Definition.Id }));
    }

    /// <summary>
    /// Авто-тик включён: периодический источник сам ставит команду тика в
    /// игровую очередь, воркер исполняет её как обычную команду.
    /// </summary>
    public bool IsAutoTickEnabled { get; private set; }

    /// <summary>
    /// Включает авто-тик (конспект: команда тика сама ставит себя в очередь):
    /// таймер с периодом <paramref name="interval"/> ставит в обычную игровую
    /// очередь маркер-команду <c>Engine.AutoTick</c> с фиксированным ключом
    /// идемпотентности. Воркер исполняет её как обычную команду — правила
    /// выполняются, tick увеличивается; пока команда ждёт в очереди, следующий
    /// тик отклоняется очередью как дубликат, поэтому нагромождение тиков
    /// невозможно.
    /// <para>
    /// Авто-тик имеет смысл только для запущенной сессии: постановка команды
    /// проходит только в статусе <see cref="GameStatus.Running"/>, на паузе и
    /// после остановки попытки постановки отклоняются (результат постановки
    /// игнорируется). Остановленный через <see cref="Stop"/> таймер
    /// останавливается вместе с сессией.
    /// </para>
    /// </summary>
    public void EnableAutoTick(TimeSpan interval)
    {
        Require.That(
            interval > TimeSpan.Zero,
            () => new ArgumentOutOfRangeException(
                nameof(interval), "Auto tick interval must be positive."));
        Require.That(
            _initialized,
            () => new InvalidOperationException(
                $"Cannot enable auto tick for game '{Definition.Id}' before it is started; " +
                "call Start first."));
        Require.That(
            !IsAutoTickEnabled,
            () => new InvalidOperationException(
                $"Auto tick is already enabled for game '{Definition.Id}'."));

        // Маркер-команда живёт в scope сессии, как и прикладные capability:
        // Tick резолвит команду из scope по ключу envelope-а. Повторное
        // включение (идемпотентный HTTP-эндпоинт) регистрирует ключ один раз.
        _ = Scope.RegistrationKeys.Contains(AutoTickCommandKey, StringComparer.Ordinal)
            || Flow.Once(() => Scope.Register(AutoTickCommandKey, _ => new AutoTickCommand()));
        IsAutoTickEnabled = true;
        _autoTickTimer = new Timer(
            _ => AutoTickEnqueues[IsAutoTickEnabled](this),
            state: null,
            dueTime: interval,
            period: interval);
    }

    /// <summary>
    /// Останавливает периодический источник авто-тика. Повторный вызов, как и
    /// вызов для сессии без авто-тика, безопасен: останавливать нечего.
    /// </summary>
    public void DisableAutoTick()
    {
        // Флаг сбрасывается до dispose: callback, уже начавший выполняться в
        // другом потоке, увидит false и не поставит команду.
        IsAutoTickEnabled = false;
        AutoTickDisposals[_autoTickTimer is not null](this);
    }

    public EnqueueResult Enqueue(
        string commandKey,
        IReadOnlyDictionary<string, object?> arguments,
        string? idempotencyKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandKey);

        // Не Running принимает только факт попытки: команда отклонена.
        return EnqueuePaths[World.Status == GameStatus.Running](this, commandKey, arguments, idempotencyKey);
    }

    /// <summary>Команда принимается только в Running: иначе учитывается как отклонённая попытка.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<GameSession, string, IReadOnlyDictionary<string, object?>, string?, EnqueueResult>> EnqueuePaths =
        new Dictionary<bool, Func<GameSession, string, IReadOnlyDictionary<string, object?>, string?, EnqueueResult>>
        {
            // Running: команда ставится в очередь; учёт — по факту приёма.
            [true] = (session, commandKey, arguments, idempotencyKey) =>
            {
                var result = session._queue.Enqueue(
                    session.Scope.Id, commandKey, arguments, idempotencyKey);
                session.Metrics.SetQueueCount(session._queue.Count);
                EnqueueAccounting[result.Accepted](session);
                return result;
            },

            // Не Running: команда отклонена, в очередь не попадает.
            [false] = (session, _, _, _) =>
            {
                session.Metrics.OnCommandRejected();
                session.Metrics.SetQueueCount(session._queue.Count);
                return EnqueueResult.Rejected(
                    EnqueueStatus.RejectedNotRunning,
                    $"Game status is {session.World.Status}; commands are accepted only while running.");
            },
        };

    public TickResult Tick()
    {
        CommandEnvelope envelope = null!;
        switch (true)
        {
            // Не Running принимает только факт попытки: тика нет.
            case var _ when World.Status != GameStatus.Running:
                Metrics.SetStatus(World.Status);
                Metrics.SetQueueCount(_queue.Count);
                return new TickResult(CommandExecuted: false);

            // Попытка извлечения команды происходит один раз: guard-выражение
            // выполняется только после проверки статуса.
            case var _ when !_queue.TryDequeue(out envelope):
                Metrics.SetQueueCount(_queue.Count);
                SoftStopDrain[_softStopRequested](this);
                return new TickResult(CommandExecuted: false);
        }

        Metrics.SetQueueCount(_queue.Count);

        // Ключ идемпотентности авто-тика освобождается при извлечении: окно
        // дедупликации защищает от накопления ожидающих тиков, но исполненный
        // тик освобождает место следующему периодическому. Прикладные команды
        // работают в окне как прежде.
        AutoTickKeyReleases[envelope.CommandKey == AutoTickCommandKey](this);

        // Обработчик исключений (конспект: ExceptionHandler): стратегия решает,
        // повторять команду, записать в журнал или пробросить наверх.
        var attempt = 1;
        InMemoryGameEventSink? pending;
        while (true)
        {
            pending = StepEvents?.Begin();
            try
            {
                using (GameScopes.Enter(Scope))
                {
                    // Аргументы связываются по объявленным именам параметров команды,
                    // а не по порядку ключей словаря: порядок ключей JSON не значим.
                    // Если capability не объявила имена, поведение прежнее.
                    // Кроме прикладных capability распознаются внутренние
                    // capability движка (маркер авто-тика), не публикуемые в
                    // описании игры.
                    var capability = Definition.Capabilities.FirstOrDefault(candidate =>
                        string.Equals(candidate.Key, envelope.CommandKey, StringComparison.Ordinal))
                        ?? InternalCapabilities.GetValueOrDefault(envelope.CommandKey)
                        ?? throw new CommandRejectedException($"Unknown capability '{envelope.CommandKey}'.");

                    ICommand ResolveCommand() =>
                        Scope.Resolve(envelope.CommandKey, envelope.ToArguments(capability.ParameterNames))
                            as ICommand ?? throw new InvalidOperationException(
                                $"Dependency '{envelope.CommandKey}' did not resolve to {nameof(ICommand)}.");

                    // При атомарном шаге фабрика тоже может изменить мир.
                    // Вызываем её после снимка, внутри WorldTransactionCommand.
                    var command = StepStrategies[pending is null](ResolveCommand);

                    RuleSteps[IsTransactionalRules](this, command, envelope)();
                }

                break;
            }
            catch (CommandRejectedException exception)
            {
                // Отказ действия — нормальный контракт, а не сбой: через
                // ExceptionHandler не проходит. Обработка прежняя: метрика
                // Rejected, публикуется ActionRejected.
                Metrics.OnCommandRejected();
                Metrics.SetStatus(World.Status);
                new RejectActionCommand(Events, envelope.CommandKey, exception.Message).Execute();
                return new TickResult(CommandExecuted: true, envelope, exception);
            }
            catch (GameRuleException exception) when (IsTransactionalRules)
            {
                // Ошибка правила в транзакционном режиме: мир и очередь уже
                // откачены декоратором, публикуется RuleFailed.
                return ReportRuleFailure(envelope, exception);
            }
            catch (Exception exception) when (TryDecide(exception, envelope.CommandKey, attempt, out var retryDecision)
                && retryDecision == ExceptionHandlingAction.Retry)
            {
                attempt++;
                continue;
            }
            catch (Exception exception)
            {
                // Решение уже вычислено фильтром выше: Decide вызван однократно.
                TryDecide(exception, envelope.CommandKey, attempt, out var decision);
                return FailureActions[decision](this, envelope, exception)!;
            }
            finally
            {
                StepEvents?.End();
            }
        }

        // Отказ действия уже обработан в цикле: здесь только успешный путь.
        World.Sequence = envelope.Sequence;

        // В транзакционном режиме правила применяются декоратором шага; иначе
        // они применяются здесь, и ошибка правила уходит в отчёт без отката.
        var ruleFailure = PostStepRules[IsTransactionalRules](this, envelope);
        return ruleFailure ?? ExecuteStepTail(envelope, pending);
    }

    private TickResult? ApplyRules(CommandEnvelope envelope)
    {
        try
        {
            _ruleEngine.Apply(CreateRuleContext(envelope, Events));
            return null;
        }
        catch (GameRuleException exception)
        {
            return ReportRuleFailure(envelope, exception);
        }
    }

    // Учёт команды: исполненной она считается только теперь — когда
    // доведена до конца вместе с правилами. Ошибка правила уходит в
    // ReportRuleFailure и увеличивает только CommandsFailed, поэтому одна
    // команда никогда не попадает одновременно в CommandsExecuted и
    // CommandsFailed (находка №10 из docs/reviewer-report.md §4.10).
    private TickResult ExecuteStepTail(CommandEnvelope envelope, InMemoryGameEventSink? pending)
    {
        Metrics.OnCommandExecuted();

        new TickCommand(World, pending ?? Events).Execute();
        Metrics.OnTick();
        Metrics.SetStatus(World.Status);

        // Доставка вне цикла Retry: сбой наблюдателя не должен повторять завершённую команду.
        pending?.Events.ToList().ForEach(Events.Publish);

        // Мягкий stop завершается, как только очередь опустела: команда
        // выполнена, новых команд больше не требуется.
        SoftStopDrain[_softStopRequested && _queue.Count == 0](this);

        return new TickResult(CommandExecuted: true, envelope);
    }

    public int Run(int maxTicks = int.MaxValue)
    {
        var executed = 0;
        while (executed < maxTicks &&
               World.Status == GameStatus.Running &&
               _queue.Count > 0 &&
               Tick().CommandExecuted)
        {
            executed++;
        }

        return executed;
    }

    /// <summary>Обновляет metrics после внешнего восстановления мира и очереди.</summary>
    public void SynchronizeMetrics()
    {
        Metrics.SetStatus(World.Status);
        Metrics.SetQueueCount(_queue.Count);
    }

    /// <summary>«Записать в журнал и продолжить»: сбой фиксируется, исполнение игры не прерывается.</summary>
    private TickResult LogAndDrop(CommandEnvelope envelope, Exception exception)
    {
        Metrics.OnCommandFailed();
        Metrics.SetStatus(World.Status);
        Events.Publish(new GameEvent(
            "CommandFailed",
            $"Command '{envelope.CommandKey}' failed: {exception.Message}",
            new Dictionary<string, object?>
            {
                ["command"] = envelope.CommandKey,
                ["sequence"] = envelope.Sequence
            }));
        return new TickResult(CommandExecuted: true, envelope, exception);
    }

    /// <summary>
    /// Завершение мягкого stop: очередь опустела, игра уходит в Stopped.
    /// Снимается с учёта в реестре метрик, как и <see cref="Stop"/>.
    /// </summary>
    private void CompleteSoftStop()
    {
        _softStopRequested = false;
        World.Status = GameStatus.Stopped;
        Metrics.SetStatus(World.Status);
        Metrics.SetQueueCount(_queue.Count);
        _metricsRegistry?.Unregister(Metrics.SessionId);
        Events.Publish(new GameEvent(
            "GameSoftStopped",
            $"Game '{Definition.Id}' stopped after draining its command queue.",
            new Dictionary<string, object?> { ["gameId"] = Definition.Id }));
    }

    /// <summary>
    /// Помечает сессию как инициализированную после restore snapshot, чтобы
    /// повторный Start не создал объекты заново.
    /// </summary>
    public void MarkInitialized() => _initialized = true;

    private void EnsureStatus(GameStatus expected, string operation) =>
        Require.That(
            World.Status == expected,
            () => new InvalidOperationException(
                $"Cannot {operation} game '{Definition.Id}' with status {World.Status}; " +
                $"expected {expected}."));

    private GameRuleContext CreateRuleContext(CommandEnvelope envelope, IGameEventSink events) =>
        new(World, Scope, Adapters, events, envelope);

    /// <summary>
    /// Единая обработка ошибки правила: метрики фиксируют неудачу, публикуется
    /// <c>RuleFailed</c>, tick не увеличивается. Используется и в
    /// нетранзакционном режиме (команда остаётся применённой), и в
    /// транзакционном — там мир и очередь уже откачены декоратором.
    /// Семантика счётчиков: <see cref="GameMetrics.CommandsExecuted"/> растёт
    /// только у команды, доведённой до конца вместе с правилами, а ошибка правила
    /// увеличивает <see cref="GameMetrics.CommandsFailed"/> — счётчики
    /// взаимоисключающие, одна команда не учитывается дважды.
    /// </summary>
    private TickResult ReportRuleFailure(CommandEnvelope envelope, GameRuleException exception)
    {
        Metrics.OnCommandFailed();
        Metrics.SetStatus(World.Status);
        Events.Publish(new GameEvent(
            "RuleFailed",
            exception.Message,
            new Dictionary<string, object?>
            {
                ["rule"] = exception.RuleName,
                ["command"] = envelope.CommandKey,
                ["sequence"] = envelope.Sequence
            }));
        return new TickResult(CommandExecuted: true, envelope, exception);
    }

    /// <summary>Ключ маркер-команды авто-тика в scope сессии. Публичный:
    /// сериализация снимков отфильтровывает маркер из очереди (см.
    /// <see cref="GameEngine.Serialization.GameSnapshotFactory"/>).</summary>
    public const string AutoTickCommandKey = "Engine.AutoTick";

    /// <summary>
    /// Фиксированный ключ идемпотентности авто-тика: пока тик ждёт в очереди,
    /// очередь отклоняет следующий как дубликат — нагромождение невозможно.
    /// Публичный: сериализация снимков отфильтровывает ключ вместе с маркером.
    /// </summary>
    public const string AutoTickIdempotencyKey = "engine.auto-tick";

    /// <summary>
    /// Ставит маркер-команду тика в игровую очередь. Вызывается таймером,
    /// результат постановки игнорируется: Rejected означает, что сессия
    /// остановлена или на паузе, либо предыдущий тик ещё ждёт в очереди.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession>> AutoTickEnqueues =
        new Dictionary<bool, Action<GameSession>>
        {
            [true] = session => session.Enqueue(
                AutoTickCommandKey,
                new Dictionary<string, object?>(),
                AutoTickIdempotencyKey),
            [false] = _ => { },
        };

    /// <summary>Dispose таймера, только когда он создан.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession>> AutoTickDisposals =
        new Dictionary<bool, Action<GameSession>>
        {
            [true] = session =>
            {
                session._autoTickTimer!.Dispose();
                session._autoTickTimer = null;
            },
            [false] = _ => { },
        };

    /// <summary>Освобождение ключа идемпотентности, только для маркера авто-тика.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession>> AutoTickKeyReleases =
        new Dictionary<bool, Action<GameSession>>
        {
            [true] = session => session._queue.ReleaseKey(AutoTickIdempotencyKey),
            [false] = _ => { },
        };

    /// <summary>
    /// Внутренние capability, не публикуемые в <see cref="GameDefinition"/>:
    /// маркер авто-тика — не прикладная команда, и он не должен попадать в
    /// список capability описания игры, снимки и проверки миграций.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, CapabilityDefinition> InternalCapabilities =
        new Dictionary<string, CapabilityDefinition>
        {
            [AutoTickCommandKey] = new CapabilityDefinition(AutoTickCommandKey, "Авто-тик движка"),
        };

    /// <summary>
    /// Маркер-команда авто-тика: тело пустое, сам факт исполнения двигает игру —
    /// <see cref="Tick"/> исполняет её как обычную команду, применяет правила и
    /// увеличивает tick.
    /// </summary>
    private sealed class AutoTickCommand : ICommand
    {
        public void Execute() { }
    }
}
