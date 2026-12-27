using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Null-объект: команда без действия. Используется как нейтральный элемент
/// композиции (например, заглушка в очередь при остановке длительной операции —
/// аналог NullCommand из референс-репозитория).
/// </summary>
public sealed class NullCommand : ICommand
{
    public void Execute()
    {
    }
}
