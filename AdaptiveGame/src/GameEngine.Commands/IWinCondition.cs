using GameEngine.Abstractions;

namespace GameEngine.Commands;

public interface IWinCondition
{
    /// <summary>False — игра продолжается. True с null означает ничью.</summary>
    bool TryFinish(IEnumerable<IGameItem> alive, out string? winnerTeam);
}

public sealed class LastTeamStanding : IWinCondition
{
    public static LastTeamStanding Instance { get; } = new();

    public bool TryFinish(IEnumerable<IGameItem> alive, out string? winnerTeam)
    {
        var teams = alive
            .Select(item => item.Properties.GetValueOrDefault("Team")?.ToString())
            .Where(team => !string.IsNullOrWhiteSpace(team))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        winnerTeam = teams.FirstOrDefault();
        return teams.Length <= 1;
    }
}
