using System.Security.Cryptography;
using System.Text;
using GameEngine.Abstractions;

namespace GameEngine.Dsl;

/// <summary>Compiles DSL source into a <see cref="CompiledGame"/>.</summary>
public sealed class DslCompiler
{
    private readonly IReadOnlyDictionary<string, Func<ObjectTypeDefinition, CapabilityCommandFactory>> _policies;

    public DslCompiler() : this(new Dictionary<string, Func<ObjectTypeDefinition, CapabilityCommandFactory>>()) { }

    /// <summary>Only explicitly supplied policy keys can be used by a game file.</summary>
    public DslCompiler(IReadOnlyDictionary<string, Func<ObjectTypeDefinition, CapabilityCommandFactory>> policies)
    {
        _policies = policies ?? throw new ArgumentNullException(nameof(policies));
    }

    public CompiledGame Compile(string source) => Compile(source, null);

    public CompiledGame Compile(string source, LeagueRules? league)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var tokens = new DslLexer(source).Tokenize();
        var game = new DslParser(tokens).Parse();
        EnsureUnique(game.Capabilities.Select(c => c.Key), "capability", line: 0);

        // Отпечаток лиги добавляется к отпечатку файла только когда лига задана.
        var fingerprintInput = source;
        bool AppendLeagueFingerprint(LeagueRules rules)
        {
            fingerprintInput = rules.FingerprintInput + "\n" + source;
            return true;
        }

        _ = league is not null && AppendLeagueFingerprint(league);
        game = league?.Apply(game) ?? game;

        Validate(game, league);
        var behaviorFingerprint = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintInput)));
        return CompileValidated(game, behaviorFingerprint);
    }

    public CompiledGame CompileFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return CompileDocument(File.ReadAllText(path), path);
    }

    public async Task<CompiledGame> CompileFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var source = await File.ReadAllTextAsync(path, cancellationToken);
        return CompileDocument(source, path);
    }

    private CompiledGame CompileDocument(string source, string path)
    {
        try
        {
            return Compile(source);
        }
        catch (DslValidationException error)
        {
            throw new DslValidationException(path, error);
        }
    }

    private static void Validate(DslGame game, LeagueRules? league)
    {
        EnsureUnique(game.Teams, "team", line: 0);
        EnsureUnique(game.Interfaces.Select(i => i.Name), "interface", line: 0);
        EnsureUnique(game.Objects.Select(o => o.Name), "object", line: 0);
        EnsureUnique(game.Commands.Select(c => c.Name), "command", line: 0);
        EnsureUnique(game.InitialObjects.Select(o => o.Id), "initial object", line: 0);

        var interfaces = game.Interfaces.ToDictionary(i => i.Name, StringComparer.Ordinal);
        var objects = game.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var commands = game.Commands.ToDictionary(c => c.Name, StringComparer.Ordinal);

        foreach (var @object in game.Objects)
        {
            foreach (var interfaceName in @object.Implements)
            {
                interfaces.ValueOr(interfaceName, () => new DslValidationException(
                    $"Object '{@object.Name}' implements unknown interface '{interfaceName}'.", @object.Line));
            }
        }

        foreach (var initial in game.InitialObjects)
        {
            objects.ValueOr(initial.TypeName, () => new DslValidationException(
                $"Initial object '{initial.Id}' has unknown type '{initial.TypeName}'.", initial.Line));
        }

        foreach (var capability in game.Capabilities)
        {
            _ = capability.PolicyTarget is { } target && ValidatePolicyTarget(capability, target, objects)
                || ValidateCommandCapability(capability, commands, objects, interfaces);
        }

        DslCallValidator.Validate(game, commands, objects, interfaces, league?.Denied);

        // Property assignment validation for the common `object.Property = ...` case.
        foreach (var command in game.Commands)
        {
            var parameters = command.Parameters
                .ToDictionary(p => p.Name, p => p.TypeName, StringComparer.Ordinal);

            var propertyAssignments = Flatten(command.Body)
                .OfType<DslAssignmentStatement>()
                .Select(assignment => (Assignment: assignment, Member: assignment.Target as DslMemberAccess))
                .Where(entry => entry.Member?.Target is DslIdentifier root &&
                       parameters.TryGetValue(root.Name, out var typeName) &&
                       !IsScalarType(typeName))
                .Select(entry => (
                    Line: entry.Assignment.Line,
                    Member: entry.Member!.Member,
                    TypeName: parameters[((DslIdentifier)entry.Member!.Target!).Name]));

            foreach (var (line, member, typeName) in propertyAssignments)
            {
                Require.That(HasProperty(typeName, member, objects, interfaces),
                    () => new DslValidationException(
                        $"Type '{typeName}' has no property '{member}'.", line));
            }
        }
    }

    // Политике достаточно существующего целевого типа объекта.
    private static bool ValidatePolicyTarget(
        DslCapability capability,
        string target,
        IReadOnlyDictionary<string, DslObject> objects)
    {
        objects.ValueOr(target, () => new DslValidationException(
            $"Unknown policy target '{target}'.", capability.Line));
        return true;
    }

    private static bool ValidateCommandCapability(
        DslCapability capability,
        IReadOnlyDictionary<string, DslCommandDefinition> commands,
        IReadOnlyDictionary<string, DslObject> objects,
        IReadOnlyDictionary<string, DslInterface> interfaces)
    {
        var command = commands.ValueOr(capability.CommandName, () => new DslValidationException(
            $"Capability '{capability.Key}' references unknown command '{capability.CommandName}'.",
            capability.Line));

        Require.That(
            command.Parameters.Count != 0 && !IsScalarType(command.Parameters[0].TypeName),
            () => new DslValidationException(
                $"Capability '{capability.Key}' must target a command whose first parameter is an object or interface.",
                capability.Line));

        Require.That(
            objects.ContainsKey(command.Parameters[0].TypeName) ||
            interfaces.ContainsKey(command.Parameters[0].TypeName),
            () => new DslValidationException(
                $"Capability '{capability.Key}' targets unknown type '{command.Parameters[0].TypeName}'.",
                capability.Line));
        return true;
    }

    private static IEnumerable<DslStatement> Flatten(IReadOnlyList<DslStatement> statements) =>
        statements.SelectMany(FlattenStatement);

    private static IEnumerable<DslStatement> FlattenStatement(DslStatement statement) =>
        new[] { statement }.Concat(NestedBranches(statement).SelectMany(Flatten));

    // Вложенные ветви есть только у if: проверки в обеих ветвях участвуют в валидации.
    private static IEnumerable<IReadOnlyList<DslStatement>> NestedBranches(DslStatement statement) =>
        new[] { statement as DslIfStatement }
            .Where(conditional => conditional is not null)
            .Select(conditional => new[] { conditional!.Then, conditional.Else })
            .SelectMany(branches => branches);

    private static bool HasProperty(
        string typeName,
        string propertyName,
        IReadOnlyDictionary<string, DslObject> objects,
        IReadOnlyDictionary<string, DslInterface> interfaces)
    {
        bool Matches(DslProperty property) =>
            string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase);

        bool DeclaredBy(string name) =>
            interfaces.TryGetValue(name, out var contract) && contract.Properties.Any(Matches);

        return objects.TryGetValue(typeName, out var definition) &&
                   (definition.Properties.Any(Matches) ||
                    string.Equals(propertyName, "Team", StringComparison.OrdinalIgnoreCase) ||
                    definition.Implements.Any(DeclaredBy)) ||
               !objects.ContainsKey(typeName) && DeclaredBy(typeName);
    }

    private CompiledGame CompileValidated(DslGame game, string behaviorFingerprint)
    {
        var teams = game.Teams.Select(name => new TeamDefinition(name)).ToArray();
        var interfaces = game.Interfaces.ToDictionary(i => i.Name, StringComparer.Ordinal);
        var commands = game.Commands.ToDictionary(c => c.Name, StringComparer.Ordinal);

        var objectTypes = game.Objects
            .Select(@object => CompileObjectType(@object, interfaces))
            .ToArray();
        var objectTypesByName = objectTypes.ToDictionary(
            type => type.Name,
            StringComparer.Ordinal);

        var bindings = game.Capabilities.Select(DescribeCapability).ToArray();
        var capabilities = bindings.Select(binding => binding.Definition)
            .GroupBy(c => c.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.First();
                Require.That(
                    !group.Any(c => !c.ParameterNames!.SequenceEqual(first.ParameterNames!)),
                    () => new DslValidationException(
                        $"Override '{group.Key}' must preserve parameter names."));
                return first;
            }).ToArray();

        var definition = new GameDefinition(
            game.Name,
            teams,
            objectTypes,
            capabilities,
            game.InitialObjects
                .Select(initial => new InitialObjectDefinition(
                    initial.Id,
                    initial.TypeName,
                    new Dictionary<string, object?>()))
                .ToArray(),
            behaviorFingerprint);

        var objectCapabilities = game.Objects
            .ToDictionary(
                @object => @object.Name,
                _ => (IReadOnlyDictionary<string, CapabilityCommandFactory>)new Dictionary<string, CapabilityCommandFactory>(StringComparer.Ordinal),
                StringComparer.Ordinal);

        foreach (var binding in bindings)
        {
            binding.Register(objectCapabilities);
        }

        return new CompiledGame(definition, commands, objectCapabilities, behaviorFingerprint);

        CapabilityBinding DescribeCapability(DslCapability capability)
        {
            CapabilityBinding binding;
            _ = capability.PolicyTarget is { } target && DescribePolicyBinding(out binding, capability, target)
                || DescribeCommandBinding(out binding, capability);
            return binding;
        }

        // Политика переопределения связывается с типом объекта.
        bool DescribePolicyBinding(out CapabilityBinding described, DslCapability capability, string target)
        {
            described = new CapabilityBinding(
                new CapabilityDefinition(capability.Key, ParameterNames: ObjectPolicy.TargetParameters),
                registrations =>
                {
                    var bind = _policies.ValueOr(capability.CommandName, () => new DslValidationException(
                        $"Unknown policy '{capability.CommandName}' for '{target}'.", capability.Line));
                    try
                    {
                        var policy = new ObjectPolicy(bind(objectTypesByName[target]));
                        RegisterFactory(registrations, target, capability.Key, policy.Create);
                    }
                    catch (ArgumentException error)
                    {
                        throw new DslValidationException(
                            $"Policy '{capability.CommandName}' on '{target}': {error.Message}", capability.Line);
                    }
                });
            return true;
        }

        // Обычная capability связывается с командой и её типами-целями.
        bool DescribeCommandBinding(out CapabilityBinding described, DslCapability capability)
        {
            var command = commands[capability.CommandName];
            described = new CapabilityBinding(
                new CapabilityDefinition(capability.Key,
                    ParameterNames: command.Parameters.Select(parameter => parameter.Name).ToArray()),
                registrations =>
                {
                    var targets = ResolveTargetTypes(command.Parameters[0].TypeName, game.Objects);
                    CapabilityCommandFactory factory = new DslCapabilityFactory(command, commands, objectTypesByName).Create;
                    foreach (var type in targets)
                    {
                        RegisterFactory(registrations, type, capability.Key, factory);
                    }
                });
            return true;
        }
    }

    private sealed record CapabilityBinding(
        CapabilityDefinition Definition,
        Action<Dictionary<string, IReadOnlyDictionary<string, CapabilityCommandFactory>>> Register);

    private static void RegisterFactory(
        Dictionary<string, IReadOnlyDictionary<string, CapabilityCommandFactory>> registrations,
        string target, string key, CapabilityCommandFactory factory) =>
        ((Dictionary<string, CapabilityCommandFactory>)registrations[target])[key] = factory;

    // Builder reads parameter names from the delegate target, just as for DslCapabilityFactory.
    private sealed class ObjectPolicy(CapabilityCommandFactory factory) : ICapabilityParameterDeclaration
    {
        // Keep declaration metadata and runtime metadata in sync.
        internal static IReadOnlyList<string> TargetParameters { get; } = Array.AsReadOnly(new[] { "objectId" });
        public IReadOnlyList<string> ParameterNames => TargetParameters;

        public ICommand Create(GameCommandContext context, IGameItem item, object[] arguments) =>
            factory(context, item, arguments);
    }

    private static ObjectTypeDefinition CompileObjectType(
        DslObject @object,
        IReadOnlyDictionary<string, DslInterface> interfaces)
    {
        var properties = new Dictionary<string, PropertyDefinition>(StringComparer.OrdinalIgnoreCase);

        foreach (var interfaceName in @object.Implements)
        {
            foreach (var property in interfaces[interfaceName].Properties)
            {
                properties[property.Name] = CompileProperty(property);
            }
        }

        foreach (var property in @object.Properties)
        {
            properties[property.Name] = CompileProperty(property);
        }

        // Команда объекта указывается отдельным свойством, только если она задана.
        foreach (var team in new[] { @object.Team }.Where(team => !string.IsNullOrWhiteSpace(team)).ToArray())
        {
            properties["Team"] = new PropertyDefinition("Team", team);
        }

        return new ObjectTypeDefinition(@object.Name, properties.Values.ToArray());
    }

    internal static IReadOnlyList<string> ResolveTargetTypes(string typeName, IReadOnlyList<DslObject> objects)
    {
        // Целями бывают либо сам объект, либо все объекты, реализующие интерфейс.
        IReadOnlyList<string> targets = Array.Empty<string>();
        bool NamedOnly()
        {
            targets = new[] { typeName };
            return true;
        }

        bool Implementers()
        {
            targets = objects
                .Where(@object => @object.Implements.Contains(typeName, StringComparer.Ordinal))
                .Select(@object => @object.Name)
                .ToArray();
            return true;
        }

        _ = objects.Any(@object => @object.Name == typeName) && NamedOnly() || Implementers();
        return targets;
    }

    private static PropertyDefinition CompileProperty(DslProperty property)
    {
        PropertyDefinition definition;
        bool TurnsProperty(DslCallExpression call, out PropertyDefinition compiled)
        {
            Require.That(property.TypeName == "Angle", () => new DslValidationException(
                $"Property '{property.Name}' requires type Angle for turns().", property.Line));
            compiled = new PropertyDefinition(property.Name, ParseTurns(call));
            return true;
        }

        bool DefaultProperty(out PropertyDefinition compiled)
        {
            compiled = new PropertyDefinition(property.Name, EvaluateConstant(property.DefaultValue));
            return true;
        }

        _ = property.DefaultValue is DslCallExpression { Name: "turns" } call &&
            TurnsProperty(call, out definition)
            || DefaultProperty(out definition);
        return definition;
    }

    private static object? EvaluateConstant(DslExpression? expression)
    {
        return expression switch
        {
            null => null,
            DslLiteral literal => literal.Value,
            DslVectorExpression vector when vector.Components.Count == 2 =>
                new Vector2(
                    ToConstantNumber(EvaluateConstant(vector.Components[0])),
                    ToConstantNumber(EvaluateConstant(vector.Components[1]))),
            DslUnaryExpression { Operator: "-" } unary =>
                -ToConstantNumber(EvaluateConstant(unary.Operand)),
            DslUnaryExpression { Operator: "+" } unary =>
                ToConstantNumber(EvaluateConstant(unary.Operand)),
            _ => null
        };
    }

    private static Angle ParseTurns(DslCallExpression call)
    {
        double? numerator = EvaluateConstant(call.Arguments.ElementAtOrDefault(0)) as double?;
        double? denominator = EvaluateConstant(call.Arguments.ElementAtOrDefault(1)) as double?;
        Require.That(
            numerator is not null && denominator is not null &&
            numerator >= int.MinValue && numerator <= int.MaxValue &&
            numerator == Math.Truncate(numerator.GetValueOrDefault()) &&
            denominator >= 1 && denominator <= int.MaxValue &&
            denominator == Math.Truncate(denominator.GetValueOrDefault()),
            () => new DslValidationException("Expected turns(integer, positive integer).", call.Line));

        return new Angle((int)numerator.GetValueOrDefault(), (int)denominator.GetValueOrDefault());
    }

    private static double ToConstantNumber(object? value)
    {
        Require.That(value is double, () => new DslValidationException(
            "Default property value must be a constant number."));
        return (double)value!;
    }

    private static bool IsScalarType(string typeName) =>
        typeName is "Number" or "Boolean" or "String" or "Vector2";

    private static void EnsureUnique(IEnumerable<string> names, string kind, int line)
    {
        var duplicate = names
            .GroupBy(name => name, StringComparer.Ordinal)
            .Where(group => group.Skip(1).Any())
            .Select(group => group.Key)
            .FirstOrDefault();
        Require.That(duplicate is null, () => new DslValidationException(
            $"Duplicate {kind} '{duplicate}'.", line));
    }
}
