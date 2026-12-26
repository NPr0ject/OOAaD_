namespace GameEngine.Abstractions;

/// <summary>
/// Команда — единица поведения движка. Контракт намеренно совпадает с
/// <c>App.ICommand</c> из IoC преподавателя по смыслу, но не связывает
/// Abstractions с реализацией контейнера.
/// </summary>
public interface ICommand
{
    void Execute();
}
