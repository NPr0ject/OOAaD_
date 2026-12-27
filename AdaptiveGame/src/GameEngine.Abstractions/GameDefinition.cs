using System.Collections;
using System.Globalization;

namespace GameEngine.Abstractions;

public enum GameStatus
{
    Created = 0,
    Lobby = 1,
    Running = 2,
    Paused = 3,
    Finished = 4,
    Failed = 5,
    Stopped = 6
}

public enum MatchmakingStatus
{
    Idle = 0,
    Searching = 1,
    Found = 2,
    Rejected = 3
}

public sealed record TeamDefinition(string Name);

public sealed record PropertyDefinition(string Name, object? DefaultValue = null);

public sealed record ObjectTypeDefinition(
    string Name,
    IReadOnlyList<PropertyDefinition> Properties,
    IReadOnlyList<string>? Capabilities = null);

/// <summary>
/// Объявление capability. <c>ParameterNames</c> — имена и порядок параметров
/// команды, чтобы аргументы можно было связывать детерминированно, а не по
/// порядку ключей словаря (порядок ключей JSON семантически незначим).
/// <c>null</c> означает «порядок не объявлен»: тогда сохраняется прежнее
/// поведение — позиционное связывание в порядке перечисления словаря.
/// </summary>
public sealed record CapabilityDefinition(
    string Key,
    string Description = "",
    IReadOnlyList<string>? ParameterNames = null);

public sealed record InitialObjectDefinition(
    string Id,
    string Type,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>Результат Builder/DSL: описание игры без живых делегатов.</summary>
public sealed class GameDefinition
{
    public GameDefinition(
        string id,
        IReadOnlyList<TeamDefinition> teams,
        IReadOnlyList<ObjectTypeDefinition> objectTypes,
        IReadOnlyList<CapabilityDefinition> capabilities,
        IReadOnlyList<InitialObjectDefinition> initialObjects,
        string? behaviorFingerprint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        Id = id;
        Teams = teams;
        ObjectTypes = objectTypes;
        Capabilities = capabilities;
        InitialObjects = initialObjects;
        BehaviorFingerprint = behaviorFingerprint;
        Hash = ComputeHash();
    }

    public string Id { get; }

    public IReadOnlyList<TeamDefinition> Teams { get; }

    public IReadOnlyList<ObjectTypeDefinition> ObjectTypes { get; }

    public IReadOnlyList<CapabilityDefinition> Capabilities { get; }

    public IReadOnlyList<InitialObjectDefinition> InitialObjects { get; }

    /// <summary>
    /// Непрозрачный отпечаток поведения (например, хэш DSL-исходника или
    /// список policy-правил). Структурные дескрипторы сами по себе не
    /// доказывают, что тела команд совпадают.
    /// </summary>
    public string? BehaviorFingerprint { get; }

    public string Hash { get; }

    private string ComputeHash()
    {
        var canonical = string.Join(
            "|",
            Id,
            string.Join(",", Teams.Select(t => t.Name).OrderBy(x => x, StringComparer.Ordinal)),
            string.Join(",", ObjectTypes
                .Select(t => string.Join(
                    ";",
                    t.Name,
                    string.Join(",", t.Properties
                        .Select(p => $"{p.Name}={FormatValue(p.DefaultValue)}")
                        .OrderBy(x => x, StringComparer.Ordinal)),
                    string.Join(",", (t.Capabilities ?? Array.Empty<string>())
                        .OrderBy(x => x, StringComparer.Ordinal))))
                .OrderBy(x => x, StringComparer.Ordinal)),
            string.Join(",", Capabilities.Select(c => c.Key).OrderBy(x => x, StringComparer.Ordinal)),
            string.Join(",", InitialObjects
                .Select(o => string.Join(
                    ";",
                    o.Id,
                    o.Type,
                    string.Join(",", o.Properties
                        .Select(p => $"{p.Key}={FormatValue(p.Value)}")
                        .OrderBy(x => x, StringComparer.Ordinal))))
                .OrderBy(x => x, StringComparer.Ordinal)),
            BehaviorFingerprint ?? string.Empty);

        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(canonical)));
    }

    private static string FormatValue(object? value)
    {
        return value switch
        {
            null => "null",
            Vector2 vector => string.Create(
                CultureInfo.InvariantCulture,
                $"V({vector.X:R},{vector.Y:R})"),
            string text => $"s:{text}",
            bool boolean => $"b:{boolean.ToString().ToLowerInvariant()}",
            IFormattable formattable => "n:" + formattable.ToString(null, CultureInfo.InvariantCulture),
            IReadOnlyDictionary<string, object?> dictionary => "{" + string.Join(
                ",",
                dictionary
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => $"{pair.Key}={FormatValue(pair.Value)}")) + "}",
            IEnumerable enumerable => "[" + string.Join(
                ",",
                enumerable.Cast<object?>().Select(FormatValue)) + "]",
            _ => $"{value.GetType().FullName}:{value}"
        };
    }
}
