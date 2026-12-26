using GameEngine.Abstractions;

namespace GameEngine.Runtime;

public sealed record GameBuildResult(
    GameDefinition Definition,
    IGameWorld World,
    IScope Scope,
    GameSession Session,
    ICommand InitializationCommand);
