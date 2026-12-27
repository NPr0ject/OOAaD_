using GameEngine.Abstractions;

namespace GameEngine.Serialization;

internal static class GameIdentity
{
    internal static void RequireMatch(string first, string second, Func<string> error) =>
        Require.That(string.Equals(first, second, StringComparison.Ordinal),
            () => new InvalidOperationException(error()));
}
