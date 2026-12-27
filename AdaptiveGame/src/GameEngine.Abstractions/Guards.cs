namespace GameEngine.Abstractions;

/// <summary>
/// Общие проверки в формулировке «условие или исключение»: каждый вызов не
/// добавляет ветвление, а вся guard-логика живёт здесь в единственном числе.
/// </summary>
public static class Require
{
    /// <summary>Бросает исключение, созданное фабрикой, если условие нарушено.</summary>
    public static void That(bool condition, Func<Exception> error) =>
        _ = condition || Throw(error);

    /// <summary>Возвращает значение или бросает исключение, если оно отсутствует.</summary>
    public static T Present<T>(T? value, Func<Exception> error) where T : notnull =>
        value ?? throw error();

    /// <summary>Только выбрасывает исключение; возвращаемый тип нужен булевым цепочкам.</summary>
    private static bool Throw(Func<Exception> error) => throw error();
}

/// <summary>
/// Действия внутри булевых цепочек: <c>_ = cond && Flow.Once(action)</c> или
/// <c>_ = !cond || Flow.Once(action)</c> заменяют сторожевой <c>if</c>, сохраняя
/// момент исполнения — правый операнд вычисляется только при необходимости.
/// </summary>
public static class Flow
{
    /// <summary>Исполняет действие и возвращает true — для продолжения цепочки.</summary>
    public static bool Once(Action action)
    {
        action();
        return true;
    }
}

/// <summary>Расширения словарей: чтение с диагностикой вместо if-сторожей.</summary>
public static class LookupExtensions
{
    /// <summary>Значение по ключу либо исключение из фабрики.</summary>
    public static T ValueOr<TKey, T>(this IReadOnlyDictionary<TKey, T> source, TKey key, Func<Exception> error)
    {
        _ = source.TryGetValue(key, out var value) || Throw(error);
        return value!;
    }

    /// <summary>Только выбрасывает исключение; возвращаемый тип нужен булевым цепочкам.</summary>
    private static bool Throw(Func<Exception> error) => throw error();
}
