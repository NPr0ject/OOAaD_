namespace GameEngine.Abstractions;

/// <summary>Решение по упавшей команде: проброс, повтор или запись в журнал.</summary>
public enum ExceptionHandlingAction
{
    Escalate = 0,
    Retry = 1,
    LogAndDrop = 2
}

/// <summary>
/// Стратегия обработки исключения конкретного типа. Реализации живут в
/// policy-библиотеках и ядре команд; конкретный набор стратегий задаёт
/// composition root (DIP).
/// </summary>
public interface IExceptionHandlingStrategy
{
    ExceptionHandlingAction Decide(ICommand command, Exception exception, int attempt);
}

/// <summary>
/// Обработчик исключений команд: по типу исключения выбирается наиболее
/// конкретная зарегистрированная стратегия (учёт наследования типов), иначе
/// стратегия по умолчанию, иначе проброс.
/// </summary>
public interface IExceptionHandler
{
    ExceptionHandlingAction Decide(ICommand command, Exception exception, int attempt);
}

/// <summary>
/// Облегчённое описание упавшей команды для обработчика: очередь хранит
/// описатели, а не живые команды, поэтому обработчику передаётся view с ключом
/// команды (без делегатов — сериализация не тащит живые сервисы).
/// </summary>
public sealed record FailedCommandView(string CommandKey) : ICommand
{
    public void Execute() => throw new InvalidOperationException(
        "FailedCommandView is a descriptor and cannot be executed.");
}
