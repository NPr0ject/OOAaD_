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
    // Литерал «ничего»: значение по умолчанию отсутствует, аргумент остаётся null.
    private static readonly DslLiteral NullLiteral = new(null, 0);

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

            foreach (var item in _context.ObjectStore.Objects.ToArray().Where(item => !beforeIds.Contains(item.Id)))
            {
                _context.ObjectStore.Remove(item.Id);
            }

            foreach (var id in _context.DestroyedObjects.Destroyed.ToArray().Where(id => !beforeDestroyed.Contains(id)))
            {
                _context.DestroyedObjects.UnmarkDestroyed(id);
            }

            foreach (var id in beforeDestroyed.Where(id =>
                         _context.ObjectStore.Find(id) is not null &&
                         !_context.DestroyedObjects.IsDestroyed(id)))
            {
                _context.DestroyedObjects.MarkDestroyed(id);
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
            var value = _arguments.ElementAtOrDefault(index);
            value ??= Evaluate(parameter.DefaultValue ?? NullLiteral, scratch);

            // Строковый аргумент объектного типа превращается в ссылку на предмет.
            bool ResolveObjectReference()
            {
                value = _context.ObjectStore.Find((string)value!) ?? value;
                return true;
            }

            _ = value is string && IsObjectLikeType(parameter.TypeName) && ResolveObjectReference();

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

    // Таблица исполнителей statement'ов: dispatch по типу узла AST вместо switch.
    private static readonly IReadOnlyDictionary<Type, Action<DslStatement, DslExecutionContext>> StatementExecutors =
        new Dictionary<Type, Action<DslStatement, DslExecutionContext>>
        {
            [typeof(DslCheckStatement)] = (statement, execution) => ExecuteCheck((DslCheckStatement)statement, execution),
            [typeof(DslAssignmentStatement)] = (statement, execution) => ExecuteAssignment((DslAssignmentStatement)statement, execution),
            [typeof(DslLetStatement)] = (statement, execution) =>
            {
                var let = (DslLetStatement)statement;
                execution.Set(let.Name, Evaluate(let.Value, execution));
            },
            [typeof(DslCallStatement)] = (statement, execution) =>
            {
                var call = (DslCallStatement)statement;
                ExecuteCommand(call.Name, call.Arguments, execution);
            },
            [typeof(DslSpawnStatement)] = (statement, execution) => ExecuteSpawn((DslSpawnStatement)statement, execution),
            [typeof(DslDestroyStatement)] = (statement, execution) => ExecuteDestroy((DslDestroyStatement)statement, execution),
            [typeof(DslReturnStatement)] = (_, _) => throw DslReturnSignal.Instance,
            [typeof(DslIfStatement)] = (statement, execution) => ExecuteIf((DslIfStatement)statement, execution)
        };

    private static void ExecuteStatement(DslStatement statement, DslExecutionContext execution)
    {
        StatementExecutors.ValueOr(statement.GetType(), () => new InvalidOperationException(
            $"Unsupported DSL statement '{statement.GetType().Name}'."))(statement, execution);
    }

    private static void ExecuteCheck(DslCheckStatement check, DslExecutionContext execution)
    {
        Require.That(
            ToBoolean(Evaluate(check.Condition, execution)),
            () => new CommandRejectedException(
                $"DSL check failed at line {check.Line}: {Describe(check.Condition)}."));
    }

    private static void ExecuteIf(DslIfStatement conditional, DslExecutionContext execution)
    {
        // Тело ветви выбирается результатом условия: Then при истине, Else иначе.
        IReadOnlyList<DslStatement> body = Array.Empty<DslStatement>();
        bool TakeBranch(out IReadOnlyList<DslStatement> branch, IReadOnlyList<DslStatement> statements)
        {
            branch = statements;
            return true;
        }

        _ = ToBoolean(Evaluate(conditional.Condition, execution)) && TakeBranch(out body, conditional.Then)
            || TakeBranch(out body, conditional.Else);
        ExecuteStatements(body, execution);
    }

    // Таблица целей присваивания: dispatch по типу узла вместо switch.
    private static readonly IReadOnlyDictionary<Type, Action<DslAssignmentStatement, object?, DslExecutionContext>> AssignmentExecutors =
        new Dictionary<Type, Action<DslAssignmentStatement, object?, DslExecutionContext>>
        {
            [typeof(DslIdentifier)] = (assignment, value, execution) =>
                execution.Set(((DslIdentifier)assignment.Target).Name, value),
            [typeof(DslMemberAccess)] = (assignment, value, execution) =>
            {
                Require.That(
                    assignment.Target is not DslMemberAccess { Target: DslMemberAccess },
                    () => new CommandRejectedException(
                        "Nested property assignment is not supported in DSL v0."));
                AssignMember((DslMemberAccess)assignment.Target, value, execution);
            }
        };

    private static void ExecuteAssignment(
        DslAssignmentStatement assignment,
        DslExecutionContext execution)
    {
        var value = Evaluate(assignment.Value, execution);
        AssignmentExecutors.ValueOr(assignment.Target.GetType(), () => new CommandRejectedException(
            $"Assignment target at line {assignment.Line} must be a property or variable."))(
                assignment, value, execution);
    }

    private static void AssignMember(DslMemberAccess memberAccess, object? value, DslExecutionContext execution)
    {
        switch (Evaluate(memberAccess.Target, execution))
        {
            case IMutableGameItem mutableItem:
                mutableItem.SetProperty(memberAccess.Member, value);
                return;

            case IDictionary<string, object?> dictionary:
                dictionary[memberAccess.Member] = value;
                return;

            default:
                throw new CommandRejectedException(
                    $"Cannot assign '{memberAccess.Member}': target is not a game item.");
        }
    }

    private static void ExecuteCommand(
        string name,
        IReadOnlyList<DslExpression> argumentExpressions,
        DslExecutionContext execution)
    {
        var definition = execution.Commands.ValueOr(name,
            () => new CommandRejectedException($"DSL command '{name}' is not defined."));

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
        Require.That(
            execution.Context.ObjectStore.Find(spawn.Id) is null,
            () => new CommandRejectedException(
                $"Cannot spawn object '{spawn.Id}': an object with that id already exists."));

        var type = execution.ObjectTypes.ValueOr(spawn.TypeName,
            () => new CommandRejectedException(
                $"Cannot spawn object '{spawn.Id}': unknown type '{spawn.TypeName}'."));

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

    private static void ExecuteDestroy(
        DslDestroyStatement destroy,
        DslExecutionContext execution)
    {
        var target = Evaluate(destroy.Target, execution);
        var item = target as IGameItem
            ?? execution.Context.ObjectStore.Objects.FirstOrDefault(found => found.Id == (target as string));

        item = Require.Present(item, () => new CommandRejectedException(
            $"Cannot destroy object at line {destroy.Line}: target was not found."));

        execution.Context.DestroyedObjects.MarkDestroyed(item.Id);
        execution.Context.Events.Publish(new GameEvent(
            "ObjectDestroyed",
            $"Object '{item.Id}' was destroyed.",
            new Dictionary<string, object?>
            {
                ["objectId"] = item.Id
            }));
    }

    // Таблица вычислителей выражений: dispatch по типу узла AST вместо switch.
    private static readonly IReadOnlyDictionary<Type, Func<DslExpression, DslExecutionContext, object?>> Evaluators =
        new Dictionary<Type, Func<DslExpression, DslExecutionContext, object?>>
        {
            [typeof(DslLiteral)] = (expression, _) => ((DslLiteral)expression).Value,
            [typeof(DslIdentifier)] = (expression, execution) => execution.Get(((DslIdentifier)expression).Name),
            [typeof(DslMemberAccess)] = (expression, execution) =>
            {
                var member = (DslMemberAccess)expression;
                return GetMember(Evaluate(member.Target, execution), member.Member, member.Line);
            },
            [typeof(DslVectorExpression)] = (expression, execution) => EvaluateVector((DslVectorExpression)expression, execution),
            [typeof(DslUnaryExpression)] = (expression, execution) => EvaluateUnary((DslUnaryExpression)expression, execution),
            [typeof(DslCallExpression)] = (expression, execution) => EvaluateFunction((DslCallExpression)expression, execution),
            [typeof(DslBinaryExpression)] = (expression, execution) =>
            {
                var binary = (DslBinaryExpression)expression;
                return EvaluateBinary(
                    binary.Operator,
                    Evaluate(binary.Left, execution),
                    Evaluate(binary.Right, execution));
            }
        };

    private static object? Evaluate(DslExpression expression, DslExecutionContext execution)
    {
        return Evaluators.ValueOr(expression.GetType(), () => new InvalidOperationException(
            $"Unsupported DSL expression '{expression.GetType().Name}'."))(expression, execution);
    }

    private static object? EvaluateVector(
        DslVectorExpression vector,
        DslExecutionContext execution)
    {
        Require.That(vector.Components.Count == 2, () => new CommandRejectedException(
            $"Vector literal at line {vector.Line} must have exactly two components."));

        return new Vector2(
            ToNumber(Evaluate(vector.Components[0], execution)),
            ToNumber(Evaluate(vector.Components[1], execution)));
    }

    private static readonly IReadOnlyDictionary<string, Func<object?, object?>> UnaryOperators =
        new Dictionary<string, Func<object?, object?>>
        {
            ["!"] = value => !ToBoolean(value),
            ["-"] = value => -ToNumber(value),
            ["+"] = value => ToNumber(value)
        };

    private static object? EvaluateUnary(
        DslUnaryExpression unary,
        DslExecutionContext execution)
    {
        var value = Evaluate(unary.Operand, execution);
        return UnaryOperators.ValueOr(unary.Operator, () => new CommandRejectedException(
            $"Unsupported unary operator '{unary.Operator}'."))(value);
    }

    private static readonly IReadOnlyDictionary<(string Name, int Arity), Func<object?[], DslExecutionContext, object?>> Functions =
        new Dictionary<(string, int), Func<object?[], DslExecutionContext, object?>>
        {
            [("Distance", 2)] = (arguments, _) => (ToVector(arguments[0]) - ToVector(arguments[1])).Length,
            [("Cell", 2)] = (arguments, _) => new Vector2(ToNumber(arguments[0]), ToNumber(arguments[1])),
            [("Abs", 1)] = (arguments, _) => Math.Abs(ToNumber(arguments[0])),
            [("Min", 2)] = (arguments, _) => Math.Min(ToNumber(arguments[0]), ToNumber(arguments[1])),
            [("Max", 2)] = (arguments, _) => Math.Max(ToNumber(arguments[0]), ToNumber(arguments[1])),
            [("Random", 0)] = (_, execution) => execution.Context.RandomState.Random.NextDouble(),
            [("RandomInt", 2)] = (arguments, execution) => execution.Context.RandomState.Random.NextInt(
                (int)ToNumber(arguments[0]),
                (int)ToNumber(arguments[1]))
        };

    private static object? EvaluateFunction(
        DslCallExpression call,
        DslExecutionContext execution)
    {
        var arguments = call.Arguments
            .Select(expression => Evaluate(expression, execution))
            .ToArray();

        return Functions.ValueOr((call.Name, arguments.Length), () => new CommandRejectedException(
            $"Unknown DSL function '{call.Name}' or wrong argument count."))(arguments, execution);
    }

    // «&&»/«||» вычисляют оба операнда до диспетчеризации и лишь затем приводятся
    // к булеву — как раньше делала отдельная ветка Evaluate.
    private static readonly IReadOnlyDictionary<string, Func<object?, object?, object?>> BinaryOperators =
        new Dictionary<string, Func<object?, object?, object?>>
        {
            ["=="] = (left, right) => AreEqual(left, right),
            ["!="] = (left, right) => !AreEqual(left, right),
            ["<"] = (left, right) => ToNumber(left) < ToNumber(right),
            ["<="] = (left, right) => ToNumber(left) <= ToNumber(right),
            [">"] = (left, right) => ToNumber(left) > ToNumber(right),
            [">="] = (left, right) => ToNumber(left) >= ToNumber(right),
            ["&&"] = (left, right) => ToBoolean(left) && ToBoolean(right),
            ["||"] = (left, right) => ToBoolean(left) || ToBoolean(right),
            ["+"] = (left, right) => EvaluateArithmetic("+", left, right),
            ["-"] = (left, right) => EvaluateArithmetic("-", left, right),
            ["*"] = (left, right) => EvaluateArithmetic("*", left, right),
            ["/"] = (left, right) => EvaluateArithmetic("/", left, right)
        };

    private static object? EvaluateBinary(string @operator, object? left, object? right)
    {
        return BinaryOperators.ValueOr(@operator, () => new CommandRejectedException(
            $"Unsupported binary operator '{@operator}'."))(left, right);
    }

    // Покомпонентные операции над векторами и скалярами: общая таблица вместо
    // четырёх отдельных switch-выражений.
    private static readonly IReadOnlyDictionary<string, Func<double, double, double>> NumericOperations =
        new Dictionary<string, Func<double, double, double>>
        {
            ["+"] = (left, right) => left + right,
            ["-"] = (left, right) => left - right,
            ["*"] = (left, right) => left * right,
            ["/"] = (left, right) => left / right
        };

    private static object? EvaluateArithmetic(string @operator, object? left, object? right)
    {
        return (@operator, left, right) switch
        {
            ("+", Vector2 leftVector, Vector2 rightVector) => leftVector + rightVector,
            ("+", _, _) when left is string || right is string =>
                Convert.ToString(left, CultureInfo.InvariantCulture) +
                Convert.ToString(right, CultureInfo.InvariantCulture),
            ("-", Vector2 minuend, Vector2 subtrahend) => minuend - subtrahend,
            ("-", Vector2 vector, _) => vector - new Vector2(ToNumber(right), ToNumber(right)),
            ("*", Vector2 vectorLeft, _) when right is not Vector2 => vectorLeft * ToNumber(right),
            ("*", _, Vector2 vectorRight) when left is not Vector2 => vectorRight * ToNumber(left),
            ("/", Vector2 dividend, _) when right is not Vector2 => dividend * (1d / ToNumber(right)),
            _ => NumericOperations.ValueOr(@operator, () => new CommandRejectedException(
                $"Unsupported binary operator '{@operator}'."))(ToNumber(left), ToNumber(right))
        };
    }

    private static object? GetMember(object? target, string member, int line)
    {
        return target switch
        {
            null => throw new CommandRejectedException(
                $"Cannot read '{member}' at line {line}: target is null."),
            IGameItem item => ReadItemMember(item, member),
            Vector2 vector => VectorMember(vector, member),
            IDictionary<string, object?> genericDictionary =>
                ReadDictionaryMember(
                    member, genericDictionary.TryGetValue(member, out var value), () => value!),
            IDictionary dictionary =>
                ReadDictionaryMember(member, dictionary.Contains(member), () => dictionary[member]!),
            _ => ReadClrMember(target, member,
                () => $"Cannot read member '{member}' from '{target.GetType().FullName}'.")
        };
    }

    private static object? ReadItemMember(IGameItem item, string member)
    {
        var match = item.Properties
            .FirstOrDefault(pair => string.Equals(pair.Key, member, StringComparison.OrdinalIgnoreCase));
        return match.Key is not null
            ? match.Value
            : ReadClrMember(item, member,
                () => $"Game item '{item.Id}' has no property '{member}'.");
    }

    // Таблица членов Vector2: чтение через dispatch вместо switch.
    private static readonly IReadOnlyDictionary<string, Func<Vector2, object?>> VectorMembers =
        new Dictionary<string, Func<Vector2, object?>>
        {
            ["x"] = vector => vector.X,
            ["y"] = vector => vector.Y
        };

    private static object? VectorMember(Vector2 vector, string member)
    {
        return VectorMembers.ValueOr(member.ToLowerInvariant(), () => new CommandRejectedException(
            $"Vector2 has no member '{member}'."))(vector);
    }

    private static object? ReadDictionaryMember(string member, bool exists, Func<object?> read)
    {
        Require.That(exists, () => new CommandRejectedException($"Dictionary has no key '{member}'."));
        return read();
    }

    private static object? ReadClrMember(object target, string member, Func<string> error)
    {
        var propertyInfo = target.GetType().GetProperty(
            member,
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.IgnoreCase);
        return Require.Present(propertyInfo, () => new CommandRejectedException(error()))
            .GetValue(target);
    }

    private static bool AreEqual(object? left, object? right)
    {
        // Числа сравниваются с допуском на погрешность, остальные значения — напрямую.
        return IsNumber(left) && IsNumber(right) && Math.Abs(ToNumber(left) - ToNumber(right)) < 1e-9 ||
               !(IsNumber(left) && IsNumber(right)) && Equals(left, right);
    }

    private static readonly IReadOnlyDictionary<Type, Func<object?, double>> NumberConverters =
        new Dictionary<Type, Func<object?, double>>
        {
            [typeof(double)] = value => (double)value!,
            [typeof(float)] = value => (float)value!,
            [typeof(int)] = value => (int)value!,
            [typeof(long)] = value => (long)value!,
            [typeof(decimal)] = value => (double)(decimal)value!
        };

    private static double ToNumber(object? value)
    {
        var present = Require.Present(value, () => new CommandRejectedException(
            "Expected number, got 'null'."));
        return NumberConverters.ValueOr(present.GetType(), () => new CommandRejectedException(
            $"Expected number, got '{present.GetType().FullName}'."))(present);
    }

    private static Vector2 ToVector(object? value)
    {
        return value is Vector2 vector
            ? vector
            : throw new CommandRejectedException(
                $"Expected Vector2, got '{value?.GetType().FullName ?? "null"}'.");
    }

    private static readonly IReadOnlyDictionary<Type, Func<object?, bool>> BooleanConverters =
        new Dictionary<Type, Func<object?, bool>>
        {
            [typeof(bool)] = value => (bool)value!,
            [typeof(double)] = value => Math.Abs((double)value!) > double.Epsilon,
            [typeof(float)] = value => Math.Abs((float)value!) > float.Epsilon,
            [typeof(int)] = value => (int)value! != 0
        };

    private static bool ToBoolean(object? value)
    {
        var present = Require.Present(value, () => new CommandRejectedException(
            "Expected boolean, got 'null'."));
        return BooleanConverters.ValueOr(present.GetType(), () => new CommandRejectedException(
            $"Expected boolean, got '{present.GetType().FullName}'."))(present);
    }

    private static bool IsNumber(object? value) =>
        value is double or float or int or long or decimal;

    private static readonly IReadOnlyDictionary<Type, Func<DslExpression, string>> Descriptions =
        new Dictionary<Type, Func<DslExpression, string>>
        {
            [typeof(DslIdentifier)] = expression => ((DslIdentifier)expression).Name,
            [typeof(DslLiteral)] = expression => Convert.ToString(
                ((DslLiteral)expression).Value, CultureInfo.InvariantCulture) ?? "null",
            [typeof(DslMemberAccess)] = expression =>
                $"{Describe(((DslMemberAccess)expression).Target)}.{((DslMemberAccess)expression).Member}",
            [typeof(DslBinaryExpression)] = expression =>
                $"{Describe(((DslBinaryExpression)expression).Left)} " +
                $"{((DslBinaryExpression)expression).Operator} " +
                $"{Describe(((DslBinaryExpression)expression).Right)}",
            [typeof(DslUnaryExpression)] = expression =>
                $"{((DslUnaryExpression)expression).Operator}{Describe(((DslUnaryExpression)expression).Operand)}",
            [typeof(DslCallExpression)] = expression => $"{((DslCallExpression)expression).Name}(...)",
            [typeof(DslVectorExpression)] = expression =>
                $"({string.Join(", ", ((DslVectorExpression)expression).Components.Select(Describe))})"
        };

    private static string Describe(DslExpression expression)
    {
        return Descriptions.TryGetValue(expression.GetType(), out var describe)
            ? describe(expression)
            : expression.GetType().Name;
    }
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

    public object? Get(string name) =>
        _variables.ValueOr(name, () => new CommandRejectedException($"Unknown DSL identifier '{name}'."));

    public void Set(string name, object? value) => _variables[name] = value;
}
