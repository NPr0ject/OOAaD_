using GameEngine.Abstractions;
using GameEngine.Commands;
using GameEngine.IoC;

namespace GameEngine.Runtime;

/// <summary>
/// Builder инициализации игры. Накапливает описание и превращает его в
/// <see cref="InitializeGameCommand"/> — macro-команду регистраций, создания
/// объектов и старта.
/// </summary>
public sealed class GameBuilder
{
    private readonly string _gameId;
    private readonly IAdapterFactory _adapters;
    private readonly IGameEventSink _events;
    private readonly IScope? _parentScope;
    private readonly int _maxQueueSize;
    private GameMetricsRegistry? _metricsRegistry;
    private readonly List<TeamDefinition> _teams = new();
    private readonly Dictionary<string, ObjectTypeBuilder> _objectTypes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<InitialObjectDefinition> _initialObjects = new();
    private readonly Dictionary<string, CapabilityCommandFactory> _globalCapabilities =
        new(StringComparer.Ordinal);
    private readonly List<Func<GameCommandContext, ICommand>> _extraSteps = new();
    private readonly List<IGameRule> _rules = new();
    private string? _behaviorFingerprint;
    private bool _transactionalRules;
    private bool _deferEvents;
    private IExceptionHandler? _exceptionHandler;

    public GameBuilder(
        string gameId,
        IAdapterFactory adapters,
        IGameEventSink events,
        IScope? parentScope = null,
        int maxQueueSize = 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        _gameId = gameId;
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _parentScope = parentScope;
        _maxQueueSize = maxQueueSize;
    }

    public GameBuilder WithTeam(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Require.That(
            !_teams.Any(team => string.Equals(team.Name, name, StringComparison.Ordinal)),
            () => new InvalidOperationException($"Team '{name}' is already defined."));

        _teams.Add(new TeamDefinition(name));
        return this;
    }

    public GameBuilder WithObjectType(string name, Action<ObjectTypeBuilder> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);

        Require.That(
            !_objectTypes.ContainsKey(name),
            () => new InvalidOperationException($"Object type '{name}' is already defined."));

        var builder = new ObjectTypeBuilder(name);
        configure(builder);
        _objectTypes.Add(name, builder);
        return this;
    }

    public GameBuilder WithCapability(string key, CapabilityCommandFactory factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        _globalCapabilities[key] = factory;
        return this;
    }

    public GameBuilder WithInitialObject(
        string id,
        string type,
        IReadOnlyDictionary<string, object?>? properties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);

        Require.That(
            _objectTypes.ContainsKey(type),
            () => new InvalidOperationException(
                $"Cannot add object '{id}': object type '{type}' is not defined."));

        Require.That(
            !_initialObjects.Any(initial => string.Equals(initial.Id, id, StringComparison.Ordinal)),
            () => new InvalidOperationException(
                $"Initial object '{id}' is already defined."));

        _initialObjects.Add(new InitialObjectDefinition(
            id,
            type,
            properties ?? new Dictionary<string, object?>()));
        return this;
    }

    public GameBuilder WithInitializationStep(Func<GameCommandContext, ICommand> step)
    {
        ArgumentNullException.ThrowIfNull(step);
        _extraSteps.Add(step);
        return this;
    }

    public GameBuilder WithMetricsRegistry(GameMetricsRegistry registry)
    {
        _metricsRegistry = registry ?? throw new ArgumentNullException(nameof(registry));
        return this;
    }

    /// <summary>
    /// Проверять исход на этапе правил. Имя входит в отпечаток матча.
    /// Для уничтожения используйте MarkDestroyedCommand: DestroyObjectCommand
    /// уже выполняет собственную проверку до этапа правил.
    /// </summary>
    public GameBuilder WithWinCondition(string name, IWinCondition condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return WithRule(name, context => new CheckWinConditionCommand(
            context.State, context.Objects, context.Events, condition).Execute());
    }

    public GameBuilder WithRule(IGameRule rule)
    {
        _rules.Add(rule ?? throw new ArgumentNullException(nameof(rule)));
        return this;
    }

    public GameBuilder WithRule(string name, Action<GameRuleContext> apply)
    {
        _rules.Add(new DelegateGameRule(name, apply));
        return this;
    }

    /// <summary>
    /// Включает opt-in транзакционный режим для собираемой сессии: <see cref="GameSession.Tick"/>
    /// оборачивает «команда + правила» в <see cref="WorldTransactionCommand"/>.
    /// При ошибке правила мир и очередь возвращаются к состоянию до тика, tick не
    /// увеличивается, публикуется <c>RuleFailed</c>.
    /// <para>
    /// В транзакцию входит только состояние мира (статус, победитель, tick,
    /// sequence, объекты и их свойства, destroyed-набор, матчмейкинг, RNG) и
    /// очередь команд (pending-описатели, окно ключей идемпотентности, следующий
    /// sequence). Счётчики метрик, уже опубликованные события и внешние side
    /// effects не откатываются.
    /// </para>
    /// <para>
    /// По умолчанию режим выключен: сохраняется задокументированный контракт
    /// «ошибка правила не откатывает команду» (см. <see cref="GameSession.IsTransactionalRules"/>).
    /// </para>
    /// </summary>
    public GameBuilder WithTransactionalRules()
    {
        _transactionalRules = true;
        return this;
    }

    /// <summary>Откат мира и очереди с публикацией событий только после успешного шага.</summary>
    public GameBuilder WithAtomicSteps()
    {
        _deferEvents = true;
        return WithTransactionalRules();
    }

    /// <summary>
    /// Подключает обработчик исключений (конспект: ExceptionHandler): при сбое
    /// команды стратегия решает — повторить, записать в журнал или пробросить.
    /// По умолчанию поведение прежнее — сбой фиксируется и команда пропускается.
    /// </summary>
    public GameBuilder WithExceptionHandler(IExceptionHandler handler)
    {
        _exceptionHandler = handler ?? throw new ArgumentNullException(nameof(handler));
        return this;
    }

    /// <summary>
    /// Отпечаток поведения мира (реализации команд и правил). Его задаёт
    /// hosting-интеграция, например перенос из скомпилированного DSL.
    /// </summary>
    public GameBuilder WithBehaviorFingerprint(string? fingerprint)
    {
        _behaviorFingerprint = fingerprint;
        return this;
    }

    public GameBuildResult Build()
    {
        var scope = GameScopes.New(_parentScope);
        var world = new GameWorld();
        var objectTypes = _objectTypes.Values
            .Select(type => type.BuildDefinition())
            .ToArray();

        var capabilityKeys = _globalCapabilities.Keys
            .Concat(_objectTypes.Values.SelectMany(type => type.Capabilities.Keys))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

        var ruleFingerprint = string.Join(
            ",",
            _rules.Select(rule => rule.Name).OrderBy(name => name, StringComparer.Ordinal));
        var behaviorFingerprint = string.Join(
            "|",
            new[] { _behaviorFingerprint, ruleFingerprint }
                .Where(part => !string.IsNullOrWhiteSpace(part)));

        var definition = new GameDefinition(
            _gameId,
            _teams.ToArray(),
            objectTypes,
            capabilityKeys
                .Select(key => new CapabilityDefinition(key, ParameterNames: FindParameterNames(key)))
                .ToArray(),
            _initialObjects.ToArray(),
            new[] { behaviorFingerprint }
                .Where(fingerprint => !string.IsNullOrWhiteSpace(fingerprint))
                .Select(fingerprint => (string?)fingerprint)
                .SingleOrDefault());

        var stepEvents = StepEventSources[_deferEvents](_events);
        var context = new GameCommandContext(
            world,
            world,
            world,
            scope,
            _adapters,
            stepEvents ?? _events);
        var initialization = new List<ICommand>();

        foreach (var key in capabilityKeys)
        {
            initialization.Add(new RegisterCapabilityCommand(
                scope,
                key,
                args => ResolveCapability(context, key, args)));
        }

        foreach (var initialObject in _initialObjects)
        {
            initialization.Add(new CreateObjectCommand(
                world,
                () => CreateInitialItem(initialObject),
                _events));
        }

        foreach (var step in _extraSteps)
        {
            initialization.Add(step(context));
        }

        initialization.Add(new StartGameCommand(world, _events, definition));
        initialization.Add(new ShowStartCommand(_events));

        var initializationCommand = new InitializeGameCommand(initialization);
        var session = new GameSession(
            definition,
            world,
            scope,
            _adapters,
            _events,
            initializationCommand,
            _maxQueueSize,
            _metricsRegistry,
            _rules,
            _transactionalRules,
            _exceptionHandler)
        {
            StepEvents = stepEvents
        };

        return new GameBuildResult(definition, world, scope, session, initializationCommand)
        {
            ArgumentValidator = (type, key) => FindFactory(type, key)?.Target as ICapabilityArgumentValidator,
            CommandCatalog = CommandsForType,
        };
    }

    public GameBuildResult BuildAndStart()
    {
        var result = Build();
        result.Session.Start();
        return result;
    }

    /// <summary>Отложенные события шага требуют отдельного буфера на попытку.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<IGameEventSink, StepEventSink?>> StepEventSources =
        new Dictionary<bool, Func<IGameEventSink, StepEventSink?>>
        {
            [true] = events => new StepEventSink(events),
            [false] = _ => null,
        };

    private ICommand ResolveCapability(
        GameCommandContext context,
        string key,
        object[] arguments)
    {
        var item = context.RequireItem(arguments.FirstOrDefault());

        var factory = FindFactory(item.Type, key) ?? throw new CommandRejectedException(
            $"Capability '{key}' is not defined for object type '{item.Type}'.");
        return factory(context, item, arguments);
    }

    private CapabilityCommandFactory? FindFactory(string type, string key) =>
        _globalCapabilities.GetValueOrDefault(key) ??
        _objectTypes.GetValueOrDefault(type)?.Capabilities.GetValueOrDefault(key);

    private IReadOnlyList<string> CommandsForType(string type) =>
        _objectTypes.GetValueOrDefault(type)?.Capabilities.Keys
            .Concat(_globalCapabilities.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray()
        ?? _globalCapabilities.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Имена и порядок параметров capability, объявленные её фабрикой. Это
    /// единственный канал, по которому объявление DSL доходит до определения
    /// игры: интеграция копирует в Builder только ключ и фабрику, поэтому имена
    /// хранит сама фабрика (<see cref="ICapabilityParameterDeclaration"/>).
    /// Без объявления возвращается <c>null</c> — прежнее позиционное связывание.
    /// </summary>
    private IReadOnlyList<string>? FindParameterNames(string key)
    {
        var globalFactory = _globalCapabilities.GetValueOrDefault(key);
        return ParameterNameSources[globalFactory is not null](this, key, globalFactory!);
    }

    /// <summary>Источник объявления параметров capability: глобальная capability приоритетнее capability типа объекта.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<GameBuilder, string, CapabilityCommandFactory, IReadOnlyList<string>?>> ParameterNameSources =
        new Dictionary<bool, Func<GameBuilder, string, CapabilityCommandFactory, IReadOnlyList<string>?>>
        {
            // Глобальная capability: объявление хранит её фабрика.
            [true] = (_, _, globalFactory) => DeclaredParameterNames(globalFactory),

            // Глобальной нет: первое объявление среди типов объектов с этим ключом.
            [false] = (builder, key, _) => builder._objectTypes.Values
                .Where(type => type.Capabilities.ContainsKey(key))
                .Select(type => DeclaredParameterNames(type.Capabilities[key]))
                .FirstOrDefault(names => names is not null),
    };

    private static IReadOnlyList<string>? DeclaredParameterNames(CapabilityCommandFactory factory) =>
        (factory.Target as ICapabilityParameterDeclaration)?.ParameterNames;

    private IGameItem CreateInitialItem(InitialObjectDefinition initialObject)
    {
        var type = _objectTypes[initialObject.Type];
        var properties = new Dictionary<string, object?>(
            type.Defaults,
            StringComparer.OrdinalIgnoreCase);

        foreach (var property in initialObject.Properties)
        {
            properties[property.Key] = property.Value;
        }

        return new GameItem(initialObject.Id, initialObject.Type, properties);
    }
}
