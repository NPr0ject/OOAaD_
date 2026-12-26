namespace GameEngine.Abstractions;

/// <summary>Изменяемый объект состояния игры.</summary>
public class GameItem : IMutableGameItem
{
    private readonly Dictionary<string, object?> _properties;

    public GameItem(
        string id,
        string type,
        IEnumerable<KeyValuePair<string, object?>>? properties = null,
        IEqualityComparer<string>? comparer = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);

        Id = id;
        Type = type;
        _properties = new Dictionary<string, object?>(
            comparer ?? StringComparer.OrdinalIgnoreCase);

        if (properties is not null)
        {
            foreach (var property in properties)
            {
                _properties[property.Key] = property.Value;
            }
        }
    }

    public string Id { get; }

    public string Type { get; }

    public IReadOnlyDictionary<string, object?> Properties => _properties;

    public object? this[string propertyName]
    {
        get => GetProperty(propertyName);
        set => SetProperty(propertyName, value);
    }

    public object? GetProperty(string propertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        return _properties.TryGetValue(propertyName, out var value)
            ? value
            : throw new KeyNotFoundException(
                $"Property '{propertyName}' is not defined for game item '{Id}' of type '{Type}'.");
    }

    public T? GetProperty<T>(string propertyName)
    {
        var value = GetProperty(propertyName);
        return value is null ? default : (T)value;
    }

    public bool TryGetProperty<T>(string propertyName, out T? value)
    {
        if (_properties.TryGetValue(propertyName, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }

        value = default;
        return false;
    }

    public void SetProperty(string propertyName, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        _properties[propertyName] = value;
    }

    public bool HasProperty(string propertyName) => _properties.ContainsKey(propertyName);

    public GameItem Clone()
    {
        return new GameItem(
            Id,
            Type,
            _properties,
            _properties.Comparer);
    }
}
