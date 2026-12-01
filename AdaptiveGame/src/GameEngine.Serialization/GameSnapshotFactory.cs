using GameEngine.Abstractions;
using GameEngine.Runtime;

namespace GameEngine.Serialization;

public static class GameSnapshotFactory
{
    public const int CurrentFormatVersion = 1;

    public static GameSnapshot Capture(GameSession session, DateTimeOffset? capturedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var world = session.World;
        var definition = session.Definition;

        // Снимок зависит только от узких контрактов мира (ISP): состояние,
        // объекты, destroyed-набор и матчмейкинг берутся через свои интерфейсы.
        IGameState state = world;
        IGameObjectStore objects = world;
        IDestroyedObjectSet destroyed = world;
        IMatchmakingState matchmaking = world;

        return new GameSnapshot(
            CurrentFormatVersion,
            definition.Id,
            definition.Hash,
            CaptureDefinition(definition),
            session.Scope.Id,
            CaptureScopes(session.Scope),
            CaptureRng(world),
            state.Tick,
            state.Sequence,
            state.Status.ToString(),
            matchmaking.MatchmakingStatus.ToString(),
            matchmaking.Mode,
            state.WinnerTeam,
            CaptureObjects(objects),
            CaptureDestroyed(destroyed),
            CapturePlayerTeams(matchmaking),
            session.Queue.KnownIdempotencyKeys.ToArray(),
            session.Queue.Snapshot()
                .Select(envelope => new CommandEnvelopeSnapshot(
                    envelope.Sequence,
                    envelope.ScopeId,
                    envelope.CommandKey,
                    new Dictionary<string, object?>(
                        envelope.Arguments,
                        StringComparer.Ordinal),
                    envelope.IdempotencyKey))
                .ToArray(),
            capturedAtUtc ?? DateTimeOffset.UtcNow);
    }

    private static GameItemSnapshot[] CaptureObjects(IGameObjectStore store) =>
        store.Objects
            .Select(item => new GameItemSnapshot(
                item.Id,
                item.Type,
                new Dictionary<string, object?>(
                    item.Properties,
                    StringComparer.OrdinalIgnoreCase)))
            .ToArray();

    private static string[] CaptureDestroyed(IDestroyedObjectSet destroyed) =>
        destroyed.Destroyed.ToArray();

    private static Dictionary<string, string> CapturePlayerTeams(IMatchmakingState matchmaking) =>
        new(matchmaking.PlayerTeams, StringComparer.Ordinal);

    /// <summary>
    /// RNG снимается только с конкретного <see cref="GameWorld"/>: у чужой
    /// реализации мира сериализуемого состояния RNG нет, и снимок остаётся без него.
    /// </summary>
    private static RngSnapshot? CaptureRng(IGameWorld world) =>
        world is GameWorld concreteWorld
            ? new RngSnapshot(
                GameRandom.AlgorithmName,
                concreteWorld.Random.Seed,
                concreteWorld.Random.State)
            : null;

    private static IReadOnlyList<ScopeInfoSnapshot> CaptureScopes(IScope? scope)
    {
        var scopes = new List<ScopeInfoSnapshot>();

        while (scope is not null)
        {
            // Вид регистрации различает служебные ключи root scope и capability
            // конкретной игры (находка №20 в docs/solid-review.md).
            var kind = scope.IsRoot ? ScopeRegistrationKind.Root : ScopeRegistrationKind.Capability;
            var registrations = scope.RegistrationKeys
                .OrderBy(key => key, StringComparer.Ordinal)
                .Select(key => new ScopeRegistrationSnapshot(
                    key,
                    Kind: kind,
                    Target: key))
                .ToArray();

            scopes.Add(new ScopeInfoSnapshot(
                scope.Id,
                scope.Parent?.Id,
                scope.IsRoot,
                registrations));

            scope = scope.Parent;
        }

        scopes.Reverse();
        return scopes;
    }

    public static GameDefinitionInfo CaptureDefinition(GameDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        return new GameDefinitionInfo(
            definition.Id,
            definition.Hash,
            definition.Teams.Select(team => team.Name).ToArray(),
            definition.ObjectTypes
                .Select(type => new ObjectTypeInfo(
                    type.Name,
                    type.Properties.Select(property => property.Name).ToArray()))
                .ToArray(),
            definition.Capabilities.Select(capability => capability.Key).ToArray());
    }
}
