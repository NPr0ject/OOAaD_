using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Обработчик исключений команд: по типу исключения выбирается наиболее
/// конкретная зарегистрированная стратегия (учёт наследования), иначе
/// стратегия по умолчанию, иначе <see cref="ExceptionHandlingAction.Escalate"/>.
/// Команды и обработчик не знают о статическом IoC — зависимости приходят
/// через конструктор (DIP, GE0004).
/// </summary>
public sealed class ExceptionHandler : IExceptionHandler
{
    private readonly List<ExceptionStrategyBinding> _bindings = new();

    public IExceptionHandlingStrategy? DefaultStrategy { get; set; }

    /// <summary>Максимум повторов подряд: защита от бесконечного retry.</summary>
    public int MaxAttempts { get; set; } = 16;

    public ExceptionHandler Register<TException>(IExceptionHandlingStrategy strategy)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(strategy);
        _bindings.Add(new ExceptionStrategyBinding(typeof(TException), strategy));
        return this;
    }

    public ExceptionHandlingAction Decide(ICommand command, Exception exception, int attempt)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(exception);

        if (attempt > MaxAttempts)
        {
            return ExceptionHandlingAction.Escalate;
        }

        var strategy = FindMostSpecific(exception.GetType()) ?? DefaultStrategy;
        return strategy?.Decide(command, exception, attempt)
            ?? ExceptionHandlingAction.Escalate;
    }

    /// <summary>
    /// Наиболее конкретный тип: минимальная дистанция по цепочке базовых типов;
    /// при равной дистанции побеждает ранее зарегистрированная стратегия.
    /// </summary>
    private IExceptionHandlingStrategy? FindMostSpecific(Type exceptionType)
    {
        IExceptionHandlingStrategy? best = null;
        var bestDistance = int.MaxValue;

        foreach (var binding in _bindings)
        {
            var distance = DistanceTo(exceptionType, binding.ExceptionType);
            if (distance >= 0 && distance < bestDistance)
            {
                bestDistance = distance;
                best = binding.Strategy;
            }
        }

        return best;
    }

    private static int DistanceTo(Type from, Type to)
    {
        var current = from;
        var distance = 0;
        while (current is not null)
        {
            if (current == to)
            {
                return distance;
            }

            current = current.BaseType;
            distance++;
        }

        return -1;
    }

    private sealed record ExceptionStrategyBinding(Type ExceptionType, IExceptionHandlingStrategy Strategy);
}

/// <summary>
/// Повтор команды: пока попытка не исчерпана — <see cref="ExceptionHandlingAction.Retry"/>,
/// после — отработка запасной стратегии (по умолчанию Escalate).
/// </summary>
public sealed class RetryStrategy(int maxAttempts, IExceptionHandlingStrategy? fallback = null)
    : IExceptionHandlingStrategy
{
    public ExceptionHandlingAction Decide(ICommand command, Exception exception, int attempt)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(exception);

        if (attempt < maxAttempts)
        {
            return ExceptionHandlingAction.Retry;
        }

        return fallback?.Decide(command, exception, attempt)
            ?? ExceptionHandlingAction.Escalate;
    }
}

/// <summary>
/// «Записать в журнал и продолжить»: сбой фиксируется событием, исполнение
/// игры не прерывается. Тело журналирования выполняет сессия — стратегия
/// возвращает только решение.
/// </summary>
public sealed class LogAndDropStrategy : IExceptionHandlingStrategy
{
    public ExceptionHandlingAction Decide(ICommand command, Exception exception, int attempt) =>
        ExceptionHandlingAction.LogAndDrop;
}

/// <summary>Всегда пробрасывать исключение наверх.</summary>
public sealed class EscalateStrategy : IExceptionHandlingStrategy
{
    public ExceptionHandlingAction Decide(ICommand command, Exception exception, int attempt) =>
        ExceptionHandlingAction.Escalate;
}
