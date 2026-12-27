namespace GameEngine.Dsl;

// Текст ошибки формируется с позицией, только когда позиция известна.
internal static class DslErrorText
{
    internal static string Decorate(string label, string position, int line, string message) =>
        line > 0 ? $"{label} at {position}: {message}" : message;
}

public sealed class DslParseException : Exception
{
    public DslParseException(string message, int line = 0, int column = 0)
        : base(DslErrorText.Decorate("DSL parse error", $"{line}:{column}", line, message))
    {
        Line = line;
        Column = column;
    }

    public int Line { get; }

    public int Column { get; }
}

public sealed class DslValidationException : Exception
{
    internal DslValidationException(string path, DslValidationException error)
        : base($"{path}: {error.Message}", error)
    {
        Line = error.Line;
    }

    public DslValidationException(string message, int line = 0)
        : base(DslErrorText.Decorate("DSL validation error", $"line {line}", line, message))
    {
        Line = line;
    }

    public int Line { get; }
}
