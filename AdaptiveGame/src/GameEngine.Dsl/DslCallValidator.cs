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

        void Enter(DslCommandDefinition command)
        {
            var calls = new List<CallSite>();
            var types = command.Parameters.ToDictionary(p => p.Name, p => p.TypeName, StringComparer.Ordinal);
            CollectCalls(command.Body, types, calls, objects);

            active.Add(command.Name);
            path.Push(new Frame(command.Name, calls));
        }

        // Сначала проверяем публичные входы, чтобы цепочка не зависела от порядка объявлений.
        var entries = game.Capabilities.Where(c => c.PolicyTarget is null)
            .Select(c => commands[c.CommandName]).ToArray();
        var entryNames = entries.Select(command => command.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var root in entries.Concat(game.Commands).Where(root => !complete.Contains(root.Name)))
        {
            var reachable = entryNames.Contains(root.Name);
            Enter(root);
            while (path.TryPeek(out var frame))
            {
                if (frame.Index == frame.Calls.Count)
                {
                    path.Pop();
                    active.Remove(frame.Name);
                    complete.Add(frame.Name);
                    continue;
                }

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

                if (!commands.TryGetValue(call.Name, out var callee))
                {
                    throw Error($"Unknown command '{call.Name}'.");
                }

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

                if (!complete.Contains(call.Name))
                {
                    Enter(callee);
                }
            }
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
            switch (statement)
            {
                case DslSpawnStatement spawn when !objects.ContainsKey(spawn.TypeName):
                    throw new DslValidationException(
                        $"Spawned object '{spawn.Id}' has unknown type '{spawn.TypeName}'.", spawn.Line);
                case DslCallStatement call:
                    var type = call.Arguments.FirstOrDefault() is DslIdentifier argument
                        ? types.GetValueOrDefault(argument.Name)
                        : null;
                    calls.Add(new CallSite(call, type));
                    break;
                case DslLetStatement local:
                    types.Remove(local.Name);
                    break;
                case DslAssignmentStatement { Target: DslIdentifier id }:
                    types.Remove(id.Name);
                    break;
                case DslIfStatement conditional:
                    var thenTypes = new Dictionary<string, string>(types, types.Comparer);
                    CollectCalls(conditional.Then, thenTypes, calls, objects);
                    CollectCalls(conditional.Else, types, calls, objects);
                    // После условия тип параметра известен, только если его имя сохранилось в обеих ветвях.
                    foreach (var name in types.Keys.Except(thenTypes.Keys, types.Comparer).ToArray())
                    {
                        types.Remove(name);
                    }

                    break;
            }
        }
    }
}
