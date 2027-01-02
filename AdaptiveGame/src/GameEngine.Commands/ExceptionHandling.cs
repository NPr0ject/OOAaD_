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

        return Decisions[attempt <= MaxAttempts](this, command, exception, attempt);
    }

    private static readonly IReadOnlyDictionary<bool,
        Func<ExceptionHandler, ICommand, Exception, int, ExceptionHandlingAction>> Decisions =
        new Dictionary<bool, Func<ExceptionHandler, ICommand, Exception, int, ExceptionHandlingAction>>
        {
            [true] = (handler, command, exception, attempt) =>
                (handler.FindMostSpecific(exception.GetType()) ?? handler.DefaultStrategy)
                    ?.Decide(command, exception, attempt)
                ?? ExceptionHandlingAction.Escalate,
            [false] = (_, _, _, _) => ExceptionHandlingAction.Escalate,
        };

    /// <summary>
    /// Наиболее конкретный тип: минимальная дистанция по цепочке базовых типов;
    /// при равной дистанции побеждает ранее зарегистрированная стратегия
    /// (OrderBy устойчив к равным ключам).
    /// </summary>
    private IExceptionHandlingStrategy? FindMostSpecific(Type exceptionType)
    {
        return _bindings
            .Select(binding => (Binding: binding, Distance: DistanceTo(exceptionType, binding.ExceptionType)))
            .Where(pair => pair.Distance >= 0)
            .OrderBy(pair => pair.Distance)
            .Select(pair => pair.Binding.Strategy)
            .FirstOrDefault();
    }

    private static int DistanceTo(Type from, Type to)
    {
        var current = from;
        return Chain(current)
            .Select((type, distance) => (Type: type, Distance: distance))
            .Where(pair => pair.Type == to)
            .Select(pair => (int?)pair.Distance)
            .FirstOrDefault() ?? -1;
    }

    private static IEnumerable<Type> Chain(Type from)
    {
        var current = from;
        while (current is not null)
        {
            yield return current;
            current = current.BaseType;
        }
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

        return RetryDecisions[attempt < maxAttempts](fallback, command, exception, attempt);
    }

    private static readonly IReadOnlyDictionary<bool,
        Func<IExceptionHandlingStrategy?, ICommand, Exception, int, ExceptionHandlingAction>> RetryDecisions =
        new Dictionary<bool, Func<IExceptionHandlingStrategy?, ICommand, Exception, int, ExceptionHandlingAction>>
        {
            [true] = (_, _, _, _) => ExceptionHandlingAction.Retry,
            [false] = (fallback, command, exception, attempt) =>
                fallback?.Decide(command, exception, attempt) ?? ExceptionHandlingAction.Escalate,
        };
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
