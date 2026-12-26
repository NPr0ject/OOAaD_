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

    // Стратегия реакции на решение обработчика исключений: вместо цепочки if
    // по значениям ExceptionHandlingAction — словарь action → обработчик.
    private static readonly IReadOnlyDictionary<ExceptionHandlingAction, Func<GameSession, CommandEnvelope, Exception, TickResult>> FailureActions =
        new Dictionary<ExceptionHandlingAction, Func<GameSession, CommandEnvelope, Exception, TickResult>>
        {
            [ExceptionHandlingAction.LogAndDrop] = (session, envelope, exception) => session.LogAndDrop(envelope, exception),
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
        if (_initialized)
        {
            if (World.Status == GameStatus.Paused)
            {
                Resume();
                return;
            }

            throw new InvalidOperationException(
                $"Game session is already initialized (status={World.Status}). " +
                "Use Resume for a paused game or restore a snapshot explicitly.");
        }

        if (World.Status is not (GameStatus.Created or GameStatus.Lobby))
        {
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
        var state = (IGameState)World;
        if (state.IsFinished)
        {
            Metrics.SetStatus(state.Status);
            _metricsRegistry?.Unregister(Metrics.SessionId);
            return;
        }

        World.Status = GameStatus.Stopped;
        Metrics.SetStatus(World.Status);
        Metrics.SetQueueCount(_queue.Count);
        _metricsRegistry?.Unregister(Metrics.SessionId);
        Events.Publish(new GameEvent(
            "GameStopped",
            $"Game '{Definition.Id}' stopped; snapshot can restore it later."));
    }

    /// <summary>
    /// Мягкий stop: новые команды принимаются до опустошения очереди. Когда
    /// очередь пуста, игра переводится в <see cref="GameStatus.Stopped"/>,
    /// публикуется <c>GameSoftStopped</c>; snapshot можно снять как обычно.
    /// </summary>
    public void RequestSoftStop()
    {
        if (World.Status != GameStatus.Running)
        {
            throw new InvalidOperationException(
                $"Cannot soft-stop game '{Definition.Id}' with status {World.Status}; " +
                $"expected {GameStatus.Running}.");
        }

        _softStopRequested = true;
        Events.Publish(new GameEvent(
            "SoftStopRequested",
            $"Game '{Definition.Id}' will stop after the queue is drained.",
            new Dictionary<string, object?> { ["gameId"] = Definition.Id }));
    }

    public EnqueueResult Enqueue(
        string commandKey,
        IReadOnlyDictionary<string, object?> arguments,
        string? idempotencyKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandKey);

        if (World.Status != GameStatus.Running)
        {
            Metrics.OnCommandRejected();
            Metrics.SetQueueCount(_queue.Count);
            return EnqueueResult.Rejected(
                EnqueueStatus.RejectedNotRunning,
                $"Game status is {World.Status}; commands are accepted only while running.");
        }

        var result = _queue.Enqueue(Scope.Id, commandKey, arguments, idempotencyKey);
        Metrics.SetQueueCount(_queue.Count);

        if (result.Accepted)
        {
            Metrics.OnCommandEnqueued();
        }
        else
        {
            Metrics.OnCommandRejected();
        }

        return result;
    }

    public TickResult Tick()
    {
        if (World.Status != GameStatus.Running)
        {
            Metrics.SetStatus(World.Status);
            Metrics.SetQueueCount(_queue.Count);
            return new TickResult(CommandExecuted: false);
        }

        if (!_queue.TryDequeue(out var envelope))
        {
            Metrics.SetQueueCount(_queue.Count);

            if (_softStopRequested)
            {
                CompleteSoftStop();
            }

            return new TickResult(CommandExecuted: false);
        }

        Metrics.SetQueueCount(_queue.Count);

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
                    var capability = Definition.Capabilities.FirstOrDefault(candidate =>
                        string.Equals(candidate.Key, envelope.CommandKey, StringComparison.Ordinal));
                    if (capability is null)
                    {
                        throw new CommandRejectedException($"Unknown capability '{envelope.CommandKey}'.");
                    }

                    ICommand ResolveCommand() =>
                        Scope.Resolve(envelope.CommandKey, envelope.ToArguments(capability.ParameterNames))
                            as ICommand ?? throw new InvalidOperationException(
                                $"Dependency '{envelope.CommandKey}' did not resolve to {nameof(ICommand)}.");

                    // При атомарном шаге фабрика тоже может изменить мир.
                    // Вызываем её после снимка, внутри WorldTransactionCommand.
                    var command = pending is null
                        ? ResolveCommand()
                        : new DelegateCommand(() => ResolveCommand().Execute());

                    if (IsTransactionalRules)
                    {
                        try
                        {
                            new WorldTransactionCommand(
                                World,
                                command,
                                _queue,
                                CreateRuleContext(envelope, StepEvents ?? Events),
                                _ruleEngine.Rules).Execute();
                        }
                        catch (GameRuleException exception)
                        {
                            return ReportRuleFailure(envelope, exception);
                        }
                    }
                    else
                    {
                        command.Execute();
                    }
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
            catch (Exception exception)
            {
                var decision = _exceptionHandler?.Decide(
                    new FailedCommandView(envelope.CommandKey), exception, attempt)
                    ?? ExceptionHandlingAction.Escalate;

                // Retry продолжает цикл, известные действия dispatch'атся по
                // таблице, всё остальное (Escalate) пробрасывается наверх.
                if (decision == ExceptionHandlingAction.Retry)
                {
                    attempt++;
                    continue;
                }

                if (FailureActions.TryGetValue(decision, out var action))
                {
                    return action(this, envelope, exception);
                }

                throw;
            }
            finally
            {
                StepEvents?.End();
            }
        }

        // Отказ действия уже обработан в цикле: здесь только успешный путь.
        World.Sequence = envelope.Sequence;

        if (!IsTransactionalRules)
        {
            try
            {
                _ruleEngine.Apply(CreateRuleContext(envelope, Events));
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
        Metrics.OnCommandExecuted();

        new TickCommand(World, pending ?? Events).Execute();
        Metrics.OnTick();
        Metrics.SetStatus(World.Status);

        // Доставка вне цикла Retry: сбой наблюдателя не должен повторять завершённую команду.
        if (pending is not null)
        {
            foreach (var gameEvent in pending.Events)
            {
                Events.Publish(gameEvent);
            }
        }

        // Soft stop завершается, как только очередь опустела: команда
        // выполнена, новых команд больше не требуется.
        if (_softStopRequested && _queue.Count == 0)
        {
            CompleteSoftStop();
        }

        return new TickResult(CommandExecuted: true, envelope);
    }

    public int Run(int maxTicks = int.MaxValue)
    {
        var executed = 0;
        while (executed < maxTicks &&
               World.Status == GameStatus.Running &&
               _queue.Count > 0)
        {
            if (!Tick().CommandExecuted)
            {
                break;
            }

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

    private void EnsureStatus(GameStatus expected, string operation)
    {
        if (World.Status != expected)
        {
            throw new InvalidOperationException(
                $"Cannot {operation} game '{Definition.Id}' with status {World.Status}; " +
                $"expected {expected}.");
        }
    }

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
}
