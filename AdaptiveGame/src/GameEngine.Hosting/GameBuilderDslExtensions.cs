using GameEngine.Abstractions;
using GameEngine.Dsl;
using GameEngine.Runtime;

namespace GameEngine.Hosting;

/// <summary>
/// Интеграция DSL с Runtime: hosting-проект ссылается и на Runtime, и на Dsl,
/// поэтому ядро runtime не знает о конкретном языке описания игры (DIP, NFR-01).
/// </summary>
public static class GameBuilderDslExtensions
{
    /// <summary>
    /// Переносит объекты, команды и capability из скомпилированного DSL в Builder.
    /// Начальные объекты DSL v0 не объявляет — их добавляют через WithInitialObject.
    /// </summary>
    public static GameBuilder WithCompiledGame(this GameBuilder builder, CompiledGame game)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(game);

        foreach (var team in game.Definition.Teams)
        {
            builder.WithTeam(team.Name);
        }

        foreach (var objectType in game.Definition.ObjectTypes)
        {
            // Отсутствующие типы объектов получают пустой набор capability.
            var capabilities = game.ObjectCapabilities.GetValueOrDefault(objectType.Name) ??
                new Dictionary<string, CapabilityCommandFactory>();

            builder.WithObjectType(objectType.Name, typeBuilder =>
            {
                foreach (var property in objectType.Properties)
                {
                    typeBuilder.Property(property.Name, property.DefaultValue);
                }

                foreach (var capability in capabilities)
                {
                    typeBuilder.Capability(capability.Key, capability.Value);
                }
            });
        }

        foreach (var initialObject in game.Definition.InitialObjects)
        {
            builder.WithInitialObject(
                initialObject.Id,
                initialObject.Type,
                initialObject.Properties);
        }

        builder.WithBehaviorFingerprint(game.BehaviorFingerprint);

        return builder;
    }
}
