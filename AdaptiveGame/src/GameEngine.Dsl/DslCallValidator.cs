namespace GameEngine.Dsl;

/// <summary>Проверяет вызовы команд до создания фабрик и игрового scope.</summary>
internal static class DslCallValidator
{
    private sealed record Frame(string Name, DslCallStatement[] Calls, Dictionary<string, string> ParameterTypes)
    {
        public int Index { get; set; }
    }

    public static void Validate(
        DslGame game,
        IReadOnlyDictionary<string, DslCommandDefinition> commands,
        IReadOnlyDictionary<string, DslObject> objects,
        IReadOnlyDictionary<string, DslInterface> interfaces)
    {
        var complete = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        var path = new Stack<Frame>();

        void Enter(DslCommandDefinition command)
        {
            var calls = new List<DslCallStatement>();
            var types = command.Parameters.ToDictionary(p => p.Name, p => p.TypeName, StringComparer.Ordinal);
            foreach (var statement in DslCompiler.Flatten(command.Body))
            {
                switch (statement)
                {
                    case DslSpawnStatement spawn when !objects.ContainsKey(spawn.TypeName):
                        throw new DslValidationException(
                            $"Spawned object '{spawn.Id}' has unknown type '{spawn.TypeName}'.", spawn.Line);
                    case DslCallStatement call:
                        calls.Add(call);
                        break;
                    // Переприсвоенное имя больше не обязано обозначать исходный параметр.
                    case DslLetStatement local:
                        types.Remove(local.Name);
                        break;
                    case DslAssignmentStatement { Target: DslIdentifier id }:
                        types.Remove(id.Name);
                        break;
                }
            }

            active.Add(command.Name);
            path.Push(new Frame(command.Name, calls.ToArray(), types));
        }

        // Сначала проверяем публичные входы, чтобы цепочка не зависела от порядка объявлений.
        var entries = game.Capabilities.Where(c => c.PolicyTarget is null)
            .Select(c => commands[c.CommandName]);
        foreach (var root in entries.Concat(game.Commands))
        {
            if (complete.Contains(root.Name))
            {
                continue;
            }

            Enter(root);
            while (path.TryPeek(out var frame))
            {
                if (frame.Index == frame.Calls.Length)
                {
                    path.Pop();
                    active.Remove(frame.Name);
                    complete.Add(frame.Name);
                    continue;
                }

                var call = frame.Calls[frame.Index++];
                DslValidationException Error(string reason)
                {
                    var chain = path.Reverse().Select(step => step.Name).Append(call.Name);
                    var target = root.Parameters.FirstOrDefault()?.TypeName ?? "no target";
                    return new DslValidationException(
                        $"{game.Name} ({target}): {string.Join(" -> ", chain)}. {reason}", call.Line);
                }

                if (!commands.TryGetValue(call.Name, out var callee))
                {
                    throw Error($"Unknown command '{call.Name}'.");
                }

                if (active.Contains(call.Name))
                {
                    throw Error("Recursive command cycle.");
                }

                if (call.Arguments.FirstOrDefault() is DslIdentifier argument &&
                    callee.Parameters.FirstOrDefault() is { } parameter &&
                    frame.ParameterTypes.TryGetValue(argument.Name, out var actual) &&
                    objects.TryGetValue(actual, out var type) &&
                    (objects.ContainsKey(parameter.TypeName) || interfaces.ContainsKey(parameter.TypeName)) &&
                    actual != parameter.TypeName && !type.Implements.Contains(parameter.TypeName))
                {
                    throw Error($"Expected '{parameter.TypeName}', got '{actual}' for '{argument.Name}'.");
                }

                if (!complete.Contains(call.Name))
                {
                    Enter(callee);
                }
            }
        }
    }
}
