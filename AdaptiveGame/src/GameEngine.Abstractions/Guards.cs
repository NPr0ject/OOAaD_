namespace GameEngine.Abstractions;

/// <summary>
/// Общие проверки в формулировке «условие или исключение»: каждый вызов не
/// добавляет ветвление, а вся guard-логика живёт здесь в единственном числе.
/// </summary>
public static class Require
{
    /// <summary>Бросает исключение, созданное фабрикой, если условие нарушено.</summary>
    public static void That(bool condition, Func<Exception> error)
    {
        if (condition)
        {
            return;
        }

        throw error();
    }

    /// <summary>Возвращает значение или бросает исключение, если оно отсутствует.</summary>
    public static T Present<T>(T? value, Func<Exception> error) where T : notnull =>
        value ?? throw error();
}

/// <summary>Расширения словарей: чтение с диагностикой вместо if-сторожей.</summary>
public static class LookupExtensions
{
    /// <summary>Значение по ключу либо исключение из фабрики.</summary>
    public static T ValueOr<TKey, T>(this IReadOnlyDictionary<TKey, T> source, TKey key, Func<Exception> error) =>
        source.TryGetValue(key, out var value) ? value : throw error();
}
