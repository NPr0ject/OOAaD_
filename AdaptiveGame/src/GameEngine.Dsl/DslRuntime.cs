using System.Collections;
using System.Globalization;
using GameEngine.Abstractions;

namespace GameEngine.Dsl;

internal sealed class DslReturnSignal : Exception
{
    private DslReturnSignal()
    {
    }

    public static DslReturnSignal Instance { get; } = new();
}

/// <summary>Исполняемая DSL-команда: AST + параметры + контекст игры.</summary>
internal sealed class DslCommand : ICommand
{
    private readonly DslCommandDefinition _definition;
    private readonly GameCommandContext _context;
    private readonly IReadOnlyList<object?> _arguments;
    private readonly IReadOnlyDictionary<string, DslCommandDefinition> _commands;
    private readonly IReadOnlyDictionary<string, ObjectTypeDefinition> _objectTypes;

    public DslCommand(
        DslCommandDefinition definition,
        GameCommandContext context,
        IReadOnlyList<object?> arguments,
        IReadOnlyDictionary<string, DslCommandDefinition> commands,
        IReadOnlyDictionary<string, ObjectTypeDefinition> objectTypes)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _arguments = arguments ?? Array.Empty<object?>();
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _objectTypes = objectTypes ?? throw new ArgumentNullException(nameof(objectTypes));
    }

    public void Execute()
    {
        var before = _context.ObjectStore.Objects
            .OfType<IMutableGameItem>()
            .Select(item => (
                Item: item,
                Properties: new Dictionary<string, object?>(
                    item.Properties,
                    StringComparer.OrdinalIgnoreCase)))
            .ToArray();
        var beforeIds = _context.ObjectStore.Objects
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        var beforeDestroyed = _context.DestroyedObjects.Destroyed
            .ToHashSet(StringComparer.Ordinal);

        var execution = new DslExecutionContext(
            _context,
            _commands,
            _objectTypes,
            BindParameters());

        try
        {
            ExecuteStatements(_definition.Body, execution);
        }
        catch (DslReturnSignal)
        {
            return;
        }
        catch
        {
            foreach (var snapshot in before)
            {
                foreach (var property in snapshot.Properties)
                {
                    snapshot.Item.SetProperty(property.Key, property.Value);
                }
            }

            foreach (var item in _context.ObjectStore.Objects.ToArray())
            {
                if (!beforeIds.Contains(item.Id))
                {
                    _context.ObjectStore.Remove(item.Id);
                }
            }

            foreach (var id in _context.DestroyedObjects.Destroyed.ToArray())
            {
                if (!beforeDestroyed.Contains(id))
                {
                    _context.DestroyedObjects.UnmarkDestroyed(id);
                }
            }

            foreach (var id in beforeDestroyed)
            {
                if (_context.ObjectStore.Find(id) is not null && !_context.DestroyedObjects.IsDestroyed(id))
                {
                    _context.DestroyedObjects.MarkDestroyed(id);
                }
            }

            throw;
        }
    }

    private Dictionary<string, object?> BindParameters()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var scratch = new DslExecutionContext(
            _context,
            _commands,
            _objectTypes,
            new Dictionary<string, object?>(StringComparer.Ordinal));

        foreach (var (parameter, index) in
                 _definition.Parameters.Select((parameter, index) => (parameter, index)))
        {
            // Явный null в аргументе означает «не передан»: тогда подставляется
            // значение по умолчанию, объявленное в DSL, если оно есть. Иначе
            // значение по умолчанию использовалось бы только при выходе индекса
            // за границы массива, и отсутствующий аргумент сдвигал бы следующие.
            var value = index < _arguments.Count
                ? _arguments[index]
                : null;

            if (value is null && parameter.DefaultValue is not null)
            {
                value = Evaluate(parameter.DefaultValue, scratch);
            }

            if (value is string id && IsObjectLikeType(parameter.TypeName))
            {
                value = _context.ObjectStore.Find(id) ?? value;
            }

            values[parameter.Name] = value;
        }

        return values;
    }

    private static bool IsObjectLikeType(string typeName) =>
        typeName is not ("Number" or "Boolean" or "String" or "Vector2");

    private static void ExecuteStatements(
        IReadOnlyList<DslStatement> statements,
        DslExecutionContext execution)
    {
        foreach (var statement in statements)
        {
            ExecuteStatement(statement, execution);
        }
    }

    private static void ExecuteStatement(DslStatement statement, DslExecutionContext execution)
    {
        switch (statement)
        {
            case DslCheckStatement check:
                if (!ToBoolean(Evaluate(check.Condition, execution)))
                {
                    throw new CommandRejectedException(
                        $"DSL check failed at line {check.Line}: {Describe(check.Condition)}.");
                }

                break;

            case DslAssignmentStatement assignment:
                ExecuteAssignment(assignment, execution);
                break;

            case DslLetStatement let:
                execution.Set(let.Name, Evaluate(let.Value, execution));
                break;

            case DslCallStatement call:
                ExecuteCommand(call.Name, call.Arguments, execution);
                break;

            case DslSpawnStatement spawn:
                ExecuteSpawn(spawn, execution);
                break;

            case DslDestroyStatement destroy:
                ExecuteDestroy(destroy, execution);
                break;

            case DslReturnStatement:
                throw DslReturnSignal.Instance;

            case DslIfStatement conditional:
                if (ToBoolean(Evaluate(conditional.Condition, execution)))
                {
                    ExecuteStatements(conditional.Then, execution);
                }
                else
                {
                    ExecuteStatements(conditional.Else, execution);
                }

                break;

            default:
                throw new InvalidOperationException(
                    $"Unsupported DSL statement '{statement.GetType().Name}'.");
        }
    }

    private static void ExecuteAssignment(
        DslAssignmentStatement assignment,
        DslExecutionContext execution)
    {
        var value = Evaluate(assignment.Value, execution);

        if (assignment.Target is DslIdentifier identifier)
        {
            execution.Set(identifier.Name, value);
            return;
        }

        if (assignment.Target is not DslMemberAccess memberAccess)
        {
            throw new CommandRejectedException(
                $"Assignment target at line {assignment.Line} must be a property or variable.");
        }

        if (memberAccess.Target is DslMemberAccess)
        {
            throw new CommandRejectedException(
                "Nested property assignment is not supported in DSL v0.");
        }

        var target = Evaluate(memberAccess.Target, execution);
        if (target is IMutableGameItem mutableItem)
        {
            mutableItem.SetProperty(memberAccess.Member, value);
            return;
        }

        if (target is IDictionary<string, object?> dictionary)
        {
            dictionary[memberAccess.Member] = value;
            return;
        }

        throw new CommandRejectedException(
            $"Cannot assign '{memberAccess.Member}': target is " +
            $"'{target?.GetType().FullName ?? "null"}', not a game item.");
    }

    private static void ExecuteCommand(
        string name,
        IReadOnlyList<DslExpression> argumentExpressions,
        DslExecutionContext execution)
    {
        var definition = RequireRuntimeDeclaration(execution.Commands, name,
            () => $"DSL command '{name}' is not defined.");

        var arguments = argumentExpressions
            .Select(expression => Evaluate(expression, execution))
            .ToArray();

        new DslCommand(
            definition,
            execution.Context,
            arguments,
            execution.Commands,
            execution.ObjectTypes).Execute();
    }

    private static void ExecuteSpawn(
        DslSpawnStatement spawn,
        DslExecutionContext execution)
    {
        if (execution.Context.ObjectStore.Find(spawn.Id) is not null)
        {
            throw new CommandRejectedException(
                $"Cannot spawn object '{spawn.Id}': an object with that id already exists.");
        }

        var type = RequireRuntimeDeclaration(execution.ObjectTypes, spawn.TypeName,
            () => $"Cannot spawn object '{spawn.Id}': unknown type '{spawn.TypeName}'.");

        var properties = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in type.Properties)
        {
            properties[property.Name] = property.DefaultValue;
        }

        var item = new GameItem(spawn.Id, spawn.TypeName, properties);
        execution.Context.ObjectStore.Add(item);
        execution.Context.Events.Publish(new GameEvent(
            "ObjectCreated",
            $"Object '{item.Id}' of type '{item.Type}' was created.",
            new Dictionary<string, object?>
            {
                ["objectId"] = item.Id,
                ["type"] = item.Type
            }));
    }

    private static T RequireRuntimeDeclaration<T>(
        IReadOnlyDictionary<string, T> declarations, string name, Func<string> error)
    {
        if (!declarations.TryGetValue(name, out var declaration))
        {
            throw new CommandRejectedException(error());
        }

        return declaration;
    }

    private static void ExecuteDestroy(
        DslDestroyStatement destroy,
        DslExecutionContext execution)
    {
        var target = Evaluate(destroy.Target, execution);
        var item = target switch
        {
            IGameItem gameItem => gameItem,
            string id => execution.Context.ObjectStore.Find(id),
            _ => null
        };

        if (item is null)
        {
            throw new CommandRejectedException(
                $"Cannot destroy object at line {destroy.Line}: target was not found.");
        }

        execution.Context.DestroyedObjects.MarkDestroyed(item.Id);
        execution.Context.Events.Publish(new GameEvent(
            "ObjectDestroyed",
            $"Object '{item.Id}' was destroyed.",
            new Dictionary<string, object?>
            {
                ["objectId"] = item.Id
            }));
    }

    private static object? Evaluate(DslExpression expression, DslExecutionContext execution)
    {
        return expression switch
        {
            DslLiteral literal => literal.Value,
            DslIdentifier identifier => execution.Get(identifier.Name),
            DslMemberAccess member => GetMember(
                Evaluate(member.Target, execution),
                member.Member,
                member.Line),
            DslVectorExpression vector => EvaluateVector(vector, execution),
            DslUnaryExpression unary => EvaluateUnary(unary, execution),
            DslCallExpression call => EvaluateFunction(call, execution),
            DslBinaryExpression { Operator: "&&" } binary =>
                ToBoolean(Evaluate(binary.Left, execution)) &&
                ToBoolean(Evaluate(binary.Right, execution)),
            DslBinaryExpression { Operator: "||" } binary =>
                ToBoolean(Evaluate(binary.Left, execution)) ||
                ToBoolean(Evaluate(binary.Right, execution)),
            DslBinaryExpression binary => EvaluateBinary(
                binary.Operator,
                Evaluate(binary.Left, execution),
                Evaluate(binary.Right, execution)),
            _ => throw new InvalidOperationException(
                $"Unsupported DSL expression '{expression.GetType().Name}'.")
        };
    }

    private static object? EvaluateVector(
        DslVectorExpression vector,
        DslExecutionContext execution)
    {
        if (vector.Components.Count != 2)
        {
            throw new CommandRejectedException(
                $"Vector literal at line {vector.Line} must have exactly two components.");
        }

        return new Vector2(
            ToNumber(Evaluate(vector.Components[0], execution)),
            ToNumber(Evaluate(vector.Components[1], execution)));
    }

    private static object? EvaluateUnary(
        DslUnaryExpression unary,
        DslExecutionContext execution)
    {
        var value = Evaluate(unary.Operand, execution);
        return unary.Operator switch
        {
            "!" => !ToBoolean(value),
            "-" => -ToNumber(value),
            "+" => ToNumber(value),
            _ => throw new CommandRejectedException(
                $"Unsupported unary operator '{unary.Operator}'.")
        };
    }

    private static object? EvaluateFunction(
        DslCallExpression call,
        DslExecutionContext execution)
    {
        var arguments = call.Arguments
            .Select(expression => Evaluate(expression, execution))
            .ToArray();

        return call.Name switch
        {
            "Distance" when arguments.Length == 2 =>
                (ToVector(arguments[0]) - ToVector(arguments[1])).Length,
            "Cell" when arguments.Length == 2 =>
                new Vector2(ToNumber(arguments[0]), ToNumber(arguments[1])),
            "Abs" when arguments.Length == 1 =>
                Math.Abs(ToNumber(arguments[0])),
            "Min" when arguments.Length == 2 =>
                Math.Min(ToNumber(arguments[0]), ToNumber(arguments[1])),
            "Max" when arguments.Length == 2 =>
                Math.Max(ToNumber(arguments[0]), ToNumber(arguments[1])),
            "Random" when arguments.Length == 0 =>
                execution.Context.RandomState.Random.NextDouble(),
            "RandomInt" when arguments.Length == 2 =>
                execution.Context.RandomState.Random.NextInt(
                    (int)ToNumber(arguments[0]),
                    (int)ToNumber(arguments[1])),
            _ => throw new CommandRejectedException(
                $"Unknown DSL function '{call.Name}' or wrong argument count.")
        };
    }

    private static object? EvaluateBinary(string @operator, object? left, object? right)
    {
        switch (@operator)
        {
            case "==":
                return AreEqual(left, right);
            case "!=":
                return !AreEqual(left, right);
            case "<":
                return ToNumber(left) < ToNumber(right);
            case "<=":
                return ToNumber(left) <= ToNumber(right);
            case ">":
                return ToNumber(left) > ToNumber(right);
            case ">=":
                return ToNumber(left) >= ToNumber(right);
            case "+":
                if (left is Vector2 leftVector && right is Vector2 rightVector)
                {
                    return leftVector + rightVector;
                }

                if (left is string leftString || right is string)
                {
                    return Convert.ToString(left, CultureInfo.InvariantCulture) +
                           Convert.ToString(right, CultureInfo.InvariantCulture);
                }

                return ToNumber(left) + ToNumber(right);
            case "-":
                if (left is Vector2 minuend && right is Vector2 subtrahend)
                {
                    return minuend - subtrahend;
                }

                if (left is Vector2 vector && right is not Vector2)
                {
                    return vector - new Vector2(ToNumber(right), ToNumber(right));
                }

                return ToNumber(left) - ToNumber(right);
            case "*":
                if (left is Vector2 vectorLeft && right is not Vector2)
                {
                    return vectorLeft * ToNumber(right);
                }

                if (left is not Vector2 && right is Vector2 vectorRight)
                {
                    return vectorRight * ToNumber(left);
                }

                return ToNumber(left) * ToNumber(right);
            case "/":
                if (left is Vector2 dividend && right is not Vector2)
                {
                    return dividend * (1d / ToNumber(right));
                }

                return ToNumber(left) / ToNumber(right);
            default:
                throw new CommandRejectedException($"Unsupported binary operator '{@operator}'.");
        }
    }

    private static object? GetMember(object? target, string member, int line)
    {
        if (target is null)
        {
            throw new CommandRejectedException(
                $"Cannot read '{member}' at line {line}: target is null.");
        }

        if (target is IGameItem item)
        {
            foreach (var property in item.Properties)
            {
                if (string.Equals(property.Key, member, StringComparison.OrdinalIgnoreCase))
                {
                    return property.Value;
                }
            }

            return ReadClrMember(item, member,
                () => $"Game item '{item.Id}' has no property '{member}'.");
        }

        if (target is Vector2 vector)
        {
            return member.ToLowerInvariant() switch
            {
                "x" => vector.X,
                "y" => vector.Y,
                _ => throw new CommandRejectedException(
                    $"Vector2 has no member '{member}'.")
            };
        }

        if (target is IDictionary<string, object?> genericDictionary)
        {
            return ReadDictionaryMember(member, genericDictionary.TryGetValue(member, out var value),
                () => value);
        }

        if (target is IDictionary dictionary)
        {
            return ReadDictionaryMember(member, dictionary.Contains(member), () => dictionary[member]);
        }

        return ReadClrMember(target, member,
            () => $"Cannot read member '{member}' from '{target.GetType().FullName}'.");
    }

    private static object? ReadDictionaryMember(string member, bool exists, Func<object?> read)
    {
        if (!exists)
        {
            throw new CommandRejectedException($"Dictionary has no key '{member}'.");
        }

        return read();
    }

    private static object? ReadClrMember(object target, string member, Func<string> error)
    {
        var propertyInfo = target.GetType().GetProperty(
            member,
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.IgnoreCase);
        if (propertyInfo is not null)
        {
            return propertyInfo.GetValue(target);
        }

        throw new CommandRejectedException(error());
    }

    private static bool AreEqual(object? left, object? right)
    {
        if (IsNumber(left) && IsNumber(right))
        {
            return Math.Abs(ToNumber(left) - ToNumber(right)) < 1e-9;
        }

        return Equals(left, right);
    }

    private static double ToNumber(object? value)
    {
        return value switch
        {
            double number => number,
            float number => number,
            int number => number,
            long number => number,
            decimal number => (double)number,
            _ => throw new CommandRejectedException(
                $"Expected number, got '{value?.GetType().FullName ?? "null"}'.")
        };
    }

    private static Vector2 ToVector(object? value)
    {
        return value is Vector2 vector
            ? vector
            : throw new CommandRejectedException(
                $"Expected Vector2, got '{value?.GetType().FullName ?? "null"}'.");
    }

    private static bool ToBoolean(object? value)
    {
        return value switch
        {
            bool boolean => boolean,
            double number => Math.Abs(number) > double.Epsilon,
            float number => Math.Abs(number) > float.Epsilon,
            int number => number != 0,
            _ => throw new CommandRejectedException(
                $"Expected boolean, got '{value?.GetType().FullName ?? "null"}'.")
        };
    }

    private static bool IsNumber(object? value) =>
        value is double or float or int or long or decimal;

    private static string Describe(DslExpression expression) => expression switch
    {
        DslIdentifier identifier => identifier.Name,
        DslLiteral literal => Convert.ToString(literal.Value, CultureInfo.InvariantCulture) ?? "null",
        DslMemberAccess member => $"{Describe(member.Target)}.{member.Member}",
        DslBinaryExpression binary => $"{Describe(binary.Left)} {binary.Operator} {Describe(binary.Right)}",
        DslUnaryExpression unary => $"{unary.Operator}{Describe(unary.Operand)}",
        DslCallExpression call => $"{call.Name}(...)",
        DslVectorExpression vector => $"({string.Join(", ", vector.Components.Select(Describe))})",
        _ => expression.GetType().Name
    };
}

internal sealed class DslExecutionContext
{
    private readonly Dictionary<string, object?> _variables;

    public DslExecutionContext(
        GameCommandContext context,
        IReadOnlyDictionary<string, DslCommandDefinition> commands,
        IReadOnlyDictionary<string, ObjectTypeDefinition> objectTypes,
        Dictionary<string, object?> variables)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        Commands = commands ?? throw new ArgumentNullException(nameof(commands));
        ObjectTypes = objectTypes ?? throw new ArgumentNullException(nameof(objectTypes));
        _variables = variables ?? throw new ArgumentNullException(nameof(variables));
    }

    public GameCommandContext Context { get; }

    public IReadOnlyDictionary<string, DslCommandDefinition> Commands { get; }

    public IReadOnlyDictionary<string, ObjectTypeDefinition> ObjectTypes { get; }

    public object? Get(string name)
    {
        if (_variables.TryGetValue(name, out var value))
        {
            return value;
        }

        throw new CommandRejectedException($"Unknown DSL identifier '{name}'.");
    }

    public void Set(string name, object? value) => _variables[name] = value;
}
