using System.Security.Cryptography;
using System.Text;
using GameEngine.Abstractions;

namespace GameEngine.Dsl;

/// <summary>Compiles DSL source into a <see cref="CompiledGame"/>.</summary>
public sealed class DslCompiler
{
    public CompiledGame Compile(string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var tokens = new DslLexer(source).Tokenize();
        var game = new DslParser(tokens).Parse();
        Validate(game);
        var behaviorFingerprint = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        return CompileValidated(game, behaviorFingerprint);
    }

    public CompiledGame CompileFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Compile(File.ReadAllText(path));
    }

    public async Task<CompiledGame> CompileFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var source = await File.ReadAllTextAsync(path, cancellationToken);
        return Compile(source);
    }

    private static void Validate(DslGame game)
    {
        EnsureUnique(game.Teams, "team", line: 0);
        EnsureUnique(game.Interfaces.Select(i => i.Name), "interface", line: 0);
        EnsureUnique(game.Objects.Select(o => o.Name), "object", line: 0);
        EnsureUnique(game.Commands.Select(c => c.Name), "command", line: 0);
        EnsureUnique(game.Capabilities.Select(c => c.Key), "capability", line: 0);
        EnsureUnique(game.InitialObjects.Select(o => o.Id), "initial object", line: 0);

        var interfaces = game.Interfaces.ToDictionary(i => i.Name, StringComparer.Ordinal);
        var objects = game.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var commands = game.Commands.ToDictionary(c => c.Name, StringComparer.Ordinal);

        foreach (var @object in game.Objects)
        {
            foreach (var interfaceName in @object.Implements)
            {
                if (!interfaces.ContainsKey(interfaceName))
                {
                    throw new DslValidationException(
                        $"Object '{@object.Name}' implements unknown interface '{interfaceName}'.",
                        @object.Line);
                }
            }
        }

        foreach (var initial in game.InitialObjects)
        {
            if (!objects.ContainsKey(initial.TypeName))
            {
                throw new DslValidationException(
                    $"Initial object '{initial.Id}' has unknown type '{initial.TypeName}'.",
                    initial.Line);
            }
        }

        foreach (var command in game.Commands)
        {
            ValidateStatements(command.Body, commands, objects, command.Line);
        }

        foreach (var capability in game.Capabilities)
        {
            if (!commands.TryGetValue(capability.CommandName, out var command))
            {
                throw new DslValidationException(
                    $"Capability '{capability.Key}' references unknown command '{capability.CommandName}'.",
                    capability.Line);
            }

            if (command.Parameters.Count == 0 ||
                IsScalarType(command.Parameters[0].TypeName))
            {
                throw new DslValidationException(
                    $"Capability '{capability.Key}' must target a command whose first parameter is an object or interface.",
                    capability.Line);
            }

            if (!objects.ContainsKey(command.Parameters[0].TypeName) &&
                !interfaces.ContainsKey(command.Parameters[0].TypeName))
            {
                throw new DslValidationException(
                    $"Capability '{capability.Key}' targets unknown type '{command.Parameters[0].TypeName}'.",
                    capability.Line);
            }
        }

        // Property assignment validation for the common `object.Property = ...` case.
        foreach (var command in game.Commands)
        {
            var parameters = command.Parameters
                .ToDictionary(p => p.Name, p => p.TypeName, StringComparer.Ordinal);

            foreach (var assignment in EnumerateAssignments(command.Body))
            {
                if (assignment.Target is not DslMemberAccess memberAccess ||
                    memberAccess.Target is not DslIdentifier root)
                {
                    continue;
                }

                if (!parameters.TryGetValue(root.Name, out var typeName) ||
                    IsScalarType(typeName))
                {
                    continue;
                }

                if (!HasProperty(typeName, memberAccess.Member, objects, interfaces))
                {
                    throw new DslValidationException(
                        $"Type '{typeName}' has no property '{memberAccess.Member}'.",
                        assignment.Line);
                }
            }
        }
    }

    private static void ValidateStatements(
        IReadOnlyList<DslStatement> statements,
        IReadOnlyDictionary<string, DslCommandDefinition> commands,
        IReadOnlyDictionary<string, DslObject> objects,
        int line)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case DslCallStatement call when !commands.ContainsKey(call.Name):
                    throw new DslValidationException(
                        $"Unknown command '{call.Name}'.",
                        call.Line);
                case DslSpawnStatement spawn when !objects.ContainsKey(spawn.TypeName):
                    throw new DslValidationException(
                        $"Spawned object '{spawn.Id}' has unknown type '{spawn.TypeName}'.",
                        spawn.Line);
                case DslIfStatement conditional:
                    ValidateStatements(conditional.Then, commands, objects, line);
                    ValidateStatements(conditional.Else, commands, objects, line);
                    break;
            }
        }
    }

    private static IEnumerable<DslAssignmentStatement> EnumerateAssignments(
        IReadOnlyList<DslStatement> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case DslAssignmentStatement assignment:
                    yield return assignment;
                    break;
                case DslIfStatement conditional:
                    foreach (var nested in EnumerateAssignments(conditional.Then)
                                 .Concat(EnumerateAssignments(conditional.Else)))
                    {
                        yield return nested;
                    }

                    break;
            }
        }
    }

    private static bool HasProperty(
        string typeName,
        string propertyName,
        IReadOnlyDictionary<string, DslObject> objects,
        IReadOnlyDictionary<string, DslInterface> interfaces)
    {
        if (objects.TryGetValue(typeName, out var @object))
        {
            if (@object.Properties.Any(p =>
                    string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(propertyName, "Team", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (var interfaceName in @object.Implements)
            {
                if (interfaces.TryGetValue(interfaceName, out var @interface) &&
                    @interface.Properties.Any(p =>
                        string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        return interfaces.TryGetValue(typeName, out var contract) &&
               contract.Properties.Any(p =>
                   string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase));
    }

    private static CompiledGame CompileValidated(DslGame game, string behaviorFingerprint)
    {
        var teams = game.Teams.Select(name => new TeamDefinition(name)).ToArray();
        var interfaces = game.Interfaces.ToDictionary(i => i.Name, StringComparer.Ordinal);
        var objects = game.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
        var commands = game.Commands.ToDictionary(c => c.Name, StringComparer.Ordinal);

        var objectTypes = game.Objects
            .Select(@object => CompileObjectType(@object, interfaces))
            .ToArray();
        var objectTypesByName = objectTypes.ToDictionary(
            type => type.Name,
            StringComparer.Ordinal);

        var capabilities = game.Capabilities
            .Select(capability => new CapabilityDefinition(
                capability.Key,
                ParameterNames: commands[capability.CommandName].Parameters
                    .Select(parameter => parameter.Name)
                    .ToArray()))
            .ToArray();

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

        foreach (var capability in game.Capabilities)
        {
            var command = commands[capability.CommandName];
            var targetTypeName = command.Parameters[0].TypeName;
            var targetTypes = ResolveTargetTypes(targetTypeName, objects, interfaces);

            CapabilityCommandFactory factory = new DslCapabilityFactory(
                command,
                commands,
                objectTypesByName).Create;

            foreach (var targetType in targetTypes)
            {
                ((Dictionary<string, CapabilityCommandFactory>)objectCapabilities[targetType])[capability.Key] = factory;
            }
        }

        return new CompiledGame(definition, commands, objectCapabilities, behaviorFingerprint);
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
                properties[property.Name] = new PropertyDefinition(
                    property.Name,
                    EvaluateConstant(property.DefaultValue));
            }
        }

        foreach (var property in @object.Properties)
        {
            properties[property.Name] = new PropertyDefinition(
                property.Name,
                EvaluateConstant(property.DefaultValue));
        }

        if (!string.IsNullOrWhiteSpace(@object.Team))
        {
            properties["Team"] = new PropertyDefinition("Team", @object.Team);
        }

        return new ObjectTypeDefinition(@object.Name, properties.Values.ToArray());
    }

    private static IReadOnlyList<string> ResolveTargetTypes(
        string typeName,
        IReadOnlyDictionary<string, DslObject> objects,
        IReadOnlyDictionary<string, DslInterface> interfaces)
    {
        if (objects.ContainsKey(typeName))
        {
            return new[] { typeName };
        }

        if (interfaces.ContainsKey(typeName))
        {
            return objects.Values
                .Where(@object => @object.Implements.Contains(typeName, StringComparer.Ordinal))
                .Select(@object => @object.Name)
                .ToArray();
        }

        return Array.Empty<string>();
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

    private static double ToConstantNumber(object? value) =>
        value is double number
            ? number
            : throw new DslValidationException(
                "Default property value must be a constant number.");

    private static bool IsScalarType(string typeName) =>
        typeName is "Number" or "Boolean" or "String" or "Vector2";

    private static void EnsureUnique(IEnumerable<string> names, string kind, int line)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!seen.Add(name))
            {
                throw new DslValidationException($"Duplicate {kind} '{name}'.", line);
            }
        }
    }
}
