namespace GameEngine.Serialization;

public sealed record GameItemSnapshot(
    string Id,
    string Type,
    IReadOnlyDictionary<string, object?> Properties);

public sealed record CommandEnvelopeSnapshot(
    long Sequence,
    string ScopeId,
    string CommandKey,
    IReadOnlyDictionary<string, object?> Arguments,
    string IdempotencyKey);

public sealed record ObjectTypeInfo(
    string Name,
    IReadOnlyList<string> Properties);

public sealed record GameDefinitionInfo(
    string Id,
    string Hash,
    IReadOnlyList<string> Teams,
    IReadOnlyList<ObjectTypeInfo> ObjectTypes,
    IReadOnlyList<string> Capabilities);

/// <summary>
/// Описатель одной регистрации scope: ключ, вид регистрации и цель. Делегаты
/// фабрик не сериализуются, поэтому <see cref="Target"/> совпадает с
/// <see cref="Key"/>.
/// </summary>
/// <param name="Key">Ключ регистрации (capability или служебный ключ контейнера).</param>
/// <param name="Kind">
/// Вид регистрации: <see cref="ScopeRegistrationKind.Root"/> для служебных
/// регистраций root scope и <see cref="ScopeRegistrationKind.Capability"/> для
/// игровых регистраций (находка №20 в docs/solid-review.md).
/// </param>
/// <param name="Target">Цель регистрации — сам ключ, без делегата.</param>
public sealed record ScopeRegistrationSnapshot(
    string Key,
    string Kind,
    string Target);

/// <summary>Допустимые значения <see cref="ScopeRegistrationSnapshot.Kind"/>.</summary>
public static class ScopeRegistrationKind
{
    /// <summary>Служебная регистрация root scope (инфраструктура контейнера).</summary>
    public const string Root = "root";

    /// <summary>Регистрация capability в игровом scope.</summary>
    public const string Capability = "capability";
}

public sealed record ScopeInfoSnapshot(
    string Id,
    string? ParentId,
    bool IsRoot,
    IReadOnlyList<ScopeRegistrationSnapshot> Registrations);

public sealed record RngSnapshot(
    string Algorithm,
    long Seed,
    ulong State);

public sealed record GameSnapshot(
    int FormatVersion,
    string GameId,
    string GameDefinitionHash,
    GameDefinitionInfo Definition,
    string CurrentScopeId,
    IReadOnlyList<ScopeInfoSnapshot> Scopes,
    RngSnapshot? Rng,
    int Tick,
    long Sequence,
    string Status,
    string MatchmakingStatus,
    string? Mode,
    string? WinnerTeam,
    IReadOnlyList<GameItemSnapshot> Objects,
    IReadOnlyList<string> DestroyedObjectIds,
    IReadOnlyDictionary<string, string> PlayerTeams,
    IReadOnlyList<string> KnownIdempotencyKeys,
    IReadOnlyList<CommandEnvelopeSnapshot> PendingCommands,
    DateTimeOffset CapturedAtUtc);

public sealed record GameSnapshotDelta(
    int FormatVersion,
    string GameId,
    string BaseDefinitionHash,
    string TargetDefinitionHash,
    int BaseTick,
    int TargetTick,
    long BaseSequence,
    long TargetSequence,
    string TargetStatus,
    string TargetMatchmakingStatus,
    string? TargetMode,
    string? TargetWinnerTeam,
    string TargetCurrentScopeId,
    IReadOnlyList<ScopeInfoSnapshot> TargetScopes,
    RngSnapshot? TargetRng,
    IReadOnlyList<string> TargetDestroyedObjectIds,
    IReadOnlyDictionary<string, string> TargetPlayerTeams,
    IReadOnlyList<string> TargetKnownIdempotencyKeys,
    IReadOnlyList<GameItemSnapshot> AddedObjects,
    IReadOnlyList<string> RemovedObjectIds,
    IReadOnlyList<GameItemSnapshot> ChangedObjects,
    IReadOnlyList<CommandEnvelopeSnapshot> PendingCommands);
