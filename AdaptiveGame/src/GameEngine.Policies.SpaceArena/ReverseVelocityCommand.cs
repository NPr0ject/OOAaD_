using GameEngine.Abstractions;

namespace GameEngine.Policies.SpaceArena;

public interface IReversible
{
    Vector2 Velocity { get; set; }
}

public sealed class ReverseVelocityCommand(IReversible target) : ICommand
{
    public void Execute()
    {
        var velocity = target.Velocity;
        target.Velocity = new Vector2(-velocity.X, -velocity.Y);
    }
}
