namespace GameEngine.Dsl;

public sealed class DslParseException : Exception
{
    public DslParseException(string message, int line = 0, int column = 0)
        : base(line > 0 ? $"DSL parse error at {line}:{column}: {message}" : message)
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
        : base(line > 0 ? $"DSL validation error at line {line}: {message}" : message)
    {
        Line = line;
    }

    public int Line { get; }
}
