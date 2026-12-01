namespace GameEngine.Abstractions;

/// <summary>Команда не может быть выполнена из-за игрового предусловия.</summary>
public sealed class CommandRejectedException : Exception
{
    public CommandRejectedException(string message)
        : base(message)
    {
    }

    public CommandRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
