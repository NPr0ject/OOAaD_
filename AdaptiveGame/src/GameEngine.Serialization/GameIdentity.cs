namespace GameEngine.Serialization;

internal static class GameIdentity
{
    internal static void RequireMatch(string first, string second, Func<string> error)
    {
        if (!string.Equals(first, second, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(error());
        }
    }
}
