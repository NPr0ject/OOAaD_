using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// SpaceArena-обёртка над обобщённой <see cref="DestroyObjectCommand"/>:
/// mark destroyed → check win condition. Имя события и payload не меняются.
/// </summary>
public sealed class DestroyShipCommand : ICommand
{
    private readonly DestroyObjectCommand _destroy;

    public DestroyShipCommand(IGameWorld world, IGameItem item, IGameEventSink events)
    {
        _destroy = new DestroyObjectCommand(world, item, events);
    }

    public void Execute() => _destroy.Execute();
}
