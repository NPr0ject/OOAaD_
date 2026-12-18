using GameEngine.Abstractions;

namespace GameEngine.Runtime;

/// <summary>Fluent-описание типа игрового объекта.</summary>
public sealed class ObjectTypeBuilder
{
    private readonly Dictionary<string, object?> _properties =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, CapabilityCommandFactory> _capabilities =
        new(StringComparer.Ordinal);

    internal ObjectTypeBuilder(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }

    public string Name { get; }

    internal IReadOnlyDictionary<string, object?> Defaults => _properties;

    internal IReadOnlyDictionary<string, CapabilityCommandFactory> Capabilities => _capabilities;

    public ObjectTypeBuilder Property(string name, object? defaultValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _properties[name] = defaultValue;
        return this;
    }

    public ObjectTypeBuilder Capability(string key, CapabilityCommandFactory factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);
        _capabilities[key] = factory;
        return this;
    }

    internal ObjectTypeDefinition BuildDefinition()
    {
        return new ObjectTypeDefinition(
            Name,
            _properties
                .Select(pair => new PropertyDefinition(pair.Key, pair.Value))
                .ToArray(),
            _capabilities.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
    }
}
