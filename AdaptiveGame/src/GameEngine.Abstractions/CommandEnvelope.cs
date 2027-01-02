namespace GameEngine.Abstractions;

/// <summary>Описатель команды в очереди. Не содержит делегатов и CLR-сервисов.</summary>
public sealed record CommandEnvelope(
    long Sequence,
    string ScopeId,
    string CommandKey,
    IReadOnlyDictionary<string, object?> Arguments,
    string IdempotencyKey)
{
    /// <summary>
    /// Аргументы в порядке перечисления словаря. Сохранено для обратной
    /// совместимости; командам с объявленными параметрами нужен
    /// <see cref="ToArguments(IReadOnlyList{string}?)"/>.
    /// </summary>
    public object[] ToArguments() => Arguments.Values.Select(value => (object)value!).ToArray();

    /// <summary>
    /// Аргументы в порядке объявленных параметров команды. Первый параметр —
    /// целевой объект: он берётся из ключа "objectId", если объявленное имя
    /// отличается (так команда вызывается по TZ: Resolve("Movement", obj)).
    /// Отсутствующий аргумент остаётся null, и DSL подставляет значение по
    /// умолчанию.
    /// <para>
    /// Если <paramref name="parameterNames"/> пуст или <c>null</c>, возвращается
    /// прежнее поведение — порядок ключей словаря: имена параметров не объявлены,
    /// связать аргументы детерминированно нечем.
    /// </para>
    /// </summary>
    public object[] ToArguments(IReadOnlyList<string>? parameterNames)
    {
        return parameterNames switch
        {
            null or { Count: 0 } => ToArguments(),
            _ => new[] { (object)TargetArgument(parameterNames[0])! }
                .Concat(parameterNames
                    .Skip(1)
                    .Select(name => (object)Argument(name)!))
                .ToArray()
        };
    }

    private object? Argument(string name) =>
        Arguments.GetValueOrDefault(name);

    private object? TargetArgument(string declaredName) =>
        Arguments.GetValueOrDefault(declaredName, Argument("objectId"));
}

public enum EnqueueStatus
{
    Accepted = 0,
    RejectedQueueFull = 1,
    RejectedDuplicate = 2,
    RejectedInvalid = 3,
    RejectedNotRunning = 4,
    RejectedMigrating = 5,
    RejectedMaintenance = 6
}

public sealed record EnqueueResult(EnqueueStatus Status, CommandEnvelope? Envelope = null, string? Reason = null)
{
    public bool Accepted => Status == EnqueueStatus.Accepted;

    public static EnqueueResult Ok(CommandEnvelope envelope) => new(EnqueueStatus.Accepted, envelope);

    public static EnqueueResult Rejected(EnqueueStatus status, string reason) =>
        new(status, null, reason);
}
