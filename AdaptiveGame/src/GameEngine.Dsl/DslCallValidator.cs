using GameEngine.Abstractions;

namespace GameEngine.Dsl;

/// <summary>Проверяет вызовы команд до создания фабрик и игрового scope.</summary>
internal static class DslCallValidator
{
    private sealed record CallSite(DslCallStatement Statement, string? FirstArgumentType);

    private sealed record Frame(string Name, IReadOnlyList<CallSite> Calls)
    {
        public int Index { get; set; }
    }

    private delegate void StatementHandler(
        DslStatement statement,
        Dictionary<string, string> types,
        List<CallSite> calls,
        IReadOnlyDictionary<string, DslObject> objects);

    // Таблица обработчиков statement'ов: dispatch по типу узла вместо switch.
    // Обработчик есть не у всякого statement: остальные не несут вызовов команд.
    private static readonly IReadOnlyDictionary<Type, StatementHandler> StatementHandlers =
        new Dictionary<Type, StatementHandler>
        {
            [typeof(DslSpawnStatement)] = ValidateSpawn,
            [typeof(DslCallStatement)] = (statement, types, calls, _) =>
            {
                var call = (DslCallStatement)statement;
                var argument = call.Arguments.FirstOrDefault() as DslIdentifier;
                calls.Add(new CallSite(call, argument is null ? null : types.GetValueOrDefault(argument.Name)));
            },
            [typeof(DslLetStatement)] = (statement, types, _, _) =>
                types.Remove(((DslLetStatement)statement).Name),
            [typeof(DslAssignmentStatement)] = (statement, types, _, _) =>
                _ = statement is DslAssignmentStatement { Target: DslIdentifier id } &&
                    DropLocalType(types, id.Name),
            [typeof(DslIfStatement)] = CollectBranches
        };

    private static void ValidateSpawn(
        DslStatement statement,
        Dictionary<string, string> types,
        List<CallSite> calls,
        IReadOnlyDictionary<string, DslObject> objects)
    {
        var spawn = (DslSpawnStatement)statement;
        Require.That(
            objects.ContainsKey(spawn.TypeName),
            () => new DslValidationException(
                $"Spawned object '{spawn.Id}' has unknown type '{spawn.TypeName}'.", spawn.Line));
    }

    // Локальная переменная, перезаписанная внутри команды, теряет тип параметра.
    private static bool DropLocalType(Dictionary<string, string> types, string name)
    {
        types.Remove(name);
        return true;
    }

    private static void CollectBranches(
        DslStatement statement,
        Dictionary<string, string> types,
        List<CallSite> calls,
        IReadOnlyDictionary<string, DslObject> objects)
    {
        var conditional = (DslIfStatement)statement;
        var thenTypes = new Dictionary<string, string>(types, types.Comparer);
        CollectCalls(conditional.Then, thenTypes, calls, objects);
        CollectCalls(conditional.Else, types, calls, objects);
        // После условия тип параметра известен, только если его имя сохранилось в обеих ветвях.
        foreach (var name in types.Keys.Except(thenTypes.Keys, types.Comparer).ToArray())
        {
            types.Remove(name);
        }
    }

    public static void Validate(
        DslGame game,
        IReadOnlyDictionary<string, DslCommandDefinition> commands,
        IReadOnlyDictionary<string, DslObject> objects,
        IReadOnlyDictionary<string, DslInterface> interfaces,
        IReadOnlySet<string>? denied)
    {
        var complete = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var path = new Stack<Frame>();

        bool Enter(DslCommandDefinition command)
        {
            var calls = new List<CallSite>();
            var types = command.Parameters.ToDictionary(p => p.Name, p => p.TypeName, StringComparer.Ordinal);
            CollectCalls(command.Body, types, calls, objects);

            active.Add(command.Name);
            path.Push(new Frame(command.Name, calls));
            return true;
        }

        // Ветка вызова разбирается только если вызов ещё не проверен полностью.
        bool EnterCallee(DslCommandDefinition callee)
        {
            _ = Enter(callee);
            return true;
        }

        // Кадр закрывается, когда все его вызовы уже проверены.
        bool FinishFrame(Frame frame)
        {
            path.Pop();
            active.Remove(frame.Name);
            complete.Add(frame.Name);
            return true;
        }

        // Сначала проверяем публичные входы, чтобы цепочка не зависела от порядка объявлений.
        var entries = game.Capabilities.Where(c => c.PolicyTarget is null)
            .Select(c => commands[c.CommandName]).ToArray();
        var entryNames = entries.Select(command => command.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var root in entries.Concat(game.Commands).Where(root => !complete.Contains(root.Name)))
        {
            var reachable = entryNames.Contains(root.Name);
            _ = Enter(root);
            while (path.TryPeek(out var frame))
            {
                _ = frame.Index == frame.Calls.Count && FinishFrame(frame)
                    || ProcessFrame(frame, root, reachable);
            }
        }

        bool ProcessFrame(Frame frame, DslCommandDefinition root, bool reachable)
        {
            var (call, firstArgumentType) = frame.Calls[frame.Index++];

            DslValidationException Error(string reason)
            {
                var chain = path.Reverse().Select(step => step.Name).Append(call.Name);
                var target = root.Parameters.FirstOrDefault()?.TypeName ?? "no target";
                return new DslValidationException(
                    $"{game.Name} ({target}): {string.Join(" -> ", chain)}. {reason}", call.Line);
            }

            Require.That(!(reachable && denied?.Contains(call.Name) == true),
                () => Error($"League forbids command '{call.Name}'."));
            Require.That(!active.Contains(call.Name), () => Error("Recursive command cycle."));

            var callee = commands.ValueOr(call.Name, () => Error($"Unknown command '{call.Name}'."));
            var argument = call.Arguments.FirstOrDefault() as DslIdentifier;
            var parameter = callee.Parameters.FirstOrDefault();
            Require.That(!(
                    argument is not null &&
                    parameter is not null &&
                    firstArgumentType is { } actual &&
                    objects.TryGetValue(actual, out var type) &&
                    (objects.ContainsKey(parameter.TypeName) || interfaces.ContainsKey(parameter.TypeName)) &&
                    actual != parameter.TypeName && !type.Implements.Contains(parameter.TypeName)),
                () => Error($"Expected '{parameter!.TypeName}', got '{firstArgumentType}' for '{argument?.Name}'."));

            _ = !complete.Contains(call.Name) && EnterCallee(callee);
            return true;
        }
    }

    private static void CollectCalls(
        IReadOnlyList<DslStatement> statements,
        Dictionary<string, string> types,
        List<CallSite> calls,
        IReadOnlyDictionary<string, DslObject> objects)
    {
        foreach (var statement in statements)
        {
            StatementHandlers.GetValueOrDefault(statement.GetType())?.Invoke(statement, types, calls, objects);
        }
    }
}
