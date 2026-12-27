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
        var fingerprintInput = league is null
            ? source
            : league.FingerprintInput + "\n" + source;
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
            if (capability.PolicyTarget is { } target)
            {
                objects.ValueOr(target, () => new DslValidationException(
                    $"Unknown policy target '{target}'.", capability.Line));

                continue;
            }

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

    private static IEnumerable<DslStatement> Flatten(IReadOnlyList<DslStatement> statements)
    {
        foreach (var statement in statements)
        {
            yield return statement;
            if (statement is DslIfStatement conditional)
            {
                foreach (var nested in Flatten(conditional.Then).Concat(Flatten(conditional.Else)))
                {
                    yield return nested;
                }
            }
        }
    }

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

        if (!objects.TryGetValue(typeName, out var definition))
        {
            return DeclaredBy(typeName);
        }

        return definition.Properties.Any(Matches) ||
               string.Equals(propertyName, "Team", StringComparison.OrdinalIgnoreCase) ||
               definition.Implements.Any(DeclaredBy);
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
            if (capability.PolicyTarget is { } target)
            {
                return new CapabilityBinding(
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
            }

            var command = commands[capability.CommandName];
            return new CapabilityBinding(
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

        if (!string.IsNullOrWhiteSpace(@object.Team))
        {
            properties["Team"] = new PropertyDefinition("Team", @object.Team);
        }

        return new ObjectTypeDefinition(@object.Name, properties.Values.ToArray());
    }

    internal static IReadOnlyList<string> ResolveTargetTypes(string typeName, IReadOnlyList<DslObject> objects)
    {
        if (objects.Any(@object => @object.Name == typeName))
        {
            return new[] { typeName };
        }

        return objects
            .Where(@object => @object.Implements.Contains(typeName, StringComparer.Ordinal))
            .Select(@object => @object.Name)
            .ToArray();
    }

    private static PropertyDefinition CompileProperty(DslProperty property)
    {
        if (property.DefaultValue is DslCallExpression { Name: "turns" } call)
        {
            Require.That(property.TypeName == "Angle", () => new DslValidationException(
                $"Property '{property.Name}' requires type Angle for turns().", property.Line));
            return new PropertyDefinition(property.Name, ParseTurns(call));
        }

        return new PropertyDefinition(property.Name, EvaluateConstant(property.DefaultValue));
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

    private static double ToConstantNumber(object? value) =>
        value is double number
            ? number
            : throw new DslValidationException(
                "Default property value must be a constant number.");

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
