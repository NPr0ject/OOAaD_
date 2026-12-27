using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Создание объекта, объявленного в описании игры (initial objects).
/// Тонкая обёртка над обобщённым <see cref="SpawnObjectCommand"/>: отличается
/// только именем события и текстом сообщения.
/// </summary>
public sealed class CreateObjectCommand : ICommand
{
    private readonly SpawnObjectCommand _spawn;

    public CreateObjectCommand(IGameObjectStore objects, Func<IGameItem> factory, IGameEventSink events)
    {
        _spawn = new SpawnObjectCommand(
            objects,
            factory,
            events,
            "ObjectCreated",
            item => $"Object '{item.Id}' of type '{item.Type}' was created.");
    }

    public void Execute() => _spawn.Execute();
}
