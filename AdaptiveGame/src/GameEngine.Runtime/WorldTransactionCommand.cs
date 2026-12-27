using GameEngine.Abstractions;

namespace GameEngine.Runtime;

/// <summary>
/// Транзакционный декоратор команды (находки №7 и №12 из docs/solid-review.md):
/// снимает снимок мира и очереди, выполняет вложенную команду, затем
/// необязательные правила, и при любом исключении возвращает мир и очередь к
/// состоянию на момент начала транзакции, после чего пробрасывает исходное
/// исключение без обёртки.
/// <para>
/// Что входит в снимок:
/// </para>
/// <list type="bullet">
/// <item><description>мир через узкие порты: <see cref="IGameState"/> (<c>Status</c>,
/// <c>WinnerTeam</c>, <c>Tick</c>, <c>Sequence</c>), <see cref="IGameObjectStore"/>
/// (объекты и <b>глубокие копии</b> значений их property bag — см.
/// <see cref="StateSnapshotCopier"/>), <see cref="IDestroyedObjectSet"/>
/// (destroyed-набор), <see cref="IMatchmakingState"/> (<c>MatchmakingStatus</c>,
/// <c>Mode</c>, player teams) и <see cref="IRandomState"/> (состояние
/// детерминированного RNG);</description></item>
/// <item><description>очередь команд, если она передана: pending
/// <see cref="CommandEnvelope"/>, известные ключи идемпотентности и
/// <see cref="CommandQueue.LastEnqueuedSequence"/>.</description></item>
/// </list>
/// <para>
/// Граница отката по значениям свойств: контейнеры и их содержимое (массивы,
/// <see cref="System.Collections.IList"/>, <see cref="System.Collections.IDictionary"/>,
/// последовательности) снимок
/// копирует рекурсивно, поэтому мутация <c>List&lt;string&gt;</c> или вложенного
/// словаря на месте откатывается. Произвольный пользовательский ссылочный объект
/// в property bag копировать нечем — он сохраняется по ссылке, и его мутация на
/// месте откат не отменяет (подробности и причина — в
/// <see cref="StateSnapshotCopier"/>). При восстановлении в мир пишутся копии
/// снимка, а не ссылки на него, иначе повторный откат вернул бы испорченные
/// данные.
/// </para>
/// <para>
/// Что в снимок не входит и при откате не восстанавливается: счётчики метрик
/// (<see cref="GameMetrics"/> фиксирует сам факт попытки), уже опубликованные
/// события, внешние side effects (I/O, живые сервисы, время). Транзакция не
/// является потокобезопасной относительно параллельных <c>Enqueue</c>:
/// восстановление очереди перезаписывает её состояние снимком.
/// </para>
/// <para>
/// Мир, реализующий <see cref="IRestorableWorldState"/> (канонический
/// <c>GameWorld</c>), восстанавливается целиком через свой порт — тому же пути
/// следует <c>SnapshotRestorer</c>; для остальных реализаций <see cref="IGameWorld"/>
/// состояние восстанавливается через перечисленные узкие порты
/// (свойства известных объектов, состав объектов, destroyed-набор, player teams
/// и RNG). Проверки конкретного типа мира в Runtime нет (находка №9 из
/// docs/reviewer-report.md §4.9).
/// </para>
/// <para>
/// Ошибка правила оборачивается в <see cref="GameRuleException"/> тем же
/// <see cref="RuleEngine"/>, что и в нетранзакционном режиме, поэтому
/// <see cref="GameSession"/> публикует <c>RuleFailed</c> без изменений. Ошибка
/// самой команды пробрасывается как есть.
/// </para>
/// </summary>
public sealed class WorldTransactionCommand : ICommand
{
    private readonly IGameWorld _world;
    private readonly ICommand _command;
    private readonly CommandQueue? _queue;
    private readonly Action? _afterCommand;

    /// <summary>
    /// Создаёт декоратор. Правила задаются либо списком <see cref="IGameRule"/>
    /// (ошибка правила оборачивается в <see cref="GameRuleException"/>), либо
    /// делегатом <paramref name="applyRule"/> (его исключение уходит наружу как
    /// есть). Оба варианта требуют <paramref name="ruleContext"/>.
    /// </summary>
    public WorldTransactionCommand(
        IGameWorld world,
        ICommand command,
        CommandQueue? queue = null,
        GameRuleContext? ruleContext = null,
        IEnumerable<IGameRule>? rules = null,
        Action<GameRuleContext>? applyRule = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _queue = queue;
        var engine = new RuleEngine(rules);
        Require.That(
            applyRule is null && engine.Rules.Count == 0 || ruleContext is not null,
            () => new ArgumentNullException(
                nameof(ruleContext),
                "Rules require a rule context: pass the GameRuleContext the rules apply to."));

        // Делегат применения правил создаётся всегда: конструктор метода-группы
        // не имеет эффектов, а вызывается он только в составе _afterCommand.
        Action<GameRuleContext> apply = applyRule ?? engine.Apply;
        _afterCommand = RuleApplications[ruleContext is not null](apply, ruleContext);
    }

    /// <summary>Правило применяется после команды только при заданном контексте.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Action<GameRuleContext>, GameRuleContext?, Action?>> RuleApplications =
        new Dictionary<bool, Func<Action<GameRuleContext>, GameRuleContext?, Action?>>
        {
            [true] = (apply, ruleContext) => () => apply(ruleContext!),
            [false] = (_, _) => null,
        };

    public void Execute()
    {
        var world = CaptureWorld(_world);
        var queue = _queue?.Snapshot();
        var knownKeys = _queue?.KnownIdempotencyKeys;
        var lastEnqueuedSequence = _queue?.LastEnqueuedSequence ?? 0;

        try
        {
            _command.Execute();
            _afterCommand?.Invoke();
        }
        catch
        {
            RestoreWorld(_world, world);

            // Снимок очереди возвращает pending-команды, окно дедупликации и
            // следующий sequence к состоянию на момент старта транзакции:
            // команды, поставленные в очередь внутри транзакции, откатываются.
            // Уже извлечённая из очереди команда тика не возвращается —
            // её эффект откатывает снимок мира. RestoreSnapshot вызывается
            // только при живой очереди: снимок берётся из неё же.
            _queue?.RestoreSnapshot(queue!, lastEnqueuedSequence, knownKeys);

            throw;
        }
    }

    private static WorldSnapshot CaptureWorld(IGameWorld world)
    {
        IGameState state = world;
        IGameObjectStore objects = world;
        IDestroyedObjectSet destroyed = world;
        IMatchmakingState matchmaking = world;
        IRandomState random = world;

        return new WorldSnapshot(
            state.Status,
            matchmaking.MatchmakingStatus,
            matchmaking.Mode,
            state.WinnerTeam,
            state.Tick,
            state.Sequence,
            objects.Objects
                .Select(item => new GameItemState(
                    item.Id,
                    item.Type,
                    // Значения свойств копируются глубоко: иначе мутация
                    // изменяемого значения на месте (List, Dictionary, массив)
                    // переживёт откат — см. StateSnapshotCopier.
                    item.Properties.ToDictionary(
                        property => property.Key,
                        property => StateSnapshotCopier.Copy(property.Value),
                        StringComparer.OrdinalIgnoreCase)))
                .ToArray(),
            destroyed.Destroyed.ToArray(),
            new Dictionary<string, string>(matchmaking.PlayerTeams, StringComparer.Ordinal),
            random.Random?.State);
    }

    private static void RestoreWorld(IGameWorld world, WorldSnapshot snapshot) =>
        WorldRestores[world is IRestorableWorldState](world, snapshot);

    /// <summary>
    /// Откат через узкий порт, а не через проверку конкретного типа: любой мир
    /// может реализовать IRestorableWorldState и получить полный откат
    /// (находка №9 из docs/reviewer-report.md §4.9).
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Action<IGameWorld, WorldSnapshot>> WorldRestores =
        new Dictionary<bool, Action<IGameWorld, WorldSnapshot>>
        {
            // Канонический мир: RestoreState восстанавливает состояние целиком —
            // тому же пути следует SnapshotRestorer.
            [true] = (world, snapshot) => ((IRestorableWorldState)world).RestoreState(
                snapshot.Status,
                snapshot.MatchmakingStatus,
                snapshot.Mode,
                snapshot.WinnerTeam,
                snapshot.Tick,
                snapshot.Sequence,
                snapshot.Objects.Select(item => (IGameItem)new GameItem(
                    item.Id,
                    item.Type,
                    CopyProperties(item),
                    StringComparer.OrdinalIgnoreCase)),
                snapshot.Destroyed,
                snapshot.PlayerTeams,
                snapshot.RandomState),

            // Чужая реализация IGameWorld: восстановление только через узкие порты.
            [false] = RestoreWorldThroughPorts,
        };

    /// <summary>
    /// Копии значений свойств из снимка для записи в мир. Восстанавливать
    /// ссылки на объекты снимка нельзя: следующая мутация на месте испортила бы
    /// и снимок, поэтому повторный откат вернул бы уже повреждённые данные.
    /// </summary>
    private static Dictionary<string, object?> CopyProperties(GameItemState item) =>
        item.Properties.ToDictionary(
            property => property.Key,
            property => StateSnapshotCopier.Copy(property.Value),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Восстановление для чужой реализации <see cref="IGameWorld"/>: только узкие
    /// порты. Порты <see cref="IMutableGameItem"/> не умеют удалять ключи
    /// property bag и player team, поэтому лишние записи, добавленные внутри
    /// транзакции, у чужого мира могут остаться; восстановление через
    /// <see cref="IRestorableWorldState"/> свободно от этого ограничения.
    /// </summary>
    private static void RestoreWorldThroughPorts(IGameWorld world, WorldSnapshot snapshot)
    {
        IGameState state = world;
        IGameObjectStore objects = world;
        IDestroyedObjectSet destroyed = world;
        IMatchmakingState matchmaking = world;
        IRandomState random = world;

        var saved = snapshot.Objects.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var savedDestroyed = new HashSet<string>(snapshot.Destroyed, StringComparer.Ordinal);

        // Объекты, отсутствовавшие в снимке, появились внутри транзакции — удаляются.
        objects.Objects.ToArray()
            .Where(item => !saved.ContainsKey(item.Id))
            .ToList()
            .ForEach(item => objects.Remove(item.Id));

        foreach (var item in snapshot.Objects)
        {
            var existing = objects.Find(item.Id);

            // Свойства известного изменяемого объекта переписываются на месте;
            // чужой или отсутствующий объект удаляется и создаётся заново.
            ItemRestores[existing is IMutableGameItem](objects, existing!, item);
        }

        destroyed.Destroyed.ToArray()
            .Where(id => !savedDestroyed.Contains(id))
            .ToList()
            .ForEach(id => destroyed.UnmarkDestroyed(id));

        snapshot.Destroyed
            .Where(id => !destroyed.IsDestroyed(id))
            .ToList()
            .ForEach(id => destroyed.MarkDestroyed(id));

        foreach (var pair in snapshot.PlayerTeams)
        {
            matchmaking.AssignPlayer(pair.Key, pair.Value);
        }

        state.Status = snapshot.Status;
        state.WinnerTeam = snapshot.WinnerTeam;
        state.Tick = snapshot.Tick;
        state.Sequence = snapshot.Sequence;
        matchmaking.MatchmakingStatus = snapshot.MatchmakingStatus;
        matchmaking.Mode = snapshot.Mode;

        RandomRestores[
            snapshot.RandomState is not null && random.Random is not null](random, snapshot);
    }

    /// <summary>Существующий объект, который нельзя переписать на месте, удаляется перед пересозданием.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<IGameObjectStore, string>> StaleRemovals =
        new Dictionary<bool, Action<IGameObjectStore, string>>
        {
            // Объект присутствует, но не IMutableGameItem: удаляется.
            [true] = (objects, id) => objects.Remove(id),

            // Объекта нет: удалять нечего.
            [false] = (_, _) => { },
    };

    /// <summary>
    /// Восстановление объекта: известный изменяемый объект переписывается на
    /// месте; чужой или отсутствующий удаляется и создаётся заново.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Action<IGameObjectStore, object, GameItemState>> ItemRestores =
        new Dictionary<bool, Action<IGameObjectStore, object, GameItemState>>
        {
            // Известный изменяемый объект: свойства переписываются на месте,
            // пересоздание не требуется.
            [true] = (objects, existing, item) =>
                RewriteProperties((IMutableGameItem)existing, item),

            // Чужой или отсутствующий: существующий не-mutable удаляется,
            // объект создаётся заново.
            [false] = (objects, existing, item) =>
            {
                StaleRemovals[existing is not null](objects, item.Id);
                objects.Add(new GameItem(
                    item.Id,
                    item.Type,
                    CopyProperties(item),
                    StringComparer.OrdinalIgnoreCase));
            },
    };

    /// <summary>Свойства снимка переписываются в живой объект по одному.</summary>
    private static void RewriteProperties(IMutableGameItem mutable, GameItemState item)
    {
        foreach (var property in CopyProperties(item))
        {
            mutable.SetProperty(property.Key, property.Value);
        }
    }

    /// <summary>RNG восстанавливается, только когда есть и состояние, и генератор.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<IRandomState, WorldSnapshot>> RandomRestores =
        new Dictionary<bool, Action<IRandomState, WorldSnapshot>>
        {
            [true] = (random, snapshot) =>
                random.Random!.RestoreState(snapshot.RandomState.GetValueOrDefault()),
            [false] = (_, _) => { },
        };

    private sealed record GameItemState(
        string Id,
        string Type,
        IReadOnlyDictionary<string, object?> Properties);

    private sealed record WorldSnapshot(
        GameStatus Status,
        MatchmakingStatus MatchmakingStatus,
        string? Mode,
        string? WinnerTeam,
        int Tick,
        long Sequence,
        IReadOnlyList<GameItemState> Objects,
        IReadOnlyCollection<string> Destroyed,
        IReadOnlyDictionary<string, string> PlayerTeams,
        ulong? RandomState);
}
